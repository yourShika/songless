using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Windows.Foundation;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The editor's Flow Experimental part: the way it chose, named and described, what it does to both songs drawn under
/// the deck on the same time line (volume, bass, middle, highs: read off the plan itself), and why it chose it. And what both Flows share: the switch between them, Play Again.
/// </summary>
public sealed partial class TransitionEditor
{
    private const int Strips = 4;
    private const double StripHeight = 44;

    private readonly Button _again = new();
    private readonly Button _another = new();
    private readonly TextBlock _variant = new() { VerticalAlignment = VerticalAlignment.Center, Style = Ui.Style("CaptionTextBlockStyle"), Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _way = new() { Style = Ui.Style("SubtitleTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _wayLength = new() { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3), Opacity = 0.75 };
    private readonly StackPanel _wayPart = new() { Spacing = 2 };
    private readonly TextBlock _wayDetail = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
    private readonly TextBlock _legendA = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _legendB = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Canvas _strips = new() { Height = Strips * StripHeight + 10, IsHitTestVisible = false };
    private readonly Rectangle _stripHead = new() { Width = 3, Height = Strips * StripHeight, Visibility = Visibility.Collapsed, RadiusX = 1.5, RadiusY = 1.5 };
    private readonly TextBlock _space = new() { Style = Ui.Style("CaptionTextBlockStyle"), Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 0) };
    private readonly Expander _why = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _reasons = new() { Spacing = 6 };
    private readonly Expander _timing = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _tempo = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _where = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };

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
        var choice = _choice.InVersion(_plan, _other ?? (version == FlowVersion.Experimental ? new TransitionChoice() : S.Flow.FlowDefault), version);
        _other = _choice;
        foreach (var item in _versions.Items)
            if (item.Tag is FlowVersion tag && tag == version && _versions.SelectedItem != item) _versions.SelectedItem = item;
        Change(choice);
    }

    /// <summary>Under the deck for both Flows: Play Again, and Flow Experimental's next way.</summary>
    private FlowPanel BuildAgain()
    {
        _again.Content = Labeled("\uE72C", T("Play Again"));
        AutomationProperties.SetName(_again, T("Play Again"));
        AutomationProperties.SetAutomationId(_again, "TransitionAgain");
        _again.Click += (_, _) => _ = StartPreviewAsync(asked: true);
        _another.Content = Labeled("\uE8B1", T("Another Variant"));
        AutomationProperties.SetName(_another, T("Another Variant"));
        AutomationProperties.SetAutomationId(_another, "TransitionVariant");
        _another.Click += (_, _) => NextVariant();
        AutomationProperties.SetAutomationId(_variant, "TransitionVariantCount");
        AutomationProperties.SetLiveSetting(_variant, AutomationLiveSetting.Polite);
        return new FlowPanel { Spacing = 8, LineSpacing = 8, Children = { _again, _another, _variant } };
    }

    /// <summary>The way it chose: its name, how long it takes and what it does.</summary>
    private StackPanel BuildWay()
    {
        var title = new Grid { ColumnSpacing = 10 };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAutomationId(_way, "TransitionWay");
        AutomationProperties.SetHeadingLevel(_way, AutomationHeadingLevel.Level2);
        title.Children.Add(_way);
        Grid.SetColumn(_wayLength, 1);
        title.Children.Add(_wayLength);
        _wayPart.Children.Add(title);
        _wayPart.Children.Add(_wayDetail);
        return _wayPart;
    }

    private void BuildExperimental()
    {
        // Dark like the deck, whose time line it continues.
        var frame = new Border
        {
            Child = new StackPanel { Children = { Legend(), _strips } },
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 20, 20, 22)),
            RequestedTheme = ElementTheme.Dark,
        };
        AutomationProperties.SetName(frame, $"{T("Volume")}, {T("Bass Handover")}, {T("Middle")}, {T("Highs")}");
        _experimentalPart.Children.Add(frame);
        AutomationProperties.SetAutomationId(_space, "TransitionSpace");
        _experimentalPart.Children.Add(_space);

        _why.Header = T("Why This Transition");
        _why.Content = _reasons;
        AutomationProperties.SetAutomationId(_why, "TransitionWhy");
        _experimentalPart.Children.Add(_why);

        _timing.Header = T("Timing");
        _timing.Content = new StackPanel { Spacing = 8, Children = { _tempo, _where } };
        AutomationProperties.SetAutomationId(_timing, "TransitionTiming");
        _experimentalPart.Children.Add(_timing);
    }

    /// <summary>Whose line is whose, over the curves: a dot in its color and the song's title.</summary>
    private Grid Legend()
    {
        var legend = new Grid { ColumnSpacing = 16, Margin = new Thickness(12, 8, 12, 0) };
        foreach (var (title, color, column) in new[] { (_legendA, LineA, 0), (_legendB, LineB, 1) })
        {
            legend.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var song = new Grid { ColumnSpacing = 7, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
            song.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Solid(color), VerticalAlignment = VerticalAlignment.Center });
            title.Foreground = Solid(Colors.White, 0.85);
            Grid.SetColumn(title, 1);
            song.Children.Add(title);
            Grid.SetColumn(song, column);
            legend.Children.Add(song);
        }
        return legend;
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

    private void RefreshExperimental()
    {
        var variants = Variants;
        var at = IndexOf(variants, _plan);
        _another.IsEnabled = variants.Count > 1;
        _variant.Text = _plan is null ? ""
            : variants.Count > 1 && at >= 0 ? F("Variant {0} of {1}", at + 1, variants.Count)
            : T("Flow found no other way that suits these songs.");

        (_legendA.Text, _legendB.Text) = (_a.DisplayTitle, _b.DisplayTitle);
        _way.Text = _plan is { } plan ? FlowText.Way(plan) : "";
        _wayLength.Text = _plan is { } p ? F("{0} s", Heard(p).ToString("0.0", CultureInfo.CurrentCulture)) : "";
        _wayDetail.Text = _plan is { } q ? FlowText.Detail(q) : "";

        // A way just picked here isn't one that was kept: then what speaks for it as Flow sees it.
        var reasons = _choice.Blend is null || _choice.Blend == _keptBlend ? _plan?.Reasons : at >= 0 ? variants[at].Reasons : null;
        _reasons.Children.Clear();
        foreach (var reason in reasons ?? [])
        {
            var line = new Grid { ColumnSpacing = 10 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0), Opacity = 0.6 });
            var text = new TextBlock { Text = FlowText.Why(reason), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            line.Children.Add(text);
            _reasons.Children.Add(line);
        }
        _why.Visibility = _reasons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _timing.Visibility = _plan is null ? Visibility.Collapsed : Visibility.Visible;
        if (_plan is not null) (_tempo.Text, _where.Text) = (TempoText(), WhereText());
        DrawStrips();
    }

    // The two songs' lines: their waveforms' colors, light enough to read as thin lines on the dark ground.
    private static readonly Windows.UI.Color LineA = Rgb(0.45, 0.57, 1);
    private static readonly Windows.UI.Color LineB = Rgb(0.98, 0.68, 0.34);

    /// <summary>Volume, bass, middle and highs of both songs over the transition, under the deck's box and as wide. And in
    /// words what has no curve: the width and the room, where it uses them.</summary>
    private void DrawStrips()
    {
        _strips.Children.Clear();
        if (!Experimental || _plan is not { } plan)
        {
            _space.Visibility = Visibility.Collapsed;
            return;
        }
        List<string> space = [];
        if (plan.Score is { Narrows: true }) space.Add(T("This song gets narrower as it leaves."));
        if (plan.Score is { LeavesIntoRoom: true }) space.Add(T("This song leaves into a short room."));
        _space.Text = string.Join(" ", space);
        _space.Visibility = space.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var levels = FlowLevels.Of(plan, RateA);
        _strips.Width = _deckWidth;
        var box = Box;
        var ground = new Rectangle { Width = box.Width, Height = _strips.Height, Fill = Solid(Colors.White, 0.085) };
        Canvas.SetLeft(ground, box.Left);
        _strips.Children.Add(ground);
        (string Name, Func<FlowLevels, double> Level)[] strips =
            [(T("Volume"), h => h.Volume), (T("Bass Handover"), h => h.Bass), (T("Middle"), h => h.Middle), (T("Highs"), h => h.Highs)];
        for (var i = 0; i < strips.Length; i++)
        {
            var (name, level) = strips[i];
            double top = 5 + i * StripHeight + 19, bottom = 5 + (i + 1) * StripHeight - 5;
            var label = new TextBlock { Text = name, FontSize = 12, Foreground = Solid(Colors.White, 0.75) };
            Canvas.SetLeft(label, box.Left + 8);
            Canvas.SetTop(label, top - 19);
            _strips.Children.Add(label);
            PointCollection a = [], b = [];
            for (var k = 0; k < levels.Length; k++)
            {
                var x = box.Left + (double)k / (levels.Length - 1) * box.Width;
                a.Add(new Point(x, bottom - Math.Clamp(level(levels[k].A), 0, 1) * (bottom - top)));
                b.Add(new Point(x, bottom - Math.Clamp(level(levels[k].B), 0, 1) * (bottom - top)));
            }
            Area(a, LineA, bottom);
            Area(b, LineB, bottom);
        }
        _stripHead.Fill = Solid((Windows.UI.Color)Application.Current.Resources["SystemAccentColorLight1"]);
        Canvas.SetTop(_stripHead, 5);
        _strips.Children.Add(_stripHead);

        void Area(PointCollection line, Windows.UI.Color color, double bottom)
        {
            PointCollection area = [new Point(line[0].X, bottom), .. line, new Point(line[^1].X, bottom)];
            _strips.Children.Add(new Polygon { Points = area, Fill = Solid(color, 0.16) });
            _strips.Children.Add(new Polyline { Points = line, Stroke = Solid(color), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
    }
}
