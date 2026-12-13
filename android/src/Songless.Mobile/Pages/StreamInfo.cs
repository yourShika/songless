using System.Globalization;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    /// <summary>Stream Info: how the playing song plays, as far as the player knows. Nothing in it names an address or an
    /// account, so the copied text can go into a bug report (StreamInfoSheet.swift). Follows the song while it is open.</summary>
    public static SettingsSheet ForStreamInfo()
    {
        var sheet = new SettingsSheet { _alone = true };
        List<(string Title, string Value)> shown = [];
        sheet._pages[0] = (L.T("Stream Info"), into =>
        {
            shown = StreamLines();
            if (Model.Player.Current is not { } track) { into.Children.Add(Parts.Unavailable(L.T("Nothing is playing"), "music.note").Pad(16, 60, 16, 0)); return; }
            Section(into, null, null, Ui.Column(2, Ui.Text(track.DisplayTitle, Style.Headline, lines: 2), Ui.Text(track.ArtistLine, Style.Subheadline, Look.Secondary)).Pad(16, 13, 16, 13));
            Section(into, null, null, [.. shown.Select(l => Ui.Row(12, Ui.Text(l.Title).Do(t => t.VerticalAlignment = VerticalAlignment.Top),
                Ui.Text(l.Value, Style.Body, Look.Secondary, lines: 3).Do(t => t.TextAlignment = Avalonia.Media.TextAlignment.Right).Grow()).Pad(16, 14, 16, 14))]);
            Section(into, null, null, Link(L.T("Copy"), () =>
            {
                Platform.Current.Copy(string.Join('\n', shown.Select(l => $"{l.Title}: {l.Value}").Prepend($"{track.DisplayTitle} – {track.ArtistLine}")));
                Model.Show(L.T("Copied"), "doc.on.doc");
            }));
        });
        sheet.Write();
        // The codec arrives a moment after the song starts.
        var tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => { if (!StreamLines().SequenceEqual(shown)) sheet.Write(); });
        tick.Stop();
        return sheet.While(tick.Start, tick.Stop);
    }

    private static List<(string Title, string Value)> StreamLines()
    {
        var lines = new List<(string, string)>();
        if (Model.Player.Current is not { } track) return lines;
        var facts = Platform.Current.StreamFacts(track);
        var from = track.Extra.ContainsKey("substituteFor") && track.Extra.GetValueOrDefault("substituteFrom") is { } raw ? ProviderIdExtensions.Parse(raw) : null;
        lines.Add((L.T("Service"), (from ?? track.Provider).DisplayName()));
        if (from is { } chosen && chosen != track.Provider) lines.Add((L.T("Stand-In"), L.F("Playing from %@ instead of %@", track.Provider.DisplayName(), chosen.DisplayName())));
        // Spotify's own app plays a song that still is Spotify's here.
        if (track.Provider == ProviderId.Spotify) lines.Add((L.T("Plays From"), "Spotify Connect"));
        else
        {
            if (facts is not null) lines.Add((L.T("Plays From"), L.T(facts.IsFile ? "Downloaded" : "Streamed")));
            lines.Add((L.T("Codec"), StreamText.Codec(facts?.MimeType, facts?.Codec) ?? L.T("Not known")));
            lines.Add((L.T("Bitrate"), StreamText.Kbps(facts?.Bitrate, facts?.Bytes, Model.Player.Duration ?? track.Duration) is { } kbps ? L.F("%lld kbps", kbps) : L.T("Not known")));
            if (facts?.SampleRate is { } rate)
                lines.Add((L.T("Sample Rate"), L.F("%@ kHz", (rate / 1000.0).ToString("0.#", L.Culture)) + facts.Channels switch { 1 => " · " + L.T("Mono"), 2 => " · " + L.T("Stereo"), _ => "" }));
            lines.Add((L.T("Loudness Adjustment"), Adjustment(facts?.LoudnessDb)));
            if (Platform.Current.OutputName is { Length: > 0 } output) lines.Add((L.T("Output Device"), output));
        }
        lines.Add((L.T("Transitions"), Model.Player.CrossfadeDuration is > 0 and var seconds ? L.F("Crossfade · %lld s", (int)Math.Round(seconds)) : L.T("Off")));
        return lines;
    }

    private static string Adjustment(double? loudness)
    {
        if (!Model.Player.NormalizationEnabled) return L.T("Sound Check is off");
        // A quiet song is raised only as far as the volume leaves room.
        if (StreamText.AdjustmentDb(loudness, StreamText.RoomDb(Model.Engine.Volume)) is not { } change) return L.T("Not known");
        var number = change.ToString("+0.0;\u22120.0;0", L.Culture);
        return L.F(change < StreamText.AdjustmentDb(loudness) ? "%@ dB · can't get any louder" : "%@ dB", number);
    }
}
