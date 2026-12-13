using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using Songless.Mobile.Pages;

namespace Songless.Mobile.Onboarding;

/// <summary>The introduction of a new install: Welcome, Your Music and, once the app has the hub, Your Other Devices. It
/// comes once; a finished one never comes back (FirstRunFlow.swift, FirstRunView.swift).</summary>
public sealed class FirstRunView : Panel, IOverlay
{
    private enum Step { Welcome, Music, Devices }

    /// <summary>Opens the pairing of the Songless Hub; without it there is no third step.</summary>
    public static Action? SetUpHub { get; set; }
    public static Func<bool> IsPaired { get; set; } = () => false;

    private readonly AppModel _model;
    private readonly Panel _page = new();
    private readonly Motion _slide, _leave;
    private Step _step;
    private ScrollViewer? _scroll;
    /// <summary>"Use without an account" on YouTube Music.</summary>
    private bool _withoutAccount;
    private bool _done;

    public event Action? Closed;

    public FirstRunView(AppModel model)
    {
        _model = model;
        Background = Look.Background;
        _slide = new Motion(this, v => { _page.RenderTransform = new TranslateTransform(v * Bounds.Width * 0.3, 0); _page.Opacity = 1 - Math.Abs(v); });
        _leave = new Motion(this, v => { RenderTransform = new TranslateTransform(0, v * Bounds.Height); if (v >= 1) Closed?.Invoke(); });
        Children.Add(new SongGlow(() => null, brand: true, fade: 0));
        Children.Add(_page);
        Write();
        this.While(() => { _model.SessionChanged += Write; Look.Changed += Write; Shell.Current.SafeAreaChanged += Write; },
            () => { _model.SessionChanged -= Write; Look.Changed -= Write; Shell.Current.SafeAreaChanged -= Write; });
    }

    /// <summary>At the start of the app: only where nothing was ever played, made or signed in to.</summary>
    public static async void ShowIfNew(Shell shell, AppModel model)
    {
        if (model.IsDemo || model.Settings.WelcomeDone) return;
        if (!model.PlayLog.IsEmpty || model.Mixes.All.Any()) { Remember(model); return; }
        var view = new FirstRunView(model);
        shell.Present(view);
        await model.ReadyAsync();
        // Android can bring the sign-ins back from its backup: then Songless was used before.
        if (view._step == Step.Welcome && model.Providers.Any(p => p.IsSignedIn)) view.Dismiss();
    }

    private static void Remember(AppModel model)
    {
        model.Settings.WelcomeDone = true;
        model.Settings.Save();
    }

    public void Dismiss()
    {
        if (_done) return;
        _done = true;
        Remember(_model);
        if (Motion.Reduced || Bounds.Height <= 0) Closed?.Invoke();
        else _leave.Ease(1, 0.35);
    }

    public bool GoBack()
    {
        if (_step == Step.Welcome) Platform.Current.Leave();
        else Go(_step - 1);
        return true;
    }

    /// <summary>The next step, or Home after the last.</summary>
    public void Next()
    {
        if (_step == Step.Devices || (_step == Step.Music && SetUpHub is null)) Dismiss();
        else Go(_step + 1);
    }

    private void Go(Step step)
    {
        var back = step < _step;
        _step = step;
        _scroll = null;
        Write();
        _slide.Set(back ? -0.9 : 0.9);
        _slide.Spring(0, 0.35, 1);
    }

    private void Write()
    {
        if (_done) return;
        _page.Children.Clear();
        var safe = Shell.Current.Safe;
        var (content, actions) = _step switch { Step.Welcome => Welcome(), Step.Music => Music(), _ => Devices() };
        actions.MaxWidth = 520;
        actions.Margin = new Thickness(24, 12, 24, 16 + safe.Bottom);
        content.MaxWidth = 560;
        content.Margin = new Thickness(24, safe.Top + (_step == Step.Welcome ? 80 : 64), 24, 20);
        // The same step written anew, after a sign-in: it stays where it was.
        var at = _scroll?.Offset ?? default;
        _scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = content, Offset = at };
        Grid.SetRow(actions, 1);
        _page.Children.Add(new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { _scroll, actions } });
        if (_step != Step.Welcome) _page.Children.Add(Glassy.Circle("chevron.left", () => GoBack(), L.T("Back")).At(HorizontalAlignment.Left, VerticalAlignment.Top).Pad(16, safe.Top + 8, 0, 0));
    }

    // MARK: Steps

    private (Control, Control) Welcome()
    {
        var logo = new Image { Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Songless.Mobile/Assets/icon.png"))) };
        RenderOptions.SetBitmapInterpolationMode(logo, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        var tile = new Border
        {
            Width = 132, Height = 132, CornerRadius = new CornerRadius(30), HorizontalAlignment = HorizontalAlignment.Center,
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 44, OffsetY = 8, Color = Look.Tint("songless").Fade(0.45) }),
            Child = new Border { CornerRadius = new CornerRadius(30), ClipToBounds = true, Child = logo },
        };
        return (Ui.Column(0, tile, Ui.Text("Songless", Style.LargeTitle, weight: FontWeight.Bold).Centered().Pad(0, 28, 0, 0),
            Ui.Text(L.T("YouTube Music, Spotify and SoundCloud in one fast player, with your own playlists across all of them."), Style.Title3, Look.Secondary, lines: 8).Centered().Pad(8, 10, 8, 0)), Primary(L.T("Get Started"), Next));
    }

    private (Control, Control) Music()
    {
        var cards = Ui.Column(14, [.. new[] { ProviderId.YouTubeMusic, ProviderId.Spotify, ProviderId.SoundCloud }.Select(_model.Provider).OfType<IMusicProvider>().Select(Service)]);
        var ready = _withoutAccount || _model.Providers.Any(p => p.IsSignedIn);
        var next = Primary(L.T("Continue"), Next);
        next.IsEnabled = ready;
        next.Opacity = ready ? 1 : 0.4;
        return (Titled("music.note.list", L.T("Your Music"), L.T("Play from YouTube Music, Spotify or both. SoundCloud works without an account. You can change this later in Settings."), cards),
            Ui.Column(12, ready ? null : Ui.Text(L.T("Choose how to use YouTube Music, or connect Spotify or SoundCloud, to continue."), Style.Footnote, Look.Secondary, lines: 4).Centered(), next));
    }

    private (Control, Control) Devices()
    {
        var paired = IsPaired();
        var hub = Card(Ui.Row(14, Parts.ColorTile("hifispeaker.2.fill", Look.Tint("songless"), 40).Top(), Ui.Column(3, Ui.Text("Songless Hub", Style.Headline),
            paired ? Done(L.T("Paired")) : Ui.Text(L.T("A small relay you run yourself, on a computer at home. Nothing goes through a cloud."), Style.Subheadline, Look.Secondary, lines: 6)).Grow()));
        var page = Titled("laptopcomputer.and.iphone", L.T("Your Other Devices"), L.T("With a Songless Hub, this phone and your computer see what the other plays, control it, and move playback between them."),
            Ui.Column(16, hub, Ui.Text(L.T("Optional. Songless works fully without it; you can set it up any time in Settings › Devices & Hub."), Style.Body, Look.Secondary, lines: 8).Centered()));
        if (paired) return (page, Primary(L.T("Done"), Dismiss));
        return (page, Ui.Column(12, Primary(L.T("Set Up the Hub"), () => { Dismiss(); SetUpHub?.Invoke(); }),
            new Press { Shrink = 1, Dim = 0.5, Height = 44, OnTap = Dismiss, Child = Ui.Text(L.T("Not Now"), Style.Body, Look.Accent, FontWeight.Medium).Center() }.Named(L.T("Not Now"))));
    }

    // MARK: Pieces

    private static Control Titled(string symbol, string title, string text, Control content) => Ui.Column(0,
        Parts.ColorTile(symbol, Look.Tint("songless"), 76).At(HorizontalAlignment.Center).Pad(0, 0, 0, 22), Ui.Text(title, Style.LargeTitle, weight: FontWeight.Bold, lines: 2).Centered(),
        Ui.Text(text, Style.Body, Look.Secondary, lines: 8).Centered().Pad(0, 10, 0, 28), content);

    private static Control Primary(string text, Action tapped) => Parts.Button(text, tapped).Do(b => b.HorizontalAlignment = HorizontalAlignment.Stretch).Named(text);

    private static Border Card(Control child) => new() { Background = Look.IsDark ? Look.Card : Look.Sheet, CornerRadius = new CornerRadius(24), BorderBrush = Look.Separator, BorderThickness = new Thickness(0.5), Padding = new Thickness(18), Child = child };

    private static Control Done(string text) => Ui.Row(6, Ui.Icon("checkmark.circle.fill", 17, Look.Solid(Look.Tint("green"))).Top(), Ui.Text(text, Style.Subheadline, Look.Label, lines: 2).Grow());

    private Control Service(IMusicProvider provider)
    {
        var (id, status) = (provider.Id, provider.AuthStatus);
        var free = id == ProviderId.YouTubeMusic && _withoutAccount;
        var account = status.Account?.Name ?? "";
        Control line = status.State switch
        {
            AuthState.SignedIn => Done(L.F(id == ProviderId.Spotify ? "Connected as %@" : "Signed in as %@", account)),
            AuthState.SigningIn => Ui.Text(L.T(id == ProviderId.Spotify ? "Connecting…" : "Signing in…"), Style.Subheadline, Look.Secondary),
            AuthState.Failed => Ui.Text(status.Message ?? L.T("Couldn't sign in"), Style.Subheadline, Look.Red, lines: 4),
            _ => free ? Done(L.T("Using without an account")) : Ui.Text(L.T(id switch
            {
                ProviderId.YouTubeMusic => "Browse and play for free, or sign in for your library and mixes.",
                ProviderId.Spotify => "Optional. Needs a free Client ID of your own; the songs play from YouTube Music.",
                _ => "Search and play without an account. Sign in for your likes, playlists and the artists you follow.",
            }), Style.Subheadline, Look.Secondary, lines: 6),
        };
        var head = Ui.Row(14, Parts.ServiceMark(id, 40).Top(), Ui.Column(3, Ui.Text(id.DisplayName(), Style.Headline), line).Grow());
        if (provider.IsSignedIn) return Card(head);
        Control buttons = id switch
        {
            ProviderId.YouTubeMusic when !free => new UniformGrid { Rows = 1, ColumnSpacing = 10, Children = { Quiet(L.T("Sign In with Google"), SignIn), Quiet(L.T("Use without an account"), () => { _withoutAccount = true; Haptics.Selection(); Write(); }) } },
            ProviderId.YouTubeMusic => Quiet(L.T("Sign In with Google"), SignIn),
            // Spotify asks for the listener's own Client ID first: its page in Settings has the field and the way to one.
            ProviderId.Spotify => Quiet(L.T("Connect"), () => Shell.Current.Present(new Sheet(SettingsSheet.ForAccount(id)))),
            _ => Quiet(L.T("Sign In"), SignIn),
        };
        return Card(Ui.Column(14, head, buttons));

        void SignIn() => Platform.Current.ShowSignIn(id, _model);
    }

    private static Control Quiet(string text, Action tapped) => new Press
    {
        Shrink = 0.96, OnTap = tapped,
        Child = Ui.Rounded(Ui.Text(text, Style.Subheadline, weight: FontWeight.SemiBold, lines: 2).Centered().Center(), Look.Fill, 24, new Thickness(12, 0)).Frame(height: 48),
    }.Named(text);
}
