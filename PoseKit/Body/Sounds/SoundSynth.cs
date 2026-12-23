using System;

namespace PoseKit.Body.Sounds;

/// <summary>What a body sound is. A later stage adds its own here, a recipe in <see cref="SoundSynth.Make"/> and its count of
/// styles in <see cref="SoundSynth.Styles"/>, and plays it with <see cref="BodySounds.Play"/>.</summary>
public enum BodySound
{
    /// Skin on skin, style: which set (<see cref="SoundSynth.ImpactNames"/>).
    Impact,
    /// A shaft pulling back in a wet hole.
    Squelch,
    /// Style: 0 a long pull, 1 wet, 2 plain; + <see cref="SoundSynth.MaleFrom"/> for a man's mouth.
    Suck,
    /// Style: 0 quick gulps, 1 fast, 2 medium, 3 small, 4 slow; + <see cref="SoundSynth.MaleFrom"/> for a man's throat.
    Gag,
    Lick,
    /// A hand on a shaft, or a shaft between breasts; way 1 down to the base, 2 up.
    Stroke,
    Finger,
    /// Style: which voice (<see cref="SoundSynth.VoiceNames"/>).
    Moan,
    /// A shaft throbbing as it comes.
    Throb,
    /// Lips on lips: a soft, wet smack.
    Kiss,
    /// An open hand on skin.
    Slap,
    /// A toy's motor, a second of it; pieces follow one another while it runs.
    Vibe,
}

/// <summary>
/// The body's sounds, made from nothing, each built the way the real one comes about: a slap is a broadband crack, the
/// skin's smack and the flesh's dull thud, each dying at its own pace; wet is many tiny cavities snapping shut (short
/// ringing clicks, the odd bigger gulp), not tones; friction sticks and slips; a voice is a throat's pulses with breath in
/// them through five moving formants, never quite steady. Pure, and the same for the same take number, so it can be
/// checked away from the game.
/// </summary>
public static class SoundSynth
{
    public const int Rate = 44100;

    /// From this style on, a suck or gag is a man's (S&amp;G's male sets).
    public const int MaleFrom = 8;

    public static readonly string[] ImpactNames = ["Sticky", "Thick", "Hard", "Sloppy", "Silky"];

    /// The women's voices first: a voice sent to the partner is its place in the whole list, as in S&amp;G.
    public static readonly string[] VoiceNames =
        ["Soft", "Breathy", "Deep", "Closed mouth", "Male, medium", "Male, deep", "Male, breathy", "Male, closed mouth"];
    public const int FemaleVoices = 4;

    /// How many takes of each there are, so a repeat doesn't sound mechanical.
    public static int Takes(BodySound kind) => kind switch { BodySound.Impact or BodySound.Moan => 10, _ => 8 };

    public static int Styles(BodySound kind) => kind switch
    {
        BodySound.Impact => ImpactNames.Length,
        BodySound.Suck => MaleFrom + 3,
        BodySound.Gag => MaleFrom + 5,
        BodySound.Moan => VoiceNames.Length,
        _ => 1,
    };

    /// Which way a take goes: 1 in or down, 2 out or up, 0 either.
    public static int WayOf(BodySound kind, int take) => kind == BodySound.Stroke ? 1 + take % 2 : 0;

    /// One take, mono at <see cref="Rate"/>: no louder than its kind's peak, starting and ending in silence.
    public static float[] Make(BodySound kind, int style, int take)
    {
        var random = new Random(unchecked(((int)kind + 1) * 7919 + style * 104729 + take * 1299709));
        style = Math.Clamp(style, 0, Styles(kind) - 1);
        var samples = kind switch
        {
            BodySound.Impact => Impact(style, random),
            BodySound.Squelch => Squelch(random),
            BodySound.Suck => Suck(style % MaleFrom, style >= MaleFrom, random),
            BodySound.Gag => Gag(style % MaleFrom, style >= MaleFrom, random),
            BodySound.Lick => Lick(random),
            BodySound.Stroke => Stroke(WayOf(kind, take), random),
            BodySound.Finger => Finger(random),
            BodySound.Throb => Throb(random),
            BodySound.Kiss => Suck(2, false, random),
            // The driest of the claps: a hand, not hips.
            BodySound.Slap => Impact(2, random),
            BodySound.Vibe => Vibe(random),
            _ => Moan(style, random),
        };
        return Finish(samples, Peak(kind));
    }

    /// How loud a kind's takes are at their loudest, made or recorded.
    public static float Peak(BodySound kind) => kind switch
    {
        BodySound.Squelch or BodySound.Throb => 0.7f,
        BodySound.Gag => 0.6f,
        BodySound.Lick => 0.4f,
        BodySound.Vibe => 0.3f,
        BodySound.Stroke => 0.8f,
        BodySound.Finger => 0.85f,
        _ => 0.5f,
    };

    // ---------------------------------------------------------------- the sounds

    /// A slap of flesh: one clean clap, bright as the skin meets and darkening at once as it dies, over the dull thud of
    /// the flesh under it. No notes in it anywhere; the wetter sets add a little stickiness after.
    private static float[] Impact(int style, Random r)
    {
        // Where the clap starts and where it ends up, how long it lasts and how loud, the thud's top, weight and
        // length, how wet.
        var (bright, dark, snap, clap, low, thump, give, wet) = style switch
        {
            1 => (3200f, 420f, 0.030f, 0.7f, 150f, 1.2f, 0.075f, 0.1f),
            2 => (9000f, 900f, 0.018f, 1.0f, 220f, 0.5f, 0.040f, 0f),
            3 => (5200f, 600f, 0.028f, 0.8f, 180f, 0.7f, 0.055f, 1f),
            4 => (2600f, 500f, 0.022f, 0.55f, 170f, 0.7f, 0.050f, 0f),
            _ => (6000f, 700f, 0.024f, 0.9f, 190f, 0.8f, 0.055f, 0.4f),
        };
        var tune = Range(r, 0.9f, 1.12f);
        var s = Buffer(style == 3 ? 0.3f : 0.22f);
        Clap(s, 0f, r, bright * tune, dark * tune, snap, clap);
        // Palm, then the rest: a much quieter second touch a hundredth of a second on.
        Clap(s, Range(r, 0.008f, 0.014f), r, bright * 0.55f * tune, dark * tune, snap * 0.8f, clap * Range(r, 0.1f, 0.22f));
        // The thud: flesh has no note, so low noise only.
        Hiss(s, 0f, give * 5f, r, 40f, low * tune, thump * 0.3f, t => Strike(t, 0.003f, give));
        if (wet > 0f)
        {
            // Wet skin: a little stickiness at the contact, and for the sloppy set the skin peeling apart after.
            Wet(s, 0.003f, 0.025f, (int)(3 + 5 * wet), r, 1300f, 4500f, 0.07f * wet + 0.02f, 0f);
            if (style == 3) Wet(s, 0.035f, 0.2f, 14, r, 900f, 3800f, 0.07f, 0.1f);
        }
        return s;
    }

    /// Something pulled back through wet: suction sticking and slipping, cavities opening and snapping shut in it.
    private static float[] Squelch(Random r)
    {
        var length = Range(r, 0.2f, 0.36f);
        var s = Buffer(length + 0.05f);
        var from = Range(r, 380f, 560f);
        var up = r.Next(3) > 0;
        var grip = Slip(r, length, Range(r, 45f, 75f), 0.12f, t => Swell(t / length, 0.35f));
        Noise(s, 0f, length, r, up ? from : from * 2.2f, up ? from * 2.4f : from, 1.5f, 0.5f, grip);
        Noise(s, 0f, length, r, up ? from * 2.6f : from * 4.4f, up ? from * 4.2f : from * 2.4f, 1.2f, 0.3f, grip);
        Hiss(s, 0f, length, r, 1800f, 6500f, 0.2f, grip);
        Wet(s, 0.005f, length * 0.95f, r.Next(26, 44), r, 500f, 3200f, 0.3f, 0.2f);
        // The seal breaking near the end: one fuller gulp.
        Gulp(s, length * Range(r, 0.6f, 0.8f), r, Range(r, 280f, 420f), 0.5f);
        return s;
    }

    /// A thick, wet pulse: a soft swelling thud and the wetness pushed along with it.
    private static float[] Throb(Random r)
    {
        var length = Range(r, 0.22f, 0.32f);
        var s = Buffer(length + 0.06f);
        var low = Range(r, 70f, 92f);
        Hiss(s, 0f, length, r, 30f, low * 2.4f, 0.9f, t => Swell(t / length, 0.22f));
        Ping(s, 0.01f, r, low, 0.05f, 0.25f, -0.3f);
        Noise(s, 0f, length, r, 260f, Range(r, 480f, 600f), 1.3f, 0.3f, Slip(r, length, 40f, 0.3f, t => Swell(t / length, 0.25f)));
        Wet(s, 0.02f, length * 0.8f, r.Next(10, 18), r, 350f, 1800f, 0.22f, 0.25f);
        return s;
    }

    /// A small motor through flesh: its turn's own low tone and the overtones, each weaker, never quite steady; faded in
    /// and out so one piece runs into the next. (S&amp;G plays recorded pieces of 1.06 s; these are made.)
    private static float[] Vibe(Random r)
    {
        const float length = 1.06f;
        var s = Buffer(length);
        var hum = Range(r, 138f, 162f);
        var wobble = Range(r, 4f, 7f);
        var phase = 0.0;
        for (var i = 0; i < s.Length; i++)
        {
            var t = i / (float)Rate;
            phase += hum * (1f + 0.012f * MathF.Sin(2 * MathF.PI * wobble * t)) / Rate;
            var p = (float)(phase % 1.0 * 2 * Math.PI);
            var v = MathF.Sin(p) + 0.55f * MathF.Sin(2 * p + 0.4f) + 0.32f * MathF.Sin(3 * p + 1.1f) + 0.18f * MathF.Sin(5 * p) + 0.1f * MathF.Sin(8 * p + 0.7f);
            s[i] = v * 0.4f * Math.Clamp(MathF.Min(t / 0.06f, (length - t) / 0.06f), 0f, 1f);
        }
        return s;
    }

    /// Fingers working in wet: quick, small, close cavities, more click than rush.
    private static float[] Finger(Random r)
    {
        var length = Range(r, 0.13f, 0.21f);
        var s = Buffer(length + 0.05f);
        var grip = Slip(r, length, Range(r, 60f, 95f), 0.1f, t => Swell(t / length, 0.3f));
        Noise(s, 0f, length, r, 800f, Range(r, 1400f, 2000f), 1.4f, 0.35f, grip);
        Hiss(s, 0f, length, r, 2200f, 7000f, 0.18f, grip);
        Wet(s, 0f, length, r.Next(22, 36), r, 800f, 4200f, 0.34f, 0.12f);
        if (r.Next(2) == 0) Gulp(s, length * Range(r, 0.3f, 0.7f), r, Range(r, 420f, 620f), 0.35f);
        return s;
    }

    /// Air and spit drawn in past the lips, fluttering, and the lips letting go.
    private static float[] Suck(int style, bool male, Random r)
    {
        var size = male ? 0.8f : 1f;
        var length = style == 0 ? Range(r, 0.32f, 0.46f) : Range(r, 0.18f, 0.28f);
        var s = Buffer(length + 0.09f);
        var top = (style == 1 ? 2000f : 2600f) * size * Range(r, 0.88f, 1.12f);
        // The mouth as a small cavity whose note climbs as it closes on what's in it; spit flutters in the air drawn past.
        var flutter = Slip(r, length, style == 1 ? Range(r, 38f, 55f) : Range(r, 22f, 34f), style == 1 ? 0.15f : 0.4f, t => Swell(t / length, 0.65f));
        Noise(s, 0f, length, r, 800f * size, top, 2.2f, 0.5f, flutter);
        Noise(s, 0f, length, r, 380f * size, 640f * size, 2f, 0.25f, t => Swell(t / length, 0.5f));
        Hiss(s, 0f, length, r, 2800f * size, 8000f, style == 2 ? 0.16f : 0.1f, flutter);
        Wet(s, 0.02f, length, style == 1 ? r.Next(30, 46) : r.Next(8, 16), r, 600f * size, 3400f * size, style == 1 ? 0.3f : 0.18f, style == 1 ? 0.15f : 0.05f);
        // The lips' pop: the cavity let go.
        if (style != 1 || r.Next(2) == 0)
        {
            var at = length * 0.95f;
            Gulp(s, at, r, Range(r, 480f, 640f) * size, 0.8f);
            Hiss(s, at, 0.03f, r, 1200f * size, 6000f, 0.3f, t => Strike(t, 0.0005f, 0.005f));
        }
        return s;
    }

    /// A throat closing on something: short voiced gulps choked off wet, quick ones in a row or one long.
    private static float[] Gag(int style, bool male, Random r)
    {
        var size = male ? 0.82f : 1f;
        var (gulps, each, gap) = style switch
        {
            0 => (r.Next(2, 4), 0.085f, 0.05f),
            1 => (2, 0.11f, 0.05f),
            2 => (1, 0.24f, 0f),
            3 => (1, 0.14f, 0f),
            _ => (1, 0.42f, 0f),
        };
        each *= Range(r, 0.88f, 1.15f);
        var s = Buffer(gulps * (each + gap) + 0.13f);
        var pitch = (male ? 95f : 165f) * Range(r, 0.9f, 1.12f);
        for (var g = 0; g < gulps; g++)
        {
            var at = g * (each + gap);
            var loud = g == 0 ? 1f : Range(r, 0.7f, 0.95f);
            Voice(s, at, each, r, t => pitch * (1.15f - 0.4f * t), 0.05f, 0.35f, loud, t => Swell(t, 0.25f),
                // The tongue's root pushed back: the second formant falls to the first as it closes.
                t => (480f * size - 130f * t, 1250f * size - 500f * t, 2500f * size), 0.5f);
            // Choked off: the throat shutting, wet.
            Hiss(s, at + each * 0.78f, 0.05f, r, 500f * size, 2600f * size, 0.35f * loud, t => Strike(t, 0.001f, 0.01f));
            Gulp(s, at + each * 0.84f, r, Range(r, 230f, 300f) * size, 0.55f * loud);
        }
        var whole = s.Length / (float)Rate - 0.13f;
        Wet(s, 0.02f, whole, style == 4 ? 26 : 13, r, 450f * size, 2400f * size, 0.2f, 0.2f);
        return s;
    }

    /// A tongue drawn over wet skin: a soft wet rasp, and the tip coming off.
    private static float[] Lick(Random r)
    {
        var length = Range(r, 0.16f, 0.28f);
        var s = Buffer(length + 0.05f);
        var drag = Slip(r, length, Range(r, 50f, 80f), 0.35f, t => Swell(t / length, 0.45f));
        Noise(s, 0f, length, r, Range(r, 1300f, 1700f), Range(r, 2300f, 3000f), 1.1f, 0.3f, drag);
        Hiss(s, 0f, length, r, 2500f, 9000f, 0.14f, drag);
        Wet(s, 0.01f, length, r.Next(16, 28), r, 1100f, 4800f, 0.3f, 0.04f);
        Gulp(s, length * 0.96f, r, Range(r, 900f, 1300f), 0.4f);
        return s;
    }

    /// A slick palm along a shaft: skin sticking and slipping in wet, brighter on the way up, a soft bump at the base.
    private static float[] Stroke(int way, Random r)
    {
        var length = Range(r, 0.17f, 0.26f);
        var s = Buffer(length + 0.04f);
        var (low, high) = (Range(r, 750f, 950f), Range(r, 1500f, 2000f));
        var drag = Slip(r, length, Range(r, 40f, 65f), 0.25f, t => Swell(t / length, way == 1 ? 0.35f : 0.55f));
        Noise(s, 0f, length, r, way == 1 ? high : low, way == 1 ? low : high, 1f, 0.45f, drag);
        Hiss(s, 0f, length, r, 1600f, 7500f, 0.16f, drag);
        Wet(s, 0.01f, length * 0.9f, r.Next(14, 24), r, 700f, 3400f, 0.24f, 0.08f);
        if (way == 1)
        {
            // The hand meeting the body at the base.
            Hiss(s, length * 0.8f, 0.09f, r, 40f, 260f, 0.5f, t => Strike(t, 0.004f, 0.022f));
            Hiss(s, length * 0.8f, 0.03f, r, 400f, 2200f, 0.2f, t => Strike(t, 0.001f, 0.008f));
        }
        return s;
    }

    /// A high, light, breathy voice (the women's as an anime girl's, the men's the same shapes lower), each take its own:
    /// an "ah" that turns up at the end, an "ahn" closing through the nose, a short yelp, a sigh falling away on its
    /// breath, a hum that opens. The pitch is always going somewhere and the breath is always in it.
    private static float[] Moan(int voice, Random r)
    {
        var (pitch, size, breath, closed) = voice switch
        {
            0 => (345f, 1.14f, 0.4f, false),
            1 => (330f, 1.14f, 0.8f, false),
            2 => (270f, 1.06f, 0.35f, false),
            3 => (330f, 1.12f, 0.2f, true),
            4 => (135f, 0.86f, 0.3f, false),
            5 => (104f, 0.8f, 0.25f, false),
            6 => (128f, 0.86f, 0.75f, false),
            _ => (128f, 0.86f, 0.15f, true),
        };
        // 0 "ah" turning up, 1 "ahn", 2 a yelp, 3 a sigh, 4 a hum that opens.
        var shape = r.Next(5);
        var length = shape switch { 2 => Range(r, 0.22f, 0.36f), 3 => Range(r, 0.7f, 1.05f), _ => Range(r, 0.45f, 0.85f) };
        var lead = shape == 3 ? 0.1f : 0.05f;
        var s = Buffer(length + 0.18f);
        pitch *= Range(r, 0.93f, 1.1f);
        // Vowels as three formants (a woman's; the size makes them a girl's or a man's): a bright ah, eh, uh, and the
        // nose with the mouth shut (n, m).
        (float, float, float) ah = (880f, 1380f, 2950f), eh = (640f, 2050f, 2950f), uh = (660f, 1250f, 2800f);
        (float, float, float) nn = (290f, 1550f, 2600f), mm = (280f, 1020f, 2400f);
        var open = r.Next(3) == 0 ? eh : ah;
        Func<float, float> tone;
        (float, float, float) first, last;
        float from, to, top, quiet = 0f;
        switch (shape)
        {
            case 0:
                // Level, a small dip, then up and away.
                tone = Curve((0f, 1f), (0.2f, Range(r, 0.95f, 0.99f)), (Range(r, 0.5f, 0.65f), 1f), (1f, Range(r, 1.2f, 1.4f)));
                (first, last, from, to, top) = (open, open, 0f, 1f, 0.4f);
                break;
            case 1:
                tone = Curve((0f, 1f), (0.25f, Range(r, 1.08f, 1.16f)), (1f, Range(r, 0.82f, 0.9f)));
                (first, last, from, to, top, quiet) = (open, nn, Range(r, 0.5f, 0.6f), Range(r, 0.75f, 0.85f), 0.3f, 0.5f);
                break;
            case 2:
                var jump = Range(r, 1.35f, 1.55f);
                tone = Curve((0f, 1f), (0.3f, jump), (1f, 1f + (jump - 1f) * Range(r, 0.5f, 0.8f)));
                (first, last, from, to, top) = (open, open, 0f, 1f, 0.15f);
                break;
            case 3:
                tone = Curve((0f, Range(r, 1.05f, 1.12f)), (1f, Range(r, 0.72f, 0.8f)));
                (first, last, from, to, top) = (ah, uh, 0.35f, 0.9f, 0.2f);
                break;
            default:
                tone = Curve((0f, 1f), (0.6f, Range(r, 1.14f, 1.24f)), (1f, Range(r, 1.02f, 1.1f)));
                (first, last, from, to, top) = (mm, open, Range(r, 0.35f, 0.5f), Range(r, 0.6f, 0.75f), 0.6f);
                break;
        }
        if (closed) (first, last, quiet) = (mm, mm, 0f);
        var breathy = Math.Clamp(breath + (shape == 3 ? 0.2f : 0f), 0f, 0.95f);
        var effort = (closed ? 0.25f : 0.55f) + (shape == 2 ? 0.25f : 0f) - 0.15f * breathy;
        float Along(float t) => Ease(Math.Clamp((t - from) / MathF.Max(to - from, 0.01f), 0f, 1f));
        Voice(s, lead, length, r, t => pitch * tone(t), 0.01f, breathy, 1f, t => Swell(t, top) * (1f - quiet * Along(t)),
            t =>
            {
                var k = Along(t);
                return ((first.Item1 + (last.Item1 - first.Item1) * k) * size, (first.Item2 + (last.Item2 - first.Item2) * k) * size,
                    (first.Item3 + (last.Item3 - first.Item3) * k) * size);
            }, effort);
        // The breath it starts on (the "h") and goes out on, shaped by the same mouth so it's one sound.
        var air = 0.06f * breathy + 0.02f;
        var whole = length + 0.14f;
        var mouth = closed ? mm : open;
        Noise(s, 0f, whole, r, mouth.Item1 * size, mouth.Item1 * size * 0.95f, 1.4f, air, t => Swell(t / whole, shape == 3 ? 0.12f : 0.75f));
        Noise(s, 0f, whole, r, mouth.Item2 * size, mouth.Item2 * size * 0.97f, 1.8f, air * 0.8f, t => Swell(t / whole, shape == 3 ? 0.12f : 0.8f));
        Hiss(s, 0f, whole, r, 2500f, 8000f, air * 0.3f, t => Swell(t / whole, shape == 3 ? 0.15f : 0.8f));
        return s;
    }

    // ---------------------------------------------------------------- what they're made of

    private static float[] Buffer(float seconds) => new float[(int)(seconds * Rate)];
    private static float Range(Random r, float from, float to) => from + (to - from) * r.NextSingle();
    private static float White(Random r) => r.NextSingle() * 2f - 1f;
    private static float Ease(float t) => t <= 0f ? 0f : t >= 1f ? 1f : t * t * (3f - 2f * t);

    /// Up in <paramref name="attack"/> s, then dying down.
    private static float Strike(float t, float attack, float decay) => t < attack ? t / attack : MathF.Exp(-(t - attack) / decay);

    /// Up to full at <paramref name="top"/> (share of the whole) and down to nothing at the end.
    private static float Swell(float t, float top) => t <= 0f || t >= 1f ? 0f : t < top ? Ease(t / top) : Ease((1f - t) / (1f - top));

    /// A line through the given points (share of the length, value), eased between them.
    private static Func<float, float> Curve(params (float At, float Value)[] points) => t =>
    {
        for (var i = 1; i < points.Length; i++)
            if (t < points[i].At)
                return points[i - 1].Value + (points[i].Value - points[i - 1].Value) * Ease((t - points[i - 1].At) / MathF.Max(points[i].At - points[i - 1].At, 1e-4f));
        return points[^1].Value;
    };

    /// A clap: noise that starts bright and darkens as it dies, the way skin on skin does.
    private static void Clap(float[] s, float at, Random r, float bright, float dark, float decay, float gain)
    {
        var cut = new Band();
        var start = Math.Max((int)(at * Rate), 0);
        var count = Math.Min((int)(decay * 7f * Rate), s.Length - start);
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)Rate;
            cut.Step(White(r), dark + (bright - dark) * MathF.Exp(-t / (decay * 0.6f)), 0.8f, out var low, out _);
            s[start + i] += low * gain * Strike(t, 0.0005f, decay);
        }
    }

    /// An envelope that sticks and slips, as wet friction does: little surges at uneven moments, about so many a second,
    /// each quick up and a few milliseconds dying, over a floor (share of full) that never quite lets go.
    private static Func<float, float> Slip(Random r, float length, float perSecond, float floor, Func<float, float> envelope)
    {
        const int perSample = 1000;
        var steps = new float[(int)(length * perSample) + 4];
        var at = 0f;
        while (at < length)
        {
            at += -MathF.Log(MathF.Max(r.NextSingle(), 1e-4f)) / perSecond;
            var height = Range(r, 0.35f, 1f);
            var decay = Range(r, 0.004f, 0.014f);
            for (var i = (int)(at * perSample); i < steps.Length; i++)
            {
                var t = i / (float)perSample - at;
                var v = height * (t < 0.0015f ? MathF.Max(t, 0f) / 0.0015f : MathF.Exp(-(t - 0.0015f) / decay));
                if (t > 0.0015f && v < 0.01f) break;
                steps[i] = MathF.Max(steps[i], v);
            }
        }
        return t =>
        {
            var p = MathF.Max(t, 0f) * perSample;
            var i = Math.Min((int)p, steps.Length - 2);
            var v = steps[i] + (steps[i + 1] - steps[i]) * (p - i);
            return envelope(t) * (floor + (1f - floor) * v);
        };
    }

    /// A two-pole filter with a steady peak (state-variable), safe to sweep: low, band and high out of one.
    private struct Band
    {
        private float low, band;

        public float Step(float x, float hz, float q) => Step(x, hz, q, out _, out _);

        /// The band-pass (peak 1); <paramref name="lowOut"/> and <paramref name="highOut"/> what's under and over it.
        public float Step(float x, float hz, float q, out float lowOut, out float highOut)
        {
            var g = MathF.Tan(MathF.PI * Math.Clamp(hz, 15f, Rate * 0.45f) / Rate);
            var k = 1f / q;
            var v1 = (band + g * (x - low)) / (1f + g * (g + k));
            var v2 = low + g * v1;
            band = 2f * v1 - band;
            low = 2f * v2 - low;
            lowOut = v2;
            highOut = x - k * v1 - v2;
            return v1 * k;
        }
    }

    /// Noise through a resonator sweeping from one pitch to another: a cavity's note.
    private static void Noise(float[] s, float at, float length, Random r, float from, float to, float q, float gain, Func<float, float> envelope)
    {
        var band = new Band();
        var start = Math.Max((int)(at * Rate), 0);
        var count = Math.Min((int)(length * Rate), s.Length - start);
        // Narrower is quieter: brought back up so a gain means the same at any width.
        var up = gain * MathF.Sqrt(q) * MathF.Sqrt(3000f / MathF.Max(from + to, 400f)) * 1.6f;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)Rate;
            var hz = from + (to - from) * (i / (float)count);
            s[start + i] += band.Step(White(r), hz, q) * up * envelope(t);
        }
    }

    /// Noise with everything under <paramref name="from"/> and over <paramref name="to"/> taken off: breath, a crack,
    /// a thud, with no note of its own.
    private static void Hiss(float[] s, float at, float length, Random r, float from, float to, float gain, Func<float, float> envelope)
    {
        Band under = new(), over = new();
        var start = Math.Max((int)(at * Rate), 0);
        var count = Math.Min((int)(length * Rate), s.Length - start);
        // A narrow slice of noise is quieter: brought back up so a gain means the same at any width.
        var up = gain * MathF.Sqrt(5000f / MathF.Max(to - from, 60f)) * 0.9f;
        for (var i = 0; i < count; i++)
        {
            under.Step(White(r), from, 0.7f, out _, out var high);
            over.Step(high, to, 0.7f, out var low, out _);
            s[start + i] += low * up * envelope(i / (float)Rate);
        }
    }

    /// Something small struck and ringing out: a note dying over <paramref name="decay"/> s, sliding by
    /// <paramref name="drift"/> of itself as it does, with the click of being struck.
    private static void Ping(float[] s, float at, Random r, float hz, float decay, float gain, float drift)
    {
        var start = Math.Max((int)(at * Rate), 0);
        var count = Math.Min((int)(decay * 7f * Rate), s.Length - start);
        var phase = r.NextSingle();
        var attack = MathF.Min(0.6f / hz, decay * 0.3f);
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)Rate;
            var now = hz * (1f + drift * (1f - MathF.Exp(-t / decay)));
            phase += now / Rate;
            phase -= MathF.Floor(phase);
            var ring = MathF.Sin(phase * MathF.Tau) * Strike(t, attack, decay);
            var click = t < 0.0012f ? White(r) * 0.35f * (1f - t / 0.0012f) : 0f;
            s[start + i] += (ring + click) * gain * Ease((count - i) / (0.002f * Rate));
        }
    }

    /// A cavity letting go: one fuller pop, its note jumping up as it opens (the gulp in a squelch, lips coming apart).
    private static void Gulp(float[] s, float at, Random r, float hz, float gain)
    {
        Ping(s, at, r, hz, Range(r, 0.009f, 0.016f), gain, Range(r, 0.5f, 1.1f));
        Ping(s, at + 0.001f, r, hz * Range(r, 2.1f, 2.7f), 0.005f, gain * 0.3f, 0.3f);
    }

    /// Wetness: a lot of tiny cavities snapping, each a click that rings for a few milliseconds at its own pitch, bunched
    /// unevenly; <paramref name="gulps"/> of them (share) are the bigger, lower kind.
    private static void Wet(float[] s, float at, float length, int count, Random r, float from, float to, float gain, float gulps)
    {
        // Bunched round a few moments, as they come in real wet, not spread evenly.
        var bunches = Math.Max(2, count / 6);
        var centres = new float[bunches];
        for (var b = 0; b < bunches; b++) centres[b] = r.NextSingle();
        for (var i = 0; i < count; i++)
        {
            var where = Math.Clamp(centres[r.Next(bunches)] + (r.NextSingle() - 0.5f) * 0.22f, 0f, 1f);
            var when = at + length * where;
            if (r.NextSingle() < gulps)
            {
                Gulp(s, when, r, from * Range(r, 0.45f, 0.9f), gain * Range(r, 0.7f, 1.3f));
                continue;
            }
            var hz = from * MathF.Pow(to / from, r.NextSingle());
            // A few periods and gone; the smaller the cavity the quicker.
            var decay = Range(r, 1.5f, 4.5f) / hz;
            Ping(s, when, r, hz, decay, gain * Range(r, 0.25f, 1f) * MathF.Sqrt(1500f / hz), Range(r, -0.08f, 0.35f));
        }
    }

    /// A throat: the cords' pulses at <paramref name="pitch"/> (by share of the length), each a little unlike the last,
    /// with breath let through them, shaped by five formants (the first three given, the upper two the same throat's);
    /// <paramref name="effort"/> (0..1) is how hard it's pushed: brighter and firmer. It ends on its breath.
    private static void Voice(float[] s, float at, float length, Random r, Func<float, float> pitch, float jitter, float breath, float gain,
        Func<float, float> envelope, Func<float, (float, float, float)> formants, float effort)
    {
        var start = Math.Max((int)(at * Rate), 0);
        var count = Math.Min((int)(length * Rate), s.Length - start);
        Band f1 = new(), f2 = new(), f3 = new(), f4 = new(), f5 = new(), air = new();
        float phase = r.NextSingle(), wander = 0f, aim = 0f, shake = r.NextSingle(), tilt = 0f;
        float cycle = 1f, shimmer = 1f;
        effort = Math.Clamp(effort, 0f, 1f);
        // How much of each cycle the cords are open: longer for a breathy voice, shorter pushed.
        var open = Math.Clamp(0.58f + 0.26f * breath - 0.12f * effort, 0.4f, 0.9f);
        var bright = 1f - MathF.Exp(-MathF.Tau * (700f + 4200f * effort * (1f - 0.5f * breath)) / Rate);
        // A breathy throat is a leakier one: its formants are wider. Left narrow, the breath through them whistles.
        var wide = 1f + 3f * breath;
        for (var i = 0; i < count; i++)
        {
            var t = i / (float)count;
            if (i % 180 == 0) aim = White(r);
            wander += (aim - wander) * 0.003f;
            shake += 5.2f / Rate;
            // The pitch drifts by itself, and wavers once the note is held.
            var waver = 0.012f * Ease((t - 0.35f) / 0.3f) * MathF.Sin(shake * MathF.Tau);
            var hz = pitch(t) * (1f + jitter * wander * 2f + waver) * cycle;
            phase += hz / Rate;
            if (phase >= 1f)
            {
                phase -= MathF.Floor(phase);
                // Each cycle a hair longer or shorter, louder or softer, than the last.
                cycle = 1f + 0.012f * White(r);
                shimmer = 1f + 0.06f * White(r);
            }
            // The air through the cords: rising as they part, cut off as they shut. What's heard is how fast it
            // changes, so the shutting is the loud part.
            float flow = 0f, change = 0f;
            if (phase < open)
            {
                var x = phase / open;
                flow = 6.75f * x * x * (1f - x);
                change = (2f * x - 3f * x * x) / open;
            }
            tilt += (change - tilt) * bright;
            // Ending: the cords let go and what's left is breath.
            var letGo = Ease((t - 0.8f) / 0.2f);
            air.Step(White(r), 2400f, 0.6f, out _, out var hiss);
            var source = tilt * shimmer * (1f - 0.5f * breath) * (1f - 0.75f * letGo)
                         + hiss * (0.05f + 0.55f * breath) * (0.25f + 0.75f * flow) * (1f + 1.5f * letGo) * 0.5f;
            var (a, b, c) = formants(t);
            // Each formant as wide as a real one (about 90, 110, 160, 220, 280 Hz), every other turned over so they
            // don't cancel between.
            var y = f1.Step(source, a, a / (90f * wide))
                    - 0.7f * f2.Step(source, b, b / (110f * wide))
                    + 0.32f * f3.Step(source, c, c / (160f * wide))
                    - 0.16f * f4.Step(source, c * 1.33f, c * 1.33f / (220f * wide))
                    + 0.09f * f5.Step(source, c * 1.7f, c * 1.7f / (280f * wide))
                    + 0.04f * source;
            s[start + i] += y * gain * envelope(t);
        }
    }

    /// No rumble or offset, a touch of the room so it isn't bone dry, silent at both ends, and its kind's loudness.
    private static float[] Finish(float[] s, float peak)
    {
        float was = 0f, low = 0f, most = 0f;
        var keep = MathF.Exp(-MathF.Tau * 45f / Rate);
        for (var i = 0; i < s.Length; i++)
        {
            var x = s[i];
            low = keep * (low + x - was);
            was = x;
            s[i] = low;
        }
        // A few close surfaces: each a quiet, duller copy a few milliseconds on.
        var dry = (float[])s.Clone();
        float dull = 0f;
        (float After, float Loud)[] walls = [(0.0071f, 0.11f), (0.0113f, -0.08f), (0.0173f, 0.06f), (0.0257f, -0.04f)];
        for (var i = 0; i < s.Length; i++)
        {
            dull += (dry[i] - dull) * 0.35f;
            dry[i] = dull;
        }
        foreach (var (after, loud) in walls)
        {
            var by = (int)(after * Rate);
            for (var i = by; i < s.Length; i++) s[i] += dry[i - by] * loud;
        }
        int into = (int)(0.0008f * Rate), outOf = (int)(0.015f * Rate);
        for (var i = 0; i < into && i < s.Length; i++) s[i] *= i / (float)into;
        for (var i = 0; i < outOf && i < s.Length; i++) s[^(i + 1)] *= Ease(i / (float)outOf);
        foreach (var x in s) most = MathF.Max(most, MathF.Abs(x));
        if (!(most > 1e-5f) || !float.IsFinite(most)) return new float[s.Length];
        for (var i = 0; i < s.Length; i++) s[i] *= peak / most;
        return s;
    }
}
