// WinterIsComing for Windows — snow on your desktop.
// Snow piles up on top of windows and on the taskbar, and flies off when you drag a window.
// Roll snowballs by sliding the mouse over the snow, push them, carry them, stack three into a snowman,
// hang fairy lights on your windows, and watch Santa fly his sleigh across the whole sky:
// he flies by himself (grab him, throw him, hit him with a snowball), drops presents with four different
// surprises inside, and the decorated trees shake off their snow when you click them.
// Pure Win32 + a tiny software renderer: no WinForms, no extra packages.
//
// Run:     dotnet run -c Release
// Build:   dotnet publish -c Release -r win-x64   (or win-arm64) --self-contained -p:PublishSingleFile=true
// A Santa hat appears in the system tray (bottom right): pause / snow amount / fairy lights / clear / how to play / quit.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace WinterIsComing;

// MARK: - Settings (feel free to tweak)

static class Cfg
{
    public static int TargetFlakes = 260;          // number of flakes falling at the same time
    public const float ColW = 3;                   // width of one column of the snow height map
    public const float WindowPileMax = 16;         // max snow height on top of a window
    public const float GroundPileMax = 34;         // max snow height at the bottom of the screen
    public const float TaskbarPileMax = 18;        // max snow height on the taskbar
    public const float TaskbarGain = 2.0f;         // snow on the taskbar builds up this much faster
    public const float Gravity = 900;              // gravity for snow sliding off
    public const float PollInterval = 1f / 30f;    // how often window positions are checked (s)
    public const int MaxClumps = 900;              // max number of falling snow clumps at once
    public const float FallSpeed = 1.5f;           // falling speed multiplier
    public const bool FlakesInFront = true;        // some of the smallest flakes fall in front of windows
    public const float InFrontFraction = 0.4f;     // share of the smallest layer that falls in front
    public const int FrameMs = 16;                 // timer interval (~60 fps)
    public const float BallStartRadius = 3;        // a new snowball starts this small
    public const float BallMaxRadius = 28;         // and stops growing at this size
    public const int MaxBalls = 20;                // oldest resting snowballs are removed beyond this
    public const float LightSpacing = 22;          // distance between fairy light bulbs
    public const float LightSpan = 120;            // distance between the points where the wire is "hooked"
    public const float LightSag = 9;               // how far the wire droops between hooks
    public const float LightInset = 14;            // keep clear of the window's rounded corners
    public const float BulbGlow = 19;              // size of a bulb's soft glow
    public const float BulbCore = 5.5f;            // size of a bulb's bright center
    public const float SantaCrossSec = 9;          // seconds Santa takes to fly across the screen
    public const float SantaTurn = 1.7f;           // how quickly the sleigh curves toward its next waypoint
    public const float SantaHalfW = 78;            // size of the sleigh picture around its position
    public const float SantaH = 78;
    public const float SantaGrabDelay = 0.3f;      // rest the mouse on Santa this long to grab him; quicker clicks pass through
    public const float HatOffSec = 5;              // how long he flies without his hat after a snowball hit
    public const float GiftEveryMin = 2.2f;        // seconds between presents dropped in flight
    public const float GiftEveryMax = 5.5f;
    public const float GiftFallDrag = 420;         // presents fall gently, dragging against the air
    public const float GiftFallMax = 240;          // terminal falling speed
    public const int MaxGifts = 14;                // oldest presents on the ground vanish first
    public const float SurpriseGlowSec = 5;        // how long the trees shine after a "lights" present
    public const int MaxSnowmen = 4;               // presents stop bringing snowmen when this many are standing
    public const float StrandPullSec = 2.4f;       // time it takes to pull the string of stars across the screen
    public const float ShowSec = 12;               // how long the fireworks go on at midnight on Christmas Eve
    public const float GreetingSec = 20;           // … and how long the greeting stays up
    public const float CrystalShare = 0.15f;       // share of the near flakes that are six-armed crystals
    public const float GustSpeed = 190;            // how fast a gust of wind carries the snow sideways
    public const int MaxParticles = 640;           // firework sparks on screen at once
}

// Three depth layers: far = small, faint, slow; near = big, bright, fast
readonly record struct Layer(float SizeMin, float SizeMax, float SpeedMin, float SpeedMax,
                             float AlphaMin, float AlphaMax, float SwayMin, float SwayMax, float Wind);

static class Rnd
{
    static readonly Random R = new();
    public static float F(float a, float b) => a + (float)R.NextDouble() * (b - a);
    /// One of n things: 0 … n - 1
    public static int Pick(int n) => R.Next(n);
}

// MARK: - Flake

sealed class Flake
{
    public float X, Y, Vx, Vy;
    public float Size = 4, Alpha = 1;
    public float SwayAmp, SwayFreq = 1, Phase, WindFactor = 1;
    public int Layer;                // 0 far, 1 middle, 2 near
    public bool Clump;               // sliding off a surface (affected by gravity)
    public bool InFront;             // falls in front of windows
    public long IgnoreId = -1;       // don't land right back on the surface it came from
    public float IgnoreUntil;
    public int Crystal;              // 0 = a soft round flake, 1 … 3 = a six-armed crystal
    public float Spin;               // how fast a crystal turns
}

// MARK: - Snow pile (a height map drawn as a smooth white mound). y grows downwards.

sealed class Pile
{
    public float MinX, TopY;          // TopY = the edge the snow sits on
    public readonly float Width, MaxH;
    public readonly float[] H, Caps;  // current height / max height per column
    public readonly bool[] Occ;       // column hidden behind a window in front
    public bool Dirty;

    public Pile(float minX, float topY, float width, float maxH)
    {
        MinX = minX; TopY = topY; Width = width; MaxH = maxH;
        int n = Math.Max(1, (int)MathF.Ceiling(width / Cfg.ColW));
        H = new float[n]; Caps = new float[n]; Occ = new bool[n];
        for (int i = 0; i < n; i++)
        {
            float edgeDist = MathF.Min(i + 0.5f, n - i - 0.5f) * Cfg.ColW;
            float t = MathF.Min(1, edgeDist / (maxH * 2.2f));
            Caps[i] = maxH * MathF.Sqrt(t);   // taper at both ends so it looks rounded
        }
    }

    public int Count => H.Length;
    public float Total { get { float s = 0; foreach (var h in H) s += h; return s; } }
    public int Col(float x) { int c = (int)MathF.Floor((x - MinX) / Cfg.ColW); return c >= 0 && c < Count ? c : -1; }
    public float ColX(int c) => MinX + (c + 0.5f) * Cfg.ColW;
    public float Surface(int c) => TopY - H[c];

    static readonly (int, float)[] Spread = { (0, 1), (-1, .75f), (1, .75f), (-2, .45f), (2, .45f), (-3, .2f), (3, .2f) };

    public void Add(int c, float amount)
    {
        foreach (var (o, w) in Spread)
        {
            int i = c + o;
            if (i < 0 || i >= Count || Occ[i]) continue;
            H[i] = MathF.Min(Caps[i], H[i] + amount * w);
        }
        Dirty = true;
    }

    // Let snow slump sideways where the slope is too steep
    public void Relax()
    {
        if (!Dirty) return;
        bool moved = false;
        for (int i = 0; i < Count - 1; i++)
        {
            if (Occ[i] || Occ[i + 1]) continue;
            float d = H[i] - H[i + 1];
            if (MathF.Abs(d) > 1f)
            {
                float m = (MathF.Abs(d) - 1f) * 0.3f * MathF.Sign(d);
                H[i] = Math.Clamp(H[i] - m, 0, Caps[i]);
                H[i + 1] = Math.Clamp(H[i + 1] + m, 0, Caps[i + 1]);
                if (MathF.Abs(m) > 0.02f) moved = true;
            }
        }
        Dirty = moved;
    }

    public void Clear() { Array.Clear(H); Dirty = true; }
}

record struct Win(long Id, float L, float T, float R, float B)
{
    public float Width => R - L;
    public bool Contains(float x, float y) => x >= L && x < R && y >= T && y < B;
}

// MARK: - Snowball

// A little grey-blue speck on the ball's surface; specks turn with the ball so you can see it roll
readonly record struct Speck(float Ang, float Dist, float Size, float Alpha);

sealed class Snowball
{
    public float X, Y, R = Cfg.BallStartRadius;   // center (y down) and radius
    public float Vx, Vy, Rot;
    public float GrowTo;           // > R while a snowman from a present is popping up
    public Pile Pile;              // the surface it rests on (null while falling, dragged or stacked)
    public Snowball Below;         // the ball it is stacked on (snowman), if any
    public bool Falling, Dragging, Hidden;
    public Pal By;                 // the little friend who threw it
    public int Decor;              // 0 = plain, 1 = snowman head, 2 = snowman body
    public readonly Speck[] Specks;

    public Snowball()
    {
        Rot = Rnd.F(0, 6.28f);
        var list = new List<Speck>();
        while (list.Count < 18)
        {
            float d = MathF.Sqrt(Rnd.F(0, 1)) * 0.86f, size = Rnd.F(0.025f, 0.06f);
            if (d + size < 0.9f) list.Add(new Speck(Rnd.F(0, 6.28f), d, size, Rnd.F(0.25f, 0.55f)));
        }
        Specks = list.ToArray();
    }

    public void Drop(float vx, float vy)
    {
        Falling = true;
        Dragging = false;
        Pile = null;
        Below = null;
        Vx = vx; Vy = vy;
    }
}

// MARK: - Christmas tree

sealed class XmasTree
{
    public float X, Size;
    public int Look;                  // which of the tree pictures (shape + bauble colors)
    public int Seed;
    public float Shake, Bright;       // 1 → 0 after a click / when a present lights all the trees
    public float Half => 54 * Render.TreeShape(Look).w * Size * Render.TreeUnit;     // half its width at the bottom
    public float Height => 168 * Render.TreeShape(Look).h * Size * Render.TreeUnit;
}

// MARK: - Presents Santa drops while flying

sealed class Gift
{
    public float X, Y, Vx, Vy, Size = 26;
    public int Wrap;                  // which wrapping paper (0 … Render.GiftWraps - 1)
    public Pile On;                   // the snow it rests on: the ground or a window top (null while falling)
    public bool Landed => On != null;
    public bool Hidden;               // behind a window in front
    public Pile Ignore;               // just shaken off this window: don't land right back on it
    public float IgnoreUntil;
    public float ShakenUntil;         // a little friend is opening it
    public float Phase = Rnd.F(0, 6.28f);
}

// MARK: - Santa's hat, after a snowball knocked it off

sealed class FlyingHat
{
    public float X, Y, Vx, Vy, Angle, Spin;
    public bool Landed;
}

// MARK: - Firework sparks (a present bursting open)

sealed class Particle
{
    public float X, Y, Vx, Vy;
    public float Life, Max, Size;
    public float R, G, B;
    public bool Trail;                // draw a short streak behind this spark
}

// MARK: - Fairy lights

sealed class Bulb
{
    public readonly float Phase = Rnd.F(0, 6.28f), Speed = Rnd.F(1.2f, 3.0f);
    public int Color;
    public float X, Y;
    public bool Hidden;
}

/// A string of fairy lights hanging just below the top edge of one window
sealed class LightString
{
    public static readonly (float r, float g, float b)[] Colors =
    {
        (1.00f, 0.10f, 0.12f),   // red
        (1.00f, 0.62f, 0.00f),   // amber
        (0.05f, 0.95f, 0.20f),   // green
        (0.10f, 0.42f, 1.00f),   // blue
        (1.00f, 0.15f, 0.62f),   // pink
    };
    public const float SwingTime = 1.4f;

    public Win Rect;
    public float HungAt;         // when this string was hung up
    public float Swing, Sway;    // extra droop while it bounces / sideways swing of the bulbs
    public readonly List<Bulb> Bulbs = new();
    public readonly List<(float x, float y, bool hidden)> Wire = new();

    public bool Animating(float t) => t - HungAt < SwingTime;

    /// Just after being hung, the string bounces and the bulbs swing, then settle down (a damped wobble)
    public void UpdateSwing(float t)
    {
        float tau = t - HungAt;
        if (tau >= SwingTime) { Swing = 0; Sway = 0; return; }
        float e = MathF.Exp(-4.0f * tau);
        Swing = 0.9f * e * MathF.Sin(13 * tau);
        Sway = 3.5f * e * MathF.Sin(9.5f * tau);
    }

    /// Bulbs light up one after another from left to right as the string is hung
    public float Reveal(int i, float t) => Math.Clamp((t - HungAt - i * 0.015f) / 0.08f, 0, 1);

    /// Height of the wire at x: it droops between hooks like a real string of lights
    public float WireY(float x)
    {
        float x0 = Rect.L + Cfg.LightInset;
        float w = MathF.Max(1, Rect.Width - 2 * Cfg.LightInset);
        float span = w / MathF.Max(1, MathF.Round(w / Cfg.LightSpan, MidpointRounding.AwayFromZero));
        float f = Math.Clamp(((x - x0) / span) % 1, 0, 1);
        return Rect.T + 3 + Cfg.LightSag * (1 + Swing) * MathF.Sin(MathF.PI * f);
    }

    /// Follow the window; new bulbs are only made when its width changes
    public void Place(Win r, Func<float, float, bool> hidden)
    {
        Rect = r;
        float w = MathF.Max(0, r.Width - 2 * Cfg.LightInset);
        int count = Math.Max(2, (int)(w / Cfg.LightSpacing));
        if (Bulbs.Count != count)
        {
            Bulbs.Clear();
            for (int i = 0; i < count; i++) Bulbs.Add(new Bulb { Color = i % Colors.Length });
        }
        for (int i = 0; i < count; i++)
        {
            var b = Bulbs[i];
            float x = r.L + Cfg.LightInset + (i + 0.5f) * w / count;
            float dx = Sway * (0.6f + 0.4f * MathF.Sin(b.Phase));   // each bulb swings a little differently
            b.X = x + dx;
            b.Y = WireY(x) + 4;                                      // bulbs hang just under the wire
            b.Hidden = hidden(b.X, b.Y);
        }
        Wire.Clear();
        for (float x = r.L + Cfg.LightInset * 0.5f; x <= r.R - Cfg.LightInset * 0.5f; x += 4)
        {
            float y = WireY(x);
            Wire.Add((x, y, hidden(x, y)));
        }
    }
}

// MARK: - The snow world (all coordinates in logical pixels, y down)

sealed partial class SnowWorld
{
    static readonly Layer[] Layers =
    {
        new(1.8f, 3.0f, 22, 38,  0.30f, 0.50f, 5, 10,  0.5f),
        new(3.0f, 4.8f, 40, 65,  0.60f, 0.80f, 9, 16,  0.8f),
        new(4.8f, 7.5f, 70, 105, 0.85f, 1.00f, 14, 24, 1.1f),
    };

    public float W, H;
    public readonly List<Flake> Flakes = new();
    readonly Stack<Flake> pool = new();
    public readonly Dictionary<long, Pile> Piles = new();
    readonly Dictionary<long, Win> lastRect = new();
    public List<Win> Order = new();              // windows from front to back
    public Pile Ground;
    public bool GroundIsTaskbar;
    float pollAcc, t;
    const long GroundId = -2, BurstId = -3;

    public readonly List<Snowball> Balls = new();
    public readonly Dictionary<long, LightString> Lights = new();
    public bool LightsOn;
    public bool StrandsOn;            // the string of stars across the whole screen
    public float StrandsUp;           // seconds since they were switched on
    /// The moment Christmas begins: seconds since midnight (negative = counting down)
    public float ShowTime;
    public bool ShowOn;
    float nextRocket;
    Snowball activeBall, dragBall;
    float dragTx, dragTy, dragOx, dragOy, dragVx, dragVy;
    float lastMx = float.NaN;

    // Christmas decorations: trees along the bottom, and a sleigh that flies across the sky by itself
    public readonly List<XmasTree> Trees = new();
    public bool TreesOn = true, SleighOn = true;
    public float SleighX, SleighY, SleighVx, SleighVy;
    public int SleighDir = 1;
    public float SleighAngle;                 // nose up / down while climbing or diving, plus tumbling and wobbling
    public int SantaPose;                     // 0 driving, 1 waving, 2 hat knocked off
    public FlyingHat Hat;
    public readonly Queue<(float x, float y, float at)> Trail = new();   // golden dust behind the sleigh
    readonly List<(float x, float y)> route = new();                     // waypoints of the current pass over the screen
    int band, passDir = 1;                    // flying height of the last pass (0 high … 2 low) and its direction
    float sleighSpd = 180, tilt, tumble, wobble, waveUntil, hatBackAt, santaHover, trailAt;
    bool sleighDrag;                          // the user is holding the sleigh with the mouse
    float sDragOx, sDragOy, sDragVx, sDragVy;
    public readonly List<Gift> Gifts = new();
    public readonly List<Particle> Particles = new();
    float nextGiftAt = 2;
    readonly List<int> surprises = new();     // shuffled, so every kind of present comes up equally often
    readonly List<(float at, Action run)> later = new();

    public SnowWorld(float w, float h)
    {
        W = w; H = h;
        ResetGround(h, false);
        SleighX = w * 0.5f;
        SleighY = h * 0.30f;
        PlanPass();
        nextGiftAt = Rnd.F(1.5f, 3f);
        BuildTrees();
        for (int i = 0; i < Cfg.TargetFlakes; i++) SpawnFlake(Rnd.F(0, H));
    }

    public void Resize(float w, float h)
    {
        W = w; H = h;
        ResetGround(h, false);
        SleighX = Math.Clamp(SleighX, 80, MathF.Max(80, W - 80));
        SleighY = Math.Clamp(SleighY, Cfg.SantaH, MathF.Max(Cfg.SantaH, H * 0.75f));
        PlanPass();
        BuildTrees();
    }

    void ResetGround(float top, bool taskbar)
    {
        foreach (var b in Balls) if (Ground != null && b.Pile == Ground) b.Drop(0, 0);
        if (Ground != null) Release(Ground, 0, 0, GroundId);
        GroundIsTaskbar = taskbar;
        Ground = new Pile(0, top, W, taskbar ? Cfg.TaskbarPileMax : Cfg.GroundPileMax);
    }

    // Trees stand in the snow along the bottom of the screen, at fixed spots for a given width
    void BuildTrees()
    {
        Trees.Clear();
        int n = Math.Clamp((int)MathF.Round(W / 340f), 3, 7);
        var rng = new Random(1225);
        float spacing = W / n;
        for (int i = 0; i < n; i++)
        {
            float x = spacing * (i + 0.5f) + (float)(rng.NextDouble() - 0.5) * spacing * 0.6f;
            Trees.Add(new XmasTree
            {
                X = Math.Clamp(x, 60, MathF.Max(60, W - 60)),
                Look = i % Render.TreeLooks,
                Size = 0.82f + (float)rng.NextDouble() * 0.42f,
                Seed = rng.Next(1000, 9999),
            });
        }
    }

    public void ClearAll()
    {
        foreach (var p in Piles.Values) p.Clear();
        Ground.Clear();
        Balls.Clear();
        Gifts.Clear();
        Particles.Clear();
        later.Clear();
        ShowOn = false;
        Trail.Clear();
        Hat = null;
        activeBall = dragBall = null;
        sleighDrag = false;
        StopPlaying();
    }

    // MARK: Flake pool

    Flake Obtain()
    {
        var f = pool.Count > 0 ? pool.Pop() : new Flake();
        Flakes.Add(f);
        return f;
    }

    void Recycle(int i)
    {
        pool.Push(Flakes[i]);
        Flakes[i] = Flakes[^1];
        Flakes.RemoveAt(Flakes.Count - 1);
    }

    void SpawnFlake(float? y = null)
    {
        var f = Obtain();
        float r = Rnd.F(0, 1);
        int li = r < 0.40f ? 0 : (r < 0.68f ? 1 : 2);   // 40% far, 28% middle, 32% near
        var L = Layers[li];
        f.Layer = li;
        f.Clump = false;
        f.InFront = Cfg.FlakesInFront && li == 0 && Rnd.F(0, 1) < Cfg.InFrontFraction;
        f.IgnoreId = -1;
        f.Size = Rnd.F(L.SizeMin, L.SizeMax);
        f.Vx = 0;
        f.Vy = Rnd.F(L.SpeedMin, L.SpeedMax) * Cfg.FallSpeed;
        f.SwayAmp = Rnd.F(L.SwayMin, L.SwayMax);
        f.SwayFreq = Rnd.F(0.6f, 1.6f);
        f.Phase = Rnd.F(0, 6.28f);
        f.WindFactor = L.Wind;
        f.Alpha = Rnd.F(L.AlphaMin, L.AlphaMax);
        f.X = Rnd.F(-40, W + 40);
        f.Y = y ?? -Rnd.F(2, 30);
        f.Crystal = li == 2 && Rnd.F(0, 1) < Cfg.CrystalShare ? 1 + Rnd.Pick(3) : 0;
        if (f.Crystal > 0)
        {
            f.Size = 10 + 2 * Rnd.Pick(4);
            f.Vy *= 0.75f;                        // bigger, but light: it floats and slowly turns
            f.Spin = Rnd.F(-0.8f, 0.8f);
        }
    }

    /// front = in front of all windows (snow off a tree or Santa); otherwise it lands on or vanishes behind them
    void SpawnClump(float x, float y, float vx, float vy, long sourceId, bool front = false)
    {
        var f = Obtain();
        f.Clump = true;
        f.Crystal = 0;
        f.InFront = front;
        f.Layer = 2;
        f.Size = Rnd.F(2.5f, 5);
        f.Alpha = 0.95f;
        f.Vx = vx; f.Vy = vy;
        f.IgnoreId = sourceId;
        f.IgnoreUntil = t + 0.35f;
        f.X = x; f.Y = y;
    }

    // Turn a pile into falling clumps; (vx, vy) is the window's velocity, so faster drags fling snow farther
    void Release(Pile p, float vx, float vy, long id)
    {
        float fx = Math.Clamp(vx * 0.5f, -900, 900);
        float fy = Math.Clamp(vy * 0.4f, -500, 300);
        // Snowballs sitting on this surface get flung off too
        foreach (var b in Balls) if (b.Pile == p) b.Drop(fx + Rnd.F(-30, 30), fy - Rnd.F(20, 80));
        // … and so do presents; for a moment they can't land back on it, so they really fall down
        foreach (var g in Gifts)
            if (g.On == p)
            {
                g.On = null;
                g.Ignore = p;
                g.IgnoreUntil = t + 0.6f;
                g.Vx = fx * 0.6f + Rnd.F(-30, 30);
                g.Vy = MathF.Max(fy * 0.5f, -120) - Rnd.F(40, 90);
            }
        ShakePals(p, fx, fy, vx == 0 && vy == 0);
        float total = p.Total;
        if (total > 0.5f)
        {
            float budget = Math.Max(0, Cfg.MaxClumps - Flakes.Count + Cfg.TargetFlakes);
            float k = MathF.Min(1, budget / MathF.Max(1, total / 3.5f));
            for (int c = 0; c < p.Count; c++)
            {
                if (p.H[c] <= 0.6f) continue;
                float amount = p.H[c] / 3.5f * k;
                while (amount > 0)
                {
                    if (amount < 1 && Rnd.F(0, 1) > amount) break;
                    SpawnClump(p.ColX(c) + Rnd.F(-1.5f, 1.5f), p.TopY - Rnd.F(0, p.H[c]),
                               fx + Rnd.F(-40, 40), fy - Rnd.F(10, 80), id);
                    amount -= 1;
                }
            }
        }
        p.Clear();
    }

    // MARK: Per-frame update

    public float Time => t;

    /// (mx, my) = mouse position in logical pixels
    public void Update(float dt, Func<List<Win>> readWindows, Func<float?> readTaskbarTop, float mx, float my)
    {
        t += dt;
        pollAcc += dt;
        if (pollAcc >= Cfg.PollInterval)
        {
            PollWindows(pollAcc, readWindows(), readTaskbarTop());
            pollAcc = 0;
        }
        StepWeather(dt);
        StepFlakes(dt);
        if (dragBall != null) StepDrag(dragBall, dt, mx, my); else UpdateRolling(mx, my);
        StepBalls(dt);
        if (SleighOn) UpdateSanta(dt, mx, my); else { Hat = null; Trail.Clear(); }
        StepHat(dt);
        StepGifts(dt);
        StepTrees(dt);
        StepPals(dt, mx, my);
        for (int i = later.Count - 1; i >= 0; i--)
            if (t >= later[i].at) { var run = later[i].run; later.RemoveAt(i); run(); }
        StepParticles(dt);
        StrandsUp = StrandsOn ? StrandsUp + dt : 0;
        StepShow(dt);
        UpdateLights();
    }

    void PollWindows(float dt, List<Win> wins, float? taskbarTop)
    {
        // Taskbar at the bottom: the snow on the "ground" sits on top of it
        float groundTop = taskbarTop ?? H;
        bool taskbar = taskbarTop.HasValue;
        if (MathF.Abs(groundTop - Ground.TopY) > 1 || taskbar != GroundIsTaskbar) ResetGround(groundTop, taskbar);

        // Closed / minimized windows: their snow just falls
        var alive = new HashSet<long>();
        foreach (var w in wins) alive.Add(w.Id);
        var gone = new List<long>();
        foreach (var kv in Piles) if (!alive.Contains(kv.Key)) gone.Add(kv.Key);
        foreach (var id in gone)
        {
            Release(Piles[id], 0, 0, id);
            Piles.Remove(id);
            lastRect.Remove(id);
        }

        foreach (var r in wins)
        {
            if (Piles.TryGetValue(r.Id, out var pile) && lastRect.TryGetValue(r.Id, out var old))
            {
                if (MathF.Abs(old.Width - r.Width) > 0.5f)
                {
                    // Width changed: drop the snow and start a new pile
                    Release(pile, 0, 0, r.Id);
                    Piles[r.Id] = new Pile(r.L, r.T, r.Width, Cfg.WindowPileMax);
                }
                else if (MathF.Abs(old.L - r.L) > 0.3f || MathF.Abs(old.T - r.T) > 0.3f)
                {
                    // Window dragged: fling the snow off
                    float vx = (r.L - old.L) / dt, vy = (r.T - old.T) / dt;
                    pile.MinX = r.L;
                    pile.TopY = r.T;
                    Release(pile, vx, vy, r.Id);
                }
            }
            else
            {
                Piles[r.Id] = new Pile(r.L, r.T, r.Width, Cfg.WindowPileMax);
            }
            lastRect[r.Id] = r;
        }
        Order = wins;

        ComputeOcclusion();
        foreach (var p in Piles.Values) p.Relax();
        Ground.Relax();
    }

    // Parts of a window top hidden behind a front window get no snow and aren't drawn
    void ComputeOcclusion()
    {
        for (int i = 0; i < Order.Count; i++)
        {
            if (!Piles.TryGetValue(Order[i].Id, out var p)) continue;
            for (int c = 0; c < p.Count; c++)
            {
                float x = p.ColX(c), y = p.TopY - 1;
                bool o = x < 0 || x > W || y < 0;
                if (!o) for (int j = 0; j < i; j++) if (Order[j].Contains(x, y)) { o = true; break; }
                if (o != p.Occ[c]) { p.Occ[c] = o; if (o) p.H[c] = 0; p.Dirty = true; }
            }
        }
        // The taskbar is always in front of windows; the plain screen bottom is not
        for (int c = 0; c < Ground.Count; c++)
        {
            bool o = false;
            if (!GroundIsTaskbar)
            {
                float x = Ground.ColX(c), y = Ground.TopY - 1;
                foreach (var w in Order) if (w.Contains(x, y)) { o = true; break; }
            }
            if (o != Ground.Occ[c]) { Ground.Occ[c] = o; if (o) Ground.H[c] = 0; Ground.Dirty = true; }
        }
    }

    void StepFlakes(float dt)
    {
        // A few sines at different frequencies add up to gusty wind
        float wind = 14 * MathF.Sin(t * 0.11f) + 9 * MathF.Sin(t * 0.37f + 1.3f) + 6 * MathF.Sin(t * 0.9f + 0.4f) + Gust * Cfg.GustSpeed;
        int normal = 0;
        for (int i = Flakes.Count - 1; i >= 0; i--)
        {
            var f = Flakes[i];
            float prevY = f.Y;
            if (f.Clump)
            {
                f.Vy += Cfg.Gravity * dt;
                f.Vx *= MathF.Max(0, 1 - 1.2f * dt);
                f.X += f.Vx * dt;
                f.Y += f.Vy * dt;
            }
            else
            {
                float sway = MathF.Sin(t * f.SwayFreq + f.Phase) * f.SwayAmp;
                f.X += (wind * f.WindFactor + sway) * dt;
                f.Y += f.Vy * dt;
                if (f.X < -40) f.X += W + 80; else if (f.X > W + 40) f.X -= W + 80;
            }

            bool gone = false;
            if (f.Y > prevY)
            {
                // Window tops, front to back (flakes falling in front of windows skip them)
                if (!f.InFront)
                {
                    foreach (var w in Order)
                    {
                        if (!Piles.TryGetValue(w.Id, out var pile)) continue;
                        if (f.Clump && w.Id == f.IgnoreId && t < f.IgnoreUntil) continue;
                        int c = pile.Col(f.X);
                        if (c < 0 || pile.Occ[c]) continue;
                        float s = pile.Surface(c);
                        if (prevY <= s && f.Y > s)
                        {
                            pile.Add(c, f.Clump ? 1.6f : MathF.Min(6, f.Size) * 0.16f);
                            gone = true;
                            break;
                        }
                    }
                }
                // Then the taskbar / bottom of the screen
                if (!gone)
                {
                    int c = Ground.Col(f.X);
                    if (c >= 0 && f.Y > Ground.Surface(c))
                    {
                        if (!Ground.Occ[c])
                        {
                            float gain = GroundIsTaskbar ? Cfg.TaskbarGain : 1;
                            Ground.Add(c, (f.Clump ? 1.6f : MathF.Min(6, f.Size) * 0.12f) * gain);
                        }
                        gone = true;
                    }
                }
            }
            if (!gone)
            {
                // Flakes that fall "behind" a window disappear
                if (!f.InFront) foreach (var w in Order) if (w.Contains(f.X, f.Y)) { gone = true; break; }
                if (f.Y > H + 20) gone = true;
                if (f.Clump && (f.X < -80 || f.X > W + 80)) gone = true;
            }

            if (gone) Recycle(i);
            else if (!f.Clump) normal++;
        }

        // Top up flakes (max 6 per frame so they don't appear in a row)
        int deficit = Math.Min(6, Cfg.TargetFlakes - normal);
        for (int k = 0; k < deficit; k++) SpawnFlake();
    }

    // MARK: Fairy lights

    /// Hang a string of lights on every window, following it when it moves
    void UpdateLights()
    {
        if (!LightsOn) { Lights.Clear(); return; }
        var alive = new HashSet<long>();
        for (int i = 0; i < Order.Count; i++)
        {
            var w = Order[i];
            alive.Add(w.Id);
            if (!Lights.TryGetValue(w.Id, out var s))
            {
                s = new LightString { HungAt = t };
                Lights[w.Id] = s;
            }
            s.UpdateSwing(t);
            s.Sway += Gust * (3 + 1.5f * MathF.Sin(t * 6));
            int front = i;
            s.Place(w, (x, y) =>
            {
                if (y < 0) return true;
                for (int j = 0; j < front; j++) if (Order[j].Contains(x, y)) return true;
                return false;
            });
        }
        var dead = new List<long>();
        foreach (var id in Lights.Keys) if (!alive.Contains(id)) dead.Add(id);
        foreach (var id in dead) Lights.Remove(id);
    }

    // MARK: Christmas

    /// Count down the last seconds, then celebrate
    public void StartShow(float countdown)
    {
        ShowOn = true;
        ShowTime = -countdown;
        midnightCall = false;
        nextRocket = 0;
    }

    void StepShow(float dt)
    {
        if (!ShowOn) return;
        ShowTime += dt;
        PalsAtMidnight();
        if (ShowTime < 0) return;
        if (ShowTime >= Cfg.GreetingSec) { ShowOn = false; return; }
        if (ShowTime >= Cfg.ShowSec) return;
        // all the trees shine, Santa waves and scatters presents, and rockets burst all over the sky
        foreach (var tr in Trees) tr.Bright = 1;
        waveUntil = MathF.Max(waveUntil, t + 0.2f);
        nextGiftAt = MathF.Min(nextGiftAt, t + 0.8f);
        if (ShowTime < nextRocket) return;
        nextRocket = ShowTime + Rnd.F(0.12f, 0.28f);
        SpawnFireworks(W * Rnd.F(0.06f, 0.94f), H * Rnd.F(0.12f, 0.62f), Rnd.F(1.4f, 2));
    }

    // MARK: Santa's flying sleigh

    /// Top of the snow at x, averaged over a few columns (presents rest on this)
    static float SnowTop(Pile p, float x)
    {
        int c = p.Col(x);
        if (c < 0) return p.TopY;
        float sum = 0; int n = 0;
        for (int i = Math.Max(0, c - 2); i <= Math.Min(p.Count - 1, c + 2); i++)
        {
            if (p.Occ[i]) continue;
            sum += p.H[i]; n++;
        }
        return p.TopY - (n > 0 ? sum / n : 0);
    }

    /// Plan one pass over the whole screen: two waypoints at different heights, then out on the far side.
    /// The passes alternate between flying high, in the middle and low, so he really gets everywhere.
    void PlanPass()
    {
        // Already flying over the screen (let go by the user)? Carry on in that direction.
        bool inside = SleighX > 0 && SleighX < W;
        passDir = inside && MathF.Abs(SleighVx) > 40 ? MathF.Sign(SleighVx) : SleighX < W * 0.5f ? 1 : -1;
        band = (band + 1 + (int)Rnd.F(0, 2)) % 3;
        route.Clear();
        void Via(float across, float height)
        {
            float x = passDir > 0 ? W * across : W * (1 - across);
            float y = MathF.Max(Cfg.SantaH + 10, H * (height + Rnd.F(-0.04f, 0.04f)));
            if ((x - SleighX) * passDir > 60) route.Add((x, y));
        }
        float Height(int b) => b % 3 == 0 ? 0.24f : b % 3 == 1 ? 0.44f : 0.68f;
        Via(0.33f, Height(band));
        Via(0.70f, Height(band + 1));
        route.Add((passDir > 0 ? W + 260 : -260, MathF.Max(Cfg.SantaH + 10, H * Rnd.F(0.22f, 0.62f))));
        sleighSpd = Math.Clamp(W / Cfg.SantaCrossSec, 120, 340) * Rnd.F(0.88f, 1.12f);
    }

    /// The sleigh flies around on its own, pass after pass, and every so often a present tumbles out.
    /// Rest the mouse on it to grab it and drag it anywhere; let go and it carries on flying.
    void UpdateSanta(float dt, float mx, float my)
    {
        wobble = MathF.Max(0, wobble - dt);
        SantaPose = t < hatBackAt ? 2 : t < waveUntil ? 1 : 0;
        santaHover = !sleighDrag && SantaHit(mx, my) ? santaHover + dt : 0;
        if (tumble > 0) tumble = MathF.Max(0, tumble - dt * 8);
        float climb = Math.Clamp((sleighDrag ? sDragVy : SleighVy) / 700, -0.25f, 0.25f);
        tilt += (climb - tilt) * (1 - MathF.Exp(-6 * dt));
        SleighAngle = tilt - tumble + MathF.Sin(t * 16) * 0.2f * wobble;

        while (Trail.Count > 0 && t - Trail.Peek().at > 1) Trail.Dequeue();
        if (t >= trailAt)
        {
            Trail.Enqueue((SleighX - SleighDir * 68, SleighY - 12 + Rnd.F(-5, 5), t));
            trailAt = t + 0.035f;
        }

        if (sleighDrag)
        {
            // Held in the mouse's hand: follow the cursor, and remember how fast it is being swung
            float tx = Math.Clamp(mx + sDragOx, 40, MathF.Max(40, W - 40));
            float ty = Math.Clamp(my + sDragOy, Cfg.SantaH, MathF.Max(Cfg.SantaH, H - 30));
            if (dt > 0)
            {
                sDragVx = sDragVx * 0.7f + (tx - SleighX) / dt * 0.3f;
                sDragVy = sDragVy * 0.7f + (ty - SleighY) / dt * 0.3f;
            }
            SleighX = tx; SleighY = ty;
            if (MathF.Abs(sDragVx) > 60) SleighDir = MathF.Sign(sDragVx);
            return;
        }

        if (route.Count == 0) PlanPass();
        var (gx, gy) = route[0];
        float dx = gx - SleighX, dy = gy - SleighY, dist = MathF.Max(1, MathF.Sqrt(dx * dx + dy * dy));
        // The last waypoint is off the screen: turn around only once he is completely out of sight
        bool outside = passDir > 0 ? SleighX > W + Cfg.SantaHalfW + 10 : SleighX < -Cfg.SantaHalfW - 10;
        if (route.Count == 1 ? outside : dist < 60 || dx * passDir <= 0) route.RemoveAt(0);

        float k = 1 - MathF.Exp(-Cfg.SantaTurn * dt);
        SleighVx += (dx / dist * sleighSpd - SleighVx) * k;
        SleighVy += (dy / dist * sleighSpd * 0.9f - SleighVy) * k;   // a touch lazier vertically: long, level sweeps
        SleighX += SleighVx * dt;
        SleighY += SleighVy * dt;
        // A hard throw can't push him off the top or bottom; he leaves the screen only at the sides
        float low = MathF.Max(Cfg.SantaH, H * 0.85f);
        if (SleighY < Cfg.SantaH) { SleighY = Cfg.SantaH; SleighVy = MathF.Abs(SleighVy) * 0.5f; }
        else if (SleighY > low) { SleighY = low; SleighVy = -MathF.Abs(SleighVy) * 0.5f; }

        if (SleighVx > 16) SleighDir = 1;
        else if (SleighVx < -16) SleighDir = -1;

        // Presents tumble out of the sack now and then
        if (t >= nextGiftAt && SleighX > 70 && SleighX < W - 70)
        {
            DropGift(SleighVx * 0.35f + Rnd.F(-16, 16), 40);
            nextGiftAt = t + Rnd.F(Cfg.GiftEveryMin, Cfg.GiftEveryMax);
        }
    }

    void DropGift(float vx, float vy)
    {
        Gifts.Add(new Gift
        {
            X = SleighX - SleighDir * 54 + Rnd.F(-4, 4),   // out of the sack at the back
            Y = SleighY - 26,
            Vx = vx, Vy = vy,
            Size = 24 + 2 * (int)Rnd.F(0, 3),
            Wrap = (int)Rnd.F(0, Render.GiftWraps),
        });
        // Too many presents lying around: the oldest one quietly disappears
        while (Gifts.Count > Cfg.MaxGifts)
        {
            int i = Gifts.FindIndex(x => x.Landed);
            if (i < 0) i = 0;
            Gifts.RemoveAt(i);
        }
    }

    /// A thrown snowball hits the sleigh: off flies the hat, and a few presents tumble out
    void HitSanta(Snowball b)
    {
        for (int k = 0; k < 16; k++)
            SpawnClump(b.X + Rnd.F(-b.R, b.R), b.Y + Rnd.F(-b.R, b.R), b.Vx * 0.2f + Rnd.F(-150, 150), -Rnd.F(20, 220), BurstId, front: true);
        wobble = 1;
        SleighVx += Math.Clamp(b.Vx * 0.2f, -160, 160);
        if (t < hatBackAt) return;                       // still looking for his hat
        hatBackAt = t + Cfg.HatOffSec;
        Hat = new FlyingHat
        {
            X = SleighX - SleighDir * 36, Y = SleighY - 60,
            Vx = b.Vx * 0.25f - SleighDir * 60, Vy = -260, Spin = Rnd.F(5, 8) * (Rnd.F(0, 1) < 0.5f ? -1 : 1),
        };
        for (int k = 0; k < 4; k++) DropGift(Rnd.F(-170, 170), -Rnd.F(60, 200));
    }

    void StepHat(float dt)
    {
        if (Hat == null) return;
        if (t >= hatBackAt)
        {
            // He conjures it back onto his head
            foreach (var (x, y) in new[] { (Hat.X, Hat.Y), (SleighX - SleighDir * 36, SleighY - 56) })
                for (int k = 0; k < 14; k++)
                    Spark(x, y, Rnd.F(-90, 90), Rnd.F(-110, 40), Rnd.F(0.4f, 0.8f), Rnd.F(2, 3.4f), 1f, 0.88f, 0.45f, false);
            Hat = null;
            return;
        }
        if (Hat.Landed) return;
        float bottom = Hat.Y + 8;
        Hat.Vy = MathF.Min(Hat.Vy + 420 * dt, 190);
        Hat.Vx *= MathF.Max(0, 1 - 0.8f * dt);
        Hat.X = Math.Clamp(Hat.X + (Hat.Vx + MathF.Sin(t * 3) * 30) * dt, 24, MathF.Max(24, W - 24));
        Hat.Y += Hat.Vy * dt;
        Hat.Angle += Hat.Spin * dt;
        Hat.Spin *= MathF.Max(0, 1 - 0.7f * dt);
        var p = Hat.Vy > 0 ? LandingSurface(Hat.X, bottom, Hat.Y + 8) : null;
        if (p == null) return;
        Hat.Landed = true;
        Hat.Y = SnowTop(p, Hat.X) - 6;
        Hat.Angle = 0.12f;
    }

    void StepGifts(float dt)
    {
        for (int i = Gifts.Count - 1; i >= 0; i--)
        {
            var g = Gifts[i];
            if (g.On != null)
            {
                // follow the snow level: it rises as snow piles up and sinks when it slides off
                int c = g.On.Col(g.X);
                g.Hidden = c < 0 || g.On.Occ[c];
                g.Y = SnowTop(g.On, g.X) - g.Size * 0.5f;
                continue;
            }
            g.Hidden = false;
            float bottom = g.Y + g.Size * 0.5f;
            g.Vy = MathF.Min(g.Vy + Cfg.GiftFallDrag * dt, Cfg.GiftFallMax);
            g.Vx *= MathF.Max(0, 1 - 0.6f * dt);
            g.X += (g.Vx + MathF.Sin(t * 2.1f + g.Phase) * 16 + Gust * 60) * dt;
            g.Y += g.Vy * dt;
            if (g.X < 16) { g.X = 16; g.Vx = MathF.Abs(g.Vx) * 0.4f; }
            else if (g.X > W - 16) { g.X = W - 16; g.Vx = -MathF.Abs(g.Vx) * 0.4f; }
            var p = g.Vy > 0 ? LandingSurface(g.X, bottom, g.Y + g.Size * 0.5f, t < g.IgnoreUntil ? g.Ignore : null) : null;
            if (p != null)
            {
                g.On = p;
                g.Y = SnowTop(p, g.X) - g.Size * 0.5f;
                // a little puff of powder where it lands
                for (int k = 0; k < 4; k++)
                    SpawnClump(g.X + Rnd.F(-6, 6), g.Y + g.Size * 0.5f - 2, Rnd.F(-40, 40), -Rnd.F(20, 70), BurstId, front: p == Ground);
            }
            else if (g.Y > H + 60) Gifts.RemoveAt(i);
        }
    }

    // MARK: Opening presents

    /// Every present holds one of four surprises
    void Open(Gift g)
    {
        Gifts.Remove(g);
        if (surprises.Count == 0)
            for (int k = 0; k < 4; k++) surprises.Insert((int)Rnd.F(0, surprises.Count + 1), k);
        int snowmen = 0;
        foreach (var b in Balls) if (b.Decor == 1) snowmen++;
        // skip the ones that can't happen right now
        int i = surprises.FindIndex(k => k switch { 1 => g.On != null && snowmen < Cfg.MaxSnowmen, 2 => TreesOn && Trees.Count > 0, _ => true });
        int kind = 0;
        if (i >= 0) { kind = surprises[i]; surprises.RemoveAt(i); }
        switch (kind)
        {
            case 1: PopSnowman(g.On, g.X); break;
            case 2: LightTrees(g.X, g.Y); break;
            case 3: SnowFountain(g.X, g.Y, front: g.On == null || g.On == Ground); break;
            default: FireworkChain(g.X, g.Y); break;
        }
    }

    void FireworkChain(float x, float y)
    {
        SpawnFireworks(x, y);
        (float dx, float dy, float wait)[] more = { (-70, -90, 0.22f), (64, -140, 0.42f), (0, -215, 0.65f) };
        foreach (var (dx, dy, wait) in more)
        {
            float fx = Math.Clamp(x + dx, 40, MathF.Max(40, W - 40)), fy = MathF.Max(60, y + dy);
            later.Add((t + wait, () => SpawnFireworks(fx, fy)));
        }
    }

    /// A real snowman, made of three snowballs: it can be grabbed, pushed and taken apart like one you built
    void PopSnowman(Pile p, float x)
    {
        Snowball below = null;
        (float r, int decor)[] parts = { (17, 0), (13, 2), (10, 1) };
        x = Math.Clamp(x, p.MinX + 20, MathF.Max(p.MinX + 20, p.MinX + p.Width - 20));
        foreach (var (r, decor) in parts)
        {
            var b = new Snowball { X = x, Y = p.TopY, R = 2, GrowTo = r, Decor = decor, Below = below, Pile = below == null ? p : null };
            Balls.Add(b);
            below = b;
        }
        TrimBalls(below);
        for (int k = 0; k < 14; k++) SpawnClump(x + Rnd.F(-14, 14), p.TopY - 8, Rnd.F(-110, 110), -Rnd.F(80, 240), BurstId, front: p == Ground);
    }

    /// All the trees light up, one after the other, starting from the present
    void LightTrees(float x, float y)
    {
        for (int k = 0; k < 16; k++)
            Spark(x, y, Rnd.F(-120, 120), Rnd.F(-190, -40), Rnd.F(0.6f, 1.1f), Rnd.F(2.2f, 3.6f), 1f, 0.86f, 0.42f, true);
        foreach (var tr in Trees)
            later.Add((t + 0.15f + MathF.Abs(tr.X - x) / 1100, () =>
            {
                tr.Bright = 1;
                for (int k = 0; k < 14; k++)
                    Spark(tr.X, Ground.TopY - tr.Height * 0.93f, Rnd.F(-90, 90), Rnd.F(-130, 40), Rnd.F(0.7f, 1.3f), Rnd.F(2, 3.6f), 1f, 0.86f, 0.42f, false);
            }));
    }

    /// Real snow, so it piles up around where it comes down
    void SnowFountain(float x, float y, bool front)
    {
        for (int k = 0; k < 90; k++) SpawnClump(x + Rnd.F(-6, 6), y - 6, Rnd.F(-230, 230), -Rnd.F(260, 640), BurstId, front);
    }

    // MARK: Shaking trees

    /// A click on a tree shakes off its snow, and a click on a little friend startles it. In front of a window the click also reaches that window,
    /// so they never get in the way of your work
    public void Tap(float mx, float my)
    {
        var pal = PalAt(mx, my);
        if (pal != null) { TapPal(pal, mx); return; }
        var tr = TreeAt(mx, my);
        if (tr != null) tr.Shake = 1;
    }

    XmasTree TreeAt(float mx, float my)
    {
        if (!TreesOn) return null;
        for (int i = Trees.Count - 1; i >= 0; i--)      // the one drawn on top first
        {
            var tr = Trees[i];
            float up = Ground.TopY - my, h = tr.Height;
            if (up >= 0 && up <= h && MathF.Abs(mx - tr.X) <= tr.Half * (1 - up / h) + 5) return tr;
        }
        return null;
    }

    /// A tree or a little friend with no window behind it: nothing there needs the click, so the overlay can simply take it
    public bool TapInTheOpen(float mx, float my)
    {
        if (TreeAt(mx, my) == null && PalAt(mx, my) == null) return false;
        foreach (var w in Order) if (w.Contains(mx, my)) return false;
        return true;
    }

    void StepTrees(float dt)
    {
        foreach (var tr in Trees)
        {
            tr.Bright = MathF.Max(0, tr.Bright - dt / Cfg.SurpriseGlowSec);
            if (tr.Shake <= 0) continue;
            tr.Shake = MathF.Max(0, tr.Shake - dt / 0.9f);
            for (int k = 0; k < 2 && tr.Shake > 0.35f && Rnd.F(0, 1) < 32 * dt; k++)
            {
                float up = Rnd.F(0.12f, 0.9f);
                SpawnClump(tr.X + Rnd.F(-1, 1) * tr.Half * (1 - up), Ground.TopY - up * tr.Height, Rnd.F(-35, 35), Rnd.F(-30, 10), BurstId, front: true);
            }
        }
    }

    // MARK: Fireworks

    static readonly (float r, float g, float b)[] FireworkColors =
    {
        (1.00f, 0.25f, 0.20f), (1.00f, 0.62f, 0.10f), (0.20f, 0.90f, 0.40f),
        (0.25f, 0.55f, 1.00f), (1.00f, 0.30f, 0.70f), (1.00f, 0.90f, 0.40f),
    };

    void Spark(float x, float y, float vx, float vy, float life, float size, float r, float gr, float b, bool trail)
    {
        if (Particles.Count >= Cfg.MaxParticles) return;
        Particles.Add(new Particle { X = x, Y = y, Vx = vx, Vy = vy, Life = life, Max = life, Size = size, R = r, G = gr, B = b, Trail = trail });
    }

    /// A present bursts open into a small firework: a flash, a sphere of colored sparks and a few crackles
    void SpawnFireworks(float x, float y, float power = 1)
    {
        int ci = (int)Rnd.F(0, FireworkColors.Length);
        var (r, g, b) = FireworkColors[ci];
        // white flash
        Spark(x, y, 0, -12, 0.28f, 26, 1, 1, 1, false);
        // main sphere
        for (int k = 0; k < 46; k++)
        {
            float a = Rnd.F(0, 6.283f), sp = Rnd.F(50, 240) * power;
            bool trail = k % 3 == 0;
            var (sr, sg, sb) = Rnd.F(0, 1) < 0.8f ? (r, g, b) : (1f, 0.95f, 0.8f);
            Spark(x, y, MathF.Cos(a) * sp, MathF.Sin(a) * sp - 36, Rnd.F(0.9f, 1.6f) * MathF.Sqrt(power), Rnd.F(2.4f, 4.2f) * power, sr, sg, sb, trail);
        }
        // a handful of fast golden crackles
        for (int k = 0; k < 12; k++)
        {
            float a = Rnd.F(0, 6.283f), sp = Rnd.F(220, 330) * power;
            Spark(x, y, MathF.Cos(a) * sp, MathF.Sin(a) * sp - 30, Rnd.F(0.45f, 0.75f) * power, 2.0f * power, 1f, 0.88f, 0.45f, true);
        }
    }

    void StepParticles(float dt)
    {
        for (int i = Particles.Count - 1; i >= 0; i--)
        {
            var p = Particles[i];
            p.Life -= dt;
            if (p.Life <= 0) { Particles.RemoveAt(i); continue; }
            p.Vx *= MathF.Max(0, 1 - 1.4f * dt);
            p.Vy = p.Vy * MathF.Max(0, 1 - 1.4f * dt) + 260 * dt;
            p.X += p.Vx * dt;
            p.Y += p.Vy * dt;
        }
    }

    /// Is the mouse over the sleigh (reindeer included)?
    public bool SantaHit(float mx, float my)
    {
        float lx = (mx - SleighX) * SleighDir, ly = my - SleighY;
        return lx >= -Cfg.SantaHalfW && lx <= Cfg.SantaHalfW && ly >= -Cfg.SantaH && ly <= 4;
    }

    /// The present under a point (resting or still falling)
    Gift GiftAt(float mx, float my)
    {
        for (int i = Gifts.Count - 1; i >= 0; i--)      // the one drawn on top first
        {
            var g = Gifts[i];
            if (!g.Hidden && MathF.Abs(mx - g.X) < g.Size * 0.8f + 3 && MathF.Abs(my - g.Y) < g.Size * 0.8f + 3) return g;
        }
        return null;
    }

    // MARK: Grabbing & snowmen

    /// The overlay normally lets every click through. Only while the mouse is over a snowball (or dragging one)
    /// does it catch clicks, so you can grab the ball without clicking the window underneath. The same goes for
    /// presents, and for Santa and the little friends once the mouse has rested on them a moment.
    public bool WantsMouse(float mx, float my) =>
        dragBall != null || sleighDrag || HeldPal != null || BallAt(mx, my) != null ||
        CanGrabSanta(mx, my) || GiftAt(mx, my) != null || CanPickUp(mx, my);

    bool CanGrabSanta(float mx, float my) => SleighOn && santaHover >= Cfg.SantaGrabDelay && SantaHit(mx, my);

    /// The visible, resting snowball under a point (top of a stack first)
    Snowball BallAt(float mx, float my)
    {
        Snowball best = null;
        foreach (var b in Balls)
        {
            if (b.Falling || b.Hidden) continue;
            float dx = mx - b.X, dy = my - b.Y;
            if (dx * dx + dy * dy <= (b.R + 2) * (b.R + 2) && (best == null || b.Y < best.Y)) best = b;
        }
        return best;
    }

    Snowball Above(Snowball b) { foreach (var x in Balls) if (x.Below == b) return x; return null; }

    static Snowball BaseOf(Snowball b) { while (b.Below != null) b = b.Below; return b; }

    /// Balls in a stack from the bottom up
    List<Snowball> Stack(Snowball bottom)
    {
        var list = new List<Snowball> { bottom };
        for (var a = Above(bottom); a != null && list.Count < 10; a = Above(a)) list.Add(a);
        return list;
    }

    public bool MouseDown(float mx, float my)
    {
        var g = GiftAt(mx, my);
        if (g != null)
        {
            Open(g);
            return true;
        }
        // Clicking the sleigh grabs it: drag Santa anywhere, let go and he flies on
        if (CanGrabSanta(mx, my))
        {
            sleighDrag = true;
            sDragOx = SleighX - mx; sDragOy = SleighY - my;
            sDragVx = sDragVy = 0;
            return true;
        }
        var b = BallAt(mx, my);
        if (b == null)
        {
            if (PickUp(mx, my)) return true;
            Tap(mx, my);
            return false;
        }
        // Anything stacked on top of the grabbed ball tumbles off
        for (var a = Above(b); a != null;)
        {
            var next = Above(a);
            a.Drop(Rnd.F(-50, 50), -Rnd.F(40, 100));
            a = next;
        }
        foreach (var x in Stack(BaseOf(b))) x.Decor = 0;
        b.Pile = null;
        b.Below = null;
        b.Dragging = true;
        dragBall = b;
        activeBall = null;
        dragOx = b.X - mx; dragOy = b.Y - my;
        dragTx = mx; dragTy = my;
        dragVx = dragVy = 0;
        return true;
    }

    public void MouseUp()
    {
        if (HeldPal != null) { DropPal(); return; }
        if (sleighDrag)
        {
            sleighDrag = false;
            // whatever throw the user gave it carries over into the flight
            SleighVx = Math.Clamp(sDragVx * 0.9f, -700, 700);
            SleighVy = Math.Clamp(sDragVy * 0.9f, -700, 700);
            // a hard throw sends him head over heels; either way he waves goodbye
            if (sDragVx * sDragVx + sDragVy * sDragVy > 600 * 600) tumble = MathF.Tau;
            waveUntil = t + (tumble > 0 ? 2.6f : 1.8f);
            PlanPass();
            return;
        }
        var b = dragBall;
        if (b == null) return;
        dragBall = null;
        b.Dragging = false;
        var target = StackTarget(b);
        if (target != null)
        {
            b.Below = target;
            b.Vx = b.Vy = 0;
            var st = Stack(BaseOf(b));
            if (st.Count == 3) { st[1].Decor = 2; st[2].Decor = 1; }   // three stacked balls become a snowman
        }
        else
        {
            // Let go: it falls (with a bit of the throw) and lands on whatever is below
            bool thrown = dragVx * dragVx + dragVy * dragVy > 500 * 500;   // a real throw flies far enough to hit Santa
            if (thrown) b.Drop(Math.Clamp(dragVx * 0.9f, -1100, 1100), Math.Clamp(dragVy * 0.9f, -1100, 1100));
            else b.Drop(dragVx * 0.5f, dragVy * 0.5f);
        }
    }

    void StepDrag(Snowball b, float dt, float mx, float my)
    {
        dragTx = mx; dragTy = my;
        float tx = dragTx + dragOx, ty = dragTy + dragOy;
        if (dt > 0)
        {
            dragVx = dragVx * 0.7f + (tx - b.X) / dt * 0.3f;
            dragVy = dragVy * 0.7f + (ty - b.Y) / dt * 0.3f;
        }
        b.Rot += (tx - b.X) / b.R;
        b.X = tx; b.Y = ty;
        lastMx = mx;
    }

    /// A ball dropped just above another ball (that isn't already a full snowman) gets stacked on it
    Snowball StackTarget(Snowball b)
    {
        Snowball best = null;
        float bestDist = float.MaxValue;
        foreach (var c in Balls)
        {
            if (c == b || c.Falling || c.Dragging || c.Hidden) continue;
            if (Above(c) != null || Stack(BaseOf(c)).Count >= 3) continue;
            float dx = MathF.Abs(b.X - c.X), dy = c.Y - b.Y;      // dy > 0: b is above c
            if (dx < c.R * 0.9f + b.R * 0.3f && dy > 0 && dy < c.R + b.R + 30 && dx < bestDist) { best = c; bestDist = dx; }
        }
        return best;
    }

    // MARK: Rolling snowballs

    /// Is the mouse inside the snow band of this pile (a bit below the edge up to a bit above the snow)?
    static bool MouseOver(Pile p, float mx, float my)
    {
        int c = p.Col(mx);
        if (c < 0 || p.Occ[c]) return false;
        return my <= p.TopY + 6 && my >= p.TopY - p.H[c] - 14;
    }

    /// Which snow surface is the mouse hovering over? Taskbar first, then windows front to back, then the ground.
    Pile SurfaceUnderMouse(float mx, float my)
    {
        // Hovering over a snowball counts as hovering over the snow it sits on, so pushing a big ball stays smooth
        foreach (var b in Balls)
        {
            if (b.Falling || b.Dragging || b.Hidden || b.Below != null || b.Pile == null) continue;
            var p = b.Pile;
            if (MathF.Abs(mx - b.X) < b.R + 8 && my <= p.TopY + 6 && my >= p.TopY - 2 * b.R - 8) return p;
        }
        if (GroundIsTaskbar)
        {
            if (MouseOver(Ground, mx, my)) return Ground;
            if (my >= Ground.TopY) return null;              // over the taskbar itself
        }
        foreach (var w in Order)
        {
            if (Piles.TryGetValue(w.Id, out var p) && MouseOver(p, mx, my)) return p;
            if (w.Contains(mx, my)) return null;             // over a window's content
        }
        if (!GroundIsTaskbar && MouseOver(Ground, mx, my)) return Ground;
        return null;
    }

    void UpdateRolling(float mx, float my)
    {
        float dx = float.IsNaN(lastMx) ? 0 : mx - lastMx;
        lastMx = mx;
        var p = SurfaceUnderMouse(mx, my);
        if (p == null) { activeBall = null; return; }
        if (MathF.Abs(dx) <= 0.2f) return;

        // Keep rolling the current ball, pick up a resting one under the mouse, or start a new one
        Snowball b = null;
        if (activeBall != null && activeBall.Pile == p && Above(activeBall) == null &&
            MathF.Abs(activeBall.X - (mx - dx)) < activeBall.R + 25)
        {
            b = activeBall;
        }
        else
        {
            Snowball resting = null;
            foreach (var x in Balls) if (!x.Falling && x.Pile == p && MathF.Abs(x.X - mx) < x.R + 10) { resting = x; break; }
            if (resting != null)
            {
                if (Above(resting) != null) { activeBall = null; return; }   // don't roll the bottom of a snowman
                b = resting;
            }
            else
            {
                int c = p.Col(mx);
                if (c < 0 || p.H[c] <= 1.5f) { activeBall = null; return; }
                b = new Snowball { X = mx, Pile = p };
                b.Y = p.TopY - b.R + 1.5f;
                Balls.Add(b);
                TrimBalls(b);
            }
        }
        activeBall = b;

        // Move the ball to the mouse, staying on the surface
        float lo = p.MinX + b.R, hi = p.MinX + p.Width - b.R;
        float newX = lo < hi ? Math.Clamp(mx, lo, hi) : b.X;
        float moved = newX - b.X;
        if (MathF.Abs(moved) <= 0.01f) return;
        float oldX = b.X;
        Roll(b, p, newX);
        Push(b, oldX, moved > 0 ? 1 : -1, p);
    }

    /// Roll a ball to newX: it picks up snow from the columns it passes over and grows
    void Roll(Snowball b, Pile p, float newX)
    {
        float moved = newX - b.X;
        if (MathF.Abs(moved) <= 0.01f) return;
        if (b.R < Cfg.BallMaxRadius)
        {
            float collected = 0;
            float from = MathF.Min(b.X, newX) - b.R * 0.8f;
            float to = MathF.Max(b.X, newX) + b.R * 0.8f;
            float frac = MathF.Min(0.6f, 0.6f * MathF.Abs(moved) / (1.6f * b.R));
            int c0 = p.Col(MathF.Max(from, p.MinX)), c1 = p.Col(MathF.Min(to, p.MinX + p.Width - 0.1f));
            if (c0 >= 0 && c1 >= 0)
            {
                for (int c = c0; c <= c1; c++)
                {
                    if (p.Occ[c]) continue;
                    float take = p.H[c] * frac;
                    p.H[c] -= take;
                    collected += take;
                }
                p.Dirty = true;
            }
            // Ball area grows by the snow area it picked up
            float area = MathF.PI * b.R * b.R + collected * Cfg.ColW * 0.8f;
            b.R = MathF.Min(Cfg.BallMaxRadius, MathF.Sqrt(area / MathF.PI));
        }
        b.X = newX;
        b.Rot += moved / b.R;
    }

    /// The moving ball pushes any ball it touches in front of it; that ball can push the next one, and so on.
    /// A ball pushed past the end of a surface falls off.
    void Push(Snowball b, float oldX, float dir, Pile p)
    {
        var ahead = new List<Snowball>();
        foreach (var o in Balls)
            if (o != b && !o.Falling && !o.Dragging && o.Pile == p && (o.X - oldX) * dir > 0) ahead.Add(o);
        ahead.Sort((a, c) => MathF.Abs(a.X - oldX).CompareTo(MathF.Abs(c.X - oldX)));
        var pusher = b;
        foreach (var o in ahead)
        {
            float need = pusher.X + dir * (pusher.R + o.R);   // where o must be to just touch the pusher
            if ((need - o.X) * dir <= 0) break;              // not touching: the chain stops here
            float lo = p.MinX + o.R, hi = p.MinX + p.Width - o.R;
            if (need < lo || need > hi)
            {
                o.X = need;
                o.Drop(dir * 140, -40);                      // pushed off the edge
            }
            else Roll(o, p, need);
            pusher = o;
        }
    }

    void TrimBalls(Snowball keep)
    {
        while (Balls.Count > Cfg.MaxBalls)
        {
            int i = Balls.FindIndex(x => !x.Falling && !x.Dragging && x.Decor == 0 && x != keep && x != activeBall && Above(x) == null);
            if (i < 0) break;
            Balls.RemoveAt(i);
        }
    }

    void StepBalls(float dt)
    {
        for (int i = Balls.Count - 1; i >= 0; i--)
        {
            var b = Balls[i];
            bool gone = false;
            if (b.GrowTo > b.R) b.R = MathF.Min(b.GrowTo, b.R + b.GrowTo * dt / 0.35f);
            else b.GrowTo = 0;
            if (b.Falling)
            {
                b.Decor = 0;
                b.Hidden = false;
                float prevBottom = b.Y + b.R;
                b.Vy += Cfg.Gravity * dt;
                b.X += b.Vx * dt;
                b.Y += b.Vy * dt;
                b.Rot += b.Vx * dt / b.R;
                var p = b.Vy > 0 ? LandingSurface(b.X, prevBottom, b.Y + b.R) : null;
                if (SleighOn && !sleighDrag && b.R >= 5 && SantaHit(b.X, b.Y)) { HitSanta(b); gone = true; }
                else if (b.R >= 5 && HitPal(b)) gone = true;
                else if (p != null) { Splat(b, p); gone = true; }   // falling snowballs burst into a heap of snow
                else if (b.Y > H + b.R * 2 || b.X < -100 || b.X > W + 100) gone = true;
            }
            else if (b.Dragging)
            {
                // position is set by StepDrag
            }
            else if (b.Below != null)
            {
                var u = b.Below;
                if (u.Falling || u.Dragging || !Balls.Contains(u))
                    b.Drop(u.Vx + Rnd.F(-40, 40), MathF.Min(u.Vy, 0) - Rnd.F(30, 80));
                else
                {
                    b.X = u.X;
                    b.Y = u.Y - u.R - b.R * 0.82f;   // sits slightly sunk into the ball below
                    b.Hidden = u.Hidden;
                }
            }
            else if (b.Pile != null)
            {
                int c = b.Pile.Col(b.X);
                b.Hidden = c < 0 || b.Pile.Occ[c];   // hidden behind a window in front
                b.Y = b.Pile.TopY - b.R + 1.5f;      // sits slightly sunk into the snow
            }
            else b.Drop(0, 0);                       // lost its support

            if (gone)
            {
                if (b == activeBall) activeBall = null;
                Balls.RemoveAt(i);
            }
        }
    }

    /// First surface a falling ball hits between two heights (y down): window tops front to back,
    /// then the taskbar / bottom of the screen, which catches everything.
    Pile LandingSurface(float x, float top, float bottom, Pile ignore = null)
    {
        foreach (var w in Order)
        {
            if (!Piles.TryGetValue(w.Id, out var p) || p == ignore) continue;
            int c = p.Col(x);
            if (c < 0 || p.Occ[c]) continue;
            // It was above the edge a moment ago and is in the snow now. (Not "above the snow": the snow may have
            // grown past it in between, and it would fall straight through the window.)
            if (top <= p.TopY && bottom > p.Surface(c)) return p;
        }
        int g = Ground.Col(x);
        if (g >= 0 && bottom > Ground.Surface(g)) return Ground;
        return null;
    }

    /// A falling ball bursts where it lands: its snow becomes a mound on that surface, plus a puff of powder
    void Splat(Snowball b, Pile p)
    {
        int c0 = p.Col(b.X);
        if (c0 >= 0)
        {
            float snow = MathF.PI * b.R * b.R * 0.7f / Cfg.ColW;   // ball area -> total column height
            int half = Math.Max(2, (int)(b.R * 1.4f / Cfg.ColW));
            float sum = 0;
            for (int o = -half; o <= half; o++) sum += 1 - MathF.Abs(o) / (half + 1f);
            for (int o = -half; o <= half; o++)
            {
                int i = c0 + o;
                if (i < 0 || i >= p.Count || p.Occ[i]) continue;
                float w = (1 - MathF.Abs(o) / (half + 1f)) / sum;
                p.H[i] = MathF.Min(p.Caps[i], p.H[i] + snow * w);
            }
            p.Dirty = true;
        }
        int n = Math.Min(14, (int)(b.R * 0.6f) + 2);
        for (int k = 0; k < n; k++)
            SpawnClump(b.X + Rnd.F(-b.R, b.R), b.Y + b.R * 0.5f - Rnd.F(0, b.R * 0.5f),
                       b.Vx * 0.2f + Rnd.F(-90, 90), -Rnd.F(60, 180), BurstId);
    }
}

// MARK: - Software renderer into a premultiplied BGRA buffer

unsafe static partial class Render
{
    static void Blend(uint* p, float a, float r, float g, float b)
    {
        if (a <= 0.003f) return;
        if (a > 1) a = 1;
        uint d = *p;
        float inv = 1 - a;
        uint nb = (uint)MathF.Min(255, b * a * 255 + (d & 0xFF) * inv + 0.5f);
        uint ng = (uint)MathF.Min(255, g * a * 255 + ((d >> 8) & 0xFF) * inv + 0.5f);
        uint nr = (uint)MathF.Min(255, r * a * 255 + ((d >> 16) & 0xFF) * inv + 0.5f);
        uint na = (uint)MathF.Min(255, a * 255 + (d >> 24) * inv + 0.5f);
        *p = (na << 24) | (nr << 16) | (ng << 8) | nb;
    }

    // Soft round flake: solid center, fading edge
    public static void Disc(uint* buf, int bw, int bh, float cx, float cy, float radius, float alpha) =>
        Glow(buf, bw, bh, cx, cy, radius, alpha, 1, 1, 1);

    // A pile: white mound above its edge with a thin blue-grey shadow just below it
    public static void Pile(uint* buf, int bw, int bh, Pile p, float s)
    {
        int px0 = Math.Max(0, (int)MathF.Floor(p.MinX * s)), px1 = Math.Min(bw - 1, (int)MathF.Ceiling((p.MinX + p.Width) * s));
        float baseY = p.TopY * s;
        for (int px = px0; px <= px1; px++)
        {
            // Interpolate the height between column centres for a smooth outline
            float u = ((px + 0.5f) / s - p.MinX) / Cfg.ColW - 0.5f;
            int c0 = (int)MathF.Floor(u);
            float fr = u - c0;
            int ca = Math.Clamp(c0, 0, p.Count - 1), cb = Math.Clamp(c0 + 1, 0, p.Count - 1);
            if (p.Occ[fr < 0.5f ? ca : cb]) continue;
            float h = (p.H[ca] * (1 - fr) + p.H[cb] * fr) * s;
            if (h < 0.3f * s) continue;

            float top = baseY - h;
            // shadow: 1.5 logical px below the edge
            float shEnd = baseY + 1.5f * s;
            for (int y = Math.Max(0, (int)MathF.Floor(baseY)); y < Math.Min(bh, (int)MathF.Ceiling(shEnd)); y++)
            {
                float cov = MathF.Min(1, shEnd - y);
                Blend(buf + (long)y * bw + px, 0.9f * cov, 0.70f, 0.78f, 0.92f);
            }
            // body
            int yTop = (int)MathF.Floor(top);
            for (int y = Math.Max(0, yTop); y < Math.Min(bh, (int)MathF.Ceiling(baseY)); y++)
            {
                float cov = y == yTop ? 1 - (top - yTop) : 1;   // anti-aliased top edge
                Blend(buf + (long)y * bw + px, 0.97f * cov, 1, 1, 1);
            }
        }
    }


    // Soft round glow in any color. Most of what we draw each frame is this, so it does four pixels at a time.
    public static void Glow(uint* buf, int bw, int bh, float cx, float cy, float radius, float alpha, float r, float g, float b)
    {
        if (alpha <= 0.003f || radius <= 0) return;
        int y0 = Math.Max(0, (int)MathF.Floor(cy - radius)), y1 = Math.Min(bh - 1, (int)MathF.Ceiling(cy + radius));
        float inv = 1 / radius;
        var one = Vector128.Create(1f);
        var full = Vector128.Create(255f);
        var half = Vector128.Create(0.5f);
        var low = Vector128.Create(0xFFu);
        var (cr, cg, cb) = (Vector128.Create(r * 255), Vector128.Create(g * 255), Vector128.Create(b * 255));
        var column = Vector128.Create(0.5f, 1.5f, 2.5f, 3.5f) - Vector128.Create(cx);
        for (int y = y0; y <= y1; y++)
        {
            float dy = (y + 0.5f - cy) * inv, wide = 1 - dy * dy;
            if (wide <= 0) continue;
            wide = MathF.Sqrt(wide) * radius;                    // only the part of this row inside the circle
            int x0 = Math.Max(0, (int)MathF.Floor(cx - wide - 0.5f)), x1 = Math.Min(bw - 1, (int)MathF.Ceiling(cx + wide));
            uint* row = buf + (long)y * bw;
            int x = x0;
            for (; x + 3 <= x1; x += 4)
            {
                var dx = (column + Vector128.Create((float)x)) * inv;
                var d = Vector128.Sqrt(dx * dx + Vector128.Create(dy * dy));
                var a = Vector128.ConditionalSelect(Vector128.LessThan(d, Vector128.Create(0.45f)),
                                                    one - d * (0.4f / 0.45f), (one - d) * (0.6f / 0.55f));
                a = Vector128.Min(one, Vector128.Max(Vector128<float>.Zero, a * alpha));
                var keep = one - a;
                var p = Vector128.Load(row + x);
                Vector128<uint> Mix(Vector128<float> color, int shift) => Vector128.ShiftLeft(Vector128.ConvertToInt32(Vector128.Min(full,
                    color * a + Vector128.ConvertToSingle((Vector128.ShiftRightLogical(p, shift) & low).AsInt32()) * keep + half)).AsUInt32(), shift);
                (Mix(cb, 0) | Mix(cg, 8) | Mix(cr, 16) | Mix(full, 24)).Store(row + x);
            }
            for (; x <= x1; x++)
            {
                float dx = (x + 0.5f - cx) * inv, d = MathF.Sqrt(dx * dx + dy * dy);
                if (d < 1) Blend(row + x, (d < 0.45f ? 1 - 0.4f * (d / 0.45f) : 0.6f * (1 - (d - 0.45f) / 0.55f)) * alpha, r, g, b);
            }
        }
    }

    // Fill any shape given by a signed distance function (in physical pixels, negative inside),
    // with a one-pixel anti-aliased edge. (x0, y0)-(x1, y1) is its bounding box.
    delegate float Sdf(float x, float y);
    static void Fill(uint* buf, int bw, int bh, float x0, float y0, float x1, float y1, Sdf sdf,
                     float alpha, float r, float g, float b)
    {
        int ix0 = Math.Max(0, (int)MathF.Floor(x0) - 1), ix1 = Math.Min(bw - 1, (int)MathF.Ceiling(x1) + 1);
        int iy0 = Math.Max(0, (int)MathF.Floor(y0) - 1), iy1 = Math.Min(bh - 1, (int)MathF.Ceiling(y1) + 1);
        for (int y = iy0; y <= iy1; y++)
        {
            uint* row = buf + (long)y * bw;
            for (int x = ix0; x <= ix1; x++)
            {
                float cov = Math.Clamp(0.5f - sdf(x + 0.5f, y + 0.5f), 0, 1);
                if (cov > 0) Blend(row + x, cov * alpha, r, g, b);
            }
        }
    }

    static void Circle(uint* buf, int bw, int bh, float cx, float cy, float rad, float r, float g, float b, float alpha = 1) =>
        Fill(buf, bw, bh, cx - rad, cy - rad, cx + rad, cy + rad,
             (x, y) => MathF.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - rad, alpha, r, g, b);

    // A thick line with round ends
    static void Line(uint* buf, int bw, int bh, float ax, float ay, float bx, float by, float width,
                     float r, float g, float b, float alpha = 1)
    {
        float hw = width / 2, vx = bx - ax, vy = by - ay, len2 = MathF.Max(1e-4f, vx * vx + vy * vy);
        Fill(buf, bw, bh, MathF.Min(ax, bx) - hw, MathF.Min(ay, by) - hw, MathF.Max(ax, bx) + hw, MathF.Max(ay, by) + hw,
             (x, y) =>
             {
                 float tt = Math.Clamp(((x - ax) * vx + (y - ay) * vy) / len2, 0, 1);
                 float qx = x - ax - vx * tt, qy = y - ay - vy * tt;
                 return MathF.Sqrt(qx * qx + qy * qy) - hw;
             }, alpha, r, g, b);
    }

    // A rounded rectangle centered on (cx, cy), turned by angle (radians, clockwise on screen) around (ox, oy)
    static void RoundRect(uint* buf, int bw, int bh, float cx, float cy, float hw, float hh, float radius,
                          float angle, float ox, float oy, float r, float g, float b)
    {
        float cs = MathF.Cos(angle), sn = MathF.Sin(angle);
        // where the center ends up after turning around (ox, oy)
        float rcx = ox + (cx - ox) * cs - (cy - oy) * sn, rcy = oy + (cx - ox) * sn + (cy - oy) * cs;
        float ext = MathF.Sqrt(hw * hw + hh * hh);
        Fill(buf, bw, bh, rcx - ext, rcy - ext, rcx + ext, rcy + ext, (x, y) =>
        {
            // turn the pixel back into the rectangle's own frame
            float px = x - rcx, py = y - rcy;
            float lx = px * cs + py * sn, ly = -px * sn + py * cs;
            float qx = MathF.Abs(lx) - (hw - radius), qy = MathF.Abs(ly) - (hh - radius);
            float ox2 = MathF.Max(qx, 0), oy2 = MathF.Max(qy, 0);
            return MathF.Sqrt(ox2 * ox2 + oy2 * oy2) + MathF.Min(MathF.Max(qx, qy), 0) - radius;
        }, 1, r, g, b);
    }

    // A filled triangle (signed distance to its edges)
    static void Triangle(uint* buf, int bw, int bh, float ax, float ay, float bx, float by, float cx, float cy,
                         float r, float g, float b)
    {
        // make the winding consistent so "inside" is negative for every edge
        if ((bx - ax) * (cy - ay) - (by - ay) * (cx - ax) < 0) { (bx, cx) = (cx, bx); (by, cy) = (cy, by); }
        float Edge(float px, float py, float x0, float y0, float x1, float y1)
        {
            float ex = x1 - x0, ey = y1 - y0, l = MathF.Max(1e-4f, MathF.Sqrt(ex * ex + ey * ey));
            return ((px - x0) * ey - (py - y0) * ex) / l;   // > 0 outside this edge
        }
        float AX = ax, AY = ay, BX = bx, BY = by, CX = cx, CY = cy;
        Fill(buf, bw, bh, MathF.Min(ax, MathF.Min(bx, cx)), MathF.Min(ay, MathF.Min(by, cy)),
             MathF.Max(ax, MathF.Max(bx, cx)), MathF.Max(ay, MathF.Max(by, cy)),
             (x, y) => MathF.Max(Edge(x, y, AX, AY, BX, BY), MathF.Max(Edge(x, y, BX, BY, CX, CY), Edge(x, y, CX, CY, AX, AY))),
             1, r, g, b);
    }

    // A snowball: white with a soft blue-grey shade toward the lower right, a highlight top-left,
    // and little specks that turn as it rolls
    public static void Ball(uint* buf, int bw, int bh, Snowball ball, float s)
    {
        float cx = ball.X * s, cy = ball.Y * s, R = ball.R * s;
        float hx = cx - 0.12f * R * 2, hy = cy - 0.14f * R * 2;     // highlight, up and to the left
        int x0 = Math.Max(0, (int)MathF.Floor(cx - R) - 1), x1 = Math.Min(bw - 1, (int)MathF.Ceiling(cx + R) + 1);
        int y0 = Math.Max(0, (int)MathF.Floor(cy - R) - 1), y1 = Math.Min(bh - 1, (int)MathF.Ceiling(cy + R) + 1);
        for (int y = y0; y <= y1; y++)
        {
            uint* row = buf + (long)y * bw;
            for (int x = x0; x <= x1; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float d = MathF.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
                float cov = Math.Clamp(R - d + 0.5f, 0, 1);
                if (cov <= 0) continue;
                float u = MathF.Sqrt((px - hx) * (px - hx) + (py - hy) * (py - hy)) / (R * 1.1f);
                float rr, gg, bb;
                if (u < 0.55f) { float k = u / 0.55f; rr = 1 - 0.06f * k; gg = 1 - 0.04f * k; bb = 1; }
                else { float k = Math.Clamp((u - 0.55f) / 0.45f, 0, 1); rr = 0.94f - 0.26f * k; gg = 0.96f - 0.21f * k; bb = 1 - 0.12f * k; }
                Blend(row + x, cov, rr, gg, bb);
            }
        }
        foreach (var sp in ball.Specks)
        {
            float a = sp.Ang + ball.Rot;
            float sx = cx + MathF.Cos(a) * sp.Dist * R, sy = cy + MathF.Sin(a) * sp.Dist * R;
            Circle(buf, bw, bh, sx, sy, MathF.Max(0.6f, sp.Size * R), 0.66f, 0.73f, 0.87f, sp.Alpha);
        }
        if (ball.Decor == 1) Head(buf, bw, bh, cx, cy, R, s);
        else if (ball.Decor == 2) Body(buf, bw, bh, cx, cy, R, s);
    }

    // Snowman head: coal eyes, carrot nose, smile, red scarf
    static void Head(uint* buf, int bw, int bh, float cx, float cy, float R, float s)
    {
        foreach (float sx in new[] { -1f, 1f })
            Circle(buf, bw, bh, cx + sx * R * 0.3f, cy - R * 0.22f, MathF.Max(s, R * 0.09f), 0.08f, 0.08f, 0.08f);
        Triangle(buf, bw, bh, cx + R * 0.02f, cy - R * 0.06f, cx + R * 0.75f, cy + R * 0.04f, cx + R * 0.02f, cy + R * 0.12f,
                 0.96f, 0.52f, 0.13f);
        for (int k = 0; k < 5; k++)
        {
            float a = MathF.PI * (1.2f + 0.15f * k);
            Circle(buf, bw, bh, cx + MathF.Cos(a) * R * 0.42f, cy - MathF.Sin(a) * R * 0.42f + R * 0.05f,
                   MathF.Max(0.7f * s, R * 0.05f), 0.1f, 0.1f, 0.1f);
        }
        RoundRect(buf, bw, bh, cx, cy + R * 0.83f, R * 0.85f, R * 0.15f, R * 0.12f, 0, cx, cy, 0.82f, 0.16f, 0.18f);
        RoundRect(buf, bw, bh, cx + R * 0.44f, cy + R * 1.2f, R * 0.14f, R * 0.35f, R * 0.08f, 0.15f, cx, cy, 0.82f, 0.16f, 0.18f);
    }

    // Snowman body: three buttons and two stick arms
    static void Body(uint* buf, int bw, int bh, float cx, float cy, float B, float s)
    {
        for (int k = 0; k < 3; k++)
            Circle(buf, bw, bh, cx, cy - B * (0.35f - 0.33f * k), MathF.Max(0.8f * s, B * 0.07f), 0.08f, 0.08f, 0.08f);
        float lw = MathF.Max(1.2f * s, B * 0.09f);
        foreach (float sx in new[] { -1f, 1f })
        {
            Line(buf, bw, bh, cx + sx * B * 0.85f, cy - B * 0.15f, cx + sx * B * 1.75f, cy - B * 0.65f, lw, 0.42f, 0.28f, 0.16f);
            Line(buf, bw, bh, cx + sx * B * 1.4f, cy - B * 0.45f, cx + sx * B * 1.55f, cy - B * 0.85f, lw, 0.42f, 0.28f, 0.16f);
        }
    }

    // A string of fairy lights: a thin dark wire with colorful twinkling bulbs hanging from it
    public static void Lights(uint* buf, int bw, int bh, LightString ls, float t, float s, float night = 0)
    {
        for (int i = 1; i < ls.Wire.Count; i++)
        {
            var a = ls.Wire[i - 1]; var b = ls.Wire[i];
            if (a.hidden || b.hidden) continue;
            Line(buf, bw, bh, a.x * s, a.y * s, b.x * s, b.y * s, 1.2f * s, 0.12f, 0.12f, 0.12f, 0.85f);
        }
        for (int i = 0; i < ls.Bulbs.Count; i++)
        {
            var b = ls.Bulbs[i];
            if (b.Hidden) continue;
            float reveal = ls.Reveal(i, t);
            if (reveal <= 0) continue;
            float k = 0.75f + 0.25f * MathF.Sin(t * b.Speed + b.Phase);
            var (r, g, bl) = LightString.Colors[b.Color];
            Glow(buf, bw, bh, b.X * s, b.Y * s, Cfg.BulbGlow / 2 * (1 + 0.4f * night) * s, 0.8f * k * reveal, r, g, bl);
            // keep the center colorful: only 20% toward white
            Glow(buf, bw, bh, b.X * s, b.Y * s, Cfg.BulbCore / 2 * s * 1.3f, (0.85f + 0.15f * k) * reveal,
                 r + (1 - r) * 0.2f, g + (1 - g) * 0.2f, bl + (1 - bl) * 0.2f);
        }
    }

    // A string of little stars from the left edge of the screen to the right: a thin golden wire in shallow arcs,
    // and stars hanging from it at different heights that slowly breathe. (All in logical pixels.)
    public static readonly float[] StarDrop = { 30, 58, 20, 46, 74, 36 };
    static readonly SpriteSheet starArt = new("star.png", 1, 52, 52, 26, 26);

    public static int StarArcs(float w) => Math.Max(2, (int)MathF.Round(w / 320));

    public static float StarWireY(float x, float w)
    {
        float u = Math.Clamp(x / w, 0, 1) * StarArcs(w), f = u - MathF.Floor(u);
        return 7 + 24 * 4 * f * (1 - f);
    }

    /// How far the string has been pulled across (a little past the edge, so the last stars can drop too)
    public static float StrandEnd(float up, float w)
    {
        float k = 1 - Math.Clamp(up / Cfg.StrandPullSec, 0, 1);
        return (w + 160) * (1 - k * k);
    }

    public static void LightStrands(uint* buf, int bw, int bh, SnowWorld world, float s)
    {
        float w = world.W, t = world.Time, half = MathF.Max(0.5f, 0.6f * s), end = StrandEnd(world.StrandsUp, w);
        // the wire, column by column (it is never steep), with soft edges
        for (int px = 0; px < Math.Min(bw, (int)(end * s)); px++)
        {
            float y = StarWireY((px + 0.5f) / s, w) * s;
            for (int py = Math.Max(0, (int)(y - half)); py < bh && py < y + half; py++)
                Blend(buf + (long)py * bw + px, 0.62f * MathF.Min(1, MathF.Min(py + 1 - (y - half), y + half - py)), 0.84f, 0.74f, 0.52f);
        }
        int n = StarArcs(w) * StarDrop.Length;
        for (int i = 0; i < n; i++)
        {
            float x = (i + 0.5f) * w / n, k = Math.Clamp((end - x) / 160, 0, 1);
            if (k <= 0) break;
            k = 1 - (1 - k) * (1 - k);
            float len = StarDrop[i % StarDrop.Length] * k, y = StarWireY(x, w), a = (0.72f + 0.28f * MathF.Sin(t * 1.2f + i * 1.9f)) * k;
            float sway = MathF.Sin(t * 0.9f + i) * 3 + world.Gust * (0.12f + 0.05f * MathF.Sin(t * 5 + i)) * len;
            float r = i % 2 == 1 ? 9.5f : 7, sx = x + sway, sy = y + len + r * 0.8f;
            Line(buf, bw, bh, x * s, y * s, sx * s, (y + len) * s, 0.9f * s, 0.84f, 0.74f, 0.52f, 0.5f * k);
            float mx = (x + sx) / 2 * s, my = (y + len / 2) * s;
            Glow(buf, bw, bh, mx, my, 7 * s, 0.35f * a, 1f, 0.80f, 0.50f);
            Circle(buf, bw, bh, mx, my, 1.4f * s, 1f, 0.92f, 0.74f, a);
            Glow(buf, bw, bh, sx * s, sy * s, r * (2.7f + 0.8f * world.Night) * s, (0.42f + 0.18f * world.Night) * a, 1f, 0.78f, 0.43f);
            starArt.Draw(buf, bw, bh, 0, sx * s, sy * s, r / 9.5f * s, angle: 0.003f + sway * 0.03f);
        }
    }

    /// The big number while counting down, then the greeting: written in small warm lights
    static void Show(uint* buf, int bw, int bh, SnowWorld w, float s)
    {
        if (w.ShowTime < 0)
        {
            float left = -w.ShowTime, n = MathF.Ceiling(left), gone = n - left;      // each number fades out gently
            LightWriting(buf, bw, bh, ((int)n).ToString(), w, s, 170, 1, MathF.Min(1, (1 - gone) * 2.5f) * MathF.Min(1, gone * 8));
        }
        else
        {
            float fade = Math.Clamp((Cfg.GreetingSec - w.ShowTime) / 3, 0, 1);
            LightWriting(buf, bw, bh, Lang.Chinese ? "圣诞快乐" : "MERRY CHRISTMAS", w, s, 150, w.ShowTime / 1.6f, fade);
        }
    }

    static void LightWriting(uint* buf, int bw, int bh, string text, SnowWorld w, float s, float size, float reveal, float alpha)
    {
        var lt = LightText.Of(text);
        size = MathF.Min(size, MathF.Min(w.H * 0.24f, w.W * 0.84f / lt.Width * 100));
        float u = size / 100 * s, left = (w.W * s - lt.Width * u) / 2, top = w.H * 0.24f * s, end = lt.Width * reveal;
        foreach (var (x0, y0, x1, y1) in lt.Wires)
            if (MathF.Max(x0, x1) <= end)
                Line(buf, bw, bh, left + x0 * u, top + y0 * u, left + x1 * u, top + y1 * u, 1.1f * s, 0.16f, 0.18f, 0.17f, 0.45f * alpha);
        float dot = MathF.Max(1.5f, size * 0.017f) * s;
        for (int k = 0; k < lt.Bulbs.Count; k++)
        {
            var (x, y) = lt.Bulbs[k];
            if (x > end) continue;
            float a = alpha * (0.82f + 0.18f * MathF.Sin(w.Time * 1.6f + k * 2.4f));
            Glow(buf, bw, bh, left + x * u, top + y * u, dot * 3.5f, 0.46f * a, 1f, 0.70f, 0.30f);
            Circle(buf, bw, bh, left + x * u, top + y * u, dot, 1f, 0.88f, 0.60f, a);
        }
    }

    // --- illustrated sprites (see Sprites.cs and art/sprites.html)
    public const int TreeLooks = 6, GiftWraps = 5;
    const int SantaFrames = 24;
    const float SantaLoop = 4.5f;            // radians per second of the sleigh's bobbing; the deer gallops twice as fast
    const float SantaArt = 0.62f;            // logical pixels per drawing unit of the sleigh
    const float SantaPivot = 21;             // he tilts and tumbles around a point this far above the runners
    static readonly SpriteSheet[] santaArt =
    {
        new("santa.png", 4, 320, 184, 157.5f, 161.2f),
        new("santa-wave.png", 4, 320, 184, 157.5f, 161.2f),
        new("santa-oops.png", 4, 320, 184, 157.5f, 161.2f),
    };
    static readonly SpriteSheet hatArt = new("hat.png", 1, 96, 64, 48, 32);
    static readonly SpriteSheet treeArt = new("trees.png", 6, 280, 420, 140, 412);
    static readonly SpriteSheet giftArt = new("gifts.png", 5, 84, 84, 42, 76);
    const float GiftArtSize = 28;            // width of the drawn box at scale 1

    // Fairy lights on a tree: (x, y) from the bottom of the trunk
    static readonly (float x, float y)[] treeLights =
    {
        (-40, -16), (-24, -12), (-4, -10), (20, -12), (40, -17), (-30, -50),
        (-8, -46), (14, -47), (31, -52), (-18, -84), (2, -82), (19, -86),
    };
    public const float TreeUnit = 0.8f;      // logical pixels per drawing unit of a tree of size 1
    public static (float w, float h) TreeShape(int look) => treeShape[look % treeShape.Length];
    static readonly (float w, float h)[] treeShape = { (1, 1), (0.8f, 1.16f), (1.08f, 0.8f) };   // classic, tall, stocky

    // Snow heaped up in front of something standing in it, so it looks planted rather than pasted on.
    // It follows the real height of the snow, so it fits on any slope. (x, halfW and heap in logical pixels)
    static void Drift(uint* buf, int bw, int bh, Pile p, float x, float halfW, float heap, float s)
    {
        float baseY = p.TopY * s;
        int px0 = Math.Max(0, (int)MathF.Floor((x - halfW) * s)), px1 = Math.Min(bw - 1, (int)MathF.Ceiling((x + halfW) * s));
        for (int px = px0; px <= px1; px++)
        {
            float lx = (px + 0.5f) / s, u = (lx - p.MinX) / Cfg.ColW - 0.5f, e = (lx - x) / halfW;
            if (lx < p.MinX || lx > p.MinX + p.Width) continue;      // never past the edge of a window
            int c = (int)MathF.Floor(u);
            int ca = Math.Clamp(c, 0, p.Count - 1), cb = Math.Clamp(c + 1, 0, p.Count - 1);
            if (p.Occ[u - c < 0.5f ? ca : cb]) continue;
            float k = MathF.Max(0, 1 - e * e);
            float top = baseY - (p.H[ca] + (p.H[cb] - p.H[ca]) * (u - c) + heap * k * k * (1 + 0.25f * MathF.Sin(e * 7))) * s;
            int yTop = (int)MathF.Floor(top);
            for (int y = Math.Max(0, yTop); y < Math.Min(bh, (int)MathF.Ceiling(baseY)); y++)
                Blend(buf + (long)y * bw + px, y == yTop ? 1 - (top - yTop) : 1, 1, 1, 1);
        }
    }

    // A snowy Christmas tree along the bottom of the screen: the picture, on top the parts that move
    // (twinkling fairy lights and a glowing star), and the snow it stands in.
    public static void Tree(uint* buf, int bw, int bh, XmasTree tr, Pile ground, float t, float s, float gust = 0, float night = 0)
    {
        float x = tr.X * s, y0 = ground.TopY * s, z = tr.Size * TreeUnit * s;
        float angle = MathF.Sin(t * 22) * 0.05f * tr.Shake + gust * (0.035f + 0.02f * MathF.Sin(t * 6 + tr.Seed)), cs = MathF.Cos(angle), sn = MathF.Sin(angle);
        treeArt.Draw(buf, bw, bh, tr.Look, x, y0, z, still: true, angle: angle);

        var (w, h) = TreeShape(tr.Look);
        float shine = MathF.Max(MathF.Min(1, tr.Bright * 1.6f), 0.4f * night), starUp = 156 * h * z;
        Glow(buf, bw, bh, x + starUp * sn, y0 - starUp * cs, (26 + 22 * shine) * z,
             0.34f + 0.10f * MathF.Sin(t * 2 + tr.Seed) + 0.35f * shine, 1f, 0.84f, 0.43f);
        for (int k = 0; k < treeLights.Length; k++)
        {
            float a = MathF.Max(0.35f + 0.65f * MathF.Max(0, MathF.Sin(t * 2.4f + k * 1.9f + tr.Seed)), shine);
            float dx = treeLights[k].x * w * z, dy = treeLights[k].y * h * z;
            float lx = x + dx * cs - dy * sn, ly = y0 + dx * sn + dy * cs;
            Glow(buf, bw, bh, lx, ly, (7 + 8 * shine) * z, (0.5f + 0.25f * shine) * a, 1f, 0.80f, 0.43f);
            Circle(buf, bw, bh, lx, ly, 1.9f * z, 1f, 0.94f, 0.77f, 0.5f + 0.5f * a);
        }
        Drift(buf, bw, bh, ground, tr.X, 34 * tr.Size, 7 * tr.Size, s);
    }

    /// Windows lets a click fall through wherever the overlay is fully see-through, like the gaps between Santa's
    /// reindeer. While we want the click, make the spot around the mouse count as solid (too faint to see).
    public static void Solid(uint* buf, int bw, int bh, int x, int y, int r)
    {
        for (int j = Math.Max(0, y - r); j <= Math.Min(bh - 1, y + r); j++)
            for (int i = Math.Max(0, x - r); i <= Math.Min(bw - 1, x + r); i++)
                if (buf[(long)j * bw + i] >> 24 == 0) buf[(long)j * bw + i] = 0x01000000;
    }

    // A present: once landed it sits a little way into the snow, and sparkles now and then to invite a click
    public static void GiftBox(uint* buf, int bw, int bh, Gift g, float t, float s)
    {
        if (g.Hidden) return;
        float bottom = g.Y + g.Size * 0.5f;
        if (g.Landed) bottom = MathF.Min(bottom + 3, g.On.TopY);   // sink in a little, but never through the surface
        giftArt.Draw(buf, bw, bh, g.Wrap, g.X * s, bottom * s, g.Size / GiftArtSize * s, still: g.Landed, angle: t < g.ShakenUntil ? 0.13f * MathF.Sin(t * 36) : 0);
        if (!g.Landed) return;
        Drift(buf, bw, bh, g.On, g.X, g.Size * 0.85f, 3.5f, s);
        float a = MathF.Sin(t * 1.8f + g.Phase);
        if (a > 0.86f)
            Glow(buf, bw, bh, (g.X + g.Size * 0.45f) * s, (bottom - g.Size * 0.85f) * s, 7 * s, (a - 0.86f) / 0.14f * 0.8f, 1f, 0.95f, 0.7f);
    }

    // Firework sparks: glowing dots that fade out, faster ones leave a short streak
    public static void Fireworks(uint* buf, int bw, int bh, List<Particle> ps, float s)
    {
        foreach (var p in ps)
        {
            float a = Math.Clamp(p.Life / p.Max, 0, 1);
            float e = a * a;
            float sp2 = p.Vx * p.Vx + p.Vy * p.Vy;
            if (p.Trail && sp2 > 400)
                Line(buf, bw, bh, p.X * s, p.Y * s, (p.X - p.Vx * 0.045f) * s, (p.Y - p.Vy * 0.045f) * s,
                     MathF.Max(1f * s, p.Size * 0.5f * s), p.R, p.G, p.B, 0.5f * e);
            Glow(buf, bw, bh, p.X * s, p.Y * s, MathF.Max(1.2f * s, p.Size * (0.35f + 0.65f * a) * s), 0.85f * e, p.R, p.G, p.B);
        }
    }

    // Santa in a sleigh pulled by a red-nosed reindeer, flying across the sky.
    // (x, y) is the middle of the sleigh's runners and the deer; dir is +1 facing right, -1 facing left.
    public static void Santa(uint* buf, int bw, int bh, float x, float y, int dir, float t, float s, float angle = 0, int pose = 0)
    {
        float loop = t * SantaLoop % MathF.Tau;
        int frame = Math.Min(SantaFrames - 1, (int)(loop / MathF.Tau * SantaFrames));
        santaArt[pose].Draw(buf, bw, bh, frame, x * s, y * s, s, flip: dir < 0, angle: angle, pivotUp: SantaPivot * SpriteSheet.ArtScale);
        // the nose glows
        float nx = 118 * SantaArt, ny = (MathF.Sin(2 * MathF.Tau * frame / SantaFrames) * 1.6f - 77) * SantaArt + SantaPivot;
        float cs = MathF.Cos(angle), sn = MathF.Sin(angle);
        Glow(buf, bw, bh, (x + dir * (nx * cs - ny * sn)) * s, (y - SantaPivot + nx * sn + ny * cs) * s, 11 * s, 0.38f, 1f, 0.30f, 0.26f);
    }

    static readonly List<Snowball> drawOrder = new();

    public static void World(uint* buf, int bw, int bh, SnowWorld w, float s)
    {
        new Span<uint>(buf, bw * bh).Clear();
        // far + middle flakes, then piles, trees, lights and snowballs, then near flakes and clumps on top
        foreach (var f in w.Flakes) if (!f.Clump && f.Layer < 2) Disc(buf, bw, bh, f.X * s, f.Y * s, f.Size * 1.1f * s, f.Alpha);
        foreach (var k in w.Pals) if (k.Peeks) Friend(buf, bw, bh, k, w.Time, s);      // the snow on the window's edge lies in front of it
        foreach (var p in w.Piles.Values) Pile(buf, bw, bh, p, s);
        Pile(buf, bw, bh, w.Ground, s);
        if (w.Meteor is { } star) ShootingStar(buf, bw, bh, star, s);
        if (w.TreesOn) foreach (var tr in w.Trees) Tree(buf, bw, bh, tr, w.Ground, w.Time, s, w.Gust, w.Night);
        foreach (var k in w.Pals) if (!k.Peeks && k != w.HeldPal) Friend(buf, bw, bh, k, w.Time, s);
        foreach (var ls in w.Lights.Values) Lights(buf, bw, bh, ls, w.Time, s, w.Night);
        if (w.StrandsOn) LightStrands(buf, bw, bh, w, s);
        if (w.ShowOn) Show(buf, bw, bh, w, s);
        // Lower balls first, so a snowman's head sits in front of its body; a dragged ball goes on top
        drawOrder.Clear();
        foreach (var b in w.Balls) if (!b.Hidden) drawOrder.Add(b);
        drawOrder.Sort((a, b) => a.Dragging != b.Dragging ? (a.Dragging ? 1 : -1) : b.Y.CompareTo(a.Y));
        foreach (var b in drawOrder) Ball(buf, bw, bh, b, s);
        foreach (var g in w.Gifts) GiftBox(buf, bw, bh, g, w.Time, s);
        if (w.SleighOn)
        {
            foreach (var (x, y, at) in w.Trail)
            {
                float a = 1 - (w.Time - at);
                Glow(buf, bw, bh, x * s, y * s, (2 + 5 * a) * s, 0.5f * a, 1f, 0.86f, 0.52f);
            }
            if (w.Hat != null) hatArt.Draw(buf, bw, bh, 0, w.Hat.X * s, w.Hat.Y * s, s, angle: w.Hat.Angle);
            Santa(buf, bw, bh, w.SleighX, w.SleighY, w.SleighDir, w.Time, s, w.SleighAngle, w.SantaPose);
        }
        foreach (var f in w.Flakes)
            if (f.Crystal > 0) Crystal(buf, bw, bh, f, w.Time, s);
            else if (f.Clump || f.Layer == 2) Disc(buf, bw, bh, f.X * s, f.Y * s, f.Size * 1.1f * s, f.Alpha);
        Fireworks(buf, bw, bh, w.Particles, s);
        InFront(buf, bw, bh, w, s);
    }

    static readonly SpriteSheet iconArt = new("icon.png", 1, 256, 256, 0, 0);

    /// Santa's hat for the system tray. Icons want plain colors, not colors multiplied by their opacity.
    public static void TrayIcon(uint* buf, int n)
    {
        iconArt.Draw(buf, n, n, 0, 0, 0, n / 256f * SpriteSheet.ArtScale, still: true);
        for (int i = 0; i < n * n; i++)
        {
            uint p = buf[i], a = p >> 24;
            if (a == 0) continue;
            uint Plain(int shift) => Math.Min(255, ((p >> shift & 255) * 255 + a / 2) / a);
            buf[i] = a << 24 | Plain(16) << 16 | Plain(8) << 8 | Plain(0);
        }
    }
}

// MARK: - Language (Chinese or English: the menu, the tips and the greeting)

static class Lang
{
    public static bool Chinese;
    public static string T(string en, string zh) => Chinese ? zh : en;

    /// The line on top of the menu
    public static string UntilChristmas(DateTime now)
    {
        if (now.Month == 12 && now.Day == 25) return T("Merry Christmas! 🎄", "圣诞快乐！🎄");
        var left = Program.NextChristmas(now) - now;
        return left.TotalDays >= 1 ? T($"🎄 {left.Days} d {left.Hours} h until Christmas", $"🎄 离圣诞还有 {left.Days} 天 {left.Hours} 小时")
                                   : T($"🎄 {left.Hours} h {left.Minutes} min until Christmas", $"🎄 离圣诞还有 {left.Hours} 小时 {left.Minutes} 分钟");
    }
}

// MARK: - Win32 plumbing

static unsafe class Program
{
    // --- constants
    const uint WS_POPUP = 0x80000000;
    const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8,
               WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    const int GWL_EXSTYLE = -20, GWL_STYLE = -16;
    const uint WS_CAPTION = 0x00C00000, GW_OWNER = 4;
    const uint WM_DESTROY = 0x2, WM_TIMER = 0x113, WM_DISPLAYCHANGE = 0x7E, WM_NULL = 0,
               WM_APP = 0x8000, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205,
               WM_MOUSEMOVE = 0x200, MK_LBUTTON = 1, WM_MOUSEACTIVATE = 0x21, WM_SETCURSOR = 0x20, WM_CAPTURECHANGED = 0x215;
    const int MA_NOACTIVATE = 3, VK_LBUTTON = 1, IDC_ARROW = 32512, IDC_HAND = 32649;
    const uint MB_OK = 0, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
    const int TIMER_FRAME = 1, TIMER_GUIDE = 2;
    const uint WM_TRAY = WM_APP + 1;
    const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    const uint ULW_ALPHA = 2;
    const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;
    const uint GA_ROOT = 2;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    const uint MF_STRING = 0, MF_GRAYED = 1, MF_CHECKED = 8, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
    const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100;
    const int CMD_PAUSE = 1, CMD_CLEAR = 2, CMD_QUIT = 3, CMD_LIGHTS = 4, CMD_GUIDE = 5,
              CMD_SANTA = 6, CMD_TREES = 7, CMD_STRANDS = 8, CMD_SHOW = 9, CMD_LANGUAGE = 13, CMD_PALS = 14, CMD_CALL = 15,
              CMD_LIGHT = 10, CMD_MEDIUM = 11, CMD_HEAVY = 12,
              CMD_MUSIC = 20, CMD_VOLUME = 30;   // + what to play, + how loud

    // --- structs
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public uint cbSize; public IntPtr hWnd; public uint uID, uFlags, uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO { public int fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }

    delegate IntPtr WndProcFn(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    // --- imports
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
                                         IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc,
                                           ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr hWnd, UIntPtr id);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string name);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string text);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
    [DllImport("user32.dll")] static extern IntPtr CreateIconIndirect(ref ICONINFO info);
    [DllImport("user32.dll")] static extern IntPtr LoadCursorW(IntPtr inst, IntPtr name);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bpp, IntPtr bits);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint msg, ref NOTIFYICONDATAW data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll")] static extern ushort GetUserDefaultUILanguage();
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int index, IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    // --- state
    static WndProcFn wndProc;                 // kept alive so the GC doesn't collect the callback
    static EnumWindowsProc enumProc;
    static IntPtr overlay, tray, screenDC, memDC, dib, bits, trayIcon;
    static int bw, bh;                        // buffer size in physical pixels
    static float scale = 1;                   // physical pixels per logical pixel (DPI / 96)
    static SnowWorld world;
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static double lastT;
    static bool paused;
    static bool catching;                     // overlay currently takes mouse clicks (mouse over a snowball)
    static bool dragging, wasPressed;
    static IntPtr handCursor, arrowCursor;
    static float mouseX, mouseY;              // logical pixels
    static readonly Dictionary<string, string> settings = new();
    static readonly string settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinterIsComing", "settings.txt");
    static readonly List<Win> found = new();
    static readonly StringBuilder clsName = new(64);

    [STAThread]
    static void Main()
    {
        SetProcessDpiAwarenessContext((IntPtr)(-4));   // per-monitor DPI aware v2: real pixel coordinates
        IntPtr inst = GetModuleHandleW(null);

        wndProc = WndProc;
        enumProc = EnumProc;
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
            hInstance = inst,
            hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512),
            lpszClassName = "WinterIsComingWnd",
        };
        RegisterClassExW(ref wc);

        bw = GetSystemMetrics(0);   // SM_CXSCREEN (primary monitor)
        bh = GetSystemMetrics(1);   // SM_CYSCREEN
        // Transparent, click-through, always on top, never takes focus, not in Alt+Tab
        overlay = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                                  "WinterIsComingWnd", "WinterIsComing", WS_POPUP, 0, 0, bw, bh,
                                  IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);
        // A hidden window that owns the tray icon and its menu
        tray = CreateWindowExW(WS_EX_TOOLWINDOW, "WinterIsComingWnd", "WinterIsComing tray", WS_POPUP, 0, 0, 0, 0,
                               IntPtr.Zero, IntPtr.Zero, inst, IntPtr.Zero);

        uint dpi = GetDpiForWindow(overlay);
        scale = dpi > 0 ? dpi / 96f : 1;
        screenDC = GetDC(IntPtr.Zero);
        handCursor = LoadCursorW(IntPtr.Zero, (IntPtr)IDC_HAND);
        arrowCursor = LoadCursorW(IntPtr.Zero, (IntPtr)IDC_ARROW);
        CreateSurface();
        LoadSettings();
        Lang.Chinese = Setting("chinese", (GetUserDefaultUILanguage() & 0x3FF) == 4);   // the language Windows itself uses
        world = new SnowWorld(bw / scale, bh / scale)
        {
            LightsOn = Setting("fairyLights"),     // lights are off by default
            StrandsOn = Setting("lightStrings"),
            SleighOn = Setting("sleigh", true),    // trees and sleigh are on by default
            TreesOn = Setting("trees", true),
            PalsOn = Setting("pals", true),
        };
        Music.Volume = Setting("musicVolume", 1);
        Music.Choice = Setting("music", Music.Off);   // nobody likes a computer that suddenly starts to sing

        ShowWindow(overlay, SW_SHOWNOACTIVATE);
        AddTrayIcon();
        SetTimer(overlay, (UIntPtr)TIMER_FRAME, Cfg.FrameMs, IntPtr.Zero);
        // Show the how-to-play tips once, the very first time the app opens
        if (!Setting("seenGuide"))
        {
            SaveSetting("seenGuide", true);
            SetTimer(overlay, (UIntPtr)TIMER_GUIDE, 1000, IntPtr.Zero);
        }

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    static void CreateSurface()
    {
        if (memDC == IntPtr.Zero) memDC = CreateCompatibleDC(IntPtr.Zero);
        if (dib != IntPtr.Zero) DeleteObject(dib);
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = bw, biHeight = -bh,   // negative = top-down rows
                biPlanes = 1, biBitCount = 32, biCompression = 0,
            }
        };
        dib = CreateDIBSection(memDC, ref bmi, 0, out bits, IntPtr.Zero, 0);
        SelectObject(memDC, dib);
    }

    static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_TIMER:
                if (hWnd != overlay) return IntPtr.Zero;
                if ((long)wParam == TIMER_GUIDE) { KillTimer(overlay, (UIntPtr)TIMER_GUIDE); ShowGuide(); }
                else Tick();
                return IntPtr.Zero;
            case WM_MOUSEACTIVATE:
                return (IntPtr)MA_NOACTIVATE;           // grabbing a snowball never steals focus from your apps
            case WM_SETCURSOR:
                if (hWnd == overlay) { SetCursor(handCursor); return (IntPtr)1; }
                break;
            case WM_LBUTTONDOWN:
                if (hWnd == overlay)
                {
                    UpdateMouse();
                    if (world.MouseDown(mouseX, mouseY)) { dragging = true; SetCapture(overlay); }
                }
                return IntPtr.Zero;
            case WM_MOUSEMOVE:
                // Safety net: the button was released somewhere we didn't hear about
                if (hWnd == overlay && dragging && ((uint)wParam.ToInt64() & MK_LBUTTON) == 0) EndDrag();
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                if (hWnd == overlay) EndDrag();
                else break;
                return IntPtr.Zero;
            case WM_CAPTURECHANGED:
                if (hWnd == overlay && dragging) EndDrag();
                return IntPtr.Zero;
            case WM_DISPLAYCHANGE:
                if (hWnd == overlay)
                {
                    bw = GetSystemMetrics(0);
                    bh = GetSystemMetrics(1);
                    CreateSurface();
                    world.Resize(bw / scale, bh / scale);
                }
                return IntPtr.Zero;
            case WM_TRAY:
                uint ev = (uint)(lParam.ToInt64() & 0xFFFF);
                if (ev == WM_RBUTTONUP || ev == WM_LBUTTONUP) ShowMenu();
                return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    static void Tick()
    {
        double now = clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(now - lastT, 1.0 / 20);
        lastT = now;
        Music.Follow(paused, world);
        if (paused) return;

        UpdateMouse();
        var today = Now();
        WatchForChristmas(today);
        world.Night = Darkness(today);
        world.Update(dt, ReadWindows, ReadTaskbarTop, mouseX, mouseY);
        // Windows doesn't always let us see the mouse button (it reads as "up" then), so dragging never relies on
        // this. It is only used to notice clicks that go to a window behind a tree. Bit 0 = clicked since last time.
        int button = GetAsyncKeyState(VK_LBUTTON);
        bool pressed = (button & 0x8000) != 0;
        if ((pressed && !wasPressed || (button & 1) != 0) && !catching) world.Tap(mouseX, mouseY);
        wasPressed = pressed;
        // Don't step in while you are dragging or selecting something in another window
        bool wants = world.WantsMouse(mouseX, mouseY) || world.TapInTheOpen(mouseX, mouseY) && OverDesktop();
        SetCatching(wants && (catching || !pressed));
        Render.World((uint*)bits, bw, bh, world, scale);
        if (catching) Render.Solid((uint*)bits, bw, bh, (int)(mouseX * scale), (int)(mouseY * scale), (int)(12 * scale));

        var dst = new POINT();
        var src = new POINT();
        var size = new SIZE { cx = bw, cy = bh };
        var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };   // AC_SRC_ALPHA
        UpdateLayeredWindow(overlay, screenDC, ref dst, ref size, memDC, ref src, 0, ref blend, ULW_ALPHA);
    }

    // MARK: Christmas

    static Func<DateTime> Now = () => DateTime.Now;
    static DateTime lastLook;

    public static DateTime NextChristmas(DateTime now)
    {
        var day = new DateTime(now.Year, 12, 25);
        return now < day ? day : day.AddYears(1);
    }

    /// 0 by day, 1 at night, with an hour and a half of dusk and dawn in between
    static float Darkness(DateTime now)
    {
        float h = (float)now.TimeOfDay.TotalHours;
        float x = Math.Clamp(h > 12 ? (h - 17) / 1.5f : (7.5f - h) / 1.5f, 0, 1);
        return x * x * (3 - 2 * x);
    }

    /// Count down the last ten seconds of Christmas Eve. If the computer slept through midnight (or the snow was
    /// paused), the celebration still starts within the next ten minutes, once.
    static void WatchForChristmas(DateTime now)
    {
        double left = (NextChristmas(now) - now).TotalSeconds, since = (now - new DateTime(now.Year, 12, 25)).TotalSeconds;
        if (left <= 10)
        {
            if (!world.ShowOn || world.ShowTime >= 0) world.StartShow((float)left);
            world.ShowTime = -(float)left;              // stay in step with the clock, however slow the frames are
        }
        else if (since >= 0 && since < 600 && !world.ShowOn && lastLook != default && lastLook < now.AddSeconds(-since)) world.StartShow(0);
        lastLook = now;
    }

    // MARK: Mouse

    static void UpdateMouse()
    {
        GetCursorPos(out POINT pt);
        mouseX = pt.X / scale;
        mouseY = pt.Y / scale;
    }

    /// Nothing but the desktop under the mouse (no menu, tool window, …)? Then a tree there may take the click.
    static bool OverDesktop()
    {
        GetCursorPos(out POINT pt);
        IntPtr h = GetAncestor(WindowFromPoint(pt), GA_ROOT);
        if (h == overlay) return true;                  // we are taking clicks here already, nothing is above us
        clsName.Clear();
        GetClassNameW(h, clsName, clsName.Capacity);
        string cls = clsName.ToString();
        if (cls == "Progman" || cls == "WorkerW") return true;
        // Wallpaper and desktop-organizer apps put their own window over the whole desktop
        return GetWindowRect(h, out RECT rc) && rc.Left <= 0 && rc.Top <= 0 && rc.Right >= bw && rc.Bottom >= bh - 100;
    }

    static void EndDrag()
    {
        if (!dragging) return;
        dragging = false;
        world.MouseUp();
        ReleaseCapture();
    }

    /// The overlay is click-through (WS_EX_TRANSPARENT) except while the mouse is over a snowball,
    /// so you can grab the ball without clicking whatever is underneath.
    static void SetCatching(bool on)
    {
        if (on == catching) return;
        catching = on;
        long ex = GetWindowLongPtrW(overlay, GWL_EXSTYLE).ToInt64();
        ex = on ? ex & ~(long)WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;
        SetWindowLongPtrW(overlay, GWL_EXSTYLE, (IntPtr)ex);
        if (!on) SetCursor(arrowCursor);
    }

    // MARK: Settings (a tiny key=value file in %APPDATA%\WinterIsComing)

    static void LoadSettings()
    {
        try
        {
            if (!File.Exists(settingsPath)) return;
            foreach (var line in File.ReadAllLines(settingsPath))
            {
                int i = line.IndexOf('=');
                if (i > 0) settings[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
        }
        catch { /* no settings yet, or unreadable: use the defaults */ }
    }

    static bool Setting(string key, bool def = false) => settings.TryGetValue(key, out var v) ? v == "1" : def;
    static int Setting(string key, int def) => settings.TryGetValue(key, out var v) && int.TryParse(v, out int n) ? n : def;

    static void SaveSetting(string key, bool value) => SaveSetting(key, value ? 1 : 0);

    static void SaveSetting(string key, int value)
    {
        settings[key] = value.ToString();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            var lines = new List<string>();
            foreach (var kv in settings) lines.Add(kv.Key + "=" + kv.Value);
            File.WriteAllLines(settingsPath, lines);
        }
        catch { /* not being able to remember a setting is not worth crashing over */ }
    }

    /// A small how-to-play note: the app has no window, so this is where people learn the tricks
    static void ShowGuide()
    {
        string text = Lang.T(
            "It's snowing on your desktop! Here's what you can do:\n\n" +
            "•  Roll a snowball: slide your mouse sideways over snow\n" +
            "•  Push it: roll one snowball into another\n" +
            "•  Carry it: hold the left mouse button on a snowball and drag\n" +
            "•  Build a snowman: stack three snowballs\n" +
            "•  Make snow fly: drag a window\n" +
            "•  Santa flies all over the screen: rest the mouse on him, then drag him, or throw him! 🎅\n" +
            "•  He drops presents: click one, there are four different surprises inside 🎁\n" +
            "•  Presents land on your windows too; drag the window to shake them off\n" +
            "•  Click a tree to shake off its snow 🎄\n" +
            (Render.HasPals ? "•  Little friends live on your windows: click one, stroke its head with the mouse, or pick it up and throw it 🐸\n•  Throw a snowball at the pig, and it throws one back\n•  Tray icon → Call all the little friends: all seven come out at once 🎉\n" : "") +
            "•  Throw a snowball at Santa and see what happens…\n" +
            "•  Hang fairy lights on your windows or across the whole screen: tray icon → Fairy lights\n" +
            "•  Turn on the music box: tray icon → Background music 🎵\n" +
            "•  Leave it running on Christmas Eve: something happens at midnight 🎆\n\n" +
            "Find everything under the Santa hat in the system tray (bottom right; click ^ if you don't see it).",
            "桌面下雪啦！你可以这样玩：\n\n" +
            "•  滚雪球：鼠标在雪上左右滑\n" +
            "•  推雪球：用一个雪球去撞另一个\n" +
            "•  搬雪球：按住左键拖着走\n" +
            "•  堆雪人：三个雪球叠起来\n" +
            "•  抖雪：拖动窗口，上面的雪会飞下来\n" +
            "•  圣诞老人会满屏飞：鼠标在他身上停一下，就能拖着他走，还能把他甩出去 🎅\n" +
            "•  他会丢礼物：点开看看，里面有四种惊喜 🎁\n" +
            "•  礼物也会落在窗口上，拖动窗口就能抖下来\n" +
            "•  点一下圣诞树，抖掉树上的雪 🎄\n" +
            (Render.HasPals ? "•  窗口上住着小伙伴：点一下，用鼠标来回摸摸头，或者按住拎起来甩出去 🐸\n•  拿雪球砸黄猪，它会砸回来\n•  托盘菜单里点“小伙伴全体集合”，七只一起跑出来 🎉\n" : "") +
            "•  拿雪球砸圣诞老人，看看会怎样……\n" +
            "•  挂灯串：可以挂在窗口上，也可以横跨整个屏幕，在托盘菜单里打开\n" +
            "•  听八音盒：托盘菜单里点“背景音乐”，有三首圣诞歌 🎵\n" +
            "•  平安夜让它一直开着，零点有惊喜 🎆\n\n" +
            "所有开关都在屏幕右下角的圣诞帽图标里（没看到就点一下 ^）。");
        MessageBoxW(IntPtr.Zero, text, Lang.T("Welcome to WinterIsComing ❄", "欢迎来到 WinterIsComing ❄"), MB_OK | MB_ICONINFORMATION | MB_SETFOREGROUND | MB_TOPMOST);
    }

    // MARK: Windows on screen

    static List<Win> ReadWindows()
    {
        found.Clear();
        EnumWindows(enumProc, IntPtr.Zero);       // top-level windows, front to back
        return new List<Win>(found);
    }

    static bool EnumProc(IntPtr h, IntPtr _)
    {
        if (h == overlay || h == tray) return true;
        if (!IsWindowVisible(h) || IsIconic(h)) return true;
        long ex = GetWindowLongPtrW(h, GWL_EXSTYLE).ToInt64();
        if ((ex & WS_EX_TOOLWINDOW) != 0) return true;                       // tool windows, popups
        if ((ex & WS_EX_TRANSPARENT) != 0 && (ex & WS_EX_LAYERED) != 0) return true;  // other overlays
        // Menus, right-click menus and other popups: no title bar, and owned by an app window, always on top
        // or never activated. Real app windows (even frameless ones) are none of these.
        long style = GetWindowLongPtrW(h, GWL_STYLE).ToInt64();
        bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
        bool owned = GetWindow(h, GW_OWNER) != IntPtr.Zero;
        if (!hasCaption && (owned || (ex & WS_EX_TOPMOST) != 0 || (ex & WS_EX_NOACTIVATE) != 0)) return true;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true; // other desktops, hidden UWP
        if (GetWindowTextLengthW(h) == 0) return true;
        clsName.Clear();
        GetClassNameW(h, clsName, clsName.Capacity);
        string cls = clsName.ToString();
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;

        // The visible frame (GetWindowRect includes invisible resize borders on Windows 10/11)
        if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT rc, Marshal.SizeOf<RECT>()) != 0)
            GetWindowRect(h, out rc);
        float l = rc.Left / scale, t = rc.Top / scale, r = rc.Right / scale, b = rc.Bottom / scale;
        if (r - l < 80 || b - t < 40) return true;
        found.Add(new Win(h.ToInt64(), l, t, r, b));
        return true;
    }

    // Top edge of the taskbar when it sits at the bottom and is visible; otherwise null
    static float? ReadTaskbarTop()
    {
        IntPtr tb = FindWindowW("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero || !IsWindowVisible(tb) || !GetWindowRect(tb, out RECT rc)) return null;
        int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
        if (w <= h || rc.Top < bh / 2 || rc.Top >= bh - 4) return null;   // not at the bottom, or auto-hidden
        return rc.Top / scale;
    }

    // MARK: Tray icon and menu

    static void AddTrayIcon()
    {
        const int n = 32;
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = n, biHeight = -n, biPlanes = 1, biBitCount = 32,
            }
        };
        IntPtr color = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr px, IntPtr.Zero, 0);
        Render.TrayIcon((uint*)px, n);
        IntPtr mask = CreateBitmap(n, n, 1, 1, IntPtr.Zero);
        var info = new ICONINFO { fIcon = 1, hbmMask = mask, hbmColor = color };
        trayIcon = CreateIconIndirect(ref info);
        DeleteObject(color);
        DeleteObject(mask);

        var nid = TrayData();
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    static NOTIFYICONDATAW TrayData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = tray, uID = 1, uCallbackMessage = WM_TRAY, hIcon = trayIcon,
        szTip = Lang.T("WinterIsComing ❄", "桌面下雪 ❄"), szInfo = "", szInfoTitle = "",
    };

    static void ShowMenu()
    {
        IntPtr menu = CreatePopupMenu(), amount = CreatePopupMenu(), music = CreatePopupMenu();
        AppendMenuW(menu, MF_STRING | MF_GRAYED, UIntPtr.Zero, Lang.UntilChristmas(Now()));
        AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenuW(menu, MF_STRING, (UIntPtr)CMD_PAUSE, paused ? Lang.T("Resume snow", "继续下雪") : Lang.T("Pause snow", "暂停下雪"));
        AppendMenuW(amount, MF_STRING | (Cfg.TargetFlakes == 120 ? MF_CHECKED : 0), (UIntPtr)CMD_LIGHT, Lang.T("Light", "小雪"));
        AppendMenuW(amount, MF_STRING | (Cfg.TargetFlakes == 260 ? MF_CHECKED : 0), (UIntPtr)CMD_MEDIUM, Lang.T("Medium", "中雪"));
        AppendMenuW(amount, MF_STRING | (Cfg.TargetFlakes == 500 ? MF_CHECKED : 0), (UIntPtr)CMD_HEAVY, Lang.T("Heavy", "大雪"));
        AppendMenuW(menu, MF_POPUP, (UIntPtr)(ulong)amount.ToInt64(), Lang.T("Snow amount", "雪量"));
        AppendMenuW(menu, MF_STRING | (world.LightsOn ? MF_CHECKED : 0), (UIntPtr)CMD_LIGHTS, Lang.T("Fairy lights on windows ✨", "窗口灯串 ✨"));
        AppendMenuW(menu, MF_STRING | (world.StrandsOn ? MF_CHECKED : 0), (UIntPtr)CMD_STRANDS, Lang.T("Fairy lights across the screen ✨", "全屏灯串 ✨"));
        AppendMenuW(menu, MF_STRING | (world.SleighOn ? MF_CHECKED : 0), (UIntPtr)CMD_SANTA, Lang.T("Flying Santa 🎅", "圣诞老人 🎅"));
        AppendMenuW(menu, MF_STRING | (world.TreesOn ? MF_CHECKED : 0), (UIntPtr)CMD_TREES, Lang.T("Christmas trees 🎄", "圣诞树 🎄"));
        if (Render.HasPals) AppendMenuW(menu, MF_STRING | (world.PalsOn ? MF_CHECKED : 0), (UIntPtr)CMD_PALS, Lang.T("Little friends 🐸", "小伙伴 🐸"));
        if (Render.HasPals) AppendMenuW(menu, MF_STRING, (UIntPtr)CMD_CALL, Lang.T("Call all the little friends 🎉", "小伙伴全体集合 🎉"));
        void Tune(int what, string name) => AppendMenuW(music, MF_STRING | (Music.Choice == what ? MF_CHECKED : 0), (UIntPtr)(CMD_MUSIC + what), name);
        void Loudness(int how, string name) => AppendMenuW(music, MF_STRING | (Music.Volume == how ? MF_CHECKED : 0), (UIntPtr)(CMD_VOLUME + how), name);
        Tune(Music.Off, Lang.T("Off", "关"));
        Tune(Music.InTurn, Lang.T("All three in turn", "三首轮流"));
        for (int k = 0; k < Song.All.Length; k++) Tune(Music.Only + k, Song.Name(k));
        AppendMenuW(music, MF_SEPARATOR, UIntPtr.Zero, null);
        Loudness(0, Lang.T("Quiet", "小声"));
        Loudness(1, Lang.T("Medium", "中等"));
        Loudness(2, Lang.T("Loud", "大声"));
        AppendMenuW(menu, MF_POPUP | (Music.Choice != Music.Off ? MF_CHECKED : 0), (UIntPtr)(ulong)music.ToInt64(), Lang.T("Background music 🎵", "背景音乐 🎵"));
        AppendMenuW(menu, MF_STRING, (UIntPtr)CMD_SHOW, Lang.T("Preview the midnight show 🎆", "预览零点烟花 🎆"));
        AppendMenuW(menu, MF_STRING, (UIntPtr)CMD_CLEAR, Lang.T("Clear snow", "清空积雪"));
        AppendMenuW(menu, MF_STRING, (UIntPtr)CMD_GUIDE, Lang.T("How to play", "玩法说明"));
        AppendMenuW(menu, MF_STRING, (UIntPtr)CMD_LANGUAGE, Lang.T("中文", "English"));
        AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenuW(menu, MF_STRING, (UIntPtr)CMD_QUIT, Lang.T("Quit", "退出"));

        GetCursorPos(out POINT pt);
        SetForegroundWindow(tray);   // so the menu closes when you click elsewhere
        int cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, tray, IntPtr.Zero);
        PostMessageW(tray, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);   // also destroys the submenus

        switch (cmd)
        {
            case CMD_PAUSE:
                paused = !paused;
                if (paused) { EndDrag(); SetCatching(false); }
                ShowWindow(overlay, paused ? SW_HIDE : SW_SHOWNOACTIVATE);
                break;
            case CMD_LIGHTS:
                world.LightsOn = !world.LightsOn;
                SaveSetting("fairyLights", world.LightsOn);
                break;
            case CMD_STRANDS:
                world.StrandsOn = !world.StrandsOn;
                SaveSetting("lightStrings", world.StrandsOn);
                break;
            case CMD_SANTA:
                world.SleighOn = !world.SleighOn;
                SaveSetting("sleigh", world.SleighOn);
                break;
            case CMD_TREES:
                world.TreesOn = !world.TreesOn;
                SaveSetting("trees", world.TreesOn);
                break;
            case CMD_PALS:
                world.PalsOn = !world.PalsOn;
                SaveSetting("pals", world.PalsOn);
                break;
            case CMD_CALL:
                if (paused) { paused = false; ShowWindow(overlay, SW_SHOWNOACTIVATE); }
                world.CallPals();
                SaveSetting("pals", true);
                break;
            case CMD_SHOW:
                if (paused) { paused = false; ShowWindow(overlay, SW_SHOWNOACTIVATE); }
                world.StartShow(5);
                break;
            case CMD_LANGUAGE:
                Lang.Chinese = !Lang.Chinese;
                SaveSetting("chinese", Lang.Chinese);
                var tip = TrayData();
                tip.uFlags = NIF_TIP;
                Shell_NotifyIconW(NIM_MODIFY, ref tip);
                break;
            case CMD_GUIDE: ShowGuide(); break;
            case CMD_LIGHT: Cfg.TargetFlakes = 120; break;
            case CMD_MEDIUM: Cfg.TargetFlakes = 260; break;
            case CMD_HEAVY: Cfg.TargetFlakes = 500; break;
            case CMD_CLEAR: EndDrag(); world.ClearAll(); break;
            case CMD_QUIT: Quit(); break;
            case >= CMD_MUSIC and < CMD_VOLUME:
                Music.Choice = cmd - CMD_MUSIC;
                SaveSetting("music", Music.Choice);
                break;
            case >= CMD_VOLUME:
                Music.Volume = cmd - CMD_VOLUME;
                SaveSetting("musicVolume", Music.Volume);
                break;
        }
    }

    static void Quit()
    {
        KillTimer(overlay, (UIntPtr)TIMER_FRAME);
        var nid = TrayData();
        Shell_NotifyIconW(NIM_DELETE, ref nid);
        DestroyWindow(overlay);
        DestroyWindow(tray);
        Music.Quit();
        PostQuitMessage(0);
    }
}
