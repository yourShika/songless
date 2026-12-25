using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Windows.Foundation;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// How the editor is laid out, from the top: its title with the preview and a menu; the stage, one dark card with the ending
/// song's line, the deck and the next song's line, which never scrolls; the tabs; and the panel of the one that is open, as
/// high for every tab, so nothing jumps. Only the panel scrolls, where the window is too low for it. Customize puts one line in
/// the panel's place and gives the room to the deck.
/// </summary>
public sealed partial class TransitionEditor
{
    private enum EditorTab { Style, Position, Sound }

    /// <summary>One height for buttons and rows, the space between rows and between groups, and from the stage to the tabs and
    /// from them to the panel.</summary>
    private const double RowHeight = 32, RowGap = 12, GroupGap = 20, PartGap = 16;
    /// <summary>A song's line in the stage.</summary>
    private const double LineHeight = 36;
    /// <summary>What the dialog has around its content: its edges, the title and the row of buttons.</summary>
    private const double Around = 174;
    private const double LeastDeck = 140, MostDeck = 300;

    /// <summary>The deck's width: what the window leaves, 820 at most (<see cref="Fit"/>).</summary>
    private double _deckWidth = 820;
    private double _deckHeight = 200;
    /// <summary>What the panel has beside the deck, and what its highest tab asks for.</summary>
    private double _panelHeight = 300, _panelNeeds = 300;
    private double LaneHeight => _deckHeight * 0.36;
    private double LaneTopA => _deckHeight * 0.1;
    private double LaneTopB => _deckHeight * 0.9 - LaneHeight;
    /// <summary>Each song is drawn this much wider on both sides, so it can slide while dragged.</summary>
    private double Pad => _deckWidth;
    /// <summary>A window too narrow for everything in one line at the usual size.</summary>
    private bool Narrow => _deckWidth < 560;

    private EditorTab _tab = EditorTab.Style;

    private readonly Grid _root = new();
    private readonly Grid _title = new() { ColumnSpacing = 8 };
    private readonly Button _more = Quiet("\uE712");
    private readonly MenuFlyoutItem _resetPlaces = new();
    private readonly MenuFlyoutItem _toAutomatic = new();
    private readonly TextBlock _titleA = SongTitle(), _titleB = SongTitle();
    private readonly TextBlock _bpmA = SongBpm("TransitionTempoA"), _bpmB = SongBpm("TransitionTempoB");
    /// <summary>The deck's room in the stage: it grows and shrinks, the deck itself is drawn for where it goes.</summary>
    private readonly Grid _stage = new();
    private ChoiceRow<EditorTab> _tabs = null!;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(4, 0, 14, 0), Margin = new Thickness(-4, 0, -14, 0) };
    private readonly StackPanel _stylePanel = new() { Spacing = GroupGap };
    private readonly StackPanel _positionPanel = new() { Spacing = GroupGap };
    private readonly StackPanel _soundPanel = new() { Spacing = RowGap };

    /// <summary>What there is to say about the songs or the preview, over the deck. Nobody has to read anything else there.</summary>
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 12 };
    private readonly Border _statusPill = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3, 8, 4), Margin = new Thickness(8), MaxWidth = 520, IsHitTestVisible = false };

    private FrameworkElement PanelOf(EditorTab tab) => tab switch { EditorTab.Style => _stylePanel, EditorTab.Position => _positionPanel, _ => _soundPanel };

    private static TextBlock SongTitle() => new() { Style = Ui.Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock SongBpm(string id)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
        AutomationProperties.SetAutomationId(text, id);
        return text;
    }

    /// <summary>A button that is only its symbol until the pointer is on it.</summary>
    private static Button Quiet(string glyph) => new()
    {
        Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = Ui.Style("BarIconButtonStyle"), Width = 40, Height = RowHeight,
    };

    // MARK: Sizes

    /// <summary>As wide and high as the window allows. The deck takes what the panel leaves; where that is too little for both, the
    /// panel gets lower and scrolls.</summary>
    private void Fit()
    {
        _deckWidth = Math.Clamp(ShellPage.Current.ActualWidth - 100, 300, 820);
        // (16 left above and below the dialog)
        var room = Math.Max(LeastDeck + 80, ShellPage.Current.ActualHeight - 32 - Around - 2 * LineHeight - RowHeight - 2 * PartGap);
        var deck = Math.Clamp(room - _panelNeeds, LeastDeck, MostDeck);
        _panelHeight = Math.Min(_panelNeeds, room - deck);
        _title.Width = _root.Width = _deck.Width = _back.Width = _over.Width = _deckWidth;
        _root.Height = 2 * LineHeight + deck + RowHeight + 2 * PartGap + _panelHeight;
        _stylePanel.Width = _positionPanel.Width = _soundPanel.Width = _deckWidth;
        _laneA.Width = _laneB.Width = _deckWidth + 2 * Pad;
        if (_presets is not null) _presets.Columns = Narrow ? 2 : 3;
        EndStageMotion();
        SetDeck(_editing is null ? deck : deck + _panelHeight - RowHeight);
        _stage.Height = _deckHeight;
    }

    /// <summary>The deck as high as that, everything in it placed anew.</summary>
    private void SetDeck(double height)
    {
        _deckHeight = height;
        _deck.Height = _back.Height = _over.Height = _laneA.Height = _laneB.Height = height;
        _playhead.Height = height - 8;
        EndGlides();
        _deck.Clip = new RectangleGeometry { Rect = new Rect(0, 0, _deckWidth, height) };
    }

    private void Shell_SizeChanged(object sender, SizeChangedEventArgs e) => FitAgain();

    private void FitAgain()
    {
        var size = (_deckWidth, _deckHeight, _panelHeight);
        EndDrag();
        Fit();
        if (size == (_deckWidth, _deckHeight, _panelHeight)) return;
        Refresh();
    }

    /// <summary>What the highest tab asks for, with the text sizes and the language there are. Known once they are in the window.</summary>
    private void MeasurePanels()
    {
        var needs = 0.0;
        foreach (var tab in Enum.GetValues<EditorTab>())
        {
            var panel = PanelOf(tab);
            var shown = panel.Visibility;
            var open = _why.IsExpanded;
            (panel.Visibility, _why.IsExpanded) = (Visibility.Visible, false);
            panel.Measure(new Size(_deckWidth, double.PositiveInfinity));
            needs = Math.Max(needs, panel.DesiredSize.Height);
            (panel.Visibility, _why.IsExpanded) = (shown, open);
            panel.InvalidateMeasure();
        }
        if (needs < 100 || Math.Abs(needs - _panelNeeds) < 1) return;
        _panelNeeds = Math.Ceiling(needs);
        FitAgain();
    }

    private Storyboard? _stageMotion;

    private void EndStageMotion()
    {
        _stageMotion?.Stop();
        _stageMotion = null;
        _deck.RenderTransform = null;
    }

    /// <summary>Customize gives the panel's room to the deck, or takes it back: drawn at its new size at once, it grows into it.</summary>
    private void SizeStage()
    {
        var closed = _root.Height - 2 * LineHeight - RowHeight - 2 * PartGap - _panelHeight;
        var to = _editing is null ? closed : closed + _panelHeight - RowHeight;
        if (Math.Abs(to - _deckHeight) < 0.5) return;
        var from = _stage.ActualHeight > 0 ? _stage.ActualHeight : _deckHeight;
        EndStageMotion();
        SetDeck(to);
        _stage.Height = to;
        if (!Motion.Enabled) return;
        var scale = new ScaleTransform { ScaleY = from / to };
        _deck.RenderTransform = scale;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(250));
        var board = _stageMotion = new Storyboard();
        var grows = new DoubleAnimation { From = from, To = to, Duration = duration, EasingFunction = ease, EnableDependentAnimation = true };
        Storyboard.SetTarget(grows, _stage);
        Storyboard.SetTargetProperty(grows, "Height");
        var follows = new DoubleAnimation { From = from / to, To = 1, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(follows, scale);
        Storyboard.SetTargetProperty(follows, "ScaleY");
        board.Children.Add(grows);
        board.Children.Add(follows);
        board.Completed += (_, _) =>
        {
            if (ReferenceEquals(_stageMotion, board)) EndStageMotion();
        };
        board.Begin();
    }

    // MARK: Building

    private void Build()
    {
        BuildTitle();
        BuildStyle();
        BuildPlaces();
        BuildTempo();
        BuildSound();
        Fit();

        _tabs = new ChoiceRow<EditorTab>(
            [(EditorTab.Style, T("Style"), "TransitionTab-Style"), (EditorTab.Position, T("Position"), "TransitionTab-Position"), (EditorTab.Sound, T("Sound"), "TransitionTab-Sound")],
            Open, fills: true);
        var stage = BuildStage();
        _tabs.Margin = new Thickness(0, PartGap, 0, PartGap);
        _scroll.Content = new Grid { Children = { _stylePanel, _positionPanel, _soundPanel } };
        var panel = new Grid { Children = { _scroll, _customizing } };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) }) _root.RowDefinitions.Add(new RowDefinition { Height = height });
        Grid.SetRow(_tabs, 1);
        Grid.SetRow(panel, 2);
        _root.Children.Add(stage);
        _root.Children.Add(_tabs);
        _root.Children.Add(panel);
        _root.Loaded += (_, _) => MeasurePanels();
        Refresh();
    }

    private void BuildTitle()
    {
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) _title.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        _title.Children.Add(new TextBlock { Text = T("Edit Transition"), Style = Ui.Style("SubtitleTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        _previewButton.Click += (_, _) =>
        {
            if (_preview is null) _ = StartPreviewAsync(asked: true);
            else StopPreview();
        };
        AutomationProperties.SetAutomationId(_previewButton, "TransitionPreview");
        SetPreviewButton(false);
        Grid.SetColumn(_previewButton, 1);
        _title.Children.Add(_previewButton);

        _resetPlaces.Text = T("Reset Positions");
        AutomationProperties.SetAutomationId(_resetPlaces, "TransitionResetPositions");
        _resetPlaces.Click += (_, _) => Change(_choice.Unpinned());
        _toAutomatic.Text = T("Back to Automatic");
        AutomationProperties.SetAutomationId(_toAutomatic, "TransitionReset");
        _toAutomatic.Click += (_, _) => Close(ContentDialogResult.Secondary);
        _more.Flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, Items = { _resetPlaces, _toAutomatic } };
        AutomationProperties.SetName(_more, T("More"));
        AutomationProperties.SetAutomationId(_more, "TransitionMore");
        ToolTipService.SetToolTip(_more, T("More"));
        Grid.SetColumn(_more, 2);
        _title.Children.Add(_more);
    }

    /// <summary>Closes the dialog as its own button would.</summary>
    private void Close(ContentDialogResult result)
    {
        _forced = result;
        _dialog.Hide();
    }

    /// <summary>Dark like the iPhone's, whatever the theme.</summary>
    private Border BuildStage()
    {
        _laneA.RenderTransform = _slideA;
        _laneB.RenderTransform = _slideB;
        foreach (var layer in new UIElement[] { _back, _laneA, _laneB, _over, _front }) _deck.Children.Add(layer);
        _deck.VerticalAlignment = VerticalAlignment.Top;
        _deck.PointerPressed += Deck_PointerPressed;
        _deck.PointerMoved += Deck_PointerMoved;
        _deck.PointerReleased += Deck_PointerReleased;
        _deck.PointerCaptureLost += (_, _) => EndDrag();
        AutomationProperties.SetName(_deck, T("Drag the upper song to move where the transition starts in it, the lower one to move where the next song comes in."));
        ToolTipService.SetToolTip(_deck, T("Drag a song sideways to move it, the right edge of the box to change how long they play together."));
        _statusPill.Child = _status;
        _statusPill.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(217, 45, 45, 48));
        AutomationProperties.SetAutomationId(_status, "TransitionStatus");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _stage.Children.Add(_deck);
        _stage.Children.Add(_statusPill);
        var frame = new Border
        {
            Child = new StackPanel { Children = { Line(_titleA, _bpmA), _stage, Line(_titleB, _bpmB) } },
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(StageColor),
            RequestedTheme = ElementTheme.Dark,
        };
        AutomationProperties.SetAutomationId(frame, "TransitionDeck");
        return frame;

        static Grid Line(TextBlock title, TextBlock bpm)
        {
            var line = new Grid { Height = LineHeight, ColumnSpacing = 16, Padding = new Thickness(12, 0, 12, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(bpm, 1);
            line.Children.Add(title);
            line.Children.Add(bpm);
            return line;
        }
    }

    private static readonly Windows.UI.Color StageColor = Windows.UI.Color.FromArgb(255, 20, 20, 22);

    // MARK: Tabs

    private void Open(EditorTab tab)
    {
        if (tab == _tab && _editing is null) return;
        var moved = tab != _tab;
        _tab = tab;
        _editing = null;
        Refresh();
        if (!moved) return;
        _scroll.ChangeView(null, 0, null, true);
        ComeIn(PanelOf(tab));
    }

    /// <summary>Fades in, and comes a little from the side where Windows' animations are on.</summary>
    private static void ComeIn(FrameworkElement panel)
    {
        if (GameMode.Active) return;
        var board = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(200) };
        Storyboard.SetTarget(fade, panel);
        Storyboard.SetTargetProperty(fade, "Opacity");
        board.Children.Add(fade);
        if (Motion.Enabled)
        {
            var place = new TranslateTransform();
            panel.RenderTransform = place;
            var slide = new DoubleAnimation { From = 16, To = 0, Duration = TimeSpan.FromMilliseconds(250), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(slide, place);
            Storyboard.SetTargetProperty(slide, "X");
            board.Children.Add(slide);
        }
        board.Begin();
    }

    // MARK: Refreshing

    private void Refresh()
    {
        if (Experimental && _tab == EditorTab.Sound) (_tab, _editing) = (EditorTab.Style, null);
        _tabs.Show(_tab);
        _tabs.Hide(EditorTab.Sound, Experimental);
        foreach (var tab in Enum.GetValues<EditorTab>()) PanelOf(tab).Visibility = tab == _tab ? Visibility.Visible : Visibility.Collapsed;
        _scroll.Visibility = _editing is null ? Visibility.Visible : Visibility.Collapsed;
        _previewButton.IsEnabled = _plan is not null;
        _resetPlaces.IsEnabled = IsMoved;
        RefreshStyle();
        RefreshSound();
        SizeStage();
        DrawLanes();
        DrawOverlay();
        ShowPlaces();
    }

    /// <summary>The two songs' lines: what is left on the left, how fast each plays on the right.</summary>
    private void ShowSongs()
    {
        (_titleA.Text, _titleB.Text) = (_a.DisplayTitle, _b.DisplayTitle);
        _bpmA.Text = GridA is { IsTrusted: true } beat ? Bpm(beat.Bpm * RateA) : InfoA is null ? "" : T("No steady beat");
        _bpmB.Text = _tempo is not { } tempo || InfoB is null && !tempo.IsPercent ? ""
            : tempo.IsPercent ? (tempo.Value != 0 ? TempoNumber(tempo) : InfoB is null ? "" : T("No steady beat"))
            : tempo.From is { } own ? $"{Number(own)} \u2192 {TempoNumber(tempo)}" : TempoNumber(tempo);
    }

    /// <summary>The one thing to say now, if there is any: over an empty deck in its middle, else in a corner of it.</summary>
    private void ShowStatus()
    {
        var unknown = Sure && _held is { } held && (held.OutAt is not null && GridA is not { IsTrusted: true } || held.InAt is not null && GridB is not { IsTrusted: true });
        var says = !_measured ? T("Measuring the beat…")
            : _plan is null ? T("These two songs can't be measured right now (offline, or the service didn't give the audio).")
            : _previewFailed ? T("The preview couldn't play.")
            : Measuring ? T("Measuring the beat…")
            : unknown || NoBeat && _choice.HasPlace ? T("No beat known here: the songs go by time.") : "";
        var alone = _plan is null;
        _statusPill.HorizontalAlignment = alone ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _statusPill.VerticalAlignment = alone ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        _statusPill.Visibility = says.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_status.Text != says) _status.Text = says;
    }
}
