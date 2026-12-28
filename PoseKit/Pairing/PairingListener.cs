namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using PoseKit.Presets;

/// <summary>The anchor kind a capture request asks the partner to capture: 0 = none, 1 = spot,
/// 2 = furniture (the item matching FurnitureEntryId).</summary>
public readonly record struct AnchorHint(int AnchorKind, uint FurnitureEntryId, string FurnitureName);

/// <summary>A decoded pose state from a capture reply or couple relay.</summary>
public readonly record struct CapturedPoseState(PoseIdentifier Pose, PoseOffset Offset, PresetAnchor? Anchor, PenumbraLink? Penumbra);

/// <summary>The hashes carried by a forced selection.</summary>
public readonly record struct ForceSelectionHashes(string ModDirectoryHash, string GroupNameHash, string OptionNameHash, string TriggerHash)
{
    public bool HasPenumbraData => ModDirectoryHash != "0";
}

/// <summary>
/// One role of a library animation: its mod, group, option and trigger hashes ("0" for the implicit
/// group), plus the hash of the option's normalized name, so a partner with a sibling mod that
/// numbers its options differently can still find it.
/// </summary>
public readonly record struct RoleHashes(string ModDirectoryHash, string GroupNameHash, string OptionNameHash, string TriggerHash,
    string OptionKeyHash);

/// <summary>The answer to a couple relay. The numbers are the wire values.</summary>
public enum CoupleAnswer
{
    Declined = 0,
    Accepted = 1,

    /// Role relay only: the partner doesn't have the animation.
    Missing = 2,

    /// Role relay only: the prompt is showing. Tells the sender the partner's PoseKit understood the
    /// relay, since an older one ignores it and never answers.
    Received = 3,
}

/// <summary>
/// The pairing protocol, for this session only. Lines travel through the sync outbox or as hidden tells
/// (<see cref="PairingTransport"/>); both arrive at <see cref="Handle"/>. No PoseKit server is involved.
///
/// The sender is always the game's: the tell's sender field, or the character carrying the outbox tag, never the
/// message text. Only a member of the pairing, the character this side invited, or an inviter is listened to. A pairing
/// is two to four players: group lines (<c>posekitcaps</c>, <c>posekitginvite</c>, <c>posekitgjoin</c>,
/// <c>posekitgroster</c>) keep every member's roster the same, by the rules in <see cref="GroupRoster"/>.
/// </summary>
public sealed class PairingListener : IDisposable
{
    private const string InviteKeyword = "posekitpair invite";
    private const string AcceptKeyword = "posekitpair accept";
    private const string UnpairKeyword = "posekitpair unpair";
    private const string QueueKeyword = "posekitqueue";
    private const string OverrideToggleKeyword = "posekitoverride";
    private const string ForceSelectKeyword = "posekitforcequeue";
    private const string CoupleCaptureKeyword = "posekitcouplecapture";
    private const string CoupleCaptureReplyKeyword = "posekitcouplecapturereply";
    private const string CoupleRelayKeyword = "posekitcoupleplay";
    private const string CoupleAnswerKeyword = "posekitcoupleanswer";
    /// Sent by versions with Bone Align when it started; swallowed so nothing else reads it.
    private const string RetiredBoneAlignKeyword = "posekitalign";
    private const string LineUpKeyword = "posekitlineup";
    private const string LoopSyncKeyword = "posekitloopsync";
    private const string RoleRelayKeyword = "posekitrole";
    private const string RelayCancelKeyword = "posekitcouplecancel";
    // "posekitshare" prefixes the other share keywords, so it is tested last.
    private const string ShareAnswerKeyword = "posekitshareanswer";
    private const string ShareConnectKeyword = "posekitsharec";
    private const string ShareOfferKeyword = "posekitshare";
#if DEBUG
    private const string ShareTestKeyword = "posekitsharetest";
#endif

    // Long enough to survive a lull, short enough that a forgotten pairing ends.
    private const long StaleTimeoutMs = 2 * 60 * 60 * 1000;

    private readonly PairingState state;

    public event Action<PartnerIdentity, string>? QueueSignalReceived;

    public event Action<PartnerIdentity, string, AnchorHint>? PartnerCaptureRequested;

    public event Action<PartnerIdentity, string, CapturedPoseState>? CoupleCaptureReplyReceived;

    /// Must be answered exactly once via AnswerCoupleRelay.
    public event Action<PartnerIdentity, string, CapturedPoseState>? CoupleRelayReceived;

    public event Action<PartnerIdentity, string, CoupleAnswer>? CoupleAnswerReceived;

    /// Must be answered exactly once via AnswerCoupleRelay.
    public event Action<PartnerIdentity, string, RoleHashes>? RoleRelayReceived;

    /// The partner withdrew the relay with this name.
    public event Action<PartnerIdentity, string>? RelayCancelReceived;

    /// One role of a scene for three or four: the scene's id, this side's role, who has which (a digit per member in
    /// roster order), the offer's name and the role's hashes. Answered once, like any relay.
    public event Action<PartnerIdentity, string, int, string, string, RoleHashes>? GroupRoleRelayReceived;

    /// A scene for three or four was called off, by whoever offered it or declined it.
    public event Action<PartnerIdentity, string>? GroupSceneCancelled;

    /// Everyone accepted a scene for three or four: play now.
    public event Action<PartnerIdentity, string>? GroupSceneStarted;

    /// A body line from the partner (the text after "posekitbody "), for BodySync.
    public event Action<PartnerIdentity, string>? BodyLineReceived;

    /// The partner lined up on this player, so this side must not be lined up on them too.
    public event Action<PartnerIdentity>? PartnerLinedUp;

    /// The partner matched the loops on their screen; this side does the same on its own.
    public event Action<PartnerIdentity>? PartnerSyncedLoops;

    public event Action<PartnerIdentity, string, ForceSelectionHashes>? ForceSelectionReceived;

    /// Only a member's own unpair; an idle timeout or this side's Unpair doesn't raise it.
    public event Action<PartnerIdentity>? PartnerUnpaired;

    /// The partner offers a mod. Only from the current peer.
    public event Action<PartnerIdentity, Sharing.ShareOffer>? ShareOffered;

    /// The partner ended a share (theirs or ours). Only from the current peer.
    public event Action<PartnerIdentity, string, Sharing.ShareAnswer>? ShareAnswered;

    /// The partner's direct-connection setup for a mod share. Only from the current peer.
    public event Action<PartnerIdentity, Sharing.PeerSignal>? ShareConnectReceived;

#if DEBUG
    /// Debug builds only: the partner started /posekit p2ptest (share id, size, SHA-256).
    public event Action<PartnerIdentity, string, long, byte[]>? ShareTestOffered;
#endif

    public PairingListener(PairingState state)
    {
        this.state = state;
        Plugin.ChatGui.ChatMessage += OnChatMessage;
    }

    public void Dispose() => Plugin.ChatGui.ChatMessage -= OnChatMessage;

    /// A player who said they joined, at a member who didn't invite them: taken as true only once a member's roster
    /// names them. Anyone could send the line, and a group's id isn't secret from those who were once in it.
    private readonly List<(PartnerIdentity Who, long At, bool Asked)> joinClaims = [];
    private const long ClaimAskAfterMs = 6_000, ClaimDropAfterMs = 60_000;

    /// The id the outgoing invite was made with (the group's, or a new one when the pairing was two).
    private string? invitedIntoId;

    /// Pairings are kept until someone unpairs (the "Stay paired" setting): a silent member is away, not out.
    public Func<bool> Keep { get; set; } = () => false;

    /// The player blocked this character: nothing of theirs is taken, an invite included.
    public Func<PartnerIdentity, bool> Blocked { get; set; } = _ => false;

    // A member who is away and comes near is asked whether they are still paired: a few times at most, since someone
    // who no longer has PoseKit sees each one as a tell.
    private const long AwayAfterMs = 30 * 60 * 1000, HelloAfterNearMs = 3_000, HelloEveryMs = 15_000, CapsReplyGapMs = 10_000, StaleAnswerGapMs = 10 * 60 * 1000;
    private const int MostHellos = 4;
    private readonly Dictionary<string, (int Count, long At, long NearSince)> hellos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> capsSentAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> staleAnswered = new(StringComparer.OrdinalIgnoreCase);
    private long nextPresence;

    /// Kept pairings: who is away and who is back. Otherwise ends an idle pairing locally (the others' timers end
    /// theirs at about the same time), and takes a member out who has been silent for as long while the rest went on.
    public void Tick()
    {
        if (!state.Active) return;
        if (Keep()) Presence();
        else
        {
            if (state.TicksSinceActivity > StaleTimeoutMs)
            {
                state.Clear();
                return;
            }
            if (state.IsGroup)
                foreach (var member in state.Members)
                    if (state.TicksSinceHeard(member) > StaleTimeoutMs)
                    {
                        state.RemoveMember(member);
                        Echo($"{member.Name} has been gone too long and is out of your group.");
                        break;
                    }
        }

        var now = Environment.TickCount64;
        for (var i = joinClaims.Count - 1; i >= 0; i--)
        {
            var claim = joinClaims[i];
            if (now - claim.At > ClaimDropAfterMs || state.IsMember(claim.Who)) joinClaims.RemoveAt(i);
            else if (!claim.Asked && now - claim.At > ClaimAskAfterMs)
            {
                // The inviter's roster didn't come (a lost line): any member who has it sends it again when asked.
                joinClaims[i] = claim with { Asked = true };
                foreach (var member in state.Members) capsSentAt[member.TellAddress] = now;
                ToGroup(PairingComposer.ComposeCaps());
            }
        }
    }

    private void Caps(PartnerIdentity member)
    {
        capsSentAt[member.TellAddress] = Environment.TickCount64;
        To(member, PairingComposer.ComposeCaps());
    }

    private void Presence()
    {
        var now = Environment.TickCount64;
        if (now < nextPresence) return;
        nextPresence = now + 1000;
        foreach (var member in state.Members)
        {
            var near = Presets.PartnerAnchor.TryFindLive(member) != null;
            if (!state.IsAway(member))
            {
                hellos.Remove(member.TellAddress);
                if (near) state.SeenNear(member);
                else if (state.TicksSinceHeard(member) > AwayAfterMs) state.SetAway(member, true);
                continue;
            }
            hellos.TryGetValue(member.TellAddress, out var said);
            if (!near)
            {
                if (said.NearSince != 0) hellos[member.TellAddress] = said with { NearSince = 0 };
                continue;
            }
            if (said.NearSince == 0) said.NearSince = now;
            // Not at once: a line put in the sync outbox before they first read it is only their baseline.
            if (said.Count < MostHellos && now - said.NearSince >= HelloAfterNearMs && (said.Count == 0 || now - said.At >= HelloEveryMs))
            {
                said = said with { Count = said.Count + 1, At = now };
                capsSentAt[member.TellAddress] = now;
                PairingTransport.SendHello(member, PairingComposer.ComposeCaps());
            }
            hellos[member.TellAddress] = said;
        }
    }

    private static PartnerIdentity? Own() =>
        Plugin.ObjectTable.LocalPlayer is { } me ? PartnerIdentity.FromCharacter(me) : null;

    private void To(PartnerIdentity member, string line, string? repeatKey = null)
    {
        PairingTransport.Send(member, line, repeatKey);
        state.Touch();
    }

    private void ToGroup(string line, string? repeatKey = null)
    {
        if (!state.Active) return;
        PairingTransport.SendGroup(line, repeatKey);
        state.Touch();
    }

    /// Invites a player: to pair when this side is alone, into the pairing when it has one (a group of up to four).
    public void InitiatePairing(PartnerIdentity target)
    {
        if (Own() is { } me && target.Matches(me.Name, me.World)) return;
        if (Blocked(target))
        {
            Plugin.ChatGui.PrintError($"[PoseKit] You blocked {target}. Unblock them first: /posekit unblock {target}");
            return;
        }
        var inviteId = Guid.NewGuid().ToString("N")[..8];
        if (!state.Active)
        {
            invitedIntoId = null;
            state.SetOutgoingInvite(target, inviteId);
            PairingTransport.Send(target, PairingComposer.ComposeInvite(inviteId));
            state.Touch();
            Echo($"Pairing invite sent to {target}.");
            return;
        }

        if (GroupRoster.WhyNotInvite(state.Members, state.KnowsGroups, target) is { } why)
        {
            Plugin.ChatGui.PrintError($"[PoseKit] {why}");
            return;
        }
        if (Own() is not { } own) return;

        // The id becomes the group's once they join: until then the others couldn't read lines addressed to it.
        invitedIntoId = state.GroupId ?? GroupRoster.NewId();
        state.SetOutgoingInvite(target, inviteId);
        PairingTransport.Send(target, PairingComposer.ComposeGroupInvite(invitedIntoId, inviteId, GroupRoster.Whole(own, state.Members)));
        state.Touch();
        Echo($"Invited {target} into your group.");
    }

    public void AcceptPending()
    {
        if (state.PendingInvite is not { } pending) return;
        var group = state.PendingGroup;

        // Joining someone else means leaving who this side is with now. An inviter who is a member already has lost
        // the pairing on their side (a restart), so there is nobody to tell there.
        if (state.Active)
        {
            if (state.Find(pending.Sender) is { } stale) state.RemoveMember(stale);
            if (state.Active) Unpair();
        }

        if (group is { } into && Own() is { } me)
        {
            var others = into.Members.Where(member => !member.Matches(me.Name, me.World)).ToList();
            foreach (var member in others)
                PairingTransport.Send(member, PairingComposer.ComposeGroupJoin(into.Id, pending.InviteId));
            state.ActivateGroup(into.Id, others);
            Echo($"Joined {Names(others)}.");
            return;
        }

        PairingTransport.Send(pending.Sender, PairingComposer.ComposeAccept(pending.InviteId));
        state.Activate(pending.Sender);
        Caps(pending.Sender);
        Echo($"Paired with {pending.Sender.Name}.");
    }

    /// "Mira", "Mira and Tovi", "Mira, Tovi and Ash".
    public static string Names(IReadOnlyList<PartnerIdentity> members) => members.Count switch
    {
        0 => "nobody",
        1 => members[0].Name,
        _ => $"{string.Join(", ", members.Take(members.Count - 1).Select(member => member.Name))} and {members[^1].Name}",
    };

    public void RequestPartnerCapture(string requestId, PresetAnchor? anchorHint)
    {
        if (state.Peer is not { } peer) return;
        To(peer, PairingComposer.ComposeCoupleCaptureRequest(requestId, anchorHint));
    }

    public void ReplyToCoupleCapture(PartnerIdentity target, string requestId, CapturedPoseState captured)
    {
        if (state.Find(target) is not { } member) return;
        To(member, PairingComposer.ComposeCoupleCaptureReply(requestId, captured.Pose, captured.Offset, captured.Anchor, captured.Penumbra));
    }

    /// A couple preset's other half, to the member it was captured from.
    public void RelayCouplePreset(PartnerIdentity target, string presetName, CapturedPoseState captured)
    {
        if (state.Find(target) is not { } member) return;
        To(member, PairingComposer.ComposeCoupleRelay(presetName, captured.Pose, captured.Offset, captured.Anchor, captured.Penumbra));
    }

    /// Sends a body line to every member. Profiles and events go by whichever path PairingTransport picks.
    public void SendBody(string rest, string? repeatKey = null) => ToGroup(PairingComposer.ComposeBody(rest), repeatKey);

    /// Sends a body line to one member only: what concerns just the two (an ask and its answer).
    public void SendBodyTo(PartnerIdentity target, string rest, string? repeatKey = null)
    {
        if (state.Find(target) is not { } member) return;
        To(member, PairingComposer.ComposeBody(rest), repeatKey);
    }

    /// To the member this side lined up on.
    public void AnnounceLineUp()
    {
        if (state.Peer is not { } peer) return;
        To(peer, PairingComposer.ComposeLineUp());
    }

    public void AnnounceLoopSync() => ToGroup(PairingComposer.ComposeLoopSync());

    public void AnswerCoupleRelay(PartnerIdentity target, string presetName, CoupleAnswer answer)
    {
        if (state.Find(target) is not { } member) return;
        To(member, PairingComposer.ComposeCoupleAnswer(presetName, answer));
    }

    public void RelayRole(PartnerIdentity target, string name, RoleHashes role)
    {
        if (state.Find(target) is not { } member) return;
        To(member, PairingComposer.ComposeRoleRelay(name, role));
    }

    /// One role of a scene for three or four (see <see cref="PairingComposer.ComposeGroupRoleRelay"/>).
    public void RelayGroupRole(PartnerIdentity target, string sceneId, int roleIndex, string map, string name, RoleHashes role)
    {
        if (state.Find(target) is not { } member) return;
        To(member, PairingComposer.ComposeGroupRoleRelay(sceneId, roleIndex, map, name, role));
    }

    /// Withdraws a relay the member hasn't answered yet.
    public void CancelRelay(PartnerIdentity target, string name)
    {
        if (state.Find(target) is not { } member) return;
        To(member, PairingComposer.ComposeRelayCancel(name));
    }

    /// Ends a scene for three or four for everyone.
    public void CancelGroupScene(string sceneId) => ToGroup(PairingComposer.ComposeRoleCancel(sceneId));

    /// Everyone accepted a scene for three or four.
    public void StartGroupScene(string sceneId) => ToGroup(PairingComposer.ComposeRoleGo(sceneId));

    public void SendOverrideToggle(bool enabled) => ToGroup(PairingComposer.ComposeOverrideToggle(enabled));

    /// A group is told who plays solo, so the queue doesn't wait for them. Between two it stays unsaid, as ever.
    public void SendSolo(bool solo)
    {
        if (state.IsGroup) ToGroup(PairingComposer.ComposeSolo(solo));
    }

    /// What a member who just joined must know of this side's standing switches: override, and solo in a group.
    public void SendStandingTo(PartnerIdentity member)
    {
        if (state.Find(member) is not { } known) return;
        if (state.LocalOverrideEnabled) To(known, PairingComposer.ComposeOverrideToggle(true));
        if (state.IsGroup && state.SoloPlayEnabled) To(known, PairingComposer.ComposeSolo(true));
    }

    /// Someone who isn't paired with this side says hello as if they were: they kept a pairing this side ended while
    /// they were away. One unpair back ends it there too.
    private void AnswerStale(PartnerIdentity sender)
    {
        if (state.OutgoingInvite is { } outgoing && outgoing.Target.Matches(sender.Name, sender.World)) return;
        if (state.PendingInvite is { } pending && pending.Sender.Matches(sender.Name, sender.World)) return;
        if (joinClaims.Any(claim => claim.Who.Matches(sender.Name, sender.World))) return;
        var now = Environment.TickCount64;
        if (staleAnswered.TryGetValue(sender.TellAddress, out var at) && now - at < StaleAnswerGapMs) return;
        if (staleAnswered.Count > 32) staleAnswered.Clear();
        staleAnswered[sender.TellAddress] = now;
        PairingTransport.Send(sender, PairingComposer.ComposeUnpair());
    }

    /// Leaves: clears locally and tells every member who is here, best effort; one who is away learns it from the
    /// answer to their next hello. The others stay paired with each other.
    public void Unpair()
    {
        if (state.Active)
        {
            PairingTransport.SendGroup(PairingComposer.ComposeUnpair());
            Echo(state.IsGroup ? $"You left the group with {Names(state.Members)}." : $"Ended the pairing with {state.Members[0].Name}.");
        }
        state.Clear();
    }

    /// This side's whole roster to one member, or to each (not as a group line: someone who needs it may not know the id).
    private void SendRoster(PartnerIdentity? only = null)
    {
        if (state.GroupId is not { } id || Own() is not { } me) return;
        var line = PairingComposer.ComposeGroupRoster(id, GroupRoster.Whole(me, state.Members));
        foreach (var member in state.Members)
            if (only is not { } one || one.Equals(member)) PairingTransport.Send(member, line);
        state.Touch();
    }

    /// True for a line from a member, who is noted as heard from.
    private bool From(PartnerIdentity sender)
    {
        if (state.Find(sender) is not { } member) return false;
        state.Heard(member);
        return true;
    }

    /// A meaningful pairing event, in place of the hidden line that carried it.
    private static void Echo(string text) => Plugin.ChatGui.Print($"[PoseKit] {text}");

    /// Every PoseKit keyword starts with this, newer ones this version doesn't know included.
    private const string ProtocolPrefix = "posekit";

    /// Protocol tells are hidden both ways; meaningful events print their own [PoseKit] line.
    private void OnChatMessage(IHandleableChatMessage message)
    {
        var sent = message.LogKind == XivChatType.TellOutgoing;
        if (!sent && message.LogKind != XivChatType.TellIncoming) return;

        var text = message.Message.TextValue.Trim();
        if (!text.StartsWith(ProtocolPrefix, StringComparison.OrdinalIgnoreCase)) return;
        message.PreventOriginal();
        Plugin.Log.Debug($"[PoseKit] Pairing tell {(sent ? "to" : "from")} {message.Sender.TextValue}: {text}");
        if (sent) return;

        var (senderName, senderWorld) = ExtractNameAndWorld(message.Sender);
        if (senderName is null || senderWorld is null) return;
        Handle(new PartnerIdentity(senderName, senderWorld), text);
    }

    /// One received protocol line, from a tell or the sync outbox. <paramref name="sender"/> comes from the game.
    public void Handle(PartnerIdentity sender, string text)
    {
        text = text.Trim();
        if (!text.StartsWith(ProtocolPrefix, StringComparison.OrdinalIgnoreCase)) return;
        // The spelling this side knows the member by, so what the handlers pass on compares equal to it.
        if (state.Find(sender) is { } known) sender = known;
        if (Blocked(sender)) return;

        if (HandleGroupLine(sender, text)) return;

        if (text.StartsWith(ShareAnswerKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            var parts = text[ShareAnswerKeyword.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && Sharing.ShareIds.IsValid(parts[0]) && int.TryParse(parts[1], out var code)
                && Enum.IsDefined(typeof(Sharing.ShareAnswer), code))
            {
                state.Touch();
                ShareAnswered?.Invoke(sender, parts[0], (Sharing.ShareAnswer)code);
            }
            return;
        }

        if (text.StartsWith(ShareConnectKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            if (Sharing.PeerSignal.Parse(text[ShareConnectKeyword.Length..]) is { } signal)
            {
                state.Touch();
                ShareConnectReceived?.Invoke(sender, signal);
            }
            return;
        }

#if DEBUG
        if (text.StartsWith(ShareTestKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            var parts = text[ShareTestKeyword.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && Sharing.ShareIds.IsValid(parts[0])
                && long.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var size))
            {
                byte[] sha;
                try { sha = Sharing.ShareIds.Base64UrlDecode(parts[2]); }
                catch (FormatException) { return; }
                if (sha.Length != 32) return;
                state.Touch();
                ShareTestOffered?.Invoke(sender, parts[0], size, sha);
            }
            return;
        }
#endif

        if (text.StartsWith(ShareOfferKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            if (Sharing.ShareOffer.Parse(text[ShareOfferKeyword.Length..]) is { } offer)
            {
                state.Touch();
                ShareOffered?.Invoke(sender, offer);
            }
            return;
        }

        if (text.StartsWith(InviteKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var inviteId = text[InviteKeyword.Length..].Trim();
            if (inviteId.Length > 0)
            {
                state.SetPendingInvite(sender, inviteId);
                Echo($"{sender.Name} invited you to pair. Accept in the notification, the library (/posekit lib) or PoseKit's pairing panel.");
            }
            return;
        }

        if (text.StartsWith(AcceptKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var inviteId = text[AcceptKeyword.Length..].Trim();
            if (state.OutgoingInvite is { } outgoing && outgoing.InviteId == inviteId && outgoing.Target.Matches(sender.Name, sender.World)
                && invitedIntoId == null && !state.Active)
            {
                state.Activate(sender);
                Caps(sender);
                Echo($"Paired with {sender.Name}.");
            }
            return;
        }

        if (text.StartsWith(UnpairKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (state.Find(sender) is { } leaver)
            {
                var wasGroup = state.IsGroup;
                state.RemoveMember(leaver);
                Echo(wasGroup ? $"{sender.Name} left the group. You're still paired with {Names(state.Members)}." : $"{sender.Name} ended the pairing.");
                PartnerUnpaired?.Invoke(leaver);
            }
            return;
        }

        if (text.StartsWith(QueueKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var name = text[QueueKeyword.Length..].Trim();
            if (name.Length > 0 && From(sender))
            {
                state.Touch();
                QueueSignalReceived?.Invoke(sender, name);
            }
            return;
        }

        if (text.StartsWith(CoupleCaptureReplyKeyword, StringComparison.OrdinalIgnoreCase))
        {
            // Must come before CoupleCaptureKeyword, which is a prefix of this one.
            if (!From(sender)) return;
            var (requestId, tail) = SplitFirstToken(text[CoupleCaptureReplyKeyword.Length..].Trim());
            if (requestId.Length > 0 && TryParseCapturedState(tail, compoundParts: 2, out var captured, out _))
            {
                state.Touch();
                CoupleCaptureReplyReceived?.Invoke(sender, requestId, captured);
            }
            return;
        }

        if (text.StartsWith(CoupleCaptureKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            if (TryParseAnchorHint(text[CoupleCaptureKeyword.Length..].Trim(), out var requestId, out var hint) && requestId.Length > 0)
            {
                state.Touch();
                PartnerCaptureRequested?.Invoke(sender, requestId, hint);
            }
            return;
        }

        if (text.StartsWith(CoupleRelayKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            if (TryParseCapturedState(text[CoupleRelayKeyword.Length..].Trim(), compoundParts: 3, out var captured, out var presetName)
                && presetName.Length > 0)
            {
                state.Touch();
                CoupleRelayReceived?.Invoke(sender, presetName, captured);
            }
            return;
        }

        if (text.StartsWith(RetiredBoneAlignKeyword, StringComparison.OrdinalIgnoreCase)) return;

        if (text.StartsWith(PairingComposer.BodyKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            state.Touch();
            BodyLineReceived?.Invoke(sender, text[PairingComposer.BodyKeyword.Length..].Trim());
            return;
        }

        if (text.StartsWith(LineUpKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            state.Touch();
            PartnerLinedUp?.Invoke(sender);
            return;
        }

        if (text.StartsWith(LoopSyncKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            state.Touch();
            PartnerSyncedLoops?.Invoke(sender);
            return;
        }

        if (text.StartsWith(CoupleAnswerKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            var (verdict, presetName) = SplitFirstToken(text[CoupleAnswerKeyword.Length..].Trim());
            if (verdict is "0" or "1" or "2" or "3" && presetName.Length > 0)
            {
                state.Touch();
                CoupleAnswerReceived?.Invoke(sender, presetName, (CoupleAnswer)(verdict[0] - '0'));
            }
            return;
        }

        if (text.StartsWith(RelayCancelKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            var cancelledName = text[RelayCancelKeyword.Length..].Trim();
            if (cancelledName.Length > 0)
            {
                state.Touch();
                RelayCancelReceived?.Invoke(sender, cancelledName);
            }
            return;
        }

        // Both before "posekitrole", which prefixes them.
        if (text.StartsWith(PairingComposer.RoleCancelKeyword, StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith(PairingComposer.RoleGoKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            var go = text.StartsWith(PairingComposer.RoleGoKeyword, StringComparison.OrdinalIgnoreCase);
            var sceneId = text[(go ? PairingComposer.RoleGoKeyword : PairingComposer.RoleCancelKeyword).Length..].Trim();
            if (!GroupRoster.IsId(sceneId)) return;
            if (go) GroupSceneStarted?.Invoke(sender, sceneId);
            else GroupSceneCancelled?.Invoke(sender, sceneId);
            return;
        }

        if (text.StartsWith(RoleRelayKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return;
            var roleBody = text[RoleRelayKeyword.Length..].Trim();
            if (roleBody.StartsWith('@'))
            {
                // A scene for three or four: "@<sceneId> <role> <map>" in front of the usual fields.
                var (fields, sceneName) = SplitTokens(roleBody, 8);
                if (fields.Length == 8 && sceneName.Length > 0 && GroupRoster.IsId(fields[0][1..])
                    && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var roleIndex) && roleIndex is >= 0 and <= 3
                    && fields[2].Length is >= 3 and <= GroupRoster.MostMembers)
                    GroupRoleRelayReceived?.Invoke(sender, fields[0][1..], roleIndex, fields[2], sceneName,
                        new RoleHashes(fields[3], fields[4], fields[5], fields[6], fields[7]));
                return;
            }
            var (tokens, name) = SplitTokens(text[RoleRelayKeyword.Length..].Trim(), 5);
            if (tokens.Length == 5 && name.Length > 0)
            {
                state.Touch();
                RoleRelayReceived?.Invoke(sender, name, new RoleHashes(tokens[0], tokens[1], tokens[2], tokens[3], tokens[4]));
            }
            return;
        }

        if (text.StartsWith(OverrideToggleKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var value = text[OverrideToggleKeyword.Length..].Trim();
            if (!From(sender)) return;
            state.Touch();

            // The toggle is shared, so mirror it locally. Never reply, or the two sides would
            // ping-pong forever.
            if (value.Equals("on", StringComparison.OrdinalIgnoreCase))
            {
                state.SetOverrideOf(sender, true);
                state.SetLocalOverrideEnabled(true);
                Echo($"{sender.Name} turned override on.");
            }
            else if (value.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                state.SetOverrideOf(sender, false);
                state.SetLocalOverrideEnabled(false);
                Echo($"{sender.Name} turned override off.");
            }
            return;
        }

        if (text.StartsWith(ForceSelectKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var (tokens, name) = SplitTokens(text[ForceSelectKeyword.Length..].Trim(), 4);
            if (tokens.Length == 4 && name.Length > 0 && From(sender))
            {
                state.Touch();
                var hashes = new ForceSelectionHashes(tokens[0], tokens[1], tokens[2], tokens[3]);
                ForceSelectionReceived?.Invoke(sender, name, hashes);
            }
        }
    }

    /// The lines that form and keep a group. True when <paramref name="text"/> was one of them.
    private bool HandleGroupLine(PartnerIdentity sender, string text)
    {
        if (text.StartsWith(PairingComposer.CapsKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (state.Find(sender) is not { } member)
            {
                AnswerStale(sender);
                return true;
            }
            From(sender);
            // It may be their hello after a restart: they hold this side away until they hear from it. Answered
            // unless this side said the same just now, so two never answer each other for ever.
            if (!capsSentAt.TryGetValue(member.TellAddress, out var sent) || Environment.TickCount64 - sent > CapsReplyGapMs) Caps(member);
            state.NoteKnowsGroups(sender);
            // Also how a member who missed the roster asks for it.
            if (state.GroupId != null) SendRoster(sender);
            return true;
        }

        if (text.StartsWith(PairingComposer.GroupInviteKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var (fields, rosterText) = SplitTokens(text[PairingComposer.GroupInviteKeyword.Length..].Trim(), 2);
            if (fields.Length != 2 || !GroupRoster.IsId(fields[0]) || fields[1].Length == 0 || Own() is not { } me) return true;
            // The members as the inviter gives them: the inviter among them, this player not, and room for one more.
            if (GroupRoster.Parse(rosterText) is not { } members || members.Count >= GroupRoster.MostMembers
                || !members.Any(member => member.Matches(sender.Name, sender.World))
                || members.Any(member => member.Matches(me.Name, me.World))) return true;
            state.SetPendingInvite(sender, fields[1], (fields[0], members));
            Echo($"{sender.Name} invited you into a group with {Names(members.Where(member => !member.Matches(sender.Name, sender.World)).ToList())}. " +
                 "Accept in the notification, the library (/posekit lib) or PoseKit's pairing panel.");
            return true;
        }

        if (text.StartsWith(PairingComposer.GroupJoinKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var fields = text[PairingComposer.GroupJoinKeyword.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 2 || !GroupRoster.IsId(fields[0]) || !state.Active || state.IsMember(sender)) return true;
            if (state.OutgoingInvite is { } outgoing && outgoing.InviteId == fields[1] && outgoing.Target.Matches(sender.Name, sender.World)
                && invitedIntoId == fields[0])
            {
                invitedIntoId = null;
                if (state.GroupId == null) state.SetGroupId(fields[0]);
                if (!state.AddMember(sender))
                {
                    state.CancelOutgoingInvite();
                    return true;
                }
                SendRoster();
                Echo($"{sender.Name} joined your group.");
                return true;
            }
            // Not this side's invite: believed once a member's roster names them (see Tick for a roster that never comes).
            if (!joinClaims.Any(claim => claim.Who.Matches(sender.Name, sender.World)))
                joinClaims.Add((sender, Environment.TickCount64, false));
            return true;
        }

        if (text.StartsWith(PairingComposer.GroupRosterKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender) || Own() is not { } me) return true;
            var (fields, rosterText) = SplitTokens(text[PairingComposer.GroupRosterKeyword.Length..].Trim(), 1);
            if (fields.Length != 1 || GroupRoster.Parse(rosterText) is not { } roster) return true;
            var verdict = GroupRoster.Judge(me, state.Members, state.GroupId, sender, fields[0], roster);
            if (!verdict.Accepted) return true;
            state.NoteKnowsGroups(sender);
            state.SetGroupId(verdict.GroupId);
            foreach (var added in verdict.Added)
            {
                if (!state.AddMember(added)) continue;
                joinClaims.RemoveAll(claim => claim.Who.Matches(added.Name, added.World));
                Echo($"{added.Name} joined your group.");
            }
            if (verdict.Resend) SendRoster();
            return true;
        }

        if (text.StartsWith(PairingComposer.SoloKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!From(sender)) return true;
            var value = text[PairingComposer.SoloKeyword.Length..].Trim();
            if (value is "on" or "off") state.SetSoloOf(sender, value == "on");
            return true;
        }

        return false;
    }

    /// "&lt;requestId&gt; &lt;anchorKind&gt; &lt;entryId&gt; &lt;furnitureName&gt;". Any bad field
    /// drops the tell.
    private static bool TryParseAnchorHint(string body, out string requestId, out AnchorHint hint)
    {
        hint = default;
        var (idToken, r1) = SplitFirstToken(body);
        var (anchorKindToken, r2) = SplitFirstToken(r1);
        var (entryIdToken, furnitureName) = SplitFirstToken(r2);
        requestId = idToken;

        if (!int.TryParse(anchorKindToken, NumberStyles.None, CultureInfo.InvariantCulture, out var anchorKind)) return false;
        if (!uint.TryParse(entryIdToken, NumberStyles.None, CultureInfo.InvariantCulture, out var entryId)) return false;

        hint = new AnchorHint(anchorKind, entryId, furnitureName);
        return true;
    }

    /// Parses PairingComposer.ComposeCapturedStateTail. Any bad field drops the tell.
    /// <paramref name="compoundParts"/> is 3 when a preset name follows, returned in
    /// <paramref name="extra"/>.
    private static bool TryParseCapturedState(string body, int compoundParts, out CapturedPoseState state, out string extra)
    {
        state = default;
        extra = "";

        var (tokens, remainder) = SplitTokens(body, 16);
        if (tokens.Length < 16) return false;
        var ic = CultureInfo.InvariantCulture;

        if (!uint.TryParse(tokens[0], NumberStyles.None, ic, out var emoteModeId)) return false;
        if (!byte.TryParse(tokens[1], NumberStyles.None, ic, out var cposeState)) return false;
        if (!float.TryParse(tokens[2], NumberStyles.Float, ic, out var offX)) return false;
        if (!float.TryParse(tokens[3], NumberStyles.Float, ic, out var offY)) return false;
        if (!float.TryParse(tokens[4], NumberStyles.Float, ic, out var offZ)) return false;
        if (!float.TryParse(tokens[5], NumberStyles.Float, ic, out var offRot)) return false;
        if (!int.TryParse(tokens[6], NumberStyles.None, ic, out var anchorKind)) return false;
        if (!uint.TryParse(tokens[7], NumberStyles.None, ic, out var anchorNum)) return false;
        if (!float.TryParse(tokens[8], NumberStyles.Float, ic, out var ax)) return false;
        if (!float.TryParse(tokens[9], NumberStyles.Float, ic, out var ay)) return false;
        if (!float.TryParse(tokens[10], NumberStyles.Float, ic, out var az)) return false;
        if (!float.TryParse(tokens[11], NumberStyles.Float, ic, out var arot)) return false;
        if (!int.TryParse(tokens[12], NumberStyles.None, ic, out var hasPenumbra)) return false;
        var modDirectoryHash = tokens[13];
        var groupNameHash = tokens[14];
        var optionNameHash = tokens[15];

        var compound = remainder.Split('|', compoundParts);
        if (compound.Length < compoundParts) return false;
        var furnitureName = compound[0];
        var modName = compound[1];
        if (compoundParts > 2) extra = compound[2];

        PresetAnchor? anchor = anchorKind switch
        {
            1 => PresetAnchor.FromSpot(new LocationAnchor
            {
                TerritoryType = anchorNum, Position = new System.Numerics.Vector3(ax, ay, az), Rotation = arot,
            }),
            2 => PresetAnchor.FromFurniture(new FurnitureAnchor
            {
                EntryId = anchorNum, FurnitureName = furnitureName,
                RelativePosition = new System.Numerics.Vector3(ax, ay, az), RelativeRotation = arot,
            }),
            _ => null,
        };

        // Hashes are stored as "#<hash>" and resolved against local mods at play time.
        PenumbraLink? penumbra = hasPenumbra != 0
            ? new PenumbraLink
            {
                ModDirectory = $"#{modDirectoryHash}",
                ModName = modName,
                GroupName = groupNameHash == "0" ? "" : $"#{groupNameHash}",
                OptionName = groupNameHash == "0" ? "" : $"#{optionNameHash}",
            }
            : null;

        state = new CapturedPoseState(new PoseIdentifier(emoteModeId, cposeState), new PoseOffset { Position = new System.Numerics.Vector3(offX, offY, offZ), Rotation = offRot }, anchor, penumbra);
        return true;
    }

    private static (string First, string Remainder) SplitFirstToken(string text)
    {
        var trimmed = text.Trim();
        var spaceIndex = trimmed.IndexOf(' ');
        return spaceIndex < 0 ? (trimmed, "") : (trimmed[..spaceIndex], trimmed[(spaceIndex + 1)..].Trim());
    }

    /// Reads up to <paramref name="count"/> leading tokens and returns the rest untouched.
    private static (string[] Tokens, string Remainder) SplitTokens(string text, int count)
    {
        var tokens = new List<string>(count);
        var remaining = text;
        for (var i = 0; i < count; i++)
        {
            var (token, rest) = SplitFirstToken(remaining);
            if (token.Length == 0) break;
            tokens.Add(token);
            remaining = rest;
        }
        return (tokens.ToArray(), remaining);
    }

    /// Uses the PlayerPayload when present, else the "Name Surname@World" text.
    private static (string? Name, string? World) ExtractNameAndWorld(SeString sender)
    {
        var playerPayload = sender.Payloads.OfType<PlayerPayload>().FirstOrDefault();
        if (playerPayload is not null)
            return (playerPayload.PlayerName, playerPayload.World.Value.Name.ExtractText());

        var text = sender.TextValue.Trim();
        var atIndex = text.IndexOf('@');
        return atIndex >= 0 ? (text[..atIndex].Trim(), text[(atIndex + 1)..].Trim()) : (null, null);
    }
}
