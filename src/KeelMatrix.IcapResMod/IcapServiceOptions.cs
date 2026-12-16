namespace KeelMatrix.IcapResMod;

/// <summary>The capabilities and fields returned by a complete OPTIONS exchange.</summary>
public sealed class IcapServiceOptions
{
    internal IcapServiceOptions(string[] methods, int? preview, bool allow, string? tag, IcapHeaders headers)
    {
        Methods = Array.AsReadOnly(methods);
        Preview = preview;
        AllowsNoModification = allow;
        ISTag = tag;
        Headers = headers;
    }

    /// <summary>Advertised methods, in order.</summary>
    public IReadOnlyList<string> Methods { get; }
    /// <summary>The advertised preview size in bytes, if present.</summary>
    public int? Preview { get; }
    /// <summary>Whether the service advertises ICAP 204 outside preview.</summary>
    public bool AllowsNoModification { get; }
    /// <summary>The service's ISTag field value, if present.</summary>
    public string? ISTag { get; }
    /// <summary>Ordered ICAP response fields.</summary>
    public IcapHeaders Headers { get; }
}
