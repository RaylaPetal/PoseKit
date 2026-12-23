using System;

namespace PoseKit.Body.Climax;

/// <summary>The solo climax's pure rules: how long each part is and what the body and the hand do through it.</summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): SoloClimax.cs.</remarks>
public static class SoloMath
{
    /// Building up; coming (tensing, then the waves); slow after; back up to as it was.
    public const double Build = 9.0, Come = ClimaxMath.BodyBuild + ClimaxMath.BodyPeak, Rest = 5.0, Back = 2.5;
    public const double Length = Build + Come + Rest + Back;

    private static float Smooth(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x * x * (3 - 2 * x);
    }

    /// How fast a hand on oneself goes meanwhile, against how it's set: up to nearly twice as fast as it builds, slow
    /// after, back to as set. Not in one (below 0): 1.
    public static float StrokeSpeed(double t)
    {
        if (t < 0 || t >= Length) return 1f;
        if (t < Build) return 1f + 0.9f * Smooth((float)(t / Build));
        if (t < Build + Come + Rest) return 0.45f;
        return 0.45f + 0.55f * Smooth((float)((t - Build - Come - Rest) / Back));
    }

    /// Coming: the fingers held deep, pushed all the way in on each wave, a little back between them. False: not now.
    public static bool HoldPhase(double t, out double phase)
    {
        phase = 0;
        var coming = t - Build;
        if (t < 0 || coming < 0 || coming >= Come) return false;
        var wave = coming > ClimaxMath.BodyBuild ? ClimaxMath.Wave(coming - ClimaxMath.BodyBuild) : 0f;
        phase = Math.PI - 0.9 * (1 - MathF.Min(1f, wave * 1.3f));
        return true;
    }

    /// How much of the build-up's pose is on: growing as it builds, most of it given over to the spasms as the body
    /// comes, the rest easing off after.
    public static float Env(double t)
    {
        if (t < 0) return 0f;
        if (t < Build) return Smooth((float)(t / Build));
        var coming = t - Build;
        if (coming < ClimaxMath.BodyBuild) return 1f - 0.6f * (float)(coming / ClimaxMath.BodyBuild);
        if (coming < Come) return 0.4f;
        return 0.4f * (1f - Smooth((float)((coming - Come) / ClimaxMath.BodyAfter)));
    }

    /// The rocking (-1..1) and how much of it is on: from a little under once a second to over twice as it builds,
    /// stopping as it hits.
    public static (float Rock, float Rocking) Rock(double t)
    {
        var ts = (float)t;
        var tb = (float)Math.Min(t, Build);
        var rock = MathF.Sin(MathF.Tau * (0.9f * tb + 1.3f / (2f * (float)Build) * tb * tb + 2.2f * MathF.Max(0f, ts - (float)Build)));
        var rocking = t < Build ? Smooth((float)(t / Build)) : MathF.Max(0f, 1f - (float)(t - Build) / 0.6f);
        return (rock, rocking);
    }

    /// What comes at the end of the build: a shaft that was worked (stroked, or with fingers in oneself) shoots; fingered,
    /// with no penis, or with only the breasts played with, the body comes.
    public static (bool Shaft, bool Body) What(bool penis, bool stroking, bool fingering)
    {
        var shaftWorked = stroking || fingering;
        return (penis && shaftWorked, fingering || !penis || !shaftWorked);
    }
}
