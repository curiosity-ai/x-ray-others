# XRay.Visio: Microsoft Visio drawings to SVG and PDF for .NET

Published as `X-Ray.Visio` (assembly and namespace `XRay.Visio`). Depends on X-Ray.Pdf only, for writing PDF, finding and measuring
fonts and decoding pictures.

**Provenance.** The readers of the XML formats and everything that draws are written from [MS-VSDX], ECMA-376 (OPC, DrawingML) and
the Visio 2003 XML reference. The binary format has no specification: `src/XRay.Visio/Vsd/` is a port of
libvisio 0.1.12 (`dev-www.libreoffice.org/src/libvisio/libvisio-0.1.12.tar.xz`, SHA-256
`f59fa2e3baf95475256fe84ea0aa1214f43940bae94424f4026b2d633933df01`) and stays under MPL-2.0: the licence is in the folder, every file has
the header, and nothing derived from libvisio goes into another folder. The licence expression is `MIT AND MPL-2.0`.

## Layout

| Path | What |
|---|---|
| `src/XRay.Visio/` | the public model: `VisioDocument`, `VisioPage`, `VisioShape` and its records, options, `VisioFormatException` |
| `Internal/VsdxReader.cs`, `Package.cs`, `PropertyReader.cs` | the package formats |
| `Internal/VdxReader.cs` | the XML of Visio 2003 to 2010 |
| `Vsd/` | the binary format, MPL-2.0: `VsdStream` (compression), `VsdReader` (streams and records), `VsdShapes`, `VsdText`, `VsdFields` |
| `Internal/CompoundFile.cs`, `PropertySets.cs`, `OlePreview.cs` | the container of the binary format ([MS-CFB]), its properties ([MS-OLEPS]), pictures of embedded objects |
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
- **Binary files become the same cells.** `VsdReader` writes [MS-VSDX] names, so inheritance and drawing are shared. Two things differ: a group
  lists all its members (`DrawingData.GroupsAreComplete`), and a geometry section replaces the one of the master (`Section.IsComplete`).
- **Binary fields** have the number and a picture; the text is made in `VsdFields`. LibreOffice ignores most pictures, so its text differs there. It
  also shows Visio 5 files as blank pages, so those are compared with the Visio 6 file of the same content.
- **The strongest check of the binary reader** is a drawing that Visio saved as `.vsd` and as `.vdx`: `BinaryTests` wants the same SVG from both. What
  libvisio does not know, such as the record 0xBE of a group, can be found from such pairs.
- **Checking the look.** `KitchenSink` writes a page with most features to the directory in `XRAY_VISIO_DUMP`. Convert it and the corpus with the
  CLI, and with LibreOffice, and look at both. LibreOffice reads no gradients, few theme effects, no rounded corners and no text direction, so
  a difference is a question for the specification.
