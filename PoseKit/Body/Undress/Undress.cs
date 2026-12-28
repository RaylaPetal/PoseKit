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
    /// Asked of a member: this much over a slot means "put that piece back on".
    private const int DressPiece = 100;
    // Where each piece's point sits on a body: a bone and how far above it (m, by the body's size).
    private static readonly (int Slot, string Bone, float Up)[] Points = [(3, "j_kao", 0.13f), (4, "j_sebo_c", 0f), (5, "j_te_r", 0f), (7, "j_kosi", -0.1f), (8, "j_asi_d_l", 0f)];
    private const double AskFor = 40, DenyFor = 15;

    private readonly Configuration config;
    private readonly BodySync sync;
    private readonly Slaps.Slaps slaps;
    private readonly Func<(nint Actor, string Name)> partnerOf;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private string? dressedState;
    private string dressedFor = "";
    private int asking = -1;
    /// Picking a piece on the screen: 0 not, 1 to take off, 2 to put back.
    private int picking;
    /// What was taken off this player, by slot: the item and its dyes, so one piece can go back on alone.
    private readonly Dictionary<int, (ulong Item, byte Dye, byte Dye2)> removed = [];
    /// Who asked: in a group that may be another member than the picked one, and the answer is theirs.
    private nint asker;
    private string askerName = "";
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
            if (slot != Redress && !Known(slot) && !(slot > DressPiece && Known(slot - DressPiece))) return;
            if (!config.UndressOn || clock.Elapsed.TotalSeconds < deniedUntil)
            {
                sync.SendEventTo(sync.FromActor, "ua", "0");
                return;
            }
            asking = slot;
            asker = sync.FromActor;
            askerName = sync.From?.Name ?? partnerOf().Name;
            askedAt = clock.Elapsed.TotalSeconds;
            Plugin.ChatGui.Print($"[PoseKit] {askerName} wants to {Wants(slot)}.");
            Asked?.Invoke();
        });
        sync.OnEvent("ua", args =>
            Plugin.ChatGui.Print(args.Length > 0 && args[0] == "1" ? $"[PoseKit] {sync.From?.Name ?? partnerOf().Name} said yes." : $"[PoseKit] {sync.From?.Name ?? partnerOf().Name} said no."));
    }

    private static string Wants(int slot) =>
        slot == Redress ? "dress you again" : slot > DressPiece ? $"put your {NameOf(slot - DressPiece)} back on" : $"take off your {NameOf(slot)}";

    /// Undress or Get dressed (the round menu, a key, the commands): a point shows on each piece of this player and of
    /// every paired player near, and a click on one takes that piece off or puts it back. Again: the points go.
    public void BeginPick(bool dress)
    {
        var mode = dress ? 2 : 1;
        if (picking == mode)
        {
            picking = 0;
            return;
        }
        if (!config.UndressOn)
        {
            Plugin.ChatGui.Print("[PoseKit] Undressing is off: Settings > Body > Hands and mouth > Slaps and grabs.");
            return;
        }
        if (Plugin.ObjectTable.LocalPlayer == null || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) return;
        if (dress && removed.Count == 0 && sync.MemberActors.Length == 0)
        {
            // Nothing known piece by piece: whatever there is to put back goes back whole.
            PutBack();
            return;
        }
        picking = mode;
    }

    private void Picked(nint on, string name, int slot, bool dress)
    {
        var self = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (on == self)
        {
            if (dress) PutBackPiece(slot);
            else TakeOff(slot, "you");
            return;
        }
        sync.SendEventTo(on, "ud", (dress ? DressPiece + slot : slot).ToString(CultureInfo.InvariantCulture));
        Plugin.ChatGui.Print(dress ? $"[PoseKit] Asked {name} to put their {NameOf(slot)} back on." : $"[PoseKit] Asked {name} to take off their {NameOf(slot)}.");
    }

    /// The points, each a small button where the piece is on the body, and a bar saying what a click does.
    private void DrawPick()
    {
        if (picking == 0) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } self || !config.UndressOn || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]
            || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            picking = 0;
            return;
        }
        var dress = picking == 2;
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoMove;
        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos + new Vector2(viewport.Size.X / 2, viewport.Size.Y * 0.12f), ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        if (ImGui.Begin("##PoseKitUndressPickBar", flags))
        {
            ImGui.TextUnformatted(dress ? "Click a piece to put it back on." : "Click a piece to take it off.");
            if (dress)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Everything##PoseKitDressAll"))
                {
                    picking = 0;
                    PutBack();
                }
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Done##PoseKitUndressPickDone")) picking = 0;
        }
        ImGui.End();

        var shown = 0;
        var who = new List<(nint Actor, string Name)> { (self.Address, "you") };
        foreach (var member in sync.MemberActors) who.Add((member, sync.MemberOf(member)?.Name ?? "them"));
        foreach (var (actor, name) in who)
        {
            if (Body.ForReading(actor) is not { } body) continue;
            foreach (var (slot, bone, up) in Points)
            {
                // Putting back: this player's own only where something came off; a member's are all offered, their side knows.
                if (dress && actor == self.Address && !removed.ContainsKey(slot)) continue;
                if (!body.Read(bone, out var at, out _) || !Plugin.GameGui.WorldToScreen(body.ToWorld(at + Vector3.UnitY * up), out var screen)) continue;
                shown++;
                ImGui.SetNextWindowPos(screen, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
                ImGui.SetNextWindowBgAlpha(0.75f);
                if (ImGui.Begin($"##PoseKitUndressPoint{actor}_{slot}", flags))
                {
                    if (ImGui.SmallButton($"{char.ToUpperInvariant(NameOf(slot)[0])}{NameOf(slot)[1..]}##PoseKitUndressPick"))
                    {
                        // Left open: the next piece is one more click.
                        Picked(actor, name, slot, dress);
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(actor == self.Address
                            ? dress ? $"Put your {NameOf(slot)} back on." : $"Take off your {NameOf(slot)}."
                            : dress ? $"Ask {name} to put their {NameOf(slot)} back on." : $"Ask {name} to take off their {NameOf(slot)}.");
                }
                ImGui.End();
            }
        }
        // Everything is back on and nobody else is near: nothing left to click.
        if (dress && shown == 0) picking = 0;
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
                removed.Clear();
            }
            if (!removed.ContainsKey(slot) && Worn(index, slot) is { } worn) removed[slot] = worn;
            // Nothing, without dye; "once": a manual change, as if picked in Glamourer by hand.
            var result = Plugin.PluginInterface.GetIpcSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int>("Glamourer.SetItem.V3")
                .InvokeFunc(index, (byte)slot, 0UL, new List<byte> { 0, 0 }, 0u, 1UL);
            Plugin.ChatGui.Print(result == 0
                ? $"[PoseKit] Your {NameOf(slot)} came off ({by}). Get dressed (/posekit redress) puts it back."
                : $"[PoseKit] Glamourer couldn't take your {NameOf(slot)} off (code {result}).");
        }
        catch (Exception ex)
        {
            Plugin.ChatGui.PrintError("[PoseKit] Undressing needs Glamourer: it isn't there, or is too old.");
            Plugin.Log.Warning($"[undress] Glamourer: {ex.Message}");
        }
    }

    /// What is worn in a slot now, as Glamourer has it: the item and its two dyes. Null when it can't be read; the piece
    /// then only goes back with everything else.
    private static (ulong Item, byte Dye, byte Dye2)? Worn(int index, int slot)
    {
        try
        {
            var (code, state) = Plugin.PluginInterface.GetIpcSubscriber<int, uint, (int, Newtonsoft.Json.Linq.JObject?)>("Glamourer.GetState").InvokeFunc(index, 0u);
            var name = slot switch { 3 => "Head", 4 => "Body", 5 => "Hands", 7 => "Legs", 8 => "Feet", _ => null };
            if (code != 0 || name == null || state?["Equipment"]?[name] is not { } piece || piece["ItemId"] == null) return null;
            var item = (ulong)piece["ItemId"]!;
            return item == 0 ? null : (item, (byte)(piece["Stain"] ?? 0), (byte)(piece["Stain2"] ?? 0));
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[undress] what is worn in slot {slot} couldn't be read: {ex.Message}");
            return null;
        }
    }

    /// One piece back on this player's own character.
    private void PutBackPiece(int slot)
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } self) return;
        if (dressedFor != $"{self.Name.TextValue}@{self.HomeWorld.RowId}" || !removed.TryGetValue(slot, out var worn))
        {
            Plugin.ChatGui.Print($"[PoseKit] Your {NameOf(slot)} wasn't taken off by PoseKit, or what it was isn't known: /posekit redress all puts everything back.");
            return;
        }
        try
        {
            var result = Plugin.PluginInterface.GetIpcSubscriber<int, byte, ulong, IReadOnlyList<byte>, uint, ulong, int>("Glamourer.SetItem.V3")
                .InvokeFunc((int)self.ObjectIndex, (byte)slot, worn.Item, new List<byte> { worn.Dye, worn.Dye2 }, 0u, 1UL);
            if (result != 0)
            {
                Plugin.ChatGui.Print($"[PoseKit] Glamourer couldn't put your {NameOf(slot)} back (code {result}).");
                return;
            }
            removed.Remove(slot);
            if (removed.Count == 0) dressedState = null;
            Plugin.ChatGui.Print($"[PoseKit] Your {NameOf(slot)} is back on.");
        }
        catch (Exception ex)
        {
            Plugin.ChatGui.PrintError("[PoseKit] Redressing needs Glamourer: it isn't there.");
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
                removed.Clear();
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
        DrawPick();
        if (asking < 0) return;
        var now = clock.Elapsed.TotalSeconds;
        if (now - askedAt > AskFor || !sync.IsMember(asker))
        {
            asking = -1;
            return;
        }
        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos + new Vector2(viewport.Size.X / 2, viewport.Size.Y * 0.3f), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        if (ImGui.Begin("PoseKit###PoseKitUndressAsk", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var name = askerName is { Length: > 0 } n ? n : "Your partner";
            ImGui.TextUnformatted($"{name} wants to {Wants(asking)}.");
            if (ImGui.Button("Allow##PoseKitUndressYes", new Vector2(110 * ImGuiHelpers.GlobalScale, 0)))
            {
                var slot = asking;
                asking = -1;
                sync.SendEventTo(asker, "ua", "1");
                if (slot == Redress) PutBack();
                else if (slot > DressPiece) PutBackPiece(slot - DressPiece);
                else TakeOff(slot, name);
            }
            ImGui.SameLine();
            if (ImGui.Button("Refuse##PoseKitUndressNo", new Vector2(110 * ImGuiHelpers.GlobalScale, 0)))
            {
                asking = -1;
                deniedUntil = now + DenyFor;
                sync.SendEventTo(asker, "ua", "0");
            }
        }
        ImGui.End();
    }
}
