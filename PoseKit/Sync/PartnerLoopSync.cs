using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.SubKinds;
using PoseKit.Pairing;

namespace PoseKit.Sync;

/// <summary>
/// Matches each partner's animation loop to the player's own on this screen, and keeps it matched through redraws. Only
/// the other bodies ever move, so the player's animation never jumps. Every member's PoseKit does the same on their
/// screen, which shows the same relation between the loops, so one message without any times is enough. In a group
/// each member's loop is matched by itself: one that can't be matched doesn't hold up the others.
///
/// Unlike Resync (EmoteSyncCommand), nothing restarts and nobody else changes.
/// </summary>
public sealed class PartnerLoopSync : IDisposable
{
    private enum Stage { Waiting, Keeping }

    /// What asked for the sync. Only a press tells the others and prints messages.
    private enum Origin { Press, Partner, Play }

    // Room for an intro, or for mods still loading on either side.
    private const long WaitMs = 30_000;

    // After a play, how long both loops must hold before matching, so a variant still being cycled isn't taken.
    private const long PlaySettleMs = 1000;

    // The longest a loop that may be in its intro holds up saying that the lengths don't match.
    private const long MismatchWaitMs = 15_000;

    /// One other body whose loop follows the player's.
    private sealed class Track
    {
        public readonly LoopKeeper Keeper = new();
        public Stage Stage = Stage.Waiting;
        public Origin Origin;
        public ulong PartnerId;
        public bool Paired;
        public long StartedAt;
        public FirstPass OwnPass;
        public FirstPass TheirPass;
        public (nint Own, nint Theirs) Settling;
        public long SettledSince;
    }

    private readonly Plugin plugin;
    private readonly List<Track> tracks = [];

    public PartnerLoopSync(Plugin plugin)
    {
        this.plugin = plugin;
        plugin.PairingListener.PartnerSyncedLoops += OnPartnerSynced;
        plugin.PoseTrigger.Played += OnPlayed;
    }

    public void Dispose()
    {
        plugin.PairingListener.PartnerSyncedLoops -= OnPartnerSynced;
        plugin.PoseTrigger.Played -= OnPlayed;
    }

    /// True while any loop is being kept in step.
    public bool IsKeeping => tracks.Any(track => track.Stage == Stage.Keeping);

    /// True while a sync waits for a loop to start.
    public bool IsWaiting => tracks.Any(track => track.Stage == Stage.Waiting);

    public const string LalafellMessage = "Sync with partner isn't available for Lalafells.";

    /// The button and "/posekit sync partner": every member of the pairing, or unpaired the targeted player.
    public void Press()
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return;
        var partners = Partners(localPlayer, out var failure);
        if (partners.Count == 0)
        {
            Refuse(failure);
            return;
        }
        if (Lalafells.Is(localPlayer) || partners.All(Lalafells.Is))
        {
            Refuse(LalafellMessage);
            return;
        }

        var own = LoopReader.Read(localPlayer);
        if (own.State == LoopState.Gone)
        {
            Refuse("Start a looping pose or emote first.");
            return;
        }

        var began = 0;
        foreach (var partner in partners)
        {
            if (Lalafells.Is(partner)) continue;
            var theirs = LoopReader.Read(partner);
            if (theirs.State == LoopState.Gone)
            {
                Refuse($"{partner.Name.TextValue} isn't in a looping pose or emote that can be matched.");
                continue;
            }

            var track = Begin(Origin.Press, partner);
            // The first pass decides at once when it can; nobody is told about loops that don't match.
            TickWaiting(track, localPlayer, partner, own, theirs);
            if (tracks.Contains(track)) began++;
        }
        if (began == 0) return;
        if (IsWaiting) Plugin.ChatGui.Print("[PoseKit] Loop sync: waiting for the loops to start.");
        if (plugin.PairingState.Active) plugin.PairingListener.AnnounceLoopSync();
    }

    /// Who the player's loop is matched with: every member nearby while paired, else the target.
    private List<IPlayerCharacter> Partners(IPlayerCharacter localPlayer, out string failure)
    {
        failure = "";
        var pairing = plugin.PairingState;
        if (!pairing.Active)
            return PartnerFinder.Resolve(pairing, localPlayer, out failure) is { } target ? [target] : [];

        var found = FindMembers();
        if (found.Count == 0)
            failure = pairing.IsGroup ? "Nobody of your group is nearby." : $"{pairing.Members[0].Name} isn't nearby.";
        return found;
    }

    private List<IPlayerCharacter> FindMembers()
    {
        var found = new List<IPlayerCharacter>();
        foreach (var member in plugin.PairingState.Members)
            if (Presets.PartnerAnchor.TryFindLive(member) is { } live) found.Add(live);
        return found;
    }

    /// Stops keeping the loops in step. They stay where they are.
    public void Stop() => tracks.Clear();

    private static void Refuse(string message) => Plugin.ChatGui.PrintError($"[PoseKit] {message}");

    /// A member matched the loops on their screen: this side does the same with everyone, as theirs did.
    private void OnPartnerSynced(PartnerIdentity sender)
    {
        foreach (var partner in FindMembers()) Begin(Origin.Partner, partner);
    }

    /// Any play while paired is a joint one, unless it's solo.
    private void OnPlayed()
    {
        var pairing = plugin.PairingState;
        if (!plugin.Configuration.SyncLoopsAfterPlay || !pairing.Active || pairing.SoloPlayEnabled) return;
        foreach (var partner in FindMembers()) Begin(Origin.Play, partner);
    }

    private Track Begin(Origin from, IPlayerCharacter partner)
    {
        tracks.RemoveAll(old => old.PartnerId == partner.GameObjectId);
        var now = Environment.TickCount64;
        var track = new Track
        {
            Origin = from,
            PartnerId = partner.GameObjectId,
            Paired = plugin.PairingState.Active,
            StartedAt = now,
            SettledSince = now,
        };
        tracks.Add(track);
        return track;
    }

    public void Tick()
    {
        if (tracks.Count == 0) return;
        if (!plugin.PairingState.Active) tracks.RemoveAll(track => track.Paired);

        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        var own = localPlayer == null ? default : LoopReader.Read(localPlayer);
        foreach (var track in tracks.ToList())
        {
            var partner = Plugin.ObjectTable.SearchById(track.PartnerId) as IPlayerCharacter;
            // A member who left the group is no longer kept in step.
            if (track.Paired && partner != null && !plugin.PairingState.IsMember(PartnerIdentity.FromCharacter(partner)))
            {
                tracks.Remove(track);
                continue;
            }
            Step(track, localPlayer, partner, own);
        }
    }

    private void Step(Track track, IPlayerCharacter? localPlayer, IPlayerCharacter? partner, in BodyLoop own)
    {
        var now = Environment.TickCount64;
        if (localPlayer != null && partner != null && (Lalafells.Is(localPlayer) || Lalafells.Is(partner)))
        {
            tracks.Remove(track);
            return;
        }

        var theirs = partner == null ? default : LoopReader.Read(partner);
        if (track.Stage == Stage.Waiting)
        {
            TickWaiting(track, localPlayer, partner, own, theirs);
            return;
        }

        // A DPS line-up holds both animations at their first frame while it measures; a jump would spoil it. The climax
        // sequence speeds and holds both loops by the same amount on this screen, so they stay matched without it.
        // Standing still (a DPS speed under 5%): nothing to correct.
        if (plugin.DpsLineUp.Busy || plugin.Climax.SequenceOn || plugin.DpsSpeed.Value < 0.05f) return;

        switch (track.Keeper.Step(own, theirs, now, out var time))
        {
            case KeepAction.Move:
                LoopReader.TrySet(partner!, theirs.Clock, time);
                Plugin.Log.Debug($"[PoseKit] Loop sync: put back in step, {theirs.Clock.Time:0.00} -> {time:0.00} s.");
                break;
            case KeepAction.End:
                Plugin.Log.Debug($"[PoseKit] Loop sync ended: {track.Keeper.EndedBecause}.");
                // One half may start or change variant after the other matched, so a play gets its whole wait.
                if (track.Origin == Origin.Play && track.Keeper.EndedBecause == KeepEnd.Changed && now - track.StartedAt < WaitMs)
                {
                    track.Stage = Stage.Waiting;
                    track.SettledSince = now;
                    return;
                }
                if (track.Origin == Origin.Press && track.Keeper.EndedBecause == KeepEnd.Contested)
                    Plugin.ChatGui.Print($"[PoseKit] Something else keeps moving {partner?.Name.TextValue ?? "your partner"}'s animation, so the loops aren't kept in step any more.");
                tracks.Remove(track);
                break;
        }
    }

    private void TickWaiting(Track track, IPlayerCharacter? localPlayer, IPlayerCharacter? partner, in BodyLoop own, in BodyLoop theirs)
    {
        var now = Environment.TickCount64;
        if (now - track.StartedAt > WaitMs)
        {
            if (track.Origin == Origin.Press) Refuse("Loop sync stopped waiting: one of you isn't in a loop.");
            tracks.Remove(track);
            return;
        }

        if (partner == null || own.State != LoopState.Loop || theirs.State != LoopState.Loop)
        {
            track.SettledSince = now;
            return;
        }

        if (track.Origin == Origin.Play && !Settled(track, localPlayer, partner, own, theirs, now)) return;

        var ownMayBeIntro = track.OwnPass.MayBeIntro(own.Clock) && !LoopReader.HasSeparateIntro(own.Clock.Timeline);
        var theirsMayBeIntro = track.TheirPass.MayBeIntro(theirs.Clock) && !LoopReader.HasSeparateIntro(theirs.Clock.Timeline);
        if (!LoopMath.TryMatch(own.Clock, theirs.Clock, out var time))
        {
            if ((ownMayBeIntro || theirsMayBeIntro) && now - track.StartedAt < MismatchWaitMs) return;
            if (track.Origin == Origin.Press)
                Refuse($"These loops can't be matched: yours is {own.Clock.Period:0.00} s long and {partner.Name.TextValue}'s is {theirs.Clock.Period:0.00} s. " +
                       "Nothing was changed.");
            Plugin.Log.Debug($"[PoseKit] Loop sync: {own.Clock.Period:0.00} s and {theirs.Clock.Period:0.00} s don't match.");
            tracks.Remove(track);
            return;
        }

        if (!LoopReader.TrySet(partner, theirs.Clock, time)) return;
        track.Keeper.Begin(own, theirs, now);
        track.Stage = Stage.Keeping;
        Plugin.Log.Debug($"[PoseKit] Loop sync ({track.Origin}): {theirs.Clock.Time:0.00} -> {time:0.00} s; loops of {own.Clock.Period:0.00} and {theirs.Clock.Period:0.00} s.");
        if (track.Origin == Origin.Press)
            Plugin.ChatGui.Print($"[PoseKit] {partner.Name.TextValue}'s animation now follows yours on your screen.");
    }

    /// Both are in the poses the play started and have been for a moment.
    private bool Settled(Track track, IPlayerCharacter? localPlayer, IPlayerCharacter partner, in BodyLoop own, in BodyLoop theirs, long now)
    {
        var posing = plugin.PoseTrigger.HoldsIdle ||
                     (PoseIdentifier.FromCharacter(localPlayer) != null && PoseIdentifier.FromCharacter(partner) != null);
        var current = (own.Clock.Control, theirs.Clock.Control);
        if (!posing || plugin.PoseTrigger.IsCycling || current != track.Settling)
        {
            track.Settling = current;
            track.SettledSince = now;
            return false;
        }
        return now - track.SettledSince >= PlaySettleMs;
    }
}
