using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.PlayerViews;

// What the listener can change about a song's lyrics (LyricsTools.swift): when they run, which ones they are, and the
// translation below each line.
public sealed partial class LyricsView
{
    /// <summary>The lyrics are being moved: the bar shows, and a tap on a line says "sung now".</summary>
    private bool _timing;
    /// <summary>"This phone can't translate" was closed; it comes back with the next start.</summary>
    private static bool _noteClosed;

    // MARK: The buttons

    private static Press Round(string symbol, string name, Action<Control> tapped, bool on = false)
    {
        Press? press = null;
        press = new Press
        {
            Shrink = 0.86, Width = 44, Height = 44, OnTap = () => tapped(press!),
            Child = Ui.Rounded(Ui.Icon(symbol, 16, on ? Brushes.Black : Brushes.White).Center(), Look.White(on ? 0.9 : 0.2), 15).Frame(30, 30).Center(),
        };
        return press.Named(name);
    }

    /// <param name="shown">Null while they are being looked for; without lines only another version can be chosen.</param>
    private void WriteButtons(Track track, ShownLyrics? shown)
    {
        _buttons.Children.Clear();
        if (shown is null) return;
        var lyrics = shown.Lyrics;
        if (lyrics.IsSynced && !_timing)
            _buttons.Children.Add(Round("music.mic", L.T("Karaoke"), _ =>
            {
                Haptics.Selection();
                _model.Settings.Karaoke = !_model.Settings.Karaoke;
                _model.Settings.Save();
                Write();
            }, _model.Settings.Karaoke));
        if (lyrics.Lines.Count > 0)
            _buttons.Children.Add(Round("square.and.arrow.up", L.T("Share Lyrics"), _ => _model.ShowSheet(new LyricsCardSheet(track, lyrics, _accent, lyrics.IsSynced ? lyrics.LineIndex(_model.Player.ExactTime) : null))));
        _buttons.Children.Add(Round("ellipsis", L.T("Lyrics Options"), from => Menus.Show(from, Options(track, lyrics), dark: true)));
    }

    private List<MenuLine> Options(Track track, Lyrics lyrics)
    {
        var lines = new List<MenuLine>();
        if (lyrics.IsSynced)
        {
            var offset = _model.Lyrics.Offset(track);
            lines.Add(new(offset == 0 ? L.T("Lyrics Timing") : $"{L.T("Lyrics Timing")} · {LyricsCenter.OffsetLabel(offset)}", "timer", () => SetTiming(true)));
        }
        lines.Add(new(L.T("Choose Lyrics…"), "text.magnifyingglass", () => _model.ShowSheet(Pages.SettingsSheet.ForLyricsVersions(track))));
        if (lyrics.Lines.Count == 0) return lines;
        var settings = _model.Settings;
        lines.Add(MenuLine.Gap);
        lines.Add(new(L.T("Translate Lyrics"), "translate", () =>
        {
            _noteClosed = false;
            _model.Lyrics.SetTranslates(!settings.LyricsTranslate, track);
        }, Checked: settings.LyricsTranslate));
        if (settings.LyricsTranslate)
            lines.Add(new(L.T("Translate into"), "globe", More: () => Task.FromResult<IReadOnlyList<MenuLine>>(
            [
                new(L.T("App Language"), null, () => _model.Lyrics.SetTarget("", track), Checked: settings.LyricsTranslateTo.Length == 0),
                .. LyricsCenter.Languages.Select(l => new MenuLine(l.Name, null, () => _model.Lyrics.SetTarget(l.Code, track), Checked: settings.LyricsTranslateTo == l.Code)),
            ])));
        return lines;
    }

    // MARK: Timing

    private void SetTiming(bool on)
    {
        _timing = on;
        Write();
    }

    private void WriteTiming(Track track)
    {
        _timingBar.Children.Clear();
        if (!_timing) return;
        var offset = _model.Lyrics.Offset(track);
        Control Step(int ms)
        {
            var label = LyricsCenter.OffsetLabel(ms);
            return new Press
            {
                Shrink = 0.92, Height = 44, OnTap = () => { Haptics.Selection(); _model.Lyrics.SetOffset(track, LyricsOffset.Moved(_model.Lyrics.Offset(track), ms)); },
                Child = Ui.Rounded(Ui.Text(label, Style.Subheadline, Brushes.White, FontWeight.SemiBold).Center(), Look.White(0.14), 12),
            }.Named(L.F(ms > 0 ? "Lyrics %@ later" : "Lyrics %@ earlier", label)).Grow();
        }
        var value = new Press
        {
            Height = 44, IsEnabled = offset != 0, OnTap = () => { Haptics.Selection(); _model.Lyrics.SetOffset(track, 0); },
            Child = Ui.Column(0, Ui.Text(LyricsCenter.OffsetLabel(offset), Style.Headline, Brushes.White).Centered(),
                Ui.Text(L.T(offset == 0 ? "Original" : offset > 0 ? "Later" : "Earlier"), Style.Caption2, Look.White(0.7)).Centered()).At(HorizontalAlignment.Stretch),
        }.Named(L.T("Lyrics Timing")).Grow(1.25);
        _timingBar.Children.Add(Ui.Rounded(Ui.Column(8,
            Ui.Row(12, Ui.Text(L.T("Tap the line you hear right now."), Style.Footnote, Look.White(0.75), lines: 2).Grow(),
                new Press { Height = 32, OnTap = () => SetTiming(false), Child = Ui.Text(L.T("Done"), Style.Subheadline, Brushes.White, FontWeight.Bold).Center().PadX(6) }.Named(L.T("Done"))),
            Ui.Row(6, Step(-LyricsOffset.Large), Step(-LyricsOffset.Small), value, Step(LyricsOffset.Small), Step(LyricsOffset.Large))), Look.Solid(Colors.Black.Fade(0.62)), 18, new Thickness(14, 10)));
    }

    // MARK: Translation

    /// <summary>Above the lyrics while a translation is wanted and not there: why, and what can be done.</summary>
    private void WriteNotice(Track track, ShownLyrics? shown)
    {
        _notice.Children.Clear();
        if (shown is null || shown.Below is not null || !_model.Settings.LyricsTranslate || _timing || _model.Lyrics.Translating(track) is not { } at) return;
        string into = LyricsCenter.LanguageName(_model.Lyrics.Target), from = at.From is { } code ? LyricsCenter.LanguageName(code) : "";
        void Again() { _model.Lyrics.Forget(track); Load(); }
        (string Text, string? Button, Action? Act) note = at.State switch
        {
            null => (L.T("Translating…"), null, null),
            TranslationState.NeedsDownload => (L.F("To translate from %@ into %@, your phone needs to download these languages once.", from, into), L.T("Download"), () =>
            {
                // Android has its own page for it; afterwards the listener asks again.
                Platform.Current.OpenTranslationSettings();
                Note(L.T("When your phone has the languages, the lyrics can be translated."), L.T("Try Again"), Again);
            }),
            TranslationState.Unsupported => (L.F("Your phone can't translate from %@ into %@.", from, into), null, null),
            TranslationState.UnknownLanguage => (L.T("These lyrics can't be translated: their language isn't clear."), null, null),
            TranslationState.Failed => (L.T("The translation didn't work."), L.T("Try Again"), Again),
            TranslationState.Unavailable when !_noteClosed => (L.T("This phone can't translate lyrics by itself. When you open this song's lyrics on your iPhone with Translate Lyrics on, the translation made there shows here too, through Songless Hub."),
                L.T("Close"), () => { _noteClosed = true; Write(); }),
            _ => ("", null, null),
        };
        if (note.Text.Length > 0) Note(note.Text, note.Button, note.Act, at.State is null);
    }

    private void Note(string text, string? button, Action? act, bool busy = false)
    {
        _notice.Children.Clear();
        _notice.Children.Add(Ui.Rounded(Ui.Row(10, busy ? new Spinner { Width = 16, Height = 16, Foreground = Brushes.White }.Center() : Ui.Icon("translate", 18, Brushes.White).Center(),
            Ui.Text(text, Style.Footnote, Brushes.White, lines: 8).Grow(),
            button is null ? null : new Press { OnTap = act, Height = 32, VerticalAlignment = VerticalAlignment.Center, Child = Ui.Rounded(Ui.Text(button, Style.Footnote, Brushes.White, FontWeight.Bold).Center(), Look.White(0.18), 16, new Thickness(12, 0)) }.Named(button)),
            Look.Solid(Colors.Black.Fade(0.35)), 14, new Thickness(14, 8)).Pad(18, 0, 66, 8));
    }
}
