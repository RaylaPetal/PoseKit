using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PoseKit.Body.Companions;

/// <summary>A look read from a character file: what it wears and its body (Glamourer's own text), its sizes (a Customize+
/// profile), its mods' manipulations (Penumbra's own text), and each game path it changes with the file to show for it.</summary>
public sealed class McdfLook
{
    public string Description = string.Empty, Glamourer = string.Empty, CustomizePlus = string.Empty, Manipulations = string.Empty;
    public readonly Dictionary<string, string> Redirects = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Reads MCDF files, the files character sync plugins save a character's look into. The file is one stream packed in
/// chunks (each: a few small numbers saying packed or not, how long unpacked, how long packed; then its bytes, LZ4 blocks).
/// Unpacked: "MCDF", a version byte, how long the description is, the description (JSON: the look, and its files by game
/// path and length), then every file's bytes one after another in the description's order.
/// A file is someone else's data: nothing in it names where anything is written (each file goes under a number, with
/// only a checked ending kept), game paths must stay inside the game's files, and sizes and counts are capped before
/// anything is unpacked.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby's Actors.cs (McdfReader; GPL-3.0, see THIRD-PARTY-NOTICES.md), limits kept.</remarks>
public static class McdfReader
{
    public const long MostBytes = 4L << 30;
    public const int MostFiles = 20000, MostDescription = 64 << 20, MostChunk = 64 << 20;

    /// The file's look, its files unpacked into <paramref name="folder"/>. Throws <see cref="InvalidDataException"/> with
    /// the reason in plain words when it can't be used.
    public static McdfLook Load(string path, string folder)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        var stream = new Chunks(file);
        var start = new byte[9];
        if (!stream.Fill(start, 9) || start[0] != 'M' || start[1] != 'C' || start[2] != 'D' || start[3] != 'F') throw new InvalidDataException("it isn't an MCDF file");
        if (start[4] != 1) throw new InvalidDataException($"it's a newer kind of MCDF file ({start[4]})");
        var length = BitConverter.ToInt32(start, 5);
        if (length < 2 || length > MostDescription) throw new InvalidDataException("it's damaged");
        var json = new byte[length];
        if (!stream.Fill(json, length)) throw new InvalidDataException("it's cut short");
        var look = new McdfLook();
        var files = new List<(List<string> Paths, long Length)>();
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("it's damaged");
            look.Description = Text(root, "Description");
            look.Glamourer = Text(root, "GlamourerData");
            look.Manipulations = Text(root, "ManipulationData");
            // The sizes: the profile's own text, kept as base64 in the file.
            var sizes = Text(root, "CustomizePlusData");
            if (sizes.Length > 0)
            {
                try { look.CustomizePlus = Encoding.UTF8.GetString(Convert.FromBase64String(sizes)); }
                catch (FormatException) { look.CustomizePlus = sizes.TrimStart().StartsWith('{') ? sizes : string.Empty; }
            }
            long total = 0;
            if (root.TryGetProperty("Files", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var one in list.EnumerateArray())
                {
                    if (one.ValueKind != JsonValueKind.Object || !one.TryGetProperty("Length", out var size) || !size.TryGetInt64(out var bytes) || bytes < 0)
                        throw new InvalidDataException("it's damaged");
                    // Checked before adding: a huge length would wrap the total round to below the cap.
                    if (bytes > MostBytes - total) throw new InvalidDataException("it's too big");
                    total += bytes;
                    files.Add((Paths(one), bytes));
                    if (files.Count > MostFiles) throw new InvalidDataException("it holds too many files");
                }
            if (root.TryGetProperty("FileSwaps", out var swaps) && swaps.ValueKind == JsonValueKind.Array)
                foreach (var one in swaps.EnumerateArray())
                {
                    if (one.ValueKind != JsonValueKind.Object) continue;
                    var to = Text(one, "FileSwapPath");
                    if (!GamePath(to)) continue;
                    foreach (var from in Paths(one)) look.Redirects[from] = to;
                }
        }
        catch (JsonException)
        {
            throw new InvalidDataException("it's damaged");
        }
        Directory.CreateDirectory(folder);
        var buffer = new byte[1 << 16];
        for (var i = 0; i < files.Count; i++)
        {
            var (paths, left) = files[i];
            // Kept under a number of its own, never a name from the file, but with what kind of file it is: a model is
            // read off the disk by its ending.
            var target = paths.Count > 0 ? Path.Combine(folder, $"{i}{Ending(paths[0])}") : null;
            using (var output = target != null ? new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16) : null)
                while (left > 0)
                {
                    var read = stream.Read(buffer, (int)Math.Min(buffer.Length, left));
                    if (read <= 0) throw new InvalidDataException("it's cut short");
                    output?.Write(buffer, 0, read);
                    left -= read;
                }
            if (target != null)
                foreach (var gamePath in paths) look.Redirects[gamePath] = target;
        }
        return look;
    }

    /// What kind of file a game path is (".mdl", ".tex"); nothing sensible: ".tmp". Never a program or a script.
    public static string Ending(string gamePath)
    {
        var ending = Path.GetExtension(gamePath).ToLowerInvariant();
        if (ending.Length is < 3 or > 6) return ".tmp";
        for (var i = 1; i < ending.Length; i++)
            if (!char.IsAsciiLetterOrDigit(ending[i])) return ".tmp";
        return ending is ".exe" or ".dll" or ".bat" or ".cmd" or ".com" or ".scr" or ".ps1" or ".vbs" or ".js" or ".msi" or ".lnk" or ".jar" or ".sh" ? ".tmp" : ending;
    }

    private static string Text(JsonElement at, string name) =>
        at.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static List<string> Paths(JsonElement at)
    {
        var paths = new List<string>();
        if (at.TryGetProperty("GamePaths", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var one in list.EnumerateArray())
                if (one.ValueKind == JsonValueKind.String && one.GetString() is { } path && GamePath(path)) paths.Add(path);
        return paths;
    }

    /// A path inside the game's own files: folders by "/", nothing leading out of them, no drive.
    public static bool GamePath(string path) =>
        path.Length is > 2 and <= 260 && path.Contains('/') && !path.StartsWith('/') && !path.Contains("..", StringComparison.Ordinal) && !path.Contains(':') &&
        !path.Contains('\\');

    /// A look's folder deleted; only one of ours: "look_..." right under <paramref name="parent"/>.
    public static void DeleteFolder(string parent, string folder)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || !Path.GetFileName(folder).StartsWith("look_", StringComparison.Ordinal)) return;
            if (!string.Equals(Path.GetFullPath(Path.GetDirectoryName(folder) ?? ""), Path.GetFullPath(parent), StringComparison.OrdinalIgnoreCase)) return;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch (Exception)
        {
            // In use or gone already: swept on the next load.
        }
    }

    /// The packed stream, read back chunk by chunk.
    private sealed class Chunks(Stream raw)
    {
        private byte[] chunk = [], packed = [];
        private int length, offset;

        public bool Fill(byte[] into, int count)
        {
            var done = 0;
            while (done < count)
            {
                var read = Read(into, count - done, done);
                if (read <= 0) return false;
                done += read;
            }
            return true;
        }

        public int Read(byte[] into, int count, int at = 0)
        {
            if (offset >= length && !Next()) return 0;
            var take = Math.Min(count, length - offset);
            Buffer.BlockCopy(chunk, offset, into, at, take);
            offset += take;
            return take;
        }

        private bool Next()
        {
            // The end.
            if (!Number(out var flags)) return false;
            if (flags >> 2 != 0) throw new InvalidDataException("it isn't an MCDF file");
            if (!Number(out var original) || original == 0 || original > MostChunk) throw new InvalidDataException("it's damaged");
            var isPacked = (flags & 1) != 0;
            var packedLength = original;
            if (isPacked && (!Number(out packedLength) || packedLength == 0 || packedLength > original)) throw new InvalidDataException("it's damaged");
            if (chunk.Length < (int)original) chunk = new byte[(int)original];
            if (!isPacked) Exactly(chunk, (int)original);
            else
            {
                if (packed.Length < (int)packedLength) packed = new byte[(int)packedLength];
                Exactly(packed, (int)packedLength);
                Unpack(packed, (int)packedLength, chunk, (int)original);
            }
            length = (int)original;
            offset = 0;
            return true;
        }

        private void Exactly(byte[] into, int count)
        {
            var done = 0;
            while (done < count)
            {
                var read = raw.Read(into, done, count - done);
                if (read <= 0) throw new InvalidDataException("it's cut short");
                done += read;
            }
        }

        // A number: seven bits a byte, lowest first, the top bit saying more follow.
        private bool Number(out ulong value)
        {
            value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                var b = raw.ReadByte();
                if (b < 0)
                {
                    if (shift == 0) return false;
                    throw new InvalidDataException("it's cut short");
                }
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
            }
            throw new InvalidDataException("it's damaged");
        }

        /// One LZ4 block: runs of bytes as they are, and copies of what came before (how far back, how long).
        private static void Unpack(byte[] from, int fromLength, byte[] to, int toLength)
        {
            int s = 0, d = 0;
            try
            {
                while (s < fromLength)
                {
                    int token = from[s++];
                    var plain = token >> 4;
                    if (plain == 15)
                    {
                        int more;
                        do
                        {
                            more = from[s++];
                            plain += more;
                        } while (more == 255);
                    }
                    if (plain > 0)
                    {
                        if (plain < 0 || s + plain > fromLength || d + plain > toLength) throw new InvalidDataException("it's damaged");
                        Buffer.BlockCopy(from, s, to, d, plain);
                        s += plain;
                        d += plain;
                    }
                    // The last run: nothing copied after it.
                    if (s >= fromLength) break;
                    var back = from[s] | (from[s + 1] << 8);
                    s += 2;
                    var copy = token & 15;
                    if (copy == 15)
                    {
                        int more;
                        do
                        {
                            more = from[s++];
                            copy += more;
                        } while (more == 255);
                    }
                    copy += 4;
                    if (back == 0 || back > d || copy < 0 || d + copy > toLength) throw new InvalidDataException("it's damaged");
                    var m = d - back;
                    for (var i = 0; i < copy; i++) to[d++] = to[m++];
                }
            }
            catch (IndexOutOfRangeException)
            {
                throw new InvalidDataException("it's damaged");
            }
            if (d != toLength) throw new InvalidDataException("it's damaged");
        }
    }
}
