using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.Lists;

/// <summary>The rules of a smart playlist: examples to start from, the rules, the order and how many, and under it the songs
/// they find right now; how many that are stays at the bottom while the rules change (SmartEditor.swift).</summary>
public sealed class SmartEditor : FormSheet
{
    private static readonly SmartKind[] Kinds =
    [
        SmartKind.Played, SmartKind.Unheard, SmartKind.YearAgo, SmartKind.Liked, SmartKind.Added, SmartKind.Artist, SmartKind.Title, SmartKind.Service, SmartKind.Length, SmartKind.Tempo,
        SmartKind.Key, SmartKind.Energy, SmartKind.Downloaded,
    ];

    private readonly Guid? _id;
    private readonly Guid _seed;
    /// <summary>Order, limit and the rest; the rules themselves are in <see cref="_rules"/>.</summary>
    private SmartRules _base = null!;
    private List<SmartRule> _rules = [];
    private string _name = "";
    /// <summary>The name an example gave, so that another example may change it.</summary>
    private string _named = "";
    private IReadOnlyList<Track> _found = [];
    private IReadOnlyList<string> _artists = [];
    private bool _looking = true, _saving;
    private int _ask;
    private readonly DispatcherTimer _later;
    private readonly Stack _songs = new();
    private readonly TextBlock _count = Ui.Text("", Style.Subheadline, weight: FontWeight.SemiBold, lines: 2).Centered();
    private readonly Spinner _busy = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _notes;

    /// <param name="id">Null: a new playlist.</param>
    public SmartEditor(Guid? id)
    {
        _id = id;
        _seed = id ?? Guid.NewGuid();
        if (id is { } known && Model.Smart.Get(known) is { } rules) Take(rules);
        else Take(SmartText.Examples[0]);
        _later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _later.Tick += (_, _) => { _later.Stop(); Look(); };
        Float(Forms.Pill(_busy, _count));
        void More() => Ask();
        this.While(() => { Model.Smart.LikedRead += More; Ask(); Artists(); }, () => { Model.Smart.LikedRead -= More; _later.Stop(); _ask++; });
    }

    protected override string Title => L.T(_id is null ? "New Smart Playlist" : "Smart Playlist");
    protected override string DoneText => L.T(_id is null ? "Create" : "Save");
    protected override double BottomRoom => 90;

    private SmartRules Rules => _base with { Rules = [.. _rules] };
    private bool IsEmpty => _rules.All(r => !r.IsComplete);

    private void Take(SmartRules rules)
    {
        _base = rules with { Rules = [] };
        _rules = [.. rules.Rules];
    }

    /// <summary>Starts over from an example; the name follows, unless the listener wrote one.</summary>
    private void Take(SmartText.Example example)
    {
        Take(example.Rules);
        if (_name == _named || string.IsNullOrWhiteSpace(_name)) _name = _named = example.Title;
    }

    // MARK: Looking

    private async void Artists() => _artists = await Model.Smart.ArtistsAsync();

    /// <summary>The rules changed: the songs follow a moment later.</summary>
    private void Ask()
    {
        _ask++;
        _looking = true;
        Tell();
        _later.Stop();
        _later.Start();
    }

    private async void Look()
    {
        var mine = _ask;
        try
        {
            var found = await Model.Smart.PreviewAsync(Rules, _seed);
            if (mine != _ask) return;
            _found = found;
        }
        catch (Exception e)
        {
            if (mine != _ask) return;
            Log.Error("smart playlist", e);
        }
        _looking = false;
        Tell();
        Songs();
    }

    private void Tell()
    {
        CanDone = !IsEmpty && !_saving;
        _busy.IsVisible = _looking;
        _count.Text = IsEmpty ? L.T("Add a rule to see songs here.")
            : _found.Count == 0 ? L.T(_looking ? "Songs Found" : "No song fits right now.")
            : L.F("Finds now: %@", L.F("%lld songs", _found.Count) + ", " + Length(_found.Sum(t => t.Duration ?? 0)));
        if (_notes is null) return;
        _notes.Text = Notes();
        _notes.IsVisible = _notes.Text.Length > 0;
    }

    private static string Length(double seconds)
    {
        var minutes = (int)Math.Round(seconds / 60);
        return minutes >= 60 ? L.F("%lld hr %lld min", minutes / 60, minutes % 60) : L.F("%lld min", minutes);
    }

    private void Songs()
    {
        _songs.Children.Clear();
        if (_found.Count == 0) return;
        var songs = _found;
        Forms.Section(_songs, L.T("Songs Found"), null, new Views.Lazy(songs.Count, i => Forms.Song(songs[i])) { Extent = Forms.SongHeight });
    }

    private string Notes()
    {
        var notes = new List<string>();
        if (_rules.Any(r => r.Known is SmartKind.Tempo or SmartKind.Key or SmartKind.Energy) || _base.KnownOrder == SmartOrder.Tempo)
            notes.Add(L.T("Songless knows a song's tempo once Flow measured it, when it played or was downloaded. Nothing is loaded to measure it."));
        if (_rules.Any(r => r.Known == SmartKind.Energy))
            notes.Add(L.T("Energy is a rough guess from tempo, loudness and brightness, 0 calm to 100 driving."));
        if (_rules.Any(r => r.Known == SmartKind.Added) || _base.KnownOrder == SmartOrder.Newest)
            notes.Add(L.T("The services don't say when you added a song. It counts from the day Songless first saw it."));
        return string.Join("\n", notes);
    }

    // MARK: The form

    protected override void Fill(Stack into)
    {
        if (_id is null)
        {
            Forms.Section(into, null, L.T("The playlist fills itself with songs Songless knows: the ones you played, liked, downloaded or have in a Songless playlist."),
                Forms.Line(L.T("Playlist Name"), _name, text => _name = text, isName: true));
            into.Children.Add(Ui.Text(L.T("Start From"), Style.Headline, Design.Look.Secondary).Pad(16, 0, 16, 8));
            var row = Ui.Row(10, [.. SmartText.Examples.Select(Card)]);
            row.Margin = new Thickness(16, 0);
            into.Children.Add(new ScrollViewer
            {
                Content = row, Height = 132, Margin = new Thickness(-16, 0, -16, 28),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            });
        }
        Forms.Section(into, L.T("Rules"), null, Forms.Picker(L.T("Songs Must Fit"), [(true, L.T("All Rules")), (false, L.T("Any Rule"))], _base.All, all => { _base = _base with { All = all }; Ask(); }));
        for (var i = 0; i < _rules.Count; i++)
        {
            var at = i;
            var host = new Stack();
            into.Children.Add(host);
            Write();
            void Write()
            {
                host.Children.Clear();
                Forms.Section(host, null, null, [.. Fields(at, Write), Forms.Button(L.T("Remove Rule"), () => { _rules.RemoveAt(at); this.Write(); Ask(); }, color: Design.Look.Red)]);
            }
        }
        Forms.Section(into, null, null, Forms.Button(L.T("Add Rule"), () =>
        {
            var kind = Kinds.Cast<SmartKind?>().FirstOrDefault(k => _rules.All(r => r.Known != k)) ?? SmartKind.Artist;
            _rules.Add(Fresh(kind));
            Write();
            Ask();
        }, "plus"));
        Forms.Section(into, L.T("Songs"), null,
            Forms.Picker(L.T("Order"), [.. Enum.GetValues<SmartOrder>().Select(o => (o.Name(), SmartText.Name(o)))], _base.Order, order => { _base = _base with { Order = order }; Ask(); }),
            Forms.Number(L.T("At Most"), L.T("No Limit"), _base.Limit, most => { _base = _base with { Limit = most is { } n ? (int)Math.Min(n, 100_000) : null }; Ask(); }),
            Forms.Picker(L.T("Counted In"), [(false, L.T("Songs")), (true, L.T("Minutes"))], _base.IsInMinutes, minutes => { _base = _base with { Unit = minutes ? "minutes" : null }; Ask(); }));
        // Under the section, where a footer stands.
        _notes = Ui.Text(Notes(), Style.Footnote, Design.Look.Secondary, lines: 10).Pad(16, -20, 16, 28);
        into.Children.Add(_notes);
        if (_songs.Parent is Panel before) before.Children.Remove(_songs);
        into.Children.Add(_songs);
        Tell();
    }

    private Control Card(SmartText.Example example) => new Press
    {
        OnTap = () => { Take(example); Write(); Ask(); Haptics.Selection(); },
        Child = Ui.Rounded(Ui.Column(6, Ui.Icon(example.Symbol, 20, Design.Look.Accent).At(HorizontalAlignment.Left), Ui.Text(example.Title, Style.Subheadline, weight: FontWeight.SemiBold, lines: 2),
            Ui.Text(example.Detail, Style.Footnote, Design.Look.Secondary, lines: 3)), Forms.CardColor, 16, new Thickness(12)).Frame(190, 132),
    }.Named(example.Title);

    /// <summary>A rule as it starts: it already says something, where that is possible.</summary>
    private static SmartRule Fresh(SmartKind kind) => kind switch
    {
        SmartKind.Played or SmartKind.Unheard or SmartKind.Added => SmartRule.Of(kind) with { Days = 30 },
        SmartKind.YearAgo => SmartRule.Of(kind) with { Days = 3 },
        SmartKind.Service => SmartRule.Of(kind) with { Text = ProviderId.YouTubeMusic.RawValue() },
        SmartKind.Tempo => SmartRule.Of(kind) with { From = 100, To = 130 },
        SmartKind.Key => SmartRule.Of(kind) with { Text = "8A" },
        SmartKind.Energy => SmartRule.Of(kind) with { From = 60, To = 100 },
        SmartKind.Length => SmartRule.Of(kind) with { From = 120, To = 300 },
        _ => SmartRule.Of(kind),
    };

    /// <summary>What a rule is about, and the fields that go with that.</summary>
    private IEnumerable<Control> Fields(int at, Action again)
    {
        var rule = _rules[at];
        var kind = rule.Known ?? SmartKind.Artist;
        void Set(Func<SmartRule, SmartRule> change) { _rules[at] = change(_rules[at]); Ask(); }
        Control Choice(string label, string yes, string no) =>
            Forms.Picker(L.T(label), [(false, L.T(yes)), (true, L.T(no))], rule.Not == true, not => Set(r => r with { Not = not ? true : null }));
        Control Days(string label, string empty = "") =>
            Forms.Number(L.T(label), empty.Length == 0 ? "" : L.T(empty), rule.Days, days => Set(r => r with { Days = days is { } n ? (int)Math.Min(n, 3650) : null }));

        yield return Forms.Picker(L.T("Rule"), [.. Kinds.Select(k => (k, SmartText.Name(k)))], kind, other => { Set(_ => Fresh(other)); again(); });
        switch (kind)
        {
            case SmartKind.Played:
                yield return Choice("How Often", "At Least", "Fewer Than");
                yield return Forms.Number(L.T("Times"), "", rule.Count ?? 1, n => Set(r => r with { Count = n is { } times ? (int)Math.Min(times, 10_000) : null }));
                yield return Days("In the Last Days", "Ever");
                break;
            case SmartKind.Unheard:
                yield return Days("Days");
                break;
            case SmartKind.YearAgo:
                yield return Choice("Condition", "Yes", "No");
                yield return Days("Days Before and After");
                break;
            case SmartKind.Added:
                yield return Choice("When", "In the Last", "Longer Ago Than");
                yield return Days("Days");
                break;
            case SmartKind.Liked or SmartKind.Downloaded:
                yield return Choice("Condition", "Yes", "No");
                break;
            case SmartKind.Artist or SmartKind.Title:
                yield return Choice("Condition", "Contains", "Doesn't Contain");
                yield return Words();
                break;
            case SmartKind.Service:
                yield return Choice("Condition", "Is", "Is Not");
                yield return Forms.Picker(L.T("Service"), [.. ProviderIdExtensions.Every.Select(p => (p.RawValue(), p.DisplayName()))], rule.Text ?? "", service => Set(r => r with { Text = service }));
                break;
            case SmartKind.Length:
                yield return Forms.Number(L.T("From (Minutes)"), L.T("Any"), Minutes(rule.From), v => Set(r => r with { From = v * 60 }));
                yield return Forms.Number(L.T("To (Minutes)"), L.T("Any"), Minutes(rule.To), v => Set(r => r with { To = v * 60 }));
                break;
            case SmartKind.Tempo:
                yield return Forms.Number(L.T("From (BPM)"), L.T("Any"), rule.From, v => Set(r => r with { From = v }));
                yield return Forms.Number(L.T("To (BPM)"), L.T("Any"), rule.To, v => Set(r => r with { To = v }));
                break;
            case SmartKind.Key:
                yield return Choice("Condition", "Is", "Is Not");
                yield return Forms.Picker(L.T("Key"), [.. Enumerable.Range(0, 24).Select(k => (k, SmartText.KeyName(k)))], SongTraits.KeyOfCamelot(rule.Text) ?? 7,
                    key => Set(r => r with { Text = SongTraits.Camelot(key) }));
                if (rule.Not != true)
                    yield return Forms.Switch(L.T("Also Keys That Go With It"), rule.Count == 1, on => Set(r => r with { Count = on ? 1 : null }));
                break;
            case SmartKind.Energy:
                yield return Forms.Number(L.T("From (0–100)"), L.T("Any"), rule.From, v => Set(r => r with { From = v }));
                yield return Forms.Number(L.T("To (0–100)"), L.T("Any"), rule.To, v => Set(r => r with { To = v }));
                break;
        }

        static double? Minutes(double? seconds) => seconds is { } s ? Math.Round(s / 60, 2) : null;

        // The words of a rule; for an artist, names that fit while typing.
        Control Words()
        {
            var below = new Stack();
            Field field = null!;
            field = Forms.Line(L.T(kind == SmartKind.Artist ? "Artist" : "Words"), rule.Text, text =>
            {
                Set(r => r with { Text = text });
                Suggest(text);
            });
            if (kind == SmartKind.Artist) field.LostFocus += (_, _) => DispatcherTimer.RunOnce(below.Children.Clear, TimeSpan.FromMilliseconds(250));
            return Ui.Column(0, field, below);

            void Suggest(string typed)
            {
                below.Children.Clear();
                typed = typed.Trim();
                if (kind != SmartKind.Artist || typed.Length == 0) return;
                var fits = L.Culture.CompareInfo;
                foreach (var artist in _artists.Where(a => a != typed && fits.IndexOf(a, typed, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0).Take(5))
                {
                    below.Children.Add(Ui.Divider(16, 16));
                    below.Children.Add(Forms.Button(artist, () => { field.Text = artist; below.Children.Clear(); }));
                }
            }
        }
    }

    // MARK: Saving

    protected override async void Done()
    {
        if (_saving || IsEmpty) return;
        _saving = true;
        var rules = Rules;
        try
        {
            if (_id is { } id)
            {
                Close();
                await Model.Smart.SetAsync(id, rules);
                return;
            }
            CanDone = false;
            var title = _name.Trim();
            if (await Model.Smart.CreateAsync(title.Length == 0 ? _named : title, rules, _seed) is not { } mix)
            {
                Model.Show(L.T("There is no room for more smart playlists."), "exclamationmark.triangle.fill");
                return;
            }
            Model.Open(new Pages.MixPage(mix.Id).Watched());
        }
        catch (Exception e) { Model.Report(e); }
        finally
        {
            _saving = false;
            Tell();
        }
    }
}
