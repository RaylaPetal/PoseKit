using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body.Sounds;

namespace PoseKit.Windows;

/// <summary>The DPS sounds' settings inside the settings window's Body section, as Slappy &amp; Grabby's Sounds has them:
/// each kind on or off, how loud, and how far from the camera it's heard.</summary>
public static class BodySoundsSettings
{
    private static readonly string[] Genders = ["As my character", "Female", "Male"];
    private static readonly string[] FemaleVoices = SoundSynth.VoiceNames[..SoundSynth.FemaleVoices];
    private static readonly string[] MaleVoices = Array.ConvertAll(SoundSynth.VoiceNames[SoundSynth.FemaleVoices..],
        name => char.ToUpperInvariant(name[6]) + name[7..]);

    private static float Scale => ImGuiHelpers.GlobalScale;

    /// Draws the section; true when something changed (the caller saves).
    public static bool Draw(Plugin plugin)
    {
        var c = plugin.Configuration;
        var changed = Check("Sounds##PoseKitSoundsOn", c.BodySoundsOn, on => c.BodySoundsOn = on, "Impacts, strokes, sucks, gags, licks and moans during a DPS, made by PoseKit.");
        if (!c.BodySoundsOn) return changed;
        changed |= Percent("Volume##PoseKitSoundsVolume", c.BodySoundVolume, 0.75f, x => c.BodySoundVolume = x, "On top of the game's own sound effects volume (moans: its voice volume).", 160f);
        changed |= Slide("Distance##PoseKitSoundsDistance", c.BodySoundDistance, 5f, 35f, 15f, "%.0f m", x => c.BodySoundDistance = x,
            "How soon sounds get duller away from the camera, with Room echo on.", 160f);

        if (Check("Recorded sounds##PoseKitRecordedSounds", c.RecordedSounds, on => c.RecordedSounds = on,
                "Real recordings from the OpenNSFW SFX Pack for everything but moans. Off: every sound is made by PoseKit in code."))
        {
            plugin.BodySounds.Recorded(c.RecordedSounds);
            changed = true;
        }

        if (ImGui.TreeNode("Impacts##PoseKitSoundsImpacts"))
        {
            changed |= Check("On you##PoseKitPlapOn", c.PlapOn, on => c.PlapOn = on, "The impact sounds when you're the one being entered. Your partner hears them so too.");
            using (ImRaii.Disabled(!c.PlapOn))
            {
                changed |= Combo("Sound##PoseKitPlapSound", c.PlapSound, SoundSynth.ImpactNames, x => c.PlapSound = x);
                ImGui.SameLine();
                if (ImGui.Button("Hear one##PoseKitPlapTry")) Hear(plugin, BodySound.Impact, c.PlapSound, 1.6f * c.PlapBoost, false);
                changed |= Percent("Volume##PoseKitPlapBoost", c.PlapBoost, 1f, x => c.PlapBoost = x, "", 160f);
            }
            changed |= Far("##PoseKitPlapFar", c.PlapFar, 16f, x => c.PlapFar = x);
            changed |= Check("Room echo##PoseKitRoomEcho", c.RoomEcho, on => c.RoomEcho = on,
                "Sounds on you with a space around them: a little echo, and duller further off. Your partner hears them so too.");
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Moans##PoseKitSoundsMoans"))
        {
            changed |= Check("Your moans##PoseKitMoanOn", c.MoanOn, on => c.MoanOn = on,
                "Now and then while you're in a DPS, more with the thrusts. Your partner hears them.");
            using (ImRaii.Disabled(!c.MoanOn))
            {
                changed |= Combo("Voice##PoseKitMoanGender", c.MoanGender, Genders, x => c.MoanGender = x);
                var male = plugin.BodySounds.Settings.MaleVoice(Plugin.ObjectTable.LocalPlayer?.Address ?? 0);
                changed |= male ? Combo("##PoseKitMoanVoiceMale", c.MoanVoiceMale, MaleVoices, x => c.MoanVoiceMale = x)
                    : Combo("##PoseKitMoanVoice", c.MoanVoice, FemaleVoices, x => c.MoanVoice = x);
                ImGui.SameLine();
                if (ImGui.Button("Hear one##PoseKitMoanTry"))
                    Hear(plugin, BodySound.Moan, male ? SoundSynth.FemaleVoices + c.MoanVoiceMale : c.MoanVoice, c.MoanVolume, true);
                changed |= Percent("Volume##PoseKitMoanVolume", c.MoanVolume, 1f, x => c.MoanVolume = x, "", 160f);
                changed |= Slide("How often##PoseKitMoanRate", c.MoanRate * 100f, 10f, 200f, 50f, "%.0f%%", x => c.MoanRate = x / 100f, "", 160f);
            }
            changed |= Far("##PoseKitMoanFar", c.MoanFar, 13f, x => c.MoanFar = x);
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Your mouth##PoseKitSoundsMouth"))
        {
            changed |= Row("Sucks", c.BjSucks, on => c.BjSucks = on, c.BjVolume, 1f, x => c.BjVolume = x, "A shaft in your mouth. Your partner hears it as set here.");
            changed |= Row("Gags", c.BjGags, on => c.BjGags = on, c.BjGagVolume, 1f, x => c.BjGagVolume = x, "Once it's in past where your throat starts (Mouth and throat).");
            changed |= Percent("Licks##PoseKitLickVolume", c.OralLickVolume, 1f, x => c.OralLickVolume = x, "Your licks. 0%: none.", 110f);
            changed |= Check("Kisses##PoseKitKissSounds", c.KissSounds, on => c.KissSounds = on, "A soft smack as the lips meet in a kiss, while they stay, and as they part.");
            changed |= Far("##PoseKitMouthFar", c.MouthFar, 10f, x => c.MouthFar = x);
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Strokes and wet sounds##PoseKitSoundsStrokes"))
        {
            PoseKitUi.TextWrappedDisabled("How you hear them, whoever makes them.");
            changed |= Row("Handjob", c.SndStrokeOn, on => c.SndStrokeOn = on, c.SndStrokeVolume, 0.1f, x => c.SndStrokeVolume = x, "Each stroke, both ways.");
            changed |= Far("##PoseKitStrokeFar", c.SndStrokeFar, 8f, x => c.SndStrokeFar = x);
            changed |= Row("Titjob", c.SndTitsOn, on => c.SndTitsOn = on, c.SndTitsVolume, 0.1f, x => c.SndTitsVolume = x, "Each stroke, both ways.");
            changed |= Far("##PoseKitTitsFar", c.SndTitsFar, 5f, x => c.SndTitsFar = x);
            changed |= Row("Wet holes", c.SndSquelchOn, on => c.SndSquelchOn = on, c.SndSquelchVolume, 0.3f, x => c.SndSquelchVolume = x,
                "Pulling back in a hole: more and louder the longer it goes on.");
            changed |= Far("##PoseKitSquelchFar", c.SndSquelchFar, 3f, x => c.SndSquelchFar = x);
            changed |= Row("Fingering", c.SndFingerOn, on => c.SndFingerOn = on, c.SndFingerVolume, 0.1f, x => c.SndFingerVolume = x, "Each push in.");
            changed |= Far("##PoseKitFingerFar", c.SndFingerFar, 5f, x => c.SndFingerFar = x);
            changed |= Row("Cum", c.SndThrobOn, on => c.SndThrobOn = on, c.SndThrobVolume, 0.8f, x => c.SndThrobVolume = x,
                "Each throb while coming: in a hole, between breasts, in a hand, a mouth, or on its own.");
            changed |= Far("##PoseKitThrobFar", c.SndThrobFar, 10f, x => c.SndThrobFar = x);
            ImGui.TreePop();
        }
        return changed;
    }

    /// From this player's own head, so the distance and side are as they'd be.
    private static void Hear(Plugin plugin, BodySound kind, int style, float volume, bool voice) =>
        plugin.BodySounds.Play(kind, BodySounds.HeadOf(Plugin.ObjectTable.LocalPlayer?.Address ?? 0), volume, 16f, style, echo: plugin.Configuration.RoomEcho, voice: voice);

    private static bool Check(string label, bool value, Action<bool> set, string tip)
    {
        var changed = ImGui.Checkbox(label, ref value);
        if (changed) set(value);
        if (tip.Length > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        return changed;
    }

    private static bool Combo(string label, int value, string[] names, Action<int> set)
    {
        ImGui.SetNextItemWidth(160 * Scale);
        value = Math.Clamp(value, 0, names.Length - 1);
        var changed = ImGui.Combo(label, ref value, names, names.Length);
        if (changed) set(value);
        return changed;
    }

    private static bool Row(string label, bool on, Action<bool> setOn, float volume, float usual, Action<float> set, string tip)
    {
        var changed = Check($"##PoseKitSound{label}On", on, setOn, tip);
        ImGui.SameLine();
        using (ImRaii.Disabled(!on)) changed |= Percent($"{label}##PoseKitSound{label}", volume, usual, set, tip, 110f);
        return changed;
    }

    private static bool Percent(string label, float value, float usual, Action<float> set, string tip, float width) =>
        Slide(label, value * 100f, 0f, 200f, usual * 100f, "%.0f%%", x => set(x / 100f), tip, width);

    private static bool Far(string id, float value, float usual, Action<float> set) =>
        Slide($"Heard within{id}", BodySounds.HeardWithin(value, usual), 0.5f, 40f, usual, "%.1f m", set,
            "Heard within this far of the camera, just for you. Full loudness right up close, gone at it.", 110f);

    /// A slider that a right-click puts back to its default.
    private static bool Slide(string label, float value, float least, float most, float usual, string format, Action<float> set, string tip, float width)
    {
        ImGui.SetNextItemWidth(width * Scale);
        var x = Math.Clamp(value, least, most);
        var changed = ImGui.SliderFloat(label, ref x, least, most, format);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            x = usual;
            changed = true;
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip((tip.Length > 0 ? tip + "\n" : "") + "Right-click for the default.");
        if (changed) set(Math.Clamp(x, least, most));
        return changed;
    }
}
