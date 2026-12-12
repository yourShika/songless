using OpenMusic.App.Controls;
using OpenMusic.App.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Pages;

/// <summary>Settings › Appearance: theme tiles, color schemes (presets or your own gradient), lyrics, shortcuts.</summary>
public sealed partial class SettingsPage
{
    private StackPanel? _look;
    private int _customStop;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _saveLater;

    private void BuildAppearancePage()
    {
        _look = new StackPanel { Spacing = 4 };
        Body.Children.Add(_look);
        BuildLook();
    }

    private void BuildLook()
    {
        var look = _look!;
        look.Children.Clear();
        var values = S.Settings.Values;

        // Theme: like Windows, light, or one of three darks.
        look.Children.Add(Header(T("Theme")));
        var themes = Wrap(112, 104);
        void ThemeTile(string id, string title, Brush fill, bool picked, Action pick, string? glyph = null)
        {
            var swatch = new Grid { Width = 64, Height = 64, CornerRadius = new CornerRadius(12), Background = fill, BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color(0x33, 0x80, 0x80, 0x80)) };
            if (glyph is not null) swatch.Children.Add(new FontIcon { Glyph = glyph, FontSize = 22 });
            themes.Children.Add(Tile(id, title, swatch, picked, () => { pick(); Changed(rebuild: true); }));
        }
        var dark = values.Theme == "dark";
        var system = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
        system.GradientStops.Add(new GradientStop { Color = Colors.White, Offset = 0.5 });
        system.GradientStops.Add(new GradientStop { Color = Appearance.Parse("#FF0E171D"), Offset = 0.5 });
        ThemeTile("system", T("System"), system, values.Theme is not ("dark" or "light"), () => SetTheme("system"));
        ThemeTile("light", T("Light"), new SolidColorBrush(Colors.White), values.Theme == "light", () => SetTheme("light"));
        ThemeTile("songless", T("Dark"), new SolidColorBrush(Appearance.Parse("#FF0E171D")), dark && values.DarkBase == "songless", () => { values.DarkBase = "songless"; SetTheme("dark"); });
        ThemeTile("graphite", T("Graphite"), new SolidColorBrush(Appearance.Parse("#FF1E1F22")), dark && values.DarkBase == "graphite", () => { values.DarkBase = "graphite"; SetTheme("dark"); });
        ThemeTile("black", T("Black"), new SolidColorBrush(Colors.Black), dark && values.DarkBase == "black", () => { values.DarkBase = "black"; SetTheme("dark"); });
        look.Children.Add(themes);

        // Color schemes.
        look.Children.Add(Header(T("Color Scheme")));
        look.Children.Add(new TextBlock { Text = T("Colors the whole window with a gradient. Pick one, or make your own."), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 6) });
        var schemes = Wrap(76, 76);
        Grid Swatch(Brush? fill, string? glyph)
        {
            var swatch = new Grid { Width = 60, Height = 60, CornerRadius = new CornerRadius(12), Background = fill ?? Appearance.ThemeBrush("CardBackgroundFillColorDefaultBrush"), BorderThickness = new Thickness(1), BorderBrush = Appearance.ThemeBrush("CardStrokeColorDefaultBrush") };
            if (glyph is not null) swatch.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, Foreground = fill is null ? Appearance.ThemeBrush("TextFillColorPrimaryBrush") : new SolidColorBrush(Colors.White) });
            return swatch;
        }
        schemes.Children.Add(Tile("scheme-none", T("None"), Swatch(null, ""), values.Scheme.Length == 0, () => { values.Scheme = ""; Changed(rebuild: true); }));
        schemes.Children.Add(Tile("scheme-custom", T("Your Own"), Swatch(Appearance.Gradient(values.SchemeColors, values.SchemeAngle), ""), values.Scheme == "custom",
            () => { values.Scheme = "custom"; Changed(rebuild: true); }));
        foreach (var preset in Appearance.Presets)
            schemes.Children.Add(Tile("scheme-" + preset.Id, T(preset.Name), Swatch(Appearance.Gradient(preset.Colors, 135), null), values.Scheme == preset.Id,
                () => { values.Scheme = preset.Id; Changed(rebuild: true); }));
        look.Children.Add(schemes);

        if (values.Scheme.Length > 0)
        {
            var editor = new StackPanel { Spacing = 14, Padding = new Thickness(18, 16, 18, 18), CornerRadius = new CornerRadius(8), Background = Appearance.ThemeBrush("CardBackgroundFillColorDefaultBrush"), BorderBrush = Appearance.ThemeBrush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0) };
            if (values.Scheme == "custom") editor.Children.Add(ColorEditor(values));
            editor.Children.Add(SliderRow(T("Direction"), 0, 360, 15, values.SchemeAngle, v => $"{v}°", v => { values.SchemeAngle = v; Changed(rebuild: false); }, "SchemeAngle"));
            editor.Children.Add(SliderRow(T("Strength"), 10, 100, 5, values.SchemeIntensity, v => $"{v} %", v => { values.SchemeIntensity = v; Changed(rebuild: false); }, "SchemeStrength"));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var surprise = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = T("Surprise Me") } } } };
            AutomationProperties.SetAutomationId(surprise, "SchemeSurprise");
            surprise.Click += (_, _) =>
            {
                values.SchemeColors = Appearance.Random();
                values.SchemeAngle = System.Random.Shared.Next(0, 24) * 15;
                values.Scheme = "custom";
                _customStop = 0;
                Changed(rebuild: true);
            };
            var reset = new Button { Content = T("Reset") };
            AutomationProperties.SetAutomationId(reset, "SchemeReset");
            reset.Click += (_, _) =>
            {
                values.Scheme = "";
                values.SchemeAngle = 135;
                values.SchemeIntensity = 60;
                Changed(rebuild: true);
            };
            buttons.Children.Add(surprise);
            buttons.Children.Add(reset);
            editor.Children.Add(buttons);
            look.Children.Add(editor);
        }

        // Accent color.
        look.Children.Add(Header(T("Accent Color")));
        look.Children.Add(new TextBlock { Text = T("Buttons, sliders and the playing song. Automatic matches your color scheme, or the song's cover when there is none."), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, -4, 0, 6) });
        var accents = Wrap(76, 76);
        var accent = OpenMusic.Core.Support.AccentShades.Valid(values.Accent);
        Brush AccentFill(string choice) => new SolidColorBrush(AccentColor.ToColor(ActualTheme == ElementTheme.Light ? AccentColor.Shades(choice).Dark1 : AccentColor.Shades(choice).Light2));
        void AccentTile(string id, string title, string choice, bool picked, string? glyph = null)
        {
            var swatch = Swatch(AccentFill(choice), glyph);
            if (glyph is not null && swatch.Children[0] is FontIcon icon) icon.Foreground = Appearance.ThemeBrush("TextOnAccentFillColorPrimaryBrush");
            accents.Children.Add(Tile("accent-" + id, title, swatch, picked, () => { values.Accent = choice; Changed(rebuild: true); }));
        }
        var own = accent.StartsWith('#') && AccentColor.Presets.All(p => p.Hex != accent);
        AccentTile("auto", T("Automatic"), "auto", accent == "auto", "\uE790");
        AccentTile("songless", "Songless", "songless", accent == "songless");
        foreach (var (name, hex) in AccentColor.Presets) AccentTile(name.ToLowerInvariant(), T(name), hex, accent == hex);
        // Your own starts from the color showing now.
        AccentTile("custom", T("Your Own"), own ? accent : AccentColor.Current.Base.Hex, own, "\uE70F");
        look.Children.Add(accents);
        if (own)
        {
            var picker = new ColorPicker
            {
                Color = Appearance.Parse(accent),
                IsAlphaEnabled = false,
                IsMoreButtonVisible = false,
                IsColorSliderVisible = true,
                IsColorChannelTextInputVisible = false,
                IsHexInputVisible = true,
                ColorSpectrumShape = ColorSpectrumShape.Box,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0),
            };
            AutomationProperties.SetAutomationId(picker, "AccentPicker");
            picker.ColorChanged += (_, e) =>
            {
                values.Accent = new OpenMusic.Core.Support.AccentShades.Rgb(e.NewColor.R, e.NewColor.G, e.NewColor.B).Hex;
                Changed(rebuild: false);
            };
            look.Children.Add(picker);
        }

        // Lyrics.
        look.Children.Add(Header(T("Lyrics")));
        look.Children.Add(Card("\uE8D2", T("Lyrics Style"), T("How the full lyrics move from line to line."),
            Combo(Karaoke.Styles.Select(s => (s.Id, s.Title)).ToList(), Karaoke.Styles.Any(s => s.Id == values.LyricsStyle) ? values.LyricsStyle : "classic",
                tag => { values.LyricsStyle = tag; S.Settings.Save(); LyricsView.NotifyLookChanged(); ShowStylePreview(tag); }, "LyricsStyleBox")));
        look.Children.Add(StylePreview(values.LyricsStyle));
        look.Children.Add(Card("", T("Lyrics Size"), T("In the pane, Now Playing and full screen"),
            Combo([("small", T("Small")), ("medium", T("Medium")), ("large", T("Large")), ("huge", T("Extra Large"))], values.LyricsSize,
                tag => { values.LyricsSize = tag; S.Settings.Save(); LyricsView.NotifyLookChanged(); }, "LyricsSizeBox")));
        look.Children.Add(Card("", T("Lyrics Alignment"), T("Where the lines sit"),
            Combo([("left", T("Left")), ("center", T("Centered"))], values.LyricsAlign,
                tag => { values.LyricsAlign = tag; S.Settings.Save(); LyricsView.NotifyLookChanged(); }, "LyricsAlignBox")));
        look.Children.Add(Card("", T("Cover in Full-Screen Lyrics"), T("The cover, the song and its controls beside the lyrics"),
            Toggle(values.FullscreenCover, on => { values.FullscreenCover = on; S.Settings.Save(); }, "FullscreenCoverSwitch")));

        AddLyricsCards(look);

        look.Children.Add(Header(T("More")));
        look.Children.Add(Card("", T("Keyboard Shortcuts"), T("Ctrl+/ shows them any time"),
            Plain(T("Show"), "ShowShortcuts", () => Shortcuts.ShowDialogAsync())));
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _styleTimer;
    private Grid? _stylePreview;

    /// <summary>A few made-up lines on a dark card, sung over and over in the chosen style (iOS <c>LyricsStylePreview</c>),
    /// with what the style does under them.</summary>
    private FrameworkElement StylePreview(string style)
    {
        _stylePreview = new Grid { CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 2, 0, 6) };
        AutomationProperties.SetAutomationId(_stylePreview, "LyricsStylePreview");
        AutomationProperties.SetName(_stylePreview, T("Preview"));
        ShowStylePreview(style);
        if (_styleTimer is null)
        {
            _styleTimer = DispatcherQueue.CreateTimer();
            _styleTimer.Interval = TimeSpan.FromSeconds(1.8);
            _styleTimer.Tick += (_, _) => StepStylePreview();
            Unloaded += (_, _) => _styleTimer.Stop();
            Loaded += (_, _) => { if (_stylePreview is not null) _styleTimer.Start(); };
        }
        _styleTimer.Start();
        return _stylePreview;
    }

    private int _styleActive;

    private void ShowStylePreview(string style)
    {
        if (_stylePreview is not { } host) return;
        host.Children.Clear();
        var shownStyle = !Motion.Allowed && style is "bounce" or "wave" ? "classic" : style;
        var fill = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
        fill.GradientStops.Add(new GradientStop { Color = Color(0xFF, 0x38, 0x1F, 0x33), Offset = 0 });
        fill.GradientStops.Add(new GradientStop { Color = Color(0xFF, 0x12, 0x17, 0x29), Offset = 1 });
        host.Background = fill;
        host.RequestedTheme = ElementTheme.Dark;
        var lines = new StackPanel { Padding = new Thickness(22, 18, 22, 10), IsHitTestVisible = false };
        string[] texts = [T("City lights are calling"), T("We run until the morning"), T("Every word a little louder"), T("Sing it back to me")];
        for (var i = 0; i < texts.Length; i++)
        {
            var line = new LyricLineView { StyleOverride = shownStyle, AccentOverride = Color(0xFF, 0xFF, 0x8F, 0x61), Kind = "preview" };
            line.SetPreview(texts[i], i);
            lines.Children.Add(line);
        }
        var detail = Karaoke.Styles.FirstOrDefault(s => s.Id == style).Detail ?? "";
        lines.Children.Add(new TextBlock { Text = detail, Foreground = new SolidColorBrush(Color(0xB3, 0xFF, 0xFF, 0xFF)), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        lines.Children.Add(new TextBlock { Text = T("With Reduce Motion on, Bounce and Wave fade like Classic. Karaoke, in the full lyrics, fills each line word by word in any style."),
            Foreground = new SolidColorBrush(Color(0x80, 0xFF, 0xFF, 0xFF)), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) });
        host.Children.Add(lines);
        foreach (var line in lines.Children.OfType<LyricLineView>()) line.Update(_styleActive, animate: false);
    }

    private void StepStylePreview()
    {
        if (_stylePreview?.Children.FirstOrDefault() is not StackPanel lines || _stylePreview.XamlRoot is null) return;
        _styleActive = (_styleActive + 1) % 4;
        foreach (var line in lines.Children.OfType<LyricLineView>()) line.Update(_styleActive, animate: true);
    }

    private static void SetTheme(string tag)
    {
        S.Settings.Values.Theme = tag;
        App.MainWindow?.SetTheme(tag switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default });
    }

    /// <summary>Applies the look at once; saves now (a tile) or shortly after the last move (a slider, the picker).</summary>
    private void Changed(bool rebuild)
    {
        Appearance.Apply();
        if (rebuild)
        {
            S.Settings.Save();
            BuildLook();
            return;
        }
        _saveLater ??= DispatcherQueue.CreateTimer();
        _saveLater.Interval = TimeSpan.FromMilliseconds(500);
        _saveLater.IsRepeating = false;
        _saveLater.Tick -= SaveLater;
        _saveLater.Tick += SaveLater;
        _saveLater.Start();
    }

    private void SaveLater(Microsoft.UI.Dispatching.DispatcherQueueTimer timer, object args) => S.Settings.Save();

    /// <summary>Your own scheme: its colors as chips (pick one to change it, add up to five, remove), and the picker.</summary>
    private FrameworkElement ColorEditor(AppSettings.Data values)
    {
        if (values.SchemeColors.Count == 0) values.SchemeColors = ["#FF52127A", "#FFC2185B"];
        _customStop = Math.Clamp(_customStop, 0, values.SchemeColors.Count - 1);
        var panel = new StackPanel { Spacing = 12 };
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var preview = new Border { Height = 36, CornerRadius = new CornerRadius(8), Background = Appearance.Gradient(values.SchemeColors, 90) };
        panel.Children.Add(preview);
        for (var i = 0; i < values.SchemeColors.Count; i++)
        {
            var index = i;
            var picked = i == _customStop;
            var chip = new Button
            {
                Width = 40,
                Height = 40,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(20),
                Background = new SolidColorBrush(Appearance.Parse(values.SchemeColors[i])),
                BorderThickness = new Thickness(picked ? 3 : 1),
                BorderBrush = picked ? Appearance.ThemeBrush("TextFillColorPrimaryBrush") : Appearance.ThemeBrush("CardStrokeColorDefaultBrush"),
            };
            AutomationProperties.SetName(chip, F("Color {0}", i + 1));
            chip.Click += (_, _) => { _customStop = index; BuildLook(); };
            chips.Children.Add(chip);
        }
        if (values.SchemeColors.Count < 5)
        {
            var add = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = T("Add Color") } } }, Height = 40, Margin = new Thickness(8, 0, 0, 0) };
            add.Click += (_, _) =>
            {
                values.SchemeColors.Add(Appearance.Random()[0]);
                _customStop = values.SchemeColors.Count - 1;
                Changed(rebuild: true);
            };
            chips.Children.Add(add);
        }
        if (values.SchemeColors.Count > 1)
        {
            var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Height = 40, Width = 40, Padding = new Thickness(0) };
            AutomationProperties.SetName(remove, T("Remove Color"));
            ToolTipService.SetToolTip(remove, T("Remove Color"));
            remove.Click += (_, _) =>
            {
                values.SchemeColors.RemoveAt(_customStop);
                _customStop = Math.Max(0, _customStop - 1);
                Changed(rebuild: true);
            };
            chips.Children.Add(remove);
        }
        panel.Children.Add(chips);
        var picker = new ColorPicker
        {
            Color = Appearance.Parse(values.SchemeColors[_customStop]),
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorSliderVisible = true,
            IsColorChannelTextInputVisible = false,
            IsHexInputVisible = true,
            ColorSpectrumShape = ColorSpectrumShape.Box,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(picker, "SchemePicker");
        picker.ColorChanged += (_, e) =>
        {
            if (_customStop >= values.SchemeColors.Count) return;
            values.SchemeColors[_customStop] = Appearance.Hex(e.NewColor);
            preview.Background = Appearance.Gradient(values.SchemeColors, 90);
            if (chips.Children[_customStop] is Button chip) chip.Background = new SolidColorBrush(e.NewColor);
            Changed(rebuild: false);
        };
        panel.Children.Add(picker);
        return panel;
    }

    private static FrameworkElement SliderRow(string title, int min, int max, int step, int value, Func<int, string> text, Action<int> changed, string id)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
        var shown = new TextBlock { Text = text(value), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(shown, 1);
        grid.Children.Add(label);
        grid.Children.Add(shown);
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, SnapsTo = Microsoft.UI.Xaml.Controls.Primitives.SliderSnapsTo.StepValues, Value = value };
        AutomationProperties.SetName(slider, title);
        AutomationProperties.SetAutomationId(slider, id);
        slider.ValueChanged += (_, e) =>
        {
            var v = (int)Math.Round(e.NewValue);
            shown.Text = text(v);
            changed(v);
        };
        return new StackPanel { Spacing = 2, Children = { grid, slider } };
    }

    private static VariableSizedWrapGrid Wrap(double width, double height) => new()
    {
        Orientation = Orientation.Horizontal,
        ItemWidth = width,
        ItemHeight = height,
        Margin = new Thickness(0, 2, 0, 6),
    };

    /// <summary>A tile: its swatch, a check and a ring when picked, the name under it (or as a tooltip).</summary>
    private static Button Tile(string id, string title, FrameworkElement swatch, bool picked, Action pick)
    {
        var holder = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        holder.Children.Add(swatch);
        var ring = new Border
        {
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(-4),
            BorderThickness = new Thickness(picked ? 2 : 0),
            BorderBrush = Appearance.ThemeBrush("AccentFillColorDefaultBrush"),
            IsHitTestVisible = false,
        };
        holder.Children.Add(ring);
        if (picked)
        {
            var check = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = Appearance.ThemeBrush("AccentFillColorDefaultBrush"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -8, -8, 0),
                Child = new FontIcon { Glyph = "", FontSize = 11, Foreground = Appearance.ThemeBrush("TextOnAccentFillColorPrimaryBrush") },
            };
            holder.Children.Add(check);
        }
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(holder);
        if (swatch.Width >= 64)
            content.Children.Add(new TextBlock { Text = title, Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(4),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetAutomationId(button, "Look-" + id);
        if (picked) AutomationProperties.SetItemStatus(button, T("Selected"));
        ToolTipService.SetToolTip(button, title);
        button.Click += (_, _) => pick();
        return button;
    }

    private static Windows.UI.Color Color(byte a, byte r, byte g, byte b) => Windows.UI.Color.FromArgb(a, r, g, b);
}
