using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace PoseKit.Body.Remote;

/// <summary>One of a player's toys a partner's remote can buzz: on at all, where the vibrator sits (0 pussy, 1 anus),
/// its size, how far in the vibrator is (0 at the opening, 1 deep) and how far it's moved from where it sits (metres on a
/// usual body: side, up, in or along). Saved with the settings, so its members are properties.</summary>
[Serializable]
public sealed class WornToy
{
    public bool On { get; set; }
    public int Spot { get; set; }
    public float Size { get; set; } = 1f;
    public float Depth { get; set; } = 0.5f;
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }
    public float OffsetZ { get; set; }

    public Vector3 Offset => new(OffsetX, OffsetY, OffsetZ);
}

/// <summary>
/// The toy remote's pure rules: the four toys, the six patterns and how strong each is at a moment, how a remote's state
/// and a player's toys are written into a pairing line. The numbers and the patterns are Slappy &amp; Grabby's.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): RemoteToy.cs.</remarks>
public static class RemotePatterns
{
    public const int Vibe = 0, Plug = 1, Ring = 2, Clamps = 3, Count = 4;
    public static readonly string[] ToyNames = ["Vibrator", "Butt plug", "Penis ring", "Nipple clamps"];
    public static readonly string[] PatternNames = ["Steady", "Pulse", "Wave", "Escalate", "Tease", "Heartbeat"];
    public static readonly string[] SpotNames = ["Pussy", "Anus"];
    public static readonly string[][] OffsetNames =
    [
        ["Left / right", "Up / down", "Deeper"], ["Left / right", "Up / down", "Deeper"],
        ["Left / right", "Up / down", "Along the shaft"], ["Wider", "Up / down", "Out"],
    ];

    /// An ask waits this long for its answer; someone gone is waited for this long; ended by the wearer, a remote is
    /// refused for this long, and after a refusal for this long.
    public const double AskSeconds = 40, GraceSeconds = 6, EndHoldSeconds = 8, DenySeconds = 20;

    /// How strong a pattern is now (0 to 1), <paramref name="t"/> seconds along it.
    public static float At(int pattern, double t)
    {
        t = Math.Max(t, 0);
        switch (pattern)
        {
            case 1: return t % 1.0 < 0.5 ? 1f : 0.15f;
            case 2: return 0.55f + 0.45f * MathF.Sin((float)(t * 2 * Math.PI / 3.0));
            case 3:
            {
                var p = t % 10.0;
                return p < 8.5 ? 0.2f + 0.8f * (float)(p / 8.5) : 1f;
            }
            case 4:
            {
                var p = t % 6.0;
                return p < 0.3 || p is >= 0.6 and < 0.9 ? 0.9f : p is >= 1.2 and < 2.2 ? 1f : 0f;
            }
            case 5:
            {
                var p = t % 1.1;
                return p < 0.12 ? 1f : p is >= 0.24 and < 0.36 ? 0.8f : 0.1f;
            }
            default: return 1f;
        }
    }

    /// One toy under one remote now: the button held is full; otherwise its level times the pattern, each toy a little
    /// behind the one before.
    public static float Felt(RemoteSource source, int toy, double t) =>
        source.Burst ? 1f : Math.Clamp(source.Levels[toy], 0f, 1f) * At(source.Pattern, t * Math.Clamp(source.Speed, 0.25f, 3f) + toy * 0.21);

    public static float[] DefaultSizes => [1f, 1f, 1f, 1f];

    /// A player's toys as they are before anything is set: the vibrator on, the rest off.
    public static List<WornToy> Defaults() => [new WornToy { On = true }, new WornToy(), new WornToy(), new WornToy()];
}

/// <summary>A remote on someone's toys: its pattern, speed, each toy's level and the button.</summary>
public sealed class RemoteSource
{
    public int Pattern;
    public float Speed = 1f;
    public readonly float[] Levels = new float[RemotePatterns.Count];
    public bool Burst;

    public bool Active => Burst || Array.Exists(Levels, l => l > 0.005f);

    /// Pattern, speed, the four levels and the button, as a pairing event's arguments.
    public string[] Write()
    {
        var args = new string[3 + RemotePatterns.Count];
        args[0] = Pattern.ToString(CultureInfo.InvariantCulture);
        args[1] = Speed.ToString("0.##", CultureInfo.InvariantCulture);
        for (var i = 0; i < RemotePatterns.Count; i++) args[2 + i] = Math.Clamp(Levels[i], 0f, 1f).ToString("0.##", CultureInfo.InvariantCulture);
        args[^1] = Burst ? "1" : "0";
        return args;
    }

    /// The same read back, from <paramref name="from"/> on; anything out of range is brought into it.
    public static RemoteSource? Read(string[] args, int from)
    {
        if (args.Length < from + 3 + RemotePatterns.Count) return null;
        var source = new RemoteSource();
        if (!int.TryParse(args[from], NumberStyles.Integer, CultureInfo.InvariantCulture, out source.Pattern)) return null;
        if (!Number(args[from + 1], out source.Speed)) return null;
        source.Pattern = Math.Clamp(source.Pattern, 0, RemotePatterns.PatternNames.Length - 1);
        source.Speed = Math.Clamp(source.Speed, 0.25f, 3f);
        for (var i = 0; i < RemotePatterns.Count; i++)
        {
            if (!Number(args[from + 2 + i], out var level)) return null;
            source.Levels[i] = Math.Clamp(level, 0f, 1f);
        }
        source.Burst = args[from + 2 + RemotePatterns.Count] == "1";
        return source;
    }

    internal static bool Number(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
}

/// <summary>Everything about a player's toys that both screens need: each toy (null: not worn), how hard the body
/// trembles with them (0 to 3), whether a hand may go to the strongest, their colour.</summary>
public sealed record WornSet(WornToy?[] Toys, float Shake, bool Hands, Vector3 Colour)
{
    public bool Any => Array.Exists(Toys, t => t != null);

    /// `shake,hands,rrggbb` then `:kind,spot,size,depth,x,y,z` for each toy worn.
    public string Write()
    {
        static string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        static int B(float v) => (int)MathF.Round(Math.Clamp(v, 0f, 1f) * 255f);
        var text = $"{N(Shake)},{(Hands ? 1 : 0)},{B(Colour.X):x2}{B(Colour.Y):x2}{B(Colour.Z):x2}";
        for (var i = 0; i < Toys.Length; i++)
            if (Toys[i] is { } t)
                text += $":{i},{t.Spot},{N(t.Size)},{N(t.Depth)},{N(t.OffsetX)},{N(t.OffsetY)},{N(t.OffsetZ)}";
        return text;
    }

    /// Read back; null when it isn't one (a build without toys sends none). Every number is brought into its range.
    public static WornSet? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var parts = text.Split(':');
        var head = parts[0].Split(',');
        if (head.Length < 3 || !RemoteSource.Number(head[0], out var shake) || head[2].Length != 6) return null;
        if (!int.TryParse(head[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return null;
        var toys = new WornToy?[RemotePatterns.Count];
        for (var p = 1; p < parts.Length; p++)
        {
            var f = parts[p].Split(',');
            if (f.Length < 7 || !int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kind) || kind < 0 || kind >= toys.Length) continue;
            if (!int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var spot)) continue;
            var n = new float[5];
            var ok = true;
            for (var k = 0; k < 5; k++) ok &= RemoteSource.Number(f[2 + k], out n[k]);
            if (!ok) continue;
            toys[kind] = new WornToy
            {
                On = true, Spot = spot == 1 ? 1 : 0, Size = Math.Clamp(n[0], 0.3f, 3f), Depth = Math.Clamp(n[1], 0f, 1f),
                OffsetX = Math.Clamp(n[2], -0.1f, 0.1f), OffsetY = Math.Clamp(n[3], -0.1f, 0.1f), OffsetZ = Math.Clamp(n[4], -0.1f, 0.1f),
            };
        }
        return new WornSet(toys, Math.Clamp(shake, 0f, 3f), head[1] == "1", new Vector3((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f));
    }
}
