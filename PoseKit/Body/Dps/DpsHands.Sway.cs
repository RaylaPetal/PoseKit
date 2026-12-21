using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

// PoseKit's own: the body of whoever's hands are at work moves with them. S&G poses the arm alone, and with no animation
// under it the rest of the character stood like a statue with one arm going. The upper body leans in and turns the
// working shoulder forward, rocking a little with each stroke or squeeze, and the head looks at what the hands are
// doing. All of it before the arms are solved, so the hands still land where they should.
public sealed unsafe partial class DpsHands
{
    private const float SwayLean = 2.5f, SwayRock = 1.6f, SwayTwist = 3.5f, SwayTwistRock = 1.2f, SwayEase = 4f;
    private const float LookSide = 28f, LookDown = 32f, LookUp = 12f, LookShare = 0.7f;

    private sealed class SwayState
    {
        public float W, Rock, Twist;
        public Quaternion Look = Quaternion.Identity;
        public long Frame;
    }

    private readonly Dictionary<nint, SwayState> sways = new();

    /// Before a body's arms are posed: its upper body and head moved with its hands. <paramref name="helping"/>: the
    /// helping hands' turn in the frame, where only hands on breasts move the body (a mouth has its own lean).
    private void Sway(Body body, Hold?[] set, float dt, bool helping)
    {
        if (!config.HandsBodyMotion) return;
        var w = 0f;
        float rock = 0f, twist = 0f;
        var at = Vector3.Zero;
        var count = 0;
        for (var side = 0; side < 2; side++)
        {
            if (set[side] is not { } hold || hold.GripPointWorld == Vector3.Zero) continue;
            if (helping && hold.Cup <= 0f) return;
            if (hold.Releasing || hold.Away) continue;
            w = MathF.Max(w, Bones.SmoothStep(hold.Weight));
            // In with the stroke going down the shaft or into her, with a squeeze closing.
            rock += helping ? (hold.Cup - 0.45f) / 0.15f : -MathF.Cos((float)hold.Phase);
            twist += side == 1 ? 1f : -1f;
            at += hold.GripPointWorld;
            count++;
        }
        var known = sways.TryGetValue(body.Actor, out var state);
        if (count == 0 && !known) return;
        if (count > 0 && (!NoAnimation(body.Actor) || MouthBusy(body.Actor))) count = 0;
        if (!known)
        {
            if (count == 0) return;
            if (sways.Count > 16) sways.Clear();
            sways[body.Actor] = state = new SwayState();
        }
        // The helping hands come later in the same frame: one step a frame.
        var step = state!.Frame == number ? 0f : 1 - MathF.Exp(-dt * SwayEase);
        state.Frame = number;
        state.W += ((count > 0 ? w : 0f) - state.W) * step;
        if (count > 0)
        {
            state.Rock += (Math.Clamp(rock / count, -1f, 1f) - state.Rock) * MathF.Min(1f, step * 2.5f);
            state.Twist += (twist / count - state.Twist) * step;
        }
        if (state.W < 0.003f)
        {
            if (count == 0) sways.Remove(body.Actor);
            return;
        }
        const float deg = MathF.PI / 180f;
        // Model space: X the body's left, Y up, Z forward. Leaning forward is a turn about X; the right shoulder forward
        // a turn about Y.
        var lean = (SwayLean + SwayRock * state.Rock) * deg * state.W;
        var turn = (SwayTwist + SwayTwistRock * state.Rock) * state.Twist * deg * state.W;
        var whole = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, lean));
        var half = Quaternion.Slerp(Quaternion.Identity, whole, 0.5f);
        // Shared up the back: half at the lower back, half at the upper.
        foreach (var name in (ReadOnlySpan<string>)["j_sebo_b", "j_sebo_c"])
            if (body.Index(name) is var bone and >= 0 && body.Read(bone, out var pivot, out _)) Turn(body, bone, pivot, half);

        // The head: toward what the hands are on, as far as a neck turns, shared between the neck and the head.
        int neck = body.Index("j_kubi"), head = body.Index("j_kao");
        if (neck < 0 || head < 0 || !body.Read(head, out var headAt, out var headTurn) || !Bones.ReferenceModelTurn(body.Pose, head, out var headRest)) return;
        var wanted = Quaternion.Identity;
        if (count > 0)
        {
            var forward = Bones.SafeNormal(Vector3.Transform(Vector3.UnitZ, Quaternion.Normalize(headTurn * Quaternion.Inverse(headRest))), Vector3.UnitZ);
            var to = Bones.SafeNormal(body.ToModel(at / count) - (headAt + Vector3.UnitY * 0.06f), forward);
            // Held to what a neck does: sideways, down and up from where the head is now.
            float yawNow = MathF.Atan2(forward.X, forward.Z), yawTo = MathF.Atan2(to.X, to.Z);
            var yaw = Math.Clamp(Wrap(yawTo - yawNow), -LookSide * deg, LookSide * deg);
            float pitchNow = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)), pitchTo = MathF.Asin(Math.Clamp(to.Y, -1f, 1f));
            var pitch = Math.Clamp(pitchTo - pitchNow, -LookDown * deg, LookUp * deg);
            var aside = Bones.SafeNormal(Vector3.Cross(Vector3.UnitY, forward), Vector3.UnitX);
            // (Looking down turns forward toward -Y: about the head's own left-right axis, the other way round.)
            wanted = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(aside, -pitch * LookShare) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * LookShare));
        }
        state.Look = Quaternion.Normalize(Quaternion.Slerp(state.Look, wanted, step));
        var look = Quaternion.Slerp(Quaternion.Identity, state.Look, state.W);
        var part = Quaternion.Slerp(Quaternion.Identity, look, 0.5f);
        if (body.Read(neck, out var neckAt, out _)) Turn(body, neck, neckAt, part);
        if (body.Read(head, out headAt, out _)) Turn(body, head, headAt, part);
    }

    /// A mouth of theirs is on someone: the head and back are the kiss lean's.
    private bool MouthBusy(nint actor)
    {
        foreach (var link in dps.Links)
            if (link.Receiver == actor && link.Spot == Spot.Mouth) return true;
        return false;
    }
}
