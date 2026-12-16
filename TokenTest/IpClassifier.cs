using System.Net;
using System.Net.Sockets;

// Les sortes d'IP.
public enum IpKind { Invalid, Private, Documentation, Public }

// Dit à quelle sorte appartient une IP.
public static class IpClassifier
{
    public static IpKind Classify(string? ip)
    {
        // Pas une IP du tout, ou forme incomplète comme "1.2".
        if (ip == null || !IPAddress.TryParse(ip, out var addr)) return IpKind.Invalid;
        if (addr.AddressFamily == AddressFamily.InterNetwork && ip.Count(c => c == '.') != 3) return IpKind.Invalid;

        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = addr.GetAddressBytes();

            // Réservées aux exemples (RFC 5737) : on les simulera.
            if ((b[0] == 192 && b[1] == 0 && b[2] == 2) ||
                (b[0] == 198 && b[1] == 51 && b[2] == 100) ||
                (b[0] == 203 && b[1] == 0 && b[2] == 113))
                return IpKind.Documentation;

            // Réseaux internes (RFC 1918), boucle locale, auto-configuration.
            if (b[0] == 10 ||
                (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                (b[0] == 192 && b[1] == 168) ||
                b[0] == 127 ||
                (b[0] == 169 && b[1] == 254))
                return IpKind.Private;
        }
        else
        {
            // IPv6 : boucle locale, lien local, réseau interne.
            if (IPAddress.IsLoopback(addr) || addr.IsIPv6LinkLocal || addr.IsIPv6UniqueLocal)
                return IpKind.Private;
        }

        return IpKind.Public;
    }
}
