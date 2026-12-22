using System.Diagnostics;
using XRay.Cgm;

// xray-cgm <file or folder> <output folder>   converts every picture to SVG, and prints what each file holds
// xray-cgm <file>                             prints the texts and the structures
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: xray-cgm <file or folder> [output folder]");
    return 2;
}

var files = Directory.Exists(args[0])
    ? Directory.EnumerateFiles(args[0], "*", SearchOption.AllDirectories)
        .Where(f => Path.GetExtension(f).ToUpperInvariant() is ".CGM" or ".CGMZ").Order(StringComparer.Ordinal).ToArray()
    : [args[0]];
var failed = 0;
foreach (var file in files)
{
    var clock = Stopwatch.StartNew();
    try
    {
        using var stream = File.OpenRead(file);
        var document = CgmDocument.Load(stream);
        Console.WriteLine($"{file}: version {document.Version}, {document.Encoding}, {document.Pictures.Count} picture(s)");
        if (args.Length > 1)
        {
            Directory.CreateDirectory(args[1]);
            foreach (var picture in document.Pictures)
            {
                var suffix = document.Pictures.Count > 1 ? $"-{picture.Index + 1}" : "";
                using var output = File.Create(Path.Combine(args[1], Path.GetFileNameWithoutExtension(file) + suffix + ".svg"));
                picture.WriteSvg(output);
            }
        }
        else
        {
            foreach (var picture in document.Pictures)
            {
                Console.WriteLine($"  picture \"{picture.Name}\", {picture.Width} x {picture.Height}");
                foreach (var structure in picture.AllStructures())
                {
                    Console.WriteLine($"  {structure.Type} {structure.Id} {structure.Name ?? structure.ScreenTip}");
                }

                Console.WriteLine(picture.GetText());
            }
        }

        foreach (var warning in document.Warnings)
        {
            Console.WriteLine($"  warning: {warning}");
        }

        Console.WriteLine($"  {clock.ElapsedMilliseconds} ms");
    }
    catch (CgmFormatException e)
    {
        failed++;
        Console.WriteLine($"{file}: {e.Message}");
    }
}

return failed == 0 ? 0 : 1;
