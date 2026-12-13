using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    /// <summary>The sheet shows one page of its own instead of all settings.</summary>
    private bool _alone;

    /// <summary>Stats › Import Listening History.</summary>
    public static SettingsSheet ForHistoryImport()
    {
        var sheet = new SettingsSheet { _alone = true };
        var import = new HistoryImport(sheet);
        sheet._pages[0] = (L.T("Import Listening History"), import.Fill);
        sheet.While(() => Model.PlayImports.Changed += import.Again, () => { Model.PlayImports.Changed -= import.Again; import.Stop(); });
        sheet.Write();
        import.Count();
        return sheet;
    }

    /// <summary>The plays Spotify and YouTube Music counted before Songless did. Files first, then what is in them, and only
    /// then they count; every import can be taken out again here (HistoryImportSheet.swift).</summary>
    private sealed class HistoryImport(SettingsSheet sheet)
    {
        private CancellationTokenSource? _reading;
        private string? _problem;
        private IReadOnlyList<ImportedHistory> _all = [];
        private IReadOnlyDictionary<Guid, int> _added = new Dictionary<Guid, int>();
        private readonly ImportMeter _bar = new() { Height = 6 };

        private static string Services(ImportedHistory history) => string.Join(", ", history.Services.Select(s => s.DisplayName()));

        /// <summary>"Mar 4, 2015 – Dec 1, 2025"</summary>
        private static string Span(ImportedHistory history)
        {
            if (history.First is not { } first || history.Last is not { } last) return "";
            string a = DayNames.Dated(first.LocalDateTime), b = DayNames.Dated(last.LocalDateTime);
            return a == b ? a : $"{a} – {b}";
        }

        public void Again() => Dispatcher.UIThread.Post(Count);

        /// <summary>What was imported, and how many plays each adds.</summary>
        public async void Count()
        {
            if (Model.PlayImports.IsEmpty) _all = [];
            else (_added, _all) = ((await Model.PlayImports.JoinedAsync()).Added, await Model.PlayImports.AllAsync());
            if (sheet._pages.Count == 1) sheet.Write();
        }

        public void Stop()
        {
            _reading?.Cancel();
            _reading = null;
        }

        public void Fill(Stack into)
        {
            (_bar.Parent as Stack)?.Children.Remove(_bar);
            Section(into, null, L.T("The .zip as you got it, or the .json and .html files in it. They are read on this phone."),
                new RowPress { OnTap = Choose, Height = 54, IsEnabled = _reading is null, Child = Ui.Row(12, Ui.Icon("doc.badge.plus", 21, Look.Accent), Ui.Text(L.T("Choose Files…"), Style.Body, Look.Accent).Grow()).PadX(16) },
                _reading is null ? null : Ui.Row(12, _bar.Grow(), Parts.TextButton(L.T("Cancel"), () => { Stop(); sheet.Write(); })).Pad(16, 14, 16, 14).Named(L.T("Reading the files…")),
                _problem is null ? null : Ui.Row(12, Ui.Icon("exclamationmark.triangle.fill", 20, Look.Solid(Look.Tint("orange"))), Ui.Text(_problem, lines: 4).Grow()).Pad(16, 14, 16, 14));
            if (_all.Count > 0)
                Section(into, L.T("Imported"), L.T("Imported plays stay on this phone; they aren't sent to your Songless Hub. To count them on another device too, import the same files there."), [.. _all.Select(Row)]);
            into.Children.Add(Ui.Text(L.T("How to Get Your Data"), Style.Headline, Look.Secondary).Pad(16, 0, 16, 8));
            HowTo(into, ProviderId.Spotify, L.T("On Spotify's privacy page, ask for your extended streaming history: every play since your first day, usually within a few weeks. The account data comes in a few days and holds the last year."),
                L.T("Open Spotify's Privacy Page"), "https://www.spotify.com/account/privacy/");
            HowTo(into, ProviderId.YouTubeMusic, L.T("In Google Takeout, pick only YouTube and YouTube Music, in it only the history, and JSON as its format. Google doesn't say how long a song played: Songless counts up to 3 minutes, and leaves out what you skipped within 30 seconds."),
                L.T("Open Google Takeout"), "https://takeout.google.com/");
        }

        private static void HowTo(Stack into, ProviderId service, string text, string link, string address) => Section(into, null, null,
            Ui.Column(4, Ui.Text(service.DisplayName(), weight: FontWeight.SemiBold), Ui.Text(text, Style.Subheadline, Look.Secondary, lines: 12)).Pad(16, 14, 16, 14),
            Link(link, () => Platform.Current.OpenLink(new Uri(address))));

        private Control Row(ImportedHistory history) => Ui.Row(8, Ui.Column(3, Ui.Text(Services(history), weight: FontWeight.SemiBold), Ui.Text(Span(history), Style.Subheadline, Look.Secondary),
                Ui.Text(L.F("%lld plays", _added.GetValueOrDefault(history.Id, history.Plays.Count)), Style.Subheadline, Look.Secondary), Ui.Text(history.Name, Style.Footnote, Look.Secondary)).Grow(),
            Ui.IconButton("trash", 20, () => Ask.Show(L.T("Remove this import?"), L.T("Its plays leave Stats and Recap. What Songless counted itself stays."),
                (L.T("Remove"), true, () => _ = Model.PlayImports.RemoveAsync(history.Id)), (L.T("Cancel"), false, null)), Look.Red, name: L.T("Remove Import"))).Pad(16, 12, 8, 12);

        private async void Choose()
        {
            try { await ReadAsync(await Platform.Current.PickFileAsync(several: true, "application/zip", "application/json", "text/html")); }
            catch (Exception e)
            {
                Log.Info($"history import: {e.GetType().Name}");
                _reading = null;
                _problem = L.T("These files can't be read.");
                sheet.Write();
            }
            finally { await Task.Run(Platform.Current.ForgetPicked); }
        }

        public async Task ReadAsync(IReadOnlyList<string> paths)
        {
            if (paths.Count == 0 || _reading is not null) return;
            var reading = _reading = new CancellationTokenSource();
            _problem = null;
            _bar.Set(0);
            sheet.Write();
            var progress = new Progress<double>(_bar.Set);
            try
            {
                (DateTimeOffset, DateTimeOffset)[] hidden = [.. Model.Private.Windows];
                var (read, history) = await Task.Run(() =>
                {
                    var found = ListeningFiles.Read(paths, progress, reading.Token, hidden);
                    return (found, found.Import.History(found.Name));
                });
                var fresh = history is null ? 0 : await Model.PlayImports.CountNewAsync(history);
                if (reading.IsCancellationRequested) return;
                _reading = null;
                if (history is null)
                {
                    _problem = read.Import.Files > 0 ? L.T("There are no plays in it that Songless can count.")
                        : read.Unread.Count > 0 ? L.F("Couldn't read %@.", read.Unread[0]) : L.T("That isn't a listening history from Spotify or YouTube Music.");
                    sheet.Write();
                    return;
                }
                Log.Info($"history import: {read.Import.Files} files, {history.Plays.Count} plays, {fresh} new");
                sheet.Open(L.T("Check First"), into => Preview(into, history, read, fresh));
            }
            catch (OperationCanceledException) { }
        }

        /// <summary>The numbers of what was read, with the button that counts it.</summary>
        private void Preview(Stack into, ImportedHistory history, ListeningFiles.Reading read, int fresh)
        {
            static Control Number(string title, long value) => Ui.Row(12, Ui.Text(title).Grow(), Ui.Text(value.ToString("N0", L.Culture), Style.Body, Look.Secondary)).Frame(height: 50).PadX(16);
            static Control? Some(string title, long value) => value > 0 ? Number(title, value) : null;
            static Control Name(string name) => Ui.Text(name, Style.Subheadline).Pad(16, 12, 16, 12);
            Section(into, null, null, Ui.Column(4, Ui.Text(Services(history), Style.Title3, weight: FontWeight.Bold), Ui.Text(Span(history), Style.Subheadline, Look.Secondary)).Pad(16, 14, 16, 14),
                Number(L.T("Plays"), history.Plays.Count), Number(L.T("Songs"), history.Songs.Count), Number(L.T("Artists"), history.Artists), Number(L.T("Hours"), history.Minutes / 60));
            Section(into, null, L.T("A play Songless counted itself, or one from another import, counts once."),
                Number(L.T("New in Your Stats"), fresh), Some(L.T("Counted Already"), history.Plays.Count - fresh));
            into.Children.Add(new Press
            {
                Height = 50, Shrink = 0.97, IsEnabled = fresh > 0, OnTap = () => Add(history, fresh),
                Child = Ui.Rounded(Ui.Text(fresh > 0 ? L.T("Add to Stats") : L.T("Nothing New to Add"), Style.Headline, Look.OnAccent).Center(), Look.Accent, 25),
            }.Pad(0, 0, 0, 28));
            var import = read.Import;
            if (read.Short + import.NotSongs + import.Hidden + import.Unreadable > 0)
                Section(into, L.T("Left Out"), null, Some(L.T("Under 30 Seconds"), read.Short), Some(L.T("Podcasts and Videos"), import.NotSongs),
                    Some(L.T("From Private Sessions"), import.Hidden), Some(L.T("Not Readable"), import.Unreadable));
            if (read.Unread.Count > 0) Section(into, L.T("Not Readable"), null, [.. read.Unread.Take(20).Select(Name)]);
            if (read.Failed.Count > 0) Section(into, L.T("Files without a Listening History"), null, [.. read.Failed.Take(20).Select(Name)]);
        }

        private async void Add(ImportedHistory history, int fresh)
        {
            sheet.GoBack();
            await Model.PlayImports.AddAsync(history with { Added = DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
            Model.Show(L.F("%lld plays added to Stats", fresh), "chart.bar.fill");
        }
    }

    /// <summary>How far something has come.</summary>
    private sealed class ImportMeter : Control
    {
        private double _part;

        public void Set(double part)
        {
            _part = Math.Clamp(part, 0, 1);
            InvalidateVisual();
        }

        public ImportMeter() => VerticalAlignment = VerticalAlignment.Center;

        public override void Render(DrawingContext context)
        {
            context.DrawRectangle(Look.Fill, null, new RoundedRect(new Rect(Bounds.Size), 3));
            if (_part > 0) context.DrawRectangle(Look.Accent, null, new RoundedRect(new Rect(0, 0, Math.Max(6, Bounds.Width * _part), Bounds.Height), 3));
        }
    }
}
