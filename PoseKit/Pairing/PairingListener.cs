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
/// message text. Only the peer, or the character this side invited, is listened to after an invite.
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

    /// A body line from the partner (the text after "posekitbody "), for BodySync.
    public event Action<PartnerIdentity, string>? BodyLineReceived;

    /// The partner lined up on this player, so this side must not be lined up on them too.
    public event Action<PartnerIdentity>? PartnerLinedUp;

    /// The partner matched the loops on their screen; this side does the same on its own.
    public event Action<PartnerIdentity>? PartnerSyncedLoops;

    public event Action<PartnerIdentity, string, ForceSelectionHashes>? ForceSelectionReceived;

    /// Only the partner's own unpair; an idle timeout or this side's Unpair doesn't raise it.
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

    /// Ends an idle pairing locally. The partner's timer ends theirs at about the same time.
    public void Tick()
    {
        if (!state.Active) return;
        if (state.TicksSinceActivity > StaleTimeoutMs)
            state.Clear();
    }

    public void InitiatePairing(PartnerIdentity target)
    {
        var inviteId = Guid.NewGuid().ToString("N")[..8];
        state.SetOutgoingInvite(target, inviteId);
        PairingTransport.Send(target, PairingComposer.ComposeInvite(inviteId));
        state.Touch();
        Echo($"Pairing invite sent to {target}.");
    }

    public void AcceptPending()
    {
        if (state.PendingInvite is not { } pending) return;
        PairingTransport.Send(pending.Sender, PairingComposer.ComposeAccept(pending.InviteId));
        state.Activate(pending.Sender);
        Echo($"Paired with {pending.Sender.Name}.");
    }

    public void RequestPartnerCapture(string requestId, PresetAnchor? anchorHint)
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeCoupleCaptureRequest(requestId, anchorHint));
        state.Touch();
    }

    public void ReplyToCoupleCapture(PartnerIdentity target, string requestId, CapturedPoseState captured)
    {
        if (state.Peer is not { } peer || !peer.Equals(target)) return;
        PairingTransport.Send(peer, PairingComposer.ComposeCoupleCaptureReply(requestId, captured.Pose, captured.Offset, captured.Anchor, captured.Penumbra));
        state.Touch();
    }

    public void RelayCouplePreset(string presetName, CapturedPoseState captured)
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeCoupleRelay(presetName, captured.Pose, captured.Offset, captured.Anchor, captured.Penumbra));
        state.Touch();
    }

    /// Sends a body line to the partner. Profiles and events go by whichever path PairingTransport picks.
    public void SendBody(string rest)
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeBody(rest));
        state.Touch();
    }

    public void AnnounceLineUp()
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeLineUp());
        state.Touch();
    }

    public void AnnounceLoopSync()
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeLoopSync());
        state.Touch();
    }

    public void AnswerCoupleRelay(string presetName, CoupleAnswer answer)
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeCoupleAnswer(presetName, answer));
        state.Touch();
    }

    public void RelayRole(string name, RoleHashes role)
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeRoleRelay(name, role));
        state.Touch();
    }

    /// Withdraws a relay the partner hasn't answered yet.
    public void CancelRelay(string name)
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeRelayCancel(name));
        state.Touch();
    }

    public void SendOverrideToggle(bool enabled)
    {
        if (state.Peer is not { } peer) return;
        PairingTransport.Send(peer, PairingComposer.ComposeOverrideToggle(enabled));
        state.Touch();
    }

    /// Clears locally and tells the partner, best effort.
    public void Unpair()
    {
        if (state.Peer is { } peer)
        {
            PairingTransport.Send(peer, PairingComposer.ComposeUnpair());
            Echo($"Ended the pairing with {peer.Name}.");
        }
        state.Clear();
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

        if (text.StartsWith(ShareAnswerKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!state.Active || state.Peer is not { } answerPeer || !answerPeer.Equals(sender)) return;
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
            if (!state.Active || state.Peer is not { } sharePeer || !sharePeer.Equals(sender)) return;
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
            if (!state.Active || state.Peer is not { } testPeer || !testPeer.Equals(sender)) return;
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
            if (!state.Active || state.Peer is not { } offerPeer || !offerPeer.Equals(sender)) return;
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
            if (state.OutgoingInvite is { } outgoing && outgoing.InviteId == inviteId && outgoing.Target.Equals(sender))
            {
                state.Activate(sender);
                Echo($"Paired with {sender.Name}.");
            }
            return;
        }

        if (text.StartsWith(UnpairKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (state.Active && state.Peer is { } peer && peer.Equals(sender))
            {
                state.Clear();
                Echo($"{sender.Name} ended the pairing.");
                PartnerUnpaired?.Invoke(sender);
            }
            return;
        }

        if (text.StartsWith(QueueKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var name = text[QueueKeyword.Length..].Trim();
            if (name.Length > 0 && state.Active && state.Peer is { } peer && peer.Equals(sender))
            {
                state.Touch();
                QueueSignalReceived?.Invoke(sender, name);
            }
            return;
        }

        if (text.StartsWith(CoupleCaptureReplyKeyword, StringComparison.OrdinalIgnoreCase))
        {
            // Must come before CoupleCaptureKeyword, which is a prefix of this one.
            if (!state.Active || state.Peer is not { } replyPeer || !replyPeer.Equals(sender)) return;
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
            if (!state.Active || state.Peer is not { } capturePeer || !capturePeer.Equals(sender)) return;
            if (TryParseAnchorHint(text[CoupleCaptureKeyword.Length..].Trim(), out var requestId, out var hint) && requestId.Length > 0)
            {
                state.Touch();
                PartnerCaptureRequested?.Invoke(sender, requestId, hint);
            }
            return;
        }

        if (text.StartsWith(CoupleRelayKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!state.Active || state.Peer is not { } relayPeer || !relayPeer.Equals(sender)) return;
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
            if (!state.Active || state.Peer is not { } bodyPeer || !bodyPeer.Equals(sender)) return;
            state.Touch();
            BodyLineReceived?.Invoke(sender, text[PairingComposer.BodyKeyword.Length..].Trim());
            return;
        }

        if (text.StartsWith(LineUpKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!state.Active || state.Peer is not { } linedUpPeer || !linedUpPeer.Equals(sender)) return;
            state.Touch();
            PartnerLinedUp?.Invoke(sender);
            return;
        }

        if (text.StartsWith(LoopSyncKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!state.Active || state.Peer is not { } loopPeer || !loopPeer.Equals(sender)) return;
            state.Touch();
            PartnerSyncedLoops?.Invoke(sender);
            return;
        }

        if (text.StartsWith(CoupleAnswerKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!state.Active || state.Peer is not { } answerPeer || !answerPeer.Equals(sender)) return;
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
            if (!state.Active || state.Peer is not { } cancelPeer || !cancelPeer.Equals(sender)) return;
            var cancelledName = text[RelayCancelKeyword.Length..].Trim();
            if (cancelledName.Length > 0)
            {
                state.Touch();
                RelayCancelReceived?.Invoke(sender, cancelledName);
            }
            return;
        }

        if (text.StartsWith(RoleRelayKeyword, StringComparison.OrdinalIgnoreCase))
        {
            if (!state.Active || state.Peer is not { } rolePeer || !rolePeer.Equals(sender)) return;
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
            if (!state.Active || state.Peer is not { } togglePeer || !togglePeer.Equals(sender)) return;
            state.Touch();

            // The toggle is shared, so mirror it locally. Never reply, or the two sides would
            // ping-pong forever.
            if (value.Equals("on", StringComparison.OrdinalIgnoreCase))
            {
                state.SetPartnerOverrideEnabled(true);
                state.SetLocalOverrideEnabled(true);
                Echo($"{sender.Name} turned override on.");
            }
            else if (value.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                state.SetPartnerOverrideEnabled(false);
                state.SetLocalOverrideEnabled(false);
                Echo($"{sender.Name} turned override off.");
            }
            return;
        }

        if (text.StartsWith(ForceSelectKeyword, StringComparison.OrdinalIgnoreCase))
        {
            var (tokens, name) = SplitTokens(text[ForceSelectKeyword.Length..].Trim(), 4);
            if (tokens.Length == 4 && name.Length > 0 && state.Active && state.Peer is { } forcePeer && forcePeer.Equals(sender))
            {
                state.Touch();
                var hashes = new ForceSelectionHashes(tokens[0], tokens[1], tokens[2], tokens[3]);
                ForceSelectionReceived?.Invoke(sender, name, hashes);
            }
        }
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
