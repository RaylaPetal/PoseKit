using System;
using Dalamud.Game.Gui.Dtr;

namespace PoseKit.Windows;

/// <summary>
/// The optional entry in the server info bar, which says whether the player is paired. The partner's name is only in the
/// tooltip, since the bar is in every screenshot and stream. There's no entry at all while the setting is off.
/// </summary>
public sealed class InfoBar(Plugin plugin) : IDisposable
{
    private IDtrBarEntry? entry;
    private (bool Shown, Pairing.PartnerIdentity? Peer)? current;

    public void Dispose() => Remove();

    public void Tick()
    {
        if (!plugin.Configuration.ShowInfoBar)
        {
            Remove();
            return;
        }

        var state = plugin.PairingState;
        var wanted = (Shown: !plugin.Screen.Cleared, Peer: state.Active ? state.Peer : null);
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
        entry.Text = wanted.Peer != null ? "PoseKit: paired" : "PoseKit: not paired";
        entry.Tooltip = (wanted.Peer is { } peer ? $"Paired with {peer}" : "Not paired") +
                        "\nClick to open or close PoseKit. Right-click for the quick library.";
    }

    private void Remove()
    {
        entry?.Remove();
        entry = null;
        current = null;
    }
}
