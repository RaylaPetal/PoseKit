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
/// The climax bar: a round hub in PoseKit's theme, shown while paired, during a DPS, while coming, and while this
/// player has cum to clean off or something to push out. The hub is Climax in a DPS (the sequence for both) and Cum or
/// Squirt otherwise, with the build-up and the wait as a ring round it; under the mouse a ring of round buttons opens
/// with whatever applies now (coming alone, the aimed cum, milk, Push out, Swallow and Spit, Lick clean and Wipe off,
/// Clean up, the DPS window, the settings). Dragged by the hub. Also the aimed cum's click and the tip's marker.
/// </summary>
/// <remarks>PoseKit's own control (own-interface): what the buttons do is Slappy &amp; Grabby's climax heart (GPL-3.0, see
/// THIRD-PARTY-NOTICES.md: ClimaxHeart.cs, CumAim.cs), none of its look. The settings keep their "Heart" names in
/// <see cref="Configuration"/> so saved ones carry over.</remarks>
public sealed class ClimaxBar(Plugin plugin)
{
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> skin = [];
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
        wiping = peeAim = false;
        Aiming = licking = true;
    }

    private bool licking, wiping;

    /// Wipe off: click the spot on the partner, then this player's hand rubs the cum off there.
    public void BeginWipe()
    {
        if (!plugin.Climax.Available || !plugin.LickClean.Offered || plugin.RubClean.Going || plugin.LickClean.Going) return;
        peeAim = false;
        Aiming = licking = wiping = true;
    }

    /// Aimed pee: click where it's to go, then this player pees there.
    public void BeginPeeAim()
    {
        if (!plugin.Climax.Available || !plugin.Fluids.PeeOffered || plugin.Fluids.Peeing) return;
        licking = wiping = false;
        Aiming = peeAim = true;
    }

    private bool peeAim;

    public void BeginAim()
    {
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (!plugin.Climax.Available || !plugin.Climax.HasPenis(me) || plugin.Climax.Coming(me)) return;
        licking = peeAim = false;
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
        // Paired is enough: two players just standing together have the bar, and so has a player with a companion or
        // a GPose actor picked. Also while there's something to clean off or push out: those must stay in reach after
        // the DPS.
        var going = inDps || climax.SequenceOn || climax.Coming(me) || plugin.PairingState.Active || !plugin.Bodies.Synced;
        if (!plugin.Configuration.ClimaxHeart || !(going || climax.Dirty || plugin.Fluids.CanPushOut || plugin.LickClean.Offered)) return;
        Bar(me, inDps);
    }

    // ---------------------------------------------------------------- the bar

    private bool open;
    private double openUntil;

    /// PoseKit's own: a round hub with the main action in it and a ring of round buttons that opens round it under the
    /// mouse. The hub is what's dragged; a ring round it fills with the build-up or runs out with the wait.
    private void Bar(nint me, bool inDps)
    {
        var config = plugin.Configuration;
        var climax = plugin.Climax;
        var fluids = plugin.Fluids;
        var penis = climax.HasPenis(me);
        var pussy = !penis && fluids.HasPussy(me);
        var coming = climax.Coming(me);
        var wait = climax.WaitLeft;
        var toCome = climax.ToCome;
        var cleaning = plugin.LickClean.Going || plugin.RubClean.Going;

        // The ring's buttons: only what applies now, so there are never more than fit.
        var petals = new List<(string Id, FontAwesomeIcon Icon, string Text, string Name, string Tip, bool Enabled, Action Do)>();
        if (inDps && (penis || pussy))
            petals.Add(("Alone", FontAwesomeIcon.Tint, "", pussy ? "Squirt alone" : "Cum alone", "Only you, without the build-up.", !coming, () => climax.ComeAlone()));
        if (penis) petals.Add(("Aim", FontAwesomeIcon.Crosshairs, "", "Aimed cum", "Click where it's to go, then you come.", !coming, BeginAim));
        if (fluids.MilkOffered) petals.Add(("Milk", FontAwesomeIcon.Shower, "", "Shoot milk", "Milk from your breasts.", true, () => fluids.ShootMilk()));
        if (fluids.MilkOffered)
        {
            var milking = plugin.Milking;
            petals.Add(("Milking", FontAwesomeIcon.Hands, "", milking.SelfOn ? "Stop milking" : "Milk yourself",
                milking.SelfOn ? "Take your hands off." : "Your hands on your breasts, squeezing the milk out till you press this again.", true, milking.ToggleSelf));
            if (milking.PartnerOffered || milking.PartnerOn)
                petals.Add(("MilkThem", FontAwesomeIcon.HandsHelping, "", milking.PartnerOn ? "Stop milking them" : "Milk your partner",
                    milking.PartnerOn ? "Take your hands off them." : "Your hands on their breasts, squeezing their milk out till you press this again.", true, milking.TogglePartner));
        }
        if (fluids.PeeOffered)
        {
            petals.Add(("Pee", FontAwesomeIcon.Faucet, "", "Pee", "It goes the way you point and stays where it lands.", !fluids.Peeing, () => fluids.Pee()));
            petals.Add(("PeeAim", FontAwesomeIcon.Bullseye, "", "Aimed pee", "Click where it's to go, then you pee there.", !fluids.Peeing, BeginPeeAim));
        }
        if (fluids.CanPushOut) petals.Add(("Push", FontAwesomeIcon.SignOutAlt, "", "Push out", "Push out what was come in you.", true, () => fluids.PushOut()));
        if (plugin.MouthCum.Offered)
        {
            petals.Add(("Swallow", FontAwesomeIcon.AngleDoubleDown, "", "Swallow", $"Swallow the {plugin.MouthCum.HeldWord} in your mouth.", true, plugin.MouthCum.Swallow));
            petals.Add(("Spit", FontAwesomeIcon.AngleDoubleUp, "", "Spit", "Let it out: it runs down your chin.", true, plugin.MouthCum.Spit));
        }
        if (plugin.LickClean.Offered)
        {
            petals.Add(("Lick", FontAwesomeIcon.GrinTongue, "", "Lick clean", "Click a spot on your partner and lick the cum off there.", !cleaning && !coming, BeginLick));
            petals.Add(("Wipe", FontAwesomeIcon.HandPaper, "", "Wipe off", "Click a spot on your partner and rub the cum off there with your hand.", !cleaning && !coming, BeginWipe));
        }
        if (plugin.Hug.Offered)
        {
            petals.Add(("Hug", FontAwesomeIcon.PeopleArrows, "", plugin.Hug.On ? "Let go" : "Hug", plugin.Hug.On ? "Let go of your partner." : "Both arms round your partner. Stand right by them.", true, plugin.Hug.Toggle));
            petals.Add(("Kiss", FontAwesomeIcon.Kiss, "", "Kiss", "A short kiss on your partner's lips. Stand right by them.", !plugin.Kiss.Going, plugin.Kiss.Toggle));
        }
        if (plugin.Configuration.SlapsOn)
            petals.Add(("Slap", FontAwesomeIcon.HandPaper, "", plugin.Slaps.On ? "Stop slapping" : "Slap", plugin.Slaps.On ? "The rings go away." : "Rings show on your partner and you: click one to slap it. Shift slaps both sides.", true, plugin.Slaps.Toggle));
        if (config.UndressOn)
        {
            petals.Add(("Undress", FontAwesomeIcon.Tshirt, "", "Undress", "Shows a point on each piece you and your partner wear: click one to take it off. Your partner is asked first.", true, () => plugin.Undress.BeginPick(false)));
            petals.Add(("Redress", FontAwesomeIcon.UndoAlt, "", "Get dressed", "Shows a point on each piece that came off: click one to put it back, or Everything.", true, () => plugin.Undress.BeginPick(true)));
        }
        if (config.RemoteToysOn) petals.Add(("Remote", FontAwesomeIcon.Mobile, "", "Toy remote", "Buzz your partner's worn toys, or your own. They're asked first.", true, plugin.ToggleRemote));
        if (!plugin.Bodies.Synced) petals.Add(("OtherComes", FontAwesomeIcon.UserFriends, "", "Make them come", $"{plugin.Bodies.NameOf(plugin.Bodies.With)} comes, on your screen.", true, plugin.Climax.OtherComes));
        if (config.ToyboxOn) petals.Add(("Toybox", FontAwesomeIcon.BoxOpen, "", "Toybox", "A toy in each hand, taken in and out of a spot: yours or your partner's.", true, plugin.ToggleToybox));
        petals.Add(("Clean", FontAwesomeIcon.Broom, "", "Clean up", climax.Dirty ? "Wipe the cum off yourself." : "Nothing on you to clean.", climax.Dirty, climax.CleanUp));
        if (climax.AnyCum) petals.Add(("CleanAll", FontAwesomeIcon.TrashAlt, "", "Clean everything", "Everyone and the floor, on your screen.", true, climax.CleanAll));
        if (plugin.PairingState.IsGroup)
        {
            // The member switch: everything on the ring that is with someone is with the picked member.
            var pairing = plugin.PairingState;
            petals.Add(("With", FontAwesomeIcon.Users, "", $"With {pairing.Peer?.Name ?? "nobody"}", "Who the hug, kiss, slaps, toys and the DPS row are with. Click for the next member.", true, () =>
            {
                var members = pairing.Members;
                var at = -1;
                for (var i = 0; i < members.Count; i++)
                    if (members[i].Equals(pairing.Peer)) at = i;
                plugin.Bodies.With = 0;
                if (members.Count > 0) pairing.Focus(members[(at + 1) % members.Count]);
            }));
        }
        if (config.DpsOn) petals.Add(("Dps", FontAwesomeIcon.None, "DPS", "DPS", "The DPS window: what's running, and starting or switching one by hand.", true, plugin.ToggleDps));
        petals.Add(("Settings", FontAwesomeIcon.Cog, "", "Settings", "Open the settings.", true, plugin.ToggleConfigUi));

        // The size setting's own default (120%) is the game's text size.
        var fontScale = Math.Clamp(config.HeartScale, 0.5f, 2f) / 1.2f;
        var s = ImGuiHelpers.GlobalScale * fontScale;
        float hubR = 27f * s, petalR = 15f * s;
        // Wide enough that the buttons never touch, however many there are.
        var ringR = MathF.Max(hubR + 7f * s + petalR, (petalR + 2.5f * s) / MathF.Sin(MathF.PI / Math.Max(petals.Count, 3)));
        var outer = ringR + petalR + 3f * s;

        var view = ImGui.GetMainViewport();
        var corner = new Vector2(config.HeartX, config.HeartY);
        if (corner.X < 0 || corner.Y < 0) corner = view.Size * new Vector2(0.62f, 0.55f);
        corner = Vector2.Clamp(corner, Vector2.Zero, Vector2.Max(view.Size - new Vector2(hubR * 2), Vector2.Zero));
        var centre = view.Pos + corner + new Vector2(hubR);

        // Open under the mouse, and a moment after it leaves so a slip doesn't close it.
        var time = ImGui.GetTime();
        if (Vector2.Distance(ImGui.GetMousePos(), centre) <= (open ? outer : hubR)) openUntil = time + 0.35;
        open = time < openUntil && !Aiming && !dragged;
        var half = (open ? outer : hubR) + 3f * s;

        ImGui.SetNextWindowPos(centre - new Vector2(half), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(half * 2), ImGuiCond.Always);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
            ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse;
        using var theme = PoseKitUi.PushTheme();
        using var alpha = ImRaii.PushStyle(ImGuiStyleVar.Alpha, Math.Clamp(config.HeartOpacity, 0.1f, 1f));
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var said = "";
        if (ImGui.Begin("##PoseKitClimaxBar", flags))
        {
            ImGui.SetWindowFontScale(fontScale);
            var draw = ImGui.GetWindowDrawList();
            var bg = ImGui.GetColorU32(PoseKitUi.WindowBg);
            var accent = ImGui.GetColorU32(PoseKitUi.Accent);
            var muted = ImGui.GetColorU32(PoseKitUi.AccentMuted);
            var white = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f));
            var dim = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.35f));

            if (open)
                for (var i = 0; i < petals.Count; i++)
                {
                    var petal = petals[i];
                    var angle = -MathF.PI / 2 + MathF.PI * 2 * i / petals.Count;
                    var at = centre + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * ringR;
                    ImGui.SetCursorScreenPos(at - new Vector2(petalR));
                    var pressed = ImGui.InvisibleButton($"##PoseKitBar{petal.Id}", new Vector2(petalR * 2)) && petal.Enabled;
                    var over = ImGui.IsItemHovered() && Vector2.Distance(ImGui.GetMousePos(), at) <= petalR;
                    draw.AddCircleFilled(at, petalR, over && petal.Enabled ? muted : bg, 32);
                    draw.AddCircle(at, petalR, over && petal.Enabled ? accent : muted, 32, 1.2f * s);
                    if (petal.Text.Length > 0)
                    {
                        var box = ImGui.CalcTextSize(petal.Text) * 0.82f;
                        draw.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 0.82f, at - box / 2, petal.Enabled ? white : dim, petal.Text);
                    }
                    else
                    {
                        using var icons = ImRaii.PushFont(UiBuilder.IconFont);
                        var glyph = petal.Icon.ToIconString();
                        draw.AddText(at - ImGui.CalcTextSize(glyph) / 2, petal.Enabled ? white : dim, glyph);
                    }
                    if (over)
                    {
                        said = petal.Name;
                        ImGui.SetTooltip($"{petal.Name}\n{petal.Tip}");
                    }
                    if (pressed && over) petal.Do();
                }

            // The hub: both of you in a DPS, yourself otherwise.
            var main = inDps ? "Climax" : pussy ? "Squirt" : "Cum";
            var canMain = (penis || pussy) && !coming && !climax.SequenceOn && wait <= 0f;
            ImGui.SetCursorScreenPos(centre - new Vector2(hubR));
            ImGui.InvisibleButton("##PoseKitBarHub", new Vector2(hubR * 2));
            var onHub = ImGui.IsItemHovered();
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 3f))
            {
                dragged = true;
                corner += ImGui.GetIO().MouseDelta;
                config.HeartX = corner.X;
                config.HeartY = corner.Y;
            }
            if (ImGui.IsItemDeactivated())
            {
                if (dragged) config.Save();
                else if (onHub && canMain) climax.Heart();
                dragged = false;
            }
            draw.AddCircleFilled(centre, hubR, onHub && canMain ? muted : bg, 48);
            draw.AddCircle(centre, hubR, canMain ? accent : muted, 48, 1.6f * s);
            // The build-up filling, or the wait running out.
            var part = toCome >= 0f ? 1f - toCome : wait > 0f ? wait : -1f;
            if (part > 0.002f)
            {
                draw.PathArcTo(centre, hubR + 3.5f * s, -MathF.PI / 2, -MathF.PI / 2 + MathF.PI * 2 * Math.Clamp(part, 0f, 1f), 48);
                draw.PathStroke(toCome >= 0f ? accent : white, ImDrawFlags.None, 3f * s);
            }
            var label = ImGui.CalcTextSize(main);
            draw.AddText(centre - label / 2, canMain ? white : dim, main);
            if (onHub && !dragged)
                ImGui.SetTooltip((climax.SequenceOn ? "The climax is on its way." : wait > 0f ? "Not yet: catching breath." :
                    inDps ? "Both of you build up and come together." : pussy ? "You squirt." : penis ? "You come." : "Nothing to come with.") +
                    "\nDrag to move. The rest opens round it.");
        }
        ImGui.End();

        // Under it: the button under the mouse, else what the climax is at.
        var line = said.Length > 0 ? said : climax.SequenceOn ? climax.PartName : wait > 0f ? "Catching breath" : "";
        if (line.Length == 0) return;
        var fore = ImGui.GetForegroundDrawList();
        var text = ImGui.CalcTextSize(line);
        var below = centre + new Vector2(-text.X / 2, half + 2f * s);
        fore.AddText(below + Vector2.One, 0xC0000000, line);
        fore.AddText(below, 0xFFFFFFFF, line);
    }

    // ---------------------------------------------------------------- aimed

    /// Picking where it goes: the skin under the mouse (this player's or the partner's), else the floor. A click: this
    /// player comes, aimed there.
    private void Aim(nint me)
    {
        var climax = plugin.Climax;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsMouseClicked(ImGuiMouseButton.Right) || (!peeAim && climax.Coming(me)))
        {
            Aiming = licking = wiping = peeAim = false;
            return;
        }
        var scale = ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetForegroundDrawList();
        var mouse = ImGui.GetMousePos();
        var hint = licking ? wiping ? "Click the cum to wipe off your partner (Esc: cancel)" : "Click the cum on your partner (Esc: cancel)" : "Click where to aim (Esc: cancel)";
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
            if (wiping) plugin.RubClean.Start(local, normal);
            else plugin.LickClean.Start(local, normal);
            wiping = false;
            return;
        }
        if (peeAim)
        {
            peeAim = false;
            plugin.Fluids.Pee(hit, onActor, local);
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
