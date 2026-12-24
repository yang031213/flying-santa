// Background music: three old carols, played by a music box. There are no recordings in here: the notes are written
// down below, every note is worked out by the program itself, and Windows only gets the finished sound.
// All three tunes are old enough to belong to everybody.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinterIsComing;

// MARK: - The music sheets

/// Melody: "note:beats", R is a rest. Chords: one for every bar. Pickup: beats before the first full bar.
sealed record Song(int Bpm, int Bar, int Pickup, string Melody, string Chords)
{
    public const int Wish = 2;                      // the one for midnight

    const string WishVerse =
        "G5:1 G5:.5 A5:.5 G5:.5 F#5:.5 | E5:1 E5:1 E5:1 | A5:1 A5:.5 B5:.5 A5:.5 G5:.5 | F#5:1 D5:1 D5:1 | " +
        "B5:1 B5:.5 C6:.5 B5:.5 A5:.5 | G5:1 E5:1 D5:.5 D5:.5 | E5:1 A5:1 F#5:1 | ";

    public static readonly Song[] All =
    {
        new(126, 4, 0,                              // Jingle Bells (1857)
            "A5:1 A5:1 A5:2 | A5:1 A5:1 A5:2 | A5:1 C6:1 F5:1.5 G5:.5 | A5:4 | " +
            "Bb5:1 Bb5:1 Bb5:1.5 Bb5:.5 | Bb5:1 A5:1 A5:1 A5:.5 A5:.5 | A5:1 G5:1 G5:1 A5:1 | G5:2 C6:2 | " +
            "A5:1 A5:1 A5:2 | A5:1 A5:1 A5:2 | A5:1 C6:1 F5:1.5 G5:.5 | A5:4 | " +
            "Bb5:1 Bb5:1 Bb5:1.5 Bb5:.5 | Bb5:1 A5:1 A5:1 A5:.5 A5:.5 | C6:1 C6:1 Bb5:1 G5:1 | F5:4",
            "F F F F Bb F G7 C F F F F Bb F C7 F"),
        new(94, 3, 0,                               // Silent Night (1818)
            "D5:1.5 E5:.5 D5:1 | B4:3 | D5:1.5 E5:.5 D5:1 | B4:3 | A5:2 A5:1 | F#5:3 | G5:2 G5:1 | D5:3 | " +
            "E5:2 E5:1 | G5:1.5 F#5:.5 E5:1 | D5:1.5 E5:.5 D5:1 | B4:3 | " +
            "E5:2 E5:1 | G5:1.5 F#5:.5 E5:1 | D5:1.5 E5:.5 D5:1 | B4:3 | " +
            "A5:2 A5:1 | C6:1.5 A5:.5 F#5:1 | G5:3 | B5:3 | G5:1.5 D5:.5 B4:1 | D5:1.5 C5:.5 A4:1 | G4:3 | R:3",
            "G G G G D7 D7 G G C C G G C C G G D7 D7 G G G D7 G G"),
        new(144, 3, 1,                              // We Wish You a Merry Christmas (traditional)
            "D5:1 | " + WishVerse + "G5:2 D5:1 | " +
            "G5:1 G5:1 G5:1 | F#5:2 F#5:1 | G5:1 F#5:1 E5:1 | D5:2 A5:1 | B5:1 A5:1 G5:1 | D6:1 D5:1 D5:.5 D5:.5 | E5:1 A5:1 F#5:1 | G5:2 D5:1 | " +
            WishVerse + "G5:3",
            "G C A7 D B7 Em D7 G G D A7 D G D D7 G G C A7 D B7 Em D7 G"),
    };

    public static string Name(int k) => k switch
    {
        0 => Lang.T("Jingle Bells", "铃儿响叮当"),
        1 => Lang.T("Silent Night", "平安夜"),
        _ => Lang.T("We Wish You a Merry Christmas", "圣诞快乐歌"),
    };

    static string[] Tones(string chord) => (chord switch
    {
        "F" => "F3 C4 F4 A4", "Bb" => "Bb3 D4 F4 Bb4", "G7" => "G3 D4 F4 B4", "C" => "C4 E4 G4 C5", "C7" => "C4 E4 G4 Bb4",
        "G" => "G3 D4 G4 B4", "D7" => "D4 F#4 A4 C5", "D" => "D4 F#4 A4 D5", "A7" => "A3 E4 G4 C#5", "B7" => "B3 D#4 F#4 A4",
        "Em" => "E4 G4 B4 E5", _ => throw new ArgumentException(chord),
    }).Split(' ');

    /// "F#5" → 78, the number of the piano key
    static int Key(string s)
    {
        int n = "C D EF G A B".IndexOf(s[0]) + s[1] switch { '#' => 1, 'b' => -1, _ => 0 };
        return n + 12 * (s[^1] - '0' + 1);
    }

    /// Every note to pluck: (beat, key, how hard)
    public List<(double Beat, int Key, double Force)> Notes(out double beats)
    {
        var notes = new List<(double, int, double)>();
        beats = 0;
        foreach (var word in Melody.Split(' '))
        {
            int i = word.IndexOf(':');
            if (i < 0) continue;                                                            // a bar line
            if (word[0] != 'R') notes.Add((beats, Key(word[..i]), (beats - Pickup) % Bar == 0 ? 0.62 : 0.54));
            beats += double.Parse(word[(i + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        }
        int melody = notes.Count;
        var chords = Chords.Split(' ');
        for (int c = 0; c < chords.Length; c++)
        {
            var tones = Tones(chords[c]);
            // The last chord is rolled, from the bottom up
            (double, int)[] figure = c == chords.Length - 1 ? new[] { (0, 0), (0.33, 1), (0.66, 2), (1.0, 3) }
                                   : Bar == 4 ? new[] { (0.0, 0), (1, 2), (2, 1), (3, 3) } : new[] { (0.0, 0), (1, 2), (2, 3) };
            foreach (var (off, tone) in figure)
            {
                double at = Pickup + c * Bar + off;
                int key = Key(tones[tone]);
                bool taken = false;                                                         // the melody is plucking that very tooth
                for (int i = 0; i < melody; i++) taken |= notes[i].Item2 == key && Math.Abs(notes[i].Item1 - at) < 0.05;
                if (!taken) notes.Add((at, key, off == 0 ? 0.30 : 0.20));
            }
        }
        return notes;
    }
}

// MARK: - The music box itself

static class MusicBox
{
    public const int Rate = 44100;

    /// The whole song as finished sound: left, right, left, right, … Takes about a second to work out.
    public static short[] Perform(Song song)
    {
        var rnd = new Random(1224);
        double Between(double a, double b) => a + (b - a) * rnd.NextDouble();
        var notes = song.Notes(out double beats);
        double slowFrom = beats - 2 * song.Bar;                                             // the spring runs down over the last two bars
        double At(double beat) { double k = Math.Max(0, beat - slowFrom); return 0.15 + (beat + 0.035 * k * k / song.Bar) * 60 / song.Bpm; }

        int length = (int)((At(beats) + 3.45) * Rate);
        var dry = new float[length];
        var plucks = new List<(int Start, int Key, float Force)>();
        foreach (var (beat, key, force) in notes)
            plucks.Add(((int)((At(beat) + Between(0, 0.007)) * Rate), key, (float)(force * Between(0.93, 1.04))));
        // Before a tooth is plucked again it is silenced, as in a real music box: two waves of the same note could cancel out
        plucks.Sort((a, b) => b.Start.CompareTo(a.Start));
        var teeth = new Dictionary<int, float[]>();
        var next = new Dictionary<int, int>();
        foreach (var (start, key, force) in plucks)
        {
            if (!teeth.TryGetValue(key, out var tooth)) teeth[key] = tooth = Tooth(key, rnd);
            int n = Math.Min(tooth.Length, length - start), damp = 0;
            if (next.TryGetValue(key, out int again) && again - start < n) { n = again - start; damp = Math.Min(n, Rate * 3 / 100); }
            for (int i = 0; i < n - damp; i++) dry[start + i] += force * tooth[i];
            for (int i = n - damp; i < n; i++) dry[start + i] += force * tooth[i] * (0.5f + 0.5f * MathF.Cos(MathF.PI * (i - n + damp) / damp));
            next[key] = start;
        }

        var wet = Room(dry, rnd);
        double sum = 0, peak = 0;
        for (int i = 0; i < length; i++)
        {
            double fade = Math.Min(1, (length - i) / (1.2 * Rate));
            wet[i] = (dry[i] * new Complex(1, 1) + 0.32 * wet[i]) * (fade * Math.Sqrt(fade));   // left is the real part, right the imaginary one
            sum += wet[i].Real * wet[i].Real + wet[i].Imaginary * wet[i].Imaginary;
            peak = Math.Max(peak, Math.Max(Math.Abs(wet[i].Real), Math.Abs(wet[i].Imaginary)));
        }
        double gain = Math.Min(0.10 / Math.Sqrt(sum / 2 / length), 0.89 / peak) * 32767;     // all three equally loud
        var sound = new short[2 * length];
        for (int i = 0; i < length; i++)
        {
            sound[2 * i] = (short)Math.Round(wet[i].Real * gain);
            sound[2 * i + 1] = (short)Math.Round(wet[i].Imaginary * gain);
        }
        return sound;
    }

    /// One tooth of the comb: a tone with a few overtones that die away much sooner, and a tiny click from the pin
    static float[] Tooth(int key, Random rnd)
    {
        double f = 440 * Math.Pow(2, (key - 69) / 12.0), ring = 2.9 * Math.Pow(2, -(key - 60) / 21.0);   // high notes are shorter
        int n = (int)(Rate * Math.Min(ring * 1.9, 5)), click = Rate * 12 / 1000, rise = Rate / 400, fall = Rate * 8 / 100;
        var y = new float[n];
        foreach (var (ratio, loud, life) in new[] { (1, 1, 1), (1.0009, 0.35, 0.9), (2, 0.16, 0.45), (3.01, 0.13, 0.24), (6.27, 0.11, 0.075) })
        {
            if (f * ratio > 15000) continue;
            Complex z = Complex.FromPolarCoordinates(loud, rnd.NextDouble() * 0.3);
            Complex turn = Complex.FromPolarCoordinates(Math.Exp(-6.9 / (ring * life * 1.6 * Rate)), 2 * Math.PI * f * ratio / Rate);
            for (int i = 0; i < n; i++) { y[i] += (float)z.Imaginary; z *= turn; }
        }
        double noise = 0;
        for (int i = 0; i < click; i++)
        {
            noise += (rnd.NextDouble() * 2 - 1 - noise) * 0.25;
            y[i] += (float)(0.04 * noise * Math.Exp(-i / (Rate * 0.0022)));
        }
        for (int i = 0; i < rise; i++) y[i] *= 0.5f - 0.5f * MathF.Cos(MathF.PI * i / rise);
        for (int i = 0; i < fall; i++) y[n - 1 - i] *= (float)i / fall;
        return y;
    }

    /// The echo of a small room, different for the left ear (real part) and the right ear (imaginary part)
    static Complex[] Room(float[] dry, Random rnd)
    {
        const int Size = 1 << 18, Echo = Rate * 17 / 10, Step = Size - Echo - 4096;
        var echo = new Complex[Size];
        double Noise() => rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble() - 2;
        double left = 0, right = 0;
        for (int i = Rate * 11 / 1000; i < Echo; i++)
        {
            double fade = Math.Exp(-6.9 / 1.5 * i / Rate);
            echo[i] = new Complex(Noise() * fade, Noise() * fade);
            left += echo[i].Real * echo[i].Real;
            right += echo[i].Imaginary * echo[i].Imaginary;
        }
        for (int i = 0; i < Echo; i++) echo[i] = new Complex(echo[i].Real / Math.Sqrt(left), echo[i].Imaginary / Math.Sqrt(right));
        Fourier(echo, false);
        for (int i = 0; i < Size; i++)                                                      // walls swallow the highs, and the lows would only boom
        {
            double f = Math.Min(i, Size - i) * (double)Rate / Size, high = f / 3200, low = f / 250;
            echo[i] *= low / Math.Sqrt(1 + low * low) / Math.Sqrt(1 + high * high * high * high) / Size;
        }
        var wet = new Complex[dry.Length];
        var part = new Complex[Size];
        for (int at = 0; at < dry.Length; at += Step)
        {
            Array.Clear(part);
            for (int i = 0; i < Step && at + i < dry.Length; i++) part[i] = dry[at + i];
            Fourier(part, false);
            for (int i = 0; i < Size; i++) part[i] *= echo[i];
            Fourier(part, true);
            for (int i = 0; i < Size && at + i < dry.Length; i++) wet[at + i] += part[i];
        }
        return wet;
    }

    /// Fast Fourier transform, in place; the length is a power of two
    static void Fourier(Complex[] a, bool back)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        var turns = new Complex[n / 2];
        for (int i = 0; i < n / 2; i++) turns[i] = Complex.FromPolarCoordinates(1, (back ? 2 : -2) * Math.PI * i / n);
        for (int half = 1; half < n; half <<= 1)
            for (int i = 0, step = n / (2 * half); i < n; i += 2 * half)
                for (int k = 0; k < half; k++)
                {
                    Complex u = a[i + k], v = a[i + k + half] * turns[k * step];
                    a[i + k] = u + v;
                    a[i + k + half] = u - v;
                }
    }
}

// MARK: - Playing it

/// The menu and the snow only say what they would like to hear; a thread of its own keeps the sound going,
/// so the music never waits for the picture or the other way round.
static unsafe class Music
{
    public const int Off = 0, InTurn = 1, Only = 2;     // Only + k: just song k, again and again
    static readonly float[] Levels = { 0.22f, 0.45f, 0.9f };
    const float PartyLevel = 1.35f;                     // a little louder at midnight
    const float FadeSec = 0.6f, GapSec = 1;             // when the music stops or changes, and between two songs
    const int Buffers = 4, Frames = MusicBox.Rate * 8 / 100;

    static volatile int choice, volume = 1;
    static volatile bool paused, midnight, quitting;
    static bool showing;
    static Thread player;
    static readonly AutoResetEvent wake = new(false);

    public static int Choice { get => choice; set { choice = Math.Clamp(value, Off, Only + Song.All.Length - 1); Wake(); } }
    public static int Volume { get => volume; set { volume = Math.Clamp(value, 0, Levels.Length - 1); Wake(); } }

    static void Wake()
    {
        if (player == null && choice != Off) (player = new Thread(Play) { IsBackground = true, Name = "Music" }).Start();
        wake.Set();
    }

    /// Called every frame: the music stops with the snow, and midnight has a song of its own
    public static void Follow(bool snowPaused, SnowWorld w)
    {
        if (paused != snowPaused) { paused = snowPaused; Wake(); }
        bool now = !snowPaused && w.ShowOn && w.ShowTime >= 0;
        if (now && !showing && choice != Off) midnight = true;
        showing = now;
    }

    /// Fades out quickly, so quitting doesn't end in a crackle
    public static void Quit()
    {
        quitting = true;
        wake.Set();
        player?.Join(800);
    }

    // Everything below belongs to the player's thread

    static short[][] songs;                             // null while the music is off
    static int current = -1, next, asked;
    static bool change, party, nextParty;               // on its way to another song; this one / the next one is for midnight
    static int at;                                      // position in the song, in frames; past its end: the gap
    static float level;

    static void Play()
    {
        try
        {
            IntPtr device = IntPtr.Zero;
            var head = (WAVEHDR*)NativeMemory.AllocZeroed((nuint)(Buffers * sizeof(WAVEHDR)));
            var data = (short*)NativeMemory.Alloc(Buffers * Frames * 4);
            int turn = 0;
            long lastMove = 0;
            while (true)
            {
                bool wanted = choice != Off && !paused && !quitting;
                if (device == IntPtr.Zero)
                {
                    if (quitting) return;
                    if (choice == Off) { songs = null; current = -1; level = 0; party = change = midnight = false; }
                    if (!wanted) { wake.WaitOne(); continue; }
                    var format = new WAVEFORMATEX { Tag = 1, Channels = 2, Rate = MusicBox.Rate, BytesPerSec = MusicBox.Rate * 4, Align = 4, Bits = 16 };
                    if (waveOutOpen(out device, WAVE_MAPPER, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
                    {
                        device = IntPtr.Zero;           // no loudspeaker right now: look again in a while
                        wake.WaitOne(3000);
                        continue;
                    }
                    for (int b = 0; b < Buffers; b++)
                    {
                        head[b] = new WAVEHDR { Data = (IntPtr)(data + b * Frames * 2), Length = Frames * 4 };
                        waveOutPrepareHeader(device, &head[b], (uint)sizeof(WAVEHDR));
                    }
                    turn = 0;
                    lastMove = Environment.TickCount64;
                }

                bool broken = false;
                while (!broken && (Volatile.Read(ref head[turn].Flags) & WHDR_INQUEUE) == 0 && (wanted || level > 0))
                {
                    Mix((short*)head[turn].Data);
                    broken = waveOutWrite(device, &head[turn], (uint)sizeof(WAVEHDR)) != 0;
                    turn = (turn + 1) % Buffers;
                    lastMove = Environment.TickCount64;
                }
                bool queued = false;
                for (int b = 0; b < Buffers; b++) queued |= (Volatile.Read(ref head[b].Flags) & WHDR_INQUEUE) != 0;
                // Headphones pulled out, computer slept, …: the sound stands still, so start over with whatever there is now
                broken |= queued && Environment.TickCount64 - lastMove > 2000;
                // Nothing to play: let go of the loudspeaker. (An open one would also keep the computer from going to sleep.)
                if (broken || !queued && !wanted && level == 0)
                {
                    waveOutReset(device);
                    for (int b = 0; b < Buffers; b++) waveOutUnprepareHeader(device, &head[b], (uint)sizeof(WAVEHDR));
                    waveOutClose(device);
                    device = IntPtr.Zero;
                    if (broken) wake.WaitOne(500);
                    continue;
                }
                wake.WaitOne(25);
            }
        }
        catch (Exception) { /* snow without music is better than no snow */ }
    }

    /// Fill one buffer with the next 80 ms
    static void Mix(short* to)
    {
        int want = choice;
        if (current < 0 && want != Off) { asked = want; Begin(want >= Only ? want - Only : 0, false); }
        if (midnight) { midnight = false; change = true; next = Song.Wish; nextParty = true; asked = want; }
        else if (want != asked && want != Off)
        {
            asked = want;
            change = want >= Only && want - Only != current;
            if (change) { next = want - Only; nextParty = false; }
        }

        bool hush = want == Off || paused || quitting;
        float full = Levels[volume], step = full / ((quitting ? 0.15f : FadeSec) * MusicBox.Rate);
        for (int i = 0; i < Frames; i++, to += 2)
        {
            if (change && level == 0 && !hush) { change = false; Begin(next, nextParty); }
            var song = songs == null || current < 0 ? null : Volatile.Read(ref songs[current]);
            float goal = hush || change ? 0 : full * (party ? PartyLevel : 1);
            if (song == null) { to[0] = to[1] = 0; level = 0; continue; }                   // still being worked out
            if (at == 0 && goal > 0) level = goal;                                          // songs start by themselves, no need to fade in
            else level = level < goal ? Math.Min(goal, level + step) : Math.Max(goal, level - step);
            if (level == 0) { to[0] = to[1] = 0; continue; }                                // stopped: stay where we are
            if (2 * at < song.Length)
            {
                to[0] = (short)(song[2 * at] * level);
                to[1] = (short)(song[2 * at + 1] * level);
            }
            else to[0] = to[1] = 0;
            if (++at >= song.Length / 2 + GapSec * MusicBox.Rate)
                Begin(want >= Only ? want - Only : (current + 1) % Song.All.Length, false);
        }
    }

    static void Begin(int song, bool forMidnight)
    {
        current = song;
        party = forMidnight;
        at = 0;
        level = 0;
        if (songs != null) return;
        // Work them all out in the background, this one first
        var mine = songs = new short[Song.All.Length][];
        new Thread(() =>
        {
            for (int i = 0; i < mine.Length && songs == mine; i++)
            {
                int k = (song + i) % mine.Length;
                Volatile.Write(ref mine[k], MusicBox.Perform(Song.All[k]));
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Music box" }.Start();
    }

    const uint WAVE_MAPPER = 0xFFFFFFFF, WHDR_INQUEUE = 0x10;
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WAVEFORMATEX { public ushort Tag, Channels; public uint Rate, BytesPerSec; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct WAVEHDR { public IntPtr Data; public uint Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }
    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr device, uint id, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr device, WAVEHDR* head, uint size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr device, WAVEHDR* head, uint size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr device, WAVEHDR* head, uint size);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr device);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr device);
}
