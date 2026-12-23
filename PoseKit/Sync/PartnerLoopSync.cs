using System;
using Dalamud.Game.ClientState.Objects.SubKinds;
using PoseKit.Pairing;

namespace PoseKit.Sync;

/// <summary>
/// Matches the partner's animation loop to the player's own on this screen, and keeps it matched through redraws. Only
/// the other body ever moves, so the player's animation never jumps. The partner's PoseKit does the same on their screen,
/// which shows the same relation between the two loops, so one message without any times is enough.
///
/// Unlike Resync (EmoteSyncCommand), nothing restarts and nobody else changes.
/// </summary>
public sealed class PartnerLoopSync : IDisposable
{
    private enum Stage { Idle, Waiting, Keeping }

    /// What asked for the sync. Only a press tells the partner and prints messages.
    private enum Origin { Press, Partner, Play }

    // Room for an intro, or for mods still loading on either side.
    private const long WaitMs = 30_000;

    // After a play, how long both loops must hold before matching, so a variant still being cycled isn't taken.
    private const long PlaySettleMs = 1000;

    // The longest a loop that may be in its intro holds up saying that the lengths don't match.
    private const long MismatchWaitMs = 15_000;

    private readonly Plugin plugin;
    private readonly LoopKeeper keeper = new();

    private Stage stage = Stage.Idle;
    private Origin origin;
    private ulong partnerId;
    private bool paired;
    private long startedAt;

    private FirstPass ownPass;
    private FirstPass theirPass;
    private (nint Own, nint Theirs) settling;
    private long settledSince;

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

    /// True while the loops are being kept in step.
    public bool IsKeeping => stage == Stage.Keeping;

    /// True while a sync waits for a loop to start.
    public bool IsWaiting => stage == Stage.Waiting;

    public const string LalafellMessage = "Sync with partner isn't available for Lalafells.";

    /// The button and "/posekit sync partner".
    public void Press()
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return;
        if (Pairing.PartnerFinder.Resolve(plugin.PairingState, localPlayer, out var failure) is not { } partner)
        {
            Refuse(failure);
            return;
        }
        if (Lalafells.Is(localPlayer) || Lalafells.Is(partner))
        {
            Refuse(LalafellMessage);
            return;
        }

        var name = partner.Name.TextValue;
        var own = LoopReader.Read(localPlayer);
        var theirs = LoopReader.Read(partner);
        if (own.State == LoopState.Gone || theirs.State == LoopState.Gone)
        {
            Refuse(own.State == LoopState.Gone
                ? "Start a looping pose or emote first."
                : $"{name} isn't in a looping pose or emote that can be matched.");
            return;
        }

        Begin(Origin.Press, partner);
        // The first pass decides at once when it can; the partner isn't told about loops that don't match.
        TickWaiting(localPlayer, partner, own, theirs);
        if (stage == Stage.Idle) return;
        if (stage == Stage.Waiting) Plugin.ChatGui.Print("[PoseKit] Loop sync: waiting for the loops to start.");
        if (paired) plugin.PairingListener.AnnounceLoopSync();
    }

    /// Stops keeping the loops in step. They stay where they are.
    public void Stop() => stage = Stage.Idle;

    private static void Refuse(string message) => Plugin.ChatGui.PrintError($"[PoseKit] {message}");

    private void OnPartnerSynced(PartnerIdentity sender)
    {
        if (FindPaired() is { } partner) Begin(Origin.Partner, partner);
    }

    /// Any play while paired is a joint one, unless it's solo.
    private void OnPlayed()
    {
        var pairing = plugin.PairingState;
        if (!plugin.Configuration.SyncLoopsAfterPlay || !pairing.Active || pairing.SoloPlayEnabled) return;
        if (FindPaired() is { } partner) Begin(Origin.Play, partner);
    }

    private IPlayerCharacter? FindPaired() =>
        plugin.PairingState is { Active: true, Peer: { } peer } ? Presets.PartnerAnchor.TryFindLive(peer) : null;

    private void Begin(Origin from, IPlayerCharacter partner)
    {
        stage = Stage.Waiting;
        origin = from;
        partnerId = partner.GameObjectId;
        paired = plugin.PairingState.Active;
        startedAt = Environment.TickCount64;
        ownPass = default;
        theirPass = default;
        settling = default;
        settledSince = startedAt;
    }

    public void Tick()
    {
        if (stage == Stage.Idle) return;
        if (paired && !plugin.PairingState.Active)
        {
            Stop();
            return;
        }

        var now = Environment.TickCount64;
        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        var partner = Plugin.ObjectTable.SearchById(partnerId) as IPlayerCharacter;
        if (localPlayer != null && partner != null && (Lalafells.Is(localPlayer) || Lalafells.Is(partner)))
        {
            Stop();
            return;
        }

        var own = localPlayer == null ? default : LoopReader.Read(localPlayer);
        var theirs = partner == null ? default : LoopReader.Read(partner);
        if (stage == Stage.Waiting)
        {
            TickWaiting(localPlayer, partner, own, theirs);
            return;
        }

        // A DPS line-up holds both animations at their first frame while it measures; a jump would spoil it. The climax
        // sequence speeds and holds both loops by the same amount on this screen, so they stay matched without it.
        // Standing still (a DPS speed under 5%): nothing to correct.
        if (plugin.DpsLineUp.Busy || plugin.Climax.SequenceOn || plugin.DpsSpeed.Value < 0.05f) return;

        switch (keeper.Step(own, theirs, now, out var time))
        {
            case KeepAction.Move:
                LoopReader.TrySet(partner!, theirs.Clock, time);
                Plugin.Log.Debug($"[PoseKit] Loop sync: put back in step, {theirs.Clock.Time:0.00} -> {time:0.00} s.");
                break;
            case KeepAction.End:
                Plugin.Log.Debug($"[PoseKit] Loop sync ended: {keeper.EndedBecause}.");
                // One half may start or change variant after the other matched, so a play gets its whole wait.
                if (origin == Origin.Play && keeper.EndedBecause == KeepEnd.Changed && now - startedAt < WaitMs)
                {
                    stage = Stage.Waiting;
                    settledSince = now;
                    return;
                }
                if (origin == Origin.Press && keeper.EndedBecause == KeepEnd.Contested)
                    Plugin.ChatGui.Print("[PoseKit] Something else keeps moving your partner's animation, so the loops aren't kept in step any more.");
                Stop();
                break;
        }
    }

    private void TickWaiting(IPlayerCharacter? localPlayer, IPlayerCharacter? partner, in BodyLoop own, in BodyLoop theirs)
    {
        var now = Environment.TickCount64;
        if (now - startedAt > WaitMs)
        {
            if (origin == Origin.Press) Refuse("Loop sync stopped waiting: one of you isn't in a loop.");
            Stop();
            return;
        }

        if (partner == null || own.State != LoopState.Loop || theirs.State != LoopState.Loop)
        {
            settledSince = now;
            return;
        }

        if (origin == Origin.Play && !Settled(localPlayer, partner, own, theirs, now)) return;

        var ownMayBeIntro = ownPass.MayBeIntro(own.Clock) && !LoopReader.HasSeparateIntro(own.Clock.Timeline);
        var theirsMayBeIntro = theirPass.MayBeIntro(theirs.Clock) && !LoopReader.HasSeparateIntro(theirs.Clock.Timeline);
        if (!LoopMath.TryMatch(own.Clock, theirs.Clock, out var time))
        {
            if ((ownMayBeIntro || theirsMayBeIntro) && now - startedAt < MismatchWaitMs) return;
            if (origin == Origin.Press)
                Refuse($"These loops can't be matched: yours is {own.Clock.Period:0.00} s long and {partner.Name.TextValue}'s is {theirs.Clock.Period:0.00} s. " +
                       "Nothing was changed.");
            Plugin.Log.Debug($"[PoseKit] Loop sync: {own.Clock.Period:0.00} s and {theirs.Clock.Period:0.00} s don't match.");
            Stop();
            return;
        }

        if (!LoopReader.TrySet(partner, theirs.Clock, time)) return;
        keeper.Begin(own, theirs, now);
        stage = Stage.Keeping;
        Plugin.Log.Debug($"[PoseKit] Loop sync ({origin}): {theirs.Clock.Time:0.00} -> {time:0.00} s; loops of {own.Clock.Period:0.00} and {theirs.Clock.Period:0.00} s.");
        if (origin == Origin.Press)
            Plugin.ChatGui.Print($"[PoseKit] {partner.Name.TextValue}'s animation now follows yours on your screen.");
    }

    /// Both are in the poses the play started and have been for a moment.
    private bool Settled(IPlayerCharacter? localPlayer, IPlayerCharacter partner, in BodyLoop own, in BodyLoop theirs, long now)
    {
        var posing = plugin.PoseTrigger.HoldsIdle ||
                     (PoseIdentifier.FromCharacter(localPlayer) != null && PoseIdentifier.FromCharacter(partner) != null);
        var current = (own.Clock.Control, theirs.Clock.Control);
        if (!posing || plugin.PoseTrigger.IsCycling || current != settling)
        {
            settling = current;
            settledSince = now;
            return false;
        }
        return now - settledSince >= PlaySettleMs;
    }
}
