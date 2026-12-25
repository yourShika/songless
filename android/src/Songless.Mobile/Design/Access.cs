using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Songless.Mobile.PlayerViews;

namespace Songless.Mobile.Design;

internal static class Spoken
{
    /// <summary>The name, state or value of <paramref name="control"/> changed. Avalonia's Android side only looks again at
    /// something whose name is said to be new, and TalkBack goes on reading what was there before.</summary>
    public static void Changed(Control control)
    {
        if (ControlAutomationPeer.FromElement(control) is { } peer) peer.RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, null, peer.GetName());
    }
}

/// <summary>What TalkBack hears of a <see cref="Press"/>: a button with its name, which double-tapping sets off; with a
/// state of on or off where it switches something (<see cref="Press.IsChecked"/>). Its name is the one given
/// (<see cref="Ui.Named"/>), else the words on it. What is inside it reads as part of it, except other buttons (a row's
/// "…"), which stay buttons of their own.</summary>
public class PressPeer(Press owner) : ControlAutomationPeer(owner), IInvokeProvider, IToggleProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
    protected override bool IsControlElementCore() => owner.OnTap is not null || owner.OnHold is not null;
    protected override bool IsContentElementCore() => IsControlElementCore();

    protected override string? GetNameCore()
    {
        var given = base.GetNameCore();
        if (!string.IsNullOrEmpty(given)) return given;
        var words = new List<string>();
        Words(owner, words);
        return words.Count == 0 ? null : string.Join(", ", words.Take(3));
    }

    private static void Words(Visual at, List<string> words)
    {
        foreach (var child in at.GetVisualChildren())
        {
            if (child is Press || child is Control { IsVisible: false }) continue;
            if (child is TextBlock { Text: { Length: > 0 } text }) words.Add(text);
            else Words(child, words);
        }
    }

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore()
    {
        var inner = new List<AutomationPeer>();
        Inner(owner, inner);
        return inner;
    }

    /// <summary>A button in it came or went: Avalonia itself only looks again when its own child changes.</summary>
    public void Refresh() => InvalidateChildren();

    /// <summary>Buttons and other controls of their own inside it; its words are in its name.</summary>
    private static void Inner(Visual at, List<AutomationPeer> peers)
    {
        foreach (var child in at.GetVisualChildren())
        {
            // (What can't be touched is no button: one just fading away.)
            if (child is not Control { IsVisible: true, IsHitTestVisible: true } control) continue;
            if (control is Press or Scrubber or SongOverview or TextBox) peers.Add(CreatePeerForElement(control));
            else Inner(control, peers);
        }
    }

    /// <summary>One of the two, never both: a double tap goes to each one there is, and would switch it on and off again.</summary>
    protected override object? GetProviderCore(Type providerType) =>
        providerType == (owner.IsChecked is null ? typeof(IToggleProvider) : typeof(IInvokeProvider)) ? null : base.GetProviderCore(providerType);

    public void Invoke()
    {
        if (owner.IsEffectivelyEnabled) owner.OnTap?.Invoke();
    }

    public ToggleState ToggleState => owner.IsChecked == true ? ToggleState.On : ToggleState.Off;
    public void Toggle() => Invoke();
}

/// <summary>A number that a button shows and TalkBack can move.</summary>
public interface IStepRange
{
    bool CanChange { get; }
    (double Least, double Most) Ends { get; }
    double Value { get; set; }
}

/// <summary>A value with minus and plus beside it that opens a menu: a slider by one each time, and a button.</summary>
public sealed class StepperPeer(Press owner, IStepRange range) : PressPeer(owner), IRangeValueProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    public bool IsReadOnly => !range.CanChange;
    public double Minimum => range.Ends.Least;
    public double Maximum => range.Ends.Most;
    public double Value => range.Value;
    public double SmallChange => 1;
    public double LargeChange => 5;
    public void SetValue(double value) { if (!IsReadOnly) range.Value = Math.Clamp(value, Minimum, Maximum); }
}

/// <summary>A slider for TalkBack: its name and value. (Avalonia's Android side reads a range but doesn't move it.)</summary>
public sealed class SliderPeer(Views.Slider owner) : ControlAutomationPeer(owner), IRangeValueProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    protected override bool IsControlElementCore() => true;

    public bool IsReadOnly => !owner.IsEffectivelyEnabled;
    public double Minimum => owner.From;
    public double Maximum => owner.To;
    public double Value => owner.Value;
    public double SmallChange => owner.Step > 0 ? owner.Step : (owner.To - owner.From) / 100;
    public double LargeChange => SmallChange * 5;
    public void SetValue(double value) { if (!IsReadOnly) owner.Take(value); }
}

/// <summary>The song's position for TalkBack: "Position", how far in, and swiping up or down moves 10 seconds.</summary>
public sealed class ScrubberPeer(Scrubber owner, Func<double> length, Func<double> now, Action<double> seek) : ControlAutomationPeer(owner), IRangeValueProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    protected override bool IsControlElementCore() => true;
    protected override string? GetNameCore() => base.GetNameCore() is { Length: > 0 } given ? given : L.T("Position");
    protected override string? GetHelpTextCore() => L.F("%@ of %@", Ui.Clock(now()), Ui.Clock(length()));

    public bool IsReadOnly => length() <= 0;
    public double Minimum => 0;
    public double Maximum => Math.Max(0, length());
    public double Value => Math.Clamp(now(), 0, Maximum);
    public double LargeChange => 30;
    public double SmallChange => 10;
    public void SetValue(double value) { if (!IsReadOnly) seek(Math.Clamp(value, 0, Maximum)); }
}

/// <summary>A whole song in the transition editor: the place chosen in it, as a slider (Ending song, 1:23.45).</summary>
internal sealed class SongOverviewPeer(SongOverview owner) : ControlAutomationPeer(owner), IRangeValueProvider
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    protected override bool IsControlElementCore() => true;
    protected override string? GetHelpTextCore() => owner.Said;

    public bool IsReadOnly => owner.Range is null;
    public double Minimum => owner.Range?.First ?? 0;
    public double Maximum => owner.Range?.Last ?? 0;
    public double Value => owner.Place;
    public double SmallChange => owner.Beat;
    public double LargeChange => owner.Beat * 4;
    public void SetValue(double value) { if (!IsReadOnly) owner.Go(value); }
}
