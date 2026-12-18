#if DEBUG
using Dalamud.Bindings.ImGui;
using PoseKit.Body.Reactions;

namespace PoseKit.Windows;

/// <summary>Debug: the soft penis, the bend off bodies and the opening fit tried on this player or the target alone.</summary>
public static class PenisSoftTests
{
    private static bool onTarget;
    private static float hard = 0.5f;

    public static void Draw(Plugin plugin)
    {
        var soft = plugin.PenisSoft;
        var collide = plugin.ShaftCollide;
        ImGui.Spacing();
        ImGui.TextUnformatted("Soft penis, collision, opening fit");
        var me = Plugin.ObjectTable.LocalPlayer;
        ImGui.Checkbox("On the target, as if theirs were yours##PoseKitSoftTarget", ref onTarget);
        var who = onTarget && me != null ? TestPartnerPanel.Target(me)?.Address ?? 0 : me?.Address ?? 0;
        soft.TreatAsMine = onTarget ? who : 0;
        if (who == 0)
        {
            PoseKitUi.TextWrappedDisabled("Nobody to try it on.");
            return;
        }
        if (ImGui.Button("Soft now##PoseKitSoftNow")) soft.GoSoft(who);
        ImGui.SameLine();
        if (ImGui.Button("Hard now##PoseKitHardNow")) soft.GoHard(who);
        ImGui.SameLine();
        if (ImGui.Button("Came##PoseKitCame")) soft.Came(who);
        ImGui.SameLine();
        if (ImGui.Button("Record 3 s##PoseKitSoftLog")) soft.StartLog(who, 3f);
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderFloat("How hard##PoseKitHowHard", ref hard, 0f, 1f, "%.2f")) soft.SetHard(who, hard);
        PoseKitUi.TextWrappedDisabled("Staying soft needs \"Penis softens when left alone\" on. A target is only posed while a DPS with them runs or they're your partner.");
        if (soft.StateOf(who) is { } s)
            ImGui.TextUnformatted($"Hard {s.Hard:0.00}, shown soft {s.Soft:0.00}, spent {s.Spent}, balls in {s.Shrink:0.00}");
        if (soft.LogNote.Length > 0) PoseKitUi.TextWrappedDisabled(soft.LogNote);

        var on = collide.On;
        if (ImGui.Checkbox("Shafts bend off bodies (off in S&G)##PoseKitCollide", ref on)) collide.On = on;
        ImGui.SameLine();
        var shown = collide.Shown;
        if (ImGui.Checkbox("Show the shapes##PoseKitCollideShow", ref shown)) collide.Shown = shown;

        var registry = plugin.BodyRegistry;
        if (ImGui.Button("Measure the shaft##PoseKitMeasure")) registry.RequestMeasure(who);
        ImGui.SameLine();
        ImGui.TextUnformatted($"radius {registry.MeasuredRadius(who) * 100:0.00} cm. {registry.MeasureNote}");
        foreach (var (key, f) in plugin.HoleFit.All)
            ImGui.TextUnformatted($"{key.Which} on {key.Actor:X}: shaft {f.Radius * 200:0.0} cm, opening {f.Half * 200:0.0} cm, open {f.Open:0.00}, fit x{f.Fit:0.00}");
    }
}
#endif
