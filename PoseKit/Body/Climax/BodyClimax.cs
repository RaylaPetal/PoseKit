using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Climax;

/// <summary>
/// A body coming, on top of whatever animation runs: tension building, then waves that jerk the hips and arch the back,
/// a fine shake through it, toes and fingers curling, the holes let go between the waves, a moan with each; then it
/// trembles out. Hands and feet stay where the animation has them (the limbs bend to reach), except a hand that holds
/// something, which is the hold's.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ReceiverClimax.cs.</remarks>
public sealed unsafe class BodyClimax : IBodyWriter
{
    private sealed class Run
    {
        public double At;
        public int WaveNext;
    }

    private static readonly (string Upper, string Lower, string End, int Side)[] Limbs =
    [
        ("j_ude_a_l", "j_ude_b_l", "j_te_l", 0), ("j_ude_a_r", "j_ude_b_r", "j_te_r", 1),
        ("j_asi_a_l", "j_asi_b_l", "j_asi_d_l", -1), ("j_asi_a_r", "j_asi_b_r", "j_asi_d_r", -1),
    ];

    private static readonly string[] Fingers =
    [
        "j_hito_a_l", "j_naka_a_l", "j_kusu_a_l", "j_ko_a_l", "j_hito_b_l", "j_naka_b_l", "j_kusu_b_l", "j_ko_b_l",
        "j_hito_a_r", "j_naka_a_r", "j_kusu_a_r", "j_ko_a_r", "j_hito_b_r", "j_naka_b_r", "j_kusu_b_r", "j_ko_b_r",
    ];

    private readonly BodyReactions reactions;
    private readonly Func<nint, int, bool> handHolds;
    private readonly Action<nint, float> moan;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly ConcurrentDictionary<nint, Run> runs = new();
    private readonly List<(string Upper, string Lower, string End, Vector3 At, Quaternion Turn)> hold = [];

    /// <param name="handHolds">Whether that hand (0 left, 1 right) of a character holds something now.</param>
    /// <param name="moan">A moan from a hit this hard (S&amp;G's MoanImpact).</param>
    public BodyClimax(BodyReactions reactions, Func<nint, int, bool> handHolds, Action<nint, float> moan)
    {
        this.reactions = reactions;
        this.handHolds = handHolds;
        this.moan = moan;
    }

    /// A body started coming (any thread): the fluids listen.
    public event Action<nint>? Started;

    /// Told of every body moved here, after the hands posed it (the stroke follow puts its grips right).
    public Action<nint>? Moved { get; set; }
    /// The sides of a character's own hands fingering themselves: they go with the hips.
    public Func<nint, IEnumerable<int>>? SelfFingering { get; set; }

    /// The start of this body's climax. Any thread.
    public bool Start(nint actor)
    {
        if (actor == 0 || BodyRegistry.DrawnLalafell(actor)) return false;
        if (runs.Count > 32) runs.Clear();
        runs[actor] = new Run { At = clock.Elapsed.TotalSeconds };
        Started?.Invoke(actor);
        return true;
    }

    public bool Coming(nint actor) => runs.TryGetValue(actor, out var run) && clock.Elapsed.TotalSeconds - run.At < ClimaxMath.BodyLength;

    /// How far into its climax a body is (seconds), or -1.
    public double TimeOf(nint actor)
    {
        if (!runs.TryGetValue(actor, out var run)) return -1;
        var t = clock.Elapsed.TotalSeconds - run.At;
        return t < ClimaxMath.BodyLength ? t : -1;
    }

    public void Clear() => runs.Clear();

    /// Framework thread, every frame: the bodies coming asked for, the finished ones forgotten.
    public void Tick(BodyPipeline pipeline)
    {
        var now = clock.Elapsed.TotalSeconds;
        foreach (var (actor, run) in runs)
        {
            if (now - run.At > ClimaxMath.BodyLength || !Dps.DpsState.Alive(actor)) runs.TryRemove(actor, out _);
            else pipeline.Want(actor);
        }
    }

    public void Write(BodyFrame frame)
    {
        if (runs.IsEmpty) return;
        var now = clock.Elapsed.TotalSeconds;
        foreach (var (actor, run) in runs)
        {
            var t = now - run.At;
            if (t < 0 || t > ClimaxMath.BodyLength || frame.BodyOf(actor) is not { } body) continue;
            if (actor != reactions.LocalActor && reactions.FarFromCamera(body)) continue;
            Apply(body, t, run);
        }
    }

    private void Apply(Body body, double t, Run run)
    {
        var actor = body.Actor;
        var pose = body.Pose;
        // How it goes: tension building, the waves, then the trembling out.
        var build = (float)Math.Clamp(t / ClimaxMath.BodyBuild, 0, 1);
        var sincePeak = t - ClimaxMath.BodyBuild;
        var wave = sincePeak >= 0 ? ClimaxMath.Wave(sincePeak) : 0f;
        var after = t > ClimaxMath.BodyBuild + ClimaxMath.BodyPeak
            ? 1f - (float)Math.Clamp((t - ClimaxMath.BodyBuild - ClimaxMath.BodyPeak) / ClimaxMath.BodyAfter, 0, 1)
            : 1f;
        var tension = build * (t < ClimaxMath.BodyBuild + ClimaxMath.BodyPeak ? 1f : after);
        // The fine shake: fast, uneven, most at the peak, fading after. Only the faintest tremble: any more and the limbs
        // looked jittery, not shaking with it.
        var shakeAmount = (0.25f * build + 0.75f * MathF.Min(1f, wave * 1.5f + (sincePeak > 0 ? 0.35f : 0f))) * (sincePeak > ClimaxMath.BodyPeak ? after : 1f);
        var ts = (float)t;
        float Shake(float seed) => (MathF.Sin(ts * 19f + seed) * 0.6f + MathF.Sin(ts * 29f + seed * 2.3f) * 0.4f) * shakeAmount * 0.15f;
        // Breathing: deep and slow through it, quicker at the peak.
        var breath = MathF.Sin(ts * (sincePeak > 0 && sincePeak < ClimaxMath.BodyPeak ? 4.4f : 2.6f)) * (0.4f + 0.6f * tension);
        const float deg = MathF.PI / 180f;

        void Turn(string bone, Vector3 axis, float angle)
        {
            if (MathF.Abs(angle) < 1e-4f) return;
            var index = body.Index(bone);
            if (index < 0 || !body.Read(index, out var at, out _)) return;
            Bones.RotateSubtree(pose, body.Subtree(index), at, Quaternion.CreateFromAxisAngle(axis, angle));
        }

        // A turn about the bone's own axis: the fingers, whichever way the hand's turned.
        void TurnLocal(string bone, Vector3 axis, float angle)
        {
            if (MathF.Abs(angle) < 1e-4f) return;
            var index = body.Index(bone);
            if (index < 0 || !body.Read(index, out var at, out var turn)) return;
            Bones.RotateSubtree(pose, body.Subtree(index), at, Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Transform(axis, turn)), angle));
        }

        // Where the hands and feet are, as the frame has them: kept, the body moved under them.
        hold.Clear();
        Span<bool> holding = [handHolds(actor, 0), handHolds(actor, 1)];
        foreach (var (upper, lower, end, side) in Limbs)
        {
            if (side >= 0 && holding[side]) continue;
            if (body.Read(end, out var endAt, out var endTurn)) hold.Add((upper, lower, end, endAt, endTurn));
        }
        var follow = SelfFingering is { } sides ? SoloClimax.HipsFollowers(body, sides(actor)) : [];
        Moved?.Invoke(actor);

        // The body: recoiling back a little with each wave, the hips drawn back and up, the back arching, breathing.
        var hips = body.Index("j_kosi");
        if (hips >= 0) Bones.MoveSubtree(pose, body.Subtree(hips), new Vector3(0f, 0.006f * wave, -0.018f * wave - 0.005f * tension));
        Turn("j_kosi", Vector3.UnitX, (2.5f * wave + 1f * tension + Shake(1f)) * deg);
        Turn("j_sebo_b", Vector3.UnitX, (-2.5f * tension - 5f * wave + 1.2f * breath + Shake(2f)) * deg);
        Turn("j_sebo_c", Vector3.UnitX, (-1.5f * wave + 0.8f * breath) * deg);
        // The toes curling under and the fingers a little, tighter with each wave.
        var curl = 0.35f * tension + 0.65f * MathF.Min(1f, wave * 1.4f);
        Turn("j_asi_e_l", Vector3.UnitX, 28f * curl * deg);
        Turn("j_asi_e_r", Vector3.UnitX, 28f * curl * deg);
        foreach (var finger in Fingers)
            if (!holding[finger.EndsWith("_r", StringComparison.Ordinal) ? 1 : 0]) TurnLocal(finger, Vector3.UnitZ, 14f * curl * deg);
        // The hands and feet back where they were, the arms and legs bending to reach them.
        foreach (var (upper, lower, end, at, turn) in hold) ReachLimb(body, upper, lower, end, at, turn);
        SoloClimax.HipsFollow(body, follow);

        // The holes: tight on each wave, let go between, open a little as it eases off.
        var clench = sincePeak >= 0 && sincePeak < ClimaxMath.BodyPeak ? wave : 0f;
        var loose = 0.35f * MathF.Max(0f, 1f - clench * 2f) * tension;
        if (loose > 0.01f) reactions.Clench(actor, loose);
        // A moan with each wave, louder for the stronger ones.
        if (sincePeak >= 0 && run.WaveNext < ClimaxMath.Waves.Length && sincePeak >= ClimaxMath.Waves[run.WaveNext])
        {
            moan(actor, 1.5f + 3f * ClimaxMath.WaveStrength[run.WaveNext]);
            run.WaveNext++;
        }
    }

    /// A limb bent to reach back to where its end was, turned as it was: the middle joint bent to the length needed, in the
    /// plane it already bends in, then the whole limb swung onto the spot.
    internal static void ReachLimb(Body body, string upperName, string lowerName, string endName, Vector3 target, Quaternion endTurn, Vector3 bendHint = default)
    {
        var pose = body.Pose;
        int a = body.Index(upperName), b = body.Index(lowerName), c = body.Index(endName);
        if (a < 0 || b < 0 || c < 0) return;
        if (!body.Read(a, out var pa, out _) || !body.Read(b, out var pb, out _) || !body.Read(c, out var pc, out _)) return;
        var l1 = Vector3.Distance(pa, pb);
        var l2 = Vector3.Distance(pb, pc);
        if (l1 < 1e-4f || l2 < 1e-4f) return;
        var want = Math.Clamp(Vector3.Distance(pa, target), MathF.Abs(l1 - l2) + 1e-3f, l1 + l2 - 1e-3f);
        var normal = Vector3.Cross(pb - pa, pc - pb);
        // A straight arm has no bend plane: the grip's outward elbow way, so it can fold again as the shoulder comes closer.
        if (normal.LengthSquared() <= 1e-10f && bendHint != default)
        {
            normal = Vector3.Cross(bendHint, pc - pa);
            if (normal.LengthSquared() <= 1e-10f) normal = Vector3.Cross(Vector3.UnitY, pc - pa);
        }
        if (normal.LengthSquared() > 1e-10f)
        {
            normal = Vector3.Normalize(normal);
            float Angle(Vector3 end) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(pa - pb), Vector3.Normalize(end - pb)), -1f, 1f));
            var now = Angle(pc);
            var wanted = MathF.Acos(Math.Clamp((l1 * l1 + l2 * l2 - want * want) / (2f * l1 * l2), -1f, 1f));
            var q = Quaternion.CreateFromAxisAngle(normal, wanted - now);
            if (MathF.Abs(Angle(pb + Vector3.Transform(pc - pb, q)) - wanted) > MathF.Abs(Angle(pb + Vector3.Transform(pc - pb, Quaternion.Inverse(q))) - wanted))
                q = Quaternion.Inverse(q);
            Bones.RotateSubtree(pose, body.Subtree(b), pb, q);
        }
        if (!body.Read(c, out pc, out _)) return;
        // Exact: a small-angle cutoff can leave several millimetres of wrist error on a long arm.
        var from = Bones.SafeNormal(pc - pa, Vector3.UnitY);
        var to = Bones.SafeNormal(target - pa, Vector3.UnitY);
        var dot = Vector3.Dot(from, to);
        var swing = dot < -.99999f ? Bones.FromTo(from, to) : Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1 + dot));
        Bones.RotateSubtree(pose, body.Subtree(a), pa, swing);
        if (!body.Read(c, out pc, out var turnNow)) return;
        Bones.RotateSubtree(pose, body.Subtree(c), pc, Quaternion.Normalize(endTurn * Quaternion.Inverse(turnNow)));
    }
}
