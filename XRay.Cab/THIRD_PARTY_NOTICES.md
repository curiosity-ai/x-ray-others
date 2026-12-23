# Third-party notices

## go-cabfile

`CabArchive` and `FolderReader` started as a port of [google/go-cabfile](https://github.com/google/go-cabfile)
at commit `f9ac3a87fd26ecbc7dcf0152b1721261d9f38966`, licensed under the Apache License, Version 2.0
([`LICENSE-go-cabfile`](LICENSE-go-cabfile)), Copyright Google LLC. Changed since: files are read as streams instead of
unpacking a whole folder into memory, checksums are verified, LZX is supported, limits and damaged files are handled.

The LZX decoder is not from go-cabfile. It is written from Microsoft's published descriptions, [MS-CAB] and [MS-PATCH].
