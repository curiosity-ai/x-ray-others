using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Buffered SVG text output: numbers formatted with <see cref="double.TryFormat(Span{char}, out int, ReadOnlySpan{char}, IFormatProvider?)"/>
/// into a rented buffer that is handed to the <see cref="TextWriter"/> in large blocks, so writing an element allocates nothing.
/// </summary>
[SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The output is borrowed from the caller.")]
internal sealed class SvgWriter : IDisposable
{
    private const int Capacity = 16 * 1024;

    private static readonly string[] FixedFormats = ["F0", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12"];

    private readonly TextWriter _output;
    private char[] _buffer = ArrayPool<char>.Shared.Rent(Capacity);
    private int _length;
    private int _capture = -1;

    public SvgWriter(TextWriter output) => _output = output;

    /// <summary>Gets the characters written since <see cref="BeginCapture"/>, until the next write.</summary>
    public ReadOnlySpan<char> Captured => _capture < 0 ? default : _buffer.AsSpan(_capture, _length - _capture);

    /// <summary>Keeps what follows in the buffer (not flushed) until <see cref="EndCapture"/>, so it can be read or dropped.</summary>
    public void BeginCapture() => _capture = _length;

    /// <summary>Ends a capture; <paramref name="keep"/> false drops the captured characters.</summary>
    public void EndCapture(bool keep)
    {
        if (!keep)
        {
            _length = _capture;
        }

        _capture = -1;
    }

    public void Write(char value)
    {
        Ensure(1);
        _buffer[_length++] = value;
    }

    public void Write(ReadOnlySpan<char> value)
    {
        if (value.Length > Capacity && _capture < 0)
        {
            Flush();
            _output.Write(value);
            return;
        }

        Ensure(value.Length);
        value.CopyTo(_buffer.AsSpan(_length));
        _length += value.Length;
    }

    public void Write(int value)
    {
        Ensure(11);
        value.TryFormat(_buffer.AsSpan(_length), out int written, default, CultureInfo.InvariantCulture);
        _length += written;
    }

    /// <summary>Writes <paramref name="value"/> rounded to <paramref name="decimals"/> decimals, without trailing zeros or a negative zero.</summary>
    public void Write(double value, int decimals)
    {
        if (!double.IsFinite(value))
        {
            value = 0;
        }

        // Beyond 1e15 fixed notation would print garbage digits; such a coordinate is meaningless anyway.
        value = Math.Clamp(value, -1e15, 1e15);
        Ensure(40);
        Span<char> span = _buffer.AsSpan(_length);
        value.TryFormat(span, out int written, FixedFormats[Math.Clamp(decimals, 0, 12)], CultureInfo.InvariantCulture);
        if (span[..written].Contains('.'))
        {
            while (span[written - 1] == '0')
            {
                written--;
            }

            if (span[written - 1] == '.')
            {
                written--;
            }
        }

        if (written == 2 && span[0] == '-' && span[1] == '0')
        {
            span[0] = '0';
            written = 1;
        }

        _length += written;
    }

    /// <summary>Writes <paramref name="value"/> with about seven significant digits: for matrix coefficients, which may be tiny.</summary>
    public void WriteSignificant(double value)
    {
        if (!double.IsFinite(value))
        {
            value = 0;
        }

        double magnitude = Math.Abs(value);
        if (magnitude < 1e-9)
        {
            Write('0');
            return;
        }

        int decimals = Math.Clamp(6 - (int)Math.Floor(Math.Log10(magnitude)), 0, 12);
        Write(value, decimals);
    }

    /// <summary>Writes <paramref name="value"/> with XML escapes for text and attribute values.</summary>
    public void WriteEscaped(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
        {
            switch (c)
            {
                case '<':
                    Write("&lt;");
                    break;
                case '>':
                    Write("&gt;");
                    break;
                case '&':
                    Write("&amp;");
                    break;
                case '"':
                    Write("&quot;");
                    break;
                case < ' ' and not '\t' and not '\n' and not '\r':
                    // Not allowed in XML 1.0.
                    break;
                case >= '￾':
                    break;
                default:
                    Write(c);
                    break;
            }
        }
    }

    /// <summary>Writes a colour as <c>#rrggbb</c>.</summary>
    public void WriteColor(byte r, byte g, byte b)
    {
        Ensure(7);
        _buffer[_length++] = '#';
        WriteHex(r);
        WriteHex(g);
        WriteHex(b);
    }

    public void Flush()
    {
        if (_capture >= 0 || _length == 0)
        {
            return;
        }

        _output.Write(_buffer.AsSpan(0, _length));
        _length = 0;
    }

    public void Dispose()
    {
        if (_buffer.Length > 0)
        {
            _capture = -1;
            Flush();
            ArrayPool<char>.Shared.Return(_buffer);
            _buffer = [];
        }
    }

    private void WriteHex(byte value)
    {
        const string digits = "0123456789abcdef";
        _buffer[_length++] = digits[value >> 4];
        _buffer[_length++] = digits[value & 15];
    }

    private void Ensure(int count)
    {
        if (_length + count <= _buffer.Length)
        {
            return;
        }

        if (_capture < 0)
        {
            Flush();
            if (count <= _buffer.Length)
            {
                return;
            }
        }

        // A capture (or one huge write) needs everything in memory: grow.
        char[] larger = ArrayPool<char>.Shared.Rent(Math.Max(_buffer.Length * 2, _length + count));
        _buffer.AsSpan(0, _length).CopyTo(larger);
        ArrayPool<char>.Shared.Return(_buffer);
        _buffer = larger;
    }
}
