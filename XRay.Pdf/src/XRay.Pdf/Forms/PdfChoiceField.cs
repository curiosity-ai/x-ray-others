using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Forms;

/// <summary>One option of a choice field: the value exported for it and the text displayed for it.</summary>
/// <remarks>ISO 32000-2 §12.7.5.4, Table 234 (<c>Opt</c>): a text string is both; a two-element array is <c>[export display]</c>.</remarks>
public sealed class PdfChoiceOption
{
    /// <summary>Initializes a new instance of the <see cref="PdfChoiceOption"/> class: an option whose export value and display text differ.</summary>
    /// <param name="exportValue">The value exported when the option is selected.</param>
    /// <param name="displayText">The text shown for the option.</param>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 234 (<c>Opt</c>): written as <c>[export display]</c>, or as one text string when both are equal.</remarks>
    public PdfChoiceOption(string exportValue, string displayText)
    {
        ArgumentNullException.ThrowIfNull(exportValue);
        ArgumentNullException.ThrowIfNull(displayText);
        ExportValue = exportValue;
        DisplayText = displayText;
    }

    /// <summary>Initializes a new instance of the <see cref="PdfChoiceOption"/> class: an option shown and exported as <paramref name="text"/>.</summary>
    /// <param name="text">The option's text and export value.</param>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 234 (<c>Opt</c>): a text string.</remarks>
    public PdfChoiceOption(string text)
        : this(text, text)
    {
    }

    /// <summary>Gets the value exported when the option is selected.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 234 (<c>Opt</c>): the first element of a two-element array, or the text string itself.</remarks>
    public string ExportValue { get; }

    /// <summary>Gets the text shown for the option.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 234 (<c>Opt</c>): the second element of a two-element array, or the text string itself.</remarks>
    public string DisplayText { get; }

    /// <inheritdoc/>
    public override string ToString() => ExportValue == DisplayText ? ExportValue : $"{ExportValue} ({DisplayText})";
}

/// <summary>A choice field: a list of text options, of which one or (for a multi-select list box) several are selected.</summary>
/// <remarks>
/// ISO 32000-2 §12.7.5.4, Tables 233 and 234; field type <c>Ch</c>. The Combo flag (bit 18) selects a <see cref="PdfComboBoxField"/>,
/// else a <see cref="PdfListBoxField"/>. Its text is variable text (§12.7.4.3).
/// </remarks>
public abstract class PdfChoiceField : PdfTerminalField
{
    private protected PdfChoiceField(FieldInfo info, PdfFieldKind kind, CosObject[] widgets)
        : base(info, kind, widgets)
    {
    }

    /// <summary>Gets the options presented to the user, in <c>Opt</c> order (never sorted); empty when there is no <c>Opt</c>.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.5.4, Table 234: <c>Opt</c> is not inheritable, but an ancestor's is used when the field has none, as viewers
    /// do, with a <c>ChoiceOptionsInherited</c> diagnostic. An element that is neither a text string nor a pair of them reads as an
    /// empty option, so indices stay aligned, with a <c>ChoiceOptionInvalid</c> diagnostic.
    /// </remarks>
    public IReadOnlyList<PdfChoiceOption> Options
    {
        get
        {
            CosObject? value = Own(FormNames.Opt);
            if (value is null && Inherited(FormNames.Opt) is { } inherited)
            {
                Report(FormDiagnostics.ChoiceOptionsInherited, "The choice field has no Opt entry, which is not inheritable (Table 234); its ancestor's is used.");
                value = inherited;
            }

            switch (value)
            {
                case null:
                    return [];
                case CosArray array:
                    var options = new PdfChoiceOption[array.Count];
                    for (int index = 0; index < array.Count; index++)
                    {
                        options[index] = ReadOption(Document.Resolve(array[index]), index);
                    }

                    return options;
                default:
                    return InvalidEntry<PdfChoiceOption[]>(FormNames.Opt, "an array") ?? [];
            }
        }
    }

    /// <summary>Gets the selected items as stored (<c>V</c>, inheritable): one text string, or an array of them; empty when nothing is selected.</summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.5.4. Writers store the export value, though the clause names the displayed text for an
    /// <c>[export display]</c> option; <see cref="SelectedIndices"/> matches either. An empty string, which some writers store for
    /// "nothing selected", is not an item.
    /// </remarks>

    public IReadOnlyList<string> Values => ReadValues(ValueObject, FormNames.V);

    /// <summary>Gets the items selected after a reset-form action (<c>DV</c>, inheritable); empty when there are none.</summary>
    /// <remarks>ISO 32000-2 §12.7.4.1, Table 226, and §12.7.5.4.</remarks>
    public IReadOnlyList<string> DefaultValues => ReadValues(DefaultValueObject, FormNames.DV);

    /// <summary>
    /// Gets the indices in <see cref="Options"/> of the selected items, ascending: each value matched against the options' export
    /// values, then their displayed text. <c>I</c> decides between options with the same text when it agrees with the value.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.5.4, Table 234: when <c>I</c> differs from <c>V</c>, "the V entry shall be used". A value no option has records
    /// <c>ChoiceValueNotInOptions</c>, except in an editable combo box, where any text is legal.
    /// </remarks>
    public IReadOnlyList<int> SelectedIndices
    {
        get
        {
            IReadOnlyList<PdfChoiceOption> options = Options;
            IReadOnlyList<string> values = Values;
            IReadOnlyList<int> stored = StoredIndices;
            if (stored.Count == values.Count && stored.Count > 0 && Matches(stored, options, values))
            {
                return stored;
            }

            var selected = new SortedSet<int>();
            foreach (string value in values)
            {
                int index = Find(options, value, selected, export: true);
                index = index >= 0 ? index : Find(options, value, selected, export: false);
                if (index >= 0)
                {
                    selected.Add(index);
                }
                else if (!AllowsFreeText)
                {
                    Report(FormDiagnostics.ChoiceValueNotInOptions, "A value of the choice field is none of its options.");
                }
            }

            return [.. selected];
        }
    }

    /// <summary>Gets the indices of the selected options as stored in <c>I</c> (PDF 1.4); empty when absent. Entries that are not ascending in-range integers are left out.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 234; not inheritable. A left-out entry records <c>ChoiceIndicesInvalid</c>.</remarks>
    public IReadOnlyList<int> StoredIndices
    {
        get
        {
            switch (Own(FormNames.I))
            {
                case null:
                    return [];
                case CosArray array:
                    int count = Options.Count;
                    var indices = new List<int>(array.Count);
                    bool invalid = false;
                    foreach (CosObject element in array)
                    {
                        if (Document.Resolve(element) is CosInteger { Value: >= 0 } integer && integer.Value < count && (indices.Count == 0 || integer.Value > indices[^1]))
                        {
                            indices.Add((int)integer.Value);
                        }
                        else
                        {
                            invalid = true;
                        }
                    }

                    if (invalid)
                    {
                        Report(FormDiagnostics.ChoiceIndicesInvalid, "The choice field's I array shall hold ascending indices into Opt; the entries that do not are ignored.");
                    }

                    return indices;
                default:
                    Report(FormDiagnostics.ChoiceIndicesInvalid, "The choice field's I entry shall be an array of integers; it is ignored.");
                    return [];
            }
        }
    }

    /// <summary>Gets the index in <see cref="Options"/> of the first option visible in a scrolling list (<c>TI</c>); default 0.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 234; not inheritable.</remarks>
    public int TopIndex => ReadInteger(FormNames.TI, inheritable: false) ?? 0;

    /// <summary>Gets a value indicating whether the writer is asked to sort the options (<c>Ff</c> bit 20, Sort); readers keep <c>Opt</c> order.</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 233.</remarks>
    public bool IsSort => HasFlag(PdfFieldFlags.Sort);

    /// <summary>Gets a value indicating whether several options may be selected at once (<c>Ff</c> bit 22, MultiSelect, PDF 1.4).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 233.</remarks>
    public bool IsMultiSelect => HasFlag(PdfFieldFlags.MultiSelect);

    /// <summary>Gets a value indicating whether a new selection is committed as soon as it is made (<c>Ff</c> bit 27, CommitOnSelChange, PDF 1.5).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 233.</remarks>
    public bool IsCommitOnSelectionChange => HasFlag(PdfFieldFlags.CommitOnSelChange);

    /// <summary>Gets a value indicating whether a value need not be one of the options.</summary>
    private protected virtual bool AllowsFreeText => false;

    /// <summary>
    /// Selects the option whose export value, else displayed text, is <paramref name="value"/> (the text itself in an editable combo
    /// box when no option has it), or nothing with <see langword="null"/>, and regenerates the widgets' appearances.
    /// </summary>
    /// <param name="value">An option's export value or displayed text; any text for an editable combo box; or <see langword="null"/>.</param>
    /// <exception cref="ArgumentException">No option has <paramref name="value"/> and the field is not an editable combo box.</exception>
    /// <exception cref="InvalidOperationException">
    /// A character has no glyph in the default appearance font and no font program found by the engine's font resolvers has one
    /// either; nothing is changed.
    /// </exception>
    /// <remarks>ISO 32000-2 §12.7.5.4 and Table 234, as <see cref="SetSelectedIndices"/> describes.</remarks>
    public void SetValue(string? value)
    {
        if (value is null)
        {
            Store([], text: null, topIndex: null);
            return;
        }

        IReadOnlyList<PdfChoiceOption> options = Options;
        int index = Find(options, value, [], export: true);
        index = index >= 0 ? index : Find(options, value, [], export: false);
        if (index >= 0)
        {
            Store([index], text: null, topIndex: null);
        }
        else if (AllowsFreeText)
        {
            Store([], value, topIndex: null);
        }
        else
        {
            throw new ArgumentException($"No option of the choice field {FullyQualifiedName} has the export value or text {value} (ISO 32000-2 §12.7.5.4, Table 234).", nameof(value));
        }
    }

    /// <summary>Selects the options at <paramref name="indices"/> in <see cref="Options"/> (none when empty) and regenerates the widgets' appearances.</summary>
    /// <param name="indices">Indices into <see cref="Options"/>, in any order; more than one only when <see cref="IsMultiSelect"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">An index is not an index into <see cref="Options"/>.</exception>
    /// <exception cref="ArgumentException">Several options are given and the field is not multi-select (Table 233).</exception>
    /// <exception cref="InvalidOperationException">
    /// A character has no glyph in the default appearance font and no font program found by the engine's font resolvers has one
    /// either; nothing is changed.
    /// </exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.5.4 and Table 234. The value (<c>V</c>) is stored in the field's own dictionary as the selected option's
    /// export value, an array of them when several are selected, and removed when none is. The indices (<c>I</c>, PDF 1.4) are
    /// stored, ascending, when the field is multi-select or a selected option shares its export value with another ("shall be
    /// used"), and removed otherwise. A list box whose first selected option is not visible scrolls to it (<c>TI</c>).
    /// </para>
    /// <para>
    /// Appearances are generated as <see cref="WriteAppearances"/> describes, before anything changes, so a failure leaves the
    /// document as it was. When the form also has an XFA resource (Annex K), only the AcroForm value changes and an
    /// <c>XfaDataNotUpdated</c> information diagnostic is recorded.
    /// </para>
    /// </remarks>
    public void SetSelectedIndices(IEnumerable<int> indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        int count = Options.Count;
        var selected = new SortedSet<int>();
        foreach (int index in indices)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index, nameof(indices));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, count, nameof(indices));
            selected.Add(index);
        }

        if (selected.Count > 1 && !IsMultiSelect)
        {
            throw new ArgumentException($"The choice field {FullyQualifiedName} is not multi-select: at most one option may be selected (ISO 32000-2 §12.7.5.4, Table 233).", nameof(indices));
        }

        Store([.. selected], text: null, topIndex: null);
    }

    /// <summary>Regenerates the normal appearance of every widget from the field's current selection, as an interactive processor does for variable text.</summary>
    /// <exception cref="InvalidOperationException">
    /// A character has no glyph in the default appearance font and no font program found by the engine's font resolvers has one
    /// either; nothing is changed.
    /// </exception>
    /// <remarks>
    /// ISO 32000-2 §12.7.4.3 and §12.7.5.4. Each widget gets a new form XObject as its normal appearance, built as for a text field
    /// (<see cref="PdfTextField.WriteAppearances"/>: <c>MK</c> background and border, default appearance font, size and colour,
    /// quadding): a combo box shows the selected option's displayed text (or an editable one's typed value) on one line; a list box
    /// shows its options one per line from the top index (<see cref="TopIndex"/>), an auto size being 12 points, with a highlight
    /// behind each selected option.
    /// </remarks>
    public void WriteAppearances()
    {
        IReadOnlyList<int> selected = SelectedIndices;
        string? text = selected.Count == 0 && AllowsFreeText && Values is [var typed, ..] ? typed : null;
        TextFieldAppearance.BuildChoice(this, selected, text, topIndex: null, scrollToSelection: false).Apply();
    }

    /// <summary>Stores the selection (or typed text) and the appearances that show it; <paramref name="topIndex"/> sets a list box's first visible option.</summary>
    private protected void Store(IReadOnlyList<int> selected, string? text, int? topIndex)
    {
        TextFieldAppearance appearances = TextFieldAppearance.BuildChoice(this, selected, text, topIndex, scrollToSelection: topIndex is null, transient: false, update: Form.UpdateExistingAppearances);
        IReadOnlyList<PdfChoiceOption> options = Options;
        if (topIndex is null)
        {
            if (text is not null)
            {
                Dictionary[FormNames.V] = new CosString(TextStringEncoder.Encode(text));
            }
            else if (selected.Count == 0)
            {
                Dictionary.Remove(FormNames.V);
            }
            else if (selected.Count == 1)
            {
                Dictionary[FormNames.V] = new CosString(TextStringEncoder.Encode(options[selected[0]].ExportValue));
            }
            else
            {
                Dictionary[FormNames.V] = new CosArray(selected.Select(index => (CosObject)new CosString(TextStringEncoder.Encode(options[index].ExportValue))));
            }

            bool shared = selected.Any(index => options.Where((option, other) => other != index && option.ExportValue == options[index].ExportValue).Any());
            if (selected.Count > 0 && (IsMultiSelect || shared))
            {
                Dictionary[FormNames.I] = new CosArray(selected.Select(index => (CosObject)new CosInteger(index)));
            }
            else
            {
                Dictionary.Remove(FormNames.I);
            }
        }

        if (this is PdfListBoxField)
        {
            if (appearances.TopIndex > 0)
            {
                Dictionary[FormNames.TI] = new CosInteger(appearances.TopIndex);
            }
            else
            {
                Dictionary.Remove(FormNames.TI);
            }
        }

        appearances.Apply();
        if (topIndex is null)
        {
            Form.ReportXfaNotUpdated(FullyQualifiedName);
        }
    }

    private static bool Matches(IReadOnlyList<int> indices, IReadOnlyList<PdfChoiceOption> options, IReadOnlyList<string> values)
    {
        var remaining = values.ToList();
        foreach (int index in indices)
        {
            PdfChoiceOption option = options[index];
            int at = remaining.IndexOf(option.ExportValue);
            at = at >= 0 ? at : remaining.IndexOf(option.DisplayText);
            if (at < 0)
            {
                return false;
            }

            remaining.RemoveAt(at);
        }

        return true;
    }

    private static int Find(IReadOnlyList<PdfChoiceOption> options, string value, SortedSet<int> taken, bool export)
    {
        for (int index = 0; index < options.Count; index++)
        {
            if (!taken.Contains(index) && string.Equals(export ? options[index].ExportValue : options[index].DisplayText, value, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private PdfChoiceOption ReadOption(CosObject element, int index)
    {
        switch (element)
        {
            case CosString text:
                string both = text.DecodeText();
                return new PdfChoiceOption(both, both);
            case CosArray { Count: 2 } pair when Document.Resolve(pair[0]) is CosString export && Document.Resolve(pair[1]) is CosString display:
                return new PdfChoiceOption(export.DecodeText(), display.DecodeText());
            default:
                Report(FormDiagnostics.ChoiceOptionInvalid, $"Element {index} of the choice field's Opt array is neither a text string nor a pair of them; it reads as an empty option.");
                return new PdfChoiceOption(string.Empty, string.Empty);
        }
    }

    private string[] ReadValues(CosObject? value, CosName key)
    {
        switch (value)
        {
            case null:
                return [];
            case CosArray array:
                var values = new List<string>(array.Count);
                foreach (CosObject element in array)
                {
                    if (Document.Resolve(element) is CosString text)
                    {
                        if (text.DecodeText() is { Length: > 0 } item)
                        {
                            values.Add(item);
                        }
                    }
                    else
                    {
                        ReportValueType(key, "a text string or an array of them; an element that is not a string is ignored");
                    }
                }

                return [.. values];
            default:
                return ReadTextValue(value, key) is { Length: > 0 } single ? [single] : [];
        }
    }
}

/// <summary>A combo box: a drop-down list, optionally with a text box for a value that is not one of the options.</summary>
/// <remarks>ISO 32000-2 §12.7.5.4, Table 233; Combo flag set.</remarks>
public sealed class PdfComboBoxField : PdfChoiceField
{
    internal PdfComboBoxField(FieldInfo info, CosObject[] widgets)
        : base(info, PdfFieldKind.ComboBox, widgets)
    {
    }

    /// <summary>Gets a value indicating whether the combo box includes an editable text box (<c>Ff</c> bit 19, Edit).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 233.</remarks>
    public bool IsEditable => HasFlag(PdfFieldFlags.Edit);

    /// <summary>Gets a value indicating whether text typed into the editable box shall not be spell-checked (<c>Ff</c> bit 23, DoNotSpellCheck, PDF 1.4).</summary>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 233: meaningful only with Combo and Edit set.</remarks>
    public bool IsDoNotSpellCheck => HasFlag(PdfFieldFlags.DoNotSpellCheck);

    /// <inheritdoc/>
    private protected override bool AllowsFreeText => IsEditable;
}

/// <summary>A scrollable list box.</summary>
/// <remarks>ISO 32000-2 §12.7.5.4, Table 233; Combo flag clear.</remarks>
public sealed class PdfListBoxField : PdfChoiceField
{
    internal PdfListBoxField(FieldInfo info, CosObject[] widgets)
        : base(info, PdfFieldKind.ListBox, widgets)
    {
    }

    /// <summary>Scrolls the list so that the option at <paramref name="topIndex"/> is the first one visible, and regenerates the widgets' appearances.</summary>
    /// <param name="topIndex">An index into <see cref="PdfChoiceField.Options"/>; 0 when there are none.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="topIndex"/> is not an index into the options.</exception>
    /// <exception cref="InvalidOperationException">
    /// A character has no glyph in the default appearance font and no font program found by the engine's font resolvers has one
    /// either; nothing is changed.
    /// </exception>
    /// <remarks>ISO 32000-2 §12.7.5.4, Table 234 (<c>TI</c>, stored only when not 0, its default). The selection is unchanged.</remarks>
    public void SetTopIndex(int topIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(topIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(topIndex, Math.Max(1, Options.Count));
        Store(SelectedIndices, text: null, topIndex);
    }
}
