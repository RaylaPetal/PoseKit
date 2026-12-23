using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Climax;
using PoseKit.Body.Dps;
using PoseKit.Body.Fluids;
using PoseKit.Body.Reactions;
using PoseKit.Body.Sounds;

namespace PoseKit.Body.Remote;

/// <summary>
/// The worn toys on the body: each buzzing player's vibrator, plug, shaft ring and nipple clamps put where the frame
/// finally left the body (a guest of the cum's stage, after every bone writer), shaking with how strong they are; and
/// the body with them: the flesh quivering, the body trembling, a moan and the face on the stronger moments, a free
/// hand to the strongest toy.
/// </summary>
/// <remarks>
/// Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): RemoteToyProps.cs (where each toy sits, the
/// buzz, ToyReact) and RemoteToy.cs's UpdateRemoteHands, numbers kept. PoseKit's own: the toys are drawn with the
/// stand-ins' tubes and balls in one colour, since S&amp;G's toy models are files that can't be copied. The vibrator is
/// S&amp;G's curved one on its own joints (handle out, tip in, bent along the way in), drawn as one tube through five of
/// them; the ring sits on the bone line at the measured width (S&amp;G's fallback; it reads the skin's ring first). A worn
/// item standing in for a toy isn't done, nor a toy's spin.
/// </remarks>
public sealed unsafe class WornToyStage : IStageGuest
{
    // A plug's bulb is 5.5 cm on a usual body; the ring and cords 3.5 and 1.2 mm thick.
    /// S&amp;G's vibrator, a curved one: its joints from the handle's end and its tip (metres at size 1), and how far in
    /// at the deepest.
    private static readonly Vector3[] VibeJoints =
    [
        new(0f, 0f, 0f), new(0f, 0f, 0.01273f), new(0f, 0f, 0.02547f), new(0f, 0f, 0.0382f), new(0f, 0f, 0.05093f), new(0f, 0f, 0.06367f),
        new(0f, 0f, 0.0764f), new(0f, 0f, 0.08913f), new(0f, 0f, 0.10187f), new(0f, 0.00008f, 0.1146f), new(0f, 0.00119f, 0.12733f),
        new(0f, 0.00358f, 0.14007f), new(0f, 0.00726f, 0.1528f), new(0f, 0.01222f, 0.16553f), new(0f, 0.01847f, 0.17827f),
    ];
    private static readonly Vector3 VibeTip = new(0f, 0.026f, 0.191f);
    private const float VibeIn = 0.10f;
    private const float VibeRadius = 0.013f, PlugLength = 0.055f, PlugFlange = 0.0086f, RingAlong = 0.06f, RingThick = 0.0035f, CordThick = 0.0012f;
    private const float TubeModel = 0.01f;
    /// How solid a toy's stand-in is shown. Being found out in game: fully solid it wasn't drawn at all.
    internal static float Solid = 0.5f;
    private const double PieceEvery = 1.0;

    private readonly Configuration config;
    private readonly BodyRegistry registry;
    private readonly StandIns pool;
    private readonly CumStage stage;
    private readonly DpsSessions dps;
    private readonly DpsState state;
    private readonly BodyReactions reactions;
    private readonly BodySounds sounds;
    private readonly ToyRemote remote;
    private readonly DpsHands hands;
    private readonly Random random = new();

    private sealed class Shake
    {
        public double NextQuiver, NextTremble, NextMoan, NextFace;
        public float MostWas;
    }

    private sealed class HandRule
    {
        public double StrongSince = -1, QuietSince = -1;
        public int Toy = -1;
    }

    private readonly Dictionary<nint, Shake> shakes = new();
    private readonly Dictionary<(nint, int), double> pieceNext = new();
    private readonly Dictionary<nint, HandRule> handRules = new();
    // Who has a hand on which toy (the framework tick decides, the hands' writer reads).
    private readonly ConcurrentDictionary<nint, int> handOn = new();
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private bool broken;

    public WornToyStage(Configuration config, BodyRegistry registry, StandIns pool, CumStage stage, DpsSessions dps, DpsState state, BodyReactions reactions,
        BodySounds sounds, ToyRemote remote, DpsHands hands)
    {
        this.config = config;
        this.registry = registry;
        this.pool = pool;
        this.stage = stage;
        this.dps = dps;
        this.state = state;
        this.reactions = reactions;
        this.sounds = sounds;
        this.remote = remote;
        this.hands = hands;
        stage.More = this;
        hands.ToyOwners = list =>
        {
            foreach (var who in handOn.Keys) list.Add(who);
        };
        hands.ToyHelp = HandSpot;
    }

    public bool Awake => !broken && remote.Runs.Length > 0;

    // ---------------------------------------------------------------- the framework tick

    /// Every tick, after the remote's: the bodies asked for, and the hand to the toy buzzing hardest (S&amp;G: once it's
    /// been strong for 0.6 s; let go once it's been quiet for 1.5 s).
    public void Tick(BodyPipeline pipeline)
    {
        var runs = remote.Runs;
        var now = clock.Elapsed.TotalSeconds;
        foreach (var who in new List<nint>(handRules.Keys))
            if (!Array.Exists(runs, r => r.Actor == who))
            {
                handRules.Remove(who);
                handOn.TryRemove(who, out _);
            }
        foreach (var run in runs)
        {
            registry.Request(run.Actor);
            pipeline.Want(run.Actor);
            if (!handRules.TryGetValue(run.Actor, out var rule)) handRules[run.Actor] = rule = new HandRule();
            var allowed = run.Set.Hands && run.Active;
            var most = allowed ? run.Most : 0f;
            if (rule.Toy >= 0)
            {
                if (most < 0.2f)
                {
                    if (rule.QuietSince < 0) rule.QuietSince = now;
                }
                else rule.QuietSince = -1;
                if (!allowed || run.Set.Toys[rule.Toy] == null || (rule.QuietSince >= 0 && now - rule.QuietSince > 1.5))
                {
                    (rule.Toy, rule.QuietSince, rule.StrongSince) = (-1, -1, -1);
                    handOn.TryRemove(run.Actor, out _);
                }
                continue;
            }
            if (most < 0.55f)
            {
                rule.StrongSince = -1;
                continue;
            }
            if (rule.StrongSince < 0)
            {
                rule.StrongSince = now;
                continue;
            }
            if (now - rule.StrongSince < 0.6) continue;
            var strongest = 0;
            for (var i = 1; i < RemotePatterns.Count; i++)
                if (run.Felt[i] > run.Felt[strongest]) strongest = i;
            (rule.Toy, rule.QuietSince) = (strongest, -1);
            handOn[run.Actor] = strongest;
        }
    }

    /// Where a hand goes for a toy, on the wearer's own body (model space): the vibrator's spot when it's the pussy, the
    /// shaft for the ring, a breast for the clamps, a butt cheek for the rest (S&amp;G's RemoteHandTarget). The bone thread.
    private (Vector3 Local, Vector3 Normal, float Cup)? HandSpot(Body body, int side)
    {
        if (!handOn.TryGetValue(body.Actor, out var toy)) return null;
        WornSet? set = null;
        foreach (var run in remote.Runs)
            if (run.Actor == body.Actor) set = run.Set;
        if (set == null) return null;
        switch (toy)
        {
            case RemotePatterns.Vibe when set.Toys[toy] is { } vibe && VibeSpot(body.Actor, vibe) == Spot.Pussy:
                if (BodySpots.World(body, Spot.Pussy, dps.HoleOf(body.Actor, Spot.Pussy), out var at, out var way, out _, out _))
                    return (body.ToModel(at - way * (0.01f * body.Size)), Bones.SafeNormal(body.DirToModel(-way), Vector3.UnitZ), 0f);
                break;
            case RemotePatterns.Ring when Shaft(body, set.Toys[toy], out var centre, out var along, out var radius):
            {
                var up = Vector3.UnitY - along * Vector3.Dot(Vector3.UnitY, along);
                up = Bones.SafeNormal(body.DirToModel(up), Vector3.UnitY);
                return (body.ToModel(centre) + up * (radius / body.Size), up, 0f);
            }
            case RemotePatterns.Clamps:
                if (Nipple(body, side, out var nipple, out var facing)) return (body.ToModel(nipple), Bones.SafeNormal(body.DirToModel(facing), Vector3.UnitZ), 0.3f);
                break;
        }
        return Slaps.Slaps.Place(body, side, out var cheek) ? (cheek.Centre, cheek.Outward, 0f) : null;
    }

    // ---------------------------------------------------------------- the bone stage

    public void Step(double now, float dt)
    {
        var runs = remote.Runs;
        if (broken || runs.Length == 0)
        {
            if (shakes.Count > 0) shakes.Clear();
            return;
        }
        try
        {
            foreach (var run in runs)
            {
                if (!stage.Alive(run.Actor) || BodyRegistry.DrawnLalafell(run.Actor) || stage.BodyNow(run.Actor) is not { } body) continue;
                Draw(run, body);
                if (run.Active) React(run, body);
            }
            if (pieceNext.Count > 64) pieceNext.Clear();
        }
        catch (Exception ex)
        {
            // Once is enough: off until the plugin is loaded again, the rest of the stage goes on.
            broken = true;
            Plugin.Log.Warning($"[body] worn toys: {ex.Message}");
        }
    }

    private Vector3 Buzz(float felt, float size) =>
        new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1) * (0.0016f * Math.Clamp(felt, 0f, 1f) * size);

    private static float SizeOf(Body body, WornToy toy, float by = 1f) => Math.Clamp(body.Size * Math.Clamp(toy.Size, 0.3f, 3f) * by, 0.1f, 4f);

    /// Where a vibrator really sits: the anus when set there, or when there's no pussy.
    private Spot VibeSpot(nint actor, WornToy vibe) => vibe.Spot == 1 || registry.HasPenis(actor) ? Spot.Anus : Spot.Pussy;

    /// A real DPS has this opening now: no toy in it (S&amp;G's SpotTaken).
    private bool Taken(nint actor, Spot spot)
    {
        foreach (var link in state.Links)
            if (link.Receiver == actor && link.Spot == spot) return true;
        return false;
    }

    private void Draw(ToyRun run, Body body)
    {
        var set = run.Set;
        var c = set.Colour;
        var key = $"toy|{run.Actor:X}|{(int)(c.X * 255):x2}{(int)(c.Y * 255):x2}{(int)(c.Z * 255):x2}";
        var standIn = pool.Get(key, c, StandInShape.Toy);
        if (standIn is not { Ready: true } || !body.Read("j_kosi", out var hips, out _) || !standIn.Begin(pool, body.ToWorld(hips), 2f, Solid)) return;
        var bodyUp = Bones.SafeNormal(body.DirToWorld(Vector3.UnitY), Vector3.UnitY);
        var at0 = body.RootAt + bodyUp * (0.9f * body.Size);

        if (set.Toys[RemotePatterns.Vibe] is { } vibe && VibeSpot(run.Actor, vibe) is var spot && !Taken(run.Actor, spot) &&
            BodySpots.World(body, spot, dps.HoleOf(run.Actor, spot), out var opening, out var way, out var midAt, out var insideAt))
        {
            var felt = run.Felt[RemotePatterns.Vibe];
            var size = Math.Clamp(MathF.Max(body.Size, 0.3f) * Math.Clamp(vibe.Size, 0.3f, 3f) * 0.85f, 0.2f, 4f);
            way = Bones.SafeNormal(way, Vector3.UnitZ);
            var bodyFront = Bones.SafeNormal(body.DirToWorld(Vector3.UnitZ), Vector3.UnitZ);
            // Laid reach it the same way round every time: its curve toward the head (the front for the pussy, the back
            // for the anus).
            var wantUp = MathF.Abs(Vector3.Dot(way, bodyUp)) > 0.7f ? (spot == Spot.Anus ? -bodyFront : bodyFront) : bodyUp;
            var lie = FluidMath.TubeTurn(way, wantUp);
            var entry = opening + Vector3.Transform(new Vector3(vibe.OffsetX, vibe.OffsetY, 0f) * body.Size, lie);
            // A little wobble round itself with the buzz.
            var baseTurn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(way, (random.NextSingle() * 2 - 1) * 0.05f * felt) * lie);
            var depth = -0.005f * size + Math.Clamp(vibe.Depth, 0f, 1f) * VibeIn * size + vibe.OffsetZ * body.Size;
            // Its tip that far in, so the handle stays out.
            var baseAt = entry + way * depth + Buzz(felt, size) - Vector3.Transform(new Vector3(0f, 0f, VibeTip.Z) * size, baseTurn);
            var joints = VibeJoints.Length;
            var points = new Vector3[joints];
            var turns = new Quaternion[joints];
            for (var i = 0; i < joints; i++)
            {
                points[i] = baseAt + Vector3.Transform(VibeJoints[i] * size, baseTurn);
                turns[i] = baseTurn;
            }
            var tipAt = baseAt + Vector3.Transform(VibeTip * size, baseTurn);
            // The bend (S&G's, as the shaft's): reach the way in, what's past the end of the room pushed into itself.
            var reach = new float[joints];
            for (var i = 1; i < joints; i++) reach[i] = reach[i - 1] + Vector3.Distance(points[i], points[i - 1]);
            var tip = Vector3.Distance(tipAt, points[joints - 1]);
            var length = reach[joints - 1] + tip;
            var far = Vector3.Distance(entry, points[0]);
            if (length > 0.01f && far > 1e-4f && float.IsFinite(far))
            {
                var weight = Bones.SmoothStep(Math.Clamp((2.2f * length - far) / (0.95f * length), 0f, 1f));
                reactions.ToyNote(run.Actor, spot, length - far, 1f, weight);
                Vector3[] line = [points[0], entry, midAt, insideAt];
                var room = far + Vector3.Distance(midAt, entry);
                for (var i = 0; i < joints && weight > 0.001f; i++)
                {
                    var end = i < joints - 1 ? reach[i + 1] : reach[i] + tip;
                    // The handle, out of it: left straight.
                    if (end <= far * 0.98f) continue;
                    var now = (i < joints - 1 ? points[i + 1] : tipAt) - points[i];
                    var want = DpsMath.Path(line, length * 0.22f, DpsMath.Pushed(end, room, weight)) - points[i];
                    if (now.LengthSquared() < 1e-10f || want.LengthSquared() < 1e-10f) continue;
                    var bend = Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(now, want), weight);
                    for (var j = i + 1; j < joints; j++) points[j] = points[i] + Vector3.Transform(points[j] - points[i], bend);
                    tipAt = points[i] + Vector3.Transform(tipAt - points[i], bend);
                    for (var j = i; j < joints; j++) turns[j] = Quaternion.Normalize(bend * turns[j]);
                    var span = end - reach[i];
                    if (span < 1e-5f || end <= room) continue;
                    var kept = Math.Clamp((DpsMath.Pushed(end, room, weight) - DpsMath.Pushed(reach[i], room, weight)) / span, 0.02f, 1f);
                    var slide = ((i < joints - 1 ? points[i + 1] : tipAt) - points[i]) * (kept - 1);
                    for (var j = i + 1; j < joints; j++) points[j] += slide;
                    tipAt += slide;
                }
            }
            // Drawn as one tube through five of its points: the handle's end, three reach it and the tip.
            float[] wide = [0.9f, 1f, 1f, 1.05f, 0.75f];
            for (var ring = 0; ring < StandIns.TubePoints; ring++)
            {
                var last = ring == StandIns.TubePoints - 1;
                var k = Math.Min(ring * (joints - 1) / (StandIns.TubePoints - 1), joints - 1);
                standIn.Tube(0, ring, last ? tipAt : points[k], turns[last ? joints - 1 : k], VibeRadius * size * wide[ring] / TubeModel);
            }
            Sound(run.Actor, RemotePatterns.Vibe, at0, felt);
        }

        if (set.Toys[RemotePatterns.Plug] is { } plug && !Taken(run.Actor, Spot.Anus) &&
            BodySpots.World(body, Spot.Anus, dps.HoleOf(run.Actor, Spot.Anus), out var anus, out var inWay, out _, out _))
        {
            var felt = run.Felt[RemotePatterns.Plug];
            var size = SizeOf(body, plug);
            var frame = FluidMath.TubeTurn(inWay, bodyUp);
            var at = anus - inWay * (PlugFlange * size) + Vector3.Transform(plug.Offset * body.Size, frame) + Buzz(felt, size);
            // The flange flat on the skin, a thin neck through, the bulb in.
            standIn.Blob(0, at, frame, new Vector3(1.9f, 1.9f, 0.3f) * size);
            float[] wide = [0.005f, 0.005f, 0.014f, 0.016f, 0.007f];
            for (var ring = 0; ring < StandIns.TubePoints; ring++)
                standIn.Tube(1, ring, at + inWay * (PlugLength * size * ring / (StandIns.TubePoints - 1)), frame, wide[ring] * size / TubeModel);
            reactions.ToyNote(run.Actor, Spot.Anus, 0.03f * size, 1.3f);
            Sound(run.Actor, RemotePatterns.Plug, at0, felt);
        }

        if (set.Toys[RemotePatterns.Ring] is { } ring0 && Shaft(body, ring0, out var centre, out var along, out var radius))
        {
            var felt = run.Felt[RemotePatterns.Ring];
            var thick = RingThick * body.Size;
            var frame = FluidMath.TubeTurn(along, bodyUp);
            var middle = centre + Vector3.Transform(new Vector3(ring0.OffsetX, ring0.OffsetY, 0f) * body.Size, frame) + Buzz(felt, body.Size);
            Vector3 across = Vector3.Transform(Vector3.UnitX, frame), up = Vector3.Transform(Vector3.UnitY, frame);
            var round = radius * 1.04f * Math.Clamp(ring0.Size, 0.3f, 3f) + thick;
            // Two halves, a point every 45 degrees, each tube's ends meeting the other's.
            for (var half = 0; half < 2; half++)
                for (var ring = 0; ring < StandIns.TubePoints; ring++)
                {
                    var angle = MathF.PI * (half + ring / (float)(StandIns.TubePoints - 1));
                    var spoke = across * MathF.Cos(angle) + up * MathF.Sin(angle);
                    var tangent = -across * MathF.Sin(angle) + up * MathF.Cos(angle);
                    standIn.Tube(2 + half, ring, middle + spoke * round, FluidMath.TubeTurn(tangent, spoke), thick / TubeModel);
                }
            Sound(run.Actor, RemotePatterns.Ring, at0, felt);
        }

        if (set.Toys[RemotePatterns.Clamps] is { } clamps && Nipple(body, 0, out var left, out var leftOut) && Nipple(body, 1, out var right, out var rightOut))
        {
            var felt = run.Felt[RemotePatterns.Clamps];
            var size = SizeOf(body, clamps);
            var bodyLeft = Bones.SafeNormal(body.DirToWorld(Vector3.UnitX), Vector3.UnitX);
            var ends = new Vector3[2];
            for (var s = 0; s < 2; s++)
            {
                var outWay = s == 0 ? leftOut : rightOut;
                var frame = FluidMath.TubeTurn(outWay, bodyUp);
                var at = (s == 0 ? left : right) + (s == 0 ? bodyLeft : -bodyLeft) * (clamps.OffsetX * body.Size)
                         + Vector3.Transform(new Vector3(0f, clamps.OffsetY, clamps.OffsetZ) * body.Size, frame) + outWay * (0.005f * size) + Buzz(felt, size);
                standIn.Blob(1 + s, at, frame, new Vector3(0.45f, 0.45f, 0.9f) * size);
                ends[s] = at - bodyUp * (0.006f * size);
            }
            // The cord hanging between them (S&G's sag: a quarter of the span and a little).
            var span = Vector3.Distance(ends[0], ends[1]);
            var sag = 0.25f * span + 0.012f * size;
            for (var ring = 0; ring < StandIns.TubePoints; ring++)
            {
                var u = ring / (float)(StandIns.TubePoints - 1);
                var p = Vector3.Lerp(ends[0], ends[1], u) - bodyUp * (sag * 4f * u * (1f - u));
                var slope = Bones.SafeNormal(ends[1] - ends[0] - bodyUp * (sag * 4f * (1f - 2f * u)), -bodyLeft);
                standIn.Tube(5, ring, p, FluidMath.TubeTurn(slope, bodyUp), CordThick * size / TubeModel);
            }
            Sound(run.Actor, RemotePatterns.Clamps, at0, felt);
        }
        standIn.End();
    }

    /// The shaft's cross-section where a ring sits (world): a penis shown only. S&amp;G reads the skin's ring there; here
    /// it's the erect chain's line and the shaft as it was measured.
    private bool Shaft(Body body, WornToy? ring, out Vector3 centre, out Vector3 along, out float radius)
    {
        centre = along = default;
        radius = 0f;
        if (ring == null || !registry.HasPenis(body.Actor) || !DpsState.Chain(body, out var chain, out _) || chain.Length < 2) return false;
        var points = new Vector3[chain.Length];
        var length = 0f;
        for (var i = 0; i < chain.Length; i++)
        {
            if (!body.Read(chain[i], out var p, out _)) return false;
            points[i] = body.ToWorld(p);
            if (i > 0) length += Vector3.Distance(points[i], points[i - 1]);
        }
        if (length < 0.02f) return false;
        var want = Math.Clamp(RingAlong + ring.OffsetZ * body.Size / length, 0f, 0.92f) * length;
        for (var i = 1; i < points.Length; i++)
        {
            var step = Vector3.Distance(points[i], points[i - 1]);
            if (want > step && i < points.Length - 1)
            {
                want -= step;
                continue;
            }
            along = Bones.SafeNormal(points[i] - points[i - 1], Vector3.UnitZ);
            centre = points[i - 1] + along * MathF.Min(want, step);
            break;
        }
        var measured = registry.MeasuredRadius(body.Actor);
        radius = Math.Clamp(measured > 0.002f ? measured * body.Size : 0.018f * body.Size, 0.008f * body.Size, 0.05f * body.Size);
        return float.IsFinite(centre.X + centre.Y + centre.Z);
    }

    /// A nipple (world) and the way it points: the breast's front on its skin, the bone's guess until the skin is read.
    private bool Nipple(Body body, int side, out Vector3 at, out Vector3 outWay)
    {
        at = outWay = default;
        if (hands.BreastSkinSpot(body, side, out var spot, out var facing))
        {
            // The hand's spot is a little above the tip (the palm over it): back down to it.
            at = body.ToWorld(spot - Vector3.UnitY * 0.012f);
            outWay = Bones.SafeNormal(body.DirToWorld(facing), Vector3.UnitZ);
            return float.IsFinite(at.X + at.Y + at.Z);
        }
        if (!BodySpots.Breasts(body, out var left, out var right, out var size)) return false;
        var between = (left + right) * 0.5f;
        var centre = side == 0 ? left : right;
        var normal = Bones.SafeNormal(Vector3.UnitZ * 0.85f + Bones.SafeNormal(centre - between, Vector3.UnitX) * 0.3f, Vector3.UnitZ);
        at = body.ToWorld(centre + normal * (size * 0.5f));
        outWay = Bones.SafeNormal(body.DirToWorld(normal), Vector3.UnitZ);
        return float.IsFinite(at.X + at.Y + at.Z);
    }

    /// The motor's sound: a second of it at a time, the next starting as it fades, as loud as it's strong.
    internal void Sound(nint actor, int toy, Vector3 at, float felt)
    {
        if (felt <= 0.02f || !config.RemoteToySounds) return;
        var now = clock.Elapsed.TotalSeconds;
        if (pieceNext.TryGetValue((actor, toy), out var next) && now < next) return;
        pieceNext[(actor, toy)] = (now - next < 0.1 ? next : now) + PieceEvery;
        sounds.Play(BodySound.Vibe, at, 0.2f + 0.7f * Math.Clamp(felt, 0f, 1f), 8f);
    }

    /// The body taking it (S&amp;G's ToyReact): the flesh in quick little shoves all ways, the body in small leans on the
    /// reaction's springs, a flinch with a moan on a sudden rise, moans now and then while it's strong, the face with it.
    private void React(ToyRun run, Body body) => Feel(run.Actor, body, run.Most, run.Shake);

    /// The same for anything that buzzes on a body (the Toybox's wand): how strong, how hard the body shakes with it.
    internal void Feel(nint actor, Body body, float most, float shakeSet)
    {
        var now = reactions.Now;
        if (!shakes.TryGetValue(actor, out var k))
        {
            if (shakes.Count > 8) shakes.Clear();
            shakes[actor] = k = new Shake();
        }
        var surge = most - k.MostWas > 0.3f;
        k.MostWas = most;
        if (most < 0.03f) return;
        // The setting felt by eye: a little at the low end really is a little; past 100% straight on up.
        var shake = shakeSet <= 1f ? shakeSet * shakeSet : shakeSet;
        var jiggle = reactions.RunOf(actor, now);
        jiggle.Taken = true;
        var rootTurn = body.RootTurn;
        Vector3 Flat()
        {
            var a = random.NextSingle() * MathF.Tau;
            return new Vector3(MathF.Cos(a), 0f, MathF.Sin(a));
        }
        if (now >= k.NextQuiver && shake > 0.001f)
        {
            k.NextQuiver = now + 0.05 + 0.05 * (1 - most);
            var way = Vector3.Transform(Flat() + Vector3.UnitY * (random.NextSingle() - 0.5f), rootTurn);
            reactions.JiggleImpact(actor, true, Bones.SafeNormal(way, Vector3.UnitY), (0.02f + 0.12f * most) * MathF.Min(shake, 2f));
        }
        if (now >= k.NextTremble && shake > 0.001f)
        {
            k.NextTremble = now + 0.07 + random.NextDouble() * 0.06;
            var angle = (0.15f + 0.55f * most) * shake * MathF.PI / 180f;
            var stiff = MathF.Sqrt(ReactSpring.Stiff);
            var stiffHead = MathF.Sqrt(ReactSpring.Stiff * 0.55f);
            jiggle.Hips.Kick(Flat() * angle * 0.35f * stiff * 1.9f, Vector3.Zero);
            jiggle.Upper.Kick(Flat() * angle * 0.5f * stiff * 1.9f, Flat() * angle * 0.4f * stiffHead * 1.7f);
        }
        if (surge)
        {
            if (shake > 0.001f) reactions.ReactImpact(actor, jiggle, true, Vector3.Transform(Flat(), rootTurn), (0.3f + 0.3f * most) * MathF.Min(shake, 1.5f));
            sounds.MoanImpact(actor, 1.0f + most);
            reactions.FaceDrive(actor, 0.3f + 0.6f * most, 3);
            k.NextMoan = now + 1.2;
        }
        if (now >= k.NextMoan && most > 0.35f)
        {
            k.NextMoan = now + 1.0 + random.NextDouble() * 1.6 - most * 0.5;
            sounds.MoanImpact(actor, 0.4f + 1.1f * most);
        }
        if (now >= k.NextFace)
        {
            k.NextFace = now + 0.3;
            reactions.FaceDrive(actor, 0.2f + 0.65f * most);
        }
    }
}
