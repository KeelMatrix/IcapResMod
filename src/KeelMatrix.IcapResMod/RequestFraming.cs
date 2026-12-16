using System.Globalization;
using System.Text;

namespace KeelMatrix.IcapResMod;

internal sealed record AdaptationRequest(byte[] Icap, byte[]? Request, byte[] Response);

internal static class RequestFraming
{
    internal static byte[] Options(Endpoint endpoint, IcapProtocolLimits limits)
    {
        string[] lines =
        [
            $"OPTIONS {endpoint.Target} ICAP/1.0",
            $"Host: {endpoint.Authority}",
            "Encapsulated: null-body=0"
        ];
        return Encode(lines, limits.MaxLineBytes, limits.MaxIcapHeaderBytes, limits.MaxIcapHeaderFields);
    }

    internal static AdaptationRequest Adapt(Endpoint endpoint, IcapResModRequest request, IcapResModClientOptions options)
    {
        if (request.ContentLength < 0 || request.ContentLength > options.MaxInputBytes)
            throw new ArgumentOutOfRangeException(nameof(request), "Content length is outside the configured input limit.");
        if (request.PreviewBytes is < 0 or > 65536)
            throw new ArgumentOutOfRangeException(nameof(request), "Preview must be between 0 and 65,536 bytes.");

        ArgumentNullException.ThrowIfNull(request.Response);
        ArgumentNullException.ThrowIfNull(request.IcapHeaders);
        var limits = options.Limits;
        byte[]? original = null;
        if (request.OriginalRequest is { } httpRequest)
        {
            ArgumentNullException.ThrowIfNull(httpRequest.Target);
            if (httpRequest.Method is null || !WireSyntax.IsToken(httpRequest.Method) ||
                httpRequest.Target.Length == 0 || httpRequest.Target.Length > limits.MaxLineBytes ||
                httpRequest.Target.Any(c => c is <= ' ' or >= '\u007f') || !IsHttpVersion(httpRequest.Version))
                throw new ArgumentException("Invalid original HTTP request metadata.", nameof(request));

            original = HttpBlock($"{httpRequest.Method} {httpRequest.Target} {httpRequest.Version}",
                httpRequest.Headers, null, limits);
        }

        var response = request.Response;
        if (!IsHttpVersion(response.Version) || response.StatusCode is < 100 or > 599 ||
            response.ReasonPhrase is null || response.ReasonPhrase.Length > limits.MaxLineBytes ||
            !WireSyntax.IsFieldValue(response.ReasonPhrase))
            throw new ArgumentException("Invalid original HTTP response metadata.", nameof(request));

        byte[] responseBlock = HttpBlock(
            FormattableString.Invariant($"{response.Version} {response.StatusCode:D3} {response.ReasonPhrase}"),
            response.Headers, request.ContentLength, limits);
        int responseOffset = original?.Length ?? 0;
        int bodyOffset = responseOffset + responseBlock.Length;
        string sections = FormattableString.Invariant($"res-hdr={responseOffset}, res-body={bodyOffset}");
        if (original is not null)
            sections = "req-hdr=0, " + sections;

        var lines = new List<string>
        {
            $"RESPMOD {endpoint.Target} ICAP/1.0",
            $"Host: {endpoint.Authority}",
            $"Encapsulated: {sections}"
        };
        if (request.AllowNoModification)
            lines.Add("Allow: 204");
        if (request.PreviewBytes is int preview)
            lines.Add(FormattableString.Invariant($"Preview: {preview}"));
        AddFields(lines, request.IcapHeaders, limits, limits.MaxIcapHeaderFields, icap: true);
        byte[] icap = Encode(lines, limits.MaxLineBytes, limits.MaxIcapHeaderBytes, limits.MaxIcapHeaderFields);
        return new AdaptationRequest(icap, original, responseBlock);
    }

    private static byte[] HttpBlock(string statusLine, IcapHeaders headers, long? contentLength, IcapProtocolLimits limits)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var lines = new List<string> { statusLine };
        if (contentLength is long length)
            lines.Add($"Content-Length: {length.ToString(CultureInfo.InvariantCulture)}");
        AddFields(lines, headers, limits, limits.MaxHttpHeaderFields, icap: false);
        return Encode(lines, limits.MaxLineBytes, limits.MaxHttpHeaderBytes, limits.MaxHttpHeaderFields);
    }

    private static void AddFields(List<string> lines, IcapHeaders headers, IcapProtocolLimits limits,
        int maxFields, bool icap)
    {
        if (headers.Count > maxFields - (lines.Count - 1))
            throw new ArgumentException("Request metadata exceeds the configured field count.");

        foreach (var field in headers)
        {
            if (field.Name is null || field.Value is null || field.Name.Length > limits.MaxLineBytes - 2 ||
                field.Value.Length > limits.MaxLineBytes - 2 - field.Name.Length ||
                !WireSyntax.IsToken(field.Name) || !WireSyntax.IsFieldValue(field.Value))
                throw new ArgumentException("Request metadata contains an invalid or oversized field.", nameof(headers));

            if (ResponseFraming.IsLengthField(field.Name) || ResponseFraming.IsHopByHop(field.Name) ||
                (icap && IsReservedIcapField(field.Name)))
                throw new ArgumentException("Request metadata contains a reserved field.", nameof(headers));

            lines.Add($"{field.Name}: {field.Value}");
        }
    }

    private static bool IsReservedIcapField(string name) =>
        ResponseFraming.NameEquals(name, "Host") || ResponseFraming.NameEquals(name, "Encapsulated") ||
        ResponseFraming.NameEquals(name, "Allow") || ResponseFraming.NameEquals(name, "Preview") ||
        ResponseFraming.NameEquals(name, "Upgrade") || ResponseFraming.NameEquals(name, "Use-Original-Body");

    internal static bool IsHttpVersion(string? version) => version is "HTTP/1.0" or "HTTP/1.1";

    private static byte[] Encode(IReadOnlyList<string> lines, int maxLine, int maxBytes, int maxFields)
    {
        int bytes = 2;
        if (lines.Count - 1 > maxFields)
            throw new ArgumentException("Request metadata exceeds the configured field count.");

        foreach (string line in lines)
        {
            if (line.Length > maxLine || line.Length > maxBytes - bytes - 2)
                throw new ArgumentException("Request metadata exceeds configured byte limits.");
            bytes += line.Length + 2;
        }

        return Encoding.Latin1.GetBytes(string.Join("\r\n", lines) + "\r\n\r\n");
    }
}
