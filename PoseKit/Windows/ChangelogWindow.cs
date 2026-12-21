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
    public const string ChangelogId = "3.5.0.9";

    private static readonly (string Heading, string[] Items)[] Sections =
    [
        ("Testing builds", [
            "These notes cover the 3.5 testing builds. The body features are new and still being tested, so expect rough edges, and tell us what looks wrong.",
            "Both of you need the same testing build to see each other's side of it.",
        ]),
        ("DPS: bodies that meet", [
            "A DPS lines the two of you up and makes the bodies react: the shaft bends into the spot, holes open, bellies and breasts move, and there are sounds.",
            "It starts by itself when an animation's name states the act. Or start one by hand: the DPS window (/posekit dps, or DPS in the round menu) has whose, where, and Start.",
            "Hands stroke or finger, mouths suck or lick, and with no animation playing the characters kneel, lean and reach by themselves.",
            "New: both hands can go on one shaft (start the other hand while one is on), and the Self row puts your own hand on yourself, alone or paired.",
            "New: between the breasts is now the full thing, with its own settings under Settings > Body > Hands and mouth.",
        ]),
        ("The round menu", [
            "While you're paired a round button shows on your screen. Click it to climax together in a DPS, or to come by yourself outside one. Drag it to move it.",
            "Hold the mouse over it and a ring of buttons opens round it: come alone, aimed cum, milk, Push out, cleaning, the DPS window and the settings. Only what you can use right now is shown.",
            "The ring round the button fills as the climax builds.",
        ]),
        ("Cum, and what to do with it", [
            "Cum lands on skin or the floor and stays until it's cleaned. Aimed cum goes where you click.",
            "Lick clean: click a spot on your partner and your character leans or kneels to it and licks it off.",
            "New: Wipe off does the same with a hand, smearing it round before it's gone.",
            "New: after a shaft comes in your mouth a little shows on your lips, and Swallow and Spit appear in the ring. Swallow clears it; Spit lets it run down your chin.",
            "Clean up wipes you off. Clean everything clears everyone and the floor on your screen.",
        ]),
        ("Squirt, milk and more", [
            "A body with a pussy squirts when it comes. Turn on \"Milk when you come\" for milk, or use Shoot milk in the ring.",
            "Milk yourself and Milk your partner in the ring: hands on the breasts squeezing, rolling, pulling or bouncing them (pick one under Hands and mouth, Milking hands), with milk from each breast a hand is on, until you press it again.",
            "Pee and Aimed pee in the ring: it lands and stays like cum, in light yellow, and washes cum off where it hits. On a mouth it can be swallowed or spat.",
            "A hole that was come in drips, and a belly come in swells. Push out pours it onto the floor.",
            "Settings > Body > Cum and fluids has your colour, amount, and where things come out.",
        ]),
        ("Your body", [
            "Settings > Body > My body: if PoseKit has a spot on you wrong, open it there and click the right place on your own skin.",
            "Lalafells are left out of all body features.",
            "If you also run Slappy & Grabby, PoseKit's body features step aside while it's enabled.",
        ]),
        ("Also since 3.4", [
            "Sync with partner keeps two animations in step, and Line up puts you on your partner's spot in the pose you're in.",
            "Settings > Keys: pick keys for the library, Line up, the climax and more.",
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
