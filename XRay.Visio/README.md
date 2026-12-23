![X-Ray](https://raw.githubusercontent.com/curiosity-ai/x-ray-others/main/assets/logo.png)

# X-Ray.Visio

A .NET 11 library for Microsoft Visio drawings. It converts every page to SVG and PDF and reads the
text, shapes, shape data, links, comments and document properties. It is managed code only; its one
dependency is [X-Ray.Pdf](https://www.nuget.org/packages/X-Ray.Pdf), which writes the PDF files and finds and measures the fonts.

Part of the [X-Ray](https://github.com/curiosity-ai/x-ray) family of document libraries.

## Install

```sh
dotnet add package X-Ray.Visio
```

## Convert to PDF

```csharp
using XRay.Visio;

VisioDocument document = VisioDocument.Load(File.ReadAllBytes("plan.vsdx"));

using var output = File.Create("plan.pdf");
document.WritePdf(output);                            // every page at its own size, with bookmarks and links
```

`VisioPdfOptions` limits the number of pages (`MaxPages = 1` is enough for a thumbnail) and includes hidden pages.

## Convert to SVG

```csharp
foreach (VisioPage page in document.Pages)
{
    using var svg = File.Create($"plan-{page.Index + 1}.svg");
    page.WriteSvg(svg, new VisioSvgOptions { PageLink = p => $"plan-{p.Index + 1}.svg" });
}
```

## Read the content

```csharp
Console.WriteLine(document.Properties.Title);         // author, company, dates, custom properties too
Console.WriteLine(document.GetText());                // all pages; page.GetText() for one

foreach (VisioShape shape in document.Pages[0].AllShapes())
{
    Console.WriteLine($"{shape.MasterName ?? shape.Name}: {shape.Text}");
    foreach (VisioShapeData field in shape.Data)
    {
        Console.WriteLine($"  {field.Label} = {field.Value}");
    }
}

foreach (VisioConnection connection in document.Pages[0].Connections)
{
    Console.WriteLine($"{connection.BeginShapeId} -> {connection.EndShapeId}");
}
```

## Formats

| Files | Format |
|---|---|
| `.vsd`, `.vss`, `.vst` | binary, Visio 5 to 2010 |
| `.vsdx`, `.vsdm`, `.vstx`, `.vstm`, `.vssx`, `.vssm` | Visio 2013 and later |
| `.vdx`, `.vsx`, `.vtx` | XML of Visio 2003 to 2010 |

A stencil has no pages. Its shapes are in `VisioDocument.Masters`, and its PDF has one page for each.

What the binary files give is less than the others: text, shapes, pages, layers, connectors, pictures and document properties are read;
hyperlinks, comments, shape data and the names of shapes and layers are not.

## Features

- **Shapes**: masters and their members, line, fill and text styles, themes with their variants and quick styles, groups,
  rotation and flips, connectors, layers, background pages, drawing scale.
- **Geometry**: lines, arcs, elliptical arcs, ellipses, polylines, NURBS and B-splines, Bezier curves, infinite lines, rounded corners.
- **Lines and fills**: the built-in line patterns, 45 arrowheads in all sizes, fill patterns, gradients, transparency, soft shadows.
- **Text**: character and paragraph formats, bullets, tabs, sub- and superscript, right-to-left and East Asian text, rotated text
  blocks, fields with the value Visio stored. The PDF embeds the fonts it uses, and its text can be searched and copied.
- **Pictures**: PNG, JPEG, GIF, BMP and TIFF; EMF and WMF are drawn as vectors.
- **Untrusted input**: damaged parts are skipped and listed in `VisioDocument.Warnings`. Only `VisioFormatException` and
  `OperationCanceledException` leave the library. `VisioLoadOptions` limits the decompressed size, shapes, cells, drawn items and
  pixels. Nothing outside the file is read. The SVG has no scripts, and only `http`, `https` and `mailto` links are written.
- **Cancellation and streams**: loading and writing take a `CancellationToken` and a `Stream`.

## Limits

- Values are taken as Visio stored them. Formulas are not calculated again, apart from simple ones of a missing value.
- Fonts are looked up on the machine (or in `FontDirectories`). A font that is absent is replaced, with a warning, and lines can break
  elsewhere than in Visio. The SVG names its fonts and does not embed them; the width of each piece of text is fixed.
- Custom line patterns, fill patterns and arrowheads (those a stencil defines) are drawn as built-in ones.
- Bevels, reflections, glow, soft edges, sketch effects and 3-D rotation are not drawn. Embedded objects show their stored picture.
- Files protected with a password or rights management are not opened. Macros are reported (`HasMacros`) and never read.

## Licence

MIT. The reader of the binary files (`Vsd/`) is a port of [libvisio](https://wiki.documentfoundation.org/DLP/Libraries/libvisio) 0.1.12
and is under the Mozilla Public License 2.0; its text is in the package under `licenses/libvisio`, and its source is in
[the repository](https://github.com/curiosity-ai/x-ray-others/tree/main/XRay.Visio/src/XRay.Visio/Vsd).
