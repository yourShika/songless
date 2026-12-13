using OpenMusic.App.Services;
using OpenMusic.App.ViewModels;
using OpenMusic.Core;
using OpenMusic.Core.Support;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>What the listener can change about a song's lyrics (iOS LyricsTools.swift): when they run, which ones they are,
/// and the translation below each line.</summary>
public sealed partial class LyricsView
{
    /// <summary>The song whose lyrics are being moved: the bar shows, and a click on a line says "sung now".</summary>
    private static string? _timing;
    private static event Action? TimingChanged;
    /// <summary>"Windows can't translate" was closed; it comes back with the next start.</summary>
    private static bool _noteClosed;

    private TextBlock? _offsetText, _offsetNote;
    private Button? _offsetReset;

    private static LyricsService Service => App.Services.Lyrics;

    private bool IsTiming => _timing is not null && _timing == ViewModel.LyricsTrack?.Id && ViewModel.HasLyrics && ViewModel.CurrentLyrics is { IsSynced: true };

    internal static void SetTiming(string? track)
    {
        if (_timing == track) return;
        _timing = track;
        TimingChanged?.Invoke();
    }

    private void PrepareTools()
    {
        var options = T("Lyrics Options");
        AutomationProperties.SetName(OptionsButton, options);
        ToolTipService.SetToolTip(OptionsButton, options);
        ChooseButton.Content = T("Choose Lyrics…");
        TimingHost.SizeChanged += (_, _) => MakeRoom();
        NoteHost.SizeChanged += (_, _) => MakeRoom();
    }

    private void UpdateTools()
    {
        ChooseButton.Visibility = !ViewModel.HasLyrics && !ViewModel.LyricsFailed && ViewModel.LyricsTrack is not null && ViewModel.LyricsStatus == T("No lyrics for this song")
            ? Visibility.Visible : Visibility.Collapsed;
        var timing = IsTiming;
        if (timing && TimingHost.Child is null) TimingHost.Child = TimingBar();
        TimingHost.Visibility = timing ? Visibility.Visible : Visibility.Collapsed;
        if (timing) ShowOffset();
        UpdateNote();
        MakeRoom();
    }

    /// <summary>The lyrics end above the timing bar or the note, instead of running on behind it.</summary>
    private void MakeRoom()
    {
        var host = TimingHost.Visibility == Visibility.Visible ? TimingHost : NoteHost.Visibility == Visibility.Visible ? NoteHost : null;
        var room = host is null ? 0 : host.ActualHeight + host.Margin.Bottom + 6;
        if (Lines.Margin.Bottom == room) return;
        Lines.Margin = new Thickness(0, 0, 0, room);
        KaraokeStage.Margin = KaraokeStage.Margin with { Bottom = room };
    }

    /// <summary>How much of the foot of the window a timing bar takes: a toast stays above it.</summary>
    internal static double TimingBarRoom()
    {
        lock (Instances)
            return Instances.Max(w => w.TryGetTarget(out var v) && v.TimingHost.Visibility == Visibility.Visible && v.TimingHost.ActualHeight > 0 && v.ActualWidth > 0
                ? v.TimingHost.ActualHeight + v.TimingHost.Margin.Bottom : (double?)0) ?? 0;
    }

    // MARK: The menu

    private void Options_Click(object sender, RoutedEventArgs e) => Menu()?.ShowAt(OptionsButton);

    private void Choose_Click(object sender, RoutedEventArgs e) => Choose();

    private void Choose()
    {
        if (ViewModel.LyricsTrack is { } track) _ = LyricsVersionsDialog.ShowAsync(XamlRoot, track);
    }

    internal MenuFlyout? Menu()
    {
        if (ViewModel.LyricsTrack is not { } track) return null;
        var menu = new MenuFlyout();
        if (ViewModel.CurrentLyrics is { IsSynced: true })
        {
            var offset = Service.Offset(track);
            var timing = new MenuFlyoutItem { Text = T("Lyrics Timing"), Icon = new FontIcon { Glyph = "" } };
            if (offset != 0) timing.KeyboardAcceleratorTextOverride = LyricsService.OffsetLabel(offset);
            AutomationProperties.SetAutomationId(timing, "LyricsTimingItem");
            timing.Click += (_, _) => SetTiming(track.Id);
            menu.Items.Add(timing);
        }
        var choose = new MenuFlyoutItem { Text = T("Choose Lyrics…"), Icon = new FontIcon { Glyph = "" } };
        AutomationProperties.SetAutomationId(choose, "ChooseLyricsItem");
        choose.Click += (_, _) => Choose();
        menu.Items.Add(choose);
        menu.Items.Add(new MenuFlyoutSeparator());
        var values = App.Services.Settings.Values;
        var translate = new ToggleMenuFlyoutItem { Text = T("Translate Lyrics"), IsChecked = values.LyricsTranslate };
        AutomationProperties.SetAutomationId(translate, "TranslateLyricsItem");
        translate.Click += (_, _) =>
        {
            _noteClosed = false;
            Service.SetTranslates(translate.IsChecked);
            UpdateMode();
        };
        menu.Items.Add(translate);
        if (values.LyricsTranslate)
        {
            var into = new MenuFlyoutSubItem { Text = T("Translate into") };
            void Add(string code, string name)
            {
                var item = new RadioMenuFlyoutItem { Text = name, GroupName = "LyricsLanguage", IsChecked = values.LyricsTranslateTo == code };
                item.Click += (_, _) =>
                {
                    Service.SetTarget(code);
                    UpdateMode();
                };
                into.Items.Add(item);
            }
            Add("", T("App Language"));
            foreach (var (code, name) in LyricsService.Languages) Add(code, name);
            menu.Items.Add(into);
        }
        return menu;
    }

    // MARK: Timing

    private void SungNow(LyricRow row)
    {
        if (ViewModel.LyricsTrack is not { } track || row.Line.Time is not { } time) return;
        Took(Service.Sync(track, time, ViewModel.LyricsTime));
    }

    private static void Took(bool saved)
    {
        if (!saved) ShellPage.Current.ShowNotice(T("This couldn't be saved: there are too many songs with their own lyrics settings."), InfoBarSeverity.Error);
    }

    private StackPanel TimingBar()
    {
        Button Step(int ms)
        {
            var label = LyricsService.OffsetLabel(ms);
            var button = new Button { Content = label, MinWidth = 0, Padding = new Thickness(7, 6, 7, 6), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(button, $"LyricsStep{ms}");
            AutomationProperties.SetName(button, ms > 0 ? F("Lyrics {0} later", label) : F("Lyrics {0} earlier", label));
            button.Click += (_, _) =>
            {
                if (ViewModel.LyricsTrack is { } track) Took(Service.SetOffset(track, LyricsOffset.Moved(Service.Offset(track), ms)));
            };
            return button;
        }
        _offsetText = new TextBlock { FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetLiveSetting(_offsetText, AutomationLiveSetting.Polite);
        _offsetNote = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), HorizontalAlignment = HorizontalAlignment.Center };
        var value = new StackPanel { Children = { _offsetText, _offsetNote } };
        // The style is for icons: its font has no letters.
        _offsetReset = new Button { Content = value, Width = 72, Height = 42, Padding = new Thickness(2), Style = Ui.Style("BarIconButtonStyle"), FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("XamlAutoFontFamily") };
        AutomationProperties.SetAutomationId(_offsetReset, "LyricsOffsetReset");
        ToolTipService.SetToolTip(_offsetReset, T("Back to the original times"));
        _offsetReset.Click += (_, _) => { if (ViewModel.LyricsTrack is { } track) Took(Service.SetOffset(track, 0)); };
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var child in new UIElement[] { Step(-LyricsOffset.Large), Step(-LyricsOffset.Small), _offsetReset, Step(LyricsOffset.Small), Step(LyricsOffset.Large) })
            steps.Children.Add(child);

        var hint = new TextBlock { Text = T("Click the line you hear right now."), Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var done = new Button { Content = T("Done"), MinWidth = 0, Padding = new Thickness(10, 4, 10, 4) };
        AutomationProperties.SetAutomationId(done, "LyricsTimingDone");
        done.Click += (_, _) => SetTiming(null);
        Grid.SetColumn(done, 1);
        var top = new Grid { ColumnSpacing = 12, Children = { hint, done } };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return new StackPanel { Spacing = 8, Children = { top, steps } };
    }

    private void ShowOffset()
    {
        if (_offsetText is null || _offsetNote is null || _offsetReset is null || ViewModel.LyricsTrack is not { } track) return;
        var offset = Service.Offset(track);
        _offsetText.Text = LyricsService.OffsetLabel(offset);
        _offsetNote.Text = offset == 0 ? T("Original") : offset > 0 ? T("Later") : T("Earlier");
        _offsetReset.IsEnabled = offset != 0;
        AutomationProperties.SetName(_offsetReset, $"{T("Lyrics Timing")}: {_offsetText.Text}, {_offsetNote.Text}");
    }

    // MARK: Translation

    /// <summary>Says plainly where translations come from, while one is wanted and not there.</summary>
    private void UpdateNote()
    {
        var shows = !IsTiming && !_noteClosed && ViewModel.HasLyrics && ViewModel.LyricsTrack is { } track && ViewModel.FoundLyrics is { } found && Service.MissesTranslation(track, found);
        if (shows && NoteHost.Child is null)
        {
            var text = new TextBlock { Style = Ui.Style("OpenMusicSecondaryCaptionStyle"), TextWrapping = TextWrapping.Wrap, Text = NoTranslation };
            AutomationProperties.SetAutomationId(text, "NoTranslationNote");
            var close = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Style = Ui.Style("BarIconButtonStyle"), Padding = new Thickness(6), MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(close, T("Close"));
            close.Click += (_, _) =>
            {
                _noteClosed = true;
                UpdateNote();
            };
            Grid.SetColumn(close, 1);
            var row = new Grid { ColumnSpacing = 8, Children = { text, close } };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            NoteHost.Child = row;
        }
        NoteHost.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        MakeRoom();
    }

    internal static string NoTranslation => T("No translation here yet. Windows can't translate lyrics by itself. When you open this song's lyrics on your iPhone with Translate Lyrics on, the translation made there shows here too, through Songless Hub.");
}
