using System;
using System.Globalization;
using System.Numerics;

namespace PoseKit.Body.Fluids;

/// <summary>One player's fluids (S&amp;G's settings, its names, ranges and defaults): squirt and milk on a climax, the
/// three drips, the belly filling, and how thick, how hard and which way squirt and milk come. Each player's own, sent to
/// the partner as profile key <c>fl</c>.</summary>
public sealed record FluidSet(bool SquirtOnClimax, bool LactateOnClimax, bool MilkDrips, bool MilkDripsDps, bool PussyDrips, bool BellyFills,
    float SquirtThickness, float MilkThickness, float SquirtAim, float SquirtAimSide, float MilkAim, float MilkAimSide, float SquirtPower, float MilkPower)
{
    public static readonly FluidSet Defaults = new(true, false, false, false, true, true, 1f, 1f, 0f, 0f, 0f, 0f, 1f, 1f);

    public const float ThickLeast = 0.3f, ThickMost = 6f, AimMost = 60f, PowerLeast = 0.3f, PowerMost = 2.5f;

    public FluidSet Clamped()
    {
        static float In(float v, float lo, float hi, float otherwise) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : otherwise;
        return this with
        {
            SquirtThickness = In(SquirtThickness, ThickLeast, ThickMost, 1f), MilkThickness = In(MilkThickness, ThickLeast, ThickMost, 1f),
            SquirtAim = In(SquirtAim, -AimMost, AimMost, 0f), SquirtAimSide = In(SquirtAimSide, -AimMost, AimMost, 0f),
            MilkAim = In(MilkAim, -AimMost, AimMost, 0f), MilkAimSide = In(MilkAimSide, -AimMost, AimMost, 0f),
            SquirtPower = In(SquirtPower, PowerLeast, PowerMost, 1f), MilkPower = In(MilkPower, PowerLeast, PowerMost, 1f),
        };
    }

    /// The profile's value; null when nothing differs from the defaults (then it isn't sent).
    public string? Write()
    {
        var s = Clamped();
        if (s == Defaults) return null;
        static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        var flags = (s.SquirtOnClimax ? 1 : 0) | (s.LactateOnClimax ? 2 : 0) | (s.MilkDrips ? 4 : 0) | (s.MilkDripsDps ? 8 : 0) | (s.PussyDrips ? 16 : 0) | (s.BellyFills ? 32 : 0);
        return $"{flags},{N(s.SquirtThickness)},{N(s.MilkThickness)},{N(s.SquirtAim)},{N(s.SquirtAimSide)},{N(s.MilkAim)},{N(s.MilkAimSide)},{N(s.SquirtPower)},{N(s.MilkPower)}";
    }

    /// A received value; missing or not nine numbers: the defaults.
    public static FluidSet Parse(string? value)
    {
        var parts = value?.Split(',');
        if (parts?.Length != 9 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags)) return Defaults;
        var n = new float[9];
        for (var i = 1; i < 9; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || !float.IsFinite(n[i])) return Defaults;
        return new FluidSet((flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, (flags & 32) != 0,
            n[1], n[2], n[3], n[4], n[5], n[6], n[7], n[8]).Clamped();
    }
}

/// <summary>Where squirt and milk come out when their owner clicked a spot on their own skin: the skin point's place in
/// the rest pose, so it stays on that bit of skin however the body moves (milk's is kept on the left breast, the right
/// one mirrors it). Null: the pussy's opening, the nipples. Profile key <c>fs</c>.</summary>
public sealed record FluidSpots(Vector3? Squirt, Vector3? Milk)
{
    public static readonly FluidSpots None = new(null, null);

    public string? Write()
    {
        if (Squirt == null && Milk == null) return null;
        static string V(Vector3? v) => v is { } p
            ? string.Create(CultureInfo.InvariantCulture, $"1,{p.X:0.###},{p.Y:0.###},{p.Z:0.###}")
            : "0,0,0,0";
        return $"{V(Squirt)},{V(Milk)}";
    }

    public static FluidSpots Parse(string? value)
    {
        var parts = value?.Split(',');
        if (parts?.Length != 8) return None;
        var n = new float[8];
        for (var i = 0; i < 8; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || !float.IsFinite(n[i])) return None;
        static Vector3 Spot(float[] n, int i) => new(Math.Clamp(n[i], -3f, 3f), Math.Clamp(n[i + 1], -3f, 3f), Math.Clamp(n[i + 2], -3f, 3f));
        return new FluidSpots(n[0] != 0 ? Spot(n, 1) : null, n[4] != 0 ? Spot(n, 5) : null);
    }

    /// A spot as the settings keep it ("x,y,z", empty: not set).
    public static Vector3? FromSaved(string? text)
    {
        var parts = text?.Split(',');
        if (parts?.Length != 3) return null;
        var n = new float[3];
        for (var i = 0; i < 3; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || !float.IsFinite(n[i])) return null;
        return new Vector3(n[0], n[1], n[2]);
    }

    public static string ToSaved(Vector3 p) => string.Create(CultureInfo.InvariantCulture, $"{p.X:0.####},{p.Y:0.####},{p.Z:0.####}");
}
