using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using PoseKit.Body;
using PoseKit.Body.Dps;
using PoseKit.Body.Reactions;

namespace PoseKit.Toys;

/// <summary>
/// The player's real toys following what happens to their own character: a steady level from how deep a shaft is in them
/// (or theirs in someone), a pulse on each impact, a stroker following the stroke. Through Intiface Central on this PC
/// (<see cref="ToyLink"/>), off until turned on. Only what this player's character gives or takes counts.
/// Nothing about toys is ever put in a pairing message: there is deliberately no <c>BodySync</c> here.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Toys.cs. Its slaps, toy remote and
/// wand have no source in PoseKit.</remarks>
public sealed class RealToys : IDisposable
{
    public const string DefaultUrl = "ws://127.0.0.1:12345";
    private const float ImpactSeconds = 0.35f;

    /// How deep it is: noted this long ago at most, or it's over (s).
    private const double Fresh = 0.2;

    /// A usual shaft, for a hand's stroke in metres (the stroke is followed as a share of its own range anyway).
    private const float UsualShaft = 0.14f;

    private readonly Configuration config;
    private readonly BodyReactions reactions;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly ConcurrentQueue<(nint From, nint On, float Size)> hits = new();
    // 0 pussy or anus, 1 a mouth, 2 breasts, 3 a hand: S&G's ranks, the lowest leading a stroker.
    private readonly ConcurrentDictionary<(nint From, nint On, int Which), (float Deep, float In, int Rank, long Ticks)> noted = new();
    private readonly Dictionary<(nint From, nint On, int Which), ToyStroke> strokes = [];
    private readonly List<ToyLink> closing = [];
    private ToyLink? link;

    public RealToys(Configuration config, DpsState state, BodyReactions reactions)
    {
        this.config = config;
        this.reactions = reactions;
        reactions.Impact += OnImpact;
        state.DepthChanged += OnDepth;
        state.HandMoved += OnHand;
    }

    /// What the settings show: the link's own words, or Off.
    public string Status => config.ToysOn ? link?.Status ?? "Connecting..." : "Off";

    public bool Connected => link is { Connected: true };

    public ToyLink.Device[] Devices => link?.Devices ?? [];

    // ---------------------------------------------------------------- what happened (the bone stage)

    /// A slap landed (Slaps, the bone stage): on whom, by whom, how hard.
    public void Slapped(nint on, nint by, float size)
    {
        if (config.ToysOn && slaps.Count < 64) slaps.Enqueue((by, on, size));
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<(nint From, nint On, float Size)> slaps = new();
    private const double SlapSeconds = 0.25;

    private void OnImpact(ReactionImpact hit)
    {
        if (config.ToysOn && hits.Count < 64) hits.Enqueue((hit.Giver, hit.Receiver, hit.Speed));
    }

    private void OnDepth(DpsDepth note)
    {
        if (!config.ToysOn || !float.IsFinite(note.DepthMetres)) return;
        var deep = 0f;
        var rank = note.Spot == Spot.Mouth ? 1 : note.Spot is Spot.Pussy or Spot.Anus ? 0 : 2;
        if (rank == 0)
        {
            // As much of the shaft as is past the opening, from where the one entered has it start to where it's all in.
            var (start, full) = reactions.SettingsOf(note.Receiver).BellyDepths();
            if (full <= start + 0.005f) full = start + 0.01f;
            deep = Math.Clamp((note.DepthMetres - start) / (full - start), 0f, 1f) * note.Weight;
        }
        var stroke = note.Weight > 0.5f ? Math.Clamp(note.DepthMetres, 0f, MathF.Max(note.LengthMetres, 0f)) : float.NaN;
        Note((note.Giver, note.Receiver, (int)note.Spot), deep, stroke, rank);
    }

    /// A hand on a shaft or fingering: the hand's owner's stroke.
    private void OnHand(DpsHand hand)
    {
        if (!config.ToysOn || !float.IsFinite(hand.Grip)) return;
        if (hand.Finger && !hand.In) return;
        var metres = hand.Finger ? hand.Grip * 0.06f : MathF.Max(1.08f - hand.Grip, 0f) * UsualShaft;
        Note((hand.Receiver, hand.Giver, 100 + hand.Side), 0f, metres, 3);
    }

    private void Note((nint From, nint On, int Which) key, float deep, float metres, int rank)
    {
        if (noted.Count > 64) noted.Clear();
        noted[key] = (deep, metres, rank, clock.ElapsedTicks);
    }

    // ---------------------------------------------------------------- the framework tick

    /// Every framework tick. <paramref name="me"/> is 0 when logged out: everything is then at zero.
    public void Tick(nint me)
    {
        closing.RemoveAll(old => old.Closed);
        if (!config.ToysOn)
        {
            CloseLink();
            hits.Clear();
            noted.Clear();
            strokes.Clear();
            return;
        }
        config.ToysDevicesOff ??= [];
        config.ToysRoutes ??= [];
        var url = (config.ToysUrl ?? DefaultUrl).Trim();
        if (link != null && link.Url != url) CloseLink();
        // One connection at a time: the old one says goodbye first.
        if (link == null && closing.Count == 0) link = new ToyLink(url, text => Plugin.Log.Debug($"[toys] {text}"), config.ToysDevicesOff, config.ToysRoutes);
        if (link == null)
        {
            hits.Clear();
            return;
        }
        link.SetMax(config.ToysMax);
        while (hits.TryDequeue(out var hit))
        {
            if (me == 0) continue;
            var strength = (hit.On == me && config.ToysImpactsTaken) || (hit.From == me && config.ToysImpactsGiven) ? Math.Clamp(config.ToysImpactsStrength, 0f, 1f) : 0f;
            if (strength > 0f) link.Pulse(ToyChannel.Impacts, strength * (0.35f + 0.65f * MathF.Min(hit.Size / 1.5f, 1f)), ImpactSeconds);
        }
        // A slap: a shorter buzz (S&G's Slaps row; here on the impacts' channel, so a toy that takes impacts takes these).
        while (slaps.TryDequeue(out var slap))
        {
            if (me == 0) continue;
            var strength = (slap.On == me && config.ToysSlapsTaken) || (slap.From == me && config.ToysSlapsGiven) ? Math.Clamp(config.ToysSlapsStrength, 0f, 1f) : 0f;
            if (strength > 0f) link.Pulse(ToyChannel.Impacts, strength * Math.Clamp(0.7f * slap.Size, 0.2f, 1f), SlapSeconds);
        }
        var (depth, stroke, level) = me != 0 ? Now(me) : default;
        // Set every tick, 0 included: that's how the link knows the game is alive.
        link.SetSteady(MathF.Max(depth, level) * Math.Clamp(config.ToysDepthStrength, 0f, 1f), stroke);
    }

    /// What this player's character gives or takes right now: how deep (0 to 1), the stroke a stroker follows, and the
    /// level a mouth's, breasts' or hand's strokes give the other toys.
    private (float Depth, float Stroke, float Level) Now(nint me)
    {
        var now = clock.Elapsed.TotalSeconds;
        var ticks = clock.ElapsedTicks;
        float depth = 0f, stroke = 0f, level = 0f;
        var best = (Rank: int.MaxValue, Started: double.MaxValue);
        foreach (var (key, note) in noted)
        {
            if ((ticks - note.Ticks) / (double)Stopwatch.Frequency >= Fresh)
            {
                noted.TryRemove(key, out _);
                strokes.Remove(key);
                continue;
            }
            var (from, on, _) = key;
            var hand = note.Rank == 3;
            if (note.Rank == 1 ? !config.ToysDepthMouth : note.Rank == 2 ? !config.ToysDepthTits : hand && !config.ToysDepthHands) continue;
            var mine = hand ? from == me && (config.ToysDepthTaken || config.ToysDepthGiven)
                : (on == me && config.ToysDepthTaken) || (from == me && config.ToysDepthGiven);
            if (!mine) continue;
            depth = MathF.Max(depth, note.Deep);
            if (!float.IsFinite(note.In)) continue;
            if (!strokes.TryGetValue(key, out var run)) strokes[key] = run = new ToyStroke(now);
            var at = run.Follow(note.In, now);
            // Near, never in: not going.
            if (!run.In) continue;
            if (note.Rank > 0) level = MathF.Max(level, at);
            if (note.Rank > best.Rank || (note.Rank == best.Rank && run.StartedAt >= best.Started)) continue;
            best = (note.Rank, run.StartedAt);
            stroke = at;
        }
        return (depth, stroke, level);
    }

    // ---------------------------------------------------------------- stopping

    /// Every toy to zero now, and the feature off: the Stop button, the stop key, <c>/posekit toys stop</c>.
    public void Panic(string why)
    {
        hits.Clear();
        noted.Clear();
        link?.StopAll();
        Plugin.Log.Debug($"[toys] stopped: {why}");
        if (config.ToysOn)
        {
            config.ToysOn = false;
            config.Save();
        }
        Plugin.ChatGui.Print("[PoseKit] Toys stopped and turned off. /posekit toys on turns them back on.");
    }

    public void TurnOn()
    {
        if (!config.ToysOn)
        {
            config.ToysOn = true;
            config.Save();
        }
        Plugin.ChatGui.Print($"[PoseKit] Toys on. Connecting to Intiface Central at {config.ToysUrl ?? DefaultUrl} (it has to be running, with its server started).");
    }

    /// A short pulse on every ticked toy, to see that it's reached.
    public void Test() => link?.Pulse(ToyChannel.Test, 0.6f, 0.8, 0.5);

    public void Scan() => link?.Scan();

    /// The toys ticked or their routes changed in the settings.
    public void RoutesChanged()
    {
        link?.SetDevicesOff(config.ToysDevicesOff ?? []);
        link?.SetRoutes(config.ToysRoutes ?? []);
    }

    private void CloseLink()
    {
        if (link == null) return;
        link.Close(TimeSpan.Zero);
        closing.Add(link);
        link = null;
    }

    /// Unload: every link stopped and closed, within a second in all.
    public void Dispose()
    {
        hits.Clear();
        CloseLink();
        var budget = Stopwatch.StartNew();
        foreach (var old in closing)
        {
            var left = TimeSpan.FromSeconds(1) - budget.Elapsed;
            try { old.Close(left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1)); }
            catch (Exception) { }
        }
        closing.Clear();
    }
}
