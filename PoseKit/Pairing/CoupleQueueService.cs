namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Linq;
using PoseKit;
using PoseKit.Presets;

/// <summary>
/// Queues a selection while paired and plays it once every other member has queued something too (a member playing
/// solo isn't waited for). Each side plays what it queued.
/// </summary>
public sealed class CoupleQueueService : IDisposable
{
    // Long enough for people clicking a few seconds apart, short enough that an old click can't
    // fire unexpectedly.
    private const long QueueTimeoutMs = 60_000;

    private readonly PairingState pairingState;
    private readonly PairingListener pairingListener;

    private Action? queuedPlay;
    private long queuedAt;

    /// Each member's pick and when it came.
    private readonly Dictionary<PartnerIdentity, (string Name, long At)> picks = [];

    public string? QueuedSelectionName { get; private set; }

    /// The pick of the member in focus, else of whoever picked: what a pairing of two calls the partner's.
    public string? PartnerSelectionName =>
        pairingState.Peer is { } peer && picks.TryGetValue(peer, out var theirs) ? theirs.Name
        : picks.Count > 0 ? picks.Values.First().Name : null;

    /// Every member's pick, in roster order.
    public IEnumerable<(PartnerIdentity Member, string Name)> Picks =>
        pairingState.Members.Where(picks.ContainsKey).Select(member => (member, picks[member].Name));

    public string? PickOf(PartnerIdentity member) => picks.TryGetValue(member, out var pick) ? pick.Name : null;

    /// Whether any member picked this.
    public bool PickedByMember(string name) => picks.Values.Any(pick => pick.Name == name);

    /// The members a play still waits for: everyone here who hasn't picked and isn't playing solo.
    public IReadOnlyList<PartnerIdentity> WaitingFor =>
        pairingState.Here.Where(member => !pairingState.SoloOf(member) && !picks.ContainsKey(member)).ToList();

    public event Action? Changed;

    public CoupleQueueService(PairingState pairingState, PairingListener pairingListener)
    {
        this.pairingState = pairingState;
        this.pairingListener = pairingListener;

        pairingState.Changed += OnPairingStateChanged;
        pairingState.MemberLeft += OnMemberLeft;
        pairingListener.QueueSignalReceived += OnQueueSignalReceived;
        pairingListener.ForceSelectionReceived += OnForceSelectionReceived;
    }

    public void Dispose()
    {
        pairingState.Changed -= OnPairingStateChanged;
        pairingState.MemberLeft -= OnMemberLeft;
        pairingListener.QueueSignalReceived -= OnQueueSignalReceived;
        pairingListener.ForceSelectionReceived -= OnForceSelectionReceived;
    }

    /// Defers <paramref name="play"/> until everyone has queued. A new click replaces the old one.
    public void QueueSelection(string displayName, Action play)
    {
        if (!pairingState.Active) return;

        QueuedSelectionName = displayName;
        queuedPlay = play;
        queuedAt = Environment.TickCount64;
        PairingTransport.SendGroup(PairingComposer.ComposeQueueSignal(displayName));
        pairingState.Touch();

        var waiting = WaitingFor;
        Echo(waiting.Count > 0
            ? $"Queued {displayName}. It plays once {PairingListener.Names(waiting)} {(waiting.Count == 1 ? "picks theirs" : "pick theirs")}."
            : pairingState.IsGroup
                ? $"Playing {displayName} together with {PairingListener.Names(pairingState.Members)}."
                : $"Playing {displayName} together with {pairingState.Members[0].Name}'s {PartnerSelectionName}.");
        Changed?.Invoke();
        TryPlayIfAllReady();
    }

    /// Under mutual override with a pick already queued: forces this selection on the members who have override on
    /// and plays this side's queued pick now. Otherwise queues normally.
    public void TryForceSelect(string forcedDisplayName, Action fallbackPlay, PenumbraLink? penumbra = null, string? triggerText = null)
    {
        if (queuedPlay is not { } ownPlay || !pairingState.Active)
        {
            QueueSelection(forcedDisplayName, fallbackPlay);
            return;
        }

        PairingTransport.SendGroup(PairingComposer.ComposeForceSelection(forcedDisplayName, penumbra, triggerText));
        pairingState.Touch();
        ClearQueue();
        ownPlay();
    }

    private void OnQueueSignalReceived(PartnerIdentity sender, string name)
    {
        picks[sender] = (name, Environment.TickCount64);
        var waiting = WaitingFor;
        Echo(QueuedSelectionName is { } mine
            ? waiting.Count == 0
                ? $"{sender.Name} picked {name}. Playing {mine} together."
                : $"{sender.Name} picked {name}. Still waiting for {PairingListener.Names(waiting)}."
            : $"{sender.Name} picked {name}. Pick yours to play together.");
        Changed?.Invoke();
        TryPlayIfAllReady();
    }

    /// A forced selection ends the round for whoever takes it. A member of a group without override on keeps their own
    /// pick, and the forced one counts as its sender's.
    private void OnForceSelectionReceived(PartnerIdentity sender, string name, ForceSelectionHashes hashes)
    {
        if (pairingState.TakesForcedPick)
        {
            ClearQueue();
            return;
        }
        picks[sender] = (name, Environment.TickCount64);
        Changed?.Invoke();
        TryPlayIfAllReady();
    }

    private void OnPairingStateChanged()
    {
        if (!pairingState.Active)
            ClearQueue();
        else
            // A member turned solo on, or left: whoever was waited for may no longer be.
            TryPlayIfAllReady();
    }

    private void OnMemberLeft(PartnerIdentity member)
    {
        if (picks.Remove(member)) Changed?.Invoke();
    }

    private void TryPlayIfAllReady()
    {
        if (queuedPlay is not { } play || !pairingState.Active) return;
        if (WaitingFor.Count > 0) return;
        // Everyone solo but this side: nobody to play with, so it waits as a pick between two does. With everyone
        // away there is nobody to wait for: it plays.
        if (picks.Count == 0 && pairingState.Here.Count > 0) return;

        ClearQueue();
        play();
    }

    private void ClearQueue()
    {
        QueuedSelectionName = null;
        queuedPlay = null;
        picks.Clear();
        Changed?.Invoke();
    }

    /// Picks are the main thing pairing does, so each step says so in chat (local only, never sent).
    private static void Echo(string text) => Plugin.ChatGui.Print($"[PoseKit] {text}");

    public void Tick()
    {
        var now = Environment.TickCount64;
        // In a group a member's pick goes stale as this side's does: their own client has dropped it by then.
        if (pairingState.IsGroup)
        {
            var stale = picks.Where(pick => now - pick.Value.At > QueueTimeoutMs).Select(pick => pick.Key).ToList();
            foreach (var member in stale) picks.Remove(member);
            if (stale.Count > 0) Changed?.Invoke();
        }

        if (queuedPlay == null) return;
        if (now - queuedAt > QueueTimeoutMs)
        {
            var waiting = WaitingFor;
            var who = waiting.Count > 0 ? PairingListener.Names(waiting) : pairingState.Peer?.Name ?? "Your partner";
            if (QueuedSelectionName is { } mine) Echo($"Your pick {mine} expired: {who} didn't pick within a minute.");
            ClearQueue();
        }
    }
}
