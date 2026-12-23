// The illustrated sprites (Santa's sleigh, Christmas trees, presents): PNG sheets built into the exe,
// shrunk once to the screen's scale and then copied straight into the overlay's pixel buffer.
// The art is drawn in art/sprites.html; cell sizes and anchors here must match that file.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace WinterIsComing;

// One picture, ready to draw: premultiplied BGRA, already at its final size in physical pixels
sealed class Sprite
{
    public readonly int W, H;
    public readonly uint[] Px;
    public Sprite(int w, int h, uint[] px) { W = w; H = h; Px = px; }
}

// A PNG with a grid of equally sized pictures. (AnchorX, AnchorY) is the point of a cell that is
// placed on the given position when drawing (the bottom of a trunk, the sleigh's runners…).
sealed class SpriteSheet
{
    public const float ArtScale = 2;     // the art has 2 pixels per logical pixel, so it stays sharp up to 200%

    readonly string file;
    readonly int cols, cellW, cellH;
    readonly float anchorX, anchorY;
    readonly Dictionary<(int cell, int w), Sprite> scaled = new();
    Sprite sheet;

    public SpriteSheet(string file, int cols, int cellW, int cellH, float anchorX, float anchorY)
    {
        this.file = file; this.cols = cols; this.cellW = cellW; this.cellH = cellH;
        this.anchorX = anchorX; this.anchorY = anchorY;
    }

    /// Draw a cell with its anchor at (x, y) in physical pixels. scale 1 = physical size of the art at 100%.
    /// still = snap to whole pixels, so things that don't move stay perfectly crisp.
    public unsafe void Draw(uint* buf, int bw, int bh, int cell, float x, float y, float scale, bool flip = false, bool still = false)
    {
        int w = Math.Max(1, (int)MathF.Round(cellW * scale / ArtScale));
        float k = w / (float)cellW;
        if (!scaled.TryGetValue((cell, w), out var sp))
            scaled[(cell, w)] = sp = Shrink(cell, w, Math.Max(1, (int)MathF.Round(cellH * k)));
        float left = x - (flip ? cellW - anchorX : anchorX) * k, top = y - anchorY * k;
        if (still) { left = MathF.Round(left); top = MathF.Round(top); }
        Blit(buf, bw, bh, sp, left, top, flip);
    }

    // Area-average a cell down (or up) to w × h
    Sprite Shrink(int cell, int w, int h)
    {
        sheet ??= Png.Load(file);
        int ox = cell % cols * cellW, oy = cell / cols * cellH;
        float sx = cellW / (float)w, sy = cellH / (float)h;
        var px = new uint[w * h];
        Span<float> sum = stackalloc float[4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float x0 = x * sx, x1 = x0 + sx, y0 = y * sy, y1 = y0 + sy, total = 0;
                sum.Clear();
                for (int v = (int)y0; v < MathF.Min(y1, cellH); v++)
                    for (int u = (int)x0; u < MathF.Min(x1, cellW); u++)
                    {
                        float a = (MathF.Min(x1, u + 1) - MathF.Max(x0, u)) * (MathF.Min(y1, v + 1) - MathF.Max(y0, v));
                        if (a <= 0) continue;
                        uint p = sheet.Px[(oy + v) * sheet.W + ox + u];
                        for (int c = 0; c < 4; c++) sum[c] += ((p >> (c * 8)) & 0xFF) * a;
                        total += a;
                    }
                uint q = 0;
                for (int c = 0; c < 4; c++) q |= (uint)(sum[c] / total + 0.5f) << (c * 8);
                px[y * w + x] = q;
            }
        return new Sprite(w, h, px);
    }

    // Copy a sprite over the buffer. Positions between two pixels are blended, so slow flight looks smooth.
    static unsafe void Blit(uint* buf, int bw, int bh, Sprite sp, float left, float top, bool flip)
    {
        int ix = (int)MathF.Floor(left), iy = (int)MathF.Floor(top);
        uint fx = (uint)((left - ix) * 256), fy = (uint)((top - iy) * 256);
        uint w11 = fx * fy >> 8, w10 = fx - w11, w01 = fy - w11, w00 = 256 - w10 - w01 - w11;
        int W = sp.W, H = sp.H;
        fixed (uint* src = sp.Px)
        {
            uint* s = src;
            uint At(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H ? s[y * W + (flip ? W - 1 - x : x)] : 0;
            for (int y = Math.Max(0, -iy); y <= H && iy + y < bh; y++)
            {
                uint* row = buf + (long)(iy + y) * bw + ix;
                for (int x = Math.Max(0, -ix); x <= W && ix + x < bw; x++)
                {
                    uint p = At(x, y);
                    if (w00 != 256)
                    {
                        uint a = At(x - 1, y), b = At(x, y - 1), c = At(x - 1, y - 1);
                        if ((p | a | b | c) == 0) continue;
                        // two color channels at a time
                        uint rb = ((p & 0xFF00FF) * w00 + (a & 0xFF00FF) * w10 + (b & 0xFF00FF) * w01 + (c & 0xFF00FF) * w11) >> 8;
                        uint ag = ((p >> 8) & 0xFF00FF) * w00 + ((a >> 8) & 0xFF00FF) * w10 + ((b >> 8) & 0xFF00FF) * w01 + ((c >> 8) & 0xFF00FF) * w11;
                        p = (rb & 0xFF00FF) | (ag & 0xFF00FF00);
                    }
                    uint alpha = p >> 24;
                    if (alpha == 0) continue;
                    if (alpha == 255) { row[x] = p; continue; }
                    uint d = row[x], inv = 256 - alpha;
                    row[x] = p + (((d & 0xFF00FF) * inv >> 8) & 0xFF00FF) + ((((d >> 8) & 0xFF00FF) * inv) & 0xFF00FF00);
                }
            }
        }
    }
}

// Just enough PNG for our own sheets (8-bit RGBA, not interlaced), so no image library is needed
static class Png
{
    public static Sprite Load(string file)
    {
        using var res = typeof(Png).Assembly.GetManifestResourceStream(file)
                        ?? throw new FileNotFoundException("Missing built-in picture", file);
        var data = new byte[res.Length];
        res.ReadExactly(data);

        int w = 0, h = 0;
        using var packed = new MemoryStream();
        for (int p = 8; p < data.Length;)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(p));
            var type = data.AsSpan(p + 4, 4);
            var body = data.AsSpan(p + 8, len);
            if (type.SequenceEqual("IHDR"u8))
            {
                w = BinaryPrimitives.ReadInt32BigEndian(body);
                h = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                if (body[8] != 8 || body[9] != 6 || body[12] != 0) throw new InvalidDataException(file + " must be an 8-bit RGBA PNG");
            }
            else if (type.SequenceEqual("IDAT"u8)) packed.Write(body);
            p += len + 12;
        }

        packed.Position = 0;
        using var z = new ZLibStream(packed, CompressionMode.Decompress);
        int stride = w * 4;
        byte[] line = new byte[stride], above = new byte[stride];
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
        {
            int filter = z.ReadByte();
            z.ReadExactly(line);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= 4 ? line[i - 4] : 0, b = above[i], c = i >= 4 ? above[i - 4] : 0;
                line[i] += (byte)(filter switch { 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => 0 });
            }
            for (int x = 0; x < w; x++)
            {
                uint r = line[x * 4], g = line[x * 4 + 1], bl = line[x * 4 + 2], al = line[x * 4 + 3];
                px[y * w + x] = al << 24 | (r * al + 127) / 255 << 16 | (g * al + 127) / 255 << 8 | (bl * al + 127) / 255;
            }
            (line, above) = (above, line);
        }
        return new Sprite(w, h, px);
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
