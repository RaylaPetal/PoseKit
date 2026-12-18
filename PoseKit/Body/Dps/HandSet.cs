using System;
using System.Globalization;

namespace PoseKit.Body.Dps;

/// <summary>
/// One hand's settings in a hand DPS, its owner's (S&amp;G's HandStroke, with its defaults and ranges): strokes a minute, how
/// much of the shaft they take (fingering: from rubbing to the fingers in), where the grip comes from (0 the side the arm
/// comes from, 1 the top, 2 underneath), the thumb's end (0 the tip, 1 the base), the hand moved off the shaft (m) and the
/// shaft taken as thicker (m, on its radius), and the fingering hand moved toward her left, up her and toward her front (m).
/// </summary>
public readonly record struct HandSet(float Speed, float Amount, int From, int Thumb, float Left, float Up, float Thick,
    float FingerLeft, float FingerHigh, float FingerForward)
{
    public static readonly HandSet Defaults = new(80f, 0.6f, 0, 0, 0f, 0f, 0f, 0f, 0f, 0f);

    /// Within S&amp;G's ranges (its sliders' and UpdateHandDps's clamps); a number that isn't one: the default.
    public HandSet Clamped()
    {
        static float In(float v, float lo, float hi, float otherwise) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : otherwise;
        return new HandSet(In(Speed, 10f, 240f, 80f), In(Amount, 0.1f, 1f, 0.6f), Math.Clamp(From, 0, 2), Math.Clamp(Thumb, 0, 1),
            In(Left, -0.1f, 0.1f, 0f), In(Up, -0.1f, 0.1f, 0f), In(Thick, -0.02f, 0.04f, 0f),
            In(FingerLeft, -0.05f, 0.05f, 0f), In(FingerHigh, -0.05f, 0.05f, 0f), In(FingerForward, -0.05f, 0.05f, 0f));
    }

    /// The profile's value for this hand; null when nothing differs from the defaults (then it isn't sent).
    public string? Write()
    {
        var s = Clamped();
        if (s == Defaults) return null;
        static string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        return $"{N(s.Speed)},{N(s.Amount)},{s.From},{s.Thumb},{N(s.Left)},{N(s.Up)},{N(s.Thick)},{N(s.FingerLeft)},{N(s.FingerHigh)},{N(s.FingerForward)}";
    }

    /// A received value; missing or not ten numbers: the defaults.
    public static HandSet Parse(string? value)
    {
        var parts = value?.Split(',');
        if (parts?.Length != 10) return Defaults;
        var n = new float[10];
        for (var i = 0; i < 10; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return Defaults;
        static int Whole(float v) => float.IsFinite(v) ? (int)MathF.Round(Math.Clamp(v, -10f, 10f)) : 0;
        return new HandSet(n[0], n[1], Whole(n[2]), Whole(n[3]), n[4], n[5], n[6], n[7], n[8], n[9]).Clamped();
    }
}

/// <summary>The arm's settings, each screen's own (S&amp;G's Tuning window, its defaults): the elbow's way for a grip (out to
/// the side, down, back, turned), how fast it eases, kept against the upper body, kept out of both torsos and how thick the
/// arm is taken for that, how much the collarbone helps, the grip's slant, the palm off the shaft (m), how snug the measured
/// shaft is taken, the fingers wrapped till they touch, and when the hand lets go for now.</summary>
public readonly record struct ArmSet(float ElbowOut, float ElbowDown, float ElbowBack, float ElbowTurn, float ElbowDrop, float ElbowEase,
    bool SteadyElbows, bool AvoidBody, float ArmClearance, float ShoulderHelp, float GripTilt, float HandDistance, float PenisFit,
    bool WrapFingers, float LetGoPast, float FaceAwayAngle)
{
    public static readonly ArmSet Defaults = new(1f, 0.5f, 0.35f, 0f, 0.3f, 6f, false, false, 1f, 0.12f, 15f, 0f, 1f, true, 50f, 100f);

    /// Within S&amp;G's sliders' ranges.
    public ArmSet Clamped()
    {
        static float In(float v, float lo, float hi, float otherwise) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : otherwise;
        return this with
        {
            ElbowOut = In(ElbowOut, -1f, 2f, 1f), ElbowDown = In(ElbowDown, -1f, 2f, 0.5f), ElbowBack = In(ElbowBack, -1f, 2f, 0.35f),
            ElbowTurn = In(ElbowTurn, -180f, 180f, 0f), ElbowDrop = In(ElbowDrop, -1f, 2f, 0.3f), ElbowEase = In(ElbowEase, 1f, 30f, 6f),
            ArmClearance = In(ArmClearance, 0.3f, 2.5f, 1f), ShoulderHelp = In(ShoulderHelp, 0f, 1f, 0.12f), GripTilt = In(GripTilt, 0f, 60f, 15f),
            HandDistance = In(HandDistance, -0.02f, 0.02f, 0f), PenisFit = In(PenisFit, 0.5f, 2f, 1f),
            LetGoPast = In(LetGoPast, 0f, 60f, 50f), FaceAwayAngle = In(FaceAwayAngle, 45f, 180f, 100f),
        };
    }
}
