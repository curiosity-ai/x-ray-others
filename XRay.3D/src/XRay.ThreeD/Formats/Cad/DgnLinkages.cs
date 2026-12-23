using System.Text;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// The attribute linkages behind an element's body: a word count, flags and a 16-bit id each. Ported from cadkit's
/// <c>crates/cadkit-dgn/src/native/linkage.rs</c> (MIT); the framing is GDAL dgnlib's (MIT/X). See THIRD_PARTY_NOTICES.md.
/// </summary>
internal ref struct DgnLinkages
{
    public const int StringLinkage = 0x56D2;
    public const int DependencyLinkage = 0x56D0;
    public const int FillLinkage = 0x0041;
    public const int AssociationLinkage = 0x7D2F;
    public const int CodePageLinkage = 0x80D4;

    /// <summary>Dependency applications: a tag to its tag set, and to the element it belongs to.</summary>
    public const int TagSetDependency = 0x2717;
    public const int TagTargetDependency = 0x2710;

    private ReadOnlySpan<byte> _rest;
    private readonly bool _v8;

    public DgnLinkages(ReadOnlySpan<byte> attributes, bool v8)
    {
        _rest = attributes;
        _v8 = v8;
        Id = 0;
        Bytes = default;
    }

    public int Id { get; private set; }

    /// <summary>The whole linkage, its four-byte head included.</summary>
    public ReadOnlySpan<byte> Bytes { get; private set; }

    public bool MoveNext()
    {
        while (_rest.Length >= 4)
        {
            int size;
            if (!_v8 && _rest[0] == 0 && _rest[1] is 0 or 0x80)
            {
                // An eight-byte database linkage of old V7 files: nothing here reads it.
                size = 8;
                if (_rest.Length < size)
                {
                    break;
                }

                _rest = _rest[size..];
                continue;
            }

            size = _v8 || (_rest[1] & 0x10) != 0 ? (_rest[0] + 1) * 2 : 0;
            if (size < 4 || size > _rest.Length)
            {
                break;
            }

            Id = DgnBinary.U16(_rest, 2);
            Bytes = _rest[..size];
            _rest = _rest[size..];
            return true;
        }

        _rest = default;
        return false;
    }

    /// <summary>The V8 string with this number (1 name, 2 description, 3 file name, 0x13 and 0x14 unit labels), or null.</summary>
    public static string? String(ReadOnlySpan<byte> attributes, uint number, Encoding encoding)
    {
        var links = new DgnLinkages(attributes, true);
        while (links.MoveNext())
        {
            var b = links.Bytes;
            if (links.Id == StringLinkage && b.Length >= 12 && DgnBinary.U32(b, 4) == number)
            {
                // Some writers count the terminator, some do not, so the length only cuts.
                var length = (int)Math.Min(DgnBinary.U32(b, 8), (uint)(b.Length - 12));
                var text = DgnText.Decode(b.Slice(12, length), encoding, linkage: true);
                return text.Length == 0 ? null : text;
            }
        }

        return null;
    }

    /// <summary>The first element id a V8 dependency linkage of this application points at, or 0.</summary>
    public static ulong Dependency(ReadOnlySpan<byte> attributes, int application)
    {
        var links = new DgnLinkages(attributes, true);
        while (links.MoveNext())
        {
            var b = links.Bytes;
            if (links.Id != DependencyLinkage || DgnBinary.U16(b, 4) != application || DgnBinary.U16(b, 10) == 0)
            {
                continue;
            }

            // Roots of type 2 and 3 are plain ids; types 9 and 10 take sixteen bytes with the id in the second half.
            switch (DgnBinary.U8(b, 9))
            {
                case 2 or 3:
                    return DgnBinary.U64(b, 12);
                case 9 or 10:
                    return DgnBinary.U64(b, 20);
            }
        }

        return 0;
    }

    /// <summary>
    /// The fill of a closed element: a colour index (V8 also has the by-level and by-cell values), or for a V8 gradient the mean of its keys as
    /// <paramref name="rgb"/>.
    /// </summary>
    public static bool Fill(ReadOnlySpan<byte> attributes, bool v8, out uint color, out int rgb)
    {
        color = 0;
        rgb = -1;
        var links = new DgnLinkages(attributes, v8);
        while (links.MoveNext())
        {
            var b = links.Bytes;
            if (links.Id != FillLinkage || b.Length < 12 && v8 || b.Length < 9)
            {
                continue;
            }

            if (!v8)
            {
                color = b[8];
                return true;
            }

            // Kind 8 is a fill (kind 9, on lines and arcs, is not); mode 0 solid, mode 1 a gradient.
            if (DgnBinary.U16(b, 4) != 8)
            {
                continue;
            }

            color = DgnBinary.U32(b, 8);
            if (DgnBinary.U16(b, 6) == 0)
            {
                return true;
            }

            if (DgnBinary.U16(b, 6) == 1 && Math.Min(DgnBinary.U16(b, 0x20), (b.Length - 0x28) / 16) is > 0 and var keys)
            {
                int red = 0, green = 0, blue = 0;
                for (var i = 0; i < keys; i++)
                {
                    red += b[0x28 + 16 * i + 8];
                    green += b[0x28 + 16 * i + 9];
                    blue += b[0x28 + 16 * i + 10];
                }

                rgb = (red / keys << 16) | (green / keys << 8) | (blue / keys);
                return true;
            }
        }

        return false;
    }

    /// <summary>The code page a V8 text states for itself, or 0.</summary>
    public static uint CodePage(ReadOnlySpan<byte> attributes)
    {
        var links = new DgnLinkages(attributes, true);
        while (links.MoveNext())
        {
            if (links.Id == CodePageLinkage)
            {
                return DgnBinary.U32(links.Bytes, 12);
            }
        }

        return 0;
    }

    /// <summary>The V7 association id (a tag set's number is its low word), or 0.</summary>
    public static uint Association(ReadOnlySpan<byte> attributes)
    {
        var links = new DgnLinkages(attributes, false);
        while (links.MoveNext())
        {
            if (links.Id == AssociationLinkage)
            {
                return DgnBinary.U32(links.Bytes, 4);
            }
        }

        return 0;
    }
}
