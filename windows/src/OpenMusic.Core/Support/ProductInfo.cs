namespace OpenMusic.Core;

/// <summary>
/// The product's name and identifiers as listeners and Windows see them. Use these instead of spelling the name out.
/// The code keeps its OpenMusic.* namespaces (Songless is a fork of OpenMusic); only what people see says Songless.
/// </summary>
public static class ProductInfo
{
    /// <summary>The name shown in the UI, in messages, the title bar, the Start menu, the taskbar and the media flyout.</summary>
    public const string Name = "Songless";

    /// <summary>The project Songless is forked from (MIT), for About.</summary>
    public const string UpstreamName = "OpenMusic";

    /// <summary>The URL scheme registered per user (HKCU): links handed to the app.</summary>
    public const string UrlScheme = "songless";

    /// <summary>The explicit AppUserModelID of the process and its Start menu shortcut.</summary>
    public const string AppUserModelId = "Songless";

    /// <summary>Folder name under %LOCALAPPDATA% (settings, secrets, logs, caches, playlists).</summary>
    public const string FolderName = "Songless";

    /// <summary>The app's version as shown in About and compared by the updater, x.xx.xx (major . features . fixes, see
    /// CHANGELOG.md): the assembly version, which windows/Directory.Build.props sets (scripts/version.py writes it).</summary>
    public static string Version { get; } = typeof(ProductInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor:00}.{Math.Max(0, v.Build):00}" : "0.00.00";
}
