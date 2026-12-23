using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace PoseKit.Input;

/// <summary>
/// The mouse wheel taken from the game while something of ours wants it (the crouch key held): a subclass on the game's
/// window, as the game reads its mouse from its messages. Anything else is passed on untouched.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby's PhoneMouse.cs (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static class WheelHook
{
    private delegate nint SubclassProc(nint window, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint window, SubclassProc proc, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc proc, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nint wParam, nint lParam);

    private const uint WmMouseWheel = 0x020A;
    private const nuint Id = 0x504B4954;

    // Static: if it couldn't be taken off the window on unload, it's kept alive passing everything on, never a call into
    // freed code.
    private static SubclassProc? proc;
    private static nint window;
    private static int turns;
    private static volatile bool wanted;

    /// While true the wheel is ours and the camera doesn't zoom.
    public static bool Wanted
    {
        get => wanted;
        set => wanted = value;
    }

    /// Wheel notches since last asked (above 0: away from the player).
    public static float Take() => Interlocked.Exchange(ref turns, 0) / 120f;

    /// On the framework thread, which owns the window: put on once, and not tried again after a failure.
    public static unsafe void Ensure()
    {
        if (proc != null) return;
        var made = new SubclassProc(Detour);
        proc = made;
        try
        {
            var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
            var handle = framework != null && framework->GameWindow != null ? framework->GameWindow->WindowHandle : 0;
            if (handle == 0)
            {
                proc = null;
                return;
            }
            if (SetWindowSubclass(handle, made, Id, 0)) window = handle;
            else Plugin.Log.Warning("[wheel] couldn't watch the mouse wheel");
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"[wheel] couldn't watch the mouse wheel ({ex.Message})");
        }
    }

    /// On unload: taken off on the thread that put it on.
    public static void Stop()
    {
        wanted = false;
        if (proc == null || window == 0)
        {
            proc = null;
            return;
        }
        var had = proc;
        var from = window;
        try
        {
            var task = Plugin.Framework.RunOnFrameworkThread(() => RemoveWindowSubclass(from, had, Id));
            if (task.Wait(2000) && task.Result)
            {
                window = 0;
                proc = null;
                Plugin.Log.Debug("[wheel] the mouse wheel watch is off");
                return;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"[wheel] {ex.Message}");
        }
        GCHandle.Alloc(had);
        Plugin.Log.Warning("[wheel] the mouse wheel watch couldn't be taken off, left passing everything on");
    }

    private static nint Detour(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == WmMouseWheel && wanted)
        {
            Interlocked.Add(ref turns, (short)(((long)wParam >> 16) & 0xFFFF));
            return 0;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
}
