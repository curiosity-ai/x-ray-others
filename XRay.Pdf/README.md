# X-Ray.Pdf

Reads, draws, edits and writes PDF files from .NET, in C# throughout: no native code, nothing to install beside the package.
Part of the [X-Ray](https://github.com/curiosity-ai/x-ray) family.

## Install

```sh
dotnet add package X-Ray.Pdf
```

## Open a file

```csharp
using XRay.Pdf;
using XRay.Pdf.Fonts.Cmaps;
using XRay.Pdf.Fonts.Standard14;

var engine = new PdfEngine(new PdfOptions().UseStandard14Fonts().UsePredefinedCMaps());

using PdfDocument document = engine.Open("report.pdf");
string text = document.Pages[0].ExtractText().Text;
```

One engine serves the whole process. The two calls add the fonts and character maps that files refer to without carrying them.

## Draw a page

```csharp
using XRay.Pdf.Rendering;

using var rasterizer = new SoftwareRasterizer();
using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(150));
using var png = File.Create("page1.png");
bitmap.SavePng(png);
```

A picture drawn larger than its samples shows them as blocks unless the file asks otherwise. `rasterizer.InterpolateImages = true` blends
them, which text recognition reads better.

## Make a scan searchable

```csharp
using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Text;

using PdfDocument scan = engine.Create();
scan.Pages.RemoveAt(0); // a new file has one empty page
PdfPage page = scan.Pages.Add(new PdfRectangle(0, 0, 595, 842));

using (PdfCanvas canvas = page.CreateCanvas())
    canvas.DrawImage(scan.CreateImageFromJpeg(File.ReadAllBytes("scan.jpg")), 0, 0, 595, 842);

// Positions are pixels of the scan, from its top left.
var line = new OcrLine([new OcrWord("Invoice", new PdfRectangle(200, 200, 600, 260)), new OcrWord("17", new PdfRectangle(640, 200, 760, 260))]);
page.AddTextLayer(new OcrPage(2480, 3508, [line]));
scan.Save("searchable.pdf");
```

The hidden text is found in every script, Arabic, Hebrew and emoji included. A whole line may be given as one word.

## What else it does

- **Text**: glyphs with their positions, lines, paragraphs, headings, lists and tables; Markdown and HTML.
- **Pages**: split, merge, reorder, rotate, crop, stamp, impose.
- **Forms, annotations, attachments, outlines, layers, page labels**: read and write; fill and flatten forms; FDF and XFDF.
- **Security**: open and write encrypted files, with a password or a certificate; sign, and check signatures.
- **Redaction**, comparison of two files, optimization, linearized files, PDF/A and PDF/UA checks.
- **Damaged files** are repaired while reading. What was wrong is in `PdfDocument.Diagnostics`.

`PdfOptions` holds the limits for untrusted files, such as `WithMaxImagePixels` and `WithMaxDecodedLength`. Operations that take
long accept a `CancellationToken`.

## Memory

A scan is drawn a band of rows at a time, so a page costs about the size of its bitmap and of the decoded image, not several times
that. The content of a page is limited to 128 MB.

## Not done yet

- A comment that brings no picture of its own is not drawn, except after `PdfAnnotation.RegenerateAppearance()`. Form fields are, with
  `ContentOptions.WithTransientFieldAppearances(true)`.
- Hebrew and Arabic extract in the order they stand on the page, unless the file says otherwise, as the text layers above do.

## Origin

The engine comes from [Broadside](https://github.com/michaelstonis/Broadside) by Michael Stonis, under the MIT licence. It was
copied from commit **`9f29250795e47d8fba6daee564af2c7d9e118a9b`** (20 December 2026, just after `v1.1.0-rc.3`) and has been
changed since. The projects taken are `Broadside`, `Broadside.Rendering`, `Broadside.Fonts.Standard14` and
`Broadside.Fonts.Cmaps`, here in one assembly. The viewers, the HTML converter, the add-on packages and the dependency injection
extensions were left out.

To see what upstream did since then, compare from that commit:
<https://github.com/michaelstonis/Broadside/compare/9f29250795e47d8fba6daee564af2c7d9e118a9b...main>. `CLAUDE.md` in this
folder says how to take changes over.

## Licence

MIT (`LICENSE`), with parts and data under BSD-3-Clause, Apache-2.0, the SIL Open Font License 1.1, the Independent JPEG Group's
licence and Adobe's licence for its font metrics. The files in `licenses/` give the notice of each.
