using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using PoseKit.Body.Dps;
using PoseKit.Body.Sounds;

namespace PoseKit.Body.Slaps;

/// <summary>
/// Slaps: with Slap on, the parts of the two bodies that can be slapped show a ring, and a click on one slaps it. The
/// hand on that button's side swings in when it reaches (wound up, swung, the hit as it lands, straight back) and the
/// part jolts on S&amp;G's spring: a push in from the slapper's side, a spin or twist, a dent, the part beside it taking
/// 35%. One event, <c>sl</c>, and the partner's screen runs the same slap. A writer after the jiggle, on top of it.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Interaction.cs (the targets, SlapOne,
/// SlapBoth, RemoteSlapHit), Bodies.cs (the springs on the bones, the chain) and the slap's timing in Hands.cs. Its
/// grabbing and dragging are in Slaps.Grab.cs; Slap is a mode of its own instead of a held key.</remarks>
public sealed unsafe partial class Slaps : IBodyWriter
{
    /// A slap by hand: wound up, swung in; and how much harder it is than one without.
    public const float WindTime = 0.16f, SwingTime = 0.07f, HandBoost = 1.4f;
    private const float WindBack = 0.24f, WindUp = 0.10f;
    private const float ThighLength = 0.356f, BounceScale = 1.5f, Reach = 6f;

    /// A part's ring this frame (the interface).
    private readonly record struct Ring(nint Actor, int Zone, Vector2 Screen, float Pixels);

    /// A part's place on a body, in its model space.
    public readonly record struct Target(Vector3 Centre, Vector3 Outward, Vector3 Spin, Vector3 SlapWay, Vector3 Up, float Size);

    private sealed record Ask(nint By, nint On, int Zone, bool Both, int Hand, Vector3 From, bool Remote);

    private sealed class Swing
    {
        public required Ask Ask;
        public float T;
        public int Frames;
        public readonly bool[] Held = new bool[2];
    }

    private sealed class Parts
    {
        public nint Skeleton;
        public readonly SlapSpring?[] Springs = new SlapSpring?[SlapZones.All.Length];
        public SlapSpring[][]? Links;
        public readonly Dictionary<int, int[]> Carried = [];
    }

    private readonly Configuration config;
    private readonly BodySync sync;
    private readonly DpsState dps;
    private readonly ShaftTouches touches;
    private readonly BodySounds sounds;
    private readonly Func<nint> partnerOf;
    private readonly ConcurrentQueue<Ask> asks = new();
    private readonly List<Swing> swings = [];
    private readonly Dictionary<nint, Parts> bodies = [];
    private readonly Random random = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly ConcurrentDictionary<nint, double> wanted = new();
    private readonly List<Ring> rings = [];
    private readonly List<(Vector2 At, float Pixels, double Time)> flashes = [];
    private volatile nint[] busy = [];
    /// A member's ring or skin was pressed who isn't the picked one: they are picked, so what follows is with them.
    public Action<nint>? Pick { get; set; }
    private readonly PerBody<bool> watchedOff;
    private double soundsFrom;
    private int soundsIn;

    /// Slap is on: the rings show and a click on one slaps.
    public bool On { get; private set; }

    /// A slap landed (the bone thread): who was slapped, by whom, how hard (0 to about 1.4). For the player's own toy.
    public event Action<nint, nint, float>? Landed;

    public Slaps(Configuration config, BodySync sync, DpsState dps, ShaftTouches touches, BodySounds sounds, DpsHands hands, Func<nint> partnerOf)
    {
        this.config = config;
        this.sync = sync;
        this.dps = dps;
        this.touches = touches;
        this.sounds = sounds;
        this.partnerOf = partnerOf;
        hands.SlapHelp = HandFor;
        hands.SlapFingers = FingersFor;
        hands.Slappers = list =>
        {
            foreach (var s in swings)
                if (s.Ask.Hand >= 0 && !list.Contains(s.Ask.By)) list.Add(s.Ask.By);
            GrabOwners(list);
        };
        hands.SlapHeld = (by, side, held) =>
        {
            foreach (var s in swings)
                if (s.Ask.By == by && Uses(s.Ask, side)) s.Held[side] = held;
        };
        ListenGrabs();
        watchedOff = sync.AddProfileKey("sa", () => config.SlapMe ? null : "0", value => value == "0");
        // A watched body's slap (seen-by-others): on themselves or on the one they are with, never on anyone else.
        sync.OnWatched("sl", (from, to, args) =>
        {
            if (args.Length < 4 || !config.SlapsOn || !DpsState.Alive(from)) return;
            if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var zone) || zone < 0 || zone >= SlapZones.All.Length) return;
            if (!int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hand)) return;
            var on = args[0] == "0" ? from : to;
            if (on == 0 || !sync.IsSeen(on) || !DpsState.Alive(on) || (on != from && watchedOff[on])) return;
            // On this player, by a member they haven't picked: their own setting holds against every member.
            if (on != from && on == (Plugin.ObjectTable.LocalPlayer?.Address ?? 0) && !config.SlapMe) return;
            var at = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)from)->Position;
            Enqueue(new Ask(from, on, zone, args[2] == "1", Math.Clamp(hand, -1, 1), new Vector3(at.X, at.Y + 1.2f, at.Z), true));
        });
        sync.OnEvent("sl", args =>
        {
            // who (0 the sender's own body, 1 this player's), zone, both, hand
            if (args.Length < 4 || !config.SlapsOn) return;
            var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
            var partner = partnerOf();
            if (me == 0 || partner == 0 || !DpsState.Alive(partner)) return;
            if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var zone) || zone < 0 || zone >= SlapZones.All.Length) return;
            if (!int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hand)) return;
            var on = args[0] == "0" ? partner : me;
            if (on == me && !config.SlapMe) return;
            var from = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)partner)->Position;
            Enqueue(new Ask(partner, on, zone, args[2] == "1", Math.Clamp(hand, -1, 1), new Vector3(from.X, from.Y + 1.2f, from.Z), true));
        });
    }

    /// Slap on or off, said in chat (the round menu, the quick key, <c>/posekit slap</c>).
    public void Toggle()
    {
        if (!config.SlapsOn)
        {
            Plugin.ChatGui.Print("[PoseKit] Slaps are off: Settings > Body > Hands and mouth > Slaps.");
            return;
        }
        On = !On;
        if (!On) LetGoAll();
        Plugin.ChatGui.Print(On
            ? "[PoseKit] Slap on: click a ring to slap it, hold and drag to grab it, hold on bare skin to rest a hand there. Left click is your left hand, right click your right, Shift both sides, Ctrl as you let go keeps the hand there. Esc ends it."
            : "[PoseKit] Slap off.");
    }

    private void Enqueue(Ask ask)
    {
        if (asks.Count >= 32) return;
        var until = clock.Elapsed.TotalSeconds + 1.5;
        wanted[ask.On] = until;
        wanted[ask.By] = until;
        asks.Enqueue(ask);
    }

    /// Framework thread: the bodies a slap is on, or still wobbling from one, kept wanted.
    public void Tick(BodyPipeline pipeline)
    {
        var now = clock.Elapsed.TotalSeconds;
        foreach (var (actor, until) in wanted)
        {
            if (now > until || !DpsState.Alive(actor)) wanted.TryRemove(actor, out _);
            else pipeline.Want(actor);
        }
        foreach (var actor in busy)
            if (DpsState.Alive(actor)) pipeline.Want(actor);
    }

    // ---------------------------------------------------------------- where the parts are

    /// A part's place on a body as posed now (S&amp;G's AddTargets), or false when the body has no such part.
    public static bool Place(Body body, int zone, out Target target)
    {
        target = default;
        if (!body.Read("j_kosi", out var pelvis, out _) || !body.Read("j_sebo_a", out var waist, out _) || !body.Read("j_sebo_b", out var chest, out _)
            || !body.Read("j_sebo_c", out var upperChest, out _) || !body.Read("j_asi_a_l", out var hipL, out _) || !body.Read("j_asi_a_r", out var hipR, out _)
            || !body.Read("j_asi_b_l", out var kneeL, out _) || !body.Read("j_asi_b_r", out var kneeR, out _)) return false;
        // How big the character is, from the length of the thigh (the pose doesn't change it).
        var size = Math.Clamp((Vector3.Distance(hipL, kneeL) + Vector3.Distance(hipR, kneeR)) / 2 / ThighLength * body.RootScale.Y, 0.3f, 3f);
        // The body's own directions, so a part stays on the right side however it's posed.
        var up = Bones.SafeNormal(upperChest - pelvis, Vector3.UnitY);
        var left = Bones.SafeNormal(hipL - hipR, Vector3.UnitX);
        var forward = Bones.SafeNormal(Vector3.Cross(left, up), Vector3.UnitZ);
        var chestUp = Bones.SafeNormal(upperChest - chest, up);
        var chestForward = forward;
        if (body.Read("j_mune_l", out var muneL, out _) && body.Read("j_mune_r", out var muneR, out _))
            chestForward = Bones.SafeNormal(Vector3.Cross(Bones.SafeNormal(muneL - muneR, left), chestUp), forward);
        var def = SlapZones.All[zone];
        if (def.Chains != null)
        {
            // Near the tip of the first chain the skeleton has (the erect one, else the soft one).
            foreach (var chain in def.Chains)
            {
                if (!body.Read(chain[0], out var chainBase, out _) || !body.Read(chain[^1], out var chainTip, out _)) continue;
                var along = Bones.SafeNormal(chainTip - chainBase, forward);
                target = new Target(Vector3.Lerp(chainBase, chainTip, 0.85f), along, along, Vector3.Zero, up, size);
                return true;
            }
            return false;
        }
        Vector3 centre, outward, spin, slapWay = Vector3.Zero;
        switch (def.Kind)
        {
            case SlapKind.Butt:
                if (!body.Read(def.Bone, out var cheek, out _)) return false;
                outward = -forward;
                centre = cheek + outward * 0.06f * size - up * 0.01f * size;
                spin = outward;
                // From the outside of the cheek in: into the body and toward the middle.
                slapWay = Bones.SafeNormal(-outward + (SlapZones.SideOf(zone) == 0 ? -left : left) * 0.6f, -outward);
                break;
            case SlapKind.Breasts:
                if (!body.Read(def.Bone, out var breast, out _)) return false;
                outward = chestForward;
                centre = breast + outward * 0.08f * size - chestUp * 0.01f * size;
                spin = outward;
                break;
            case SlapKind.Balls:
                if (!body.Read(def.Bone, out var ball, out _)) return false;
                outward = Bones.SafeNormal(forward - up, forward);
                centre = ball + outward * 0.025f * size - up * 0.015f * size;
                spin = up;
                break;
            case SlapKind.Belly:
                outward = forward;
                centre = waist + forward * 0.11f * size - up * 0.03f * size;
                spin = up;
                break;
            default:
                var leftSide = SlapZones.SideOf(zone) == 0;
                var hip = leftSide ? hipL : hipR;
                var knee = leftSide ? kneeL : kneeR;
                outward = forward;
                centre = Vector3.Lerp(hip, knee, 0.35f) + forward * 0.06f * size;
                spin = Bones.SafeNormal(knee - hip, -up);
                break;
        }
        target = new Target(centre, outward, spin, slapWay, up, size);
        return true;
    }

    /// Whether a body has that part to slap: a penis and balls only where one shows.
    private bool Has(nint actor, int zone) => SlapZones.All[zone].Kind switch
    {
        SlapKind.Penis or SlapKind.Balls => HasPenis?.Invoke(actor) ?? false,
        _ => true,
    };

    /// Whether a penis shows on someone (the registry's reading).
    public Func<nint, bool>? HasPenis { get; set; }
    /// The rest of the body in a slap: the slapper's swing and the slapped one's give.
    public Dps.BodyMotion? Motion { get; set; }

    // ---------------------------------------------------------------- the bone thread

    private static bool Uses(Ask ask, int side) => ask.Hand >= 0 && (ask.Both || ask.Hand == side);

    /// For the hands: the slap this hand of someone is swinging at now, where on whom and how far through.
    private (nint On, Vector3 Local, Vector3 Normal, bool Quick, float Cup, bool Breast)? HandFor(nint by, int side)
    {
        foreach (var s in swings)
        {
            if (s.Ask.By != by || !Uses(s.Ask, side) || frameNow?.BodyOf(s.Ask.On) is not { } on) continue;
            var zone = s.Ask.Both && side != s.Ask.Hand && SlapZones.Partner(s.Ask.Zone) is var other and >= 0 ? other : s.Ask.Zone;
            if (!Place(on, zone, out var t)) continue;
            // An open palm against it: a chain's own way runs along it, so the palm comes from where the slap does.
            var normal = SlapZones.All[zone].Chains != null ? ShaftSide(on, t, by, side) : t.Outward;
            // Wound up (the palm back off the spot, and up), then swung in hard to just inside it.
            var swing = Math.Clamp((s.T - WindTime) / SwingTime, 0f, 1f);
            var back = normal * WindBack + t.Up * WindUp;
            return (s.Ask.On, t.Centre + Vector3.Lerp(back, -normal * 0.02f, swing * swing) * t.Size, normal, true, 0f, false);
        }
        return GrabHand(by, side);
    }

    private BodyFrame? frameNow;

    public void Write(BodyFrame frame)
    {
        frameNow = frame;
        var dt = Math.Clamp(frame.Dt, 0f, 0.05f);
        while (asks.TryDequeue(out var ask))
        {
            if (swings.Count >= 8 || !DpsState.Alive(ask.On) || !DpsState.Alive(ask.By)) continue;
            if (ask.Hand >= 0 && (!config.SlapHands || !Reaches(frame, ask))) ask = ask with { Hand = -1 };
            swings.Add(new Swing { Ask = ask });
            if (ask.Hand >= 0) Motion?.Swung(ask.By, ask.Both ? -1 : ask.Hand);
        }
        for (var i = swings.Count - 1; i >= 0; i--)
        {
            var s = swings[i];
            var on = DpsState.Alive(s.Ask.On) && DpsState.Alive(s.Ask.By) ? frame.BodyOf(s.Ask.On) : null;
            if (on == null)
            {
                // Not posed this frame: only its time goes on, and a slap that's over by then is over.
                s.T += dt;
                if (s.T > 0.6f) swings.RemoveAt(i);
                continue;
            }
            var byHand = s.Ask.Hand >= 0;
            // The hand wasn't free after all (busy with something else): the slap lands without it.
            if (byHand && s.Frames >= 2 && !s.Held[0] && !s.Held[1]) byHand = false;
            s.T += dt;
            s.Frames++;
            if (byHand && s.T < WindTime + SwingTime) continue;
            Hit(on, s.Ask, byHand ? HandBoost : 1f);
            swings.RemoveAt(i);
        }

        StepGrabs(frame);
        List<nint>? gone = null;
        foreach (var (actor, parts) in bodies)
        {
            var body = DpsState.Alive(actor) ? frame.BodyOf(actor) : null;
            if (body == null || !Apply(body, parts, dt)) (gone ??= []).Add(actor);
        }
        if (gone != null)
            foreach (var actor in gone) bodies.Remove(actor);
        if (bodies.Count > 0 || swings.Count > 0 || busy.Length > 0 || AnyGrab || Motion is { Moving: true })
        {
            var list = new List<nint>(bodies.Keys);
            GrabBodies(list);
            // Posed until the swing has settled and the slapped one stands still again.
            Motion?.Bodies(list);
            foreach (var s in swings)
            {
                list.Add(s.Ask.On);
                list.Add(s.Ask.By);
            }
            busy = list.ToArray();
        }
    }

    /// Within the arm's reach of the spot: shoulder to part no further than the arm and a hand.
    private static bool Reaches(BodyFrame frame, Ask ask)
    {
        if (frame.BodyOf(ask.On) is not { } on || frame.BodyOf(ask.By) is not { } by || !Place(on, ask.Zone, out var t)) return false;
        var spot = on.ToWorld(t.Centre);
        for (var side = 0; side < 2; side++)
        {
            if (!Uses(ask, side)) continue;
            var s = side == 0 ? "l" : "r";
            if (!by.Read($"j_ude_a_{s}", out var shoulder, out _) || !by.Read($"j_ude_b_{s}", out var elbow, out _) || !by.Read($"j_te_{s}", out var wrist, out _)) return false;
            var arm = (Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist)) * by.Size + 0.08f * by.Size;
            if (Vector3.Distance(by.ToWorld(shoulder), spot) > arm) return false;
        }
        return true;
    }

    /// A slap on the penis comes from the side (S&amp;G's SlapShaftSide): the palm flat against the shaft, across it and
    /// level, from the side the slapping hand is on.
    private Vector3 ShaftSide(Body on, Target t, nint by, int side)
    {
        var across = Bones.SafeNormal(Vector3.Cross(t.Outward, t.Up), Vector3.UnitX);
        across = Bones.SafeNormal(across - t.Outward * Vector3.Dot(across, t.Outward), across);
        if (frameNow?.BodyOf(by) is not { } slapper) return across;
        var hand = slapper.RootAt + Vector3.Transform(-Vector3.UnitX, slapper.RootTurn) * (side == 1 ? 0.25f : -0.25f);
        return Vector3.Dot(across, on.ToModel(hand) - t.Centre) < 0 ? -across : across;
    }

    /// The fingers of a hand slapping a penis lie along the shaft, not stood up across it (the slapped body's model
    /// space; zero: the way the arm reaches).
    private Vector3 FingersFor(nint by, int side)
    {
        foreach (var s in swings)
        {
            if (s.Ask.By != by || !Uses(s.Ask, side) || frameNow?.BodyOf(s.Ask.On) is not { } on) continue;
            if (SlapZones.All[s.Ask.Zone].Chains == null || !Place(on, s.Ask.Zone, out var t)) return Vector3.Zero;
            return t.Outward;
        }
        return Vector3.Zero;
    }

    /// Which way a slap pushes (the slapped body's model space): the part's own way, else away from where it comes from.
    private static Vector3 Into(Body on, Target t, Ask ask)
    {
        if (t.SlapWay != Vector3.Zero) return t.SlapWay;
        return Bones.SafeNormal(on.DirToModel(on.ToWorld(t.Centre) - ask.From), -t.Outward);
    }

    private void Hit(Body on, Ask ask, float boost)
    {
        if (!Place(on, ask.Zone, out var t)) return;
        var strength = Math.Clamp(config.SlapStrength, 0.1f, 1.5f) * 2f * boost;
        var partner = SlapZones.Partner(ask.Zone);
        One(on, ask, ask.Zone, t, Into(on, t, ask), strength);
        if (partner >= 0 && Place(on, partner, out var beside))
        {
            // Both at once: each its own way in, full strength. One alone: the one beside it feels 35% of it.
            if (ask.Both) One(on, ask, partner, beside, Into(on, beside, ask), strength);
            else One(on, ask, partner, beside, t.SlapWay != Vector3.Zero ? -t.Outward : Into(on, t, ask), strength * 0.35f);
        }
        // The whole body gives with it (BodyMotion): below the waist when the part sits under the hips' bone.
        Motion?.Struck(ask.On, Into(on, t, ask), !on.Read("j_kosi", out var hips, out _) || t.Centre.Y < hips.Y + 0.05f, strength * 0.5f);
        var at = on.ToWorld(t.Centre);
        var now = clock.Elapsed.TotalSeconds;
        var heard = true;
        if (ask.Remote)
        {
            // Their slaps: a few sounds a second at most, however many come.
            if (now - soundsFrom > 1)
            {
                soundsFrom = now;
                soundsIn = 0;
            }
            heard = ++soundsIn <= 5;
        }
        if (heard) sounds.Play(BodySound.Slap, at, 0.9f * Math.Clamp(config.SlapVolume, 0f, 2f), BodySounds.HeardWithin(config.SlapFar, 16f), echo: config.RoomEcho);
        Landed?.Invoke(ask.On, ask.By, Math.Clamp(config.SlapStrength, 0.1f, 1.5f) * boost);
    }

    private void One(Body on, Ask ask, int zone, Target t, Vector3 into, float strength)
    {
        var def = SlapZones.All[zone];
        // A shaft a DPS or a hand has is theirs: the slap sounds, the shaft stays.
        if (def.Kind == SlapKind.Penis && ShaftTaken(on.Actor)) return;
        if (!bodies.TryGetValue(on.Actor, out var parts))
        {
            if (bodies.Count > 8) return;
            bodies[on.Actor] = parts = new Parts();
        }
        var spring = parts.Springs[zone] ??= new SlapSpring(def);
        if (def.Chains != null) (spring.BendDir, spring.BendUp) = (t.Outward, t.Up);
        spring.Slap(into, t.Outward, t.Spin, t.Size, strength, random);
    }

    private bool ShaftTaken(nint actor)
    {
        foreach (var link in dps.Links)
            if (link.Giver == actor) return true;
        foreach (var touch in touches.Now)
            if (touch.Giver == actor) return true;
        return false;
    }

    /// The springs moved on and put on the bones, on top of what the jiggle left. False once all have settled.
    private bool Apply(Body body, Parts parts, float dt)
    {
        var pose = body.Pose;
        if (pose == null || pose->Skeleton == null) return true;
        if (parts.Skeleton != (nint)pose->Skeleton)
        {
            parts.Skeleton = (nint)pose->Skeleton;
            parts.Carried.Clear();
        }
        var count = Math.Min(pose->Skeleton->Bones.Length, pose->ModelPose.Length);
        var softness = BounceScale;
        var any = false;
        for (var z = 0; z < parts.Springs.Length; z++)
        {
            if (parts.Springs[z] is not { } spring) continue;
            var def = spring.Zone;
            if (dt > 0) spring.Step(dt, softness);
            if (def.Chains != null)
            {
                if (ShaftTaken(body.Actor) || !Chain(body, parts, spring, dt, softness, count))
                {
                    parts.Springs[z] = null;
                    parts.Links = null;
                }
                else any = true;
                continue;
            }
            var index = body.Index(def.Bone);
            if (index < 0 || index >= count || spring.Resting)
            {
                parts.Springs[z] = null;
                continue;
            }
            any = true;
            var bone = Bones.At(pose, index);
            if (bone == null) continue;
            var turn = spring.Rotation;
            var grow = 1 + spring.Bulge;
            var pivot = Bones.Translation(*bone);
            *bone = Moved(*bone, pivot, pivot + spring.Offset, turn, grow);
            // The bones hanging off it go along, turning round the same point.
            foreach (var c in CarriedOf(body, parts, z, index, count))
            {
                var child = Bones.At(pose, c);
                if (child != null) *child = Moved(*child, pivot, pivot + spring.Offset, turn, grow);
            }
        }
        return any;
    }

    private static hkQsTransformf Moved(hkQsTransformf start, Vector3 pivot, Vector3 movedPivot, Quaternion turn, float grow)
    {
        var at = movedPivot + Vector3.Transform((Bones.Translation(start) - pivot) * grow, turn);
        var result = Bones.Make(at, Quaternion.Normalize(turn * Bones.Rotation(start)), Bones.Scale(start) * grow);
        return float.IsFinite(at.X + at.Y + at.Z + result.Rotation.W) ? result : start;
    }

    /// The bones that go with a part's bone: its listed soft bones, and for a breast any bone named for it (a modded top's
    /// own breast bones) and everything hanging under all of those. Worked out once a skeleton.
    private static int[] CarriedOf(Body body, Parts parts, int zone, int own, int count)
    {
        if (parts.Carried.TryGetValue(zone, out var cached)) return cached;
        var def = SlapZones.All[zone];
        var list = new List<int>();
        foreach (var name in def.Carry)
        {
            var i = body.Index(name);
            if (i >= 0 && i < count && i != own && !list.Contains(i)) list.Add(i);
        }
        if (def.Kind != SlapKind.Breasts) return parts.Carried[zone] = list.ToArray();
        var bones = body.Pose->Skeleton->Bones;
        for (var i = 0; i < count; i++)
        {
            if (i == own || list.Contains(i) || bones[i].Name.String is not { } name) continue;
            if (name.Length > def.Bone.Length && name.EndsWith("_" + def.Bone, StringComparison.Ordinal))
            {
                list.Add(i);
                continue;
            }
            foreach (var carried in def.Carry)
                if (name.Length > carried.Length && name.EndsWith("_" + carried, StringComparison.Ordinal))
                {
                    list.Add(i);
                    break;
                }
        }
        var parents = body.Pose->Skeleton->ParentIndices;
        var inTree = new HashSet<int>(list) { own };
        for (var i = 0; i < Math.Min(parents.Length, count); i++)
            if (i != own && !inTree.Contains(i) && parents[i] >= 0 && inTree.Contains(parents[i]))
            {
                inTree.Add(i);
                list.Add(i);
            }
        list.Sort();
        return parts.Carried[zone] = list.ToArray();
    }

    /// The penis: each link on its own spring after its share of the whole bend, the ones further out slower, so the
    /// tip trails the base; posed from the base out. False once it has all settled.
    private static bool Chain(Body body, Parts parts, SlapSpring driver, float dt, float softness, int count)
    {
        var chains = driver.Zone.Chains!;
        var links = parts.Links ??= Array.ConvertAll(chains, chain =>
        {
            var springs = new SlapSpring[chain.Length];
            for (var i = 0; i < chain.Length; i++)
            {
                var along = chain.Length > 1 ? (float)i / (chain.Length - 1) : 0;
                springs[i] = new SlapSpring(driver.Zone with { Frequency = driver.Zone.Frequency * (1.15f - 0.6f * along), Damping = 0.16f });
            }
            return springs;
        });
        // Never past its limits; hitting one takes the speed out of that way.
        if (SlapSpring.ClampBend(ref driver.Turn, driver.BendDir, driver.BendUp)) driver.Spin *= 0.3f;
        var moving = !driver.Resting;
        var pose = body.Pose;
        for (var c = 0; c < chains.Length; c++)
        {
            var names = chains[c];
            var springs = links[c];
            var share = 1f / names.Length;
            foreach (var link in springs)
            {
                link.TurnTarget = driver.Turn * share;
                if (dt > 0) link.Step(dt, softness);
                if (!link.Resting) moving = true;
            }
            var turnBefore = Quaternion.Identity;
            Vector3 startBefore = default, placedBefore = default;
            for (var i = 0; i < names.Length; i++)
            {
                var index = body.Index(names[i]);
                if (index < 0 || index >= count) break;
                var bone = Bones.At(pose, index);
                if (bone == null) break;
                var start = *bone;
                var startAt = Bones.Translation(start);
                var placed = i == 0 ? startAt : placedBefore + Vector3.Transform(startAt - startBefore, turnBefore);
                var turn = Quaternion.Normalize(turnBefore * springs[i].Rotation);
                if (float.IsFinite(placed.X + placed.Y + placed.Z + turn.W))
                    *bone = Bones.Make(placed, Quaternion.Normalize(turn * Bones.Rotation(start)), Bones.Scale(start));
                turnBefore = turn;
                startBefore = startAt;
                placedBefore = placed;
            }
        }
        return moving;
    }

    // ---------------------------------------------------------------- the interface

    /// The rings and the click, while Slap is on. Through <c>Plugin.DrawInterface</c>.
    public void Draw()
    {
        var draw = ImGui.GetBackgroundDrawList();
        var now = clock.Elapsed.TotalSeconds;
        for (var i = flashes.Count - 1; i >= 0; i--)
        {
            var (at, pixels, time) = flashes[i];
            var age = (float)(now - time) / 0.3f;
            if (age >= 1)
            {
                flashes.RemoveAt(i);
                continue;
            }
            // Not landed yet: the hand is still on its way.
            if (age < 0) continue;
            draw.AddCircle(at, pixels * (1 + age), ImGui.GetColorU32(new Vector4(1f, 0.85f, 0.4f, 1 - age)), 32, 3f);
        }
        if (!On) return;
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (me == 0 || !config.SlapsOn || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            if (On && me != 0) Plugin.ChatGui.Print("[PoseKit] Slap off.");
            On = false;
            LetGoAll();
            return;
        }
        if (!DpsState.CameraPosition(out var camera)) return;
        rings.Clear();
        var partner = partnerOf();
        AddRings(me, camera);
        // Every member who lets themselves be slapped, and whoever of this screen's own is picked.
        foreach (var member in sync.MemberActors)
            if (member != me && DpsState.Alive(member) && !watchedOff[member]) AddRings(member, camera);
        if (partner != 0 && partner != me && !sync.IsMember(partner) && DpsState.Alive(partner)) AddRings(partner, camera);
        DrawGrab(draw, me, partner != me && !watchedOff[partner] ? partner : 0, camera, now);
    }

    /// A short click on a ring: the slap, on both screens.
    private void SlapClicked(Ring ring, int button, bool both, nint me, nint partner, Vector3 camera, double now)
    {
        Enqueue(new Ask(me, ring.Actor, ring.Zone, both, button, camera, false));
        flashes.Add((ring.Screen, ring.Pixels, now + (config.SlapHands ? WindTime + SwingTime : 0)));
        if (partner != 0 || ring.Actor != me)
            sync.SendEvent("sl", ring.Actor == me ? "0" : "1", ring.Zone.ToString(CultureInfo.InvariantCulture), both ? "1" : "0",
                button.ToString(CultureInfo.InvariantCulture));
    }

    private void AddRings(nint actor, Vector3 camera)
    {
        if (BodyRegistry.DrawnLalafell(actor) || Body.ForReading(actor) is not { } body) return;
        for (var z = 0; z < SlapZones.All.Length; z++)
        {
            if (!Has(actor, z) || !Place(body, z, out var t)) continue;
            var world = body.ToWorld(t.Centre);
            if (Vector3.Distance(camera, world) > Reach * MathF.Max(0.6f, t.Size) || !Plugin.GameGui.WorldToScreen(world, out var screen)) continue;
            // Its size on screen: its radius, side-on to the camera.
            var view = Bones.SafeNormal(world - camera, Vector3.UnitZ);
            var side = Bones.SafeNormal(Vector3.Cross(view, Vector3.UnitY), Vector3.UnitX);
            if (!Plugin.GameGui.WorldToScreen(world + side * SlapZones.All[z].Radius * t.Size, out var edge)) continue;
            rings.Add(new Ring(actor, z, screen, Math.Clamp(Vector2.Distance(screen, edge), 6f, 400f)));
        }
    }
}
