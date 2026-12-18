using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace PoseKit.Body.Reading;

/// <summary>
/// The game's race reshaping (chara/xls/boneDeformer/human.pbd): many models are made for one race (a body mod for
/// Midlander women, say) and reshaped per bone while drawing to fit another race's skeleton. Read like Penumbra does:
/// the skeleton race's matrices, then each parent race's, up to the model's race.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed class RaceDeformer
{
    /// <summary>A 3x4 transform, rows: x' = XRow . (v, 1).</summary>
    public readonly struct Affine
    {
        public readonly Vector4 X, Y, Z;
        public Affine(Vector4 x, Vector4 y, Vector4 z) { X = x; Y = y; Z = z; }
        public static readonly Affine Identity = new(Vector4.UnitX, Vector4.UnitY, Vector4.UnitZ);
        public Vector3 Apply(Vector3 v)
        {
            var p = new Vector4(v, 1);
            return new Vector3(Vector4.Dot(X, p), Vector4.Dot(Y, p), Vector4.Dot(Z, p));
        }
        /// <summary>a * b: b first, then a.</summary>
        public static Affine operator *(Affine a, Affine b)
        {
            Vector4 Row(Vector4 r) => new(
                r.X * b.X.X + r.Y * b.Y.X + r.Z * b.Z.X,
                r.X * b.X.Y + r.Y * b.Y.Y + r.Z * b.Z.Y,
                r.X * b.X.Z + r.Y * b.Y.Z + r.Z * b.Z.Z,
                r.X * b.X.W + r.Y * b.Y.W + r.Z * b.Z.W + r.W);
            return new Affine(Row(a.X), Row(a.Y), Row(a.Z));
        }
    }

    private readonly ushort[] races;
    private readonly short[] treeIndex;
    private readonly Dictionary<string, Affine>[] matrices;
    private readonly short[] treeParent, treeDeformer;

    public RaceDeformer(byte[] data)
    {
        using var stream = new MemoryStream(data);
        using var r = new BinaryReader(stream);
        var count = r.ReadInt32();
        races = new ushort[count];
        treeIndex = new short[count];
        matrices = new Dictionary<string, Affine>[count];
        var offsets = new int[count];
        for (var i = 0; i < count; i++)
        {
            races[i] = r.ReadUInt16();
            treeIndex[i] = r.ReadInt16();
            offsets[i] = r.ReadInt32();
            r.ReadSingle();
        }
        treeParent = new short[count];
        treeDeformer = new short[count];
        for (var i = 0; i < count; i++)
        {
            treeParent[i] = r.ReadInt16();
            r.ReadInt16(); r.ReadInt16();
            treeDeformer[i] = r.ReadInt16();
        }
        for (var i = 0; i < count; i++) matrices[i] = offsets[i] == 0 ? new() : ReadMatrices(data, offsets[i]);
    }

    private static Dictionary<string, Affine> ReadMatrices(byte[] data, int start)
    {
        var result = new Dictionary<string, Affine>();
        var at = start;
        var count = BitConverter.ToInt32(data, at); at += 4;
        var names = new string[count];
        for (var i = 0; i < count; i++)
        {
            var nameAt = start + BitConverter.ToUInt16(data, at); at += 2;
            var end = nameAt;
            while (end < data.Length && data[end] != 0) end++;
            names[i] = Encoding.ASCII.GetString(data, nameAt, end - nameAt);
        }
        if ((count & 1) != 0) at += 2;
        foreach (var name in names)
        {
            var f = new float[12];
            for (var k = 0; k < 12; k++) { f[k] = BitConverter.ToSingle(data, at); at += 4; }
            result[name] = new Affine(new(f[0], f[1], f[2], f[3]), new(f[4], f[5], f[6], f[7]), new(f[8], f[9], f[10], f[11]));
        }
        return result;
    }

    private int IndexOf(ushort race) => Array.IndexOf(races, race);

    private int Parent(int deformer)
    {
        var tree = treeIndex[deformer];
        if (tree < 0 || tree >= treeParent.Length) return -1;
        var parentTree = treeParent[tree];
        if (parentTree < 0 || parentTree >= treeDeformer.Length) return -1;
        return treeDeformer[parentTree];
    }

    /// <summary>Per bone: what takes a model made for <paramref name="modelRace"/> onto a <paramref name="skeletonRace"/>
    /// skeleton. Null: nothing to do (same race, or unknown).</summary>
    public Dictionary<string, Affine>? For(ushort skeletonRace, ushort modelRace)
    {
        if (skeletonRace == modelRace || skeletonRace == 0 || modelRace == 0) return null;
        var start = IndexOf(skeletonRace);
        if (start < 0 || IndexOf(modelRace) < 0) return null;
        var result = new Dictionary<string, Affine>(matrices[start]);
        var guard = 0;
        for (var d = Parent(start); d >= 0 && races[d] != modelRace && guard++ < 32; d = Parent(d))
            foreach (var (bone, m) in matrices[d])
                // Penumbra's Append: theirs after mine - and a bone only a later step reshapes gets that step's
                // (it used to be dropped: Viera & co, several steps from the model's race, lost their chest / hips)
                result[bone] = result.TryGetValue(bone, out var mine) ? m * mine : m;
        return result;
    }

    private static readonly Regex RaceInPath = new(@"c(\d{4})", RegexOptions.IgnoreCase);

    /// <summary>The race a model is made for, from its file name (c0201... = Midlander woman); 0 if it doesn't say.</summary>
    public static ushort RaceOf(string file)
    {
        // a game-style name (c0201e0279_dwn.mdl: race, type letter, id), or a race folder (chara/human/c0201/...) -
        // not just any "c" and four digits (a hashed file name could have that by chance)
        var name = RaceInName.Match(Path.GetFileName(file));
        if (name.Success && ushort.TryParse(name.Groups[1].Value, out var race)) return race;
        var folder = RaceFolder.Match(file.Replace('\\', '/'));
        return folder.Success && ushort.TryParse(folder.Groups[1].Value, out race) ? race : (ushort)0;
    }

    private static readonly Regex RaceInName = new(@"^c(\d{4})[a-z]\d{4}", RegexOptions.IgnoreCase);
    private static readonly Regex RaceFolder = new(@"/c(\d{4})/", RegexOptions.IgnoreCase);

    /// <summary>The race code of a character's skeleton (0101 Midlander man ... 1801 Viera woman).</summary>
    public static ushort RaceCode(byte race, byte sex, byte tribe)
    {
        var male = race switch
        {
            1 => tribe == 2 ? 3 : 1,   // Hyur: Midlander / Highlander
            2 => 5,
            3 => 11,
            4 => 7,
            5 => 9,
            6 => 13,
            7 => 15,
            8 => 17,
            _ => 0,
        };
        if (male == 0) return 0;
        return (ushort)((male + (sex == 1 ? 1 : 0)) * 100 + 1);
    }
}
