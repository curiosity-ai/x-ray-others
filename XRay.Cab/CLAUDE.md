# XRay.Cab: Microsoft Cabinet files for .NET

Published as `X-Ray.Cab` (assembly and namespace `XRay.Cab`). Lists and unpacks cabinets. The BCL only.

**Provenance.** Reader ported from google/go-cabfile (Apache-2.0; `THIRD_PARTY_NOTICES.md` names the commit), which reads stored
and MSZIP folders. LZX is written from [MS-PATCH] and [MS-CAB]. libmspack is LGPL: run `cabextract` to compare, do not copy code.

| Path | What |
|---|---|
| `CabArchive.cs`, `CabEntry.cs` | the header, the list of files, opening a file |
| `Internal/FolderReader.cs` | blocks, checksums, MSZIP (each block primed with the one before it) |
| `Internal/LzxDecoder.cs` | LZX: one frame per block; a match may cross a frame's end |
| `Internal/CabEntryStream.cs` | one file; closing it hands its reader back, so the next file goes on from there |
| `tests/.../CabWriter.cs` | writes cabinets, LZX included, for the tests |

```sh
dotnet test --project XRay.Cab/tests/XRay.Cab.Tests -c Release
# To check the test packer against another reader: set XRAY_CAB_DUMP to a folder, run the tests, then cabextract -t *.cab
```

Numbers in the file are claims: nothing is allocated from them, and every offset is checked before seeking.
