using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body.Companions;

/// <summary>
/// A companion's look from a character file: read in the background, its mods through a Penumbra temporary collection of
/// that companion's own, what it wears and its body through Glamourer, its sizes through Customize+ (when that's there).
/// The companion gets a name of its own first, since those plugins go by name: without one the look would land on the
/// player. Everything is taken off and the unpacked files deleted when the companion goes.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby's Actors.cs (UpdateActorLook, ActorLookDrop, NameActor; GPL-3.0).</remarks>
internal sealed unsafe class Looks : IDisposable
{
    private const string ModTag = "PoseKitCompanionLook";
    private static readonly string[] Names = ["Companion One", "Companion Two", "Companion Three", "Companion Four", "Companion Five", "Companion Six"];

    public sealed class FileLook
    {
        public required string File;
        public required string Folder;
        public required McdfLook Read;
        public string Name = "";
        public Guid Collection, Sizes;
        public int Stage;
        public double Since;
        public bool Again;
    }

    private readonly CreateTemporaryCollection createCollection = new(Plugin.PluginInterface);
    private readonly AddTemporaryMod addMod = new(Plugin.PluginInterface);
    private readonly AssignTemporaryCollection assignCollection = new(Plugin.PluginInterface);
    private readonly DeleteTemporaryCollection deleteCollection = new(Plugin.PluginInterface);
    private readonly string parent = Path.Combine(Plugin.PluginInterface.GetPluginConfigDirectory(), "looks");
    private readonly List<(string File, string Folder, Task<McdfLook> Reading)> reading = [];
    private static double Now => Environment.TickCount64 / 1000.0;

    public Looks()
    {
        // What an earlier session left behind.
        Task.Run(Sweep);
    }

    private void Sweep()
    {
        try
        {
            if (!Directory.Exists(parent)) return;
            foreach (var folder in Directory.GetDirectories(parent, "look_*")) McdfReader.DeleteFolder(parent, folder);
        }
        catch (Exception)
        {
            // Nothing to sweep, or not ours to.
        }
    }

    private static bool Loaded(string name) => Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == name && p.IsLoaded);

    /// A file's look needs Penumbra (its mods) and Glamourer (what it wears and its body); Customize+ only for its sizes.
    public bool Available => Loaded("Penumbra") && Loaded("Glamourer");
    public string Missing => !Loaded("Penumbra") ? "Penumbra" : "Glamourer";
    public bool Busy => reading.Count > 0;

    /// Starts reading a file; <see cref="Poll"/> gives the look or says why not.
    public void Begin(string path)
    {
        var folder = Path.Combine(parent, $"look_{Environment.ProcessId}_{Guid.NewGuid():N}");
        reading.Add((path, folder, Task.Run(() => McdfReader.Load(path, folder))));
    }

    public bool Poll(out FileLook? look, out string? error)
    {
        look = null;
        error = null;
        for (var i = 0; i < reading.Count; i++)
        {
            var (file, folder, task) = reading[i];
            if (!task.IsCompleted) continue;
            reading.RemoveAt(i);
            if (task.IsCompletedSuccessfully)
            {
                look = new FileLook { File = file, Folder = folder, Read = task.Result };
                return true;
            }
            var why = task.Exception?.GetBaseException();
            error = why is InvalidDataException ? why.Message : why is IOException or UnauthorizedAccessException ? "it couldn't be opened" : "it couldn't be read";
            Plugin.Log.Warning($"[companions] look file refused: {why?.Message}");
            // Whatever was unpacked before it failed.
            Task.Run(() => McdfReader.DeleteFolder(parent, folder));
            return true;
        }
        return false;
    }

    /// Before it's drawn: a name of its own, then its mods in a collection that is this companion's alone.
    public void Wear(Companion c, ushort index, IReadOnlyList<Companion> others)
    {
        if (c.Look is not { } look || c.Address == 0 || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        var name = Names.FirstOrDefault(n => !string.Equals(n, me.Name.TextValue, StringComparison.OrdinalIgnoreCase) && others.All(o => o == c || o.Look?.Name != n));
        if (name == null || !NameIt(c.Address, me.Address, name))
        {
            look.Stage = 3;
            c.Status = "couldn't be set up for a look of its own: shown as you";
            return;
        }
        look.Name = name;
        // What Glamourer kept for that name before, or that look comes back on this one.
        try { Plugin.PluginInterface.GetIpcSubscriber<string, ushort, uint, int>("Glamourer.DeletePlayerState").InvokeFunc(name, ushort.MaxValue, 0u); }
        catch (Exception) { /* nothing kept */ }
        try
        {
            var made = createCollection.Invoke("PoseKit", $"PoseKit companion ({name})", out look.Collection);
            if (made == PenumbraApiEc.Success && look.Collection != Guid.Empty)
            {
                var added = addMod.Invoke(ModTag, look.Collection, look.Read.Redirects, look.Read.Manipulations, 0);
                var assigned = assignCollection.Invoke(look.Collection, index, true);
                if (added != PenumbraApiEc.Success || assigned != PenumbraApiEc.Success)
                {
                    c.Status = $"Penumbra didn't take its mods ({added}/{assigned})";
                    Plugin.Log.Warning($"[companions] {c.Name}: Penumbra answered {added}/{assigned} to its look's {look.Read.Redirects.Count} files");
                }
            }
            else Plugin.Log.Warning($"[companions] {c.Name}: Penumbra made no collection for its look ({made})");
        }
        catch (Exception ex)
        {
            c.Status = "Penumbra isn't there: shown without the file's mods";
            Plugin.Log.Warning($"[companions] {c.Name}: Penumbra couldn't take the look's mods: {ex.Message}");
        }
        look.Stage = 2;
        look.Since = Now;
    }

    private static bool NameIt(nint actor, nint self, string name)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            var into = ((GameObject*)actor)->Name;
            if (bytes.Length == 0 || bytes.Length >= into.Length) return false;
            into.Clear();
            bytes.AsSpan().CopyTo(into);
            ((Character*)actor)->HomeWorld = ((Character*)self)->HomeWorld;
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"[companions] no name for it: {ex.Message}");
            return false;
        }
    }

    /// Once it's drawn, and a moment after: what it wears and its body, then its sizes; a second later Glamourer's part
    /// once more, which a redraw may have put something over.
    public void Tick(Companion c)
    {
        if (c.Look is not { Stage: 2 or 3 } look || c.Address == 0 || look.Name.Length == 0) return;
        var obj = (GameObject*)c.Address;
        if (obj->DrawObject == null) return;
        var index = obj->ObjectIndex;
        if (look.Stage == 3)
        {
            if (look.Again || Now - look.Since < 1.0) return;
            look.Again = true;
            Glamour(c, look, index);
            return;
        }
        if (Now - look.Since < 0.4) return;
        var said = new List<string>();
        if (!Glamour(c, look, index)) said.Add("Glamourer wouldn't take its look");
        if (look.Read.CustomizePlus.Length > 0 && Plugin.ObjectTable.LocalPlayer is { } me)
        {
            try
            {
                var (code, profile) = Plugin.PluginInterface.GetIpcSubscriber<ushort, string, (int, Guid?)>("CustomizePlus.Profile.SetTemporaryProfileOnCharacter")
                    .InvokeFunc(index, look.Read.CustomizePlus);
                if (code == 0 && profile is { } put)
                {
                    // Taken for the player after all, and put on them instead: off again at once, never left on them.
                    var (_, mine) = Plugin.PluginInterface.GetIpcSubscriber<ushort, (int, Guid?)>("CustomizePlus.Profile.GetActiveProfileIdOnCharacter").InvokeFunc(me.ObjectIndex);
                    if (mine == put)
                    {
                        Plugin.PluginInterface.GetIpcSubscriber<Guid, int>("CustomizePlus.Profile.DeleteTemporaryProfileByUniqueId").InvokeFunc(put);
                        said.Add("Customize+ took it for you, so its sizes are left off");
                    }
                    else look.Sizes = put;
                }
                else Plugin.Log.Warning($"[companions] {c.Name}: Customize+ answered {code} to its look's sizes");
            }
            catch (Exception ex)
            {
                // No Customize+: shown without its sizes.
                Plugin.Log.Debug($"[companions] {c.Name}: Customize+: {ex.Message}");
            }
        }
        look.Stage = 3;
        look.Since = Now;
        c.Status = said.Count > 0 ? string.Join(", ", said) : $"wearing {Path.GetFileName(look.File)}";
    }

    private static bool Glamour(Companion c, FileLook look, ushort index)
    {
        if (look.Read.Glamourer.Length == 0) return true;
        try
        {
            // What it wears and its body both; not locked, not "once": Glamourer keeps it on through a redraw.
            var answer = Plugin.PluginInterface.GetIpcSubscriber<object, int, uint, ulong, int>("Glamourer.ApplyState").InvokeFunc(look.Read.Glamourer, index, 0u, 6ul);
            if (answer != 0) Plugin.Log.Warning($"[companions] {c.Name}: Glamourer answered {answer} to its look");
            return answer == 0;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"[companions] {c.Name}: Glamourer: {ex.Message}");
            return false;
        }
    }

    /// The look taken off again: its sizes and collection gone, what Glamourer kept forgotten, its files deleted.
    public void TakeOff(Companion c)
    {
        if (c.Look is not { } look) return;
        c.Look = null;
        if (look.Sizes != Guid.Empty)
        {
            try { Plugin.PluginInterface.GetIpcSubscriber<Guid, int>("CustomizePlus.Profile.DeleteTemporaryProfileByUniqueId").InvokeFunc(look.Sizes); }
            catch (Exception) { /* gone with Customize+ */ }
        }
        if (look.Collection != Guid.Empty)
        {
            try { deleteCollection.Invoke(look.Collection); }
            catch (Exception) { /* gone with Penumbra */ }
        }
        if (look.Name.Length > 0)
        {
            try { Plugin.PluginInterface.GetIpcSubscriber<string, ushort, uint, int>("Glamourer.DeletePlayerState").InvokeFunc(look.Name, ushort.MaxValue, 0u); }
            catch (Exception) { /* nothing kept */ }
        }
        var folder = look.Folder;
        Task.Run(() => McdfReader.DeleteFolder(parent, folder));
    }

    public void Dispose()
    {
        foreach (var (_, folder, task) in reading)
            task.ContinueWith(_ => McdfReader.DeleteFolder(parent, folder));
        reading.Clear();
    }
}
