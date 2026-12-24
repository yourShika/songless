using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

/// <summary>Change Match…: which song of a service one of the listener's files is. What was found is there at once; the services
/// are only searched when the listener asks here, also with Look Up Online off.</summary>
public sealed class OwnMatchSheet : FormSheet
{
    private readonly Track _song;
    private readonly Field _field;
    private readonly Control _search;
    private readonly List<Track> _found = [];
    private string _asked = "", _problem = "";
    private int _waiting, _ticket;
    private bool _looking;

    public OwnMatchSheet(Track song)
    {
        _song = song;
        _field = new Field(L.T("Find Songs")) { Text = SongMatching.Query(Own.Now(song)), Padding = new Avalonia.Thickness(42, 11, 40, 11), Height = 46 };
        TextInputOptions.SetReturnKeyType(_field, TextInputReturnKeyType.Search);
        TextInputOptions.SetAutoCapitalization(_field, false);
        var clear = Ui.IconButton("xmark.circle.fill", 19, () => { _field.Text = ""; _field.Focus(); }, Look.Secondary, 44, L.T("Clear")).At(HorizontalAlignment.Right);
        clear.IsVisible = _field.Text is { Length: > 0 };
        _field.TextChanged += (_, _) => clear.IsVisible = _field.Text is { Length: > 0 };
        _field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Search(); } };
        _search = Ui.Layers(_field, Ui.Icon("magnifyingglass", 18, Look.Secondary).At(HorizontalAlignment.Left).Pad(14, 0, 0, 0), clear).Pad(0, 0, 0, 10);
        this.While(() => Own.Changed += Changed, () => { Own.Changed -= Changed; _ticket++; });
    }

    private OwnSong? _shown;

    /// <summary>Only for this song: writing anew takes the keyboard away while somebody types.</summary>
    private void Changed()
    {
        if (!ReferenceEquals(_shown, Own.Library.Song(_song.Id))) Write();
    }

    private static OwnFiles Own => Model.Own;

    protected override string Title => L.T("Match");

    protected override void Fill(Stack into)
    {
        (_search.Parent as Panel)?.Children.Remove(_search);
        var now = Own.Now(_song);
        var song = _shown = Own.Library.Song(_song.Id);
        var link = Own.Links.Of(_song);
        Forms.Section(into, null, null, Ui.Row(12, new ArtworkView(now.Artwork) { CornerRadius = 8, HasBorder = true, Width = 56, Height = 56 },
            Ui.Column(2, Ui.Text(now.DisplayTitle, Style.Headline, lines: 2), now.ArtistLine.Length == 0 ? null : Ui.Text(now.ArtistLine, Style.Subheadline, Look.Secondary),
                now.Duration is > 0 and var length ? Ui.Text(Ui.Clock(length), Style.Footnote, Look.Secondary) : null).Grow()).Pad(16, 12, 16, 12));

        var rows = new List<Control?>();
        if (link?.Song is { } match)
        {
            rows.Add(Row(match, null, L.T(link.ByHand ? "Chosen by you" : "Found automatically")));
            // Only names guessed from the file's name are worse than a service's.
            if (song is { Names: not null }) rows.Add(Forms.Button(L.T("Use the Names from the File"), () => Own.Library.SetNames(song.Id, null), "arrow.uturn.backward"));
            else if (song is { IsGuessed: true } && link.ByHand)
                rows.Add(Forms.Button(L.T("Use Title and Artist from There"), () => Own.Library.SetNames(song.Id, new OwnNamesTaken(match.Title, [.. match.Artists.Select(a => a.Name)])), "checkmark"));
            rows.Add(Forms.Button(L.T("Remove Match"), () => { Own.Links.Choose(_song.Id, null); Write(); }, "minus.circle", Look.Red));
        }
        else rows.Add(_looking ? Ui.Row(10, new Spinner { Width = 18, Height = 18 }, Ui.Text(L.T("Looking on your services…"), Style.Body, Look.Secondary)).Pad(16, 14, 16, 14)
            : Forms.Words(link is { ByHand: true } ? $"{L.T("None")} · {L.T("Chosen by you")}" : L.T(song switch { null or { Looked: null, Maybe.Count: 0 } => "Not searched yet", { Maybe.Count: > 0 } => "None", _ => "Nothing found" }), Look.Secondary));
        if (link is null or { ByHand: true } && song is not null)
            rows.Add(Forms.Button(L.T("Match Automatically"), Automatic, "wand.and.stars", Own.LooksUp && !_looking ? null : Look.Tertiary, enabled: Own.LooksUp && !_looking && HasArtist(song)));
        Forms.Section(into, L.T("Match"), song is not null && link is null && !HasArtist(song) ? L.T("The file doesn't say who the artist is, so Songless doesn't look for a match by itself.")
            : !Model.Settings.OwnLookup ? L.T("Look Up Online is off, so Songless doesn't search by itself.") : null, [.. rows]);

        if (link?.Song is null && song?.Maybe.Select(m => m.Track).OfType<Track>().ToList() is { Count: > 0 } maybe)
            Forms.Section(into, L.T("Suggestions"), null, [.. maybe.Select(t => Row(t, () => Choose(t), null))]);

        into.Children.Add(_search);
        Forms.Section(into, null, null, Forms.Button(L.T("Search"), Search, "magnifyingglass"), Forms.Button(L.T("Paste Link"), Paste, "link"));
        if (_waiting > 0 && _found.Count == 0) into.Children.Add(new Spinner { Width = 24, Height = 24 }.Center().Pad(0, 0, 0, 20));
        if (_found.Count > 0) Forms.Section(into, L.T("Search Results"), null, [.. _found.Take(30).Select(t => Row(t, () => Choose(t), null))]);
        else if (_waiting == 0 && _asked.Length > 0) Forms.Section(into, null, null, Forms.Words(_problem.Length > 0 ? _problem : L.T("No songs found."), Look.Secondary));
    }

    private static bool HasArtist(OwnSong song) => song.ShownArtists.Any(a => a.Trim().Length > 0);

    private static Control Row(Track track, Action? tapped, string? note)
    {
        var row = Ui.Row(12, new ArtworkView(track.Artwork) { CornerRadius = 6, Width = 46, Height = 46 },
            Ui.Column(2, Ui.Text(track.DisplayTitle, lines: 2), Ui.Row(5, Parts.ServiceTag(track.Provider), track.ArtistLine.Length == 0 ? null : Ui.Text(track.ArtistLine, Style.Subheadline, Look.Secondary)),
                note is null ? null : Ui.Text(note, Style.Footnote, Look.Secondary)).Grow(),
            track.Duration is > 0 and var length ? Ui.Text(Ui.Clock(length), Style.Subheadline, Look.Secondary) : null).Pad(16, 8, 16, 8);
        return tapped is null ? row : new RowPress { MinHeight = 62, OnTap = tapped, Child = row }.Named($"{track.DisplayTitle}, {track.ArtistLine}, {track.Provider.DisplayName()}");
    }

    private void Choose(Track track)
    {
        Haptics.Selection();
        Own.Links.Choose(_song.Id, track);
        (_asked, _problem) = ("", "");
        _found.Clear();
        _ticket++;
        _waiting = 0;
        Write();
        ScrollBy(-100_000);
    }

    private async void Automatic()
    {
        Own.Links.Forget(_song.Id);
        _looking = true;
        Write();
        try { await Own.LookAsync(_song); }
        catch (Exception e) { Model.Report(e); }
        _looking = false;
        Write();
    }

    /// <summary>Every service at once; each one's songs show as they come.</summary>
    private void Search()
    {
        var words = _field.Text?.Trim() ?? "";
        if (words.Length == 0) return;
        Avalonia.Controls.TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        (_asked, _problem) = (words, "");
        _found.Clear();
        var ticket = ++_ticket;
        var services = Model.BrowseProviders(ProviderCapabilities.Search).Select(p => p.Id).ToList();
        _waiting = services.Count;
        Write();
        foreach (var service in services) Ask(service, words, ticket);
    }

    /// <summary>For screenshots.</summary>
    public void Search(string words) { _field.Text = words; Search(); }

    private async void Ask(ProviderId service, string words, int ticket)
    {
        try
        {
            var found = await Own.SearchAsync(service, words, waits: false, CancellationToken.None, byHand: true);
            if (ticket != _ticket) return;
            // The likely ones of all services first, the rest in each service's order.
            var song = Own.Now(_song);
            var all = _found.Concat(found.Where(t => t.IsPlayable).Take(12)).DistinctBy(t => t.Id).OrderByDescending(t => SongMatching.ScoreByName(t, song).Value).ToList();
            _found.Clear();
            _found.AddRange(all);
        }
        catch (Exception e)
        {
            if (ticket != _ticket) return;
            _problem = AppModel.Describe(e);
        }
        _waiting--;
        Write();
    }

    private async void Paste()
    {
        try
        {
            if (Avalonia.Controls.TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || await clipboard.TryGetTextAsync() is not { Length: > 0 } pasted) return;
            if (await Model.TrackOfLinkAsync(pasted) is { } track) Choose(track);
            else Model.Show(L.T("This link doesn't lead to music Songless can open."), "link");
        }
        catch (Exception e) { Model.Report(e); }
    }
}
