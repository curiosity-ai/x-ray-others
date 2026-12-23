using XRay.Pdf;

// xray-pdf <output.pdf> <image or .txt>...
// Each image becomes a page of its size in pixels. A text file named like the image (page1.png.txt) holds its hidden
// lines, one per line: x y width height rotation<TAB>text.
if (args.Length < 2)
{
    Console.Error.WriteLine("usage: xray-pdf <output.pdf> <image>...");
    return 2;
}

using var output = File.Create(args[0]);
using var pdf = new PdfDocumentWriter(output, new PdfWriterOptions { Title = Path.GetFileNameWithoutExtension(args[0]) });
foreach (string file in args[1..])
{
    PdfImage image = pdf.AddImage(File.ReadAllBytes(file));
    PdfPageWriter page = pdf.AddPage(image.PixelWidth, image.PixelHeight);
    page.DrawImage(image, new PdfBox(0, 0, page.Width, page.Height));
    if (!File.Exists(file + ".txt")) continue;
    foreach (string line in File.ReadLines(file + ".txt"))
    {
        string[] parts = line.Split('\t', 2);
        double[] box = parts[0].Split(' ').Select(value => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        page.AddHiddenText(parts[1], new PdfBox(box[0], box[1], box[2], box[3]), box.Length > 4 ? box[4] : 0);
    }
}

pdf.Finish();
return 0;
