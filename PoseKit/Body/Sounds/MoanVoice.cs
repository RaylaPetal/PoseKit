using System;
using System.Collections.Generic;
using PoseKit.Body.Reactions;

namespace PoseKit.Body.Sounds;

/// <summary>
/// When one character moans: all the contacts of a frame feed one reaction, an energy that builds with the hits and
/// their cadence and settles in the quiet; a moan likely on a contact (likelier the harder and the further gone), one
/// now and then with nothing going on, one on each wave of a climax; never over a moan still playing, and never at the
/// very moment a partner starts theirs. Pure.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): MoanDynamics.cs, every constant kept.</remarks>
public sealed class MoanVoice
{
    /// The body's waves and the shaft's throbs, as <see cref="Climax.ClimaxMath"/> and <see cref="Climax.Cum"/> have them.
    public static readonly double[] ReceiverWaves = [0.0, 0.45, 0.85, 1.3, 1.8, 2.35, 2.95, 3.6];
    public static readonly float[] ReceiverWaveStrength = [1f, 0.95f, 0.85f, 0.75f, 0.62f, 0.5f, 0.38f, 0.26f];

    public float Energy, TakeEnergy;
    public double ClipEnd;
    private double updated, nextIdle, busyUntil, playAt = -1, lastHit = -10, lastStart = -10, delayLimit = -1;
    private float hit, heat, cadence;
    private readonly Dictionary<nint, double> partners = [];
    private double peakAt = -100;
    private bool receiving;
    private int nextBeat;

    public MoanVoice(double now, Random rng)
    {
        updated = now;
        nextIdle = now + 1 + rng.NextDouble() * 2;
    }

    // Distinct recent partners are counted, without counting two hands or duplicate contacts twice.
    public void Impact(double now, nint partner, float speed, float depth)
    {
        if (!float.IsFinite(speed) || !float.IsFinite(depth) || speed <= 0) return;
        if (partner != 0)
        {
            if (partners.Count >= 32 && !partners.ContainsKey(partner)) partners.Clear();
            partners[partner] = now;
        }
        var force = MathF.Sqrt(Math.Clamp(speed / 2.4f, 0, 1));
        hit = MathF.Max(hit, .08f + .66f * force + .26f * Math.Clamp(depth, 0, 1));
    }

    // Body and sequence can announce the same peak. Someone in both roles follows the receiver's waves, with one voice.
    public void Peak(double start, bool receiver)
    {
        if (start < peakAt - .5 || (Math.Abs(start - peakAt) <= .5 && (receiving || !receiver))) return;
        peakAt = start;
        receiving = receiver;
        nextBeat = 0;
        playAt = delayLimit = -1;
    }

    public void Pause()
    {
        playAt = delayLimit = -1;
        hit = 0;
    }

    // Coincident starts in the same scene are set apart; the delay stays bounded.
    public bool Stagger(nint actor, double now, Dictionary<nint, MoanVoice> voices, HashSet<nint> sequence, Random rng)
    {
        if (delayLimit >= 0 && now >= delayLimit) return false;
        foreach (var (other, voice) in voices)
        {
            if (actor == other || now - voice.lastStart >= .09) continue;
            var linked = sequence.Contains(actor) && sequence.Contains(other);
            foreach (var (partner, seen) in partners)
            {
                if (now - seen > 2) continue;
                if (partner == other || (voice.partners.TryGetValue(partner, out var shared) && now - shared < 2))
                {
                    linked = true;
                    break;
                }
            }
            if (!linked) continue;
            if (delayLimit < 0) delayLimit = now + .22;
            playAt = Math.Min(delayLimit, voice.lastStart + .10 + .045 * rng.NextDouble());
            return true;
        }
        return false;
    }

    public void BreatheUntil(double time)
    {
        delayLimit = -1;
        busyUntil = time;
    }

    /// <param name="rate">The player's "how often" (0.1 to 2; 0.5 is as meant).</param>
    /// <param name="pace">A climax sequence's own pace (1 outside one).</param>
    /// <param name="stroke">Strokes a minute of a hand on them.</param>
    public bool Due(double now, float rate, float pace, float stroke, Random rng)
    {
        var dt = (float)Math.Clamp(now - updated, 0, 2);
        updated = now;
        var gap = now - lastHit;
        var contact = hit > 0 && gap >= .075;
        heat *= MathF.Exp(-dt / 1.15f);
        if (contact)
        {
            if (gap < 2)
            {
                var tempo = Math.Clamp((float)(1 / gap) / 3.5f, 0, 1);
                cadence += (tempo - cadence) * .55f;
            }
            else cadence = 0;
            lastHit = now;
            heat = MathF.Min(1, heat + .055f + .24f * hit);
        }
        else if (gap > .65) cadence *= MathF.Exp(-dt * 2.2f);
        var active = 0;
        foreach (var seen in partners.Values)
            if (now - seen < 1.25) active++;
        var group = Math.Clamp(active - 1, 0, 2) * .075f;
        var motion = MathF.Max(cadence, Math.Clamp(stroke / 240f, 0, 1));
        var target = Math.Clamp(.66f * heat + .34f * motion + group, 0, 1);
        var since = now - peakAt;
        var duration = receiving ? FaceMotion.ReceiverBuild + FaceMotion.ReceiverPeak : FaceMotion.ClimaxLength;
        var peak = since >= 0 && since < duration;
        var recovery = since >= duration && since < duration + 3;
        if (peak) target = 1;
        else if (recovery || pace < .5f) target *= .28f;
        else if (pace > 1) target = MathF.Max(target, Math.Clamp((pace - 1) * .79f, 0, .96f));
        Energy += (target - Energy) * (1 - MathF.Exp(-dt * (target > Energy ? 4.5f : recovery ? 2.5f : .95f)));

        var strength = hit;
        hit = 0;
        var often = Math.Clamp(rate, .1f, 2f) * 2f;
        if (peak)
        {
            var times = receiving ? ReceiverWaves : FaceMotion.ClimaxPulses;
            var weights = receiving ? ReceiverWaveStrength : FaceMotion.ClimaxPulseStrength;
            var elapsed = since - (receiving ? FaceMotion.ReceiverBuild : 0);
            while (nextBeat < times.Length && elapsed >= times[nextBeat])
            {
                var i = nextBeat++;
                if (elapsed - times[i] > .25 || playAt >= 0) continue;
                // A wave can shorten a breath, never play over a clip. Missed beats are dropped, not queued up.
                var start = Math.Max(now + .03 + rng.NextDouble() * .075, ClipEnd + .11 / often);
                if (start - now > .32 || (i > 0 && rng.NextDouble() > (.48 + .52 * weights[i]) * often)) continue;
                playAt = start;
                TakeEnergy = .67f + .33f * weights[i];
            }
        }
        else if (playAt < 0 && now >= busyUntil && now >= ClipEnd)
        {
            var chance = (.12f + .46f * strength + .27f * Energy + group) * often * pace;
            if (contact && rng.NextDouble() < Math.Min(.94, chance * (recovery ? .25 : 1)))
            {
                playAt = now + .055 + (.21 - .14 * Energy) * rng.NextDouble();
                TakeEnergy = Math.Clamp(.75f * Energy + .25f * strength, 0, 1);
            }
            else if (now >= nextIdle)
            {
                playAt = now;
                TakeEnergy = Energy * .72f;
            }
        }
        if (playAt < 0 || now < playAt || now < ClipEnd) return false;
        playAt = -1;
        return true;
    }

    public void Started(double now, double length, float rate, float pace, Random rng)
    {
        var often = Math.Clamp(rate, .1f, 2f) * 2 * pace;
        delayLimit = -1;
        lastStart = now;
        ClipEnd = now + length;
        busyUntil = ClipEnd + (.32 + .98 * rng.NextDouble()) * (1 - .63 * Energy) / often;
        nextIdle = busyUntil + (2.6 + 4 * rng.NextDouble()) * (1 - .45 * Energy) / often;
    }
}
