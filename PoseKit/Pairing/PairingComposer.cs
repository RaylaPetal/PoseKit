namespace PoseKit.Pairing;

using System.Collections.Generic;
using System.Globalization;
using PoseKit.Presets;

/// <summary>Builds pairing protocol lines (the 3.0.2.4 wire format, unaddressed); PairingTransport carries them to the
/// partner through the sync outbox or a hidden tell.
///
/// Free text always goes last, '|'-joined, so it can contain spaces without escaping. The parser only
/// splits the fixed leading fields.
/// </summary>
public static class PairingComposer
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
    /// Body profiles and DPS events (see Body/BodySync). Shared with the listener, which hands the rest to BodySync.
    public const string BodyKeyword = "posekitbody";
    private const string LineUpKeyword = "posekitlineup";
    private const string LoopSyncKeyword = "posekitloopsync";
    private const string RelayCancelKeyword = "posekitcouplecancel";
    private const string RoleRelayKeyword = "posekitrole";
    private const string ShareConnectKeyword = "posekitsharec";
    private const string ShareOfferKeyword = "posekitshare";
    private const string ShareAnswerKeyword = "posekitshareanswer";
#if DEBUG
    private const string ShareTestKeyword = "posekitsharetest";
#endif

    /// Group lines (group-pairing). Builds before groups ignore them all.
    public const string CapsKeyword = "posekitcaps";
    public const string GroupInviteKeyword = "posekitginvite";
    public const string GroupJoinKeyword = "posekitgjoin";
    public const string GroupRosterKeyword = "posekitgroster";
    public const string SoloKeyword = "posekitsolo";
    public const string RoleCancelKeyword = "posekitrolecancel";
    public const string RoleGoKeyword = "posekitrolego";

    /// "My build knows groups": sent once as a pairing of two starts, and again to ask a member for the roster.
    public static string ComposeCaps() => $"{CapsKeyword} g1";

    /// Invites a player into the group, naming its current members (the inviter among them).
    public static string ComposeGroupInvite(string groupId, string inviteId, IEnumerable<PartnerIdentity> members) =>
        $"{GroupInviteKeyword} {groupId} {inviteId} {GroupRoster.Format(members)}";

    /// The invited player's accept, to every member the invite named.
    public static string ComposeGroupJoin(string groupId, string inviteId) => $"{GroupJoinKeyword} {groupId} {inviteId}";

    /// The whole group as the sender knows it.
    public static string ComposeGroupRoster(string groupId, IEnumerable<PartnerIdentity> roster) =>
        $"{GroupRosterKeyword} {groupId} {GroupRoster.Format(roster)}";

    /// In a group only: this side plays solo, so nobody waits for its pick.
    public static string ComposeSolo(bool solo) => $"{SoloKeyword} {(solo ? "on" : "off")}";

    /// One role of a scene for three or four: the scene's id, the receiver's role and who has which
    /// (<paramref name="map"/>: one digit per member in roster order, '-' for a member with no role).
    public static string ComposeGroupRoleRelay(string sceneId, int roleIndex, string map, string name, RoleHashes role) =>
        $"{RoleRelayKeyword} @{sceneId} {roleIndex.ToString(CultureInfo.InvariantCulture)} {map} {role.ModDirectoryHash} {role.GroupNameHash} " +
        $"{role.OptionNameHash} {role.TriggerHash} {role.OptionKeyHash} {name}";

    /// Ends a scene for three or four for everyone asked.
    public static string ComposeRoleCancel(string sceneId) => $"{RoleCancelKeyword} {sceneId}";

    /// Everyone accepted a scene for three or four: all play now.
    public static string ComposeRoleGo(string sceneId) => $"{RoleGoKeyword} {sceneId}";

    public static string ComposeInvite(string inviteId) => $"{InviteKeyword} {inviteId}";

    public static string ComposeAccept(string inviteId) => $"{AcceptKeyword} {inviteId}";

    public static string ComposeUnpair() =>
        $"{UnpairKeyword}";

    public static string ComposeQueueSignal(string name) =>
        $"{QueueKeyword} {name}";

    /// Asks the partner to capture their own pose state. Only the anchor kind (and furniture item)
    /// is sent, so the partner anchors its own position. A partner anchor is sent as kind 0, since
    /// the partner is the root and is captured unanchored.
    public static string ComposeCoupleCaptureRequest(string requestId, PresetAnchor? anchorHint)
    {
        var anchorKind = anchorHint?.Spot != null ? 1 : anchorHint?.Furniture != null ? 2 : 0;
        var entryId = anchorHint?.Furniture?.EntryId ?? 0u;
        var ic = CultureInfo.InvariantCulture;
        return $"{CoupleCaptureKeyword} {requestId} {anchorKind} " +
               $"{entryId.ToString(ic)} {anchorHint?.Furniture?.FurnitureName ?? ""}";
    }

    /// The reply to a capture request, tagged with its request id.
    public static string ComposeCoupleCaptureReply(string requestId,
        PoseIdentifier pose, PoseOffset offset, PresetAnchor? anchor, PenumbraLink? penumbra) =>
        $"{CoupleCaptureReplyKeyword} {requestId} " +
        $"{ComposeCapturedStateTail(pose, offset, anchor, penumbra, presetName: null)}";

    /// Relays a couple preset's partner half. The sender waits for the answer before playing.
    public static string ComposeCoupleRelay(string presetName,
        PoseIdentifier pose, PoseOffset offset, PresetAnchor? anchor, PenumbraLink? penumbra) =>
        $"{CoupleRelayKeyword} " +
        $"{ComposeCapturedStateTail(pose, offset, anchor, penumbra, presetName)}";

    /// One body line: "p ..." for a profile, "e verb ..." for an event. Older versions ignore it.
    public static string ComposeBody(string rest) => $"{BodyKeyword} {rest}";

    /// Asks the partner's PoseKit to match this side's loop to theirs on their screen. Carries no times: animation time
    /// isn't shared between clients. Older versions ignore it.
    public static string ComposeLoopSync() => LoopSyncKeyword;

    /// Says this side just lined up on the partner, so theirs stops following this one. Older versions ignore it.
    public static string ComposeLineUp() => LineUpKeyword;

    /// Asks the partner to play one role of a two-role animation. The sender waits for the answer
    /// before playing its own role.
    public static string ComposeRoleRelay(string name, RoleHashes role) =>
        $"{RoleRelayKeyword} {role.ModDirectoryHash} {role.GroupNameHash} " +
        $"{role.OptionNameHash} {role.TriggerHash} {role.OptionKeyHash} {name}";

    /// The one answer to a couple relay or role relay.
    public static string ComposeCoupleAnswer(string presetName, CoupleAnswer answer) =>
        $"{CoupleAnswerKeyword} {(int)answer} {presetName}";

    /// Withdraws an unanswered couple or role relay. Older versions ignore it.
    public static string ComposeRelayCancel(string name) =>
        $"{RelayCancelKeyword} {name}";

    /// Wire format for a captured pose state: fixed fields first, then furniture name, mod name and
    /// optional preset name joined by '|'. Mod, group and option travel as hashes; the mod name is
    /// only for the not-found notice.
    private static string ComposeCapturedStateTail(PoseIdentifier pose, PoseOffset offset, PresetAnchor? anchor,
        PenumbraLink? penumbra, string? presetName)
    {
        var ic = CultureInfo.InvariantCulture;
        var anchorKind = anchor?.Spot != null ? 1 : anchor?.Furniture != null ? 2 : 0;
        var (anchorNum, ax, ay, az, arot, furnitureName) = anchor?.Spot is { } spot
            ? (spot.TerritoryType, spot.Position.X, spot.Position.Y, spot.Position.Z, spot.Rotation, "")
            : anchor?.Furniture is { } furniture
                ? (furniture.EntryId, furniture.RelativePosition.X, furniture.RelativePosition.Y,
                    furniture.RelativePosition.Z, furniture.RelativeRotation, furniture.FurnitureName)
                : (0u, 0f, 0f, 0f, 0f, "");
        var modDirectoryHash = penumbra?.ModDirectory is { Length: > 0 } dir ? ModDirectoryHash.Compute(dir) : "0";

        // "0" means not applicable; real hashes are always 8 hex characters.
        var (groupNameHash, optionNameHash) = penumbra?.GroupName is { Length: > 0 } group
            ? (ModDirectoryHash.Compute(group), ModDirectoryHash.Compute(penumbra!.OptionName))
            : ("0", "0");

        var tokens = string.Join(' ', new[]
        {
            pose.EmoteModeId.ToString(ic), pose.CPoseState.ToString(ic),
            Number(offset.Position.X), Number(offset.Position.Y), Number(offset.Position.Z),
            Number(offset.Rotation),
            anchorKind.ToString(ic), anchorNum.ToString(ic),
            Number(ax), Number(ay), Number(az), Number(arot),
            (penumbra != null ? 1 : 0).ToString(ic),
            modDirectoryHash, groupNameHash, optionNameHash,
        });

        var compoundParts = new List<string> { furnitureName, penumbra?.ModName ?? "" };
        if (presetName != null) compoundParts.Add(presetName);

        return $"{tokens} {string.Join('|', compoundParts)}";
    }

    /// Millimetre (and milliradian) precision keeps a couple-preset line short enough for the sync outbox. Any float
    /// parses on the other side, so 3.0.2.4 reads it too.
    private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static string ComposeOverrideToggle(bool enabled) =>
        $"{OverrideToggleKeyword} {(enabled ? "on" : "off")}";

    /// Names what the partner should play under mutual override. For a mod pose it also carries the
    /// mod, group, option and trigger hashes ("0" when not applicable), since one option can have
    /// several triggers.
    public static string ComposeForceSelection(string name,
        PenumbraLink? penumbra = null, string? triggerText = null)
    {
        var modDirectoryHash = penumbra?.ModDirectory is { Length: > 0 } dir ? ModDirectoryHash.Compute(dir) : "0";
        var (groupNameHash, optionNameHash) = penumbra?.GroupName is { Length: > 0 } group
            ? (ModDirectoryHash.Compute(group), ModDirectoryHash.Compute(penumbra!.OptionName))
            : ("0", "0");
        var triggerHash = penumbra != null && triggerText is { Length: > 0 } t ? ModDirectoryHash.Compute(t) : "0";
        return $"{ForceSelectKeyword} {modDirectoryHash} {groupNameHash} {optionNameHash} {triggerHash} {name}";
    }

    /// Offers the partner a mod (or only where to get it, for a link-only offer).
    public static string ComposeShareOffer(Sharing.ShareOffer offer) => $"{ShareOfferKeyword} {offer.Format()}";

    /// How a share ended, from either side.
    public static string ComposeShareAnswer(string shareId, Sharing.ShareAnswer answer) =>
        $"{ShareAnswerKeyword} {shareId} {((int)answer).ToString(CultureInfo.InvariantCulture)}";

    /// One side's direct-connection setup for a mod share (see PeerSignal).
    public static string ComposeShareConnect(Sharing.PeerSignal signal) => $"{ShareConnectKeyword} {signal.Format()}";

#if DEBUG
    /// Debug builds only: offers the partner a random test file for the direct-connection spike (/posekit p2ptest).
    public static string ComposeShareTest(string shareId, long size, byte[] sha256) =>
        $"{ShareTestKeyword} {shareId} {size.ToString(CultureInfo.InvariantCulture)} {Sharing.ShareIds.Base64UrlEncode(sha256)}";
#endif
}
