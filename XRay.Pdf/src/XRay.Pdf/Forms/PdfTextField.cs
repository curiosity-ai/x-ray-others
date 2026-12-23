using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Forms;

/// <summary>A text field: a box the user types text into.</summary>
/// <remarks>ISO 32000-2 §12.7.5.3, Tables 231 and 232; field type <c>Tx</c>. Its text is variable text (§12.7.4.3).</remarks>
public sealed class PdfTextField : PdfTerminalField
{
    internal PdfTextField(FieldInfo info, CosObject[] widgets)
        : base(info, PdfFieldKind.Text, widgets)
    {
    }

    /// <summary>Gets the field's text (<c>V</c>, inheritable): a text string, or a text stream (PDF 1.5); <see langword="null"/> when there is none.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.5.3. A name or number reads as its text with a <c>FieldValueTypeInvalid</c> diagnostic. A password field
    /// may hold a value although writers should never store one; it is returned as stored.
    /// </remarks>
    public string? Value => ReadTextValue(ValueObject, FormNames.V);

    /// <summary>Gets the text the field reverts to on a reset-form action (<c>DV</c>, inheritable), or <see langword="null"/>.</summary>
    /// <remarks>ISO 32000-2 §12.7.4.1, Table 226, and §12.7.5.3.</remarks>
    public string? DefaultValue => ReadTextValue(DefaultValueObject, FormNames.DV);

    /// <summary>Gets the maximum length of the field's text in characters (<c>MaxLen</c>, inheritable), or <see langword="null"/> when unlimited.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.3, Table 232.</remarks>
    public int? MaxLength => ReadInteger(FormNames.MaxLen, inheritable: true);

    /// <summary>Gets a value indicating whether the text may span several lines (<c>Ff</c> bit 13, Multiline).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.3, Table 231.</remarks>
    public bool IsMultiline => HasFlag(PdfFieldFlags.Multiline);

    /// <summary>Gets a value indicating whether the field is for a password, not echoed (<c>Ff</c> bit 14, Password).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.3, Table 231.</remarks>
    public bool IsPassword => HasFlag(PdfFieldFlags.Password);

    /// <summary>Gets a value indicating whether the text is the path of a file submitted as the value (<c>Ff</c> bit 21, FileSelect, PDF 1.4).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.3, Table 231.</remarks>
    public bool IsFileSelect => HasFlag(PdfFieldFlags.FileSelect);

    /// <summary>Gets a value indicating whether the text shall not be spell-checked (<c>Ff</c> bit 23, DoNotSpellCheck, PDF 1.4).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.3, Table 231.</remarks>
    public bool IsDoNotSpellCheck => HasFlag(PdfFieldFlags.DoNotSpellCheck);

    /// <summary>Gets a value indicating whether the field shall not scroll to fit more text (<c>Ff</c> bit 24, DoNotScroll, PDF 1.4).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.3, Table 231.</remarks>
    public bool IsDoNotScroll => HasFlag(PdfFieldFlags.DoNotScroll);

    /// <summary>Gets a value indicating whether the field is divided into <see cref="MaxLength"/> equally spaced combs (<c>Ff</c> bit 25, Comb, PDF 1.5).</summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.5.3, Table 231: may be set only with <c>MaxLen</c> and with Multiline, Password and FileSelect clear. The flag
    /// is returned as stored; when those conditions fail a <c>TextCombInvalid</c> diagnostic is recorded.
    /// </remarks>
    public bool IsComb
    {
        get
        {
            if (!HasFlag(PdfFieldFlags.Comb))
            {
                return false;
            }

            if (MaxLength is null || IsMultiline || IsPassword || IsFileSelect)
            {
                Report(FormDiagnostics.TextCombInvalid, "The Comb flag may be set only with a MaxLen entry and with the Multiline, Password and FileSelect flags clear (Table 231).");
            }

            return true;
        }
    }

    /// <summary>Gets a value indicating whether the value is rich text, held in <see cref="PdfField.RichValue"/> (<c>Ff</c> bit 26, RichText, PDF 1.5).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.3, Table 231.</remarks>
    public bool IsRichText => HasFlag(PdfFieldFlags.RichText);

    /// <summary>
    /// Sets the field's text (<c>V</c>) and regenerates the normal appearance of every widget to show it.
    /// </summary>
    /// <param name="value">The text; <see langword="null"/> removes the value. Line breaks are kept only by a multi-line field.</param>
    /// <exception cref="ArgumentException">The text is longer than <see cref="MaxLength"/> characters.</exception>
    /// <exception cref="InvalidOperationException">
    /// A character has no glyph in the default appearance font and no font program found by the engine's font resolvers has one
    /// either; nothing is changed.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.5.3 and §12.7.4.3. The value is stored as a text string in the field's own dictionary (§7.9.2.2), and the
    /// rich text value <c>RV</c> is removed: the text is plain. A password field stores no value (§12.7.5.3, Table 231: a processor
    /// shall never store it) and shows one asterisk per character. Read-only fields are filled too: the flag restricts the user, not
    /// the program.
    /// </para>
    /// <para>
    /// Appearances are built before anything changes, so a failure leaves the document as it was. Each widget gets a new
    /// appearance, as <see cref="WriteAppearances"/> describes, so a change to its <c>MK</c> or border is drawn too. When the
    /// form's <see cref="PdfAcroForm.UpdateExistingAppearances"/> is set, the appearance a widget already has is updated instead:
    /// the content from <c>/Tx BMC</c> to the matching <c>EMC</c> is replaced and the rest of the stream kept (§12.7.4.3).
    /// </para>
    /// <para>
    /// When the form also has an XFA resource (Annex K), only the AcroForm value changes and an <c>XfaDataNotUpdated</c> information
    /// diagnostic is recorded: the XFA datasets keep the old value.
    /// </para>
    /// </remarks>
    public void SetValue(string? value) => StoreValue(value, value);

    /// <summary>
    /// Sets the field's value to rich text: stores the rich text string (<c>RV</c>) and its flat text (<c>V</c>), sets the RichText
    /// flag, and regenerates the normal appearance of every widget to show the text in the styles it gives.
    /// </summary>
    /// <param name="richText">
    /// The rich text string: an XML document whose root is <c>body</c>, with <c>p</c>, <c>b</c>, <c>i</c> and <c>span</c> elements
    /// and CSS style attributes, such as <c>&lt;body xmlns="http://www.w3.org/1999/xhtml"&gt;&lt;p&gt;Hello &lt;b&gt;world&lt;/b&gt;&lt;/p&gt;&lt;/body&gt;</c>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The text is not a well-formed XML document with a <c>body</c> element, or its flat text is longer than <see cref="MaxLength"/>
    /// characters.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The field is a password field, which stores no value; or a character has no glyph in any font the appearance may use;
    /// nothing is changed.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.4.3, Table 228 (<c>RV</c>, PDF 1.5) and §12.7.5.3, Table 231 (the RichText flag); the string is stored as
    /// given. The syntax is the XFA specification's; what is read of it is what PDF Reference 1.7 §8.6.2 lists: the elements
    /// above and the style attributes <c>text-align</c>, <c>vertical-align</c>, <c>font-size</c>, <c>font-style</c>,
    /// <c>font-weight</c>, <c>font-family</c>, <c>font</c>, <c>color</c> and <c>text-decoration</c> (<c>font-stretch</c> is read
    /// but selects no face). Attributes the string does not give come from the field's default style string
    /// (<see cref="PdfField.DefaultStyle"/>), then from the default appearance.
    /// </para>
    /// <para>
    /// The flat text stored in <c>V</c> is the string's character data with a carriage return between paragraphs, which processors
    /// that do not read <c>RV</c> show. Appearances are generated as <see cref="WriteAppearances"/> describes, before anything
    /// changes. Records PDF 1.5. A mutation.
    /// </para>
    /// </remarks>
    public void SetRichValue(string richText)
    {
        ArgumentNullException.ThrowIfNull(richText);
        if (IsPassword)
        {
            throw new InvalidOperationException("A password field stores no value (ISO 32000-2 §12.7.5.3, Table 231), so it cannot hold rich text.");
        }

        RichTextString rich = RichTextString.Parse(richText, DefaultStyle, out string? error)
            ?? throw new ArgumentException($"The rich text string is not a well-formed XML document with a body element ({error}).", nameof(richText));
        string plain = rich.PlainText;
        CheckLength(plain, nameof(richText));
        TextFieldAppearance appearances = ShowsRichLayout ? TextFieldAppearance.BuildRich(this, rich, transient: false) : TextFieldAppearance.Build(this, plain);
        Dictionary[FormNames.V] = new CosString(TextStringEncoder.Encode(plain));
        Dictionary[FormNames.RV] = new CosString(TextStringEncoder.Encode(richText));
        Dictionary[FormNames.Ff] = new CosInteger(ReadFlags(Inherited(FormNames.Ff), report: false) | (uint)PdfFieldFlags.RichText);
        Document.RequireFeature(Writing.VersionedFeatures.FieldFlags15);
        Document.RequireFeature(Writing.VersionedFeatures.RichTextValue);
        appearances.Apply();
        Form.ReportXfaNotUpdated(FullyQualifiedName);
    }

    /// <summary>Gets the string the field's recognized format script shows for its value, or the raw <see cref="Value"/> without one.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.6.3, Table 199 (the format trigger <c>F</c>). The format script is recognized only when it is one call to
    /// <c>AFNumber_Format</c>, <c>AFPercent_Format</c>, <c>AFDate_FormatEx</c> or <c>AFSpecial_Format</c> with literal arguments,
    /// evaluated in C# with culture-invariant rules (<see cref="PdfAcroForm.Recalculate"/> lists them); any other script is not run
    /// and the raw value is returned. A date without a year takes the current year of the engine's clock. Nothing is written.
    /// </remarks>
    public string? FormattedValue
    {
        get
        {
            string? value = Value;
            if (PdfAcroForm.Recognize(AdditionalActions?.Format) is not { } format
                || format is NumberFormat { IsKeystroke: true } or SimpleCalculation)
            {
                return value;
            }

            return FormValueFormatter.Format(format, value, Document.TimeProvider.GetLocalNow().Year);
        }
    }

    /// <summary>Stores <paramref name="value"/> as <see cref="SetValue(string?)"/> does, with appearances that show <paramref name="display"/>.</summary>
    internal void StoreValue(string? value, string? display)
    {
        if (value is not null)
        {
            CheckLength(value, nameof(value));
        }

        // A rich text field's appearance is always regenerated whole when its value changes; another is updated on request (§12.7.4.3).
        TextFieldAppearance appearances = IsRichText || !Form.UpdateExistingAppearances ? TextFieldAppearance.Build(this, display) : TextFieldAppearance.BuildUpdate(this, display);
        if (value is null || IsPassword)
        {
            Dictionary.Remove(FormNames.V);
        }
        else
        {
            Dictionary[FormNames.V] = new CosString(TextStringEncoder.Encode(value));
        }

        Dictionary.Remove(FormNames.RV);
        appearances.Apply();
        Form.ReportXfaNotUpdated(FullyQualifiedName);
    }

    /// <summary>
    /// Regenerates the normal appearance of every widget from the field's current <see cref="Value"/>, as an interactive processor
    /// does for variable text.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A character has no glyph in the default appearance font and no font program found by the engine's font resolvers has one
    /// either; nothing is changed.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.4.3. Whatever appearance a widget has is replaced, not updated (<see cref="PdfAcroForm.UpdateExistingAppearances"/>): each
    /// widget gets a new form XObject as its normal appearance (<c>AP</c> <c>N</c>; other appearance
    /// states are dropped), whose bounding box is the widget rectangle's size, whose resources are copied from the default resources
    /// (<c>DR</c>) the font was found in, and whose content is the clause's: the <c>MK</c> background and border (in the border style),
    /// then <c>/Tx BMC q</c>, a clip to the inside of the border, <c>BT</c>, the default appearance (its <c>Tf</c> with the size
    /// computed when auto-sized, its colour, its other operators as written), a <c>Tm</c> per line whose translation positions the
    /// text, and <c>ET Q EMC</c>. The widget's <c>MK</c> rotation (<c>R</c>) rotates the appearance (§12.5.6.19, Table 192).
    /// </para>
    /// <para>
    /// The text follows the quadding (<see cref="PdfField.Quadding"/>) on one line, or wraps between words in a multi-line field; a
    /// comb field spaces at most <see cref="MaxLength"/> characters evenly, one per cell; a password field shows asterisks. An
    /// auto-sized font fits the field. Characters the default appearance font cannot encode are shown in a TrueType font found by the
    /// engine's font resolvers (configure <c>UseStandard14Fonts()</c> for Liberation Sans), embedded as a subset Type 0 font
    /// (§9.7, §9.9.2) with a <c>ToUnicode</c> CMap (§9.10.3): one subset per font program, shared by every field of the document
    /// that needs it and reduced to the glyphs used when the document is saved.
    /// </para>
    /// <para>
    /// A field with the RichText flag (<see cref="IsRichText"/>) whose rich text value (<see cref="PdfField.RichValue"/>) is a
    /// well-formed rich text string is laid out as rich text instead: paragraphs, bold and italic runs, and the fonts, sizes, colors,
    /// alignment, baseline shifts and decorations of its style attributes and of the default style string, as
    /// <see cref="SetRichValue"/> describes. The rich text is not used, and the plain value shown, when it cannot be read (a
    /// <c>RichTextInvalid</c> diagnostic), when its character data is not the field's value (PDF Reference 1.7 §8.6.2: the value was
    /// changed by a processor that does not keep <c>RV</c>), and in a password or comb field.
    /// </para>
    /// </remarks>
    public void WriteAppearances() => BuildAppearances().Apply();

    /// <summary>The appearances of the field's current value, rich text when the field has it: built, not yet placed on the widgets.</summary>
    private TextFieldAppearance BuildAppearances()
    {
        string? value = Value;
        if (IsRichText && ShowsRichLayout && RichValue is { } richValue)
        {
            RichTextString? rich = RichTextString.Parse(richValue, DefaultStyle, out string? error);
            if (rich is null)
            {
                Report(FormDiagnostics.RichTextInvalid, $"The field's rich text value (RV) cannot be read ({error}); its plain value is shown.");
            }
            else if (rich.Matches(value))
            {
                return TextFieldAppearance.BuildRich(this, rich, transient: false);
            }
        }

        return TextFieldAppearance.Build(this, value);
    }

    /// <summary>Gets a value indicating whether rich text can be laid out in the field: not in a password field, nor in combs.</summary>
    private bool ShowsRichLayout => !IsPassword && !(HasFlag(PdfFieldFlags.Comb) && !IsMultiline && !IsFileSelect && MaxLength is > 0);

    /// <summary>Refuses text longer than <c>MaxLen</c> characters.</summary>
    private void CheckLength(string value, string parameterName)
    {
        if (MaxLength is not (int maxLength and >= 0))
        {
            return;
        }

        int length = 0;
        foreach (System.Text.Rune _ in value.EnumerateRunes())
        {
            length++;
        }

        if (length > maxLength)
        {
            throw new ArgumentException($"The text has {length} characters; the field's MaxLen allows {maxLength} (ISO 32000-2 §12.7.5.3, Table 232).", parameterName);
        }
    }
}
