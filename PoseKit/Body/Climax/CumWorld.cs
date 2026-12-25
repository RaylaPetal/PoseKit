using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Climax;

/// <summary>What the cum's rules (<see cref="Cum"/>) ask of the game: tips, skin, floor, who's there. Kept apart so the
/// rules run in a console project with a made-up world.</summary>
public interface ICumWorld
{
    /// Cum shown at all on this screen.
    bool CumOn { get; }

    /// Where a shooter's shots come out (world) and which way, this frame.
    bool Tip(nint shooter, out Vector3 at, out Vector3 dir);

    CumStyle StyleOf(nint shooter);

    /// The floor under a spot: where <paramref name="who"/> stands when that's below it, else the world's.
    float Floor(Vector3 spot, nint who);

    /// The ground under a flying piece: <paramref name="standing"/> (its shooter's floor) close by them, the world's
    /// own under it further out, where steps and slopes aren't at the shooter's height.
    float Ground(Vector3 at, float standing, nint who) => standing;

    /// Whose skin shots can land on, this frame.
    IReadOnlyList<nint> Targets { get; }

    /// A piece's path this frame against someone's skin: the point it hits (the nearest to the path, facing it, within
    /// <paramref name="reach"/>), world.
    bool HitSkin(nint actor, Vector3 from, Vector3 to, float reach, out int vertex, out Vector3 at, out Vector3 normal);

    /// A skin point now (world) and its facing, smoothed with the points round it.
    bool SkinSpot(nint actor, int vertex, int[] around, out Vector3 at, out Vector3 normal, out Quaternion rootTurn);

    /// The skin points nearest one, for its smoothed facing.
    int[] SkinAround(nint actor, int vertex);

    /// The skin points a run of cum would pass from one, going down the body as posed; none where the world can't say.
    int[] SkinRun(nint actor, int vertex, int steps) => [];

    /// Where a skin point is in the body's rest pose; false where the world can't say.
    bool SkinRest(nint actor, int vertex, out Vector3 rest)
    {
        rest = default;
        return false;
    }

    /// The point of the skin as read now that cum can lie on nearest a rest-pose place, within so far; -1: none there.
    int SkinNear(nint actor, Vector3 rest, float within) => -1;

    /// How many points a body's skin has as read now (0: not read): kept pieces only fit the skin they landed on.
    int SkinPoints(nint actor);

    bool Root(nint actor, out Vector3 at, out Quaternion turn, out float size);
    bool Alive(nint actor);

    /// What a body is kept by across frames (its game id), and the body of one now (0: not around).
    uint OwnerOf(nint actor);
    nint ActorOf(uint owner);

    bool Camera(out Vector3 at);

    /// A shot aimed: which way to throw it from the tip, and how fast, to land where its shooter clicked.
    bool AimWay(nint shooter, Vector3 tip, ref float speed, out Vector3 way);

    /// Cum landed there on someone: their eyes may shut.
    void EyeHit(nint actor, Vector3 at);

    /// What kept cum does by itself as time passes, as set on this screen.
    CumTimeSet OverTime => default;

    /// That body is in water or a bath just now: nothing drips from it.
    bool Washing(nint actor) => false;
}

/// <summary>Dripping and drying as set: a run down the skin every so many seconds a body, and kept cum gone after so
/// many minutes.</summary>
public readonly record struct CumTimeSet(bool Drips, float DripSeconds, bool Dries, float DryMinutes);

/// <summary>What took cum off a body without a clean-up. <see cref="Wet"/> is a body's first rinse in water, which
/// ends what a clean-up ends before the cum is all gone.</summary>
public enum CleanCause { Wet, Water, Bath, Rain, Dried }

/// <summary>What the cum is drawn with: stand-ins, each a look's own, each carrying <see cref="BlobsPer"/> blobs and
/// <see cref="TubesPer"/> five-point tubes.</summary>
public interface ICumCanvas
{
    int BlobsPer { get; }
    int TubesPer { get; }

    /// Asks for a stand-in to be there soon, nothing drawn with it now.
    void Warm(string key, Vector3 colour);

    /// Starts drawing with a stand-in this frame; false while it isn't there yet.
    bool Begin(string key, Vector3 colour, Vector3 spot, float size, float solid);

    void Blob(int k, Vector3 centre, Quaternion turn, Vector3 stretch);
    void Tube(int tube, int ring, Vector3 point, Quaternion turn, float grow);
    void End();
}
