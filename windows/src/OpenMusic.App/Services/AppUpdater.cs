using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>
/// Updates Songless from the public repository's GitHub releases (OpenMusic.Core's <see cref="AppUpdates"/> picks the
/// release and checks the download). At launch and when the window comes to the front it asks GitHub at most every six
/// hours (Settings › About › Check for updates automatically); Check for Updates asks at once. A newer version shows a notice (ShellPage.Updates.cs); its
/// Update downloads the installer to a temp folder, checks its size and SHA-256, starts <c>msiexec /i … /passive</c>
/// (the MSI is per user, no admin) and quits so the files can be replaced. A hidden <c>cmd</c> waits for msiexec and
/// opens Songless again, whether the install finished or was cancelled; if it is still the old version then, the notice
/// says the update didn't work (<see cref="FailedInstall"/>).
/// <para>Demo runs don't check unless <c>--update-check</c> (or, Debug, <c>--update-feed &lt;file&gt;</c>) asks, and
/// never install. Snapshots never check. Failures are logged; only a check by hand says it failed.</para>
/// UI thread; the network and the file work run on the pool.
/// </summary>
public sealed class AppUpdater
{
    public enum CheckResult { UpToDate, Available, Failed }
    public enum InstallResult { Started, Cancelled, Failed, NotInDemo, UpToDate }
    public enum Phase { Idle, Checking, Downloading, Installing }

    private readonly AppSettings _settings;
    private readonly AppOptions _options;
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan, // the check has its own; the download runs as long as it takes, cancellable
    };
    private Task<CheckResult>? _check;
    private CancellationTokenSource? _download;
    /// <summary>Started, and not waiting for the launch check.</summary>
    private bool _ready;

    public AppUpdater(AppSettings settings, AppOptions options)
    {
        _settings = settings;
        _options = options;
    }

    /// <summary>A newer version than this one, from the last check (or the one before, remembered in settings).</summary>
    public UpdateRelease? Available { get; private set; }

    /// <summary>The version whose installer ran before this launch and didn't get there. Gone with the next try.</summary>
    public AppVersion? FailedInstall { get; private set; }

    public Phase State { get; private set; }

    /// <summary>The download's progress, 0 to 1.</summary>
    public double Progress { get; private set; }

    /// <summary><see cref="Available"/>, <see cref="State"/> or <see cref="Progress"/> changed (UI thread).</summary>
    public event Action? Changed;

    public static AppVersion Current { get; } = AppVersion.Parse(ProductInfo.Version) ?? default;

    /// <summary>Live runs; demo runs only when asked to. Never for snapshots.</summary>
    public bool IsEnabled => !_options.IsSnapshot && (!_options.IsDemo || _options.UpdateCheck);

    private Uri Feed => _options.UpdateFeed is { } file ? new Uri(file) : AppUpdates.ReleasesUrl;

    /// <summary>Where installers are downloaded: the temp folder, or the data folder of an isolated run.</summary>
    private static string DownloadDirectory => AppPaths.Isolated
        ? Path.Combine(AppPaths.Root, "update")
        : Path.Combine(Path.GetTempPath(), $"{ProductInfo.Name}-update");

    /// <summary>At launch, once the window is up: brings back a remembered notice and checks when it's due.</summary>
    public void Start()
    {
        if (!IsEnabled) return;
        var values = _settings.Values;
        if (values.InstallingUpdate is { } target)
        {
            values.InstallingUpdate = null;
            _settings.Save();
            NoteInstallResult(target);
        }
        _ = Task.Run(CleanUpDownloads);
        if (values.AvailableUpdate is { } saved)
        {
            if (FromSaved(saved) is { } release && release.Version > Current && (!release.Prerelease || values.UpdatePrereleases))
            {
                Available = release;
                Changed?.Invoke();
            }
            else
            {
                values.AvailableUpdate = null;
                _settings.Save();
            }
        }
        // A remembered notice may be out of date already (a newer release came out since): asked again at once then.
        if (values.AutoUpdateCheck && (_options.UpdateCheck || Available is not null || AppUpdates.IsDue(values.LastUpdateCheck, DateTimeOffset.UtcNow))) _ = CheckSoonAsync();
        else _ready = true;
    }

    /// <summary>The window came to the front: checks when the last check is six hours old, so a Songless that stays open
    /// for days hears of updates too.</summary>
    public void WindowActivated()
    {
        if (!_ready || !IsEnabled || State != Phase.Idle || !_settings.Values.AutoUpdateCheck) return;
        if (AppUpdates.IsDue(_settings.Values.LastUpdateCheck, DateTimeOffset.UtcNow)) _ = CheckAsync(manual: false);
    }

    /// <summary>Whether the update the installer was started for is here now, and why not: to the log and
    /// <see cref="FailedInstall"/>.</summary>
    private void NoteInstallResult(string target)
    {
        int? status = null;
        if (AppVersion.Parse(target) is { } version && version > Current)
        {
            try
            {
                var log = Path.Combine(DownloadDirectory, Path.ChangeExtension(AppUpdates.InstallerFileName(version), ".log"));
                // msiexec writes it in UTF-16 with its byte order mark.
                if (File.Exists(log)) status = AppUpdates.InstallerStatus(File.ReadAllText(log));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        var outcome = AppUpdates.Outcome(target, Current, status);
        if (outcome == AppUpdates.InstallOutcome.Failed) FailedInstall = AppVersion.Parse(target);
        var text = $"updates: installing {target}: {outcome.ToString().ToLowerInvariant()}{(outcome is AppUpdates.InstallOutcome.Installed ? "" : $", installer status {status?.ToString() ?? "unknown"}, this is still {Current}")}";
        if (FailedInstall is null) Log.Info(text); else Log.Error(text);
    }

    private async Task CheckSoonAsync()
    {
        // Not while the window is still drawing its first pages.
        await Task.Delay(TimeSpan.FromSeconds(5));
        _ready = true;
        await CheckAsync(manual: false);
    }

    /// <summary>Asks GitHub for the newest release. A check already running is joined.</summary>
    public Task<CheckResult> CheckAsync(bool manual)
    {
        if (!IsEnabled) return Task.FromResult(CheckResult.UpToDate);
        if (_check is { IsCompleted: false } running) return running;
        _check = RunCheckAsync(manual);
        return _check;
    }

    private async Task<CheckResult> RunCheckAsync(bool manual)
    {
        var values = _settings.Values;
        values.LastUpdateCheck = DateTimeOffset.UtcNow;
        _settings.Save();
        if (State == Phase.Idle) SetState(Phase.Checking);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var releases = await Task.Run(() => AppUpdates.FetchAsync(_http, Feed, values.UpdatePrereleases, timeout.Token));
            var newest = AppUpdates.Newest(releases, Current, values.UpdatePrereleases);
            var top = releases.Count == 0 ? "none" : releases.Max(r => r.Version).ToString();
            Log.Info($"updates: checked{(manual ? " by hand" : "")}: {releases.Count} Windows releases, newest {top}, this is {Current}: {(newest is null ? "up to date" : $"{newest.Version} ({newest.Tag}) available")}");
            // Don't take the notice away from under a download that's running.
            if (State is Phase.Idle or Phase.Checking)
            {
                Available = newest;
                values.AvailableUpdate = newest is null ? null : ToSaved(newest);
                _settings.Save();
            }
            return newest is null ? CheckResult.UpToDate : CheckResult.Available;
        }
        catch (Exception e) when (e is HttpRequestException or UpdateException or JsonException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"updates: couldn't check{(manual ? " by hand" : " at launch")}: {e.GetType().Name}: {e.Message}");
            return CheckResult.Failed;
        }
        finally
        {
            if (State == Phase.Checking) SetState(Phase.Idle);
            else Changed?.Invoke();
        }
    }

    /// <summary>Downloads and checks <see cref="Available"/>, starts its installer and quits. Demo runs stop after the
    /// download's checks.</summary>
    public async Task<InstallResult> InstallAsync()
    {
        if (Available is not { } remembered || State is Phase.Downloading or Phase.Installing) return InstallResult.Failed;
        using var cancel = new CancellationTokenSource();
        _download = cancel;
        FailedInstall = null;
        Progress = 0;
        SetState(Phase.Downloading);
        // The notice can be hours or days old: asked once more, briefly, so Update gets the newest release. A check
        // that fails keeps the remembered one.
        var fresh = await FreshReleasesAsync(cancel.Token);
        if (fresh is not null) Log.Info($"updates: checked before updating: {fresh.Count} Windows releases");
        if (AppUpdates.ToInstall(remembered, fresh, Current, _settings.Values.UpdatePrereleases) is not { } release)
        {
            Log.Info("updates: nothing newer any more, the notice is gone");
            Available = null;
            _settings.Values.AvailableUpdate = null;
            _settings.Save();
            _download = null;
            SetState(Phase.Idle);
            return InstallResult.UpToDate;
        }
        if (release != remembered)
        {
            Log.Info($"updates: {release.Version} came out after {remembered.Version}, updating to it");
            Available = release;
            _settings.Values.AvailableUpdate = ToSaved(release);
            _settings.Save();
            Changed?.Invoke();
        }
        string path;
        try
        {
            // Progress<T> made here reports on the UI thread.
            var progress = new Progress<double>(p =>
            {
                Progress = p;
                Changed?.Invoke();
            });
            Log.Info($"updates: downloading {release.Asset.Name} ({release.Asset.Size} bytes, {(release.Asset.Sha256 is null ? "size check only" : "SHA-256 check")})");
            path = await Task.Run(() => AppUpdates.DownloadAsync(_http, release.Asset, DownloadDirectory, progress, cancel.Token));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Log.Info("updates: download cancelled");
            SetState(Phase.Idle);
            return InstallResult.Cancelled;
        }
        catch (Exception e) when (e is HttpRequestException or UpdateException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Log.Error($"updates: download failed: {e.GetType().Name}: {e.Message}");
            SetState(Phase.Idle);
            return InstallResult.Failed;
        }
        finally
        {
            _download = null;
        }
        if (_options.IsDemo)
        {
            Log.Info($"updates: demo run, {release.Asset.Name} downloaded and checked, not installed");
            SetState(Phase.Idle);
            return InstallResult.NotInDemo;
        }
        // Checked once more right before it runs (the temp folder is the user's, but it's cheap).
        if (!await Task.Run(() => AppUpdates.VerifyFile(path, release.Asset)))
        {
            Log.Error("updates: the downloaded installer changed before it ran");
            TryDelete(path);
            SetState(Phase.Idle);
            return InstallResult.Failed;
        }
        SetState(Phase.Installing);
        // Remembered before it starts: the next launch looks whether it worked.
        _settings.Values.InstallingUpdate = release.Version.ToString();
        _settings.SaveNow();
        if (!StartInstaller(path))
        {
            _settings.Values.InstallingUpdate = null;
            _settings.Save();
            SetState(Phase.Idle);
            return InstallResult.Failed;
        }
        return InstallResult.Started;
    }

    /// <summary>GitHub's releases for the check right before an update, within a few seconds; null when that failed.</summary>
    private async Task<IReadOnlyList<UpdateRelease>?> FreshReleasesAsync(CancellationToken cancel)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var releases = await Task.Run(() => AppUpdates.FetchAsync(_http, Feed, _settings.Values.UpdatePrereleases, timeout.Token));
            _settings.Values.LastUpdateCheck = DateTimeOffset.UtcNow;
            return releases;
        }
        catch (Exception e) when (e is HttpRequestException or UpdateException or JsonException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Log.Info($"updates: couldn't check before updating, taking the remembered release: {e.GetType().Name}");
            return null;
        }
    }

    public void CancelDownload() => _download?.Cancel();

    private void SetState(Phase phase)
    {
        State = phase;
        Changed?.Invoke();
    }

    /// <summary>Starts the per-user installer with a progress bar and no questions (<c>/passive</c>), no restart, a log
    /// next to it; through a hidden cmd that opens Songless again once msiexec is done, when the paths allow it.</summary>
    private static bool StartInstaller(string msi)
    {
        var system = Environment.SystemDirectory;
        var msiexec = Path.Combine(system, "msiexec.exe");
        var log = Path.ChangeExtension(msi, ".log");
        var install = $"/i \"{msi}\" /passive /norestart /l* \"{log}\"";
        var relaunch = InstalledExe();
        try
        {
            ProcessStartInfo info;
            if (relaunch is not null && new[] { msi, log, relaunch }.All(SafeForCmd))
            {
                // cmd /s strips the outer quotes; start /wait waits for msiexec (a windowed program), then opens the app.
                var line = $"/d /s /c \"start \"\" /wait \"{msiexec}\" {install} & start \"\" /d \"{Path.GetDirectoryName(relaunch)}\" \"{relaunch}\"\"";
                info = new ProcessStartInfo(Path.Combine(system, "cmd.exe"), line) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = system };
            }
            else
            {
                info = new ProcessStartInfo(msiexec, install) { UseShellExecute = false, WorkingDirectory = system };
            }
            using var process = Process.Start(info);
            Log.Info($"updates: started the installer for {Path.GetFileName(msi)}{(info.FileName.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase) ? ", reopening afterwards" : "")}");
            return process is not null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            Log.Error($"updates: couldn't start the installer: {e.GetType().Name}: {e.Message}");
            return false;
        }
    }

    /// <summary>Where the MSI puts Songless.exe: its InstallDir in HKCU\Software\Songless, else the default folder.</summary>
    private static string? InstalledExe()
    {
        string? dir = null;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"Software\{ProductInfo.Name}");
            dir = key?.GetValue("InstallDir") as string;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        if (string.IsNullOrWhiteSpace(dir))
            dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", ProductInfo.Name);
        var exe = Path.Combine(dir.TrimEnd('\\'), $"{ProductInfo.Name}.exe");
        return Path.IsPathFullyQualified(exe) ? exe : null;
    }

    /// <summary>Nothing cmd would read as an operator or a variable.</summary>
    private static bool SafeForCmd(string path) => path.IndexOfAny(['"', '%', '^', '&', '|', '<', '>', '!']) < 0;

    /// <summary>Installers of this version or older (an update that went through), unfinished downloads and their logs.</summary>
    private static void CleanUpDownloads()
    {
        try
        {
            var dir = DownloadDirectory;
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(file);
                var msiName = name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(name, ".msi") : name;
                if (AppUpdates.InstallerVersion(msiName) is { } v && v > Current) continue;
                TryDelete(file);
            }
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"updates: clean-up: {e.GetType().Name}");
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static AppSettings.SavedUpdate ToSaved(UpdateRelease r) => new()
    {
        Version = r.Version.ToString(),
        Tag = r.Tag,
        Title = r.Title,
        Notes = r.Notes,
        Prerelease = r.Prerelease,
        Asset = r.Asset.Name,
        Size = r.Asset.Size,
        Url = r.Asset.DownloadUrl.ToString(),
        Sha256 = r.Asset.Sha256,
    };

    /// <summary>A remembered release, if it still passes the same checks as one from GitHub.</summary>
    private static UpdateRelease? FromSaved(AppSettings.SavedUpdate s)
    {
        if (AppVersion.Parse(s.Version) is not { } version || AppUpdates.InstallerVersion(s.Asset) != version || s.Size <= 0) return null;
        if (!Uri.TryCreate(s.Url, UriKind.Absolute, out var url) || !AppUpdates.IsReleaseAssetUrl(url, s.Asset)) return null;
        return new UpdateRelease(version, s.Tag, s.Title, s.Notes, s.Prerelease, new UpdateAsset(s.Asset, s.Size, url, AppUpdates.Sha256(s.Sha256 is null ? null : "sha256:" + s.Sha256)));
    }
}
