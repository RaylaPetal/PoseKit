using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PoseKit.Slappy;

namespace PoseKit.Windows;

/// <summary>
/// Asks where a Slappy &amp; Grabby DPS goes when an animation with the partner starts and nothing says so. Appears and goes
/// by itself with the bridge's question; one click on a spot starts it.
/// </summary>
public sealed class SlappyWindow : Window
{
    private const float Width = 330f;
    private const int Columns = 3;

    private readonly Plugin plugin;
    private SlappyQuestion? shown;
    private bool receive;
    private bool remember = true;

    public SlappyWindow(Plugin plugin)
        : base("PoseKit: Where?###PoseKitSlappyAsk",
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing)
    {
        this.plugin = plugin;
        IsOpen = true;
        RespectCloseHotkey = false;
        ShowCloseButton = false;
        AllowPinning = false;
        Position = new Vector2(80, 440);
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    public override bool DrawConditions() => plugin.SlappyBridge.Question != null;

    public override void Draw()
    {
        var bridge = plugin.SlappyBridge;
        if (bridge.Question is not { } question) return;
        if (!ReferenceEquals(shown, question)) (shown, receive) = (question, question.Receive);

        using var theme = PoseKitUi.PushTheme();
        ImGui.PushTextWrapPos(Width);
        ImGui.TextUnformatted($"{(question.Play.Option is "" or "Default" ? question.Play.ModName : question.Play.Option)}, with {question.Partner}");
        if (question.Reason.Length > 0)
            ImGui.TextColored(PoseKitUi.Info, $"It didn't start: {question.Reason}");
        ImGui.PopTextWrapPos();

        if (ImGui.RadioButton("Yours into theirs##PoseKitSlappyAskGive", !receive)) receive = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("Theirs into yours##PoseKitSlappyAskTake", receive)) receive = true;
        PoseKitUi.TextWrappedDisabled("Licking or fingering: the mouth or hand is the spot.");

        var width = (Width - ImGui.GetStyle().ItemSpacing.X * (Columns - 1)) / Columns;
        for (var spot = 0; spot < SlappyBridge.Spots.Length; spot++)
        {
            if (spot % Columns != 0) ImGui.SameLine();
            // The name's own suggestion stands out; the rest are as good a click.
            using (ImRaii.PushColor(ImGuiCol.Button, PoseKitUi.AccentMuted, spot == question.Spot))
                if (ImGui.Button($"{SlappyBridge.Spots[spot]}##PoseKitSlappyAsk{spot}", new Vector2(width, 0)))
                    bridge.Answer(spot, receive, remember);
        }

        ImGui.Checkbox("Remember for this animation##PoseKitSlappyAskRemember", ref remember);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Next time it starts by itself. Change it in the PoseKit window, under Slappy & Grabby.");
        if (ImGui.Button("Not now##PoseKitSlappyAskNo"))
            bridge.Dismiss(false);
        ImGui.SameLine();
        if (ImGui.Button("Never for this animation##PoseKitSlappyAskNever"))
            bridge.Dismiss(true);
    }
}
