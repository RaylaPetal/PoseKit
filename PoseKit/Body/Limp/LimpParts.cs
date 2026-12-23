using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Limp;

/// <summary>One limp part: the bone, what its end is (two: halfway between), how fast its swinging dies down, how far off
/// the animation it may get (degrees: a joint's reach), and, for a back or a head that stands up off what it hangs on,
/// how hard it's drawn to slumped forward instead of left to gravity (which would only tip it over and spin it).</summary>
public readonly record struct LimpSpec(int Part, string Bone, string Tip, float Damp, float Most, float Slump = 0f, string Tip2 = "", string Hinge = "", bool Short = false);

/// <summary>A way the limp parts move, each number against Classic: gravity, how thick the air is, how far a joint may
/// swing, how hard a back or head slumps, how stiffly a short part springs back, how much the body's jolts swing it, its
/// top speed (m/s).</summary>
public readonly record struct LimpStyle(string Name, string Tip, float Gravity, float Damp, float Reach, float Slump, float Stiff, float Shove, float MaxSpeed);

/// <summary>
/// Which parts of a body can go limp, their bones and limits, and the styles. Parts are bits; the strengths are one per
/// bit (slot 2 unused: S&amp;G's old head).
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Dangle.cs, its tables as they are.</remarks>
public static class LimpParts
{
    public const int Arms = 1, Legs = 2, Torso = 8, Hips = 16, Penis = 32, Head = 64, Hands = 128, Fingers = 256, Feet = 512, Tail = 1024;
    public const int All = Arms | Legs | Torso | Hips | Penis | Head | Hands | Fingers | Feet | Tail;
    public const int Slots = 11;

    /// The parts with a left one and a right one.
    public const int Sided = Arms | Legs | Hands | Fingers | Feet;

    /// What a player starts with: arms, hands and head. Limp legs under a standing animation look broken.
    public const int Usual = Arms | Hands | Head;

    /// The sides left out, as bits beside the parts': a left one's 16 up, a right one's 21 up.
    public static int SideBits(int noLeft, int noRight) => ((noLeft & Sided) << 16) | ((noRight & Sided) << 21);

    /// How limp each part is to begin with (0 to 2), one per bit.
    public static float[] UsualStrengths => [0.5f, 0.6f, 1f, 1f, 1f, 0.7f, 0.7f, 0.6f, 0.6f, 0.5f, 0.8f];

    /// The parts as the settings list them.
    public static readonly (string Name, int Part)[] Named =
    [
        ("Head", Head), ("Torso", Torso), ("Hips", Hips), ("Arms", Arms), ("Hands", Hands), ("Fingers", Fingers), ("Legs", Legs), ("Feet", Feet), ("Tail", Tail), ("Penis", Penis),
    ];

    // Parents first: a part's swing takes what hangs on it along, which then hangs from there.
    public static readonly LimpSpec[] Specs =
    [
        new(Torso, "j_sebo_a", "j_kubi", 5f, 40f, 30f),
        new(Head, "j_kubi", "j_kao", 4f, 50f, 20f, Short: true),
        new(Hips, "j_kosi", "j_asi_b_l", 4f, 45f, 0f, "j_asi_b_r"),
        new(Tail, "n_sippo_a", "n_sippo_b", 3.5f, 70f),
        new(Tail, "n_sippo_b", "n_sippo_c", 3.2f, 60f),
        new(Tail, "n_sippo_c", "n_sippo_d", 3f, 60f),
        new(Tail, "n_sippo_d", "n_sippo_e", 3f, 60f),
        // The penis, link by link down its chain: the erect one's bones (a soft one has its own movement).
        new(Penis, "iv_ochinko_a", "iv_ochinko_b", 2.6f, 35f, Short: true),
        new(Penis, "iv_ochinko_b", "iv_ochinko_c", 2.4f, 30f, Short: true),
        new(Penis, "iv_ochinko_c", "iv_ochinko_d", 2.2f, 30f, Short: true),
        new(Penis, "iv_ochinko_d", "iv_ochinko_e", 2.0f, 30f, Short: true),
        new(Penis, "iv_ochinko_e", "iv_ochinko_f", 1.8f, 30f, Short: true),
        new(Arms, "j_ude_a_l", "j_ude_b_l", 1.6f, 170f),
        new(Arms, "j_ude_a_r", "j_ude_b_r", 1.6f, 170f),
        new(Arms, "j_ude_b_l", "j_te_l", 1.8f, 150f),
        new(Arms, "j_ude_b_r", "j_te_r", 1.8f, 150f),
        new(Hands, "j_te_l", "j_naka_a_l", 2f, 70f, Short: true),
        new(Hands, "j_te_r", "j_naka_a_r", 2f, 70f, Short: true),
        new(Fingers, "j_hito_a_l", "j_hito_b_l", 2f, 60f, Short: true),
        new(Fingers, "j_hito_b_l", "iv_hito_c_l", 2f, 60f, Short: true),
        new(Fingers, "j_naka_a_l", "j_naka_b_l", 2f, 60f, Short: true),
        new(Fingers, "j_naka_b_l", "iv_naka_c_l", 2f, 60f, Short: true),
        new(Fingers, "j_kusu_a_l", "j_kusu_b_l", 2f, 60f, Short: true),
        new(Fingers, "j_kusu_b_l", "iv_kusu_c_l", 2f, 60f, Short: true),
        new(Fingers, "j_ko_a_l", "j_ko_b_l", 2f, 60f, Short: true),
        new(Fingers, "j_ko_b_l", "iv_ko_c_l", 2f, 60f, Short: true),
        new(Fingers, "j_oya_a_l", "j_oya_b_l", 2f, 50f, Short: true),
        new(Fingers, "j_hito_a_r", "j_hito_b_r", 2f, 60f, Short: true),
        new(Fingers, "j_hito_b_r", "iv_hito_c_r", 2f, 60f, Short: true),
        new(Fingers, "j_naka_a_r", "j_naka_b_r", 2f, 60f, Short: true),
        new(Fingers, "j_naka_b_r", "iv_naka_c_r", 2f, 60f, Short: true),
        new(Fingers, "j_kusu_a_r", "j_kusu_b_r", 2f, 60f, Short: true),
        new(Fingers, "j_kusu_b_r", "iv_kusu_c_r", 2f, 60f, Short: true),
        new(Fingers, "j_ko_a_r", "j_ko_b_r", 2f, 60f, Short: true),
        new(Fingers, "j_ko_b_r", "iv_ko_c_r", 2f, 60f, Short: true),
        new(Fingers, "j_oya_a_r", "j_oya_b_r", 2f, 50f, Short: true),
        new(Legs, "j_asi_a_l", "j_asi_b_l", 2.2f, 100f),
        new(Legs, "j_asi_a_r", "j_asi_b_r", 2.2f, 100f),
        new(Legs, "j_asi_b_l", "j_asi_d_l", 2.2f, 120f, Hinge: "j_asi_a_l"),
        new(Legs, "j_asi_b_r", "j_asi_d_r", 2.2f, 120f, Hinge: "j_asi_a_r"),
        new(Feet, "j_asi_d_l", "j_asi_e_l", 2.2f, 45f, Short: true),
        new(Feet, "j_asi_d_r", "j_asi_e_r", 2.2f, 45f, Short: true),
    ];

    /// How far these joints go in the game's own animations (each bone's turn off its rest pose against its parent, about
    /// its rest axes, degrees): the limp parts are kept inside them, a little spare.
    public static readonly Dictionary<string, (Vector3 Min, Vector3 Max)> Limits = new(StringComparer.Ordinal)
    {
        ["j_kubi"] = (new(-42, -40, -56), new(52, 41, 52)),
        ["j_te_l"] = (new(-120, -79, -70), new(115, 78, 62)),
        ["j_asi_d_l"] = (new(-44, -39, -62), new(55, 65, 58)),
        ["j_asi_e_l"] = (new(-7, -34, -56), new(5, 22, 32)),
        ["j_hito_a_l"] = (new(-20, -30, -97), new(32, 10, 31)),
        ["j_hito_b_l"] = (new(0, 0, -140), new(0, 0, 15)),
        ["j_naka_a_l"] = (new(-22, -10, -102), new(10, 16, 27)),
        ["j_naka_b_l"] = (new(0, 0, -139), new(0, 0, 15)),
        ["j_kusu_a_l"] = (new(-32, -14, -104), new(17, 25, 24)),
        ["j_kusu_b_l"] = (new(0, 0, -150), new(0, 0, 15)),
        ["j_ko_a_l"] = (new(-35, -18, -113), new(25, 45, 27)),
        ["j_ko_b_l"] = (new(0, 0, -144), new(0, 0, 15)),
        ["j_oya_a_l"] = (new(-41, -35, -47), new(49, 38, 30)),
        ["j_oya_b_l"] = (new(0, 0, -110), new(0, 0, 15)),
        ["j_te_r"] = (new(-122, -68, -51), new(127, 86, 56)),
        ["j_asi_d_r"] = (new(-51, -59, -64), new(53, 53, 70)),
        ["j_asi_e_r"] = (new(-5, -22, -61), new(4, 34, 32)),
        ["j_hito_a_r"] = (new(-27, -10, -95), new(22, 37, 51)),
        ["j_hito_b_r"] = (new(0, 0, -135), new(0, 0, 15)),
        ["j_naka_a_r"] = (new(-16, -16, -95), new(16, 13, 54)),
        ["j_naka_b_r"] = (new(0, 0, -132), new(0, 0, 15)),
        ["j_kusu_a_r"] = (new(-13, -25, -98), new(29, 11, 57)),
        ["j_kusu_b_r"] = (new(0, 0, -150), new(0, 0, 15)),
        ["j_ko_a_r"] = (new(-14, -45, -113), new(40, 18, 55)),
        ["j_ko_b_r"] = (new(0, 0, -144), new(0, 0, 15)),
        ["j_oya_a_r"] = (new(-30, -40, -48), new(41, 34, 34)),
        ["j_oya_b_r"] = (new(0, 0, -114), new(0, 0, 15)),
        ["n_sippo_a"] = (new(-62, -52, -58), new(33, 68, 86)),
        ["n_sippo_b"] = (new(-48, -62, -60), new(53, 60, 60)),
        ["n_sippo_c"] = (new(-33, -60, -60), new(61, 60, 62)),
        ["n_sippo_d"] = (new(-85, -60, -57), new(52, 63, 75)),
        ["n_sippo_e"] = (new(0, -5, -5), new(0, 5, 5)),
    };

    // The first is what everyone has until they pick another.
    public static readonly LimpStyle[] Styles =
    [
        new("Floaty", "Slow drifting, as if underwater.", 0.35f, 2.4f, 1.1f, 0.6f, 0.5f, 0.5f, 1.2f),
        new("Classic", "Loose and plain.", 1f, 1f, 1f, 1f, 1f, 1f, 3f),
        new("Ragdoll", "Heavy and floppy: swings wide and slumps hard.", 1.3f, 0.55f, 1.25f, 1.5f, 0.6f, 1.2f, 4f),
        new("Heavy", "Sags fast and barely bounces.", 1.7f, 1.6f, 0.9f, 1.6f, 1.3f, 0.6f, 2f),
        new("Bouncy", "Springy: keeps swinging after you stop.", 1f, 0.35f, 1f, 1f, 0.7f, 1.8f, 5f),
        new("Subtle", "Small, stiff movement, barely off the animation.", 1f, 2f, 0.55f, 0.7f, 2.5f, 0.5f, 2f),
        new("Jelly", "Very wobbly, the short parts most of all.", 0.9f, 0.5f, 1.15f, 1f, 0.35f, 2.2f, 5f),
    ];

    public static LimpStyle StyleOf(int index) => Styles[Math.Clamp(index, 0, Styles.Length - 1)];
}
