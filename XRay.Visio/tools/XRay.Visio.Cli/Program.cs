using System.Diagnostics;
using System.Globalization;
using XRay.Pdf;
using XRay.Pdf.Rendering;
using XRay.Visio;

if (args.Length < 2)
{
    Console.Error.WriteLine("""
        Usage: xray-visio info|text <file>
               xray-visio svg|pdf|png <file> <output directory> [dpi]
        """);
    return 2;
}

try
{
    var document = VisioDocument.Load(File.ReadAllBytes(args[1]));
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
            foreach (var page in document.Pages.Concat(document.Pages.Count == 0 ? document.Masters : []))
            {
                using var output = File.Create(Path.Combine(directory, $"{name}-{page.Index + 1}.svg"));
                page.WriteSvg(output, new VisioSvgOptions { Background = "#ffffff" });
            }

            break;
        case "pdf":
            using (var output = File.Create(Path.Combine(directory, $"{name}.pdf")))
            {
                document.WritePdf(output);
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
catch (VisioFormatException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static void Info(VisioDocument document)
{
    var properties = document.Properties;
    Console.WriteLine($"{document.Format}, {document.Pages.Count} pages, {document.BackgroundPages.Count} backgrounds, {document.Masters.Count} masters, macros: {document.HasMacros}");
    Console.WriteLine($"Title: {properties.Title}\nAuthor: {properties.Author}\nCompany: {properties.Company}\nCreated: {properties.Created:u}\nModified: {properties.Modified:u}\nApplication: {properties.Application}");
    foreach (var (key, value) in properties.Custom)
    {
        Console.WriteLine($"  {key} = {value}");
    }

    foreach (var page in document.Pages.Concat(document.BackgroundPages))
    {
        var shapes = page.AllShapes().ToList();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{(page.IsBackground ? "Background" : "Page")} {page.Id} \"{page.Name}\" {page.Width:0.##} x {page.Height:0.##} pt, {shapes.Count} shapes, {page.Layers.Count} layers, {page.Connections.Count} connections, {page.Comments.Count} comments{(page.IsHidden ? ", hidden" : "")}{(page.BackgroundPage is { } back ? $", background \"{back.Name}\"" : "")}"));
        foreach (var comment in page.Comments)
        {
            Console.WriteLine($"  comment by {comment.Author} {comment.Date:u}: {comment.Text}");
        }

        foreach (var shape in shapes.Where(s => s.Data.Count > 0 || s.Hyperlinks.Count > 0))
        {
            Console.WriteLine($"  {shape.Name}: {string.Join("; ", shape.Data.Select(d => $"{d.Label}={d.Value}").Concat(shape.Hyperlinks.Select(h => $"-> {h.Address}#{h.SubAddress}")))}");
        }
    }
}
