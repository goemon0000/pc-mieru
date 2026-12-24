using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace PcMieru.Link;

/// <summary>The client half of SRP-6a. usb/app/link/srp.py is the original; tests/Shared/usb-link/srp.json holds both to it.</summary>
internal static class Srp
{
    public const int Size = 384;

    private const int Generator = 5;

    private static readonly BigInteger N = BigInteger.Parse(
        "0" +
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD" +
        "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED" +
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F" +
        "83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
        "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA0510" +
        "15728E5A8AAAC42DAD33170D04507A33A85521ABDF1CBA64ECFB850458DBEF0A8AEA71575D060C7DB3970F85A6E1E4C7" +
        "ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0864D87602733EC86A64521F2B18177B200C" +
        "BBE117577A615D6C770988C0BAD946E208E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF",
        NumberStyles.HexNumber,
        CultureInfo.InvariantCulture);

    private static readonly BigInteger K = Number(Digest(Pad(N), Pad(Generator)));

    public static BigInteger NewSecret() => Number(RandomNumberGenerator.GetBytes(32));

    public static byte[] Public(BigInteger secret) => Pad(BigInteger.ModPow(Generator, secret, N));

    /// <summary>The proof to send and the proof the device must answer with.</summary>
    public static (byte[] Client, byte[] Server) Answer(
        string code, byte[] certificate, BigInteger secret, byte[] salt, byte[] serverPublic)
    {
        var a = Public(secret);
        var b = Number(serverPublic);
        var u = Number(Digest(a, serverPublic));
        if (serverPublic.Length != Size || b <= 0 || b >= N || u.IsZero)
        {
            throw new LinkException(LinkError.Protocol);
        }

        var x = Number(Digest(salt, Digest("pcmieru:"u8.ToArray(), Encoding.ASCII.GetBytes(code))));
        var shared = (b - (K * BigInteger.ModPow(Generator, x, N) % N) + N) % N;
        var key = Digest(Pad(BigInteger.ModPow(shared, secret + (u * x), N)));
        var seen = Digest(certificate);
        var client = Digest("pcmieru-link/1 client"u8.ToArray(), seen, salt, a, serverPublic, key);
        return (client, Digest("pcmieru-link/1 server"u8.ToArray(), seen, a, client, key));
    }

    private static BigInteger Number(byte[] data) => new(data, isUnsigned: true, isBigEndian: true);

    private static byte[] Pad(BigInteger number)
    {
        var bytes = number.ToByteArray(isUnsigned: true, isBigEndian: true);
        var padded = new byte[Size];
        bytes.CopyTo(padded, Size - bytes.Length);
        return padded;
    }

    private static byte[] Digest(params byte[][] parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in parts)
        {
            hash.AppendData(part);
        }

        return hash.GetHashAndReset();
    }
}
