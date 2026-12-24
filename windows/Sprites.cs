// The illustrated sprites (Santa's sleigh, Christmas trees, presents): PNG sheets built into the exe,
// shrunk once to the screen's scale and then copied straight into the overlay's pixel buffer.
// The art is drawn in art/sprites.html; cell sizes and anchors here must match that file.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;

namespace WinterIsComing;

// One picture, ready to draw: premultiplied BGRA, already at its final size in physical pixels
sealed class Sprite
{
    public readonly int W, H;
    public readonly uint[] Px;
    public int X0, Y0, X1, Y1;           // everything outside this box is see-through, so there is nothing to draw
    public Sprite(int w, int h, uint[] px) { W = X1 = w; H = Y1 = h; Px = px; }

    public Sprite Trim()
    {
        (X0, Y0, X1, Y1) = (W, H, 0, 0);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                if (Px[y * W + x] == 0) continue;
                X0 = Math.Min(X0, x); X1 = Math.Max(X1, x + 1);
                Y0 = Math.Min(Y0, y); Y1 = Math.Max(Y1, y + 1);
            }
        if (X1 == 0) X0 = Y0 = 0;
        return this;
    }
}

// A PNG with a grid of equally sized pictures. (AnchorX, AnchorY) is the point of a cell that is
// placed on the given position when drawing (the bottom of a trunk, the sleigh's runners…).
sealed class SpriteSheet
{
    public const float ArtScale = 2;     // the art has 2 pixels per logical pixel, so it stays sharp up to 200%

    readonly int cols, cellW, cellH;
    readonly float anchorX, anchorY;
    readonly Dictionary<(int cell, int w), Sprite> scaled = new();
    readonly Task<Sprite> sheet;         // unpacked in the background as soon as the app starts

    public SpriteSheet(string file, int cols, int cellW, int cellH, float anchorX, float anchorY)
    {
        sheet = Task.Run(() => Png.Load(file));
        this.cols = cols; this.cellW = cellW; this.cellH = cellH;
        this.anchorX = anchorX; this.anchorY = anchorY;
    }

    /// Draw a cell with its anchor at (x, y) in physical pixels. scale 1 = physical size of the art at 100%.
    /// still = snap to whole pixels, so things that don't move stay perfectly crisp.
    /// angle turns the picture (radians, clockwise when not flipped) around the point `pivotUp` art pixels above the anchor.
    /// tall stretches it upwards from that same point (1.02 = 2% taller).
    public unsafe void Draw(uint* buf, int bw, int bh, int cell, float x, float y, float scale, bool flip = false,
                            bool still = false, float angle = 0, float pivotUp = 0, float tall = 1)
    {
        int w = Math.Max(1, (int)MathF.Round(cellW * scale / ArtScale));
        float k = w / (float)cellW;
        if (!scaled.TryGetValue((cell, w), out var sp))
            scaled[(cell, w)] = sp = Shrink(cell, w, Math.Max(1, (int)MathF.Round(cellH * k)));
        if (MathF.Abs(angle) > 0.002f || tall != 1)
        {
            BlitTurned(buf, bw, bh, sp, x, y - pivotUp * k, anchorX * k, (anchorY - pivotUp) * k, angle, flip, tall);
            return;
        }
        float left = x - (flip ? cellW - anchorX : anchorX) * k, top = y - anchorY * k;
        if (still) { left = MathF.Round(left); top = MathF.Round(top); }
        Blit(buf, bw, bh, sp, left, top, flip);
    }

    // Area-average a cell down (or up) to w × h
    Sprite Shrink(int cell, int w, int h)
    {
        var art = sheet.Result;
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
                        uint p = art.Px[(oy + v) * art.W + ox + u];
                        for (int c = 0; c < 4; c++) sum[c] += ((p >> (c * 8)) & 0xFF) * a;
                        total += a;
                    }
                uint q = 0;
                for (int c = 0; c < 4; c++) q |= (uint)(sum[c] / total + 0.5f) << (c * 8);
                px[y * w + x] = q;
            }
        return new Sprite(w, h, px).Trim();
    }

    // Blend four neighboring pixels (weights add up to 256), two color channels at a time
    static uint Mix(uint a, uint b, uint c, uint d, uint wa, uint wb, uint wc, uint wd)
    {
        uint rb = ((a & 0xFF00FF) * wa + (b & 0xFF00FF) * wb + (c & 0xFF00FF) * wc + (d & 0xFF00FF) * wd) >> 8;
        uint ag = ((a >> 8) & 0xFF00FF) * wa + ((b >> 8) & 0xFF00FF) * wb + ((c >> 8) & 0xFF00FF) * wc + ((d >> 8) & 0xFF00FF) * wd;
        return (rb & 0xFF00FF) | (ag & 0xFF00FF00);
    }

    // Put a premultiplied pixel on top of another one
    static unsafe void Over(uint* dst, uint p)
    {
        uint alpha = p >> 24;
        if (alpha == 0) return;
        if (alpha == 255) { *dst = p; return; }
        uint d = *dst, inv = 256 - alpha;
        *dst = p + (((d & 0xFF00FF) * inv >> 8) & 0xFF00FF) + ((((d >> 8) & 0xFF00FF) * inv) & 0xFF00FF00);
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
            int xa = flip ? W - sp.X1 : sp.X0, xb = flip ? W - sp.X0 : sp.X1;
            for (int y = Math.Max(sp.Y0, -iy); y <= sp.Y1 && iy + y < bh; y++)
            {
                uint* row = buf + (long)(iy + y) * bw + ix;
                for (int x = Math.Max(xa, -ix); x <= xb && ix + x < bw; x++)
                    Over(row + x, w00 == 256 ? At(x, y) : Mix(At(x, y), At(x - 1, y), At(x, y - 1), At(x - 1, y - 1), w00, w10, w01, w11));
            }
        }
    }

    // The same, turned by an angle: (px, py) on screen is the point (ax, ay) of the sprite it turns around
    static unsafe void BlitTurned(uint* buf, int bw, int bh, Sprite sp, float px, float py, float ax, float ay, float angle, bool flip, float tall)
    {
        float cs = MathF.Cos(angle), sn = MathF.Sin(angle), side = flip ? -1 : 1;
        int W = sp.W, H = sp.H;
        float x0 = float.MaxValue, y0 = x0, x1 = float.MinValue, y1 = x1;
        for (int c = 0; c < 4; c++)      // where the corners end up
        {
            float u = ((c & 1) == 0 ? sp.X0 - 1 : sp.X1 + 1) - ax, v = ((c >> 1 == 0 ? sp.Y0 - 1 : sp.Y1 + 1) - ay) * tall;
            float x = px + side * (u * cs - v * sn), y = py + u * sn + v * cs;
            x0 = MathF.Min(x0, x); x1 = MathF.Max(x1, x); y0 = MathF.Min(y0, y); y1 = MathF.Max(y1, y);
        }
        int ix0 = Math.Max(0, (int)MathF.Floor(x0) - 1), ix1 = Math.Min(bw - 1, (int)MathF.Ceiling(x1) + 1);
        int iy0 = Math.Max(0, (int)MathF.Floor(y0) - 1), iy1 = Math.Min(bh - 1, (int)MathF.Ceiling(y1) + 1);
        fixed (uint* src = sp.Px)
        {
            uint* s = src;
            uint At(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H ? s[y * W + x] : 0;
            for (int y = iy0; y <= iy1; y++)
            {
                uint* row = buf + (long)y * bw;
                float dy = y + 0.5f - py;
                for (int x = ix0; x <= ix1; x++)
                {
                    // turn the screen pixel back into the sprite's own frame
                    float dx = (x + 0.5f - px) * side;
                    float u = dx * cs + dy * sn + ax - 0.5f, v = (dy * cs - dx * sn) / tall + ay - 0.5f;
                    if (u <= -1 || v <= -1 || u >= W || v >= H) continue;
                    int iu = (int)MathF.Floor(u), iv = (int)MathF.Floor(v);
                    uint a, b, c, d;
                    if (iu >= 0 && iv >= 0 && iu < W - 1 && iv < H - 1)
                    {
                        uint* q = s + iv * W + iu;
                        (a, b, c, d) = (q[0], q[1], q[W], q[W + 1]);
                    }
                    else (a, b, c, d) = (At(iu, iv), At(iu + 1, iv), At(iu, iv + 1), At(iu + 1, iv + 1));
                    if ((a | b | c | d) == 0) continue;
                    uint fx = (uint)((u - iu) * 256), fy = (uint)((v - iv) * 256);
                    uint w11 = fx * fy >> 8, w10 = fx - w11, w01 = fy - w11;
                    Over(row + x, Mix(a, b, c, d, 256 - w10 - w01 - w11, w10, w01, w11));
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
