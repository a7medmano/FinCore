using FinCore.Domain;
using Xunit;

namespace FinCore.Tests.Unit;

/// <summary>
/// The signature is the only thing standing between a receiver and a forged delivery, so these
/// tests are written from the receiver's side: would this header convince me?
/// </summary>
[Trait("Category", "Unit")]
public sealed class WebhookSignatureTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
    private const string Secret = "whsec_test_0123456789";
    private const string Payload = """{"id":"evt_1","type":"transfer.posted"}""";

    [Fact]
    public void A_signature_is_a_timestamp_and_a_sha256_in_the_documented_shape()
    {
        string header = WebhookSignature.Sign(Secret, Now, Payload);

        Assert.StartsWith($"t={Now.ToUnixTimeSeconds()},v1=", header, StringComparison.Ordinal);
        Assert.Equal(64, header[(header.IndexOf("v1=", StringComparison.Ordinal) + 3)..].Length);
    }

    [Fact]
    public void A_fresh_signature_verifies()
    {
        string header = WebhookSignature.Sign(Secret, Now, Payload);

        Assert.True(WebhookSignature.Verify(Secret, header, Payload, Now.AddSeconds(30)));
    }

    [Fact]
    public void A_changed_body_does_not_verify()
    {
        string header = WebhookSignature.Sign(Secret, Now, Payload);

        Assert.False(WebhookSignature.Verify(Secret, header, Payload.Replace("evt_1", "evt_2", StringComparison.Ordinal), Now));
    }

    [Fact]
    public void A_wrong_secret_does_not_verify()
    {
        string header = WebhookSignature.Sign(Secret, Now, Payload);

        Assert.False(WebhookSignature.Verify("whsec_someone_else", header, Payload, Now));
    }

    [Fact]
    public void A_signature_older_than_the_tolerance_does_not_verify()
    {
        string header = WebhookSignature.Sign(Secret, Now, Payload);

        Assert.False(WebhookSignature.Verify(Secret, header, Payload, Now.Add(WebhookSignature.Tolerance).AddSeconds(1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v1=abc")]
    [InlineData("t=notanumber,v1=abc")]
    [InlineData("t=1700000000")]
    [InlineData("garbage")]
    public void A_malformed_header_does_not_verify(string header)
    {
        Assert.False(WebhookSignature.Verify(Secret, header, Payload, Now));
    }

    [Fact]
    public void Two_signatures_for_the_same_instant_are_identical()
    {
        Assert.Equal(
            WebhookSignature.Sign(Secret, Now, Payload),
            WebhookSignature.Sign(Secret, Now, Payload));
    }
}
