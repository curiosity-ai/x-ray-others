using System.Diagnostics;
using System.Xml.Linq;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// Validates a hybrid e-invoice with the Mustang validator, the de facto reference for Factur-X and ZUGFeRD files: the
/// PDF/A-3 file, its XMP <c>fx</c> properties, the embedded file and the CII XML against its profile's schema and Schematron.
/// Mustang is a Java command-line tool used by these tests only, never by the library (ADR 0001).
/// </summary>
/// <remarks>
/// The tool is the <c>Mustang-CLI</c> jar at the path in <c>XRAY_PDF_MUSTANG_JAR</c>, run with <c>java</c> from <c>JAVA_HOME</c>
/// or the PATH. Locally a test is skipped when it is missing; CI downloads a pinned, checksum-verified release and sets
/// <c>BROADSIDE_REQUIRE_MUSTANG=1</c>, which turns the skip into a failure so the check can never silently stop running there
/// (<c>.github/workflows/ci.yml</c>, job <c>mustang</c>).
/// </remarks>
internal static class Mustang
{
    /// <summary>Validates <paramref name="file"/> and returns what Mustang reports wrong with it.</summary>
    /// <param name="file">The PDF's bytes.</param>
    /// <returns>Each error as <c>section type: message</c>; empty when the file is valid.</returns>
    public static IReadOnlyList<string> Errors(byte[] file)
    {
        string jar = Find();
        string directory = Path.Combine(Path.GetTempPath(), $"xray-pdf-mustang-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "invoice.pdf");
        File.WriteAllBytes(path, file);
        try
        {
            // The working directory takes the log directory Mustang writes.
            var start = new ProcessStartInfo(Java())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = directory,
            };
            foreach (string argument in new[] { "-Xmx1G", "-Dfile.encoding=UTF-8", "-jar", jar, "--no-notices", "--action", "validate", "--source", path })
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            Task<string> error = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            int xml = output.IndexOf("<validation", StringComparison.Ordinal);
            Assert.True(xml >= 0, $"Mustang wrote no report (exit code {process.ExitCode}): {output}{error.Result}");
            XElement report = XDocument.Parse(output[xml..]).Root!;
            List<string> errors = [.. report.Descendants("error")
                .Select(element => $"{element.Parent?.Parent?.Name.LocalName ?? "report"} {(string?)element.Attribute("type")}: {element.Value.Trim()}")];
            string? status = (string?)report.Elements("summary").LastOrDefault()?.Attribute("status");
            if (errors.Count == 0 && (status != "valid" || process.ExitCode != 0))
            {
                errors.Add($"Mustang reports the file {status ?? "without a status"} (exit code {process.ExitCode}): {output[xml..]}");
            }

            return errors;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Java()
    {
        string name = OperatingSystem.IsWindows() ? "java.exe" : "java";
        string? home = Environment.GetEnvironmentVariable("JAVA_HOME");
        return !string.IsNullOrEmpty(home) && File.Exists(Path.Combine(home, "bin", name)) ? Path.Combine(home, "bin", name) : name;
    }

    private static string Find()
    {
        string? configured = Environment.GetEnvironmentVariable("XRAY_PDF_MUSTANG_JAR");
        if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
        {
            return configured;
        }

        const string missing = "The Mustang CLI jar is not at XRAY_PDF_MUSTANG_JAR; the Factur-X/ZUGFeRD checks run in CI, which downloads a pinned release.";
        if (Environment.GetEnvironmentVariable("XRAY_PDF_REQUIRE_MUSTANG") == "1")
        {
            Assert.Fail(missing);
        }

        Assert.Skip(missing);
        return null!;
    }
}
