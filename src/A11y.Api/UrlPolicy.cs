using System.Net;
using System.Net.Sockets;

namespace A11y.Api;

/// <summary>
/// Decides whether the service may open an address that a client asked for. A service that opens addresses on request can be turned into a way to
/// reach machines that the client cannot reach (server side request forgery), so only http and https to public addresses are allowed by default.
/// LIMITS: this checks the address that was submitted. It does not stop a public page from redirecting to a private address, and a name can be
/// changed after it was checked (DNS rebinding). Run the service in a network where it cannot reach anything sensitive.
/// </summary>
public static class UrlPolicy
{
    /// <summary>Returns null when the address is allowed, otherwise the reason it is refused.</summary>
    public static async Task<string?> CheckAsync(string url, bool allowPrivateNetworks, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return "The address is not a valid absolute url.";
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return "Only http and https addresses can be scanned.";
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return "Addresses with a user name or password are not accepted.";
        }

        if (allowPrivateNetworks)
        {
            return null;
        }

        var host = uri.DnsSafeHost;
        if (IPAddress.TryParse(host, out var literal))
        {
            return IsBlockedAddress(literal) ? "That address is not a public address." : null;
        }

        if (IsLocalName(host))
        {
            return "That name refers to this machine or a private network.";
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        }
        catch (SocketException)
        {
            return "The host name could not be resolved.";
        }

        if (addresses.Length == 0)
        {
            return "The host name could not be resolved.";
        }

        return addresses.Any(IsBlockedAddress) ? "That name resolves to a private or reserved address." : null;
    }

    private static bool IsLocalName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for loopback, private, link-local, shared (carrier grade), multicast, reserved and unspecified addresses.</summary>
    public static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 10
                   || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                   || (bytes[0] == 192 && bytes[1] == 168)
                   || (bytes[0] == 169 && bytes[1] == 254)                // link-local, includes the cloud metadata address
                   || (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) // shared address space
                   || bytes[0] == 0
                   || bytes[0] >= 224;                                    // multicast, reserved, broadcast
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal
                   || address.IsIPv6SiteLocal
                   || address.IsIPv6Multicast
                   || (bytes[0] & 0xFE) == 0xFC;                          // unique local fc00::/7
        }

        return true;
    }
}
