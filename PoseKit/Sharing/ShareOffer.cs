namespace PoseKit.Sharing;

using System;
using System.Globalization;
using System.Text;

/// <summary>
/// A mod offered to the partner, as the <c>posekitshare</c> line carries it:
/// <c>&lt;id&gt; &lt;sha256|-&gt; &lt;size&gt; &lt;modDirectoryHash&gt; &lt;link|-&gt; &lt;author|-&gt; &lt;mod name&gt;</c>.
/// The SHA-256 and author are base64url; the name goes last as free text, like other lines. A "-" checksum with size 0
/// is a link-only offer: no file will follow (the mod was too large, or the sharer declined a direct connection).
/// </summary>
public sealed record ShareOffer(string Id, byte[]? Sha256, long Size, string ModDirectoryHash, string? Link, string? Author, string ModName)
{
    public bool LinkOnly => Sha256 == null;

    public string Format()
    {
        var sha = Sha256 == null ? "-" : ShareIds.Base64UrlEncode(Sha256);
        var author = string.IsNullOrWhiteSpace(Author) ? "-" : ShareIds.Base64UrlEncode(Encoding.UTF8.GetBytes(Truncate(Author.Trim(), 40)));
        return $"{Id} {sha} {Size.ToString(CultureInfo.InvariantCulture)} {ModDirectoryHash} {Link ?? "-"} {author} {Truncate(ModName, 80)}";
    }

    /// Null for anything malformed.
    public static ShareOffer? Parse(string text)
    {
        var parts = text.Trim().Split(' ', 7, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 7 || !ShareIds.IsValid(parts[0])) return null;
        if (!long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size)) return null;

        byte[]? sha = null;
        if (parts[1] != "-")
        {
            try { sha = ShareIds.Base64UrlDecode(parts[1]); }
            catch (FormatException) { return null; }
            // The size is shown before Download and reserved on disk after it, so nothing past the packer's cap is believed.
            if (sha.Length != 32 || size <= 0 || size > ModPacker.MaxBytes) return null;
        }

        string? link = null;
        if (parts[4] != "-")
        {
            // A link is only ever opened after the player clicks it, and only an http(s) one.
            if (!ModLinks.TryNormalize(parts[4], out var normalized, out _)) return null;
            link = normalized;
        }

        string? author = null;
        if (parts[5] != "-")
        {
            try { author = Truncate(Encoding.UTF8.GetString(ShareIds.Base64UrlDecode(parts[5])), 40); }
            catch (FormatException) { return null; }
        }

        var name = Truncate(parts[6].Trim(), 80);
        return name.Length == 0 ? null : new ShareOffer(parts[0], sha, size, parts[3], link, author, name);
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}

/// How a share ended, as the <c>posekitshareanswer</c> line carries it. Either side may send one.
public enum ShareAnswer
{
    Declined = 2,
    Installed = 3,
    Failed = 4,
    NotAccepting = 5,
    Cancelled = 6,
    ConnectFailed = 7,
}
