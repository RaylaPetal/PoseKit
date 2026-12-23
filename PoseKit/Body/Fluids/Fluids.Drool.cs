using System;
using System.Collections.Generic;
using System.Numerics;

namespace PoseKit.Body.Fluids;

/// <summary>
/// Drool from a face in a DPS that has it on: one thin strand off the lower lip, or off the tongue when it's out, with
/// the beads it lets go (<see cref="DroolSim"/>), drawn on a stand-in of its own per face. Only close to the camera,
/// and never this player's own in first person.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Drool.cs.</remarks>
public sealed unsafe partial class Fluids
{
    /// The faces, which say where a face's drool hangs from.
    public Reactions.Faces? Faces { get; set; }

    private const float DroolWithin = 4f, DroolKeptWithin = 4.5f, DroolSolid = 0.7f;
    private static readonly Vector3 DroolColour = new(0.93f, 0.95f, 0.97f);
    private readonly Dictionary<nint, DroolSim> drools = [];
    private readonly Random droolRandom = new();
    private bool droolBusy;

    /// Framework thread: one of the two has drool on, so the bodies are wanted in a DPS even with cum off.
    private bool DroolAsked()
    {
        foreach (var actor in pair)
            if (reactions.SettingsOf(actor) is { FacesOn: true, Drool: true }) return true;
        return false;
    }

    private bool StepDrool(double now)
    {
        if (Faces is not { } faces)
        {
            drools.Clear();
            return false;
        }
        if (drools.Count > 0)
        {
            List<nint>? gone = null;
            foreach (var who in drools.Keys)
                if (Array.IndexOf(pair, who) < 0 || !stage.Alive(who)) (gone ??= []).Add(who);
            if (gone != null)
                foreach (var who in gone) drools.Remove(who);
        }
        foreach (var who in pair)
        {
            drools.TryGetValue(who, out var sim);
            if (!stage.Alive(who) || BodyRegistry.DrawnLalafell(who) || stage.BodyNow(who) is not { } body
                || !faces.DroolFrom(who, out var model, out var inIt, out var show)
                || (sim == null && (!inIt || show < .45f))
                || !stage.Root(who, out var rootAt, out _, out var rootSize))
            {
                drools.Remove(who);
                continue;
            }
            var size = Math.Clamp(rootSize, 0.3f, 3f);
            var tip = body.ToWorld(model);
            if (!float.IsFinite(tip.LengthSquared()) || !DroolSeen(who, rootAt, size, tip, sim != null))
            {
                drools.Remove(who);
                continue;
            }
            if (sim == null) drools[who] = sim = new DroolSim(now, tip, droolRandom);
            if (!inIt && sim.Empty)
            {
                drools.Remove(who);
                continue;
            }
            if (float.IsNaN(sim.Floor) || now - sim.FloorAt > 0.5)
            {
                sim.Floor = stage.Floor(tip, who);
                sim.FloorAt = now;
            }
            sim.Advance(now, !inIt, tip, size);
            DrawDrool(who, sim, now, tip, size);
        }
        return drools.Count > 0;
    }

    /// Their head within 4 m of the camera (4.5 m once it's going, so it doesn't flicker at the edge); this player's own
    /// never with the camera in their head.
    private bool DroolSeen(nint who, Vector3 rootAt, float size, Vector3 tip, bool going)
    {
        if (!stage.Camera(out var camera)) return false;
        if (who == self && Vector3.Distance(camera, tip) < 0.3f * size) return false;
        return Vector3.Distance(camera, rootAt + Vector3.UnitY * (1.5f * size)) <= (going ? DroolKeptWithin : DroolWithin);
    }

    private void DrawDrool(nint who, DroolSim sim, double now, Vector3 tip, float size)
    {
        var standIn = pool.Get($"strand|{who:X}", DroolColour, StandInShape.Strand);
        if (standIn is not { Ready: true } || !standIn.Begin(pool, tip, 2f, DroolSolid)) return;
        for (var k = 0; k < DroolSim.Drops; k++)
        {
            var d = sim.Falling[k];
            if (!d.On) continue;
            if (!d.Down)
            {
                // A bead just let go rounds out as it falls, its volume kept.
                var age = (float)(now - d.Since);
                var longer = 1f + .72f * MathF.Exp(-age * 16f) * MathF.Cos(age * 37f);
                var radius = d.Size / MathF.Sqrt(MathF.Max(longer, 0.05f));
                standIn.Blob(k, d.At, Bones.FromTo(Vector3.UnitZ, Bones.SafeNormal(d.Speed, -Vector3.UnitY)), new Vector3(radius, radius, d.Size * longer));
            }
            else
            {
                var into = (float)(now - d.Since);
                var grow = (1f - .55f * MathF.Exp(-into * 30f)) * Math.Clamp((1.4f - into) / .8f, 0f, 1f);
                standIn.Blob(k, d.At, Quaternion.Identity, new Vector3(d.Size * 1.8f, d.Size * .14f, d.Size * 1.8f) * MathF.Max(grow, .001f));
            }
        }
        if (sim.StrandOn)
        {
            stage.Camera(out var camera);
            // Eight points on two five-ring tubes end to end: the second starts on the first's last point.
            for (var tube = 0; tube < 2; tube++)
                for (var ring = 0; ring < StandIns.TubePoints; ring++)
                {
                    var k = Math.Min(tube * (StandIns.TubePoints - 1) + ring, DroolSim.Points - 1);
                    var p = tip + sim.Offsets[k];
                    var along = Bones.SafeNormal(sim.Offsets[Math.Min(k + 1, DroolSim.Points - 1)] - sim.Offsets[Math.Max(k - 1, 0)], -Vector3.UnitY);
                    standIn.Tube(tube, ring, p, FluidMath.TubeTurn(along, camera - p), MathF.Max(sim.Radius(k, now) * size, 0.0001f));
                }
        }
        standIn.End();
    }
}
