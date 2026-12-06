namespace PoseKit.Sharing;

using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Packs a Penumbra mod folder into a .pmp (a zip of the folder: meta.json, default_mod.json, group files and the
/// files they point to), which Penumbra's InstallMod imports. The SHA-256 is computed while writing, so the file is read
/// once. Runs on a pool thread; packing a large mod takes a while.
/// </summary>
public static class ModPacker
{
    /// Larger packages aren't offered as a file (a courtesy limit: about 13 minutes on a 5 Mbps upload).
    public const long MaxBytes = 500L * 1024 * 1024;

    public sealed record Packed(string Path, long Size, byte[] Sha256);

    /// Links (symlinks, junctions) are skipped, so a linked folder can't pull files from elsewhere on this PC into the
    /// package; hidden and system files are skipped as by default.
    private static readonly EnumerationOptions Files = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    public sealed class TooLargeException(long limit) : Exception($"The packed mod is larger than {limit / 1048576} MB.");

    /// Writes <paramref name="outPath"/>. Throws TooLargeException (and deletes the partial file) once it passes
    /// MaxBytes, so a huge mod isn't packed to the end only to be refused.
    public static async Task<Packed> PackAsync(string modFolder, string outPath, CancellationToken ct)
    {
        if (!Directory.Exists(modFolder)) throw new DirectoryNotFoundException($"Mod folder not found: {modFolder}");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size;
            await using (var file = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var counting = new HashingWriteStream(file, hash, MaxBytes);
                // A forward-only stream makes ZipArchive write data descriptors instead of seeking back, so the hash
                // covers exactly the bytes on disk.
                using (var zip = new ZipArchive(counting, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var path in Directory.EnumerateFiles(modFolder, "*", Files))
                    {
                        ct.ThrowIfCancellationRequested();
                        // Penumbra's own backups of the option files; the partner's Penumbra makes its own.
                        if (path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                        // Programs and scripts (some packs ship a fix-up script): Penumbra doesn't use them, and the
                        // partner's PoseKit refuses a package that has one.
                        if (PackageCheck.IsBlocked(path)) continue;
                        var relative = Path.GetRelativePath(modFolder, path).Replace('\\', '/');
                        var entry = zip.CreateEntry(relative, CompressionLevel.Fastest);
                        entry.LastWriteTime = File.GetLastWriteTime(path);
                        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, useAsync: true);
                        await using var target = entry.Open();
                        await source.CopyToAsync(target, ct);
                    }
                }
                size = counting.Written;
            }
            return new Packed(outPath, size, hash.GetHashAndReset());
        }
        catch
        {
            try { File.Delete(outPath); }
            catch (IOException) { }
            throw;
        }
    }

    /// Hashes and counts what passes through, refuses to grow past a limit, and can't seek.
    private sealed class HashingWriteStream(Stream inner, IncrementalHash hash, long limit) : Stream
    {
        public long Written { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Written; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Written += buffer.Length;
            if (Written > limit) throw new TooLargeException(limit);
            hash.AppendData(buffer);
            inner.Write(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Written += buffer.Length;
            if (Written > limit) throw new TooLargeException(limit);
            hash.AppendData(buffer.Span);
            await inner.WriteAsync(buffer, ct);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
