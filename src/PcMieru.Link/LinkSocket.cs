using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PcMieru.Link;

/// <summary>
/// The only file of the app, apart from the smoke run's loopback load, that may name a socket type (NoNetworkTests). It only
/// connects, and only to an address that LinkAddress has passed.
/// </summary>
internal static class LinkSocket
{
    /// <summary>A TLS stream and the DER bytes of the certificate that the other side showed.</summary>
    public static async Task<(Stream Stream, byte[] Certificate)> OpenAsync(string address, int port, bool allowLoopback, CancellationToken ct)
    {
        var ip = LinkAddress.Require(address, allowLoopback);
        if (port is < 1 or > 65535)
        {
            throw new LinkException(LinkError.BadPort);
        }

        var tcp = new TcpClient(AddressFamily.InterNetwork);
        SslStream? tls = null;
        try
        {
            await tcp.ConnectAsync(ip, port, ct).ConfigureAwait(false);
            tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = ip.ToString(),
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    // Nobody vouches for this certificate. The SRP proofs that cover its bytes are what tells the device apart.
                    RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null,
                    // A certificate can name URLs; building its chain must not fetch them.
                    CertificateChainPolicy = new X509ChainPolicy
                    {
                        DisableCertificateDownloads = true,
                        RevocationMode = X509RevocationMode.NoCheck,
                    },
                    // Never offer one of this user's own certificates to an unknown machine.
                    LocalCertificateSelectionCallback = (_, _, _, _, _) => null!,
                    AllowRenegotiation = false,
                    AllowTlsResume = false,
                },
                ct).ConfigureAwait(false);
            var der = tls.RemoteCertificate?.GetRawCertData() ?? throw new LinkException(LinkError.Tls);
            return (tls, der);
        }
        catch (Exception e)
        {
            tls?.Dispose();
            tcp.Dispose();
            throw e switch
            {
                SocketException => new LinkException(LinkError.Unreachable),
                AuthenticationException or CryptographicException => new LinkException(LinkError.Tls),
                IOException => new LinkException(LinkError.Disconnected),
                _ => e,
            };
        }
    }
}
