using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

public sealed partial class RecapView
{
    private ListeningStats Stats => _numbers.Stats;
    private bool HasSongs => Stats.TopSongs.Any(s => !ImportedSong.IsNameOnly(s.Track));

    private static TextBlock Words(string text, Style style, double opacity = 1, FontWeight weight = FontWeight.Bold, int lines = 4) => Ui.Text(text, style, Look.White(opacity), weight, lines);

    private static TextBlock Huge(string text, double size, int lines = 2) => Ui.Text(text, Style.LargeTitle, Brushes.White, FontWeight.Black, lines)
        .Do(t => { t.FontSize = size; t.LineHeight = size * 1.12; t.LetterSpacing = -size * 0.03; });

    private Control Content(RecapPage page) => page switch
    {
        RecapPage.Intro => Intro(),
        RecapPage.Minutes => Minutes(),
        RecapPage.Services => Services(),
        RecapPage.TopArtist => TopArtist(),
        RecapPage.Artists => Artists(),
        RecapPage.TopSong => TopSong(),
        RecapPage.Songs => Songs(),
        RecapPage.Clock => Clock(),
        RecapPage.Discoveries => Discoveries(),
        RecapPage.Months => Months(),
        RecapPage.Days => Days(),
        RecapPage.FirstSong => FirstSong(),
        RecapPage.OnRepeat => OnRepeat(),
        _ => Summary(),
    };

    private Control Intro()
    {
        var name = Huge(_span.BigTitle(), _span.Kind == RecapKind.Year ? 110 : 76, 1).Centered();
        name.TextTrimming = TextTrimming.None;
        return Ui.Layers(
            Ui.Column(12, _span.Kind == RecapKind.Week ? null : new Rise(0, Words(Pick("Your", "Press play on"), Style.Title).Centered()),
                new Rise(0.15, new Viewbox { Child = name, StretchDirection = StretchDirection.DownOnly }),
                new Rise(0.35, Words(_span.Kind == RecapKind.Week ? _span.Title() : Pick("in music", "one more time"), Style.Title).Centered())).At(HorizontalAlignment.Stretch),
            new Rise(0.7, Words(L.T("Everything you played in Songless, from YouTube Music, Spotify and SoundCloud together."), Style.Headline, 0.85, FontWeight.SemiBold).Centered()).Bottom());
    }

    private Control Minutes()
    {
        var (minutes, days) = (Stats.Minutes, Stats.Minutes / 1440.0);
        var compared = _span.Kind == RecapKind.Year
            ? days >= 1 ? L.F("That's %@ days of music.", days.ToString("0.0", L.Culture)) : L.F("That's %lld hours of music.", minutes / 60)
            : _numbers.Compared();
        return Ui.Column(14, new Rise(0, Words(_span.Kind == RecapKind.Year ? Pick("This year you listened for", "All together you listened for") : L.T("You listened for"), Style.Title2)),
            new Rise(0.2, new CountUp(minutes, 84, FontWeight.Black, Brushes.White, 2.2, 0.3).Leading()),
            new Rise(0.4, Words(L.F("[label] %lld minutes", minutes), Style.LargeTitle, weight: FontWeight.ExtraBold)),
            compared is null ? null : new Rise(1.6, Words(compared, Style.Title3, 0.85, FontWeight.SemiBold)),
            new Rise(2, Words(L.F("%lld plays · %lld different songs", Stats.Plays, Stats.Songs), Style.Headline, 0.75, FontWeight.SemiBold)));
    }

    private Control Services() => Ui.Column(20, new Rise(0, Words(L.T("One app, every service"), Style.LargeTitle, weight: FontWeight.ExtraBold)),
        new Rise(0.2, Words(L.F("Most of your music came from %@.", Stats.Services[0].Service.DisplayName()), Style.Title3, 0.85, FontWeight.SemiBold)),
        new Rise(0.4, Ui.Rounded(Charts.Services(Stats.Services, onDark: true, delay: 0.6), Look.Solid(Colors.Black.Fade(0.3)), 20, new Thickness(18))));

    private Control TopArtist()
    {
        var artist = Stats.TopArtists[0];
        return Ui.Column(18, new Rise(0, Words(Pick("Your top artist", "The artist you came back to most"), Style.Title2, 0.9).Centered()),
            new Rise(0.2, new ArtworkView(artist.Artwork) { IsCircle = true, Width = 230, Height = 230, Placeholder = "music.mic" }.Center(), turns: true),
            new Rise(0.7, Huge(artist.Name, 40).Centered()),
            new Rise(1, Words(L.F("%lld plays · %lld minutes", artist.Plays, artist.Minutes), Style.Headline, 0.85, FontWeight.SemiBold).Centered()));
    }

    private static Control Line(int at, Control picture, string title, string detail, int side) => new Rise(0.25 + at * 0.18,
        Ui.Row(14, Words((at + 1).ToString(), Style.Title, weight: FontWeight.Black).Frame(width: 30), picture.Frame(58, 58),
            Ui.Column(2, Words(title, Style.Title3, lines: 1), Words(detail, Style.Subheadline, 0.75, FontWeight.Medium, 1)).Grow()), side);

    private Control Artists() => Ui.Column(14, [new Rise(0, Words(Pick("Your top artists", "Who you listened to most"), Style.LargeTitle, weight: FontWeight.ExtraBold)),
        .. Stats.TopArtists.Take(5).Select((a, i) => Line(i, new ArtworkView(a.Artwork) { IsCircle = true, Placeholder = "music.mic" }, a.Name, L.F("%lld plays", a.Plays), Variant % 2 == 0 ? 1 : -1))]);

    private Control TopSong()
    {
        var song = Stats.TopSongs[0];
        var angle = new RotateTransform();
        _turns = time => angle.Angle = time / 6 * 360 % 360;
        static Control Ring(double share) => new Border { Width = 220 * share, Height = 220 * share, CornerRadius = new CornerRadius(110), BorderThickness = new Thickness(1), BorderBrush = Look.White(0.08) }.Center();
        var record = Ui.Layers(new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(110) }, Ring(0.92), Ring(0.82), Ring(0.72), Ring(0.62),
            new ArtworkView(song.Track.Artwork) { IsCircle = true, Width = 90, Height = 90 }.Center(),
            new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Brushes.Black }.Center()).Frame(220, 220);
        record.RenderTransform = angle;
        var title = Pick(_span.Kind switch { RecapKind.Year => "Your song of the year", RecapKind.Month => "Your song of the month", _ => "Your song of the week" }, "One song stood out");
        return Ui.Column(18, new Rise(0, Words(title, Style.Title2, 0.9).Centered()),
            new Slide(0.2, record, new ArtworkView(song.Track.Artwork) { CornerRadius = 10, Width = 220, Height = 220 }).Frame(330, 220).Center(),
            new Rise(0.8, Ui.Column(6, Huge(song.Track.DisplayTitle, 34).Centered(), Words(song.Track.ArtistLine, Style.Title3, 0.85, FontWeight.SemiBold, 1).Centered())),
            new Rise(1.1, Words(L.F("You played it %lld times.", song.Plays), Style.Headline, 0.85, FontWeight.SemiBold).Centered()),
            // A song an import only names can't be played.
            ImportedSong.IsNameOnly(song.Track) ? null : new Rise(1.3, Pill("play.fill", L.T("Play"), () => Play([song.Track]))));
    }

    /// <summary>The record slides out of its sleeve.</summary>
    private sealed class Slide : Panel
    {
        private readonly Motion _motion;
        private readonly double _delay;

        public Slide(double delay, Control record, Control sleeve)
        {
            _delay = delay;
            var holder = new Decorator { Child = record }.Center();
            Children.Add(holder);
            Children.Add(sleeve.Center());
            _motion = new Motion(this, v =>
            {
                Opacity = Math.Clamp(v, 0, 1);
                holder.RenderTransform = new TranslateTransform(62 * v, 0);
                sleeve.RenderTransform = new TranslateTransform(-48 * v, 0);
            });
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (Motion.Reduced) { _motion.Set(1); return; }
            _motion.Set(0);
            DispatcherTimer.RunOnce(() => _motion.Spring(1, 1.1, 0.75), TimeSpan.FromSeconds(_delay));
        }
    }

    private Control Songs()
    {
        var column = Ui.Column(14, [new Rise(0, Words(Pick("Your top songs", "The songs that carried your year"), Style.LargeTitle, weight: FontWeight.ExtraBold)),
            .. Stats.TopSongs.Take(5).Select((s, i) => Line(i, new ArtworkView(s.Track.Artwork), s.Track.DisplayTitle, s.Track.ArtistLine, Variant % 2 == 0 ? -1 : 1))]);
        if (HasSongs) column.Children.Add(new Rise(1.4, Pill("play.fill", L.T("Play Your Top Songs"), PlayTop).Leading()));
        return column;
    }

    private Control Clock() => Ui.Column(18, new Rise(0, Huge(RecapText.KindTitle(Stats.Hours), 46)), new Rise(0.2, Words(RecapText.KindLine(Stats.Hours), Style.Title3, 0.85, FontWeight.SemiBold)),
        new Rise(0.4, Charts.Hours(Stats.Hours, () => Colors.White, Look.White(0.8), 0.5).Frame(height: 170)),
        new Rise(1.5, Words(L.F("Most played at %@", DayNames.Hour(ListeningStats.PeakHour(Stats.Hours) ?? 0)), Style.Headline, 0.8, FontWeight.SemiBold)));

    private Control Discoveries()
    {
        static Control Fact(double delay, int value, string label) => new Rise(delay, Ui.Column(2, new CountUp(value, 60, FontWeight.Black, Brushes.White, 1.2, delay + 0.2).Leading(),
            Words(L.F(label, value), Style.Headline, 0.8, FontWeight.SemiBold)));
        return Ui.Column(24, new Rise(0, Words(L.T("New to you"), Style.LargeTitle, weight: FontWeight.ExtraBold)),
            Fact(0.2, Stats.Discoveries, "[label] %lld songs you heard for the first time"),
            _span.Kind == RecapKind.Year || Stats.Streak >= 2 ? Fact(0.5, Stats.Streak, "[label] %lld days in a row with music, your longest streak") : null,
            // A week and a month have their own page for the days.
            _span.Kind == RecapKind.Year && Stats.BusiestDay is { } day
                ? new Rise(0.8, Ui.Column(4, Huge(DayNames.Long(day.Date), 36), Words(L.F("your biggest day: %lld minutes", day.Minutes), Style.Headline, 0.8, FontWeight.SemiBold))) : null);
    }

    private Control Months() => Ui.Column(18, new Rise(0, Words(L.T("Your year, month by month"), Style.LargeTitle, weight: FontWeight.ExtraBold)),
        new Rise(0.2, Words(L.F("%@ was your biggest month.", RecapText.MonthName(ListeningStats.BestMonth(Stats.Months) + 1)), Style.Title3, 0.85, FontWeight.SemiBold)),
        new Bars(Stats.Months, m => RecapText.MonthName(m + 1)[..1], () => Colors.White, 6, 5, 0.06, 0.4) { Height = 200, LabelInk = Look.White(0.8) });

    private Control Days()
    {
        var (best, week) = (_numbers.BestDay ?? 0, _span.Kind == RecapKind.Week);
        return Ui.Column(18, new Rise(0, Words(week ? L.T("Your week, day by day") : L.T("Your month, day by day"), Style.LargeTitle, weight: FontWeight.ExtraBold)),
            new Rise(0.2, Words(L.F("%@ was your biggest day: %lld minutes.", _span.BestDayName(best), _numbers.Days[best]), Style.Title3, 0.85, FontWeight.SemiBold)),
            new Bars(_numbers.Days, _span.DayLabel, () => Colors.White, week ? 10 : 3, week ? 6 : 2, week ? 0.08 : 0.02, 0.4) { Height = 200, LabelInk = Look.White(0.8) });
    }

    private Control Summary()
    {
        var card = new Border { CornerRadius = new CornerRadius(26), ClipToBounds = true, Child = Card(_span, Stats) };
        return Ui.Column(18, new Rise(0, card),
            new Rise(0.4, Ui.Row(12, Pill("square.and.arrow.up", L.T("Share"), Share, filled: true), HasSongs ? Pill("play.fill", L.T("Play"), PlayTop) : null).Center()),
            HasSongs ? new Rise(0.5, new Press
            {
                Height = 44, HorizontalAlignment = HorizontalAlignment.Center, OnTap = () => StatsPage.SaveTopSongs(Stats, $"{L.T("Top Songs")} {_span.Title()}"),
                Child = Ui.Row(7, Ui.Icon("text.badge.plus", 18, Brushes.White), Ui.Text(L.T("Save as Playlist"), Style.Subheadline, Brushes.White, FontWeight.SemiBold)).PadX(12),
            }) : null);
    }

    private static Control Pill(string icon, string text, Action tapped, bool filled = false) => new Press
    {
        Shrink = 0.94, OnTap = tapped, HorizontalAlignment = HorizontalAlignment.Center,
        Child = Ui.Rounded(Ui.Row(7, Ui.Icon(icon, 17, filled ? Brushes.Black : Brushes.White), Ui.Text(text, Style.Headline, filled ? Brushes.Black : Brushes.White)),
            filled ? Brushes.White : Look.White(0.2), 23, new Thickness(20, 12)),
    }.Named(text);

    private Control FirstSong()
    {
        var song = _numbers.FirstSong!;
        return Ui.Column(18, new Rise(0, Words(Pick("Your year began with", "It all started with"), Style.Title2, 0.9).Centered()),
            new Rise(0.2, new ArtworkView(song.Artwork) { CornerRadius = 16, Width = 220, Height = 220 }.Center(), turns: true),
            new Rise(0.8, Ui.Column(6, Huge(song.DisplayTitle, 34).Centered(), Words(song.ArtistLine, Style.Title3, 0.85, FontWeight.SemiBold, 1).Centered())));
    }

    private Control OnRepeat()
    {
        var on = _numbers.OnRepeat!;
        return Ui.Column(18, new Rise(0, Huge(L.T("On repeat"), 50).Centered()),
            new Fan(0.25, on.Track.Artwork, Math.Min(on.Plays, 5)).Frame(330, 220).Center(),
            new Rise(0.9, Ui.Column(6, Huge(on.Track.DisplayTitle, 30).Centered(), Words(on.Track.ArtistLine, Style.Title3, 0.85, FontWeight.SemiBold, 1).Centered())),
            new Rise(1.2, Ui.Column(2, Ui.Row(2, new CountUp(on.Plays, 54, FontWeight.Black, Brushes.White, 0.8, 1.2), Huge("×", 54)).Center(),
                Words(L.F("played on %@", DayNames.Long(on.Day.ToDateTime(TimeOnly.MinValue))), Style.Headline, 0.85, FontWeight.SemiBold).Centered())));
    }

    /// <summary>The song on repeat: its cover laid out again and again, fanning open.</summary>
    private sealed class Fan : Panel
    {
        private readonly Motion _motion;
        private readonly double _delay;

        public Fan(double delay, Artwork? artwork, int copies)
        {
            _delay = delay;
            copies = Math.Max(1, copies);
            // The outer ones first, so the middle one lies on top.
            var cards = Enumerable.Range(0, copies).OrderByDescending(i => Math.Abs(i - (copies - 1) / 2.0))
                .Select(i => (Spread: i - (copies - 1) / 2.0, Card: new ArtworkView(artwork) { CornerRadius = 12, Width = 160, Height = 160 }.Center())).ToList();
            foreach (var (_, card) in cards) Children.Add(card);
            _motion = new Motion(this, v =>
            {
                Opacity = Math.Clamp(v * 2, 0, 1);
                foreach (var (spread, card) in cards)
                    card.RenderTransform = new TransformGroup { Children = { new RotateTransform(spread * 9 * v), new TranslateTransform(spread * 34 * v, Math.Abs(spread) * 10 * v) } };
            });
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (Motion.Reduced) { _motion.Set(1); return; }
            _motion.Set(0);
            DispatcherTimer.RunOnce(() => _motion.Spring(1, 1.0, 0.7), TimeSpan.FromSeconds(_delay));
        }
    }

    private void Play(IReadOnlyList<Track> tracks)
    {
        Stop(true);
        _preview.Stop();
        Model.Play(tracks, new PlaybackContext(PlaybackContextKind.Other, L.F("Recap %@", _span.Title()), "recap"));
    }

    private void PlayTop() => Play([.. Stats.TopSongs.Select(s => s.Track).Where(t => !ImportedSong.IsNameOnly(t))]);

    private async void Share()
    {
        Stop(true);
        try { await Picture.ShareAsync(Card(_span, Stats), 360, "Songless " + _span.Id, L.F("Recap %@", _span.Title())); }
        catch (Exception e) { Model.Report(e); }
    }

    /// <summary>The summary to keep and share: the numbers and top fives on the Recap's colors (no covers, so it draws at
    /// once into a picture).</summary>
    public static Control Card(RecapSpan span, ListeningStats stats)
    {
        static Control Column(string title, IEnumerable<string> items) => Ui.Column(5, [Words(title.ToUpper(L.Culture), Style.Caption, 0.75, FontWeight.ExtraBold, 1),
            .. items.Select((item, i) => Words($"{i + 1}  {item}", Style.Subheadline, weight: FontWeight.SemiBold, lines: 1))]).Grow().Top();
        static Control Fact(int value, string label) => Ui.Column(0, Words(value.ToString("N0", L.Culture), Style.Title2, weight: FontWeight.Black, lines: 1),
            Words(L.F(label, value), Style.Caption, 0.75, FontWeight.SemiBold, 1));
        var name = Huge(span.Title(), span.Kind == RecapKind.Year ? 44 : 28, 1);
        var content = Ui.Column(18, Ui.Row(8, name.Grow(), Words("Songless", Style.Headline, 0.8, FontWeight.ExtraBold, 1)),
            Ui.Row(16, Column(L.T("Top Artists"), stats.TopArtists.Take(5).Select(a => a.Name)), Column(L.T("Top Songs"), stats.TopSongs.Take(5).Select(s => s.Track.DisplayTitle))),
            Ui.Row(22, Fact(stats.Minutes, "[label] %lld Minutes"), Fact(stats.Songs, "[label] %lld Songs"), Fact(stats.Artists, "[label] %lld Artists")),
            stats.Services.Count == 0 ? null : Ui.Row(8, [.. stats.Services.Select(s => Ui.Rounded(Words(s.Service.DisplayName(), Style.Caption, lines: 1), Look.Solid(Look.Brand(s.Service)), 12, new Thickness(9, 4)))]).Leading());
        content.Margin = new Thickness(24);
        return Ui.Layers(new ColorMesh(RecapText.Palettes[0]), new Border { Background = Look.Solid(Colors.Black.Fade(0.2)) }, content);
    }
}
