namespace XRay.Publisher.Internal;

/// <summary>Orders boxes as a person reads them: bands from the top down, and the columns within a band from the left.</summary>
internal static class ReadingOrder
{
    private const int MaxDepth = 32;

    public static List<T> Sort<T>(List<T> items, Func<T, Box> box)
    {
        if (items.Count > 2000)
        {
            return [.. items.OrderBy(i => box(i).Top).ThenBy(i => box(i).Left)];
        }

        var result = new List<T>(items.Count);
        Split(items, box, result, 0);
        return result;
    }

    private static void Split<T>(List<T> items, Func<T, Box> box, List<T> result, int depth)
    {
        if (items.Count > 1 && depth < MaxDepth)
        {
            var bands = Cut(items, i => (box(i).Top, box(i).Bottom));
            var parts = bands.Count > 1 ? bands : Cut(items, i => (box(i).Left, box(i).Right));
            if (parts.Count > 1)
            {
                foreach (var part in parts)
                {
                    Split(part, box, result, depth + 1);
                }

                return;
            }
        }

        result.AddRange(items.OrderBy(i => box(i).Top).ThenBy(i => box(i).Left));
    }

    /// <summary>Parts the items where no item crosses. Items that overlap by a tenth of the smaller one still count as apart.</summary>
    private static List<List<T>> Cut<T>(List<T> items, Func<T, (double From, double To)> range)
    {
        var result = new List<List<T>>();
        var (end, size) = (double.MinValue, 0.0);
        foreach (var item in items.OrderBy(i => range(i).From))
        {
            var (from, to) = range(item);
            if (result.Count == 0 || from >= end - (Math.Min(size, to - from) * 0.1))
            {
                result.Add([]);
                (end, size) = (to, to - from);
            }

            result[^1].Add(item);
            if (to > end)
            {
                (end, size) = (to, to - from);
            }
        }

        return result;
    }
}
