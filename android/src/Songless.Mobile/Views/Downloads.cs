using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Views;

public static class DownloadViews
{
    /// <summary>Runs <paramref name="changed"/> while the view is on screen: at once, and after the downloads changed, once
    /// for many changes in a row.</summary>
    public static T OnDownloads<T>(this T view, Action changed) where T : Control
    {
        var (due, shown) = (false, false);
        void Soon()
        {
            if (due) return;
            due = true;
            Dispatcher.UIThread.Post(() => { due = false; if (shown) changed(); }, DispatcherPriority.Background);
        }
        return view.While(() => { shown = true; AppModel.Current.Downloads.Changed += Soon; changed(); }, () => { shown = false; AppModel.Current.Downloads.Changed -= Soon; });
    }

    public static TextBlock Line(string text) => Ui.Text(text, Style.Subheadline, Look.Secondary);
}

/// <summary>How far something is: a thin bar.</summary>
public sealed class ProgressLine : Control
{
    private double _value;

    public ProgressLine(Color color) => (Color, Height) = (color, 4);

    public Color Color { get; }
    public double Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (Math.Abs(_value - value) < 0.002) return;
            _value = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var (w, h) = (Bounds.Width, Bounds.Height);
        context.DrawRectangle(Look.Fill, null, new RoundedRect(new Rect(0, 0, w, h), h / 2));
        if (_value > 0) context.DrawRectangle(Look.Solid(Color), null, new RoundedRect(new Rect(0, 0, Math.Max(h, w * _value), h), h / 2));
    }
}

public static partial class Parts
{
    /// <summary>The mark of a downloaded song in a list.</summary>
    private static Control DownloadMark(Track track)
    {
        var mark = Ui.Icon("arrow.down.circle.fill", 13, Look.Secondary);
        return mark.OnDownloads(() => mark.IsVisible = Model.Downloads.IsDownloaded(track));
    }

    /// <summary>A page that couldn't load without a connection points to the downloads, which still play.</summary>
    internal static Control Offline(Action again)
    {
        var tryAgain = Button(L.T("Try Again"), again, prominent: Model.Downloads.SavedSongs.Count == 0);
        return Unavailable(L.T("You're Offline"), "wifi.slash", L.T("Downloaded songs play without a connection."), Look.Tint("orange"),
            Model.Downloads.SavedSongs.Count == 0 ? [tryAgain] : [Button(L.T("Show Downloads"), () => Model.Open(new Pages.DownloadsPage())), tryAgain]);
    }
}

public static partial class Menus
{
    /// <summary>Download, Cancel Download (with how far it is) or Remove Download.</summary>
    private static IEnumerable<MenuLine> DownloadLines(Track track)
    {
        // A file of the listener's is on the phone anyway.
        if (OwnShare.IsOwnOrFor(track)) yield break;
        var downloads = Model.Downloads;
        switch (downloads.StatusOf(track, out var progress))
        {
            case DownloadCenter.Status.Downloaded:
                if (downloads.Smart.IsSmart(track)) yield return new(L.T("Keep Download"), "arrow.down.circle", () => downloads.Smart.Keep([track]));
                yield return new(L.T("Remove Download"), "trash", () => downloads.Remove(track), Destructive: true);
                break;
            case DownloadCenter.Status.Queued:
                yield return new(L.T("Cancel Download (Waiting)"), "xmark.circle", () => downloads.Cancel(track));
                break;
            case DownloadCenter.Status.Downloading:
                yield return new(L.F("Cancel Download (%@)", progress.ToString("P0", L.Culture)), "xmark.circle", () => downloads.Cancel(track));
                break;
            default:
                if (track.IsPlayable || track.Extra.ContainsKey("substituteFor")) yield return new(L.T("Download"), "arrow.down.circle", () => Model.Download(MediaItem.Of(track)));
                break;
        }
    }

    private static MenuLine Download(MediaItem item) => new(L.T("Download"), "arrow.down.circle", () => Model.Download(item));

    /// <summary>Download and Keep Downloaded in the menu of an own playlist.</summary>
    public static IEnumerable<MenuLine> Downloads(Mix mix)
    {
        if (mix.Tracks.Count == 0) yield break;
        var (downloads, kept) = (Model.Downloads, KeptCollection.Of(mix));
        // (a playlist of nothing but files has nothing to download)
        if (mix.Tracks.All(OwnShare.IsOwnOrFor)) yield break;
        var missing = mix.Tracks.Where(t => t.IsPlayable && !OwnShare.IsOwnOrFor(t) && !downloads.IsDownloaded(t)).ToList();
        yield return missing.Count == 0 ? new(L.T("Downloaded"), "arrow.down.circle.fill", () => Model.Open(new Pages.DownloadsPage()))
            : new(L.T("Download"), "arrow.down.circle", () => Model.TellDownloading(downloads.Download(missing)));
        yield return downloads.IsKept(kept) ? new(L.T("Stop Keeping Downloaded"), "arrow.down.circle.dotted", () => downloads.StopKeeping(kept))
            : new(L.T("Keep Downloaded"), "arrow.down.circle.dotted", () => Model.TellDownloading(downloads.Keep(kept, mix.Tracks)));
    }
}

/// <summary>Under the buttons of an album or playlist: Download, how far it is, or Downloaded, and Keep Downloaded
/// (CollectionDownloadRow).</summary>
public sealed class DownloadRow : Panel
{
    private static AppModel Model => AppModel.Current;
    private static DownloadCenter Center => Model.Downloads;

    private readonly Func<IReadOnlyList<Track>> _tracks;
    private readonly KeptCollection _collection;
    private readonly PageTint _tint;
    private readonly Func<bool>? _isPartial;
    private readonly Func<Task<IReadOnlyList<Track>>>? _all;
    private readonly int? _total;
    private bool _loading;
    private string _shown = "";
    /// <summary>What says how far it is.</summary>
    private Control? _further;

    /// <param name="isPartial">Later pages of the list aren't loaded yet; null when <paramref name="tracks"/> are all.</param>
    /// <param name="all">Loads the pages left and returns every song.</param>
    /// <param name="total">How many the service says there are.</param>
    public DownloadRow(Func<IReadOnlyList<Track>> tracks, KeptCollection collection, PageTint tint, Func<bool>? isPartial = null, Func<Task<IReadOnlyList<Track>>>? all = null, int? total = null)
    {
        (_tracks, _collection, _tint, _isPartial, _all, _total) = (tracks, collection, tint, isPartial, all, total);
        Margin = new Thickness(Ui.Gutter, 0, Ui.Gutter, 16);
        this.OnDownloads(() => Write());
    }

    private bool _compact;
    /// <summary>Only a round button (an album beside Play and Shuffle); what it has to say is in <see cref="Notes"/>, and
    /// Keep Offline in the page's menu (<see cref="KeepLine"/>).</summary>
    public bool Compact
    {
        get => _compact;
        init
        {
            _compact = value;
            if (!value) return;
            Margin = default;
            VerticalAlignment = VerticalAlignment.Center;
        }
    }

    /// <summary>With <see cref="Compact"/>: smart downloads and failed ones, when there are any.</summary>
    public Stack Notes { get; } = new Stack { Spacing = 2, Margin = new Thickness(Ui.Gutter, 0, Ui.Gutter, 8), IsVisible = false };

    /// <summary>"Keep Offline" for a menu, checked while it is kept.</summary>
    public MenuLine KeepLine()
    {
        var kept = Center.IsKept(_collection);
        return new(L.T(_collection.Kind == "album" ? "Keep Offline" : "Keep Downloaded"), "arrow.down.circle.dotted", () =>
        {
            Haptics.Selection();
            if (kept) Center.StopKeeping(_collection);
            else WithAll(songs => Center.Keep(_collection, songs));
        }, Checked: kept);
    }

    private bool IsPartial => _isPartial?.Invoke() == true;

    /// <summary>More of the list is loaded.</summary>
    public void Again() => Write();

    private void Write(bool anyway = false)
    {
        var playable = _tracks().Where(t => t.IsPlayable && !OwnShare.IsOwnOrFor(t)).ToList();
        IsVisible = playable.Count > 0;
        if (playable.Count == 0) return;
        var state = Center.StateOf(playable);
        var ids = Center.Smart.Ids;
        var smart = ids.Count == 0 ? [] : playable.Where(t => ids.Contains(DownloadCenter.SongId(t))).ToList();
        var failed = playable.Where(t => Center.StatusOf(t) == DownloadCenter.Status.Failed).ToList();
        var kept = Center.IsKept(_collection);
        // Written anew only when something it says changed, so the switch isn't taken away while it slides.
        var further = L.F("Downloading: %lld of %lld", state.Done, state.Total);
        var now = $"{(state.IsDownloading ? "" : state)}|{state.IsDownloading}|{smart.Count}|{failed.Count}|{kept}|{_loading}|{IsPartial}|{L.Culture.Name}|{Look.IsDark}";
        if (now == _shown && !anyway)
        {
            // Song by song only the number changes: the spinner turns on, and nothing goes away under a finger.
            if (_further is not null && state.IsDownloading) Say(further);
            return;
        }
        _shown = now;
        _further = null;

        Control Small(string text, IBrush? color = null) => Ui.Text(text, Style.Subheadline, color, FontWeight.SemiBold);
        Control Action(string text, Action act, IBrush? color = null) =>
            new Press { Child = Small(text, color ?? _tint.Accent), OnTap = act, Shrink = 1, Dim = 0.5, Height = 44 }.Named(text);
        static Control Turning() => new Spinner { Width = 18, Height = 18 }.At(HorizontalAlignment.Left);

        Control first;
        if (_loading) first = Ui.Row(8, Turning(), Small(L.T("Loading the whole list…"), Look.Secondary));
        else if (state.IsComplete && !IsPartial)
            first = Ui.Row(8, Ui.Icon("arrow.down.circle.fill", 18, _tint.Accent), Small(L.T("Downloaded"), _tint.Accent).Grow(), Action(L.T("Remove Downloads"), AskRemove, Look.Red));
        else if (state.IsDownloading) first = Ui.Row(8, Turning(), (_further = Small(further, Look.Secondary)).Grow());
        else
        {
            var load = new Press
            {
                Shrink = 1, Dim = 0.5, Height = 44, OnTap = () => WithAll(songs => Model.TellDownloading(Center.Download(songs))),
                Child = Ui.Row(7, Ui.Icon("arrow.down.circle", 18, _tint.Accent), Small(L.T(state.Done == 0 ? "Download" : "Download the Rest"), _tint.Accent)),
            }.Named(L.T("Download"));
            first = Ui.Row(8, load, state.Done == 0 ? null : Small(!IsPartial ? L.F("%lld of %lld on this phone", state.Done, state.Total)
                : _total > state.Done ? L.F("%lld of about %lld on this phone", state.Done, _total.Value) : L.F("%lld on this phone so far", state.Done), Look.Secondary).Grow());
        }
        Control Note(string symbol, string text, string action, Action act) => Ui.Row(8, Ui.Icon(symbol, 16, Look.Secondary), Ui.Text(text, Style.Subheadline, Look.Secondary, lines: 2).Grow(), Action(action, act));
        Control? smartNote = smart.Count == 0 ? null : Note("sparkles", smart.Count == 1 ? L.T("1 song is a smart download and may be removed again") : L.F("%lld songs are smart downloads and may be removed again", smart.Count),
            L.T("Keep Download"), () => Center.Smart.Keep(smart));
        Control? failedNote = failed.Count == 0 ? null : Note("exclamationmark.triangle.fill", failed.Count == 1 ? L.T("1 song couldn't be downloaded") : L.F("%lld songs couldn't be downloaded", failed.Count),
            L.T("Try Again"), () => Center.Download(failed));
        if (Compact)
        {
            Children.Clear();
            Children.Add(_further = Round(state, IsPartial));
            Notes.Children.Clear();
            if (smartNote is not null) Notes.Children.Add(smartNote);
            if (failedNote is not null) Notes.Children.Add(failedNote);
            Notes.IsVisible = Notes.Children.Count > 0;
            return;
        }

        var toggle = new Pages.Toggle(kept)
        {
            Changed = on =>
            {
                Haptics.Selection();
                if (on) WithAll(songs => Center.Keep(_collection, songs));
                else Center.StopKeeping(_collection);
            },
        };
        // An album gets no new songs: there the switch keeps all of it on the phone.
        var keep = L.T(_collection.Kind == "album" ? "Keep Offline" : "Keep Downloaded");
        Children.Clear();
        Children.Add(Ui.Column(2, first.Frame(height: 44), smartNote, failedNote,
            new Press { Shrink = 1, Dim = 1, Height = 44, OnTap = toggle.Flip, Child = Ui.Row(8, Ui.Icon("arrow.down.circle.dotted", 18, Look.Label), Ui.Text(keep, Style.Subheadline).Grow(), toggle) }.Named(keep)));
    }

    private void Say(string further)
    {
        if (_further is TextBlock text) text.Text = further;
        else _further?.Named(further);
    }

    /// <summary>The round button: Download, how far it is, or Downloaded (a tap offers to remove them).</summary>
    private Control Round(CollectionDownloads state, bool partial)
    {
        var done = state.IsComplete && !partial;
        var busy = _loading || state.IsDownloading;
        var name = busy ? L.F("Downloading: %lld of %lld", state.Done, state.Total) : done ? L.T("Downloaded") : L.T(state.Done == 0 ? "Download" : "Download the Rest");
        Control inner = busy ? new Spinner { Width = 20, Height = 20, Foreground = _tint.Accent } : Ui.Icon(done ? "arrow.down.circle.fill" : "arrow.down.circle", 22, _tint.Accent);
        return new Press
        {
            Width = 48, Height = 48, Shrink = 0.9, Dim = 0.7,
            OnTap = busy ? null : done ? AskRemove : () => WithAll(songs => Model.TellDownloading(Center.Download(songs))),
            Child = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Background = Look.Fill, Child = inner.Center() },
        }.Named(name);
    }

    /// <summary>Runs it with every song of the list; the pages left are loaded first.</summary>
    private async void WithAll(Action<IReadOnlyList<Track>> act)
    {
        if (_all is null || !IsPartial) { act(_tracks()); return; }
        if (_loading) return;
        _loading = true;
        Write();
        IReadOnlyList<Track>? songs = null;
        try { songs = await _all(); } catch (Exception e) { Model.Report(e); }
        _loading = false;
        if (songs is not null) act(songs);
        Write(anyway: true);
    }

    private void AskRemove() => Ask.Show(L.T("Remove these downloads?"), L.T("The songs stay in the album or playlist and play online."),
        (L.T("Remove Downloads"), true, () => Center.RemoveAll(_tracks(), _collection)), (L.T("Cancel"), false, null));
}

/// <summary>Over every tab while there is no connection: what still works; a tap opens the downloads (OfflineBanner).</summary>
public sealed class OfflinePill : Panel
{
    public const double Room = 42;
    private readonly Motion _slide;

    public OfflinePill()
    {
        VerticalAlignment = VerticalAlignment.Top;
        HorizontalAlignment = HorizontalAlignment.Center;
        IsVisible = false;
        _slide = new Motion(this, v =>
        {
            Opacity = Math.Clamp(v, 0, 1);
            RenderTransform = new TranslateTransform(0, (v - 1) * 40);
            IsVisible = v > 0.01;
        });
    }

    public void Show(bool on, bool atOnce)
    {
        if (on) Write();
        if (atOnce) _slide.Set(on ? 1 : 0);
        else _slide.Spring(on ? 1 : 0, 0.4, 0.85);
    }

    /// <summary>In the colors and the language of now.</summary>
    public void Write()
    {
        var savedOnly = AppModel.Current.Downloads.SavedOnly;
        var title = L.T(savedOnly ? "Saved Only" : "Offline");
        Children.Clear();
        Children.Add(new Press
        {
            Shrink = 0.96, Dim = 0.85, OnTap = () => { if (Shell.Current.Stack.Top is not Pages.DownloadsPage) AppModel.Current.Open(new Pages.DownloadsPage()); },
            Child = new Glass
            {
                CornerRadius = 17, Height = 34, Tint = Look.GlassTint.Mix(Look.Tint("orange"), 0.25),
                Child = Ui.Row(7, Ui.Icon(savedOnly ? "arrow.down.circle" : "wifi.slash", 15, Look.Solid(Look.Tint("orange"))), Ui.Text(title, Style.Footnote, weight: FontWeight.SemiBold),
                    Ui.Text(L.T("Downloaded songs still play."), Style.Footnote, Look.Secondary), Ui.Icon("chevron.right", 11, Look.Tertiary)).PadX(14),
            },
        }.Named(title + ". " + L.T("Downloaded songs still play.")));
    }
}
