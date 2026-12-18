#if DEBUG
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body.Sounds;

namespace PoseKit.Windows;

/// <summary>The body tests' sounds: each kind and style by a button, from this player, the target or in the ears, with no
/// DPS needed.</summary>
public static class BodySoundsTests
{
    private static readonly string[] Places = ["Self", "Target", "In the ears"];
    private static readonly string[] Sucks = ["long", "wet", "plain"];
    private static readonly string[] Gags = ["gulps", "fast", "medium", "small", "slow"];
    private static int place;
    private static float volume = 1f;
    private static bool echo;
    private static bool male;

    public static void Draw(Plugin plugin)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Sounds (no DPS needed)");
        ImGui.SetNextItemWidth(110);
        ImGui.Combo("From##PoseKitSoundPlace", ref place, Places, Places.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110);
        ImGui.SliderFloat("Volume##PoseKitSoundTestVolume", ref volume, 0f, 2f, "%.2f");
        ImGui.SameLine();
        ImGui.Checkbox("Echo##PoseKitSoundEcho", ref echo);
        ImGui.SameLine();
        ImGui.Checkbox("Man's mouth##PoseKitSoundMale", ref male);
        PoseKitUi.TextWrappedDisabled($"Output: {plugin.BodySounds.Status}; last played: {plugin.BodySounds.LastPlayed?.ToString() ?? "none"}. " +
                                      "The first press of each only makes its takes; press again.");
        var me = Plugin.ObjectTable.LocalPlayer;
        var who = place == 0 ? me : place == 1 && me != null ? TestPartnerPanel.Target(me) : null;
        using (ImRaii.Disabled(!plugin.Configuration.BodySoundsOn || (place < 2 && who == null)))
        {
            void Set(BodySound kind, string[] names, int from = 0, int way = 0)
            {
                ImGui.TextUnformatted(kind.ToString());
                for (var i = 0; i < names.Length; i++)
                {
                    ImGui.SameLine();
                    if (ImGui.Button($"{names[i]}##PoseKitSound{kind}{from}{i}"))
                        plugin.BodySounds.Play(kind, place == 2 ? null : BodySounds.HeadOf(who!.Address), volume, null, from + i, way == 0 ? 0 : way + i, echo, kind == BodySound.Moan);
                }
            }
            Set(BodySound.Impact, SoundSynth.ImpactNames);
            Set(BodySound.Suck, Sucks, male ? SoundSynth.MaleFrom : 0);
            Set(BodySound.Gag, Gags, male ? SoundSynth.MaleFrom : 0);
            Set(BodySound.Stroke, ["down", "up"], way: 1);
            Set(BodySound.Squelch, ["play"]);
            ImGui.SameLine();
            Set(BodySound.Finger, ["play"]);
            ImGui.SameLine();
            Set(BodySound.Lick, ["play"]);
            Set(BodySound.Moan, SoundSynth.VoiceNames[..SoundSynth.FemaleVoices]);
            Set(BodySound.Moan, SoundSynth.VoiceNames[SoundSynth.FemaleVoices..], SoundSynth.FemaleVoices);
        }
    }
}
#endif
