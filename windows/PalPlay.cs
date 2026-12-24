// What the little friends get up to: pick one up and throw it, stroke its head, and watch them throw snowballs at each
// other (and at Santa), run for the presents, and gather by themselves at midnight. Hit the pig and it hits back.

using System;
using System.Collections.Generic;

namespace WinterIsComing;

/// A snowball flying out of the screen, at whoever sits in front of it
sealed class Shot
{
    public const float Flight = 0.6f;
    public readonly Snowball Ball = new();
    public float X0, Y0, X1, Y1, Since;
}

/// … and what is left of it on the glass: it sticks, slides down and melts
sealed class GlassSnow
{
    public const float Life = 3.8f, Span = 1.5f;     // Shape covers -Span … Span in both directions, 1 = the splat's radius
    public const int Grid = 96;
    public float X, Y, R, Since;
    public readonly float[] Shape = new float[Grid * Grid];     // how thick the snow is (negative = none)
    public readonly float[] Tone = new float[Grid * Grid];      // light and shade
    public readonly float[] Drips = new float[Grid];            // how far each column runs down

    public GlassSnow()
    {
        // a ragged lump with short tongues where the snow squirted outwards, and a few crumbs around it
        var waves = new (float n, float at, float high)[] { (3, Rnd.F(0, 6), 0.05f), (5, Rnd.F(0, 6), 0.06f), (8, Rnd.F(0, 6), 0.05f), (12, Rnd.F(0, 6), 0.02f) };
        var tongues = new List<(float a, float wide, float far)>();
        for (int i = 0; i < 8; i++) tongues.Add((i * MathF.Tau / 8 + Rnd.F(-0.3f, 0.3f), Rnd.F(0.12f, 0.2f), Rnd.F(0.06f, 0.36f)));
        var crumbs = new List<(float x, float y, float r)>();
        for (int i = 0; i < 12; i++)
        {
            float a = Rnd.F(0, MathF.Tau), d = Rnd.F(1.0f, 1.42f);
            crumbs.Add((MathF.Cos(a) * d, MathF.Sin(a) * d, Rnd.F(0.02f, 0.07f)));
        }
        var bumps = new (float x, float y, float at)[7];
        for (int i = 0; i < bumps.Length; i++)       // waves from all directions, or it would look striped
        {
            float a = (i + Rnd.F(0.2f, 0.8f)) * MathF.PI / bumps.Length, n = Rnd.F(6, 10);
            bumps[i] = (MathF.Cos(a) * n, MathF.Sin(a) * n, Rnd.F(0, 6));
        }
        // its outline, once around: the lump itself, and with the tongues
        const int Around = 512;
        var outline = new (float core, float edge)[Around + 1];
        for (int i = 0; i <= Around; i++)
        {
            float a = i * MathF.Tau / Around - MathF.PI, core = 0.74f;
            foreach (var (n, at, high) in waves) core += high * MathF.Sin(n * a + at);
            float edge = core;
            foreach (var (at, wide, far) in tongues)
            {
                float off = MathF.IEEERemainder(a - at, MathF.Tau) / wide;
                edge += far * MathF.Exp(-off * off);
            }
            outline[i] = (core, edge);
        }
        for (int j = 0; j < Grid; j++)
            for (int i = 0; i < Grid; i++)
            {
                float u = (i / (Grid - 1f) * 2 - 1) * Span, v = (j / (Grid - 1f) * 2 - 1) * Span, d = MathF.Sqrt(u * u + v * v), lump = 0, slope = 0;
                var (core, edge) = outline[(int)((MathF.Atan2(v, u) + MathF.PI) / MathF.Tau * Around)];
                foreach (var (x, y, at) in bumps)
                {
                    var (sin, cos) = MathF.SinCos(u * x + v * y + at);
                    lump += sin / 4;
                    slope += cos * (x + y) / 4;                  // towards the light or away from it
                }
                // thick in the middle, a thin layer further out: that melts first
                float inside = MathF.Max(0, core - d), deep = MathF.Min(edge - d, 0.07f + inside * 0.8f + 0.12f * lump * MathF.Min(1, inside * 5));
                Tone[j * Grid + i] = 0.72f - 0.026f * slope - 0.10f * (u + v);
                foreach (var (x, y, r) in crumbs) deep = MathF.Max(deep, r - MathF.Sqrt((u - x) * (u - x) + (v - y) * (v - y)));
                Shape[j * Grid + i] = deep;
            }
        for (int n = 0; n < 5; n++)
        {
            float at = Rnd.F(0.25f, 0.75f) * Grid, wide = Rnd.F(2.5f, 4.5f), far = Rnd.F(0.4f, 1);
            for (int i = 0; i < Grid; i++) Drips[i] = MathF.Max(Drips[i], far * MathF.Exp(-(i - at) * (i - at) / (2 * wide * wide)));
        }
    }
}

sealed partial class SnowWorld
{
    public readonly List<Shot> Shots = new();
    public readonly List<GlassSnow> Splats = new();
    public readonly List<(float x, float y, float since, float size)> Hearts = new();
    public Pal HeldPal { get; private set; }                    // hanging from the mouse
    float holdX, holdVx, holdVy, heldSince, heldX, heldY;
    Pal hoverPal, stroked;
    float palHover, rub, handX = float.NaN, handY;
    int turns, side;
    float nextFight = 25, nextFetch = 12;
    bool midnightCall;
    public const float ThrowTime = 1.15f, ThrowAt = 0.6f, PigThrowAt = 2.2f, HeartTime = 1.5f;
    const float Reach = 34;                                     // this close to a present it can open it

    static bool Settled(Pal k) => k.On != null && k.State is PalState.Walk or PalState.Stand or PalState.Sit;

    void StepPlay(float dt, float mx, float my)
    {
        var over = PalAt(mx, my);
        palHover = over != null && over == hoverPal ? palHover + dt : 0;
        hoverPal = over;
        Stroke(dt, mx, my);
        if (t >= nextFight) StartFight();
        for (int i = Shots.Count - 1; i >= 0; i--)
        {
            var o = Shots[i];
            if (t < o.Since + Shot.Flight) continue;
            Shots.RemoveAt(i);
            Splats.Add(new GlassSnow { X = o.X1, Y = o.Y1, R = 54, Since = t });
            for (int n = 0; n < 16; n++) SpawnClump(o.X1 + Rnd.F(-34, 34), o.Y1 + Rnd.F(-30, 30), Rnd.F(-190, 190), Rnd.F(-230, 40), BurstId, front: true);
        }
        Splats.RemoveAll(o => t >= o.Since + GlassSnow.Life);
        Hearts.RemoveAll(o => t >= o.since + HeartTime);
    }

    void StopPlaying()
    {
        HeldPal = hoverPal = stroked = null;
        Shots.Clear();
        Splats.Clear();
        Hearts.Clear();
    }

    /// The things only the ones on top can do. False = it is doing something else
    bool StepPlay(Pal k, float dt)
    {
        float up = t - k.Since;
        bool done = t >= k.Until;
        switch (k.State)
        {
            case PalState.Roll: PalRolls(k); if (done && k.On != null) { k.Angle = 0; Next(k, PalState.Dizzy, 1.8f, 2.4f); } return true;
            case PalState.Dizzy: if (done) Next(k, PalState.Stand, 3, 5); return true;
            case PalState.Purr: if (done) { Next(k, PalState.Stand, 4, 7); k.Hello = true; } return true;
            case PalState.Throw:
                if (k.Loaded && up >= ThrowAt) { k.Loaded = false; Fling(k, k.X - k.Dir * 36, k.Y - 50, k.Foe); k.Foe = null; }
                if (done) Next(k, PalState.Stand, 3, 6);
                return true;
            case PalState.Fetch: Fetches(k, dt); return true;
            case PalState.Unwrap:
                if (!done) return true;
                if (!Gifts.Contains(k.Goal)) { Next(k, PalState.Stand, 3, 6); return true; }
                Open(k.Goal);
                PalJumps(k, k.Dir, 0, -330, null, scared: false);                // hooray!
                return true;
        }
        return false;
    }

    // MARK: Picking one up

    /// Over the desktop one can be picked up right away. In front of a window the mouse has to rest on it for a moment first,
    /// so quick clicks still reach the window.
    bool CanPickUp(float mx, float my) => palHover >= Cfg.SantaGrabDelay && PalAt(mx, my) is { Peeks: false, On: not null };

    bool PickUp(float mx, float my)
    {
        if (PalAt(mx, my) is not { Peeks: false, On: not null } k) return false;
        Next(k, PalState.Held, 9, 9);
        k.On = null;
        k.HoldUp = k.Y - my;
        k.Angle = k.Spin = 0;
        k.RunUntil = 0;
        HeldPal = k;
        holdX = k.X - mx;
        holdVx = holdVy = 0;
        (heldSince, heldX, heldY) = (t, mx, my);
        return true;
    }

    /// It hangs from the mouse, swings, and kicks its legs
    void Dangle(Pal k, float dt, float mx, float my)
    {
        if (k != HeldPal) { LetGo(k, 0, 0); return; }
        holdX *= MathF.Exp(-8 * dt);
        if (t > heldSince + 0.15f) k.HoldUp += (82 - k.HoldUp) * (1 - MathF.Exp(-10 * dt));     // by its hat
        float x = Math.Clamp(mx + holdX, 20, MathF.Max(20, W - 20)), y = my + k.HoldUp;
        if (dt > 0)
        {
            holdVx = holdVx * 0.7f + (x - k.X) / dt * 0.3f;
            holdVy = holdVy * 0.7f + (y - k.Y) / dt * 0.3f;
        }
        k.X = x;
        k.Y = y;
        k.Spin += ((Math.Clamp(holdVx * 0.001f, -0.7f, 0.7f) - k.Angle) * 90 - k.Spin * 6) * dt;
        k.Angle += k.Spin * dt;
        k.Steps += (90 + MathF.Min(120, MathF.Abs(holdVx) * 0.2f)) * dt;
    }

    void DropPal()
    {
        var k = HeldPal;
        // just a click: it takes fright
        if (t - heldSince < 0.25f && MathF.Abs(k.X - holdX - heldX) + MathF.Abs(k.Y - k.HoldUp - heldY) < 8)
        {
            HeldPal = null;
            int away = heldX < k.X ? 1 : -1;
            PalJumps(k, away, away * 45, -330, null);
        }
        else LetGo(k, holdVx, holdVy);
    }

    void LetGo(Pal k, float vx, float vy)
    {
        HeldPal = null;
        if (vx * vx + vy * vy > 420 * 420)                      // thrown: head over heels
        {
            Next(k, PalState.Tumble, 9, 9);
            k.Vx = Math.Clamp(vx * 0.9f, -1000, 1000);
            k.Vy = Math.Clamp(vy * 0.9f, -1000, 1000);
            k.Spin = (vx < 0 ? -1 : 1) * Math.Clamp(MathF.Abs(vx) / 45, 7, 15);
            return;
        }
        // its feet are a little below the edge of a window: that is where it was meant to go
        foreach (var w in Order)
            if (Piles.TryGetValue(w.Id, out var p) && k.Y > p.TopY && k.Y < p.TopY + 40 && Free(p, k.X, 4)) { k.Y = p.TopY - 1; vy = 0; break; }
        PalJumps(k, k.Dir, vx * 0.5f, vy * 0.5f, null, scared: false);
    }

    /// Down it comes, and rolls on for a turn or so. Over the edge of the window it just keeps falling.
    void TouchDown(Pal k)
    {
        int way = k.Spin < 0 ? -1 : 1;
        k.RollFrom = k.Angle % MathF.Tau;
        k.RollTo = way * MathF.Tau * MathF.Ceiling((k.RollFrom * way + 0.65f * MathF.Tau) / MathF.Tau);
        float time = Math.Clamp(2 * MathF.Abs(k.RollTo - k.RollFrom) / MathF.Abs(k.Spin), 0.7f, 1.5f);
        k.Angle = k.RollFrom;
        Next(k, PalState.Roll, time, time);
    }

    void PalRolls(Pal k)
    {
        float u = Math.Clamp((t - k.Since) / (k.Until - k.Since), 0, 1), angle = k.RollFrom + (k.RollTo - k.RollFrom) * (1 - (1 - u) * (1 - u));
        float x = k.X + (angle - k.Angle) * 27;
        int way = k.RollTo < k.RollFrom ? -1 : 1;
        k.Angle = angle;
        k.X = Math.Clamp(x, 30, MathF.Max(30, W - 30));
        if (!Free(k.On, k.X, 3))
        {
            Next(k, PalState.Tumble, 9, 9);
            (k.Ignore, k.IgnoreUntil) = (k.On, t + 0.35f);
            k.On = null;
            k.Vx = way * 130;
            k.Vy = -40;
            k.Spin = way * 7;
            return;
        }
        int c = k.On.Col(k.X);
        if (u < 0.8f && k.On.H[c] > 2) { k.On.H[c] -= 0.4f; k.On.Dirty = true; }
        k.Y = SnowTop(k.On, k.X) + 1;
    }

    // MARK: Stroking

    /// Move the mouse back and forth over one's head and it shuts its eyes with delight. It even calms the pig.
    void Stroke(float dt, float mx, float my)
    {
        float dx = float.IsNaN(handX) ? 0 : mx - handX;
        (handX, handY) = (mx, my);
        Pal k = null;
        if (HeldPal == null && dragBall == null && !sleighDrag)
            k = Pals.FindLast(o =>
            {
                if (o.On == null || o.State is PalState.Rise or PalState.Sink or PalState.Roll) return false;
                var (half, tall) = Render.PalSize[o.Look];
                tall -= Render.PalDip(o, t - o.Since);
                return MathF.Abs(mx - o.X) < half + 8 && my > o.Y - tall - 10 && my < o.Y - tall * 0.42f;
            });
        if (k != stroked) { stroked = k; rub = 0; turns = side = 0; }
        if (k == null) return;
        rub = MathF.Min(150, MathF.Max(0, rub - 50 * dt) + MathF.Min(MathF.Abs(dx), 30));
        if (rub <= 0) turns = side = 0;
        if (MathF.Abs(dx) > 0.5f && MathF.Sign(dx) != side) { side = MathF.Sign(dx); turns++; }
        if (turns < 3 || rub < 45) return;                      // only passing by
        if (k.State != PalState.Purr) { Next(k, PalState.Purr, 1.2f, 1.2f); k.Hits = 0; k.HeartAt = t; }
        k.Until = MathF.Max(k.Until, t + 1.1f);
        if (t < k.HeartAt) return;
        k.HeartAt = t + 0.3f;
        Hearts.Add((k.X + Rnd.F(-24, 24), k.Y - Render.PalSize[k.Look].tall + Rnd.F(-6, 10), t, Rnd.F(10, 15)));
    }

    // MARK: Snowball fights

    void StartFight()
    {
        nextFight = t + 3;
        var able = Pals.FindAll(k => !k.Peeks && Settled(k));
        if (able.Count == 0) return;
        var k = able[Rnd.Pick(able.Count)];
        bool santa = SleighOn && !sleighDrag && t >= hatBackAt && SleighX > 60 && SleighX < W - 60
                     && MathF.Abs(SleighX - k.X) < 520 && MathF.Abs(SleighY - k.Y) < 420;
        var foes = Pals.FindAll(o => o != k && Settled(o) && MathF.Abs(o.X - k.X) is > 80 and < 900);
        if (foes.Count == 0 && !santa) return;
        ThrowsAt(k, foes.Count == 0 || santa && Rnd.F(0, 1) < 0.3f ? null : foes[Rnd.Pick(foes.Count)]);
        nextFight = t + (Party ? Rnd.F(4, 8) : Rnd.F(35, 80));
    }

    /// null = Santa
    void ThrowsAt(Pal k, Pal foe)
    {
        Next(k, PalState.Throw, ThrowTime, ThrowTime);
        k.Foe = foe;
        k.Loaded = true;
        k.Dir = (foe?.X ?? SleighX) > k.X ? -1 : 1;             // its waving arm is on the other side of where it would walk
    }

    void Fling(Pal by, float x, float y, Pal foe)
    {
        if (foe != null && !Pals.Contains(foe)) return;
        (float x, float y) Target(float time) => foe != null
            ? (foe.X + (foe.State == PalState.Walk ? foe.Dir * 26 * time : 0), foe.Y - 40)
            : (SleighX + SleighVx * time, SleighY - 38 + SleighVy * time);
        var (tx, ty) = Target(0);
        float flight = Math.Clamp(MathF.Sqrt((tx - x) * (tx - x) + (ty - y) * (ty - y)) / 520, 0.5f, 1.1f), vx = 0, vy = 0;
        foreach (float slower in new[] { 1, 1.3f, 1.6f, 0.8f, 1 })             // higher, if there is a window in the way
        {
            float time = flight * slower;
            (tx, ty) = Target(time);
            vx = (tx - x) / time;
            vy = (ty - y) / time - Cfg.Gravity * time / 2;
            if (Clear(x, y, vx, vy, time)) break;
        }
        var b = new Snowball { X = x, Y = y, R = 9, By = by };
        b.Drop(vx, vy);
        Balls.Add(b);
    }

    bool Clear(float x, float y, float vx, float vy, float time)
    {
        for (float q = 0; q < time - 0.08f; q += 1 / 60f)
        {
            float before = y + 9;
            vy += Cfg.Gravity / 60;
            x += vx / 60;
            y += vy / 60;
            if (vy > 0 && LandingSurface(x, before, y + 9) != null) return false;
        }
        return true;
    }

    /// The pig gets even with whoever hit it: a friend, or the one holding the mouse
    void PigThrows(Pal k)
    {
        k.Loaded = false;
        float x = k.X, y = k.Y - 78;
        if (k.Foe != null) { Fling(k, x, y, k.Foe); k.Foe = null; return; }
        Shots.Add(new Shot
        {
            X0 = x, Y0 = y, Since = t,
            X1 = Math.Clamp(handX, 50, MathF.Max(50, W - 50)), Y1 = Math.Clamp(handY, 50, MathF.Max(50, H - 90)),
        });
    }

    // MARK: Presents

    /// Is there a present further along? Off it runs
    bool GoesForPresent(Pal k)
    {
        if (t < nextFetch) return false;
        Gift best = null;
        foreach (var g in Gifts)
        {
            float far = MathF.Abs(g.X - k.X);
            if (g.On != k.On || g.Hidden || far > 420 || best != null && far > MathF.Abs(best.X - k.X)) continue;
            bool open = !Pals.Exists(o => o.Goal == g);
            for (float x = MathF.Min(g.X, k.X); open && x < MathF.Max(g.X, k.X); x += 12) open = Free(k.On, x, 3);
            if (open) best = g;
        }
        if (best == null) return false;
        nextFetch = t + (Party ? Rnd.F(5, 9) : Rnd.F(25, 50));
        Next(k, PalState.Fetch, 6, 6);
        k.Goal = best;
        return true;
    }

    void Fetches(Pal k, float dt)
    {
        var g = k.Goal;
        if (!Gifts.Contains(g) || g.On != k.On || g.Hidden || t >= k.Until) { Next(k, PalState.Stand, 2, 4); return; }
        float way = g.X - k.X;
        if (way != 0) k.Dir = MathF.Sign(way);
        if (MathF.Abs(way) > Reach) { PalSteps(k, MathF.Min(130 * dt, MathF.Abs(way) - Reach + 0.5f)); return; }
        Next(k, PalState.Unwrap, 0.9f, 0.9f);
        k.Goal = g;
        g.ShakenUntil = k.Until;
    }

    // MARK: Midnight

    /// When Christmas begins they all come out by themselves, just in time to jump at the stroke of midnight
    void PalsAtMidnight()
    {
        if (midnightCall || !PalsOn || ShowTime < -3.4f) return;
        midnightCall = true;
        CallPals(MathF.Max(-ShowTime, 2.2f));
    }
}

unsafe static partial class Render
{
    /// A snowball in a friend's hand
    static void Handful(uint* buf, int bw, int bh, float x, float y, float r)
    {
        Circle(buf, bw, bh, x, y, r, 0.80f, 0.86f, 0.95f);
        Circle(buf, bw, bh, x - r * 0.14f, y - r * 0.16f, r * 0.8f, 1, 1, 1);
    }

    static void Heart(uint* buf, int bw, int bh, float cx, float cy, float size, float alpha)
    {
        // signed distance to a heart one unit tall, its tip at (0, 0)
        static float Dist(float x, float y)
        {
            x = MathF.Abs(x);
            if (x + y > 1) return MathF.Sqrt((x - 0.25f) * (x - 0.25f) + (y - 0.75f) * (y - 0.75f)) - 0.35355f;
            float m = 0.5f * MathF.Max(x + y, 0), a = x * x + (y - 1) * (y - 1), b = (x - m) * (x - m) + (y - m) * (y - m);
            return MathF.Sqrt(MathF.Min(a, b)) * MathF.Sign(x - y);
        }
        float rim = size * 0.13f;
        void Shape(float grow, float a, float r, float g, float b) =>
            Fill(buf, bw, bh, cx - size * 0.8f, cy - size * 0.8f, cx + size * 0.8f, cy + size * 0.8f,
                 (x, y) => Dist((x - cx) / size, (cy + size * 0.55f - y) / size) * size - grow, a, r, g, b);
        Shape(rim, alpha * 0.85f, 1, 1, 1);
        Shape(0, alpha, 0.94f, 0.42f, 0.50f);
    }

    static void OnTheGlass(uint* buf, int bw, int bh, GlassSnow o, float t, float s)
    {
        float up = t - o.Since, u = up / GlassSnow.Life;
        float R = o.R * s * (up < 0.12f ? 0.55f + 0.5f * up / 0.12f : 1 + 0.05f * MathF.Max(0, 1 - (up - 0.12f) / 0.12f));
        float slide = MathF.Max(0, up - 0.7f), cx = o.X * s, cy = (o.Y + 13 * MathF.Pow(slide, 1.5f)) * s;
        float melt = 0.42f * MathF.Pow(Math.Clamp((up - 1.1f) / (GlassSnow.Life - 1.1f), 0, 1), 1.4f), alpha = 0.97f * Math.Clamp((1 - u) / 0.14f, 0, 1);
        float run = 0.75f * Ease(slide / 2.2f), soft = 1.2f / R;
        int x0 = Math.Max(0, (int)(cx - R * GlassSnow.Span)), x1 = Math.Min(bw - 1, (int)(cx + R * GlassSnow.Span));
        int y0 = Math.Max(0, (int)(cy - R * GlassSnow.Span)), y1 = Math.Min(bh - 1, (int)(cy + R * GlassSnow.Span * (1 + run)));
        const int G = GlassSnow.Grid;
        const float K = (G - 1) / (2 * GlassSnow.Span);
        for (int y = y0; y <= y1; y++)
        {
            uint* row = buf + (long)y * bw;
            float dy = (y + 0.5f - cy) / R;
            for (int x = x0; x <= x1; x++)
            {
                float gx = ((x + 0.5f - cx) / R + GlassSnow.Span) * K;
                int i = (int)gx;
                if (i < 0 || i >= G - 1) continue;
                float fx = gx - i;
                float gy = ((dy > 0 ? dy / (1 + run * (o.Drips[i] + (o.Drips[i + 1] - o.Drips[i]) * fx)) : dy) + GlassSnow.Span) * K;     // the drips get longer
                int j = (int)gy;
                if (j < 0 || j >= G - 1) continue;
                float fy = gy - j;
                int at = j * G + i;
                float top = o.Shape[at] + (o.Shape[at + 1] - o.Shape[at]) * fx, low = o.Shape[at + G] + (o.Shape[at + G + 1] - o.Shape[at + G]) * fx;
                float deep = top + (low - top) * fy - melt, cover = Math.Clamp(0.5f + deep / (2 * soft), 0, 1);
                if (cover <= 0) continue;
                // lumpy, lit from the top left, with a soft shade along its edge
                float bright = o.Tone[at] + (o.Tone[at + 1] - o.Tone[at]) * fx;
                bright += (o.Tone[at + G] + (o.Tone[at + G + 1] - o.Tone[at + G]) * fx - bright) * fy;
                float light = Math.Clamp(bright - 0.4f * MathF.Max(0, 1 - deep / 0.06f), 0, 1);
                Blend(row + x, cover * alpha, 0.80f + 0.19f * light, 0.87f + 0.13f * light, 0.96f + 0.04f * light);
            }
        }
    }

    /// Everything that is in front of all the rest
    static void InFront(uint* buf, int bw, int bh, SnowWorld w, float s)
    {
        if (w.HeldPal != null) Friend(buf, bw, bh, w.HeldPal, w.Time, s);
        foreach (var (x, y, since, size) in w.Hearts)
        {
            float u = (w.Time - since) / SnowWorld.HeartTime;
            Heart(buf, bw, bh, (x + 5 * MathF.Sin(u * 7 + x)) * s, (y - 46 * u) * s, size * s * Ease(u / 0.15f), 0.95f * Ease((1 - u) / 0.4f));
        }
        foreach (var o in w.Splats) OnTheGlass(buf, bw, bh, o, w.Time, s);
        foreach (var o in w.Shots)
        {
            float u = Math.Clamp((w.Time - o.Since) / Shot.Flight, 0, 1);
            o.Ball.X = o.X0 + (o.X1 - o.X0) * u;
            o.Ball.Y = o.Y0 + (o.Y1 - o.Y0) * u - 130 * u * (1 - u);
            o.Ball.R = 8 + 28 * u * u;                          // it comes closer and closer
            o.Ball.Rot = u * 9;
            Ball(buf, bw, bh, o.Ball, s);
        }
    }
}
