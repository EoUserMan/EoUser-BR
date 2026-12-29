using System;
using System.Collections.Generic;
using UnityEngine;

namespace EoUserBRBadge;

/// <summary>
/// Adapted from CriCri Mods' public SpriteDoSelo implementation.
/// Preserves its 96x96 circle/check drawing algorithm and cached sprites.
/// Source project: https://github.com/Cricri124/CriCri-Mods
/// License: GPL-3.0-or-later.
/// </summary>
internal static class BadgeSpriteFactory
{
    private const int MaximoDeSelos = 48;
    private const string CorDaBordaDoOuro = "#F5C518";
    private static readonly Dictionary<string, Sprite> _selos = new();

    internal sealed class Selo
    {
        public string Nivel = "verificado";
        public string Bola = "#AEB6C2";
        public string V = "#FFFFFF";
    }

    public static Sprite Get(bool darkCheck)
    {
        return SpriteDoSelo(new Selo
        {
            Nivel = "verificado",
            Bola = "#AEB6C2",
            V = darkCheck ? "#141820" : "#FFFFFF"
        });
    }

    private static bool CorValida(string c)
    {
        if (c == null || c.Length != 7 || c[0] != '#') return false;
        for (int i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(c[i])) return false;
        return true;
    }

    // Same drawing algorithm as CriCri Mods' SpriteDoSelo (96x96 texture).
    private static Sprite SpriteDoSelo(Selo selo)
    {
        bool ouro = selo.Nivel == "ouro", disco = selo.Nivel == "disco";
        string nivel = ouro ? "ouro" : disco ? "disco" : "verificado";
        string chave = nivel + selo.Bola + selo.V;

        if (_selos.TryGetValue(chave, out var pronto) && pronto != null)
            return pronto;

        if (!CorValida(selo.Bola) || !CorValida(selo.V) || _selos.Count >= MaximoDeSelos)
        {
            selo = new Selo
            {
                Nivel = nivel,
                Bola = ouro ? "#2F80ED" : disco ? "#1F9D62" : "#AEB6C2",
                V = "#FFFFFF"
            };
            chave = nivel + selo.Bola + selo.V;
            if (_selos.TryGetValue(chave, out pronto) && pronto != null)
                return pronto;
        }

        const int N = 96;
        ColorUtility.TryParseHtmlString(selo.Bola, out var bola);
        ColorUtility.TryParseHtmlString(selo.V, out var marca);
        ColorUtility.TryParseHtmlString(CorDaBordaDoOuro, out var dourado);

        var tx = new Texture2D(N, N, TextureFormat.RGBA32, false)
        {
            hideFlags = HideFlags.HideAndDontSave
        };

        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                float u = (x + 0.5f) / N, v = (y + 0.5f) / N;
                float du = Mathf.Abs(u - 0.5f), dv = Mathf.Abs(v - 0.5f);
                Color c;

                if (ouro)
                {
                    float l1 = du + dv;
                    float fora = Mathf.Clamp01((0.5f - l1) * 0.7071f * N);
                    float miolo = Mathf.Clamp01((0.36f - l1) * 0.7071f * N);
                    float dist = Mathf.Min(
                        Segmento(u, v, 0.37f, 0.50f, 0.46f, 0.41f),
                        Segmento(u, v, 0.46f, 0.41f, 0.63f, 0.60f));
                    float tinta = Mathf.Clamp01((0.045f - dist) * N);
                    c = Color.Lerp(Color.Lerp(dourado, bola, miolo), marca, tinta);
                    c.a = fora;
                }
                else
                {
                    float borda = Mathf.Clamp01((0.5f - Mathf.Sqrt(du * du + dv * dv)) * N);
                    float dist = Mathf.Min(
                        Segmento(u, v, 0.27f, 0.52f, 0.44f, 0.33f),
                        Segmento(u, v, 0.44f, 0.33f, 0.74f, 0.68f));
                    float tinta = Mathf.Clamp01((0.07f - dist) * N);
                    c = Color.Lerp(bola, marca, tinta);
                    c.a = borda;
                }

                tx.SetPixel(x, y, c);
            }
        }

        tx.Apply();
        var sp = Sprite.Create(tx, new Rect(0f, 0f, N, N), new Vector2(0.5f, 0.5f), 100f);
        sp.hideFlags = HideFlags.HideAndDontSave;
        _selos[chave] = sp;
        return sp;
    }

    private static float Segmento(float x, float y, float ax, float ay, float bx, float by)
    {
        float dx = bx - ax, dy = by - ay;
        float t = Mathf.Clamp01(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy));
        float px = ax + t * dx - x, py = ay + t * dy - y;
        return Mathf.Sqrt(px * px + py * py);
    }
}