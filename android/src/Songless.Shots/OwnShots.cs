using OpenMusic.Core;
using OpenMusic.Core.Library;
using SkiaSharp;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Lists;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

/// <summary>Your Files with made-up songs: empty, reading, full, one song's match, what is gone, and where else they show.</summary>
static class OwnShots
{
    private static readonly string[] Titles = ["Paper Lanterns", "Slow Harbor", "Night Bus Home", "Copper Sky", "Low Tide", "Glass Garden", "Second Snow", "Open Window", "Northern Line", "Quiet Engines", "Amber Room", "Last Ferry"];

    public static void Run(Action<string, double, Action> take, Action<double> wait, Action<Task> done, AppModel model, Shell shell)
    {
        var own = model.Own;
        void Back() { shell.Stack.Pop(); wait(0.8); }
        void Close() { shell.CloseOverlays(); wait(0.5); }
        void Up(double by) => shell.Stack.Top.ScrollBy(by);
        var folder = Directory.CreateTempSubdirectory("songless-own-shots-").FullName;
        own.SearchForChecks = (_, _) => Task.FromResult<IReadOnlyList<Track>>([]);
        own.LyricsForChecks = _ => Task.FromResult<Lyrics?>(null);
        try
        {
            take("own-empty", 1.5, () => model.Open(new OwnFilesPage()));
            Back();
            var colors = new[] { SKColors.SeaGreen, SKColors.IndianRed, SKColors.SlateBlue };
            for (var i = 0; i < Titles.Length; i++)
            {
                var album = Path.Combine(folder, "My Music", $"Sample Album {i / 4 + 1}");
                OwnChecks.Wav(album, $"{i % 4 + 1:00} {Titles[i]}.wav", i + 1, Titles[i], $"Sample Artist {i / 4 + 1}", $"Sample Album {i / 4 + 1}", i % 4 + 1, 1);
                if (i % 4 != 0 || i > 7) continue;
                using var picture = new SKBitmap(400, 400);
                picture.Erase(colors[i / 4]);
                using var file = File.Create(Path.Combine(album, "cover.png"));
                picture.Encode(file, SKEncodedImageFormat.Png, 100);
            }
            OwnChecks.Wav(Path.Combine(folder, "My Music"), "track07.wav", 77, null, null, null, 0, 1);
            File.WriteAllText(Path.Combine(folder, "My Music", "broken.mp3"), "not a sound");
            var adding = own.AddAsync([Platform.FolderAt(Path.Combine(folder, "My Music"))]);
            done(adding);
            OwnSong Song(string title) => own.Library.Shown.First(s => s.Title == title);
            own.Links.Found(Song(Titles[0]).Id, OwnChecks.Copy(Song(Titles[0])) with { Artwork = null });
            own.Library.SetLooked(Song(Titles[5]).Id, [OwnChecks.Copy(Song(Titles[5]), off: 12) with { Artwork = null }, OwnChecks.Copy(Song(Titles[5]), ProviderId.SoundCloud, off: 40) with { Artwork = null }], true);
            wait(0.5);
            take("own-added", 1.5, () => model.Open(new OwnFilesPage()));
            own.Seen();
            take("own", 1, () => { });
            take("own-end", 1, () => ((OwnFilesPage)shell.Stack.Top).ShowEnd());
            Up(-9000);
            take("own-albums", 1.2, () => ((OwnFilesPage)shell.Stack.Top).ShowAlbums());
            Back();
            take("own-find", 1, () => { model.Open(new OwnFilesPage("sample artist 2")); });
            Back();
            take("own-album", 1.5, () => model.Open(MediaItem.Of(OwnGroups.Albums([.. own.Library.Shown])[0])));
            Back();
            take("own-menu", 0.8, () => Menus.Show(shell.Bar, MediaItem.Of(Song(Titles[0]).Track)));
            Close();
            take("own-menu-bare", 0.8, () => Menus.Show(shell.Bar, MediaItem.Of(Song(Titles[1]).Track)));
            Close();
            take("own-match", 1, () => model.ShowSheet(new OwnMatchSheet(Song(Titles[0]).Track)));
            Close();
            take("own-match-unsure", 1, () => model.ShowSheet(new OwnMatchSheet(Song(Titles[5]).Track)));
            Close();
            own.Hide([Song(Titles[2]).Track]);
            take("own-hidden", 1, () => model.Open(new OwnHiddenPage()));
            Back();
            take("own-refused", 1, () => model.Open(new OwnRefusedPage()));
            Back();
            File.Delete(Directory.GetFiles(folder, "*Slow Harbor.wav", SearchOption.AllDirectories)[0]);
            own.CheckNow();
            while (own.IsChecking) wait(0.05);
            wait(0.5);
            var mix = model.Mixes.Create("Mixed Sources", [Song(Titles[3]).Track, .. model.Mixes.Sorted[0].Tracks.Take(2), Song(Titles[1]).Track, Song(Titles[0]).Track]);
            take("own-mix", 1.5, () => model.Open(new MixPage(mix.Id)));
            take("own-mix-export", 1.5, () => model.ShowSheet(new ExportSheet(ConvertSource.Of(mix))));
            Close();
            take("own-offline", 1.5, () => model.Downloads.ForceOffline(true));
            model.Downloads.ForceOffline(null);
            Back();
            model.Mixes.Delete(mix.Id);
            take("own-search", 2, () => { model.Tab = AppTab.Search; ((SearchPage)shell.Stack.Top).Submit("sample artist"); });
            model.Tab = AppTab.Library;
            take("own-library", 1, () => { });
            take("own-player", 2, () => { model.Play([Song(Titles[4]).Track], null, 0); wait(0.4); shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork); });
            take("own-stream", 1.2, () => model.ShowSheet(SettingsSheet.ForStreamInfo()));
            Close();
            shell.NowPlaying.Show(false);
            wait(0.8);
        }
        finally
        {
            (own.SearchForChecks, own.LyricsForChecks) = (null, null);
            model.Player.Pause();
            foreach (var root in own.Library.Roots.ToList()) own.Remove(root);
            wait(0.4);
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
