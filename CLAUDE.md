# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

PoseKit is a Dalamud plugin (C#, FFXIV) for posing: Penumbra animation-mod discovery, live render offsets,
presets with anchors, partner pairing over `/tell`, Bone Align, alignment memory, a quick library UI and a freecam.

## Build and release

- Build: `dotnet build PoseKit/PoseKit.csproj -c Debug -p:Platform=x64` (output in `PoseKit/bin/x64/Debug`).
  CI builds `--configuration Release` on windows with .NET 10 and Dalamud from `%AppData%\XIVLauncher\addon\Hooks\dev`.
- `Penumbra.Api` and `Luna` are git submodules built from source (`git submodule update --init --recursive`);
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
- The applied offset is layered: base (preset/manual) + partner-anchor correction + bone-align correction.
  Only `PoseTrigger` composes these (`ComposeOffset`/`Subtract`); `GetOffsetForNewPreset` strips the bone layer.
  Manual edits must go through `ApplyManualOffset`. `OffsetGeneration` bumps on every reset/new play, and
  in-flight work (Bone Align, seat placement) cancels when it changes.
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
button, the partner's `posekitloopsync`, or a paired play (`SyncLoopsAfterPlay`), and pauses during Bone Align. Resync
(`EmoteSyncCommand`) is the other one: it restarts everyone nearby. `LoopReader` is adapted from Entwine (MIT,
`THIRD-PARTY-NOTICES.md`, shipped in the plugin zip).

**Slappy & Grabby** (`Slappy/SlappyBridge.cs`, `Windows/SlappyPanel.cs`): everything done to bodies is asked of Slappy & Grabby through its
IPC (`GrabbySlappy.*`, API version 2): DPS start/end/stop, pairs, speed and the heart buttons. PoseKit bends, links and syncs
nothing itself; its own body code (the 3.5 testing builds, branch `body-rework`) was dropped because it broke with each of
their updates, so don't rebuild it here. Most gates answer only on the framework thread: windows queue calls and read the
last poll (`Tick`). The section shows only when the plugin is installed. Plays (`OnPlay`: library,
presets, and typed poses while paired; `SlappyWithPlay`, Ask by default) start what was picked for that animation before
(`SlappyPlays`, by `PlayContext.Key`). Otherwise Automatic starts when the names give the spot (`SlappyActs`) and the role
label or differing sexes give the side, and anything less asks in `SlappyWindow`, as does a refused automatic start. The
link ends with its pose or the next play; the taking side waits a second longer and skips a link already running, so two
PoseKits don't both start it. They have no gate for resting hands,
hug, kiss, slaps, undress or toys.

**Lalafells** are left out of loop sync and Line up (`Lalafells.Is`: own or drawn race).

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
- No retries or acks on either path. Over tells, only the capture reply, the Bone Align announcement, the override
  state on a new pairing, a mod share's connection line and its "not accepting" answer are sent without a click.
- 3.1.x used a Cloudflare relay (`posekit-relay`); it was deleted with 3.2.0.0 and its code removed. Don't bring back
  a server, for messages or for files: Cloudflare usage is billed against an account shared with Oathbound, and the free
  alternatives were too small or unreliable. Mod sharing is direct between the two PCs for this reason.
- Groups (the plan is in `openspec/changes/group-pairing/design.md`; its body parts were dropped with the body code): a
  pairing holds up to three others (`PairingState.Members`, `GroupId`), a full mesh with no host. `Peer` is the member
  in focus, "the picked one" (`Focus`, `/posekit with`, targeting with `PickByTarget`), so everything written for one
  partner (Line up, Bone Align, the Slappy & Grabby bridge) acts with them. `GroupRoster` (pure) holds the roster rules:
  `posekitginvite`, `posekitgjoin`, `posekitgroster` go to each member by itself, a roster is taken only from a member
  or the inviter, adds only and never removes (leaving is `posekitunpair`). `posekitcaps g1` says a build knows groups;
  one that doesn't is never put in a group of three. `PairingTransport.SendGroup` is one outbox event addressed to the
  group id's hash plus a tell to each member the outbox can't reach; the tell queue is capped at 16 and a `repeatKey`
  keeps only the latest of a repeating line. A pairing of two sends exactly the old lines. `CoupleQueueService` holds a
  pick per member and plays when every non-solo member has one (60 s); the joint play's anchor is the roster's first
  member; `SceneRoles` takes three or four roles (`posekitrole @<sceneId> …`, `posekitrolego`, `posekitrolecancel`).
  Loop sync runs with every member; couple presets and mod sharing stay with the picked member.
- Kept pairings (`PairingKeeper`, setting `KeepPairings`, on by default): a pairing lasts until someone unpairs. It is
  saved per character (`Configuration.SavedPairings`) and comes back at login with every member *away*
  (`PairingState.IsAway`/`Here`): nothing is sent to someone away, and the queue and the joint anchor don't count them.
  Only `PairingListener.Presence` reaches them: a `posekitcaps` hello once they stand near (four at most, since someone
  without PoseKit sees each as a tell), and any line heard from them brings them back (`MemberBack`). A member not near
  and silent 30 min goes away instead of being dropped. A hello from someone who isn't a member is answered with one
  unpair (`AnswerStale`), which is how an Unpair reaches a member who was away. With the setting off, the old two-hour
  timeout applies.
- Block (`PairingKeeper.Block`, `Configuration.BlockedPlayers`, `/posekit block|unblock`, the context menu, Settings >
  Pairing): every line of a blocked character is dropped at the top of `Handle`, invites included; blocking a member
  leaves the pairing first.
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

**Bones** (`Bones/`): `BoneAlignService` samples bones and corrects the bone layer; `AlignmentMemory` persists
results per animation in `alignments.json`; `AutoAlignCoordinator` re-aligns remembered animations and saves
hand nudges. `AlignOrigin` (Manual/Memory/Nudge) decides what gets recorded and whether emotes resync.
With Slappy & Grabby installed (`Plugin.BoneAlignOffered` false) Bone Align is hidden in the window, its quick key does nothing and
auto-align from memory doesn't run; a hand nudge is still remembered. Without it everything works as before.

**Quick library** (`Library/`, `Windows/QuickLibraryWindow.cs`): `LibraryIndex` flattens discovered options;
`LibraryContextResolver` picks Standing, Seated or Bed context from `SeatReferenceService`; `SeatPlacement` moves
groundsits/emotes played while seated onto the seat (stand-up retry, hip snap). `PlayDispatch` is the single
click path. The library window is PoseKit's only main window (`/posekit`, the plugin installer's Open, the server info bar):
the old `MainWindow` was removed. Its header has the tools (Resync, Unlock, Freecam, Settings, support links); from 900 px wide a
right rail holds Pairing, Live Offset, Together and Bone Align (`DrawRail`), narrower they fold above the animations with the
pairing strip. The Presets place is `PresetButtonsPanel` (save form, filters, management). `PenumbraPosePanel` is only kept for
`TryPlayByHash`, `TryPlayByLabel` and `TryDrawQuickTriggerButtons`; its `Draw` is no longer shown anywhere.
`LibraryIndex` holds only options that play an animation (`LibraryIndex.Plays`: a trigger and a `.pap`); a mod's other options
(SFX and VFX add-ons, also ones that got a trigger from a "(/dote)" in their name) are listed separately
as `LibraryView.SettingsOf` toggles under each mod and applied with `PlayDispatch.ApplyGroupChange`.

**Three or more**: the `3+` type filter (`LibraryTypeFilter.Group`) lists options whose names say so (`CoupleNames.IsForThreeOrMore`; three bracketed role parts alone don't count, those are often variants of a couple's side); the Solo, Couple, FxF and MxF filters leave those out (`LibraryBuckets.Classify`).

**Pairing tags** (`Library/DeclaredTags.cs`, `PairingTagService.cs`): each option's `FxF`, `MxF` or `M/F x F` state comes only from evidence, strongest first: the player's right-click tag, parts recorded by Bone Align (`ContactEvidence`), words naming the act (`NameGuess`, Strong), the author's role code or solo mark, any installed mod's byte-identical animation, a literal label, and other words in its names. The rule: a couple scene is `MxF` unless named acts show no penis is needed (those are `M/F x F`), explicit no-penis acts are `FxF`, and male-only scenes are `MxF`. Author codes are often wrong, which is why act words outrank them. Identical files share their best word reading, and a non-list group's options share a tag. Don't infer from bone tracks: penis tracks appear in F/F animations. `AnimationHasher` identifies animations by `.pap` content in the background, so tags and alignments carry across renumbering and packs. `LibraryBuckets` sorts rows into Fits and Doesn't fit; only a stated solo removes one. `ContactObserver` measures closest parts during paired plays, and its results stay suggestions in the row's menu.

**Scenes** (`Library/SceneRoles.cs`): a name like `(Dom-Confirm/Sub-Sweep)` or `[Sub-Gsit1, Dom-Gsit2]` whose two triggers exist on the option is a scene; anything less clear keeps the queue flow. Play together offers the partner their role through `posekitrole` and plays this side only on `Accepted`; a partner's Swap declines and sends the reversed offer.

**Recents** (`Library/RecentPlays.cs`): `PlayDispatch.PlayOptionTrigger` records every mod play per partner or solo, and the quick library lists them as a place of their own, ignoring type filters.

**Favorites** (`Library/Favorites.cs`): starred options (`modDirectory|group|option`, ones with triggers) in
`Configuration`; both windows list them in a Favorites section above the mods (playable there).
`Favorites.Adopt` (after each scan) moves a star whose mod folder is gone to the same option of its reinstalled copy ("Name (2)").
There are no categories. The library is a list of places (all, recent, favorites, presets, mixes, then each mod) beside
a grid of tiles of what's there, filtered to the current context; under 480 px wide the places become one picker. A tile
shows the option's stick figures, name, tag and triggers; clicking it picks it, and the picked option's row (scene, play
buttons) stays under the grid (`DrawDetail`). Within a mod the tiles sit under their option group's name (`DrawAnimations`). `DrawGrid` skips tile rows out of view. A mod's settings
open from a button on its place's title line. `LibraryBuckets.IsAside` (one-person idle and emote replacements, unless starred)
keeps options out of All animations only (`LibraryView.AllTree`); they show in their mod's place and under the Solo filter.

**Mixes** (`Library/Mix.cs`, `Windows/QuickLibraryWindow.Mixes.cs`, `Configuration.Mixes`): a scene the player puts together, an animation
for each of two roles from any mods. `Mixes.Play` plays this side alone, or while paired offers the partner the other role through
`CoupleRelayOutbox.StartRole` (the same `posekitrole` line as a scene, so older builds accept it) and plays on `Accepted`; the
partner's side finds the animation among their own mods. A saved mix is replaced, never edited in place, since its preview is
kept by object identity (`WireMaker.Get(key, pick)`).

**Playlists** (`Library/Playlist.cs`, `Windows/QuickLibraryWindow.Playlists.cs`, `Configuration.Playlists`): an ordered list of
steps, each a `Mix` of its own (two roles), made with the mix role editor. `PlaylistRunner` (session only) holds the playing
list, the step and the player's role; it moves only on the player's Previous, Again and Next, and each step is `Mixes.Play`, so a
partner is asked for every step. Its bar (`DrawPlaylistBar`) stays above the library in every place. Stop ends the list, not the pose.

**Previews** (`Wires/`, adapted from Plappy, GPL-3.0): `WireFiles` picks one `.pap` per trigger (the player's body, the
loop), `WireHavok` loads it with the game's own Havok and samples 22 joints without playing it on anyone, and `WireMaker`
does one file per tick for tiles on screen only, kept in `wireframes/` by path, size and time. Every figure stands on one
spot facing one way, as a joint play puts them. An option has more triggers than people, so `WireSides` keeps one figure
for a solo option, two for a couple and up to four for 3+: different motions, loops of one length first. Setting `LibraryPreviews` turns it off.

**Persistence**: settings in `Configuration` (including saved mod download links and the sharing toggles); the plugin config dir also holds `alignments.json`,
`seat-snap.json`, `pairing-tags.json` (player tags and the file hash cache), `recents.json` and
`contact-observations.json`. These files save via a temp file, and an unreadable
one is renamed to `.bad` on the next save rather than overwritten. `shares/` holds packages in transit only and is
emptied on load and unload. `wireframes/` is a cache and can be deleted.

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
