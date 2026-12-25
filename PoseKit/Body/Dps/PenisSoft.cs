using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using PoseKit.Body.Reactions;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Dps;

/// <summary>A body's soft-penis and ball settings (S&amp;G's defaults), its own or a partner's from their profile.</summary>
public sealed record SoftSettings
{
    public bool PenisRests { get; init; }
    public float PenisStaysHard { get; init; } = 5f;

    /// After coming: the shaft softens a while, the balls draw in a while.
    public bool Softens { get; init; } = true;
    public bool BallsShrink { get; init; } = true;
    public bool PenisPhysicsOn { get; init; }
    public bool BallPhysics { get; init; } = true;
    public float BallDroop { get; init; } = 85f;
    public float BallDroopMost { get; init; } = 80f;
    public float BallLower { get; init; } = 0.6f;
    public float SwingUp { get; init; } = 40f;
    public float SwingDown { get; init; } = 120f;
    public float SwingSides { get; init; } = 35f;
    public float SoftOut { get; init; }
    public float SoftUp { get; init; }

    public static readonly SoftSettings Defaults = new();
}

/// <summary>
/// Hard and soft, and the balls (S&amp;G's PenisSoft): a shaft firms up as it's touched (each stroke and slap, in someone)
/// and as its owner's turned on, and with the penis allowed to rest softens when left alone a good while. After coming it
/// goes soft and only firms again after a while more of it, the balls drawing in meanwhile. Soft, it's shorter and thinner,
/// hangs and swings as a damped spring toward the ground, and is kept off its own balls and legs. How soft this player's is
/// gets worked out here and sent; a partner's is shown as they have it. Anyone else's is left as their model has it.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): PenisSoft.cs.</remarks>
public sealed unsafe partial class PenisSoft : IBodyWriter
{
    private const float SoftenFor = 25f, BallsBackAfter = 180f, RestsOver = 90f;
    private const float ArouseTaking = 0.06f, ArouseGiving = 0.035f;
    /// A hand on a breast of theirs, each; and the one whose hand it is on someone else's, slower (S&amp;G 0.1.17xx).
    private const float ArouseBreast = 0.03f, ArouseTouching = 0.012f;
    private const float FirmByStrokes = 0.1f, FirmBySlaps = 0.7f;
    private const float SoftLength = 0.55f;
    private const float SoftGap = 0.02f, BallRadius = 0.018f, ThighRadius = 0.045f;
    private const float HardInertia = 0.1f, HardRatio = 0.3f;
    private const float LimpGravity = 9.8f;

    /// How long coming lasts: the softening counts from its end (s).
    public const float ClimaxLength = 4.2f;

    /// How thick the shaft is round its bones when it isn't measured (model units, on the thin side).
    public const float ShaftRadius = 0.012f;

    /// S&amp;G's "Bouncy" swing, used for everyone: stiffness, settling, inertia, hang, and the same for the balls.
    private static readonly (float Stiff, float Ratio, float Inertia, float Hang, float BallStiff, float BallRatio, float BallInertia) Swing =
        (160f, 0.18f, 0.45f, 0.9f, 180f, 0.12f, 0.6f);

    private sealed class State
    {
        public double CameAt = -1e5, SpentAt = -1e5, TouchedAt;
        public int Cums;
        public float Soft = 1f, Hard, Stim, FirmAfter, Shrink, InBlend;
        public bool Stroked, Spent, Seen, ChainOn, BallOn, HipsOn;
        public readonly Vector3[] Dir = new Vector3[5], Spin = new Vector3[5];
        public readonly Vector3[] BallDir = new Vector3[2], BallSpin = new Vector3[2];
        public Vector3 HipsWas, HipsSpeed, Accel;
        public float HipsTook;

        // Bent off someone's body as one piece: which way its tip goes and by how far (radians, the body's own space), each
        // joint's own bend, and what that comes to at each stretch this frame and last.
        public Vector3 BendWay;
        public readonly Quaternion[] Bend = Straight(), BendNow = Straight(), BendWas = Straight();

        private static Quaternion[] Straight() => [Quaternion.Identity, Quaternion.Identity, Quaternion.Identity, Quaternion.Identity, Quaternion.Identity];
    }

    private enum Order { Snap, Hard, Soft, Set }

    private readonly DpsState dps;
    private readonly BodyRegistry registry;
    private readonly Configuration config;
    private readonly ShaftTouches shaftTouches;
    private readonly ShaftCollide collide;
    private readonly Func<nint, BodyWhose> whoseOf;
    private readonly Dictionary<nint, State> states = [];
    private readonly Dictionary<(nint Owner, int Side, nint Giver), (float GripT, bool Slapped)> hands = [];
    private readonly Queue<nint> came = [];
    private readonly Queue<(nint Actor, Order What, float Hard)> orders = [];
    private readonly HashSet<nint> inHoleWas = [], actors = [];
    private readonly Random random = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private State? mine;
    private uint territory;
    private double lastWrite = -1;
    private float tookReal;

    // A partner's settings as sent (what they left out is the default) and how soft theirs is now.
    private SoftSettings theirs = SoftSettings.Defaults;
    private float theirsNow;

    public PenisSoft(DpsState dps, BodyRegistry registry, Configuration config, ShaftTouches shaftTouches, ShaftCollide collide, BodySync sync,
                     Func<nint, BodyWhose> whoseOf)
    {
        this.dps = dps;
        this.registry = registry;
        this.config = config;
        this.shaftTouches = shaftTouches;
        this.collide = collide;
        this.whoseOf = whoseOf;
        watchedShape = sync.AddProfileKey("pd", OwnShape, value => theirs = Shape(theirs, value), value => value);
        watchedBalls = sync.AddProfileKey("pb", OwnBalls, value => theirs = Balls(theirs, value), value => value);
        watchedPhysics = sync.AddProfileKey("pp", () => config.PenisPhysics ? "1" : null, value => theirs = theirs with { PenisPhysicsOn = value == "1" }, value => value == "1");
        watchedNow = sync.AddProfileKey("ps", OwnNow, value => theirsNow = SoftNow(value), SoftNow);
    }

    private static float SoftNow(string? value) => value != null && BodySync.TryNumber(value, out var soft) ? Math.Clamp(soft, 0f, 1f) : 0f;

    // Each watched body's (seen-by-others), as sent: put together once per change, not every frame.
    private readonly PerBody<string?> watchedShape, watchedBalls;
    private readonly PerBody<bool> watchedPhysics;
    private readonly PerBody<float> watchedNow;
    private readonly Dictionary<nint, (string? Shape, string? Balls, bool Physics, SoftSettings Set)> watchedMade = [];

    private SoftSettings WatchedSettings(nint actor)
    {
        var (shape, balls, physics) = (watchedShape[actor], watchedBalls[actor], watchedPhysics[actor]);
        if (watchedMade.TryGetValue(actor, out var made) && made.Shape == shape && made.Balls == balls && made.Physics == physics) return made.Set;
        if (watchedMade.Count > 64) watchedMade.Clear();
        var set = Balls(Shape(SoftSettings.Defaults, shape), balls) with { PenisPhysicsOn = physics };
        watchedMade[actor] = (shape, balls, physics, set);
        return set;
    }

    /// The openings' state and the distance rule live there; set once it exists.
    public BodyReactions? Reactions { get; set; }

    /// Debug: a character whose softness is worked out here as this player's is, to try it on a target (0: none).
    public nint TreatAsMine { get; set; }

    /// The characters whose penis and balls are kept track of this frame (this player and the partner). Framework thread.
    /// Each hand on a breast right now: whose breast, whose hand (the milking hands).
    public Func<IEnumerable<(nint Whose, nint By)>>? BreastHands { get; set; }

    public void SetActors(IEnumerable<nint> who)
    {
        actors.Clear();
        foreach (var a in who)
            if (a != 0) actors.Add(a);
    }

    /// Whether a hand is tapping this one's penis now (the hands say).
    public Func<nint, bool>? Tapped { get; set; }

    /// How soft a shaft is now: 0 hard, 1 soft; 0 when not known.
    public float SoftOf(nint actor) => states.TryGetValue(actor, out var s) ? s.Soft : 0f;

    /// Hard at once, as before a line-up: the shaft is lined up by its hard shape.
    public void SnapHard(nint actor) => Ask(actor, Order.Snap);

    /// Firms up now, easing (S&amp;G's /slappy hard).
    public void GoHard(nint actor) => Ask(actor, Order.Hard);

    /// Goes soft now; touched or turned on, it firms up again as ever (S&amp;G's /slappy soft).
    public void GoSoft(nint actor) => Ask(actor, Order.Soft);

    /// This hard now (0 soft, 1 hard), going on from there (S&amp;G's /slappy penis N).
    public void SetHard(nint actor, float hard) => Ask(actor, Order.Set, Math.Clamp(hard, 0f, 1f));

    private void Ask(nint actor, Order what, float hard = 0f)
    {
        if (actor != 0) orders.Enqueue((actor, what, hard));
    }

    /// They came: the shaft softens after, the balls draw in (S&amp;G's PenisCame). For the climax stage to call.
    public void Came(nint actor)
    {
        if (actor != 0) came.Enqueue(actor);
    }

    /// A shaft's state for the Debug panel: how hard, how soft it's shown, spent, how far the balls are drawn in.
    public (float Hard, float Soft, bool Spent, float Shrink)? StateOf(nint actor) =>
        states.TryGetValue(actor, out var s) ? (s.Hard, s.Soft, s.Spent, s.Shrink) : null;

    // ---------------------------------------------------------------- whose settings

    private bool IsMine(nint actor) => whoseOf(actor) == BodyWhose.Mine || (TreatAsMine != 0 && actor == TreatAsMine);

    private SoftSettings Own => SoftSettings.Defaults with
    {
        PenisRests = config.PenisRests,
        PenisStaysHard = config.PenisStaysHard,
        Softens = config.PenisSoftens,
        BallsShrink = config.BallsShrink,
        PenisPhysicsOn = config.PenisPhysics,
        BallPhysics = config.BallPhysics,
        BallDroop = config.BallDroop,
        BallDroopMost = config.BallDroopMost,
        BallLower = config.BallLower,
        SwingUp = config.PenisSwingUp,
        SwingDown = config.PenisSwingDown,
        SwingSides = config.PenisSwingSides,
        SoftOut = Math.Clamp(config.PenisSoftOut, -5f, 5f),
        SoftUp = Math.Clamp(config.PenisSoftUp, -5f, 5f),
    };

    /// As S&amp;G: the partner's as sent; a partner who sent none keeps this player's swing limits but has no softening, no
    /// drawing in, no physics and no ball physics; anyone else, this player's.
    private SoftSettings SettingsOf(nint actor) => IsMine(actor) ? Own : whoseOf(actor) switch
    {
        BodyWhose.Partner => theirs,
        BodyWhose.Watched => WatchedSettings(actor),
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => Own with { Softens = false, BallsShrink = false, PenisPhysicsOn = false, BallPhysics = false },
        _ => Own,
    };

    private string? OwnShape()
    {
        var o = Own;
        var d = SoftSettings.Defaults;
        if (o.Softens == d.Softens && o.BallsShrink == d.BallsShrink && o.SwingUp == d.SwingUp && o.SwingDown == d.SwingDown &&
            o.SwingSides == d.SwingSides && o.SoftOut == d.SoftOut && o.SoftUp == d.SoftUp) return null;
        return $"{(o.Softens ? 1 : 0)},{(o.BallsShrink ? 1 : 0)},{BodySync.Number(o.SwingUp)},{BodySync.Number(o.SwingDown)}," +
               $"{BodySync.Number(o.SwingSides)},{BodySync.Number(o.SoftOut)},{BodySync.Number(o.SoftUp)}";
    }

    private static SoftSettings Shape(SoftSettings theirs, string? value)
    {
        var n = Numbers(value, 7) ?? [1f, 1f, 40f, 120f, 35f, 0f, 0f];
        return theirs with
        {
            Softens = n[0] != 0f,
            BallsShrink = n[1] != 0f,
            SwingUp = Math.Clamp(n[2], 0f, 180f),
            SwingDown = Math.Clamp(n[3], 0f, 180f),
            SwingSides = Math.Clamp(n[4], 0f, 180f),
            SoftOut = Math.Clamp(n[5], -5f, 5f),
            SoftUp = Math.Clamp(n[6], -5f, 5f),
        };
    }

    private string? OwnBalls()
    {
        var o = Own;
        var d = SoftSettings.Defaults;
        if (o.BallPhysics == d.BallPhysics && o.BallDroop == d.BallDroop && o.BallDroopMost == d.BallDroopMost && o.BallLower == d.BallLower) return null;
        return $"{(o.BallPhysics ? 1 : 0)},{BodySync.Number(o.BallDroop)},{BodySync.Number(o.BallDroopMost)},{BodySync.Number(o.BallLower)}";
    }

    private static SoftSettings Balls(SoftSettings theirs, string? value)
    {
        var n = Numbers(value, 4) ?? [1f, 85f, 80f, 0.6f];
        return theirs with
        {
            BallPhysics = n[0] != 0f,
            BallDroop = Math.Clamp(n[1], 0f, 100f),
            BallDroopMost = Math.Clamp(n[2], 0f, 120f),
            BallLower = Math.Clamp(n[3], 0f, 3f),
        };
    }

    private static float[]? Numbers(string? value, int count)
    {
        var parts = value?.Split(',');
        if (parts == null || parts.Length != count) return null;
        var n = new float[count];
        for (var i = 0; i < count; i++)
            if (!BodySync.TryNumber(parts[i], out n[i])) return null;
        return n;
    }

    // How soft this player's is, as it goes out. S&G sends every 0.05 over its server; here a line can be a tell, so a change
    // goes out once it's a quarter of the way, or once it has stopped changing. The other side eases to it either way.
    private float ownWant, ownSent, ownLast;
    private double ownSteadySince;

    private string? OwnNow()
    {
        var want = MathF.Round(ownWant * 20f) / 20f;
        var now = clock.Elapsed.TotalSeconds;
        if (want != ownLast)
        {
            ownLast = want;
            ownSteadySince = now;
        }
        if (MathF.Abs(want - ownSent) >= 0.25f || (want != ownSent && now - ownSteadySince > 3)) ownSent = want;
        return ownSent > 0f ? ownSent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // ---------------------------------------------------------------- every frame

    private State StateFor(nint actor, double now)
    {
        if (!states.TryGetValue(actor, out var s))
        {
            // First seen: soft, firming up once touched.
            states[actor] = s = new State { TouchedAt = now };
            if (whoseOf(actor) == BodyWhose.Mine) mine = s;
        }
        return s;
    }

    public void Write(BodyFrame frame)
    {
        var now = clock.Elapsed.TotalSeconds;
        tookReal = lastWrite < 0 ? frame.Dt : (float)(now - lastWrite);
        lastWrite = now;
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.1f);
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        // A new zone: the others start over, this player's is kept as it was.
        if (Plugin.ClientState.TerritoryType != territory)
        {
            territory = Plugin.ClientState.TerritoryType;
            states.Clear();
            hands.Clear();
        }
        if (me != 0 && mine != null && (!states.TryGetValue(me, out var known) || known != mine))
        {
            mine.ChainOn = false;
            mine.HipsOn = false;
            states[me] = mine;
        }
        while (came.TryDequeue(out var who))
        {
            var s = StateFor(who, now);
            s.CameAt = now;
            if (++s.Cums < Math.Clamp(config.PenisSoftAfterCums, 1, 10)) continue;
            s.Cums = 0;
            s.SpentAt = now;
            s.Stim = 0f;
            s.Spent = true;
            s.FirmAfter = 10f + random.NextSingle() * 10f;
            s.Stroked = false;
        }
        var links = dps.Links;
        var inHole = new HashSet<nint>();
        foreach (var l in links)
            if (l.UsesShaft && !BodySpots.IsHand(l.Spot)) inHole.Add(l.Giver);
        // A hole's DPS starting with theirs: hard at once, as it goes in by its hard shape. A hand's starts as it is.
        foreach (var a in inHole)
            if (!inHoleWas.Contains(a)) SnapHard(a);
        inHoleWas.Clear();
        inHoleWas.UnionWith(inHole);
        while (orders.TryDequeue(out var o))
        {
            var s = StateFor(o.Actor, now);
            s.Spent = false;
            switch (o.What)
            {
                case Order.Snap:
                    s.Hard = 1f;
                    s.Soft = 0f;
                    s.Stroked = false;
                    s.Stim = 0f;
                    s.TouchedAt = now;
                    break;
                case Order.Hard:
                    s.Hard = 1f;
                    s.TouchedAt = now;
                    break;
                case Order.Soft:
                    s.Hard = 0f;
                    s.Cums = 0;
                    break;
                case Order.Set:
                    s.Hard = o.Hard;
                    s.TouchedAt = now;
                    break;
            }
        }
        foreach (var actor in actors) StateFor(actor, now);

        var touches = Touches(links, dt);
        var aroused = new Dictionary<nint, float>();
        void Arouse(nint a, float rate)
        {
            if (a != 0) aroused[a] = aroused.GetValueOrDefault(a) + rate * dt;
        }
        foreach (var l in links)
        {
            if (l.Giver == l.Receiver) continue;
            if (BodySpots.IsHand(l.Spot))
            {
                Arouse(l.Receiver, ArouseGiving);
                Arouse(l.Giver, ArouseGiving);
            }
            else if (l.Licks)
            {
                Arouse(l.Giver, ArouseTaking);
                Arouse(l.Receiver, ArouseGiving);
            }
            else Arouse(l.Receiver, ArouseTaking);
        }
        // A hand on their breasts, anyone's, their own too: turned on by it, each breast held.
        if (BreastHands != null)
            foreach (var (whose, by) in BreastHands())
            {
                Arouse(whose, ArouseBreast);
                if (by != whose) Arouse(by, ArouseTouching);
            }

        List<nint>? gone = null;
        foreach (var (actor, s) in states)
        {
            if (!DpsState.Alive(actor) || BodyRegistry.DrawnLalafell(actor))
            {
                (gone ??= []).Add(actor);
                continue;
            }
            var set = SettingsOf(actor);
            bool inside = false, inUse = false;
            foreach (var l in links)
            {
                if (l.Giver != actor) continue;
                inUse = true;
                if (l.Spot == Spot.Mouth || (Reactions is { } r && r.Holes.TryGetValue((l.Receiver, l.Spot), out var h) && r.Now - h.Seen < 0.2 && h.Want > 0.05f)) inside = true;
            }
            var touch = touches.GetValueOrDefault(actor) + (inUse ? 0.08f * dt : 0f) + aroused.GetValueOrDefault(actor);
            if (touch > 0f) s.TouchedAt = now;
            Firm(s, set.Softens, touch, now, dt);

            var isMine = IsMine(actor);
            var want = isMine && config.PenisPermaSoft ? 1f : 1f - s.Hard;
            // Tapped (a hand picked to tap it): with it resting or kept soft, it goes all soft for it and stays so.
            if (isMine && (config.PenisPermaSoft || config.PenisRests) && Tapped?.Invoke(actor) == true)
            {
                want = 1f;
                s.Hard = 0f;
            }
            if (whoseOf(actor) == BodyWhose.Mine) ownWant = want;
            if (!isMine)
            {
                // A partner's as they have it; anyone else's (and a partner's who doesn't send it) as their model has it.
                want = whoseOf(actor) switch { BodyWhose.Partner => theirsNow, BodyWhose.Watched => watchedNow[actor], _ => 0f };
                if (!s.Seen && want > 0f) s.Soft = want;
            }
            s.Seen = true;
            s.Soft += (want - s.Soft) * (1 - MathF.Exp(-dt * (want < s.Soft ? 1.2f : 1.5f)));
            // In someone the shaft goes where it's put: the droop eased off, not snapped.
            s.InBlend += ((inside ? 1f : 0f) - s.InBlend) * (1 - MathF.Exp(-dt * 6f));
            var after = (float)(now - s.CameAt - ClimaxLength);
            var shrinkWant = !set.BallsShrink || after < 0f ? 0f : after < 10f ? after / 10f : MathF.Max(0f, 1f - (after - 10f) / (BallsBackAfter - 10f));
            s.Shrink += (shrinkWant - s.Shrink) * (1 - MathF.Exp(-dt * 0.6f));
            var body = frame.BodyOf(actor);
            if (body == null || Reactions?.FarFromCamera(body) == true)
            {
                s.HipsOn = false;
                continue;
            }
            HipsAccel(body, s, tookReal);
            try
            {
                SoftPose(body, s, set, s.Soft * (1f - s.InBlend), dt, 1f - s.InBlend);
                BallSwing(body, s, set, dt);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[body] soft penis: {ex.Message}");
                (gone ??= []).Add(actor);
            }
        }
        if (gone != null)
            foreach (var who in gone) states.Remove(who);
        LogEndOfFrame();
    }

    /// How hard it goes on being: just come it softens whatever happens, still stroked not past half way, and firms up
    /// again only after 10 to 20 s more of it; otherwise touched it firms, and left alone long enough it softens slowly.
    private void Firm(State s, bool softens, float touch, double now, float dt)
    {
        if (s.Spent && !softens) s.Spent = false;
        if (s.Spent)
        {
            var spentFor = (float)(now - s.SpentAt - ClimaxLength);
            var decay = spentFor < 0f ? 1f : MathF.Max(0f, 1f - spentFor / SoftenFor);
            if (touch > 0f && spentFor > 0f)
            {
                s.Hard = MathF.Max(MathF.Min(s.Hard, decay), MathF.Min(s.Hard, 0.5f));
                if (s.Hard <= 0.5f + 1e-3f) s.Stim += dt;
                s.Stroked = true;
                if (s.Stim >= s.FirmAfter) s.Spent = false;
            }
            else if (s.Stroked) s.Spent = false;
            else s.Hard = MathF.Min(s.Hard, decay);
            return;
        }
        s.Hard = config.PenisRests ? MathF.Min(1f, s.Hard + touch) : 1f;
        if (config.PenisRests && now - s.TouchedAt > Math.Clamp(config.PenisStaysHard, 0.5f, 60f) * 60f) s.Hard = MathF.Max(0f, s.Hard - dt / RestsOver);
    }

    /// Each hand on a shaft (the hands' last frame): just held, slowly; a stroke's worth of sliding along it, or a slap,
    /// makes it harder.
    private Dictionary<nint, float> Touches(IReadOnlyList<DpsLink> links, float dt)
    {
        var touches = new Dictionary<nint, float>();
        var held = new HashSet<(nint, int, nint)>();
        foreach (var t in shaftTouches.Now)
        {
            var key = (t.HandOwner, t.Side, t.Giver);
            held.Add(key);
            hands.TryGetValue(key, out var was);
            var gain = 0.03f * dt * FirmByStrokes;
            if (t.Slapped)
            {
                if (!was.Slapped) gain += 0.12f * FirmBySlaps;
            }
            else if (was.GripT > 0f) gain += MathF.Min(MathF.Abs(t.GripT - was.GripT), 0.2f) * 0.35f * FirmByStrokes;
            hands[key] = (t.GripT, t.Slapped);
            touches[t.Giver] = touches.GetValueOrDefault(t.Giver) + gain;
        }
        if (hands.Count > held.Count)
            foreach (var key in new List<(nint, int, nint)>(hands.Keys))
                if (!held.Contains(key)) hands.Remove(key);
        // As S&G has it: a stroking hand counts as a touch for the one whose hand it is.
        foreach (var l in links)
            if (BodySpots.IsHand(l.Spot) && !l.Fingers) touches[l.Receiver] = touches.GetValueOrDefault(l.Receiver) + 0.05f * dt * FirmByStrokes;
        return touches;
    }

    partial void LogSwingLine(Body body, State s, float eased, float dt, float free, bool physics, int own, Vector3[] posed, Vector3 shove, float hang, float stiff);
    partial void LogEndOfFrame();

    private static void HipsAccel(Body body, State s, float dt)
    {
        s.Accel = Vector3.Zero;
        if (!body.Read("j_kosi", out var model, out _)) return;
        var world = body.ToWorld(model);
        if (!s.HipsOn || Vector3.Distance(world, s.HipsWas) > 0.5f || !float.IsFinite(s.HipsSpeed.X))
        {
            s.HipsWas = world;
            s.HipsSpeed = Vector3.Zero;
            s.HipsOn = true;
            return;
        }
        // By how long the frame really took. A frame much longer than those before it (a hitch): no push made of it.
        var took = Math.Clamp(dt, 0.001f, 0.5f);
        var hitch = s.HipsTook > 0f && took > s.HipsTook * 1.8f + 0.004f;
        s.HipsTook = s.HipsTook <= 0f ? took : s.HipsTook + (took - s.HipsTook) * 0.2f;
        var speed = (world - s.HipsWas) / took;
        var eased = s.HipsSpeed + (speed - s.HipsSpeed) * (1 - MathF.Exp(-took * 12f));
        var accel = hitch ? Vector3.Zero : (eased - s.HipsSpeed) / took;
        if (accel.Length() > 12f) accel = Vector3.Normalize(accel) * 12f;
        s.HipsSpeed = eased;
        s.HipsWas = world;
        s.Accel = float.IsFinite(accel.X + accel.Y + accel.Z) ? accel : Vector3.Zero;
    }

    private void SoftPose(Body body, State s, SoftSettings set, float soft, float dt, float free)
    {
        if (free < 0.01f) s.ChainOn = false;
        if (soft < 0.002f && s.Shrink < 0.002f && free < 0.01f) return;
        // The erect one only: a flaccid one hangs as it is.
        if (registry.PenisModeOf(body.Actor) == PenisMode.Erect) ShaftPose(body, s, set, soft, dt, free);
        if (s.Shrink >= 0.002f) ScaleBalls(body, 1f - 0.2f * DpsMath.SmoothStep(Math.Clamp(s.Shrink, 0f, 1f)));
    }

    private void ShaftPose(Body body, State s, SoftSettings set, float soft, float dt, float free)
    {
        var pose = body.Pose;
        var bones = BodyZones.ErectBones;
        var eased = DpsMath.SmoothStep(Math.Clamp(soft, 0f, 1f));
        var length = 1f - (1f - SoftLength) * eased;
        if (soft >= 0.002f && MathF.Abs(set.SoftOut) + MathF.Abs(set.SoftUp) > 0.01f)
        {
            var baseBone = body.Index(bones[0]);
            var bodyUp = BodyUp(body);
            var fwd = Bones.SafeNormal(Vector3.UnitZ - bodyUp * Vector3.Dot(bodyUp, Vector3.UnitZ), Vector3.UnitZ);
            if (baseBone >= 0) Bones.MoveSubtree(pose, body.Subtree(baseBone), (fwd * set.SoftOut + bodyUp * set.SoftUp) * 0.01f * eased);
        }
        // Shorter: each bone pulled back toward the one before it, and each stretch squashed along it.
        for (var k = 1; k < bones.Length && soft >= 0.002f; k++)
        {
            int before = body.Index(bones[k - 1]), b = body.Index(bones[k]);
            if (!body.Read(before, out var beforeAt, out _) || !body.Read(b, out var at, out _)) break;
            Bones.MoveSubtree(pose, body.Subtree(b), (beforeAt - at) * (1f - length));
        }
        for (var k = 0; k + 1 < bones.Length && soft >= 0.002f; k++)
        {
            var b = body.Index(bones[k]);
            var axis = AlongAxis(body, k);
            var bone = b >= 0 ? Bones.At(pose, b) : null;
            if (bone == null || axis < 0) continue;
            if (axis == 0) bone->Scale.X *= length;
            else if (axis == 1) bone->Scale.Y *= length;
            else bone->Scale.Z *= length;
        }
        if (free >= 0.01f && (set.PenisPhysicsOn || eased > 0.002f || collide.AnyNear(body.Actor, body.RootAt))) SoftSwing(body, s, set, eased, dt, free, set.PenisPhysicsOn);
        else s.ChainOn = false;
        var thin = 1f - 0.08f * soft;
        if (soft >= 0.002f)
            foreach (var name in bones)
            {
                var bone = Bones.At(pose, body.Index(name));
                if (bone == null) continue;
                bone->Scale.X *= thin;
                bone->Scale.Y *= thin;
                bone->Scale.Z *= thin;
            }
    }

    private static Vector3 BodyUp(Body body)
    {
        if (body.Read("j_kosi", out var hipsAt, out _) && body.Read("j_sebo_b", out var chestAt, out _))
            return Bones.SafeNormal(chestAt - hipsAt, Vector3.UnitY);
        return Vector3.UnitY;
    }

    private static unsafe int AlongAxis(Body body, int k)
    {
        int b = body.Index(BodyZones.ErectBones[k]), next = body.Index(BodyZones.ErectBones[k + 1]);
        if (b < 0 || next < 0) return -1;
        var rest = Bones.ReferenceModel(body.Pose, b);
        var restNext = Bones.ReferenceModel(body.Pose, next);
        var along = Bones.Translation(restNext) - Bones.Translation(rest);
        if (along.LengthSquared() <= 1e-10f) return -1;
        var local = Vector3.Abs(Vector3.Transform(Vector3.Normalize(along), Quaternion.Inverse(Bones.Rotation(rest))));
        return local.X >= local.Y && local.X >= local.Z ? 0 : local.Y >= local.Z ? 1 : 2;
    }

    private readonly Vector3[] chainWas = new Vector3[6];

    /// A rounded stick as thick as R at A and R2 at B: what the shaft is kept out of this frame (its own first).
    private readonly List<(Vector3 A, Vector3 B, float R, float R2)> obstacles = [];

    /// The soft shaft: each stretch a damped spring toward where it hangs (that much of the way to the ground from where it'd
    /// point hard), nudged as the body speeds up, kept within its swing limits and off its own balls and legs; bent as one
    /// piece off someone else's body.
    private void SoftSwing(Body body, State s, SoftSettings set, float eased, float dt, float free, bool physics)
    {
        var bones = BodyZones.ErectBones;
        var index = new int[6];
        var posed = new Vector3[6];
        for (var j = 0; j < 6; j++)
        {
            index[j] = body.Index(bones[j]);
            if (index[j] < 0 || !body.Read(index[j], out posed[j], out _))
            {
                s.ChainOn = false;
                return;
            }
        }
        var bodyUp = BodyUp(body);
        var ground = body.DirToModel(-Vector3.UnitY);
        float up = Math.Clamp(set.SwingUp, 0f, 180f) * MathF.PI / 180f, low = Math.Clamp(set.SwingDown, 0f, 180f) * MathF.PI / 180f,
            side = Math.Clamp(set.SwingSides, 0f, 180f) * MathF.PI / 180f;
        dt = Math.Clamp(dt, 0.001f, 1f / 20f);
        if (!s.ChainOn)
        {
            for (var k = 0; k < 5; k++)
            {
                s.Dir[k] = Bones.SafeNormal(posed[k + 1] - posed[k], Vector3.UnitZ);
                s.Spin[k] = Vector3.Zero;
                s.Bend[k] = s.BendNow[k] = s.BendWas[k] = Quaternion.Identity;
            }
            s.BendWay = Vector3.Zero;
            s.ChainOn = true;
        }
        var hang = eased * Swing.Hang;
        var stiff = 400f + (Swing.Stiff - 400f) * eased;
        var dampBy = 2f * (HardRatio + (Swing.Ratio - HardRatio) * eased) * MathF.Sqrt(stiff);
        var shove = -body.DirToModel(s.Accel) * ((HardInertia + (Swing.Inertia - HardInertia) * eased) * stiff / LimpGravity);
        // Hard, it goes where the animation puts it: only a soft one is kept off its own body.
        obstacles.Clear();
        if (eased > 0.3f) OwnObstacles(body, ground);
        var own = obstacles.Count;
        var across = collide.ShaftRadiusOf(body.Actor) is var measured and > 0.002f ? measured : ShaftRadius;
        chainWas[0] = posed[0];
        for (var k = 0; k < 5; k++) chainWas[k + 1] = chainWas[k] + Vector3.Transform(posed[k + 1] - posed[k], s.BendNow[k]);
        collide.Obstacles(body.Actor, body.RootAt, Quaternion.Inverse(body.RootTurn), body.Size, chainWas, obstacles);
        for (var k = 0; k < 5; k++) s.BendWas[k] = k == 0 ? s.Bend[0] : Quaternion.Normalize(s.Bend[k] * s.BendWas[k - 1]);
        s.BendWay = ShaftBend.Step(posed, obstacles, own, across, eased, Math.Clamp(config.PenisBendMost, 5f, 120f) * MathF.PI / 180f, bodyUp, s.BendWay, s.Bend, dt);
        // Every stretch goes with how it's bent now against last frame, at once: none left behind to catch up.
        var bendNow = Quaternion.Identity;
        var pivoted = false;
        for (var k = 0; k < 5; k++)
        {
            bendNow = Quaternion.Normalize(s.Bend[k] * bendNow);
            s.BendNow[k] = bendNow;
            if (MathF.Abs(bendNow.W) < 0.999999f) pivoted = true;
            var turnedBy = Quaternion.Normalize(bendNow * Quaternion.Inverse(s.BendWas[k]));
            if (MathF.Abs(turnedBy.W) >= 0.9999999f || !float.IsFinite(turnedBy.W) || !float.IsFinite(turnedBy.X)) continue;
            s.Dir[k] = Bones.SafeNormal(Vector3.Transform(s.Dir[k], turnedBy), s.Dir[k]);
            s.Spin[k] = Vector3.Transform(s.Spin[k], turnedBy);
        }
        var swingAt = new Vector3[6];
        swingAt[0] = posed[0];
        for (var k = 0; k < 5; k++)
        {
            var hard = posed[k + 1] - posed[k];
            if (pivoted) hard = Vector3.Transform(hard, s.BendNow[k]);
            var length = hard.Length();
            var e = Bones.SafeNormal(hard, Vector3.UnitZ);
            var want = SwingLimit(Slerp(e, ground, hang * (0.8f + 0.05f * k), bodyUp), e, bodyUp, up, low, side);
            var d = s.Dir[k];
            var spin = s.Spin[k];
            if (physics)
            {
                // In short steps however long the frame took: the same swing at any frame rate.
                var steps = Math.Clamp((int)MathF.Ceiling(dt * 90f), 1, 6);
                var step = dt / steps;
                for (var i = 0; i < steps; i++)
                {
                    var pull = (want - d) * stiff - spin * dampBy + (shove - d * Vector3.Dot(shove, d));
                    spin += pull * step;
                    if (spin.Length() > 25f) spin = Vector3.Normalize(spin) * 25f;
                    d = Bones.SafeNormal(d + spin * step, want);
                }
            }
            else
            {
                spin = Vector3.Zero;
                d = Slerp(d, want, 1f - MathF.Exp(-dt * 10f), want);
            }
            // At the limit: stopped there, not bounced off it.
            var kept = SwingLimit(d, e, bodyUp, up, low, side);
            if (kept != d) spin *= 0.3f;
            d = kept;
            // Off its own balls and legs, pushed out to the gap (someone else's body: bent off it already).
            for (var o = 0; o < own; o++)
            {
                var (a, b, r, _) = obstacles[o];
                var tip = swingAt[k] + d * length;
                var near = ShaftBend.Nearest(tip, a, b, out _);
                var need = r + ShaftRadius + SoftGap;
                var off = tip - near;
                if (off.LengthSquared() >= need * need || off.LengthSquared() <= 1e-10f) continue;
                d = Bones.SafeNormal(near + Vector3.Normalize(off) * need - swingAt[k], d);
                spin *= 0.3f;
            }
            if (!float.IsFinite(d.X + d.Y + d.Z + spin.X + spin.Y + spin.Z))
            {
                d = e;
                spin = Vector3.Zero;
            }
            s.Dir[k] = d;
            s.Spin[k] = spin;
            swingAt[k + 1] = swingAt[k] + d * length;
        }
        LogSwingLine(body, s, eased, dt, free, physics, own, posed, shove, hang, stiff);
        // The bones turned, base first, so each points at where the next one's swung to.
        for (var k = 0; k < 5; k++)
        {
            if (!body.Read(index[k], out var from, out _) || !body.Read(index[k + 1], out var next, out _)) break;
            var now = next - from;
            var want = swingAt[k + 1] - swingAt[k];
            if (now.LengthSquared() < 1e-10f || want.LengthSquared() < 1e-10f) continue;
            var turnBy = Bones.FromTo(Vector3.Normalize(now), Vector3.Normalize(want));
            if (free < 0.999f) turnBy = Quaternion.Slerp(Quaternion.Identity, turnBy, free);
            Bones.RotateSubtree(body.Pose, body.Subtree(index[k]), from, turnBy);
        }
    }

    /// What the shaft mustn't droop into: both balls and both upper legs.
    private void OwnObstacles(Body body, Vector3 down)
    {
        for (var side = 0; side < 2; side++)
        {
            var ball = body.Index(BodyZones.BallBones[side][0]);
            if (ball < 0) ball = body.Index(BodyZones.BallBones[side][1]);
            if (ball >= 0 && body.Read(ball, out var at, out _))
            {
                var centre = at + down * 0.022f;
                obstacles.Add((centre, centre, BallRadius, BallRadius));
            }
            if (body.Read(side == 0 ? "j_asi_a_l" : "j_asi_a_r", out var hip, out _) && body.Read(side == 0 ? "j_asi_b_l" : "j_asi_b_r", out var knee, out _))
                obstacles.Add((hip, knee, ThighRadius, ThighRadius));
        }
    }

    /// Both balls made smaller round where each hangs from, with all that hangs off them.
    internal static void ScaleBalls(Body body, float by)
    {
        if (MathF.Abs(by - 1f) < 1e-4f || !float.IsFinite(by)) return;
        foreach (var names in BodyZones.BallBones)
            foreach (var name in names)
            {
                var i = body.Index(name);
                var root = Bones.At(body.Pose, i);
                if (root == null) continue;
                var pivot = Bones.Translation(*root);
                foreach (var index in body.Subtree(i))
                {
                    var bone = Bones.At(body.Pose, index);
                    if (bone == null) continue;
                    *bone = Bones.Make(pivot + (Bones.Translation(*bone) - pivot) * by, Bones.Rotation(*bone), Bones.Scale(*bone) * by);
                }
            }
    }

    /// Unit a turned toward unit b by this much of the way; straight opposite, over toward <paramref name="over"/>.
    internal static Vector3 Slerp(Vector3 a, Vector3 b, float t, Vector3 over)
    {
        t = Math.Clamp(t, 0f, 1f);
        var dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        var angle = MathF.Acos(dot);
        if (angle < 1e-4f) return a;
        if (angle > MathF.PI - 1e-3f)
        {
            var perp = Vector3.Cross(a, over);
            if (perp.LengthSquared() < 1e-6f) perp = MathF.Abs(a.X) < 0.9f ? Vector3.Cross(a, Vector3.UnitX) : Vector3.Cross(a, Vector3.UnitZ);
            var turned = Vector3.Transform(a, Quaternion.CreateFromAxisAngle(Vector3.Normalize(perp), angle * t));
            if (Vector3.Dot(turned, over) < 0f) turned = Vector3.Transform(a, Quaternion.CreateFromAxisAngle(Vector3.Normalize(perp), -angle * t));
            return Vector3.Normalize(turned);
        }
        var sin = MathF.Sin(angle);
        return Vector3.Normalize(a * (MathF.Sin((1 - t) * angle) / sin) + b * (MathF.Sin(t * angle) / sin));
    }

    /// A direction kept within how far it may go off <paramref name="e"/>: toward the upper body at most <paramref name="up"/>,
    /// down at most <paramref name="down"/>, to either side at most <paramref name="side"/> (radians).
    internal static Vector3 SwingLimit(Vector3 dir, Vector3 e, Vector3 upWay, float up, float down, float side)
    {
        var upPerp = upWay - e * Vector3.Dot(upWay, e);
        if (upPerp.LengthSquared() < 1e-6f) upPerp = MathF.Abs(e.X) < 0.9f ? Vector3.Cross(e, Vector3.UnitX) : Vector3.Cross(e, Vector3.UnitZ);
        upPerp = Vector3.Normalize(upPerp);
        var right = Vector3.Normalize(Vector3.Cross(e, upPerp));
        float x = Vector3.Dot(dir, e), y = Vector3.Dot(dir, upPerp), z = Vector3.Dot(dir, right);
        var yaw = MathF.Asin(Math.Clamp(z, -1f, 1f));
        var pitch = MathF.Atan2(y, x);
        var yawKept = Math.Clamp(yaw, -side, side);
        var pitchKept = Math.Clamp(pitch, -down, up);
        if (yawKept == yaw && pitchKept == pitch) return dir;
        var flat = MathF.Cos(yawKept);
        return Vector3.Normalize(e * (flat * MathF.Cos(pitchKept)) + upPerp * (flat * MathF.Sin(pitchKept)) + right * MathF.Sin(yawKept));
    }

    /// The balls: each a weight hanging off its bone, toward the ground as the body lies or bends (within a limit),
    /// swinging as the body speeds up or slows, a little lower when soft.
    private static unsafe void BallSwing(Body body, State s, SoftSettings set, float dt)
    {
        if (!set.BallPhysics)
        {
            s.BallOn = false;
            return;
        }
        var droop = Math.Clamp(set.BallDroop, 0f, 100f) / 100f;
        var most = Math.Clamp(set.BallDroopMost, 0f, 120f) * MathF.PI / 180f;
        var lowerBy = Math.Clamp(set.BallLower, 0f, 3f) / 100f;
        var hips = body.Index("j_kosi");
        if (!body.Read(hips, out _, out var hipsTurn)) return;
        dt = Math.Clamp(dt, 0.001f, 1f / 20f);
        var rest = Bones.Rotation(Bones.ReferenceModel(body.Pose, hips));
        var hang = Bones.SafeNormal(Vector3.Transform(Vector3.Transform(-Vector3.UnitY, Quaternion.Inverse(rest)), hipsTurn), -Vector3.UnitY);
        var ground = body.DirToModel(-Vector3.UnitY);
        var want = Slerp(hang, ground, droop, hang);
        var off = MathF.Acos(Math.Clamp(Vector3.Dot(want, hang), -1f, 1f));
        if (off > most) want = Slerp(hang, want, most / off, hang);
        var stiff = Swing.BallStiff;
        var damp = 2f * Swing.BallRatio * MathF.Sqrt(stiff);
        var shove = -body.DirToModel(s.Accel) * (Swing.BallInertia * stiff / LimpGravity);
        if (!s.BallOn)
        {
            s.BallDir[0] = s.BallDir[1] = want;
            s.BallSpin[0] = s.BallSpin[1] = Vector3.Zero;
            s.BallOn = true;
        }
        for (var side = 0; side < 2; side++)
        {
            var d = s.BallDir[side];
            var spin = s.BallSpin[side];
            var push = shove * (side == 0 ? 1f : 0.85f);
            spin += ((want - d) * stiff - spin * damp + (push - d * Vector3.Dot(push, d))) * dt;
            if (spin.Length() > 30f) spin = Vector3.Normalize(spin) * 30f;
            d = Bones.SafeNormal(d + spin * dt, want);
            var swung = MathF.Acos(Math.Clamp(Vector3.Dot(d, hang), -1f, 1f));
            if (swung > most + 0.35f)
            {
                d = Slerp(hang, d, (most + 0.35f) / swung, hang);
                spin *= 0.3f;
            }
            if (!float.IsFinite(d.X + d.Y + d.Z + spin.X + spin.Y + spin.Z))
            {
                d = want;
                spin = Vector3.Zero;
            }
            s.BallDir[side] = d;
            s.BallSpin[side] = spin;
            var turnBy = Bones.FromTo(hang, d);
            var lower = lowerBy * Math.Clamp(s.Soft, 0f, 1f) / body.Size;
            foreach (var name in BodyZones.BallBones[side])
            {
                var ball = body.Index(name);
                if (ball < 0 || !body.Read(ball, out var ballAt, out _)) continue;
                if (turnBy != Quaternion.Identity) Bones.RotateSubtree(body.Pose, body.Subtree(ball), ballAt, turnBy);
                if (lower > 1e-5f) Bones.MoveSubtree(body.Pose, body.Subtree(ball), d * lower);
            }
        }
    }
}
