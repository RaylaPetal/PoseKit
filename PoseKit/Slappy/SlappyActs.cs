using System.Text.RegularExpressions;

namespace PoseKit.Slappy;

/// <summary>What a play's names state. <paramref name="Spot"/>: null when no act is stated. <paramref name="NoShaft"/>:
/// licking or fingering, where the one "into" the mouth or hand is the one it is done to.
/// <paramref name="SideUnclear"/>: neither roles nor bodies can say whose is whose (a rimjob).</summary>
public readonly record struct SlappyAct(int? Spot, bool NoShaft = false, bool SideUnclear = false);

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

    private static readonly Regex Rim = new(@"\brim(ming|med| ?job)?\b|ass ?lick|anilingus|tongue (in|up) (the |her |his )?ass", Options);

    private static readonly Regex Lick = new(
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

    /// The act the names state, most specific first; null when they state one that no DPS fits. A hand means the right one.
    public static SlappyAct? Read(params string[] names)
    {
        var text = string.Join(" \n ", names);
        if (NoAct.IsMatch(text)) return null;
        if (Rim.IsMatch(text)) return new SlappyAct(Mouth, SideUnclear: true);
        if (Lick.IsMatch(text)) return new SlappyAct(Mouth, NoShaft: true);
        if (Finger.IsMatch(text)) return new SlappyAct(RightHand, NoShaft: true);
        if (Oral.IsMatch(text)) return new SlappyAct(Mouth);
        if (Breasts.IsMatch(text)) return new SlappyAct(Tits);
        if (Hand.IsMatch(text)) return new SlappyAct(RightHand);
        if (Anal.IsMatch(text)) return new SlappyAct(Anus);
        if (Vaginal.IsMatch(text)) return new SlappyAct(Pussy);
        return new SlappyAct(null);
    }

    private static readonly Regex TopWords = new(@"\b(f?dom|top|m)\b", Options);
    private static readonly Regex BottomWords = new(@"\b(sub|bot(tom)?|f)\b", Options);
    private static readonly Regex GiverWords = new(@"\b(giver)\b", Options);
    private static readonly Regex ReceiverWords = new(@"\b(receiver)\b", Options);

    /// Whether a role's own label puts the other's into this player's spot (true) or this player's into theirs (false);
    /// null when it doesn't say. Giving a blowjob, a handjob or a lick is taking them in the mouth or hand; a dom or a top
    /// says nothing about who licks whom.
    public static bool? RoleReceives(string label, SlappyAct act)
    {
        bool gives = GiverWords.IsMatch(label), takes = ReceiverWords.IsMatch(label);
        if (gives != takes) return act.Spot is Pussy or Anus ? takes : gives;
        if (act.NoShaft) return null;
        bool top = TopWords.IsMatch(label), bottom = BottomWords.IsMatch(label);
        return top == bottom ? null : bottom;
    }
}
