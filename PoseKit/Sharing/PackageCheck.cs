namespace PoseKit.Sharing;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

/// <summary>
/// Looks inside a received package before Penumbra gets it, since the checksum only proves it is what the partner sent,
/// not that it is harmless. It must be a zip with meta.json at its root, every path must stay inside the mod (no
/// absolute paths, drive letters or ".." segments), it may hold no programs or scripts, and it is fully unpacked into
/// nothing to count the real size, so a zip bomb or a lying header is caught here rather than in Penumbra's import.
/// The packer leaves the same file types out, so a package PoseKit made always passes.
/// </summary>
public static class PackageCheck
{
    /// A mod with every texture uncompressed stays well below this; a bomb passes it quickly.
    public const long MaxUnpackedBytes = 4L * 1024 * 1024 * 1024;

    public const int MaxEntries = 20_000;

    /// Programs, scripts and shortcuts: Penumbra never uses them, and a player might open one from the mod folder.
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".pif", ".cpl", ".sys", ".drv", ".ocx", ".msi", ".msp", ".msix", ".appx",
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".reg",
        ".lnk", ".url", ".scf", ".inf", ".jar", ".py", ".pyw", ".sh", ".application", ".appref-ms", ".gadget",
        ".msc", ".chm", ".iso", ".img", ".vhd", ".vhdx",
    };

    /// Whether the packer should leave this file out (and the receiver refuse it).
    public static bool IsBlocked(string path) => Blocked.Contains(Path.GetExtension(path));

    /// Null when the package is fine; otherwise why it was refused, for the player.
    public static string? Problem(string path, CancellationToken ct)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count > MaxEntries) return "it holds too many files";
            var hasMeta = false;
            long total = 0;
            var buffer = new byte[1 << 16];
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = entry.FullName;
                if (!IsSafePath(name)) return $"it holds a file with an unsafe path ({Short(name)})";
                if (name.EndsWith('/')) continue;
                if (IsBlocked(name)) return $"it holds a program or script ({Short(name)}), which mods never need";
                if (name.Equals("meta.json", StringComparison.OrdinalIgnoreCase)) hasMeta = true;

                using var data = entry.Open();
                int read;
                while ((read = data.Read(buffer)) > 0)
                {
                    total += read;
                    if (total > MaxUnpackedBytes) return $"it unpacks to more than {MaxUnpackedBytes >> 30} GB";
                }
            }
            return hasMeta ? null : "it isn't a Penumbra mod (no meta.json)";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Plugin.Log.Warning($"[PoseKit] Received package {path} failed its check: {ex.Message}");
            return "it isn't a valid mod package";
        }
    }

    /// A relative '/'-separated path whose segments are plain names. Names with dots inside ("Fred-again..scd") are fine.
    private static bool IsSafePath(string name)
    {
        if (name.Length == 0 || name.Length > 400 || name.StartsWith('/') || name.Contains('\\') || name.Contains(':')) return false;
        if (name.Any(c => c < 0x20)) return false;
        var segments = name.TrimEnd('/').Split('/');
        return segments.All(s => s.Length > 0 && s != "." && s != "..");
    }

    private static string Short(string name) => name.Length <= 60 ? name : "…" + name[^59..];
}
