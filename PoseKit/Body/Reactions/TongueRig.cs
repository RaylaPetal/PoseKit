using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace PoseKit.Body.Reactions;

/// <summary>
/// The tongue-out pose fitted to any face. It was captured from one face; here it is replayed against this face's own
/// lower lip as it's animated, scaled to this tongue's length, so the tongue lies on the lip and not through it.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): TongueRig.cs. The reference
/// measurements are local to the facial jaw, in metres.</remarks>
public static unsafe class TongueRig
{
    private static readonly Vector3 CaptureTongueRoot = new(-.00209719f, -.03286743f, -.00029183f);
    private static readonly Quaternion CaptureTongueTurn = new(0, 0, .15643448f, .9876883f);
    private static readonly Quaternion CaptureLipTurn = new(0, 0, -.25881904f, .96592581f);

    /// The lift and swing of a tongue held out, shared along its length: most at its root.
    public static readonly (string Bone, float Share)[] LiftShares = [("j_f_bero_01", .6f), ("j_f_bero_02", .3f), ("j_f_bero_03", .1f)];

    public static void Retarget(hkaPose* pose, IReadOnlyDictionary<string, int> names, (Vector3 At, Quaternion Turn, Vector3 Size)[] local, float reach)
    {
        var rest = pose->Skeleton->ReferencePose;
        var parents = pose->Skeleton->ParentIndices;
        var count = Math.Min(local.Length, Math.Min(rest.Length, parents.Length));
        bool Joint(string name, out int i) => names.TryGetValue(name, out i) && (uint)i < (uint)count;
        if (reach <= .001f || !Joint("j_f_ago", out var jaw) ||
            !Joint("j_f_bero_01", out var root) || !Joint("j_f_bero_02", out var mid) || !Joint("j_f_bero_03", out var end) ||
            !Joint("j_f_dlip_01_l", out var l1) || !Joint("j_f_dlip_02_l", out var l2) ||
            !Joint("j_f_dlip_01_r", out var r1) || !Joint("j_f_dlip_02_r", out var r2) ||
            parents[root] != jaw || parents[mid] != root || parents[end] != mid ||
            parents[l1] != jaw || parents[r1] != jaw || parents[l2] != l1 || parents[r2] != r1) return;

        var midAt = Bones.Translation(rest[mid]);
        var endAt = Bones.Translation(rest[end]);
        // Stock chains are 13 to 25 mm a link. Unrelated or degenerate rigs are left alone.
        if (!(midAt.X > .008f && endAt.X > .008f && midAt.Length() < .04f && endAt.Length() < .04f)) return;
        var scale = (midAt.Length() + endAt.Length()) / .030f;
        var fit = Math.Clamp(reach * 2f, 0f, 1f);
        fit *= fit * (3f - 2f * fit);

        // The lip's motion now, replayed on the capture's lip at rest: the difference puts the same tongue pose against
        // the real, animated lower lip.
        Vector3 LipOffset(int a, int b, float lateral)
        {
            var actual = local[a].At + Vector3.Transform(local[b].At * local[a].Size, local[a].Turn);
            var baseAt = new Vector3(.04412192f, -.04004943f, lateral) + (local[a].At - Bones.Translation(rest[a]));
            var edge = new Vector3(0, .008f, 0) + (local[b].At - Bones.Translation(rest[b]));
            var turn = CaptureLipTurn * Quaternion.Inverse(Bones.Rotation(rest[a])) * local[a].Turn;
            return actual - scale * (baseAt + Vector3.Transform(edge, turn));
        }
        var offset = (LipOffset(l1, l2, -.0053051f) + LipOffset(r1, r2, .0053051f)) * .5f;
        var move = local[root].At - Bones.Translation(rest[root]);
        var target = offset + scale * (CaptureTongueRoot + move);
        if (!float.IsFinite(target.LengthSquared())) return;
        local[root].At = Vector3.Lerp(local[root].At, target, fit);
        local[mid].At += (local[mid].At - midAt) * ((scale - 1f) * fit);
        local[end].At += (local[end].At - endAt) * ((scale - 1f) * fit);

        // The animated curl and sway are kept; only the resting joint angles are replaced.
        void Align(int i, Quaternion reference)
        {
            var posed = reference * Quaternion.Inverse(Bones.Rotation(rest[i])) * local[i].Turn;
            local[i].Turn = Quaternion.Normalize(Quaternion.Slerp(local[i].Turn, posed, fit));
        }
        Align(root, CaptureTongueTurn);
        Align(mid, Quaternion.Conjugate(CaptureTongueTurn));
        Align(end, new Quaternion(0, 0, -.08715576f, .99619472f));
    }
}
