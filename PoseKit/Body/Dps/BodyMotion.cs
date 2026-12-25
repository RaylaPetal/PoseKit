using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// PoseKit's own: the rest of the body in the quick actions. S&amp;G moves the arm alone, so a slap was one arm flicking
/// out of a statue and a hug two arms on a standing pose. Here the slapper winds the shoulder back, swings the upper body
/// through and settles; whoever is slapped rocks with the hit and springs back; two who hug tip their heads past each
/// other and sway together. It writes before the hands, so every arm is still solved from where the body ended up.
/// Bone thread; only springs and clocks are kept, never bones.
/// </summary>
public sealed unsafe class BodyMotion : IBodyWriter
{
    private const float Deg = MathF.PI / 180f;
    // The slapper: shoulder back in the wind-up, through on the swing, then eased out.
    private const float WindTwist = 13f, ThroughTwist = 17f, WindLean = 3f, ThroughLean = 6f, Settle = 4.5f, SwingOver = 1.3f;
    private const float OtherArm = 11f, HeadKeeps = 0.6f, InAnimation = 0.4f;
    // The slapped: a damped spring along the hit.
    private const float FlinchHz = 2.4f, FlinchDamp = 0.42f, FlinchKick = 9f, FlinchTurn = 4.5f, FlinchMost = 1.8f, FlinchHead = 0.7f;
    // A hug: heads past each other, a slow sway shared by the two.
    private const float HugTilt = 11f, HugTurn = 14f, HugSway = 1.3f, HugSwayHz = 0.2f, HugBreath = 1.1f, HugEase = 2.2f;

    private sealed class SwingState
    {
        public nint By;
        public int Side; // 0 left, 1 right, -1 both
        public float T;
    }

    private sealed class Flinch
    {
        public Vector3 Way = Vector3.UnitZ;
        public bool Low;
        public float X, V;
    }

    private sealed class HugState
    {
        public nint With;
        public float W;
        public bool Seen;
    }

    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly DpsHands hands;
    private readonly List<SwingState> swings = [];
    private readonly Dictionary<nint, Flinch> flinches = [];
    private readonly Dictionary<nint, HugState> hugs = [];
    private double clock;

    public BodyMotion(Configuration config, DpsState dps, DpsHands hands)
    {
        this.config = config;
        this.dps = dps;
        this.hands = hands;
    }

    /// A slap by hand begins (the bone thread): who swings, and which hand (-1: both).
    public void Swung(nint by, int side)
    {
        swings.RemoveAll(s => s.By == by);
        if (swings.Count < 8) swings.Add(new SwingState { By = by, Side = side });
    }

    /// A slap landed (the bone thread): on whom, the way it pushed (their model space), below the waist or not, how hard.
    public void Struck(nint on, Vector3 into, bool low, float strength)
    {
        if (!flinches.TryGetValue(on, out var f))
        {
            if (flinches.Count > 16) flinches.Clear();
            flinches[on] = f = new Flinch();
        }
        var flat = new Vector3(into.X, 0f, into.Z);
        if (flat.LengthSquared() > 1e-6f) f.Way = Vector3.Normalize(flat);
        f.Low = low;
        f.V += FlinchKick * Math.Clamp(strength, 0.1f, 2.5f);
    }

    /// Someone is still swinging or giving with a slap; and who, added to the list (the slaps ask for their bodies).
    public bool Moving => swings.Count > 0 || flinches.Count > 0;

    public void Bodies(List<nint> list)
    {
        foreach (var s in swings) list.Add(s.By);
        foreach (var actor in flinches.Keys) list.Add(actor);
    }

    public void Write(BodyFrame frame)
    {
        var dt = Math.Clamp(frame.Dt, 0f, 0.05f);
        clock += dt;
        if (!config.HandsBodyMotion)
        {
            swings.Clear();
            flinches.Clear();
            hugs.Clear();
            return;
        }
        Slappers(frame, dt);
        Slapped(frame, dt);
        Huggers(frame, dt);
    }

    private void Slappers(BodyFrame frame, float dt)
    {
        for (var i = swings.Count - 1; i >= 0; i--)
        {
            var s = swings[i];
            s.T += dt;
            if (s.T > SwingOver || !DpsState.Alive(s.By))
            {
                swings.RemoveAt(i);
                continue;
            }
            if (frame.BodyOf(s.By) is not { } body) continue;
            float wind = Slaps.Slaps.WindTime, swing = Slaps.Slaps.SwingTime;
            float twist, lean;
            if (s.T < wind)
            {
                var a = Bones.SmoothStep(s.T / wind);
                (twist, lean) = (-WindTwist * a, -WindLean * a);
            }
            else if (s.T < wind + swing)
            {
                var b = (s.T - wind) / swing;
                b *= b;
                (twist, lean) = (-WindTwist + (WindTwist + ThroughTwist) * b, -WindLean + (WindLean + ThroughLean) * b);
            }
            else
            {
                // Carried through the hit, then back: a little past upright on the way, as a body does.
                var after = s.T - wind - swing;
                var e = MathF.Exp(-after * Settle) * MathF.Cos(after * 5.5f);
                (twist, lean) = (ThroughTwist * e, ThroughLean * e);
            }
            var share = dps.NoAnimation(s.By) ? 1f : InAnimation;
            // Model space: X the body's left, Y up, Z forward. + about Y brings the right shoulder forward.
            var way = s.Side < 0 ? 0f : s.Side == 1 ? 1f : -1f;
            var turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, twist * way * share * Deg) *
                                            Quaternion.CreateFromAxisAngle(Vector3.UnitX, lean * (s.Side < 0 ? 1.6f : 1f) * share * Deg));
            Back(body, turn);
            // The eyes stay on what is slapped: the head gives most of the turn back.
            if (body.Index("j_kubi") is var neck and >= 0 && body.Read(neck, out var neckAt, out _))
                Turn(body, neck, neckAt, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -twist * way * share * HeadKeeps * Deg));
            // The other arm goes the other way, as arms do.
            if (s.Side >= 0 && body.Index(s.Side == 1 ? "j_ude_a_l" : "j_ude_a_r") is var other and >= 0 && body.Read(other, out var otherAt, out _))
                Turn(body, other, otherAt, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -twist / ThroughTwist * OtherArm * share * Deg));
        }
    }

    private void Slapped(BodyFrame frame, float dt)
    {
        if (flinches.Count == 0) return;
        List<nint>? done = null;
        var w = 2f * MathF.PI * FlinchHz;
        foreach (var (actor, f) in flinches)
        {
            // In small steps: a long frame must not blow the spring up.
            for (var left = dt; left > 0f; left -= 0.008f)
            {
                var h = MathF.Min(left, 0.008f);
                f.V += (-w * w * f.X - 2f * FlinchDamp * w * f.V) * h;
                f.X += f.V * h;
            }
            if ((MathF.Abs(f.X) < 0.002f && MathF.Abs(f.V) < 0.02f) || !DpsState.Alive(actor))
            {
                (done ??= []).Add(actor);
                continue;
            }
            if (frame.BodyOf(actor) is not { } body) continue;
            var x = Math.Clamp(f.X, -FlinchMost, FlinchMost) * (dps.NoAnimation(actor) ? 1f : InAnimation);
            // Tipping the top of the body the way of the hit is a turn about (up x way).
            var axis = Bones.SafeNormal(Vector3.Cross(Vector3.UnitY, f.Way), Vector3.UnitX);
            // Hit below the waist, the hips are what is pushed: the upper body is left behind and the head tips back.
            var angle = x * FlinchTurn * Deg * (f.Low ? -0.6f : 1f);
            Back(body, Quaternion.CreateFromAxisAngle(axis, angle));
            if (body.Index("j_kubi") is var neck and >= 0 && body.Read(neck, out var neckAt, out _))
                Turn(body, neck, neckAt, Quaternion.CreateFromAxisAngle(axis, angle * FlinchHead));
        }
        if (done != null)
            foreach (var actor in done) flinches.Remove(actor);
    }

    private void Huggers(BodyFrame frame, float dt)
    {
        foreach (var h in hugs.Values) h.Seen = false;
        for (var k = 0; k < DpsHands.HugSlots; k++)
        {
            if (hands.HugHelp?.Invoke(k) is not { } hug || hug.By == 0 || hug.On == 0) continue;
            if (!hugs.TryGetValue(hug.By, out var state))
            {
                if (hugs.Count > 24) hugs.Clear();
                hugs[hug.By] = state = new HugState();
            }
            state.With = hug.On;
            state.Seen = true;
        }
        if (hugs.Count == 0) return;
        List<nint>? done = null;
        var step = 1 - MathF.Exp(-dt * HugEase);
        foreach (var (actor, state) in hugs)
        {
            var on = state.Seen && DpsState.Alive(actor) && dps.NoAnimation(actor);
            state.W += ((on ? 1f : 0f) - state.W) * step;
            if (!on && state.W < 0.01f)
            {
                (done ??= []).Add(actor);
                continue;
            }
            if (frame.BodyOf(actor) is not { } body) continue;
            var w = Bones.SmoothStep(Math.Clamp(state.W, 0f, 1f));
            // The sway is one for the two: side to side across the line between them, so they go together and not
            // each their own way. Its side in this body's own space comes from where the other stands.
            var side = 1f;
            if (DpsState.Alive(state.With) && frame.BodyOf(state.With) is { } other)
            {
                var to = other.RootAt - body.RootAt;
                var across = Vector3.Cross(Vector3.UnitY, new Vector3(to.X, 0f, to.Z));
                // Whichever of the two reads it, the world direction is the same: it is fixed by the lower address.
                if (actor > state.With) across = -across;
                side = Vector3.Dot(body.DirToModel(across), Vector3.UnitX) >= 0 ? 1f : -1f;
            }
            var phase = (float)(clock * 2 * Math.PI * HugSwayHz);
            var sway = MathF.Sin(phase) * HugSway * side;
            var breath = (0.5f + 0.5f * MathF.Sin(phase * 1.7f)) * HugBreath;
            Back(body, Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, sway * w * Deg) *
                                            Quaternion.CreateFromAxisAngle(Vector3.UnitX, breath * w * Deg)));
            // Each head to its own right and turned a little, so the faces pass and a cheek rests by the other's.
            if (body.Index("j_kubi") is var neck and >= 0 && body.Read(neck, out var neckAt, out _))
                Turn(body, neck, neckAt, Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -HugTurn * w * Deg) *
                                                              Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -HugTilt * w * Deg)));
        }
        if (done != null)
            foreach (var actor in done) hugs.Remove(actor);
    }

    /// A turn of the upper body, shared up the back so no one joint takes it all.
    private static void Back(Body body, Quaternion whole)
    {
        var part = Quaternion.Slerp(Quaternion.Identity, whole, 1f / 3f);
        foreach (var name in (ReadOnlySpan<string>)["j_sebo_a", "j_sebo_b", "j_sebo_c"])
            if (body.Index(name) is var bone and >= 0 && body.Read(bone, out var pivot, out _)) Turn(body, bone, pivot, part);
    }

    private static void Turn(Body body, int index, Vector3 pivot, Quaternion turn)
    {
        if (index < 0 || !float.IsFinite(turn.W)) return;
        Bones.RotateSubtree(body.Pose, body.Subtree(index), pivot, turn);
    }
}
