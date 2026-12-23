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
        new("Hug", "Hug your partner", plugin.Hug.Toggle),
        new("Kiss", "Kiss your partner", plugin.Kiss.Toggle),
        new("Limp", "Limp limbs on or off", plugin.Limp.Toggle),
        new("Slap", "Slap on or off", plugin.Slaps.Toggle),
        new("Undress", "Undress where your hand is", () => plugin.Undress.TakeOffUnderHand()),
        new("Redress", "Get dressed again", () => plugin.Undress.DressAgain(false)),
        new("Remote", "Toy remote", plugin.ToggleRemote),
        new("RemoteStop", "Stop every toy remote", () => plugin.ToyRemote.StopAll()),
        new("Toybox", "Toybox", plugin.ToggleToybox),
        new("Companions", "Companions", plugin.ToggleCompanions),
        new("ToyboxMotion", "Toybox: motion on or off", () => plugin.Toybox.ToggleMotion()),
        new("ToyboxStop", "Toybox: put the toys away", () => plugin.Toybox.PutAway()),
        new("ToysStop", "Stop all toys", () => plugin.RealToys.Panic("the stop key")),
        new(CrouchHold, "Crouch (hold, with the mouse wheel)", () => { }),
        new("CrouchLower", "Crouch lower", () => plugin.BodyCrouch.Notch(1f)),
        new("CrouchHigher", "Crouch higher", () => plugin.BodyCrouch.Notch(-1f)),
    ];

    /// The one key that's held rather than pressed: with it down, the mouse wheel crouches and doesn't zoom.
    public const string CrouchHold = "CrouchHold";

    public void Tick()
    {
        var combos = plugin.Configuration.QuickKeys;
        if (combos.Count == 0 || !combos.ContainsKey(CrouchHold))
        {
            Input.WheelHook.Wanted = false;
            plugin.BodyCrouch.Hand(false, 0f);
        }
        if (combos.Count == 0) return;

        var state = Plugin.KeyState;
        var down = new KeysDown(state[VirtualKey.CONTROL], state[VirtualKey.SHIFT], state[VirtualKey.MENU],
            key => state.IsVirtualKeyValid(key) && state[key]);
        var typing = IsTyping();
        if (combos.TryGetValue(CrouchHold, out var crouch))
        {
            var held = !typing && crouch.IsHeld(down) && plugin.Configuration.DpsOn;
            if (held) Input.WheelHook.Ensure();
            Input.WheelHook.Wanted = held;
            plugin.BodyCrouch.Hand(held, Input.WheelHook.Take());
        }
        foreach (var id in watcher.Update(down, combos, typing))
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
