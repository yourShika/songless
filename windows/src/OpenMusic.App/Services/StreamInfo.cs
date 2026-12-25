using System.Globalization;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>What is known about how the song plays right now: Stream Info's lines. No address, key or account is among
/// them, so the copied text can go into a bug report.</summary>
internal static class StreamInfo
{
    public sealed record Line(string Id, string Title, string Value);

    private static AppServices S => App.Services;

    /// <summary>The device whose song the bar shows instead of this PC's; null in full screen, which shows this PC's.</summary>
    public static string? Elsewhere => Transport.Remote is { } r && !ShellPage.Current.IsFullscreenLyricsOpen ? r.Device.Name : null;

    public static IReadOnlyList<Line> Lines(Track track, string output)
    {
        var lines = new List<Line>();
        void Add(string id, string title, string? value)
        {
            if (!string.IsNullOrEmpty(value)) lines.Add(new Line(id, title, value));
        }

        var from = track.Extra.ContainsKey("substituteFor") && track.Extra.GetValueOrDefault("substituteFrom") is { } raw ? ProviderIdExtensions.Parse(raw) : null;
        Add("service", T("Service"), (from ?? track.Provider).DisplayName());
        if (from is { } chosen && chosen != track.Provider) Add("standin", T("Stand-In"), F("Playing from {0} instead of {1}", track.Provider.DisplayName(), chosen.DisplayName()));

        // One of the listener's files, or what plays for it.
        var file = OwnShare.IsOwnOrFor(track) ? S.Own.Library.Song(track.Chosen().Id) : null;
        if (OwnShare.IsOwnOrFor(track)) Add("match", T("Match"), S.Own.MatchLine(track.Chosen()));

        // Spotify's app or Connect plays its songs itself.
        var ownEngine = track.Provider != ProviderId.Spotify;
        var stream = ownEngine ? S.Engine.StreamOf(track) : null;
        var decoded = ownEngine ? S.Engine.DecodedOf(track) : null;
        var saved = stream is { Url.IsFile: true } ? DownloadCenter.Shared.Playing(track) : null;
        Add("from", T("Plays From"), !ownEngine ? "Spotify Connect"
            : saved is not null ? $"{T("Downloaded")} · {DownloadCenter.FormatBytes(saved.Bytes)}"
            : track.IsOwn ? T("Your Files") : stream is null ? null : T("Streamed"));
        if (ownEngine)
        {
            Add("codec", T("Codec"), StreamText.Codec(stream?.MimeType, decoded?.Subtype) ?? T("Not known"));
            var kbps = file?.Kbps ?? StreamText.Kbps(stream?.Bitrate, saved?.Bytes, stream?.Duration ?? S.Player.Duration) ?? StreamText.Kbps((int?)decoded?.Bitrate);
            Add("bitrate", T("Bitrate"), kbps is { } k ? F("{0} kbps", k) : T("Not known"));
            if (decoded is { SampleRate: > 0 } d)
                Add("samplerate", T("Sample Rate"), F("{0} kHz", (d.SampleRate / 1000.0).ToString("0.#", CultureInfo.CurrentCulture))
                    + (d.Channels switch { 1 => " · " + T("Mono"), 2 => " · " + T("Stereo"), _ => "" }));
            Add("loudness", T("Loudness Adjustment"), Loudness(stream?.LoudnessDb));
        }
        Add("output", T("Output Device"), ownEngine ? output : null);
        Add("equalizer", T("Equalizer"), ownEngine ? OpenMusic.App.Pages.SettingsPage.EqualizerSummary() : T("Off"));
        Add("transitions", T("Transitions"), Transitions(track));
        var trim = S.Player.CurrentTrim;
        Add("silence", T("Skip Silence"), Silence(track, stream, ownEngine, trim));
        if (!trim.IsEmpty) Add("trim", T("Start and End"), $"{Clock(trim.Start ?? 0)} –{((trim.End ?? S.Player.Duration) is { } end ? " " + Clock(end) : "")}");
        if (S.Player.Rate != 1) Add("tempo", T("Tempo"), Controls.TempoPanel.Label(S.Player.Rate));
        return lines;
    }

    private static string Loudness(double? db)
    {
        if (!S.Player.NormalizationEnabled) return T("Sound Check is off");
        // A quiet song is raised only as far as the volume leaves room (Loudness.PlayerVolume).
        if (StreamText.AdjustmentDb(db, StreamText.RoomDb(S.Engine.Volume)) is not { } change) return T("Not known");
        var number = change.ToString("+0.0;\u22120.0;0", CultureInfo.CurrentCulture);
        return change < StreamText.AdjustmentDb(db) ? F("{0} dB · can't get any louder", number) : F("{0} dB", number);
    }

    private static string Transitions(Track track)
    {
        // The one into the next song, where the listener picked one or Flow is on.
        var next = S.Player.UpNext.FirstOrDefault(e => !S.Player.IsPassedOver(e.Uid))?.Track;
        var (a, b) = (MediaPlaybackEngine.FlowId(track), next is null ? null : MediaPlaybackEngine.FlowId(next));
        if (S.Flow.ResolvedTransition(a, b, S.Player.CurrentContext) is { } choice) return FlowText.Line(choice, S.Flow.IsPairTransition(a, b));
        var seconds = S.Settings.Values.CrossfadeSeconds;
        return seconds > 0 ? F("Crossfade · {0} s", (int)Math.Round(seconds)) : T("Off");
    }

    private static string Clock(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>On or off, and the part of this song that is heard once its silence was measured. Where the song has its own
    /// start or end, that counts instead.</summary>
    private static string Silence(Track track, PlayableStream? stream, bool ownEngine, SongTrim trim)
    {
        if (!ownEngine || !S.Settings.Values.SkipSilence) return T("Off");
        if (S.Engine.Silence?.Cached(S.Engine.AudioOf(track)) is not { } info) return T("On");
        var start = trim.Start is null ? info.IntroSkip : null;
        var end = trim.End is null ? info.EndTime(stream?.Duration ?? S.Player.Duration) : null;
        return (start, end) switch
        {
            ({ } a, { } b) => F("On · plays {0} to {1}", Clock(a), Clock(b)),
            ({ } a, null) => F("On · starts at {0}", Clock(a)),
            (null, { } b) => F("On · ends at {0}", Clock(b)),
            _ => T("On · nothing to skip"),
        };
    }

    /// <summary>The speakers or headphones by name: the one picked, or "Windows Default" with the one that is now.</summary>
    public static async Task<string> OutputAsync()
    {
        var devices = await OutputDevices.ListAsync();
        var picked = S.Settings.Values.OutputDevice;
        if (picked is not null && devices.FirstOrDefault(d => d.Id == picked) is { Name: { } name }) return name;
        var now = Windows.Media.Devices.MediaDevice.GetDefaultAudioRenderId(Windows.Media.Devices.AudioDeviceRole.Default);
        return devices.FirstOrDefault(d => d.Id == now) is { Name: { } standard } ? $"{standard} ({T("Windows Default")})" : T("Windows Default");
    }

    public static string AsText(Track track, IReadOnlyList<Line> lines) =>
        $"{track.DisplayTitle} – {track.ArtistLine}\r\n" + string.Join("\r\n", lines.Select(l => $"{l.Title}: {l.Value}"))
        + $"\r\n{ProductInfo.Name} {ProductInfo.Version}";
}
