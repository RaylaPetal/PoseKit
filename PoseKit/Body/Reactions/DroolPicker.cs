using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using PoseKit.Body.Dps;
using PoseKit.Body.Reading;

namespace PoseKit.Body.Reactions;

/// <summary>What the faces writer shows the picker each frame: the surface and where each of its points is (world).</summary>
public sealed record DroolFrame(long Stamp, DroolSurface Surface, Vector3[] World);

/// <summary>The spot under the mouse, for the faces writer to hang the drool from while it's picked.</summary>
public sealed record DroolHover(DroolSurface Surface, DroolHit Hit);

/// <summary>A pick under way: whose face, and the lip's spot or the tongue's.</summary>
public sealed class DroolPick
{
    public required nint Actor;
    public required bool Tongue;
    public volatile DroolFrame? Frame;
    public volatile DroolHover? Hover;
}

/// <summary>
/// Where this player's drool hangs from, set by a click on their own lip or tongue: the face is held in its drooling
/// look (tongue out for the tongue's spot) while the spot is picked, the strand hangs from under the mouse, and the
/// click keeps the spot against the skin's rest pose, so it follows the skin whatever the face does. One spot for the
/// lip and one for the tongue, used when the tongue is out.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): DroolPick.cs.</remarks>
public sealed class DroolPicker(Configuration config, Faces faces, BodyRegistry registry)
{
    private Vector3[] screen = [];
    private long frame, shownAt = -100;

    /// Whether that spot waits for a click now.
    public bool Picking(bool tongue) => faces.Pick is { } pick && pick.Tongue == tongue;

    /// The settings, every frame their buttons are drawn: closed or folded, no click is waited for any more.
    public void Shown() => shownAt = frame;

    public void Begin(bool tongue)
    {
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (me == 0 || BodyRegistry.DrawnLalafell(me)) return;
        faces.Pick = new DroolPick { Actor = me, Tongue = tongue };
    }

    public void Cancel() => faces.Pick = null;

    /// Forgets a picked spot: the drool back where it hangs by itself.
    public void Reset(bool tongue)
    {
        if (Picking(tongue)) Cancel();
        if (tongue) (config.FaceTongueRestX, config.FaceTongueRestY, config.FaceTongueRestZ) = (0, 0, 0);
        else (config.FaceLipRestX, config.FaceLipRestY, config.FaceLipRestZ) = (0, 0, 0);
        config.Save();
    }

    public bool Picked(bool tongue) => DroolSkin.ValidRest(tongue
        ? new Vector3(config.FaceTongueRestX, config.FaceTongueRestY, config.FaceTongueRestZ)
        : new Vector3(config.FaceLipRestX, config.FaceLipRestY, config.FaceLipRestZ));

    public void Draw()
    {
        frame++;
        if (faces.Pick is not { } pick) return;
        var me = Plugin.ObjectTable.LocalPlayer?.Address ?? 0;
        if (me == 0 || me != pick.Actor || !config.FacesOn || !config.FaceDrool || frame - shownAt > 4 || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            Cancel();
            return;
        }
        registry.Request(me);
        var draw = ImGui.GetForegroundDrawList();
        var mouse = ImGui.GetMousePos();
        var part = pick.Tongue ? "tongue" : "lower lip";
        // The same see-through window the spots' picking has: the click is ours, and not the game's too.
        var viewport = ImGuiHelpers.MainViewport;
        ImGui.SetNextWindowPos(viewport.Pos);
        ImGui.SetNextWindowSize(viewport.Size);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        var overlay = ImGui.Begin("##PoseKitDroolOverlay", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav);
        ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
        var onIt = overlay && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        var pressed = onIt && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        ImGui.End();
        ImGui.PopStyleVar();

        var shown = pick.Frame;
        var hint = "Bring your face into view, close up";
        DroolHover? hover = null;
        if (shown != null && Environment.TickCount64 - shown.Stamp < 250)
        {
            hint = shown.World.Length == 0 ? $"No {part} skin was found on this face" : $"Click where on your {part} the drool hangs from";
            if (onIt) hover = Under(shown, mouse);
        }
        else if (registry.SkinOf(me) == null) hint = "Reading your face…";
        hint += "  ·  Esc cancels";
        var hintAt = mouse + new Vector2(18, 10);
        var hintSize = ImGui.CalcTextSize(hint);
        draw.AddRectFilled(hintAt - new Vector2(8, 4), hintAt + hintSize + new Vector2(8, 4), 0xE0100814, 9f);
        draw.AddText(hintAt, 0xFFFFFFFF, hint);
        pick.Hover = hover;
        if (hover == null || shown == null || !Plugin.GameGui.WorldToScreen(hover.Hit.Position(shown.World), out var dot)) return;
        var scale = ImGuiHelpers.GlobalScale;
        draw.AddCircle(dot, 5f * scale, 0xD0100814, 16, 3f * scale);
        draw.AddCircleFilled(dot, 3f * scale, 0xFFFFFFFF);
        if (!pressed) return;
        var rest = hover.Hit.Rest(hover.Surface);
        if (pick.Tongue) (config.FaceTongueRestX, config.FaceTongueRestY, config.FaceTongueRestZ) = (rest.X, rest.Y, rest.Z);
        else (config.FaceLipRestX, config.FaceLipRestY, config.FaceLipRestZ) = (rest.X, rest.Y, rest.Z);
        config.Save();
        Cancel();
    }

    private DroolHover? Under(DroolFrame shown, Vector2 mouse)
    {
        if (!DpsState.CameraPosition(out var camera)) return null;
        var world = shown.World;
        if (screen.Length != world.Length) screen = new Vector3[world.Length];
        var middle = Vector3.Zero;
        var counted = 0;
        for (var i = 0; i < world.Length; i++)
        {
            var seen = float.IsFinite(world[i].LengthSquared());
            screen[i] = seen && Plugin.GameGui.WorldToScreen(world[i], out var xy) ? new Vector3(xy, 0) : new Vector3(float.NaN);
            if (!seen) continue;
            middle += world[i];
            counted++;
        }
        if (counted == 0) return null;
        // The mouth is a few centimetres across: the way from the camera to it stands in for the camera's own.
        var forward = Bones.SafeNormal(middle / counted - camera, Vector3.UnitZ);
        return DroolSkin.UnderMouse(shown.Surface, world, screen, camera, forward, new Vector3(mouse, 0), 5f * ImGuiHelpers.GlobalScale) is { } hit
            ? new DroolHover(shown.Surface, hit) : null;
    }
}
