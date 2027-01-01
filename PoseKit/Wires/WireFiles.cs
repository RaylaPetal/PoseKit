using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PoseKit.Penumbra;

namespace PoseKit.Wires;

/// <summary>Which of an option's animation files to draw: one per trigger, so a couple option shows both sides.</summary>
public static class WireFiles
{
    public const int MaxFigures = 4;

    /// <param name="raceCode">The player's body ("c0101"): an option often has one file per body.</param>
    /// <returns>Full paths, in the order of the option's triggers.</returns>
    /// <param name="only">One trigger's file instead of one for each.</param>
    public static List<string> For(PoseModOption option, string modPath, string raceCode, PoseTriggerHint? only = null)
    {
        var best = new Dictionary<PoseTriggerHint, (int Rank, string File)>();
        foreach (var (gamePath, files) in option.AnimationRedirects.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (files.Count == 0) continue;
            var rank = Rank(gamePath, raceCode);
            var file = files.Order(StringComparer.OrdinalIgnoreCase).First();
            foreach (var trigger in PoseNameHeuristics.Detect("", "", [gamePath]))
            {
                if (!best.TryGetValue(trigger, out var known) || rank > known.Rank)
                    best[trigger] = (rank, file);
            }
        }

        var picked = new List<string>();
        foreach (var trigger in only is { } one ? [one] : option.Triggers)
        {
            if (best.TryGetValue(trigger, out var found) && !picked.Contains(found.File, StringComparer.OrdinalIgnoreCase))
                picked.Add(found.File);
        }
        // A trigger read from the option's name says nothing of its files.
        if (picked.Count == 0 && option.AnimationFiles.Count > 0)
            picked.Add(option.AnimationFiles[0]);

        return picked.Take(MaxFigures).Select(file => Inside(modPath, file)).OfType<string>().ToList();
    }

    /// The loop is the pose; an intro or an ending shows it only in passing.
    private static int Rank(string gamePath, string raceCode)
    {
        var name = gamePath[(gamePath.LastIndexOfAny(['/', '\\']) + 1)..];
        var part = name.Contains("_loop", StringComparison.OrdinalIgnoreCase) ? 3
            : name.Contains("_start", StringComparison.OrdinalIgnoreCase) ? 1
            : name.Contains("_end", StringComparison.OrdinalIgnoreCase) ? 0
            : 2;
        return part + (gamePath.Contains($"/{raceCode}/", StringComparison.OrdinalIgnoreCase) ? 4 : 0);
    }

    /// A path in meta.json must not lead out of the mod's folder.
    private static string? Inside(string modPath, string file)
    {
        try
        {
            var root = Path.GetFullPath(modPath);
            var full = Path.GetFullPath(Path.Combine(root, file.Replace('\\', Path.DirectorySeparatorChar)));
            return full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
