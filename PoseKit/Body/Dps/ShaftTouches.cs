using System.Collections.Generic;

namespace PoseKit.Body.Dps;

/// <summary>A hand on a shaft this frame: whose shaft, whose hand and which, where along the shaft (0 the base, 1 the
/// tip), whether it strokes, and whether it slapped it this frame.</summary>
public readonly record struct ShaftTouch(nint Giver, nint HandOwner, int Side, float GripT, bool Stroking, bool Slapped);

/// <summary>
/// The hands holding shafts, as the hands writer left them (S&amp;G's softHands: each HandHold on a penis with its grip
/// along it). Written by the hands (Hands slot) every frame; read by the soft penis, which runs before the hands in Slappy
/// &amp; Grabby's frame order and so sees the last frame's, as S&amp;G's does (its hands are read on the UI side).
/// </summary>
public sealed class ShaftTouches
{
    private List<ShaftTouch> building = [], done = [];

    /// The touches from the last frame the hands ran.
    public IReadOnlyList<ShaftTouch> Now => done;

    /// The hands writer: one touch for this frame.
    public void Note(in ShaftTouch touch) => building.Add(touch);

    /// The hands writer, at the end of its frame: this frame's touches become <see cref="Now"/>.
    public void Publish()
    {
        (done, building) = (building, done);
        building.Clear();
    }
}
