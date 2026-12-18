using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;

namespace PoseKit.Body;

/// <summary>
/// This player's own pussy, anus and mouth spots and setting them up, as Slappy &amp; Grabby does (its Configure Holes and
/// UpdateDpsPick): a click on the skin of the own character puts the opening and the way in there, kept against the spot's
/// bone; sliders nudge the rest. Only these three can be set; hands and breasts are found on the body.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed unsafe class SpotEditor(Configuration config, BodyRegistry registry)
{
    /// The spots a player can set up.
    public const int Count = 3;

    // PoseKit's own: the theme's purple, the presets' teal, the favourites' gold (ABGR).
    private static readonly uint[] Colours = [0xFFFFA6C7, 0xFFC2D661, 0xFF4DCCFF];
    private static readonly string[] Names = ["pussy", "anus", "mouth"];

    private readonly DpsHole?[] own = new DpsHole?[Count];
    private readonly string[] read = ["", "", ""];
    private readonly List<(Vector3 Model, Vector3 Normal, ZoneKind Kind)> skin = [];
    private nint fadedActor;
    private int showMask;

    /// The spot waiting for a click, or -1.
    public int Picking { get; set; } = -1;

    /// How solid this player's character is drawn while spots are being set up, on this screen only (S&amp;G: 30% see-through).
    public float Solid { get; set; } = 0.7f;

    /// This player's spot as set, or null while it's as it comes. The same instance until it changes.
    public DpsHole? Own(Spot spot)
    {
        var i = (int)spot;
        if (i is < 0 or >= Count) return null;
        var text = Saved(i);
        if (text == read[i]) return own[i];
        read[i] = text;
        return own[i] = text.Length > 0 ? DpsHole.Decode(text) : null;
    }

    /// Keeps a spot as set; one the same as it comes is kept as "not set", so it isn't sent either.
    public void Set(Spot spot, DpsHole hole)
    {
        var text = hole.SameAs(BodySpots.Default(spot)) ? "" : hole.Encode();
        switch (spot)
        {
            case Spot.Pussy: config.DpsSpotPussy = text; break;
            case Spot.Anus: config.DpsSpotAnus = text; break;
            case Spot.Mouth: config.DpsSpotMouth = text; break;
            default: return;
        }
        config.Save();
    }

    public void Clear(Spot spot) => Set(spot, BodySpots.Default(spot));

    /// The settings have this spot open: its points are shown on this player and their character is drawn faded.
    public void Show(Spot spot) => showMask |= 1 << (int)spot;

    private string Saved(int i) => (i switch { 0 => config.DpsSpotPussy, 1 => config.DpsSpotAnus, _ => config.DpsSpotMouth }) ?? "";

    /// Every frame, after the windows: the markers, the click and the fade.
    public void Draw()
    {
        var shown = showMask;
        showMask = 0;
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (me == 0 || BodyRegistry.DrawnLalafell(me))
        {
            Picking = -1;
            return;
        }
        // Settings closed or folded: no click is waited for any more.
        if (Picking >= 0 && (shown & (1 << Picking)) == 0) Picking = -1;
        Fade(shown != 0 ? me : 0);
        if (shown == 0 || Body.ForReading(me) is not { } body) return;
        Markers(body, shown);
        if (Picking >= 0) Pick(body, (Spot)Picking);
    }

    /// Puts the character back to solid; also on unload.
    public void FadeOff() => Fade(0);

    private void Fade(nint actor)
    {
        if (Solid >= 0.999f) actor = 0;
        if (fadedActor != 0 && fadedActor != actor)
        {
            if (DpsState.Alive(fadedActor)) ((Character*)fadedActor)->Alpha = 1f;
            fadedActor = 0;
        }
        if (actor == 0) return;
        // The character's own fade: the game draws its model from it every frame.
        var character = (Character*)actor;
        if (MathF.Abs(character->Alpha - Solid) > 0.005f) character->Alpha = Solid;
        fadedActor = actor;
    }

    private void Pick(Body body, Spot spot)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            Picking = -1;
            return;
        }
        var draw = ImGui.GetForegroundDrawList();
        var mouse = ImGui.GetMousePos();
        var hint = $"Pick your {Names[(int)spot]} on your character  ·  Esc cancels";
        var hintAt = mouse + new Vector2(18, 10);
        var hintSize = ImGui.CalcTextSize(hint);
        draw.AddRectFilled(hintAt - new Vector2(8, 4), hintAt + hintSize + new Vector2(8, 4), 0xE0100814, 9f);
        draw.AddText(hintAt, Colours[(int)spot], hint);
        // A see-through window over the whole screen while it's picked, as the aimed cum has: a click on the game itself
        // doesn't reach here (the dot showed and the click did nothing), and this way it isn't the game's too. Over
        // another window (the settings) it isn't hovered, so nothing is picked through one.
        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos);
        ImGui.SetNextWindowSize(viewport.Size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var overlay = ImGui.Begin("##PoseKitSpotOverlay", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav);
        // Behind every other window: a new window starts in front, and the settings must stay in reach.
        ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
        var onIt = overlay && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        var pressed = onIt && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        ImGui.End();
        ImGui.PopStyleVar();
        if (!onIt) return;
        if (!body.Read(BodySpots.BoneOf(spot), out var boneAt, out var boneTurn) || !DpsState.CameraPosition(out var camera)) return;
        if ((SkinUnder(body, mouse, camera) ?? (spot == Spot.Mouth ? FaceUnder(body, mouse, boneAt) : null)) is not { } hit) return;
        var scale = ImGuiHelpers.GlobalScale;
        if (Plugin.GameGui.WorldToScreen(body.ToWorld(hit.Model), out var dot))
        {
            draw.AddCircle(dot, 7.5f * scale, 0xD0100814, 24, 4f * scale);
            draw.AddCircle(dot, 7.5f * scale, 0xFFFFFFFF, 24, 2f * scale);
            draw.AddCircleFilled(dot, 2.5f * scale, 0xFFFFFFFF);
        }
        if (!pressed) return;
        // Kept against its bone: the place, and the way in (into the skin there).
        var undo = Quaternion.Inverse(boneTurn);
        var hole = (Own(spot) ?? BodySpots.Default(spot)).Clone();
        hole.At = Vector3.Transform(hit.Model - boneAt, undo);
        hole.Way = Bones.SafeNormal(Vector3.Transform(-hit.Normal, undo), -Vector3.UnitZ);
        Set(spot, hole);
        Picking = -1;
        Plugin.ChatGui.Print($"[PoseKit] Your {Names[(int)spot]} is set.");
    }

    private (Vector3 Model, Vector3 Normal)? SkinUnder(Body body, Vector2 mouse, Vector3 camera) =>
        SkinPick.Under(body, registry, skin, mouse, camera, 26 * ImGuiHelpers.GlobalScale) is { } hit ? (hit.Model, hit.Normal) : null;

    /// The mouth has no body skin: the front of the face, where the mouse is over it.
    private static (Vector3 Model, Vector3 Normal)? FaceUnder(Body body, Vector2 mouse, Vector3 boneAt)
    {
        const float step = 0.03f;
        var centre = boneAt + Vector3.UnitZ * 0.085f;
        var spot = centre;
        for (var pass = 0; pass < 3; pass++)
        {
            if (!Plugin.GameGui.WorldToScreen(body.ToWorld(spot), out var s0) ||
                !Plugin.GameGui.WorldToScreen(body.ToWorld(spot + Vector3.UnitX * step), out var sx) ||
                !Plugin.GameGui.WorldToScreen(body.ToWorld(spot + Vector3.UnitY * step), out var sy))
            {
                spot = centre;
                break;
            }
            Vector2 ax = (sx - s0) / step, ay = (sy - s0) / step, need = mouse - s0;
            var det = ax.X * ay.Y - ax.Y * ay.X;
            if (MathF.Abs(det) < 1e-3f) break;
            spot += Vector3.UnitX * ((need.X * ay.Y - need.Y * ay.X) / det) + Vector3.UnitY * ((ax.X * need.Y - ax.Y * need.X) / det);
        }
        return Vector3.Distance(spot, centre) < 0.14f ? (spot, Vector3.UnitZ) : null;
    }

    /// The open spots on this player, in PoseKit's own marks (own-interface): a ring at the opening, a dotted path to a
    /// diamond as deep as it goes, and an arrow where it heads for.
    private void Markers(Body body, int mask)
    {
        var draw = ImGui.GetForegroundDrawList();
        var scale = ImGuiHelpers.GlobalScale;
        const uint dark = 0xD0100814;
        for (var i = 0; i < Count; i++)
        {
            if ((mask & (1 << i)) == 0) continue;
            var spot = (Spot)i;
            if (!BodySpots.World(body, spot, Own(spot) ?? BodySpots.Default(spot), out var at, out _, out var mid, out var inside)) continue;
            var colour = Colours[i];
            // Each point on its own: one behind the camera leaves the others drawn.
            var aSeen = Seen(at, out var a);
            var mSeen = Seen(mid, out var m);
            var bSeen = Seen(inside, out var b);
            if (aSeen && mSeen) Dots(a, m, colour);
            if (mSeen && bSeen) Dots(m, b, colour);
            if (bSeen)
            {
                // An arrowhead the way it's going.
                var from = mSeen ? m : aSeen ? a : b - Vector2.UnitY;
                var way = b - from;
                way = way.LengthSquared() > 1e-4f ? Vector2.Normalize(way) : -Vector2.UnitY;
                var side = new Vector2(-way.Y, way.X);
                Vector2 tip = b + way * 7 * scale, left = b - way * 3 * scale + side * 5 * scale, right = b - way * 3 * scale - side * 5 * scale;
                draw.AddTriangleFilled(tip, left, right, colour);
                draw.AddTriangle(tip, left, right, dark, 1.5f);
                Tag(b + new Vector2(10, -8) * scale, "direction", colour, false);
            }
            if (mSeen)
            {
                var r = 5.5f * scale;
                Vector2 up = m - Vector2.UnitY * r, rightOf = m + Vector2.UnitX * r, down = m + Vector2.UnitY * r, leftOf = m - Vector2.UnitX * r;
                draw.AddQuadFilled(up, rightOf, down, leftOf, colour);
                draw.AddQuad(up, rightOf, down, leftOf, dark, 1.5f);
                Tag(m + new Vector2(10, -8) * scale, "depth", colour, false);
            }
            if (aSeen)
            {
                draw.AddCircle(a, 7.5f * scale, dark, 24, 4f * scale);
                draw.AddCircle(a, 7.5f * scale, colour, 24, 2f * scale);
                draw.AddCircleFilled(a, 2.5f * scale, colour);
                Tag(a + new Vector2(12, -9) * scale, Names[i], colour, true);
            }
        }

        static bool Seen(Vector3 world, out Vector2 screen) =>
            Plugin.GameGui.WorldToScreen(world, out screen, out _) && float.IsFinite(screen.X + screen.Y);

        void Dots(Vector2 from, Vector2 to, uint colour)
        {
            var far = Vector2.Distance(from, to);
            var step = 7f * scale;
            for (var d = step; d < far - step * 0.5f; d += step)
                draw.AddCircleFilled(Vector2.Lerp(from, to, d / far), 1.6f * scale, colour, 8);
        }

        // The spot's name on a dark pill; the other two as plain small words.
        void Tag(Vector2 p, string text, uint colour, bool pill)
        {
            if (pill)
            {
                var wide = ImGui.CalcTextSize(text);
                draw.AddRectFilled(p - new Vector2(6, 2) * scale, p + wide + new Vector2(6, 2) * scale, dark, 8f * scale);
            }
            else draw.AddText(p + new Vector2(1, 1), dark, text);
            draw.AddText(p, colour, text);
        }
    }
}
