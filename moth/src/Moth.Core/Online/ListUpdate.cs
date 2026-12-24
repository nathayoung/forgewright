namespace Moth.Core.Online;

/// <summary>Brings a list on screen up to date by touching only the rows that differ, so the others don't flicker or lose focus.</summary>
public static class ListUpdate
{
    /// <summary>Makes <paramref name="rows"/> equal to <paramref name="wanted"/>, keeping rows that <paramref name="same"/> says look the same.</summary>
    /// <param name="rows">The rows on screen.</param>
    /// <param name="wanted">What should be there.</param>
    /// <param name="same">Whether a row can stay for a wanted one.</param>
    /// <param name="keep">Called with each row that stays and the one it stays for, to take over what doesn't show.</param>
    public static void Apply<T>(IList<T> rows, IReadOnlyList<T> wanted, Func<T, T, bool> same, Action<T, T>? keep = null)
    {
        for (var i = rows.Count - 1; i >= 0; i--)
            if (!((i < wanted.Count && same(rows[i], wanted[i])) || wanted.Any(w => same(rows[i], w)))) rows.RemoveAt(i);

        for (var i = 0; i < wanted.Count; i++)
        {
            var at = i;
            while (at < rows.Count && !same(rows[at], wanted[i])) at++;
            if (at == rows.Count)
            {
                rows.Insert(i, wanted[i]);
                continue;
            }
            if (at != i)
            {
                var row = rows[at];
                rows.RemoveAt(at);
                rows.Insert(i, row);
            }
            keep?.Invoke(rows[i], wanted[i]);
        }
        while (rows.Count > wanted.Count) rows.RemoveAt(rows.Count - 1);
    }
}
