using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace PoseKit.Windows;

/// <summary>
/// The DPS by itself: what's running in words and who started it, and the row to start, switch or stop one. A library
/// play picks the act from the animation's names, which can be wrong or say nothing; this is where the player puts it
/// right without opening the main window.
/// </summary>
public sealed class DpsWindow : Window
{
    private readonly Plugin plugin;

    public DpsWindow(Plugin plugin)
        : base("DPS###PoseKitDps", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(430, 0), MaximumSize = new Vector2(430, 2000) };
    }

    public override void Draw()
    {
        PoseKitUi.PaintWindowBackground();
        using var theme = PoseKitUi.PushTheme();
        if (!plugin.Configuration.DpsOn)
        {
            PoseKitUi.TextWrappedDisabled("DPS is turned off. Turn it on in the settings, under Body.");
            return;
        }
        var dps = plugin.Dps;
        var all = dps.All;
        if (all.Count == 1 && dps.Current is { } now)
        {
            ImGui.TextWrapped($"{(now.On ? "With" : "Starting with")} {now.Partner}: {dps.Words}.");
            PoseKitUi.TextWrappedDisabled($"Started by {dps.StartedBy}. Pick something else below and press Switch, or End.");
        }
        else if (all.Count > 0)
        {
            // Several at once, or one with someone who isn't picked: each with its own End.
            foreach (var running in all)
            {
                if (PoseKitUi.DangerButton($"End##PoseKitDpsEnd{running.Partner:X}")) dps.EndWith(running.Partner, "you ended it");
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextWrapped($"{(running.On ? "With" : "Starting with")} {running.Name}: {running.Words}.");
            }
            PoseKitUi.TextWrappedDisabled("Pick who below to start another or switch theirs. A hand, a mouth and each other part is in one DPS at a time.");
        }
        else
        {
            ImGui.TextWrapped("No DPS running.");
            PoseKitUi.TextWrappedDisabled("Playing an animation whose name states the act starts one by itself. For any other, play it first, " +
                                          "then pick below whose and where, and press Start.");
        }
        // What other members of the group are in with each other: theirs to change and end.
        foreach (var scene in dps.MemberScenes) ImGui.TextColored(PoseKitUi.Muted, $"{dps.Describe(scene)} (theirs)");
        DpsPanel.DrawRow(plugin);
        ImGui.Spacing();
        ImGui.Separator();
        if (ImGui.Button("Companions...##PoseKitDpsCompanions")) plugin.ToggleCompanions();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Characters of your own beside you, on your screen only: a DPS with one, or a scene between two.\nIn GPose, the actors there.");
        if (plugin.Dps.Scenes.Count > 0)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PoseKitUi.Muted, plugin.Dps.Scenes.Count == 1 ? "1 scene running" : $"{plugin.Dps.Scenes.Count} scenes running");
        }
    }
}
