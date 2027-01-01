namespace PoseKit.Library;

public enum LibraryBucket { NotListed, Fits, DoesntFit }

/// <summary>
/// Sorts an option under the active filter. A wrong tag must never make an animation unreachable, so
/// anything contradicting the filter stays a click away under Doesn't fit. Only a solo the mod's
/// words actually state leaves the list; one that's merely the default for a name with no couple
/// markers might be wrong, so it stays reachable too.
/// </summary>
public static class LibraryBuckets
{
    /// The filter sorts the library into sections rather than just narrowing its tree.
    public static bool SectionsActive(LibraryTypeFilter filter) => filter is LibraryTypeFilter.FxF or LibraryTypeFilter.MxF;

    /// <param name="forThreeOrMore">Its names say it takes three or more people (LibraryEntry.ForThreeOrMore).</param>
    public static LibraryBucket Classify(LibraryTypeFilter filter, CouplePairing pairing, bool isDefault, bool namedAsCouple, bool forThreeOrMore = false)
    {
        // Scenes for three or more have a filter of their own, so the couple filters list couples only. A one-person
        // version inside such a group ("[Solo-Sub]") is still a solo.
        var group = forThreeOrMore && pairing != CouplePairing.Solo;
        if (filter == LibraryTypeFilter.Group) return group ? LibraryBucket.Fits : LibraryBucket.NotListed;
        if (group && filter != LibraryTypeFilter.All) return LibraryBucket.NotListed;

        if (filter is LibraryTypeFilter.Solo or LibraryTypeFilter.Couple)
            return IsCouple(pairing, namedAsCouple) == (filter == LibraryTypeFilter.Couple) ? LibraryBucket.Fits : LibraryBucket.NotListed;
        if (!SectionsActive(filter)) return LibraryBucket.Fits;

        if (pairing == CouplePairing.Solo) return isDefault ? LibraryBucket.DoesntFit : LibraryBucket.NotListed;
        var fits = pairing == CouplePairing.Either || pairing == (filter == LibraryTypeFilter.FxF ? CouplePairing.FxF : CouplePairing.MxF);
        return fits ? LibraryBucket.Fits : LibraryBucket.DoesntFit;
    }

    /// A one-person replacement of a standing idle or an emote (a walk tweak, a /dote): not something to pose with,
    /// so it is listed apart. Sits, groundsits and dozes are poses whoever they are for, and anything for two stays.
    public static bool IsAside(LibraryEntry entry) =>
        !IsCouple(entry.Pairing, entry.IsCouple) &&
        entry.Option.Triggers.TrueForAll(trigger => LibraryIndex.IsIdle(trigger) || LibraryIndex.IsEmote(trigger));

    /// Declared states decide; names are only consulted when nothing is declared.
    public static bool IsCouple(CouplePairing pairing, bool namedAsCouple) => pairing switch
    {
        CouplePairing.Solo => false,
        CouplePairing.Unknown => namedAsCouple,
        _ => true,
    };
}
