using Avalonia.Controls;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>What is in a <c>.songless</c> file before it is added: cover, name, songs, and whether it brings Flow along. One
/// that is already here is kept beside the new one, or replaced when asked to (SongFileSheet.swift).</summary>
public sealed class SongFileSheet : FormSheet
{
    private readonly SharedPlaylist _file;
    /// <summary>Drawn anew from the file's picture: only its pixels are kept and go on to other devices.</summary>
    private Task<byte[]?>? _drawing;
    private byte[]? _cover;
    private bool _takesFlow = true;

    public SongFileSheet(SharedPlaylist file)
    {
        _file = file;
        this.While(() => { if (_drawing is null) Draw(); }, () => { });
    }

    protected override string Title => L.T("Songless Playlist");
    protected override string DoneText => "";
    protected override double BottomRoom => Here is null ? 110 : 160;

    private Mix? Here => Model.Mixes.Get(_file.Id);
    private bool HasFlow => Model.SharedFlow is not null && (_file.Flow || _file.Transitions.Count > 0);

    private async void Draw()
    {
        _drawing = Task.Run(() =>
        {
            try { return _file.Cover is { } picture ? MixDetailsSheet.SquareJpeg(picture) : null; }
            catch (Exception e) { Log.Error("a file's cover", e); return null; }
        });
        _cover = await _drawing;
        if (_cover is not null) Write();
    }

    protected override void Fill(Stack into)
    {
        var mix = new Mix { Id = _file.Id, Title = _file.Title, About = _file.About, Cover = _cover, Tracks = _file.Tracks, Created = default, Updated = default };
        var words = Ui.Column(4, Ui.Text(_file.Title, Style.Title3, lines: 3), Ui.Text(Pages.MixPage.SummaryOf(mix), Style.Subheadline, Look.Secondary, lines: 2),
            HasFlow ? Ui.Text(FlowLine, Style.Footnote, Look.Secondary, lines: 2) : null);
        Forms.Section(into, null, null, Ui.Row(14, Pages.MixPage.Cover(mix, 10).Frame(96, 96), words.Grow()).Pad(16, 14, 16, 14),
            _file.About is { Length: > 0 } about ? Ui.Text(about, Style.Subheadline, lines: 6).Pad(16, 12, 16, 12) : null);
        if (Here is { } here)
            Forms.Section(into, null, null, Ui.Row(12, Ui.Icon("info.circle.fill", 20, Look.Accent), Ui.Text(L.F("You already have this playlist, as “%@”. Replace it, or keep both?", here.Title), lines: 5).Grow()).Pad(16, 12, 16, 12));
        if (HasFlow) Forms.Section(into, null, null, Forms.Switch(L.T("Take over Flow and its transitions"), _takesFlow, on => _takesFlow = on));
        into.Children.Add(Ui.Text(L.T("Songs"), Style.Headline, Look.Secondary).Pad(16, 0, 16, 8));
        Forms.Card(into, new Lazy(_file.Tracks.Count, i => Forms.Song(_file.Tracks[i])) { Extent = Forms.SongHeight });
        if (_file.Skipped > 0)
            into.Children.Add(Ui.Text(_file.Skipped == 1 ? L.T("1 song in the file can't be used and is left out.") : L.F("%lld songs in the file can't be used and are left out.", _file.Skipped),
                Style.Footnote, Look.Secondary, lines: 3).Pad(16, 8, 16, 0));
        Float(Buttons());
    }

    private string FlowLine => string.Join(" · ", new[]
    {
        _file.Flow ? L.T("Plays with Flow") : null,
        _file.Transitions.Count switch { 0 => null, 1 => L.T("1 transition of its own"), var n => L.F("%lld transitions of its own", n) },
    }.OfType<string>());

    private Control Buttons()
    {
        var isHere = Here is not null;
        var (bar, _, _, note) = Forms.BigButton(L.T(isHere ? "Keep Both" : "Add Playlist"), () => Add(replace: false));
        if (note.Parent is Panel column)
        {
            column.Children.Remove(note);
            if (isHere) column.Children.Add(Parts.TextButton(L.T("Replace"), () => Add(replace: true)).Named(L.T("Replace")).Center().Pad(0, 6, 0, 2));
        }
        return bar;
    }

    private async void Add(bool replace)
    {
        // Tapped before the picture was drawn: it comes along.
        var cover = _drawing is { } drawing ? await drawing : null;
        Close();
        Model.Open(new Pages.MixPage(Model.AddShared(_file, cover, HasFlow && _takesFlow, replace).Id));
    }
}
