using Android.Content;
using Android.Views.Accessibility;

namespace Songless.Droid;

/// <summary>Notes for TalkBack.</summary>
public sealed partial class AndroidPlatform
{
    private AccessibilityManager? Access => (AccessibilityManager?)_context.GetSystemService(Context.AccessibilityService);

    public override void Say(string text)
    {
        if (Access is { IsEnabled: true, IsTouchExplorationEnabled: true }) MainActivity.Current?.Window?.DecorView.AnnounceForAccessibility(text);
    }

    public override double NoticeSeconds(double seconds, bool hasButton)
    {
        if (Access is not { IsEnabled: true } access) return seconds;
        if (access.IsTouchExplorationEnabled) seconds = Math.Max(seconds, hasButton ? 10 : 7);
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return seconds;
        var content = AccessibilityContentFlag.Text | (hasButton ? AccessibilityContentFlag.Controls : 0);
        return Math.Max(seconds, access.GetRecommendedTimeoutMillis((int)(seconds * 1000), content) / 1000.0);
    }
}
