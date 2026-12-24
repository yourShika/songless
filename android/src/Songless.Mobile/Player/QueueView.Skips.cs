using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenMusic.Core;

namespace Songless.Mobile.PlayerViews;

/// <summary>Songs of the queue that will be skipped: they can't play, and there is no copy of them.</summary>
public sealed partial class QueueView
{
    /// <summary>The songs that will be skipped and since when they are here, so a row that is made anew on the way fades on
    /// from where it was.</summary>
    private readonly Dictionary<Guid, DateTime> _skipped = [];
    /// <summary>What the list was written for.</summary>
    private List<(Guid, string, string, string?)>? _shown;
    /// <summary>How many of the songs to come have a row of their own above the list's.</summary>
    private int _own;
    /// <summary>The list is written again only for a song that will be skipped: the next one's transition opens its line.</summary>
    private bool _settles;

    private List<(Guid, string, string, string?)> Shown() =>
    [
        (default, _player.CurrentContext?.Title ?? "", $"{_player.Autoplay} {_player.RepeatsPlaylist}", _player.CurrentEntry?.Uid.ToString()),
        .. _player.Queue.Select(e => (e.Uid, e.Track.Id, e.Track.Title, e.PlaysFor?.Id)),
    ];

    private void Follow()
    {
        NoteSkipped(isNew: _shown is not null);
        if (_moving) { _dragged?.Changed(); return; }
        if (_shown is null || !_shown.SequenceEqual(Shown()))
        {
            Write();
            return;
        }
        StepBack();
    }

    /// <summary>The player says so when a song will be skipped, or won't any more, without a change of its queue.</summary>
    private void FollowSkips()
    {
        var id = Guid.Empty;
        this.While(() => id = _player.AddChangeHandler(change =>
        {
            if (change != PlayerChange.Queue || _moving) return;
            NoteSkipped(isNew: true);
            StepBack();
        }), () => _player.RemoveChangeHandler(id));
    }

    /// <summary>The same songs in the same places: nothing is made anew, only what will be skipped steps back.</summary>
    private void StepBack()
    {
        foreach (var row in _column.GetVisualDescendants().OfType<QueueRow>()) row.Skips();
        if (_player.UpNext is { Count: > 0 } next && Next(next) + 1 != _own) DispatcherTimer.RunOnce(Settle, TimeSpan.FromSeconds(FlowMarkMotion.GoSeconds + 0.1));
    }

    /// <summary>Another song is the next one that plays: once everything stands still, it gets the row the transition is
    /// shown in.</summary>
    private void Settle()
    {
        if (!_moving && this.IsAttachedToVisualTree() && _player.UpNext is { Count: > 0 } next && Next(next) + 1 != _own) Write(settles: true);
    }

    private void NoteSkipped(bool isNew)
    {
        var now = _player.UpNext.Where(e => _player.IsPassedOver(e.Uid)).Select(e => e.Uid).ToHashSet();
        foreach (var old in _skipped.Keys.Where(k => !now.Contains(k)).ToList()) _skipped.Remove(old);
        foreach (var uid in now) _skipped.TryAdd(uid, isNew ? DateTime.UtcNow : DateTime.MinValue);
    }

    /// <summary>The place of the next song that plays, the first when all of the next few will be skipped.</summary>
    private int Next(IReadOnlyList<QueueEntry> next)
    {
        for (var i = 0; i < Math.Min(next.Count, 12); i++) if (!_player.IsPassedOver(next[i].Uid)) return i;
        return 0;
    }

    /// <summary>A row's words and cover while its song will be skipped: the title and the cover step back, and the line below
    /// says so in the artist's place. Nothing changes its place or height.</summary>
    private sealed class SkipWords(Control row, Control art)
    {
        private readonly TextBlock _words = Ui.Text(L.T("Will be skipped"), Style.Subheadline, Look.White(0.6)).Do(t => (t.Opacity, t.IsHitTestVisible) = (0, false));
        private Control? _title, _by;
        private Motion? _fade;

        public Control In(Control title, Control by)
        {
            (_title, _by) = (title, by);
            return new Panel { Children = { by, _words } };
        }

        /// <param name="since">Null: it plays.</param>
        public void Follow(DateTime? since)
        {
            _fade ??= new Motion(row, v =>
            {
                art.Opacity = _title!.Opacity = 1 - 0.55 * v;
                (_by!.Opacity, _words.Opacity) = (1 - v, v);
            }) { Fades = true };
            var goal = since is null ? 0 : 1;
            var seconds = Motion.Calm ? FlowMarkMotion.CalmSeconds : FlowMarkMotion.WordsSeconds;
            var done = since is { } at ? Math.Clamp((DateTime.UtcNow - at).TotalSeconds / seconds, 0, 1) : 0;
            if (!row.IsAttachedToVisualTree())
            {
                _fade.Set(since is null ? 0 : done);
                return;
            }
            if (_fade.Value == goal || _fade.IsRunning && _fade.Goal == goal) return;
            _fade.Ease(goal, Math.Max(0.05, since is null ? seconds : seconds * (1 - done)));
        }
    }
}
