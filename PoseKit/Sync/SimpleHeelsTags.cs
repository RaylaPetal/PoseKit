using System;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace PoseKit.Sync;

/// <summary>
/// SimpleHeels' tag IPC (API 2.x), as Cummy uses it. Tags on object 0 (the local player) are reported to sync services
/// (Lightless, Mare), which deliver them to the players they sync with; other players' tags are read locally. A missing
/// or unsupported SimpleHeels reads as unavailable. Separate from <see cref="SimpleHeelsBridge"/>, which only applies
/// offsets. Framework thread.
/// </summary>
public sealed class SimpleHeelsTags : IDisposable
{
    private const int SupportedMajorVersion = 2;
    private const int LocalPlayer = 0;

    private readonly IDalamudPluginInterface pi;
    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<int, string, string, object?> setTag;
    private readonly ICallGateSubscriber<int, string, string?> getTag;
    private readonly ICallGateSubscriber<int, string, object?> removeTag;

    public SimpleHeelsTags(IDalamudPluginInterface pi)
    {
        this.pi = pi;
        apiVersion = pi.GetIpcSubscriber<(int, int)>("SimpleHeels.ApiVersion");
        setTag = pi.GetIpcSubscriber<int, string, string, object?>("SimpleHeels.SetTag");
        getTag = pi.GetIpcSubscriber<int, string, string?>("SimpleHeels.GetTag");
        removeTag = pi.GetIpcSubscriber<int, string, object?>("SimpleHeels.RemoveTag");
        pi.ActivePluginsChanged += OnPluginsChanged;
        Refresh();
    }

    public bool IsAvailable { get; private set; }

    /// SimpleHeels appeared (or came back), so tags this client publishes have to be written again.
    public event Action? BecameAvailable;

    public void Dispose() => pi.ActivePluginsChanged -= OnPluginsChanged;

    private void OnPluginsChanged(IActivePluginsChangedEventArgs args) => Plugin.Framework.RunOnFrameworkThread(Refresh);

    private void Refresh()
    {
        var was = IsAvailable;
        try
        {
            var (major, minor) = apiVersion.InvokeFunc();
            IsAvailable = major == SupportedMajorVersion;
            if (!was && !IsAvailable)
                Plugin.Log.Information($"[PoseKit] SimpleHeels tag IPC {major}.{minor} isn't supported (need {SupportedMajorVersion}.x).");
        }
        catch
        {
            IsAvailable = false;
        }
        if (IsAvailable && !was) BecameAvailable?.Invoke();
    }

    /// Writes the local player's <paramref name="key"/> tag, or removes it when <paramref name="value"/> is null.
    /// False when it couldn't be written.
    public bool Write(string key, string? value)
    {
        if (!IsAvailable) return false;
        try
        {
            if (value is null) removeTag.InvokeAction(LocalPlayer, key);
            else setTag.InvokeAction(LocalPlayer, key, value);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[PoseKit] SimpleHeels tag write failed: {ex.Message}");
            return false;
        }
    }

    /// Another player's <paramref name="key"/> tag (or your own, at index 0), or null when they have none.
    public string? Read(int objectIndex, string key)
    {
        if (!IsAvailable) return null;
        try
        {
            return getTag.InvokeFunc(objectIndex, key);
        }
        catch
        {
            return null;
        }
    }
}
