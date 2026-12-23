namespace XRay.Visio.Internal;

/// <summary>Which links the output may hold.</summary>
internal static class Links
{
    /// <summary>The address when it is one of http, https and mailto; null for anything else, relative addresses and scripts included.</summary>
    public static string? Safe(string address, string anchor = "")
    {
        if (address.Length is 0 or > 8192 || !Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeMailto)
        {
            return null;
        }

        var text = uri.AbsoluteUri;
        return anchor.Length > 0 && uri.Fragment.Length == 0 && uri.Scheme != Uri.UriSchemeMailto ? $"{text}#{Uri.EscapeDataString(anchor)}" : text;
    }
}
