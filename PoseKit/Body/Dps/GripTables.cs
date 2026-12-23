using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// Holding something round by its size: a bar (a toy's shaft) or a cup (a toy's base, from its flat end). Its width
/// (diameter / hand length, 2.11 times wrist to middle knuckle) looks up the hand's shape: every finger and thumb bone's
/// way and its pad's facing in the hand's frame, mixed between the two nearest rows by log(width), and where the thing
/// sits in that hand. Pure; the hand side is in <c>DpsHands.Toy.cs</c>.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby's GripTables.cs (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static partial class GripTables
{
    public static readonly string[] Bones3 = ["j_hito_a", "j_hito_b", "iv_hito_c", "j_naka_a", "j_naka_b", "iv_naka_c", "j_kusu_a", "j_kusu_b", "iv_kusu_c",
        "j_ko_a", "j_ko_b", "iv_ko_c", "j_oya_a", "j_oya_b"];
    public static readonly string[] Bones2 = ["j_hito_a", "j_hito_b", "j_naka_a", "j_naka_b", "j_kusu_a", "j_kusu_b", "j_ko_a", "j_ko_b", "j_oya_a", "j_oya_b"];

    /// A hand's length for the tables against its palm (wrist to middle knuckle).
    public const float HandPerPalm = 2.11f;

    public static float Width(float diameter, float palm) => Math.Clamp(diameter / (HandPerPalm * palm), 0.02f, 6f);

    /// A row's numbers mixed between the two nearest rows (by log width).
    public static void Mix(GripRow[] rows, float logWidth, out GripRow a, out GripRow b, out float t)
    {
        var w = MathF.Exp(logWidth);
        if (w <= rows[0].Size)
        {
            a = b = rows[0];
            t = 0;
            return;
        }
        if (w >= rows[^1].Size)
        {
            a = b = rows[^1];
            t = 0;
            return;
        }
        var i = 0;
        while (i < rows.Length - 2 && rows[i + 1].Size < w) i++;
        a = rows[i];
        b = rows[i + 1];
        t = Math.Clamp((logWidth - MathF.Log(a.Size)) / (MathF.Log(b.Size) - MathF.Log(a.Size)), 0f, 1f);
    }

    /// The bone's way and pad (hand frame) at a width, limited to one side of a jump.
    public static (Vector3 Dir, Vector3 Pad) BoneAt(GripRow[] rows, float logWidth, int k, bool along, float lo = 0f, float hi = float.PositiveInfinity)
    {
        var lw = Math.Clamp(logWidth, lo > 0 ? MathF.Log(lo) : float.NegativeInfinity, float.IsPositiveInfinity(hi) ? float.PositiveInfinity : MathF.Log(hi));
        Mix(rows, lw, out var a, out var b, out var t);
        float[] rowA = along ? a.ThumbAlong : a.Bones, rowB = along ? b.ThumbAlong : b.Bones;
        var o = k * 6;
        if (o + 5 >= rowA.Length || o + 5 >= rowB.Length) return (Vector3.UnitX, Vector3.UnitY);
        var dir = Vector3.Lerp(new Vector3(rowA[o], rowA[o + 1], rowA[o + 2]), new Vector3(rowB[o], rowB[o + 1], rowB[o + 2]), t);
        var pad = Vector3.Lerp(new Vector3(rowA[o + 3], rowA[o + 4], rowA[o + 5]), new Vector3(rowB[o + 3], rowB[o + 4], rowB[o + 5]), t);
        dir = Bones.SafeNormal(dir, Vector3.UnitX);
        pad = Bones.SafeNormal(pad - dir * Vector3.Dot(pad, dir), Vector3.UnitY);
        return (dir, pad);
    }

    /// Where the thing sits in the hand, mixed (palm lengths, degrees).
    public static float[] PlaceAt(bool cup, float width)
    {
        Mix(cup ? CupRows3 : BarRows3, MathF.Log(MathF.Max(width, 1e-3f)), out var a, out var b, out var t);
        var place = new float[5];
        for (var i = 0; i < 5; i++) place[i] = a.Place[i] + (b.Place[i] - a.Place[i]) * t;
        return place;
    }
}
