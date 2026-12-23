# X-Ray.Pdf

Writes PDF files from .NET, without dependencies and without native code. Part of the
[X-Ray](https://github.com/curiosity-ai/x-ray) family.

It is made for one job above all: turning scanned pages into searchable PDFs. A page shows the scan, and the text a
recognizer read lies over it, unseen, where it can be searched, selected and copied.

## Install

```sh
dotnet add package X-Ray.Pdf
```

## A searchable scan

```csharp
using XRay.Pdf;

using var output = File.Create("scan.pdf");
using var pdf = new PdfDocumentWriter(output, new PdfWriterOptions { Title = "Scan" });

foreach (var scan in scans)
{
    PdfImage image = pdf.AddImage(scan.JpegOrPng);
    PdfPageWriter page = pdf.AddPage(image.PixelWidth, image.PixelHeight);
    page.DrawImage(image, new PdfBox(0, 0, page.Width, page.Height));

    foreach (var line in scan.Lines)
        page.AddHiddenText(line.Text, new PdfBox(line.X, line.Y, line.Width, line.Height));
}

pdf.Finish();
```

Coordinates are points from the top left corner of the page, Y growing downwards.

## Features

- **Hidden text in every script.** Chinese, Arabic, Hebrew, Hindi or emoji need no font: the layer has its own, which
  draws nothing and takes about 1 KB. Lines can be turned by any angle. Right-to-left lines are written in the order
  readers expect.
- **Images.** JPEG files are carried unchanged. PNG files of every kind: those without transparency or interlacing
  are carried unchanged too, the others are decoded. Or raw pixels: 1-bit, grayscale, RGB, RGBA, BGRA.
- **Visible text** in TrueType and OpenType fonts, embedded. TrueType fonts are reduced to the glyphs used.
- **Rectangles and lines**, filled or outlined, dashed, with opacity.
- **Streaming.** Images and pages go out as they are finished, so memory does not grow with the document, and the
  output does not have to be seekable.
- **Deterministic.** The same input gives the same bytes.
- **Cancellation** through a `CancellationToken`, last on every method that does real work.

Damaged images and fonts raise `PdfWriterException`. `PdfWriterOptions.MaxImagePixels` bounds what an image header can
ask for.

## Limits

- It writes files. It does not read, merge, change or draw them.
- Visible text is not shaped: letters are drawn one after the other, without ligatures, kerning or joining, so Arabic
  and the Indic scripts need text that is already shaped. Hidden text is not affected.
- OpenType fonts with PostScript outlines (CFF) are embedded whole.
- `AddHiddenText` spreads the characters of a line evenly over its box, because a recognizer rarely says where each
  one is. A selection can therefore be off by a letter or two inside a line.
- No encryption, forms, bookmarks, links, attachments, tags or PDF/A.
- Whether a font's licence allows embedding is not checked.

## License

MIT, and Apache-2.0 for the parts that derive from Apache FOP. See `LICENSE`, `LICENSE-Apache-2.0.txt` and `NOTICE`.
