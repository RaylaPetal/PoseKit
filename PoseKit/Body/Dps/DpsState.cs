using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using PoseKit.Body.Reading;
using SceneCameraManager = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace PoseKit.Body.Dps;

/// <summary>
/// One DPS going on this frame: whose shaft, on whom, which spot and that spot's placement. As in Slappy &amp; Grabby, the
/// giver is always the one whose genitals it is and the receiver the one whose spot it is: a mouth on a giver with no
/// shaft licks their pussy, a hand fingers it. <paramref name="Anal"/>: the mouth or a hand on the giver's anus instead (a
/// rimjob, fingering it). <paramref name="NoShaft"/>: the giver has no shaft for it (S&amp;G's OralLickOf, Fingered), worked
/// out each frame by the sessions.
/// </summary>
public sealed record DpsLink(nint Giver, nint Receiver, Spot Spot, DpsHole Hole, bool Anal = false, bool NoShaft = false)
{
    /// A mouth licking the giver's pussy (or anus): nothing is bent.
    public bool Licks => Spot == Spot.Mouth && (Anal || NoShaft);

    /// The mouth on the giver's anus (a rimjob).
    public bool Rim => Spot == Spot.Mouth && Anal;

    /// A hand fingering the giver's pussy (or anus): nothing is bent.
    public bool Fingers => BodySpots.IsHand(Spot) && (Anal || NoShaft);

    /// A shaft goes into the spot: the bend, depth and thrusts apply.
    public bool UsesShaft => !Licks && !Fingers;
}

/// <summary>A thrust or depth note from the bend, for later stages (reactions, sounds, climax): also the way from the
/// shaft's base to the opening and the opening (world), how thick the shaft is against a usual one (in a mouth, as thinned
/// there) and the frame's time.</summary>
public readonly record struct DpsDepth(nint Giver, nint Receiver, Spot Spot, float DepthMetres, float Weight, float LengthMetres,
    Vector3 Way, Vector3 HoleAt, float Girth, float Dt);

/// <summary>A hand on the giver this frame, from the hands writer: whose hand and which, how far along the shaft it is (0 the
/// base, 1 the tip) or, fingering, how deep the fingers are (0 to 1, <paramref name="In"/> once really in), how many strokes
/// a minute, where it is (world) and the frame's time.</summary>
public readonly record struct DpsHand(nint Giver, nint Receiver, int Side, float Grip, float StrokesPerMinute, Vector3 At, bool Finger, bool In, float Dt);

/// <summary>
/// What the DPS writers share: the links going on (made on the framework thread, read by the writers; replaced, never
/// changed), each shaft's measurements and the events later stages listen to.
/// </summary>
public sealed unsafe class DpsState
{
    /// Far from the camera nothing is bent (S&amp;G's CarryLooseWithin).
    public const float BendWithin = 18f;

    /// A reversal of depth this big counts as a thrust (m).
    public const float ThrustReversal = 0.003f;

    private readonly Dictionary<nint, float> shaftMetres = [];
    private readonly Dictionary<(nint, nint, Spot), (float Extreme, int Way)> thrustTrack = [];

    public IReadOnlyList<DpsLink> Links { get; private set; } = [];

    /// Hands on their owner's own body (S&amp;G's hand DPS on yourself): kept apart from the links, which are always between
    /// two characters. Replaced, never changed.
    public IReadOnlyList<(nint Actor, int Side, bool Anal)> SelfHands { get; set; } = [];

    /// Each depth note: every frame a shaft is bent toward a spot (render thread, which is the framework thread).
    public event Action<DpsDepth>? DepthChanged;

    /// A thrust: depth went in by at least 3 mm and turned back out.
    public event Action<DpsDepth>? Thrust;

    /// Each stroking or fingering hand, every frame it's on them (render thread): for the sounds.
    public event Action<DpsHand>? HandMoved;

    /// The DPS going on came with an animation (a library play on either side), or this player stands in a played idle:
    /// set by <see cref="DpsSessions"/> every tick.
    public bool InPlay { get; set; }

    /// In an emote, a sitting pose or a one-shot emote's animation (which leaves the character in the normal mode; many
    /// animation mods sit on those): the pose isn't ours to change.
    public static bool Posed(nint actor)
    {
        if (actor == 0) return true;
        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)actor;
        if (character->Mode != FFXIVClientStructs.FFXIV.Client.Game.Character.CharacterModes.Normal) return true;
        // The standing idles are emote/poseNN; anything unknown counts as standing.
        var key = global::PoseKit.Bones.AnimationReadiness.BaseTimelineKey(character);
        return key.StartsWith("emote", StringComparison.OrdinalIgnoreCase) && !key.Contains("pose", StringComparison.OrdinalIgnoreCase);
    }

    /// Standing with nothing playing: the kneel, the step into place and the helping hands are only for this.
    public bool NoAnimation(nint actor) => !InPlay && !Posed(actor);

    internal void NoteHand(in DpsHand hand) => HandMoved?.Invoke(hand);

    /// The player's own session's links (first in <see cref="Links"/>), and the scenes' between others.
    public IReadOnlyList<DpsLink> OwnLinks { get; private set; } = [];
    private IReadOnlyList<DpsLink> sceneLinks = [];

    /// The links of scenes between bodies that aren't the player's own session (companions, GPose actors).
    public void SetSceneLinks(IReadOnlyList<DpsLink> links)
    {
        sceneLinks = links;
        SetLinks(OwnLinks);
    }

    public void SetLinks(IReadOnlyList<DpsLink> links)
    {
        OwnLinks = links;
        if (sceneLinks.Count > 0)
        {
            var all = new List<DpsLink>(links.Count + sceneLinks.Count);
            all.AddRange(links);
            all.AddRange(sceneLinks);
            links = all;
        }
        Links = links;
        if (links.Count == 0) thrustTrack.Clear();
    }

    public float? ShaftMetres(nint giver) => shaftMetres.TryGetValue(giver, out var m) ? m : null;

    internal void NoteShaft(nint giver, float metres)
    {
        if (shaftMetres.Count > 64) shaftMetres.Clear();
        shaftMetres[giver] = metres;
    }

    internal void NoteDepth(DpsLink link, float depth, float weight, float length, Vector3 way, Vector3 holeAt, float girth, float dt)
    {
        var note = new DpsDepth(link.Giver, link.Receiver, link.Spot, depth, weight, length, way, holeAt, girth, dt);
        DepthChanged?.Invoke(note);
        var key = (link.Giver, link.Receiver, link.Spot);
        if (weight < 0.5f)
        {
            thrustTrack.Remove(key);
            return;
        }
        if (!thrustTrack.TryGetValue(key, out var t))
        {
            thrustTrack[key] = (depth, 0);
            return;
        }
        if (t.Way >= 0 && depth > t.Extreme) t = (depth, 1);
        else if (t.Way <= 0 && depth < t.Extreme) t = (depth, -1);
        else if (t.Way > 0 && t.Extreme - depth >= ThrustReversal)
        {
            Thrust?.Invoke(note with { DepthMetres = t.Extreme });
            t = (depth, -1);
        }
        else if (t.Way < 0 && depth - t.Extreme >= ThrustReversal) t = (depth, 1);
        else if (t.Way == 0) t = (depth, depth > t.Extreme ? 1 : -1);
        thrustTrack[key] = t;
    }

    /// Still in the object table: a pointer kept from an earlier frame is only used while this holds.
    public static bool Alive(nint actor)
    {
        if (actor == 0) return false;
        foreach (var obj in Plugin.ObjectTable)
            if (obj.Address == actor) return true;
        return false;
    }

    public static bool CameraPosition(out Vector3 position)
    {
        position = default;
        var manager = SceneCameraManager.Instance();
        if (manager == null || manager->CurrentCamera == null) return false;
        position = ((SceneObject*)manager->CurrentCamera)->Position;
        return float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z);
    }

    /// The shaft's bones, base to tip: the erect chain unless it's shrunk away, then the flaccid one (S&amp;G's DpsChain).
    public static bool Chain(Body body, out int[] chain, out int which)
    {
        chain = [];
        which = 0;
        for (var c = 0; c < BodyZones.PenisChains.Length; c++)
        {
            var found = new List<int>();
            foreach (var name in BodyZones.PenisChains[c])
            {
                var index = body.Index(name);
                if (index >= 0) found.Add(index);
            }
            if (found.Count < 3) continue;
            if (MathF.Abs(body.Now(found[0]).Scale.X) < 0.2f) continue;
            chain = found.ToArray();
            which = c;
            return true;
        }
        return false;
    }
}
