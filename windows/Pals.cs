// Little friends that live on your windows. One strolls along the snowy edge, waves, sits down and dozes off;
// the others only peek over the top of a window with their arms on the edge. Click one, or drag its window
// away, and see what happens. The menu can call all seven of them out at once. What else they get up to is in PalPlay.cs.
// The pictures are in art/pals.png; without that file this part stays switched off.

using System;
using System.Collections.Generic;

namespace WinterIsComing;

enum PalState { Rise, Walk, Stand, Sit, Nap, Cheer, Angry, Sink, Held, Tumble, Roll, Dizzy, Purr, Throw, Fetch, Unwrap }     // from Held on: PalPlay.cs

sealed class Pal
{
    public const int Strolling = 0, Standing = 1, Sitting = 2, Cheering = 3, FirstPeeker = 4, Pig = 6;   // rows of Render.PalActs
    public const int Peekers = 3;

    public float X, Y, Vx, Vy;        // (X, Y) = the ground under its middle
    public int Dir = 1;               // facing: 1 right, -1 left
    public PalState State = PalState.Rise;
    public int Look;                  // which picture it shows
    public bool Hello;                // it waves before anything else
    public float Since, Until;        // when this state began / ends
    public float Steps;               // how far it has walked, for the legs
    public float RunUntil, LeaveAt;
    public Pile On;                   // the snow it stands on (null = in the air)
    public Pile Ignore;               // just thrown off this window: don't land right back on it
    public float IgnoreUntil;
    public float Print;               // distance since the last footprint
    public int Hits;                  // snowballs the pig has taken so far
    public float Along;               // peeking: how far from the window's left edge
    public bool Scared;               // jumped with fright: it will run off
    public float Angle, Spin;         // hanging from the mouse, flying or rolling: turned clockwise by this much, and how fast
    public float RollFrom, RollTo;
    public float HoldUp;              // the mouse holds it this far above its feet
    public float HeartAt;             // being stroked: when the next heart rises
    public bool Loaded;               // it has a snowball ready …
    public Pal Foe;                   // … for this one (nobody: for Santa, and the pig means you)
    public Gift Goal;                 // the present it is after

    public bool Peeks => Look >= FirstPeeker;
}

sealed partial class SnowWorld
{
    public bool PalsOn = true;
    public readonly List<Pal> Pals = new();   // the ones that are out: usually one on top of a window and one that peeks
    float strollAt = 6, peekAt = 16;  // when the next one shows up
    float partyUntil, cheerAt;        // everybody has been called out
    Pile lastStroll, lastPeek;
    readonly List<int> faces = new(); // shuffled, so every one gets its turn
    const float PalRoom = 96, PalFoot = 16, PeekHalf = 50, RiseTime = 0.7f, SinkTime = 0.6f, DuckTime = 0.2f;
    const float PartyTime = 45;
    const int PartyOnTop = 4;         // … and all of the peekers
    public const float BobTime = 1.7f;

    bool Party => t < partyUntil;

    void StepPals(float dt, float mx, float my)
    {
        if (!PalsOn || !Render.HasPals) { Pals.Clear(); StopPlaying(); partyUntil = 0; return; }
        foreach (var k in Pals.ToArray())
            if (k.Peeks) StepPeeker(k);
            else if (k.State == PalState.Held) Dangle(k, dt, mx, my);
            else StepStroller(k, dt);
        StepPlay(dt, mx, my);
        int peeking = Pals.FindAll(k => k.Peeks).Count, onTop = Pals.Count - peeking;
        if (t >= strollAt && onTop < (Party ? PartyOnTop : 1)) strollAt = t + (BringPal(false) ? 0.22f : Party ? 0.6f : 3);
        if (t >= peekAt && peeking < (Party ? Pal.Peekers : 1)) peekAt = t + (BringPal(true) ? 0.3f : Party ? 0.6f : 3);
        if (Party && t >= cheerAt) { cheerAt = t + (ShowOn && ShowTime < Cfg.ShowSec ? 3.5f : 14); PalsCheer(); }
    }

    /// Everybody out! They pop up all over the place, jump for joy together, and stay for a while.
    /// Called again, they jump again, and whoever is missing comes back.
    public void CallPals(float jumpIn = 4)
    {
        PalsOn = true;
        partyUntil = t + PartyTime;
        cheerAt = t + jumpIn;
        nextFight = MathF.Max(t + jumpIn + 3, MathF.Min(nextFight, t + jumpIn + 6));
        nextFetch = MathF.Min(nextFetch, t + jumpIn + 2);
        strollAt = t;
        peekAt = t + 0.1f;
        foreach (var k in Pals)
        {
            k.LeaveAt = partyUntil + Rnd.F(0, 8);
            if (k.Peeks && k.State == PalState.Stand) k.Until = k.LeaveAt;
        }
        PalsCheer();
    }

    void PalsCheer()
    {
        foreach (var k in Pals)
        {
            if (k.On == null || k.State is PalState.Rise or PalState.Sink or PalState.Angry or PalState.Purr or PalState.Roll) continue;
            if (k.Peeks) Next(k, PalState.Cheer, BobTime, BobTime);
            else PalJumps(k, k.Dir, 0, -330, null, scared: false);
        }
    }

    /// What the fewest of them are doing, so that together they show all they can
    PalState Rarest()
    {
        var best = PalState.Stand;
        int least = 99;
        foreach (var state in new[] { PalState.Stand, PalState.Sit, PalState.Cheer, PalState.Walk })
        {
            int n = Pals.FindAll(k => !k.Peeks && k.State == state).Count;
            if (n < least) (best, least) = (state, n);
        }
        return best;
    }

    void JoinIn(Pal k)
    {
        var state = Rarest();
        if (state == PalState.Cheer) Next(k, state, 1.6f, 2.4f); else Next(k, state, 4, 8);
    }

    void StepStroller(Pal k, float dt)
    {
        if (k.On == null) { PalInTheAir(k, dt); return; }
        int c = k.On.Col(k.X);
        if (c < 0 || k.On.Occ[c]) { StrollerLeaves(k); return; }     // another window slid in front of it
        k.Y = SnowTop(k.On, k.X) + 1;
        if (StepPlay(k, dt)) return;
        bool done = t >= k.Until;
        switch (k.State)
        {
            case PalState.Rise:
                if (!done) break;
                if (Party) JoinIn(k); else Next(k, PalState.Stand, 4, 6);
                k.Hello = k.State == PalState.Stand;
                break;
            case PalState.Sink: if (done) StrollerLeaves(k); break;
            case PalState.Cheer:
                if (!done) break;
                if (k.Foe is { On: not null } && Pals.Contains(k.Foe)) ThrowsAt(k, k.Foe);         // right back at you!
                else if (t < k.RunUntil) Next(k, PalState.Walk, 1.2f, 1.8f);
                else if (Party) JoinIn(k);
                else Next(k, PalState.Stand, 3, 6);
                break;
            case PalState.Walk:
                PalWalks(k, dt);
                if (!done || GoesForPresent(k)) break;
                if (Party) JoinIn(k); else Next(k, Rnd.F(0, 1) < 0.5f ? PalState.Stand : PalState.Sit, 4, 9);
                break;
            default:
                if (!done) break;
                if (t >= k.LeaveAt) Next(k, PalState.Sink, SinkTime, SinkTime);
                else if (k.State != PalState.Nap && GoesForPresent(k)) break;
                else if (Party) JoinIn(k);
                else if (k.State == PalState.Stand && Rnd.F(0, 1) < 0.35f) Next(k, PalState.Sit, 7, 14);
                else if (k.State == PalState.Sit && Rnd.F(0, 1) < 0.4f) Next(k, PalState.Nap, 10, 20);
                else if (k.State == PalState.Nap) Next(k, PalState.Sit, 3, 6);
                else { if (Rnd.F(0, 1) < 0.5f) k.Dir = -k.Dir; Next(k, PalState.Walk, 3, 8); }
                break;
        }
    }

    /// It holds on to its window: when the window moves, it comes along
    void StepPeeker(Pal k)
    {
        k.X = k.On.MinX + k.Along;
        k.Y = k.On.TopY;
        if (!Free(k.On, k.X, PalFoot)) { PeekerLeaves(k, 18, 40); return; }
        if (k.State == PalState.Angry && k.Loaded && t >= k.Since + PigThrowAt) PigThrows(k);
        if (t < k.Until) return;
        if (k.State == PalState.Rise) Next(k, PalState.Stand, 10, 19);
        else if (k.State is PalState.Angry or PalState.Cheer or PalState.Purr) Next(k, PalState.Stand, 6, 12);
        else if (k.State == PalState.Stand) Next(k, PalState.Sink, SinkTime, SinkTime);
        else if (k.RunUntil > 0) PeekerLeaves(k, 1.2f, 2.5f);       // it ducked: soon it is back somewhere else
        else PeekerLeaves(k, 18, 40);
        if (k.State == PalState.Stand) k.Until = MathF.Max(k.Until, k.LeaveAt);
    }

    void Next(Pal k, PalState state, float min, float max)
    {
        k.State = state;
        k.Since = t;
        k.Until = t + Rnd.F(min, max);
        k.Loaded = false;
        k.Goal = null;
        if (k.Peeks) return;
        k.Hello = state == PalState.Stand && (Party || Rnd.F(0, 1) < 0.3f);
        k.Look = state switch
        {
            PalState.Walk or PalState.Fetch or PalState.Held => Pal.Strolling,
            PalState.Sit or PalState.Nap or PalState.Tumble or PalState.Roll or PalState.Dizzy => Pal.Sitting,
            PalState.Purr when k.Look == Pal.Sitting => Pal.Sitting,
            PalState.Cheer or PalState.Unwrap => Pal.Cheering,
            _ => Pal.Standing,
        };
    }

    void StrollerLeaves(Pal k)
    {
        lastStroll = k.On;
        Pals.Remove(k);
        strollAt = t + (Party ? Rnd.F(1.2f, 2.5f) : Rnd.F(15, 35));
    }

    void PeekerLeaves(Pal k, float min, float max)
    {
        lastPeek = k.On;
        Pals.Remove(k);
        peekAt = t + (Party ? Rnd.F(1.2f, 2.5f) : Rnd.F(min, max));
    }

    /// Is there room at this spot? Every column under it has to be in the open
    static bool Free(Pile p, float x, float half)
    {
        int a = p.Col(x - half), b = p.Col(x + half);
        if (a < 0 || b < 0) return false;
        for (int i = a; i <= b; i++) if (p.Occ[i]) return false;
        return true;
    }

    /// Pick a window (or the taskbar) it can climb up from
    bool BringPal(bool peek)
    {
        var spots = new List<(Pile p, float x)>();
        float half = peek ? PeekHalf + 4 : 44, gap = 130;
        void Look(Pile p, int tries)
        {
            if (p.TopY < PalRoom || p.TopY > H + 1 || p.Width < half * 2) return;     // its head would be cut off
            for (int i = 0; i < tries; i++)
            {
                float x = Rnd.F(p.MinX + half, p.MinX + p.Width - half);
                if (x < half || x > W - half || !Free(p, x, half)) continue;
                if (peek && p == Ground && TreesOn && Trees.Exists(tr => MathF.Abs(tr.X - x) < tr.Half + 30)) continue;     // not behind a tree
                if (Pals.Exists(o => MathF.Abs(o.X - x) < gap && MathF.Abs(o.Y - p.TopY) < 90)) continue;                   // nor in front of a friend
                spots.Add((p, x));
                return;
            }
        }
        void Windows() { foreach (var w in Order) if (Piles.TryGetValue(w.Id, out var p)) Look(p, 8); }
        if (Party)
        {
            // everywhere, wherever there are the fewest of them; if need be they move closer together
            for (; spots.Count == 0 && gap > 60; gap -= 26) { Windows(); Look(Ground, 30); }
            int On(Pile p) => Pals.FindAll(o => o.On == p).Count;
            int fewest = 99;
            foreach (var o in spots) fewest = Math.Min(fewest, On(o.p));
            spots.RemoveAll(o => On(o.p) > fewest);
        }
        else
        {
            Windows();
            if (spots.Count > 1) spots.RemoveAll(o => o.p == (peek ? lastPeek : lastStroll));
            if (spots.Count == 0) Look(Ground, 30);                   // no window with enough room
        }
        if (spots.Count == 0) return false;
        var (on, at) = spots[Rnd.Pick(spots.Count)];
        Pals.Add(new Pal
        {
            X = at, Y = peek ? on.TopY : SnowTop(on, at) + 1, On = on, Along = at - on.MinX, Dir = Rnd.F(0, 1) < 0.5f ? 1 : -1,
            Look = peek ? Face() : Pal.Standing, Since = t, Until = t + RiseTime,
            LeaveAt = Party ? partyUntil + Rnd.F(0, 8) : peek ? 0 : t + Rnd.F(60, 120),
        });
        return true;
    }

    /// The next peeker that isn't out yet
    int Face()
    {
        bool Away(int f) => !Pals.Exists(k => k.Look == f);
        if (!faces.Exists(Away)) for (int i = 0; i < Pal.Peekers; i++) faces.Insert(Rnd.Pick(faces.Count + 1), Pal.FirstPeeker + i);
        int at = faces.FindLastIndex(Away), face = faces[at];
        faces.RemoveAt(at);
        return face;
    }

    void PalWalks(Pal k, float dt)
    {
        bool Blocked()
        {
            float ahead = k.X + k.Dir * (PalFoot + 10);
            if (Pals.Exists(o => o != k && o.On == k.On && (o.X - k.X) * k.Dir > 0 && MathF.Abs(o.X - k.X) < (o.Peeks ? 78 : 62))) return true;     // someone is there
            return ahead < 0 || ahead > W || !Free(k.On, ahead, 3);
        }
        if (Blocked())
        {
            k.Dir = -k.Dir;                                           // the edge: turn around
            if (Blocked()) { Next(k, PalState.Sit, 3, 6); return; }
        }
        PalSteps(k, (t < k.RunUntil ? 120 : 26) * dt);
    }

    void PalSteps(Pal k, float step)
    {
        k.X += k.Dir * step;
        k.Steps += step;
        // little footprints in the snow
        k.Print += step;
        if (k.Print < 10) return;
        k.Print = 0;
        int c = k.On.Col(k.X - k.Dir * 8);
        if (c >= 0 && k.On.H[c] > 2) { k.On.H[c] -= 1.3f; k.On.Dirty = true; }
    }

    void PalInTheAir(Pal k, float dt)
    {
        float before = k.Y;
        k.Vy += Cfg.Gravity * dt;
        k.X += k.Vx * dt;
        if (k.X < 40 || k.X > W - 40) { k.X = Math.Clamp(k.X, 40, MathF.Max(40, W - 40)); k.Vx *= -0.5f; k.Spin *= -1; }     // off the side of the screen it bounces
        if (k.State == PalState.Tumble) k.Angle += k.Spin * dt; else k.Angle *= MathF.Exp(-9 * dt);
        k.Y += k.Vy * dt;
        var p = k.Vy > 0 ? LandingSurface(k.X, before, k.Y, t < k.IgnoreUntil ? k.Ignore : null) : null;
        if (p != null)
        {
            k.On = p;
            k.Y = SnowTop(p, k.X) + 1;
            if (k.State == PalState.Tumble) TouchDown(k);
            else
            {
                k.Angle = 0;
                Next(k, PalState.Cheer, 1.3f, 1.9f);
                if (k.Scared) k.RunUntil = k.Until + 1.5f;            // … and then it runs off
            }
            for (int i = 0; i < 8; i++) SpawnClump(k.X + Rnd.F(-24, 24), k.Y - 3, Rnd.F(-80, 80), -Rnd.F(30, 110), BurstId, front: p == Ground);
        }
        else if (k.Y > H + 120) StrollerLeaves(k);
    }

    void PalJumps(Pal k, int away, float vx, float vy, Pile ignore, bool scared = true)
    {
        Next(k, PalState.Cheer, 9, 9);
        k.Scared = scared;
        k.On = null;
        k.Ignore = ignore;
        k.IgnoreUntil = t + 0.35f;
        k.Dir = away;
        k.Vx = vx;
        k.Vy = vy;
    }

    /// Its window was dragged away or closed
    void ShakePals(Pile p, float fx, float fy, bool gone)
    {
        foreach (var k in Pals.FindAll(k => k.On == p))
        {
            if (!k.Peeks) PalJumps(k, fx < 0 ? -1 : 1, fx * 0.5f, MathF.Max(fy * 0.4f, -120) - 150, p);
            else if (gone) PeekerLeaves(k, 4, 10);
        }
    }

    /// The one under a point
    Pal PalAt(float mx, float my)
    {
        bool Hit(Pal k)
        {
            if (k.State is PalState.Rise or PalState.Sink or PalState.Held) return false;
            var (half, tall) = Render.PalSize[k.Look];
            tall -= Render.PalDip(k, t - k.Since);
            return MathF.Abs(mx - k.X) < half && my > k.Y - tall && my <= k.Y + 1;
        }
        return Pals.FindLast(k => !k.Peeks && Hit(k)) ?? Pals.FindLast(k => k.Peeks && Hit(k));     // those on top are in front
    }

    void TapPal(Pal k, float mx)
    {
        if (k.Peeks) { Next(k, PalState.Sink, DuckTime, DuckTime); k.RunUntil = t; }
        else if (k.On != null) { int away = mx < k.X ? 1 : -1; PalJumps(k, away, away * 45, -330, null); }
    }

    /// A thrown snowball hits one of them. The pig loses its temper, and the third one is too much for it;
    /// the others take fright. A ball that is only put down next to them does nothing.
    bool HitPal(Snowball b)
    {
        if (b.By == null && b.Vx * b.Vx + b.Vy * b.Vy < 250 * 250) return false;
        var k = PalAt(b.X, b.Y);
        if (k == null || k == b.By) return false;
        for (int i = 0; i < 14; i++)
            SpawnClump(b.X + Rnd.F(-b.R, b.R), b.Y + Rnd.F(-b.R, b.R), b.Vx * 0.15f + Rnd.F(-130, 130), -Rnd.F(20, 200), BurstId, front: true);
        if (k.Look == Pal.Pig && ++k.Hits < 3) { Next(k, PalState.Angry, 4.8f, 5.6f); k.Loaded = true; k.Foe = b.By; }     // … and hits back
        else
        {
            TapPal(k, b.X - b.Vx * 0.05f);                             // away from where it came from
            k.Foe = Rnd.F(0, 1) < 0.6f ? b.By : null;
        }
        return true;
    }
}

unsafe static partial class Render
{
    // 14 columns; the point (116, 196) of a cell stands on the ground or on the window's edge
    static readonly SpriteSheet palArt = HasPals ? new("pals.png", 14, 232, 216, 116, 196) : null;
    public static bool HasPals => typeof(Render).Assembly.GetManifestResourceInfo("pals.png") != null;

    /// Half the width and the height of each picture on screen, for the mouse
    public static readonly (float half, float tall)[] PalSize = { (26, 90), (31, 83), (26, 75), (40, 77), (44, 74), (41, 82), (43, 82) };

    /// Where the cells of each picture begin. Except for walking (16 steps of a stride) and cheering (7), they are: the head
    /// swaying from one side to the other (an odd number of cells, the middle one looks straight ahead), eyes half shut,
    /// eyes shut, and then one more thing it can do. Period = seconds for swaying there and back.
    public static readonly (int first, int sway, float period, int rounds)[] PalActs =
        { (0, 0, 0, 0), (16, 9, 3.2f, 0), (35, 9, 2.8f, 0), (51, 0, 0, 0), (58, 7, 3.6f, 2), (71, 7, 3.0f, 2), (84, 9, 3.4f, 0) };
    const float PalStride = 39.4f, WaveTime = 2.2f, LookTime = 2.4f;     // a stride in pixels, so the feet don't slide

    static int PalCell(Pal k, float up)
    {
        var (first, sway, period, rounds) = PalActs[k.Look];
        if (k.Look == Pal.Strolling) return (int)(k.Steps / PalStride * 16) % 16;
        if (k.Look == Pal.Cheering) return first + Between(0, 6, 0.5f - 0.5f * MathF.Cos(up * 8));
        int middle = first + sway / 2, half = first + sway, shut = half + 1, more = shut + 1;
        if (k.State == PalState.Rise) return middle;
        if (k.State is PalState.Tumble or PalState.Roll) return shut;
        if (k.State == PalState.Dizzy) return first + Between(0, sway - 1, 0.5f + 0.5f * MathF.Sin(up * 8));
        if (k.State == PalState.Purr) return up < 0.1f ? half : shut;
        if (k.State == PalState.Throw)                                                         // the arm goes up, back, and swings forward
            return up < 0.25f ? more + Between(0, 2, up / 0.25f) : up < 0.5f ? more + 3 : up < 0.68f ? more + 3 + Between(0, 4, (up - 0.5f) / 0.15f) : up < 0.95f ? more + Between(2, 0, (up - 0.68f) / 0.25f) : middle;
        if (k.State == PalState.Sink) return k.RunUntil > 0 && k.Peeks ? shut : middle;       // it squeezes its eyes shut and ducks
        if (k.State == PalState.Nap) return up < 0.2f ? half : more + Between(0, 4, 0.5f - 0.5f * MathF.Cos((up - 0.2f) * 1.7f));
        if (k.Hello && k.Look == Pal.Standing)
        {
            float raised = MathF.Min(up, WaveTime - up) / 0.3f;                                // up goes the arm, wave, and down
            if (raised is > 0 and < 1) return more + Between(0, 2, raised);
            if (raised >= 1) return more + 3 + Between(0, 4, 0.5f + 0.5f * MathF.Sin((up - 0.3f) * 12));
            up -= WaveTime;
        }
        if (k.State == PalState.Angry)                                                         // hit! … and then it fumes
        {
            int h = Between(0, 4, Fury(k, up));
            return up < 0.14f ? shut : h == 0 ? middle : more + 7 + h;
        }
        if (k.Look == Pal.Pig)
        {
            up %= PigFlaps + PigSways + PigHides + 0.3f;
            int Flap(float u) { int v = Between(0, 4, u); return v == 0 ? middle : more + v - 1; }
            if (up < PigFlaps) return Flap(0.5f - 0.5f * MathF.Cos(up / PigFlaps * 4 * MathF.Tau));
            up -= PigFlaps;
            if (up < PigSways) return first + Between(0, sway - 1, 0.5f + 0.5f * MathF.Sin(up / PigSways * MathF.Tau));
            up -= PigSways;
            if (up >= PigHides) return MathF.Abs(up - PigHides - 0.15f) < 0.06f ? shut : half;
            if (up > PigHides - 0.35f) return Flap((PigHides - up) / 0.3f);                    // peekaboo!
            if (up is < 0.35f or > 2.1f) return middle;                                        // hidden: a look to one side, then to the other
            return more + 4 + (up < 1.15f ? up is < 0.42f or > 1.08f ? 1 : 0 : up is < 1.22f or > 2.03f ? 2 : 3);
        }
        float swaying = rounds * period;
        if (rounds > 0 && (up %= swaying + LookTime) > swaying)                                // a peeker looks around now and then
        {
            float g = MathF.Min(up - swaying, swaying + LookTime - up) / 0.35f;
            return g < 0.15f ? middle : more + Between(0, 3, g);
        }
        float blink = up % (period < 2 ? period * 2 : period);                                                     // it blinks when it looks straight ahead
        if (up > 1 && blink < 0.18f) return blink is > 0.04f and < 0.13f ? shut : half;
        return first + Between(0, sway - 1, 0.5f + 0.5f * MathF.Sin(up / period * MathF.Tau));
    }

    const float PigFlaps = 1.7f, PigSways = 3.4f, PigHides = 2.6f;

    static float Ease(float u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }

    /// How angry the pig is, 0 … 1
    static float Fury(Pal k, float up) => Ease((up - 0.14f) / 0.35f) * Ease((k.Until - k.Since - up) / 0.5f);

    /// How far a peeker has ducked down behind the edge: the pig plays peekaboo, until only its eyes look out over the snow
    public static float PalDip(Pal k, float up)
    {
        if (k.State == PalState.Angry)                                                         // hit, and later it ducks to fetch some snow of its own
            return 7 * Ease(up / 0.06f) * Ease((0.3f - up) / 0.2f) + (k.Loaded ? 46 * Ease((up - SnowWorld.PigThrowAt + 0.75f) / 0.2f) * Ease((SnowWorld.PigThrowAt - up) / 0.1f) : 0);
        if (k.State == PalState.Cheer && k.Peeks) return 10 - 10 * MathF.Cos(up / SnowWorld.BobTime * 3 * MathF.Tau);     // up and down for joy
        if (k.Look != Pal.Pig || k.State != PalState.Stand) return 0;
        up = up % (PigFlaps + PigSways + PigHides + 0.3f) - PigFlaps - PigSways;
        if (up <= 0 || up >= PigHides) return 0;
        float snow = 0;
        for (int c = Math.Max(0, k.On.Col(k.X - 14)), i = 0; i * Cfg.ColW < 28 && c + i < k.On.Count; i++) snow = MathF.Max(snow, k.On.H[c + i]);
        return MathF.Max(15, 54 - snow) * Ease(up / 0.25f) * Ease((PigHides - 0.12f - up) / 0.16f);
    }

    static int Between(int a, int b, float u) => a + (int)MathF.Round((b - a) * Math.Clamp(u, 0, 1));

    public static void Friend(uint* buf, int bw, int bh, Pal k, float t, float s)
    {
        float up = t - k.Since, angle = 0, tall = 1;
        float pivot = 0, lower = 0;
        if (k.State is PalState.Held or PalState.Tumble or PalState.Roll)
        {
            angle = k.Dir > 0 ? -k.Angle : k.Angle;                                            // Dir > 0 is drawn mirrored
            pivot = k.State == PalState.Held ? k.HoldUp : 37;
            if (k.State == PalState.Roll) lower = 37 - 37 * MathF.Abs(MathF.Cos(k.Angle)) - 27 * MathF.Abs(MathF.Sin(k.Angle));     // it rolls on its side, too
            lower = MathF.Max(0, lower);
        }
        else if (k.State == PalState.Purr) angle = 0.05f * MathF.Sin(up * 5);
        else if (k.State is PalState.Cheer or PalState.Unwrap) { angle = 0.05f * MathF.Sin(up * 9); tall = k.On == null ? 1.04f : 1; }
        else if (k.State == PalState.Angry) angle = 0.022f * MathF.Sin(up * 40) * Fury(k, up);  // trembling with rage
        else if (k.State != PalState.Walk) tall = 1 + 0.012f * MathF.Sin(t * 2.3f);            // breathing
        float hidden = k.State == PalState.Rise ? 1 - Math.Clamp(up / 0.7f, 0, 1)
                     : k.State == PalState.Sink ? Math.Clamp(up / (k.Until - k.Since), 0, 1) : 0;
        hidden = hidden * hidden * (3 - 2 * hidden);
        // whatever is behind the window stays out of sight
        int below = k.Peeks || hidden > 0 ? Math.Clamp((int)(k.Y * s), 0, bh) : bh;
        palArt.Draw(buf, bw, below, PalCell(k, up), k.X * s, (k.Y + hidden * 100 + PalDip(k, up) + lower) * s, s, flip: k.Dir > 0, angle: angle, pivotUp: pivot * SpriteSheet.ArtScale, tall: tall);
        if (k.State == PalState.Throw && k.Loaded && up > 0.12f) Handful(buf, bw, bh, (k.X - k.Dir * 36) * s, (k.Y - 33 - 20 * Ease((up - 0.1f) / 0.2f)) * s, 7 * s * Ease((up - 0.12f) / 0.12f));
        if (k.State == PalState.Dizzy)                                                         // it sees stars
            for (int i = 0; i < 4; i++)
            {
                float a = up * 5 + i * MathF.Tau / 4, fade = Ease((k.Until - t) / 0.4f);
                Glow(buf, bw, bh, (k.X + 30 * MathF.Cos(a)) * s, (k.Y - 80 + 8 * MathF.Sin(a)) * s, (6 + 2 * MathF.Sin(a)) * s, fade, 1, 0.86f, 0.42f);
            }
        if (k.State == PalState.Angry && up > 0.6f)                                            // it snorts steam from both nostrils
        {
            float f = (up - 0.6f) % 0.95f / 0.75f;
            for (int i = 0; i < 4 && f < 1; i++)
            {
                float g = f - i * 0.09f;
                if (g <= 0) continue;
                float x = 5 + 30 * MathF.Pow(g, 0.7f), y = k.Y - 57 + 5 * g - 3 * MathF.Sin(g * 4), r = 3 + 7.5f * g, a = 0.75f * (1 - f) * MathF.Min(1, g * 8);
                foreach (int side in new[] { -1, 1 }) Glow(buf, bw, below, (k.X + side * x) * s, y * s, r * s, a, 1, 1, 1);
            }
        }
        if (k.State != PalState.Nap) return;
        for (int i = 0; i < 2; i++)                                                            // z z z
        {
            float f = (up * 0.35f + i * 0.5f) % 1, a = MathF.Sin(f * MathF.PI) * 0.9f, r = (2.4f + 3 * f) * s, w = 1.6f * s;
            float x = (k.X - k.Dir * (24 + 10 * f) + MathF.Sin(f * 5 + i) * 3) * s, y = (k.Y - 68 - f * 26) * s;
            foreach (var (width, cr, cg, cb) in new[] { (w * 2.1f, 0.25f, 0.36f, 0.55f), (w, 1f, 1f, 1f) })
            {
                Line(buf, bw, bh, x - r, y - r, x + r, y - r, width, cr, cg, cb, a);
                Line(buf, bw, bh, x + r, y - r, x - r, y + r, width, cr, cg, cb, a);
                Line(buf, bw, bh, x - r, y + r, x + r, y + r, width, cr, cg, cb, a);
            }
        }
    }
}
