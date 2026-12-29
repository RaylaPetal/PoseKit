using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Library;
using PoseKit.Pairing;

namespace PoseKit.Windows;

/// <summary>Pairing status and controls: invites, couple preset requests, both sides' picks, and
/// options.</summary>
public static class PairingPanel
{
    private static string inviteAddress = "";

    public static void Draw(Plugin plugin)
    {
        var state = plugin.PairingState;

        if (state.Active && state.Peer is { } peer)
        {
            DrawPaired(plugin, state, peer);
            return;
        }

        if (DrawPendingInvite(plugin, compact: false) || DrawOutgoingInvite(plugin, compact: false))
            return;

        ImGui.TextColored(PoseKitUi.Muted, "NO ACTIVE PAIRING");
        ImGui.TextWrapped("Pair with a partner to queue poses and play couple presets together.");
        ImGui.Spacing();

        // The same target pairing as the quick library; typing a name still works for anyone.
        if (PairingTargets.TryGetTargetedIdentity(Plugin.ObjectTable.LocalPlayer) is { } targeted)
        {
            if (PoseKitUi.WideButton($"Pair with {targeted.Name}##PoseKitPairTarget"))
                plugin.PairingListener.InitiatePairing(targeted);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Send a PoseKit pairing invite to {targeted}.");
            ImGui.Spacing();
            ImGui.TextColored(PoseKitUi.Muted, "Or invite by name:");
        }
        else
        {
            PoseKitUi.TextWrappedDisabled("Target a player to pair with them, or invite by name:");
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##PoseKitInviteAddress", "Name Surname@World", ref inviteAddress, 64);

        var valid = PartnerIdentity.TryParse(inviteAddress, out var target, out var error);
        using (ImRaii.Disabled(!valid))
        {
            if (PoseKitUi.WideButton("Send pairing invite##PoseKitSendInvite"))
            {
                plugin.PairingListener.InitiatePairing(target);
                inviteAddress = "";
            }
        }

        if (!valid && inviteAddress.Trim().Length > 0)
            ImGui.TextColored(PoseKitUi.Bad, error);

        ImGui.Spacing();
        PoseKitUi.TextWrappedDisabled("Once paired, clicking a preset or animation queues it and highlights it for " +
                                       "both of you; when you've both picked, both play together.");
    }

    private static void DrawPaired(Plugin plugin, PairingState state, PartnerIdentity peer)
    {
        ImGui.TextColored(PoseKitUi.Good, "●");
        ImGui.SameLine(0, 6);
        ImGui.TextWrapped(state.IsGroup ? $"In a group of {state.Members.Count + 1}" : state.IsAway(peer) ? $"Paired with {peer} (away)" : $"Paired with {peer}");
        if (!state.IsGroup && state.IsAway(peer) && ImGui.IsItemHovered())
            ImGui.SetTooltip($"{peer.Name} isn't around. Nothing is sent to them until you're near each other again.");
        DrawMembers(plugin);
        DrawInviteMore(plugin, compact: false);

        DrawIncomingRelay(plugin, compact: false);
        DrawOutgoingRelay(plugin, compact: false);

        PoseKitUi.SectionHeader("Picks");
        var queue = plugin.CoupleQueueService;
        DrawPickRow(PoseKitUi.Accent, "You", queue.QueuedSelectionName);
        foreach (var member in state.Members)
            DrawPickRow(PoseKitUi.Info, state.IsGroup ? member.Name : "Partner", queue.PickOf(member),
                state.SoloOf(member) ? "playing solo" : "nothing yet");
        if (state.IsGroup && queue.QueuedSelectionName != null && queue.WaitingFor is { Count: > 0 } waiting)
            PoseKitUi.TextWrappedDisabled($"Waiting for {PairingListener.Names(waiting)}.");

        if (queue.PartnerSelectionName is { } theirs && queue.QueuedSelectionName == null)
        {
            ImGui.Spacing();
            DrawQuickPick(plugin, theirs);
        }

        PoseKitUi.SectionHeader("Options");
        DrawOverrideToggle(plugin, "Override queue");

        if (state.MutualOverrideActive)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, PoseKitUi.Good);
            ImGui.TextWrapped("Override active — picking a second item plays your first pick and forces theirs.");
            ImGui.PopStyleColor();
        }
        else if (state.LocalOverrideEnabled)
            PoseKitUi.TextWrappedDisabled(state.IsGroup
                ? "Waiting on someone else to enable override too — until then, a second click just replaces your own pick."
                : "Waiting on your partner to enable override too — until then, a second click just replaces your own pick.");

        // One-sided; nothing is sent to the partner.
        var soloPlayEnabled = state.SoloPlayEnabled;
        if (ImGui.Checkbox("Play solo##PoseKitSoloPlay", ref soloPlayEnabled))
            state.SetSoloPlayEnabled(soloPlayEnabled);

        if (state.SoloPlayEnabled)
            PoseKitUi.TextWrappedDisabled(state.IsGroup
                ? "Clicks play immediately for you only — nothing is queued or forced, and the group doesn't wait for your pick."
                : "Clicks play immediately for you only — nothing is queued, forced, or sent to your partner.");

        ImGui.Spacing();
        PoseKitUi.TextWrappedDisabled(state.IsGroup
            ? "Click any preset or animation to queue it — once everyone has picked something, all play together."
            : "Click any preset or animation to queue it — once you've both picked something, both play together.");

        ImGui.Spacing();
        if (PoseKitUi.WideButton(state.IsGroup ? "Leave the group##PoseKitUnpair" : "Unpair##PoseKitUnpair"))
            plugin.PairingListener.Unpair();
        if (state.IsGroup && ImGui.IsItemHovered())
            ImGui.SetTooltip("Takes you out. The others stay paired with each other.");
    }

    /// The members of a group, one a line: click one to make them who the things done with one partner are with (a
    /// two-role scene, a couple preset, a mod share, Line up, Bone Align, a Slappy & Grabby DPS). Nothing for a pairing of two.
    public static void DrawMembers(Plugin plugin)
    {
        var state = plugin.PairingState;
        if (!state.IsGroup) return;
        foreach (var member in state.Members)
        {
            var picked = member.Equals(state.Peer);
            if (ImGui.RadioButton($"{member.Name}##PoseKitMember{member.TellAddress}", picked) && !picked)
                state.Focus(member);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(picked
                    ? $"{member}\nWhat you do with one partner is with {member.Name}."
                    : $"{member}\nClick to do what you do with one partner with {member.Name}.");
            if (state.IsAway(member))
            {
                ImGui.SameLine();
                ImGui.TextColored(PoseKitUi.Muted, "away");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{member.Name} isn't around. Nothing is sent to them or waits for them until you're near each other again.");
            }
            // Tells are a second apart, so a line to someone not synced takes a moment: worth knowing who.
            else if (!PairingTransport.ReachedBySync(member))
            {
                ImGui.SameLine();
                ImGui.TextColored(PoseKitUi.Muted, "tells");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{member.Name} isn't reached through your sync service, so lines go to them as hidden tells,\nabout a second each. A group works best when everyone is synced.");
            }
        }
        if (PairingTransport.Waiting > 1)
            ImGui.TextColored(PoseKitUi.Muted, $"Sending… ({PairingTransport.Waiting} to go)");
    }

    /// While paired: the invite into the pairing that is waiting, or a button to invite the targeted player.
    public static void DrawInviteMore(Plugin plugin, bool compact)
    {
        var state = plugin.PairingState;
        if (DrawOutgoingInvite(plugin, compact)) return;
        if (state.Members.Count >= PairingState.MostOthers) return;
        if (PairingTargets.TryGetTargetedIdentity(Plugin.ObjectTable.LocalPlayer) is not { } target || state.IsMember(target)) return;
        if (Single($"Invite {target.Name}##PoseKitInviteMore", compact))
            plugin.PairingListener.InitiatePairing(target);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Invite {target} into your pairing: a group of up to four. Everyone needs a PoseKit with groups.");
    }

    // The invite and relay prompts below are shared by this panel (full) and the quick library's
    // pairing strip (compact), so both windows act the same.

    /// The shared override toggle, also in the quick library. Turning it on tells the partner, whose
    /// PoseKit mirrors it; with both on, a second pick plays the first and forces it on the partner.
    public static void DrawOverrideToggle(Plugin plugin, string label)
    {
        var state = plugin.PairingState;
        var overrideEnabled = state.LocalOverrideEnabled;
        if (ImGui.Checkbox($"{label}##PoseKitOverrideQueue", ref overrideEnabled))
        {
            state.SetLocalOverrideEnabled(overrideEnabled);
            plugin.PairingListener.SendOverrideToggle(overrideEnabled);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(state.MutualOverrideActive
                ? "Override active: your first pick queues, your second plays both and forces the first on your partner."
                : state.LocalOverrideEnabled
                    ? "Waiting on your partner to turn override on too."
                    : "Picks queue until you've both chosen, then both play. Turn on to choose for both of you.");
    }

    /// A pairing invite waiting on this side. False when there's none.
    public static bool DrawPendingInvite(Plugin plugin, bool compact)
    {
        var state = plugin.PairingState;
        if (state.PendingInvite is not { } pending) return false;

        if (!compact) ImGui.TextColored(PoseKitUi.Info, "PAIRING INVITE");
        var into = state.PendingGroup is { } group
            ? PairingListener.Names(group.Members.Where(member => !member.Equals(pending.Sender)).ToList())
            : null;
        Prompt(PoseKitUi.Info, into != null ? $"{pending.Sender} invites you into a group with {into}."
            : compact ? $"{pending.Sender} wants to pair." : $"{pending.Sender} wants to pair with you.", compact);
        switch (Choice("Accept##PoseKitAcceptPairing", "Dismiss##PoseKitDismissPairing", compact))
        {
            case 1: plugin.PairingListener.AcceptPending(); break;
            case 2: state.DismissPendingInvite(); break;
        }
        return true;
    }

    /// This side's invite waiting on the other player. False when there's none.
    public static bool DrawOutgoingInvite(Plugin plugin, bool compact)
    {
        var state = plugin.PairingState;
        if (state.OutgoingInvite is not { } outgoing) return false;

        if (!compact) ImGui.TextColored(PoseKitUi.Muted, "INVITE SENT");
        Prompt(PoseKitUi.Muted, $"Waiting for {outgoing.Target} to accept...", compact);
        if (Single(compact ? "Cancel##PoseKitCancelInvite" : "Cancel invite##PoseKitCancelInvite", compact))
            state.CancelOutgoingInvite();
        return true;
    }

    /// The partner's couple preset or library role waiting on this side.
    public static void DrawIncomingRelay(Plugin plugin, bool compact)
    {
        var inbox = plugin.CoupleRelayInbox;
        if (inbox.Armed is { } armed && inbox.Pending == null)
        {
            if (!compact) PoseKitUi.SectionHeader("Incoming");
            Prompt(PoseKitUi.Muted, $"You accepted \"{armed.Name}\". It plays once everyone has.", compact);
        }
        if (inbox.Pending is not { } incoming) return;

        if (!compact) PoseKitUi.SectionHeader("Incoming");
        Prompt(PoseKitUi.Info, incoming.Scene != null
            ? $"{incoming.Sender.Name} wants to play \"{incoming.Name}\" with the group."
            : $"{incoming.Sender.Name} wants to play \"{incoming.Name}\" with you.", compact);
        switch (Choice("Accept##PoseKitAcceptCoupleRelay", "Decline##PoseKitDenyCoupleRelay", compact))
        {
            case 1:
                if (inbox.Accept() is { } request)
                    plugin.ApplyRelayRequest(request);
                break;
            case 2: inbox.Deny(); break;
            default:
                // Looked up once per prompt, since finding a role hashes every option.
                if (incoming.Role is not { } role) break;
                if (!ReferenceEquals(swapChecked, incoming))
                {
                    swapChecked = incoming;
                    swappable = incoming.Scene == null ? PlayDispatch.FindSwappable(plugin, role) : null;
                    groupSwap = incoming.Scene != null ? PlayDispatch.FindGroupSwap(plugin, incoming) : null;
                }
                if (groupSwap is { } reoffer && Single($"Swap roles with {incoming.Sender.Name}##PoseKitSwapGroupRelay", compact))
                {
                    // The decline calls the scene off for everyone; this side then offers it with the two roles exchanged.
                    inbox.Deny();
                    reoffer();
                    break;
                }
                if (swappable is { } scene && Single("Swap roles##PoseKitSwapCoupleRelay", compact))
                {
                    // Reversed, this side plays the other role and offers the partner the one it was
                    // offered. Declining first keeps it to one answer per relay.
                    inbox.Deny();
                    PlayDispatch.OfferScene(plugin, scene.Mod, scene.Group, scene.Option, scene.Opposite, scene.Offered);
                }
                break;
        }
    }

    private static CoupleRelayRequest? swapChecked;
    private static System.Action? groupSwap;
    private static (Penumbra.PoseModInfo Mod, Penumbra.PoseModGroup Group, Penumbra.PoseModOption Option, SceneRole Offered, SceneRole Opposite)? swappable;

    /// This side's couple preset or library role waiting on the partner.
    public static void DrawOutgoingRelay(Plugin plugin, bool compact)
    {
        var outbox = plugin.CoupleRelayOutbox;
        if (outbox.PendingPresetName is not { } outgoing) return;

        if (!compact) PoseKitUi.SectionHeader("Outgoing");
        Prompt(compact ? PoseKitUi.Muted : PoseKitUi.Info, $"Waiting for {outbox.PendingWith} to accept \"{outgoing}\"...", compact);
        if (Single("Cancel##PoseKitCancelCoupleRelay", compact))
            outbox.Cancel();
    }

    /// Wrapped, since option names run long.
    private static void Prompt(Vector4 color, string text, bool compact)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
            ImGui.TextWrapped(text);
        if (!compact) ImGui.Spacing();
    }

    /// Two buttons: small side by side when compact, else splitting the row. 1 or 2 for the one
    /// clicked, else 0.
    private static int Choice(string first, string second, bool compact)
    {
        if (compact)
        {
            var clicked = ImGui.SmallButton(first) ? 1 : 0;
            ImGui.SameLine();
            return ImGui.SmallButton(second) ? 2 : clicked;
        }
        var firstClicked = HalfButton(first, first: true);
        return HalfButton(second, first: false) ? 2 : firstClicked ? 1 : 0;
    }

    private static bool Single(string label, bool compact) =>
        compact ? ImGui.SmallButton(label) : PoseKitUi.WideButton(label);

    private static void DrawPickRow(Vector4 color, string who, string? pick, string none = "nothing yet")
    {
        ImGui.TextColored(color, "●");
        ImGui.SameLine(0, 6);
        ImGui.TextColored(PoseKitUi.Muted, who);
        ImGui.SameLine(0, 8);
        if (pick != null)
            ImGui.TextWrapped(pick);
        else
            ImGui.TextColored(PoseKitUi.Muted, none);
    }

    /// One of a pair of buttons splitting the current row evenly.
    private static bool HalfButton(string label, bool first)
    {
        if (!first) ImGui.SameLine();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var width = first ? (ImGui.GetContentRegionAvail().X - spacing) / 2f : ImGui.GetContentRegionAvail().X;
        return ImGui.Button(label, new Vector2(width, 0));
    }

    /// The partner's pick, with this side's options to play along (also shown in the quick library): the
    /// matching preset, or the pick's mod with this side's likely half first.
    public static void DrawQuickPick(Plugin plugin, string partnerSelectionName)
    {
        var preset = plugin.PresetManager.Presets.FirstOrDefault(p => p.Name == partnerSelectionName);
        if (preset != null)
        {
            PresetButtonsPanel.DrawPresetEntry(plugin, preset);
            return;
        }

        if (!PenumbraPosePanel.TryDrawQuickTriggerButtons(plugin, partnerSelectionName))
            PoseKitUi.TextWrappedDisabled($"No matching preset or animation found on your side for \"{partnerSelectionName}\".");
    }
}
