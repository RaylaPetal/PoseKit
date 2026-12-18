using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;

namespace PoseKit.Body;

/// <summary>One thing the bone stage runs: written before the game draws, told when the frame is drawn.</summary>
public interface IBoneWriter
{
    /// Whether it has anything to write this frame. Read on the render call's thread.
    bool Active { get; }

    /// Writes its bones, before the game (and Customize+) draw the characters.
    void BeforeDraw();

    /// The frame is drawn: what was drawn can be read, and what's no longer used can go.
    void AfterDraw();
}

/// <summary>
/// The bone stage: hooks the render call Slappy &amp; Grabby and Customize+ edit bones from, after animation has posed the
/// characters, and runs PoseKit's body writers there (the body pipeline, and the stage-0 tests in Debug builds). Writes nothing while logged out or between areas, or while Slappy &amp; Grabby is enabled, and
/// switches itself off for the session on the first failure.
/// </summary>
public sealed unsafe class BoneStage : IDisposable
{
    /// Slappy &amp; Grabby's call site of the render function (see design.md, "Signature result").
    private const string CallSite = "E8 ?? ?? ?? ?? 48 81 C3 ?? ?? ?? ?? BF ?? ?? ?? ?? 33 ED";
    private const string SlappyName = "GrabbySlappy";
    private const long ReportMs = 5000;

    private delegate nint RenderDelegate(nint a1, nint a2, nint a3, int a4);

    private readonly List<IBoneWriter> writers = [];
    private readonly ConcurrentQueue<Action> afterDraw = new();
    private Hook<RenderDelegate>? hook;
    private nint target;

    // Decided on the framework thread, read on the render call's.
    private volatile bool steady;
    private volatile bool slappyEnabled;
    private volatile bool failed;
    private volatile string? failure;
    private bool failureSaid;
    private bool? slappySaid;

    // Statistics for the test: calls per framework frame, threads, zone changes survived.
    private int frameworkThread;
    private int calls;
    private int writes;
    private int frames;
    private int otherThreadCalls;
    private int lastRenderThread;
    private int zoneChanges;
    private long reportAt;
    private bool wasSteady;

    public BoneStage()
    {
        // Task 1.1: the signature is checked at load (without hooking), so the log always says whether it still matches.
        try
        {
            var found = Plugin.SigScanner.ScanAllText(CallSite);
            var module = Plugin.SigScanner.Module.BaseAddress;
            if (found.Length == 1)
            {
                target = found[0] + 5 + *(int*)(found[0] + 1);
                SignatureStatus = $"found once: call +{found[0] - module:X}, function +{target - module:X}";
            }
            else
                SignatureStatus = $"found {found.Length} times instead of once; not available";
        }
        catch (Exception ex)
        {
            SignatureStatus = $"not found ({ex.Message}); not available";
        }
        Plugin.Log.Information($"[body] render call signature {SignatureStatus}");
    }

    public string SignatureStatus { get; }
    public bool Available => target != 0;
    public bool Running => hook is { IsEnabled: true };
    public bool Failed => failed;
    public string? Failure => failure;
    public bool SteppingAside => slappyEnabled;
    public bool Steady => steady;

    /// Render calls in the last report period per framework frame, and how many of those wrote anything.
    public float CallsPerFrame { get; private set; }
    public float WritesPerFrame { get; private set; }
    public string Threads { get; private set; } = "";
    public int ZoneChanges => zoneChanges;
    public bool LogStats { get; set; }

    public void Add(IBoneWriter writer) => writers.Add(writer);

    /// Runs <paramref name="action"/> after the next drawn frame (or now, when the stage isn't hooked, so nothing waits forever).
    public void AfterNextDraw(Action action)
    {
        if (!Running)
        {
            action();
            return;
        }
        afterDraw.Enqueue(action);
    }

    public bool Start()
    {
        if (failed)
        {
            Print("The bone stage failed earlier and stays off until PoseKit is reloaded.");
            return false;
        }
        if (Running) return true;
        if (!Available)
        {
            Print($"The bone stage isn't available: the render call was {SignatureStatus}.");
            return false;
        }
        try
        {
            hook ??= Plugin.GameInteropProvider.HookFromAddress<RenderDelegate>(target, Detour);
            frameworkThread = Environment.CurrentManagedThreadId;
            (calls, writes, frames, otherThreadCalls, zoneChanges) = (0, 0, 0, 0, 0);
            reportAt = Environment.TickCount64 + ReportMs;
            Refresh();
            hook.Enable();
            Plugin.Log.Information($"[body] bone stage on, hooking +{target - Plugin.SigScanner.Module.BaseAddress:X}");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "[body] The render hook couldn't be created.");
            Print("The bone stage couldn't hook the render call. See /xllog.");
            return false;
        }
    }

    /// Unhooks once nothing is left to remove after a draw.
    public void Stop()
    {
        if (!Running) return;
        hook!.Disable();
        while (afterDraw.TryDequeue(out var action)) RunSafely(action);
        Plugin.Log.Information("[body] bone stage off");
    }

    public void Dispose()
    {
        Stop();
        hook?.Dispose();
        hook = null;
    }

    /// Framework thread: what the render call needs to know, the step-aside notice, the failure notice and the stats.
    public void Tick()
    {
        if (!Running) return;
        Refresh();
        frames++;

        if (failure != null && !failureSaid)
        {
            failureSaid = true;
            Print("The bone stage failed and switched itself off until PoseKit is reloaded. See /xllog (\"[body]\").");
        }
        if (writers.Any(w => w.Active) && slappySaid != slappyEnabled)
        {
            if (slappySaid != null || slappyEnabled)
                Print(slappyEnabled
                    ? "Slappy & Grabby is on, so PoseKit's body features step aside and change nothing."
                    : "Slappy & Grabby is off, so PoseKit's body features work again.");
            slappySaid = slappyEnabled;
        }

        if (Environment.TickCount64 < reportAt) return;
        reportAt = Environment.TickCount64 + ReportMs;
        var c = Interlocked.Exchange(ref calls, 0);
        var w = Interlocked.Exchange(ref writes, 0);
        var other = Interlocked.Exchange(ref otherThreadCalls, 0);
        CallsPerFrame = frames > 0 ? (float)c / frames : 0;
        WritesPerFrame = frames > 0 ? (float)w / frames : 0;
        Threads = other == 0 ? $"framework thread ({frameworkThread})" : $"{other} of {c} calls on thread {lastRenderThread}, not the framework's ({frameworkThread})";
        if (LogStats)
            Plugin.Log.Information($"[body] {frames} frames: {c} render calls ({CallsPerFrame:F2}/frame), {w} with writes, " +
                                   $"threads: {Threads}, zone changes {zoneChanges}, steady {steady}, Slappy & Grabby {(slappyEnabled ? "on" : "off")}" +
                                   (failure != null ? $", FAILED: {failure}" : ""));
        frames = 0;
    }

    private void Refresh()
    {
        var nowSteady = Plugin.ClientState.IsLoggedIn && !Plugin.Condition[ConditionFlag.LoggingOut] &&
                        !Plugin.Condition[ConditionFlag.BetweenAreas] && !Plugin.Condition[ConditionFlag.BetweenAreas51];
        if (wasSteady && !nowSteady) zoneChanges++;
        wasSteady = nowSteady;
        steady = nowSteady;
        slappyEnabled = SlappyEnabled();
    }

    /// Slappy &amp; Grabby's own answer when it has one; a loaded version without it counts as enabled.
    private static bool SlappyEnabled()
    {
        var loaded = Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == SlappyName && p.IsLoaded);
        if (!loaded) return false;
        try
        {
            return Plugin.PluginInterface.GetIpcSubscriber<bool>("GrabbySlappy.IsEnabled").InvokeFunc();
        }
        catch (Exception)
        {
            return true;
        }
    }

    private nint Detour(nint a1, nint a2, nint a3, int a4)
    {
        Interlocked.Increment(ref calls);
        var thread = Environment.CurrentManagedThreadId;
        if (thread != frameworkThread)
        {
            Interlocked.Increment(ref otherThreadCalls);
            lastRenderThread = thread;
        }

        var wrote = false;
        if (!failed && steady && !slappyEnabled)
        {
            try
            {
                foreach (var writer in writers)
                {
                    if (!writer.Active) continue;
                    writer.BeforeDraw();
                    wrote = true;
                }
            }
            catch (Exception ex)
            {
                failed = true;
                failure = ex.Message;
                Plugin.Log.Error(ex, "[body] The bone stage failed; it writes nothing more this session.");
            }
        }
        if (wrote) Interlocked.Increment(ref writes);

        var result = hook!.Original(a1, a2, a3, a4);

        // Anything PoseKit created goes only now, once every plugin is done with this frame's bones (S&G: removing a
        // stand-in earlier crashed Customize+, which still had it in its list).
        if (wrote)
            foreach (var writer in writers)
                if (writer.Active) RunSafely(writer.AfterDraw);
        while (afterDraw.TryDequeue(out var action)) RunSafely(action);
        return result;
    }

    private static void RunSafely(Action action)
    {
        try { action(); }
        catch (Exception ex) { Plugin.Log.Warning($"[body] after-draw step failed: {ex.Message}"); }
    }

    private static void Print(string message) => Plugin.ChatGui.Print($"[PoseKit] {message}");
}
