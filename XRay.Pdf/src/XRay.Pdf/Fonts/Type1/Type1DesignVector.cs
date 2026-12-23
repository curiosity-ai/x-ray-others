using System.Globalization;

namespace XRay.Pdf.Fonts.Type1;

/// <summary>
/// The design vector of a multiple master instance: the design coordinates its name carries, normalized through the program's
/// <c>BlendDesignMap</c> and turned into the <c>WeightVector</c> its blends weigh the master designs with.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.6.2.3: the <c>BaseFont</c> of a multiple master instance is its PostScript name with spaces replaced by
/// underscores, by convention ending in the numeric values of its design coordinates (<c>MinionMM_366_465_11_</c>). Adobe
/// Technical Note #5015 §3.7 describes what the multiple master <c>findfont</c> does with such a name: it parses the design
/// coordinates, normalizes them (<c>NormalizeDesignVector</c>, §3.8: piecewise linear interpolation through
/// <c>BlendDesignMap</c>, §3.5) and converts them to WeightVector values (<c>ConvertDesignVector</c>, §3.9 and Appendix D).
/// </para>
/// <para>
/// Both procedures are PostScript code "configured for the number of axes and master designs" of each font, which this reader does
/// not run. The normalization is fully described by <c>BlendDesignMap</c>; the conversion is the simple linear weighting of §3.9
/// only when every master design sits on a corner of the design space (<c>BlendDesignPositions</c> of zeros and ones, 2ⁿ designs
/// for n axes), which is every font without intermediate designs. A font with intermediate designs gets no vector from its name.
/// </para>
/// </remarks>
internal static class Type1DesignVector
{
    /// <summary>The most design axes a multiple master font has (TN 5015 §3.2: 2ⁿ + x = 16 master designs at most).</summary>
    public const int MaxAxes = 4;

    /// <summary>The most master designs a multiple master font has (TN 5015 §3.2).</summary>
    public const int MaxMasters = 16;

    /// <summary>The most points of one axis of <c>BlendDesignMap</c> (TN 5015 §3.5).</summary>
    public const int MaxMapPoints = 12;

    /// <summary>
    /// Returns the WeightVector of the instance <paramref name="name"/> names, or <see langword="null"/> when the name carries no
    /// design coordinate for every axis or the program does not say how to convert them.
    /// </summary>
    /// <param name="name">The instance's name: the font dictionary's <c>BaseFont</c>, or the program's <c>FontName</c>.</param>
    /// <param name="positions"><c>BlendDesignPositions</c>: for each master design, its place on each axis.</param>
    /// <param name="map"><c>BlendDesignMap</c>: for each axis, its points as design and blend coordinates in turn.</param>
    public static double[]? FromName(string? name, double[][]? positions, double[][]? map)
    {
        if (name is null || positions is null || map is null || map.Length is 0 or > MaxAxes)
        {
            return null;
        }

        Span<double> coordinates = stackalloc double[MaxAxes];
        if (!TryParseName(name, coordinates[..map.Length]))
        {
            return null;
        }

        for (int axis = 0; axis < map.Length; axis++)
        {
            coordinates[axis] = Normalize(map[axis], coordinates[axis]);
        }

        return Convert(positions, coordinates[..map.Length]);
    }

    /// <summary>
    /// Reads the design coordinates of an instance name: after the first underscore, exactly one number per axis, separated by
    /// anything that is not part of a number (TN 5015 §3.7: <c>MyriadMM_367wd_450wt</c>; ISO 32000-2 §9.6.2.3:
    /// <c>MinionMM_366_465_11_</c>).
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="coordinates">Receives one coordinate per axis.</param>
    /// <returns><see langword="false"/> when the name has no underscore or not exactly one number per axis.</returns>
    public static bool TryParseName(ReadOnlySpan<char> name, Span<double> coordinates)
    {
        int underscore = name.IndexOf('_');
        if (underscore < 0)
        {
            return false;
        }

        ReadOnlySpan<char> rest = name[(underscore + 1)..];
        int count = 0;
        int index = 0;
        while (index < rest.Length)
        {
            if (!char.IsAsciiDigit(rest[index]))
            {
                index++;
                continue;
            }

            int start = index;
            while (index < rest.Length && char.IsAsciiDigit(rest[index]))
            {
                index++;
            }

            // A fraction: a point between digits.
            if (index + 1 < rest.Length && rest[index] == '.' && char.IsAsciiDigit(rest[index + 1]))
            {
                index++;
                while (index < rest.Length && char.IsAsciiDigit(rest[index]))
                {
                    index++;
                }
            }

            if (count == coordinates.Length
                || !double.TryParse(rest[start..index], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value))
            {
                return false;
            }

            coordinates[count++] = value;
        }

        return count == coordinates.Length;
    }

    /// <summary>
    /// Maps a design coordinate to its blend coordinate, 0 to 1, by piecewise linear interpolation through one axis of
    /// <c>BlendDesignMap</c> (TN 5015 §3.5 and §3.8); a coordinate beyond the axis's limits gets the limit's.
    /// </summary>
    /// <param name="points">The axis's points: design and blend coordinates in turn, ascending in design coordinates.</param>
    /// <param name="design">The design coordinate.</param>
    public static double Normalize(ReadOnlySpan<double> points, double design)
    {
        int last = points.Length - 2;
        double blend;
        if (design <= points[0])
        {
            blend = points[1];
        }
        else if (design >= points[last])
        {
            blend = points[last + 1];
        }
        else
        {
            blend = points[last + 1];
            for (int point = 0; point < last; point += 2)
            {
                double low = points[point];
                double high = points[point + 2];
                if (design <= high)
                {
                    blend = high > low
                        ? points[point + 1] + ((design - low) / (high - low) * (points[point + 3] - points[point + 1]))
                        : points[point + 3];
                    break;
                }
            }
        }

        return double.IsFinite(blend) ? Math.Clamp(blend, 0, 1) : 0;
    }

    /// <summary>
    /// Turns normalized coordinates into WeightVector values by the simple linear weighting of TN 5015 §3.9 (Appendix D): each
    /// master design's weight is the product, over the axes, of the coordinate where the design sits at 1 and of one minus it
    /// where the design sits at 0, so a design weighs 1 at its own corner, 0 at every other, and all weigh the same in the middle.
    /// </summary>
    /// <param name="positions"><c>BlendDesignPositions</c>.</param>
    /// <param name="normalized">One blend coordinate per axis.</param>
    /// <returns>The weights, or <see langword="null"/> when the designs are not exactly the corners of the design space.</returns>
    public static double[]? Convert(double[][] positions, ReadOnlySpan<double> normalized)
    {
        int axes = normalized.Length;
        if (axes is 0 or > MaxAxes || positions.Length != 1 << axes)
        {
            return null;
        }

        // Every corner once: with 2ⁿ designs, that is every design on a corner and no two on the same one.
        int seen = 0;
        var weights = new double[positions.Length];
        for (int design = 0; design < positions.Length; design++)
        {
            double[] position = positions[design];
            if (position.Length != axes)
            {
                return null;
            }

            int corner = 0;
            double weight = 1;
            for (int axis = 0; axis < axes; axis++)
            {
                if (position[axis] == 1)
                {
                    corner |= 1 << axis;
                    weight *= normalized[axis];
                }
                else if (position[axis] == 0)
                {
                    weight *= 1 - normalized[axis];
                }
                else
                {
                    return null;
                }
            }

            if ((seen & (1 << corner)) != 0)
            {
                return null;
            }

            seen |= 1 << corner;
            weights[design] = weight;
        }

        return weights;
    }
}
