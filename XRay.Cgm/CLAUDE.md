# XRay.Cgm: Computer Graphics Metafile to SVG for .NET

Published as `X-Ray.Cgm` (assembly and namespace `XRay.Cgm`). Reads CGM (ISO/IEC 8632, WebCGM 1.0 to 2.1),
writes SVG, extracts text and application structures. No package dependencies; the BCL only.

**Provenance.** Written from ISO/IEC 8632:1999 (parts 1, 3 and 4) and the WebCGM 2.1 profile. The starting
point for scope was IronmarkAuthoring/cgm2svg (MIT, Python); jdmac26/opencgm (Apache-2.0, C++) was
consulted for how viewers treat what the standard leaves open. No code was taken from either.
BhaaLseN/CgmInfo is GPL-3.0: do not copy from it.

## Layout

| Path | What |
|---|---|
| `src/XRay.Cgm/` | the public model: `CgmDocument`, `CgmPicture`, `CgmText`, `CgmStructure`, `CgmLink`, options, `CgmFormatException` |
| `Internal/BinaryEncoding.cs`, `ClearTextEncoding.cs` | one `ElementReader` and one `ParameterReader` per encoding; everything after them is shared |
| `Internal/Interpreter*.cs` | runs the elements against `GraphicsState` and builds the display list (`DisplayList.cs`) |
| `Internal/SvgWriter.cs`, `TextLayout.cs` | display list to SVG |
| `Internal/Raster.cs` | PNG writer, T.4 / T.6 decoder |
| `Internal/FontInfo.cs`, `CharacterSets.cs` | font substitutes with their metrics, character sets |
| `tools/XRay.Cgm.Cli/` | converts a file or folder, prints text and structures |
| `dataset/` | an unmodified subset of the OASIS WebCGM 2.1 Test Suite; read `dataset/README.md` before touching it |

## Commands

From the repository root:

```sh
dotnet build XRay.Cgm/XRay.Cgm.slnx -c Release          # must report 0 warnings
dotnet test --solution XRay.Cgm/XRay.Cgm.slnx -c Release
```

## Rules worth knowing

- **A bad element is a warning, not an error.** Its parameters throw `ParameterException`, the interpreter
  records it and goes on.
- **Transforms are applied to the numbers**, never written as `transform` on shapes: y points up in most
  metafiles, and stroke widths and text must not be mirrored. Copies of segments are flattened, and
  `MaxItems` bounds what they can multiply to, on writing too.
- **Defaults of absolute lengths follow the default VDC extent** (32767 or 1.0), not the picture's own.
- **Colour index 0 is the background only until the picture body begins**; the later of it and
  BACKGROUND COLOUR wins.
- **Character height is the height of a capital**, so the font size is the height divided by the
  font's cap height.
- **In clear text, parentheses in a cell array delimit rows**, not colours.
- A PNG tile has its IHDR chunk in the data record (SDR type 20) and no signature.
- **Checking the look.** Convert the whole suite with the CLI and compare it with the suite's PNGs side
  by side in a browser. Expect differences where the PNG was cropped, zoomed or taken after a script ran.
