using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenMusic.App.Services;
using OpenMusic.Core;
using VirtualKey = Windows.System.VirtualKey;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Controls;

/// <summary>
/// The row Tempo: how fast the next song plays in the transition, in BPM as heard, or in percent where its beat isn't known.
/// Steps of one with the buttons, tenths with Ctrl or typed in, and the three ways in a menu. What the steps come to is
/// <see cref="TempoRow"/>'s.
/// </summary>
public sealed partial class TransitionEditor
{
    private TempoRow? _tempo;
    private readonly RepeatButton _slower = Nudge("\uE738", T("Slower"), "TransitionTempoSlower", T("Tempo"));
    private readonly RepeatButton _faster = Nudge("\uE710", T("Faster"), "TransitionTempoFaster", T("Tempo"));
    /// <summary>Reads as the other rows' values until the pointer or the keyboard is in it; then it is the number alone.</summary>
    private readonly TextBox _tempoBox = new() { MinHeight = RowHeight, MinWidth = 0, Padding = new Thickness(10, 5, 0, 5), TextAlignment = TextAlignment.Right, IsSpellCheckEnabled = false };
    private readonly DropDownButton _tempoMenu = new() { MinHeight = RowHeight, Padding = new Thickness(0, 0, 8, 0), Margin = new Thickness(-2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
    private readonly MenuFlyout _tempos = new();
    private bool _tempoFocused;
    /// <summary>What was last written into the field; anything else in it is being typed.</summary>
    private string _tempoWritten = "";
    /// <summary>The matching tempo or the song's own was reached: a button or key still held doesn't go past it.</summary>
    private bool _tempoRests;

    [GeneratedRegex(@"[-+−]?\d+(?:[.,]\d+)?")]
    private static partial Regex TypedNumber { get; }

    private void BuildTempo()
    {
        foreach (var (button, up) in new[] { (_slower, false), (_faster, true) })
        {
            // Pressed anew it goes on; a screen reader's click never holds it.
            button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, (_, _) => _tempoRests = false);
            button.Click += (_, _) => StepTempo(up, IsDown(VirtualKey.Control), held: button.IsPressed);
        }
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundDisabled", "TextControlBorderBrush", "TextControlBorderBrushDisabled" }) _tempoBox.Resources[key] = new SolidColorBrush(Colors.Transparent);
        AutomationProperties.SetName(_tempoBox, T("Tempo"));
        AutomationProperties.SetAutomationId(_tempoBox, "TransitionTempo");
        _tempoBox.GotFocus += (_, _) =>
        {
            _tempoFocused = true;
            // Shorter now, the arrow beside it stays where it is.
            _tempoBox.MinWidth = _tempoBox.ActualWidth;
            ShowTempo();
            _tempoBox.SelectAll();
        };
        _tempoBox.LostFocus += (_, _) =>
        {
            // (its own menu for cut and paste)
            if (!_tempoFocused) return;
            TakeTyped();
            (_tempoFocused, _tempoBox.MinWidth) = (false, 0);
            ShowTempo();
        };
        _tempoBox.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                // Not the dialog's: Enter would save, Escape would close it.
                case VirtualKey.Enter:
                    TakeTyped();
                    e.Handled = true;
                    break;
                case VirtualKey.Escape when _tempoBox.Text != _tempoWritten:
                    ShowTempo(anew: true);
                    e.Handled = true;
                    break;
                case VirtualKey.Up or VirtualKey.Down:
                    TakeTyped();
                    if (!e.KeyStatus.WasKeyDown) _tempoRests = false;
                    StepTempo(e.Key == VirtualKey.Up, IsDown(VirtualKey.Control), held: true);
                    e.Handled = true;
                    break;
            }
            if (e.Handled) _tempoBox.SelectAll();
        };
        _tempoBox.Loaded += (_, _) =>
        {
            // Its own cross would lie over the number.
            if (Descendant(_tempoBox, "DeleteButton") is { } cross) cross.MaxWidth = 0;
        };
        Plain(_tempoMenu);
        _tempoMenu.Flyout = _tempos;
        AutomationProperties.SetAutomationId(_tempoMenu, "TransitionTempoMenu");
        _tempos.Opening += (_, _) => FillTempos();
    }

    private static bool IsDown(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static FrameworkElement? Descendant(DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && element.Name == name) return element;
            if (Descendant(child, name) is { } found) return found;
        }
        return null;
    }

    // MARK: What is shown

    /// <summary>One decimal, and that only where it isn't whole.</summary>
    private static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
    private static string Bpm(double value) => F("{0} BPM", Number(Math.Round(value, 1)));
    private static string TempoNumber(TempoRow row) => row.IsPercent ? row.Value.ToString("+0.#;−0.#;0", CultureInfo.CurrentCulture) + " %" : Bpm(row.Value);

    /// <summary>What there is to type over.</summary>
    private string TempoTyped() => _tempo is not { } row ? "" : row.IsPercent ? row.Value.ToString("+0.#;−0.#;0", CultureInfo.CurrentCulture) : Number(row.Value);

    /// <summary>"Automatic · 126 BPM", "124 BPM", "+3 %".</summary>
    private string TempoValue() => _tempo is not { } row ? T("Automatic") : row.Mode != TempoMode.Automatic ? TempoNumber(row)
        // (nothing to say of a tempo that isn't known and isn't changed)
        : row is { IsPercent: true, Value: 0 } ? T("Automatic") : $"{T("Automatic")} · {TempoNumber(row)}";

    /// <param name="anew">Also over what is being typed; else that stays as it is (a beat was measured, the window changed).</param>
    private void ShowTempo(bool anew = false)
    {
        _tempo = _songs?.Tempo(_choice, _taken ?? _plan);
        var can = _tempo is { CanChange: true } && _plan is not null;
        _tempoBox.IsEnabled = _tempoMenu.IsEnabled = can;
        (_slower.IsEnabled, _faster.IsEnabled) = (can && _tempo!.CanLower, can && _tempo!.CanRaise);
        if (anew || !_tempoFocused || _tempoBox.Text == _tempoWritten)
        {
            _tempoWritten = _tempoFocused ? TempoTyped() : TempoValue();
            if (_tempoBox.Text != _tempoWritten) _tempoBox.Text = _tempoWritten;
        }
        AutomationProperties.SetName(_tempoMenu, $"{T("Tempo")}: {TempoValue()}");
    }

    private void FillTempos()
    {
        _tempos.Items.Clear();
        if (_tempo is not { } row) return;
        foreach (var (mode, text, pick, can, id) in new[]
        {
            (TempoMode.Automatic, T("Automatic"), TempoPick.Automatic, true, "auto"),
            (TempoMode.Match, T("Match the Beat"), TempoPick.OnBeat, row.Match is not null, "match"),
            (TempoMode.Own, T("Own Tempo"), TempoPick.Own, true, "own"),
        })
        {
            var item = new RadioMenuFlyoutItem { GroupName = "TransitionTempos", Text = text, IsChecked = row.Mode == mode, IsEnabled = can };
            AutomationProperties.SetAutomationId(item, "TransitionTempo-" + id);
            item.Click += (_, _) => Pace(pick);
            _tempos.Items.Add(item);
        }
    }

    // MARK: Changes

    private void Pace(TempoPick pick)
    {
        Change(_choice.Paced(_plan, pick));
        ShowTempo(anew: true);
        Says(_tempoBox, TempoValue());
    }

    /// <param name="held">By a button or key that may stay down: it rests at the matching tempo and at the song's own.</param>
    private void StepTempo(bool up, bool fine, bool held)
    {
        if (held && _tempoRests || _tempo is not { CanChange: true } row || _plan is null) return;
        var pick = row.Step(up, fine);
        _tempoRests = held && (pick == TempoPick.OnBeat || pick == TempoPick.Own);
        Pace(pick);
    }

    private void TakeTyped()
    {
        if (_tempo is not { } row || _plan is null || _tempoBox.Text == _tempoWritten) return;
        if (TypedNumber.Match(_tempoBox.Text) is { Success: true } typed
            && double.TryParse(typed.Value.Replace('−', '-').Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && row.Typed(value) is { } pick) Pace(pick);
        else ShowTempo(anew: true);
    }

    /// <summary>A value that changed while a button beside it has the focus, for a screen reader.</summary>
    private static void Says(FrameworkElement value, string text)
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged)) return;
        FrameworkElementAutomationPeer.CreatePeerForElement(value)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, text, "TransitionValue");
    }
}
