using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Library;

namespace PoseKit.Windows;

/// <summary>
/// The Mixes place: scenes the player puts together from an animation for each of two people, out of any of their
/// mods (see Library.Mix). Tiles like the rest of the library, and an editor in their place while one is made or changed.
/// </summary>
public sealed partial class QuickLibraryWindow
{
    private const string MixesPlace = "mixes";

    private string? pickedMixId;

    /// The picked mix with the player on its second role.
    private bool mixSwapped;

    /// The mix being made or changed. Its Id says which saved one it replaces, if any.
    private Mix? draft;

    private readonly string[] animationSearch = ["", ""];

    private void DrawMixesPlace()
    {
        if (draft != null)
        {
            DrawMixEditor(draft);
            return;
        }

        if (ImGui.Button("New mix##PoseKitLibraryNewMix"))
            draft = Mixes.New();
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        PoseKitUi.TextWrappedDisabled("An animation for each of you, from any of your mods, played together.");

        var all = plugin.Configuration.Mixes;
        var text = search.Trim();
        var mixes = text.Length == 0 ? all : all.Where(mix => mix.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (all.FirstOrDefault(mix => mix.Id == pickedMixId) is { } picked)
            DrawMixDetail(picked);
        if (mixes.Count == 0)
        {
            if (all.Count > 0) PoseKitUi.TextWrappedDisabled("No mix matches your search.");
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var gap = MathF.Round(8f * scale);
        var wanted = Math.Clamp(plugin.Configuration.LibraryTileSize, MinTile, MaxTile) * scale;
        var width = ImGui.GetContentRegionAvail().X;
        var columns = Math.Max(1, (int)((width + gap) / (wanted + gap)));
        var side = MathF.Max(32f, MathF.Floor((width - gap * (columns - 1)) / columns));
        var picture = MathF.Round(side * PictureHeight);
        var size = new Vector2(side, picture + MathF.Round(ImGui.GetTextLineHeight() * 2 + 12f * scale));

        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
        for (var i = 0; i < mixes.Count; i++)
        {
            if (i % columns != 0) ImGui.SameLine();
            DrawMixTile(mixes[i], size, picture);
        }
    }

    private void DrawMixTile(Mix mix, Vector2 size, float picture)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.PushID(mix.Id);
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##PoseKitLibraryMixTile", size);
        var hovered = ImGui.IsItemHovered();
        var max = min + size;
        var side = size.X;
        var isPicked = pickedMixId == mix.Id;

        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(TileBack), TileRounding);
        drawList.AddRectFilled(min, min + new Vector2(side, picture), ImGui.GetColorU32(TilePicture), TileRounding, ImDrawFlags.RoundCornersTop);
        if (plugin.Configuration.LibraryPreviews)
            DrawWire(plugin.Previews.Get(mix, race => MixFiles(mix, race)), min + new Vector2((side - picture) / 2, 0), picture, hovered || isPicked);

        var line = ImGui.GetTextLineHeight();
        var text = new Vector2(MathF.Round(min.X + 8f * scale), MathF.Round(max.Y - 2 * line - 6f * scale));
        var wide = MathF.Max(1f, side - 16f * scale);
        CutText(drawList, text, wide, mix.Name, Vector4.One);
        CutText(drawList, text + new Vector2(0, line), wide, string.Join(" + ", mix.Roles.Select(role => $"{role.Label}: {role.Trigger}")), PoseKitUi.Muted);
        drawList.AddRect(min, max, ImGui.GetColorU32(isPicked ? PoseKitUi.Accent : hovered ? TileBorderHovered : TileBorder), TileRounding,
            ImDrawFlags.None, isPicked ? 2f : 1f);

        if (clicked)
        {
            if (!isPicked) mixSwapped = false;
            pickedMixId = mix.Id;
        }
        if (hovered)
        {
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) Mixes.Play(plugin, mix, 0);
            ImGui.BeginTooltip();
            ImGui.TextUnformatted(mix.Name);
            foreach (var role in mix.Roles)
                ImGui.TextColored(PoseKitUi.Muted, $"{role.Label}: {role.Option}");
            ImGui.TextColored(PoseKitUi.Muted, "Click for its buttons, or double-click to play the first role.");
            ImGui.EndTooltip();
        }
        ImGui.PopID();
    }

    /// One file a role, in the roles' order, so the figures' colours are the roles'.
    private List<string> MixFiles(Mix mix, string race)
    {
        var files = new List<string>();
        foreach (var role in mix.Roles)
        {
            if (Mixes.Find(plugin.DiscoveredPoses, role) is { } found)
                files.AddRange(Wires.WireFiles.For(found.Option, found.Mod.ModPath, race, found.Trigger));
        }
        return files;
    }

    /// The picked mix above the tiles: who plays what, and its buttons.
    private void DrawMixDetail(Mix mix)
    {
        ImGui.PushID("PoseKitLibraryMixDetail");
        PoseKitUi.Panel(RowPanel, () =>
        {
            var pairing = plugin.PairingState;
            var together = pairing.Active && !pairing.SoloPlayEnabled && pairing.Peer != null;
            var own = mixSwapped ? 1 : 0;
            var rowRight = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - 4;

            ImGui.TextColored(PoseKitUi.Accent, mix.Name);
            var ready = true;
            for (var i = 0; i < mix.Roles.Count; i++)
            {
                var role = mix.Roles[(own + i) % mix.Roles.Count];
                var who = i == 0 ? "You" : pairing.Peer?.Name ?? "Partner";
                var found = Mixes.Find(plugin.DiscoveredPoses, role) != null;
                // Alone, only this side's animation has to be there.
                ready &= found || (i > 0 && !together);
                ImGui.TextColored(found ? PoseKitUi.Muted : PoseKitUi.Bad,
                    found ? $"{who}: {role.Label} ({role.Trigger})" : $"{who}: {role.Label} (not in your selected mods anymore)");
            }

            using (ImRaii.Disabled(!ready || plugin.CoupleRelayOutbox.PendingPresetName != null))
            {
                if (ImGui.SmallButton(together ? "Play together##PoseKitMixPlay" : "Play##PoseKitMixPlay"))
                    Mixes.Play(plugin, mix, own);
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(together
                    ? "Asks your partner to play their role, and plays yours once they accept. They need the mod their animation is from."
                    : "Plays your role. Pair with someone to play both.");

            ImGui.SameLine(0, RowItemSpacing);
            if (ImGui.SmallButton("Swap##PoseKitMixSwap")) mixSwapped = !mixSwapped;
            ImGui.SameLine(0, RowItemSpacing);
            if (ImGui.SmallButton("Edit##PoseKitMixEdit")) draft = mix.Clone();

            SameLineIfFits(ImGui.CalcTextSize("Delete").X + ImGui.GetStyle().FramePadding.X * 2, rowRight);
            using (ImRaii.Disabled(!ImGui.GetIO().KeyCtrl))
            {
                if (ImGui.SmallButton("Delete##PoseKitMixDelete"))
                {
                    plugin.Configuration.Mixes.RemoveAll(saved => saved.Id == mix.Id);
                    plugin.Configuration.Save();
                    pickedMixId = null;
                }
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Hold Ctrl and click to delete this mix.");

            SameLineIfFits(ImGui.CalcTextSize("Close").X + ImGui.GetStyle().FramePadding.X * 2, rowRight, 12);
            using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero).Push(ImGuiCol.Text, PoseKitUi.Muted))
            {
                if (ImGui.SmallButton("Close##PoseKitMixClose")) pickedMixId = null;
            }
        });
        ImGui.PopID();
        ImGui.Spacing();
    }

    private void DrawMixEditor(Mix mix)
    {
        var saved = plugin.Configuration.Mixes.FindIndex(other => other.Id == mix.Id);
        PoseKitUi.CardTitle(saved >= 0 ? "Edit mix" : "New mix");
        PoseKitUi.CardTitleRule();

        var name = mix.Name;
        ImGui.SetNextItemWidth(MathF.Min(360f, ImGui.GetContentRegionAvail().X));
        if (ImGui.InputTextWithHint("##PoseKitMixName", "Name of the mix", ref name, 64)) mix.Name = name;

        var complete = mix.Name.Trim().Length > 0;
        for (var i = 0; i < mix.Roles.Count; i++)
        {
            ImGui.Spacing();
            ImGui.PushID(i);
            complete &= DrawMixRoleEditor(mix.Roles[i], i);
            ImGui.PopID();
        }

        ImGui.Spacing();
        using (ImRaii.Disabled(!complete))
        {
            if (ImGui.Button("Save##PoseKitMixSave"))
            {
                mix.Name = mix.Name.Trim();
                // Replaced rather than changed, so its preview is made again.
                if (saved >= 0) plugin.Configuration.Mixes[saved] = mix;
                else plugin.Configuration.Mixes.Add(mix);
                plugin.Configuration.Save();
                pickedMixId = mix.Id;
                mixSwapped = false;
                draft = null;
            }
        }
        if (!complete && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Give it a name and pick an animation for both roles.");
        ImGui.SameLine();
        if (ImGui.Button("Cancel##PoseKitMixCancel")) draft = null;
    }

    /// A role's name, then its animation picked in three steps: the mod, one of its options, and (when the option has
    /// several) the emote or pose that plays it. True once it names an animation that exists.
    private bool DrawMixRoleEditor(MixRole role, int index)
    {
        var width = MathF.Min(360f, ImGui.GetContentRegionAvail().X);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(FigureColors[index % FigureColors.Length], $"Role {index + 1}");
        ImGui.SameLine();
        var label = role.Label;
        ImGui.SetNextItemWidth(160f);
        if (ImGui.InputTextWithHint("##PoseKitMixRoleLabel", "Dom, Sub, ...", ref label, 24)) role.Label = label;

        var mod = plugin.DiscoveredPoses.FirstOrDefault(each => each.ModDirectory == role.ModDirectory);
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##PoseKitMixRoleMod", mod?.ModName ?? "Pick a mod"))
        {
            foreach (var each in plugin.DiscoveredPoses.OrderBy(each => each.ModName, StringComparer.OrdinalIgnoreCase))
            {
                if (!ImGui.Selectable($"{each.ModName}##{each.ModDirectory}", each == mod) || each == mod) continue;
                (role.ModDirectory, role.Group, role.Option, role.Trigger) = (each.ModDirectory, "", "", "");
                animationSearch[index] = "";
            }
            ImGui.EndCombo();
        }

        var found = Mixes.Find(plugin.DiscoveredPoses, role);
        using (ImRaii.Disabled(mod == null))
        {
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo("##PoseKitMixRoleAnimation", role.Option.Length == 0 ? "Pick an animation" : found == null ? $"{role.Option} (gone)" : role.Option,
                    ImGuiComboFlags.HeightLarge))
            {
                if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##PoseKitMixRoleSearch", "Search this mod...", ref animationSearch[index], 64);

                var text = animationSearch[index].Trim().ToLowerInvariant();
                const int most = 300;
                var shown = 0;
                foreach (var entry in plugin.LibraryIndex)
                {
                    if (entry.Mod != mod || (text.Length > 0 && !entry.SearchText.Contains(text, StringComparison.Ordinal))) continue;
                    if (++shown > most)
                    {
                        ImGui.TextColored(PoseKitUi.Muted, "More than these: search to narrow them down.");
                        break;
                    }
                    var isCurrent = found is { } now && now.Option == entry.Option;
                    var title = entry.Group.IsImplicit || entry.Group.Name == entry.DisplayName ? entry.DisplayName : $"{entry.Group.Name} › {entry.DisplayName}";
                    if (!ImGui.Selectable($"{title}##{entry.Id}", isCurrent)) continue;
                    role.Group = entry.Group.IsImplicit ? "" : entry.Group.Name;
                    role.Option = entry.Option.Name;
                    role.Trigger = PlayDispatch.TriggerText(entry.Option.Triggers[0]);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndCombo();
            }
        }

        found = Mixes.Find(plugin.DiscoveredPoses, role);
        if (found is { } picked && picked.Option.Triggers.Count > 1)
        {
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo("##PoseKitMixRoleTrigger", PlayDispatch.TriggerButtonText(picked.Trigger)))
            {
                foreach (var trigger in picked.Option.Triggers)
                {
                    if (ImGui.Selectable(PlayDispatch.TriggerButtonText(trigger), trigger == picked.Trigger))
                        role.Trigger = PlayDispatch.TriggerText(trigger);
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("This option plays on several emotes or poses. Pick the one this role uses.");
        }
        return found != null;
    }
}
