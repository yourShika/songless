using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.App.Services;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The tab Sound: the transition taken apart into volume, EQ, filter and effect, each with its own ways, and Customize, which
/// makes the part's two curves into points to drag in the deck and leaves one line of the panel.
/// </summary>
public sealed partial class TransitionEditor
{
    private TransitionPage _page = TransitionPage.Volume;
    /// <summary>The part whose curves are being drawn by hand in the deck (Customize).</summary>
    private TransitionPage? _editing;

    private ChoiceRow<TransitionPage> _parts = null!;
    /// <summary>Marked as the part's ways are while its curves are one's own. A button all the same: Enter on a radio button is the
    /// dialog's, which saves.</summary>
    private readonly Button _customize = new() { Style = Ui.Style("ChoiceStyle"), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly FontIcon _customizeIcon = new() { Glyph = "\uE9E9", FontSize = 14 };
    private readonly Dictionary<TransitionPage, (FrameworkElement Ways, Action<TransitionMix> Show)> _ways = [];
    private readonly TextBlock _soundNote = new() { Style = Ui.Style("OpenMusicSecondaryTextStyle") };
    /// <summary>What the panel is while a part is customized.</summary>
    private readonly Grid _customizing = new() { ColumnSpacing = 10, MinHeight = RowHeight, VerticalAlignment = VerticalAlignment.Top };
    private readonly Ellipse _customDot = new() { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _customHint = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _customTitle = new() { Style = Ui.Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _customDone = new() { MinHeight = RowHeight };

    private static string PageTitle(TransitionPage page) => page switch
    {
        TransitionPage.Volume => T("Volume"),
        TransitionPage.EQ => T("EQ"),
        TransitionPage.Filter => T("Filter"),
        _ => T("Effect"),
    };

    private void BuildSound()
    {
        _parts = new ChoiceRow<TransitionPage>(Enum.GetValues<TransitionPage>().Select(page => (page, (object)new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new Ellipse { Width = 8, Height = 8, Fill = Solid(PageColor(page)), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = PageTitle(page) } },
        }, "TransitionPage-" + page)), page =>
        {
            if (page == _page) return;
            (_page, _editing) = (page, null);
            Refresh();
        });
        foreach (var (button, page) in _parts.Buttons.Zip(Enum.GetValues<TransitionPage>())) AutomationProperties.SetName(button, PageTitle(page));
        _customize.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _customizeIcon, new TextBlock { Text = T("Customize") } } };
        AutomationProperties.SetName(_customize, T("Customize"));
        AutomationProperties.SetAutomationId(_customize, "TransitionCustomize");
        _customize.Click += (_, _) => Customize(_page);
        _soundPanel.Children.Add(new Grid { MinHeight = RowHeight, Children = { _parts, _customize } });
        _soundPanel.Children.Add(_soundNote);
        Add<MixVolume>(TransitionPage.Volume, MixTitle, m => m.CustomVolume is null ? m.Volume : null, (m, v) => m with { Volume = v, CustomVolume = null });
        Add<MixEQ>(TransitionPage.EQ, MixTitle, m => m.CustomEQ is null ? m.EQ : null, (m, v) => m with { EQ = v, CustomEQ = null });
        Add<MixFilter>(TransitionPage.Filter, MixTitle, m => m.CustomFilter is null ? m.Filter : null, (m, v) => m with { Filter = v, CustomFilter = null });
        Add<MixEffect>(TransitionPage.Effect, MixTitle, m => m.Effect, (m, v) => m with { Effect = v });

        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) _customizing.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        _customHint.Text = T("Drag points. Click to add or remove.");
        var reset = new Button { Content = T("Reset"), MinHeight = RowHeight };
        _customDone.Content = T("Done");
        AutomationProperties.SetAutomationId(reset, "TransitionCustomizeReset");
        AutomationProperties.SetAutomationId(_customDone, "TransitionCustomizeDone");
        reset.Click += (_, _) => ResetCurves();
        _customDone.Click += (_, _) => EndCustomize();
        foreach (var (part, column) in new (FrameworkElement, int)[] { (_customDot, 0), (_customTitle, 1), (_customHint, 2), (reset, 3), (_customDone, 4) })
        {
            Grid.SetColumn(part, column);
            _customizing.Children.Add(part);
        }

        void Add<T>(TransitionPage page, Func<T, string> title, Func<TransitionMix, T?> picked, Func<TransitionMix, T, TransitionMix> with) where T : struct, Enum
        {
            var ways = new ChoiceRow<T>(Enum.GetValues<T>().Select(v => (v, Lines(title(v)), $"TransitionMix-{page}-{v}")), v =>
            {
                if (!EqualityComparer<T?>.Default.Equals(picked(Mix), v)) SetMix(m => with(m, v));
            }, columns: 2);
            AutomationProperties.SetName(ways, PageTitle(page));
            _ways[page] = (ways, mix => ways.Show(picked(mix)));
            _soundPanel.Children.Add(ways);
        }
    }

    private void RefreshSound()
    {
        var cut = _choice.Style == TransitionStyle.Cut && _choice.Mix is null;
        var mix = Mix;
        _parts.Show(_page);
        _customize.Visibility = _page == TransitionPage.Effect || cut ? Visibility.Collapsed : Visibility.Visible;
        _customize.IsEnabled = _plan is not null;
        MarkCustomize(Curves(mix, _page) is not null);
        _customizeIcon.Visibility = Narrow ? Visibility.Collapsed : Visibility.Visible;
        _soundNote.Text = cut ? T("A cut has no overlap to shape.")
            : _page != TransitionPage.Volume && !FlowHost.EffectsAvailable ? T("Filters and echo aren't available on this PC: only the volume part plays.") : "";
        _soundNote.Visibility = _soundNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (page, (ways, show)) in _ways)
        {
            ways.Visibility = page == _page && !cut ? Visibility.Visible : Visibility.Collapsed;
            show(mix);
        }
        _customizing.Visibility = _editing is null ? Visibility.Collapsed : Visibility.Visible;
        if (_editing is { } editing) DressCustomize(editing);
    }

    private void MarkCustomize(bool own)
    {
        _customize.ApplyTemplate();
        VisualStateManager.GoToState(_customize, own ? "Checked" : "Unchecked", false);
        AutomationProperties.SetItemStatus(_customize, own ? T("Custom") : "");
    }

    private void DressCustomize(TransitionPage editing)
    {
        (_customDot.Fill, _customTitle.Text) = (Solid(PageColor(editing)), PageTitle(editing));
        // Two small lines are as high as the buttons beside them.
        _customHint.Style = Ui.Style(Narrow ? "OpenMusicSecondaryCaptionStyle" : "SecondaryBodyTextStyle");
    }

    private void EndCustomize()
    {
        if (_editing is null) return;
        _editing = null;
        Refresh();
        _customize.Focus(FocusState.Programmatic);
    }

    /// <summary>The part as its preset has it again, to draw on from there.</summary>
    private void ResetCurves()
    {
        if (_editing is not { } part || _choice.Mix is not { } mix) return;
        Change(_choice.Styled(_plan, _choice.Style, part switch
        {
            TransitionPage.EQ => mix with { CustomEQ = null },
            TransitionPage.Filter => mix with { CustomFilter = null },
            _ => mix with { CustomVolume = null },
        }));
        Customize(part);
    }

    /// <summary>The part's curves become points to drag in the deck, starting from what the preset does.</summary>
    private void Customize(TransitionPage part)
    {
        if (_plan is not { } plan) return;
        var fromPanel = HasFocus(_soundPanel);
        var mix = _choice.Mix ?? plan.Parts;
        Func<FlowLayers, (double A, double B)> level = part switch
        {
            TransitionPage.EQ => l => (FlowLayers.Level(l.EqA), FlowLayers.Level(l.EqB)),
            TransitionPage.Filter => l => (FlowLayers.Level(l.FilterA), FlowLayers.Level(l.FilterB)),
            _ => l => (l.VolumeA, l.VolumeB),
        };
        CurvePair Sampled() => new(
            TransitionCurve.Sampled(x => level(plan.Layers(x * plan.Length)).A),
            TransitionCurve.Sampled(x => level(plan.Layers(x * plan.Length)).B));
        mix = part switch
        {
            TransitionPage.EQ => mix with { CustomEQ = mix.CustomEQ ?? Sampled() },
            TransitionPage.Filter => mix with { CustomFilter = mix.CustomFilter ?? Sampled() },
            _ => mix with { CustomVolume = mix.CustomVolume ?? Sampled() },
        };
        _editing = part;
        var style = _choice.Style == TransitionStyle.Auto ? TransitionStyle.Blend : _choice.Style;
        if (_choice.Mix != mix || _choice.Style != style) Change(_choice.Styled(_plan, style, mix));
        else Refresh();
        // The panel went with what had the focus in it, and the dialog would give it to Save.
        if (fromPanel) _customDone.Focus(FocusState.Programmatic);
    }

    private bool HasFocus(UIElement within)
    {
        var at = _root.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;
        while (at is not null && !ReferenceEquals(at, within)) at = VisualTreeHelper.GetParent(at);
        return at is not null;
    }

    private static CurvePair? Curves(TransitionMix mix, TransitionPage part) => part switch
    {
        TransitionPage.Volume => mix.CustomVolume,
        TransitionPage.EQ => mix.CustomEQ,
        TransitionPage.Filter => mix.CustomFilter,
        _ => null,
    };

    private static TransitionMix WithCurves(TransitionMix mix, TransitionPage part, CurvePair pair) => part switch
    {
        TransitionPage.EQ => mix with { CustomEQ = pair },
        TransitionPage.Filter => mix with { CustomFilter = pair },
        _ => mix with { CustomVolume = pair },
    };
}
