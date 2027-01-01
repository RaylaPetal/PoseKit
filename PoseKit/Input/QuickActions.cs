using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace PoseKit.Input;

/// <summary>Something an optional key can do. Id is what the settings file knows it by.</summary>
public sealed record QuickAction(string Id, string Name, Action Run);

/// <summary>
/// The optional keys. Each runs what its button or command runs, so refusals and messages are the same. The key isn't
/// taken from the game, which still acts on it too.
/// </summary>
public sealed class QuickActions(Plugin plugin)
{
    private readonly KeyWatcher watcher = new();

    /// Settings draws this list, so a new action only needs a line here.
    public IReadOnlyList<QuickAction> All { get; } =
    [
        // The library is the main window now. Both IDs stay, so a key saved for either still works.
        new("MainWindow", "PoseKit window", plugin.ToggleMainUi),
        new("QuickLibrary", "PoseKit window (second key)", plugin.ToggleQuickLibrary),
        new("Resync", "Resync", () => plugin.EmoteSync.Sync()),
        new("SyncPartner", "Sync with partner", plugin.LoopSync.Press),
        new("LineUp", "Line up", plugin.LineUp.Press),
        new("BoneAlign", "Bone Align", () => Align(plugin)),
        new("ResetOffset", "Reset offset", plugin.ResetOffset),
        new("Unlock", "Unlock movement", plugin.UnlockMovement),
        new("Freecam", "Freecam", plugin.ToggleFreecam),
        new("ClearScreen", "Clear screen", plugin.Screen.Toggle),
    ];

    public void Tick()
    {
        var combos = plugin.Configuration.QuickKeys;
        if (combos.Count == 0) return;

        var state = Plugin.KeyState;
        var down = new KeysDown(state[VirtualKey.CONTROL], state[VirtualKey.SHIFT], state[VirtualKey.MENU],
            key => state.IsVirtualKeyValid(key) && state[key]);
        foreach (var id in watcher.Update(down, combos, IsTyping()))
            All.FirstOrDefault(a => a.Id == id)?.Run();
    }

    /// Bone Align says why it won't start only in its panel, which may be closed.
    private static void Align(Plugin plugin)
    {
        if (!plugin.BoneAlignOffered)
        {
            Plugin.ChatGui.Print("[PoseKit] Bone Align is off while Slappy & Grabby is installed.");
            return;
        }
        var align = plugin.BoneAlign;
        if (align.IsAligning) return;
        align.Start(Bones.AlignRequest.FromConfiguration(plugin.Configuration));
        if (!align.IsAligning && align.Status.Length > 0)
            Plugin.ChatGui.PrintError($"[PoseKit] {align.Status}");
    }

    /// In the game's chat or another of its text fields, or in one of a plugin's.
    private static unsafe bool IsTyping()
    {
        if (ImGui.GetIO().WantTextInput) return true;
        var module = RaptureAtkModule.Instance();
        return module != null && module->IsTextInputActive();
    }
}
