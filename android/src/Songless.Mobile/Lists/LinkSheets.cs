using Avalonia.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>Links a service's playlist with a new Songless playlist or with one there is.</summary>
public sealed class LinkSheet(Playlist playlist) : FormSheet
{
    private Guid? _into;
    private LinkRemoval _removal = LinkRemoval.Ask;
    private bool _daily, _working, _gone;
    private string? _problem;

    protected override string Title => L.T("Keep Linked");
    protected override string DoneText => L.T("Link");

    protected override void Fill(Stack into)
    {
        var mixes = Model.Mixes.Sorted.Where(m => !Model.Smart.IsSmart(m.Id) && !Model.Links.IsLinked(m.Id));
        Forms.Section(into, null, L.F("New songs in “%@” on %@ come into a Songless playlist. Your own additions stay, and nothing is changed there.", playlist.Title, playlist.Provider.DisplayName()),
            Forms.Picker<Guid?>(L.T("Songless Playlist"), [(null, L.F("New: “%@”", playlist.Title)), .. mixes.Select(m => ((Guid?)m.Id, m.Title))], _into, id => _into = id));
        Options(into, _removal, _daily, r => { _removal = r; Write(); }, d => _daily = d);
        if (_working) into.Children.Add(Ui.Row(10, new Spinner { Width = 18, Height = 18 }, Ui.Text(L.T("Loading the songs…"), Style.Body, Design.Look.Secondary)).Center());
        if (_problem is not null) Forms.Section(into, null, null, Forms.Words(_problem, Design.Look.Red));
    }

    /// <summary>What both sheets ask.</summary>
    internal static void Options(Stack into, LinkRemoval removal, bool daily, Action<LinkRemoval> removes, Action<bool> looks)
    {
        Control Choice(LinkRemoval what, string text) => new RowPress
        {
            MinHeight = 52, OnTap = () => { Haptics.Selection(); removes(what); },
            Child = Ui.Row(12, Ui.Text(L.T(text), lines: 2).Grow(), what == removal ? Ui.Icon("checkmark", 18, Design.Look.Accent) : null).Pad(16, 8, 16, 8),
        }.Named(L.T(text));
        Forms.Section(into, L.T("When a song is removed there"), null, Choice(LinkRemoval.Ask, "Show it and ask me"), Choice(LinkRemoval.Keep, "Keep it here"), Choice(LinkRemoval.Remove, "Remove it here too"));
        Forms.Section(into, null, L.T("Songless looks when you open the playlist. With this on it also looks by itself, at most once a day, while the app is open."),
            Forms.Switch(L.T("Also Check Once a Day"), daily, looks));
    }

    protected override async void Done()
    {
        if (_working) return;
        (_working, _problem) = (true, null);
        CanDone = false;
        Write();
        try
        {
            if (await Model.Links.CreateAsync(playlist, _into, _removal, _daily) is not { } mix) _problem = L.T("There is no room for more linked playlists.");
            else if (!_gone)
            {
                Model.Open(new Pages.MixPage(mix.Id));
                Model.Show(L.F("“%@” is linked now", mix.Title), "link");
                return;
            }
        }
        catch (Exception e) { _problem = L.F("Couldn't link “%@”. %@", playlist.Title, AppModel.Describe(e)); }
        _working = false;
        CanDone = true;
        Write();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _gone = true;
    }
}

/// <summary>Keep Linked… of a playlist that is: the same choices, and the end of the link.</summary>
public sealed class LinkOptionsSheet : FormSheet
{
    private readonly Guid _id;
    private LinkRemoval _removal;
    private bool _daily;

    public LinkOptionsSheet(Guid id)
    {
        _id = id;
        if (Model.Links.Get(id) is { } link) (_removal, _daily) = (link.Removal, link.Daily == true);
    }

    protected override string Title => L.T("Keep Linked");
    protected override string DoneText => L.T("Save");

    protected override void Fill(Stack into)
    {
        LinkSheet.Options(into, _removal, _daily, r => { _removal = r; Write(); }, d => _daily = d);
        Forms.Section(into, null, null, Forms.Button(L.T("End the Link"), () => { Close(); Model.Unlink(_id); }, color: Design.Look.Red));
    }

    protected override void Done()
    {
        var (removed, undo) = Model.Links.SetOptions(_id, _removal, _daily);
        Close();
        if (removed > 0 && Model.Mixes.Get(_id) is { } mix) Model.Show(L.F("Removed from %@", mix.Title), "minus.circle", undo);
    }
}

/// <summary>The songs that are no longer in the service's playlist: the checked ones go, the others stay for good.</summary>
public sealed class GoneSheet(Guid id) : FormSheet
{
    private readonly HashSet<string> _kept = [];
    private Control? _remove;

    private PlaylistLink? Link => Model.Links.Get(id);

    protected override string Title => L.F("No Longer on %@", Link is { } link ? PlaylistLinks.ServiceName(link) : "");
    protected override string DoneText => "";

    protected override void Fill(Stack into)
    {
        var gone = (Link?.Gone ?? []).ToHashSet(StringComparer.Ordinal);
        var songs = Model.Mixes.Get(id)?.Tracks.Where(t => gone.Contains(t.Id)).ToList() ?? [];
        Forms.Section(into, null, L.F("These songs were taken out of “%@”. The ones you leave unchecked stay here.", Link?.Source.Title ?? ""),
            new Views.Lazy(songs.Count, i => Forms.CheckedSong(songs[i], !_kept.Contains(songs[i].Id), on =>
            {
                if (on) _kept.Remove(songs[i].Id);
                else _kept.Add(songs[i].Id);
                _remove!.IsEnabled = songs.Any(s => !_kept.Contains(s.Id));
            })) { Extent = Forms.SongHeight });
        _remove = Forms.Button(L.T("Remove Selected"), () => Settle([.. songs.Where(s => !_kept.Contains(s.Id)).Select(s => s.Id)]), color: Design.Look.Red, enabled: songs.Any(s => !_kept.Contains(s.Id)));
        Forms.Section(into, null, null, _remove, Forms.Button(L.T("Keep All"), () => Settle([])));
    }

    private void Settle(IReadOnlyList<string> songs)
    {
        var mix = Model.Mixes.Get(id);
        var undo = Model.Links.Settle(id, songs);
        Close();
        if (mix is not null && songs.Count > 0) Model.Show(L.F("Removed from %@", mix.Title), "minus.circle", undo);
    }
}
