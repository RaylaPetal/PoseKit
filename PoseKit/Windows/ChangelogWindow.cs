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
    public const string ChangelogId = "3.3.0.4";

    private static readonly (string Heading, string[] Items)[] Sections =
    [
        ("Share a mod with your partner", [
            "Partner doesn't have the mod? Right-click it in the library or the main window and choose Share with your partner.",
            "They see what you're offering and choose Download or Decline. Nothing downloads until they press Download.",
            "The mod goes straight from your PC to theirs, with no server in between, and is encrypted on the way.",
            "When it arrives, they pick which Penumbra folder it goes in (or type a new one). It installs and is in their PoseKit library right away.",
            "Some home connections can't reach each other directly. Then your partner gets the mod's download link instead.",
        ]),
        ("Share fairly", [
            "Only share mods you're allowed to pass on: no paid, members-only or commissioned mods, and none whose author asks not to reupload them.",
            "PoseKit shows these rules before your first share, and warns you when a mod looks paid. You can always send its link instead.",
        ]),
        ("Safe by design", [
            "Connecting directly shows your partner your IP address, and theirs to you. PoseKit asks once before the first time, and never shows it to anyone else.",
            "Every download is checked before it's installed: anything that isn't a plain mod, holds programs or scripts, or is suspiciously large is refused and deleted.",
        ]),
        ("Download links", [
            "Right-click a mod and open Download link to save where you got it. It's sent with every share.",
            "Without a saved link, PoseKit uses the link in the mod's own info when it has one.",
        ]),
        ("Sitting and dozing", [
            "Fixed the game crashing when playing a doze or sit animation next to a bed or chair (3.3.0.3).",
            "Fixed other players seeing you sunk into the floor after PoseKit sat or laid you down, for example on a raised housing deck.",
            "PoseKit now always sits or lays you exactly where you stand, and everyone sees you there. To use a bed or chair, get on it with /doze, /sit or a click first; PoseKit's animations then play right there.",
            "Getting up from a sit or doze PoseKit started leaves you where you were.",
        ]),
        ("Settings", [
            "Settings > Mod Sharing: stop accepting mod shares, stop PoseKit from opening a router port while a mod transfers, or see the sharing rules again.",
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
