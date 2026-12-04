namespace PoseKit.Sharing;

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

/// <summary>
/// Where to get a mod, for the share offer and the link fallback. A link the player saved for the mod wins. Otherwise
/// the first of: meta.json's Website when it is an http(s) URL, a store page named in its Description (Ko-fi shop item,
/// Patreon post, Gumroad product, XIV Mod Archive page), then a Discord invite. Authors fill these in unevenly (of one
/// player's 24 animation mods, 14 had none), which is why a saved link exists.
/// </summary>
public static partial class ModLinks
{
    /// Longer links are dropped from the offer line, which has to fit a tell.
    public const int MaxLength = 200;

    public static string? Saved(Configuration configuration, string modDirectory) =>
        configuration.ModDownloadLinks.TryGetValue(modDirectory, out var link) ? link : null;

    /// The saved link, then the best one in the mod's meta.json.
    public static string? Best(Configuration configuration, string? modRoot, string modDirectory)
    {
        if (Saved(configuration, modDirectory) is { } saved) return saved;
        if (modRoot == null) return null;
        var meta = ReadMeta(Path.Combine(modRoot, modDirectory, "meta.json"));
        return meta == null ? null : FromMetaFields(meta.Value.Website, meta.Value.Description);
    }

    /// Name and author as meta.json states them, for the offer. Null when the file can't be read.
    public static (string? Name, string? Author, string? Website, string? Description)? ReadMeta(string metaPath)
    {
        try
        {
            using var stream = File.OpenRead(metaPath);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = document.RootElement;
            return (Text(root, "Name"), Text(root, "Author"), Text(root, "Website"), Text(root, "Description"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Plugin.Log.Debug($"[PoseKit] Couldn't read {metaPath}: {ex.Message}");
            return null;
        }
    }

    /// The first usable link from meta.json's Website and Description fields.
    public static string? FromMetaFields(string? website, string? description)
    {
        if (TryNormalize(website ?? "", out var site, out _)) return site;
        // Some authors put several links in Website ("https://a // https://b"); take the first.
        if (website != null && UrlPattern().Match(website) is { Success: true } first && TryNormalize(first.Value, out var firstSite, out _))
            return firstSite;
        if (string.IsNullOrWhiteSpace(description)) return null;

        var urls = UrlPattern().Matches(description).Select(m => m.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'', '"')).ToList();
        foreach (var url in urls)
            if (StorePattern().IsMatch(url) && TryNormalize(url, out var store, out _)) return store;
        foreach (var url in urls)
            if (DiscordPattern().IsMatch(url) && TryNormalize(url, out var invite, out _)) return invite;
        return null;
    }

    /// Why a mod looks like it isn't free to pass on: its description asks not to share or reupload it, or its link is
    /// a shop or membership page. Null when nothing suggests it. Only a hint; the sharer decides. Words like "paid" or a
    /// Ko-fi profile in the description aren't used: they appear in license terms and tip-jar links of free mods.
    public static string? PaidHint(string? link, string? website, string? description)
    {
        if (!string.IsNullOrWhiteSpace(description) && NoRedistributionPattern().Match(description) is { Success: true } rule)
            return $"Its description says \"{rule.Value}\".";
        foreach (var url in new[] { link, website })
            if (url != null && ShopPattern().Match(url.Trim()) is { Success: true } shop)
                return $"It comes from a shop or membership page ({shop.Groups[1].Value.Split('/')[0].ToLowerInvariant()}), so it may be paid.";
        return null;
    }

    /// Accepts an absolute http or https URL of at most MaxLength characters, without spaces.
    public static bool TryNormalize(string text, out string url, out string? error)
    {
        url = "";
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            error = "Enter a link.";
            return false;
        }
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host) || trimmed.Any(char.IsWhiteSpace))
        {
            error = "That isn't a web link (it should start with https://).";
            return false;
        }
        if (uri.AbsoluteUri.Length > MaxLength)
        {
            error = $"That link is longer than {MaxLength} characters.";
            return false;
        }
        url = uri.AbsoluteUri;
        error = null;
        return true;
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"https?://[^\s<>""'()\[\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"^https?://(www\.)?(ko-fi\.com/s/|patreon\.com/posts/|[a-z0-9-]+\.gumroad\.com/l/|gumroad\.com/l/|xivmodarchive\.com/modid/)", RegexOptions.IgnoreCase)]
    private static partial Regex StorePattern();

    /// Shop items and membership pages; a plain Ko-fi profile is left out, since many free authors use it as a tip jar.
    [GeneratedRegex(@"^https?://(?:www\.)?((?:[a-z0-9-]+\.)?patreon\.com|ko-fi\.com/(?:s/|[^/\s]+/shop)|(?:[a-z0-9-]+\.)?gumroad\.com|payhip\.com|subscribestar\.\w+|[a-z0-9-]+\.fanbox\.cc|(?:[a-z0-9-]+\.)?booth\.pm)", RegexOptions.IgnoreCase)]
    private static partial Regex ShopPattern();

    [GeneratedRegex(@"\b(do\s*n[o']?t|don't|dont|never|not\s+to)\s+(re-?distribut\w*|re-?upload\w*|re-?post\w*|re-?shar\w*|shar(e|ing))\b", RegexOptions.IgnoreCase)]
    private static partial Regex NoRedistributionPattern();

    [GeneratedRegex(@"^https?://(www\.)?(discord\.gg/|discord\.com/invite/)", RegexOptions.IgnoreCase)]
    private static partial Regex DiscordPattern();
}
