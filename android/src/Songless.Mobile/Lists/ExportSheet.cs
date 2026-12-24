using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Kind = Songless.Mobile.Lists.PlaylistTransfer.Kind;

namespace Songless.Mobile.Lists;

/// <summary>Export Playlist File…: the playlist as a <c>.songless</c> file for somebody else's Songless, as M3U8 or as CSV,
/// each handed to the share sheet (PlaylistExportSheet.swift).</summary>
public sealed class ExportSheet : FormSheet
{
    private readonly ConvertSource _source;
    private IReadOnlyDictionary<Kind, string>? _files;
    private string _title = "", _detail = "", _problem = "", _missing = "";
    private bool _started;

    public ExportSheet(ConvertSource source)
    {
        _source = source;
        this.While(() => { if (!_started) Prepare(); }, () => { });
    }

    protected override string Title => L.T("Export Playlist");
    protected override string DoneText => L.T("Done");

    protected override void Fill(Stack into)
    {
        if (_problem.Length > 0) { into.Children.Add(Parts.Unavailable(L.T("Can't Export"), "exclamationmark.triangle.fill", _problem, Look.Tint("orange"))); return; }
        if (_files is null) { ConvertSheet.Waiting(into, L.T("Loading the songs…")); return; }
        Forms.Section(into, null, null, Ui.Column(4, Ui.Text(_title, Style.Headline, lines: 2), Ui.Text(_detail, Style.Subheadline, Look.Secondary, lines: 4)).Pad(16, 12, 16, 12));
        Control File(Kind kind, string name, string note, string symbol, Color color) => new RowPress
        {
            MinHeight = 62, OnTap = () => Platform.Current.ShareFile(_files[kind], Path.GetFileName(_files[kind]), PlaylistTransfer.TypeOf(kind)),
            Child = Ui.Row(12, Parts.ColorTile(symbol, color, 34), Ui.Column(2, Ui.Text(L.T(name)), Ui.Text(L.T(note), Style.Footnote, Look.Secondary, lines: 3)).Grow(), Ui.Icon("square.and.arrow.up", 20, Look.Accent)).Pad(16, 10, 16, 10),
        }.Named(L.T(name));
        // What stays behind is said where the files are handed on.
        Forms.Section(into, null, L.T("The files hold names and links, no music.") + _missing,
            File(Kind.Songless, "Songless Playlist", "For somebody else's Songless: with cover, description and transitions.", "music.note.list", Look.Accent.Color),
            File(Kind.M3U8, "M3U8 Playlist", "For other players: names and links.", "list.bullet", Look.Tint("indigo")),
            File(Kind.Csv, "CSV Spreadsheet", "For Excel, Numbers and other services.", "tablecells", Look.Tint("green")));
    }

    private async void Prepare()
    {
        _started = true;
        try
        {
            var (mix, note) = _source.Mix is { } id ? (Model.Mixes.Get(id), null) : await LoadedAsync();
            if (mix is null) _problem = L.T("Couldn't load the songs.");
            else if (mix.Tracks.Count == 0) _problem = L.T("This playlist has no songs.");
            else
            {
                var flow = Model.SharedFlow ?? new FlowSettings();
                // A file of the listener's goes out as its match: nobody else has the file.
                var matches = mix.Tracks.Where(t => t.IsOwn).DistinctBy(t => t.Id).ToDictionary(t => t.Id, Model.Own.MatchOf);
                Track? MatchOf(Track track) => matches.GetValueOrDefault(track.Id);
                _files = await Task.Run(() => PlaylistTransfer.Write(Platform.Current.ShareDirectory, mix, flow, DateTimeOffset.UtcNow, MatchOf));
                var shared = matches.Count == 0 ? null : SharedPlaylist.Of(mix, flow, matchOf: MatchOf);
                if (shared is { NotIncluded: > 0 }) _missing += "\n" + L.F("%lld of your files aren't included", shared.NotIncluded);
                if (shared is { TransitionsLeftOut: true }) _missing += "\n" + L.T("Transitions with your files aren't included.");
                _title = mix.Title;
                _detail = string.Join('\n', new[] { Pages.MixPage.SummaryOf(mix), note }.OfType<string>());
            }
        }
        catch (Exception e)
        {
            Log.Error("export", e);
            _problem = AppModel.Describe(e);
        }
        Write();
    }

    /// <summary>A service's playlist or album goes out as a Songless playlist of its own.</summary>
    private async Task<(Mix? Mix, string? Note)> LoadedAsync()
    {
        if (_source.Item is not { } item || await Model.AllTracksAsync(item) is not { } list) return (null, null);
        var now = DateTimeOffset.UtcNow;
        return (new Mix { Id = Guid.NewGuid(), Title = item.Title, Tracks = [.. list.Tracks], Created = now, Updated = now }, list.IsPartial ? list.Note : null);
    }
}
