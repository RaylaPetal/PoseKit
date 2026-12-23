using System;
using System.Collections.Generic;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Playback;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using Lumina.Excel.Sheets;
using PoseKit.Bones;

namespace PoseKit.Sync;

/// <summary>
/// Reads where a character is in its main animation loop, and sets it, on this client only: plain reads and one float
/// written per animation, with no hook. Nothing is kept between calls, since a redraw frees everything read here.
///
/// The main loop is the looping control with the most weight on the body (partial skeleton 0). The first control, which
/// Resync uses, can be an intro or an animation fading out. Adapted from Entwine's LoopClocks (MIT, see
/// THIRD-PARTY-NOTICES.md).
/// </summary>
public static unsafe class LoopReader
{
    private const float MinWeight = 0.5f;

    // More than any body has; a larger count means the memory isn't what it should be.
    private const int MaxControls = 16;
    private const int MaxPartials = 8;

    private static HashSet<uint>? introTimelines;

    public static BodyLoop Read(IPlayerCharacter player)
    {
        var character = (Character*)player.Address;
        var skeleton = Body(character);
        if (skeleton == null) return default;

        var pose = PoseKey(character);
        var timeline = (uint)character->Timeline.TimelineSequencer.TimelineIds[0];
        if (timeline == 0) return default;
        if (IsIntro(timeline)) return new BodyLoop(LoopState.Intro, pose, default);

        var main = MainControl(skeleton, timeline, out var clock, out var oneShot);
        if (main != null) return new BodyLoop(LoopState.Loop, pose, clock);
        return oneShot ? new BodyLoop(LoopState.Intro, pose, default) : default;
    }

    /// Puts the loop just read at <paramref name="time"/>, with the body's layers of the same length. False when it's no
    /// longer the loop that was read. Never call it for the local player: only the other body may move.
    public static bool TrySet(IPlayerCharacter player, in LoopClock read, float time)
    {
        var character = (Character*)player.Address;
        if (character == null || character->GameObject.ObjectIndex == 0 || !float.IsFinite(time)) return false;
        var skeleton = Body(character);
        if (skeleton == null) return false;

        var main = MainControl(skeleton, read.Timeline, out var now, out _);
        if (main == null || (nint)main != read.Control) return false;

        time = Math.Clamp(time, now.Start, now.End);
        var shift = time - now.Time;
        main->hkaAnimationControl.LocalTime = time;

        var partials = Math.Min((int)skeleton->PartialSkeletonCount, MaxPartials);
        for (var p = 0; p < partials; p++)
        {
            for (var slot = 0; slot < 2; slot++)
            {
                var animated = Animated(&skeleton->PartialSkeletons[p], slot);
                if (animated == null) continue;
                for (var i = 0; i < animated->AnimationControls.Length; i++)
                {
                    var control = animated->AnimationControls[i].Value;
                    if (control == main || !TryClock(control, read.Timeline, out var layer)) continue;
                    if (MathF.Abs(layer.Start - now.Start) > LoopMath.SameLength || MathF.Abs(layer.End - now.End) > LoopMath.SameLength) continue;
                    control->hkaAnimationControl.LocalTime = layer.Start + LoopMath.Wrap(layer.Time + shift - layer.Start, layer.Period);
                }
            }
        }
        return true;
    }

    /// For the climax sequence (S&amp;G's TimelineBase and its controls): the character's base animation (the control with
    /// the most weight, the longer one on a tie), where it is and how long, and every control on the body playing an
    /// animation of that length. The face's and the ears' own little animations are left out: held at another time, they
    /// came apart from the head. False when nothing plays.
    public static bool BaseControls(nint actor, List<nint> into, out float time, out float length)
    {
        time = length = 0;
        var skeleton = Body((Character*)actor);
        if (skeleton == null) return false;
        var from = into.Count;
        hkaDefaultAnimationControl* best = null;
        var bestWeight = -1f;
        var partials = Math.Min((int)skeleton->PartialSkeletonCount, MaxPartials);
        for (var p = 0; p < partials; p++)
            for (var slot = 0; slot < 2; slot++)
            {
                var animated = Animated(&skeleton->PartialSkeletons[p], slot);
                if (animated == null) continue;
                for (var i = 0; i < animated->AnimationControls.Length; i++)
                {
                    var control = animated->AnimationControls[i].Value;
                    if (!IsControl(control) || control->EaseStatus == hkaDefaultAnimationControl.EaseStatusEnum.EasedOut) continue;
                    var duration = Duration(control);
                    if (duration <= 0 || into.IndexOf((nint)control, from) >= 0) continue;
                    into.Add((nint)control);
                    if (control->EaseStatus == hkaDefaultAnimationControl.EaseStatusEnum.EasingOut) continue;
                    var weight = control->hkaAnimationControl.Weight * control->MasterWeight + duration * 0.001f;
                    if (weight <= bestWeight) continue;
                    bestWeight = weight;
                    best = control;
                }
            }
        if (best == null)
        {
            into.RemoveRange(from, into.Count - from);
            return false;
        }
        length = Duration(best);
        time = best->hkaAnimationControl.LocalTime;
        for (var i = into.Count - 1; i >= from; i--)
            if (MathF.Abs(Duration((hkaDefaultAnimationControl*)into[i]) - length) >= 0.05f) into.RemoveAt(i);
        return true;
    }

    /// A control's playback speed; 0 when it isn't one. Only for a control <see cref="BaseControls"/> gave this tick.
    public static float SpeedOf(nint control) => control == 0 ? 0f : ((hkaDefaultAnimationControl*)control)->PlaybackSpeed;

    /// The animation a control plays, as an address to compare: a control that plays another one since isn't the same.
    public static nint BindingOf(nint control) => control == 0 ? 0 : (nint)((hkaDefaultAnimationControl*)control)->hkaAnimationControl.Binding.ptr;

    /// Sets a control's playback speed, on this screen only. Unlike <see cref="TrySet"/> this is allowed on the local
    /// player too: a speed, unlike a jump in time, takes nobody out of step with what others see for long.
    public static void SetSpeed(nint control, float speed)
    {
        if (control != 0 && float.IsFinite(speed) && speed >= 0f) ((hkaDefaultAnimationControl*)control)->PlaybackSpeed = speed;
    }

    /// Holds a control still at a time (the climax's held frame).
    public static void Hold(nint control, float seconds)
    {
        if (control == 0 || !float.IsFinite(seconds)) return;
        var c = (hkaDefaultAnimationControl*)control;
        var duration = Duration(c);
        if (duration <= 0) return;
        c->PlaybackSpeed = 0f;
        c->hkaAnimationControl.LocalTime = seconds % duration;
    }

    private static float Duration(hkaDefaultAnimationControl* control)
    {
        var binding = control->hkaAnimationControl.Binding.ptr;
        if (!IsPlausible(binding) || !IsPlausible(binding->Animation.ptr)) return 0f;
        var duration = binding->Animation.ptr->Duration;
        return float.IsFinite(duration) && duration > 0 ? duration : 0f;
    }

    /// Whether the animation's intro would be its own timeline ("…_start" before "…_loop"), so this one has none inside.
    public static bool HasSeparateIntro(uint timeline) =>
        AnimationReadiness.TimelineKey(timeline).EndsWith("_loop", StringComparison.OrdinalIgnoreCase);

    /// Every control on the body and which one counts as the loop, for "/posekit bones".
    public static string Describe(IPlayerCharacter player)
    {
        var character = (Character*)player.Address;
        var skeleton = Body(character);
        if (skeleton == null) return "not drawn";

        var body = Read(player);
        var text = new StringBuilder($"{body.State}");
        if (body.State == LoopState.Loop)
            text.Append($" at {body.Clock.Time:0.00} s in {body.Clock.Start:0.00}-{body.Clock.End:0.00} s ({body.Clock.Period:0.00} s long)");

        var animated = Animated(&skeleton->PartialSkeletons[0], 0);
        for (var i = 0; animated != null && i < animated->AnimationControls.Length; i++)
        {
            var control = animated->AnimationControls[i].Value;
            if (!IsControl(control)) continue;
            var chosen = body.State == LoopState.Loop && (nint)control == body.Clock.Control ? " <- loop" : "";
            text.Append($"; #{i} weight {control->hkaAnimationControl.Weight:0.00}, time {control->hkaAnimationControl.LocalTime:0.00}, " +
                        $"crop {control->CropStartAmountLocalTime:0.00}/{control->CropEndAmountLocalTime:0.00}, cycles {control->MaxCycles}, " +
                        $"speed {control->PlaybackSpeed:0.00}{chosen}");
        }
        return text.ToString();
    }

    private static hkaDefaultAnimationControl* MainControl(Skeleton* skeleton, uint timeline, out LoopClock clock, out bool oneShot)
    {
        clock = default;
        oneShot = false;
        var animated = Animated(&skeleton->PartialSkeletons[0], 0);
        if (animated == null) return null;

        hkaDefaultAnimationControl* main = null;
        var weight = 0f;
        for (var i = 0; i < animated->AnimationControls.Length; i++)
        {
            var control = animated->AnimationControls[i].Value;
            if (!IsControl(control) || !(control->hkaAnimationControl.Weight >= MinWeight)) continue;
            // Plays once and ends: an intro, or an emote that isn't a loop.
            if (control->MaxCycles == 1)
            {
                oneShot = true;
                continue;
            }
            if (control->hkaAnimationControl.Weight <= weight || !TryClock(control, timeline, out var read)) continue;
            main = control;
            weight = control->hkaAnimationControl.Weight;
            clock = read;
        }
        return main;
    }

    private static bool TryClock(hkaDefaultAnimationControl* control, uint timeline, out LoopClock clock)
    {
        clock = default;
        if (!IsControl(control) || control->MaxCycles == 1) return false;
        var binding = control->hkaAnimationControl.Binding.ptr;
        if (!IsPlausible(binding)) return false;
        var animation = binding->Animation.ptr;
        if (!IsPlausible(animation)) return false;

        clock = new LoopClock((nint)control, timeline, control->hkaAnimationControl.LocalTime, control->CropStartAmountLocalTime,
            animation->Duration - control->CropEndAmountLocalTime);
        return LoopMath.IsSane(clock);
    }

    /// The character's skeleton, with the same null and model checks as EmoteSyncCommand. Null when it isn't drawn.
    private static Skeleton* Body(Character* character)
    {
        if (character == null || character->DrawObject == null) return null;
        if (character->DrawObject->GetObjectType() != ObjectType.CharacterBase) return null;
        if (((CharacterBase*)character->DrawObject)->GetModelType() != CharacterBase.ModelType.Human) return null;
        var skeleton = ((CharacterBase*)character->DrawObject)->Skeleton;
        return skeleton == null || skeleton->PartialSkeletonCount == 0 || skeleton->PartialSkeletons == null ? null : skeleton;
    }

    private static hkaAnimatedSkeleton* Animated(PartialSkeleton* partial, int slot)
    {
        var animated = partial->GetHavokAnimatedSkeleton(slot);
        if (!IsPlausible(animated)) return null;
        return animated->AnimationControls.Length is > 0 and <= MaxControls ? animated : null;
    }

    /// The other control types don't have the fields read here, and all of them have their virtual table in the game.
    private static bool IsControl(hkaDefaultAnimationControl* control)
    {
        if (!IsPlausible(control)) return false;
        var module = Plugin.SigScanner.Module;
        var table = *(nint*)control;
        return table >= module.BaseAddress && table < module.BaseAddress + module.ModuleMemorySize;
    }

    /// A pointer the game could have made: in user memory and aligned.
    private static bool IsPlausible(void* pointer) =>
        (ulong)pointer is >= 0x10000 and < 0x0000_7FFF_FFFF_0000 && ((ulong)pointer & 7) == 0;

    /// Which pose, emote or standing idle the character is in; 0 for none.
    private static ulong PoseKey(Character* character)
    {
        if (PoseIdentifier.FromCharacter(character) is { } pose) return 1UL << 40 | (ulong)pose.EmoteModeId << 8 | pose.CPoseState;
        return PoseIdentifier.StandingIdle(character) is { } idle ? 1UL << 41 | idle.CPoseState : 0;
    }

    private static bool IsIntro(uint timeline)
    {
        if (introTimelines == null)
        {
            // An emote's first timeline is its loop and its second the intro.
            introTimelines = [];
            var loops = new HashSet<uint>();
            foreach (var emote in Plugin.DataManager.GetExcelSheet<Emote>())
            {
                loops.Add(emote.ActionTimeline[0].RowId);
                introTimelines.Add(emote.ActionTimeline[1].RowId);
            }
            introTimelines.ExceptWith(loops);
        }
        return introTimelines.Contains(timeline) || AnimationReadiness.IsTransition(AnimationReadiness.TimelineKey(timeline));
    }
}
