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
    public const string ChangelogId = "3.5.0.35";

    private static readonly (string Heading, string[] Items)[] Sections =
    [
        ("New: playlists", [
            "Under Playlists, New playlist puts animations in an order: each step has an animation for each of you, picked like a mix.",
            "Play starts with the first one. Previous, Again, Next and Stop then stay above the library while it plays.",
            "While paired, your partner is asked to play their role for each animation. Stop ends the playlist, not the pose you are in.",
        ]),
        ("Changed: the tiles", [
            "The tiles and their stick figures have a new look, and the tag now sits beside the emotes under the picture.",
            "A tile no longer draws every variant of an animation on top of each other: one figure for a solo animation, two for a couple.",
        ]),
        ("New: one PoseKit window", [
            "The library is now PoseKit's window. /posekit opens it, and the old main window is gone.",
            "Its top row has Resync, Freecam, Settings and the support and Discord links.",
            "Make the window wide and Pairing, Live Offset, Slappy & Grabby and Together sit in a column on the right. Narrow, they fold above the animations.",
            "Presets has the save form and everything the old Presets page had.",
            "With Slappy & Grabby installed, Bone Align is hidden and no longer aligns by itself after a play. Without it, Bone Align works as before.",
        ]),
        ("New: mixes", [
            "Under Mixes, New mix puts a scene together from two animations: one for each of you, from any of your mods.",
            "Name the two roles, pick a mod and an animation for each, and save. The tile shows both figures.",
            "While paired, Play together asks your partner to play their role, then plays yours. They need the mod their animation is from.",
        ]),
        ("New: the library shows the animations", [
            "The quick library is now a grid of tiles. Each tile draws the animation as stick figures, one colour a person, and they move when you hover.",
            "Click a tile for its play buttons under the grid. Double-click plays it when there is only one way to. Right-click to tag or share.",
            "Ctrl and the mouse wheel resize the tiles. The previews can be turned off in Settings.",
            "Inside a mod, the tiles sit under the mod's own group names, and its sound and effect options moved to a Settings button on its title.",
            "A new 3+ filter lists animations for three or more people. Couple, FxF and MxF now list couples only.",
            "With FxF or MxF picked, what is tagged as something else is folded under \"Doesn't fit\".",
            "Options that only change a sound or an effect are no longer listed as animations.",
            "Favorites is always in the list, and your stars follow a mod you installed again as \"Name (2)\".",
            "The previews are adapted from Plappy, by Luci.",
        ]),
        ("New: animations start the DPS", [
            "When an animation starts with your partner, a small window asks where the DPS goes. One click starts it, and it ends with the pose.",
            "It remembers your pick, so that animation starts it by itself next time. You can also tell it never to ask for an animation.",
            "Under Together, choose \"Plays start it by themselves\" to skip the window when the animation's name says enough, or \"Plays start nothing\" to turn it off.",
            "It works for the library, presets, and poses you type yourself while paired. If Slappy & Grabby refuses, the window shows why.",
        ]),
        ("Body features now come from Slappy & Grabby", [
            "PoseKit no longer has body features of its own (DPS, hands, climax, cum, toys, undress). They kept breaking with Slappy & Grabby's updates, so PoseKit now asks Slappy & Grabby to do them.",
            "With Slappy & Grabby installed, the main window's Together section has a DPS row: pick whose goes into whose spot, pick the spot, and press Start DPS on your partner or your target.",
            "While one runs you can end it, change the speed, stop them all, and use Climax, Cum, Clean up and Push out when Slappy & Grabby offers them.",
            "Your partner has to be your pair in Slappy & Grabby too, and it asks them as it always does. If it says no, its reason is shown in chat.",
            "The main window shows whether Slappy & Grabby was found, next to Penumbra and SimpleHeels.",
        ]),
        ("Up to four together", [
            "A pairing can hold up to four. Any of you invites the next one the usual way; everyone needs this version.",
            "In a group, click a member under Together (or target them, or /posekit with Name) to choose who Line up, Bone Align and a DPS are with.",
            "Picks wait for everyone who isn't playing solo, and playing together puts everyone on the first member's spot.",
        ]),
        ("Pairings that last", [
            "A pairing now lasts until one of you unpairs. It is still there after a logout or a zone change, and picks up when you're near each other again.",
            "Someone who isn't around is shown as away and isn't waited for. You can turn this off in Settings > Pairing.",
            "/posekit unpair leaves a pairing.",
        ]),
        ("Block", [
            "Right-click someone and choose Block in PoseKit, or /posekit block Name@World, to stop them pairing with you. Unblock them in Settings > Pairing.",
        ]),
        ("Bone Align is back", [
            "Bone Align, aligning from memory and the pairing tags it feeds work as they did in 3.4.",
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
