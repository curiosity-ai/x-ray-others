using System.Globalization;
using System.Text;

namespace XRay.Email.Archives;

/// <summary>Turns folder names and subjects into names that every file system takes.</summary>
internal static class EntryNames
{
    private const int MaxChars = 100;
    private const int MaxBytes = 180; // most file systems stop at 255 bytes, and the suffix has to fit

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string File(string? subject, long id, string extension) =>
        string.Create(CultureInfo.InvariantCulture, $"{Clean(subject, "no subject")} [{id:x}].{extension}");

    /// <summary>The number in the brackets at the end of a file name that <see cref="File"/> made.</summary>
    public static bool TryGetId(string path, out long id)
    {
        id = 0;
        var close = path.LastIndexOf(']');
        var open = path.LastIndexOf('[');
        return open >= 0 && close - open is > 1 and <= 17 && close + 5 == path.Length && path[close + 1] == '.' &&
            long.TryParse(path.AsSpan(open + 1, close - open - 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out id) && id >= 0;
    }

    public static string Clean(string? name, string whenEmpty)
    {
        var result = new StringBuilder();
        var bytes = 0;
        var space = false;
        foreach (var rune in (name ?? string.Empty).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (Rune.IsWhiteSpace(rune) || category == UnicodeCategory.Control)
            {
                space = result.Length > 0;
                continue;
            }

            // Invisible characters, direction overrides and halves of characters (which arrive as U+FFFD)
            if (category is UnicodeCategory.Format or UnicodeCategory.PrivateUse || rune.Value == 0xFFFD)
            {
                continue;
            }

            var safe = rune.Value is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? new Rune('_') : rune;
            var needed = safe.Utf8SequenceLength + (space ? 1 : 0);
            if (bytes + needed > MaxBytes || result.Length + safe.Utf16SequenceLength + (space ? 1 : 0) > MaxChars)
            {
                break;
            }

            if (space)
            {
                result.Append(' ');
                space = false;
            }

            result.Append(safe.ToString());
            bytes += needed;
        }

        // Windows drops dots and spaces at the end of a name
        var cleaned = result.ToString().TrimEnd('.', ' ');
        if (cleaned.Length == 0)
        {
            return whenEmpty;
        }

        var stem = cleaned.IndexOf('.') is var dot and >= 0 ? cleaned[..dot] : cleaned;
        return Reserved.Contains(stem.TrimEnd()) ? "_" + cleaned : cleaned;
    }
}
