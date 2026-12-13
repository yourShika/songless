using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Library;

/// <summary>The app a backup file comes from: an iPhone, a PC and an Android phone can share a folder without taking each other's files.</summary>
public enum AutoBackupSource { IPhone, Windows, Android }

/// <summary>When the weekly backup is due, what its files are called and which old ones go; and the writing itself
/// (<see cref="Write"/>). Port of Sources/SonglessLogic/AutoBackupPlan.swift, with the same cases
/// (Fixtures/auto-backup.json).</summary>
public static partial class AutoBackupPlan
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);
    /// <summary>The files kept in the folder, per device.</summary>
    public const int Keep = 5;

    /// <summary>Due a week after the last one, at once when there was none, and when the last one is dated in the future
    /// (the clock was wrong).</summary>
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) =>
        last is not { } at || now - at >= Interval || now - at < TimeSpan.FromHours(-1);

    /// <summary>"Songless Windows Backup 2026-12-12 18-30-05.json", in <paramref name="at"/>'s own offset.</summary>
    public static string FileName(AutoBackupSource source, DateTimeOffset at) =>
        Prefix(source) + at.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".json";

    /// <summary>The files this device wrote (<paramref name="written"/>) beyond the newest <paramref name="keep"/>.
    /// Everything else stays: a backup saved by hand, and those of another iPhone or PC that shares the folder.</summary>
    public static IReadOnlyList<string> Surplus(IEnumerable<string> names, AutoBackupSource source, IEnumerable<string> written, int keep = Keep)
    {
        var mine = written.ToHashSet(StringComparer.Ordinal);
        return [.. names.Where(n => IsOwn(n, source) && mine.Contains(n)).OrderDescending(StringComparer.Ordinal).Skip(keep)];
    }

    /// <summary>The names a device remembers as its own after it wrote <paramref name="file"/> and deleted
    /// <paramref name="gone"/>.</summary>
    public static IReadOnlyList<string> Remembered(IEnumerable<string> written, string file, IReadOnlyList<string> gone) =>
        [.. written.Where(n => n != file && !gone.Contains(n)).Append(file).TakeLast(50)];

    public static bool IsOwn(string name, AutoBackupSource source)
    {
        var prefix = Prefix(source);
        return name.StartsWith(prefix, StringComparison.Ordinal) && Stamp().IsMatch(name[prefix.Length..]);
    }

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}-[0-9]{2}-[0-9]{2}\.json\z")]
    private static partial Regex Stamp();

    private static string Prefix(AutoBackupSource source) => $"Songless {(source == AutoBackupSource.IPhone ? "iPhone" : source.ToString())} Backup ";

    /// <summary>Writes one backup into <paramref name="folder"/> (beside its final name first, so a write that breaks off
    /// leaves no half file under it) and takes the surplus out. Throws <see cref="DirectoryNotFoundException"/> when the
    /// folder is gone: it isn't made again, a drive that isn't plugged in would get its files somewhere else.</summary>
    /// <param name="written">The names this device wrote before.</param>
    /// <returns>The file's path, and the names to remember now.</returns>
    public static (string Path, IReadOnlyList<string> Written) Write(string folder, string json, DateTimeOffset now, IReadOnlyList<string> written,
        AutoBackupSource source = AutoBackupSource.Windows)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        var name = FileName(source, now);
        var path = Path.Combine(folder, name);
        var part = path + ".part";
        try
        {
            File.WriteAllText(part, json);
            File.Move(part, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        var surplus = Surplus(Directory.EnumerateFiles(folder, "*.json").Select(f => Path.GetFileName(f)!), source, written.Append(name));
        foreach (var old in surplus)
        {
            try { File.Delete(Path.Combine(folder, old)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return (path, Remembered(written, name, surplus));
    }
}
