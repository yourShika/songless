using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using static OpenMusic.App.Pages.PageParts;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Your Mix: the day's songs, the new ones named as such, Play, Shuffle and Keep as Playlist (iOS
/// <c>YourMixPage</c>). With <see cref="OfYear"/> as its parameter, the mix of the year.</summary>
public sealed partial class YourMixPage : Page
{
    internal const string OfYear = "year";
    private bool _ofYear;
    private readonly TrackList _list = new();
    private readonly Grid _header = new() { ColumnSpacing = 28, Padding = new Thickness(8, 28, 8, 20) };
    private SuggestionCenter.DayMix? _shown;
    private Guid? _kept;

    public YourMixPage()
    {
        InitializeComponent();
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _header.ColumnDefinitions.Add(new ColumnDefinition());
        _list.Header = _header;
        _list.Padding = new Thickness(28, 0, 28, 24);
        AutomationProperties.SetAutomationId(_list, "YourMixPage");
        Content = _list;
        Loaded += (_, _) => { App.Services.Suggestions.DailyChanged += Draw; App.Services.Mixes.Changed += Draw; };
        Unloaded += (_, _) => { App.Services.Suggestions.DailyChanged -= Draw; App.Services.Mixes.Changed -= Draw; };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _ofYear = e.Parameter as string == OfYear;
        Draw();
        if (!_ofYear) App.Services.Suggestions.OpenedMix();
    }

    private void Draw()
    {
        var mix = _ofYear ? App.Services.Suggestions.OfYear : App.Services.Suggestions.Mix;
        DrawHeader(mix);
        // The same songs: the list, its place and its selection stay.
        if (mix is not null && _shown is { } before && before.Day == mix.Day && before.Tracks.SequenceEqual(mix.Tracks)) return;
        _shown = mix;
        _list.Context = mix?.Context;
        _list.Rows = mix is null ? [] : [.. mix.Tracks.Select((t, i) => new TrackRow(t, i)
        {
            Service = t.Provider,
            Album = mix.IsNew(t) ? string.Join(" · ", new[] { T("New to you"), t.Album?.Title }.Where(s => !string.IsNullOrEmpty(s))) : t.Album?.Title ?? "",
        })];
    }

    private void DrawHeader(SuggestionCenter.DayMix? mix)
    {
        _header.Children.Clear();
        _header.Children.Add(MixCover(new Mix { Id = Guid.Empty, Title = "", Tracks = [.. mix?.Tracks ?? []] }, 232));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 4 };
        Grid.SetColumn(text, 1);
        _header.Children.Add(text);
        text.Children.Add(new TextBlock { Text = mix?.Title ?? T("Your Mix"), Style = Style("TitleLargeTextBlockStyle") });
        if (mix is null)
        {
            text.Children.Add(Secondary(_ofYear ? T("The mix of your year comes in December.") : HomeSuggestions.NoMixText()));
            return;
        }
        text.Children.Add(Secondary(_ofYear ? SuggestionCenter.YearText(mix) : HomeSuggestions.MixText(mix)));
        var player = App.Services.Player;
        var buttons = new FlowPanel { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Act(MediaMenus.PlayGlyph, T("Play"), "YourMixPlay", () => player.Play(mix.Tracks, shuffled: false, context: mix.Context), accent: true));
        buttons.Children.Add(Act(MediaMenus.ShuffleGlyph, T("Shuffle"), "YourMixShuffle", () => player.Play(mix.Tracks, shuffled: true, context: mix.Context)));
        if ((_kept ?? App.Services.Suggestions.Kept(mix)?.Id) is { } id && App.Services.Mixes.Get(id) is { } playlist
            && playlist.Tracks.FirstOrDefault()?.Id == mix.Tracks[0].Chosen().Id)
            buttons.Children.Add(Act(MediaMenus.MixGlyph, T("Show Playlist"), "YourMixShow", () => ShellPage.Current.Navigate("mix", id.ToString())));
        else
            buttons.Children.Add(Act(MediaMenus.AddToPlaylistGlyph, T("Keep as Playlist"), "YourMixKeep", () =>
            {
                var kept = App.Services.Suggestions.KeepMix(mix);
                _kept = kept.Id;
                ShellPage.Current.ShowNotice(F("Kept as “{0}”", kept.Title), InfoBarSeverity.Success);
                Draw();
            }));
        text.Children.Add(buttons);
    }

    internal static Button Act(string glyph, string label, string id, Action run, bool accent = false)
    {
        var button = new Button
        {
            MinWidth = 112,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = label } } },
        };
        if (accent) button.Style = Style("AccentButtonStyle");
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => run();
        return button;
    }
}
