using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Step = Songless.Mobile.Lists.Conversion.Step;

namespace Songless.Mobile.Lists;

/// <summary>Convert Playlist: pick a target, watch the songs being matched, check the unsure ones, create
/// (ConvertViews.swift).</summary>
public sealed class ConvertSheet : FormSheet, IStays
{
    private readonly Conversion _work;
    private readonly PreviewPlayer _preview = new();
    private Step _shown;
    private Action? _progress;
    /// <summary>The check's bar and its Songless Playlist switch, after a choice.</summary>
    private Action? _count;
    private bool _showsMatched, _leaves;

    public ConvertSheet(ConvertSource source, ProviderId? target = null)
    {
        _work = new Conversion(source);
        _work.Changed += Show;
        _work.Finished += open =>
        {
            _leaves = true;
            Close();
            open();
        };
        this.While(() => { if (target is { } id && _work.Now == Step.Choosing) _work.Start(id); }, () => { _preview.Stop(); _work.Close(); });
    }

    /// <summary>For screenshots.</summary>
    public Conversion Work => _work;
    public void ShowMatched() { _showsMatched = true; Write(); }
    public void Search(Index song) => Find(_work.Session!.Rows[song], true, () => { });

    public bool Stays => _work.Stays && !_leaves;

    protected override string Title => L.T(_work.IsList ? "Import Playlist" : "Convert Playlist");
    protected override string DoneText => "";
    protected override double BottomRoom => _work.Now is Step.Review or Step.Creating ? 120 : 40;

    public override bool GoBack()
    {
        if (base.GoBack()) { _preview.Stop(); return true; }
        if (!Stays) return false;
        Cancel();
        return true;
    }

    protected override async void Cancel()
    {
        if (_work.Now == Step.Filling) _work.StopFilling();
        else if (_work.Now == Step.Review && _work.Job is not null) _work.BackToStopped();
        else if (_work.Now == Step.Review && _work.HasChanges)
        {
            if (await Ask.YesNoAsync(L.T("Discard this conversion?"), L.T("Nothing is created yet. Your choices are kept for the next time."), L.T("Discard"), destructive: true)) Close();
        }
        else Close();
    }

    /// <summary>Another step is another page; within one only the bar and the numbers move.</summary>
    private void Show()
    {
        if (_shown == _work.Now && _progress is not null) { _progress(); return; }
        _preview.Stop();
        while (!IsOnFirstPage) base.GoBack();
        Write();
    }

    protected override void Fill(Stack into)
    {
        _shown = _work.Now;
        _progress = null;
        Float(null);
        switch (_work.Now)
        {
            case Step.Choosing: Targets(into); break;
            case Step.Loading: Waiting(into, L.T("Loading the songs…")); break;
            case Step.Matching: Matching(into); break;
            case Step.Review or Step.Creating: Review(into); break;
            case Step.Filling: Filling(into); break;
            case Step.Stopped: Stopped(into); break;
            case Step.Deleting: Waiting(into, L.T("Deleting the playlist…")); break;
            case Step.Failed: into.Children.Add(Parts.Unavailable(L.T("Can't Convert"), "exclamationmark.triangle.fill", _work.Message, Look.Tint("orange"))); break;
        }
    }

    internal static void Waiting(Stack into, string text) =>
        into.Children.Add(Ui.Column(18, new Spinner { Width = 30, Height = 30 }.Center(), Ui.Text(text, Style.Body, Look.Secondary).Center()).Pad(0, 200, 0, 0));

    // MARK: Where to

    private void Targets(Stack into)
    {
        Forms.Section(into, null, null, Ui.Column(4, Ui.Text(_work.Source.Title, Style.Headline, lines: 2),
            Ui.Text(_work.Source.Service is { } from ? L.F("On %@", from.DisplayName()) : L.T("Songless Playlist"), Style.Subheadline, Look.Secondary)).Pad(16, 12, 16, 12));
        if (_work.Unfinished is { Count: > 0 } unfinished)
            Forms.Section(into, L.T("Not Finished"), L.T("This conversion broke off. The missing songs go into the same playlist."), [.. unfinished.Select(job =>
                Target(Parts.ServiceMark(job.Target, 34), L.F("Continue on %@", job.Target.DisplayName()),
                    L.F("“%@”: %lld of %lld songs added", job.Title, job.Done, job.Total), () => _work.ShowUnfinished(job)))]);
        Control Service(ProviderId id)
        {
            var reason = _work.Unavailable(id);
            var row = Target(Parts.ColorTile(Look.MarkSymbol(id), reason is null ? Look.Brand(id) : Color.Parse("#8E8E93"), 34), id.DisplayName(), reason, () => _work.Start(id));
            row.IsEnabled = reason is null;
            return row;
        }
        Forms.Section(into, L.T("Convert To"),
            L.T("Each song is looked up on the service by its name, artist and length. You check the songs Songless isn't sure about before anything is created."),
            Service(ProviderId.YouTubeMusic), Service(ProviderId.Spotify), Service(ProviderId.SoundCloud),
            Target(Parts.ColorTile("music.note.list", Look.Accent.Color, 34), L.T("Songless Playlist"), L.T("Keeps every song on its own service."), () => _work.Start(null)));
        Forms.Section(into, null, null, Forms.Switch(_work.OriginTitle, _work.NamesOrigin, on => _work.NamesOrigin = on));
    }

    private static Control Target(Control mark, string title, string? line, Action tapped) => new RowPress
    {
        OnTap = tapped, MinHeight = 56, DisabledOpacity = 0.6,
        Child = Ui.Row(12, mark, Ui.Column(2, Ui.Text(title, lines: 2), line is null ? null : Ui.Text(line, Style.Footnote, Look.Secondary, lines: 3)).Grow()).Pad(16, 8, 16, 8),
    }.Named(title);

    // MARK: Progress

    private static (Control View, Action<double> Set) Bar()
    {
        var done = new Border { Background = Look.Accent, CornerRadius = new(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var track = new Border { Height = 6, CornerRadius = new(3), Background = Look.Fill, ClipToBounds = true, Child = done, Margin = new(24, 0) };
        double part = 0;
        void Place() => done.Width = part * track.Bounds.Width;
        track.SizeChanged += (_, _) => Place();
        return (track, value => { part = Math.Clamp(value, 0, 1); Place(); });
    }

    private void Matching(Stack into)
    {
        var rows = _work.Session!.Rows;
        var (bar, set) = Bar();
        var count = Ui.Text("", Style.Body, Look.Secondary).Center();
        TextBlock sure = Ui.Text("0", Style.Subheadline, weight: FontWeight.SemiBold), unsure = Ui.Text("0", Style.Subheadline, weight: FontWeight.SemiBold);
        into.Children.Add(Ui.Column(18, bar, Ui.Text(L.F("Matching songs on %@…", _work.Target!.Value.DisplayName()), Style.Headline, lines: 2).Centered(), count,
            Ui.Row(18, Ui.Row(6, Ui.Icon("checkmark.circle.fill", 19, Look.Solid(Look.Tint("green"))), sure), Ui.Row(6, Ui.Icon("questionmark.circle.fill", 19, Look.Solid(Look.Tint("orange"))), unsure)).Center()).Pad(0, 190, 0, 0));
        _progress = () =>
        {
            set((double)_work.Matched / Math.Max(1, rows.Count));
            count.Text = L.F("%lld of %lld", _work.Matched, rows.Count);
            sure.Text = rows.Count(r => r.Confidence == SongMatching.Confidence.Confident).ToString();
            unsure.Text = rows.Count(r => r.Confidence == SongMatching.Confidence.Unsure).ToString();
        };
        _progress();
    }

    /// <summary>The playlist exists and gets its songs.</summary>
    private void Filling(Stack into)
    {
        var (bar, set) = Bar();
        var count = Ui.Text("", Style.Body, Look.Secondary).Center();
        into.Children.Add(Ui.Column(18, bar, Ui.Text(L.F("Adding songs on %@…", _work.Target!.Value.DisplayName()), Style.Headline, lines: 2).Centered(), count).Pad(0, 190, 0, 0));
        _progress = () =>
        {
            if (_work.Job is not { } job) return;
            set((double)job.Done / Math.Max(1, job.Total));
            count.Text = L.F("%lld of %lld", job.Done, job.Total);
        };
        _progress();
    }

    /// <summary>It broke off with some songs in: go on, delete the playlist, or leave it as it is.</summary>
    private void Stopped(Stack into)
    {
        if (_work.Job is not { } job) return;
        var state = L.F("%lld of %lld songs added to “%@” on %@.", job.Done, job.Total, job.Title, job.Target.DisplayName());
        into.Children.Add(Parts.Unavailable(L.T("Not Finished"), "pause.fill", _work.Message.Length == 0 ? state : state + "\n\n" + _work.Message, Look.Tint("orange"),
            Parts.Button(L.T("Keep Going"), _work.Resume),
            _work.CanCheckAgain ? Parts.Button(L.T("Check Songs Again"), _work.CheckAgain, prominent: false) : Parts.Button(L.T("Leave It and Make a New Playlist"), _work.StartAnew, prominent: false),
            Parts.Button(L.T("Leave It as It Is"), _work.KeepAsItIs, prominent: false),
            Parts.TextButton(L.T("Delete Playlist"), async () =>
            {
                if (await Ask.YesNoAsync(L.F("Delete “%@” from %@?", job.Title, job.Target.DisplayName()), L.T("This can't be undone."), L.T("Delete Playlist"), destructive: true)) _work.Delete();
            }, Look.Red).Center()).Pad(-20, -50, -20, 0));
    }

    // MARK: The check

    private void Review(Stack into)
    {
        var session = _work.Session!;
        var target = session.Target.Id;
        into.IsEnabled = _work.Now == Step.Review;
        // The playlist of a conversion that broke off has its name already.
        if (session.Job is null) Name(into);
        var sure = session.Group(SongMatching.Confidence.Confident);
        var unsure = session.Group(SongMatching.Confidence.Unsure);
        var missing = session.Group(SongMatching.Confidence.NotFound);
        if (sure.Count > 0)
        {
            var arrow = Ui.Icon(_showsMatched ? "chevron.down" : "chevron.right", 14, Look.Secondary);
            var rows = new Lazy(sure.Count, i => new Row(this, sure[i], matched: true)) { Extent = Row.MatchedHeight, IsVisible = _showsMatched };
            Forms.Section(into, null, sure.Any(r => r.Remembered) ? L.T("Some choices come from an earlier conversion.") : null,
                Ui.Column(0, new RowPress
                {
                    MinHeight = 52,
                    OnTap = () =>
                    {
                        _showsMatched = !_showsMatched;
                        rows.IsVisible = _showsMatched;
                        arrow.Icon = _showsMatched ? "chevron.down" : "chevron.right";
                    },
                    Child = Ui.Row(10, Ui.Icon("checkmark.circle.fill", 20, Look.Solid(Look.Tint("green"))),
                        Ui.Text(sure.Count == 1 ? L.T("1 song matched") : L.F("%lld songs matched", sure.Count)).Grow(), arrow).Pad(16, 8, 16, 8),
                }, rows));
        }
        if (unsure.Count > 0)
        {
            Header(into, "questionmark.circle.fill", "orange", L.F("Check These (%lld)", unsure.Count));
            Forms.Section(into, null, target == ProviderId.Spotify ? L.T("Spotify songs play only in the Spotify app, so their previews play the same song from YouTube Music.") : null,
                [.. unsure.Select(r => new Row(this, r, matched: false))]);
        }
        if (missing.Count > 0)
        {
            Header(into, "xmark.circle.fill", "red", L.F("Not Found (%lld)", missing.Count));
            Forms.Section(into, null, null, [.. missing.Select(r => new Row(this, r, matched: false))]);
        }
        var mix = new Stack();
        into.Children.Add(mix);
        var (bar, create, word, note) = Forms.BigButton("", () => { _preview.Stop(); _work.Create(); }, " ");
        bar.IsEnabled = _work.Now == Step.Review;
        Float(bar);
        (int Foreign, bool AsMix, bool Offered) shown = (-1, false, false);
        _count = () =>
        {
            var count = session.Included.Count;
            note.Text = count == 1 ? L.T("1 song") : L.F("%lld songs", count);
            word.Text = session.Job is not null ? L.T("Keep Going") : session.SaveAsMix ? L.T("Create Songless Playlist") : L.F("Create on %@", target.DisplayName());
            create.IsEnabled = count > 0;
            var now = (Foreign: session.ForeignCount, AsMix: session.SaveAsMix, Offered: session.Job is null && (_work.IsList ? !_work.NeedsMix : session.ForeignCount > 0));
            if (now == shown) return;
            shown = now;
            mix.Children.Clear();
            if (!now.Offered) return;
            Forms.Section(mix, null, now.AsMix || now.Foreign == 0 ? L.T("A Songless Playlist can hold songs from every service; each plays through its own.")
                : now.Foreign == 1 ? L.F("1 song you picked is from another service. A %@ playlist can't hold it, so it's left out; a Songless Playlist can mix services.", target.DisplayName())
                : L.F("%lld songs you picked are from other services. A %@ playlist can't hold them, so they're left out; a Songless Playlist can mix services.", now.Foreign, target.DisplayName()),
                Forms.Switch(L.T("Make a Songless Playlist"), now.AsMix, on => { session.SaveAsMix = on; _count?.Invoke(); }));
        };
        _count();
    }

    private void Name(Stack into)
    {
        if (_work.IsList)
        {
            Forms.Section(into, L.T("Name"), null, Forms.Line(L.T("Playlist Name"), _work.Name, name => _work.Name = name, isName: true));
            return;
        }
        var whole = Ui.Text(_work.FinalName, Style.Body, Look.Secondary);
        var toggle = new Pages.Toggle(_work.NamesOrigin) { Changed = on => { _work.NamesOrigin = on; whole.Text = _work.FinalName; } };
        Forms.Section(into, L.T("Name"), null, Forms.Line(L.T("Playlist Name"), _work.Name, name => { _work.Name = name; whole.Text = _work.FinalName; }, isName: true),
            new Press { Shrink = 1, Dim = 1, MinHeight = 54, OnTap = toggle.Flip, Child = Ui.Row(12, whole.Grow(), toggle).Pad(16, 8, 16, 8) }.Named(_work.OriginTitle));
    }

    private static void Header(Stack into, string icon, string color, string text) =>
        into.Children.Add(Ui.Row(8, Ui.Icon(icon, 19, Look.Solid(Look.Tint(color))), Ui.Text(text, Style.Headline, Look.Secondary)).Pad(16, 0, 16, 8));

    /// <summary>One song of the check. Drawn when it comes near the screen: a long playlist has hundreds, each with covers.
    /// Its height is known before, so nothing moves.</summary>
    private sealed class Row : Decorator
    {
        public const double MatchedHeight = 92;
        private readonly ConvertSheet _sheet;
        private readonly ConvertRow _row;
        private readonly bool _isMatched;

        public Row(ConvertSheet sheet, ConvertRow row, bool matched)
        {
            (_sheet, _row, _isMatched) = (sheet, row, matched);
            Resize();
            if (_isMatched) { Child = Draw(); return; }
            EffectiveViewportChanged += (_, e) =>
            {
                var near = e.EffectiveViewport.Bottom > -400 && e.EffectiveViewport.Y < Height + 400;
                if (!near) Child = null;
                else Child ??= Draw();
            };
        }

        private Conversion Work => _sheet._work;
        private ProviderId Target => Work.Session!.Target.Id;
        private bool IsUnsure => _row.Confidence == SongMatching.Confidence.Unsure;
        private IEnumerable<SongMatching.Candidate> Offered => IsUnsure ? _row.Candidates.Take(5) : [];
        /// <summary>Found by a search of its own.</summary>
        private Track? Own => _row.Choice is { } choice && !_row.Skipped && !Offered.Any(c => c.Track.Id == choice.Id) ? choice : null;
        private bool SaysFailed => _row.Failed && !IsUnsure;

        private void Resize() => Height = _isMatched ? MatchedHeight
            : 12 + 20 + (Offered.Count() + (Own is null ? 0 : 1)) * (CandidateHeight + 6) + (SaysFailed ? 24 : 0) + 6 + 36 + 8;

        private void Again()
        {
            Resize();
            Child = Draw();
            _sheet._count?.Invoke();
        }

        private void Find(bool elsewhere) => _sheet.Find(_row, elsewhere, Again);

        private Control Draw()
        {
            if (_isMatched)
                return new RowPress
                {
                    OnTap = () => Find(false), IsEnabled = !_row.Added,
                    Child = Ui.Column(2, _row.Choice is { } choice && !_row.Skipped ? Candidate(choice) : Ui.Text(L.T("Skipped"), Style.Body, Look.Secondary).Frame(height: CandidateHeight), SourceLine(_row.Source)).Pad(16, 2, 8, 6),
                }.Named(_row.Source.DisplayTitle);
            var column = Ui.Column(6, SourceLine(_row.Source));
            foreach (var (track, _) in Offered)
                column.Children.Add(new Press
                {
                    Shrink = 1, Dim = 0.7, OnTap = () => { Haptics.Selection(); Work.Choose(_row, track); Again(); },
                    Child = Ui.Row(10, Forms.Check(!_row.Skipped && _row.Choice?.Id == track.Id), Candidate(track).Grow()),
                }.Named(track.DisplayTitle));
            if (SaysFailed) column.Children.Add(Ui.Text(L.T("The search didn't go through. Try searching again."), Style.Footnote, Look.Solid(Look.Tint("orange"))).Frame(height: 18));
            if (Own is { } own) column.Children.Add(Ui.Row(10, Forms.Check(true), Candidate(own).Grow()));
            var skip = Word(L.T(_row.Skipped ? "Skipped" : "Skip"), null, () => { Haptics.Selection(); Work.SetSkipped(_row, !_row.Skipped); Again(); }, _row.Skipped ? Look.Secondary : Look.Red);
            column.Children.Add(IsUnsure
                ? Ui.Row(14, Word(L.T("Search…"), "magnifyingglass", () => Find(false)), Ui.Spacer(), skip)
                : Ui.Row(9, Ui.Row(9, Word(L.F("Search %@", Target.DisplayName()), "magnifyingglass", () => Find(false)).Grow(), Word(L.T("Another Service"), "arrow.triangle.swap", () => Find(true))).Leading().Grow(), skip));
            column.IsEnabled = !_row.Added;
            column.Opacity = _row.Added ? 0.5 : 1;
            return column.Pad(16, 12, 8, 8);
        }

        private static Control Word(string text, string? icon, Action tapped, IBrush? color = null) => new Press
        {
            Shrink = 1, Dim = 0.5, Height = 36, OnTap = tapped,
            Child = Ui.Row(5, icon is null ? null : Ui.Icon(icon, 14, color ?? Look.Accent), Ui.Text(text, Style.Footnote, color ?? Look.Accent, FontWeight.SemiBold)).Pad(0, 0, icon is null ? 8 : 0, 0),
        }.Reach(0, 6).Named(text);

        private Control Candidate(Track track) => _sheet.Candidate(track, _row.Source);
    }

    /// <summary>The original song, small: what the match stands in for.</summary>
    private static Control SourceLine(Track track) => Ui.Row(6, track.IsListed ? null : Parts.ServiceTag(track.Provider),
        Ui.Text(string.Join(" — ", new[] { track.DisplayTitle, track.ArtistLine }.Where(s => s.Length > 0)), Style.Footnote, Look.Secondary).Grow(),
        track.Duration is { } length ? Ui.Text(Ui.Clock(Math.Round(length)), Style.Footnote, Look.Secondary) : null).Leading().Frame(height: 20);

    private const double CandidateHeight = 62;

    /// <summary>A match: cover, title, artist and length, what differs from the original, and its preview.</summary>
    private Control Candidate(Track track, Track song)
    {
        var target = _work.Session!.Target.Id;
        var hints = Hints(SongMatching.ScoreByName(track, song)).ToList();
        var line = string.Join(" · ", new[] { track.ArtistLine, track.Duration is { } length ? Ui.Clock(Math.Round(length)) : "" }.Where(s => s.Length > 0));
        return Ui.Row(10, new ArtworkView(track.Artwork) { CornerRadius = 5, Width = 44, Height = 44 },
            Ui.Column(1, Ui.Row(4, Ui.Text(track.DisplayTitle).Grow(), track.IsExplicit ? Parts.ExplicitBadge() : null).Leading(),
                Ui.Row(4, track.Provider != target ? Parts.ServiceTag(track.Provider) : null, Ui.Text(line, Style.Footnote, Look.Secondary)),
                hints.Count == 0 ? null : Ui.Row(4, [.. hints.Select(h => new Border
                {
                    Background = Look.Fill, CornerRadius = new(8), Padding = new(5, 1), VerticalAlignment = VerticalAlignment.Center,
                    Child = Ui.Text(h.Text, Style.Caption2, h.Warns ? Look.Solid(Look.Tint("orange")) : Look.Secondary, FontWeight.SemiBold),
                })])).Grow(),
            _preview.Button(track)).Frame(height: CandidateHeight);
    }

    /// <summary>"+0:12" when the length differs by 2 s or more, and the versions ("Live", "Not Remix"); warning ones where
    /// the original differs.</summary>
    private static IEnumerable<(string Text, bool Warns)> Hints(SongMatching.Score score)
    {
        if (score.LengthDifference is { } d && Math.Abs(d) >= 2) yield return ((d > 0 ? "+" : "−") + Ui.Clock(Math.Abs(d)), Math.Abs(d) > 10);
        foreach (var version in score.CandidateVersions.Union(score.VersionDifference).Order())
            yield return (score.CandidateVersions.Contains(version) ? L.T(version.Label()) : L.F("Not %@", L.T(version.Label())), score.VersionDifference.Contains(version));
    }

    // MARK: One song's own search

    /// <summary>Searches the target or another service for one song, to pick from or to skip it.</summary>
    private void Find(ConvertRow row, bool elsewhere, Action changed)
    {
        var session = _work.Session!;
        var target = session.Target.Id;
        List<ProviderId> services = [target, .. Model.BrowseProviders(ProviderCapabilities.Search).Select(p => p.Id).Where(id => id != target)];
        var service = !elsewhere || services.Count == 1 ? target : services.Skip(1).Contains(row.Source.Provider) ? row.Source.Provider : services[1];
        var query = SongMatching.Query(row.Source);
        var asked = 0;
        var results = new Stack();
        var note = Ui.Text("", Style.Footnote, Look.Secondary, lines: 6).Pad(16, 8, 16, 0);
        var field = Forms.Line(L.T("Search"), query, text => query = text);
        TextInputOptions.SetReturnKeyType(field, TextInputReturnKeyType.Search);
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Search(); } };

        Open(row.Source.DisplayTitle, into =>
        {
            Float(null);
            foreach (var view in new Control[] { results, note, field }) (view.Parent as Panel)?.Children.Remove(view);
            Forms.Card(into, SourceLine(row.Source).Pad(16, 12, 16, 12),
                services.Count < 2 ? null : Forms.Segments([.. services.Select(id => (id, id.DisplayName()))], service, id => { service = id; Search(); }).Pad(12, 10, 12, 10), field);
            into.Children.Add(note);
            into.Children.Add(new Border { Height = 28 });
            into.Children.Add(results);
            Forms.Section(into, null, null, Forms.Button(L.T(row.Skipped ? "Include This Song" : "Skip This Song"), () =>
            {
                _work.SetSkipped(row, !row.Skipped);
                Leave();
            }, color: row.Skipped ? null : Look.Red));
        });
        // What the matching found is shown as it is: no second request for the same answer.
        if (service == target && row.Candidates.Count > 0) List([.. row.Candidates.Select(c => c.Track)]);
        else Search();

        void Leave()
        {
            GoBack();
            changed();
        }

        void Explain() => note.Text = service == target ? "" : L.F("Songs from %@ can only go into a Songless Playlist, which can mix services. A %@ playlist leaves them out.", service.DisplayName(), target.DisplayName());

        async void Search()
        {
            Explain();
            if (query.Trim() is not { Length: > 0 } text || Model.Provider(service) is not { } provider) return;
            var mine = ++asked;
            _preview.Stop();
            results.Children.Clear();
            Forms.Section(results, L.T("Results"), null, new Spinner { Width = 22, Height = 22 }.Center().Pad(0, 18, 0, 18));
            try
            {
                var found = await session.SearchAsync(provider, text);
                if (mine == asked) List([.. SongMatching.Rank(found, row.Source).Ranked.Take(20).Select(c => c.Track)]);
            }
            catch (Exception e)
            {
                Log.Error("convert search", e);
                if (mine != asked) return;
                results.Children.Clear();
                Forms.Section(results, L.T("Results"), null, Forms.Words(L.T("The search didn't go through. Try searching again."), Look.Secondary));
            }
        }

        void List(IReadOnlyList<Track> found)
        {
            Explain();
            results.Children.Clear();
            Forms.Section(results, L.T("Results"), null, found.Count == 0 ? [Forms.Words(L.T("No results"), Look.Secondary)] : [.. found.Select(track => new RowPress
            {
                OnTap = () =>
                {
                    _work.Choose(row, track);
                    if (track.Provider != target && !session.SaveAsMix) Model.Show(L.T("Only a Songless Playlist can hold this song"), "info.circle");
                    Leave();
                },
                Child = Ui.Row(10, Forms.Check(!row.Skipped && row.Choice?.Id == track.Id), Candidate(track, row.Source).Grow()).Pad(16, 2, 8, 2),
            }.Named(track.DisplayTitle))]);
        }
    }
}
