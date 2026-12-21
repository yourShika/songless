#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
namespace OpenMusic.App.Services;
internal static class SelfTestA11y
{
    static IEnumerable<DependencyObject> Roots() => VisualTreeHelper.GetOpenPopupsForXamlRoot(ShellPage.Current.XamlRoot).Select(p => (DependencyObject)p.Child).Where(c => c is not null).Append(ShellPage.Current);
    static bool Shown(FrameworkElement e)
    {
        if (e.ActualWidth <= 0 || e.ActualHeight <= 0) return false;
        for (DependencyObject? d = e; d is not null; d = VisualTreeHelper.GetParent(d)) if (d is UIElement u && (u.Visibility != Visibility.Visible || u.Opacity < 0.02)) return false;
        return true;
    }
    static string Path(DependencyObject e)
    {
        var s = new List<string>();
        for (DependencyObject? d = e; d is not null && s.Count < 5; d = VisualTreeHelper.GetParent(d))
            if (d is FrameworkElement f && (f.Name.Length > 0 || d == e || d is UserControl or Page)) s.Add(d.GetType().Name + (f.Name.Length > 0 ? "#" + f.Name : ""));
        return string.Join(" < ", s);
    }
    public static async Task<bool> Run(string command, string arg)
    {
        switch (command)
        {
            case "audit-names":
            {
                var seen = new HashSet<string>();
                int n = 0, bad = 0;
                foreach (var c in Roots().SelectMany(r => SelfTest.FindAll<Control>(r)).Where(c => c.IsTabStop && c.IsEnabled && Shown(c)))
                {
                    var peer = FrameworkElementAutomationPeer.CreatePeerForElement(c);
                    if (peer is null) continue;
                    n++;
                    var name = peer.GetName();
                    var small = c.ActualWidth < 24 || c.ActualHeight < 24;
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("OpenMusic.") || name.StartsWith("Microsoft.") || name.Any(x => x is >= '\uE000' and <= '\uF8FF') || small)
                        if (small ? seen.Add(Path(c)) : true) { bad++; Log.Info($"audit: {arg} {(small ? "SMALL" : "NONAME")} [{name}] id={AutomationProperties.GetAutomationId(c)} {c.ActualWidth:0}x{c.ActualHeight:0} txt=\"{string.Join('|', SelfTest.FindAll<TextBlock>(c).Select(t => t.Text).Take(3))}\" idx={(c is ListViewItem li ? ItemsControl.ItemsControlFromItemContainer(li)?.IndexFromContainer(li) : -1)} content={(c as ContentControl)?.Content?.GetType().Name} {Path(c)}"); }
                }
                Log.Info($"audit: {arg} focusable {n}, bad {bad}");
                return true;
            }
            case "audit-trim":
            {
                var seen = new HashSet<string>();
                foreach (var t in Roots().SelectMany(r => SelfTest.FindAll<TextBlock>(r)).Where(t => t.IsTextTrimmed && Shown(t)))
                    if (seen.Add(t.Text)) Log.Info($"audit: {arg} TRIM \"{t.Text}\" {t.ActualWidth:0}x{t.ActualHeight:0} {Path(t)}");
                return true;
            }
            case "audit-tab":
            {
                var o = new FindNextElementOptions { SearchRoot = ShellPage.Current.XamlRoot.Content };
                // From what has the focus (full screen focuses its Play), else from the first stop of the window.
                if (FocusManager.GetFocusedElement(ShellPage.Current.XamlRoot) is not Control { FocusState: not FocusState.Unfocused }
                    && FocusManager.FindFirstFocusableElement(ShellPage.Current.XamlRoot.Content) is Control first) first.Focus(FocusState.Keyboard);
                var line = new List<string>();
                object? start = null;
                for (var i = 0; i < 90; i++)
                {
                    await Task.Delay(15);
                    var f = FocusManager.GetFocusedElement(ShellPage.Current.XamlRoot);
                    if (f is null) break;
                    if (i == 0) start = f; else if (ReferenceEquals(f, start)) { line.Add("<loop>"); break; }
                    var fe = (FrameworkElement)f;
                    var p = fe.TransformToVisual(ShellPage.Current).TransformPoint(default);
                    line.Add($"{FrameworkElementAutomationPeer.CreatePeerForElement(fe)?.GetName()}({fe.GetType().Name} {p.X:0},{p.Y:0})");
                    if (!FocusManager.TryMoveFocus(FocusNavigationDirection.Next, o)) { line.Add("<end>"); break; }
                }
                Log.Info($"audit: {arg} TAB {line.Count}: " + string.Join(" → ", line));
                return true;
            }
        }
        return false;
    }
}
#endif
