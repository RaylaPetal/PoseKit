using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;

namespace PoseKit.Body.Dps;

/// <summary>
/// The bend: each frame, the giver's penis bones follow a line from the shaft's base through the spot, the point between
/// and the point inside, corners rounded, eased in as the spot comes within reach; what's past the stop bunches up and
/// shrinks instead of going through. Worked out from the animation's pose every frame on every screen (S&amp;G's DpsBend).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed unsafe class DpsBend : IBodyWriter
{
    // In a mouth: as thick across as it's kept (a usual one, and less for a thick one), thinned from this far before the
    // lips to this far past them (m).
    private const float MouthThinUsual = 0.95f, MouthThinThick = 0.2f;
    private const float MouthThinBefore = 0.025f, MouthThinPast = 0.005f;

    private readonly DpsState state;
    private readonly BodyRegistry registry;
    private readonly Func<nint, (bool On, float AtCm, float GiveCm)> knotOf;
    private readonly Reactions.HoleFit holeFit;
    private readonly Dictionary<nint, float> weights = [];
    private readonly Dictionary<nint, DpsAfter> after = [];
    private readonly Dictionary<(nint, nint), KnotState> knots = [];
    private readonly HashSet<nint> bentThisFrame = [];

    public DpsBend(DpsState state, BodyRegistry registry, Func<nint, (bool On, float AtCm, float GiveCm)> knotOf, Reactions.HoleFit holeFit)
    {
        this.state = state;
        this.registry = registry;
        this.knotOf = knotOf;
        this.holeFit = holeFit;
    }

    public void Write(BodyFrame frame)
    {
        bentThisFrame.Clear();
        var links = state.Links;
        foreach (var link in links)
        {
            // A hand holds the shaft as it is; a mouth licking or a hand fingering has no shaft to bend.
            if (BodySpots.IsHand(link.Spot) || link.Giver == link.Receiver) continue;
            if (!link.UsesShaft)
            {
                // Its ease starts from nothing if the licking turns to a bob.
                weights.Remove(link.Giver);
                continue;
            }
            // One shaft, one place: the first link for it.
            if (!bentThisFrame.Add(link.Giver)) continue;
            var giver = frame.BodyOf(link.Giver);
            var receiver = frame.BodyOf(link.Receiver);
            if (giver == null || receiver == null) continue;
            try
            {
                Bend(frame, giver, receiver, link);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[dps] bend: {ex.Message}");
            }
        }
        // What comes after PoseKit is forgotten once a shaft isn't bent; how far its bend had eased in is kept, so the next
        // DPS goes on from there (S&G's dpsWeight).
        if (after.Count > 0)
            foreach (var key in new List<nint>(after.Keys))
                if (!bentThisFrame.Contains(key)) after.Remove(key);
        if (weights.Count > 64) weights.Clear();
        if (knots.Count > 32) knots.Clear();
    }

    private void Bend(BodyFrame frame, Body body, Body on, DpsLink link)
    {
        if (DpsState.CameraPosition(out var camera) && Vector3.Distance(camera, body.RootAt) >= DpsState.BendWithin) return;
        if (!DpsState.Chain(body, out var chain, out var whichChain)) return;
        if (!BodySpots.World(on, link.Spot, link.Hole, out var holeAt, out _, out var holeMid, out var holeInside)) return;
        var pose = body.Pose;
        var count = chain.Length;

        // Learn what comes after PoseKit (Customize+) from last frame's joints as left and as drawn.
        var leftAt = new Vector3[count];
        var leftTurn = new Quaternion[count];
        var drawnAt = new Vector3[count];
        var drawnTurn = new Quaternion[count];
        var measured = true;
        for (var i = 0; i < count && measured; i++)
        {
            if (!body.LastDrawn(chain[i], out var left, out var drawn))
            {
                measured = false;
                break;
            }
            leftAt[i] = Bones.Translation(left);
            leftTurn[i] = Bones.Rotation(left);
            drawnAt[i] = Bones.Translation(drawn);
            drawnTurn[i] = Bones.Rotation(drawn);
        }
        after.TryGetValue(body.Actor, out var known);
        if (measured)
        {
            var learnt = DpsAfter.Measure(known, leftAt, leftTurn, drawnAt, drawnTurn);
            if (learnt != null) after[body.Actor] = learnt;
            else after.Remove(body.Actor);
            known = learnt;
        }
        var model = known != null && known.Shift.Length == count && known.Usable() ? known : null;

        // From what the animation (and the slots before this one) left.
        var tree = body.Subtree(chain[0]);
        var starts = new Dictionary<int, hkQsTransformf>(tree.Length);
        foreach (var index in tree)
        {
            var bone = Bones.At(pose, index);
            if (bone == null) return;
            starts[index] = *bone;
        }
        var size = body.Size;
        var entry = body.ToModel(holeAt);
        var between = body.ToModel(holeMid);
        var deepest = body.ToModel(holeInside);
        var startAt = new Vector3[count];
        var startTurn = new Quaternion[count];
        for (var i = 0; i < count; i++)
        {
            if (!starts.TryGetValue(chain[i], out var joint)) return;
            startAt[i] = Bones.Translation(joint);
            startTurn[i] = Bones.Rotation(joint);
        }
        var places = new Vector3[count];
        var turns = new Quaternion[count];
        DpsAfter.Drawn(model, startAt, startTurn, places, turns);
        for (var i = 0; i < count; i++)
            if (!float.IsFinite(places[i].X + places[i].Y + places[i].Z) || !float.IsFinite(turns[i].W)) return;
        var along = new float[count];
        for (var i = 1; i < count; i++) along[i] = along[i - 1] + Vector3.Distance(places[i], places[i - 1]);
        var tip = count > 1 ? along[count - 1] - along[count - 2] : 0.03f;
        // The skin goes on past the last joint (the glans), as far as this body's own model does.
        if (registry.TipsOf(body.Actor) is { } past && whichChain < past.Length && past[whichChain] > 0) tip = MathF.Max(tip, past[whichChain] * along[count - 1]);
        var length = along[count - 1] + tip;
        if (length < 0.01f || !float.IsFinite(length)) return;
        state.NoteShaft(body.Actor, length * size);
        var baseAt = places[0];
        var toEntry = entry - baseAt;
        var far = toEntry.Length();
        if (!float.IsFinite(far) || far < 1e-4f) return;
        var reach = DpsMath.Reach(length, far);
        weights.TryGetValue(body.Actor, out var eased);
        eased = DpsMath.Ease(eased, reach, frame.Dt);
        weights[body.Actor] = eased;
        var weight = DpsMath.SmoothStep(reach) * DpsMath.SmoothStep(eased);

        var thin = 1f;
        var mid = chain[count / 2];
        var girth = 1f;
        {
            var sc = Bones.Scale(body.Now(mid));
            var hips = body.Index("j_kosi");
            var against = 1f;
            if (hips >= 0)
            {
                var hs = Bones.Scale(body.Now(hips));
                var mean = (MathF.Abs(hs.X) + MathF.Abs(hs.Y) + MathF.Abs(hs.Z)) / 3f;
                if (mean > 0.05f && float.IsFinite(mean)) against = mean;
            }
            girth = Math.Clamp((MathF.Abs(sc.X) + MathF.Abs(sc.Y) + MathF.Abs(sc.Z) - MathF.Max(MathF.Abs(sc.X), MathF.Max(MathF.Abs(sc.Y), MathF.Abs(sc.Z)))) / 2f / against, 0.3f, 4f);
        }
        if (link.Spot == Spot.Mouth) thin = MouthThinUsual - MouthThinThick * Math.Clamp(girth - 1f, 0f, 1f);
        state.NoteDepth(link, (length - far) * size, weight, length * size, body.DirToWorld(toEntry), holeAt, link.Spot == Spot.Mouth ? girth * thin : girth, frame.Dt);
        // How thick it really is there: as its model was measured, its bones scale it and its body is big. The opening's made
        // to fit that.
        if (link.Spot != Spot.Mouth && registry.MeasuredRadius(body.Actor) is var thick and > 0f)
        {
            var ms = Bones.Scale(body.Now(mid));
            var crossNow = (MathF.Abs(ms.X) + MathF.Abs(ms.Y) + MathF.Abs(ms.Z) - MathF.Max(MathF.Abs(ms.X), MathF.Max(MathF.Abs(ms.Y), MathF.Abs(ms.Z)))) / 2f;
            if (model != null && model.Grow[count / 2] is var grown and > 0.2f and < 5f) crossNow *= grown;
            if (weight > 0.5f && length - far > 0f) holeFit.Note(on.Actor, link.Spot, link.Hole, thick * crossNow * size);
        }
        if (weight <= 0.001f) return;

        var line = new[] { baseAt, entry, between, deepest };
        Vector3 PathAt(float s) => DpsMath.Path(line, length * DpsMath.Round, s);
        var room = far + Vector3.Distance(between, entry);
        if (!knots.TryGetValue((body.Actor, on.Actor), out var knotState)) knots[(body.Actor, on.Actor)] = knotState = new KnotState();
        var (knotOn, knotAtCm, knotGiveCm) = knotOf(body.Actor);
        var (knotAt, knotHold, knotCreep) = knotState.Step(knotOn, knotAtCm, knotGiveCm, far, size, weight, frame.Dt);
        float Knot(float s) => DpsMath.Knot(s, far, knotAt, knotHold, knotCreep);
        float Placed(float s) => DpsMath.Pushed(Knot(s), room, weight);

        var bentAt = (Vector3[])places.Clone();
        var bentTurn = (Quaternion[])turns.Clone();
        var shrunk = new float[count];
        Array.Fill(shrunk, 1f);
        for (var i = 0; i < count; i++)
        {
            var at = bentAt[i];
            Vector3 now, want;
            if (i < count - 1)
            {
                now = bentAt[i + 1] - at;
                want = PathAt(Placed(along[i + 1])) - at;
            }
            else
            {
                now = at - bentAt[i - 1];
                want = PathAt(Placed(along[i] + tip)) - at;
            }
            if (now.LengthSquared() < 1e-10f || want.LengthSquared() < 1e-10f) continue;
            var round = Quaternion.Slerp(Quaternion.Identity, Bones.FromTo(now, want), weight);
            for (var k = i; k < count; k++)
            {
                bentAt[k] = at + Vector3.Transform(bentAt[k] - at, round);
                bentTurn[k] = Quaternion.Normalize(round * bentTurn[k]);
            }
            // Pushed in: the next joint slid back along this one as much as its stretch is past the stop, and this joint's
            // own skin shrunk by as much.
            var end = i < count - 1 ? along[i + 1] : along[i] + tip;
            var span = end - along[i];
            if (span < 1e-5f) continue;
            var spanNow = Placed(end) - Placed(along[i]);
            if (MathF.Abs(spanNow - span) < 1e-6f) continue;
            var kept = Math.Clamp(spanNow / span, 0.02f, 1f);
            if (i < count - 1)
            {
                var by = (bentAt[i + 1] - at) * (kept - 1);
                for (var k = i + 1; k < count; k++) bentAt[k] += by;
            }
            // A knot's squeeze shortens, it doesn't thin.
            var knotSpan = Knot(end) - Knot(along[i]);
            if (end > room && knotSpan > 1e-6f)
                shrunk[i] = MathF.Max(Math.Clamp((DpsMath.Pushed(Knot(end), room, weight) - DpsMath.Pushed(Knot(along[i]), room, weight)) / knotSpan, 0.02f, 1f), DpsMath.Smallest);
        }

        // The mouth: each joint thinned across as far as its skin is in.
        Vector3[]? across = null;
        if (thin < 0.999f && count > 1)
        {
            across = new Vector3[count];
            for (var i = 0; i < count; i++)
            {
                var inside = (Placed(0.5f * (along[i] + (i < count - 1 ? along[i + 1] : along[i] + tip))) - far) * size;
                var by = 1f + (thin - 1f) * weight * DpsMath.SmoothStep(Math.Clamp((inside + MouthThinBefore) / (MouthThinBefore + MouthThinPast), 0f, 1f));
                by = MathF.Max(by, MathF.Min(1f, DpsMath.Smallest / MathF.Max(shrunk[i], 1e-3f)));
                var to = Vector3.Abs(Vector3.Transform(i < count - 1 ? startAt[i + 1] - startAt[i] : startAt[i] - startAt[i - 1], Quaternion.Inverse(startTurn[i])));
                across[i] = to.X >= to.Y && to.X >= to.Z ? new Vector3(1f, by, by) : to.Y >= to.Z ? new Vector3(by, 1f, by) : new Vector3(by, by, 1f);
                if (!float.IsFinite(across[i].X + across[i].Y + across[i].Z)) across[i] = Vector3.One;
            }
        }

        var writeAt = new Vector3[count];
        var writeTurn = new Quaternion[count];
        DpsAfter.Undrawn(model, bentAt, bentTurn, writeAt, writeTurn);
        for (var i = 0; i < count; i++)
            if (!float.IsFinite(writeAt[i].X + writeAt[i].Y + writeAt[i].Z) || !float.IsFinite(writeTurn[i].W)) return;

        // Written: the joints so, and whatever else hangs off one goes with it.
        var jointOf = new Dictionary<int, int>(count);
        for (var i = 0; i < count; i++) jointOf[chain[i]] = i;
        var parents = pose->Skeleton->ParentIndices;
        foreach (var (index, start) in starts)
        {
            var bone = Bones.At(pose, index);
            if (bone == null) continue;
            Vector3 at;
            Quaternion turn;
            var scale = Bones.Scale(start);
            if (jointOf.TryGetValue(index, out var self))
            {
                at = writeAt[self];
                turn = writeTurn[self];
                scale *= shrunk[self];
                if (across != null) scale *= across[self];
            }
            else
            {
                var above = index;
                var joint = -1;
                for (var step = 0; step < 64 && above >= 0 && above < parents.Length; step++)
                {
                    above = parents[above];
                    if (jointOf.TryGetValue(above, out joint)) break;
                    joint = -1;
                }
                if (joint < 0) continue;
                var carry = Quaternion.Normalize(writeTurn[joint] * Quaternion.Inverse(startTurn[joint]));
                at = writeAt[joint] + Vector3.Transform(Bones.Translation(start) - startAt[joint], carry);
                turn = Quaternion.Normalize(carry * Bones.Rotation(start));
            }
            *bone = Bones.Make(at, turn, scale);
        }
    }
}
