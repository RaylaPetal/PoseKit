#if DEBUG
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body;
using PoseKit.Body.Dps;

namespace PoseKit.Windows;

/// <summary>The body tests' oral part: a bob, a lick or a rimjob forced with the target as both stand, on this screen only
/// (no session, line-up or lines sent, and a lick whatever the body has in front), and a crouch set by hand.</summary>
public static class BodyOralTests
{
    private static readonly DpsHole MouthSpot = BodySpots.Default(Spot.Mouth);
    private static DpsLink? forced;
    private static bool myMouth;
    private static float crouch;

    /// Keeps the forced link and its bodies going; a real DPS ends it.
    public static void Tick(Plugin plugin)
    {
        if (forced is not { } link) return;
        if (plugin.Dps.Active || !plugin.Configuration.DpsOn || !DpsState.Alive(link.Giver) || !DpsState.Alive(link.Receiver))
        {
            Stop(plugin);
            return;
        }
        foreach (var actor in new[] { link.Giver, link.Receiver })
        {
            plugin.BodyPipeline.Want(actor);
            plugin.BodyRegistry.Request(actor);
        }
        if (plugin.DpsState.Links.Count != 1 || !ReferenceEquals(plugin.DpsState.Links[0], link)) plugin.DpsState.SetLinks([link]);
    }

    private static void Stop(Plugin plugin)
    {
        if (plugin.DpsState.Links.Count == 1 && ReferenceEquals(plugin.DpsState.Links[0], forced)) plugin.DpsState.SetLinks([]);
        forced = null;
    }

    public static void Draw(Plugin plugin)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Oral with the target, as you both stand (this screen only)");
        var me = Plugin.ObjectTable.LocalPlayer;
        var target = me == null ? null : TestPartnerPanel.Target(me);
        ImGui.Checkbox("My mouth on them##PoseKitOralMine", ref myMouth);
        using (ImRaii.Disabled(target == null || plugin.Dps.Active))
        {
            void Button(string label, bool anal, bool noShaft)
            {
                ImGui.SameLine();
                if (!ImGui.Button(label + "##PoseKitOralForce") || me == null || target == null) return;
                forced = myMouth ? new DpsLink(target.Address, me.Address, Spot.Mouth, MouthSpot, anal, noShaft) : new DpsLink(me.Address, target.Address, Spot.Mouth, MouthSpot, anal, noShaft);
            }
            Button("Bob", false, false);
            Button("Lick", false, true);
            Button("Rimjob", true, false);
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(forced == null))
            if (ImGui.Button("Stop##PoseKitOralStop")) Stop(plugin);

        var legs = plugin.BodyCrouch.Legs;
        foreach (var (key, run) in plugin.Oral.Runs)
        {
            ImGui.TextUnformatted($"{(run.Rim ? "Rimjob" : run.Lick ? "Lick" : "Bob")}: phase {run.Phase * 180 / System.MathF.PI:0}, weight {run.Weight:0.00}, " +
                                  $"knelt {run.Kneel}, depth fix {run.DepthFix * 100:0.0} cm after {run.Settled:0.0} s; {(run.Miss.Length > 0 ? run.Miss : "leant")}");
            Stance(legs, key.On);
        }

        ImGui.SetNextItemWidth(160);
        ImGui.SliderFloat("Crouch##PoseKitCrouchLevel", ref crouch, 0f, BodyCrouch.Most, "%.2f");
        ImGui.SameLine();
        if (ImGui.Button("Me##PoseKitCrouchMe") && me != null) plugin.BodyCrouch.SetLevel(me.Address, crouch);
        ImGui.SameLine();
        using (ImRaii.Disabled(target == null))
            if (ImGui.Button("Target##PoseKitCrouchTarget") && target != null) plugin.BodyCrouch.SetLevel(target.Address, crouch);
        if (plugin.Oral.Runs.Count == 0)
            foreach (var actor in legs.Stances.Keys) Stance(legs, actor);
    }

    private static void Stance(KissLean legs, nint actor)
    {
        if (!legs.Stances.TryGetValue(actor, out var s)) return;
        const float deg = 180 / System.MathF.PI;
        ImGui.TextUnformatted($"  Legs: {(s.To.Kneel ? $"kneeling, sat {s.To.Sit * deg:0}, knees {s.To.KneeZ:0.00} ahead {s.To.Spread:0.00} apart" : $"standing, down {s.To.Drop:0.00}")}; " +
                              $"miss {s.To.Miss:0.000}, in {s.W:0.00}, on the knees {s.Down:0.00}, reach {s.LickReach:0.00}{(s.Held ? ", held" : "")}");
    }
}
#endif
