using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Remote;

/// <summary>Someone's toys buzzing on this screen now: whose, their toys, each toy's strength (0 to 1) and the
/// strongest, how hard their body trembles with it. Made whole on the framework tick, read by the bone stage.</summary>
public sealed class ToyRun
{
    public nint Actor;
    public bool Mine;
    public required WornSet Set;
    public readonly float[] Felt = new float[RemotePatterns.Count];
    public float Most;
    /// A remote is on them (not only shown).
    public bool Active;
    public float Shake = 1f;
}

/// <summary>
/// The toy remote: a paired player buzzes the other's worn toys, or their own, with a pattern, a speed and a level per
/// toy. The wearer is asked first and either side ends it. Each screen runs the patterns itself from what's sent
/// (pattern, speed, levels, the button), never the level itself every frame. Framework thread.
/// </summary>
/// <remarks>
/// Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): RemoteToy.cs. PoseKit's own: the remote is a
/// window, not a phone; it is only ever between the two in the pairing; an allow holds for the pairing and there is no
/// "always". Nothing here reaches a real toy (Toys/): that stays the wearer's own choice and isn't built.
/// Events: `rq` (may I have your toys' remote), `ra 0|1` (the answer), `rl &lt;0 own toys|1 yours&gt; &lt;pattern&gt; &lt;speed&gt;
/// &lt;four levels&gt; &lt;button&gt;` (my remote as it is now), `rx 0` (my remote is off), `rx 1` (your remote on me is over).
/// </remarks>
public sealed class ToyRemote
{
    private readonly Configuration config;
    private readonly BodySync sync;
    private readonly Func<(nint Actor, string Name)> partnerOf;
    private readonly Func<bool> paired;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    private sealed class Session
    {
        public bool OnPartner, Connected;
        /// The member whose toys it is on (0: this player's own): it stays theirs whoever is picked later.
        public nint With;
        public double AskedAt, GoneSince = -1;
    }

    private Session? session;
    // The partner's remote: on their own toys, and on this player's.
    private RemoteSource? theirOwn, theirsOnMe;
    private bool asking, allowed;
    // The member who asked for this player's toys, and the one who has them.
    private nint asker, allowedBy;
    private double askedAt, deniedUntil, partnerGoneSince = -1;
    private string sentLine = "";
    private long sentAt;
    private long burstAt;
    private volatile ToyRun[] runs = [];

    /// This player's remote as it's set: pattern, speed (0.25 to 3), each toy's level or one for all, the button.
    public int Pattern;
    public float Speed = 1f;
    public readonly float[] Levels = [0.5f, 0.5f, 0.5f, 0.5f];
    public bool Linked = true;
    public float Master = 0.5f;
    public bool Burst { get; private set; }

    /// The settings' "Show on me": this player's toys drawn with nothing buzzing, this screen only.
    public bool Preview;

    /// The partner asks for this player's toys: answer in the remote's window.
    public event Action? Asked;

    public ToyRemote(Configuration config, BodySync sync, Func<(nint Actor, string Name)> partnerOf, Func<bool> paired)
    {
        this.config = config;
        this.sync = sync;
        this.partnerOf = partnerOf;
        this.paired = paired;
        // Always sent, so a partner can tell "no toys" from a build without them.
        watchedSet = sync.AddProfileKey("rg", () => config.RemoteToysOn ? WornToys.Mine(config).Write() : null, WornSet.Parse);
        // For those watching (seen-by-others): this player's remote while it runs, on their own toys or the partner's
        // (only once the partner said yes: it isn't connected before). The asking and its answer stay the pair's own.
        sync.AddSharedState("rl", () => sharedRemote, (who, with, value) =>
        {
            var parts = value?.Split(',');
            if (parts != null && parts.Length > 1 && RemoteSource.Read(parts, 1) is { } source && (parts[0] == "0" || with != 0))
                watchedRemotes[who] = (parts[0] == "0" ? who : with, source);
            else watchedRemotes.Remove(who);
        });
        sync.OnEvent("rq", _ => PartnerAsks());
        sync.OnEvent("ra", args => PartnerAnswers(args.Length > 0 && args[0] == "1"));
        sync.OnEvent("rl", PartnerSet);
        sync.OnEvent("rx", args => PartnerEnds(args.Length > 0 && args[0] == "1"));
        // The picked member is with someone else now: their own remote comes as a watched body's from here on.
        sync.PartnerAway += () => theirOwn = null;
    }

    // Watched bodies' toys and remotes (seen-by-others): whose toys a remote is on, and what it does.
    private readonly PerBody<WornSet?> watchedSet;
    private readonly Dictionary<nint, (nint On, RemoteSource Source)> watchedRemotes = [];
    private string? sharedRemote;

    public ToyRun[] Runs => runs;
    private double Now => clock.Elapsed.TotalSeconds;

    // ---------------------------------------------------------------- what the window shows

    public bool On => session != null;
    public bool OnPartner => session is { OnPartner: true };
    public bool Waiting => session is { OnPartner: true, Connected: false };
    public bool PartnerAsking => asking;
    public bool TheirsOnMe => allowed && (theirsOnMe != null || watchedRemotes.TryGetValue(allowedBy, out var theirs) && theirs.On == (Plugin.ObjectTable.LocalPlayer?.Address ?? 0));
    public WornSet? PartnerToys => partnerOf().Actor is var partner && partner != 0 ? watchedSet[partner] : null;

    private string NameOf(nint actor) => sync.MemberOf(actor)?.Name is { Length: > 0 } member ? member : partnerOf().Name is { Length: > 0 } n ? n : "your partner";

    /// The button held this frame; let go by itself when the window stops saying so.
    public void HoldBurst()
    {
        Burst = true;
        burstAt = Environment.TickCount64;
    }

    /// Each remote going, in words, and how to end it (the DPS row and the remote's window).
    public List<(string Label, Action Stop)> Rows()
    {
        var rows = new List<(string, Action)>();
        if (session is { } s)
        {
            var name = NameOf(s.With);
            rows.Add((!s.OnPartner ? "Your remote on your own toys" : s.Connected ? $"Your remote on {name}'s toys" : $"Your remote on {name}'s toys (asking)", () => Stop("stopped.")));
        }
        if (TheirsOnMe) rows.Add(($"{NameOf(allowedBy)}'s remote on your toys", EndTheirs));
        return rows;
    }

    // ---------------------------------------------------------------- starting and stopping (this player's remote)

    /// The remote on this player's own toys, or on the partner's (asked first).
    public void Start(bool onPartner)
    {
        if (!config.RemoteToysOn) return;
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (me == 0 || BodyRegistry.DrawnLalafell(me)) return;
        var (partner, name) = partnerOf();
        if (onPartner)
        {
            if (partner == 0 || !paired())
            {
                Plugin.ChatGui.PrintError("[PoseKit] The remote is for your paired partner's toys: pair first, and stand near them.");
                return;
            }
            if (BodyRegistry.DrawnLalafell(partner)) return;
            if (watchedSet[partner] is not { Any: true })
            {
                Plugin.ChatGui.PrintError($"[PoseKit] {name} has no toys set up for a remote (or an older PoseKit).");
                return;
            }
        }
        else if (!WornToys.Mine(config).Any)
        {
            Plugin.ChatGui.PrintError("[PoseKit] None of your toys is on: tick one under My toys in the remote's window.");
            return;
        }
        Stop(null);
        session = new Session { OnPartner = onPartner, Connected = !onPartner, AskedAt = Now, With = onPartner ? partner : 0 };
        Burst = false;
        sentLine = "";
        if (onPartner)
        {
            sync.SendEventTo(partner, "rq");
            Plugin.ChatGui.Print($"[PoseKit] Asking {name} for their toys' remote...");
        }
        else Plugin.ChatGui.Print("[PoseKit] Remote on your own toys. /posekit remote stop ends it.");
    }

    /// This player's remote off; <paramref name="why"/> null says nothing.
    public void Stop(string? why) => Stop(why, tell: true);

    private void Stop(string? why, bool tell)
    {
        if (session is not { } s) return;
        if (why != null)
            Plugin.ChatGui.Print(s.OnPartner ? $"[PoseKit] Remote on {NameOf(s.With)}'s toys {why}" : $"[PoseKit] Remote {why}");
        if (tell) sync.SendEventTo(s.With, "rx", "0");
        session = null;
        Burst = false;
        sentLine = "";
    }

    // ---------------------------------------------------------------- the partner's remote on this player

    /// The answer to the partner's ask: yes holds for this pairing until either ends it; no holds for 20 s.
    public void Answer(bool yes)
    {
        if (!asking) return;
        asking = false;
        if (yes)
        {
            allowed = true;
            allowedBy = asker;
            sync.SendEventTo(asker, "ra", "1");
            Plugin.ChatGui.Print($"[PoseKit] {NameOf(asker)} has the remote for your toys. /posekit remote stop, or Stop in its window, ends it.");
        }
        else
        {
            deniedUntil = Now + RemotePatterns.DenySeconds;
            sync.SendEventTo(asker, "ra", "0");
        }
    }

    /// The partner's remote on this player's toys ended by this player: not taken again for 8 s.
    public void EndTheirs()
    {
        var was = allowed || asking;
        var whose = allowed ? allowedBy : asker;
        allowed = asking = false;
        theirsOnMe = null;
        deniedUntil = Now + RemotePatterns.EndHoldSeconds;
        if (was) sync.SendEventTo(whose, "rx", "1");
    }

    /// Everything off, both ways (`/posekit remote stop`, the stop key).
    public void StopAll()
    {
        Stop("stopped.");
        if (allowed || asking) EndTheirs();
    }

    private void PartnerAsks()
    {
        var from = sync.FromActor;
        // One member has the remote at a time: a second is told no while the first holds it or is being answered.
        if (!config.RemoteToysOn || Now < deniedUntil || (allowed && allowedBy != from) || (asking && asker != from))
        {
            sync.SendEventTo(from, "ra", "0");
            return;
        }
        if (allowed)
        {
            sync.SendEventTo(from, "ra", "1");
            return;
        }
        if (asking) return;
        asking = true;
        asker = from;
        askedAt = Now;
        var none = !WornToys.Mine(config).Any;
        Plugin.ChatGui.Print($"[PoseKit] {NameOf(from)} wants the remote for your toys{(none ? " (you have none on: /posekit remote, My toys)" : "")}. Answer in the remote's window.");
        Asked?.Invoke();
    }

    private void PartnerAnswers(bool yes)
    {
        if (session is not { OnPartner: true, Connected: false } s || (sync.FromActor != 0 && sync.FromActor != s.With)) return;
        if (!yes)
        {
            Stop("ended: they said no.", tell: false);
            return;
        }
        s.Connected = true;
        Plugin.ChatGui.Print($"[PoseKit] {NameOf(s.With)} gave you their toys' remote. /posekit remote stop ends it.");
    }

    private void PartnerSet(string[] args)
    {
        if (args.Length < 1 || RemoteSource.Read(args, 1) is not { } source) return;
        if (args[0] == "0") (theirOwn, theirsOnMe) = (source, null);
        // Theirs on this player: only once allowed; anything else is dropped.
        else if (allowed && allowedBy == sync.FromActor) (theirsOnMe, theirOwn) = (source, null);
    }

    private void PartnerEnds(bool mine)
    {
        if (mine)
        {
            if (session is { OnPartner: true } s && (sync.FromActor == 0 || sync.FromActor == s.With)) Stop("stopped: they ended it.", tell: false);
            return;
        }
        var from = sync.FromActor;
        if (from == partnerOf().Actor) theirOwn = null;
        if (from == allowedBy || allowedBy == 0) theirsOnMe = null;
        if (from == asker) asking = false;
    }

    // ---------------------------------------------------------------- every framework tick

    public void Tick(nint me)
    {
        var now = Now;
        if (Burst && Environment.TickCount64 - burstAt > 150) Burst = false;
        var (partner, _) = partnerOf();
        if (me == 0 || !config.RemoteToysOn || BodyRegistry.DrawnLalafell(me))
        {
            if (session != null) Stop(me == 0 ? null : "stopped.");
            if (allowed || asking) EndTheirs();
            runs = [];
            return;
        }
        if (!paired())
        {
            // The pairing is over: everything between the two with it.
            if (session is { OnPartner: true }) Stop("stopped: you're no longer paired.", tell: false);
            allowed = asking = false;
            theirOwn = theirsOnMe = null;
            asker = allowedBy = 0;
            deniedUntil = 0;
            // A remote on one's own toys is told to whoever is paired next.
            sentLine = "";
        }
        // Whoever has this player's toys left the group: over.
        if (allowed && allowedBy != 0 && !sync.IsMember(allowedBy) && !DpsState.Alive(allowedBy))
        {
            allowed = false;
            theirsOnMe = null;
            allowedBy = 0;
        }
        // Gone a while (walked off, another zone): theirs on this player waits for them; this player's on them is over.
        var theirsIs = session is { OnPartner: true } on ? on.With : partner;
        if (theirsIs == 0 || !DpsState.Alive(theirsIs))
        {
            if (partnerGoneSince < 0) partnerGoneSince = now;
        }
        else partnerGoneSince = -1;
        var gone = partnerGoneSince >= 0 && now - partnerGoneSince > RemotePatterns.GraceSeconds;
        if (session is { OnPartner: true } s)
        {
            if (gone) Stop("stopped: they're gone.");
            else if (!s.Connected && now - s.AskedAt > RemotePatterns.AskSeconds) Stop("ended: no answer.");
        }
        if (asking && now - askedAt > RemotePatterns.AskSeconds) asking = false;

        // This player's remote as it is, sent when it changed (at most four times a second).
        RemoteSource? mine = null;
        sharedRemote = null;
        if (session is { Connected: true } going)
        {
            mine = new RemoteSource { Pattern = Pattern, Speed = Math.Clamp(Speed, 0.25f, 3f), Burst = Burst };
            for (var i = 0; i < RemotePatterns.Count; i++) mine.Levels[i] = Math.Clamp(Linked ? Master : Levels[i], 0f, 1f);
            var line = (going.OnPartner ? "1 " : "0 ") + string.Join(' ', mine.Write());
            sharedRemote = line.Replace(' ', ',');
            if (line != sentLine && Environment.TickCount64 - sentAt >= 250)
            {
                sentLine = line;
                sentAt = Environment.TickCount64;
                var args = new List<string> { going.OnPartner ? "1" : "0" };
                args.AddRange(mine.Write());
                sync.SendEventTo(going.With, "rl", [.. args]);
            }
        }

        // Who's buzzing on this screen: this player (their own remote, the partner's once allowed), the partner (this
        // player's remote once they said yes, their own).
        var list = new List<ToyRun>(2);
        var own = WornToys.Mine(config);
        var onMe = new List<RemoteSource>(2);
        if (mine != null && session is { OnPartner: false }) onMe.Add(mine);
        if (allowed && theirsOnMe != null && !gone) onMe.Add(theirsOnMe);
        // A member who isn't the picked one: theirs comes with their state.
        else if (allowed && watchedRemotes.TryGetValue(allowedBy, out var held) && held.On == me) onMe.Add(held.Source);
        if (own.Any && (onMe.Count > 0 || Preview))
            list.Add(Run(me, true, own, config.RemoteToyShake ? Math.Clamp(config.RemoteToyShakeStrength, 0f, 3f) : 0f, onMe, now));
        // Every member and watched body with toys on: this player's remote on the member it was started with, the
        // picked member's own as their events say, and whatever the others' states say is on them.
        foreach (var who in sync.SeenBodies)
        {
            if (who == me || !DpsState.Alive(who) || BodyRegistry.DrawnLalafell(who) || watchedSet[who] is not { Any: true } worn) continue;
            List<RemoteSource>? onThem = null;
            if (mine != null && session is { OnPartner: true } mineOn && mineOn.With == who) (onThem ??= []).Add(mine);
            if (theirOwn != null && who == partner) (onThem ??= []).Add(theirOwn);
            foreach (var (by, remote) in watchedRemotes)
                if (remote.On == who && sync.IsSeen(by)) (onThem ??= []).Add(remote.Source);
            if (onThem != null) list.Add(Run(who, false, worn, worn.Shake, onThem, now));
        }
        runs = [.. list];
    }

    private static ToyRun Run(nint actor, bool mine, WornSet set, float shake, List<RemoteSource> from, double now)
    {
        var run = new ToyRun { Actor = actor, Mine = mine, Set = set, Shake = shake };
        foreach (var source in from) run.Active |= source.Active;
        for (var i = 0; i < RemotePatterns.Count; i++)
        {
            if (set.Toys[i] == null) continue;
            foreach (var source in from) run.Felt[i] = MathF.Max(run.Felt[i], RemotePatterns.Felt(source, i, now));
            run.Most = MathF.Max(run.Most, run.Felt[i]);
        }
        return run;
    }
}

/// <summary>This player's toys out of the settings.</summary>
public static class WornToys
{
    /// The four saved toys, made sure of: one per kind, S&amp;G's defaults for any missing.
    public static List<WornToy> Saved(Configuration config)
    {
        var defaults = RemotePatterns.Defaults();
        config.WornToys ??= [];
        while (config.WornToys.Count < RemotePatterns.Count) config.WornToys.Add(defaults[config.WornToys.Count]);
        for (var i = 0; i < RemotePatterns.Count; i++) config.WornToys[i] ??= defaults[i];
        return config.WornToys;
    }

    /// What both screens need of them: only the toys that are on.
    public static WornSet Mine(Configuration config)
    {
        var saved = Saved(config);
        var toys = new WornToy?[RemotePatterns.Count];
        for (var i = 0; i < toys.Length; i++)
            if (saved[i].On) toys[i] = saved[i];
        return new WornSet(toys, config.RemoteToyShake ? Math.Clamp(config.RemoteToyShakeStrength, 0f, 3f) : 0f, config.RemoteToyHands,
            new Vector3(config.WornToyColorR, config.WornToyColorG, config.WornToyColorB));
    }
}
