namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Linq;
using PoseKit.Sync;

/// <summary>
/// The only way pairing lines leave this client: to one character (<see cref="Send"/>) or to every member of the
/// pairing (<see cref="SendGroup"/>). Through the sync outbox when the target is loaded and synced (no chat at all),
/// otherwise as a hidden <c>/tell</c>. PoseKit has no server.
///
/// Tells are queued and sent at least <see cref="Spacing"/> apart: the game drops a tell that follows another too
/// quickly ("not heard"), and some actions send two at once (an accept and its override state). Nothing is retried or
/// acknowledged on either path.
/// </summary>
public static class PairingTransport
{
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(1.1);

    // More than this waiting means something is looping; the extras are dropped rather than spammed. A group line is
    // up to three tells, so twice what a pairing of two needed.
    private const int MaxQueued = 16;

    private sealed record Tell(string Address, string Line, string? RepeatKey);

    private static readonly List<Tell> Queue = [];
    private static DateTime nextSendAt = DateTime.MinValue;
    private static SyncOutbox? outbox;
    private static PairingState? state;

    public static void Configure(SyncOutbox syncOutbox, PairingState pairingState)
    {
        outbox = syncOutbox;
        state = pairingState;
    }

    /// Tells still waiting to go out: a group line over tells takes a few seconds to reach everyone.
    public static int Waiting => Queue.Count;

    /// Whether a line to this member goes through the sync outbox now (else by tell).
    public static bool ReachedBySync(PartnerIdentity member) => outbox?.CanReach(member) == true;

    /// Sends a <c>posekit…</c> protocol line to <paramref name="target"/>. False when it was dropped.
    /// <paramref name="repeatKey"/> names what the line is the latest state of (a toy, a grab): one still waiting in
    /// the tell queue for the same character and key is replaced, not sent after.
    public static bool Send(PartnerIdentity target, string line, string? repeatKey = null)
    {
        // Someone away may be offline, or no longer have PoseKit: they'd see the line as a tell.
        if (state?.IsAway(target) == true) return false;
        if (outbox?.TrySend(target, line) == true) return true;
        return SendTell(target, line, repeatKey);
    }

    /// Sends a line to every member of the pairing: one outbox event addressed to the group for the members it reaches,
    /// one tell to each of the rest. Between two it is <see cref="Send"/> to the partner, as before groups.
    public static void SendGroup(string line, string? repeatKey = null)
    {
        if (state is not { Active: true } pairing) return;
        var members = pairing.Here;
        if (members.Count == 0) return;
        if (pairing.Members.Count == 1 || pairing.GroupId is not { } groupId || outbox is not { } box)
        {
            foreach (var member in members) Send(member, line, repeatKey);
            return;
        }

        var synced = members.Where(box.CanReach).ToList();
        if (synced.Count == 0 || !box.TrySendGroup(groupId, line)) synced.Clear();
        foreach (var member in members)
            if (!synced.Contains(member)) SendTell(member, line, repeatKey);
    }

    /// Sends a line only as a hidden tell, which reaches <paramref name="target"/> alone. For lines that must not be
    /// read by anyone else: the sync outbox is a tag on the character that everyone synced with this player can read.
    public static bool SendPrivately(PartnerIdentity target, string line) => state?.IsAway(target) != true && SendTell(target, line, null);

    /// The one line that goes to a member who is away: the hello that asks whether they are still there.
    public static bool SendHello(PartnerIdentity target, string line) =>
        outbox?.TrySend(target, line) == true || SendTell(target, line, "hello");

    private static bool SendTell(PartnerIdentity target, string line, string? repeatKey)
    {
        var tell = new Tell(target.TellAddress, line, repeatKey);
        if (repeatKey != null)
        {
            var waiting = Queue.FindIndex(queued => queued.RepeatKey == repeatKey &&
                                                    string.Equals(queued.Address, tell.Address, StringComparison.OrdinalIgnoreCase));
            if (waiting >= 0)
            {
                Queue[waiting] = tell;
                return true;
            }
        }

        if (Queue.Count >= MaxQueued)
        {
            Plugin.Log.Warning("[PoseKit] Dropped a pairing tell: too many already waiting.");
            return false;
        }

        Queue.Add(tell);
        Tick();
        return true;
    }

    /// Sends the next queued tell once the spacing has passed. Called every framework update.
    public static void Tick()
    {
        if (Queue.Count == 0 || DateTime.UtcNow < nextSendAt) return;
        if (!Plugin.ClientState.IsLoggedIn)
        {
            Queue.Clear();
            return;
        }

        nextSendAt = DateTime.UtcNow + Spacing;
        var next = Queue[0];
        Queue.RemoveAt(0);
        ChatCommand.Execute($"/tell {next.Address} {next.Line}");
    }
}
