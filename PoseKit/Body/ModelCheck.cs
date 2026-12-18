using System;
using System.IO;

namespace PoseKit.Body;

/// <summary>
/// Reads a v6 `.mdl` back far enough to check its layout: every block where the file header says, every index inside its
/// mesh and every blend index inside its bone table. Dalamud's Lumina can't read v6 models, hence this.
/// </summary>
public static class ModelCheck
{
    /// "ok: …" with the counts, or "bad: …" saying what doesn't fit.
    public static string Describe(byte[] data)
    {
        try
        {
            var r = new BinaryReader(new MemoryStream(data));
            var version = r.ReadUInt32();
            var stackSize = r.ReadUInt32();
            var runtimeSize = r.ReadUInt32();
            var declarations = r.ReadUInt16();
            r.ReadUInt16();
            var vertexOffset = r.ReadUInt32();
            r.BaseStream.Position = 0x1C;
            var indexOffset = r.ReadUInt32();
            r.BaseStream.Position = 0x28;
            var vertexSize = r.ReadUInt32();
            r.BaseStream.Position = 0x34;
            var indexSize = r.ReadUInt32();
            if (version != 0x01000006) return $"bad: version {version:X}";
            if (stackSize != declarations * 136u) return "bad: stack size";
            if (0x44 + stackSize + runtimeSize != vertexOffset) return "bad: vertex data isn't after the header blocks";
            if (indexOffset != vertexOffset + vertexSize || indexOffset + indexSize > data.Length) return "bad: data sizes";

            r.BaseStream.Position = 0x44 + stackSize;
            r.ReadUInt32();
            var stringSize = r.ReadUInt32();
            r.BaseStream.Position += stringSize;
            r.ReadSingle();
            var meshCount = r.ReadUInt16();
            var attributeCount = r.ReadUInt16();
            var submeshCount = r.ReadUInt16();
            var materialCount = r.ReadUInt16();
            var boneCount = r.ReadUInt16();
            var boneTableCount = r.ReadUInt16();
            var shapeCount = r.ReadUInt16();
            var shapeMeshCount = r.ReadUInt16();
            var shapeValueCount = r.ReadUInt16();
            r.ReadByte();
            r.ReadByte();
            var elementIds = r.ReadUInt16();
            var terrainShadowMeshes = r.ReadByte();
            var flags2 = r.ReadByte();
            r.BaseStream.Position += 8 + 2;
            var terrainShadowSubmeshes = r.ReadUInt16();
            r.BaseStream.Position += 4 + 2 + 4 + 6;
            if (meshCount != declarations) return "bad: a declaration per mesh";

            r.BaseStream.Position += elementIds * 32;
            r.ReadUInt16();
            var lod0Meshes = r.ReadUInt16();
            r.BaseStream.Position += 3 * 60 - 4;
            if ((flags2 & 0x10) != 0) r.BaseStream.Position += 3 * 40;
            var meshes = new (ushort Vertices, uint Indices, ushort BoneTable, uint Start, uint Stream0, byte Stride0)[meshCount];
            for (var m = 0; m < meshCount; m++)
            {
                var vertices = r.ReadUInt16();
                r.ReadUInt16();
                var indices = r.ReadUInt32();
                r.ReadUInt16();
                r.ReadUInt16();
                r.ReadUInt16();
                var table = r.ReadUInt16();
                var start = r.ReadUInt32();
                var stream0 = r.ReadUInt32();
                r.ReadUInt32();
                r.ReadUInt32();
                var stride0 = r.ReadByte();
                r.BaseStream.Position += 3;
                meshes[m] = (vertices, indices, table, start, stream0, stride0);
            }
            r.BaseStream.Position += attributeCount * 4 + terrainShadowMeshes * 20 + submeshCount * 16 + terrainShadowSubmeshes * 12;
            r.BaseStream.Position += materialCount * 4 + boneCount * 4;

            var tablesAt = r.BaseStream.Position;
            var tables = new (ushort Offset, ushort Count)[boneTableCount];
            var end = tablesAt + boneTableCount * 4;
            for (var t = 0; t < boneTableCount; t++)
            {
                tables[t] = (r.ReadUInt16(), r.ReadUInt16());
                end = Math.Max(end, tablesAt + t * 4 + tables[t].Offset * 4 + ((tables[t].Count * 2 + 3) & ~3));
            }
            r.BaseStream.Position = end;
            r.BaseStream.Position += shapeCount * 16 + shapeMeshCount * 12 + shapeValueCount * 4;
            var boneMap = r.ReadUInt32();
            r.BaseStream.Position += boneMap;
            var pad = r.ReadByte();
            r.BaseStream.Position += pad + 4 * 32 + boneCount * 32;
            if (r.BaseStream.Position != vertexOffset) return $"bad: header blocks end at {r.BaseStream.Position}, not {vertexOffset}";

            var totalVertices = 0;
            // Only the first LOD's meshes: the index data checked is the first LOD's.
            for (var m = 0; m < Math.Min(lod0Meshes, meshCount); m++)
            {
                var mesh = meshes[m];
                totalVertices += mesh.Vertices;
                if (mesh.BoneTable >= boneTableCount) return $"bad: mesh {m}'s bone table";
                for (var i = 0; i < mesh.Indices; i++)
                {
                    var at = indexOffset + (mesh.Start + i) * 2;
                    if (BitConverter.ToUInt16(data, (int)at) >= mesh.Vertices) return $"bad: mesh {m} index {i} past its vertices";
                }
                for (var v = 0; v < mesh.Vertices; v++)
                {
                    var bone = data[vertexOffset + mesh.Stream0 + v * mesh.Stride0 + 16];
                    if (bone >= tables[mesh.BoneTable].Count) return $"bad: mesh {m} vertex {v} past its bone table";
                }
            }
            return $"ok: {meshCount} meshes, {totalVertices} vertices, {boneCount} bones, {data.Length} bytes";
        }
        catch (Exception ex)
        {
            return $"bad: {ex.Message}";
        }
    }
}
