using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>Keep Linked in a service playlist's menu, its options and the songs that are no longer there (iOS:
/// LinkViews.swift).</summary>
public static partial class MediaMenus
{
    public const string LinkedGlyph = "\uE71B";

    private static MenuFlyoutItem KeepLinkedItem(Playlist playlist) =>
        Item(T("Keep Linked…"), LinkedGlyph, "MenuKeepLinked", () => _ = KeepLinkedAsync(playlist));

    /// <summary>Asks how, then makes the Songless playlist and opens it.</summary>
    internal static async Task KeepLinkedAsync(Playlist playlist)
    {
        if (!S.Links.CanCreate)
        {
            Shell.ShowNotice(T("There is no room for more linked playlists."), InfoBarSeverity.Warning);
            return;
        }
        var mixes = S.Mixes.Sorted.Where(m => !S.Smart.IsSmart(m.Id) && !S.Links.IsLinked(m.Id)).ToList();
        var into = new ComboBox { Header = T("Songless Playlist"), HorizontalAlignment = HorizontalAlignment.Stretch };
        into.Items.Add(Strings.F("New: “{0}”", playlist.Title));
        foreach (var mix in mixes) into.Items.Add(mix.Title);
        into.SelectedIndex = 0;
        AutomationProperties.SetAutomationId(into, "LinkInto");
        var options = new LinkOptions(LinkRemoval.Ask, daily: false);
        var dialog = new ContentDialog
        {
            Title = T("Keep Linked"), PrimaryButtonText = T("Link"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
            Content = Scrolled(new StackPanel
            {
                Spacing = 16, Width = 400,
                Children =
                {
                    Plain(Strings.F("New songs in “{0}” on {1} come into a Songless playlist. Your own additions stay, and nothing is changed there.", playlist.Title, playlist.Provider.DisplayName())),
                    into, options,
                },
            }),
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        await LinkAsync(playlist, into.SelectedIndex > 0 ? mixes[into.SelectedIndex - 1].Id : null, options.Removal, options.Daily);
    }

    internal static async Task LinkAsync(Playlist playlist, Guid? into, LinkRemoval removal, bool daily)
    {
        Shell.ShowNotice(T("Loading the songs…"), InfoBarSeverity.Informational);
        var page = Shell.ContentFrameElement.Content;
        try
        {
            if (await S.Links.CreateAsync(playlist, into, removal, daily) is not { } mix) return;
            Shell.ShowNotice(Strings.F("“{0}” is linked now", mix.Title), InfoBarSeverity.Success);
            // Only when the listener stayed: a long playlist takes a while.
            if (ReferenceEquals(Shell.ContentFrameElement.Content, page)) Shell.Navigate("mix", mix.Id.ToString());
        }
        catch (Exception e)
        {
            Shell.ShowNotice(Strings.F("Couldn't link “{0}”. {1}", playlist.Title, PageViewModel.Friendly(e, playlist.Provider)), InfoBarSeverity.Error);
        }
    }

    internal static async Task LinkOptionsAsync(Mix mix)
    {
        if (S.Links.Get(mix.Id) is not { } link) return;
        var options = new LinkOptions(link.Removal, link.Daily == true);
        var dialog = new ContentDialog
        {
            Title = T("Keep Linked"), PrimaryButtonText = T("Save"), SecondaryButtonText = T("End the Link"), CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary, Content = Scrolled(new StackPanel { Width = 400, Children = { options } }),
        };
        var answer = await Dialogs.ShowAsync(dialog);
        if (answer == ContentDialogResult.Primary) SetLinkOptions(mix, options.Removal, options.Daily);
        else if (answer == ContentDialogResult.Secondary) Unlink(mix);
    }

    internal static void SetLinkOptions(Mix mix, LinkRemoval removal, bool daily)
    {
        var (removed, undo) = S.Links.SetOptions(mix.Id, removal, daily);
        if (removed == 0) return;
        S.Undo.Register(T("Remove from Playlist"), undo);
        TellRemoved(removed == 1 ? T("1 song was removed") : Strings.F("{0} songs were removed", removed), mix);
    }

    private static void TellRemoved(string what, Mix mix) =>
        Shell.ShowNotice($"{mix.Title}: {what}", InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());

    internal static void Unlink(Mix mix)
    {
        S.Undo.Register(T("End the Link"), S.Links.Unlink(mix.Id));
        Shell.ShowNotice(Strings.F("“{0}” isn't linked anymore and keeps its songs.", mix.Title), InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());
    }

    /// <summary>The songs that are no longer in the service's playlist: the checked ones go, the others stay for good.</summary>
    internal static async Task GoneAsync(Mix mix)
    {
        if (S.Links.Get(mix.Id) is not { Gone: { Count: > 0 } gone } link) return;
        var songs = mix.Tracks.Where(t => gone.Contains(t.Id)).ToList();
        var boxes = songs.Select(t => new CheckBox { Content = new TextBlock { Text = $"{t.DisplayTitle} — {t.ArtistLine}", TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = true, Tag = t.Id }).ToList();
        var list = new StackPanel { Spacing = 0 };
        foreach (var box in boxes) list.Children.Add(box);
        var dialog = new ContentDialog
        {
            Title = Strings.F("No Longer on {0}", PlaylistLinks.ServiceName(link)), PrimaryButtonText = T("Remove Selected"), SecondaryButtonText = T("Keep All"),
            CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel
            {
                Spacing = 12, Width = 400,
                Children =
                {
                    Plain(Strings.F("These songs were taken out of “{0}”. The ones you leave unchecked stay here.", link.Source.Title)),
                    new ScrollViewer { Content = list, MaxHeight = 360 },
                },
            },
        };
        var answer = await Dialogs.ShowAsync(dialog);
        if (answer == ContentDialogResult.None) return;
        SettleGone(mix, answer == ContentDialogResult.Primary ? [.. boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag)] : []);
    }

    internal static void SettleGone(Mix mix, IReadOnlyList<string> remove)
    {
        S.Undo.Register(T("Remove from Playlist"), S.Links.Settle(mix.Id, remove));
        if (remove.Count > 0)
            Shell.ShowNotice(Strings.F("Removed “{0}” from {1}", remove.Count == 1 ? mix.Tracks.First(t => t.Id == remove[0]).DisplayTitle : Strings.F("{0} songs", remove.Count), mix.Title),
                InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());
    }

    /// <summary>Looks now, and says what came of it.</summary>
    internal static async Task CheckLinkAsync(Mix mix) => Tell(mix, await S.Links.CheckAsync(mix.Id), always: true);

    /// <param name="always">Also when nothing changed (the listener asked).</param>
    internal static void Tell(Mix mix, PlaylistLinks.Outcome outcome, bool always)
    {
        if (outcome.Error is { } error)
        {
            if (always) Shell.ShowNotice(error, InfoBarSeverity.Warning);
            return;
        }
        var parts = new List<string>();
        if (outcome.Added > 0) parts.Add(outcome.Added == 1 ? T("1 new song came in") : Strings.F("{0} new songs came in", outcome.Added));
        if (outcome.Removed > 0) parts.Add(outcome.Removed == 1 ? T("1 song was removed") : Strings.F("{0} songs were removed", outcome.Removed));
        if (parts.Count > 0) Shell.ShowNotice($"{mix.Title}: {string.Join(", ", parts)}", InfoBarSeverity.Success);
        else if (always) Shell.ShowNotice(Strings.F("Nothing new for “{0}”", mix.Title), InfoBarSeverity.Informational);
    }

    private static TextBlock Plain(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static ScrollViewer Scrolled(UIElement content) => new() { Content = content, MaxHeight = 480 };

    /// <summary>What happens with removed songs, and whether Songless looks by itself.</summary>
    private sealed partial class LinkOptions : StackPanel
    {
        private readonly RadioButtons _removal = new() { Header = T("When a song is removed there") };
        private readonly ToggleSwitch _daily = new() { Header = T("Also Check Once a Day"), OnContent = T("On"), OffContent = T("Off") };

        public LinkOptions(LinkRemoval removal, bool daily)
        {
            Spacing = 12;
            foreach (var choice in new[] { T("Show it and ask me"), T("Keep it here"), T("Remove it here too") }) _removal.Items.Add(choice);
            _removal.SelectedIndex = (int)removal;
            _daily.IsOn = daily;
            AutomationProperties.SetAutomationId(_removal, "LinkRemoval");
            AutomationProperties.SetAutomationId(_daily, "LinkDaily");
            Children.Add(_removal);
            Children.Add(_daily);
            Children.Add(new TextBlock
            {
                Text = T("Songless looks when you open the playlist. With this on it also looks by itself, at most once a day, while it is running."),
                Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap,
            });
        }

        public LinkRemoval Removal => (LinkRemoval)Math.Max(0, _removal.SelectedIndex);
        public bool Daily => _daily.IsOn;
    }
}
