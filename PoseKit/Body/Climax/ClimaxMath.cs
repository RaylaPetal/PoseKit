using System;
using PoseKit.Body.Dps;

namespace PoseKit.Body.Climax;

/// <summary>What of each character comes, from a DPS link and what each shows.</summary>
public readonly record struct WhoComes(bool GiverShaft, bool GiverInside, bool GiverBody, bool ReceiverBody, bool ReceiverShoots);

/// <summary>The climax's pure rules: the body's waves and who comes.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ReceiverClimax.cs, TimelineSequence.cs,
/// ClimaxHeart.cs.</remarks>
public static class ClimaxMath
{
    public const double BodyBuild = 0.9, BodyPeak = 4.2, BodyAfter = 3.0;
    public const double BodyLength = BodyBuild + BodyPeak + BodyAfter;

    /// Each wave's moment after the build: closer together at first, further apart as it goes.
    public static readonly double[] Waves = [0.0, 0.45, 0.85, 1.3, 1.8, 2.35, 2.95, 3.6];
    public static readonly float[] WaveStrength = [1f, 0.95f, 0.85f, 0.75f, 0.62f, 0.5f, 0.38f, 0.26f];

    /// How strong the wave is (0..1) this long after the build: rising over a fifth of a second, letting go slowly (a
    /// clench, not a twitch).
    public static float Wave(double since)
    {
        var most = 0f;
        for (var i = 0; i < Waves.Length; i++)
        {
            var x = since - Waves[i];
            if (x < 0 || x > 1.4) continue;
            var shape = x < 0.22 ? 0.5f - 0.5f * MathF.Cos(MathF.PI * (float)(x / 0.22)) : MathF.Exp(-(float)(x - 0.22) * 3.2f);
            most = MathF.Max(most, shape * WaveStrength[i]);
        }
        return most;
    }

    /// In a hole: it throbs in there and nothing comes out. A hand or between breasts is out in the open.
    public static bool Hole(Spot spot) => spot is Spot.Pussy or Spot.Anus or Spot.Mouth;

    /// The climax sequence reaching "came": the giver's shaft comes (inside a hole, out of a hand or breasts), whoever
    /// takes it in a hole comes as a body and shoots too with a penis of their own; a giver who is licked or fingered
    /// comes as a body and nothing is shot.
    public static WhoComes Together(DpsLink link, bool giverPenis, bool receiverPenis)
    {
        if (link.Licks || link.Fingers) return new WhoComes(false, false, true, false, false);
        var hole = Hole(link.Spot);
        return new WhoComes(giverPenis, hole, false, hole, hole && receiverPenis);
    }

    /// One of them coming alone (the heart's Cum), the DPS going on: (shaft: 0 none, 1 shooting, 2 inside; body).
    /// <paramref name="link"/> null: no DPS, a penis shoots and a body without one comes.
    public static (int Shaft, bool Body) Alone(DpsLink? link, bool isGiver, bool penis)
    {
        bool giving = false, givingInHole = false, taking = false;
        if (link != null)
        {
            if (link.Licks || link.Fingers) taking = isGiver;
            else if (isGiver)
            {
                giving = true;
                givingInHole = Hole(link.Spot);
            }
            else taking = Hole(link.Spot);
        }
        var body = taking || !penis;
        var shaft = giving && penis ? givingInHole ? 2 : 1 : penis && (taking || (!giving && !taking)) ? 1 : 0;
        return (shaft, body);
    }
}
