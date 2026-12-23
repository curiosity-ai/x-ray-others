using System.Runtime.CompilerServices;
using System.Text;
using StbImageSharp;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Compares a result with the file kept for it in the <c>Snapshots</c> folder beside the test:
/// <c>Class.Method_parameter.extension</c>. Images are compared by their pixels, everything else as text.
/// </summary>
/// <remarks>
/// A result that differs is written next to the file as <c>.received</c>. Set <c>XRAY_PDF_ACCEPT=1</c> to write the
/// files instead of comparing; then read the difference before committing it.
/// </remarks>
public static class Snapshots
{
    /// <summary>Starts the comparison of a text.</summary>
    public static Snapshot Verify(string text, string extension = "txt", [CallerFilePath] string file = "", [CallerMemberName] string method = "") =>
        new(Encoding.UTF8.GetBytes(text), extension, file, method);

    /// <summary>Starts the comparison of a file.</summary>
    public static Snapshot Verify(Stream content, string extension, [CallerFilePath] string file = "", [CallerMemberName] string method = "")
    {
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        return new Snapshot(buffer.ToArray(), extension, file, method);
    }

    /// <summary>Starts the comparison of a list, one item to a line.</summary>
    public static Snapshot Verify(IEnumerable<string> lines, [CallerFilePath] string file = "", [CallerMemberName] string method = "") =>
        new(Encoding.UTF8.GetBytes(string.Join('\n', lines)), "txt", file, method);
}

/// <summary>A comparison about to be made; awaiting it makes it.</summary>
public sealed class Snapshot(byte[] content, string extension, string file, string method)
{
    private readonly List<object> _parameters = [];

    /// <summary>Names the parameters of the test, which has one file for each set of them.</summary>
    public Snapshot UseParameters(params object[] parameters)
    {
        _parameters.AddRange(parameters);
        return this;
    }

    /// <summary>Compares, and throws when the result differs.</summary>
    public TaskAwaiter GetAwaiter() => CompareAsync().GetAwaiter();

    /// <summary>The comparison as a task, for a test that returns it.</summary>
    public static implicit operator Task(Snapshot snapshot) => snapshot.CompareAsync();

    private async Task CompareAsync()
    {
        string name = string.Join('_', _parameters.Prepend(Path.GetFileNameWithoutExtension(file) + "." + method));
        string stem = Path.Combine(Path.GetDirectoryName(file)!, "Snapshots", name);
        string expected = $"{stem}.{extension}";
        string received = $"{stem}.received.{extension}";

        if (Environment.GetEnvironmentVariable("XRAY_PDF_ACCEPT") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(expected)!);
            await File.WriteAllBytesAsync(expected, content);
            return;
        }

        string? difference = File.Exists(expected) ? Difference(await File.ReadAllBytesAsync(expected)) : "There is no snapshot yet.";
        if (difference is null)
        {
            File.Delete(received);
            return;
        }

        await File.WriteAllBytesAsync(received, content);
        Assert.Fail($"{difference} Compare {received} with {expected}.");
    }

    private string? Difference(byte[] expected)
    {
        if (extension == "png")
        {
            ImageResult a = ImageResult.FromMemory(expected, ColorComponents.RedGreenBlueAlpha);
            ImageResult b = ImageResult.FromMemory(content, ColorComponents.RedGreenBlueAlpha);
            if (a.Width != b.Width || a.Height != b.Height) return $"The image is {b.Width} x {b.Height} and was {a.Width} x {a.Height}.";
            return a.Data.AsSpan().SequenceEqual(b.Data) ? null : "The pixels differ.";
        }

        string[] was = Lines(expected);
        string[] now = Lines(content);
        int line = was.Zip(now).TakeWhile(pair => pair.First == pair.Second).Count();
        return line == was.Length && line == now.Length ? null : $"Line {line + 1} is '{now.ElementAtOrDefault(line)}' and was '{was.ElementAtOrDefault(line)}'.";
    }

    private static string[] Lines(byte[] text) => Encoding.UTF8.GetString(text).TrimStart('\uFEFF').ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
}
