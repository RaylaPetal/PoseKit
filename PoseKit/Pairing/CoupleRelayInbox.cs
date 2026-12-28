namespace PoseKit.Pairing;

using System;

/// <summary>This side's place in a scene for three or four: the scene's id, its role, and who has which (one digit per
/// member in roster order, '-' for a member with no role).</summary>
public sealed record GroupSceneOffer(string SceneId, int RoleIndex, string Map);

/// <summary>
/// A relayed play waiting on this side: a couple preset's partner half, or a role of a
/// library animation a member clicked. Exactly one of Captured and Role is set; Scene comes with a role of a scene
/// for three or four.
/// </summary>
public sealed record CoupleRelayRequest(PartnerIdentity Sender, string Name, CapturedPoseState? Captured, RoleHashes? Role,
    GroupSceneOffer? Scene = null);

/// <summary>
/// Holds a relayed couple-preset play or role until this side accepts or denies it. Under mutual
/// override it's applied immediately. A role this side doesn't have is answered as missing without
/// prompting.
///
/// Every relay gets exactly one answer, to whoever sent it, since the sender waits for it before playing its own half.
/// A scene for three or four isn't played on accepting: it waits (<see cref="Armed"/>) for the sender's word that
/// everyone accepted, or that it's off.
/// </summary>
public sealed class CoupleRelayInbox : IDisposable
{
    private const long PromptTimeoutMs = 60_000;

    // Past the sender's own wait for answers, after which it would have called the scene off.
    private const long ArmedTimeoutMs = 75_000;

    private readonly PairingState pairingState;
    private readonly PairingListener pairingListener;
    private readonly Func<RoleHashes, bool> hasRole;

    private long receivedAt;
    private long armedAt;

    public CoupleRelayRequest? Pending { get; private set; }

    /// A scene for three or four this side accepted, waiting for the others.
    public CoupleRelayRequest? Armed { get; private set; }

    public PartnerIdentity? Sender => Pending?.Sender;
    public string? PresetName => Pending?.Name;

    public event Action? Changed;

    /// Raised instead of prompting when mutual override is active, and when a scene for three or four starts.
    public event Action<CoupleRelayRequest>? AutoApply;

    public CoupleRelayInbox(PairingState pairingState, PairingListener pairingListener, Func<RoleHashes, bool> hasRole)
    {
        this.pairingState = pairingState;
        this.pairingListener = pairingListener;
        this.hasRole = hasRole;
        pairingListener.CoupleRelayReceived += OnPresetReceived;
        pairingListener.RoleRelayReceived += OnRoleReceived;
        pairingListener.GroupRoleRelayReceived += OnGroupRoleReceived;
        pairingListener.GroupSceneStarted += OnSceneStarted;
        pairingListener.GroupSceneCancelled += OnSceneCancelled;
        pairingListener.RelayCancelReceived += OnCancelReceived;
        pairingState.Changed += OnPairingStateChanged;
        pairingState.MemberLeft += OnMemberLeft;
    }

    public void Dispose()
    {
        pairingListener.CoupleRelayReceived -= OnPresetReceived;
        pairingListener.RoleRelayReceived -= OnRoleReceived;
        pairingListener.GroupRoleRelayReceived -= OnGroupRoleReceived;
        pairingListener.GroupSceneStarted -= OnSceneStarted;
        pairingListener.GroupSceneCancelled -= OnSceneCancelled;
        pairingListener.RelayCancelReceived -= OnCancelReceived;
        pairingState.Changed -= OnPairingStateChanged;
        pairingState.MemberLeft -= OnMemberLeft;
    }

    private void OnPresetReceived(PartnerIdentity sender, string presetName, CapturedPoseState captured)
    {
        Receive(new CoupleRelayRequest(sender, presetName, captured, null));
        if (Pending == null) return;
        Plugin.ChatGui.Print($"[PoseKit] {sender.Name} wants to play \"{presetName}\" with you. Accept or decline in the library " +
                             "(/posekit lib) or PoseKit's pairing panel.");
    }

    private void OnRoleReceived(PartnerIdentity sender, string name, RoleHashes role)
    {
        if (!hasRole(role))
        {
            pairingListener.AnswerCoupleRelay(sender, name, CoupleAnswer.Missing);
            Plugin.ChatGui.Print($"[PoseKit] {sender.Name} wants to play \"{name}\" with you, but it isn't in your mods.");
            return;
        }
        Receive(new CoupleRelayRequest(sender, name, null, role));
        if (Pending == null) return;

        // 3.0.0.0-3.0.0.4 senders wait for this receipt; current senders ignore it.
        pairingListener.AnswerCoupleRelay(sender, name, CoupleAnswer.Received);
        // Library clicks can arrive while neither PoseKit window is open.
        Plugin.ChatGui.Print($"[PoseKit] {sender.Name} wants to play \"{name}\" with you. Accept or decline in the library " +
                                 "(/posekit lib) or PoseKit's pairing panel.");
    }

    private void OnGroupRoleReceived(PartnerIdentity sender, string sceneId, int roleIndex, string map, string name, RoleHashes role)
    {
        if (!hasRole(role))
        {
            pairingListener.AnswerCoupleRelay(sender, name, CoupleAnswer.Missing);
            Plugin.ChatGui.Print($"[PoseKit] {sender.Name} wants to play \"{name}\" with the group, but it isn't in your mods.");
            return;
        }
        Receive(new CoupleRelayRequest(sender, name, null, role, new GroupSceneOffer(sceneId, roleIndex, map)));
        if (Pending == null) return;
        Plugin.ChatGui.Print($"[PoseKit] {sender.Name} wants to play \"{name}\" with the group. Accept or decline in the library " +
                             "(/posekit lib) or PoseKit's pairing panel.");
    }

    private void Receive(CoupleRelayRequest request)
    {
        // Decline a replaced relay so its sender isn't left waiting. Not one with the same name from the same member:
        // the sender has replaced its own wait with the new relay, and a decline would end that too.
        if (Pending is { } replaced && !(replaced.Sender.Equals(request.Sender) &&
                                         string.Equals(replaced.Name.Trim(), request.Name.Trim(), StringComparison.Ordinal)))
            pairingListener.AnswerCoupleRelay(replaced.Sender, replaced.Name, CoupleAnswer.Declined);

        if (pairingState.MutualOverrideActive)
        {
            Pending = null;
            pairingListener.AnswerCoupleRelay(request.Sender, request.Name, CoupleAnswer.Accepted);
            if (request.Scene != null)
            {
                Arm(request);
                return;
            }
            Changed?.Invoke();
            Plugin.ChatGui.Print($"[PoseKit] Playing \"{request.Name}\" with {request.Sender.Name}.");
            AutoApply?.Invoke(request);
            return;
        }

        Pending = request;
        receivedAt = Environment.TickCount64;
        Changed?.Invoke();
    }

    private void Arm(CoupleRelayRequest request)
    {
        Armed = request;
        armedAt = Environment.TickCount64;
        Changed?.Invoke();
    }

    /// Returns the request to apply now, or null if nothing was pending or it is a scene for three or four, which
    /// plays once everyone accepted.
    public CoupleRelayRequest? Accept()
    {
        var request = Pending;
        if (request != null)
            pairingListener.AnswerCoupleRelay(request.Sender, request.Name, CoupleAnswer.Accepted);
        Pending = null;
        if (request?.Scene != null)
        {
            Arm(request);
            return null;
        }
        Changed?.Invoke();
        return request;
    }

    public void Deny()
    {
        if (Pending is { } pending)
            pairingListener.AnswerCoupleRelay(pending.Sender, pending.Name, CoupleAnswer.Declined);
        Clear();
    }

    /// The sender withdrew it, so it's dropped without an answer.
    private void OnCancelReceived(PartnerIdentity sender, string name)
    {
        if (Pending is not { } pending || !pending.Sender.Equals(sender)) return;
        if (!string.Equals(pending.Name.Trim(), name.Trim(), StringComparison.Ordinal)) return;
        Clear();
        Plugin.ChatGui.Print($"[PoseKit] {sender.Name} cancelled \"{name}\".");
    }

    private void OnSceneStarted(PartnerIdentity sender, string sceneId)
    {
        if (Armed is not { Scene: { } scene } armed || scene.SceneId != sceneId || !armed.Sender.Equals(sender)) return;
        Armed = null;
        Changed?.Invoke();
        Plugin.ChatGui.Print($"[PoseKit] Everyone accepted \"{armed.Name}\". Playing.");
        AutoApply?.Invoke(armed);
    }

    /// Whoever offered it called it off (someone declined, doesn't have it, or left).
    private void OnSceneCancelled(PartnerIdentity sender, string sceneId)
    {
        var name = Pending?.Scene?.SceneId == sceneId ? Pending.Name : Armed?.Scene?.SceneId == sceneId ? Armed.Name : null;
        if (name == null) return;
        if (Pending?.Scene?.SceneId == sceneId) Pending = null;
        if (Armed?.Scene?.SceneId == sceneId) Armed = null;
        Changed?.Invoke();
        Plugin.ChatGui.Print($"[PoseKit] \"{name}\" was called off.");
    }

    private void OnPairingStateChanged()
    {
        if (!pairingState.Active) Clear();
    }

    private void OnMemberLeft(PartnerIdentity member)
    {
        if (Pending?.Sender.Equals(member) != true && Armed?.Sender.Equals(member) != true) return;
        if (Pending?.Sender.Equals(member) == true) Pending = null;
        if (Armed?.Sender.Equals(member) == true) Armed = null;
        Changed?.Invoke();
    }

    private void Clear()
    {
        Pending = null;
        Armed = null;
        Changed?.Invoke();
    }

    /// A timed-out prompt counts as a deny.
    public void Tick()
    {
        var now = Environment.TickCount64;
        if (Armed != null && now - armedAt > ArmedTimeoutMs)
        {
            Armed = null;
            Changed?.Invoke();
        }
        if (Pending == null) return;
        if (now - receivedAt > PromptTimeoutMs) Deny();
    }
}
