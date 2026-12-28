using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PoseKit.Pairing;
using PoseKit.Presets;

namespace PoseKit.Body;

/// <summary>
/// Whose settings move a body, as Slappy &amp; Grabby decides it: this player's own on their own character; a member's
/// as sent on that member's (a key left out of a profile they sent is the default); a member who sent no profile at all
/// (another plugin version) gets what S&amp;G gives a pair who sent none, which differs per setting (most body features
/// off); anyone else (a Debug target) runs on this player's own settings.
/// </summary>
public enum BodyWhose
{
    Mine,
    /// Any member of the pairing or group whose profile has come.
    Partner,
    PartnerSentNone,
    Anyone,
    /// A sharing player being watched (seen-by-others) whose profile has been read: their settings, as a partner's.
    Watched,
    /// A watched player whose profile hasn't been read yet: as a partner who sent none.
    WatchedSentNone,
}

/// <summary>One profile setting of every body that sent one: each member of the pairing or group, and each watched
/// body (seen-by-others), by character. A stage keeps no "partner's" copy beside it, so one member's setting can never
/// be drawn on another. Written on the framework thread as profiles come, read by the writers.</summary>
public sealed class PerBody<T>
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, T> values = new();
    private readonly Func<string?, T> parse;
    private readonly T none;

    public PerBody(Func<string?, T> parse)
    {
        this.parse = parse;
        none = parse(null);
    }

    /// Theirs as read; what a profile without the key means for a body with none yet.
    public T this[nint actor] => values.TryGetValue(actor, out var value) ? value : none;

    internal void Set(nint actor, string? value) => values[actor] = parse(value);
    internal void Forget(nint actor) => values.TryRemove(actor, out _);
}

/// <summary>
/// The body channel over pairing. <c>posekitbody p 1/2 key=value …</c> carries this player's body profile (only what
/// differs from the defaults), sent to every member on pairing, to a member who joins and whenever it changes, in as
/// many lines as it takes. <c>posekitbody e verb args…</c> is one event, with the member it is sent to. In a group of
/// three or more, a moment and a DPS's start and end go to everyone as <c>e @&lt;hash&gt; verb args…</c>, naming the
/// member they are with, and <c>posekitbody s &lt;hash|-&gt; name=value…</c> says what lasts (who this player is with,
/// their DPS, hands, hugs, toys), whole each time, so the others draw it. Keys and verbs this version doesn't know are
/// ignored, so later stages add their own with <see cref="AddProfileKey{T}"/> and <see cref="OnEvent"/> without
/// breaking older builds. There is no server: lines go by PairingTransport.
/// </summary>
/// <remarks>
/// Who handles what, in a group: the member this player picked (<c>PairingState.Peer</c>) is "the partner" every stage
/// knows, and their events run the stages' partner handlers. Anything between two other members, and anything another
/// member does with this player while someone else is picked, is drawn by the stages' watched handlers
/// (<see cref="OnWatched"/>, <see cref="AddSharedState"/>), as a watched pair's is. A DPS is the exception: its start and
/// end, and the few verbs that ask one member for something, are taken from any member (<see cref="FromAnyMember"/>),
/// with <see cref="FromActor"/> saying whose it is.
/// </remarks>
public sealed class BodySync : IDisposable
{
    private sealed record Key(string Name, Func<string?> Own, Action<nint, string?> Set, Action<nint> Forget);

    /// What this side knows of one member's body.
    private sealed class Member
    {
        /// Their profile as last sent whole (null: none yet), and the lines of one still arriving.
        public Dictionary<string, string>? Values;
        public string[]?[] Gathered = [];
        /// Their character as last found (0: not here), and the one their profile is applied to.
        public nint Actor, Applied;
        public bool ProfileSent;
        /// What they last said lasts, and who they said they are with (a hash, null: nobody).
        public Dictionary<string, string> State = new(StringComparer.Ordinal);
        public string? StateWith;
        public bool StateKnown;
        /// What the stages were last told of it: the two bodies, and each state.
        public nint Told, ToldWith;
        public readonly Dictionary<string, string> ToldState = new(StringComparer.Ordinal);
        /// The stages' partner handlers were told this member is with someone else now.
        public bool Away;
    }

    /// Verbs taken from any member, picked or not: a DPS's start and end (a DPS runs per member), and what asks one
    /// member for something or answers them (the remote, undress, a rate).
    private static readonly HashSet<string> FromAnyMember = new(StringComparer.Ordinal) { "start", "end", "rq", "ra", "rx", "ud", "ua", "rt", "rw" };

    /// The state word for a member's DPS (<see cref="DpsWords"/>), read here and never handed to a stage.
    private const string DpsWord = "d";

    private readonly PairingListener listener;
    private readonly PairingState pairingState;
    private readonly List<Key> keys = [];
    private readonly Dictionary<string, List<Action<string[]>>> events = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Action<nint, nint, string[]>>> watchedEvents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action<nint, nint, string?>>> watchedStates = new(StringComparer.Ordinal);
    private readonly List<(string Name, Action<nint, string?> Set, Action<nint> Forget)> watchedKeys = [];
    private readonly List<(string Name, Func<string?> Own)> ownStates = [];
    private readonly HashSet<nint> watchedProfiles = [];
    private readonly Dictionary<PartnerIdentity, Member> members = [];
    private string? lastSent, lastState;
    private long nextCheck, nextState;
    private string? waiting;

    // A tell takes 500 bytes with its address and keyword; the sync tag 600 characters for everything in it.
    private const int MostInLine = 380, MostLines = 6;

    public BodySync(PairingListener listener, PairingState pairingState)
    {
        this.listener = listener;
        this.pairingState = pairingState;
        pairingState.MemberBack += OnMemberBack;
        listener.BodyLineReceived += OnLine;
    }

    public void Dispose() => listener.BodyLineReceived -= OnLine;

    // ---------------------------------------------------------------- the profile's keys

    /// A profile entry kept per body: <paramref name="own"/> gives this player's value (null: the default, not sent);
    /// <paramref name="parse"/> reads a member's or a watched body's (null: the key was left out). The stage reads
    /// what this returns by character, for <see cref="BodyWhose.Partner"/> and <see cref="BodyWhose.Watched"/> alike.
    /// Key names are short, without spaces or '='.
    public PerBody<T> AddProfileKey<T>(string name, Func<string?> own, Func<string?, T> parse)
    {
        var per = new PerBody<T>(parse);
        keys.Add(new Key(name, own, per.Set, per.Forget));
        watchedKeys.Add((name, per.Set, per.Forget));
        return per;
    }

    /// A profile entry a stage keeps itself: <paramref name="set"/> gets a member's character and their value on each
    /// profile they send (null: theirs is the default), and null again when they leave or become another character.
    /// Members only; <see cref="AddWatchedKey"/> is the same for watched bodies.
    public void AddProfileKey(string name, Func<string?> own, Action<nint, string?> set) => keys.Add(new Key(name, own, set, actor => set(actor, null)));

    /// A key's raw value for each watched body, for a stage that puts several keys together itself.
    public void AddWatchedKey(string name, Action<nint, string?> set, Action<nint> forget) => watchedKeys.Add((name, set, forget));

    // ---------------------------------------------------------------- watched bodies and pairs

    /// A watched body's event (seen-by-others), or one between two members that isn't this player's with the member
    /// they picked: <paramref name="handler"/> gets who sent it, who they are with (0: alone) and the words. Only
    /// verbs given one are ever played this way, and a handler must only draw: it never sends and never moves a
    /// character.
    public void OnWatched(string verb, Action<nint, nint, string[]> handler)
    {
        if (!watchedEvents.TryGetValue(verb, out var list)) watchedEvents[verb] = list = [];
        list.Add(handler);
    }

    /// Something of this player's that lasts (a hand on oneself, a hug, a crouch level), for the shared tag's state
    /// and a group's state line: <paramref name="own"/> is it now (null: none), <paramref name="watched"/> gets
    /// another body's whenever it changes and null when it ends or they are no longer drawn. The same rules as
    /// <see cref="OnWatched"/>.
    public void AddSharedState(string name, Func<string?> own, Action<nint, nint, string?> watched)
    {
        ownStates.Add((name, own));
        if (!watchedStates.TryGetValue(name, out var list)) watchedStates[name] = list = [];
        list.Add(watched);
    }

    /// This player's lasting states as they are now.
    public IEnumerable<KeyValuePair<string, string>> OwnStates()
    {
        foreach (var (name, own) in ownStates)
        {
            string? value = null;
            try
            {
                value = own();
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[shared] state {name}: {ex.Message}");
            }
            if (value is { Length: > 0 }) yield return new(name, value);
        }
    }

    /// Whether a watched body's verb or state has a handler at all.
    public bool Watches(string verb) => watchedEvents.ContainsKey(verb);

    /// Plays one event of a watched body. False when the verb has no watched handler (it is then ignored: a watched
    /// player can never reach what only a partner may ask for).
    public bool Dispatch(nint from, nint to, string verb, string[] args)
    {
        if (from == 0 || !watchedEvents.TryGetValue(verb, out var handlers)) return false;
        foreach (var handler in handlers)
        {
            try
            {
                handler(from, to, args);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[shared] event {verb}: {ex.Message}");
            }
        }
        return true;
    }

    /// One lasting state of a watched body changed (null: ended).
    public void DispatchState(nint from, nint to, string name, string? value)
    {
        if (from == 0 || !watchedStates.TryGetValue(name, out var handlers)) return;
        foreach (var handler in handlers)
        {
            try
            {
                handler(from, to, value);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[shared] state {name}: {ex.Message}");
            }
        }
    }

    /// A watched body's profile as read from their tag (null: they are no longer watched, forget it).
    public void SetWatchedProfile(nint actor, IReadOnlyDictionary<string, string>? values)
    {
        if (actor == 0 || IsMember(actor)) return;
        if (values == null)
        {
            if (!watchedProfiles.Remove(actor)) return;
            foreach (var key in watchedKeys) key.Forget(actor);
            return;
        }
        watchedProfiles.Add(actor);
        foreach (var key in watchedKeys)
        {
            try
            {
                key.Set(actor, values.GetValueOrDefault(key.Name));
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[shared] profile key {key.Name}: {ex.Message}");
            }
        }
    }

    /// The sharing players being watched now (seen-by-others). Replaced whole, never changed.
    public nint[] WatchedBodies { get; private set; } = [];

    /// A sharing player being watched (never a member).
    public bool IsWatched(nint actor) => actor != 0 && Array.IndexOf(WatchedBodies, actor) >= 0;

    /// The roster changed: whoever left has their profile forgotten.
    public void SetWatched(nint[] actors)
    {
        foreach (var gone in WatchedBodies)
            if (Array.IndexOf(actors, gone) < 0) SetWatchedProfile(gone, null);
        WatchedBodies = actors;
        SetSeen();
    }

    /// Whether a watched body's profile has been read.
    public bool HasWatchedProfile(nint actor) => watchedProfiles.Contains(actor);

    // ---------------------------------------------------------------- the members

    /// The members' characters that are here now, the picked one included. Replaced whole, never changed.
    public nint[] MemberActors { get; private set; } = [];

    /// Every body but this player's whose doings are drawn here: the members and the watched. Replaced whole.
    public nint[] SeenBodies { get; private set; } = [];

    private nint localNow;
    private bool groupNow;

    public bool IsMember(nint actor) => actor != 0 && Array.IndexOf(MemberActors, actor) >= 0;

    /// A body a watched handler may draw on: a watched sharer, a member, and in a group this player too (what another
    /// member does with them while they picked someone else).
    public bool IsSeen(nint actor) => actor != 0 && (Array.IndexOf(SeenBodies, actor) >= 0 || (groupNow && actor == localNow));

    /// A profile has come from this member.
    public bool HasProfile(nint actor) => actor != 0 && Array.IndexOf(profiled, actor) >= 0;

    // Replaced whole: the writers ask from the bone stage.
    private volatile nint[] profiled = [];

    /// The member whose character this is, null for anyone else.
    public PartnerIdentity? MemberOf(nint actor)
    {
        if (actor == 0) return null;
        foreach (var (who, m) in members)
            if (m.Actor == actor) return who;
        return null;
    }

    /// A member's character as last found, 0 when they aren't here.
    public nint ActorOf(PartnerIdentity member) => members.TryGetValue(member, out var m) ? m.Actor : 0;

    /// A member's character and name, for the lists.
    public IEnumerable<(PartnerIdentity Member, nint Actor)> Members()
    {
        foreach (var who in pairingState.Members)
            if (members.TryGetValue(who, out var m)) yield return (who, m.Actor);
    }

    /// The member who sent the event being handled, and their character (0: not here), while a handler given to
    /// <see cref="OnEvent"/> runs; null and 0 otherwise.
    public PartnerIdentity? From { get; private set; }
    public nint FromActor { get; private set; }

    /// A member's profile was applied, or forgotten (they left, or are another character now).
    public event Action<nint>? ProfileChanged;

    /// The member this player picked is with someone else now: what the stages hold of theirs through the partner's
    /// events (a hand on themselves, a crouch level) is over here, and comes as a watched body's from now on.
    public event Action? PartnerAway;

    /// A DPS between two members, neither this player: <c>start</c> or <c>end</c> with its words, from the first.
    public event Action<PartnerIdentity, PartnerIdentity, string, string[]>? MemberDps;

    /// The DPS a member says they are in, whole (<see cref="DpsWords"/>'s form; null: none, or they left).
    public event Action<PartnerIdentity, string?>? MemberDpsState;

    /// This player's DPS for the state line: <c>&lt;hash&gt;.&lt;spot&gt;.&lt;t|b&gt;.&lt;anal&gt;.&lt;both hands&gt;</c> per member, joined by
    /// commas; null with none. Set by the sessions.
    public Func<string?>? DpsWords { get; set; }

    /// Runs <paramref name="handler"/> for each event with this verb from the member this player picked (and from any
    /// member for <see cref="FromAnyMember"/>'s verbs), with the words after it. <see cref="From"/> says who.
    public void OnEvent(string verb, Action<string[]> handler)
    {
        if (!events.TryGetValue(verb, out var list)) events[verb] = list = [];
        list.Add(handler);
    }

    /// True while the player is with someone of this screen's own (a companion, a GPose actor) instead of a member:
    /// no event is sent, and the members' events, which would land on that someone, aren't taken, but for a DPS's
    /// start and end. The profile goes on as ever.
    public Func<bool>? Muted { get; set; }

    /// Every event this player's body sends, paired or not (not while <see cref="Muted"/>): what body sharing
    /// publishes for others to see.
    public event Action<string, string[]>? Sent;

    /// This player's profile as one run of <c>key=value</c> words, for the public profile tag.
    public string OwnProfileWords() =>
        string.Join(' ', keys.Select(k => k.Own() is { Length: > 0 } value ? $"{k.Name}={value}" : null).Where(w => w != null));

    // ---------------------------------------------------------------- sending

    /// Sends one event about this player and the member they picked. Arguments mustn't hold spaces.
    public void SendEvent(string verb, params string[] args) => SendEventTo(0, verb, args);

    /// The same about this player and one member, by their character (0: the picked one): a DPS runs per member. The
    /// member gets it; in a group the others do too when it is theirs to draw (a moment, a DPS's start or end).
    public void SendEventTo(nint with, string verb, params string[] args)
    {
        if (Muted?.Invoke() == true) return;
        Sent?.Invoke(verb, args);
        if (!pairingState.Active) return;
        if ((with != 0 ? MemberOf(with) : pairingState.Peer) is { } member) Send(member, verb, args);
    }

    /// The same by the member's name: their character may be gone or redrawn (a DPS's end).
    public void SendEventToMember(PartnerIdentity member, string verb, params string[] args)
    {
        if (Muted?.Invoke() == true) return;
        Sent?.Invoke(verb, args);
        if (pairingState.Active && pairingState.Find(member) is { } known) Send(known, verb, args);
    }

    private void Send(PartnerIdentity member, string verb, string[] args)
    {
        var body = args.Length == 0 ? verb : $"{verb} {string.Join(' ', args)}";
        var repeat = RepeatKey(verb, args);
        // A pairing of two keeps the plain form, which older builds read.
        if (pairingState.IsGroup && Broadcast(verb, args))
            listener.SendBody($"e @{SyncOutbox.Hash(member)} {body}");
        else listener.SendBodyTo(member, $"e {body}", repeat);
    }

    /// What every member draws: a DPS's start and end, and the moments (the verbs with a watched handler; "sp" with
    /// words is the DPS's speed, which lasts and goes in the state line).
    private bool Broadcast(string verb, string[] args) =>
        verb is "start" or "end" || (watchedEvents.ContainsKey(verb) && !(verb == "sp" && args.Length > 0));

    /// Events that repeat while something is held or dragged: only the latest of each waits in the tell queue.
    private static string? RepeatKey(string verb, string[] args) => verb switch
    {
        "ty" or "rt" => args.Length > 0 ? $"e {verb} {args[0]}" : null,
        "gr" => args.Length > 1 ? $"e gr {args[1]}" : null,
        "rl" or "cw" => $"e {verb}",
        "sp" => args.Length > 0 ? "e sp" : null,
        _ => null,
    };

    /// This player's profile as it would be sent now, for the Debug panel.
    public string ProfileLine() => string.Join(" | ", ProfileLines());

    /// The profile split over lines that fit a tell with its address, and the sync tag: keys never split, each line
    /// numbered, so a member reads it only once it's all there.
    private List<string> ProfileLines()
    {
        var lines = new List<string> { "" };
        foreach (var key in keys)
        {
            if (key.Own() is not { Length: > 0 } value) continue;
            var part = $" {key.Name}={value}";
            if (lines[^1].Length > 0 && lines[^1].Length + part.Length > MostInLine) lines.Add("");
            lines[^1] += part;
        }
        for (var i = 0; i < lines.Count; i++) lines[i] = $"p {i + 1}/{lines.Count}{lines[i]}";
        return lines;
    }

    // ---------------------------------------------------------------- every tick

    /// Every framework tick: who the members are and which characters, their profiles put on those; this player's
    /// profile sent to new members and again once a second if it changed; in a group, the state line.
    public void Tick()
    {
        var now = Environment.TickCount64;
        var me = Plugin.ObjectTable.LocalPlayer;
        localNow = me?.Address ?? 0;
        IReadOnlyList<PartnerIdentity> list = pairingState.Active ? pairingState.Members : [];
        groupNow = list.Count > 1;

        foreach (var gone in members.Keys.Where(who => !list.Contains(who)).ToList())
        {
            Leave(members[gone], gone);
            members.Remove(gone);
        }
        foreach (var who in list)
        {
            if (members.ContainsKey(who)) continue;
            members[who] = new Member();
            nextCheck = now + 2000; // Let the pairing's own lines go first.
            lastState = null;
        }
        if (members.Count == 0)
        {
            lastSent = lastState = waiting = null;
            if (MemberActors.Length > 0)
            {
                MemberActors = [];
                SetSeen();
            }
            return;
        }

        var changed = false;
        foreach (var (who, m) in members)
        {
            var live = PartnerAnchor.TryFindLive(who)?.Address ?? 0;
            if (live != m.Actor)
            {
                // Redrawn, gone or back: what was told of them was told of a character that is no more.
                Untell(m);
                Unapply(m);
                m.Actor = live;
                changed = true;
            }
            if (m.Actor != 0 && m.Values != null && m.Applied != m.Actor) Apply(m);
        }
        if (changed || MemberActors.Length != members.Values.Count(m => m.Actor != 0))
        {
            MemberActors = members.Values.Where(m => m.Actor != 0).Select(m => m.Actor).ToArray();
            SetSeen();
        }
        foreach (var (who, m) in members) Tell(who, m);

        SendState(now);
        if (now < nextCheck) return;
        nextCheck = now + 1000;
        var lines = ProfileLines();
        var text = string.Join('\n', lines);
        // Whoever joined since: the profile as it is, to them alone.
        if (lastSent != null)
            foreach (var (who, m) in members)
            {
                if (m.ProfileSent) continue;
                m.ProfileSent = true;
                foreach (var line in lastSent.Split('\n')) listener.SendBodyTo(who, line);
            }
        if (text == lastSent)
        {
            waiting = null;
            return;
        }
        // Once it's held still for a second: a slider being dragged would send a tell a second. The first goes at once.
        if (lastSent != null && text != waiting)
        {
            waiting = text;
            return;
        }
        waiting = null;
        lastSent = text;
        foreach (var m in members.Values) m.ProfileSent = true;
        foreach (var line in lines) listener.SendBody(line);
    }

    private void SetSeen() => SeenBodies = MemberActors.Length == 0 ? WatchedBodies : [.. MemberActors, .. WatchedBodies.Where(w => Array.IndexOf(MemberActors, w) < 0)];

    private void Apply(Member m)
    {
        m.Applied = m.Actor;
        if (Array.IndexOf(profiled, m.Actor) < 0) profiled = [.. profiled, m.Actor];
        foreach (var key in keys)
        {
            try
            {
                key.Set(m.Actor, m.Values!.GetValueOrDefault(key.Name));
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] profile key {key.Name}: {ex.Message}");
            }
        }
        ProfileChanged?.Invoke(m.Actor);
    }

    private void Unapply(Member m)
    {
        if (m.Applied == 0) return;
        var was = m.Applied;
        m.Applied = 0;
        profiled = profiled.Where(a => a != was).ToArray();
        foreach (var key in keys)
        {
            try
            {
                key.Forget(was);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] profile key {key.Name}: {ex.Message}");
            }
        }
        ProfileChanged?.Invoke(was);
    }

    private void Leave(Member m, PartnerIdentity who)
    {
        Untell(m);
        Unapply(m);
        MemberDpsState?.Invoke(who, null);
    }

    // ---------------------------------------------------------------- what lasts, in a group

    private static string? LocalHash => Plugin.ObjectTable.LocalPlayer is { } me ? SyncOutbox.Hash(PartnerIdentity.FromCharacter(me)) : null;

    /// The state line, in a group of three or more: whole each time it changed, four a second at most, only the
    /// latest waiting in the tell queue.
    /// Someone who was away gets the profile and the state as a joiner does: what went out meanwhile never reached them.
    private void OnMemberBack(PartnerIdentity who)
    {
        if (members.TryGetValue(who, out var m)) m.ProfileSent = false;
        lastState = null;
    }

    private void SendState(long now)
    {
        if (!pairingState.IsGroup)
        {
            lastState = null;
            return;
        }
        if (now < nextState) return;
        var muted = Muted?.Invoke() == true;
        var text = !muted && pairingState.Peer is { } peer ? SyncOutbox.Hash(peer) : "-";
        if (!muted)
        {
            if (DpsWords?.Invoke() is { Length: > 0 } dps) text += $" {DpsWord}={dps}";
            foreach (var (name, value) in OwnStates())
            {
                // One that doesn't fit is left out: the line must stay a tell.
                if (value.Contains(' ') || text.Length + name.Length + value.Length + 2 > MostInLine) continue;
                text += $" {name}={value}";
            }
        }
        if (text == lastState) return;
        lastState = text;
        nextState = now + 250;
        listener.SendBody($"s {text}", "s");
    }

    private void TakeState(PartnerIdentity sender, Member m, string[] words)
    {
        if (words.Length < 2) return;
        m.StateWith = words[1] == "-" ? null : words[1];
        m.StateKnown = true;
        var state = new Dictionary<string, string>(StringComparer.Ordinal);
        string? dps = null;
        foreach (var word in words.Skip(2))
        {
            var eq = word.IndexOf('=');
            if (eq <= 0) continue;
            if (word[..eq] == DpsWord) dps = word[(eq + 1)..];
            else state[word[..eq]] = word[(eq + 1)..];
        }
        m.State = state;
        MemberDpsState?.Invoke(sender, dps);
    }

    /// The stages told what this member's state is now, by difference; what was told of another character, or of them
    /// with someone else, is ended first. What the picked member does with this player isn't told this way: their
    /// events run the partner's handlers.
    private void Tell(PartnerIdentity who, Member m)
    {
        if (!groupNow || !m.StateKnown || m.Actor == 0)
        {
            Untell(m);
            return;
        }
        var mine = LocalHash;
        var withMe = m.StateWith != null && m.StateWith == mine;
        var picked = pairingState.Peer is { } peer && peer.Equals(who);
        if (picked && withMe)
        {
            m.Away = false;
            Untell(m);
            return;
        }
        if (picked && !m.Away)
        {
            m.Away = true;
            PartnerAway?.Invoke();
        }
        var with = m.StateWith == null ? 0 : withMe ? localNow : ActorOfHash(m.StateWith);
        if (m.Told != 0 && (m.Told != m.Actor || m.ToldWith != with)) Untell(m);
        (m.Told, m.ToldWith) = (m.Actor, with);
        foreach (var name in m.ToldState.Keys.Where(name => !m.State.ContainsKey(name)).ToList())
        {
            m.ToldState.Remove(name);
            DispatchState(m.Actor, with, name, null);
        }
        foreach (var (name, value) in m.State)
        {
            if (m.ToldState.TryGetValue(name, out var told) && told == value) continue;
            m.ToldState[name] = value;
            DispatchState(m.Actor, with, name, value);
        }
    }

    private void Untell(Member m)
    {
        if (m.Told == 0) return;
        foreach (var name in m.ToldState.Keys) DispatchState(m.Told, m.ToldWith, name, null);
        m.ToldState.Clear();
        (m.Told, m.ToldWith) = (0, 0);
    }

    private nint ActorOfHash(string hash) => MemberOfHash(hash) is { } who ? ActorOf(who) : 0;

    /// The member a hash names, null for nobody known.
    public PartnerIdentity? MemberOfHash(string hash)
    {
        foreach (var who in members.Keys)
            if (SyncOutbox.Hash(who) == hash) return who;
        return null;
    }

    // ---------------------------------------------------------------- receiving

    /// One numbered line of a member's profile; true with everything in it once the last one of a set is here.
    private static bool Gather(Member m, string[] words, out Dictionary<string, string> values)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        var slash = words.Length > 1 ? words[1].IndexOf('/') : -1;
        if (slash < 1 || !int.TryParse(words[1][..slash], out var number) || !int.TryParse(words[1][(slash + 1)..], out var of) ||
            of is < 1 or > MostLines || number < 1 || number > of) return false;
        // The first line starts a set over: a half-received one before it is out of date.
        if (number == 1 || m.Gathered.Length != of) m.Gathered = new string[]?[of];
        m.Gathered[number - 1] = words[2..];
        if (Array.Exists(m.Gathered, part => part == null)) return false;
        foreach (var word in m.Gathered.SelectMany(part => part!))
        {
            var eq = word.IndexOf('=');
            if (eq > 0) values[word[..eq]] = word[(eq + 1)..];
        }
        m.Gathered = [];
        return true;
    }

    private void OnLine(PartnerIdentity sender, string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;
        if (pairingState.Find(sender) is not { } who) return;
        if (!members.TryGetValue(who, out var m)) members[who] = m = new Member();
        if (words[0] == "p")
        {
            if (!Gather(m, words, out var values)) return;
            m.Values = values;
            if (m.Actor != 0) Apply(m);
            return;
        }
        if (words[0] == "s")
        {
            TakeState(who, m, words);
            return;
        }
        if (words[0] != "e" || words.Length < 2) return;
        // "@hash": who the sender is with in it; none: this player.
        var to = words[1].StartsWith('@') ? words[1][1..] : null;
        var at = to == null ? 1 : 2;
        if (words.Length <= at) return;
        var verb = words[at];
        var args = words[(at + 1)..];
        if (verb is not ("start" or "end") && Muted?.Invoke() == true) return;

        if (to != null && to != LocalHash)
        {
            // Between two others: theirs to do, this screen's to draw.
            if (MemberOfHash(to) is not { } named || named.Equals(who)) return;
            if (verb is "start" or "end") MemberDps?.Invoke(who, named, verb, args);
            else if (m.Actor != 0 && ActorOf(named) is var other && other != 0) Dispatch(m.Actor, other, verb, args);
            return;
        }

        var picked = !pairingState.IsGroup || (pairingState.Peer is { } peer && peer.Equals(who));
        if (!picked && !FromAnyMember.Contains(verb))
        {
            // From a member this player hasn't picked: drawn as a pair's is, nothing of the partner's touched.
            if (m.Actor != 0 && localNow != 0) Dispatch(m.Actor, localNow, verb, args);
            return;
        }
        if (!events.TryGetValue(verb, out var handlers)) return;
        (From, FromActor) = (who, m.Actor);
        try
        {
            foreach (var handler in handlers)
            {
                try
                {
                    handler(args);
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning($"[body] event {verb}: {ex.Message}");
                }
            }
        }
        finally
        {
            (From, FromActor) = (null, 0);
        }
    }

    /// Numbers as they go on the wire: invariant, at most 3 decimals, as other pairing lines write offsets.
    public static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static bool TryNumber(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
}
