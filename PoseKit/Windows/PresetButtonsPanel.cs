using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Furniture;
using PoseKit.Library;
using PoseKit.Presets;

namespace PoseKit.Windows;

/// <summary>The live-offset editor and the Presets page (save form and library).</summary>
public static class PresetButtonsPanel
{
    private enum AnchorMode { None, Spot, Furniture }

    private enum TypeFilter { All, Solo, Couple }

    /// "None" matches unanchored presets; "Any" is no filter.
    private enum AnchorFilter { Any, None, Spot, Furniture, Partner }

    private static readonly FurnitureScanner furnitureScanner = new();

    private static string newPresetName = "";
    private static AnchorMode anchorMode = AnchorMode.None;
    private static int selectedFurnitureIndex = -1;
    private static bool includePartner;

    private static string presetSearch = "";
    private static TypeFilter typeFilter = TypeFilter.All;
    private static AnchorFilter anchorFilter = AnchorFilter.Any;

    private static bool IsFiltering =>
        presetSearch.Trim().Length > 0 || typeFilter != TypeFilter.All || anchorFilter != AnchorFilter.Any;

    public static void DrawToolbar(Plugin plugin)
    {
        ImGui.AlignTextToFramePadding();
        PoseKitUi.CardTitle("Presets", $"{plugin.PresetManager.Presets.Count} saved");
        ImGui.SameLine();

        var avail = ImGui.GetContentRegionAvail().X;
        var searchWidth = Math.Min(280f, avail);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + avail - searchWidth);
        ImGui.SetNextItemWidth(searchWidth);
        ImGui.InputTextWithHint("##PoseKitPresetSearch", "Search name, pose, anchor, or animation...", ref presetSearch, 128);

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(PoseKitUi.Muted, "Type");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110);
        EnumCombo("##PoseKitPresetTypeFilter", ref typeFilter, TypeFilterOptions);

        ImGui.SameLine(0, 16);
        ImGui.TextColored(PoseKitUi.Muted, "Anchor");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(120);
        EnumCombo("##PoseKitPresetAnchorFilter", ref anchorFilter, AnchorFilterOptions);

        if (IsFiltering)
        {
            ImGui.SameLine(0, 16);
            if (ImGui.SmallButton("Clear##PoseKitClearPresetFilters"))
            {
                presetSearch = "";
                typeFilter = TypeFilter.All;
                anchorFilter = AnchorFilter.Any;
            }
        }

        PoseKitUi.CardTitleRule();
    }

    private static readonly TypeFilter[] TypeFilterOptions = [TypeFilter.All, TypeFilter.Solo, TypeFilter.Couple];

    private static readonly AnchorFilter[] AnchorFilterOptions =
        [AnchorFilter.Any, AnchorFilter.None, AnchorFilter.Spot, AnchorFilter.Furniture, AnchorFilter.Partner];

    private static void EnumCombo<T>(string id, ref T value, T[] options) where T : struct, Enum
    {
        if (!ImGui.BeginCombo(id, value.ToString()))
            return;
        foreach (var option in options)
        {
            if (ImGui.Selectable(option.ToString(), option.Equals(value)))
                value = option;
        }
        ImGui.EndCombo();
    }

    /// Cheapest checks first; the zone name lookup comes last.
    private static bool Matches(NamedPose preset)
    {
        if (typeFilter == TypeFilter.Solo && preset.PartnerHalf != null) return false;
        if (typeFilter == TypeFilter.Couple && preset.PartnerHalf == null) return false;
        if (anchorFilter != AnchorFilter.Any && AnchorKindOf(preset) != anchorFilter) return false;

        var text = presetSearch.Trim();
        if (text.Length == 0) return true;

        bool Has(string? field) => field != null && field.Contains(text, StringComparison.OrdinalIgnoreCase);
        return Has(preset.Name)
               || Has(preset.Pose.DisplayName)
               || Has(preset.Anchor?.Furniture?.FurnitureName)
               || Has(preset.Anchor?.Partner?.Partner.Name)
               || Has(preset.PartnerHalf?.Partner.Name)
               || Has(preset.Penumbra?.ModName)
               || Has(preset.Penumbra?.OptionName)
               || (preset.Anchor?.Spot is { } spot && Has(spot.ZoneName));
    }

    private static AnchorFilter AnchorKindOf(NamedPose preset) =>
        preset.Anchor?.Spot != null ? AnchorFilter.Spot
        : preset.Anchor?.Furniture != null ? AnchorFilter.Furniture
        : preset.Anchor?.Partner != null ? AnchorFilter.Partner
        : AnchorFilter.None;

    public static void DrawOffsets(Plugin plugin)
    {
        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        var currentPose = PoseIdentifier.FromCharacter(localPlayer);
        PoseKitUi.TextWrappedDisabled(currentPose?.DisplayName ?? "Not currently in a pose/emote loop.");

        using (ImRaii.Disabled(currentPose is null))
        {
            var offset = plugin.OffsetEngine.DesiredOffset;
            var changed = false;

            // Fit the drag fields next to the widest label.
            var dragWidth = MathF.Max(60f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize("Forward / Back").X
                                            - ImGui.GetStyle().ItemSpacing.X);
            changed |= PoseKitUi.AxisDragFloat("OffsetX", "Left / Right", ref offset.Position.X, width: dragWidth);
            changed |= PoseKitUi.AxisDragFloat("OffsetY", "Height", ref offset.Position.Y, width: dragWidth);
            changed |= PoseKitUi.AxisDragFloat("OffsetZ", "Forward / Back", ref offset.Position.Z, width: dragWidth);

            if (plugin.OffsetEngine.RotationHookResolved)
            {
                var degrees = offset.Rotation * (180f / MathF.PI);
                if (PoseKitUi.AxisDragFloat("Rotation", "Rotation", ref degrees, 1f, dragWidth))
                {
                    degrees %= 360f;
                    if (degrees < 0) degrees += 360f;
                    offset.Rotation = degrees * (MathF.PI / 180f);
                    changed = true;
                }
            }
            else
            {
                PoseKitUi.TextWrappedDisabled("Rotation offset unavailable — hook didn't resolve this game version.");
            }

            if (changed)
                plugin.PoseTrigger.ApplyManualOffset(offset);
        }

        // Always enabled, as the way out of a stuck offset.
        if (ImGui.Button("Reset##PoseKitOffsetReset"))
            plugin.ResetOffset();

        if (currentPose is { } pose && plugin.LoadedPreset is { } loaded && loaded.Pose == pose)
        {
            ImGui.SameLine();
            if (ImGui.Button("Update preset##PoseKitUpdatePreset"))
            {
                plugin.PresetManager.Update(loaded, plugin.PoseTrigger.GetOffsetForUpdate());
            }
        }

        DrawGizmoToggle(plugin);
    }

    /// Shows or hides the gizmo on the character's root, and picks move or rotate.
    public const string UnlockTooltip = "Lets your character move again. The pose keeps playing until you move.";

    /// Shown only while the pose lock holds the character, in the main window header and the quick library.
    public static void DrawUnlockButton(Plugin plugin, string id)
    {
        if (ImGui.Button($"Unlock##{id}"))
            plugin.UnlockMovement();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(UnlockTooltip);
    }

    public static void DrawGizmoToggle(Plugin plugin)
    {
        var configuration = plugin.Configuration;
        var show = configuration.ShowOffsetGizmo;
        if (ImGui.Checkbox("Gizmo##PoseKitOffsetGizmo", ref show))
        {
            configuration.ShowOffsetGizmo = show;
            configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Drag handles on your character to set the offset instead of using the sliders.");
        if (!show) return;

        var rotationAvailable = plugin.OffsetEngine.RotationHookResolved;
        var mode = rotationAvailable ? configuration.OffsetGizmoMode : OffsetGizmoMode.Move;
        ImGui.SameLine();
        if (ImGui.RadioButton("Move##PoseKitGizmoMove", mode == OffsetGizmoMode.Move) && mode != OffsetGizmoMode.Move)
            SetGizmoMode(configuration, OffsetGizmoMode.Move);
        ImGui.SameLine();
        using (ImRaii.Disabled(!rotationAvailable))
        {
            if (ImGui.RadioButton("Rotate##PoseKitGizmoRotate", mode == OffsetGizmoMode.Rotate) && mode != OffsetGizmoMode.Rotate)
                SetGizmoMode(configuration, OffsetGizmoMode.Rotate);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            var holdKey = configuration.OffsetGizmoRotateKey;
            if (!rotationAvailable)
                ImGui.SetTooltip("Rotation offset unavailable — hook didn't resolve this game version.");
            else if (holdKey != GizmoHoldKey.None)
                ImGui.SetTooltip($"Or hold {OffsetGizmo.HoldKeyName(holdKey)} to rotate while Move is selected.");
        }
    }

    private static readonly float[] QuickTurnDegrees = [-90f, 180f, 90f];

    /// -90 / 180 / +90 turns around the hips, added to the line-up correction (kept out of presets, as before).
    public static void DrawQuickTurns(Plugin plugin)
    {
        var posing = PoseIdentifier.FromCharacter(Plugin.ObjectTable.LocalPlayer) != null;
        var rotationAvailable = plugin.OffsetEngine.RotationHookResolved;
        var why = !rotationAvailable ? "Rotation offset unavailable — hook didn't resolve this game version."
            : !posing ? "Start a pose or emote first."
            : plugin.DpsLineUp.Busy ? "Wait for the line-up to finish."
            : "";

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var buttonWidth = (ImGui.GetContentRegionAvail().X - spacing * (QuickTurnDegrees.Length - 1)) / QuickTurnDegrees.Length;
        using (ImRaii.Disabled(why.Length > 0))
        {
            for (var i = 0; i < QuickTurnDegrees.Length; i++)
            {
                if (i > 0) ImGui.SameLine();
                var degrees = QuickTurnDegrees[i];
                var label = MathF.Abs(degrees) >= 180f ? $"{MathF.Abs(degrees):0}°" : $"{degrees:+0;-0}°";
                if (ImGui.Button($"{label}##PoseKitQuickTurn{i}", new Vector2(buttonWidth, 0)))
                    QuickTurn(plugin, degrees * MathF.PI / 180f);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(why.Length > 0 ? why : $"Turn {MathF.Abs(degrees):0} degrees around your hips.");
            }
        }
        if (!rotationAvailable)
            PoseKitUi.TextWrappedDisabled(why);
    }

    /// Adds a turn to the line-up correction, with the position change that keeps the hips where they are. The offset's
    /// position lives in the drawn facing's frame (see OffsetEngine).
    private static void QuickTurn(Plugin plugin, float turn)
    {
        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        if (localPlayer == null) return;
        var pivot = Bones.HipPoint.TryGet(localPlayer, out var hips) ? hips : localPlayer.Position;
        var facing = localPlayer.Rotation + plugin.OffsetEngine.DesiredOffset.Rotation;
        var arm = pivot - localPlayer.Position;
        var positionChange = Vector3.Transform(arm, Quaternion.Inverse(Quaternion.CreateFromAxisAngle(Vector3.UnitY, facing + turn)))
                             - Vector3.Transform(arm, Quaternion.Inverse(Quaternion.CreateFromAxisAngle(Vector3.UnitY, facing)));
        var previous = plugin.PoseTrigger.LineUpCorrection;
        plugin.PoseTrigger.SetLineUpCorrection(new PoseOffset
        {
            Position = previous.Position + positionChange,
            Rotation = previous.Rotation + turn,
        });
    }

    private static void SetGizmoMode(Configuration configuration, OffsetGizmoMode mode)
    {
        configuration.OffsetGizmoMode = mode;
        configuration.Save();
    }

    public static void DrawPresets(Plugin plugin)
    {
        if (ImGui.CollapsingHeader("Save current offset##PoseKitSaveSection", ImGuiTreeNodeFlags.DefaultOpen))
            DrawSaveForm(plugin);

        ImGui.Spacing();
        DrawLibrary(plugin);
    }

    private static void DrawSaveForm(Plugin plugin)
    {
        var currentPose = PoseIdentifier.FromCharacter(Plugin.ObjectTable.LocalPlayer);
        PoseKitUi.TextWrappedDisabled(currentPose?.DisplayName ?? "Start a pose or animation before saving a preset.");

        if (currentPose is { } pose)
        {
            var localPlayer = Plugin.ObjectTable.LocalPlayer;
            // A couple preset is anchored to the partner, so spot/furniture don't apply.
            var savingCouple = includePartner && plugin.PairingState.Active;
            var effectiveAnchorMode = savingCouple ? AnchorMode.None : anchorMode;
            var nearbyFurniture = effectiveAnchorMode == AnchorMode.Furniture ? furnitureScanner.ScanNearby(localPlayer) : null;

            ImGui.SetNextItemWidth(150);
            ImGui.InputTextWithHint("##PoseKitPresetName", "Preset name", ref newPresetName, 64);
            ImGui.SameLine();

            var furnitureValid = effectiveAnchorMode != AnchorMode.Furniture ||
                                  (nearbyFurniture is { Count: > 0 } && selectedFurnitureIndex >= 0 && selectedFurnitureIndex < nearbyFurniture.Count);
            // A zero offset is fine to save (anchor-only presets).
            var canSave = newPresetName.Trim().Length > 0 && furnitureValid;

            using (ImRaii.Disabled(!canSave))
            {
                if (ImGui.Button("Save as preset##PoseKitSavePreset"))
                {
                    PresetAnchor? anchor = effectiveAnchorMode switch
                    {
                        AnchorMode.Spot when localPlayer != null =>
                            PresetAnchor.FromSpot(LocationAnchor.Capture(localPlayer, Plugin.ClientState.TerritoryType)),
                        AnchorMode.Furniture when localPlayer != null && nearbyFurniture is { } list && selectedFurnitureIndex < list.Count =>
                            PresetAnchor.FromFurniture(FurnitureAnchor.Capture(localPlayer, list[selectedFurnitureIndex])),
                        _ => null,
                    };

                    var name = newPresetName.Trim();
                    if (savingCouple)
                    {
                        // Captured now, at the same moment as this side's offset.
                        if (plugin.PairingState.Peer is { } peer && localPlayer != null &&
                            PartnerAnchor.TryFindLive(peer) is { } partnerCharacter)
                        {
                            anchor = PresetAnchor.FromPartner(PartnerAnchor.Capture(localPlayer, partnerCharacter, peer));
                        }
                        else
                        {
                            Plugin.ChatGui.PrintError("[PoseKit] Couldn't find your partner nearby — saved without positioning " +
                                                      "this preset relative to them.");
                        }

                        // Saves once the partner replies; LoadedPreset is set by the Saved event.
                        plugin.CouplePresetCaptureService.RequestAndSave(name, pose, plugin.PoseTrigger.GetOffsetForNewPreset(),
                            plugin.LastPlayedPenumbraContext, anchor);
                    }
                    else
                    {
                        var saved = plugin.PresetManager.Save(name, pose, plugin.PoseTrigger.GetOffsetForNewPreset(),
                            plugin.LastPlayedPenumbraContext, anchor);
                        plugin.LoadedPreset = saved;
                    }

                    newPresetName = "";
                }
            }

            if (plugin.PairingState.Active)
            {
                ImGui.Checkbox("Include partner##PoseKitIncludePartner", ref includePartner);
                PoseKitUi.TextWrappedDisabled("Captures your partner's current pose/offset/mod too, saved only in your own " +
                                               "library, and remembers where you're standing relative to them. Playing it " +
                                               "later relays their half to them for accept/deny: they stay put, and you're " +
                                               "positioned around them wherever you both are.");
            }

            if (savingCouple)
            {
                var partnerName = plugin.PairingState.Peer?.Name ?? "your partner";
                PoseKitUi.TextWrappedDisabled($"Positioned relative to {partnerName}.");
            }
            else
                DrawAnchorChoice(localPlayer, nearbyFurniture);
        }
    }

    /// Presets grouped by the mod they play from, like the library; emotes and poses without a mod go last.
    /// A new search or filter opens every group once.
    private static void DrawLibrary(Plugin plugin)
    {
        var all = plugin.PresetManager.Presets;
        if (all.Count == 0)
        {
            PoseKitUi.TextWrappedDisabled("No presets saved yet — save your current offset above.");
            return;
        }

        var filtering = IsFiltering;
        var groups = all.Where(Matches)
            .GroupBy(p => PresetDescriptions.ModName(p) ?? "")
            .OrderBy(g => g.Key.Length == 0)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (groups.Count == 0)
        {
            PoseKitUi.TextWrappedDisabled("No presets match your search or filters.");
            return;
        }

        foreach (var group in groups)
        {
            var presets = group.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var title = group.Key.Length > 0 ? group.Key : "Emotes and poses";
            PoseKitUi.OpenOnce($"presetgroup|{group.Key}", filtering ? $"{presetSearch}|{typeFilter}|{anchorFilter}" : null);
            if (!ImGui.CollapsingHeader($"{title}  ({presets.Count})##PoseKitPresetGroup{group.Key}", ImGuiTreeNodeFlags.DefaultOpen))
                continue;

            ImGui.Indent();
            for (var i = 0; i < presets.Count; i++)
            {
                if (i > 0) ImGui.Separator();
                DrawPresetEntry(plugin, presets[i], showMod: false);
            }
            ImGui.Unindent();
            ImGui.Spacing();
        }
    }

    private static void DrawAnchorChoice(IPlayerCharacter? localPlayer, List<NearbyFurniture>? nearbyFurniture)
    {
        var mode = (int)anchorMode;
        ImGui.RadioButton("No anchor##PoseKitAnchorNone", ref mode, (int)AnchorMode.None);
        ImGui.SameLine();
        ImGui.RadioButton("Anchor to current spot##PoseKitAnchorSpot", ref mode, (int)AnchorMode.Spot);
        ImGui.SameLine();
        ImGui.RadioButton("Anchor to furniture##PoseKitAnchorFurniture", ref mode, (int)AnchorMode.Furniture);
        anchorMode = (AnchorMode)mode;

        if (anchorMode == AnchorMode.Spot)
        {
            PoseKitUi.TextWrappedDisabled("Corrects the offset on replay so the character lands back in this exact " +
                                           "world spot and facing, not just the same pose relative to wherever you are then.");
        }
        else if (anchorMode == AnchorMode.Furniture)
        {
            if (nearbyFurniture is { Count: > 0 } unsorted && localPlayer != null)
            {
                // Nearest first.
                var list = unsorted.OrderBy(f => Vector3.Distance(f.Position, localPlayer.Position)).ToList();
                if (selectedFurnitureIndex < 0 || selectedFurnitureIndex >= list.Count) selectedFurnitureIndex = 0;

                string LabelFor(NearbyFurniture f) => $"{f.Name} ({Vector3.Distance(f.Position, localPlayer.Position):0.0}y)";

                ImGui.SetNextItemWidth(220);
                var preview = LabelFor(list[selectedFurnitureIndex]);
                if (ImGui.BeginCombo("##PoseKitFurniturePicker", preview))
                {
                    for (var i = 0; i < list.Count; i++)
                    {
                        var isSelected = i == selectedFurnitureIndex;
                        if (ImGui.Selectable($"{LabelFor(list[i])}##PoseKitFurniture{i}", isSelected))
                            selectedFurnitureIndex = i;
                    }
                    ImGui.EndCombo();
                }
                PoseKitUi.TextWrappedDisabled("Corrects the offset on replay against this furniture item's current " +
                                               "position, so it still lands right even in a differently laid-out room.");
            }
            else
            {
                PoseKitUi.TextWrappedDisabled("No furniture nearby to anchor to.");
                if (furnitureScanner.LastDiagnostic is { } diagnostic)
                    PoseKitUi.TextWrappedDisabled($"Debug: {diagnostic}");
            }
        }
    }

    /// One preset card: name, type and Delete, then where it lands and what it plays. Also used by PairingPanel to show
    /// the partner's pick, where there's no mod heading, so it names the mod too.
    public static void DrawPresetEntry(Plugin plugin, NamedPose namedPose, bool showMod = true)
    {
        var pick = PoseKitUi.GetPickState(plugin, namedPose.Name);
        using (PoseKitUi.PushPickButtonStyle(pick))
        {
            if (ImGui.Button($"{namedPose.Name}##PoseKitPreset{namedPose.GetHashCode()}"))
                PlayDispatch.ClickPreset(plugin, namedPose);
        }
        PoseKitUi.DrawPickBadge(pick);
        DrawEntryTag(PresetDescriptions.Type(namedPose), namedPose.PartnerHalf != null ? PoseKitUi.Info : PoseKitUi.Muted);

        // Right-aligned, unless the row is already too full to leave room for it.
        var deleteLabel = $"Delete##PoseKitDeletePreset{namedPose.GetHashCode()}";
        PoseKitUi.SameLineIfFits(PoseKitUi.ButtonWidth(deleteLabel));
        var deleteX = ImGui.GetWindowContentRegionMax().X - PoseKitUi.ButtonWidth(deleteLabel);
        if (ImGui.GetCursorPosX() < deleteX)
            ImGui.SetCursorPosX(deleteX);
        if (PoseKitUi.DangerButton(deleteLabel))
            plugin.PresetManager.Delete(namedPose);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Delete the \"{namedPose.Name}\" preset");

        // Where it lands, with what that means on hover, then what it plays.
        var anchored = namedPose.Anchor is { IsSet: true };
        ImGui.TextColored(anchored ? PoseKitUi.Accent : PoseKitUi.Muted, PresetDescriptions.Anchor(namedPose));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(PresetDescriptions.AnchorDetail(namedPose));

        var animation = PresetDescriptions.Animation(namedPose);
        if (showMod && PresetDescriptions.ModName(namedPose) is { } mod)
            animation = $"{mod}: {animation}";
        // Its own line: a long name continued after the anchor would wrap from the right edge, a letter per line.
        if (animation is { Length: > 0 })
            PoseKitUi.TextWrappedDisabled(animation);

        var status = pick switch
        {
            PoseKitUi.PickState.Both => "both picked — playing shortly!",
            PoseKitUi.PickState.Own => "queued — waiting on partner",
            PoseKitUi.PickState.Partner => "your partner picked this — pick it too to play together",
            _ => null,
        };
        if (status != null)
            PoseKitUi.TextWrappedDisabled(status);
    }

    /// Wraps to a new line when it wouldn't fit next to the delete button.
    private static void DrawEntryTag(string text, Vector4 color)
    {
        const float deleteReserve = 70f;
        ImGui.SameLine(0, 10);
        if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(text).X + deleteReserve)
            ImGui.NewLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(color, text);
    }
}
