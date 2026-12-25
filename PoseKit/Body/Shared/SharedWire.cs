using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PoseKit.Body.Shared;

/// <summary>What a sharing player's <c>PoseKitSeen</c> tag says: who they are with (a name hash, or none), what lasts
/// about their body just now, and their latest moments, numbered.</summary>
public sealed record SeenTag(string Token, string? With, IReadOnlyDictionary<string, string> State, IReadOnlyList<(int Seq, string Line)> Events);

/// <summary>
/// The two public tags of body sharing (seen-by-others), pure. <c>PoseKitSeen</c> is
/// <c>S1|&lt;token&gt;|&lt;with hash or -&gt;|&lt;key=value …&gt;|&lt;seq&gt;:&lt;event&gt;;…</c>: the state is whole every time, so a reader
/// who arrives mid-scene has it, and the events are only the last few moments. <c>PoseKitBody</c> is
/// <c>B1|&lt;rev&gt;|&lt;key=value …&gt;</c>, the body profile as a partner gets it. Anyone synced with the sharer can read both,
/// so both are parsed with hard limits and nothing in them is trusted for who it is from: that is the character
/// carrying the tag.
/// </summary>
public static class SharedWire
{
    public const string SeenKey = "PoseKitSeen", BodyKey = "PoseKitBody";
    public const string SeenPrefix = "S1", BodyPrefix = "B1";
    public const int SeenMost = 1400, BodyMost = 2600, EventsMost = 12, StateMost = 24, EventMost = 120;
    private const int TokenLength = 8, HashLength = 8;

    public static string FormatSeen(string token, string? with, IEnumerable<KeyValuePair<string, string>> state, IReadOnlyList<(int Seq, string Line)> events)
    {
        var words = string.Join(' ', state.Where(kv => Plain(kv.Key) && Plain(kv.Value)).Take(StateMost).Select(kv => $"{kv.Key}={kv.Value}"));
        var kept = events.Where(e => e.Line.Length is > 0 and <= EventMost).Skip(Math.Max(0, events.Count - EventsMost)).ToList();
        while (true)
        {
            var text = $"{SeenPrefix}|{token}|{with ?? "-"}|{words}|{string.Join(';', kept.Select(e => $"{e.Seq.ToString(CultureInfo.InvariantCulture)}:{Escape(e.Line)}"))}";
            if (text.Length <= SeenMost) return text;
            if (kept.Count > 0)
            {
                kept.RemoveAt(0);
                continue;
            }
            // Still too long with no events: the state's last word goes, rather than a tag every reader would refuse.
            var cut = words.LastIndexOf(' ');
            words = cut < 0 ? "" : words[..cut];
            if (words.Length == 0) return $"{SeenPrefix}|{token}|{with ?? "-"}||";
        }
    }

    /// Null for anything that isn't a well-formed tag of this version.
    public static SeenTag? ParseSeen(string? text)
    {
        if (text is null || text.Length > SeenMost) return null;
        var parts = SplitUnescaped(text, '|');
        if (parts.Count != 5 || parts[0] != SeenPrefix || !IsToken(parts[1])) return null;
        var with = parts[2] == "-" ? null : parts[2];
        if (with != null && !IsHash(with)) return null;
        if (Words(parts[3], StateMost) is not { } state) return null;
        var events = new List<(int, string)>();
        if (parts[4].Length > 0)
            foreach (var raw in SplitUnescaped(parts[4], ';'))
            {
                var colon = raw.IndexOf(':');
                if (colon < 1 || !int.TryParse(raw[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var seq) || seq <= 0) return null;
                if (Unescape(raw[(colon + 1)..]) is not { Length: > 0 and <= EventMost } line) return null;
                events.Add((seq, line));
            }
        return events.Count > EventsMost ? null : new SeenTag(parts[1], with, state, events);
    }

    public static string FormatBody(int rev, string words) => $"{BodyPrefix}|{rev.ToString(CultureInfo.InvariantCulture)}|{words.Replace('|', ' ')}";

    /// The profile's values by key and its revision; null when it isn't one.
    public static (int Rev, Dictionary<string, string> Values)? ParseBody(string? text)
    {
        if (text is null || text.Length > BodyMost) return null;
        var parts = text.Split('|');
        if (parts.Length != 3 || parts[0] != BodyPrefix || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var rev)) return null;
        return Words(parts[2], 64) is { } values ? (rev, values) : null;
    }

    /// The events of a tag that are new since the last one read from that sharer: none on first sight or a new token
    /// (only the place is noted), so nothing from before is replayed.
    public static List<string> NewEvents(SeenTag tag, ref (string Token, int Seq)? last)
    {
        var top = tag.Events.Count == 0 ? 0 : tag.Events.Max(e => e.Seq);
        var fresh = new List<string>();
        if (last is { } l && l.Token == tag.Token)
        {
            foreach (var e in tag.Events.Where(e => e.Seq > l.Seq).OrderBy(e => e.Seq)) fresh.Add(e.Line);
            top = Math.Max(top, l.Seq);
        }
        last = (tag.Token, top);
        return fresh;
    }

    /// Two sharers are a pair only when each names the other.
    public static bool Paired(string hashA, SeenTag a, string hashB, SeenTag b) => a.With == hashB && b.With == hashA && hashA != hashB;

    private static Dictionary<string, string>? Words(string text, int most)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = word.IndexOf('=');
            if (eq < 1 || values.Count >= most) return null;
            values[word[..eq]] = word[(eq + 1)..];
        }
        return values;
    }

    private static bool Plain(string s) => s.Length > 0 && !s.Any(c => c is ' ' or '|' or ';' or '\\' || char.IsControl(c));

    private static bool IsToken(string s) => s.Length == TokenLength && s.All(c => c is (>= 'a' and <= 'z') or (>= '2' and <= '7'));

    private static bool IsHash(string s) => s.Length == HashLength && s.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static string Escape(string line) => line.Replace("\\", "\\\\").Replace(";", "\\;").Replace("|", "\\|");

    private static string? Unescape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\')
            {
                sb.Append(text[i]);
                continue;
            }
            if (++i >= text.Length || text[i] is not ('\\' or ';' or '|')) return null;
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private static List<string> SplitUnescaped(string text, char separator)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
                continue;
            }
            if (text[i] != separator) continue;
            parts.Add(text[start..i]);
            start = i + 1;
        }
        parts.Add(text[start..]);
        return parts;
    }
}
