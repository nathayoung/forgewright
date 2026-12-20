namespace WinUIMail.Core.Calendar;

/// <summary>Where one multi-day event's bar goes in a week row of the month grid.</summary>
/// <param name="Item">The event.</param>
/// <param name="FirstColumn">First day column it covers in this week (0..6).</param>
/// <param name="LastColumn">Last day column it covers in this week (0..6, inclusive).</param>
/// <param name="Lane">Which stacked line of the row it sits on, 0 = top.</param>
public sealed record SpanPlacement<T>(T Item, int FirstColumn, int LastColumn, int Lane);

/// <summary>
/// Stacks the bars of multi-day events in one week row so they never overlap: earlier events go
/// first, longer ones before shorter ones starting the same day, each on the topmost free lane.
/// </summary>
public static class WeekSpanLayout
{
    public static IReadOnlyList<SpanPlacement<T>> Place<T>(IEnumerable<(T Item, int First, int Last)> spans)
    {
        var placed = new List<SpanPlacement<T>>();
        // laneEnds[i] = last column used on lane i so far.
        var laneEnds = new List<int>();
        foreach (var (item, first, last) in spans
                     .OrderBy(s => s.First)
                     .ThenByDescending(s => s.Last - s.First))
        {
            var lane = laneEnds.FindIndex(end => end < first);
            if (lane < 0)
            {
                lane = laneEnds.Count;
                laneEnds.Add(last);
            }
            else
            {
                laneEnds[lane] = last;
            }
            placed.Add(new SpanPlacement<T>(item, first, last, lane));
        }
        return placed;
    }
}
