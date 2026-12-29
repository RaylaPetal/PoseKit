namespace PoseKit.Pairing;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using PoseKit.Sync;

/// <summary>One outbox event: a protocol line (without its leading "posekit") for the character whose
/// <see cref="SyncOutbox.Hash(PartnerIdentity)"/> is <paramref name="Target"/>, or for every member of the group whose id hashes to it, numbered within the
/// sender's session.</summary>
public sealed record OutboxEvent(string Target, int Seq, string Line);

/// <summary>A parsed <c>PoseKitMx</c> tag: the sender's session token and its most recent events, oldest first.</summary>
public sealed record OutboxTag(string Token, IReadOnlyList<OutboxEvent> Events);

/// <summary>
/// The sync transport, after Cummy's: pairing lines carried in a SimpleHeels tag (<c>PoseKitMx</c>) that sync services
/// (Lightless, Mare) deliver to synced players, instead of a tell. Like <c>P1|k3f9q2ab|a1b2c3d4:42:queue Sit 3</c>:
/// version, session token, then up to <see cref="MaxEvents"/> events of target hash, sequence number and line, with
/// <c>\</c>, <c>;</c> and <c>|</c> escaped. Publishing the tag, even empty, tells other clients this one reads outboxes.
/// Incoming events go to <see cref="PairingListener.Handle"/> with the character carrying the tag as the sender, the same
/// path as tells. Anyone synced with the sender can read the tag. Framework thread.
/// </summary>
public sealed class SyncOutbox : IDisposable
{
    public const string Key = "PoseKitMx";
    public const string Prefix = "P1";
    public const int MaxEvents = 8;
    /// A couple-preset relay is about 250–350 characters. SimpleHeels puts no limit on a tag; this keeps each sync update
    /// small, and a line that can't fit goes as a tell.
    public const int MaxLength = 600;
    private const string LinePrefix = "posekit";
    private const int HashLength = 8;
    private const int TokenLength = 8;
    private const string TokenAlphabet = "abcdefghijklmnopqrstuvwxyz234567";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

    private readonly Configuration configuration;
    private readonly SimpleHeelsTags tags;
    private readonly Action<PartnerIdentity, string> received;
    private readonly PairingState pairing;

    private string token = NewToken();
    private int seq;
    private readonly List<OutboxEvent> events = new();
    private string? written;

    /// Per sender (Name@World): the token and highest sequence number seen. Memory only; dropped when they unload.
    private readonly Dictionary<string, (string Token, int Seq)> seen = new(StringComparer.OrdinalIgnoreCase);
    private DateTime nextPoll = DateTime.MinValue;

    /// <param name="received">Called with (sender, full protocol line) for each new event addressed to this player.</param>
    public SyncOutbox(Configuration configuration, SimpleHeelsTags tags, PairingState pairing, Action<PartnerIdentity, string> received)
    {
        this.pairing = pairing;
        this.configuration = configuration;
        this.tags = tags;
        this.received = received;
        tags.BecameAvailable += Republish;
        Plugin.ClientState.Login += OnLogin;
        Plugin.ClientState.Logout += OnLogout;
        Plugin.Framework.Update += OnUpdate;
        if (Plugin.ClientState.IsLoggedIn) Plugin.Framework.RunOnTick(Publish, TimeSpan.FromSeconds(3)); // plugin reload
    }

    public void Dispose()
    {
        tags.BecameAvailable -= Republish;
        Plugin.ClientState.Login -= OnLogin;
        Plugin.ClientState.Logout -= OnLogout;
        Plugin.Framework.Update -= OnUpdate;
        Remove();
    }

    /// Whether this client's outbox is on the local character now.
    public bool IsPublished => written != null;

    // ---- format -----------------------------------------------------------------------------------------------------

    /// The first 8 hex digits of SHA-256 of the lower-cased Name@World: names a target without spelling it out.
    public static string Hash(PartnerIdentity identity)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(identity.TellAddress.ToLowerInvariant()));
        return Convert.ToHexString(bytes, 0, HashLength / 2).ToLowerInvariant();
    }

    /// A group's address: the same 8 hex digits, of its id. Only its members know the id.
    public static string Hash(string groupId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(groupId.ToLowerInvariant()));
        return Convert.ToHexString(bytes, 0, HashLength / 2).ToLowerInvariant();
    }

    /// The tag value, dropping the oldest events until it fits <see cref="MaxLength"/>.
    public static string Format(string token, IReadOnlyList<OutboxEvent> events)
    {
        var kept = events.Skip(Math.Max(0, events.Count - MaxEvents)).ToList();
        while (true)
        {
            var text = $"{Prefix}|{token}|{string.Join(';', kept.Select(e => $"{e.Target}:{e.Seq.ToString(CultureInfo.InvariantCulture)}:{Escape(e.Line)}"))}";
            if (text.Length <= MaxLength || kept.Count == 0) return text;
            kept.RemoveAt(0);
        }
    }

    /// Null for anything that isn't a well-formed outbox of this version.
    public static OutboxTag? Parse(string? text)
    {
        if (text is null || text.Length > MaxLength) return null;
        var parts = SplitUnescaped(text, '|');
        if (parts.Count != 3 || parts[0] != Prefix || !IsToken(parts[1])) return null;
        var list = new List<OutboxEvent>();
        if (parts[2].Length > 0)
        {
            foreach (var raw in SplitUnescaped(parts[2], ';'))
            {
                var fields = raw.Split(':', 3);
                if (fields.Length != 3 || !IsHash(fields[0])
                    || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0
                    || Unescape(fields[2]) is not { Length: > 0 } line) return null;
                list.Add(new OutboxEvent(fields[0], n, line));
            }
        }
        if (list.Count > MaxEvents) return null;
        return new OutboxTag(parts[1], list);
    }

    private static string Escape(string line) =>
        line.Replace("\\", "\\\\").Replace(";", "\\;").Replace("|", "\\|");

    /// Null when a backslash escapes anything but <c>\</c>, <c>;</c> or <c>|</c>, or ends the text.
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

    /// Splits on <paramref name="separator"/> where it isn't escaped, leaving escapes in the parts.
    private static List<string> SplitUnescaped(string text, char separator)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\') i++;
            else if (text[i] == separator)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }
        parts.Add(text[start..]);
        return parts;
    }

    private static bool IsToken(string s) => s.Length == TokenLength && s.All(c => TokenAlphabet.Contains(c));

    private static bool IsHash(string s) => s.Length == HashLength && s.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static string NewToken()
    {
        Span<byte> bytes = stackalloc byte[TokenLength];
        RandomNumberGenerator.Fill(bytes);
        var chars = new char[TokenLength];
        for (var i = 0; i < TokenLength; i++) chars[i] = TokenAlphabet[bytes[i] % TokenAlphabet.Length];
        return new string(chars);
    }

    // ---- sending ----------------------------------------------------------------------------------------------------

    /// Whether a line to <paramref name="target"/> can go through the outbox now: the setting is on, this outbox is
    /// published, and they are loaded and publish an outbox of this version.
    public bool CanReach(PartnerIdentity target) =>
        configuration.SyncTransport && IsPublished && FindPlayer(target) is { } pc && Parse(tags.Read(pc.ObjectIndex, Key)) is not null;

    /// Puts a protocol line in the outbox for <paramref name="target"/>. False when the outbox can't reach them or the
    /// line can't fit on its own; the caller sends a tell instead.
    public bool TrySend(PartnerIdentity target, string protocolLine)
    {
        if (!protocolLine.StartsWith(LinePrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var line = protocolLine[LinePrefix.Length..];
        if (line.Length == 0 || !CanReach(target)) return false;
        if (!Add(Hash(target), line)) return false;
        Plugin.Log.Debug($"[PoseKit] Outbox to {target}: #{seq} {protocolLine}");
        return true;
    }

    /// Puts a protocol line in the outbox for every member of the group, as one event. False when this outbox isn't
    /// published or the line can't fit; the caller sends tells instead. Which members it reaches is <see cref="CanReach"/>.
    public bool TrySendGroup(string groupId, string protocolLine)
    {
        if (!protocolLine.StartsWith(LinePrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var line = protocolLine[LinePrefix.Length..];
        if (line.Length == 0 || !configuration.SyncTransport || !IsPublished) return false;
        if (!Add(Hash(groupId), line)) return false;
        Plugin.Log.Debug($"[PoseKit] Outbox to the group: #{seq} {protocolLine}");
        return true;
    }

    private bool Add(string target, string line)
    {
        var added = new OutboxEvent(target, seq + 1, line);
        // Alone it must fit, or Format would drop it and nobody would ever see it.
        if (Format(token, [added]).Length > MaxLength) return false;
        events.Add(added);
        if (!Write())
        {
            // Not published: the caller sends a tell, so the event must not go out later too.
            events.Remove(added);
            return false;
        }
        seq++;
        if (events.Count > MaxEvents) events.RemoveAt(0);
        return true;
    }

    // ---- publishing -------------------------------------------------------------------------------------------------

    /// The sync transport setting changed: publish or remove the outbox.
    public void SettingChanged()
    {
        if (configuration.SyncTransport) Publish();
        else Remove();
    }

    private void OnLogin()
    {
        // A fresh session: receivers take a new baseline rather than comparing with the old numbers.
        token = NewToken();
        seq = 0;
        events.Clear();
        Remove();
        // The local character isn't always ready on the login event itself.
        Plugin.Framework.RunOnTick(Publish, TimeSpan.FromSeconds(3));
    }

    private void OnLogout(int type, int code)
    {
        Remove();
        seen.Clear();
    }

    private void Republish()
    {
        written = null;
        Publish();
    }

    private void Publish()
    {
        if (!configuration.SyncTransport || !Plugin.ClientState.IsLoggedIn || Plugin.ObjectTable.LocalPlayer is null) return;
        Write();
    }

    private bool Write()
    {
        var value = Format(token, events);
        if (value == written) return true;
        if (!tags.Write(Key, value)) return false;
        written = value;
        return true;
    }

    private void Remove()
    {
        if (written == null) return;
        tags.Write(Key, null);
        written = null;
    }

    // ---- receiving --------------------------------------------------------------------------------------------------

    /// Reads every loaded player's outbox (not only the partner's, so the baseline is taken before anyone can act) and
    /// hands on the new events addressed to the local player or to their group.
    private void OnUpdate(IFramework framework)
    {
        if (DateTime.UtcNow < nextPoll) return;
        nextPoll = DateTime.UtcNow + PollInterval;
        if (!configuration.SyncTransport || !tags.IsAvailable || Plugin.ObjectTable.LocalPlayer is not { } me)
        {
            seen.Clear();
            return;
        }
        if (!IsPublished) Publish();
        var myHash = Hash(PartnerIdentity.FromCharacter(me));
        var groupHash = pairing.GroupId is { } groupId ? Hash(groupId) : null;
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
            var sender = PartnerIdentity.FromCharacter(pc);
            if (sender.Name.Length == 0 || sender.World.Length == 0) continue;
            if (Parse(tags.Read(pc.ObjectIndex, Key)) is not { } tag) continue;
            var key = sender.TellAddress;
            present.Add(key);
            // A group's events only from its members: the id's hash alone proves nothing.
            Take(key, sender, tag, myHash, groupHash != null && pairing.IsMember(sender) ? groupHash : null);
        }
        foreach (var gone in seen.Keys.Where(k => !present.Contains(k)).ToList())
            seen.Remove(gone);
    }

    /// The replay rule for one sender's outbox: on first sight or a new token only the baseline is recorded; afterwards
    /// each event above the last seen number that is addressed to <paramref name="myHash"/>, or to
    /// <paramref name="groupHash"/> (the group this player is in, given only for a sender who is a member), is handed on
    /// once, in order. Returns how many were.
    internal int Take(string key, PartnerIdentity sender, OutboxTag tag, string myHash, string? groupHash = null)
    {
        var top = tag.Events.Count == 0 ? 0 : tag.Events.Max(e => e.Seq);
        if (!seen.TryGetValue(key, out var last) || last.Token != tag.Token)
        {
            seen[key] = (tag.Token, top);
            return 0;
        }
        if (top <= last.Seq) return 0;
        seen[key] = (tag.Token, top);
        var handled = 0;
        foreach (var e in tag.Events.Where(e => e.Seq > last.Seq && (e.Target == myHash || (groupHash != null && e.Target == groupHash))).OrderBy(e => e.Seq))
        {
            handled++;
            try
            {
                received(sender, LinePrefix + e.Line);
            }
            catch (Exception ex)
            {
                Plugin.Log.Error(ex, $"[PoseKit] Failed to handle an outbox line from {key}.");
            }
        }
        return handled;
    }

    private static IPlayerCharacter? FindPlayer(PartnerIdentity identity)
    {
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IPlayerCharacter pc || pc.GameObjectId == Plugin.ObjectTable.LocalPlayer?.GameObjectId) continue;
            var other = PartnerIdentity.FromCharacter(pc);
            if (identity.Matches(other.Name, other.World)) return pc;
        }
        return null;
    }
}
