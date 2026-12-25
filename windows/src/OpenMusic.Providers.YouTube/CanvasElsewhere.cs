using System.Text.RegularExpressions;
using OpenMusic.Core;

namespace OpenMusic.Providers.YouTube;

/// <summary>A Canvas another of the listener's devices has cut.</summary>
/// <param name="VideoId">The video it is from.</param>
/// <param name="Start">Where the chosen stretch begins in <paramref name="Video"/>, when there is more than that in it.</param>
public sealed record CanvasPiece(string VideoId, byte[] Video, double? Start = null, double? Length = null);

public sealed partial class YouTubeMusicProvider
{
    /// <summary>More isn't taken or given (8 s of 1080p is about 4 MB).</summary>
    public const long MaxCanvasBytes = 48 * 1024 * 1024;

    /// <summary>Asks the listener's other devices for a song's Canvas before YouTube is: the song (<see cref="CanvasKey"/>) and
    /// the name of the chosen stretch (null: the one Songless finds). Set by the app.</summary>
    public Func<string, string?, CancellationToken, Task<CanvasPiece?>>? CanvasElsewhere { get; set; }

    /// <summary>A chosen stretch's name, the same on every device.</summary>
    public static string ChoiceName(CanvasChoice.Video video) => Path.GetFileNameWithoutExtension(ChosenFile("", video));

    /// <summary>The song's Canvas as it is saved here, for another device: its file, its video, and the name of the stretch when
    /// the listener chose it. Null when there is none, or it has to be looked for.</summary>
    public (string Path, string VideoId, string? Choice)? SavedCanvas(string song, string folder)
    {
        switch (CanvasChoices?.Choice(song))
        {
            case CanvasChoice.Off:
                return null;
            case CanvasChoice.Video video:
                var chosen = ChosenFile(folder, video);
                return System.IO.File.Exists(chosen) ? (chosen, video.Id, ChoiceName(video)) : null;
        }
        if (new CanvasIndex(Path.Combine(folder, "index.json")).VideoId(song) is not { } id || !IsVideoId(id)) return null;
        // Not one whose picture is still to be looked at.
        if (CanvasCheck is not null && new CanvasIndex(Path.Combine(folder, "text-checked.json")).VideoId(id) != "ok") return null;
        var file = Path.Combine(folder, id + ".mp4");
        return System.IO.File.Exists(file) ? (file, id, null) : null;
    }

    /// <summary>The clip Songless found for a song isn't its any more (one of the listener's files got another match): the next
    /// play looks again. A chosen one stays.</summary>
    public static void ForgetCanvas(string song, string folder)
    {
        new CanvasIndex(Path.Combine(folder, "index.json")).Forget(song);
        new CanvasIndex(Path.Combine(folder, "misses-3.json")).Forget(song);
    }

    private static bool IsVideoId(string id) => VideoIdPattern().IsMatch(id);

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdPattern();

    /// <summary>The clip from another device, saved as if it had been cut here.</summary>
    private async Task<CanvasClip?> CanvasFromElsewhereAsync(Track track, string key, CanvasChoice.Video? chosen, string folder, CancellationToken ct)
    {
        if (CanvasElsewhere is not { } ask || !await StillMayAskAsync(track, ct).ConfigureAwait(false)) return null;
        var partial = Path.Combine(folder, $"elsewhere-{Guid.NewGuid():N}.part.mp4");
        try
        {
            if (await ask(key, chosen is null ? null : ChoiceName(chosen), ct).ConfigureAwait(false) is not { } piece) return null;
            if (!IsVideoId(piece.VideoId) || chosen is not null && piece.VideoId != chosen.Id || piece.Video.Length is < 1000 or > (int)MaxCanvasBytes
                || !piece.Video.AsSpan(4, 4).SequenceEqual("ftyp"u8)) return null;
            var known = new CanvasIndex(Path.Combine(folder, "text-checked.json")).VideoId(piece.VideoId);
            if (chosen is null && known is not (null or "ok")) return null;
            var path = chosen is null ? Path.Combine(folder, piece.VideoId + ".mp4") : ChosenFile(folder, chosen);
            Directory.CreateDirectory(folder);
            await System.IO.File.WriteAllBytesAsync(partial, piece.Video, ct).ConfigureAwait(false);
            if (chosen is not null && piece is { Start: { } start, Length: { } length })
            {
                if (CanvasTrim is not { } trim) return null;
                await trim(partial, start, length, path, ct).ConfigureAwait(false);
            }
            else System.IO.File.Move(partial, path, overwrite: true);
            if (chosen is null)
            {
                new CanvasIndex(Path.Combine(folder, "index.json")).Remember(piece.VideoId, key);
                // It was looked at there.
                new CanvasIndex(Path.Combine(folder, "text-checked.json")).Remember("ok", piece.VideoId);
            }
            Trim(folder);
            Diag($"{track.Title}: the clip of {piece.VideoId} came from another device");
            return new CanvasClip.File(path);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Diag($"{track.Title}: no clip from another device ({e.GetType().Name})");
            return null;
        }
        finally
        {
            try { System.IO.File.Delete(partial); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
