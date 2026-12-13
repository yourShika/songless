using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.Providers.SoundCloud;

/// <summary>Looks at the waveforms of long songs for uploads that hold the same song several times
/// (<see cref="LoopedUploads"/>): right away for one that is about to play, in the background for those in lists.</summary>
internal sealed class LoopCheck(HttpMessageHandler? handler, Action<string>? log) : IDisposable
{
    private readonly HttpClient _http = handler is null ? new HttpClient() { Timeout = TimeSpan.FromSeconds(15) } : new HttpClient(handler, disposeHandler: false);
    private readonly SemaphoreSlim _few = new(2);
    private readonly Lock _gate = new();
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);

    public static string IdOf(SCTrack t) => $"{ProviderId.SoundCloud.RawValue()}:{t.Id}";

    /// <summary>The song's length as it is played: one pass of a looped one.</summary>
    public static double? LengthOf(SCTrack t) => LoopedUploads.Shared.Pass(IdOf(t)) ?? (t.FullDuration ?? t.Duration) / 1000.0;

    private static bool IsOpen(SCTrack t) =>
        t.WaveformUrl is not null && LoopedUploads.MayLoop((t.FullDuration ?? t.Duration) / 1000.0, t.Title) && !LoopedUploads.Shared.Knows(IdOf(t));

    /// <summary>A song of a list, whenever there is time.</summary>
    public async void Later(SCTrack t)
    {
        if (!IsOpen(t)) return;
        lock (_gate) if (!_asked.Add(t.Id)) return;
        await _few.WaitAsync().ConfigureAwait(false);
        try { await LookAsync(t, CancellationToken.None).ConfigureAwait(false); }
        finally { _few.Release(); }
    }

    /// <summary>The song that plays next. Without an answer within a few seconds it plays as it is.</summary>
    public async Task NowAsync(SCTrack t, CancellationToken ct)
    {
        if (!IsOpen(t)) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        await LookAsync(t, limit.Token).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    private async Task LookAsync(SCTrack t, CancellationToken ct)
    {
        try
        {
            var body = await _http.GetByteArrayAsync(t.WaveformUrl!.Replace(".png", ".json", StringComparison.Ordinal), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("samples", out var list) || list.ValueKind != JsonValueKind.Array) return;
            List<int> samples = [.. list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number).Select(v => (int)v.GetDouble())];
            var length = (t.FullDuration ?? t.Duration) / 1000.0 ?? 0;
            var pass = LoopedUploads.PassOf(samples, length);
            if (pass is { } one) log?.Invoke(FormattableString.Invariant($"soundcloud: {t.Id} holds its song {length / one:F0} times, {one:F1} s each"));
            LoopedUploads.Shared.Put(IdOf(t), pass);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or UriFormatException or InvalidOperationException)
        {
            log?.Invoke($"soundcloud: no waveform for {t.Id} ({e.GetType().Name})");
        }
    }

    public void Dispose() => _http.Dispose();
}
