// The stick figure format and its framing are adapted from Plappy (GPL-3.0). See THIRD-PARTY-NOTICES.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace PoseKit.Wires;

/// <summary>An animation reduced to a stick figure: the main joints' places over one round of it.</summary>
public sealed class WireClip
{
    private const uint Magic = 0x31574B50; // "PKW1"
    public const int MaxFrames = 48;

    /// The joints kept, in order. Every human skeleton has all of them.
    public static readonly string[] Joints =
    [
        "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao",
        "j_ude_a_l", "j_ude_b_l", "j_te_l", "j_ude_a_r", "j_ude_b_r", "j_te_r",
        "j_asi_a_l", "j_asi_b_l", "j_asi_c_l", "j_asi_d_l", "j_asi_e_l",
        "j_asi_a_r", "j_asi_b_r", "j_asi_c_r", "j_asi_d_r", "j_asi_e_r",
    ];

    /// The lines drawn, as pairs of <see cref="Joints"/>. The head is a circle on the end of the neck's line.
    public static readonly (int From, int To)[] Lines =
    [
        (0, 1), (1, 2), (2, 3), (3, 4), (4, 5),
        (3, 6), (6, 7), (7, 8), (3, 9), (9, 10), (10, 11),
        (0, 12), (12, 13), (13, 15), (15, 16), (0, 17), (17, 18), (18, 20), (20, 21),
    ];

    public const int Head = 5;

    /// The first of <see cref="Lines"/> are the spine, hips to head.
    public const int SpineLines = 5;

    public required float Duration { get; init; }

    /// Per frame, per joint: metres from the character's spot, Y up, Z forward.
    public required Vector3[][] Frames { get; init; }

    /// A joint's place at <paramref name="time"/> seconds, between the two frames around it, looping.
    public Vector3 At(int joint, float time)
    {
        if (Frames.Length == 1 || !(Duration > 0))
            return Frames[0][joint];
        var at = (time % Duration + Duration) % Duration / Duration * Frames.Length;
        var from = (int)at % Frames.Length;
        return Vector3.Lerp(Frames[from][joint], Frames[(from + 1) % Frames.Length][joint], at - (int)at);
    }

    /// A missing or locked cache entry just means sampling the animation again.
    public static WireClip? Cached(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return Read(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// Through a temp file, so a half-written figure is never read back.
    public void Save(string path)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temp))
                Write(stream);
            File.Move(temp, path, true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        writer.Write(Magic);
        writer.Write(Duration);
        writer.Write((ushort)Frames.Length);
        writer.Write((ushort)Joints.Length);
        foreach (var frame in Frames)
        foreach (var point in frame)
        {
            writer.Write((Half)point.X);
            writer.Write((Half)point.Y);
            writer.Write((Half)point.Z);
        }
    }

    /// A figure saved by <see cref="Write"/>; null for a file that isn't one (it is then made again).
    public static WireClip? Read(Stream stream)
    {
        try
        {
            using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, true);
            if (reader.ReadUInt32() != Magic) return null;
            var duration = reader.ReadSingle();
            var count = reader.ReadUInt16();
            if (reader.ReadUInt16() != Joints.Length || count is 0 or > MaxFrames || !float.IsFinite(duration))
                return null;

            var frames = new Vector3[count][];
            for (var i = 0; i < count; i++)
            {
                frames[i] = new Vector3[Joints.Length];
                for (var j = 0; j < Joints.Length; j++)
                {
                    var point = new Vector3((float)reader.ReadHalf(), (float)reader.ReadHalf(), (float)reader.ReadHalf());
                    if (!float.IsFinite(point.LengthSquared())) return null;
                    frames[i][j] = point;
                }
            }
            return new WireClip { Duration = duration, Frames = frames };
        }
        catch (EndOfStreamException)
        {
            return null;
        }
    }
}

/// <summary>
/// The figures of one animation seen from a little left of the front and from above, fitted into a square.
/// They all stand on one spot facing one way, as a paired play puts them.
/// </summary>
public static class WireView
{
    private const float Yaw = .55f, Pitch = .34f, Margin = .08f;
    private static readonly Quaternion Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw);

    /// The picture's bounds over the whole round, so the figures don't grow and shrink as they move.
    public static (Vector2 Centre, float Side) Fit(IReadOnlyList<WireClip> figures)
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var figure in figures)
        foreach (var frame in figure.Frames)
        foreach (var joint in frame)
        {
            var at = Flat(joint);
            min = Vector2.Min(min, at);
            max = Vector2.Max(max, at);
        }
        if (min.X > max.X) return (Vector2.Zero, 1);

        // Room for the heads above the last joint, and never closer than a sitting figure.
        max.Y += .12f;
        return ((min + max) / 2, Math.Max(1.1f, Math.Max(max.X - min.X, max.Y - min.Y)) / (1 - 2 * Margin));
    }

    /// A joint's place in a square of 1 by 1, from its top left.
    public static Vector2 Point(WireClip figure, int joint, float time, (Vector2 Centre, float Side) fit)
    {
        var at = (Flat(figure.At(joint, time)) - fit.Centre) / fit.Side;
        return new Vector2(.5f + at.X, .5f - at.Y);
    }

    /// The spot they stand on, in the same square.
    public static Vector2 Floor((Vector2 Centre, float Side) fit)
    {
        var at = -fit.Centre / fit.Side;
        return new Vector2(.5f + at.X, .5f - at.Y);
    }

    private static Vector2 Flat(Vector3 joint)
    {
        var at = Vector3.Transform(joint, Turn);
        return new Vector2(at.X, at.Y * MathF.Cos(Pitch) - at.Z * MathF.Sin(Pitch));
    }
}
