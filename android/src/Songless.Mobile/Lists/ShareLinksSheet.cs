using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace Songless.Mobile.Lists;

/// <summary>Links for All Services: a song's or an album's page on its own service at once, the matching ones on the others
/// as they're found, and a songless:// link that plays it. One by one, or all in one text. A link that may be another
/// recording says so, here and in the text (ShareLinksSheet.swift).</summary>
public sealed class ShareLinksSheet : FormSheet
{
    private enum Answer { Looking, Found, Missing, NoPage, SignIn, Failed }

    private readonly MediaItem _item;
    private readonly IReadOnlyList<ProviderId> _services;
    private readonly ProviderId _own;
    private readonly Dictionary<ProviderId, (Answer What, ShareLinks.Link? Link)> _answers = [];

    public ShareLinksSheet(MediaItem item)
    {
        (_item, _own) = (item, ServicePages.OwnService(item));
        // A playlist is only on its own service.
        _services = IsPlaylist ? [_own] : [_own, .. Model.Providers.Where(p => p.Id != _own && p.Capabilities.HasFlag(ProviderCapabilities.Search)).Select(p => p.Id)];
        this.While(() => { foreach (var service in _services) if (!_answers.ContainsKey(service)) Look(service); }, () => { });
    }

    protected override string Title => L.T("Links for All Services");
    protected override string DoneText => L.T("Done");

    private bool IsPlaylist => _item is MediaItem.PlaylistItem;
    private IReadOnlyList<ArtistRef> Artists => _item switch { MediaItem.TrackItem t => t.Track.Artists, MediaItem.AlbumItem a => a.Album.Artists, _ => [] };
    private string Name => Artists.Count == 0 ? _item.DisplayTitle : $"{_item.DisplayTitle} – {string.Join(", ", Artists.Select(a => a.Name))}";
    private IReadOnlyList<ShareLinks.Link> Links => [.. _services.Select(s => _answers.GetValueOrDefault(s).Link).OfType<ShareLinks.Link>()];

    /// <summary>Of the item's own page, else of the first copy found.</summary>
    private string? Songless
    {
        get
        {
            if (Links.FirstOrDefault() is not { } link || _answers.GetValueOrDefault(_own).What == Answer.Looking) return null;
            return ShareLinks.Songless(link.Url, IsPlaylist ? "" : string.Join(' ', new[] { _item.DisplayTitle, Artists.FirstOrDefault()?.Name ?? "" }.Where(w => w.Length > 0)));
        }
    }

    private string All => ShareLinks.Text(Name, Links, Songless, L.T("not certain"));

    protected override void Fill(Stack into)
    {
        Forms.Section(into, Name, IsPlaylist ? L.T("A playlist is only on its own service. Convert Playlist makes a copy on another one.") : null, [.. _services.Select(Row), SonglessRow()]);
        var any = Links.Count > 0;
        Forms.Section(into, null, null,
            Forms.Button(L.T("Copy All Links"), () => Copy(All, L.T("All links copied")), "doc.on.doc", enabled: any),
            Forms.Button(L.T("Share…"), () => Platform.Current.Share(All, Name), "square.and.arrow.up", enabled: any));
    }

    private Control Row(ProviderId service)
    {
        var (what, link) = _answers.GetValueOrDefault(service);
        var line = what switch
        {
            Answer.Looking => L.T("Looking for the link…"),
            Answer.Found => link!.Url.AbsoluteUri.Replace("https://", ""),
            Answer.Missing => L.T("Not found."),
            Answer.NoPage => L.T("It has no page of its own."),
            Answer.SignIn => L.F("Sign in to %@ in Settings to find its link.", service.DisplayName()),
            _ => L.T("Couldn't ask this service."),
        };
        var words = Ui.Column(2, Ui.Text(service.DisplayName()), Ui.Text(line, Style.Footnote, Design.Look.Secondary, lines: what == Answer.Found ? 1 : 2),
            link is { IsSure: false } ? Ui.Row(4, Ui.Icon("questionmark.circle", 14, Design.Look.Secondary), Ui.Text(L.T("May be another recording"), Style.Footnote, Design.Look.Secondary).Grow()) : null);
        return Ui.Row(12, Parts.ServiceMark(service, 30), words.Grow(), what switch
        {
            Answer.Looking => new Spinner { Width = 20, Height = 20 },
            Answer.Found => Buttons(link!.Url.AbsoluteUri, service.DisplayName()),
            Answer.Failed => Parts.TextButton(L.T("Try Again"), () => Look(service)),
            _ => null,
        }).Pad(16, 8, what == Answer.Found ? 6 : 16, 8).Do(r => r.MinHeight = 62);
    }

    private Control? SonglessRow() => Songless is not { } link ? null
        : Ui.Row(12, new Border { Width = 30, Height = 30, CornerRadius = new(7), Background = Design.Look.Accent, Child = Ui.Icon("play.fill", 16, Design.Look.OnAccent).Center() },
            Ui.Column(2, Ui.Text("Songless"), Ui.Text(L.T("Plays it at once, on any device with Songless"), Style.Footnote, Design.Look.Secondary, lines: 2)).Grow(), Buttons(link, "Songless")).Pad(16, 8, 6, 8).Do(r => r.MinHeight = 62);

    private Control Buttons(string link, string name) => Ui.Row(0,
        Ui.IconButton("doc.on.doc", 20, () => Copy(link, L.T("Link Copied")), Design.Look.Accent, 44, L.F("Copy Link: %@", name)),
        Ui.IconButton("square.and.arrow.up", 20, () => Platform.Current.Share(link, Name), Design.Look.Accent, 44, L.F("Share Link: %@", name)));

    private static void Copy(string text, string says)
    {
        Platform.Current.Copy(text);
        Haptics.Success();
        Model.Show(says, "link");
    }

    private async void Look(ProviderId service)
    {
        var asksAgain = _answers.ContainsKey(service);
        _answers[service] = (Answer.Looking, null);
        if (asksAgain) Write();
        (Answer, ShareLinks.Link?) answer;
        try
        {
            if (service == _own) answer = await Model.ServicePages.OwnAsync(_item) is { } page ? (Answer.Found, new ShareLinks.Link(service, page)) : (Answer.NoPage, null);
            else if (Model.BrowseProviders(ProviderCapabilities.Search).FirstOrDefault(p => p.Id == service) is { } provider)
                answer = await Model.ServicePages.FindAsync(_item, provider) is { } link ? (Answer.Found, link) : (Answer.Missing, null);
            else answer = (Answer.SignIn, null);
        }
        catch (Exception e)
        {
            Log.Error("links", e);
            answer = (Answer.Failed, null);
        }
        _answers[service] = answer;
        Write();
    }
}
