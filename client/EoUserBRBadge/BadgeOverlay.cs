using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace EoUserBRBadge;

/// <summary>
/// Looks for invisible verification markers in rendered TMP labels, removes
/// the marker locally and draws a real Unity sprite beside the label.
/// Every screen still needs its own in-game test.
/// </summary>
internal sealed class BadgeOverlay : MonoBehaviour
{
    // Invisible metadata only; the actual visible badge is a Sprite.
    // U+2063 = white check, U+2064 = dark check.
    public const string WhiteCheckMarker = "\u2063";
    public const string DarkCheckMarker = "\u2064";

    private sealed class BadgeView
    {
        public TMP_Text Label = null!;
        public GameObject Object = null!;
        public string CleanText = "";
        public bool IsUi;
        public bool DarkCheck;
    }

    private readonly Dictionary<int, BadgeView> _views = new();
    private readonly HashSet<int> _seen = new();
    private float _nextScan;

    private void Update()
    {
        if (Time.unscaledTime < _nextScan)
            return;

        _nextScan = Time.unscaledTime + 0.5f;

        if (SceneManager.GetActiveScene().name != "OnlineGame")
        {
            RemoveInvalidViews();
            return;
        }

        try
        {
            _seen.Clear();
            var labels = UnityEngine.Object.FindObjectsOfType<TMP_Text>();

            foreach (var label in labels)
            {
                if (label == null || !label.isActiveAndEnabled)
                    continue;

                string raw = label.text ?? "";
                bool darkCheck = raw.Contains(DarkCheckMarker, StringComparison.Ordinal);
                bool whiteCheck = raw.Contains(WhiteCheckMarker, StringComparison.Ordinal);
                bool hasDecorationMarker =
                    raw.Contains("\\u2060", StringComparison.Ordinal) ||
                    raw.Contains("\\u2061", StringComparison.Ordinal) ||
                    raw.Contains("\\u2062", StringComparison.Ordinal) ||
                    raw.Contains("\\u2065", StringComparison.Ordinal) ||
                    darkCheck || whiteCheck;
                if (!hasDecorationMarker)
                    continue;

                // Strip every invisible decoration marker used by the server.
                // Older builds only removed U+2063/U+2064, leaving U+2060/U+2061
                // around tags and U+2062/U+2065 around the verified glyph as tofu squares.
                string clean = raw
                    .Replace("\\u2060", "")
                    .Replace("\\u2061", "")
                    .Replace("\\u2062", "")
                    .Replace("\\u2063", "")
                    .Replace("\\u2064", "")
                    .Replace("\\u2065", "");

                int id = label.GetInstanceID();
                _seen.Add(id);

                if (!string.Equals(label.text, clean, StringComparison.Ordinal))
                    label.text = clean;

                if (!_views.TryGetValue(id, out var view) || view.Label == null || view.Object == null)
                {
                    view = CreateView(label, clean, darkCheck);
                    if (view != null)
                    {
                        _views[id] = view;
                        Plugin.Logger.LogInfo("[EoUser-BR] Verified Sprite attached to TMP surface: " + label.name);
                    }
                }
                else
                {
                    view.CleanText = clean;
                    view.DarkCheck = darkCheck;
                    UpdateView(view);
                }
            }

            RemoveReusedViews();
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning("[EoUser-BR] Badge scan failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private BadgeView? CreateView(TMP_Text label, string clean, bool darkCheck)
    {
        try
        {
            if (label is TextMeshProUGUI uiText)
            {
                var go = new GameObject(
                    "EoUserBRVerifiedBadge",
                    typeof(RectTransform),
                    typeof(CanvasRenderer),
                    typeof(Image));

                go.transform.SetParent(uiText.transform.parent, false);

                var rect = (RectTransform)go.transform;
                var labelRect = uiText.rectTransform;
                rect.anchorMin = labelRect.anchorMin;
                rect.anchorMax = labelRect.anchorMax;
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.sizeDelta = Vector2.one * Mathf.Max(8f, uiText.fontSize * 0.9f);

                var image = go.GetComponent<Image>();
                image.sprite = BadgeSpriteFactory.Get(darkCheck);
                image.raycastTarget = false;

                var view = new BadgeView
                {
                    Label = label,
                    Object = go,
                    CleanText = clean,
                    IsUi = true,
                    DarkCheck = darkCheck
                };
                UpdateView(view);
                go.transform.SetAsLastSibling();
                return view;
            }

            var worldObject = new GameObject("EoUserBRVerifiedBadge");
            worldObject.transform.SetParent(label.transform, false);
            worldObject.transform.localScale = Vector3.one * 0.30f;

            var renderer = worldObject.AddComponent<SpriteRenderer>();
            renderer.sprite = BadgeSpriteFactory.Get(darkCheck);

            var labelRenderer = label.GetComponent<MeshRenderer>();
            if (labelRenderer != null)
            {
                renderer.sortingLayerID = labelRenderer.sortingLayerID;
                renderer.sortingOrder = labelRenderer.sortingOrder + 5;
            }

            var worldView = new BadgeView
            {
                Label = label,
                Object = worldObject,
                CleanText = clean,
                IsUi = false,
                DarkCheck = darkCheck
            };
            UpdateView(worldView);
            return worldView;
        }
        catch (Exception ex)
        {
            Plugin.Logger.LogWarning("[EoUser-BR] Could not draw badge: " + ex.GetType().Name + ": " + ex.Message);
            return null;
        }
    }

    private static void UpdateView(BadgeView view)
    {
        var label = view.Label;
        if (label == null || view.Object == null)
            return;

        int nameEnd = view.CleanText.IndexOf(':');
        int newline = view.CleanText.IndexOf('\n');
        bool hasSenderPrefix = nameEnd > 0 && (newline < 0 || nameEnd < newline);
        string measuredText = hasSenderPrefix ? view.CleanText.Substring(0, nameEnd) : view.CleanText;
        float nameWidth = label.GetPreferredValues(measuredText).x;
        float totalWidth = label.GetPreferredValues(view.CleanText).x;

        // Place the badge immediately after the player's name. The old offsets
        // put it before the name (and often over the first character).
        string alignment = label.alignment.ToString();
        float offset = alignment.Contains("Center", StringComparison.OrdinalIgnoreCase)
            ? (hasSenderPrefix ? -totalWidth * 0.5f + nameWidth : totalWidth * 0.5f) + 0.22f
            : alignment.Contains("Right", StringComparison.OrdinalIgnoreCase)
                ? (hasSenderPrefix ? -totalWidth + nameWidth : 0f) + 0.22f
                : nameWidth + 0.22f;

        Sprite sprite = BadgeSpriteFactory.Get(view.DarkCheck);

        if (view.IsUi && label is TextMeshProUGUI uiText)
        {
            var rect = (RectTransform)view.Object.transform;
            var labelRect = uiText.rectTransform;
            rect.anchoredPosition = labelRect.anchoredPosition +
                new Vector2(offset * Mathf.Max(1f, uiText.fontSize), 0f);
            rect.sizeDelta = Vector2.one * Mathf.Max(8f, uiText.fontSize * 0.9f);

            var image = view.Object.GetComponent<Image>();
            if (image != null && image.sprite != sprite)
                image.sprite = sprite;
        }
        else
        {
            view.Object.transform.localPosition = new Vector3(offset, 0.12f, -0.02f);
            var renderer = view.Object.GetComponent<SpriteRenderer>();
            if (renderer != null && renderer.sprite != sprite)
                renderer.sprite = sprite;
        }
    }

    private void RemoveReusedViews()
    {
        var remove = new List<int>();
        foreach (var pair in _views)
        {
            var view = pair.Value;
            if (view.Label == null)
            {
                Destroy(view.Object);
                remove.Add(pair.Key);
                continue;
            }

            if (view.Object == null ||
                (!_seen.Contains(pair.Key) &&
                 !string.Equals(view.Label.text, view.CleanText, StringComparison.Ordinal)))
            {
                Destroy(view.Object);
                remove.Add(pair.Key);
            }
        }

        foreach (int id in remove)
            _views.Remove(id);
    }

    private void RemoveInvalidViews()
    {
        foreach (var view in _views.Values)
        {
            if (view.Object != null)
                Destroy(view.Object);
        }
        _views.Clear();
    }

    private void OnDestroy()
    {
        RemoveInvalidViews();
    }
}