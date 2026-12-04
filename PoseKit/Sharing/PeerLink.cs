namespace PoseKit.Sharing;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiteNetLib;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// One share's direct connection and file transfer, with no server in between. The sharer dials every candidate the
/// partner sent; the partner listens and sends punch packets toward the sharer's candidates, which opens its own NAT
/// for the sharer's dials. The first connection to complete carries the transfer. Every payload is sealed with the
/// share's per-direction AES-GCM key, so only the paired partner who received this side's public point can read it.
///
/// Nothing here touches the framework thread: LiteNetLib raises events on its own receive thread (UnsyncedEvents) and
/// sending runs on a pool task. Callers await the tasks and report progress through IProgress.
/// </summary>
public sealed class PeerLink : IDisposable
{
    /// Plaintext bytes of file per message. 16 KB stays well inside LiteNetLib's 32-fragment window at the smallest MTU.
    public const int ChunkBytes = 16 * 1024;

    /// Spreading chunks over several reliable channels gives several send windows, since each one is RTT-bound.
    private const byte Channels = 8;

    /// How many unacknowledged packets a channel may hold before the sender waits.
    private const int QueueLimit = 48;

    private const byte MsgReady = 1;
    private const byte MsgChunk = 2;
    private const byte MsgAbort = 4;
    private const byte MsgReceived = 5;

    private static readonly byte[] PunchPayload = Encoding.ASCII.GetBytes("posekit-punch");

    private readonly string shareId;
    private readonly PeerRole role;
    private readonly PeerKey key = PeerKey.Generate();
    private readonly EventBasedNetListener listener = new();
    private readonly NetManager manager;
    private readonly CancellationTokenSource disposed = new();
    private readonly object gate = new();

    /// The connection key both sides compute from the share id alone, so the partner can accept the sharer's dials even
    /// before the sharer's line reaches it over a tell, and no stray host can connect.
    private readonly string connectKey;
    private readonly TaskCompletionSource<NetPeer> connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource partnerReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private PeerSignal? localSignal;
    private ChunkSealer? sendSealer;
    private ChunkSealer? receiveSealer;
    private NetPeer? peer;
    private TaskCompletionSource<bool>? receivedAck;
    private ReceiveState? receiving;

    private readonly PortMapper? portMapper;

    /// <param name="openRouterPort">Map this link's port on the router (UPnP/NAT-PMP) while it's open.</param>
    public PeerLink(string shareId, PeerRole role, bool openRouterPort)
    {
        portMapper = openRouterPort ? new PortMapper() : null;
        this.shareId = shareId;
        this.role = role;
        connectKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("posekit-share-connect|" + shareId)))[..32];
        manager = new NetManager(listener)
        {
            UnsyncedEvents = true,
            ChannelsCount = Channels,
            IPv6Enabled = true,
            UnconnectedMessagesEnabled = true,
            DisconnectTimeout = 10_000,
            ReconnectDelay = 250,
            MaxConnectAttempts = 120,
            AutoRecycle = true,
        };
        listener.ConnectionRequestEvent += OnConnectionRequest;
        listener.PeerConnectedEvent += OnPeerConnected;
        listener.PeerDisconnectedEvent += OnPeerDisconnected;
        listener.NetworkReceiveEvent += OnReceive;
    }

    /// Which of the other side's candidates the connection went through ("host", "stun", "upnp"), or "peer-reflexive"
    /// when it came from an address the other side didn't list (its NAT picked a new port). For diagnostics.
    public string? ConnectedVia { get; private set; }

    /// The UDP port this link listens on, once gathered.
    public int LocalPort => manager.LocalPort;

    /// Binds a port, learns its public address from STUN on that same port, starts listening, and returns this side's
    /// setup line. A router mapping, when there is one, goes first as the likeliest to connect.
    public async Task<PeerSignal> GatherAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disposed.Token);
        int port;
        IPEndPoint? mapped;
        var routerSearch = portMapper?.WarmUpAsync(linked.Token);
        // STUN runs on a plain socket that is then closed and its port handed to LiteNetLib: LiteNetLib can't send a raw
        // STUN packet. Routers that keep one public port per internal port (most home routers) keep the mapping; ones
        // that don't (symmetric NAT) wouldn't give a usable mapping from the same socket either.
        using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            mapped = await StunClient.QueryAnyAsync(socket, TimeSpan.FromSeconds(2.5), linked.Token);
        }

        if (!manager.Start(IPAddress.Any, IPAddress.IPv6Any, port))
        {
            // Someone took the port in between; the STUN mapping is for that port, so it's dropped.
            mapped = null;
            if (!manager.Start(0)) throw new IOException("Couldn't open a UDP port for the share.");
        }

        var candidates = new List<PeerCandidate>();
        if (portMapper != null)
        {
            try { await routerSearch!; }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            try { candidates.AddRange(await portMapper.MapAsync(manager.LocalPort, linked.Token)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Plugin.Log.Debug($"[PoseKit] Router port mapping failed: {ex.Message}");
            }
        }
        if (mapped != null) candidates.Add(new PeerCandidate(CandidateKind.Stun, mapped));
        candidates.AddRange(HostCandidates(manager.LocalPort));

        var distinct = candidates.DistinctBy(c => c.EndPoint).ToList();
        localSignal = new PeerSignal(shareId, role, key.PublicPoint, distinct);
        return localSignal;
    }

    /// Derives the share's keys from the other side's line and connects, within <paramref name="timeout"/>. Throws
    /// TimeoutException when no candidate pair got through, which is the caller's cue for the link fallback.
    public async Task ConnectAsync(PeerSignal remote, TimeSpan timeout, CancellationToken ct)
    {
        if (localSignal == null) throw new InvalidOperationException("Gather first.");
        if (remote.ShareId != shareId || remote.Role == role) throw new ArgumentException("Line is for another share or the same role.");

        var keys = key.Derive(remote.PublicPoint, shareId, role);
        lock (gate)
        {
            sendSealer = new ChunkSealer(keys.Send, shareId);
            receiveSealer = new ChunkSealer(keys.Receive, shareId);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disposed.Token);
        linked.CancelAfter(timeout);
        try
        {
            if (role == PeerRole.Sharer)
            {
                foreach (var candidate in remote.Candidates)
                    manager.Connect(candidate.EndPoint, connectKey);
                await connected.Task.WaitAsync(linked.Token);
            }
            else
            {
                while (!connected.Task.IsCompleted)
                {
                    foreach (var candidate in remote.Candidates)
                        manager.SendUnconnectedMessage(PunchPayload, candidate.EndPoint);
                    await Task.WhenAny(connected.Task, Task.Delay(250, linked.Token));
                    linked.Token.ThrowIfCancellationRequested();
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !disposed.IsCancellationRequested)
        {
            throw new TimeoutException("No direct connection within the timeout.");
        }

        var chosen = await connected.Task;
        if (role == PeerRole.Sharer)
        {
            // Several paths may have connected; keep the first and drop the rest so the partner sees one peer send data.
            foreach (var other in ConnectedPeers().Where(p => p != chosen).ToList())
                other.Disconnect();
        }
        var endPoint = new IPEndPoint(chosen.Address, chosen.Port);
        ConnectedVia = remote.Candidates.FirstOrDefault(c => c.EndPoint.Equals(endPoint)) is { EndPoint: not null } match
            ? match.Kind.ToString().ToLowerInvariant()
            : "peer-reflexive";
        Plugin.Log.Debug($"[PoseKit] Share {shareId} connected to {endPoint} ({ConnectedVia}).");
    }

    /// Sharer: waits until the partner is ready (it has the keys and a file open), streams the file, and completes with
    /// the partner's verdict (true when it arrived intact).
    public async Task<bool> SendFileAsync(string path, IProgress<long>? progress, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disposed.Token);
        lock (gate) receivedAck = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await partnerReady.Task.WaitAsync(TimeSpan.FromSeconds(30), linked.Token);

        NetPeer target;
        ChunkSealer sealer;
        lock (gate)
        {
            target = peer ?? throw new IOException("The partner disconnected.");
            sealer = sendSealer!;
        }

        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
            var plain = new byte[9 + ChunkBytes];
            plain[0] = MsgChunk;
            long offset = 0;
            var index = 0;
            while (true)
            {
                var read = await file.ReadAtLeastAsync(plain.AsMemory(9, ChunkBytes), ChunkBytes, throwOnEndOfStream: false, linked.Token);
                if (read == 0) break;
                BinaryPrimitives.WriteInt64BigEndian(plain.AsSpan(1), offset);
                var channel = (byte)(index % Channels);
                while (target.GetPacketsCountInReliableQueue(channel, false) > QueueLimit)
                {
                    if (target.ConnectionState != ConnectionState.Connected) throw new IOException("The partner disconnected.");
                    await Task.Delay(1, linked.Token);
                }
                byte[] sealedChunk;
                lock (gate) sealedChunk = sealer.Seal(plain.AsSpan(0, 9 + read));
                target.Send(sealedChunk, channel, DeliveryMethod.ReliableUnordered);
                offset += read;
                index++;
                progress?.Report(offset);
            }
            return await receivedAck.Task.WaitAsync(TimeSpan.FromMinutes(2), linked.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SendControl(target, MsgAbort);
            throw;
        }
    }

    /// Partner: receives exactly <paramref name="expectedSize"/> bytes into <paramref name="path"/>, checks them against
    /// the SHA-256 from the offer, tells the sharer, and returns whether they matched. A mismatching file is deleted.
    public async Task<bool> ReceiveFileAsync(string path, long expectedSize, byte[] expectedSha256, IProgress<long>? progress,
                                             CancellationToken ct)
    {
        var state = new ReceiveState(File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                                                     FileOptions.None, expectedSize), expectedSize, progress);
        List<NetPeer> peers;
        lock (gate)
        {
            receiving = state;
            peers = ConnectedPeers();
        }
        // Every open path hears it; the sharer keeps one and drops the others.
        foreach (var open in peers) SendControl(open, MsgReady);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, disposed.Token);
        bool intact;
        try
        {
            if (expectedSize == 0) state.Done.TrySetResult();
            await state.Done.Task.WaitAsync(linked.Token);
        }
        catch
        {
            lock (gate) receiving = null;
            state.Handle.Dispose();
            TryDelete(path);
            if (peer is { } p && ct.IsCancellationRequested) SendControl(p, MsgAbort);
            throw;
        }

        lock (gate) receiving = null;
        state.Handle.Dispose();
        await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
            intact = (await SHA256.HashDataAsync(file, linked.Token)).AsSpan().SequenceEqual(expectedSha256);
        if (!intact) TryDelete(path);
        if (peer is { } done) SendControl(done, MsgReceived, intact ? (byte)1 : (byte)0);
        return intact;
    }

    /// Only the partner accepts connections, and only with this share's key.
    private void OnConnectionRequest(ConnectionRequest request)
    {
        if (role == PeerRole.Partner) request.AcceptIfKey(connectKey);
        else request.Reject();
    }

    private void OnPeerConnected(NetPeer connectedPeer)
    {
        bool sendReady;
        lock (gate)
        {
            sendReady = role == PeerRole.Partner && receiving != null;
            if (peer != null)
            {
                // A second path came up after the first. The sharer keeps the first; the partner follows whichever peer
                // the sharer keeps (see OnReceive and OnPeerDisconnected).
                if (role == PeerRole.Sharer)
                {
                    connectedPeer.Disconnect();
                    return;
                }
            }
            else
            {
                peer = connectedPeer;
            }
        }
        if (sendReady) SendControl(connectedPeer, MsgReady);
        connected.TrySetResult(connectedPeer);
    }

    private void OnPeerDisconnected(NetPeer gone, DisconnectInfo info)
    {
        ReceiveState? state;
        TaskCompletionSource<bool>? ack;
        lock (gate)
        {
            if (gone != peer) return;
            // The partner may have several open paths while the sharer drops all but one; move to a remaining one.
            peer = ConnectedPeers().FirstOrDefault(p => p != gone);
            if (peer != null) return;
            state = receiving;
            ack = receivedAck;
        }
        var error = new IOException($"Connection lost ({info.Reason}).");
        state?.Done.TrySetException(error);
        ack?.TrySetException(error);
        partnerReady.TrySetException(error);
    }

    private void OnReceive(NetPeer from, NetPacketReader reader, byte channel, DeliveryMethod method)
    {
        byte[] plain;
        ReceiveState? state;
        TaskCompletionSource<bool>? ack;
        lock (gate)
        {
            if (receiveSealer == null) return;
            try { plain = receiveSealer.Open(reader.GetRemainingBytesSpan()); }
            catch (CryptographicException)
            {
                Plugin.Log.Warning($"[PoseKit] Share {shareId}: dropped a message that failed authentication.");
                return;
            }
            // The partner adopts the peer the sharer kept: the one sending data.
            if (role == PeerRole.Partner && peer != from) peer = from;
            state = receiving;
            ack = receivedAck;
        }
        if (plain.Length == 0) return;

        switch (plain[0])
        {
            case MsgReady when role == PeerRole.Sharer:
                partnerReady.TrySetResult();
                break;
            case MsgChunk when state != null && plain.Length >= 9:
                state.Write(BinaryPrimitives.ReadInt64BigEndian(plain.AsSpan(1)), plain.AsSpan(9));
                break;
            case MsgReceived when ack != null:
                ack.TrySetResult(plain.Length > 1 && plain[1] == 1);
                break;
            case MsgAbort:
                var error = new OperationCanceledException("The other side cancelled the share.");
                state?.Done.TrySetException(error);
                ack?.TrySetException(error);
                partnerReady.TrySetException(error);
                break;
        }
    }

    private void SendControl(NetPeer target, byte type, byte value = 0)
    {
        byte[] message;
        lock (gate)
        {
            if (sendSealer == null) return;
            message = sendSealer.Seal(stackalloc byte[] { type, value });
        }
        target.Send(message, 0, DeliveryMethod.ReliableOrdered);
    }

    private List<NetPeer> ConnectedPeers()
    {
        var peers = new List<NetPeer>();
        manager.GetConnectedPeers(peers);
        return peers;
    }

    /// LAN IPv4 and global IPv6 addresses of interfaces that are up, likeliest first: global IPv6 usually has no NAT.
    private static IEnumerable<PeerCandidate> HostCandidates(int port)
    {
        var addresses = new List<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                addresses.AddRange(nic.GetIPProperties().UnicastAddresses.Select(a => a.Address));
            }
        }
        catch (NetworkInformationException ex)
        {
            Plugin.Log.Debug($"[PoseKit] Couldn't list network interfaces: {ex.Message}");
        }

        var v6 = addresses.Where(IsGlobalIPv6).Take(1);
        var v4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)
                                      && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal)).Take(2);
        return v6.Concat(v4).Select(a => new PeerCandidate(CandidateKind.Host, new IPEndPoint(a, port)));
    }

    /// 2000::/3, the global unicast range; excludes link-local, unique-local, Teredo and 6to4 relays' quirks aside.
    private static bool IsGlobalIPv6(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6 && !address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal
        && !address.IsIPv6Teredo && (address.GetAddressBytes()[0] & 0xE0) == 0x20;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (disposed.IsCancellationRequested) return;
        disposed.Cancel();
        manager.Stop(sendDisconnectMessages: true);
        // Removing the router mapping is a network round trip; it needn't hold up whoever is disposing.
        if (portMapper != null) _ = portMapper.DisposeAsync().AsTask();
        lock (gate)
        {
            receiving?.Done.TrySetException(new ObjectDisposedException(nameof(PeerLink)));
            receiving?.Handle.Dispose();
            sendSealer?.Dispose();
            receiveSealer?.Dispose();
        }
        disposed.Dispose();
    }

    /// The partner's file and byte count. Chunks arrive out of order, so each is written at its offset; reliable
    /// delivery means each offset arrives exactly once, so counting bytes is enough to know when it's complete.
    private sealed class ReceiveState(SafeFileHandle handle, long size, IProgress<long>? progress)
    {
        public SafeFileHandle Handle { get; } = handle;
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long received;

        public void Write(long offset, ReadOnlySpan<byte> data)
        {
            if (offset < 0 || offset + data.Length > size)
            {
                Done.TrySetException(new InvalidDataException("A chunk fell outside the announced size."));
                return;
            }
            RandomAccess.Write(Handle, data, offset);
            var total = Interlocked.Add(ref received, data.Length);
            progress?.Report(total);
            if (total == size) Done.TrySetResult();
            else if (total > size) Done.TrySetException(new InvalidDataException("More data than the announced size."));
        }
    }
}
