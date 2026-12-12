using System.Collections.ObjectModel;

namespace OpenMusic.Core.Support;

/// <summary>Brings a list on screen up to date by changing only what differs, so the other rows keep their place, their
/// selection and the keyboard focus (a list made anew loses all three).</summary>
public static class ListSync
{
    /// <summary>Makes <paramref name="rows"/> list <paramref name="wanted"/> in its order: rows that are gone leave, moved
    /// ones move, new ones come in at their place. Returns whether anything changed.</summary>
    /// <param name="isFor">The row shows this item as it is now; a row of the same key that doesn't is made anew.</param>
    public static bool Apply<TRow, TItem>(ObservableCollection<TRow> rows, IReadOnlyList<TItem> wanted,
        Func<TRow, string> rowKey, Func<TItem, string> itemKey, Func<TRow, TItem, bool> isFor, Func<TItem, int, TRow> make)
    {
        var changed = false;
        var left = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in wanted) left[itemKey(item)] = left.GetValueOrDefault(itemKey(item)) + 1;
        for (var i = 0; i < rows.Count;)
        {
            var key = rowKey(rows[i]);
            if (left.GetValueOrDefault(key) > 0)
            {
                left[key]--;
                i++;
                continue;
            }
            rows.RemoveAt(i);
            changed = true;
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            var item = wanted[i];
            var key = itemKey(item);
            if (i >= rows.Count || rowKey(rows[i]) != key)
            {
                changed = true;
                var at = IndexOf(i + 1, key);
                if (at < 0)
                {
                    rows.Insert(i, make(item, i));
                    continue;
                }
                // One row moved down: take that one out instead of moving every row below it up.
                if (at == i + 1 && Target(i) is var to && to > i) rows.Move(i, Math.Min(to, rows.Count - 1));
                else rows.Move(at, i);
            }
            if (isFor(rows[i], item)) continue;
            rows[i] = make(item, i);
            changed = true;
        }
        return changed;

        int IndexOf(int from, string key)
        {
            for (var j = from; j < rows.Count; j++)
                if (rowKey(rows[j]) == key) return j;
            return -1;
        }

        int Target(int row)
        {
            var key = rowKey(rows[row]);
            for (var j = row + 1; j < wanted.Count; j++)
                if (itemKey(wanted[j]) == key) return j;
            return -1;
        }
    }
}
