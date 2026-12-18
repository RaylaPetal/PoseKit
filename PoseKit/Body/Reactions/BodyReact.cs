using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Reactions;

/// <summary>
/// The whole body taking a DPS impact, along with the jiggle: the hips jolt the way they're pushed (round the point between
/// the hip joints; the legs, feet, arms and hands stay as the animation has them) and the upper body rocks with them,
/// leaning and springing back, the neck and head looser on top. The one entered is shoved on along the way in; the giver
/// gets the knock back, half as much. Two springs each, angles round axes in the body's own space.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): React.cs.</remarks>
public static unsafe class BodyReact
{
    private const float Wander = 40f;
    private const float Degrees = 5f;
    private const float Given = 0.5f;
    private const float HipsShare = 0.7f, UpperWithHips = 0.25f;
    private const float RandomShare = 0.3f;

    private static readonly (string Bone, float Share, bool Head)[] Upper =
    [
        ("j_sebo_b", 0.5f, false), ("j_sebo_c", 0.5f, false), ("j_kubi", 0.5f, true), ("j_kao", 0.5f, true),
    ];
    private static readonly string[] Legs = ["j_asi_a_l", "j_asi_a_r"];
    private static readonly string[] Arms = ["j_sako_l", "j_sako_r"];

    /// An impact on a body: its hips knocked along <paramref name="push"/> (world), the upper body rocking.
    public static void Kick(BodyReactions.JiggleRun run, Quaternion rootTurn, float setting, bool taken, Vector3 push, float speed, Random random)
    {
        // In the body's own space, level: it leans forward, back, to a side; it doesn't twist.
        var flat = Vector3.Transform(push, Quaternion.Inverse(rootTurn));
        flat.Y = 0;
        if (flat.LengthSquared() < 1e-6f) return;
        Vector3 Swung(Vector3 way) => Vector3.Transform(way, Quaternion.CreateFromAxisAngle(Vector3.UnitY, (random.NextSingle() * 2 - 1) * Wander * MathF.PI / 180));
        var straight = Vector3.Normalize(flat);
        var hipsAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, Swung(straight)));
        var upperAxis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, Swung(straight)));
        var size = Math.Clamp(speed * 1.6f / 0.8f, 0.3f, 2f) * (1f + RandomShare * (random.NextSingle() * 2 - 1));
        var angle = Degrees * setting * size * (taken ? 1f : Given) * MathF.PI / 180f;
        var k = MathF.Sqrt(ReactSpring.Stiff);
        var kHead = MathF.Sqrt(ReactSpring.Stiff * 0.55f);
        // The hips go the way they're pushed; the upper body, lagging, leans back against it a little and flinches on top
        // of that, the head whipping after.
        run.Hips.Kick(-hipsAxis * angle * HipsShare * k * 1.9f, Vector3.Zero);
        run.Upper.Kick(-upperAxis * angle * (1f - UpperWithHips) * k * 1.9f,
            -upperAxis * angle * 0.6f * kHead * 1.7f * (1f + RandomShare * (random.NextSingle() * 2 - 1)));
    }

    /// Every frame before the soft parts: the hips and upper body as their springs have them.
    public static void Apply(Body body, BodyReactions.JiggleRun run, float dt)
    {
        run.Upper.Step(dt);
        run.Hips.Step(dt);
        if (!run.Upper.Active && !run.Hips.Active) return;
        var pose = body.Pose;
        int pelvis = body.Index("j_kosi"), spine = body.Index("j_sebo_a");
        if (pelvis < 0 || spine < 0) return;
        // The legs and arms (each with what hangs on it) stay as the animation has them.
        var left = new HashSet<int>();
        foreach (var name in Legs)
            if (body.Index(name) is var leg and >= 0)
                foreach (var i in body.Subtree(leg)) left.Add(i);
        foreach (var name in Arms)
            if (body.Index(name) is var arm and >= 0)
                foreach (var i in body.Subtree(arm)) left.Add(i);
        // The hips: round the point between the hip joints (so those hardly move), and the upper body following 40% of it.
        if (run.Hips.Active && run.Hips.Torso.LengthSquared() > 1e-14f)
        {
            var pivot = Bones.Translation(body.Now(pelvis));
            int l = body.Index(Legs[0]), r = body.Index(Legs[1]);
            if (Bones.At(pose, l) is var lb && lb != null && Bones.At(pose, r) is var rb && rb != null)
                pivot = (Bones.Translation(*lb) + Bones.Translation(*rb)) * 0.5f;
            TurnSome(pose, body.Subtree(pelvis), left, pivot, ReactionMath.TurnOf(run.Hips.Torso));
            TurnSome(pose, body.Subtree(spine), left, pivot, ReactionMath.TurnOf(run.Hips.Torso, 0.4f));
        }
        // The upper body: each bone up the spine round where it is now, carrying all above it.
        if (!run.Upper.Active) return;
        foreach (var (name, share, head) in Upper)
        {
            var index = body.Index(name);
            var bone = Bones.At(pose, index);
            if (bone == null) continue;
            var lean = (head ? run.Upper.Torso * 0.3f + run.Upper.Head : run.Upper.Torso) * share;
            if (lean.LengthSquared() < 1e-14f) continue;
            TurnSome(pose, body.Subtree(index), left, Bones.Translation(*bone), ReactionMath.TurnOf(lean));
        }
    }

    private static void TurnSome(FFXIVClientStructs.Havok.Animation.Rig.hkaPose* pose, int[] bones, HashSet<int> leftOut, Vector3 pivot, Quaternion turn)
    {
        if (!float.IsFinite(turn.W + turn.X)) return;
        foreach (var i in bones)
        {
            if (leftOut.Contains(i)) continue;
            var bone = Bones.At(pose, i);
            if (bone == null) continue;
            *bone = Bones.Turned(*bone, pivot, turn);
        }
    }
}
