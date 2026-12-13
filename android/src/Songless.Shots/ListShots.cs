using OpenMusic.Core;
using OpenMusic.Core.Library;
using Songless.Mobile.App;
using Songless.Mobile.Lists;
using Songless.Mobile.Pages;
using Songless.Mobile.Views;

/// <summary>Playlists: smart and linked ones, folders, Clean Up, picking songs, moving them between services and files.</summary>
static class ListShots
{
    public static void Run(Action<string, double, Action> take, Action<double> wait, AppModel model, Shell shell)
    {
        Mix Named(string title) => model.Mixes.All.First(m => m.Title == title);
        void Back() { shell.Stack.Pop(); wait(0.8); }
        void Close() { shell.CloseOverlays(); wait(0.5); }

        take("library-lists", 1, () => { model.Tab = AppTab.Library; wait(1); shell.Stack.Top.ScrollBy(330); });
        take("library-menu", 1, () => Menus.Show(shell.Bar, Named("Late Night Drive")));
        Close();
        shell.Stack.Top.ScrollBy(-900);
        FormSheet? sheet = null;
        take("smart-editor", 1.6, () => model.ShowSheet(sheet = new SmartEditor(null)));
        take("smart-editor-rules", 0.6, () => sheet?.ScrollBy(420));
        take("smart-editor-songs", 0.6, () => sheet?.ScrollBy(700));
        Close();
        take("smart-mix", 1.8, () => model.Open(new MixPage(Named("On Repeat").Id)));
        Back();
        take("linked-mix", 1.8, () => model.Open(new MixPage(Named("New Music Friday").Id)));
        take("gone", 1.2, () => model.ShowSheet(new GoneSheet(Named("New Music Friday").Id)));
        Close();
        take("link-options", 1.2, () => model.ShowSheet(new LinkOptionsSheet(Named("New Music Friday").Id)));
        Close();
        Back();
        take("mix-edit", 1.8, () =>
        {
            var page = new MixPage(Named("Late Night Drive").Id);
            model.Open(page);
            wait(1);
            page.Edit(true);
            page.ScrollBy(330);
        });
        Back();
        take("link-new", 1.2, () => model.ShowSheet(new LinkSheet(new Playlist { ProviderID = "demo", Provider = ProviderId.Spotify, Title = "Focus Flow" })));
        Close();
        take("tidy", 1.6, () =>
        {
            var mix = Named("Gym");
            model.Mixes.SetTracks(mix.Id, [.. mix.Tracks, mix.Tracks[1] with { ProviderID = "again" }, mix.Tracks[3] with { ProviderID = "live", Title = mix.Tracks[3].Title + " (Live)" },
                mix.Tracks[5] with { ProviderID = "gone", Title = "No Longer Here", IsPlayable = false }]);
            model.ShowSheet(new TidySheet(model.Mixes.Get(mix.Id)!));
        });
        Close();
        take("arrange", 1.2, () => { model.Mixes.SetPinned(Named("Gym").Id, true); model.ShowSheet(new ArrangeSheet()); });
        Close();
        AddSongsSheet? add = null;
        take("add-songs", 1.6, () => model.ShowSheet(add = new AddSongsSheet(Named("Road Trip").Id)));
        take("add-songs-search", 1.6, () => add?.Search("love"));
        Close();
        take("select-songs", 1.6, () => model.ShowSheet(new SelectSongsSheet(Named("Late Night Drive"))));
        Close();
        take("mix-details", 1.2, () => model.ShowSheet(new MixDetailsSheet(Named("Late Night Drive"))));
        Close();
        // Songs as another list would name them: a live take, another length, one nobody has.
        var songs = Named("Late Night Drive").Tracks;
        var other = model.Mixes.Create("Summer 2019", [songs[0], songs[1] with { ProviderID = "cut", Duration = songs[1].Duration - 21 }, songs[2] with { ProviderID = "live", Title = songs[2].Title + " (Live)", Duration = songs[2].Duration + 48 },
            songs[3] with { ProviderID = "long", Title = songs[3].Title, Duration = songs[3].Duration + 95 },
            songs[4] with { ProviderID = "gone", Title = "A Song Nobody Has", Artists = [new ArtistRef(null, "Unknown")] }, songs[5]]);
        ConvertSheet? convert = null;
        take("convert-target", 1.4, () => model.ShowSheet(convert = new ConvertSheet(ConvertSource.Of(other))));
        take("convert-review", 4, () => convert!.Work.Start(ProviderId.Spotify));
        take("convert-matched", 1, () => convert!.ShowMatched());
        take("convert-unsure", 1, () => convert!.ScrollBy(700));
        take("convert-search", 2, () => convert!.Search(^1));
        Close();
        take("export", 1.6, () => model.ShowSheet(new ExportSheet(ConvertSource.Of(Named("Late Night Drive")))));
        Close();
        // Made-up names: what a list in a message looks like.
        ImportSheet? import = null;
        take("import", 1, () => model.ShowSheet(import = new ImportSheet()));
        take("import-text", 1, () => import!.Type("Beach Days\n\n" + string.Join('\n', Named("Road Trip").Tracks.Take(8).Select((s, i) => $"{i + 1}. {s.ArtistLine} - {s.Title}"))));
        take("import-songs", 0.6, () => import!.ScrollBy(600));
        Close();
        take("songless-file", 1.8, () =>
        {
            var mix = Named("Late Night Drive") with { About = "For the way home, when the streets are empty." };
            var files = PlaylistTransfer.Write(Path.Combine(Path.GetTempPath(), "songless-shots"), mix, new FlowSettings(), DateTimeOffset.UtcNow);
            model.OpenPlaylistFile(files[PlaylistTransfer.Kind.Songless]);
        });
        Close();
        take("share-links", 2.4, () => model.ShowLinks(MediaItem.Of(Named("Late Night Drive").Tracks[0])));
        Close();
        take("recently-deleted", 1.2, () => model.Open(new RecentlyDeletedPage()));
        Back();
        var liked = new LibraryListPage(LibraryKind.LikedSongs);
        take("library-songs", 2, () => model.Open(liked));
        take("library-find", 1.2, () => liked.Find("lo"));
        take("library-nothing", 1.2, () => liked.Find("zzz"));
        Back();
        take("library-albums", 2, () => model.Open(new LibraryListPage(LibraryKind.Albums)));
        Back();
        var own = model.Provider(ProviderId.YouTubeMusic)!.LibraryAsync(LibraryKind.Playlists, null).Result.Items.OfType<MediaItem.PlaylistItem>().Select(p => p.Playlist).FirstOrDefault(p => p.IsEditable);
        if (own is not null)
        {
            take("service-playlist", 2, () => model.Open(new PlaylistPage(own)));
            take("service-order", 2, () => model.ShowSheet(new ServiceOrderSheet(own, _ => { })));
            Close();
            Back();
        }
        take("search-mine", 2.4, () => { model.Tab = AppTab.Search; wait(1); (shell.Stack.Top as SearchPage)?.SubmitMine("night"); });
        take("search-mine-nothing", 1.6, () => (shell.Stack.Top as SearchPage)?.SubmitMine("qqqq"));
    }
}
