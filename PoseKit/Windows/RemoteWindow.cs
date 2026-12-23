using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using PoseKit.Body.Remote;

namespace PoseKit.Windows;

/// <summary>
/// The toy remote (`/posekit remote`): whose toys it's on, the pattern, the speed, a level per toy and the button held
/// for full; the partner's ask, answered here; and My toys, where this player sets up what a remote can buzz. Slappy
/// &amp; Grabby's remote is a phone in the hand; here it's a window. Ranges and defaults are S&amp;G's.
/// </summary>
public sealed class RemoteWindow : Window
{
    private readonly Plugin plugin;
    private static float Scale => ImGuiHelpers.GlobalScale;
    private static Vector3? colourDraft;

    public RemoteWindow(Plugin plugin)
        : base("Toy remote###PoseKitRemote", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(400, 0), MaximumSize = new Vector2(400, 2000) };
    }

    public override void OnClose() => plugin.ToyRemote.Preview = false;

    public override void Draw()
    {
        PoseKitUi.PaintWindowBackground();
        using var theme = PoseKitUi.PushTheme();
        var c = plugin.Configuration;
        var remote = plugin.ToyRemote;
        if (!c.RemoteToysOn)
        {
            PoseKitUi.TextWrappedDisabled("The toy remote is turned off.");
            var on = false;
            if (ImGui.Checkbox("Toy remote##PoseKitRemoteOn", ref on))
            {
                c.RemoteToysOn = true;
                c.Save();
            }
            return;
        }
        var partner = plugin.RemotePartner();
        var name = partner.Name.Length > 0 ? partner.Name : "your partner";

        if (remote.PartnerAsking)
        {
            PoseKitUi.Panel(PoseKitUi.Accent, () =>
            {
                ImGui.TextWrapped($"{name} wants the remote for your toys.");
                if (!WornToys.Mine(c).Any) PoseKitUi.TextWrappedDisabled("None of your toys is on: tick one under My toys first.");
                if (ImGui.Button("Allow##PoseKitRemoteYes", new Vector2(120 * Scale, 0))) remote.Answer(true);
                ImGui.SameLine();
                if (ImGui.Button("Refuse##PoseKitRemoteNo", new Vector2(120 * Scale, 0))) remote.Answer(false);
            });
            ImGui.Spacing();
        }
        foreach (var (label, stop) in remote.Rows())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(label);
            ImGui.SameLine(ImGui.GetContentRegionAvail().X - 60 * Scale + ImGui.GetCursorPosX());
            if (PoseKitUi.DangerButton($"Stop##PoseKitRemoteRow{label}")) stop();
        }

        using var tabs = ImRaii.TabBar("##PoseKitRemoteTabs");
        if (!tabs) return;
        using (var tab = ImRaii.TabItem("Remote##PoseKitRemoteTab"))
            if (tab) DrawRemote(remote, partner.Actor != 0, name);
        using (var tab = ImRaii.TabItem("My toys##PoseKitRemoteMine"))
        {
            if (tab) DrawMine(c, remote);
            else remote.Preview = false;
        }
    }

    private static void DrawRemote(ToyRemote remote, bool hasPartner, string name)
    {
        if (!remote.On)
        {
            using (ImRaii.Disabled(!hasPartner))
                if (ImGui.Button($"On {name}'s toys##PoseKitRemoteThem", new Vector2(185 * Scale, 0))) remote.Start(true);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(hasPartner ? "They're asked first, and either of you can end it." : "Pair with someone and stand near them first.");
            ImGui.SameLine();
            if (ImGui.Button("On my own toys##PoseKitRemoteSelf", new Vector2(185 * Scale, 0))) remote.Start(false);
        }
        else if (remote.Waiting) PoseKitUi.TextWrappedDisabled($"Waiting for {name}'s answer...");

        ImGui.SetNextItemWidth(200 * Scale);
        if (ImGui.BeginCombo("Pattern##PoseKitRemotePattern", RemotePatterns.PatternNames[Math.Clamp(remote.Pattern, 0, RemotePatterns.PatternNames.Length - 1)]))
        {
            for (var i = 0; i < RemotePatterns.PatternNames.Length; i++)
                if (ImGui.Selectable(RemotePatterns.PatternNames[i], i == remote.Pattern)) remote.Pattern = i;
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(200 * Scale);
        var speed = remote.Speed * 100f;
        if (ImGui.SliderFloat("Speed##PoseKitRemoteSpeed", ref speed, 25f, 300f, "%.0f%%")) remote.Speed = Math.Clamp(speed / 100f, 0.25f, 3f);
        ImGui.Checkbox("One level for all##PoseKitRemoteLinked", ref remote.Linked);
        if (remote.Linked)
        {
            ImGui.SetNextItemWidth(200 * Scale);
            var level = remote.Master * 100f;
            if (ImGui.SliderFloat("Strength##PoseKitRemoteMaster", ref level, 0f, 100f, "%.0f%%")) remote.Master = Math.Clamp(level / 100f, 0f, 1f);
        }
        else
            for (var i = 0; i < RemotePatterns.Count; i++)
            {
                ImGui.SetNextItemWidth(200 * Scale);
                var level = remote.Levels[i] * 100f;
                if (ImGui.SliderFloat($"{RemotePatterns.ToyNames[i]}##PoseKitRemoteLevel{i}", ref level, 0f, 100f, "%.0f%%")) remote.Levels[i] = Math.Clamp(level / 100f, 0f, 1f);
            }
        ImGui.Button("Hold for full##PoseKitRemoteBurst", new Vector2(200 * Scale, ImGui.GetFrameHeight() * 1.6f));
        if (ImGui.IsItemActive()) remote.HoldBurst();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every toy at full for as long as it's held.");
    }

    private static void DrawMine(Configuration c, ToyRemote remote)
    {
        var changed = false;
        var toys = WornToys.Saved(c);
        PoseKitUi.TextWrappedDisabled("What a remote can buzz on you. They show while a remote is on them.");
        ImGui.Checkbox("Show on me now##PoseKitRemotePreview", ref remote.Preview);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your toys drawn on you while this tab is open, nothing buzzing. Only you see this.");
        for (var i = 0; i < RemotePatterns.Count; i++)
        {
            var toy = toys[i];
            var on = toy.On;
            if (ImGui.Checkbox($"{RemotePatterns.ToyNames[i]}##PoseKitWornOn{i}", ref on))
            {
                toy.On = on;
                changed = true;
            }
            if (!on) continue;
            using var indent = ImRaii.PushIndent();
            if (i == RemotePatterns.Vibe)
            {
                ImGui.SetNextItemWidth(140 * Scale);
                if (ImGui.BeginCombo($"Where##PoseKitWornSpot{i}", RemotePatterns.SpotNames[toy.Spot == 1 ? 1 : 0]))
                {
                    for (var s = 0; s < 2; s++)
                        if (ImGui.Selectable(RemotePatterns.SpotNames[s], s == toy.Spot))
                        {
                            toy.Spot = s;
                            changed = true;
                        }
                    ImGui.EndCombo();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("With a penis shown it goes in the anus either way.");
                var depth = toy.Depth * 100f;
                ImGui.SetNextItemWidth(140 * Scale);
                if (ImGui.SliderFloat($"How far in##PoseKitWornDepth{i}", ref depth, 0f, 100f, "%.0f%%")) toy.Depth = Math.Clamp(depth / 100f, 0f, 1f);
                changed |= ImGui.IsItemDeactivatedAfterEdit();
            }
            var size = toy.Size * 100f;
            ImGui.SetNextItemWidth(140 * Scale);
            if (ImGui.SliderFloat($"Size##PoseKitWornSize{i}", ref size, 30f, 300f, "%.0f%%")) toy.Size = Math.Clamp(size / 100f, 0.3f, 3f);
            changed |= ImGui.IsItemDeactivatedAfterEdit();
            var offset = new Vector3(toy.OffsetX, toy.OffsetY, toy.OffsetZ) * 100f;
            ImGui.SetNextItemWidth(200 * Scale);
            if (ImGui.DragFloat3($"Moved (cm)##PoseKitWornOffset{i}", ref offset, 0.05f, -10f, 10f, "%.1f"))
                (toy.OffsetX, toy.OffsetY, toy.OffsetZ) = (Math.Clamp(offset.X, -10f, 10f) / 100f, Math.Clamp(offset.Y, -10f, 10f) / 100f, Math.Clamp(offset.Z, -10f, 10f) / 100f);
            changed |= ImGui.IsItemDeactivatedAfterEdit();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join(", ", RemotePatterns.OffsetNames[i]) + ". Right click puts it back.");
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                (toy.OffsetX, toy.OffsetY, toy.OffsetZ) = (0f, 0f, 0f);
                changed = true;
            }
        }
        ImGui.Spacing();
        // Put on when let go: each colour is a model of its own, and a drag would make one per frame.
        var colour = colourDraft ?? new Vector3(c.WornToyColorR, c.WornToyColorG, c.WornToyColorB);
        if (ImGui.ColorEdit3("Colour##PoseKitWornColour", ref colour, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha)) colourDraft = colour;
        if (colourDraft is { } picked && !ImGui.IsItemActive() && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId))
        {
            (c.WornToyColorR, c.WornToyColorG, c.WornToyColorB) = (picked.X, picked.Y, picked.Z);
            colourDraft = null;
            changed = true;
        }
        var shake = c.RemoteToyShake;
        if (ImGui.Checkbox("My body trembles##PoseKitWornShake", ref shake))
        {
            c.RemoteToyShake = shake;
            changed = true;
        }
        if (shake)
        {
            ImGui.SameLine();
            var strength = c.RemoteToyShakeStrength * 100f;
            ImGui.SetNextItemWidth(140 * Scale);
            if (ImGui.SliderFloat("##PoseKitWornShakeStrength", ref strength, 0f, 300f, "%.0f%%")) c.RemoteToyShakeStrength = Math.Clamp(strength / 100f, 0f, 3f);
            changed |= ImGui.IsItemDeactivatedAfterEdit();
        }
        var hand = c.RemoteToyHands;
        if (ImGui.Checkbox("A hand goes to the strongest toy##PoseKitWornHands", ref hand))
        {
            c.RemoteToyHands = hand;
            changed = true;
        }
        var sound = c.RemoteToySounds;
        if (ImGui.Checkbox("Motor sound##PoseKitWornSound", ref sound))
        {
            c.RemoteToySounds = sound;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The buzz of anyone's toys, on your screen.");
        if (remote.TheirsOnMe && PoseKitUi.DangerButton("Stop their remote##PoseKitWornStop")) remote.EndTheirs();
        if (changed) c.Save();
    }
}
