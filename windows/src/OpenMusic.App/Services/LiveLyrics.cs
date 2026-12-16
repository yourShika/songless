using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>Lyrics in Media Controls: the line sung now, for Windows' media controls and the mini player, where the artist
/// stands otherwise (iOS <c>followLiveLyrics</c>). Fetches the song's lyrics when they aren't here yet. <see cref="Line"/>
/// is null while the setting is off, between songs, before the first line and for unsynced lyrics.</summary>
public sealed class LiveLyrics
{
    private readonly PlayerController _player;
    private readonly LyricsService _lyrics;
    private readonly AppSettings _settings;
    private string? _asked;

    public string? Line { get; private set; }

    /// <summary>Another line is sung, or none any more. On the UI thread.</summary>
    public event Action? Changed;

    public LiveLyrics(PlayerController player, LyricsService lyrics, AppSettings settings)
    {
        (_player, _lyrics, _settings) = (player, lyrics, settings);
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerController.CurrentTime)) Update();
        };
        player.AddChangeHandler(_ => Update());
    }

    public bool IsOn => _settings.Values.LiveLyrics;

    public void SetOn(bool on)
    {
        _settings.Values.LiveLyrics = on;
        _settings.Save();
        Update();
    }

    public void Update()
    {
        string? line = null;
        if (IsOn && _player.Current is { } track)
        {
            if (_lyrics.Cached(track) is { } lyrics) line = lyrics.LiveLine(_player.CurrentTime - _lyrics.Offset(track) / 1000.0);
            else if (_asked != track.Id)
            {
                _asked = track.Id;
                _ = Fetch(track);
            }
        }
        if (line == Line) return;
        Line = line;
        Changed?.Invoke();
    }

    private async Task Fetch(Track track)
    {
        try
        {
            await _lyrics.LoadAsync(track);
        }
        catch (Exception e)
        {
            Log.Error($"live lyrics: {e.GetType().Name}: {e.Message}");
        }
        Update();
    }
}
