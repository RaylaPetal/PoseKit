using System;
using System.Numerics;

namespace PoseKit.Body.Reactions;

/// <summary>How an expression style paces its two poses (S&amp;G's FaceBeat).</summary>
public enum FaceBeat
{
    Smile,
    Laugh,
    Surprise,
    Slow,
    Flutter,
}

/// <summary>What a face's motion goes by this frame, besides its own clocks.</summary>
public struct FaceNow
{
    /// Strokes a minute of a hand on them, how far gone the face shows (0.15 calm to 1), the voice's own energy.
    public float StrokeRate, ArousalShown, VoiceEnergy;
    /// The body's wave right now (0..1), while it comes as the one taking it.
    public float ReceiverWave;
    public bool Giver, TongueWanted;
    /// The style worn, if any: its beat, whether its eyes are rolled, whether its tongue is its own capture.
    public bool Styled, Rolled, CapturedTongue, Blinks;
    public FaceBeat? Beat;
}

/// <summary>
/// One face's motion through a DPS, on several time scales at once: the jaw follows the voice syllable by syllable, the
/// lids and brows take each impact and each wave of a climax, the eyes glance aside, lift and come back on a slow cycle
/// that speeds up with how much is going on, the tongue trails the jaw. Pure: fed impacts, clocks and the playing moan's
/// samples, it gives 0..1 values that <see cref="Faces"/> blends poses by.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): FaceDynamics.cs, every constant kept.
/// Its idle faces and hand signs aren't ported.</remarks>
public sealed class FaceMotion
{
    /// The clocks of S&amp;G's climax, as <see cref="Climax.ClimaxMath"/> and <see cref="Climax.Cum"/> have them.
    public const double ReceiverBuild = 0.9, ReceiverPeak = 4.2, ClimaxLength = 4.2;
    public static readonly double[] ClimaxPulses = [0.3, 1.0, 1.68, 2.32, 2.95, 3.55];
    public static readonly float[] ClimaxPulseStrength = [1f, 0.85f, 0.62f, 0.42f, 0.28f, 0.16f];

    /// The moan playing from this face: its samples (shared, read only) at <see cref="SampleRate"/>, and when it began.
    public float[]? Clip;
    public double VoiceStart;
    public int SampleRate = 44100;

    public double ReceiverAt = -100, GiverAt = -100, BeatAt = -100, RestAt = -100, StrainAt = -100;
    public double LastImpact = -10;
    public float ImpactStrength = 1f, Kick;
    public float Voice, Pace, Tension, Wave, Rest, Jaw, Lids, Brow;
    public float GazeSide, GazeUp, LidLift, LipRound, TongueReach, TongueCurl, TongueSide;
    public float TongueMix, MouthClearance;
    private float tongueProgress;
    private float stroke, phase, tonguePhase, tongueLag;
    private bool started;
    private int pass;
    private float rate;
    private double lastHit = -100;

    /// One head-relative glance put on an eye, through its own rest axes so the two eyes stay parallel.
    public Quaternion TurnEye(Quaternion current, Quaternion rest, float amount)
    {
        var glance = Quaternion.CreateFromYawPitchRoll(GazeSide * amount, -GazeUp * amount, 0);
        return Quaternion.Normalize(current * Quaternion.Inverse(rest) * glance * rest);
    }

    public Quaternion TurnTongue(Quaternion current, float weight) =>
        Quaternion.Normalize(current * Quaternion.CreateFromYawPitchRoll(TongueSide * weight, 0, TongueCurl * weight));

    private static float Unit(float x) => Math.Clamp(x, 0f, 1f);

    private static float Ease(float x)
    {
        x = Unit(x);
        return x * x * (3 - 2 * x);
    }

    private static float Follow(float current, float target, float dt, float attack, float release) =>
        current + (target - current) * (1f - MathF.Exp(-dt / (target > current ? attack : release)));

    public void Impact(double now, float speed)
    {
        var gap = now - lastHit;
        // Same-frame contacts contribute the strongest hit, never an infinite cadence.
        if (gap > .055)
        {
            rate = Unit((float)((1.3 - gap) / 1.08));
            lastHit = now;
        }
        var force = .12f + .88f * MathF.Sqrt(Unit(speed / 3f));
        ImpactStrength = gap <= .055 ? MathF.Max(ImpactStrength, force) : force;
        LastImpact = now;
    }

    // A short RMS window follows individual syllables, including silence within a take. Strided to keep the work bounded
    // with several voices playing.
    private float VoiceLevel(double now)
    {
        if (Clip is not { Length: > 0 } samples) return 0;
        var time = now - VoiceStart;
        if (time < 0) return 0;
        if (time >= samples.Length / (double)SampleRate)
        {
            Clip = null;
            return 0;
        }
        var first = (int)(time * SampleRate);
        var end = Math.Min(samples.Length, first + SampleRate / 25);
        var sum = 0f;
        var n = 0;
        for (var i = first; i < end; i += 8)
        {
            sum += samples[i] * samples[i];
            n++;
        }
        if (n == 0 || !float.IsFinite(sum)) return 0;
        var rms = MathF.Max(0, MathF.Sqrt(sum / n) - .002f);
        return rms / (rms + .054f);
    }

    private static float Pulse(double t, float rise, float fall) =>
        t < 0 || t > 2 ? 0f : t < rise ? Ease((float)t / rise) : MathF.Exp(-(float)(t - rise) / fall);

    public void Advance(in FaceNow m, double now, float dt)
    {
        var since = now - LastImpact;
        stroke = Follow(stroke, Unit(m.StrokeRate / 240f), dt, .11f, .36f);
        Pace = Follow(Pace, MathF.Max(stroke, now - lastHit < .72 ? rate : 0f), dt, .18f, .52f);
        var force = ImpactStrength;
        var hit = Pulse(since, .135f - .085f * force, .29f - .14f * Pace) * force;
        Kick = Follow(Kick, hit, dt, .037f, .085f);

        var received = now - ReceiverAt;
        var given = now - GiverAt;
        var taking = received >= 0 && received < ReceiverBuild + ReceiverPeak;
        var giving = given >= 0 && given < ClimaxLength;
        var wave = taking ? m.ReceiverWave : 0f;
        if (giving)
            for (var i = 0; i < ClimaxPulses.Length; i++)
                wave = MathF.Max(wave, ClimaxPulseStrength[i] * Pulse(given - ClimaxPulses[i], .15f, .28f));
        // A sequence can signal the same beat as the body. Prefer the actual body timing.
        if (!taking && !giving && BeatAt > RestAt) wave = Pulse(now - BeatAt, .17f, .38f);
        Wave = Follow(Wave, wave, dt, .042f, .13f);
        var tight = MathF.Max(taking ? Ease((float)(received / ReceiverBuild)) : 0f, giving ? Ease((float)(given / .3)) : 0f);
        tight = MathF.Max(tight, .6f * Pulse(now - StrainAt, .2f, .5f));
        Tension = Follow(Tension, tight, dt, .12f, .5f);
        var restStart = Math.Max(RestAt, Math.Max(ReceiverAt + ReceiverBuild + ReceiverPeak, GiverAt + ClimaxLength));
        var restTime = (float)(now - restStart);
        Rest = restTime < 0 || BeatAt > restStart ? 0 : Ease(restTime / .5f) * (1 - Ease((restTime - 1) / 3));

        Voice = Follow(Voice, VoiceLevel(now), dt, .045f, .12f);
        var energy = .7f * Unit((m.ArousalShown - .15f) / .85f) + .3f * m.VoiceEnergy;
        var activity = (.22f + .78f * energy) * (1f - Rest * .65f);
        var pressure = Kick * (m.Giver ? .75f : 1f);
        // Focus, glance, lift, release. Time is integrated so a change of speed never jumps to a new pose.
        if (!started)
        {
            phase = (float)(now * .213 % 1);
            tonguePhase = phase * MathF.Tau;
            started = true;
        }
        var drive = Unit(.34f * energy + .46f * Pace + .18f * Voice + .4f * Tension + .21f * Wave);
        var tempo = m.Beat switch { FaceBeat.Slow => .78f, FaceBeat.Laugh => 1.18f, FaceBeat.Flutter => 1.08f, _ => 1f };
        phase += dt * (.15f + .31f * drive) * tempo * (1f - .42f * Rest);
        if (phase >= 1)
        {
            phase -= 1;
            pass = (pass + 1) % 4;
        }
        var side = (pass & 1) == 0 ? 1f : -1f;
        var glance = Ease((phase - .07f) / .04f) * (1 - Ease((phase - .22f) / .065f));
        var rise = Ease((phase - .29f) / .2f) * (1 - Ease((phase - .57f) / .24f));
        var returnLook = Ease((phase - .74f) / .055f) * (1 - Ease((phase - .85f) / .09f));
        var focus = 1 - .6f * Rest;
        var yaw = side * (glance * (pass < 2 ? .085f : .054f) - .042f * returnLook);
        var lift = (.046f + .095f * drive) * rise + .05f * pressure + .073f * Wave - .042f * returnLook;
        GazeSide = Follow(GazeSide, yaw * focus, dt, .045f, .055f);
        GazeUp = Follow(GazeUp, (m.Rolled ? .5f : 1f) * lift * focus - .043f * Rest, dt, .08f, .15f);
        LidLift = Follow(LidLift, (.26f * glance + .19f * returnLook) * (1 - Tension), dt, .06f, .14f);
        var breath = rise * (.7f + .3f * drive);
        LipRound = Follow(LipRound, Unit(.24f * rise + .3f * Voice + .16f * Wave), dt, .11f, .18f);
        Jaw = Follow(Jaw, Unit(.78f * Voice + .28f * pressure + .13f * Tension + .5f * Wave +
            activity * (.25f * breath + .1f * Pace) + .1f * stroke), dt, .055f, .16f);
        Lids = Follow(Lids, Unit(.24f * Voice + .35f * pressure + .26f * Tension + .55f * Wave + .26f * Rest +
            (.16f + .25f * drive) * rise + .12f * returnLook), dt, .045f, .21f);
        Brow = Follow(Brow, Unit(.5f * pressure + .3f * Voice + .31f * Tension + .4f * Wave + .1f * Pace), dt, .032f, .19f);
        AdvanceTongue(m, dt, drive, rise, pressure);
    }

    private void AdvanceTongue(in FaceNow m, float dt, float drive, float rise, float pressure)
    {
        // The tip trails the jaw. It stays inside a closed mouth, and a tongue held out reaches further and draws back
        // visibly between phrases.
        tonguePhase = (tonguePhase + dt * (1.7f + 3.6f * drive)) % MathF.Tau;
        tongueLag = Follow(tongueLag, Unit(Jaw + .27f * rise + .24f * stroke), dt, .16f, .22f);
        // The lips open before it comes out; on the way back it clears them first.
        tongueProgress = Unit(tongueProgress + dt * (m.TongueWanted ? 3f : -4f));
        MouthClearance = Ease(tongueProgress / .6f);
        TongueMix = Ease((tongueProgress - .4f) / .6f);
        TongueReach = TongueMix * (m.CapturedTongue ? .56f + .44f * tongueLag : .84f + .16f * tongueLag);
        var flex = TongueMix * (.6f + .4f * tongueLag) * (m.CapturedTongue ? 1f : .65f);
        TongueCurl = flex * (.14f * MathF.Sin(tonguePhase - .6f) + .09f * Wave - .08f * pressure);
        TongueSide = flex * .094f * MathF.Sin(tonguePhase * 2);
    }

    /// How much of the open mouth, the shut lids and the brow's tension a face takes from its motion: an expression
    /// style keeps more of its own.
    public (float Jaw, float Lids, float Brow) Response(in FaceNow m)
    {
        var mouth = m.Beat switch
        {
            FaceBeat.Laugh => .78f,
            FaceBeat.Slow => .58f,
            FaceBeat.Surprise => .86f,
            _ => m.Styled ? .69f : .91f,
        };
        // Enough of a deliberately open mouth is kept to hold the tongue.
        if (m.TongueWanted) mouth *= .55f;
        var lids = m.Beat switch
        {
            FaceBeat.Surprise => .3f,
            FaceBeat.Slow => .75f,
            _ => m.Styled && !m.Blinks ? .38f : .62f,
        };
        return (mouth * Jaw, lids * Lids, (m.Styled ? .53f : .76f) * Brow);
    }
}
