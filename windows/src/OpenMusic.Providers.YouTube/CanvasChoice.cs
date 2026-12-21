using System.Globalization;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Providers.YouTube.InnerTube;

namespace OpenMusic.Providers.YouTube;

/// <summary>The listener's own Canvas for a song, chosen in Now Playing (Swift <c>CanvasChoice</c>): a stretch of a video
/// they picked, or none at all (<see cref="Off"/>).</summary>
public abstract record CanvasChoice
{
    private CanvasChoice() { }

    public sealed record Off : CanvasChoice;

    /// <summary><paramref name="Start"/> and <paramref name="Length"/> in seconds of the video; <paramref name="Pan"/> from
    /// −1 (left edge) to 1 (right edge) is where the portrait slice of a landscape video sits, 0 in the middle.</summary>
    public sealed record Video(string Id, double Start, double Length, double Pan) : CanvasChoice;
}

/// <summary>
/// The chosen Canvases, per song (the song as chosen, a stand-in's original), kept for good in one JSON file: a choice
/// outlives the cached clip, which is cut again from it (Swift <c>CanvasChoices</c>, UserDefaults <c>canvas.choices.v1</c>).
/// The file holds what Swift's JSONEncoder writes for <c>[String: CanvasChoice]</c>: <c>{"song":{"off":{}}}</c> or
/// <c>{"song":{"video":{"id":…,"start":…,"length":…,"pan":…}}}</c>.
/// </summary>
public sealed class CanvasChoices(string path)
{
    public const string DefaultsKey = "canvas.choices.v1";
    private static readonly Lock Gate = new();

    public string Path { get; } = path;

    public CanvasChoice? Choice(string song)
    {
        lock (Gate) return Read()?.GetValueOrDefault(song);
    }

    /// <summary>Sets (or, null, forgets: back to automatic) the song's choice. False (and nothing changed) when the file can't
    /// be read or written now: without the other choices it isn't written.</summary>
    public bool Set(CanvasChoice? choice, string song)
    {
        lock (Gate)
        {
            if (Read(tries: 4) is not { } all) return false;
            if (choice is null) all.Remove(song);
            else all[song] = choice;
            return Write(all);
        }
    }

    /// <summary>Every choice, by song (for a backup).</summary>
    public Dictionary<string, CanvasChoice> All
    {
        get { lock (Gate) return Read() ?? new(StringComparer.Ordinal); }
    }

    /// <summary>A restored backup's choices join the ones here, and win for the same song. Returns how many are new or
    /// different.</summary>
    public int Merge(IReadOnlyDictionary<string, CanvasChoice> restored)
    {
        lock (Gate)
        {
            if (Read(tries: 4) is not { } all) return 0;
            var changed = 0;
            foreach (var (song, choice) in restored)
            {
                if (all.TryGetValue(song, out var known) && known == choice) continue;
                all[song] = choice;
                changed++;
            }
            return changed > 0 && Write(all) ? changed : 0;
        }
    }

    /// <summary>Null when the file can't be read: that isn't the same as no choices. <paramref name="tries"/>: a backup program
    /// or a virus scanner holds it only for a moment.</summary>
    private Dictionary<string, CanvasChoice>? Read(int tries = 1)
    {
        while (true)
        {
            try
            {
                return File.Exists(Path) ? Decode(File.ReadAllBytes(Path)) : new(StringComparer.Ordinal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (--tries <= 0) return null;
                Thread.Sleep(40);
            }
        }
    }

    private bool Write(Dictionary<string, CanvasChoice> all)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllBytes(Path, Encode(all));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static byte[] Encode(IReadOnlyDictionary<string, CanvasChoice> choices)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            foreach (var (song, choice) in choices)
            {
                w.WriteStartObject(song);
                switch (choice)
                {
                    case CanvasChoice.Video v:
                        w.WriteStartObject("video");
                        w.WriteString("id", v.Id);
                        w.WriteNumber("start", v.Start);
                        w.WriteNumber("length", v.Length);
                        w.WriteNumber("pan", v.Pan);
                        w.WriteEndObject();
                        break;
                    default:
                        w.WriteStartObject("off");
                        w.WriteEndObject();
                        break;
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>What <see cref="Encode"/> (or Swift) wrote; entries it can't read are left out.</summary>
    public static Dictionary<string, CanvasChoice> Decode(ReadOnlySpan<byte> json)
    {
        var all = new Dictionary<string, CanvasChoice>(StringComparer.Ordinal);
        try
        {
            var reader = new Utf8JsonReader(json);
            using var doc = JsonDocument.ParseValue(ref reader);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return all;
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                if (entry.Value.TryGetProperty("off", out _)) all[entry.Name] = new CanvasChoice.Off();
                else if (entry.Value.TryGetProperty("video", out var v) && v.ValueKind == JsonValueKind.Object
                         && v.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                         && Number(v, "start", 1_000_000) is { } s && Number(v, "length", 1_000_000) is { } l)
                    all[entry.Name] = new CanvasChoice.Video(id.GetString()!, s, l, Number(v, "pan", 1000) ?? 0);
            }
        }
        catch (JsonException)
        {
        }
        return all;
    }

    /// <summary>A number a video can have. Another device or an edited backup may say anything.</summary>
    private static double? Number(JsonElement video, string name, double below) =>
        video.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && Math.Abs(number) < below
            ? number : null;
}

/// <summary>A video's scrub-preview thumbnails: sprite sheets of small frames, a few seconds apart over the whole video
/// (Swift <c>CanvasStoryboard</c>).</summary>
public sealed record CanvasStoryboard(int Width, int Height, int Count, int Columns, int Rows, double Interval, IReadOnlyList<Uri> Sheets)
{
    /// <summary>From <c>storyboards.playerStoryboardSpecRenderer.spec</c>: <c>base|w#h#count#cols#rows#ms#name#sigh|…</c> per
    /// level, the sharpest last. Takes the sharpest level that needs at most <paramref name="maxSheets"/> sheets.</summary>
    public static CanvasStoryboard? Parse(string spec, double length, int maxSheets = 6)
    {
        var parts = spec.Split('|');
        if (parts.Length < 2) return null;
        CanvasStoryboard? chosen = null;
        for (var level = 0; level < parts.Length - 1; level++)
        {
            var f = parts[level + 1].Split('#');
            if (f.Length < 8 || !int.TryParse(f[0], out var w) || !int.TryParse(f[1], out var h) || !int.TryParse(f[2], out var count)
                || !int.TryParse(f[3], out var cols) || !int.TryParse(f[4], out var rows) || w <= 0 || h <= 0 || count <= 0 || cols <= 0 || rows <= 0) continue;
            var perSheet = cols * rows;
            var sheetCount = (count + perSheet - 1) / perSheet;
            if (sheetCount > maxSheets && chosen is not null) continue;
            var urls = new List<Uri>();
            for (var i = 0; i < sheetCount; i++)
            {
                var name = f[6].Replace("$M", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                var raw = parts[0].Replace("$L", level.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("$N", name, StringComparison.Ordinal) + "&sigh=" + f[7];
                if (Uri.TryCreate(raw, UriKind.Absolute, out var url)) urls.Add(url);
            }
            var ms = double.TryParse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ? m : 0;
            chosen = new CanvasStoryboard(w, h, count, cols, rows, ms > 0 ? ms / 1000 : Math.Max(1, length / count), urls);
        }
        return chosen;
    }

    /// <summary>Where the thumbnail nearest <paramref name="time"/> sits: which sheet, and the cell's rectangle in it (pixels).</summary>
    public (int Sheet, int X, int Y, int Width, int Height) Cell(double time)
    {
        var index = Math.Max(0, Math.Min(Count - 1, (int)(time / Interval)));
        var perSheet = Columns * Rows;
        var cell = index % perSheet;
        return (index / perSheet, cell % Columns * Width, cell / Columns * Height, Width, Height);
    }
}

/// <summary>What the Canvas editor needs of a video: a light stream to preview, the stream to cut from, its length and
/// its thumbnails. Its links last a few hours (Swift <c>CanvasSource</c>).</summary>
public sealed record CanvasSource(string VideoId, double Length, Uri PreviewUrl, string UserAgent, CanvasStoryboard? Storyboard)
{
    internal Playback.PlayerInfo.Format? Format { get; init; }
}

public sealed partial class YouTubeMusicProvider
{
    /// <summary>The listener's chosen Canvases (set by the app); without it every song's Canvas is automatic.</summary>
    public CanvasChoices? CanvasChoices { get; set; }

    /// <summary>Cuts the exact stretch out of the segments saved for a chosen Canvas: (saved file, where the stretch starts in
    /// it, its length, the file to write). Set by the app, which can edit video; without it the segments are kept as they are.</summary>
    public Func<string, double, double, string, CancellationToken, Task>? CanvasTrim { get; set; }

    /// <summary>The song a Canvas belongs to: a stand-in's original, else the song itself.</summary>
    public static string CanvasKey(Track track) => track.Extra.GetValueOrDefault("substituteFor") ?? track.Id;

    /// <summary>The song and the copy of it that is heard (a stand-in's own id after its original's; the song itself twice):
    /// what the whole music video is lined up and fine-tuned with, as every copy has its own intro and length. The loop
    /// stays with <see cref="CanvasKey"/>. Always two parts, so the keys of before, the original's alone whatever copy was
    /// heard then, are never taken for these.</summary>
    public static string CanvasHeardKey(Track track) => CanvasKey(track) + "|" + track.Id;

    /// <summary>Where a chosen stretch is kept: one file per video, stretch and slice.</summary>
    public static string ChosenFile(string folder, CanvasChoice.Video v) => System.IO.Path.Combine(folder,
        FormattableString.Invariant($"{v.Id}-{(int)Math.Round(v.Start * 10)}-{(int)Math.Round(v.Length * 10)}-{(int)Math.Round(v.Pan * 100)}.mp4"));

    /// <summary>Videos for the Canvas chooser: playable videos, no podcast episodes.</summary>
    public async Task<IReadOnlyList<Track>> SearchCanvasVideosAsync(string query, CancellationToken ct = default)
    {
        var found = await Client.SearchVideosAsync(query, ct).ConfigureAwait(false);
        return found.Where(t => t.IsPlayable && t.Extra.GetValueOrDefault("musicVideoType") != "MUSIC_VIDEO_TYPE_PODCAST_EPISODE").ToList();
    }

    /// <summary>One player request for the editor.</summary>
    public async Task<CanvasSource> CanvasSourceAsync(string videoId, CancellationToken ct = default)
    {
        var info = await Client.PlayerAsync(videoId, InnerTubeProfile.VisionOS, ct).ConfigureAwait(false);
        if (info.Status != "OK") throw ProviderException.Unplayable(info.Reason ?? info.Status);
        var videos = info.Formats.Where(f => f.MimeType.StartsWith("video/mp4", StringComparison.Ordinal) && f.MimeType.Contains("avc1", StringComparison.Ordinal)
                                             && f.Url is not null && !f.IsCiphered).ToList();
        var format = new[] { 137, 136 }.Select(itag => videos.FirstOrDefault(v => v.Itag == itag)).FirstOrDefault(v => v is not null)
                     ?? videos.OrderByDescending(v => v.Bitrate).FirstOrDefault()
                     ?? throw ProviderException.Unplayable("no H.264 video");
        // 720p or less: quick to seek in while choosing.
        var preview = new[] { 136, 298, 135, 134 }.Select(itag => videos.FirstOrDefault(v => v.Itag == itag)).FirstOrDefault(v => v is not null) ?? format;
        var length = info.LengthSeconds ?? 180;
        return new CanvasSource(videoId, length, preview.Url!, InnerTubeProfile.VisionOS.UserAgent,
            info.StoryboardSpec is { } spec ? CanvasStoryboard.Parse(spec, length) : null) { Format = format };
    }

    /// <summary>
    /// Cuts a chosen stretch and returns the file (Swift <c>cutChosenCanvas</c>): only the segments that cover it are
    /// downloaded, then <see cref="CanvasTrim"/> cuts the exact stretch. The slice (<see cref="CanvasChoice.Video.Pan"/>) is
    /// applied where the clip is shown. With no <paramref name="source"/>, asks YouTube for the video first (a choice
    /// whose clip was cleared from the cache).
    /// </summary>
    public async Task<string> CutChosenCanvasAsync(CanvasChoice.Video choice, string folder, CanvasSource? source, CancellationToken ct = default)
    {
        var file = ChosenFile(folder, choice);
        if (System.IO.File.Exists(file)) return file;
        source ??= await CanvasSourceAsync(choice.Id, ct).ConfigureAwait(false);
        if (source.Format is not { Url: { } url } format || format.InitRange is not { } init || format.IndexRange is not { } sidx)
            throw ProviderException.Unplayable("no video segments");
        Directory.CreateDirectory(folder);
        var partial = System.IO.Path.Combine(folder, choice.Id + ".choice.part.mp4");
        var staged = System.IO.Path.Combine(folder, choice.Id + ".choice.mp4");
        var trim = CanvasTrim;
        // Not tied to the editor: closing it while it cuts still saves the clip.
        await Task.Run(async () =>
        {
            try
            {
                var (_, offset) = await CanvasSegments.SaveRangeAsync(url, source.UserAgent, init, sidx, choice.Start, choice.Length + 0.5, partial, CancellationToken.None).ConfigureAwait(false);
                var trimmed = false;
                if (trim is not null)
                {
                    try
                    {
                        await trim(partial, offset, choice.Length, staged, CancellationToken.None).ConfigureAwait(false);
                        trimmed = System.IO.File.Exists(staged);
                    }
                    catch (Exception e)
                    {
                        Diag($"trimming the chosen Canvas {choice.Id} failed ({e.Message}), keeping its segments");
                    }
                }
                System.IO.File.Move(trimmed ? staged : partial, file, overwrite: true);
                Trim(folder);
            }
            finally
            {
                try { System.IO.File.Delete(partial); } catch (IOException) { }
                try { System.IO.File.Delete(staged); } catch (IOException) { }
            }
        }, CancellationToken.None).WaitAsync(ct).ConfigureAwait(false);
        Diag(FormattableString.Invariant($"cut chosen {choice.Id} from {(int)choice.Start} s, {(int)choice.Length} s, slice {choice.Pan:F2}"));
        return file;
    }
}
