using System.Text;

namespace XRay.Publisher.Internal;

/// <summary>Finds where an English word may be divided, with the patterns of TeX (Liang's method). Publisher's own dictionary differs in a few words.</summary>
internal static class Hyphenation
{
    /// <summary>Publisher divides a word only when this much of the line, in points, would stay empty.</summary>
    public const double Zone = 18;

    private const int LeftMinimum = 2, RightMinimum = 3, LongestWord = 64;

    private static readonly Lazy<Patterns> English = new(static () => new Patterns());

    /// <summary>The places in a word, with the marks around it, where a hyphen may stand.</summary>
    public static IReadOnlyList<int> Points(string text)
    {
        int first = 0, last = text.Length;
        while (first < last && char.IsPunctuation(text[first]))
        {
            first++;
        }

        while (last > first && char.IsPunctuation(text[last - 1]))
        {
            last--;
        }

        if (last - first is < LeftMinimum + RightMinimum or > LongestWord || text.AsSpan(first, last - first).ContainsAnyExcept(Letters))
        {
            return [];
        }

        var word = text[first..last].ToLowerInvariant();
        return [.. English.Value.Points(word).Where(p => p >= LeftMinimum && word.Length - p >= RightMinimum).Select(p => p + first)];
    }

    private static readonly System.Buffers.SearchValues<char> Letters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");

    private sealed class Patterns
    {
        private readonly Dictionary<string, byte[]> _patterns = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int[]> _exceptions = new(StringComparer.Ordinal);
        private readonly int _longest;

        public Patterns()
        {
            using var reader = new StreamReader(typeof(Hyphenation).Assembly.GetManifestResourceStream("XRay.Publisher.en-us.patterns")!, Encoding.ASCII);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                if (line[0] == '!')
                {
                    var parts = line[1..].Split('-');
                    var at = 0;
                    _exceptions[string.Concat(parts)] = [.. parts[..^1].Select(p => at += p.Length)];
                    continue;
                }

                var letters = new StringBuilder();
                var weights = new List<byte> { 0 };
                foreach (var c in line)
                {
                    if (char.IsAsciiDigit(c))
                    {
                        weights[^1] = (byte)(c - '0');
                    }
                    else
                    {
                        letters.Append(c);
                        weights.Add(0);
                    }
                }

                _patterns[letters.ToString()] = [.. weights];
                _longest = Math.Max(_longest, letters.Length);
            }
        }

        public IEnumerable<int> Points(string word)
        {
            if (_exceptions.TryGetValue(word, out var known))
            {
                return known;
            }

            var padded = $".{word}.";
            var values = new byte[padded.Length + 1];
            var lookup = _patterns.GetAlternateLookup<ReadOnlySpan<char>>();
            for (var start = 0; start < padded.Length; start++)
            {
                for (var length = 1; length <= Math.Min(_longest, padded.Length - start); length++)
                {
                    if (lookup.TryGetValue(padded.AsSpan(start, length), out var weights))
                    {
                        for (var i = 0; i < weights.Length; i++)
                        {
                            values[start + i] = Math.Max(values[start + i], weights[i]);
                        }
                    }
                }
            }

            return Enumerable.Range(1, word.Length - 1).Where(i => (values[i + 1] & 1) != 0);
        }
    }
}
