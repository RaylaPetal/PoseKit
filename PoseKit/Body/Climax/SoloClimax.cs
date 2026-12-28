using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Climax;

/// <summary>
/// A climax of one's own, with a hand on oneself: it builds for a while (the hand quicker and quicker, the hips rocking
/// against it, the knees giving a little, the back arching, the head going back, the face and the moans further gone),
/// then they come (fingers pushed in deep and held, in again on each wave; a shaft shooting), then slow, and back to how
/// it was. The partner sees all of it, run on their screen from when it started (<c>ss &lt;seconds in&gt;</c>, <c>sx</c>).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): SoloClimax.cs.</remarks>
public sealed unsafe class SoloClimax : IBodyWriter
{
    private sealed class Run
    {
        public double At;
        public bool Came, Rested;
        public int FaceWave;
        public double StrainAt;
    }

    private static readonly (string Upper, string Lower, string End)[] Legs =
        [("j_asi_a_l", "j_asi_b_l", "j_asi_d_l"), ("j_asi_a_r", "j_asi_b_r", "j_asi_d_r")];

    private readonly DpsState dps;
    private readonly BodyRegistry registry;
    private readonly BodyReactions reactions;
    private readonly BodySync sync;
    private readonly DpsHands hands;
    private readonly Func<nint> partner;
    private readonly Func<bool> milkingSelf;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly ConcurrentDictionary<nint, Run> runs = new();
    private readonly ConcurrentDictionary<nint, float> pace = new();
    private nint mine;
    private bool partnerKnown;

    public SoloClimax(DpsState dps, BodyRegistry registry, BodyReactions reactions, BodySync sync, DpsHands hands, Func<nint> partner, Func<bool> milkingSelf)
    {
        this.dps = dps;
        this.registry = registry;
        this.reactions = reactions;
        this.sync = sync;
        this.hands = hands;
        this.partner = partner;
        this.milkingSelf = milkingSelf;
        // Theirs: from as far in as it is.
        sync.OnEvent("ss", args =>
        {
            var who = partner();
            if (who == 0 || BodyRegistry.DrawnLalafell(who)) return;
            var elapsed = args.Length > 0 && BodySync.TryNumber(args[0], out var sent) && float.IsFinite(sent) ? Math.Clamp(sent, 0f, (float)SoloMath.Length) : 0f;
            if (runs.Count > 24) runs.Clear();
            runs[who] = new Run { At = Now - elapsed, Came = true };
        });
        sync.OnEvent("sx", _ => runs.TryRemove(partner(), out Run? _));
        // For those watching (seen-by-others): how far in this player's own is, so a watcher sees it from there; a
        // watched body's starts once and ends when their state stops saying it. Their coming is their own "cl".
        sync.AddSharedState("ss", () => mine != 0 && TimeOf(mine) is >= 0 and var t ? ((int)t).ToString() : null, (who, _, value) =>
        {
            if (value == null || BodyRegistry.DrawnLalafell(who))
            {
                runs.TryRemove(who, out Run? _);
                return;
            }
            if (runs.ContainsKey(who) || runs.Count > 24) return;
            var elapsed = BodySync.TryNumber(value, out var sent) ? Math.Clamp(sent, 0f, (float)SoloMath.Length) : 0f;
            runs[who] = new Run { At = Now - elapsed, Came = true };
        });
    }

    /// At the end of the build: what comes (shaft shoots, body comes). The climax service does it and tells the partner.
    public Action<bool, bool>? Come { get; set; }

    private double Now => clock.Elapsed.TotalSeconds;

    /// How far into theirs a character is (seconds), or -1.
    public double TimeOf(nint actor) =>
        actor != 0 && runs.TryGetValue(actor, out var run) && Now - run.At is >= 0 and var t && t < SoloMath.Length ? t : -1;

    public bool On(nint actor) => TimeOf(actor) >= 0;

    /// Building up still: how much of it is left (1 just started, 0 coming), or -1.
    public float ToCome(nint actor) => TimeOf(actor) is >= 0 and var t && t < SoloMath.Build ? 1f - (float)(t / SoloMath.Build) : -1f;

    /// How often a character moans meanwhile, against as set; null: not in one.
    public float? PaceOf(nint actor) => pace.TryGetValue(actor, out var p) ? p : null;

    /// For the hands: a hand on oneself goes this much faster, and fingers are held this far in (null: they go in and out).
    public float StrokeSpeed(nint actor) => SoloMath.StrokeSpeed(TimeOf(actor));
    public double? HoldPhase(nint actor) => SoloMath.HoldPhase(TimeOf(actor), out var phase) ? phase : null;

    private (bool Stroking, bool Fingering) HandsOn(nint me)
    {
        var penis = registry.HasPenis(me);
        bool stroking = false, fingering = false;
        foreach (var hand in dps.SelfHands)
        {
            if (hand.Actor != me) continue;
            if (hand.Anal || !penis) fingering = true;
            else stroking = true;
        }
        return (stroking, fingering);
    }

    /// This player's own hand on them now (fingering, stroking, or milking themselves): their climax is built up to.
    public bool OnYourself(nint me)
    {
        if (me == 0) return false;
        var (stroking, fingering) = HandsOn(me);
        return stroking || fingering || milkingSelf();
    }

    /// The climax asked for with a hand on oneself: it starts building. False: not that, or one is going already.
    public bool TryStart(nint me)
    {
        if (me == 0 || BodyRegistry.DrawnLalafell(me) || On(me) || !OnYourself(me)) return false;
        mine = me;
        runs[me] = new Run { At = Now };
        sync.SendEvent("ss", "0");
        return true;
    }

    public void Stop()
    {
        if (mine != 0 && runs.TryRemove(mine, out _)) sync.SendEvent("sx");
    }

    /// Framework thread, every frame: mine a frame on (coming when it's built), everyone's faces and moans with it.
    public void Tick(BodyPipeline pipeline, nint me)
    {
        var now = Now;
        pace.Clear();
        // Paired just now with one going: they see it from as far in as it is.
        var known = sync.HasProfile(partner());
        if (known && !partnerKnown && TimeOf(me) is >= 0 and var sofar) sync.SendEvent("ss", BodySync.Number((float)Math.Floor(sofar)));
        partnerKnown = known;
        foreach (var (actor, run) in runs)
        {
            var t = now - run.At;
            if (t > SoloMath.Length || !DpsState.Alive(actor) || (actor != me && actor != partner() && !sync.IsSeen(actor)))
            {
                runs.TryRemove(actor, out _);
                continue;
            }
            if (actor == me && actor == mine && !run.Came)
            {
                // The hand taken away before coming: over.
                if (t > 0.5 && !OnYourself(me))
                {
                    Stop();
                    continue;
                }
                if (t >= SoloMath.Build)
                {
                    run.Came = true;
                    var (stroking, fingering) = HandsOn(me);
                    var (shaft, body) = SoloMath.What(registry.HasPenis(me), stroking, fingering);
                    Come?.Invoke(shaft, body);
                }
            }
            pipeline.Want(actor);
            Mood(actor, run, t, now);
        }
    }

    /// The face and the moans going with it: further gone as it builds, strained just before, coming on each wave, the
    /// glow after.
    private void Mood(nint actor, Run run, double t, double now)
    {
        if (t < SoloMath.Build)
        {
            var u = (float)(t / SoloMath.Build);
            var mood = 0.4f + 0.5f * u;
            reactions.FaceDrive(actor, mood);
            pace[actor] = 1.1f + 1.1f * u;
            if (t > SoloMath.Build - 1.6 && now >= run.StrainAt)
            {
                run.StrainAt = now + 0.4;
                reactions.FaceDrive(actor, mood, 3);
            }
        }
        else if (t < SoloMath.Build + SoloMath.Come)
        {
            reactions.FaceDrive(actor, 1f);
            pace[actor] = 0.6f;
            var since = t - SoloMath.Build - ClimaxMath.BodyBuild;
            while (run.FaceWave < ClimaxMath.Waves.Length && since >= ClimaxMath.Waves[run.FaceWave])
            {
                reactions.FaceDrive(actor, 1f, 1);
                run.FaceWave++;
            }
        }
        else if (t < SoloMath.Build + SoloMath.Come + SoloMath.Rest)
        {
            if (!run.Rested)
            {
                run.Rested = true;
                reactions.FaceDrive(actor, -0.35f, 2);
            }
            reactions.FaceDrive(actor, -0.35f);
            pace[actor] = 0.4f;
        }
        else reactions.FaceDrive(actor, 0.4f);
    }

    public void Write(BodyFrame frame)
    {
        if (runs.IsEmpty) return;
        var now = Now;
        foreach (var (actor, run) in runs)
        {
            var t = now - run.At;
            if (t < 0 || t >= SoloMath.Length || frame.BodyOf(actor) is not { } body) continue;
            if (actor != reactions.LocalActor && reactions.FarFromCamera(body)) continue;
            try
            {
                BuildBody(body, t);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] solo climax: {ex.Message}");
            }
        }
    }

    /// The build-up on one body, on top of its animation: the whole body down a little (the knees giving) and rocking, the
    /// hips tilting to and fro, quicker as it goes, the back arching and breathing, the head back. The feet stay where they
    /// stand; a hand fingering its own body goes with the hips.
    private void BuildBody(Body body, double t)
    {
        var e = SoloMath.Env(t);
        if (e <= 0.002f) return;
        var pose = body.Pose;
        var root = body.Index("n_hara");
        if (pose == null || root < 0 || body.Index("j_kosi") < 0) return;
        // Their own left and front, off the hips.
        var left = Vector3.UnitX;
        if (body.Read("j_asi_a_l", out var hipLeft, out _) && body.Read("j_asi_a_r", out var hipRight, out _))
            left = Bones.SafeNormal(hipLeft - hipRight, Vector3.UnitX);
        var front = Bones.SafeNormal(Vector3.Cross(left, Vector3.UnitY), Vector3.UnitZ);
        const float deg = MathF.PI / 180f;
        void Turn(string name, Vector3 axis, float angle)
        {
            if (MathF.Abs(angle) < 1e-4f) return;
            var index = body.Index(name);
            if (index < 0 || !body.Read(index, out var at, out _)) return;
            Bones.RotateSubtree(pose, body.Subtree(index), at, Quaternion.CreateFromAxisAngle(axis, angle));
        }
        // The feet: kept where they stand, the legs bend to them.
        var feet = new List<(string Upper, string Lower, string End, Vector3 At, Quaternion Turn)>(2);
        foreach (var (upper, lower, end) in Legs)
            if (body.Read(end, out var endAt, out var endTurn)) feet.Add((upper, lower, end, endAt, endTurn));
        var follow = HipsFollowers(body, hands.SelfFingering(body.Actor));
        hands.NoteMoved(body.Actor);
        var ts = (float)t;
        var (rock, rocking) = SoloMath.Rock(t);
        var breath = MathF.Sin(ts * (2.4f + 1.6f * e));
        // The whole body: down a little, wavering (not sat down), and to and fro with the rocking.
        var drop = BodyCrouch.Seated(body.Actor) ? 0f : e * (0.022f + 0.006f * MathF.Sin(ts * 1.7f));
        Bones.MoveSubtree(pose, body.Subtree(root), new Vector3(0f, -drop, 0f) + front * (0.005f * rock * rocking));
        // The hips against the fingers, the back arching and breathing, the head going back, rolling a little.
        Turn("j_kosi", left, (1f * e + 3f * rock * rocking) * deg);
        Turn("j_sebo_b", left, -(3.5f * e + 1f * breath * e) * deg);
        Turn("j_sebo_c", left, -(1.5f * e + 0.6f * breath * e) * deg);
        Turn("j_kubi", left, -8f * e * deg);
        Turn("j_kubi", front, 3f * e * MathF.Sin(ts * 0.9f) * deg);
        foreach (var (upper, lower, end, at, turn) in feet) BodyClimax.ReachLimb(body, upper, lower, end, at, turn);
        HipsFollow(body, follow);
    }

    /// The hands fingering their own body, before it's moved: where each is against the hips.
    internal static List<(int Side, Vector3 Local, Quaternion Rel)> HipsFollowers(Body body, IEnumerable<int> sides)
    {
        var follow = new List<(int, Vector3, Quaternion)>(2);
        if (!body.Read("j_kosi", out var hipsAt, out var hipsTurn)) return follow;
        var back = Quaternion.Inverse(hipsTurn);
        foreach (var side in sides)
            if (body.Read($"j_te_{BodyIk.SideName[side]}", out var at, out var turn))
                follow.Add((side, Vector3.Transform(at - hipsAt, back), Quaternion.Normalize(back * turn)));
        return follow;
    }

    /// ...and after: each brought back to the same spot against the hips, the arm bending to it.
    internal static void HipsFollow(Body body, List<(int Side, Vector3 Local, Quaternion Rel)> follow)
    {
        if (follow.Count == 0 || !body.Read("j_kosi", out var hipsAt, out var hipsTurn)) return;
        foreach (var (side, local, rel) in follow)
        {
            var s = BodyIk.SideName[side];
            BodyClimax.ReachLimb(body, $"j_ude_a_{s}", $"j_ude_b_{s}", $"j_te_{s}", hipsAt + Vector3.Transform(local, hipsTurn), Quaternion.Normalize(hipsTurn * rel));
        }
    }
}
