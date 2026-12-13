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
Take("home-suggestions", 0.8, () => shell.Stack.Top.ScrollBy(420));
shell.Stack.Top.ScrollBy(-5000);
Take("your-mix", 1.8, () => model.Open(new YourMixPage()));
shell.Stack.Pop(); Wait(0.8);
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
Take("stats", 1.5, () => model.Open(new StatsPage()));
shell.Stack.Pop(); Wait(0.8);
Take("history", 1.5, () => model.Tab = AppTab.History);
Take("search", 1.5, () => model.Tab = AppTab.Search);
Take("results", 2, () => ((SearchPage)shell.Stack.Top).Submit("love"));
if (songs.Albums.Count > 0) Take("album", 2, () => model.Open(MediaItem.Of(songs.Albums[0])));
Take("artist", 2, () => model.GoToArtist(songs.Tracks[0]));
if (songs.Playlists.Count > 0) Take("playlist", 2, () => model.Open(MediaItem.Of(songs.Playlists[0])));
Take("settings", 1.2, () => model.ShowSheet(new SettingsSheet()));
shell.CloseOverlays(); Wait(0.5);
Take("settings-suggestions", 1.2, () => { model.Suggestions.Block(songs.Tracks[1]); model.Suggestions.BlockArtist("Nova Lane"); model.ShowSheet(new SettingsSheet().To("suggestions")); });
shell.CloseOverlays(); Wait(0.5);
Take("player", 1.6, () => shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork));
Take("lyrics", 2.2, () => { shell.NowPlaying.ShowAtOnce(PlayerMode.Lyrics); model.Player.Seek(40); });
Take("queue", 1.2, () => shell.NowPlaying.ShowAtOnce(PlayerMode.Queue));
Environment.Exit(0);
