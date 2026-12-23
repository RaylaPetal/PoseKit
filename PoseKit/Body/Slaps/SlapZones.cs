using System;
using System.Numerics;

namespace PoseKit.Body.Slaps;

public enum SlapKind { Butt, Breasts, Belly, Thighs, Penis, Balls }

/// <summary>One part that can be slapped: its bone, its ring's size (m on a usual body), its spring (Hz, damping), how
/// far it may slide (m) and turn (degrees), a slap's push (m/s), spin (degrees) and dent, the bones that go along, whether
/// it only twists round itself (a thigh, the belly), and for the penis its chains, base to tip.</summary>
public sealed record SlapZone(string Name, SlapKind Kind, string Bone, float Radius, float Frequency, float Damping, float MaxPull, float MaxAngle,
    float SlapKick, float SlapSpin, float SlapBulge, string[] Carry, bool Twist = false, string[][]? Chains = null);

/// <summary>
/// The parts a slap lands on, with Slappy &amp; Grabby's own numbers, and the spring each jolts on. The numbers of the
/// zones are sent between the two players: only ever add at the end.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Physics.cs (ZoneDef, BoneSpring,
/// GrabRules.Slap and ClampBend), the slappable zones only.</remarks>
public static class SlapZones
{
    private static string[] ThighFlesh(string side) =>
    [
        $"iv_daitai_phys_{side}", $"nf_iv_daitai_phys_{side}", $"nf_pnty_nf_iv_daitai_phys_{side}", $"nf_pant_nf_iv_daitai_phys_{side}", $"ya_daitai_phys_{side}",
    ];

    public static readonly SlapZone[] All =
    [
        new("Left cheek", SlapKind.Butt, "iv_shiri_l", 0.10f, 2.4f, 0.22f, 0.10f, 14f, 1.5f, 10f, 0.07f, ["ya_shiri_phys_l"]),
        new("Right cheek", SlapKind.Butt, "iv_shiri_r", 0.10f, 2.4f, 0.22f, 0.10f, 14f, 1.5f, 10f, 0.07f, ["ya_shiri_phys_r"]),
        new("Left breast", SlapKind.Breasts, "j_mune_l", 0.085f, 1.9f, 0.2f, 0.07f, 30f, 1.1f, 8f, 0.05f, ["iv_c_mune_l", "iv_kyokin_phys_l"]),
        new("Right breast", SlapKind.Breasts, "j_mune_r", 0.085f, 1.9f, 0.2f, 0.07f, 30f, 1.1f, 8f, 0.05f, ["iv_c_mune_r", "iv_kyokin_phys_r"]),
        // The belly: a small twist round the spine, a touch of size, almost no sliding.
        new("Belly", SlapKind.Belly, "j_sebo_a", 0.12f, 2.6f, 0.3f, 0.006f, 5f, 0.1f, 3f, 0.025f, ["iv_fukubu_phys", "iv_fukubu_phys_l", "iv_fukubu_phys_r"], true),
        // Thighs: mostly a twist round the thigh itself.
        new("Left thigh", SlapKind.Thighs, "j_asi_a_l", 0.09f, 3.5f, 0.25f, 0.012f, 18f, 0.2f, 14f, 0.05f, ThighFlesh("l"), true),
        new("Right thigh", SlapKind.Thighs, "j_asi_a_r", 0.09f, 3.5f, 0.25f, 0.012f, 18f, 0.2f, 14f, 0.05f, ThighFlesh("r"), true),
        // The penis: the erect chain and the soft one bend together (one shows at a time); the tip follows the base.
        new("Penis", SlapKind.Penis, "iv_ochinko_a", 0.05f, 2.6f, 0.22f, 0f, 75f, 0f, 30f, 0f, [],
            Chains:
            [
                ["iv_ochinko_a", "iv_ochinko_b", "iv_ochinko_c", "iv_ochinko_d", "iv_ochinko_e", "iv_ochinko_f"],
                ["iv_funyachin_phy_a", "iv_funyachin_phy_b", "iv_funyachin_phy_c", "iv_funyachin_phy_d"],
            ]),
        new("Left ball", SlapKind.Balls, "iv_kintama_phys_l", 0.045f, 1.43f, 0.18f, 0.04f, 12f, 1.2f, 8f, 0.06f,
            ["iv_kougan_l", "nf_iv_kintama_phys_l", "nf_pnty_nf_iv_kintama_phys_l", "nf_pant_nf_iv_kintama_phys_l"]),
        new("Right ball", SlapKind.Balls, "iv_kintama_phys_r", 0.045f, 1.43f, 0.18f, 0.04f, 12f, 1.2f, 8f, 0.06f,
            ["iv_kougan_r", "nf_iv_kintama_phys_r", "nf_pnty_nf_iv_kintama_phys_r", "nf_pant_nf_iv_kintama_phys_r"]),
    ];

    /// The part beside it, which takes some of a slap too (-1: none).
    public static int Partner(int zone)
    {
        var def = All[zone];
        if (def.Kind is SlapKind.Belly or SlapKind.Penis) return -1;
        for (var i = 0; i < All.Length; i++)
            if (i != zone && All[i].Kind == def.Kind) return i;
        return -1;
    }

    /// 0 the left one, 1 the right, -1 neither.
    /// How a part takes a grab (S&amp;G's MoveShare, TiltShare, Squeeze and PullLimit, the same for both sides of a kind):
    /// how much of the pull slides it and tilts it, how far it's squashed while held, its share of the pull limit.
    public static (float Move, float Tilt, float Squeeze, float PullLimit) GrabOf(SlapKind kind) => kind switch
    {
        SlapKind.Butt => (1.0f, 0.55f, 0.04f, 1f),
        SlapKind.Breasts => (0.45f, 1.0f, 0.03f, 0.5f),
        SlapKind.Belly => (0.08f, 1.0f, 0.01f, 1f),
        SlapKind.Thighs => (0.12f, 1.0f, 0.02f, 0.3f),
        SlapKind.Penis => (0f, 0.8f, 0f, 1f),
        _ => (1.0f, 0.4f, 0.05f, 0.4f),
    };

    public static int SideOf(int zone) =>
        All[zone].Bone.EndsWith("_l", StringComparison.Ordinal) ? 0 : All[zone].Bone.EndsWith("_r", StringComparison.Ordinal) ? 1 : -1;
}

/// <summary>The spring on one part: a slide, a turn (axis times angle) and a swell, each pulled back to nothing and
/// slowed, so a slap wobbles and settles. In the character's model space.</summary>
public sealed class SlapSpring(SlapZone zone)
{
    public readonly SlapZone Zone = zone;
    public Vector3 Offset, Velocity, Turn, Spin;
    public float Bulge, BulgeSpeed;
    /// A chain: which way it points and the body's up, for its limits; a link's share of the whole bend.
    public Vector3 BendDir, BendUp, TurnTarget;
    /// Held by a grab: where it's dragged to and how far it's squashed; it stays there until let go.
    public Vector3 OffsetTarget;
    public float BulgeTarget;
    public bool Held;

    public bool Resting =>
        !Held && Offset.LengthSquared() < 1e-8f && Velocity.LengthSquared() < 1e-6f && (Turn - TurnTarget).LengthSquared() < 1e-7f && Turn.LengthSquared() < 1e-7f
        && Spin.LengthSquared() < 1e-5f && MathF.Abs(Bulge) < 1e-4f && MathF.Abs(BulgeSpeed) < 1e-3f;

    /// On by <paramref name="dt"/> seconds, in small steps so it's steady at low frame rates.
    public void Step(float dt, float softness)
    {
        var w = 2 * MathF.PI * Zone.Frequency * softness;
        var c = 2 * Zone.Damping * w;
        // The swell on its own quicker spring, near enough not bouncing.
        var bw = w * 2.5f;
        var bc = 2 * MathF.Max(Zone.Damping, 0.8f) * bw;
        var steps = Math.Clamp((int)MathF.Ceiling(dt / (1f / 240)), 1, 16);
        var h = dt / steps;
        var maxTurn = (Zone.Chains != null ? 179f / 1.6f : Zone.MaxAngle) * MathF.PI / 180;
        for (var i = 0; i < steps; i++)
        {
            Velocity += (-w * w * (Offset - OffsetTarget) - c * Velocity) * h;
            Offset += Velocity * h;
            Spin += (-w * w * (Turn - TurnTarget) - c * Spin) * h;
            Turn += Spin * h;
            BulgeSpeed += (-bw * bw * (Bulge - BulgeTarget) - bc * BulgeSpeed) * h;
            Bulge += BulgeSpeed * h;
        }
        // Hard stops well past the soft limit, so nothing can ever fly off.
        Offset = Limit(Offset, Zone.MaxPull * 1.6f);
        Turn = Limit(Turn, maxTurn * 1.6f);
        Bulge = Math.Clamp(Bulge, -0.25f, 0.35f);
        if (!float.IsFinite(Offset.LengthSquared() + Velocity.LengthSquared() + Turn.LengthSquared() + Spin.LengthSquared() + Bulge + BulgeSpeed))
        {
            Offset = Velocity = Turn = Spin = Vector3.Zero;
            Bulge = BulgeSpeed = 0;
        }
        if (!Held && TurnTarget == Vector3.Zero && Resting)
        {
            Offset = Velocity = Turn = Spin = Vector3.Zero;
            Bulge = BulgeSpeed = 0;
        }
    }

    /// Grows as asked at first, then eases off and never passes <paramref name="max"/>.
    public static Vector3 SoftLimit(Vector3 v, float max)
    {
        var length = v.Length();
        if (length < 1e-6f || max <= 0) return Vector3.Zero;
        return v * (max * MathF.Tanh(length / max) / length);
    }

    /// Where a grab dragged to (model space, from where it was taken) becomes the part's targets: a slide, soft-limited
    /// to the part's pull, and a tilt leaning its outside toward the pull; a thigh or the belly rolls round itself
    /// (S&amp;G's GrabRules.GrabTargets).
    public static (Vector3 Offset, Vector3 Turn) GrabTargets(SlapZone zone, Vector3 pull, Vector3 outward, Vector3 spinAxis, float size, float strength)
    {
        var (move, tiltShare, _, pullLimit) = SlapZones.GrabOf(zone.Kind);
        strength *= pullLimit;
        var offset = SoftLimit(pull * move, zone.MaxPull * size * strength);
        var lever = MathF.Max(0.05f, zone.Radius * size);
        if (zone.Twist && spinAxis.LengthSquared() > 1e-6f)
        {
            var axis = Vector3.Normalize(spinAxis);
            var across = Vector3.Cross(axis, outward);
            if (across.LengthSquared() < 1e-6f) return (offset, Vector3.Zero);
            var angle = Vector3.Dot(pull, Vector3.Normalize(across)) / lever * tiltShare;
            var limit = zone.MaxAngle * MathF.PI / 180 * strength;
            return (offset, axis * limit * MathF.Tanh(angle / MathF.Max(limit, 1e-4f)));
        }
        var tilt = Vector3.Cross(outward, pull) / lever * tiltShare;
        // A chain is limited by ClampBend.
        if (zone.Chains != null) return (offset, Limit(tilt, 179f * MathF.PI / 180));
        return (offset, SoftLimit(tilt, zone.MaxAngle * MathF.PI / 180 * strength));
    }

    /// The smallest world move that shifts a point on screen by <paramref name="screenMove"/>, given how the screen
    /// moves for a small step along each world axis: it lies flat to the camera (S&amp;G's ScreenToWorldMove).
    public static Vector3 ScreenToWorldMove(Vector2 perX, Vector2 perY, Vector2 perZ, Vector2 screenMove)
    {
        float a = perX.X * perX.X + perY.X * perY.X + perZ.X * perZ.X;
        float b = perX.X * perX.Y + perY.X * perY.Y + perZ.X * perZ.Y;
        float d = perX.Y * perX.Y + perY.Y * perY.Y + perZ.Y * perZ.Y;
        var det = a * d - b * b;
        if (MathF.Abs(det) < 1e-12f) return Vector3.Zero;
        var u = (d * screenMove.X - b * screenMove.Y) / det;
        var v = (-b * screenMove.X + a * screenMove.Y) / det;
        return new Vector3(perX.X * u + perX.Y * v, perY.X * u + perY.Y * v, perZ.X * u + perZ.Y * v);
    }

    public static Vector3 Limit(Vector3 v, float max)
    {
        var length = v.Length();
        return length > max && length > 0 ? v * (max / length) : v;
    }

    public Quaternion Rotation
    {
        get
        {
            var angle = Turn.Length();
            return angle < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Turn / angle, angle);
        }
    }

    /// A slap: a push into the body, a wobble round the bone and a dent that springs back out (GrabRules.Slap).
    public void Slap(Vector3 into, Vector3 outward, Vector3 spinAxis, float size, float strength, Random random)
    {
        if (into.LengthSquared() < 1e-8f) into = -outward;
        into = Vector3.Normalize(into);
        var kick = Zone.SlapKick * size * strength * (0.85f + 0.3f * random.NextSingle());
        Velocity += into * kick;
        var spin = Zone.SlapSpin * MathF.PI / 180 * strength * 2 * MathF.PI * Zone.Frequency * (0.8f + 0.4f * random.NextSingle());
        if (Zone.Twist && spinAxis.LengthSquared() > 1e-6f)
        {
            // A thigh or the belly only twists round itself, the way the slap pushes its surface.
            var axis = Vector3.Normalize(spinAxis);
            var across = Vector3.Cross(axis, outward);
            var way = across.LengthSquared() > 1e-6f ? MathF.Sign(Vector3.Dot(into, across)) : 0;
            if (way == 0) way = random.Next(2) == 0 ? 1 : -1;
            Spin += axis * spin * way;
            BulgeSpeed -= Zone.SlapBulge * strength * 2 * MathF.PI * Zone.Frequency;
            return;
        }
        var lean = Vector3.Cross(outward, into);
        if (Zone.Chains != null)
        {
            // A chain only swings away from the slap; its links whip after it.
            if (lean.LengthSquared() > 1e-6f) Spin += Vector3.Normalize(lean) * spin;
            return;
        }
        if (lean.LengthSquared() > 1e-6f) Spin += Vector3.Normalize(lean) * spin * 0.6f;
        if (spinAxis.LengthSquared() > 1e-6f) Spin += Vector3.Normalize(spinAxis) * spin * (random.Next(2) == 0 ? 1 : -1);
        BulgeSpeed -= Zone.SlapBulge * strength * 2 * MathF.PI * Zone.Frequency;
    }

    /// How far the penis may bend each way (degrees): barely up, a long way down, well to the sides.
    public const float BendUpMost = 70f, BendDownMost = 150f, BendSideMost = 100f;

    /// A chain's bend kept inside its limits, split into up and down and side to side. True if it was cut.
    public static bool ClampBend(ref Vector3 turn, Vector3 dir, Vector3 up)
    {
        if (dir.LengthSquared() < 1e-8f || up.LengthSquared() < 1e-8f) return false;
        dir = Vector3.Normalize(dir);
        var pitchAxis = Vector3.Cross(dir, up);
        if (pitchAxis.LengthSquared() < 1e-6f) return false;
        pitchAxis = Vector3.Normalize(pitchAxis);
        var sideAxis = Vector3.Normalize(Vector3.Cross(pitchAxis, dir));
        float pitch = Vector3.Dot(turn, pitchAxis), side = Vector3.Dot(turn, sideAxis), twist = Vector3.Dot(turn, dir);
        const float rad = MathF.PI / 180;
        var newPitch = Math.Clamp(pitch, -BendDownMost * rad, BendUpMost * rad);
        var newSide = Math.Clamp(side, -BendSideMost * rad, BendSideMost * rad);
        if (newPitch == pitch && newSide == side) return false;
        turn = pitchAxis * newPitch + sideAxis * newSide + dir * twist;
        return true;
    }
}
