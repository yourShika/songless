using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Services;
using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>Tempo &amp; Pitch of the song playing now (iOS: TempoSheet): the tempo in steps of 0.05, whether the pitch stays,
/// and whether it is remembered for this song. Opened from the song's menu and from the badge.</summary>
internal static class TempoPanel
{
    private static PlayerController Player => App.Services.Player;

    /// <summary>"1.25×", as the region writes numbers ("1,25×").</summary>
    public static string Label(double rate) => rate.ToString("0.##", CultureInfo.CurrentCulture) + "×";

    public static Flyout Build()
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Top };
        flyout.Opening += (_, _) => flyout.Content = new PanelView();
        // Nothing listens on after it is closed.
        flyout.Closed += (_, _) =>
        {
            (flyout.Content as PanelView)?.Commit();
            flyout.Content = null;
        };
        return flyout;
    }

    private sealed partial class PanelView : UserControl
    {
        private readonly TextBlock _value = new() { Style = Ui.Style("TitleTextBlockStyle"), HorizontalAlignment = HorizontalAlignment.Center };
        private readonly Slider _slider = new() { Minimum = SongTempo.MinRate, Maximum = SongTempo.MaxRate, StepFrequency = SongTempo.Step, SmallChange = SongTempo.Step, LargeChange = 0.25, TickFrequency = 0.5, TickPlacement = TickPlacement.BottomRight };
        private readonly ToggleSwitch _pitch = new();
        private readonly Grid _pitchRow;
        private readonly ToggleSwitch _remember = new();
        private readonly Button _reset = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        /// <summary>Setting the tempo holds the sound for a moment: once the slider rests, not on every step.</summary>
        private readonly DispatcherQueueTimer _rest;
        private SongTempo? _pending;
        private bool _showing;

        public PanelView()
        {
            var name = T("Tempo & Pitch");
            AutomationProperties.SetName(this, name);
            AutomationProperties.SetAutomationId(this, "TempoPanel");
            _rest = DispatcherQueue.CreateTimer();
            _rest.Interval = TimeSpan.FromMilliseconds(220);
            _rest.IsRepeating = false;
            _rest.Tick += (_, _) => Commit();

            _slider.ThumbToolTipValueConverter = new RateConverter();
            AutomationProperties.SetName(_slider, T("Tempo"));
            AutomationProperties.SetAutomationId(_slider, "TempoSlider");
            _slider.ValueChanged += (_, e) =>
            {
                if (_showing) return;
                _pending = new SongTempo(e.NewValue, Shown.KeepPitch);
                _value.Text = Label(_pending.Rate);
                _rest.Start();
            };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var slower = StepButton("", T("Slower"), "TempoSlower", -1);
            var faster = StepButton("", T("Faster"), "TempoFaster", 1);
            Grid.SetColumn(_slider, 1);
            Grid.SetColumn(faster, 2);
            row.Children.Add(slower);
            row.Children.Add(_slider);
            row.Children.Add(faster);

            _reset.Content = T("Back to 1×");
            AutomationProperties.SetAutomationId(_reset, "TempoReset");
            _reset.Click += (_, _) =>
            {
                _rest.Stop();
                _pending = null;
                Player.ResetTempo();
            };

            AutomationProperties.SetAutomationId(_pitch, "TempoKeepPitch");
            _pitch.Toggled += (_, _) =>
            {
                if (!_showing) Player.SetTempo(Shown with { KeepPitch = _pitch.IsOn });
            };
            AutomationProperties.SetAutomationId(_remember, "TempoRemember");
            _remember.Toggled += (_, _) =>
            {
                if (_showing) return;
                Commit();
                Player.RememberTempo(_remember.IsOn);
            };

            var panel = new StackPanel { Width = 320, Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = name, Style = Ui.Style("BodyStrongTextBlockStyle") });
            panel.Children.Add(_value);
            panel.Children.Add(row);
            panel.Children.Add(_reset);
            _pitchRow = Switch(_pitch, T("Keep Pitch"), T("When off, the pitch goes up and down with the tempo, as on a record player."));
            panel.Children.Add(_pitchRow);
            panel.Children.Add(Switch(_remember, T("Remember for This Song"),
                T("Otherwise the tempo holds for every song until you go back to 1× or close Songless.")));
            Content = panel;
            Loaded += (_, _) => Player.PropertyChanged += Player_PropertyChanged;
            Unloaded += (_, _) => Player.PropertyChanged -= Player_PropertyChanged;
            Show();
        }

        private SongTempo Shown => _pending ?? Player.Tempo;

        private void Player_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PlayerController.Tempo) or nameof(PlayerController.RemembersTempo)) Show();
        }

        private void Show()
        {
            _showing = true;
            var can = Player.CanSetTempo;
            _value.Text = Label(Shown.Rate);
            _slider.Value = Shown.Rate;
            _pitch.IsOn = Shown.KeepPitch;
            _remember.IsOn = Player.RemembersTempo;
            _reset.IsEnabled = can && (!Shown.IsNormal || Player.RemembersTempo);
            _slider.IsEnabled = _remember.IsEnabled = can;
            _pitch.IsEnabled = can;
            _pitchRow.Visibility = Player.CanFollowPitch ? Visibility.Visible : Visibility.Collapsed;
            _showing = false;
        }

        internal void Commit()
        {
            _rest.Stop();
            if (_pending is not { } tempo) return;
            _pending = null;
            Player.SetTempo(tempo);
            Show();
        }

        private Button StepButton(string glyph, string name, string id, int steps)
        {
            var button = new Button { Style = Ui.Style("BarIconButtonStyle"), Content = glyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetAutomationId(button, id);
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) =>
            {
                _pending = Shown.Moved(steps);
                Show();
                _rest.Start();
            };
            return button;
        }

        private static Grid Switch(ToggleSwitch toggle, string title, string detail)
        {
            toggle.OnContent = toggle.OffContent = null;
            toggle.MinWidth = 0;
            toggle.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(toggle, title);
            AutomationProperties.SetHelpText(toggle, detail);
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = detail, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap },
                },
            });
            Grid.SetColumn(toggle, 1);
            grid.Children.Add(toggle);
            return grid;
        }
    }

    private sealed partial class RateConverter : Microsoft.UI.Xaml.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) => Label(System.Convert.ToDouble(value, CultureInfo.InvariantCulture));
        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }
}

/// <summary>"0.8×" beside the transport while the song doesn't play at 1x; a click goes back to 1x, a right click opens
/// <see cref="TempoPanel"/>. Nothing at 1x, so the players look as they always did.</summary>
internal sealed partial class TempoBadge : Button
{
    private readonly Func<bool> _shows;

    /// <param name="shows">Asked besides the tempo: whether this PC's player is what is shown.</param>
    public TempoBadge(Func<bool>? shows = null)
    {
        _shows = shows ?? (() => true);
        Style = Ui.Style("BarIconButtonStyle");
        Width = double.NaN;
        Height = 28;
        MinWidth = 0;
        Padding = new Thickness(7, 0, 7, 1);
        FontFamily = new FontFamily("Segoe UI Variable");
        FontSize = 12;
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        this.Painted((badge, brush) => badge.Foreground = brush("AccentTextFillColorPrimaryBrush"));
        AutomationProperties.SetAutomationId(this, "TempoBadge");
        ContextFlyout = TempoPanel.Build();
        Click += (_, _) => App.Services.Player.ResetTempo();
        Loaded += (_, _) =>
        {
            App.Services.Player.PropertyChanged -= Player_PropertyChanged;
            App.Services.Player.PropertyChanged += Player_PropertyChanged;
            Update();
        };
        Unloaded += (_, _) => App.Services.Player.PropertyChanged -= Player_PropertyChanged;
        Update();
    }

    private void Player_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerController.Rate)) Update();
    }

    public void Update()
    {
        var rate = App.Services.Player.Rate;
        Visibility = rate != 1 && _shows() ? Visibility.Visible : Visibility.Collapsed;
        if (rate == 1) return;
        var label = TempoPanel.Label(rate);
        Content = label;
        AutomationProperties.SetName(this, $"{F("Tempo {0}", label)}. {T("Back to 1×")}");
        ToolTipService.SetToolTip(this, $"{F("Tempo {0}", label)} · {T("Back to 1×")}");
    }
}
