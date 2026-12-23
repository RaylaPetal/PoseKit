using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace PoseKit.Body.Reading;

/// <summary>
/// A small .mdl reader: just the highest-detail meshes' vertex positions, their skin weights and the bone names they
/// use. Reads both the old (v5) and the Dawntrail (v6) layouts, which the game data library can't always read.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md).</remarks>
public sealed class MdlReader
{
    public sealed class MeshData
    {
        public string[] Bones = Array.Empty<string>();          // a vertex's bone index points into these
        public string Material = string.Empty;                   // its material's name (hair meshes say so)
        public int Total;                                        // (how many vertices it has - Vertices: only those drawn, when told what's shown)
        public List<(Vector3 Position, Vector3 Normal, byte[] Indices, float[] Weights)> Vertices = new();
        public List<int>? Triangles;                             // (asked for: its triangles, indexed into the kept Vertices; -1 a vertex not kept)
        public List<uint> Parts = new();                         // (each kept vertex's piece: its submesh's attributes - when told what's shown)
        public bool Hidden;                                      // (told what's shown: none of its pieces are - Vertices still has them all)
        public List<uint> Pieces = new();                        // (every submesh's attributes, shown or not)
    }

    public readonly List<MeshData> Meshes = new();
    public string[] AllBones = Array.Empty<string>();
    public string[] Attributes = Array.Empty<string>();        // (the model's attribute names: bit i of a piece's attributes is Attributes[i])
    public uint Version;

    private struct Element { public byte Stream, Offset, Type, Usage, UsageIndex; }

    /// <param name="shown">The model's attributes and shape keys switched on as it's drawn: then only the vertices the
    /// shown parts are drawn with are kept - a part hidden (an attribute off) left out, a shape key on (a flat chest made of
    /// the big one, say) as that shape. Without it: every vertex.</param>
    public static MdlReader Read(byte[] data, bool rigidToo = false, (uint Attributes, uint Shapes)? shown = null,
        Predicate<string>? keepTriangles = null)
    {
        var result = new MdlReader();
        using var stream = new MemoryStream(data);
        using var r = new BinaryReader(stream);

        // --- file header
        result.Version = r.ReadUInt32();
        r.ReadUInt32(); r.ReadUInt32();                        // stack size, runtime size
        var declarationCount = r.ReadUInt16();
        r.ReadUInt16();                                        // material count
        var vertexOffset = new[] { r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32() };
        var indexOffset = new[] { r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32() };
        stream.Position += 12 + 12;                            // vertex buffer sizes, index buffer sizes
        r.ReadByte(); r.ReadByte(); r.ReadByte(); r.ReadByte(); // lod count, streaming, edge geometry, padding

        // --- vertex declarations (one per mesh, 17 elements of 8 bytes)
        var declarations = new List<Element[]>();
        for (var d = 0; d < declarationCount; d++)
        {
            var elements = new List<Element>();
            var done = false;
            for (var e = 0; e < 17; e++)
            {
                var el = new Element { Stream = r.ReadByte(), Offset = r.ReadByte(), Type = r.ReadByte(), Usage = r.ReadByte(), UsageIndex = r.ReadByte() };
                stream.Position += 3;
                if (el.Stream == 255) done = true;
                if (!done) elements.Add(el);
            }
            declarations.Add(elements.ToArray());
        }

        // --- strings
        r.ReadUInt32();                                        // string count
        var stringSize = r.ReadUInt32();
        var strings = r.ReadBytes((int)stringSize);

        // --- model header (56 bytes)
        r.ReadSingle();                                        // radius
        var meshCount = r.ReadUInt16();
        var attributeCount = r.ReadUInt16();
        var submeshCount = r.ReadUInt16();
        var materialCount = r.ReadUInt16();
        var boneCount = r.ReadUInt16();
        var boneTableCount = r.ReadUInt16();
        var shapeCount = r.ReadUInt16();
        var shapeMeshCount = r.ReadUInt16();
        var shapeValueCount = r.ReadUInt16();
        r.ReadByte();                                          // lod count
        r.ReadByte();                                          // flags 1
        var elementIdCount = r.ReadUInt16();
        var terrainShadowMeshCount = r.ReadByte();
        var flags2 = r.ReadByte();
        r.ReadSingle(); r.ReadSingle();                        // clip distances
        r.ReadUInt16();
        var terrainShadowSubmeshCount = r.ReadUInt16();
        stream.Position += 4 + 6 + 6;                          // flags 3 .. padding

        stream.Position += elementIdCount * 32L;

        // --- lods (always 3, 60 bytes each)
        var lodMeshIndex = new ushort[3];
        var lodMeshCount = new ushort[3];
        for (var l = 0; l < 3; l++)
        {
            lodMeshIndex[l] = r.ReadUInt16();
            lodMeshCount[l] = r.ReadUInt16();
            stream.Position += 56;
        }
        if ((flags2 & 0x10) != 0) stream.Position += 3 * 40L;  // extra lods

        // --- meshes (36 bytes)
        var meshes = new List<(ushort VertexCount, ushort BoneTable, uint[] BufferOffset, byte[] Stride, ushort Material, uint IndexCount, ushort SubmeshIndex, ushort SubmeshCount, uint StartIndex)>();
        for (var m = 0; m < meshCount; m++)
        {
            var vertexCount = r.ReadUInt16();
            r.ReadUInt16();
            var indexCount = r.ReadUInt32();
            var materialIndex = r.ReadUInt16();
            var submeshIndex = r.ReadUInt16();
            var submeshCountOf = r.ReadUInt16();
            var boneTable = r.ReadUInt16();
            var startIndex = r.ReadUInt32();
            var offsets = new[] { r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32() };
            var stride = new[] { r.ReadByte(), r.ReadByte(), r.ReadByte() };
            r.ReadByte();                                      // stream count
            meshes.Add((vertexCount, boneTable, offsets, stride, materialIndex, indexCount, submeshIndex, submeshCountOf, startIndex));
        }

        result.Attributes = new string[attributeCount];
        for (var a = 0; a < attributeCount; a++) result.Attributes[a] = ReadString(strings, r.ReadUInt32());
        stream.Position += terrainShadowMeshCount * 20L;
        var submeshes = new (uint IndexOffset, uint IndexCount, uint Attributes)[submeshCount];
        for (var s = 0; s < submeshCount; s++)
        {
            submeshes[s] = (r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32());
            r.ReadUInt16(); r.ReadUInt16();                    // bone start, bone count
        }
        stream.Position += terrainShadowSubmeshCount * 12L;
        var materialNames = new string[materialCount];
        for (var m = 0; m < materialCount; m++) materialNames[m] = ReadString(strings, r.ReadUInt32());

        // --- bone names
        var boneNames = new string[boneCount];
        for (var b = 0; b < boneCount; b++) boneNames[b] = ReadString(strings, r.ReadUInt32());
        result.AllBones = boneNames;

        // --- bone tables
        var tables = new List<ushort[]>();
        if (result.Version <= 0x01000005)
        {
            for (var t = 0; t < boneTableCount; t++)
            {
                var indices = new ushort[64];
                for (var i = 0; i < 64; i++) indices[i] = r.ReadUInt16();
                var count = r.ReadByte();
                stream.Position += 3;
                tables.Add(indices[..Math.Min((int)count, 64)]);
            }
        }
        else
        {
            // v6: (offset, count) pairs, then the indices; an offset counts 4-byte steps from its own pair
            var start = stream.Position;
            var pairs = new (ushort Offset, ushort Count)[boneTableCount];
            for (var t = 0; t < boneTableCount; t++) pairs[t] = (r.ReadUInt16(), r.ReadUInt16());
            var packed = start + boneTableCount * 4L;          // fallback: tables one after another, each padded to 4 bytes
            for (var t = 0; t < boneTableCount; t++)
            {
                var at = start + t * 4L + pairs[t].Offset * 4L;
                if (at < start + boneTableCount * 4L || at + pairs[t].Count * 2L > data.Length) at = packed;
                stream.Position = at;
                var indices = new ushort[pairs[t].Count];
                for (var i = 0; i < indices.Length; i++) indices[i] = r.ReadUInt16();
                tables.Add(indices);
                packed = at + ((pairs[t].Count * 2L + 3) & ~3L);
            }
        }

        // --- shapes: each a name and, per lod, its meshes; each shape mesh: its mesh (by where its indices start) and
        // the indices it swaps for other vertices
        var shapes = new (ushort Start, ushort Count)[shapeCount];
        for (var s = 0; s < shapeCount; s++)
        {
            r.ReadUInt32();                                    // name
            var starts = new[] { r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16() };
            var counts = new[] { r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16() };
            shapes[s] = (starts[0], counts[0]);
        }
        var shapeMeshes = new (uint MeshIndexOffset, uint ValueCount, uint ValueOffset)[shapeMeshCount];
        for (var s = 0; s < shapeMeshCount; s++) shapeMeshes[s] = (r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32());
        var shapeValues = new (ushort BaseIndex, ushort Replacing)[shapeValueCount];
        for (var s = 0; s < shapeValueCount; s++) shapeValues[s] = (r.ReadUInt16(), r.ReadUInt16());

        // --- the highest-detail meshes' vertices
        var first = lodMeshIndex[0];
        var last = Math.Min(meshCount, first + lodMeshCount[0]);
        for (var m = first; m < last; m++)
        {
            if (m >= declarations.Count) break;
            var mesh = meshes[m];
            var data0 = new MeshData { Material = mesh.Material < materialNames.Length ? materialNames[mesh.Material] : string.Empty };
            for (var s = mesh.SubmeshIndex; s < mesh.SubmeshIndex + mesh.SubmeshCount && s < submeshes.Length; s++) data0.Pieces.Add(submeshes[s].Attributes);
            if (mesh.BoneTable < tables.Count)
            {
                var table = tables[mesh.BoneTable];
                data0.Bones = new string[table.Length];
                for (var i = 0; i < table.Length; i++) data0.Bones[i] = table[i] < boneNames.Length ? boneNames[table[i]] : string.Empty;
            }
            Element? position = null, weights = null, indices = null, normal = null;
            foreach (var el in declarations[m])
            {
                if (el.Usage == 0 && position == null) position = el;
                else if (el.Usage == 1 && weights == null) weights = el;
                else if (el.Usage == 2 && indices == null) indices = el;
                else if (el.Usage == 3 && normal == null) normal = el;
            }
            if (position == null || (!rigidToo && (weights == null || indices == null))) { result.Meshes.Add(data0); continue; }
            data0.Total = mesh.VertexCount;
            uint[]? parts = null;
            int[]? remap = null;
            if (keepTriangles != null && Array.Exists(data0.Bones, keepTriangles))
            {
                data0.Triangles = new();
                remap = new int[mesh.VertexCount];
                Array.Fill(remap, -1);
            }
            var used = shown is { } on ? UsedVertices(data, indexOffset[0], mesh.StartIndex, mesh.IndexCount, mesh.VertexCount, mesh.SubmeshIndex, mesh.SubmeshCount,
                submeshes, shapes, shapeMeshes, shapeValues, on.Attributes, on.Shapes, data0.Triangles, out parts, out data0.Hidden) : null;
            if (shown == null && data0.Triangles is { } raw)
            {
                var start = indexOffset[0] + mesh.StartIndex * 2L;
                var end = start + mesh.IndexCount * 2L;
                if (end <= data.LongLength)
                    for (var at = start; at < end; at += 2) raw.Add(BitConverter.ToUInt16(data, (int)at));
            }
            for (var v = 0; v < mesh.VertexCount; v++)
            {
                if (used != null && !used[v]) continue;
                var p = ReadPosition(data, VertexAt(vertexOffset[0], mesh.BufferOffset, mesh.Stride, position.Value, v), position.Value.Type);
                // (no weights - a rigid mesh: all on its bone table's first bone)
                var wBytes = weights is { } we ? ReadBytes(data, VertexAt(vertexOffset[0], mesh.BufferOffset, mesh.Stride, we, v), we.Type) : new byte[] { 255, 0, 0, 0 };
                var iBytes = indices is { } ie ? ReadBytes(data, VertexAt(vertexOffset[0], mesh.BufferOffset, mesh.Stride, ie, v), ie.Type) : new byte[] { 0, 0, 0, 0 };
                if (p == null || wBytes == null || iBytes == null) break;
                var w = new float[wBytes.Length];
                for (var k = 0; k < w.Length; k++) w[k] = wBytes[k] / 255f;
                var n = normal is { } ne ? ReadNormal(data, VertexAt(vertexOffset[0], mesh.BufferOffset, mesh.Stride, ne, v), ne.Type) : Vector3.Zero;
                if (remap != null) remap[v] = data0.Vertices.Count;
                data0.Vertices.Add((p.Value, n, iBytes, w));
                data0.Parts.Add(parts != null && used != null ? parts[v] : 0);
            }
            if (remap != null && data0.Triangles is { } indices0)
                for (var i = 0; i < indices0.Count; i++) indices0[i] = indices0[i] >= 0 && indices0[i] < remap.Length ? remap[indices0[i]] : -1;
            result.Meshes.Add(data0);
        }
        return result;
    }

    /// <summary>The vertices the mesh is drawn with: those its shown submeshes' triangles use (a submesh shows when all of
    /// its attributes are on), with the indices each shape key that's on swaps in. Null: can't tell (all kept).</summary>
    private static bool[]? UsedVertices(byte[] data, uint lodIndexOffset, uint startIndex, uint indexCount, int vertexCount, int submeshFirst, int submeshCount,
        (uint IndexOffset, uint IndexCount, uint Attributes)[] submeshes, (ushort Start, ushort Count)[] shapes,
        (uint MeshIndexOffset, uint ValueCount, uint ValueOffset)[] shapeMeshes, (ushort BaseIndex, ushort Replacing)[] shapeValues,
        uint attributesOn, uint shapesOn, List<int>? triangles, out uint[] parts, out bool noneShown)
    {
        parts = new uint[vertexCount];   // (the piece each vertex is drawn in: the first shown submesh using it)
        noneShown = false;
        if (indexCount == 0 || vertexCount == 0) return null;
        long IndexAt(uint i) => lodIndexOffset + i * 2L;
        if (IndexAt(startIndex + indexCount) > data.Length) return null;
        // the mesh's indices, with the shapes on swapped in
        var index = new ushort[indexCount];
        for (uint i = 0; i < indexCount; i++) index[i] = BitConverter.ToUInt16(data, (int)IndexAt(startIndex + i));
        for (var s = 0; s < shapes.Length && s < 32; s++)
        {
            if ((shapesOn & (1u << s)) == 0) continue;
            for (var k = shapes[s].Start; k < shapes[s].Start + shapes[s].Count && k < shapeMeshes.Length; k++)
            {
                var shapeMesh = shapeMeshes[k];
                if (shapeMesh.MeshIndexOffset != startIndex) continue;
                for (var v = shapeMesh.ValueOffset; v < shapeMesh.ValueOffset + shapeMesh.ValueCount && v < shapeValues.Length; v++)
                {
                    var (baseIndex, replacing) = shapeValues[v];
                    if (baseIndex < indexCount && replacing < vertexCount) index[baseIndex] = replacing;
                }
            }
        }
        var used = new bool[vertexCount];
        var any = false;
        if (submeshCount <= 0)
        {
            foreach (var v in index)
            {
                triangles?.Add(v);
                if (v < vertexCount) { used[v] = true; any = true; }
            }
            return any ? used : null;
        }
        for (var s = submeshFirst; s < submeshFirst + submeshCount && s < submeshes.Length; s++)
        {
            var sub = submeshes[s];
            if ((sub.Attributes & ~attributesOn) != 0) continue;   // (one of its attributes off: hidden)
            for (var i = sub.IndexOffset; i < sub.IndexOffset + sub.IndexCount; i++)
            {
                if (i < startIndex || i - startIndex >= indexCount) continue;
                var v = index[i - startIndex];
                triangles?.Add(v);
                if (v < vertexCount) { if (!used[v]) parts[v] = sub.Attributes; used[v] = true; any = true; }
            }
        }
        noneShown = !any;
        return any ? used : null;
    }

    private static long VertexAt(uint lodOffset, uint[] bufferOffset, byte[] stride, Element el, int v) =>
        el.Stream > 2 ? -1 : lodOffset + bufferOffset[el.Stream] + (long)v * stride[el.Stream] + el.Offset;

    private static Vector3? ReadPosition(byte[] data, long at, byte type)
    {
        if (at < 0) return null;
        switch (type)
        {
            case 2:
            case 3:                                    // floats
                if (at + 12 > data.Length) return null;
                return new Vector3(BitConverter.ToSingle(data, (int)at), BitConverter.ToSingle(data, (int)at + 4), BitConverter.ToSingle(data, (int)at + 8));
            case 13:
            case 14:                                  // halves
                if (at + 6 > data.Length) return null;
                return new Vector3((float)BitConverter.ToHalf(data, (int)at), (float)BitConverter.ToHalf(data, (int)at + 2), (float)BitConverter.ToHalf(data, (int)at + 4));
            default: return null;
        }
    }

    private static Vector3 ReadNormal(byte[] data, long at, byte type)
    {
        if (at < 0) return Vector3.Zero;
        Vector3 n;
        switch (type)
        {
            case 2:
            case 3:
                if (at + 12 > data.Length) return Vector3.Zero;
                n = new Vector3(BitConverter.ToSingle(data, (int)at), BitConverter.ToSingle(data, (int)at + 4), BitConverter.ToSingle(data, (int)at + 8));
                break;
            case 13:
            case 14:
                if (at + 6 > data.Length) return Vector3.Zero;
                n = new Vector3((float)BitConverter.ToHalf(data, (int)at), (float)BitConverter.ToHalf(data, (int)at + 2), (float)BitConverter.ToHalf(data, (int)at + 4));
                break;
            case 8:                                            // bytes, 0..255 -> -1..1
                if (at + 3 > data.Length) return Vector3.Zero;
                n = new Vector3(data[at] / 127.5f - 1, data[at + 1] / 127.5f - 1, data[at + 2] / 127.5f - 1);
                break;
            default: return Vector3.Zero;
        }
        return n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : Vector3.Zero;
    }

    // weights / indices: 4 bytes (UByte4, NByte4) or 8 bytes (UShort4: Dawntrail's 8 weights / 8 bones as bytes)
    private static byte[]? ReadBytes(byte[] data, long at, byte type)
    {
        var size = type is 16 or 17 or 7 or 10 ? 8 : 4;
        if (at < 0 || at + size > data.Length) return null;
        var bytes = new byte[size];
        Array.Copy(data, at, bytes, 0, size);
        return bytes;
    }

    private static string ReadString(byte[] strings, uint offset)
    {
        if (offset >= strings.Length) return string.Empty;
        var end = (int)offset;
        while (end < strings.Length && strings[end] != 0) end++;
        return Encoding.UTF8.GetString(strings, (int)offset, end - (int)offset);   // (names in a modder's own language too - not just English letters)
    }
}
