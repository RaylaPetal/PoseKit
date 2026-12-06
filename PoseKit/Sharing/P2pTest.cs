#if DEBUG
namespace PoseKit.Sharing;

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PoseKit.Pairing;

/// <summary>
/// Debug builds only: the direct-connection spike (task 1.6). <c>/posekit p2ptest [MB]</c> sends the current partner a
/// random file over the real pairing transport and PeerLink, and both sides print how it went: gather time, the
/// candidate kinds each side offered, how long connecting took, which kind of address connected, throughput, and
/// whether the file arrived intact. The partner's side starts without a click, since both testers are developers.
/// </summary>
public sealed class P2pTest : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    private readonly PairingState state;
    private readonly PairingListener listener;
    private readonly string folder;
    private readonly CancellationTokenSource disposed = new();

    private Session? session;

    public P2pTest(PairingState state, PairingListener listener, string configDirectory)
    {
        this.state = state;
        this.listener = listener;
        folder = Path.Combine(configDirectory, "shares", "p2ptest");
        listener.ShareTestOffered += OnOffered;
        listener.ShareConnectReceived += OnConnectLine;
    }

    public void Dispose()
    {
        listener.ShareTestOffered -= OnOffered;
        listener.ShareConnectReceived -= OnConnectLine;
        disposed.Cancel();
        session?.Link.Dispose();
        session = null;
        TryDeleteFolder();
    }

    /// The sharer's side: makes the file, then offers it.
    public void Start(int megabytes)
    {
        if (!state.Active || state.Peer is not { } peer)
        {
            Print("p2ptest needs an active pairing.", error: true);
            return;
        }
        if (session != null)
        {
            Print("A p2ptest is already running.", error: true);
            return;
        }

        var id = ShareIds.New();
        var path = Path.Combine(folder, $"{id}.out");
        var current = new Session(id, PeerRole.Sharer, peer, new PeerLink(id, PeerRole.Sharer, openRouterPort: true), path);
        session = current;
        Print($"p2ptest: making a {megabytes} MB test file for {peer.Name}...");
        _ = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                var size = (long)megabytes * 1024 * 1024;
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    var block = new byte[1 << 20];
                    for (long written = 0; written < size; written += block.Length)
                    {
                        RandomNumberGenerator.Fill(block);
                        var count = (int)Math.Min(block.Length, size - written);
                        sha.AppendData(block, 0, count);
                        await file.WriteAsync(block.AsMemory(0, count), disposed.Token);
                    }
                    current.Size = size;
                    current.Sha256 = sha.GetHashAndReset();
                }
                await OnFramework(() => PairingTransport.Send(peer, PairingComposer.ComposeShareTest(id, current.Size, current.Sha256!)));
                Print($"p2ptest {Short(id)}: offered. Waiting for {peer.Name}'s connection line...");
            }
            catch (Exception ex)
            {
                Fail(current, ex);
            }
        });
    }

    /// The partner's side: gathers, answers with its line, then waits for the sharer's.
    private void OnOffered(PartnerIdentity sender, string id, long size, byte[] sha256)
    {
        if (session != null)
        {
            Print($"Ignored a p2ptest from {sender.Name}: one is already running.", error: true);
            return;
        }
        var current = new Session(id, PeerRole.Partner, sender, new PeerLink(id, PeerRole.Partner, openRouterPort: true),
                                  Path.Combine(folder, $"{id}.in")) { Size = size, Sha256 = sha256 };
        session = current;
        Print($"p2ptest {Short(id)} from {sender.Name}: {size / 1048576.0:F1} MB. Gathering...");
        _ = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                await GatherAndSend(current);
            }
            catch (Exception ex)
            {
                Fail(current, ex);
            }
        });
    }

    private void OnConnectLine(PartnerIdentity sender, PeerSignal signal)
    {
        var current = session;
        if (current == null || signal.ShareId != current.Id || !sender.Equals(current.Peer) || signal.Role == current.Role) return;
        Print($"p2ptest {Short(current.Id)}: {sender.Name} offers {Describe(signal)}.");
        _ = Task.Run(async () =>
        {
            try
            {
                if (current.Role == PeerRole.Sharer) await GatherAndSend(current);
                var watch = Stopwatch.StartNew();
                await current.Link.ConnectAsync(signal, ConnectTimeout, disposed.Token);
                Print($"p2ptest {Short(current.Id)}: connected in {watch.Elapsed.TotalSeconds:F1} s via {current.Link.ConnectedVia}.");

                watch.Restart();
                var lastPrint = 0L;
                var progress = new Progress<long>(bytes =>
                {
                    if (watch.ElapsedMilliseconds - lastPrint < 5000) return;
                    lastPrint = watch.ElapsedMilliseconds;
                    Print($"p2ptest {Short(current.Id)}: {bytes * 100 / Math.Max(1, current.Size)}%");
                });
                var intact = current.Role == PeerRole.Sharer
                    ? await current.Link.SendFileAsync(current.FilePath, progress, disposed.Token)
                    : await current.Link.ReceiveFileAsync(current.FilePath, current.Size, current.Sha256!, progress, disposed.Token);
                var seconds = watch.Elapsed.TotalSeconds;
                Print($"p2ptest {Short(current.Id)}: {(intact ? "PASS" : "FAIL (checksum)")}, {current.Size / 1048576.0:F1} MB in " +
                      $"{seconds:F1} s = {current.Size / 1048576.0 / seconds:F1} MB/s, via {current.Link.ConnectedVia}.", error: !intact);
                Finish(current);
            }
            catch (Exception ex)
            {
                Fail(current, ex);
            }
        });
    }

    private async Task GatherAndSend(Session current)
    {
        var watch = Stopwatch.StartNew();
        var signal = await current.Link.GatherAsync(disposed.Token);
        var line = PairingComposer.ComposeShareConnect(signal);
        Print($"p2ptest {Short(current.Id)}: gathered in {watch.ElapsedMilliseconds} ms, offering {Describe(signal)} ({line.Length} chars).");
        await OnFramework(() => PairingTransport.SendPrivately(current.Peer, line));
    }

    private void Fail(Session current, Exception ex)
    {
        var reason = ex switch
        {
            TimeoutException => "FAIL: couldn't connect directly within 30 s",
            OperationCanceledException => "cancelled",
            _ => $"FAIL: {ex.GetType().Name}: {ex.Message}",
        };
        Print($"p2ptest {Short(current.Id)}: {reason}.", error: true);
        Plugin.Log.Warning($"[PoseKit] p2ptest {current.Id}: {ex}");
        Finish(current);
    }

    private void Finish(Session current)
    {
        current.Link.Dispose();
        try { File.Delete(current.FilePath); }
        catch (IOException) { }
        Interlocked.CompareExchange(ref session, null, current);
    }

    private void TryDeleteFolder()
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// Which kinds of address the line offers, e.g. "upnp, stun, host IPv6, host IPv4".
    private static string Describe(PeerSignal signal) =>
        string.Join(", ", signal.Candidates.Select(c =>
            c.Kind == CandidateKind.Host
                ? $"host {(c.EndPoint.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4")}"
                : c.Kind.ToString().ToLowerInvariant()));

    private static string Short(string id) => id[..6];

    private static Task OnFramework(Action action) => Plugin.Framework.RunOnFrameworkThread(action);

    private static void Print(string text, bool error = false) =>
        _ = Plugin.Framework.RunOnFrameworkThread(() =>
        {
            if (error) Plugin.ChatGui.PrintError($"[PoseKit] {text}");
            else Plugin.ChatGui.Print($"[PoseKit] {text}");
        });

    private sealed class Session(string id, PeerRole role, PartnerIdentity peer, PeerLink link, string filePath)
    {
        public string Id { get; } = id;
        public PeerRole Role { get; } = role;
        public PartnerIdentity Peer { get; } = peer;
        public PeerLink Link { get; } = link;
        public string FilePath { get; } = filePath;
        public long Size { get; set; }
        public byte[]? Sha256 { get; set; }
    }
}
#endif
