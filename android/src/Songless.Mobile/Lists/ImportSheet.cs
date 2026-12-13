using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>Import Playlist: a file (<c>.songless</c>, M3U8, CSV), or songs from text. Songs without a service are then
/// looked up and checked like a converted playlist's (PlaylistImportSheet.swift; pictures are not read here: Android has no
/// text recognition of its own).</summary>
public sealed class ImportSheet : FormSheet, IStays
{
    private readonly DispatcherTimer _pause = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly TextArea _text;
    private readonly Stack _below = new();
    private Field? _nameField;
    private SongListText.Found _found = new(null, []);
    /// <summary>The songs of a file, shown instead of the text field.</summary>
    private SongList? _list;
    private string _name = "", _problem = "";
    private bool _titleFirst, _reading;
    private int _ticket;
    private ProviderId _service;

    /// <param name="opened">An M3U8 or CSV file opened with Songless: only the service is asked for.</param>
    public ImportSheet(SongList? opened = null)
    {
        _text = new TextArea(L.T("One song per line, such as Artist - Title")) { MinHeight = 150, MaxHeight = 260 };
        Avalonia.Input.TextInput.TextInputOptions.SetAutoCapitalization(_text, false);
        _text.Named(L.T("Songs, one per line"));
        _text.TextChanged += (_, _) => { _pause.Stop(); _pause.Start(); };
        _pause.Tick += (_, _) => { _pause.Stop(); Read(); };
        _service = Services.FirstOrDefault();
        if (opened is not null) Take(opened);
        this.While(() => { }, _pause.Stop);
    }

    public bool Stays => !string.IsNullOrEmpty(_text.Text);

    protected override string Title => L.T("Import Playlist");
    protected override string DoneText => L.T("Find Songs");

    private static IReadOnlyList<ProviderId> Services => [.. Model.BrowseProviders(ProviderCapabilities.Search).Select(p => p.Id)];
    private IReadOnlyList<PlaylistFileEntry> Songs => _list?.Entries ?? _found.Songs;

    /// <summary>For screenshots.</summary>
    public void Type(string text) { _text.Text = text; _pause.Stop(); Read(); }

    protected override void Fill(Stack into)
    {
        CanDone = Songs.Count > 0 && Services.Count > 0;
        if (_list is null)
            Forms.Section(into, L.T("From a File"), L.T("A Songless playlist (.songless), M3U8 or CSV."),
                Ui.Layers(Forms.Button(L.T("Choose File…"), Choose, "doc", enabled: !_reading), _reading ? new Spinner { Width = 20, Height = 20 }.At(Avalonia.Layout.HorizontalAlignment.Right, Avalonia.Layout.VerticalAlignment.Center).Pad(0, 0, 16, 0) : null));
        if (_problem.Length > 0)
            Forms.Section(into, null, null, Ui.Row(12, Ui.Icon("exclamationmark.triangle.fill", 20, Design.Look.Solid(Design.Look.Tint("orange"))), Ui.Text(_problem, lines: 5).Grow()).Pad(16, 12, 16, 12));
        if (_list is null)
        {
            (_text.Parent as Panel)?.Children.Remove(_text);
            Forms.Section(into, L.T("From Text"), L.T("Lists from messages and notes."), new Panel { Children = { _text } },
                Ui.Row(12, Ui.Text(L.T("Copied text"), lines: 2).Grow(), Parts.TextButton(L.T("Paste"), Paste)).Pad(16, 6, 16, 6).Frame(height: 52),
                Forms.Switch(L.T("The title comes first"), _titleFirst, on => { _titleFirst = on; Read(); }));
        }
        (_below.Parent as Panel)?.Children.Remove(_below);
        into.Children.Add(_below);
        Below();
    }

    /// <summary>What follows from the songs. Written by itself, so the field above keeps its caret and the keyboard.</summary>
    private void Below()
    {
        _below.Children.Clear();
        CanDone = Songs.Count > 0 && Services.Count > 0;
        if (Songs.Count == 0) return;
        _nameField = Forms.Line(_found.Name ?? L.T("New Playlist"), _name, text => _name = text, isName: true);
        Forms.Section(_below, L.T("Playlist Name"), L.T("You check the songs Songless isn't sure about before anything is created."), _nameField,
            Forms.Picker(L.T("Find Songs On"), [.. Services.Select(s => (s, s.DisplayName()))], _service, s => _service = s));
        const int shown = 200;
        Control Row(int i)
        {
            if (i == shown) return Ui.Layers(Ui.Text(L.F("and %lld more", Songs.Count - shown), Style.Body, Design.Look.Secondary).Center()).Frame(height: 56);
            var song = Songs[i];
            return Ui.Layers(Ui.Column(2, Ui.Text(song.Title.Length == 0 ? song.Link : song.Title), song.Artist.Length == 0 ? null : Ui.Text(song.Artist, Style.Footnote, Design.Look.Secondary))
                .At(Avalonia.Layout.HorizontalAlignment.Stretch, Avalonia.Layout.VerticalAlignment.Center).Pad(16, 0, 16, 0)).Frame(height: 56);
        }
        _below.Children.Add(Ui.Text(Songs.Count == 1 ? L.T("1 song") : L.F("%lld songs", Songs.Count), Style.Headline, Design.Look.Secondary).Pad(16, 0, 16, 8));
        Forms.Card(_below, new Lazy(Math.Min(Songs.Count, shown + 1), Row) { Extent = 56 });
    }

    // MARK: Reading

    private async void Read()
    {
        var (ticket, text, titleFirst) = (++_ticket, _text.Text ?? "", _titleFirst);
        var found = text.Length < 4000 ? SongListText.Parse(text, titleFirst) : await Task.Run(() => SongListText.Parse(text, titleFirst));
        if (ticket != _ticket) return;
        _found = found;
        Below();
    }

    private async void Paste()
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || await clipboard.TryGetTextAsync() is not { Length: > 0 } pasted) return;
            _text.Text = string.IsNullOrEmpty(_text.Text) ? pasted : _text.Text + "\n" + pasted;
        }
        catch (Exception e) { Model.Report(e); }
    }

    private async void Choose()
    {
        try
        {
            // Android knows neither .songless nor every phone M3U8, so all files can be picked.
            if ((await Platform.Current.PickFileAsync(false, "*/*")) is not [var path, ..]) return;
            (_problem, _reading) = ("", true);
            Write();
            var found = await PlaylistTransfer.ReadAsync(path);
            Platform.Current.ForgetPicked();
            if (found.Playlist is { } playlist)
            {
                Close();
                Model.ShowSheet(new SongFileSheet(playlist));
                return;
            }
            if (found.List is { } list) Take(list);
            _problem = found.Problem;
        }
        catch (Exception e) { _problem = AppModel.Describe(e); }
        finally { _reading = false; }
        Write();
    }

    private void Take(SongList list)
    {
        (_list, _name) = (list, list.Name);
        // Looked up where its links lead.
        if (list.Entries.Select(e => e.LinkedService).OfType<ProviderId>().GroupBy(s => s).MaxBy(g => g.Count())?.Key is { } linked && Services.Contains(linked)) _service = linked;
    }

    // MARK: Going on

    protected override void Done()
    {
        if (Songs.Count == 0) return;
        var name = _name.Trim() is { Length: > 0 } own ? own : _found.Name ?? "";
        Close();
        Model.Convert(new SongList(name, Songs).Source, _service);
    }
}
