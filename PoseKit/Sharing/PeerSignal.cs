namespace PoseKit.Sharing;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;

/// Which end of a share a client is. Roles are fixed so the hole punch never has both sides dialling.
public enum PeerRole
{
    /// Has the mod; dials the partner's candidates.
    Sharer,
    /// Wants the mod; listens and punches toward the sharer's candidates.
    Partner,
}

/// Where a candidate address came from, which is all the other side needs to know about it.
public enum CandidateKind
{
    /// An address of a local interface (LAN IPv4 or global IPv6).
    Host,
    /// The public address a STUN server saw.
    Stun,
    /// A router port mapping made over UPnP or NAT-PMP.
    Upnp,
}

public readonly record struct PeerCandidate(CandidateKind Kind, IPEndPoint EndPoint);

/// <summary>
/// The compact connection line each side sends once: <c>&lt;shareId&gt; &lt;s|p&gt; &lt;point&gt; &lt;cand&gt;,&lt;cand&gt;…</c>, after
/// the <c>posekitsharec</c> keyword. A candidate is a kind letter (h, s, u) then <c>ip:port</c>, IPv6 in brackets. The point
/// is the 64-byte ECDH public point in base64url. Lines stay under 300 characters, so one tell or one outbox event.
/// </summary>
public sealed record PeerSignal(string ShareId, PeerRole Role, byte[] PublicPoint, IReadOnlyList<PeerCandidate> Candidates)
{
    public const int MaxCandidates = 6;

    /// What follows the keyword may use this much; with the keyword the line stays under 300 characters, well inside a
    /// tell and the outbox's 600-character budget. IPv6 candidates are long, so six of them wouldn't fit.
    public const int MaxLength = 280;

    /// Candidates are kept in the given order (put the likeliest first) until the next would overflow MaxLength.
    public string Format()
    {
        var head = $"{ShareId} {(Role == PeerRole.Sharer ? 's' : 'p')} {ShareIds.Base64UrlEncode(PublicPoint)} ";
        var candidates = new List<string>();
        var length = head.Length;
        foreach (var candidate in Candidates.Take(MaxCandidates))
        {
            var text = FormatCandidate(candidate);
            var added = text.Length + (candidates.Count > 0 ? 1 : 0);
            if (length + added > MaxLength) break;
            candidates.Add(text);
            length += added;
        }
        return head + string.Join(',', candidates);
    }

    /// Null for anything malformed; a line from a newer version with more fields still parses.
    public static PeerSignal? Parse(string text)
    {
        var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4) return null;
        if (!ShareIds.IsValid(parts[0])) return null;
        PeerRole role;
        if (parts[1] == "s") role = PeerRole.Sharer;
        else if (parts[1] == "p") role = PeerRole.Partner;
        else return null;

        byte[] point;
        try { point = ShareIds.Base64UrlDecode(parts[2]); }
        catch (FormatException) { return null; }
        if (point.Length != PeerKey.PublicPointBytes) return null;

        var candidates = new List<PeerCandidate>();
        foreach (var token in parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (candidates.Count == MaxCandidates) break;
            if (ParseCandidate(token) is { } candidate) candidates.Add(candidate);
        }
        return candidates.Count == 0 ? null : new PeerSignal(parts[0], role, point, candidates);
    }

    private static string FormatCandidate(PeerCandidate candidate)
    {
        var kind = candidate.Kind switch { CandidateKind.Stun => 's', CandidateKind.Upnp => 'u', _ => 'h' };
        var address = candidate.EndPoint.Address;
        var host = address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
        return $"{kind}{host}:{candidate.EndPoint.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    private static PeerCandidate? ParseCandidate(string token)
    {
        if (token.Length < 4) return null;
        CandidateKind kind;
        switch (token[0])
        {
            case 'h': kind = CandidateKind.Host; break;
            case 's': kind = CandidateKind.Stun; break;
            case 'u': kind = CandidateKind.Upnp; break;
            default: return null;
        }
        if (!IPEndPoint.TryParse(token[1..], out var endPoint) || endPoint.Port == 0) return null;
        // Only unicast addresses can be dialled; anything else is a malformed or hostile line.
        var address = endPoint.Address;
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
            || address.IsIPv6Multicast || address.IsIPv4MappedToIPv6) return null;
        if (address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes()[0] >= 224) return null;
        return new PeerCandidate(kind, endPoint);
    }
}

/// Share ids: 16 random bytes in base64url (22 characters), and the base64url helpers the share lines use.
public static class ShareIds
{
    public static string New() => Base64UrlEncode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    public static bool IsValid(string id) =>
        id.Length == 22 && id.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    public static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded + new string('=', (4 - padded.Length % 4) % 4));
    }
}
