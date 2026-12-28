using System;
using System.Collections.Generic;

namespace PoseKit.Body.Dps;

/// <summary>
/// The running DPS's speeds, each with a slider of its own in the DPS row: how fast a hand strokes or fingers, a mouth
/// bobs or licks, while it's going. Moved by whoever's hand or mouth it is, or by the one it's on: asked of the owner's
/// plugin (<c>rw</c>), which goes by it and shows it to both (<c>rt</c>). The speeds in the settings are where each
/// starts: a new one begins from them again. A partner whose plugin takes what's asked says so (profile key <c>rk</c>).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): DpsRates.cs.</remarks>
public sealed class DpsRates
{
    public const int LeftHand = 0, RightHand = 1, Bob = 2, Lick = 3;
    public static readonly (float Min, float Max)[] Range = [(10f, 240f), (10f, 240f), (10f, 120f), (10f, 150f)];

    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly BodySync sync;
    private readonly Func<nint> partner;
    // Mine, as changed while it goes (NaN: as set) and what was set when it was changed (set again since: that's the newer).
    private readonly float[] live = [float.NaN, float.NaN, float.NaN, float.NaN];
    private readonly float[] liveSetting = new float[4];
    // Each member's, as they show it; and what was just asked of one of them, until theirs has caught up.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, float[]> theirs = new();
    private readonly PerBody<bool> takes;
    private readonly float[] wish = [float.NaN, float.NaN, float.NaN, float.NaN];
    private readonly long[] wishAt = new long[4];

    public DpsRates(Configuration config, DpsState dps, BodySync sync, Func<nint> partner)
    {
        this.config = config;
        this.dps = dps;
        this.sync = sync;
        this.partner = partner;
        takes = sync.AddProfileKey("rk", () => "1", value => value == "1");
        // Theirs as it goes now ("-": as set again).
        sync.OnEvent("rt", args =>
        {
            if (!Kind(args, out var kind) || sync.FromActor == 0) return;
            theirs.GetOrAdd(sync.FromActor, _ => [float.NaN, float.NaN, float.NaN, float.NaN])[kind] = args.Length > 1 && BodySync.TryNumber(args[1], out var value) && float.IsFinite(value)
                ? Math.Clamp(value, Range[kind].Min, Range[kind].Max) : float.NaN;
        });
        // For those watching (seen-by-others): each of mine that was changed, as it goes; theirs kept per body.
        sync.AddSharedState("rt", () =>
        {
            var parts = new List<string>(4);
            for (var kind = 0; kind < 4; kind++)
                if (!float.IsNaN(live[kind]) && Used(Local, kind)) parts.Add($"{kind}:{BodySync.Number(Now(kind))}");
            return parts.Count > 0 ? string.Join(',', parts) : null;
        }, (who, _, value) =>
        {
            if (value == null)
            {
                watched.TryRemove(who, out float[]? _);
                return;
            }
            var rates = new[] { float.NaN, float.NaN, float.NaN, float.NaN };
            foreach (var part in value.Split(','))
            {
                var two = part.Split(':');
                if (two.Length == 2 && int.TryParse(two[0], out var kind) && kind is >= 0 and <= 3 && BodySync.TryNumber(two[1], out var rate))
                    rates[kind] = Math.Clamp(rate, Range[kind].Min, Range[kind].Max);
            }
            watched[who] = rates;
        });
        // Asked of mine by the one my hand or mouth is on: taken on, and shown back.
        sync.OnEvent("rw", args =>
        {
            if (!Kind(args, out var kind) || args.Length < 2 || !BodySync.TryNumber(args[1], out var value) || !float.IsFinite(value)) return;
            if (!Used(Local, kind, with: sync.FromActor != 0 ? sync.FromActor : partner())) return;
            Set(kind, value);
        });
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, float[]> watched = new();

    private static bool Kind(string[] args, out int kind)
    {
        kind = -1;
        return args.Length > 0 && int.TryParse(args[0], out kind) && kind is >= 0 and <= 3;
    }

    // Taken each framework tick: the writers ask from the bone stage.
    private nint Local;

    private float Setting(int kind)
    {
        var (min, max) = Range[kind];
        var set = kind switch
        {
            Bob => config.OralBobSpeed,
            Lick => config.OralLickSpeed,
            LeftHand => config.HandLeft?.Speed ?? 80f,
            _ => config.HandRight?.Speed ?? 80f,
        };
        return float.IsFinite(set) ? Math.Clamp(set, min, max) : min;
    }

    /// How fast mine goes now (a minute): as changed in its row, else as set.
    public float Now(int kind)
    {
        if (kind is < 0 or > 3) return 0f;
        var set = Setting(kind);
        if (float.IsNaN(live[kind])) return set;
        if (MathF.Abs(liveSetting[kind] - set) > 0.01f)
        {
            live[kind] = float.NaN;
            return set;
        }
        return live[kind];
    }

    /// For the writers: an owner's speed of a kind as it goes now; anyone else's than mine or the partner's, as set.
    public float Of(nint owner, int kind, float asSet)
    {
        if (kind is < 0 or > 3 || owner == 0) return asSet;
        if (owner == Local) return Now(kind);
        if (theirs.TryGetValue(owner, out var sent) && !float.IsNaN(sent[kind])) return sent[kind];
        return watched.TryGetValue(owner, out var rates) && sync.IsSeen(owner) && !float.IsNaN(rates[kind]) ? rates[kind] : asSet;
    }

    private void Set(int kind, float value)
    {
        var (min, max) = Range[kind];
        liveSetting[kind] = Setting(kind);
        live[kind] = Math.Clamp(MathF.Round(value), min, max);
        sync.SendEventTo(OnWhom(kind), "rt", kind.ToString(), BodySync.Number(live[kind]));
    }

    /// Whose shaft or pussy this player's hand or mouth of this kind is on (0: nobody's, or their own): the member told
    /// how fast it goes.
    private nint OnWhom(int kind)
    {
        foreach (var link in dps.Links)
        {
            if (link.Receiver != Local || link.Giver == Local) continue;
            if (kind == LeftHand && link.Spot == Spot.LeftHand) return link.Giver;
            if (kind == RightHand && link.Spot == Spot.RightHand) return link.Giver;
            if (kind is Bob or Lick && link.Spot == Spot.Mouth) return link.Giver;
        }
        return 0;
    }

    /// Whether an owner's hand or mouth of this kind is in a DPS now (with someone, when given).
    public bool Used(nint owner, int kind, nint with = 0)
    {
        if (owner == 0) return false;
        foreach (var link in dps.Links)
        {
            if (link.Receiver != owner || (with != 0 && link.Giver != with)) continue;
            if (kind == LeftHand && link.Spot == Spot.LeftHand) return true;
            if (kind == RightHand && link.Spot == Spot.RightHand) return true;
            if (kind == Bob && link.Spot == Spot.Mouth && !link.Licks) return true;
            if (kind == Lick && link.Spot == Spot.Mouth && link.Licks) return true;
        }
        if (kind <= RightHand && with == 0)
            foreach (var hand in dps.SelfHands)
                if (hand.Actor == owner && hand.Side == kind) return true;
        return false;
    }

    /// The row has a slider for it: mine, or the partner's when their plugin takes it.
    public bool Slides(nint owner) => owner != 0 && (owner == Local || (sync.IsMember(owner) && takes[owner]));

    /// How fast it goes, for the row: mine, or theirs as they show it (just moved by me: what I asked, till theirs has
    /// caught up). NaN: not known.
    public float Shown(nint owner, int kind, float theirSetting)
    {
        if (owner == Local) return Now(kind);
        if (!float.IsNaN(wish[kind]) && Environment.TickCount64 - wishAt[kind] < 1500) return wish[kind];
        return theirs.TryGetValue(owner, out var sent) && !float.IsNaN(sent[kind]) ? sent[kind] : theirSetting;
    }

    /// The row's slider moved: mine is set, theirs is asked of them.
    public void Change(nint owner, int kind, float value)
    {
        if (kind is < 0 or > 3 || !float.IsFinite(value)) return;
        var (min, max) = Range[kind];
        value = Math.Clamp(MathF.Round(value), min, max);
        if (owner == Local)
        {
            if (MathF.Abs(Now(kind) - value) > 0.01f) Set(kind, value);
            return;
        }
        if (!sync.IsMember(owner) || !takes[owner]) return;
        wish[kind] = value;
        wishAt[kind] = Environment.TickCount64;
    }

    /// The slider let go of: what was asked of the partner goes out once (a tell each step would fill the queue).
    public void Commit(nint owner, int kind)
    {
        if (owner == Local || kind is < 0 or > 3 || float.IsNaN(wish[kind])) return;
        wishAt[kind] = Environment.TickCount64;
        sync.SendEventTo(owner, "rw", kind.ToString(), BodySync.Number(wish[kind]));
    }

    /// The row's slider right-clicked: mine back to as set.
    public void Reset(nint owner, int kind)
    {
        if (owner != Local || kind is < 0 or > 3 || float.IsNaN(live[kind])) return;
        live[kind] = float.NaN;
        sync.SendEventTo(OnWhom(kind), "rt", kind.ToString(), "-");
    }

    /// Every framework tick: mine back to as set once it's over; theirs and what was asked forgotten once theirs is.
    public void Tick()
    {
        Local = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        var me = Local;
        foreach (var (them, sent) in theirs)
        {
            if (!sync.IsMember(them))
            {
                theirs.TryRemove(them, out _);
                continue;
            }
            for (var kind = 0; kind < 4; kind++)
                if (!float.IsNaN(sent[kind]) && !Used(them, kind)) sent[kind] = float.NaN;
        }
        for (var kind = 0; kind < 4; kind++)
        {
            if (!float.IsNaN(live[kind]) && !Used(me, kind)) live[kind] = float.NaN;
            if (!float.IsNaN(wish[kind]) && Environment.TickCount64 - wishAt[kind] > 1500) wish[kind] = float.NaN;
        }
    }
}
