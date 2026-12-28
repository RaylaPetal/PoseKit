<div align="center">

# ✨ PoseKit ✨

</div>

---

PoseKit takes the fiddly parts out of posing and animations. It finds the animation mods you already have, lets you nudge your character into exactly the right spot, and remembers it all so you only have to set up once.

---

## 🌸 Features

### 🎭 Animation Browser
Find the animation mods in your Penumbra library for you.

### 🎯 Live Offset
Drag your character into position via Simple Heels.

### 📚 Presets
Save any pose, including its position, as a named preset and replay it with one click. Organize large libraries with groups, search and filters.

### 📍 Anchors
Presets can remember *where* they happened: a spot in the world, a piece of furniture, or your partner. When you play them again, you land right back in place.

### 💞 Pairing
Pair up with someone to play together: target them and press Pair, or invite them by name. Both of you need PoseKit 3.2 or newer (3.0 works too; 3.1 doesn't).
A pairing lasts until one of you unpairs: it is still there after a logout, and picks up again when you're near each other. Right-click someone and choose Block in PoseKit (or `/posekit block Name@World`) to stop them pairing with you.
Up to four can be paired at once: any of you invites the next one in the same way, and everyone in it needs a build with groups.

### 🦴 Body (DPS)
Play an animation together whose name says what it is, and PoseKit lines you up and bends the penis into its spot, as
Slappy & Grabby does. The DPS row under Together starts one for any animation. Soft penis and ball physics come with it.
With no animation at all, hands, mouths and breasts still work: the characters kneel, lean and reach by themselves.
Hug and Kiss in the round menu put your arms round your partner or lean in for a short kiss, and a held key with the
mouse wheel crouches you down a notch at a time.
Faces move with it (expression styles, the tongue, drool from a point you click), picked parts of your body can hang limp, the DPS row has an
animation speed for both of you, and your own toys can follow your character through Intiface Central on your PC.
Slap puts a ring on each part of you and your partner: click to slap it, hold and drag to grab it, hold on skin to rest
a hand. Undress takes off what's worn under your hand (your partner is asked; needs Glamourer), and hair hangs again
under a head a kiss or a lean tipped. The toy remote lets a partner you allow buzz the
toys your character wears in game (a vibrator, a plug, a ring, clamps), with patterns and a level for each.
Companions are characters of your own beside you, on your screen only, that take every body feature in place of a
second player, and the body features go on in GPose, where a scene can be posed between the actors there.
The Toybox puts a toy in either hand (a dildo, a double, a tentacle, a flared one, a sleeve, a wand) and moves it in and
out of a spot, yours or your partner's.

### 🔄 Emote Sync
Restart everyone's emotes nearby at the same moment, or use **Sync with partner** to match only your partner's animation to yours without restarting either of you. Animations you play together stay in step on their own.

### 🧲 Line Up
In any pose or emote, press **Line up** to stand on your partner's spot, facing their way. Nudge buttons move you by a centimeter or turn you by a degree.

### ⌨️ Quick Controls
Set your own keys for the things you use most, show your pairing in the server info bar, or clear everything PoseKit draws off the screen for a picture. All of it is off until you turn it on in Settings.

### 🎥 Free Camera
Unlock the camera and fly around freely.

---

## 📦 Installation

1. Add the following repo:
   ```
   https://raw.githubusercontent.com/RaylaPetal/PoseKit/master/repo.json
   ```

---

## 🚀 Getting Started

| Command | What it does |
|---|---|
| `/posekit` | Open or close PoseKit |
| `/posekit lib` | Open or close the quick library |
| `/posekit lineup` | Stand on your partner's spot, facing their way |
| `/posekit sync partner` | Match your partner's animation to yours |
| `/posekit sync` | Resync nearby emotes |
| `/posekit unlock` | Let your character move during a PoseKit pose |
| `/posekit clear` | Hide everything PoseKit draws, or bring it back |
| `/posekit tfc` | Turn free camera on or off |
| `/posekit changelog` | Show what's new |

---

## 🔒 Pairing and privacy

PoseKit has no server. Pairing messages travel in one of two ways:

- **Through sync**, when your partner is standing near you and you're synced (any sync), both with SimpleHeels:
  PoseKit puts your last few messages in a SimpleHeels tag on your character, and your sync delivers it. No tells and nothing in chat. Anyone synced with you can read that tag: what you pick or offer, preset
  names, offsets and hashed mod names. Each message names its recipient only by a short hash of their name and world.
  You can turn this off in Settings > Pairing.
- **As hidden tells**, to everyone else: the first invite to someone you aren't synced with, a partner who isn't
  nearby, or anyone without SimpleHeels. PoseKit hides them on both sides, but other tell windows may still show them.

Who a message is from always comes from the game, never from its text.

In a group of three or four, each of you messages the others directly; nobody is the host. What you do with one member
is sent to the others too so they can see it, except what only concerns the two of you (an ask and its answer, a mod share).

Real toys are driven only on your own PC, through the toy server you run there. Nothing about them is ever sent to
your partner or anyone else. The toy remote and the Toybox are in game only and never drive a real toy.

---

## ☕ Support PoseKit

**[Ko-fi](https://ko-fi.com/raylapetal)** · **[Patreon](https://www.patreon.com/RaylaPetal)** · **[Discord](https://discord.gg/87eMbV4FU9)**

---

## 🙏 Credits

PoseKit learned from and adapted techniques in these open-source plugins. Thank you to their authors:

- [SimpleHeels](https://github.com/Caraxi/SimpleHeels): the render offset and pose identification
- [Cammy](https://github.com/UnknownX7/Cammy): freecam input handling
- [Ktisis](https://github.com/ktisis-tools/Ktisis): smooth freecam movement and raw keyboard input
- Entwine by Choco: matching animation loops (MIT, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md))

---
