# XRay.Publisher: Microsoft Publisher files to SVG and PDF for .NET

Published as `X-Ray.Publisher` (assembly and namespace `XRay.Publisher`). Depends on X-Ray.Pdf only.

**Provenance.** `UPSTREAM.md` has the commit and the files taken from OfficeIMO.Publisher (MIT). `src/XRay.Publisher/Mspub/` derives from libmspub
and stays under MPL-2.0: the licence is in the folder, every file has the header, and nothing derived from libmspub goes into
another folder. The licence expression is `MIT AND MPL-2.0`.

## Layout

| Path | What |
|---|---|
| `src/XRay.Publisher/` | the public model: `PublisherDocument`, `PublisherPage`, `PublisherPicture`, options, `PublisherFormatException` |
| `Internal/ContentsReader.cs` | the stream `Contents` of 2002 and later (pages, frames, tables), joined with text and shapes into a `Publication` |
| `Internal/QuillReader.cs` | the stream of the text: stories, character and paragraph formats, styles, fonts |
| `Internal/EscherReader.cs`, `ArtProperties.cs`, `ArtStyles.cs`, `Blips.cs` | the drawing layer ([MS-ODRAW]) and the pictures |
| `Mspub/LegacyReader.cs` | Publisher 97 to 2000, into the same `Publication` |
| `Mspub/ShapeTables.cs`, `ShapeGeometry.cs` | the preset shapes |
| `Internal/SceneBuilder.cs`, `TextFlow.cs`, `LineMetrics.cs`, `TextRules.cs`, `Hyphenation.cs`, `Metafile.cs` | a page as a `Drawing`: paths, texts, pictures in points, y down |
| `Internal/ReadingOrder.cs` | the order of the texts in `GetText` |
| `Internal/SvgWriter.cs`, `PdfWriter.cs`, `FontSet.cs` | the writers of a `Drawing`, and the fonts both measure with; the same design as in X-Ray.Visio |
| `tools/XRay.Publisher.Cli/` | `info`, `text`, `svg`, `pdf`, `png`, `pictures` |

## Commands

From the repository root:

```sh
dotnet build XRay.Publisher/XRay.Publisher.slnx -c Release          # must report 0 warnings
dotnet test --solution XRay.Publisher/XRay.Publisher.slnx -c Release
```

## What is known of the format

There is no specification. These were found from files, most of them by comparing with the PDF that Publisher made.

- **Pages.** The document lists its objects as `[masters .. total - special]`, both ends included; what follows are Publisher's own pages, such as the
  scratch page. LibreOffice shows some of those as pages.
- **A field of an unknown type** still has a known length: the upper five bits of the type byte decide it.
- **The character `#`** is a page number or the start of a hyperlink when its character format has field 0x12 of type 0x12: a low byte of 5 or 6.
  `Paragraph.PageNumber` stands for the first, so a scene of a master depends on the page.
- **Table cells**: rows in fields 1 and 2, columns in 3 and 4, insets in 0x0A to 0x0D; an absent inset is 0.
- **Lines.** The first baseline is the top plus the ascent of the font, extra spacing lies below the line, and a line must fit whole, extra
  spacing included, or it goes to the next column. `LineMetrics` has the values of common fonts as Windows gives them, so that a substitute font
  does not move the lines. Bottom and middle alignment move all columns of a frame by the room below the fullest.
- **Hyphenation** divides a word when more than 18 pt of the line would stay empty; stories and paragraphs can turn it off.
- **Publisher 97 to 2000**: the fourth byte of a record is the offset of the list of its members. A document lists its master, its pages, and then
  its own pages (3 in 98 and 2000, 1 in 97). A 97 font name has a suffix (` Cyr`, ` CE`) that gives the code page.

## Rules worth knowing

- **Read, never refuse.** Upstream refuses what it could not write again. Here a part that cannot be read is skipped with `ReadContext.Warn`.
- **A story is laid out once** for all its frames and cached per page number; what does not fit is not drawn, as in Publisher, but `GetText` has it.
- **Everything that recurses has a depth** (`ReadContext.MaxDepth`), everything a file can multiply has a count (`MaxShapes`, `MaxRecords`,
  `MaxDrawItems`). `RobustnessTests` runs on a stack of 256 KB. After a change to a reader, raise its rounds to a thousand once.
- **Checking the look.** `test_documents/pub/native` has publications beside the PDF of Publisher 16. `NativeTests` compares where the words
  stand; look at both pages too. The rest of upstream's fixtures (166 pairs) is worth a run after a change to `TextFlow`.
