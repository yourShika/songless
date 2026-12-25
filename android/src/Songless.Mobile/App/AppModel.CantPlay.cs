using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.SoundCloud;
using LoadFailure = OpenMusic.Core.PlayerController.LoadFailure;

namespace Songless.Mobile.App;

/// <summary>Where a service's songs play from (Settings › Playback, When a Song Can't Play).</summary>
public enum SongSource
{
    /// <summary>From the service itself, and the same version from another one when it can't.</summary>
    ThenCopy,
    /// <summary>From the service itself, or not at all.</summary>
    OwnOnly,
    /// <summary>From YouTube Music at once: the service only shows its songs here.</summary>
    YouTube,
}

/// <summary>A song that can't play: where its copy may come from, and what the listener is told.</summary>
public sealed partial class AppModel
{
    // MARK: Where songs come from

    public SongSource SourceOf(ProviderId service) => service switch
    {
        ProviderId.Spotify => !SpotifyPlaysItself ? SongSource.YouTube : Settings.YouTubeStandIn ? SongSource.ThenCopy : SongSource.OwnOnly,
        ProviderId.SoundCloud => Settings.SoundCloudAlwaysYouTube ? SongSource.YouTube : Settings.SoundCloudFallsBack ? SongSource.ThenCopy : SongSource.OwnOnly,
        _ => Settings.SoundCloudStandIn ? SongSource.ThenCopy : SongSource.OwnOnly,
    };

    public void SetSource(ProviderId service, SongSource source)
    {
        if (SourceOf(service) == source) return;
        switch (service)
        {
            case ProviderId.Spotify:
                // SoundCloud followed this setting until it got its own: it stays as it was.
                Settings.SoundCloudFallback ??= Settings.YouTubeStandIn;
                Settings.SpotifyPlayback = source == SongSource.YouTube ? "youtube" : "connect";
                if (source != SongSource.YouTube) Settings.YouTubeStandIn = source == SongSource.ThenCopy;
                break;
            case ProviderId.SoundCloud:
                Settings.SoundCloudAlwaysYouTube = source == SongSource.YouTube;
                if (source != SongSource.YouTube) Settings.SoundCloudFallback = source == SongSource.ThenCopy;
                break;
            default:
                Settings.SoundCloudStandIn = source == SongSource.ThenCopy;
                break;
        }
        Settings.Save();
        Player.SourcesChanged();
    }

    /// <summary>Whether another service's copy may play for <paramref name="song"/>: only then "no copy found" is true.</summary>
    internal bool TakesCopies(Track song) => PlaysFrom(song) is not null || SourceOf(song.Provider) != SongSource.OwnOnly;

    /// <summary>The next song of Up Next that plays: one that will be skipped isn't it. (With Repeat All the first song follows the
    /// last one: <see cref="PlayerController.NextEntry"/>.)</summary>
    public QueueEntry? Following => Player.UpNext.FirstOrDefault(e => !Player.IsPassedOver(e.Uid));

    // MARK: What the player asks and says

    private void FollowFailures()
    {
        Player.ChosenCopy = id => Choices.Choice(id);
        Player.ForgetAnswers = ForgetAnswers;
        Player.OnLoadFailure = failure =>
        {
            Log.Info($"couldn't play a song from {failure.Track.Provider.RawValue()}: {failure.Message}");
            TellCantPlay(failure);
        };
        Player.OnPassedOver = failure =>
        {
            Log.Info($"a song from {failure.Track.Provider.RawValue()} will be skipped: {failure.Message}");
            TellCantPlay(failure);
        };
        Player.OnStandInHeard = (entry, why) => { if (entry.PlaysFor is { } song) TellCopy(song, entry.Track, why); };
        Player.OnSkippedOffline = songs => Show(L.F("Skipped %@: %@", songs.Count == 1 ? songs[0].DisplayTitle : L.F("%lld songs", songs.Count),
            L.T("You're offline. Downloaded songs still play.")), "wifi.slash");
    }

    /// <summary>The listener asks for the song again (null: where songs come from changed): "no copy" isn't an answer any more.</summary>
    private void ForgetAnswers(Track? song)
    {
        SoundCloudStandIns.ForgetNone(song?.Id);
        YouTube?.ForgetNoCopy(song?.Id);
        if (song is { Provider: ProviderId.SoundCloud }) SoundCloud?.StreamResolver.Unavailable.Forget(song.ProviderID);
    }

    /// <summary>One note for a song that is skipped, ahead or at its turn, with a way to pick another version when the song
    /// itself is why.</summary>
    private void TellCantPlay(LoadFailure failure)
    {
        if (OwnShare.IsOwnOrFor(failure.Track)) { TellOwnFailure(failure); return; }
        var why = WhyNot(failure);
        var text = L.F(failure.Skipped ? "Skipped %@: %@" : "Couldn't play %@: %@", failure.Track.DisplayTitle, why);
        if (IsTheSongsFault(failure)) Show(text, "nosign", L.T("Choose Another Version"), () => ChooseVersion(failure.Track));
        else Show(text, NetworkErrors.Is(failure.Error) || failure.IsNetwork ? "wifi.slash" : "exclamationmark.triangle");
    }

    private DateTime _toldCopy;

    /// <summary>A copy is heard, and why; for songs of the other services now and then, not with every one.</summary>
    private void TellCopy(Track song, Track copy, Exception why)
    {
        const string symbol = "arrow.triangle.swap";
        // On this phone already: nothing was looked for.
        if (Downloads.StandInFor(song)?.Id == copy.Id) return;
        if (song.IsOwn) { TellNotHere(song, copy); return; }
        if (copy.Provider == ProviderId.SoundCloud)
        {
            Show(L.T(Refusal(why) switch
            {
                YouTubeRefusal.AgeRestricted => "From SoundCloud. Age-restricted on YouTube.",
                YouTubeRefusal.BotCheck => "From SoundCloud. YouTube is blocking this network right now.",
                _ => "From SoundCloud. Not available on YouTube.",
            }), symbol);
            return;
        }
        if (copy.Provider != ProviderId.YouTubeMusic || song.Provider == ProviderId.YouTubeMusic || DateTime.UtcNow - _toldCopy < TimeSpan.FromMinutes(10)) return;
        _toldCopy = DateTime.UtcNow;
        Show(L.F("From YouTube Music. %@.", WhyNot(song, why, why.Message, noCopy: false).TrimEnd('.')), symbol);
    }

    private static YouTubeRefusal? Refusal(Exception error) =>
        YouTubeRefusals.From(error is ProviderException { Detail: { Length: > 0 } detail } ? $"{error.Message} {detail}" : error.Message);

    // MARK: Why

    /// <summary>Whether another version of the song could help: it isn't the connection, YouTube's check for bots, or a
    /// sign-in.</summary>
    internal static bool IsTheSongsFault(LoadFailure failure) =>
        !failure.IsNetwork && (failure.Error is PlaysElsewhereException || LoadFailures.IsFinal(failure.Error) && (failure.HasNoCopy || failure.Track.Provider != ProviderId.Spotify || SpotifyTrouble(failure.Error) is null));

    /// <summary>The same for a failure: without a connection nobody could be asked for a copy, so it isn't said that there is none.</summary>
    internal string WhyNot(LoadFailure failure) => failure.IsNetwork && !YouTubeBotCheck.IsBotCheck(failure.Message)
        ? L.T("You're offline. Check your connection and try again.")
        : WhyNot(failure.Track, failure.Error, failure.Message, failure.HasNoCopy);

    /// <summary>Why <paramref name="song"/> can't play, in the listener's language: from the kind of failure, and whether
    /// another service had no copy either (<paramref name="noCopy"/>), never a service's own words.</summary>
    internal string WhyNot(Track song, Exception? error, string message, bool noCopy)
    {
        if (song.IsOwn) return Own.WhyNot(song);
        noCopy &= TakesCopies(song);
        if (YouTubeBotCheck.IsBotCheck(message)) return L.T("YouTube is blocking this network for a while (too many requests). Try again later or switch between Wi-Fi and mobile data.");
        if (NetworkErrors.Is(error)) return L.T("You're offline. Check your connection and try again.");
        switch (error)
        {
            case PlaysElsewhereException:
                return L.T(song.Provider == ProviderId.YouTubeMusic ? "Not available on YouTube, no copy found elsewhere." : "No YouTube Music copy of this song was found.");
            case SoundCloudUnavailable gone: return L.T(noCopy ? gone.NoCopyMessage : gone.Message);
            case ProviderException { Kind: ProviderErrorKind.RateLimited }: return L.T("Too many requests. Try again in a moment.");
            case ProviderException { Kind: ProviderErrorKind.NotSignedIn }: return L.F("Sign in to %@ in Settings first.", song.Provider.DisplayName());
            case ProviderException { Kind: ProviderErrorKind.Server or ProviderErrorKind.Decoding } or HttpRequestException or TimeoutException:
                return L.F("%@ didn't answer.", song.Provider.DisplayName());
        }
        return song.Provider switch
        {
            ProviderId.YouTubeMusic when error is not null && Refusal(error) == YouTubeRefusal.AgeRestricted =>
                L.T(noCopy ? "Age-restricted on YouTube, no copy found elsewhere." : "Age-restricted on YouTube; Songless can't play those."),
            ProviderId.YouTubeMusic => L.T(noCopy ? "Not available on YouTube, no copy found elsewhere." : "Not available on YouTube."),
            ProviderId.SoundCloud => L.T(noCopy ? "SoundCloud can't play this song, no copy found elsewhere." : "SoundCloud can't play this song."),
            _ => noCopy ? L.T("Spotify can't play this song, no copy found elsewhere.") : L.T(SpotifyTrouble(error) ?? "Spotify can't play this song") + ".",
        };
    }

    /// <summary>What an entry of the queue that will be skipped says to TalkBack.</summary>
    internal string WhySkipped(QueueEntry entry) => Player.WhyPassedOver(entry.Uid) is { } why ? WhyNot(entry.PlaysFor ?? entry.Track, why, why.Message, noCopy: true) : "";

    /// <summary>What keeps Spotify from playing anything now, not this song; null when it is the song.</summary>
    internal static string? SpotifyTrouble(Exception? error) => error is not ProviderException { Kind: ProviderErrorKind.Unplayable, Detail: { } why } ? null : why switch
    {
        _ when why.Contains("Premium", StringComparison.Ordinal) => "Spotify Connect needs Spotify Premium",
        _ when why.Contains("signed in", StringComparison.Ordinal) => "Not signed in to Spotify",
        _ when why.Contains("didn't answer", StringComparison.Ordinal) => "The Spotify app didn't answer",
        _ when why.Contains("open", StringComparison.OrdinalIgnoreCase) || why.Contains("No active", StringComparison.Ordinal) => "Spotify isn't open on any device",
        _ => null,
    };
}
