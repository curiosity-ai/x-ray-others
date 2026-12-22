namespace XRay.Cgm;

/// <summary>What <see cref="CgmPicture.ToSvg"/> writes.</summary>
public sealed class CgmSvgOptions
{
    /// <summary>
    /// The length of the longest side of the view box. Coordinates are scaled to it, because the VDC extent of a metafile can be anything
    /// from 0..1 to millions of units.
    /// </summary>
    public double ViewBoxSize { get; set; } = 1000;

    /// <summary>Digits after the decimal point of coordinates.</summary>
    public int Decimals { get; set; } = 2;

    /// <summary>Paint the background colour of the picture (white when it sets none). Turn it off for a transparent SVG.</summary>
    public bool IncludeBackground { get; set; } = true;

    /// <summary>Write the size of a picture with a metric scale as width and height in millimetres.</summary>
    public bool IncludePhysicalSize { get; set; } = true;

    /// <summary>
    /// Write application structures as <c>&lt;g&gt;</c> with an id, a class (the structure type), <c>data-name</c> and a
    /// <c>&lt;title&gt;</c> for the screen tip. Off, only what they draw is written.
    /// </summary>
    public bool IncludeStructures { get; set; } = true;

    /// <summary>
    /// Wrap linked structures in <c>&lt;a&gt;</c>. Off by default: the targets come from the file. Only relative, http, https and mailto
    /// targets are ever written.
    /// </summary>
    public bool IncludeLinks { get; set; }

    /// <summary>Draw structures whose "visibility" attribute is "off". By default they are written with <c>display="none"</c>.</summary>
    public bool ShowHidden { get; set; }

    /// <summary>The narrowest line, in units of the view box. A metafile asks for the thinnest line a device has with a width of 0.</summary>
    public double MinimumStrokeWidth { get; set; } = 0.5;
}
