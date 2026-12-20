using System;
using System.Globalization;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// <summary>How one player comes (S&amp;G's CumStyle, its ranges and defaults): how thick, how much, how far each throb goes
/// (somewhere between the two), how thick each rope (between the two), droplets with the ropes or ropes only, how
/// scattered, the colour, and its shape: splats (gobs with fingers, thrown-off droplets, uneven ropes) or smooth. Each
/// player's own, sent to the partner as profile key <c>cs</c>.</summary>
public sealed record CumStyle(float Thickness, float Amount, float DistanceMin, float DistanceMax, float RopeMin, float RopeMax, bool Droplets, float Spread, Vector3 Colour,
    bool Splats = true)
{
    public static readonly CumStyle Defaults = new(1f, 2f, 0.30f, 1.0f, 0.8f, 1.0f, true, 0.75f, new Vector3(0xD1 / 255f), true);

    /// A little glow of its own and a little see-through: the same for everyone, not a setting. S&amp;G's CumSolid is 0.60;
    /// PoseKit's own look is less see-through, since at 0.60 pale cum on pale skin couldn't be made out.
    public const float Solid = 0.35f;

    /// Pee (PoseKit's own): thin, smooth, light yellow; the same for everyone.
    public static readonly CumStyle Pee = new(0.7f, 1f, 0.5f, 1f, 0.8f, 1f, true, 0.2f, new Vector3(0.98f, 0.92f, 0.52f), false);

    public CumStyle Clamped()
    {
        static float In(float v, float lo, float hi, float otherwise) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : otherwise;
        var d0 = In(DistanceMin, 0.1f, 1.5f, 0.30f);
        var d1 = In(DistanceMax, 0.1f, 1.5f, 1.0f);
        var r0 = In(RopeMin, 0.3f, 1f, 0.8f);
        var r1 = In(RopeMax, 0.3f, 1f, 1.0f);
        return new CumStyle(In(Thickness, 0.4f, 2f, 1f), In(Amount, 0.25f, 3f, 2f), MathF.Min(d0, d1), MathF.Max(d0, d1), MathF.Min(r0, r1), MathF.Max(r0, r1),
            Droplets, In(Spread, 0f, 1f, 0.75f), new Vector3(In(Colour.X, 0f, 1f, 0.82f), In(Colour.Y, 0f, 1f, 0.82f), In(Colour.Z, 0f, 1f, 0.82f)), Splats);
    }

    /// The look it's drawn with, shape and colour: stand-ins of one look share a model and a material.
    public string Look => string.Create(CultureInfo.InvariantCulture, $"{(Splats ? "splat," : "")}{Colour.X:0.00},{Colour.Y:0.00},{Colour.Z:0.00}");

    /// The profile's value; null when nothing differs from the defaults (then it isn't sent).
    public string? Write()
    {
        var s = Clamped();
        if (s == Defaults) return null;
        static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        return $"{N(s.Thickness)},{N(s.Amount)},{N(s.DistanceMin)},{N(s.DistanceMax)},{N(s.RopeMin)},{N(s.RopeMax)},{(s.Droplets ? 1 : 0)},{N(s.Spread)}," +
               $"{s.Colour.X.ToString("0.###", CultureInfo.InvariantCulture)},{s.Colour.Y.ToString("0.###", CultureInfo.InvariantCulture)},{s.Colour.Z.ToString("0.###", CultureInfo.InvariantCulture)}" +
               (s.Splats ? "" : ",0");
    }

    /// A received value; missing or not eleven numbers (a twelfth, 0, says smooth): the defaults.
    public static CumStyle Parse(string? value)
    {
        var parts = value?.Split(',');
        if (parts?.Length is not (11 or 12)) return Defaults;
        var n = new float[parts.Length];
        for (var i = 0; i < n.Length; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || !float.IsFinite(n[i])) return Defaults;
        return new CumStyle(n[0], n[1], n[2], n[3], n[4], n[5], n[6] != 0, n[7], new Vector3(n[8], n[9], n[10]), n.Length < 12 || n[11] != 0).Clamped();
    }
}

/// <summary>Where a shaft's shots come out and which way (S&amp;G's TipSettings, the shots' part): moved from the shaft's
/// end along it, up and to the side (cm), the way turned (degrees), for the erect shaft and the flaccid one. Profile key
/// <c>ct</c>.</summary>
public sealed record TipSet(float Along, float Up, float Side, float Pitch, float Yaw, float AlongF, float UpF, float SideF, float PitchF, float YawF)
{
    public static readonly TipSet Defaults = new(0f, 0.5f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f);

    /// As far as S&amp;G keeps what it's sent to (cm, degrees).
    public const float OffsetMost = 30f, TurnMost = 180f;

    public TipSet Clamped()
    {
        static float O(float v) => float.IsFinite(v) ? Math.Clamp(v, -OffsetMost, OffsetMost) : 0f;
        static float A(float v) => float.IsFinite(v) ? Math.Clamp(v, -TurnMost, TurnMost) : 0f;
        return new TipSet(O(Along), O(Up), O(Side), A(Pitch), A(Yaw), O(AlongF), O(UpF), O(SideF), A(PitchF), A(YawF));
    }

    public string? Write()
    {
        var t = Clamped();
        if (t == Defaults) return null;
        static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        return $"{N(t.Along)},{N(t.Up)},{N(t.Side)},{N(t.Pitch)},{N(t.Yaw)},{N(t.AlongF)},{N(t.UpF)},{N(t.SideF)},{N(t.PitchF)},{N(t.YawF)}";
    }

    public static TipSet Parse(string? value)
    {
        var parts = value?.Split(',');
        if (parts?.Length != 10) return Defaults;
        var n = new float[10];
        for (var i = 0; i < 10; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i])) return Defaults;
        return new TipSet(n[0], n[1], n[2], n[3], n[4], n[5], n[6], n[7], n[8], n[9]).Clamped();
    }
}
