using System.Net;

namespace DevToolsManager.Core.Tests.TestSupport;

/// <summary>HttpMessageHandler answering every request through a delegate.</summary>
public sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public int Requests { get; private set; }

    public List<HttpRequestMessage> Received { get; } = [];

    public static HttpResponseMessage Ok(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content) };

    public static HttpResponseMessage Ok(byte[] content) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests++;
        Received.Add(request);

        return Task.FromResult(respond(request));
    }
}
