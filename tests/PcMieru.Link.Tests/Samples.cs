using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;

namespace PcMieru.Link.Tests;

internal static class Samples
{
    public static readonly string Root = FindRoot();

    /// <summary>Short waits, and the loopback door that the product entry points do not have.</summary>
    public static readonly LinkSettings Settings = new()
    {
        AllowLoopback = true,
        Connect = TimeSpan.FromSeconds(8),
        Request = TimeSpan.FromSeconds(5),
        Transfer = TimeSpan.FromSeconds(5),
        Poll = TimeSpan.FromMilliseconds(50),
        Bye = TimeSpan.FromSeconds(1),
        ReconnectWaits = [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(30), 3)],
    };

    /// <summary>For the tests about requests: the poll stays out of the way.</summary>
    public static readonly LinkSettings Quiet = Settings with { Poll = TimeSpan.FromMinutes(10) };

    public static byte[] Png(int width = 4, int height = 3)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Chunk("IHDR", header), .. Chunk("IDAT", [1, 2, 3]), .. Chunk("IEND", [])];
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        System.Text.Encoding.ASCII.GetBytes(type, chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        return chunk; // the client does not check the CRC
    }

    public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string FindRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "PcMieru.slnx")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("repository root not found");
        }

        return folder.FullName;
    }
}

/// <summary>The device's half of SRP, with the group read from the USB side's source so that a typo on either side shows.</summary>
internal sealed class SrpDevice
{
    private static readonly BigInteger N = ReadGroup();
    private static readonly BigInteger K = Number(Digest(Pad(N), Pad(5)));

    private readonly BigInteger _verifier;
    private readonly BigInteger _secret;
    private readonly byte[] _certificate;

    public SrpDevice(string code, byte[] certificate, byte[]? salt = null, BigInteger? secret = null)
    {
        _certificate = certificate;
        Salt = salt ?? RandomNumberGenerator.GetBytes(16);
        var x = Number(Digest(Salt, Digest("pcmieru:"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(code))));
        _verifier = BigInteger.ModPow(5, x, N);
        _secret = secret ?? Number(RandomNumberGenerator.GetBytes(32));
        Public = Pad(((K * _verifier) + BigInteger.ModPow(5, _secret, N)) % N);
    }

    public byte[] Salt { get; }

    public byte[] Public { get; }

    /// <summary>The device's proof, or null when the client does not know the code.</summary>
    public byte[]? Check(byte[] a, byte[] proof)
    {
        var u = Number(Digest(a, Public));
        var shared = BigInteger.ModPow(Number(a) * BigInteger.ModPow(_verifier, u, N) % N, _secret, N);
        var key = Digest(Pad(shared));
        var seen = Digest(_certificate);
        var client = Digest("pcmieru-link/1 client"u8.ToArray(), seen, Salt, a, Public, key);
        return client.SequenceEqual(proof) ? Digest("pcmieru-link/1 server"u8.ToArray(), seen, a, client, key) : null;
    }

    private static BigInteger ReadGroup()
    {
        var source = File.ReadAllText(Path.Combine(Samples.Root, "usb", "app", "link", "srp.py"));
        var start = source.IndexOf("int(\"\"\"", StringComparison.Ordinal) + 7;
        var hex = string.Concat(source[start..source.IndexOf("\"\"\"", start, StringComparison.Ordinal)].Where(char.IsAsciiHexDigit));
        return BigInteger.Parse("0" + hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static BigInteger Number(byte[] data) => new(data, isUnsigned: true, isBigEndian: true);

    private static byte[] Pad(BigInteger number)
    {
        var bytes = number.ToByteArray(isUnsigned: true, isBigEndian: true);
        var padded = new byte[384];
        bytes.CopyTo(padded, 384 - bytes.Length);
        return padded;
    }

    private static byte[] Digest(params byte[][] parts) => SHA256.HashData(parts.SelectMany(p => p).ToArray());
}
