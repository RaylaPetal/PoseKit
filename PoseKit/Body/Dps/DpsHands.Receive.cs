using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// PoseKit's own: the one a DPS is done to joins in with their hands when no animation has their arms. Sucked or licked,
/// one hand on the back of the other's head (the user asked for one, not both); stroked or fingered, a hand on the other's shoulder; between the breasts,
/// both on the shoulders; a shaft in a pussy or anus, its owner's hands on the other's waist and theirs on its owner's
/// shoulders when the two face each other. S&amp;G leaves these arms hanging.
/// </summary>
/// <remarks>All of it is helping hands of the kinds there already were (3 the waist, 4 a spot), so the plain arm, the
/// open palm and the way a busy hand is left alone come with them. A spot is given up past the arm's reach.</remarks>
public sealed unsafe partial class DpsHands
{
    private delegate Hold? TakeHand(nint owner, Body giver, int side, int kind);

    private void ReceiverHands(BodyFrame frame, TakeHand take)
    {
        if (!config.ReceiverHands) return;
        foreach (var link in dps.Links)
        {
            if (link.Giver == 0 || link.Giver == link.Receiver || !DpsState.Alive(link.Giver) || !DpsState.Alive(link.Receiver)) continue;
            if (frame.BodyOf(link.Giver) is not { } theirs || frame.BodyOf(link.Receiver) is not { } doer) continue;
            // "Theirs" is whose genitals it is: the one it is done to, but for a shaft in a pussy or anus, where both do.
            var free = NoAnimation(link.Giver);
            if (link.Spot == Spot.Mouth)
            {
                // A mouth behind them can't be held.
                if (free && !link.Rim) OnSpots(theirs, doer, take, HeadSpot, one: true);
            }
            else if (BodySpots.IsHand(link.Spot))
            {
                if (free) OnSpots(theirs, doer, take, ShoulderSpot, one: true);
            }
            else if (link.Spot == Spot.Breasts)
            {
                if (free) OnSpots(theirs, doer, take, ShoulderSpot);
            }
            else
            {
                if (free)
                    for (var side = 0; side < 2; side++) take(link.Giver, doer, side, 3);
                if (NoAnimation(link.Receiver) && Facing(theirs, doer)) OnSpots(doer, theirs, take, ShoulderSpot);
            }
        }
    }

    /// The wrist to the middle of the palm (m, by the body's size).
    private const float PalmLength = 0.08f;

    private delegate bool SpotOf(Body on, Body mine, int side, out Vector3 at, out Vector3 normal);

    /// Both hands of <paramref name="mine"/> (or the nearer one) laid on the two spots of <paramref name="on"/>, each hand
    /// on the spot of its own side as the two stand to each other, and only within the arm's reach.
    private void OnSpots(Body mine, Body on, TakeHand take, SpotOf spotOf, bool one = false)
    {
        var at = new Vector3[2];
        var normal = new Vector3[2];
        var shoulder = new Vector3[2];
        var reach = new float[2];
        for (var k = 0; k < 2; k++)
        {
            var s = BodyIk.SideName[k];
            if (!spotOf(on, mine, k, out at[k], out normal[k])) return;
            if (!mine.Read($"j_ude_a_{s}", out var upper, out _) || !mine.Read($"j_ude_b_{s}", out var fore, out _) || !mine.Read($"j_te_{s}", out var wrist, out _)) return;
            shoulder[k] = mine.ToWorld(upper);
            // To the palm, not the wrist: the spot is where the palm lies.
            reach[k] = (Vector3.Distance(upper, fore) + Vector3.Distance(fore, wrist) + PalmLength) * mine.Size;
        }
        Vector3 w0 = on.ToWorld(at[0]), w1 = on.ToWorld(at[1]);
        var crossed = Vector3.Distance(shoulder[0], w1) + Vector3.Distance(shoulder[1], w0) < Vector3.Distance(shoulder[0], w0) + Vector3.Distance(shoulder[1], w1);
        var only = -1;
        if (one)
        {
            // The hand that has it already, else the one with the shorter way.
            float Way(int side) => Vector3.Distance(shoulder[side], (side == 0) != crossed ? w0 : w1);
            only = Has(mine.Actor, on.Actor, 0) ? 0 : Has(mine.Actor, on.Actor, 1) ? 1 : Way(0) <= Way(1) ? 0 : 1;
        }
        for (var side = 0; side < 2; side++)
        {
            if (only >= 0 && side != only) continue;
            var k = (side == 0) != crossed ? 0 : 1;
            var far = Vector3.Distance(shoulder[side], k == 0 ? w0 : w1);
            // Taken within the reach and kept well past it. The first limits were the arm to the wrist, taken at 90% and
            // dropped at 102%: a head bobbing at the hips of someone standing is right at that length, so the hand came
            // for a moment as the head rose and was dropped again as it sank, for good. The arm's own let-go (half over
            // the reach, turned away) still ends one that is really out of it.
            if (far > reach[side] * (Has(mine.Actor, on.Actor, side) ? 1.5f : 1.2f)) continue;
            if (take(mine.Actor, on, side, 4) is not { } hold) continue;
            (hold.SpotLocal, hold.SpotNormal, hold.SpotFingers) = (at[k], normal[k], Vector3.Zero);
            (hold.Rub, hold.RubWide, hold.Cup, hold.OnBreast, hold.Quick) = (0f, 0f, 0f, false, false);
        }
    }

    private bool Has(nint owner, nint on, int side) =>
        holds.TryGetValue((owner, side + 2), out var hold) && hold is { Help: 4, Releasing: false } && hold.Giver == on;

    /// Where a hand lies on the head (the body's model space), as the head is posed this frame: on the side of it the
    /// arm comes from, so the top for someone standing over a kneeling head and the back for one level with it; never
    /// the face, and a little to each side.
    private static bool HeadSpot(Body on, Body mine, int side, out Vector3 at, out Vector3 normal)
    {
        at = normal = default;
        var head = on.Index("j_kao");
        if (!on.Read(head, out var headAt, out var turn)) return false;
        // The head's own left, up and forward: turned as the bone is turned from how it rests.
        var lean = Bones.ReferenceModelTurn(on.Pose, head, out var rest) ? Quaternion.Normalize(turn * Quaternion.Inverse(rest)) : Quaternion.Identity;
        if (!float.IsFinite(lean.W)) lean = Quaternion.Identity;
        var middle = headAt + Vector3.Transform(new Vector3(0f, 0.07f, 0f), lean);
        var back = Vector3.Transform(Vector3.Normalize(new Vector3(side == 0 ? 0.45f : -0.45f, 0.1f, -1f)), lean);
        var face = Vector3.Transform(Vector3.UnitZ, lean);
        normal = back;
        if (mine.Read("j_kubi", out var neck, out _))
        {
            var toArm = Bones.SafeNormal(on.ToModel(mine.ToWorld(neck)) - middle, back);
            // Off the face: what of it points the way the face does is dropped.
            toArm -= face * MathF.Max(0f, Vector3.Dot(toArm, face));
            normal = Bones.SafeNormal(toArm + back * 0.6f, back);
        }
        at = middle + normal * 0.09f;
        return float.IsFinite(at.X + at.Y + at.Z);
    }

    /// The top of a shoulder.
    private static bool ShoulderSpot(Body on, Body mine, int side, out Vector3 at, out Vector3 normal)
    {
        at = normal = default;
        if (!BodyAxes(on, out var left, out var up, out _) || !on.Read($"j_ude_a_{BodyIk.SideName[side]}", out var joint, out _)) return false;
        normal = Bones.SafeNormal(up + left * (side == 0 ? 0.35f : -0.35f), up);
        at = joint + up * 0.035f;
        return true;
    }

    /// The two stand front to front.
    private static bool Facing(Body a, Body b)
    {
        if (!BodyAxes(a, out _, out _, out var fa) || !BodyAxes(b, out _, out _, out var fb)) return false;
        var between = b.RootAt - a.RootAt;
        return Vector3.Dot(a.DirToWorld(fa), b.DirToWorld(fb)) < -0.3f && Vector3.Dot(a.DirToWorld(fa), between) > 0f;
    }
}
