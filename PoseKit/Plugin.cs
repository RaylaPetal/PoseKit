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
    [PluginService] internal static IGameConfig GameConfig { get; private set; } = null!;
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
    private MainWindow MainWindow { get; init; }
    private WelcomeWindow WelcomeWindow { get; init; }
    private ChangelogWindow ChangelogWindow { get; init; }
    private ShareWindow ShareWindow { get; init; }
    private DpsWindow DpsWindow { get; init; }
    private QuickLibraryWindow QuickLibraryWindow { get; init; }
    private LibraryChipWindow LibraryChipWindow { get; init; }

    public EmoteSyncCommand EmoteSync { get; init; }
    /// Matches the partner's loop to the player's without restarting either; EmoteSync restarts everyone's.
    public PartnerLoopSync LoopSync { get; init; }
    /// Puts the player on the partner's spot without playing anything, and nudges the result.
    public LineUpService LineUp { get; init; }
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
    /// The body rework's bone tests (body-rework-spikes): /posekit bonetest, /posekit standintest.
    public Body.BoneTest BoneTest { get; init; }
    public Body.StandInTest StandInTest { get; init; }
#endif
    /// The player's companions (Body/Companions) and the roster of every body the features may touch (Body/Bodies).
    public Body.Companions.Companions Companions { get; init; }
    public Body.Bodies Bodies { get; init; }
    /// Seen by others (Body/Shared): what this player's body does published for everyone synced, and sharing players drawn.
    public Body.Shared.BodySharing BodySharing { get; init; }
    private Windows.CompanionsWindow CompanionsWindow { get; init; }
    public void ToggleCompanions() => ToggleWindow(CompanionsWindow);
    /// The render hook every body feature writes bones through, and what runs on it (Body/, Body/Dps/).
    public Body.BoneStage BoneStage { get; init; }
    public Body.BodyRegistry BodyRegistry { get; } = new();
    /// The bodies APE follows (dps-rest-hands): whole surfaces and measured builds, only while somebody asks.
    public Body.ApeBridge.ApeBodies ApeBodies { get; } = new();
    /// Free hands resting on the one a DPS is with (dps-rest-hands).
    public Body.Dps.DpsRest DpsRest { get; private set; } = null!;
#if DEBUG
    public Body.ApeBridge.ApeTest ApeTest { get; private set; } = null!;
#endif
    public Body.BodyPipeline BodyPipeline { get; } = new();

    /// The hidden characters fluids are drawn with; last on the bone stage, after everything that draws with them.
    public Body.StandIns StandIns { get; init; }
    public Body.Climax.CumStage CumStage { get; init; }
    public Body.Climax.BodyClimax BodyClimax { get; init; }
    public Body.Climax.CumEyes CumEyes { get; init; }
    public Body.Climax.ClimaxService Climax { get; init; }
    public Windows.ClimaxBar ClimaxBar { get; init; }
    public Body.Fluids.Fluids Fluids { get; init; }
    public Windows.FluidSpotPick FluidSpotPick { get; init; }
    public Body.BodySync BodySync { get; init; }
    public Body.Dps.DpsState DpsState { get; } = new();
    /// How far down each character is crouched for a DPS (S&amp;G's crouch, Body/Dps/BodyCrouch.cs).
    public Body.Dps.BodyCrouch BodyCrouch { get; } = new();
    /// The running DPS's speeds, as moved in its row (Body/Dps/DpsRates.cs).
    public Body.Dps.DpsRates DpsRates { get; private set; } = null!;
    /// A climax of one's own, built up to with a hand on oneself (Body/Climax/SoloClimax.cs).
    public Body.Climax.SoloClimax SoloClimax { get; private set; } = null!;
    public Body.Dps.Oral Oral { get; init; }
    public Body.Climax.LickClean LickClean { get; init; }
    public Body.Climax.RubClean RubClean { get; init; }
    public Body.Dps.Hug Hug { get; init; }
    public Body.Dps.KissAction Kiss { get; init; }
    public Body.Climax.MouthCum MouthCum { get; init; }
    public Body.Dps.TitsStroke TitsStroke { get; init; }
    public Body.Climax.Milking Milking { get; init; }
    /// The hands on shafts each frame, from the hands writer to the soft penis (Body/Dps/ShaftTouches.cs).
    public Body.Dps.ShaftTouches ShaftTouches { get; } = new();
    /// The hands' and torsos' skin for the DPS hands (Body/Dps/HandSkin.cs).
    public Body.Dps.HandSkin HandSkin { get; init; }
    /// The hands of a hand DPS: the grip on a shaft, fingering (Body/Dps/DpsHands.cs).
    public Body.Dps.DpsHands DpsHands { get; init; }
    /// This player's own DPS spots and setting them up by a click on the skin (Body/SpotEditor.cs).
    public Body.SpotEditor SpotEditor { get; init; }

    /// Limp limbs: picked parts of the body left to hang (Body/Limp).
    public Body.Limp.Limp Limp { get; init; }

    /// Slapping a part of a body with a click (Body/Slaps).
    public Body.Slaps.Slaps Slaps { get; init; }

    /// The paired partner as loaded here, in a DPS or not (0: none).
    /// Undressing (Body/Undress): the piece under the hand placed last, through Glamourer.
    public Body.Undress.Undress Undress { get; init; }

    /// The toy remote (Body/Remote): its sessions, the toys on the body, its window.
    public Body.Remote.ToyRemote ToyRemote { get; init; }
    public Body.Remote.WornToyStage WornToys { get; init; }
    private Windows.RemoteWindow RemoteWindow { get; init; }
    public void ToggleRemote() => ToggleWindow(RemoteWindow);

    /// The Toybox (Body/Toybox): a toy held in each hand, its window.
    public Body.Toybox.Toybox Toybox { get; init; }
    private Windows.ToyboxWindow ToyboxWindow { get; init; }
    public void ToggleToybox() => ToggleWindow(ToyboxWindow);

    /// The paired partner as the remote needs them: where they stand (0 when not near) and their name.
    public (nint Actor, string Name) RemotePartner() =>
        PairingState.Active ? (SlapPartner(), PairingState.Peer?.Name ?? "") : (0, "");

    private nint SlapPartner()
    {
        var partner = Dps.PartnerActor;
        if (partner == 0 && ObjectTable.LocalPlayer is { } me && PairingState.Active) partner = PartnerFinder.Find(PairingState, me)?.Address ?? 0;
        return partner;
    }

    /// The drool's spot, set by a click on the lip or tongue (Body/Reactions/DroolPicker.cs).
    public Body.Reactions.DroolPicker DroolPicker { get; init; }

    /// The pucker both wear while kissing (Body/Dps/KissFace.cs).
    public Body.Dps.KissFace KissFace { get; } = new();
    private readonly List<nint> kissing = [];

    /// The DPS's animation speed, shared with the partner; the one writer of animation speed (Body/Dps/DpsSpeed.cs).
    public Body.Dps.DpsSpeed DpsSpeed { get; init; }

    /// The player's real toys, through a toy server on their own PC (Toys/). Never part of a pairing message.
    public Toys.RealToys RealToys { get; init; }
    public Body.Dps.DpsLineUp DpsLineUp { get; init; }
    public Body.Dps.DpsRestart DpsRestart { get; init; }
    public Body.Dps.PenisSoft PenisSoft { get; init; }
    /// Shafts bending off bodies (off but for the Debug panel, as in S&amp;G) and openings measured to fit what's in them.
    public Body.Dps.ShaftCollide ShaftCollide { get; init; }
    public Body.Reactions.HoleFit HoleFit { get; init; }
    public Body.Dps.DpsSessions Dps { get; init; }
    /// Jiggle, body react, belly, openings, mouth and throat, faces (Body/Reactions), run after the bend.
    public Body.Reactions.BodyReactions Reactions { get; init; }
    public Body.Reactions.Faces Faces { get; init; }
    /// The body's sounds, made by PoseKit and played by it (Body/Sounds).
    public Body.Sounds.BodySounds BodySounds { get; init; }
    private bool boneStageTried;
    public PenumbraIpc PenumbraIpc { get; init; }
    public PenumbraPoseScanner PenumbraPoseScanner { get; init; }
    public List<PoseModInfo> DiscoveredPoses { get; private set; } = new();

    /// DiscoveredPoses flattened for the quick library; the version bumps on every rescan.
    public List<LibraryEntry> LibraryIndex { get; private set; } = new();
    public int LibraryIndexVersion { get; private set; }

    public SeatReferenceService SeatReferences { get; } = new();
    public SeatPlacement SeatPlacement { get; init; }
    public SeatSnapMemory SeatSnapMemory { get; init; }
    public PairingTagService PairingTags { get; init; }
    public RecentPlays RecentPlays { get; init; }
    public AnimationClaimIndex AnimationClaims { get; } = new();
    public PlayVerifier PlayVerifier { get; init; }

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
        if (!Configuration.SharingOnByDefault)
        {
            // Sharing became on by default: a config saved while it was off by default is switched over once.
            Configuration.SharingOnByDefault = Configuration.ShareBody = Configuration.WatchOthers = true;
            Configuration.Save();
        }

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
        BoneStage = new Body.BoneStage();
        StandIns = new Body.StandIns(BoneStage, PluginInterface.GetPluginConfigDirectory());
#if DEBUG
        BoneTest = new Body.BoneTest(BoneStage);
        ApeTest = new Body.ApeBridge.ApeTest(ApeBodies);
        StandInTest = new Body.StandInTest(BoneStage, StandIns);
#endif
        // Added to the stage before the body pipeline, so everything after poses each companion where it's drawn.
        Companions = new Body.Companions.Companions(BoneStage);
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
        BodySync = new Body.BodySync(PairingListener, PairingState);
        SpotEditor = new Body.SpotEditor(Configuration, BodyRegistry);
        DpsLineUp = new Body.Dps.DpsLineUp(PoseTrigger, OffsetEngine);
        HandSkin = new Body.Dps.HandSkin(BodyRegistry);
        ShaftCollide = new Body.Dps.ShaftCollide(BodyRegistry, DpsState);
        HoleFit = new Body.Reactions.HoleFit(BodyRegistry, DpsState, () => Configuration.HolesFit);
        PenisSoft = new Body.Dps.PenisSoft(DpsState, BodyRegistry, Configuration, ShaftTouches, ShaftCollide, BodySync, actor => Dps!.WhoseOf(actor));
        Dps = new Body.Dps.DpsSessions(this, BodyRegistry, BodyPipeline, DpsState, DpsLineUp, PenisSoft, BodySync, SpotEditor);
        // The roster: who "the other body" is and whether what happens with them is the partner's to hear.
        Bodies = new Body.Bodies(() => ObjectTable.LocalPlayer?.Address ?? 0,
            () => PairingState.Active && PairingState.Peer is { } peer ? PartnerAnchor.TryFindLive(peer)?.Address ?? 0 : 0, Companions, StandIns, BodyRegistry);
        Dps.Roster = Bodies;
        Dps.OwnCopy = actor => Companions.Of(actor) is { LookFile: null };
        BodySync.Muted = () => !Bodies.Synced;
        Bodies.MemberActors = () => BodySync.MemberActors;
        BodySharing = new Body.Shared.BodySharing(Configuration, SimpleHeelsTags, BodySync, PairingState, Dps, Bodies, BodyRegistry);
        DpsRestart = new Body.Dps.DpsRestart(DpsState, DpsLineUp);
        BodyPipeline.Hair = new Body.Hair.HairFall(() => Configuration.HairFallOn);
        BodyPipeline.Register(Body.BodySlot.LineUp, DpsLineUp);
        BodyPipeline.Register(Body.BodySlot.LineUp, DpsRestart);
        BodyCrouch.Attach(DpsState, BodySync, () => Dps.PartnerActor, () => Configuration.DpsOn);
        Companions.Attach(BodyRegistry, BodyCrouch);
        BodyCrouch.Legs.HeelsLift = HeelsLift;
        Oral = new Body.Dps.Oral(Configuration, DpsState, BodyCrouch, actor => Dps.WhoseOf(actor), () => Reactions!, BodySync)
        {
            AnusOf = actor => Dps.HoleOf(actor, Body.Spot.Anus),
        };
        // S&G's frame: the crouch of whoever strokes before the soft penis and the hands; then oral, crouch, tits, and
        // whoever is left on their knees.
        BodyPipeline.Register(Body.BodySlot.SoftPenis, BodyCrouch.BeforeHands);
        BodyPipeline.Register(Body.BodySlot.SoftPenis, PenisSoft);
        DpsHands = new Body.Dps.DpsHands(Configuration, DpsState, BodyRegistry, HandSkin, ShaftTouches, BodyCrouch, actor => Dps.WhoseOf(actor),
            actor => Dps.Fingered(actor), (actor, spot) => Dps.HoleOf(actor, spot), () => Reactions, BodySync);
        BodyPipeline.Register(Body.BodySlot.SoftPenis, DpsHands.Knock);
        PenisSoft.Tapped = DpsHands.PatTapped;
        DpsHands.SoftOf = PenisSoft.SoftOf;
        DpsRates = new Body.Dps.DpsRates(Configuration, DpsState, BodySync, () => Dps.PartnerActor);
        DpsHands.Rate = DpsRates.Of;
        Oral.Rate = DpsRates.Of;
        // The rest of the body in a slap or a hug, before the hands: the arms are solved from where it ends up.
        var bodyMotion = new Body.Dps.BodyMotion(Configuration, DpsState, DpsHands);
        BodyPipeline.Register(Body.BodySlot.Hands, bodyMotion);
        BodyPipeline.Register(Body.BodySlot.Hands, DpsHands);
        BodyPipeline.Register(Body.BodySlot.OralTits, Oral);
        // After the oral, before the crouch: its lean has the legs this frame.
        LickClean = new Body.Climax.LickClean(BodyCrouch, DpsState, Dps, Oral, () => Reactions!, () => CumStage!, BodySync);
        BodyPipeline.Register(Body.BodySlot.OralTits, LickClean);
        DpsHands.LickHelp = k => LickClean.HelpingAt(k);
        // The kiss too: its lean has both pairs of legs this frame.
        Kiss = new Body.Dps.KissAction(Configuration, BodyCrouch, DpsState, Dps, BodySync);
        BodyPipeline.Register(Body.BodySlot.OralTits, Kiss);
        RubClean = new Body.Climax.RubClean(DpsState, Dps, () => CumStage!, () => Fluids!, BodySync);
        DpsHands.WipeHelp = k => RubClean.HelpingAt(k);
        MouthCum = new Body.Climax.MouthCum(DpsState, Dps, () => Reactions!, () => Fluids!, () => BodySounds!, BodySync);
        BodyPipeline.Register(Body.BodySlot.OralTits, BodyCrouch);
        TitsStroke = new Body.Dps.TitsStroke(Configuration, DpsState, BodyCrouch, BodyRegistry, actor => Dps.WhoseOf(actor), BodySync);
        BodyPipeline.Register(Body.BodySlot.OralTits, TitsStroke);
        Milking = new Body.Climax.Milking(Configuration, DpsState, Dps, () => Fluids!, BodySync);
        BodyPipeline.Register(Body.BodySlot.OralTits, Milking);
        DpsHands.MilkHelp = k => Milking.Helping(k);
        DpsHands.MilkHeld = (k, sides) => Milking.Held(k, sides);
        PenisSoft.BreastHands = () =>
        {
            var held = new List<(nint, nint)>(4);
            for (var k = 0; k < 4; k++)
                if (Milking.Helping(k) is { } hand) held.Add((hand.On, hand.By));
            return held;
        };
        // A hug brings the body to its hands here: after any kiss or lick has asked for the legs, before they're held.
        Hug = new Body.Dps.Hug(Dps, BodySync, DpsHands);
        BodyPipeline.Register(Body.BodySlot.OralTits, DpsHands.HugReach);
        BodyPipeline.Register(Body.BodySlot.OralTits, BodyCrouch.AfterLeans);
        // Limp limbs: after the hands, the leans and the kneels, so a part hangs from where those left the body, and
        // before the bend and the reactions, which then see the limbs where they hang.
        Limp = new Body.Limp.Limp(Configuration, BodySync, DpsHands, DpsState, ShaftTouches, () => DpsLineUp.Busy);
        // Its penis goes before the soft penis and the hands, as in S&G: a hand takes it where it hangs.
        BodyPipeline.InsertBefore(Body.BodySlot.SoftPenis, PenisSoft, Limp.Shaft);
        BodyPipeline.Register(Body.BodySlot.OralTits, Limp);
        BodyPipeline.Register(Body.BodySlot.Bend, new Body.Dps.DpsBend(DpsState, BodyRegistry, actor => Dps.KnotOf(actor), HoleFit));
        Reactions = new Body.Reactions.BodyReactions(Configuration, DpsState, () => Dps.PartnerActor, BodySync, BodyPipeline);
        var faceBones = new Body.Reactions.FaceBones();
        Faces = new Body.Reactions.Faces(Reactions, faceBones) { SkinOf = BodyRegistry.SkinOf };
        DroolPicker = new Body.Reactions.DroolPicker(Configuration, Faces, BodyRegistry);
        BodyPipeline.Register(Body.BodySlot.BellyJiggle, new Body.Reactions.Jiggle(Reactions));
        BodyPipeline.Register(Body.BodySlot.Faces, Faces);
        // First in its slot: a fingering hand back on the hips it's in, once everything that moves a body has.
        BodyPipeline.Register(Body.BodySlot.MouthHoles, DpsHands.Follow);
        BodyPipeline.Register(Body.BodySlot.MouthHoles, DpsHands.Help);
        BodyPipeline.Register(Body.BodySlot.MouthHoles, new Body.Reactions.MouthFace(Reactions, faceBones));
        BodyPipeline.Register(Body.BodySlot.MouthHoles, new Body.Reactions.HoleOpen(Reactions, HoleFit));
        // Last of the slot: the resting hands are solved on both bodies as everything before left them.
        DpsRest = new Body.Dps.DpsRest(Configuration, DpsState, DpsHands, BodySync, ApeBodies);
        BodyPipeline.Register(Body.BodySlot.MouthHoles, DpsRest);
        PenisSoft.Reactions = Reactions;
        BodySounds = new Body.Sounds.BodySounds(Configuration, DpsState, Reactions, Oral, actor => Dps.WhoseOf(actor), BodySync);
        // A tap landing: a soft slap where it lands, and their moan (S&G's PatHit).
        DpsHands.Tapped += (giver, _, hard, at) =>
        {
            BodySounds.Play(Body.Sounds.BodySound.Impact, at, 0.2f + 0.3f * hard);
            BodySounds.MoanImpact(giver, 0.3f + 0.5f * hard);
        };
        // The climax: last in the frame. The eyes, the body's waves, then the shaft's throbs; the cum is stepped right after
        // the pipeline (the tip as it throbs, the skin as everything left it) and drawn by the stand-ins after that.
        CumStage = new Body.Climax.CumStage(Configuration, BodyRegistry, StandIns, actor => Dps.WhoseOf(actor), BodySync) { Members = () => BodySync.MemberActors };
        BodyClimax = new Body.Climax.BodyClimax(Reactions, (actor, side) => DpsHands.ModeOf(actor, side) != 0, BodySounds.MoanImpact);
        var shaftClimax = new Body.Climax.ShaftClimax(CumStage, Reactions);
        CumEyes = new Body.Climax.CumEyes(Configuration, Reactions, faceBones, CumStage);
        SoloClimax = new Body.Climax.SoloClimax(DpsState, BodyRegistry, Reactions, BodySync, DpsHands, () => Dps.PartnerActor, () => Milking.SelfOn);
        // Keep this order: the eyes; the build-up of a climax of one's own, then the body's waves (both move the body
        // under the hands); the shaft leant after its owner's own hand; the throbs; every stroking hand put back on its
        // shaft as it ended up (the cum stage reads the tip right after the pipeline); the cum on the lips.
        BodyPipeline.Register(Body.BodySlot.Climax, CumEyes);
        BodyPipeline.Register(Body.BodySlot.Climax, SoloClimax);
        BodyPipeline.Register(Body.BodySlot.Climax, BodyClimax);
        BodyPipeline.Register(Body.BodySlot.Climax, DpsHands.Lift);
        BodyPipeline.Register(Body.BodySlot.Climax, shaftClimax);
        BodyPipeline.Register(Body.BodySlot.Climax, DpsHands.Grips);
        BodyPipeline.Register(Body.BodySlot.Climax, MouthCum);
        BodyClimax.Moved = DpsHands.NoteMoved;
        BodyClimax.SelfFingering = DpsHands.SelfFingering;
        shaftClimax.Moved = DpsHands.NoteMoved;
        DpsHands.Aiming = actor => CumStage.AimTarget(actor, out _);
        DpsSpeed = new Body.Dps.DpsSpeed(Dps, DpsState, BodySync);
        RealToys = new Toys.RealToys(Configuration, DpsState, Reactions);
        // Slaps: on top of the jiggle, each part on S&G's own spring.
        Slaps = new Body.Slaps.Slaps(Configuration, BodySync, DpsState, ShaftTouches, BodySounds, DpsHands, () => SlapPartner())
        {
            HasPenis = actor => BodyRegistry.HasPenis(actor),
            Registry = BodyRegistry,
            Motion = bodyMotion,
        };
        BodyPipeline.Register(Body.BodySlot.BellyJiggle, Slaps);
        Slaps.Landed += RealToys.Slapped;
        Slaps.Pick = actor =>
        {
            if (BodySync.MemberOf(actor) is { } member) PairingState.Focus(member);
        };
        Undress = new Body.Undress.Undress(Configuration, BodySync, Slaps, RemotePartner);
        Climax = new Body.Climax.ClimaxService(BoneStage, DpsState, Dps, BodyRegistry, CumStage, BodyClimax, shaftClimax, CumEyes, PenisSoft, Reactions,
            BodySounds, BodySync) { Solo = SoloClimax, Speed = DpsSpeed };
        DpsSpeed.SequenceOn = () => Climax.SequenceOn;
        SoloClimax.Come = (shaft, body) => Climax.ComeSolo(shaft, body);
        DpsHands.SoloSpeed = SoloClimax.StrokeSpeed;
        DpsHands.SoloHold = SoloClimax.HoldPhase;
        DpsHands.ShaftComing = actor => Climax.ShaftThrobbing(actor);
        Oral.SequenceSpeed = () => Climax.SequenceSpeed;
        Oral.ComingInside = actor => Climax.ShaftComingInside(actor);
        CumStage.Cum.Throb += (actor, _, _, _) => BodySounds.Throb(actor, CumStage.Tip(actor, out var tip, out _) ? tip : null);
        Fluids = new Body.Fluids.Fluids(Configuration, BodyRegistry, StandIns, CumStage, DpsState, Dps, Reactions, BodySync, () => Climax.FromHeart);
        BodyClimax.Started += Fluids.BodyCame;
        // The toy remote: its toys are placed by the cum's stage after the fluids.
        ToyRemote = new Body.Remote.ToyRemote(Configuration, BodySync, RemotePartner, () => PairingState.Active);
        WornToys = new Body.Remote.WornToyStage(Configuration, BodyRegistry, StandIns, CumStage, Dps, DpsState, Reactions, BodySounds, ToyRemote, DpsHands);
        // The Toybox: its toys are placed last, in the hands as the frame left them.
        Toybox = new Body.Toybox.Toybox(Configuration, BodyRegistry, StandIns, CumStage, Dps, DpsState, BodySync, DpsHands, WornToys, RemotePartner, () => PairingState.Active);
        // Each climax, of a body or a shaft, goes through the face and the voice on its own clock (S&G's FaceClimax).
        BodySounds.Faces = Faces;
        Kiss.Sound = (at, loud) => BodySounds.Play(Body.Sounds.BodySound.Kiss, at, loud, Body.Sounds.BodySounds.HeardWithin(Configuration.MouthFar, 10f));
        Fluids.Faces = Faces;
        BodyClimax.Started += actor =>
        {
            Faces.NoteClimax(actor, false);
            BodySounds.MoanPeak(actor, true);
        };
        Climax.ShaftCame += (actor, _) =>
        {
            Faces.NoteClimax(actor, true);
            BodySounds.MoanPeak(actor, false);
        };
        Climax.ShaftCame += Fluids.ShaftCame;
        Climax.ShaftCame += MouthCum.ShaftCame;
        Fluids.PeeInMouth = MouthCum.TookPee;
        Climax.Cleaned += MouthCum.Cleaned;
        Climax.Cleaned += Fluids.Cleaned;
        // Washing off and drying: each screen sees the water for itself, so nothing is sent; a body left clean (or just
        // wetted) gets what a clean-up ends, and the player a line once the last of it is off them.
        // Seen by others: watched bodies are followed by the cum stage too. Their events reach the stages through
        // BodySync.OnWatched and AddSharedState only, which is the whole list of what a watched player can do here.
        BodySharing.WatchedChanged = bodies => CumStage.Watched = bodies;
        CumStage.Wash = new Body.Wash.WashWatch(Configuration);
        CumStage.CameClean += (actor, cause) =>
        {
            Climax.CleanedBy(actor);
            if (actor != (ObjectTable.LocalPlayer?.Address ?? 0)) return;
            var line = cause switch
            {
                Body.Climax.CleanCause.Water => "You rinsed clean in the water.",
                Body.Climax.CleanCause.Bath => "You rinsed clean in the bath.",
                Body.Climax.CleanCause.Rain => "The rain washed you clean.",
                _ => null,
            };
            if (line != null) ChatGui.Print($"[PoseKit] {line}");
        };
        TitsStroke.Coming = actor => Climax.Coming(actor);
        Climax.ComeLater = TitsStroke.ComeLater;
        ClimaxBar = new Windows.ClimaxBar(this);
        FluidSpotPick = new Windows.FluidSpotPick(this);
        ApplyUiHide();
        BoneStage.Add(BodyPipeline);
        BoneStage.Add(CumStage);
        BoneStage.Add(StandIns);
        LoopSync = new PartnerLoopSync(this);
        LineUp = new LineUpService(this);
        SeatPlacement = new SeatPlacement(this);
        SeatSnapMemory = new SeatSnapMemory(PluginInterface.GetPluginConfigDirectory());
        PairingTags = new PairingTagService(PluginInterface.GetPluginConfigDirectory(), PenumbraIpc.TryGetModDirectory, () => PenumbraIpc.TryGetModList()?.Keys);
        if (PairingTags.LoadFailed)
            ChatGui.PrintError("[PoseKit] Couldn't read your pairing tags, so they're off for now. The file is kept as pairing-tags.json.bad.");
        RecentPlays = new RecentPlays(PluginInterface.GetPluginConfigDirectory());
        PlayVerifier = new PlayVerifier(PenumbraIpc);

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
        // Another member is about to be picked: what is held with the one picked until now is let go of first, while
        // they are still the one told. A DPS and the toy remote stay with the member they began with.
        PairingState.FocusChanging += () =>
        {
            if (Hug.On) Hug.Toggle();
            if (Milking.PartnerOn) Milking.TogglePartner();
            Slaps.LetGoAll();
        };

        ConfigWindow = new ConfigWindow(this);
        MainWindow = new MainWindow(this);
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
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(WelcomeWindow);
        WindowSystem.AddWindow(ChangelogWindow);
        WindowSystem.AddWindow(QuickLibraryWindow);
        WindowSystem.AddWindow(LibraryChipWindow);
        ShareWindow = new ShareWindow(this);
        WindowSystem.AddWindow(ShareWindow);
        DpsWindow = new DpsWindow(this);
        WindowSystem.AddWindow(DpsWindow);
        RemoteWindow = new Windows.RemoteWindow(this);
        WindowSystem.AddWindow(RemoteWindow);
        CompanionsWindow = new Windows.CompanionsWindow(this);
        WindowSystem.AddWindow(CompanionsWindow);
        ToyboxWindow = new Windows.ToyboxWindow(this);
        WindowSystem.AddWindow(ToyboxWindow);
        Undress.Asked += PairingAlerts.Alert;
        ToyRemote.Asked += () =>
        {
            RemoteWindow.IsOpen = true;
            PairingAlerts.Alert();
        };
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
                          "/posekit hug → Put both arms round your partner; again lets go.\n" +
                          "/posekit kiss → A short kiss on your partner's lips.\n" +
                          "/posekit limp → Limp limbs on or off (the parts are picked in the settings).\n" +
                          "/posekit companions [add|clear] → Companions: characters of your own beside you, on your screen only, for every body feature.\n" +
                          "/posekit toybox [motion|stop] → The Toybox: a toy in each hand, moved in and out of a spot; motion starts or stops it, stop puts them away.\n" +
                          "/posekit remote [stop] → The toy remote: buzz your partner's worn toys or your own; stop ends every remote.\n" +
                          "/posekit slap → Slap on or off: click a ring to slap it, hold and drag to grab it, hold on skin to rest a hand.\n" +
                          "/posekit undress → Take off what's worn where your hand is (your partner is asked). Needs Glamourer.\n" +
                          "/posekit redress [partner] → Put back what was taken off you, or ask your partner to dress again.\n" +
                          "/posekit speed <0-400> → How fast the DPS's animation plays for both of you.\n" +
                          "/posekit toys on|off|stop → Your own toys through Intiface Central; stop zeroes them at once.\n" +
                          "/posekit lineup → Stand on your partner's spot, facing their way, in the pose you're in.\n" +
                          "/posekit dps → Open the DPS window: what's running, and the spots to start, switch or stop one.\n" +
                          "/posekit climax → In a DPS, you both come (the climax bar's Climax). Otherwise you come.\n" +
                          "/posekit cum [aim|clean|cleanall] → Come alone, aimed at a click, or clean the cum off you or off your screen.\n" +
                          "/posekit pushout → Push out what was come in you (the climax bar's Push out).\n" +
                          "/posekit milk → Shoot milk (with \"Breast milk squirt climax\" on).\n" +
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
        // The stand-in is queued for removal after the next draw, then the stage unhooks and runs what's queued now.
        BoneTest.Stop();
        StandInTest.Dispose();
#endif
        Companions.Dispose();
        Body.Bodies.Forget();
        SpotEditor.FadeOff();
        KissFace.Release();
        RealToys.Dispose();
        Climax.Dispose();
        DpsSpeed.Restore(ObjectTable.LocalPlayer?.Address ?? 0, Dps.PartnerActor);
        Dps.Dispose();
        Body.BodySpots.MouthMiddle = null;
        DpsLineUp.Cancel();
        DpsLineUp.Update();
        BodySharing.Dispose();
        BodySync.Dispose();
        StandIns.Dispose();
        ApeBodies.Clear();
        BoneStage.Dispose();
        BodySounds.Dispose();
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
        MainWindow.Dispose();
        WelcomeWindow.Dispose();
        ChangelogWindow.Dispose();
        ShareWindow.Dispose();
        QuickLibraryWindow.Dispose();
        LibraryChipWindow.Dispose();
        LineUp.Dispose();
        LoopSync.Dispose();
        EmoteSync.Dispose();
        Input.WheelHook.Stop();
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
        LoopSync.Tick();
        BodySync.Tick();
        Companions.Tick();
        Bodies.Tick();
        BodySharing.Tick();
        Dps.Tick();
        DpsRestart.Tick();
        DpsHands.Tick();
        TitsStroke.Tick();
        BodyCrouch.Tick(BodyPipeline);
        DpsRates.Tick();
#if DEBUG
        Windows.BodyOralTests.Tick(this);
        ApeTest.Tick();
#endif
        DpsRest.Tick();
        ApeBodies.Tick();
        Reactions.Tick();
        Climax.Tick();
        LickClean.Tick(BodyPipeline);
        RubClean.Tick(BodyPipeline);
        Hug.Tick(BodyPipeline);
        Faces.LocalTargeting = TargetManager.Target != null;
        Kiss.Tick(BodyPipeline);
        kissing.Clear();
        Kiss.Kissers(kissing);
        KissFace.Tick(kissing);
        // A drool spot being picked: the face is posed for it, in a DPS or not.
        if (Faces.Pick is { } droolPick) BodyPipeline.Want(droolPick.Actor);
        Milking.Tick(BodyPipeline);
        MouthCum.Tick(BodyPipeline);
        BodyClimax.Tick(BodyPipeline);
        SoloClimax.Tick(BodyPipeline, ObjectTable.LocalPlayer?.Address ?? 0);
        CumEyes.Tick(BodyPipeline);
        {
            var me = ObjectTable.LocalPlayer;
            var partner = Dps.PartnerActor;
            if (partner == 0 && me != null && PairingState.Active) partner = PartnerFinder.Find(PairingState, me)?.Address ?? 0;
            CumStage.Tick(me?.Address ?? 0, partner, BodyPipeline);
            Fluids.Tick(me?.Address ?? 0, partner, BodyPipeline);
            Limp.Tick(me?.Address ?? 0, partner, BodyPipeline);
            Slaps.Tick(BodyPipeline);
            ToyRemote.Tick(me?.Address ?? 0);
            WornToys.Tick(BodyPipeline);
            Toybox.Tick(me?.Address ?? 0, BodyPipeline);
            DpsSpeed.Tick(me?.Address ?? 0, partner);
            RealToys.Tick(me?.Address ?? 0);
        }
        BodySounds.Tick();
        ShaftCollide.Tick();
        HoleFit.Tick();
        if (BodyPipeline.Active && !BoneStage.Running && !boneStageTried)
        {
            boneStageTried = true;
            BoneStage.Start();
        }
        PlayVerifier.Tick();
        StandIns.Tick();
#if DEBUG
        PaceSpike.Tick();
        BoneTest.Tick();
        StandInTest.Tick();
#endif
        BoneStage.Tick();
        QuickActions.Tick();
        Screen.Update(PairingState.PendingInvite, CoupleRelayInbox.Pending,
            ShareInbox.NeedsAnswer && ShareInbox.Current is { } share ? (share.Offer.Id, share.Stage) : null,
            ShareNotice.Pending ? true : null);
        InfoBar.Tick();
    }

    /// How high a body is drawn above where it stands (model, m): a heels plugin's lift for its shoes (S&amp;G's
    /// HeelsLiftModel). None while lined up for a DPS (that's what moved them), our own offset taken off, and none past
    /// 0.2 m: more is someone put up on something on purpose.
    private unsafe float HeelsLift(Body.Body body)
    {
        var actor = body.Actor;
        if (actor == 0) return 0f;
        var obj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)actor;
        if (obj->DrawObject == null) return 0f;
        var lift = obj->DrawObject->Object.Position.Y - obj->Position.Y;
        if (actor == (ObjectTable.LocalPlayer?.Address ?? 0))
        {
            if (DpsLineUp.Busy) return 0f;
            if (OffsetEngine.Active) lift -= OffsetEngine.DesiredOffset.Position.Y;
        }
        else if (DpsLineUp.Holds(actor)) return 0f;
        if (!float.IsFinite(lift) || lift <= 0.002f || lift > 0.2f) return 0f;
        return lift / MathF.Max(body.RootScale.Y, 0.05f);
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
        LibraryIndex = Library.LibraryIndex.Build(DiscoveredPoses);
        LibraryIndexVersion++;
        PairingTags.Rebuild(LibraryIndex);
        AnimationClaims.Rebuild(PenumbraIpc.TryGetModDirectory(), PenumbraIpc.TryGetModList()?.Keys.ToList() ?? []);
        Log.Debug($"[PoseKit] Library index: {LibraryIndex.Count} entries, {LibraryIndex.Count(e => e.IsCouple)} couple.");
    }

    /// The heart can be set to stay when the game's UI is hidden. Dalamud hides everything of a plugin's with it unless
    /// told not to, so with that setting PoseKit hides the rest itself (<see cref="DrawInterface"/>).
    public void ApplyUiHide()
    {
        PluginInterface.UiBuilder.DisableUserUiHide = Configuration.ClimaxHeart && !Configuration.HeartHideWithUi;
        // The DPS and Companions windows pose scenes in GPose; hiding the game's interface still hides them all.
        PluginInterface.UiBuilder.DisableGposeUiHide = Configuration.ShowInGpose;
    }

    private void DrawInterface()
    {
        if (Screen.Cleared) return;
        if (GameGui.GameUiHidden)
        {
            if (PluginInterface.UiBuilder.DisableUserUiHide) ClimaxBar.Draw();
            return;
        }
        // Before the windows, so the gizmo overlay sits behind them.
        OffsetGizmo.Draw(this);
#if DEBUG
        Windows.BodyTestsPanel.DrawMarkers(this);
        ApeTest.Draw();
#endif
        WindowSystem.Draw();
        // After the windows: the settings say which spots are open this frame.
        SpotEditor.Draw();
        DroolPicker.Draw();
        Slaps.Draw();
        Undress.Draw();
        FluidSpotPick.Draw();
        ClimaxBar.Draw();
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

    /// In a group, targeting a member picks them. Only as the target changes, so a pick made another way stands; a
    /// companion picked in the DPS row stays picked.
    private void PickTargetedMember()
    {
        if (!Configuration.PickByTarget || !PairingState.IsGroup) return;
        var target = TargetManager.Target;
        var address = target?.Address ?? 0;
        if (address == targetSeen) return;
        targetSeen = address;
        if (target is not IPlayerCharacter player || Bodies.With != 0) return;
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

        if (string.Equals(splitArgs[0], "dps", StringComparison.OrdinalIgnoreCase))
        {
            ToggleDps();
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

        if (string.Equals(splitArgs[0], "hug", StringComparison.OrdinalIgnoreCase))
        {
            Hug.Toggle();
            return;
        }

        if (string.Equals(splitArgs[0], "kiss", StringComparison.OrdinalIgnoreCase))
        {
            Kiss.Toggle();
            return;
        }

        if (string.Equals(splitArgs[0], "toys", StringComparison.OrdinalIgnoreCase))
        {
            var what = splitArgs.Length == 2 ? splitArgs[1] : "";
            if (string.Equals(what, "stop", StringComparison.OrdinalIgnoreCase)) RealToys.Panic("/posekit toys stop");
            else if (string.Equals(what, "on", StringComparison.OrdinalIgnoreCase)) RealToys.TurnOn();
            else if (string.Equals(what, "off", StringComparison.OrdinalIgnoreCase))
            {
                Configuration.ToysOn = false;
                Configuration.Save();
                ChatGui.Print("[PoseKit] Toys off.");
            }
            else ChatGui.Print($"[PoseKit] Toys: {RealToys.Status}. /posekit toys on, off or stop.");
            return;
        }

        if (string.Equals(splitArgs[0], "speed", StringComparison.OrdinalIgnoreCase))
        {
            var why = DpsSpeed.WhyNot(ObjectTable.LocalPlayer?.Address ?? 0, Dps.PartnerActor);
            if (why != null) ChatGui.PrintError($"[PoseKit] {why}");
            else if (splitArgs.Length == 2 && float.TryParse(splitArgs[1].TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var percent))
            {
                DpsSpeed.Set(percent / 100f);
                ChatGui.Print($"[PoseKit] DPS speed {DpsSpeed.Value * 100f:0}%.");
            }
            else ChatGui.Print($"[PoseKit] DPS speed is {DpsSpeed.Value * 100f:0}%. /posekit speed 150 sets it (0 to 400).");
            return;
        }

        if (string.Equals(splitArgs[0], "undress", StringComparison.OrdinalIgnoreCase))
        {
            // "hand": the old way, the piece under the hand placed last.
            if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "hand", StringComparison.OrdinalIgnoreCase)) Undress.TakeOffUnderHand();
            else Undress.BeginPick(false);
            return;
        }

        if (string.Equals(splitArgs[0], "redress", StringComparison.OrdinalIgnoreCase))
        {
            if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "partner", StringComparison.OrdinalIgnoreCase)) Undress.DressAgain(true);
            else if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "all", StringComparison.OrdinalIgnoreCase)) Undress.DressAgain(false);
            else Undress.BeginPick(true);
            return;
        }

        if (string.Equals(splitArgs[0], "companions", StringComparison.OrdinalIgnoreCase) || string.Equals(splitArgs[0], "companion", StringComparison.OrdinalIgnoreCase))
        {
            if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "add", StringComparison.OrdinalIgnoreCase)) Companions.Add();
            else if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "clear", StringComparison.OrdinalIgnoreCase)) Companions.RemoveAll("removed by command");
            else CompanionsWindow.IsOpen = true;
            return;
        }

        if (string.Equals(splitArgs[0], "toybox", StringComparison.OrdinalIgnoreCase))
        {
            if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "stop", StringComparison.OrdinalIgnoreCase)) Toybox.PutAway();
            else if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "motion", StringComparison.OrdinalIgnoreCase)) Toybox.ToggleMotion();
            else ToyboxWindow.IsOpen = true;
            return;
        }

        if (string.Equals(splitArgs[0], "remote", StringComparison.OrdinalIgnoreCase))
        {
            if (splitArgs.Length > 1 && string.Equals(splitArgs[1], "stop", StringComparison.OrdinalIgnoreCase)) ToyRemote.StopAll();
            else RemoteWindow.IsOpen = true;
            return;
        }

        if (string.Equals(splitArgs[0], "slap", StringComparison.OrdinalIgnoreCase))
        {
            Slaps.Toggle();
            return;
        }

        if (string.Equals(splitArgs[0], "limp", StringComparison.OrdinalIgnoreCase))
        {
            Limp.Toggle();
            return;
        }

        if (string.Equals(splitArgs[0], "lineup", StringComparison.OrdinalIgnoreCase))
        {
            LineUp.Press();
            return;
        }

        if (string.Equals(splitArgs[0], "climax", StringComparison.OrdinalIgnoreCase))
        {
            if (Climax.Available) Climax.Heart();
            else ChatGui.Print("[PoseKit] Can't now.");
            return;
        }

        if (string.Equals(splitArgs[0], "pushout", StringComparison.OrdinalIgnoreCase))
        {
            if (!Climax.Available || !Fluids.PushOut()) ChatGui.Print("[PoseKit] Nothing to push out now.");
            return;
        }

        if (string.Equals(splitArgs[0], "milk", StringComparison.OrdinalIgnoreCase))
        {
            if (!Climax.Available || !Fluids.ShootMilk()) ChatGui.Print("[PoseKit] Can't now: turn on \"Breast milk squirt climax\" (Settings, Body, Fluids) and \"Show cum\".");
            return;
        }

        if (string.Equals(splitArgs[0], "cum", StringComparison.OrdinalIgnoreCase))
        {
            if (!Climax.Available) ChatGui.Print("[PoseKit] Can't now.");
            else if (splitArgs.Length == 2 && string.Equals(splitArgs[1], "aim", StringComparison.OrdinalIgnoreCase)) ClimaxBar.BeginAim();
            else if (splitArgs.Length == 2 && string.Equals(splitArgs[1], "clean", StringComparison.OrdinalIgnoreCase)) Climax.CleanUp();
            else if (splitArgs.Length == 2 && string.Equals(splitArgs[1], "cleanall", StringComparison.OrdinalIgnoreCase)) Climax.CleanAll();
            else Climax.ComeAlone();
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
        if (string.Equals(splitArgs[0], "apetest", StringComparison.OrdinalIgnoreCase))
        {
            ApeTest.Toggle();
            return;
        }

        if (string.Equals(splitArgs[0], "bonetest", StringComparison.OrdinalIgnoreCase))
        {
            BoneTest.Command(splitArgs.Length == 2 && string.Equals(splitArgs[1], "bend", StringComparison.OrdinalIgnoreCase)
                ? Body.BoneTest.Mode.Bend
                : BoneTest.Active ? null : Body.BoneTest.Mode.Spine);
            return;
        }

        if (string.Equals(splitArgs[0], "standintest", StringComparison.OrdinalIgnoreCase))
        {
            StandInTest.Command();
            return;
        }

        if (string.Equals(splitArgs[0], "fluidtest", StringComparison.OrdinalIgnoreCase))
        {
            System.Numerics.Vector3? colour = null;
            if (splitArgs.Length == 2 && splitArgs[1].TrimStart('#') is { Length: 6 } hex &&
                uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
                colour = new System.Numerics.Vector3((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f);
            StandInTest.FluidCommand(colour);
            return;
        }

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
    public void ToggleMainUi() => ToggleWindow(MainWindow);
    public void ToggleQuickLibrary() => ToggleWindow(QuickLibraryWindow);
    public void ToggleDps() => ToggleWindow(DpsWindow);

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
