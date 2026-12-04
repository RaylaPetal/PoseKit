using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Library;
using PoseKit.Pairing;
using PoseKit.Penumbra;
using PoseKit.Presets;

namespace PoseKit.Windows;

/// <summary>
/// The Animations tab: each scanned mod's groups and options, like Penumbra's own settings page,
/// with a Play button per detected trigger. Options without a trigger are still shown so they can be
/// configured.
///
/// Playing records the mod state (Plugin.LastPlayedPenumbraContext) so a saved preset can restore it.
/// </summary>
public static class PenumbraPosePanel
{
    private static string animationSearch = "";

    public static void DrawToolbar(Plugin plugin)
    {
        ImGui.AlignTextToFramePadding();
        PoseKitUi.CardTitle("All Animations", $"{plugin.DiscoveredPoses.Count} MODS");
        ImGui.SameLine(0, 10);
        if (ImGui.Button("Rescan##PoseKitToolbarRescan"))
            plugin.RefreshPenumbraPoses();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Re-scan your selected Penumbra mods for poses and animations.");
        ImGui.SameLine();

        var avail = ImGui.GetContentRegionAvail().X;
        var searchWidth = Math.Min(280f, avail);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - searchWidth);
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##PoseKitAnimationSearch", "Search name, command, or pose number...",
            ref animationSearch, 128);

        if (animationSearch.Length > 0)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(PoseKitUi.Muted, $"Filtering by \"{animationSearch}\"");
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear##PoseKitClearAnimationSearch"))
                animationSearch = "";
        }
        else
        {
            PoseKitUi.TextWrappedDisabled("Open a mod to choose an animation, pose, or option, then press Play.");
        }

        PoseKitUi.CardTitleRule();
    }

    public static void Draw(Plugin plugin)
    {
        if (!plugin.PenumbraIpc.IsAvailable)
        {
            PoseKitUi.TextWrappedDisabled("Penumbra not found — pose discovery unavailable.");
            return;
        }

        if (plugin.DiscoveredPoses.Count == 0)
        {
            PoseKitUi.TextWrappedDisabled("No mods selected — pick some in Settings.");
            return;
        }

        var collectionId = plugin.PenumbraIpc.TryGetLocalPlayerCollectionId();
        var anyVisible = false;
        var activePoses = ActivePoseMap.Build(plugin.DiscoveredPoses);

        anyVisible |= DrawFavorites(plugin, collectionId, animationSearch);

        foreach (var mod in plugin.DiscoveredPoses)
        {
            if (!ModMatches(mod, animationSearch))
                continue;

            anyVisible = true;
            var modPick = ModPickState(plugin, mod);
            var searchTreeFlags = string.IsNullOrWhiteSpace(animationSearch) || modPick != PoseKitUi.PickState.None
                ? ImGuiTreeNodeFlags.None
                : ImGuiTreeNodeFlags.DefaultOpen;
            PoseKitUi.OpenOnce($"mod|{mod.ModDirectory}", modPick != PoseKitUi.PickState.None ? "pick" : null);

            var expanded = ImGui.CollapsingHeader($"{mod.ModName}##PoseKitMod{mod.ModDirectory.GetHashCode()}", searchTreeFlags);
            ShareMenu.ContextMenu(plugin, mod);
            PoseKitUi.DrawPickBadge(modPick);

            // The header spans the whole row; without this it eats the checkbox's clicks.
            ImGui.SetItemAllowOverlap();

            // Playing only ever enables a mod, so this is the way to turn one back off.
            ImGui.SameLine(0, 20);
            var modEnabled = mod.Enabled;
            if (ImGui.Checkbox($"Enabled##PoseKitModEnabled{mod.ModDirectory.GetHashCode()}", ref modEnabled))
                PlayDispatch.SetModEnabled(plugin, mod, collectionId, modEnabled);

            if (collectionId is { } resetCid && plugin.PenumbraIpc.HasTemporarySettings(mod.ModDirectory))
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Reset##PoseKitModReset{mod.ModDirectory.GetHashCode()}"))
                    ResetMod(plugin, mod, resetCid);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Undo PoseKit's changes to this mod and go back to your Penumbra settings.");
            }

            if (!expanded)
                continue;

            // Group names like "Options" repeat across mods; without this their combos share an id.
            ImGui.PushID(mod.ModDirectory);
            ImGui.Indent();
            if (!mod.Enabled)
                PoseKitUi.TextWrappedDisabled("Disabled in Penumbra — playing anything below enables it temporarily, or use the checkbox above.");
            foreach (var group in mod.Groups)
            {
                if (GroupMatches(mod, group, animationSearch))
                    DrawGroup(plugin, mod, group, collectionId, animationSearch, activePoses);
            }
            ImGui.Unindent();
            ImGui.PopID();
        }

        if (!anyVisible)
            ImGui.TextDisabled("No animations match this search.");
    }

    private static void DrawGroup(Plugin plugin, PoseModInfo mod, PoseModGroup group, Guid? collectionId, string filter,
        Dictionary<PoseIdentifier, List<(PoseModInfo Mod, PoseModOption Option)>> activePoses)
    {
        ImGui.PushID(group.Name);

        if (group.IsImplicit)
        {
            // The mod's always-active files: nothing to select, just trigger buttons.
            ImGui.TextUnformatted(group.Name);
            foreach (var option in group.Options)
            {
                if (DescribeConflict(plugin, activePoses, mod, option, collectionId) is { } conflict)
                    PoseKitUi.DrawConflictMarker(ConflictId(mod, option), conflict.Tooltip, conflict.Resolve);
                DrawOptionPickMarker(plugin, mod, option);
                DrawOptionStar(plugin, mod, group, option);
                DrawTriggerButtons(plugin, mod, group, option, collectionId, "PoseKitDefaultPlay");
            }
            ImGui.PopID();
            return;
        }

        var showAllOptions = Matches(mod.ModName, filter) || Matches(group.Name, filter);
        var visibleOptions = showAllOptions
            ? group.Options
            : group.Options.FindAll(option => OptionMatches(option, filter));

        if (group.MultiSelect)
        {
            var groupHasPick = visibleOptions.Any(o => OptionPickState(plugin, mod, o) != PoseKitUi.PickState.None);
            var searchTreeFlags = string.IsNullOrWhiteSpace(filter) || groupHasPick
                ? ImGuiTreeNodeFlags.None
                : ImGuiTreeNodeFlags.DefaultOpen;
            PoseKitUi.OpenOnce($"group|{mod.ModDirectory}|{group.Name}", groupHasPick ? "pick" : null);

            if (ImGui.CollapsingHeader(group.Name, searchTreeFlags))
            {
                ImGui.Indent();
                foreach (var option in visibleOptions)
                {
                    var isChecked = group.Selected.Contains(option.Name);
                    bool toggled;
                    using (ImRaii.PushColor(ImGuiCol.Text, PoseKitUi.Favorite, Favorites.IsFavorite(plugin.Configuration, mod, group, option)))
                        toggled = ImGui.Checkbox(option.Name, ref isChecked);
                    if (toggled && collectionId is { } cid)
                    {
                        var newSelection = new HashSet<string>(group.Selected);
                        if (isChecked) newSelection.Add(option.Name);
                        else newSelection.Remove(option.Name);

                        PlayDispatch.ApplyGroupChange(plugin, mod, group, newSelection, cid);
                    }

                    if (isChecked && DescribeConflict(plugin, activePoses, mod, option, collectionId) is { } conflict)
                        PoseKitUi.DrawConflictMarker(ConflictId(mod, option), conflict.Tooltip, conflict.Resolve);
                    DrawOptionPickMarker(plugin, mod, option);
                    DrawOptionStar(plugin, mod, group, option);

                    DrawTriggerButtons(plugin, mod, group, option, collectionId, $"PoseKitMultiPlay{option.Name.GetHashCode()}");
                }
                ImGui.Unindent();
            }
        }
        else
        {
            ImGui.TextUnformatted(group.Name);

            var selectedOption = FindSelected(group);
            var currentLabel = selectedOption?.Name ?? "Disabled";
            ImGui.SetNextItemWidth(Math.Min(260f, ImGui.GetContentRegionAvail().X));
            if (ImGui.BeginCombo("##PoseKitGroupCombo", currentLabel))
            {
                // Turns just this group back off. Skipped when the mod has its own "Disabled" option.
                if (!group.Options.Exists(o => o.Name.Equals("Disabled", StringComparison.OrdinalIgnoreCase)))
                {
                    var isOff = selectedOption == null || selectedOption.Triggers.Count == 0;
                    if (ImGui.Selectable("Disabled##PoseKitGroupDisabled", isOff) && collectionId is { } offCid)
                    {
                        HashSet<string> offSelection = FindOffOption(group) is { } off ? [off.Name] : [];
                        PlayDispatch.ApplyGroupChange(plugin, mod, group, offSelection, offCid, enabled: mod.Enabled);
                    }
                }

                foreach (var option in visibleOptions)
                {
                    var isSelected = group.Selected.Contains(option.Name);
                    bool clicked;
                    using (ImRaii.PushColor(ImGuiCol.Text, PoseKitUi.Favorite, Favorites.IsFavorite(plugin.Configuration, mod, group, option)))
                        clicked = ImGui.Selectable(option.Name, isSelected);
                    if (clicked && collectionId is { } cid)
                    {
                        PlayDispatch.ApplyGroupChange(plugin, mod, group, [option.Name], cid);
                    }

                    DrawOptionPickMarker(plugin, mod, option);
                    DrawOptionStar(plugin, mod, group, option);

                    // Every option gets a Play button that selects it first.
                    DrawTriggerButtons(plugin, mod, group, option, collectionId, $"PoseKitComboPlay{option.Name.GetHashCode()}",
                        beforePlay: isSelected || collectionId is null
                            ? null
                            : () => PlayDispatch.ApplyGroupChange(plugin, mod, group, [option.Name], collectionId.Value),
                        compact: true);
                }

                ImGui.EndCombo();
            }

            if (selectedOption != null && DescribeConflict(plugin, activePoses, mod, selectedOption, collectionId) is { } comboConflict)
                PoseKitUi.DrawConflictMarker(ConflictId(mod, selectedOption), comboConflict.Tooltip, comboConflict.Resolve);
            if (selectedOption != null)
                DrawOptionPickMarker(plugin, mod, selectedOption);

            if (selectedOption != null)
            {
                DrawOptionStar(plugin, mod, group, selectedOption);
                DrawTriggerButtons(plugin, mod, group, selectedOption, collectionId, "PoseKitGroupPlay");
            }
        }

        ImGui.PopID();
    }

    /// The option's star, on the current line. Options with nothing to play get none.
    private static void DrawOptionStar(Plugin plugin, PoseModInfo mod, PoseModGroup group, PoseModOption option)
    {
        if (option.Triggers.Count == 0) return;
        ImGui.SameLine();
        if (PoseKitUi.FavoriteStar($"Option{option.Name.GetHashCode()}", Favorites.IsFavorite(plugin.Configuration, mod, group, option)))
            Favorites.Toggle(plugin.Configuration, mod, group, option);
    }

    /// Every starred animation in a section of its own above the mods, playable without opening
    /// their mod or group (a list group can hold hundreds). Playing selects the option first, like
    /// the combo's buttons. False when none matches the search.
    private static bool DrawFavorites(Plugin plugin, Guid? collectionId, string filter)
    {
        var favorites = Favorites.All(plugin.Configuration, plugin.DiscoveredPoses)
            .Where(f => string.IsNullOrWhiteSpace(filter) || Matches(f.Mod.ModName, filter) || Matches(f.Group.Name, filter) ||
                        OptionMatches(f.Option, filter))
            .ToList();
        if (favorites.Count == 0) return false;

        bool open;
        using (ImRaii.PushColor(ImGuiCol.Text, PoseKitUi.Favorite))
            open = ImGui.CollapsingHeader($"Favorites  ({favorites.Count})##PoseKitFavorites", ImGuiTreeNodeFlags.DefaultOpen);
        if (!open) return true;

        ImGui.PushID("PoseKitFavorites");
        ImGui.Indent();
        foreach (var (mod, group, option) in favorites)
        {
            ImGui.PushID(mod.ModDirectory);
            ImGui.PushID(group.Name);
            ImGui.AlignTextToFramePadding();
            if (PoseKitUi.FavoriteStar($"Option{option.Name.GetHashCode()}", true))
                Favorites.Toggle(plugin.Configuration, mod, group, option);
            ImGui.SameLine();
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(PoseKitUi.Favorite, group.IsImplicit && option.Name is "" or "Default" ? mod.ModName : option.Name);
            ImGui.PopTextWrapPos();
            ImGui.TextColored(PoseKitUi.Muted, Favorites.Context(mod, group));
            DrawOptionPickMarker(plugin, mod, option);
            DrawTriggerButtons(plugin, mod, group, option, collectionId, $"PoseKitFavoritePlay{option.Name.GetHashCode()}",
                PlayDispatch.SelectOptionBeforePlay(plugin, mod, group, option, collectionId));
            ImGui.Spacing();
            ImGui.PopID();
            ImGui.PopID();
        }
        ImGui.Unindent();
        ImGui.PopID();
        ImGui.Separator();
        return true;
    }

    /// Whether a queued pick is in this mod, so its header can open and show a badge.
    private static PoseKitUi.PickState ModPickState(Plugin plugin, PoseModInfo mod)
    {
        var best = PoseKitUi.PickState.None;
        foreach (var group in mod.Groups)
        foreach (var option in group.Options)
        {
            var state = OptionPickState(plugin, mod, option);
            if (state == PoseKitUi.PickState.Both) return state;
            if (state != PoseKitUi.PickState.None) best = state;
        }
        return best;
    }

    /// Whether any of the option's triggers is queued.
    private static PoseKitUi.PickState OptionPickState(Plugin plugin, PoseModInfo mod, PoseModOption option)
    {
        var best = PoseKitUi.PickState.None;
        foreach (var trigger in option.Triggers)
        {
            var state = PoseKitUi.GetPickState(plugin, PlayDispatch.DescribeTriggerLabel(mod, option, trigger));
            if (state == PoseKitUi.PickState.Both) return state;
            if (state != PoseKitUi.PickState.None) best = state;
        }
        return best;
    }

    private static void DrawOptionPickMarker(Plugin plugin, PoseModInfo mod, PoseModOption option) =>
        PoseKitUi.DrawPickBadge(OptionPickState(plugin, mod, option));

    /// Null unless another selected option (in any enabled mod) claims the same pose.
    ///
    /// The fix keeps this option: other mods are disabled, and other options in this same mod are
    /// deselected (a single-select group switches to an option without triggers, if it has one).
    /// Resolve is null when nothing can be fixed.
    private static (string Tooltip, Action? Resolve)? DescribeConflict(Plugin plugin,
        Dictionary<PoseIdentifier, List<(PoseModInfo Mod, PoseModOption Option)>> activePoses,
        PoseModInfo mod, PoseModOption option, Guid? collectionId)
    {
        string? description = null;
        var otherTrackedMods = new List<PoseModInfo>();
        var otherExternalMods = new List<(string ModDirectory, string ModName)>();
        var sameModOthers = new List<PoseModOption>();

        foreach (var trigger in option.Triggers)
        {
            if (trigger.PoseIdentifier is not { } pid) continue;

            if (activePoses.TryGetValue(pid, out var claimants) && claimants.Count > 1)
            {
                foreach (var other in claimants)
                {
                    if (other.Option == option) continue;
                    description ??= $"Also currently selected: \"{other.Option.Name}\" ({other.Mod.ModName}) — both claim {pid.DisplayName}. Only one will actually play.";
                    if (other.Mod != mod && !otherTrackedMods.Contains(other.Mod))
                        otherTrackedMods.Add(other.Mod);
                    else if (other.Mod == mod && !sameModOthers.Contains(other.Option))
                        sameModOthers.Add(other.Option);
                }
            }

            if (plugin.ExternalPoseClaims.TryGetValue(pid, out var external))
            {
                foreach (var claim in external)
                {
                    description ??= $"Also currently active: \"{claim.Label}\" ({claim.ModName}) — not in your Animations list, but both claim {pid.DisplayName}. Only one will actually play.";
                    if (!otherExternalMods.Exists(e => e.ModDirectory == claim.ModDirectory))
                        otherExternalMods.Add((claim.ModDirectory, claim.ModName));
                }
            }
        }

        if (description == null) return null;

        var sameModChanges = SameModDeselection(mod, sameModOthers, out var clearedOptions);
        if (otherTrackedMods.Count + otherExternalMods.Count + clearedOptions.Count == 0 || collectionId is not { } cid)
            return (description, null);

        var fixes = new List<string>();
        if (otherTrackedMods.Count + otherExternalMods.Count > 0)
            fixes.Add("disable " + string.Join(", ", otherTrackedMods.Select(m => m.ModName).Concat(otherExternalMods.Select(e => e.ModName))));
        if (clearedOptions.Count > 0)
            fixes.Add("deselect " + string.Join(", ", clearedOptions.Select(o => $"\"{o.Name}\"")));
        var tooltip = $"{description}\n\nClick to {string.Join(" and ", fixes)} so \"{option.Name}\" plays instead.";

        return (tooltip, () =>
        {
            foreach (var other in otherTrackedMods)
                PlayDispatch.SetModEnabled(plugin, other, cid, false);
            foreach (var (modDirectory, _) in otherExternalMods)
                DisableExternalMod(plugin, cid, modDirectory);
            if (sameModChanges.Count > 0)
                PlayDispatch.ApplyGroupChanges(plugin, mod, sameModChanges, cid);
            PlayDispatch.SetModEnabled(plugin, mod, cid, true);
            plugin.PenumbraIpc.TryRedrawLocalPlayer();
        });
    }

    /// The selections that clear <paramref name="others"/>; <paramref name="cleared"/> lists the
    /// ones that can be cleared.
    private static Dictionary<PoseModGroup, HashSet<string>> SameModDeselection(PoseModInfo mod, List<PoseModOption> others,
        out List<PoseModOption> cleared)
    {
        var changes = new Dictionary<PoseModGroup, HashSet<string>>();
        cleared = [];
        foreach (var other in others)
        {
            if (mod.Groups.FirstOrDefault(g => !g.IsImplicit && g.Options.Contains(other)) is not { } group)
                continue;
            if (!changes.TryGetValue(group, out var selection))
                selection = new HashSet<string>(group.Selected);

            if (group.MultiSelect)
            {
                selection.Remove(other.Name);
            }
            else if (FindOffOption(group) is { } none)
            {
                selection = [none.Name];
            }
            else
            {
                continue;
            }

            changes[group] = selection;
            cleared.Add(other);
        }
        return changes;
    }

    /// A single-select group's "off" option: a trigger-less None/Off/Disabled, else any trigger-less
    /// option. Null when every option has a trigger.
    private static PoseModOption? FindOffOption(PoseModGroup group) =>
        group.Options.FirstOrDefault(o => o.Triggers.Count == 0 && IsOffName(o.Name))
        ?? group.Options.FirstOrDefault(o => o.Triggers.Count == 0);

    private static bool IsOffName(string name) =>
        name.Equals("None", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Off", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Disabled", StringComparison.OrdinalIgnoreCase);

    /// Group names repeat across mods, so the id includes the mod.
    private static string ConflictId(PoseModInfo mod, PoseModOption option) =>
        $"PoseKitConflict{mod.ModDirectory.GetHashCode()}{option.Name.GetHashCode()}";

    /// Temporarily disables an unscanned mod and drops its claims so the marker clears right away.
    private static void DisableExternalMod(Plugin plugin, Guid collectionId, string modDirectory)
    {
        var (_, priority, selections) = plugin.PenumbraIpc.TryGetCurrentSettings(collectionId, modDirectory);
        var allSelections = new Dictionary<string, IReadOnlyList<string>>();
        if (selections != null)
        {
            foreach (var (group, options) in selections)
                allSelections[group] = options;
        }

        if (!plugin.PenumbraIpc.TrySetTemporarySettings(collectionId, modDirectory, false, priority, allSelections))
            return;

        foreach (var claims in plugin.ExternalPoseClaims.Values)
            claims.RemoveAll(c => c.ModDirectory == modDirectory);
    }

    private static bool ModMatches(PoseModInfo mod, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || Matches(mod.ModName, filter)) return true;
        foreach (var group in mod.Groups)
            if (GroupMatches(mod, group, filter)) return true;
        return false;
    }

    private static bool GroupMatches(PoseModInfo mod, PoseModGroup group, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter) || Matches(mod.ModName, filter) || Matches(group.Name, filter))
            return true;
        foreach (var option in group.Options)
            if (OptionMatches(option, filter)) return true;
        return false;
    }

    private static bool OptionMatches(PoseModOption option, string filter)
    {
        if (Matches(option.Name, filter)) return true;
        foreach (var trigger in option.Triggers)
        {
            if (trigger.SlashCommand is { } command && Matches(command, filter)) return true;
            if (trigger.PoseIdentifier is not { } pose) continue;
            if (Matches(pose.DisplayName, filter) || Matches(pose.EmoteModeId.ToString(), filter)
                || Matches(pose.CPoseState.ToString(), filter))
                return true;
        }
        return false;
    }

    private static bool Matches(string value, string filter)
        => value.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase);

    /// Drops PoseKit's temporary settings for this mod only and shows Penumbra's own settings again.
    private static void ResetMod(Plugin plugin, PoseModInfo mod, Guid collectionId)
    {
        if (!plugin.PenumbraIpc.TryResetTemporarySettings(collectionId, mod.ModDirectory)) return;
        plugin.PenumbraPoseScanner.RefreshSettings(mod);
        plugin.PenumbraIpc.TryRedrawLocalPlayer();
    }

    private static PoseModOption? FindSelected(PoseModGroup group)
    {
        foreach (var option in group.Options)
            if (group.Selected.Contains(option.Name))
                return option;
        return null;
    }

    /// <param name="beforePlay">Runs first, e.g. to select the option.</param>
    /// <param name="compact">Small buttons, for rows inside a combo dropdown.</param>
    private static void DrawTriggerButtons(Plugin plugin, PoseModInfo mod, PoseModGroup group, PoseModOption option,
        Guid? collectionId, string idPrefix, Action? beforePlay = null, bool compact = false)
    {
        var triggers = option.Triggers;
        for (var i = 0; i < triggers.Count; i++)
        {
            var trigger = triggers[i];
            var pick = PoseKitUi.GetPickState(plugin, PlayDispatch.DescribeTriggerLabel(mod, option, trigger));

            using (PoseKitUi.PushPickButtonStyle(pick))
            {
                var label = $"{PlayDispatch.TriggerButtonText(trigger)}##{idPrefix}{i}";
                PoseKitUi.SameLineIfFits(PoseKitUi.ButtonWidth(label));
                if (compact ? ImGui.SmallButton(label) : ImGui.Button(label))
                    PlayDispatch.ClickTrigger(plugin, mod, group, option, trigger, collectionId, beforePlay);
            }

            PoseKitUi.DrawPickBadge(pick);
        }
    }

    private static (PoseModInfo Mod, PoseModGroup Group, PoseModOption Option, PoseTriggerHint Trigger)? FindByTriggerLabel(
        Plugin plugin, string label)
    {
        foreach (var mod in plugin.DiscoveredPoses)
        foreach (var group in mod.Groups)
        foreach (var option in group.Options)
        foreach (var trigger in option.Triggers)
        {
            if (PlayDispatch.DescribeTriggerLabel(mod, option, trigger) == label)
                return (mod, group, option, trigger);
        }
        return null;
    }

    public static bool TryPlayByLabel(Plugin plugin, string label)
    {
        if (FindByTriggerLabel(plugin, label) is not { } found) return false;
        var (mod, group, option, trigger) = found;

        var collectionId = plugin.PenumbraIpc.TryGetLocalPlayerCollectionId();
        var beforePlay = PlayDispatch.SelectOptionBeforePlay(plugin, mod, group, option, collectionId);
        PlayDispatch.PlayOptionTrigger(plugin, mod, group, option, trigger, collectionId, beforePlay);
        return true;
    }

    /// Like FindByTriggerLabel but by hash, so it survives local renames. A "0" group hash matches
    /// the implicit group.
    private static (PoseModInfo Mod, PoseModGroup Group, PoseModOption Option, PoseTriggerHint Trigger)? FindByHash(
        Plugin plugin, ForceSelectionHashes hashes)
    {
        foreach (var mod in plugin.DiscoveredPoses)
        {
            if (ModDirectoryHash.Compute(mod.ModDirectory) != hashes.ModDirectoryHash) continue;

            foreach (var group in mod.Groups)
            {
                var groupMatches = hashes.GroupNameHash == "0"
                    ? group.IsImplicit
                    : ModDirectoryHash.Compute(group.Name) == hashes.GroupNameHash;
                if (!groupMatches) continue;

                foreach (var option in group.Options)
                {
                    var optionMatches = hashes.OptionNameHash == "0" || ModDirectoryHash.Compute(option.Name) == hashes.OptionNameHash;
                    if (!optionMatches) continue;

                    foreach (var trigger in option.Triggers)
                    {
                        var triggerText = trigger.SlashCommand is { } cmd ? cmd : trigger.PoseIdentifier!.Value.DisplayName;
                        if (ModDirectoryHash.Compute(triggerText) == hashes.TriggerHash)
                            return (mod, group, option, trigger);
                    }
                }
            }
        }
        return null;
    }

    public static bool TryPlayByHash(Plugin plugin, ForceSelectionHashes hashes)
    {
        if (!hashes.HasPenumbraData) return false;
        if (FindByHash(plugin, hashes) is not { } found) return false;
        var (mod, group, option, trigger) = found;

        var collectionId = plugin.PenumbraIpc.TryGetLocalPlayerCollectionId();
        var beforePlay = PlayDispatch.SelectOptionBeforePlay(plugin, mod, group, option, collectionId);
        PlayDispatch.PlayOptionTrigger(plugin, mod, group, option, trigger, collectionId, beforePlay);
        return true;
    }

    /// Trigger buttons for the partner's pick, shown in the pairing panel, covering the pick's whole mod.
    /// Scene mods often split the roles into separate groups ("Bottom Options" and a "Top Toggle"), so in a
    /// mod with few groups, those playing a different trigger than the partner's come first, as this side's
    /// likely half; a pack's groups are separate animations and get no such guess. The
    /// partner's part follows: an option with several triggers already covers both roles, so only it;
    /// otherwise its group, whose sibling options may hold the other role. Every other group of the mod
    /// sits in a collapsed "More from" node so nothing is out of reach when the guess is wrong. False
    /// when the mod isn't found.
    public static bool TryDrawQuickTriggerButtons(Plugin plugin, string label)
    {
        if (FindByTriggerLabel(plugin, label) is not { } found) return false;
        var (mod, pickedGroup, matchedOption, pickedTrigger) = found;
        var collectionId = plugin.PenumbraIpc.TryGetLocalPlayerCollectionId();
        var pickedText = PlayDispatch.TriggerText(pickedTrigger);

        var counterparts = new List<PoseModGroup>();
        var rest = new List<PoseModGroup>();
        foreach (var group in mod.Groups)
        {
            if (group == pickedGroup || !group.Options.Any(o => o.Triggers.Count > 0)) continue;
            var playsOther = group.Options.Any(o => o.Triggers.Any(t => PlayDispatch.TriggerText(t) != pickedText));
            (playsOther ? counterparts : rest).Add(group);
        }

        // Only a mod that's one scene splits its roles across groups; in a pack every group is its own
        // animation and nearly all play something else, so the guess would bury the partner's group.
        if (counterparts.Count + rest.Count > MaxSceneOtherGroups)
        {
            rest.InsertRange(0, counterparts);
            counterparts.Clear();
        }

        ImGui.TextWrapped(mod.ModName);

        foreach (var group in counterparts)
            DrawQuickGroup(plugin, mod, group, group.Options, collectionId, GroupTitle(mod, group));

        var theirTitle = $"{GroupTitle(mod, pickedGroup)} (their pick)";
        if (matchedOption.Triggers.Count > 1)
        {
            DrawQuickGroup(plugin, mod, pickedGroup, [matchedOption], collectionId, theirTitle);
            // The group's other options weren't shown above, so they belong with the rest.
            if (pickedGroup.Options.Any(o => o != matchedOption && o.Triggers.Count > 0))
                rest.Insert(0, pickedGroup);
        }
        else
        {
            DrawQuickGroup(plugin, mod, pickedGroup, pickedGroup.Options, collectionId, theirTitle);
        }

        if (rest.Count > 0 && ImGui.TreeNode($"More from {mod.ModName} ({rest.Count})##PoseKitQuickMore"))
        {
            foreach (var group in rest)
            {
                var options = group == pickedGroup ? pickedGroup.Options.Where(o => o != matchedOption) : group.Options;
                DrawQuickGroup(plugin, mod, group, options, collectionId, GroupTitle(mod, group));
            }
            ImGui.TreePop();
        }
        return true;
    }

    /// Most groups with triggers, besides the partner's, a mod can have and still be read as one scene whose
    /// other groups hold this side's role (a "Bottom" list plus a "Top" toggle, maybe an extra variant).
    private const int MaxSceneOtherGroups = 2;

    /// The implicit (default files) group has no name of its own, so it goes by the mod's.
    private static string GroupTitle(PoseModInfo mod, PoseModGroup group) => group.IsImplicit ? mod.ModName : group.Name;

    /// One group's options with triggers under its name. IDs include the group, since options in
    /// different groups often share a name ("Normal").
    private static void DrawQuickGroup(Plugin plugin, PoseModInfo mod, PoseModGroup group, IEnumerable<PoseModOption> options,
        Guid? collectionId, string title)
    {
        ImGui.TextColored(PoseKitUi.Muted, $"{title}:");
        foreach (var option in options)
        {
            if (option.Triggers.Count == 0) continue;
            ImGui.TextWrapped(option.Name);
            DrawTriggerButtons(plugin, mod, group, option, collectionId, $"PoseKitQuickPlay{group.Name.GetHashCode()}|{option.Name.GetHashCode()}",
                PlayDispatch.SelectOptionBeforePlay(plugin, mod, group, option, collectionId));
        }
    }

}
