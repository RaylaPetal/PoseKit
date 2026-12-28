namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Linq;
using PoseKit.Presets;

/// <summary>
/// Sending side of a couple play: relays a member's half (a couple preset's captured half, or one
/// role of a library scene) and plays this side's half only once they accept, so both start together. A scene for
/// three or four asks one member per role and plays once all of them accepted; one decline calls it off for all.
/// See CoupleRelayInbox.
/// </summary>
public sealed class CoupleRelayOutbox : IDisposable
{
    // Longer than the partner's prompt timeout, so their decline normally arrives first.
    private const long AnswerTimeoutMs = 65_000;

    private readonly PairingState pairingState;
    private readonly PairingListener pairingListener;
    private readonly Action<NamedPose> playOwnHalf;

    /// What this side waits on: who was asked (each by the name their offer carries), who accepted, and for a scene
    /// for three or four its id.
    private sealed record Waiting(string Name, Action PlayOwn, Dictionary<PartnerIdentity, string> Asked, HashSet<PartnerIdentity> Accepted,
        string? SceneId);

    private Waiting? pending;
    private long relaySentAt;

    public string? PendingPresetName => pending?.Name;

    /// Who hasn't answered yet, for "Waiting for …".
    public string PendingWith => pending is { } waiting
        ? PairingListener.Names(waiting.Asked.Keys.Where(member => !waiting.Accepted.Contains(member)).ToList())
        : "";

    public event Action? Changed;

    public CoupleRelayOutbox(PairingState pairingState, PairingListener pairingListener, Action<NamedPose> playOwnHalf)
    {
        this.pairingState = pairingState;
        this.pairingListener = pairingListener;
        this.playOwnHalf = playOwnHalf;
        pairingListener.CoupleAnswerReceived += OnAnswerReceived;
        pairingState.Changed += OnPairingStateChanged;
        pairingState.MemberLeft += OnMemberLeft;
    }

    public void Dispose()
    {
        pairingListener.CoupleAnswerReceived -= OnAnswerReceived;
        pairingState.Changed -= OnPairingStateChanged;
        pairingState.MemberLeft -= OnMemberLeft;
    }

    private void Begin(Waiting waiting)
    {
        // One wait at a time. A relay to one member is simply replaced, as ever (their side declines the old one when
        // the new arrives); a scene for several is called off for all of them.
        if (pending?.SceneId is { } replaced) pairingListener.CancelGroupScene(replaced);
        pending = waiting;
        relaySentAt = Environment.TickCount64;
        Changed?.Invoke();
    }

    /// The preset's other half goes to the member it was captured from.
    public void Start(NamedPose preset)
    {
        if (preset.PartnerHalf is not { } half || pairingState.Find(half.Partner) is not { } partner) return;

        Begin(new Waiting(preset.Name, () => playOwnHalf(preset), new() { [partner] = preset.Name }, [], null));
        pairingListener.RelayCouplePreset(partner, preset.Name, new CapturedPoseState(half.Pose, half.Offset, half.Anchor, half.Penumbra));
        Plugin.ChatGui.Print($"[PoseKit] Asked {partner.Name} to play \"{preset.Name}\" with you.");
    }

    /// Offers the member in focus one role of a two-role library scene; <paramref name="playOwn"/> runs once they accept.
    public void StartRole(string name, RoleHashes role, Action playOwn)
    {
        if (pairingState.Peer is not { } partner) return;
        Begin(new Waiting(name, playOwn, new() { [partner] = name }, [], null));
        pairingListener.RelayRole(partner, name, role);
        Plugin.ChatGui.Print($"[PoseKit] Asked {partner.Name} to play \"{name}\" with you.");
    }

    /// Offers a scene for three or four: each member in <paramref name="offers"/> gets their role;
    /// <paramref name="playOwn"/> runs once all accepted. <paramref name="title"/> is the scene without anyone's role.
    public void StartScene(string title, string map, IReadOnlyList<(PartnerIdentity Member, int RoleIndex, string Name, RoleHashes Role)> offers, Action playOwn)
    {
        if (offers.Count == 0) return;
        var sceneId = GroupRoster.NewId();
        Begin(new Waiting(title, playOwn, offers.ToDictionary(offer => offer.Member, offer => offer.Name), [], sceneId));
        foreach (var offer in offers)
            pairingListener.RelayGroupRole(offer.Member, sceneId, offer.RoleIndex, map, offer.Name, offer.Role);
        Plugin.ChatGui.Print($"[PoseKit] Asked {PairingListener.Names(offers.Select(offer => offer.Member).ToList())} to play \"{title}\" with you.");
    }

    /// Withdraws the relay everywhere.
    public void Cancel()
    {
        if (pending is { } waiting)
        {
            if (waiting.SceneId is { } sceneId) pairingListener.CancelGroupScene(sceneId);
            else
                foreach (var (member, name) in waiting.Asked) pairingListener.CancelRelay(member, name);
        }
        Clear();
    }

    private void OnAnswerReceived(PartnerIdentity sender, string name, CoupleAnswer answer)
    {
        if (pending is not { } waiting) return;
        if (!waiting.Asked.TryGetValue(sender, out var asked)) return;
        if (!string.Equals(asked.Trim(), name.Trim(), StringComparison.Ordinal)) return;
        // A role's receipt only says the prompt is showing; the real answer follows.
        if (answer == CoupleAnswer.Received) return;

        if (answer == CoupleAnswer.Accepted)
        {
            Plugin.ChatGui.Print($"[PoseKit] {sender.Name} accepted \"{waiting.Name}\".");
            waiting.Accepted.Add(sender);
            if (waiting.Accepted.Count < waiting.Asked.Count)
            {
                Changed?.Invoke();
                return;
            }
            Clear();
            if (waiting.SceneId is { } sceneId) pairingListener.StartGroupScene(sceneId);
            waiting.PlayOwn();
            return;
        }

        // One "no" ends it for everyone asked.
        if (waiting.SceneId is { } cancelled) pairingListener.CancelGroupScene(cancelled);
        Clear();
        Plugin.ChatGui.Print(answer == CoupleAnswer.Missing
            ? $"[PoseKit] {sender.Name} doesn't have \"{waiting.Name}\", so nothing played."
            : $"[PoseKit] {sender.Name} declined \"{waiting.Name}\".");
    }

    private void OnPairingStateChanged()
    {
        if (!pairingState.Active) Clear();
    }

    private void OnMemberLeft(PartnerIdentity member)
    {
        if (pending is not { } waiting || !waiting.Asked.ContainsKey(member)) return;
        if (waiting.SceneId is { } sceneId && pairingState.Active) pairingListener.CancelGroupScene(sceneId);
        Clear();
    }

    private void Clear()
    {
        if (pending == null) return;
        pending = null;
        Changed?.Invoke();
    }

    public void Tick()
    {
        if (pending is not { } waiting) return;
        if (Environment.TickCount64 - relaySentAt <= AnswerTimeoutMs) return;
        Plugin.ChatGui.Print($"[PoseKit] No answer from {PendingWith} for \"{waiting.Name}\".");
        if (waiting.SceneId is { } sceneId) pairingListener.CancelGroupScene(sceneId);
        Clear();
    }
}
