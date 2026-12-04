namespace PoseKit.Sharing;

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Mono.Nat;

/// <summary>
/// Opens a UDP port on the home router (UPnP IGD or NAT-PMP) for one share's connection, so the partner can reach this
/// side even when hole punching alone wouldn't. Leases are short (10 min) and deleted when the share ends or the plugin
/// unloads, so a crash leaves at most a 10-minute mapping. Mono.Nat's discovery is process-wide, so discovery is
/// serialised and the router found is remembered for a while.
/// </summary>
public sealed class PortMapper : IAsyncDisposable
{
    private const int LeaseSeconds = 600;
    private static readonly TimeSpan DiscoveryTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DeviceMemory = TimeSpan.FromMinutes(10);

    private static readonly SemaphoreSlim DiscoveryGate = new(1, 1);
    private static readonly HashSet<PortMapper> Active = [];
    private static INatDevice? device;
    private static DateTime deviceFoundAt;
    private static DateTime lastFailedAt;

    private INatDevice? mappedOn;
    private Mapping? mapping;

    /// Starts looking for the router now, so discovery overlaps the STUN query instead of following it.
    public Task WarmUpAsync(CancellationToken ct) => FindDeviceAsync(ct);

    /// The router mapping as a candidate, or nothing when there's no UPnP/NAT-PMP router, it refuses, or its external
    /// address isn't public (a second NAT behind it, such as carrier-grade NAT, would make the mapping useless).
    public async Task<IReadOnlyList<PeerCandidate>> MapAsync(int port, CancellationToken ct)
    {
        var router = await FindDeviceAsync(ct);
        if (router == null) return [];

        Mapping created;
        try
        {
            created = await router.CreatePortMapAsync(new Mapping(Protocol.Udp, port, port, LeaseSeconds, "PoseKit mod share"))
                                  .WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        catch (MappingException ex) when (ex.ErrorCode == ErrorCode.ConflictInMappingEntry)
        {
            // Another device holds that public port; let the router pick one.
            created = await router.CreatePortMapAsync(new Mapping(Protocol.Udp, port, 0, LeaseSeconds, "PoseKit mod share"))
                                  .WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        lock (Active)
        {
            mappedOn = router;
            mapping = created;
            Active.Add(this);
        }

        var external = await router.GetExternalIPAsync().WaitAsync(TimeSpan.FromSeconds(3), ct);
        if (!IsPublic(external))
        {
            Plugin.Log.Debug($"[PoseKit] Router's external address {external} isn't public; not using its port mapping.");
            return [];
        }
        var publicPort = created.PublicPort != 0 ? created.PublicPort : port;
        return [new PeerCandidate(CandidateKind.Upnp, new IPEndPoint(external, publicPort))];
    }

    public async ValueTask DisposeAsync()
    {
        INatDevice? router;
        Mapping? toDelete;
        lock (Active)
        {
            router = mappedOn;
            toDelete = mapping;
            mappedOn = null;
            mapping = null;
            Active.Remove(this);
        }
        if (router == null || toDelete == null) return;
        try { await router.DeletePortMapAsync(toDelete).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[PoseKit] Couldn't remove the router port mapping (it expires by itself): {ex.Message}");
        }
    }

    /// Plugin unload: removes every mapping still open and stops any discovery.
    public static async Task ShutdownAsync()
    {
        List<PortMapper> open;
        lock (Active) open = [.. Active];
        foreach (var mapper in open) await mapper.DisposeAsync();
        try { NatUtility.StopDiscovery(); }
        catch (Exception ex) { Plugin.Log.Debug($"[PoseKit] Stopping router discovery: {ex.Message}"); }
    }

    private static async Task<INatDevice?> FindDeviceAsync(CancellationToken ct)
    {
        await DiscoveryGate.WaitAsync(ct);
        try
        {
            if (device != null && DateTime.UtcNow - deviceFoundAt < DeviceMemory) return device;
            // A network without a UPnP router stays that way; don't search again on every share.
            if (DateTime.UtcNow - lastFailedAt < DeviceMemory) return null;

            var found = new TaskCompletionSource<INatDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnFound(object? sender, DeviceEventArgs e) => found.TrySetResult(e.Device);
            NatUtility.DeviceFound += OnFound;
            try
            {
                NatUtility.StartDiscovery(NatProtocol.Upnp, NatProtocol.Pmp);
                device = await found.Task.WaitAsync(DiscoveryTime, ct);
                deviceFoundAt = DateTime.UtcNow;
                return device;
            }
            catch (TimeoutException)
            {
                lastFailedAt = DateTime.UtcNow;
                return null;
            }
            finally
            {
                NatUtility.DeviceFound -= OnFound;
                NatUtility.StopDiscovery();
            }
        }
        finally
        {
            DiscoveryGate.Release();
        }
    }

    /// Not private (RFC 1918), shared (RFC 6598, carrier-grade NAT), loopback, link-local or unspecified.
    private static bool IsPublic(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return !(b[0] == 10 || b[0] == 127 || b[0] == 0
                 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                 || (b[0] == 192 && b[1] == 168)
                 || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                 || (b[0] == 169 && b[1] == 254));
    }
}
