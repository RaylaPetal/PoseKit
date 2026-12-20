using System;

namespace PoseKit.Body.Dps;

/// <summary>
/// A hand DPS and the legs. Slappy &amp; Grabby leaves the legs alone for one: "the arm alone reaches the shaft, from the
/// shoulder - no crouching, leaning or turning to it" (Hands.cs, ApplyHandSet); its HandsLegs is for grabs by mouse, which
/// PoseKit has none of, and run for a hand DPS it left the character half crouched with a straight arm. What's here is
/// PoseKit's own: kneeling in front first.
/// </summary>
public sealed unsafe partial class DpsHands
{
    private nint kneelFor;
    private bool kneelSet, kneelDone;
    private double kneelSince;

    /// PoseKit's own, on the framework thread: this player's hand on the partner with no animation playing takes them
    /// down on their knees in front, once, as it starts (as a mouth does), where the arm bends to it naturally. Up again when it's over, if it was this that took
    /// them down. The level travels as every crouch does.
    public void Tick()
    {
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        nint on = 0;
        if (me != 0)
            foreach (var link in dps.Links)
                if (BodySpots.IsHand(link.Spot) && link.Receiver == me && link.Giver != me)
                {
                    on = link.Giver;
                    break;
                }
        if (on == 0)
        {
            if (kneelFor != 0 && kneelSet && me != 0 && crouch.LevelOf(me) > 0f) crouch.SetLevel(me, 0f);
            kneelFor = 0;
            kneelSet = false;
            return;
        }
        var time = Environment.TickCount64 / 1000.0;
        if (kneelFor != on)
        {
            kneelFor = on;
            kneelSet = kneelDone = false;
            kneelSince = time;
        }
        if (kneelDone) return;
        kneelDone = true;
        if (!config.HandsCrouch || crouch.LevelOf(me) > 0.001f || BodyCrouch.Seated(me) || !NoAnimation(me)) return;
        // 0.41: on the knees, upright (the crouch's first notch past bent knees).
        crouch.SetLevel(me, 0.41f);
        kneelSet = true;
    }
}
