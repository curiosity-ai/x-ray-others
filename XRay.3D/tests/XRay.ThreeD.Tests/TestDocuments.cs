namespace XRay.ThreeD.Tests;

/// <summary>
/// Locates the shared curiosity-ai/test_documents corpus: <c>XRAY_TEST_DOCUMENTS</c> when set, otherwise the first directory named
/// <c>test_documents</c> above the test binaries. Most tests of this package use its own dataset (<see cref="DatasetPaths"/>) and need no corpus.
/// </summary>
internal static class TestDocuments
{
    private static readonly Lazy<string?> Root = new(FindRoot);

    /// <summary>The path of a corpus file. Skips the test when there is no corpus; fails when the corpus lacks the file.</summary>
    public static string RequireFile(string relativePath)
    {
        if (Root.Value is not { } root)
        {
            Assert.Skip("test_documents not found. Run 'git submodule update --init --depth 1 test_documents' or set XRAY_TEST_DOCUMENTS.");
            throw new InvalidOperationException("unreachable");
        }

        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"Fixture '{relativePath}' is missing from the corpus at '{root}'. Update the test_documents submodule.");
        return path;
    }

    private static string? FindRoot()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("XRAY_TEST_DOCUMENTS");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Directory.Exists(fromEnvironment) ? Path.GetFullPath(fromEnvironment) : null;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            // An uninitialised submodule is an empty directory: treat it as absent.
            var candidate = Path.Combine(directory.FullName, "test_documents");
            if (Directory.Exists(candidate) && Directory.EnumerateFileSystemEntries(candidate).Any())
            {
                return candidate;
            }
        }

        return null;
    }
}
