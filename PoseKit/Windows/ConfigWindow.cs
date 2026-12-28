using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;

namespace PoseKit.Windows;

public class ConfigWindow : Window, IDisposable
{
    private readonly Plugin plugin;
    private readonly Configuration configuration;

    /// Every installed mod, cached since building it costs one IPC call per mod.
    private List<(string Directory, string Name, string? SortPath, bool Enabled)>? allModsCache;
    private List<string>? availableFoldersCache;
    private string modSearch = "";

    /// Why the last key wasn't accepted.
    private string? keyNotice;

    public ConfigWindow(Plugin plugin) : base($"PoseKit Settings v{Plugin.Version}###PoseKitConfig")
    {
        Flags = ImGuiWindowFlags.NoCollapse;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(400, 250),
            MaximumSize = new Vector2(900, 900),
        };
        Size = new Vector2(450, 450);
        SizeCondition = ImGuiCond.FirstUseEver;

        this.plugin = plugin;
        configuration = plugin.Configuration;
    }

    public void Dispose() { }

    private void DrawKeys()
    {
        PoseKitUi.SectionHeader("Keys");
        PoseKitUi.TextWrappedDisabled("Each does what its button or command does, once per press, and nothing while you type. " +
                                       "The game still gets the key too, so pick one it doesn't use.");
        var actions = plugin.QuickActions.All;
        var labelWidth = actions.Max(a => ImGui.CalcTextSize(a.Name).X) + ImGui.GetStyle().ItemSpacing.X * 2;
        foreach (var action in actions)
        {
            var rowStart = ImGui.GetCursorPosX();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(action.Name);
            ImGui.SameLine(rowStart + labelWidth);
            if (DrawCombo(action.Id, configuration.QuickKeys.GetValueOrDefault(action.Id) ?? new Input.KeyCombo()) is not { } combo)
                continue;

            if (Input.KeyWatcher.UsedBy(configuration.QuickKeys, action.Id, combo) is { } other)
            {
                keyNotice = $"{actions.FirstOrDefault(a => a.Id == other)?.Name ?? other} already uses that. Pick another for {action.Name}.";
                continue;
            }
            keyNotice = null;
            if (combo == new Input.KeyCombo()) configuration.QuickKeys.Remove(action.Id);
            else configuration.QuickKeys[action.Id] = combo;
            configuration.Save();
        }
        if (keyNotice != null)
            ImGui.TextColored(PoseKitUi.Bad, keyNotice);
        PoseKitUi.TextWrappedDisabled("Clear screen (/posekit clear) hides everything PoseKit draws until you press it again. Your pose " +
                                       "and pairing carry on, and a new invite or offer brings it back.");
    }

    /// The modifiers and the key of one action. The new combination when it changed, otherwise null.
    private static Input.KeyCombo? DrawCombo(string id, Input.KeyCombo combo)
    {
        using var scope = ImRaii.PushId(id);
        var (ctrl, shift, alt, key) = (combo.Ctrl, combo.Shift, combo.Alt, combo.Key);
        var changed = ImGui.Checkbox("Ctrl", ref ctrl);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Shift", ref shift);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Alt", ref alt);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##key", key == 0 ? "None" : ((VirtualKey)key).GetFancyName()))
        {
            if (ImGui.Selectable("None", key == 0)) (key, changed) = (0, true);
            foreach (var valid in Plugin.KeyState.GetValidVirtualKeys())
            {
                if (valid is VirtualKey.NO_KEY or VirtualKey.CONTROL or VirtualKey.SHIFT or VirtualKey.MENU) continue;
                if (ImGui.Selectable($"{valid.GetFancyName()}##{(int)valid}", (int)valid == combo.Key)) (key, changed) = ((int)valid, true);
            }
            ImGui.EndCombo();
        }
        return changed ? new Input.KeyCombo { Key = key, Ctrl = ctrl, Shift = shift, Alt = alt } : null;
    }

    /// Penumbra may not be ready right after login, so rebuild the cache on every open.
    public override void OnOpen() => InvalidateModCache();

    /// Rebuilds the mod list on the next draw, e.g. after Penumbra deleted or moved a mod.
    public void InvalidateModCache()
    {
        allModsCache = null;
        availableFoldersCache = null;
    }

    public override void Draw()
    {
        PoseKitUi.PaintWindowBackground();
        using var theme = PoseKitUi.PushTheme();

        if (ImGui.BeginChild("##PoseKitSettingsScroll", Vector2.Zero, false, ImGuiWindowFlags.None))
        {
            PoseKitUi.DrawDependencyStatus(plugin);

            PoseKitUi.SectionHeader("Sync");
            var heelsLoaded = plugin.SimpleHeelsBridge.IsLoaded;
            var bridgeToHeels = configuration.BridgeOffsetToSimpleHeels;
            using (ImRaii.Disabled(!heelsLoaded))
            {
                if (ImGui.Checkbox("Bridge offset to SimpleHeels", ref bridgeToHeels))
                {
                    configuration.BridgeOffsetToSimpleHeels = bridgeToHeels;
                    configuration.Save();
                }
            }
            PoseKitUi.TextWrappedDisabled(heelsLoaded
                ? "SimpleHeels detected."
                : "SimpleHeels not detected — install and enable it to sync your pose offset to nearby players.");

            PoseKitUi.SectionHeader("Gizmo");
            var holdKey = configuration.OffsetGizmoRotateKey;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 7f);
            if (ImGui.BeginCombo("Rotate hold key##PoseKitGizmoHoldKey", OffsetGizmo.HoldKeyName(holdKey)))
            {
                foreach (var key in new[] { GizmoHoldKey.Shift, GizmoHoldKey.Ctrl, GizmoHoldKey.Alt, GizmoHoldKey.None })
                {
                    if (ImGui.Selectable(OffsetGizmo.HoldKeyName(key), key == holdKey) && key != holdKey)
                    {
                        configuration.OffsetGizmoRotateKey = key;
                        configuration.Save();
                    }
                }
                ImGui.EndCombo();
            }
            PoseKitUi.TextWrappedDisabled("While held, the gizmo rotates instead of moving. Move/Rotate still picks " +
                                           "what it does otherwise. None turns this off.");

            DrawKeys();

            PoseKitUi.SectionHeader("Server info bar");
            var showInfoBar = configuration.ShowInfoBar;
            if (ImGui.Checkbox("Show PoseKit in the server info bar", ref showInfoBar))
            {
                configuration.ShowInfoBar = showInfoBar;
                configuration.Save();
            }
            PoseKitUi.TextWrappedDisabled("Says whether you're paired; your partner's name is only in its tooltip. Click it for " +
                                           "PoseKit, right-click it for the quick library.");

            PoseKitUi.SectionHeader("Pairing");
            var syncTransport = configuration.SyncTransport;
            if (ImGui.Checkbox("Send through sync instead of tells", ref syncTransport))
            {
                configuration.SyncTransport = syncTransport;
                configuration.Save();
                plugin.SyncOutbox.SettingChanged();
            }
            PoseKitUi.TextWrappedDisabled(plugin.SimpleHeelsTags.IsAvailable
                ? "A partner standing near you who is synced with you (any sync) gets pairing messages through a " +
                  "SimpleHeels tag: no tells, no chat. Anyone synced with you can read what's in it. Everyone else gets hidden tells."
                : "Needs SimpleHeels. Without it, pairing messages go as hidden tells.");

            var keep = configuration.KeepPairings;
            if (ImGui.Checkbox("Stay paired until one of you unpairs", ref keep))
            {
                configuration.KeepPairings = keep;
                configuration.Save();
                plugin.PairingKeeper.SettingChanged();
            }
            PoseKitUi.TextWrappedDisabled("A pairing is kept when you log out, change zones or go quiet, and picks up again when you're near each other. " +
                                           "Someone who isn't around is shown as away and isn't waited for. Off: a pairing ends with the session, or after two quiet hours.");

            var byTarget = configuration.PickByTarget;
            if (ImGui.Checkbox("In a group, targeting a member picks them", ref byTarget))
            {
                configuration.PickByTarget = byTarget;
                configuration.Save();
            }
            PoseKitUi.TextWrappedDisabled("What you do with one partner (a DPS, a hug, a kiss, a slap) is then with whoever of your group you target.");

            if (configuration.BlockedPlayers.Count > 0)
            {
                ImGui.TextUnformatted("Blocked");
                string? unblock = null;
                foreach (var blocked in configuration.BlockedPlayers)
                {
                    if (ImGui.SmallButton($"Unblock##PoseKitUnblock{blocked}")) unblock = blocked;
                    ImGui.SameLine();
                    ImGui.TextUnformatted(blocked);
                }
                if (unblock != null) plugin.PairingKeeper.Unblock(unblock);
            }
            else PoseKitUi.TextWrappedDisabled("Nobody is blocked. Right-click someone you're paired with, or who invited you, and choose Block in PoseKit; or /posekit block Name@World.");

            var syncLoops = configuration.SyncLoopsAfterPlay;
            if (ImGui.Checkbox("Keep animations in step after playing together", ref syncLoops))
            {
                configuration.SyncLoopsAfterPlay = syncLoops;
                configuration.Save();
            }
            PoseKitUi.TextWrappedDisabled("Once you're both in a looping animation PoseKit played, your partner's is matched to " +
                                           "yours on your screen and kept that way. Nothing restarts.");

            var alertSound = configuration.PairingAlertSound;
            if (ImGui.Checkbox("Alert sound for partner activity", ref alertSound))
            {
                configuration.PairingAlertSound = alertSound;
                configuration.Save();
            }
            using (ImRaii.Disabled(!alertSound))
            {
                var soundId = configuration.PairingAlertSoundId;
                ImGui.SetNextItemWidth(160f);
                if (ImGui.SliderInt("Sound##PoseKitAlertSound", ref soundId, 1, 16, "<se.%d>"))
                {
                    configuration.PairingAlertSoundId = soundId;
                    configuration.Save();
                }
                ImGui.SameLine();
                if (ImGui.Button("Test##PoseKitAlertSoundTest"))
                    plugin.PairingAlerts.Play(configuration.PairingAlertSoundId);
            }
            PoseKitUi.TextWrappedDisabled("Plays when someone invites you, accepts your invite, picks an animation, " +
                                           "offers you a role or a mod, or ends the pairing. Uses the game's chat sounds and volume.");

            PoseKitUi.SectionHeader("Mod Sharing");
            var acceptShares = configuration.AcceptModShares;
            if (ImGui.Checkbox("Accept mod shares from my partner", ref acceptShares))
            {
                configuration.AcceptModShares = acceptShares;
                configuration.Save();
            }
            PoseKitUi.TextWrappedDisabled("Your partner can offer you a mod you don't have; nothing downloads until you press " +
                                           "Download. Off: offers are ignored and your partner is told you aren't accepting them.");

            var openRouterPort = configuration.OpenRouterPort;
            if (ImGui.Checkbox("Open a router port automatically (UPnP)", ref openRouterPort))
            {
                configuration.OpenRouterPort = openRouterPort;
                configuration.Save();
            }
            PoseKitUi.TextWrappedDisabled("While a mod transfers, asks your router to open one port for it (closed again " +
                                           "afterwards, 10 minutes at most). Helps more partners connect directly.");

            if (configuration.AcceptedDirectConnectNotice)
            {
                if (ImGui.SmallButton("Ask again before connecting directly##PoseKitShareNoticeReset"))
                {
                    configuration.AcceptedDirectConnectNotice = false;
                    configuration.Save();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("You agreed that a direct connection shows your partner your IP address. This asks again next time.");
            }

            if (configuration.AcceptedShareTerms)
            {
                if (ImGui.SmallButton("Show the sharing rules again##PoseKitShareTermsReset"))
                {
                    configuration.AcceptedShareTerms = false;
                    configuration.Save();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("You agreed to share only mods you're allowed to pass on (no paid, private or no-reupload mods).\n" +
                                     "This shows the rules again before your next share.");
            }

            DrawBody();

            PoseKitUi.SectionHeader("Quick Library");
            var neverShowChip = configuration.NeverShowLibraryChip;
            if (ImGui.Checkbox("Never show library chip", ref neverShowChip))
            {
                configuration.NeverShowLibraryChip = neverShowChip;
                configuration.Save();
            }
            using (ImRaii.Disabled(neverShowChip))
            {
                var showChip = configuration.ShowLibraryChip;
                if (ImGui.Checkbox("Show library chip when solo", ref showChip))
                {
                    configuration.ShowLibraryChip = showChip;
                    configuration.Save();
                }
            }
            PoseKitUi.TextWrappedDisabled("A small on-screen button that opens the quick library. Unless it's set " +
                                           "to never show, it's always shown while paired. /posekit lib toggles the " +
                                           "library either way.");
            var openWhenSeated = configuration.OpenLibraryWhenSeated;
            if (ImGui.Checkbox("Open library when seated or lying down", ref openWhenSeated))
            {
                configuration.OpenLibraryWhenSeated = openWhenSeated;
                configuration.Save();
            }
            PoseKitUi.TextWrappedDisabled("Opens the library each time you sit or lie down. Closing it keeps it " +
                                           "closed until you sit or lie down again.");
            var lockMovement = configuration.LockMovementWhilePosing;
            if (ImGui.Checkbox("Lock movement while posing", ref lockMovement))
            {
                configuration.LockMovementWhilePosing = lockMovement;
                configuration.Save();
            }
            PoseKitUi.TextWrappedDisabled("While a pose PoseKit played is going, movement keys don't move you, so " +
                                           "the pose can't end by accident. Unlock in PoseKit or with /posekit unlock.");
            PoseKitUi.SectionHeader("Penumbra Mods to Scan for Poses");
            PoseKitUi.TextWrappedDisabled("Disabled mods are listed too — PoseKit enables one temporarily when you play a pose from it.");

            if (allModsCache == null)
                RefreshAllMods();

            var folderFilter = configuration.PenumbraFolderFilter;
            PoseKitUi.DrawFolderFilterCombo("Sort folder##PoseKitFolderFilter", configuration, availableFoldersCache);
            PoseKitUi.TextWrappedDisabled("Filters by Penumbra's own mod-organization folder (Mods tab), not the disk folder.");

            if (ImGui.Button("Refresh mods##PoseKitRefreshMods"))
                RefreshAllMods();

            if (allModsCache == null)
            {
                ImGui.TextDisabled("Penumbra not found.");
            }
            else
            {
                var filteredMods = allModsCache
                    .Where(mod => MatchesFolderFilter(mod.SortPath, folderFilter))
                    .ToList();

                ImGui.SameLine();
                var selectedCount = filteredMods.Count(mod => configuration.SelectedPenumbraMods.Contains(mod.Directory));
                ImGui.TextColored(PoseKitUi.Accent,
                    $"{selectedCount} selected / {filteredMods.Count} found");

                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##PoseKitModSearch", "Search mods...", ref modSearch, 128);

                var visibleMods = filteredMods
                    .Where(mod => MatchesModSearch(mod, modSearch))
                    .OrderByDescending(mod => configuration.SelectedPenumbraMods.Contains(mod.Directory))
                    .ThenBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var changed = false;
                if (ImGui.SmallButton("Select visible##PoseKitSelectVisibleMods"))
                    foreach (var mod in visibleMods)
                        changed |= configuration.SelectedPenumbraMods.Add(mod.Directory);

                ImGui.SameLine();
                if (ImGui.SmallButton("Clear visible##PoseKitClearVisibleMods"))
                    foreach (var mod in visibleMods)
                        changed |= configuration.SelectedPenumbraMods.Remove(mod.Directory);

                ImGui.SameLine();
                ImGui.TextDisabled($"{visibleMods.Count} shown");

                if (ImGui.BeginChild("##PoseKitModPicker", new Vector2(0, 210), true, ImGuiWindowFlags.None))
                {
                    foreach (var (modDirectory, modName, _, modEnabled) in visibleMods)
                    {
                        var isSelected = configuration.SelectedPenumbraMods.Contains(modDirectory);
                        if (ImGui.Checkbox($"{modName}##PoseKitModPick{modDirectory.GetHashCode()}", ref isSelected))
                        {
                            if (isSelected) configuration.SelectedPenumbraMods.Add(modDirectory);
                            else configuration.SelectedPenumbraMods.Remove(modDirectory);
                            changed = true;
                        }

                        if (!modEnabled)
                        {
                            ImGui.SameLine();
                            ImGui.TextDisabled("(disabled in Penumbra)");
                        }

                        if (!string.Equals(modName, modDirectory, StringComparison.OrdinalIgnoreCase))
                        {
                            ImGui.Indent();
                            ImGui.TextDisabled(modDirectory);
                            ImGui.Unindent();
                        }
                    }
                }
                ImGui.EndChild();

                changed |= DrawMissingMods();

                if (changed)
                {
                    configuration.Save();
                    plugin.RefreshPenumbraPoses();
                }
            }

            PoseKitUi.SectionHeader("Support");
            ImGui.TextUnformatted("Discord: raylapetal");
            ImGui.SameLine();
            if (ImGui.SmallButton("Copy##PoseKitCopyDiscord"))
                ImGui.SetClipboardText("raylapetal");

            if (ImGui.Button("Report an issue on GitHub##PoseKitGitHubIssues"))
                Util.OpenLink("https://github.com/RaylaPetal/PoseKit/issues");
            PoseKitUi.TextWrappedDisabled("Questions and bug reports are welcome.");
#if DEBUG
            DrawTagProbe();
            BodyTestsPanel.Draw(plugin);
#endif
        }
        ImGui.EndChild();
    }

    /// The body features' settings in PoseKit's own sections (own-interface): DPS, My body, On screen, Hands and mouth,
    /// Reactions, Cum and fluids, Sounds. The values and their ranges are Slappy &amp; Grabby's.
    private void DrawBody()
    {
        PoseKitUi.SectionHeader("Body");
        PoseKitUi.TextWrappedDisabled("Your partner sees these as you set them. Lalafells are left out.");
        var changed = false;
        var width = 150 * ImGuiHelpers.GlobalScale;

        if (ImGui.CollapsingHeader("DPS##PoseKitBodyDps"))
        {
            var dpsOn = configuration.DpsOn;
            if (ImGui.Checkbox("Bodies meet while paired (DPS)##PoseKitDpsOn", ref dpsOn)) { configuration.DpsOn = dpsOn; changed = true; }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("While paired, a play whose name states the act (vaginal, anal, blowjob, titjob, handjob,\n" +
                                 "licking, fingering, rimming) starts one, and the DPS window starts one by hand. Off: neither, and a\n" +
                                 "partner's DPS isn't joined.");
            using (ImRaii.Disabled(!dpsOn))
            {
                if (ImGui.Button("Open the DPS window##PoseKitBodyDpsOpen")) plugin.ToggleDps();
            }
        }

        if (ImGui.CollapsingHeader("My body##PoseKitBodyMine"))
        {
            ImGui.TextColored(PoseKitUi.Accent, "Penis");
            using (ImRaii.Disabled(!configuration.DpsOn))
            {
                var knot = configuration.DpsKnot;
                if (ImGui.Checkbox("Knot##PoseKitDpsKnot", ref knot)) { configuration.DpsKnot = knot; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your penis has a knot near its base that holds inside once pushed in.");
                if (knot)
                {
                    ImGui.SetNextItemWidth(width);
                    var at = configuration.DpsKnotAt;
                    if (ImGui.SliderFloat("Knot from the base##PoseKitDpsKnotAt", ref at, 0f, 40f, "%.1f cm")) { configuration.DpsKnotAt = at; changed = true; }
                    ImGui.SetNextItemWidth(width);
                    var give = configuration.DpsKnotGive;
                    if (ImGui.SliderFloat("Knot size##PoseKitDpsKnotGive", ref give, 0.5f, 10f, "%.1f cm")) { configuration.DpsKnotGive = give; changed = true; }
                }
            }
            var rests = configuration.PenisRests;
            if (ImGui.Checkbox("Softens when left alone##PoseKitPenisRests", ref rests)) { configuration.PenisRests = rests; changed = true; }
            if (rests)
            {
                ImGui.SetNextItemWidth(width);
                var stays = configuration.PenisStaysHard;
                if (ImGui.SliderFloat("Stays hard for##PoseKitPenisStays", ref stays, 0.5f, 30f, "%.1f min")) { configuration.PenisStaysHard = stays; changed = true; }
            }
            var physics = configuration.PenisPhysics;
            if (ImGui.Checkbox("Swings while soft##PoseKitPenisPhysics", ref physics)) { configuration.PenisPhysics = physics; changed = true; }
            var balls = configuration.BallPhysics;
            if (ImGui.Checkbox("Balls hang and swing##PoseKitBallPhysics", ref balls)) { configuration.BallPhysics = balls; changed = true; }
            changed |= PenisSoftSettings.Draw(configuration);
            changed |= BodyCumSettings.Draw(plugin, BodyCumSettings.Part.Tip);
            if (configuration.DpsOn)
            {
                ImGui.Spacing();
                ImGui.TextColored(PoseKitUi.Accent, "Where things are on you");
                PoseKitUi.TextWrappedDisabled("Open one to see it marked on your character, and pick it there if PoseKit has it wrong.");
                BodySpotsSettings.Draw(plugin.SpotEditor);
            }
        }

        if (ImGui.CollapsingHeader("On screen##PoseKitBodyScreen"))
            changed |= BodyCumSettings.Draw(plugin, BodyCumSettings.Part.Bar);

        if (ImGui.CollapsingHeader("Hands and mouth##PoseKitBodyHandsMouth"))
        {
            changed |= BodyHandsSettings.Draw(configuration, plugin.DpsHands);
            changed |= BodyOralSettings.Draw(configuration);
            ImGui.Spacing();
            ImGui.TextColored(PoseKitUi.Accent, "Between the breasts");
            changed |= BodyHandsSettings.DrawTits(configuration);
            ImGui.Spacing();
            ImGui.TextColored(PoseKitUi.Accent, "Slaps");
            changed |= BodyHandsSettings.DrawSlaps(configuration);
        }

        if (ImGui.CollapsingHeader("Reactions##PoseKitBodyReactions"))
        {
            changed |= BodyReactionsSettings.Draw(configuration, plugin.DroolPicker);
            var hairFall = configuration.HairFallOn;
            if (ImGui.Checkbox("Hair hangs under a tipped head##PoseKitHairFall", ref hairFall))
            {
                configuration.HairFallOn = hairFall;
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("When a kiss, a blowjob or a lean tips a head, its hair falls the way it would hang there, by the game's own hair rules.\nOff: the hair goes with the head, stiff.");
        }

        if (ImGui.CollapsingHeader("Limp limbs##PoseKitBodyLimp"))
            changed |= BodyLimpSettings.Draw(configuration);

        if (ImGui.CollapsingHeader("Cum and fluids##PoseKitBodyFluids"))
        {
            changed |= BodyCumSettings.Draw(plugin, BodyCumSettings.Part.Cum);
            ImGui.Spacing();
            changed |= BodyFluidSettings.Draw(plugin);
        }

        if (ImGui.CollapsingHeader("Sounds##PoseKitBodySounds"))
            changed |= BodySoundsSettings.Draw(plugin);

        if (ImGui.CollapsingHeader("Sharing with others##PoseKitBodySharing"))
        {
            PoseKitUi.TextWrappedDisabled("Other PoseKit players see what your body does, and you see theirs; turn either off here. " +
                                          "It travels through SimpleHeels and your sync service (Lightless, Mare), so only players you're synced with are reached. " +
                                          "A pair is shown only when both of them share.");
            var share = configuration.ShareBody;
            if (ImGui.Checkbox("Let others see what I do##PoseKitShareBody", ref share))
            {
                configuration.ShareBody = share;
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Everyone synced with you can read what your body is doing and your body settings.\nNothing about real toys or companions is ever shared.");
            var watch = configuration.WatchOthers;
            if (ImGui.Checkbox("Show what others do##PoseKitWatchOthers", ref watch))
            {
                configuration.WatchOthers = watch;
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sharing players near your camera are drawn with their body features. You only watch: nothing you do reaches them.");
            using (ImRaii.Disabled(!watch))
            {
                var most = configuration.WatchBodiesMost;
                ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
                if (ImGui.SliderInt("Most bodies drawn##PoseKitWatchMost", ref most, 2, 12))
                {
                    configuration.WatchBodiesMost = Math.Clamp(most, 2, 12);
                    changed = true;
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("The nearest first. Each one costs your PC about what your partner's body does.");
            }
            // Where a character stands is the game's: a pair lined up by PoseKit is only seen lined up when their
            // offsets go through SimpleHeels, so the switch is offered here beside the one it matters for.
            using (ImRaii.Disabled(!share || !plugin.SimpleHeelsBridge.IsLoaded))
            {
                var bridge = configuration.BridgeOffsetToSimpleHeels;
                if (ImGui.Checkbox("Send my offsets through SimpleHeels##PoseKitShareBridge", ref bridge))
                {
                    configuration.BridgeOffsetToSimpleHeels = bridge;
                    changed = true;
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip("Others see you where the game has you. With this on, where PoseKit moves you (a line-up, a preset's offset) reaches them too,\nso a watcher sees the two of you lined up. The same switch as \"Bridge offset to SimpleHeels\" in the main settings.");
            }
            if (share && !configuration.BridgeOffsetToSimpleHeels)
                PoseKitUi.TextWrappedDisabled("Your offsets aren't sent: others will see you where the game has you, which can be apart from your partner in a lined-up DPS.");
            PoseKitUi.TextWrappedDisabled(plugin.BodySharing.Status);
            PoseKitUi.TextWrappedDisabled("A shared player is drawn with their own body settings: a DPS and its hands, mouth and breasts, reactions, faces and sounds, " +
                                          "climaxes, cum and fluids, cleaning, kisses, hugs, slaps and grabs, milking, limp limbs, held toys and the toy remote. " +
                                          "Undressing, real toys and companions are never shared. The remote, toys and slaps of others show only if you have those features on yourself.");
#if DEBUG
            if (ImGui.TreeNode("Debug: tags##PoseKitShareDebug"))
            {
                foreach (var line in plugin.BodySharing.Describe()) PoseKitUi.TextWrappedDisabled(line);
                ImGui.TreePop();
            }
#endif
        }

        if (ImGui.CollapsingHeader("Companions and GPose##PoseKitBodyCompanions"))
        {
            PoseKitUi.TextWrappedDisabled("Companions are characters of your own beside you, on your screen only, for every body feature. In GPose, what was running goes on with the copies, and a scene can be posed between the actors there.");
            if (ImGui.Button("Open Companions##PoseKitCompanionsOpen")) plugin.ToggleCompanions();
            var inGpose = configuration.ShowInGpose;
            if (ImGui.Checkbox("Keep PoseKit's windows in GPose##PoseKitShowInGpose", ref inGpose))
            {
                configuration.ShowInGpose = inGpose;
                plugin.ApplyUiHide();
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Needed to pose a DPS there. Hiding the game's interface still hides them for a screenshot.");
        }

        if (ImGui.CollapsingHeader("Toys##PoseKitBodyToys"))
        {
            ImGui.TextColored(PoseKitUi.Accent, "Toy remote");
            var remoteOn = configuration.RemoteToysOn;
            if (ImGui.Checkbox("Toy remote##PoseKitRemoteToysOn", ref remoteOn))
            {
                configuration.RemoteToysOn = remoteOn;
                changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Toys worn in game that your partner's remote can buzz, once you allow it, and yours on theirs.\nOff: nobody can ask, and no toys show. It never reaches a real toy.");
            ImGui.SameLine();
            using (ImRaii.Disabled(!remoteOn))
                if (ImGui.Button("Open the remote##PoseKitRemoteOpen")) plugin.ToggleRemote();
            ImGui.Spacing();
            ImGui.TextColored(PoseKitUi.Accent, "Toybox");
            var toyboxOn = configuration.ToyboxOn;
            if (ImGui.Checkbox("Toybox##PoseKitToyboxOn", ref toyboxOn))
            {
                configuration.ToyboxOn = toyboxOn;
                changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Toys held in the hand in game: a dildo, a double, a tentacle, a flared one, a sleeve, a wand.\nOff: none are held or shown, yours or your partner's.");
            ImGui.SameLine();
            using (ImRaii.Disabled(!toyboxOn))
                if (ImGui.Button("Open the Toybox##PoseKitToyboxOpen")) plugin.ToggleToybox();
            var toysOnMe = configuration.ToyboxOnMe;
            if (ImGui.Checkbox("My partner's toys may go on me##PoseKitToyboxOnMeSetting", ref toysOnMe))
            {
                configuration.ToyboxOnMe = toysOnMe;
                changed = true;
            }
            ImGui.Spacing();
            ImGui.TextColored(PoseKitUi.Accent, "Your own real toys");
            changed |= BodyToysSettings.Draw(plugin);
        }

        if (changed) configuration.Save();
    }

#if DEBUG
    /// Sync tag delivery timing (tell-transport task 1.1): both clients on a debug build, synced and nearby, probe on.
    private void DrawTagProbe()
    {
        var probe = plugin.TagLatencyProbe;
        PoseKitUi.SectionHeader("Debug: sync tag probe");
        PoseKitUi.TextWrappedDisabled(plugin.SimpleHeelsTags.IsAvailable
            ? "Both clients on a debug build, synced and standing near each other, probe on. One side sends; the other echoes automatically."
            : "SimpleHeels tag IPC isn't available.");
        var on = probe.Enabled;
        if (ImGui.Checkbox("Probe on##PoseKitProbe", ref on)) probe.SetEnabled(on);
        using (ImRaii.Disabled(!probe.Enabled))
        {
            if (ImGui.Button("Send##PoseKitProbe")) probe.SendLong();
            ImGui.SameLine();
            if (ImGui.Button("Send short##PoseKitProbe")) probe.Send();
            ImGui.SameLine();
            if (ImGui.Button("Burst (2 x 300 ms)##PoseKitProbe")) probe.SendBurst();
        }
        ImGui.SameLine();
        if (ImGui.Button("Clear##PoseKitProbe")) probe.Clear();
        ImGui.TextUnformatted($"Round trip: {Sync.TagLatencyProbe.Summary(probe.RoundTripMs)}");
        ImGui.TextUnformatted($"One-way (clock-dependent): {Sync.TagLatencyProbe.Summary(probe.OneWayMs)}");
        ImGui.TextUnformatted($"{Sync.TagLatencyProbe.LongLength}-char values: {probe.LongIntact} intact, {probe.LongBroken} broken; merged updates: {probe.Merged}");
        if (ImGui.BeginChild("##PoseKitProbeLog", new Vector2(-1, ImGui.GetFontSize() * 9), true))
        {
            foreach (var line in Enumerable.Reverse(probe.Log)) ImGui.TextUnformatted(line);
        }
        ImGui.EndChild();
    }
#endif

    /// Selected mods Penumbra no longer has. The picker can't show them, so they get their own list
    /// to remove them from. Only called with the mod list loaded, so nothing is flagged while
    /// Penumbra is unavailable. Returns whether the selection changed.
    private bool DrawMissingMods()
    {
        var known = new HashSet<string>(allModsCache!.Select(mod => mod.Directory));
        var missing = configuration.SelectedPenumbraMods
            .Where(directory => !known.Contains(directory))
            .OrderBy(directory => directory, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count == 0) return false;

        if (!ImGui.CollapsingHeader($"Missing mods ({missing.Count})###PoseKitMissingMods")) return false;
        PoseKitUi.TextWrappedDisabled("Selected, but no longer in Penumbra (deleted or renamed).");

        var changed = false;
        if (ImGui.SmallButton("Remove all missing##PoseKitRemoveAllMissing"))
        {
            foreach (var directory in missing)
                changed |= configuration.SelectedPenumbraMods.Remove(directory);
            return changed;
        }

        foreach (var directory in missing)
        {
            if (ImGui.SmallButton($"Remove##PoseKitRemoveMissing{directory.GetHashCode()}"))
                changed |= configuration.SelectedPenumbraMods.Remove(directory);
            ImGui.SameLine();
            ImGui.TextColored(PoseKitUi.Bad, directory);
        }

        return changed;
    }

    private void RefreshAllMods()
    {
        var modList = plugin.PenumbraIpc.TryGetModList();
        var collectionId = plugin.PenumbraIpc.TryGetLocalPlayerCollectionId();
        if (modList == null || collectionId is not { } cid)
        {
            allModsCache = null;
            availableFoldersCache = null;
            return;
        }

        var mods = new List<(string, string, string?, bool)>();
        var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (directory, name) in modList)
        {
            var sortPath = plugin.PenumbraIpc.TryGetModPath(directory, name);
            PoseKitUi.AddSortFolders(sortPath, folders);

            var (enabled, _, _) = plugin.PenumbraIpc.TryGetCurrentSettings(cid, directory);
            mods.Add((directory, name, sortPath, enabled));
        }

        allModsCache = mods;
        availableFoldersCache = [.. folders];
    }

    private static bool MatchesFolderFilter(string? sortPath, string filter)
    {
        filter = filter.Trim().Trim('/');
        if (filter.Length == 0) return true;
        if (sortPath == null) return false;

        return sortPath.Equals(filter, StringComparison.OrdinalIgnoreCase)
            || sortPath.StartsWith(filter + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesModSearch((string Directory, string Name, string? SortPath, bool Enabled) mod, string search)
        => string.IsNullOrWhiteSpace(search)
           || mod.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)
           || mod.Directory.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
}
