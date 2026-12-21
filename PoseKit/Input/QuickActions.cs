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
        new("MainWindow", "Main window", plugin.ToggleMainUi),
        new("QuickLibrary", "Quick library", plugin.ToggleQuickLibrary),
        new("Resync", "Resync", () => plugin.EmoteSync.Sync()),
        new("SyncPartner", "Sync with partner", plugin.LoopSync.Press),
        new("LineUp", "Line up", plugin.LineUp.Press),
        new("Dps", "DPS window", plugin.ToggleDps),
        new("ResetOffset", "Reset offset", plugin.ResetOffset),
        new("Unlock", "Unlock movement", plugin.UnlockMovement),
        new("Freecam", "Freecam", plugin.ToggleFreecam),
        new("ClearScreen", "Clear screen", plugin.Screen.Toggle),
        new("Climax", "Climax", () => plugin.Climax.Heart()),
        new("Cum", "Cum (alone)", () => plugin.Climax.ComeAlone()),
        new("AimedCum", "Aimed cum", () => plugin.ClimaxBar.BeginAim()),
        new("CleanUp", "Clean up cum", () => plugin.Climax.CleanUp()),
        new("PushOut", "Push out", () => plugin.Fluids.PushOut()),
        new("ShootMilk", "Shoot milk", () => plugin.Fluids.ShootMilk()),
        new("Milking", "Milking (yourself)", plugin.Milking.ToggleSelf),
        new("MilkPartner", "Milk your partner", plugin.Milking.TogglePartner),
        new("Pee", "Pee", () => plugin.Fluids.Pee()),
        new("AimedPee", "Aimed pee", () => plugin.ClimaxBar.BeginPeeAim()),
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

    /// In the game's chat or another of its text fields, or in one of a plugin's.
    private static unsafe bool IsTyping()
    {
        if (ImGui.GetIO().WantTextInput) return true;
        var module = RaptureAtkModule.Instance();
        return module != null && module->IsTextInputActive();
    }
}
