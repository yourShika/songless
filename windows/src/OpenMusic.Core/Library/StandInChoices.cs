using System.Text.Json;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

/// <summary>
/// The copy the listener chose to stand in for a song (Now Playing's version picker), by the song's id (the original's, a
/// stand-in's <c>Extra["substituteFor"]</c>): it plays instead of the one <c>SongMatcher</c> picks, without a search. Kept
/// for good in one JSON file, at most 500 (Swift <c>StandInChoices</c>, UserDefaults <c>standIn.choices.v1</c>, the same
/// JSON: <c>{"spotify:…": &lt;Track&gt;}</c>).
/// </summary>
public sealed class StandInChoices(string path)
{
    private const int Limit = 500;
    private readonly Lock _gate = new();

    public string Path { get; } = path;

    public Track? Choice(string song)
    {
        lock (_gate) return Read()?.GetValueOrDefault(song);
    }

    /// <summary>The same, null when that copy is one of <paramref name="refused"/>: it didn't play, so another one is looked
    /// for (<see cref="PlayerController.RefusedCopies"/>).</summary>
    public Track? Choice(string song, IReadOnlySet<string>? refused) => Choice(song) is { } copy && refused?.Contains(copy.Id) != true ? copy : null;

    /// <summary>Every choice, read once: for whoever asks about many songs.</summary>
    public IReadOnlyDictionary<string, Track> All()
    {
        lock (_gate) return Read() ?? [];
    }

    /// <summary>Sets the song's copy, or with null forgets it (back to the one found by itself). False (and nothing
    /// changed) when the file can't be read or written now.</summary>
    public bool Set(Track? copy, string song)
    {
        lock (_gate)
        {
            if (Read() is not { } all) return false;
            if (copy is null) all.Remove(song);
            else all[song] = copy;
            // Plenty; the oldest choices aren't known, so any go (they are found again by themselves).
            while (all.Count > Limit && all.Keys.FirstOrDefault(k => k != song) is { } any) all.Remove(any);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var temp = Path + ".tmp";
                File.WriteAllText(temp, OpenMusicJson.Serialize(all, OpenMusicJsonContext.Default.DictionaryStringTrack));
                File.Move(temp, Path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Null when the file can't be read now: that isn't the same as no choices. A file that doesn't decode is
    /// no choices (they are only a preference).</summary>
    private Dictionary<string, Track>? Read()
    {
        try
        {
            if (!File.Exists(Path)) return new(StringComparer.Ordinal);
            var all = OpenMusicJson.Deserialize(File.ReadAllText(Path), OpenMusicJsonContext.Default.DictionaryStringTrack);
            return all is null ? new(StringComparer.Ordinal) : new(all, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Stand-ins: another service's copy of a song playing for it (Swift: <c>StandInMatch.standIn</c>,
/// <c>versionLabel</c>).</summary>
public static class StandIns
{
    /// <summary><paramref name="copy"/> as the stand-in for <paramref name="song"/>: the song's title and cover with the
    /// copy's id, artists and album, marked with <c>substituteFor</c>/<c>substituteFrom</c> (so Now Playing says where it
    /// comes from, and downloads and Canvas stay with the original) and <c>substituteTitle</c>, the copy's own title (so Now
    /// Playing shows which version plays).</summary>
    public static Track StandIn(Track copy, Track song)
    {
        var extra = new Dictionary<string, string>(copy.Extra);
        if (song.Extra.TryGetValue("substituteFor", out var original))
        {
            // Another copy for a song already standing in: its original stays, with its page.
            extra.Remove("url");
            extra.Remove("webURL");
            if (song.Extra.TryGetValue("webURL", out var page)) extra["webURL"] = page;
            extra["substituteFor"] = original;
            extra["substituteFrom"] = song.Extra.GetValueOrDefault("substituteFrom") ?? song.Provider.RawValue();
        }
        else
        {
            WebLinks.SharedAs(song, extra);
            extra["substituteFor"] = song.Id;
            extra["substituteFrom"] = song.Provider.RawValue();
        }
        extra["substituteTitle"] = copy.Title;
        return new Track
        {
            ProviderID = copy.ProviderID, Provider = copy.Provider, Title = song.Title,
            Artists = copy.Artists.Count == 0 ? [.. song.Artists.Select(a => new ArtistRef(null, a.Name))] : copy.Artists,
            Album = copy.Album, Duration = copy.Duration ?? song.Duration, Artwork = song.Artwork ?? copy.Artwork,
            IsExplicit = song.IsExplicit, IsPlayable = true, Extra = extra,
        };
    }

    /// <summary>The words on Now Playing's version mark for a stand-in: the versions of the copy that plays ("Live",
    /// "Remix"; its channel and its album may say so, too), null for none (the original recording).</summary>
    /// <param name="song">The song it plays for (<see cref="PlayerController.SongFor"/>), whose own names don't count.</param>
    public static string? VersionLabel(Track standIn, Track song) =>
        StandInRules.Labels(standIn, song) is { Count: > 0 } labels ? string.Join(" · ", labels) : null;

    /// <summary>The song a stand-in plays for, as far as the copy tells: its id, title and cover. Its artist and length are
    /// taken from the copy only when that is the artist's own song of the same kind, else its artist from the titles. Null when
    /// <paramref name="standIn"/> isn't a copy.</summary>
    public static Track? SongOf(Track standIn)
    {
        var chosen = SmartDownloads.Chosen(standIn);
        if (chosen.Id == standIn.Id) return null;
        var artist = SongMatching.Cut(chosen.Title) is var (before, after) && !SongMatching.IsNote(after) ? before.Trim()
            : StandInRules.ArtistIn(standIn, chosen.Title) ?? "";
        var bare = chosen with { Artists = artist.Length > 0 ? [new ArtistRef(null, artist)] : [], Album = null, Duration = null };
        return StandInRules.IsSameKind(standIn, bare) && !StandInRules.IsUpload(standIn) ? chosen : bare;
    }

    /// <summary>Whether a saved copy is another recording than its song. When it can't be told, as the copy's own title isn't
    /// known, it isn't.</summary>
    /// <param name="song">The song in full, when that was saved too.</param>
    public static bool HoldsAnother(Track standIn, Track? song)
    {
        if (!standIn.Extra.ContainsKey("substituteFor") || !standIn.Extra.ContainsKey("substituteTitle")) return false;
        return song is not null ? !StandInRules.IsSameRecording(standIn, song) : SongOf(standIn) is { } known && !StandInRules.IsSameKind(standIn, known);
    }

    /// <summary>Whether Now Playing shows the version mark: a copy from YouTube Music standing in for another service's
    /// song. Not for one of the listener's files: it has a match, and nothing like it is looked for.</summary>
    public static bool HasVersions(Track? track) =>
        track is { Provider: ProviderId.YouTubeMusic } && !OwnShare.IsOwnOrFor(track) && track.Extra.ContainsKey("substituteFor")
        && track.Extra.GetValueOrDefault("substituteFrom") is { } from && from != ProviderId.YouTubeMusic.RawValue();
}
