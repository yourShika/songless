using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.Core.Support;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

/// <summary>The shell's Windows extras: full-screen lyrics and the taskbar jump list's commands.</summary>
public sealed partial class ShellPage
{
    private FullscreenLyrics? _fullscreenLyrics;
    private AppWindowPresenter? _presenterBeforeFullscreen;

    /// <summary>Stats, Downloads and Your Files, below History in the sidebar.</summary>
    private void AddShellNavItems()
    {
        var downloads = new NavigationViewItem { Content = Strings.T("Downloads"), Tag = "downloads", Icon = new FontIcon { Glyph = "\uE896" } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(downloads, "NavDownloads");
        var at = Nav.MenuItems.IndexOf(NavHistory);
        Nav.MenuItems.Insert(at >= 0 ? at + 1 : Nav.MenuItems.Count, downloads);
        var own = new NavigationViewItem { Content = Strings.T("Your Files"), Tag = "own", Icon = new FontIcon { Glyph = BrandMarks.YourFilesGlyph } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(own, "NavOwnFiles");
        Nav.MenuItems.Insert(Nav.MenuItems.IndexOf(downloads) + 1, own);
        var stats = new NavigationViewItem { Content = Strings.T("Stats"), Tag = "stats", Icon = new FontIcon { Glyph = "\uE9D2" } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(stats, "NavStats");
        Nav.MenuItems.Insert(at >= 0 ? at + 1 : Nav.MenuItems.Count, stats);
    }

    /// <summary>The account menu's Windows extras, above Settings.</summary>
    private static void AddShellMenuItems(MenuFlyout menu)
    {
        menu.Items.Add(Item(Strings.T("Import Playlist File…"), "\uE8B5", () => _ = PlaylistTransfer.ImportAsync(), "MenuImportPlaylist"));
        menu.Items.Add(Item(Strings.T("Playlist from Text or Picture…"), "\uE8C8", () => _ = SongListImport.ShowAsync(), "MenuImportSongList"));
        var palette = Item(Strings.T("Command Palette"), "\uE756", () => Current.TogglePalette(), "MenuPalette");
        palette.KeyboardAcceleratorTextOverride = Shortcuts.KeysFor("palette");
        menu.Items.Add(palette);
    }

    /// <summary>A conversion is done: its review page closes, and Back and Forward don't lead to it again.</summary>
    internal void CloseConvert(OpenMusic.Core.Library.ConvertSession session)
    {
        if (ContentFrame.Content is Pages.ConvertPage && ReferenceEquals(ContentFrame.Tag, session))
        {
            if (ContentFrame.CanGoBack) ContentFrame.GoBack();
            else Navigate("library");
        }
        foreach (var stack in new[] { ContentFrame.BackStack, ContentFrame.ForwardStack })
            for (var i = stack.Count - 1; i >= 0; i--)
                if (ReferenceEquals(stack[i].Parameter, session)) stack.RemoveAt(i);
        AppTitleBar.IsBackButtonEnabled = ContentFrame.CanGoBack || IsNowPlayingOpen;
    }

    public bool IsFullscreenLyricsOpen => _fullscreenLyrics?.IsOpen == true;

    public void ToggleFullscreenLyrics() => ShowFullscreenLyrics(!IsFullscreenLyricsOpen);

    /// <summary>Full-screen lyrics over everything, with the window in full screen (snapshots leave the window as it is).</summary>
    internal Controls.CanvasLayer NowPlayingCanvas => NowPlaying.Canvas;

    public void ShowFullscreenLyrics(bool show)
    {
        if (show == IsFullscreenLyricsOpen) return;
        try { ShowFullscreenLyricsCore(show); }
        finally { ScreenKeeper.Update(); }
    }

    private void ShowFullscreenLyricsCore(bool show)
    {
        if (show)
        {
            if (_fullscreenLyrics is null)
            {
                _fullscreenLyrics = new FullscreenLyrics();
                Grid.SetRowSpan(_fullscreenLyrics, 3);
                _fullscreenLyrics.CloseRequested += () => ShowFullscreenLyrics(false);
                Root.Children.Add(_fullscreenLyrics);
            }
            // Confirmations (and their Undo) show over full screen too.
            Canvas.SetZIndex(Toast, 1);
            // Its own Canvas plays: the one in Now Playing waits underneath.
            NowPlaying.Canvas.SetCovered(true);
            _fullscreenLyrics.Open();
            if (!App.Services.Options.IsSnapshot && _window.AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen)
            {
                _presenterBeforeFullscreen = _window.AppWindow.Presenter;
                _window.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
            }
            _fullscreenLyrics.FocusPlay();
        }
        else
        {
            var (lyrics, queue) = (_fullscreenLyrics?.ShowsLyrics == true, _fullscreenLyrics?.ShowsQueue == true);
            _fullscreenLyrics?.Close();
            NowPlaying.Canvas.SetCovered(false);
            Canvas.SetZIndex(Toast, 0);
            // A problem said over full screen has its InfoBar now.
            if (NoticeBar.IsOpen && ToastText.Text == NoticeBar.Message) HideToast();
            // What was on screen stays there: Now Playing goes on with the lyrics and Playing Next.
            if (IsNowPlayingOpen)
            {
                if (lyrics) ShowLyrics(true);
                if (queue && OpenPane != SidePaneTab.UpNext)
                {
                    ShowPane(SidePaneTab.UpNext);
                    _queueFromFullscreen = true;
                }
            }
            if (_presenterBeforeFullscreen is { } before)
            {
                _window.AppWindow.SetPresenter(before);
                _presenterBeforeFullscreen = null;
            }
            else if (_window.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                _window.AppWindow.SetPresenter(AppWindowPresenterKind.Default);
            }
        }
    }

    /// <summary>A jump list entry: playback runs in the background; Search and a playlist bring the window up.</summary>
    public void HandleJump(JumpCommand command)
    {
        Log.Info($"jump list: {command.Value}");
        switch (command.Kind)
        {
            case JumpCommandKind.PlayPause: Transport.TogglePlayPause(); break;
            case JumpCommandKind.Next: Transport.Next(); break;
            case JumpCommandKind.Previous: Transport.Previous(); break;
            case JumpCommandKind.YourMix: RunCommand(new SonglessCommand.YourMix(false)); break;
            case JumpCommandKind.Search:
                _window.BringToFront();
                OnceOpened(() =>
                {
                    Navigate("search");
                    FocusSearch();
                });
                break;
            case JumpCommandKind.OpenMix when command.Mix is { } id && App.Services.Mixes.Get(id) is { } mix:
                _window.BringToFront();
                OnceOpened(() => Navigate("mix", mix.Id.ToString()));
                if (mix.Tracks.Count > 0) App.Services.Player.Play(mix.Tracks.ToList(), shuffled: false, context: mix.Context);
                break;
            default:
                _window.BringToFront();
                break;
        }
    }
}
