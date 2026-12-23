# Where the code comes from

## OfficeIMO.Publisher (MIT)

https://github.com/EvotecIT/OfficeIMO, commit `003227ce422dcc782885ea15f8569a3ec8399dc4`. Taken is what reads and draws; writing, editing,
creation and the probes were left out. The code was condensed and changed: it skips what is damaged where the original refuses the
file, and lines are placed by measurements of files that Publisher exported.

To see what changed there since: `git log 003227ce422d.. -- <the paths below>`.

| Here (`src/XRay.Publisher/Internal/`) | There |
|---|---|
| `Bytes.cs`, `Blocks.cs` | `Sources/OfficeIMO.Publisher/Internal/`: `PublisherBinaryData`, `PublisherBlockReader` |
| `ContentsReader.cs`, `Model.cs` | same folder: `PublisherContentsReader*`, `PublisherNativeReader`, `PublisherModelImporter*`, `PublisherDefaultTabInterval`, `PublisherDrawingSpace`, `PublisherStoryHyphenation`, `PublisherTextFrameCatalogReader`, `PublisherWrapRelationships` |
| `QuillReader.cs` | same folder: `PublisherQuillDirectory`, `PublisherQuillTextReader`, `PublisherQuillStyleReader*`, `PublisherQuillStyles`, `PublisherParagraphStyle` |
| `EscherReader.cs`, `ArtStyles.cs` | same folder: `PublisherEscherReader`, `PublisherNativeGeometry`, `PublisherNativeShapeMapper*` |
| `SceneBuilder.cs`, `TextFlow.cs` | same folder: `PublisherPageProjector*`, `PublisherHyphenationProjection` |
| `ArtProperties.cs`, `ArtStyles.cs`, `Blips.cs` | `Sources/OfficeIMO.Core/Binary/`: `OfficeArtProperty`, `OfficeArtPropertyTableReader`, `OfficeArtShapeStyle`, `OfficeArtShapeTransform`, `OfficeArtColorReference`, `OfficeArtCustomPathProjector`, `OfficeArtGeometryGuides`, `OfficeArtGeometryGuideContext`, `OfficeArtGuideTrigonometry`, `OfficeArtLinearGradientProjector`, `OfficeArtPictureProperties`, `OfficeArtPictureEffectProjector`, `OfficeArtBlipStoreEntryReader` |
| `Hyphenation.cs`, `Resources/en-us.patterns` | `Sources/OfficeIMO.Core/`: `OfficeRichTextHyphenation`, `OfficeTextHyphenationPatterns*`, `Typography/Hyphenation/en-us.patterns` (from tex-hyphen, commit `5684c0f51c0b81133db2efbe60a408b4155a3ff5`) |

The tests use publications of `Sources/OfficeIMO.Publisher.Tests/Fixtures`; they are in curiosity-ai/test_documents, `pub/`.

## libmspub (MPL-2.0)

https://git.libreoffice.org/libmspub, the development branch as of December 2026. `src/XRay.Publisher/Mspub/`: `LegacyReader.cs` from
`MSPUBParser2k`, `MSPUBParser97` and `MSPUBParser`; `ShapeTables.cs` and `ShapeGeometry.cs` from the tables of preset shapes and
`MSPUBCollector`. Beyond it, `LegacyReader` reads the tables of Publisher 2000, the list of the pages and the code pages of Publisher 97.

## Written for this family

`CompoundFile.cs`, `PropertySets.cs`, `Metafile.cs`, `ImageData.cs`, `FontSet.cs`, `SvgWriter.cs`, `PdfWriter.cs`, `Drawing.cs` are the pieces of X-Ray.Visio, reduced.
