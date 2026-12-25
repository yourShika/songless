using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>Lyrics on the Lock Screen: the line sung now, for the media notification, the lock screen and Android Auto,
/// where the artist stands otherwise (iOS <c>followLiveLyrics</c>, Windows <c>LiveLyrics</c>). Fetches the song's lyrics
/// when they aren't here yet. <see cref="Line"/> is null while the setting is off, between songs, before the first line and
/// for unsynced lyrics.</summary>
public sealed class LiveLyrics
{
    private readonly AppModel _model;
    private string? _asked;

    public string? Line { get; private set; }

    /// <summary>Another line is sung, or none any more. On the UI thread.</summary>
    public event Action? Changed;

    public LiveLyrics(AppModel model)
    {
        _model = model;
        model.Player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(PlayerController.CurrentTime)) Update();
        };
        model.Player.AddChangeHandler(_ => Update());
        // Those of one of the listener's files are asked for again after a Private Session.
        model.Lyrics.Changed += id => { if (id == _asked && model.Player.Current is { } now && OpenMusic.Core.Library.OwnShare.IsOwnOrFor(now)) _asked = null; };
    }

    public bool IsOn => _model.Settings.LiveLyrics;

    public void SetOn(bool on)
    {
        _model.Settings.LiveLyrics = on;
        _model.Settings.Save();
        Update();
    }

    public void Update()
    {
        string? line = null;
        if (IsOn && _model.Player.Current is { } track)
        {
            if (_model.Lyrics.Cached(track) is { } lyrics) line = lyrics.LiveLine(_model.Player.CurrentTime - _model.Lyrics.Offset(track) / 1000.0);
            if (_asked != track.Id && !_model.Lyrics.Knows(track))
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
            await _model.Lyrics.LoadAsync(track);
        }
        catch (Exception e)
        {
            Log.Error("live lyrics", e);
        }
        Update();
    }
}
