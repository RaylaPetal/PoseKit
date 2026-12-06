namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using PoseKit.Sync;

/// <summary>
/// The only way pairing lines leave this client, one at a time to one character: through the sync outbox when the
/// partner is loaded and synced (no chat at all), otherwise as a hidden <c>/tell</c>. PoseKit has no server.
///
/// Tells are queued and sent at least <see cref="Spacing"/> apart: the game drops a tell that follows another too
/// quickly ("not heard"), and some actions send two at once (an accept and its override state). Nothing is retried or
/// acknowledged on either path.
/// </summary>
public static class PairingTransport
{
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(1.1);

    // More than this waiting means something is looping; the extras are dropped rather than spammed.
    private const int MaxQueued = 8;

    private static readonly Queue<string> Queue = new();
    private static DateTime nextSendAt = DateTime.MinValue;
    private static SyncOutbox? outbox;

    public static void Configure(SyncOutbox syncOutbox) => outbox = syncOutbox;

    /// Sends a <c>posekit…</c> protocol line to <paramref name="target"/>. False when it was dropped.
    public static bool Send(PartnerIdentity target, string line)
    {
        if (outbox?.TrySend(target, line) == true) return true;
        return SendTell(target, line);
    }

    /// Sends a line only as a hidden tell, which reaches <paramref name="target"/> alone. For lines that must not be
    /// read by anyone else: the sync outbox is a tag on the character that everyone synced with this player can read.
    public static bool SendPrivately(PartnerIdentity target, string line) => SendTell(target, line);

    private static bool SendTell(PartnerIdentity target, string line)
    {
        if (Queue.Count >= MaxQueued)
        {
            Plugin.Log.Warning("[PoseKit] Dropped a pairing tell: too many already waiting.");
            return false;
        }

        Queue.Enqueue($"/tell {target.TellAddress} {line}");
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
        ChatCommand.Execute(Queue.Dequeue());
    }
}
