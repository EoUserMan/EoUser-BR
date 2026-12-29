using UnityEngine;

namespace EoUserBRBadge;

/// <summary>
/// Creates the verified mark as a real Unity sprite.
/// No Unicode check mark, combining character, emoji, or font glyph is used.
/// </summary>
internal static class BadgeSpriteFactory
{
    private const int Size = 96;
    private static Sprite? _whiteCheck;
    private static Sprite? _darkCheck;

    public static Sprite Get(bool darkCheck)
    {
        if (darkCheck)
            return _darkCheck ??= Create(new Color32(20, 24, 32, 255));

        return _whiteCheck ??= Create(new Color32(255, 255, 255, 255));
    }

    private static Sprite Create(Color checkColor)
    {
        var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false)
        {
            name = "EoUserBR_VerifiedBadge_Texture",
            hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };

        var pixels = new Color[Size * Size];
        var disc = new Color32(155, 165, 180, 255);
        var rim = new Color32(70, 80, 96, 255);
        var check = (Color32)checkColor;

        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                float u = (x + 0.5f) / Size;
                float v = (y + 0.5f) / Size;
                float dx = u - 0.5f;
                float dy = v - 0.5f;
                float radius = Mathf.Sqrt(dx * dx + dy * dy);

                float outer = 1f - SmoothStep(0.455f, 0.475f, radius);
                float inner = 1f - SmoothStep(0.395f, 0.415f, radius);
                Color c = Color.Lerp(rim, disc, inner);
                c.a = outer;

                float d1 = SegmentDistance(u, v, 0.265f, 0.515f, 0.435f, 0.345f);
                float d2 = SegmentDistance(u, v, 0.435f, 0.345f, 0.735f, 0.675f);
                float distance = Mathf.Min(d1, d2);
                float mark = 1f - SmoothStep(0.047f, 0.067f, distance);

                c = Color.Lerp(c, check, mark);
                c.a = Mathf.Max(c.a, mark);
                pixels[y * Size + x] = c;
            }
        }

        texture.SetPixels(pixels);
        texture.Apply(false, true);

        var sprite = Sprite.Create(
            texture,
            new Rect(0, 0, Size, Size),
            new Vector2(0.5f, 0.5f),
            100f);

        sprite.name = "EoUserBR_VerifiedBadge";
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }

    private static float SegmentDistance(float x, float y, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax;
        float dy = by - ay;
        float lengthSquared = dx * dx + dy * dy;
        if (lengthSquared <= 0.000001f)
            return Mathf.Sqrt((x - ax) * (x - ax) + (y - ay) * (y - ay));

        float t = Mathf.Clamp01(((x - ax) * dx + (y - ay) * dy) / lengthSquared);
        float px = ax + t * dx;
        float py = ay + t * dy;
        float ex = px - x;
        float ey = py - y;
        return Mathf.Sqrt(ex * ex + ey * ey);
    }

    private static float SmoothStep(float edge0, float edge1, float value)
    {
        float t = Mathf.Clamp01((value - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }
}