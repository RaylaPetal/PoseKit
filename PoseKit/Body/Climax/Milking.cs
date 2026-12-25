using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using PoseKit.Body.Dps;
using PoseKit.Body.Fluids;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Climax;

/// <summary>
/// Milking: hands on the breasts playing with them as S&amp;G's Grab Tits does (squeezed, rolled round, pulled out, lifted and
/// let bounce, or each in turn), squeezed a little more on the milk's own beat as its Milk key does, and milk out of each
/// breast a hand is on. The hands are two helping hands of <see cref="DpsHands"/> laid on the breasts' skin; the breasts
/// move on S&amp;G's bone springs and the hands go with the skin. In an emote or a DPS the arms stay as they are, the breasts
/// are only pressed a little and both give milk. Events: <c>ms 0|1 [mode speed]</c> (the sender on themselves),
/// <c>mo 0|1 [mode speed]</c> (the sender on whoever receives it).
/// </summary>
/// <remarks>The motions, the pull's rules and the spring are adapted from Slappy &amp; Grabby (GPL-3.0, see
/// THIRD-PARTY-NOTICES.md): GrabTits.cs, MilkKey.cs and Physics.cs (GrabRules.GrabTargets, BoneSpring, the breast zone),
/// numbers unchanged. The bar's buttons and the events are PoseKit's own.</remarks>
public sealed unsafe class Milking : IBodyWriter
{
    private const float Reach = 0.85f, TooFar = 1.6f, EaseIn = 0.5f;

    public static readonly string[] ModeNames = ["Each in turn", "Squeeze", "Roll", "Pull", "Bounce"];

    // S&G's breast zone: spring (Hz, damping), how far a grab drags it (m) and tilts it (degrees), how much of a pull moves
    // and tilts it, its squash while held, its radius, its own share of the pull limit.
    private const float ZoneHz = 1.9f, ZoneDamp = 0.2f, MaxPull = 0.07f, MaxAngle = 30f, MoveShare = 0.45f, TiltShare = 1f, ZoneSqueeze = 0.03f,
        ZoneRadius = 0.085f, ZonePullLimit = 0.5f;
    // Grab Tits asks 2.3 times the pull (a grab gives a breast only about 0.43 of it) at three times the pull limit; the
    // springs run at S&G's bounce of 1 times 1.5; the Milk key squeezes this much harder at the most.
    private const float PullAsked = 2.3f, PullStrength = 3f, Softness = 1.5f, MilkSqueeze = 0.6f;
    private const double MotionFor = 5.5, MotionBlend = 0.7, ModeBlend = 0.6;

    /// S&amp;G's BoneSpring: a place, a turn (axis times angle) and a size, each pulled to its target and slowed.
    private sealed class Spring
    {
        public Vector3 Offset, Velocity, Turn, Spin, OffsetTarget, TurnTarget;
        public float Bulge, BulgeSpeed, BulgeTarget;

        public bool Resting => Offset.LengthSquared() < 1e-8f && Velocity.LengthSquared() < 1e-6f && Turn.LengthSquared() < 1e-7f &&
            Spin.LengthSquared() < 1e-5f && MathF.Abs(Bulge) < 1e-4f && MathF.Abs(BulgeSpeed) < 1e-3f;

        public void Step(float dt)
        {
            var w = 2 * MathF.PI * ZoneHz * Softness;
            var c = 2 * ZoneDamp * w;
            // The squeeze: its own quicker spring, near enough not bouncing.
            var bw = w * 2.5f;
            var bc = 2 * MathF.Max(ZoneDamp, 0.8f) * bw;
            var steps = Math.Clamp((int)MathF.Ceiling(dt / (1f / 240)), 1, 16);
            var h = dt / steps;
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
            Offset = Limit(Offset, MaxPull * 1.6f);
            Turn = Limit(Turn, MaxAngle * MathF.PI / 180 * 1.6f);
            Bulge = Math.Clamp(Bulge, -0.25f, 0.35f);
            if (!float.IsFinite(Offset.X + Offset.Y + Offset.Z + Turn.X + Turn.Y + Turn.Z + Bulge))
            {
                Offset = Velocity = Turn = Spin = Vector3.Zero;
                Bulge = BulgeSpeed = 0;
            }
        }
    }

    private sealed class Run
    {
        /// Whose breasts, whose hands (the same for one's own).
        public nint On, By;
        public float T, W, EndedFor;
        public bool Still, Ending;
        // What the hands do (ModeNames) and how fast, the one before a change and when it changed, the motions' own clock.
        public int Mode, ModeWas;
        public float Speed = 1f;
        public double ModeAt = -10, Clock;
        public string Sent = "";
        // The breasts a hand is really on (1 the left, 2 the right), as the hands said last, and when.
        public int Held;
        public long HeldAt;
        public readonly Spring[] Springs = [new(), new()];
        // A watched body's (seen-by-others): whose state it is, and whether it's their own breasts (false: the one
        // they are with).
        public nint Owner;
        public bool OwnBreasts;
    }

    private readonly Configuration config;
    private readonly DpsState state;
    private readonly DpsSessions dps;
    private readonly Func<Fluids.Fluids> fluids;
    private readonly BodySync sync;
    // At most one each way: mine on me, mine on the partner, the partner's on themselves, the partner's on me.
    // The rest: watched pairs' (seen-by-others).
    private readonly Run?[] runs = new Run?[DpsHands.MilkSlots];
    private readonly Dictionary<nint, int> milked = new();
    private long last;

    public Milking(Configuration config, DpsState state, DpsSessions dps, Func<Fluids.Fluids> fluids, BodySync sync)
    {
        this.config = config;
        this.state = state;
        this.dps = dps;
        this.fluids = fluids;
        this.sync = sync;
        sync.OnEvent("ms", args => Partner(2, args));
        sync.OnEvent("mo", args => Partner(3, args));
        // For those watching (seen-by-others): this player's two while they last, with what the hands do.
        sync.AddSharedState("ms", () => Shared(0), (who, with, value) => Watched(who, who, true, value));
        sync.AddSharedState("mo", () => Shared(1), (who, with, value) => Watched(who, with, false, value));
    }

    private static nint Me => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    private bool On(int which) => runs[which] is { Ending: false };

    /// This player is milking themselves; their partner.
    public bool SelfOn => On(0);
    public bool PartnerOn => On(1);

    /// Milking the partner is offered: paired, with them here.
    public bool PartnerOffered => dps.PartnerActor is var p && p != 0 && DpsState.Alive(p) && !BodyRegistry.DrawnLalafell(p);

    /// This player's own hands on their own breasts, on and off.
    public void ToggleSelf()
    {
        var me = Me;
        if (me == 0 || !fluids().MilkOffered) return;
        if (On(0)) Stop(0);
        else Start(0, me, me);
        Send(0);
    }

    /// This player's hands on the partner's breasts, on and off.
    public void TogglePartner()
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || !fluids().MilkOffered) return;
        if (On(1)) Stop(1);
        else
        {
            if (!PartnerOffered) return;
            if (!PoseTaken(me) && Body.ForReading(partner) is { } theirs && Body.ForReading(me) is { } mine && mine.Read("j_sebo_c", out var chest, out _) &&
                BodySpots.Breasts(theirs, out var left, out var right, out _) &&
                Vector3.Distance(theirs.ToWorld((left + right) * 0.5f), mine.ToWorld(chest)) > Reach * mine.Size)
            {
                Plugin.ChatGui.Print("[PoseKit] Can't reach their breasts from here. Stand closer and try again.");
                return;
            }
            Start(1, partner, me);
        }
        Send(1);
    }

    /// Tells the partner about one of this player's two: on or off, and what the hands do.
    private void Send(int which)
    {
        var r = runs[which];
        var on = r is { Ending: false };
        var text = on ? FormattableString.Invariant($"1 {r!.Mode} {r.Speed:0.##}") : "0";
        if (r != null) r.Sent = text;
        sync.SendEvent(which == 0 ? "ms" : "mo", text.Split(' '));
    }

    private void Partner(int which, string[] args)
    {
        var me = Me;
        var partner = dps.PartnerActor;
        if (me == 0 || partner == 0 || args.Length < 1) return;
        if (args[0] != "1")
        {
            Stop(which);
            return;
        }
        if (!On(which)) Start(which, which == 2 ? partner : me, partner);
        if (runs[which] is not { } r) return;
        var mode = args.Length > 1 && int.TryParse(args[1], out var m) ? Math.Clamp(m, 0, ModeNames.Length - 1) : 0;
        var speed = args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && float.IsFinite(s) ? Math.Clamp(s, 0.25f, 3f) : 1f;
        SetMode(r, mode, speed);
    }

    private string? Shared(int which) => runs[which] is { Ending: false } r && !sync.IsWatched(r.On) ? FormattableString.Invariant($"{r.Mode},{r.Speed:0.##}") : null;

    /// A watched body's milking as their state has it now (null: over): their own breasts, or those of the one they
    /// are with.
    private void Watched(nint who, nint on, bool ownBreasts, string? value)
    {
        var slot = -1;
        for (var k = 4; k < runs.Length; k++)
            if (runs[k] is { Ending: false } had && had.Owner == who && had.OwnBreasts == ownBreasts) slot = k;
        var parts = value?.Split(',');
        if (parts == null || on == 0 || !sync.IsWatched(on) || !DpsState.Alive(who) || !DpsState.Alive(on))
        {
            if (slot >= 0) Stop(slot);
            return;
        }
        if (slot < 0)
        {
            for (var k = 4; slot < 0 && k < runs.Length; k++)
                if (runs[k] == null) slot = k;
            if (slot < 0) return;
            Start(slot, on, who);
            if (runs[slot] is not { } made) return;
            (made.Owner, made.OwnBreasts) = (who, ownBreasts);
        }
        if (runs[slot] is not { } r) return;
        var mode = parts.Length > 0 && int.TryParse(parts[0], out var m) ? Math.Clamp(m, 0, ModeNames.Length - 1) : 0;
        var speed = parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && float.IsFinite(s) ? Math.Clamp(s, 0.25f, 3f) : 1f;
        SetMode(r, mode, speed);
    }

    private static void SetMode(Run r, int mode, float speed)
    {
        r.Speed = speed;
        if (mode == r.Mode) return;
        r.ModeWas = r.Mode;
        r.ModeAt = r.Clock;
        r.Mode = mode;
    }

    private void Start(int which, nint on, nint by)
    {
        if (BodyRegistry.DrawnLalafell(on) || BodyRegistry.DrawnLalafell(by)) return;
        var r = new Run { On = on, By = by, Still = PoseTaken(by) };
        if (which < 2)
        {
            r.Mode = Math.Clamp(config.GrabTitsMode, 0, ModeNames.Length - 1);
            r.Speed = Math.Clamp(config.GrabTitsSpeed, 0.25f, 3f);
        }
        runs[which] = r;
    }

    private void Stop(int which)
    {
        if (runs[which] is { Ending: false } r) r.Ending = true;
    }

    /// In an emote or a sitting pose, or with a hand, the mouth or the breasts in a DPS: the arms aren't this feature's.
    private bool PoseTaken(nint actor)
    {
        if (!state.NoAnimation(actor)) return true;
        foreach (var link in state.Links)
            if (link.Receiver == actor && (BodySpots.IsHand(link.Spot) || link.Spot == Spot.Breasts)) return true;
        return false;
    }

    /// How hard the milk's own squeeze is now (0 to 1): the hand's beat.
    private static float Pulse(Run r) => r.Ending ? 0f : FluidMath.MilkStrength(r.T, true);

    /// For the helping hands: who milks whom and how far the fingers close now (0 to 1), each of the four that can be.
    public (nint By, nint On, float Squeeze, float Weight)? Helping(int k)
    {
        if (k < 0 || k >= runs.Length || runs[k] is not { Still: false, Ending: false } r) return null;
        var grab = MathF.Max(Now(r, 0, Vector3.UnitZ).Squeeze, Now(r, 1, Vector3.UnitZ).Squeeze);
        return (r.By, r.On, Math.Clamp(grab / 2f * 0.6f + Pulse(r) * 0.4f, 0f, 1f), r.W);
    }

    /// From the helping hands, every frame they're posed: the breasts those hands are really on (1 the left, 2 the right).
    public void Held(int k, int sides)
    {
        if (k < 0 || k >= runs.Length || runs[k] is not { } r) return;
        r.Held = sides & 3;
        r.HeldAt = Environment.TickCount64;
    }

    /// Framework thread: each one a frame on; ended by itself when someone's gone, they've walked apart, or fluids are off.
    public void Tick(BodyPipeline pipeline)
    {
        var ticks = Environment.TickCount64;
        var dt = Math.Clamp((ticks - last) / 1000f, 0f, 0.1f);
        last = ticks;
        var partner = dps.PartnerActor;
        Span<(nint On, int Sides)> want = stackalloc (nint, int)[runs.Length];
        var wants = 0;
        for (var k = 0; k < runs.Length; k++)
        {
            if (runs[k] is not { } r) continue;
            var gone = !DpsState.Alive(r.On) || !DpsState.Alive(r.By) || !fluids().MilkOffered || (k is > 0 and < 4 && (partner == 0 || (r.On != partner && r.By != partner)))
                       || (k >= 4 && (!sync.IsWatched(r.On) || !sync.IsWatched(r.By)));
            if (!gone && r.On != r.By && Body.ForReading(r.On) is { } a && Body.ForReading(r.By) is { } b && Vector3.Distance(a.RootAt, b.RootAt) > TooFar * a.Size) gone = true;
            if (gone && !r.Ending)
            {
                r.Ending = true;
                if (k < 2) Send(k);
            }
            // This player's own: what the hands do as it's set now, and the partner told of a change.
            if (k < 2 && !r.Ending)
            {
                SetMode(r, Math.Clamp(config.GrabTitsMode, 0, ModeNames.Length - 1), Math.Clamp(config.GrabTitsSpeed, 0.25f, 3f));
                if (r.Sent != FormattableString.Invariant($"1 {r.Mode} {r.Speed:0.##}")) Send(k);
            }
            r.T += dt;
            r.Clock += dt * r.Speed;
            r.W = Math.Clamp(r.W + (r.Ending ? -dt : dt) / EaseIn, 0f, 1f);
            if (r.Ending && r.W <= 0f)
            {
                // Let go of: the breasts wobble back before it's over.
                r.EndedFor += dt;
                if (r.EndedFor > 2.5f || (r.Springs[0].Resting && r.Springs[1].Resting))
                {
                    runs[k] = null;
                    continue;
                }
            }
            if (!r.Ending)
            {
                // Milk out of the breasts a hand is on; with the arms left to an animation, both.
                var sides = r.Still ? 3 : ticks - r.HeldAt < 300 ? r.Held : 0;
                var at = -1;
                for (var i = 0; i < wants; i++)
                    if (want[i].On == r.On) at = i;
                if (at < 0) want[wants++] = (r.On, sides);
                else want[at].Sides |= sides;
            }
            if (DpsState.Alive(r.On)) pipeline.Want(r.On);
            if (DpsState.Alive(r.By)) pipeline.Want(r.By);
        }
        // Each screen tells its own fluids, for both.
        for (var i = 0; i < wants; i++)
        {
            if (milked.TryGetValue(want[i].On, out var was) && was == want[i].Sides) continue;
            milked[want[i].On] = want[i].Sides;
            fluids().MilkWhile(want[i].On, want[i].Sides != 0, want[i].Sides == 0 ? 3 : want[i].Sides);
        }
        if (milked.Count == 0) return;
        List<nint>? over = null;
        foreach (var on in milked.Keys)
        {
            var still = false;
            for (var i = 0; i < wants; i++) still |= want[i].On == on;
            if (!still) (over ??= []).Add(on);
        }
        if (over == null) return;
        foreach (var on in over)
        {
            if (milked[on] != 0) fluids().MilkWhile(on, false);
            milked.Remove(on);
        }
    }

    public void Write(BodyFrame frame)
    {
        var dt = Math.Clamp(frame.Dt, 0f, 0.05f);
        foreach (var r in runs)
        {
            if (r == null || frame.BodyOf(r.On) is not { } body) continue;
            var w = r.W * r.W * (3f - 2f * r.W);
            var pulse = Pulse(r);
            var held = !r.Ending && Environment.TickCount64 - r.HeldAt < 300 ? r.Held : 0;
            for (var breast = 0; breast < 2; breast++)
            {
                var spring = r.Springs[breast];
                var index = body.Index(breast == 0 ? "j_mune_l" : "j_mune_r");
                if (!body.Read(index, out var at, out var turn)) continue;
                var mirror = breast == 0 ? 1f : -1f;
                spring.OffsetTarget = spring.TurnTarget = Vector3.Zero;
                spring.BulgeTarget = 0f;
                if (r.Still)
                {
                    // The arms are an animation's: each breast pressed in toward the other and a little up with the beat.
                    spring.OffsetTarget = new Vector3(-mirror * 0.014f, 0.006f, 0f) * (pulse * w);
                    spring.BulgeTarget = -ZoneSqueeze * MilkSqueeze * pulse * w;
                }
                else if ((held & (1 << breast)) != 0)
                {
                    var outward = Bones.SafeNormal(Vector3.Transform(BodySpots.BreastFront(breast), turn), Vector3.UnitZ);
                    var (pull, squeeze) = Now(r, breast, outward);
                    var (offset, tilt) = GrabTargets(pull * PullAsked, outward);
                    spring.OffsetTarget = offset * w;
                    spring.TurnTarget = tilt * w;
                    // The grab's own squeeze, and a little more with each of the milk's.
                    spring.BulgeTarget = (-ZoneSqueeze * squeeze - ZoneSqueeze * MilkSqueeze * pulse) * w;
                }
                if (dt > 0) spring.Step(dt);
                if (spring.Resting && spring.OffsetTarget == Vector3.Zero && spring.BulgeTarget == 0f) continue;
                Apply(body, index, breast, at, spring);
            }
        }
    }

    /// The breast's bone and what hangs on it moved, turned and sized round the bone's own place (S&amp;G's Moved).
    private static void Apply(Body body, int index, int breast, Vector3 pivot, Spring spring)
    {
        var pose = body.Pose;
        var turn = ReactionMath.TurnOf(spring.Turn);
        var grow = 1 + spring.Bulge;
        var tree = body.Subtree(index);
        void Move(int i)
        {
            var bone = Bones.At(pose, i);
            if (bone == null) return;
            var moved = Bones.Turned(*bone, pivot, turn, grow);
            var to = Bones.Translation(moved) + spring.Offset;
            if (!float.IsFinite(to.X + to.Y + to.Z)) return;
            *bone = Bones.Make(to, Bones.Rotation(moved), Bones.Scale(moved));
        }
        foreach (var i in tree) Move(i);
        // S&G's carried bones, where a body has them elsewhere than under the breast's own.
        var s = breast == 0 ? "l" : "r";
        foreach (var name in (ReadOnlySpan<string>)[$"iv_c_mune_{s}", $"iv_kyokin_phys_{s}"])
            if (body.Index(name) is var extra and >= 0 && Array.IndexOf(tree, extra) < 0)
                foreach (var i in body.Subtree(extra)) Move(i);
    }

    /// S&amp;G's GrabRules.GrabTargets for a breast: where a pull (model space) takes the bone, soft-limited, and the tilt
    /// that leans its outside toward the pull.
    private static (Vector3 Offset, Vector3 Turn) GrabTargets(Vector3 pull, Vector3 outward)
    {
        var strength = PullStrength * ZonePullLimit;
        var offset = SoftLimit(pull * MoveShare, MaxPull * strength);
        var lever = MathF.Max(0.05f, ZoneRadius);
        var tilt = Vector3.Cross(outward, pull) / lever * TiltShare;
        return (offset, SoftLimit(tilt, MaxAngle * MathF.PI / 180 * strength));
    }

    private static Vector3 Limit(Vector3 v, float max)
    {
        var length = v.Length();
        return length > max && length > 0 ? v * (max / length) : v;
    }

    private static Vector3 SoftLimit(Vector3 v, float max)
    {
        var length = v.Length();
        if (length < 1e-6f || max <= 0) return Vector3.Zero;
        return v * (max * MathF.Tanh(length / max) / length);
    }

    /// The pull and squeeze now, in the mode picked; just changed, eased over from the one before.
    private static (Vector3 Pull, float Squeeze) Now(Run r, int breast, Vector3 outward)
    {
        var wanted = InMode(r.Mode, r.Clock, breast, outward);
        var since = r.Clock - r.ModeAt;
        if (since >= ModeBlend) return wanted;
        var was = InMode(r.ModeWas, r.Clock, breast, outward);
        var k = Bones.SmoothStep((float)Math.Clamp(since / ModeBlend, 0, 1));
        return (Vector3.Lerp(was.Pull, wanted.Pull, k), was.Squeeze + (wanted.Squeeze - was.Squeeze) * k);
    }

    private static (Vector3 Pull, float Squeeze) InMode(int mode, double t, int breast, Vector3 outward) =>
        mode == 0 ? Cycle(t, breast, outward) : One(mode - 1, t, breast, outward);

    /// The motions in turn, each one whole squeeze long, eased into the next over its last part.
    private static (Vector3 Pull, float Squeeze) Cycle(double t, int breast, Vector3 outward)
    {
        var index = (int)(t / MotionFor);
        var into = t - index * MotionFor;
        var now = One(index % 4, into, breast, outward);
        if (into < MotionFor - MotionBlend) return now;
        var next = One((index + 1) % 4, into - MotionFor, breast, outward);
        var k = Bones.SmoothStep((float)((into - (MotionFor - MotionBlend)) / MotionBlend));
        return (Vector3.Lerp(now.Pull, next.Pull, k), now.Squeeze + (next.Squeeze - now.Squeeze) * k);
    }

    /// One motion's pull on a breast (m, model space) and how hard it's squeezed (1: a grab's) this far in.
    private static (Vector3 Pull, float Squeeze) One(int motion, double t, int breast, Vector3 outward)
    {
        // The left one's +X is away from the other.
        var mirror = breast == 0 ? 1f : -1f;
        var tau = 2 * Math.PI;
        switch (motion)
        {
            case 0:
            {
                // Squeezed: slowly in, held and moved about a little meanwhile, let back, a rest.
                const double period = 5.5;
                var u = ((t % period) + period) % period;
                var held = u < 1.1 ? Bones.SmoothStep((float)(u / 1.1)) : u < 3.6 ? 1f : u < 4.7 ? 1f - Bones.SmoothStep((float)((u - 3.6) / 1.1)) : 0f;
                var about = new Vector3(mirror * (float)Math.Cos(u * tau * 0.45), (float)Math.Sin(u * tau * 0.45), 0) * 0.0035f * held;
                return (-outward * 0.007f * held + new Vector3(-mirror * 0.006f * held, 0, 0) + about, 0.5f + 1.5f * held);
            }
            case 1:
            {
                // Rolled round: each in circles, the two opposite ways.
                var a = t * tau * 0.9;
                return (new Vector3(mirror * 0.016f * (float)Math.Cos(a), 0.016f * (float)Math.Sin(a), 0) + outward * 0.003f, 1.0f);
            }
            case 2:
            {
                // Pulled: straight out the way it faces and let back, one, then the other.
                var pull = Bones.SmoothStep(0.5f - 0.5f * (float)Math.Cos(t * tau * 0.5 + (breast == 0 ? 0 : Math.PI)));
                return (outward * 0.04f * pull, 0.9f + 0.5f * pull);
            }
            default:
            {
                // Lifted and let bounce.
                var lift = (float)Math.Sin(t * tau * 1.4);
                return (new Vector3(0, 0.018f * lift, 0) + outward * 0.004f * MathF.Abs(lift), 0.7f);
            }
        }
    }
}
