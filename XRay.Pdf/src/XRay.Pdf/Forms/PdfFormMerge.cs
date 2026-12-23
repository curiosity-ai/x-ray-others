using XRay.Pdf.Objects;

namespace XRay.Pdf.Forms;

/// <summary>
/// Mail merge with a fillable PDF form as the template: fills a fresh copy of the template per record, through the form
/// API, and returns the copies one by one or merged into one document.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.7 (interactive forms: field names §12.7.4.2, field values §12.7.5, appearances §12.7.4.3) and §12.5.5 (flattening).
/// A record maps fully qualified field names to values: a text field takes the text; a check box or radio button takes the export
/// value of the widget to turn on, or <c>Off</c>; a combo or list box takes an option's export value or displayed text (an editable
/// combo box takes any text) and rejects any other value. An empty value clears the field (the check box or radio button turns off),
/// and is ignored when no field has the name. Every set value gets its appearance; when the form's <c>NeedAppearances</c> is set, the
/// appearances of every other text and choice field are written too, so a flattened copy shows them.
/// </para>
/// <para>
/// The template is only read: each copy is a new document holding its pages, outline, named destinations, form fields, page
/// labels, optional content and structure (as <see cref="PdfDocument.AppendPages(PdfDocument)"/> copies them), with its title
/// and language, on the template's engine (so the same font resolvers draw the appearances). Diagnostics from reading the
/// template stay on the template. Reads of a document may run concurrently, so several threads may each fill from the same
/// template when nothing mutates it; giving each worker its own template instance avoids even the shared caches.
/// </para>
/// </remarks>
public static class PdfFormMerge
{
    private static readonly CosName Lang = new("Lang");

    /// <summary>Fills a fresh copy of <paramref name="template"/> per record and merges the copies, in record order, into one new document.</summary>
    /// <param name="template">The fillable form; it is only read.</param>
    /// <param name="records">The records, each mapping fully qualified field names to values; enumerated once.</param>
    /// <param name="options">Whether copies are flattened and fields renamed; the defaults when <see langword="null"/>.</param>
    /// <returns>The merged document, not yet saved; dispose it when done.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="records"/> is empty or holds a null record; or a record names a field the template does not have with a value
    /// that is not empty, names a field that takes no value (a signature field, a push button, a field with kids), or gives a field a
    /// value it does not take. The message names the key and the record's 0-based index.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A character of a value has no glyph in the field's font nor in any font the engine's font resolvers find; or a copy is
    /// flattened and the template has an XFA form.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.4.2 and §12.7.3. Each copy is filled as <see cref="PdfFormMerge"/> describes, flattened when
    /// <see cref="PdfFormMergeOptions.Flatten"/> is set, then appended to the result and released, so only one copy is held at a
    /// time. Fields that are not flattened are renamed <c>name#n</c> for record <c>n</c> when <see cref="PdfFormMergeOptions.RenameFields"/>
    /// is set: one form cannot hold two fields with the same fully qualified name and different values. The result is on the
    /// template's engine and carries its title and language.
    /// </para>
    /// <para>A failure disposes the partial result; the template is unchanged.</para>
    /// </remarks>
    public static PdfDocument Merge(PdfDocument template, IEnumerable<IReadOnlyDictionary<string, string>> records, PdfFormMergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(records);
        options ??= new PdfFormMergeOptions();

        PdfDocument merged = PdfDocument.CreateEmpty(template.Configuration);
        try
        {
            int index = 0;
            foreach (IReadOnlyDictionary<string, string> record in records)
            {
                AppendRecord(merged, template, record, index++, options);
            }

            if (index == 0)
            {
                throw new ArgumentException("There are no records to merge.", nameof(records));
            }

            CopyTitleAndLanguage(template, merged);
            return merged;
        }
        catch
        {
            merged.Dispose();
            throw;
        }
    }

    /// <summary>Fills a fresh copy of <paramref name="template"/> per record and yields each copy as the records are enumerated.</summary>
    /// <param name="template">The fillable form; it is only read.</param>
    /// <param name="records">The records, each mapping fully qualified field names to values.</param>
    /// <param name="options">Whether copies are flattened; the defaults when <see langword="null"/>. Fields are never renamed.</param>
    /// <returns>
    /// The filled copies, one per record, made lazily: each is made when the enumerator moves to it and is the caller's to save and
    /// dispose, so a run over many records holds one copy at a time.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// While enumerating: a record is null, names a field the template does not have with a value that is not empty, names a field
    /// that takes no value, or gives a field a value it does not take. The message names the key and the record's 0-based index.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// While enumerating: a character of a value has no glyph in any font found, or a copy is flattened and the template has an XFA form.
    /// </exception>
    /// <remarks>ISO 32000-2 §12.7.5 and §12.5.5. Each copy is filled as <see cref="PdfFormMerge"/> describes, and flattened when <see cref="PdfFormMergeOptions.Flatten"/> is set.</remarks>
    public static IEnumerable<PdfDocument> Fill(PdfDocument template, IEnumerable<IReadOnlyDictionary<string, string>> records, PdfFormMergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(records);
        return Iterate(template, records, (options ?? new PdfFormMergeOptions()).Flatten);

        static IEnumerable<PdfDocument> Iterate(PdfDocument template, IEnumerable<IReadOnlyDictionary<string, string>> records, bool flatten)
        {
            int index = 0;
            foreach (IReadOnlyDictionary<string, string> record in records)
            {
                yield return FillCopy(template, record, index++, flatten);
            }
        }
    }

    /// <summary>Fills a copy for one record, renames its fields when asked, appends it to <paramref name="merged"/> and releases it.</summary>
    private static void AppendRecord(PdfDocument merged, PdfDocument template, IReadOnlyDictionary<string, string> record, int index, PdfFormMergeOptions options)
    {
        using PdfDocument copy = FillCopy(template, record, index, options.Flatten);
        if (!options.Flatten && options.RenameFields && copy.AcroForm is { } form)
        {
            string suffix = "#" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (PdfField field in form.Fields.ToArray())
            {
                form.RenameField(field, field.PartialName + suffix);
            }
        }

        merged.AppendPages(copy);
    }

    /// <summary>Copies the template, fills the copy with <paramref name="record"/> and flattens it when asked; disposes the copy on failure.</summary>
    private static PdfDocument FillCopy(PdfDocument template, IReadOnlyDictionary<string, string>? record, int index, bool flatten)
    {
        if (record is null)
        {
            throw new ArgumentException($"Record {index} is null.");
        }

        PdfDocument copy = PdfDocument.CreateEmpty(template.Configuration);
        try
        {
            copy.AppendPages(template);
            CopyTitleAndLanguage(template, copy);
            FillForm(copy.AcroForm, record, index);
            if (flatten)
            {
                copy.Flatten();
            }

            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    private static void FillForm(PdfAcroForm? form, IReadOnlyDictionary<string, string> record, int index)
    {
        var filled = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        foreach ((string key, string? value) in record)
        {
            string text = value ?? string.Empty;
            PdfField? field = form?.FindField(key);
            if (field is null)
            {
                if (text.Length == 0)
                {
                    continue;
                }

                throw new ArgumentException($"Record {index}: the template has no field named '{key}'.");
            }

            try
            {
                if (Set(field, text))
                {
                    filled.Add(field.Dictionary);
                }
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"Record {index}, field '{key}': {exception.Message}", exception);
            }
            catch (InvalidOperationException exception) when (field is PdfRadioButtonField)
            {
                // Turning off a radio group whose NoToggleToOff flag is set (an empty value) is a value the field does not take.
                throw new ArgumentException($"Record {index}, field '{key}': {exception.Message}", exception);
            }
        }

        if (form is { NeedAppearances: true })
        {
            foreach (PdfTerminalField field in form.TerminalFields)
            {
                if (filled.Contains(field.Dictionary))
                {
                    continue;
                }

                switch (field)
                {
                    case PdfTextField textField:
                        textField.WriteAppearances();
                        break;
                    case PdfChoiceField choiceField:
                        choiceField.WriteAppearances();
                        break;
                }
            }
        }
    }

    /// <summary>Sets one field's value through its view; returns whether a value was set (false for an empty value on a field that takes none).</summary>
    private static bool Set(PdfField field, string text)
    {
        switch (field)
        {
            case PdfTextField textField:
                textField.SetValue(text.Length == 0 ? null : text);
                return true;
            case PdfToggleButtonField toggle:
                toggle.SetExportValue(text.Length == 0 || text == "Off" ? null : text);
                return true;
            case PdfChoiceField choice:
                choice.SetValue(text.Length == 0 ? null : text);
                return true;
            default:
                if (text.Length == 0)
                {
                    return false;
                }

                string kind = field switch
                {
                    PdfSignatureField => "a signature field, which a merge leaves untouched",
                    PdfPushButtonField => "a push button, which has no value",
                    PdfNonTerminalField => "a field with kids; name one of its terminal fields",
                    _ => "a field of an unknown type",
                };
                throw new ArgumentException($"The field is {kind} (ISO 32000-2 §12.7.5).");
        }
    }

    private static void CopyTitleAndLanguage(PdfDocument template, PdfDocument copy)
    {
        if (template.Properties.Title is { } title)
        {
            copy.Properties.Title = title;
        }

        if (template.Language is { } language)
        {
            copy.Catalog[Lang] = new CosString(TextStringEncoder.Encode(language));
        }
    }
}
