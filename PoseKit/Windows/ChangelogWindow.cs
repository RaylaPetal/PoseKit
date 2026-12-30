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
    public const string ChangelogId = "3.5.0.29";

    private static readonly (string Heading, string[] Items)[] Sections =
    [
        ("PoseKit's own body features are back", [
            "3.5.0.28 tried handing the body features to Slappy & Grabby. This build goes back to PoseKit's own, as in 3.5.0.27: DPS, hands, climax, cum, fluids, toys, undress and the rest.",
            "The Slappy & Grabby DPS row from 3.5.0.28 is not in this build. Your pairings and blocks are kept. If you ran 3.5.0.28, your body settings are back at their defaults: set them again in Settings.",
        ]),
        ("New: up to four together", [
            "A pairing can now hold up to four. Any of you invites the next one the usual way (target and Pair, or /posekit pair Name@World), and they are paired with everyone at once. Everyone in it needs this build or newer.",
            "The Together panel lists who is in it. Leave takes only you out; the others stay paired.",
            "Queue plays wait for everyone who isn't playing solo, and a play together puts you all on the first member's spot. Scenes with three or four roles are offered to each of you.",
            "Most things are with one member at a time: pick them in the DPS row's With, with /posekit with Name, or With in the round menu. A hug, a kiss, a slap or a toy goes to them, and the others see it.",
            "You can have a DPS with more than one member, as long as each uses a different part of you: a hand on one, your mouth on another. The DPS window lists each with its own End, and shows what the others are doing between themselves.",
            "This is new and has had little testing with three or four. Tell us what goes wrong.",
        ]),
        ("New: pairings that last", [
            "A pairing now lasts until one of you unpairs. Log out, change zones or go quiet: it is still there, and picks up again when you're near each other. Someone who isn't around shows as away.",
            "In a group, target a member to pick them: what you do with one partner is then with them. Both are under Settings > Pairing.",
            "Block: right-click someone you're paired with or who invited you and choose Block in PoseKit, or /posekit block Name@World. They can't pair with you again. Settings > Pairing lists who you blocked.",
            "Others now see what your body does, and you see theirs, without turning anything on (Settings > Body > Sharing with others to turn either off). It only reaches players you're synced with.",
        ]),
        ("Hands and clothes", [
            "New: Rest hands on partner (Settings > Body > Hands and mouth; off until you pick a place). During a DPS that isn't a hand DPS, your free hands rest on the other's hips, thighs, butt or breasts. A hand is only laid where your arm really reaches without going through either body; out of reach, your arms stay as they are. Your partner and others near you see it.",
            "Hands that rest on someone (wiping off, licking clean) no longer turn over or twist as the bodies move.",
            "Undress and Get dressed now show a point on each piece, on you and on whoever you're paired with: click one to take it off or put it back. No hand needs placing first.",
        ]),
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
        ("New: without an animation", [
            "Hug and Kiss in the round menu (also /posekit hug and /posekit kiss): both arms round your partner, from in front, the side or behind, and a short kiss where the taller leans down and the shorter goes up on their toes. Stand right by them.",
            "Both of you pucker up for the kiss, and it has a soft sound (Settings > Body > Sounds > Your mouth > Kisses).",
            "Crouch by hand: set a key under Settings > Keys, hold it and roll the mouse wheel to go down a notch at a time, from a squat to your knees to sat on your heels. It carries on from where a DPS has you.",
            "Cum alone with your own hand on yourself now builds up first: the strokes speed up and the body tenses before it comes.",
            "A hand on a soft penis taps it instead of stroking. Settings > Body > Hands and mouth, Tapping, has when and how.",
            "The DPS row has a Speed slider for each hand and mouth in the DPS. Either of you can move it.",
            "Resting hands are shaped to what they lie on, and a stroked shaft stays in the hand while it throbs.",
        ]),
        ("New: faces", [
            "Faces move with what happens: the jaw opens on your own moans, the eyes wander and roll back, and a climax runs through the whole face.",
            "Expression styles: pick a look for when you receive and one for when you give (Settings > Body > Reactions, Facial expressions), each with the tongue out or in.",
            "Drool: a thin strand from your lip or tongue in a DPS that swings, drips and starts again. It's off until you turn it on.",
            "Pick on lip and Pick on tongue: click the exact point on your own face the drool hangs from. It follows your skin as your face moves.",
            "Moans follow the rhythm now: more likely on harder and faster thrusts, one on each wave of a climax, and two voices no longer start at the same instant.",
        ]),
        ("New: your own toys (18+)", [
            "If you have toys that work with Intiface Central, they can follow your character in a DPS: a level from how deep it is, a buzz on each impact, and strokers follow the stroke. Settings > Body > Toys. It's off until you turn it on.",
            "Stop all toys in the settings, /posekit toys stop or a key stops everything at once. Nothing about your toys is sent to your partner or anyone else.",
        ]),
        ("New: animation speed", [
            "The DPS row has an Animation speed slider, 0 to 400%. It speeds up or slows down the animation for both of you, and either of you can move it. Also /posekit speed 150.",
            "A climax builds from the speed you're at, and the speed goes back to 100% when the DPS ends.",
        ]),
        ("New: limp limbs", [
            "Pick parts of your body to hang loose: head, torso, hips, arms, hands, fingers, legs, feet, tail, penis. Each has its own strength, and arms, hands, fingers, legs and feet can be one side only.",
            "Seven styles, from Floaty to Ragdoll. Turn it on under Settings > Body > Limp limbs, with /posekit limp or a key. Your partner sees it.",
            "NPCs too: the NPCs near your camera, and the actors of a cutscene, hang the same parts. Only on your screen.",
        ]),
        ("New: slaps", [
            "Slap in the round menu (also /posekit slap, or a key): rings show on you and your partner. Click one to slap it: left click for the left hand, right click for the right, Shift for both sides.",
            "The part wobbles and settles, the hand swings in, and it has a sound. Your partner sees and hears it. Settings > Body > Hands and mouth > Slaps, where you can also turn off being slapped.",
        ]),
        ("New: grab, undress, hair", [
            "With Slap on, a quick click still slaps. Hold and drag a ring instead to grab that part and pull it about; hold on bare skin to rest a hand there. Shift takes both sides, Ctrl as you let go keeps the hand where it is.",
            "/posekit undress (or a key) takes off what's worn where your hand was placed last: headwear, top, gloves, legwear or shoes. On yourself at once; your partner is asked first. /posekit redress puts it back. Needs Glamourer.",
            "Hair now falls the way it would hang when a kiss, a blowjob or a lean tips a head, instead of sticking out with it. Settings > Body > Reactions.",
        ]),
        ("New: companions and GPose", [
            "Companions (the DPS window's button, or /posekit companions): up to six characters of your own beside you, on your screen only. Nobody else sees them and nothing about them is sent.",
            "Pick one under With in the DPS row and everything you do with a partner works with it: a DPS, hands, mouth, kiss, hug, climax, cum. No pairing needed.",
            "Place, turn, lay down and crouch each one, say what it has between its legs, put it into the animation you're playing, or start a scene between two of them.",
            "A companion is a copy of you, or wears a look from an MCDF file you pick (needs Penumbra and Glamourer). Only open files from people you trust.",
            "GPose: what was running goes on with the copies there, and you can pose a DPS between the actors in the scene. PoseKit's windows now stay in GPose (Settings > Body > Companions and GPose).",
        ]),
        ("New: Toybox", [
            "Toybox in the round menu and the DPS row (also /posekit toybox): take a dildo, a double, a tentacle, a flared one, a sleeve or a wand in either hand. Pick its colour, length and thickness.",
            "Put the hand where you want it with the sliders, then turn Motion on: the toy goes in and out of the nearest spot, yours or your partner's, at your speed, depth and pattern. The sleeve goes up and down a shaft.",
            "The toy sags and swings in the hand and curves into the spot. The one it's in reacts as to a shaft. The wand buzzes on whatever its head is held to.",
            "Don't want a partner's toys on you? Untick \"My partner's toys may go on me\" in the Toybox.",
        ]),
        ("New: toy remote", [
            "Toy remote in the round menu and the DPS row (also /posekit remote): pick the toys you wear under My toys, a vibrator, a butt plug, a penis ring or nipple clamps.",
            "Your partner can then ask for their remote. You're asked first, and either of you can stop it at any time. Patterns, speed, a level per toy, and a button to hold for full.",
            "The wearer's body trembles, they moan, and a hand goes to the strongest toy. This is in game only: it does not drive a real toy.",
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
        ("New: seen by others", [
            "Until now only you and your partner saw the body features. Settings > Body > Sharing with others has two switches, both off: let others see what you do, and show what others do.",
            "It travels through SimpleHeels and your sync service, so it reaches players you're synced with who also run PoseKit. A pair is shown only when both of them share.",
            "A shared player is drawn with their own body settings: a DPS with its hands, mouth and breasts, reactions, faces and sounds, the climax and its build-up, cum and fluids, pee, swallow and spit, lick clean and wipe off, kisses, hugs, slaps and grabs, milking, limp limbs, held toys and the toy remote.",
            "Where someone stands is what your sync shows you. \"Send my offsets through SimpleHeels\" in the same section lets others see a lined-up pair lined up.",
            "Never shared: undressing, real toys, companions. Watching is one-way: nothing you do reaches the people you watch.",
        ]),
        ("New: cum over time", [
            "Cum washes off in water: swim, dive, or get into a placed bathtub, shower stand or open-air bath, and it rinses off in about fifteen seconds. It works for anyone with cum on them on your screen.",
            "Cum drips: now and then it runs further down the body, the way you're posed, and drops off where the skin ends. It thins as it goes and stops by itself.",
            "Optional: it can wash off in the rain outdoors, and dry off by itself after a while. Clean up still works whenever you like.",
            "All of it is under Settings > Body > Cum and fluids > Over time.",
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
