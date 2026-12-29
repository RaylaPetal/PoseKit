using System.Text.RegularExpressions;

namespace PoseKit.Slappy;

/// <summary>
/// Which Slappy &amp; Grabby spot an animation's names state, in the vocabulary NameGuess reads pairing tags with. A name
/// that states no act starts nothing (the Together panel is there for those). As in Slappy &amp; Grabby, licking is a DPS
/// at the licker's mouth and fingering one at the hand, so the one "taking" there is the one licking or fingering.
/// </summary>
public static class SlappyActs
{
    private const int Pussy = 0, Anus = 1, Mouth = 2, RightHand = 4, Tits = 5;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    // Acts with nothing of the body going in: whatever else the name says, no DPS.
    private static readonly Regex NoAct = new(@"scissor|\btrib(bing|adism)?\b|dildo|strap.?on|\btoy\b|vibrator", Options);

    private static readonly Regex Lick = new(
        @"\brim(ming|med| ?job)?\b|ass ?lick|anilingus|tongue (in|up) (the |her |his )?ass|" +
        @"cunni|lingus|kitty ?lick|pussy ?(lick|eat)|eat(s|ing|en)? (her )?(out|pussy)|eaten out|face ?(sit|rid)|\b69\b|sixty.?nine|" +
        @"lick(s|ing|ed)? (her|pussy|clit)|clit ?lick|going down on her", Options);

    private static readonly Regex Finger = new(@"finger(s|ing|ed)?\b|fingerbang|fisting|\bfist(ed)?\b|rub(s|bing)? (her|pussy|clit)|clit ?rub", Options);

    private static readonly Regex Oral = new(
        @"blow ?job|\bbj\b|(deep ?)?throat(ed|ing)?\b|throat ?fuck|face ?fuck|giving head|sucking|\bsuck\b|fellatio|irrumat|on your knees", Options);

    private static readonly Regex Breasts = new(@"tit ?(job|fuck)|titty ?fuck|boob ?job|paizuri|\btj\b", Options);

    private static readonly Regex Hand = new(@"hand ?job|\bhj\b|\bjerk(ing|s)?\b|stroking|reach ?around", Options);

    private static readonly Regex Anal = new(@"\banal\b|\bass ?fuck|butt ?fuck|in the ass|sodom", Options);

    private static readonly Regex Vaginal = new(
        @"vaginal|missionary|cowgirl|cowboy|dogg(y|ie)|\bfuck|\bsex\b|\bbreed|mating ?press|mating|nelson|\bpound|\bslam|pile ?driver|" +
        @"riding|\bride\b|plap|thrust|penetrat|congress|\bfilled|wall bang|ramming|railing|\bpinned|creampie|prone ?bone|spooning", Options);

    /// The spot the names state, most specific first; null when none does. A hand means the right one.
    public static int? Read(params string[] names)
    {
        var text = string.Join(" \n ", names);
        if (NoAct.IsMatch(text)) return null;
        if (Lick.IsMatch(text)) return Mouth;
        if (Finger.IsMatch(text)) return RightHand;
        if (Oral.IsMatch(text)) return Mouth;
        if (Breasts.IsMatch(text)) return Tits;
        if (Hand.IsMatch(text)) return RightHand;
        if (Anal.IsMatch(text)) return Anus;
        if (Vaginal.IsMatch(text)) return Pussy;
        return null;
    }
}
