using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body;
using PoseKit.Body.Climax;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;

namespace PoseKit.Windows;

/// <summary>
/// The climax bar: a small strip in PoseKit's theme, shown while paired, during a DPS, while coming, and while this
/// player has cum to clean off or something to push out. Its main button is Climax in a DPS (the sequence for both) and
/// Cum or Squirt otherwise; More holds coming alone, the aimed cum, milk, Push out and Clean all; then Clean up, the DPS
/// window and the settings. The running DPS is named over the buttons, with the build-up and the wait as a line. Moved
/// by its grip. Also the aimed cum's click and the tip's marker.
/// </summary>
/// <remarks>PoseKit's own control (own-interface): what the buttons do is Slappy &amp; Grabby's climax heart (GPL-3.0, see
/// THIRD-PARTY-NOTICES.md: ClimaxHeart.cs, CumAim.cs), none of its look. The settings keep their "Heart" names in
/// <see cref="Configuration"/> so saved ones carry over.</remarks>
public sealed class ClimaxBar(Plugin plugin)
{
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> skin = [];
    private Vector2 size = new(260, 40);
    private bool dragged, showTip;

    /// Waiting for the click that says where the aimed cum goes.
    public bool Aiming { get; private set; }

    /// The settings' "show it" for the tip: asked each frame the section is open.
    public void ShowTip() => showTip = true;

    /// The More menu's Aimed cum (or its key): click where it's to go, then this player comes.
    /// Lick clean: click the spot on the partner, then this player licks the cum off there.
    public void BeginLick()
    {
        if (!plugin.Climax.Available || !plugin.LickClean.Offered || plugin.LickClean.Going) return;
        Aiming = licking = true;
    }

    private bool licking;

    public void BeginAim()
    {
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (!plugin.Climax.Available || !plugin.Climax.HasPenis(me) || plugin.Climax.Coming(me)) return;
        licking = false;
        Aiming = true;
    }

    /// Every frame, from <see cref="Plugin.DrawInterface"/>.
    public void Draw()
    {
        var tip = showTip;
        showTip = false;
        var climax = plugin.Climax;
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (me == 0 || !climax.Available)
        {
            Aiming = false;
            return;
        }
        if (tip) TipMarker(me);
        if (Aiming) Aim(me);
        var inDps = climax.InDps;
        // Paired is enough: two players just standing together have the bar. Also while there's something to clean off
        // or push out: those must stay in reach after the DPS.
        var going = inDps || climax.SequenceOn || climax.Coming(me) || plugin.PairingState.Active;
        if (!plugin.Configuration.ClimaxHeart || !(going || climax.Dirty || plugin.Fluids.CanPushOut || plugin.LickClean.Offered)) return;
        Bar(me, inDps);
    }

    // ---------------------------------------------------------------- the bar

    private void Bar(nint me, bool inDps)
    {
        var config = plugin.Configuration;
        var climax = plugin.Climax;
        var fluids = plugin.Fluids;
        var view = ImGui.GetMainViewport();
        var at = new Vector2(config.HeartX, config.HeartY);
        if (at.X < 0 || at.Y < 0) at = view.Size * new Vector2(0.62f, 0.55f);
        at = Vector2.Clamp(at, Vector2.Zero, Vector2.Max(view.Size - size, Vector2.Zero));
        ImGui.SetNextWindowPos(view.Pos + at, ImGuiCond.Always);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
            ImGuiWindowFlags.NoNav | ImGuiWindowFlags.AlwaysAutoResize;
        using var theme = PoseKitUi.PushTheme();
        using var alpha = ImRaii.PushStyle(ImGuiStyleVar.Alpha, Math.Clamp(config.HeartOpacity, 0.1f, 1f));
        using var look = ImRaii.PushColor(ImGuiCol.WindowBg, PoseKitUi.WindowBg).Push(ImGuiCol.Border, PoseKitUi.AccentMuted);
        using var edge = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, 9f).Push(ImGuiStyleVar.WindowBorderSize, 1f);
        if (ImGui.Begin("##PoseKitClimaxBar", flags))
        {
            // The size setting's own default (120%) is this bar at the game's text size.
            ImGui.SetWindowFontScale(Math.Clamp(config.HeartScale, 0.5f, 2f) / 1.2f);
            var penis = climax.HasPenis(me);
            var pussy = !penis && fluids.HasPussy(me);
            var coming = climax.Coming(me);
            var wait = climax.WaitLeft;
            var toCome = climax.ToCome;

            if (inDps || climax.SequenceOn)
            {
                var words = plugin.Dps.Words is { Length: > 0 } w ? char.ToUpperInvariant(w[0]) + w[1..] : "DPS";
                ImGui.TextUnformatted(words);
                var state = climax.SequenceOn ? climax.PartName : wait > 0f ? "Catching breath" : "";
                if (state.Length > 0)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(PoseKitUi.Muted, state);
                }
                // The build-up filling, or the wait running out.
                var part = toCome >= 0f ? 1f - toCome : wait > 0f ? wait : -1f;
                if (part >= 0f)
                {
                    using var bar = ImRaii.PushColor(ImGuiCol.PlotHistogram, toCome >= 0f ? PoseKitUi.Accent : PoseKitUi.AccentMuted);
                    ImGui.ProgressBar(part, new Vector2(MathF.Max(size.X - ImGui.GetStyle().WindowPadding.X * 2, 60f), 4f * ImGuiHelpers.GlobalScale), "");
                }
            }

            ImGuiComponents.IconButton("##PoseKitBarGrip", FontAwesomeIcon.GripVertical);
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 2f))
            {
                dragged = true;
                at += ImGui.GetIO().MouseDelta;
                config.HeartX = at.X;
                config.HeartY = at.Y;
            }
            if (ImGui.IsItemDeactivated() && dragged)
            {
                dragged = false;
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Drag to move the bar.");

            // The main button: both of you in a DPS, yourself otherwise.
            ImGui.SameLine();
            var main = inDps ? "Climax" : pussy ? "Squirt" : "Cum";
            var canMain = (penis || pussy) && !coming && !climax.SequenceOn && wait <= 0f;
            using (ImRaii.Disabled(!canMain))
            using (ImRaii.PushColor(ImGuiCol.Button, PoseKitUi.Accent * new Vector4(0.62f, 0.62f, 0.62f, 1f)))
            {
                if (ImGui.Button($"{main}##PoseKitBarMain")) climax.Heart();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(climax.SequenceOn ? "The climax is on its way." : wait > 0f ? "Not yet: catching breath." :
                    inDps ? "Both of you build up and come together." : pussy ? "You squirt." : penis ? "You come." : "Nothing to come with.");

            ImGui.SameLine();
            if (ImGui.Button("More##PoseKitBarMore")) ImGui.OpenPopup("##PoseKitBarMoreMenu");
            if (ImGui.BeginPopup("##PoseKitBarMoreMenu"))
            {
                if (inDps && (penis || pussy) && ImGui.MenuItem(pussy ? "Squirt alone" : "Cum alone", "", false, !coming)) climax.ComeAlone();
                if (penis && ImGui.MenuItem("Aimed cum...", "", false, !coming)) BeginAim();
                if (fluids.MilkOffered && ImGui.MenuItem("Shoot milk")) fluids.ShootMilk();
                if (ImGui.MenuItem("Push out", "", false, fluids.CanPushOut)) fluids.PushOut();
                ImGui.Separator();
                if (ImGui.MenuItem("Clean everyone and the floor", "", false, climax.AnyCum)) climax.CleanAll();
                ImGui.EndPopup();
            }

            ImGui.SameLine();
            // Only while there's cum on the partner to lick off.
            if (plugin.LickClean.Offered)
            {
                using (ImRaii.Disabled(plugin.LickClean.Going || coming))
                {
                    if (ImGui.Button("Lick clean##PoseKitBarLick")) BeginLick();
                }
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Click a spot on your partner and lick the cum off there.");
                ImGui.SameLine();
            }
            using (ImRaii.Disabled(!climax.Dirty))
            {
                if (ImGui.Button("Clean up##PoseKitBarClean")) climax.CleanUp();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(climax.Dirty ? "Wipe the cum off yourself." : "Nothing on you to clean.");

            if (config.DpsOn)
            {
                ImGui.SameLine();
                if (PoseKitUi.ToggleButton("DPS##PoseKitBarDps", inDps)) plugin.ToggleDps();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("The DPS window: what's running, and starting or switching one by hand.");
            }

            ImGui.SameLine();
            if (ImGuiComponents.IconButton("##PoseKitBarSettings", FontAwesomeIcon.Cog)) plugin.ToggleConfigUi();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Settings");
            size = ImGui.GetWindowSize();
        }
        ImGui.End();
    }

    // ---------------------------------------------------------------- aimed

    /// Picking where it goes: the skin under the mouse (this player's or the partner's), else the floor. A click: this
    /// player comes, aimed there.
    private void Aim(nint me)
    {
        var climax = plugin.Climax;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsMouseClicked(ImGuiMouseButton.Right) || climax.Coming(me))
        {
            Aiming = licking = false;
            return;
        }
        var scale = ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetForegroundDrawList();
        var mouse = ImGui.GetMousePos();
        var hint = licking ? "Click the cum on your partner (Esc: cancel)" : "Click where to aim (Esc: cancel)";
        draw.AddText(mouse + new Vector2(19, 9), 0xE0000000, hint);
        draw.AddText(mouse + new Vector2(18, 8), 0xFFFFFFFF, hint);
        draw.AddCircle(mouse, 9 * scale, 0xFFFFFFFF, 24, 1.5f);
        draw.AddLine(mouse - new Vector2(13 * scale, 0), mouse + new Vector2(13 * scale, 0), 0xFFFFFFFF, 1.2f);
        draw.AddLine(mouse - new Vector2(0, 13 * scale), mouse + new Vector2(0, 13 * scale), 0xFFFFFFFF, 1.2f);
        // A see-through window over the whole screen while it's aimed, so the click is this and never the game's too.
        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos);
        ImGui.SetNextWindowSize(viewport.Size);
        bool onIt, pressed;
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero))
        {
            var overlay = ImGui.Begin("##PoseKitAimOverlay", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
                ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav);
            onIt = overlay && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            pressed = onIt && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            ImGui.End();
        }
        if (!onIt || !DpsState.CameraPosition(out var camera)) return;

        var found = false;
        var hit = Vector3.Zero;
        var local = Vector3.Zero;
        var normal = Vector3.UnitZ;
        nint onActor = 0;
        var best = float.MaxValue;
        Span<nint> bodies = [me, plugin.Dps.PartnerActor];
        foreach (var actor in bodies)
        {
            if (actor == 0 || (licking && actor == me) || !DpsState.Alive(actor) || BodyRegistry.DrawnLalafell(actor)) continue;
            plugin.BodyRegistry.Request(actor);
            if (PoseKit.Body.Body.ForReading(actor) is not { } body || Vector3.Distance(body.RootAt, camera) > 12f) continue;
            if (SkinPick.Under(body, plugin.BodyRegistry, skin, mouse, camera, 12f * scale) is not { } under || under.Depth >= best) continue;
            best = under.Depth;
            hit = body.ToWorld(under.Model);
            local = under.Model;
            normal = under.Normal;
            onActor = actor;
            found = true;
        }
        if (!found && !licking && Plugin.GameGui.ScreenToWorld(mouse, out var floor, 30f))
        {
            hit = floor;
            found = true;
        }
        if (!found) return;
        if (Plugin.GameGui.WorldToScreen(hit, out var dot))
        {
            draw.AddCircleFilled(dot, 4 * scale, 0xE0FFFFFF);
            draw.AddCircle(dot, 4 * scale, 0xC0000000, 16, 1.5f);
        }
        if (!pressed) return;
        Aiming = false;
        if (licking)
        {
            licking = false;
            plugin.LickClean.Start(local, normal);
            return;
        }
        climax.ComeAlone(hit, onActor, local);
    }

    // ---------------------------------------------------------------- the tip's marker

    /// A pink dot where the shots come out, with a line the way they go.
    private void TipMarker(nint me)
    {
        if (PoseKit.Body.Body.ForReading(me) is not { } body) return;
        var flaccid = plugin.BodyRegistry.PenisModeOf(me) == PenisMode.Flaccid;
        if (!CumStage.TipOf(body, plugin.Configuration.CumTip(), flaccid, out var tip, out var dir)) return;
        var draw = ImGui.GetForegroundDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        if (!Plugin.GameGui.WorldToScreen(tip, out var screen)) return;
        draw.AddCircleFilled(screen, 5f * scale, 0xFFB469FF, 16);
        draw.AddCircle(screen, 8f * scale, 0xFFFFFFFF, 20, 1.5f);
        if (Plugin.GameGui.WorldToScreen(tip + dir * 0.06f, out var ahead)) draw.AddLine(screen, ahead, 0xFFB469FF, 2f);
    }
}
