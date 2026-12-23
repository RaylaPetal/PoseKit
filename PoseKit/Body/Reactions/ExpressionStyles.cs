using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Reactions;

/// <summary>The parts of a face an expression style paces separately.</summary>
public enum FaceRegion
{
    Eyes,
    Brows,
    Cheeks,
    Mouth,
    Tongue,
}

/// <summary>An expression style: two poses over the same bones (the one it rests in, the one it goes to), which part
/// of the face each bone belongs to, how it paces between them, and whether it blinks.</summary>
/// <remarks>The id is sent to the partner and saved: it stays the same whatever the order or the name shown.</remarks>
public sealed record ExprStyle(int Id, string Name, FaceDelta[] Face, FaceDelta[] Accent, FaceRegion[] Regions, FaceBeat Beat, bool Blinks);

/// <summary>
/// Expression styles: a face held through a DPS instead of the reactive ones, moving between two poses with how far
/// gone its wearer is, each impact and each wave. The reactions still play on top, lighter, on the brows and cheeks only.
/// Also the small overlay poses the face's motion blends (an open mouth, a gasp, wide eyes, the tongue out), cut from
/// the game's own face poses once.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ExpressionStyles.cs and
/// ExpressionPreviews.cs. The tongue-out pose is its table of numbers; the styles are its mixes of the poses in
/// <see cref="FacePoses"/>, with its ids. Its capture and preview tools aren't ported.</remarks>
public static class ExpressionStyles
{
    public const int AhegaoId = 18;

    /// Eyes rolled up, brows raised, jaw dropped, tongue out: the source of the tongue's pose and the rolled eyes.
    public static readonly FaceDelta[] Ahegao = {
        new("j_f_ago", new(-0.00000f, -0.00000f, -0.00000f), new(-0.00000f, -0.00000f, -0.14656f, 0.98920f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dhoho_l", new(-0.00034f, 0.00015f, -0.00041f), new(-0.01014f, 0.02025f, 0.01036f, 0.99969f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dhoho_r", new(-0.00037f, -0.00002f, 0.00041f), new(0.01014f, -0.02025f, 0.01036f, 0.99969f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmemoto_l", new(0.00029f, 0.00123f, -0.00040f), new(0.01934f, -0.01375f, -0.02805f, 0.99932f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmemoto_r", new(0.00024f, 0.00098f, 0.00086f), new(-0.01934f, 0.01375f, -0.02805f, 0.99932f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmiken_l", new(0.00166f, -0.00097f, -0.00037f), new(0.00760f, 0.02384f, -0.03765f, 0.99898f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmiken_r", new(0.00164f, -0.00106f, 0.00010f), new(-0.00760f, -0.02384f, -0.03765f, 0.99898f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dslip_l", new(-0.00472f, -0.00393f, -0.00104f), new(0.14327f, 0.00221f, 0.16057f, 0.97657f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dslip_r", new(-0.00500f, -0.00436f, -0.00100f), new(-0.14327f, -0.00221f, 0.16057f, 0.97657f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_eye_l", new(0.00003f, -0.00003f, 0.00001f), new(-0.00369f, -0.05984f, 0.06142f, 0.99631f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_eye_r", new(-0.00000f, -0.00002f, -0.00002f), new(0.00587f, 0.02938f, 0.08826f, 0.99565f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_hana_l", new(-0.00053f, 0.00026f, -0.00050f), new(0.00898f, -0.00311f, -0.00311f, 0.99995f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_hana_r", new(-0.00057f, 0.00006f, 0.00052f), new(-0.00898f, 0.00311f, -0.00311f, 0.99995f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_hoho_l", new(-0.00062f, 0.00269f, 0.00080f), new(0.01857f, -0.01459f, 0.04040f, 0.99890f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_hoho_r", new(-0.00061f, 0.00280f, 0.00023f), new(-0.01857f, 0.01459f, 0.04040f, 0.99890f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mab_l", new(0.00001f, -0.00002f, 0.00001f), new(0.03856f, 0.00155f, 0.06749f, 0.99697f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mab_r", new(0.00001f, -0.00002f, -0.00002f), new(-0.03856f, -0.00156f, 0.06749f, 0.99697f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mayu_l", new(-0.00161f, 0.00013f, -0.00059f), new(0.20042f, -0.02901f, -0.00404f, 0.97927f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mayu_r", new(-0.00165f, -0.00008f, 0.00047f), new(-0.20042f, 0.02901f, -0.00404f, 0.97927f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_miken_01_l", new(0.00582f, -0.00932f, 0.00056f), new(0.03662f, 0.00725f, -0.03593f, 0.99866f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_miken_01_r", new(0.00599f, -0.00849f, -0.00362f), new(-0.03662f, -0.00726f, -0.03593f, 0.99866f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mmayu_l", new(0.00026f, -0.00249f, 0.00099f), new(0.00262f, -0.03489f, -0.02279f, 0.99913f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mmayu_r", new(0.00038f, -0.00193f, -0.00184f), new(-0.00262f, 0.03489f, -0.02279f, 0.99913f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_shoho_l", new(-0.00171f, -0.00043f, -0.00187f), new(0.00614f, -0.01622f, -0.01138f, 0.99978f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_shoho_r", new(-0.00185f, -0.00108f, 0.00142f), new(-0.00614f, 0.01622f, -0.01138f, 0.99978f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_uhana", new(0.00056f, -0.00016f, -0.00001f), new(-0.00000f, 0.00000f, -0.00484f, 0.99999f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_ulip_01_l", new(-0.00237f, 0.00163f, 0.00013f), new(-0.00140f, 0.00993f, -0.00725f, 0.99992f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_ulip_01_r", new(-0.00236f, 0.00157f, 0.00030f), new(0.00384f, -0.00985f, -0.00725f, 0.99992f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_umlip_01_l", new(-0.00239f, -0.00037f, -0.00435f), new(0.01685f, 0.00826f, -0.00700f, 0.99980f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_umlip_01_r", new(-0.00272f, -0.00197f, 0.00372f), new(-0.01685f, -0.00826f, -0.00700f, 0.99980f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_uslip_l", new(-0.00958f, 0.00098f, -0.00047f), new(-0.06335f, -0.00761f, -0.45562f, 0.88788f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_uslip_r", new(-0.00984f, 0.00053f, -0.00019f), new(0.06335f, 0.00761f, -0.45562f, 0.88788f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_bero_01", new(0.04023f, 0.01215f, 0.00149f), new(-0.03663f, 0.07849f, -0.16072f, 0.98319f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dlip_01_l", new(0.00091f, -0.00119f, -0.00039f), new(0.01150f, 0.01212f, -0.16305f, 0.98648f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dlip_01_r", new(0.00092f, -0.00124f, -0.00014f), new(-0.01150f, -0.01212f, -0.16305f, 0.98648f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmlip_01_l", new(-0.00191f, -0.00070f, -0.00362f), new(0.01546f, 0.01502f, -0.02936f, 0.99934f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmlip_01_r", new(-0.00178f, -0.00207f, 0.00313f), new(-0.01546f, -0.01503f, -0.02936f, 0.99934f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabdn_01_l", new(-0.00000f, -0.00013f, 0.00001f), new(0.02435f, 0.00455f, -0.03013f, 0.99924f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabdn_01_r", new(-0.00001f, -0.00012f, -0.00006f), new(-0.02456f, -0.00323f, 0.02375f, 0.99941f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabup_01_l", new(0.00002f, 0.00002f, 0.00000f), new(0.00000f, 0.00000f, -0.09173f, 0.99578f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabup_01_r", new(0.00002f, 0.00002f, 0.00001f), new(0.00000f, 0.00000f, -0.07983f, 0.99681f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_miken_02_l", new(-0.01928f, 0.01945f, 0.00101f), new(-0.25419f, 0.21939f, 0.63794f, 0.69303f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_miken_02_r", new(-0.01920f, 0.01884f, 0.00522f), new(0.33577f, 0.00138f, 0.02625f, 0.94158f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_ulip_02_l", new(-0.00032f, 0.00121f, -0.00008f), new(0.05803f, 0.02003f, 0.00829f, 0.99808f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_ulip_02_r", new(-0.00031f, 0.00108f, 0.00054f), new(-0.05803f, -0.02003f, 0.00829f, 0.99808f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_umlip_02_l", new(0.00013f, 0.00063f, -0.00038f), new(0.00933f, 0.00276f, 0.00138f, 0.99995f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_umlip_02_r", new(0.00023f, 0.00042f, 0.00056f), new(-0.00933f, -0.00276f, 0.00138f, 0.99995f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_bero_02", new(-0.00791f, -0.00274f, -0.00105f), new(0.00076f, 0.00150f, -0.07731f, 0.99701f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dlip_02_l", new(0.00036f, 0.00079f, 0.00002f), new(-0.00898f, -0.00864f, -0.02798f, 0.99953f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dlip_02_r", new(0.00037f, 0.00079f, 0.00005f), new(0.00898f, 0.00864f, -0.02798f, 0.99953f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmlip_02_l", new(0.00077f, 0.00040f, -0.00043f), new(-0.00898f, 0.00035f, -0.05528f, 0.99843f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_dmlip_02_r", new(0.00090f, 0.00015f, 0.00032f), new(0.00898f, -0.00035f, -0.05528f, 0.99843f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabdn_02out_l", new(-0.00002f, 0.00002f, 0.00000f), new(-0.01589f, 0.00000f, -0.00794f, 0.99984f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabdn_02out_r", new(-0.00002f, 0.00002f, 0.00001f), new(0.01589f, -0.00000f, -0.00794f, 0.99984f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabdn_03in_l", new(0.00002f, -0.00002f, -0.00000f), new(0.00587f, -0.00000f, -0.00276f, 0.99998f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabdn_03in_r", new(0.00001f, -0.00002f, -0.00001f), new(-0.00587f, 0.00000f, -0.00276f, 0.99998f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabup_02out_l", new(-0.00002f, 0.00003f, -0.00000f), new(-0.01589f, -0.00000f, -0.00794f, 0.99984f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabup_02out_r", new(-0.00002f, 0.00003f, 0.00001f), new(0.01589f, -0.00000f, -0.00794f, 0.99984f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabup_03in_l", new(0.00001f, -0.00002f, 0.00000f), new(0.00587f, -0.00000f, -0.00276f, 0.99998f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_mabup_03in_r", new(0.00001f, -0.00002f, -0.00001f), new(-0.00587f, -0.00000f, -0.00276f, 0.99998f), new(1.00000f, 1.00000f, 1.00000f)),
        new("j_f_bero_03", new(0.00000f, 0.00000f, 0.00000f), new(-0.00041f, -0.01351f, -0.03015f, 0.99945f), new(1.00000f, 1.00000f, 1.00000f)),
    };

    /// A bone's part of the face, for turning one up or down in a mix.
    public static string Part(string bone) =>
        bone.StartsWith("j_f_bero", StringComparison.Ordinal) ? "tongue" : bone is "j_f_ago" or "j_ago" or "j_f_dago" ? "jaw" :
        bone.StartsWith("j_f_eye", StringComparison.Ordinal) ? "eyes" :
        bone.Contains("mab") ? "lids" : bone.Contains("ulip") || bone.Contains("uslip") || bone.Contains("umlip") ? "upperlip" :
        bone.Contains("dlip") || bone.Contains("dslip") || bone.Contains("dmlip") ? "lowerlip" :
        bone.Contains("mayu") || bone.Contains("miken") ? "brows" : "cheeks";

    public static FaceRegion Region(string bone) => Part(bone) switch
    {
        "eyes" or "lids" => FaceRegion.Eyes,
        "brows" => FaceRegion.Brows,
        "jaw" or "upperlip" or "lowerlip" => FaceRegion.Mouth,
        "tongue" => FaceRegion.Tongue,
        _ => FaceRegion.Cheeks,
    };

    /// Poses mixed into one: each's change taken that far, its parts turned up or down ("jaw=0.5,eyes=0").
    public static FaceDelta[] Mix(params (FaceDelta[] Pose, float Weight, string Parts)[] mix)
    {
        var order = new List<string>();
        var moves = new Dictionary<string, (Vector3 Move, Quaternion Turn, Vector3 Size)>(StringComparer.Ordinal);
        foreach (var (pose, weight, parts) in mix)
        {
            var by = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var one in parts.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = one.Split('=');
                if (kv.Length == 2 && float.TryParse(kv[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f)) by[kv[0].Trim()] = f;
            }
            foreach (var d in pose)
            {
                var w = weight * (by.TryGetValue(Part(d.Bone), out var part) ? part : 1f);
                if (w == 0f) continue;
                if (!moves.TryGetValue(d.Bone, out var was))
                {
                    order.Add(d.Bone);
                    was = (Vector3.Zero, Quaternion.Identity, Vector3.One);
                }
                moves[d.Bone] = (was.Move + d.Move * w, Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, d.Turn, w) * was.Turn), was.Size + (d.Size - Vector3.One) * w);
            }
        }
        var result = new FaceDelta[order.Count];
        for (var i = 0; i < order.Count; i++)
        {
            var m = moves[order[i]];
            result[i] = new FaceDelta(order[i], m.Move, m.Turn, m.Size);
        }
        return result;
    }

    private static FaceDelta Neutral(string bone) => new(bone, Vector3.Zero, Quaternion.Identity, Vector3.One);

    public static FaceDelta Between(FaceDelta a, FaceDelta b, float t) =>
        new(a.Bone, Vector3.Lerp(a.Move, b.Move, t), Quaternion.Normalize(Quaternion.Slerp(a.Turn, b.Turn, t)), Vector3.Lerp(a.Size, b.Size, t));

    // Made when first wanted: the poses they mix are another file's statics.
    private static readonly Lazy<ExprStyle[]> Made = new(Make);
    private static readonly Lazy<Dictionary<int, ExprStyle>> Ids = new(() =>
    {
        var index = new Dictionary<int, ExprStyle>();
        foreach (var style in All) index.Add(style.Id, style);
        return index;
    });

    public static ExprStyle[] All => Made.Value;

    /// The style of an id; 0 or unknown: none (Automatic, the reactive faces).
    public static ExprStyle? ById(int id) => id > 0 && Ids.Value.TryGetValue(id, out var style) ? style : null;

    /// Eyes this style rolls back: they stay so, not on a target.
    public static bool RollsEyes(ExprStyle? style) => style?.Id is 14 or AhegaoId;

    private static ExprStyle[] Make()
    {
        // The jaw and lips stay from the same recording; the lids, brows and cheeks can each tell a different part of it.
        static FaceDelta[] Pose(FaceDelta[] mouth, FaceDelta[] eyes, FaceDelta[] brows, FaceDelta[] cheeks,
            float lips = 1, float lids = 1, float brow = 1, float cheek = 1, float roll = 0)
        {
            var bones = new Dictionary<string, FaceDelta>(StringComparer.Ordinal);
            void Put(FaceDelta d, float weight) => bones[d.Bone] = Between(Neutral(d.Bone), d, weight);
            void Take(FaceDelta[] pose, FaceRegion region, float weight)
            {
                foreach (var d in pose)
                    if (Region(d.Bone) == region) Put(d, weight);
            }
            Take(mouth, FaceRegion.Mouth, lips);
            Take(eyes, FaceRegion.Eyes, lids);
            Take(brows, FaceRegion.Brows, brow);
            Take(cheeks, FaceRegion.Cheeks, cheek);
            if (roll > 0)
                foreach (var d in Ahegao)
                    if (d.Bone is "j_f_eye_l" or "j_f_eye_r") Put(d, roll);
            return new List<FaceDelta>(bones.Values).ToArray();
        }

        var styles = new List<ExprStyle>();
        void Add(int id, string name, FaceDelta[] from, FaceDelta[] to, FaceBeat beat, bool blinks = true)
        {
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var d in from) index.TryAdd(d.Bone, index.Count);
            foreach (var d in to) index.TryAdd(d.Bone, index.Count);
            var a = new FaceDelta[index.Count];
            var b = new FaceDelta[index.Count];
            var regions = new FaceRegion[index.Count];
            foreach (var (bone, i) in index)
            {
                a[i] = b[i] = Neutral(bone);
                regions[i] = Region(bone);
            }
            foreach (var d in from) a[index[d.Bone]] = d;
            foreach (var d in to) b[index[d.Bone]] = d;
            styles.Add(new ExprStyle(id, name, a, b, regions, beat, blinks));
        }

        Add(AhegaoId, "Ahegao",
            Pose(FacePoses.Gasp, FacePoses.Gasp, FacePoses.Worried, FacePoses.Gasp, lips: .82f, roll: .62f),
            Pose(FacePoses.Gasp, FacePoses.Wince, FacePoses.Gasp, FacePoses.Wince, roll: 1f), FaceBeat.Flutter, false);
        Add(1, "Warm smile",
            Pose(FacePoses.Smile, FacePoses.Relaxed, FacePoses.Calm, FacePoses.Smile, lips: .55f, cheek: .5f),
            Pose(FacePoses.Smile, FacePoses.GiverSmile, FacePoses.Smile, FacePoses.Smile, brow: .55f), FaceBeat.Smile);
        Add(2, "Excited",
            Pose(FacePoses.GiverSmile, FacePoses.Worried, FacePoses.Worried, FacePoses.Relaxed, brow: .7f),
            Pose(FacePoses.Smile, FacePoses.GiverLidded, FacePoses.Worried, FacePoses.Smile, lips: .72f, lids: .85f), FaceBeat.Slow);
        Add(4, "Smirk",
            Pose(FacePoses.Smirk, FacePoses.GiverFocus, FacePoses.GiverStrain, FacePoses.Smirk, lids: .65f, brow: .6f),
            Pose(FacePoses.Smirk, FacePoses.Smirk, FacePoses.Gasp, FacePoses.Smile, lips: 1.08f, brow: .8f), FaceBeat.Smile);
        Add(8, "Very sleepy",
            Pose(FacePoses.Worried, FacePoses.Worried, FacePoses.Worried, FacePoses.Worried),
            Pose(FacePoses.Wince, FacePoses.Blink, FacePoses.Wince, FacePoses.Wince, lids: .92f), FaceBeat.Slow, false);
        Add(9, "Needy",
            Pose(FacePoses.GiverStrain, FacePoses.GiverFocus, FacePoses.GiverStrain, FacePoses.GiverFocus, lids: .55f),
            Pose(FacePoses.Wince, FacePoses.GiverFocus, FacePoses.GiverStrain, FacePoses.Wince), FaceBeat.Smile);
        Add(12, "Sleepy",
            Pose(FacePoses.Relaxed, FacePoses.Relaxed, FacePoses.Relaxed, FacePoses.Relaxed),
            Pose(FacePoses.GiverOpen, FacePoses.GiverLidded, FacePoses.Calm, FacePoses.Relaxed, lids: .9f), FaceBeat.Slow);
        Add(14, "Eyes rolling back",
            Pose(FacePoses.Gasp, FacePoses.GiverSmile, FacePoses.Gasp, FacePoses.Gasp, lips: .64f, roll: .45f),
            Pose(FacePoses.Gasp, FacePoses.Wince, FacePoses.Wince, FacePoses.Wince, roll: 1f), FaceBeat.Slow, false);
        return styles.ToArray();
    }

    /// <summary>The style as it is this frame, written into <paramref name="output"/> (as long as the style's poses):
    /// how far from its resting pose to the other, by the wearer's own activity; the mouth a little behind the rest.</summary>
    /// <param name="styleMouth">The mouth's own eased share, kept by the caller.</param>
    public static void Animate(ExprStyle style, FaceMotion motion, float arousalShown, float age, float dt, ref float styleMouth, FaceDelta[] output)
    {
        var energy = Math.Clamp((arousalShown - .15f) / .85f + .22f * motion.Pace + .36f * motion.Tension - .42f * motion.Rest, 0f, 1f);
        var hit = MathF.Max(motion.Kick, motion.Wave);
        var breath = .5f + .5f * MathF.Sin(1.65f * age);
        var accent = style.Beat switch
        {
            FaceBeat.Slow => .12f + .5f * energy + .26f * hit + .12f * breath,
            FaceBeat.Surprise => .12f * energy + .93f * hit,
            FaceBeat.Laugh => .19f * energy + .88f * hit,
            FaceBeat.Flutter => .1f + .53f * energy + .42f * hit,
            _ => .12f + .38f * energy + .46f * hit + .08f * breath,
        };
        accent = Math.Clamp(accent + .18f * motion.Voice + .14f * motion.Wave, 0, 1);
        var eyes = accent;
        if (style.Beat == FaceBeat.Flutter) eyes *= 1f - (.04f + .16f * energy) * (.5f + .5f * MathF.Sin(age * 13f));
        var lag = style.Beat switch { FaceBeat.Slow => .26f, FaceBeat.Laugh => .055f, _ => .11f };
        styleMouth += (accent - styleMouth) * (1f - MathF.Exp(-dt / lag));
        var cheeks = (accent + styleMouth) * .5f;
        for (var i = 0; i < output.Length && i < style.Face.Length; i++)
        {
            var w = style.Regions[i] switch
            {
                FaceRegion.Eyes => eyes,
                FaceRegion.Brows => accent,
                FaceRegion.Cheeks => cheeks,
                _ => styleMouth,
            };
            output[i] = Between(style.Face[i], style.Accent[i], w);
        }
    }

    // ---------------------------------------------------------------- the motion's overlays

    /// The small overlay poses, made once. The eyeballs' direction and the tongue's place stay the style's own even at
    /// full voice.
    public static class Layers
    {
        public static readonly FaceDelta[] Open = Array.FindAll(FacePoses.Moan, d => Region(d.Bone) == FaceRegion.Mouth);
        public static readonly FaceDelta[] Gasp = Array.FindAll(FacePoses.Gasp, d => Region(d.Bone) == FaceRegion.Mouth);
        public static readonly FaceDelta[] Wide = Array.FindAll(FacePoses.Gasp, d => Region(d.Bone) == FaceRegion.Eyes);
        public static readonly FaceDelta[] Tongue = Array.FindAll(Ahegao, d => Region(d.Bone) == FaceRegion.Tongue);
        public static readonly FaceDelta[] TongueMouth = Array.FindAll(Mix((Ahegao, 1f, "upperlip=0.3,lowerlip=0.8")), d => Region(d.Bone) == FaceRegion.Mouth);
        public static readonly FaceDelta[] Tense = Array.FindAll(FacePoses.Wince, d => Region(d.Bone) is FaceRegion.Brows or FaceRegion.Cheeks);
        public static readonly FaceDelta[] Focus = Array.FindAll(FacePoses.GiverStrain, d => Region(d.Bone) is FaceRegion.Brows or FaceRegion.Cheeks);
        public static readonly FaceDelta[] Release = Array.FindAll(FacePoses.Relaxed, d => Region(d.Bone) != FaceRegion.Eyes);
    }

    private static HashSet<string>? styleKept, styleSkipMouth;

    /// What the reactions leave alone over a style: its mouth, tongue, eyes and lids (and the mouth's own bones when a
    /// shaft is in it).
    public static HashSet<string> Skip(HashSet<string>? mouth)
    {
        if (styleKept == null)
        {
            var set = new HashSet<string>(MouthFace.MouthBones, StringComparer.Ordinal);
            foreach (var d in Ahegao)
                if (d.Bone.Contains("lip") || d.Bone.Contains("mab") || d.Bone.StartsWith("j_f_eye", StringComparison.Ordinal)) set.Add(d.Bone);
            styleKept = set;
        }
        if (mouth == null) return styleKept;
        if (styleSkipMouth == null)
        {
            var both = new HashSet<string>(styleKept, StringComparer.Ordinal);
            both.UnionWith(mouth);
            styleSkipMouth = both;
        }
        return styleSkipMouth;
    }
}
