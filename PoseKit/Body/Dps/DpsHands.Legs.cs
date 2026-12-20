using System;
using System.Numerics;

namespace PoseKit.Body.Dps;

/// <summary>
/// A hand DPS and the legs. Slappy &amp; Grabby leaves the legs alone for one: "the arm alone reaches the shaft, from the
/// shoulder - no crouching, leaning or turning to it" (Hands.cs, ApplyHandSet); its HandsLegs is for grabs by mouse, which
/// PoseKit has none of, and run for a hand DPS it left the character half crouched with a straight arm. What's here is
/// PoseKit's own: kneeling in front first.
/// </summary>
public sealed unsafe partial class DpsHands
{
    /// How far down puts the shoulder just above what the hand goes on: standing when that's high enough already, on
    /// the knees upright (0.41), or sat back toward the heels for something lower still (as the titjob's crouch works it out).
    private float KneelLevel(nint on, nint me)
    {
        if (Body.ForReading(on) is not { } giver || Body.ForReading(me) is not { } body) return 0.41f;
        float gripY;
        if (DpsState.Chain(giver, out var chain, out _) && chain.Length >= 2 && giver.Read(chain[0], out var root, out _) && giver.Read(chain[^1], out var tip, out _))
            gripY = giver.ToWorld((root + tip) / 2).Y;
        else if (giver.Read("j_kosi", out var hips, out _)) gripY = giver.ToWorld(hips).Y - 0.08f * giver.Size;
        else return 0.41f;
        if (!body.Read("j_ude_a_l", out var shoulder, out _)) return 0.41f;
        var down = body.ToWorld(shoulder).Y - (gripY + 0.05f * body.Size);
        if (!float.IsFinite(down)) return 0.41f;
        if (down < 0.15f * body.Size) return 0f;
        var unit = BodyCrouch.Unit(body);
        if (unit <= 0f || !body.Read("j_asi_a_l", out var hip, out _) || !body.Read("j_asi_b_l", out var knee, out _)) return 0.41f;
        var size = unit * body.RootScale.Y;
        var thigh = Vector3.Distance(hip, knee) * body.RootScale.Y;
        var upright = hip.Y * body.RootScale.Y - BodyCrouch.KneeUp * size - thigh;
        if (!(thigh > 0.05f) || down <= upright + 0.08f * body.Size) return 0.41f;
        const float most = 68f * MathF.PI / 180f;
        var sit = MathF.Acos(Math.Clamp(1f - (down - upright) / thigh, MathF.Cos(most), 1f));
        return 0.41f + 0.59f * sit / most;
    }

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
        if (!config.HandsKneel || crouch.LevelOf(me) > 0.001f || BodyCrouch.Seated(me) || !NoAnimation(me)) return;
        var level = KneelLevel(on, me);
        if (level <= 0f) return;
        crouch.SetLevel(me, level);
        kneelSet = true;
    }
}
