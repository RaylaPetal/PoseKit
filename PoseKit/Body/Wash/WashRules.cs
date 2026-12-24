using System;

namespace PoseKit.Body.Wash;

/// What a second of washing came to for one body (or the floor).
public enum WashRinse { None, Water, Rain }

/// <summary>When cum washes off one body, a second at a time (Cummy's WashOffService, its numbers unchanged): in water a
/// rinse for every five seconds of a stay, the stay counted afresh once left; in the rain a rinse every so many minutes
/// outdoors, the clock paused while sheltered or clean and forgotten after ten dry minutes. A rinse is numbered 1 to 3
/// within its stay or spell, and the third leaves the body clean. Pure; the floor has one of its own, never in
/// water.</summary>
public sealed class WashClock
{
    /// Seconds in water per rinse.
    public const int WaterRinseSeconds = 5;

    /// A dry spell this long forgets the rain so far.
    public const int DryResetSeconds = 10 * 60;

    public const int RainMinutesLeast = 1, RainMinutesMost = 10;

    private int waterSeconds, waterRinses, rainSeconds, rainRinses, drySeconds;

    /// One second on. <paramref name="index"/> is which rinse of the stay or spell this is.
    public WashRinse Step(bool inWater, bool raining, bool outdoors, bool hasCum, bool washInWater, bool washInRain, int rainMinutes, out int index)
    {
        index = 0;
        // Water: one rinse every few seconds of each stay. Leaving keeps what's left; the next stay counts afresh.
        if (!(washInWater && hasCum && inWater)) waterSeconds = waterRinses = 0;
        else if (++waterSeconds >= WaterRinseSeconds)
        {
            waterSeconds = 0;
            index = ++waterRinses;
            if (waterRinses >= 3)
            {
                // Clean: the rain starts over too.
                waterRinses = 0;
                ResetRain();
            }
            return WashRinse.Water;
        }

        if (!washInRain) return WashRinse.None;
        if (!raining)
        {
            if (++drySeconds >= DryResetSeconds) ResetRain();
            return WashRinse.None;
        }
        // Sheltered or nothing to wash: the clock pauses.
        if (!hasCum) rainRinses = 0;
        if (!outdoors || !hasCum) return WashRinse.None;
        drySeconds = 0;
        if (++rainSeconds < Math.Clamp(rainMinutes, RainMinutesLeast, RainMinutesMost) * 60) return WashRinse.None;
        rainSeconds = 0;
        index = ++rainRinses;
        if (rainRinses >= 3) rainRinses = 0;
        return WashRinse.Rain;
    }

    private void ResetRain() => (rainSeconds, rainRinses, drySeconds) = (0, 0, 0);
}
