# X-Ray.Cab

Reads Microsoft Cabinet files (`.cab`, and the `.onepkg` notebooks of OneNote) in pure C#: lists the files and unpacks them
as streams. No dependencies. Part of the [X-Ray](https://github.com/curiosity-ai/x-ray) family.

```sh
dotnet add package X-Ray.Cab
```

```csharp
using XRay.Cab;

using CabArchive cab = CabArchive.Open("notebook.onepkg");

foreach (CabEntry entry in cab.Entries)
{
    using Stream file = entry.Open(cancellationToken);
    Console.WriteLine($"{entry.Name}  {entry.Length}  {entry.LastWriteTime}");
}
```

- `CabArchive.Open` takes a path, a byte array, or a stream that can seek. `CabArchive.IsCab` checks the signature.
- `CabEntry.Name` comes from the file and may hold `..` or a drive: check it before writing to that path.
- A folder of a cabinet is one compressed stream. Read the files in the order of `Entries`, disposing each before opening the
  next, and the cabinet is unpacked once. In another order the folder is unpacked again from its start.
- `CabFormatException` is thrown for data that is not a cabinet or is damaged, also while a file is read. Checksums are verified.
- `Length` is what the cabinet states. Limit what you accept: a few kilobytes can unpack to gigabytes.

| | |
|---|---|
| Stored, MSZIP, LZX | read |
| Quantum | listed, not opened |
| Files spread over several cabinets | listed (`IsSpanned`), not opened |
| Self-extracting programs | not detected; open a stream at the position of the cabinet inside |

## Licence

MIT AND Apache-2.0. The reader started as a port of [google/go-cabfile](https://github.com/google/go-cabfile) at commit
`f9ac3a87fd26ecbc7dcf0152b1721261d9f38966`; see `THIRD_PARTY_NOTICES.md`.
