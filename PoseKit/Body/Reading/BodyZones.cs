using System;
using System.Collections.Generic;

namespace PoseKit.Body.Reading;

/// <summary>What part of the body a skin point belongs to (Slappy &amp; Grabby's zone kinds).</summary>
public enum ZoneKind
{
    Butt,
    Breasts,
    Belly,
    Thighs,
    Penis,
    Balls,
    Body,
    Skin,
    Hand,
    Ears,
    Tail,
    Hair,
}

/// <summary>
/// The bones each body part's skin follows, from Slappy &amp; Grabby's zone table (Physics.cs): only what reading the body
/// and the DPS need, so the vertices are classified exactly as S&amp;G classifies them.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public static class BodyZones
{
    /// The penis chains, base to tip: the erect one (index 0) and the flaccid one (index 1). IVCS gives every body these
    /// bones, so their existence says nothing about a penis; the drawn model's skin does.
    public static readonly string[][] PenisChains =
    [
        ["iv_ochinko_a", "iv_ochinko_b", "iv_ochinko_c", "iv_ochinko_d", "iv_ochinko_e", "iv_ochinko_f"],
        ["iv_funyachin_phy_a", "iv_funyachin_phy_b", "iv_funyachin_phy_c", "iv_funyachin_phy_d"],
    ];

    public static readonly string[] ErectBones = PenisChains[0];

    /// Each ball's bones: both, whichever the body has (penis models weight the balls to iv_kougan, some bodies to the physics one).
    public static readonly string[][] BallBones = [["iv_kougan_l", "iv_kintama_phys_l"], ["iv_kougan_r", "iv_kintama_phys_r"]];

    private static string[] ThighFlesh(string side) =>
    [
        $"iv_daitai_phys_{side}", $"nf_iv_daitai_phys_{side}", $"nf_pnty_nf_iv_daitai_phys_{side}", $"nf_pant_nf_iv_daitai_phys_{side}",
        $"ya_daitai_phys_{side}",
    ];

    /// Every zone variant S&amp;G reads skin for, as (kind, bone, carried bones): the zone table, the soft thighs and the belly.
    private static IEnumerable<(ZoneKind Kind, string Bone, string[] Carry)> Variants()
    {
        yield return (ZoneKind.Butt, "iv_shiri_l", ["ya_shiri_phys_l"]);
        yield return (ZoneKind.Butt, "iv_shiri_r", ["ya_shiri_phys_r"]);
        yield return (ZoneKind.Breasts, "j_mune_l", ["iv_c_mune_l", "iv_kyokin_phys_l"]);
        yield return (ZoneKind.Breasts, "j_mune_r", ["iv_c_mune_r", "iv_kyokin_phys_r"]);
        yield return (ZoneKind.Belly, "j_sebo_a", ["iv_fukubu_phys", "iv_fukubu_phys_l", "iv_fukubu_phys_r"]);
        yield return (ZoneKind.Thighs, "j_asi_a_l", ThighFlesh("l"));
        yield return (ZoneKind.Thighs, "j_asi_a_r", ThighFlesh("r"));
        yield return (ZoneKind.Penis, "iv_ochinko_a", []);
        yield return (ZoneKind.Balls, "iv_kintama_phys_l", ["iv_kougan_l", "nf_iv_kintama_phys_l", "nf_pnty_nf_iv_kintama_phys_l", "nf_pant_nf_iv_kintama_phys_l"]);
        yield return (ZoneKind.Balls, "iv_kintama_phys_r", ["iv_kougan_r", "nf_iv_kintama_phys_r", "nf_pnty_nf_iv_kintama_phys_r", "nf_pant_nf_iv_kintama_phys_r"]);
        yield return (ZoneKind.Ears, "j_mimi_l", ["j_zera_a_l", "j_zera_b_l", "j_zerb_a_l", "j_zerb_b_l", "j_zerc_a_l", "j_zerc_b_l", "j_zerd_a_l", "j_zerd_b_l"]);
        yield return (ZoneKind.Ears, "j_mimi_r", ["j_zera_a_r", "j_zera_b_r", "j_zerb_a_r", "j_zerb_b_r", "j_zerc_a_r", "j_zerc_b_r", "j_zerd_a_r", "j_zerd_b_r"]);
        yield return (ZoneKind.Tail, "n_sippo_a", ["n_sippo_b", "n_sippo_c", "n_sippo_d", "n_sippo_e", "j_sippo_a", "j_sippo_b", "j_sippo_c", "j_sippo_d", "j_sippo_e"]);
        yield return (ZoneKind.Thighs, "iv_daitai_phys_l", ThighFlesh("l")[1..]);
        yield return (ZoneKind.Thighs, "iv_daitai_phys_r", ThighFlesh("r")[1..]);
        yield return (ZoneKind.Belly, "iv_fukubu_phys", ["iv_fukubu_phys_l", "iv_fukubu_phys_r", "ya_fukubu_phys"]);
    }

    /// The bones whose skin is read as a part (S&amp;G's SkinBones): butt, breasts, penis, balls, thighs, ears and tail, and
    /// what they carry. The belly isn't one of them: its skin counts as the torso's.
    public static Dictionary<string, ZoneKind> SkinBones()
    {
        var bones = new Dictionary<string, ZoneKind>(StringComparer.Ordinal);
        foreach (var (kind, bone, carry) in Variants())
        {
            if (kind is not (ZoneKind.Butt or ZoneKind.Breasts or ZoneKind.Penis or ZoneKind.Balls or ZoneKind.Thighs or ZoneKind.Ears or ZoneKind.Tail))
                continue;
            bones.TryAdd(bone, kind);
            foreach (var carried in carry) bones.TryAdd(carried, kind);
        }
        foreach (var chain in PenisChains)
            foreach (var link in chain) bones.TryAdd(link, ZoneKind.Penis);
        return bones;
    }
}
