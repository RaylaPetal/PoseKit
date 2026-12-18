using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// The breasts' stroke (S&amp;G's Tits), before the shaft is bent so it bends to where they went: the arms pressing the
/// breasts together as S&amp;G's pose has them, the breasts pushed up and down the shaft with each stroke, the hands moved
/// with them, the torso bobbing a little.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md). S&amp;G holds the breasts with its grab
/// system (palms turned, the skin measured) and crouches down to the shaft; here the arms go straight to the pose.</remarks>
public sealed unsafe class TitsStroke : IBodyWriter
{
    private const float TitsBobPerMinute = 40f, TitsFrom = 0.12f, TitsTo = 0.55f, TitsEase = 0.5f;
    private const float TitsBodyShare = 0f, TitsBreastMost = 0.045f, TitsMove = 0.5f, TitsBob = 0.25f;
    private const float TitsTorsoLow = 4f, TitsTorsoHigh = 5f, TitsNod = 4f;

    private sealed class Run
    {
        public nint Giver;
        public float Phase, Weight;
        public long Frame;
    }

    private readonly DpsState dps;
    private readonly Dictionary<(nint Receiver, Spot Spot), Run> runs = [];

    public TitsStroke(DpsState dps) => this.dps = dps;

    public void Write(BodyFrame frame)
    {
        var dt = Math.Clamp(frame.Dt, 0f, 0.1f);
        foreach (var link in dps.Links)
        {
            if (link.Spot != Spot.Breasts || link.Giver == link.Receiver) continue;
            if (!runs.TryGetValue((link.Receiver, link.Spot), out var run)) runs[(link.Receiver, link.Spot)] = run = new Run();
            run.Giver = link.Giver;
            run.Frame = frame.Number;
        }
        foreach (var ((receiver, spot), run) in new List<KeyValuePair<(nint, Spot), Run>>(runs))
        {
            var going = run.Frame == frame.Number;
            var body = frame.BodyOf(receiver);
            var giver = frame.BodyOf(run.Giver);
            if (body == null || giver == null)
            {
                if (!going) runs.Remove((receiver, spot));
                continue;
            }
            try
            {
                Tits(body, giver, run, going, dt);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] tits: {ex.Message}");
            }
            if (run.Weight <= 0f && !going) runs.Remove((receiver, spot));
        }
    }

    private DpsHole HoleOf(nint receiver, Spot spot)
    {
        foreach (var link in dps.Links)
            if (link.Receiver == receiver && link.Spot == spot) return link.Hole;
        return BodySpots.Default(spot);
    }

    /// The shaft's base as the animation has it (world), and its length as the bend last measured it.
    private bool Shaft(Body giver, out Vector3 baseAt, out float length)
    {
        baseAt = default;
        length = dps.ShaftMetres(giver.Actor) ?? 0f;
        if (!(length > 0.01f) || !float.IsFinite(length)) return false;
        if (!DpsState.Chain(giver, out var chain, out _) || !giver.Read(chain[0], out var model, out _)) return false;
        baseAt = giver.ToWorld(model);
        return true;
    }

    private static float Advance(float phase, float perMinute, float dt)
    {
        var next = phase + dt * perMinute / 60f * 2f * MathF.PI;
        return float.IsFinite(next) ? next % (2f * MathF.PI) : 0f;
    }

    private void Tits(Body body, Body giver, Run run, bool going, float dt)
    {
        run.Phase = Advance(run.Phase, TitsBobPerMinute, dt);
        var stroke = MathF.Cos(run.Phase + 0.5f);
        var found = Shaft(giver, out var baseAt, out var length) &
                    BodySpots.World(body, Spot.Breasts, HoleOf(body.Actor, Spot.Breasts), out var spot, out _, out _, out _);
        var far = (spot - baseAt).Length();
        var inReach = found && float.IsFinite(far) && far <= 2.5f * length;
        run.Weight = Math.Clamp(run.Weight + (going && inReach ? 1f : -1f) * dt / TitsEase, 0f, 1f);
        if (!found || run.Weight <= 0.001f) return;
        var w = Bones.SmoothStep(run.Weight);
        var reach = MathF.Min(length * 0.5f * (TitsTo - TitsFrom) * (1f - TitsBodyShare), TitsBreastMost * body.Size) * TitsMove;
        TorsoBob(body, w, stroke);
        Arms(body, w, stroke, reach);
    }

    /// A slight bob of the torso with each stroke, about the body's left-right line, the neck nodding along.
    private static void TorsoBob(Body body, float w, float strokeNow)
    {
        if (!body.Read("j_sebo_a", out var aAt, out _) || !body.Read("j_sako_l", out var shoulderL, out _) ||
            !body.Read("j_sako_r", out var shoulderR, out _)) return;
        var across = Bones.SafeNormal(shoulderL - shoulderR, Vector3.UnitX);
        var s = strokeNow * w * TitsBob * MathF.PI / 180f;
        Bones.RotateSubtree(body.Pose, body.Subtree(body.Index("j_sebo_a")), aAt, Quaternion.CreateFromAxisAngle(across, s * TitsTorsoLow));
        if (body.Read("j_sebo_b", out var bAt, out _))
            Bones.RotateSubtree(body.Pose, body.Subtree(body.Index("j_sebo_b")), bAt, Quaternion.CreateFromAxisAngle(across, s * TitsTorsoHigh));
        if (body.Read("j_kubi", out var neckAt, out _))
            Bones.RotateSubtree(body.Pose, body.Subtree(body.Index("j_kubi")), neckAt, Quaternion.CreateFromAxisAngle(across, s * TitsNod));
    }

    /// The arms and hands as S&amp;G's pose has them against the chest; the breasts pushed up and down the cleavage with each
    /// stroke and the hands moved along onto their outsides.
    private static void Arms(Body body, float w, float strokeNow, float reach)
    {
        foreach (var (bone, against, turn) in TitsPose.Pose)
        {
            if (bone is "j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_kubi" or "j_kao") continue;
            int b = body.Index(bone), a = body.Index(against);
            if (b < 0 || a < 0 || !body.Read(a, out _, out var againstTurn) || !body.Read(b, out var at, out var now)) continue;
            var by = Quaternion.Normalize(Quaternion.Normalize(againstTurn * turn) * Quaternion.Inverse(now));
            if (!float.IsFinite(by.W)) continue;
            Bones.RotateSubtree(body.Pose, body.Subtree(b), at, Quaternion.Slerp(Quaternion.Identity, by, w));
        }
        if (!body.Read("j_sebo_c", out _, out var chestTurn)) return;
        var way = Bones.SafeNormal(Vector3.Transform(BodySpots.TitsSpotWay, chestTurn), Vector3.UnitY);
        var shift = way * (reach / body.Size * -strokeNow * w);
        if (!float.IsFinite(shift.X + shift.Y + shift.Z)) return;
        foreach (var name in new[] { "j_mune_l", "j_mune_r" })
        {
            var i = body.Index(name);
            if (i >= 0) Bones.MoveSubtree(body.Pose, body.Subtree(i), shift);
        }
        if (!BodySpots.Breasts(body, out var left, out var right, out var size)) return;
        var middle = (left + right) * 0.5f;
        for (var side = 0; side < 2; side++)
        {
            var centre = side == 0 ? left : right;
            var outward = Bones.SafeNormal(centre - middle, side == 0 ? Vector3.UnitX : -Vector3.UnitX);
            var palmAt = centre + outward * (size * 0.55f);
            if (!Palm(body, side, out var palmNow)) continue;
            BodyIk.ArmBy(body, side, (palmAt - palmNow) * w);
        }
    }

    /// The palm's middle (model): between the wrist and the middle finger's knuckle.
    internal static bool Palm(Body body, int side, out Vector3 palm)
    {
        palm = default;
        var s = BodyIk.SideName[side];
        if (!body.Read($"j_te_{s}", out var wrist, out _) || !body.Read($"j_naka_a_{s}", out var knuckle, out _)) return false;
        palm = (wrist + knuckle) * 0.5f;
        return true;
    }
}
