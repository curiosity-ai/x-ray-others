using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace XRay.Pdf.Forms;

/// <summary>
/// One recognized form script: a single call to an Acrobat <c>AF</c> function with literal arguments. Nothing else is recognized,
/// and nothing is ever run as JavaScript: there is no interpreter.
/// </summary>
/// <remarks>Acrobat JavaScript API, <c>AFSimple_Calculate</c>, <c>AFNumber_Format</c>, <c>AFNumber_Keystroke</c>, <c>AFPercent_Format</c>, <c>AFDate_FormatEx</c> and <c>AFSpecial_Format</c>; the triggers are ISO 32000-2 §12.6.3, Table 199.</remarks>
internal abstract record FormScript
{
    /// <summary>The longest script read; longer ones are not recognized without being scanned.</summary>
    internal const int MaxLength = 64 * 1024;

    /// <summary>Recognizes <paramref name="script"/> as exactly one call of the closed list, with literal arguments and an optional semicolon.</summary>
    /// <param name="script">The script text, as stored in the action's <c>JS</c> entry.</param>
    /// <param name="call">The call, when recognized.</param>
    /// <returns>Whether the script is one recognized call; comments, statements before or after it, and other functions are not.</returns>
    public static bool TryRecognize(string? script, [NotNullWhen(true)] out FormScript? call)
    {
        call = null;
        if (script is null || script.Length > MaxLength)
        {
            return false;
        }

        var reader = new Reader(script);
        if (!reader.TryReadCall(out string? name, out List<Argument>? arguments))
        {
            return false;
        }

        call = name switch
        {
            "AFSimple_Calculate" => SimpleCalculation.From(arguments),
            "AFNumber_Format" => NumberFormat.From(arguments, keystroke: false),
            "AFNumber_Keystroke" => NumberFormat.From(arguments, keystroke: true),
            "AFPercent_Format" => PercentFormat.From(arguments),
            "AFDate_FormatEx" => DateFormat.From(arguments),
            "AFSpecial_Format" => SpecialFormat.From(arguments),
            _ => null,
        };
        return call is not null;
    }

    /// <summary>A literal argument: a number, a string, a boolean, or an array of strings (<c>[…]</c> or <c>new Array(…)</c>).</summary>
    internal readonly record struct Argument(double? Number, string? Text, bool? Boolean, IReadOnlyList<string>? Strings)
    {
        /// <summary>Gets the argument as a JavaScript number would coerce it, for the numeric parameters: a number, or a boolean as 0 or 1.</summary>
        public double? AsNumber => Number ?? (Boolean is { } flag ? (flag ? 1 : 0) : null);

        /// <summary>Gets the argument as a truth value: a boolean, or a number other than 0.</summary>
        public bool? AsBoolean => Boolean ?? (Number is { } number ? number != 0 && !double.IsNaN(number) : null);
    }

    /// <summary>The single-call grammar: identifier, <c>(</c>, literals separated by commas, <c>)</c>, optional <c>;</c>, whitespace around tokens.</summary>
    private ref struct Reader(string text)
    {
        private readonly string _text = text;
        private int _position;

        public bool TryReadCall([NotNullWhen(true)] out string? name, [NotNullWhen(true)] out List<Argument>? arguments)
        {
            arguments = null;
            SkipWhitespace();
            name = ReadIdentifier();
            if (name is null)
            {
                return false;
            }

            SkipWhitespace();
            if (!Take('('))
            {
                return false;
            }

            arguments = [];
            SkipWhitespace();
            if (!Take(')'))
            {
                while (true)
                {
                    SkipWhitespace();
                    if (!TryReadArgument(out Argument argument))
                    {
                        return false;
                    }

                    arguments.Add(argument);
                    SkipWhitespace();
                    if (Take(')'))
                    {
                        break;
                    }

                    if (!Take(','))
                    {
                        return false;
                    }
                }
            }

            SkipWhitespace();
            Take(';');
            SkipWhitespace();
            return _position == _text.Length;
        }

        private bool TryReadArgument(out Argument argument)
        {
            argument = default;
            if (_position >= _text.Length)
            {
                return false;
            }

            char first = _text[_position];
            if (first is '"' or '\'')
            {
                if (ReadString() is not { } text)
                {
                    return false;
                }

                argument = new Argument(null, text, null, null);
                return true;
            }

            if (first == '[')
            {
                _position++;
                if (ReadStrings(']') is not { } strings)
                {
                    return false;
                }

                argument = new Argument(null, null, null, strings);
                return true;
            }

            if (first is '-' or '+' or '.' || char.IsAsciiDigit(first))
            {
                if (ReadNumber() is not { } number)
                {
                    return false;
                }

                argument = new Argument(number, null, null, null);
                return true;
            }

            switch (ReadIdentifier())
            {
                case "true":
                    argument = new Argument(null, null, true, null);
                    return true;
                case "false":
                    argument = new Argument(null, null, false, null);
                    return true;
                case "new":
                    SkipWhitespace();
                    if (ReadIdentifier() != "Array")
                    {
                        return false;
                    }

                    SkipWhitespace();
                    if (!Take('(') || ReadStrings(')') is not { } array)
                    {
                        return false;
                    }

                    argument = new Argument(null, null, null, array);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Reads string literals separated by commas up to <paramref name="close"/>, which may follow at once.</summary>
        private List<string>? ReadStrings(char close)
        {
            var strings = new List<string>();
            SkipWhitespace();
            if (Take(close))
            {
                return strings;
            }

            while (true)
            {
                SkipWhitespace();
                if (_position >= _text.Length || _text[_position] is not ('"' or '\'') || ReadString() is not { } text)
                {
                    return null;
                }

                strings.Add(text);
                SkipWhitespace();
                if (Take(close))
                {
                    return strings;
                }

                if (!Take(','))
                {
                    return null;
                }
            }
        }

        /// <summary>Reads a quoted string literal with the ECMAScript single-character, hexadecimal and Unicode escapes.</summary>
        private string? ReadString()
        {
            char quote = _text[_position++];
            var builder = new StringBuilder();
            while (_position < _text.Length)
            {
                char c = _text[_position++];
                if (c == quote)
                {
                    return builder.ToString();
                }

                if (c is '\n' or '\r' or '\u2028' or '\u2029')
                {
                    return null;
                }

                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }

                if (_position >= _text.Length)
                {
                    return null;
                }

                char escape = _text[_position++];
                switch (escape)
                {
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'b':
                        builder.Append('\b');
                        break;
                    case 'f':
                        builder.Append('\f');
                        break;
                    case 'v':
                        builder.Append('\v');
                        break;
                    case '0' when _position >= _text.Length || !char.IsAsciiDigit(_text[_position]):
                        builder.Append('\0');
                        break;
                    case 'x':
                        if (!TryReadHex(2, out int byteValue))
                        {
                            return null;
                        }

                        builder.Append((char)byteValue);
                        break;
                    case 'u':
                        if (!TryReadHex(4, out int unit))
                        {
                            return null;
                        }

                        builder.Append((char)unit);
                        break;
                    case '\r':
                        Take('\n');
                        break;
                    case '\n' or '\u2028' or '\u2029':
                        break;
                    default:
                        if (char.IsAsciiDigit(escape))
                        {
                            return null; // Legacy octal escapes are not recognized.
                        }

                        builder.Append(escape);
                        break;
                }
            }

            return null;
        }

        private bool TryReadHex(int digits, out int value)
        {
            value = 0;
            if (_position + digits > _text.Length
                || !int.TryParse(_text.AsSpan(_position, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }

            _position += digits;
            return true;
        }

        /// <summary>Reads a decimal numeric literal with an optional sign: digits, a fraction, an exponent.</summary>
        private double? ReadNumber()
        {
            int start = _position;
            if (_text[_position] is '-' or '+')
            {
                _position++;
                SkipWhitespace();
            }

            int digitsStart = _position;
            int mantissa = SkipDigits();
            if (Take('.'))
            {
                mantissa += SkipDigits();
            }

            if (mantissa == 0)
            {
                return null;
            }

            if (_position < _text.Length && _text[_position] is 'e' or 'E')
            {
                _position++;
                if (_position < _text.Length && _text[_position] is '-' or '+')
                {
                    _position++;
                }

                if (SkipDigits() == 0)
                {
                    return null;
                }
            }

            if (_position < _text.Length && (char.IsAsciiLetterOrDigit(_text[_position]) || _text[_position] is '_' or '$' or '.'))
            {
                return null;
            }

            double magnitude = double.Parse(_text.AsSpan(digitsStart, _position - digitsStart), NumberStyles.Float, CultureInfo.InvariantCulture);
            return _text[start] == '-' ? -magnitude : magnitude;
        }

        private int SkipDigits()
        {
            int start = _position;
            while (_position < _text.Length && char.IsAsciiDigit(_text[_position]))
            {
                _position++;
            }

            return _position - start;
        }

        private string? ReadIdentifier()
        {
            int start = _position;
            while (_position < _text.Length && (char.IsAsciiLetter(_text[_position]) || _text[_position] is '_' or '$'
                || (_position > start && char.IsAsciiDigit(_text[_position]))))
            {
                _position++;
            }

            return _position > start ? _text[start.._position] : null;
        }

        private bool Take(char c)
        {
            if (_position < _text.Length && _text[_position] == c)
            {
                _position++;
                return true;
            }

            return false;
        }

        private void SkipWhitespace()
        {
            while (_position < _text.Length && _text[_position] is ' ' or '\t' or '\n' or '\r' or '\v' or '\f' or '\u00A0' or '\uFEFF' or '\u2028' or '\u2029')
            {
                _position++;
            }
        }
    }
}

/// <summary><c>AFSimple_Calculate(cFunction, cFields)</c>: the sum, product, average, minimum or maximum of other fields.</summary>
/// <param name="Function">One of <c>SUM</c>, <c>PRD</c>, <c>AVG</c>, <c>MIN</c>, <c>MAX</c>.</param>
/// <param name="FieldNames">The operand fields' fully qualified names.</param>
internal sealed record SimpleCalculation(string Function, IReadOnlyList<string> FieldNames) : FormScript
{
    internal static SimpleCalculation? From(List<FormScript.Argument> arguments)
    {
        if (arguments is not [{ Text: "SUM" or "PRD" or "AVG" or "MIN" or "MAX" } function, var fields])
        {
            return null;
        }

        // AFMakeArrayFromList: an array as is, or one string split at a comma and an optional space.
        IReadOnlyList<string>? names = fields.Strings
            ?? (fields.Text is { } list ? list.Split([", ", ","], StringSplitOptions.None) : null);
        return names is null ? null : new SimpleCalculation(function.Text, names);
    }

    /// <summary>Applies the function to the operand values, as <c>AFSimple_Calculate</c> does, rounded to six decimals.</summary>
    /// <param name="values">The operand values; an empty or non-numeric operand counts as 0.</param>
    /// <returns>The result.</returns>
    public double Compute(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        double result = Function switch
        {
            "PRD" => values.Aggregate(1d, (product, value) => product * value),
            "AVG" => values.Sum() / values.Count,
            "MIN" => values.Min(),
            "MAX" => values.Max(),
            _ => values.Sum(),
        };

        // Math.round(1e6 * result) / 1e6, as the reference implementation does: JavaScript rounds half up.
        return Math.Floor((1e6 * result) + 0.5) / 1e6;
    }
}

/// <summary><c>AFNumber_Format(nDec, sepStyle, negStyle, currStyle, strCurrency, bCurrencyPrepend)</c>, or the keystroke script with the same arguments.</summary>
internal sealed record NumberFormat(int Decimals, int SeparatorStyle, int NegativeStyle, string Currency, bool CurrencyPrepended, bool IsKeystroke) : FormScript
{
    /// <summary>The most decimals recognized, as for <c>Number.prototype.toFixed</c>.</summary>
    internal const int MaxDecimals = 100;

    internal static NumberFormat? From(List<FormScript.Argument> arguments, bool keystroke)
    {
        if (arguments is not [var decimals, var separator, var negative, var currencyStyle, { Text: { } currency }, var prepend]
            || decimals.AsNumber is not { } nDec || separator.AsNumber is not { } sepStyle || negative.AsNumber is not { } negStyle
            || currencyStyle.AsNumber is null || prepend.AsBoolean is not { } prepended
            || !(nDec >= 0 && nDec <= MaxDecimals) || !double.IsFinite(sepStyle) || !double.IsFinite(negStyle))
        {
            return null;
        }

        return new NumberFormat((int)nDec, SeparatorStyleOf(sepStyle), (int)Math.Clamp(negStyle, int.MinValue, int.MaxValue), currency, prepended, keystroke);
    }

    /// <summary>Clamps a separator style to 0–4, as <c>util.printf</c>'s <c>%,n</c> takes it.</summary>
    internal static int SeparatorStyleOf(double style) => (int)Math.Clamp(Math.Floor(style), 0, 4);
}

/// <summary><c>AFPercent_Format(nDec, sepStyle, bPercentPrepend)</c>: the value times 100 with a percent sign.</summary>
internal sealed record PercentFormat(int Decimals, int SeparatorStyle, bool PercentPrepended) : FormScript
{
    /// <summary>Above this many decimals the reference implementation shows only the percent sign.</summary>
    internal const int MaxDecimals = 512;

    internal static PercentFormat? From(List<FormScript.Argument> arguments)
    {
        if (arguments.Count is not (2 or 3)
            || arguments[0].Number is not { } nDec || arguments[1].Number is not { } sepStyle || !(nDec >= 0) || !double.IsFinite(sepStyle))
        {
            return null;
        }

        bool prepended = false;
        if (arguments.Count == 3)
        {
            if (arguments[2].AsBoolean is not { } flag)
            {
                return null;
            }

            prepended = flag;
        }

        return new PercentFormat(nDec > MaxDecimals ? MaxDecimals + 1 : (int)nDec, NumberFormat.SeparatorStyleOf(sepStyle), prepended);
    }
}

/// <summary><c>AFDate_FormatEx(cFormat)</c>: a date shown in Acrobat's date letters.</summary>
internal sealed record DateFormat(string Format) : FormScript
{
    /// <summary>The longest date format recognized.</summary>
    internal const int MaxFormatLength = 256;

    internal static DateFormat? From(List<FormScript.Argument> arguments) =>
        arguments is [{ Text: { Length: > 0 and <= MaxFormatLength } format }] ? new DateFormat(format) : null;
}

/// <summary><c>AFSpecial_Format(psf)</c>: 0 zip code, 1 zip+4, 2 phone number, 3 social security number.</summary>
internal sealed record SpecialFormat(int Kind) : FormScript
{
    internal static SpecialFormat? From(List<FormScript.Argument> arguments) =>
        arguments is [{ Number: 0 or 1 or 2 or 3 } kind] ? new SpecialFormat((int)kind.Number.Value) : null;
}
