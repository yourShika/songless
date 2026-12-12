using System.Net;
using System.Text;

namespace OpenMusic.Core.Tests;

/// <summary>An HTTP server in memory for the provider clients: each request goes to <see cref="Respond"/>, and every
/// request is kept (method, URL, Authorization, body) so a test can check what was sent. Nothing leaves the process.</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    public sealed record Sent(HttpMethod Method, Uri Url, string? Authorization, string? Body)
    {
        public string Path => Url.AbsolutePath;
        /// <summary>A query parameter, decoded; null when the URL has none of that name.</summary>
        public string? Query(string name)
        {
            foreach (var part in Url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (Uri.UnescapeDataString(kv[0]) == name) return kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : "";
            }
            return null;
        }
    }

    private readonly Lock _lock = new();
    private readonly List<Sent> _requests = [];

    /// <summary>Answers a request; unmatched ones get a 404.</summary>
    public Func<Sent, HttpResponseMessage> Respond { get; set; } = _ => Status(HttpStatusCode.NotFound);

    public IReadOnlyList<Sent> Requests
    {
        get { lock (_lock) return [.. _requests]; }
    }

    public IReadOnlyList<Sent> To(string path) => Requests.Where(r => r.Path == path).ToList();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var auth = request.Headers.TryGetValues("Authorization", out var values) ? values.FirstOrDefault() : null;
        var sent = new Sent(request.Method, request.RequestUri!, auth, body);
        lock (_lock) _requests.Add(sent);
        var response = Respond(sent);
        response.RequestMessage = request;
        return response;
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Fixture(string name) => Json(T.Fixture(name));

    public static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/html") };

    public static HttpResponseMessage Status(HttpStatusCode status, string body = "") => new(status) { Content = new StringContent(body) };

    public static HttpResponseMessage RateLimited(int seconds)
    {
        var response = Status(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        return response;
    }
}
