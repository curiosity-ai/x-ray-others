using System.Globalization;

namespace XRay.Visio.Internal;

/// <summary>
/// Evaluates the arithmetic of a formula such as "Width*0.5-1.5 mm". Anything beyond it - references to other sheets, most functions -
/// gives null, and the cached value is used.
/// </summary>
internal ref struct Formula
{
    private const int MaxDepth = 32;

    private readonly ReadOnlySpan<char> _text;
    private readonly Func<string, double?> _cell;
    private int _at;
    private int _depth;

    private Formula(ReadOnlySpan<char> text, Func<string, double?> cell)
    {
        _text = text;
        _cell = cell;
    }

    public static double? Evaluate(string formula, Func<string, double?> cell)
    {
        if (formula.Length > 1024)
        {
            return null;
        }

        var parser = new Formula(formula, cell);
        var value = parser.Sum();
        parser.Space();
        return parser._at == formula.Length && value is { } number && double.IsFinite(number) ? number : null;
    }

    private void Space()
    {
        while (_at < _text.Length && _text[_at] == ' ')
        {
            _at++;
        }
    }

    private bool Take(char c)
    {
        Space();
        if (_at < _text.Length && _text[_at] == c)
        {
            _at++;
            return true;
        }

        return false;
    }

    private double? Sum()
    {
        if (++_depth > MaxDepth)
        {
            return null;
        }

        var left = Product();
        while (left is not null)
        {
            if (Take('+'))
            {
                left += Product();
            }
            else if (Take('-'))
            {
                left -= Product();
            }
            else
            {
                break;
            }
        }

        _depth--;
        return left;
    }

    private double? Product()
    {
        var left = Power();
        while (left is not null)
        {
            if (Take('*'))
            {
                left *= Power();
            }
            else if (Take('/'))
            {
                left /= Power();
            }
            else
            {
                break;
            }
        }

        return left;
    }

    private double? Power()
    {
        var value = Unary();
        while (value is not null && Take('^'))
        {
            value = Unary() is { } exponent ? Math.Pow(value.Value, exponent) : null;
        }

        return value;
    }

    private double? Unary()
    {
        var negative = false;
        while (true)
        {
            if (Take('-'))
            {
                negative = !negative;
            }
            else if (!Take('+'))
            {
                break;
            }
        }

        return negative ? -Primary() : Primary();
    }

    private double? Primary()
    {
        if (Take('('))
        {
            var inner = Sum();
            return Take(')') ? inner : null;
        }

        Space();
        var start = _at;
        if (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.'))
        {
            while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.' || (_text[_at] is 'E' or 'e' && _at + 1 < _text.Length && (char.IsAsciiDigit(_text[_at + 1]) || _text[_at + 1] is '-' or '+'))))
            {
                _at += _text[_at] is 'E' or 'e' ? 2 : 1;
            }

            return double.TryParse(_text[start.._at], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number * Unit() : null;
        }

        var name = Word();
        if (name.Length == 0)
        {
            return null;
        }

        if (!Take('('))
        {
            return _cell(name);
        }

        double? a = Sum(), b = null, c = null;
        if (Take(','))
        {
            b = Sum();
        }

        if (Take(','))
        {
            c = Sum();
        }

        if (!Take(')'))
        {
            return null;
        }

        return name.ToUpperInvariant() switch
        {
            "GUARD" when b is null => a,
            "ABS" when b is null => a is { } v ? Math.Abs(v) : null,
            "SQRT" when b is null => a is >= 0 ? Math.Sqrt(a.Value) : null,
            "SIN" when b is null => a is { } v ? Math.Sin(v) : null,
            "COS" when b is null => a is { } v ? Math.Cos(v) : null,
            "TAN" when b is null => a is { } v ? Math.Tan(v) : null,
            "MIN" when c is null && a is not null && b is not null => Math.Min(a.Value, b.Value),
            "MAX" when c is null && a is not null && b is not null => Math.Max(a.Value, b.Value),
            _ => null,
        };
    }

    private string Word()
    {
        Space();
        var start = _at;
        while (_at < _text.Length && (char.IsAsciiLetterOrDigit(_text[_at]) || _text[_at] is '.' or '!' or '_'))
        {
            _at++;
        }

        return _text[start.._at].ToString();
    }

    /// <summary>The factor to inches or radians of the unit after a number.</summary>
    private double? Unit()
    {
        var before = _at;
        var unit = Word();
        switch (unit.ToUpperInvariant())
        {
            case "":
                if (_at < _text.Length && _text[_at] == '%')
                {
                    _at++;
                    return 0.01;
                }

                _at = before;
                return 1;
            case "IN":
            case "DL":
            case "DA":
            case "RAD":
                return 1;
            case "MM":
                return 1 / 25.4;
            case "CM":
                return 1 / 2.54;
            case "M":
                return 1 / 0.0254;
            case "PT":
                return 1 / 72.0;
            case "P":
                return 1 / 6.0;
            case "FT":
                return 12;
            case "DEG":
                return Math.PI / 180;
            default:
                return null;
        }
    }
}
