namespace XRay.Pdf;

/// <summary>A PDF/A conformance level a save can target (<see cref="PdfSaveOptions.PdfAConformance"/>).</summary>
/// <remarks>
/// ISO 19005 (PDF/A). The standard is not in the repository; the levels and their requirements are cited by the rule identifiers of
/// veraPDF's validation profiles (clause and test number, e.g. 6.2.11.4.1-1), the reference validator X-Ray.Pdf's output is checked
/// with in CI (issues 201 upstream, #202, #203, open decision 12).
/// </remarks>
public enum PdfAConformance
{
    /// <summary>No PDF/A conformance: the save neither checks nor claims any.</summary>
    None,

    /// <summary>
    /// PDF/A-2b (ISO 19005-2, level B, basic): reliable visual reproduction. PDF 1.7 at most, every font program embedded, an
    /// output intent, XMP metadata with the PDF/A identification, no encryption, no JavaScript or other forbidden actions, an
    /// appearance for every annotation.
    /// </summary>
    /// <remarks>ISO 19005-2 (veraPDF PDF/A-2B validation profile).</remarks>
    PdfA2b,

    /// <summary>
    /// PDF/A-2u (ISO 19005-2, level U, Unicode): PDF/A-2b, and every glyph shown maps to a Unicode value, through the font's
    /// <c>ToUnicode</c> CMap or the other means the standard allows (a standard encoding, glyph names from the Adobe Glyph List, a
    /// predefined CJK character collection), never to U+0000, U+FEFF or U+FFFE: the text can be searched and extracted.
    /// </summary>
    /// <remarks>ISO 19005-2, 6.2.11.7.2 (veraPDF PDF/A-2U validation profile, rules 6.2.11.7.2-1 and -2).</remarks>
    PdfA2u,

    /// <summary>
    /// PDF/A-3b (ISO 19005-3, level B): PDF/A-2b, except that a file of any kind may be embedded when it is an associated file: each
    /// embedded file's specification has an <c>AFRelationship</c>, is listed in an <c>AF</c> array, and its stream names a MIME type.
    /// </summary>
    /// <remarks>ISO 19005-3, 6.8 (veraPDF PDF/A-3B validation profile, rules 6.8-1 to 6.8-4).</remarks>
    PdfA3b,

    /// <summary>PDF/A-3u (ISO 19005-3, level U): PDF/A-3b, and every glyph shown maps to a Unicode value, as for <see cref="PdfA2u"/>.</summary>
    /// <remarks>ISO 19005-3, 6.2.11.7.2 and 6.8 (veraPDF PDF/A-3U validation profile).</remarks>
    PdfA3u,

    /// <summary>
    /// PDF/A-4 (ISO 19005-4:2020): based on PDF 2.0, so the file has a <c>%PDF-2.n</c> header and no 1.7 limit; the identification
    /// names the part and the revision year (<c>pdfaid:rev</c> 2020) and no conformance level; the trailer has no document information
    /// dictionary (a save moves its entries to the XMP packet), unless the catalog has <c>PieceInfo</c>, when it keeps only
    /// <c>ModDate</c>. Every font program embedded, an output intent, no encryption and no forbidden actions, as for PDF/A-2. An
    /// embedded file must itself be PDF/A-1, -2 or -4, which a save does not verify, so it reports any.
    /// </summary>
    /// <remarks>ISO 19005-4, 6.1.2, 6.1.3, 6.7.3 and 6.9 (veraPDF PDF/A-4 validation profile, rules 6.1.2-1, 6.1.3-4, 6.1.3-5, 6.7.3-2 to 6.7.3-5, 6.9-3).</remarks>
    PdfA4,

    /// <summary>
    /// PDF/A-4f (ISO 19005-4:2020, conformance F): PDF/A-4 with embedded files of any kind. The catalog's name dictionary has an
    /// <c>EmbeddedFiles</c> tree, and each embedded file's specification has <c>F</c> and <c>UF</c>, an <c>AFRelationship</c>, and a
    /// stream naming its MIME type; the identification states <c>pdfaid:conformance</c> F.
    /// </summary>
    /// <remarks>ISO 19005-4, 6.7.3 and 6.9 (veraPDF PDF/A-4F validation profile, rules 6.9-1, 6.9-2, 6.9-4 and 6.9-5).</remarks>
    PdfA4f,

    /// <summary>
    /// PDF/A-2a (ISO 19005-2, level A, accessible): PDF/A-2u, and tagged logical structure. The catalog has a structure tree and
    /// <c>MarkInfo</c> <c>Marked</c> true (a save sets <c>Marked</c> when the tree is there), every structure type is standard or
    /// role-mapped to one, no standard type is remapped and no mapping is circular, every <c>Lang</c> is a language identifier, and a
    /// glyph mapped to the Unicode Private Use Area has <c>ActualText</c>. A save also checks, beyond veraPDF's profile, that the
    /// content is tagged or an artifact, that the language is known, and that figures, formulas and forms have alternate text. Level
    /// A is not an accessibility claim: check PDF/UA (<see cref="PdfSaveOptions.PdfUAConformance"/>) for that.
    /// </summary>
    /// <remarks>
    /// ISO 19005-2, 6.2.11.7.3 and 6.7 (veraPDF PDF/A-2A validation profile, rules 6.2.11.7.3-1, 6.7.2.2-1, 6.7.3.3-1, 6.7.3.4-1 to
    /// 6.7.3.4-3 and 6.7.4-1); ISO 32000-2 §14.8, §14.9.2, §14.9.3.
    /// </remarks>
    PdfA2a = 7,

    /// <summary>PDF/A-3a (ISO 19005-3, level A): PDF/A-3u with the tagged logical structure of <see cref="PdfA2a"/>.</summary>
    /// <remarks>ISO 19005-3, 6.2.11.7.3, 6.7 and 6.8 (veraPDF PDF/A-3A validation profile).</remarks>
    PdfA3a = 8,

    /// <summary>
    /// PDF/A-4e (ISO 19005-4:2020, Annex B, engineering): PDF/A-4 that also allows 3D and RichMedia annotations, whose 3D streams are
    /// U3D or PRC, the SetOCGState and GoTo3DView actions, and embedded files of any kind (each with <c>F</c> and <c>UF</c>, an
    /// <c>AFRelationship</c> and a MIME type, as for PDF/A-4f, but without an <c>EmbeddedFiles</c> tree being required); the
    /// identification states <c>pdfaid:conformance</c> E. X-Ray.Pdf keeps 3D and RichMedia content as stored and does not render it.
    /// </summary>
    /// <remarks>
    /// ISO 19005-4, 6.1.6.1, 6.3.1, 6.6.1, 6.7.3, 6.9 and Annex B (veraPDF PDF/A-4E validation profile, rules 6.1.6.1-3, 6.3.1-1,
    /// 6.6.1-1, 6.7.3-3); ISO 32000-2 §13.6 and §13.7.
    /// </remarks>
    PdfA4e = 9,

    /// <summary>
    /// PDF/A-1b (ISO 19005-1:2005, level B, basic): reliable visual reproduction on the PDF 1.4 base, the strictest part. The file
    /// has a <c>%PDF-1.4</c> header and a classic cross-reference table (no cross-reference or object streams), every font program
    /// embedded (a subset with its <c>CIDSet</c> or <c>CharSet</c>), an output intent with an ICC version 2 profile, and XMP metadata
    /// that agrees with the document information dictionary, uncompressed. It forbids transparency (soft masks, constant alpha below
    /// 1, blend modes other than Normal, transparency groups), JPEG 2000, 16-bit images, LZW, optional content, embedded files,
    /// encryption and the actions PDF/A forbids. A save refuses what PDF/A-1 forbids rather than rewriting it: it does not flatten
    /// transparency.
    /// </summary>
    /// <remarks>
    /// ISO 19005-1 is not in the repository: the requirements are cited by the rule identifiers of veraPDF's PDF/A-1B validation
    /// profile (rules 6.1.4-3, 6.1.10-1, 6.1.11-1, 6.1.11-2, 6.1.13-1, 6.2.2-1, 6.2.4-4, 6.3.4-1, 6.3.5-2, 6.3.5-3, 6.4-1 to 6.4-6,
    /// 6.7.2-2, 6.7.3-1 to 6.7.3-8 and 6.7.11-1 to 6.7.11-3) and "PDF/A in a Nutshell"; ISO 19005-1 clause citations come with the
    /// purchase of the standard.
    /// </remarks>
    PdfA1b = 10,

    /// <summary>
    /// PDF/A-1a (ISO 19005-1:2005, level A, accessible): PDF/A-1b, and tagged logical structure. The catalog has a structure tree
    /// and <c>MarkInfo</c> <c>Marked</c> true, every non-standard structure type is role-mapped to a standard one without a circular
    /// mapping, every <c>Lang</c> is a language identifier, and every font maps its codes to Unicode (a <c>ToUnicode</c> CMap or a
    /// predefined encoding). The checks X-Ray.Pdf makes beyond veraPDF's profile for <see cref="PdfA2a"/> apply too.
    /// </summary>
    /// <remarks>
    /// ISO 19005-1 is not in the repository: the requirements are cited by the rule identifiers of veraPDF's PDF/A-1A validation
    /// profile (rules 6.3.8-1, 6.8.2.2-1, 6.8.3.3-1, 6.8.3.4-1, 6.8.3.4-2 and 6.8.4-1) and "PDF/A in a Nutshell"; ISO 19005-1
    /// clause citations come with the purchase of the standard. ISO 32000-2 §14.8, §14.9.2.
    /// </remarks>
    PdfA1a = 11,
}
