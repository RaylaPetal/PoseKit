using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PoseKit.Penumbra;

namespace PoseKit.Library;

/// <summary>
/// Decides each library option's pairing state and keeps it current. Names and descriptions are read
/// with the scan; everything keyed by animation follows once the files are hashed in the background,
/// so a first scan of a big pack never holds up the game.
/// </summary>
public sealed class PairingTagService : IDisposable
{
    private readonly PairingTagStore store;
    private readonly Func<string?> modRoot;
    private readonly Func<IEnumerable<string>?> installedMods;

    private CancellationTokenSource? hashing;
    private Task<HashResult>? hashTask;
    private IReadOnlyList<LibraryEntry> entries = [];

    // What installed mods that aren't selected say about their animations, so that GoonersLife+ can use
    // the role codes Nightlife+ wrote for the same files without Nightlife+ being selected.
    private List<(string? Key, CouplePairing? Declared, WordReading Words)> otherModEvidence = [];

    private sealed record OtherModOption(string Id, CouplePairing? Declared, WordReading Words);

    private sealed record HashResult(Dictionary<string, string> Keys, Dictionary<string, CachedFileHash> Cache, List<OtherModOption> OtherOptions);

    private const string OtherModPrefix = "other:";

    /// Bumped whenever a state may have changed, for views that cache by it.
    public int Version { get; private set; }

    public bool LoadFailed => store.LoadFailed;

    public PairingTagService(string configDirectory, Func<string?> modRoot, Func<IEnumerable<string>?> installedMods)
    {
        this.installedMods = installedMods;
        store = new PairingTagStore(configDirectory);
        this.modRoot = modRoot;
    }

    public void Dispose() => hashing?.Cancel();

    /// Starts over for a new scan. Any run still in progress is for entries that no longer exist.
    public void Rebuild(IReadOnlyList<LibraryEntry> newEntries)
    {
        hashing?.Cancel();
        hashing = new CancellationTokenSource();
        entries = newEntries;
        otherModEvidence = [];
        Apply();

        var jobs = newEntries.Select(entry => new AnimationHashJob(entry.Id, entry.Mod.ModPath, entry.Option.AnimationFiles,
            AnimationHasher.NameKey(entry.Mod.ModDirectory, entry.Group.Name, entry.Option.Name))).ToList();

        // Read now: Penumbra can only be asked from the framework thread.
        var root = modRoot();
        var selected = newEntries.Select(entry => entry.Mod.ModDirectory).ToHashSet(StringComparer.Ordinal);
        var otherMods = (installedMods() ?? []).Where(mod => !selected.Contains(mod)).ToList();
        var cache = new Dictionary<string, CachedFileHash>(store.HashCache, StringComparer.OrdinalIgnoreCase);
        var token = hashing.Token;
        hashTask = Task.Run(() =>
        {
            var otherOptions = new List<OtherModOption>();
            if (root != null)
                jobs.AddRange(OtherModJobs(root, otherMods, otherOptions, token));
            return new HashResult(AnimationHasher.Compute(jobs, cache, token), cache, otherOptions);
        }, token);
    }

    private static IEnumerable<AnimationHashJob> OtherModJobs(string root, List<string> mods, List<OtherModOption> options, CancellationToken token)
    {
        foreach (var mod in mods)
        {
            token.ThrowIfCancellationRequested();
            foreach (var group in PenumbraPoseScanner.TryReadAnimatedOptions(root, mod).GroupBy(option => option.Group))
            {
                var list = group.ToList();
                var words = NameGuess.UnifyGroup(group.Key, list.Select(option =>
                    NameGuess.Read(option.Option, option.Group, mod, CoupleNames.IsCouple(option.Group, option.Option))).ToList());
                for (var i = 0; i < list.Count; i++)
                {
                    var id = $"{OtherModPrefix}{mod}|{group.Key}|{list[i].Option}";
                    options.Add(new OtherModOption(id, DeclaredTags.FromDescription(list[i].Description), words[i]));
                    yield return new AnimationHashJob(id, System.IO.Path.Combine(root, mod), list[i].Files, AnimationHasher.NameKey(mod, group.Key, list[i].Option));
                }
            }
        }
    }

    /// Picks up a finished hashing run on the framework thread.
    public void Tick()
    {
        if (hashTask is not { IsCompleted: true } task) return;
        hashTask = null;

        if (task.IsFaulted)
        {
            Plugin.Log.Warning(task.Exception!, "[PoseKit] Couldn't read animation files; pairing tags use names and descriptions only.");
            return;
        }
        if (task.IsCanceled) return;

        var result = task.Result;
        foreach (var entry in entries)
            entry.AnimationKey = result.Keys.GetValueOrDefault(entry.Id);
        otherModEvidence = result.OtherOptions
            .Select(option => (result.Keys.GetValueOrDefault(option.Id), option.Declared, option.Words)).ToList();

        Apply();
        store.ReplaceHashCache(result.Cache);
        Plugin.Log.Debug("[PoseKit] Pairing states: " + string.Join(", ",
            entries.GroupBy(e => e.Pairing).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}")));
    }

    /// <param name="state">Null clears the player's tag.</param>
    public void SetPlayerTag(LibraryEntry entry, CouplePairing? state)
    {
        if (entry.AnimationKey is not { } key) return;
        store.Set(key, state, $"{entry.Mod.ModName} - {entry.Option.Name}");
        Apply();
    }

    private void Apply()
    {
        var shared = DeclaredTags.SharedByFiles(entries.Select(entry => (entry.AnimationKey, entry.DeclaredState))
            .Concat(otherModEvidence.Select(other => (other.Key, other.Declared))));
        var sharedWords = NameGuess.SharedByFiles(entries.Select(entry => (entry.AnimationKey, entry.OwnWords))
            .Concat(otherModEvidence.Select(other => (other.Key, other.Words))));
        foreach (var entry in entries)
        {
            var key = entry.AnimationKey;
            var player = key != null ? store.TryGet(key) : null;
            var inherited = key != null && shared.TryGetValue(key, out var state) && state != CouplePairing.Unknown ? state : (CouplePairing?)null;

            var words = key != null && sharedWords.TryGetValue(key, out var reading) ? reading : (WordReading?)null;
            entry.ApplySources(player, inherited, words);
        }
        Version++;
    }
}
