namespace XRay.Pdf.TestSupport;

/// <summary>
/// Finds the files the tests read: <c>pdf/engine</c> of the shared corpus (curiosity-ai/test_documents), and the data files kept
/// beside a test in this repository.
/// </summary>
/// <remarks>
/// The corpus is the directory <c>XRAY_TEST_DOCUMENTS</c> names, else the nearest <c>test_documents</c> above the test binaries
/// that holds these files.
/// </remarks>
public static class CorpusLocator
{
    /// <summary>The directory of the corpus files.</summary>
    public static string CorpusDirectory { get; } = FindCorpus();

    /// <summary>The <c>tests</c> directory of this package.</summary>
    public static string TestsDirectory { get; } = Above("XRay.Pdf.TestSupport") ?? throw new DirectoryNotFoundException("The tests must run from a checkout of the repository.");

    /// <summary>Every <c>.pdf</c> in the corpus directory, sorted by ordinal file name.</summary>
    public static string[] CorpusFiles() => CorpusFiles("*.pdf");

    /// <summary>Every file of the corpus directory that <paramref name="pattern"/> matches (such as <c>*.fdf</c>), sorted by ordinal file name.</summary>
    public static string[] CorpusFiles(string pattern)
    {
        string[] files = Directory.GetFiles(CorpusDirectory, pattern);
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    private static string FindCorpus()
    {
        string engine = Path.Combine("pdf", "engine");
        string? configured = Environment.GetEnvironmentVariable("XRAY_TEST_DOCUMENTS");
        string? root = string.IsNullOrWhiteSpace(configured) ? Above(Path.Combine("test_documents", engine)) : configured;
        string corpus = Path.Combine(root ?? "", string.IsNullOrWhiteSpace(configured) ? Path.Combine("test_documents", engine) : engine);
        return root is not null && Directory.Exists(corpus)
            ? corpus
            : throw new DirectoryNotFoundException("test_documents/pdf/engine not found. Run 'git submodule update --init --depth 1 test_documents'.");
    }

    private static string? Above(string relative)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, relative))) return directory.FullName;
        }

        return null;
    }
}
