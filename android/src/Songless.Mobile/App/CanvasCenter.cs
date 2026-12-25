using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using OpenMusic.Providers.YouTube.InnerTube;
using SkiaSharp;
using Songless.Devices;

namespace Songless.Mobile.App;

public sealed partial class MobileSettings
{
    /// <summary>A short loop of the song's video behind Now Playing (<c>playback.canvas</c>).</summary>
    public bool Canvas { get; set; } = true;
}

public sealed partial class AppModel
{
    private CanvasCenter? _canvases;

    public CanvasCenter Canvases => _canvases ??= new CanvasCenter(this);
}

/// <summary>Where a song's Canvas comes from: the core finds and cuts it (YouTubeMusicProvider.CanvasClipAsync), this gives
/// it the eyes to turn down still pictures, keeps the listener's own choices, and finds black bars. UI thread.
/// Windows: CanvasVideos.cs and CanvasPicture.cs.</summary>
public sealed class CanvasCenter
{
    private readonly AppModel _model;
    private bool _wired;

    public CanvasCenter(AppModel model)
    {
        _model = model;
        Choices = new CanvasChoices(Path.Combine(Platform.Current.DataDirectory, model.IsDemo ? "canvas-choices-demo.json" : "canvas-choices.json"));
    }

    /// <summary>Kept for good, beside the settings: a choice outlives the saved clip, which is cut again from it.</summary>
    public CanvasChoices Choices { get; }

    /// <summary>The newest 60 clips, about 250 MB at most.</summary>
    public static string Folder => Path.Combine(Platform.Current.CacheDirectory, "canvas");

    /// <summary>In the demo: a folder of videos in place of YouTube's; each song has one of them.</summary>
    public string? Mock { get; set; }

    /// <summary>Canvas was turned on or off, or a choice was made.</summary>
    public event Action? Changed;

    /// <summary>For the listener's other devices: the song, and the choice (null: back to automatic).</summary>
    public Action<string, JsonObject?>? ShareChoice { get; set; }
    /// <summary>A restored backup brought choices.</summary>
    public Action? ShareRestored { get; set; }

    public bool IsAvailable => Platform.Current.CanvasScreen is not null && (Mock is not null || _model.YouTube is not null);
    public bool IsOn => _model.Settings.Canvas && IsAvailable;

    public void Turn(bool on)
    {
        if (_model.Settings.Canvas == on) return;
        _model.Settings.Canvas = on;
        _model.Settings.Save();
        Changed?.Invoke();
    }

    // MARK: Finding

    private YouTubeMusicProvider? YouTube
    {
        get
        {
            if (_model.YouTube is not { } youtube || _wired) return _model.YouTube;
            _wired = true;
            youtube.CanvasLog = text => Log.Info(text);
            youtube.CanvasAfter = TimeSpan.FromSeconds(8);
            youtube.CanvasChoices = Choices;
            youtube.CanvasMayAsk = MayAskAsync;
            youtube.CanvasElsewhere = (song, choice, ct) => SongPacks.AskCanvasAsync(Packs, song, choice, ct);
            youtube.CanvasCheck = async (path, official, ct) => official ? null : await StillAsync(path, ct);
            youtube.CanvasStoryboardCheck = StoryboardAsync;
            youtube.CanvasTrim = (source, start, length, target, ct) => Task.Run(() => CanvasStretch.Write(source, start, length, target), ct);
            return youtube;
        }
    }

    /// <summary>The listener's other devices are asked before YouTube is.</summary>
    internal PackExchange? Packs { get; set; }

    /// <summary>The song's Canvas, or null: none, or off.</summary>
    public async Task<CanvasClip?> FindAsync(Track track, CancellationToken ct)
    {
        if (!IsOn) return null;
        // A file's Canvas is its match's; without one it is looked for by name. With Look Up Online off or in a Private Session
        // nobody is asked.
        if (OpenMusic.Core.Library.OwnShare.IsOwnOrFor(track))
        {
            switch (OwnCanvasOf(track))
            {
                case OpenMusic.Core.Library.OwnCanvas.None: return null;
                case OpenMusic.Core.Library.OwnCanvas.Saved: return Saved(track);
            }
            if (track.IsOwn && Choice(track) is null && _model.Own.MatchOf(track) is { Provider: ProviderId.YouTubeMusic } match) track = OpenMusic.Core.Library.OwnShare.StandIn(track, new OpenMusic.Core.Library.OwnMatch(match, false, 0)) ?? track;
        }
        if (Mock is not null)
        {
            await Task.Delay(600, CancellationToken.None);
            return Choice(track) is CanvasChoice.Off || MockOf(track.Id) is not { } file || ct.IsCancellationRequested ? null : new CanvasClip.File(file);
        }
        try
        {
            return YouTube is { } youtube ? await youtube.CanvasClipAsync(track, Folder, ct) : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception e)
        {
            Log.Error("canvas", e);
            return null;
        }
    }

    private OpenMusic.Core.Library.OwnCanvas OwnCanvasOf(Track track) => OpenMusic.Core.Library.OwnShare.Canvas(
        isChosen: Choice(track) is not null, hasArtist: track.Artists.Any(a => a.Name.Trim().Length > 0),
        // What stands in for a file has no match of its own: the file's counts.
        isRemoved: _model.Own.Links.HasNone(track.Chosen()), looksUp: _model.Settings.OwnLookup, isPrivate: _model.IsPrivateNow);

    /// <summary>For <see cref="YouTubeMusicProvider.CanvasMayAsk"/>: a lookup of one of the listener's files goes on only while
    /// such things may be asked. On any thread; matches are read on the UI thread.</summary>
    private async Task<bool> MayAskAsync(string song)
    {
        if (!song.StartsWith(OpenMusic.Core.Library.OwnSong.IdPrefix, StringComparison.Ordinal)) return true;
        // Without an artist no lookup would have begun.
        var file = new Track { Provider = ProviderId.Local, ProviderID = song[OpenMusic.Core.Library.OwnSong.IdPrefix.Length..], Title = "", Artists = [new ArtistRef(null, "?")] };
        return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => OwnCanvasOf(file) == OpenMusic.Core.Library.OwnCanvas.Look);
    }

    /// <summary>The one that is on this phone already (the match's, saved with its download, counts too); nobody is asked.</summary>
    private CanvasClip? Saved(Track track) =>
        Mock is not null ? null : YouTube?.SavedCanvas(YouTubeMusicProvider.CanvasKey(track), Folder) is { } saved ? new CanvasClip.File(saved.Path)
        : Choice(track) is null && _model.Downloads.Store.CanvasPath(track) is { } path ? new CanvasClip.File(path) : null;

    private string? MockOf(string id)
    {
        var files = Directory.Exists(Mock) ? Directory.GetFiles(Mock, "*.mp4").Order(StringComparer.Ordinal).ToList() : [];
        return files.Count == 0 ? null : files[id.Sum(c => c) % files.Count];
    }

    public Task<IReadOnlyList<Track>> SearchAsync(string query) =>
        Mock is not null ? _model.Provider(ProviderId.YouTubeMusic)!.SearchAsync(query.Split(' ')[0], SearchScope.Songs).ContinueWith(t => (IReadOnlyList<Track>)t.Result.Tracks, TaskScheduler.Default)
        : YouTube?.SearchCanvasVideosAsync(query) ?? Task.FromResult<IReadOnlyList<Track>>([]);

    public Task<CanvasSource> SourceAsync(string videoId, CancellationToken ct) =>
        MockOf(videoId) is { } file ? Task.FromResult(new CanvasSource(videoId, 20, new Uri(file), "", null))
        : YouTube?.CanvasSourceAsync(videoId, ct) ?? throw new InvalidOperationException("no YouTube");

    /// <summary>Cuts the chosen stretch, so it is there at once, and remembers the choice.</summary>
    public async Task UseAsync(CanvasChoice.Video choice, CanvasSource source, Track track)
    {
        if (Mock is null) await YouTube!.CutChosenCanvasAsync(choice, Folder, source);
        Choose(choice, track);
    }

    /// <summary>One of the listener's files has another match: the clip found with the one before goes.</summary>
    internal void MatchChanged(string id)
    {
        YouTubeMusicProvider.ForgetCanvas(id, Folder);
        if (_model.Player.Current is { } now && YouTubeMusicProvider.CanvasKey(now) == id) Changed?.Invoke();
    }

    // MARK: Choices

    public CanvasChoice? Choice(Track track) => Choices.Choice(YouTubeMusicProvider.CanvasKey(track));

    public void Choose(CanvasChoice? choice, Track track)
    {
        var song = YouTubeMusicProvider.CanvasKey(track);
        if (!Choices.Set(choice, song))
        {
            Log.Info("canvas: the file with the choices can't be read or written now");
            _model.Show(L.T("The Canvas couldn't be saved. Try again."), "exclamationmark.triangle");
            return;
        }
        ShareChoice?.Invoke(song, choice is null ? null : Json(new() { [song] = choice }).GetValueOrDefault(song));
        _model.Show(L.T(choice switch { CanvasChoice.Video => "Canvas set", CanvasChoice.Off => "No Canvas for this song", _ => "Automatic Canvas" }),
            choice switch { CanvasChoice.Video => "film", CanvasChoice.Off => "video.slash", _ => "wand.and.stars" });
        Changed?.Invoke();
    }

    /// <summary>As a backup and the other devices carry them: each song's JSON as the iPhone writes it.</summary>
    public Dictionary<string, JsonObject> Saved() => Json(Choices.All);

    private static Dictionary<string, JsonObject> Json(Dictionary<string, CanvasChoice> choices) =>
        (JsonNode.Parse(CanvasChoices.Encode(choices)) as JsonObject ?? []).Where(p => p.Value is JsonObject)
            .ToDictionary(p => p.Key, p => (JsonObject)p.Value!.DeepClone(), StringComparer.Ordinal);

    private static Dictionary<string, CanvasChoice> Read(IEnumerable<KeyValuePair<string, JsonObject?>> choices) =>
        CanvasChoices.Decode(Encoding.UTF8.GetBytes(new JsonObject(choices.Where(p => p.Value is not null).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value!.DeepClone()))).ToJsonString()));

    /// <summary>Whether this version knows this kind of choice.</summary>
    public static bool IsReadable(JsonObject choice) => Read([KeyValuePair.Create("x", (JsonObject?)choice)]).Count == 1;

    /// <summary>Out of a backup: they join what is here.</summary>
    public void Restore(IReadOnlyDictionary<string, JsonObject> choices)
    {
        if (choices.Count == 0 || Choices.Merge(Read(choices.Select(p => KeyValuePair.Create(p.Key, (JsonObject?)p.Value)))) == 0) return;
        ShareRestored?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Made on another device; null: back to automatic there.</summary>
    public void Take(IReadOnlyDictionary<string, JsonObject?> choices)
    {
        Choices.Merge(Read(choices));
        foreach (var (song, choice) in choices)
            if (choice is null) Choices.Set(null, song);
        Log.Info($"canvas: {choices.Count} choices from another device");
        Changed?.Invoke();
    }

    // MARK: Looking at the picture

    /// <summary>Why a saved clip makes no Canvas (black, or one picture all along), or null.</summary>
    private static async Task<string?> StillAsync(string path, CancellationToken ct)
    {
        try
        {
            var frames = await Platform.Current.FramesAsync(path, length => length < 1 ? [] : [.. Enumerable.Range(0, 4).Select(i => 0.4 + (length - 0.8) * i / 3)],
                (_, _) => (CanvasStill.FrameWidth, CanvasStill.FrameHeight), ct);
            return CanvasStill.Clip([.. frames.Select(f => f.Gray)]);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info($"canvas: couldn't compare frames ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    /// <summary>The same by a video's scrub thumbnails, before anything of it is cut.</summary>
    private static async Task<string?> StoryboardAsync(CanvasStoryboard board, CancellationToken ct)
    {
        try
        {
            if (board.Sheets.Count == 0) return null;
            using var sheet = SKBitmap.Decode(await SheetAsync(board.Sheets[0], ct));
            return sheet is null ? null : CanvasStill.Storyboard(Gray(sheet), sheet.Width, sheet.Height, board.Width, board.Height, board.Columns, board.Rows, board.Count);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Log.Info($"canvas: no scrub thumbnails ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>A sheet of scrub thumbnails.</summary>
    public static async Task<byte[]> SheetAsync(Uri url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", InnerTubeProfile.VisionOS.UserAgent);
        using var answer = await Http.SendAsync(request, ct);
        answer.EnsureSuccessStatusCode();
        return await answer.Content.ReadAsByteArrayAsync(ct);
    }

    private static byte[] Gray(SKBitmap picture)
    {
        var pixels = picture.Pixels;
        var gray = new byte[pixels.Length];
        for (var i = 0; i < gray.Length; i++) gray[i] = (byte)((pixels[i].Red * 299 + pixels[i].Green * 587 + pixels[i].Blue * 114) / 1000);
        return gray;
    }

    private readonly Dictionary<string, CanvasLetterbox.Box?> _bars = [];

    /// <summary>The black bars burnt into a saved clip, from three of its pictures: a band counts only where it is dark in
    /// all of them.</summary>
    public async Task<CanvasLetterbox.Box?> BarsAsync(string path, CancellationToken ct)
    {
        if (_bars.TryGetValue(path, out var known)) return known;
        try
        {
            var frames = await Platform.Current.FramesAsync(path, length => [0.5, length / 2, Math.Max(0, length - 0.5)],
                (w, h) => (360, Math.Max(16, (int)Math.Round(360.0 * h / Math.Max(1, w)))), ct);
            return _bars[path] = CanvasLetterbox.Combine([.. frames.Select(f => CanvasLetterbox.Frame(f.Brightest ?? f.Gray, f.Width, f.Height))]);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info($"canvas: couldn't look for black bars ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }
}

/// <summary>Which stretch of a saved clip plays. A chosen Canvas is saved as the whole segments that cover it, which begin a
/// little before it; cutting them to the picture would mean to encode them anew. So the stretch is written behind the video,
/// in a box of the kind every MP4 reader skips.</summary>
public static class CanvasStretch
{
    private const int Size = 40;
    private static ReadOnlySpan<byte> Head => "freeSongless.stretch"u8; // 4 + 16

    public static void Write(string source, double start, double length, string target)
    {
        File.Copy(source, target, overwrite: true);
        Span<byte> box = stackalloc byte[Size];
        BinaryPrimitives.WriteInt32BigEndian(box, Size);
        Head.CopyTo(box[4..]);
        BinaryPrimitives.WriteDoubleBigEndian(box[24..], start);
        BinaryPrimitives.WriteDoubleBigEndian(box[32..], length);
        using var file = new FileStream(target, FileMode.Append);
        file.Write(box);
    }

    /// <summary>Null: all of it.</summary>
    public static (double Start, double Length)? Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length < Size) return null;
            file.Seek(-Size, SeekOrigin.End);
            Span<byte> box = stackalloc byte[Size];
            file.ReadExactly(box);
            if (BinaryPrimitives.ReadInt32BigEndian(box) != Size || !box.Slice(4, Head.Length).SequenceEqual(Head)) return null;
            var (start, length) = (BinaryPrimitives.ReadDoubleBigEndian(box[24..]), BinaryPrimitives.ReadDoubleBigEndian(box[32..]));
            return start >= 0 && length is >= 1 and < 60 ? (start, length) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
