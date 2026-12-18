using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace PoseKit.Body.Sounds;

/// <summary>
/// Which output device the game's own sound is on, read straight from Windows' audio: each device's sessions, which process
/// each is and whether it's playing. By hand rather than with NAudio's session classes: those sign up for notices as they're
/// made, and where the audio lacks that (Wine) their clean-up throws on the garbage collector's thread and takes the game
/// down. Never asked under Wine, whose host moves PoseKit's sound along with the game's anyway.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): AudioSessions.cs, and Sounds.cs's
/// controllers.</remarks>
internal static class GameOutput
{
    private const uint ClsctxAll = 0x17;
    private static readonly Guid ClsidDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    /// A controller's own speaker or haptics: the game plays its rumble there, not its sound.
    private static readonly string[] ControllerWords = ["wireless controller", "dualsense", "dualshock", "controller", "xbox", "gamepad", "haptic"];

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IDeviceCollection? devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IAudioDevice? device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? made);
        [PreserveSig] int OpenPropertyStore(uint access, out nint store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(nint sessionGuid, uint flags, out nint control);
        [PreserveSig] int GetSimpleAudioVolume(nint sessionGuid, uint flags, out nint volume);
        [PreserveSig] int GetSessionEnumerator(out ISessionEnumerator? sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out nint name);
        [PreserveSig] int SetDisplayName(nint name, nint context);
        [PreserveSig] int GetIconPath(out nint path);
        [PreserveSig] int SetIconPath(nint path, nint context);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(ref Guid grouping, nint context);
        [PreserveSig] int RegisterAudioSessionNotification(nint client);
        [PreserveSig] int UnregisterAudioSessionNotification(nint client);
        [PreserveSig] int GetSessionIdentifier(out nint id);
        [PreserveSig] int GetSessionInstanceIdentifier(out nint id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    private static void LetGo(object? com)
    {
        if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
    }

    private static HashSet<string> Controllers()
    {
        var found = new HashSet<string>();
        using var devices = new MMDeviceEnumerator();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device)
            {
                try
                {
                    var name = $"{device.FriendlyName} {device.DeviceFriendlyName}";
                    if (Array.Exists(ControllerWords, word => name.Contains(word, StringComparison.OrdinalIgnoreCase))) found.Add(device.ID);
                }
                catch (Exception)
                {
                    // A device that won't say its name isn't known to be a controller.
                }
            }
        return found;
    }

    /// The id of the device the game plays on, where this process has sound going. PoseKit's counts too, on the device it's on
    /// (<paramref name="ours"/>), so another one with sound of this process is where the game went; none: ours, or empty for
    /// the default. Throws if the devices can't be read at all. Not on the game's thread.
    public static string Find(string ours)
    {
        var skip = Controllers();
        object? made = null;
        IDeviceCollection? devices = null;
        string? found = null;
        bool oursActive = false, readAny = false;
        try
        {
            made = Type.GetTypeFromCLSID(ClsidDeviceEnumerator, false) is { } type ? Activator.CreateInstance(type) : null;
            if (made is not IDeviceEnumerator enumerator || enumerator.EnumAudioEndpoints(0, 1, out devices) != 0 || devices == null ||
                devices.GetCount(out var count) != 0) throw new InvalidOperationException("the devices couldn't be listed");
            for (uint d = 0; d < count && d < 64; d++)
            {
                IAudioDevice? device = null;
                object? managerObject = null;
                ISessionEnumerator? sessions = null;
                try
                {
                    if (devices.Item(d, out device) != 0 || device == null || device.GetId(out var id) != 0 || string.IsNullOrEmpty(id) || skip.Contains(id)) continue;
                    var iid = IidSessionManager2;
                    if (device.Activate(ref iid, ClsctxAll, 0, out managerObject) != 0 || managerObject is not ISessionManager2 manager ||
                        manager.GetSessionEnumerator(out sessions) != 0 || sessions == null || sessions.GetCount(out var sessionCount) != 0) continue;
                    readAny = true;
                    if (!Playing(sessions, sessionCount)) continue;
                    if (id == ours) oursActive = true;
                    else found ??= id;
                }
                finally
                {
                    LetGo(sessions);
                    LetGo(managerObject);
                    LetGo(device);
                }
            }
        }
        finally
        {
            LetGo(devices);
            LetGo(made);
        }
        if (!readAny) throw new InvalidOperationException("no device's sound could be read");
        return found ?? (oursActive ? ours : "");
    }

    private static bool Playing(ISessionEnumerator sessions, int count)
    {
        for (var i = 0; i < count && i < 256; i++)
        {
            object? session = null;
            try
            {
                if (sessions.GetSession(i, out session) == 0 && session is ISessionControl2 control && control.GetProcessId(out var owner) == 0 &&
                    owner == (uint)Environment.ProcessId && control.GetState(out var state) == 0 && state == 1) return true;
            }
            finally
            {
                LetGo(session);
            }
        }
        return false;
    }
}
