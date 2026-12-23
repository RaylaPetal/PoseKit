using System;
using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace PoseKit.Windows;

/// <summary>
/// The way to every body window and action from the main window and the quick library: one strip of buttons that
/// wraps to the width it has. The ring only shows with someone to play with, and the rest was commands and keys.
/// </summary>
public static class BodyLauncher
{
    public static void Draw(Plugin plugin, string id)
    {
        var config = plugin.Configuration;
        var entries = new List<(string Label, string Tip, bool Lit, bool Enabled, Action Do)>();
        if (config.DpsOn)
        {
            var words = plugin.Dps.Words;
            entries.Add((words.Length > 0 ? $"DPS: {words}" : "DPS", words.Length > 0 ? "A DPS is running. Open its window to switch the spot or stop it."
                : "The DPS window: pick whose and where, with your partner or a companion.", words.Length > 0, true, plugin.ToggleDps));
        }
        entries.Add(("Companions", "Add a companion to play with by yourself, pick who you're with, set up scenes and GPose actors.", !plugin.Bodies.Synced, true, plugin.ToggleCompanions));
        if (config.ToyboxOn)
            entries.Add(("Toybox", "A toy in each hand, taken in and out of a spot.", plugin.Toybox.Held[0] || plugin.Toybox.Held[1], true, plugin.ToggleToybox));
        if (config.RemoteToysOn) entries.Add(("Toy remote", "Worn toys and their remote: yours, or your partner's if they allow it.", false, true, plugin.ToggleRemote));
        if (config.SlapsOn) entries.Add(("Slap", plugin.Slaps.On ? "The rings go away." : "Rings show on you and who you're with: click to slap, hold to grab.", plugin.Slaps.On, true, plugin.Slaps.Toggle));
        var someone = plugin.Hug.Offered;
        entries.Add((plugin.Hug.On ? "Let go" : "Hug", someone ? "Both arms round them. Stand right by them." : "Pair with someone or pick a companion first.", plugin.Hug.On, someone || plugin.Hug.On, plugin.Hug.Toggle));
        entries.Add(("Kiss", plugin.Kiss.Offered ? "A short kiss. Stand right by them." : "Pair with someone or pick a companion first.", plugin.Kiss.Going, plugin.Kiss.Offered && !plugin.Kiss.Going, plugin.Kiss.Toggle));

        // In rows that fit the width, each centred.
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var left = ImGui.GetCursorPosX();
        var room = ImGui.GetContentRegionAvail().X;
        var rows = new List<(int From, int To, float Width)>();
        var (from, width) = (0, 0f);
        for (var i = 0; i < entries.Count; i++)
        {
            var w = PoseKitUi.ButtonWidth(entries[i].Label);
            if (i > from && width + spacing + w > room)
            {
                rows.Add((from, i, width));
                (from, width) = (i, 0f);
            }
            width += (i > from ? spacing : 0f) + w;
        }
        rows.Add((from, entries.Count, width));
        foreach (var (start, end, rowWidth) in rows)
        {
            ImGui.SetCursorPosX(left + MathF.Max(0f, (room - rowWidth) / 2));
            for (var i = start; i < end; i++)
            {
                var (label, tip, lit, enabled, act) = entries[i];
                if (i > start) ImGui.SameLine();
                using (ImRaii.Disabled(!enabled))
                using (ImRaii.PushColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive), lit))
                {
                    if (ImGui.Button($"{label}##PoseKitBody{id}{i}")) act();
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);
            }
        }
    }
}
