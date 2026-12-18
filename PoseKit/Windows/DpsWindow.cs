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
        if (dps.Current is { } now)
        {
            ImGui.TextWrapped($"{(now.On ? "With" : "Starting with")} {now.Partner}: {dps.Words}.");
            PoseKitUi.TextWrappedDisabled($"Started by {dps.StartedBy}. Click another spot to switch, or the lit one to end it.");
        }
        else
        {
            ImGui.TextWrapped("No DPS running.");
            PoseKitUi.TextWrappedDisabled("Playing an animation whose name states the act starts one by itself. For any other, play it first, " +
                                          "then pick here whose penis (TOP yours, BOT your partner's) and where it goes.");
        }
        DpsPanel.DrawRow(plugin);
    }
}
