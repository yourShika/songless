using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

// songless-shots <folder> [only these shots…, or fx-* for all that begin so]   --light  --lang de  --size 412x915  --text 1.3   (--checks: AccountChecks)
var folder = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "shots";
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var size = (Option("--size") ?? "412x915").Split('x').Select(double.Parse).ToArray();
var only = args.Skip(1).Where(a => !a.StartsWith('-') && a != Option("--lang") && a != Option("--size") && a != Option("--text")).ToHashSet();
bool Wanted(string name) => only.Count == 0 || only.Contains(name) || only.Any(o => o.EndsWith('*') && name.StartsWith(o[..^1]));
// Android's font size (0.85 to 1.3): before anything is written.
if (Option("--text") is { } text) Ui.TextScale = double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
Directory.CreateDirectory(folder);
Platform.Current = new ShotPlatform(folder);

Log.Sink = text => Console.Error.WriteLine(text);
SonglessApp.Demo = true;
SonglessApp.Configure(AppBuilder.Configure<SonglessApp>()).UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

Shell.FixedSafeArea = new Thickness(0, 46, 0, 22);
var data = Path.Combine(Path.GetTempPath(), "songless-shots-" + Environment.ProcessId);
var model = new AppModel(demo: true, data);
if (Option("--lang") is { } language) L.Apply(language);
var shell = new Shell(model);
var window = new Window { Width = size[0], Height = size[1], Content = shell };
window.Show();
model.Settings.Theme = args.Contains("--light") ? "light" : "dark";
shell.FollowSystemLook();

Wait(2.5);
await_(model.ReadyAsync());
var you = model.Provider(ProviderId.YouTubeMusic)!;
// songless-shots <folder> [only these checks…] --checks: no pictures, only what AccountChecks checks.
if (args.Contains("--checks")) Environment.Exit(AccountChecks.Run(model, shell, Wait, await_, only));

void Wait(double seconds)
{
    var end = DateTime.UtcNow.AddSeconds(seconds);
    while (DateTime.UtcNow < end)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Thread.Sleep(8);
    }
}
void Tap(double x, double y)
{
    window.MouseDown(new Point(x, y), Avalonia.Input.MouseButton.Left);
    window.MouseUp(new Point(x, y), Avalonia.Input.MouseButton.Left);
}
void Down(double y)
{
    if (shell.Stack.Top.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(s => s.Extent.Height > s.Viewport.Height + 60) is { } scroll) scroll.Offset = new Vector(0, y);
}
T Get<T>(Task<T> task) { await_(task); return task.Result; }
void await_(Task task) { while (!task.IsCompleted) Wait(0.02); task.GetAwaiter().GetResult(); }
void Shot(string name)
{
    if (!Wanted(name)) return;
    Wait(0.1);
    var path = Path.Combine(folder, name + ".png");
    using var frame = window.CaptureRenderedFrame();
    frame!.Save(path);
    Console.WriteLine(path);
}
// Settings > Backup: before it is set up, every week, and before a restore.
void BackupShots()
{
    var settings = new SettingsSheet().ToBackup();
    Take("backup", 1.2, () => model.ShowSheet(settings));
    (model.Settings.AutoBackup, model.Settings.BackupFolder, model.Settings.BackupFolderName, model.Settings.LastBackup) = (true, "demo", "Songless", DateTimeOffset.Now.AddDays(-2));
    Take("backup-weekly", 0.8, model.Backups.AnswerOffer);
    var backup = Get(model.Backups.MakeAsync());
    Take("backup-restore", 0.8, () => settings.AskRestore(backup));
    shell.CloseOverlays(); Wait(0.4);
    shell.CloseOverlays(); Wait(0.4);
    model.Settings.AutoBackup = false;
}
// Settings > Spotify: its songs from YouTube Music, and in the Spotify app.
void SpotifyShots()
{
    if (only.Count > 0 && !only.Any(n => n.StartsWith("spotify"))) return;
    Take("spotify-youtube", 1.2, () => model.ShowSheet(new SettingsSheet().To(ProviderId.Spotify)));
    shell.CloseOverlays(); Wait(0.4);
    model.Settings.SpotifyPlayback = "connect";
    Take("spotify-app", 1.2, () => model.ShowSheet(new SettingsSheet().To(ProviderId.Spotify)));
    shell.CloseOverlays(); Wait(0.4);
    model.Settings.SpotifyPlayback = "youtube";
}
// Settings > Playback > Main Service, and what Home, New and search show with it.
void MainServiceShots()
{
    if (only.Count > 0 && !only.Any(n => n.StartsWith("main-"))) return;
    foreach (var (name, service, alone, playback) in new[] { ("all", "", false, "youtube"), ("youtube", "youtubeMusic", false, "youtube"), ("soundcloud", ProviderId.SoundCloud.RawValue(), true, "youtube"),
        ("spotify", "spotify", true, "youtube"), ("spotify-app", "spotify", true, "connect") })
    {
        (model.Settings.MainService, model.Settings.OnlyMainService, model.Settings.SpotifyPlayback) = (service, alone, playback);
        model.UseMainService();
        Take($"main-settings-{name}", 1.2, () => { model.ShowSheet(new SettingsSheet().ToPlayback()); Wait(0.8); ScrollTo(L.T("Main Service")); });
        shell.CloseOverlays(); Wait(0.4);
        if (name is "soundcloud" or "spotify-app") continue;
        Take($"main-home-{name}", 2, () => { model.Tab = AppTab.Home; Down(0); });
        Take($"main-home-more-{name}", 1, () => { Wait(0.5); Down(900); });
        Down(0);
        Take($"main-new-{name}", 2, () => model.Open(new NewPage()));
        shell.Stack.Pop(); Wait(0.8);
        Take($"main-results-{name}", 2, () => { model.Tab = AppTab.Search; ((SearchPage)shell.Stack.Top).Submit("love"); });
    }
    (model.Settings.MainService, model.Settings.OnlyMainService, model.Settings.SpotifyPlayback) = ("", false, "youtube");
    model.UseMainService();
}
// The row with these words a little below the top of what scrolls.
void ScrollTo(string words)
{
    if (window.GetVisualDescendants().OfType<TextBlock>().LastOrDefault(t => t.Text == words) is not { } row || row.FindAncestorOfType<ScrollViewer>() is not { } scroll) return;
    scroll.Offset = new Vector(0, scroll.Offset.Y + (row.TranslatePoint(default, scroll)?.Y ?? 0) - 160);
}
// Downloads, smart downloads, and the app without a connection.
void DownloadShots(SearchResults songs)
{
    if (only.Count > 0 && !only.Any(n => n.StartsWith("down") || n.StartsWith("offline") || n.StartsWith("smart"))) return;
    var downloads = model.Downloads;
    model.Streams.Fallback = new SlowAudio(songs.Tracks.Skip(5).Select(t => t.Id).ToHashSet());
    model.Tab = AppTab.Library;
    Take("downloads-empty", 1.5, () => model.Open(new DownloadsPage()));
    shell.Stack.Pop(); Wait(0.8);
    downloads.Download(songs.Tracks.Take(5));
    downloads.Download(model.Mixes.Sorted[0].Tracks.Where(t => t.Provider == ProviderId.Spotify).Take(2));
    Wait(1.5);
    downloads.Download(songs.Tracks.Skip(5).Take(3));
    Take("downloads", 2.5, () => model.Open(new DownloadsPage()));
    Take("downloads-song", 0.8, () => Songless.Mobile.Views.Menus.Show(shell.Bar, MediaItem.Of(songs.Tracks[0])));
    shell.CloseOverlays(); Wait(0.4);
    if (songs.Albums.Count > 0) Take("download-album", 2, () => model.Open(MediaItem.Of(songs.Albums[0])));
    shell.Stack.Pop(); Wait(0.8);
    if (Get(you.LibraryAsync(LibraryKind.Playlists, null)).Items.FirstOrDefault() is { } list)
    {
        Take("download-playlist", 2, () => model.Open(list));
        shell.Stack.Pop(); Wait(0.8);
    }
    Take("downloads-settings", 1.2, () => model.ShowSheet(new SettingsSheet().ToDownloads()));
    shell.CloseOverlays(); Wait(0.5);
    downloads.Smart.IsOn = true;
    Take("smart", 1.2, () => model.ShowSheet(new SettingsSheet().ToSmart()));
    shell.CloseOverlays(); Wait(0.5);
    downloads.ForceOffline(true);
    Take("offline-downloads", 1.5, () => { });
    shell.Stack.Pop(); Wait(0.8);
    Take("offline-library", 1, () => { });
    Take("offline-liked", 1.5, () => model.Open(new LibraryListPage(LibraryKind.LikedSongs)));
    shell.Stack.Pop(); Wait(0.8);
    downloads.ForceOffline(null);
    downloads.Smart.IsOn = false;
    downloads.RemoveAll();
    Wait(0.6);
}
void Take(string name, double wait, Action set)
{
    if (!Wanted(name)) return;
    set();
    Wait(wait);
    Shot(name);
}

Take("home", 1.5, () => { });
var songs = Get(you.SearchAsync("love", SearchScope.All));
model.Play(songs.Tracks, new PlaybackContext(PlaybackContextKind.Playlist, "Late Night Drive"), 0);
Wait(1.5);
Take("home-playing", 1, () => { });
Take("home-scrolled", 1.2, () => { shell.Stack.Top.ScrollBy(700); shell.Bar.Fold(true); });
shell.Stack.Top.ScrollBy(-5000);
shell.Bar.Fold(false);
Take("home-suggestions", 0.8, () => shell.Stack.Top.ScrollBy(420));
shell.Stack.Top.ScrollBy(-5000);
Take("your-mix", 1.8, () => model.Open(new YourMixPage()));
shell.Stack.Pop(); Wait(0.8);
if (only.Count == 0 || only.Any(o => o.StartsWith("year")))
{
    // Home in December: the year's Recap and the mix of the year.
    SuggestionCenter.TestNow = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    await_(model.Suggestions.LookAtYearMixAsync());
    Take("year-home", 1.5, () => { window.Content = null; window.Content = shell; });
    Take("year-tile", 1, () => shell.Stack.Top.ScrollBy(420));
    shell.Stack.Top.ScrollBy(-5000);
    Take("year-mix", 1.8, () => model.Open(new YourMixPage(ofYear: true)));
    shell.Stack.Pop(); Wait(0.8);
    SuggestionCenter.TestNow = null;
}
Take("finds", 1.5, () => model.Open(new FindsPage()));
shell.Stack.Pop(); Wait(0.8);
Take("release-radar", 1.5, () => model.Open(new ReleaseRadarPage()));
shell.Stack.Pop(); Wait(0.8);
Take("menu", 0.8, () => Songless.Mobile.Views.Menus.Show(shell.Bar, MediaItem.Of(songs.Tracks[0])));
shell.CloseOverlays(); Wait(0.4);
Take("new", 1.5, () => model.Open(new NewPage()));
shell.Stack.Pop(); Wait(0.8);
Take("library", 1.5, () => model.Tab = AppTab.Library);
Take("liked", 1.8, () => model.Open(new LibraryListPage(LibraryKind.LikedSongs)));
shell.Stack.Pop(); Wait(0.8);
Take("albums", 1.8, () => model.Open(new LibraryListPage(LibraryKind.Albums)));
shell.Stack.Pop(); Wait(0.8);
Take("mix", 1.8, () => model.Open(new MixPage(model.Mixes.Sorted[0].Id)));
shell.Stack.Pop(); Wait(0.8);
if (only.Count == 0 || only.Any(o => o.StartsWith("marks"))) MarkChecks.Pictures(Take, Wait, model, shell);
ListShots.Run(Take, Wait, model, shell);
if (only.Count == 0 || only.Any(o => o.StartsWith("own"))) OwnShots.Run(Take, Wait, await_, model, shell);
Take("stats", 2, () => model.Open(new StatsPage()));
Take("stats-more", 1, () => shell.Stack.Top.ScrollBy(900));
Take("stats-end", 1, () => shell.Stack.Top.ScrollBy(5000));
shell.Stack.Pop(); Wait(0.8);
void Recap(OpenMusic.Core.Library.RecapSpan span, string name, params OpenMusic.Core.Library.RecapPage[] pages)
{
    if (only.Count > 0 && !only.Any(o => o.StartsWith(name))) return;
    var story = new RecapView(span);
    shell.Present(story);
    Wait(0.8);
    foreach (var page in pages.Where(p => story.Pages.Contains(p))) Take($"{name}-{page.ToString().ToLowerInvariant()}", 3, () => story.GoTo(page));
    shell.CloseOverlays(); Wait(0.4);
}
Recap(OpenMusic.Core.Library.RecapSpan.Last(OpenMusic.Core.Library.RecapKind.Year, DateTimeOffset.Now).Moved(1), "recap-year", Enum.GetValues<OpenMusic.Core.Library.RecapPage>());
Recap(OpenMusic.Core.Library.RecapSpan.Last(OpenMusic.Core.Library.RecapKind.Month, DateTimeOffset.Now), "recap-month", OpenMusic.Core.Library.RecapPage.Intro, OpenMusic.Core.Library.RecapPage.Days);
Recap(OpenMusic.Core.Library.RecapSpan.Last(OpenMusic.Core.Library.RecapKind.Week, DateTimeOffset.Now), "recap-week", OpenMusic.Core.Library.RecapPage.Intro, OpenMusic.Core.Library.RecapPage.Days, OpenMusic.Core.Library.RecapPage.Summary);
Take("history-import", 1.2, () => model.ShowSheet(SettingsSheet.ForHistoryImport()));
Take("history-check", 1.5, () => Tap(200, 160));
Take("history-imported", 2, () => Tap(200, 590));
Take("recap-shared", 2, () => { var plays = model.PlayLog.Plays; var span = OpenMusic.Core.Library.RecapSpan.Year(DateTime.Now.Year); await_(Songless.Mobile.Design.Picture.ShareAsync(RecapView.Card(span, new OpenMusic.Core.Library.RecapNumbers(span, plays).Stats), 360, "Songless 2026", "Recap")); });
shell.CloseOverlays(); Wait(0.5);
Take("history", 1.5, () => model.Tab = AppTab.History);
Take("search", 1.5, () => model.Tab = AppTab.Search);
Take("results", 2, () => ((SearchPage)shell.Stack.Top).Submit("love"));
if (songs.Albums.Count > 0) Take("album", 2, () => model.Open(MediaItem.Of(songs.Albums[0])));
Take("artist", 2, () => model.GoToArtist(songs.Tracks[0]));
Take("artist-more", 1.2, () => Down(1080));
Take("artist-end", 1.2, () => Down(4000));
if (songs.Playlists.Count > 0) Take("playlist", 2, () => model.Open(MediaItem.Of(songs.Playlists[0])));
DownloadShots(songs);
SpotifyShots();
MainServiceShots();
CantPlayShots.Run(Take, Wait, model, shell, only);
BackupShots();
Take("settings", 1.2, () => model.ShowSheet(new SettingsSheet()));
shell.CloseOverlays(); Wait(0.5);
SoundShots.Take(model, shell, Take, Wait);
Take("settings-suggestions", 1.2, () => { model.Suggestions.Block(songs.Tracks[1]); model.Suggestions.BlockArtist("Nova Lane"); model.ShowSheet(new SettingsSheet().To("suggestions")); });
shell.CloseOverlays(); Wait(0.5);
Take("settings-player", 1.2, () => model.ShowSheet(new SettingsSheet().To("player")));
shell.CloseOverlays(); Wait(0.5);
Take("settings-lyrics", 1.2, () => { model.Settings.LyricsStyle = "glow"; model.ShowSheet(new SettingsSheet().To("lyrics")); });
model.Settings.LyricsStyle = "classic";
shell.CloseOverlays(); Wait(0.5);
Take("settings-root", 1.2, () => model.ShowSheet(new SettingsSheet()));
Take("settings-private", 0.8, () => Tap(300, 722));
shell.CloseOverlays(); Wait(0.5);
Take("settings-playback", 1.2, () => { model.Player.SetSleepTimer(30); model.ShowSheet(new SettingsSheet().To("playback")); });
Take("settings-sleep", 0.8, () => { ScrollTo(L.T("Sleep Timer")); window.GetVisualDescendants().OfType<Press>().Last(p => Avalonia.Automation.AutomationProperties.GetName(p)?.StartsWith(L.T("Sleep Timer") + ",", StringComparison.Ordinal) == true).OnTap!(); });
model.Player.CancelSleepTimer(); shell.CloseOverlays(); Wait(0.5);
Take("settings-youtube", 1.2, () => model.ShowSheet(new SettingsSheet().To(ProviderId.YouTubeMusic)));
shell.CloseOverlays(); Wait(0.5);
Take("settings-links", 1.2, () => model.ShowSheet(new SettingsSheet().To("links")));
shell.CloseOverlays(); Wait(0.5);
Take("settings-about", 1.2, () => model.ShowSheet(new SettingsSheet().To("about")));
shell.CloseOverlays(); Wait(0.5);
Take("settings-log", 1.6, () =>
{
    for (var i = 0; i < 45; i++) Log.Info($"sample: request {i} answered 200 in {80 + i * 7 % 90} ms{(i % 6 == 0 ? ", a longer line that goes on past the end of the screen" : "")}");
    model.ShowSheet(new SettingsSheet().To("log"));
});
shell.CloseOverlays(); Wait(0.5);
Take("settings-news", 1.6, () =>
{
    string Release(string version, string notes) => $$"""{"tag_name":"android-v{{version}}","name":"{{version}}","draft":false,"prerelease":false,"published_at":"2026-01-01T00:00:00Z","body":"{{notes}}","assets":[{"name":"Songless-{{version}}-arm64.apk","state":"uploaded","size":1000,"digest":"sha256:{{new string('a', 64)}}","browser_download_url":"https://github.com/yourShika/songless/releases/download/android-v{{version}}/Songless-{{version}}-arm64.apk"}]}""";
    Updates.TestFeed = Path.Combine(Path.GetTempPath(), "songless-shots-releases.json");
    File.WriteAllText(Updates.TestFeed, $"[{Release("1.01.00", "- Sample: a first change.\\n- Sample: a second change that needs a little more room than one line.")},{Release("1.00.00", "- The first version.")}]");
    model.ShowSheet(new SettingsSheet().To("news"));
});
shell.CloseOverlays(); Wait(0.5);
Take("player", 1.6, () => shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork));
AdjustShots.Run(Take, Wait, model, shell, window);
if (only.Count == 0 || only.Any(o => o.StartsWith("flow-own"))) OwnTransitionChecks.Pictures(Take, Wait, await_, model, shell);
FlowShots.Run(Take, Wait, model, shell, window, only);
if (only.Contains("motion")) FlowMotion.Pictures(folder, Wait, model, shell, songs.Tracks, window);
if (Wanted("fx-") || only.Any(o => o.StartsWith("fx"))) FlowLookShots.Run(Take, Wait, model, shell, songs.Tracks, window);
if (only.Count == 0 || only.Any(o => o.StartsWith("editor"))) EditorShots.Run(Take, Wait, model, shell, songs.Tracks, window);
AutoShots.Run(Take, Wait, model, shell, window, only);
Songless.Mobile.Onboarding.FirstRunView.SetUpHub = () => { };
var intro = new Songless.Mobile.Onboarding.FirstRunView(model);
Take("first-run", 1, () => shell.Present(intro));
Take("first-run-music", 1, () => Tap(200, 850));
Take("first-run-spotify", 1.2, () => model.ShowSheet(SettingsSheet.ForAccount(ProviderId.Spotify)));
if (shell.Back()) Wait(0.6);
Take("first-run-devices", 1, intro.Next);
Take("first-run-new", 1, () =>
{
    foreach (var service in model.Providers) _ = service.TrySignOutAsync();
    shell.Back();
});
Take("first-run-free", 1, () => Tap(290, 478));
intro.Dismiss(); Wait(0.6);
foreach (var service in model.Providers.OfType<OpenMusic.Core.Mock.MockProvider>().Where(p => p.Id != ProviderId.SoundCloud)) service.SignIn();
Take("versions", 1.8, () => { shell.NowPlaying.Show(false); model.Open(new VersionsPage(model.Player.Current!, model.Mixes.Sorted[0].Id)); });
Take("versions-menu", 0.8, () => Tap(350, 70));
shell.CloseOverlays(); shell.Stack.Pop(); Wait(0.8);
Take("sound-picture", 2, () => { model.Settings.SoundPicture = true; shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork); });
Take("sound-picture-later", 1, () => model.Player.Seek(33));
model.Settings.SoundPicture = false; shell.NowPlaying.Watch();
Take("tracklist-row", 1.6, () =>
{
    var length = model.Player.Duration ?? 240;
    var names = new (string Title, string? Artist)[] { ("Intro", null), ("First Test Song", "Sample Artist"), ("Second Test Song (Sample Remix)", "Another Artist"), ("ID", "ID"), ("Golden", null), ("A Test Song With a Rather Long Name to See Where It Ends", "Sample Artist"), ("Last Test Song", "Third Artist") };
    OpenMusic.Core.Support.TracklistStore.Shared.Put(new([.. names.Select((s, i) => new OpenMusic.Core.Support.TracklistEntry(Math.Round(i * length / names.Length), s.Title, s.Artist))]), model.Player.Current!.Id);
    shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork);
    model.Player.Seek(length * 0.35);
});
Take("tracklist", 1.6, () => model.ShowSheet(SettingsSheet.ForTracklist()));
Take("tracklist-song", 2, () => Tap(380, 285));
shell.CloseOverlays(); Wait(0.5);
Take("stream-info", 1.2, () => model.ShowSheet(SettingsSheet.ForStreamInfo()));
shell.CloseOverlays(); Wait(0.5);
Take("song-picture", 2, () => model.ShowSheet(new NowPlayingCardSheet(model.Player.Current!)));
Take("song-picture-square", 1.2, () => { Tap(300, 790); Tap(330, 850); });
Take("song-picture-shared", 2, () => Tap(370, 94));
shell.CloseOverlays(); Wait(0.5);
Take("song-menu", 0.8, () => Songless.Mobile.Views.Menus.Show(shell.NowPlaying, MediaItem.Of(model.Player.Current!), dark: true));
shell.CloseOverlays(); Wait(0.5);
Take("lyrics", 2.2, () => { shell.NowPlaying.ShowAtOnce(PlayerMode.Lyrics); model.Player.Seek(40); });
void Lyric(string name, double wait, Action set) => Take(name, wait, () => { set(); shell.NowPlaying.ShowAtOnce(PlayerMode.Lyrics); });
foreach (var style in new[] { "glow", "focus", "bounce", "wave" }) Lyric("lyrics-" + style, 2.2, () => model.Settings.LyricsStyle = style);
Lyric("karaoke", 2.2, () => (model.Settings.LyricsStyle, model.Settings.Karaoke) = ("classic", true));
Lyric("karaoke-translated", 2.5, () => model.Settings.LyricsTranslate = true);
Lyric("lyrics-translated", 2.5, () => model.Settings.Karaoke = false);
Take("lyrics-menu", 1, () => Tap(376, 290));
Take("lyrics-timing", 1.5, () => Tap(250, 353));
Take("lyrics-share", 2, () => { shell.CloseOverlays(); Wait(0.4); var track = model.Player.Current!; model.ShowSheet(new LyricsCardSheet(track, Get(model.Lyrics.LoadAsync(track))!, ArtworkPalette.Cached(track.Artwork)?.Accent ?? Avalonia.Media.Colors.White, 4)); });
shell.CloseOverlays(); Wait(0.4);
Take("lyrics-versions", 1.5, () => model.ShowSheet(SettingsSheet.ForLyricsVersions(model.Player.Current!)));
shell.CloseOverlays(); Wait(0.4);
Take("queue", 1.2, () => shell.NowPlaying.ShowAtOnce(PlayerMode.Queue));
Take("queue-discover", 2.5, () => { if (only.Contains("queue-discover")) { model.Player.ShuffleMode = ShuffleMode.Discover; } });
Take("queue-earlier", 1, () =>
{
    model.Play(songs.Tracks.Skip(4).ToList(), PlaybackContext.ForArtist(new Artist { ProviderID = "x", Provider = ProviderId.Spotify, Name = "Nova Lane" })); Wait(0.6); shell.NowPlaying.ShowAtOnce(PlayerMode.Queue); Wait(0.6);
    if (shell.NowPlaying.GetVisualDescendants().OfType<Press>().LastOrDefault(p => p.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(p) == L.T("More") && p.Width == 40) is { } more) more.OnTap?.Invoke();
    Wait(0.6); if (shell.GetVisualDescendants().OfType<Songless.Mobile.Views.GlassMenu>().FirstOrDefault()?.GetVisualDescendants().OfType<Press>().FirstOrDefault(p => p.IsEffectivelyVisible) is { } first) first.OnTap?.Invoke();
});
shell.CloseOverlays(); Wait(0.5);
if (only.Contains("queue-discover")) model.Player.ShuffleMode = ShuffleMode.Off;
HubShots.Run(model, shell, songs.Tracks, Take, Wait);
try { Directory.Delete(data, true); } catch (IOException) { }
Environment.Exit(0);

/// <summary>Picks a made-up listening history, and leaves what is shared next to the screenshots.</summary>
internal sealed class ShotPlatform(string folder) : Platform
{
    /// <summary>The checks put the app away.</summary>
    public static bool IsAway { get; set; }
    /// <summary>The phone's "Remove animations".</summary>
    public static bool IsCalm { get; set; }
    public override IPlaybackEngine MakeEngine(IStreamResolver streams) => new ReportingEngine();
    public override bool RemovesAnimations => IsCalm;
    /// <summary>Where a finger from the screen's edge is the app's.</summary>
    public static PixelRect? Kept { get; private set; }
    public override void KeepFromBack(PixelRect? place) => Kept = place;
    public override bool IsInForeground => !IsAway;

    /// <summary>The phone's music list, as a plain folder; null: this phone has none.</summary>
    public static string? MusicList { get; set; }
    /// <summary>What Android says about reading it, and what the listener answers when asked.</summary>
    public static bool MayReadMusic { get; set; }
    public override bool HasMusicList => MusicList is not null;
    public override bool MayReadMusicList => MayReadMusic;
    public override Task<bool> AskForMusicListAsync() => Task.FromResult(MayReadMusic);
    public override OwnListing ListOwn(OpenMusic.Core.Library.OwnRoot root, CancellationToken ct) => root.Kind != OpenMusic.Core.Library.OwnRoot.LibraryList ? base.ListOwn(root, ct)
        : MayReadMusic && MusicList is { } folder ? base.ListOwn(root with { Kind = OpenMusic.Core.Library.OwnRoot.Folder, Key = folder }, ct) : OwnListing.Nothing;
    public override Stream OpenOwn(OpenMusic.Core.Library.OwnRoot root, string path) => root.Kind != OpenMusic.Core.Library.OwnRoot.LibraryList ? base.OpenOwn(root, path)
        : MayReadMusic ? base.OpenOwn(root with { Key = MusicList }, path) : throw new UnauthorizedAccessException("not allowed");
    public override Uri OwnAddress(OpenMusic.Core.Library.OwnRoot root, string path) => base.OwnAddress(root.Kind == OpenMusic.Core.Library.OwnRoot.LibraryList ? root with { Key = MusicList } : root, path);

    public override Task<IReadOnlyList<string>> PickFileAsync(bool several, params string[] types)
    {
        var path = Path.Combine(Path.GetTempPath(), "songless-shots-history.json");
        var plays = Enumerable.Range(0, 400).Select(i => $$"""{"ts":"2024-{{i % 12 + 1:00}}-{{i % 27 + 1:00}}T{{i % 24:00}}:10:00Z","ms_played":{{(i % 9 == 0 ? 9000 : 190000)}},"master_metadata_track_name":"Paper Lanterns {{i % 30}}","master_metadata_album_artist_name":"Nova Lane","master_metadata_album_album_name":"Made Up","spotify_track_uri":null}""");
        File.WriteAllText(path, $"[{string.Join(',', plays)}]");
        return Task.FromResult<IReadOnlyList<string>>([path]);
    }

    public override async Task<Translation> TranslateAsync(IReadOnlyList<string> texts, string to)
    {
        await Task.Delay(300);
        return new(TranslationState.Done, "en", [.. texts.Select((_, i) => $"Übersetzte Beispielzeile {i + 1}")]);
    }

    public override StreamFacts? StreamFacts(Track track) => new(false, "audio/webm; codecs=\"opus\"", null, 141_000, null, 48000, 2, 3.4);
    public override string? OutputName => "Sample Headphones";

    public override void ShareFile(string path, string title, string type) => File.Copy(path, Path.Combine(folder, "shared-" + Path.GetFileName(path)), overwrite: true);
}
