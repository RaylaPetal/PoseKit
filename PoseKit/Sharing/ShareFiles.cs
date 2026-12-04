namespace PoseKit.Sharing;

using System;
using System.Globalization;
using System.IO;

/// Small helpers the share services have in common: their scratch folders, sizes in words, and chat lines.
public static class ShareFiles
{
    /// Empties a share scratch folder. Run on load and unload, so a crash never leaves packages behind for long.
    public static void Clear(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Plugin.Log.Debug($"[PoseKit] Couldn't clear {folder}: {ex.Message}");
        }
    }

    public static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Plugin.Log.Debug($"[PoseKit] Couldn't delete {path}: {ex.Message}");
        }
    }

    public static string Size(long bytes) =>
        bytes >= 1024 * 1024
            ? (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
            : Math.Max(1, bytes / 1024).ToString(CultureInfo.InvariantCulture) + " KB";

    /// A [PoseKit] chat line. Call on the framework thread.
    public static void Echo(string text, bool error = false)
    {
        if (error) Plugin.ChatGui.PrintError($"[PoseKit] {text}");
        else Plugin.ChatGui.Print($"[PoseKit] {text}");
    }
}
