using System;
using System.Globalization;

namespace PoseKit.Body.Dps;

/// <summary>The speed's rules, apart from the game: its range, how it travels, whose change holds. Pure.</summary>
public static class SpeedRules
{
    public const float Most = 4f;

    public static float Clamp(float speed) => float.IsFinite(speed) ? Math.Clamp(speed, 0f, Most) : 1f;

    /// Anything else than 100%.
    public static bool Changed(float speed) => MathF.Abs(speed - 1f) > 0.005f;

    public static string[] Write(float speed, int count) =>
        [Clamp(speed).ToString("0.##", CultureInfo.InvariantCulture), count.ToString(CultureInfo.InvariantCulture)];

    public static bool Read(string[] args, out float speed, out int count)
    {
        speed = 1f;
        count = 0;
        if (args.Length < 2 || !float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) || !float.IsFinite(s)
            || !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) return false;
        speed = Clamp(s);
        return true;
    }

    /// The newest change wins: a partner's count not seen before makes theirs this side's (true). The same count heard
    /// again changes nothing, so this side's own later change isn't undone by an echo.
    public static bool Take(int theirCount, ref int seen)
    {
        if (theirCount == seen) return false;
        seen = theirCount;
        return true;
    }
}
