using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Providers.YouTube.Playback;

namespace Songless.Mobile.App;

/// <summary>Keep Played Songs (<see cref="PlayedSongs"/>): a YouTube Music song heard again plays from the phone.</summary>
public sealed partial class AppModel
{
    public PlayedSongs Played { get; private set; } = null!;

    private void SetUpPlayed()
    {
        Played = new PlayedSongs(Path.Combine(Platform.Current.CacheDirectory, IsDemo ? "played-demo" : "played"), Settings.PlayedSongsLimit * PlayedSongs.Megabyte) { Log = Log.Info };
        // Songs from an iPhone were kept in fragments up to 1.50.00: the player can't jump in them.
        _ = Task.Run(() => Played.Settle(FragmentedMp4File.Settle));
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
