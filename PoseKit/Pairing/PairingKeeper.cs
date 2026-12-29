namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Linq;

/// One character's pairing as it is kept between sessions.
public sealed class SavedPairing
{
    public string? GroupId { get; set; }
    public List<SavedMember> Members { get; set; } = [];
}

public sealed class SavedMember
{
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
    /// When this member was last heard from: one silent for <see cref="PairingKeeper.ForgetAfterDays"/> is let go.
    public DateTime HeardUtc { get; set; }
}

/// <summary>
/// Keeps a pairing until someone unpairs ("Stay paired"), per character, and holds the block list.
///
/// A kept pairing comes back with every member away: nothing is sent to them, since they may have unpaired, be
/// offline or no longer have PoseKit. <see cref="PairingListener"/> says hello when one comes near, and their answer
/// brings them back. Nothing here sends anything.
/// </summary>
public sealed class PairingKeeper : IDisposable
{
    public const int ForgetAfterDays = 30;

    private readonly Configuration config;
    private readonly PairingState state;
    private readonly PairingListener listener;
    private string? owner;
    private bool restoring;

    public PairingKeeper(Configuration config, PairingState state, PairingListener listener)
    {
        this.config = config;
        this.state = state;
        this.listener = listener;
        listener.Keep = () => config.KeepPairings;
        listener.Blocked = IsBlocked;
        state.Changed += Save;
    }

    public void Dispose() => state.Changed -= Save;

    /// Every framework tick: the character logged in gets its pairing back, and a logout takes it off the screen
    /// without forgetting it.
    public void Tick()
    {
        if (!Plugin.ClientState.IsLoggedIn)
        {
            if (owner == null) return;
            owner = null;
            state.Clear();
            return;
        }
        // Between zones there is no character for a moment: that isn't a logout.
        if (owner != null || Plugin.ObjectTable.LocalPlayer is not { } me) return;
        owner = PartnerIdentity.FromCharacter(me).TellAddress;
        Restore();
    }

    private void Restore()
    {
        if (!config.KeepPairings || state.Active || owner == null || !config.SavedPairings.TryGetValue(owner, out var saved)) return;
        var since = DateTime.UtcNow.AddDays(-ForgetAfterDays);
        var members = saved.Members
            .Where(member => member.Name.Length > 0 && member.World.Length > 0 && member.HeardUtc > since)
            .Select(member => new PartnerIdentity(member.Name, member.World))
            .Where(member => !IsBlocked(member))
            .ToList();
        if (members.Count == 0)
        {
            config.SavedPairings.Remove(owner);
            config.Save();
            return;
        }
        restoring = true;
        try { state.ActivateGroup(members.Count > 1 ? saved.GroupId : null, members, away: true); }
        finally { restoring = false; }
        Plugin.ChatGui.Print($"[PoseKit] Still paired with {PairingListener.Names(state.Members)}. It picks up again when you're near each other.");
    }

    private void Save()
    {
        if (owner == null || restoring) return;
        config.SavedPairings.TryGetValue(owner, out var before);
        if (!config.KeepPairings || !state.Active)
        {
            if (before == null) return;
            config.SavedPairings.Remove(owner);
            config.Save();
            return;
        }
        var now = DateTime.UtcNow;
        var next = new SavedPairing { GroupId = state.GroupId };
        var changed = before == null || before.GroupId != next.GroupId || before.Members.Count != state.Members.Count;
        foreach (var member in state.Members)
        {
            var was = before?.Members.FirstOrDefault(m => member.Matches(m.Name, m.World));
            // Someone here now was heard from; the date only moves a day at a time, so this rarely writes the file.
            var heard = was == null ? now : !state.IsAway(member) && now - was.HeardUtc > TimeSpan.FromDays(1) ? now : was.HeardUtc;
            changed |= was == null || heard != was.HeardUtc;
            next.Members.Add(new SavedMember { Name = member.Name, World = member.World, HeardUtc = heard });
        }
        if (!changed) return;
        config.SavedPairings[owner] = next;
        config.Save();
    }

    /// "Stay paired" was switched: off forgets what was kept, on keeps what there is now.
    public void SettingChanged() => Save();

    public bool IsBlocked(PartnerIdentity who) =>
        config.BlockedPlayers.Any(blocked => string.Equals(blocked, who.TellAddress, StringComparison.OrdinalIgnoreCase));

    /// Blocks a player: nothing of theirs is taken from now on, an invite included. Being paired with them ends first
    /// (in a group that means leaving it: the others are still paired with them).
    public void Block(PartnerIdentity who)
    {
        if (IsBlocked(who)) return;
        if (state.PendingInvite is { } pending && pending.Sender.Matches(who.Name, who.World)) state.DismissPendingInvite();
        if (state.IsMember(who)) listener.Unpair();
        config.BlockedPlayers.Add(who.TellAddress);
        config.Save();
        Plugin.ChatGui.Print($"[PoseKit] Blocked {who}. They can't pair with you or send you anything through PoseKit. Settings > Pairing lists who you blocked.");
    }

    public void Unblock(string tellAddress)
    {
        if (config.BlockedPlayers.RemoveAll(blocked => string.Equals(blocked, tellAddress, StringComparison.OrdinalIgnoreCase)) == 0) return;
        config.Save();
        Plugin.ChatGui.Print($"[PoseKit] Unblocked {tellAddress}.");
    }
}
