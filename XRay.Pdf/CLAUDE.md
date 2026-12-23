# X-Ray.Pdf

Writes PDF. Made for searchable scans; its first user turns images, multi-page TIFFs and recognized text into previews.

| File | What |
|---|---|
| `PdfDocumentWriter.cs` | the document: images, fonts, pages, the end of the file |
| `PdfPageWriter.cs` | a page's content, in coordinates from the top left |
| `Internal/HiddenFont.cs` | the font of hidden text |
| `Internal/TextRuns.cs` | splits a line into left-to-right and right-to-left runs |
| `Internal/PngImage.cs`, `JpegHeader.cs` | reading images |
| `Internal/SfntFont.cs`, `TrueTypeSubsetter.cs`, `PdfOutput.cs` | derive from FOP.Sharp (Apache-2.0): keep the head of each file and `NOTICE` |

## What the hidden text rests on

Each of these was found by reading the output with other programs. Check with all of them before changing it: Poppler,
MuPDF, PDFium, Ghostscript, pdf.js and X-Ray.Content.

- **Every code maps to glyph 1, never 0.** MuPDF 1.23 leaves hidden text in the missing-character glyph out of its output.
- **Glyph 1 has a size but no area.** PDFium drops an empty glyph from text turned by exactly 90 degrees. With no area,
  nothing shows even in a viewer that ignores that text is hidden.
- **Right-to-left runs are written in visual order.** Mirrored text in logical order, the other way to do it, comes back
  reversed from pdf.js and MuPDF. X-Ray.Content returns such
  a line reversed, because it takes the order of invisible text as it stands (`DefaultApplyRtlVerdict`).
- **Codes are given to characters as they come**, so characters above U+FFFF work like any other. After 65,534 of them
  the next line starts another font.

## Rules

- No dependencies. PdfPig is there for the tests only, as a reader that shares no code with this one.
- Nothing is held until the end but the fonts and the page numbers. Keep it so.
- Every reader of a file takes hostile input: `Damaged_images_…` and `Damaged_fonts_…` mutate files, and only
  `PdfWriterException` may come out.

```sh
dotnet test --project XRay.Pdf/tests/XRay.Pdf.Tests -c Release
dotnet run --project XRay.Pdf/tools/XRay.Pdf.Cli -- out.pdf page1.png page2.jpg   # page1.png.txt holds hidden lines
```
