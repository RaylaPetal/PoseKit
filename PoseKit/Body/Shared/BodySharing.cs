using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using PoseKit.Pairing;
using PoseKit.Sync;

namespace PoseKit.Body.Shared;

/// <summary>
/// Seen by others (seen-by-others): with "Let others see what I do" on, this player's body state, its moments and its
/// profile are published in two SimpleHeels tags (<see cref="SharedWire"/>) that sync services carry to everyone synced
/// with them; with "Show what others do" on, the sharing players near the camera are read, paired up where each names the
/// other, and drawn. A player publishes only themselves and a pair needs both: that is the consent rule and what keeps a
/// tag from speaking for anyone but the character carrying it. Watching is one-way: nothing here sends anything, and a
/// watched body is only ever drawn. Never while a companion is picked, and nothing of <c>Toys/</c>. Framework thread.
/// </summary>
/// <remarks>A watched pair's DPS is drawn through <see cref="Dps.DpsSessions.SetWatchedScenes"/>. Everything else goes
/// to the stages through <see cref="BodySync"/>: each watched body's profile (<see cref="BodySync.SetWatchedProfile"/>),
/// what lasts (<see cref="BodySync.DispatchState"/>, by difference) and its moments (<see cref="BodySync.Dispatch"/>).
/// Only stages that registered a watched handler hear anything, so that list is all a watched player can do here.</remarks>
public sealed class BodySharing : IDisposable
{
    /// The events worth a place in the ring: moments. What lasts is published as state instead (a watcher may arrive
    /// at any time); what asks the partner for something (undress, the remote's asking, a rate asked of them) and a
    /// DPS's start and end are never published.
    private static readonly HashSet<string> Moments = new(StringComparer.Ordinal)
    {
        "cx", "cl", "cc", "sl", "ks", "pe", "fd", "mk", "sw", "sp", "lk", "lkc", "lkx", "rb",
    };

    /// State words the sharing class reads itself and never hands to a stage.
    private const string DpsState = "d";

    private const float WatchWithin = 30f;
    private static readonly TimeSpan WriteEvery = TimeSpan.FromMilliseconds(500), ReadEvery = TimeSpan.FromMilliseconds(250);

    public sealed class Sharer
    {
        public ulong Id;
        public nint Actor;
        public string Name = "", Hash = "";
        public SeenTag Tag = null!;
        public (string Token, int Seq)? Last;
        public int ProfileRev = -1;
        public Dictionary<string, string> Profile = new(StringComparer.Ordinal);
        public float Far;
        public bool Watched;
        /// The latest moments read from them, newest last, until the stages take them.
        public readonly List<string> Recent = [];
        public long ProfileReadAt;
        /// Who they are paired with and shown with, 0 alone; and the moments just read, to be played once the roster is set.
        public nint With;
        public readonly List<string> Fresh = [];
        /// What the stages were last told of them: the body and who it was with, the profile's revision, each state.
        public nint Told, ToldWith;
        public int ToldProfile = -1;
        public readonly Dictionary<string, string> ToldState = new(StringComparer.Ordinal);
    }

    /// Their bodies, for the cum stage.
    public Action<nint[]>? WatchedChanged { get; set; }

    private readonly Configuration config;
    private readonly SimpleHeelsTags tags;
    private readonly BodySync sync;
    private readonly PairingState pairing;
    private readonly Dps.DpsSessions dps;
    private readonly Bodies roster;
    private readonly BodyRegistry registry;

    private readonly string token = NewToken();
    private readonly List<(int Seq, string Line)> ring = [];
    private int seq, profileRev;
    private string? writtenSeen, writtenBody, profileWords;
    private DateTime nextWrite = DateTime.MinValue, nextRead = DateTime.MinValue, nextProfile = DateTime.MinValue;

    private readonly Dictionary<ulong, Sharer> sharers = [];
    private volatile HashSet<nint> watched = [];
    private readonly HashSet<nint> genitalsSet = [];

    public BodySharing(Configuration config, SimpleHeelsTags tags, BodySync sync, PairingState pairing, Dps.DpsSessions dps, Bodies roster, BodyRegistry registry)
    {
        this.config = config;
        this.tags = tags;
        this.sync = sync;
        this.pairing = pairing;
        this.dps = dps;
        this.roster = roster;
        this.registry = registry;
        sync.Sent += OnSent;
        tags.BecameAvailable += Forget;
        roster.IsWatched = actor => watched.Contains(actor);
    }

    public void Dispose()
    {
        sync.Sent -= OnSent;
        tags.BecameAvailable -= Forget;
        roster.IsWatched = null;
        Unpublish();
        LetGo();
    }

    /// Whether the tags can travel at all: SimpleHeels is there (a sync service has to carry them from there).
    public bool Available => tags.IsAvailable;

    /// Whether this player's tags are on their character now.
    public bool Published => writtenSeen != null;

    public IReadOnlyCollection<Sharer> Sharers => sharers.Values;

    public int WatchedCount => watched.Count;

    private void Forget() => writtenSeen = writtenBody = null;

    private void OnSent(string verb, string[] args)
    {
        // "sp" is two things: the spit (no words) is a moment, the DPS's speed (with words) is published as state.
        if (!config.ShareBody || !Moments.Contains(verb) || (verb == "sp" && args.Length > 0)) return;
        var line = args.Length == 0 ? verb : $"{verb} {string.Join(' ', args)}";
        if (line.Length > SharedWire.EventMost) return;
        ring.Add((++seq, line));
        if (ring.Count > SharedWire.EventsMost) ring.RemoveAt(0);
    }

    public void Tick()
    {
        Publish();
        Read();
    }

    // ---------------------------------------------------------------- publishing

    private void Publish()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (!config.ShareBody || !tags.IsAvailable || me == null || BodyRegistry.DrawnLalafell(me.Address))
        {
            Unpublish();
            return;
        }
        var now = DateTime.UtcNow;
        if (now < nextWrite) return;
        // With a companion picked nothing of it is anyone's to see: alone, and saying nothing.
        var muted = sync.Muted?.Invoke() == true;
        var with = !muted && pairing.Active && pairing.Peer is { } peer ? SyncOutbox.Hash(peer) : null;
        var state = new List<KeyValuePair<string, string>>();
        if (!muted && !dps.Local && dps.Current is { } d)
            state.Add(new(DpsState, $"{(int)d.Spot},{(d.IGive ? "t" : "b")},{(d.Anal ? 1 : 0)},{(d.BothHands ? 1 : 0)}"));
        if (!muted) state.AddRange(sync.OwnStates());
        var seen = SharedWire.FormatSeen(token, with, state, muted ? [] : ring);
        if (seen != writtenSeen && tags.Write(SharedWire.SeenKey, seen))
        {
            writtenSeen = seen;
            nextWrite = now + WriteEvery;
        }
        if (now < nextProfile) return;
        nextProfile = now + TimeSpan.FromSeconds(1);
        var words = sync.OwnProfileWords();
        if (words != profileWords)
        {
            profileWords = words;
            profileRev++;
        }
        var body = SharedWire.FormatBody(profileRev, words);
        if (body.Length <= SharedWire.BodyMost && body != writtenBody && tags.Write(SharedWire.BodyKey, body)) writtenBody = body;
    }

    private void Unpublish()
    {
        if (writtenSeen == null && writtenBody == null) return;
        tags.Write(SharedWire.SeenKey, null);
        tags.Write(SharedWire.BodyKey, null);
        writtenSeen = writtenBody = null;
        ring.Clear();
    }

    // ---------------------------------------------------------------- reading and the roster

    private void Read()
    {
        var now = DateTime.UtcNow;
        if (now < nextRead) return;
        nextRead = now + ReadEvery;
        var me = Plugin.ObjectTable.LocalPlayer;
        if (!config.WatchOthers || !tags.IsAvailable || me == null || !Dps.DpsState.CameraPosition(out var camera))
        {
            LetGo();
            return;
        }
        var partner = roster.Partner;
        var present = new HashSet<ulong>();
        var ticks = Environment.TickCount64;
        foreach (var obj in Plugin.ObjectTable)
        {
            // Never the player, never a member of their pairing or group (that is the pairing's), never a GPose copy.
            if (obj is not IPlayerCharacter pc || obj.ObjectIndex >= 200 || pc.Address == me.Address || pc.Address == partner || sync.IsMember(pc.Address)) continue;
            if (SharedWire.ParseSeen(tags.Read(pc.ObjectIndex, SharedWire.SeenKey)) is not { } tag) continue;
            var who = PartnerIdentity.FromCharacter(pc);
            if (who.Name.Length == 0 || who.World.Length == 0) continue;
            if (!sharers.TryGetValue(pc.GameObjectId, out var s)) sharers[pc.GameObjectId] = s = new Sharer { Id = pc.GameObjectId };
            present.Add(s.Id);
            (s.Actor, s.Name, s.Hash, s.Tag, s.Far) = (pc.Address, who.Name, SyncOutbox.Hash(who), tag, Vector3.Distance(camera, pc.Position));
            foreach (var line in SharedWire.NewEvents(tag, ref s.Last))
            {
                s.Recent.Add(line);
                s.Fresh.Add(line);
                if (s.Recent.Count > 16) s.Recent.RemoveAt(0);
            }
            if (ticks - s.ProfileReadAt < 2000) continue;
            s.ProfileReadAt = ticks;
            if (SharedWire.ParseBody(tags.Read(pc.ObjectIndex, SharedWire.BodyKey)) is { } body && body.Rev != s.ProfileRev) (s.ProfileRev, s.Profile) = (body.Rev, body.Values);
        }
        foreach (var gone in sharers.Keys.Where(id => !present.Contains(id)).ToList())
        {
            Untell(sharers[gone]);
            sharers.Remove(gone);
        }

        // The nearest first, a pair whole or not at all, up to the most bodies.
        var most = Math.Clamp(config.WatchBodiesMost, 2, 12);
        var picked = new HashSet<nint>();
        var scenes = new List<Dps.DpsSessions.Scene>();
        foreach (var s in sharers.Values) (s.Watched, s.With) = (false, 0);
        foreach (var a in sharers.Values.OrderBy(s => s.Far))
        {
            if (a.Far > WatchWithin || picked.Contains(a.Actor) || BodyRegistry.DrawnLalafell(a.Actor)) continue;
            var b = a.Tag.With == null ? null : sharers.Values.FirstOrDefault(o => o.Hash == a.Tag.With && SharedWire.Paired(a.Hash, a.Tag, o.Hash, o.Tag));
            if (b != null && (b.Far > WatchWithin + 5f || BodyRegistry.DrawnLalafell(b.Actor) || picked.Contains(b.Actor))) b = null;
            if (picked.Count + (b != null ? 2 : 1) > most) continue;
            picked.Add(a.Actor);
            a.Watched = true;
            if (b == null) continue;
            picked.Add(b.Actor);
            b.Watched = true;
            (a.With, b.With) = (b.Actor, a.Actor);
            if (SceneOf(a, b) is { } scene) scenes.Add(scene);
        }
        // Whoever is no longer drawn, is with someone else now or is another character: what the stages hold of them ends.
        foreach (var s in sharers.Values)
            if (s.Told != 0 && (!s.Watched || s.Told != s.Actor || s.ToldWith != s.With)) Untell(s);
        if (!picked.SetEquals(watched))
        {
            watched = picked;
            var bodies = picked.ToArray();
            sync.SetWatched(bodies);
            WatchedChanged?.Invoke(bodies);
        }
        // Profiles first (the settings everything below is drawn with), then the scenes, then what lasts and the moments.
        foreach (var s in sharers.Values)
        {
            if (!s.Watched || s.ProfileRev < 0 || (s.ToldProfile == s.ProfileRev && sync.HasWatchedProfile(s.Actor))) continue;
            sync.SetWatchedProfile(s.Actor, s.Profile);
            s.ToldProfile = s.ProfileRev;
        }
        dps.SetWatchedScenes(scenes);
        foreach (var s in sharers.Values)
        {
            if (s.Watched)
            {
                (s.Told, s.ToldWith) = (s.Actor, s.With);
                foreach (var name in s.ToldState.Keys.Where(name => !s.Tag.State.ContainsKey(name)).ToList())
                {
                    s.ToldState.Remove(name);
                    sync.DispatchState(s.Actor, s.With, name, null);
                }
                foreach (var (name, value) in s.Tag.State)
                {
                    if (name == DpsState || (s.ToldState.TryGetValue(name, out var told) && told == value)) continue;
                    s.ToldState[name] = value;
                    sync.DispatchState(s.Actor, s.With, name, value);
                }
                // The moments just read. A verb no stage plays for a watched body goes nowhere.
                foreach (var line in s.Fresh)
                {
                    var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length > 0 && Moments.Contains(words[0])) sync.Dispatch(s.Actor, s.With, words[0], words[1..]);
                }
            }
            s.Fresh.Clear();
        }
        // Each watched body's genitals as its owner says, as a partner's are.
        foreach (var s in sharers.Values)
        {
            if (!s.Watched) continue;
            registry.SetSentMode(s.Actor, s.Profile.TryGetValue("pm", out var pm) && int.TryParse(pm, out var m) && m is >= -1 and <= 1 ? (PenisMode)m : null);
            genitalsSet.Add(s.Actor);
        }
        foreach (var actor in genitalsSet.Where(actor => !picked.Contains(actor)).ToList())
        {
            registry.SetSentMode(actor, null);
            genitalsSet.Remove(actor);
        }
    }

    /// The stages are told that everything this sharer had going is over (they left, are no longer drawn, or are with
    /// someone else now); if they are still drawn, the next read tells it all again as it is.
    private void Untell(Sharer s)
    {
        if (s.Told == 0) return;
        foreach (var name in s.ToldState.Keys) sync.DispatchState(s.Told, s.ToldWith, name, null);
        s.ToldState.Clear();
        s.ToldProfile = -1;
        (s.Told, s.ToldWith) = (0, 0);
    }

    /// The DPS a pair say they are in, when both say the same: <c>d=&lt;spot&gt;,&lt;t|b&gt;,&lt;anal&gt;,&lt;both hands&gt;</c> from each,
    /// one giving and the other taking at the same spot (either hand counts as the same).
    private static Dps.DpsSessions.Scene? SceneOf(Sharer a, Sharer b)
    {
        if (!Dps(a, out var spotA, out var aGives, out var anal) || !Dps(b, out var spotB, out var bGives, out _)) return null;
        if (aGives == bGives || (spotA != spotB && !(BodySpots.IsHand(spotA) && BodySpots.IsHand(spotB)))) return null;
        return new Dps.DpsSessions.Scene(aGives ? a.Actor : b.Actor, aGives ? b.Actor : a.Actor, spotA, anal && (spotA == Spot.Mouth || BodySpots.IsHand(spotA)), Watched: true);

        static bool Dps(Sharer s, out Spot spot, out bool gives, out bool anal)
        {
            (spot, gives, anal) = (Spot.Pussy, false, false);
            if (!s.Tag.State.TryGetValue("d", out var d)) return false;
            var parts = d.Split(',');
            if (parts.Length < 3 || !int.TryParse(parts[0], out var which) || which is < 0 or > 5 || parts[1] is not ("t" or "b")) return false;
            (spot, gives, anal) = ((Spot)which, parts[1] == "t", parts[2] == "1");
            return true;
        }
    }

    /// Nobody is watched any more: their scenes end and their genitals are as they look again.
    private void LetGo()
    {
        if (sharers.Count == 0 && watched.Count == 0 && genitalsSet.Count == 0) return;
        foreach (var s in sharers.Values) Untell(s);
        sharers.Clear();
        watched = [];
        sync.SetWatched([]);
        WatchedChanged?.Invoke([]);
        foreach (var actor in genitalsSet) registry.SetSentMode(actor, null);
        genitalsSet.Clear();
        dps.SetWatchedScenes([]);
    }

    /// One line for the settings: what is published and who is seen.
    public string Status
    {
        get
        {
            if (!tags.IsAvailable) return "Needs SimpleHeels, and a sync service (Lightless, Mare) to carry it.";
            var mine = config.ShareBody ? Published ? "You are shared with everyone synced with you." : "Sharing is on; nothing is published yet." : "You are not shared.";
            var theirs = config.WatchOthers ? $"{sharers.Count} sharing near you, {watched.Count} drawn." : "Others are not shown.";
            return $"{mine} {theirs}";
        }
    }

    /// Debug: each sharer in view, as read.
    public IEnumerable<string> Describe()
    {
        yield return $"mine: {writtenSeen ?? "(none)"}";
        foreach (var s in sharers.Values.OrderBy(s => s.Far))
            yield return $"{s.Name} {s.Far:0} m{(s.Watched ? ", drawn" : "")}, with {s.Tag.With ?? "nobody"}, state [{string.Join(' ', s.Tag.State.Select(kv => $"{kv.Key}={kv.Value}"))}], " +
                         $"profile {(s.ProfileRev < 0 ? "none" : $"rev {s.ProfileRev}, {s.Profile.Count} keys")}, last {(s.Recent.Count > 0 ? s.Recent[^1] : "-")}";
    }

    private static string NewToken()
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        return string.Create(8, 0, (span, _) =>
        {
            foreach (ref var c in span) c = alphabet[Random.Shared.Next(alphabet.Length)];
        });
    }
}
