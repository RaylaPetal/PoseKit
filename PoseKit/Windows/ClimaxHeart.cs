using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using PoseKit.Body;
using PoseKit.Body.Climax;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;

namespace PoseKit.Windows;

/// <summary>
/// The climax heart: a round button with a heart in it, shown while a DPS runs (and while this player has cum to clean
/// off). Click: the climax sequence for both; hovered, little buttons slide out of it: Cum (alone) with Aimed cum beside
/// it, Settings, and Clean up with Clean all beside it. Clean up comes out by itself once there's cum on this player. A
/// ring shows the build-up and the wait after. Dragged to move. Also the aimed cum's click and the tip's marker.
/// </summary>
/// <remarks>Layout, sizes and timings from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): ClimaxHeart.cs,
/// CumAim.cs. Its pictures aren't used: the heart and buttons are drawn here. Its mouse wheel (the DPS speed) and
/// Push out button have nothing to act on yet.</remarks>
public sealed class ClimaxHeart(Plugin plugin)
{
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> skin = [];
    private float open, grow, aimOpen, allOpen, milkOpen;
    private bool armed, dragged, aimOver, allOver, milkOver, showTip;
    private double aimKeep, allKeep, milkKeep;

    /// Waiting for the click that says where the aimed cum goes.
    public bool Aiming { get; private set; }

    /// The settings' "show it" for the tip: asked each frame the section is open.
    public void ShowTip() => showTip = true;

    /// The heart's Aimed cum (or its key): click where it's to go, then this player comes.
    public void BeginAim()
    {
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (!plugin.Climax.Available || !plugin.Climax.HasPenis(me) || plugin.Climax.Coming(me)) return;
        Aiming = true;
    }

    private bool dirtyShown;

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
        // Paired is enough: two players just standing together have the whole heart, and a press on it is Cum.
        var going = inDps || climax.SequenceOn || climax.Coming(me) || plugin.PairingState.Active;
        // Also while there's something to push out: Push out must stay in reach after the DPS.
        if (!plugin.Configuration.ClimaxHeart || !(going || climax.Dirty || plugin.Fluids.CanPushOut)) return;
        Heart(me, inDps, idle: !going);
    }

    // ---------------------------------------------------------------- the heart

    private void Heart(nint me, bool inDps, bool idle)
    {
        var config = plugin.Configuration;
        var climax = plugin.Climax;
        var now = ImGui.GetTime();
        var scale = ImGuiHelpers.GlobalScale * Math.Clamp(config.HeartScale, 0.5f, 2f);
        var heart = 96f * scale;
        var small = 40f * scale;
        var reach = heart * 0.72f;
        var pad = reach + small;
        var view = ImGui.GetMainViewport();
        var at = new Vector2(config.HeartX, config.HeartY);
        if (at.X < 0 || at.Y < 0) at = view.Size * new Vector2(0.62f, 0.55f);
        at = Vector2.Clamp(at, new Vector2(pad - heart / 2), Vector2.Max(view.Size - new Vector2(pad + heart / 2), new Vector2(pad)));
        var windowSize = new Vector2(pad * 2 + heart * 0.2f);
        ImGui.SetNextWindowPos(view.Pos + at + new Vector2(heart / 2) - windowSize / 2, ImGuiCond.Always);
        ImGui.SetNextWindowSize(windowSize, ImGuiCond.Always);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        // The window is a square far larger than the heart, with nothing drawn in most of it. It takes the mouse only on
        // the heart itself, and round it while the little buttons are out: left as it was, it swallowed every click on
        // the game (and on the spot editor) in that square, all the time now that the heart shows while paired.
        var fromHeart = Vector2.Distance(ImGui.GetMousePos(), view.Pos + at + new Vector2(heart / 2));
        var dragging = dragged || ImGui.IsMouseDown(ImGuiMouseButton.Left) && fromHeart < heart * 0.5f;
        if (!dragging && fromHeart > heart * 0.5f && !((armed || open > 0.05f || dirtyShown) && fromHeart < pad + small))
            flags |= ImGuiWindowFlags.NoInputs;
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        using var border = ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, 0f);
        var alpha = Math.Clamp(config.HeartOpacity, 0.1f, 1f);
        if (ImGui.Begin("##PoseKitClimaxHeart", flags))
        {
            var centre = ImGui.GetWindowPos() + windowSize / 2;
            var draw = ImGui.GetWindowDrawList();
            var mouse = ImGui.GetMousePos();
            var dt = MathF.Min(ImGui.GetIO().DeltaTime, 0.1f);
            // The little buttons: out once the heart itself is hovered, and kept out while the mouse goes on from it to
            // them. Coming at them from outside doesn't bring them out.
            var windowHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            var onHeart = windowHovered && Vector2.Distance(mouse, centre) < heart * 0.45f;
            var near = windowHovered && Vector2.Distance(mouse, centre) < pad + small * (aimOpen > 0.5f || allOpen > 0.5f || milkOpen > 0.5f ? 0.7f : 0.2f);
            armed = onHeart || (armed && near);
            open += ((armed ? 1f : 0f) - open) * (1f - MathF.Exp(-dt * 12f));

            ImGui.SetCursorScreenPos(centre - new Vector2(heart / 2));
            ImGui.InvisibleButton("##PoseKitHeart", new Vector2(heart));
            var hovered = ImGui.IsItemHovered();
            grow += ((hovered ? 1f : 0f) - grow) * (1f - MathF.Exp(-dt * 14f));
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4f))
            {
                dragged = true;
                at += ImGui.GetIO().MouseDelta;
                config.HeartX = at.X;
                config.HeartY = at.Y;
            }
            if (ImGui.IsItemDeactivated())
            {
                if (dragged) config.Save();
                else if (!idle) climax.Heart();
                dragged = false;
            }
            var wait = climax.WaitLeft;
            var cooling = wait > 0f;
            var beating = climax.SequenceOn || climax.Coming(me);
            var beat = beating ? 1f + 0.09f * MathF.Max(0f, MathF.Sin((float)now * 12f)) : 1f;
            Base(draw, centre, heart, alpha);
            HeartShape(draw, centre, heart * (0.82f + 0.12f * grow) * beat * 0.5f, alpha * (cooling || idle ? 0.55f : 1f));
            // Pressed: a white ring running out as it builds; gone, they come. After: the wait going round.
            var toCome = climax.ToCome;
            if (toCome >= 0f) Ring(draw, centre, heart * 0.52f, toCome, new Vector4(1f, 1f, 1f, 0.95f * alpha), 3f * scale);
            if (cooling) Ring(draw, centre, heart * 0.52f, wait, new Vector4(1f, 0.55f, 0.8f, 0.9f * alpha), 3f * scale);
            if (hovered && !idle && open > 0.8f)
                Pill(ImGui.GetForegroundDrawList(), centre + new Vector2(0, heart * 0.5f + 14f * scale), climax.SequenceOn ? climax.PartName : cooling ? "Wait" : inDps ? "Climax" : "Cum", scale, !cooling);

            var dirty = climax.Dirty;
            dirtyShown = dirty;
            var penis = climax.HasPenis(me);
            var fluids = plugin.Fluids;
            var pussy = !penis && fluids.HasPussy(me);
            var filled = fluids.CanPushOut;
            // The fifth out to the side: the corners' own second buttons open over the top and the bottom.
            Span<Vector2> corners = [new(-1, -1), new(1, -1), new(-1, 1), new(1, 1), new(MathF.Sqrt(2f), 0)];
            for (var b = 0; b < 5; b++)
            {
                if (b == 4 && !config.DpsOn) continue;
                // Cum: only with something to come out of. Idle: Cum and Clean up only, and Push out while full.
                if (b == 0 && !penis && !pussy) continue;
                if (idle && (b == 1 || (b == 3 && !filled))) continue;
                // Clean up: out by itself while there's cum on this player.
                var shown = b == 2 && dirty ? 1f : open;
                if (shown < 0.02f) continue;
                var ease = shown * shown * (3 - 2 * shown);
                var spot = centre + corners[b] * reach / MathF.Sqrt(2f) * ease * 1.25f;
                var usable = b == 2 ? dirty : b != 3 || filled;
                var dpsNow = b == 4 && inDps;
                var (icon, label) = b switch
                {
                    0 => (FontAwesomeIcon.Tint, pussy ? "Squirt" : "Cum"),
                    1 => (FontAwesomeIcon.Cog, "Settings"),
                    2 => (FontAwesomeIcon.Broom, "Clean up"),
                    3 => (FontAwesomeIcon.Water, "Push out"),
                    _ => (FontAwesomeIcon.SlidersH, dpsNow && plugin.Dps.Words is { Length: > 0 } words ? $"DPS: {words}" : "DPS"),
                };
                ImGui.SetCursorScreenPos(spot - new Vector2(small / 2));
                ImGui.InvisibleButton($"##PoseKitHeartButton{b}", new Vector2(small));
                var over = ImGui.IsItemHovered() && ease > 0.8f;
                var size = small * (over && usable ? 1.08f : 1f) * (0.4f + 0.6f * ease);
                var fade = ease * (usable ? 1f : 0.35f) * alpha;
                Base(draw, spot, size, fade);
                Icon(draw, spot, icon, size * 0.42f, fade);
                if (over) Pill(ImGui.GetForegroundDrawList(), spot + new Vector2(0, (corners[b].Y < 0 ? -1 : 1) * (small / 2 + 16f * scale)), label, scale, usable);
                if (ImGui.IsItemClicked() && usable && ease > 0.8f)
                    switch (b)
                    {
                        case 0: climax.ComeAlone(); break;
                        case 1: plugin.ToggleConfigUi(); break;
                        case 2: climax.CleanUp(); break;
                        case 3: fluids.PushOut(); break;
                        default: plugin.ToggleDps(); break;
                    }
                if (b == 2) Beside(draw, ref allOpen, ref allOver, ref allKeep, over, ease, spot, new Vector2(small * 1.02f, small * 0.62f), small, scale, alpha, FontAwesomeIcon.Broom,
                    "Clean all", climax.AnyCum, false, climax.CleanAll, now, dt);
                if (b == 0 && penis) Beside(draw, ref aimOpen, ref aimOver, ref aimKeep, over, ease, spot, new Vector2(small * 1.02f, -small * 0.62f), small, scale, alpha, FontAwesomeIcon.Tint,
                    "Aimed cum", !climax.Coming(me), true, BeginAim, now, dt);
                // Shoot milk beside it, with milk on: its own, since squirting or cumming doesn't bring milk.
                if (b == 0 && fluids.MilkOffered) Beside(draw, ref milkOpen, ref milkOver, ref milkKeep, over || aimOver, ease, spot,
                    pussy ? new Vector2(small * 1.02f, -small * 0.62f) : new Vector2(small * 0.15f, -small * 1.3f), small, scale, alpha, FontAwesomeIcon.Tint,
                    "Shoot milk", true, false, () => fluids.ShootMilk(), now, dt);
            }
        }
        ImGui.End();
    }

    /// A second button out beside one while that's hovered: a ring round it (all of it), or sights over it (aimed).
    private static void Beside(ImDrawListPtr draw, ref float shown, ref bool wasOver, ref double keep, bool parentOver, float parentEase, Vector2 parent, Vector2 off,
        float small, float scale, float alpha, FontAwesomeIcon icon, string label, bool usable, bool sights, Action click, double now, float dt)
    {
        if (parentOver || wasOver) keep = now + 0.45;
        shown += ((now < keep && parentEase > 0.8f ? 1f : 0f) - shown) * (1f - MathF.Exp(-dt * 14f));
        wasOver = false;
        if (shown <= 0.03f) return;
        var ease = shown * shown * (3 - 2 * shown);
        var size0 = small * 0.82f;
        var at = parent + off * ease;
        ImGui.SetCursorScreenPos(at - new Vector2(size0 / 2));
        ImGui.InvisibleButton($"##PoseKitHeartBeside{label}", new Vector2(size0));
        wasOver = ImGui.IsItemHovered() && ease > 0.8f;
        var size = size0 * (wasOver && usable ? 1.08f : 1f) * (0.4f + 0.6f * ease);
        var fade = ease * (usable ? 1f : 0.35f) * alpha;
        Base(draw, at, size, fade);
        Icon(draw, at, icon, size * 0.3f, fade);
        var ring = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.95f * fade));
        draw.AddCircle(at, size * 0.36f, ring, 24, 1.6f * scale);
        if (sights)
            foreach (var d in (ReadOnlySpan<Vector2>)[new(1, 0), new(-1, 0), new(0, 1), new(0, -1)])
                draw.AddLine(at + d * size * 0.26f, at + d * size * 0.46f, ring, 1.6f * scale);
        else draw.AddCircle(at, size * 0.44f, ring, 24, 1.0f * scale);
        if (wasOver) Pill(ImGui.GetForegroundDrawList(), at + new Vector2(0, (off.Y < 0 ? -1 : 1) * (size0 / 2 + 16f * scale)), label, scale, usable);
        if (ImGui.IsItemClicked() && ease > 0.8f && usable) click();
    }

    /// The round glass button everything sits on.
    private static void Base(ImDrawListPtr draw, Vector2 centre, float size, float alpha)
    {
        var r = size * 0.5f;
        draw.AddCircleFilled(centre, r, ImGui.GetColorU32(new Vector4(0.10f, 0.07f, 0.12f, 0.62f * alpha)), 48);
        draw.AddCircle(centre, r - 1f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.30f * alpha)), 48, MathF.Max(1f, size * 0.02f));
        // The gloss: a soft light across the top.
        draw.PathArcTo(centre, r * 0.84f, MathF.PI * 1.15f, MathF.PI * 1.85f, 24);
        draw.PathStroke(ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.16f * alpha)), ImDrawFlags.None, MathF.Max(1.5f, size * 0.05f));
    }

    /// A heart <paramref name="half"/> wide each side: two round tops and a point.
    private static void HeartShape(ImDrawListPtr draw, Vector2 centre, float half, float alpha)
    {
        var fill = ImGui.GetColorU32(new Vector4(1f, 0.36f, 0.62f, alpha));
        var r = half * 0.3f;
        Vector2 left = centre + new Vector2(-0.26f, -0.16f) * half, right = centre + new Vector2(0.26f, -0.16f) * half, point = centre + new Vector2(0f, 0.6f) * half;
        // Where the straight sides leave each top: the tangents from the point.
        Vector2 Tangent(Vector2 c, float way)
        {
            var to = point - c;
            var far = to.Length();
            var turn = MathF.Acos(Math.Clamp(r / far, 0f, 1f)) * way;
            var d = to / far;
            return c + new Vector2(d.X * MathF.Cos(turn) - d.Y * MathF.Sin(turn), d.X * MathF.Sin(turn) + d.Y * MathF.Cos(turn)) * r;
        }
        Vector2 tl = Tangent(left, 1f), tr = Tangent(right, -1f);
        draw.AddCircleFilled(left, r, fill, 32);
        draw.AddCircleFilled(right, r, fill, 32);
        draw.AddTriangleFilled(tl, tr, point, fill);
        draw.AddQuadFilled(tl, left, right, tr, fill);
        draw.AddCircleFilled(left + new Vector2(-0.3f, -0.35f) * r, r * 0.28f, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.45f * alpha)), 16);
    }

    private static void Ring(ImDrawListPtr draw, Vector2 centre, float radius, float part, Vector4 colour, float thick)
    {
        draw.PathArcTo(centre, radius, -MathF.PI / 2, -MathF.PI / 2 + MathF.Tau * Math.Clamp(part, 0f, 1f), 48);
        draw.PathStroke(ImGui.GetColorU32(colour), ImDrawFlags.None, thick);
    }

    private static void Icon(ImDrawListPtr draw, Vector2 centre, FontAwesomeIcon icon, float size, float alpha)
    {
        using var font = Plugin.PluginInterface.UiBuilder.IconFontHandle.Push();
        var text = icon.ToIconString();
        var ratio = size / MathF.Max(ImGui.GetFontSize(), 1f);
        var wide = ImGui.CalcTextSize(text) * ratio;
        draw.AddText(ImGui.GetFont(), size, centre - wide / 2, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)), text);
    }

    /// A button's name, in a pill by it.
    private static void Pill(ImDrawListPtr draw, Vector2 centre, string label, float scale, bool usable)
    {
        if (label.Length == 0) return;
        var text = ImGui.CalcTextSize(label);
        var half = (text + new Vector2(20f, 8f) * scale) / 2;
        draw.AddRectFilled(centre - half, centre + half, ImGui.GetColorU32(new Vector4(0.10f, 0.07f, 0.12f, 0.85f)), half.Y);
        draw.AddText(centre - text / 2, ImGui.GetColorU32(usable ? Vector4.One : new Vector4(0.69f, 0.69f, 0.69f, 1f)), label);
    }

    // ---------------------------------------------------------------- aimed

    /// Picking where it goes: the skin under the mouse (this player's or the partner's), else the floor. A click: this
    /// player comes, aimed there.
    private void Aim(nint me)
    {
        var climax = plugin.Climax;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsMouseClicked(ImGuiMouseButton.Right) || climax.Coming(me))
        {
            Aiming = false;
            return;
        }
        var scale = ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetForegroundDrawList();
        var mouse = ImGui.GetMousePos();
        const string hint = "Click where to aim (Esc: cancel)";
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
        nint onActor = 0;
        var best = float.MaxValue;
        Span<nint> bodies = [me, plugin.Dps.PartnerActor];
        foreach (var actor in bodies)
        {
            if (actor == 0 || !DpsState.Alive(actor) || BodyRegistry.DrawnLalafell(actor)) continue;
            plugin.BodyRegistry.Request(actor);
            if (PoseKit.Body.Body.ForReading(actor) is not { } body || Vector3.Distance(body.RootAt, camera) > 12f) continue;
            if (SkinPick.Under(body, plugin.BodyRegistry, skin, mouse, camera, 12f * scale) is not { } under || under.Depth >= best) continue;
            best = under.Depth;
            hit = body.ToWorld(under.Model);
            local = under.Model;
            onActor = actor;
            found = true;
        }
        if (!found && Plugin.GameGui.ScreenToWorld(mouse, out var floor, 30f))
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
