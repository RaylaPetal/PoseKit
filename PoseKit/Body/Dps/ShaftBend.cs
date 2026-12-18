using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// How a shaft in nobody bends off someone's body (S&amp;G's SoftSwing, its collide part): as one piece about its base
/// mostly, the least bend that clears what's in its way, looked for round it and out to the most it gives; up before down
/// before sideways, and the way it's already gone before another. Lying clear, it only eases back as far as stays clear.
/// No game in it, so it can be checked on its own.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): PenisSoft.cs.</remarks>
public static class ShaftBend
{
    /// This far into a body is let be (m).
    private const float CollideIn = 0.0005f;

    public static Vector3 Nearest(Vector3 p, Vector3 a, Vector3 b, out float t)
    {
        var ab = b - a;
        t = ab.LengthSquared() < 1e-10f ? 0f : Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f);
        return a + ab * t;
    }

    /// One frame on from <paramref name="was"/> (which way the tip goes, by how far in radians): the new way, each joint's
    /// share of it left in <paramref name="bend"/>. Obstacles from <paramref name="own"/> on are someone else's.
    public static Vector3 Step(Vector3[] posed, List<(Vector3 A, Vector3 B, float R, float R2)> obstacles, int own, float across, float eased,
                               float hardMost, Vector3 bodyUp, Vector3 was, Quaternion[] bend, float dt)
    {
        var baseShare = 0.8f - 0.6f * eased;
        var bendMost = hardMost + (2.1f - hardMost) * eased;
        var along = Bones.SafeNormal(posed[5] - posed[0], Vector3.UnitZ);
        var upWay = bodyUp - along * Vector3.Dot(bodyUp, along);
        if (upWay.LengthSquared() < 1e-4f)
        {
            upWay = Vector3.UnitY - along * along.Y;
            if (upWay.LengthSquared() < 1e-4f) upWay = Vector3.UnitX - along * along.X;
        }
        upWay = Vector3.Normalize(upWay);
        var sideWay = Vector3.Cross(along, upWay);

        void Lay(Vector3 way)
        {
            var by = way.Length();
            var axis = by < 1e-5f ? Vector3.Zero : Vector3.Cross(along, way / by);
            if (axis.LengthSquared() < 1e-8f)
            {
                for (var k = 0; k < 5; k++) bend[k] = Quaternion.Identity;
                return;
            }
            axis = Vector3.Normalize(axis);
            for (var k = 0; k < 5; k++) bend[k] = Quaternion.CreateFromAxisAngle(axis, by * (k == 0 ? baseShare : (1f - baseShare) * (5 - k) / 10f));
        }

        // How far into a body it is, bent that way; right at its base it may be in one a little, as it's on a body itself.
        float In(Vector3 way)
        {
            Lay(way);
            var deep = 0f;
            var at = posed[0];
            var turn = Quaternion.Identity;
            for (var k = 0; k < 5; k++)
            {
                turn = Quaternion.Normalize(bend[k] * turn);
                var end = at + Vector3.Transform(posed[k + 1] - posed[k], turn);
                var let = k == 0 ? 0.02f : k == 1 ? 0.008f : 0f;
                for (var o = own; o < obstacles.Count; o++)
                {
                    var (a, b, r, r2) = obstacles[o];
                    var near = Nearest(end, a, b, out var t);
                    var need = r + (r2 - r) * t + across - let;
                    var far2 = Vector3.DistanceSquared(end, near);
                    if (far2 < need * need) deep = MathF.Max(deep, need - MathF.Sqrt(far2));
                }
                at = end;
            }
            return deep;
        }

        was -= along * Vector3.Dot(was, along);
        if (!float.IsFinite(was.X + was.Y + was.Z)) was = Vector3.Zero;
        if (was.Length() > bendMost) was = Vector3.Normalize(was) * bendMost;
        if (obstacles.Count <= own) was *= MathF.Exp(-dt * 9f);
        else
        {
            var inWas = In(was);
            if (inWas <= CollideIn)
            {
                // Clear as it lies: back toward straight, as far as that stays clear.
                var bent = was.Length();
                if (bent > 1e-4f)
                {
                    var straighter = was * (1f - MathF.Min(1f, 3f * dt / bent + dt * 3f));
                    if (In(straighter) <= CollideIn) was = straighter;
                }
            }
            else
            {
                // In a body: the least bend that's out of it each way round, and the cheapest of those.
                var found = false;
                Vector3 best = was, leastWay = was;
                float bestCost = float.MaxValue, leastIn = inWas;
                void Try(float round)
                {
                    var way = upWay * MathF.Cos(round) + sideWay * MathF.Sin(round);
                    const int steps = 8;
                    float low = 0f, high = -1f;
                    for (var j = 0; j <= steps; j++)
                    {
                        var by = bendMost * j / steps;
                        var deep = In(way * by);
                        if (deep <= CollideIn)
                        {
                            high = by;
                            break;
                        }
                        if (j == steps && deep < leastIn - 0.003f)
                        {
                            leastIn = deep;
                            leastWay = way * by;
                        }
                        low = by;
                    }
                    if (high < 0f) return;
                    for (var j = 0; j < 4 && high > low; j++)
                    {
                        var mid = (low + high) * 0.5f;
                        if (In(way * mid) <= CollideIn) high = mid;
                        else low = mid;
                    }
                    var one = way * high;
                    // Up costs what it is, down more, sideways more still, and the further from how it lies the more.
                    var cost = high + 0.3f * MathF.Sin(round) * MathF.Sin(round) + 0.075f * (1f - MathF.Cos(round)) + 0.5f * (one - was).LengthSquared();
                    if (cost >= bestCost) return;
                    bestCost = cost;
                    best = one;
                    found = true;
                }
                const int ways = 12;
                var bestRound = 0f;
                void TryKeep(float round)
                {
                    var before = bestCost;
                    Try(round);
                    if (bestCost < before) bestRound = round;
                }
                for (var i = 0; i < ways; i++) TryKeep(i * MathF.Tau / ways);
                if (found)
                    for (var half = MathF.Tau / ways / 2f; half > MathF.Tau / ways / 5f; half /= 2f)
                    {
                        var middle = bestRound;
                        TryKeep(middle - half);
                        TryKeep(middle + half);
                    }
                // There over a few frames, not at once.
                var move = (found ? best : leastWay) - was;
                var far = move.Length();
                if (far > 1e-5f) was += move * MathF.Min(1f, 14f * dt / far);
            }
        }
        Lay(was);
        return was;
    }
}
