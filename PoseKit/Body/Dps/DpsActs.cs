using System.Text.RegularExpressions;

namespace PoseKit.Body.Dps;

/// <summary>What a name states: the spot, and whether a mouth or a hand is on the anus (a rimjob, anal fingering).
/// <paramref name="NoShaft"/>: an act on a pussy (licking, fingering), whose giver is the one with no penis.</summary>
public readonly record struct DpsAct(Spot Spot, bool Anal = false, bool NoShaft = false);

/// <summary>
/// Which DPS spot an animation's name states, in the vocabulary NameGuess reads pairing tags with. A name that states
/// no act starts nothing (the DPS row is there for those). As in Slappy &amp; Grabby, licking is a mouth DPS and fingering
/// a hand DPS on a giver with no shaft; a rimjob or anal fingering is the same on the anus.
/// </summary>
public static class DpsActs
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    // Acts with nothing to bend, lick or finger: whatever else the name says, no DPS.
    private static readonly Regex NoDpsAct = new(@"scissor|\btrib(bing|adism)?\b|dildo|strap.?on|\btoy\b|vibrator", Options);

    private static readonly Regex Rim = new(@"\brim(ming|med| ?job)?\b|ass ?lick|anilingus|tongue (in|up) (the |her |his )?ass", Options);

    private static readonly Regex Lick = new(
        @"cunni|lingus|kitty ?lick|pussy ?(lick|eat)|eat(s|ing|en)? (her )?(out|pussy)|eaten out|face ?(sit|rid)|\b69\b|sixty.?nine|" +
        @"lick(s|ing|ed)? (her|pussy|clit)|clit ?lick|going down on her", Options);

    private static readonly Regex AnalFinger = new(@"(finger(s|ing|ed)?|fist(ing|ed)?) (in |up )?(the |her |his )?(ass|anus|butt)|anal finger", Options);

    private static readonly Regex Finger = new(@"finger(s|ing|ed)?\b|fingerbang|fisting|\bfist(ed)?\b|rub(s|bing)? (her|pussy|clit)|clit ?rub", Options);

    private static readonly Regex Oral = new(
        @"blow ?job|\bbj\b|(deep ?)?throat(ed|ing)?\b|throat ?fuck|face ?fuck|giving head|sucking|\bsuck\b|fellatio|irrumat|on your knees", Options);

    private static readonly Regex Tits = new(@"tit ?(job|fuck)|titty ?fuck|boob ?job|paizuri|\btj\b", Options);

    private static readonly Regex Hand = new(@"hand ?job|\bhj\b|\bjerk(ing|s)?\b|stroking|reach ?around", Options);

    private static readonly Regex Anal = new(@"\banal\b|\bass ?fuck|butt ?fuck|in the ass|sodom", Options);

    private static readonly Regex Vaginal = new(
        @"vaginal|missionary|cowgirl|cowboy|dogg(y|ie)|\bfuck|\bsex\b|\bbreed|mating ?press|mating|nelson|\bpound|\bslam|pile ?driver|" +
        @"riding|\bride\b|plap|thrust|penetrat|congress|\bfilled|wall bang|ramming|railing|\bpinned|creampie|prone ?bone|spooning", Options);

    /// The act the names state, most specific first; null when none does. A hand means the receiver's right hand.
    public static DpsAct? Read(params string[] names)
    {
        var text = string.Join(" \n ", names);
        if (NoDpsAct.IsMatch(text)) return null;
        if (Rim.IsMatch(text)) return new DpsAct(Spot.Mouth, Anal: true);
        if (Lick.IsMatch(text)) return new DpsAct(Spot.Mouth, NoShaft: true);
        if (AnalFinger.IsMatch(text)) return new DpsAct(Spot.RightHand, Anal: true);
        if (Finger.IsMatch(text)) return new DpsAct(Spot.RightHand, NoShaft: true);
        if (Oral.IsMatch(text)) return new DpsAct(Spot.Mouth);
        if (Tits.IsMatch(text)) return new DpsAct(Spot.Breasts);
        if (Hand.IsMatch(text)) return new DpsAct(Spot.RightHand);
        if (Anal.IsMatch(text)) return new DpsAct(Spot.Anus);
        if (Vaginal.IsMatch(text)) return new DpsAct(Spot.Pussy);
        return null;
    }

    private static readonly Regex GiverWords = new(@"\b(giv(er|ing)|f?dom|top|\[?m\]?)\b", Options);
    private static readonly Regex ReceiverWords = new(@"\b(receiv(er|ing)|sub|bot(tom)?|\[?f\]?)\b", Options);

    /// Whether a role's own label says it gives (true) or takes (false); null when it says neither or both.
    public static bool? RoleGives(string label)
    {
        bool gives = GiverWords.IsMatch(label), takes = ReceiverWords.IsMatch(label);
        return gives == takes ? null : gives;
    }
}
