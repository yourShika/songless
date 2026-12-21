using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace OpenMusic.Providers.YouTube.Playback;

/// <summary>The first file server kept pointing to one that can't be reached from here.</summary>
public sealed class UnreachableServerException(string host)
    : HttpRequestException($"YouTube's server points to {host}, which can't be reached.");

/// <summary>
/// Asks YouTube's file servers (googlevideo). For a part of a file it doesn't have at hand, the first server points to a
/// second one, and whole groups of those can be out of reach of a connection. The first one fetches the part meanwhile and
/// serves it itself when asked again, mostly within a second. So a second server gets <see cref="ConnectLimit"/> to take
/// the connection; one that doesn't is remembered for <see cref="RememberedFor"/>, and the first one is asked again
/// instead, up to <see cref="DefaultPatience"/>: each time over a new connection, by IPv6 and IPv4 in turn, as many machines
/// stand behind its name and only some have the part. Everything that isn't a file server goes to the handler for the rest.
/// </summary>
public sealed class StreamServers : HttpMessageHandler
{
    public static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(2), DefaultPatience = TimeSpan.FromSeconds(10), RememberedFor = TimeSpan.FromMinutes(5);

    /// <summary>How long this request asks the first server again, when not <see cref="DefaultPatience"/>.</summary>
    public static readonly HttpRequestOptionsKey<TimeSpan> Patience = new("streamPatience");

    /// <summary>When each group of servers out of reach was last found so (<see cref="Environment.TickCount64"/>).</summary>
    private static readonly ConcurrentDictionary<string, long> OutOfReach = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Groups found out of reach while the first server couldn't be reached either: likely the line was gone, not
    /// they. They count until a first server answers again (audit 2026-12-20, BUG-32).</summary>
    private static readonly ConcurrentDictionary<string, long> WhileOffline = new(StringComparer.OrdinalIgnoreCase);

    private readonly HttpMessageInvoker _rest, _first, _second;
    private readonly HttpMessageInvoker[] _again;

    /// <summary>Told when a server is out of reach, and which one answered after all.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Some files the first server fetches before it says a word, for about 8 seconds.</summary>
    internal TimeSpan SecondAfter { get; init; } = TimeSpan.FromSeconds(1);

    internal TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(0.3);

    /// <param name="rest">For everything else.</param>
    /// <param name="first">For the server a link names. Must not follow redirects.</param>
    /// <param name="second">For the server it points to. Must not follow redirects, and gives up connecting soon.</param>
    /// <param name="again">For asking the first server again, in turn; <paramref name="first"/> when there are none.</param>
    internal StreamServers(HttpMessageHandler rest, HttpMessageHandler first, HttpMessageHandler second, params HttpMessageHandler[] again)
    {
        _rest = new HttpMessageInvoker(rest);
        _first = new HttpMessageInvoker(first);
        _second = new HttpMessageInvoker(second);
        _again = again.Length == 0 ? [_first] : [.. again.Select(h => new HttpMessageInvoker(h))];
    }

    /// <summary>With handlers made by <paramref name="make"/>.</summary>
    public static StreamServers Over(Func<SocketsHttpHandler> make)
    {
        var first = make();
        first.AllowAutoRedirect = false;
        var second = make();
        second.AllowAutoRedirect = false;
        second.ConnectTimeout = ConnectLimit;
        return new StreamServers(make(), first, second, Again(AddressFamily.InterNetwork), Again(AddressFamily.InterNetworkV6));

        SocketsHttpHandler Again(AddressFamily family)
        {
            var again = make();
            again.AllowAutoRedirect = false;
            again.PooledConnectionLifetime = TimeSpan.Zero;
            again.ConnectTimeout = ConnectLimit;
            again.ConnectCallback = async (to, ct) =>
            {
                var socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(to.DnsEndPoint, ct).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
            return again;
        }
    }

    /// <summary>Whether a file link's second server was out of reach lately.</summary>
    public static bool HasUnreachable(Uri link) => Second(link) is { } second && IsOutOfReach(Group(second.Host));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { } link || !IsFileServer(link) || request.Method != HttpMethod.Get)
            return await _rest.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var patience = request.Options.TryGetValue(Patience, out var own) ? own : DefaultPatience;
        var began = Environment.TickCount64;
        string? unreachable = null;
        for (var attempt = 1; ; attempt++)
        {
            HttpResponseMessage? answer = null;
            string? host = null;
            Exception? why = null;
            var tried = Environment.TickCount64;
            try
            {
                (answer, host, why) = await FirstAsync(attempt == 1 ? _first : _again[attempt % _again.Length], request, link, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && NotConnected(e))
            {
                // The first server is out of reach too: what was found out of reach meanwhile may be the line.
                foreach (var (group, since) in OutOfReach)
                    if (since >= tried) WhileOffline[group] = since;
                // No IPv6 (or IPv4) here: the other one is next.
                if (attempt == 1) throw;
            }
            unreachable = host ?? unreachable;
            if (answer is not null)
            {
                if (attempt > 1) Log?.Invoke($"stream: {link.Host} answered itself at try {attempt}, after {(Environment.TickCount64 - began) / 1000.0:0.0} s");
                return answer;
            }
            if (why is not null) began = Environment.TickCount64; // the patience is for the first server
            else if (Environment.TickCount64 - began >= patience.TotalMilliseconds) throw new UnreachableServerException(unreachable!);
            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asks the first server, following where it points. When it says nothing for <see cref="SecondAfter"/>: the second
    /// one is asked too, and the first that has the file wins.</summary>
    private async Task<Outcome> FirstAsync(HttpMessageInvoker by, HttpRequestMessage request, Uri link, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = by.SendAsync(Copy(request, link), stop.Token);
        if (Second(link) is { } other && !IsOutOfReach(Group(other.Host)) && !first.IsCompleted)
        {
            await Task.WhenAny(first, Task.Delay(SecondAfter, stop.Token)).ConfigureAwait(false);
            if (!first.IsCompleted && !ct.IsCancellationRequested)
            {
                var second = OtherAsync(request, other, stop.Token);
                if (await Task.WhenAny(first, second).ConfigureAwait(false) == second)
                {
                    if (second.IsCompletedSuccessfully && second.Result.Answer is { IsSuccessStatusCode: true } served)
                    {
                        Log?.Invoke($"stream: {link.Host} kept silent, {served.RequestMessage?.RequestUri?.Host ?? other.Host} has it");
                        stop.Cancel();
                        DropWhenDone(first!);
                        return new Outcome(served, null, null);
                    }
                }
                DropWhenDone(second.ContinueWith(t => t.IsCompletedSuccessfully ? t.Result.Answer : null, TaskScheduler.Default));
            }
        }
        var answer = await first.ConfigureAwait(false);
        LineIsUp();
        if (Target(answer) is not { } target) return new Outcome(answer, null, null);
        answer.Dispose();
        return await OtherAsync(request, target, ct).ConfigureAwait(false);
    }

    /// <summary>The answer of another server, or the one that is out of reach (with the reason when that was just found).</summary>
    private async Task<Outcome> OtherAsync(HttpRequestMessage request, Uri target, CancellationToken ct)
    {
        for (var hop = 1; ; hop++)
        {
            if (IsOutOfReach(Group(target.Host))) return new Outcome(null, target.Host, null);
            HttpResponseMessage answer;
            try
            {
                answer = await _second.SendAsync(Copy(request, target), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && NotConnected(e))
            {
                OutOfReach[Group(target.Host)] = Environment.TickCount64;
                Log?.Invoke($"stream: {target.Host} is out of reach, left alone for {RememberedFor.TotalMinutes:0} minutes");
                return new Outcome(null, target.Host, e);
            }
            if (hop == 5 || Target(answer) is not { } next) return new Outcome(answer, null, null);
            answer.Dispose();
            target = next;
        }
    }

    /// <summary>A first server answered: the groups found out of reach while the line was gone are tried again.</summary>
    private static void LineIsUp()
    {
        foreach (var (group, since) in WhileOffline)
        {
            if (!WhileOffline.TryRemove(group, out _)) continue;
            // Only that finding: a newer one stands.
            if (((ICollection<KeyValuePair<string, long>>)OutOfReach).Remove(new(group, since)))
                Log?.Invoke($"stream: the line is back, {group} is tried again");
        }
    }

    private readonly record struct Outcome(HttpResponseMessage? Answer, string? OutOfReach, Exception? Why);

    /// <summary>An answer nobody waits for any more.</summary>
    private static void DropWhenDone(Task<HttpResponseMessage?> late) => _ = late.ContinueWith(t =>
    {
        if (t.IsCompletedSuccessfully) t.Result?.Dispose();
        else _ = t.Exception;
    }, TaskScheduler.Default);

    /// <summary>The same link at its second server: "rr2---sn-b" for <c>mn=sn-a,sn-b</c> and <c>fvip=2</c>.</summary>
    internal static Uri? Second(Uri link)
    {
        string? groups = null, number = null;
        foreach (var part in link.Query.TrimStart('?').Split('&'))
        {
            if (part.StartsWith("mn=", StringComparison.Ordinal)) groups = Uri.UnescapeDataString(part[3..]);
            else if (part.StartsWith("fvip=", StringComparison.Ordinal)) number = part[5..];
        }
        return groups?.Split(',') is [_, { Length: > 0 } group, ..] && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && group.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? new UriBuilder(link) { Host = $"rr{n}---{group}.googlevideo.com" }.Uri : null;
    }

    /// <summary>No connection: the handler's own limit for connecting, or a refusal on the way.</summary>
    private static bool NotConnected(Exception e) => e is OperationCanceledException
        or HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError };

    private static Uri? Target(HttpResponseMessage answer) =>
        answer.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
        && answer.Headers.Location is { } location
        && location.IsAbsoluteUri && IsFileServer(location) ? location : null;

    private static bool IsFileServer(Uri url) => url.Scheme == Uri.UriSchemeHttps && url.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>"sn-2oh0j5-53" of "rr2---sn-2oh0j5-53.googlevideo.com": a group is in or out of reach as a whole.</summary>
    private static string Group(string host)
    {
        var name = host.Split('.')[0];
        var at = name.IndexOf("---", StringComparison.Ordinal);
        return at < 0 ? name : name[(at + 3)..];
    }

    private static bool IsOutOfReach(string group) =>
        OutOfReach.TryGetValue(group, out var since) && Environment.TickCount64 - since < RememberedFor.TotalMilliseconds;

    private static HttpRequestMessage Copy(HttpRequestMessage request, Uri url)
    {
        var copy = new HttpRequestMessage(request.Method, url) { Version = request.Version, VersionPolicy = request.VersionPolicy };
        foreach (var (name, values) in request.Headers) copy.Headers.TryAddWithoutValidation(name, values);
        return copy;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _rest.Dispose();
            _first.Dispose();
            _second.Dispose();
            foreach (var again in _again) again.Dispose();
        }
        base.Dispose(disposing);
    }
}
