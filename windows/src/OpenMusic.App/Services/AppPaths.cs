namespace OpenMusic.App.Services;

/// <summary>
/// Where Songless keeps its files: %LOCALAPPDATA%\Songless, or the folder a demo or snapshot run names with
/// <c>--data-dir</c>. Such a run is isolated: settings, log, caches and secrets go there, and it leaves the registry and
/// the media flyout alone, so screenshots and tests on a PC that also runs Songless for real don't touch its files.
/// Read from the command line before anything else starts (the log and the secrets folder need it first).
/// </summary>
public static class AppPaths
{
    public static string Root { get; } = Find(out _isolated);

    private static readonly bool _isolated;

    /// <summary>A demo or snapshot run with its own <c>--data-dir</c>.</summary>
    public static bool Isolated => _isolated;

    private static string Find(out bool isolated)
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--data-dir");
        isolated = i > 0 && i + 1 < args.Length && args.Any(a => a is "--demo" or "--snapshot");
        return isolated
            ? Path.GetFullPath(args[i + 1])
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), OpenMusic.Core.ProductInfo.FolderName);
    }
}
