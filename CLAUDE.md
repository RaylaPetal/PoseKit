# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

PoseKit is a Dalamud plugin (C#, FFXIV) for posing: Penumbra animation-mod discovery, live render offsets,
presets with anchors, partner pairing over `/tell`, body features ported from Slappy & Grabby (DPS), a quick library UI
and a freecam.

## Build and release

- Build: `dotnet build PoseKit/PoseKit.csproj -c Debug -p:Platform=x64` (output in `PoseKit/bin/x64/Debug`).
  CI builds `--configuration Release` on windows with .NET 10 and Dalamud from `%AppData%\XIVLauncher\addon\Hooks\dev`.
- `Penumbra.Api`, `Luna` and `Ape` (APE, for resting hands) are git submodules built from source (`git submodule update --init --recursive`);
  the published Penumbra.Api package doesn't work with the published Luna.
- There is no test project. Changes are verified by building, then in-game. For pure logic (e.g. the meta.json
  scanning code) a throwaway console project that compiles the real source files against a stub `Plugin.Log` works.
- Release: bump `<Version>` (4-part) in `PoseKit/PoseKit.csproj`, commit to master, push, then push a `v*` tag.
  `release.yml` builds whatever version the csproj says (not the tag) and commits the `repo.json` update to master.
  A tag ending in `-testing` publishes a testing build only.
- What's new: `Windows/ChangelogWindow.cs` holds the player-facing notes. Rewrite its sections and bump
  `ChangelogId` for a release worth announcing; it then opens once for every updating player.

## OpenSpec workflow

Features are planned as OpenSpec changes (`openspec/changes/<name>`: proposal, specs, design, tasks; durable
capabilities in `openspec/specs/`). Use the `/opsx:*` commands (explore, propose, apply, archive) and
`openspec validate --strict`. Tasks needing in-game verification stay unchecked until the user confirms them.

## Architecture

`Plugin.cs` is the composition root: it creates every service, wires events between them, registers
`/posekit` subcommands, and ticks services from `Framework.Update` in a deliberate order. Services take
`Plugin` or explicit dependencies; there is no DI container.

**Poses and offsets**
- `PoseIdentifier` names a pose by emote mode (1 groundsit, 2 chair sit, 3 doze) and CPose state, or an emote.
  `PoseTrigger` plays it (cycling `/cpose` for sit variants) and owns the applied offset.
- Standing idles are pose mode 0 (`bt_common/emote/poseNN`, `resident/idle` = Idle 0). `PoseTrigger` stands up from
  a seat pose, then steps `/cpose` every 700 ms (one full cycle at most) while standing with the weapon sheathed.
  `FromCharacter` stays null while standing (its callers mean "in a looping pose"); `StandingIdle` reads the idle.
  An idle play's offset is held (`HoldsIdle`) until the character walks or changes idle, since `Plugin` otherwise
  clears offsets whenever no looping pose is active.
- `OffsetEngine` hooks `SetDrawOffset`/`SetDrawRotation`; the offset position is in the character's *drawn*
  frame (actual rotation + rotation offset), so world deltas must be rotated by the inverse of that facing.
  Optionally bridged to SimpleHeels instead.
- The applied offset is layered: base (preset/manual) + partner-anchor correction + line-up correction (a DPS line-up,
  quick turns). Only `PoseTrigger` composes these (`ComposeOffset`/`Subtract`); `GetOffsetForNewPreset` strips the line-up layer.
  Manual edits must go through `ApplyManualOffset`. `OffsetGeneration` bumps on every reset/new play, and
  in-flight work (seat placement) cancels when it changes.
- Chair sit and doze enter through `AnywherePose` (from Synastry): the emote agent's call (emote 96/88) with the
  game's furniture snap (`ShouldSnap`) suppressed, so the character stays exactly where they stand and everyone sees
  the same spot; getting onto furniture is the game's own `/sit`/`/doze` or a click. Never the untargeted call with
  the snap on (others then see the character elsewhere, below a housing deck), and never call `ShouldSnap` directly:
  its real `SnapPosition` is larger than the fields we know, and 3.3.0.3 crashed the game doing so. The stand-up snap
  hook returns an in-place pose to its spot. Missing hooks fall back to the slash commands.
- `CurrentPlayContext` (`Bones/PlayContext`) identifies what's playing (mod/group/option/trigger); alignment
  memory and seat-snap memory key off it.

- `LineUpService` (the Together panel, `/posekit lineup`) is the partner anchor without a play: `PoseTrigger.LineUp` starts
  tracking for the running pose and bumps `OffsetGeneration`. Only the presser moves; `posekitlineup` makes the partner's
  side let go of them (`LineUpRule`: sort order when both press within 2 s). `OffsetNudge` steps the offset in the drawn
  frame; a turn also turns the position back, so the player turns on the spot.

**Loop sync** (`Sync/PartnerLoopSync.cs`): matches the partner's loop to this player's on this screen only, by writing one
animation time; it never touches the local player (`LoopReader.TrySet` refuses them) and needs no hook. `LoopMath.cs` holds
the pure rules (whole-multiple lengths, intros, redraws, at most one correction a second, giving up). It starts from the
button, the partner's `posekitloopsync`, or a paired play (`SyncLoopsAfterPlay`), and pauses during a DPS line-up. Resync
(`EmoteSyncCommand`) is the other one: it restarts everyone nearby. `LoopReader` is adapted from Entwine (MIT,
`THIRD-PARTY-NOTICES.md`, shipped in the plugin zip).

**Lalafells** are left out of loop sync, Line up and the body features (`Lalafells.Is`: own or drawn race; the body pipeline
by drawn race).

**Quick controls** (`Input/`): `QuickActions.All` lists what a key can do, each calling its button's method; a new action is
one line. Keys are saved by ID in `Configuration.QuickKeys`, none by default, and aren't blocked from the game.
`ScreenClear` gates `Plugin.DrawInterface` (all windows and the gizmo) and the `InfoBar` entry; a new invite or offer, or
asking for a window, ends it. Anything new that draws must go through `DrawInterface`.

**Penumbra** (`Penumbra/`): scans selected mods' `meta.json` groups/options for `.pap` files to derive triggers.
Playing selects options via *temporary* settings in the player's collection, never permanent ones. Each play is
exclusive (`Library/ExclusivePlay.cs`): it clears other options in the mod overlapping its `.pap` game paths, raises the
mod's temporary priority only above mods actively claiming them (`AnimationClaimIndex`), and `PlayVerifier` then checks
what Penumbra resolves and reports a loss in chat.
While paired (and not solo), every play is joint: `PlayDispatch.JointPlayAnchor` passes a zero partner anchor, so the
character stands on the partner's spot facing their way, tracked live. Offsets are drawn only on each player's screen,
so both sides move themselves; with SimpleHeels sharing offsets, only the side whose "Name@World" sorts first moves.

**Presets** (`Presets/`): `NamedPose` with offset, `PenumbraLink`, and an optional anchor (spot, furniture or
partner) that recomputes the offset on replay. Couple presets carry the partner's half.

**Pairing** (`Pairing/`): a session-only protocol with no server. Every message is a `posekit…` line from
`PairingComposer` (the 3.0.2.4 wire format, unaddressed), sent to one character by `PairingTransport.Send(target, line)`:
- **Sync outbox first** (`SyncOutbox`, after Cummy's): a SimpleHeels tag `PoseKitMx` on the local character,
  `P1|<token>|<hash>:<seq>:<line>;…` (line without its `posekit`, `\`/`;`/`|` escaped, up to 8 events within 600 chars,
  oldest dropped). Sync services (Lightless, Mare) carry it to synced players; `Sync/SimpleHeelsTags` is the tag IPC.
  Used only when the `SyncTransport` setting is on, our outbox is published and the target is loaded with a `PoseKitMx`
  tag. Receivers scan loaded players every 200 ms; the first sight of a sender (or a new token) is only a baseline, so
  an old outbox replays nothing. SimpleHeels batches tag changes for 250 ms, hence the 8-event ring.
- **Hidden tells otherwise**: `/tell Name@World <line>`, queued 1.1 s apart (cap 8), hidden both ways in
  `PairingListener.OnChatMessage`. Players on 3.0.x pair this way; 3.1.x (the removed relay) can't pair.
- Both paths end in `PairingListener.Handle(sender, line)`, and the sender is always the game's (tell sender or the
  character carrying the tag), never the text. After an invite, only the peer or the invited character is listened to.
  `StartsWith` order matters for keywords that prefix others. Mod/group/option names travel as hashes
  (`ModDirectoryHash`); offsets are written with 3 decimals to keep lines short.
- Groups (group-pairing; the plan and what was built differently are in `openspec/changes/group-pairing/design.md`): a
  pairing holds up to three others (`PairingState.Members`, `GroupId`), a full mesh with no host. `Peer` is the member
  in focus, "the picked one" (`Focus`, `/posekit with`, the ring's With petal; `FocusChanging` fires before it moves and
  when the picked one leaves), so everything written for one partner acts with them. `GroupRoster` (pure) holds the
  roster rules: `posekitginvite`, `posekitgjoin`, `posekitgroster` go to each member by itself, a roster is taken only
  from a member or the inviter, adds only and never removes (leaving is `posekitunpair`). `posekitcaps g1` says a build
  knows groups; one that doesn't is never put in a group of three. `PairingTransport.SendGroup` is one outbox event
  addressed to the group id's hash plus a tell to each member the outbox can't reach; the tell queue is capped at 16
  and a `repeatKey` keeps only the latest of a repeating line. A pairing of two sends exactly the old lines.
  `CoupleQueueService` holds a pick per member and plays when every non-solo member has one (60 s); the joint play's
  anchor is the roster's first member; `SceneRoles` takes three or four roles (`posekitrole @<sceneId> …`,
  `posekitrolego`, `posekitrolecancel`). Couple presets and mod sharing stay with the picked member.
- Kept pairings (`PairingKeeper`, setting `KeepPairings`, on by default): a pairing lasts until someone unpairs. It is
  saved per character (`Configuration.SavedPairings`) and comes back at login with every member *away*
  (`PairingState.IsAway`/`Here`): nothing is sent to someone away (`PairingTransport` skips them), the queue and the
  joint anchor don't count them. Only `PairingListener.Presence` reaches them: a `posekitcaps` hello once they stand
  near (four at most, since someone without PoseKit sees each as a tell), and any line heard from them brings them back
  (`MemberBack`: the profile, the state and the standing switches go out again). A member not near and silent 30 min
  goes away instead of being dropped; one unheard for 30 days is forgotten. A hello from someone who isn't a member is
  answered with one unpair (`AnswerStale`), which is how an Unpair reaches a member who was away. With the setting off,
  the old two-hour timeout applies. A logout clears the pairing from memory without forgetting it.
- Block (`PairingKeeper.Block`, `Configuration.BlockedPlayers`, `/posekit block|unblock`, the context menu, Settings >
  Pairing): every line of a blocked character is dropped at the top of `Handle`, invites included; blocking a member
  leaves the pairing first. `PickByTarget`: in a group, targeting a member picks them (`Plugin.PickTargetedMember`).
- No retries or acks on either path. Over tells, only the capture reply, the body profile (on pairing and on change), a DPS end that happened by itself, the override
  state on a new pairing, a mod share's connection line and its "not accepting" answer are sent without a click.
- 3.1.x used a Cloudflare relay (`posekit-relay`); it was deleted with 3.2.0.0 and its code removed. Don't bring back
  a server, for messages or for files: Cloudflare usage is billed against an account shared with Oathbound, and the free
  alternatives were too small or unreliable. Mod sharing is direct between the two PCs for this reason.
- Relays (couple presets, library roles) are answered exactly once; `CoupleRelayOutbox` plays this side only after
  `Accepted`. Picks normally go through `CoupleQueueService` (both pick, then both play); "override" and "solo"
  change that.
- Attention: `PairingAlerts` plays a chat sound (`<se.N>`, setting) for partner-originated events only (invite,
  accept of our invite, their pick, a pending relay, a mod offer, their unpair), with a 2 s cooldown. `LibraryChipWindow`
  shows the most pressing pending item in words and also appears for an incoming invite.

**Mod sharing** (`Sharing/`, `Windows/ShareWindow.cs`, `Windows/ShareMenu.cs`): a paired player sends a mod straight
to the partner's PC, with no server. The sharer first confirms the sharing rules (once, `AcceptedShareTerms`) and, for
a mod that looks paid or not for sharing (`ModLinks.PaidHint`), a warning each time. `ShareOutbox` then packs the mod folder into a `.pmp` (`ModPacker`, SHA-256 while
writing, 500 MB cap) and offers it (`posekitshare <id> <sha|-> <size> <dirHash> <link|-> <author|-> <name>`). On the
partner's Download, `ShareInbox` and the outbox each send one `posekitsharec` line (`PeerSignal`: role, ECDH public
point, ≤ 6 candidates) and `PeerLink` connects: LiteNetLib reliable UDP, STUN (`StunClient`, run on the port LiteNetLib
then takes over), host and global IPv6 candidates, a UPnP/NAT-PMP mapping (`PortMapper`, Mono.Nat, 10 min lease). The
partner punches, the sharer dials; the key comes from the share id. Every message is sealed with AES-GCM under per-share,
per-direction keys from P-256 ECDH (`PeerCrypto`; BouncyCastle for EC because Wine's CNG can't make EC keys). The
partner verifies the SHA-256, runs `PackageCheck` (zip with root meta.json, safe relative paths, no programs/scripts,
real unpacked size ≤ 4 GB) and picks a Penumbra sort folder in the share window; then `InstallMod`, and on `ModAdded`
`SetModPath` into that folder, select the mod and rescan.
Connection lines carry IP addresses, so they go only by tell (`PairingTransport.SendPrivately`): the sync tag is
readable by every synced player. `posekitshareanswer` ends a share from either side. With no connection within 30 s, or a refused IP address notice
(`ShareNotice`, asked once), the partner gets the mod's link (`ModLinks`: saved per mod, else meta.json's Website, a
store link, then a Discord invite) or its name. Listener order: `posekitshareanswer`, `posekitsharec`, then
`posekitshare`. SIPSorcery/WebRTC was rejected for its license (no distribution in Israel/OT; AGPL notice on older
DTLS code). Debug builds have `/posekit p2ptest [MB]`, which sends a random file to the partner and reports how it
connected.

**Bones** (`Bones/`): `BoneReader`, `AnimationReadiness`, `HipPoint` and `PlayContext` (variant search, seat memory, dumps).
Bone Align, alignment memory, auto-align and the contact observer were retired with the DPS (dps-core); a received
`posekitalign` is ignored.

**Quick library** (`Library/`, `Windows/QuickLibraryWindow.cs`): `LibraryIndex` flattens discovered options;
`LibraryContextResolver` picks Standing, Seated or Bed context from `SeatReferenceService`; `SeatPlacement` moves
groundsits/emotes played while seated onto the seat (stand-up retry, hip snap). `PlayDispatch` is the single
click path shared with the main window. The main window must keep working as before; the library is the quick UI.
`LibraryIndex` holds only options with triggers; a mod's trigger-less options (SFX add-ons) are listed separately
as `LibraryView.SettingsOf` toggles under each mod and applied with `PlayDispatch.ApplyGroupChange`.

**Pairing tags** (`Library/DeclaredTags.cs`, `PairingTagService.cs`): each option's `FxF`, `MxF` or `M/F x F` state comes only from evidence, strongest first: the player's right-click tag, words naming the act (`NameGuess`, Strong), the author's role code or solo mark, any installed mod's byte-identical animation, a literal label, and other words in its names. The rule: a couple scene is `MxF` unless named acts show no penis is needed (those are `M/F x F`), explicit no-penis acts are `FxF`, and male-only scenes are `MxF`. Author codes are often wrong, which is why act words outrank them. Identical files share their best word reading, and a non-list group's options share a tag. Don't infer from bone tracks: penis tracks appear in F/F animations. `AnimationHasher` identifies animations by `.pap` content in the background, so tags carry across renumbering and packs. `LibraryBuckets` sorts rows into Fits and Doesn't fit; only a stated solo removes one.

**Scenes** (`Library/SceneRoles.cs`): a name like `(Dom-Confirm/Sub-Sweep)` or `[Sub-Gsit1, Dom-Gsit2]` whose two triggers exist on the option is a scene; anything less clear keeps the queue flow. Play together offers the partner their role through `posekitrole` and plays this side only on `Accepted`; a partner's Swap declines and sends the reversed offer.

**Recents** (`Library/RecentPlays.cs`): `PlayDispatch.PlayOptionTrigger` records every mod play per partner or solo, and the quick library lists them above the mods, ignoring type filters.

**Favorites** (`Library/Favorites.cs`): starred options (`modDirectory|group|option`, ones with triggers) in
`Configuration`; both windows list them in a Favorites section above the mods (playable there).
There are no categories: the library is the main window's mod → group → option tree, collapsed and filtered to
the current context.

**Persistence**: settings in `Configuration` (including saved mod download links and the sharing toggles); the plugin config dir also holds
`seat-snap.json`, `pairing-tags.json` (player tags and the file hash cache) and `recents.json` (an old `alignments.json` or
`contact-observations.json` is no longer read and left alone). These files save via a temp file, and an unreadable
one is renamed to `.bad` on the next save rather than overwritten. `shares/` holds packages in transit only and is
emptied on load and unload.

**Body** (`Body/`, ported from Slappy & Grabby, GPL-3.0 in `THIRD-PARTY-NOTICES.md`; where PoseKit and S&G differ, S&G's way
wins, constants included). The plan is `openspec/changes/body-rework-spikes/design.md`, stage by stage.
- `BoneStage` hooks S&G's render call site (bones written before the original call, objects removed only after it; steps
  aside while S&G is enabled, off for the session on failure). It starts the first time `BodyPipeline` wants a body.
- `BodyPipeline` is its one writer: slots in S&G's frame order (`BodySlot`: LineUp, SoftPenis, Hands, OralTits, Bend,
  BellyJiggle, Faces, MouthHoles, Climax); a later stage registers an `IBodyWriter` into its slot. It applies the
  frozen-pose rule for every writer (bones last written and not posed again go back to their base first) and moves the
  hung face/hair skeletons. Bodies must be asked for every frame (`Want`); Lalafells (drawn race) never are.
- `Reading/`: `MdlReader`/`RaceDeformer` are S&G's; `BodyRegistry` reads each character's skin from their drawn models
  (Penumbra-resolved paths, attribute/shape masks, other races reshaped by `human.pbd`) in the background, re-read on a
  change of race, files or masks (checked every 500 ms). Genitals: a shown penis means penis, otherwise pussy; a partner's
  is what their profile says. `BodySpots` holds the DPS spots with S&G's defaults.
- `Dps/`: `DpsSessions` (one DPS with the partner; started by a library play whose names state the act (`DpsActs`), the
  Together panel's DPS row, or the partner; ends at 5 m for 0.6 s, gone 6 s, unpaired, pose changed), `DpsLineUp`
  (animations held at frame 0, then the offset's line-up layer moved until the bones meet within 1 mm), `PenisSoft`,
  `DpsHands`, `Oral`, `TitsStroke`, `DpsBend` (+ pure `DpsMath`). `DpsState` carries the links and the
  `DepthChanged`/`Thrust` events; `DpsSessions.Started/Ended` too. The giver is whose genitals it is, also when licked:
  `DpsLink.Licks`/`Rim` bend no shaft. `DpsRestart` restarts both animations at the start and 0.5 s after a redraw.
- Nobody is stepped into place for a hand, mouth or breast DPS (S&G leaves the player where they stand; PoseKit's own
  `DpsPlace` was removed for partners in 3.5.0.20 and for companions after 3.5.0.21, at the user's request: don't bring
  it back). Only a pussy or anus DPS lines up (`DpsLineUp.Start`). `PoseTrigger.HoldStanding` keeps an offset while
  standing with no pose, until the character walks. "No animation" is `DpsState.NoAnimation`: normal mode, no one-shot emote's timeline (`Posed`; many mods sit on
  those and on standing idles), and not `InPlay` (the DPS came with a library play, sent as the start event's fifth
  argument, or the player stands in a played idle, `PoseTrigger.HoldsIdlePlay`). The kneel, the titjob's crouch, the
  helping hands and the cleaning leans all ask it; never test `Mode` alone. The hand's kneel (`DpsHands.KneelLevel`) is worked out from the shoulder's height over the grip: standing,
  on the knees, or sat back.
- Oral (dps-fidelity): `Oral` bobs or licks on S&G's kiss lean (`KissLean`, pure `KissLegs`/`OralMath`); `BodyCrouch` owns
  how far down each body is and the shared `Legs`, which stay knelt until the character walks. It has three writers:
  `BeforeHands`, itself, `AfterLeans`; keep their order in `Plugin`.
- `PenisSoft` runs its own state per body and `Came(actor)` (for the climax stage) softens it. `ShaftCollide` (off bodies) is
  off as in S&G. `HoleFit` measures an opening on the skin against `BodyRegistry.MeasuredRadius`; the bend and `HoleOpen`
  share it.
- Hands (dps-hands): `DpsHands` (+ `.Arm`, `.Finger`; pure `HandMath`, `NaturalArm`, `JointLimits`) is S&G's grip and
  fingering: the natural arm solve (from Instant Edit, GPL-3.0), fingers wrapped on the measured shaft, fingering shapes on
  the hips, the bend to reach. `HandSkin` gives it the hand and torso skin. Its `Follow` writer must stay first in the
  MouthHoles slot (the hand put back on hips that moved). Each hand's `HandSet` travels as profile keys `hl hr`; `ArmSet`
  is this screen's own. Customize+'s turns on the reaching arm are undone as S&G does (`Body.LocalChange`,
  `CancelAfterUs`). For a hand DPS S&G uses the arm alone (no crouch, lean or turn: its HandsLegs is for mouse grabs and
  must not be run here; it left a half crouch with a straight arm). Kneeling first is PoseKit's own (`DpsHands.Tick`, `HandsKneel`, on by default), as far
  down as `KneelLevel` works out. A stroking hand's thumb end is picked by S&G's own rule for hands that take hold by themselves
  (`HandThumbAuto`, key `ta`, on by default; S&G's hand DPS always uses the owner's pick, tip by default, which bends the
  wrist back from in front). A hand on its own body never lets go (`LetGoOrRetake`). `DpsHands.Why` says in the DPS row
  why an asked-for hand isn't on. Helping hands that rest
  (kinds 2 to 4: thigh, waist, a wiped spot) are an open palm laid on the surface (`rest` in `PoseHand`, `RestFingers`),
  never the shaft grip, and on S&G's plain arm (`DpsHands.Plain.cs`: the animation's elbow, the example poses, the
  palm-friendly turn, the wrist's limits), never the natural arm, which is for the grip and fingering only: on a resting
  hand it lifted and twisted the elbow. `NoteJerk` writes `[body] arm jerk` to the log (once a second at most) when an elbow or
  hand jumps between two frames, with what the solve had: ask for the log before guessing at a hand complaint. PoseKit's own with no animation: `Sway`
  (`DpsHands.Sway.cs`, setting `HandsBodyMotion`) leans and rocks the upper body with the stroke or squeeze and turns the
  head to the hands, before the arms are solved; kneeling for a hand has the knees a little apart (`BodyCrouch.HandSpread`). Strings and ropes move with their owner and are leashed (`Fluids.Strings.cs` `Carry`/`Leash`),
  with a last guard in `StandIn.Tube`; a stretched one draws as lines across the screen. PoseKit's own: in a mouth DPS with no animation (`Mode` Normal), its `Help` writer (second in the
  MouthHoles slot, after the kneel and lean) holds the shaft's base and rests the other hand on a thigh (`OralHands`). It notes `ShaftTouches`, `DpsState.NoteHand` and `BodyReactions.FingerNote`. `TitsStroke` is S&G's
  titjob (build-up before coming via `ClimaxService.ComeLater`, skin-read cleavage, crouch to the shaft; profile key `tj`).
  Both hands go on one shaft (`HandMath.StrokeGripAt` two), and `DpsState.SelfHands` (event `sh <side> <0|1|2>`, the DPS
  row's Self) is a hand on oneself, kept out of `Links`, which are always between two characters.
- Resting hands in a DPS (dps-rest-hands; S&G's DpsRestHands.cs at 0.2.13.0; the plan is
  `openspec/changes/dps-rest-hands/design.md`): setting `DpsRestHands` (off, hips, thighs, butt, breasts; profile key
  `rh`), each body's free hands on the one its DPS is with, giver or taker alike, never in a hand DPS, in GPose or with a
  Lalafell. `Body/ApeBridge/ApeBodies` follows the bodies with APE (the `Ape` submodule, GPL-3.0: whole surfaces with
  clothes and a measured build, read in the background, only while asked for) and `Dps/DpsRest` (last writer of
  MouthHoles) solves each arm with APE's `ArmSolver` against both bodies and writes it, fingers included, or writes
  nothing: an arm is held or refused, and the body is never moved for it. Each screen solves every pair it shows (own,
  members, watched; eight at most, own only for half a minute when frames run long) from the key each sent. The arm goes
  there and back on APE's `ArmWay`; both bodies are given to APE as drawn (`Body.ChangeOf`) and the written arm has
  Customize+ taken off again (`CancelAfterUs`). A hand taken away while resting is left for that DPS, but a slap's. `DpsHands.HandFree` says which hands it may take,
  `DpsHands.Resting` tells `ArmTaken`. The namespace is `ApeBridge` because `PoseKit.Body.Ape` would hide APE's.
  PoseKit's own receiver hands and pose (`DpsHands.Receive.cs`, 3.5.0.24 and .25: the back, legs and head moved to make
  a hand reach) looked unnatural however they were limited and were removed at the user's request: don't bring them back.
  Debug: `/posekit apetest` draws the measured places.
- A resting hand's fingers' way is kept (`Hold.RestWayKept`, `RestWay`): a reach straight at the skin has no way of its
  own along it, and the little there was turned the hand over as a body nodded or a wipe circled. It now starts from a
  hand laid flat (fingers up), turns only as far as the reach is sure, and the area's own way is given up and taken back
  at different angles (`ShapedOff`).
- DPS poses at S&G 0.1.1775 (dps-poses-parity; the plan is `openspec/changes/dps-poses-parity/design.md`):
  - Tapping (`DpsHands.Pat.cs`, pure `PatMath`/`TapSet`, S&G's PenisPat.cs): a hand on a soft penis taps it instead of
    stroking (per hand: only a soft one, never, always; profile keys `tl tr`). Its `Knock` writer goes right after
    `PenisSoft` in the SoftPenis slot; a landing raises `DpsHands.Tapped` (sound, moan) and `PenisSoft.Tapped`.
  - Rates (`DpsRates`, S&G's DpsRates.cs): each hand's and the mouth's speed for this DPS, moved by either of the two in
    the DPS row; profile key `rk` says whether a player takes the partner's, events `rt <kind> <value|->` (asked) and
    `rw <kind> <value>` (taken). `DpsHands.Rate` and `Oral.Rate` read it.
  - Crouch by hand (`BodyCrouch.Hand`/`Notch`, pure `KissSolve.HandWheel/HandLegs/HandKneel`, S&G's Crouch.cs): a held
    quick key with the mouse wheel (`Input/WheelHook.cs`, a window subclass after S&G's PhoneMouse.cs, on only while
    the key is down) or the lower/higher keys step the level: squat to 1, sat on the heels to 1.4, bowed to 2, risen on
    the knees past it. It starts from where a DPS or kiss already has the legs (`KissLean.WheelLevelOf`). Event
    `cw <level>`; `cr` stays the automatic level's key. `KissLean` puts right how the legs are drawn against how it left
    them (`Body.DrawnHigher`, `CompShown`) and takes a heels plugin's lift off a kneel (`Plugin.HeelsLift`).
  - A climax of one's own (`Climax/SoloClimax.cs`, pure `SoloMath`, S&G's SoloClimax.cs): Cum alone with a hand on
    oneself builds for 9 s (faster strokes, the body tensing and rocking), comes, rests; events `ss <seconds in>`, `sx`.
    It is a writer in the Climax slot before `BodyClimax`.
  - The shaft and the hand that holds it (`DpsHands.StrokeFollow.cs`, pure `StrokeLift`, S&G's StrokeFollow.cs): the
    `Lift` writer (before the shaft's throbs) raises a held shaft, the `Grips` writer (after them) puts the hand back on
    a shaft the throbs moved. Keep the Climax slot's order as `Plugin` registers it.
  - Resting hands are shaped to what they lie on (`TouchShapes.cs`, S&G's TouchPresets tables, `DpsHands.Rest.cs`): the
    area's hand shape and finger direction, each finger then curled onto the measured round.
  - Hug (`Hug`, `DpsHands.Hug.cs`, pure `HugMath`, S&G's Hug.cs): `/posekit hug`, the ring, a quick key. Helper kind 5:
    two skin points on the partner's far side picked by S&G's scoring as it starts, followed on the posed skin
    (`SkinPose.One`). `DpsHands.HugReach` (OralTits, just before `BodyCrouch.AfterLeans`) brings the body to them first
    with `KissLean.HandsReach` (S&G's HandsLegs: legs, then the back up to 30 degrees a joint, tiptoes when high); that
    reach is for hands laid on someone only, never a hand DPS. Events `hg 1|0`; each screen picks the points itself.
  - Kiss (`KissAction`, S&G's short kiss): `/posekit kiss`, the ring, a quick key. Both bodies lean: `KissLean.Share`
    (S&G's KissShare) finds where the two mouths meet by height (tiptoes for the shorter, bent knees or a kneel for the
    taller), each head tipped 12 degrees so the noses pass; 2.5 s from when the lips meet. Events `ks 1|0`. Registered
    after `LickClean`, before `BodyCrouch`. `KissFace` (framework thread, S&G's Expressions.cs) holds the game's own
    Pucker Up face pose on both through the timeline's face slot and takes it off with Straight Face; never an emote.
    `BodySound.Kiss` plays as the lips meet, each second held and as they part (S&G's timing; the takes are the soft
    closed-mouth `suck_2` ones, S&G's kiss files can't be copied). Setting `KissSounds`.
- Whose settings: `DpsSessions.WhoseOf` (`BodyWhose`). A partner who sent no profile gets S&G's answer per setting, not the
  defaults. `SpotEditor` sets this player's pussy, anus and mouth spots by a click on the skin.
- Expressions at S&G 0.1.1775 (dps-expressions): `FaceMotion` (pure, S&G's FaceDynamics.cs) is each face's motion on top
  of the reactive poses: the jaw on the playing moan's own samples (`Faces.Voice`, queued by `BodySounds`), a kick on each
  impact, eyes that wander and roll, the climax on the body's own clock (`Faces.NoteClimax`, from `BodyClimax.Started`
  and `ClimaxService.ShaftCame`). `ExpressionStyles` holds S&G's eight styles (profile keys `xr xg`: style and tongue as
  receiver and giver), blended in `Faces.Wear` with the reactions at 0.4 over them; `TongueRig` puts the tongue out past
  the teeth (`xt` lift and side). `MoanVoice` (pure, S&G's MoanDynamics.cs) is when a voice moans; `BodySounds.Moans`
  runs one per character and S&G's rules round it (`MoanPeak`, `RoomBeforePeak`). The takes aren't graded by strength, so
  a moan's energy is only in its gain. Drool (`Fluids.Drool.cs`, pure `DroolSim`, S&G's Drool.cs; key `xd`): a strand
  on `StandInShape.Strand` per face, from the point `Faces.DroolFrom` gives, within 4 m of the camera: a spot the player
  clicked on their lip or tongue (`DroolPicker`, pure `DroolSkin`, S&G's DroolPick.cs/DroolMesh.cs; the face skin's lip
  and tongue surfaces with triangles are `SkinCloud.Lip`/`Tongue`, `MdlReader`'s `keepTriangles`; saved as a rest
  position, profile key `xp`), else S&G's automatic placing plus the player's nudge. While picking, `Faces.Pick` holds
  the face in its drooling look.
- The DPS's animation speed (`DpsSpeed`, pure `SpeedRules`; dps-speed, S&G's DpsSpeed.cs): 0 to 400% for both
  characters' base animation (`LoopReader.BaseControls`), in the DPS row and `/posekit speed`. It is the one writer of
  animation speed and keeps each control's own speed: `ClimaxService` builds from `Value` (`SequenceMath.SpeedFrom`) and
  writes only through `Drive`/`HoldAt`/`Release`. Never call `LoopReader.SetSpeed` or `Hold` from anywhere else. Event
  `sp <speed> <count>` (a count not seen before wins), profile key `sv` (the build knows the speed); 100% again as a DPS
  starts and ends. `PartnerLoopSync` rests under 5%.
- Limp limbs (`Limp/`, limp-limbs; S&G's Dangle.cs): `LimpParts` holds S&G's spec, limit and style tables, `LimpSwing`
  the pure movement (a rod under gravity, a slump for the back, a spring on the body for short parts, the knee's hinge,
  joint limits), `Limp` the writer, last in OralTits (after `BodyCrouch.AfterLeans`). `/posekit limp`, a quick key, the
  Body settings' Limp limbs section; profile keys `lp ls lt ly`. An arm a hand is using (`DpsHands.ArmTaken`) is left
  alone, arm included (S&G leaves only the hand and fingers). The penis (`LimpParts.Penis`, the erect chain) is its own
  writer, `Limp.Shaft`, put before `PenisSoft` in the SoftPenis slot (`BodyPipeline.InsertBefore`): not while its owner is
  a DPS giver, a hand strokes it or a line-up runs, and held still under a resting hand. "NPCs too" (`LimpNpcs`, this
  screen only): event and battle NPCs within 18 m of the camera, nearest 12, and a cutscene's actors (up to 40) hang as
  the player is set. No balloons, carry, weapons or humanized pets.
- Slaps (`Slaps/`, slaps; S&G's Interaction.cs, Physics.cs, Bodies.cs): `SlapZones` (pure) holds S&G's ten parts and its
  bone spring (`SlapSpring`), `Slaps` the rest: a mode (`/posekit slap`, the ring, a quick key; S&G's is a held key) that
  draws a ring on each part of the player and the partner, a click slaps (left or right hand by the button, Shift both
  sides). A writer in BellyJiggle after `Jiggle`: the springs go on top of the jiggle, the shaft is left to a DPS or a
  hand. The hand is a quick kind-4 helper (`DpsHands.SlapHelp`/`Slappers`/`SlapHeld`, `Hold.Quick`), the hit lands as
  the swing does; a penis is slapped from the slapper's side, fingers along the shaft (`ShaftSide`, S&G's SlapShaftSide). Event `sl <who 0|1> <zone> <both> <hand>`, profile key `sa` ("0": can't be slapped); `Landed` feeds
  `RealToys.Slapped`. Sound `BodySound.Slap` (`sounds/slap_0_*.ogg`, the pack's Spanks), five a second at most from the
  partner.
- The rest of the body (`Dps/BodyMotion.cs`, PoseKit's own; S&G moves the arm alone): a writer registered before
  `DpsHands` in the Hands slot, so arms are solved from where the body ends up. A slap's wind-up, swing and settle for
  the slapper (`Slaps.Motion.Swung`), a damped rock for the slapped (`Struck`), and in a hug the heads tipped past
  each other with one slow sway for the two. Full with no animation, 40% in one; under the `HandsBodyMotion` setting.
  It keeps springs and clocks only, never bones.
- Mouse grabs (`Slaps/Slaps.Grab.cs`, mouse-grabs; S&G's Interaction.cs, Physics.cs): in Slap mode a click shorter than
  0.18 s is a slap, a longer press grabs: the part's spring is held at `SlapSpring.GrabTargets` of the drag (flat to the
  camera, `ScreenToWorldMove`), squeezed, with S&G's shares per part (`SlapZones.GrabOf`), and let go past 30% over
  reach. A press on bare skin rests a hand there that slides with the mouse (`SkinPick`, `SkinPose.One`). Ctrl on
  release keeps the hand (`LastHeld`, which Undress reads). Hands are kind-4 helpers through `DpsHands.SlapHelp`.
  Events `gr <who> <hand> <zone|-1> <both> <x y z>` (4 a second while it moves) and `gx <hand>`. Not built: ears, tail
  and hair pulls (S&G's LooseChains), the tail drag and fit, the elbow wheel, walking over, the hand preview.
- Undress (`Undress/Undress.cs`, undress; S&G's Undress.cs): `/posekit undress`, the ring or a key shows a point on each
  piece of the player and of every member near (`BeginPick`, `DrawPick`: small ImGui buttons at the bones), and a click
  takes that piece off; `/posekit redress` the same to put one back (`removed` keeps each slot's item and dyes from
  Glamourer's `GetState`; `ud <100+slot>` asks a member), with Everything for the lot (`/posekit redress all`). The
  user asked for this: the hand-first way gave no hint of what to do. That old way is `/posekit undress hand`: the piece under the
  hand placed last (S&G's slot rule: gloves near a wrist, headwear above the neck, shoes below the shin, legwear below
  the pelvis, else the top) through Glamourer's IPC (`SetItem.V3` with item 0, the state kept first for
  `ApplyState`), only ever on the local character: the partner is asked (`ud <slot|99>`, answer `ua 0|1`, a refusal
  holds 15 s) and their own game does it. `/posekit redress [partner]`. Not built: S&G's underwear layer and
  PartialUndress.
- Hair fall (`Hair/`, hair-fall; S&G's HairFall.cs): `HairStrands`/`HairFile` are S&G's file nearly as it is (the
  game's `.phyb` physics read, each lock settled hanging still). `HairFall` is called by `BodyPipeline` only: `Note` at
  the end of `Start` (the hair as the game left it; the frozen-pose rule has already put our writes back) and `Hang`
  in `Finish` after the hung skeletons moved and before `NoteLeft`. From a 2 degree tip, the turn between hanging from
  the game's head and from ours goes on each strand bone, eased 0.12 s; its writes go into `Body.Last`. Setting
  `HairFallOn`; off for the session after two failures.
- The roster and companions (own-actors; S&G's Actors.cs): `Bodies` answers who "the other body" is (`With`: a companion
  or a GPose actor the player picked, else the partner) and whether that is the partner's to hear (`Synced`). Nothing
  else was re-keyed: `DpsSessions.PartnerActor` returns `Bodies.Other`'s pick, `WhoseOf` still knows only the real partner
  (a companion is `Anyone`, so it gets the player's own settings), and `BodySync.Muted` stops events both ways while
  someone of this screen's own is picked (the partner's `start` un-picks them). A DPS with a companion is the old Debug
  path: a `Local` session (`StartFromRow`/`StartFromPlay` with `With` set). `DpsSessions.Scenes` are links between two
  bodies that aren't the player (`DpsState.SetSceneLinks`, after `OwnLinks` in `Links`); a scene moves nobody into
  place. `Companions/Companions.cs` is the Debug `TestPartner` made general: up to six, a copy of the player (Penumbra's
  cutscene parent gives it the player's mods and animations) or a look from an MCDF file (`McdfReader`, pure and checked
  like a shared mod; `Looks`: a name of its own, a Penumbra temporary collection, Glamourer, Customize+; files unpacked
  under the config dir's `looks/`, deleted with the companion and swept on load). Removed on zone change, logout, a duty,
  PvP and unload, each with a `[companions]` log line. Per companion: place, turn, lying, offset, crouch
  (`BodyCrouch.SetHandLevel`), genitals (`BodyRegistry.SetSentMode`), "put into my animation" (`BaseOverride`, both
  restarted in step). Never touch a companion off the framework thread but in its `BeforeDraw`. `ClimaxService.OtherComes`
  is the ring's "Make them come". Not built: a full body profile per companion (only genitals; spots are the player's
  on a copy), leading or carrying, a companion seen by others.
- GPose (own-actors): `Bodies.Drawn(actor)` maps the player and the partner to their GPose copies (object index 200 and
  up, same name and world) while `IsGPosing`, and `Bones.Pose` goes through it. So every session, crouch level and hand
  stays keyed by the original character and simply draws on the copy; nothing is re-keyed on entering or leaving. Others
  in the scene (another plugin's actors) are `BodyKind.Actor`: they can be picked as `With` and put in scenes, with
  their genitals set for as long as GPose lasts. `Configuration.ShowInGpose` keeps PoseKit's windows there
  (`UiBuilder.DisableGposeUiHide`). All bone writes go through `Body`, `FaceBones` or `Body.Last` (hair), which is what
  keeps a paused pose from adding up; a new writer must not keep bone memory of its own. Animation speed, restarts and
  loop sync still act on the originals, not the copies.
- The Toybox (`Toybox/`, toys groups 2 and 3; S&G's ToyBox.cs, GripTables.cs): `ToyDefs` (pure: the six toys with S&G's
  numbers, the stroke patterns, `Profile` for how thick each is drawn) and `ToyShape` (pure: `Bend` the sag out of the
  hand, `ArcInto` the curve into a spot), `Toybox` (framework thread: a `ToySlot` per hand in `Configuration`, held and
  Motion for the session, the partner's as sent; and the cum stage's third guest, `CumStage.Third`: each toy's joints from
  the hand as the frame left it, drawn with `StandInShape.Toy`'s six tubes). The arm is `DpsHands.Toy.cs` (`PoseToys`,
  last in `DpsHands.Write`): the plain arm to S&G's held pose plus the player's sliders, in Motion to the nearest spot
  (`HeldToyRun`), the hand shaped from `GripTables` (S&G's GripTableData.cs numbers) and each finger closed on the toy.
  A hand with a DPS, a grab or a helper on it keeps the toy but isn't posed. There is no shaft source: a toy calls
  `DpsState.NoteDepth` with a giver that is nobody (a negative id), and `DpsBend` is untouched; a spot a real DPS has gets
  no toy notes. The wand is felt through `WornToyStage.Feel`. Event `ty <hand> 0|1 …` (on a change, four a second at
  most, again on a new pairing), profile key `tb` ("0": no toys on me). `/posekit toybox [motion|stop]`, the ring, the
  DPS row, quick keys. It lives outside `Toys/` because it syncs. Not built: S&G's toy models and hand gizmos, the collar
  swing, the hold deep while the one it's in comes.
- The toy remote (`Remote/`, toy-remote; S&G's RemoteToy.cs, RemoteToyProps.cs): `RemotePatterns` (pure: the four toys,
  the six patterns, `WornSet`/`RemoteSource` as sent), `ToyRemote` (framework thread: this player's remote on their own
  toys or the partner's, the ask and its answer, `Runs` for the bone stage), `WornToyStage` (the cum stage's second
  guest, `CumStage.More`: each toy placed on the finished frame, S&G's tremble, moans and face, the motor sound, a
  kind-4 hand to the strongest toy through `DpsHands.ToyHelp`), `Windows/RemoteWindow.cs` (`/posekit remote [stop]`,
  the ring, the DPS row). Toys are drawn with `StandInShape.Toy` (tubes and balls, `FluidMaterial.Kind.Toy`; the vibrator is S&G's curved one on its
  own joints, bent along the way in, drawn as one tube), one
  stand-in and one colour a wearer; a new colour is a new stand-in, so the picker applies on release. Profile key `rg`
  (always sent while on), events `rq`, `ra 0|1`, `rl <0 own|1 yours> <pattern> <speed> <four levels> <button>` (on a
  change, four a second at most), `rx 0|1`. An allow holds for the pairing; a refusal 20 s, an end 8 s. It never
  drives a real toy: whether a remote may is the user's open decision, and `Toys/` stays without `BodySync`.
- `Reactions/` (body-reactions): `BodyReactions` turns the bend's `DepthChanged` notes into S&G's impacts and mouth strokes
  (public `Impact`/`MouthStroke` events for sounds), holds each body's jiggle, hole and mouth state, whose settings apply
  (`SettingsOf`: the partner's sent profile keys `jg jgs jgd jgr mo ho hg fm` on the partner, own on anyone else) and the
  inputs later stages feed (`SetBellyFill`, `CameIn`, `FaceDrive`, `Lick`, `ClitNote`). Writers: `Jiggle` (with
  `BodyReact`), `Faces` (+ `FacePoses` data), `MouthFace` (also `BodySpots.MouthMiddle`), `HoleOpen`. Face-skeleton writes
  go through `FaceBones`, the face's own frozen-pose memory (the pipeline covers the main pose only). Pure maths in
  `ReactionMath`.
- `Sounds/` (body-sounds): `SoundSynth` makes every sound in code (pure; S&G's files must not be copied), `SoundBank` keeps
  the takes (made in the background), `SoundOut` mixes and plays them (NAudio, WASAPI shared, waveOut as the fallback; follows
  the game's device except under Wine), `BodySounds` holds S&G's rules for when, how often and how loud. `BodySounds.Play(kind,
  at, …)` is the way in for new sounds: add to the `BodySound` enum, `SoundSynth.Make` and `Styles`. Profile keys `pl mn bj`.
  `SoundClips` loads recorded takes instead where there are any (`PoseKit/sounds/kind_style_take.ogg`, cut from the OpenNSFW
  SFX Pack, CC BY 4.0: credit in `sounds/CREDITS.txt` and the notices must stay; decoded with NVorbis); moans have none and
  stay made in code. "Recorded sounds" off makes everything in code.
  `DpsHands` notes each hand with `DpsState.NoteHand`, fingering included; a hand that doesn't is silent.
- Bodies in a group: `BodySync` keeps a profile per member, and a stage's `AddProfileKey<T>(name, own, parse)` returns
  the `PerBody<T>` that holds every member's and every watched body's value by character; no stage keeps "the partner's"
  in a field. `DpsSessions.WhoseOf` says `Partner` for any member. `SendEvent` is with the picked member,
  `SendEventTo(actor, …)`/`SendEventToMember` with a named one. In a group only moments (verbs with an `OnWatched`
  handler) and a DPS's `start`/`end` go to everyone, as `posekitbody e @<hash> verb args`; the rest goes to the one
  member in the plain form, and what lasts travels in `posekitbody s <withHash|-> [d=…] name=value…` (the
  `AddSharedState` states plus this player's DPS, whole each time, four a second at most). A member's scene with
  someone else is drawn through the watched handlers, so those still only draw. From a member who isn't picked, only
  `FromAnyMember` verbs (`start end rq ra rx ud ua rt rw`) run the partner handlers, with `sync.From`/`FromActor`
  saying who. `DpsSessions` keeps a session per other body with a part table (`PartsOf`, `TakeParts`: the player's own
  busy part moves over, a member's refuses with a line, their `start` on a busy part is answered `end busy`), lines up
  only a body in no other session, and shows other members' DPS as `Scene`s marked `Member`. The climax sequence is
  the picked member's links only (`ClimaxService.PickedLinks`). Hug, kiss, milking, the cleans, Toybox spots, grabs
  and slaps are with the picked member (a click on another member's ring picks them); a DPS and the toy remote stay
  with the member they began with.
- `BodySync`: `posekitbody p <i>/<n> key=value…` (the profile, only non-defaults, in lines of at most 380 characters, applied
  once all are in; sent on pairing and once a change has held still for a second) and
  `posekitbody e verb args…`; unknown keys and verbs are ignored, so stages add theirs with `AddProfileKey`/`OnEvent`.
- `Climax/` (climax-and-cum): `ClimaxService` is the way in (framework thread): `Heart()` starts the sequence in a DPS on
  both screens (`SequenceMath` parts; `LoopReader.BaseControls`/`SetSpeed`/`Hold` write speed and the held frame on both
  characters, the local one included, and own speeds go back on every end; `DepthTrack` finds the deepest frame from the
  bend's notes; `PartnerLoopSync` pauses), `ComeAlone()` is the bar's Cum, `CleanUp`/`CleanAll`. One event per climax:
  `cx`, `cl <shaft> <body> [aim]`, `cc`; who comes is worked out on each screen (`ClimaxMath.Together`/`Alone`). Writers in the
  Climax slot, in this order: `CumEyes`, `BodyClimax` (waves; `BodyReactions.Clench`), `ShaftClimax` (throbs).
- Cum: `Cum` (+ `.Ropes`, `.Keep`, `.Draw`) is S&G's pieces, ropes and kept cum, pure behind `ICumWorld`/`ICumCanvas`;
  `CumStage` is the game side, a bone writer that must stay between `BodyPipeline` and `StandIns` (the tip as it throbs, the
  skin as everything left it: `SkinFrame`). `StandIns` is the pool of hidden characters wearing `ModelWriter.Fluid` models
  (62 blobs and 8 ropes each; S&G's "Splats" shape is a generated gob per blob, `StandInShape.CumSplat`) in a `FluidMaterial` per colour, redirected through a Penumbra temporary collection; `fluids`
  reuses it. Style and tip travel as profile keys `cs ct`. `Windows/ClimaxBar.cs` draws the climax bar, the aimed
  cum's click (`SkinPick`, shared with `SpotEditor`) and the tip marker; with "Hide with UI" off, `Plugin.ApplyUiHide` stops
  Dalamud hiding the plugin and `DrawInterface` hides everything but the bar itself.
- `LickClean` (lick-clean, PoseKit's own): the bar's "Lick clean" while the partner has cum on their skin; a spot picked on them
  (`ClimaxBar.BeginLick`), the kiss lean to it with a lick's nod (a writer in OralTits right after `Oral`), and
  `Cum.CleanNear` round the spot. Events `lk <spot> <normal>`, `lkc` (the mouth is there: clean), `lkx` (couldn't reach).
  In an emote or a DPS there's no lean, the cum just goes.
- `RubClean` (own): "Wipe off", the same with a hand (`DpsHands.WipeHelp`, helper kind 4), smears through
  `Fluids.Smear` then `WipeOff`; one event `rb <spot> <normal>`, both screens run the same timeline.
- `MouthCum` (own): a shaft that came in a mouth leaves cum on the lips (`Fluids.Mouth.cs`) and the bar offers Swallow
  and Spit (events `sw`, `sp`); last writer in the Climax slot.
- `Milking` (own interface; the rules are S&G's Grab Tits and Milk key): the bar's "Milk yourself" and "Milk your
  partner", toggles. Two helping hands of kind 4 (`DpsHands.MilkHelp`) land on the front of each breast as read from the
  skin (`DpsHands.Breasts.cs`, S&G's GrabTitsFrontVertex, kept in the breast bone's own space so they go with it; the bone's
  guess sat on the collarbone of a big chest). `Milking` moves the breasts with S&G's motions (each in turn, squeeze, roll,
  pull, bounce; `GrabTitsMode`, `GrabTitsSpeed`, "Milking hands" in the hand settings) through its bone spring and
  `GrabTargets`, squeezed more on the hand's beat (`FluidMath.MilkStrength(byHand)`: every 0.95 s, flowing 0.7). Milk comes
  only out of the breasts a hand is really on (`DpsHands.MilkHeld`, `Fluids.MilkWhile(who, on, sides)`). With an animation
  or a hand or breast DPS on, the arms stay, the breasts are only pressed and both give milk. A writer in OralTits after
  `TitsStroke`. Events `ms 0|1 [mode speed]`, `mo 0|1 [mode speed]`.
- Pee (own; `Fluids.Pee.cs`): the bar's Pee and Aimed pee (setting `PeeOn`), a 6 s stream out of the tip, or the pussy as
  squirt has it. It is the cum's own pieces thrown with `Cum.Throw(pee: true, strand)` in `CumStyle.Pee`'s look, so it
  flies, lands and is kept and cleaned as cum is; where it lands it replaces what was there (`WashNear`, `WashFloor`).
  The aim is the aimed cum's (`CumStage.SetAim`). On a mouth DPS it goes in the mouth (`MouthCum.TookPee`), with the same
  Swallow and Spit. One event: `pe [who x y z]`.
- Washing off and cum over time (cum-wash-and-drip; the rules are Cummy's, the same author's plugin, on kept pieces
  instead of body-part stages). `Wash/WashClock` (pure) is Cummy's timing: a rinse per 5 s of a stay in water, per
  `RainWashMinutes` outdoors in rain, numbered 1 to 3. `Wash/WashWatch` (framework thread, from `CumStage.Tick`, once a
  second) looks at every body in `Cum.KeptOwners`: swimming (the player by conditions, others by `Character.IsSwimming`),
  Cummy's bath item list within 1.2 m, rain weathers 7/8/10 in outdoor territories; the floor has a rain clock too.
  `Cum.Rinse(owner, index, cause)` takes a third, half the rest, then all. `Cum.Time.cs` (stepping thread, once a second)
  drips and dries: each body every `CumDripSeconds` sends one run from a kept piece (`KeepRunOnSkin` with `source`), a
  landed piece three times at most, a run's drop once and three runs deep, none over 200 on the body or 500 kept; a run
  cut short lets a drop fall (`Throw`, the piece carrying `Born`/`Depth`). What dripped keeps its source's `Born`, so
  it dries with it. `Cum.TryCameClean` → `CumStage.CameClean` → `ClimaxService.CleanedBy` (eyes, lips, holes; no `cc`)
  and the player's chat line. Each screen works it all out; nothing is sent. Unlike Cummy, no setting locks Clean up.
- Kept cum and clothes: a body's skin is another set of points once its clothes change, and a kept piece knows its
  point by number (`Points` is the skin it fits). `Cum.Refit` finds each again by the point's rest-pose place
  (`ICumWorld.SkinRest`/`SkinNear`, 3 cm); where the new skin has nothing there (clothes over it) the piece waits
  unseen and comes back with the skin. Before this, dressing made all of a body's cum vanish.
- Seen by others (`Shared/`, seen-by-others; the plan is in `openspec/changes/seen-by-others/`): `SharedWire` (pure) is
  two public SimpleHeels tags, `PoseKitSeen` (`S1|token|with-hash|state|events`: the state whole each time, a ring of 12
  moments; a reader's first sight is a baseline) and `PoseKitBody` (`B1|rev|profile words`). `BodySharing` (framework
  thread) publishes this player's own (`ShareBody`; silent while `BodySync.Muted`) and, with `WatchOthers`, reads sharers
  within 30 m of the camera, pairs two only when each names the other, and draws up to `WatchBodiesMost`. Both settings
  are on by default since 3.5.0.24 (`SharingOnByDefault` switches an older config over once). Everything reaches the stages through `BodySync`, and those three calls are the whole list of what
  a watched player can do here:
  - Profiles: `AddProfileKey(name, own, theirs, parse)` returns a `PerBody<T>` beside the stage's one copy for the
    partner (`AddWatchedKey` for a stage that puts several keys together). `DpsSessions.WhoseOf` answers
    `BodyWhose.Watched` / `WatchedSentNone`, read like `Partner` / `PartnerSentNone`.
  - What lasts: `AddSharedState(name, own, watched)`. `own` goes in the tag's state, `watched(who, with, value)` runs on
    a change and with null when it ends or they leave (`d` is `BodySharing`'s own: a `DpsSessions.Scene` marked
    `Watched`). States: `sh cw rt sp hg gr ms mo ss ty rl`.
  - Moments: `OnWatched(verb, (who, with, args))`, played from the ring: `cx cl cc sl ks pe fd mk sw sp lk lkc lkx rb`.
    `BodySync.Sent` taps every sent event, paired or not; only these verbs are published.
  A verb with no watched handler goes nowhere: `ud`/`ua`, `rq`/`ra`, `rw`, `start`/`end` and every non-body line must
  stay that way. A watched handler only draws: it never sends, never moves a character, never touches the local player
  or their partner, and nothing of `Toys/`. Stages keep watched pairs in extra slots (`DpsHands.HugSlots`, `MilkSlots`,
  `CleanSlots`, the grabs array) or per-actor dictionaries. `DpsSpeed` drives watched animations too (its `watched` and
  `sequenced`), and `ClimaxService`'s `WatchedSeq` is the pair's sequence without the hold at the deepest frame.
  `BodySync.WatchedBodies` is the roster for stages that walk everyone. What there is one of per screen (a drip set, a
  string, a flood) is shared with watched bodies. Positions are the game's: a lined-up pair is seen lined up only if
  their offsets go through SimpleHeels.
- `ClimaxBar` is a round hub with a ring of buttons that opens under the mouse (not a heart); a new action is one
  line in its `petals` list.
- `Fluids/` (fluids): `Fluids` (+ `.Runs` squirt and milk, `.Drips` with the puddles, `.Strings` with hole use and the
  pull-out rope, `.Flood`) is the cum stage's guest (`IStageGuest`: stepped right after the cum, same bodies read), for the
  two in the pairing; requests from other threads wait in its queue. Pure rules in `FluidMath`, settings in `FluidSet`/
  `FluidSpots` (profile keys `fl fs`). Each screen works everything out from the DPS, `BodyClimax.Started` and
  `ClimaxService.ShaftCame`; only Push out (`fd <hole>`) and Shoot milk (`mk`) are sent. One drip set, string, rope and
  flood at a time. Stand-ins have a `StandInShape` (cum, squirt, milk, drip), a generated model each, sized as S&G's;
  puddles and flood pools go into the kept cum (`Cum.AddFloorBlob`), the pull-out mess through `Cum.Throw`.
- Fluids and cum look are PoseKit's own where S&G's couldn't be made out (behaviour stays S&G's): cum 35% see-through and
  a little wider on skin, ten kept stand-ins (620 blobs), a landed piece spatters and runs down the skin
  (`Cum.KeepRunOnSkin`, `SkinFrame.Run`), on the head only face skin takes cum, drips and strings thicker, "Full belly size".
- `SkinFrame.After` measures what moved or resized each bone after the bone stage (Customize+ reshapes bodies there, every
  frame) and puts it on the next frame's skin, as S&G's Pre/Post does; without it cum sinks into reshaped thighs.
  Stand-ins are unlinked from Customize+ (`StandIns.NotThePlayers`), which otherwise treats them as copies of the player.
- The body features' interface is PoseKit's own (own-interface): the climax bar instead of S&G's heart, the DPS row as
  whose / where / Start, the spot markers (ring, dotted path, diamond, arrow) and the Body settings' sections (DPS, My body,
  On screen, Hands and mouth, Reactions, Cum and fluids, Sounds). Behaviour, ranges and defaults stay S&G's; don't bring
  its look or wording back ("heart", "TOP/BOT"), except the word DPS. `Configuration` keeps its `Heart…` names so saved
  settings carry over.
- `Windows/DpsWindow.cs` (`/posekit dps`, a quick key, the quick library's button) shows the running DPS and draws
  `DpsPanel`'s row, the same one the Together panel draws.
- Debug only (the test partner is now the first companion): `BoneTest` (`/posekit bonetest [bend]`), `StandInTest` (`/posekit standintest`, `/posekit fluidtest [rrggbb]`) and "Debug: body tests" in
  the settings (genitals, notes, spot markers, a DPS forced with the target on this screen, each reaction alone).

**Real toys** (`Toys/`, toys change, S&G's Toys.cs/ToyMixer.cs/ToyLink.cs): `RealToys` feeds the player's own hardware
toys from `BodyReactions.Impact`, `DpsState.DepthChanged` and `HandMoved`, for the local character only; `ToyMixer` (pure:
level, pulses, `ToyStroke`, `ToyGate`) and `ToyLink` (its own thread, Buttplug C# to Intiface Central on this PC, latest
value only, zero when the game is quiet 0.5 s) are S&G's files nearly as they are, formatting included. Off until turned
on; Stop button, `/posekit toys stop` and a quick key zero everything and turn it off. Nothing about toys may ever go in
a pairing message: no `BodySync` in `Toys/`. The in-game Toybox is `Body/Toybox/`.

**Freecam** (`Camera/`): see `PoseKit/Camera/README.md`.

**Movement lock**: `MovementSuppression` holds the character with freecam's proven set: movement inputs blocked,
the game's ForceDisableMovement counter (what actually stops movement; input hooks alone don't) and the emote
controller's cancel check forced to "don't cancel" (without it a key press half-cancels the emote under the counter,
leaving the character sunk and circling). Held per owner, so freecam and `PoseLock` never release each other, and
acquired only from a still character (`FreeCamService.CharacterStill`). `PoseLock` arms on `PoseTrigger.Played`
(releasing any current lock so PoseKit's own transitions aren't blocked), locks once the pose is reached and the
character is still, and releases on Unlock, pose end, a player-typed pose (outside an 8 s grace after a play),
combat, zone change, logout or unload. Unlock never ends the pose.

## Conventions

- Match the existing style: `///` comments on members that explain *why*, not restating the code; LF line
  endings, 4-space indent (`.editorconfig`).
- User-facing messages go to chat as `[PoseKit] …` (`ChatGui.Print`/`PrintError`).
- ImGui is `Dalamud.Bindings.ImGui` (ImGuizmo is available too); use `ImRaii` for scoped style/disable.
