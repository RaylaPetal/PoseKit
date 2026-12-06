namespace PoseKit.Sharing;

using System;
using System.Buffers.Binary;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// A minimal RFC 5389 STUN client: one Binding Request, and the XOR-MAPPED-ADDRESS (or legacy MAPPED-ADDRESS) of the
/// response, which is this socket's public address as the server saw it. It runs on the socket whose port the share's
/// connection will then use, so the NAT mapping it creates is the one the partner dials. Public servers need no account
/// and see only that a Binding Request came from this address.
/// </summary>
public static class StunClient
{
    /// Two independent operators, so one being down doesn't lose the public address.
    public static readonly (string Host, int Port)[] Servers =
    [
        ("stun.l.google.com", 19302),
        ("stun.cloudflare.com", 3478),
    ];

    private const uint MagicCookie = 0x2112A442;
    private const ushort BindingRequest = 0x0001;
    private const ushort BindingSuccess = 0x0101;
    private const ushort AttrMappedAddress = 0x0001;
    private const ushort AttrXorMappedAddress = 0x0020;

    /// Asks each server in turn until one answers. Null when none did within the timeout.
    public static async Task<IPEndPoint?> QueryAnyAsync(Socket socket, TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        foreach (var (host, port) in Servers)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, deadline.Token);
                if (addresses.FirstOrDefault() is not { } address) continue;
                if (await QueryAsync(socket, new IPEndPoint(address, port), deadline.Token) is { } mapped) return mapped;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
            catch (SocketException ex)
            {
                Plugin.Log.Debug($"[PoseKit] STUN {host} failed: {ex.SocketErrorCode}");
            }
        }
        return null;
    }

    /// One server: the request is resent at 0, 0.3, 0.9 and 2.1 s (UDP may drop it), and stray datagrams are skipped.
    public static async Task<IPEndPoint?> QueryAsync(Socket socket, IPEndPoint server, CancellationToken ct)
    {
        var transactionId = RandomNumberGenerator.GetBytes(12);
        var request = new byte[20];
        BinaryPrimitives.WriteUInt16BigEndian(request, BindingRequest);
        BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(4), MagicCookie);
        transactionId.CopyTo(request, 8);

        var buffer = new byte[1500];
        int[] resendAtMs = [0, 300, 900, 2100];
        var started = Environment.TickCount64;
        var nextResend = 0;
        while (!ct.IsCancellationRequested && nextResend <= resendAtMs.Length)
        {
            if (nextResend < resendAtMs.Length && Environment.TickCount64 - started >= resendAtMs[nextResend])
            {
                await socket.SendToAsync(request, SocketFlags.None, server, ct);
                nextResend++;
            }

            var waitMs = nextResend < resendAtMs.Length
                ? Math.Max(1, resendAtMs[nextResend] - (int)(Environment.TickCount64 - started))
                : 2000;
            using var receiveWindow = CancellationTokenSource.CreateLinkedTokenSource(ct);
            receiveWindow.CancelAfter(waitMs);
            try
            {
                var result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), receiveWindow.Token);
                if (Parse(buffer.AsSpan(0, result.ReceivedBytes), transactionId) is { } mapped) return mapped;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (nextResend == resendAtMs.Length) return null;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // Windows reports an earlier ICMP port-unreachable here; keep listening.
            }
        }
        return null;
    }

    /// The mapped address of a Binding Success response for this transaction, or null for anything else.
    public static IPEndPoint? Parse(ReadOnlySpan<byte> message, ReadOnlySpan<byte> transactionId)
    {
        if (message.Length < 20) return null;
        if (BinaryPrimitives.ReadUInt16BigEndian(message) != BindingSuccess) return null;
        if (BinaryPrimitives.ReadUInt32BigEndian(message[4..]) != MagicCookie) return null;
        if (!message.Slice(8, 12).SequenceEqual(transactionId)) return null;
        var length = BinaryPrimitives.ReadUInt16BigEndian(message[2..]);
        if (20 + length > message.Length) return null;

        IPEndPoint? legacy = null;
        var attributes = message.Slice(20, length);
        while (attributes.Length >= 4)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(attributes);
            var valueLength = BinaryPrimitives.ReadUInt16BigEndian(attributes[2..]);
            if (4 + valueLength > attributes.Length) return null;
            var value = attributes.Slice(4, valueLength);
            if (type == AttrXorMappedAddress && ReadAddress(value, xor: true, message.Slice(4, 16)) is { } mapped) return mapped;
            if (type == AttrMappedAddress) legacy = ReadAddress(value, xor: false, default);
            var padded = (valueLength + 3) & ~3;
            if (4 + padded > attributes.Length) break;
            attributes = attributes[(4 + padded)..];
        }
        return legacy;
    }

    /// <paramref name="cookieAndId"/> is the 4-byte cookie then the 12-byte transaction id, the XOR mask for IPv6.
    private static IPEndPoint? ReadAddress(ReadOnlySpan<byte> value, bool xor, ReadOnlySpan<byte> cookieAndId)
    {
        if (value.Length < 4) return null;
        var family = value[1];
        var port = BinaryPrimitives.ReadUInt16BigEndian(value[2..]);
        if (xor) port ^= (ushort)(MagicCookie >> 16);
        var addressLength = family switch { 1 => 4, 2 => 16, _ => 0 };
        if (addressLength == 0 || value.Length < 4 + addressLength) return null;
        var address = value.Slice(4, addressLength).ToArray();
        if (xor)
            for (var i = 0; i < addressLength; i++)
                address[i] ^= cookieAndId[i];
        return new IPEndPoint(new IPAddress(address), port);
    }
}
