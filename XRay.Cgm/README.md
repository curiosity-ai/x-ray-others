![X-Ray](https://raw.githubusercontent.com/curiosity-ai/x-ray-others/main/assets/logo.png)

# X-Ray.Cgm

A .NET 11 library for Computer Graphics Metafiles (`.cgm`, ISO/IEC 8632), the vector format of
technical illustrations in S1000D, ATA iSpec 2200 and WebCGM publications. It converts every picture to
SVG and reads the text, layers and hotspots. It has no dependencies outside the .NET base class library.

Part of the [X-Ray](https://github.com/curiosity-ai/x-ray) family of document libraries.

## Install

```sh
dotnet add package X-Ray.Cgm
```

## Convert to SVG

```csharp
using XRay.Cgm;

CgmDocument document = CgmDocument.Load(File.ReadAllBytes("pump.cgm"));

foreach (CgmPicture picture in document.Pictures)
{
    using var output = File.Create($"pump-{picture.Index + 1}.svg");
    picture.WriteSvg(output);
}
```

## Read the content

```csharp
CgmPicture picture = document.Pictures[0];

Console.WriteLine(picture.GetText());                 // the text of the drawing, line by line

foreach (CgmText text in picture.Texts)
{
    Console.WriteLine($"{text.Value} at {text.X}, {text.Y} ({text.Font})");
}

foreach (CgmStructure structure in picture.AllStructures())   // layers, graphical objects, paragraphs
{
    Console.WriteLine($"{structure.Type} {structure.Id}: {structure.Name ?? structure.ScreenTip}");
    foreach (CgmLink link in structure.Links)
    {
        Console.WriteLine($"  links to {link.Uri}");
    }
}
```

## Features

- **Encodings**: binary (part 3) and clear text (part 4), and either of them gzipped. The character
  encoding (part 2) is recognised and refused with a `CgmFormatException`.
- **Versions 1 to 4**: lines, markers, polygons and polygon sets, cell arrays, circles, ellipses and
  arcs, hyperbolic and parabolic arcs, Bezier curves, NUBS and NURBS, closed figures, compound lines,
  clip rectangles and protection regions, segments, tile arrays, application structures.
- **Attributes**: indexed and direct colour in RGB, CMYK, CIELAB and CIELUV,
  bundles, line and edge types with user-defined ones, caps, joins and mitre limits, hatches, patterns,
  interpolated interiors, transparency.
- **Text**: restricted and appended text, alignment, the four text paths and text along a path,
  character spacing, expansion and orientation, Symbol and Dingbats fonts, ISO 8859 character sets, UTF-8 and UTF-16.
- **Raster tiles**: uncompressed, run-length, T.4 and T.6 fax, JPEG and PNG.
- **SVG output**: plain SVG 1.1 without scripts or external references. Structures become groups with
  their identifiers; links are left out unless `CgmSvgOptions.IncludeLinks` is set, and then only for
  `http`, `https`, `mailto` and relative addresses.
- **Untrusted input**: damaged elements are skipped and listed in `CgmDocument.Warnings`. Only
  `CgmFormatException` and `OperationCanceledException` leave the library. `CgmLoadOptions` limits
  the decompressed size, the number of items and the size of images.
- **Cancellation and streams**: loading and writing take a `CancellationToken` and a `Stream`.

## Limits

- Fonts are not embedded. The SVG names the metafile's font with common substitutes, so glyph shapes
  and the width of unrestricted text depend on the viewer.
- Symbols from external symbol libraries are not drawn, nor are generalized drawing primitives, which
  are private to the software that wrote them.
- WebCGM's companion XML files (`.xcf`) and scripts are not read.
- A picture is its full VDC extent, as the standard has it. Some old clip art fills only a corner of it.

## Command line

`tools/XRay.Cgm.Cli` converts a file or a folder:

```sh
dotnet run --project XRay.Cgm/tools/XRay.Cgm.Cli -c Release -- drawings/ svg/
```

## Licence

MIT.
