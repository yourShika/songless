using Avalonia.Threading;
using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

/// <summary>A car or speaker Auto Mode can open for.</summary>
/// <param name="Id">The same however it is connected (<see cref="AutoModeTrigger.Key"/>).</param>
public sealed record AutoOutput(string Id, string Name)
{
    /// <summary>The car's own screen.</summary>
    public static readonly AutoOutput Car = new(AutoModeTrigger.Key("", true), "Android Auto");
}

public sealed partial class MobileSettings
{
    public bool AutoModeOpens { get; set; }
    public bool AutoModeResumes { get; set; }
    public bool AutoModeCloses { get; set; } = true;
    public bool AutoModeKeepsScreenOn { get; set; } = true;
    public bool AutoModeLike { get; set; } = true;
    public bool AutoModePlainBackground { get; set; }
    /// <summary>One of <see cref="OpenMusic.Core.Support.AutoModeButton"/>.</summary>
    public string AutoModeButton { get; set; } = OpenMusic.Core.Support.AutoModeButton.Downloads;
    /// <summary>The outputs to open for. Only on this phone, not in a backup: they are this phone's pairings.</summary>
    public List<AutoOutput> AutoModeOutputs { get; set; } = [];
    /// <summary>Outputs seen so far, to choose from while they aren't connected. Newest first.</summary>
    public List<AutoOutput> AutoModeKnown { get; set; } = [];
}

public partial class Platform
{
    /// <summary>The cars and speakers connected now (not the phone's own speaker or a cable).</summary>
    public virtual IReadOnlyList<AutoOutput> ConnectedOutputs => [];
    /// <summary>One came or went. On the UI thread, and only once <see cref="WatchOutputs"/> was called.</summary>
    public event Action? OutputsChanged;
    protected void TellOutputs() => OutputsChanged?.Invoke();
    public virtual void WatchOutputs() { }
    /// <summary>What the music plays through now (Remember per Output Device), as a key; null where it isn't known.</summary>
    public virtual string? CurrentOutput => null;
}

public sealed partial class AppModel
{
    public AutoMode Auto => _auto ??= new AutoMode(this);
    private AutoMode? _auto;

    /// <summary>The music goes on, else the liked songs, else what is saved on the phone.</summary>
    public async Task<CommandAnswer?> PlayAnythingAsync()
    {
        if (Player.Current is { } now)
        {
            ResumeQueue();
            return Plays(now.DisplayTitle);
        }
        if (!IsOffline && LibraryProviders.Any() && await PlayLikedAsync(true) is var answer && Player.Current is not null) return answer;
        return PlayDownloads(true);
    }

    /// <summary>What Auto Mode's wide button does.</summary>
    public async void RunAutoButton(string button)
    {
        try
        {
            var said = button switch
            {
                AutoModeButton.Liked => await PlayLikedAsync(true), AutoModeButton.Radio => await DoAsync(new SonglessCommand.Radio()), AutoModeButton.None => null, _ => PlayDownloads(true),
            };
            if (said is not null) Show(said.Text, said.Symbol);
        }
        catch (Exception e) { Report(e); }
    }
}

/// <summary>Auto Mode: a full-screen player with a large cover and very large buttons, for the car (AutoMode.swift). It opens
/// from the song's menu, Settings or songless://auto, and when the listener wants it by itself once a chosen car or speaker
/// connects (<see cref="AutoModeTrigger"/>). Everything that happens by itself is off until switched on.</summary>
public sealed class AutoMode(AppModel model)
{
    private readonly AutoModeTrigger _trigger = new();
    private DispatcherTimer? _later;
    private bool _started, _inFront;
    private PlayerViews.AutoModeView? _view;

    private MobileSettings Settings => model.Settings;
    private AutoModeTrigger.Rules Rules => new(Settings.AutoModeOpens, Settings.AutoModeResumes, Settings.AutoModeCloses);

    public bool IsShown => _view is not null;
    /// <summary>A setting or an output changed.</summary>
    public event Action? Changed;

    // MARK: Outputs

    /// <summary>What can be chosen: Android Auto, then everything seen so far.</summary>
    public IReadOnlyList<AutoOutput> Choices => [.. Platform.Current.ConnectedOutputs.Concat(Settings.AutoModeKnown).Concat(Settings.AutoModeOutputs).Prepend(AutoOutput.Car).DistinctBy(o => o.Id)];

    public bool IsChosen(AutoOutput output) => Settings.AutoModeOutputs.Any(o => o.Id == output.Id);
    public static bool IsConnected(AutoOutput output) => Platform.Current.ConnectedOutputs.Any(o => o.Id == output.Id);

    public void Choose(AutoOutput output, bool on)
    {
        Settings.AutoModeOutputs.RemoveAll(o => o.Id == output.Id);
        if (on) Settings.AutoModeOutputs.Add(output);
        Settings.Save();
        Look();
    }

    /// <summary>Follows what is connected from now on. The queue and the sign-ins are back by then: going on playing needs
    /// them.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        Platform.Current.OutputsChanged += Look;
        Platform.Current.WatchOutputs();
        Look();
    }

    /// <summary>Songless came to the front, or went.</summary>
    public void SetInFront(bool on)
    {
        _inFront = on;
        if (_started) Look();
    }

    /// <summary>A sheet or a menu closed: what waited for it comes now.</summary>
    public void Quieted()
    {
        if (_started && !IsShown) DispatcherTimer.RunOnce(Look, TimeSpan.FromMilliseconds(400));
    }

    private void Look()
    {
        var now = Platform.Current.ConnectedOutputs;
        var known = now.Where(o => o.Id != AutoOutput.Car.Id).Concat(Settings.AutoModeKnown).DistinctBy(o => o.Id).Take(12).ToList();
        if (!known.SequenceEqual(Settings.AutoModeKnown))
        {
            Settings.AutoModeKnown = known;
            Settings.Save();
        }
        Changed?.Invoke();
        var connected = now.Any(IsChosen);
        Act(_trigger.Update(connected, _inFront, Rules, DateTimeOffset.UtcNow, busy: Shell.Current?.IsBusy ?? true));
        // A car that is really gone, and not just taking a call, is only known after a while.
        _later?.Stop();
        if (connected || !IsShown) return;
        _later ??= new DispatcherTimer(AutoModeTrigger.Flicker + TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Look());
        _later.Start();
    }

    private void Act(IReadOnlyList<AutoModeTrigger.Act> acts)
    {
        foreach (var act in acts)
            switch (act)
            {
                case AutoModeTrigger.Act.Open: Show(); break;
                case AutoModeTrigger.Act.Resume: if (model.Player is { Current: not null, IsPlaying: false } && !model.EditorPause.PlaysLater()) model.Player.Resume(); break;
                default: _view?.Dismiss(); break;
            }
    }

    // MARK: Opening

    /// <summary>The listener asked for it.</summary>
    public void Open()
    {
        _trigger.ChangedByHand();
        Show();
    }

    /// <summary>songless://auto: usually an automation for the car.</summary>
    public void OpenFromLink()
    {
        Act(_trigger.OpenedByLink(Rules, DateTimeOffset.UtcNow));
        Show();
    }

    private void Show()
    {
        if (IsShown || Shell.Current is not { } shell) return;
        shell.CloseOverlays();
        var view = _view = new PlayerViews.AutoModeView(model);
        view.Closed += () =>
        {
            _view = null;
            _trigger.ChangedByHand();
            model.Screen.Update();
        };
        shell.Present(view);
        model.Screen.Update();
    }
}
