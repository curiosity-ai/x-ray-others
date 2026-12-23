using System.Buffers;
using System.Text;
using XRay.Pdf.Filters;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Filters;

/// <summary>The Group 4 CCITTFaxDecode encoder. ISO 32000-2 §7.4.6, Table 11; ITU-T T.6 §2.2 and §2.4.</summary>
public sealed class CcittFaxEncoderTests
{
    private static readonly CcittFaxDecodeFilter Filter = new();

    public static TheoryData<string, int, int> Bitmaps => new()
    {
        { "text", 1728, 64 },
        { "text", 2600, 24 },
        { "text", 5300, 12 },
        { "text", 203, 40 },
        { "blank", 1728, 30 },
        { "blank", 1, 5 },
        { "black", 1728, 30 },
        { "black", 9, 7 },
        { "black", 2561, 3 },
        { "random", 1, 40 },
        { "random", 7, 40 },
        { "random", 8, 40 },
        { "random", 63, 40 },
        { "random", 640, 120 },
        { "stripes", 333, 33 },
    };

    [Theory]
    [MemberData(nameof(Bitmaps))]
    public void A_bitmap_round_trips_through_the_decode_filter(string kind, int columns, int rows)
    {
        bool[][] bitmap = Bitmap(kind, columns, rows);
        byte[] packed = CcittEncoder.Pack(bitmap);

        byte[] encoded = Encode(new CcittFaxEncoder(columns), packed);
        (byte[] decoded, string[] codes) = FilterTesting.Run(Filter, encoded, $"<< /K -1 /Columns {columns} >>");

        Assert.Equal(packed, decoded);
        Assert.Empty(codes);
    }

    [Theory]
    [MemberData(nameof(Bitmaps))]
    public void The_code_is_the_reference_coding_of_T6_bit_for_bit(string kind, int columns, int rows)
    {
        bool[][] bitmap = Bitmap(kind, columns, rows);

        byte[] encoded = Encode(new CcittFaxEncoder(columns), CcittEncoder.Pack(bitmap));

        Assert.Equal(CcittEncoder.Encode(bitmap, new CcittEncoding(K: -1)), encoded);
    }

    [Fact]
    public void BlackIs1_reads_1_bits_as_black_and_the_decoder_with_the_same_parameter_returns_them()
    {
        bool[][] bitmap = CcittEncoder.SampleBitmap(45, 16);
        byte[] packed = CcittEncoder.Pack(bitmap, blackIs1: true);

        byte[] encoded = Encode(new CcittFaxEncoder(45, blackIs1: true), packed);
        (byte[] decoded, _) = FilterTesting.Run(Filter, encoded, "<< /K -1 /Columns 45 /BlackIs1 true >>");

        Assert.Equal(packed, decoded);
        Assert.Equal(Encode(new CcittFaxEncoder(45), CcittEncoder.Pack(bitmap)), encoded);
    }

    [Fact]
    public void Pad_bits_after_the_last_column_are_ignored()
    {
        bool[][] bitmap = CcittEncoder.SampleBitmap(13, 10);
        byte[] packed = CcittEncoder.Pack(bitmap);
        byte[] dirty = packed.ToArray();
        for (int i = 1; i < dirty.Length; i += 2)
        {
            dirty[i] ^= 0b0000_0111;
        }

        Assert.Equal(Encode(new CcittFaxEncoder(13), packed), Encode(new CcittFaxEncoder(13), dirty));
    }

    [Fact]
    public void EncodedByteAlign_and_EndOfBlock_false_are_written_as_the_parameters_ask()
    {
        bool[][] bitmap = CcittEncoder.SampleBitmap(333, 21);
        byte[] packed = CcittEncoder.Pack(bitmap);

        byte[] aligned = Encode(new CcittFaxEncoder(333), packed, "<< /K -1 /Columns 333 /EncodedByteAlign true >>");
        byte[] open = Encode(new CcittFaxEncoder(333), packed, "<< /K -1 /Columns 333 /EndOfBlock false >>");

        Assert.Equal(CcittEncoder.Encode(bitmap, new CcittEncoding(K: -1, EncodedByteAlign: true)), aligned);
        Assert.Equal(CcittEncoder.Encode(bitmap, new CcittEncoding(K: -1, EndOfBlock: false)), open);
        Assert.Equal(packed, FilterTesting.Run(Filter, open, "<< /K -1 /Columns 333 /EndOfBlock false /Rows 21 >>").Decoded);
    }

    [Fact]
    public void No_rows_is_EOFB_alone()
    {
        byte[] encoded = Encode(new CcittFaxEncoder(100), []);

        Assert.Equal<byte>([0x00, 0x10, 0x01], encoded);
    }

    [Theory]
    [InlineData("<< /K 0 /Columns 16 >>")]
    [InlineData("<< /Columns 16 >>")]
    [InlineData("<< /K -1 >>")]
    [InlineData("<< /K -1 /Columns 17 >>")]
    [InlineData("<< /K -1 /Columns 16 /BlackIs1 true >>")]
    [InlineData("<< /K -1 /Columns 16 /EndOfLine true >>")]
    [InlineData("<< /K -1 /Columns 16 /EndOfBlock 1 >>")]
    public void Parameters_the_encoder_cannot_honor_are_rejected(string parameters)
    {
        var encoder = new CcittFaxEncoder(16);

        Assert.Throws<ArgumentException>(() => Encode(encoder, new byte[4], parameters));
    }

    [Fact]
    public void Data_that_is_not_whole_rows_or_a_document_stream_without_parameters_is_rejected()
    {
        var encoder = new CcittFaxEncoder(16);
        var dictionary = new CosDictionary { [new CosName("Filter")] = FilterNames.CcittFaxDecode };

        Assert.Throws<ArgumentException>(() => Encode(encoder, new byte[3]));
        Assert.Throws<ArgumentException>(() => encoder.Encode(new byte[4], new ArrayBufferWriter<byte>(), new StreamEncoderContext { StreamDictionary = dictionary }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CcittFaxEncoder(0));
        Assert.Equal(FilterNames.CcittFaxDecode, encoder.Name);
    }

    internal static bool[][] Bitmap(string kind, int columns, int rows)
    {
        uint state = (uint)((columns * 31) + rows);
        bool[][] bitmap = new bool[rows][];
        for (int y = 0; y < rows; y++)
        {
            bool[] row = bitmap[y] = new bool[columns];
            for (int x = 0; x < columns; x++)
            {
                row[x] = kind switch
                {
                    "blank" => false,
                    "black" => true,
                    "random" => ((state = (state * 1664525) + 1013904223) >> 16 & 1) == 1,
                    "stripes" => ((x + y) / 3 % 2) == 0,
                    _ => false,
                };
            }
        }

        return kind == "text" ? CcittEncoder.SampleBitmap(columns, rows) : bitmap;
    }

    private static byte[] Encode(CcittFaxEncoder encoder, byte[] data, string? parameters = null)
    {
        var output = new ArrayBufferWriter<byte>();
        encoder.Encode(data, output, new StreamEncoderContext
        {
            Parameters = parameters is null ? null : (CosDictionary)CosObject.Parse(Encoding.Latin1.GetBytes(parameters)),
        });
        return output.WrittenSpan.ToArray();
    }
}
