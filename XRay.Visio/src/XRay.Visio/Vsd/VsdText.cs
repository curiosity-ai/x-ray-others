// This file is part of X-Ray.Visio and derives from the libvisio project (version 0.1.12, src/lib/VSDParser.cpp, VSD6Parser.cpp, VSD5Parser.cpp and VSDContentCollector.cpp),
// https://wiki.documentfoundation.org/DLP/Libraries/libvisio.
//
// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
// with this file, You can obtain one at http://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;
using XRay.Visio.Internal;

namespace XRay.Visio.Vsd;

/// <summary>A font: its name, and the code page of text that is set in it, for versions that store text in bytes.</summary>
internal readonly record struct VsdFont(string Name, int CodePage);

internal sealed partial class VsdReader
{
    private const int Western = 1252;

    /// <summary>Stands for a field in a text: U+FFFC in version 11, the control character 1E before.</summary>
    private const char FieldMark = '\uFFFC';
    private const char OldFieldMark = '\u001E';

    /// <summary>The code pages of the fonts of the style sheets.</summary>
    private readonly Dictionary<int, int> _styleCodePages = [];

    private static readonly (string Suffix, byte Charset)[] FontSuffixes =
    [
        (" CE", 0xEE), (" Cyrillic", 0xCC), (" Cyr", 0xCC), (" CYR", 0xCC), (" Baltic", 0xBA), (" Greek", 0xA1), (" Tur", 0xA2), (" TUR", 0xA2),
        (" Hebrew", 0xB1), (" Arabic", 0xB2), (" Thai", 0xDE),
    ];

    /// <summary>A name: UTF-16 in version 11, bytes before.</summary>
    private string Decode(ReadOnlySpan<byte> bytes)
    {
        var text = _version == 11 ? Encoding.Unicode.GetString(bytes[..(bytes.Length & ~1)]) : EncodingOf(Western).GetString(bytes);
        var end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }

    private static Encoding EncodingOf(int codePage) => CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Encoding.Latin1;

    // Fonts

    private void ReadFont(VsdStream input)
    {
        input.Skip(4);
        AddFont(new VsdFont(Decode(input.Bytes(64)), Western));
    }

    private void ReadFontWithCharset(VsdStream input)
    {
        var end = input.Position + _chunk.Length;
        input.Skip(2);
        var charset = (byte)Id(input);
        var bytes = input.Bytes(Math.Max(0, end - input.Position));
        var length = bytes.IndexOf((byte)0);
        bytes = length < 0 ? bytes : bytes[..length];

        // Before Unicode, a font for another script was a font of another name.
        var ascii = Encoding.Latin1.GetString(bytes);
        if (charset == 0)
        {
            foreach (var (suffix, implied) in FontSuffixes)
            {
                if (ascii.Length > suffix.Length && ascii.EndsWith(suffix, StringComparison.Ordinal))
                {
                    bytes = bytes[..^suffix.Length];
                    charset = implied;
                    break;
                }
            }

            if (charset == 0 && ascii.StartsWith("GOST", StringComparison.Ordinal))
            {
                charset = 0xCC;
            }
        }

        var codePage = charset switch
        {
            0x80 => 932,
            0x81 => 949,
            0x86 => 936,
            0x88 => 950,
            0xA1 => 1253,
            0xA2 => 1254,
            0xA3 => 1258,
            0xB1 => 1255,
            0xB2 => 1256,
            0xBA => 1257,
            0xCC => 1251,
            0xDE => 874,
            0xEE => 1250,
            _ => Western,
        };
        AddFont(new VsdFont(EncodingOf(codePage).GetString(bytes), codePage));
    }

    private void AddFont(VsdFont font)
    {
        context.CountCell();
        _fonts[_chunk.Id] = font;
    }

    // Formats of text

    private void ReadCharacter(VsdStream input)
    {
        var count = _version < 6 ? input.U16() : input.U32();
        var known = _fonts.TryGetValue(input.U16(), out var font);
        int index = input.U8();
        var colour = _version < 6 ? ColourAt(index) : ReadColour(input);
        int style = input.U8(), caps = input.U8(), position = input.U8();
        var scale = input.U16() / 10000.0;
        input.Skip(2);
        var size = input.Double();
        if (input.Overrun)
        {
            return;
        }

        var cells = new Dictionary<string, Cell>(StringComparer.Ordinal);
        if (known && font.Name.Length > 0)
        {
            cells["Font"] = new Cell(font.Name);
        }

        Set(cells, "Color", colour);
        Set(cells, "Style", style & 15);
        Set(cells, "Case", caps & 3);
        Set(cells, "Pos", position & 3);
        Set(cells, "FontScale", scale);
        Set(cells, "Size", size);
        if (_version >= 6)
        {
            var more = input.U8();
            if (!input.Overrun)
            {
                Set(cells, "DblUnderline", more & 1);
                Set(cells, "Overline", (more >> 1) & 1);
                Set(cells, "Strikethru", (more >> 2) & 1);
                Set(cells, "DoubleStrikethrough", (more >> 5) & 1);
            }
        }

        var codePage = known ? font.CodePage : Western;
        if (_inStyles)
        {
            if (_style is { } sheet && AddStyleRow("Character", cells))
            {
                _styleCodePages[sheet.Id] = codePage;
            }
        }
        else if (_shape is { } shape)
        {
            shape.Characters[_chunk.Id] = new VsdRun(count, codePage, cells);
        }
    }

    private void ReadParagraph(VsdStream input)
    {
        var start = input.Position;
        var end = Math.Min(input.Length, start + _chunk.Length);
        var count = _version < 6 ? input.U16() : input.U32();
        var cells = new Dictionary<string, Cell>(StringComparer.Ordinal);
        Set(cells, input, "IndFirst", "IndLeft", "IndRight", "SpLine", "SpBefore", "SpAfter");
        int align = input.U8();
        if (input.Overrun)
        {
            return;
        }

        Set(cells, "HorzAlign", align);
        if (_version >= 6)
        {
            int bullet = input.U8();
            input.Skip(4);
            if (_version == 11)
            {
                var id = input.U16();
                input.Skip(2);
                var size = input.Double();
                var after = input.Quantity();
                if (!input.Overrun)
                {
                    if (id != 0 && _fonts.TryGetValue(id, out var font) && font.Name.Length > 0)
                    {
                        cells["BulletFont"] = new Cell(font.Name);
                    }

                    Set(cells, "BulletFontSize", size);
                    Set(cells, "TextPosAfterBullet", after);
                }
            }

            var flags = input.U32();
            if (!input.Overrun)
            {
                Set(cells, "Bullet", bullet);
                Set(cells, "Flags", flags & 1);
            }

            input.Skip(_version == 11 ? 34 : 5);
            ReadBulletText(input, cells, end);
        }

        if (_inStyles)
        {
            AddStyleRow("Paragraph", cells);
        }
        else if (_shape is { } shape)
        {
            shape.Paragraphs[_chunk.Id] = new VsdRun(count, Western, cells);
        }
    }

    private void ReadBulletText(VsdStream input, Dictionary<string, Cell> cells, long end)
    {
        while (input.Position + 6 <= end)
        {
            var next = input.Position;
            var length = input.U32();
            if (length < 6)
            {
                break;
            }

            next += length;
            if (input.U8() == 2 && input.U8() == 8)
            {
                input.Skip(1);
                int size = input.U8();
                if (Decode(input.Bytes(Math.Min(_version == 11 ? size * 2 : size, end - input.Position))) is { Length: > 0 } text)
                {
                    cells["BulletStr"] = new Cell(text);
                }

                break;
            }

            input.Position = next;
        }
    }

    private void ReadTabs(VsdStream input)
    {
        if (_shape is not { } shape)
        {
            return;
        }

        var count = _version < 6 ? input.U16() : input.U32();
        int stops = input.U8();
        var cells = new Dictionary<string, Cell>(StringComparer.Ordinal);
        for (var i = 0; i < stops; i++)
        {
            var position = input.Quantity();
            int align = input.U8();
            input.Skip(1);
            if (input.Overrun)
            {
                break;
            }

            var suffix = i.ToString(CultureInfo.InvariantCulture);
            Set(cells, "Position" + suffix, position);
            Set(cells, "Alignment" + suffix, align);
        }

        shape.Tabs[_chunk.Id] = new VsdRun(count, Western, cells);
    }

    private bool AddStyleRow(string section, Dictionary<string, Cell> cells)
    {
        if (_style is not { } sheet || sheet.Find(section) is not null)
        {
            return false;
        }

        sheet.Sections.Add(SectionOf(section, [cells]));
        return true;
    }

    private static Section SectionOf(string name, IEnumerable<Dictionary<string, Cell>> rows)
    {
        var section = new Section(name, 0);
        foreach (var cells in rows)
        {
            var row = new Row(section.Rows.Count);
            foreach (var (cell, value) in cells)
            {
                row.Cells[cell] = value;
            }

            section.Rows.Add(row);
        }

        return section;
    }

    // Texts and fields

    private void ReadText(VsdStream input)
    {
        if (_shape is not { } shape)
        {
            return;
        }

        input.Skip(8);
        var bytes = input.Bytes(_chunk.Length - 8L);
        context.CountBytes(bytes.Length);
        shape.Text = bytes.ToArray();
    }

    private void ReadField(VsdStream input)
    {
        if (_shape is not { } shape)
        {
            return;
        }

        var start = input.Position;
        input.Skip(_version < 6 ? 3 : 7);
        int type = input.U8();
        var isText = type == VsdFields.Text;
        var name = -1;
        double value = 0;
        if (!isText)
        {
            value = input.Double();
            input.Skip(2);
        }
        else
        {
            name = _version < 6 ? (short)input.U16() : (int)input.U32();
            input.Skip(6);
        }

        var formatId = _version < 6 ? -1 : (int)input.U32();
        if (_version >= 6 && input.Overrun)
        {
            return;
        }

        input.Overrun = false;
        var end = Math.Min(input.Length, start + _chunk.Length + _chunk.Trailer);
        var formulas = start + (_version switch { < 6 => 0x0E, 6 => 0x24, _ => 0x36 });
        var picture = ReadPicture(input, formulas, end);
        if (type == VsdFields.Compound && ReadCompound(input, formulas, end) is var (number, unit, power))
        {
            shape.Fields[_chunk.Id] = new VsdField(_chunk.Id, unit, number, name, picture, formatId, power);
            return;
        }

        shape.Fields[_chunk.Id] = new VsdField(_chunk.Id, type, value, name, picture, formatId);
    }

    /// <summary>The picture of a field, if the formula of that cell is just a string or the number of a predefined picture.</summary>
    private string? ReadPicture(VsdStream input, long start, long end)
    {
        input.Position = start;
        while (input.Position + 9 <= end)
        {
            var next = input.Position;
            var length = _version < 6 ? input.U16() : input.U32();
            if (length < 6)
            {
                break;
            }

            next += length;
            input.Skip(1);
            if (input.U8() == 2)
            {
                switch (input.U8())
                {
                    case 0x60:
                        int size = input.U8();
                        return Decode(input.Bytes(Math.Min(_version == 11 ? size * 2 : size, end - input.Position)));
                    case 0x62:
                        int number = input.U16();
                        if (input.U8() == 0x80 && input.U8() == 0xC2)
                        {
                            return string.Create(CultureInfo.InvariantCulture, $"esc({number})");
                        }

                        break;
                }
            }

            input.Position = next;
        }

        return null;
    }

    /// <summary>An area or volume: the number in cubic or square inches, the unit and its power.</summary>
    private static (double Number, int Unit, int Power)? ReadCompound(VsdStream input, long start, long end)
    {
        input.Position = start;
        while (input.Position + 32 <= end)
        {
            var next = input.Position;
            var length = input.U32();
            if (length < 6)
            {
                break;
            }

            if (input.U8() == 4 && length >= 32)
            {
                input.Position = next + 21;
                if (input.U8() == 0x46)
                {
                    var number = input.Double();
                    int unit = input.U8(), power = input.U8();
                    return power is >= 1 and <= 4 ? (number, unit, power) : null;
                }
            }

            input.Position = next + length;
        }

        return null;
    }

    private void FinishText(VsdShape shape, VsdShape? master, int drawingUnit)
    {
        List<VsdRun> characters = VsdShape.InOrder(shape.Characters, shape.CharacterOrder),
            paragraphs = VsdShape.InOrder(shape.Paragraphs, shape.ParagraphOrder),
            tabs = [.. shape.Tabs.Values];
        AddRows("Character", characters);
        AddRows("Paragraph", paragraphs);
        AddRows("Tabs", tabs);

        // A text without its own runs and fields is the master's as it stands.
        var text = shape.Text;
        if (text is null && (master?.Text is null || (characters.Count == 0 && paragraphs.Count == 0 && tabs.Count == 0 && shape.Fields.Count == 0)))
        {
            return;
        }

        text ??= master!.Text!;
        var masterFields = master is null ? null : VsdShape.InOrder(master.Fields, master.FieldOrder);
        var fields = VsdFields.Resolve(VsdShape.InOrder(shape.Fields, shape.FieldOrder), shape.Names, masterFields, master?.Names, drawingUnit);
        var codePage = characters.Count > 0 ? 0
            : master?.Characters.Values.FirstOrDefault() is { } run ? run.CodePage
            : StyleCodePage(shape.Sheet.TextStyle ?? master?.Sheet.TextStyle);
        shape.Sheet.Text = Pieces(text, characters, paragraphs, tabs, codePage, fields);

        void AddRows(string name, List<VsdRun> runs)
        {
            if (runs.Count > 0)
            {
                shape.Sheet.Sections.Add(SectionOf(name, runs.Select(r => r.Cells)));
            }
        }
    }

    private int StyleCodePage(int? style)
    {
        for (var steps = 0; steps < 32 && style is { } id; steps++)
        {
            if (_styleCodePages.TryGetValue(id, out var codePage))
            {
                return codePage;
            }

            style = _data.Styles.GetValueOrDefault(id)?.TextStyle;
        }

        return Western;
    }

    /// <summary>Cuts a text where the runs of characters, paragraphs and tabs end. Runs count characters, or bytes before version 11.</summary>
    private List<TextPiece> Pieces(byte[] text, List<VsdRun> characters, List<VsdRun> paragraphs, List<VsdRun> tabs, int codePage, List<string> fields)
    {
        var width = _version == 11 ? 2 : 1;
        var length = text.Length / width;
        while (length > 0 && text[(length * width) - 1] == 0 && text[(length - 1) * width] == 0)
        {
            length--;
        }

        var result = new List<TextPiece>();
        var field = 0;
        Span<int> index = stackalloc int[3];
        Span<long> end = stackalloc long[3];
        index.Clear();
        List<VsdRun>[] lists = [characters, paragraphs, tabs];
        for (var i = 0; i < 3; i++)
        {
            end[i] = lists[i].Count > 1 ? lists[i][0].Count : long.MaxValue;
        }

        var position = 0;
        while (position < length)
        {
            // The last run goes to the end, whatever it says.
            for (var i = 0; i < 3; i++)
            {
                while (end[i] <= position)
                {
                    index[i]++;
                    end[i] = index[i] + 1 < lists[i].Count ? end[i] + lists[i][index[i]].Count : long.MaxValue;
                }
            }

            var next = (int)Math.Min(length, Math.Min(end[0], Math.Min(end[1], end[2])));
            var bytes = text.AsSpan(position * width, (next - position) * width);
            var encoding = width == 2 ? Encoding.Unicode : EncodingOf(characters.Count > 0 ? characters[index[0]].CodePage : codePage);
            context.CountCell();
            result.Add(new TextPiece(Fill(encoding.GetString(bytes)), index[0], index[1], index[2]));
            position = next;
        }

        if (width == 1 && result.Count > 0)
        {
            // Only from version 11 on does the file hold the end of the last paragraph, as the XML formats do.
            result[^1] = result[^1] with { Text = result[^1].Text + "\n" };
        }

        return result;

        string Fill(string raw)
        {
            var filled = new StringBuilder(raw.Length);
            var skip = 0;
            foreach (var c in raw)
            {
                if (skip > 0)
                {
                    skip--;
                    continue;
                }

                switch (c)
                {
                    case FieldMark:
                    case OldFieldMark when width == 1:
                        var value = field < fields.Count ? fields[field] : "";
                        field++;

                        // In version 5 the category, code and format of the field follow it.
                        skip = _version < 6 ? 3 : 0;
                        context.CountBytes(value.Length);
                        filled.Append(value);
                        break;
                    case '\r' or '\u000E':
                        filled.Append('\n');
                        break;
                    default:
                        filled.Append(c);
                        break;
                }
            }

            return filled.ToString();
        }
    }
}
