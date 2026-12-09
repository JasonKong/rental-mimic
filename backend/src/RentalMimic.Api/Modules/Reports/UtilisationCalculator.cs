namespace RentalMimic.Api.Modules.Reports;

/// <summary>A half-open period of time, <c>[Start, End)</c>.</summary>
public readonly record struct Span(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Length => End > Start ? End - Start : TimeSpan.Zero;
}

/// <summary>One unit's availability and hire in the period, as the reports read them from the database.</summary>
public sealed record UnitTime(int ProductId, IReadOnlyList<Span> Available, IReadOnlyList<Span> Hired);

/// <summary>What one product's units add up to over the period.</summary>
public sealed record ProductTime(int ProductId, int Units, TimeSpan Available, TimeSpan Hired);

/// <summary>
/// Utilisation (M17), pure: how long a product's units were available over a period and how long
/// they were hired. Both are clipped to the period; overlapping spans of one unit count once;
/// and hire counts only while the unit was available, so hired never exceeds available.
/// </summary>
public static class UtilisationCalculator
{
    public static IReadOnlyList<ProductTime> Calculate(Span period, IEnumerable<UnitTime> units) =>
        [.. units
            .GroupBy(u => u.ProductId)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var available = TimeSpan.Zero;
                var hired = TimeSpan.Zero;
                var count = 0;
                foreach (var unit in g)
                {
                    count++;
                    var free = Union(Clip(unit.Available, period));
                    available += Total(free);
                    hired += Total(Intersect(free, Union(Clip(unit.Hired, period))));
                }

                return new ProductTime(g.Key, count, available, hired);
            })];

    /// <summary>The spans cut to the period, without the empty ones.</summary>
    public static IEnumerable<Span> Clip(IEnumerable<Span> spans, Span period) =>
        spans
            .Select(s => new Span(s.Start > period.Start ? s.Start : period.Start, s.End < period.End ? s.End : period.End))
            .Where(s => s.End > s.Start);

    /// <summary>The spans merged so that none overlaps or touches another, in time order.</summary>
    public static List<Span> Union(IEnumerable<Span> spans)
    {
        var merged = new List<Span>();
        foreach (var span in spans.Where(s => s.End > s.Start).OrderBy(s => s.Start))
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = new Span(last.Start, span.End > last.End ? span.End : last.End);
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }

    /// <summary>What is left of <paramref name="from"/> once <paramref name="taken"/> is removed; both merged and in time order.</summary>
    public static List<Span> Subtract(IReadOnlyList<Span> from, IReadOnlyList<Span> taken)
    {
        var result = new List<Span>();
        foreach (var span in from)
        {
            var start = span.Start;
            foreach (var cut in taken.Where(c => c.End > span.Start && c.Start < span.End))
            {
                if (cut.Start > start)
                {
                    result.Add(new Span(start, cut.Start));
                }

                start = cut.End > start ? cut.End : start;
            }

            if (start < span.End)
            {
                result.Add(new Span(start, span.End));
            }
        }

        return result;
    }

    /// <summary>The time both lists cover; each list is already merged and in time order.</summary>
    public static List<Span> Intersect(IReadOnlyList<Span> a, IReadOnlyList<Span> b)
    {
        var result = new List<Span>();
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = a[i].Start > b[j].Start ? a[i].Start : b[j].Start;
            var end = a[i].End < b[j].End ? a[i].End : b[j].End;
            if (end > start)
            {
                result.Add(new Span(start, end));
            }

            if (a[i].End < b[j].End)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return result;
    }

    public static TimeSpan Total(IEnumerable<Span> spans) => spans.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Length);

    /// <summary>Days of unit time, to two decimals: 36 hours of one unit is 1.50.</summary>
    public static decimal Days(TimeSpan time) => decimal.Round((decimal)time.Ticks / TimeSpan.TicksPerDay, 2, MidpointRounding.AwayFromZero);

    /// <summary><c>hired / available</c> to four decimals, or null when nothing was available.</summary>
    public static decimal? Ratio(TimeSpan available, TimeSpan hired) =>
        available <= TimeSpan.Zero ? null : decimal.Round((decimal)hired.Ticks / available.Ticks, 4, MidpointRounding.AwayFromZero);
}
