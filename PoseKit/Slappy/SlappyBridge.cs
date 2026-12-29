using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Ipc.Exceptions;

namespace PoseKit.Slappy;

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

    private readonly Plugin plugin;
    private readonly Queue<Action> wanted = new();
    private long nextPoll, watchedUntil;

    private (string Partner, int Spot, bool Receive, long At)? pendingPlay;
    // The link a play started, which ends with the pose: (partner index, spot, receive, started at).
    private (int Partner, int Spot, bool Receive, long At)? playLink;
    private long poseGoneSince;

    public SlappyBridge(Plugin plugin) => this.plugin = plugin;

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
        wanted.Enqueue(() => StartNow(index, spot, receive));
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

    /// A library play: when its names state an act and the player asked for it, the matching DPS starts with the partner
    /// once the animation is under way. The play before it loses its link either way.
    public void OnPlay(params string[] names)
    {
        pendingPlay = null;
        if (playLink is { } old)
        {
            playLink = null;
            wanted.Enqueue(() => Plugin.PluginInterface.GetIpcSubscriber<int, int, bool, bool>(Gate("Dps.Live.End"))
                .InvokeFunc(old.Partner, old.Spot, old.Receive));
        }

        var config = plugin.Configuration;
        if (!config.SlappyStartWithPlay || !Installed) return;
        if (SlappyActs.Read(names) is not { } spot) return;
        if (Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return;
        if (plugin.BoneAlign.FindPartner(localPlayer) is not { } partner) return;
        var wait = StartAfterPlayMs + (config.SlappyReceive ? TakerWaitsMs : 0);
        pendingPlay = (partner.Name.TextValue, spot, config.SlappyReceive, Environment.TickCount64 + wait);
    }

    public void Tick()
    {
        var now = Environment.TickCount64;
        var busy = wanted.Count > 0 || pendingPlay != null || playLink != null;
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
            StartFromPlay(pending.Partner, pending.Spot, pending.Receive, now);
        }
        EndWithThePose(now);
    }

    private void StartFromPlay(string partnerName, int spot, bool receive, long now)
    {
        if (!Installed || Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return;
        if (plugin.BoneAlign.FindPartner(localPlayer) is not { } partner || partner.Name.TextValue != partnerName) return;
        var index = (int)partner.ObjectIndex;
        // The partner's PoseKit (or the player by hand) got there first.
        if (Running(index, spot, receive)) return;
        if (StartNow(index, spot, receive)) playLink = (index, spot, receive, now);
    }

    private void EndWithThePose(long now)
    {
        if (playLink is not { } link) return;
        var settled = now - link.At > LinkSettlesMs;
        // Refused on their side, or ended in Slappy & Grabby's own window: nothing of ours is left to end.
        if (settled && !Running(link.Partner, link.Spot, link.Receive)) { playLink = null; return; }

        if (!settled || PoseIdentifier.FromCharacter(Plugin.ObjectTable.LocalPlayer) != null) { poseGoneSince = 0; return; }
        if (poseGoneSince == 0) poseGoneSince = now;
        if (now - poseGoneSince < PoseGoneMs) return;
        playLink = null;
        poseGoneSince = 0;
        try { Plugin.PluginInterface.GetIpcSubscriber<int, int, bool, bool>(Gate("Dps.Live.End")).InvokeFunc(link.Partner, link.Spot, link.Receive); }
        catch (Exception ex) { Failed(ex); }
    }

    private bool Running(int partner, int spot, bool receive)
    {
        var self = SelfIndex();
        foreach (var pair in Pairs)
            if (pair.Spot == spot && pair.Giver == (receive ? partner : self) && pair.Receiver == (receive ? self : partner))
                return true;
        return false;
    }

    /// Their answer is the reason when it isn't started (off, in a duty, not a pair of theirs...), told as they word it.
    private bool StartNow(int partner, int spot, bool receive)
    {
        var reason = Plugin.PluginInterface.GetIpcSubscriber<int, int, bool, bool, string>(Gate("Dps.Live.Start"))
            .InvokeFunc(partner, spot, receive, false);
        if (string.IsNullOrEmpty(reason)) return true;
        Plugin.ChatGui.PrintError($"[PoseKit] {Name}: {reason}");
        return false;
    }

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
