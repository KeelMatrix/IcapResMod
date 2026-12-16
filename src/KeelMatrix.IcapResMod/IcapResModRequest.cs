namespace KeelMatrix.IcapResMod;

/// <summary>Encapsulated original HTTP request metadata. The original request body is not sent.</summary>
/// <param name="Method">The original method token.</param>
/// <param name="Target">The original ASCII request target.</param>
/// <param name="Version">HTTP/1.0 or HTTP/1.1.</param>
/// <param name="Headers">Ordered end-to-end fields.</param>
public sealed record IcapHttpRequest(string Method, string Target, string Version, IcapHeaders Headers);

/// <summary>Encapsulated HTTP response metadata.</summary>
/// <param name="Version">HTTP/1.0 or HTTP/1.1.</param>
/// <param name="StatusCode">The numeric HTTP status.</param>
/// <param name="ReasonPhrase">The reason phrase.</param>
/// <param name="Headers">Ordered response fields.</param>
public sealed record IcapHttpResponse(string Version, int StatusCode, string ReasonPhrase, IcapHeaders Headers);

/// <summary>The response metadata and settings for one RESPMOD exchange.</summary>
/// <param name="Response">The original HTTP response metadata.</param>
public sealed record IcapResModRequest(IcapHttpResponse Response)
{
    /// <summary>Optional original request metadata.</summary>
    public IcapHttpRequest? OriginalRequest { get; init; }
    /// <summary>The known byte count, or null to read a body to EOF.</summary>
    /// <remarks>For HEAD and HTTP 304, this is optional representation-length metadata and input is untouched.
    /// HTTP 204 or 205 accepts null or zero and does not read input.</remarks>
    public long? ContentLength { get; init; }
    /// <summary>Preview size from 0 through 65,536 bytes, or null to disable preview. Header-only requests skip preview.</summary>
    public int? PreviewBytes { get; init; }
    /// <summary>Additional ordered ICAP end-to-end fields.</summary>
    public IcapHeaders IcapHeaders { get; init; } = IcapHeaders.Empty;
    /// <summary>Whether to accept ICAP 204 outside the preview decision. Defaults to true.</summary>
    public bool AllowNoModification { get; init; } = true;

    /// <summary>Creates HTTP/1.1 200 metadata with an application/octet-stream content type.</summary>
    public static IcapResModRequest ForBinaryContent(long? contentLength = null) =>
        new(new IcapHttpResponse("HTTP/1.1", 200, "OK", new IcapHeaders([new("Content-Type", "application/octet-stream")])))
        {
            ContentLength = contentLength
        };
}

/// <summary>The result of a complete ICAP adaptation exchange.</summary>
public enum IcapResModOutcome
{
    /// <summary>The service returned ICAP 204. The adapted destination was untouched.</summary>
    NoModification,
    /// <summary>The service returned ICAP 200. The declared adapted content was processed.</summary>
    Modified
}

/// <summary>Protocol outcome, ordered metadata and exact byte counts for a completed exchange.</summary>
public sealed class IcapResModResult
{
    internal IcapResModResult(ResponseHead head, IcapHttpResponse? response, IcapHeaders trailers, Progress progress)
    {
        Outcome = head.Status == 204 ? IcapResModOutcome.NoModification : IcapResModOutcome.Modified;
        IcapStatusCode = head.Status;
        Response = response;
        IcapHeaders = head.Fields;
        Trailers = trailers;
        InputBytesConsumed = progress.Input;
        AdaptedBodyBytesWritten = progress.Output;
    }

    /// <summary>The supported ICAP outcome.</summary>
    public IcapResModOutcome Outcome { get; }
    /// <summary>The numeric ICAP status.</summary>
    public int IcapStatusCode { get; }
    /// <summary>The returned HTTP response metadata when supplied by the peer.</summary>
    public IcapHttpResponse? Response { get; }
    /// <summary>Ordered ICAP response fields.</summary>
    public IcapHeaders IcapHeaders { get; }
    /// <summary>Ordered chunk trailers, separate from the ICAP and HTTP fields.</summary>
    public IcapHeaders Trailers { get; }
    /// <summary>Exact number of bytes consumed from the caller's input.</summary>
    public long InputBytesConsumed { get; }
    /// <summary>Exact number of dechunked adapted bytes written.</summary>
    public long AdaptedBodyBytesWritten { get; }
}
