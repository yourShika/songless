using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core.Library;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    /// <summary>What is kept of the lyrics, once counted.</summary>
    private (int Songs, long Bytes)? _keptLyrics;

    /// <summary>Settings › Now Playing: how the lyrics look, their translation, and the ones kept on this phone.</summary>
    private void LyricsRows(Stack into)
    {
        var s = Model.Settings;
        var style = LyricsStyles.All.FirstOrDefault(l => l.Id == s.LyricsStyle, LyricsStyles.All[0]);
        Section(into, null, L.T("How the full lyrics move from line to line."), Tile(L.T("Lyrics Style"), "quote.bubble.fill", Look.Tint("pink"), L.T(style.Title), () => Open(L.T("Lyrics Style"), LyricsStylePage)));
        (string Id, string Name)[] sizes = [("small", "Small"), ("medium", "Medium"), ("large", "Large"), ("huge", "Extra Large")], aligns = [("left", "Left"), ("center", "Centered")];
        Section(into, null, null,
            Value(L.T("Lyrics Size"), () => L.T(sizes.FirstOrDefault(z => z.Id == s.LyricsSize, sizes[1]).Name),
                () => [.. sizes.Select(z => new MenuLine(L.T(z.Name), null, () => { s.LyricsSize = z.Id; Keep(); Write(); }, Checked: s.LyricsSize == z.Id))]),
            Value(L.T("Lyrics Alignment"), () => L.T(aligns.FirstOrDefault(a => a.Id == s.LyricsAlign, aligns[0]).Name),
                () => [.. aligns.Select(a => new MenuLine(L.T(a.Name), null, () => { s.LyricsAlign = a.Id; Keep(); Write(); }, Checked: s.LyricsAlign == a.Id))]));
        var language = s.LyricsTranslateTo is { Length: > 0 } code ? LyricsCenter.LanguageName(code) : L.T("App Language");
        Section(into, null, L.T("A translation shows below each line. It is made on your phone, if your phone can translate; the lyrics aren't sent anywhere. With Songless Hub, translations made on your iPhone show here too."),
            Switch(L.T("Translate Lyrics"), s.LyricsTranslate, on => { Model.Lyrics.SetTranslates(on, Model.Player.Current); Write(); }),
            !s.LyricsTranslate ? null : new RowPress
            {
                Height = 54, OnTap = () => Open(L.T("Translate into"), TranslateInto),
                Child = Ui.Row(12, Ui.Text(L.T("Translate into")).Grow(), Ui.Text(language, Style.Body, Look.Secondary), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(16),
            }.Named(L.T("Translate into")));
        Section(into, null, L.T("The line being sung shows where the artist does: in the notification, on the lock screen and in Android Auto."),
            Switch(L.T("Lyrics on the Lock Screen"), Model.LiveLyrics.IsOn, Model.LiveLyrics.SetOn));
        var kept = _keptLyrics is { Songs: > 0 } size ? "\n" + L.F("%lld songs, %@", size.Songs, Size(size.Bytes)) : "";
        Section(into, null, L.T("The lyrics of the last 1000 songs you listened to stay here, so Search finds a song by a line and they show without internet.") + kept,
            Switch(L.T("Keep Lyrics on This Phone"), s.KeepLyrics, on => { s.KeepLyrics = on; Keep(); }),
            kept.Length == 0 ? null : Link(L.T("Delete Kept Lyrics"), () => Ask.Show(L.T("Delete the lyrics kept on this phone?"), null, (L.T("Delete"), true, async () =>
            {
                await Model.Lyrics.Library.ClearAsync();
                _keptLyrics = null;
                Write();
            }), (L.T("Cancel"), false, null)), Look.Red));
        if (_keptLyrics is null) CountLyrics();
    }

    private static string Size(long bytes) => bytes < 1_000_000 ? L.F("%lld KB", Math.Max(1, bytes / 1000)) : L.F("%@ MB", (bytes / 1e6).ToString("0.0", L.Culture));

    private async void CountLyrics()
    {
        _keptLyrics = await Model.Lyrics.Library.SizeAsync();
        if (_keptLyrics is { Songs: > 0 } && _pages[^1].Title == L.T("Now Playing")) Write();
    }

    private void TranslateInto(Stack into)
    {
        Control One(string code, string name) => Choice(name, Model.Settings.LyricsTranslateTo == code, () => Model.Lyrics.SetTarget(code, Model.Player.Current));
        Section(into, null, null, [One("", L.T("App Language")), .. LyricsCenter.Languages.Select(l => One(l.Code, l.Name))]);
    }

    private void LyricsStylePage(Stack into)
    {
        into.Children.Add(new StylePreview(LyricsStyles.Shown(Model.Settings.LyricsStyle)));
        into.Children.Add(new Border { Height = 28 });
        Section(into, null, L.T("With your phone's animations off, Bounce and Wave fade like Classic. Karaoke, in the full lyrics, fills each line word by word in any style."),
            [.. LyricsStyles.All.Select(style => new RowPress
            {
                MinHeight = 60, OnTap = () => { Haptics.Selection(); Model.Settings.LyricsStyle = style.Id; Keep(); Write(); },
                Child = Ui.Row(14, Ui.Column(2, Ui.Text(L.T(style.Title)), Ui.Text(L.T(style.Detail), Style.Footnote, Look.Secondary, lines: 3)).Grow(),
                    Model.Settings.LyricsStyle == style.Id ? Ui.Icon("checkmark", 18, Look.Accent) : null).Pad(16, 11, 16, 11),
            }.Named(L.T(style.Title)))]);
    }

    /// <summary>A few made-up lines on a dark card, sung over and over in the chosen style.</summary>
    private sealed class StylePreview : Border
    {
        private int _at;

        public StylePreview(string style)
        {
            var accent = Color.FromRgb(255, 143, 97);
            LyricRow[] rows = [.. new[] { "City lights are calling", "We run until the morning", "Every word a little louder", "Sing it back to me" }.Select(line => new LyricRow(L.T(line), null, style, accent, compact: true) { IsHitTestVisible = false })];
            (CornerRadius, ClipToBounds) = (new CornerRadius(26), true);
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new(Color.FromRgb(56, 31, 51), 0), new(Color.FromRgb(18, 23, 41), 1) },
            };
            Child = Ui.Column(0, rows).Pad(22, 17, 22, 17);
            void Sing(bool atOnce) { for (var i = 0; i < rows.Length; i++) rows[i].Show(i.CompareTo(_at), Math.Abs(i - _at), atOnce); }
            Sing(true);
            var turn = new DispatcherTimer(TimeSpan.FromSeconds(1.8), DispatcherPriority.Background, (_, _) => { _at = (_at + 1) % rows.Length; Sing(false); });
            turn.Stop();
            this.While(turn.Start, turn.Stop);
        }
    }
}
