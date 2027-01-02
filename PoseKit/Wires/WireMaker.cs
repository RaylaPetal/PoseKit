// Making figures one per tick and keeping them on disk follows Plappy (GPL-3.0). See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using PoseKit.Library;

namespace PoseKit.Wires;

/// <summary>An option's stick figures with how they are framed. No figures: its files couldn't be read.</summary>
public sealed record Wire(IReadOnlyList<WireClip> Figures, (Vector2 Centre, float Side) Fit);

/// <summary>
/// Turns library options into stick figures: reads their animation files on a task, samples one per tick with the
/// game's Havok, and keeps each result in the <c>wireframes</c> folder, so a file is sampled once until it changes.
/// Asked only for tiles on screen. Framework thread only.
/// </summary>
public sealed class WireMaker(Plugin plugin, string folder)
{
    private const int Reading = 3;

    private sealed class Clip
    {
        public volatile WireClip? Made;
        public volatile bool Done;
        public string Cache = "";
    }

    private readonly Dictionary<string, Clip> clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<object, List<string>> files = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, Wire> made = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentQueue<(Clip Clip, byte[] Pap)> waiting = new();
    private readonly Dictionary<ushort, (byte[]? Yours, byte[]? Games)> skeletons = [];
    private int reading;
    private int madeFor = -1;
    private string body = "";
    private bool lookedNow;

    /// The option's figures; null while they are being made.
    public Wire? Get(LibraryEntry entry) => Get(entry, race =>
    {
        var all = WireFiles.For(entry.Option, entry.Mod.ModPath, race);
        // A one-person option's triggers are variants of it, not sides: drawn together they are one heap.
        return People(entry) > 1 || all.Count <= 1 ? all : all.GetRange(0, 1);
    }, People(entry));

    private static int People(LibraryEntry entry) =>
        entry.ForThreeOrMore ? WireFiles.MaxFigures : LibraryBuckets.IsCouple(entry.Pairing, entry.IsCouple) ? 2 : 1;

    /// The figures of whatever <paramref name="key"/> stands for, from the files <paramref name="pick"/> names for a
    /// body ("c0101"). Kept by the key's identity: something edited needs a new object to be looked at again.
    /// <param name="people">How many the animation is for, when its files may also hold variants of a side; 0 when
    /// every file is known to be someone's.</param>
    public Wire? Get(object key, Func<string, List<string>> pick, int people = 0)
    {
        // A rescan makes new entries, and the files behind the old ones may have changed.
        if (madeFor != plugin.LibraryIndexVersion)
        {
            Forget();
            clips.Clear();
            skeletons.Clear();
            madeFor = plugin.LibraryIndexVersion;
        }
        if (made.TryGetValue(key, out var known)) return known;

        if (!files.TryGetValue(key, out var paths))
        {
            // One option a frame, however many tiles just came into view: each reads through its game paths.
            if (lookedNow) return null;
            lookedNow = true;
            files[key] = paths = pick(body.Length > 0 ? body : "c0101");
        }

        var figures = new List<WireClip>(paths.Count);
        var pending = false;
        foreach (var path in paths)
        {
            if (Load(path) is not { } clip) pending = true;
            else if (clip.Made is { } figure) figures.Add(figure);
        }
        if (pending) return null;

        if (people > 0) figures = WireSides.Pick(figures, people);
        return made[key] = new Wire(figures, WireView.Fit(figures));
    }

    private void Forget()
    {
        made.Clear();
        files.Clear();
    }

    private Clip? Load(string file)
    {
        if (clips.TryGetValue(file, out var clip)) return clip.Done ? clip : null;
        if (System.Threading.Volatile.Read(ref reading) >= Reading) return null;

        clips[file] = clip = new Clip();
        System.Threading.Interlocked.Increment(ref reading);
        Task.Run(() =>
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > WireHavok.MaxFile) throw new IOException("No animation file.");
                // By path, size and time rather than content: a figure already made costs no read of the file.
                var key = SHA1.HashData(Encoding.UTF8.GetBytes($"{file.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"));
                clip.Cache = Path.Combine(folder, Convert.ToHexString(key) + ".pkw");
                if (WireClip.Cached(clip.Cache) is { } kept)
                {
                    clip.Made = kept;
                    clip.Done = true;
                }
                else
                {
                    waiting.Enqueue((clip, File.ReadAllBytes(file)));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                clip.Done = true;
            }
        }).ContinueWith(_ => System.Threading.Interlocked.Decrement(ref reading), TaskScheduler.Default);
        return null;
    }

    public void Tick()
    {
        lookedNow = false;

        // Another character or body: an option's files for it may be others.
        if (RaceCode() is { } now && now != body)
        {
            if (body.Length > 0) Forget();
            body = now;
        }

        if (!waiting.TryDequeue(out var next)) return;
        var (clip, pap) = next;
        try
        {
            var (yours, games) = Skeleton(WireHavok.PapRace(pap));
            if ((yours ?? games) is not { } rig)
                throw new InvalidDataException("The animation is for a body the game doesn't have.");

            WireClip figure;
            try { figure = WireHavok.Sample(pap, rig); }
            catch (InvalidDataException) when (yours != null && games != null) { figure = WireHavok.Sample(pap, games); }
            clip.Made = figure;

            var cache = clip.Cache;
            Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    figure.Save(cache);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Plugin.Log.Debug($"[PoseKit] A preview couldn't be kept: {e.Message}");
                }
            });
        }
        catch (InvalidDataException e)
        {
            Plugin.Log.Debug($"[PoseKit] No preview: {e.Message}");
        }
        catch (Exception e)
        {
            Plugin.Log.Warning(e, "[PoseKit] An animation couldn't be sampled for its preview.");
        }
        clip.Done = true;
    }

    /// A race's skeleton as the player's mods have it, since animations may move bones only a skeleton mod adds,
    /// and the game's own to fall back on.
    private (byte[]? Yours, byte[]? Games) Skeleton(ushort race)
    {
        if (skeletons.TryGetValue(race, out var known)) return known;

        var path = $"chara/human/c{race:D4}/skeleton/base/b0001/skl_c{race:D4}b0001.sklb";
        byte[]? yours = null;
        if (plugin.PenumbraIpc.IsAvailable && plugin.PenumbraIpc.TryResolvePlayerPaths([path]) is [var resolved] && Path.IsPathRooted(resolved))
        {
            try { yours = File.ReadAllBytes(resolved); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return skeletons[race] = (yours, Plugin.DataManager.GetFile(path)?.Data);
    }

    /// The local player's drawn body ("c0101").
    private static unsafe string? RaceCode()
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } player) return null;
        var character = (Character*)player.Address;
        if (character == null || character->DrawObject == null) return null;
        if (character->DrawObject->GetObjectType() != ObjectType.CharacterBase) return null;
        if (((CharacterBase*)character->DrawObject)->GetModelType() != CharacterBase.ModelType.Human) return null;
        return $"c{((Human*)character->DrawObject)->RaceSexId:D4}";
    }
}
