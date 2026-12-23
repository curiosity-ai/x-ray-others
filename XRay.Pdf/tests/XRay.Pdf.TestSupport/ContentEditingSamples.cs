using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Signatures;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// The page the viewers' content-editing mode is tested on: a paragraph of two Helvetica lines, a line further down, an image
/// painted with <c>q cm Do Q</c>, a filled rectangle with no <c>q</c> of its own, and a form XObject showing text; a blank second page.
/// </summary>
public static class ContentEditingSamples
{
    /// <summary>Gets the image's bounds in default user space.</summary>
    public static PdfRectangle ImageArea { get; } = new(300, 600, 400, 650);

    /// <summary>Gets the filled rectangle's bounds in default user space.</summary>
    public static PdfRectangle PathArea { get; } = new(72, 400, 122, 430);

    /// <summary>Builds the two-page file.</summary>
    /// <returns>The file's bytes.</returns>
    public static byte[] Page()
    {
        using var document = PdfDocument.Create();
        document.Pages.Add(new PdfRectangle(0, 0, 612, 792));
        document.Pages.Add(new PdfRectangle(0, 0, 612, 792));
        PdfCanvasFont helvetica = document.GetStandard14Font(Standard14Font.Helvetica);
        PdfFormXObject form = document.CreateFormXObject(new PdfRectangle(0, 0, 100, 20));
        using (PdfCanvas canvas = form.CreateCanvas())
        {
            Line(canvas, helvetica, 2, 5, "Shared");
        }

        PdfImage image = document.CreateImageFromPng(PngSamples.Rgb(4, 2, alpha: false, interlaced: false));
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            Line(canvas, helvetica, 72, 700, "Invoice total");
            Line(canvas, helvetica, 72, 686, "due in thirty days");
            Line(canvas, helvetica, 72, 500, "Footer note");
            canvas.DrawImage(image, ImageArea.Left, ImageArea.Bottom, ImageArea.Width, ImageArea.Height);
            canvas.SetFillColor(PdfColor.FromRgb(0, 0, 1));
            canvas.Rectangle(PathArea.Left, PathArea.Bottom, PathArea.Width, PathArea.Height);
            canvas.Fill();
            canvas.SaveState();
            canvas.Translate(300, 400);
            canvas.DrawForm(form);
            canvas.RestoreState();
        }

        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Builds the two-page file signed with a self-signed certificate in a field on its second page.</summary>
    /// <returns>The signed file's bytes.</returns>
    public static byte[] SignedPage()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Broadside content editor", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        using PdfDocument document = PdfDocument.Open(Page());
        document.CreateAcroForm().AddSignatureField("approval", document.Pages[1], new PdfRectangle(72, 72, 272, 132));
        using var output = new MemoryStream();
        document.Sign(output, new PdfCertificateSigner(certificate), new PdfSignatureOptions().WithFieldName("approval"));
        return output.ToArray();
    }

    private static void Line(PdfCanvas canvas, PdfCanvasFont font, double x, double y, string text)
    {
        canvas.BeginText();
        canvas.SetFont(font, 12);
        canvas.MoveText(x, y);
        canvas.ShowText(text);
        canvas.EndText();
    }
}
