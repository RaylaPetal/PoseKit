using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Dps;

/// <summary>
/// The mouth's own part of a DPS into it, as the one whose mouth it is has it set. On a shaft the head bobs along it
/// between two depths (the bend and the mouth's face make the rest from how deep it goes), kneeling down to it when it
/// starts far off. With no penis showing, or on the anus, the mouth goes to the spot leant as the kiss lean has it, and
/// the head nods the lips up and down across it, tongue out. Runs before the bend, so the shaft bends to where the mouth
/// went. Where each one is in its bob or lick is each screen's own; only the settings are sent.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Oral.cs.</remarks>
public sealed unsafe class Oral : IBodyWriter
{
    /// A bob starting with the mouth further from the shaft's base than this many of its lengths, and this far above it
    /// (m, of their size), is knelt down to, from no further off than this along the floor (m, of their size).
    private const float KneelFar = 1.5f, KneelAbove = 0.3f, KneelReach = 0.8f;

    /// A bob's depth put right: from this long after it's all the way in (s), making up most of it in so long (s), at most
    /// so far either way (m).
    private const float FixAfter = 0.5f, FixTime = 2f, FixMost = 0.03f;

    /// Seconds to ease in and out; a lick's or a knelt bob's lean is a whole body's.
    private const float Ease = 0.4f, LickEase = 1f;

    /// <summary>One mouth's bob or lick going on (or easing out).</summary>
    public sealed class Run
    {
        public float Phase, Weight;
        /// A bob: how much faster than set (the climax sequence building up, eased), and how far it's gone down to its
        /// deepest and held there (the shaft's owner coming in it, 0..1).
        public float Pace = 1f, Come;
        public bool Lick, Rim;
        /// A lick: the mouth this much further off the skin (cm).
        public float Gap;
        public DpsHole MouthHole = null!;
        public OralSet Set;
        public long Frame = -1;
        /// A bob that got them down on their knees, the whole bob long.
        public bool Kneel;
        /// Where the mouth is meant to be now on the line, and the line's way (world).
        public Vector3 Wanted, Along;
        /// How far the bob's middle is moved along the line to put right what the lean leaves it off by (m), how long it's
        /// been all the way in (s), and how crouched and whether sat that was learnt for.
        public float DepthFix, Settled, FixLevel;
        public bool FixSat;
        /// The last lean's outcome, for the Debug panel: empty when leant.
        public string Miss = "";
    }

    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly BodyCrouch crouch;
    private readonly Func<nint, BodyWhose> whoseOf;
    private readonly Func<BodyReactions> reactions;
    private readonly Dictionary<(nint From, nint On), Run> runs = [];
    private readonly HashSet<nint> posedOn = [];
    private static readonly DpsHole AnusSpot = BodySpots.Default(Spot.Anus);
    private OralSet partnerSet = OralSet.Defaults;
    private (float Pussy, float Rim) partnerGap;
    private string miss = "";

    public Oral(Configuration config, DpsState dps, BodyCrouch crouch, Func<nint, BodyWhose> whoseOf, Func<BodyReactions> reactions, BodySync sync)
    {
        this.config = config;
        this.dps = dps;
        this.crouch = crouch;
        this.whoseOf = whoseOf;
        this.reactions = reactions;
        // S&G's fields 11-21 of its mouth key; the gaps apart, as they change on their own.
        watchedSet = sync.AddProfileKey("or", () => Mine() is var mine && mine != OralSet.Defaults ? Write(mine) : null, value => partnerSet = Parse(value), Parse);
        watchedGap = sync.AddProfileKey("lg", () => OralSet.ClampGap(config.OralLickGap) is var p && OralSet.ClampGap(config.OralRimGap) is var r && (p != 0f || r != 0f)
            ? $"{BodySync.Number(p)},{BodySync.Number(r)}" : null, value => partnerGap = ParseGap(value), ParseGap);
    }

    private readonly PerBody<OralSet> watchedSet;
    private readonly PerBody<(float Pussy, float Rim)> watchedGap;

    public IReadOnlyDictionary<(nint From, nint On), Run> Runs => runs;

    /// Where a character has their anus set up, for a rimjob; not set: the default spot.
    public Func<nint, DpsHole>? AnusOf;

    /// The climax sequence's speed over the DPS's own (1: none), and whether a shaft is coming in what it's in.
    public Func<float>? SequenceSpeed;
    public Func<nint, bool>? ComingInside;
    /// A mouth's bobs or licks a minute as its row has them now: the owner, the kind (<see cref="DpsRates"/>), as set.
    public Func<nint, int, float, float>? Rate;

    /// A mouth owner's speed as set, for the row: bobs or licks a minute.
    public float SpeedSet(nint owner, bool lick) => lick ? SetOf(owner).LickSpeed : SetOf(owner).BobSpeed;

    // ---------------------------------------------------------------- the settings

    private OralSet Mine() => new OralSet(config.OralBob, config.OralBobSpeed, config.OralBobFrom, config.OralBobTo,
        config.OralLick, config.OralLickSpeed, config.OralLickLength, config.OralTongue, config.OralLickVolume).Clamped();

    private static string Write(OralSet s)
    {
        static string N(float v) => BodySync.Number(v);
        return $"{(s.Bob ? 1 : 0)},{N(s.BobSpeed)},{N(s.BobFrom)},{N(s.BobTo)},{(s.Lick ? 1 : 0)},{N(s.LickSpeed)},{N(s.LickLength)},{(s.Tongue ? 1 : 0)},{N(s.LickVolume)}";
    }

    private static float[]? Numbers(string? value, int count)
    {
        var parts = value?.Split(',');
        if (parts?.Length != count) return null;
        var n = new float[count];
        for (var i = 0; i < count; i++)
            if (!BodySync.TryNumber(parts[i], out n[i])) return null;
        return n;
    }

    private static OralSet Parse(string? value) => Numbers(value, 9) is { } n
        ? new OralSet(n[0] != 0, n[1], n[2], n[3], n[4] != 0, n[5], n[6], n[7] != 0, n[8]).Clamped()
        : OralSet.Defaults;

    private static (float, float) ParseGap(string? value) => Numbers(value, 2) is { } n ? (OralSet.ClampGap(n[0]), OralSet.ClampGap(n[1])) : default;

    /// Whose settings move a mouth (S&amp;G's OralSetOf): mine for mine and for anyone else's, a partner's as sent, none of it
    /// for a partner who sent no profile. Stage 4's lick sounds go by its volume.
    public OralSet SetOf(nint actor) => whoseOf(actor) switch
    {
        BodyWhose.Partner => partnerSet,
        BodyWhose.Watched => watchedSet[actor],
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => default,
        _ => Mine(),
    };

    private float GapOf(nint actor, bool rim) => whoseOf(actor) switch
    {
        BodyWhose.Partner => rim ? partnerGap.Rim : partnerGap.Pussy,
        BodyWhose.Watched => rim ? watchedGap[actor].Rim : watchedGap[actor].Pussy,
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => 0f,
        _ => OralSet.ClampGap(rim ? config.OralRimGap : config.OralLickGap),
    };

    // ---------------------------------------------------------------- the frame

    public void Write(BodyFrame frame)
    {
        crouch.Legs.Begin(frame);
        var dt = Math.Clamp(frame.Dt, 0f, 0.1f);
        foreach (var link in dps.Links)
        {
            if (link.Spot != Spot.Mouth || link.Giver == 0 || link.Receiver == 0 || link.Giver == link.Receiver) continue;
            var set = SetOf(link.Receiver);
            if (link.Licks ? !set.Lick : !set.Bob) continue;
            // A new one, or one turned from a bob to a lick or back, starts from nothing.
            if (!runs.TryGetValue((link.Giver, link.Receiver), out var run) || run.Lick != link.Licks)
            {
                if (runs.Count > 32) runs.Clear();
                runs[(link.Giver, link.Receiver)] = run = new Run();
            }
            run.Lick = link.Licks;
            run.MouthHole = link.Hole;
            // As fast as its row in the DPS window has it now.
            if (Rate != null)
                set = set with { BobSpeed = Math.Clamp(Rate(link.Receiver, DpsRates.Bob, set.BobSpeed), 10f, 120f), LickSpeed = Math.Clamp(Rate(link.Receiver, DpsRates.Lick, set.LickSpeed), 10f, 150f) };
            run.Set = set;
            run.Frame = frame.Number;
            if (run.Rim != link.Rim)
            {
                run.Rim = link.Rim;
                run.Weight = 0f;
            }
            run.Gap = GapOf(link.Receiver, link.Rim);
        }
        if (runs.Count == 0) return;
        var keys = new List<(nint From, nint On)>(runs.Keys);
        // One whose mouth is on someone while another's is on them: their own first, knelt to it before they're measured.
        if (keys.Count > 1)
        {
            var owners = new HashSet<nint>();
            foreach (var key in keys) owners.Add(key.From);
            keys.Sort((a, b) => (owners.Contains(b.On) ? 1 : 0) - (owners.Contains(a.On) ? 1 : 0));
        }
        posedOn.Clear();
        foreach (var key in keys)
        {
            var run = runs[key];
            if (!DpsState.Alive(key.From) || !DpsState.Alive(key.On))
            {
                runs.Remove(key);
                continue;
            }
            try
            {
                if (!One(frame, frame.BodyOf(key.From), frame.BodyOf(key.On), run, dt)) runs.Remove(key);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[oral] {ex.Message}");
            }
        }
    }

    /// One mouth's bob or lick this frame; false: it's over.
    private bool One(BodyFrame frame, Body? from, Body? on, Run run, float dt)
    {
        var going = run.Frame == frame.Number;
        // Not drawn, a Lalafell (never started by the pipeline), or their mouth is at something else: let go meanwhile, and
        // eased back in after. A lick from nothing again, its reach and all.
        if (from == null || on == null || posedOn.Contains(on.Actor))
        {
            run.Weight = run.Lick ? 0f : MathF.Max(0f, run.Weight - dt / (run.Kneel ? LickEase : Ease));
            return going;
        }
        var speed = run.Lick ? run.Set.LickSpeed : run.Set.BobSpeed;
        var held = 0f;
        if (!run.Lick)
        {
            // S&G: a little faster as the climax builds, then down to as deep as it's set to go and held while the shaft
            // comes in it, the bob stopped; back to bobbing after.
            run.Pace = OralMath.Pace(run.Pace, SequenceSpeed?.Invoke() ?? 1f, dt);
            speed *= run.Pace;
            run.Come = OralMath.Come(run.Come, ComingInside?.Invoke(from.Actor) == true, dt);
            held = OralMath.SmoothStep(run.Come);
        }
        run.Phase = OralMath.Advance(run.Phase, speed, dt, out var topped, held);
        var ask = new LeanAsk { Lick = run.Lick, Fresh = run.Lick && run.Weight <= 0f };
        var fresh = run.Weight <= 0f;
        Vector3 goal, facing, along = Vector3.Zero;
        bool found, inReach = true;
        CrouchOwner(from, frame.Number);
        if (run.Lick)
        {
            found = run.Rim ? RimGoal(from, run, out goal, out facing, out along) : LickGoal(from, run, out goal, out facing, out along);
            (ask.Nod, ask.Sway) = OralMath.Lick(run.Phase, run.Set.LickLength, along);
            ask.LegsAt = goal;
        }
        else
        {
            if (fresh) run.DepthFix = run.Settled = 0f;
            // A mouth that's down by hand: crouched before the bob measures it against the shaft.
            if (crouch.LevelOf(on.Actor) is > 0.001f and var level) crouch.CrouchOne(on, level);
            found = BobGoal(from, on, run, fresh, out goal, out inReach, out var legsAt, out ask.BobStroke, out facing);
            if (run.Kneel) ask.LegsAt = legsAt;
        }
        ask.Paced = run.Lick || run.Kneel;
        run.Weight = Math.Clamp(run.Weight + (going && found && inReach ? 1f : -1f) * dt / (run.Lick || run.Kneel ? LickEase : Ease), 0f, 1f);
        if (!found || !inReach) run.Miss = miss;
        if (run.Weight <= 0f && !going) return false;
        if (!found || run.Weight <= 0.001f) return true;
        var w = Bones.SmoothStep(run.Weight);
        posedOn.Add(on.Actor);
        // Licking is always down to it; still on the knees from before: kept there and leant from.
        var legs = run.Lick || run.Kneel || crouch.Legs.Stances.ContainsKey(on.Actor);
        if (!crouch.Legs.Lean(on, goal, facing, w, legs, ask))
        {
            // Too far to lean to: nothing this frame, eased in again from nothing once near.
            run.Miss = "the lean failed: " + crouch.Legs.Miss;
            run.Weight = 0f;
            return true;
        }
        if (found && inReach) run.Miss = "";
        if (legs)
        {
            if (crouch.Legs.OralLegs.Count > 64) crouch.Legs.OralLegs.Clear();
            crouch.Legs.OralLegs[on.Actor] = (frame.Number, w);
        }
        if (!run.Lick)
        {
            FixDepth(on, run, dt);
            return true;
        }
        var react = reactions();
        react.Lick(on.Actor, w, run.Set.Tongue, run.Phase);
        // A rimjob leaves the clit alone.
        if (!run.Rim) react.ClitNote(from.Actor, OralMath.ClitDrag(run.Phase, run.Set.LickLength, along, Bones.SafeNormal(facing, Vector3.UnitZ)) * w, frame.Number);
        if (topped && w > 0.5f) react.LickTopped(from.Actor, on.Actor, Math.Clamp(run.Set.LickSpeed / 100f, 0.2f, 1.5f));
        return true;
    }

    /// The one with the shaft (or the one licked), kept on their knees or crouched now, before the mouth's goal is measured
    /// from their body; unless their own mouth is at someone, which has their legs.
    private void CrouchOwner(Body from, long frame)
    {
        var busy = false;
        foreach (var (key, run) in runs)
            if (key.On == from.Actor && run.Frame == frame) busy = true;
        if (!busy) crouch.Legs.HoldOne(from);
        if (crouch.LevelOf(from.Actor) > 0.001f) crouch.CrouchEarly(from);
    }

    /// The lean to a bob's middle leaves the mouth a centimetre or so off along the line: measured once it's been all the
    /// way in a moment (and the knees are down), and the middle moved along the line slowly to put it right. From nothing
    /// again once crouched or sat otherwise.
    private void FixDepth(Body on, Run run, float dt)
    {
        var level = crouch.LevelOf(on.Actor);
        var sat = BodyCrouch.Seated(on.Actor);
        if (MathF.Abs(level - run.FixLevel) > 0.01f || sat != run.FixSat)
        {
            run.DepthFix = run.Settled = 0f;
            run.FixLevel = level;
            run.FixSat = sat;
        }
        var landed = !crouch.Legs.Stances.TryGetValue(on.Actor, out var stance) || !stance.To.Kneel || stance.Down >= 0.99f;
        run.Settled = run.Weight >= 1f && landed ? run.Settled + dt : 0f;
        if (run.Settled <= FixAfter || !BodySpots.World(on, Spot.Mouth, run.MouthHole, out var entry, out _, out _, out _)) return;
        var off = Vector3.Dot(entry - run.Wanted, run.Along);
        if (float.IsFinite(off)) run.DepthFix = Math.Clamp(run.DepthFix - off * MathF.Min(1f, dt / FixTime), -FixMost, FixMost);
    }

    // ---------------------------------------------------------------- where the mouth goes

    private bool Missed(string why)
    {
        miss = why;
        return false;
    }

    /// Bobbing: where the lips go for the mouth to be halfway between the bob's two depths, along the line from the shaft's
    /// base to the mouth; <paramref name="stroke"/>: how far off that the bob has them now; <paramref name="facing"/>: back
    /// up that line, for the face to look down it; <paramref name="inReach"/>: near enough, as the bend has it.
    private bool BobGoal(Body from, Body on, Run run, bool fresh, out Vector3 goal, out bool inReach, out Vector3 legsAt, out Vector3 stroke, out Vector3 facing)
    {
        goal = legsAt = stroke = facing = default;
        inReach = false;
        if (dps.ShaftMetres(from.Actor) is not { } length || !(length > 0.01f) || !float.IsFinite(length)) return Missed("the shaft isn't measured yet");
        if (!DpsState.Chain(from, out var chain, out _) || !from.Read(chain[0], out var model, out _)) return Missed("no shaft base");
        var baseAt = from.RootAt + Vector3.Transform(model * from.RootScale, from.RootTurn);
        if (!BodySpots.World(on, Spot.Mouth, run.MouthHole, out var entry, out var way, out _, out _)) return Missed("no mouth spot");
        if (!crouch.Legs.MouthWorld(on, out var lips)) return Missed("no lips");
        var toEntry = entry - baseAt;
        var far = toEntry.Length();
        if (!float.IsFinite(far)) return Missed("the mouth spot isn't finite");
        // Starting with the mouth stood up a long way off it: down on the knees to it, kept the whole bob. Only to someone
        // stood up, and not when down already; any of that changing meanwhile eases it out to start again as it is.
        var free = crouch.LevelOf(on.Actor) <= 0.001f && !BodyCrouch.Seated(on.Actor) &&
                   crouch.Legs.MouthWorld(from, out var theirMouth) && theirMouth.Y - baseAt.Y > 0.35f * from.RootScale.Y;
        if (fresh) run.Kneel = free && far > KneelFar * length && lips.Y - baseAt.Y > KneelAbove * on.RootScale.Y;
        Vector3 along;
        if (run.Kneel)
        {
            // The mouth level with the shaft's base, toward the one knelt: by where they stand, not where their mouth is on
            // the way down.
            var toThem = on.RootAt - baseAt;
            toThem.Y = 0f;
            var off = toThem.Length();
            inReach = free && off <= KneelReach * on.RootScale.Y;
            if (!inReach)
                miss = !free ? "knelt to it no longer (crouched, sat, or they're lying down)"
                    : $"too far off to kneel to: {off * 100f:0} cm, {KneelReach * on.RootScale.Y * 100f:0} at most";
            var ahead = Vector3.Transform(Vector3.UnitZ, from.RootTurn);
            ahead.Y = 0f;
            along = off > 0.05f ? toThem / off : Bones.SafeNormal(ahead, Vector3.UnitZ);
        }
        else
        {
            inReach = far <= 2.2f * length;
            if (!inReach) miss = $"out of reach: the mouth {far * 100f:0} cm from the shaft's base, {2.2f * length * 100f:0} at most";
            along = far > 0.02f ? toEntry / far : Bones.SafeNormal(way, Vector3.UnitZ);
        }
        var bob = OralMath.Bob(baseAt, entry, along, length, run.Set.BobFrom, run.Set.BobTo, run.Phase, run.Come);
        goal = lips + bob.ToMiddle;
        stroke = bob.Stroke;
        facing = along;
        // The knees go by the middle as worked out, not by what the lean's put right with.
        legsAt = goal;
        run.Wanted = bob.Wanted;
        run.Along = along;
        goal += along * run.DepthFix;
        return float.IsFinite(goal.X + goal.Y + goal.Z + stroke.X + stroke.Y + stroke.Z) || Missed("the goal isn't finite");
    }

    /// Licking: where the lips go, on the clit in the hips' own frame, held off the skin about as far as the tongue
    /// reaches; which way the skin there faces; and up the body along it (world, a metre of theirs).
    private bool LickGoal(Body from, Run run, out Vector3 goal, out Vector3 facing, out Vector3 along)
    {
        goal = facing = along = default;
        if (!from.Read("j_kosi", out var hipsAt, out var hipsTurn)) return Missed("no hips");
        var unit = BodyCrouch.Unit(from);
        var raceScale = unit > 0f ? unit / OralMath.RubUnit : 1f;
        var (cm, outward, up) = OralMath.LickSpot(run.Set.Tongue, run.Gap);
        goal = from.RootAt + Vector3.Transform((hipsAt + Vector3.Transform(cm * (raceScale / 100f), hipsTurn)) * from.RootScale, from.RootTurn);
        facing = Vector3.Transform(Vector3.Transform(outward, hipsTurn), from.RootTurn);
        // The lick's length goes by their height, not their race's.
        along = Vector3.Transform(Vector3.Transform(up, hipsTurn) * from.RootScale, from.RootTurn);
        return (float.IsFinite(goal.X + goal.Y + goal.Z + along.X + along.Y + along.Z) && facing.LengthSquared() > 1e-6f) || Missed("the goal isn't finite");
    }

    /// A rimjob: where the lips go, on the anus as it's set up, from behind; the skin there faces back out of them, and
    /// <paramref name="along"/> is up their back.
    private bool RimGoal(Body from, Run run, out Vector3 goal, out Vector3 facing, out Vector3 along)
    {
        goal = facing = along = default;
        if (!BodySpots.World(from, Spot.Anus, AnusOf?.Invoke(from.Actor) ?? AnusSpot, out var at, out var way, out _, out _)) return Missed("no anus spot");
        var outward = -Bones.SafeNormal(way, Vector3.UnitZ);
        var near = ((run.Set.Tongue ? OralMath.LickNear : OralMath.LickNearBare) + run.Gap) / 100f * from.RootScale.Y;
        goal = at + outward * near;
        facing = outward;
        var up = Vector3.Transform(Vector3.UnitY, from.RootTurn);
        along = Bones.SafeNormal(up - outward * Vector3.Dot(up, outward), up) * from.RootScale.Y;
        return (float.IsFinite(goal.X + goal.Y + goal.Z + along.X + along.Y + along.Z) && along.LengthSquared() > 1e-6f) || Missed("the goal isn't finite");
    }
}
