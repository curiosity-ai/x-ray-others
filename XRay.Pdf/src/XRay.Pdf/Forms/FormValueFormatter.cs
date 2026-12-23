using System.Globalization;
using System.Numerics;
using System.Text;

namespace XRay.Pdf.Forms;

/// <summary>
/// The value rules of the recognized form scripts, in C#: parsing a field value as a number, the display strings of
/// <c>AFNumber_Format</c>, <c>AFPercent_Format</c>, <c>AFDate_FormatEx</c> and <c>AFSpecial_Format</c>, and a number written back as
/// JavaScript writes it. Every rule is culture-invariant: the machine culture is never used.
/// </summary>
/// <remarks>
/// Acrobat JavaScript API (<c>AFMakeNumber</c>, <c>util.printf</c>, <c>util.printd</c>, <c>util.printx</c>, <c>util.scand</c>), following
/// the behavior of the open-source reimplementation in pdf.js (<c>src/scripting_api/aform.js</c> and <c>util.js</c>). Not ISO 32000-2.
/// </remarks>
internal static class FormValueFormatter
{
    private static readonly string[] Months =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    private static readonly string[] Days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    // util.printd and util.scand: the longest letter run first.
    private static readonly string[] DateTokens = ["mmmm", "mmm", "mm", "m", "dddd", "ddd", "dd", "d", "yyyy", "yy", "HH", "H", "hh", "h", "MM", "M", "ss", "s", "tt", "t"];

    /// <summary>Returns the display string a recognized format script produces for <paramref name="value"/>.</summary>
    /// <param name="format">The recognized format call.</param>
    /// <param name="value">The field's value (<c>V</c>), or <see langword="null"/>.</param>
    /// <param name="currentYear">The year a date without one gets.</param>
    /// <returns>The display string.</returns>
    public static string Format(FormScript format, string? value, int currentYear) => format switch
    {
        NumberFormat number => FormatNumber(number, value),
        PercentFormat percent => FormatPercent(percent, value),
        DateFormat date => FormatDate(date.Format, value, currentYear),
        SpecialFormat special => FormatSpecial(special.Kind, value),
        _ => value ?? string.Empty,
    };

    /// <summary>
    /// Reads a field value as a number: a plain JavaScript number as is; otherwise, when the field has a number format, with its currency
    /// symbol, parentheses and separators removed; otherwise as <c>AFMakeNumber</c> does (the first comma read as a decimal point, the
    /// leading number of the text).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="format">The field's own number format (<c>AFNumber_Format</c> or <c>AFNumber_Keystroke</c>), or <see langword="null"/>.</param>
    /// <returns>The number, or <see langword="null"/> when the value is empty or not a number.</returns>
    public static double? ParseNumber(string? value, NumberFormat? format)
    {
        if (value is null)
        {
            return null;
        }

        string text = value.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (ParseNumberPrefix(text, out int length) is { } plain && length == text.Length)
        {
            return plain;
        }

        if (format is not null)
        {
            string cleaned = text;
            bool negative = false;
            if (format.Currency.Length > 0)
            {
                cleaned = cleaned.Replace(format.Currency, string.Empty, StringComparison.Ordinal).Trim();
            }

            if (cleaned.Length > 2 && cleaned[0] == '(' && cleaned[^1] == ')')
            {
                negative = true;
                cleaned = cleaned[1..^1].Trim();
                if (format.Currency.Length > 0)
                {
                    cleaned = cleaned.Replace(format.Currency, string.Empty, StringComparison.Ordinal).Trim();
                }
            }

            (char group, char decimalSeparator) = Separators(format.SeparatorStyle);
            if (group != '\0' && cleaned.Contains(group, StringComparison.Ordinal))
            {
                cleaned = Ungroup(cleaned, group, decimalSeparator) ?? string.Empty;
            }

            if (decimalSeparator == ',')
            {
                cleaned = cleaned.Replace(',', '.');
            }

            if (cleaned.Length > 0 && ParseNumberPrefix(cleaned, out length) is { } formatted && length == cleaned.Length)
            {
                return negative ? -formatted : formatted;
            }
        }

        // AFMakeNumber: trim, the first comma becomes a period, parseFloat; NaN and infinities are not numbers.
        int comma = text.IndexOf(',', StringComparison.Ordinal);
        string made = comma < 0 ? text : string.Concat(text.AsSpan(0, comma), ".", text.AsSpan(comma + 1));
        return ParseNumberPrefix(made, out _);
    }

    /// <summary>Removes the thousands separators of a number written with them; <see langword="null"/> when they do not group by three.</summary>
    private static string? Ungroup(string text, char group, char decimalSeparator)
    {
        int point = text.IndexOf(decimalSeparator, StringComparison.Ordinal);
        string whole = point < 0 ? text : text[..point];
        string[] groups = whole.TrimStart('-', '+').Split(group);
        if (groups[0].Length is < 1 or > 3 || groups.Skip(1).Any(digits => digits.Length != 3))
        {
            return null;
        }

        return whole.Replace(group.ToString(), string.Empty, StringComparison.Ordinal) + (point < 0 ? string.Empty : text[point..]);
    }

    /// <summary>Writes a number as JavaScript's <c>Number.prototype.toString</c> does: positional below 1e21, never <c>-0</c>.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text.</returns>
    public static string ToJavaScriptString(double value)
    {
        if (double.IsNaN(value))
        {
            return "NaN";
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? "Infinity" : "-Infinity";
        }

        if (value == 0)
        {
            return "0";
        }

        string shortest = value.ToString("R", CultureInfo.InvariantCulture);
        int e = shortest.IndexOf('E', StringComparison.Ordinal);
        if (e < 0)
        {
            return shortest;
        }

        int exponent = int.Parse(shortest.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        bool negative = shortest[0] == '-';
        string digits = shortest[(negative ? 1 : 0)..e].Replace(".", string.Empty, StringComparison.Ordinal);
        string sign = negative ? "-" : string.Empty;
        int point = exponent + 1; // digits d1 d2 … with the decimal point after `point` digits
        if (point > 21 || point < -5)
        {
            string mantissa = digits.Length == 1 ? digits : $"{digits[0]}.{digits[1..]}";
            return $"{sign}{mantissa}e{(exponent < 0 ? "-" : "+")}{Math.Abs(exponent).ToString(CultureInfo.InvariantCulture)}";
        }

        if (point <= 0)
        {
            return $"{sign}0.{new string('0', -point)}{digits}";
        }

        return point >= digits.Length
            ? $"{sign}{digits}{new string('0', point - digits.Length)}"
            : $"{sign}{digits[..point]}.{digits[point..]}";
    }

    /// <summary>The display string of <c>AFNumber_Format</c>: empty when the value is not a number.</summary>
    internal static string FormatNumber(NumberFormat format, string? value)
    {
        if (ParseNumber(value, format) is not { } number)
        {
            return string.Empty;
        }

        int sign = Math.Sign(number);
        var builder = new StringBuilder();
        bool parentheses = false;
        if (sign == -1 && format.CurrencyPrepended && format.NegativeStyle == 0)
        {
            builder.Append('-');
        }

        if (format.NegativeStyle is 2 or 3 && sign == -1)
        {
            builder.Append('(');
            parentheses = true;
        }

        if (format.CurrencyPrepended)
        {
            builder.Append(format.Currency);
        }

        if ((format.NegativeStyle != 0 || format.CurrencyPrepended) && sign == -1)
        {
            number = -number;
        }

        builder.Append(Fixed(number, format.Decimals, format.SeparatorStyle));
        if (!format.CurrencyPrepended)
        {
            builder.Append(format.Currency);
        }

        if (parentheses)
        {
            builder.Append(')');
        }

        return builder.ToString();
    }

    /// <summary>The display string of <c>AFPercent_Format</c>: the value times 100 and a percent sign; only the sign when the value is not a number.</summary>
    internal static string FormatPercent(PercentFormat format, string? value)
    {
        if (format.Decimals > PercentFormat.MaxDecimals || ParseNumber(value, null) is not { } number)
        {
            return "%";
        }

        string text = Fixed(number * 100, format.Decimals, format.SeparatorStyle);
        return format.PercentPrepended ? "%" + text : text + "%";
    }

    /// <summary>The display string of <c>AFDate_FormatEx</c>: the value read as a date in the format and written in it; the value as is when it is not a date.</summary>
    internal static string FormatDate(string format, string? value, int currentYear)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        return ParseDate(format, value, currentYear) is { } date ? PrintDate(format, date) : value;
    }

    /// <summary>The display string of <c>AFSpecial_Format</c> (<c>util.printx</c> masks); the value as is when empty.</summary>
    internal static string FormatSpecial(int kind, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        string mask = kind switch
        {
            0 => "99999",
            1 => "99999-9999",
            2 => PrintMask("9999999999", value).Length >= 10 ? "(999) 999-9999" : "999-9999",
            _ => "999-99-9999",
        };
        return PrintMask(mask, value);
    }

    /// <summary><c>util.printf("%,s.df", value)</c>: fixed decimals, thousands grouped by the separator style, a leading minus sign.</summary>
    internal static string Fixed(double value, int decimals, int separatorStyle)
    {
        if (!double.IsFinite(value))
        {
            return ToJavaScriptString(value);
        }

        string digits = ExactFixed(Math.Abs(value), decimals);
        int point = digits.IndexOf('.', StringComparison.Ordinal);
        ReadOnlySpan<char> whole = point < 0 ? digits : digits.AsSpan(0, point);
        (char group, char decimalSeparator) = Separators(separatorStyle);
        var builder = new StringBuilder(digits.Length + (digits.Length / 3) + 1);
        if (value < 0)
        {
            builder.Append('-');
        }

        for (int i = 0; i < whole.Length; i++)
        {
            if (group != '\0' && i > 0 && (whole.Length - i) % 3 == 0)
            {
                builder.Append(group);
            }

            builder.Append(whole[i]);
        }

        if (point >= 0)
        {
            builder.Append(decimalSeparator).Append(digits.AsSpan(point + 1));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Writes a finite non-negative number with <paramref name="decimals"/> decimals from its exact binary value, a tie rounded up, as
    /// <c>Number.prototype.toFixed</c> does (0.125 is 0.13; 1.005, which is a little less than 1.005, is 1.00).
    /// </summary>
    private static string ExactFixed(double value, int decimals)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        int exponent = (int)((bits >> 52) & 0x7FF);
        long fraction = bits & 0xFFFFFFFFFFFFFL;
        BigInteger mantissa = exponent == 0 ? fraction : fraction | (1L << 52);
        int power = (exponent == 0 ? 1 : exponent) - 1075; // value = mantissa × 2^power

        BigInteger scaled; // round(value × 10^decimals)
        if (power >= 0)
        {
            scaled = (mantissa << power) * BigInteger.Pow(10, decimals);
        }
        else
        {
            int k = -power; // value = mantissa × 5^k / 10^k
            BigInteger numerator = mantissa * BigInteger.Pow(5, k);
            if (decimals >= k)
            {
                scaled = numerator * BigInteger.Pow(10, decimals - k);
            }
            else
            {
                BigInteger divisor = BigInteger.Pow(10, k - decimals);
                scaled = BigInteger.DivRem(numerator, divisor, out BigInteger remainder);
                if (remainder * 2 >= divisor)
                {
                    scaled += 1;
                }
            }
        }

        string text = scaled.ToString(CultureInfo.InvariantCulture).PadLeft(decimals + 1, '0');
        return decimals == 0 ? text : $"{text[..^decimals]}.{text[^decimals..]}";
    }

    /// <summary>The thousands and decimal separators of <c>util.printf</c>'s <c>%,n</c> styles 0–4; <c>\0</c> for no grouping.</summary>
    private static (char Group, char Decimal) Separators(int style) => style switch
    {
        1 => ('\0', '.'),
        2 => ('.', ','),
        3 => ('\0', ','),
        4 => ('\'', '.'),
        _ => (',', '.'),
    };

    /// <summary>JavaScript's <c>parseFloat</c> on text with no leading whitespace: the longest leading decimal literal; <see langword="null"/> without one or when infinite.</summary>
    private static double? ParseNumberPrefix(string text, out int length)
    {
        length = 0;
        int i = 0;
        if (i < text.Length && text[i] is '+' or '-')
        {
            i++;
        }

        int digits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
            digits++;
        }

        if (i < text.Length && text[i] == '.')
        {
            int fraction = i + 1;
            while (fraction < text.Length && char.IsAsciiDigit(text[fraction]))
            {
                fraction++;
            }

            if (digits > 0 || fraction > i + 1)
            {
                digits += fraction - i - 1;
                i = fraction;
            }
        }

        if (digits == 0)
        {
            return null;
        }

        if (i < text.Length && text[i] is 'e' or 'E')
        {
            int exponent = i + 1;
            if (exponent < text.Length && text[exponent] is '+' or '-')
            {
                exponent++;
            }

            int exponentDigits = exponent;
            while (exponentDigits < text.Length && char.IsAsciiDigit(text[exponentDigits]))
            {
                exponentDigits++;
            }

            if (exponentDigits > exponent)
            {
                i = exponentDigits;
            }
        }

        if (!double.TryParse(text.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
        {
            return null;
        }

        length = i;
        return number;
    }

    /// <summary>Splits a date format into the letter runs of <c>util.printd</c> and literal text; a backslash quotes the next character.</summary>
    private static List<(string? Token, string Literal)> DateParts(string format)
    {
        var parts = new List<(string?, string)>();
        int i = 0;
        while (i < format.Length)
        {
            if (format[i] == '\\' && i + 1 < format.Length)
            {
                parts.Add((null, format[i + 1].ToString()));
                i += 2;
                continue;
            }

            string? token = null;
            foreach (string candidate in DateTokens)
            {
                if (string.CompareOrdinal(format, i, candidate, 0, candidate.Length) == 0)
                {
                    token = candidate;
                    break;
                }
            }

            if (token is null)
            {
                parts.Add((null, format[i].ToString()));
                i++;
            }
            else
            {
                parts.Add((token, string.Empty));
                i += token.Length;
            }
        }

        return parts;
    }

    /// <summary><c>util.printd</c>: writes <paramref name="date"/> in Acrobat's date letters, with English month and day names.</summary>
    internal static string PrintDate(string format, DateTime date)
    {
        var builder = new StringBuilder();
        int hour12 = 1 + ((date.Hour + 11) % 12);
        foreach ((string? token, string literal) in DateParts(format))
        {
            builder.Append(token switch
            {
                null => literal,
                "mmmm" => Months[date.Month - 1],
                "mmm" => Months[date.Month - 1][..3],
                "mm" => Two(date.Month),
                "m" => One(date.Month),
                "dddd" => Days[(int)date.DayOfWeek],
                "ddd" => Days[(int)date.DayOfWeek][..3],
                "dd" => Two(date.Day),
                "d" => One(date.Day),
                "yyyy" => date.Year.ToString(CultureInfo.InvariantCulture),
                "yy" => Two(date.Year % 100),
                "HH" => Two(date.Hour),
                "H" => One(date.Hour),
                "hh" => Two(hour12),
                "h" => One(hour12),
                "MM" => Two(date.Minute),
                "M" => One(date.Minute),
                "ss" => Two(date.Second),
                "s" => One(date.Second),
                "tt" => date.Hour < 12 ? "am" : "pm",
                _ => date.Hour < 12 ? "a" : "p",
            });
        }

        return builder.ToString();

        static string One(int value) => value.ToString(CultureInfo.InvariantCulture);
        static string Two(int value) => value.ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// <c>util.scand</c> then the lenient guess of <c>AFParseDateEx</c>: the value read exactly in the format, or else its numbers taken
    /// in the format's order of day, month, year, hours, minutes and seconds (a month name counts for the month). A two-digit year is
    /// 2000-2049 below 50 and 1950-1999 otherwise. <see langword="null"/> when the value is not a valid date.
    /// </summary>
    internal static DateTime? ParseDate(string format, string value, int currentYear)
    {
        List<(string? Token, string Literal)> parts = DateParts(format);
        return ParseExact(parts, value, currentYear) ?? ParseGuess(parts, value, currentYear);
    }

    private static DateTime? ParseExact(List<(string? Token, string Literal)> parts, string value, int currentYear)
    {
        var fields = new DateFields(currentYear);
        int position = 0;
        foreach ((string? token, string literal) in parts)
        {
            if (token is null)
            {
                if (string.CompareOrdinal(value, position, literal, 0, literal.Length) != 0)
                {
                    return null;
                }

                position += literal.Length;
                continue;
            }

            switch (token)
            {
                case "mmmm" or "mmm":
                    if (MatchName(Months, value, ref position, token.Length == 3) is not { } month)
                    {
                        return null;
                    }

                    fields.Month = month + 1;
                    break;
                case "dddd" or "ddd":
                    if (MatchName(Days, value, ref position, token.Length == 3) is null)
                    {
                        return null;
                    }

                    break;
                case "tt" or "t":
                    if (position >= value.Length || char.ToLowerInvariant(value[position]) is not ('a' or 'p'))
                    {
                        return null;
                    }

                    fields.Afternoon = char.ToLowerInvariant(value[position]) == 'p';
                    position++;
                    if (token == "tt")
                    {
                        if (position >= value.Length || char.ToLowerInvariant(value[position]) != 'm')
                        {
                            return null;
                        }

                        position++;
                    }

                    break;
                default:
                    int width = token switch { "yyyy" => 4, "m" or "d" or "H" or "h" or "M" or "s" => -2, _ => 2 };
                    if (ReadDigits(value, ref position, width) is not { } number)
                    {
                        return null;
                    }

                    fields.Set(token[0], number, twoDigitYear: token == "yy");
                    break;
            }
        }

        return position == value.Length ? fields.ToDate() : null;
    }

    private static DateTime? ParseGuess(List<(string? Token, string Literal)> parts, string value, int currentYear)
    {
        var fields = new DateFields(currentYear);
        bool monthNamed = false;
        if (parts.Any(part => part.Token is "mmmm" or "mmm"))
        {
            for (int i = 0; i < value.Length && !monthNamed; i++)
            {
                if (!char.IsAsciiLetter(value[i]) || (i > 0 && char.IsAsciiLetter(value[i - 1])))
                {
                    continue;
                }

                int position = i;
                if (MatchName(Months, value, ref position, abbreviated: true) is { } month)
                {
                    fields.Month = month + 1;
                    monthNamed = true;
                }
            }
        }

        var order = new List<char>();
        foreach ((string? token, _) in parts)
        {
            if (token is not null && token[0] is 'd' or 'm' or 'y' or 'H' or 'h' or 'M' or 's'
                && !(token is "dddd" or "ddd") && !(monthNamed && token[0] == 'm'))
            {
                char kind = token[0] == 'h' ? 'H' : token[0];
                if (!order.Contains(kind))
                {
                    order.Add(kind);
                }
            }
        }

        int next = 0;
        int index = 0;
        bool any = false;
        while (index < value.Length && next < order.Count)
        {
            if (!char.IsAsciiDigit(value[index]))
            {
                index++;
                continue;
            }

            int start = index;
            while (index < value.Length && char.IsAsciiDigit(value[index]))
            {
                index++;
            }

            if (index - start > 9)
            {
                return null;
            }

            int number = int.Parse(value.AsSpan(start, index - start), CultureInfo.InvariantCulture);
            char kind = order[next++];
            bool twoDigitYear = kind == 'y' && index - start <= 2;
            if (!fields.Set(kind, number, twoDigitYear))
            {
                return null;
            }

            any = true;
        }

        if (!any && !monthNamed)
        {
            return null;
        }

        if (parts.Any(part => part.Token is "tt" or "t"))
        {
            int letter = value.AsSpan().IndexOfAny("aApP");
            if (letter >= 0)
            {
                fields.Afternoon = value[letter] is 'p' or 'P';
            }
        }

        return fields.ToDate();
    }

    private static int? MatchName(string[] names, string value, ref int position, bool abbreviated)
    {
        for (int i = 0; i < names.Length; i++)
        {
            string name = abbreviated ? names[i][..3] : names[i];
            if (string.Compare(value, position, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                position += name.Length;
                return i;
            }
        }

        return null;
    }

    /// <summary>Reads exactly <paramref name="width"/> digits, or one or two when it is negative.</summary>
    private static int? ReadDigits(string value, ref int position, int width)
    {
        int maximum = Math.Abs(width);
        int start = position;
        while (position < value.Length && position - start < maximum && char.IsAsciiDigit(value[position]))
        {
            position++;
        }

        int count = position - start;
        if (count == 0 || (width > 0 && count != width))
        {
            return null;
        }

        return int.Parse(value.AsSpan(start, count), CultureInfo.InvariantCulture);
    }

    /// <summary><c>util.printx</c>: <c>9</c> a digit, <c>A</c> a letter, <c>X</c> a letter or digit, <c>?</c> any character, <c>*</c> the rest, <c>&gt;</c> <c>&lt;</c> <c>=</c> the case, <c>\</c> a literal; other mask characters are copied.</summary>
    internal static string PrintMask(string mask, string source)
    {
        var builder = new StringBuilder();
        int i = 0;
        int casing = 0;
        bool escaped = false;
        foreach (char command in mask)
        {
            if (escaped)
            {
                builder.Append(command);
                escaped = false;
                continue;
            }

            if (i >= source.Length)
            {
                break;
            }

            switch (command)
            {
                case '?':
                    builder.Append(Case(source[i++], casing));
                    break;
                case 'X':
                    Next(source, ref i, char.IsAsciiLetterOrDigit, builder, casing);
                    break;
                case 'A':
                    Next(source, ref i, char.IsAsciiLetter, builder, casing);
                    break;
                case '9':
                    Next(source, ref i, char.IsAsciiDigit, builder, casing);
                    break;
                case '*':
                    while (i < source.Length)
                    {
                        builder.Append(Case(source[i++], casing));
                    }

                    break;
                case '\\':
                    escaped = true;
                    break;
                case '>':
                    casing = 1;
                    break;
                case '<':
                    casing = 2;
                    break;
                case '=':
                    casing = 0;
                    break;
                default:
                    builder.Append(command);
                    break;
            }
        }

        return builder.ToString();

        static void Next(string source, ref int i, Func<char, bool> accepts, StringBuilder builder, int casing)
        {
            while (i < source.Length)
            {
                char c = source[i++];
                if (accepts(c))
                {
                    builder.Append(Case(c, casing));
                    return;
                }
            }
        }

        static char Case(char c, int casing) => casing switch
        {
            1 => char.ToUpperInvariant(c),
            2 => char.ToLowerInvariant(c),
            _ => c,
        };
    }

    /// <summary>The fields of a date being read; defaults as <c>util.scand</c>: the current year, January 1, 12:00:00.</summary>
    private struct DateFields(int year)
    {
        public int Year = year;
        public int Month = 1;
        public int Day = 1;
        public int Hour = 12;
        public int Minute;
        public int Second;
        public bool? Afternoon;

        public bool Set(char kind, int number, bool twoDigitYear)
        {
            switch (kind)
            {
                case 'y':
                    Year = twoDigitYear ? (number < 50 ? 2000 + number : number < 100 ? 1900 + number : number) : number;
                    return true;
                case 'm':
                    Month = number;
                    return number is >= 1 and <= 12;
                case 'd':
                    Day = number;
                    return number is >= 1 and <= 31;
                case 'H' or 'h':
                    Hour = number;
                    return number is >= 0 and <= 23;
                case 'M':
                    Minute = number;
                    return number is >= 0 and <= 59;
                default:
                    Second = number;
                    return number is >= 0 and <= 59;
            }
        }

        public readonly DateTime? ToDate()
        {
            int hour = Afternoon is { } afternoon ? (Hour % 12) + (afternoon ? 12 : 0) : Hour;
            if (Year is < 1 or > 9999 || Month is < 1 or > 12 || Day < 1 || Day > DateTime.DaysInMonth(Year, Month)
                || hour is < 0 or > 23 || Minute is < 0 or > 59 || Second is < 0 or > 59)
            {
                return null;
            }

            return new DateTime(Year, Month, Day, hour, Minute, Second, DateTimeKind.Unspecified);
        }
    }
}
