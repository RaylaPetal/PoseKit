using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Toybox;

namespace PoseKit.Body.Dps;

/// <summary>
/// The arm holding a Toybox toy: where the player put the hand, or, in motion, taking the toy in and out of a spot or up
/// and down a shaft. The hand is shaped to the toy's width from the grip tables and each finger closed onto it.
/// </summary>
/// <remarks>
/// Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ToyBox.cs (PoseToyArm, ToyInHand, ToyWrapFingers)
/// and GripTables.cs (GripFrame, GripPlace, GripLocal, TableGrip). The arm is PoseKit's plain arm (S&amp;G's own, as its
/// hand signs use); S&amp;G's collar swing for a raised hand, the wand's own motion and the hold deep while the one it's
/// in comes are not done.
/// </remarks>
public sealed unsafe partial class DpsHands
{
    private const float ToyGripThick = 0.0075f;
    private static readonly string[] ToyFingers = ["hito", "naka", "kusu", "ko"];

    /// The toys held this frame, by the Toybox (bone thread: a list replaced, never changed).
    public Func<IReadOnlyList<ToyHeld>>? ToyHolds { get; set; }

    /// Each held toy as it goes: the Toybox's writer and stage read them after the hands.
    internal readonly Dictionary<(nint Owner, int Side), HeldToyRun> ToyRuns = [];

    private sealed class GripState
    {
        public float LogWidth = float.NaN;
        public bool Far;
        public float FarMix;
    }

    private readonly Dictionary<(nint Actor, int Side), GripState> gripStates = [];
    private readonly Dictionary<(nint Skeleton, int Bone), (Vector3 Dir, Vector3 Pad)> gripBoneLocal = [];
    private readonly int[] gripMirror = new int[2];

    /// Whether this arm holds a toy now.
    public bool ToyArm(nint owner, int side) => ToyRuns.TryGetValue((owner, side), out var run) && run.Seen >= number - 1;

    private void PoseToys(BodyFrame frame, float dt)
    {
        var list = ToyHolds?.Invoke();
        if (list == null || list.Count == 0)
        {
            if (ToyRuns.Count > 0) ToyRuns.Clear();
            return;
        }
        foreach (var held in list)
        {
            var key = (held.Owner, held.Side);
            if (!ToyRuns.TryGetValue(key, out var run)) ToyRuns[key] = run = new HeldToyRun();
            run.Seen = number;
            run.Held = held;
            run.HandKnown = false;
            run.ArmPosed = false;
            var def = ToyDefs.All[Math.Clamp(held.Kind, 0, ToyDefs.All.Length - 1)];
            if (run.Kind != held.Kind)
            {
                run.Kind = held.Kind;
                run.TipAt = null;
                run.Expand = null;
                run.Weight = 0;
                run.Target = 0;
            }
            var body = DpsState.Alive(held.Owner) ? frame.BodyOf(held.Owner) : null;
            if (body == null) continue;
            var length = Math.Clamp(held.Length, 0.3f, 3f);
            var width = Math.Clamp(held.Width, 0.3f, 3f) * def.Thick;
            // A hand doing something else (a DPS, a grab, a helping hand): the toy stays in it as it is.
            if (holds.ContainsKey((held.Owner, held.Side)) || holds.ContainsKey((held.Owner, held.Side + 2))) run.Weight = 0;
            else
            {
                try
                {
                    run.ArmPosed = PoseToyArm(frame, body, def, held, run, length, width, dt);
                }
                catch (Exception ex)
                {
                    if (now - warnedAt > 5)
                    {
                        warnedAt = now;
                        Plugin.Log.Warning($"[body] toy arm: {ex.Message}");
                    }
                }
            }
            if (!run.HandKnown) run.HandKnown = ToyInHand(body, held.Side, def, length, width * ToySwell(def, run), out run.HandAt, out run.HandAxis, out run.HandUp, out run.HalfHand);
        }
        foreach (var key in new List<(nint, int)>(ToyRuns.Keys))
            if (ToyRuns[key].Seen != number) ToyRuns.Remove(key);
    }

    /// The sleeve stretched over a shaft: how much wider it is where the hand holds it.
    internal static float ToySwell(ToyDef def, HeldToyRun run) =>
        def.Form == ToyForm.Sleeve && run.Expand is { Length: > 0 } ex && float.IsFinite(ex[ex.Length / 2]) ? Math.Clamp(ex[ex.Length / 2], 1f, 4f) : 1f;

    /// A spot for a toy (world): a body's pussy, anus or mouth.
    internal bool ToySpotWorld(Func<nint, Body?> bodyOf, nint target, int spot, out Vector3 entry, out Vector3 way, out Vector3 midAt, out Vector3 insideAt)
    {
        entry = way = midAt = insideAt = default;
        if (target == 0 || spot is < 0 or > 2 || !DpsState.Alive(target) || bodyOf(target) is not { } on) return false;
        return BodySpots.World(on, (Spot)spot, holeOf(target, (Spot)spot), out entry, out way, out midAt, out insideAt);
    }

    /// A body's shaft, base to tip (world), and how thick it is.
    internal bool ToyShaftLine(Func<nint, Body?> bodyOf, nint actor, out List<Vector3> line, out float radius)
    {
        line = [];
        radius = 0f;
        if (actor == 0 || !registry.HasPenis(actor) || !DpsState.Alive(actor) || bodyOf(actor) is not { } body) return false;
        if (BodyIk.ShaftWorld(body) is not { Length: >= 2 } points) return false;
        line.AddRange(points);
        // The skin goes on past the last joint.
        var last = Vector3.Distance(points[^1], points[^2]);
        line.Add(points[^1] + Bones.SafeNormal(points[^1] - points[^2], Vector3.UnitZ) * last);
        var measured = registry.MeasuredRadius(actor);
        radius = (measured > 0 ? measured * arm.PenisFit : PenisRadius) * body.Size;
        return true;
    }

    private float ToySpotDistance(Func<nint, Body?> frame, nint who, int which, Vector3 from)
    {
        if (which == ToyDefs.SpotShaft) return ToyShaftLine(frame, who, out var line, out _) ? Vector3.Distance(line[^1], from) : float.MaxValue;
        return ToySpotWorld(frame, who, which, out var at, out _, out _, out _) ? Vector3.Distance(at, from) : float.MaxValue;
    }

    private bool PoseToyArm(BodyFrame frame, Body body, ToyDef def, ToyHeld toy, HeldToyRun run, float lenM, float widM, float dt)
    {
        var side = toy.Side;
        var s = BodyIk.SideName[side];
        var outward = side == 0 ? 1f : -1f;
        int upper = body.Index($"j_ude_a_{s}"), fore = body.Index($"j_ude_b_{s}"), hand = body.Index($"j_te_{s}");
        if (upper < 0 || fore < 0 || hand < 0) return false;
        var top = ArmTop(body, side, upper);
        touched.Clear();
        blendFrom.Clear();
        tubeOn = false;
        foreach (var index in body.Subtree(top)) blendFrom[index] = body.Now(index);
        ResetToReference(body, upper);
        if (!body.Read(upper, out var shoulder, out _) || !body.Read(fore, out var elbow, out _) || !body.Read(hand, out var wristRest, out _)) return false;
        var heading = Quaternion.Identity;
        var chestIndex = body.Index("j_sebo_c");
        if (chestIndex >= 0 && body.Read(chestIndex, out _, out var chestTurn) && Bones.ReferenceModelTurn(body.Pose, chestIndex, out var chestRest))
            heading = Quaternion.Normalize(chestTurn * Quaternion.Inverse(chestRest));
        Vector3 Chest(Vector3 v) => Vector3.Transform(v, heading);
        float upperLength = Vector3.Distance(shoulder, elbow), foreLength = Vector3.Distance(elbow, wristRest);
        var length = upperLength + foreLength;
        if (length < 0.05f) return false;
        var holderScale = MathF.Max(body.Size, 0.05f);
        var handLength = GripHandLength(body, side);
        var halfHand = body.Read($"j_hito_a_{s}", out var indexRest, out _) && body.Read($"j_ko_a_{s}", out var littleRest, out _) ? Vector3.Distance(indexRest, littleRest) * 0.75f : 0.04f;
        var zHand = ToyDefs.HandZ(def, halfHand, lenM);
        var cup = def.Cup > 0f;
        widM *= ToySwell(def, run);
        // Where it sits in the hand, by its size against the hand's.
        var gripDiameter = cup ? 2f * def.Cup * widM : 2f * def.Radius * widM;
        var place = GripTables.PlaceAt(cup, Math.Clamp(gripDiameter / (GripTables.HandPerPalm * handLength), 0.02f, 6f));
        var slant = cup ? 0f : place[3] * MathF.PI / 180;

        // Held: in front of the belly, pointing forward and up out of the fist, the palm in; then the player's edit.
        var spot = shoulder + Chest(new Vector3(outward * 0.12f, -0.62f, 0.5f)) * length;
        var axis = Chest(Vector3.Normalize(new Vector3(0, 0.65f, 0.76f)));
        var palmWay = Chest(new Vector3(-outward, -0.15f, 0));
        palmWay = Bones.SafeNormal(palmWay - axis * Vector3.Dot(palmWay, axis), Chest(-Vector3.UnitX * outward));
        // Cupped: the palm under its base, facing along it; the fingers forward and a little in.
        var cupFingers = Chest(new Vector3(-outward * 0.4f, -0.3f, 1f));
        if (cup)
        {
            palmWay = axis;
            cupFingers = Bones.SafeNormal(cupFingers - axis * Vector3.Dot(cupFingers, axis), Chest(Vector3.UnitZ));
            spot = shoulder + Chest(new Vector3(outward * 0.12f, -0.55f, 0.55f)) * length;
        }
        spot += Chest(toy.Move) * length;
        var twist = Quaternion.Normalize(heading * toy.Turn * Quaternion.Inverse(heading));
        axis = Vector3.Transform(axis, twist);
        palmWay = Vector3.Transform(palmWay, twist);
        cupFingers = Vector3.Transform(cupFingers, twist);
        var reach = spot - shoulder;
        if (reach.Length() > length * 0.97f) spot = shoulder + Vector3.Normalize(reach) * length * 0.97f;
        // The fingers' way for that: across the toy, slanted toward the thumb as the shaft grip is.
        Vector3 FingersFor(Vector3 a, Vector3 palm)
        {
            if (cup) return Bones.SafeNormal(cupFingers - a * Vector3.Dot(cupFingers, a), Chest(Vector3.UnitZ));
            var cross = Bones.SafeNormal(Vector3.Cross(a, palm) * outward, Chest(Vector3.UnitZ));
            return Bones.SafeNormal(cross * MathF.Cos(slant) + a * MathF.Sin(slant), cross);
        }
        var outOfPalm = cup ? handLength * place[1] + def.Bottom * lenM : handLength * place[1] + def.Radius * widM;
        Vector3 GripFrom(Vector3 wrist, Vector3 a, Vector3 palm) => wrist + FingersFor(a, palm) * (handLength * place[0]) + palm * outOfPalm;
        Vector3 WristFor(Vector3 grip, Vector3 a, Vector3 palm) => grip - FingersFor(a, palm) * (handLength * place[0]) - palm * outOfPalm;
        var gripHeld = GripFrom(spot, axis, palmWay);
        // The part that goes for a spot, as held: the tip, either end of the double, the sleeve's opening.
        Vector3 Lead(float end) => def.Form switch
        {
            ToyForm.Wand => gripHeld + axis * ((def.HeadAt - zHand) * lenM),
            ToyForm.Sleeve => gripHeld - axis * (def.Tip / 2 * lenM),
            ToyForm.Double => gripHeld + axis * (end * def.Tip * lenM),
            _ => gripHeld + axis * ((def.Tip - zHand) * lenM),
        };

        // Motion: the spot. One's own: the nearest to the toy as held, kept till it's far. A partner's: as sent.
        if (toy.Mine)
        {
            if (!toy.Motion || def.Form == ToyForm.Wand)
            {
                run.Target = 0;
                run.Spot = -1;
            }
            else
            {
                bool Still(nint who, int which)
                {
                    foreach (var (actor, at) in toy.Targets)
                        if (actor == who && at == which) return true;
                    return false;
                }
                if (run.Target != 0 && (!DpsState.Alive(run.Target) || !Still(run.Target, run.Spot)
                                        || ToySpotDistance(frame.BodyOf, run.Target, run.Spot, body.ToWorld(Lead(run.End))) > ToyDefs.LetGo))
                {
                    run.Target = 0;
                    run.Spot = -1;
                }
                if (run.Target == 0)
                {
                    var best = ToyDefs.Near;
                    foreach (var (who, which) in toy.Targets)
                    {
                        if (!ToyDefs.GoesIn(def, which)) continue;
                        for (var end = 1; end >= (def.Form == ToyForm.Double ? -1 : 1); end -= 2)
                        {
                            var far = ToySpotDistance(frame.BodyOf, who, which, body.ToWorld(Lead(end)));
                            if (far >= best) continue;
                            best = far;
                            run.Target = who;
                            run.Spot = which;
                            run.End = end;
                        }
                    }
                    if (run.Target != 0) run.Phase = 0;
                }
            }
        }
        else
        {
            run.Target = toy.Motion && def.Form != ToyForm.Wand ? toy.Target : 0;
            run.Spot = toy.Spot;
            run.End = toy.End < 0 ? -1 : 1;
        }
        var lead = def.Form == ToyForm.Double && run.End < 0 ? -1f : 1f;
        var going = run.Target != 0 && ToyDefs.GoesIn(def, run.Spot);
        run.WasAtBase = run.AtBase;
        run.Weight = Math.Clamp(run.Weight + dt / 0.6f * (going ? 1 : -1), 0f, 1f);
        Vector3 gripWant = default, axisWant = default;
        var haveWant = false;
        run.Shaft = null;
        run.AtBase = false;
        run.WantInside = float.NaN;
        var shallow = Math.Clamp(MathF.Min(toy.DepthMin, toy.DepthMax), 0f, 1f);
        var deep = Math.Clamp(MathF.Max(toy.DepthMin, toy.DepthMax), 0.05f, 1f);
        if (run.Weight > 0f && going)
        {
            ToyDefs.Stroke(toy.Pattern, run.Phase, out var pace);
            // The sleeve down at the base stays there a while.
            if (run.WasAtBase) pace *= 0.45f;
            run.Phase += dt * toy.Speed / 60.0 * run.Weight * pace;
            // 0 the shallow end, 1 the deep end.
            var x = ToyDefs.Stroke(toy.Pattern, run.Phase, out _);
            var depthNow = shallow + (deep - shallow) * x;
            if (run.Spot == ToyDefs.SpotShaft)
            {
                if (def.Form == ToyForm.Sleeve && ToyShaftLine(frame.BodyOf, run.Target, out var line, out var shaftRadius))
                {
                    // Down the shaft from its tip and back: at the deep end the tip comes out the far end.
                    var shaftLength = ToyShape.LineLength(line);
                    var travel = (shaftLength - 0.012f) * depthNow * 1.5f;
                    run.AtBase = travel >= shaftLength - 0.042f;
                    var sleeve = def.Tip * lenM * holderScale;
                    var at = shaftLength - Math.Clamp(travel, 0.03f, MathF.Max(0.03f, shaftLength - 0.012f));
                    run.Shaft = line;
                    run.ShaftRadius = shaftRadius;
                    run.SleeveAt = at;
                    ToyShape.LineAt(line, at + sleeve / 2, out var middle, out var dir);
                    gripWant = body.ToModel(middle);
                    axisWant = Bones.SafeNormal(body.DirToModel(dir), axis);
                    haveWant = true;
                    run.Pick = (run.Target, ToyDefs.SpotShaft, 1);
                }
            }
            else if (ToySpotWorld(frame.BodyOf, run.Target, run.Spot, out var entryW, out var wayW, out _, out _))
            {
                var entry = body.ToModel(entryW);
                var wayIn = Bones.SafeNormal(body.DirToModel(wayW), axis);
                // It leaves the hand the way it's held and curves into the spot along its way in. Where the hand was put
                // says which way it comes at the spot from: it's taken in and out along that line, the curve the same shape
                // all the way. Moving the hand moves it round the spot, turning it changes the curve.
                var held = Bones.SafeNormal(axis * lead, wayIn);
                var tipFromGrip = (def.Form == ToyForm.Double ? def.Tip : def.Tip - zHand) * lenM;
                var inHand = cup ? def.HandAt * lenM : halfHand;
                var leavesHeld = gripHeld + held * inHand;
                var fromWay = entry - leavesHeld;
                var approach = ToyDefs.TurnWithin(fromWay.LengthSquared() > 0.0004f ? Vector3.Normalize(fromWay) : wayIn, wayIn, ToyDefs.ApproachMost);
                var aim = ToyDefs.TurnWithin(held, wayIn, Math.Clamp(toy.Arch, 0f, 1f) * ToyDefs.ArcMost);
                // Never leaving the hand away from the spot: no loop.
                aim = ToyDefs.TurnWithin(aim, approach, ToyDefs.LeaveMost);
                var free = MathF.Max(0.02f, tipFromGrip - inHand);
                var most = MathF.Max(0.02f, free - 0.012f * lenM) * (run.Spot == 2 ? 0.6f : 1f);
                var depth = -0.03f * lenM + (most + 0.03f * lenM) * depthNow;
                var outside = MathF.Max(0.004f, free - depth);
                run.WantInside = depth * holderScale;
                // The curve's ends this far apart, for that much of it outside.
                var chord = outside / ToyDefs.CurveRatio(aim, wayIn, approach);
                var leaves = entry - approach * chord;
                axisWant = aim;
                gripWant = leaves - aim * inHand;
                haveWant = true;
                run.Pick = (run.Target, run.Spot, (int)lead);
            }
        }
        if (!haveWant) run.Pick = default;
        if (haveWant)
        {
            var turnTo = Bones.FromTo(axis * lead, axisWant);
            var w = Bones.SmoothStep(run.Weight);
            var part = Quaternion.Slerp(Quaternion.Identity, turnTo, w);
            var axisNow = Vector3.Transform(axis, turnTo);
            var palmNow = Vector3.Transform(palmWay, turnTo);
            var spotWant = WristFor(gripWant, axisNow, palmNow);
            spot = Vector3.Lerp(spot, spotWant, w);
            axis = Vector3.Transform(axis, part);
            palmWay = Vector3.Transform(palmWay, part);
            cupFingers = Vector3.Transform(cupFingers, part);
            reach = spot - shoulder;
            if (reach.Length() > length * 0.99f) spot = shoulder + Vector3.Normalize(reach) * length * 0.99f;
        }

        // The arm reaching it, the elbow down and out (and as the player set it).
        var pole = Chest(new Vector3(outward * 0.6f, -1f, -0.18f));
        if (toy.Elbow != Vector3.Zero) pole = Bones.SafeNormal(pole, Chest(-Vector3.UnitY)) + Chest(toy.Elbow);
        var toSpot = spot - shoulder;
        var dirTo = Bones.SafeNormal(toSpot, -Vector3.UnitY);
        if (!JointLimits.ArmRange(upperLength, foreLength, 0.999f, out var armNear, out var armFar)) return false;
        var d = Math.Clamp(toSpot.Length(), armNear, armFar);
        pole = Bones.SafeNormal(pole - dirTo * Vector3.Dot(pole, dirTo), Bones.SafeNormal(Vector3.Cross(dirTo, Vector3.UnitX), -Vector3.UnitY));
        var cos = Math.Clamp((upperLength * upperLength + d * d - foreLength * foreLength) / (2 * upperLength * d), -1, 1);
        var newElbow = shoulder + dirTo * upperLength * cos + pole * upperLength * MathF.Sqrt(1 - cos * cos);
        if (run.Posed != number - 1) run.Wrist.HasRoll = false;
        run.Posed = number;
        // The hand turned: its fingers round the toy, the palm on it.
        if (!PosePlainArm(body, side, upper, fore, hand, shoulder, elbow, newElbow, shoulder + dirTo * d, FingersFor(axis, palmWay), palmWay, run.Wrist, true)) return false;
        // The fingers round it: the hand's shape for its size from the tables, then each finger settled onto it.
        if (!TableGrip(body, side, gripDiameter, cup, dt)) RestFingers(body, side, cup ? 0.6f : 1f);
        if (ToyInHand(body, side, def, lenM, widM, out var lineAt, out var lineWay, out _, out _))
            ToyWrapFingers(body, side, run, cup ? lineAt - lineWay * (def.Bottom * lenM) : lineAt, lineWay, cup ? def.Cup * widM : def.Radius * widM,
                cup ? -0.002f : float.NegativeInfinity, dt, -0.6f, 0.6f);
        // The toy where this hand holds it, as posed, before Customize+'s turns on the arm are undone: the toy placed from
        // this sits in the hand as drawn.
        run.HandKnown = ToyInHand(body, side, def, lenM, widM, out run.HandAt, out run.HandAxis, out run.HandUp, out run.HalfHand);
        // Taken up over a moment, not in one frame.
        run.In = Math.Clamp(run.In + dt / 0.3f, 0f, 1f);
        var blend = Bones.SmoothStep(run.In);
        if (blend < 0.999f)
        {
            BlendArm(body, body.Subtree(top), blend);
            run.HandKnown = ToyInHand(body, side, def, lenM, widM, out run.HandAt, out run.HandAxis, out run.HandUp, out run.HalfHand);
        }
        if (config.ArmCancelChanges && body.LocalChange != null) CancelAfterUs(body, upper, hand, out _);
        return true;
    }

    // ---------------------------------------------------------------- the grip tables on a hand

    /// The hand's frame for the tables (model space): the wrist, x to the middle knuckle, y out of the palm, z to the
    /// thumb's side; the palm's length. Rest: the skeleton's rest pose.
    private bool GripFrame(Body body, int side, bool rest, out Vector3 wrist, out Vector3 x, out Vector3 y, out Vector3 z, out float palm)
    {
        wrist = x = y = z = default;
        palm = 0f;
        var s = BodyIk.SideName[side];
        int te = body.Index($"j_te_{s}"), naka = body.Index($"j_naka_a_{s}"), hito = body.Index($"j_hito_a_{s}"), ko = body.Index($"j_ko_a_{s}");
        if (te < 0 || naka < 0 || hito < 0 || ko < 0) return false;
        Vector3 At(int i) => Bones.Translation(Bones.ReferenceModel(body.Pose, i));
        Vector3 knuckle, index, little;
        if (rest)
        {
            wrist = At(te);
            knuckle = At(naka);
            index = At(hito);
            little = At(ko);
        }
        else if (!body.Read(te, out wrist, out _) || !body.Read(naka, out knuckle, out _) || !body.Read(hito, out index, out _) || !body.Read(ko, out little, out _)) return false;
        palm = Vector3.Distance(wrist, knuckle);
        if (palm < 1e-4f) return false;
        x = (knuckle - wrist) / palm;
        var across = index - little;
        y = Vector3.Cross(across, x);
        if (y.LengthSquared() < 1e-12f) return false;
        y = Vector3.Normalize(y);
        // Which way is out of the palm: checked against the palm's facing as posed, once a hand.
        if (!rest && PalmNormal(body, side, out var facing, out _, out _)) gripMirror[side] = Vector3.Dot(facing, y) < 0f ? -1 : 1;
        if (gripMirror[side] == 0) return false;
        if (gripMirror[side] < 0) y = -y;
        z = Bones.SafeNormal(across - x * Vector3.Dot(across, x) - y * Vector3.Dot(across, y), Vector3.Cross(x, y));
        return float.IsFinite(x.X + y.X + z.X);
    }

    /// Where a thing of this diameter sits in the hand as posed now: a bar's middle line and its way (toward the thumb's
    /// side), or a cup's flat end and the way it stands out of the palm.
    private bool GripPlace(Body body, int side, float diameter, bool cup, out Vector3 at, out Vector3 axis, out Vector3 fingers)
    {
        at = axis = fingers = default;
        if (!GripFrame(body, side, false, out var wrist, out var x, out var y, out var z, out var palm)) return false;
        var p = GripTables.PlaceAt(cup, GripTables.Width(diameter, palm));
        const float rad = MathF.PI / 180f;
        fingers = x;
        if (cup)
        {
            at = wrist + x * (p[0] * palm) + y * (p[1] * palm) + z * (p[2] * palm);
            axis = Bones.SafeNormal(y + x * MathF.Sin(p[3] * rad) + z * MathF.Sin(p[4] * rad), y);
        }
        else
        {
            at = wrist + x * (p[0] * palm) + y * (p[1] * palm + diameter / 2);
            axis = Bones.SafeNormal(x * MathF.Sin(p[3] * rad) + y * MathF.Sin(p[4] * rad) + z * (MathF.Cos(p[3] * rad) * MathF.Cos(p[4] * rad)), z);
        }
        return true;
    }

    /// A bone's own way and pad (its local space), from the rest pose.
    private (Vector3 Dir, Vector3 Pad)? GripLocal(Body body, int side, string name, string? next, string? before)
    {
        var s = BodyIk.SideName[side];
        var index = body.Index($"{name}_{s}");
        if (index < 0) return null;
        var key = ((nint)body.Pose->Skeleton, index);
        if (gripBoneLocal.TryGetValue(key, out var known)) return known;
        if (!GripFrame(body, side, true, out _, out var x, out var y, out var z, out _)) return null;
        var rest = Bones.ReferenceModel(body.Pose, index);
        var restAt = Bones.Translation(rest);
        var nextIndex = next != null ? body.Index($"{next}_{s}") : -1;
        var beforeIndex = before != null ? body.Index($"{before}_{s}") : -1;
        Vector3 dir;
        if (nextIndex >= 0) dir = Bones.Translation(Bones.ReferenceModel(body.Pose, nextIndex)) - restAt;
        else if (beforeIndex >= 0) dir = restAt - Bones.Translation(Bones.ReferenceModel(body.Pose, beforeIndex));
        else return null;
        dir = Bones.SafeNormal(dir, x);
        Vector3 pad;
        if (name.StartsWith("j_oya", StringComparison.Ordinal))
        {
            // The solver's resting thumb pad: (0, 0.25, -1) in the hand frame.
            var n0 = y * 0.25f - z;
            pad = Bones.SafeNormal(n0 - dir * Vector3.Dot(n0, dir), y);
        }
        else pad = Bones.SafeNormal(y - dir * Vector3.Dot(y, dir), y);
        var back = Quaternion.Inverse(Quaternion.Normalize(Bones.Rotation(rest)));
        var local = (Vector3.Transform(dir, back), Vector3.Transform(pad, back));
        if (gripBoneLocal.Count > 4096) gripBoneLocal.Clear();
        gripBoneLocal[key] = local;
        return local;
    }

    /// The fingers and thumb round a thing of this diameter, from the tables: a bar (round it) or a cup (from its flat end).
    private bool TableGrip(Body body, int side, float diameter, bool cup, float dt)
    {
        if (!GripFrame(body, side, false, out _, out var x, out var y, out var z, out var palm)) return false;
        var s = BodyIk.SideName[side];
        var three = body.Index($"iv_naka_c_{s}") >= 0;
        var names = three ? GripTables.Bones3 : GripTables.Bones2;
        var rows = cup ? (three ? GripTables.CupRows3 : GripTables.CupRows2) : (three ? GripTables.BarRows3 : GripTables.BarRows2);
        var width = GripTables.Width(diameter, palm);
        var key = (body.Actor, side);
        if (!gripStates.TryGetValue(key, out var st))
        {
            if (gripStates.Count > 64) gripStates.Clear();
            gripStates[key] = st = new GripState();
        }
        var want = MathF.Log(width);
        st.LogWidth = !float.IsFinite(st.LogWidth) || dt <= 0f ? want : st.LogWidth + (want - st.LogWidth) * Math.Clamp(dt * 8f, 0f, 1f);
        var w = MathF.Exp(st.LogWidth);
        // The jump: a bar's thumb from round it to along it, a cup's whole hand from hooked to flat; picked with a margin,
        // then swapped over a moment.
        float jumpLo = cup ? 1.06f : 0.55f, jumpHi = cup ? 1.18f : 0.58f;
        if (w >= (cup ? 1.12f : 0.57f)) st.Far = true;
        else if (w <= jumpLo) st.Far = false;
        var mixWant = st.Far ? 1f : 0f;
        var mixStep = dt / (cup ? 0.25f : 0.2f);
        st.FarMix = dt <= 0f ? mixWant : st.FarMix + Math.Clamp(mixWant - st.FarMix, -mixStep, mixStep);
        Vector3 ToModel(Vector3 v) => x * v.X + y * v.Y + z * v.Z;
        for (var k = 0; k < names.Length; k++)
        {
            var name = names[k];
            var thumb = name.StartsWith("j_oya", StringComparison.Ordinal);
            var swapped = cup || thumb;
            (Vector3 Dir, Vector3 Pad) Side(bool far) => swapped
                ? GripTables.BoneAt(rows, st.LogWidth, k, false, far ? jumpHi : 0f, far ? float.PositiveInfinity : jumpLo)
                : GripTables.BoneAt(rows, st.LogWidth, k, false);
            var (dir, pad) = Side(false);
            if (swapped && st.FarMix > 0.001f)
            {
                var (dir2, pad2) = Side(true);
                dir = Bones.SafeNormal(Vector3.Lerp(dir, dir2, st.FarMix), dir2);
                pad = Vector3.Lerp(pad, pad2, st.FarMix);
                pad = Bones.SafeNormal(pad - dir * Vector3.Dot(pad, dir), pad2);
            }
            // Its own way and pad: to the next bone of the digit, or on from the one before.
            var stem = name[..name.LastIndexOf('_')];
            var letter = name[^1];
            var digit = stem.StartsWith("iv_", StringComparison.Ordinal) ? stem[3..] : stem[2..];
            var next = letter switch
            {
                'a' => $"j_{digit}_b",
                'b' => thumb ? null : three ? $"iv_{digit}_c" : null,
                _ => null,
            };
            var before = letter switch { 'b' => $"j_{digit}_a", 'c' => $"j_{digit}_b", _ => null };
            if (thumb && letter == 'b' && body.Index($"iv_oya_c_{s}") >= 0) next = "iv_oya_c";
            if (GripLocal(body, side, name, next, before) is not { } local) continue;
            var index = body.Index($"{name}_{s}");
            if (!body.Read(index, out var at, out var turnNow)) continue;
            var wanted = HandMath.TurnFrame(local.Dir, local.Pad, ToModel(dir), ToModel(pad));
            Turn(body, index, at, Quaternion.Normalize(wanted * Quaternion.Inverse(turnNow)));
        }
        return true;
    }

    /// Where a toy lies in the hand as posed now (model space): its line's point at the hand (a gripped one: the middle of
    /// the grip; a cupped one: its base), the line's way (base to tip) and its top's way.
    internal bool ToyInHand(Body body, int side, ToyDef def, float lenM, float widM, out Vector3 at, out Vector3 axis, out Vector3 up, out float halfHand)
    {
        at = axis = up = default;
        halfHand = 0.04f;
        var s = BodyIk.SideName[side];
        if (!PalmNormal(body, side, out var palmFacing, out _, out _)) return false;
        if (!body.Read($"j_hito_a_{s}", out var indexKnuckle, out _) || !body.Read($"j_ko_a_{s}", out var littleKnuckle, out _)) return false;
        halfHand = (indexKnuckle - littleKnuckle).Length() * 0.75f;
        if (def.Cup > 0f)
        {
            if (!GripPlace(body, side, 2f * def.Cup * widM, true, out var flatEnd, out axis, out var cupFingers)) return false;
            at = flatEnd + axis * (def.Bottom * lenM);
            // Its underside toward the wrist.
            up = Bones.SafeNormal(cupFingers - axis * Vector3.Dot(cupFingers, axis), Vector3.UnitY);
            return true;
        }
        if (!GripPlace(body, side, 2f * def.Radius * widM, false, out at, out axis, out _)) return false;
        up = Bones.SafeNormal(palmFacing - axis * Vector3.Dot(palmFacing, axis), Vector3.UnitY);
        return true;
    }

    /// Each finger curled in (both its joints together, toward the palm) till it just touches the toy: a round bar, a
    /// line and its radius, from <paramref name="from"/> along it on (a cupped base: only above the palm). Eased.
    private void ToyWrapFingers(Body body, int side, HeldToyRun run, Vector3 lineAt, Vector3 lineWay, float radius, float from, float dt, float curlLo, float curlHi)
    {
        if (!HandFrame(body, side, out var f, out var n, out _)) return;
        var plain = Bones.SafeNormal(Vector3.Cross(f, n), Vector3.UnitX);
        var hinge = plain;
        var s = BodyIk.SideName[side];
        // Which way curls them in: toward the palm side, checked on the middle finger.
        {
            int a0 = body.Index($"j_naka_a_{s}"), b0 = body.Index($"j_naka_b_{s}");
            if (a0 >= 0 && b0 >= 0 && body.Read(a0, out var pa0, out _) && body.Read(b0, out var before, out _))
            {
                Turn(body, a0, pa0, Quaternion.CreateFromAxisAngle(plain, 0.3f));
                if (body.Read(b0, out var after, out _) && Vector3.Dot(after - before, n) < 0f) hinge = -hinge;
                if (body.Read(a0, out pa0, out _)) Turn(body, a0, pa0, Quaternion.CreateFromAxisAngle(plain, -0.3f));
            }
        }
        Span<Vector3> probes = stackalloc Vector3[6];
        for (var d = 0; d < ToyFingers.Length; d++)
        {
            int a = body.Index($"j_{ToyFingers[d]}_a_{s}"), b = body.Index($"j_{ToyFingers[d]}_b_{s}"), c = body.Index($"iv_{ToyFingers[d]}_c_{s}");
            if (a < 0 || b < 0) continue;
            void Curl(float angle)
            {
                if (!body.Read(a, out var pa, out _)) return;
                Turn(body, a, pa, Quaternion.CreateFromAxisAngle(hinge, angle * 0.45f));
                if (body.Read(b, out var pb, out _)) Turn(body, b, pb, Quaternion.CreateFromAxisAngle(hinge, angle * 0.55f));
            }
            void Uncurl(float angle)
            {
                if (body.Read(b, out var pb, out _)) Turn(body, b, pb, Quaternion.CreateFromAxisAngle(hinge, -angle * 0.55f));
                if (body.Read(a, out var pa, out _)) Turn(body, a, pa, Quaternion.CreateFromAxisAngle(hinge, -angle * 0.45f));
            }
            float Clearance(Span<Vector3> at)
            {
                if (!body.Read(a, out var pa, out _) || !body.Read(b, out var pb, out _)) return 1f;
                var pc = c >= 0 && body.Read(c, out var got, out _) ? got : pb + (pb - pa) * 0.6f;
                var tip = pc + (pc - pb) * 0.8f;
                at[0] = Vector3.Lerp(pa, pb, 0.5f);
                at[1] = pb;
                at[2] = Vector3.Lerp(pb, pc, 0.5f);
                at[3] = pc;
                at[4] = Vector3.Lerp(pc, tip, 0.5f);
                at[5] = tip;
                var least = 1f;
                foreach (var p in at)
                {
                    var w = p - lineAt;
                    var along = Vector3.Dot(w, lineWay);
                    if (along < from) continue;
                    least = MathF.Min(least, (w - lineWay * along).Length() - radius - ToyGripThick);
                }
                return least;
            }
            // The most it can curl and stay clear of it.
            float lo = curlLo, hi = curlHi;
            Curl(lo);
            var clearOpen = Clearance(probes);
            Uncurl(lo);
            float want;
            if (clearOpen < 0f) want = lo;
            else
            {
                Curl(hi);
                var clearShut = Clearance(probes);
                Uncurl(hi);
                if (clearShut >= 0f) want = hi;
                else
                {
                    for (var step = 0; step < 7; step++)
                    {
                        var mid = 0.5f * (lo + hi);
                        Curl(mid);
                        var clear = Clearance(probes);
                        Uncurl(mid);
                        if (clear >= 0f) lo = mid;
                        else hi = mid;
                    }
                    want = lo;
                }
            }
            var had = run.Curl[d];
            run.Curl[d] = dt <= 0f || !float.IsFinite(had) ? want : had + (want - had) * Math.Clamp(dt * 16f, 0f, 1f);
            Curl(run.Curl[d]);
        }
    }
}

/// <summary>One hand's toy as it goes (the bone thread's): its motion, the spot it's in, the toy in the hand as posed.</summary>
public sealed class HeldToyRun
{
    internal ToyHeld? Held;
    internal long Seen, Posed = -10;
    public int Kind = -1;
    public double Phase;
    /// Into the motion: 0 held where set, 1 going. In: taken up, 0 to 1.
    public float Weight, In;
    public nint Target;
    public int Spot = -1, End = 1;
    /// One's own: the spot gone for now, for the partner to be told (target, spot, end); none: default.
    public (nint Target, int Spot, int End) Pick;
    public bool ArmPosed;
    /// The toy in the hand as posed (the holder's model space).
    public bool HandKnown;
    public Vector3 HandAt, HandAxis, HandUp;
    public float HalfHand;
    /// Each free end: where it's swung to, how fast, where it'd be if hard last frame.
    public Vector3[]? TipAt, TipSpeed, TipWas;
    /// The sleeve: down at the shaft's base; the shaft it's on, how thick, how far up it its opening is; each ring's stretch.
    public bool AtBase, WasAtBase;
    public List<Vector3>? Shaft;
    public float ShaftRadius, SleeveAt = float.NaN;
    public float[]? Expand;
    /// Into a spot: how far in it's meant to be now (world metres).
    public float WantInside = float.NaN;
    public double LastAt;
    internal readonly float[] Curl = [float.NaN, float.NaN, float.NaN, float.NaN];
    internal readonly DpsHands.Hold Wrist = new();
}
