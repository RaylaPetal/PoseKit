using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace PoseKit.Windows;

/// <summary>What brings the player and the partner together outside a play: matching the loops, lining up and nudging.</summary>
public static class TogetherPanel
{
    /// <param name="withSlappy">False where the Slappy & Grabby section has a place of its own.</param>
    public static void Draw(Plugin plugin, bool withSlappy = true)
    {
        // In a group: who the rest of this panel is with.
        PairingPanel.DrawMembers(plugin);
        DrawLoopSync(plugin);
        DrawLineUp(plugin);
        DrawNudges(plugin);
        if (withSlappy) SlappyPanel.Draw(plugin);
    }

    private static void DrawLineUp(Plugin plugin)
    {
        var unavailable = LalafellReason(plugin, LineUpService.LalafellMessage);
        using (ImRaii.Disabled(unavailable != null))
        {
            if (PoseKitUi.WideButton("Line up##PoseKitLineUp"))
                plugin.LineUp.Press();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(unavailable ??
                             "Draws you on your partner's spot, facing their way, without restarting your pose. Unpaired, it uses\n" +
                             "the player you target. Plays from the library already do this.\n" +
                             "Replaces your current offset. Only you move: if your partner was lined up with you, they go back to\n" +
                             "their own spot. With a partner on an older PoseKit, one of you may have to press Reset.");
    }

    private static readonly (NudgeDirection Direction, FontAwesomeIcon? Icon, string Text, string Tooltip)[] Nudges =
    [
        (NudgeDirection.TurnLeft, FontAwesomeIcon.Undo, "", "Turn left 1 degree"),
        (NudgeDirection.Forward, FontAwesomeIcon.ArrowUp, "", "Forward 1 cm"),
        (NudgeDirection.TurnRight, FontAwesomeIcon.Redo, "", "Turn right 1 degree"),
        (NudgeDirection.Up, null, "Up", "Up 1 cm"),
        (NudgeDirection.Left, FontAwesomeIcon.ArrowLeft, "", "Left 1 cm"),
        (NudgeDirection.Back, FontAwesomeIcon.ArrowDown, "", "Back 1 cm"),
        (NudgeDirection.Right, FontAwesomeIcon.ArrowRight, "", "Right 1 cm"),
        (NudgeDirection.Down, null, "Down", "Down 1 cm"),
    ];

    private const int NudgeColumns = 4;

    // The button being held, when it went down and how many of its steps were made.
    private static NudgeDirection? held;
    private static long heldSince;
    private static int stepsMade;

    /// Enabled like the live-offset sliders: while in a pose or emote.
    private static void DrawNudges(Plugin plugin)
    {
        var posing = PoseIdentifier.FromCharacter(Plugin.ObjectTable.LocalPlayer) != null;
        var width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X * (NudgeColumns - 1)) / NudgeColumns;
        for (var i = 0; i < Nudges.Length; i++)
        {
            var (direction, icon, text, tooltip) = Nudges[i];
            if (i % NudgeColumns != 0) ImGui.SameLine();
            var turns = direction is NudgeDirection.TurnLeft or NudgeDirection.TurnRight;
            var rotationMissing = turns && !plugin.OffsetEngine.RotationHookResolved;
            using (ImRaii.Disabled(!posing || rotationMissing))
            using (icon != null ? Plugin.PluginInterface.UiBuilder.IconFontHandle.Push() : null)
                ImGui.Button($"{icon?.ToIconString() ?? text}##PoseKitNudge{direction}", new Vector2(width, 0));

            if (ImGui.IsItemActivated())
                (held, heldSince, stepsMade) = (direction, System.Environment.TickCount64, 0);
            if (held == direction && ImGui.IsItemActive())
            {
                var steps = OffsetNudge.StepsAfter(System.Environment.TickCount64 - heldSince);
                plugin.LineUp.Nudge(direction, steps - stepsMade);
                stepsMade = steps;
            }
            else if (held == direction)
            {
                held = null;
                plugin.LineUp.FinishNudge();
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(rotationMissing ? "Rotation offset unavailable: the hook didn't resolve this game version."
                    : !posing ? "Start a pose or emote first."
                    : $"{tooltip}, the way you're drawn facing. Hold to repeat.");
        }
    }

    /// Null when the couple tools can be offered, otherwise why not. Having no partner isn't a reason: the press says so.
    private static string? LalafellReason(Plugin plugin, string message)
    {
        if (Plugin.ObjectTable.LocalPlayer is not { } localPlayer) return null;
        if (Lalafells.Is(localPlayer)) return message;
        return plugin.BoneAlign.FindPartner(localPlayer) is { } partner && Lalafells.Is(partner) ? message : null;
    }

    private static void DrawLoopSync(Plugin plugin)
    {
        var sync = plugin.LoopSync;
        var unavailable = LalafellReason(plugin, Sync.PartnerLoopSync.LalafellMessage);
        const string stopLabel = "Stop##PoseKitLoopSyncStop";
        var active = sync.IsKeeping || sync.IsWaiting;
        var width = ImGui.GetContentRegionAvail().X -
                    (active ? PoseKitUi.ButtonWidth(stopLabel) + ImGui.GetStyle().ItemSpacing.X : 0f);

        using (ImRaii.Disabled(unavailable != null))
        {
            if (ImGui.Button("Sync with partner##PoseKitLoopSync", new Vector2(width, 0)))
                sync.Press();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(unavailable ??
                             "Moves only your partner's animation to the same point as yours, on your screen. Nothing restarts,\n" +
                             "and it stays matched when they're redrawn. Their PoseKit does the same on their screen.\n" +
                             "Unpaired, it uses the player you target. Works when the loops are equally long, or one fits\n" +
                             "into the other a whole number of times.\n" +
                             "Resync is different: it restarts everyone's emote nearby, yours included.");

        if (!active) return;
        ImGui.SameLine();
        if (ImGui.Button(stopLabel))
            sync.Stop();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Stop keeping the animations in step. They carry on from where they are.");
        PoseKitUi.StatusDot(sync.IsKeeping ? PoseKitUi.Good : PoseKitUi.Muted,
            sync.IsKeeping ? "Kept in step with yours" : "Waiting for both loops...");
    }
}
