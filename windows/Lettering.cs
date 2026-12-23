// Writing made of little lights: every character is a few pen strokes, and the lights are strung along them.
// Used for the last seconds before Christmas and the greeting at midnight.

using System;
using System.Collections.Generic;

namespace WinterIsComing;

/// A line of text as wires and light positions. One unit = 1/100 of the letter height, (0, 0) = top left.
sealed class LightText
{
    const float Gap = 18, Spacing = 8.5f;        // between two characters / between two lights

    public float Width;
    public readonly List<(float x0, float y0, float x1, float y1)> Wires = new();
    public readonly List<(float x, float y)> Bulbs = new();

    static readonly Dictionary<string, LightText> made = new();
    public static LightText Of(string text) => made.TryGetValue(text, out var t) ? t : made[text] = new LightText(text);

    LightText(string text)
    {
        float x = 0;
        foreach (char c in text)
        {
            if (!Strokes.TryGetValue(c, out var g)) { x += 34; continue; }      // a space
            foreach (var stroke in g.path.Split('|')) String(stroke, x);
            x += g.width + Gap;
        }
        Width = MathF.Max(1, x - Gap);
    }

    // Put lights at even distances along one stroke, with one at either end
    void String(string stroke, float left)
    {
        var pts = new List<(float x, float y)>();
        foreach (var p in stroke.Split(' '))
        {
            int comma = p.IndexOf(',');
            pts.Add((left + int.Parse(p[..comma]), int.Parse(p[(comma + 1)..])));
        }
        float total = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            Wires.Add((pts[i - 1].x, pts[i - 1].y, pts[i].x, pts[i].y));
            total += Dist(pts[i - 1], pts[i]);
        }
        int n = Math.Max(1, (int)MathF.Round(total / Spacing));
        for (int k = 0; k <= n; k++)
        {
            float at = total * k / n;
            int i = 1;
            while (i < pts.Count - 1 && at > Dist(pts[i - 1], pts[i])) { at -= Dist(pts[i - 1], pts[i]); i++; }
            float f = Math.Clamp(at / MathF.Max(0.01f, Dist(pts[i - 1], pts[i])), 0, 1);
            var b = (x: pts[i - 1].x + (pts[i].x - pts[i - 1].x) * f, y: pts[i - 1].y + (pts[i].y - pts[i - 1].y) * f);
            if (!Bulbs.Exists(o => Dist(o, b) < Spacing * 0.55f)) Bulbs.Add(b);     // no two lights where strokes meet
        }
    }

    static float Dist((float x, float y) a, (float x, float y) b) => MathF.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));

    static readonly Dictionary<char, (int width, string path)> Strokes = new()
    {
        ['0'] = (56, "28,0 12,8 4,30 4,70 12,92 28,100 44,92 52,70 52,30 44,8 28,0"),
        ['1'] = (28, "4,18 20,0 20,100"),
        ['2'] = (56, "4,22 12,6 28,0 44,6 50,24 44,42 4,100 52,100"),
        ['3'] = (56, "6,10 22,0 40,4 48,22 42,40 26,48 44,54 52,74 44,94 24,100 4,88"),
        ['4'] = (58, "40,100 40,0 2,68 54,68"),
        ['5'] = (56, "48,0 10,0 6,44 26,38 44,46 52,68 44,92 24,100 4,90"),
        ['6'] = (56, "44,4 24,10 8,36 4,66 12,92 28,100 44,94 52,74 46,54 30,46 14,52 5,66"),
        ['7'] = (56, "2,0 52,0 20,100"),
        ['8'] = (56, "28,48 10,38 6,20 14,4 28,0 42,4 50,20 46,38 28,48 10,58 3,76 12,94 28,100 44,94 53,76 46,58 28,48"),
        ['9'] = (56, "12,96 32,90 48,64 52,34 44,8 28,0 12,6 4,26 10,46 26,54 42,48 51,34"),
        ['A'] = (64, "2,100 32,0 62,100|13,64 51,64"),
        ['C'] = (62, "58,18 44,3 28,0 12,10 4,32 4,68 12,90 28,100 44,97 58,82"),
        ['E'] = (50, "48,0 5,0 5,100 48,100|5,48 42,48"),
        ['H'] = (58, "5,0 5,100|53,0 53,100|5,48 53,48"),
        ['I'] = (14, "7,0 7,100"),
        ['M'] = (70, "5,100 5,0 35,55 65,0 65,100"),
        ['R'] = (56, "5,100 5,0 35,0 50,10 52,26 48,42 35,50 5,50|30,50 54,100"),
        ['S'] = (56, "50,14 38,2 22,0 8,10 6,28 16,42 38,54 50,68 48,88 34,100 18,99 4,86"),
        ['T'] = (58, "2,0 56,0|29,0 29,100"),
        ['Y'] = (60, "3,0 30,48 57,0|30,48 30,100"),
        ['圣'] = (100, "18,10 80,10 62,32 40,48 10,60|30,20 50,38 92,60|24,72 78,72|51,54 51,97|8,97 94,97"),
        ['诞'] = (100, "10,8 22,20|4,38 23,38 23,86 36,74|92,8 62,17|77,14 77,68|77,40 94,40|61,34 61,68 95,68|38,20 55,20 43,44 56,44 50,68 33,92|40,60 58,84 97,92"),
        ['快'] = (100, "6,34 3,54|30,28 36,42|19,4 19,98|46,26 84,26 84,54|38,54 97,54|64,4 64,48 56,74 36,97|66,58 77,78 97,97"),
        ['乐'] = (100, "80,6 28,17 22,48 90,48|56,28 56,96 43,88|33,62 12,88|76,62 94,86"),
    };
}
