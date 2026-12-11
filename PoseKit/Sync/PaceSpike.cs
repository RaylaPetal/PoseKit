#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace PoseKit.Sync;

/// <summary>
/// The shared-pace go/no-go test (tasks 1.2 and 1.3), in Debug builds only: "/posekit pacetest" hooks the function that
/// works out a character's animation speed and counts its calls, "/posekit pacetest fast" also plays the player 1.2 times
/// as fast. Off until asked for, so the hook can't affect anyone who isn't testing it.
/// </summary>
public sealed unsafe class PaceSpike : IDisposable
{
    // The FFXIVClientStructs signature finds a look-alike nothing calls, so the function is found from its call site.
    private const string CallSite =
        "E8 ?? ?? ?? ?? 48 8D 8B ?? ?? ?? ?? 48 8B 01 FF 50 ?? 48 8D 8B ?? ?? ?? ?? 48 8B 01 FF 50 ?? F6 83 ?? ?? ?? ?? 01";

    private const float FastFactor = 1.2f;
    private const long ReportMs = 5000;

    // TimelineContainer offsets, read from the function itself (see design.md). The flag makes the game pass a changed
    // speed on to the running animations; without it the write does nothing.
    private const int SpeedOffset = 0x2C8;
    private const int FlagsOffset = 0x34E;
    private const byte SpeedChanged = 0x4;

    /// The result is passed through untouched, so it doesn't matter whether the function has one.
    private delegate byte CalculateSpeed(TimelineContainer* container);

    private Hook<CalculateSpeed>? hook;
    private readonly Dictionary<uint, int> calls = [];
    private int mainThread;
    private int otherThreadCalls;
    private int frames;
    private long reportAt;
    private string? failure;

    private bool fast;
    // The game's own speed for the player, and what was written over it.
    private float baseSpeed;
    private float written;
    private bool applied;
    private int contested;

    public void Dispose()
    {
        Stop();
        hook?.Dispose();
    }

    public void Command(bool wantFast)
    {
        if (hook is { IsEnabled: true })
        {
            if (wantFast)
            {
                fast = !fast;
                Print(fast ? "Your animation plays at 1.2 times its speed. Run it again to go back to normal." : "Back to normal speed.");
                return;
            }
            Stop();
            Print("Pace test off. Your animation should be at its normal speed.");
            return;
        }
        if (wantFast)
        {
            Print("Start the test with /posekit pacetest first.");
            return;
        }
        if (!Create()) return;
        calls.Clear();
        (frames, otherThreadCalls, contested, failure) = (0, 0, 0, null);
        mainThread = Environment.CurrentManagedThreadId;
        reportAt = Environment.TickCount64 + ReportMs;
        hook!.Enable();
        Print("Pace test on. Counts go to /xllog (search \"[pace]\") every 5 seconds.");
    }

    private bool Create()
    {
        if (hook != null) return true;
        try
        {
            var found = Plugin.SigScanner.ScanAllText(CallSite);
            if (found.Length != 1)
            {
                Print($"The speed function's call site was found {found.Length} times instead of once. Not hooking.");
                return false;
            }
            var target = found[0] + 5 + *(int*)(found[0] + 1);
            var module = Plugin.SigScanner.Module.BaseAddress;
            Plugin.Log.Information($"[pace] call site +{found[0] - module:X}, function +{target - module:X}, " +
                                   $"FFXIVClientStructs +{(nint)TimelineContainer.Addresses.CalculateAndApplyOverallSpeed.Value - module:X}");
            hook = Plugin.GameInteropProvider.HookFromAddress<CalculateSpeed>(target, Detour);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[pace] The hook couldn't be created.");
            Print("The hook couldn't be created. See /xllog.");
            return false;
        }
    }

    private byte Detour(TimelineContainer* container)
    {
        // Its own speed has to be back before the game works it out: it leaves the old value alone in some cases, which
        // would then be multiplied again on every call.
        var player = IsPlayer(container);
        if (player && applied) PutBack(container);
        var result = hook!.Original(container);
        try
        {
            if (Environment.CurrentManagedThreadId != mainThread)
            {
                System.Threading.Interlocked.Increment(ref otherThreadCalls);
                return result;
            }
            if (container == null || container->OwnerObject == null) return result;
            var id = container->OwnerObject->GameObject.EntityId;
            calls[id] = calls.GetValueOrDefault(id) + 1;
            if (player && fast) Apply(container);
        }
        catch (Exception ex)
        {
            failure ??= ex.ToString();
        }
        return result;
    }

    private static bool IsPlayer(TimelineContainer* container) =>
        container != null && container->OwnerObject != null && container->OwnerObject->GameObject.ObjectIndex == 0;

    private void Apply(TimelineContainer* container)
    {
        ref var speed = ref *(float*)((byte*)container + SpeedOffset);
        if (!float.IsFinite(speed) || speed <= 0f) return;
        baseSpeed = speed;
        written = speed * FastFactor;
        speed = written;
        *((byte*)container + FlagsOffset) |= SpeedChanged;
        applied = true;
    }

    /// Gives the player their own speed back, unless something else wrote one in the meantime.
    private void PutBack(TimelineContainer* container)
    {
        applied = false;
        ref var speed = ref *(float*)((byte*)container + SpeedOffset);
        if (speed != written)
        {
            contested++;
            return;
        }
        speed = baseSpeed;
        *((byte*)container + FlagsOffset) |= SpeedChanged;
    }

    private void Stop()
    {
        fast = false;
        if (hook is { IsEnabled: true }) hook.Disable();
        if (applied && Plugin.ObjectTable.LocalPlayer is { } player)
            PutBack(&((Character*)player.Address)->Timeline);
        applied = false;
    }

    public void Tick()
    {
        if (hook is not { IsEnabled: true }) return;
        frames++;
        if (Environment.TickCount64 < reportAt) return;
        reportAt = Environment.TickCount64 + ReportMs;

        string Count(string label, uint? id) => id is { } known ? $"{label} {calls.GetValueOrDefault(known)}" : $"{label} not here";
        Plugin.Log.Information($"[pace] {frames} frames: {Count("you", Plugin.ObjectTable.LocalPlayer?.EntityId)}, " +
                               $"{Count("target", Plugin.TargetManager.Target?.EntityId)}, {calls.Count} characters, " +
                               $"{calls.Values.Sum()} calls, {otherThreadCalls} from other threads, overwritten {contested} times" +
                               (applied ? $", speed {baseSpeed:F3} played at {written:F3}" : "") +
                               (failure != null ? $", FAILED: {failure}" : ""));
        calls.Clear();
        (frames, otherThreadCalls, contested) = (0, 0, 0);
    }

    private static void Print(string message) => Plugin.ChatGui.Print($"[PoseKit] {message}");
}
#endif
