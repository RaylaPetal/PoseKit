using Dalamud.Configuration;
using System;
using System.Collections.Generic;
using PoseKit.Presets;

namespace PoseKit;

public class CharacterPoseConfig
{
    public List<NamedPose> Presets = new();
}

/// <summary>One hand's settings in a hand DPS as saved (see <see cref="Body.Dps.HandSet"/> for the meanings and ranges).</summary>
public class HandStrokeSettings
{
    public float Speed { get; set; } = 80f;
    public float Amount { get; set; } = 0.6f;
    public int From { get; set; }
    public int Thumb { get; set; }
    public float Left { get; set; }
    public float Up { get; set; }
    public float Thick { get; set; }
    public float FingerLeft { get; set; }
    public float FingerHigh { get; set; }
    public float FingerForward { get; set; }

    public Body.Dps.HandSet ToSet() => new Body.Dps.HandSet(Speed, Amount, From, Thumb, Left, Up, Thick, FingerLeft, FingerHigh, FingerForward).Clamped();
}

/// <summary>One hand's tapping as saved (see <see cref="Body.Dps.TapSet"/>).</summary>
public class HandTapSettings
{
    public int Motion { get; set; }
    public float Speed { get; set; } = 60f;
    public float Strength { get; set; } = 0.5f;
    public float Left { get; set; }
    public float Up { get; set; }
    public float Forward { get; set; }
    public float Turn { get; set; }
    public float Tilt { get; set; }
    public float Roll { get; set; }

    public Body.Dps.TapSet ToSet() => new Body.Dps.TapSet(Motion, Speed, Strength, Left, Up, Forward, Turn, Tilt, Roll).Clamped();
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

    /// DPS (Body/Dps): bending a partner's shaft into a spot. Off: nothing starts, and a partner's start is ignored.
    public bool DpsOn { get; set; } = true;

    /// The DPS row's last choice: this player's genitals ("Mine") or the partner's when the bodies and names don't say.
    public bool DpsRowTop { get; set; } = true;

    /// A knot near the shaft's base that holds inside once pushed in (S&amp;G's defaults: off, 4 cm up, 2.5 cm wide).
    public bool DpsKnot { get; set; }
    public float DpsKnotAt { get; set; } = 4f;
    public float DpsKnotGive { get; set; } = 2.5f;

    /// This player's own pussy, anus and mouth spots (DpsHole.Encode); empty while as they come (Body/SpotEditor).
    public string DpsSpotPussy { get; set; } = "";
    public string DpsSpotAnus { get; set; } = "";
    public string DpsSpotMouth { get; set; } = "";

    /// Off: the penis is always hard. On: it softens when left alone for <see cref="PenisStaysHard"/> minutes.
    public bool PenisRests { get; set; }
    public float PenisStaysHard { get; set; } = 5f;

    /// A soft penis swings as a spring as the body moves (otherwise it only hangs).
    public bool PenisPhysics { get; set; }

    /// The balls hang toward the ground and swing.
    public bool BallPhysics { get; set; } = true;

    // The rest of the soft penis and the balls (Body/Dps/PenisSoft, S&G's settings and defaults).
    /// Kept soft always, touched or used or not.
    public bool PenisPermaSoft { get; set; }
    /// After coming this many times it goes soft a while; the balls draw in for three minutes.
    public bool PenisSoftens { get; set; } = true;
    public int PenisSoftAfterCums { get; set; } = 1;
    public bool BallsShrink { get; set; } = true;
    /// Soft: how far it may swing off where it'd point hard (degrees), and where it's moved to (cm out, cm up).
    public float PenisSwingUp { get; set; } = 40f;
    public float PenisSwingDown { get; set; } = 120f;
    public float PenisSwingSides { get; set; } = 35f;
    public float PenisSoftOut { get; set; }
    public float PenisSoftUp { get; set; }
    /// The most a hard shaft bends off a body, base to tip (degrees).
    public float PenisBendMost { get; set; } = 60f;
    /// How much of the way to the ground the balls hang (%), the most off where they'd hang (degrees), lower when soft (cm).
    public float BallDroop { get; set; } = 85f;
    public float BallDroopMost { get; set; } = 80f;
    public float BallLower { get; set; } = 0.6f;
    /// A pussy or anus opens as wide as what's in it is thick, measured on the skin.
    public bool HolesFit { get; set; } = true;

    /// This player's hands in a hand DPS (Body/Dps/DpsHands, S&amp;G's HandStroke per hand and its defaults); the partner
    /// sees them as set here.
    public HandStrokeSettings HandLeft { get; set; } = new();
    public HandStrokeSettings HandRight { get; set; } = new();
    public HandTapSettings TapLeft { get; set; } = new();
    public HandTapSettings TapRight { get; set; } = new();

    // The arm of a DPS hand, on this screen (S&amp;G's Tuning window and its defaults): the elbow out to the side, down and
    // back, turned (degrees), dropped, how fast it eases; kept against the upper body; kept out of both torsos, the arm
    // taken this thick for it; how much the collarbone helps; the grip's slant (degrees); the palm off the shaft (cm); how
    // snug the measured shaft is taken; the fingers wrapped till they touch; let go past this much of the arm's reach (%)
    // or turned this far away (degrees).
    public float ArmElbowOut { get; set; } = 1f;
    public float ArmElbowDown { get; set; } = 0.5f;
    public float ArmElbowBack { get; set; } = 0.35f;
    public float ArmElbowTurn { get; set; }
    public float ArmElbowDrop { get; set; } = 0.3f;
    public float ArmElbowEase { get; set; } = 6f;
    public bool ArmSteadyElbows { get; set; }
    public bool ArmAvoidBody { get; set; }
    /// PoseKit's own: with no animation playing, the hands of whoever's mouth it is go to the shaft and a thigh.
    public bool OralHands { get; set; } = true;
    /// Free hands resting on the one a DPS is with: 0 not, 1 hips, 2 thighs, 3 butt, 4 breasts (DpsRest.cs, S&G's DpsRestHands).
    public int DpsRestHands { get; set; }
    // The titjob, S&G's: how far the breasts go (0-2), how much the torso bobs (0-3), how much deeper the shaft sits (m),
    // the right breast the other way, and going down to the shaft as it starts.
    public float TitsMove { get; set; } = 0.5f;
    public float TitsBob { get; set; } = 0.25f;
    public float TitsDepth { get; set; }
    public bool TitsMirror { get; set; }
    public bool TitsCrouch { get; set; } = true;
    /// S&amp;G's "Crouch and kneel" for a kiss and "Crouch and kneel to reach" for hands laid on someone (a hug): the
    /// legs take the body to it (off there unless ticked; on here).
    public bool KissCrouch { get; set; } = true;
    public bool KissSounds { get; set; } = true;
    /// Slaps (Body/Slaps): on at all, whether this player can be slapped, how hard (S&G's Strength, 0.1 to 1.5), the
    /// hand swinging in, how loud and how far heard.
    public bool SlapsOn { get; set; } = true;
    public bool SlapMe { get; set; } = true;
    public float SlapStrength { get; set; } = 1f;
    public bool SlapHands { get; set; } = true;
    public float SlapVolume { get; set; } = 1f;
    public float SlapFar { get; set; } = 16f;
    /// Hair hangs again under a head the body features tipped (Body/Hair), as S&G does.
    public bool HairFallOn { get; set; } = true;
    /// Undressing (Body/Undress): this player can undress and be asked to be undressed.
    public bool UndressOn { get; set; } = true;
    public bool HugCrouch { get; set; } = true;
    /// The toy remote (Body/Remote): this player's four worn toys (S&G's RemoteToys, one per kind, filled in by
    /// `WornToys.Mine`), their colour, whether the body trembles with them and how hard (0 to 3), a hand to the
    /// strongest, the motor's sound; and this player's remote as it was last set.
    public bool RemoteToysOn { get; set; } = true;
    public System.Collections.Generic.List<Body.Remote.WornToy> WornToys { get; set; } = [];
    public float WornToyColorR { get; set; } = 1f;
    public float WornToyColorG { get; set; } = 0.22f;
    public float WornToyColorB { get; set; } = 0.62f;
    public bool RemoteToyShake { get; set; } = true;
    public float RemoteToyShakeStrength { get; set; } = 1f;
    public bool RemoteToyHands { get; set; } = true;
    public bool RemoteToySounds { get; set; } = true;

    /// The Toybox (Body/Toybox): a toy in each hand, as this player set each up; whether a partner's toys may go for
    /// this player's spots.
    public bool ToyboxOn { get; set; } = true;
    public bool ToyboxOnMe { get; set; } = true;

    /// PoseKit's windows stay in GPose, where the body features go on with the copies and scenes are posed.
    public bool ShowInGpose { get; set; } = true;
    public Body.Toybox.ToySlot[] ToyboxSlots { get; set; } = [];

    /// Real toys (Toys/): off until turned on; the toy server's address; never stronger than ToysMax; what they follow
    /// and how strong; the toys unticked and each toy's routes, by name. S&G's defaults.
    public bool ToysOn { get; set; }
    public string? ToysUrl { get; set; } = Toys.RealToys.DefaultUrl;
    public float ToysMax { get; set; } = 0.6f;
    public bool ToysImpactsTaken { get; set; } = true;
    public bool ToysImpactsGiven { get; set; }
    public float ToysImpactsStrength { get; set; } = 1f;
    public bool ToysSlapsTaken { get; set; } = true;
    public bool ToysSlapsGiven { get; set; }
    public float ToysSlapsStrength { get; set; } = 0.8f;
    public bool ToysDepthTaken { get; set; } = true;
    public bool ToysDepthGiven { get; set; }
    public float ToysDepthStrength { get; set; } = 0.5f;
    public bool ToysDepthMouth { get; set; } = true;
    public bool ToysDepthTits { get; set; } = true;
    public bool ToysDepthHands { get; set; } = true;
    public System.Collections.Generic.HashSet<string>? ToysDevicesOff { get; set; }
    public System.Collections.Generic.Dictionary<string, Toys.ToyRoute>? ToysRoutes { get; set; }

    /// Limp limbs (Body/Limp): on, which parts (bits, `LimpParts`), the sides left out, how limp each part is (one per
    /// bit, null: as usual) and the style.
    public bool LimpOn { get; set; }
    /// The NPCs near the camera and a cutscene's actors too, on this screen only (S&G's DangleNpcs).
    public bool LimpNpcs { get; set; }
    public int LimpParts { get; set; } = Body.Limp.LimpParts.Usual;
    public int LimpNoLeft { get; set; }
    public int LimpNoRight { get; set; }
    public float[]? LimpStrengths { get; set; }
    public int LimpStyle { get; set; }
    /// A stroking hand's thumb end picked by where the arm comes from (PoseKit's own default; off: the hand's own "Thumb toward").
    public bool HandThumbAuto { get; set; } = true;
    /// Kneeling for a hand DPS (PoseKit's own), as far down as the heights ask. A new name, so the first builds'
    /// HandsCrouch doesn't carry over.
    public bool HandsKneel { get; set; } = true;
    /// PoseKit's own: with no animation playing, the upper body and head move with the hands at work.
    public bool HandsBodyMotion { get; set; } = true;

    /// S&amp;G's "Undo Customize+ on the grabbing arm".
    public bool ArmCancelChanges { get; set; } = true;
    public float ArmClearance { get; set; } = 1f;
    public float ArmShoulderHelp { get; set; } = 0.12f;
    public float ArmGripTilt { get; set; } = 15f;
    public float ArmHandDistance { get; set; }
    public float ArmPenisFit { get; set; } = 1f;
    public bool ArmWrapFingers { get; set; } = true;
    public float ArmLetGoPast { get; set; } = 50f;
    public float ArmFaceAwayAngle { get; set; } = 100f;

    // Climax and cum (Body/Climax, S&amp;G's defaults). The style and the tip are this player's own and sent to the partner;
    // showing cum at all, the eyes and the heart are this screen's.
    public bool CumOn { get; set; } = true;

    /// Sharing (seen-by-others), both on unless the player turns them off: ShareBody publishes what this player's body
    /// does in a SimpleHeels tag everyone synced with them can read; WatchOthers draws what sharing players nearby do,
    /// up to WatchBodiesMost bodies (2 to 12). They were off by default up to 3.5.0.23: SharingOnByDefault says a
    /// config saved back then has been switched over once, after which the player's own choice stands.
    public bool ShareBody { get; set; } = true;
    public bool WatchOthers { get; set; } = true;
    public bool SharingOnByDefault { get; set; } = false;
    public int WatchBodiesMost { get; set; } = 6;

    /// Washing off (after Cummy's): cum rinses off a body that swims, dives or is in a placed bath or shower, and, when
    /// set, outdoors in the rain, a rinse every RainWashMinutes (1 to 10). On this screen, for everyone it draws cum on.
    public bool WashInWater { get; set; } = true;
    public bool WashInRain { get; set; } = false;
    public int RainWashMinutes { get; set; } = 2;

    /// Over time: cum on skin sends a run down the body every CumDripSeconds (10 to 120) a body, and, when set, kept
    /// cum goes once it's CumDryMinutes (5 to 120) old.
    public bool CumDrips { get; set; } = true;
    public int CumDripSeconds { get; set; } = 30;
    public bool CumDries { get; set; } = false;
    public int CumDryMinutes { get; set; } = 30;

    /// Pee (PoseKit's own): the bar's Pee and Aimed pee, and the partner's shown.
    public bool PeeOn { get; set; } = true;
    /// Milking: what the hands do with the breasts (S&amp;G's Grab Tits: 0 each in turn, 1 squeeze, 2 roll, 3 pull, 4 bounce)
    /// and how fast (0.25 to 3).
    public int GrabTitsMode { get; set; }
    public float GrabTitsSpeed { get; set; } = 1f;
    public float CumThickness { get; set; } = 1f;
    public float CumAmount { get; set; } = 2f;
    public float CumDistanceMin { get; set; } = 0.30f;
    public float CumDistanceMax { get; set; } = 1.0f;
    public float CumRopeThickMin { get; set; } = 0.8f;
    public float CumRopeThickMax { get; set; } = 1.0f;
    public bool CumDroplets { get; set; } = true;
    /// Gobs with fingers, thrown-off droplets and uneven ropes; off: smooth blobs and ropes (S&amp;G's CumSplats).
    public bool CumSplats { get; set; } = true;
    public float CumSpread { get; set; } = 0.75f;
    public float CumColorR { get; set; } = 0xD1 / 255f;
    public float CumColorG { get; set; } = 0xD1 / 255f;
    public float CumColorB { get; set; } = 0xD1 / 255f;
    public bool CumEyesClose { get; set; } = true;
    /// Where the shots come out, moved from the shaft's end (cm) and turned (degrees); the F ones for the flaccid shaft.
    public float CumTipAlong { get; set; }
    public float CumTipUp { get; set; } = 0.5f;
    public float CumTipSide { get; set; }
    public float CumTipPitch { get; set; }
    public float CumTipYaw { get; set; }
    public float CumTipAlongF { get; set; }
    public float CumTipUpF { get; set; }
    public float CumTipSideF { get; set; }
    public float CumTipPitchF { get; set; }
    public float CumTipYawF { get; set; }
    // Fluids (S&G's names and defaults).
    public bool SquirtOnClimax { get; set; } = true;
    public bool LactateOnClimax { get; set; }
    public bool MilkDrips { get; set; }
    public bool MilkDripsDps { get; set; }
    public bool PussyDrips { get; set; } = true;
    public bool BellyFills { get; set; } = true;
    /// How big a full belly is drawn on this screen (1: S&amp;G's 22% forward, which hardly shows).
    public float BellyFillSize { get; set; } = 2.5f;
    public float SquirtThickness { get; set; } = 1f;
    public float MilkThickness { get; set; } = 1f;
    public float SquirtAim { get; set; }
    public float SquirtAimSide { get; set; }
    public float MilkAim { get; set; }
    public float MilkAimSide { get; set; }
    public float SquirtPower { get; set; } = 1f;
    public float MilkPower { get; set; } = 1f;
    /// Where squirt and milk come out, clicked on the skin ("x,y,z" in the rest pose; empty: the opening, the nipples).
    public string SquirtSpot { get; set; } = "";
    public string MilkSpot { get; set; } = "";
    public bool ClimaxHeart { get; set; } = true;
    public bool HeartHideWithUi { get; set; } = true;
    public float HeartOpacity { get; set; } = 0.8f;
    public float HeartScale { get; set; } = 1.2f;
    /// Where the heart was left (screen pixels); negative: not placed yet.
    public float HeartX { get; set; } = -1f;
    public float HeartY { get; set; } = -1f;

    public Body.Climax.CumStyle CumStyle() => new Body.Climax.CumStyle(CumThickness, CumAmount, CumDistanceMin, CumDistanceMax, CumRopeThickMin, CumRopeThickMax,
        CumDroplets, CumSpread, new System.Numerics.Vector3(CumColorR, CumColorG, CumColorB), CumSplats).Clamped();

    public Body.Fluids.FluidSet Fluids() => new Body.Fluids.FluidSet(SquirtOnClimax, LactateOnClimax, MilkDrips, MilkDripsDps, PussyDrips, BellyFills,
        SquirtThickness, MilkThickness, SquirtAim, SquirtAimSide, MilkAim, MilkAimSide, SquirtPower, MilkPower).Clamped();

    public Body.Fluids.FluidSpots FluidSpots() => new(Body.Fluids.FluidSpots.FromSaved(SquirtSpot), Body.Fluids.FluidSpots.FromSaved(MilkSpot));

    public Body.Climax.TipSet CumTip() => new Body.Climax.TipSet(CumTipAlong, CumTipUp, CumTipSide, CumTipPitch, CumTipYaw,
        CumTipAlongF, CumTipUpF, CumTipSideF, CumTipPitchF, CumTipYawF).Clamped();

    // Body reactions (Body/Reactions, S&amp;G's defaults): each jiggling part on or off, how strong (1 = 100%) and its style
    // (index into JiggleStyles: Classic, Jello, Soft, Firm, Bouncy, Heavy). Scalars, not S&amp;G's arrays, so a saved file
    // never comes back with the wrong length.
    public bool JiggleBreastsOn { get; set; } = true;
    public float JiggleBreasts { get; set; } = 1f;
    public int JiggleBreastsStyle { get; set; }
    public bool JiggleButtOn { get; set; } = true;
    public float JiggleButt { get; set; } = 1f;
    public int JiggleButtStyle { get; set; }
    public bool JiggleThighsOn { get; set; } = true;
    public float JiggleThighs { get; set; } = 1f;
    public int JiggleThighsStyle { get; set; }

    /// The belly swells with depth while being entered (off by default; up to 1000%).
    public bool BellyOn { get; set; }
    public float Belly { get; set; } = 3f;
    public int BellyStyle { get; set; }
    /// Shaft in (m) where the belly starts to swell, and where it's swollen all the way.
    public float BellyDepthFrom { get; set; } = 0.02f;
    public float BellyDepthTo { get; set; } = 0.15f;

    /// The whole body takes each impact: hips jolt, upper body rocks.
    public bool ReactOn { get; set; } = true;
    public float ReactStrength { get; set; } = 1.5f;

    /// The jaw drops and the lips open round a shaft in the mouth; MouthJaw is degrees, 18 being 100%.
    public bool MouthOpens { get; set; } = true;
    public float MouthJaw { get; set; } = 18f;

    /// The throat bulges deep down, from ThroatDepthFrom to ThroatDepthTo of shaft in the mouth (m).
    public bool ThroatOn { get; set; } = true;
    public float ThroatStrength { get; set; } = 1f;
    public float ThroatDepthFrom { get; set; } = 0.07f;
    public float ThroatDepthTo { get; set; } = 0.13f;

    /// The pussy and anus open round what's in them, and stay open a while after long use or a climax inside.
    public bool PussyOpens { get; set; } = true;
    public float PussyStrength { get; set; } = 1f;
    public bool PussyGapes { get; set; } = true;
    public bool ButtholeOpens { get; set; } = true;
    public float ButtholeStrength { get; set; } = 1f;
    public bool ButtholeGapes { get; set; } = true;

    /// Reactive faces during a DPS, this strong (0 to 1.5).
    public bool FacesOn { get; set; } = true;
    public float FaceStrength { get; set; } = 1f;
    /// An expression style held instead of the reactive faces, taking it and giving it (S&amp;G's ids; 0 Automatic), and
    /// the tongue out with each. The tongue's tip up or down and aside (degrees, 30 either way).
    public int FaceStyle { get; set; }
    public int FaceGiverStyle { get; set; }
    public bool FaceTongue { get; set; }
    public bool FaceGiverTongue { get; set; }
    public float FaceTongueLift { get; set; }
    public float FaceTongueSide { get; set; }
    /// Drool off the tongue's tip or the lip, and where on the face it hangs from when picked (rest pose; zero: unpicked).
    public bool FaceDrool { get; set; }
    public float FaceDroolX { get; set; }
    public float FaceDroolY { get; set; }
    public float FaceDroolZ { get; set; }
    /// The drool's spot as clicked on the lip and on the tongue (the skin's rest pose; zero: where it hangs by itself).
    public float FaceLipRestX { get; set; }
    public float FaceLipRestY { get; set; }
    public float FaceLipRestZ { get; set; }
    public float FaceTongueRestX { get; set; }
    public float FaceTongueRestY { get; set; }
    public float FaceTongueRestZ { get; set; }

    /// This player's mouth on a shaft: the head bobs by itself, so many a minute (10 to 120), between two depths (share of
    /// the shaft, 0.02 to 0.95).
    public bool OralBob { get; set; } = true;
    public float OralBobSpeed { get; set; } = 40f;
    public float OralBobFrom { get; set; } = 0.15f;
    public float OralBobTo { get; set; } = 0.6f;

    /// This player's mouth on a pussy or anus: the head licks by itself, so many a minute (10 to 150), each so long (m,
    /// 0.01 to 0.1), the tongue out, the licks this loud (0 to 2).
    public bool OralLick { get; set; } = true;
    public float OralLickSpeed { get; set; } = 50f;
    public float OralLickLength { get; set; } = 0.04f;
    public bool OralTongue { get; set; } = true;
    public float OralLickVolume { get; set; } = 1f;

    /// The licking mouth this much further off the pussy and the anus (cm, -20 to 20; under 0 pressed in closer).
    public float OralLickGap { get; set; }
    public float OralRimGap { get; set; }

    /// The sounds of a DPS (Body/Sounds), with Slappy & Grabby's settings and defaults: on at all and how loud (0 to 2, on
    /// top of the game's own volume). The rest are 0 to 2 too, and how far from the camera each is heard (m, this player's
    /// alone).
    public bool BodySoundsOn { get; set; } = true;
    public float BodySoundVolume { get; set; } = 0.75f;

    /// How far from the camera a sound with no distance of its own is heard, and how soon the room muffles one (m, 5 to 35).
    public float BodySoundDistance { get; set; } = 15f;

    /// The impacts on this player (on, which set, how loud) and whether sounds on them have a room around them.
    public bool PlapOn { get; set; } = true;
    public int PlapSound { get; set; }
    public float PlapBoost { get; set; } = 1f;
    public bool RoomEcho { get; set; }
    /// Recorded takes (the OpenNSFW SFX Pack's) where there are any; off, every sound is made in code.
    public bool RecordedSounds { get; set; } = true;
    public float PlapFar { get; set; } = 16f;

    /// This player's voice: 0 as the character is, 1 a woman's, 2 a man's, and which of each; how often (0.1 to 2).
    public bool MoanOn { get; set; }
    public int MoanGender { get; set; }
    public int MoanVoice { get; set; }
    public int MoanVoiceMale { get; set; }
    public float MoanVolume { get; set; } = 1f;
    public float MoanRate { get; set; } = 0.5f;
    public float MoanFar { get; set; } = 13f;

    /// This player's mouth on a shaft.
    public bool BjSucks { get; set; } = true;
    public float BjVolume { get; set; } = 1f;
    public bool BjGags { get; set; } = true;
    public float BjGagVolume { get; set; } = 1f;
    public float MouthFar { get; set; } = 10f;

    /// Strokes and wet holes: this player's alone, whoever makes them.
    public bool SndStrokeOn { get; set; } = true;
    public float SndStrokeVolume { get; set; } = 0.1f;
    public float SndStrokeFar { get; set; } = 8f;
    public bool SndTitsOn { get; set; } = true;
    public float SndTitsVolume { get; set; } = 0.1f;
    public float SndTitsFar { get; set; } = 5f;
    public bool SndSquelchOn { get; set; } = true;
    public float SndSquelchVolume { get; set; } = 0.3f;
    public float SndSquelchFar { get; set; } = 3f;
    public bool SndFingerOn { get; set; } = true;
    public float SndFingerVolume { get; set; } = 0.1f;
    public float SndFingerFar { get; set; } = 5f;
    public bool SndThrobOn { get; set; } = true;
    public float SndThrobVolume { get; set; } = 0.8f;
    public float SndThrobFar { get; set; } = 10f;

    /// The small on-screen button that opens the quick library.
    public bool ShowLibraryChip { get; set; } = true;

    /// Hides the library chip even while paired, for players who only use /posekit lib or the main window.
    public bool NeverShowLibraryChip { get; set; }

    /// Opens the quick library each time the character sits or lies down.
    public bool OpenLibraryWhenSeated { get; set; } = true;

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
