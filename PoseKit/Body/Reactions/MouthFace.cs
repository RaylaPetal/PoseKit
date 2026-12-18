using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;

namespace PoseKit.Body.Reactions;

/// <summary>
/// A DPS into the mouth: the face goes with it, as a hand-made animation of it has it. The jaw drops a little as soon as
/// it's in and opens more the deeper it goes, the whole mouth with it (lips, corners, chin, tongue; a thick one held wide
/// open the whole time), the cheeks draw in each time it pulls back, and deep down the throat swells (wider front to back
/// than side to side). The face's bones on its own skeleton, the throat's on the body's. The one receiving's own settings
/// decide. Licking puts the tongue out (<see cref="BodyReactions.Lick"/>).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): MouthFace.cs.</remarks>
public sealed unsafe class MouthFace : IBodyWriter
{
    // The mouth's shape bone by bone, in the face's own directions (across to its left, up, out of the face, for a face with
    // its eyes 5 cm apart): where each bone goes and how it turns, opened round as wide as it goes, for the thickest.
    private static readonly (string Bone, Vector3 Move, Quaternion Turn, Vector3 Stretch, Vector3 Shear)[] Shape =
    [
        ("j_f_ago", new(0.0000f, -0.0228f, 0.0030f), new(0.1583f, 0.0000f, 0.0000f, 0.9874f), new(0.0000f, 0.0000f, 0.0000f), new(0.0000f, 0.0000f, -0.0000f)),
        ("j_f_bero_01", new(0.0000f, -0.0205f, -0.0070f), new(0.2554f, 0.0000f, 0.0000f, 0.9668f), new(-0.1154f, -0.0995f, 0.2619f), new(0.0000f, 0.0000f, -0.0774f)),
        ("j_f_bero_02", new(0.0000f, -0.0289f, -0.0025f), new(0.1573f, 0.0000f, 0.0000f, 0.9876f), new(-0.2131f, -0.1332f, 0.5351f), new(0.0000f, 0.0000f, -0.2446f)),
        ("j_f_bero_03", new(0.0000f, -0.0362f, 0.0053f), new(0.3001f, 0.0000f, 0.0000f, 0.9539f), new(-0.0396f, 0.0220f, 0.0223f), new(0.0000f, 0.0000f, -0.0586f)),
        ("j_f_dago", new(0.0000f, -0.0223f, -0.0001f), new(0.1583f, 0.0000f, 0.0000f, 0.9874f), new(0.0000f, 0.0000f, 0.0000f), new(0.0000f, 0.0000f, -0.0000f)),
        ("j_f_dhoho_l", new(0.0279f, 0.0000f, 0.0000f), new(-0.0336f, -0.3059f, 0.2888f, 0.9066f), new(0.0260f, 0.1430f, -0.1308f), new(-0.1370f, -0.0443f, -0.0229f)),
        ("j_f_dhoho_r", new(-0.0279f, 0.0000f, 0.0000f), new(-0.0336f, 0.3059f, -0.2888f, 0.9066f), new(0.0260f, 0.1430f, -0.1308f), new(0.1370f, 0.0443f, -0.0229f)),
        ("j_f_dlip_01_l", new(0.0035f, -0.0502f, -0.0180f), new(0.1907f, -0.2882f, 0.0069f, 0.9384f), new(0.2570f, -0.1323f, -0.0076f), new(0.0068f, 0.2764f, -0.1119f)),
        ("j_f_dlip_01_r", new(-0.0035f, -0.0502f, -0.0180f), new(0.1907f, 0.2882f, -0.0069f, 0.9384f), new(0.2570f, -0.1323f, -0.0076f), new(-0.0068f, -0.2764f, -0.1119f)),
        ("j_f_dlip_02_l", new(0.0035f, -0.0517f, -0.0161f), new(0.2679f, -0.2672f, 0.0000f, 0.9257f), new(0.2360f, -0.0420f, -0.0853f), new(0.0168f, 0.2384f, -0.1485f)),
        ("j_f_dlip_02_r", new(-0.0035f, -0.0517f, -0.0161f), new(0.2679f, 0.2672f, -0.0000f, 0.9257f), new(0.2360f, -0.0420f, -0.0853f), new(-0.0168f, -0.2384f, -0.1485f)),
        ("j_f_dmlip_01_l", new(0.0092f, -0.0422f, -0.0138f), new(-0.0478f, -0.0420f, 0.1790f, 0.9818f), new(0.0574f, 0.1505f, -0.1426f), new(0.0319f, -0.1886f, 0.0295f)),
        ("j_f_dmlip_01_r", new(-0.0092f, -0.0422f, -0.0138f), new(-0.0478f, 0.0420f, -0.1790f, 0.9818f), new(0.0574f, 0.1505f, -0.1426f), new(-0.0319f, 0.1886f, 0.0295f)),
        ("j_f_dmlip_02_l", new(0.0092f, -0.0433f, -0.0121f), new(0.0918f, 0.0409f, 0.4311f, 0.8967f), new(-0.1463f, 0.6080f, -0.0697f), new(0.3635f, -0.0601f, -0.4431f)),
        ("j_f_dmlip_02_r", new(-0.0092f, -0.0433f, -0.0121f), new(0.0918f, -0.0409f, -0.4311f, 0.8967f), new(-0.1463f, 0.6080f, -0.0697f), new(-0.3635f, 0.0601f, -0.4431f)),
        ("j_f_dslip_l", new(0.0154f, -0.0300f, -0.0051f), new(-0.1046f, 0.0516f, 0.4752f, 0.8721f), new(-0.1129f, 0.7660f, 0.2805f), new(0.6139f, 0.4245f, 0.8572f)),
        ("j_f_dslip_r", new(-0.0154f, -0.0300f, -0.0051f), new(-0.1046f, -0.0516f, -0.4752f, 0.8721f), new(-0.1129f, 0.7660f, 0.2805f), new(-0.6139f, -0.4245f, 0.8572f)),
        ("j_f_hagukidn", new(0.0000f, -0.0397f, -0.0113f), new(0.1583f, 0.0000f, 0.0000f, 0.9874f), new(0.0000f, 0.0000f, 0.0000f), new(0.0000f, 0.0000f, -0.0000f)),
        ("j_f_hagukiup", new(0.0000f, 0.0093f, 0.0004f), new(0.0000f, 0.0000f, 0.0000f, 1.0000f), new(-0.0000f, -0.0000f, -0.0000f), new(0.0000f, 0.0000f, 0.0000f)),
        ("j_f_shoho_l", new(0.0163f, -0.0120f, 0.0042f), new(-0.0425f, 0.1657f, 0.2685f, 0.9480f), new(-0.0937f, 0.2719f, -0.1048f), new(-0.1625f, -0.0495f, 0.0848f)),
        ("j_f_shoho_r", new(-0.0163f, -0.0120f, 0.0042f), new(-0.0425f, -0.1657f, -0.2685f, 0.9480f), new(-0.0937f, 0.2719f, -0.1048f), new(0.1625f, 0.0495f, 0.0848f)),
        ("j_f_ulip_01_l", new(0.0035f, 0.0071f, 0.0113f), new(-0.0646f, -0.1109f, -0.0378f, 0.9910f), new(0.3717f, -0.1817f, -0.0984f), new(-0.0339f, 0.1147f, -0.0101f)),
        ("j_f_ulip_01_r", new(-0.0035f, 0.0071f, 0.0113f), new(-0.0646f, 0.1109f, 0.0378f, 0.9910f), new(0.3717f, -0.1817f, -0.0984f), new(0.0339f, -0.1147f, -0.0101f)),
        ("j_f_ulip_02_l", new(0.0035f, 0.0071f, 0.0113f), new(-0.0926f, -0.1027f, -0.0409f, 0.9895f), new(0.4453f, -0.2212f, -0.0995f), new(-0.0426f, 0.1237f, -0.0073f)),
        ("j_f_ulip_02_r", new(-0.0035f, 0.0071f, 0.0113f), new(-0.0926f, 0.1027f, 0.0409f, 0.9895f), new(0.4453f, -0.2212f, -0.0995f), new(0.0426f, -0.1237f, -0.0073f)),
        ("j_f_umlip_01_l", new(0.0096f, 0.0038f, 0.0076f), new(-0.1100f, -0.1516f, 0.0575f, 0.9806f), new(0.0762f, 0.0560f, -0.1177f), new(-0.0023f, -0.0468f, -0.0180f)),
        ("j_f_umlip_01_r", new(-0.0096f, 0.0038f, 0.0076f), new(-0.1100f, 0.1516f, -0.0575f, 0.9806f), new(0.0762f, 0.0560f, -0.1177f), new(0.0023f, 0.0468f, -0.0180f)),
        ("j_f_umlip_02_l", new(0.0096f, 0.0038f, 0.0074f), new(-0.1618f, -0.2410f, -0.0299f, 0.9565f), new(0.3614f, -0.2170f, -0.0572f), new(-0.0648f, -0.0055f, 0.0262f)),
        ("j_f_umlip_02_r", new(-0.0096f, 0.0038f, 0.0074f), new(-0.1618f, 0.2410f, 0.0299f, 0.9565f), new(0.3614f, -0.2170f, -0.0572f), new(0.0648f, 0.0055f, 0.0262f)),
        ("j_f_uslip_l", new(0.0159f, -0.0020f, 0.0029f), new(0.0555f, 0.2757f, -0.5263f, 0.8024f), new(-0.0230f, 1.1333f, -0.0821f), new(-0.9338f, 0.2919f, -0.3628f)),
        ("j_f_uslip_r", new(-0.0159f, -0.0020f, 0.0029f), new(0.0555f, -0.2757f, 0.5263f, 0.8024f), new(-0.0230f, 1.1333f, -0.0821f), new(0.9338f, -0.2919f, -0.3628f)),
    ];

    /// The tongue out, licking: each of its bones moved this far (m, the shape's left / up / out) all the way out.
    private static readonly (string Bone, Vector3 By)[] TongueOut =
    [
        ("j_f_bero_01", new(0f, 0.0045f, 0.027f)),
        ("j_f_bero_02", new(0f, 0.0042f, 0.0265f)),
        ("j_f_bero_03", new(0f, 0.0042f, 0.0265f)),
    ];

    /// Licking: the tongue's middle and tip turned down from the face this far (degrees), waved this far either way.
    private const float TongueDown = 19f, TongueWaveMid = 13f, TongueWaveTip = 22f, TongueTipLag = 35f;

    /// The face's bones that don't move with the mouth, where they are on the face the shape was made on.
    public static readonly (string Bone, Vector3 At)[] Marks =
    [
        ("j_f_eye_l", new(0.0250f, 0.0319f, 0.0390f)),
        ("j_f_eye_r", new(-0.0250f, 0.0319f, 0.0390f)),
        ("j_f_hana_l", new(0.0060f, 0.0010f, 0.0719f)),
        ("j_f_hana_r", new(-0.0060f, 0.0010f, 0.0719f)),
        ("j_f_uhana", new(0.0000f, 0.0187f, 0.0740f)),
        ("j_f_mayu_l", new(0.0448f, 0.0433f, 0.0464f)),
        ("j_f_mayu_r", new(-0.0448f, 0.0433f, 0.0464f)),
        ("j_f_miken_01_l", new(0.0147f, 0.0454f, 0.0659f)),
        ("j_f_miken_01_r", new(-0.0147f, 0.0454f, 0.0659f)),
        ("j_f_face", new(0.0000f, 0.0000f, 0.0000f)),
    ];

    /// The bones the mouth poses (and the jaw roots): left out of the reactive face while the shaft is in the mouth.
    public static readonly HashSet<string> MouthBones = MakeMouthBones();

    private static HashSet<string> MakeMouthBones()
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { "j_ago", "j_f_ago", "j_f_dago", "j_f_bero_01", "j_f_bero_02", "j_f_bero_03", "j_f_hagukiup", "j_f_hagukidn" };
        foreach (var row in Shape) set.Add(row.Bone);
        return set;
    }

    private readonly BodyReactions reactions;
    private readonly FaceBones faces;

    public MouthFace(BodyReactions reactions, FaceBones faces)
    {
        this.reactions = reactions;
        this.faces = faces;
        BodySpots.MouthMiddle = Middle;
    }

    public void Write(BodyFrame frame)
    {
        var now = reactions.Now;
        var dt = Math.Clamp(frame.Dt, 0.001f, 0.1f);
        var tests = reactions.Tests;
        if (tests.Active(now) && (tests.Mouth > 0f || tests.Throat > 0f))
        {
            if (!reactions.Mouths.TryGetValue(tests.Actor, out var t)) reactions.Mouths[tests.Actor] = t = new BodyReactions.MouthState();
            t.Want = tests.Mouth;
            t.Throat = tests.Throat;
            t.Seen = now;
        }
        if (reactions.Mouths.Count > 0)
        {
            List<nint>? gone = null;
            foreach (var (who, m) in reactions.Mouths)
            {
                var fresh = now - m.Seen < 0.2;
                var want = fresh ? m.Want : 0f;
                m.Open += (want - m.Open) * (1 - MathF.Exp(-dt * (want > m.Open ? 9f : 5f)));
                var hollowWant = fresh && m.Want > 0.2f ? Math.Clamp(m.Pull / 0.25f, 0f, 1f) : 0f;
                var throatWant = fresh ? m.Throat : 0f;
                m.ThroatShown += (throatWant - m.ThroatShown) * (1 - MathF.Exp(-dt * (throatWant > m.ThroatShown ? 10f : 5f)));
                m.Hollow += (hollowWant - m.Hollow) * (1 - MathF.Exp(-dt * (hollowWant > m.Hollow ? 10f : 4f)));
                var tongueWant = fresh ? m.Tongue : 0f;
                m.TongueShown += (tongueWant - m.TongueShown) * (1 - MathF.Exp(-dt * (tongueWant > m.TongueShown ? 10f : 5f)));
                if (!fresh && m.Open < 0.003f && m.Hollow < 0.003f && m.ThroatShown < 0.003f && m.TongueShown < 0.003f)
                {
                    (gone ??= []).Add(who);
                    continue;
                }
                var body = frame.BodyOf(who);
                if (body == null)
                {
                    if (!DpsAlive(who)) (gone ??= []).Add(who);
                    continue;
                }
                try
                {
                    var settings = reactions.SettingsOf(who);
                    var thick = Math.Clamp((m.Girth - 1.2f) / 0.8f, 0f, 1f);
                    // The tongue out with the mouth's own posing off: the jaw only ajar for it.
                    var tongue = Math.Clamp(m.TongueShown, 0f, 1f);
                    if ((settings.MouthOpens || tongue > 0.003f) && !reactions.FarFromCamera(body))
                    {
                        var pose = faces.Begin(body, frame.Number);
                        if (pose != null)
                            Pose(body, pose, settings.MouthOpens ? ReactionMath.SmoothStep(m.Open) : 0.3f * tongue, ReactionMath.SmoothStep(m.Hollow), thick,
                                settings.MouthJaw, true, out _, tongue, m.TonguePhase);
                    }
                    if (settings.Throat > 0f) Throat(body, ReactionMath.SmoothStep(m.ThroatShown) * settings.Throat * (1f + 0.5f * thick));
                }
                catch (Exception ex)
                {
                    Plugin.Log.Warning($"[mouth] {ex.Message}");
                }
            }
            if (gone != null)
                foreach (var who in gone) reactions.Mouths.Remove(who);
        }
        faces.Settle(frame);
    }

    private static bool DpsAlive(nint actor) => Dps.DpsState.Alive(actor);

    /// The middle of the mouth opened as wide as it goes round this one (model space): where the shaft goes in.
    private Vector3? Middle(Body body)
    {
        var pose = FaceBones.Find(body);
        if (pose == null) return null;
        var thick = reactions.Mouths.TryGetValue(body.Actor, out var m) ? Math.Clamp((m.Girth - 1.2f) / 0.8f, 0f, 1f) : 0f;
        return Pose(body, pose, 1f, 0f, thick, reactions.SettingsOf(body.Actor).MouthJaw, false, out var middle) ? middle : null;
    }

    /// The throat swelled: the neck bone widened across, more front to back than side to side.
    private static void Throat(Body body, float swell)
    {
        if (swell < 0.002f) return;
        var pose = body.Pose;
        int neck = body.Index("j_kubi"), head = body.Index("j_kao");
        var bone = Bones.At(pose, neck);
        if (bone == null) return;
        var s = *bone;
        // Its own axes: the one along the neck left; of the other two, the one facing forward swells the more.
        var back = Quaternion.Inverse(Bones.Rotation(s));
        var along = head >= 0 && head < pose->ModelPose.Length
            ? Bones.SafeNormal(Vector3.Transform(Bones.Translation(pose->ModelPose[head]) - Bones.Translation(s), back), Vector3.UnitX)
            : Vector3.UnitX;
        var forward = Bones.SafeNormal(Vector3.Transform(Vector3.UnitZ, back), Vector3.UnitZ);
        var a = new[] { MathF.Abs(along.X), MathF.Abs(along.Y), MathF.Abs(along.Z) };
        var length = a[0] >= a[1] && a[0] >= a[2] ? 0 : a[1] >= a[2] ? 1 : 2;
        var f = new[] { MathF.Abs(forward.X), MathF.Abs(forward.Y), MathF.Abs(forward.Z) };
        f[length] = -1;
        var front = f[0] >= f[1] && f[0] >= f[2] ? 0 : f[1] >= f[2] ? 1 : 2;
        var grow = new[] { 1f, 1f, 1f };
        for (var i = 0; i < 3; i++)
            if (i != length) grow[i] = 1f + swell * (i == front ? 0.54f : 0.35f);
        *bone = Bones.Make(Bones.Translation(s), Bones.Rotation(s), Bones.Scale(s) * new Vector3(grow[0], grow[1], grow[2]));
    }

    /// The mouth posed (<paramref name="write"/> false: only worked out, nothing changed); <paramref name="middle"/>: the
    /// middle of the lips as they'd be; <paramref name="tongue"/>: how far the tongue's out (0..1) and <paramref name="phase"/>
    /// where in its wave (radians; NaN not waved).
    private bool Pose(Body body, hkaPose* pose, float open, float hollow, float thick, float jaw, bool write, out Vector3 middle,
        float tongue = 0f, float phase = float.NaN)
    {
        middle = default;
        var parents = pose->Skeleton->ParentIndices;
        var count = Math.Min(pose->Skeleton->Bones.Length, pose->ModelPose.Length);
        var rows = RowsOf(pose);
        int cheekL = FaceIndex(pose, "j_f_hoho_l"), cheekR = FaceIndex(pose, "j_f_hoho_r");
        var row = new Dictionary<int, int>();
        for (var k = 0; k < rows.Length; k++)
            if (rows[k] >= 0 && rows[k] < count) row[rows[k]] = k;
        if (row.Count == 0) return false;
        // What hangs on a moved bone goes with it.
        var follow = new List<(int Bone, int Lead)>();
        for (var i = 0; i < count; i++)
        {
            if (row.ContainsKey(i)) continue;
            for (var p = i < parents.Length ? parents[i] : -1; p >= 0 && p < parents.Length; p = parents[p])
                if (row.ContainsKey(p))
                {
                    follow.Add((i, p));
                    break;
                }
        }
        var start = new Dictionary<int, hkQsTransformf>();
        void Take(int i)
        {
            if (i < 0 || i >= count || start.ContainsKey(i)) return;
            start[i] = write ? pose->ModelPose[i] : faces.Peek(body.Actor, i, pose->ModelPose[i]);
        }
        foreach (var i in row.Keys) Take(i);
        foreach (var (i, _) in follow) Take(i);
        Take(cheekL);
        Take(cheekR);
        Vector3 At(int i) => start.TryGetValue(i, out var t) ? Bones.Translation(t) : Bones.Translation(pose->ModelPose[i]);

        // The face's own directions as the shape has them, from the face's bones that don't move with the mouth; that also
        // gives how big this face is.
        var fit = new List<(Vector3 Here, Vector3 There)>();
        foreach (var (name, there) in Marks)
            if (FaceIndex(pose, name) is var i and >= 0 && i < count) fit.Add((At(i), there));
        if (!ReactionMath.Fit(fit, out var o, out var size, out _)) return false;
        var toLeft = Bones.SafeNormal(ReactionMath.Map(o, Vector3.UnitX), Vector3.UnitX);
        // How far: as open as it is, by the receiver's own jaw (20 being the shape as made). How big: the shape as made
        // round the thickest; round a thinner one the same ring of lips drawn in round its middle.
        var full = open * Math.Clamp(jaw / 20f, 0f, 2f);
        var ring = 0.8f + 0.2f * thick;
        // The lips' ring drawn in only as far as it's open: shut, the lips as they are.
        var lipRing = 1f + (ring - 1f) * Math.Clamp(open, 0f, 1f);
        static bool IsLip(string bone) => bone.Contains("lip", StringComparison.Ordinal);
        var atFull = new Dictionary<int, Vector3>();
        var centre = Vector3.Zero;
        var closed = Vector3.Zero;
        var centreN = 0;
        foreach (var (i, k) in row)
        {
            if (!start.TryGetValue(i, out var s)) continue;
            var p = Bones.Translation(s) + ReactionMath.Map(o, Shape[k].Move) * (full * size);
            atFull[i] = p;
            if (!IsLip(Shape[k].Bone)) continue;
            centre += p;
            closed += Bones.Translation(s);
            centreN++;
        }
        if (centreN == 0) return false;
        centre /= centreN;
        closed /= centreN;
        // A smaller ring: its middle only part of the way down from where the lips meet; the upper lip stays up.
        var ringCentre = Vector3.Lerp(closed, centre, lipRing);
        var result = new Dictionary<int, hkQsTransformf>();
        int tongueMid = -1, tongueTip = -1;
        var tongueMidTurn = Quaternion.Identity;
        foreach (var (i, k) in row)
        {
            if (!start.TryGetValue(i, out var s) || !atFull.TryGetValue(i, out var p)) continue;
            var shape = Shape[k];
            var lip = IsLip(shape.Bone);
            var from = Bones.Translation(s);
            var to = lip ? ringCentre + (p - centre) * lipRing : from + (p - from) * ring;
            var amount = lip ? full : full * ring;
            var spin = ReactionMath.TurnHere(o, ReactionMath.ScaleTurn(shape.Turn, amount));
            var q = Quaternion.Normalize(spin * Bones.Rotation(s));
            var at = to;
            // Stretched as the shape has it (less round a smaller ring): each of the bone's own axes as long as it makes it.
            var stretchBy = full * ring;
            var st = shape.Stretch;
            var sh = shape.Shear;
            var d = new double[3, 3] { { st.X, sh.X, sh.Y }, { sh.X, st.Y, sh.Z }, { sh.Y, sh.Z, st.Z } };
            var dm = ReactionMath.Mul(ReactionMath.Mul(o, d), ReactionMath.Transpose(o));
            float Along(Vector3 axis)
            {
                var g = Vector3.Transform(axis, q);
                var dg = ReactionMath.Map(dm, g);
                return Math.Clamp((g + dg * stretchBy).Length(), 0.25f, 4f);
            }
            var scale = Bones.Scale(s) * new Vector3(Along(Vector3.UnitX), Along(Vector3.UnitY), Along(Vector3.UnitZ));
            if (tongue > 0.001f)
            {
                foreach (var (tongueBone, tongueBy) in TongueOut)
                    if (tongueBone == shape.Bone)
                    {
                        var push = ReactionMath.Map(o, tongueBy) * (size * tongue);
                        if (float.IsFinite(push.X + push.Y + push.Z)) at += push;
                    }
                // Waved: turned down about the face's own left, less what the shape's own turn has done already.
                var down = !float.IsFinite(phase) ? float.NaN
                    : shape.Bone == "j_f_bero_02" ? TongueDown + TongueWaveMid * MathF.Cos(phase)
                    : shape.Bone == "j_f_bero_03" ? TongueDown + TongueWaveTip * MathF.Cos(phase - TongueTipLag * MathF.PI / 180f) : float.NaN;
                if (float.IsFinite(down))
                {
                    var own = 2f * MathF.Atan2(shape.Turn.X, shape.Turn.W) * amount;
                    var wave = ReactionMath.TurnHere(o, Quaternion.CreateFromAxisAngle(Vector3.UnitX, (down * MathF.PI / 180f - own) * tongue));
                    var bent = Quaternion.Normalize(wave * q);
                    if (float.IsFinite(bent.W + bent.X)) q = bent;
                    if (shape.Bone == "j_f_bero_02")
                    {
                        tongueMid = i;
                        tongueMidTurn = wave;
                    }
                    else tongueTip = i;
                }
            }
            result[i] = Bones.Make(at, q, scale);
        }
        // The tip hangs off the middle: swung down or up with it.
        if (tongueMid >= 0 && tongueTip >= 0 && result.TryGetValue(tongueMid, out var mid) && result.TryGetValue(tongueTip, out var tip))
        {
            var pivot = Bones.Translation(mid);
            var swung = pivot + Vector3.Transform(Bones.Translation(tip) - pivot, tongueMidTurn);
            if (float.IsFinite(swung.X + swung.Y + swung.Z)) result[tongueTip] = Bones.Make(swung, Bones.Rotation(tip), Bones.Scale(tip));
        }
        // The cheeks: drawn in as it pulls back.
        void Shift(int i, Vector3 by)
        {
            if (i < 0 || !start.TryGetValue(i, out var s)) return;
            var r = result.TryGetValue(i, out var had) ? had : s;
            result[i] = Bones.Make(Bones.Translation(r) + by, Bones.Rotation(r), Bones.Scale(r));
        }
        Shift(cheekL, -toLeft * (0.006f * size * hollow));
        Shift(cheekR, toLeft * (0.006f * size * hollow));
        var lips = Vector3.Zero;
        var lipN = 0;
        foreach (var (i, r) in result)
            if (row.TryGetValue(i, out var k) && IsLip(Shape[k].Bone))
            {
                lips += Bones.Translation(r);
                lipN++;
            }
        if (lipN == 0) return false;
        middle = lips / lipN;
        if (!write) return true;
        foreach (var (i, r) in result) faces.Write(body, pose, i, r);
        // What hangs on them: carried along as they moved.
        foreach (var (i, lead) in follow)
        {
            if (!start.TryGetValue(i, out var s) || !start.TryGetValue(lead, out var ls) || !result.TryGetValue(lead, out var lr)) continue;
            var turn = Quaternion.Normalize(Bones.Rotation(lr) * Quaternion.Inverse(Bones.Rotation(ls)));
            var at = Bones.Translation(lr) + Vector3.Transform(Bones.Translation(s) - Bones.Translation(ls), turn);
            faces.Write(body, pose, i, Bones.Make(at, Quaternion.Normalize(turn * Bones.Rotation(s)), Bones.Scale(s)));
        }
        return true;
    }

    private static readonly Dictionary<nint, int[]> rowsOf = [];
    private static readonly Dictionary<(nint, string), int> faceIndex = [];

    private static int[] RowsOf(hkaPose* pose)
    {
        if (rowsOf.TryGetValue((nint)pose->Skeleton, out var rows)) return rows;
        if (rowsOf.Count > 64) rowsOf.Clear();
        rows = new int[Shape.Length];
        for (var k = 0; k < rows.Length; k++) rows[k] = FaceIndex(pose, Shape[k].Bone);
        return rowsOf[(nint)pose->Skeleton] = rows;
    }

    private static int FaceIndex(hkaPose* pose, string name)
    {
        var key = ((nint)pose->Skeleton, name);
        if (faceIndex.TryGetValue(key, out var i)) return i;
        if (faceIndex.Count > 4096) faceIndex.Clear();
        return faceIndex[key] = FaceBones.Bone(pose, name);
    }
}
