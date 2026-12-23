using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Graphics;
using XRay.Pdf.Tests.Writing;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Annotations;

/// <summary>Replies and annotation states written through the page. ISO 32000-2 §12.5.6.2, §12.5.6.3 and §12.5.6.4.</summary>
public sealed class AnnotationReplyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 15, 0, TimeSpan.FromHours(-5));
    private static readonly PdfRectangle Note = new(100, 700, 120, 720);
    private static readonly PdfEngine Strict = new(new PdfOptions().UseStrict());

    [Fact]
    public void A_reply_names_its_parent_in_IRT_and_rereads_as_a_hidden_dated_reply_at_the_parents_rectangle()
    {
        using PdfDocument document = PdfDocument.Create(new PdfOptions().UseTimeProvider(new FixedTimeProvider(Now)));
        PdfPage page = document.Pages[0];
        PdfTextAnnotation parent = page.AddTextAnnotation(Note, "Check this clause", new PdfAnnotationOptions().WithTitle("Ann"));

        PdfTextAnnotation reply = page.AddReply(parent, "Agreed", new PdfAnnotationOptions().WithTitle("Bob"));

        Assert.Same(parent, reply.InReplyTo);
        Assert.Equal(PdfReplyType.Reply, reply.ReplyType);
        Assert.False(reply.Dictionary.ContainsKey(new CosName("RT")));
        Assert.Equal(parent.Reference, reply.Dictionary[new CosName("IRT")]);
        Assert.Equal(parent.Rect, reply.Rect);
        Assert.Equal(PdfAnnotationFlags.NoView | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate, reply.Flags);
        Assert.Null(reply.State);
        Assert.Null(reply.StateModel);

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        IReadOnlyList<PdfAnnotation> annotations = reopened.Pages[0].Annotations;
        Assert.Equal(2, annotations.Count);
        var read = Assert.IsType<PdfTextAnnotation>(annotations[1]);
        Assert.Same(annotations[0], read.InReplyTo);
        Assert.Equal("Agreed", read.Contents);
        Assert.Equal("Bob", read.Title);
        Assert.Equal("D:20261130091500-05'00", read.ModifiedText);
        Assert.Equal(Now, read.CreationDate!.Value.Value);
        Assert.Equal(Now, read.Modified!.Value.Value);
        Assert.Empty(reopened.Diagnostics);
    }

    [Theory]
    [InlineData(PdfAnnotationStateModel.Review, PdfAnnotationStates.Accepted)]
    [InlineData(PdfAnnotationStateModel.Review, PdfAnnotationStates.Rejected)]
    [InlineData(PdfAnnotationStateModel.Review, PdfAnnotationStates.Cancelled)]
    [InlineData(PdfAnnotationStateModel.Review, PdfAnnotationStates.Completed)]
    [InlineData(PdfAnnotationStateModel.Review, PdfAnnotationStates.None)]
    [InlineData(PdfAnnotationStateModel.Marked, PdfAnnotationStates.Marked)]
    [InlineData(PdfAnnotationStateModel.Marked, PdfAnnotationStates.Unmarked)]
    public void A_state_writes_State_and_StateModel_in_reply_to_its_parent_and_rereads(PdfAnnotationStateModel model, string state)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfHighlightAnnotation parent = page.AddHighlightAnnotation([new PdfQuadrilateral(new(100, 520), new(220, 520), new(100, 500), new(220, 500))]);

        PdfTextAnnotation annotation = page.AddState(parent, model, state, new PdfAnnotationOptions().WithTitle("Ann"));

        Assert.Same(parent, annotation.InReplyTo);
        Assert.Equal(state, annotation.State);
        Assert.Equal(model.ToString(), annotation.StateModel);
        Assert.Null(annotation.Contents);
        Assert.True((annotation.Flags & PdfAnnotationFlags.NoView) != 0);

        using PdfDocument reopened = Strict.Open(CanvasTests.Saved(document));
        var read = Assert.IsType<PdfTextAnnotation>(reopened.Pages[0].Annotations[1]);
        Assert.Same(reopened.Pages[0].Annotations[0], read.InReplyTo);
        Assert.Equal(state, read.State);
        Assert.Equal(model.ToString(), read.StateModel);
        Assert.Equal("Ann", read.Title);
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void A_state_of_the_other_model_or_an_unknown_state_is_refused_and_changes_nothing()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfTextAnnotation parent = page.AddTextAnnotation(Note, "Note");

        Assert.Throws<ArgumentException>(() => page.AddState(parent, PdfAnnotationStateModel.Marked, PdfAnnotationStates.Accepted));
        Assert.Throws<ArgumentException>(() => page.AddState(parent, PdfAnnotationStateModel.Review, "Approved"));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.AddState(parent, (PdfAnnotationStateModel)7, PdfAnnotationStates.None));
        Assert.Throws<ArgumentNullException>(() => page.AddReply(parent, null!));
        Assert.Single(page.Annotations);
    }

    [Fact]
    public void A_reply_to_an_annotation_of_another_page_is_refused()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Pages.Add(new PdfRectangle(0, 0, 612, 792));
        PdfTextAnnotation parent = document.Pages[0].AddTextAnnotation(Note, "Note");

        Assert.Throws<ArgumentException>(() => document.Pages[1].AddReply(parent, "Elsewhere"));
        Assert.Empty(document.Pages[1].Annotations);
    }

    [Fact]
    public void A_reply_raises_a_pdf_1_4_document_to_1_5_and_strict_mode_refuses_naming_the_reply()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("jbig2-generic.pdf"));
        Assert.Equal(new PdfVersion(1, 4), document.Version);
        PdfTextAnnotation parent = document.Pages[0].AddTextAnnotation(Note, "Note");
        document.Pages[0].AddReply(parent, "Reply");

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document));
        Assert.Equal(new PdfVersion(1, 5), reopened.Version);

        using PdfDocument strict = PdfDocument.Open(Corpus.Path("jbig2-generic.pdf"), new PdfOptions().UseStrict());
        PdfTextAnnotation strictParent = strict.Pages[0].AddTextAnnotation(Note, "Note");
        strict.Pages[0].AddState(strictParent, PdfAnnotationStateModel.Review, PdfAnnotationStates.Accepted);
        using var output = new MemoryStream();
        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => strict.Save(output));
        Assert.Contains("IRT", refused.Diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_the_parent_removes_its_replies_and_states()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        PdfTextAnnotation parent = page.AddTextAnnotation(Note, "Note");
        PdfTextAnnotation reply = page.AddReply(parent, "Reply");
        page.AddReply(reply, "Reply to the reply");
        page.AddState(parent, PdfAnnotationStateModel.Review, PdfAnnotationStates.Completed);
        PdfTextAnnotation other = page.AddTextAnnotation(new PdfRectangle(300, 300, 320, 320), "Unrelated");

        page.RemoveAnnotation(parent);

        Assert.Same(other, Assert.Single(page.Annotations));
    }

    [Fact]
    public void GetModel_names_the_model_of_each_standard_state()
    {
        Assert.Equal(PdfAnnotationStateModel.Review, PdfAnnotationStates.GetModel("Completed"));
        Assert.Equal(PdfAnnotationStateModel.Marked, PdfAnnotationStates.GetModel("Unmarked"));
        Assert.Null(PdfAnnotationStates.GetModel("Approved"));
        Assert.Null(PdfAnnotationStates.GetModel(null));
    }

    /// <summary>A clock that always reads <paramref name="now"/>, in a zone with its offset.</summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("Fixed", now.Offset, "Fixed", "Fixed");

        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }
}
