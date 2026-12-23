// The small things that keep the scene alive: a gust of wind now and then, real snow crystals between the flakes,
// and evenings with warmer lights and a shooting star.

using System;

namespace WinterIsComing;

sealed partial class SnowWorld
{
    public float Gust;                // -1 … 1: how hard, and which way, the wind blows right now (0 = calm)
    float gustAt = 25, gustLong = 6, gustDir = 1;

    public float Night;               // 0 by day, 1 when it is dark outside (the app sets it from the clock)
    /// A shooting star: where its head is, how far it flies per second, and its age (it lives for one second)
    public (float x, float y, float vx, float vy, float age)? Meteor;
    float meteorAt = 12;

    void StepWeather(float dt)
    {
        float u = (t - gustAt) / gustLong;
        Gust = u > 0 && u < 1 ? gustDir * MathF.Pow(MathF.Sin(u * MathF.PI), 2) : 0;
        if (u >= 1)
        {
            gustAt = t + Rnd.F(35, 80);
            gustLong = Rnd.F(5, 7.5f);
            gustDir = Rnd.F(0, 1) < 0.5f ? 1 : -1;
        }
        if (MathF.Abs(Gust) > 0.35f && Rnd.F(0, 1) < 26 * dt * MathF.Abs(Gust)) BlowSnowOff();

        if (Meteor is { } m)
        {
            m = (m.x + m.vx * dt, m.y + m.vy * dt, m.vx, m.vy, m.age + dt);
            Meteor = m.age < 1 ? m : null;
        }
        else if (Night > 0.6f && t >= meteorAt)
        {
            int dir = Rnd.F(0, 1) < 0.5f ? 1 : -1;
            float speed = W * Rnd.F(0.4f, 0.55f);
            Meteor = (dir > 0 ? W * Rnd.F(0.05f, 0.45f) : W * Rnd.F(0.55f, 0.95f), H * Rnd.F(0.05f, 0.24f), dir * speed, H * Rnd.F(0.13f, 0.28f), 0);
            meteorAt = t + Rnd.F(25, 70);
        }
    }

    /// The wind takes a little snow along from the top of a window or from the ground
    void BlowSnowOff()
    {
        int pick = Rnd.Pick(Order.Count + 1);
        long id = GroundId;
        var p = Ground;
        if (pick < Order.Count) { id = Order[pick].Id; if (!Piles.TryGetValue(id, out p)) return; }
        int c = Rnd.Pick(p.Count);
        if (p.Occ[c] || p.H[c] < 3) return;
        p.H[c] -= 1.4f;
        p.Dirty = true;
        SpawnClump(p.ColX(c), p.Surface(c) - 2, Gust * Rnd.F(130, 280), -Rnd.F(30, 90), id, front: p == Ground);
    }
}

unsafe static partial class Render
{
    static readonly SpriteSheet crystalArt = new("crystals.png", 3, 56, 56, 28, 28);

    static void Crystal(uint* buf, int bw, int bh, Flake f, float t, float s) =>
        crystalArt.Draw(buf, bw, bh, f.Crystal - 1, f.X * s, f.Y * s, f.Size / 22 * s, angle: 0.01f + f.Phase + t * f.Spin);

    static void ShootingStar(uint* buf, int bw, int bh, (float x, float y, float vx, float vy, float age) m, float s)
    {
        float a = MathF.Sin(MathF.Min(1, m.age) * MathF.PI);
        const int n = 14;
        for (int i = 0; i < n; i++)                                   // the tail gets thinner and fainter
        {
            float f0 = i / (float)n, f1 = (i + 1) / (float)n, len = 0.24f * a;
            Line(buf, bw, bh, (m.x - m.vx * len * f0) * s, (m.y - m.vy * len * f0) * s, (m.x - m.vx * len * f1) * s, (m.y - m.vy * len * f1) * s,
                 MathF.Max(0.7f, 2.4f * (1 - f0)) * s, 1f, 0.97f, 0.86f, a * 0.85f * (1 - f0) * (1 - f0));
        }
        Glow(buf, bw, bh, m.x * s, m.y * s, 11 * s, 0.6f * a, 1f, 0.95f, 0.78f);
        Circle(buf, bw, bh, m.x * s, m.y * s, 1.6f * s, 1, 1, 1, a);
    }
}
