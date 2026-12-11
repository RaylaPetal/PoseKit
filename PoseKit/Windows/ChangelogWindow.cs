using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace PoseKit.Windows;

/// <summary>
/// What's new, shown once after an update that ships a new changelog, then not again until the next
/// one. Seen when closed; /posekit changelog reopens it.
/// </summary>
public sealed class ChangelogWindow : Window, IDisposable
{
    /// Bump with each changelog worth showing. The window opens whenever the player's last seen ID differs.
    public const string ChangelogId = "3.4.0.0";

    private static readonly (string Heading, string[] Items)[] Sections =
    [
        ("Stay in step", [
            "Sync with partner matches your partner's animation to yours without restarting either of you. It's in the main window under Together, or /posekit sync partner.",
            "Animations you play together are now matched and kept in step on their own, even when your partner is redrawn. You can turn this off in Settings > Pairing.",
            "It works when both animations are the same length, or one is exactly two, three or more times as long as the other.",
            "Resync still restarts everyone's emotes nearby.",
        ]),
        ("Line up anytime", [
            "Line up puts you on your partner's spot, facing their way, in the pose you're already in. Use the button under Together, or /posekit lineup.",
            "The arrows below it move you by 1 cm or turn you by 1 degree. Hold one to keep going.",
        ]),
        ("Your own keys", [
            "Settings > Keys: pick keys for the library, Line up, Bone Align, Resync and more. None are set until you choose them.",
            "Clear screen (/posekit clear) hides everything PoseKit draws, for pictures. Press it again to bring it back. A new invite or offer brings it back too.",
            "Settings > Server info bar: show whether you're paired. Click it for PoseKit, right-click it for the quick library.",
        ]),
        ("With a partner on an older version", [
            "Sync with partner only changes your own screen, and after Line up one of you may have to press Reset. Both work fully once you've both updated.",
        ]),
    ];

    private readonly Configuration configuration;

    public ChangelogWindow(Configuration configuration) : base("What's new in PoseKit###PoseKitChangelog")
    {
        Flags = ImGuiWindowFlags.NoCollapse;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(380, 300),
            MaximumSize = new Vector2(700, 900),
        };
        Size = new Vector2(460, 520);
        SizeCondition = ImGuiCond.FirstUseEver;

        this.configuration = configuration;
    }

    public void Dispose() { }

    /// Whether this changelog hasn't been seen yet.
    public bool IsUnseen => configuration.LastSeenChangelog != ChangelogId;

    public void MarkSeen()
    {
        if (!IsUnseen) return;
        configuration.LastSeenChangelog = ChangelogId;
        configuration.Save();
    }

    public override void OnClose() => MarkSeen();

    public override void Draw()
    {
        PoseKitUi.PaintWindowBackground();
        using var theme = PoseKitUi.PushTheme();

        var version = typeof(ChangelogWindow).Assembly.GetName().Version;
        PoseKitUi.TextWrappedDisabled($"PoseKit {version}. Reopen this anytime with /posekit changelog.");

        // Two button rows: Join the Discord, then Got it.
        var footer = ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetStyle().ItemSpacing.Y;
        if (ImGui.BeginChild("##PoseKitChangelogScroll", new Vector2(0, -footer), false, ImGuiWindowFlags.None))
        {
            foreach (var (heading, items) in Sections)
            {
                PoseKitUi.SectionHeader(heading);
                foreach (var item in items)
                {
                    ImGui.Bullet();
                    ImGui.SameLine();
                    ImGui.PushTextWrapPos(0);
                    ImGui.TextUnformatted(item);
                    ImGui.PopTextWrapPos();
                }
                ImGui.Spacing();
            }
        }
        ImGui.EndChild();

        if (PoseKitUi.WideButton("Join the Discord##PoseKitChangelogDiscord"))
            Dalamud.Utility.Util.OpenLink(SupportLinks.DiscordUrl);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Updates and help\ndiscord.gg/87eMbV4FU9");
        if (PoseKitUi.WideButton("Got it##PoseKitChangelogClose"))
            IsOpen = false;
    }
}
