using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Wires;

/// <summary>
/// Which of an option's figures are the people in it. An option often has more triggers than people: the same side on
/// another emote, a second speed, a copy for another body. Names don't say which, so this goes by the motions, as
/// Plappy's role guess does: the sides of one scene are different motions on loops of one length.
/// </summary>
public static class WireSides
{
    /// Two figures whose joints are this close on average (metres) are one motion.
    private const float SameMotion = .06f;
    private const int Samples = 6;

    /// <param name="figures">In the order of the option's triggers; the first is always kept.</param>
    public static List<WireClip> Pick(IReadOnlyList<WireClip> figures, int people)
    {
        var picked = new List<WireClip>(people);
        if (figures.Count == 0) return picked;
        picked.Add(figures[0]);

        // Loops that keep step first; a scene whose sides were cut to different lengths still gets its second figure.
        foreach (var inStep in new[] { true, false })
        {
            foreach (var figure in figures)
            {
                if (picked.Count >= people) return picked;
                if (picked.Contains(figure) || InStep(figure, picked[0]) != inStep) continue;
                if (picked.TrueForAll(other => Apart(figure, other) > SameMotion)) picked.Add(figure);
            }
            // With sides found in step, what is left are other lengths of them.
            if (picked.Count > 1) break;
        }
        return picked;
    }

    /// The same length, or a whole number of rounds of the other.
    private static bool InStep(WireClip a, WireClip b)
    {
        var (shorter, longer) = a.Duration < b.Duration ? (a.Duration, b.Duration) : (b.Duration, a.Duration);
        if (!(shorter > .05f)) return !(longer > .05f);
        var rounds = longer / shorter;
        return MathF.Abs(rounds - MathF.Round(rounds)) * shorter < .05f;
    }

    /// How far apart the joints are on average, through one round of each.
    private static float Apart(WireClip a, WireClip b)
    {
        var sum = 0f;
        for (var i = 0; i < Samples; i++)
        {
            var part = (float)i / Samples;
            for (var joint = 0; joint < WireClip.Joints.Length; joint++)
                sum += Vector3.Distance(a.At(joint, part * a.Duration), b.At(joint, part * b.Duration));
        }
        return sum / (Samples * WireClip.Joints.Length);
    }
}
