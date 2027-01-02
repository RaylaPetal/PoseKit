using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PoseKit.Furniture;
using PoseKit.Library;
using PoseKit.Pairing;
using PoseKit.Penumbra;
using PoseKit.Presets;
using PoseKit.Sync;
using PoseKit.Windows;
using PoseKit.Camera;

namespace PoseKit;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInteropProvider { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] internal static IContextMenu ContextMenu { get; private set; } = null!;
    [PluginService] internal static IKeyState KeyState { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static INotificationManager NotificationManager { get; private set; } = null!;

    private const string CommandName = "/posekit";

    public static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";

    public Configuration Configuration { get; init; }

    public readonly WindowSystem WindowSystem = new("PoseKit");
    private ConfigWindow ConfigWindow { get; init; }
    private WelcomeWindow WelcomeWindow { get; init; }
    private ChangelogWindow ChangelogWindow { get; init; }
    private ShareWindow ShareWindow { get; init; }
    private QuickLibraryWindow QuickLibraryWindow { get; init; }
    private LibraryChipWindow LibraryChipWindow { get; init; }

    public EmoteSyncCommand EmoteSync { get; init; }
    /// Matches the partner's loop to the player's without restarting either; EmoteSync restarts everyone's.
    public PartnerLoopSync LoopSync { get; init; }
    /// Puts the player on the partner's spot without playing anything, and nudges the result.
    public LineUpService LineUp { get; init; }
    public Slappy.SlappyBridge SlappyBridge { get; init; }

    /// Slappy & Grabby lines bodies up itself, so with it installed Bone Align is neither shown nor run by itself after a
    /// play. Players without it keep Bone Align as it was; nothing of it is removed.
    public bool BoneAlignOffered => !SlappyBridge.Installed;
    /// The optional keys, and the actions they can have.
    public Input.QuickActions QuickActions { get; init; }
    /// Hides everything PoseKit draws, for pictures ("/posekit clear").
    public Input.ScreenClear Screen { get; } = new();
    private InfoBar InfoBar { get; init; }
    public FreeCamService FreeCam { get; init; }
    public MovementSuppression MovementSuppression { get; init; }
    public PoseLock PoseLock { get; init; }
    /// The sync transport for pairing lines; tells are the fallback (PairingTransport).
    public SyncOutbox SyncOutbox { get; init; }

    public OffsetEngine OffsetEngine { get; init; }
    public PresetManager PresetManager { get; init; }
    /// Enters chair sit and doze on furniture or in place, so everyone sees the same position.
    public AnywherePose AnywherePose { get; init; }
    public PoseTrigger PoseTrigger { get; init; }
    public SimpleHeelsBridge SimpleHeelsBridge { get; init; }
    /// SimpleHeels tags, which sync services carry to synced players.
    public SimpleHeelsTags SimpleHeelsTags { get; init; }
#if DEBUG
    /// The sync delivery timing check (tell-transport task 1.1), in the settings window.
    public TagLatencyProbe TagLatencyProbe { get; init; }
    /// The direct-connection spike (p2p-mod-sharing task 1.6): /posekit p2ptest.
    public Sharing.P2pTest P2pTest { get; init; }
    /// The animation speed hook check (shared-pace tasks 1.2 and 1.3): /posekit pacetest.
    public PaceSpike PaceSpike { get; } = new();
#endif
    public PenumbraIpc PenumbraIpc { get; init; }
    public PenumbraPoseScanner PenumbraPoseScanner { get; init; }
    public List<PoseModInfo> DiscoveredPoses { get; private set; } = new();

    /// DiscoveredPoses flattened for the quick library; the version bumps on every rescan.
    public List<LibraryEntry> LibraryIndex { get; private set; } = new();
    public int LibraryIndexVersion { get; private set; }

    /// The stick figure previews of the quick library.
    public Wires.WireMaker Previews { get; init; }
    public Library.PlaylistRunner PlaylistRunner { get; init; }

    public SeatReferenceService SeatReferences { get; } = new();
    public SeatPlacement SeatPlacement { get; init; }
    public SeatSnapMemory SeatSnapMemory { get; init; }
    public PairingTagService PairingTags { get; init; }
    public RecentPlays RecentPlays { get; init; }
    public AnimationClaimIndex AnimationClaims { get; } = new();
    public PlayVerifier PlayVerifier { get; init; }
    public ContactObservations ContactObservations { get; init; }
    public Bones.ContactObserver ContactObserver { get; init; }

    /// Poses claimed by unscanned mods, used only for conflict warnings.
    public Dictionary<PoseIdentifier, List<PenumbraPoseScanner.ExternalPoseClaim>> ExternalPoseClaims { get; private set; } = new();

    public PairingState PairingState { get; init; }
    public PairingListener PairingListener { get; init; }
    private PairingContextMenu PairingContextMenu { get; init; }
    public PairingKeeper PairingKeeper { get; init; }
    private PairingInviteNotifier PairingInviteNotifier { get; init; }
    public CoupleQueueService CoupleQueueService { get; init; }
    public CouplePresetCaptureService CouplePresetCaptureService { get; init; }
    public CoupleRelayInbox CoupleRelayInbox { get; init; }
    public PairingAlerts PairingAlerts { get; init; }
    /// The one-time IP address question before a player's first direct connection.
    public Sharing.ShareNotice ShareNotice { get; init; }
    /// Mods this side is sending to the partner.
    public Sharing.ShareOutbox ShareOutbox { get; init; }
    /// Mods the partner is offering this side.
    public Sharing.ShareInbox ShareInbox { get; init; }
    public CoupleRelayOutbox CoupleRelayOutbox { get; init; }
    public Bones.BoneAlignService BoneAlign { get; init; }
    public Bones.AlignmentMemory AlignmentMemory { get; init; }
    public Bones.AutoAlignCoordinator AutoAlign { get; init; }

    /// The preset loaded into the live-offset editor, so it can be updated in place.
    public NamedPose? LoadedPreset { get; set; }

    /// The mod state the last Play set, saved into the next preset.
    public PenumbraLink? LastPlayedPenumbraContext { get; set; }

    public Bones.PlayContext? CurrentPlayContext { get; private set; }

    /// Call right after triggering, so the context carries the play's OffsetGeneration.
    public void SetPlayContext(string modDirectory, string modName, string group, string option, string trigger,
        PoseIdentifier? pose, bool fromPartnerAnchoredPreset = false) =>
        CurrentPlayContext = new Bones.PlayContext(modDirectory, modName, group, option, trigger, pose,
            fromPartnerAnchoredPreset, PoseTrigger.OffsetGeneration, Environment.TickCount64);

    /// On game launch Penumbra may not be ready when the constructor scans, so retry once it is.
    private bool hasScannedPenumbraPoses;

    private readonly FurnitureScanner furnitureScanner = new();

    /// Last pose seen, so a pose dropped during freecam can be re-entered.
    private PoseIdentifier? lastKnownPoseForFreecamRestore;
    private int freecamRestoreAttempts;
    private long nextFreecamRestoreAttemptTime;
    private const int FreecamRestoreAttemptDelayMs = 500;
    private const int MaxFreecamRestoreAttempts = 5;

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        PairingState = new PairingState();

        EmoteSync = new EmoteSyncCommand();
        MovementSuppression = new MovementSuppression();
        FreeCam = new FreeCamService(MovementSuppression);
        OffsetEngine = new OffsetEngine();

        PresetManager = new PresetManager(Configuration);
        SimpleHeelsBridge = new SimpleHeelsBridge();
        SimpleHeelsTags = new SimpleHeelsTags(PluginInterface);
#if DEBUG
        TagLatencyProbe = new TagLatencyProbe(SimpleHeelsTags);
#endif
        AnywherePose = new AnywherePose();
        PoseTrigger = new PoseTrigger(Configuration, OffsetEngine, SimpleHeelsBridge, AnywherePose);
        PoseLock = new PoseLock(Configuration, MovementSuppression, PoseTrigger, FreeCam);
        PenumbraIpc = new PenumbraIpc();
        PenumbraPoseScanner = new PenumbraPoseScanner(PenumbraIpc, Configuration);

        PairingListener = new PairingListener(PairingState);
        PairingKeeper = new PairingKeeper(Configuration, PairingState, PairingListener);
        SyncOutbox = new SyncOutbox(Configuration, SimpleHeelsTags, PairingState, PairingListener.Handle);
        PairingTransport.Configure(SyncOutbox, PairingState);
#if DEBUG
        P2pTest = new Sharing.P2pTest(PairingState, PairingListener, PluginInterface.GetPluginConfigDirectory());
#endif
        PairingContextMenu = new PairingContextMenu(ContextMenu, PairingState, PairingListener, PairingKeeper);
        PairingInviteNotifier = new PairingInviteNotifier(NotificationManager, PairingState, PairingListener);
        CoupleQueueService = new CoupleQueueService(PairingState, PairingListener);
        CouplePresetCaptureService = new CouplePresetCaptureService(PairingState, PairingListener, PresetManager);
        CouplePresetCaptureService.Saved += saved => LoadedPreset = saved;
        CoupleRelayInbox = new CoupleRelayInbox(PairingState, PairingListener,
            role => Library.PlayDispatch.FindRole(this, role) != null);
        CoupleRelayInbox.AutoApply += ApplyRelayRequest;
        PairingAlerts = new PairingAlerts(Configuration, PairingState, PairingListener, CoupleRelayInbox);
        ShareNotice = new Sharing.ShareNotice(Configuration);
        ShareOutbox = new Sharing.ShareOutbox(Configuration, PairingState, PairingListener, PenumbraIpc, ShareNotice,
            PluginInterface.GetPluginConfigDirectory());
        ShareInbox = new Sharing.ShareInbox(this, ShareNotice, PluginInterface.GetPluginConfigDirectory());
        ShareInbox.OfferArrived += PairingAlerts.Alert;
        CoupleRelayOutbox = new CoupleRelayOutbox(PairingState, PairingListener, PlayPreset);
        BoneAlign = new Bones.BoneAlignService(Configuration, PairingState, PairingListener, PoseTrigger, OffsetEngine, EmoteSync);
        AlignmentMemory = new Bones.AlignmentMemory(PluginInterface.GetPluginConfigDirectory());
        AutoAlign = new Bones.AutoAlignCoordinator(this);
        LoopSync = new PartnerLoopSync(this);
        LineUp = new LineUpService(this);
        SlappyBridge = new Slappy.SlappyBridge(this);
        SeatPlacement = new SeatPlacement(this);
        SeatSnapMemory = new SeatSnapMemory(PluginInterface.GetPluginConfigDirectory());
        PairingTags = new PairingTagService(PluginInterface.GetPluginConfigDirectory(), AlignmentMemory, PenumbraIpc.TryGetModDirectory, () => PenumbraIpc.TryGetModList()?.Keys);
        if (PairingTags.LoadFailed)
            ChatGui.PrintError("[PoseKit] Couldn't read your pairing tags, so they're off for now. The file is kept as pairing-tags.json.bad.");
        RecentPlays = new RecentPlays(PluginInterface.GetPluginConfigDirectory());
        PlayVerifier = new PlayVerifier(PenumbraIpc);
        ContactObservations = new ContactObservations(PluginInterface.GetPluginConfigDirectory());
        ContactObserver = new Bones.ContactObserver(this);
        Previews = new Wires.WireMaker(this, System.IO.Path.Combine(PluginInterface.GetPluginConfigDirectory(), "wireframes"));
        PlaylistRunner = new Library.PlaylistRunner(this);

        // Reply with this side's own pose state; send nothing when not in a pose.
        PairingListener.PartnerCaptureRequested += (sender, requestId, hint) =>
        {
            if (TryCaptureOwnStateForPartnerRequest(hint) is { } captured)
                PairingListener.ReplyToCoupleCapture(sender, requestId, captured);
        };

        // Resolve a forced pick: preset by name, then mod pose by hash, then by label.
        PairingListener.ForceSelectionReceived += (sender, name, hashes) =>
        {
            // In a group only members with override on take it; the rest keep their own pick.
            if (!PairingState.TakesForcedPick) return;
            var preset = PresetManager.Presets.FirstOrDefault(p => p.Name == name);
            if (preset != null) { PlayPreset(preset); return; }
            if (PenumbraPosePanel.TryPlayByHash(this, hashes)) return;
            if (PenumbraPosePanel.TryPlayByLabel(this, name)) return;
            ChatGui.Print($"[PoseKit] {sender.Name} picked \"{name}\", but it wasn't found in your list.");
        };

        // Tell a new partner or member about an override (and in a group, solo play) that was already on.
        PairingState.MemberJoined += PairingListener.SendStandingTo;
        PairingState.MemberBack += PairingListener.SendStandingTo;
        PairingState.SoloPlayChanged += () => PairingListener.SendSolo(PairingState.SoloPlayEnabled);

        ConfigWindow = new ConfigWindow(this);
        WelcomeWindow = new WelcomeWindow(this) { IsOpen = !Configuration.HasSeenWelcome };
        // Once per new changelog after an update; a fresh install gets the welcome instead.
        ChangelogWindow = new ChangelogWindow(Configuration);
        if (!Configuration.HasSeenWelcome) ChangelogWindow.MarkSeen();
        else ChangelogWindow.IsOpen = ChangelogWindow.IsUnseen;
        QuickLibraryWindow = new QuickLibraryWindow(this);
        LibraryChipWindow = new LibraryChipWindow(this, ToggleQuickLibrary);

        // Once per sit; closing the library while seated keeps it closed until the next sit.
        SeatReferences.SatDown += () =>
        {
            if (Configuration.OpenLibraryWhenSeated)
                QuickLibraryWindow.IsOpen = true;
        };

        WindowSystem.AddWindow(ConfigWindow);
        WindowSystem.AddWindow(WelcomeWindow);
        WindowSystem.AddWindow(ChangelogWindow);
        WindowSystem.AddWindow(QuickLibraryWindow);
        WindowSystem.AddWindow(LibraryChipWindow);
        ShareWindow = new ShareWindow(this);
        WindowSystem.AddWindow(ShareWindow);
        WindowSystem.AddWindow(new SlappyWindow(this));
        QuickActions = new Input.QuickActions(this);
        InfoBar = new InfoBar(this);

        // Keep the scan selection in step with Penumbra. Penumbra doesn't say which thread it raises
        // these on, and the rescan touches game state.
        PenumbraIpc.ModDeleted += modDirectory => Framework.RunOnFrameworkThread(() =>
            UpdateSelectedMods(selected => selected.Remove(modDirectory)));
        PenumbraIpc.ModMoved += (oldDirectory, newDirectory) => Framework.RunOnFrameworkThread(() =>
            UpdateSelectedMods(selected =>
            {
                if (!selected.Remove(oldDirectory)) return false;
                selected.Add(newDirectory);
                return true;
            }));

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Toggle the PoseKit window.\n" +
                          "/posekit lib → Toggle the quick library.\n" +
                          "/posekit pair [Name Surname@World] → Invite your target (or the named player) to pair; while paired, into your group (up to four).\n" +
                          "/posekit with [name] → In a group: who the things you do with one partner are with. No name picks the next member.\n" +
                          "/posekit unpair → Leave the pairing; the others stay together.\n" +
                          "/posekit clear → Hide everything PoseKit draws, or bring it back.\n" +
                          "/posekit changelog → Show what's new.\n" +
                          "/posekit tfc → Toggle freecam.\n" +
                          "/posekit unlock → Let your character move during a PoseKit pose.\n" +
                          "/posekit lineup → Stand on your partner's spot, facing their way, in the pose you're in.\n" +
                          "/posekit sync [delay <seconds>] → Resync nearby players' emotes.\n" +
                          "/posekit sync partner → Match your partner's animation to yours, without restarting either."
        });

        PluginInterface.UiBuilder.Draw += DrawInterface;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        Framework.Update += OnFrameworkUpdate;

        RefreshPenumbraPoses();
    }

    public void Dispose()
    {
        Framework.Update -= OnFrameworkUpdate;
        PenumbraIpc.Dispose();
        PoseLock.Dispose();
        AnywherePose.Dispose();
        SyncOutbox.Dispose();
#if DEBUG
        TagLatencyProbe.Dispose();
        P2pTest.Dispose();
        PaceSpike.Dispose();
#endif
        // Removes any router port mapping a share left open; bounded so unload never hangs on a slow router.
        Sharing.PortMapper.ShutdownAsync().Wait(TimeSpan.FromSeconds(3));
        SimpleHeelsTags.Dispose();
        FreeCam.Dispose();
        MovementSuppression.Dispose();
        PluginInterface.UiBuilder.Draw -= DrawInterface;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigUi;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;

        InfoBar.Dispose();
        WindowSystem.RemoveAllWindows();

        ConfigWindow.Dispose();
        WelcomeWindow.Dispose();
        ChangelogWindow.Dispose();
        ShareWindow.Dispose();
        QuickLibraryWindow.Dispose();
        LibraryChipWindow.Dispose();
        LineUp.Dispose();
        LoopSync.Dispose();
        EmoteSync.Dispose();
        OffsetEngine.Dispose();
        CoupleQueueService.Dispose();
        CouplePresetCaptureService.Dispose();
        CoupleRelayInbox.Dispose();
        PairingAlerts.Dispose();
        CoupleRelayOutbox.Dispose();
        ShareInbox.OfferArrived -= PairingAlerts.Alert;
        ShareOutbox.Dispose();
        ShareInbox.Dispose();
        PairingTags.Dispose();
        AutoAlign.Dispose();
        BoneAlign.Dispose();
        PairingContextMenu.Dispose();
        PairingKeeper.Dispose();
        PairingInviteNotifier.Dispose();
        PairingListener.Dispose();

        CommandManager.RemoveHandler(CommandName);
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        FreeCam.Tick((float)framework.UpdateDelta.TotalSeconds);
        var localPlayer = ObjectTable.LocalPlayer;
        var currentPose = PoseIdentifier.FromCharacter(localPlayer);
        RestorePoseIfDropped(currentPose);
        UpdatePlayContext(currentPose);

        // Clear the offset once the character leaves the pose, unless a freecam restore is pending.
        // A held standing idle reads as no pose but keeps its offset until it ends.
        if (PoseTrigger.HasAppliedOffset && currentPose == null && lastKnownPoseForFreecamRestore == null && !PoseTrigger.HoldsIdle)
        {
            PoseTrigger.ClearOffset(localPlayer);
            LoadedPreset = null;
            LastPlayedPenumbraContext = null;
            CurrentPlayContext = null;
        }

        // Turn the bridge on the first time SimpleHeels is seen; never again after that.
        if (!Configuration.HasOfferedSimpleHeelsBridge && SimpleHeelsBridge.IsLoaded)
        {
            Configuration.BridgeOffsetToSimpleHeels = true;
            Configuration.HasOfferedSimpleHeelsBridge = true;
            Configuration.Save();
        }

        if (!hasScannedPenumbraPoses && PenumbraIpc.TryGetLocalPlayerCollectionId() != null)
        {
            RefreshPenumbraPoses();
            hasScannedPenumbraPoses = true;
        }

        SeatReferences.Tick(localPlayer, currentPose, ClientState.TerritoryType);
        SeatPlacement.Tick(localPlayer, currentPose);

        OffsetEngine.Tick(localPlayer);
        PoseTrigger.Tick();
        PoseLock.Tick(currentPose);
        PairingTransport.Tick();
        PairingKeeper.Tick();
        PairingListener.Tick();
        PickTargetedMember();
        ShareOutbox.Tick();
        ShareInbox.Tick();
        CoupleQueueService.Tick();
        CouplePresetCaptureService.Tick();
        CoupleRelayInbox.Tick();
        CoupleRelayOutbox.Tick();
        PairingTags.Tick();
        BoneAlign.Tick();
        AutoAlign.Tick();
        LoopSync.Tick();
        SlappyBridge.Tick();
        ContactObserver.Tick();
        PlayVerifier.Tick();
        Previews.Tick();
#if DEBUG
        PaceSpike.Tick();
#endif
        QuickActions.Tick();
        Screen.Update(PairingState.PendingInvite, CoupleRelayInbox.Pending,
            ShareInbox.NeedsAnswer && ShareInbox.Current is { } share ? (share.Offer.Id, share.Stage) : null,
            ShareNotice.Pending ? true : null);
        InfoBar.Tick();
    }

    // A context this fresh is kept while the pose cycles or hands over between emotes.
    private const long FreshPlayContextMs = 8000;

    private PoseIdentifier? lastPoseForPlayContext;

    /// Tracks poses PoseKit didn't start. A hand-typed emote gets a context only when exactly one
    /// selected option claims its pose.
    private void UpdatePlayContext(PoseIdentifier? currentPose)
    {
        if (currentPose == lastPoseForPlayContext) return;
        var previous = lastPoseForPlayContext;
        lastPoseForPlayContext = currentPose;

        var context = CurrentPlayContext;
        var fresh = context != null && Environment.TickCount64 - context.SetAt < FreshPlayContextMs;

        if (currentPose is not { } pose)
        {
            // An idle play stands up from a seat pose and then lives with no looping pose.
            if (previous != null && !fresh && !PoseTrigger.IsCycling && !PoseTrigger.HoldsIdle)
                CurrentPlayContext = null;
            return;
        }

        if (PoseTrigger.IsCycling || fresh || (context != null && context.Pose == pose))
            return;

        CurrentPlayContext = null;
        if (!ActivePoseMap.Build(DiscoveredPoses).TryGetValue(pose, out var claimants)) return;
        var options = claimants.DistinctBy(c => c.Option).ToList();
        if (options.Count != 1) return;

        var (mod, option) = options[0];
        if (mod.Groups.FirstOrDefault(g => g.Options.Contains(option)) is not { } group) return;
        var triggerIndex = option.Triggers.FindIndex(t => t.PoseIdentifier == pose);
        if (triggerIndex < 0) return;
        var trigger = option.Triggers[triggerIndex];
        SetPlayContext(mod.ModDirectory, mod.ModName, group.IsImplicit ? "" : group.Name, option.Name,
            PlayDispatch.TriggerText(trigger), pose);
        SlappyBridge.OnPlay(CurrentPlayContext!, byHand: true);
    }

    /// Fallback for a pose dropped during freecam without the player moving: re-enters it, with a
    /// few retries.
    private void RestorePoseIfDropped(PoseIdentifier? currentPose)
    {
        if (currentPose != null)
        {
            lastKnownPoseForFreecamRestore = currentPose;
            freecamRestoreAttempts = 0;
            return;
        }

        if (lastKnownPoseForFreecamRestore is not { } droppedPose) return;

        if (!FreeCam.Enabled || FreeCam.MovementKeyHeld)
        {
            lastKnownPoseForFreecamRestore = null;
            return;
        }

        if (Environment.TickCount64 < nextFreecamRestoreAttemptTime) return;

        if (freecamRestoreAttempts >= MaxFreecamRestoreAttempts)
        {
            lastKnownPoseForFreecamRestore = null;
            return;
        }

        PoseTrigger.RestorePose(droppedPose);
        freecamRestoreAttempts++;
        nextFreecamRestoreAttemptTime = Environment.TickCount64 + FreecamRestoreAttemptDelayMs;
    }

    /// For the command and the key, which have no button tooltip to say why freecam didn't start.
    public void ToggleFreecam()
    {
        FreeCam.Toggle();
        ChatGui.Print($"[PoseKit] {FreeCam.Status}");
    }

    /// Back to the character's real spot; shared by the Reset button and its key.
    public void ResetOffset()
    {
        PoseTrigger.ClearOffset(ObjectTable.LocalPlayer);
        LoadedPreset = null;
        LastPlayedPenumbraContext = null;
    }

    /// Frees movement during a PoseKit pose without ending it; shared by the command and both windows.
    public void UnlockMovement()
    {
        if (PoseLock.Unlock())
            ChatGui.Print("[PoseKit] Movement unlocked. Move to end the pose.");
        else
            ChatGui.Print("[PoseKit] Movement isn't locked.");
    }

    /// Applies an edit to the scan selection; saves and rescans only if it changed something.
    private void UpdateSelectedMods(Func<HashSet<string>, bool> edit)
    {
        if (!edit(Configuration.SelectedPenumbraMods)) return;
        Configuration.Save();
        ConfigWindow.InvalidateModCache();
        RefreshPenumbraPoses();
    }

    /// Resets PoseKit's temporary Penumbra settings, then rescans.
    public void RefreshPenumbraPoses()
    {
        PenumbraIpc.ResetAllTemporarySettings();
        DiscoveredPoses = PenumbraPoseScanner.Scan();
        ExternalPoseClaims = PenumbraPoseScanner.ScanExternalConflicts();
        Favorites.Adopt(Configuration, DiscoveredPoses);
        LibraryIndex = Library.LibraryIndex.Build(DiscoveredPoses);
        LibraryIndexVersion++;
        PairingTags.Rebuild(LibraryIndex);
        AnimationClaims.Rebuild(PenumbraIpc.TryGetModDirectory(), PenumbraIpc.TryGetModList()?.Keys.ToList() ?? []);
        Log.Debug($"[PoseKit] Library index: {LibraryIndex.Count} entries, {LibraryIndex.Count(e => e.IsCouple)} couple.");
    }

    private void DrawInterface()
    {
        if (Screen.Cleared) return;
        // Before the windows, so the gizmo overlay sits behind them.
        OffsetGizmo.Draw(this);
        WindowSystem.Draw();
    }

    /// Re-applies the preset's mod selection, then triggers the pose.
    public void PlayPreset(NamedPose pose)
    {
        PlayPose(pose.Pose, pose.Offset, pose.Anchor, pose.Penumbra);
        LoadedPreset = pose;
    }

    /// Paired with the partner it was captured from (in a group, as one of its members): relays their half and waits for the answer.
    /// Otherwise only this side's half plays.
    public void PlayCouplePreset(NamedPose pose)
    {
        if (pose.PartnerHalf is { } half && PairingState.IsMember(half.Partner))
        {
            CoupleRelayOutbox.Start(pose);
            return;
        }

        PlayPreset(pose);
    }

    /// Plays an accepted relay: a couple preset's half, or the other role of the partner's library pick.
    public void ApplyRelayRequest(CoupleRelayRequest request)
    {
        if (request.Captured is { } captured)
            ApplyCapturedPartnerState(captured);
        else if (request.Role is { } role && !Library.PlayDispatch.PlayRole(this, role))
            ChatGui.PrintError($"[PoseKit] \"{request.Name}\" is no longer in your mods.");
    }

    /// Plays an accepted partner half.
    public void ApplyCapturedPartnerState(CapturedPoseState captured) =>
        PlayPose(captured.Pose, captured.Offset, captured.Anchor, captured.Penumbra, silent: true);

    /// <param name="retryFromSeat">False for the stand-up retry's own replay.</param>
    private void PlayPose(PoseIdentifier pose, PoseOffset offset, PresetAnchor? anchor, PenumbraLink? penumbra, bool silent = false,
        bool retryFromSeat = true)
    {
        // From a chair sit or doze the game may refuse another pose (e.g. a groundsit saved for this
        // seat); if it does, get up and play it again.
        if (retryFromSeat && SeatReferences.Reference is { } seat && pose.EmoteModeId != seat.NativeMode &&
            PoseIdentifier.FromCharacter(ObjectTable.LocalPlayer)?.EmoteModeId == seat.NativeMode)
            SeatPlacement.BeginRetryOnly(seat, pose,
                () => PlayPose(pose, offset, anchor, penumbra, silent, retryFromSeat: false));

        if (penumbra is { } link && !TryApplyPenumbraLink(link) && link.ModDirectory.StartsWith('#'))
        {
            // Only a partner's (hashed) link gets the notice.
            var modLabel = link.ModName.Length > 0 ? link.ModName : "a mod";
            ChatGui.Print($"[PoseKit] Partner's pose uses {modLabel}, which wasn't found in your list.");
        }

        PoseTrigger.Trigger(pose, offset, anchor, silent);
        SetPresetPlayContext(pose, anchor, penumbra);
    }

    /// Sets a context only when the link resolves to exactly one trigger for the pose.
    private void SetPresetPlayContext(PoseIdentifier pose, PresetAnchor? anchor, PenumbraLink? penumbra)
    {
        CurrentPlayContext = null;
        if (penumbra is not { ModDirectory.Length: > 0 } link || ResolveModDirectory(link.ModDirectory) is not { } modDirectory) return;
        if (DiscoveredPoses.FirstOrDefault(m => m.ModDirectory == modDirectory) is not { } mod) return;

        var matches = new List<(PoseModGroup Group, PoseModOption Option, PoseTriggerHint Trigger)>();
        foreach (var group in mod.Groups)
        {
            var groupMatches = link.GroupName.Length == 0 ? group.IsImplicit
                : link.GroupName.StartsWith('#') ? ModDirectoryHash.Compute(group.Name) == link.GroupName[1..]
                : group.Name == link.GroupName;
            if (!groupMatches) continue;

            foreach (var option in group.Options)
            {
                var optionMatches = group.IsImplicit
                    || (link.OptionName.StartsWith('#') ? ModDirectoryHash.Compute(option.Name) == link.OptionName[1..] : option.Name == link.OptionName);
                if (!optionMatches) continue;

                foreach (var trigger in option.Triggers)
                {
                    if (trigger.PoseIdentifier == pose)
                        matches.Add((group, option, trigger));
                }
            }
        }

        if (matches.Count != 1) return;
        var (g, o, t) = matches[0];
        SetPlayContext(mod.ModDirectory, mod.ModName, g.IsImplicit ? "" : g.Name, o.Name,
            PlayDispatch.TriggerText(t), pose, fromPartnerAnchoredPreset: anchor?.Partner != null);
        SlappyBridge.OnPlay(CurrentPlayContext!);
    }

    /// Enables the linked mod and option. False on any failure.
    private bool TryApplyPenumbraLink(PenumbraLink link)
    {
        if (PenumbraIpc.TryGetLocalPlayerCollectionId() is not { } collectionId) return false;
        if (ResolveModDirectory(link.ModDirectory) is not { } modDirectory) return false;

        var selections = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (group, options) in link.GroupSelections)
            selections[group] = options;

        if (link.GroupName.StartsWith('#') && ResolveGroupOption(modDirectory, link.GroupName, link.OptionName) is { } resolved)
            selections[resolved.GroupName] = [resolved.OptionName];

        // Keep the user's priority; the API has no way to leave it unchanged.
        var (_, priority, _) = PenumbraIpc.TryGetCurrentSettings(collectionId, modDirectory);
        if (!PenumbraIpc.TrySetTemporarySettings(collectionId, modDirectory, true, priority, selections)) return false;

        PenumbraIpc.TryRedrawLocalPlayer();
        return true;
    }

    /// Resolves a partner's "#&lt;hash&gt;" against local mods; plain names are returned as-is. No
    /// match or an ambiguous one gives null.
    private string? ResolveModDirectory(string modDirectory)
    {
        if (!modDirectory.StartsWith('#')) return modDirectory;

        var hash = modDirectory[1..];
        if (PenumbraIpc.TryGetModList() is not { } modList) return null;

        string? match = null;
        foreach (var directory in modList.Keys)
        {
            if (ModDirectoryHash.Compute(directory) != hash) continue;
            if (match != null) return null; // ambiguous — fail closed rather than guess
            match = directory;
        }
        return match;
    }

    /// Resolves hashed group and option names within an already-resolved mod. The option is only
    /// matched inside its group. No match or an ambiguous one gives null.
    private (string GroupName, string OptionName)? ResolveGroupOption(string modDirectory, string groupNameToken, string optionNameToken)
    {
        var groupHash = groupNameToken[1..];
        var optionHash = optionNameToken.StartsWith('#') ? optionNameToken[1..] : optionNameToken;

        if (PenumbraIpc.TryGetModDirectory() is not { } modRoot) return null;
        if (PoseKit.Penumbra.PenumbraPoseScanner.TryReadGroups(modRoot, modDirectory) is not { } groups) return null;

        var matchedGroups = groups.Where(g => ModDirectoryHash.Compute(g.GroupName) == groupHash).ToList();
        if (matchedGroups.Count != 1) return null; // no match, or ambiguous — fail closed rather than guess
        var resolvedGroup = matchedGroups[0];

        var matchedOptions = resolvedGroup.OptionNames.Where(o => ModDirectoryHash.Compute(o) == optionHash).ToList();
        return matchedOptions.Count == 1 ? (resolvedGroup.GroupName, matchedOptions[0]) : null;
    }

    /// "/posekit bones": logs every bone of the player and their target to /xllog.
    private void DumpBones()
    {
        var targets = new List<(string Label, IPlayerCharacter Character)>();
        if (ObjectTable.LocalPlayer is { } self)
            targets.Add(("self", self));
        if (Pairing.PairingTargets.TryGetTargetedPlayer(ObjectTable.LocalPlayer) is { } target)
            targets.Add(("target", target));

        if (ObjectTable.LocalPlayer is { } me)
            Log.Information($"[bones] self actual position {me.Position}, applied offset {OffsetEngine.DesiredOffset.Position} rot {OffsetEngine.DesiredOffset.Rotation}");

        foreach (var (label, character) in targets)
        {
            Log.Information($"[bones] {label} {character.Name.TextValue} timelines: {Bones.AnimationReadiness.DescribeTimelines(character)}");
            Log.Information($"[bones] {label} {character.Name.TextValue} loop: {LoopReader.Describe(character)}");
            var count = 0;
            Bones.BoneReader.ForEachBone(character, (partial, name, world) =>
            {
                Log.Information($"[bones] {label} {character.Name.TextValue} partial {partial}: {name} {world}");
                count++;
            });
            ChatGui.Print($"[PoseKit] Logged {count} bones for {character.Name.TextValue} ({label}) — open /xllog and search \"[bones]\".");
        }
    }

    /// "/posekit pair [Name Surname@World]": the target without a name. While paired it invites into the pairing.
    private void PairByCommand(string address)
    {
        PartnerIdentity target;
        if (address.Length > 0)
        {
            if (!PartnerIdentity.TryParse(address, out target, out var error))
            {
                ChatGui.PrintError($"[PoseKit] {error}");
                return;
            }
        }
        else if (PairingTargets.TryGetTargetedIdentity(ObjectTable.LocalPlayer) is { } targeted) target = targeted;
        else
        {
            ChatGui.PrintError("[PoseKit] Target a player first, or name one: /posekit pair Name Surname@World");
            return;
        }

        if (PairingState.IsMember(target)) ChatGui.Print($"[PoseKit] You're already paired with {target.Name}.");
        else if (PairingState.OutgoingInvite is { } waiting) ChatGui.PrintError($"[PoseKit] Still waiting for {waiting.Target.Name} to answer your invite.");
        else PairingListener.InitiatePairing(target);
    }

    /// "/posekit block [Name@World]" and "/posekit unblock Name@World"; block with no name takes the target.
    private void BlockByCommand(bool block, string address)
    {
        if (address.Length == 0 && block && PairingTargets.TryGetTargetedIdentity(ObjectTable.LocalPlayer) is { } targeted)
        {
            PairingKeeper.Block(targeted);
            return;
        }
        if (!PartnerIdentity.TryParse(address, out var who, out _))
        {
            ChatGui.PrintError(block
                ? "[PoseKit] Target a player first, or name one: /posekit block Name Surname@World"
                : "[PoseKit] Name who to unblock: /posekit unblock Name Surname@World. Settings > Pairing lists who you blocked.");
            return;
        }
        if (block) PairingKeeper.Block(who);
        else if (PairingKeeper.IsBlocked(who)) PairingKeeper.Unblock(who.TellAddress);
        else ChatGui.Print($"[PoseKit] {who} isn't blocked.");
    }

    private nint targetSeen;

    /// In a group, targeting a member picks them. Only as the target changes, so a pick made another way stands.
    private void PickTargetedMember()
    {
        if (!Configuration.PickByTarget || !PairingState.IsGroup) return;
        var target = TargetManager.Target;
        var address = target?.Address ?? 0;
        if (address == targetSeen) return;
        targetSeen = address;
        if (target is not IPlayerCharacter player) return;
        if (PairingState.Find(PartnerIdentity.FromCharacter(player)) is { } member && !member.Equals(PairingState.Peer))
            PairingState.Focus(member);
    }

    /// "/posekit with <name>": which member of a group the things done with one partner are with. No name goes to the next.
    private void FocusByCommand(string name)
    {
        var members = PairingState.Members;
        if (members.Count == 0)
        {
            ChatGui.Print("[PoseKit] You aren't paired.");
            return;
        }
        var current = PairingState.Peer is { } peer ? members.ToList().IndexOf(peer) : -1;
        var picked = name.Length == 0
            ? members[(current + 1) % members.Count]
            : members.FirstOrDefault(member => member.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) ||
                                               member.TellAddress.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (name.Length > 0 && !members.Any(member => member.Equals(picked)))
        {
            ChatGui.PrintError($"[PoseKit] Nobody in your group is called \"{name}\".");
            return;
        }
        PairingState.Focus(picked);
        ChatGui.Print($"[PoseKit] Now with {picked.Name}.");
    }

    private void OnCommand(string command, string args)
    {
        var splitArgs = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (splitArgs.Length == 0)
        {
            ToggleMainUi();
            return;
        }

        if (string.Equals(splitArgs[0], "tfc", StringComparison.OrdinalIgnoreCase))
        {
            if (splitArgs.Length != 1)
                ChatGui.PrintError("[PoseKit] Usage: /posekit tfc");
            else
                ToggleFreecam();
            return;
        }

        if (string.Equals(splitArgs[0], "unlock", StringComparison.OrdinalIgnoreCase))
        {
            UnlockMovement();
            return;
        }

        if (string.Equals(splitArgs[0], "pair", StringComparison.OrdinalIgnoreCase))
        {
            PairByCommand(args[(args.IndexOf("pair", StringComparison.OrdinalIgnoreCase) + 4)..].Trim());
            return;
        }

        if (string.Equals(splitArgs[0], "unpair", StringComparison.OrdinalIgnoreCase) || string.Equals(splitArgs[0], "leave", StringComparison.OrdinalIgnoreCase))
        {
            if (PairingState.Active) PairingListener.Unpair();
            else ChatGui.Print("[PoseKit] You aren't paired.");
            return;
        }

        if (string.Equals(splitArgs[0], "block", StringComparison.OrdinalIgnoreCase) || string.Equals(splitArgs[0], "unblock", StringComparison.OrdinalIgnoreCase))
        {
            BlockByCommand(string.Equals(splitArgs[0], "block", StringComparison.OrdinalIgnoreCase), args[(args.IndexOf(splitArgs[0], StringComparison.OrdinalIgnoreCase) + splitArgs[0].Length)..].Trim());
            return;
        }

        if (string.Equals(splitArgs[0], "with", StringComparison.OrdinalIgnoreCase))
        {
            FocusByCommand(args[(args.IndexOf("with", StringComparison.OrdinalIgnoreCase) + 4)..].Trim());
            return;
        }

        if (string.Equals(splitArgs[0], "lineup", StringComparison.OrdinalIgnoreCase))
        {
            LineUp.Press();
            return;
        }

        if (string.Equals(splitArgs[0], "lib", StringComparison.OrdinalIgnoreCase))
        {
            ToggleQuickLibrary();
            return;
        }

        if (string.Equals(splitArgs[0], "clear", StringComparison.OrdinalIgnoreCase))
        {
            Screen.Toggle();
            return;
        }

        if (string.Equals(splitArgs[0], "changelog", StringComparison.OrdinalIgnoreCase))
        {
            Screen.Return();
            ChangelogWindow.IsOpen = true;
            return;
        }

#if DEBUG
        if (string.Equals(splitArgs[0], "pacetest", StringComparison.OrdinalIgnoreCase))
        {
            PaceSpike.Command(splitArgs.Length == 2 && string.Equals(splitArgs[1], "fast", StringComparison.OrdinalIgnoreCase));
            return;
        }

        if (string.Equals(splitArgs[0], "p2ptest", StringComparison.OrdinalIgnoreCase))
        {
            var megabytes = 50;
            if (splitArgs.Length > 2 || (splitArgs.Length == 2 && (!int.TryParse(splitArgs[1], out megabytes) || megabytes is < 1 or > 500)))
                ChatGui.PrintError("[PoseKit] Usage: /posekit p2ptest [MB, 1-500]");
            else
                P2pTest.Start(megabytes);
            return;
        }

#endif
        if (string.Equals(splitArgs[0], "bones", StringComparison.OrdinalIgnoreCase))
        {
            DumpBones();
            return;
        }

        if (!string.Equals(splitArgs[0], "sync", StringComparison.OrdinalIgnoreCase))
        {
            ChatGui.PrintError($"[PoseKit] Unknown command: {splitArgs[0]}");
            return;
        }

        if (splitArgs.Length == 2 && string.Equals(splitArgs[1], "partner", StringComparison.OrdinalIgnoreCase))
        {
            LoopSync.Press();
            return;
        }

        var error = EmoteSync.HandleArgs(splitArgs[1..]);
        if (error != null)
            ChatGui.PrintError($"[PoseKit] {error}");
    }

    /// This side's pose state for a partner's capture request, or null when not in a pose.
    private CapturedPoseState? TryCaptureOwnStateForPartnerRequest(AnchorHint hint)
    {
        var localPlayer = ObjectTable.LocalPlayer;
        if (PoseIdentifier.FromCharacter(localPlayer) is not { } pose || localPlayer == null) return null;

        PresetAnchor? anchor = hint.AnchorKind switch
        {
            1 => PresetAnchor.FromSpot(LocationAnchor.Capture(localPlayer, ClientState.TerritoryType)),
            2 => TryCaptureOwnFurnitureAnchor(localPlayer, hint.FurnitureEntryId),
            _ => null,
        };

        PenumbraLink? penumbra = null;
        if (LastPlayedPenumbraContext is { ModDirectory.Length: > 0 } link)
        {
            penumbra = new PenumbraLink
            {
                ModDirectory = link.ModDirectory, ModName = link.ModName, GroupName = link.GroupName, OptionName = link.OptionName,
            };
            if (link.GroupName.Length > 0)
                penumbra.GroupSelections[link.GroupName] = [link.OptionName];
        }

        return new CapturedPoseState(pose, PoseTrigger.GetOffsetForNewPreset(), anchor, penumbra);
    }

    /// Anchors to the nearest matching furniture, or null if none is nearby.
    private PresetAnchor? TryCaptureOwnFurnitureAnchor(IPlayerCharacter localPlayer, uint entryId)
    {
        var nearby = furnitureScanner.ScanNearby(localPlayer);
        var match = nearby.Where(f => f.EntryId == entryId)
            .OrderBy(f => Vector3.Distance(f.Position, localPlayer.Position))
            .Cast<NearbyFurniture?>()
            .FirstOrDefault();
        return match is { } furniture ? PresetAnchor.FromFurniture(FurnitureAnchor.Capture(localPlayer, furniture)) : null;
    }

    public void ToggleConfigUi() => ToggleWindow(ConfigWindow);
    public void ToggleMainUi() => ToggleWindow(QuickLibraryWindow);
    public void ToggleQuickLibrary() => ToggleWindow(QuickLibraryWindow);

    /// Asking for a window while the screen is cleared brings everything back with it open, rather than changing
    /// something the player can't see.
    private void ToggleWindow(Window window)
    {
        if (!Screen.Cleared)
        {
            window.Toggle();
            return;
        }
        Screen.Return();
        window.IsOpen = true;
    }
}
