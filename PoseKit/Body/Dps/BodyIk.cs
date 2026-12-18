using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>Small reaches shared by the oral, tits and hand writers. All positions are the body's model frame.</summary>
public static unsafe class BodyIk
{
    public static readonly string[] SideName = ["l", "r"];

    /// One arm bent (shoulder and elbow, bending the way it already bends) so its wrist moves by <paramref name="by"/>
    /// (S&amp;G's TitsHandBy).
    public static void ArmBy(Body body, int side, Vector3 by)
    {
        var s = SideName[side];
        int upper = body.Index($"j_ude_a_{s}"), fore = body.Index($"j_ude_b_{s}"), hand = body.Index($"j_te_{s}");
        if (upper < 0 || fore < 0 || hand < 0) return;
        if (!body.Read(upper, out var shoulder, out _) || !body.Read(fore, out var elbow, out _) || !body.Read(hand, out var wrist, out _)) return;
        float a = Vector3.Distance(shoulder, elbow), b = Vector3.Distance(elbow, wrist);
        var toTarget = wrist + by - shoulder;
        if (toTarget.LengthSquared() < 1e-8f || a < 1e-4f || b < 1e-4f) return;
        var d = Math.Clamp(toTarget.Length(), MathF.Abs(a - b) + 0.001f, (a + b) * 0.999f);
        var dir = Vector3.Normalize(toTarget);
        var bendWay = (elbow - shoulder) - dir * Vector3.Dot(elbow - shoulder, dir);
        if (bendWay.LengthSquared() < 1e-8f) return;
        bendWay = Vector3.Normalize(bendWay);
        var cos = Math.Clamp((a * a + d * d - b * b) / (2 * a * d), -1f, 1f);
        var elbowWanted = shoulder + a * (dir * cos + bendWay * MathF.Sqrt(1 - cos * cos));
        Bones.RotateSubtree(body.Pose, body.Subtree(upper), shoulder, Bones.FromTo(elbow - shoulder, elbowWanted - shoulder));
        if (!body.Read(fore, out elbow, out _) || !body.Read(hand, out wrist, out _)) return;
        Bones.RotateSubtree(body.Pose, body.Subtree(fore), elbow, Bones.FromTo(wrist - elbow, shoulder + dir * d - elbow));
    }

    /// How far the arm reaches from its shoulder (model), and where the shoulder is.
    public static bool ArmReach(Body body, int side, out Vector3 shoulder, out float reach)
    {
        var s = SideName[side];
        shoulder = default;
        reach = 0f;
        if (!body.Read($"j_ude_a_{s}", out shoulder, out _) || !body.Read($"j_ude_b_{s}", out var elbow, out _) ||
            !body.Read($"j_te_{s}", out var wrist, out _)) return false;
        reach = Vector3.Distance(shoulder, elbow) + Vector3.Distance(elbow, wrist);
        return reach > 1e-3f;
    }

    /// A point that far along a chain of joints (0 the first, 1 the last; past 1: on out along the end), on a smooth
    /// curve through them, and which way the curve runs there (S&amp;G's ShaftCurveAt).
    public static bool CurveAt(Vector3[] points, float t, out Vector3 at, out Vector3 dir)
    {
        at = dir = default;
        var n = points.Length;
        if (n < 2) return false;
        var lengths = new float[n];
        for (var i = 1; i < n; i++) lengths[i] = lengths[i - 1] + Vector3.Distance(points[i - 1], points[i]);
        var total = lengths[n - 1];
        if (total < 1e-5f) return false;
        var want = total * t;
        if (want >= total)
        {
            var endDir = Bones.SafeNormal(points[n - 1] - points[n - 2], Vector3.UnitZ);
            if (n >= 3) endDir = Bones.SafeNormal(endDir * 1.5f - Bones.SafeNormal(points[n - 2] - points[n - 3], endDir) * 0.5f, endDir);
            dir = endDir;
            at = points[n - 1] + endDir * (want - total);
            return true;
        }
        var seg = 0;
        while (seg < n - 2 && want > lengths[seg + 1]) seg++;
        var piece = MathF.Max(lengths[seg + 1] - lengths[seg], 1e-6f);
        var u = Math.Clamp((want - lengths[seg]) / piece, 0f, 1f);
        var p1 = points[seg];
        var p2 = points[seg + 1];
        var p0 = seg > 0 ? points[seg - 1] : 2 * p1 - p2;
        var p3 = seg + 2 < n ? points[seg + 2] : 2 * p2 - p1;
        var a = -p0 + 3 * p1 - 3 * p2 + p3;
        var b = 2 * p0 - 5 * p1 + 4 * p2 - p3;
        var c = -p0 + p2;
        at = 0.5f * (2 * p1 + c * u + b * u * u + a * u * u * u);
        dir = Bones.SafeNormal(0.5f * (c + 2 * b * u + 3 * a * u * u), Bones.SafeNormal(p2 - p1, Vector3.UnitZ));
        return float.IsFinite(at.X + at.Y + at.Z);
    }

    /// The shaft's joints as drawn now (world), base to tip; null without one.
    public static Vector3[]? ShaftWorld(Body giver)
    {
        if (!DpsState.Chain(giver, out var chain, out _)) return null;
        var points = new Vector3[chain.Length];
        for (var i = 0; i < chain.Length; i++)
        {
            if (!giver.Read(chain[i], out var at, out _)) return null;
            points[i] = giver.ToWorld(at);
        }
        return points;
    }
}
