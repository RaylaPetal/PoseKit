namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>What a received roster does to the one this side holds.</summary>
/// <param name="Accepted">False: ignored, nothing changes.</param>
/// <param name="Added">The members it brings that this side didn't know: the one the sender invited, and anyone whose
/// own roster line was lost on the way here.</param>
/// <param name="GroupId">The group's id from now on.</param>
/// <param name="Resend">This side knows more than the sender (another member, or the id both must settle on), so its
/// own roster goes back to the group.</param>
public readonly record struct RosterVerdict(bool Accepted, IReadOnlyList<PartnerIdentity> Added, string? GroupId, bool Resend)
{
    public static readonly RosterVerdict Ignored = new(false, [], null, false);
}

/// <summary>
/// The rules for a group's roster, pure so they can be checked without the game. A roster is every member's
/// <c>Name@World</c>, sorted, the sender and the receiver among them. Nobody is ever taken out by a roster: a member
/// leaves by their own unpair, or by being gone too long.
/// </summary>
public static class GroupRoster
{
    /// The player and three others.
    public const int MostMembers = 4;

    /// The order every member lists the group in. Ordinal on the tell address, as the two-player "who moves" rule is.
    public static int Compare(PartnerIdentity a, PartnerIdentity b) => string.CompareOrdinal(a.TellAddress, b.TellAddress);

    public static bool IsId(string text) => text.Length == 8 && text.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    /// Everyone in the group, this player included, in roster order.
    public static List<PartnerIdentity> Whole(PartnerIdentity me, IEnumerable<PartnerIdentity> others)
    {
        var all = others.Append(me).ToList();
        all.Sort(Compare);
        return all;
    }

    public static string Format(IEnumerable<PartnerIdentity> roster) => string.Join('|', roster.Select(member => member.TellAddress));

    /// Null for anything that isn't two to four different, well-formed names.
    public static List<PartnerIdentity>? Parse(string text)
    {
        var list = new List<PartnerIdentity>();
        foreach (var part in text.Split('|'))
        {
            if (!PartnerIdentity.TryParse(part, out var member, out _)) return null;
            if (list.Any(known => known.Matches(member.Name, member.World))) return null;
            list.Add(member);
        }
        return list.Count is >= 2 and <= MostMembers ? list : null;
    }

    /// Whether another player may be invited: null, or why not (a chat line).
    public static string? WhyNotInvite(IReadOnlyList<PartnerIdentity> others, Func<PartnerIdentity, bool> knowsGroups, PartnerIdentity target)
    {
        if (others.Any(member => member.Matches(target.Name, target.World))) return $"{target.Name} is already in your group.";
        if (others.Count >= MostMembers - 1) return "Your group is full: four is the most.";
        foreach (var member in others)
            if (!knowsGroups(member)) return $"{member.Name}'s PoseKit is too old for a group. They need to update before a third can join.";
        return null;
    }

    /// A roster arrived from <paramref name="sender"/> (the game's sender, never a name in the text).
    /// <paramref name="others"/> and <paramref name="groupId"/> are what this side holds. It is taken only from a
    /// current member, and only adds: normally the one player that member invited, more when an earlier roster never
    /// arrived (nothing is acknowledged, so the next one has to be able to catch this side up). It never makes more
    /// than four. A roster that leaves out someone this side knows takes nobody out; this side answers with its own.
    public static RosterVerdict Judge(PartnerIdentity me, IReadOnlyList<PartnerIdentity> others, string? groupId,
        PartnerIdentity sender, string rosterId, IReadOnlyList<PartnerIdentity> roster)
    {
        if (!IsId(rosterId)) return RosterVerdict.Ignored;
        if (!others.Any(member => member.Matches(sender.Name, sender.World))) return RosterVerdict.Ignored;
        if (!roster.Any(member => member.Matches(me.Name, me.World))) return RosterVerdict.Ignored;
        if (!roster.Any(member => member.Matches(sender.Name, sender.World))) return RosterVerdict.Ignored;

        var added = roster.Where(member => !member.Matches(me.Name, me.World) &&
                                           !others.Any(known => known.Matches(member.Name, member.World))).ToList();
        if (others.Count + added.Count > MostMembers - 1) return RosterVerdict.Ignored;

        // Two members who each invited someone at the same moment made two ids: everyone settles on the smaller.
        var id = groupId == null || string.CompareOrdinal(rosterId, groupId) < 0 ? rosterId : groupId;
        var knowsMore = others.Any(known => !roster.Any(member => member.Matches(known.Name, known.World)));
        return new RosterVerdict(true, added, id, knowsMore || id != rosterId);
    }

    /// The member everyone stands on in a joint play: the first of the whole group.
    public static PartnerIdentity Anchor(PartnerIdentity me, IEnumerable<PartnerIdentity> others) => Whole(me, others)[0];
}
