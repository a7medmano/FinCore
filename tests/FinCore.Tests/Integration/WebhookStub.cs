using System.Net;
using System.Text;

namespace FinCore.Tests.Integration;

public sealed record RecordedDelivery(string Url, string Body, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
}

/// <summary>
/// Stands in for the customer's server. It records what it was sent, and answers whatever the test
/// asks it to answer, so a delivery can be tested without a network, a port or a race.
/// </summary>
public sealed class WebhookStub : HttpMessageHandler
{
    private readonly List<RecordedDelivery> _deliveries = [];

    public IReadOnlyList<RecordedDelivery> Deliveries => _deliveries;

    public int StatusCode { get; set; } = (int)HttpStatusCode.OK;

    public string Body { get; set; } = "ok";

    public bool Unreachable { get; set; }

    public void Reset()
    {
        _deliveries.Clear();
        StatusCode = (int)HttpStatusCode.OK;
        Unreachable = false;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);

        var headers = request.Headers.ToDictionary(
            header => header.Key,
            header => string.Join(",", header.Value),
            StringComparer.OrdinalIgnoreCase);

        _deliveries.Add(new RecordedDelivery(request.RequestUri!.ToString(), body, headers));

        if (Unreachable)
        {
            throw new HttpRequestException("The receiver refused the connection.");
        }

        return new HttpResponseMessage((HttpStatusCode)StatusCode)
        {
            Content = new StringContent(Body, Encoding.UTF8, "text/plain"),
        };
    }
}
