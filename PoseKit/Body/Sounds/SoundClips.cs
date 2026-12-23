using System;
using System.Collections.Generic;
using System.IO;

namespace PoseKit.Body.Sounds;

/// <summary>The recorded sounds: takes cut from the OpenNSFW SFX Pack (CC BY 4.0; see THIRD-PARTY-NOTICES.md and
/// sounds/CREDITS.txt), shipped beside the plugin as <c>sounds/kind_style_take.ogg</c>. A set with no files (moans have
/// none) is made in code by <see cref="SoundSynth"/> as before. A man's suck or gag is the same take, slower and lower.</summary>
public static class SoundClips
{
    /// Off: everything is made in code (the setting).
    public static volatile bool On = true;

    private const float MaleSlower = 1.16f;

    /// A set's takes, or null when there are none for it. Any thread but the game's.
    public static float[][]? Load(BodySound kind, int style)
    {
        if (!On || kind == BodySound.Moan) return null;
        var folder = Plugin.PluginInterface.AssemblyLocation.Directory?.FullName;
        if (folder == null) return null;
        var mouth = kind is BodySound.Suck or BodySound.Gag;
        var male = mouth && style >= SoundSynth.MaleFrom;
        var name = $"{kind.ToString().ToLowerInvariant()}_{(mouth ? style % SoundSynth.MaleFrom : style)}_";
        // A kiss has no takes of its own in the pack: the soft closed-mouth ones are the nearest to it.
        if (kind == BodySound.Kiss) name = "suck_2_";
        var takes = new List<float[]>();
        for (var i = 0; i < 32; i++)
        {
            var path = Path.Combine(folder, "sounds", $"{name}{i}.ogg");
            if (!File.Exists(path)) break;
            var take = Read(path);
            if (take.Length < 64) continue;
            takes.Add(Finish(male ? Slower(take, MaleSlower) : take, SoundSynth.Peak(kind)));
        }
        return takes.Count >= 2 ? takes.ToArray() : null;
    }

    private static float[] Read(string path)
    {
        using var reader = new NVorbis.VorbisReader(path);
        var channels = Math.Max(reader.Channels, 1);
        var all = new List<float>();
        var buffer = new float[4096 * channels];
        int got;
        while ((got = reader.ReadSamples(buffer, 0, buffer.Length)) > 0)
            for (var i = 0; i + channels <= got; i += channels)
            {
                var sum = 0f;
                for (var c = 0; c < channels; c++) sum += buffer[i + c];
                all.Add(sum / channels);
            }
        // The takes are cut at the mixer's rate; another rate is brought to it.
        var take = all.ToArray();
        return reader.SampleRate == SoundSynth.Rate || reader.SampleRate <= 0 ? take : Slower(take, SoundSynth.Rate / (float)reader.SampleRate);
    }

    /// The same sound over that many times the length: slower and lower together.
    private static float[] Slower(float[] s, float by)
    {
        var made = new float[(int)(s.Length * by)];
        for (var i = 0; i < made.Length; i++)
        {
            var p = i / by;
            var k = Math.Min((int)p, s.Length - 2);
            if (k < 0) break;
            made[i] = s[k] + (s[k + 1] - s[k]) * (p - k);
        }
        return made;
    }

    /// Silent at both ends and at its kind's loudness, as the made ones are.
    private static float[] Finish(float[] s, float peak)
    {
        int into = Math.Min(32, s.Length / 2), outOf = Math.Min(SoundSynth.Rate / 50, s.Length / 2);
        for (var i = 0; i < into; i++) s[i] *= i / (float)into;
        for (var i = 0; i < outOf; i++) s[^(i + 1)] *= i / (float)outOf;
        var most = 0f;
        foreach (var x in s) most = MathF.Max(most, MathF.Abs(x));
        if (!(most > 1e-5f) || !float.IsFinite(most)) return new float[s.Length];
        for (var i = 0; i < s.Length; i++) s[i] *= peak / most;
        return s;
    }
}
