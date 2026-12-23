namespace XRay.Pdf;

/// <summary>The document's trigger events, the keys of the catalog's additional-actions dictionary (<see cref="PdfDocument.SetAction"/>).</summary>
/// <remarks>ISO 32000-2 §12.6.3, Table 200 (PDF 1.4). Read back through <see cref="PdfDocumentAdditionalActions"/>.</remarks>
public enum PdfDocumentTrigger
{
    /// <summary>Before the document closes (<c>WC</c>).</summary>
    WillClose,

    /// <summary>Before the document is saved (<c>WS</c>).</summary>
    WillSave,

    /// <summary>After the document is saved (<c>DS</c>).</summary>
    DidSave,

    /// <summary>Before the document is printed (<c>WP</c>).</summary>
    WillPrint,

    /// <summary>After the document is printed (<c>DP</c>).</summary>
    DidPrint,
}

/// <summary>A page's trigger events, the keys of its additional-actions dictionary (<see cref="PdfPage.SetAction"/>).</summary>
/// <remarks>ISO 32000-2 §12.6.3, Table 198 (PDF 1.2). Read back through <see cref="PdfPageAdditionalActions"/>.</remarks>
public enum PdfPageTrigger
{
    /// <summary>When the page is opened (<c>O</c>).</summary>
    Open,

    /// <summary>When the page is closed (<c>C</c>).</summary>
    Close,
}

/// <summary>A form field's trigger events, the keys of its additional-actions dictionary (<see cref="Forms.PdfField.SetAction"/>).</summary>
/// <remarks>ISO 32000-2 §12.6.3, Table 199 (PDF 1.3). Read back through <see cref="PdfFieldAdditionalActions"/>.</remarks>
public enum PdfFieldTrigger
{
    /// <summary>When the user changes a character or a list selection (<c>K</c>).</summary>
    Keystroke,

    /// <summary>Before the field's value is formatted for display (<c>F</c>).</summary>
    Format,

    /// <summary>When the field's value changes, to validate it (<c>V</c>).</summary>
    Validate,

    /// <summary>To recalculate the field's value when another field changes (<c>C</c>), in the order of the form's <c>CO</c>.</summary>
    Calculate,
}

/// <summary>An annotation's trigger events, the keys of its additional-actions dictionary (<see cref="Annotations.PdfWidgetAnnotation.SetAction"/>).</summary>
/// <remarks>ISO 32000-2 §12.6.3, Table 197 (PDF 1.2; the page events PDF 1.5). Read back through <see cref="PdfAnnotationAdditionalActions"/>.</remarks>
public enum PdfAnnotationTrigger
{
    /// <summary>When the cursor enters the annotation's active area (<c>E</c>).</summary>
    CursorEnter,

    /// <summary>When the cursor exits the annotation's active area (<c>X</c>).</summary>
    CursorExit,

    /// <summary>When the mouse button is pressed inside the active area (<c>D</c>).</summary>
    MouseDown,

    /// <summary>When the mouse button is released inside the active area (<c>U</c>).</summary>
    MouseUp,

    /// <summary>When the annotation receives the input focus (<c>Fo</c>).</summary>
    Focus,

    /// <summary>When the annotation loses the input focus (<c>Bl</c>).</summary>
    Blur,

    /// <summary>When the page holding the annotation is opened (<c>PO</c>, PDF 1.5).</summary>
    PageOpen,

    /// <summary>When the page holding the annotation is closed (<c>PC</c>, PDF 1.5).</summary>
    PageClose,

    /// <summary>When the page holding the annotation becomes visible (<c>PV</c>, PDF 1.5).</summary>
    PageVisible,

    /// <summary>When the page holding the annotation is no longer visible (<c>PI</c>, PDF 1.5).</summary>
    PageInvisible,
}
