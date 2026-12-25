using System;

namespace PoseKit.Body.Sounds;

/// <summary>The impacts on someone: on, which set, how loud, and whether sounds on them have a room around them.</summary>
public readonly record struct ImpactSet(bool On, int Sound, float Boost, bool Echo)
{
    public static readonly ImpactSet Defaults = new(true, 0, 1f, false);
}

/// <summary>Someone's voice: which, how loud and how often.</summary>
public readonly record struct VoiceSet(bool On, int Voice, float Volume, float Rate);

/// <summary>The sounds of someone's mouth on a shaft.</summary>
public readonly record struct MouthSet(bool Sucks, float SuckVolume, bool Gags, float GagVolume)
{
    public static readonly MouthSet Defaults = new(true, 1f, true, 1f);
}

/// <summary>Whose settings a body sounds by, and what of them the partner is sent (S&amp;G's <c>pl</c>, <c>mn</c> and its
/// <c>mo</c> key's mouth sounds, here <c>bj</c>; a lick's loudness is in the oral key). The other sounds are each player's
/// own.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Plaps.cs, Moans.cs, MouthFace.cs.</remarks>
public sealed class SoundSettings
{
    private readonly Configuration config;
    private readonly Func<nint, BodyWhose> whoseOf;
    private ImpactSet partnerImpact = ImpactSet.Defaults;
    private VoiceSet partnerVoice;
    private MouthSet partnerMouth = MouthSet.Defaults;

    /// Whether this player's voice is a man's, kept while they aren't drawn (zoning), so the partner isn't sent it twice.
    private bool myMaleVoice;
    private bool known;

    /// Every framework tick, with this player's character.
    public void Note(nint localActor)
    {
        if (localActor == 0) return;
        myMaleVoice = MaleVoice(localActor);
        known = true;
    }

    public SoundSettings(Configuration config, Func<nint, BodyWhose> whoseOf, BodySync sync)
    {
        this.config = config;
        this.whoseOf = whoseOf;
        watchedImpact = sync.AddProfileKey("pl", () => MyImpact() is var mine && mine != ImpactSet.Defaults
            ? $"{Flag(mine.On)},{mine.Sound},{BodySync.Number(mine.Boost)},{Flag(mine.Echo)}" : null,
            text => partnerImpact = Impact(text), Impact);
        watchedVoice = sync.AddProfileKey("mn", () => config.MoanOn && known && MyVoice(myMaleVoice) is var mine
            ? $"{mine.Voice},{BodySync.Number(mine.Volume)},{BodySync.Number(mine.Rate)}" : null,
            text => partnerVoice = Voice(text), Voice);
        watchedMouth = sync.AddProfileKey("bj", () => MyMouth() is var mine && mine != MouthSet.Defaults
            ? $"{Flag(mine.Sucks)},{BodySync.Number(mine.SuckVolume)},{Flag(mine.Gags)},{BodySync.Number(mine.GagVolume)}" : null,
            text => partnerMouth = Mouth(text), Mouth);
    }

    // Each watched body's (seen-by-others), beside the partner's.
    private readonly PerBody<ImpactSet> watchedImpact;
    private readonly PerBody<VoiceSet> watchedVoice;
    private readonly PerBody<MouthSet> watchedMouth;

    private static ImpactSet Impact(string? text) => Numbers(text, 4) is { } n
        ? new ImpactSet(n[0] != 0, Pick(n[1], SoundSynth.ImpactNames.Length), Loud(n[2]), n[3] != 0) : ImpactSet.Defaults;

    private static VoiceSet Voice(string? text) => Numbers(text, 3) is { } n
        ? new VoiceSet(true, Pick(n[0], SoundSynth.VoiceNames.Length), Loud(n[1]), Math.Clamp(n[2], 0.1f, 2f)) : default;

    private static MouthSet Mouth(string? text) => Numbers(text, 4) is { } n ? new MouthSet(n[0] != 0, Loud(n[1]), n[2] != 0, Loud(n[3])) : MouthSet.Defaults;

    private static string Flag(bool on) => on ? "1" : "0";
    private static float Loud(float volume) => Math.Clamp(volume, 0f, 2f);
    private static int Pick(float index, int count) => (int)Math.Clamp(index, 0f, count - 1f);

    private static float[]? Numbers(string? text, int count)
    {
        var parts = text?.Split(',');
        if (parts?.Length != count) return null;
        var n = new float[count];
        for (var i = 0; i < count; i++)
            if (!BodySync.TryNumber(parts[i], out n[i])) return null;
        return n;
    }

    private ImpactSet MyImpact() => new(config.PlapOn, Pick(config.PlapSound, SoundSynth.ImpactNames.Length), Loud(config.PlapBoost), config.RoomEcho);
    private MouthSet MyMouth() => new(config.BjSucks, Loud(config.BjVolume), config.BjGags, Loud(config.BjGagVolume));
    private VoiceSet MyVoice(bool male) => new(config.MoanOn, MyVoiceFor(male), Loud(config.MoanVolume), Math.Clamp(config.MoanRate, 0.1f, 2f));

    /// Whether this player's pick for <paramref name="actor"/> is a man's voice: as the character is, unless they've said.
    public bool MaleVoice(nint actor) => config.MoanGender switch { 1 => false, 2 => true, _ => actor != 0 && !BodyRegistry.DrawnFemale(actor) };

    private int MyVoiceFor(bool male) => male
        ? SoundSynth.FemaleVoices + Math.Clamp(config.MoanVoiceMale, 0, SoundSynth.VoiceNames.Length - SoundSynth.FemaleVoices - 1)
        : Math.Clamp(config.MoanVoice, 0, SoundSynth.FemaleVoices - 1);

    public ImpactSet ImpactOf(nint actor) => whoseOf(actor) switch
    {
        BodyWhose.Partner => partnerImpact,
        BodyWhose.Watched => watchedImpact[actor],
        _ => MyImpact(),
    };

    /// A partner who sent no profile is silent, as in S&amp;G.
    public VoiceSet VoiceOf(nint actor) => whoseOf(actor) switch
    {
        BodyWhose.Partner => partnerVoice,
        BodyWhose.Watched => watchedVoice[actor],
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => default,
        _ => MyVoice(MaleVoice(actor)),
    };

    public MouthSet MouthOf(nint actor) => whoseOf(actor) switch
    {
        BodyWhose.Partner => partnerMouth,
        BodyWhose.Watched => watchedMouth[actor],
        BodyWhose.PartnerSentNone or BodyWhose.WatchedSentNone => default,
        _ => MyMouth(),
    };

    /// Whether someone's voice, and so their mouth, is a man's: by the voice they've picked, or their body.
    public bool SoundsMale(nint actor) => VoiceOf(actor) is { On: true } v ? v.Voice >= SoundSynth.FemaleVoices
        : whoseOf(actor) == BodyWhose.Mine ? MaleVoice(actor) : !BodyRegistry.DrawnFemale(actor);
}
