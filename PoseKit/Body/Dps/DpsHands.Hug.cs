using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Dps;

// A hug's hands (helper kind 5): two skin points on the hugged one's far side, picked once as the hug starts
// (HugMath, S&G's Hug.cs) and followed on the skin as it's posed; the body brought to them first (KissLean.HandsReach,
// S&G's HandsLegs), then both arms as resting hands with the area's shape.
public sealed unsafe partial class DpsHands
{
    /// Who hugs whom now: asked for each slot (0 this player's, 1 the partner's, the rest watched pairs').
    public Func<int, (nint By, nint On)?>? HugHelp { get; set; }
    /// Told back every frame a hug is asked for: 0 their skin isn't read yet, 1 the hands are placed, -1 no place found.
    public Action<int, int>? HugHeld { get; set; }

    private sealed class HugSpots
    {
        public nint By, On;
        public string Signature = "";
        public readonly int[] Picked = [-1, -1];
        public bool Failed, Waist, Behind;
        public long Frame = -1;
        public readonly Vector3[] At = new Vector3[2], Normal = new Vector3[2];
    }

    /// The hugs that can be going at once: this player's, the partner's, and watched pairs' (seen-by-others).
    public const int HugSlots = 2 + 12;

    private readonly HugSpots?[] hugs = new HugSpots?[HugSlots];
    private readonly HugWriter hugReach;

    /// Registered in the OralTits slot after the kiss and before <see cref="BodyCrouch.AfterLeans"/>: the legs and the
    /// back asked to bring the body to the hug before anything holds the legs for the frame.
    public IBodyWriter HugReach => hugReach;

    private sealed class HugWriter(DpsHands hands) : IBodyWriter
    {
        public void Write(BodyFrame frame)
        {
            try
            {
                hands.HugReachAll(frame);
            }
            catch (Exception ex)
            {
                if (hands.now - hands.warnedAt > 5)
                {
                    hands.warnedAt = hands.now;
                    Plugin.Log.Warning($"[body] hands, hugging: {ex.Message}");
                }
            }
        }
    }

    private void HugReachAll(BodyFrame frame)
    {
        var legs = crouch.Legs;
        legs.Begin(frame);
        Span<Vector3> world = stackalloc Vector3[2];
        for (var k = 0; k < HugSlots; k++)
        {
            if (HugHelp?.Invoke(k) is not { } hug || hug.By == hug.On || !DpsState.Alive(hug.By) || !DpsState.Alive(hug.On)
                || frame.BodyOf(hug.By) is not { } hugger || frame.BodyOf(hug.On) is not { } hugged)
            {
                hugs[k] = null;
                continue;
            }
            var spots = hugs[k];
            if (spots == null || spots.By != hug.By || spots.On != hug.On) hugs[k] = spots = new HugSpots { By = hug.By, On = hug.On };
            registry.Request(hug.On);
            if (registry.SkinOf(hug.On) is not { Done: true } cloud)
            {
                HugHeld?.Invoke(k, spots.Failed ? -1 : 0);
                continue;
            }
            // Picked once, from where the two stand as it starts; again only if their skin was read anew (other clothes).
            if (spots.Picked[0] < 0 || spots.Signature != cloud.Signature)
            {
                spots.Signature = cloud.Signature;
                spots.Failed = !HugPick(hugger, hugged, cloud, spots);
            }
            if (spots.Failed)
            {
                HugHeld?.Invoke(k, -1);
                continue;
            }
            var ok = true;
            for (var s = 0; s < 2; s++)
            {
                ok &= SkinPose.One(hugged, cloud, cloud.Vertices[spots.Picked[s]], out spots.At[s], out spots.Normal[s]);
                if (spots.Normal[s] == Vector3.Zero) spots.Normal[s] = Bones.SafeNormal(hugged.DirToModel(hugged.ToWorld(spots.At[s]) - hugger.RootAt), Vector3.UnitZ);
                // A hand DPS on that hand comes first: the body isn't brought to a spot it won't hold.
                world[s] = holds.ContainsKey((hug.By, s)) ? new Vector3(float.NaN) : hugged.ToWorld(spots.At[s]);
            }
            if (!ok)
            {
                HugHeld?.Invoke(k, 0);
                continue;
            }
            spots.Frame = frame.Number;
            // In an emote or a sitting pose the legs are the animation's: the arms alone.
            legs.HandsReach(hugger, world, config.HugCrouch && NoAnimation(hug.By));
        }
        legs.HandsBowsLeft(frame);
    }

    /// S&amp;G's HugStart: the hugger in the hugged one's own frame, how high (the waist from behind or on someone much
    /// taller, else the upper back), then the two points.
    private static bool HugPick(Body hugger, Body hugged, SkinCloud cloud, HugSpots spots)
    {
        var inverse = Quaternion.Inverse(hugged.RootTurn);
        var size = MathF.Max(hugged.RootScale.Y, 0.01f);
        var toMe = Vector3.Transform(hugger.RootAt - hugged.RootAt, inverse) / size;
        var myLeft = Vector3.Transform(Vector3.Transform(Vector3.UnitX, hugger.RootTurn), inverse);
        HugMath.Frame(toMe, myLeft, out var toMeFlat, out var leftFlat);
        var theirNeck = hugged.RootAt.Y + (hugged.Read("j_kubi", out var neck, out _) ? neck.Y : 1.5f) * hugged.RootScale.Y;
        var myNeck = hugger.RootAt.Y + (hugger.Read("j_kubi", out var mine, out _) ? mine.Y : 1.5f) * hugger.RootScale.Y;
        spots.Behind = HugMath.Behind(toMeFlat);
        spots.Waist = HugMath.Waist(spots.Behind, theirNeck, myNeck, hugged.RootAt.Y);
        float Height(string bone, float fallback) => cloud.Rest.TryGetValue(bone, out var b) ? b.At.Y : fallback;
        var h = spots.Waist ? Height("j_sebo_a", 1.0f) + 0.02f : Height("j_sebo_c", 1.3f) - 0.04f;
        var vertices = cloud.Vertices;
        Span<int> picked = stackalloc int[2];
        var found = HugMath.Pick(vertices.Count, i =>
        {
            var v = vertices[i];
            return (v.Rest, v.RestNormal, v.Kind is ZoneKind.Body or ZoneKind.Belly ? 0 : v.Kind == ZoneKind.Skin ? 1 : 2);
        }, toMeFlat, leftFlat, h, picked);
        spots.Picked[0] = picked[0];
        spots.Picked[1] = picked[1];
        Plugin.Log.Debug(FormattableString.Invariant($"[body] hug: {(spots.Behind ? "from behind" : "face on")}, {(spots.Waist ? "waist" : "upper back")} at {h:0.00}, skin {picked[0]} / {picked[1]} of {vertices.Count}"));
        return found;
    }

    /// The hug's two resting hands, on the spots the reach writer placed this frame.
    private void HugHands(BodyFrame frame, Func<nint, Body, int, int, Hold?> take)
    {
        for (var k = 0; k < HugSlots; k++)
        {
            if (hugs[k] is not { Failed: false } spots || spots.Frame != frame.Number || frame.BodyOf(spots.On) is not { } hugged) continue;
            var held = 0;
            for (var side = 0; side < 2; side++)
            {
                if (take(spots.By, hugged, side, 5) is not { } hold) continue;
                (hold.SpotLocal, hold.SpotNormal, hold.SpotFingers) = (spots.At[side], spots.Normal[side], Vector3.Zero);
                hold.Rub = hold.RubWide = hold.Cup = 0f;
                hold.OnBreast = false;
                if (!hold.Away) held++;
            }
            HugHeld?.Invoke(k, held > 0 ? 1 : 0);
        }
    }
}
