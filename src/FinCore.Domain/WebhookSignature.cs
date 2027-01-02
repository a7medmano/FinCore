using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FinCore.Domain;

/// <summary>
/// The signature a receiver checks before trusting a delivery. It is Stripe's shape on purpose,
/// because every client library and every integration guide in this field already knows it:
/// <c>X-FinCore-Signature: t=1700000000,v1=&lt;hex hmac-sha256 of "t.body"&gt;</c>.
///
/// The timestamp is inside the signed string, so a captured delivery cannot be replayed later:
/// the receiver rejects a timestamp outside its tolerance window and recomputes the HMAC itself.
/// </summary>
public static class WebhookSignature
{
    public const string HeaderName = "X-FinCore-Signature";

    /// <summary>How far a receiver's clock may drift from the delivery's timestamp.</summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public static string Sign(string secret, DateTimeOffset timestamp, string payload)
    {
        long unixSeconds = timestamp.ToUnixTimeSeconds();
        string signedPayload = string.Create(
            CultureInfo.InvariantCulture,
            $"{unixSeconds}.{payload}");

        byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signedPayload));
        return string.Create(CultureInfo.InvariantCulture, $"t={unixSeconds},v1={Convert.ToHexStringLower(mac)}");
    }

    /// <summary>
    /// The check a receiver runs. Present here as well so the behaviour is tested where it is
    /// defined, and so a client that wants to verify our deliveries has a reference implementation.
    /// </summary>
    public static bool Verify(string secret, string header, string payload, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        long? timestamp = null;
        var signatures = new List<string>();

        foreach (string part in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separator = part.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            string name = part[..separator];
            string value = part[(separator + 1)..];

            if (string.Equals(name, "t", StringComparison.Ordinal)
                && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
            {
                timestamp = parsed;
            }
            else if (string.Equals(name, "v1", StringComparison.Ordinal))
            {
                signatures.Add(value);
            }
        }

        if (timestamp is null || signatures.Count == 0)
        {
            return false;
        }

        var signedAt = DateTimeOffset.FromUnixTimeSeconds(timestamp.Value);
        if ((now - signedAt).Duration() > Tolerance)
        {
            return false;
        }

        string expected = Sign(secret, signedAt, payload);
        string expectedSignature = expected[(expected.IndexOf("v1=", StringComparison.Ordinal) + 3)..];
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expectedSignature);

        // Any of the offered signatures may match: a rotation can briefly publish two.
        return signatures.Any(candidate => CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(candidate),
            expectedBytes));
    }
}
