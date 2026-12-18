using System;
using System.Globalization;
using System.Linq;

namespace PoseKit.Body.Reactions;

/// <summary>
/// One body's reaction settings, as Slappy &amp; Grabby has them (its defaults and ranges): the four jiggling parts'
/// strengths (0 off) and styles, the belly's depths, body react, mouth and throat, the openings and the faces.
/// </summary>
public sealed record ReactionSettings
{
    public const int Breasts = 0, Butt = 1, Thighs = 2, Belly = 3;
    public const float BellyDeepest = 0.6f, ThroatDeepest = 0.4f;

    public static readonly string[] PartNames = ["Breasts", "Butt", "Thighs", "Belly"];
    public static readonly string[] StyleNames = ["Classic", "Jello", "Soft", "Firm", "Bouncy", "Heavy"];

    /// Each style's spring sped up or slowed, its bounce dying down sooner or later, and how far it goes (S&amp;G).
    public static readonly (float Hz, float Damp, float Amp)[] Styles =
    [
        (1f, 1f, 1f),
        (1.8f, 0.35f, 1.1f),
        (0.7f, 0.8f, 1.2f),
        (1.6f, 1.6f, 0.6f),
        (1.2f, 0.5f, 1.15f),
        (0.6f, 1.1f, 1.4f),
    ];

    public static readonly ReactionSettings Defaults = new();

    public float[] Jiggle { get; init; } = [1f, 1f, 1f, 0f];
    public int[] Style { get; init; } = [0, 0, 0, 0];
    public float BellyFrom { get; init; } = 0.02f;
    public float BellyTo { get; init; } = 0.15f;
    public float React { get; init; } = 1.5f;
    public bool MouthOpens { get; init; } = true;
    public float MouthJaw { get; init; } = 18f;
    public float Throat { get; init; } = 1f;
    public float ThroatFrom { get; init; } = 0.07f;
    public float ThroatTo { get; init; } = 0.13f;
    public bool PussyOn { get; init; } = true;
    public float Pussy { get; init; } = 1f;
    public bool AnusOn { get; init; } = true;
    public float Anus { get; init; } = 1f;
    public bool PussyGapes { get; init; } = true;
    public bool AnusGapes { get; init; } = true;
    public bool FacesOn { get; init; } = true;
    public float FaceStrength { get; init; } = 1f;

    /// A part's strongest setting: the belly to 1000%, the rest to 300%.
    public static float MostOf(int part) => part == Belly ? 10f : 3f;

    public (float Hz, float Damp, float Amp) StyleOf(int part) =>
        Styles[Math.Clamp(part >= 0 && part < Style.Length ? Style[part] : 0, 0, Styles.Length - 1)];

    /// Where the belly starts to swell and where it's swollen all the way (m of the shaft in).
    public (float From, float To) BellyDepths()
    {
        var from = Math.Clamp(BellyFrom, 0f, BellyDeepest);
        return (from, MathF.Max(Math.Clamp(BellyTo, 0f, BellyDeepest), from + 0.01f));
    }

    public (float From, float To) ThroatDepths()
    {
        var from = Math.Clamp(ThroatFrom, 0f, ThroatDeepest);
        return (from, MathF.Max(Math.Clamp(ThroatTo, 0f, ThroatDeepest), from + 0.01f));
    }

    /// This player's own, from the settings.
    public static ReactionSettings From(Configuration c) => new()
    {
        Jiggle =
        [
            c.JiggleBreastsOn ? Math.Clamp(c.JiggleBreasts, 0f, 3f) : 0f,
            c.JiggleButtOn ? Math.Clamp(c.JiggleButt, 0f, 3f) : 0f,
            c.JiggleThighsOn ? Math.Clamp(c.JiggleThighs, 0f, 3f) : 0f,
            c.BellyOn ? Math.Clamp(c.Belly, 0f, 10f) : 0f,
        ],
        Style = [ClampStyle(c.JiggleBreastsStyle), ClampStyle(c.JiggleButtStyle), ClampStyle(c.JiggleThighsStyle), ClampStyle(c.BellyStyle)],
        BellyFrom = Math.Clamp(c.BellyDepthFrom, 0f, BellyDeepest),
        BellyTo = Math.Clamp(c.BellyDepthTo, 0f, BellyDeepest),
        React = c.ReactOn ? Math.Clamp(c.ReactStrength, 0f, 3f) : 0f,
        MouthOpens = c.MouthOpens,
        MouthJaw = Math.Clamp(c.MouthJaw, 0f, 40f),
        Throat = c.ThroatOn ? Math.Clamp(c.ThroatStrength, 0f, 3f) : 0f,
        ThroatFrom = Math.Clamp(c.ThroatDepthFrom, 0f, ThroatDeepest),
        ThroatTo = Math.Clamp(c.ThroatDepthTo, 0f, ThroatDeepest),
        PussyOn = c.PussyOpens,
        Pussy = Math.Clamp(c.PussyStrength, 0f, 2f),
        AnusOn = c.ButtholeOpens,
        Anus = Math.Clamp(c.ButtholeStrength, 0f, 2f),
        PussyGapes = c.PussyGapes,
        AnusGapes = c.ButtholeGapes,
        FacesOn = c.FacesOn,
        FaceStrength = Math.Clamp(c.FaceStrength, 0f, 1.5f),
    };

    /// A partner who sent no profile, as Slappy &amp; Grabby has a pair who sent none of it: no face, mouth, throat, openings
    /// or gapes; the jiggle, body react, belly and depths as this player has them.
    public static ReactionSettings SentNone(ReactionSettings own) => own with
    {
        MouthOpens = false, Throat = 0f, PussyOn = false, Pussy = 0f, AnusOn = false, Anus = 0f, PussyGapes = false, AnusGapes = false,
        FacesOn = false, FaceStrength = 0f,
    };

    public static int ClampStyle(int style) => Math.Clamp(style, 0, Styles.Length - 1);

    // ---------------------------------------------------------------- the profile keys (S&G's jg jgs jgd jgr mo ho hg fm)

    private static string N(float v) => BodySync.Number(v);
    private static string B(bool v) => v ? "1" : "0";

    /// Each key's value for these settings: what S&amp;G sends, comma-separated.
    public string KeyJiggle() => string.Join(",", Jiggle.Select(N));
    public string KeyStyles() => string.Join(",", Style.Select(s => s.ToString(CultureInfo.InvariantCulture)));
    public string KeyBelly() => $"{N(BellyFrom)},{N(BellyTo)}";
    public string KeyReact() => N(React);
    public string KeyMouth() => $"{B(MouthOpens)},{N(MouthJaw)},{N(Throat)},{N(ThroatFrom)},{N(ThroatTo)}";
    public string KeyHoles() => $"{B(PussyOn)},{N(Pussy)},{B(AnusOn)},{N(Anus)}";
    public string KeyGapes() => $"{B(PussyGapes)},{B(AnusGapes)}";
    public string KeyFaces() => $"{B(FacesOn)},{N(FaceStrength)}";

    /// The keys, with how to read each back onto settings (clamped to S&amp;G's ranges; a malformed value: the default).
    public static readonly (string Name, Func<ReactionSettings, string> Write, Func<ReactionSettings, string, ReactionSettings?> Read)[] Keys =
    [
        ("jg", s => s.KeyJiggle(), (s, v) => Numbers(v, 4) is { } n
            ? s with { Jiggle = [Math.Clamp(n[0], 0f, 3f), Math.Clamp(n[1], 0f, 3f), Math.Clamp(n[2], 0f, 3f), Math.Clamp(n[3], 0f, 10f)] } : null),
        ("jgs", s => s.KeyStyles(), (s, v) => Numbers(v, 4) is { } n
            ? s with { Style = [ClampStyle((int)n[0]), ClampStyle((int)n[1]), ClampStyle((int)n[2]), ClampStyle((int)n[3])] } : null),
        ("jgd", s => s.KeyBelly(), (s, v) => Numbers(v, 2) is { } n
            ? s with { BellyFrom = Math.Clamp(n[0], 0f, BellyDeepest), BellyTo = Math.Clamp(n[1], 0f, BellyDeepest) } : null),
        ("jgr", s => s.KeyReact(), (s, v) => Numbers(v, 1) is { } n ? s with { React = Math.Clamp(n[0], 0f, 3f) } : null),
        ("mo", s => s.KeyMouth(), (s, v) => Numbers(v, 5) is { } n
            ? s with
            {
                MouthOpens = n[0] != 0, MouthJaw = Math.Clamp(n[1], 0f, 40f), Throat = Math.Clamp(n[2], 0f, 3f),
                ThroatFrom = Math.Clamp(n[3], 0f, ThroatDeepest), ThroatTo = Math.Clamp(n[4], 0f, ThroatDeepest),
            } : null),
        ("ho", s => s.KeyHoles(), (s, v) => Numbers(v, 4) is { } n
            ? s with { PussyOn = n[0] != 0, Pussy = Math.Clamp(n[1], 0f, 2f), AnusOn = n[2] != 0, Anus = Math.Clamp(n[3], 0f, 2f) } : null),
        ("hg", s => s.KeyGapes(), (s, v) => Numbers(v, 2) is { } n ? s with { PussyGapes = n[0] != 0, AnusGapes = n[1] != 0 } : null),
        ("fm", s => s.KeyFaces(), (s, v) => Numbers(v, 2) is { } n ? s with { FacesOn = n[0] != 0, FaceStrength = Math.Clamp(n[1], 0f, 1.5f) } : null),
    ];

    private static float[]? Numbers(string text, int count)
    {
        var parts = text.Split(',');
        if (parts.Length != count) return null;
        var n = new float[count];
        for (var i = 0; i < count; i++)
            if (!BodySync.TryNumber(parts[i], out n[i])) return null;
        return n;
    }
}
