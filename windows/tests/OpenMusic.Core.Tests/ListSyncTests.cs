using System.Collections.ObjectModel;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

public class ListSyncTests
{
    private sealed record Row(string Key, int Version = 0);

    private static (ObservableCollection<Row> Rows, int Changes) Sync(string from, string to)
    {
        var rows = new ObservableCollection<Row>(from.Select(c => new Row(c.ToString())));
        var kept = rows.ToDictionary(r => r, r => r);
        var changes = 0;
        rows.CollectionChanged += (_, _) => changes++;
        var changed = ListSync.Apply(rows, to.Select(c => c.ToString()).ToList(), r => r.Key, k => k, (_, _) => true, (k, _) => new Row(k));
        Assert.Equal(to, string.Concat(rows.Select(r => r.Key)));
        Assert.Equal(changes > 0, changed);
        // Rows that stayed are the same objects (their selection and marks with them).
        Assert.All(rows.Where(r => from.Contains(r.Key[0])), r => Assert.Same(kept[r], r));
        return (rows, changes);
    }

    [Theory]
    [InlineData("abcdef", "abcdef", 0)]
    [InlineData("abcdef", "abdef", 1)]
    [InlineData("abcdef", "abxcdef", 1)]
    [InlineData("abcdef", "bcdeaf", 1)]
    [InlineData("abcdef", "fabcde", 1)]
    [InlineData("abc", "", 3)]
    [InlineData("", "abc", 3)]
    public void OnlyWhatDiffersChanges(string from, string to, int changes) => Assert.Equal(changes, Sync(from, to).Changes);

    [Fact]
    public void AnyOrderComesOutRight()
    {
        var random = new Random(7);
        for (var i = 0; i < 300; i++)
        {
            var letters = "abcdefghij".ToCharArray();
            random.Shuffle(letters);
            var from = new string(letters, 0, random.Next(letters.Length + 1));
            random.Shuffle(letters);
            Sync(from, new string(letters, 0, random.Next(letters.Length + 1)));
        }
    }

    [Fact]
    public void ARowThatSaysSomethingElseIsMadeAnew()
    {
        var rows = new ObservableCollection<Row> { new("a"), new("b") };
        var first = rows[0];
        Assert.True(ListSync.Apply(rows, new[] { new Row("a"), new Row("b", 2) }, r => r.Key, r => r.Key, (r, w) => r == w, (w, _) => w));
        Assert.Same(first, rows[0]);
        Assert.Equal(2, rows[1].Version);
    }
}
