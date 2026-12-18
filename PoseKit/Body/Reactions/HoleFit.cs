using System;
using System.Collections.Generic;
using System.Numerics;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PoseKit.Body.Reactions;

/// <summary>
/// A pussy or anus opened to fit what's in it: the opening's own edge is found on the skin (the points its two side bones
/// carry), how far it stands off the way in is measured as drawn, and the opening made bigger or smaller until that's how
/// thick the shaft is there, instead of a guess from the shaft's bone scales. Each screen measures by itself, by this
/// player's own setting whoever's opening it is, as in S&amp;G.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): HoleFit.cs.</remarks>
public sealed unsafe class HoleFit
{
    /// One opening's fit: the shaft's radius there (m), how open it is of its own, what that multiplies its setting by and
    /// the edge as last measured (m, half across).
    public sealed class Fitted
    {
        public float Radius, Open, Fit = 1f, Half;
        public double Seen, MeasuredAt;
        public DpsHole Hole = null!;
    }

    private readonly BodyRegistry registry;
    private readonly DpsState dps;
    private readonly Func<bool> on;
    private readonly Dictionary<(nint Actor, Spot Which), Fitted> fitted = [];
    private readonly List<Vector3> skin = [];
    private readonly List<SkinVertex> verts = [];
    private readonly List<float> left = [], right = [];

    public HoleFit(BodyRegistry registry, DpsState dps, Func<bool> on)
    {
        this.registry = registry;
        this.dps = dps;
        this.on = on;
    }

    private static double Now => Environment.TickCount64 / 1000.0;

    /// The openings measured lately, for the Debug panel.
    public IReadOnlyDictionary<(nint Actor, Spot Which), Fitted> All => fitted;

    /// The bend: how thick the shaft is where it goes in (m, half across; 0: not known).
    public void Note(nint actor, Spot which, DpsHole hole, float radius)
    {
        if (which is not (Spot.Pussy or Spot.Anus) || !(radius > 0.002f) || !float.IsFinite(radius)) return;
        if (!fitted.TryGetValue((actor, which), out var f))
        {
            if (fitted.Count > 32) fitted.Clear();
            fitted[(actor, which)] = f = new Fitted { Radius = radius };
        }
        f.Hole = hole;
        f.Radius += (radius - f.Radius) * 0.2f;
        f.Seen = Now;
    }

    /// The opening: how much more or less than set it opens, to fit.
    public float FitOf((nint Actor, Spot Which) key, float open)
    {
        if (!on() || !fitted.TryGetValue(key, out var f)) return 1f;
        f.Open = open;
        return f.Fit;
    }

    /// Every framework tick (the pose is the one last drawn): each opening in use measured ten times a second, opened a
    /// little more where the shaft's thicker than it, a little less where it stands off it.
    public void Tick()
    {
        // Asking keeps each shaft in use measured (again when its outfit changes).
        foreach (var link in dps.Links)
            if (link.UsesShaft) registry.PenisShown(link.Giver);
        if (fitted.Count == 0) return;
        var now = Now;
        foreach (var (key, f) in new List<KeyValuePair<(nint Actor, Spot Which), Fitted>>(fitted))
        {
            if (now - f.Seen > 20 || !DpsState.Alive(key.Actor))
            {
                fitted.Remove(key);
                continue;
            }
            if (!on())
            {
                f.Fit = 1f;
                continue;
            }
            if (now - f.Seen > 0.3 || f.Open < 0.85f || now - f.MeasuredAt < 0.1) continue;
            f.MeasuredAt = now;
            try
            {
                if (!EdgeHalf(key.Actor, key.Which, f.Hole, out var half)) continue;
                f.Half = half;
                f.Fit = Step(f.Fit, f.Radius, half);
            }
            catch (Exception ex)
            {
                Plugin.Log.Warning($"[hole fit] {ex.Message}");
            }
        }
    }

    /// Toward the shaft's own thickness, a part of the way each time, so it settles instead of hunting.
    public static float Step(float fit, float radius, float half)
    {
        var off = (radius - half) / MathF.Max(radius, 0.004f);
        return Math.Clamp(fit * Math.Clamp(1f + 0.45f * off, 0.88f, 1.15f), 0.5f, 2.2f);
    }

    private static float On(SkinVertex v, int bone)
    {
        var w = 0f;
        for (var k = 0; k < v.Bones.Length; k++)
            if (v.Bones[k] == bone) w += v.Weights[k];
        return w;
    }

    /// How far the opening's edge stands off the way in as drawn now (m): the skin its two side bones carry near the spot,
    /// the nearest fifth of each side, the two averaged.
    private bool EdgeHalf(nint actor, Spot which, DpsHole hole, out float half)
    {
        half = 0f;
        if (registry.SkinOf(actor) is not { } cloud) return false;
        int l = cloud.BoneNames.IndexOf(which == Spot.Pussy ? "iv_inshin_l" : "iv_koumon_l"), r = cloud.BoneNames.IndexOf(which == Spot.Pussy ? "iv_inshin_r" : "iv_koumon_r");
        if (l < 0 || r < 0) return false;
        if (!BodyRegistry.SkinNow((GameObject*)actor, cloud, skin, verts, v => On(v, l) + On(v, r) >= 0.35f)) return false;
        if (Body.ForReading(actor) is not { } body || !BodySpots.World(body, which, hole, out var spot, out var way, out _, out _)) return false;
        var at = body.ToModel(spot);
        var along = Bones.SafeNormal(body.DirToModel(way), Vector3.UnitY);
        left.Clear();
        right.Clear();
        for (var i = 0; i < skin.Count; i++)
        {
            var rel = skin[i] - at;
            var t = Vector3.Dot(rel, along);
            if (MathF.Abs(t) > 0.03f) continue;
            var radial = (rel - along * t).Length();
            if (radial > 0.07f) continue;
            (On(verts[i], l) >= On(verts[i], r) ? left : right).Add(radial);
        }
        if (left.Count < 4 || right.Count < 4) return false;
        left.Sort();
        right.Sort();
        half = (left[left.Count / 5] + right[right.Count / 5]) * 0.5f * body.Size;
        return float.IsFinite(half);
    }
}
