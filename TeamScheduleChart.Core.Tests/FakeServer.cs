using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace TeamScheduleChart.Core.Tests;

internal sealed record Sent(string Method, string Url, string Headers, JsonNode? Body);

/// <summary>用意した応答を順に返す。尽きたら接続の失敗にする。</summary>
internal sealed class FakeServer : HttpMessageHandler
{
    private readonly Queue<HttpResponseMessage> _replies = new();
    public List<Sent> Requests { get; } = [];

    public void Reply(string body, HttpStatusCode status = HttpStatusCode.OK, int? retryAfter = null, string? tag = null)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (retryAfter is { } s) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(s));
        if (tag is not null) response.Headers.ETag = new(tag);
        _replies.Enqueue(response);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        Requests.Add(new(request.Method.Method, request.RequestUri!.AbsoluteUri, string.Join("\n", request.Headers.SelectMany(h => h.Value)), body));
        return _replies.TryDequeue(out var reply) ? reply : throw new HttpRequestException("offline");
    }
}
