using System.Text;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>
/// Playlists in and out: export as M3U8 (web links) or CSV, import such a file into a new Songless playlist, and
/// convert a playlist to another service (the iPhone's Convert). Import and convert find each song by searching
/// (title, artists, length must agree, <see cref="SongMatcher"/>), a few at a time, with progress and Cancel, and end
/// with what wasn't found.
/// </summary>
public static class PlaylistTransfer
{
    private static AppServices S => App.Services;
    private static ShellPage Shell => ShellPage.Current;
    private static nint Hwnd => App.MainWindow?.Hwnd ?? 0;
    private const string SonglessTarget = "songless";

    // MARK: Export

    public static async Task ExportAsync(string name, Func<Task<IReadOnlyList<Track>?>> load)
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = PlaylistFiles.SafeFileName(name) };
        picker.FileTypeChoices.Add(T("M3U8 Playlist"), [".m3u8"]);
        picker.FileTypeChoices.Add(T("CSV Spreadsheet"), [".csv"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        if (await load() is not { } tracks) return;
        var entries = tracks.Select(PlaylistFileEntry.Of).ToList();
        try
        {
            var csv = file.FileType.Equals(".csv", StringComparison.OrdinalIgnoreCase);
            // Excel reads a CSV as UTF-8 only with the byte order mark; M3U8 is UTF-8 by name and goes without.
            await File.WriteAllTextAsync(file.Path, csv ? PlaylistFiles.WriteCsv(entries) : PlaylistFiles.WriteM3U8(name, entries), new UTF8Encoding(csv));
            Shell.ShowNotice(F("Saved {0} ({1})", file.Name, F("{0} songs", entries.Count)), InfoBarSeverity.Success);
        }
        catch (Exception e)
        {
            Shell.ShowNotice(F("Couldn't save {0}. {1}", file.Name, e.Message), InfoBarSeverity.Error);
        }
    }

    // MARK: Import

    public static async Task ImportAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var ext in new[] { ".m3u8", ".m3u", ".csv", ".txt" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSingleFileAsync() is not { } file) return;
        string text;
        try
        {
            text = await File.ReadAllTextAsync(file.Path);
        }
        catch (Exception e)
        {
            Shell.ShowNotice(F("Couldn't read {0}. {1}", file.Name, e.Message), InfoBarSeverity.Error);
            return;
        }
        var entries = PlaylistFiles.Read(text, file.Name).Where(e => e.Title.Length > 0).ToList();
        if (entries.Count == 0)
        {
            Shell.ShowNotice(F("No songs found in {0}.", file.Name), InfoBarSeverity.Warning);
            return;
        }
        var name = PlaylistFiles.NameIn(text, file.Name);
        var results = await MatchAsync(F("Importing “{0}”", name), entries, entry => ServicesFor(entry.LinkedService));
        if (results is null) return;
        var found = results.Where(r => r.Track is not null).Select(r => r.Track!).ToList();
        if (found.Count == 0)
        {
            await SummaryAsync(T("Nothing Found"), F("None of the {0} songs in {1} were found on your services.", entries.Count, file.Name), results, null);
            return;
        }
        var mix = S.Mixes.Create(name, found);
        await SummaryAsync(T("Playlist Imported"), F("{0} of {1} songs are in “{2}”.", found.Count, entries.Count, name), results,
            () => Shell.Navigate("mix", mix.Id.ToString()));
    }

    /// <summary>Where to look for a song: the service its link names first, then the main service, then the others.</summary>
    private static IReadOnlyList<IMusicProvider> ServicesFor(ProviderId? linked)
    {
        var searchable = S.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search)).ToList();
        if (linked is { } id && searchable.FirstOrDefault(p => p.Id == id) is { } first)
            return [first, .. searchable.Where(p => p != first)];
        return searchable;
    }

    // MARK: Convert

    /// <summary>The services a converted playlist can go to: signed in, and able to make playlists.</summary>
    private static List<IMusicProvider> Writable() =>
        S.Providers.Where(p => p.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.PlaylistEditing) && p.Capabilities.HasFlag(ProviderCapabilities.Search)).ToList();

    public static async Task ConvertAsync(string title, ProviderId? from, Func<Task<IReadOnlyList<Track>?>> load)
    {
        var choices = new List<(string Tag, string Text)>();
        foreach (var p in Writable().Where(p => p.Id != from)) choices.Add((p.Id.RawValue(), p.Id.DisplayName()));
        choices.Add((SonglessTarget, F("{0} Playlist", ProductInfo.Name)));
        var combo = new ComboBox { MinWidth = 260, Header = T("Convert To") };
        AutomationProperties.SetAutomationId(combo, "ConvertTarget");
        foreach (var (tag, text) in choices) combo.Items.Add(new ComboBoxItem { Content = text, Tag = tag });
        combo.SelectedIndex = 0;
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock
        {
            Text = T("Makes a copy of this playlist on the service you pick: each song is looked up there by title, artist and length. Songs it can't find are listed at the end."),
            TextWrapping = TextWrapping.Wrap,
        });
        body.Children.Add(combo);
        if (Writable().Count == 0)
            body.Children.Add(new TextBlock
            {
                Text = T("Sign in to YouTube Music, Spotify or SoundCloud to convert to them."),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["OpenMusicSecondaryCaptionStyle"],
            });
        var dialog = new ContentDialog
        {
            Title = F("Convert “{0}”", title),
            Content = body,
            PrimaryButtonText = T("Convert"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        if ((combo.SelectedItem as ComboBoxItem)?.Tag is not string target) return;
        if (await load() is not { Count: > 0 } tracks) return;

        IMusicProvider? service = target == SonglessTarget ? null : S.Providers.FirstOrDefault(p => p.Id.RawValue() == target);
        var entries = tracks.Select(PlaylistFileEntry.Of).ToList();
        // A Songless playlist holds any service's songs: those already playable stay as they are.
        var results = service is null
            ? tracks.Select((t, i) => new MatchResult(entries[i], t)).ToList()
            : await MatchAsync(F("Converting “{0}”", title), entries, _ => [service], tracks);
        if (results is null) return;
        var found = results.Where(r => r.Track is not null).Select(r => r.Track!).ToList();
        if (found.Count == 0)
        {
            await SummaryAsync(T("Nothing Found"), F("None of the {0} songs were found on {1}.", tracks.Count, service?.Id.DisplayName() ?? ProductInfo.Name), results, null);
            return;
        }
        if (service is null)
        {
            var mix = S.Mixes.Create(title, found);
            Shell.ShowNotice(F("Made the {0} playlist “{1}”", ProductInfo.Name, title), InfoBarSeverity.Success, T("Open"), () => Shell.Navigate("mix", mix.Id.ToString()));
            return;
        }
        try
        {
            var account = new PlaylistWriteAccount(service.AuthStatus.Account?.Id, service.Session);
            var created = await service.CreatePlaylistAsync(title, F("Converted with {0}", ProductInfo.Name), account);
            foreach (var chunk in found.Chunk(50)) await service.AddAsync(chunk, created.ProviderID, account);
            await SummaryAsync(T("Playlist Converted"), F("{0} of {1} songs are in “{2}” on {3}.", found.Count, tracks.Count, title, service.Id.DisplayName()), results,
                () => Shell.Navigate("playlist", AppServices.PageId(service.Id, created.ProviderID)));
        }
        catch (Exception e)
        {
            Shell.ShowNotice(F("Couldn't make the playlist on {0}. {1}", service.Id.DisplayName(), e.Message), InfoBarSeverity.Error);
        }
    }

    // MARK: Matching

    private sealed record MatchResult(PlaylistFileEntry Entry, Track? Track);

    /// <summary>Looks each song up, three at a time, under a progress dialog with Cancel. Null when cancelled.
    /// <paramref name="originals"/>: songs already on a service; one on the service being searched is kept as it is.</summary>
    private static async Task<List<MatchResult>?> MatchAsync(string title, IReadOnlyList<PlaylistFileEntry> entries,
        Func<PlaylistFileEntry, IReadOnlyList<IMusicProvider>> servicesFor, IReadOnlyList<Track>? originals = null)
    {
        using var cts = new CancellationTokenSource();
        var bar = new ProgressBar { Maximum = entries.Count, Value = 0, MinWidth = 320 };
        var status = new TextBlock { Text = F("Looking up {0} of {1}…", 0, entries.Count) };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(status);
        panel.Children.Add(bar);
        var dialog = new ContentDialog { Title = title, Content = panel, CloseButtonText = T("Cancel") };
        var shown = Dialogs.ShowAsync(dialog);
        var results = new MatchResult[entries.Count];
        var done = 0;
        using var gate = new SemaphoreSlim(3);
        var work = Task.WhenAll(entries.Select(async (entry, i) =>
        {
            await gate.WaitAsync(cts.Token);
            try
            {
                var services = servicesFor(entry);
                Track? found = null;
                if (originals is not null && services.Count == 1 && originals[i].Provider == services[0].Id) found = originals[i];
                foreach (var service in services)
                {
                    if (found is not null) break;
                    found = await FindAsync(service, entry, cts.Token);
                }
                results[i] = new MatchResult(entry, found);
            }
            finally
            {
                gate.Release();
                done++;
                bar.Value = done;
                status.Text = F("Looking up {0} of {1}…", done, entries.Count);
            }
        }));
        var first = await Task.WhenAny(work, shown);
        if (first == shown)
        {
            // Closed (Cancel or Esc) before the end.
            cts.Cancel();
            try { await work; } catch (OperationCanceledException) { }
            return null;
        }
        dialog.Hide();
        await shown;
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        return [.. results];
    }

    /// <summary>The service's best match for a song, or null (a failed search counts as not found).</summary>
    private static async Task<Track?> FindAsync(IMusicProvider service, PlaylistFileEntry entry, CancellationToken ct)
    {
        if (entry.Query.Length == 0) return null;
        try
        {
            var results = await service.SearchAsync(entry.Query, SearchScope.Songs, ct);
            var target = entry.Target(service.Id);
            // Without an artist the best a title can score is an exact match (4) plus a close length (2).
            var minimum = target.Artists.Count == 0 ? 4 : 6;
            return SongMatcher.Best(results.Tracks.Where(t => t.IsPlayable), target, 10, minimum);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            Log.Info($"transfer: a {service.Id.RawValue()} search failed: {Log.Redact(e.Message)}");
            return null;
        }
    }

    /// <summary>What came of it, with the songs that weren't found listed (they can be copied as text).</summary>
    private static async Task SummaryAsync(string title, string message, IReadOnlyList<MatchResult> results, Action? open)
    {
        var missing = results.Where(r => r.Track is null).Select(r => (Title: OpenMusic.Core.Support.TitleNoise.Display(r.Entry.Title), r.Entry.Artist))
            .Select(e => e.Artist.Length > 0 ? $"{e.Artist} – {e.Title}" : e.Title).ToList();
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        if (missing.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = F("Not found ({0})", missing.Count), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            var list = new TextBox
            {
                Text = string.Join("\r\n", missing),
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                MaxHeight = 220,
            };
            AutomationProperties.SetAutomationId(list, "TransferNotFound");
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            panel.Children.Add(list);
        }
        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            CloseButtonText = open is null ? T("OK") : T("Close"),
            PrimaryButtonText = open is null ? "" : T("Open Playlist"),
            DefaultButton = open is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) open?.Invoke();
    }
}
