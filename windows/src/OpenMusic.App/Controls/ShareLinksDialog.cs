using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Pages;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Windows.ApplicationModel.DataTransfer;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// Links for All Services (iOS <c>ShareLinksSheet</c>): a song's or an album's page on its own service at once, the matching
/// ones on the others as they're found, and a songless:// link that plays it. One by one, or all in one text. A link that may
/// be another recording says so, here and in the text. A playlist has its own page and the songless:// link.
/// </summary>
internal static class ShareLinksDialog
{
    public static async Task ShowAsync(MediaItem item)
    {
        var own = ServicePages.OwnService(item);
        var (title, artists) = item switch
        {
            MediaItem.TrackItem { Track: var t } => (t.DisplayTitle, t.ArtistLine),
            MediaItem.AlbumItem { Album: var a } => (a.Title, string.Join(", ", a.Artists.Select(x => x.Name))),
            MediaItem.PlaylistItem { Playlist: var p } => (p.Title, p.Owner ?? ""),
            _ => (item.Title, ""),
        };
        var words = item is MediaItem.PlaylistItem ? "" : string.Join(' ', new[] { title, artists.Split(", ")[0] }.Where(w => w.Length > 0));
        var heading = artists.Length == 0 ? title : $"{title} – {artists}";
        Dictionary<ProviderId, ShareLinks.Link> links = [];
        string? songless = null;
        var services = item is MediaItem.PlaylistItem ? [] : ServicePages.Services(own);

        var status = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var rows = new StackPanel { Spacing = 4 };
        var copyAll = Labeled("", T("Copy All Links"), "ShareLinksCopyAll");
        var share = Labeled("", T("Share…"), "ShareLinksShare");
        copyAll.IsEnabled = share.IsEnabled = false;
        string All() => ShareLinks.Text(heading, links.Values.OrderBy(l => l.Service == own ? 0 : 1).ThenBy(l => l.Service), songless, T("not certain"));
        copyAll.Click += (_, _) =>
        {
            Copy(All(), null);
            status.Text = T("All links copied");
        };
        share.Click += (_, _) => Services.ShareSheet.Show(title, All());

        void Found(ShareLinks.Link link)
        {
            links[link.Service] = link;
            copyAll.IsEnabled = share.IsEnabled = true;
        }

        var mine = new LinkRow(BrandMarks.For(own, 24), own.DisplayName(), own.RawValue(), status);
        rows.Children.Add(mine);
        var others = services.Where(s => s.Id != own).Select(service => (Service: service, Row: new LinkRow(BrandMarks.For(service.Id, 24), service.Id.DisplayName(), service.Id.RawValue(), status))).ToList();
        foreach (var (_, row) in others) rows.Children.Add(row);
        var app = new LinkRow(new FontIcon { Glyph = "", FontSize = 18 }, "Songless", "songless", status);
        rows.Children.Add(app);

        void Songless(Uri page)
        {
            songless = ShareLinks.Songless(page, words);
            app.Show(songless, T("Plays it at once, on any device with Songless"));
        }

        async Task LoadOwn()
        {
            mine.Wait();
            app.Wait();
            try
            {
                if (await ServicePages.OwnAsync(item) is { } url)
                {
                    Found(new ShareLinks.Link(own, url));
                    mine.Show(url.AbsoluteUri, null);
                    Songless(url);
                }
                else
                {
                    mine.Say(T("It has no page of its own."));
                    app.Say(T("It has no page of its own."));
                }
            }
            catch (Exception e)
            {
                Log.Info($"share links: {own.DisplayName()}: {Log.Redact(e.Message)}");
                mine.Fail(() => _ = LoadOwn());
                app.Say("");
            }
        }

        async Task Load(IMusicProvider service, LinkRow row)
        {
            if (!service.IsSignedIn && !ServiceSets.WorksSignedOut(service.Id))
            {
                row.Say(F("Sign in to {0} in Settings to find its link.", service.Id.DisplayName()));
                return;
            }
            row.Wait();
            try
            {
                if (await ServicePages.FindAsync(item, service) is { } link)
                {
                    Found(link);
                    row.Show(link.Url.AbsoluteUri, link.IsSure ? null : T("May be another recording"));
                    // Nothing on its own service: the copy found here plays instead.
                    if (songless is null && links.Count == 1 && WebLinks.For(item) is null) Songless(link.Url);
                }
                else row.Say(T("Not found."));
            }
            catch (Exception e)
            {
                Log.Info($"share links: {service.Id.DisplayName()}: {Log.Redact(e.Message)}");
                row.Fail(() => _ = Load(service, row));
            }
        }

        var layout = new StackPanel { Spacing = 14, Width = 420 };
        layout.Children.Add(new TextBlock { Text = heading, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Style = Ui.Style("BodyStrongTextBlockStyle") });
        layout.Children.Add(rows);
        if (item is MediaItem.PlaylistItem) layout.Children.Add(PageParts.Secondary(T("A playlist is only on its own service. Convert Playlist makes a copy on another one.")));
        layout.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { copyAll, share } });
        layout.Children.Add(status);
        var dialog = new ContentDialog
        {
            Title = T("Links for All Services"),
            Content = new ScrollViewer { Content = layout, HorizontalScrollMode = ScrollMode.Disabled },
            CloseButtonText = T("Done"),
            DefaultButton = ContentDialogButton.Close,
        };
        AutomationProperties.SetAutomationId(dialog, "ShareLinksDialog");
        _ = LoadOwn();
        foreach (var (service, row) in others) _ = Load(service, row);
        await Dialogs.ShowAsync(dialog);
    }

    internal static void Copy(string text, Uri? link)
    {
        var data = new DataPackage();
        data.SetText(text);
        if (link is not null) data.SetWebLink(link);
        Clipboard.SetContent(data);
    }

    private static Button Labeled(string glyph, string label, string id)
    {
        var button = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = label } } },
        };
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetName(button, label);
        return button;
    }

    /// <summary>A service's mark and name, its link (or what is the matter) under it, and the button to copy it.</summary>
    private sealed partial class LinkRow : Grid
    {
        private readonly TextBlock _line = new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        private readonly TextBlock _note = new() { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        private readonly ProgressRing _ring = new() { Width = 18, Height = 18, IsActive = false };
        private readonly Button _button = new() { Visibility = Visibility.Collapsed, MinWidth = 40, MinHeight = 36 };
        private readonly string _name;
        private readonly TextBlock _status;
        private Action? _press;

        public LinkRow(FrameworkElement mark, string name, string id, TextBlock status)
        {
            _name = name;
            _status = status;
            MinHeight = 52;
            ColumnSpacing = 14;
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mark.VerticalAlignment = VerticalAlignment.Center;
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            Children.Add(mark);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = name }, _line, _note } };
            SetColumn(texts, 1);
            Children.Add(texts);
            var end = new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { _ring, _button } };
            SetColumn(end, 2);
            Children.Add(end);
            _button.Click += (_, _) => _press?.Invoke();
            AutomationProperties.SetAutomationId(_button, "ShareLink_" + id);
        }

        private void Set(string line, string? note, bool waiting)
        {
            _line.Text = line;
            _note.Text = note ?? "";
            _note.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
            _line.Visibility = line.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _ring.IsActive = waiting;
            _button.Visibility = Visibility.Collapsed;
        }

        public void Wait() => Set(T("Looking for the link…"), null, waiting: true);

        public void Say(string text)
        {
            Set("", text.Length == 0 ? null : text, waiting: false);
        }

        public void Show(string link, string? note)
        {
            Set(link, note, waiting: false);
            ToolTipService.SetToolTip(_line, link);
            Button(new FontIcon { Glyph = "", FontSize = 14 }, F("Copy Link: {0}", _name), () =>
            {
                Copy(link, link.StartsWith("http", StringComparison.Ordinal) ? new Uri(link) : null);
                _status.Text = F("Link copied: {0}", _name);
            });
        }

        public void Fail(Action again)
        {
            Say(T("Couldn't ask this service."));
            Button(new TextBlock { Text = T("Try Again") }, $"{T("Try Again")}: {_name}", again);
        }

        private void Button(UIElement content, string name, Action press)
        {
            _button.Content = content;
            _press = press;
            AutomationProperties.SetName(_button, name);
            ToolTipService.SetToolTip(_button, name);
            _button.Visibility = Visibility.Visible;
        }
    }
}
