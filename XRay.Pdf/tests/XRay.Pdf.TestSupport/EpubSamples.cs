using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Writes EPUB publications (OCF ZIP containers) entry by entry, deterministically: entries in the order added, every timestamp the
/// same, the <c>mimetype</c> file first and stored. Shared by the EPUB tests and the <c>epub-container</c> fuzz target.
/// </summary>
/// <remarks>EPUB 3.3 §4.3 (the OCF ZIP container) and §4.3.3 (the <c>mimetype</c> file).</remarks>
public sealed class EpubBuilder
{
    private static readonly DateTimeOffset Timestamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly List<(string Path, byte[] Bytes)> _entries = [];

    /// <summary>Gets or sets whether the <c>mimetype</c> file is written first; false leaves it out.</summary>
    public bool WriteMimetype { get; set; } = true;

    /// <summary>Adds an entry with UTF-8 text.</summary>
    public EpubBuilder Add(string path, string text) => Add(path, Encoding.UTF8.GetBytes(text));

    /// <summary>Adds an entry, or replaces the entry already at <paramref name="path"/> in its place.</summary>
    public EpubBuilder Add(string path, byte[] bytes)
    {
        int index = _entries.FindIndex(e => e.Path == path);
        if (index >= 0)
        {
            _entries[index] = (path, bytes);
            return this;
        }

        _entries.Add((path, bytes));
        return this;
    }

    /// <summary>Writes the container.</summary>
    public byte[] Build()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (WriteMimetype)
            {
                Write(zip, "mimetype", "application/epub+zip"u8.ToArray(), CompressionLevel.NoCompression);
            }

            foreach ((string path, byte[] bytes) in _entries)
            {
                Write(zip, path, bytes, CompressionLevel.Optimal);
            }
        }

        return stream.ToArray();
    }

    private static void Write(ZipArchive zip, string path, byte[] bytes, CompressionLevel level)
    {
        ZipArchiveEntry entry = zip.CreateEntry(path, level);
        entry.LastWriteTime = Timestamp;
        using Stream output = entry.Open();
        output.Write(bytes);
    }
}

/// <summary>Hand-written minimal EPUB 2 and EPUB 3 publications, one feature each, built by <see cref="EpubBuilder"/>.</summary>
/// <remarks>EPUB 3.3 §4 (OCF), §5 (package document), §7 (navigation document); EPUB 2 OPF and NCX.</remarks>
public static class EpubSamples
{
    /// <summary>The unique identifier of the samples, which keys their font obfuscation.</summary>
    public const string Identifier = "urn:uuid:0c2f6a52-6d1e-4f3c-9a7e-841000000841";

    /// <summary>A 1 by 1 red PNG.</summary>
    public static byte[] Pixel { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    /// <summary>The container file naming <paramref name="packagePath"/>.</summary>
    public static string ContainerXml(string packagePath = "OEBPS/content.opf") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles><rootfile full-path="{packagePath}" media-type="application/oebps-package+xml"/></rootfiles>
        </container>
        """;

    /// <summary>An XHTML content document.</summary>
    public static string Xhtml(string title, string body, string head = "", string language = "en") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE html>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="{language}" lang="{language}">
        <head><title>{title}</title>{head}</head>
        <body>{body}</body>
        </html>
        """;

    /// <summary>
    /// An EPUB 3 publication: two chapters with a style sheet, an image, a link from the first chapter to a section of the second, a
    /// navigation document (not in the spine) with nested entries, and accessibility metadata.
    /// </summary>
    public static EpubBuilder Epub3(string extraMetadata = "", string extraManifest = "", string extraSpine = "") => new EpubBuilder()
        .Add("META-INF/container.xml", ContainerXml())
        .Add("OEBPS/content.opf", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid" xml:lang="en">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="uid">{Identifier}</dc:identifier>
                <dc:title>A Minimal Book</dc:title>
                <dc:creator>Ada Writer</dc:creator>
                <dc:creator>Bo Editor</dc:creator>
                <dc:language>en-US</dc:language>
                <dc:subject>Testing</dc:subject>
                <dc:subject>EPUB</dc:subject>
                <meta property="dcterms:modified">2026-01-01T00:00:00Z</meta>
                <meta property="schema:accessMode">textual</meta>
                <meta property="schema:accessMode">visual</meta>
                <meta property="schema:accessibilityFeature">structuralNavigation</meta>
                <meta property="schema:accessibilityFeature">alternativeText</meta>
                <meta property="schema:accessibilitySummary">Headings and a table of contents; the image has alternate text.</meta>
                {extraMetadata}
              </metadata>
              <manifest>
                <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="css" href="css/book.css" media-type="text/css"/>
                <item id="img" href="images/pixel.png" media-type="image/png"/>
                <item id="ch1" href="text/chapter%201.xhtml" media-type="application/xhtml+xml"/>
                <item id="ch2" href="text/chapter2.xhtml" media-type="application/xhtml+xml"/>
                {extraManifest}
              </manifest>
              <spine>
                <itemref idref="ch1"/>
                <itemref idref="ch2"/>
                {extraSpine}
              </spine>
            </package>
            """)
        .Add("OEBPS/nav.xhtml", Xhtml("Contents", """
            <nav epub:type="toc" id="toc"><h1>Contents</h1>
              <ol>
                <li><a href="text/chapter%201.xhtml">Chapter One</a></li>
                <li><a href="text/chapter2.xhtml">Chapter Two</a>
                  <ol><li><a href="text/chapter2.xhtml#later">A Later Section</a></li></ol>
                </li>
              </ol>
            </nav>
            <nav epub:type="landmarks" hidden="hidden"><ol><li><a epub:type="bodymatter" href="text/chapter%201.xhtml">Start</a></li></ol></nav>
            """))
        .Add("OEBPS/css/book.css", "h1 { color: #1a5276; } p.note { font-style: italic; }")
        .Add("OEBPS/images/pixel.png", Pixel)
        .Add("OEBPS/text/chapter 1.xhtml", Xhtml("Chapter One", """
            <section id="c1" epub:type="chapter"><h1>Chapter One</h1>
            <p>The first chapter. <a href="chapter2.xhtml#later">Jump ahead</a>.</p>
            <p class="note">An empty anchor follows:<a id="empty"/> and the text goes on.</p>
            <img src="../images/pixel.png" alt="A red pixel"/>
            </section>
            """, """<link rel="stylesheet" type="text/css" href="../css/book.css"/>"""))
        .Add("OEBPS/text/chapter2.xhtml", Xhtml("Chapter Two", """
            <section epub:type="chapter"><h1>Chapter Two</h1>
            <p>The second chapter.</p>
            <h2 id="later">A Later Section</h2>
            <p>Back to <a href="chapter%201.xhtml">the first chapter</a> or <a href="https://example.com/">a site</a>.</p>
            </section>
            """));

    /// <summary>
    /// An EPUB 2 publication: an OPF 2.0 package with its NCX (named by the spine's <c>toc</c>), two chapters, one using an HTML named
    /// entity (so it is not well-formed XML without its DTD), and EPUB 2 <c>meta</c> elements.
    /// </summary>
    public static EpubBuilder Epub2() => new EpubBuilder()
        .Add("META-INF/container.xml", ContainerXml("content.opf"))
        .Add("content.opf", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="BookId">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
                <dc:title>An Older Book</dc:title>
                <dc:creator opf:role="aut">Cy Author</dc:creator>
                <dc:language>fr</dc:language>
                <dc:identifier id="BookId" opf:scheme="UUID">{Identifier}</dc:identifier>
                <dc:description>A book in the EPUB 2 format.</dc:description>
                <meta name="cover" content="cover-image"/>
              </metadata>
              <manifest>
                <item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/>
                <item id="one" href="one.html" media-type="application/xhtml+xml"/>
                <item id="two" href="two.html" media-type="application/xhtml+xml"/>
              </manifest>
              <spine toc="ncx">
                <itemref idref="one"/>
                <itemref idref="two"/>
              </spine>
            </package>
            """)
        .Add("toc.ncx", """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE ncx PUBLIC "-//NISO//DTD ncx 2005-1//EN" "http://www.daisy.org/z3986/2005/ncx-2005-1.dtd">
            <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
              <head><meta name="dtb:uid" content="urn:uuid:0c2f6a52"/></head>
              <docTitle><text>An Older Book</text></docTitle>
              <navMap>
                <navPoint id="p1" playOrder="1"><navLabel><text>Part One</text></navLabel><content src="one.html"/>
                  <navPoint id="p1a" playOrder="2"><navLabel><text>Details</text></navLabel><content src="one.html#details"/></navPoint>
                </navPoint>
                <navPoint id="p2" playOrder="3"><navLabel><text>Part Two</text></navLabel><content src="two.html"/></navPoint>
              </navMap>
            </ncx>
            """)
        .Add("one.html", """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd">
            <html xmlns="http://www.w3.org/1999/xhtml" xml:lang="fr">
            <head><title>Part One</title></head>
            <body><h1>Part One</h1><p>Caf&eacute;&nbsp;cr&egrave;me.</p><h2 id="details">Details</h2><p>More.</p></body>
            </html>
            """)
        .Add("two.html", Xhtml("Part Two", "<h1>Part Two</h1><p>The end.</p>", language: "fr"));

    /// <summary>Obfuscates <paramref name="font"/> with the key of <paramref name="identifier"/> (EPUB 3.3 §4.4.3 and §4.4.4).</summary>
    public static byte[] Obfuscate(ReadOnlySpan<byte> font, string identifier)
    {
        string compact = new([.. identifier.Where(static c => c is not (' ' or '\t' or '\r' or '\n'))]);
#pragma warning disable CA5350 // The format specifies SHA-1.
        byte[] key = SHA1.HashData(Encoding.UTF8.GetBytes(compact));
#pragma warning restore CA5350
        byte[] result = font.ToArray();
        for (int i = 0; i < Math.Min(result.Length, 1040); i++)
        {
            result[i] ^= key[i % key.Length];
        }

        return result;
    }

    /// <summary>The encryption file declaring <paramref name="path"/> obfuscated with <paramref name="algorithm"/>.</summary>
    public static string EncryptionXml(string path, string algorithm = "http://www.idpf.org/2008/embedding") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
          <enc:EncryptedData>
            <enc:EncryptionMethod Algorithm="{algorithm}"/>
            <enc:CipherData><enc:CipherReference URI="{path}"/></enc:CipherData>
          </enc:EncryptedData>
        </encryption>
        """;
}
