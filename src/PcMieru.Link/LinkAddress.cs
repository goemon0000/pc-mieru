using System.Globalization;
using System.Net;

namespace PcMieru.Link;

internal static class LinkAddress
{
    /// <summary>
    /// Four decimal numbers and nothing else: no host name (nothing is ever looked up) and none of the short, octal or hex
    /// spellings that the framework's parser also takes. Only addresses that cannot leave a local network pass.
    /// </summary>
    public static IPAddress Require(string address, bool allowLoopback)
    {
        var parts = address.Split('.');
        if (parts.Length != 4)
        {
            throw new LinkException(LinkError.BadAddress);
        }

        var b = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            var p = parts[i];
            if (p.Length is < 1 or > 3 || !p.All(char.IsAsciiDigit) || (p.Length > 1 && p[0] == '0')
                || !byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out b[i]))
            {
                throw new LinkException(LinkError.BadAddress);
            }
        }

        var local = b[0] == 10
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254)
            || (allowLoopback && b[0] == 127);
        return local ? new IPAddress(b) : throw new LinkException(LinkError.NotPrivateAddress);
    }
}
