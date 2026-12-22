# XRay.Email: MSG, EML and CFB for .NET

Published as `X-Ray.Email` (assembly and namespaces `XRay.Email`). Reads and writes Outlook `.msg`
files, Compound File Binary containers and EML/MIME messages, and converts between MSG and EML.
No package dependencies; the BCL only.

**Provenance.** Derived from an MIT-licensed open-source C# MSG/EML toolkit; see `LICENSE`, which
is kept verbatim and packed into the nupkg. Do not name that toolkit's vendor anywhere you write
(code, docs, metadata, commits); `LICENSE` is the only file that does. Since the port, many
parsing and writing bugs were fixed (listed below), so the original is no longer a behavioural
reference: the specifications are (MS-CFB, MS-OXMSG, MS-OXCMSG, MS-OXRTFCP, RFC 5322, 2045-2047,
2231, 6532).

## Documentation lives in curiosity-ai/documentation

The docs for X-Ray.Email are the `x-ray/email/` folder of
[curiosity-ai/documentation](https://github.com/curiosity-ai/documentation), not this repository.
A change to its public API, options, defaults, behavior, limits or licence is not finished until
that page is updated; open that PR there and link it from the code PR. The root `CLAUDE.md` has
the full rule.

## Layout

| Path | What |
|---|---|
| `src/XRay.Email/Cfb/` | `CfbReader`/`CfbWriter`, `CfbDocument`/`CfbStorage`/`CfbStream`, directory model (`XRay.Email.Cfb`) |
| `src/XRay.Email/Msg/` | `MapiMessage` (partials: `.Codec` property streams, `.Helpers` storages), `MsgReader`/`MsgWriter`/`MsgDocument`, `MapiAttachment`, `MapiRecipient`, `CompressedRtf` (`XRay.Email.Msg`) |
| `src/XRay.Email/Msg/Html/` | Internal: `HtmlTokenizer`, `HtmlBodyProcessor` (sanitise, lift the body out of a document, rewrite `cid:`), `HtmlText` (HTML to text, text to HTML), `RtfConverter` (RTF to HTML/text, MS-OXRTFEX de-encapsulation) |
| `src/XRay.Email/Msg/` (preview) | `MailHtmlWriter` + `MailHtmlOptions` (the HTML preview), `MapiMessage.Bodies.cs` (`GetBestTextBody`/`GetBestHtmlBody`), `MessageAttachment.cs` (`GetAttachmentsFlattened`, `AttachmentFlattenOptions`), `MapiMessage.Envelope.cs` (typed flags, times, property helpers), `SpillStream`, `PrefixedStream`, `MimeTypes` |
| `src/XRay.Email/Msg/Mime/` | Internal MIME stack: `MimeReader`, `HeaderParser`, `AddressParser`, `MultipartParser`, transfer encodings, `CharsetDecoder`, `MimeWriter`, `EmlMessageMapper` (MIME model <-> `MapiMessage`) |
| `tests/XRay.Email.Tests/` | xUnit v3. `CorpusTests` + `Corpus/email-manifest.json`, `RobustnessTests`, `MimeParsingTests`, `MsgFormatTests`, `PreviewHtmlTests`, `HtmlGoldenTests`, `RtfConverterTests`, `BodyFallbackTests`, `AttachmentAdapterTests`, `StreamApiTests`, `CancellationTests`, `EnvelopeTests`, plus the ported original tests |
| `tools/XRay.Email.CorpusGen/` | Writes the generated MSG fixtures (`test_documents/email/xray-email/msg/`) |
| `tools/corpus/make_eml_fixtures.py` | Writes the hand-crafted EML fixtures (`test_documents/email/xray-email/`) |
| `tools/corpus/build_manifest.py` | Rebuilds the expectation manifest from independent readers |
| `examples/` | `CreateMsgAndEml`, `MsgReaderDump` (CFB/MSG structure), `MsgSummary` |

## Commands

Run from the x-ray-others root so `global.json` (Microsoft.Testing.Platform) applies.

```sh
dotnet build XRay.Email/XRay.Email.slnx -c Release          # must report 0 warnings
dotnet test --solution XRay.Email/XRay.Email.slnx -c Release
XRAY_EMAIL_MUTATIONS=300 dotnet test --project XRay.Email/tests/XRay.Email.Tests -c Release -- --filter-class "*RobustnessTests"
dotnet pack XRay.Email/src/XRay.Email -c Release -o artifacts
```

## Preview, body fallbacks, attachment adapters

Written for Mosaik's file-extraction helper, which stores `Html` as a file's preview and the
attachments as temp files. Parity with any other library's output is **unverified**: the goldens
are our own output, reviewed by eye.

- **Body choice** (`MapiMessage.ResolveBody`, the one place): HTML body; else RTF (encapsulated
  HTML is de-encapsulated, `\fromtext` defers to the plain `Body`, other RTF is rendered); else
  plain text. `GetBestTextBody` prefers `Body`, then derives from HTML, then RTF.
- **Sanitiser** rebuilds the page from allow-lists (`HtmlAllowList`: elements, attributes, URL schemes) on a
  forgiving tokenizer (`HtmlTokenizer` never throws, treats a stray `<` as text, keeps
  `script`/`style` content as one raw token). Output is never copied source: text always has `<`
  encoded, attribute values are always escaped. Never add an element that changes how what follows
  is tokenized (svg, math, template, textarea, title, ...). Docs still tell callers to use a sandboxed
  frame. Add a case to `PreviewHtmlTests` for every bypass.
- **RTF engine** (`RtfConverter`): one walker, three modes (Html, Text, EncapsulatedHtml).
  `\'hh` bytes are flushed before every control word so `\htmlrtf` scoping is exact. Code pages
  come from `\ansicpg` and per-font `\fcharset`. Group depth is capped, `\bin` is skipped, pictures
  are PNG/JPEG only. Fuzz case: `Damaged_rtf_never_throws`.
- **Output is deterministic**: no clock, no machine zone (UTC unless `TimeZone` is set), invariant
  culture, LF line endings. MIME boundaries in EML output carry a random token, so compare EML
  structurally, never by bytes.
- **Goldens**: `tests/XRay.Email.Tests/Goldens/html/`, 15 fixtures (some under
  `test_documents/email/xray-email/html-preview/`, written by hand or by `XRay.Email.CorpusGen`).
  Regenerate with `XRAY_EMAIL_UPDATE_GOLDENS=1`, then read the diff. A golden that lists an
  embedded message includes its serialised size, so a change to the MSG writer shows up there.
- **Streams**: `CfbReader` reads from a seekable stream by sector (`FromFile` opens the file;
  non-seekable input is spooled to a `DeleteOnClose` temp file); `CfbWriter.Write` emits sector by
  sector; `MimeWriter` streams, encoding deferred attachment parts (`MimePart.Deferred`) as base64
  block by block and embedded messages in place (`MimeEmbeddedMessage`). MIME *reading* is
  array-based by design.
- **Cancellation** follows the family convention: token last, `ThrowIfCancellationRequested`
  at loop boundaries (CFB sector chains every 256 sectors, MIME parts and lines, writer sectors every
  64, base64 blocks, tokenizer every 4096 tokens, RTF every 4096 control tokens), never swallowed.
  `CancellationTests` covers pre-cancelled and mid-way cancellation.
- **Not supported**: S/MIME and TNEF (documented in the README); OLE storage attachments read as
  empty (`MessageAttachment.HasContent` is false).

## Test corpus

Fixtures live in `curiosity-ai/test_documents` under `email/` (upstream xberg files),
`email/msgreader/` and `email/mimekit/` (MIT third-party sets, each with `LICENSE` and
`README.md`), and `email/xray-email/` (ours; `html-preview/` there holds the preview fixtures, which have no oracle and so are not in the manifest). Tests find the corpus through `TestDocuments`:
`XRAY_TEST_DOCUMENTS`, else the first non-empty `test_documents` directory above the binaries.
No corpus: corpus tests skip. Corpus present but a file missing: they fail.

`Corpus/email-manifest.json` holds the expected fields of every fixture (subject, sender,
recipients, Message-ID, date, body and HTML length and prefix, attachments). It is generated, not
hand-written:

```sh
python3 -m venv /tmp/venv && /tmp/venv/bin/pip install extract_msg==0.56.1
cd /tmp && /tmp/venv/bin/python -I <x-ray-others>/XRay.Email/tools/corpus/build_manifest.py <test_documents> <x-ray-others>/XRay.Email/tests/XRay.Email.Tests/Corpus/email-manifest.json
```

EML expectations come from Python's `email` package and MSG ones from `extract_msg`, so decoding is
checked against a second implementation. Where the library is deliberately more lenient than the
oracle, `OVERRIDES` in the script records the expected value and the reason; review the reason
before changing one. `Manifest_covers_every_fixture_in_the_corpus` fails when a fixture is added
without rebuilding the manifest. Each fixture is also round-tripped MSG->MSG, EML->EML, EML->MSG
(strict reload) and MSG->EML.

## Rules

- Malformed MSG input raises `CfbException` or `MsgException`, or is read leniently with an entry
  in `ValidationIssues`; any other exception type, a hang or a stack overflow is a bug. EML
  parsing never throws. `RobustnessTests` guards both; add a regression case when you fix one.
- Recursion over file structure is bounded: `MimeReader.MaxDepth` for multipart and
  `message/rfc822` nesting, a depth limit and ancestor check in `MsgDocument.BuildStorage`, a
  visited set in `CfbReader.IterTree`.
- Body/attachment policy for EML: the first non-attachment `text/plain` leaf is `Body`, the first
  non-attachment `text/html` leaf is `HtmlBody`, `message/rfc822` becomes an embedded message,
  every other leaf is an attachment. A part is an attachment when its disposition says so or it
  has a file name. `build_manifest.py` mirrors this; change both together.
- Header values keep two forms: `MimeHeader.RawValue` (wire) and `Value` (encoded words decoded).
  Structured headers (addresses, Content-Type, Content-Disposition) are parsed from `RawValue`;
  the writer emits `RawValue`, so code that builds headers must put the encoded form there.
- Writing: attachments are base64 (text included, to keep bytes exact), embedded messages are
  `7bit`/`8bit` (RFC 2046 5.2.1), boundaries come from one `MimeBoundaryFactory` per top-level
  message, header lines fold at 78 characters.
- MSG writing follows MS-OXMSG: 32-byte header for the top-level property stream, 24-byte for
  embedded messages (older 32-byte embedded headers are still read), the three named-property
  streams always present, PtypString8 in the message code page (PR_MESSAGE_CODEPAGE, then
  PR_INTERNET_CPID, else Windows-1252).
- Zero build warnings. Public API changes are additive; keep the `XRay.Email.Cfb` and
  `XRay.Email.Msg` namespaces stable.
- Do not commit generated fixtures without regenerating the manifest and running the tests.

## Fixed since the port

Embedded-message header size (24 bytes) on read and write; missing named-property streams; MSG
trailing bytes and missing `__nameid` tolerated in lenient mode; binary PR_HTML decoded;
PtypString8 code page; setters no longer shadowed by a loaded PtypString8 value;
`FromMsgDocument(ToMsgDocument())` lost every property; multi-valued string/binary properties were
written empty; directory-name overrun, cycles and integer overflows in the CFB reader; FILETIME
overflow. MIME: adjacent encoded words, RFC 2231, address groups/comments/encoded commas, RFC 5322
dates, raw UTF-8 headers, BOM, folds without whitespace, boundary padding and missing close
boundary, one CRLF per boundary (the writer added a line to every part), headerless parts, QP
trailing whitespace, lenient base64, nested messages sharing boundaries, whole-header encoded
words that broke Content-Type, base64 `message/rfc822`, `Date` written as `+00:00` instead of `+0000`, unbounded nesting.
