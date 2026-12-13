#if DEBUG
using System.IO;
using Microsoft.UI.Dispatching;
using Songless.Hub;
using Songless.Hub.Client;
using Songless.Hub.Client.Sync;
using H = Songless.Hub.Protocol;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for playing in sync. <c>sync hub</c> starts a hub on this PC's loopback address alone and
/// connects this app and a made-up phone, <c>sync add</c> lets the phone play along, <c>sync phone pause|play|next|leave</c>
/// works on it, <c>sync watch</c> logs for some seconds how far the two are apart. <c>sync room</c> shows a group of four
/// with every state, without any hub (<c>sync room private</c>: one of them in a Private Session).
/// </summary>
internal static class SelfTestSync
{
    private static SonglessHub? _hub;
    private static Phone? _phone;

    public static async Task Run(string arg)
    {
        var s = App.Services;
        switch (arg)
        {
            case "hub":
                _hub = await SonglessHub.StartAsync(new HubOptions
                {
                    DataDirectory = Path.Combine(AppServices.DataDirectory, "sync-test"), BindAddress = "127.0.0.1", Port = 0, Mdns = false, Party = false, Name = "Test hub",
                });
                var here = await HubPairing.PairAsync(_hub.LocalUrl, _hub.CreatePairingCode().Code, HubService.ThisDevice(s.Settings));
                var there = await HubPairing.PairAsync(_hub.LocalUrl, _hub.CreatePairingCode().Code, Phone.Info);
                s.Hub.TestConnect(here);
                _phone = new Phone(there, DispatcherQueue.GetForCurrentThread());
                await Task.Delay(800);
                break;
            case "start": await s.Sync.StartAsync(); break;
            case "add": await s.Sync.AddAsync(s.Hub.OtherDevices[0]); break;
            case "leave": s.Sync.Leave(); break;
            case "watch":
                for (var i = 0; i < 8; i++)
                {
                    await Task.Delay(400);
                    Log.Info($"selftest: sync {s.Player.State} at {s.Player.SyncPosition:F2}, the phone {_phone!.Position:F2} of {_phone.Song}, apart {(_phone.Position - s.Player.SyncPosition) * 1000:F0} ms");
                }
                break;
            case "phone pause": _phone!.Pause(); break;
            case "phone play": _phone!.Follower.LocalResumed(); break;
            case "phone next": _phone!.Next(); break;
            case "phone leave": _phone!.Follower.Leave(); break;
            case "nudge": s.Engine.Nudge(0.2); break;
            case "room" or "room private":
                var songs = s.Player.Queue.Select(e => HubTracks.ToHub(e.Track)).ToList();
                s.Hub.TestDevices = [Device("pc", AppServices.DemoDeviceName, H.DeviceKinds.Pc), Device("a", "Riley's iPhone", H.DeviceKinds.IPhone), Device("b", "iPad", H.DeviceKinds.IPad),
                    Device("c", "Kitchen", H.DeviceKinds.IPhone), Device("d", "Riley's MacBook Pro", H.DeviceKinds.Mac), Device("e", "Old PC", H.DeviceKinds.Pc, old: true)];
                s.Sync.TestRoom = new H.SyncState
                {
                    Id = "test", Phase = H.SyncPhases.Playing, Track = songs.FirstOrDefault(), Lead = "pc",
                    Members = [new H.SyncMember { DeviceId = "pc", Status = H.SyncMemberStatus.Ready }, new H.SyncMember { DeviceId = "a", Status = H.SyncMemberStatus.Ready },
                        new H.SyncMember { DeviceId = "b", Status = H.SyncMemberStatus.Loading }, new H.SyncMember { DeviceId = "c", Status = H.SyncMemberStatus.Cannot, Reason = H.SyncReasons.NotTimed, Private = arg == "room private" ? true : null }],
                };
                break;
        }
        Log.Info($"selftest: sync {(s.Sync.IsActive ? "in" : "out")} {s.Player.State}, devices {string.Join(", ", s.Sync.Room?.Members.Select(m => m.Status) ?? [])}, phone {_phone?.Follower.IsActive}");
    }

    private static H.DeviceView Device(string id, string name, string kind, bool old = false) => new()
    {
        Id = id, Name = name, Kind = kind, Online = true, Commands = old ? null : [.. H.CommandKinds.Announced],
    };

    /// <summary>A phone with a clock instead of a player: it starts 60 ms late, as a real one may.</summary>
    private sealed class Phone : ISyncPlayer, ISyncLink
    {
        public static H.DeviceInfo Info => new() { Name = "Riley's iPhone", Kind = H.DeviceKinds.IPhone, Commands = [.. H.CommandKinds.Announced] };

        private readonly HubClient _client;
        private readonly SyncClock _clock = new();
        private readonly DispatcherQueue _ui;
        private IReadOnlyList<H.Track> _queue = [];
        private int _index;
        private double _at, _since, _rate = 1;
        private bool _runs;
        private int _token;

        public SyncFollower Follower { get; }
        public string Song => _index < _queue.Count ? _queue[_index].Title : "";
        public double? Position => _runs ? (_at + (HubClient.MonotonicMs - _since) * _rate) / 1000 : null;
        double? ISyncPlayer.PositionMs => Position * 1000;

        public Phone(HubCredentials credentials, DispatcherQueue ui)
        {
            _ui = ui;
            _client = new HubClient(credentials, new HubClientOptions { Device = Info, CommandHandler = (c, _) =>
            {
                _ui.TryEnqueue(async () =>
                {
                    if (c.Command.Kind == H.CommandKinds.SyncLeave) Follower!.Leave();
                    else if (c.Command.Kind == H.CommandKinds.SyncJoin) Follower!.Begin(await _client!.SyncJoinAsync(0), 0);
                });
                return Task.FromResult(new H.CommandResultData { CommandId = c.CommandId, Ok = true });
            } });
            Follower = new SyncFollower(credentials.DeviceId, this, this, _clock, () => HubClient.MonotonicMs, new SyncLimits());
            _client.SyncChanged += room => _ui.TryEnqueue(() => Follower.Apply(room));
            _client.Start();
            var timer = ui.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(250);
            timer.Tick += async (_, _) =>
            {
                Follower.Tick();
                if (_client.State != HubConnectionState.Connected) return;
                var (sent, server, received) = await _client.MeasureClockAsync();
                _clock.Add(sent, server, received);
            };
            timer.Start();
        }

        public void Pause()
        {
            _runs = false;
            Follower.LocalPaused();
        }

        public void Next()
        {
            Ready(_queue, _index + 1, 0);
            Follower.LocalStarted(_queue, _index, 0, true, "off", atEnd: false);
        }

        private async void Ready(IReadOnlyList<H.Track> queue, int index, double at)
        {
            (_queue, _index, _runs, _at) = (queue, index, false, at);
            var token = ++_token;
            await Task.Delay(700);
            if (token == _token) Follower.Loaded();
        }

        void ISyncPlayer.Load(IReadOnlyList<H.Track> queue, int index, double positionMs, bool plays, string repeat) => Ready(queue, index, positionMs);
        void ISyncPlayer.SetQueue(IReadOnlyList<H.Track> queue, int index, string repeat) => (_queue, _index) = (queue, index);
        void ISyncPlayer.Cue(double positionMs, bool plays) => Ready(_queue, _index, positionMs);

        async void ISyncPlayer.StartAt(double positionMs, double inMs)
        {
            var token = ++_token;
            (_at, _since) = (positionMs, HubClient.MonotonicMs + inMs + 60);
            await Task.Delay((int)inMs + 60);
            if (token == _token) _runs = true;
        }

        void ISyncPlayer.Bend(double rate)
        {
            if (Position is { } now) (_at, _since) = (now * 1000, HubClient.MonotonicMs);
            _rate = rate;
            Log.Info($"selftest: the phone plays at {rate:F3}");
        }

        void ISyncPlayer.Nudge(double ms)
        {
        }

        void ISyncPlayer.Left(bool pause) => _runs &= !pause;
        void ISyncLink.Set(H.SyncSetData data) => _ = _client.SyncSetAsync(data);
        void ISyncLink.SetQueue(H.SyncQueueData data) => _ = _client.SyncQueueAsync(data);
        void ISyncLink.Report(H.SyncReportData data) => _ = _client.SyncReportAsync(data);
        void ISyncLink.Leave() => _ = _client.SyncLeaveAsync();
    }
}
#endif
