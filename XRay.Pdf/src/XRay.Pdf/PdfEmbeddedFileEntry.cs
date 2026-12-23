using System.Globalization;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <summary>One entry of the document's <c>EmbeddedFiles</c> name tree: a name and the file specification it maps to.</summary>
/// <remarks>
/// ISO 32000-2 §7.7.4, Table 32 (<c>EmbeddedFiles</c>, PDF 1.4), and §7.11.4.1. In a portable collection with folders, a key of the
/// form <c>&lt;id&gt;name</c> places the file in the folder with that ID; any other key places it in the root folder (§12.3.5).
/// </remarks>
public sealed class PdfEmbeddedFileEntry
{
    internal PdfEmbeddedFileEntry(CosString key, PdfFileSpecification file)
    {
        Key = key;
        File = file;
    }

    /// <summary>Gets the name tree key, as stored.</summary>
    /// <remarks>ISO 32000-2 §7.9.6.</remarks>
    public CosString Key { get; private set; }

    /// <summary>Gets the name tree key, decoded as text.</summary>
    public string Name => Key.DecodeText();

    /// <summary>Gets the file specification the name maps to.</summary>
    /// <remarks>ISO 32000-2 §7.11.3.</remarks>
    public PdfFileSpecification File { get; }

    /// <summary>Gets the collection folder ID the key's <c>&lt;id&gt;</c> prefix names, or <see langword="null"/> without a prefix.</summary>
    /// <remarks>ISO 32000-2 §12.3.5 (PDF 2.0), "Folders".</remarks>
    public int? FolderId => SplitFolder(Name, out _);

    /// <summary>Gets the key without its <c>&lt;id&gt;</c> folder prefix.</summary>
    /// <remarks>ISO 32000-2 §12.3.5 (PDF 2.0), "Folders".</remarks>
    public string FileName
    {
        get
        {
            SplitFolder(Name, out string name);
            return name;
        }
    }

    /// <summary>Sets the file's value for the text field <paramref name="fieldKey"/> of the collection schema, without a prefix.</summary>
    /// <param name="fieldKey">The field's key.</param>
    /// <param name="text">The value.</param>
    /// <remarks>ISO 32000-2 §7.11.6, Table 46. As <see cref="SetCollectionValue(string, string, string?)"/> with no prefix.</remarks>
    public void SetCollectionValue(string fieldKey, string text) => SetCollectionValue(fieldKey, text, null);

    /// <summary>Sets the file's value for the text field <paramref name="fieldKey"/> of the collection schema.</summary>
    /// <param name="fieldKey">The key of a schema field of type <see cref="PdfCollectionFieldType.Text"/>.</param>
    /// <param name="text">The value.</param>
    /// <param name="prefix">A prefix shown before the value and ignored when sorting (<c>P</c>), or <see langword="null"/>.</param>
    /// <exception cref="ArgumentException">The schema has no field <paramref name="fieldKey"/>, or the field is not a text field.</exception>
    /// <exception cref="InvalidOperationException">The document has no collection, or the file specification is a string.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.11.6, Tables 46 and 47: the value, a text string, goes under <paramref name="fieldKey"/> in the file
    /// specification's collection item (<c>CI</c>, an indirect <c>&lt;&lt; /Type /CollectionItem &gt;&gt;</c> created when absent), or
    /// with a prefix in a collection subitem <c>&lt;&lt; /Type /CollectionSubitem /D … /P … &gt;&gt;</c>. The value's type matches the
    /// field's subtype (§12.3.5, Table 155: <c>S</c>). PDF 1.7. A mutation: no read may run concurrently with it.
    /// </remarks>
    public void SetCollectionValue(string fieldKey, string text, string? prefix)
    {
        ArgumentNullException.ThrowIfNull(text);
        WriteCollectionValue(fieldKey, PdfCollectionFieldType.Text, new CosString(TextStringEncoder.Encode(text)), prefix);
    }

    /// <summary>Sets the file's value for the number field <paramref name="fieldKey"/> of the collection schema, without a prefix.</summary>
    /// <param name="fieldKey">The field's key.</param>
    /// <param name="number">The value.</param>
    /// <remarks>ISO 32000-2 §7.11.6, Table 46. As <see cref="SetCollectionValue(string, double, string?)"/> with no prefix.</remarks>
    public void SetCollectionValue(string fieldKey, double number) => SetCollectionValue(fieldKey, number, null);

    /// <summary>Sets the file's value for the number field <paramref name="fieldKey"/> of the collection schema.</summary>
    /// <param name="fieldKey">The key of a schema field of type <see cref="PdfCollectionFieldType.Number"/>.</param>
    /// <param name="number">The value; written as an integer when it is a whole number.</param>
    /// <param name="prefix">A prefix shown before the value and ignored when sorting (<c>P</c>), or <see langword="null"/>.</param>
    /// <exception cref="ArgumentException">The schema has no field <paramref name="fieldKey"/>, or the field is not a number field.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="number"/> is not finite.</exception>
    /// <exception cref="InvalidOperationException">The document has no collection, or the file specification is a string.</exception>
    /// <remarks>ISO 32000-2 §7.11.6, Tables 46 and 47, as the text overload; the field's subtype is <c>N</c> (§12.3.5, Table 155).</remarks>
    public void SetCollectionValue(string fieldKey, double number, string? prefix)
    {
        if (!double.IsFinite(number))
        {
            throw new ArgumentOutOfRangeException(nameof(number), number, "A PDF number is finite.");
        }

        CosObject value = number == Math.Floor(number) && Math.Abs(number) <= int.MaxValue ? new CosInteger((long)number) : new CosReal(number);
        WriteCollectionValue(fieldKey, PdfCollectionFieldType.Number, value, prefix);
    }

    /// <summary>Sets the file's value for the date field <paramref name="fieldKey"/> of the collection schema, without a prefix.</summary>
    /// <param name="fieldKey">The field's key.</param>
    /// <param name="date">The value.</param>
    /// <remarks>ISO 32000-2 §7.11.6, Table 46. As <see cref="SetCollectionValue(string, DateTimeOffset, string?)"/> with no prefix.</remarks>
    public void SetCollectionValue(string fieldKey, DateTimeOffset date) => SetCollectionValue(fieldKey, date, null);

    /// <summary>Sets the file's value for the date field <paramref name="fieldKey"/> of the collection schema.</summary>
    /// <param name="fieldKey">The key of a schema field of type <see cref="PdfCollectionFieldType.Date"/>.</param>
    /// <param name="date">The value, written to the second with its offset.</param>
    /// <param name="prefix">A prefix shown before the value and ignored when sorting (<c>P</c>), or <see langword="null"/>.</param>
    /// <exception cref="ArgumentException">The schema has no field <paramref name="fieldKey"/>, or the field is not a date field.</exception>
    /// <exception cref="InvalidOperationException">The document has no collection, or the file specification is a string.</exception>
    /// <remarks>ISO 32000-2 §7.11.6, Tables 46 and 47, as the text overload; a date string (§7.9.4) for a field of subtype <c>D</c> (§12.3.5, Table 155).</remarks>
    public void SetCollectionValue(string fieldKey, DateTimeOffset date, string? prefix) =>
        WriteCollectionValue(fieldKey, PdfCollectionFieldType.Date, PdfDocument.DateString(date), prefix);

    /// <summary>Removes the file's value for the schema field <paramref name="fieldKey"/>.</summary>
    /// <param name="fieldKey">The field's key.</param>
    /// <returns><see langword="true"/> when the collection item had a value for it.</returns>
    /// <remarks>ISO 32000-2 §7.11.6, Table 46. The collection item stays, possibly empty. A mutation: no read may run concurrently with it.</remarks>
    public bool RemoveCollectionValue(string fieldKey)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);
        return fieldKey.Length > 0 && fieldKey != KnownNames.Type.Value
            && File.Dictionary is { } specification
            && ViewReading.Get(File.Document, specification, FileAndLayerNames.CI) is CosDictionary item
            && item.Remove(new CosName(fieldKey));
    }

    /// <inheritdoc/>
    public override string ToString() => Name;

    /// <summary>Points the entry at its new key after <see cref="PdfCollectionFolder.Add"/> moved it.</summary>
    internal void Rekey(CosString key) => Key = key;

    private void WriteCollectionValue(string fieldKey, PdfCollectionFieldType type, CosObject data, string? prefix)
    {
        ArgumentException.ThrowIfNullOrEmpty(fieldKey);
        PdfDocument document = File.Document;
        PdfCollection collection = document.Collection
            ?? throw new InvalidOperationException("The document has no collection; create one with PdfDocument.CreateCollection.");
        PdfCollectionField field = collection.Schema.FirstOrDefault(field => field.Key == fieldKey)
            ?? throw new ArgumentException($"The collection schema has no field '{fieldKey}' (ISO 32000-2 §7.11.6, Table 46).", nameof(fieldKey));
        if (field.Type != type)
        {
            throw new ArgumentException($"The field '{fieldKey}' is of type {field.Type}, which a {type} value does not match (ISO 32000-2 §7.11.6, Table 46).", nameof(fieldKey));
        }

        CosDictionary specification = File.Dictionary
            ?? throw new InvalidOperationException("A file specification string has no collection item (ISO 32000-2 §7.11.3, Table 43).");
        if (ViewReading.Get(document, specification, FileAndLayerNames.CI) is not CosDictionary item)
        {
            item = new CosDictionary { [KnownNames.Type] = FileAndLayerNames.CollectionItem };
            specification[FileAndLayerNames.CI] = document.AddObject(item);
        }

        item[new CosName(fieldKey)] = prefix is null
            ? data
            : new CosDictionary
            {
                [KnownNames.Type] = FileAndLayerNames.CollectionSubitem,
                [FileAndLayerNames.D] = data,
                [FileAndLayerNames.P] = new CosString(TextStringEncoder.Encode(prefix)),
            };
        document.RequireFeature(VersionedFeatures.Collection);
    }

    /// <summary>Splits a <c>&lt;digits&gt;name</c> key.</summary>
    internal static int? SplitFolder(string key, out string name)
    {
        int close = key.IndexOf('>', StringComparison.Ordinal);
        if (key.Length > 2 && key[0] == '<' && close > 1
            && !key.AsSpan(1, close - 1).ContainsAnyExceptInRange('0', '9')
            && int.TryParse(key.AsSpan(1, close - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
        {
            name = key[(close + 1)..];
            return id;
        }

        name = key;
        return null;
    }
}
