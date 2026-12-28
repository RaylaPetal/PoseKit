namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// The current pairing, held in memory for this session only: one to three other players (a group once there are two
/// or more, with an id every member shares).
///
/// <see cref="Peer"/> is the member in focus: the one the player picked last, else the first. Everything that acts on
/// "the partner" acts on them, so a pairing of two reads exactly as it did before groups.
///
/// Override and solo play are standing local preferences that survive a re-pair. The activity
/// timestamps are used to drop a member, or the pairing, that's gone idle.
/// </summary>
public sealed class PairingState
{
    /// Three others: a group is four at most.
    public const int MostOthers = GroupRoster.MostMembers - 1;

    private readonly List<PartnerIdentity> members = [];
    private readonly Dictionary<string, MemberInfo> info = new(StringComparer.OrdinalIgnoreCase);
    private PartnerIdentity? focus;

    private sealed class MemberInfo
    {
        public bool KnowsGroups;
        public bool Override;
        public bool Solo;
        /// Not near and silent for long, or kept from the last session and not heard from yet: nothing is sent to
        /// them and nothing waits for them until they are heard from again.
        public bool Away;
        public long Heard = Environment.TickCount64;
    }

    /// The other members, sorted as the roster is (<see cref="GroupRoster.Compare"/>). Replaced whole, never changed.
    public IReadOnlyList<PartnerIdentity> Members { get; private set; } = [];

    /// The members who aren't away: who lines go to and who a play waits for.
    public IReadOnlyList<PartnerIdentity> Here { get; private set; } = [];

    public bool IsAway(PartnerIdentity member) => info.TryGetValue(member.TellAddress, out var known) && known.Away;

    /// A member who was away was heard from again: what a joiner is told goes to them once more.
    public event Action<PartnerIdentity>? MemberBack;

    public void SetAway(PartnerIdentity member, bool away)
    {
        if (!info.TryGetValue(member.TellAddress, out var known) || known.Away == away) return;
        known.Away = away;
        Publish();
        if (!away && Find(member) is { } back) MemberBack?.Invoke(back);
        Changed?.Invoke();
    }

    /// A member is standing near: not silent, whatever they last said.
    public void SeenNear(PartnerIdentity member)
    {
        if (info.TryGetValue(member.TellAddress, out var known)) known.Heard = Environment.TickCount64;
    }

    /// The group's id (8 hex digits), made when a third is invited. Null in a pairing of two.
    public string? GroupId { get; private set; }

    /// The member in focus. Null when not paired.
    public PartnerIdentity? Peer => focus;

    public bool Active => members.Count > 0;

    /// Two or more others: lines go to everyone and name who they are between.
    public bool IsGroup => members.Count > 1;

    public bool IsMember(PartnerIdentity who) => Find(who) != null;

    /// The member as this side knows them (the spelling the game gave), or null.
    public PartnerIdentity? Find(PartnerIdentity who)
    {
        foreach (var member in members)
            if (member.Matches(who.Name, who.World)) return member;
        return null;
    }

    private long lastActivityTicks;

    public long TicksSinceActivity => Environment.TickCount64 - lastActivityTicks;

    /// Call on every pairing message sent or received, never on purely local actions.
    public void Touch() => lastActivityTicks = Environment.TickCount64;

    /// A line came from this member.
    public void Heard(PartnerIdentity member)
    {
        Touch();
        if (!info.TryGetValue(member.TellAddress, out var known)) return;
        known.Heard = Environment.TickCount64;
        if (known.Away) SetAway(member, false);
    }

    /// How long since anything came from this member (0 for someone who isn't one).
    public long TicksSinceHeard(PartnerIdentity member) =>
        info.TryGetValue(member.TellAddress, out var known) ? Environment.TickCount64 - known.Heard : 0;

    public bool LocalOverrideEnabled { get; private set; }

    /// Plays this side's clicks as if unpaired. Never announced in a pairing of two; a group is told, so it isn't waited for.
    public bool SoloPlayEnabled { get; private set; }

    /// Whether any member has override on. Only set from their own toggle line; reset when they join.
    public bool PartnerOverrideEnabled => members.Any(member => info[member.TellAddress].Override);

    public bool MutualOverrideActive => Active && LocalOverrideEnabled && PartnerOverrideEnabled;

    /// Whether a pick a member forces is played here: always between two (the sender only forces under mutual override,
    /// which this side mirrors), in a group only with this side's override on.
    public bool TakesForcedPick => !IsGroup || LocalOverrideEnabled;

    public bool OverrideOf(PartnerIdentity member) => info.TryGetValue(member.TellAddress, out var known) && known.Override;

    /// A member said they play solo: the queue doesn't wait for them.
    public bool SoloOf(PartnerIdentity member) => info.TryGetValue(member.TellAddress, out var known) && known.Solo;

    /// A member's PoseKit said it knows groups.
    public bool KnowsGroups(PartnerIdentity member) => info.TryGetValue(member.TellAddress, out var known) && known.KnowsGroups;

    /// Kept so an accept is only honored for an invite this side actually sent.
    public (PartnerIdentity Target, string InviteId)? OutgoingInvite { get; private set; }

    /// Never auto-accepted.
    public (PartnerIdentity Sender, string InviteId)? PendingInvite { get; private set; }

    /// The group the pending invite is into (its id and current members, the inviter among them); null for a pairing of two.
    public (string Id, IReadOnlyList<PartnerIdentity> Members)? PendingGroup { get; private set; }

    public event Action? Changed;

    /// A member joined (also the first, as a pairing starts). Raised before <see cref="Changed"/>.
    public event Action<PartnerIdentity>? MemberJoined;

    /// A member left, was dropped, or the pairing ended with them in it. Raised before <see cref="Changed"/>.
    public event Action<PartnerIdentity>? MemberLeft;

    public void SetOutgoingInvite(PartnerIdentity target, string inviteId)
    {
        OutgoingInvite = (target, inviteId);
        Changed?.Invoke();
    }

    public void SetPendingInvite(PartnerIdentity sender, string inviteId, (string Id, IReadOnlyList<PartnerIdentity> Members)? group = null)
    {
        PendingInvite = (sender, inviteId);
        PendingGroup = group;
        Changed?.Invoke();
    }

    public void DismissPendingInvite()
    {
        PendingInvite = null;
        PendingGroup = null;
        Changed?.Invoke();
    }

    /// Local only; a late accept is then ignored as unsolicited.
    public void CancelOutgoingInvite()
    {
        OutgoingInvite = null;
        Changed?.Invoke();
    }

    /// Starts a pairing of two with <paramref name="peer"/>, replacing whatever there was.
    public void Activate(PartnerIdentity peer) => ActivateGroup(null, [peer]);

    /// Starts a pairing with these members (a group invite accepted), replacing whatever there was.
    /// With <paramref name="away"/> (a pairing kept from the last session) every member starts away.
    public void ActivateGroup(string? groupId, IReadOnlyList<PartnerIdentity> others, bool away = false)
    {
        var left = members.ToList();
        members.Clear();
        info.Clear();
        focus = null;
        foreach (var other in others.Take(MostOthers))
        {
            if (Find(other) != null) continue;
            members.Add(other);
            // Whoever is in a group already knows groups.
            info[other.TellAddress] = new MemberInfo { KnowsGroups = groupId != null, Away = away };
        }
        GroupId = members.Count > 0 ? groupId : null;
        Publish();
        focus = members.Count > 0 ? members[0] : null;
        OutgoingInvite = null;
        PendingInvite = null;
        PendingGroup = null;
        Touch();
        foreach (var gone in left.Where(gone => Find(gone) == null)) MemberLeft?.Invoke(gone);
        foreach (var member in Members.Where(member => !left.Any(was => was.Matches(member.Name, member.World)))) MemberJoined?.Invoke(member);
        Changed?.Invoke();
    }

    /// Adds a member to the pairing. False when they are one already or the group is full.
    public bool AddMember(PartnerIdentity member, bool knowsGroups = true)
    {
        if (Find(member) != null || members.Count >= MostOthers) return false;
        members.Add(member);
        info[member.TellAddress] = new MemberInfo { KnowsGroups = knowsGroups };
        Publish();
        focus ??= member;
        if (OutgoingInvite is { } outgoing && outgoing.Target.Matches(member.Name, member.World)) OutgoingInvite = null;
        Touch();
        MemberJoined?.Invoke(member);
        Changed?.Invoke();
        return true;
    }

    /// Takes one member out; the rest stay. The pairing ends with the last one.
    public bool RemoveMember(PartnerIdentity member)
    {
        if (Find(member) is not { } known) return false;
        members.Remove(known);
        info.Remove(known.TellAddress);
        if (members.Count == 0)
        {
            GroupId = null;
            OutgoingInvite = null;
        }
        Publish();
        if (focus is { } picked && picked.Equals(known))
        {
            // What was held with them is let go of as for a change of pick, with nobody picked meanwhile: they have
            // left and mustn't be told.
            focus = null;
            FocusChanging?.Invoke();
            focus = members.Count > 0 ? members[0] : null;
        }
        MemberLeft?.Invoke(known);
        Changed?.Invoke();
        return true;
    }

    /// Makes a member the one in focus. False for someone who isn't a member.
    /// The player is about to pick another member: raised while <see cref="Peer"/> is still the old one.
    public event Action? FocusChanging;

    public bool Focus(PartnerIdentity member)
    {
        if (Find(member) is not { } known) return false;
        if (focus is { } current && current.Equals(known)) return true;
        // While the old one is still picked: what runs with them is let go of, and told to them.
        if (focus != null) FocusChanging?.Invoke();
        focus = known;
        Changed?.Invoke();
        return true;
    }

    public void SetGroupId(string? id)
    {
        if (GroupId == id) return;
        GroupId = id;
        Changed?.Invoke();
    }

    public void NoteKnowsGroups(PartnerIdentity member)
    {
        if (info.TryGetValue(member.TellAddress, out var known)) known.KnowsGroups = true;
    }

    public void Clear()
    {
        var left = members.ToList();
        members.Clear();
        info.Clear();
        focus = null;
        GroupId = null;
        Publish();
        OutgoingInvite = null;
        PendingInvite = null;
        PendingGroup = null;
        foreach (var gone in left) MemberLeft?.Invoke(gone);
        Changed?.Invoke();
    }

    private void Publish()
    {
        members.Sort(GroupRoster.Compare);
        Members = members.ToArray();
        Here = members.Where(member => !IsAway(member)).ToArray();
    }

    public void SetLocalOverrideEnabled(bool enabled)
    {
        LocalOverrideEnabled = enabled;
        Changed?.Invoke();
    }

    public void SetSoloPlayEnabled(bool enabled)
    {
        if (SoloPlayEnabled == enabled) return;
        SoloPlayEnabled = enabled;
        SoloPlayChanged?.Invoke();
        Changed?.Invoke();
    }

    /// This side's solo switch moved (a group is told).
    public event Action? SoloPlayChanged;

    public void SetOverrideOf(PartnerIdentity member, bool enabled)
    {
        if (!info.TryGetValue(member.TellAddress, out var known) || known.Override == enabled) return;
        known.Override = enabled;
        Changed?.Invoke();
    }

    public void SetSoloOf(PartnerIdentity member, bool solo)
    {
        if (!info.TryGetValue(member.TellAddress, out var known) || known.Solo == solo) return;
        known.Solo = solo;
        Changed?.Invoke();
    }
}
