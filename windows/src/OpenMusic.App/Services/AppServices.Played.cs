using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Providers.YouTube.Playback;

namespace OpenMusic.App.Services;

/// <summary>Keep Played Songs (<see cref="PlayedSongs"/>): a YouTube Music song heard again plays from this PC.</summary>
public sealed partial class AppServices
{
    public PlayedSongs Played { get; private set; } = null!;

    private void StartPlayed()
    {
        Played = new PlayedSongs(Path.Combine(DataDirectory, "cache", IsDemo ? "played-demo" : "played"), Settings.Values.PlayedSongsLimit * PlayedSongs.Megabyte)
        {
            Log = text => Log.Info(text),
        };
        // Songs from an iPhone were kept in fragments up to 1.176.00; Windows jumps to their end.
        _ = Task.Run(() => Played.Settle(FragmentedMp4File.Settle));
        Streams.Played = Played.StreamOf;
        Engine.IsSaved = track => Played.Has(track) || DownloadCenter.Shared.IsDownloaded(track);
        Player.OnListened = (current, next) =>
        {
            // The next one first: it then opens, and is measured, from its file. That's its only transfer, so a metered
            // connection doesn't matter; the song that plays already came over it once.
            if (next is not null) KeepPlayed(next);
            if (!OwnAccord.IsMetered()) KeepPlayed(current);
        };
    }

    private void KeepPlayed(Track track)
    {
        if (DownloadCenter.Shared.IsDownloaded(track) || !Played.Wants(track)) return;
        _ = Task.Run(async () => await (_playedElsewhere?.FetchAsync(track) ?? Task.FromResult(false)) || await Played.KeepAsync(track, async ct =>
        {
            // In the background: it never takes the one try YouTube gets during a bot-check pause. The link is the one the
            // player looked up, so YouTube isn't asked twice.
            using var background = YouTubeBotCheck.Background();
            var stream = await Streams.ServiceStreamAsync(track, false, ct).ConfigureAwait(false);
            var (file, bytes) = await DownloadCenter.FetchAsync(stream, Played.Folder, track.Id, new Progress<double>(), ct).ConfigureAwait(false);
            return new PlayedSongs.Fetched(file, bytes, stream.Duration, stream.LoudnessDb);
        }));
    }
}
