using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Controls;
using OpenMusic.App.Pages;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>
/// <c>.songless</c> files (<see cref="SharedPlaylist"/>): the file type for this user, and opening one. A file from
/// somebody else is shown first (name, cover, songs, whether it plays with Flow); only then is a playlist added, and one
/// that is already here is never replaced without asking. iOS: SongFileSheet.
/// </summary>
public static class SonglessFiles
{
    private const string ProgId = "Songless.Playlist";
    private static AppServices S => App.Services;
    private static ShellPage Shell => ShellPage.Current;

    // MARK: File type

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>Registers <c>.songless</c> for this user (HKCU) to open with this exe, like the songless: links
    /// (Program.RegisterUrlScheme). The installer takes it out again on uninstall.</summary>
    public static void RegisterFileType()
    {
        try
        {
            if (Environment.ProcessPath is not { } exe) return;
            var command = $"\"{exe}\" \"%1\"";
            using var classes = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            using var type = classes.CreateSubKey(ProgId);
            using var open = type.CreateSubKey(@"shell\open\command");
            using var extension = classes.CreateSubKey(SharedPlaylist.FileExtension);
            if (open.GetValue(null) as string == command && extension.GetValue(null) as string == ProgId) return;
            type.SetValue(null, T("Songless Playlist"));
            using (var icon = type.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exe}\",0");
            open.SetValue(null, command);
            extension.SetValue(null, ProgId);
            using (var with = extension.CreateSubKey("OpenWithProgids")) with.SetValue(ProgId, "");
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
            Log.Info("registered .songless files for this user");
        }
        catch (Exception e)
        {
            Log.Error($"couldn't register .songless files: {e.GetType().Name}");
        }
    }

    public static bool IsSonglessFile(Uri link) =>
        link.IsFile && link.LocalPath.EndsWith(SharedPlaylist.FileExtension, StringComparison.OrdinalIgnoreCase);

    // MARK: Opening one

    /// <summary>Opens a <c>.songless</c> file from Explorer, the picker or a drop: its preview, or what is wrong with it.</summary>
    public static async Task OpenAsync(string path)
    {
        SharedPlaylist file;
        try
        {
            file = await Task.Run(() => SharedPlaylist.Open(path));
        }
        catch (SharedPlaylistException e)
        {
            Log.Info($"songless file: refused, {e.Reason}");
            Shell.ShowNotice(Text(e.Reason), InfoBarSeverity.Warning);
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Shell.ShowNotice(F("Couldn't read {0}. {1}", Path.GetFileName(path), e.Message), InfoBarSeverity.Error);
            return;
        }
        catch (Exception e)
        {
            // Never nothing: Songless came to the front for this file.
            Log.Error($"songless file: can't be read, {e.GetType().Name}");
            Shell.ShowNotice(Text(SharedPlaylistError.NotAPlaylist), InfoBarSeverity.Warning);
            return;
        }
        Log.Info($"songless file: {file.Tracks.Count} songs, {file.Skipped} left out, {file.Transitions.Count} transitions");
        await ShowAsync(file);
    }

    private static string Text(SharedPlaylistError reason) => reason switch
    {
        SharedPlaylistError.TooLarge => T("This file is too large for a Songless playlist."),
        SharedPlaylistError.NewerVersion => T("This playlist was made with a newer Songless. Update Songless to open it."),
        SharedPlaylistError.NoSongs => T("This playlist has no songs Songless can use."),
        _ => T("This file isn't a Songless playlist."),
    };

    /// <summary>What is in the file, with Add (or, for one that is already here, Add as Copy and Replace).</summary>
    private static async Task ShowAsync(SharedPlaylist file)
    {
        var here = S.Mixes.Get(file.Id);
        // The picture is drawn anew: only pixels of a stranger's file are kept and go on to other devices.
        var cover = await CoverAsync(file.Cover);
        var mix = new Mix { Id = file.Id, Title = file.Title, About = file.About, Cover = cover, Tracks = file.Tracks, Created = DateTimeOffset.UtcNow, Updated = DateTimeOffset.UtcNow };

        var head = new Grid { ColumnSpacing = 16 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(PageParts.MixCover(mix, 112));
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = file.Title, Style = PageParts.Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis });
        words.Children.Add(PageParts.Secondary(string.Join(" · ", new[]
        {
            file.Tracks.Count == 1 ? T("1 song") : F("{0} songs", file.Tracks.Count),
            string.Join(", ", mix.Services.Select(s => s.DisplayName())),
        })));
        if (file.Flow || file.Transitions.Count > 0)
            words.Children.Add(PageParts.Secondary(file.Transitions.Count == 0 ? T("Plays with Flow") : TransitionCount(file)));
        Grid.SetColumn(words, 1);
        head.Children.Add(words);

        var body = new StackPanel { Spacing = 14, Width = 460 };
        body.Children.Add(head);
        if (file.About is { } about) body.Children.Add(new TextBlock { Text = about, TextWrapping = TextWrapping.Wrap, MaxLines = 5, TextTrimming = TextTrimming.CharacterEllipsis });
        var songs = new StackPanel { Spacing = 6 };
        const int shown = 100;
        foreach (var track in file.Tracks.Take(shown))
        {
            var line = new TextBlock { Text = track.ArtistLine.Length > 0 ? $"{track.DisplayTitle} – {track.ArtistLine}" : track.DisplayTitle, TextTrimming = TextTrimming.CharacterEllipsis };
            songs.Children.Add(line);
        }
        if (file.Tracks.Count > shown) songs.Children.Add(PageParts.Secondary(F("and {0} more", file.Tracks.Count - shown)));
        var scroller = new ScrollViewer { Content = songs, MaxHeight = 220, Padding = new Thickness(0, 0, 16, 0), IsTabStop = true };
        AutomationProperties.SetName(scroller, T("Songs"));
        AutomationProperties.SetAutomationId(scroller, "SonglessFileSongs");
        body.Children.Add(scroller);
        if (file.Skipped > 0) body.Children.Add(PageParts.Secondary(file.Skipped == 1 ? T("1 song in the file can't be used and is left out.") : F("{0} songs in the file can't be used and are left out.", file.Skipped)));
        var transitions = new CheckBox { Content = T("Take over Flow and its transitions"), IsChecked = true };
        AutomationProperties.SetAutomationId(transitions, "SonglessFileTransitions");
        if (file.Flow || file.Transitions.Count > 0) body.Children.Add(transitions);
        if (here is not null)
            body.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational,
                Message = F("You already have this playlist, as “{0}”. Replace it, or keep both?", here.Title),
            });

        var dialog = new ContentDialog
        {
            Title = T("Songless Playlist"),
            Content = body,
            PrimaryButtonText = here is null ? T("Add Playlist") : T("Keep Both"),
            SecondaryButtonText = here is null ? "" : T("Replace"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        var choice = await Dialogs.ShowAsync(dialog);
        if (choice == ContentDialogResult.None) return;
        var added = Add(mix, replace: here is not null && choice == ContentDialogResult.Secondary);
        if (transitions.IsChecked == true) TakeTransitions(file, added, replace: here is not null && choice == ContentDialogResult.Secondary);
        Shell.Navigate("mix", added.Id.ToString());
        Shell.ShowNotice(F("Added “{0}”", added.Title), InfoBarSeverity.Success);
    }

    private static string TransitionCount(SharedPlaylist file) =>
        (file.Flow ? T("Plays with Flow") + " · " : "") + (file.Transitions.Count == 1 ? T("1 transition of its own") : F("{0} transitions of its own", file.Transitions.Count));

    private static Mix Add(Mix mix, bool replace)
    {
        if (S.Mixes.Get(mix.Id) is { } here)
        {
            if (replace) mix = mix with { Created = here.Created, Pinned = here.Pinned };
            else mix = mix with { Id = Guid.NewGuid() };
        }
        // Like a restored one: it counts as changed now, and the version it replaces is kept for 30 days.
        S.Mixes.Restore([mix]);
        return S.Mixes.Get(mix.Id) ?? mix;
    }

    /// <summary>Flow on for the playlist when it was, and the transitions between its songs.</summary>
    private static void TakeTransitions(SharedPlaylist file, Mix mix, bool replace)
    {
        var flow = S.Flow;
        foreach (var (key, choice) in file.TransitionsBeside(flow.PairTransitions, replace)) flow.PairTransitions[key] = choice;
        if (file.Flow) flow.SetFlow(true, mix.Context);
        else flow.Changed?.Invoke();
    }

    private static async Task<byte[]?> CoverAsync(byte[]? cover)
    {
        if (cover is null) return null;
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(cover.AsBuffer());
            stream.Seek(0);
            return await MediaMenus.SquareJpegAsync(stream);
        }
        catch (Exception e)
        {
            Log.Info($"songless file: its cover can't be read ({e.GetType().Name})");
            return null;
        }
    }
}
