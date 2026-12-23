using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PoseKit.Body;
using PoseKit.Body.Companions;

namespace PoseKit.Windows;

/// <summary>
/// Companions (`/posekit companions`, from the DPS window): add and remove them, pick who the DPS row is with, place,
/// turn and crouch each, put one into the player's animation, and start a scene between two. In GPose the actors there
/// are listed too. Slappy &amp; Grabby calls them actors and keeps them in a drawer on its DPS window; the word and the
/// window are PoseKit's own.
/// </summary>
public sealed class CompanionsWindow : Window
{
    private static readonly string[] SpotNames = ["Pussy", "Anus", "Mouth", "Left hand", "Right hand", "Breasts"];

    private readonly Plugin plugin;
    private readonly FileDialogManager files = new();
    private static float Scale => ImGuiHelpers.GlobalScale;
    private nint sceneGiver, sceneReceiver;
    private int sceneSpot;
    private bool sceneAnal;
    private string sceneSaid = "";

    public CompanionsWindow(Plugin plugin)
        : base("Companions###PoseKitCompanions", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(440, 0), MaximumSize = new Vector2(440, 2000) };
    }

    public override void Draw()
    {
        PoseKitUi.PaintWindowBackground();
        using var theme = PoseKitUi.PushTheme();
        var companions = plugin.Companions;
        var bodies = plugin.Bodies;
        PoseKitUi.TextWrappedDisabled("Characters of your own beside you, on your screen only. Nobody else sees them, and nothing about them is sent to a partner.");
        ImGui.Spacing();
        var full = companions.All.Count >= Companions.Most;
        using (ImRaii.Disabled(full))
        {
            if (ImGui.Button("Add a copy of me##PoseKitCompanionAdd") && companions.Add() is { } made && bodies.With == 0 && !plugin.PairingState.Active) picked = made.Number;
            ImGui.SameLine();
            using (ImRaii.Disabled(!companions.LooksFromFiles))
                if (ImGui.Button("Add from a file...##PoseKitCompanionFile"))
                    files.OpenFileDialog("Pick a character file", "MCDF{.mcdf}", (ok, path) =>
                    {
                        if (ok && !string.IsNullOrEmpty(path)) companions.AddFromFile(path);
                    });
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(companions.LooksFromFiles
                    ? "A look someone saved to an MCDF file with a character sync plugin: its mods, outfit and body.\nOnly open files from people you trust."
                    : $"A look from a file needs {companions.LooksMissing}. Without it, companions are copies of you.");
        }
        if (full)
        {
            ImGui.SameLine();
            ImGui.TextColored(PoseKitUi.Muted, $"{Companions.Most} at most");
        }
        if (companions.All.Count > 0)
        {
            ImGui.SameLine();
            if (PoseKitUi.DangerButton("Remove all##PoseKitCompanionClear")) companions.RemoveAll("removed from the panel");
        }
        files.Draw();

        // A companion just added becomes who the row is with, once it's there.
        if (picked != 0 && companions.All is var all)
            foreach (var c in all)
                if (c.Number == picked && c.Shown)
                {
                    bodies.With = c.Address;
                    picked = 0;
                }

        foreach (var c in companions.All)
        {
            using var id = ImRaii.PushId(c.Number);
            ImGui.Spacing();
            ImGui.Separator();
            var with = c.Shown && bodies.With == c.Address;
            if (ImGui.RadioButton($"{c.Name}##with", with) && c.Shown) bodies.With = with ? 0 : c.Address;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Picked: the DPS row, the round menu, kiss, hug and the rest are with this one.");
            ImGui.SameLine();
            ImGui.TextColored(PoseKitUi.Muted, c.Shown ? c.Status : "appearing...");
            ImGui.SameLine(ImGui.GetContentRegionAvail().X - 60 * Scale);
            if (PoseKitUi.DangerButton("Remove##remove"))
            {
                companions.Remove(c, "removed from the panel");
                break;
            }
            if (!c.Shown || !ImGui.TreeNode("Place and body##place")) continue;
            ImGui.SetNextItemWidth(220 * Scale);
            if (ImGui.Combo("Where##where", ref c.Place, Companion.Places, Companion.Places.Length)) companions.PlaceIt(c);
            ImGui.SetNextItemWidth(220 * Scale);
            if (ImGui.SliderFloat("Distance##distance", ref c.Distance, 0f, 3f, "%.2f m")) companions.PlaceIt(c);
            ImGui.SetNextItemWidth(220 * Scale);
            if (ImGui.SliderFloat("Turned##turn", ref c.Turn, -180f, 180f, "%.0f°")) companions.PlaceIt(c);
            if (ImGui.Button("Place from where I am now##placeit")) companions.PlaceIt(c);
            ImGui.SetNextItemWidth(220 * Scale);
            ImGui.DragFloat3("Left, up, forward (cm)##offset", ref c.Offset, 0.5f, -200f, 200f, "%.1f");
            ImGui.SetNextItemWidth(220 * Scale);
            ImGui.Combo("Lying##stance", ref c.Stance, Companion.Stances, Companion.Stances.Length);
            ImGui.SetNextItemWidth(220 * Scale);
            ImGui.SliderFloat("Crouch##crouch", ref c.Crouch, 0f, Body.Dps.KissSolve.HandTop, c.Crouch <= 0.001f ? "standing" : "%.2f");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("As your own crouch key: a squat, sat on the heels, bowed, then risen on the knees.");
            ImGui.SetNextItemWidth(220 * Scale);
            ImGui.Combo("Genitals##genitals", ref c.Genital, Companion.Genitals, Companion.Genitals.Length);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("What this one has for a DPS, whatever its model shows. Its other body settings are yours.");
            if (c.InAnimation)
            {
                if (ImGui.Button("Start over in step##instep")) companions.InStep(c);
                ImGui.SameLine();
                if (ImGui.Button("Let its animation go##free")) companions.Free(c);
            }
            else if (ImGui.Button("Put into my animation##join")) companions.Join(c);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("It plays the animation you're in now and keeps it, whatever you play after.\nFor a couple animation: play its role, press this, then play your own role and press Start over in step.");
            ImGui.TreePop();
        }

        DrawActors(bodies);
        DrawScenes(bodies);
    }

    private int picked;

    /// In GPose: everyone else in the scene, to be with or to put in a scene, each with its own genitals while it lasts.
    private void DrawActors(Bodies bodies)
    {
        if (!Plugin.ClientState.IsGPosing) return;
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(PoseKitUi.Accent, "In this GPose scene");
        var any = false;
        foreach (var (actor, name, kind) in bodies.Others())
        {
            if (kind != BodyKind.Actor) continue;
            any = true;
            using var id = ImRaii.PushId((int)(actor & 0x7FFFFFFF));
            var with = bodies.With == actor;
            if (ImGui.RadioButton($"{name}##with", with)) bodies.With = with ? 0 : actor;
            ImGui.SameLine(220 * Scale);
            ImGui.SetNextItemWidth(150 * Scale);
            var genital = bodies.GenitalOf(actor);
            if (ImGui.Combo("##genitals", ref genital, Companion.Genitals, Companion.Genitals.Length)) bodies.SetGenital(actor, genital);
        }
        if (!any) PoseKitUi.TextWrappedDisabled("Nobody but you and your partner. What was running goes on with your GPose copies.");
        if (Plugin.TargetManager.GPoseTarget is { } target && bodies.KindOf(target.Address) is BodyKind.Actor or BodyKind.Companion && bodies.With != target.Address)
        {
            if (ImGui.Button($"Be with your target: {bodies.NameOf(target.Address)}##PoseKitGposeTarget")) bodies.With = target.Address;
        }
    }

    private void DrawScenes(Bodies bodies)
    {
        var others = bodies.Others().FindAll(o => o.Kind is BodyKind.Companion or BodyKind.Actor);
        var scenes = plugin.Dps.Scenes;
        if (others.Count < 2 && scenes.Count == 0) return;
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(PoseKitUi.Accent, "A scene between two");
        foreach (var scene in scenes)
        {
            if (PoseKitUi.DangerButton($"End##scene{scene.Giver:X}{scene.Receiver:X}"))
            {
                plugin.Dps.EndScene(scene);
                break;
            }
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{bodies.NameOf(scene.Giver)}'s, {bodies.NameOf(scene.Receiver)}'s {SpotNames[(int)scene.Spot].ToLowerInvariant()}{(scene.Anal ? " (anus)" : "")}");
        }
        if (others.Count < 2) return;
        Pick("Whose##sceneGiver", ref sceneGiver);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Whose genitals it is: the shaft that goes in, or the one a hand or a mouth is on.");
        Pick("Whose spot##sceneReceiver", ref sceneReceiver);
        ImGui.SetNextItemWidth(220 * Scale);
        ImGui.Combo("Where##sceneSpot", ref sceneSpot, SpotNames, SpotNames.Length);
        var spot = (Spot)sceneSpot;
        if (spot == Spot.Mouth || BodySpots.IsHand(spot))
        {
            ImGui.SameLine();
            ImGui.Checkbox("On the anus##sceneAnal", ref sceneAnal);
        }
        if (ImGui.Button("Start the scene##sceneStart")) sceneSaid = plugin.Dps.AddScene(sceneGiver, sceneReceiver, spot, sceneAnal) ?? "";
        if (sceneSaid.Length > 0) PoseKitUi.TextWrappedDisabled(sceneSaid);
        PoseKitUi.TextWrappedDisabled("Put the two where they should be first: a scene moves nobody into place.");

        void Pick(string label, ref nint value)
        {
            var now = value;
            if (!others.Exists(o => o.Actor == now)) value = 0;
            ImGui.SetNextItemWidth(220 * Scale);
            using var combo = ImRaii.Combo(label, value != 0 ? bodies.NameOf(value) : "pick one");
            if (!combo) return;
            foreach (var (actor, name, _) in others)
                if (ImGui.Selectable($"{name}##{actor:X}", actor == value)) value = actor;
        }
    }
}
