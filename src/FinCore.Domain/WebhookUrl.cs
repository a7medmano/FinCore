using System.Net;
using System.Net.Sockets;

namespace FinCore.Domain;

/// <summary>
/// Where a delivery is allowed to go. A webhook endpoint is a URL the server will POST to on its
/// own, which makes it the one place in this API where a customer can point the server at an
/// address of their choosing - the classic way to reach a metadata service or an internal admin
/// page. Absolute http(s), a public host, and nothing else.
///
/// This checks the host as written. A public name that resolves to a private address (DNS
/// rebinding) is not caught here; that needs resolution-time checks in the dispatcher, and it is
/// recorded as a known limit in docs/security-review.md rather than pretended away.
/// </summary>
public static class WebhookUrl
{
    public const int MaxLength = 2000;

    public static string Normalise(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new DomainValidationException("A webhook endpoint needs a URL.");
        }

        string trimmed = url.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new DomainValidationException($"A webhook URL must be {MaxLength} characters or fewer.");
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            throw new DomainValidationException("The webhook URL must be an absolute URL, including https://.");
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            throw new DomainValidationException("A webhook URL must be http or https.");
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new DomainValidationException("The webhook URL must name a host.");
        }

        if (IsPrivate(uri.Host))
        {
            throw new DomainValidationException(
                "The webhook host must be reachable on the public internet, not a loopback, private or link-local address.");
        }

        return uri.ToString();
    }

    public static bool IsPrivate(string host)
    {
        string name = host.Trim().TrimEnd('.').ToLowerInvariant();

        if (name is "localhost" or "localhost.localdomain"
            || name.EndsWith(".localhost", StringComparison.Ordinal)
            || name.EndsWith(".local", StringComparison.Ordinal)
            || name.EndsWith(".internal", StringComparison.Ordinal)
            || name.EndsWith(".home.arpa", StringComparison.Ordinal))
        {
            return true;
        }

        // IPv6 literals arrive with their brackets stripped by Uri.Host.
        if (!IPAddress.TryParse(name, out var address))
        {
            return false;
        }

        if (IPAddress.IsLoopback(address)
            || address.Equals(IPAddress.Any)
            || address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.Broadcast))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // Unique local (fc00::/7) and link local (fe80::/10).
            byte first = address.GetAddressBytes()[0];
            return (first & 0xFE) == 0xFC || (first == 0xFE && (address.GetAddressBytes()[1] & 0xC0) == 0x80);
        }

        byte[] octets = address.GetAddressBytes();
        return octets[0] switch
        {
            10 => true,
            127 => true,
            0 => true,
            169 when octets[1] == 254 => true,
            172 when octets[1] >= 16 && octets[1] <= 31 => true,
            192 when octets[1] == 168 => true,
            _ => false,
        };
    }
}
