using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

// songless-shots <folder> [only these shots…]   --light  --lang de  --size 412x915
var folder = args.FirstOrDefault(a => !a.StartsWith('-')) ?? "shots";
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var size = (Option("--size") ?? "412x915").Split('x').Select(double.Parse).ToArray();
var only = args.Skip(1).Where(a => !a.StartsWith('-') && a != Option("--lang") && a != Option("--size")).ToHashSet();
Directory.CreateDirectory(folder);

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
T Get<T>(Task<T> task) { await_(task); return task.Result; }
void await_(Task task) { while (!task.IsCompleted) Wait(0.02); task.GetAwaiter().GetResult(); }
void Shot(string name)
{
    if (only.Count > 0 && !only.Contains(name)) return;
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
    if (only.Count > 0 && !only.Contains(name)) return;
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
Take("stats", 1.5, () => model.Open(new StatsPage()));
shell.Stack.Pop(); Wait(0.8);
Take("history", 1.5, () => model.Tab = AppTab.History);
Take("search", 1.5, () => model.Tab = AppTab.Search);
Take("results", 2, () => ((SearchPage)shell.Stack.Top).Submit("love"));
if (songs.Albums.Count > 0) Take("album", 2, () => model.Open(MediaItem.Of(songs.Albums[0])));
Take("artist", 2, () => model.GoToArtist(songs.Tracks[0]));
if (songs.Playlists.Count > 0) Take("playlist", 2, () => model.Open(MediaItem.Of(songs.Playlists[0])));
DownloadShots(songs);
BackupShots();
Take("settings", 1.2, () => model.ShowSheet(new SettingsSheet()));
shell.CloseOverlays(); Wait(0.5);
Take("player", 1.6, () => shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork));
Take("lyrics", 2.2, () => { shell.NowPlaying.ShowAtOnce(PlayerMode.Lyrics); model.Player.Seek(40); });
Take("queue", 1.2, () => shell.NowPlaying.ShowAtOnce(PlayerMode.Queue));
try { Directory.Delete(data, true); } catch (IOException) { }
Environment.Exit(0);
