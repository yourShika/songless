using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>The weekly backup into a folder (Settings › Backup). This PC's own: a backup doesn't carry it.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        [JsonPropertyName("autoBackup")] public bool AutoBackup { get; set; }
        [JsonPropertyName("autoBackupFolder")] public string AutoBackupFolder { get; set; } = "";
        /// <summary>When the last one was made, unix seconds (0: none yet).</summary>
        [JsonPropertyName("autoBackupLast")] public long AutoBackupLast { get; set; }
        /// <summary>The names of the files this PC wrote: only those are ever deleted.</summary>
        [JsonPropertyName("autoBackupWritten")] public List<string> AutoBackupWritten { get; set; } = [];
        /// <summary>The offer on the Backup page was answered; it doesn't come back.</summary>
        [JsonPropertyName("autoBackupOffered")] public bool AutoBackupOffered { get; set; }
    }
}
