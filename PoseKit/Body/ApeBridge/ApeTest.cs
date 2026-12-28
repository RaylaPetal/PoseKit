#if DEBUG
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace PoseKit.Body.ApeBridge;

/// <summary>
/// Debug: /posekit apetest shows where APE measures the hips, thighs, butt and breasts of the target (or the player),
/// to check them on vanilla, modded and reshaped bodies before any hand goes there (dps-rest-hands task 2.3).
/// </summary>
public sealed class ApeTest(ApeBodies bodies)
{
    private static readonly uint[] Colours = [0, 0xFF40E0FF, 0xFFFF9040, 0xFF60FF60, 0xFFFF60FF];

    public bool On { get; private set; }

    public void Toggle()
    {
        On = !On;
        Plugin.ChatGui.Print(On
            ? "[PoseKit] APE test on: the measured hips (yellow), thighs (blue), butt (green) and breasts (pink) of your target, or of you."
            : "[PoseKit] APE test off.");
    }

    private static nint Who() => Plugin.TargetManager.Target?.Address ?? Plugin.ObjectTable.LocalPlayer?.Address ?? 0;

    /// Framework thread, before <see cref="ApeBodies.Tick"/>.
    public void Tick()
    {
        if (On) bodies.Want(Who());
    }

    public void Draw()
    {
        if (!On) return;
        var who = Who();
        var draw = ImGui.GetBackgroundDrawList();
        if (bodies.Broken)
        {
            draw.AddText(new Vector2(40, 200), 0xFF4040FF, "APE test: off after failures, see the log");
            return;
        }
        if (bodies.Of(who) is not { } live)
        {
            draw.AddText(new Vector2(40, 200), 0xFFFFFFFF, "APE test: reading the body...");
            return;
        }
        if (bodies.ShapeOf(who) is not { } shape)
        {
            draw.AddText(new Vector2(40, 200), 0xFFFFFFFF, "APE test: measuring...");
            return;
        }
        for (var where = 1; where < ApeBodies.RestNames.Length; where++)
            for (var side = 0; side < 2; side++)
            {
                if (ApeBodies.RestSpot(shape, where, side == 0) is not { } spot) continue;
                var (at, facing) = ApeBodies.World(live, spot);
                if (!Plugin.GameGui.WorldToScreen(at, out var on)) continue;
                draw.AddCircleFilled(on, 5f, Colours[where]);
                if (Plugin.GameGui.WorldToScreen(at + facing * 0.06f, out var tip)) draw.AddLine(on, tip, Colours[where], 2f);
            }
        var missing = shape.Missing.Length == 0 ? "all measured" : string.Join("; ", shape.Missing);
        draw.AddText(new Vector2(40, 200), 0xFFFFFFFF, $"APE test: {missing}\nread {live.Times.Read:0} ms, surface {live.Times.Surface:0} ms, pose {live.Times.Pose:0.00} ms");
    }
}
#endif
