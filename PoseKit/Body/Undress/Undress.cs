using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using PoseKit.Body.Slaps;

namespace PoseKit.Body.Undress;

/// <summary>
/// Undressing: with a hand placed on someone or on oneself (Slap's grab), Undress takes off what's worn where that hand
/// is: headwear, top, gloves, legwear or shoes, by setting that slot to nothing in Glamourer. On oneself at once. The
/// partner is asked first, and on yes it is their own game that does it to their own character, so it is their
/// Glamourer and their choice, and whoever syncs with them sees it as they do. What was worn is remembered the first
/// time, and Redress puts it all back. Framework and interface threads.
/// </summary>
/// <remarks>
/// Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Undress.cs (which piece a hand is on, TakeOff,
/// Redress, the ask). Left out: its underwear layer and the pieces picked to wear instead, and partial undressing through
/// a mod's own options (PartialUndress.cs). PoseKit's own: only the paired partner can ask, an answer is for that one
/// piece (there is no "always"), and the ask is a small window.
/// Events: `ud &lt;slot|99&gt;` (may I take that off you; 99: get dressed again), `ua &lt;0|1&gt;` (the answer).
/// </remarks>
public sealed class Undress
{
    // Glamourer's slots.
    private static readonly (int Slot, string Name)[] Slots = [(3, "headwear"), (4, "top"), (5, "gloves"), (7, "legwear"), (8, "shoes")];
    private const int Redress = 99;
    private const double AskFor = 40, DenyFor = 15;

    private readonly Configuration config;
    private readonly BodySync sync;
    private readonly Slaps.Slaps slaps;
    private readonly Func<(nint Actor, string Name)> partnerOf;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private string? dressedState;
    private string dressedFor = "";
    private int asking = -1;
    private double askedAt, deniedUntil;

    /// The partner asks to take something off: a sound for it.
    public event Action? Asked;

    public Undress(Configuration config, BodySync sync, Slaps.Slaps slaps, Func<(nint Actor, string Name)> partnerOf)
    {
        this.config = config;
        this.sync = sync;
        this.slaps = slaps;
        this.partnerOf = partnerOf;
        sync.OnEvent("ud", args =>
        {
            if (args.Length < 1 || !int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var slot)) return;
            if (slot != Redress && !Known(slot)) return;
            if (!config.UndressOn || clock.Elapsed.TotalSeconds < deniedUntil)
            {
                sync.SendEvent("ua", "0");
                return;
            }
            asking = slot;
            askedAt = clock.Elapsed.TotalSeconds;
            Plugin.ChatGui.Print($"[PoseKit] {partnerOf().Name} wants to {(slot == Redress ? "dress you again" : $"take off your {NameOf(slot)}")}.");
            Asked?.Invoke();
        });
        sync.OnEvent("ua", args =>
            Plugin.ChatGui.Print(args.Length > 0 && args[0] == "1" ? $"[PoseKit] {partnerOf().Name} said yes." : $"[PoseKit] {partnerOf().Name} said no."));
    }

    private static string NameOf(int slot)
    {
        foreach (var s in Slots)
            if (s.Slot == slot) return s.Name;
        return "clothes";
    }

    private static bool Known(int slot)
    {
        foreach (var s in Slots)
            if (s.Slot == slot) return true;
        return false;
    }

    /// Undress (a key, the round menu, <c>/posekit undress</c>): the piece under the hand placed last.
    public void TakeOffUnderHand()
    {
        if (!config.UndressOn)
        {
            Plugin.ChatGui.Print("[PoseKit] Undressing is off: Settings > Body > Hands and mouth > Slaps and grabs.");
            return;
        }
        if (Plugin.ObjectTable.LocalPlayer is not { } self || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) return;
        if (slaps.LastHeld() is not { } held)
        {
            Plugin.ChatGui.Print("[PoseKit] Put a hand where the clothes should come off first: with Slap on, hold on that spot and let go with Ctrl held.");
            return;
        }
        if (!SlotOf(held.On, held.Kind, held.Spot, out var slot)) return;
        if (held.On == self.Address)
        {
            TakeOff(slot, "you");
            return;
        }
        var (partner, name) = partnerOf();
        if (partner == 0 || held.On != partner)
        {
            Plugin.ChatGui.Print("[PoseKit] Only yourself and your paired partner can be undressed.");
            return;
        }
        sync.SendEvent("ud", slot.ToString(CultureInfo.InvariantCulture));
        Plugin.ChatGui.Print($"[PoseKit] Asked {name} to take off their {NameOf(slot)}.");
    }

    /// Redress: this player's own clothes back on; with <paramref name="partner"/>, the partner is asked to.
    public void DressAgain(bool partner)
    {
        if (!partner)
        {
            PutBack();
            return;
        }
        var (actor, name) = partnerOf();
        if (actor == 0)
        {
            Plugin.ChatGui.Print("[PoseKit] No paired partner near to dress again.");
            return;
        }
        sync.SendEvent("ud", Redress.ToString(CultureInfo.InvariantCulture));
        Plugin.ChatGui.Print($"[PoseKit] Asked {name} to get dressed again.");
    }

    /// Which piece a hand is on: by the part it holds, else by where on the body it rests against that body's own bones
    /// (S&amp;G's UndressSlotOf).
    private static bool SlotOf(nint actor, SlapKind? kind, Vector3 spot, out int slot)
    {
        slot = 4;
        if (kind == SlapKind.Breasts) return true;
        if (kind is SlapKind.Butt or SlapKind.Thighs or SlapKind.Penis or SlapKind.Balls)
        {
            slot = 7;
            return true;
        }
        if (Body.ForReading(actor) is not { } body || !float.IsFinite(spot.X + spot.Y + spot.Z)) return false;
        if (!body.Read("j_kubi", out var neck, out _) || !body.Read("j_kosi", out var pelvis, out _)) return false;
        foreach (var bone in new[] { "j_te_l", "j_te_r" })
            if (body.Read(bone, out var wrist, out _) && Vector3.Distance(wrist, spot) < 0.13f)
            {
                slot = 5;
                return true;
            }
        if (spot.Y > neck.Y + 0.03f)
        {
            slot = 3;
            return true;
        }
        var shin = body.Read("j_asi_c_l", out var calf, out _) ? calf.Y : pelvis.Y * 0.3f;
        slot = spot.Y < shin ? 8 : spot.Y < pelvis.Y + 0.02f ? 7 : 4;
        return true;
    }

    // ---------------------------------------------------------------- Glamourer (this player's own character only)

    /// That piece off this player's own character, what was worn remembered first.
    private void TakeOff(int slot, string by)
    {
        if (!Known(slot) || Plugin.ObjectTable.LocalPlayer is not { } self) return;
        // Another character than the one undressed: what that one wore isn't this one's to put on.
        var who = $"{self.Name.TextValue}@{self.HomeWorld.RowId}";
        if (dressedFor != who) (dressedFor, dressedState) = (who, null);
        try
        {
            var index = (int)self.ObjectIndex;
            if (dressedState == null)
            {
                var (code, state) = Plugin.PluginInterface.GetIpcSubscriber<int, uint, (int, string?)>("Glamourer.GetStateBase64").InvokeFunc(index, 0u);
                if (code == 0 && !string.IsNullOrEmpty(state)) dressedState = state;
            }
            // Nothing, without dye; "once": a manual change, as if picked in Glamourer by hand.
            var result = Plugin.PluginInterface.GetIpcSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int>("Glamourer.SetItem.V3")
                .InvokeFunc(index, (byte)slot, 0UL, new List<byte> { 0, 0 }, 0u, 1UL);
            Plugin.ChatGui.Print(result == 0
                ? $"[PoseKit] Your {NameOf(slot)} came off ({by}). /posekit redress puts everything back."
                : $"[PoseKit] Glamourer couldn't take your {NameOf(slot)} off (code {result}).");
        }
        catch (Exception ex)
        {
            Plugin.ChatGui.PrintError("[PoseKit] Undressing needs Glamourer: it isn't there, or is too old.");
            Plugin.Log.Warning($"[undress] Glamourer: {ex.Message}");
        }
    }

    private void PutBack()
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } self) return;
        if (dressedState == null || dressedFor != $"{self.Name.TextValue}@{self.HomeWorld.RowId}")
        {
            Plugin.ChatGui.Print("[PoseKit] Nothing was taken off: nothing to put back.");
            return;
        }
        try
        {
            // Once, and equipment only: the character's looks aren't touched.
            var result = Plugin.PluginInterface.GetIpcSubscriber<object, int, uint, ulong, int>("Glamourer.ApplyState").InvokeFunc(dressedState, (int)self.ObjectIndex, 0u, 0x01UL | 0x02UL);
            if (result == 0)
            {
                dressedState = null;
                Plugin.ChatGui.Print("[PoseKit] Dressed again.");
            }
            else Plugin.ChatGui.Print($"[PoseKit] Glamourer couldn't put it back (code {result}): its own revert does.");
        }
        catch (Exception ex)
        {
            Plugin.ChatGui.PrintError("[PoseKit] Redressing needs Glamourer: it isn't there.");
            Plugin.Log.Warning($"[undress] Glamourer: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- the ask

    /// The partner's ask, answered here. Through <c>Plugin.DrawInterface</c>.
    public void Draw()
    {
        if (asking < 0) return;
        var now = clock.Elapsed.TotalSeconds;
        if (now - askedAt > AskFor || partnerOf().Actor == 0)
        {
            asking = -1;
            return;
        }
        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos + new Vector2(viewport.Size.X / 2, viewport.Size.Y * 0.3f), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        if (ImGui.Begin("PoseKit###PoseKitUndressAsk", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var name = partnerOf().Name is { Length: > 0 } n ? n : "Your partner";
            ImGui.TextUnformatted(asking == Redress ? $"{name} wants to dress you again." : $"{name} wants to take off your {NameOf(asking)}.");
            if (ImGui.Button("Allow##PoseKitUndressYes", new Vector2(110 * ImGuiHelpers.GlobalScale, 0)))
            {
                var slot = asking;
                asking = -1;
                sync.SendEvent("ua", "1");
                if (slot == Redress) PutBack();
                else TakeOff(slot, name);
            }
            ImGui.SameLine();
            if (ImGui.Button("Refuse##PoseKitUndressNo", new Vector2(110 * ImGuiHelpers.GlobalScale, 0)))
            {
                asking = -1;
                deniedUntil = now + DenyFor;
                sync.SendEvent("ua", "0");
            }
        }
        ImGui.End();
    }
}
