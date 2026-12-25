using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PoseKit.Pairing;

namespace PoseKit.Body;

/// <summary>
/// Whose settings move a body, as Slappy &amp; Grabby decides it: this player's own on their own character; the partner's
/// as sent on the partner's (a key left out of a profile they sent is the default); a partner who sent no profile at all
/// (another plugin version) gets what S&amp;G gives a pair who sent none, which differs per setting (most body features
/// off); anyone else (a Debug target) runs on this player's own settings.
/// </summary>
public enum BodyWhose
{
    Mine,
    Partner,
    PartnerSentNone,
    Anyone,
    /// A sharing player being watched (seen-by-others) whose profile has been read: their settings, as a partner's.
    Watched,
    /// A watched player whose profile hasn't been read yet: as a partner who sent none.
    WatchedSentNone,
}

/// <summary>One profile setting of each watched body (seen-by-others), kept beside a stage's single copy for the
/// partner. Written on the framework thread as profiles are read, read by the writers.</summary>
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
/// The body channel over pairing: <c>posekitbody p 1/2 key=value …</c> carries this player's body profile (only what differs
/// from the defaults), sent on pairing and whenever it changes, in as many lines as it takes; <c>posekitbody e verb args…</c> is one event. Keys and
/// verbs this version doesn't know are ignored, so later stages add their own with <see cref="AddProfileKey"/> and
/// <see cref="OnEvent"/> without breaking older builds. There is no server: lines go by PairingTransport.
/// </summary>
public sealed class BodySync : IDisposable
{
    private sealed record Key(string Name, Func<string?> Own, Action<string?> Theirs);

    private readonly PairingListener listener;
    private readonly PairingState pairingState;
    private readonly List<Key> keys = [];
    private readonly Dictionary<string, List<Action<string[]>>> events = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Action<nint, nint, string[]>>> watchedEvents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action<nint, nint, string?>>> watchedStates = new(StringComparer.Ordinal);
    private readonly List<(string Name, Action<nint, string?> Set, Action<nint> Forget)> watchedKeys = [];
    private readonly List<(string Name, Func<string?> Own)> ownStates = [];
    private readonly HashSet<nint> watchedProfiles = [];
    private string? lastSent;
    private PartnerIdentity? sentTo;

    /// A profile has come from the current partner (cleared when the pairing ends or the partner changes).
    public bool PartnerSent { get; private set; }
    private long nextCheck;
    private string? waiting;
    private string[]?[] gathered = [];

    // A tell takes 500 bytes with its address and keyword; the sync tag 600 characters for everything in it.
    private const int MostInLine = 380, MostLines = 6;

    public BodySync(PairingListener listener, PairingState pairingState)
    {
        this.listener = listener;
        this.pairingState = pairingState;
        listener.BodyLineReceived += OnLine;
    }

    public void Dispose() => listener.BodyLineReceived -= OnLine;

    /// A profile entry: <paramref name="own"/> gives this player's value (null: the default, not sent);
    /// <paramref name="theirs"/> gets the partner's on each profile they send (null: theirs is the default), and null
    /// again when the pairing ends. Key names are short, without spaces or '='.
    public void AddProfileKey(string name, Func<string?> own, Action<string?> theirs) => keys.Add(new Key(name, own, theirs));

    /// The same, and each watched body's value kept too (seen-by-others): <paramref name="parse"/> reads a value as
    /// the partner's setter does (null: the key was left out). The stage answers <see cref="BodyWhose.Watched"/> from
    /// what this returns.
    public PerBody<T> AddProfileKey<T>(string name, Func<string?> own, Action<string?> theirs, Func<string?, T> parse)
    {
        AddProfileKey(name, own, theirs);
        var per = new PerBody<T>(parse);
        watchedKeys.Add((name, per.Set, per.Forget));
        return per;
    }

    /// A key's raw value for each watched body, for a stage that puts several keys together itself.
    public void AddWatchedKey(string name, Action<nint, string?> set, Action<nint> forget) => watchedKeys.Add((name, set, forget));

    /// A watched body's event (seen-by-others): <paramref name="handler"/> gets who sent it, who they are with (0:
    /// alone) and the words. Only verbs given one are ever played for a watched body, and a handler must only draw:
    /// it never sends, never moves a character and never touches the local player or their partner.
    public void OnWatched(string verb, Action<nint, nint, string[]> handler)
    {
        if (!watchedEvents.TryGetValue(verb, out var list)) watchedEvents[verb] = list = [];
        list.Add(handler);
    }

    /// Something of this player's that lasts (a hand on oneself, a hug, a crouch level), for the shared tag's state:
    /// <paramref name="own"/> is it now (null: none), <paramref name="watched"/> gets a watched body's whenever it
    /// changes and null when it ends or they stop being watched. The same rules as <see cref="OnWatched"/>.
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
        if (actor == 0) return;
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

    /// The bodies being watched now (seen-by-others), for the stages that go through everyone they draw. Replaced
    /// whole, never changed.
    public nint[] WatchedBodies { get; private set; } = [];

    public bool IsWatched(nint actor) => actor != 0 && Array.IndexOf(WatchedBodies, actor) >= 0;

    /// The roster changed: whoever left has their profile forgotten.
    public void SetWatched(nint[] actors)
    {
        foreach (var gone in WatchedBodies)
            if (Array.IndexOf(actors, gone) < 0) SetWatchedProfile(gone, null);
        WatchedBodies = actors;
    }

    /// Whether a watched body's profile has been read.
    public bool HasWatchedProfile(nint actor) => watchedProfiles.Contains(actor);

    /// Runs <paramref name="handler"/> for each partner event with this verb, with the words after it.
    public void OnEvent(string verb, Action<string[]> handler)
    {
        if (!events.TryGetValue(verb, out var list)) events[verb] = list = [];
        list.Add(handler);
    }

    /// True while the player is with someone of this screen's own (a companion, a GPose actor) instead of the partner:
    /// no event is sent, and the partner's events, which would land on that someone, aren't taken, but for a DPS's
    /// start and end. The profile goes on as ever.
    public Func<bool>? Muted { get; set; }

    /// Every event this player's body sends, paired or not (not while <see cref="Muted"/>): what body sharing
    /// publishes for others to see.
    public event Action<string, string[]>? Sent;

    /// This player's profile as one run of <c>key=value</c> words, for the public profile tag.
    public string OwnProfileWords() =>
        string.Join(' ', keys.Select(k => k.Own() is { Length: > 0 } value ? $"{k.Name}={value}" : null).Where(w => w != null));

    /// Sends one event to the partner, if paired. Arguments mustn't hold spaces.
    public void SendEvent(string verb, params string[] args)
    {
        if (Muted?.Invoke() == true) return;
        Sent?.Invoke(verb, args);
        if (!pairingState.Active) return;
        listener.SendBody(args.Length == 0 ? $"e {verb}" : $"e {verb} {string.Join(' ', args)}");
    }

    /// This player's profile as it would be sent now, for the Debug panel.
    public string ProfileLine() => string.Join(" | ", ProfileLines());

    /// The profile split over lines that fit a tell with its address, and the sync tag: keys never split, each line
    /// numbered, so the partner reads it only once it's all there.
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

    /// Every framework tick: the profile sent to a new partner, and again once a second if it changed.
    public void Tick()
    {
        if (!pairingState.Active || pairingState.Peer is not { } peer)
        {
            if (sentTo != null)
            {
                sentTo = null;
                lastSent = null;
                PartnerSent = false;
                gathered = [];
                foreach (var key in keys) key.Theirs(null);
            }
            return;
        }
        var now = Environment.TickCount64;
        if (!peer.Equals(sentTo))
        {
            if (sentTo != null)
                foreach (var key in keys) key.Theirs(null);
            PartnerSent = false;
            gathered = [];
            sentTo = peer;
            lastSent = null;
            nextCheck = now + 2000; // Let the pairing's own lines go first.
            return;
        }
        if (now < nextCheck) return;
        nextCheck = now + 1000;
        var lines = ProfileLines();
        var text = string.Join('\n', lines);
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
        foreach (var line in lines) listener.SendBody(line);
    }

    /// One numbered line of the partner's profile; true with everything in it once the last one of a set is here.
    private bool Gather(string[] words, out Dictionary<string, string> values)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        var slash = words.Length > 1 ? words[1].IndexOf('/') : -1;
        if (slash < 1 || !int.TryParse(words[1][..slash], out var number) || !int.TryParse(words[1][(slash + 1)..], out var of) ||
            of is < 1 or > MostLines || number < 1 || number > of) return false;
        // The first line starts a set over: a half-received one before it is out of date.
        if (number == 1 || gathered.Length != of) gathered = new string[]?[of];
        gathered[number - 1] = words[2..];
        if (Array.Exists(gathered, part => part == null)) return false;
        foreach (var word in gathered.SelectMany(part => part!))
        {
            var eq = word.IndexOf('=');
            if (eq > 0) values[word[..eq]] = word[(eq + 1)..];
        }
        gathered = [];
        return true;
    }

    private void OnLine(PartnerIdentity sender, string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;
        if (words[0] == "p")
        {
            if (!Gather(words, out var values)) return;
            PartnerSent = true;
            foreach (var key in keys)
            {
                try
                {
                    key.Theirs(values.GetValueOrDefault(key.Name));
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning($"[body] profile key {key.Name}: {ex.Message}");
                }
            }
            return;
        }
        if (words[0] == "e" && words.Length >= 2 && words[1] is not ("start" or "end") && Muted?.Invoke() == true) return;
        if (words[0] == "e" && words.Length >= 2 && events.TryGetValue(words[1], out var handlers))
            foreach (var handler in handlers)
            {
                try
                {
                    handler(words[2..]);
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning($"[body] event {words[1]}: {ex.Message}");
                }
            }
    }

    /// Numbers as they go on the wire: invariant, at most 3 decimals, as other pairing lines write offsets.
    public static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static bool TryNumber(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
}
