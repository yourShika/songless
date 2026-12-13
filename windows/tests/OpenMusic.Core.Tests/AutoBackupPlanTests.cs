using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using Xunit;

namespace OpenMusic.Core.Tests;

/// <summary>The weekly backup's rules. The Swift twin is Tests/SonglessLogicTests/AutoBackupPlanTests.swift; both read
/// Fixtures/swift/auto-backup.json.</summary>
public sealed class AutoBackupPlanTests
{
    private static readonly JsonObject Cases = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "auto-backup.json")))!;

    private static DateTimeOffset At(JsonNode? node) => DateTimeOffset.FromUnixTimeSeconds((long)node!);
    private static AutoBackupSource Source(JsonNode? node) => Enum.Parse<AutoBackupSource>((string)node!, ignoreCase: true);

    [Fact]
    public void Due_after_a_week()
    {
        foreach (var c in Cases["due"]!.AsArray())
            Assert.True(AutoBackupPlan.IsDue(c!["last"] is { } last ? At(last) : null, At(c["now"])) == (bool)c["expect"]!, (string)c["name"]!);
    }

    [Fact]
    public void File_names()
    {
        foreach (var c in Cases["names"]!.AsArray())
        {
            var name = AutoBackupPlan.FileName(Source(c!["source"]), At(c["at"]));
            Assert.Equal((string)c["expect"]!, name);
            Assert.True(AutoBackupPlan.IsOwn(name, Source(c["source"])));
        }
    }

    [Fact]
    public void Old_ones_go()
    {
        foreach (var c in Cases["surplus"]!.AsArray())
            Assert.Equal(Names(c!["expect"]), AutoBackupPlan.Surplus(Names(c["files"]), Source(c["source"]), Names(c["written"] ?? c["files"]), (int)c["keep"]!));
    }

    private static IEnumerable<string> Names(JsonNode? list) => list!.AsArray().Select(n => (string)n!);

    [Fact]
    public void Remembers_what_it_wrote()
    {
        var names = AutoBackupPlan.Remembered(["a", "b", "c"], "d", ["a"]);
        Assert.Equal(["b", "c", "d"], names);
        Assert.Equal(["b", "d", "c"], AutoBackupPlan.Remembered(names, "c", []));
    }

    [Fact]
    public void Writing_keeps_the_newest_and_refuses_a_folder_that_is_gone()
    {
        var folder = Directory.CreateTempSubdirectory("songless-autobackup").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "Songless Backup 2020-01-01.json"), "by hand");
            var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            // Another PC's, in the same folder.
            var other = AutoBackupPlan.Write(folder, "{}", start.AddYears(-1), []).Path;
            IReadOnlyList<string> written = [];
            for (var week = 0; week < 8; week++) (_, written) = AutoBackupPlan.Write(folder, $"{{\"week\":{week}}}", start.AddDays(7 * week), written);
            Assert.True(File.Exists(other));
            var own = written.Order().ToList();
            Assert.Equal(AutoBackupPlan.Keep, own.Count);
            Assert.Equal("{\"week\":7}", File.ReadAllText(Path.Combine(folder, own[^1])));
            Assert.Equal("{\"week\":3}", File.ReadAllText(Path.Combine(folder, own[0])));
            Assert.Equal(AutoBackupPlan.Keep + 2, Directory.GetFiles(folder).Length);
            var gone = Path.Combine(folder, "gone");
            Assert.Throws<DirectoryNotFoundException>(() => AutoBackupPlan.Write(gone, "{}", start, []));
            Assert.False(Directory.Exists(gone));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
