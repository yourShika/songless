using OpenMusic.App.Services;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

// win-eq: Settings › Equalizer (iOS EqualizerPage): on or off, a preset, ten bands to move by hand, and their curve.
public sealed partial class SettingsPage
{
    internal static string EqualizerSummary()
    {
        var eq = S.Settings.Values.Equalizer;
        return !eq.IsOn || !EqualizerHost.IsAvailable ? T("Off") : eq.CurrentPreset is { } preset ? PresetTitle(preset) : T("Custom");
    }

    internal static string PresetTitle(EqualizerPreset preset) => preset switch
    {
        EqualizerPreset.Flat => T("Flat"),
        EqualizerPreset.BassBoost => T("Bass Booster"),
        EqualizerPreset.BassReducer => T("Bass Reducer"),
        EqualizerPreset.TrebleBoost => T("Treble Booster"),
        EqualizerPreset.TrebleReducer => T("Treble Reducer"),
        EqualizerPreset.Vocal => T("Vocal Booster"),
        EqualizerPreset.Loudness => T("Loudness"),
        EqualizerPreset.Rock => T("Rock"),
        EqualizerPreset.Pop => T("Pop"),
        EqualizerPreset.Electronic => T("Electronic"),
        EqualizerPreset.HipHop => T("Hip-Hop"),
        EqualizerPreset.Acoustic => T("Acoustic"),
        EqualizerPreset.Classical => T("Classical"),
        EqualizerPreset.Jazz => T("Jazz"),
        EqualizerPreset.LateNight => T("Late Night"),
        _ => T("Small Speakers"),
    };

    private void BuildEqualizerPage()
    {
        var eq = S.Settings.Values.Equalizer;
        var available = EqualizerHost.IsAvailable;
        var updating = false;
        Action refresh = () => { };
        void Changed()
        {
            S.Settings.Save(); // also hands the new settings to the audio (AppServices.ApplyPlaybackSettings)
            refresh();
        }

        var toggle = Toggle(eq.IsOn && available, on =>
        {
            if (updating || eq.IsOn == on) return;
            eq.IsOn = on;
            Changed();
        }, "EqualizerSwitch");
        toggle.IsEnabled = available;
        Body.Children.Add(Card("", T("Equalizer"),
            available
                ? T("Works for YouTube Music, SoundCloud and downloaded songs. Spotify songs play in the Spotify app, which has an equalizer of its own.")
                : T("The equalizer couldn't start on this PC."),
            toggle, "EqualizerCard"));
        if (S.Hub.IsPaired || S.Settings.Values.SameEqualizer)
        {
            // It travels with the shared library.
            var shares = S.Hub.SharesLibrary;
            var same = Toggle(S.Settings.Values.SameEqualizer, on =>
            {
                if (S.Settings.Values.SameEqualizer == on) return;
                S.Settings.Values.SameEqualizer = on;
                if (on) S.EqualizerSharing?.TurnedOn();
                Changed();
            }, "SameEqualizerSwitch");
            same.IsEnabled = shares || S.Settings.Values.SameEqualizer;
            Body.Children.Add(Card("\uE772", T("Same Equalizer on All Devices"),
                (shares ? "" : T("For this, “Share Playlists, Plays and More” has to be on in Settings › Devices & Hub.") + "\n")
                + T("What you change here also changes on your other devices that have this switched on, and the other way round. Leave it off if you listen with different headphones or speakers."),
                same, "SameEqualizerCard"));
        }

        Body.Children.Add(Card("\uE7F3", T("Remember per Output Device"), T("Headphones, speakers and other outputs each keep their own volume and equalizer."),
            Toggle(S.Settings.Values.RememberPerOutput, on =>
            {
                if (S.Settings.Values.RememberPerOutput == on) return;
                S.Settings.Values.RememberPerOutput = on;
                // From now on: the output playing now keeps what it sounds like.
                S.Outputs.Changed();
                S.Settings.Save();
            }, "RememberPerOutputSwitch"), "RememberPerOutputCard"));

        // The presets, as chips that wrap.
        Body.Children.Add(Header(T("Preset")));
        var chips = new ChipFlow { Spacing = 8 };
        var chipButtons = new List<(EqualizerPreset Preset, ToggleButton Button)>();
        foreach (var preset in EqualizerPresets.All)
        {
            var chip = new ToggleButton
            {
                Content = PresetTitle(preset),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14, 5, 14, 6),
                MinWidth = 0,
            };
            AutomationProperties.SetAutomationId(chip, "EqPreset-" + preset.RawValue());
            chip.Click += (_, _) =>
            {
                eq.Pick(preset, available);
                Changed();
            };
            chips.Children.Add(chip);
            chipButtons.Add((preset, chip));
        }
        Body.Children.Add(chips);

        // The bands: which preset they are (or Custom), Reset, the curve and ten sliders.
        var bandsTitle = Header("");
        var reset = new Button { Content = T("Reset"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
        AutomationProperties.SetAutomationId(reset, "EqReset");
        reset.Click += (_, _) =>
        {
            eq.Apply(EqualizerPreset.Flat);
            Changed();
        };
        var titleRow = new Grid();
        titleRow.Children.Add(bandsTitle);
        titleRow.Children.Add(reset);
        Body.Children.Add(titleRow);

        var curve = new EqualizerCurve { Height = 84, Margin = new Thickness(0, 4, 0, 8) };
        var bands = new Grid { ColumnSpacing = 0 };
        var sliders = new Slider[Equalizer.BandCount];
        var values = new TextBlock[Equalizer.BandCount];
        for (var i = 0; i < Equalizer.BandCount; i++)
        {
            var band = i;
            bands.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = Equalizer.Label(Equalizer.Frequencies[band]);
            values[band] = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), HorizontalAlignment = HorizontalAlignment.Center };
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = Equalizer.MinGain,
                Maximum = Equalizer.MaxGain,
                StepFrequency = Equalizer.Step,
                SmallChange = Equalizer.Step,
                LargeChange = 3,
                Height = 180,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsThumbToolTipEnabled = false,
            };
            AutomationProperties.SetAutomationId(slider, $"EqBand-{band}");
            AutomationProperties.SetName(slider, label + " Hz");
            slider.ValueChanged += (_, e) =>
            {
                if (updating) return;
                eq.Set(band, e.NewValue);
                Changed();
            };
            sliders[band] = slider;
            var column = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    values[band],
                    slider,
                    new TextBlock { Text = label, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                },
            };
            Grid.SetColumn(column, band);
            bands.Children.Add(column);
        }
        var bandsPanel = new StackPanel { Children = { curve, bands } };
        var card = new Border
        {
            Padding = new Thickness(16, 12, 16, 14),
            CornerRadius = new CornerRadius(6),
            Child = bandsPanel,
        }.AsCard();
        AutomationProperties.SetAutomationId(card, "EqBands");
        Body.Children.Add(card);
        Body.Children.Add(new TextBlock
        {
            Text = T("Boosts lower the whole song a little first, so it doesn't distort."),
            Style = Ui.Style("OpenMusicSecondaryCaptionStyle"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 4, 0, 0),
        });

        refresh = () =>
        {
            updating = true;
            var current = eq.CurrentPreset;
            foreach (var (preset, button) in chipButtons) button.IsChecked = preset == current;
            bandsTitle.Text = current is { } p ? PresetTitle(p) : T("Custom");
            for (var band = 0; band < Equalizer.BandCount; band++)
            {
                var gain = eq.Gains[band];
                if (sliders[band].Value != gain) sliders[band].Value = gain;
                values[band].Text = gain == 0 ? "0" : gain.ToString("+0.0;-0.0", System.Globalization.CultureInfo.CurrentCulture);
            }
            curve.Gains = eq.Gains;
            var on = eq.IsOn && available;
            if (toggle.IsOn != on) toggle.IsOn = on;
            bandsPanel.Opacity = on ? 1 : 0.45;
            foreach (var slider in sliders) slider.IsEnabled = on;
            reset.IsEnabled = available;
            foreach (var (_, button) in chipButtons) button.IsEnabled = available;
            updating = false;
        };
        refresh();
        // Changes from elsewhere (the self-test, a restored backup) show too.
        void External()
        {
            if (!updating) refresh();
        }
        card.Loaded += (_, _) => S.Settings.Changed += External;
        card.Unloaded += (_, _) => S.Settings.Changed -= External;
    }
}

/// <summary>The gains as a smooth line over the bands (each point above its slider), filled down to the 0 dB line
/// (dashed), as the iPhone draws it.</summary>
internal sealed partial class EqualizerCurve : Grid
{
    private readonly Path _fill = new() { Opacity = 0.18 };
    private readonly Path _line = new() { StrokeThickness = 2.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
    private readonly Line _zero = new() { StrokeThickness = 1, StrokeDashArray = [3, 3], Opacity = 0.5 };
    private IReadOnlyList<double> _gains = new double[Equalizer.BandCount];

    public EqualizerCurve()
    {
        this.Painted((_, brush) =>
        {
            _fill.Fill = _line.Stroke = brush("AccentFillColorDefaultBrush");
            _zero.Stroke = brush("TextFillColorTertiaryBrush");
        });
        Children.Add(_fill);
        Children.Add(_zero);
        Children.Add(_line);
        SizeChanged += (_, _) => Draw();
    }

    public IReadOnlyList<double> Gains
    {
        get => _gains;
        set
        {
            _gains = [.. value];
            Draw();
        }
    }

    private void Draw()
    {
        var (w, h) = (ActualWidth, ActualHeight);
        if (w <= 0 || h <= 0 || _gains.Count < 2) return;
        var mid = h / 2;
        (_zero.X1, _zero.Y1, _zero.X2, _zero.Y2) = (0, mid, w, mid);
        var points = _gains.Select((g, i) => new Windows.Foundation.Point(w * (i + 0.5) / _gains.Count, mid - g / Equalizer.MaxGain * (mid - 4))).ToList();
        _line.Data = Geometry(points, w, mid, closed: false);
        _fill.Data = Geometry(points, w, mid, closed: true);
    }

    private static PathGeometry Geometry(List<Windows.Foundation.Point> points, double width, double mid, bool closed)
    {
        var figure = new PathFigure { StartPoint = new(0, points[0].Y), IsClosed = closed, IsFilled = closed };
        figure.Segments.Add(new LineSegment { Point = points[0] });
        for (var i = 1; i < points.Count; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            var c = (a.X + b.X) / 2;
            figure.Segments.Add(new BezierSegment { Point1 = new(c, a.Y), Point2 = new(c, b.Y), Point3 = b });
        }
        figure.Segments.Add(new LineSegment { Point = new(width, points[^1].Y) });
        if (closed)
        {
            figure.Segments.Add(new LineSegment { Point = new(width, mid) });
            figure.Segments.Add(new LineSegment { Point = new(0, mid) });
        }
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}

/// <summary>Lays children out left to right at their own width, wrapping to a new line when the row is full (chips).</summary>
internal sealed partial class ChipFlow : Panel
{
    public double Spacing { get; set; } = 8;

    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
    {
        var width = double.IsInfinity(available.Width) ? 1000 : available.Width;
        double x = 0, y = 0, row = 0;
        foreach (var child in Children)
        {
            child.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
            {
                y += row + Spacing;
                (x, row) = (0, 0);
            }
            x += size.Width + Spacing;
            row = Math.Max(row, size.Height);
        }
        return new Windows.Foundation.Size(width, y + row);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size final)
    {
        double x = 0, y = 0, row = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > final.Width)
            {
                y += row + Spacing;
                (x, row) = (0, 0);
            }
            child.Arrange(new Windows.Foundation.Rect(x, y, size.Width, size.Height));
            x += size.Width + Spacing;
            row = Math.Max(row, size.Height);
        }
        return final;
    }
}
