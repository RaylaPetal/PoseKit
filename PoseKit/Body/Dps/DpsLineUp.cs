using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body.Dps;

/// <summary>
/// The DPS line-up (S&amp;G's LineUp): before a pussy or anus DPS starts, both animations are held at their first frame and
/// this player is moved through PoseTrigger's line-up layer, turned to face as the partner does first, then moved, until the
/// shaft's bone sits on the hole's within 1 mm. Offsets are drawn only on each player's own screen, so each side lines
/// itself up to the partner as drawn there (when SimpleHeels shares offsets, only the side sorting first moves).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md). S&amp;G moves through SimpleHeels'
/// chat commands; PoseKit moves through its own offset layer, which is never saved into a preset.</remarks>
public sealed unsafe class DpsLineUp : IBodyWriter
{
    private const int SettleFrames = 3;
    private const float Tolerance = 0.001f;

    /// One line-up going on. <see cref="Bottom"/>: this player has the hole.
    public sealed class Job
    {
        public nint Partner;
        public Spot Spot;
        public bool Bottom;
        public double Started;
        public long ReadyFrame;
        public bool Zeroed;
        public Vector3 Auto;
        public float AutoRotation, Gain = 1f;
        public float? OffsetYaw, LastRotationError;
        public Vector3? LastDelta;
        public (float Command, float Error)? RotationSample;
        public (Vector3 Command, Vector3 Bone)? MoveSample;
        public (Vector3 Auto, float Rotation, float Error)? Best;
        public int Passes, SettleTries;
        public int Generation;
        internal Action<bool, string>? Done;
        /// Not bone on bone: this player stepped to a measured place (<see cref="DpsPlace"/>).
        internal Func<Body, Body, (bool Ok, Vector3 From, Vector3 To, float MyYaw, float WantYaw)>? Place;
    }

    private readonly PoseTrigger poseTrigger;
    private readonly OffsetEngine offsetEngine;
    private readonly Dictionary<nint, float> frozen = [];
    private readonly HashSet<nint> frozenActors = [];
    private (long Frame, bool Ok, Vector3 From, Vector3 To, float MyYaw, float TheirYaw) seen;
    private long frameNumber;
    private Job? job;

    public DpsLineUp(PoseTrigger poseTrigger, OffsetEngine offsetEngine)
    {
        this.poseTrigger = poseTrigger;
        this.offsetEngine = offsetEngine;
    }

    public bool Busy => job != null;

    /// True for the two characters a line-up holds still (nothing else of ours should bend them meanwhile).
    public bool Holds(nint actor) => job is { } j && (actor == j.Partner || actor == LocalAddress);

    private static nint LocalAddress => Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    /// Starts lining this player up; <paramref name="done"/> gets whether it worked and, if not, why. Any line-up
    /// before is dropped (its correction too).
    public void Start(nint partner, Spot spot, bool bottom, Action<bool, string> done) => Start(partner, spot, bottom, done, null);

    /// Steps this player to a measured place instead (a hand, a mouth or the breasts with no animation playing).
    public void StartPlace(nint partner, Spot spot, Func<Body, Body, (bool Ok, Vector3 From, Vector3 To, float MyYaw, float WantYaw)> place, Action<bool, string> done) =>
        Start(partner, spot, false, done, place);

    private void Start(nint partner, Spot spot, bool bottom, Action<bool, string> done,
        Func<Body, Body, (bool Ok, Vector3 From, Vector3 To, float MyYaw, float WantYaw)>? place)
    {
        Cancel();
        // Standing with no pose, the plugin would clear the offset on the next tick: held as an idle play's is, until
        // the character walks.
        if (Plugin.ObjectTable.LocalPlayer is { } me) poseTrigger.HoldStanding(me);
        poseTrigger.SetLineUpCorrection(PoseOffset.Zero);
        poseTrigger.PartnerTrackingPaused = true;
        job = new Job
        {
            Partner = partner,
            Spot = spot,
            Bottom = bottom,
            Started = Now,
            ReadyFrame = frameNumber + SettleFrames,
            Generation = poseTrigger.OffsetGeneration,
            Done = done,
            Place = place,
        };
    }

    /// Stops a line-up going on, its correction gone with it.
    public void Cancel()
    {
        if (job == null) return;
        job = null;
        poseTrigger.PartnerTrackingPaused = false;
        if (poseTrigger.HasAppliedOffset) poseTrigger.SetLineUpCorrection(PoseOffset.Zero);
    }

    private static double Now => Environment.TickCount64 / 1000.0;

    /// The render hook, first slot: the two held at their first frame, and their bones read as the animation posed them.
    public void Write(BodyFrame frame)
    {
        frameNumber = frame.Number;
        var j = job;
        var me = LocalAddress;
        if (j == null || me == 0)
        {
            if (frozen.Count > 0) Release();
            return;
        }
        // A step into place reads where the two stand, not their bones in a pose: nothing is held.
        if (j.Place == null)
        {
            Hold(me);
            Hold(j.Partner);
        }
        var mine = frame.BodyOf(me);
        var theirs = frame.BodyOf(j.Partner);
        float myYaw = 0f, theirYaw = 0f;
        Vector3 from = default, to = default;
        if (j.Place != null)
        {
            if (mine != null && theirs != null)
            {
                var m = j.Place(mine, theirs);
                seen = (frame.Number, m.Ok, m.From, m.To, m.MyYaw, m.WantYaw);
            }
            else seen = (frame.Number, false, default, default, 0f, 0f);
            return;
        }
        var ok = mine != null && theirs != null &&
                 BonesCenter(mine, j.Bottom ? HoleBones(j.Spot) : ShaftBones(j.Spot), out from, out myYaw) &
                 BonesCenter(theirs, j.Bottom ? ShaftBones(j.Spot) : HoleBones(j.Spot), out to, out theirYaw);
        seen = (frame.Number, ok, from, to, myYaw, theirYaw);
    }

    private static string[] ShaftBones(Spot spot) => ["iv_ochinko_d"];
    private static string[] HoleBones(Spot spot) => spot == Spot.Anus ? ["iv_koumon"] : ["iv_omanko"];

    private static bool BonesCenter(Body body, string[] names, out Vector3 center, out float yaw)
    {
        center = Vector3.Zero;
        var forward = Vector3.Transform(Vector3.UnitZ, body.RootTurn);
        yaw = MathF.Atan2(forward.X, forward.Z);
        if (!float.IsFinite(yaw)) return false;
        foreach (var name in names)
        {
            if (!body.Read(name, out var at, out _)) return false;
            center += body.ToWorld(at);
        }
        center /= names.Length;
        return float.IsFinite(center.X + center.Y + center.Z);
    }

    private void Hold(nint actor)
    {
        if (actor == 0) return;
        frozenActors.Add(actor);
        foreach (var pointer in AnimationControls(actor))
        {
            var control = (hkaDefaultAnimationControl*)pointer;
            if (!frozen.ContainsKey(pointer))
            {
                if (!float.IsFinite(control->PlaybackSpeed)) continue;
                frozen[pointer] = control->PlaybackSpeed;
            }
            control->hkaAnimationControl.LocalTime = 0f;
            control->PlaybackSpeed = 0f;
        }
    }

    /// Let go: playing on from the start, together (only what's still the same animation, still held by us).
    private void Release()
    {
        var live = new HashSet<nint>();
        foreach (var actor in frozenActors)
            if (DpsState.Alive(actor)) live.UnionWith(AnimationControls(actor));
        frozenActors.Clear();
        foreach (var (pointer, speed) in frozen)
        {
            if (!live.Contains(pointer)) continue;
            var control = (hkaDefaultAnimationControl*)pointer;
            if (control->PlaybackSpeed == 0f) control->PlaybackSpeed = speed;
        }
        frozen.Clear();
    }

    internal static List<nint> AnimationControls(nint actor)
    {
        var result = new List<nint>();
        if (actor == 0) return result;
        var draw = ((GameObject*)actor)->DrawObject;
        if (draw == null || draw->Object.GetObjectType() != ObjectType.CharacterBase) return result;
        var skeleton = ((CharacterBase*)draw)->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null || skeleton->PartialSkeletonCount > 64) return result;
        for (var p = 0; p < skeleton->PartialSkeletonCount; p++)
            for (var bank = 0; bank < 2; bank++)
            {
                var animated = skeleton->PartialSkeletons[p].GetHavokAnimatedSkeleton(bank);
                if (animated == null) continue;
                for (var i = 0; i < animated->AnimationControls.Length; i++)
                {
                    var c = animated->AnimationControls[i].Value;
                    if (c == null || c->hkaAnimationControl.Binding.ptr == null || c->hkaAnimationControl.Binding.ptr->Animation.ptr == null) continue;
                    if (c->EaseStatus == hkaDefaultAnimationControl.EaseStatusEnum.EasedOut) continue;
                    if (!result.Contains((nint)c)) result.Add((nint)c);
                }
            }
        return result;
    }

    /// The drawn heading the offset's position is measured in (see OffsetEngine).
    private float Facing(GameObject* me) =>
        me->Rotation + (offsetEngine.RotationHookResolved ? offsetEngine.DesiredOffset.Rotation : 0f);

    /// Every framework tick: the line-up a step on, turned to face as they do, then moved till the bones meet.
    public void Update()
    {
        if (job is not { } j)
        {
            // Let go here too: with no DPS left, the pipeline (and Write) may not run again.
            if (frozen.Count > 0) Release();
            return;
        }
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null || !DpsState.Alive(j.Partner)) { Fail(j, "they're gone."); return; }
        if (poseTrigger.OffsetGeneration != j.Generation) { Fail(j, "the pose changed."); return; }
        if (Now - j.Started > 20) { Fail(j, "it took too long."); return; }
        var s = seen;
        if (s.Frame < j.ReadyFrame) return;
        if (!s.Ok)
        {
            Fail(j, j.Place != null ? "the bodies couldn't be read." : j.Bottom ? "their body has no shaft bones, or yours has no such bone." : "your body has no shaft bones, or theirs has no such bone.");
            return;
        }
        if (!j.Zeroed)
        {
            j.Zeroed = true;
            j.ReadyFrame = s.Frame + SettleFrames;
            return;
        }
        var target = s.To;
        var rotationError = AngleDelta(s.TheirYaw, s.MyYaw) * 180f / MathF.PI;
        if (j.Place != null)
            Plugin.Log.Debug($"[dps] place pass {j.Passes} try {j.SettleTries}: from {s.From:0.000} to {target:0.000} ({(target - s.From).Length() * 100:0.0} cm), turn off {rotationError:0.00}, " +
                             $"moved {j.Auto:0.000} turned {j.AutoRotation:0.0}, partner at {(DpsState.Alive(j.Partner) ? ((GameObject*)j.Partner)->Position : default):0.000}");
        if ((target - s.From).Length() > 4f) { Fail(j, "you're too far apart - stand closer."); return; }
        // Two readings in a row that agree: it's stopped changing.
        var settle = target - s.From;
        if (j.LastDelta is not { } lastDelta || Vector3.Distance(lastDelta, settle) > 0.0005f ||
            j.LastRotationError is not { } lastRot || MathF.Abs(lastRot - rotationError) > 0.05f)
        {
            j.LastDelta = settle;
            j.LastRotationError = rotationError;
            if (++j.SettleTries <= 15)
            {
                j.ReadyFrame = s.Frame + SettleFrames;
                return;
            }
        }
        j.LastDelta = null;
        j.LastRotationError = null;
        j.SettleTries = 0;
        if (++j.Passes > 10)
        {
            if (j.Best is { } best && best.Error < 0.05f)
            {
                j.Auto = best.Auto;
                j.AutoRotation = best.Rotation;
                Finish(j);
            }
            else Fail(j, "one of you keeps moving.");
            return;
        }
        // Turned first, as turning moves every bone; how much a turn really turns, learned.
        if (j.RotationSample is { } sample && MathF.Abs(j.AutoRotation - sample.Command) > 0.05f)
        {
            var gain = (sample.Error - rotationError) / (j.AutoRotation - sample.Command);
            if (float.IsFinite(gain) && MathF.Abs(gain) > 0.2f && MathF.Abs(gain) < 5f) j.Gain = gain;
        }
        if (MathF.Abs(rotationError) > 0.1f)
        {
            j.RotationSample = (j.AutoRotation, rotationError);
            j.AutoRotation = WrapDegrees(j.AutoRotation + rotationError / j.Gain);
            j.MoveSample = null;
            Send(j, s.Frame);
            return;
        }
        // Which way the offset's axes really go: from how far the last move moved the bone.
        if (j.MoveSample is { } move)
        {
            var moved = s.From - move.Bone;
            if (new Vector2(moved.X, moved.Z).Length() > 0.005f && new Vector2(move.Command.X, move.Command.Z).Length() > 0.005f)
                j.OffsetYaw = MathF.Atan2(moved.X, moved.Z) - MathF.Atan2(move.Command.X, move.Command.Z);
        }
        var yaw = j.OffsetYaw ?? Facing((GameObject*)me.Address);
        var delta = Vector3.Transform(target - s.From, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw));
        if (j.Best is not { } bestSoFar || delta.Length() < bestSoFar.Error) j.Best = (j.Auto, j.AutoRotation, delta.Length());
        if (delta.Length() > Tolerance)
        {
            j.MoveSample = (delta, s.From);
            j.Auto += delta;
            Send(j, s.Frame);
            return;
        }
        Finish(j);
    }

    private void Send(Job j, long frame)
    {
        poseTrigger.SetLineUpCorrection(Correction(j));
        // Setting the layer applies the offset, which bumps nothing; the generation stays this line-up's.
        j.Generation = poseTrigger.OffsetGeneration;
        j.ReadyFrame = frame + SettleFrames;
    }

    private static PoseOffset Correction(Job j) => new() { Position = j.Auto, Rotation = j.AutoRotation * MathF.PI / 180f };

    private void Fail(Job j, string why)
    {
        Cancel();
        j.Done?.Invoke(false, why);
    }

    private void Finish(Job j)
    {
        job = null;
        poseTrigger.PartnerTrackingPaused = false;
        poseTrigger.SetLineUpCorrection(Correction(j));
        Plugin.Log.Debug($"[lineup] done: offset {j.Auto} rotate {j.AutoRotation:0.00} in {j.Passes} passes");
        j.Done?.Invoke(true, string.Empty);
    }

    private static float AngleDelta(float a, float b)
    {
        var delta = (a - b) % MathF.Tau;
        if (delta > MathF.PI) delta -= MathF.Tau;
        if (delta < -MathF.PI) delta += MathF.Tau;
        return delta;
    }

    private static float WrapDegrees(float degrees)
    {
        var wrapped = (degrees + 180f) % 360f;
        if (wrapped < 0) wrapped += 360f;
        return wrapped - 180f;
    }
}
