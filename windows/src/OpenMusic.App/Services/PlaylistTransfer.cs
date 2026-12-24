using System.Text;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using OpenMusic.Providers.YouTube;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>
/// Playlists in and out: export as M3U8 (web links) or CSV, import such a file into a new Songless playlist, and
/// convert a playlist to another service (the iPhone's Convert). Both find each song by searching, a few at a time, with
/// progress and Cancel, and end with what wasn't found. Import takes the best match (title, artists and length must agree,
/// <see cref="SongMatcher"/>); convert shows every match first (<see cref="Pages.ConvertPage"/>), and one that breaks off
/// while the playlist is filled goes on later (<see cref="ConvertJobs"/>).
/// </summary>
public static class PlaylistTransfer
{
    private static AppServices S => App.Services;
    private static ShellPage Shell => ShellPage.Current;
    private static nint Hwnd => App.MainWindow?.Hwnd ?? 0;
    private const string SonglessTarget = "songless";

    // MARK: Export

    /// <param name="mix">The Songless playlist it is: a .songless file then carries its cover, words and transitions.</param>
    public static async Task ExportAsync(string name, Func<Task<IReadOnlyList<Track>?>> load, Mix? mix = null)
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = PlaylistFiles.SafeFileName(name) };
        if (mix is not null) picker.FileTypeChoices.Add(T("Songless Playlist"), [SharedPlaylist.FileExtension]);
        picker.FileTypeChoices.Add(T("M3U8 Playlist"), [".m3u8"]);
        picker.FileTypeChoices.Add(T("CSV Spreadsheet"), [".csv"]);
        if (mix is null) picker.FileTypeChoices.Add(T("Songless Playlist"), [SharedPlaylist.FileExtension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        if (await load() is not { } tracks)
        {
            // The dialog made an empty file for a new name: nothing was saved, so it goes.
            try
            {
                if (new FileInfo(file.Path) is { Exists: true, Length: 0 } empty) empty.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            return;
        }
        var entries = tracks.Select(t => PlaylistFileEntry.Of(t, S.Own.MatchOf(t))).ToList();
        try
        {
            if (file.FileType.Equals(SharedPlaylist.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                var shared = await SaveSonglessAsync(file.Path, name, tracks, mix);
                var said = F("Saved {0} ({1})", file.Name, F("{0} songs", entries.Count - shared.NotIncluded));
                Shell.ShowNotice(Without(said, shared), InfoBarSeverity.Success);
                return;
            }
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

    /// <summary>A .songless file: a Songless playlist as it is, or a service's playlist as a new one.</summary>
    /// <returns>What is in it, and what couldn't be.</returns>
    internal static async Task<SharedPlaylist> SaveSonglessAsync(string path, string name, IReadOnlyList<Track> tracks, Mix? mix)
    {
        var now = DateTimeOffset.UtcNow;
        var shared = SharedPlaylist.Of(mix ?? new Mix { Id = Guid.NewGuid(), Title = name, Tracks = [.. tracks], Created = now, Updated = now }, S.Flow, S.Own.MatchOf);
        await File.WriteAllBytesAsync(path, await Task.Run(() => shared.Encode(now)));
        return shared;
    }

    /// <summary>What was saved, and which of the listener's files aren't in it.</summary>
    internal static string Without(string saved, SharedPlaylist shared) => string.Join(" ", new[]
    {
        saved.TrimEnd('.') + ".",
        shared.NotIncluded > 0 ? F("{0} of your files aren't included", shared.NotIncluded) + "." : null,
        shared.TransitionsLeftOut ? T("Transitions with your files aren't included.") : null,
    }.OfType<string>()) is var all && shared is { NotIncluded: 0, TransitionsLeftOut: false } ? saved : all;

    // MARK: Import

    public static async Task ImportAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var ext in new[] { SharedPlaylist.FileExtension, ".m3u8", ".m3u", ".csv", ".txt" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        if (await picker.PickSingleFileAsync() is not { } file) return;
        if (file.FileType.Equals(SharedPlaylist.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            await SonglessFiles.OpenAsync(file.Path);
            return;
        }
        string text;
        try
        {
            if (new FileInfo(file.Path).Length > PlaylistFiles.MaxBytes)
            {
                Shell.ShowNotice(T("This file is too large."), InfoBarSeverity.Error);
                return;
            }
            // Not only UTF-8: a German Excel writes its CSV in code page 1252 (DATEN-04).
            text = PlaylistFiles.Decode(await File.ReadAllBytesAsync(file.Path));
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
        await SummaryAsync(T("Playlist Imported"), F("{0} of {1} songs added to “{2}”.", found.Count, entries.Count, name), results,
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

    /// <summary>The services' choices from earlier conversions, and conversions that aren't finished (the demo keeps both in
    /// memory).</summary>
    private static ConvertMemory Memory => _memory ??= new(S.IsDemo ? null : Path.Combine(AppServices.DataDirectory, "convert-choices.json"), LogLine);
    private static ConvertMemory? _memory;

    /// <summary>The song chosen by hand for <paramref name="song"/> on a service, in an earlier conversion.</summary>
    internal static Track? Choice(Track song, ProviderId service) => Memory.Choice(song, service)?.Track;
    internal static ConvertJobs Jobs => _jobs ??= new(S.IsDemo ? null : Path.Combine(AppServices.DataDirectory, "convert-pending.json"), LogLine);
    private static ConvertJobs? _jobs;

    private static void LogLine(string message) => Log.Info("transfer: " + Log.Redact(message));

    private static PlaylistWriteAccount AccountOf(IMusicProvider service) => new(service.AuthStatus.Account?.Id, service.Session);

    /// <param name="source">Which playlist it is ("spotify:…", "mix:…"), so a conversion of it that broke off is found again.</param>
    public static async Task ConvertAsync(string title, string source, ProviderId? from, Func<Task<IReadOnlyList<Track>?>> load)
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
            Text = T("Each song is looked up on the service by its name, artist and length. You check the songs Songless isn't sure about before anything is created."),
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

        var service = target == SonglessTarget ? null : S.Providers.FirstOrDefault(p => p.Id.RawValue() == target);
        if (service is not null && Jobs.For(source, service.Id, AccountOf(service).AccountId) is { } unfinished)
        {
            if (Jobs.IsFilling(unfinished.Id))
            {
                Shell.ShowNotice(F("Adding {0} of {1}…", unfinished.Done, unfinished.Total), InfoBarSeverity.Informational);
                return;
            }
            if (!await ResumeAsync(unfinished, service)) return;
        }
        if (await load() is not { Count: > 0 } tracks) return;
        if (service is null)
        {
            // A Songless playlist holds any service's songs: those already playable stay as they are.
            OpenMix(S.Mixes.Create(title, tracks));
            return;
        }
        var session = new ConvertSession(title, source, tracks, service, Memory, Jobs, LogLine) { MatchOf = S.Own.MatchOf };
        if (await ProgressAsync(F("Converting “{0}”", title), tracks.Count, n => F("Looking up {0} of {1}…", n, tracks.Count), session.MatchAsync))
            Shell.Navigate("convert", session);
    }

    /// <summary>Songs of a text or a picture (<see cref="SongListImport"/>): looked up on <paramref name="target"/> and, for
    /// those it doesn't have, on the <paramref name="others"/>; the review page then makes the playlist.</summary>
    internal static Task ReviewListAsync(string title, IReadOnlyList<PlaylistFileEntry> songs, IMusicProvider target, IReadOnlyList<IMusicProvider> others) =>
        ReviewAsync(title, [.. songs.Select(s => ListedSongs.Of(s, target.Id))], target, others);

    private static async Task ReviewAsync(string title, IReadOnlyList<Track> tracks, IMusicProvider target, IReadOnlyList<IMusicProvider> others)
    {
        var session = new ConvertSession(title, $"list:{Guid.NewGuid()}", tracks, target, Memory, Jobs, LogLine) { Others = others, SaveAsMix = true, MatchOf = S.Own.MatchOf };
        if (await ProgressAsync(F("Importing “{0}”", title), tracks.Count, n => F("Looking up {0} of {1}…", n, tracks.Count), session.MatchAsync))
            Shell.Navigate("convert", session);
    }

    /// <summary>Songs of which some are only names (Stats with an imported history): those are looked up, on the main service
    /// first; the others stay as they are.</summary>
    internal static async Task ReviewNamesAsync(string title, IReadOnlyList<Track> tracks)
    {
        var searchable = S.Providers.Where(p => p.Capabilities.HasFlag(ProviderCapabilities.Search)).ToList();
        if (searchable.Count == 0) return;
        await ReviewAsync(title, [.. tracks.Select(t => t.LookedUpOn(searchable[0].Id))], searchable[0], searchable.Skip(1).ToList());
    }

    /// <summary>Whether a converted playlist can be made on the service itself.</summary>
    internal static bool CanWrite(IMusicProvider service) => Writable().Contains(service);

    private static void OpenMix(Mix mix) =>
        Shell.ShowNotice(F("Made the {0} playlist “{1}”", ProductInfo.Name, mix.Title), InfoBarSeverity.Success, T("Open"), () => Shell.Navigate("mix", mix.Id.ToString()));

    /// <summary>The review page's Create (or Continue, when an earlier try broke off).</summary>
    public static async Task CreateAsync(ConvertSession session)
    {
        if (session.IsCreating) return;
        var service = session.Target;
        var name = service.Id.DisplayName();
        if (session.SaveAsMix && session.Job is null)
        {
            session.Remember();
            var mix = S.Mixes.Create(session.FinalName, session.Included);
            Shell.CloseConvert(session);
            OpenMix(mix);
            return;
        }
        try
        {
            var done = await session.CreateAsync(AccountOf(service), F("Converted with {0}", ProductInfo.Name));
            Shell.RefreshPlaylists();
            Shell.CloseConvert(session);
            var missing = session.LeftOut.Select(t => new MatchResult(PlaylistFileEntry.Of(t), null)).ToList();
            await SummaryAsync(T("Playlist Converted"), F("{0} of {1} songs added to “{2}” on {3}.", done.Total, session.Rows.Count, done.Title, name), missing,
                () => OpenPlaylist(service, done.PlaylistId), session.Rows.Any(r => r.Skipped) ? "Left out ({0})" : "Not found ({0})");
        }
        catch (Exception e)
        {
            LogLine($"couldn't finish the playlist on {name}: {e.Message}");
            if (session.Job is not { } job)
            {
                Shell.ShowNotice(F("Couldn't make the playlist on {0}. {1}", name, e.Message), InfoBarSeverity.Error);
                return;
            }
            Shell.RefreshPlaylists();
            switch (await AskAsync(job, name, e.Message))
            {
                case Unfinished.Continue: await CreateAsync(session); break;
                case Unfinished.Delete: await DiscardAsync(session); break;
                case Unfinished.StartOver:
                    Jobs.Remove(job.Id);
                    session.CheckJob();
                    await CreateAsync(session);
                    break;
            }
        }
    }

    /// <summary>Deletes the playlist an unfinished conversion made; the review page stays, to change something and start over.</summary>
    public static Task DiscardAsync(ConvertSession session) =>
        session.Job is { } job ? DeleteAsync(job, () => session.DiscardAsync(AccountOf(session.Target))) : Task.CompletedTask;

    private static async Task DeleteAsync(ConvertJob job, Func<Task> delete)
    {
        try
        {
            await delete();
            Shell.RefreshPlaylists();
            Shell.ShowNotice(F("Deleted “{0}”", job.Title), InfoBarSeverity.Informational);
        }
        catch (Exception e)
        {
            Shell.ShowNotice(F("Couldn't delete “{0}”. {1}", job.Title, e.Message), InfoBarSeverity.Error);
        }
    }

    private static void OpenPlaylist(IMusicProvider service, string id) => Shell.Navigate("playlist", AppServices.PageId(service.Id, id));

    private enum Unfinished { Later, Continue, Delete, StartOver }

    /// <summary>A conversion that stopped partway: go on, delete the half-filled playlist, or leave that one alone and make
    /// another (the way out when the service refuses both).</summary>
    private static async Task<Unfinished> AskAsync(ConvertJob job, string service, string? why)
    {
        var startsOver = false;
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock
        {
            Text = F("{0} of {1} songs added to “{2}” on {3}.", job.Done, job.Total, job.Title, service) + " " + T("Continue adds the rest.") + (string.IsNullOrEmpty(why) ? "" : "\n\n" + why),
            TextWrapping = TextWrapping.Wrap,
        });
        var another = new HyperlinkButton { Content = T("Leave it as it is and make a new playlist"), Padding = new Thickness(0, 4, 0, 4) };
        AutomationProperties.SetAutomationId(another, "ConvertStartOver");
        body.Children.Add(another);
        var dialog = new ContentDialog
        {
            Title = T("This Conversion Isn't Finished"),
            Content = body,
            PrimaryButtonText = T("Continue"),
            SecondaryButtonText = T("Delete Playlist"),
            CloseButtonText = T("Not Now"),
            DefaultButton = ContentDialogButton.Primary,
        };
        another.Click += (_, _) =>
        {
            startsOver = true;
            dialog.Hide();
        };
        return await Dialogs.ShowAsync(dialog) switch
        {
            ContentDialogResult.Primary => Unfinished.Continue,
            ContentDialogResult.Secondary => Unfinished.Delete,
            _ => startsOver ? Unfinished.StartOver : Unfinished.Later,
        };
    }

    /// <summary>Convert asked for again for a playlist whose conversion broke off (Songless may have been closed since):
    /// its songs and choices are the saved ones. True: the listener wants a new playlist instead.</summary>
    private static async Task<bool> ResumeAsync(ConvertJob job, IMusicProvider service)
    {
        var name = service.Id.DisplayName();
        string? why = null;
        while (true)
        {
            switch (await AskAsync(job, name, why))
            {
                case Unfinished.Delete:
                    await DeleteAsync(job, () => Jobs.DeleteAsync(job, service, AccountOf(service)));
                    return false;
                case Unfinished.StartOver:
                    Jobs.Remove(job.Id);
                    return true;
                case Unfinished.Later: return false;
            }
            try
            {
                var finished = await ProgressAsync(F("Converting “{0}”", job.Title), job.Total, n => F("Adding {0} of {1}…", n, job.Total),
                    (progress, ct) => Jobs.FillAsync(job, service, AccountOf(service), resumes: true, j => progress(j.Done), ct));
                Shell.RefreshPlaylists();
                if (!finished) return false;
                await SummaryAsync(T("Playlist Converted"), F("{0} of {1} songs added to “{2}” on {3}.", job.Total, job.Total, job.Title, name), [], () => OpenPlaylist(service, job.PlaylistId));
                return false;
            }
            catch (Exception e)
            {
                LogLine($"couldn't finish the playlist on {name}: {e.Message}");
                why = e.Message;
                job = Jobs.All.FirstOrDefault(j => j.Id == job.Id) ?? job;
            }
        }
    }

    /// <summary>Runs <paramref name="work"/> under a dialog with a progress bar and Cancel. False when cancelled; what it
    /// throws comes out here.</summary>
    private static async Task<bool> ProgressAsync(string title, int total, Func<int, string> text, Func<Action<int>, CancellationToken, Task> work)
    {
        using var cts = new CancellationTokenSource();
        var bar = new ProgressBar { Maximum = total, Value = 0, MinWidth = 320 };
        var status = new TextBlock { Text = text(0) };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(status);
        panel.Children.Add(bar);
        var dialog = new ContentDialog { Title = title, Content = panel, CloseButtonText = T("Cancel") };
        var shown = Dialogs.ShowAsync(dialog);
        // Started here, on the UI thread: the progress callback comes back to it.
        var running = work(n =>
        {
            bar.Value = n;
            status.Text = text(n);
        }, cts.Token);
        if (await Task.WhenAny(running, shown) == shown) cts.Cancel(); // Closed (Cancel or Esc) before the end.
        else dialog.Hide();
        await shown;
        try
        {
            await running;
            return !cts.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // MARK: Matching

    private sealed record MatchResult(PlaylistFileEntry Entry, Track? Track);

    /// <summary>Looks each song up (<see cref="PlaylistMatch"/>, a few at a time) under a progress dialog with Cancel.
    /// Null when cancelled. <paramref name="originals"/>: songs already on a service; one on the service being searched
    /// is kept as it is.</summary>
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
        // Started here, on the UI thread: the progress callback comes back to it.
        var work = PlaylistMatch.MatchAsync(entries, servicesFor, originals, done =>
        {
            bar.Value = done;
            status.Text = F("Looking up {0} of {1}…", done, entries.Count);
        }, message => Log.Info("transfer: " + Log.Redact(message)), cts.Token);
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
        Track?[] found;
        try
        {
            found = await work;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        return [.. entries.Select((entry, i) => new MatchResult(entry, found[i]))];
    }

    /// <summary>What came of it, with the songs that weren't found listed (they can be copied as text).</summary>
    private static async Task SummaryAsync(string title, string message, IReadOnlyList<MatchResult> results, Action? open, string missingTitle = "Not found ({0})")
    {
        var missing = results.Where(r => r.Track is null).Select(r => (Title: OpenMusic.Core.Support.TitleNoise.Display(r.Entry.Title), r.Entry.Artist))
            .Select(e => e.Artist.Length > 0 ? $"{e.Artist} – {e.Title}" : e.Title).ToList();
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        if (missing.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = F(missingTitle, missing.Count), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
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
