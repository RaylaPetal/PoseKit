using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Reactions;

/// <summary>
/// Jiggle during a DPS, both bodies, after the shaft is bent: first the whole body taking the impacts (BodyReact), then
/// each soft part as a weight a few centimetres along its bone pulled after it by a spring; how far the weight trails is
/// the part's movement (a breast's swing, a butt cheek's slide, a thigh's twist), rounded off near its most. Impacts shove
/// every part over four frames. The belly swells instead, on the one entered only, by how deep the shaft is, with a wobble
/// on each impact (and more while full, from stage 6's fill).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Jiggle.cs.</remarks>
public sealed unsafe class Jiggle : IBodyWriter
{
    private enum Kind { Thigh, Breast, Butt }

    /// A soft part: its bone, side (-1 left, 1 right), spring (Hz, damping), how much of the lag is used, how hard an impact
    /// shoves it, how far along the bone the weight hangs (m), its most (degrees, or m for a slide), its twist on an impact
    /// (degrees, taken / given) and that twist's own spring (Hz), its strength (taken / given) and which setting it's under.
    private readonly record struct Spec(string Bone, Kind Kind, int Side, float Hz, float Damp, float Use, float Kick, float Tip, float Most,
        float SpinTaken, float SpinGiven, float SpinHz, float StrengthTaken, float StrengthGiven, int Setting);

    private static readonly Spec[] Specs =
    [
        new("j_asi_a_l", Kind.Thigh, -1, 6f, 0.35f, 1.5f, 1f, 0.25f, 8f, 20f, 15f, 3.5f, 1.2f, 1.2f, ReactionSettings.Thighs),
        new("j_asi_a_r", Kind.Thigh, 1, 6f, 0.35f, 1.5f, 1f, 0.25f, 8f, 20f, 15f, 3.5f, 1.2f, 1.2f, ReactionSettings.Thighs),
        // The game's own breast bones (every body has them); a modded body's extra breast bones hang on them and go along.
        new("j_mune_l", Kind.Breast, -1, 1.6f, 0.22f, 0.55f, 1f, 0.08f, 28f, 8f, 8f, 1.8f, 1.25f, 1.25f, ReactionSettings.Breasts),
        new("j_mune_r", Kind.Breast, 1, 1.6f, 0.22f, 0.55f, 1f, 0.08f, 28f, 8f, 8f, 1.8f, 1.25f, 1.25f, ReactionSettings.Breasts),
        new("iv_shiri_l", Kind.Butt, -1, 2f, 0.35f, 1.5f, 1f, 0.10f, 0.10f, 32f, 20f, 2f, 1f, 0.5f, ReactionSettings.Butt),
        new("iv_shiri_r", Kind.Butt, 1, 2f, 0.35f, 1.5f, 1f, 0.10f, 0.10f, 32f, 20f, 2f, 1f, 0.5f, ReactionSettings.Butt),
    ];

    public const int PartCount = 6;
    private const float RandomShare = 0.3f;
    private const float ButtTilt = 12f;
    private const float BellyMost = 0.2f, BellyTaken = 3f, BellyAcross = 0.3f, BellyHz = 3f, BellyDamp = 0.35f;
    /// Full of it (stage 6): this much wider forward.
    public const float BellyFillMost = 0.22f;

    private readonly BodyReactions reactions;

    public Jiggle(BodyReactions reactions) => this.reactions = reactions;

    /// One impact's shove on every part of a body (S&amp;G's JiggleImpact).
    public static void Shove(BodyReactions.JiggleRun run, ReactionSettings settings, bool taken, Vector3 way, float speed, Quaternion rootTurn, Random random)
    {
        var size = MathF.Min(speed * 1.6f, 2f);
        for (var k = 0; k < Specs.Length; k++)
        {
            var spec = Specs[k];
            var part = run.Parts[k];
            var shove = speed * 1.6f * spec.Kick * (1f + RandomShare * (random.NextSingle() * 2 - 1));
            var dir = taken ? -way : way;
            var off = new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1) * RandomShare;
            var push = (dir + off) * shove;
            // Breasts are bounced: up, spreading a little to their own side, a touch forward. Shoved along the thrust they'd
            // only be pushed along their own length, which doesn't swing them.
            if (spec.Kind == Kind.Breast) push = Vector3.Transform(new Vector3(-spec.Side * 0.25f, 1f, 0.3f) + off, rootTurn) * shove;
            // The twist: thighs outward (left one way, right the other); breasts and butt whichever way it falls.
            var sign = spec.Kind == Kind.Thigh ? (spec.Side < 0 ? -1f : 1f) : (random.Next(2) == 0 ? -1f : 1f);
            var w = 2 * MathF.PI * spec.SpinHz * settings.StyleOf(spec.Setting).Hz;
            var spin = sign * (taken ? spec.SpinTaken : spec.SpinGiven) * MathF.PI / 180 * size * w * (1f + RandomShare * (random.NextSingle() * 2 - 1));
            part.Shove(push, spin);
        }
        var pw = 2 * MathF.PI * BellyHz * settings.StyleOf(ReactionSettings.Belly).Hz;
        for (var j = 0; j < 4; j++) run.PulsePush[(run.PulseHead + j) % 4] += MathF.Min(size, 1.5f) * pw * JiggleSpring.Spread[j];
    }

    public void Write(BodyFrame frame)
    {
        var tests = reactions.Tests;
        var now = reactions.Now;
        if (tests.Active(now) && tests.Belly > 0f)
        {
            var run = reactions.RunOf(tests.Actor, now);
            run.Taken = true;
            run.Depth = MathF.Max(run.Depth, tests.Belly);
        }
        reactions.AfterJiggle();
        if (reactions.Runs.Count == 0) return;
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.05f);
        List<nint>? gone = null;
        foreach (var (actor, run) in reactions.Runs)
        {
            if (now - run.Seen > 3.0)
            {
                (gone ??= []).Add(actor);
                continue;
            }
            var body = frame.BodyOf(actor);
            if (body != null)
                try
                {
                    One(body, run, dt);
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning($"[jiggle] {ex.Message}");
                    (gone ??= []).Add(actor);
                }
            run.Depth = -1f;
        }
        if (gone != null)
            foreach (var who in gone) reactions.Runs.Remove(who);
    }

    private void One(Body body, BodyReactions.JiggleRun run, float dt)
    {
        if (DpsState.CameraPosition(out var camera) && Vector3.Distance(camera, body.RootAt) >= DpsState.BendWithin)
        {
            foreach (var p in run.Parts) p.On = false;
            return;
        }
        BodyReact.Apply(body, run, dt);
        var settings = reactions.SettingsOf(body.Actor);
        var size = body.Size;
        var undo = Quaternion.Inverse(body.RootTurn);
        for (var k = 0; k < Specs.Length; k++)
        {
            var spec = Specs[k];
            var part = run.Parts[k];
            var style = settings.StyleOf(spec.Setting);
            var strength = settings.Jiggle[spec.Setting] * (run.Taken ? spec.StrengthTaken : spec.StrengthGiven) * style.Amp;
            var (push, spinPush) = part.Take();
            if (strength <= 0.001f)
            {
                part.On = false;
                continue;
            }
            var index = body.Index(spec.Bone);
            var bone = Bones.At(body.Pose, index);
            if (bone == null) continue;
            var start = *bone;
            var at = Bones.Translation(start);
            // Which way the part goes off its bone (model): a thigh down to the knee, breasts forward, the butt back.
            Vector3 dir;
            if (spec.Kind == Kind.Thigh)
            {
                var knee = Bones.At(body.Pose, body.Index(spec.Side < 0 ? "j_asi_b_l" : "j_asi_b_r"));
                if (knee == null) continue;
                dir = Bones.SafeNormal(Bones.Translation(*knee) - at, -Vector3.UnitY);
            }
            else dir = spec.Kind == Kind.Breast ? Vector3.UnitZ : -Vector3.UnitZ;
            var dirWorld = body.DirToWorld(dir);
            var tipWorld = body.ToWorld(at) + dirWorld * spec.Tip * size;
            if (!part.On || Vector3.Distance(part.TipWas, tipWorld) > 0.5f || !part.Finite)
            {
                part.Reset(tipWorld);
                continue;
            }
            var w = 2 * MathF.PI * spec.Hz * style.Hz;
            var sw = 2 * MathF.PI * spec.SpinHz * style.Hz;
            var damp = Math.Clamp(spec.Damp * style.Damp, 0.05f, 0.95f);
            part.Step(tipWorld, push, spinPush, w, sw, damp, dt, spec.Tip * size * 3f);
            // The lag as the part's own movement (model), rounded off near its most, then as big as its strength.
            var lag = Vector3.Transform(part.Lag, undo) / size * spec.Use;
            var spinMost = MathF.Max(spec.SpinTaken, spec.SpinGiven) * 1.5f * MathF.PI / 180;
            var spin = spinMost * MathF.Tanh(part.Spin / spinMost) * strength;
            var turn = Bones.Rotation(start);
            var startTurn = turn;
            var moved = at;
            if (spec.Kind == Kind.Butt)
            {
                var slide = ReactionMath.SoftLimit(lag, spec.Most) * strength;
                moved = at + slide;
                var axis = Vector3.Cross(dir, slide);
                if (axis.LengthSquared() > 1e-10f)
                    turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), slide.Length() / spec.Most * ButtTilt * MathF.PI / 180) * turn);
            }
            else if (spec.Kind == Kind.Breast)
            {
                // Tipped toward the weight: how far it's off sideways against how far along the bone it hangs.
                var side = lag - dir * Vector3.Dot(lag, dir);
                var off = side.Length();
                var axis = Vector3.Cross(dir, side);
                if (off > 1e-6f && axis.LengthSquared() > 1e-12f)
                {
                    var most = spec.Most * MathF.PI / 180;
                    var angle = most * MathF.Tanh(MathF.Atan2(off, spec.Tip) / most) * strength;
                    turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle) * turn);
                }
            }
            if (MathF.Abs(spin) > 1e-5f) turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(dir, spin) * turn);
            if (!float.IsFinite(turn.W + turn.X + moved.X + moved.Y + moved.Z)) continue;
            *bone = Bones.Make(moved, turn, Bones.Scale(start));
            // Only the bone itself: what hangs on a thigh (knee, calf, foot) stays where the animation has it; what hangs on
            // a breast is carried along, turned round it.
            if (spec.Kind != Kind.Breast) continue;
            var carry = Quaternion.Normalize(turn * Quaternion.Inverse(startTurn));
            foreach (var c in body.Subtree(index))
            {
                if (c == index) continue;
                var child = Bones.At(body.Pose, c);
                if (child == null) continue;
                var childStart = *child;
                var childAt = at + Vector3.Transform(Bones.Translation(childStart) - at, carry);
                var childTurn = Quaternion.Normalize(carry * Bones.Rotation(childStart));
                if (!float.IsFinite(childAt.X + childAt.Y + childAt.Z + childTurn.W)) continue;
                *child = Bones.Make(childAt, childTurn, Bones.Scale(childStart));
            }
        }
        var bellySetting = settings.Jiggle[ReactionSettings.Belly];
        if (reactions.Tests.Active(reactions.Now) && reactions.Tests.Actor == body.Actor && reactions.Tests.Belly > 0f && bellySetting <= 0.001f)
            bellySetting = 3f; // A test shows the belly even with it off: S&G's own default strength.
        Belly(body, run, settings, bellySetting, dt);
    }

    /// The belly: the lower spine bone made wider, forward and 60% of that to the sides, none along it. Only what's weighted
    /// to that bone swells; the chest and all above stay where they were.
    /// This screen's own size for a full belly, over S&amp;G's (the fluid settings).
    public static float BellyFillSize = 1f;

    private static void Belly(Body body, BodyReactions.JiggleRun run, ReactionSettings settings, float setting, float dt)
    {
        var pulse = run.PulsePush[run.PulseHead];
        run.PulsePush[run.PulseHead] = 0f;
        run.PulseHead = (run.PulseHead + 1) % 4;
        // Deep: swells quickly going in, held while in, goes down more slowly coming out; never below normal.
        var depth = run.Depth >= 0f ? run.Depth : 0f;
        var rate = depth > run.Swell ? 10f : 4f;
        run.Swell += (depth - run.Swell) * (1 - MathF.Exp(-dt * rate));
        run.PulseSpeed += pulse;
        var style = settings.StyleOf(ReactionSettings.Belly);
        var w = 2 * MathF.PI * BellyHz * style.Hz;
        run.PulseSpeed += (-w * w * run.Pulse - 2 * Math.Clamp(BellyDamp * style.Damp, 0.05f, 0.95f) * w * run.PulseSpeed) * dt;
        run.Pulse += run.PulseSpeed * dt;
        if (!float.IsFinite(run.Pulse + run.PulseSpeed + run.Swell)) run.Pulse = run.PulseSpeed = run.Swell = 0f;
        // Only the one being entered: nothing's inside the giver to swell them.
        var amount = 0f;
        if (setting > 0.001f && run.Taken) amount = MathF.Max(run.Swell + run.Pulse * 0.25f, 0f) * BellyTaken * BellyMost * setting;
        if (!float.IsFinite(amount)) amount = 0f;
        // Forward as far as it's set; to the sides never past what 300% gives.
        var across = MathF.Min(amount * 0.6f, BellyAcross);
        var fill = Math.Clamp(run.Fill, 0f, 1f);
        if (fill > 0f)
        {
            amount += fill * BellyFillMost * BellyFillSize * (1f + run.Pulse * 0.1f);
            across += fill * BellyFillMost * BellyFillSize * 0.45f;
        }
        if (amount < 1e-4f || !float.IsFinite(amount)) return;
        amount = MathF.Min(amount, 6f);
        var pose = body.Pose;
        int spine = body.Index("j_sebo_a"), next = body.Index("j_sebo_b");
        var bone = Bones.At(pose, spine);
        if (bone == null || Bones.At(pose, next) == null) return;
        var start = *bone;
        // Which of the bone's own axes is forward and which runs up the spine, as the skeleton rests (lying back or bent
        // over, the belly is still the same side of the bone); the third is across.
        var rest = Bones.ReferenceModel(pose, spine);
        var restAbove = Bones.ReferenceModel(pose, next);
        var back = Quaternion.Inverse(Bones.Rotation(rest));
        var forward = Vector3.Abs(Vector3.Transform(Vector3.UnitZ, back));
        var up = Vector3.Abs(Vector3.Transform(Bones.SafeNormal(Bones.Translation(restAbove) - Bones.Translation(rest), Vector3.UnitY), back));
        var f = forward.X >= forward.Y && forward.X >= forward.Z ? 0 : forward.Y >= forward.Z ? 1 : 2;
        var u = up.X >= up.Y && up.X >= up.Z ? 0 : up.Y >= up.Z ? 1 : 2;
        if (f == u) return;
        var grow = new[] { 1f + across, 1f + across, 1f + across };
        grow[f] = 1f + amount;
        grow[u] = 1f;
        var scale = Bones.Scale(start) * new Vector3(grow[0], grow[1], grow[2]);
        *bone = Bones.Make(Bones.Translation(start), Bones.Rotation(start), scale);
    }
}
