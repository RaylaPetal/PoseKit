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

    /// Sends one event to the partner, if paired. Arguments mustn't hold spaces.
    public void SendEvent(string verb, params string[] args)
    {
        if (!pairingState.Active || Muted?.Invoke() == true) return;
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
