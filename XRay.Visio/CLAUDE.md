# XRay.Visio: Microsoft Visio drawings to SVG and PDF for .NET

Published as `X-Ray.Visio` (assembly and namespace `XRay.Visio`). Depends on X-Ray.Pdf only, for writing PDF, finding and measuring
fonts and decoding pictures.

**Provenance.** The readers of the XML formats and everything that draws are written from [MS-VSDX], ECMA-376 (OPC, DrawingML) and
the Visio 2003 XML reference.

## Layout

| Path | What |
|---|---|
| `src/XRay.Visio/` | the public model: `VisioDocument`, `VisioPage`, `VisioShape` and its records, options, `VisioFormatException` |
| `Internal/VsdxReader.cs`, `Package.cs`, `PropertyReader.cs` | the package formats |
| `Internal/VdxReader.cs` | the XML of Visio 2003 to 2010 |
| `Internal/Sheets.cs` | what every reader fills: `DrawingData` with sheets of cells, sections and rows, as in the ShapeSheet |
| `Internal/NodeBuilder.cs`, `ShapeNode.cs` | shapes with their masters: a cell is looked up in the shape, its master shape, the style sheets |
| `Internal/Theme.cs`, `ThemeValues.cs` | cells whose value is "Themed" |
| `Internal/Formula.cs` | the few functions that are evaluated when a value is missing or a master was resized |
| `Internal/SceneBuilder.cs`, `Geometry.cs`, `Arrows.cs`, `Patterns.cs`, `TextLayout.cs`, `Metafile.cs` | a page as a `Drawing`: paths, texts, pictures in points, y down |
| `Internal/SvgWriter.cs`, `PdfWriter.cs` | the two writers of a `Drawing`; neither knows of Visio |
| `Internal/FontSet.cs` | fonts by name with replacements per character; the same ones measure for both writers |
| `tools/XRay.Visio.Cli/` | `info`, `text`, `svg`, `pdf`, `png` |

## Commands

From the repository root:

```sh
dotnet build XRay.Visio/XRay.Visio.slnx -c Release          # must report 0 warnings
dotnet test --solution XRay.Visio/XRay.Visio.slnx -c Release
```

## Rules worth knowing

- **The stored value wins.** `V` is what Visio showed last. `F` is used when `V` is absent, for `F="Inh"`, for "Themed", and for cells a
  shape inherits from a master of another size.
- **A new reader fills `DrawingData`** and leaves inheritance to `ShapeNode`; a new drawing feature goes into the scene, so that SVG and PDF get it.
- **`ShapeNode.Is1D` and other questions the theme asks must use `Raw`,** not `Get`: `Get` asks the theme, and a file can make that endless.
- **Everything that recurses has a depth** (`ReadContext.MaxDepth`), everything a file can multiply has a count (`MaxShapes`,
  `MaxDrawItems`): masters may hold masters. `RobustnessTests` holds the cases.
- **Quick style colours 200 to 206 mean the same as 100 to 106**; found from the values Visio cached. A member of a group without its own scheme
  index takes the one of the group, then that of the page. `ThemeTests` compares every themed cell with the value Visio cached beside it.
- **FlipY turns text upside down, FlipX does not mirror it**, as Visio does.
- **Checking the look.** `KitchenSink` writes a page with most features to the directory in `XRAY_VISIO_DUMP`. Convert it and the corpus with the
  CLI, and with LibreOffice, and look at both. LibreOffice reads no gradients, few theme effects, no rounded corners and no text direction, so
  a difference is a question for the specification.
