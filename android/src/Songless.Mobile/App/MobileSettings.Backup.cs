using System.Text.Json;

namespace Songless.Mobile.App;

/// <summary>The weekly backup. It belongs to this phone, so nothing of this is in a backup.</summary>
public sealed partial class MobileSettings
{
    public bool AutoBackup { get; set; }
    /// <summary>The folder as Android remembers it, and as the listener knows it.</summary>
    public string? BackupFolder { get; set; }
    public string? BackupFolderName { get; set; }
    public DateTimeOffset? LastBackup { get; set; }
    /// <summary>The files this phone wrote: only those are ever deleted.</summary>
    public List<string> BackupsWritten { get; set; } = [];
    /// <summary>A file that was begun; still set when the app was stopped over it.</summary>
    public string? BackupBegun { get; set; }
    /// <summary>The offer on the Backup page was answered: it doesn't come back.</summary>
    public bool BackupOffered { get; set; }

    /// <summary>Settings of a restored backup that mean nothing to this app (yet), as they came: the next backup takes them
    /// along, so an iPhone or a PC gets them back.</summary>
    public Dictionary<string, JsonElement> BackupCarried { get; set; } = [];
}
