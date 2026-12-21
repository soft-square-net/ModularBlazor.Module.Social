using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;

namespace soft.square.net.WebApi.Modules.Social.UnitTests.Support;

/// <summary>One request the code under test sent: what a test asserts on (never sent anywhere).</summary>
public sealed record SentRequest(HttpMethod Method, Uri Uri, string? Authorization, string Body, string ContentType, string? ContentRange = null, string? ApiVersion = null);

/// <summary>
/// A hand-written network: answers each request from a function (or a queue of canned answers) and records what was sent.
/// No socket is ever opened.
/// </summary>
public sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<SentRequest, HttpResponseMessage> _answer;
    public List<SentRequest> Sent { get; } = [];

    public StubHandler(Func<SentRequest, HttpResponseMessage> answer) => _answer = answer;

    public static StubHandler Json(HttpStatusCode status, string json) => new(_ => Reply(status, json));

    /// <summary>Answers the first request with the first canned answer, the second with the second, and so on.</summary>
    public static StubHandler Sequence(params (HttpStatusCode Status, string Json)[] answers)
    {
        var queue = new Queue<(HttpStatusCode Status, string Json)>(answers);
        return new StubHandler(_ =>
        {
            if (queue.Count == 0) throw new InvalidOperationException("No canned answer left.");
            var next = queue.Dequeue();
            return Reply(next.Status, next.Json);
        });
    }

    public static HttpResponseMessage Reply(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var sent = new SentRequest(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), body, request.Content?.Headers.ContentType?.MediaType ?? "",
            request.Content?.Headers.ContentRange?.ToString(), request.Headers.TryGetValues("LinkedIn-Version", out var v) ? v.FirstOrDefault() : null);
        Sent.Add(sent);
        return _answer(sent);
    }
}

/// <summary>A handler that is not reachable: every call fails like a dropped connection (its message holds the address, as real ones do).</summary>
public sealed class DownHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        throw new HttpRequestException($"Connection refused to {request.RequestUri}");
}

public sealed class StubClients(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

/// <summary>Keeps what the code under test logs (message and exception), so a test can assert that no secret reached a log.</summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));

    public string All => string.Join('\n', Lines);
}
