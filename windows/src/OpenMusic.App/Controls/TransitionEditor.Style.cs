using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Windows.Foundation;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The tab Style: which Flow makes the transition, Classic's presets or Experimental's variants, in a line what the way does,
/// and closed under it why it was chosen and what it does to both songs (volume, bass, middle, highs: read off the plan itself).
/// </summary>
public sealed partial class TransitionEditor
{
    private ChoiceRow<FlowVersion> _versions = null!;
    private ChoiceRow<TransitionStyle> _presets = null!;
    /// <summary>"Dive · 2 s", and what it does in a sentence.</summary>
    private readonly TextBlock _way = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _anotherRow = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
    private readonly Button _another = new() { MinHeight = RowHeight };
    private readonly TextBlock _variant = new() { VerticalAlignment = VerticalAlignment.Center, Style = Ui.Style("OpenMusicSecondaryTextStyle") };
    private readonly Expander _why = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _reasons = new() { Spacing = 6 };
    private readonly Border _curves = new() { CornerRadius = new CornerRadius(6), RequestedTheme = ElementTheme.Dark, Background = new SolidColorBrush(StageColor) };

    /// <summary>The Flow this transition is made with.</summary>
    private FlowVersion Version => S.Flow.TasteFor(_choice) is null ? FlowVersion.Classic : FlowVersion.Experimental;
    private bool Experimental => Version == FlowVersion.Experimental;

    /// <summary>What Save keeps for the two songs: the way they go together now. Places as they were opened are left alone.</summary>
    private TransitionChoice Kept
    {
        get
        {
            if (_choice.HasPlace && _choice == _opening) return _choice;
            // With a place also its length and Classic's way, unless they were planned without the beat there.
            var shown = !_choice.HasPlace || Sure ? _plan : null;
            if (!Experimental) return (_choice with { Version = FlowVersion.Classic, Blend = null }).Completed(shown);
            // Nothing found but the plain fade: it looks again next time, still as Flow Experimental. Not measured (yet, or
            // offline): a way kept before stays.
            return shown is { Score: not null } plan ? plan.Kept(_choice)
                : (_choice with { Version = FlowVersion.Experimental, Blend = shown is null ? _choice.Blend : null }).Completed(shown);
        }
    }

    /// <summary>The other Flow, with what was picked there before, at the same places.</summary>
    private void Switch(FlowVersion version)
    {
        if (version == Version) return;
        _editing = null;
        Change(_turns.Turn(_choice, _plan, version, version == FlowVersion.Experimental ? new TransitionChoice() : S.Flow.FlowDefault), turned: true);
    }

    private void BuildStyle()
    {
        _versions = new ChoiceRow<FlowVersion>(
            [(FlowVersion.Classic, "Classic", "TransitionFlow-Classic"), (FlowVersion.Experimental, "Experimental", "TransitionFlow-Experimental")], Switch);
        AutomationProperties.SetName(_versions, T("Flow Version"));
        _presets = new ChoiceRow<TransitionStyle>(TransitionStyles.All.Select(s => (s, Lines(FlowText.Title(s)), "TransitionStyle-" + s.RawValue())), PickPreset, columns: 3);
        AutomationProperties.SetName(_presets, T("Presets"));
        AutomationProperties.SetAutomationId(_way, "TransitionWay");
        AutomationProperties.SetLiveSetting(_way, AutomationLiveSetting.Polite);

        _another.Content = T("Another Variant");
        AutomationProperties.SetAutomationId(_another, "TransitionVariant");
        _another.Click += (_, _) => NextVariant();
        AutomationProperties.SetAutomationId(_variant, "TransitionVariantCount");
        AutomationProperties.SetLiveSetting(_variant, AutomationLiveSetting.Polite);
        _anotherRow.Children.Add(_another);
        _anotherRow.Children.Add(_variant);

        _why.Header = T("Why This Transition");
        _why.Content = new StackPanel { Spacing = RowGap, Children = { _reasons, _curves } };
        AutomationProperties.SetAutomationId(_why, "TransitionWhy");
        // Opened, it is shown: under it the panel may have no room left.
        _why.Expanding += (_, _) => _why.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_scroll.Visibility != Visibility.Visible) return;
            _scroll.UpdateLayout();
            var top = _why.TransformToVisual(_stylePanel).TransformPoint(default).Y;
            _scroll.ChangeView(null, Math.Min(top, _scroll.ScrollableHeight), null, !Motion.Enabled);
        });
        _curves.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width != e.PreviousSize.Width) DrawWhy();
        };
        foreach (var part in new UIElement[] { _versions, _presets, _way, _anotherRow, _why }) _stylePanel.Children.Add(part);
    }

    /// <summary>A button's text: one line at the usual size, more where the window is narrow.</summary>
    private static object Lines(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>A preset: its style as it comes; the automatic one picks the length too (other styles keep it).</summary>
    private void PickPreset(TransitionStyle style)
    {
        _editing = null;
        var choice = _choice.Styled(_plan, style, null);
        if (style == TransitionStyle.Auto)
        {
            _turns.PicksLength(TransitionChoice.AutomaticBeats);
            choice = choice with { Beats = TransitionChoice.AutomaticBeats };
        }
        Change(choice);
    }

    private IReadOnlyList<FlowPlan> Variants => _songs is { } songs && _plan is { Score: not null } ? songs.Variants(_choice) : [];

    private static int IndexOf(IReadOnlyList<FlowPlan> variants, FlowPlan? plan)
    {
        for (var i = 0; i < variants.Count; i++)
            if (variants[i].Score?.Blend == plan?.Score?.Blend) return i;
        return -1;
    }

    private void NextVariant()
    {
        var variants = Variants;
        if (!Experimental || variants.Count < 2) return;
        Change(_choice.Settled(_plan) with { Version = FlowVersion.Experimental, Blend = variants[(IndexOf(variants, _plan) + 1) % variants.Count].Score!.Blend });
    }

    private void RefreshStyle()
    {
        _versions.Show(Version);
        _presets.Show(_choice.Mix is null ? _choice.Style : null);
        _presets.Visibility = Experimental ? Visibility.Collapsed : Visibility.Visible;
        _anotherRow.Visibility = Experimental ? Visibility.Visible : Visibility.Collapsed;

        // The way: what plays, also where Flow picked it; a mix of one's own explains itself.
        var (name, does) = _choice.Mix is not null ? (T("Custom"), "")
            : _plan is not { } plan ? (Experimental ? "" : FlowText.Title(_choice.Style), "")
            : _choice.Style == TransitionStyle.Auto ? (FlowText.Way(plan), FlowText.Detail(plan))
            : (FlowText.Title(_choice.Style), FlowText.Detail(_choice.Style));
        if (_plan is { } p && Heard(p) >= 0.5 && p.Style != TransitionStyle.Cut && p.Recipe != FlowRecipe.Cut) name += $" · {FlowText.Seconds(Heard(p))}";
        _way.Inlines.Clear();
        _way.Inlines.Add(new Run { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (does.Length > 0) _way.Inlines.Add(new Run { Text = (Narrow ? "\n" : "    ") + does });
        // Where a way's sentence may take another line all get it: what is under it stays under the pointer.
        _way.MinHeight = Narrow ? 60 : 20;

        List<string> reasons = [];
        if (Experimental)
        {
            var variants = Variants;
            var at = IndexOf(variants, _plan);
            _another.IsEnabled = variants.Count > 1;
            _variant.Text = _plan is null ? "" : variants.Count > 1 && at >= 0 ? $"{at + 1} / {variants.Count}" : T("Flow found no other way that suits these songs.");
            AutomationProperties.SetName(_variant, variants.Count > 1 && at >= 0 ? F("Variant {0} of {1}", at + 1, variants.Count) : _variant.Text);
            // A way just picked here isn't one that was kept: then what speaks for it as Flow sees it.
            reasons.AddRange((_choice.Blend is null || _choice.Blend == _keptBlend ? _plan?.Reasons : at >= 0 ? variants[at].Reasons : null)?.Select(FlowText.Why) ?? []);
            if (_plan?.Score is { Narrows: true }) reasons.Add(T("This song gets narrower as it leaves."));
            if (_plan?.Score is { LeavesIntoRoom: true }) reasons.Add(T("This song leaves into a short room."));
        }
        _reasons.Children.Clear();
        foreach (var reason in reasons) _reasons.Children.Add(new TextBlock { Text = reason, TextWrapping = TextWrapping.Wrap });
        _reasons.Visibility = reasons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var curves = _plan is { Style: not TransitionStyle.Cut };
        _curves.Visibility = curves ? Visibility.Visible : Visibility.Collapsed;
        _why.Visibility = curves || reasons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawWhy();
    }

    // The two songs' lines: their waveforms' colors, light enough to read as thin lines on the dark ground.
    private static readonly Windows.UI.Color LineA = Rgb(0.45, 0.57, 1);
    private static readonly Windows.UI.Color LineB = Rgb(0.98, 0.68, 0.34);

    /// <summary>Volume, bass, middle and highs of both songs from the transition's start to its end, small.</summary>
    private void DrawWhy()
    {
        if (!_why.IsExpanded && _curves.Child is null && _curves.ActualWidth == 0 || _plan is not { Style: not TransitionStyle.Cut } plan || _curves.ActualWidth < 60) return;
        const double height = 52, edge = 12, gap = 16;
        var width = (_curves.ActualWidth - 2 * edge - gap) / 2;
        var levels = FlowLevels.Of(plan, RateA);
        var canvas = new Canvas { Height = 2 * height + 2 * edge, IsHitTestVisible = false };
        (string Name, Func<FlowLevels, double> Level)[] parts =
            [(T("Volume"), h => h.Volume), (T("Bass Handover"), h => h.Bass), (T("Middle"), h => h.Middle), (T("Highs"), h => h.Highs)];
        for (var i = 0; i < parts.Length; i++)
        {
            var (name, level) = parts[i];
            double left = edge + i % 2 * (width + gap), top = edge + i / 2 * height + 18, bottom = edge + (i / 2 + 1) * height - 6;
            var label = new TextBlock { Text = name, FontSize = 12, Foreground = Solid(Colors.White, 0.75) };
            Canvas.SetLeft(label, left);
            Canvas.SetTop(label, top - 18);
            canvas.Children.Add(label);
            foreach (var (song, color) in new[] { (0, LineA), (1, LineB) })
            {
                PointCollection line = [];
                for (var k = 0; k < levels.Length; k++)
                    line.Add(new Point(left + (double)k / (levels.Length - 1) * width, bottom - Math.Clamp(level(song == 0 ? levels[k].A : levels[k].B), 0, 1) * (bottom - top)));
                PointCollection area = [new Point(left, bottom), .. line, new Point(left + width, bottom)];
                canvas.Children.Add(new Polygon { Points = area, Fill = Solid(color, 0.16) });
                canvas.Children.Add(new Polyline { Points = line, Stroke = Solid(color), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            }
        }
        _curves.Child = canvas;
    }
}
