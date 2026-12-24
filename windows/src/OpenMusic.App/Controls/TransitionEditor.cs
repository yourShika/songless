using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using OpenMusic.App.Services;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The transition from one song into the next, as the iPhone's TransitionEditor: both songs as waveforms on one time
/// line (the ending song on top, the next below, placed as Flow plays them) with their beats behind them and the
/// overlap as a box. Dragging a song sideways moves it against the other: it follows the pointer and glides from beat
/// to beat; dragging the box's right edge sets the length. The presets pick a whole style; the pages below take it
/// apart (volume, EQ, filter, effect, timing), each with its own ways and, for the first three, Customize: the page's
/// two curves become points to drag in the box. Preview plays what the deck shows on two players of its own and starts
/// over after a change; Save keeps it for this pair of songs, Reset to Automatic drops it. Flow Experimental has no
/// presets and pages: the way it chose is named and drawn as it plays, and Another Variant goes through the others.
/// </summary>
public sealed partial class TransitionEditor
{
    public static TransitionEditor? Current { get; private set; }

    /// <summary>The deck's width: what the window leaves, 820 at most (<see cref="Fit"/>).</summary>
    private double _deckWidth = 820;
    /// <summary>300, less in a low window: the way's name, the deck and the buttons under it are seen together.</summary>
    private double _deckHeight = 300;
    private double LaneHeight => _deckHeight * 0.36;
    private double LaneTopA => _deckHeight * 0.1;
    private double LaneTopB => _deckHeight * 0.9 - LaneHeight;
    /// <summary>Each song is drawn this much wider on both sides, so it can slide while dragged.</summary>
    private double Pad => _deckWidth * 0.6;

    private static AppServices S => App.Services;

    /// <summary>As the player plays them, once that is known (<see cref="AppServices.AsPlayedAsync"/>).</summary>
    private Track _a, _b;
    /// <summary>Both songs as playback plans with them; null until they are measured.</summary>
    private FlowPair? _songs;
    private FlowInfo? InfoA => _songs?.A;
    private FlowInfo? InfoB => _songs?.B;
    private FlowWaveforms? _wavesA;
    private FlowWaveforms? _wavesB;
    private TransitionChoice _choice;
    /// <summary>What was picked with the other Flow, for the way back.</summary>
    private TransitionChoice? _other;
    /// <summary>The way kept for these songs when the editor opened.</summary>
    private readonly FlowBlend? _keptBlend;
    private FlowPlan? _plan;
    private FlowPlan? _auto;
    private bool _measured;
    private TransitionPage _page = TransitionPage.Volume;
    /// <summary>The page whose curves are being drawn by hand in the deck (Customize).</summary>
    private TransitionPage? _editing;

    private readonly ContentDialog _dialog;
    private readonly StackPanel _root = new() { Spacing = 10 };
    private readonly TextBlock _headerA = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _headerB = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Grid _deck = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Canvas _back = new() { IsHitTestVisible = false };
    private readonly Canvas _laneA = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Canvas _laneB = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TranslateTransform _slideA = new();
    private readonly TranslateTransform _slideB = new();
    private readonly Canvas _over = new() { IsHitTestVisible = false };
    private readonly Rectangle _playhead = new() { Width = 3, Visibility = Visibility.Collapsed, RadiusX = 1.5, RadiusY = 1.5 };
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxWidth = 520, TextAlignment = TextAlignment.Center };
    private readonly FlowPanel _presets = new() { Spacing = 8, LineSpacing = 8 };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap, Style = Ui.Style("CaptionTextBlockStyle"), Opacity = 0.8 };
    private readonly SelectorBar _tabs = new();
    private readonly StackPanel _pagePanel = new() { Spacing = 8, MinHeight = 250 };
    private readonly SelectorBar _versions = new() { Margin = new Thickness(-12, -8, 0, -4) };
    /// <summary>What belongs to one Flow only.</summary>
    private readonly StackPanel _classicPart = new() { Spacing = 10 };
    private readonly StackPanel _experimentalPart = new() { Spacing = 10 };
    private readonly Button _previewButton = new() { Width = 40, Height = 36, Padding = new Thickness(0) };
    /// <summary>The self-test's Save or Reset (it closes the dialog itself).</summary>
    private ContentDialogResult? _forced;
    /// <summary>While the editor is open only its preview is heard; the music goes on when it closes.</summary>
    private readonly MusicRest _rest;
    /// <summary>Another device played when the editor opened.</summary>
    private bool _playedElsewhere;

    private TransitionEditor(Track a, Track b, TransitionChoice choice)
    {
        _a = a;
        _b = b;
        // A style someone picked, and what was moved before there were two Flows, play as Flow Classic, whichever is on.
        if (S.Flow.TasteFor(choice) is null ? S.Flow.Version == FlowVersion.Experimental : choice is not { Style: TransitionStyle.Auto, Mix: null })
            choice = choice with { Version = FlowVersion.Classic };
        _choice = choice;
        _keptBlend = choice.Blend;
        _rest = new MusicRest(S.Player, StopPreview);
        _dialog = new ContentDialog
        {
            Title = T("Edit Transition"),
            Content = new ScrollViewer { Content = _root, Padding = new Thickness(0, 0, 14, 0), Margin = new Thickness(0, 0, -14, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
            PrimaryButtonText = T("Save"),
            SecondaryButtonText = T("Reset to Automatic"),
            CloseButtonText = T("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        _dialog.Resources["ContentDialogMaxWidth"] = 900.0;
        _dialog.Resources["ContentDialogMaxHeight"] = 1000.0;
        // In a narrow window the button's text takes two lines, else its end is cut off.
        _dialog.SecondaryButtonStyle = new Style(typeof(Button)) { BasedOn = Ui.Style("DefaultButtonStyle") };
        _dialog.SecondaryButtonStyle.Setters.Add(new Setter(ContentControl.ContentTemplateProperty, Microsoft.UI.Xaml.Markup.XamlReader.Load(
            """<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><TextBlock Text="{Binding}" TextWrapping="Wrap" TextAlignment="Center" /></DataTemplate>""")));
        AutomationProperties.SetAutomationId(_dialog, "TransitionEditor");
        // Not before: it may wait for another dialog to close.
        _dialog.Opened += (_, _) =>
        {
            if (_closed.IsCancellationRequested) return;
            var plays = S.Player.IsPlaying;
            _playedElsewhere = S.Hub.PlaysElsewhere;
            _rest.Begin();
            Log.Info($"flow: transition editor open, the music {(!plays ? "didn't play" : S.Player.IsPlaying ? "plays on (in sync)" : "rests")}");
        };
    }

    /// <summary>Opens the editor for <paramref name="from"/> into <paramref name="to"/>; <paramref name="changed"/> runs
    /// after Save or Reset.</summary>
    public static async Task ShowAsync(Track from, Track to, PlaybackContext? context, Action? changed = null)
    {
        var flow = S.Flow;
        var (a, b) = (MediaPlaybackEngine.FlowId(from), MediaPlaybackEngine.FlowId(to));
        var choice = flow.TransitionBetween(a, b)
            ?? (flow.ResolvedTransition(a, b, context) ?? (flow.Version == FlowVersion.Experimental ? new TransitionChoice() : flow.FlowDefault)) with { OutShift = 0, InShift = 0 };
        var editor = new TransitionEditor(from, to, choice);
        Current = editor;
        try
        {
            editor.Build();
            ShellPage.Current.SizeChanged += editor.Shell_SizeChanged;
            var showing = Dialogs.ShowAsync(editor._dialog);
            // Not waited for: closed before the waveforms are there, the preview ends and Save counts at once.
            _ = editor.MeasureAsync();
            var result = await showing;
            if (editor._forced is { } forced) result = forced;
            editor.StopPreview();
            if (result == ContentDialogResult.Primary)
            {
                var kept = editor.Kept;
                flow.SetTransition(kept, a, b);
                var mix = editor._choice.Mix is { } m ? $", parts {m.Volume}/{m.EQ}/{m.Filter}/{m.Effect}{((m.CustomVolume ?? m.CustomEQ ?? m.CustomFilter) is null ? "" : " (custom curves)")}" : "";
                Log.Info($"flow: transition saved for {from.Title} → {to.Title}: {(kept.Version == FlowVersion.Experimental ? "experimental " + (kept.Blend?.RawValue() ?? "any way") : editor._choice.Style.RawValue())}, {(editor._choice.IsAutomaticLength ? "automatic length" : editor._choice.Beats + " beats")}, shifts {editor._choice.OutShift}/{editor._choice.InShift}{mix}");
                changed?.Invoke();
            }
            else if (result == ContentDialogResult.Secondary)
            {
                flow.SetTransition(null, a, b);
                Log.Info($"flow: transition for {from.Title} → {to.Title} back to automatic");
                changed?.Invoke();
            }
        }
        finally
        {
            try
            {
                ShellPage.Current.SizeChanged -= editor.Shell_SizeChanged;
                editor.StopPreview();
                editor.CloseSongs();
            }
            finally
            {
                if (Current == editor) Current = null;
                // Whatever else went wrong. Music the listener started on another device meanwhile would be paused by this.
                editor._rest.End(stays: S.Hub.PlaysElsewhere && !editor._playedElsewhere);
            }
        }
    }

    // MARK: Layout

    /// <summary>As wide and high as the window allows: its edge, the dialog's own padding and the scroll bar taken off.</summary>
    private void Fit()
    {
        _deckWidth = Math.Clamp(ShellPage.Current.ActualWidth - 100, 300, 820);
        _root.Width = _deck.Width = _back.Width = _over.Width = _deckWidth;
        _laneA.Width = _laneB.Width = _deckWidth + 2 * Pad;
        _deckHeight = Math.Clamp(ShellPage.Current.ActualHeight - 440, 200, 300);
        _deck.Height = _back.Height = _over.Height = _laneA.Height = _laneB.Height = _deckHeight;
        _playhead.Height = _deckHeight - 8;
        _slideA.X = _slideB.X = -Pad;
        _deck.Clip = new RectangleGeometry { Rect = new Rect(0, 0, _deckWidth, _deckHeight) };
        // Where some ways' sentences take two lines all get them: Another Variant stays under the pointer.
        _wayDetail.MinHeight = _deckWidth < 760 ? 38 : 0;
    }

    private void Shell_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var size = (_deckWidth, _deckHeight);
        EndDrag();
        Fit();
        if (size == (_deckWidth, _deckHeight)) return;
        DrawLanes();
        DrawOverlay();
        DrawStrips();
    }

    private void Build()
    {
        Fit();
        foreach (var (version, text) in new[] { (FlowVersion.Classic, "Classic"), (FlowVersion.Experimental, "Experimental") })
        {
            var item = new SelectorBarItem { Text = text, Tag = version };
            AutomationProperties.SetAutomationId(item, "TransitionFlow-" + version);
            _versions.Items.Add(item);
            if (version == Version) _versions.SelectedItem = item;
        }
        AutomationProperties.SetName(_versions, T("Flow Version"));
        _versions.SelectionChanged += (_, _) =>
        {
            if (_versions.SelectedItem?.Tag is FlowVersion picked) Switch(picked);
        };
        _root.Children.Add(_versions);
        // Above the deck: in a small window it and Another Variant can be seen together.
        _root.Children.Add(BuildWay());
        // The first song, with the preview button on the right.
        var top = new Grid { ColumnSpacing = 10 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _headerA.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_headerA);
        _previewButton.Click += (_, _) =>
        {
            if (_preview is null) _ = StartPreviewAsync();
            else StopPreview();
        };
        AutomationProperties.SetAutomationId(_previewButton, "TransitionPreview");
        SetPreviewButton(false);
        Grid.SetColumn(_previewButton, 1);
        top.Children.Add(_previewButton);
        _root.Children.Add(top);

        // The deck: dark like the iPhone's, whatever the theme.
        _laneA.RenderTransform = _slideA;
        _laneB.RenderTransform = _slideB;
        _deck.Children.Add(_back);
        _deck.Children.Add(_laneA);
        _deck.Children.Add(_laneB);
        _deck.Children.Add(_over);
        _deck.Children.Add(_status);
        _deck.PointerPressed += Deck_PointerPressed;
        _deck.PointerMoved += Deck_PointerMoved;
        _deck.PointerReleased += Deck_PointerReleased;
        _deck.PointerCaptureLost += (_, _) => EndDrag();
        var frame = new Border
        {
            Child = _deck,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 20, 20, 22)),
            RequestedTheme = ElementTheme.Dark,
        };
        AutomationProperties.SetName(frame, T("Drag the upper song to move where the transition starts in it, the lower one to move where the next song comes in."));
        AutomationProperties.SetAutomationId(frame, "TransitionDeck");
        _root.Children.Add(frame);
        _root.Children.Add(_headerB);
        _root.Children.Add(BuildAgain());

        _root.Children.Add(_classicPart);
        _root.Children.Add(_experimentalPart);
        BuildExperimental();
        _classicPart.Children.Add(Section(T("Presets")));
        _classicPart.Children.Add(_presets);
        _classicPart.Children.Add(_detail);

        foreach (var page in Enum.GetValues<TransitionPage>())
        {
            var item = new SelectorBarItem { Text = PageTitle(page), Tag = page };
            AutomationProperties.SetAutomationId(item, "TransitionPage-" + page);
            _tabs.Items.Add(item);
        }
        _tabs.SelectedItem = _tabs.Items[0];
        _tabs.SelectionChanged += (_, _) =>
        {
            if (_tabs.SelectedItem?.Tag is TransitionPage p && p != _page)
            {
                _page = p;
                if (_editing is not null && _editing != p) _editing = null;
                Refresh();
            }
        };
        _classicPart.Children.Add(_tabs);
        _classicPart.Children.Add(_pagePanel);
        Refresh();
    }

    private static TextBlock Section(string text) => new() { Text = text, Style = Ui.Style("BodyStrongTextBlockStyle"), Margin = new Thickness(0, 6, 0, -2) };

    private static string PageTitle(TransitionPage page) => page switch
    {
        TransitionPage.Volume => T("Volume"),
        TransitionPage.EQ => T("EQ"),
        TransitionPage.Filter => T("Filter"),
        TransitionPage.Effect => T("Effect"),
        _ => T("Timing"),
    };

    private static Windows.UI.Color Rgb(double r, double g, double b, double a = 1) =>
        Windows.UI.Color.FromArgb((byte)Math.Round(a * 255), (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));

    private static readonly Windows.UI.Color VolumeColor = Rgb(0.25, 0.71, 0.91);
    private static readonly Windows.UI.Color EqColor = Rgb(0.95, 0.76, 0.19);
    private static readonly Windows.UI.Color FilterColor = Rgb(0.93, 0.5, 0.88);
    private static readonly Windows.UI.Color EffectColor = Rgb(0.62, 0.5, 1);
    private static readonly (Windows.UI.Color Full, Windows.UI.Color Low) ColorsA = (Rgb(0.17, 0.29, 0.95), Rgb(0.55, 0.33, 0.16));
    private static readonly (Windows.UI.Color Full, Windows.UI.Color Low) ColorsB = (Rgb(0.89, 0.58, 0.24), Rgb(0.55, 0.33, 0.13));

    private static Windows.UI.Color PageColor(TransitionPage page) => page switch
    {
        TransitionPage.EQ => EqColor,
        TransitionPage.Filter => FilterColor,
        TransitionPage.Effect => EffectColor,
        _ => VolumeColor,
    };

    private static SolidColorBrush Solid(Windows.UI.Color c, double opacity = 1) => new(c) { Opacity = opacity };

    // MARK: Measuring and planning

    private async Task MeasureAsync()
    {
        try
        {
            await MeasureAsync(_closed.Token);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Log.Error("flow: couldn't measure the songs for the editor", e);
        }
    }

    private async Task MeasureAsync(CancellationToken closed)
    {
        var recent = FlowPair.LastPlayed(_a, _b);
        var analyzer = S.FlowAnalyzer;
        var (playsA, playsB) = (S.AsPlayedAsync(_a), S.AsPlayedAsync(_b));
        var (foundA, foundB) = (await playsA, await playsB);
        closed.ThrowIfCancellationRequested();
        (_a, _b) = (foundA ?? _a, foundB ?? _b);
        var a = foundA is null ? Task.FromResult<FlowInfo?>(null) : analyzer.InfoAsync(_a, detailed: true);
        var b = foundB is null ? Task.FromResult<FlowInfo?>(null) : analyzer.InfoAsync(_b, detailed: true);
        var (infoA, infoB) = (await a, await b);
        closed.ThrowIfCancellationRequested();
        _songs = infoA is null || infoB is null ? null : S.Engine.PairFor(_a, _b, infoA, infoB) with { Recent = recent };
        _measured = true;
        Replan();
        Refresh();
        // Nor is the wrong recording drawn.
        var wa = foundA is null ? Task.FromResult<FlowWaveforms?>(null) : analyzer.WaveformsAsync(_a, closed);
        var wb = foundB is null ? Task.FromResult<FlowWaveforms?>(null) : analyzer.WaveformsAsync(_b, closed);
        _wavesA = await wa;
        _wavesB = await wb;
        closed.ThrowIfCancellationRequested();
        DrawLanes();
    }

    /// <summary>Without a steady beat in the ending song there's nothing to line up: the songs crossfade, and lengths
    /// and moves count half seconds.</summary>
    private bool NoBeat => InfoA?.Tail is not { IsTrusted: true };

    private void Replan()
    {
        if (_songs is not { End: > 0 } songs) { _plan = _auto = null; return; }
        _plan = songs.Plan(_choice);
        // What a move is counted from.
        _auto = songs.Plan(_choice with { OutShift = 0, InShift = 0 }, varied: false) ?? _plan;
    }

    private void Change(TransitionChoice choice)
    {
        if (choice == _choice) return;
        _choice = choice;
        Replan();
        Refresh();
        RestartPreview();
    }

    /// <summary>Moves a song by whole steps (beats, or half seconds); what the plan allows is what's kept, so a move past
    /// the song's end stops there.</summary>
    private void Shift(int outDelta = 0, int inDelta = 0, TransitionChoice? from = null)
    {
        if (_songs is not { } songs) return;
        var start = from ?? _choice;
        var wanted = start with { OutShift = start.OutShift + outDelta, InShift = start.InShift + inDelta };
        // Moved, the songs still go together this way.
        if (Experimental && _plan?.Score is { } score) wanted = wanted with { Blend = score.Blend };
        var plan = songs.Plan(wanted, varied: false);
        var auto = songs.Plan(wanted with { OutShift = 0, InShift = 0 }, varied: false);
        if (plan is null || auto is null) { Refresh(); return; }
        // The shifts as they came out (clamped): counted from the automatic plan.
        var effective = wanted with
        {
            OutShift = (int)Math.Round((plan.OutStart - auto.OutStart) / OutUnit),
            InShift = (int)Math.Round((plan.InStart - auto.InStart) / InUnit),
        };
        if (effective == _choice) { Refresh(); return; }
        _choice = effective;
        (_plan, _auto) = (plan, auto);
        Refresh();
        RestartPreview();
    }

    /// <summary>One step of a move, in each song's own time.</summary>
    private double OutUnit => Experimental ? _plan?.Beat ?? 0.5 : NoBeat ? 0.5 * RateA : InfoA!.Tail!.Period;
    private double InUnit =>
        Experimental ? InfoB?.Intro is { } gx && (gx.IsTrusted || gx.Energy.Length >= 8) ? gx.Period : OutUnit / RateA * RateB
        : NoBeat ? 0.5 * RateB : InfoB?.Intro is { IsTrusted: true } gb ? gb.Period : InfoA!.Tail!.Period / RateA * RateB;

    /// <summary>The songs' own tempos.</summary>
    private double RateA => _songs?.RateA ?? 1;
    private double RateB => _songs?.RateB ?? 1;
    /// <summary>How long a plan is to listen to (s).</summary>
    private double Heard(FlowPlan plan) => plan.Length / RateA;

    /// <summary>The parts as the pages show them: picked, else what the plan (the style) does.</summary>
    private TransitionMix Mix => _choice.Mix ?? _plan?.Parts ?? TransitionMix.Of(_choice.Style);

    /// <summary>A part changed: the transition is kept part by part from now on (Custom).</summary>
    private void SetMix(Func<TransitionMix, TransitionMix> change)
    {
        _editing = null;
        var style = _choice.Style == TransitionStyle.Auto ? TransitionStyle.Blend : _choice.Style;
        Change(_choice with { Style = style, Mix = change(Mix) });
    }

    /// <summary>Customize: the page's curves become points to drag in the deck, starting from what the preset does.</summary>
    private void Customize(TransitionPage part)
    {
        if (_plan is not { } plan) return;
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
        if (_choice.Mix != mix || _choice.Style != style) Change(_choice with { Style = style, Mix = mix });
        else Refresh();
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

    // MARK: Refreshing

    private void Refresh()
    {
        _headerA.Inlines.Clear();
        _headerA.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = _a.DisplayTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (Tempo(InfoA?.Tail ?? InfoA?.Intro) is { } ta) _headerA.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "   " + ta, Foreground = Solid(Colors.Gray) });
        _headerB.Inlines.Clear();
        _headerB.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = _b.DisplayTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (Tempo(InfoB?.Intro ?? InfoB?.Tail) is { } tb) _headerB.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "   " + tb, Foreground = Solid(Colors.Gray) });
        _previewButton.IsEnabled = _again.IsEnabled = _plan is not null;
        _classicPart.Visibility = Experimental ? Visibility.Collapsed : Visibility.Visible;
        _wayPart.Visibility = Experimental && (_plan is not null || !_measured) ? Visibility.Visible : Visibility.Collapsed;
        _experimentalPart.Visibility = _another.Visibility = _variant.Visibility = Experimental ? Visibility.Visible : Visibility.Collapsed;
        if (Experimental)
        {
            RefreshExperimental();
        }
        else
        {
            RefreshPresets();
            RefreshPage();
        }
        DrawLanes();
        DrawOverlay();
    }

    private static string? Tempo(BeatGrid? grid) => grid is { IsTrusted: true } g ? FlowText.Bpm(g.Bpm) : grid is null ? null : T("No steady beat");

    private void RefreshPresets()
    {
        _presets.Children.Clear();
        if (_choice.Mix is not null)
        {
            var custom = new ToggleButton { IsChecked = true, IsHitTestVisible = false, Padding = new Thickness(14, 6, 14, 7), CornerRadius = new CornerRadius(10) };
            custom.Content = Labeled("\uE9E9", T("Custom"));
            _presets.Children.Add(custom);
        }
        foreach (var style in TransitionStyles.All)
        {
            var s = style;
            var picked = _choice.Style == s && _choice.Mix is null;
            var chip = new ToggleButton { IsChecked = picked, Padding = new Thickness(14, 6, 14, 7), CornerRadius = new CornerRadius(10), Content = FlowText.Title(s) };
            AutomationProperties.SetAutomationId(chip, "TransitionStyle-" + s.RawValue());
            chip.Click += (_, _) => PickPreset(s);
            _presets.Children.Add(chip);
        }
        _detail.Text = _choice.Mix is not null ? T("Your own mix of volume, EQ, filter and effect.")
            : _choice.Style == TransitionStyle.Auto && _plan is { Recipe: { } recipe } plan ? $"{FlowText.Detail(_choice.Style)}\n{F("Here: {0}", $"{Named(plan, recipe)}. {FlowText.Detail(recipe)}")}"
            : FlowText.Detail(_choice.Style);
    }

    /// <summary>"Dive · 2 s", as the queue and the player announce it (a cut has no length).</summary>
    private string Named(FlowPlan plan, FlowRecipe recipe) =>
        Heard(plan) >= 0.5 && recipe != FlowRecipe.Cut ? $"{FlowText.Title(recipe)} · {FlowText.Seconds(Heard(plan))}" : FlowText.Title(recipe);

    /// <summary>A preset: its style as it comes; the automatic one picks the length too (other styles keep it).</summary>
    private void PickPreset(TransitionStyle style)
    {
        _editing = null;
        Change(_choice with { Style = style, Mix = null, Beats = style == TransitionStyle.Auto ? TransitionChoice.AutomaticBeats : _choice.Beats });
        RefreshPresets();
    }

    private static StackPanel Labeled(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 7,
        Children = { new FontIcon { Glyph = glyph, FontSize = 13 }, new TextBlock { Text = text } },
    };

    /// <summary>The pages' title rows, with and without Customize: the page below keeps its place.</summary>
    private const double TitleHeight = 34;

    private void RefreshPage()
    {
        _pagePanel.Children.Clear();
        if (_tabs.SelectedItem?.Tag is not TransitionPage shown || shown != _page)
            _tabs.SelectedItem = _tabs.Items.First(i => (TransitionPage)i.Tag == _page);
        if (_page == TransitionPage.Timing) { TimingPage(); return; }
        var mix = Mix;
        var locked = _choice.Style == TransitionStyle.Cut && _choice.Mix is null;
        var custom = Curves(mix, _page) is not null;
        var editing = _editing == _page;

        // Title row: the page's color, its name, Customize / Done.
        var row = new Grid { ColumnSpacing = 10, MinHeight = TitleHeight };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = Solid(PageColor(_page)), VerticalAlignment = VerticalAlignment.Center });
        var title = new TextBlock { Text = PageTitle(_page), Style = Ui.Style("SubtitleTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        row.Children.Add(title);
        if (_page != TransitionPage.Effect && !locked)
        {
            var button = new Button { Content = editing ? T("Done") : T("Customize") };
            if (editing) button.Style = Ui.Style("AccentButtonStyle");
            AutomationProperties.SetAutomationId(button, "TransitionCustomize");
            button.Click += (_, _) =>
            {
                if (_editing == _page) { _editing = null; Refresh(); }
                else Customize(_page);
            };
            Grid.SetColumn(button, 2);
            row.Children.Add(button);
        }
        _pagePanel.Children.Add(row);

        if (locked)
        {
            _pagePanel.Children.Add(new TextBlock { Text = T("A cut has no overlap to shape."), Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
            return;
        }
        if (editing)
            _pagePanel.Children.Add(new TextBlock { Text = T("Drag the points in the box: the upper line is this song, the lower one the next. Click the box to add a point, click a point (or right-click it) to remove it."), Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        if (_page != TransitionPage.Volume && _page != TransitionPage.Timing && !FlowHost.EffectsAvailable)
            _pagePanel.Children.Add(new TextBlock { Text = T("Filters and echo aren't available on this PC: only the volume part plays."), Opacity = 0.75, TextWrapping = TextWrapping.Wrap });

        // The ways to do this part, two columns.
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var options = new List<(string Title, bool Picked, Func<TransitionMix, TransitionMix> Apply, string Id)>();
        if (custom) options.Add((T("Custom"), true, m => m, "custom"));
        switch (_page)
        {
            case TransitionPage.Volume:
                foreach (var v in Enum.GetValues<MixVolume>())
                    options.Add((MixTitle(v), !custom && mix.Volume == v, m => m with { Volume = v, CustomVolume = null }, v.ToString()));
                break;
            case TransitionPage.EQ:
                foreach (var v in Enum.GetValues<MixEQ>())
                    options.Add((MixTitle(v), !custom && mix.EQ == v, m => m with { EQ = v, CustomEQ = null }, v.ToString()));
                break;
            case TransitionPage.Filter:
                foreach (var v in Enum.GetValues<MixFilter>())
                    options.Add((MixTitle(v), !custom && mix.Filter == v, m => m with { Filter = v, CustomFilter = null }, v.ToString()));
                break;
            case TransitionPage.Effect:
                foreach (var v in Enum.GetValues<MixEffect>())
                    options.Add((MixTitle(v), mix.Effect == v, m => m with { Effect = v }, v.ToString()));
                break;
        }
        for (var i = 0; i < options.Count; i++)
        {
            var (text, picked, apply, id) = options[i];
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var option = new ToggleButton
            {
                IsChecked = picked,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 9),
                Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
            };
            AutomationProperties.SetAutomationId(option, $"TransitionMix-{_page}-{id}");
            option.Click += (_, _) =>
            {
                if (id == "custom") { option.IsChecked = true; return; }
                SetMix(apply);
            };
            Grid.SetRow(option, i / 2);
            Grid.SetColumn(option, i % 2);
            grid.Children.Add(option);
        }
        _pagePanel.Children.Add(grid);
    }

    private void TimingPage()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, MinHeight = TitleHeight };
        row.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = Appearance.ThemeBrush("TextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = T("Timing"), Style = Ui.Style("SubtitleTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        _pagePanel.Children.Add(row);

        // Length.
        var lengths = new FlowPanel { Spacing = 6, LineSpacing = 6 };
        var beat = _plan?.Beat is { } b && !NoBeat ? b / RateA : 0.5;
        // What Flow picks for these two songs (also while another length is picked, so it can be compared).
        var picked = _choice.IsAutomaticLength || _songs is null ? _plan : _songs.Plan(_choice with { Beats = TransitionChoice.AutomaticBeats });
        foreach (var beats in TransitionChoice.LengthOptions)
        {
            var n = beats;
            var auto = n == TransitionChoice.AutomaticBeats;
            var seconds = (n * beat).ToString("0.0", CultureInfo.CurrentCulture);
            var button = new ToggleButton
            {
                IsChecked = auto ? _choice.IsAutomaticLength : n == _choice.Beats,
                IsEnabled = _choice.Style != TransitionStyle.Cut,
                MinWidth = auto ? 0 : 110,
                // Automatic: with what Flow picked for these two songs.
                Content = auto ? (picked is not { } p || _choice.Style == TransitionStyle.Cut ? T("Automatic")
                        : NoBeat ? $"{T("Automatic")} · {LengthText(p)}"
                        : $"{T("Automatic")} · {FlowText.Beats(p.Beats)} · {F("{0} s", Heard(p).ToString("0.0", CultureInfo.CurrentCulture))}")
                    : NoBeat && InfoA is not null ? F("{0} s", seconds) : $"{FlowText.Beats(n)} · {F("{0} s", seconds)}",
            };
            AutomationProperties.SetAutomationId(button, auto ? "TransitionBeats-auto" : "TransitionBeats-" + n);
            button.Click += (_, _) =>
            {
                // A toggle button unchecks itself on a second click: the picked one stays picked.
                button.IsChecked = true;
                Change(_choice with { Beats = n });
            };
            lengths.Children.Add(button);
        }
        _pagePanel.Children.Add(Caption(T("Length")));
        _pagePanel.Children.Add(lengths);

        // Tempo.
        _pagePanel.Children.Add(Caption(T("Tempo")));
        _pagePanel.Children.Add(new TextBlock { Text = TempoText(), TextWrapping = TextWrapping.Wrap });
        _pagePanel.Children.Add(new TextBlock { Text = WhereText(), TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        var (nudges, reset) = Nudges("");
        reset.IsEnabled = IsMoved;
        _pagePanel.Children.Add(nudges);
        _pagePanel.Children.Add(new TextBlock
        {
            Text = T("Drag a song sideways to move it, the right edge of the box to change how long they play together."),
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });
    }

    private bool IsMoved => _choice.OutShift != 0 || _choice.InShift != 0;

    /// <summary>Moving with buttons too (keyboard, and exact steps).</summary>
    private (FlowPanel Panel, Button Reset) Nudges(string id)
    {
        var nudges = new FlowPanel { Spacing = 24, LineSpacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        static StackPanel Pair(params UIElement[] parts)
        {
            var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var part in parts) pair.Children.Add(part);
            return pair;
        }
        nudges.Children.Add(Pair(Caption(T("Ending song")), Nudge("\uE76B", T("Earlier"), () => Shift(outDelta: -1), id + "TransitionOutEarlier"),
            Nudge("\uE76C", T("Later"), () => Shift(outDelta: 1), id + "TransitionOutLater")));
        nudges.Children.Add(Pair(Caption(T("Next song")), Nudge("\uE76B", T("Earlier"), () => Shift(inDelta: -1), id + "TransitionInEarlier"),
            Nudge("\uE76C", T("Later"), () => Shift(inDelta: 1), id + "TransitionInLater")));
        var reset = new Button { Content = T("Reset Positions") };
        AutomationProperties.SetAutomationId(reset, id + "TransitionResetPositions");
        reset.Click += (_, _) => Change(_choice with { OutShift = 0, InShift = 0 });
        nudges.Children.Add(reset);
        return (nudges, reset);
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Style = Ui.Style("CaptionTextBlockStyle"),
        Opacity = 0.75,
    };

    /// <summary>A plan's length as the timing page counts it: beats, or seconds when the songs just crossfade.</summary>
    private string LengthText(FlowPlan plan) => NoBeat
        ? F("{0} s", Heard(plan).ToString("0.0", CultureInfo.CurrentCulture))
        : FlowText.Beats(plan.Beats);

    private static Button Nudge(string glyph, string name, Action run, string id)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(10, 6, 10, 6) };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    private string TempoText()
    {
        if (InfoA is null || InfoB is null) return T("Measuring the beat…");
        if (NoBeat || _plan is null) return T("No steady beat: the songs crossfade.");
        // Against the tempo the next song has of its own.
        var rate = _plan.Rate / RateB;
        if (Math.Abs(rate - 1) < 0.0005) return T("No tempo bend: the next song plays at its own tempo.");
        var percent = (rate * 100).ToString("0.0", CultureInfo.CurrentCulture);
        var bend = ((rate - 1) * 100).ToString("+0.0;−0.0", CultureInfo.CurrentCulture);
        return F("Tempo bend: the next song plays at {0} % ({1} %) to match, then goes back to its own tempo.", percent, bend);
    }

    private string WhereText()
    {
        if (_plan is not { } p) return "";
        var text = F("Starts at {0} in {1}; {2} comes in from {3}. Lasts {4} s.", Clock(p.OutStart), _a.DisplayTitle, _b.DisplayTitle, Clock(p.InStart),
            Heard(p).ToString("0.0", CultureInfo.CurrentCulture));
        if (IsMoved)
            text += " " + (NoBeat || Experimental && _plan.Style != TransitionStyle.Blend
                ? F("Moved by {0} s and {1} s.", (_choice.OutShift * OutUnit / RateA).ToString("+0.0;−0.0", CultureInfo.CurrentCulture), (_choice.InShift * InUnit / RateB).ToString("+0.0;−0.0", CultureInfo.CurrentCulture))
                : F("Moved by {0} and {1} beats.", new Counted(_choice.OutShift, _choice.OutShift.ToString("+0;−0", CultureInfo.CurrentCulture)), new Counted(_choice.InShift, _choice.InShift.ToString("+0;−0", CultureInfo.CurrentCulture))));
        return text;
    }

    private static string Clock(double seconds)
    {
        var m = (int)(seconds / 60);
        return $"{m}:{(seconds - m * 60).ToString("00.0", CultureInfo.CurrentCulture)}";
    }

    internal static string MixTitle(MixVolume v) => v switch
    {
        MixVolume.Seamless => T("Seamless Crossfade"),
        MixVolume.Even => T("Even Crossfade"),
        MixVolume.Overlap => T("Overlap"),
        MixVolume.Linear => T("Fade In and Out"),
        MixVolume.HardIn => T("Hard In, Fade Out"),
        MixVolume.HardOut => T("Fade In, Hard Out"),
        MixVolume.EarlyLate => T("Next Song Early, This One Late"),
        _ => T("Quick In"),
    };

    internal static string MixTitle(MixEQ v) => v switch
    {
        MixEQ.None => T("None"),
        MixEQ.SwapMiddle => T("Bass Swap in the Middle"),
        MixEQ.SwapEnd => T("Bass Swap at the End"),
        MixEQ.SwapStart => T("Bass Swap at the Start"),
        MixEQ.Gradual => T("Three-Band Handover"),
        _ => T("Quick Bass Cut"),
    };

    internal static string MixTitle(MixFilter v) => v switch
    {
        MixFilter.None => T("None"),
        MixFilter.LowPassOut => T("Low-Pass Out"),
        MixFilter.LowPassIn => T("Low-Pass In"),
        MixFilter.LowPassBoth => T("Low-Pass In and Out"),
        MixFilter.HighPassOut => T("High-Pass Out"),
        MixFilter.HighPassIn => T("High-Pass In"),
        MixFilter.LowPassOutHighPassIn => T("Low-Pass Out, High-Pass In"),
        MixFilter.LowPassInHighPassOut => T("Low-Pass In, High-Pass Out"),
        _ => T("Close the Highs at the End"),
    };

    internal static string MixTitle(MixEffect v) => v switch { MixEffect.Echo => T("Echo Out"), MixEffect.Trail => T("Trail Off"), _ => T("None") };

    // MARK: The deck's geometry

    /// <summary>Points per second: the box takes about 60 % of the width, at least 3 s of each song shows beside it.</summary>
    private double ScaleFor(FlowPlan plan) => _deckWidth / Math.Max(1, Math.Max(plan.Length / 0.6, plan.Length + 6));

    /// <summary>Seconds of each song shown beside the box: the preview plays them, no more.</summary>
    private static double Margin(FlowPlan plan) => (Math.Max(plan.Length / 0.6, plan.Length + 6) - plan.Length) / 2;

    private double Scale => _drag?.Scale ?? (_plan is { } p ? ScaleFor(p) : 1);

    /// <summary>x in the deck of a time in the first song.</summary>
    private double X(double t)
    {
        var plan = _plan!;
        return _deckWidth / 2 + (t - plan.OutStart - plan.Length / 2) * Scale;
    }

    private Rect Box
    {
        get
        {
            var plan = _plan!;
            var left = X(plan.OutStart);
            var right = Math.Max(X(plan.OutEnd), left + 6);
            return new Rect(left, 0, right - left, _deckHeight);
        }
    }

    // MARK: Drawing

    /// <summary>Both songs, their beats behind them; drawn wider than the deck (by <see cref="Pad"/>) and slid into
    /// place, so a dragged song can glide.</summary>
    private void DrawLanes()
    {
        _laneA.Children.Clear();
        _laneB.Children.Clear();
        _status.Text = !_measured ? T("Measuring the beat…")
            : _plan is null ? T("These two songs can't be measured right now (offline, or the service didn't give the audio).") : "";
        _status.Visibility = _status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_plan is not { } plan || InfoA is null || InfoB is null) return;
        var scale = Scale;
        var box = Box;
        var laneA = new Rect(0, LaneTopA, _deckWidth, LaneHeight);
        var laneB = new Rect(0, LaneTopB, _deckWidth, LaneHeight);

        if (InfoA.Tail is { } gridA)
            BeatLines(_laneA, gridA, laneA, k => X(gridA.TimeOfBeat(k)));
        if (_wavesA?.Tail is { } waveA)
            Wave(_laneA, waveA, laneA, ColorsA, px => plan.OutStart + plan.Length / 2 + (px - _deckWidth / 2) / scale, px => px > box.Right);
        else if (InfoA.Tail is { } g)
            BeatBars(_laneA, g, laneA, ColorsA.Full, k => X(g.TimeOfBeat(k)), px => px > box.Right);

        double PlaceB(double t) => X(plan.OutStart + (t - plan.InStart) / plan.Rate * RateA);
        if (InfoB.Intro is { } gridB)
            BeatLines(_laneB, gridB, laneB, k => PlaceB(gridB.TimeOfBeat(k)));
        if (_wavesB?.Intro is { } waveB)
            Wave(_laneB, waveB, laneB, ColorsB, px => plan.InStart + (px - box.Left) / scale / RateA * plan.Rate, px => px < box.Left);
        else if (InfoB.Intro is { } g)
            BeatBars(_laneB, g, laneB, ColorsB.Full, k => PlaceB(g.TimeOfBeat(k)), px => px < box.Left);
    }

    /// <summary>The song's beats as thin lines, the first beat of each bar brighter and taller.</summary>
    private void BeatLines(Canvas lane, BeatGrid grid, Rect area, Func<int, double> x)
    {
        double x0 = x(0), step = x(1) - x0;
        if (!double.IsFinite(step) || Math.Abs(step) < 3) return;
        var first = (int)Math.Floor((-Pad - x0) / step) - 1;
        var last = (int)Math.Ceiling((_deckWidth + Pad - x0) / step) + 1;
        if (Math.Abs(last - first) > 2000) return;
        PathGeometry beats = new(), bars = new();
        for (var k = Math.Min(first, last); k <= Math.Max(first, last); k++)
        {
            var px = x(k);
            if (px < -Pad || px > _deckWidth + Pad) continue;
            var bar = ((k - grid.BarPhase) % 4 + 4) % 4 == 0;
            var r = bar ? new Rect(px - 0.75, area.Top - 8, 1.5, area.Height + 16) : new Rect(px - 0.5, area.Top + 4, 1, area.Height - 8);
            (bar ? bars : beats).Figures.Add(RectFigure(r));
        }
        lane.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = beats, Fill = Solid(Colors.White, 0.09), RenderTransform = new TranslateTransform { X = Pad } });
        lane.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = bars, Fill = Solid(Colors.White, 0.22), RenderTransform = new TranslateTransform { X = Pad } });
    }

    private static PathFigure RectFigure(Rect r)
    {
        var figure = new PathFigure { StartPoint = new Point(r.Left, r.Top), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new LineSegment { Point = new Point(r.Right, r.Top) });
        figure.Segments.Add(new LineSegment { Point = new Point(r.Right, r.Bottom) });
        figure.Segments.Add(new LineSegment { Point = new Point(r.Left, r.Bottom) });
        return figure;
    }

    /// <summary>One song's waveform as mirrored layers: everything in its color, the bass darker inside it, the highs as
    /// a thin bright core; faint where it isn't heard. <paramref name="time"/> gives the song time under a deck x.</summary>
    private void Wave(Canvas lane, FlowWaveform wave, Rect area, (Windows.UI.Color Full, Windows.UI.Color Low) colors,
        Func<double, double> time, Func<double, bool> faint)
    {
        const double step = 2;
        var half = area.Height / 2;
        var center = area.Top + half;
        var columns = new List<(double X, double Full, double Low, double High, bool Faint)>();
        for (var px = -Pad; px <= _deckWidth + Pad; px += step)
        {
            double t0 = time(px), t1 = time(px + step);
            double a = Math.Min(t0, t1), b = Math.Max(t0, t1);
            if (b < wave.Start || a > wave.End) continue;
            columns.Add((px, wave.Peak(wave.Full, a, b), wave.Peak(wave.Low, a, b), wave.Peak(wave.High, a, b), faint(px)));
        }
        void Layer(Func<int, double> value, Windows.UI.Color color, double faintOpacity)
        {
            PathGeometry full = new(), dim = new();
            var start = 0;
            while (start < columns.Count)
            {
                var end = start;
                while (end + 1 < columns.Count && columns[end + 1].Faint == columns[start].Faint && columns[end + 1].X - columns[end].X <= step + 0.01) end++;
                var figure = new PathFigure { StartPoint = new Point(columns[start].X, center), IsClosed = true, IsFilled = true };
                var line = new PolyLineSegment();
                for (var i = start; i <= end; i++) line.Points.Add(new Point(columns[i].X, center - Math.Max(0.5, value(i) * half)));
                for (var i = end; i >= start; i--) line.Points.Add(new Point(columns[i].X, center + Math.Max(0.5, value(i) * half)));
                figure.Segments.Add(line);
                (columns[start].Faint ? dim : full).Figures.Add(figure);
                start = end + 1;
            }
            lane.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = full, Fill = Solid(color), RenderTransform = new TranslateTransform { X = Pad } });
            lane.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = dim, Fill = Solid(color, faintOpacity), RenderTransform = new TranslateTransform { X = Pad } });
        }
        Layer(i => columns[i].Full, colors.Full, 0.28);
        Layer(i => columns[i].Low * 0.8, colors.Low, 0.3);
        Layer(i => Math.Min(columns[i].High * 1.4, columns[i].Full) * 0.35, Windows.UI.Color.FromArgb(217, 255, 255, 255), 0.25);
    }

    /// <summary>Before the waveform has loaded: the measured beats as bars.</summary>
    private void BeatBars(Canvas lane, BeatGrid grid, Rect area, Windows.UI.Color color, Func<int, double> x, Func<double, bool> faint)
    {
        if (grid.Energy.Length == 0) return;
        var loudest = Math.Max(0.0001f, grid.Energy.Max());
        PathGeometry full = new(), dim = new();
        for (var k = 0; k < grid.Energy.Length; k++)
        {
            var px = x(k);
            if (px < -Pad || px > _deckWidth + Pad) continue;
            var bar = Math.Max(2, grid.Energy[k] / loudest * area.Height);
            (faint(px) ? dim : full).Figures.Add(RectFigure(new Rect(px - 1.5, area.Top + (area.Height - bar) / 2, 3, bar)));
        }
        lane.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = full, Fill = Solid(color, 0.6), RenderTransform = new TranslateTransform { X = Pad } });
        lane.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = dim, Fill = Solid(color, 0.25), RenderTransform = new TranslateTransform { X = Pad } });
    }

    /// <summary>The box, the page's curves over it, the points being customized and the length grip.</summary>
    private void DrawOverlay()
    {
        _back.Children.Clear();
        _over.Children.Clear();
        if (_plan is not { } plan) return;
        var box = Box;
        var rect = new Rectangle { Width = box.Width, Height = box.Height, RadiusX = 14, RadiusY = 14, Fill = Solid(Colors.White, 0.085) };
        Canvas.SetLeft(rect, box.Left);
        _back.Children.Add(rect);

        if (!Experimental)
        {
            DrawCurves(plan, box);
            DrawHandles(box);
        }

        // How long it is (with "Automatic" when Flow picked it), in the box's top corner by the length grip, where the
        // ending song's curves have mostly come down.
        if (!Experimental && plan.Style != TransitionStyle.Cut)
        {
            var label = new TextBlock
            {
                Text = _choice.IsAutomaticLength ? $"{T("Automatic")} · {LengthText(plan)}" : LengthText(plan),
                Width = 240,
                TextAlignment = TextAlignment.Right,
                FontSize = 11,
                Foreground = Solid(Colors.White, 0.65),
            };
            AutomationProperties.SetAutomationId(label, "TransitionLengthLabel");
            Canvas.SetLeft(label, box.Right - 12 - 240);
            Canvas.SetTop(label, 6);
            _over.Children.Add(label);
        }

        var grip = new Rectangle { Width = 5, Height = 44, RadiusX = 2.5, RadiusY = 2.5, Fill = Solid(Colors.White, _drag?.Kind == DragKind.Length ? 0.9 : 0.35) };
        Canvas.SetLeft(grip, box.Right - 2.5);
        Canvas.SetTop(grip, _deckHeight / 2 - 22);
        if (!Experimental) _over.Children.Add(grip);

        _playhead.Fill = Solid((Windows.UI.Color)Application.Current.Resources["SystemAccentColorLight1"]);
        Canvas.SetTop(_playhead, 4);
        _over.Children.Add(_playhead);
    }

    private static (double Top, double Bottom, double Reach) Lanes(Rect box)
    {
        double top = box.Top + 10, bottom = box.Bottom - 10;
        return (top, bottom, (bottom - top) * 0.47);
    }

    /// <summary>The page's curves over the box: the first song's from the top down, the next one's from the bottom up.
    /// Volume (blue), EQ (yellow), filter (pink) or the echo (purple: the song itself solid, its echo dashed).</summary>
    private void DrawCurves(FlowPlan plan, Rect box)
    {
        if (box.Width <= 8 || plan.Style == TransitionStyle.Cut) return;
        var (top, bottom, reach) = Lanes(box);
        PointCollection a = [], b = [];
        const int steps = 90;
        for (var i = 0; i <= steps; i++)
        {
            var p = (double)i / steps;
            var l = plan.Layers(p * plan.Length);
            var px = box.Left + p * box.Width;
            var (va, vb) = _page switch
            {
                TransitionPage.EQ => ((double)FlowLayers.Level(l.EqA), (double)FlowLayers.Level(l.EqB)),
                TransitionPage.Filter => (FlowLayers.Level(l.FilterA), FlowLayers.Level(l.FilterB)),
                TransitionPage.Effect => (l.VolumeA * Math.Sqrt(l.EffectA.Dry), l.EffectA.EchoDelay > 0 ? l.VolumeA : 0),
                _ => (l.VolumeA * Math.Sqrt(l.EffectA.Dry), (double)l.VolumeB),
            };
            a.Add(new Point(px, top + (1 - va) * reach));
            // On the effect page the second line is the first song's echo, drawn from the top as well.
            b.Add(_page == TransitionPage.Effect ? new Point(px, top + (1 - vb) * reach) : new Point(px, bottom - vb * reach));
        }
        var color = Solid(PageColor(_page));
        _over.Children.Add(new Polyline { Points = a, Stroke = color, StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        if (_page == TransitionPage.Effect)
        {
            if (plan.Parts.Effect == MixEffect.None) return;
            _over.Children.Add(new Polyline { Points = b, Stroke = color, StrokeThickness = 2.5, StrokeDashArray = [2, 2.4] });
        }
        else
        {
            _over.Children.Add(new Polyline { Points = b, Stroke = color, StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
    }

    private static Point HandlePoint(TransitionCurve.Point p, int song, Rect box)
    {
        var (top, bottom, reach) = Lanes(box);
        var x = box.Left + p.X * box.Width;
        return song == 0 ? new Point(x, top + (1 - p.Y) * reach) : new Point(x, bottom - p.Y * reach);
    }

    /// <summary>The points of the curves being customized.</summary>
    private void DrawHandles(Rect box)
    {
        if (_editing is not { } part || part != _page || _choice.Mix is not { } mix || Curves(mix, part) is not { } pair) return;
        var color = Solid(PageColor(part));
        foreach (var (song, curve) in new[] { (0, pair.A), (1, pair.B) })
            for (var i = 0; i < curve.Points.Count; i++)
            {
                var c = HandlePoint(curve.Points[i], song, box);
                var active = _handle is { } h && h.Song == song && h.Index == i;
                var r = active ? 10 : 7.5;
                var dot = new Ellipse { Width = 2 * r, Height = 2 * r, Fill = Solid(Colors.White), Stroke = color, StrokeThickness = 3 };
                Canvas.SetLeft(dot, c.X - r);
                Canvas.SetTop(dot, c.Y - r);
                _over.Children.Add(dot);
            }
    }

    // MARK: Dragging

    private enum DragKind { A, B, Length, Handle }

    private sealed record DragState(DragKind Kind, double StartX, TransitionChoice From, double Scale, double Length, double StartY = 0);

    private DragState? _drag;
    /// <summary>The beats the dragged song has moved by so far.</summary>
    private int _snapped;
    /// <summary>The curve point being dragged while customizing.</summary>
    private (int Song, int Index)? _handle;
    private Storyboard? _glide;

    private void Deck_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_plan is not { } plan) return;
        var p = e.GetCurrentPoint(_deck).Position;
        var box = Box;
        if (_editing is { } part && part == _page)
        {
            if (_choice.Mix is not { } mix || Curves(mix, part) is not { } pair) return;
            (int Song, int Index, double Distance) best = (-1, -1, 34);
            foreach (var (song, curve) in new[] { (0, pair.A), (1, pair.B) })
                for (var i = 0; i < curve.Points.Count; i++)
                {
                    var c = HandlePoint(curve.Points[i], song, box);
                    var d = Math.Sqrt((c.X - p.X) * (c.X - p.X) + (c.Y - p.Y) * (c.Y - p.Y));
                    if (d < best.Distance) best = (song, i, d);
                }
            // A right click on a point takes it away at once.
            if (best.Song >= 0 && e.GetCurrentPoint(_deck).Properties.IsRightButtonPressed)
            {
                TapPoint(p, (best.Song, best.Index));
                e.Handled = true;
                return;
            }
            _handle = (best.Song, best.Index);
            _drag = new DragState(DragKind.Handle, p.X, _choice, Scale, plan.Length, p.Y);
            DrawOverlay();
        }
        else
        {
            var kind = !Experimental && Math.Abs(p.X - box.Right) < 16 ? DragKind.Length : p.Y < _deckHeight / 2 ? DragKind.A : DragKind.B;
            _drag = new DragState(kind, p.X, _choice, Scale, plan.Length);
            _snapped = 0;
        }
        _deck.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Deck_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(_deck).Position;
        if (_drag is null) return;
        if (_plan is not { } plan) return;
        var drag = _drag;
        var dx = p.X - drag.StartX;
        switch (drag.Kind)
        {
            case DragKind.Handle:
                // Moved a little: a drag of the point, not a click.
                if (Math.Abs(dx) + Math.Abs(p.Y - drag.StartY) >= 4) MoveHandle(p);
                break;
            case DragKind.Length:
            {
                if (_choice.Style == TransitionStyle.Cut) return;
                var wanted = (drag.Length + dx / drag.Scale) / Math.Max(0.05, plan.Beat);
                var best = TransitionChoice.BeatOptions.MinBy(n => Math.Abs(n - wanted));
                // Automatic until the box really changes length; then the length is the one dragged to.
                var current = _choice.IsAutomaticLength ? plan.Beats : _choice.Beats;
                if (best != current) Change(_choice with { Beats = best });
                break;
            }
            default:
            {
                // The song follows the pointer and clicks onto the nearest beat, gliding there.
                var step = Math.Max(2, (drag.Kind == DragKind.A ? OutUnit : InUnit / plan.Rate * RateA) * drag.Scale);
                var beats = (int)Math.Round(dx / step);
                if (beats == _snapped) return;
                _snapped = beats;
                Glide(drag.Kind == DragKind.A ? _slideA : _slideB, -Pad + beats * step);
                break;
            }
        }
    }

    private void Glide(TranslateTransform slide, double to)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 },
        };
        Storyboard.SetTarget(animation, slide);
        Storyboard.SetTargetProperty(animation, "X");
        var board = new Storyboard();
        board.Children.Add(animation);
        _glide?.Pause();
        // Keep where the last glide got to, so the next one starts from there.
        if (_glide is not null)
        {
            var at = slide.X;
            _glide.Stop();
            slide.X = at;
        }
        _glide = board;
        board.Begin();
    }

    private void MoveHandle(Point loc)
    {
        if (_handle is not { } handle || handle.Song < 0 || _editing is not { } part || _choice.Mix is not { } mix || Curves(mix, part) is not { } pair) return;
        var box = Box;
        var (top, bottom, reach) = Lanes(box);
        var curve = handle.Song == 0 ? pair.A : pair.B;
        var points = curve.Points.ToList();
        var y = handle.Song == 0 ? 1 - (loc.Y - top) / reach : (bottom - loc.Y) / reach;
        var x = points[handle.Index].X;
        var last = points.Count - 1;
        if (handle.Index > 0 && handle.Index < last)
            x = Math.Max(points[handle.Index - 1].X + 0.03, Math.Min(points[handle.Index + 1].X - 0.03, (loc.X - box.Left) / Math.Max(1, box.Width)));
        points[handle.Index] = new TransitionCurve.Point(x, Math.Clamp(y, 0, 1));
        var changed = new TransitionCurve { Points = points };
        var next = handle.Song == 0 ? pair with { A = changed } : pair with { B = changed };
        _choice = _choice with { Mix = WithCurves(mix, part, next) };
        Replan();
        DrawOverlay();
        RestartPreview();
    }

    /// <summary>On a point between the ends: takes it away. Elsewhere in the box: adds one to the nearer song's curve
    /// (the first song's in the upper half), at the level clicked.</summary>
    private void TapPoint(Point loc, (int Song, int Index) clicked)
    {
        if (_editing is not { } part || _choice.Mix is not { } mix || Curves(mix, part) is not { } pair) return;
        var box = Box;
        var song = clicked.Song >= 0 ? clicked.Song : loc.Y < box.Top + box.Height / 2 ? 0 : 1;
        var points = (song == 0 ? pair.A : pair.B).Points.ToList();
        if (clicked.Song >= 0)
        {
            if (clicked.Index <= 0 || clicked.Index >= points.Count - 1) return;
            points.RemoveAt(clicked.Index);
        }
        else
        {
            if (!box.Contains(loc)) return;
            var (top, bottom, reach) = Lanes(box);
            var x = (loc.X - box.Left) / Math.Max(1, box.Width);
            var y = song == 0 ? 1 - (loc.Y - top) / reach : (bottom - loc.Y) / reach;
            if (x <= 0.03 || x >= 0.97 || points.Any(q => Math.Abs(q.X - x) < 0.03)) return;
            points.Add(new TransitionCurve.Point(x, Math.Clamp(y, 0, 1)));
        }
        var curve = new TransitionCurve(points);
        var next = song == 0 ? pair with { A = curve } : pair with { B = curve };
        Change(_choice with { Mix = WithCurves(mix, part, next) });
    }

    private void Deck_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        // A click while customizing: a point where there is none, or the point clicked taken away.
        var p = e.GetCurrentPoint(_deck).Position;
        if (_drag is { Kind: DragKind.Handle } drag && _handle is { } clicked && Math.Abs(p.X - drag.StartX) + Math.Abs(p.Y - drag.StartY) < 4)
        {
            _drag = null;
            _handle = null;
            TapPoint(p, clicked);
        }
        EndDrag();
        _deck.ReleasePointerCapture(e.Pointer);
    }

    /// <summary>The beats moved become the choice; the plan then draws the song where it already slid to.</summary>
    private void EndDrag()
    {
        if (_drag is not { } drag) return;
        _drag = null;
        _handle = null;
        var snapped = _snapped;
        _snapped = 0;
        if (_glide is not null)
        {
            _glide.Stop();
            _glide = null;
        }
        _slideA.X = -Pad;
        _slideB.X = -Pad;
        switch (drag.Kind)
        {
            case DragKind.A: Shift(outDelta: -snapped, from: drag.From); break;
            case DragKind.B: Shift(inDelta: -snapped, from: drag.From); break;
            default: Refresh(); break;
        }
    }

    // MARK: Preview

    private sealed class PreviewRun
    {
        public required FlowPlan Plan { get; init; }
        /// <summary>Seconds of each song beside the transition (the first song's time).</summary>
        public required double Shown { get; init; }
        public PreviewSongs? Songs { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
        public bool BStarted { get; set; }
        /// <summary>How much sooner than needed B is started, its sound held back by as much (as the engine does it), and
        /// what its position was ahead of its place in the mix since.</summary>
        public double Early { get; set; }
        public List<double> Ahead { get; } = [];
        public bool SetRight { get; set; }
        public DispatcherQueueTimer? Timer { get; set; }
    }

    /// <summary>Both songs, opened with the first preview and kept until the editor closes: playing again, a change and
    /// another variant ask for nothing anew.</summary>
    private sealed class PreviewSongs : IDisposable
    {
        public MediaPlayer A { get; } = MakePlayer(SlotA);
        public MediaPlayer B { get; } = MakePlayer(SlotB);
        public MediaSource? SourceA { get; set; }
        public MediaSource? SourceB { get; set; }
        public double LevelA { get; set; }
        public double LevelB { get; set; }

        public void Pause()
        {
            A.Pause();
            B.Pause();
        }

        public void Dispose()
        {
            foreach (var p in new[] { A, B })
            {
                p.Pause();
                p.Source = null;
                p.Dispose();
            }
            SourceA?.Dispose();
            SourceB?.Dispose();
        }
    }

    private Task<PreviewSongs>? _opened;
    private readonly CancellationTokenSource _closed = new();

    private async Task<PreviewSongs> OpenSongsAsync()
    {
        var songs = new PreviewSongs();
        try
        {
            var ct = _closed.Token;
            (songs.SourceA, songs.LevelA) = await OpenAsync(_a, ct);
            (songs.SourceB, songs.LevelB) = await OpenAsync(_b, ct);
            await LoadAsync(songs.A, songs.SourceA, ct);
            await LoadAsync(songs.B, songs.SourceB, ct);
            ct.ThrowIfCancellationRequested();
            return songs;
        }
        catch
        {
            songs.Dispose();
            throw;
        }
    }

    private void CloseSongs()
    {
        _closed.Cancel();
        // Still opening: that ends by itself now, and cleans up after itself.
        if (_opened is { IsCompletedSuccessfully: true } open) open.Result.Dispose();
        _opened = null;
        foreach (var slot in new[] { SlotA, SlotB }) PitchHost.Set(slot, SongTempo.Normal);
    }

    private PreviewRun? _preview;
    private DispatcherQueueTimer? _restart;
    private const int SlotA = 2;
    private const int SlotB = 3;

    private void SetPreviewButton(bool playing)
    {
        var label = playing ? T("Stop Preview") : T("Preview Transition");
        _previewButton.Content = new FontIcon { Glyph = playing ? "\uE71A" : "\uE768", FontSize = 14 };
        _previewButton.Style = playing ? Ui.Style("AccentButtonStyle") : null;
        AutomationProperties.SetName(_previewButton, label);
        ToolTipService.SetToolTip(_previewButton, label);
    }

    private static MediaPlayer MakePlayer(int slot)
    {
        var player = new MediaPlayer { AutoPlay = false, AudioCategory = MediaPlayerAudioCategory.Media, IsLoopingEnabled = false, Volume = 0, IsMuted = AppOptions.Silent };
        player.CommandManager.IsEnabled = false;
        EqualizerHost.Attach(player, slot);
        return player;
    }

    /// <summary>While the preview plays, a change starts it over (once the change has settled, so dragging a point
    /// doesn't restart it at every step).</summary>
    private void RestartPreview()
    {
        if (_preview is null && _restart is null) return;
        _restart ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
        _restart.Stop();
        _restart.Interval = TimeSpan.FromMilliseconds(350);
        _restart.IsRepeating = false;
        _restart.Tick -= RestartTick;
        _restart.Tick += RestartTick;
        _restart.Start();
    }

    private void RestartTick(DispatcherQueueTimer timer, object args)
    {
        timer.Stop();
        _restart = null;
        if (_preview is not null && _drag?.Kind is not (DragKind.A or DragKind.B)) _ = StartPreviewAsync();
    }

    /// <summary>Plays what the deck shows: the ending song from where it comes into view, the next song started
    /// (silently, early where it can) to reach its planned beat on time, both songs' volumes and effects as Flow sets
    /// them, until the next song leaves the deck.</summary>
    private async Task StartPreviewAsync()
    {
        if (_plan is not { } plan) return;
        EndRun();
        _rest.PreviewStarts();
        var shown = Margin(plan);
        var run = new PreviewRun { Plan = plan, Shown = shown };
        _preview = run;
        SetPreviewButton(true);
        var ct = run.Cancel.Token;
        try
        {
            // An opening that failed after its preview was stopped: this one tries again.
            if (_opened is { IsFaulted: true } or { IsCanceled: true }) _opened = null;
            var songs = await (_opened ??= OpenSongsAsync()).WaitAsync(ct);
            run.Songs = songs;
            if (ct.IsCancellationRequested) return;
            var (rateA, a, b) = (RateA, songs.A, songs.B);
            var runUp = Math.Min(1.5, plan.InStart / plan.Rate);
            // What the effect does is heard over a second later: the mix is made by the place in each song.
            if (FlowHost.EffectsAvailable) run.Early = Math.Max(0.12, 2.6 - runUp);
            // From where the song comes into view, or as much sooner as the next one needs.
            var aFrom = Math.Max(0, plan.OutStart - Math.Max(shown, (runUp + run.Early + 0.4) * rateA));
            if (_songs is { } pair)
            {
                PitchHost.Set(SlotA, pair.TempoA);
                PitchHost.Set(SlotB, pair.TempoB);
            }
            a.PlaybackSession.PlaybackRate = rateA;
            b.PlaybackSession.PlaybackRate = plan.Rate;
            var (controlA, controlB) = (FlowHost.Control(SlotA), FlowHost.Control(SlotB));
            controlA.Clear();
            controlB.Clear();
            if (run.Early > 0)
            {
                controlA.Mix = plan.AtA;
                controlB.Mix = at => plan.AtB(at, rateA);
                controlB.HoldBack(run.Early * plan.Rate);
                var (listener, limits) = (new FlowListener(plan, rateA), plan.Score is not null);
                controlA.Hearing = new FlowHearing(listener, false, limits);
                controlB.Hearing = new FlowHearing(listener, true, limits);
            }
            a.Volume = songs.LevelA;
            b.Volume = 0;
            await MediaPlaybackEngine.SeekAsync(a, aFrom, ct);
            await MediaPlaybackEngine.SeekAsync(b, Math.Max(0, plan.InStart - runUp * plan.Rate), ct);
            await Task.Delay(250, ct);
            a.Play();
            Log.Info(FormattableString.Invariant($"flow: preview {_a.Title} → {_b.Title} from {aFrom:F1} s, {shown:F1} s each side ({MediaPlaybackEngine.WayOf(plan)}, {plan.Beats} beats, ×{plan.Rate:F3})"));
            _playhead.Visibility = _stripHead.Visibility = Visibility.Visible;
            var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(16);
            timer.Tick += (_, _) => PreviewStep(run, songs, runUp);
            run.Timer = timer;
            timer.Start();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Log.Error("flow: couldn't play the preview", e);
            StopPreview();
            // The next try opens them again.
            if (_opened is { IsCompletedSuccessfully: true } open) open.Result.Dispose();
            _opened = null;
            Dialogs.Current?.Hide();
            ShellPage.Current.ShowNotice(T("The preview couldn't play."), InfoBarSeverity.Warning);
        }
    }

    private static async Task<(MediaSource Source, double Level)> OpenAsync(Track track, CancellationToken ct)
    {
        var stream = await S.Streams.ResolveStreamAsync(track, false, ct);
        return (await MediaPlaybackEngine.CreateSourceAsync(stream, ct), S.Engine.PreviewLevel(track, stream));
    }

    private static async Task LoadAsync(MediaPlayer player, MediaSource source, CancellationToken ct)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnOpened(MediaPlayer p, object e) => opened.TrySetResult();
        void OnFailed(MediaPlayer p, MediaPlayerFailedEventArgs e) => opened.TrySetException(new InvalidOperationException(e.ErrorMessage));
        player.MediaOpened += OnOpened;
        player.MediaFailed += OnFailed;
        try
        {
            player.Source = new MediaPlaybackItem(source);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
        }
        finally
        {
            player.MediaOpened -= OnOpened;
            player.MediaFailed -= OnFailed;
        }
    }

    private void PreviewStep(PreviewRun run, PreviewSongs songs, double runUp)
    {
        if (!ReferenceEquals(_preview, run)) return;
        var plan = run.Plan;
        var (sessionA, sessionB, controlB) = (songs.A.PlaybackSession, songs.B.PlaybackSession, FlowHost.Control(SlotB));
        // The first song's time since the transition's start, and the clock's.
        var t = sessionA.Position.TotalSeconds - plan.OutStart;
        if (t > plan.Length && sessionA.PlaybackState != MediaPlaybackState.Playing && run.BStarted)
            t = Math.Max(plan.Length, (sessionB.Position.TotalSeconds - controlB.Delay - plan.InStart) / plan.Rate * RateA);
        var clock = t / RateA;
        if (!run.BStarted && clock >= -runUp - run.Early - MediaPlaybackEngine.StartLatency - 0.008)
        {
            run.BStarted = true;
            songs.B.Play();
        }
        if (run.Early > 0)
        {
            if (run.BStarted && !run.SetRight && t < 0 && sessionB.PlaybackState == MediaPlaybackState.Playing && clock > -runUp - run.Early + 0.2)
            {
                run.Ahead.Add(sessionB.Position.TotalSeconds - plan.InStart - clock * plan.Rate);
                if (run.Ahead.Count >= 16)
                {
                    run.Ahead.Sort();
                    run.SetRight = true;
                    controlB.HoldBack(run.Ahead[8]);
                }
            }
            songs.B.Volume = clock < -0.15 ? 0 : songs.LevelB;
        }
        else
        {
            var (fa, fb) = plan.Fx(Math.Max(0, t));
            if (t < 0)
            {
                fa = plan.Before(t);
                fb.Gain = 0;
            }
            else if (t > plan.Length)
            {
                fb = FlowFX.Neutral;
            }
            songs.A.Volume = songs.LevelA * fa.Gain;
            songs.B.Volume = songs.LevelB * fb.Gain;
        }
        if (t > plan.Length && sessionA.PlaybackState == MediaPlaybackState.Playing) songs.A.Pause();
        if (_plan is not null)
        {
            var x = Math.Clamp(X(plan.OutStart + t), 0, _deckWidth) - 1.5;
            Canvas.SetLeft(_playhead, x);
            Canvas.SetLeft(_stripHead, x);
        }
        if (t >= plan.Length + run.Shown || (t > plan.Length + 1 && run.BStarted && sessionB.PlaybackState != MediaPlaybackState.Playing))
            StopPreview();
    }

    private void StopPreview()
    {
        if (!EndRun()) return;
        _restart?.Stop();
        _restart = null;
        Log.Info("flow: preview stopped");
        _rest.PreviewEnded();
    }

    /// <summary>What the preview plays stops; it may start over at once. False: none ran.</summary>
    private bool EndRun()
    {
        if (_preview is not { } run) return false;
        _preview = null;
        run.Cancel.Cancel();
        run.Timer?.Stop();
        run.Songs?.Pause();
        FlowHost.Control(SlotA).Clear();
        FlowHost.Control(SlotB).Clear();
        _playhead.Visibility = _stripHead.Visibility = Visibility.Collapsed;
        SetPreviewButton(false);
        return true;
    }

    // MARK: Self-test

#if DEBUG
    internal bool ProbeReady => _plan is not null;
    internal bool ProbeQuiet => _preview is null;
    /// <summary>What the preview's two players do now: place, volume, plays (<see cref="FlowProbe"/>).</summary>
    internal ((double At, double Volume, bool Plays) A, (double At, double Volume, bool Plays) B)? ProbePreview
    {
        get
        {
            if (_preview?.Songs is not { } songs) return null;
            return (Of(songs.A), Of(songs.B));
            static (double, double, bool) Of(MediaPlayer p) => (p.PlaybackSession.Position.TotalSeconds, p.Volume, p.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
        }
    }

    /// <summary>"&lt;style&gt;", "beats &lt;n&gt;|auto", "drag length &lt;px&gt;", "move a|b &lt;steps&gt;", "drag a|b &lt;px&gt;", "page &lt;name&gt;",
    /// "mix &lt;page&gt; &lt;option&gt;", "customize", "point &lt;song&gt; &lt;index&gt; &lt;level&gt;", "done", "preview",
    /// "stop", "save", "reset", "cancel", "snap &lt;file&gt;".</summary>
    internal async Task SelfTestAsync(string[] words)
    {
        for (var i = 0; i < 100 && (InfoB is null || _wavesB is null && i < 60); i++) await Task.Delay(100);
        switch (words)
        {
            case ["beats", "auto"]: Change(_choice with { Beats = TransitionChoice.AutomaticBeats }); break;
            case ["beats", var n]: Change(_choice with { Beats = int.Parse(n, CultureInfo.InvariantCulture) }); break;
            case ["drag", "length", var px] when _plan is { } plan && _choice.Style != TransitionStyle.Cut:
            {
                // As a drag of the box's right edge by that many pixels.
                var wanted = (plan.Length + double.Parse(px, CultureInfo.InvariantCulture) / ScaleFor(plan)) / Math.Max(0.05, plan.Beat);
                var best = TransitionChoice.BeatOptions.MinBy(k => Math.Abs(k - wanted));
                if (best != (_choice.IsAutomaticLength ? plan.Beats : _choice.Beats)) Change(_choice with { Beats = best });
                break;
            }
            case ["move", "a", var n]: Shift(outDelta: int.Parse(n, CultureInfo.InvariantCulture)); break;
            case ["move", "b", var n]: Shift(inDelta: int.Parse(n, CultureInfo.InvariantCulture)); break;
            case ["drag", var which, var px] when _plan is { } plan:
            {
                // As a drag by that many pixels: the glide, then the drop.
                var dx = double.Parse(px, CultureInfo.InvariantCulture);
                var kind = which == "a" ? DragKind.A : DragKind.B;
                _drag = new DragState(kind, 0, _choice, ScaleFor(plan), plan.Length);
                var step = Math.Max(2, (kind == DragKind.A ? OutUnit : InUnit / plan.Rate * RateA) * ScaleFor(plan));
                _snapped = (int)Math.Round(dx / step);
                Glide(kind == DragKind.A ? _slideA : _slideB, -Pad + _snapped * step);
                await Task.Delay(400);
                EndDrag();
                break;
            }
            case ["page", var name]:
                _page = Enum.Parse<TransitionPage>(name, ignoreCase: true);
                Refresh();
                break;
            case ["mix", var page, var option]:
                _page = Enum.Parse<TransitionPage>(page, ignoreCase: true);
                SetMix(m => _page switch
                {
                    TransitionPage.Volume => m with { Volume = Enum.Parse<MixVolume>(option, true), CustomVolume = null },
                    TransitionPage.EQ => m with { EQ = Enum.Parse<MixEQ>(option, true), CustomEQ = null },
                    TransitionPage.Filter => m with { Filter = Enum.Parse<MixFilter>(option, true), CustomFilter = null },
                    _ => m with { Effect = Enum.Parse<MixEffect>(option, true) },
                });
                break;
            case ["customize"]: Customize(_page); break;
            case ["point", var song, var index, var level] when _editing is { } part && _choice.Mix is { } mix && Curves(mix, part) is { } pair:
            {
                var s = int.Parse(song, CultureInfo.InvariantCulture);
                var k = int.Parse(index, CultureInfo.InvariantCulture);
                var curve = s == 0 ? pair.A : pair.B;
                var points = curve.Points.ToList();
                points[k] = points[k] with { Y = double.Parse(level, CultureInfo.InvariantCulture) };
                var next = s == 0 ? pair with { A = new TransitionCurve { Points = points } } : pair with { B = new TransitionCurve { Points = points } };
                Change(_choice with { Mix = WithCurves(mix, part, next) });
                break;
            }
            case ["add", var px, var py] when _plan is not null:
            {
                var box = Box;
                TapPoint(new Point(box.Left + double.Parse(px, CultureInfo.InvariantCulture) * box.Width, double.Parse(py, CultureInfo.InvariantCulture)), (-1, -1));
                break;
            }
            case ["remove", var song, var index]:
                TapPoint(default, (int.Parse(song, CultureInfo.InvariantCulture), int.Parse(index, CultureInfo.InvariantCulture)));
                break;
            case ["done"]: _editing = null; Refresh(); break;
            case ["version", var name]: Switch(Enum.Parse<FlowVersion>(name, ignoreCase: true)); break;
            case ["variant"]: NextVariant(); break;
            case ["why"]: _why.IsExpanded = !_why.IsExpanded; break;
            case ["timing"]: _timing.IsExpanded = !_timing.IsExpanded; break;
            case ["bottom"]: (_dialog.Content as ScrollViewer)?.ChangeView(null, 10000, null, true); break;
            case ["again"]:
            case ["preview"]: await StartPreviewAsync(); break;
            case ["stop"]: StopPreview(); break;
            case ["save"]: _forced = ContentDialogResult.Primary; _dialog.Hide(); break;
            case ["reset"]: _forced = ContentDialogResult.Secondary; _dialog.Hide(); break;
            case ["cancel"]: _dialog.Hide(); break;
            case ["snap", var file]:
                await Task.Delay(500); // visual states settle (a chip just checked)
                await Snapshotter.Save(_root, System.IO.Path.GetFullPath(file), (int)Math.Ceiling(_root.ActualWidth), (int)Math.Ceiling(_root.ActualHeight), _root.ActualTheme);
                break;
            case [var style] when TransitionStyles.Parse(style) is { } st: PickPreset(st); break;
            default: throw new ArgumentException("unknown flow-editor command " + string.Join(' ', words));
        }
        Log.Info(FormattableString.Invariant($"selftest: editor {_choice.Style.RawValue()} {(_choice.IsAutomaticLength ? "auto" : _choice.Beats.ToString(CultureInfo.InvariantCulture))} beats, shifts {_choice.OutShift}/{_choice.InShift}, mix {(_choice.Mix is { } m ? $"{m.Volume}/{m.EQ}/{m.Filter}/{m.Effect}" : "style")}, plan {(_plan is { } p ? $"{Version} {MediaPlaybackEngine.WayOf(p)} {p.Beats} beats out {p.OutStart:F2}-{p.OutEnd:F2} in {p.InStart:F2} ×{p.Rate:F3}" : "none")}"));
    }
#else
    internal Task SelfTestAsync(string[] words) => Task.CompletedTask;
#endif
}

/// <summary>The pages under the deck.</summary>
public enum TransitionPage { Volume, EQ, Filter, Effect, Timing }
