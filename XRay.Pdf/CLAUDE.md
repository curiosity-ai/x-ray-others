# X-Ray.Pdf

A PDF engine: reads, draws, edits and writes. Copied from an MIT-licensed project and changed since; `README.md`, "Origin", names it
and **the commit it was copied at. Update that hash whenever upstream changes are taken over.**

| Folder | What |
|---|---|
| `src/XRay.Pdf/` | the engine: `Parsing`, `Objects`, `Filters`, `Fonts`, `Text`, `Layout`, `Writing`, ... |
| `src/XRay.Pdf/Rasterizer/` | drawing pages (`XRay.Pdf.Rendering`) |
| `src/XRay.Pdf/Fonts/Standard14/`, `Fonts/Cmaps/` | the fonts and character maps a file may refer to without carrying them |
| `tests/XRay.Pdf.Tests/`, `tests/XRay.Pdf.Rendering.Tests/` | the tests, and `TestSupport` for what they share |
| `licenses/` | notices of third-party parts, packed into the package |
| `tools/import-upstream.py` | upstream's files under our names |

## Taking over upstream changes

Our copy has changes of its own, so never copy over it. Run the import script on the commit in `README.md` and on the new one, and
apply the difference between the two outputs:

```sh
python3 tools/import-upstream.py <checkout at the old commit> /tmp/old
python3 tools/import-upstream.py <checkout at the new commit> /tmp/new
git diff --no-index /tmp/old /tmp/new > /tmp/upstream.patch   # then: git apply -3 -p3 --directory=XRay.Pdf ...
```

`corpus/` in the output belongs in `test_documents/pdf/engine`.

## Tests

```sh
dotnet test --project XRay.Pdf/tests/XRay.Pdf.Tests -c Release             # about 2 minutes
dotnet test --project XRay.Pdf/tests/XRay.Pdf.Rendering.Tests -c Release   # about 3 minutes
```

- Files come from `test_documents/pdf/engine`. `golden/` there holds the reviewed picture of every page.
- Text and picture snapshots are in the `Snapshots` folder beside each test (`TestSupport/Snapshots.cs`). A result that differs is
  written beside its file as `.received`. `XRAY_PDF_ACCEPT=1` writes the files instead: read the difference before committing it.
- Some checks need `qpdf`, `pdfsig` or OpenSSL and skip without them. Install qpdf (`apt-get install qpdf`): 2,500 tests use it.
  The linearization checks want qpdf 12.

## What differs from upstream

Keep these when taking changes over:

- **Memory.** `WorkingArrays` does not pool arrays above 2 MiB. Predictors run in place and a decoded buffer is handed over, not copied
  (`PooledBufferWriter`). Large upright images are converted by bands (`ImageBand`). A shape with more edges than pixels is summed per
  pixel (`ScanlineRasterizer.SpreadCells`). A page's content stops at 128 MiB (`ContentsJoin`). Pixels must stay the same: the tests
  compare each with the plain way.
- **Text layers.** Right-to-left words are written as they stand on the page, inside `ReversedChars` (`VisualText`); characters above
  U+FFFF have codes of their own; the glyph has a size, for PDFium.
- **Fonts.** A Chinese, Japanese or Korean font that is not installed is replaced by one that is (`EastAsianFonts`).
- **Passwords.** One given for a file that needs none does not keep it closed.
- **Tests** compare with files, without the Verify package.

## Rules

- **The bundled fonts are never changed, converted or subset as files**: their licence reserves the name.
- Upstream is credited in `README.md`, `LICENSE` and `licenses/`. Elsewhere the engine is X-Ray.Pdf.
- New readers of a file take hostile input: bounded recursion, bounded decoding, and a diagnostic instead of an exception.
