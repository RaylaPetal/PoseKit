using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body.Dps;

namespace PoseKit.Windows;

/// <summary>This player's hands in a DPS, as Slappy &amp; Grabby's Hands section has them: each hand's own speed, amount,
/// fingering and stroking settings (the partner sees them as set here), and the arm's tuning, which is each screen's
/// own.</summary>
public static class BodyHandsSettings
{
    private static float Scale => ImGuiHelpers.GlobalScale;
    private static readonly Vector4 Lit = new(0.45f, 0.9f, 0.55f, 1f);
    private static readonly string[] Froms = ["The side", "The top", "Underneath"];
    private static readonly string[] ThumbWays = ["The tip", "The base"];
    private static readonly string[] TapWays = ["Only a soft one", "Never", "Always"];
    private static readonly int[] modeWas = new int[2];
    private static int picked = 1;

    /// Draws the sections; true when something changed (the caller saves).
    public static bool Draw(Configuration c, DpsHands hands)
    {
        var changed = false;
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (ImGui.TreeNode("Hands##PoseKitHands"))
        {
            for (var pick = 0; pick < 2; pick++)
            {
                if (pick == 1) ImGui.SameLine(0, 0);
                var used = me != 0 && hands.ModeOf(me, pick) != 0;
                using var colour = ImRaii.PushColor(ImGuiCol.Button, used ? Lit * new Vector4(0.6f, 0.6f, 0.6f, 1f) : ImGui.GetStyle().Colors[(int)(picked == pick ? ImGuiCol.ButtonActive : ImGuiCol.Button)]);
                if (ImGui.Button(pick == 0 ? "Left##PoseKitHandPick" : "Right##PoseKitHandPick", new Vector2(70 * Scale, 0))) picked = pick;
            }
            var side = picked;
            var set = side == 0 ? c.HandLeft : c.HandRight;
            using (ImRaii.PushId(side == 0 ? "PoseKitHandLeft" : "PoseKitHandRight"))
            {
                changed |= Slider("Speed", set.Speed, 10f, 240f, "%.0f a minute", 80f, x => set.Speed = x, "");
                changed |= Slider("Amount", set.Amount * 100f, 10f, 100f, "%.0f%% of it", 60f, x => set.Amount = x / 100f,
                    "On a shaft: how much of it the strokes take.\nOn a pussy: from rubbing her (low) to the fingers in (high).");
                // The one the hand is doing now opens as it starts, and is lit.
                var mode = me == 0 ? 0 : hands.ModeOf(me, side);
                var turned = mode != 0 && mode != modeWas[side];
                modeWas[side] = mode;
                if (turned) ImGui.SetNextItemOpen(mode == 1);
                bool fingerOpen;
                using (ImRaii.PushColor(ImGuiCol.Text, Lit, mode == 1))
                    fingerOpen = ImGui.TreeNode("Fingering##finger");
                if (fingerOpen)
                {
                    changed |= Slider("Left / right##finger", set.FingerLeft * 100f, -5f, 5f, "%.1f cm", 0f, x => set.FingerLeft = x / 100f, "Toward her left (+) or her right (-).");
                    changed |= Slider("Up / down##finger", set.FingerHigh * 100f, -5f, 5f, "%.1f cm", 0f, x => set.FingerHigh = x / 100f, "Up her body (+) or down, toward her feet (-).");
                    changed |= Slider("Forward / back##finger", set.FingerForward * 100f, -5f, 5f, "%.1f cm", 0f, x => set.FingerForward = x / 100f, "Toward her front (+) or her back (-).");
                    ImGui.TreePop();
                }
                if (turned) ImGui.SetNextItemOpen(mode == 2);
                bool strokeOpen;
                using (ImRaii.PushColor(ImGuiCol.Text, Lit, mode == 2))
                    strokeOpen = ImGui.TreeNode("Stroking##stroke");
                if (strokeOpen)
                {
                    changed |= Pick("Grip from", set.From, Froms, x => set.From = x);
                    changed |= Tick("Thumb end by the arm##PoseKitThumbAuto", c.HandThumbAuto, x => c.HandThumbAuto = x, "The thumb points to the tip or the base, whichever keeps the wrist straight for where your arm comes from. Off: as picked below. For both hands.");
                    using (ImRaii.Disabled(c.HandThumbAuto))
                        changed |= Pick("Thumb toward", set.Thumb, ThumbWays, x => set.Thumb = x);
                    changed |= Slider("Left / right##stroke", set.Left * 100f, -10f, 10f, "%.1f cm", 0f, x => set.Left = x / 100f, "");
                    changed |= Slider("Up / down##stroke", set.Up * 100f, -10f, 10f, "%.1f cm", 0f, x => set.Up = x / 100f, "");
                    changed |= Slider("Thickness", set.Thick * 100f, -2f, 4f, "%+.1f cm", 0f, x => set.Thick = x / 100f, "Stroking only.");
                    ImGui.TreePop();
                }
                var tap = side == 0 ? c.TapLeft : c.TapRight;
                if (turned) ImGui.SetNextItemOpen(mode == 3);
                bool tapOpen;
                using (ImRaii.PushColor(ImGuiCol.Text, Lit, mode == 3))
                    tapOpen = ImGui.TreeNode("Tapping##tap");
                if (tapOpen)
                {
                    PoseKitUi.TextWrappedDisabled("A flaccid penis can't be stroked, so the hand taps it instead: the fingers flick onto it and it swings back.");
                    changed |= Pick("Tap##tapway", tap.Motion, TapWays, x => tap.Motion = x, "When this hand taps a penis instead of stroking it.");
                    changed |= Slider("Speed##tap", tap.Speed, 20f, 200f, "%.0f a minute", 60f, x => tap.Speed = x, "");
                    changed |= Slider("Strength##tap", tap.Strength * 100f, 10f, 100f, "%.0f%%", 50f, x => tap.Strength = x / 100f, "");
                    changed |= Slider("Left / right##tap", tap.Left * 100f, -10f, 10f, "%.1f cm", 0f, x => tap.Left = x / 100f, "Toward their left (+) or their right (-).");
                    changed |= Slider("Up / down##tap", tap.Up * 100f, -10f, 10f, "%.1f cm", 0f, x => tap.Up = x / 100f, "");
                    changed |= Slider("Forward / back##tap", tap.Forward * 100f, -5f, 5f, "%.1f cm", 0f, x => tap.Forward = x / 100f, "Further out in front of them (+) or closer (-).");
                    changed |= Slider("Turn##tap", tap.Turn, -90f, 90f, "%.0f°", 0f, x => tap.Turn = x, "Round them: the hand comes more from their left (+) or their right (-).");
                    changed |= Slider("Tilt##tap", tap.Tilt, -60f, 60f, "%.0f°", 0f, x => tap.Tilt = x, "The fingers toward them (+) or away (-).");
                    changed |= Slider("Roll##tap", tap.Roll, -90f, 90f, "%.0f°", 0f, x => tap.Roll = x, "The hand rolled round its fingers.");
                    ImGui.TreePop();
                }
            }
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Milking hands##PoseKitMilkHands"))
        {
            PoseKitUi.TextWrappedDisabled("What your hands do with the breasts while you milk yourself or your partner. Your partner sees the same.");
            changed |= Pick("Motion##PoseKitMilkMode", c.GrabTitsMode, Body.Climax.Milking.ModeNames, x => c.GrabTitsMode = x);
            changed |= Slider("Speed##PoseKitMilkSpeed", c.GrabTitsSpeed * 100f, 25f, 300f, "%.0f%%", 100f, x => c.GrabTitsSpeed = x / 100f, "");
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Arms (this screen only)##PoseKitArms"))
        {
            PoseKitUi.TextWrappedDisabled("How every arm reaching in a DPS is posed here. Nothing of this is sent.");
            changed |= Slider("Elbow out##PoseKitArm", c.ArmElbowOut, -1f, 2f, "%.2f", 1f, x => c.ArmElbowOut = x, "How far the elbow points out to the side for a grip.");
            changed |= Slider("Elbow down##PoseKitArm", c.ArmElbowDown, -1f, 2f, "%.2f", 0.5f, x => c.ArmElbowDown = x, "");
            changed |= Slider("Elbow back##PoseKitArm", c.ArmElbowBack, -1f, 2f, "%.2f", 0.35f, x => c.ArmElbowBack = x, "");
            changed |= Slider("Elbow turn##PoseKitArm", c.ArmElbowTurn, -180f, 180f, "%.0f°", 0f, x => c.ArmElbowTurn = x, "Turns the elbow around the line from shoulder to hand.");
            changed |= Slider("Elbow drop##PoseKitArm", c.ArmElbowDrop, -1f, 2f, "%.2f", 0.3f, x => c.ArmElbowDrop = x, "How much the elbow hangs with gravity.");
            changed |= Slider("Elbow speed##PoseKitArm", c.ArmElbowEase, 1f, 30f, "%.0f", 6f, x => c.ArmElbowEase = x, "How fast the elbow follows; lower is calmer.");
            changed |= Tick("Steady elbows##PoseKitArm", c.ArmSteadyElbows, x => c.ArmSteadyElbows = x, "The elbow keeps its place against the upper body instead of following the hand's every move.");
            changed |= Tick("Keep the arm out of the body##PoseKitArm", c.ArmAvoidBody, x => c.ArmAvoidBody = x, "The elbow swings around both torsos. Costs a little each frame.");
            using (ImRaii.Disabled(!c.ArmAvoidBody))
                changed |= Slider("Arm thickness##PoseKitArm", c.ArmClearance, 0.3f, 2.5f, "%.2f", 1f, x => c.ArmClearance = x, "How thick the arm is taken to be for that.");
            changed |= Tick("Step into place (companions)##PoseKitArm", c.DpsPlace, x => c.DpsPlace = x, "With a companion and no animation playing, starting a hand, mouth or breast DPS moves you in front of them at the right distance, facing them. You stay there until you walk. Not with a partner: they wouldn't see you move.");
            changed |= Tick("Body moves with the hands##PoseKitArm", c.HandsBodyMotion, x => c.HandsBodyMotion = x, "With no animation playing, your upper body leans in and rocks with each stroke or squeeze, and your head looks at what your hands are doing. A slap swings the whole upper body and rocks whoever it lands on, and a hug tips the heads together and sways.");
            changed |= Tick("Kneel for a handjob##PoseKitArm", c.HandsKneel, x => c.HandsKneel = x, "With no animation playing, you go down as far as your partner's height asks when your hand goes on them, and stand up again after.");
            changed |= Tick("Ignore Customize+ turns on the arm##PoseKitArm", c.ArmCancelChanges, x => c.ArmCancelChanges = x, "A Customize+ profile that turns arm or hand bones would otherwise twist the wrist of a reaching hand. Sizes from the profile stay.");
            changed |= Slider("Shoulder help##PoseKitArm", c.ArmShoulderHelp, 0f, 1f, "%.2f", 0.12f, x => c.ArmShoulderHelp = x, "How much the collarbone moves toward what the hand reaches for.");
            changed |= Slider("Grip slant##PoseKitArm", c.ArmGripTilt, 0f, 60f, "%.0f°", 15f, x => c.ArmGripTilt = x, "");
            changed |= Slider("Hand off the penis##PoseKitArm", c.ArmHandDistance, -2f, 2f, "%.1f cm", 0f, x => c.ArmHandDistance = x, "The palm further off the shaft, or below 0 pressed in.");
            changed |= Slider("Penis fit##PoseKitArm", c.ArmPenisFit, 0.5f, 2f, "%.2f", 1f, x => c.ArmPenisFit = x, "How thick the measured shaft is taken to be for the grip.");
            changed |= Tick("Fingers wrap till they touch##PoseKitArm", c.ArmWrapFingers, x => c.ArmWrapFingers = x, "");
            changed |= Slider("Let go past##PoseKitArm", c.ArmLetGoPast, 0f, 60f, "%.0f%% out of reach", 50f, x => c.ArmLetGoPast = x, "The hand lets go for now when what it holds is this far past the arm's reach.");
            changed |= Slider("Let go when turned away##PoseKitArm", c.ArmFaceAwayAngle, 45f, 180f, "%.0f°", 100f, x => c.ArmFaceAwayAngle = x, "");
            ImGui.TreePop();
        }
        return changed;
    }

    /// The titjob's own settings (S&amp;G's, with its ranges); true when something changed.
    public static bool DrawTits(Configuration c)
    {
        var changed = false;
        changed |= Slider("Breast movement##PoseKitTitsMove", c.TitsMove * 100f, 0f, 200f, "%.0f%%", 50f, x => c.TitsMove = x / 100f, "How far the breasts go up and down the shaft.");
        changed |= Tick("Mirror##PoseKitTitsMirror", c.TitsMirror, x => c.TitsMirror = x, "The right breast goes up as the left goes down.");
        changed |= Tick("Crouch to the shaft##PoseKitTitsCrouch", c.TitsCrouch, x => c.TitsCrouch = x, "With no animation playing, you go down to the shaft as it starts.");
        changed |= Slider("Body bob##PoseKitTitsBob", c.TitsBob * 100f, 0f, 300f, "%.0f%%", 25f, x => c.TitsBob = x / 100f, "How much the torso rocks with each stroke.");
        changed |= Slider("Depth##PoseKitTitsDepth", c.TitsDepth * 100f, -10f, 4f, "%.1f cm", 0f, x => c.TitsDepth = x / 100f, "How deep between the breasts the shaft sits; less puts it out in front.");
        return changed;
    }

    /// Slaps: S&amp;G's Strength and "Slap with hands", and PoseKit's own switches for it.
    public static bool DrawSlaps(Configuration c)
    {
        var changed = Tick("Slaps##PoseKitSlapsOn", c.SlapsOn, x => c.SlapsOn = x, "Slap in the round menu, /posekit slap or a key: rings show on your partner and you, and a click on one slaps it.\nLeft click is your left hand, right click your right, Shift both sides.");
        using (ImRaii.Disabled(!c.SlapsOn))
        {
            changed |= Tick("I can be slapped and grabbed##PoseKitSlapMe", c.SlapMe, x => c.SlapMe = x, "Off: your partner gets no rings on you, and their slaps and grabs do nothing here.");
            changed |= Tick("Slap with hands##PoseKitSlapHands", c.SlapHands, x => c.SlapHands = x, "Your hand swings in and slaps it when it reaches, and the slap is harder. Out of reach, or off: the part just jolts.");
            changed |= Slider("Strength##PoseKitSlap", c.SlapStrength * 100f, 10f, 150f, "%.0f%%", 100f, x => c.SlapStrength = x / 100f, "How hard slaps hit, on your screen.");
            changed |= Slider("Volume##PoseKitSlap", c.SlapVolume * 100f, 0f, 200f, "%.0f%%", 100f, x => c.SlapVolume = x / 100f, "How loud a slap is. 0%: silent.");
        }
        changed |= Tick("Undressing##PoseKitUndressOn", c.UndressOn, x => c.UndressOn = x, "/posekit undress or a key takes off what's worn where your hand was placed last (headwear, top, gloves, legwear or shoes), through Glamourer.\nOn yourself at once. Your partner is asked first, and you are asked before anything comes off you. /posekit redress puts it back.\nOff: you can't undress anyone, and asks are refused.");
        return changed;
    }

    private static bool Tick(string label, bool value, Action<bool> set, string tip)
    {
        var changed = ImGui.Checkbox(label, ref value);
        if (tip.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        if (changed) set(value);
        return changed;
    }

    private static bool Pick(string label, int value, string[] names, Action<int> set, string tip = "Stroking only.")
    {
        ImGui.SetNextItemWidth(160 * Scale);
        var x = Math.Clamp(value, 0, names.Length - 1);
        var changed = ImGui.Combo(label, ref x, names, names.Length);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        if (changed) set(x);
        return changed;
    }

    /// A slider that a right-click puts back to its default.
    private static bool Slider(string label, float value, float least, float most, string format, float usual, Action<float> set, string tip)
    {
        ImGui.SetNextItemWidth(160 * Scale);
        var x = Math.Clamp(value, least, most);
        var changed = ImGui.SliderFloat(label, ref x, least, most, format);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            x = usual;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip((tip.Length > 0 ? tip + "\n" : "") + "Right-click for the default.");
        if (changed) set(Math.Clamp(x, least, most));
        return changed;
    }
}
