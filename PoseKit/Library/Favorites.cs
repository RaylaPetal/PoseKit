using System.Collections.Generic;
using System.Linq;
using PoseKit.Penumbra;

namespace PoseKit.Library;

/// <summary>
/// Animations (mod options with something to play) the player starred. Both the main window and the
/// library list them in a Favorites section of their own above the mods, so one animation deep in a
/// big pack's list group is a click away however many there are.
/// </summary>
public static class Favorites
{
    /// Bumped on every change, for views that cache their order.
    public static int Version { get; private set; }

    private static string Key(PoseModInfo mod, PoseModGroup group, PoseModOption option) =>
        $"{mod.ModDirectory}|{group.Name}|{option.Name}";

    public static bool IsFavorite(Configuration configuration, PoseModInfo mod, PoseModGroup group, PoseModOption option) =>
        configuration.FavoriteOptions.Contains(Key(mod, group, option));

    public static void Toggle(Configuration configuration, PoseModInfo mod, PoseModGroup group, PoseModOption option)
    {
        var key = Key(mod, group, option);
        if (!configuration.FavoriteOptions.Remove(key)) configuration.FavoriteOptions.Add(key);
        configuration.Save();
        Version++;
    }

    private static readonly System.Text.RegularExpressions.Regex CopySuffix = new(@"\s\(\d+\)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// Penumbra installs a mod again as "Name (2)", and a star saved for "Name" would be lost with the old folder.
    /// A star whose mod isn't among the scanned ones moves to the same group and option of the scanned mod with the
    /// same folder name apart from that number.
    public static void Adopt(Configuration configuration, IReadOnlyList<PoseModInfo> mods)
    {
        if (configuration.FavoriteOptions.Count == 0) return;

        var scanned = mods.Select(mod => mod.ModDirectory).ToHashSet(System.StringComparer.Ordinal);
        var byBaseName = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var mod in mods)
        foreach (var group in mod.Groups)
        foreach (var option in group.Options.Where(LibraryIndex.Plays))
            byBaseName.TryAdd($"{CopySuffix.Replace(mod.ModDirectory, "")}|{group.Name}|{option.Name}", Key(mod, group, option));

        var changed = false;
        foreach (var key in configuration.FavoriteOptions.ToList())
        {
            // A folder name can't hold a "|", so the first one ends it.
            var bar = key.IndexOf('|');
            if (bar < 0 || scanned.Contains(key[..bar])) continue;
            if (!byBaseName.TryGetValue(CopySuffix.Replace(key[..bar], "") + key[bar..], out var now)) continue;

            configuration.FavoriteOptions.Remove(key);
            if (!configuration.FavoriteOptions.Contains(now)) configuration.FavoriteOptions.Add(now);
            changed = true;
        }
        if (!changed) return;
        configuration.Save();
        Version++;
    }

    /// Every starred option that can play, by mod name, then in each mod's order.
    public static List<(PoseModInfo Mod, PoseModGroup Group, PoseModOption Option)> All(Configuration configuration,
        IEnumerable<PoseModInfo> mods) =>
        mods.OrderBy(m => m.ModName, System.StringComparer.OrdinalIgnoreCase)
            .SelectMany(m => m.Groups.SelectMany(g => g.Options
                .Where(o => LibraryIndex.Plays(o) && IsFavorite(configuration, m, g, o))
                .Select(o => (m, g, o))))
            .ToList();

    /// Where a favorite lives, shown beside it: "Mod › Group", or the mod for its default files.
    public static string Context(PoseModInfo mod, PoseModGroup group) =>
        group.IsImplicit ? mod.ModName : $"{mod.ModName} › {group.Name}";
}
