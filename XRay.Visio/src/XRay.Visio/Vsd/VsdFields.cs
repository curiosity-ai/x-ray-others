// This file is part of X-Ray.Visio and derives from the libvisio project (version 0.1.12, src/lib/VSDFieldList.cpp),
// https://wiki.documentfoundation.org/DLP/Libraries/libvisio.
//
// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
// with this file, You can obtain one at http://mozilla.org/MPL/2.0/.

using System.Globalization;

namespace XRay.Visio.Vsd;

/// <summary>A field in a text: a string of the shape, or a number with its unit and the picture it is shown with.</summary>
/// <param name="Id">The number of the record.</param>
/// <param name="CellType">What kind of value it is.</param>
/// <param name="Number">The value of a number.</param>
/// <param name="NameId">The string of a text field; -2 for that of the master.</param>
/// <param name="Picture">The picture, if the record itself has it.</param>
/// <param name="FormatId">The string of the shape that holds the picture otherwise.</param>
/// <param name="Power">2 for an area and 3 for a volume, whose unit is that power of the unit in <paramref name="CellType"/>.</param>
internal readonly record struct VsdField(uint Id, int CellType, double Number, int NameId, string? Picture, int FormatId, int Power = 1)
{
    public bool IsText => CellType == VsdFields.Text;
}

/// <summary>Writes the fields of texts, whose shown value a binary drawing does not keep.</summary>
internal static class VsdFields
{
    public const int Text = 232;
    private const int Date = 40;
    private const int NoPicture = -1;

    /// <summary>A value with a power of a unit, which stands in a formula of its own.</summary>
    public const int Compound = 233;

    private const int Acres = 36;
    private const int Hectares = 37;
    private const int DrawingUnits = 64;
    private const int PageUnits = 63;
    private const int AngleUnits = 80;
    private const int Degrees = 81;
    private const int DegreeMinuteSecond = 82;
    private const int Radians = 83;
    private const double DegreesPerRadian = 180 / Math.PI;

    /// <summary>The strings of all fields of a shape in the order of their places in the text.</summary>
    public static List<string> Resolve(List<VsdField> own, Dictionary<uint, string> names, List<VsdField>? master, Dictionary<uint, string>? masterNames, int drawingUnit)
    {
        master ??= [];
        masterNames ??= [];
        var result = new List<string>();
        if (own.Count == 0)
        {
            foreach (var field in master)
            {
                var picture = PictureOf(field, masterNames);
                result.Add(field.IsText ? InCase(Name(masterNames, field.NameId), picture) : Show(field, picture, drawingUnit));
            }

            return result;
        }

        for (var i = 0; i < own.Count; i++)
        {
            var field = own[i];
            VsdField? below = i < master.Count ? master[i] : null;
            var picture = PictureOf(field, names) ?? (below is { } other && other.IsText == field.IsText ? PictureOf(other, masterNames) : null);
            if (field.IsText)
            {
                result.Add(InCase(field.NameId == -2 && below is { IsText: true } text ? Name(masterNames, text.NameId) : Name(names, field.NameId), picture));
                continue;
            }

            result.Add(Show(field, picture, drawingUnit));
        }

        return result;

        static string Name(Dictionary<uint, string> names, int id) => id >= 0 ? names.GetValueOrDefault((uint)id, "") : "";

        static string InCase(string text, string? picture) => picture switch
        {
            "@+" => text.ToUpperInvariant(),
            "@-" => text.ToLowerInvariant(),
            _ => text,
        };
    }

    /// <summary>The picture that the record has, or else the string it refers to.</summary>
    private static string? PictureOf(VsdField field, Dictionary<uint, string> names)
    {
        var text = field.Picture ?? (field.FormatId >= 0 ? names.GetValueOrDefault((uint)field.FormatId) : null);
        return string.IsNullOrWhiteSpace(text) ? null : IndexOf(text) switch { 38 => "@-", 39 => "@+", _ => text.Trim() };
    }

    /// <summary>The number of a predefined picture, written as "{&lt;200&gt;}" or "esc(200)"; -1 for another picture.</summary>
    private static int IndexOf(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        text = text.StartsWith("{<") && text.EndsWith(">}") ? text[2..^2]
            : text.StartsWith("esc(", StringComparison.OrdinalIgnoreCase) && text.EndsWith(")") ? text[4..^1]
            : default;
        return ushort.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : NoPicture;
    }

    private static string Show(VsdField field, string? picture, int drawingUnit)
    {
        if (!double.IsFinite(field.Number))
        {
            return "";
        }

        var type = field.CellType is DrawingUnits or PageUnits ? drawingUnit : field.CellType;
        var index = picture is null ? NoPicture : IndexOf(picture);
        return picture is not null && index == NoPicture && ShowOwn(field.Number, type, picture, field.Power) is { } text ? text : Show(field.Number, type, index, field.Power);
    }

    /// <summary>Shows a number with a predefined picture ([MS-VSDX] 2.5.9.4).</summary>
    private static string Show(double number, int type, int format, int power)
    {
        if (type == AngleUnits)
        {
            type = format switch { 11 => Radians, 12 => Degrees, _ => DegreeMinuteSecond };
        }

        // Pictures from 20 to 36 and from 40 on are dates and times.
        if (format is (>= 20 and <= 36) or (>= 40 and <= 221) || (format == NoPicture && type == Date))
        {
            return ShowDate(number, format);
        }

        var value = number * Math.Pow(Factor(type), power);
        if (type == DegreeMinuteSecond && format is 0 or 1 or 12 or NoPicture)
        {
            return InMinutes(number * DegreesPerRadian);
        }

        var unit = format is 1 or 3 or 5 or 7 or 9 or 11 or 12 or 16 or 18 ? Unit(type, power) : "";
        return format switch
        {
            2 or 3 => Number(value, "0") + unit,
            4 or 5 => Number(value, "0.0") + unit,
            6 or 7 => Number(value, "0.00") + unit,
            8 or 9 => Number(value, "0.000") + unit,
            10 => InFeet(number, 0),
            11 => Number(number, "0.####") + Unit(Radians),
            12 => Number(number * DegreesPerRadian, "0.#") + Unit(Degrees),
            13 => InFeet(number, 9),
            14 => InFeet(number, 99),
            15 or 16 => Fraction(value, 9) + unit,
            17 or 18 => Fraction(value, 99) + unit,
            _ => Number(value, "0.####") + unit,
        };
    }

    /// <summary>
    /// Shows a number with a picture of its own, such as "&lt;,cm&gt;0.00 u" or "{{dd/MM/yyyy}}" ([MS-VSDX] 2.5.9.6): digits, thousands, one
    /// fraction, units and dates. Null when the picture has something else.
    /// </summary>
    private static string? ShowOwn(double number, int type, string picture, int power)
    {
        var text = picture.AsSpan();
        if (picture.Length > 200)
        {
            return null;
        }

        if (text.StartsWith("{{") && text.EndsWith("}}"))
        {
            text = text[2..^2];
        }

        var isMoney = false;
        if (text.StartsWith("<") && text.IndexOf('>') is > 0 and var end)
        {
            var cast = text[1..end];
            var target = cast[(cast.LastIndexOf(',') + 1)..].Trim().ToString();
            text = text[(end + 1)..];
            isMoney = target == "$";
            if (target.Equals("FEET/INCH", StringComparison.OrdinalIgnoreCase))
            {
                return InFeet(number, text.Contains("/##", StringComparison.Ordinal) ? 99 : text.Contains('/') ? 9 : 0);
            }

            if (target.Length > 0 && !isMoney)
            {
                type = TypeOf(target);
                if (type < 0)
                {
                    return null;
                }
            }
        }

        text = text.Trim();
        if (text.IndexOfAny("#0") < 0)
        {
            return text.IndexOfAny("dDmMyYhHsStTcC") >= 0 && !text.Contains('@') && !text.Contains('[') ? ShowDate(number, text.ToString()) : null;
        }

        // What is no digit of the number stands before or after it.
        var first = text.IndexOfAny("#0.");
        var last = text.LastIndexOfAny("#0");
        if (last < first)
        {
            return null;
        }

        var digits = text[first..(last + 1)];
        var value = number * (isMoney ? 1 : Math.Pow(Factor(type), power));
        string shown;
        if (digits.Contains('/'))
        {
            shown = Fraction(value, digits.EndsWith("/##") ? 99 : 9);
        }
        else if (digits.ContainsAnyExcept("#0.,eE+-"))
        {
            return null;
        }
        else
        {
            shown = Number(value, digits.ToString());
        }

        return string.Concat(Around(text[..first]), shown, Around(text[(last + 1)..])).Trim();

        // "u", "uu" and "uuu" are the unit. The file does not tell which currency it means, so that is left out.
        string Around(ReadOnlySpan<char> part)
        {
            var unit = part.IndexOfAny("uU");
            var after = unit;
            while (after >= 0 && after < part.Length && part[after] is 'u' or 'U')
            {
                after++;
            }

            var result = unit < 0 ? part.ToString() : string.Concat(part[..unit], isMoney ? "" : Unit(type, power).TrimStart(' '), part[after..]);
            return result.Replace("\"", "", StringComparison.Ordinal).Replace("\\", "", StringComparison.Ordinal);
        }
    }

    private static string? ShowDate(double value, string picture)
    {
        if (value is not (> -657_434 and < 2_958_465))
        {
            return "";
        }

        var format = picture switch
        {
            "ddddd" => "M/d/yyyy",
            "dddddd" => "dddd, MMMM dd, yyyy",
            "T" => "h:mm:ss tt",
            "c" => "M/d/yyyy h:mm:ss tt",
            "C" => "dddd, MMMM dd, yyyy h:mm:ss tt",
            _ => picture.Replace("am/pm", "tt", StringComparison.OrdinalIgnoreCase).Replace('D', 'd').Replace('Y', 'y').Replace('S', 's'),
        };
        try
        {
            return DateTime.FromOADate(value).ToString(format.Length == 1 ? "%" + format : format, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string Number(double value, string format)
    {
        var text = value.ToString(format, CultureInfo.InvariantCulture);
        return text.AsSpan().ContainsAnyExcept("-0.") ? text : text.TrimStart('-');
    }

    private static string InMinutes(double degrees)
    {
        var seconds = Math.Round(Math.Abs(degrees) * 3600);
        return string.Create(CultureInfo.InvariantCulture, $"{(degrees < 0 && seconds > 0 ? "-" : "")}{Math.Floor(seconds / 3600):0} deg {Math.Floor(seconds / 60) % 60:0} min {seconds % 60:0} sec");
    }

    private static string InFeet(double inches, int denominator)
    {
        var sign = inches < 0 ? "-" : "";
        inches = Math.Abs(inches);
        var feet = Math.Floor((inches / 12) + 1e-9);
        var rest = Math.Max(0, inches - (feet * 12));
        return $"{sign}{Number(feet, "0")}' {(denominator == 0 ? Number(rest, "0.000") : Fraction(rest, denominator))}\"";
    }

    /// <summary>The nearest fraction with a denominator of one or two digits.</summary>
    private static string Fraction(double value, int limit)
    {
        var sign = value < 0 ? "-" : "";
        value = Math.Abs(value);
        var whole = Math.Floor(value);
        var rest = value - whole;
        int top = 0, bottom = 1;
        var best = rest;
        for (var d = 1; d <= limit; d++)
        {
            var n = (int)Math.Round(rest * d);
            var error = Math.Abs(rest - ((double)n / d));
            if (error < best - 1e-9)
            {
                (best, top, bottom) = (error, n, d);
            }
        }

        if (top == bottom)
        {
            (whole, top) = (whole + 1, 0);
        }

        var number = Number(whole, "0");
        return top == 0 ? (number == "0" ? "0" : sign + number)
            : string.Create(CultureInfo.InvariantCulture, $"{sign}{(number == "0" ? "" : number + " ")}{top}/{bottom}");
    }

    private static string ShowDate(double value, int format)
    {
        if (value is not (> -657_434 and < 2_958_465))
        {
            return "";
        }

        // The pictures of [MS-VSDX] 2.5.9.4. Those for Chinese, Japanese and Korean dates (40 to 81) are shown as short dates.
        return DateTime.FromOADate(value).ToString(format switch
        {
            21 or 201 => "dddd, MMMM dd, yyyy",
            22 or 203 => "M/d/yy",
            23 => "MM/dd/yy",
            24 => "MMM d, yyyy",
            25 or 202 => "MMMM d, yyyy",
            26 => "d/M/yy",
            27 => "dd/MM/yy",
            28 => "d MMM, yyyy",
            29 => "d MMMM, yyyy",
            30 or 214 => "h:mm:ss tt",
            31 => "h:mm",
            32 => "hh:mm",
            33 => "H:mm",
            34 or 215 => "HH:mm",
            35 or 36 or 213 => "h:mm tt",
            46 or (>= 66 and <= 75) or 80 or 81 => "h:mm tt",
            204 => "yyyy-MM-dd",
            205 => "d-MMM-yy",
            206 => "M.d.yyyy",
            207 => "MMM. d, yy",
            208 => "d MMMM yyyy",
            209 => "MMMM yy",
            210 => "MMM-yy",
            211 => "M/d/yyyy h:mm tt",
            212 => "M/d/yyyy h:mm:ss tt",
            216 => "HH:mm:ss",
            _ => "M/d/yyyy",
        }, CultureInfo.InvariantCulture);
    }

    /// <summary>What one inch, radian or day is in a unit.</summary>
    private static double Factor(int type) => type switch
    {
        33 => 100,

        // Used with a power of 2 only.
        Acres => 1 / Math.Sqrt(6_272_640),
        Hectares => 1 / Math.Sqrt(15_500_031),
        43 => 1 / 7.0,
        45 => 24,
        46 => 24 * 60,
        47 => 24 * 60 * 60,
        50 => 72,
        51 => 6,
        53 => 25.4 / 0.375,
        54 => 25.4 / 4.5,
        66 => 1 / 12.0,
        68 => 1 / 63_360.0,
        69 => 2.54,
        70 => 25.4,
        71 => 0.0254,
        72 => 0.0000254,
        75 => 1 / 36.0,
        76 => 1 / 72_913.386,
        Degrees or DegreeMinuteSecond => DegreesPerRadian,
        _ => 1,
    };

    /// <summary>The type of a unit by the name that pictures and formulas use for it.</summary>
    private static int TypeOf(string name) => name.ToUpperInvariant() switch
    {
        "%" => 33,
        "EW." or "EW" => 43,
        "ED." or "ED" => 44,
        "EH." or "EH" => 45,
        "EM." or "EM" => 46,
        "ES." or "ES" => 47,
        "PT" => 50,
        "P" => 51,
        "D" => 53,
        "C" => 54,
        "IN" or "IN." => 65,
        "FT" or "FT." => 66,
        "MI" or "MI." => 68,
        "CM" or "CM." => 69,
        "MM" or "MM." => 70,
        "M" or "M." => 71,
        "KM" or "KM." => 72,
        "YD" or "YD." => 75,
        "NM" or "NM." => 76,
        "DEG" => Degrees,
        "RAD" => Radians,
        _ => -1,
    };

    private static string Unit(int type, int power) =>
        Unit(type) + (power == 1 || type is Acres or Hectares ? "" : string.Create(CultureInfo.InvariantCulture, $"^{power}"));

    private static string Unit(int type) => type switch
    {
        33 => "%",
        Acres => " acres",
        Hectares => " ha",
        43 => " ew.",
        44 => " ed.",
        45 => " eh.",
        46 => " em.",
        47 => " es.",
        50 => " pt",
        51 => " p",
        53 => " d",
        54 => " c",
        65 => " in",
        66 => " ft",
        68 => " mi",
        69 => " cm",
        70 => " mm",
        71 => " m",
        72 => " km",
        75 => " yd",
        76 => " nm.",
        Degrees => " deg",
        Radians => " rad",
        84 => " min",
        85 => " sec",
        _ => "",
    };
}
