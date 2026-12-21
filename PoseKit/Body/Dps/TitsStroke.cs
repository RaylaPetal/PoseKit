using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Dps;

/// <summary>
/// The breasts' stroke (S&amp;G's Tits), before the shaft is bent so it bends to where they went: the arms pressing the
/// breasts together as S&amp;G's pose has them, the breasts pushed up and down the shaft with each stroke (quicker and
/// quicker before the shaft's owner comes, then squeezed and held down at the base), the hands moved with them onto the
/// skin's own sides, the torso bobbing a little. The cleavage is read from the skin, and the one whose breasts they are
/// goes down to the shaft as it starts.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Tits.cs, numbers unchanged. S&amp;G holds
/// its own player's breasts with its grab system (springs on the breast, the fingers wrapped); PoseKit has none, so
/// everyone's go the way S&amp;G poses a copy's: the arms to the pose, the breasts' bones moved. The mirrored stroke and
/// the press toward the middle, the grab's in S&amp;G, are put on the bones here.</remarks>
public sealed unsafe class TitsStroke : IBodyWriter
{
    private const float TitsBobPerMinute = 40f, TitsFrom = 0.12f, TitsTo = 0.55f, TitsEase = 0.5f;
    private const float TitsBodyShare = 0f, TitsBreastMost = 0.045f;
    private const float TitsTorsoLow = 4f, TitsTorsoHigh = 5f, TitsNod = 4f;
    /// Seconds from the Cum button to the first shot: the breasts quicker and quicker (S&amp;G's TitsBuildFor).
    public const double BuildFor = 1.6;

    /// How far one's breasts go and their torso bobs (of what's usual), how much deeper the shaft sits between them (m),
    /// and whether the right one goes the other way (S&amp;G's TitsSetOf).
    public readonly record struct TitsSet(float Move, float Bob, float Depth, bool Mirror)
    {
        public static readonly TitsSet Usual = new(0.5f, 0.25f, 0f, false);

        public TitsSet Clamped() => new(float.IsFinite(Move) ? Math.Clamp(Move, 0f, 2f) : 0.5f, float.IsFinite(Bob) ? Math.Clamp(Bob, 0f, 3f) : 0.25f,
            float.IsFinite(Depth) ? Math.Clamp(Depth, -0.1f, 0.04f) : 0f, Mirror);
    }

    private sealed class Run
    {
        public nint Giver;
        public float Phase, Weight, Stroke, Hold, Reach;
        public double BuildUntil;
        public long Frame;
    }

    private readonly Configuration config;
    private readonly DpsState dps;
    private readonly BodyCrouch crouch;
    private readonly BodyRegistry registry;
    private readonly Func<nint, BodyWhose> whoseOf;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(nint Receiver, Spot Spot), Run> runs = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<(double At, Action Fire)> comeDue = [];
    private bool comeFiring;
    private TitsSet partnerSet = TitsSet.Usual;

    // The cleavage and each breast's outside, from the skin.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(nint Actor, int Side), Vector3> sides = new();
    private readonly Dictionary<nint, double> cleavageWhen = [];
    private readonly Dictionary<nint, int> cleavageRead = [];
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> skin = [];
    private readonly List<float> skinFwd = [], skinUp = [];

    // The crouch down to the shaft, this player's.
    private nint crouchFrom;
    private bool crouchSet, crouchDone;
    private double crouchSince;

    /// Whether a character is coming now (the climax service's), for the squeeze.
    public Func<nint, bool> Coming { get; set; } = _ => false;

    public TitsStroke(Configuration config, DpsState dps, BodyCrouch crouch, BodyRegistry registry, Func<nint, BodyWhose> whoseOf, BodySync sync)
    {
        this.config = config;
        this.dps = dps;
        this.crouch = crouch;
        this.registry = registry;
        this.whoseOf = whoseOf;
        sync.AddProfileKey("tj",
            () => Mine() is var m && m != TitsSet.Usual ? string.Join(',', BodySync.Number(m.Move), BodySync.Number(m.Bob), BodySync.Number(m.Depth), m.Mirror ? "1" : "0") : null,
            value =>
            {
                partnerSet = TitsSet.Usual;
                var parts = value?.Split(',');
                if (parts is { Length: 4 } && BodySync.TryNumber(parts[0], out var move) && BodySync.TryNumber(parts[1], out var bob) && BodySync.TryNumber(parts[2], out var depth))
                    partnerSet = new TitsSet(move, bob, depth, parts[3] == "1").Clamped();
            });
    }

    private TitsSet Mine() => new TitsSet(config.TitsMove, config.TitsBob, config.TitsDepth, config.TitsMirror).Clamped();

    public TitsSet SetOf(nint actor) => whoseOf(actor) switch
    {
        BodyWhose.Partner => partnerSet,
        BodyWhose.PartnerSentNone => TitsSet.Usual,
        _ => Mine(),
    };

    // ---------------------------------------------------------------- the shaft's owner coming, the crouch (framework thread)

    /// The Cum button for someone between a pair of breasts: not yet, the breasts go quicker first, then
    /// <paramref name="fire"/> is called. False: not between any, now as ever (S&amp;G's TitsComeLater).
    public bool ComeLater(nint giver, Action fire)
    {
        if (comeFiring || giver == 0) return false;
        var now = clock.Elapsed.TotalSeconds;
        var any = false;
        foreach (var run in runs.Values)
            if (run.Giver == giver && run.Weight > 0.5f)
            {
                any = true;
                if (run.BuildUntil < now) run.BuildUntil = now + BuildFor;
            }
        if (!any) return false;
        if (!comeDue.Exists(d => d.At > now)) comeDue.Add((now + BuildFor, fire));
        return true;
    }

    /// Every framework tick: the ones waiting on the breasts whose time has come, and this player's crouch to the shaft.
    public void Tick()
    {
        var now = clock.Elapsed.TotalSeconds;
        for (var i = comeDue.Count - 1; i >= 0; i--)
        {
            if (now < comeDue[i].At) continue;
            var fire = comeDue[i].Fire;
            comeDue.RemoveAt(i);
            comeFiring = true;
            try
            {
                fire();
            }
            finally
            {
                comeFiring = false;
            }
        }
        CrouchToShaft(now);
    }

    /// The shaft between this player's breasts: once, as it starts (stood up, not down already), down to it; up again
    /// when it's over, if it was this that took them down (S&amp;G's UpdateTitsCrouch).
    private void CrouchToShaft(double now)
    {
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        nint from = 0;
        if (me != 0)
            foreach (var link in dps.Links)
                if (link.Spot == Spot.Breasts && link.Receiver == me && link.Giver != me)
                {
                    from = link.Giver;
                    break;
                }
        if (from == 0)
        {
            if (crouchFrom != 0 && crouchSet && me != 0 && crouch.LevelOf(me) > 0f) crouch.SetLevel(me, 0f);
            crouchFrom = 0;
            crouchSet = false;
            return;
        }
        if (crouchFrom != from)
        {
            crouchFrom = from;
            crouchSet = crouchDone = false;
            crouchSince = now;
        }
        if (crouchDone) return;
        if (!config.TitsCrouch || crouch.LevelOf(me) > 0.001f || BodyCrouch.Seated(me) || !dps.NoAnimation(me) || now - crouchSince > 4)
        {
            crouchDone = true;
            return;
        }
        if (CrouchLevel(from, me) is not { } level) return;
        crouchDone = true;
        if (level <= 0.02f) return;
        crouch.SetLevel(me, Math.Clamp(level, 0f, 1f));
        crouchSet = true;
    }

    /// How far down puts the cleavage where the shaft's stroke has its middle: knees bent for a little, on the knees for
    /// more, sat back toward the heels for the most. Null: not measured yet (S&amp;G's TitsCrouchLevel).
    private float? CrouchLevel(nint from, nint on)
    {
        if (dps.ShaftMetres(from) is not { } length || !(length > 0.01f) || !float.IsFinite(length)) return null;
        if (Body.ForReading(from) is not { } giver || Body.ForReading(on) is not { } body) return null;
        if (!DpsState.Chain(giver, out var chain, out _) || chain.Length == 0 || !giver.Read(chain[0], out var baseModel, out _)) return null;
        var baseAt = giver.ToWorld(baseModel);
        if (!BodySpots.World(body, Spot.Breasts, HoleOf(on, Spot.Breasts), out var spot, out var way, out _, out _)) return null;
        var along = Bones.SafeNormal(way, Vector3.UnitY);
        var down = spot.Y - (baseAt.Y + along.Y * length * 0.5f * (TitsFrom + TitsTo));
        if (!float.IsFinite(down)) return null;
        if (down < 0.03f) return 0f;
        var unit = BodyCrouch.Unit(body);
        if (unit <= 0f) return null;
        // The knees bent: down by up to 0.28 of the body's size, the crouch's first notches.
        var size = unit * body.RootScale.Y;
        var bent = 0.28f * size;
        if (down <= bent) return 0.4f * down / bent;
        if (!body.Read("j_asi_a_l", out var hip, out _) || !body.Read("j_asi_b_l", out var knee, out _)) return 0.4f;
        // On the knees, upright: the hips a thigh above them; sat back from there, the thighs tipping: lower.
        var thigh = Vector3.Distance(hip, knee) * body.RootScale.Y;
        var upright = hip.Y * body.RootScale.Y - BodyCrouch.KneeUp * size - thigh;
        if (!(thigh > 0.05f) || upright <= bent) return 0.4f;
        if (down < upright) return down - bent < upright - down ? 0.4f : 0.41f;
        const float most = 68f * MathF.PI / 180f;
        var sit = MathF.Acos(Math.Clamp(1f - (down - upright) / thigh, MathF.Cos(most), 1f));
        return 0.41f + 0.59f * sit / most;
    }

    // ---------------------------------------------------------------- the frame

    public void Write(BodyFrame frame)
    {
        var dt = Math.Clamp(frame.Dt, 0f, 0.1f);
        foreach (var link in dps.Links)
        {
            if (link.Spot != Spot.Breasts || link.Giver == link.Receiver) continue;
            if (!runs.TryGetValue((link.Receiver, link.Spot), out var run))
            {
                if (runs.Count > 16) runs.Clear();
                runs[(link.Receiver, link.Spot)] = run = new Run();
            }
            run.Giver = link.Giver;
            run.Frame = frame.Number;
        }
        foreach (var ((receiver, spot), run) in runs)
        {
            var going = run.Frame == frame.Number;
            var body = frame.BodyOf(receiver);
            var giver = frame.BodyOf(run.Giver);
            if (body == null || giver == null)
            {
                if (!going) Over(receiver, spot);
                continue;
            }
            try
            {
                ReadSkin(body);
                Tits(body, giver, run, going, dt);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] tits: {ex.Message}");
            }
            if (run.Weight <= 0f && !going) Over(receiver, spot);
        }
    }

    private void Over(nint receiver, Spot spot)
    {
        runs.TryRemove((receiver, spot), out _);
        BodySpots.CleavageFromSkin.TryRemove(receiver, out _);
        BodySpots.CleavageSunk.TryRemove(receiver, out _);
        sides.TryRemove((receiver, 0), out _);
        sides.TryRemove((receiver, 1), out _);
        cleavageRead.Remove(receiver);
    }

    private DpsHole HoleOf(nint receiver, Spot spot)
    {
        foreach (var link in dps.Links)
            if (link.Receiver == receiver && link.Spot == spot) return link.Hole;
        return BodySpots.Default(spot);
    }

    /// The shaft's base as the animation has it (world), and its length as the bend last measured it.
    private bool Shaft(Body giver, out Vector3 baseAt, out float length)
    {
        baseAt = default;
        length = dps.ShaftMetres(giver.Actor) ?? 0f;
        if (!(length > 0.01f) || !float.IsFinite(length)) return false;
        if (!DpsState.Chain(giver, out var chain, out _) || !giver.Read(chain[0], out var model, out _)) return false;
        baseAt = giver.ToWorld(model);
        return true;
    }

    private void Tits(Body body, Body giver, Run run, bool going, float dt)
    {
        var set = SetOf(body.Actor);
        BodySpots.CleavageSunk[body.Actor] = set.Depth;
        // About to come: quicker and quicker; coming: squeezed and held down at the base till it's done, then on from there.
        var now = clock.Elapsed.TotalSeconds;
        var build = run.BuildUntil > now ? 1f - (float)Math.Clamp((run.BuildUntil - now) / BuildFor, 0, 1) : 0f;
        run.Hold = Math.Clamp(run.Hold + (Coming(run.Giver) ? dt / 0.3f : -dt / 0.9f), 0f, 1f);
        var phase = run.Phase + dt * TitsBobPerMinute / 60f * (1f + 1.4f * build) * (1f - run.Hold) * 2f * MathF.PI;
        run.Phase = float.IsFinite(phase) ? phase % (2f * MathF.PI) : 0f;
        // Held: let go, it starts from the bottom.
        if (run.Hold >= 0.999f) run.Phase = 2f * MathF.PI - 0.5f;
        run.Stroke = MathF.Cos(run.Phase + 0.5f) * (1f - run.Hold) + run.Hold;
        var found = Shaft(giver, out var baseAt, out var length) &
                    BodySpots.World(body, Spot.Breasts, HoleOf(body.Actor, Spot.Breasts), out var spot, out _, out _, out _);
        var far = (spot - baseAt).Length();
        var inReach = found && float.IsFinite(far) && far <= 2.5f * length;
        run.Weight = Math.Clamp(run.Weight + (going && inReach ? 1f : -1f) * dt / TitsEase, 0f, 1f);
        if (!found || run.Weight <= 0.001f) return;
        var w = Bones.SmoothStep(run.Weight);
        run.Reach = MathF.Min(length * 0.5f * (TitsTo - TitsFrom) * (1f - TitsBodyShare), TitsBreastMost * body.Size) * set.Move;
        TorsoBob(body, w, run.Stroke, set.Bob);
        Arms(body, w, run, set.Mirror);
    }

    /// The cleavage's bottom and each breast's outside, from the skin as it's drawn; found again a few times a second
    /// and eased, so it doesn't jump (S&amp;G's UpdateTitsCleavage).
    private void ReadSkin(Body body)
    {
        var on = body.Actor;
        var now = clock.Elapsed.TotalSeconds;
        if (cleavageWhen.TryGetValue(on, out var last) && now - last < 0.1) return;
        if (cleavageWhen.Count > 32) cleavageWhen.Clear();
        cleavageWhen[on] = now;
        registry.Request(on);
        if (registry.SkinOf(on) is not { Done: true } cloud || !SkinPose.Now(body, cloud, skin)) return;
        skin.RemoveAll(p => p.Kind != ZoneKind.Breasts);
        if (skin.Count < 20) return;
        if (!body.Read("j_mune_l", out var l, out _) || !body.Read("j_mune_r", out var r, out _) || !body.Read("j_sebo_c", out var chestAt, out var chestTurn)) return;
        var middle = (l + r) * 0.5f;
        var across = Bones.SafeNormal(l - r, Vector3.UnitX);
        var way = Bones.SafeNormal(Vector3.Transform(BodySpots.TitsSpotWay, chestTurn), Vector3.UnitY);
        way = Bones.SafeNormal(way - across * Vector3.Dot(way, across), way);
        var ahead = Bones.SafeNormal(Vector3.Cross(across, way), Vector3.UnitZ);
        if (Vector3.Dot(ahead, Vector3.UnitZ) < 0f) ahead = -ahead;
        // Each breast's outside on the skin, from its own bone in the chest's axes, so it goes with the breast as it's moved.
        for (var side = 0; side < 2; side++)
        {
            var mine = side == 0 ? l : r;
            var outward = side == 0 ? across : -across;
            var sum = Vector3.Zero;
            var count = 0;
            foreach (var p in skin)
                if (Vector3.Dot(p.Model - middle, outward) > 0.02f)
                {
                    sum += p.Model;
                    count++;
                }
            if (count < 10) continue;
            var centre = sum / count;
            var best = float.MinValue;
            var bestAt = centre;
            foreach (var p in skin)
            {
                var d = p.Model - centre;
                if (MathF.Abs(Vector3.Dot(d, way)) > 0.03f) continue;
                var score = Vector3.Dot(d, outward) + 0.35f * Vector3.Dot(d, ahead);
                if (score > best)
                {
                    best = score;
                    bestAt = p.Model;
                }
            }
            var sideLocal = Vector3.Transform(bestAt - mine, Quaternion.Inverse(chestTurn));
            if (!float.IsFinite(sideLocal.X + sideLocal.Y + sideLocal.Z)) continue;
            sides[(on, side)] = sides.TryGetValue((on, side), out var had) ? Vector3.Lerp(had, sideLocal, 0.15f) : sideLocal;
        }
        // The skin near the middle line between them: its front and back at the breasts' height, the shaft between,
        // halfway; and how far down that goes, the cleavage's bottom. Taken a little in from the extremes.
        skinFwd.Clear();
        skinUp.Clear();
        foreach (var p in skin)
        {
            var d = p.Model - middle;
            if (MathF.Abs(Vector3.Dot(d, across)) > 0.018f) continue;
            var up = Vector3.Dot(d, way);
            var fwd = Vector3.Dot(d, ahead);
            // Behind the breast bones: the chest itself.
            if (fwd < 0.01f) continue;
            skinUp.Add(up);
            if (MathF.Abs(up) <= 0.04f) skinFwd.Add(fwd);
        }
        if (skinFwd.Count < 6 || skinUp.Count < 6) return;
        skinFwd.Sort();
        skinUp.Sort();
        float front = skinFwd[(int)(skinFwd.Count * 0.8f)], back = skinFwd[(int)(skinFwd.Count * 0.2f)];
        var depth = (front + back) * 0.5f;
        var bottom = MathF.Max(MathF.Min(skinUp[(int)(skinUp.Count * 0.1f)], 0f), -0.15f) + 0.01f;
        // Kept from the chest bone (the breasts' own bones go up and down with the hands), and averaged over the strokes.
        var local = Vector3.Transform(middle + ahead * depth + way * bottom - chestAt, Quaternion.Inverse(chestTurn));
        if (!float.IsFinite(local.X + local.Y + local.Z)) return;
        var read = cleavageRead.TryGetValue(on, out var n) ? n + 1 : 1;
        if (cleavageRead.Count > 32) cleavageRead.Clear();
        cleavageRead[on] = read;
        BodySpots.CleavageFromSkin[on] = BodySpots.CleavageFromSkin.TryGetValue(on, out var was) && read > 1 ? Vector3.Lerp(was, local, MathF.Max(1f / read, 0.03f)) : local;
    }

    /// A slight bob of the torso with each stroke, about the body's left-right line, the neck nodding along.
    private static void TorsoBob(Body body, float w, float strokeNow, float bob)
    {
        if (!body.Read("j_sebo_a", out var aAt, out _) || !body.Read("j_sako_l", out var shoulderL, out _) ||
            !body.Read("j_sako_r", out var shoulderR, out _)) return;
        var across = Bones.SafeNormal(shoulderL - shoulderR, Vector3.UnitX);
        var s = strokeNow * w * bob * MathF.PI / 180f;
        Bones.RotateSubtree(body.Pose, body.Subtree(body.Index("j_sebo_a")), aAt, Quaternion.CreateFromAxisAngle(across, s * TitsTorsoLow));
        if (body.Read("j_sebo_b", out var bAt, out _))
            Bones.RotateSubtree(body.Pose, body.Subtree(body.Index("j_sebo_b")), bAt, Quaternion.CreateFromAxisAngle(across, s * TitsTorsoHigh));
        if (body.Read("j_kubi", out var neckAt, out _))
            Bones.RotateSubtree(body.Pose, body.Subtree(body.Index("j_kubi")), neckAt, Quaternion.CreateFromAxisAngle(across, s * TitsNod));
    }

    /// The arms and hands as S&amp;G's pose has them against the chest; the breasts pushed up and down the cleavage with each
    /// stroke (mirrored: the right one the other way), pressed in toward each other, and each palm put on the outside of
    /// its breast and turned onto it.
    private void Arms(Body body, float w, Run run, bool mirror)
    {
        foreach (var (bone, against, turn) in TitsPose.Pose)
        {
            if (bone is "j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_kubi" or "j_kao") continue;
            int b = body.Index(bone), a = body.Index(against);
            if (b < 0 || a < 0 || !body.Read(a, out _, out var againstTurn) || !body.Read(b, out var at, out var now)) continue;
            var by = Quaternion.Normalize(Quaternion.Normalize(againstTurn * turn) * Quaternion.Inverse(now));
            if (!float.IsFinite(by.W)) continue;
            Bones.RotateSubtree(body.Pose, body.Subtree(b), at, Quaternion.Slerp(Quaternion.Identity, by, w));
        }
        if (!body.Read("j_sebo_c", out _, out var chestTurn)) return;
        var way = Bones.SafeNormal(Vector3.Transform(BodySpots.TitsSpotWay, chestTurn), Vector3.UnitY);
        for (var side = 0; side < 2; side++)
        {
            // Mirrored: the right one up as the left goes down; held at the end, both together still.
            var strokeNow = side == 1 && mirror ? 2f * run.Hold - run.Stroke : run.Stroke;
            var shift = way * (run.Reach / body.Size * -strokeNow * w);
            // Model X is the body's left: each pressed in toward the other, more when held.
            shift.X += (side == 0 ? -1f : 1f) * (0.012f + 0.014f * run.Hold) * w;
            if (!float.IsFinite(shift.X + shift.Y + shift.Z)) continue;
            var i = body.Index(side == 0 ? "j_mune_l" : "j_mune_r");
            if (i >= 0) Bones.MoveSubtree(body.Pose, body.Subtree(i), shift);
        }
        if (!BodySpots.Breasts(body, out var left, out var right, out var size)) return;
        var middle = (left + right) * 0.5f;
        for (var side = 0; side < 2; side++)
        {
            var centre = side == 0 ? left : right;
            var outward = Bones.SafeNormal(centre - middle, side == 0 ? Vector3.UnitX : -Vector3.UnitX);
            var palmAt = centre + outward * (size * 0.55f);
            // On the skin as it's drawn, where that's known: the breast's bone as it is now, and out to its side from there.
            if (sides.TryGetValue((body.Actor, side), out var onSkin) && body.Read(side == 0 ? "j_mune_l" : "j_mune_r", out var boneNow, out _))
            {
                palmAt = boneNow + Vector3.Transform(onSkin, chestTurn);
                outward = Bones.SafeNormal(palmAt - middle, outward);
            }
            if (!DpsHands.PalmNormal(body, side, out _, out _, out var palmNow)) continue;
            BodyIk.ArmBy(body, side, (palmAt - palmNow) * w);
            // The palm turned onto it.
            var hand = body.Index($"j_te_{BodyIk.SideName[side]}");
            if (hand >= 0 && body.Read(hand, out var wrist, out _) && DpsHands.PalmNormal(body, side, out var palm, out _, out _))
                Bones.RotateSubtree(body.Pose, body.Subtree(hand), wrist, Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(palm, -outward), 0.8f * w));
        }
    }

    /// Milking (<see cref="Climax.Milking"/>): the same arms and hands on this body's own breasts, with no shaft between
    /// them; <paramref name="squeeze"/> presses them together.
    internal void MilkPose(Body body, float w, float squeeze) => Arms(body, w, new Run { Hold = squeeze }, false);

    /// The palm's middle (model): between the wrist and the middle finger's knuckle.
    internal static bool Palm(Body body, int side, out Vector3 palm)
    {
        palm = default;
        var s = BodyIk.SideName[side];
        if (!body.Read($"j_te_{s}", out var wrist, out _) || !body.Read($"j_naka_a_{s}", out var knuckle, out _)) return false;
        palm = (wrist + knuckle) * 0.5f;
        return true;
    }
}
