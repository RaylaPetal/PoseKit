using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace PoseKit.Windows;

/// <summary>Starting a DPS by hand, shared by the Together panel and the DPS window: whose, where, and Start.</summary>
public static class DpsPanel
{
    private static readonly (Body.Spot Spot, string Label, string Place)[] DpsSpots =
    [
        (Body.Spot.Pussy, "Pussy", "pussy"),
        (Body.Spot.Anus, "Anus", "anus"),
        (Body.Spot.Mouth, "Mouth", "mouth"),
        (Body.Spot.Breasts, "Tits", "breasts"),
        (Body.Spot.LeftHand, "Left hand", "left hand"),
        (Body.Spot.RightHand, "Right hand", "right hand"),
    ];

    // The mouth or a hand on the anus instead (a rimjob, fingering it): for this session's clicks only.
    private static bool rowAnal;

    private static bool CanBeAnal(Body.Spot spot) => spot == Body.Spot.Mouth || Body.BodySpots.IsHand(spot);

    /// What a spot's button does, from this player's side. The one with no penis is licked instead.
    private static string DpsTip(Body.Spot spot, string place, bool top, bool noPenis)
    {
        var hand = Body.BodySpots.IsHand(spot);
        if (CanBeAnal(spot) && rowAnal)
            return hand ? top ? $"Their {place} fingers your anus." : $"Your {place} fingers their anus."
                : top ? "Their mouth on your anus." : "Your mouth on their anus.";
        // Whoever's it is has no penis: a hand fingers, a mouth licks, and nothing else can be done with it.
        if (noPenis)
            return hand ? top ? $"Their {place} fingers you." : $"Your {place} fingers them."
                : spot == Body.Spot.Mouth ? top ? "Their mouth on your pussy." : "Your mouth on their pussy."
                : top ? "You have no penis for this: pick Mouth or a hand to be licked or fingered." : "They have no penis for this: pick Mouth or a hand to lick or finger them.";
        if (hand) return top ? $"Their {place} strokes your penis." : $"Your {place} strokes their penis.";
        if (spot == Body.Spot.Breasts) return top ? "Your penis between their breasts." : "Their penis between your breasts.";
        return top ? $"Your penis in their {place}." : $"Their penis in your {place}.";
    }

    // A hand on yourself: on the anus instead, for this session's clicks.
    private static bool selfAnal;

    /// PoseKit's own row for S&amp;G's hand DPS with nobody targeted: each of this player's hands on themselves, with or
    /// without a partner. A hand that's on the partner stays there.
    private static void DrawSelf(Plugin plugin)
    {
        var dps = plugin.Dps;
        var label = ImGui.CalcTextSize("Where").X + ImGui.GetStyle().ItemSpacing.X * 2;
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Self");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your own hand on yourself: stroking, or fingering if you have no penis. Works alone too.");
        ImGui.SameLine(label);
        ImGui.BeginGroup();
        for (var side = 0; side < 2; side++)
        {
            if (side == 1) ImGui.SameLine();
            var on = dps.SelfHand(side) != 0;
            if (PoseKitUi.PillTab($"{(side == 0 ? "Left hand" : "Right hand")}##PoseKitDpsSelf{side}", on))
                dps.SetSelfHand(side, on ? 0 : selfAnal ? 2 : 1);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(on ? "Take it off." : "Put this hand on yourself.");
        }
        ImGui.SameLine();
        if (ImGui.Checkbox("On the anus##PoseKitDpsSelfAnal", ref selfAnal))
            for (var side = 0; side < 2; side++)
                if (dps.SelfHand(side) != 0) dps.SetSelfHand(side, selfAnal ? 2 : 1);
        ImGui.EndGroup();
        // Why a hand that was asked for isn't on (yours, on yourself or on your partner).
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        for (var side = 0; me != 0 && side < 2; side++)
            if (plugin.DpsHands.Why(me, side) is { Length: > 0 } why)
                PoseKitUi.TextWrappedDisabled($"{(side == 0 ? "Left" : "Right")} hand {why}.");
        if (plugin.DpsRest.Why is { Length: > 0 } resting) PoseKitUi.TextWrappedDisabled($"Hands not resting on them: {resting}.");
    }

    /// How fast the DPS's animation plays for both (S&amp;G's DPS speed), shown while a DPS runs. Right click: 100%.
    /// The toy remote: each one going with its Stop, and the way to its window.
    private static void DrawRemote(Plugin plugin)
    {
        if (!plugin.Configuration.RemoteToysOn && !plugin.Configuration.ToyboxOn) return;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Toys");
        if (plugin.Configuration.ToyboxOn)
        {
            ImGui.SameLine();
            if (ImGui.Button("Toybox...##PoseKitDpsToybox")) plugin.ToggleToybox();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("A toy in each hand, taken in and out of a spot: yours or your partner's.");
        }
        if (!plugin.Configuration.RemoteToysOn) return;
        ImGui.SameLine();
        if (ImGui.Button("Remote...##PoseKitDpsRemote")) plugin.ToggleRemote();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The toy remote: buzz your partner's worn toys, or your own.");
        foreach (var (label, stop) in plugin.ToyRemote.Rows())
        {
            if (PoseKitUi.DangerButton($"Stop##PoseKitDpsRemote{label}")) stop();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(label);
        }
    }

    private static void DrawSpeed(Plugin plugin)
    {
        if (!plugin.Dps.Active) return;
        var speed = plugin.DpsSpeed;
        nint me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0, partner = plugin.Dps.PartnerActor;
        var why = speed.WhyNot(me, partner);
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Animation");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(180 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        var percent = speed.Value * 100f;
        using (ImRaii.Disabled(why != null))
        {
            if (ImGui.SliderFloat("Speed##PoseKitDpsSpeed", ref percent, 0f, Body.Dps.SpeedRules.Most * 100f, "%.0f%%")) speed.Set(percent / 100f);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) speed.Set(1f);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(why ?? (speed.PartnerKnows ? "How fast the animation plays for both of you. Either of you can move it. Right click: 100%."
                : "How fast the animation plays for both of you on your screen. Your partner's version won't see it. Right click: 100%."));
    }

    private static readonly string[] RateNames = ["Left hand", "Right hand", "Mouth", "Tongue"];

    /// A speed for each hand and mouth in a DPS now, the two players' alike: moved by whoever's it is or by the one it's on
    /// (S&amp;G's DpsRates). Right click: back to as set.
    private static void DrawRates(Plugin plugin)
    {
        var rates = plugin.DpsRates;
        nint me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0, partner = plugin.Dps.PartnerActor;
        var label = ImGui.CalcTextSize("Where").X + ImGui.GetStyle().ItemSpacing.X * 2;
        var first = true;
        // This player's, and everyone's they are in a DPS with.
        var owners = new System.Collections.Generic.List<nint> { me, partner };
        foreach (var running in plugin.Dps.All)
            if (!owners.Contains(running.Partner)) owners.Add(running.Partner);
        var several = owners.Count > 2;
        foreach (var owner in owners)
        {
            if (owner == 0 || (owner == partner && owner == me)) continue;
            for (var kind = 0; kind < 4; kind++)
            {
                if (!rates.Used(owner, kind)) continue;
                var set = kind >= Body.Dps.DpsRates.Bob ? plugin.Oral.SpeedSet(owner, kind == Body.Dps.DpsRates.Lick) : plugin.DpsHands.SetOf(owner, kind).Speed;
                if (kind <= Body.Dps.DpsRates.RightHand && plugin.DpsHands.ModeOf(owner, kind) == 3) continue;
                var value = rates.Shown(owner, kind, set);
                if (first)
                {
                    ImGui.Spacing();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(PoseKitUi.Muted, "Speed");
                    first = false;
                }
                ImGui.SameLine(label);
                var (min, max) = Body.Dps.DpsRates.Range[kind];
                ImGui.SetNextItemWidth(180 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
                using (ImRaii.Disabled(!rates.Slides(owner)))
                {
                    if (ImGui.SliderFloat($"{(owner == me ? "Your" : several ? $"{plugin.Bodies.NameOf(owner)}'s" : "Their")} {RateNames[kind].ToLowerInvariant()}##PoseKitRate{owner:X}{kind}", ref value, min, max, "%.0f a minute"))
                        rates.Change(owner, kind, value);
                    if (ImGui.IsItemDeactivatedAfterEdit()) rates.Commit(owner, kind);
                    if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) rates.Reset(owner, kind);
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(rates.Slides(owner) ? owner == me ? "How fast it goes while this lasts. Right click: back to your setting." : "Asks your partner's side to go this fast."
                        : "Your partner's version doesn't take a speed from you.");
                ImGui.NewLine();
            }
        }
    }

    /// Who the row's DPS is with, once there's a choice: a member of the group, a companion, an actor in GPose.
    private static void DrawWith(Plugin plugin, nint with)
    {
        var others = plugin.Bodies.Others();
        if (others.Count == 0 || (others.Count == 1 && others[0].Kind == Body.BodyKind.Partner)) return;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "With");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(200 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        var pairing = plugin.PairingState;
        var partner = pairing.Active ? pairing.Peer?.Name ?? "your partner" : "";
        var label = with != 0 ? plugin.Bodies.NameOf(with) : partner.Length > 0 ? partner : "nobody picked";
        using (var combo = ImRaii.Combo("##PoseKitDpsWith", label))
        {
            if (combo)
            {
                if (pairing.Active)
                    foreach (var member in pairing.Members)
                    {
                        var isPicked = with == 0 && member.Equals(pairing.Peer);
                        if (!ImGui.Selectable(pairing.IsGroup ? $"{member.Name}##PoseKitWith{member.TellAddress}" : $"{member.Name} (your partner)", isPicked)) continue;
                        plugin.Bodies.With = 0;
                        pairing.Focus(member);
                    }
                foreach (var (actor, name, kind) in others)
                    if (kind != Body.BodyKind.Partner && ImGui.Selectable($"{name}##{actor:X}", with == actor)) plugin.Bodies.With = actor;
            }
        }
        if (with != 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(PoseKitUi.Muted, "this screen only");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("With one of your own, nothing is sent to your partner, and what they do isn't shown on you meanwhile.");
        }
    }

    // What the row is set to: this session's, following whatever DPS is running until the player changes it.
    private static Body.Spot rowSpot = Body.Spot.Pussy;
    private static string followed = "";

    /// Starting a DPS by hand, for animations whose names don't state the act (library plays that do start one by
    /// themselves): whose genitals, where, and Start; with one running, Switch for another choice and End. PoseKit's own
    /// layout (own-interface); the choices are S&amp;G's DPS row's.
    public static void DrawRow(Plugin plugin)
    {
        var configuration = plugin.Configuration;
        if (!configuration.DpsOn) return;
        ImGui.Spacing();
        var with = plugin.Bodies.With;
        var unavailable = TogetherPanel.LalafellReason(plugin, "DPS isn't available for Lalafells.") ??
                          (plugin.PairingState.Active || with != 0 ? null : "Pair with someone first, or add a companion.");
        DrawWith(plugin, with);
        var current = plugin.Dps.Current;
        // A DPS that started or changed by itself: the row shows it.
        var running = current is { } c0 ? $"{c0.Spot}|{c0.IGive}|{c0.Anal}|{c0.BothHands}" : "";
        if (running != followed)
        {
            followed = running;
            if (current is { } c1)
            {
                rowSpot = c1.Spot;
                rowAnal = c1.Anal;
                if (configuration.DpsRowTop != c1.IGive)
                {
                    configuration.DpsRowTop = c1.IGive;
                    configuration.Save();
                }
            }
        }
        var mine = configuration.DpsRowTop;
        var label = ImGui.CalcTextSize("Where").X + ImGui.GetStyle().ItemSpacing.X * 2;

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Whose");
        ImGui.SameLine(label);
        if (ImGui.RadioButton("Mine##PoseKitDpsMine", mine) && !mine) SetMine(true);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Yours is the one being used: your penis in them, or you being licked or fingered.");
        ImGui.SameLine();
        if (ImGui.RadioButton($"{(with != 0 ? "Theirs" : plugin.PairingState is { IsGroup: true, Peer: { } picked } ? $"{picked.Name}'s" : "My partner's")}##PoseKitDpsTheirs", !mine) && mine) SetMine(false);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Theirs is the one being used: their penis in you, or them being licked or fingered.");

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Where");
        ImGui.SameLine(label);
        var place = "";
        // A group: what doesn't fit on the line goes on under the first, not back at the window's edge.
        ImGui.BeginGroup();
        foreach (var (spot, name, where) in DpsSpots)
        {
            if (spot == rowSpot) place = where;
            if (spot != DpsSpots[0].Spot) PoseKitUi.SameLineIfFits(ImGui.CalcTextSize(name).X + 28f);
            if (PoseKitUi.PillTab($"{name}##PoseKitDps{spot}", spot == rowSpot)) rowSpot = spot;
        }
        var canAnal = CanBeAnal(rowSpot);
        if (canAnal)
        {
            ImGui.Checkbox("On the anus##PoseKitDpsAnal", ref rowAnal);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The mouth or hand goes on the anus (a rimjob, fingering it) instead.");
        }
        ImGui.EndGroup();
        var anal = rowAnal && canAnal;
        var giver = mine ? Plugin.ObjectTable.LocalPlayer?.Address ?? 0 : plugin.Dps.PartnerActor;
        var noPenis = plugin.Dps.NoPenis(giver);
        PoseKitUi.TextWrappedDisabled(DpsTip(rowSpot, place, mine, noPenis));
        if (noPenis && !canAnal) unavailable ??= mine ? "You have no penis for this. Pick Mouth or a hand, or Theirs." : "They have no penis for this. Pick Mouth or a hand, or Mine.";

        var same = current is { } c && c.IGive == mine && c.Spot == rowSpot && !c.BothHands && (!canAnal || c.Anal == anal);
        using (ImRaii.Disabled(unavailable != null || same))
        {
            if (ImGui.Button($"{(current == null ? "Start" : "Switch")}##PoseKitDpsStart", new Vector2(110 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale, 0)))
                plugin.Dps.StartFromRow(rowSpot, mine, anal);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(unavailable ?? (same ? "That's the one running." : current == null ? "Start it with what's picked above." : "Change the running one to what's picked above."));
        if (current is { } now)
        {
            ImGui.SameLine();
            if (PoseKitUi.DangerButton("End##PoseKitDpsStop")) plugin.Dps.End("you ended it");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PoseKitUi.Muted, now.On ? $"Running with {now.Partner}" : $"Starting with {now.Partner}...");
        }
        // A part of theirs busy with someone else, or one of yours that moved over: said here for a few seconds.
        if (plugin.Dps.Refused is { Length: > 0 } refused) ImGui.TextColored(PoseKitUi.Bad, refused);

        DrawSpeed(plugin);
        DrawRates(plugin);
        DrawSelf(plugin);
        DrawRemote(plugin);

        void SetMine(bool value)
        {
            configuration.DpsRowTop = value;
            configuration.Save();
        }
    }
}
