using System.Diagnostics;
using System.Globalization;
using XRay.Pdf;
using XRay.Pdf.Rendering;
using XRay.Publisher;

if (args.Length < 2)
{
    Console.Error.WriteLine("""
        Usage: xray-publisher info|text <file>
               xray-publisher svg|pdf|png|pictures <file> <output directory> [dpi]
        """);
    return 2;
}

try
{
    var document = PublisherDocument.Load(File.ReadAllBytes(args[1]));
    var name = Path.GetFileName(args[1]);
    var directory = args.Length > 2 ? args[2] : ".";
    switch (args[0])
    {
        case "info":
            Info(document);
            break;
        case "text":
            Console.WriteLine(document.GetText());
            break;
        case "svg":
            foreach (var page in document.Pages)
            {
                using var output = File.Create(Path.Combine(directory, $"{name}-{page.Index + 1}.svg"));
                page.WriteSvg(output);
            }

            break;
        case "pdf":
            using (var output = File.Create(Path.Combine(directory, $"{name}.pdf")))
            {
                document.WritePdf(output);
            }

            break;
        case "pictures":
            foreach (var picture in document.Pictures)
            {
                File.WriteAllBytes(Path.Combine(directory, $"{name}-{picture.Number}{picture.Extension}"), picture.Data.ToArray());
            }

            break;
        case "png":
            var dpi = args.Length > 3 ? double.Parse(args[3], CultureInfo.InvariantCulture) : 96;
            var watch = Stopwatch.StartNew();
            var bytes = document.ToPdf();
            Console.WriteLine($"PDF: {bytes.Length / 1024} KB in {watch.ElapsedMilliseconds} ms");
            using (var pdf = new PdfEngine(new PdfOptions().UsePredefinedCMaps()).Open(bytes))
            using (var rasterizer = new SoftwareRasterizer())
            {
                for (var i = 0; i < pdf.Pages.Count; i++)
                {
                    using var bitmap = rasterizer.Render(pdf.Pages[i], new RenderOptions().WithDpi(dpi));
                    bitmap.SavePng(Path.Combine(directory, $"{name}-{i + 1}.png"));
                }
            }

            break;
        default:
            Console.Error.WriteLine($"Unknown command {args[0]}.");
            return 2;
    }

    foreach (var warning in document.Warnings)
    {
        Console.Error.WriteLine($"warning: {warning}");
    }

    return 0;
}
catch (PublisherFormatException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static void Info(PublisherDocument document)
{
    var properties = document.Properties;
    Console.WriteLine($"{document.Format}, {document.Pages.Count} pages, {document.MasterPages.Count} master pages, {document.Pictures.Count} pictures, macros: {document.HasMacros}");
    Console.WriteLine($"Title: {properties.Title}\nAuthor: {properties.Author}\nCreated: {properties.Created:u}\nModified: {properties.Modified:u}\nApplication: {properties.Application}");
    foreach (var page in document.Pages.Concat(document.MasterPages))
    {
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{page.Name}: {page.Width:0.##} x {page.Height:0.##} pt, {page.Pictures.Count} pictures"));
    }
}
