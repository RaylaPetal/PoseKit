using Dalamud.Configuration;
using System;
using System.Collections.Generic;
using PoseKit.Presets;

namespace PoseKit;

public class CharacterPoseConfig
{
    public List<NamedPose> Presets = new();
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    public bool HasSeenWelcome { get; set; }

    /// The ChangelogWindow.ChangelogId last shown, so each changelog opens once after an update.
    public string LastSeenChangelog { get; set; } = "";

    /// Keyed by home world row ID, then character name.
    public Dictionary<uint, Dictionary<string, CharacterPoseConfig>> Characters { get; set; } = new();

    /// Mod directories to scan for poses.
    public HashSet<string> SelectedPenumbraMods { get; set; } = new();

    /// Starred animations (mod options), as "modDirectory|groupName|optionName". See Library.Favorites.
    public HashSet<string> FavoriteOptions { get; set; } = new();

    /// Penumbra sort-folder the mod picker is limited to; empty means all mods.
    public string PenumbraFolderFilter { get; set; } = "";

    /// Apply the offset through SimpleHeels instead of directly. See SimpleHeelsBridge.
    public bool BridgeOffsetToSimpleHeels { get; set; }

    /// The bridge is auto-enabled only the first time SimpleHeels is seen, so turning it off sticks.
    public bool HasOfferedSimpleHeelsBridge { get; set; }

    public PoseKit.Bones.BodyPart BoneAlignSelf { get; set; } = PoseKit.Bones.BodyPart.Penis;
    public PoseKit.Bones.BodyPart BoneAlignPartner { get; set; } = PoseKit.Bones.BodyPart.Vagina;

    /// Distance short of contact Bone Align stops at, in yalms.
    public float BoneAlignGap { get; set; } = 0.02f;

    /// Align turns this player to face the partner's way first, on the assumption that couple
    /// animations are authored with both characters facing the same direction.
    public bool BoneAlignFaceSameWay { get; set; } = true;

    /// Auto-align remembered animations while paired. Manual aligns are remembered either way.
    public bool AutoAlignFromMemory { get; set; } = true;

    /// The small on-screen button that opens the quick library.
    public bool ShowLibraryChip { get; set; } = true;

    /// Hides the library chip even while paired, for players who only use /posekit lib or the main window.
    public bool NeverShowLibraryChip { get; set; }

    /// Opens the quick library each time the character sits or lies down.
    public bool OpenLibraryWhenSeated { get; set; } = true;

    /// Stick figure previews on the quick library's tiles, sampled from the animation files.
    public bool LibraryPreviews { get; set; } = true;

    /// The width a library tile aims for, before the interface scale. Ctrl and the wheel change it.
    public float LibraryTileSize { get; set; } = 150f;

    /// Scenes the player put together from two animations. See Library.Mix.
    public System.Collections.Generic.List<PoseKit.Library.Mix> Mixes { get; set; } = [];

    /// Animations to play one after the other. See Library.Playlist.
    public System.Collections.Generic.List<PoseKit.Library.Playlist> Playlists { get; set; } = [];

    /// A chat sound when a partner's invite, pick or offer arrives, since chat lines scroll away unnoticed.
    public bool PairingAlertSound { get; set; } = true;

    /// Which of the game's chat sounds (&lt;se.1&gt; to &lt;se.16&gt;) the alert plays.
    public int PairingAlertSoundId { get; set; } = 2;

    /// Sends pairing lines through the SimpleHeels sync outbox to a loaded, synced partner instead of a tell (no chat,
    /// no tell spacing). 3.1.x's relay key and remembered partners aren't properties any more, so they're dropped from the
    /// file on the next save.
    public bool SyncTransport { get; set; } = true;

    /// A pairing lasts until someone unpairs: kept per character ("Name@World") between sessions, and a member who
    /// goes silent is away instead of out (Pairing/PairingKeeper).
    public bool KeepPairings { get; set; } = true;
    public System.Collections.Generic.Dictionary<string, Pairing.SavedPairing> SavedPairings { get; set; } = new(System.StringComparer.OrdinalIgnoreCase);

    /// Players ("Name@World") whose invites and lines are ignored.
    public System.Collections.Generic.List<string> BlockedPlayers { get; set; } = [];

    /// In a group, targeting a member makes them the one the things done with one partner are with.
    public bool PickByTarget { get; set; } = true;

    /// Matches the partner's loop to this player's on this screen after each paired play, and keeps it matched.
    public bool SyncLoopsAfterPlay { get; set; } = true;

    /// The optional keys, by the action's ID (QuickActions). Text rather than an enum, so a file written by a newer version
    /// with more actions still loads.
    public Dictionary<string, PoseKit.Input.KeyCombo> QuickKeys { get; set; } = new();

    /// Shows whether the player is paired in the game's server info bar.
    public bool ShowInfoBar { get; set; }

    /// Holds the character still during a pose PoseKit started, since one stray movement key ends a
    /// pose that may have taken placing, offsetting and aligning to set up.
    public bool LockMovementWhilePosing { get; set; } = true;

    /// A move/rotate gizmo on the character's root, shown below the live-offset sliders' toggle.
    public bool ShowOffsetGizmo { get; set; }

    public PoseKit.Windows.OffsetGizmoMode OffsetGizmoMode { get; set; } = PoseKit.Windows.OffsetGizmoMode.Move;

    /// Held to rotate with the gizmo without leaving the character for the radio buttons; never
    /// changes OffsetGizmoMode. None turns it off for players who type capitals mid-pose and mind.
    public PoseKit.Windows.GizmoHoldKey OffsetGizmoRotateKey { get; set; } = PoseKit.Windows.GizmoHoldKey.Shift;

    public PoseKit.Library.LibraryTypeFilter LibraryTypeFilter { get; set; } = PoseKit.Library.LibraryTypeFilter.All;

    /// Where to get each mod (mod directory → http/https URL), set by the player. Sent with a share and used whenever a
    /// direct transfer isn't possible; takes precedence over anything found in the mod's meta.json.
    public Dictionary<string, string> ModDownloadLinks { get; set; } = new();

    /// Lets the paired partner offer mods. Off means offers are ignored and the partner is told so.
    public bool AcceptModShares { get; set; } = true;

    /// Maps the share's UDP port on the router (UPnP/NAT-PMP) while a transfer runs, which connects more pairs.
    public bool OpenRouterPort { get; set; } = true;

    /// The player agreed that a direct connection shows the partner their IP address. Asked once, before the first one.
    public bool AcceptedDirectConnectNotice { get; set; }

    /// The player agreed to the sharing rules (no paid, private or no-redistribution mods). Asked before the first share.
    public bool AcceptedShareTerms { get; set; }

    /// The Penumbra sort folder a received mod was last installed into ("" = top level), offered first next time.
    public string ShareInstallFolder { get; set; } = "";

    /// What a play with the partner does about a Slappy & Grabby DPS.
    public Slappy.SlappyWithPlay SlappyWithPlay { get; set; } = Slappy.SlappyWithPlay.Ask;

    /// What was picked for an animation (its PlayContext.Key): "spot:r" theirs into the player's, "spot:g" the player's
    /// into theirs, "-" nothing.
    public Dictionary<string, string> SlappyPlays { get; set; } = new();

    /// The checkbox of 3.5.0.28 to 3.5.0.30, carried over once as SlappyWithPlay.Automatic.
    public bool SlappyStartWithPlay { get; set; }

    /// The player's side of a Slappy & Grabby DPS: theirs into the player's spot (true) or the player's into theirs.
    public bool SlappyReceive { get; set; }

    /// The spot last picked in the Together panel (Slappy & Grabby's numbering).
    public int SlappySpot { get; set; }

    public CharacterPoseConfig GetOrCreateCharacterConfig(uint homeWorldId, string characterName)
    {
        if (!Characters.TryGetValue(homeWorldId, out var byName))
        {
            byName = new Dictionary<string, CharacterPoseConfig>();
            Characters[homeWorldId] = byName;
        }

        if (!byName.TryGetValue(characterName, out var config))
        {
            config = new CharacterPoseConfig();
            byName[characterName] = config;
        }

        return config;
    }

    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
