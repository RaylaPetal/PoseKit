namespace PoseKit.Sharing;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;
using BigInteger = Org.BouncyCastle.Math.BigInteger;

/// <summary>
/// One share's key agreement and chunk sealing. Each side makes an ephemeral P-256 key for one share; the public points
/// travel in the pairing setup lines, which the game delivers from the paired character, and that is what authenticates
/// them. EC work uses BouncyCastle, not the BCL's ECDiffieHellman: Wine's CNG can't generate EC keys (3.1.x's relay found
/// this). HKDF and AES-GCM stay on the BCL, which works under Wine.
/// </summary>
public sealed class PeerKey
{
    private static readonly Org.BouncyCastle.Asn1.X9.X9ECParameters Curve =
        Org.BouncyCastle.Asn1.Nist.NistNamedCurves.GetByName("P-256");
    private static readonly ECDomainParameters Domain = new(Curve.Curve, Curve.G, Curve.N, Curve.H);

    public const int PublicPointBytes = 64;

    private readonly ECPrivateKeyParameters privateKey;

    /// X || Y, 32 bytes each, as sent in the setup line.
    public byte[] PublicPoint { get; }

    private PeerKey(ECPrivateKeyParameters privateKey, ECPublicKeyParameters publicKey)
    {
        this.privateKey = privateKey;
        var q = publicKey.Q.Normalize();
        PublicPoint = new byte[PublicPointBytes];
        BigIntegers.AsUnsignedByteArray(32, q.AffineXCoord.ToBigInteger()).CopyTo(PublicPoint, 0);
        BigIntegers.AsUnsignedByteArray(32, q.AffineYCoord.ToBigInteger()).CopyTo(PublicPoint, 32);
    }

    public static PeerKey Generate()
    {
        var generator = new ECKeyPairGenerator("EC");
        generator.Init(new ECKeyGenerationParameters(Domain, new SecureRandom()));
        var pair = generator.GenerateKeyPair();
        return new PeerKey((ECPrivateKeyParameters)pair.Private, (ECPublicKeyParameters)pair.Public);
    }

    /// The two direction keys for this share. Throws CryptographicException on a point that isn't on the curve, so a
    /// forged point is never used.
    public PeerKeys Derive(byte[] peerPublicPoint, string shareId, PeerRole ownRole)
    {
        if (peerPublicPoint.Length != PublicPointBytes) throw new CryptographicException("Bad public point length.");
        Org.BouncyCastle.Math.EC.ECPoint point;
        try
        {
            point = Curve.Curve.ValidatePoint(new BigInteger(1, peerPublicPoint.AsSpan(0, 32).ToArray()),
                                              new BigInteger(1, peerPublicPoint.AsSpan(32, 32).ToArray()));
        }
        catch (ArgumentException ex)
        {
            throw new CryptographicException("Public point is not on P-256.", ex);
        }

        var agreement = new ECDHBasicAgreement();
        agreement.Init(privateKey);
        var secret = BigIntegers.AsUnsignedByteArray(32, agreement.CalculateAgreement(new ECPublicKeyParameters("EC", point, Domain)));
        var salt = Encoding.UTF8.GetBytes(shareId);
        var sharerToPartner = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt, Encoding.UTF8.GetBytes("posekit-share-v1 sharer"));
        var partnerToSharer = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt, Encoding.UTF8.GetBytes("posekit-share-v1 partner"));
        CryptographicOperations.ZeroMemory(secret);
        return ownRole == PeerRole.Sharer
            ? new PeerKeys(sharerToPartner, partnerToSharer)
            : new PeerKeys(partnerToSharer, sharerToPartner);
    }
}

/// Send and receive keys for one share, one per direction, so the two sides never reuse a nonce under the same key.
public sealed record PeerKeys(byte[] Send, byte[] Receive);

/// <summary>
/// AES-256-GCM over one direction of a share. A message is the 8-byte big-endian counter, then the ciphertext and tag.
/// The counter is the nonce (zero-padded to 12 bytes), so it must never repeat under a key: the sealer counts up
/// itself. Messages may arrive out of order (unordered channels), which is why the counter travels with them.
/// </summary>
public sealed class ChunkSealer : IDisposable
{
    public const int Overhead = 8 + TagBytes;
    private const int TagBytes = 16;

    private readonly AesGcm aes;
    private readonly byte[] aad;
    private ulong nextCounter;

    /// Counters already opened: a message replayed by someone on the network path is refused, not counted twice.
    private readonly HashSet<ulong> opened = [];

    public ChunkSealer(byte[] key, string shareId)
    {
        aes = new AesGcm(key, TagBytes);
        aad = Encoding.UTF8.GetBytes(shareId);
    }

    public byte[] Seal(ReadOnlySpan<byte> plaintext)
    {
        var counter = nextCounter++;
        var output = new byte[8 + plaintext.Length + TagBytes];
        BinaryPrimitives.WriteUInt64BigEndian(output, counter);
        Span<byte> nonce = stackalloc byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], counter);
        aes.Encrypt(nonce, plaintext, output.AsSpan(8, plaintext.Length), output.AsSpan(8 + plaintext.Length), aad);
        return output;
    }

    /// Throws CryptographicException when the message was altered or sealed under another key.
    public byte[] Open(ReadOnlySpan<byte> message)
    {
        if (message.Length < Overhead) throw new CryptographicException("Message shorter than its header and tag.");
        Span<byte> nonce = stackalloc byte[12];
        message[..8].CopyTo(nonce[4..]);
        var length = message.Length - Overhead;
        var plaintext = new byte[length];
        aes.Decrypt(nonce, message.Slice(8, length), message.Slice(8 + length, TagBytes), plaintext, aad);
        // Checked after authentication, so forged counters can't fill the set.
        if (!opened.Add(BinaryPrimitives.ReadUInt64BigEndian(message))) throw new CryptographicException("Replayed message.");
        return plaintext;
    }

    public void Dispose() => aes.Dispose();
}
