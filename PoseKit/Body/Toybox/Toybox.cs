using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using PoseKit.Body.Climax;
using PoseKit.Body.Dps;
using PoseKit.Body.Fluids;
using PoseKit.Body.Remote;

namespace PoseKit.Body.Toybox;

/// <summary>One hand's toy as the player set it up (saved): which, its look and size, where the hand holds it, how it moves.</summary>
public sealed class ToySlot
{
    public int Kind { get; set; }
    /// Its colour; below 0: the kind's own.
    public float R { get; set; } = -1f;
    public float G { get; set; }
    public float B { get; set; }
    public float Length { get; set; } = 1f;
    public float Width { get; set; } = 1f;
    public float Flop { get; set; } = ToyDefs.Flop;
    public float Vibe { get; set; } = 0.6f;
    /// The hand moved from where a toy is held (arm lengths, the chest's frame), turned (degrees), the elbow pushed.
    public float MoveX { get; set; }
    public float MoveY { get; set; }
    public float MoveZ { get; set; }
    public float TurnX { get; set; }
    public float TurnY { get; set; }
    public float TurnZ { get; set; }
    public float ElbowX { get; set; }
    public float ElbowY { get; set; }
    public float Speed { get; set; } = 45f;
    public float DepthMin { get; set; } = 0.15f;
    public float DepthMax { get; set; } = 0.75f;
    public float Arch { get; set; } = 0.7f;
    public int Pattern { get; set; }

    public ToyDef Def => ToyDefs.All[Math.Clamp(Kind, 0, ToyDefs.All.Length - 1)];
    public Vector3 Colour => R < 0f ? Def.Colour : new Vector3(Math.Clamp(R, 0f, 1f), Math.Clamp(G, 0f, 1f), Math.Clamp(B, 0f, 1f));
}

/// <summary>A toy held this frame, as the hands and the stage need it. Mine: this player's (the spot is picked here, from
/// Targets); a partner's comes with its spot.</summary>
public sealed record ToyHeld(nint Owner, int Side, int Kind, Vector3 Colour, float Length, float Width, float Flop, float Vibe,
    Vector3 Move, Quaternion Turn, Vector3 Elbow, bool Motion, float Speed, float DepthMin, float DepthMax, float Arch, int Pattern,
    bool Mine, (nint Actor, int Spot)[] Targets, nint Target, int Spot, int End);

/// <summary>
/// The Toybox: a toy in each hand (dildo, double, tentacle, flared, sleeve, wand), held where the player puts the hand,
/// and with Motion on taken in and out of the nearest spot, their own or their partner's, or a sleeve up and down a shaft.
/// The toy sags out of the hand, curves into the spot and is felt as a shaft is: the same depth notes, so the hole opens,
/// the body jiggles and the sounds and moans follow. The wand buzzes on what its head is pressed to.
/// </summary>
/// <remarks>
/// Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ToyBox.cs (ApplyOneToy, WandTouches), numbers
/// kept. PoseKit's own: the toys are drawn with the stand-ins' tubes in one colour from each kind's numbers, since S&amp;G's
/// toy models are files that can't be copied; the hand is set with sliders, not gizmos; only the two in the pairing; a
/// partner's "not on me" setting instead of an ask each time; no hold deep or stronger buzz while the one it's in comes.
/// One event: `ty &lt;hand&gt; 0` (put away) or `ty &lt;hand&gt; 1 &lt;kind&gt; &lt;rrggbb&gt; &lt;length width flop vibe&gt; &lt;move xyz&gt; &lt;turn xyz&gt;
/// &lt;elbow xy&gt; &lt;motion&gt; &lt;speed min max arch pattern&gt; &lt;whose spot: - | 0 mine | 1 yours&gt; &lt;spot&gt; &lt;end&gt;`; profile key
/// `tb` ("0": no toys on me).
/// </remarks>
public sealed unsafe class Toybox : IStageGuest
{
    private const float TubeModel = 0.01f;
    private const int Samples = 25;

    private readonly Configuration config;
    private readonly BodyRegistry registry;
    private readonly StandIns pool;
    private readonly CumStage stage;
    private readonly DpsSessions dps;
    private readonly DpsState state;
    private readonly BodySync sync;
    private readonly DpsHands hands;
    private readonly WornToyStage worn;
    private readonly Func<(nint Actor, string Name)> partnerOf;
    private readonly Func<bool> paired;
    private readonly Random random = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    private sealed record Theirs(ToySlot Slot, bool Motion, int Whose, int Spot, int End);

    /// This player's hands: holding a toy, moving it.
    public readonly bool[] Held = new bool[2];
    public readonly bool[] Motion = new bool[2];

    private readonly Theirs?[] theirs = new Theirs?[2];
    // Watched bodies' toys (seen-by-others): who they are with, and each hand's.
    private readonly Dictionary<nint, (nint With, Theirs?[] Toys)> watchedToys = [];
    private readonly PerBody<bool> watchedAllows;
    private readonly string[] sent = ["0", "0"];
    private readonly double[] sentAt = new double[2];
    private readonly (nint Target, int Spot, int End)[] picks = new (nint, int, int)[2];
    private readonly Dictionary<nint, float> wandFelt = [];
    private volatile ToyHeld[] current = [];
    private nint self;
    private bool wasPaired, broken;
    // The member the toys in 	heirs are of: another one picked, they start from nothing.
    private nint theirsOf;

    public Toybox(Configuration config, BodyRegistry registry, StandIns pool, CumStage stage, DpsSessions dps, DpsState state, BodySync sync, DpsHands hands,
        WornToyStage worn, Func<(nint Actor, string Name)> partnerOf, Func<bool> paired)
    {
        this.config = config;
        this.registry = registry;
        this.pool = pool;
        this.stage = stage;
        this.dps = dps;
        this.state = state;
        this.sync = sync;
        this.hands = hands;
        this.worn = worn;
        this.partnerOf = partnerOf;
        this.paired = paired;
        stage.Third = this;
        hands.ToyHolds = () => current;
        watchedAllows = sync.AddProfileKey("tb", () => config.ToyboxOnMe ? null : "0", value => value != "0");
        // The picked member is with someone else now: their toys come as a watched body's from here on.
        sync.PartnerAway += () => theirs[0] = theirs[1] = null;
        sync.OnEvent("ty", PartnerToy);
        // For those watching (seen-by-others): the toys in this player's hands as the partner is told of them, and a
        // watched body's kept per body. This is the in-game Toybox only: nothing of a real toy is ever in it.
        sync.AddSharedState("ty", () =>
        {
            if (self == 0 || !config.ToyboxOn || (!Held[0] && !Held[1])) return null;
            var parts = new List<string>(2);
            for (var side = 0; side < 2; side++)
                if (Held[side]) parts.Add($"{side},{Line(side, self).Replace(' ', ',')}");
            return string.Join('/', parts);
        }, (who, with, value) =>
        {
            var toys = new Theirs?[2];
            if (value != null)
                foreach (var part in value.Split('/'))
                    if (ReadToy(part.Split(',')) is { Toy: { } toy } read) toys[read.Side] = toy;
            if (toys[0] == null && toys[1] == null) watchedToys.Remove(who);
            else watchedToys[who] = (with, toys);
        });
    }

    public bool Awake => !broken && current.Length > 0;

    /// Why a toy in this hand isn't on screen, in words; null while it is (or none is held). Any thread reads it.
    public string? NotShown(int side) => !Held[side & 1] ? null : broken ? "The Toybox stopped after an error (see the log); reload the plugin." : notShown[side & 1];

    private readonly string?[] notShown = new string?[2];
    private long loggedAt;

    /// The partner's own setting: a toy of this player's may go for their spots.
    public bool PartnerAllows => partnerOf().Actor is var partner && (partner == 0 || watchedAllows[partner]);

    public ToySlot Slot(int side)
    {
        if (config.ToyboxSlots is not { Length: 2 } || config.ToyboxSlots[0] == null || config.ToyboxSlots[1] == null) config.ToyboxSlots = [new ToySlot(), new ToySlot { Kind = 5 }];
        return config.ToyboxSlots[side & 1];
    }

    /// Where a hand's toy is going now, in words; null: nowhere.
    public string? GoingFor(int side)
    {
        (nint Target, int Spot, int End) pick;
        lock (picks) pick = picks[side & 1];
        if (pick.Target == 0 || !Held[side & 1]) return null;
        var whose = pick.Target == self ? "your" : partnerOf().Name is { Length: > 0 } n ? $"{n}'s" : "your partner's";
        return $"{whose} {pick.Spot switch { 0 => "pussy", 1 => "anus", 2 => "mouth", _ => "shaft" }}";
    }

    public void Take(int side, bool hold)
    {
        Held[side & 1] = hold && config.ToyboxOn;
        if (!hold) Motion[side & 1] = false;
    }

    /// Everything put away (`/posekit toybox stop`, the setting turned off).
    public void PutAway()
    {
        Held[0] = Held[1] = Motion[0] = Motion[1] = false;
    }

    /// Motion on a held toy, or on every held one (the quick key).
    public void ToggleMotion()
    {
        var any = (Held[0] && Motion[0]) || (Held[1] && Motion[1]);
        for (var side = 0; side < 2; side++) Motion[side] = Held[side] && !any;
        if (!Held[0] && !Held[1]) Plugin.ChatGui.Print("[PoseKit] No toy in hand: take one in /posekit toybox first.");
    }

    // ---------------------------------------------------------------- the framework tick

    private static string F(float value) => MathF.Round(value, 3).ToString("0.###", CultureInfo.InvariantCulture);

    private static float P(string[] args, int i, float fallback) =>
        i < args.Length && float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : fallback;

    private void PartnerToy(string[] args)
    {
        if (ReadToy(args) is { } read) theirs[read.Side] = read.Toy;
    }

    /// One hand's toy as sent: which hand, and the toy (null: put away). Null when it can't be read at all.
    private static (int Side, Theirs? Toy)? ReadToy(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[0], out var side) || side is < 0 or > 1) return null;
        if (args[1] != "1" || args.Length < 25) return (side, null);
        var slot = new ToySlot { Kind = Math.Clamp((int)P(args, 2, 0), 0, ToyDefs.All.Length - 1) };
        if (args[3].Length == 6 && uint.TryParse(args[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            (slot.R, slot.G, slot.B) = (((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
        slot.Length = Math.Clamp(P(args, 4, 1f), 0.3f, 3f);
        slot.Width = Math.Clamp(P(args, 5, 1f), 0.3f, 3f);
        slot.Flop = Math.Clamp(P(args, 6, ToyDefs.Flop), 0f, 4f);
        slot.Vibe = Math.Clamp(P(args, 7, 0f), 0f, 2f);
        (slot.MoveX, slot.MoveY, slot.MoveZ) = (Math.Clamp(P(args, 8, 0), -1f, 1f), Math.Clamp(P(args, 9, 0), -1f, 1f), Math.Clamp(P(args, 10, 0), -1f, 1f));
        (slot.TurnX, slot.TurnY, slot.TurnZ) = (Math.Clamp(P(args, 11, 0), -180f, 180f), Math.Clamp(P(args, 12, 0), -180f, 180f), Math.Clamp(P(args, 13, 0), -180f, 180f));
        (slot.ElbowX, slot.ElbowY) = (Math.Clamp(P(args, 14, 0), -2f, 2f), Math.Clamp(P(args, 15, 0), -2f, 2f));
        slot.Speed = Math.Clamp(P(args, 17, 45f), 5f, 240f);
        slot.DepthMin = Math.Clamp(P(args, 18, 0.15f), 0f, 1f);
        slot.DepthMax = Math.Clamp(P(args, 19, 0.75f), 0f, 1f);
        slot.Arch = Math.Clamp(P(args, 20, 0.7f), 0f, 1f);
        slot.Pattern = Math.Clamp((int)P(args, 21, 0), 0, ToyDefs.PatternNames.Length - 1);
        var whose = args[22] == "0" ? 0 : args[22] == "1" ? 1 : -1;
        var spot = (int)P(args, 23, -1);
        if (spot is not (0 or 1 or 2 or ToyDefs.SpotShaft)) whose = -1;
        return (side, new Theirs(slot, args[16] == "1", whose, spot, P(args, 24, 1) < 0 ? -1 : 1));
    }

    private string Line(int side, nint me)
    {
        if (!Held[side]) return "0";
        var s = Slot(side);
        var c = s.Colour;
        (nint Target, int Spot, int End) pick;
        lock (picks) pick = picks[side];
        var whose = !Motion[side] || pick.Target == 0 ? "-" : pick.Target == me ? "0" : "1";
        return string.Join(' ', "1", s.Kind.ToString(), $"{(int)(c.X * 255):x2}{(int)(c.Y * 255):x2}{(int)(c.Z * 255):x2}", F(s.Length), F(s.Width), F(s.Flop), F(s.Vibe),
            F(s.MoveX), F(s.MoveY), F(s.MoveZ), F(s.TurnX), F(s.TurnY), F(s.TurnZ), F(s.ElbowX), F(s.ElbowY), Motion[side] ? "1" : "0",
            F(s.Speed), F(s.DepthMin), F(s.DepthMax), F(s.Arch), s.Pattern.ToString(), whose, pick.Spot.ToString(), pick.End.ToString());
    }

    private static ToyHeld Make(nint owner, int side, ToySlot s, bool motion, bool mine, (nint, int)[] targets, nint target, int spot, int end)
    {
        const float rad = MathF.PI / 180f;
        var turn = Quaternion.CreateFromYawPitchRoll(s.TurnY * rad, s.TurnX * rad, s.TurnZ * rad);
        return new ToyHeld(owner, side, s.Kind, s.Colour, s.Length, s.Width, s.Flop, s.Vibe, new Vector3(s.MoveX, s.MoveY, s.MoveZ), turn,
            new Vector3(s.ElbowX, s.ElbowY, 0f), motion, s.Speed, s.DepthMin, s.DepthMax, s.Arch, s.Pattern, mine, targets, target, spot, end);
    }

    /// Every tick: the toys held now, this player's and the partner's, their bodies asked for, and what changed sent.
    public void Tick(nint me, BodyPipeline pipeline)
    {
        self = me;
        var isPaired = paired();
        if (isPaired != wasPaired)
        {
            // A new pairing hears of the toy in hand again; one that's over takes the partner's away.
            wasPaired = isPaired;
            sent[0] = sent[1] = "0";
            theirs[0] = theirs[1] = null;
        }
        if (!config.ToyboxOn || me == 0 || BodyRegistry.DrawnLalafell(me)) PutAway();
        var partner = isPaired ? partnerOf().Actor : 0;
        if (partner != 0 && BodyRegistry.DrawnLalafell(partner)) partner = 0;
        if (partner != theirsOf)
        {
            // Another member picked: told of the toy in hand, and theirs start from nothing.
            theirsOf = partner;
            sent[0] = sent[1] = "0";
            theirs[0] = theirs[1] = null;
        }
        var partnerAllows = partner == 0 || watchedAllows[partner];
        var list = new List<ToyHeld>();
        if (Held[0] || Held[1])
        {
            var targets = new List<(nint, int)>();
            void Add(nint who)
            {
                if (dps.Fingered(who) == true) targets.Add((who, 0));
                targets.Add((who, 1));
                targets.Add((who, 2));
                if (registry.HasPenis(who)) targets.Add((who, ToyDefs.SpotShaft));
            }
            Add(me);
            if (partner != 0 && partnerAllows) Add(partner);
            var all = targets.ToArray();
            for (var side = 0; side < 2; side++)
                if (Held[side]) list.Add(Make(me, side, Slot(side), Motion[side], true, all, 0, -1, 1));
        }
        if (partner != 0 && config.ToyboxOn)
            for (var side = 0; side < 2; side++)
            {
                if (theirs[side] is not { } t) continue;
                // Their own spot, or one of this player's, if toys may go on them.
                var target = t.Whose == 0 ? partner : t.Whose == 1 && config.ToyboxOnMe && me != 0 ? me : 0;
                list.Add(Make(partner, side, t.Slot, t.Motion && target != 0, false, config.ToyboxOnMe && me != 0 ? [(partner, 0), (me, 0)] : [(partner, 0)], target, t.Spot, t.End));
            }
        if (config.ToyboxOn && watchedToys.Count > 0)
            foreach (var (who, w) in watchedToys)
            {
                // The picked member's come by their events while they are with this player, by their state otherwise.
                if (who == me || (who == partner && (theirs[0] != null || theirs[1] != null)) || !sync.IsSeen(who) || !DpsState.Alive(who) || BodyRegistry.DrawnLalafell(who)) continue;
                // Their own spot, or one of the one they are with, if that one takes toys.
                var other = w.With == 0 || !DpsState.Alive(w.With) || BodyRegistry.DrawnLalafell(w.With) ? 0
                    : w.With == me ? config.ToyboxOnMe ? me : 0
                    : sync.IsSeen(w.With) && watchedAllows[w.With] ? w.With : 0;
                for (var side = 0; side < 2; side++)
                {
                    if (w.Toys[side] is not { } t) continue;
                    var target = t.Whose == 0 ? who : t.Whose == 1 ? other : 0;
                    list.Add(Make(who, side, t.Slot, t.Motion && target != 0, false, other != 0 ? [(who, 0), (other, 0)] : [(who, 0)], target, t.Spot, t.End));
                }
            }
        foreach (var held in list)
        {
            registry.Request(held.Owner);
            pipeline.Want(held.Owner);
            foreach (var (who, _) in held.Targets)
            {
                registry.Request(who);
                pipeline.Want(who);
            }
        }
        current = list.Count == 0 ? [] : list.ToArray();
        if (!isPaired) return;
        var now = clock.Elapsed.TotalSeconds;
        for (var side = 0; side < 2; side++)
        {
            var line = Line(side, me);
            if (line == sent[side] || now - sentAt[side] < 0.25) continue;
            sent[side] = line;
            sentAt[side] = now;
            var args = new List<string> { side.ToString() };
            args.AddRange(line.Split(' '));
            sync.SendEvent("ty", args.ToArray());
        }
    }

    // ---------------------------------------------------------------- the bone stage

    public void Step(double now, float dt)
    {
        var list = current;
        if (broken || list.Length == 0) return;
        try
        {
            wandFelt.Clear();
            var seen = 0;
            foreach (var held in list)
            {
                if (!hands.ToyRuns.TryGetValue((held.Owner, held.Side), out var run) || !ReferenceEquals(run.Held, held))
                {
                    if (held.Mine) notShown[held.Side] = "Waiting for the hand to be posed.";
                    continue;
                }
                if (!stage.Alive(held.Owner) || BodyRegistry.DrawnLalafell(held.Owner) || stage.BodyNow(held.Owner) is not { } body)
                {
                    if (held.Mine) notShown[held.Side] = "Your body isn't read yet.";
                    continue;
                }
                Place(held, run, body, Math.Clamp(dt, 0f, 0.1f));
                if (held.Mine)
                {
                    seen |= 1 << held.Side;
                    lock (picks) picks[held.Side] = run.Pick;
                }
            }
            lock (picks)
                for (var side = 0; side < 2; side++)
                    if ((seen & (1 << side)) == 0) picks[side] = default;
            foreach (var (actor, most) in wandFelt)
                if (stage.Alive(actor) && stage.BodyNow(actor) is { } on)
                    worn.Feel(actor, on, most, actor == self ? (config.RemoteToyShake ? config.RemoteToyShakeStrength : 0f) : 1f);
        }
        catch (Exception ex)
        {
            // Once is enough: off until the plugin is loaded again, the rest of the stage goes on.
            broken = true;
            Plugin.Log.Warning($"[body] toybox: {ex.Message}");
        }
    }

    /// A real DPS has this opening now: the toy's there to see, but it's the shaft that's felt.
    private bool Taken(nint actor, int spot)
    {
        foreach (var link in state.Links)
            if (link.Receiver == actor && (int)link.Spot == spot) return true;
        return false;
    }

    private void Place(ToyHeld toy, HeldToyRun run, Body body, float dt)
    {
        var def = ToyDefs.All[Math.Clamp(toy.Kind, 0, ToyDefs.All.Length - 1)];
        var lenM = Math.Clamp(toy.Length, 0.3f, 3f);
        var widM = Math.Clamp(toy.Width, 0.3f, 3f) * def.Thick;
        var bodyScale = MathF.Max(body.Size, 0.05f);
        float lenW = lenM * bodyScale, widW = widM * bodyScale;

        // The toy in the hand as the frame finally left it: gripped across the palm, or a one-sided one's base cupped.
        if (!hands.ToyInHand(body, toy.Side, def, lenM, widM * DpsHands.ToySwell(def, run), out var gripModel, out var axis, out var up, out var halfHand))
        {
            if (!run.HandKnown)
            {
                if (toy.Mine) notShown[toy.Side] = "The hand's bones couldn't be read.";
                return;
            }
            (gripModel, axis, up, halfHand) = (run.HandAt, run.HandAxis, run.HandUp, run.HalfHand);
        }
        var zHand = ToyDefs.HandZ(def, halfHand, lenM);
        var axisW = Bones.SafeNormal(body.DirToWorld(axis), Vector3.UnitY);
        var upW = Bones.SafeNormal(body.DirToWorld(up), Bones.SafeNormal(Vector3.Cross(axisW, Vector3.UnitX), Vector3.UnitY));
        upW = Bones.SafeNormal(upW - axisW * Vector3.Dot(upW, axisW), Vector3.UnitY);
        // Its underside on the palm, its top out.
        var baseTurn = FluidMath.TubeTurn(axisW, upW);
        var baseAt = body.ToWorld(gripModel) - axisW * (zHand * lenW);
        if (!float.IsFinite(baseAt.X + baseAt.Y + baseAt.Z + baseTurn.W)) return;

        // Its joints as it'd lie if it were hard (the tentacle curled), then bent as a shaft bends: its free end swinging
        // on a firm spring, sagging a little under its weight.
        var ends = def.Form == ToyForm.Double ? 2 : 1;
        var count = def.Joints;
        var step = def.Form == ToyForm.Sleeve ? def.Tip / (count - 1) : def.Tip / count;
        var tipPast = def.Form == ToyForm.Sleeve ? step * 0.5f : def.Tip - (count - 1) * step;
        var points = new Vector3[ends][];
        var turns = new Quaternion[ends][];
        var tips = new Vector3[ends];
        if (run.TipAt == null || run.TipAt.Length != ends)
        {
            run.TipAt = new Vector3[ends];
            run.TipSpeed = new Vector3[ends];
            run.TipWas = new Vector3[ends];
            Array.Fill(run.TipAt, new Vector3(float.NaN));
        }
        for (var e = 0; e < ends; e++)
        {
            var way = e == 0 ? 1f : -1f;
            var rigid = new Vector3[count + 1];
            var rigidTurn = new Quaternion[count + 1];
            var zs = new float[count + 1];
            var at = baseAt;
            var turn = baseTurn;
            for (var i = 0; i <= count; i++)
            {
                rigid[i] = at;
                zs[i] = way * (i < count ? i * step : (count - 1) * step + tipPast);
                if (i == count)
                {
                    rigidTurn[i] = turn;
                    break;
                }
                var length = i < count - 1 ? step : tipPast;
                // Each joint turned the way of the bit after it: the tentacle's curl a little more each one, past the hand.
                if (def.Curl != 0 && i * step >= zHand) turn = Quaternion.Normalize(turn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -def.Curl * length / def.Tip));
                rigidTurn[i] = turn;
                at += Vector3.Transform(Vector3.UnitZ * way, turn) * (length * lenW);
            }
            // Held, so hard: inside the hand, and the wand's handle.
            var pinned = new bool[count + 1];
            for (var i = 0; i <= count; i++)
            {
                var z = MathF.Abs(zs[i]);
                pinned[i] = def.Form switch
                {
                    ToyForm.Double => z <= halfHand / lenM,
                    ToyForm.Sleeve => MathF.Abs(zs[i] - def.Tip / 2) <= halfHand / lenM,
                    _ => zs[i] <= def.HandAt + 1e-4f || zs[i] <= def.RigidTo,
                };
            }
            if (Array.IndexOf(pinned, true) < 0) pinned[0] = true;
            var bent = new Vector3[count + 1];
            ToyShape.Bend(rigid, zs, pinned, bent, ref run.TipAt[e], ref run.TipSpeed![e], ref run.TipWas![e], def.Flop * toy.Flop, dt);
            points[e] = new Vector3[count];
            turns[e] = new Quaternion[count];
            for (var i = 0; i < count; i++)
            {
                points[e][i] = bent[i];
                var was = rigid[i + 1] - rigid[i];
                var nowWay = bent[i + 1] - bent[i];
                turns[e][i] = was.LengthSquared() > 1e-12f && nowWay.LengthSquared() > 1e-12f ? Quaternion.Normalize(Bones.FromTo(was, nowWay) * rigidTurn[i]) : rigidTurn[i];
            }
            tips[e] = bent[count];
        }

        // Into the spot: the leading end bent along its way in, as a body's shaft is.
        if (run.Weight > 0.01f && def.Form is ToyForm.Single or ToyForm.Double && run.Target != 0 && run.Spot is >= 0 and <= 2
            && hands.ToySpotWorld(stage.BodyNow, run.Target, run.Spot, out var entry, out var wayIn, out var midAt, out var insideAt))
        {
            var e = def.Form == ToyForm.Double && run.End < 0 ? 1 : 0;
            var first = 0;
            for (var i = 0; i < count; i++)
                if (i * step <= (def.Form == ToyForm.Double ? halfHand / lenM : def.HandAt + 1e-4f)) first = i;
            if (ToyShape.ArcInto(points[e], turns[e], ref tips[e], first, entry, wayIn, midAt, insideAt, run.WantInside, out var far, out var length, out var weight))
            {
                var inside = length - far;
                var girth = def.Radius / 0.0175f * toy.Width;
                // Felt as a shaft is, from a giver that's nobody: every reaction keys on the two and looks the bodies up.
                if (!Taken(run.Target, run.Spot))
                    state.NoteDepth(new DpsLink(-(toy.Owner + toy.Side + 1), run.Target, (Spot)run.Spot, dps.HoleOf(run.Target, (Spot)run.Spot), run.Spot == 1),
                        inside, weight, length, Bones.SafeNormal(wayIn, Vector3.UnitZ), entry, girth, dt);
                // Its free end carries on from the bend: pulled back out, it springs straight.
                run.TipAt[e] = Vector3.Lerp(run.TipAt[e], tips[e], weight);
                run.TipSpeed![e] *= 1 - weight;
            }
        }

        // The wand: its head buzzing; pressed on a spot, the one it's on feels it.
        if (def.Form == ToyForm.Wand && toy.Vibe > 0.01f)
        {
            var buzz = toy.Vibe;
            worn.Sound(toy.Owner, 200 + toy.Side, points[0][count - 1], Math.Clamp(buzz, 0f, 1f));
            var shake = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * (0.0016f * widW * buzz);
            for (var i = 0; i < count; i++)
            {
                var z = i * step;
                if (z >= ToyDefs.WandNeck - step) points[0][i] += shake * Math.Clamp((z - ToyDefs.WandNeck + step) / (2 * step), 0.3f, 1f);
            }
            var at = Math.Clamp((int)(def.HeadAt / step), 0, count - 2);
            var head = Vector3.Lerp(points[0][at], points[0][at + 1], Math.Clamp(def.HeadAt / step - at, 0f, 1f));
            WandTouches(toy, head, def.HeadRadius * widW, Math.Clamp(buzz, 0f, 2f));
        }

        // The sleeve: each ring on the shaft, snug round it; past the tip, back to its own size.
        if (def.Form == ToyForm.Sleeve)
        {
            if (run.Expand == null || run.Expand.Length != count) run.Expand = new float[count];
            var want = new float[count];
            Array.Fill(want, 1f);
            if (run.Weight > 0.01f && run.Shaft is { Count: >= 2 } && float.IsFinite(run.SleeveAt))
            {
                // The shaft as the frame left it, not as the hands' writer saw it.
                var shaft = hands.ToyShaftLine(stage.BodyNow, run.Target, out var lineNow, out _) ? lineNow : run.Shaft;
                var shaftLength = ToyShape.LineLength(shaft);
                var w = Bones.SmoothStep(Math.Clamp(run.Weight, 0f, 1f));
                for (var i = 0; i < count; i++)
                {
                    var along = run.SleeveAt + i * step * lenW;
                    ToyShape.LineAt(shaft, along, out var p, out var d);
                    points[0][i] = Vector3.Lerp(points[0][i], p, w);
                    var turnNow = turns[0][i];
                    turns[0][i] = Quaternion.Normalize(Quaternion.Slerp(turnNow, Bones.FromTo(Vector3.Transform(Vector3.UnitZ, turnNow), d) * turnNow, w));
                    if (along > -0.004f && along < shaftLength + 0.002f)
                    {
                        // Narrower round the head's tip.
                        var radius = run.ShaftRadius * (along > shaftLength - 0.015f ? 0.9f : 1f);
                        want[i] = 1f + (Math.Clamp(radius * 0.95f / (ToyDefs.SleeveInner * widW), 0.7f, 4f) - 1f) * w;
                    }
                }
                ToyShape.LineAt(shaft, run.SleeveAt + ((count - 1) * step + tipPast) * lenW, out var past, out _);
                tips[0] = Vector3.Lerp(tips[0], past, w);
                // The one in it feels the strokes, as a hand's.
                if (run.Weight > 0.5f && shaftLength > 0.01f)
                    state.NoteHand(new DpsHand(run.Target, toy.Owner, toy.Side, Math.Clamp(run.SleeveAt / shaftLength, 0f, 1f), toy.Speed, points[0][count / 2], false, false, dt));
            }
            // Each ring a little like its neighbours; eased, not snapped.
            for (var i = 0; i < count; i++)
            {
                var near = want[i] * 0.6f + 0.2f * ((i > 0 ? want[i - 1] : want[i]) + (i < count - 1 ? want[i + 1] : want[i]));
                run.Expand[i] = run.Expand[i] <= 0 ? near : run.Expand[i] + (near - run.Expand[i]) * Math.Clamp(dt * 14f, 0f, 1f);
            }
        }

        Draw(toy, run, def, points, turns, tips, baseAt, baseTurn, step, tipPast, lenW, widW);
    }

    /// The wand's head against everyone it may be felt by: the pussy round its opening, a shaft anywhere along it, the
    /// breasts and nipples, the balls. How near, by each part's own reach, times how strong it buzzes.
    private void WandTouches(ToyHeld toy, Vector3 head, float headRadius, float buzz)
    {
        var who = new List<nint>();
        foreach (var (actor, _) in toy.Targets)
            if (!who.Contains(actor)) who.Add(actor);
        var strength = buzz <= 0.01f ? 0f : Math.Clamp(0.3f + 0.45f * buzz, 0f, 1f);
        foreach (var actor in who)
        {
            if (!stage.Alive(actor) || BodyRegistry.DrawnLalafell(actor) || stage.BodyNow(actor) is not { } on) continue;
            var size = MathF.Max(on.Size, 0.3f);
            var most = 0f;
            float Near(float distance, float area) => distance <= headRadius ? 1f : Math.Clamp(1f - (distance - headRadius) / (area * size), 0f, 1f);
            if (dps.Fingered(actor) == true && hands.ToySpotWorld(stage.BodyNow, actor, 0, out var entry, out _, out _, out _))
                most = MathF.Max(most, Near(Vector3.Distance(head, entry), ToyDefs.WandPussy));
            if (hands.ToyShaftLine(stage.BodyNow, actor, out var line, out var radius))
            {
                var least = float.MaxValue;
                for (var i = 1; i < line.Count; i++) least = MathF.Min(least, ToyShape.ToSegment(head, line[i - 1], line[i]));
                most = MathF.Max(most, Near(least - radius, ToyDefs.WandShaft));
            }
            if (BodySpots.Breasts(on, out var left, out var right, out var breast))
                for (var side = 0; side < 2; side++)
                {
                    var near = Near(Vector3.Distance(head, on.ToWorld(side == 0 ? left : right)) - breast * 0.5f * size, ToyDefs.WandBreast);
                    if (hands.BreastSkinSpot(on, side, out var nipple, out _)) near = MathF.Max(near, Near(Vector3.Distance(head, on.ToWorld(nipple)), ToyDefs.WandBreast));
                    most = MathF.Max(most, near);
                }
            if (registry.HasPenis(actor))
                foreach (var name in new[] { "iv_kintama_phys_l", "iv_kintama_phys_r" })
                    if (on.Read(name, out var ball, out _))
                        most = MathF.Max(most, Near(Vector3.Distance(head, on.ToWorld(ball)) - ToyDefs.WandBall * size, ToyDefs.WandBalls));
            if (most <= 0.01f) continue;
            var felt = Bones.SmoothStep(most) * strength;
            wandFelt[actor] = wandFelt.TryGetValue(actor, out var had) ? MathF.Max(had, felt) : felt;
        }
    }

    /// The toy drawn: one line through its joints (the double: end to end), as thick along it as its kind is, in the
    /// stand-in's six tubes; a ball rounding off each end, a disc for a base.
    private void Draw(ToyHeld toy, HeldToyRun run, ToyDef def, Vector3[][] points, Quaternion[][] turns, Vector3[] tips, Vector3 baseAt, Quaternion baseTurn,
        float step, float tipPast, float lenW, float widW)
    {
        var c = toy.Colour;
        var key = $"toybox|{toy.Owner:X}|{toy.Side}|{(int)(c.X * 255):x2}{(int)(c.Y * 255):x2}{(int)(c.Z * 255):x2}";
        var standIn = pool.Get(key, c, StandInShape.Toy);
        if (standIn is not { Ready: true })
        {
            if (toy.Mine) notShown[toy.Side] = standIn == null ? "Too many fluids and toys on screen at once." : $"Its model is being made ({standIn.Status}).";
            return;
        }
        if (!standIn.Begin(pool, baseAt, 2f, WornToyStage.Solid))
        {
            if (toy.Mine) notShown[toy.Side] = $"Its model can't be drawn with now ({standIn.Status}{(standIn.Meddled is { Length: > 0 } m ? "; " + m : "")}).";
            return;
        }
        if (toy.Mine) notShown[toy.Side] = null;
        var count = points[0].Length;
        var at = new List<Vector3>();
        var wide = new List<float>();
        var tops = new List<Vector3>();
        void Joint(int e, int i)
        {
            var tip = i >= count;
            var z = tip ? (count - 1) * step + tipPast : i * step;
            at.Add(tip ? tips[e] : points[e][i]);
            var swell = def.Form == ToyForm.Sleeve && run.Expand is { } ex && !tip && ex[i] > 0 ? ex[i] : def.Form == ToyForm.Sleeve && run.Expand is { } last ? MathF.Max(last[^1], 0.7f) : 1f;
            wide.Add(MathF.Max(ToyDefs.Profile(def, z), 0.0015f) * widW * swell);
            tops.Add(Vector3.Transform(Vector3.UnitY, turns[e][Math.Min(i, count - 1)]));
        }
        if (points.Length > 1)
            for (var i = count; i >= 1; i--) Joint(1, i);
        for (var i = 0; i <= count; i++) Joint(0, i);
        var n = at.Count;
        var reach = new float[n];
        for (var i = 1; i < n; i++) reach[i] = reach[i - 1] + Vector3.Distance(at[i], at[i - 1]);
        var total = reach[n - 1];
        if (total < 0.005f || !float.IsFinite(total))
        {
            standIn.End();
            return;
        }
        var k = 1;
        var line = new Vector3[Samples];
        var thick = new float[Samples];
        var top = new Vector3[Samples];
        for (var j = 0; j < Samples; j++)
        {
            var s = total * j / (Samples - 1);
            while (k < n - 1 && reach[k] < s) k++;
            var span = reach[k] - reach[k - 1];
            var u = span > 1e-7f ? Math.Clamp((s - reach[k - 1]) / span, 0f, 1f) : 0f;
            line[j] = Vector3.Lerp(at[k - 1], at[k], u);
            thick[j] = wide[k - 1] + (wide[k] - wide[k - 1]) * u;
            top[j] = Vector3.Lerp(tops[k - 1], tops[k], u);
        }
        // Each tube's last ring is the next one's first: both are put, or a tube's end stays folded away at the base.
        for (var tube = 0; tube < StandInShape.Toy.Tubes; tube++)
            for (var ring = 0; ring < StandIns.TubePoints; ring++)
            {
                var j = Math.Min(tube * (StandIns.TubePoints - 1) + ring, Samples - 1);
                var along = Bones.SafeNormal(line[Math.Min(j + 1, Samples - 1)] - line[Math.Max(j - 1, 0)], Vector3.UnitZ);
                var turn = FluidMath.TubeTurn(along, Bones.SafeNormal(top[j] - along * Vector3.Dot(top[j], along), Vector3.UnitY));
                standIn.Tube(tube, ring, line[j], turn, thick[j] / TubeModel);
            }
        // What was drawn where, every few seconds: for a toy that can't be seen.
        if (Environment.TickCount64 - loggedAt > 4000)
        {
            loggedAt = Environment.TickCount64;
            float least = float.MaxValue, most = 0f;
            foreach (var t in thick) (least, most) = (MathF.Min(least, t), MathF.Max(most, t));
            var owner = stage.BodyNow(toy.Owner);
            Plugin.Log.Debug($"[body] toybox draw {key}: {def.Name}, base {baseAt:0.00}, owner at {owner?.RootAt ?? default:0.00} size {owner?.Size ?? 0:0.00}, " +
                                   $"line {line[0]:0.00} to {line[Samples - 1]:0.00}, {total * 100:0.0} cm long, {least * 1000:0.0} to {most * 1000:0.0} mm thick, stand-in {standIn.Status}");
        }
        if (def.Form != ToyForm.Sleeve)
        {
            // Rounded off: a ball in each free end, a little short of it.
            var round = thick[Samples - 2];
            standIn.Blob(0, Vector3.Lerp(line[Samples - 1], line[Samples - 2], 0.6f), Quaternion.Identity, new Vector3(round / TubeModel));
            if (points.Length > 1) standIn.Blob(1, Vector3.Lerp(line[0], line[1], 0.6f), Quaternion.Identity, new Vector3(thick[1] / TubeModel));
            else if (def.Cup > 0f)
            {
                // The base a one-sided one stands on.
                var deep = MathF.Max(def.Bottom * lenW * 0.5f, 0.003f * lenW);
                standIn.Blob(1, baseAt - Vector3.Transform(Vector3.UnitZ, baseTurn) * deep, baseTurn, new Vector3(def.Cup * widW, def.Cup * widW, deep) / TubeModel);
            }
            else standIn.Blob(1, line[0], Quaternion.Identity, new Vector3(thick[0] / TubeModel));
        }
        standIn.End();
    }
}
