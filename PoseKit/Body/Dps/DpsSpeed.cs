using System;
using System.Collections.Generic;
using PoseKit.Sync;

namespace PoseKit.Body.Dps;

/// <summary>
/// The DPS's speed (0 to 400%): how fast this player and the partner play its animation on this screen, the two kept in
/// step since both run at the same multiple. Only the animation that is the DPS (<see cref="LoopReader.BaseControls"/>:
/// the face's and ears' own little ones keep theirs). Shared: a change is sent (<c>sp speed count</c>) and the later one
/// holds on both screens. 100% again as a DPS starts and ends. It is the one writer of animation speed: the climax
/// sequence builds from <see cref="Value"/> and writes through <see cref="Drive"/> and <see cref="HoldAt"/>.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): DpsSpeed.cs.</remarks>
public sealed class DpsSpeed
{
    private readonly DpsSessions dps;
    private readonly DpsState state;
    private readonly BodySync sync;
    // Each control driven: the speed it had by itself, and the animation it was playing then.
    private readonly Dictionary<nint, (float Own, nint Binding)> own = [];
    private readonly List<nint> controls = [];
    private readonly HashSet<nint> seenNow = [];
    private int count, theirsSeen = -1;
    private bool wasActive, unsent;
    private long sentAt;

    public DpsSpeed(DpsSessions dps, DpsState state, BodySync sync)
    {
        this.dps = dps;
        this.state = state;
        this.sync = sync;
        sync.OnEvent("sp", args =>
        {
            if (!SpeedRules.Read(args, out var speed, out var theirs) || !SpeedRules.Take(theirs, ref theirsSeen)) return;
            Value = speed;
            unsent = false;
        });
        // For those watching (seen-by-others): the speed while it isn't 100%. Theirs is put on their own animations on
        // this screen only, as the partner's is.
        sync.AddSharedState("sp", () => dps.Active && !dps.Local && SpeedRules.Changed(Value) ? BodySync.Number(Value) : null, (who, _, value) =>
        {
            if (value != null && BodySync.TryNumber(value, out var speed) && SpeedRules.Changed(SpeedRules.Clamp(speed))) watched[who] = SpeedRules.Clamp(speed);
            else if (watched.Remove(who)) watchedLeft.Add(who);
        });
        // Says this build knows the speed, so the partner's control can tell whether it will be seen.
        knows = sync.AddProfileKey("sv", () => "1", value => value != null);
    }

    // Watched bodies' speeds, and those whose animations are to get their own speed back.
    private readonly Dictionary<nint, float> watched = [];
    private readonly List<nint> watchedLeft = [];
    private readonly List<nint> others = [];
    // A watched pair's climax sequence has their speed for now (the climax service's, through WatchedSequence).
    private readonly Dictionary<nint, float> sequenced = [];

    /// A watched body's speed as they set it; 1 when they didn't.
    public float WatchedValue(nint who) => watched.TryGetValue(who, out var speed) ? speed : 1f;

    /// For a watched pair's climax sequence: this body's animation at this multiple of its own speed, until null.
    public void WatchedSequence(nint who, float? multiple)
    {
        if (multiple is { } m) sequenced[who] = m;
        else if (sequenced.Remove(who) && !watched.ContainsKey(who)) watchedLeft.Add(who);
    }

    /// The speed now: 1 is as the animation plays by itself.
    public float Value { get; private set; } = 1f;

    /// Whether the partner's build takes the speed.
    public bool PartnerKnows => dps.PartnerActor is var partner && partner != 0 && knows[partner];

    private readonly PerBody<bool> knows;

    /// The climax sequence is running: the speed is its to write.
    public Func<bool> SequenceOn { get; set; } = () => false;

    /// Why the speed can't be changed right now, or null when it can.
    public string? WhyNot(nint me, nint partner)
    {
        if (!dps.Active || me == 0) return "There's no DPS running.";
        if (BodyRegistry.DrawnLalafell(me) || (partner != 0 && BodyRegistry.DrawnLalafell(partner))) return "Not for Lalafells.";
        if (SequenceOn()) return "The climax has the speed for now.";
        if (state.NoAnimation(me) && (partner == 0 || state.NoAnimation(partner))) return "There's no animation to speed up.";
        return null;
    }

    /// The player's change (the slider, <c>/posekit speed</c>): counted, and sent on the next ticks.
    public void Set(float speed)
    {
        speed = SpeedRules.Clamp(speed);
        if (MathF.Abs(speed - Value) < 0.0001f) return;
        Value = speed;
        count++;
        unsent = true;
    }

    /// Every framework tick, after the climax: both animations at the speed set, and back as they were when it's over.
    public void Tick(nint me, nint partner)
    {
        var active = dps.Active && me != 0 && !BodyRegistry.DrawnLalafell(me);
        // A DPS started or over: 100% again; what the partner set before isn't taken on.
        if (active != wasActive)
        {
            wasActive = active;
            Value = 1f;
            unsent = false;
        }
        if (unsent && Environment.TickCount64 - sentAt >= 200)
        {
            unsent = false;
            sentAt = Environment.TickCount64;
            sync.SendEvent("sp", SpeedRules.Write(Value, count));
        }
        controls.Clear();
        if (me != 0) LoopReader.BaseControls(me, controls, out _, out _);
        if (partner != 0 && partner != me && DpsState.Alive(partner) && !BodyRegistry.DrawnLalafell(partner)) LoopReader.BaseControls(partner, controls, out _, out _);
        seenNow.Clear();
        foreach (var control in controls) seenNow.Add(control);
        // Watched bodies: each one's animation at the speed they say, and back as it was once they stop saying it.
        foreach (var who in watchedLeft)
        {
            others.Clear();
            if (who != me && who != partner && DpsState.Alive(who)) LoopReader.BaseControls(who, others, out _, out _);
            GiveBack(others);
        }
        watchedLeft.Clear();
        foreach (var who in sequenced.Keys)
            if (!watched.ContainsKey(who)) Watched(who, sequenced[who]);
        foreach (var (who, set) in watched) Watched(who, sequenced.TryGetValue(who, out var seq) ? seq : set);

        void Watched(nint who, float speed)
        {
            // The picked member's is this player's own while the two are in a DPS; with someone else, theirs as they say.
            if (who == me || (who == partner && active) || !sync.IsSeen(who) || !DpsState.Alive(who) || BodyRegistry.DrawnLalafell(who)) return;
            others.Clear();
            LoopReader.BaseControls(who, others, out _, out _);
            foreach (var control in others)
            {
                seenNow.Add(control);
                LoopReader.SetSpeed(control, Remember(control) * speed);
            }
        }
        // One that's gone is only forgotten: nothing is written through an address that may be someone else's now.
        if (own.Count > 0)
        {
            List<nint>? gone = null;
            foreach (var control in own.Keys)
                if (!seenNow.Contains(control)) (gone ??= []).Add(control);
            if (gone != null)
                foreach (var control in gone) own.Remove(control);
        }
        if (SequenceOn()) return;
        if (!active || !SpeedRules.Changed(Value))
        {
            GiveBack(controls);
            return;
        }
        foreach (var control in controls) LoopReader.SetSpeed(control, Remember(control) * Value);
    }

    /// The speed a control had by itself, noted the first time it's driven (or when it plays another animation).
    private float Remember(nint control)
    {
        var binding = LoopReader.BindingOf(control);
        if (own.TryGetValue(control, out var known) && known.Binding == binding) return known.Own;
        var current = LoopReader.SpeedOf(control);
        var speed = float.IsFinite(current) && current > 0 ? current : 1f;
        own[control] = (speed, binding);
        return speed;
    }

    /// For the climax sequence: these controls at this multiple of their own speed.
    public void Drive(List<nint> which, float multiple)
    {
        foreach (var control in which) LoopReader.SetSpeed(control, Remember(control) * multiple);
    }

    /// For the climax sequence: these controls held still at a time, their own speed remembered first.
    public void HoldAt(List<nint> which, float seconds)
    {
        foreach (var control in which)
        {
            Remember(control);
            LoopReader.Hold(control, seconds);
        }
    }

    /// For the climax sequence as it ends: these controls at their own speed again (the next tick puts the DPS's speed
    /// back on). One first seen while held has none remembered: it mustn't be left standing still.
    public void Release(List<nint> which)
    {
        foreach (var control in which)
            if (own.TryGetValue(control, out var known) && known.Binding == LoopReader.BindingOf(control)) LoopReader.SetSpeed(control, known.Own);
            else if (LoopReader.SpeedOf(control) == 0f) LoopReader.SetSpeed(control, 1f);
        foreach (var control in which) own.Remove(control);
    }

    /// Each of these controls still playing what it played when taken gets its own speed back.
    private void GiveBack(List<nint> which)
    {
        if (own.Count == 0) return;
        foreach (var control in which)
            if (own.Remove(control, out var known) && known.Binding == LoopReader.BindingOf(control)) LoopReader.SetSpeed(control, known.Own);
    }

    /// Unload: everything as it was.
    public void Restore(nint me, nint partner)
    {
        controls.Clear();
        if (me != 0) LoopReader.BaseControls(me, controls, out _, out _);
        if (partner != 0 && partner != me && DpsState.Alive(partner)) LoopReader.BaseControls(partner, controls, out _, out _);
        foreach (var who in System.Linq.Enumerable.Union(watched.Keys, sequenced.Keys))
            if (who != me && who != partner && DpsState.Alive(who)) LoopReader.BaseControls(who, controls, out _, out _);
        sequenced.Clear();
        GiveBack(controls);
        own.Clear();
        watched.Clear();
        Value = 1f;
    }
}
