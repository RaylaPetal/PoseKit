using System;
using System.Numerics;

namespace PoseKit;

public enum NudgeDirection { Forward, Back, Left, Right, Up, Down, TurnLeft, TurnRight }

/// <summary>Small steps of the live offset, relative to the way the player is drawn facing.</summary>
public static class OffsetNudge
{
    /// One step: 1 cm, or 1 degree for a turn.
    public const float StepDistance = 0.01f;
    public const float StepAngle = MathF.PI / 180f;

    private const long RepeatDelayMs = 400;
    private const int RepeatsPerSecond = 8;

    /// How many steps a button held this long has made: one on the press, then 8 a second after 0.4 seconds.
    public static int StepsAfter(long heldMs) =>
        heldMs < RepeatDelayMs ? 1 : 2 + (int)((heldMs - RepeatDelayMs) * RepeatsPerSecond / 1000);

    /// The offset's position already lives in the drawn facing's frame (see BoneAlignService.Finish), so a move is added as
    /// it is. A turn changes that frame, so the position is turned back by as much and the player turns on the spot.
    /// The rotation is kept in one turn, as the slider does.
    /// <param name="gameOffset">The part of the draw offset that is the game's own, which turns along.</param>
    public static PoseOffset Apply(PoseOffset offset, Vector3 gameOffset, NudgeDirection direction, int steps)
    {
        var distance = StepDistance * steps;
        switch (direction)
        {
            // The game's characters face +Z, which puts +X on their left.
            case NudgeDirection.Forward: offset.Position.Z += distance; break;
            case NudgeDirection.Back: offset.Position.Z -= distance; break;
            case NudgeDirection.Left: offset.Position.X += distance; break;
            case NudgeDirection.Right: offset.Position.X -= distance; break;
            case NudgeDirection.Up: offset.Position.Y += distance; break;
            case NudgeDirection.Down: offset.Position.Y -= distance; break;
            case NudgeDirection.TurnLeft or NudgeDirection.TurnRight:
                var turn = StepAngle * steps * (direction == NudgeDirection.TurnLeft ? 1 : -1);
                var back = Quaternion.CreateFromYawPitchRoll(-turn, 0f, 0f);
                offset.Position = Vector3.Transform(offset.Position + gameOffset, back) - gameOffset;
                offset.Rotation = (offset.Rotation + turn) % MathF.Tau;
                if (offset.Rotation < 0f) offset.Rotation += MathF.Tau;
                break;
        }
        return offset;
    }
}

/// <summary>Which side moves when both are lined up on each other. Both sides work it out the same way, with no messages
/// beyond the press itself.</summary>
public static class LineUpRule
{
    private const long SameTimeMs = 2000;

    /// Whether this side lets go when the partner's press arrives. A press is a request, so the presser moves; when both
    /// pressed at nearly the same time, the side whose "Name@World" sorts first does.
    public static bool LetsGo(long? ownPressAt, long now, string ownAddress, string partnerAddress)
    {
        var sameTime = ownPressAt is { } pressed && now - pressed <= SameTimeMs;
        return !sameTime || string.CompareOrdinal(ownAddress, partnerAddress) > 0;
    }
}
