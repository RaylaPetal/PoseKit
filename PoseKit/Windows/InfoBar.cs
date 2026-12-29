using System;
using Dalamud.Game.Gui.Dtr;

namespace PoseKit.Windows;

/// <summary>
/// The optional entry in the server info bar, which says whether the player is paired. The names are only in the
/// tooltip, since the bar is in every screenshot and stream. There's no entry at all while the setting is off.
/// </summary>
public sealed class InfoBar(Plugin plugin) : IDisposable
{
    private IDtrBarEntry? entry;
    private (bool Shown, string? With)? current;

    public void Dispose() => Remove();

    public void Tick()
    {
        if (!plugin.Configuration.ShowInfoBar)
        {
            Remove();
            return;
        }

        var state = plugin.PairingState;
        var wanted = (Shown: !plugin.Screen.Cleared, With: state.Active ? string.Join(", ", state.Members) : null);
        if (entry != null && current == wanted) return;
        current = wanted;

        if (entry == null)
        {
            entry = Plugin.DtrBar.Get("PoseKit");
            entry.OnClick = click =>
            {
                if (click.ClickType == MouseClickType.Right) plugin.ToggleQuickLibrary();
                else plugin.ToggleMainUi();
            };
        }
        entry.Shown = wanted.Shown;
        entry.Text = wanted.With != null ? "PoseKit: paired" : "PoseKit: not paired";
        entry.Tooltip = (wanted.With is { } with ? $"Paired with {with}" : "Not paired") +
                        "\nClick to open or close PoseKit. Right-click for the quick library.";
    }

    private void Remove()
    {
        entry?.Remove();
        entry = null;
        current = null;
    }
}
