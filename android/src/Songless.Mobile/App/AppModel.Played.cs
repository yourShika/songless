using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>Keep Played Songs (<see cref="PlayedSongs"/>): a YouTube Music song heard again plays from the phone.</summary>
public sealed partial class AppModel
{
    public PlayedSongs Played { get; private set; } = null!;

    private void SetUpPlayed()
    {
        Played = new PlayedSongs(Path.Combine(Platform.Current.CacheDirectory, IsDemo ? "played-demo" : "played"), Settings.PlayedSongsLimit * PlayedSongs.Megabyte) { Log = Log.Info };
        // What is kept in fragments (this phone's own songs, an iPhone's up to 1.50.00) stays so: ExoPlayer plays it and jumps
        // in it. Written flat under a song that is open, the next jump in it would read the wrong bytes.
        Streams.Played = (track, again) =>
        {
            if (Played.StreamOf(track) is not { } stream) return null;
            if (!again) return stream;
            // Asked again: its file didn't play.
            Played.Drop(track, stream.Url);
            return null;
        };
        Player.OnListened = (current, next) =>
        {
            // The next one first: it then opens, and is measured, from its file. That's its only transfer, so mobile data
            // doesn't matter; the song that plays already came over it once.
            if (next is not null) KeepPlayed(next);
            if (!Platform.Current.IsMetered) KeepPlayed(current);
        };
    }

    private void KeepPlayed(Track track)
    {
        if (Downloads.IsDownloaded(track) || !Played.Wants(track)) return;
        _ = Task.Run(async () => await (_playedElsewhere?.FetchAsync(track) ?? Task.FromResult(false)) || await Played.KeepAsync(track, async ct =>
        {
            // In the background: it never takes the one try YouTube gets during a bot-check pause. The link is the one the
            // player looked up, so YouTube isn't asked twice.
            using var background = YouTubeBotCheck.Background();
            var stream = await Streams.ResolveOnlineAsync(track, ct).ConfigureAwait(false);
            var (file, bytes) = await SongFetch.SaveAsync(stream, Played.Folder, track.Id, false, new Progress<double>(), ct).ConfigureAwait(false);
            return new PlayedSongs.Fetched(file, bytes, stream.Duration, stream.LoudnessDb);
        }));
    }
}
