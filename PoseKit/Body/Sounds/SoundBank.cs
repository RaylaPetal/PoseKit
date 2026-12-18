using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace PoseKit.Body.Sounds;

/// <summary>The made sounds, kept: each set of takes is made in the background the first time it's asked for, never on the
/// game's thread, and a sound wanted before its set is ready is left out.</summary>
public sealed class SoundBank : IDisposable
{
    private readonly ConcurrentDictionary<(BodySound Kind, int Style), float[][]?> sets = new();
    private readonly ConcurrentDictionary<(BodySound Kind, int Style), int> last = new();
    private readonly CancellationTokenSource gone = new();
    private readonly Random random = new();

    public void Dispose() => gone.Cancel();

    /// Every set forgotten, to be made again (recorded sounds turned on or off).
    public void Forget()
    {
        sets.Clear();
        last.Clear();
    }

    /// Has a set made, if it isn't yet.
    public void Warm(BodySound kind, int style)
    {
        var key = (kind, Math.Clamp(style, 0, SoundSynth.Styles(kind) - 1));
        if (!sets.TryAdd(key, null)) return;
        var stop = gone.Token;
        Task.Run(() =>
        {
            try
            {
                // Recorded takes where there are any; otherwise made in code.
                if (SoundClips.Load(kind, key.Item2) is { } recorded)
                {
                    sets[key] = recorded;
                    return;
                }
                var takes = new float[SoundSynth.Takes(kind)][];
                for (var i = 0; i < takes.Length; i++)
                {
                    if (stop.IsCancellationRequested) return;
                    takes[i] = SoundSynth.Make(kind, key.Item2, i);
                }
                sets[key] = takes;
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[sound] {kind} {key.Item2}: {ex.Message}");
            }
        });
    }

    /// One of a set's takes at random, never the same twice running; <paramref name="way"/>: 1 in, 2 out, 0 either. Null
    /// while it's being made. Framework thread.
    public float[]? Take(BodySound kind, int style, int way = 0)
    {
        var key = (kind, Math.Clamp(style, 0, SoundSynth.Styles(kind) - 1));
        if (!sets.TryGetValue(key, out var takes) || takes == null)
        {
            Warm(kind, style);
            return null;
        }
        var pick = random.Next(takes.Length);
        for (var i = 0; i < takes.Length; i++, pick = (pick + 1) % takes.Length)
        {
            var goes = SoundSynth.WayOf(kind, pick);
            if (way != 0 && goes != 0 && goes != way) continue;
            if (last.TryGetValue(key, out var was) && was == pick) continue;
            break;
        }
        last[key] = pick;
        return takes[pick];
    }
}
