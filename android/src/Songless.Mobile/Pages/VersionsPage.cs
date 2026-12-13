using Avalonia.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Pages;

public sealed partial class MixPage
{
    public Guid Id => id;
}

/// <summary>Other Versions: a song's remixes, live and acoustic takes, sped up and slowed ones, instrumentals and covers from
/// every service, in groups. One search per service when the page opens, another one per service for each kind picked under
/// Look for More. Opened from a song in a Songless playlist, a version can take its place there (VersionsPage.swift).</summary>
public sealed class VersionsPage(Track song, Guid? mix = null) : Page
{
    private readonly Dictionary<ProviderId, List<Track>> _hits = [];
    private readonly HashSet<ProviderId> _failed = [];
    private readonly Stack _state = new(), _groups = new();
    private int _waiting;
    private bool _asked;

    protected override string Title => L.T("Other Versions");
    // As a page with a small title on the iPhone: it is there from the start.
    protected override double TitleAfter => -40;

    /// <summary>The Songless playlist in which a version can take the song's place.</summary>
    public (Guid Id, string Title)? Replaces => mix is { } id && Model.Mixes.Get(id) is { } found ? (id, found.Title) : null;

    public void Replace(Track version) { if (mix is { } id) Model.ReplaceInMix(song, version, id); }

    protected override IEnumerable<Control> Actions()
    {
        yield return Glassy.Item("plus.magnifyingglass", from => Menus.Show(from, [.. Enum.GetValues<SongVersions.Group>()
            .Where(g => SongVersions.SearchWord(g).Length > 0).Select(g => new MenuLine(Name(g), null, () => Search(g)))]), L.T("Look for More"));
    }

    protected override void Build()
    {
        foreach (var part in new[] { _state, _groups }) (part.Parent as Panel)?.Children.Remove(part);
        var words = Ui.Column(3, Ui.Text(song.DisplayTitle, Style.Headline, lines: 2), song.Artists.Count == 0 ? null : Ui.Text(song.ArtistLine, Style.Subheadline, Look.Secondary));
        words.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Body.Children.Add(Ui.Row(14, new ArtworkView(song.Artwork) { CornerRadius = 8, HasBorder = true, Width = 64, Height = 64 }, words.Grow()).Pad(Ui.Gutter, 4, Ui.Gutter, 12));
        Body.Children.Add(_state);
        Body.Children.Add(_groups);
        Write();
        if (_asked) return;
        _asked = true;
        Search(null);
    }

    private void Search(SongVersions.Group? more)
    {
        var services = Model.VersionServices(song);
        _waiting += services.Count;
        _failed.Clear();
        Write();
        foreach (var service in services) Ask(service, more);
    }

    private async void Ask(IMusicProvider service, SongVersions.Group? more)
    {
        try
        {
            var found = await Model.VersionHitsAsync(service, song, more);
            if (!_hits.TryGetValue(service.Id, out var known)) _hits[service.Id] = known = [];
            known.AddRange(found);
        }
        catch (Exception e)
        {
            Log.Error("versions", e);
            _failed.Add(service.Id);
        }
        _waiting--;
        Write();
    }

    private void Write()
    {
        var sections = SongVersions.Sections([.. Model.VersionServices(song).Select(s => (IReadOnlyList<Track>)(_hits.GetValueOrDefault(s.Id) ?? []))], song);
        _state.Children.Clear();
        if (_waiting > 0) _state.Children.Add(Ui.Row(10, new Spinner { Width = 20, Height = 20, Foreground = Look.Secondary }, Ui.Text(L.T("Looking on your services…"), Style.Body, Look.Secondary).Grow()).Pad(Ui.Gutter, 10, Ui.Gutter, 10));
        foreach (var service in _failed)
            _state.Children.Add(Ui.Row(10, Ui.Text(L.F("%@ couldn't be asked.", service.DisplayName()), Style.Body, Look.Secondary, lines: 2).Grow(),
                Parts.TextButton(L.T("Try Again"), () => Search(null))).Pad(Ui.Gutter, 12, Ui.Gutter, 12));
        if (_waiting == 0 && _failed.Count == 0 && sections.Count == 0)
            _state.Children.Add(Ui.Text(L.T("No other versions found. Look for More searches for one kind at a time."), Style.Body, Look.Secondary, lines: 4).Pad(Ui.Gutter, 10, Ui.Gutter, 10));
        _groups.Children.Clear();
        var from = new PlaybackContext(PlaybackContextKind.Other, L.T("Other Versions"));
        foreach (var (group, tracks) in sections.Select(s => (s.Group, s.Tracks)))
        {
            _groups.Children.Add(Parts.SectionHeader(Name(group)).Pad(0, 18, 0, 4));
            for (var i = 0; i < tracks.Count; i++)
            {
                var at = i;
                _groups.Children.Add(Parts.SongRow(tracks[i], () => Model.Play(tracks, from, at), subtitle: tracks[i].ArtistLine, service: tracks[i].Provider, duration: true));
            }
        }
    }

    private static string Name(SongVersions.Group group) => L.T(group switch
    {
        SongVersions.Group.Original => "Original", SongVersions.Group.Remix => "Remixes", SongVersions.Group.Live => "Live Versions", SongVersions.Group.Acoustic => "Acoustic Versions",
        SongVersions.Group.Speed => "Sped Up and Slowed", SongVersions.Group.Instrumental => "Instrumental Versions", SongVersions.Group.Cover => "Covers", _ => "Demos, Extended Mixes and Radio Edits",
    });
}
