using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Mock;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.Views;

/// <summary>Which page marks the song that plays (<c>--checks</c>, and pictures as <c>marks-*</c>): the one it was started
/// from, with its Play button; a playlist it is in too doesn't.</summary>
internal static class MarkChecks
{
    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) =>
    [
        ("marks-playlist", () => InPlaylist(model, shell, pump, wait)),
        ("marks-mix", () => InMix(model, shell, pump)),
        ("marks-queued", () => Queued(model, shell, pump, wait)),
        ("marks-loose", () => Loose(model, shell, pump, wait)),
    ];

    /// <summary>The songs a page shows as playing: their names, a "+" for the one whose bars move.</summary>
    public static List<string> Marked(Control page) => [.. page.GetVisualDescendants().OfType<RowPress>()
        .SelectMany(row => row.GetVisualDescendants().OfType<PlayingBars>().Where(b => b.IsVisible).Select(b => AutomationProperties.GetName(row) + (b.IsPlaying ? "+" : "")))];

    /// <summary>The word on the page's Play button.</summary>
    public static string? PlayWord(Control page) => page.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == L.T("Play") || t.Text == L.T("Pause"))?.Text;

    /// <summary>A tap on the row of this song.</summary>
    public static void TapRow(Control page, Track song) => page.GetVisualDescendants().OfType<RowPress>().First(r => AutomationProperties.GetName(r) == song.DisplayTitle).OnTap!();

    private static void TapPlay(Control page) => page.GetVisualDescendants().OfType<Press>().First(p => p.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == L.T("Play") || t.Text == L.T("Pause"))).OnTap!();

    public static string? Wrong(string when, Control page, Track? marked, bool playing = true)
    {
        List<string> wanted = marked is null ? [] : [marked.DisplayTitle + (playing ? "+" : "")];
        var word = L.T(marked is not null && playing ? "Pause" : "Play");
        var rows = Marked(page);
        return !rows.SequenceEqual(wanted) ? $"{when}, the rows marked are [{string.Join(", ", rows)}], not [{string.Join(", ", wanted)}]"
            : PlayWord(page) is var says && says != word ? $"{when}, the button says {says}" : null;
    }

    private static MockProvider You(AppModel model) => model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);

    private static readonly PlaybackContext Elsewhere = new(PlaybackContextKind.Search, "love");

    private static string? Guarded(AppModel model, Shell shell, Action<double> pump, Func<string?> check)
    {
        try
        {
            return check();
        }
        finally
        {
            model.Player.Pause();
            while (shell.Stack.Pop()) pump(0.6);
            pump(0.4);
        }
    }

    private static string? InPlaylist(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) => Guarded(model, shell, pump, () =>
    {
        var list = You(model).Catalog.Playlists.First(p => p.IsEditable);
        var loading = You(model).PlaylistAsync(list.ProviderID);
        wait(loading);
        var songs = loading.Result.Tracks;
        // The third song, picked in a search.
        model.Play([songs[2], songs[0]], Elsewhere, 0);
        pump(0.8);
        model.Open(MediaItem.Of(list));
        pump(1.5);
        var page = shell.Stack.Top;
        if (Wrong("a song of the playlist plays from a search", page, null) is { } elsewhere) return elsewhere;
        if (!model.Player.IsPlaying) return "nothing plays";

        // The same song, started here.
        TapRow(page, songs[2]);
        pump(0.8);
        if (model.Player.Current?.Id != songs[2].Id || model.Player.CurrentContext?.Id != list.ProviderID) return $"the tap plays {model.Player.Current?.Title} from {model.Player.CurrentContext}";
        if (Wrong("the same song started on the page", page, songs[2]) is { } here) return here;
        TapPlay(page);
        pump(0.4);
        if (Wrong("paused", page, songs[2], playing: false) is { } paused) return paused;

        // And from the search again, while the page is open.
        model.Play([songs[2], songs[0]], Elsewhere, 0);
        pump(0.8);
        if (Wrong("started elsewhere again", page, null) is { } again) return again;
        TapPlay(page);
        pump(0.8);
        return model.Player.CurrentContext?.Id != list.ProviderID ? "Play didn't start the playlist" : Wrong("Play started the playlist", page, model.Player.Current);
    });

    /// <summary>A Songless playlist renamed while it plays is still the one that plays; another one with the same song isn't.</summary>
    private static string? InMix(AppModel model, Shell shell, Action<double> pump) => Guarded(model, shell, pump, () =>
    {
        var songs = You(model).SampleTracks(4);
        var (one, two) = (model.Mixes.Create("Test Mix", songs), model.Mixes.Create("Test Mix", songs));
        try
        {
            model.Play(model.Mixes.Get(one.Id)!, 1);
            pump(0.8);
            model.Mixes.Rename(one.Id, "Test Mix, Renamed");
            model.Open(new MixPage(two.Id));
            pump(1.5);
            if (Wrong("another playlist of this name plays", shell.Stack.Top, null) is { } other) return other;
            shell.Stack.Pop();
            pump(0.8);
            model.Open(new MixPage(one.Id));
            pump(1.5);
            return Wrong("the playlist was renamed", shell.Stack.Top, songs[1]);
        }
        finally
        {
            foreach (var mix in new[] { one, two }) model.Mixes.Delete(mix.Id);
        }
    });

    /// <summary>A song added by itself plays from nowhere, a whole album from the album.</summary>
    private static string? Queued(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) => Guarded(model, shell, pump, () =>
    {
        var searching = You(model).SearchAsync("love", SearchScope.All);
        wait(searching);
        var album = searching.Result.Albums[0];
        var loading = You(model).AlbumAsync(album.ProviderID);
        wait(loading);
        var songs = loading.Result.Tracks;
        model.Play([You(model).SampleTracks(1)[0]], Elsewhere, 0);
        model.Open(MediaItem.Of(album));
        pump(1.5);
        model.PlayNext(MediaItem.Of(songs[1]));
        pump(0.5);
        model.Player.Next();
        pump(0.8);
        if (model.Player.Current?.Id != songs[1].Id) return $"{model.Player.Current?.Title} plays, not the song added";
        if (Wrong("one song of the album was added by itself", shell.Stack.Top, null) is { } alone) return alone;
        model.PlayNext(MediaItem.Of(album));
        pump(0.8);
        model.Player.Next();
        pump(0.8);
        return model.Player.Current?.Id != songs[0].Id ? $"{model.Player.Current?.Title} plays, not the album" : Wrong("the whole album was added", shell.Stack.Top, songs[0]);
    });

    /// <summary>A search has no source of its own: it marks the song wherever it plays from.</summary>
    private static string? Loose(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) => Guarded(model, shell, pump, () =>
    {
        var searching = You(model).SearchAsync("love", SearchScope.Songs);
        wait(searching);
        var song = searching.Result.Tracks[0];
        var tab = model.Tab;
        try
        {
            model.Play([song], new PlaybackContext(PlaybackContextKind.Playlist, "Late Night Drive", "somewhere"), 0);
            model.Tab = AppTab.Search;
            pump(1);
            ((SearchPage)shell.Stack.Top).Submit("love");
            pump(2);
            return Marked(shell.Stack.Top).Contains(song.DisplayTitle + "+") ? null : $"the search doesn't mark {song.DisplayTitle}: [{string.Join(", ", Marked(shell.Stack.Top))}]";
        }
        finally { model.Tab = tab; }
    });

    /// <summary>One playlist twice: its song played from a search, then started on the page.</summary>
    public static void Pictures(Action<string, double, Action> take, Action<double> pump, AppModel model, Shell shell)
    {
        var mix = model.Mixes.Sorted[0];
        var song = mix.Tracks.First(t => t.Provider == ProviderId.YouTubeMusic);
        take("marks-elsewhere", 1.8, () => { model.Play([song], Elsewhere, 0); model.Open(new MixPage(mix.Id)); pump(1); shell.Stack.Top.ScrollBy(300); });
        take("marks-here", 1.2, () => { if (shell.Stack.Top is MixPage page) TapRow(page, song); });
        shell.Stack.Pop();
        pump(0.8);
    }
}
