using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Slaps;

// Grabbing, with Slap on: a press on a ring held longer than a click, or dragged, takes the part. It is squashed a
// little, follows the mouse flat to the camera as far as its limits let it, and springs back when let go; the hand on
// that button's side goes to it when it reaches. Shift takes the part beside it too, moved the mirror way. A press held
// on bare skin rests that hand there, and it slides along under the mouse. Ctrl held as the button is let go keeps the
// hand where it is (S&G's hand lock); a click with that button, or Slap turned off, lets go.
// Adapted from Slappy & Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Interaction.cs (the press, Drag, DragOne, Release,
// the sliding touch) and Physics.cs (GrabRules), numbers kept. Left out: ears, tails and hair, the hand's preview, walking
// over to someone out of reach, the wheel's elbow turn, a hand on the world.
// Events: `gr <0 my body|1 yours> <hand> <zone|-1> <both> <x> <y> <z>` (a part: the pull; skin: the spot at rest), at
// most four a second and again every two seconds while held; `gx <hand>` lets go.
public sealed unsafe partial class Slaps
{
    /// A press shorter than this is a slap, longer is a grab (S&amp;G's ClickTime); and how far a held spot may get past
    /// the arm's length before the hand lets go (its LetGoPast, 30%).
    public const float ClickTime = 0.18f, LetGoPast = 0.30f;
    private const double SlideEvery = 0.08, SendEvery = 0.25, SendAgain = 2.0, RemoteGone = 6.0, PickEvery = 0.05;

    /// One thing a hand has: a part pulled (Zone) or a spot on the skin it rests on (Rest, in the rest pose).
    private sealed class Grab
    {
        public nint By, On;
        public int Hand, Zone = -1;
        public bool Both, Remote;
        /// A watched body's (seen-by-others): held for as long as their state says so, not by a line coming again.
        public bool Lasting;
        /// A part: where it's dragged to from where it was taken (the held body's model space).
        public Vector3 Pull;
        /// Skin: the spot in the rest pose, and its point in this screen's skin once found.
        public Vector3 Rest;
        public int Vertex = -1;
        public SkinCloud? Cloud;
        public double SeenAt;
    }

    private sealed class Press
    {
        public nint Actor;
        public int Zone = -1, Vertex = -1, Button;
        public Vector3 Rest, CentreWorld;
        public Vector2 StartMouse, Screen;
        public float Pixels;
        public double Start, SlidAt;
        public bool Both, Grabbing;
        public Grab? Grab;
    }

    private readonly object grabGate = new();
    // By whose hand: 0 and 1 this player's, 2 and 3 the partner's, the rest watched bodies' (seen-by-others).
    private readonly Grab?[] grabs = new Grab?[4 + 24];
    private readonly HashSet<(nint, int)> heldNow = [];
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> pickSkin = [];
    private Press? press;
    private (nint Actor, Vector3 Model, Vector3 AtRest, int Vertex, Vector2 Screen)? skinUnder;
    private double pickedAt;
    // What was last told of each hand, and when: a hand kept still is told again only every two seconds.
    private readonly double[] sentAt = new double[2];
    private readonly string[] sentGrab = ["", ""];

    /// The registry, for the skin a hand rests on.
    public BodyRegistry? Registry { get; set; }

    private bool AnyGrab
    {
        get
        {
            lock (grabGate)
                foreach (var g in grabs)
                    if (g != null) return true;
            return false;
        }
    }

    private void GrabBodies(List<nint> list)
    {
        lock (grabGate)
            foreach (var g in grabs)
                if (g != null)
                {
                    list.Add(g.On);
                    list.Add(g.By);
                }
    }

    private void GrabOwners(List<nint> list)
    {
        lock (grabGate)
            foreach (var g in grabs)
                if (g != null && !list.Contains(g.By)) list.Add(g.By);
    }

    private float Strength => Math.Clamp(config.SlapStrength, 0.1f, 1.5f) * 2f;

    // ---------------------------------------------------------------- the partner's side

    private void ListenGrabs()
    {
        sync.OnEvent("gr", args =>
        {
            if (args.Length < 7 || !config.SlapsOn) return;
            var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
            var partner = partnerOf();
            if (me == 0 || partner == 0 || !DpsState.Alive(partner)) return;
            var on = args[0] == "0" ? partner : me;
            if (on == me && !config.SlapMe) return;
            if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hand) || hand is < 0 or > 1) return;
            if (!int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var zone) || zone < -1 || zone >= SlapZones.All.Length) return;
            if (!BodySync.TryNumber(args[4], out var x) || !BodySync.TryNumber(args[5], out var y) || !BodySync.TryNumber(args[6], out var z)) return;
            var v = new Vector3(Math.Clamp(x, -3f, 3f), Math.Clamp(y, -3f, 3f), Math.Clamp(z, -3f, 3f));
            lock (grabGate)
            {
                var g = grabs[2 + hand];
                if (g == null || g.On != on || g.Zone != zone) grabs[2 + hand] = g = new Grab { By = partner, On = on, Hand = hand, Zone = zone, Remote = true };
                g.Both = args[3] == "1";
                if (zone >= 0) g.Pull = v;
                else if (g.Rest != v) (g.Rest, g.Vertex, g.Cloud) = (v, -1, null);
                g.SeenAt = clock.Elapsed.TotalSeconds;
            }
            var until = clock.Elapsed.TotalSeconds + 1.5;
            wanted[on] = until;
            wanted[partner] = until;
        });
        sync.AddSharedState("gr", () =>
        {
            var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
            if (me == 0) return null;
            var parts = new List<string>(2);
            lock (grabGate)
                for (var hand = 0; hand < 2; hand++)
                {
                    if (grabs[hand] is not { } g) continue;
                    var v = g.Zone >= 0 ? g.Pull : g.Rest;
                    parts.Add(string.Join(',', g.On == me ? "0" : "1", hand.ToString(CultureInfo.InvariantCulture), g.Zone.ToString(CultureInfo.InvariantCulture),
                        g.Both ? "1" : "0", BodySync.Number(v.X), BodySync.Number(v.Y), BodySync.Number(v.Z)));
                }
            return parts.Count > 0 ? string.Join('/', parts) : null;
        }, WatchedGrabs);
        sync.OnEvent("gx", args =>
        {
            if (args.Length < 1 || !int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hand) || hand is < 0 or > 1) return;
            lock (grabGate) grabs[2 + hand] = null;
        });
    }

    /// A watched body's held parts and resting hands as their state has them now (null: none); on themselves or on the
    /// one they are with only.
    private void WatchedGrabs(nint who, nint with, string? value)
    {
        var seen = new bool[2];
        if (value != null && config.SlapsOn && DpsState.Alive(who))
            foreach (var part in value.Split('/'))
            {
                var a = part.Split(',');
                if (a.Length < 7) continue;
                var on = a[0] == "0" ? who : with;
                if (on == 0 || !sync.IsSeen(on) || !DpsState.Alive(on) || (on != who && watchedOff[on])) continue;
                if (on != who && on == (Plugin.ObjectTable.LocalPlayer?.Address ?? 0) && !config.SlapMe) continue;
                if (!int.TryParse(a[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hand) || hand is < 0 or > 1) continue;
                if (!int.TryParse(a[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var zone) || zone < -1 || zone >= SlapZones.All.Length) continue;
                if (!BodySync.TryNumber(a[4], out var x) || !BodySync.TryNumber(a[5], out var y) || !BodySync.TryNumber(a[6], out var z)) continue;
                var v = new Vector3(Math.Clamp(x, -3f, 3f), Math.Clamp(y, -3f, 3f), Math.Clamp(z, -3f, 3f));
                lock (grabGate)
                {
                    var slot = -1;
                    for (var i = 4; i < grabs.Length; i++)
                        if (grabs[i] is { } had && had.By == who && had.Hand == hand) slot = i;
                    for (var i = 4; slot < 0 && i < grabs.Length; i++)
                        if (grabs[i] == null) slot = i;
                    if (slot < 0) continue;
                    var g = grabs[slot];
                    if (g == null || g.On != on || g.Zone != zone) grabs[slot] = g = new Grab { By = who, On = on, Hand = hand, Zone = zone, Remote = true, Lasting = true };
                    g.Both = a[3] == "1";
                    if (zone >= 0) g.Pull = v;
                    else if (g.Rest != v) (g.Rest, g.Vertex, g.Cloud) = (v, -1, null);
                    g.SeenAt = clock.Elapsed.TotalSeconds;
                }
                seen[hand] = true;
            }
        lock (grabGate)
            for (var i = 4; i < grabs.Length; i++)
                if (grabs[i] is { } g && g.By == who && !seen[g.Hand]) grabs[i] = null;
    }

    // ---------------------------------------------------------------- the bone thread

    /// Every held part's spring kept where it's dragged, squashed; one no longer held let go, to spring back.
    private void StepGrabs(BodyFrame frame)
    {
        heldNow.Clear();
        var now = clock.Elapsed.TotalSeconds;
        var strength = Strength;
        lock (grabGate)
        {
            for (var i = 0; i < grabs.Length; i++)
            {
                if (grabs[i] is not { } g) continue;
                if (!DpsState.Alive(g.On) || !DpsState.Alive(g.By) || (g.Remote && !g.Lasting && now - g.SeenAt > RemoteGone) || (g.Lasting && !sync.IsSeen(g.By)))
                {
                    grabs[i] = null;
                    continue;
                }
                if (g.Zone < 0 || frame.BodyOf(g.On) is not { } on) continue;
                var other = g.Both ? SlapZones.Partner(g.Zone) : -1;
                for (var k = 0; k < 2; k++)
                {
                    var zone = k == 0 ? g.Zone : other;
                    if (zone < 0 || !Place(on, zone, out var t)) continue;
                    var def = SlapZones.All[zone];
                    if (def.Kind == SlapKind.Penis && ShaftTaken(on.Actor)) continue;
                    if (!bodies.TryGetValue(on.Actor, out var parts))
                    {
                        if (bodies.Count > 8) continue;
                        bodies[on.Actor] = parts = new Parts();
                    }
                    var spring = parts.Springs[zone] ??= new SlapSpring(def);
                    var pull = g.Pull;
                    // The part beside it goes the mirror way: the left pulled left, the right goes right.
                    if (k == 1) pull.X = -pull.X;
                    var (offset, turn) = SlapSpring.GrabTargets(def, pull, t.Outward, t.Spin, t.Size, strength);
                    if (def.Chains != null)
                    {
                        (spring.BendDir, spring.BendUp) = (t.Outward, t.Up);
                        if (def.Kind == SlapKind.Penis) SlapSpring.ClampBend(ref turn, t.Outward, t.Up);
                    }
                    spring.Held = true;
                    spring.BulgeTarget = -SlapZones.GrabOf(def.Kind).Squeeze * strength;
                    (spring.OffsetTarget, spring.TurnTarget) = (offset, turn);
                    heldNow.Add((on.Actor, zone));
                }
            }
        }
        foreach (var (actor, parts) in bodies)
            for (var z = 0; z < parts.Springs.Length; z++)
                if (parts.Springs[z] is { Held: true } spring && !heldNow.Contains((actor, z)))
                {
                    // Let go: it springs back on its own, the pull it had becomes the wobble.
                    spring.Held = false;
                    spring.OffsetTarget = spring.TurnTarget = Vector3.Zero;
                    spring.BulgeTarget = 0;
                }
    }

    /// For the hands: where this hand of someone goes for what it holds, on whom; null when it holds nothing or the spot
    /// is out of the arm's reach (the part is pulled all the same).
    private (nint On, Vector3 Local, Vector3 Normal, bool Quick, float Cup, bool Breast)? GrabHand(nint by, int side)
    {
        if (!config.SlapHands || frameNow is not { } frame) return null;
        Grab? mine = null;
        var second = false;
        lock (grabGate)
            foreach (var g in grabs)
            {
                if (g == null || g.By != by) continue;
                if (g.Hand == side) (mine, second) = (g, false);
                // Both sides of a part: the other hand on the part beside it, unless it holds something of its own.
                else if (mine == null && g.Both && g.Zone >= 0 && SlapZones.Partner(g.Zone) >= 0) (mine, second) = (g, true);
            }
        if (mine == null || frame.BodyOf(mine.On) is not { } on || frame.BodyOf(by) is not { } own) return null;
        Vector3 local, normal;
        var cup = 0f;
        var breast = false;
        if (mine.Zone >= 0)
        {
            var zone = second ? SlapZones.Partner(mine.Zone) : mine.Zone;
            if (!Place(on, zone, out var t)) return null;
            var moved = bodies.TryGetValue(on.Actor, out var parts) && parts.Springs[zone] is { } spring ? spring.Offset : Vector3.Zero;
            (local, normal) = (t.Centre + moved, t.Outward);
            var kind = SlapZones.All[zone].Kind;
            breast = kind == SlapKind.Breasts;
            cup = kind is SlapKind.Breasts or SlapKind.Butt or SlapKind.Balls ? 0.35f : 0.15f;
        }
        else
        {
            if (Registry?.SkinOf(on.Actor) is not { } cloud) return null;
            if (mine.Cloud != cloud || mine.Vertex < 0)
            {
                mine.Vertex = NearestRest(cloud, mine.Rest);
                mine.Cloud = cloud;
            }
            if (mine.Vertex < 0 || mine.Vertex >= cloud.Vertices.Count || !SkinPose.One(on, cloud, cloud.Vertices[mine.Vertex], out local, out normal)) return null;
            if (normal == Vector3.Zero) normal = Bones.SafeNormal(on.DirToModel(own.RootAt - on.ToWorld(local)), Vector3.UnitZ);
        }
        // Within the arm's length and a little past it; further, the hand lets go.
        var s = side == 0 ? "l" : "r";
        if (!own.Read($"j_ude_a_{s}", out var shoulder, out _) || !own.Read($"j_ude_b_{s}", out var elbow, out _) || !own.Read($"j_te_{s}", out var wrist, out _)) return null;
        var arm = (Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist) + 0.08f) * own.Size;
        if (Vector3.Distance(own.ToWorld(shoulder), on.ToWorld(local)) > arm * (1f + LetGoPast)) return null;
        return (mine.On, local, normal, false, cup, breast);
    }

    private static int NearestRest(SkinCloud cloud, Vector3 rest)
    {
        var best = -1;
        var nearest = 0.05f * 0.05f;
        for (var i = 0; i < cloud.Vertices.Count; i++)
        {
            var d = Vector3.DistanceSquared(cloud.Vertices[i].Rest, rest);
            if (d < nearest) (nearest, best) = (d, i);
        }
        return best;
    }

    /// Where this player's hand placed last is (for undressing): on whom, the part's kind when it has a part, and the
    /// spot in that body's model space as it's posed now. The framework or interface thread.
    public (nint On, SlapKind? Kind, Vector3 Spot)? LastHeld()
    {
        Grab? last = null;
        lock (grabGate)
            for (var hand = 0; hand < 2; hand++)
                if (grabs[hand] is { } g && (last == null || g.SeenAt > last.SeenAt)) last = g;
        if (last == null || Body.ForReading(last.On) is not { } body) return null;
        if (last.Zone >= 0) return Place(body, last.Zone, out var t) ? (last.On, SlapZones.All[last.Zone].Kind, t.Centre) : null;
        if (Registry?.SkinOf(last.On) is not { } cloud) return null;
        var vertex = last.Cloud == cloud && last.Vertex >= 0 ? last.Vertex : NearestRest(cloud, last.Rest);
        if (vertex < 0 || vertex >= cloud.Vertices.Count || !SkinPose.One(body, cloud, cloud.Vertices[vertex], out var at, out _)) return null;
        return (last.On, null, at);
    }

    // ---------------------------------------------------------------- the interface

    private void LetGo(int hand, bool tell)
    {
        bool had;
        lock (grabGate)
        {
            had = grabs[hand] != null;
            grabs[hand] = null;
        }
        if (had && tell) sync.SendEvent("gx", hand.ToString(CultureInfo.InvariantCulture));
        sentGrab[hand] = "";
    }

    /// Slap turned off, or the player gone: everything this player holds is let go.
    /// Both hands let go of what they hold, and the one held is told.
    public void LetGoAll()
    {
        press = null;
        LetGo(0, true);
        LetGo(1, true);
    }

    private void DrawGrab(ImDrawListPtr draw, nint me, nint partner, Vector3 camera, double now)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var mouse = ImGui.GetMousePos();
        var io = ImGui.GetIO();

        if (press != null)
        {
            DrawRings(draw, -1, press);
            // The mouse is ours for as long as the button is down, wherever it goes.
            var viewport = ImGuiHelpers.MainViewport;
            Overlay(viewport.Pos, viewport.Size);
            if (!DpsState.Alive(press.Actor)) press = null;
            else if (!ImGui.IsMouseDown(press.Button == 1 ? ImGuiMouseButton.Right : ImGuiMouseButton.Left)) Release(me, partner, camera, now, io.KeyCtrl);
            else
            {
                if (!press.Grabbing && (now - press.Start > ClickTime || Vector2.Distance(mouse, press.StartMouse) > 8 * scale)) Begin(me, now);
                if (press is { Grabbing: true, Grab: { } g })
                {
                    if (g.Zone >= 0) Drag(press, g, mouse);
                    else Slide(press, g, mouse, camera, now);
                    draw.AddLine(press.StartMouse, mouse, 0xFF59D9FF, 2f * scale);
                    Send(me, g, now);
                }
            }
            return;
        }

        // A hand kept on something (Ctrl as it was let go): told again now and then, so the partner's screen keeps it.
        lock (grabGate)
            for (var hand = 0; hand < 2; hand++)
                if (grabs[hand] is { } kept) Send(me, kept, now);

        var over = -1;
        var nearest = float.MaxValue;
        // The mouse over our own unseen window counts as free: that window is there because a ring or skin is under the
        // mouse, and taking it for someone else's dropped it every other frame, so no click on it was ever seen.
        var free = !io.WantCaptureMouse || (overlayFrame == ImGui.GetFrameCount() - 1 && mouse.X >= overlayAt.X && mouse.Y >= overlayAt.Y &&
                                            mouse.X <= overlayAt.X + overlaySize.X && mouse.Y <= overlayAt.Y + overlaySize.Y);
        for (var i = 0; i < rings.Count && free; i++)
        {
            var d = Vector2.Distance(mouse, rings[i].Screen) / rings[i].Pixels;
            if (d <= 1f && d < nearest) (nearest, over) = (d, i);
        }
        DrawRings(draw, over, null);

        // No ring under the mouse: the skin itself, looked for a few times a second.
        if (over < 0 && free && config.SlapHands && Registry != null)
        {
            if (now - pickedAt > PickEvery)
            {
                pickedAt = now;
                skinUnder = null;
                var best = float.MaxValue;
                var who = new List<nint> { me, partner };
                foreach (var member in sync.MemberActors)
                    if (!who.Contains(member) && !watchedOff[member]) who.Add(member);
                foreach (var actor in who)
                {
                    if (actor == 0 || !DpsState.Alive(actor) || BodyRegistry.DrawnLalafell(actor)) continue;
                    Registry.Request(actor);
                    if (Body.ForReading(actor) is not { } body || Vector3.Distance(body.RootAt, camera) > Reach * 2) continue;
                    if (SkinPick.Under(body, Registry, pickSkin, mouse, camera, 12f * scale) is not { } under || under.Depth >= best) continue;
                    if (Registry.SkinOf(actor) is not { } cloud || under.Vertex < 0 || under.Vertex >= cloud.Vertices.Count) continue;
                    if (!Plugin.GameGui.WorldToScreen(body.ToWorld(under.Model), out var at)) continue;
                    best = under.Depth;
                    skinUnder = (actor, under.Model, cloud.Vertices[under.Vertex].Rest, under.Vertex, at);
                }
            }
        }
        else skinUnder = null;
        if (over < 0 && skinUnder == null) return;

        Vector2 centre;
        float pixels;
        if (over >= 0) (centre, pixels) = (rings[over].Screen, rings[over].Pixels);
        else
        {
            (centre, pixels) = (skinUnder!.Value.Screen, 14f * scale);
            draw.AddCircleFilled(centre, 4f * scale, 0xC0FFA6C7);
            centre = mouse;
        }
        // A window just over what's under the mouse: the click on it is ours and not the game's; anywhere else it's
        // the game's as ever.
        var button = Overlay(centre - new Vector2(pixels), new Vector2(pixels * 2));
        if (button < 0) return;
        // A hand that was kept somewhere: this click with its button lets go, and that's all it does.
        bool kept0;
        lock (grabGate) kept0 = grabs[button] != null;
        if (kept0)
        {
            LetGo(button, true);
            return;
        }
        // Touching another member picks them: a slap or a hold is always with the picked one.
        var touched = over >= 0 ? rings[over].Actor : skinUnder!.Value.Actor;
        if (touched != me && touched != partner && sync.IsMember(touched)) Pick?.Invoke(touched);
        if (over >= 0)
        {
            var ring = rings[over];
            press = new Press
            {
                Actor = ring.Actor, Zone = ring.Zone, Button = button, StartMouse = mouse, Start = now, Screen = ring.Screen, Pixels = ring.Pixels,
                Both = io.KeyShift && SlapZones.Partner(ring.Zone) >= 0,
                CentreWorld = Body.ForReading(ring.Actor) is { } body && Place(body, ring.Zone, out var t) ? body.ToWorld(t.Centre) : default,
            };
        }
        else
        {
            var skin = skinUnder!.Value;
            press = new Press { Actor = skin.Actor, Vertex = skin.Vertex, Rest = skin.AtRest, Button = button, StartMouse = mouse, Start = now };
        }
    }

    private void DrawRings(ImDrawListPtr draw, int over, Press? pressed)
    {
        var scale = ImGuiHelpers.GlobalScale;
        for (var i = 0; i < rings.Count; i++)
        {
            var active = pressed != null && rings[i].Actor == pressed.Actor && pressed.Zone >= 0 &&
                         (rings[i].Zone == pressed.Zone || (pressed.Both && rings[i].Zone == SlapZones.Partner(pressed.Zone)));
            draw.AddCircle(rings[i].Screen, rings[i].Pixels, active ? 0xFF59D9FF : i == over ? 0xFFFFFFFF : 0x90FFA6C7, 32, (active ? 3f : i == over ? 2.5f : 1.5f) * scale);
        }
    }

    /// An unseen window there; which button went down on it this frame (0 left, 1 right), or -1.
    // Where our unseen window was last and on which frame: the mouse on it there the frame after is on us.
    private static Vector2 overlayAt, overlaySize;
    private static int overlayFrame = -10;

    private static int Overlay(Vector2 at, Vector2 size)
    {
        (overlayAt, overlaySize, overlayFrame) = (at, size, ImGui.GetFrameCount());
        ImGui.SetNextWindowPos(at);
        ImGui.SetNextWindowSize(size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var button = -1;
        if (ImGui.Begin("##PoseKitSlapOverlay", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav))
        {
            ImGui.InvisibleButton("##PoseKitSlapArea", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
            if (ImGui.IsItemHovered())
                button = ImGui.IsMouseClicked(ImGuiMouseButton.Left) ? 0 : ImGui.IsMouseClicked(ImGuiMouseButton.Right) ? 1 : -1;
        }
        ImGui.End();
        ImGui.PopStyleVar();
        return button;
    }

    /// Held long enough, or dragged: the press is a grab.
    private void Begin(nint me, double now)
    {
        if (press is not { } p) return;
        p.Grabbing = true;
        var g = new Grab { By = me, On = p.Actor, Hand = p.Button, Zone = p.Zone, Both = p.Both, Rest = p.Rest, SeenAt = now };
        p.Grab = g;
        lock (grabGate) grabs[p.Button] = g;
        var until = now + 1.5;
        wanted[p.Actor] = until;
        wanted[me] = until;
        sentGrab[p.Button] = "";
    }

    /// The part follows the mouse, flat to the camera (S&amp;G's DragOne).
    private static void Drag(Press p, Grab g, Vector2 mouse)
    {
        const float step = 0.02f;
        if (Body.ForReading(p.Actor) is not { } body) return;
        if (!Plugin.GameGui.WorldToScreen(p.CentreWorld, out var at) ||
            !Plugin.GameGui.WorldToScreen(p.CentreWorld + Vector3.UnitX * step, out var x) ||
            !Plugin.GameGui.WorldToScreen(p.CentreWorld + Vector3.UnitY * step, out var y) ||
            !Plugin.GameGui.WorldToScreen(p.CentreWorld + Vector3.UnitZ * step, out var z)) return;
        var move = SlapSpring.ScreenToWorldMove((x - at) / step, (y - at) / step, (z - at) / step, mouse - p.StartMouse);
        var local = body.DirToModel(move) / body.Size;
        if (float.IsFinite(local.X + local.Y + local.Z)) g.Pull = local;
    }

    /// A hand resting on the skin goes along under the mouse, landing again about twelve times a second.
    private void Slide(Press p, Grab g, Vector2 mouse, Vector3 camera, double now)
    {
        if (now - p.SlidAt < SlideEvery || Registry == null || Body.ForReading(p.Actor) is not { } body) return;
        p.SlidAt = now;
        if (SkinPick.Under(body, Registry, pickSkin, mouse, camera, 12f * ImGuiHelpers.GlobalScale) is not { } under) return;
        if (Registry.SkinOf(p.Actor) is not { } cloud || under.Vertex < 0 || under.Vertex >= cloud.Vertices.Count || under.Vertex == g.Vertex) return;
        lock (grabGate) (g.Rest, g.Vertex, g.Cloud) = (cloud.Vertices[under.Vertex].Rest, under.Vertex, cloud);
    }

    private void Release(nint me, nint partner, Vector3 camera, double now, bool keep)
    {
        if (press is not { } p) return;
        press = null;
        if (p.Grabbing)
        {
            // Ctrl held: the hand stays where it is until a click with its button.
            if (!keep) LetGo(p.Button, true);
            return;
        }
        if (p.Zone >= 0) SlapClicked(new Ring(p.Actor, p.Zone, p.Screen, p.Pixels), p.Button, p.Both, me, partner, camera, now);
    }

    private void Send(nint me, Grab g, double now)
    {
        var v = g.Zone >= 0 ? g.Pull : g.Rest;
        var line = string.Join(' ', g.On == me ? "0" : "1", g.Hand.ToString(CultureInfo.InvariantCulture), g.Zone.ToString(CultureInfo.InvariantCulture),
            g.Both ? "1" : "0", BodySync.Number(v.X), BodySync.Number(v.Y), BodySync.Number(v.Z));
        var hand = g.Hand & 1;
        if ((line == sentGrab[hand] && now - sentAt[hand] < SendAgain) || now - sentAt[hand] < SendEvery) return;
        sentGrab[hand] = line;
        sentAt[hand] = now;
        sync.SendEvent("gr", line.Split(' '));
    }
}
