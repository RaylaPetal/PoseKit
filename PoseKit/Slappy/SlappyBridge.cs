using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Ipc.Exceptions;
using PoseKit.Library;

namespace PoseKit.Slappy;

/// <summary>What happens when a play with the partner starts. An animation picked for before starts by itself unless Off.</summary>
public enum SlappyWithPlay
{
    Off,
    /// The window asks where, with what the name suggests marked.
    Ask,
    /// Starts when the name and the bodies say enough, and asks when they don't.
    Automatic,
}

/// <summary>A play waiting for the player to say where. <paramref name="Spot"/> is a suggestion; <paramref name="Reason"/> why
/// an automatic start was refused.</summary>
public sealed record SlappyQuestion(Bones.PlayContext Play, string Partner, int? Spot, bool Receive, string Reason, long AskedAt);

/// <summary>One DPS Slappy &amp; Grabby is running with the local player in it, by object table index.</summary>
public readonly record struct SlappyPair(int Giver, int Receiver, int Spot, bool Mine);

/// <summary>
/// Everything PoseKit does to bodies goes through Slappy &amp; Grabby's own IPC (<c>GrabbySlappy.*</c>, API version 2):
/// PoseKit bends, links and syncs nothing itself, so their updates can't break it and consent stays theirs (the partner
/// has to be a pair of the player's in Slappy &amp; Grabby, and is asked there). Without the plugin every call is a no-op.
/// Most gates answer only on the framework thread, so the windows queue what they want and read what the last tick saw.
/// </summary>
public sealed class SlappyBridge
{
    public const string Name = "Slappy & Grabby";

    /// The gates this was written against. A newer one is still tried: they only add to it.
    private const int KnownVersion = 2;

    /// Slappy &amp; Grabby's spot numbers, as Dps.Live.Start takes them.
    public static readonly string[] Spots = ["Pussy", "Anus", "Mouth", "Left hand", "Right hand", "Tits"];

    public const int HeartClimax = 1, HeartCum = 2, HeartCleanUp = 4, HeartPushOut = 8;

    private const long AbsentPollMs = 2000, PollMs = 250, WatchedForMs = 2000;
    // A play needs a moment to reach its loop; the taking side waits longer so two PoseKits don't both start the link.
    private const long StartAfterPlayMs = 1500, TakerWaitsMs = 1000;
    // How long the link from a play outlives its pose, and how long it has to show up in the pairs.
    private const long PoseGoneMs = 3000, LinkSettlesMs = 6000;
    // The partner is asked in Slappy & Grabby, which takes as long as they do.
    private const long ConsentMs = 90000;
    // An unanswered question goes away by itself.
    private const long QuestionMs = 60000;

    private readonly Plugin plugin;
    private readonly Queue<Action> wanted = new();
    private long nextPoll, watchedUntil;

    private sealed record PendingStart(string Partner, int Spot, bool Receive, string PlayKey, long At);

    private PendingStart? pendingPlay;
    // The link a play started, which ends with its pose or the next play.
    private sealed record PlayLink(int Partner, int Spot, bool Receive, string PlayKey, long At, long SeenAt);

    private PlayLink? playLink;
    private long poseGoneSince;
    private bool toldNotReady;

    public SlappyBridge(Plugin plugin)
    {
        this.plugin = plugin;
        var config = plugin.Configuration;
        if (!config.SlappyStartWithPlay) return;
        config.SlappyStartWithPlay = false;
        config.SlappyWithPlay = SlappyWithPlay.Automatic;
        config.Save();
    }

    /// The play the window is asking about; null when it has nothing to ask.
    public SlappyQuestion? Question { get; private set; }

    public bool Installed { get; private set; }
    public int Version { get; private set; }
    public bool Enabled { get; private set; }
    public bool DpsOn { get; private set; }
    public float Speed { get; private set; } = 1f;
    public int Heart { get; private set; }
    public IReadOnlyList<SlappyPair> Pairs { get; private set; } = [];

    public bool Ready => Installed && Enabled && DpsOn;
    public bool Outdated => Installed && Version < KnownVersion;

    /// Called by whatever draws the state, so it is only polled while someone looks (or a play's link runs).
    public void Watch() => watchedUntil = Environment.TickCount64 + WatchedForMs;

    public void TurnDpsOn() => wanted.Enqueue(() => Act("Dps.TurnOn"));
    public void StopAll() => wanted.Enqueue(() => { playLink = null; Act("Dps.Live.Stop"); });
    public void SetSpeed(float speed) => wanted.Enqueue(() => Ask<float, bool>("Dps.SetSpeed", speed, false));
    /// <param name="what">0 the heart, 1 Cum, 2 Clean up, 3 Push out.</param>
    public void PressHeart(int what) => wanted.Enqueue(() => Ask<int, bool>("Heart.Press", what, false));

    /// <param name="receive">Theirs into the player's spot; otherwise the player's into theirs.</param>
    public void Start(IPlayerCharacter partner, int spot, bool receive)
    {
        var index = (int)partner.ObjectIndex;
        wanted.Enqueue(() => { if (StartNow(index, spot, receive) is { } reason) Tell(reason); });
    }

    public void End(SlappyPair pair)
    {
        var self = SelfIndex();
        if (self < 0) return;
        var receive = pair.Receiver == self;
        var partner = receive ? pair.Giver : pair.Receiver;
        wanted.Enqueue(() =>
        {
            if (playLink is { } link && link.Partner == partner && link.Spot == pair.Spot && link.Receive == receive) playLink = null;
            Plugin.PluginInterface.GetIpcSubscriber<int, int, bool, bool>(Gate("Dps.Live.End")).InvokeFunc(partner, pair.Spot, receive);
        });
    }

    /// A play has set its context: starts what was picked for this animation, what its name says (Automatic), or asks.
    /// The link of the play before it ends either way.
    /// <param name="byHand">The player typed the pose. Only counts while paired: a target isn't meant by it.</param>
    public void OnPlay(Bones.PlayContext play, bool byHand = false)
    {
        // The same animation again keeps what is running or being asked.
        if (playLink?.PlayKey == play.Key || pendingPlay?.PlayKey == play.Key || Question?.Play.Key == play.Key) return;
        pendingPlay = null;
        Question = null;
        EndPlayLink();

        var config = plugin.Configuration;
        if (config.SlappyWithPlay == SlappyWithPlay.Off || !Installed) return;
        var pairing = plugin.PairingState;
        if (pairing.Active ? pairing.SoloPlayEnabled : byHand) return;
        if (Partner() is not { } partner) return;

        if (config.SlappyPlays.TryGetValue(play.Key, out var saved))
        {
            if (Parse(saved) is { } picked) Queue(partner, picked.Spot, picked.Receive, play);
            return;
        }

        var entry = plugin.LibraryIndex.FirstOrDefault(candidate => candidate.Mod.ModDirectory == play.ModDirectory &&
            candidate.Option.Name == play.Option && (candidate.Group.IsImplicit ? "" : candidate.Group.Name) == play.Group);
        if (entry?.Pairing == CouplePairing.Solo) return;
        if (SlappyActs.Read(play.Option, play.Group, play.ModName) is not { } act) return;

        var side = SideOf(partner, act, entry, play);
        if (config.SlappyWithPlay == SlappyWithPlay.Automatic && act.Spot is { } spot && side is { } receive)
            Queue(partner, spot, receive, play);
        else
            Ask(partner, play, act.Spot, side ?? config.SlappyReceive);
    }

    /// Whether the partner's goes into this player's spot, as the role in the name or else the two bodies say; null when
    /// neither does. Two of the same sex are never guessed: either could be the one.
    private static bool? SideOf(IPlayerCharacter partner, SlappyAct act, LibraryEntry? entry, Bones.PlayContext play)
    {
        if (act.SideUnclear) return null;
        var label = entry?.Scene is { } scene
            ? PlayDispatch.TriggerText(scene.Dominant.Trigger) == play.Trigger ? scene.Dominant.Label : scene.Other.Label
            : play.Option;
        if (SlappyActs.RoleReceives(label, act) is { } said) return said;

        if (Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return null;
        var female = localPlayer.Customize[(int)CustomizeIndex.Gender] == 1;
        if (female == (partner.Customize[(int)CustomizeIndex.Gender] == 1)) return null;
        return act.NoShaft ? !female : female;
    }

    private void Queue(IPlayerCharacter partner, int spot, bool receive, Bones.PlayContext play) =>
        pendingPlay = new PendingStart(partner.Name.TextValue, spot, receive, play.Key,
            Environment.TickCount64 + StartAfterPlayMs + (receive ? TakerWaitsMs : 0));

    private void Ask(IPlayerCharacter partner, Bones.PlayContext play, int? spot, bool receive, string reason = "") =>
        Question = new SlappyQuestion(play, partner.Name.TextValue, spot, receive, reason, Environment.TickCount64);

    /// The Together panel's button: asks about the animation that's playing, whatever was picked for it.
    public void AskAboutCurrent()
    {
        if (plugin.CurrentPlayContext is not { } play || Partner() is not { } partner) return;
        var saved = SavedFor(play);
        Ask(partner, play, saved?.Spot ?? SlappyActs.Read(play.Option, play.Group, play.ModName)?.Spot,
            saved?.Receive ?? plugin.Configuration.SlappyReceive);
    }

    /// The window's answer.
    public void Answer(int spot, bool receive, bool remember)
    {
        if (Question is not { } question) return;
        Question = null;
        plugin.Configuration.SlappyReceive = receive;
        if (remember) plugin.Configuration.SlappyPlays[question.Play.Key] = $"{spot}:{(receive ? 'r' : 'g')}";
        plugin.Configuration.Save();
        EndPlayLink();
        pendingPlay = new PendingStart(question.Partner, spot, receive, question.Play.Key, 0);
    }

    /// <param name="never">Don't ask about this animation again.</param>
    public void Dismiss(bool never)
    {
        if (never && Question is { } question)
        {
            plugin.Configuration.SlappyPlays[question.Play.Key] = "-";
            plugin.Configuration.Save();
        }
        Question = null;
    }

    public void Forget(Bones.PlayContext play)
    {
        if (plugin.Configuration.SlappyPlays.Remove(play.Key)) plugin.Configuration.Save();
    }

    public bool HasSaved(Bones.PlayContext play) => plugin.Configuration.SlappyPlays.ContainsKey(play.Key);

    /// What was picked for this animation; null for nothing, "never" included.
    public (int Spot, bool Receive)? SavedFor(Bones.PlayContext play) =>
        plugin.Configuration.SlappyPlays.TryGetValue(play.Key, out var saved) ? Parse(saved) : null;

    private static (int Spot, bool Receive)? Parse(string saved) =>
        saved.Length == 3 && saved[1] == ':' && saved[0] - '0' is var spot && spot >= 0 && spot < Spots.Length ? (spot, saved[2] == 'r') : null;

    private IPlayerCharacter? Partner() =>
        Plugin.ObjectTable.LocalPlayer is { } localPlayer ? plugin.BoneAlign.FindPartner(localPlayer) : null;

    public void Tick()
    {
        var now = Environment.TickCount64;
        var busy = wanted.Count > 0 || pendingPlay != null || playLink != null || Question != null;
        if (now >= nextPoll && (busy || now < watchedUntil || !Installed))
        {
            Poll();
            nextPoll = now + (Installed ? PollMs : AbsentPollMs);
        }

        while (wanted.TryDequeue(out var action))
        {
            if (!Installed) continue;
            try { action(); }
            catch (Exception ex) { Failed(ex); }
        }

        if (pendingPlay is { } pending && now >= pending.At)
        {
            pendingPlay = null;
            try { StartFromPlay(pending, now); }
            catch (Exception ex) { Failed(ex); }
        }
        EndWithThePose(now);
        EndQuestion(now);
    }

    private void StartFromPlay(PendingStart start, long now)
    {
        if (!Installed || Partner() is not { } partner || partner.Name.TextValue != start.Partner) return;
        if (!Ready)
        {
            TellNotReady();
            return;
        }
        var index = (int)partner.ObjectIndex;
        // The partner's PoseKit (or the player by hand) got there first.
        if (Running(index, start.Spot, start.Receive)) return;
        if (StartNow(index, start.Spot, start.Receive) is not { } reason)
        {
            playLink = new PlayLink(index, start.Spot, start.Receive, start.PlayKey, now, 0);
            return;
        }
        // Often the wrong side (no shaft there): asked, with the reason, while the animation still plays.
        if (plugin.CurrentPlayContext is { } play && play.Key == start.PlayKey) Ask(partner, play, start.Spot, start.Receive, reason);
        else Tell(reason);
    }

    /// Once: a player who keeps it off doesn't need it said with every play.
    private void TellNotReady()
    {
        if (!toldNotReady) Tell("its DPS is switched off, so plays don't start one.");
        toldNotReady = true;
    }

    /// The animation a link or a question belongs to is over: another plays, or no pose is left.
    private bool PlayOver(string playKey) =>
        plugin.CurrentPlayContext?.Key != playKey ||
        (PoseIdentifier.FromCharacter(Plugin.ObjectTable.LocalPlayer) == null && !plugin.PoseTrigger.HoldsIdle);

    private void EndQuestion(long now)
    {
        if (Question is not { } question) return;
        var age = now - question.AskedAt;
        if (!Ready) TellNotReady();
        if (age > QuestionMs || !Ready || (age > LinkSettlesMs && PlayOver(question.Play.Key)) || (question.Reason.Length == 0 && RunningWith(question.Partner)))
            Question = null;
    }

    /// Something already runs with them that the partner started, so there is nothing left to ask.
    private bool RunningWith(string partnerName) =>
        playLink == null && Partner() is { } partner && partner.Name.TextValue == partnerName &&
        Pairs.Any(pair => !pair.Mine && (pair.Giver == partner.ObjectIndex || pair.Receiver == partner.ObjectIndex));

    private void EndWithThePose(long now)
    {
        if (playLink is not { } link) return;
        var age = now - link.At;
        if (Running(link.Partner, link.Spot, link.Receive))
        {
            playLink = link with { SeenAt = now };
        }
        // Ended in Slappy & Grabby's own window, or never accepted: nothing of ours is left to end. Not at once, since a
        // redraw takes the pair off the list for a moment.
        else if (link.SeenAt != 0 ? now - link.SeenAt > PoseGoneMs : age > ConsentMs)
        {
            playLink = null;
            return;
        }

        if (age < LinkSettlesMs || !PlayOver(link.PlayKey)) { poseGoneSince = 0; return; }
        if (poseGoneSince == 0) poseGoneSince = now;
        if (now - poseGoneSince >= PoseGoneMs) EndPlayLink();
    }

    private void EndPlayLink()
    {
        poseGoneSince = 0;
        if (playLink is not { } link) return;
        playLink = null;
        wanted.Enqueue(() => Plugin.PluginInterface.GetIpcSubscriber<int, int, bool, bool>(Gate("Dps.Live.End"))
            .InvokeFunc(link.Partner, link.Spot, link.Receive));
    }

    private bool Running(int partner, int spot, bool receive)
    {
        var self = SelfIndex();
        foreach (var pair in Pairs)
            if (pair.Spot == spot && pair.Giver == (receive ? partner : self) && pair.Receiver == (receive ? self : partner))
                return true;
        return false;
    }

    /// Null when it started (or the partner is being asked), otherwise why not, as Slappy &amp; Grabby words it.
    private static string? StartNow(int partner, int spot, bool receive)
    {
        var reason = Plugin.PluginInterface.GetIpcSubscriber<int, int, bool, bool, string>(Gate("Dps.Live.Start"))
            .InvokeFunc(partner, spot, receive, false);
        return string.IsNullOrEmpty(reason) ? null : reason;
    }

    private static void Tell(string reason) => Plugin.ChatGui.PrintError($"[PoseKit] {Name}: {reason}");

    private void Poll()
    {
        try
        {
            Version = Ask("Api.Version", 0);
            Installed = Version > 0;
        }
        catch (IpcNotReadyError) { Installed = false; }
        catch (Exception ex) { Installed = false; Failed(ex); }

        if (!Installed)
        {
            (Enabled, DpsOn, Heart, Pairs) = (false, false, 0, []);
            return;
        }

        try
        {
            Enabled = Ask("IsEnabled", false);
            DpsOn = Ask("Dps.IsOn", false);
            Speed = Ask("Dps.Speed", 1f);
            Heart = Ask("Heart.State", 0);
            var pairs = Ask<List<(int Giver, int Receiver, int Spot, bool Mine)>>("Dps.Live.Pairs", []);
            var seen = new List<SlappyPair>(pairs.Count);
            foreach (var (giver, receiver, spot, mine) in pairs) seen.Add(new SlappyPair(giver, receiver, spot, mine));
            Pairs = seen;
        }
        catch (Exception ex) { Failed(ex); }
    }

    private static int SelfIndex() => Plugin.ObjectTable.LocalPlayer is { } localPlayer ? localPlayer.ObjectIndex : -1;

    private static string Gate(string name) => $"GrabbySlappy.{name}";

    private static T Ask<T>(string name, T otherwise) =>
        Plugin.PluginInterface.GetIpcSubscriber<T>(Gate(name)).InvokeFunc() ?? otherwise;

    private static T Ask<TArg, T>(string name, TArg arg, T otherwise) =>
        Plugin.PluginInterface.GetIpcSubscriber<TArg, T>(Gate(name)).InvokeFunc(arg) ?? otherwise;

    private static void Act(string name) => Plugin.PluginInterface.GetIpcSubscriber<object>(Gate(name)).InvokeAction();

    private long lastFailure;

    /// Unloaded mid-call or a gate that changed shape: logged, at most every few seconds, and the next poll sorts it out.
    private void Failed(Exception ex)
    {
        if (ex is IpcNotReadyError) { Installed = false; return; }
        var now = Environment.TickCount64;
        if (now - lastFailure < 5000) return;
        lastFailure = now;
        Plugin.Log.Warning(ex, $"{Name} IPC call failed.");
    }
}
