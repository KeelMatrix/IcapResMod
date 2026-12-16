using System.Globalization;
using System.Text;

namespace KeelMatrix.IcapResMod;

internal sealed record AdaptationRequest(byte[] Icap, byte[]? Request, byte[] Response, bool HasBody);

internal static class RequestFraming
{
    private const string OptionsPrefix = "OPTIONS ";
    private const string RespModPrefix = "RESPMOD ";
    private const string IcapVersionSuffix = " ICAP/1.0";
    internal static int IcapRequestLineSyntaxBytes =>
        Math.Max(OptionsPrefix.Length, RespModPrefix.Length) + IcapVersionSuffix.Length;

    internal static byte[] Options(Endpoint endpoint, IcapProtocolLimits limits)
    {
        var block = new HeaderBlock(limits.MaxLineBytes, limits.MaxIcapHeaderBytes, limits.MaxIcapHeaderFields);
        block.Add(OptionsPrefix + endpoint.Target + IcapVersionSuffix);
        block.Add("Host: ", endpoint.Authority);
        block.Add("Encapsulated: null-body=0");
        return block.Encode();
    }

    internal static AdaptationRequest Adapt(Endpoint endpoint, IcapResModRequest request, IcapResModClientOptions options)
    {
        if (request.ContentLength < 0)
            throw new ArgumentOutOfRangeException(nameof(request), "Content length cannot be negative.");
        if (request.PreviewBytes is < 0 or > 65536)
            throw new ArgumentOutOfRangeException(nameof(request), "Preview must be between 0 and 65,536 bytes.");

        ArgumentNullException.ThrowIfNull(request.Response);
        ArgumentNullException.ThrowIfNull(request.IcapHeaders);
        var limits = options.Limits;
        byte[]? original = null;
        if (request.OriginalRequest is { } httpRequest)
        {
            ArgumentNullException.ThrowIfNull(httpRequest.Target);
            var requestBlock = HttpBlock(limits);
            if (httpRequest.Method is null || !IsHttpVersion(httpRequest.Version) ||
                httpRequest.Target.Length == 0)
                throw new ArgumentException("Invalid original HTTP request metadata.", nameof(request));

            requestBlock.RequireRoom((long)httpRequest.Method.Length + httpRequest.Target.Length + httpRequest.Version.Length + 2);
            if (!WireSyntax.IsToken(httpRequest.Method) || httpRequest.Target.Any(c => c is <= ' ' or >= '\u007f'))
                throw new ArgumentException("Invalid original HTTP request metadata.", nameof(request));

            requestBlock.Add($"{httpRequest.Method} {httpRequest.Target} {httpRequest.Version}");
            requestBlock.AddFields(httpRequest.Headers, icap: false);
            original = requestBlock.Encode();
        }

        var response = request.Response;
        var responseBlock = HttpBlock(limits);
        if (!IsHttpVersion(response.Version) || response.StatusCode is < 100 or > 599 || response.ReasonPhrase is null)
            throw new ArgumentException("Invalid original HTTP response metadata.", nameof(request));

        responseBlock.RequireRoom(13L + response.ReasonPhrase.Length);
        if (!WireSyntax.IsFieldValue(response.ReasonPhrase))
            throw new ArgumentException("Invalid original HTTP response metadata.", nameof(request));

        var body = ResponseBody.For(request.OriginalRequest?.Method, response.StatusCode);
        if (body == ResponseBodyKind.Unsupported)
            throw new ArgumentException("Informational responses and successful CONNECT responses are unsupported.", nameof(request));
        if (body == ResponseBodyKind.NoContent && request.ContentLength > 0)
            throw new ArgumentException("This HTTP response cannot declare a positive content length.", nameof(request));
        if (body == ResponseBodyKind.Payload && request.ContentLength > options.MaxInputBytes)
            throw new ArgumentOutOfRangeException(nameof(request), "Content length is outside the configured input limit.");

        responseBlock.Add(FormattableString.Invariant($"{response.Version} {response.StatusCode:D3} {response.ReasonPhrase}"));
        if (body != ResponseBodyKind.NoContent && request.ContentLength is long length)
            responseBlock.Add("Content-Length: ", length.ToString(CultureInfo.InvariantCulture));
        responseBlock.AddFields(response.Headers, icap: false);
        byte[] encodedResponse = responseBlock.Encode();
        int responseOffset = original?.Length ?? 0;
        int bodyOffset = responseOffset + encodedResponse.Length;
        bool hasBody = body == ResponseBodyKind.Payload;
        string bodySection = hasBody ? "res-body" : "null-body";
        string sections = FormattableString.Invariant($"res-hdr={responseOffset}, {bodySection}={bodyOffset}");
        if (original is not null)
            sections = "req-hdr=0, " + sections;

        var icap = new HeaderBlock(limits.MaxLineBytes, limits.MaxIcapHeaderBytes, limits.MaxIcapHeaderFields);
        icap.Add(RespModPrefix + endpoint.Target + IcapVersionSuffix);
        icap.Add("Host: ", endpoint.Authority);
        icap.Add("Encapsulated: ", sections);
        if (request.AllowNoModification)
            icap.Add("Allow: 204");
        if (hasBody && request.PreviewBytes is int preview)
            icap.Add(FormattableString.Invariant($"Preview: {preview}"));
        icap.AddFields(request.IcapHeaders, icap: true);
        return new AdaptationRequest(icap.Encode(), original, encodedResponse, hasBody);
    }

    private static HeaderBlock HttpBlock(IcapProtocolLimits limits) =>
        new(limits.MaxLineBytes, limits.MaxHttpHeaderBytes, limits.MaxHttpHeaderFields);

    private static bool IsReservedIcapField(string name) =>
        ResponseFraming.NameEquals(name, "Host") || ResponseFraming.NameEquals(name, "Encapsulated") ||
        ResponseFraming.NameEquals(name, "Allow") || ResponseFraming.NameEquals(name, "Preview") ||
        ResponseFraming.NameEquals(name, "Upgrade") || ResponseFraming.NameEquals(name, "Use-Original-Body");

    internal static bool IsHttpVersion(string? version) => version is "HTTP/1.0" or "HTTP/1.1";

    private sealed class HeaderBlock(int maxLine, int maxBytes, int maxFields)
    {
        private readonly List<string> lines = [];
        private int bytes = 2;

        internal void RequireRoom(long length)
        {
            if (length > maxLine || length > maxBytes - bytes - 2)
                throw new ArgumentException("Request metadata exceeds configured byte limits.");
            if (lines.Count > maxFields)
                throw new ArgumentException("Request metadata exceeds the configured field count.");
        }

        internal void Add(string prefix, string value = "")
        {
            RequireRoom((long)prefix.Length + value.Length);
            lines.Add(prefix + value);
            bytes += prefix.Length + value.Length + 2;
        }

        internal void AddFields(IcapHeaders headers, bool icap)
        {
            ArgumentNullException.ThrowIfNull(headers);
            if (headers.Count > maxFields - (lines.Count - 1))
                throw new ArgumentException("Request metadata exceeds the configured field count.");

            foreach (var field in headers)
            {
                if (field.Name is null || field.Value is null)
                    throw new ArgumentException("Request metadata contains an invalid field.", nameof(headers));

                RequireRoom((long)field.Name.Length + field.Value.Length + 2);
                if (!WireSyntax.IsToken(field.Name) || !WireSyntax.IsFieldValue(field.Value))
                    throw new ArgumentException("Request metadata contains an invalid field.", nameof(headers));

                if (ResponseFraming.IsLengthField(field.Name) || ResponseFraming.IsHopByHop(field.Name) ||
                    (icap && IsReservedIcapField(field.Name)))
                    throw new ArgumentException("Request metadata contains a reserved field.", nameof(headers));

                Add(field.Name, ": " + field.Value);
            }
        }

        internal byte[] Encode() => Encoding.Latin1.GetBytes(string.Join("\r\n", lines) + "\r\n\r\n");
    }
}

internal enum ResponseBodyKind
{
    Payload,
    RepresentationLength,
    NoContent,
    Unsupported
}

internal static class ResponseBody
{
    internal static ResponseBodyKind For(string? method, int status) => (method, status) switch
    {
        (_, < 200) or ("CONNECT", < 300) => ResponseBodyKind.Unsupported,
        (_, 204 or 205) => ResponseBodyKind.NoContent,
        ("HEAD", _) or (_, 304) => ResponseBodyKind.RepresentationLength,
        _ => ResponseBodyKind.Payload
    };
}
