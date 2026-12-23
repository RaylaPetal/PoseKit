using System;
using System.Collections.Concurrent;
using System.Numerics;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Climax;

/// <summary>
/// A shaft coming: tipped up to 12 degrees and swollen up to 7% on each of the six throbs, the balls drawn in. Last in the
/// Climax slot, so the cum (<see cref="CumStage"/>, right after the pipeline) shoots from the tip as it throbs.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Climax.cs (ThrobShaft).</remarks>
public sealed unsafe class ShaftClimax : IBodyWriter
{
    private readonly CumStage stage;
    private readonly BodyReactions reactions;
    private readonly ConcurrentQueue<nint> cameIn = new();

    public ShaftClimax(CumStage stage, BodyReactions reactions)
    {
        this.stage = stage;
        this.reactions = reactions;
    }

    /// It came inside whatever it's in: that hole stays open a while after. Any thread.
    public void CameIn(nint giver) => cameIn.Enqueue(giver);

    /// Told of every body whose shaft throbs this frame (the stroke follow puts its grips right).
    public Action<nint>? Moved { get; set; }

    public void Write(BodyFrame frame)
    {
        while (cameIn.TryDequeue(out var giver)) reactions.CameIn(giver);
        var now = stage.Now;
        foreach (var c in stage.Cum.Climaxes)
        {
            var t = now - c.At;
            if (t < 0 || t >= Cum.ClimaxLength || frame.BodyOf(c.Actor) is not { } body) continue;
            var lift = MathF.Min(Cum.ThrobLift(t), 1.2f);
            if (lift <= 0.001f) continue;
            Moved?.Invoke(c.Actor);
            foreach (var chain in BodyZones.PenisChains)
            {
                int b0 = body.Index(chain[0]), b1 = body.Index(chain[^1]);
                if (b0 < 0 || b1 < 0 || !body.Read(b0, out var baseAt, out _) || !body.Read(b1, out var endAt, out _)) continue;
                var along = Bones.SafeNormal(endAt - baseAt, Vector3.UnitZ);
                var axis = Vector3.Cross(along, Vector3.UnitY);
                if (axis.LengthSquared() < 1e-6f) continue;
                Bones.RotateSubtree(body.Pose, body.Subtree(b0), baseAt, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), 12f * MathF.PI / 180f * lift));
                var swell = 1f + 0.07f * lift;
                foreach (var name in chain)
                {
                    var bone = Bones.At(body.Pose, body.Index(name));
                    if (bone == null) continue;
                    bone->Scale.X *= swell; bone->Scale.Y *= swell; bone->Scale.Z *= swell;
                }
                break;
            }
            PenisSoft.ScaleBalls(body, 1f - 0.08f * lift);
        }
    }
}
