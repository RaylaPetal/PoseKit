using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Dps;

/// <summary>
/// The hands of a hand DPS, as Slappy &amp; Grabby poses them: the hand's owner takes the giver's shaft and strokes it, or,
/// on a giver with no penis showing (or on the anus), fingers them. The arm is S&amp;G's natural arm (<see cref="NaturalArm"/>):
/// a hinge elbow swung to where the wrist can take the hand's turn, the collarbone helping, eased, blended in over 0.25 s and
/// back to the animation over 0.6 s, let go of for now when out of reach. Speed, amount and the rest are the hand owner's
/// (<see cref="HandSet"/>, profile keys <c>hl</c> and <c>hr</c>); the arm's settings are this screen's (<see cref="ArmSet"/>).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): HandDps.cs (UpdateHandDps, the strokes,
/// the fingering shapes and FingeringHand) and the hands' pass of Hands.cs (ApplyHandSet's grip and fingering branches,
/// ShaftGripFromArm, the natural arm loop, PoseFingers, WrapFingers, FingerReachBend, FingerFollow, BlendArm), numbers
/// unchanged. Left out, as PoseKit has none of them: grabs by mouse, slaps, the test toy and the
/// climax built up by one's own hand (SoloClimax.cs). Customize+'s turns on the arm are undone as S&amp;G does (SkinTrack.cs, CancelAfterUs). The frozen-pose rule is the pipeline's, so S&amp;G's own
/// bookkeeping for it is gone; only the arm's blend from the animation is kept.</remarks>
public sealed unsafe partial class DpsHands : IBodyWriter
{
    private const float ReachTime = 0.25f, ReleaseTime = 0.6f;
    private const float GripContact = 0.22f, GripTopStart = 45f, WristEasyBend = 50f, WristEasySide = 45f;
    private const float GripSize = 0.954f, PenisRadius = 0.018f;
    private const float HandTurnEase = 16f;
    private const float MaxShoulderTurn = 10f * MathF.PI / 180, ShoulderRiseFrom = 60f * MathF.PI / 180, ShoulderRiseMost = 40f * MathF.PI / 180;
    private const float ShoulderDrop = 0.2f;
    private const float FingerThickness = 0.008f;

    // The penis grip, from S&G's example animation (a right hand; mirrored for the left). Penis frame: Z base to tip,
    // X sideways, Y = Z x X.
    private static readonly Vector2 GripOffset = new(-0.0262f, 0.0136f);
    private static readonly Vector3 GripPalm = new(0.97f, 0.229f, 0.082f), GripFingers = new(0.187f, -0.919f, 0.346f);

    /// <summary>One hand on someone (S&amp;G's HandHold, what a hand DPS uses of it).</summary>
    internal sealed class Hold
    {
        public int Side;
        public nint Owner, Giver;
        /// A hand that helps a mouth by itself (PoseKit's own): 0 none, 1 holding the shaft's base, 2 resting on a thigh,
        /// 3 on the waist.
        public int Help;
        // A wiping hand (Help 4): the spot on the giver (their model space), the way the skin faces, how far round the rub is.
        public Vector3 SpotLocal, SpotNormal;
        /// Where the fingers point on that spot (the giver's model space); zero: the way the arm reaches.
        public Vector3 SpotFingers;
        /// How far a resting hand's fingers close round what it lies on (0: the open palm).
        public float Cup;
        public float Rub;
        /// How wide the hand on a spot goes round it (m, by their size): a rub's circle, next to nothing when it only presses.
        public float RubWide = 0.03f;
        /// A slap's hand: there in the wind-up's time and back in a slap's.
        public bool Quick;
        public int Thigh = -1;
        // A resting hand: which side of what it lies on the palm is on (the giver's model space), kept so it never swings round.
        public Vector3 RestRadial;
        public (nint, int) Key => (Owner, Help != 0 ? Side + 2 : Side);
        /// Fingering (no shaft), and the pussy (0) or the anus (1).
        public bool Finger;
        public int FingerWhich;
        /// Tapping, not stroking (a flaccid penis, or its owner's choice): the owner's choice, the hand turned round them,
        /// tilted and rolled (degrees), and where in the loop it was last seen (below 0: not yet).
        public bool Pat;
        public int PatMode;
        public Vector3 PatTurn;
        public double PatSeen = -1;
        /// The point of the shaft the grip was posed on this frame and the way it ran there (world), for the stroke follow.
        public Vector3 LinkAt, LinkDir;
        public bool LinkKnown;
        /// A resting hand: the area's shape it has now, the one found under it and since when, which way along a leg its
        /// fingers go (kept), and whether its spot is on a breast (milking).
        public TouchShape? Shape, ShapeFor;
        public bool ShapeSet, OnBreast;
        public double ShapeSince;
        public int LegWay;
        /// A resting hand's fingers' way as last settled (the giver's model space), and whether the area's own way was
        /// given up for twisting the wrist: both kept, so a hand reaching straight at the skin never swings round.
        public Vector3 RestWayKept;
        public bool ShapedOff;
        /// 0 to 1: blends in when taking hold, out when letting go.
        public float Weight;
        public bool Releasing, Away;
        public float FarFor;
        public long LinkFrame, PosedFrame = -10;
        /// The hand as posed last frame, before Customize+'s turns were undone (model space).
        public Matrix4x4 WantedHand;
        public bool HasWantedHand;
        public double WrongSince = -1;

        // The stroke, its owner's.
        public double Phase;
        public float GripT = 0.279f, Speed = 80f, Amount = 0.6f, FingerHigh, StrokeThick;
        public Vector2 StrokeNudge;
        public int GripFrom;
        public bool ThumbToBase;

        // The shaft where the hand is.
        public Vector3 GripPointWorld, ShaftDirWorld = Vector3.UnitZ, StrokeAt, StrokeDir;
        public bool StrokeKnown;
        public float ShaftScale = 1f, ShaftLength = 0.15f, Size = 1f;

        // The grip round it.
        public int GripThumb, GripTopFrom, GripAroundThumb;
        public bool ThumbAuto;
        public double GripWrongSince = -1;
        public float GripAround, GripTopRoom = GripTopStart;
        public bool GripAroundKnown, GripFlipping, GripHasLast;
        public double GripAt, GripFlipAt;
        public Vector3 GripFlipPalm, GripFlipFingers, GripLastPalm, GripLastFingers;

        // The arm.
        public Vector3 SmoothFace, SmoothFingers, Pole, ChestPole;
        public Quaternion Shoulder = Quaternion.Identity;
        public float ArmSwing, NaturalTwist;
        public bool HasArmSwing, HasNaturalTwist;
        public float? ArmGoal, NaturalRoll;
        public int ArmWay;
        public Vector3? NaturalAngles;
        // A resting hand's plain arm: the forearm's roll last frame, so it stays on its side of a half turn.
        public float Roll;
        public bool HasRoll;
        // For the jerk log: the elbow's way and the hand's turn against the chest last frame, the swing then, when last said.
        public Vector3 SeenElbow;
        public Quaternion SeenHand = Quaternion.Identity;
        public float SeenSwing;
        public long SeenFrame = -10;
        public double SaidAt;
        public readonly float[] CurlGoal = [float.NaN, float.NaN, float.NaN, float.NaN, float.NaN];
        public readonly float[] Curl = new float[5];

        // Fingering: where the wrist was posed against the giver's hips, the fingertip as measured, the knuckles' furthest spot.
        public Vector3 FollowLocal, FingerReachWorld;
        public Quaternion FollowRel = Quaternion.Identity;
        public long FollowFrame = -1, FingerInFrame = -1, FingerReachFrame = -1;
        public float FingerDepth, FingerOff;
        public bool FingerIn;
        public double FingerInAt = -10;

        // For the Debug panel.
        public float Reach, Distance;
        public string AwayWhy = "";
    }

    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly BodyRegistry registry;
    private readonly HandSkin skin;
    private readonly ShaftTouches touches;
    private readonly BodyCrouch crouch;
    private readonly Func<nint, BodyWhose> whoseOf;
    private readonly Func<nint, bool?> fingered;
    private readonly Func<nint, Spot, DpsHole> holeOf;
    private readonly Func<BodyReactions?> reactions;
    private readonly Dictionary<(nint Owner, int Side), Hold> holds = [];
    private readonly HashSet<int> touched = [];
    private readonly Dictionary<int, hkQsTransformf> blendFrom = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private ArmSet arm = ArmSet.Defaults;
    private long number;
    private double now;
    private double warnedAt = -10;

    public DpsHands(Configuration config, DpsState dps, BodyRegistry registry, HandSkin skin, ShaftTouches touches, BodyCrouch crouch,
        Func<nint, BodyWhose> whoseOf, Func<nint, bool?> fingered, Func<nint, Spot, DpsHole> holeOf, Func<BodyReactions?> reactions, BodySync sync)
    {
        this.config = config;
        this.dps = dps;
        this.registry = registry;
        this.skin = skin;
        this.touches = touches;
        this.crouch = crouch;
        this.whoseOf = whoseOf;
        this.fingered = fingered;
        this.holeOf = holeOf;
        this.reactions = reactions;
        Follow = new FollowWriter(this);
        help = new HelpWriter(this);
        hugReach = new HugWriter(this);
        Knock = new KnockWriter(this);
        Lift = new StepWriter(LiftHeldShafts, "shaft lift");
        Grips = new StepWriter(FollowStrokeGrips, "stroke follow");
        watchedTap[0] = sync.AddProfileKey("tl", () => OwnTap(0).Write(), TapSet.Parse);
        watchedTap[1] = sync.AddProfileKey("tr", () => OwnTap(1).Write(), TapSet.Parse);
        dps.DepthChanged += NoteMouth;
        // Each hand's settings are its owner's (S&G's HandStrokeOf(side, SettingsFor(on))).
        watchedSet[0] = sync.AddProfileKey("hl", () => Own(0).Write(), HandSet.Parse);
        watchedSet[1] = sync.AddProfileKey("hr", () => Own(1).Write(), HandSet.Parse);
        watchedThumbAuto = sync.AddProfileKey("ta", () => config.HandThumbAuto ? null : "0", value => value != "0");
    }

    // Each member's and each watched body's hands, as sent.
    private readonly PerBody<TapSet>[] watchedTap = new PerBody<TapSet>[2];
    private readonly PerBody<HandSet>[] watchedSet = new PerBody<HandSet>[2];
    private readonly PerBody<bool> watchedThumbAuto;

    /// Registered at the start of the MouthHoles slot: a fingering hand put back on the hips it's in, once everything that
    /// moves a body this frame has (S&amp;G's ApplyFingerFollow).
    public IBodyWriter Follow { get; }

    // ---------------------------------------------------------------- the settings

    /// Whether a stroking hand's thumb end is picked by where its arm comes from (its owner's setting, key <c>ta</c>).
    private bool ThumbAutoOf(nint owner) => whoseOf(owner) switch
    {
        BodyWhose.Partner or BodyWhose.Watched => watchedThumbAuto[owner],
        _ => config.HandThumbAuto,
    };

    /// Why this player's hand isn't on what it was put on, in words; empty when it is, or when nothing was asked of it.
    public string Why(nint owner, int side)
    {
        var asked = false;
        foreach (var l in dps.Links) asked |= l.Receiver == owner && l.Spot == (side == 0 ? Spot.LeftHand : Spot.RightHand);
        foreach (var h in dps.SelfHands) asked |= h.Actor == owner && h.Side == side;
        if (!asked) return "";
        if (!holds.TryGetValue((owner, side), out var hold) || hold.Releasing) return "waiting: the body isn't read yet, or there's nothing there for a hand";
        return hold.Away ? $"let go for now: {hold.AwayWhy}" : "";
    }

    private HandSet Own(int side) => (side == 0 ? config.HandLeft : config.HandRight)?.ToSet() ?? HandSet.Defaults;

    /// Whose settings move a hand: its owner's; mine for anyone else's (the Debug tests), S&amp;G's defaults for a partner who
    /// sent none.
    public HandSet SetOf(nint owner, int side) => whoseOf(owner) switch
    {
        BodyWhose.Partner or BodyWhose.Watched => watchedSet[side][owner],
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => HandSet.Defaults,
        _ => Own(side),
    };

    private ArmSet Arm() => new ArmSet(config.ArmElbowOut, config.ArmElbowDown, config.ArmElbowBack, config.ArmElbowTurn, config.ArmElbowDrop, config.ArmElbowEase,
        config.ArmSteadyElbows, config.ArmAvoidBody, config.ArmClearance, config.ArmShoulderHelp, config.ArmGripTilt, config.ArmHandDistance / 100f,
        config.ArmPenisFit, config.ArmWrapFingers, config.ArmLetGoPast, config.ArmFaceAwayAngle).Clamped();

    // ---------------------------------------------------------------- what the Debug panel and others ask

    /// What a hand is doing: 0 nothing, 1 fingering, 2 stroking, 3 tapping (the settings light the one going on).
    /// Whether this arm is a hand's right now: a grip, fingering, a tap, or a hand laid on someone or on oneself.
    public bool ArmTaken(nint owner, int side) => holds.ContainsKey((owner, side)) || ToyArm(owner, side) || Resting?.Invoke(owner, side) == true;

    /// An arm resting on the one a DPS is with (<see cref="DpsRest"/>), which keeps its own hands.
    public Func<nint, int, bool>? Resting;

    /// A hand off to slap: it is back in a moment.
    public bool QuickHand(nint owner, int side) => holds.TryGetValue((owner, side + 2), out var hold) && hold.Quick;

    /// Whether nothing here has this hand: no grip, fingering or tap, no helping hand, no toy.
    public bool HandFree(nint owner, int side) => !holds.ContainsKey((owner, side)) && !holds.ContainsKey((owner, side + 2)) && !ToyArm(owner, side);

    public int ModeOf(nint owner, int side) => holds.TryGetValue((owner, side), out var hold) && !hold.Releasing ? hold.Finger ? 1 : hold.Pat ? 3 : 2 : 0;

    /// The hands going on, in words, for the Debug panel.
    public string DebugLine()
    {
        if (holds.Count == 0) return "no hand";
        var text = "";
        foreach (var hold in holds.Values)
        {
            var bend = fingerBend.TryGetValue(hold.Owner, out var b) ? b.Eased * 180f / MathF.PI : 0f;
            text += (text.Length > 0 ? "\n" : "") +
                    FormattableString.Invariant($"{(hold.Side == 0 ? "left" : "right")} hand {(hold.Finger ? hold.FingerWhich == 1 ? "fingers the anus" : "fingers" : "strokes")}: ") +
                    FormattableString.Invariant($"weight {hold.Weight:0.00}{(hold.Releasing ? ", letting go" : "")}{(hold.Away ? $", away ({hold.AwayWhy})" : "")}, ") +
                    FormattableString.Invariant($"at {hold.GripT:0.00}, reach {hold.Distance:0.00} of {hold.Reach:0.00} m, elbow swung {hold.ArmSwing:0}°") +
                    (hold.Finger ? FormattableString.Invariant($", fingertip {hold.FingerOff * 100f:0.0} cm off, {(FingersIn(hold) ? "in" : "out")}, bent {bend:0}°") : "");
        }
        return text;
    }

    private bool HoleTaken(nint actor, int which)
    {
        var spot = which == 1 ? Spot.Anus : Spot.Pussy;
        foreach (var link in dps.Links)
            if (link.Receiver == actor && link.Spot == spot && link.UsesShaft) return true;
        return false;
    }

    /// The fingers are in her (measured as posed, just now): only then does she open, as deep as they are.
    private bool FingersIn(Hold hold) => hold.FingerIn && hold.FingerInFrame >= number - 3;

    /// The fingers have been in within the last moment: the strokes' sounds and moans go by it, so a tip just out at the
    /// shallow end doesn't stop and start them every stroke.
    private bool FingersInLately(Hold hold) => hold.FingerInFrame < number - 3 || now - hold.FingerInAt < 0.7;

    // ---------------------------------------------------------------- the frame

    public void Write(BodyFrame frame)
    {
        var dt = Math.Clamp(frame.Dt, 0f, 0.1f);
        number = frame.Number;
        now = clock.Elapsed.TotalSeconds;
        arm = Arm();
        strokeLinks.Clear();
        try
        {
            TakeHolds(frame, dt);
            var owners = new HashSet<nint>();
            foreach (var key in holds.Keys)
                if (key.Side < 2) owners.Add(key.Owner);
            // Someone still bent forward from a fingering that's over: eased up, never in one frame.
            foreach (var actor in fingerBend.Keys) owners.Add(actor);
            foreach (var owner in owners)
            {
                var body = DpsState.Alive(owner) ? frame.BodyOf(owner) : null;
                var set = new Hold?[2];
                for (var side = 0; side < 2; side++)
                {
                    if (!holds.TryGetValue((owner, side), out var hold)) continue;
                    // Nothing to pose it on, and nothing asking for it any more: gone.
                    if (body == null && (hold.Releasing || !DpsState.Alive(owner))) holds.Remove((owner, side));
                    else set[side] = hold;
                }
                if (body == null) fingerBend.Remove(owner);
                else PoseSet(frame, body, set, dt);
            }
            PoseToys(frame, dt);
        }
        catch (Exception ex)
        {
            if (now - warnedAt > 5)
            {
                warnedAt = now;
                Plugin.Log.Warning($"[body] hands: {ex.Message}");
            }
        }
        touches.Publish();
    }

    /// S&amp;G's UpdateHandDps: each hand link's hold taken, kept or let go, and its stroke moved on.
    private void TakeHolds(BodyFrame frame, float dt)
    {
        // Hands on a partner's, then each one's own on themselves (a hand already on someone stays there).
        var asked = new List<(nint Giver, nint Receiver, int Side, bool Anal)>();
        foreach (var l in dps.Links)
            if (BodySpots.IsHand(l.Spot) && l.Giver != l.Receiver) asked.Add((l.Giver, l.Receiver, l.Spot == Spot.LeftHand ? 0 : 1, l.Anal));
        foreach (var (actor, selfSide, selfAnal) in dps.SelfHands)
            if (!asked.Exists(x => x.Receiver == actor && x.Side == selfSide)) asked.Add((actor, actor, selfSide, selfAnal));
        foreach (var link in asked)
        {
            var side = link.Side;
            var key = (link.Receiver, side);
            var which = link.Anal ? 1 : 0;
            // The anus: fingered whatever's in front. Else by what the giver shows; not known yet, the hand waits.
            bool? finger = link.Anal ? true : fingered(link.Giver);
            if (holds.TryGetValue(key, out var hold) && !hold.Releasing && hold.Giver == link.Giver)
            {
                // Her body changed under it (a shaft now, or none) for a moment: let go and taken again the other way; a
                // blip changes nothing. Switched between the front and the anus, or a shaft into the hole: at once.
                if (hold.Finger && (hold.FingerWhich == 1) != link.Anal) hold.WrongSince = now - 1;
                else if (finger is { } known)
                {
                    if (known == hold.Finger) hold.WrongSince = -1;
                    else if (hold.WrongSince < 0) hold.WrongSince = now;
                }
                var changed = (hold.WrongSince >= 0 && now - hold.WrongSince > 0.4) || (hold.Finger && HoleTaken(link.Giver, hold.FingerWhich));
                if (!changed)
                {
                    hold.LinkFrame = number;
                    Stroke(hold, dt);
                    continue;
                }
                holds.Remove(key);
            }
            if (finger is not { } fingers) continue;
            var giver = frame.BodyOf(link.Giver);
            if (giver == null || frame.BodyOf(link.Receiver) == null) continue;
            var size = 1f;
            if (fingers)
            {
                // Not while a DPS is in that hole, and only where the spot is found.
                var spot = which == 1 ? Spot.Anus : Spot.Pussy;
                if (HoleTaken(link.Giver, which) || !BodySpots.World(giver, spot, holeOf(link.Giver, spot), out _, out _, out _, out _)) continue;
                // The other hand is in there already: this one does nothing.
                if (Other(link.Receiver, side) is { Finger: true } other && other.Giver == link.Giver && other.FingerWhich == which) continue;
            }
            else
            {
                if (!DpsState.Chain(giver, out _, out _)) continue;
                size = giver.Size;
                registry.RequestMeasure(link.Giver);
            }
            if (holds.Count > 16) holds.Clear();
            holds[key] = hold = new Hold { Side = side, Owner = link.Receiver, Giver = link.Giver, Finger = fingers, FingerWhich = which, Size = size, LinkFrame = number };
            // The second hand on a shaft the first already strokes: a little behind it.
            if (Other(link.Receiver, side) is { } first && first.Giver == link.Giver) hold.Phase = first.Phase - 0.9;
            Stroke(hold, dt);
        }
        foreach (var hold in holds.Values)
            if (hold.Help == 0 && hold.LinkFrame != number) hold.Releasing = true;
    }

    /// The owner's other hand, when it's in a hand DPS too and not letting go.
    private Hold? Other(nint owner, int side) =>
        holds.TryGetValue((owner, 1 - side), out var other) && other is { Help: 0, Releasing: false } ? other : null;

    /// How far the shaft this hand strokes is in a mouth right now (m): the bend's, last frame; not known yet, about half.
    /// NaN: it's in no mouth.
    private float InMouth(Hold hold)
    {
        foreach (var link in dps.Links)
        {
            if (link.Giver != hold.Giver || link.Spot != Spot.Mouth || link.Licks) continue;
            return reactions()?.Mouths.TryGetValue(link.Receiver, out var m) == true && m.LastIn >= 0f ? m.LastIn : MathF.Max(hold.ShaftLength, 0.05f) * 0.5f;
        }
        return float.NaN;
    }

    private void Stroke(Hold hold, float dt)
    {
        var set = SetOf(hold.Owner, hold.Side).Clamped();
        // As fast as its row in the DPS window has it now (set there by its owner or the one it's on).
        if (Rate != null) set = set with { Speed = Math.Clamp(Rate(hold.Owner, hold.Side, set.Speed), 10f, 240f) };
        var own = hold.Owner == hold.Giver && hold.Help == 0;
        // Their own climax building: quicker, past 240 too if it was at it already; slow after.
        var buildUp = own ? SoloSpeed?.Invoke(hold.Owner) ?? 1f : 1f;
        if (buildUp != 1f) set = set with { Speed = Math.Clamp(set.Speed * buildUp, 10f, 240f * MathF.Max(1f, buildUp)) };
        var phaseBefore = hold.Phase;
        hold.Speed = set.Speed;
        hold.Amount = set.Amount;
        hold.Phase = HandMath.Advance(hold.Phase, dt, set.Speed);
        // Climaxing, their own hand on their own shaft: down at the base, held there till it's over. Fingering themselves,
        // coming: pushed in deep and held, in again on each wave.
        var held = false;
        if (own && !hold.Finger && ShaftComing?.Invoke(hold.Owner) == true)
        {
            hold.Phase = 0;
            held = true;
        }
        else if (own && hold.Finger && SoloHold?.Invoke(hold.Owner) is { } heldAt)
        {
            hold.Phase = heldAt;
            held = true;
        }
        var gripWanted = hold.Finger ? HandMath.FingerStroke(hold.Phase) : HandMath.StrokeUnderLips(HandMath.StrokeGripAt(hold.Phase, hold.ShaftLength, set.Amount,
            Other(hold.Owner, hold.Side) is { Finger: false } other && other.Giver == hold.Giver, hold.Side), hold.ShaftLength, InMouth(hold));
        hold.GripT = held ? hold.GripT + (gripWanted - hold.GripT) * MathF.Min(1f, dt * 10f) : gripWanted;
        // Moved off the shaft or, fingering, off her pussy: each its own, so a shaft's don't carry over.
        hold.StrokeNudge = hold.Finger ? new Vector2(set.FingerLeft, set.FingerForward) : new Vector2(set.Left, set.Up);
        hold.FingerHigh = hold.Finger ? set.FingerHigh : 0f;
        if (hold.Finger) return;
        hold.GripFrom = set.From;
        hold.StrokeThick = set.Thick;
        hold.ThumbToBase = set.Thumb == 1;
        hold.ThumbAuto = ThumbAutoOf(hold.Owner);
        StrokePat(hold, dt, phaseBefore);
    }

    /// A character's own climax (SoloClimax): how much faster their hands on themselves go, and where fingers are held.
    public Func<nint, float>? SoloSpeed { get; set; }
    public Func<nint, double?>? SoloHold { get; set; }
    /// A character's shaft is throbbing now (and a moment after).
    public Func<nint, bool>? ShaftComing { get; set; }

    /// A hand's strokes a minute as its row has them now: the owner, the side, and as set.
    public Func<nint, int, float, float>? Rate { get; set; }

    private static int ArmTop(Body body, int side, int upper) => body.Index($"j_sako_{BodyIk.SideName[side]}") is >= 0 and var collar ? collar : upper;

    /// S&amp;G's ApplyHandSet for one character's hands.
    private void PoseSet(BodyFrame frame, Body body, Hold?[] set, float dt, bool bend = true)
    {
        touched.Clear();
        // Fingering out of the arm's reach: bent forward at the lower back to it, before the arms.
        if (bend) ReachBend(body, set, dt);
        // PoseKit's own: the upper body and head go with the hands, before the arms reach from them.
        Sway(body, set, dt, helping: !bend);
        // What a hand blends in from and out to: the arm as the body now has it.
        blendFrom.Clear();
        for (var side = 0; side < 2; side++)
        {
            if (set[side] == null) continue;
            var upper = body.Index($"j_ude_a_{BodyIk.SideName[side]}");
            if (upper < 0)
            {
                holds.Remove(set[side]!.Key);
                set[side] = null;
                continue;
            }
            foreach (var index in body.Subtree(ArmTop(body, side, upper))) blendFrom[index] = body.Now(index);
        }
        var bodyUp = Vector3.UnitY;
        if (body.Read("j_kosi", out var pelvis, out _) && body.Read("j_sebo_c", out var chest, out _)) bodyUp = Bones.SafeNormal(chest - pelvis, Vector3.UnitY);
        for (var side = 0; side < 2; side++)
        {
            if (set[side] is not { } hold) continue;
            var giver = DpsState.Alive(hold.Giver) ? frame.BodyOf(hold.Giver) : null;
            if (giver == null)
            {
                // Whoever it was on is gone: nothing to reach for, the arm is the animation's again.
                holds.Remove(hold.Key);
                continue;
            }
            PoseHand(frame, body, giver, hold, bodyUp, dt);
            if (hold.Releasing && hold.Weight <= 0f) holds.Remove(hold.Key);
        }
    }

    private void PoseHand(BodyFrame frame, Body body, Body giver, Hold hold, Vector3 bodyUp, float dt)
    {
        var side = hold.Side;
        var s = BodyIk.SideName[side];
        hold.Weight = Math.Clamp(hold.Weight + (hold.Releasing || hold.Away ? -dt / (hold.Quick ? 0.45f : ReleaseTime) : dt / (hold.Quick ? Slaps.Slaps.WindTime : ReachTime)), 0f, 1f);
        int upper = body.Index($"j_ude_a_{s}"), fore = body.Index($"j_ude_b_{s}"), hand = body.Index($"j_te_{s}");
        if (!body.Read(upper, out var shoulder, out _) || !body.Read(fore, out _, out _) || !body.Read(hand, out _, out _))
        {
            holds.Remove(hold.Key);
            return;
        }
        tubeOn = false;
        roundOn = false;
        var unit = 1f / body.Size;
        // Customize+ changes the arm and hand after PoseKit. Its turns are undone bone by bone at the end; its sizes and
        // shifts stay (a profile's bigger hand or longer arm), so the hand is aimed through what they do to it: how it was
        // drawn last frame against how it was posed.
        var cancelling = config.ArmCancelChanges && body.LocalChange != null;
        Matrix4x4 handDelta;
        if (!cancelling) handDelta = body.ChangeOf(hand);
        else handDelta = hold.HasWantedHand && body.DrawnLast(hand, out var drawnHand) && Matrix4x4.Invert(hold.WantedHand, out var wantedUndo)
            ? wantedUndo * drawnHand : Matrix4x4.Identity;
        if (!float.IsFinite(handDelta.M11) || !float.IsFinite(handDelta.M41)) handDelta = Matrix4x4.Identity;
        // The hand's size as drawn, for the fingers' thickness.
        var handGrow = Math.Clamp((new Vector3(handDelta.M11, handDelta.M12, handDelta.M13).Length() + new Vector3(handDelta.M21, handDelta.M22, handDelta.M23).Length() +
            new Vector3(handDelta.M31, handDelta.M32, handDelta.M33).Length()) / 3, 0.5f, 2f);
        if (!float.IsFinite(handGrow)) handGrow = 1;
        var palmTarget = shoulder;
        var palmFace = Vector3.UnitZ;
        var fingerWay = -Vector3.UnitY;
        // A helping hand that rests on a thigh, the waist or a spot of skin: an open palm laid on it, none of the grip's work.
        var pat = hold.Pat && !hold.Finger && hold.Help == 0;
        var rest = hold.Help >= 2 || pat;
        var grip = !hold.Finger && !rest;
        var fingering = false;
        var finger = default(FingerTarget);
        if (grip)
        {
            // The shaft as posed this very frame (the soft penis ran before the hands), the hand riding it.
            hold.LinkKnown = StrokeShaftNow(giver, hold, out var nowAt, out var nowDir);
            if (hold.LinkKnown)
            {
                hold.LinkAt = nowAt;
                hold.LinkDir = nowDir;
                SmoothStroke(giver, hold, nowAt, nowDir, dt);
            }
            if (hold.GripPointWorld == Vector3.Zero)
            {
                holds.Remove(hold.Key);
                return;
            }
            var gripPoint = body.ToModel(hold.GripPointWorld);
            var z = Bones.SafeNormal(body.DirToModel(hold.ShaftDirWorld), Vector3.UnitZ);
            ShaftFrame(body, giver, z, out var x, out var y);
            if (hold.StrokeNudge != Vector2.Zero) gripPoint += (x * hold.StrokeNudge.X + y * hold.StrokeNudge.Y) * MathF.Max(hold.ShaftScale, 0.3f) * unit;
            var mirror = side == 0 ? -1f : 1f;
            var scaleBy = hold.Size / GripSize;
            palmFace = Bones.SafeNormal(x * GripPalm.X * mirror + y * GripPalm.Y + z * GripPalm.Z, palmFace);
            fingerWay = Bones.SafeNormal(x * GripFingers.X * mirror + y * GripFingers.Y + z * GripFingers.Z, fingerWay);
            // The tube: the shaft's thickness, measured from the giver's model when that's done (times how snug), grown
            // with its bones' scale; the palm sits on it.
            tubeOn = true;
            tubeAt = gripPoint;
            tubeDir = z;
            var measured = registry.MeasuredRadius(hold.Giver);
            tubeRadius = (measured > 0 ? measured * arm.PenisFit : PenisRadius) * hold.ShaftScale * unit;
            if (hold.StrokeThick != 0) tubeRadius = MathF.Max(0.004f, tubeRadius + hold.StrokeThick * unit);
            fingerThickness = FingerThickness * scaleBy * handGrow;
            var radial = Bones.SafeNormal(x * GripOffset.X * mirror + y * GripOffset.Y, -x * mirror);
            // Made for where the arm comes from: in front, behind, the side, above.
            var armGrip = ShaftGripFromArm(hold, side, gripPoint, z, x, y, shoulder, out var armRadial, out _, out var armFingers);
            if (armGrip)
            {
                radial = armRadial;
                fingerWay = armFingers;
            }
            palmTarget = gripPoint + radial * (tubeRadius + 0.01f * scaleBy + arm.HandDistance * unit);
            // The shaft across the fingers' base, not the palm's middle: there the fingers reach right round it.
            if (armGrip) palmTarget -= fingerWay * GripHandLength(body, side) * GripContact;
            palmFace = -radial;
        }
        else if (pat)
        {
            // Tapping: the hand hangs in front of it, palm to the body, and the wrist flicks the fingers onto it.
            if (!PatFrame(giver, hold, out var wristWorld, out var frontWorld, out var upWorld))
            {
                holds.Remove(hold.Key);
                return;
            }
            PatMath.HandPose(hold.Phase, hold.Amount, hold.Size, unit, hold.StrokeNudge, hold.FingerHigh, hold.PatTurn, body.ToModel(wristWorld),
                Bones.SafeNormal(body.DirToModel(frontWorld), Vector3.UnitZ), Bones.SafeNormal(body.DirToModel(upWorld), Vector3.UnitY), shoulder,
                out palmTarget, out palmFace, out fingerWay);
        }
        else if (rest)
        {
            if (ThighNow(body, giver, hold, out var nowAt, out var nowDir)) SmoothStroke(giver, hold, nowAt, nowDir, dt);
            if (hold.GripPointWorld == Vector3.Zero)
            {
                holds.Remove(hold.Key);
                return;
            }
            // What it lies on is a round thing with this middle line; the palm goes on its surface.
            var middle = body.ToModel(hold.GripPointWorld);
            var z = Bones.SafeNormal(body.DirToModel(hold.ShaftDirWorld), Vector3.UnitZ);
            Vector3 radial;
            if (hold.Help >= 4) radial = Bones.SafeNormal(body.DirToModel(giver.DirToWorld(hold.SpotNormal)), Vector3.UnitZ);
            else
            {
                // The side nearest the shoulder, taken once and then only drifting: a bobbing head mustn't walk the hand round.
                var toMe = shoulder - middle;
                var nearest = Bones.SafeNormal(toMe - z * Vector3.Dot(toMe, z), Vector3.UnitZ);
                var kept = giver.DirToModel(body.DirToWorld(nearest));
                hold.RestRadial = hold.RestRadial == Vector3.Zero ? kept : Bones.SafeNormal(Vector3.Lerp(hold.RestRadial, kept, 1 - MathF.Exp(-dt * 1.2f)), kept);
                radial = body.DirToModel(giver.DirToWorld(hold.RestRadial));
                radial = Bones.SafeNormal(radial - z * Vector3.Dot(radial, z), nearest);
            }
            roundRadius = ThighRadius * hold.ShaftScale * unit;
            roundAt = middle;
            roundDir = z;
            roundOn = true;
            palmTarget = middle + radial * (roundRadius + 0.02f + arm.HandDistance * unit);
            palmFace = -radial;
            if (hold.Help >= 4 && hold.SpotFingers != Vector3.Zero)
            {
                // Told which way (milking): that way, with the fitted hand where there is one.
                fingerWay = Bones.SafeNormal(body.DirToModel(giver.DirToWorld(hold.SpotFingers)), fingerWay);
                // A slap along a shaft: whichever way along it carries on from the arm, never bent back at the wrist (S&G).
                if (hold.Quick && Vector3.Dot(fingerWay, palmTarget - shoulder) < 0) fingerWay = -fingerWay;
                AreaShape(body, giver, hold, body.ToWorld(middle + radial * roundRadius), radial, fingerWay, out _, out _, out _);
            }
            // The area's hand shape and its fingers' way (S&G's resting hand); on a leg, along the leg.
            else fingerWay = RestWay(body, giver, hold, middle + radial * roundRadius, radial, shoulder, Bones.SafeNormal(palmTarget - shoulder, fingerWay), dt);
        }
        else if (FingerTargetOf(body, giver, hold, shoulder, out finger))
        {
            fingering = true;
            palmTarget = finger.Knuckle;
            palmFace = finger.PalmFace;
            fingerWay = finger.FingerWay;
            // Her opening a little round them, by the one hand in her, never as well as a shaft, and only once they're
            // really in her (last frame's measure), as deep as they are.
            if (FingersIn(hold) && !HoleTaken(hold.Giver, hold.FingerWhich))
                reactions()?.FingerNote(hold.Giver, hold.FingerWhich == 1 ? Spot.Anus : Spot.Pussy, MathF.Max(hold.FingerDepth, 0f),
                    HandMath.FingerOpen * Bones.SmoothStep(hold.Weight));
        }
        else
        {
            // Her hips can't be read this frame: the arm is left as animated.
            return;
        }

        // The fingers must lie across the palm: where they're meant to point is nearly the way the palm faces, they go the
        // way the arm reaches instead (eased between the two, so nothing jumps).
        {
            var flat = fingerWay - palmFace * Vector3.Dot(fingerWay, palmFace);
            var sure = Math.Clamp(flat.Length() / 0.5f, 0f, 1f);
            if (sure < 1)
            {
                var armWay = palmTarget - shoulder;
                armWay -= palmFace * Vector3.Dot(armWay, palmFace);
                if (armWay.LengthSquared() > 1e-8f)
                {
                    armWay = Vector3.Normalize(armWay);
                    var meant = flat.LengthSquared() > 1e-8f ? Vector3.Normalize(flat) : armWay;
                    var palmAxis = Vector3.Normalize(palmFace);
                    var apart = MathF.Atan2(Vector3.Dot(Vector3.Cross(armWay, meant), palmAxis), Vector3.Dot(armWay, meant));
                    fingerWay = Bones.SafeNormal(Vector3.Transform(armWay, Quaternion.CreateFromAxisAngle(palmAxis, apart * sure)), fingerWay);
                }
            }
        }
        // The hand's turn eased (fingering: eased already; again, the fingers lagged off the way in as she moved).
        if (!fingering && !pat)
        {
            if (hold.SmoothFace == Vector3.Zero || hold.SmoothFingers == Vector3.Zero)
            {
                hold.SmoothFace = palmFace;
                hold.SmoothFingers = fingerWay;
            }
            else
            {
                var turnStep = 1 - MathF.Exp(-dt * HandTurnEase);
                hold.SmoothFace = Bones.SafeNormal(Vector3.Lerp(hold.SmoothFace, palmFace, turnStep), palmFace);
                hold.SmoothFingers = Bones.SafeNormal(Vector3.Lerp(hold.SmoothFingers, fingerWay, turnStep), fingerWay);
            }
            palmFace = hold.SmoothFace;
            fingerWay = Bones.SafeNormal(hold.SmoothFingers - palmFace * Vector3.Dot(hold.SmoothFingers, palmFace), fingerWay);
        }

        // Aimed so the hand as drawn (after Customize+'s sizes) lands there.
        var tipWanted = finger.Tip;
        fingerDelta = handDelta;
        if (Matrix4x4.Invert(handDelta, out var handUndo))
        {
            palmTarget = Vector3.Transform(palmTarget, handUndo);
            palmFace = Bones.SafeNormal(Vector3.TransformNormal(palmFace, handUndo), palmFace);
            fingerWay = Bones.SafeNormal(Vector3.TransformNormal(fingerWay, handUndo), fingerWay);
        }

        // The shoulder helps a little: the collarbone turns toward where the hand is going, then the arm does the rest.
        var collar = body.Index($"j_sako_{s}");
        if (collar >= 0 && arm.ShoulderHelp > 0 && body.Read(collar, out var collarAt, out _) && body.Read(upper, out var shoulderAt, out _))
        {
            // Down only a little: a collarbone hardly drops.
            var shoulderNowWay = Bones.SafeNormal(shoulderAt - collarAt, Vector3.UnitX);
            var shoulderGoWay = Bones.SafeNormal(palmTarget - collarAt, shoulderNowWay);
            if (shoulderGoWay.Y < shoulderNowWay.Y)
                shoulderGoWay = Bones.SafeNormal(new Vector3(shoulderGoWay.X, shoulderNowWay.Y + (shoulderGoWay.Y - shoulderNowWay.Y) * ShoulderDrop, shoulderGoWay.Z), shoulderGoWay);
            var shoulderWanted = Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(shoulderNowWay, shoulderGoWay), arm.ShoulderHelp);
            var shoulderAngle = 2 * MathF.Acos(Math.Clamp(MathF.Abs(shoulderWanted.W), 0f, 1f));
            if (shoulderAngle > MaxShoulderTurn) shoulderWanted = Quaternion.Slerp(Quaternion.Identity, shoulderWanted, MaxShoulderTurn / shoulderAngle);
            // Reaching up, the shoulder rises with the arm: nothing below about chest height, then a third of the arm's
            // rise past that, 40 degrees at most.
            var armWay = Bones.SafeNormal(palmTarget - shoulderAt, -bodyUp);
            var armRaised = MathF.Acos(Math.Clamp(Vector3.Dot(armWay, -bodyUp), -1f, 1f));
            var rise = Math.Clamp((armRaised - ShoulderRiseFrom) / 3f, 0f, ShoulderRiseMost);
            var riseAxis = Vector3.Cross(shoulderNowWay, bodyUp);
            if (rise > 0.001f && riseAxis.LengthSquared() > 1e-6f)
                shoulderWanted = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(riseAxis), rise) * shoulderWanted);
            hold.Shoulder = Quaternion.Normalize(Quaternion.Slerp(hold.Shoulder, shoulderWanted, 1 - MathF.Exp(-dt * arm.ElbowEase)));
            Turn(body, collar, collarAt, hold.Shoulder);
        }
        // Round both bodies, not through them: this one's torso and the giver's.
        var torsoOn = arm.AvoidBody && skin.BuildTorso(body, number);
        if (torsoOn && giver.Actor != body.Actor) skin.AddTorsoOf(giver, body);
        // Steady elbows: the elbow's way kept against the upper body, so it goes with a lean but not with an arm swing.
        var chestTurn = Quaternion.Identity;
        var chestBone = body.Index("j_sebo_c");
        // A hand on its own body: always steady, its elbow where it was, turned with the chest. Taken from the animation's
        // elbow each frame it swayed with the idle's breathing, the hand not moving at all.
        var own = hold.Giver == body.Actor;
        var steadyOn = arm.SteadyElbows || own;
        if (steadyOn && chestBone >= 0 && body.Read(chestBone, out _, out var chestNow) && Bones.ReferenceModelTurn(body.Pose, chestBone, out var chestRest))
            chestTurn = Quaternion.Normalize(chestNow * Quaternion.Inverse(chestRest));
        var lastPole = steadyOn && hold.ChestPole != Vector3.Zero ? Vector3.Transform(hold.ChestPole, chestTurn) : hold.Pole;
        var ownSteady = own && lastPole != Vector3.Zero;

        // The natural arm, for the grip and fingering: the hand's turn wanted, whatever the forearm does, and where the
        // palm sits on the hand (fingering: the middle knuckle, not the palm). A hand laid on skin takes the plain arm
        // (DpsHands.Plain.cs), as in S&G.
        var natural = rest ? null : NaturalArmRest(body, side, upper, fore, hand);
        var handGoal = Quaternion.Identity;
        var palmOnHand = Vector3.Zero;
        if (natural != null)
        {
            ResetToReference(body, hand);
            if (PalmNormal(body, side, out var restNormal, out var restFingers, out var restPalm) && body.Read(hand, out var restWrist, out var restHand))
            {
                handGoal = Quaternion.Normalize(HandMath.TurnFrame(restFingers, restNormal, fingerWay, palmFace) * restHand);
                palmOnHand = Vector3.Transform(fingering ? restFingers : restPalm - restWrist, Quaternion.Inverse(restHand));
            }
            else natural = null;
        }
        if (natural == null && !rest)
        {
            // Not an arm's bones on this skeleton: left as animated.
            hold.HasWantedHand = false;
            Blend(body, hold, side, upper);
            return;
        }
        // Not posed last frame: started fresh.
        if (hold.PosedFrame < number - 1)
        {
            hold.HasArmSwing = hold.HasNaturalTwist = false;
            hold.ArmGoal = hold.NaturalRoll = null;
            hold.ArmWay = 0;
            hold.NaturalAngles = null;
            hold.GripTopRoom = GripTopStart;
            hold.HasRoll = false;
        }
        float distance = 0, reach = 0;
        // A few rounds: the arm bent so the palm (not the wrist) lands on the spot, with the hand posed as it'll end up.
        for (var round = 0; round < 3; round++)
        {
            body.Read(upper, out shoulder, out _);
            body.Read(fore, out var elbow, out _);
            body.Read(hand, out var wrist, out _);
            var palmNow = round > 0
                ? fingering && body.Read($"j_naka_a_{s}", out var knuckleNow, out _) ? knuckleNow : PalmCentre(body, side, wrist)
                : natural != null ? wrist + Vector3.Transform(palmOnHand, handGoal) : wrist;
            var wristTarget = palmTarget - (palmNow - wrist);
            float upperLength = Vector3.Distance(shoulder, elbow), foreLength = Vector3.Distance(elbow, wrist);
            var toTarget = wristTarget - shoulder;
            distance = toTarget.Length();
            reach = upperLength + foreLength;
            var dir = Bones.SafeNormal(toTarget, -Vector3.UnitY);
            // An arm read wrong (mid-redraw): left as the game has it.
            if (!JointLimits.ArmRange(upperLength, foreLength, 0.999f, out var armNear, out var armFar)) break;
            var d = Math.Clamp(distance, armNear, armFar);
            // The elbow on the side it bends now, a bit lower (on its own body: where it was).
            Vector3 pole;
            if (ownSteady) pole = Bones.SafeNormal(lastPole - dir * Vector3.Dot(lastPole, dir), Bones.SafeNormal(Vector3.Cross(dir, Vector3.UnitX), -bodyUp));
            else
            {
                pole = elbow - shoulder;
                pole -= dir * Vector3.Dot(pole, dir);
                pole -= bodyUp * arm.ElbowDrop * MathF.Max(pole.Length(), 0.05f);
                pole -= dir * Vector3.Dot(pole, dir);
                pole = Bones.SafeNormal(pole, Bones.SafeNormal(Vector3.Cross(dir, Vector3.UnitX), -bodyUp));
            }
            // A hand laid on someone else, or across oneself to the other side: the elbow out round the body as the
            // example poses have it, by how near an example the reach is.
            var byExamples = rest && (!own || (side == 0 ? wristTarget.X < -0.02f : wristTarget.X > 0.02f));
            if (round == 0 && byExamples)
            {
                var examplePole = ArmExamplePole(wristTarget - shoulder, side, own, out var sure);
                if (sure > 0 && examplePole != Vector3.Zero)
                    pole = Bones.SafeNormal(Vector3.Lerp(pole, Bones.SafeNormal(examplePole - dir * Vector3.Dot(examplePole, dir), pole), sure), pole);
            }
            var outSide = side == 0 ? Vector3.UnitX : -Vector3.UnitX;
            if (!rest)
            {
                // The grip and fingering: the elbow out to the side, a bit down and back, steady (not wherever the animation had it).
                var steady = Vector3.Transform(outSide * arm.ElbowOut - Vector3.UnitY * arm.ElbowDown - Vector3.UnitZ * arm.ElbowBack, chestTurn);
                pole = Bones.SafeNormal(steady - dir * Vector3.Dot(steady, dir), pole);
                if (arm.ElbowTurn != 0) pole = Vector3.Transform(pole, Quaternion.CreateFromAxisAngle(dir, arm.ElbowTurn * MathF.PI / 180 * (side == 0 ? 1 : -1)));
                // Round the body, not through it; round someone held, up to a quarter turn.
                if (round == 0 && torsoOn)
                    pole = skin.ClearPole(shoulder, shoulder + dir * d, upperLength, foreLength, dir, d, pole, lastPole, arm.ArmClearance, wide: !own);
            }
            else if (round == 0)
            {
                // Its own back, the hand round behind the waist: the elbow out and back, more the further behind.
                if (own)
                {
                    var inChest = Vector3.Transform(wristTarget - shoulder, Quaternion.Inverse(chestTurn));
                    var behind = Bones.SmoothStep(Math.Clamp((-inChest.Z - 0.03f) / 0.12f, 0f, 1f));
                    if (behind > 0f)
                    {
                        var rear = Vector3.Transform(outSide * 0.75f - Vector3.UnitZ * 1f - Vector3.UnitY * 0.15f, chestTurn);
                        rear = Bones.SafeNormal(rear - dir * Vector3.Dot(rear, dir), pole);
                        pole = Bones.SafeNormal(Vector3.Lerp(pole, rear, behind * 0.85f), pole);
                    }
                }
                // The palm has to face the skin: the elbow goes where the forearm can lie along the palm, as little
                // moved as will do, or the wrist would have to bend right back and the hand stop short, turned wrong.
                pole = PalmFriendlyPole(shoulder, dir, d, upperLength, foreLength, wristTarget, palmFace, pole);
                // Out of both bodies: an arm round someone, not through them, and across oneself over the chest.
                if (torsoOn && byExamples)
                    pole = skin.ClearPole(shoulder, shoulder + dir * d, upperLength, foreLength, dir, d, pole, lastPole, arm.ArmClearance, wide: true);
            }
            // Eased between frames, so the elbow never flips over.
            if (round == 0)
            {
                if (lastPole != Vector3.Zero) pole = Bones.SafeNormal(Vector3.Lerp(lastPole, pole, 1 - MathF.Exp(-dt * arm.ElbowEase)), pole);
                hold.Pole = pole;
                hold.ChestPole = Vector3.Transform(pole, Quaternion.Inverse(chestTurn));
            }
            else pole = hold.Pole;
            pole = Bones.SafeNormal(pole - dir * Vector3.Dot(pole, dir), pole);
            if (natural != null)
            {
                // The elbow swung round from there, so the wrist can take the hand's turn (searched once a frame).
                if (round == 0) PickArmSwing(body, side, natural, dir, d, upperLength, foreLength, pole, handGoal, hold, dt);
                pole = NaturalArm.Swung(pole, dir, hold.ArmSwing);
                if (!PoseNaturalArm(body, side, natural, dir, d, upperLength, foreLength, pole, handGoal, hold, round == 2, dt)) break;
                continue;
            }
            var cos = Math.Clamp((upperLength * upperLength + d * d - foreLength * foreLength) / (2 * upperLength * d), -1, 1);
            var newElbow = shoulder + dir * upperLength * cos + pole * upperLength * MathF.Sqrt(1 - cos * cos);
            if (!PosePlainArm(body, side, upper, fore, hand, shoulder, elbow, newElbow, shoulder + dir * d, fingerWay, palmFace, hold, round == 2)) break;
        }
        hold.Reach = reach * body.Size;
        hold.Distance = distance * body.Size;

        if (PalmNormal(body, side, out _, out _, out _))
        {
            hold.PosedFrame = number;
            if (grip) GripFingersPose(body, side, hold, dt);
            else if (pat) ExactHand(body, side, side == 0 ? PatShapeLeft : PatShapeRight);
            else if (rest) RestHand(body, side, hold, dt);
            else
            {
                FingeringHand(body, side, finger);
                // Where the hand is against her hips now: whatever moves her or this body later this frame, the hand is
                // put back there after it (the follow writer).
                FollowNote(body, giver, hold, side);
                // The middle fingertip as posed: on her or not. Her opening and the strokes go by it, not by where it
                // was wanted (out of reach, the arm straight, it isn't on her and nothing happens).
                if (FingerTip(body, side, out var tipNow))
                {
                    hold.FingerDepth = finger.Depth;
                    hold.FingerOff = Vector3.Distance(Vector3.Transform(tipNow, handDelta), tipWanted) * body.Size;
                    hold.FingerIn = !hold.Away && hold.Weight >= 0.9f && hold.FingerOff <= HandMath.FingerInWithin;
                    hold.FingerInFrame = number;
                    if (hold.FingerIn) hold.FingerInAt = now;
                }
            }
            LetGoOrRetake(body, hold, s, palmTarget, distance, reach, dt);
        }
        NoteJerk(body, hold, upper, fore, hand, chestTurn, distance, reach, dt);
        tubeOn = false;
        Blend(body, hold, side, upper);
        // Customize+'s own turns on the arm bones (carried down to the hand and fingers) undone, so the arm is drawn just
        // as posed here. After the blend, so what's measured next frame is the arm as it really is, and blended in and out
        // with it: letting go, its turns come back smoothly.
        if (cancelling)
        {
            var w = Bones.SmoothStep(hold.Weight);
            var tree = body.Subtree(upper);
            hkQsTransformf[]? plain = null;
            if (w < 0.999f)
            {
                plain = new hkQsTransformf[tree.Length];
                for (var k = 0; k < tree.Length; k++)
                    if (Bones.At(body.Pose, tree[k]) is var bone && bone != null) plain[k] = *bone;
            }
            hold.HasWantedHand = CancelAfterUs(body, upper, hand, out hold.WantedHand);
            if (plain != null)
                for (var k = 0; k < tree.Length; k++)
                    if (Bones.At(body.Pose, tree[k]) is var bone && bone != null) *bone = Mix(plain[k], *bone, w);
            // Fingering: where the wrist is against her hips taken again, as set now. Taken before, putting the hand back
            // on her hips later undid the undoing.
            if (hold.Finger && hold.FollowFrame == number) FollowNote(body, giver, hold, side);
        }
        else hold.HasWantedHand = false;
        if (grip) NoteStrokeLink(body, hold, hand, Bones.SmoothStep(hold.Weight));

        // For the soft penis (a stroking hand firms it) and the sounds. Heard once the hand is mostly there, not while it's
        // still coming or going.
        if (hold.Releasing || hold.Away || hold.Help != 0) return;
        if (pat)
        {
            // Each tap as the fingers land, run on every screen from its speed and place in the loop.
            if (PatMath.Landed(ref hold.PatSeen, hold.Phase) && hold.Weight > 0.5f) PatHit(hold);
            return;
        }
        hold.PatSeen = -1;
        if (grip) touches.Note(new ShaftTouch(hold.Giver, hold.Owner, side, hold.GripT, true, false));
        if (hold.Weight > 0.5f)
            dps.NoteHand(new DpsHand(hold.Giver, hold.Owner, side, hold.GripT, hold.Speed, grip ? hold.GripPointWorld : body.ToWorld(tipWanted),
                hold.Finger, hold.Finger && FingersInLately(hold), dt));
    }

    /// Blends in and out: between the animation's arm and ours.
    private void Blend(Body body, Hold hold, int side, int upper)
    {
        var w = Bones.SmoothStep(hold.Weight);
        if (w < 0.999f) BlendArm(body, body.Subtree(ArmTop(body, side, upper)), w);
    }

    /// Out of the arm's reach (they walked off), turned away from them or the shoulder past what a shoulder does: let go
    /// for now, and taken again once well back inside (no flickering at the edge).
    private void LetGoOrRetake(Body body, Hold hold, string s, Vector3 palmTarget, float distance, float reach, float dt)
    {
        if (reach <= 0) return;
        // A hand on its own body: nobody to walk off or turn away from, and its own hips are always in reach.
        if (hold.Giver == body.Actor)
        {
            hold.Away = false;
            hold.FarFor = 0;
            return;
        }
        var shoulderOver = JointOver(body, "j_ude_a_" + s, JointLimits.Room);
        var shoulderBack = JointOver(body, "j_ude_a_" + s, JointLimits.Room - 10f);
        // From the chest, against the way the chest faces as animated (not the model's +Z: sat on a chair the body's
        // turned round from that).
        var turnedAway = 0f;
        var from = Vector3.Zero;
        var ahead = new Vector2(0, 1);
        var chestIx = body.Index("j_sebo_c");
        if (chestIx >= 0 && body.Read(chestIx, out var chestAt, out var chestTurnNow) && Bones.ReferenceModelTurn(body.Pose, chestIx, out var chestRest))
        {
            var f = Vector3.Transform(Vector3.UnitZ, Quaternion.Normalize(chestTurnNow * Quaternion.Inverse(chestRest)));
            if (f.X * f.X + f.Z * f.Z > 0.05f) ahead = Vector2.Normalize(new Vector2(f.X, f.Z));
            from = chestAt;
        }
        var to = palmTarget - from;
        var flat = new Vector2(to.X, to.Z);
        if (flat.LengthSquared() > 1e-6f) turnedAway = MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(flat), ahead), -1f, 1f)) * 180 / MathF.PI;
        // Crouched or knelt: the body's bowed to the spot, its chest faces the floor, which says nothing of turned away.
        if (crouch.Legs.Stances.TryGetValue(body.Actor, out var stance) && stance.W > 0.05f) turnedAway = 0;
        if (!hold.Away)
        {
            var letGo = arm.LetGoPast / 100f;
            var shoulderOff = shoulderOver > 0f;
            var tooFar = distance > reach * (1 + letGo);
            var off = tooFar || turnedAway > arm.FaceAwayAngle || shoulderOff;
            hold.FarFor = off ? hold.FarFor + dt : 0;
            if (hold.FarFor > 0.3f)
            {
                hold.Away = true;
                hold.AwayWhy = tooFar ? "too far" : shoulderOff ? "shoulder past its range" : "turned away";
            }
        }
        else if (distance < reach * (1 + arm.LetGoPast / 100f - 0.13f) && turnedAway < arm.FaceAwayAngle - 10 && shoulderBack <= 0f)
        {
            hold.Away = false;
            hold.FarFor = 0;
        }
    }

    // ---------------------------------------------------------------- hands that help a mouth (PoseKit's own)

    private const float ThighRadius = 0.068f, ThighAlong = 0.45f;
    private readonly Dictionary<nint, (float Lips, long Frame)> mouthOn = [];
    private readonly HelpWriter help;

    /// Someone licking cum off someone now, and whether the spot is low on them (the lick's own service says).
    public Func<int, (nint Licker, nint On, bool Low)?>? LickHelp { get; set; }

    /// How many lick cleans, wipes and milkings can be going at once: this player's and the partner's first, the rest
    /// watched pairs' (seen-by-others).
    public const int CleanSlots = 1 + 6, MilkSlots = 4 + 12;

    /// Registered right after <see cref="Follow"/>: by then the kneel and the head's lean have moved the body.
    public IBodyWriter Help => help;

    /// Wiping cum off someone (RubClean): who, on whom, where and how far round; null when none.
    public Func<int, (nint Wiper, nint On, Vector3 Local, Vector3 Normal, float Phase)?>? WipeHelp { get; set; }

    /// A slap's hand (<see cref="Slaps.Slaps"/>): the spot this hand of someone swings at now (on whom, their model
    /// space), and told back whether the hand is theirs to swing.
    public Func<nint, int, (nint On, Vector3 Local, Vector3 Normal, bool Quick, float Cup, bool Breast)?>? SlapHelp { get; set; }

    /// A hand to a buzzing toy (Body/Remote): who wants one, and where on their own body this hand would go (model
    /// space, the skin's facing, how cupped: a breast).
    public Action<List<nint>>? ToyOwners { get; set; }
    public Func<Body, int, (Vector3 Local, Vector3 Normal, float Cup)?>? ToyHelp { get; set; }
    private readonly List<nint> toyOwners = [];
    private readonly Dictionary<nint, int> toySides = new();
    public Action<nint, int, bool>? SlapHeld { get; set; }
    /// Which way a slapping hand's fingers lie on what it slaps (that body's model space); zero: the arm's own way.
    public Func<nint, int, Vector3>? SlapFingers { get; set; }
    /// Who is swinging at something now, added to the list.
    public Action<List<nint>>? Slappers { get; set; }
    private readonly List<nint> slappers = [];

    /// Milking someone (<see cref="Climax.Milking"/>): whose hands on whose breasts and how hard they squeeze now; asked
    /// for each of the two that can be going (0, 1).
    public Func<int, (nint By, nint On, float Squeeze, float Weight)?>? MilkHelp { get; set; }
    /// Told back every frame: the breasts those hands are really on (1 the left, 2 the right).
    public Action<int, int>? MilkHeld { get; set; }

    private sealed class HelpWriter(DpsHands hands) : IBodyWriter
    {
        public void Write(BodyFrame frame)
        {
            try
            {
                hands.HelpAll(frame);
            }
            catch (Exception ex)
            {
                if (hands.now - hands.warnedAt > 5)
                {
                    hands.warnedAt = hands.now;
                    Plugin.Log.Warning($"[body] hands, helping: {ex.Message}");
                }
            }
        }
    }

    /// Where the lips are along the shaft (0 the base, 1 the tip), from the bend's notes.
    private void NoteMouth(DpsDepth depth)
    {
        if (depth.Spot != Spot.Mouth || depth.LengthMetres < 0.01f) return;
        if (mouthOn.Count > 16) mouthOn.Clear();
        mouthOn[depth.Giver] = (Math.Clamp(1f - depth.DepthMetres / depth.LengthMetres, 0f, 1f), number);
    }

    /// Standing or knelt by PoseKit, in no emote or sitting pose: an animation's own arms are never taken over.
    private bool NoAnimation(nint actor) => dps.NoAnimation(actor);

    /// S&amp;G leaves the arms hanging during oral (its hands are placed by mouse). Here, with no animation playing, whoever's
    /// mouth it is holds the shaft's base with the right hand, below the lips, and rests the other on a thigh; licking,
    /// both rest on the thighs. A hand DPS of its own on that hand comes first.
    private void HelpAll(BodyFrame frame)
    {
        var dt = Math.Clamp(frame.Dt, 0f, 0.1f);
        if (config.OralHands)
            foreach (var link in dps.Links)
            {
                if (link.Spot != Spot.Mouth || link.Giver == 0 || link.Giver == link.Receiver) continue;
                if (!DpsState.Alive(link.Receiver) || !DpsState.Alive(link.Giver) || !NoAnimation(link.Receiver)) continue;
                var giver = frame.BodyOf(link.Giver);
                if (giver == null || frame.BodyOf(link.Receiver) == null) continue;
                for (var side = 0; side < 2; side++)
                {
                    var kind = !link.Licks && side == 1 && DpsState.Chain(giver, out _, out _) ? 1 : 2;
                    if (Take(link.Receiver, giver, side, kind) is not { } hold || kind != 1) continue;
                    // Halfway between the base and the lips: it slides up as the mouth draws back and down as it takes more.
                    var lips = mouthOn.TryGetValue(link.Giver, out var m) && m.Frame >= number - 3 ? m.Lips : 0.5f;
                    var at = Math.Clamp(lips * 0.5f, 0.08f, 0.45f);
                    hold.GripT += (at - hold.GripT) * (1f - MathF.Exp(-dt * 12f));
                }
            }
        // Licking cum off someone (LickClean): both hands on them, the thighs for a low spot, else the waist.
        for (var k = 0; k < CleanSlots && config.OralHands; k++)
            if (LickHelp?.Invoke(k) is { } lick && DpsState.Alive(lick.Licker) && DpsState.Alive(lick.On)
                && frame.BodyOf(lick.On) is { } licked && frame.BodyOf(lick.Licker) != null)
                for (var side = 0; side < 2; side++) Take(lick.Licker, licked, side, lick.Low ? 2 : 3);
        // Wiping cum off someone (RubClean): the hand nearer the spot on it, rubbing round.
        for (var k = 0; k < CleanSlots; k++)
        {
            if (WipeHelp?.Invoke(k) is not { } wipe || wipe.Wiper == wipe.On || !DpsState.Alive(wipe.Wiper) || !DpsState.Alive(wipe.On)
                || frame.BodyOf(wipe.On) is not { } wiped || frame.BodyOf(wipe.Wiper) is not { } wiper) continue;
            var side = holds.TryGetValue((wipe.Wiper, 2), out var left) && left.Help == 4 ? 0
                : holds.TryGetValue((wipe.Wiper, 3), out var right) && right.Help == 4 ? 1 : -1;
            if (side < 0)
            {
                var spot = wiper.ToModel(wiped.ToWorld(wipe.Local));
                side = wiper.Read("j_ude_a_l", out var l, out _) && wiper.Read("j_ude_a_r", out var r, out _) && Vector3.Distance(r, spot) < Vector3.Distance(l, spot) ? 1 : 0;
            }
            if (Take(wipe.Wiper, wiped, side, 4) is { } hold)
            {
                (hold.SpotLocal, hold.SpotNormal, hold.Rub, hold.RubWide) = (wipe.Local, wipe.Normal, wipe.Phase, 0.03f);
                hold.OnBreast = false;
            }
        }
        // Milking someone (Milking): a hand on each breast, the one on its own side as the two stand to each other,
        // pressing in with each squeeze.
        for (var k = 0; k < MilkSlots; k++)
        {
            if (MilkHelp?.Invoke(k) is not { } milk || !DpsState.Alive(milk.By) || !DpsState.Alive(milk.On)) continue;
            if (frame.BodyOf(milk.On) is not { } milked || frame.BodyOf(milk.By) is not { } milker) continue;
            if (!BodySpots.Breasts(milked, out var breastL, out var breastR, out var breastSize)) continue;
            if (!milker.Read("j_ude_a_l", out var armL, out _) || !milker.Read("j_ude_a_r", out var armR, out _)) continue;
            Vector3 wl = milked.ToWorld(breastL), wr = milked.ToWorld(breastR), sl = milker.ToWorld(armL), sr = milker.ToWorld(armR);
            var self = milk.By == milk.On;
            var crossed = !self && Vector3.Distance(sl, wr) + Vector3.Distance(sr, wl) < Vector3.Distance(sl, wl) + Vector3.Distance(sr, wr);
            var between = (breastL + breastR) * 0.5f;
            var heldNow = 0;
            for (var side = 0; side < 2; side++)
            {
                if (Take(milk.By, milked, side, 4) is not { } hold) continue;
                if (hold is { Away: false, Weight: > 0.6f }) heldNow |= 1 << ((side == 0) != crossed ? 0 : 1);
                // The fingers round it, closing with the squeeze.
                hold.Cup = 0.3f + 0.3f * milk.Squeeze;
                hold.OnBreast = true;
                var centre = (side == 0) != crossed ? breastL : breastR;
                var outward = Bones.SafeNormal(centre - between, Vector3.UnitX);
                var breastSide = (side == 0) != crossed ? 0 : 1;
                // The front of it on the skin, as S&G's Grab Tits lands a hand, pressed in with the squeeze; until the
                // skin is read, the bone's guess.
                // (It goes with the breast as Milking moves and squeezes it: no press of its own.)
                if (BreastSkinSpot(milked, breastSide, out var onSkin, out var normal)) hold.SpotLocal = onSkin;
                else
                {
                    normal = Bones.SafeNormal(Vector3.UnitZ * 0.75f + outward * 0.45f - Vector3.UnitY * 0.3f, Vector3.UnitZ);
                    hold.SpotLocal = centre + normal * (breastSize * 0.5f);
                }
                hold.SpotNormal = normal;
                // One's own: the fingers up across it toward the middle; someone else's: the way the arm reaches.
                hold.SpotFingers = self ? Bones.SafeNormal(-outward * 0.6f + Vector3.UnitY * 0.8f, Vector3.UnitY) : Vector3.Zero;
                hold.Rub = 0f;
                hold.RubWide = 0f;
            }
            MilkHeld?.Invoke(k, heldNow);
        }

        // A slap (Slaps): the open hand to the part, wound up and swung in by the spot it's given, quick there and back.
        if (SlapHelp != null)
        {
            slappers.Clear();
            Slappers?.Invoke(slappers);
            foreach (var by in slappers)
                for (var side = 0; side < 2; side++)
                {
                    if (SlapHelp(by, side) is not { } slap || frame.BodyOf(slap.On) is not { } slapped) continue;
                    var hold = Take(by, slapped, side, 4);
                    SlapHeld?.Invoke(by, side, hold != null);
                    if (hold == null) continue;
                    (hold.SpotLocal, hold.SpotNormal, hold.SpotFingers) = (slap.Local, slap.Normal, slap.Quick ? SlapFingers?.Invoke(by, side) ?? Vector3.Zero : Vector3.Zero);
                    (hold.Rub, hold.RubWide, hold.Cup, hold.OnBreast, hold.Quick) = (0f, 0f, slap.Cup, slap.Breast, slap.Quick);
                }
        }

        // A buzzing toy (Body/Remote): a free hand of the wearer's own to it, the right one first; resting, as S&G's does.
        if (ToyHelp != null)
        {
            toyOwners.Clear();
            ToyOwners?.Invoke(toyOwners);
            foreach (var stale in new List<nint>(toySides.Keys))
                if (!toyOwners.Contains(stale)) toySides.Remove(stale);
            foreach (var by in toyOwners)
            {
                if (frame.BodyOf(by) is not { } own) continue;
                // A helper another rule took this frame is that rule's: not this hand.
                bool Free(int s) => !holds.ContainsKey((by, s)) && !(holds.TryGetValue((by, s + 2), out var h) && h.LinkFrame == number);
                var side = toySides.TryGetValue(by, out var kept) ? kept : Free(1) ? 1 : Free(0) ? 0 : -1;
                if (side < 0 || !Free(side) || ToyHelp(own, side) is not { } toy || Take(by, own, side, 4) is not { } hold)
                {
                    toySides.Remove(by);
                    continue;
                }
                toySides[by] = side;
                (hold.SpotLocal, hold.SpotNormal, hold.SpotFingers) = (toy.Local, toy.Normal, Vector3.Zero);
                (hold.Rub, hold.RubWide, hold.Cup, hold.OnBreast, hold.Quick) = (0f, 0f, toy.Cup, toy.Cup > 0f, false);
            }
        }

        // A hug: both hands on the skin of the other's far side, where the reach writer found them this frame.
        HugHands(frame, Take);

        // A helping hand taken or kept; null while a hand DPS has that hand, or the old way is still being let go of.
        Hold? Take(nint owner, Body giver, int side, int kind)
        {
            if (holds.ContainsKey((owner, side))) return null;
            var key = (owner, side + 2);
            if (!holds.TryGetValue(key, out var hold) || hold.Releasing || hold.Giver != giver.Actor || hold.Help != kind)
            {
                if (hold != null && hold.Weight > 0f) return null;
                if (kind == 1) registry.RequestMeasure(giver.Actor);
                if (holds.Count > 16) holds.Clear();
                holds[key] = hold = new Hold { Side = side, Owner = owner, Giver = giver.Actor, Help = kind, Size = giver.Size, GripT = 0.25f };
            }
            hold.LinkFrame = number;
            return hold;
        }

        var owners = new HashSet<nint>();
        foreach (var (key, hold) in holds)
        {
            if (key.Side < 2) continue;
            if (hold.LinkFrame != number || holds.ContainsKey((key.Owner, key.Side - 2))) hold.Releasing = true;
            owners.Add(key.Owner);
        }
        foreach (var owner in owners)
        {
            var body = DpsState.Alive(owner) ? frame.BodyOf(owner) : null;
            var set = new Hold?[2];
            for (var side = 0; side < 2; side++)
            {
                if (!holds.TryGetValue((owner, side + 2), out var hold)) continue;
                if (body == null) holds.Remove((owner, side + 2));
                else set[side] = hold;
            }
            if (body != null) PoseSet(frame, body, set, dt, bend: false);
        }
    }

    /// A thigh as the tube a resting hand lies on: the one on this hand's side as the two stand to each other, kept.
    private static bool ThighNow(Body body, Body giver, Hold hold, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        if (hold.Help >= 4)
        {
            // A spot on the skin: a tube lying just under it, the palm on top, going round in a small circle.
            var facing = Bones.SafeNormal(giver.DirToWorld(hold.SpotNormal), Vector3.UnitZ);
            var across = Bones.SafeNormal(Vector3.Cross(facing, Vector3.UnitY), Vector3.UnitX);
            var along = Vector3.Cross(across, facing);
            hold.ShaftScale = giver.Size;
            var round = (across * MathF.Cos(hold.Rub) + along * MathF.Sin(hold.Rub)) * hold.RubWide * giver.Size;
            at = giver.ToWorld(hold.SpotLocal) + round - facing * ThighRadius * giver.Size;
            dir = across;
            return true;
        }
        if (hold.Thigh < 0)
        {
            var mine = new Vector3[2];
            var theirs = new Vector3[2];
            for (var k = 0; k < 2; k++)
            {
                if (!body.Read($"j_ude_a_{BodyIk.SideName[k]}", out var sh, out _) || !giver.Read($"j_asi_a_{BodyIk.SideName[k]}", out var th, out _)) return false;
                mine[k] = body.ToWorld(sh);
                theirs[k] = giver.ToWorld(th);
            }
            var straight = Vector3.Distance(mine[0], theirs[0]) + Vector3.Distance(mine[1], theirs[1]);
            var crossed = Vector3.Distance(mine[0], theirs[1]) + Vector3.Distance(mine[1], theirs[0]);
            hold.Thigh = straight <= crossed ? hold.Side : 1 - hold.Side;
        }
        if (hold.Help == 3)
        {
            // The waist: its flank on that side, a tube up the lower back.
            if (!giver.Read("j_kosi", out var hips, out _) || !giver.Read("j_sebo_b", out var back, out _) ||
                !giver.Read("j_asi_a_l", out var hipLeft, out _) || !giver.Read("j_asi_a_r", out var hipRight, out _)) return false;
            var aside = (hipLeft - hipRight) * (hold.Thigh == 0 ? 0.5f : -0.5f);
            at = giver.ToWorld(Vector3.Lerp(hips, back, 0.5f) + aside);
            dir = Bones.SafeNormal(giver.DirToWorld(hips - back), -Vector3.UnitY);
            var grown = Bones.Scale(giver.Now(giver.Index("j_kosi")));
            hold.ShaftScale = Math.Clamp((grown.X + grown.Z) / 2, 0.5f, 3f) * giver.Size;
            return true;
        }
        var s = BodyIk.SideName[hold.Thigh];
        int top = giver.Index($"j_asi_a_{s}"), knee = giver.Index($"j_asi_b_{s}");
        if (!giver.Read(top, out var topAt, out _) || !giver.Read(knee, out var kneeAt, out _)) return false;
        at = giver.ToWorld(Vector3.Lerp(topAt, kneeAt, ThighAlong));
        dir = Bones.SafeNormal(giver.DirToWorld(kneeAt - topAt), -Vector3.UnitY);
        // The thigh's own size as drawn (Customize+), times the body's: the tube grows with it.
        var change = giver.ChangeOf(top);
        var wide = (new Vector3(change.M11, change.M12, change.M13).Length() + new Vector3(change.M31, change.M32, change.M33).Length()) / 2;
        var scale = Bones.Scale(giver.Now(top));
        hold.ShaftScale = Math.Clamp((scale.X + scale.Z) / 2 * (float.IsFinite(wide) ? wide : 1f), 0.5f, 3f) * giver.Size;
        return true;
    }

    // ---------------------------------------------------------------- the shaft where the hand is

    /// Where the hand holds the shaft now and which way it runs there (world): as posed this very frame.
    private static bool StrokeShaftNow(Body giver, Hold hold, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        if (!DpsState.Chain(giver, out var chain, out _)) return false;
        var points = new Vector3[chain.Length];
        var length = 0f;
        for (var i = 0; i < chain.Length; i++)
        {
            if (!giver.Read(chain[i], out var p, out _)) return false;
            points[i] = giver.ToWorld(p);
            if (i > 0) length += Vector3.Distance(points[i - 1], points[i]);
        }
        if (length < 1e-4f || !BodyIk.CurveAt(points, hold.GripT, out at, out dir)) return false;
        hold.ShaftLength = length;
        // The shaft's own scale where the hand is (Customize+ and the like), times the body's: the tube grows with it.
        var scale = Bones.Scale(giver.Now(chain[Math.Clamp((int)(hold.GripT * chain.Length), 0, chain.Length - 1)]));
        hold.ShaftScale = Math.Clamp((scale.X + scale.Y + scale.Z) / 3, 0.2f, 5f) * giver.Size;
        return true;
    }

    /// The spot eased from one frame to the next in the shaft owner's own frame: only the way it runs, lightly; where it
    /// is, never (an eased spot trails behind the shaft, off it).
    private static void SmoothStroke(Body giver, Hold hold, Vector3 at, Vector3 dir, float dt)
    {
        var localAt = giver.ToModel(at);
        var localDir = giver.DirToModel(dir);
        if (!hold.StrokeKnown || Vector3.Dot(hold.StrokeDir, localDir) < 0.5f) hold.StrokeDir = localDir;
        else hold.StrokeDir = Bones.SafeNormal(hold.StrokeDir + (localDir - hold.StrokeDir) * (1f - MathF.Exp(-dt * 30f)), localDir);
        hold.StrokeAt = localAt;
        hold.StrokeKnown = true;
        hold.GripPointWorld = giver.ToWorld(hold.StrokeAt);
        hold.ShaftDirWorld = Bones.SafeNormal(giver.DirToWorld(hold.StrokeDir), dir);
    }

    /// The grip's frame round the shaft (x across it, y its "up" side, z along it), carried from the penis's rest direction
    /// (out front, a bit down) by the turn to where it points now, so it never flips, even pointing straight up.
    private static void ShaftFrame(Body body, Body giver, Vector3 z, out Vector3 x, out Vector3 y)
    {
        var restZ = Bones.SafeNormal(body.DirToModel(giver.DirToWorld(new Vector3(0, -0.35f, 1))), Vector3.UnitZ);
        var up = body.DirToModel(giver.DirToWorld(Vector3.UnitY));
        var restX = Bones.SafeNormal(Vector3.Cross(up, restZ), Vector3.UnitX);
        x = Bones.SafeNormal(Vector3.Transform(restX, Bones.FromTo(restZ, z)), restX);
        x = Bones.SafeNormal(x - z * Vector3.Dot(x, z), restX);
        y = Vector3.Cross(z, x);
    }

    /// The penis grip made for where the arm comes from, so it holds it as a hand would from in front, behind, the side,
    /// above or below. A hand wraps a rod across its palm: the hand points on the way the forearm comes (square to the
    /// shaft, the fingers go round it), the palm against its side, the thumb along it toward the end its owner set, and the
    /// hand a little slanted that way, more the more the arm runs along the shaft. Gives the palm's side of the shaft (out
    /// from its middle), its facing and the fingers' way (this body's model space).
    private bool ShaftGripFromArm(Hold hold, int side, Vector3 shaftAt, Vector3 z, Vector3 x, Vector3 y, Vector3 shoulder,
        out Vector3 radial, out Vector3 palmFace, out Vector3 fingerWay)
    {
        radial = palmFace = fingerWay = default;
        var reach = shaftAt - shoulder;
        if (reach.LengthSquared() < 1e-8f) return false;
        var a = Vector3.Normalize(reach);
        var az = Vector3.Dot(a, z);
        // The way the hand points (square to the shaft): on from the shoulder; reaching right along it, over the top.
        var across = a - z * az;
        var down = Bones.SafeNormal(-y - z * Vector3.Dot(-y, z), -y);
        var hand = Bones.SafeNormal(across + down * 0.2f, down);
        var handed = side == 1 ? 1f : -1f;
        // Where round the shaft the hand is: eased there, never jumped.
        var wantAround = MathF.Atan2(Vector3.Dot(hand, y), Vector3.Dot(hand, x));
        if (hold.GripTopFrom != hold.GripFrom)
        {
            hold.GripTopFrom = hold.GripFrom;
            hold.GripTopRoom = GripTopStart;
        }
        if (hold.GripFrom is 1 or 2)
        {
            // Over the top: the palm faces down onto it, the fingers across it, curling round its far side; underneath: up.
            var thumbNow = hold.GripThumb != 0 ? hold.GripThumb : 1;
            var fingersAcross = handed * thumbNow * (hold.GripFrom == 1 ? -1f : 1f);
            // Turned there from the side grip only as far as GripTopRoom.
            var toward = Wrap((fingersAcross > 0 ? 0f : MathF.PI) - wantAround);
            // Well round to the other side: the way round it's turned already, not whichever is a hair shorter this frame.
            if (MathF.Abs(toward) > 120 * MathF.PI / 180 && hold.GripAroundKnown)
            {
                var turned = Wrap(hold.GripAround - wantAround);
                if (MathF.Abs(turned) > 1e-3f && MathF.Sign(turned) != MathF.Sign(toward)) toward -= 2 * MathF.PI * MathF.Sign(toward);
            }
            // Never wider than it takes to get there.
            hold.GripTopRoom = MathF.Min(hold.GripTopRoom, MathF.Abs(toward) * 180 / MathF.PI + 5);
            var room = Math.Clamp(hold.GripTopRoom, 0f, 180f) * MathF.PI / 180;
            wantAround += Math.Clamp(toward, -room, room);
            // The thumb's end changed: the turn-over swings the palm round, so the way round the shaft goes there at once.
            if (hold.GripAroundThumb != thumbNow)
            {
                hold.GripAround = wantAround;
                hold.GripAroundKnown = true;
                hold.GripAroundThumb = thumbNow;
            }
        }
        if (!hold.GripAroundKnown)
        {
            hold.GripAround = wantAround;
            hold.GripAroundKnown = true;
        }
        else
        {
            var dt = Math.Clamp((float)(now - hold.GripAt), 0f, 0.1f);
            var step = Wrap(wantAround - hold.GripAround) * (1 - MathF.Exp(-dt * 6f));
            var most = 2.5f * dt;
            hold.GripAround += Math.Clamp(step, -most, most);
        }
        hold.GripAt = now;
        hand = Bones.SafeNormal(x * MathF.Cos(hold.GripAround) + y * MathF.Sin(hold.GripAround), hand);
        if (hold.ThumbAuto)
        {
            // S&G's own rule for a hand that takes hold by itself: whichever end puts each hand on its own side when
            // reaching up to it (kneeling, from below): the right hand's palm toward the left, the left's toward the
            // right, as long as the hand's line has a side to go by. Else (standing, reaching down to it) toward where the
            // arm reaches: the other end bends the wrist right back. Chosen as it takes hold; changed only when it has
            // been the wrong one a moment, and then turned over smoothly.
            var sideways = Vector3.UnitX - z * Vector3.Dot(Vector3.UnitX, z);
            var lean = 0f;
            if (a.Y > -0.6f && sideways.Length() > 0.5f)
                lean = Vector3.Dot(Vector3.Cross(z * handed, hand), Vector3.Normalize(sideways)) * handed;
            var wanted = MathF.Abs(lean) > 0.2f ? lean > 0 ? 1 : -1 : 0;
            if (hold.GripThumb == 0) hold.GripThumb = wanted != 0 ? wanted : az >= -0.1f ? 1 : -1;
            else if (wanted != 0 && wanted != hold.GripThumb && MathF.Abs(lean) > 0.4f)
            {
                if (hold.GripWrongSince < 0) hold.GripWrongSince = now;
                if (now - hold.GripWrongSince > 0.4 && hold.GripHasLast)
                {
                    hold.GripFlipPalm = hold.GripLastPalm;
                    hold.GripFlipFingers = hold.GripLastFingers;
                    hold.GripFlipAt = now;
                    hold.GripFlipping = true;
                    hold.GripThumb = wanted;
                    hold.GripWrongSince = -1;
                }
            }
            else hold.GripWrongSince = -1;
        }
        else
        {
            // The thumb's end as its owner set it, toward the tip or the base; changed: turned over smoothly.
            var set = hold.ThumbToBase ? -1 : 1;
            if (hold.GripThumb != set)
            {
                if (hold.GripThumb != 0 && hold.GripHasLast)
                {
                    hold.GripFlipPalm = hold.GripLastPalm;
                    hold.GripFlipFingers = hold.GripLastFingers;
                    hold.GripFlipAt = now;
                    hold.GripFlipping = true;
                }
                hold.GripThumb = set;
            }
            hold.GripWrongSince = -1;
        }
        var thumbWay = z * hold.GripThumb;
        palmFace = Bones.SafeNormal(Vector3.Cross(thumbWay * handed, hand), x);
        // More slant and the fingers lie along it: no wrap.
        var slant = Math.Clamp(arm.GripTilt + 10f * MathF.Abs(az), 0f, 30f) * MathF.PI / 180;
        fingerWay = Bones.SafeNormal(hand * MathF.Cos(slant) + thumbWay * MathF.Sin(slant), hand);
        // Turning over: from how it held it to the new way, over about a third of a second.
        if (hold.GripFlipping)
        {
            var t = (float)(now - hold.GripFlipAt) / 0.35f;
            if (t >= 1) hold.GripFlipping = false;
            else
            {
                var part = Quaternion.Slerp(Quaternion.Identity, HandMath.TurnFrame(hold.GripFlipFingers, hold.GripFlipPalm, fingerWay, palmFace), Bones.SmoothStep(t));
                palmFace = Bones.SafeNormal(Vector3.Transform(hold.GripFlipPalm, part), palmFace);
                fingerWay = Bones.SafeNormal(Vector3.Transform(hold.GripFlipFingers, part), fingerWay);
            }
        }
        hold.GripLastPalm = palmFace;
        hold.GripLastFingers = fingerWay;
        hold.GripHasLast = true;
        radial = -palmFace;
        return true;
    }

    private static float Wrap(float radians)
    {
        while (radians > MathF.PI) radians -= 2 * MathF.PI;
        while (radians < -MathF.PI) radians += 2 * MathF.PI;
        return radians;
    }
}
