using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace PoseKit.Body;

/// <summary>
/// The look of cum and other fluids on a stand-in, written in code: a material on the game's character shader whose
/// colour table carries the colour, the wet shine and the glow, and the three small textures it reads (how see-through,
/// a flat mask, a cloudy map between the table's two rows). A colour is a file: each look gets its own material under a
/// new file name (the game keeps what it has loaded by name), put on through the stand-in's Penumbra collection.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): LeashSkins.cs (BuildSkinMaterial's
/// see-through case, WriteCumId, WriteDripNormal), numbers unchanged. The mask is PoseKit's own flat one, S&amp;G's being
/// a file of its leash.</remarks>
public static class FluidMaterial
{
    /// How a fluid is made to look (PoseKit's own; S&amp;G has one recipe for all, which made squirt and milk read as
    /// pastel confetti): how much it glows by itself, how rough its shine, how solid (0..255), and how much darker its
    /// thin patches are.
    public sealed record Kind(string Name, float Glow, float Rough, byte Alpha, float Thin)
    {
        /// Thick and glossy, a little see-through.
        public static readonly Kind Cum = new("cum", 0.06f, 0.10f, 200, 0.8f);
        /// Clear water: all but see-through, a sharp shine, hardly any colour of its own.
        public static readonly Kind Squirt = new("squirt", 0.015f, 0.03f, 105, 0.9f);
        /// Thin white: solid enough to show as fine streams, a soft shine.
        public static readonly Kind Milk = new("milk", 0.05f, 0.22f, 225, 0.85f);
        /// A worn toy: all but solid, smooth, no glow of its own. It has to be a see-through material like the rest: an
        /// ordinary one on a stand-in wasn't drawn at all.
        public static readonly Kind Toy = new("toy", 0.004f, 0.18f, 235, 1f);
        public static readonly Kind[] All = [Cum, Squirt, Milk, Toy];

        public string NormalPath => $"chara/monster/m8147/obj/body/b0001/texture/v01_m8147b0001_{Name}_n.tex";
    }

    /// Where the material's textures are asked for; no game file is there, the stand-in's collection gives ours.
    public const string NormalPath = "chara/monster/m8147/obj/body/b0001/texture/v01_m8147b0001_fluid_n.tex";
    public const string MaskPath = "chara/monster/m8147/obj/body/b0001/texture/v01_m8147b0001_fluid_m.tex";
    public const string IdPath = "chara/monster/m8147/obj/body/b0001/texture/v01_m8147b0001_fluid_id.tex";

    /// A little glow of its own and how much shows (0 none, 255 solid): the same for everyone, as in S&amp;G.
    public const float Glow = 0.10f;
    public const byte Alpha = 170;

    private static readonly (uint Key, uint Value)[] Keys = [(0xF52CCF05, 0xA7D2FF60), (0xD2777173, 0xF35F5131), (0x40D1481E, 0x337C6BC4)];

    private static readonly (uint Id, float Value)[] Constants =
    [
        (0x29AC0223, 0.5f), (0xD925FF32, 0.5f), (0xB7FA33E2, 1f), (0xB5545FBB, 1f), (0x641E0F22, 1f), (0xD26FF0AE, 1f),
        (0xD62BF368, 2f), (0xD07A6A65, 0f), (0xAD94E254, 0f), (0x39551220, 0f), (0xB61D7498, 0f), (0x5351646E, 0f), (0x6421DD30, 0f),
    ];

    private static readonly (uint Id, uint Flags, byte Texture)[] Samplers = [(0x0C5EC1F1, 0x000F8355, 0), (0x8A4E82B6, 0x000F8015, 1), (0x565F8FD8, 0x000F8355, 2)];

    private static float[] Row(Vector3 diffuse, float roughness, float shine, Vector3 glow)
    {
        float[] r = [1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 1, 0.1f, 0.2f, 5, 0, 0.5f, 0, 0, 0, 0, 0, 0, 0, 0, 0.008f, 1, 0, 16, 0, 0, 16];
        r[0] = diffuse.X; r[1] = diffuse.Y; r[2] = diffuse.Z;
        r[4] = r[5] = r[6] = shine;
        r[8] = glow.X; r[9] = glow.Y; r[10] = glow.Z;
        r[16] = roughness;
        r[18] = 0f;
        return r;
    }

    /// The material for a colour as the player picked it (0..1 each, as seen: the table's is linear).
    public static byte[] Build(Vector3 colour, Kind? kind = null)
    {
        kind ??= Kind.Cum;
        var linear = new Vector3(MathF.Pow(Math.Clamp(colour.X, 0f, 1f), 2.2f), MathF.Pow(Math.Clamp(colour.Y, 0f, 1f), 2.2f), MathF.Pow(Math.Clamp(colour.Z, 0f, 1f), 2.2f));
        // Wet: very shiny, glowing in its colour. The second row is the thinner patches: darker, glowing less.
        var rough = kind.Rough;
        var glow = linear * kind.Glow * 2f;
        var thick = Row(linear, rough, 1f, glow);
        var thinner = Row(linear * kind.Thin, rough, 0.9f, glow * 0.7f);

        var strings = new MemoryStream();
        var textureOffsets = new List<ushort>();
        void Add(string s)
        {
            strings.Write(Encoding.ASCII.GetBytes(s));
            strings.WriteByte(0);
        }
        foreach (var t in new[] { kind.NormalPath, MaskPath, IdPath })
        {
            textureOffsets.Add((ushort)strings.Length);
            Add(t);
        }
        var uvOffset = (ushort)strings.Length;
        Add("map1");
        var colorSetOffset = (ushort)strings.Length;
        Add("colorSet1");
        var shaderOffset = (ushort)strings.Length;
        Add("character.shpk");
        while (strings.Length % 4 != 0) strings.WriteByte(0);

        // The colour table: 32 rows of 32 halves, then an unused dye table.
        var table = new MemoryStream();
        var w = new BinaryWriter(table);
        for (var row = 0; row < 32; row++)
            foreach (var f in row == 1 ? thinner : thick)
                w.Write((Half)f);
        w.Write(new byte[128]);
        var dataSet = table.ToArray();

        var body = new MemoryStream();
        var b = new BinaryWriter(body);
        foreach (var o in textureOffsets) { b.Write(o); b.Write((ushort)0); }
        b.Write(uvOffset); b.Write((ushort)0);
        b.Write(colorSetOffset); b.Write((ushort)0);
        b.Write(strings.ToArray());
        byte[] additional = [0x3C, 0x05, 0x00, 0x00];
        b.Write(additional);
        b.Write(dataSet);
        b.Write((ushort)(Constants.Length * 4)); b.Write((ushort)Keys.Length); b.Write((ushort)Constants.Length);
        // 0x10: the material's transparency on.
        b.Write((ushort)Samplers.Length); b.Write((ushort)(13 | 0x10)); b.Write((ushort)0);
        foreach (var (key, value) in Keys) { b.Write(key); b.Write(value); }
        for (var i = 0; i < Constants.Length; i++) { b.Write(Constants[i].Id); b.Write((ushort)(i * 4)); b.Write((ushort)4); }
        foreach (var (id, flags, texture) in Samplers) { b.Write(id); b.Write(flags); b.Write(texture); b.Write((byte)0); b.Write((byte)0); b.Write((byte)0); }
        // See-through: no alpha cut-off.
        foreach (var (id, value) in Constants) b.Write(id == 0x29AC0223 ? 0f : value);
        var bodyBytes = body.ToArray();

        var file = new MemoryStream();
        var h = new BinaryWriter(file);
        h.Write(0x01030000u);
        h.Write((ushort)(16 + bodyBytes.Length));
        h.Write((ushort)dataSet.Length);
        h.Write((ushort)strings.Length);
        h.Write(shaderOffset);
        h.Write((byte)3); h.Write((byte)1); h.Write((byte)1); h.Write((byte)additional.Length);
        h.Write(bodyBytes);
        return file.ToArray();
    }

    /// A small uncompressed texture (B8G8R8A8, one mip): its header, then the pixels from <paramref name="pixel"/>.
    private static byte[] Texture(int size, Func<int, int, (byte B, byte G, byte R, byte A)> pixel)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write(0x00800000u);
        w.Write(0x1450u);
        w.Write((ushort)size); w.Write((ushort)size); w.Write((ushort)1);
        w.Write((byte)1); w.Write((byte)1);
        w.Write(0u); w.Write(0u); w.Write(0u);
        w.Write(80u);
        for (var i = 1; i < 13; i++) w.Write(0u);
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var (blue, green, red, alpha) = pixel(x, y);
                w.Write(blue); w.Write(green); w.Write(red); w.Write(alpha);
            }
        return stream.ToArray();
    }

    /// The normal map: flat, how solid in both the blue and the alpha, whichever the shader reads it from.
    public static byte[] NormalTexture(byte alpha) => Texture(8, (_, _) => (alpha, 128, 128, alpha));

    /// The mask: flat white, so nothing of the table's row is taken away.
    public static byte[] MaskTexture() => Texture(8, (_, _) => (255, 255, 255, 255));

    /// The colour map: all of it the table's first pair, cloudy between its two rows in soft blotches that tile.
    public static byte[] IdTexture()
    {
        const int size = 64;
        var random = new Random(7);
        var waves = new List<(int Kx, int Ky, double Phase, double Weight)>();
        foreach (var (k, weight) in new[] { (1, 1.0), (2, 0.7), (3, 0.4) })
            for (var n = 0; n < 3; n++)
                waves.Add((random.Next(-k, k + 1), random.Next(-k, k + 1) | 1, random.NextDouble() * Math.PI * 2, weight));
        var total = waves.Sum(x => x.Weight);
        return Texture(size, (x, y) =>
        {
            var v = 0.0;
            foreach (var (kx, ky, phase, weight) in waves) v += weight * Math.Sin(2 * Math.PI * (kx * x + ky * y) / size + phase);
            v = 0.5 + 0.5 * v / total * 1.8;
            var cloud = Math.Clamp((v - 0.3) / 0.5, 0, 1);
            cloud = cloud * cloud * (3 - 2 * cloud) * 0.75;
            return (0, (byte)Math.Round(cloud * 255), 0, 255);
        });
    }
}
