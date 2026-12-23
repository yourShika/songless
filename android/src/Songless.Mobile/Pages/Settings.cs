using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

/// <summary>The settings as a sheet with its own little stack of pages (SettingsView.swift).</summary>
public sealed partial class SettingsSheet : Panel, IPages
{
    private static AppModel Model => AppModel.Current;
    private readonly List<(string Title, Action<Stack> Fill)> _pages = [];
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private readonly Panel _bar = new() { Height = 44, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 18, 16, 0) };
    private readonly Motion _slide;

    public SettingsSheet()
    {
        _slide = new Motion(this, v => { _scroll.RenderTransform = new TranslateTransform(v * Bounds.Width * 0.3, 0); _scroll.Opacity = 1 - Math.Abs(v); });
        Children.Add(_scroll);
        Children.Add(new Border { Height = 70, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Background = Look.Sheet, OpacityMask = Fading() });
        Children.Add(_bar);
        _pages.Add((L.T("Settings"), Main));
        Write();
        void Again() => Write();
        this.While(() => { Model.SessionChanged += Again; L.Changed += Again; Look.Changed += Again; }, () => { Model.SessionChanged -= Again; L.Changed -= Again; Look.Changed -= Again; });
    }

    private static LinearGradientBrush Fading() => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new(Colors.Black, 0), new(Colors.Black, 0.6), new(Colors.Transparent, 1) },
    };

    /// <summary>Opens one page of it.</summary>
    public SettingsSheet To(ProviderId id) { Open(id.DisplayName(), c => Account(c, id)); return this; }

    public SettingsSheet ToPlayback() { Open(L.T("Playback"), Playback); return this; }

    private void Open(string title, Action<Stack> fill)
    {
        _pages.Add((title, fill));
        Write();
        _scroll.Offset = default;
        _slide.Set(0.9);
        _slide.Spring(0, 0.35, 1);
    }

    private void Back() => GoBack();

    public bool GoBack()
    {
        if (_pages.Count == 1) return false;
        _pages.RemoveAt(_pages.Count - 1);
        Write();
        _slide.Set(-0.9);
        _slide.Spring(0, 0.35, 1);
        return true;
    }

    private void Write()
    {
        var (title, fill) = _pages[^1];
        _bar.Children.Clear();
        _bar.Children.Add(Ui.Text(_pages.Count == 1 && !_alone ? L.T(_root) : title, Style.Headline).Center());
        if (_pages.Count > 1) _bar.Children.Add(Glassy.Circle("chevron.left", Back, L.T("Back")).At(HorizontalAlignment.Left));
        else
            _bar.Children.Add(new Press
            {
                Shrink = 0.92, HorizontalAlignment = HorizontalAlignment.Right, OnTap = () => Sheet.CloseFrom(this),
                Child = Ui.Rounded(Ui.Icon("checkmark", 20, Look.OnAccent).Center(), Look.Accent, 22).Frame(44, 44),
            }.Named(L.T("Done")));
        DressBar();
        var column = new Stack { Margin = new Thickness(16, 80, 16, 40 + (Shell.Current?.Safe.Bottom ?? 0)) };
        fill(column);
        _scroll.Content = column;
    }

    // MARK: Forms

    private static void Section(Stack into, string? header, string? footer, params Control?[] rows)
    {
        if (header is not null) into.Children.Add(Ui.Text(header, Style.Headline, Look.Secondary).Pad(16, 0, 16, 8));
        var column = new Stack();
        foreach (var row in rows.OfType<Control>())
        {
            if (column.Children.Count > 0) column.Children.Add(Ui.Divider(16, 16));
            column.Children.Add(row);
        }
        into.Children.Add(new Border { Background = Look.IsDark ? Look.Solid(Color.Parse("#2C2C2E")) : Look.Card, CornerRadius = new CornerRadius(26), ClipToBounds = true, Child = column });
        if (footer is not null) into.Children.Add(Ui.Text(footer, Style.Footnote, Look.Secondary, lines: 16).Pad(16, 8, 16, 0));
        into.Children.Add(new Border { Height = 28 });
    }

    /// <param name="brief">What the value says where all of it has no room.</param>
    private static Control Tile(string title, string symbol, Color color, string? value, Action tapped, string? brief = null) => new RowPress
    {
        OnTap = tapped, Height = 54,
        Child = Ui.Row(12, Parts.ColorTile(symbol, color, 30), // A long value is what gets shorter, not the name.
            value is null ? Ui.Text(title).Grow() : Ui.Text(title), value is null ? null : brief is not null ? new Shortened(value, brief).Grow() : Ui.Text(value, Style.Body, Look.Secondary).Do(t => t.TextAlignment = TextAlignment.Right).Grow(),
            Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(16),
    }.Named(title);

    private sealed class Shortened : Panel
    {
        private readonly string _whole, _brief;
        private readonly TextBlock _words = Ui.Text("", Style.Body, Look.Secondary).Do(t => t.TextAlignment = TextAlignment.Right);

        public Shortened(string whole, string brief)
        {
            (_whole, _brief) = (whole, brief);
            Children.Add(new Fit { Child = _words });
        }

        protected override Size MeasureOverride(Size available)
        {
            _words.Text = PlayerViews.Scrubber.WidthOf(_whole, _words.FontSize) <= available.Width ? _whole : _brief;
            return base.MeasureOverride(available);
        }
    }

    private static Control Switch(string title, bool on, Action<bool> set)
    {
        var toggle = new Toggle(on) { Changed = set };
        return new Press { Shrink = 1, Dim = 1, MinHeight = 54, OnTap = toggle.Flip, Child = Ui.Row(12, Ui.Text(title, lines: 3).Grow(), toggle).Pad(16, 5, 16, 5) }.Named(title);
    }

    private Control Choice(string title, bool picked, Action tapped) => new RowPress
    {
        OnTap = () => { Haptics.Selection(); tapped(); Write(); }, Height = 52, IsChecked = picked,
        Child = Ui.Row(12, Ui.Text(title).Grow(), picked ? Ui.Icon("checkmark", 18, Look.Accent) : null).PadX(16),
    }.Named(title);

    private static Control Words(string text) => Ui.Text(text, Style.Body, lines: 12).Pad(16, 14, 16, 14);

    private static Control Link(string text, Action tapped, IBrush? color = null) => new RowPress { OnTap = tapped, Height = 52, Child = Ui.Text(text, Style.Body, color ?? Look.Accent).PadX(16) }.Named(text);

    private static void Keep() => Model.Settings.Save();

    // MARK: Pages

    private void Main(Stack into)
    {
        var signedOut = Model.Provider(ProviderId.YouTubeMusic)?.IsSignedIn != true || Model.Provider(ProviderId.SoundCloud)?.IsSignedIn == false;
        Section(into, L.T("Services"), signedOut ? L.T("YouTube Music and SoundCloud work without an account. Sign in to see your library and like songs.") : null,
            [.. Model.Providers.Select(p => new RowPress
            {
                OnTap = () => Open(p.Id.DisplayName(), c => Account(c, p.Id)), Height = 64,
                Child = Ui.Row(12, Mark(p.Id, 32), Ui.Column(1, Ui.Text(p.Id.DisplayName()), Ui.Text(Status(p), Style.Subheadline, Look.Secondary)).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).PadX(16),
            }.Named(p.Id.DisplayName()))]);
        var s = Model.Settings;
        Section(into, null, null,
            Tile(L.T("Playback"), "play.fill", Look.Tint("songless"), null, () => Open(L.T("Playback"), Playback)),
            Tile(L.T("Transitions"), "arrow.triangle.merge", Look.Tint("purple"), TransitionsNow(), () => Open(L.T("Transitions"), Transitions), PlaysExperimental ? "Experimental" : null),
            Tile(L.T("Equalizer"), "slider.vertical.3", Look.Tint("indigo"), EqualizerNow(), () => Open(L.T("Equalizer"), EqualizerPage)),
            Tile(L.T("Now Playing"), "play.rectangle.fill", Look.Tint("pink"), null, () => Open(L.T("Now Playing"), NowPlaying)),
            AutoModeRow(),
            Tile(L.T("Downloads"), "arrow.down.circle.fill", Look.Tint("green"), Center.SavedSongs.Count > 0 ? DownloadCenter.Size(Center.TotalBytes) : null, () => Open(L.T("Downloads"), DownloadSettings)),
            Tile(L.T("Suggestions"), "wand.and.sparkles", Look.Tint("teal"), null, () => Open(L.T("Suggestions"), Suggested)));
        Section(into, null, L.T(DiscordPresence.IsAvailable ? "While it's on, songs you play don't go to History, Stats or your Discord status." : "While it's on, songs you play don't go to History or Stats."),
            PrivateRow());
        Section(into, null, null,
            Tile(L.T("Appearance"), "circle.lefthalf.filled", Look.Tint("indigo"), L.T(s.Theme switch { "light" => "Light", "dark" => "Dark", _ => "Automatic" }), () => Open(L.T("Appearance"), Appearance)),
            Tile(L.T("Accent Color"), "paintpalette.fill", Look.Tint("songless"), null, () => Open(L.T("Accent Color"), AccentColor)),
            Tile(L.T("Language"), "globe", Look.Tint("blue"), LanguageName(s.Language), () => Open(L.T("Language"), Language)));
        Section(into, null, null, HubRow(), DiscordRow(), BackupRow(), LinksRow());
        Section(into, null, null, Tile(L.F("About %@", "Songless"), "info.circle.fill", Look.Tint("gray"), null, () => Open(L.F("About %@", "Songless"), About)));
    }

    private static Control Mark(ProviderId id, double size) => new Border
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.24), Background = Look.Solid(Look.Brand(id)), VerticalAlignment = VerticalAlignment.Center,
        Child = Ui.Icon(Look.MarkSymbol(id), size * 0.54, Brushes.White).Center(),
    };

    private static string Status(IMusicProvider p) => p.AuthStatus.State switch
    {
        AuthState.SignedIn => p.AuthStatus.Account?.Name ?? "", AuthState.SigningIn => L.T("Signing in…"), AuthState.Failed => L.T("Couldn't sign in"), _ => L.T("Not signed in"),
    };

    private void Account(Stack into, ProviderId id)
    {
        if (Model.Provider(id) is not { } provider) return;
        var account = provider.AuthStatus.Account;
        var head = Ui.Row(14, Mark(id, 48), Ui.Column(2, Ui.Text(provider.IsSignedIn ? account?.Name : id.DisplayName(), Style.Headline),
            Ui.Text(provider.IsSignedIn ? account?.Detail ?? id.DisplayName() : L.T("Not signed in"), Style.Subheadline, Look.Secondary)).Grow()).Pad(16, 14, 16, 14);
        Section(into, null, id == ProviderId.Spotify && !provider.IsSignedIn ? L.T("Songless on Android signs in to Spotify with your own free Client ID. Spotify songs play from YouTube Music, or with Premium in the Spotify app.") : null, head,
            provider.AuthStatus.State == AuthState.Failed ? Words(provider.AuthStatus.Message ?? "") : null,
            provider.IsSignedIn ? null : Link(L.T(id switch { ProviderId.YouTubeMusic => "Sign In with Google", ProviderId.Spotify => "Sign In to Spotify", _ => "Sign In to SoundCloud" }), () => Platform.Current.ShowSignIn(id, Model)));
        if (id == ProviderId.Spotify)
        {
            var field = new Field(L.T("32-character Client ID")) { Text = Model.Settings.SpotifyClientId, Background = Brushes.Transparent };
            field.TextChanged += (_, _) => { Model.Settings.SpotifyClientId = field.Text?.Trim() is { Length: > 0 } t ? t : null; Keep(); };
            Section(into, L.T("Client ID"), L.T("Create a free app at developer.spotify.com, add http://127.0.0.1:43827/callback as its Redirect URI, and paste its Client ID here."), field,
                Link(L.T("Open the Spotify Dashboard"), () => Platform.Current.OpenLink(new Uri("https://developer.spotify.com/dashboard"))));
        }
        AccountMore(into, id);
        if (provider.IsSignedIn)
            Section(into, null, null, Link(L.T("Sign Out"), () => Ask.Show(L.F("Sign out of %@?", id.DisplayName()), L.T("Your Songless playlists and downloads stay."),
                (L.T("Sign Out"), true, async () =>
                {
                    try { await provider.TrySignOutAsync(); await Platform.Current.ClearWebSignInAsync(id); } catch (Exception e) { Model.Report(e); }
                }), (L.T("Cancel"), false, null)), Look.Red));
    }

    private void Playback(Stack into)
    {
        var s = Model.Settings;
        Section(into, null, L.T("When the queue ends, keep playing similar music."), Switch(L.T("Autoplay"), Model.Player.Autoplay, on => { Model.Player.Autoplay = s.Autoplay = on; Keep(); }));
        Section(into, null, L.T("Plays songs at a similar volume."), Switch(L.T("Sound Check"), Model.Player.NormalizationEnabled, on => { Model.Player.NormalizationEnabled = s.Normalize = on; Keep(); }));
        MainServiceRows(into);
        Section(into, L.T("When a Song Can't Play"), L.T("When Spotify can't play a song, or SoundCloud can't play it in full (a Go+ preview, protected or blocked here), plays the same song from YouTube Music instead."),
            Switch(L.T("Play from YouTube Music Instead"), s.YouTubeStandIn, on => { s.YouTubeStandIn = on; Keep(); }));
        PlaybackMore(into);
        Section(into, null, L.T("Hides tags such as (Official Video) or [Lyrics] in song titles. The songs themselves stay the same."), Switch(L.T("Clean Up Song Titles"), s.CleanTitles, on => { s.CleanTitles = TitleNoise.Enabled = on; Keep(); }));
    }

    private void NowPlaying(Stack into)
    {
        var s = Model.Settings;
        CanvasRow(into);
        PictureRow(into);
        LyricsRows(into);
        Section(into, null, L.T("The progress bar takes a color from the song's cover, bright enough to stand out. Off, it is white."), Switch(L.T("Song-Colored Progress Bar"), s.SongColoredProgress, on => { s.SongColoredProgress = on; Keep(); }));
        NowPlayingMore(into);
    }

    private void Appearance(Stack into)
    {
        var s = Model.Settings;
        Section(into, null, null, [.. new[] { ("system", "Automatic"), ("light", "Light"), ("dark", "Dark") }.Select(t => Choice(L.T(t.Item2), s.Theme == t.Item1, () =>
        {
            s.Theme = t.Item1;
            Keep();
            Shell.Current.FollowSystemLook();
        }))]);
        Section(into, null, L.T("Bars and menus become plain instead of glass. Saves energy, and helps if scrolling stutters."),
            Switch(L.T("Reduce Transparency"), s.ReduceTransparency, on =>
            {
                s.ReduceTransparency = Frost.IsOff = on;
                Keep();
                Look.Refresh();
            }));
    }

    private static readonly (string Name, string Hex)[] Presets =
        [("Red", "#E5484D"), ("Orange", "#F0803C"), ("Yellow", "#E5B800"), ("Green", "#3FB65F"), ("Blue", "#3D8BFD"), ("Purple", "#9B6BF2"), ("Pink", "#EC5FA4"), ("Gray", "#9A9EA6")];

    private void AccentColor(Stack into)
    {
        var grid = new UniformGrid { Columns = 5, RowSpacing = 16, Margin = new Thickness(10, 18) };
        foreach (var (name, choice) in new[] { ("Automatic", AccentShades.Automatic), ("Songless", AccentShades.Own) }.Concat(Presets))
        {
            var picked = Model.Settings.Accent == choice;
            var shades = Look.Shades(choice);
            var c = Look.IsDark ? shades.Light2 : shades.Dark1;
            var color = Color.FromRgb(c.R, c.G, c.B);
            var symbol = picked ? "checkmark" : choice == AccentShades.Automatic ? "music.note" : null;
            var disc = new Border
            {
                Width = 52, Height = 52, CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(picked ? 2 : 0), BorderBrush = Look.Solid(color),
                Child = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(21), Background = Look.Solid(color), Child = symbol is null ? null : Ui.Icon(symbol, 19, Look.OnAccent).Center() }.Center(),
            };
            grid.Children.Add(new Press
            {
                Shrink = 0.92, OnTap = () => { Model.Settings.Accent = choice; Keep(); Look.SetAccent(choice); Model.FollowSong(); },
                Child = Ui.Column(4, disc.Center(), Ui.Text(name == "Songless" ? name : L.T(name), Style.Caption, Look.Secondary).Centered()),
            }.Named(L.T(name)));
        }
        Section(into, null, L.T("Buttons, switches and the playing song. Automatic takes the color from the song's cover; a gray cover gets Songless's sea green."), grid);
        OwnAccent(into);
    }

    /// <summary>Your Own (the iPhone's and Windows' color picker): a hue and how strong it is, used when the finger lets go.</summary>
    private static void OwnAccent(Stack into)
    {
        var own = OpenMusic.Core.Support.AccentShades.Rgb.Parse(Model.Settings.Accent);
        var (hue, strength) = own is { } start ? Hsv(start) : (170.0, 0.7);
        var preview = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17) };
        void Show()
        {
            var c = FromHsv(hue, strength);
            preview.Background = Look.Solid(Color.FromRgb(c.R, c.G, c.B));
        }
        void Apply()
        {
            var hex = FromHsv(hue, strength).Hex;
            Model.Settings.Accent = hex;
            Keep();
            Look.SetAccent(hex);
            Model.FollowSong();
        }
        Show();
        var hues = new Views.Slider(hue, 0, 359, 1) { Changed = v => { hue = v; Show(); }, Done = Apply }.Named(L.T("Hue"));
        var strengths = new Views.Slider(strength * 100, 25, 100, 1) { Changed = v => { strength = v / 100; Show(); }, Done = Apply }.Named(L.T("Saturation"));
        Section(into, L.T("Your Own"), L.T("Your own color is used when you let go of a slider."),
            Ui.Column(10, Ui.Row(12, preview, Ui.Text(L.T("Hue"), Style.Body)), hues, Ui.Text(L.T("Saturation"), Style.Body), strengths).Pad(16, 12, 16, 12));
    }

    /// <summary>A color's hue (0 to 360) and saturation (0 to 1).</summary>
    private static (double Hue, double Saturation) Hsv(OpenMusic.Core.Support.AccentShades.Rgb c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        var hue = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return ((hue + 360) % 360, max == 0 ? 0 : Math.Clamp(d / max, 0.25, 1));
    }

    /// <summary>A hue and saturation at nine tenths of full brightness (the shades come from it).</summary>
    private static OpenMusic.Core.Support.AccentShades.Rgb FromHsv(double hue, double saturation)
    {
        const double value = 0.9;
        var c = value * saturation;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - c;
        var (r, g, b) = (hue % 360) switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        byte B(double v) => (byte)Math.Round((v + m) * 255);
        return new(B(r), B(g), B(b));
    }

    private static string LanguageName(string setting) => setting switch { "en" => "English", "de" => "Deutsch", "pl" => "Polski", _ => L.T("Automatic") };

    private void Language(Stack into) => Section(into, null, null, [.. new[] { "system", "en", "de", "pl" }.Select(l => Choice(LanguageName(l), Model.Settings.Language == l, () =>
    {
        Model.Settings.Language = l;
        Keep();
        L.Apply(l);
    }))]);

    private async void CheckForUpdates()
    {
        if (Model.Updates.IsChecking) return;
        try
        {
            var asked = Model.Updates.CheckAsync();
            Write();
            var found = await asked;
            if (found is null) Model.Show(L.T("You have the latest version."), "checkmark");
            else Shell.Current.Present(new Sheet(new UpdateSheet(Model, found)));
        }
        catch (Exception e)
        {
            Log.Error("update check", e);
            Model.Show(L.T("Couldn't check for updates"), "exclamationmark.triangle");
        }
        Write();
    }

    private void About(Stack into)
    {
        var logo = new Image { Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Songless.Mobile/Assets/icon.png"))), Width = 84, Height = 84 };
        RenderOptions.SetBitmapInterpolationMode(logo, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        Section(into, null, null, Ui.Column(8, new Border { Width = 84, Height = 84, CornerRadius = new CornerRadius(20), ClipToBounds = true, Child = logo }.Center(), Ui.Text("Songless", Style.Title2, weight: FontWeight.SemiBold).Centered(),
            Ui.Text(L.F("Version %@", Platform.Current.Version), Style.Subheadline, Look.Secondary).Centered()).Pad(16, 20, 16, 20));
        Section(into, null, L.T("Songless asks GitHub for a newer version at most every six hours and says nothing about you."),
            Link(L.T(Model.Updates.IsChecking ? "Checking for updates…" : "Check for Updates"), CheckForUpdates),
            Switch(L.T("Check for updates automatically"), Model.Settings.CheckForUpdates, on => { Model.Settings.CheckForUpdates = on; Keep(); }));
        Section(into, null, L.T("Also offer test versions published before a release."),
            Switch(L.T("Include Prereleases"), Model.Settings.UpdatePrereleases, on => { Model.Settings.UpdatePrereleases = on; Keep(); }));
        News(into);
        Section(into, null, null, Words(L.T("YouTube Music, Spotify and SoundCloud in one player, with your own playlists across all of them. No account of ours, no server of ours: everything stays on your phone, or on a server you run yourself.")));
        Section(into, null, null, Tile(L.T("Made by yourShika"), "person.crop.circle.fill", Look.Tint("songless"), null, () => Platform.Current.OpenLink(new Uri("https://github.com/yourShika"))));
        AboutMore(into);
        Section(into, L.T("Acknowledgements"), null, Words("Avalonia (MIT), Skia (BSD), Inter (SIL OFL 1.1), Phosphor Icons (MIT), AndroidX Media3 (Apache 2.0)"),
            Link(L.T("Licenses"), () => Open(L.T("Licenses"), Licenses)));
    }

    private void Licenses(Stack into)
    {
        List<(string Name, string Text)> parts = [("Songless", Shipped("LICENSE"))];
        foreach (var part in ("\n" + Shipped("THIRD-PARTY-NOTICES.txt")).Split("\n@@ ", StringSplitOptions.RemoveEmptyEntries))
            if (part.IndexOf('\n') is > 0 and var end) parts.Add((part[..end].Trim(), part[end..].Trim()));
        if (Platform.Current.DiscordNotices is { Length: > 0 } notices) parts.Add(("Discord Social SDK", notices));
        Section(into, null, null, [.. parts.Select(p => Link(p.Name, () => Open(p.Name, page => Pieces(page, p.Text)), Look.Label))]);
    }

    private static string Shipped(string name)
    {
        using var stream = typeof(SettingsSheet).Assembly.GetManifestResourceStream(name);
        return stream is null ? "" : new StreamReader(stream).ReadToEnd().Replace("\r", "");
    }

    /// <summary>A long text, a piece at a time: the next one is laid out when it is asked for.</summary>
    private static void Pieces(Stack into, string text)
    {
        var lines = text.Split('\n');
        var at = 0;
        Press? more = null;
        void Add()
        {
            if (more is not null) into.Children.Remove(more);
            into.Children.Add(Ui.Text(string.Join('\n', lines.Skip(at).Take(250)), Style.Footnote, Look.Secondary, lines: 100000).PadX(4));
            if ((at += 250) < lines.Length) into.Children.Add(more = new Press { OnTap = Add, Height = 52, Child = Ui.Text(L.T("Show More"), Style.Body, Look.Accent).Center() }.Named(L.T("Show More")));
        }
        Add();
    }
}

/// <summary>iOS's switch.</summary>
public sealed class Toggle : Control
{
    private readonly Motion _slide;

    public Toggle(bool on)
    {
        (Width, Height) = (64, 28);
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        IsOn = on;
        _slide = new Motion(this, _ => InvalidateVisual());
        _slide.Set(on ? 1 : 0);
    }

    public bool IsOn { get; private set; }
    public Action<bool>? Changed { get; set; }

    public void Flip()
    {
        IsOn = !IsOn;
        Haptics.Selection();
        _slide.Spring(IsOn ? 1 : 0, 0.3, 0.85);
        Changed?.Invoke(IsOn);
    }

    public override void Render(DrawingContext context)
    {
        var v = Math.Clamp(_slide.Value, 0, 1);
        var off = Look.IsDark ? Color.Parse("#48484A") : Color.Parse("#E0E0E4");
        context.DrawRectangle(Look.Solid(off.Mix(Look.Accent.Color, v)), null, new RoundedRect(new Rect(Bounds.Size), Bounds.Height / 2));
        const double knob = 38;
        var x = 2 + (Bounds.Width - knob - 4) * v;
        context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(x, 2, knob, Bounds.Height - 4), (Bounds.Height - 4) / 2));
    }
}
