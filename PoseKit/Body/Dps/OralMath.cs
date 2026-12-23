using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>A mouth's own settings for a DPS into it (S&amp;G's OralSet): how its head bobs on a shaft and how it licks.
/// The default value (everything off) is what a partner who sent no profile gets.</summary>
public readonly record struct OralSet(bool Bob, float BobSpeed, float BobFrom, float BobTo, bool Lick, float LickSpeed, float LickLength, bool Tongue, float LickVolume)
{
    /// S&amp;G's defaults.
    public static readonly OralSet Defaults = new(true, 40f, 0.15f, 0.6f, true, 50f, 0.04f, true, 1f);

    /// The mouth this much further off the skin at most, either way (cm).
    public const float GapMost = 20f;

    /// Each in range (S&amp;G's OralClamped): the depths from 2% to 95% of the shaft, the deepest at least 2% past the other.
    public OralSet Clamped()
    {
        static float In(float v, float low, float high, float otherwise) => float.IsFinite(v) ? Math.Clamp(v, low, high) : otherwise;
        var from = In(BobFrom, 0.02f, 0.93f, 0.15f);
        return new OralSet(Bob, In(BobSpeed, 10f, 120f, 40f), from, MathF.Max(In(BobTo, 0.02f, 0.95f, 0.6f), from + 0.02f),
            Lick, In(LickSpeed, 10f, 150f, 50f), In(LickLength, 0.01f, 0.1f, 0.04f), Tongue, In(LickVolume, 0f, 2f, 1f));
    }

    public static float ClampGap(float gap) => float.IsFinite(gap) ? Math.Clamp(gap, -GapMost, GapMost) : 0f;
}

/// <summary>The pure arithmetic of Slappy &amp; Grabby's bob and lick (Oral.cs, and the nod's solve from Kiss.cs).</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md), constants unchanged.</remarks>
public static class OralMath
{
    private const float Deg = MathF.PI / 180f;

    /// The skin over the pussy faces the front, tipped this far down the legs (degrees).
    public const float LickTilt = 24.8f;

    /// The lips off the skin (cm): with the tongue out, close enough that its tip touches; without it, all but on it.
    public const float LickNear = 1f, LickNearBare = 0.4f;

    /// The middle fingertip of S&amp;G's clit rub in the hips' frame (HandDps.cs's FingerRubbing.Tip, cm: x down the legs,
    /// -y the front, z the left), and the size of the body it was posed on (FingerShapeUnit).
    public static readonly Vector3 RubTip = new(19.08f, -2.42f, 0.46f);
    public const float RubUnit = 1.0514f;

    /// A lick's clit: drawn this much per metre of lick, at most so far, this far behind the lips (radians), pressed in so far.
    public const float ClitDragPerMetre = 0.075f, ClitDragMost = 0.005f, ClitLag = 0.5f, ClitPress = 0.0015f;

    /// The body rocks this many degrees per metre of lick, at most so many.
    public const float SwayPerMetre = 37.5f, SwayMost = 2f;

    /// The neck's and the head's turn for a lick at most (degrees, each).
    public const float NodMost = 15f;

    /// The shaft's owner coming in the mouth: the bob down to its deepest in this long (s), back up to bobbing in this long
    /// after; and how much of the climax sequence's speeding up a bob takes (half: up to about 1.4 times as fast).
    public const float ComeDown = 0.4f, ComeUp = 0.8f, SeqShare = 0.5f, PaceEase = 0.3f;

    public static float SmoothStep(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3f - 2f * x);
    }

    /// How far a bob has gone down to hold (0..1), a frame on: toward 1 while the shaft comes in it, back after.
    public static float Come(float come, bool coming, float dt) => Math.Clamp(come + (coming ? dt / ComeDown : -dt / ComeUp), 0f, 1f);

    /// A bob's pace, a frame on: eased toward half of the sequence's speeding up.
    public static float Pace(float pace, float sequenceSpeed, float dt)
    {
        var wanted = 1f + (sequenceSpeed - 1f) * SeqShare;
        pace += (wanted - pace) * MathF.Min(1f, dt / PaceEase);
        return float.IsFinite(pace) ? pace : 1f;
    }

    /// The phase (radians) moved on by <paramref name="perMinute"/>; <paramref name="topped"/>: the top of a lick passed.
    /// <paramref name="held"/> (0..1): the bob stopped that much, held deep.
    public static float Advance(float phase, float perMinute, float dt, out bool topped, float held = 0f)
    {
        var before = phase / (2f * MathF.PI);
        var after = before + dt * Math.Clamp(perMinute, 1f, 200f) / 60f * (1f - Math.Clamp(held, 0f, 1f));
        topped = MathF.Floor(after - 0.5f) > MathF.Floor(before - 0.5f);
        after -= MathF.Floor(after);
        return float.IsFinite(after) ? after * 2f * MathF.PI : 0f;
    }

    /// Where a lick is: the lips' slide along <paramref name="along"/> (a quarter of the lick's length end to end) and how
    /// far the body rocks with it (degrees, back at the top).
    public static (Vector3 Nod, float Sway) Lick(float phase, float length, Vector3 along)
    {
        var s = 0.5f - 0.5f * MathF.Cos(phase);
        return (along * ((s - 0.5f) * 0.25f * length), (2f * s - 1f) * MathF.Min(SwayPerMetre * length, SwayMost));
    }

    /// How a lick draws the clit (world): up and down a beat behind the lips, pressed in as the tongue goes over it.
    public static Vector3 ClitDrag(float phase, float length, Vector3 along, Vector3 outward)
    {
        var lagged = phase - ClitLag;
        var drag = -MathF.Cos(lagged) * MathF.Min(ClitDragPerMetre * length, ClitDragMost);
        var press = MathF.Sin(lagged);
        return along * drag - outward * (press * press * ClitPress * along.Length());
    }

    /// Where the lips go on a pussy, in the hips' (j_kosi) frame: the spot (cm, on the body the rub was posed on), the
    /// skin's way out and up the body along it.
    public static (Vector3 AtCm, Vector3 Outward, Vector3 Up) LickSpot(bool tongue, float gapCm)
    {
        var outward = new Vector3(MathF.Sin(LickTilt * Deg), -MathF.Cos(LickTilt * Deg), 0f);
        var up = new Vector3(outward.Y, -outward.X, 0f);
        if (up.X > 0f) up = -up;
        return (new Vector3(RubTip.X, RubTip.Y, 0f) + outward * ((tongue ? LickNear : LickNearBare) + gapCm), outward, up);
    }

    /// A bob on the line from the shaft's base out along <paramref name="along"/>: how far the mouth has to move to be in
    /// the middle of it (<paramref name="entry"/>: where the shaft goes in now), how far off that the stroke has it at this
    /// moment, and where it's meant to be.
    public static (Vector3 ToMiddle, Vector3 Stroke, Vector3 Wanted) Bob(Vector3 baseAt, Vector3 entry, Vector3 along, float length, float from, float to, float phase, float come = 0f)
    {
        var middle = length * 0.5f * (from + to);
        var down = 0.5f - 0.5f * MathF.Cos(phase);
        // The shaft's owner coming: all the way down the bob, held.
        down += (1f - down) * SmoothStep(come);
        var depth = length * (from + (to - from) * down);
        return (baseAt + along * (length - middle) - entry, -along * (depth - middle), baseAt + along * (length - depth));
    }

    /// One pass of a lick's nod: the turns of the neck and the head about one axis that slide the lips by
    /// <paramref name="toGo"/> as near as two turns can (least squares, a hair of ridge so it's never singular), both cut
    /// down together to stay within what each may in all (<paramref name="neckDone"/>, <paramref name="headDone"/>).
    public static bool NodTurns(Vector3 byNeck, Vector3 byHead, Vector3 toGo, ref float neckDone, ref float headDone, out float neck, out float head)
    {
        const float most = NodMost * Deg;
        float n11 = Vector3.Dot(byNeck, byNeck), n12 = Vector3.Dot(byNeck, byHead), n22 = Vector3.Dot(byHead, byHead);
        var ridge = 1e-4f * (n11 + n22) + 1e-12f;
        n11 += ridge;
        n22 += ridge;
        float g1 = Vector3.Dot(byNeck, toGo), g2 = Vector3.Dot(byHead, toGo);
        var det = n11 * n22 - n12 * n12;
        neck = (g1 * n22 - n12 * g2) / det;
        head = (n11 * g2 - n12 * g1) / det;
        if (!float.IsFinite(neck) || !float.IsFinite(head)) return false;
        var fits = 1f;
        if (MathF.Abs(neck) > 1e-7f) fits = MathF.Min(fits, ((neck > 0f ? most : -most) - neckDone) / neck);
        if (MathF.Abs(head) > 1e-7f) fits = MathF.Min(fits, ((head > 0f ? most : -most) - headDone) / head);
        fits = Math.Clamp(fits, 0f, 1f);
        neck = Math.Clamp(neckDone + neck * fits, -most, most) - neckDone;
        head = Math.Clamp(headDone + head * fits, -most, most) - headDone;
        neckDone += neck;
        headDone += head;
        return true;
    }
}
