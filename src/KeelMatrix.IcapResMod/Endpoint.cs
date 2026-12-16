using System.Globalization;

namespace KeelMatrix.IcapResMod;

internal sealed class Endpoint
{
    internal Endpoint(Uri endpoint, IcapProtocolLimits limits)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("icap" or "icaps") ||
            endpoint.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            throw Invalid();

        string original = endpoint.OriginalString;
        if (!original.StartsWith(endpoint.Scheme + "://", StringComparison.OrdinalIgnoreCase) ||
            original.AsSpan().IndexOfAnyInRange('\0', ' ') >= 0 ||
            original.Contains('\u007f', StringComparison.Ordinal) ||
            original.Contains('#', StringComparison.Ordinal) || original.Contains('\\', StringComparison.Ordinal))
            throw Invalid();

        int start = endpoint.Scheme.Length + 3;
        int authorityEnd = original.IndexOfAny(['/', '?'], start);
        if (authorityEnd < 0)
            authorityEnd = original.Length;
        ReadOnlySpan<char> authority = original.AsSpan(start, authorityEnd - start);
        if (authority.Length == 0 || authority.Contains('@') ||
            authority[^1] == ':')
            throw Invalid();

        UseTls = endpoint.Scheme == "icaps";
        Port = endpoint.Port;
        if (Port == -1 && !UseTls)
            Port = 1344;
        if (Port <= 0)
            throw Invalid();

        Host = endpoint.IdnHost;
        string hostField = endpoint.HostNameType == UriHostNameType.IPv6 ? $"[{Host}]" : Host;
        Authority = endpoint.Port == -1 ? hostField : $"{hostField}:{Port.ToString(CultureInfo.InvariantCulture)}";

        // Uri may normalize escaped dot segments. Use the original escaped service identifier.
        ReadOnlySpan<char> path = original.AsSpan(authorityEnd);
        string separator = path.IsEmpty || path[0] != '/' ? "/" : "";
        const int requestLineSyntaxLength = 17;
        long lineLength = requestLineSyntaxLength + 3L + endpoint.Scheme.Length + Authority.Length +
            separator.Length + path.Length;
        if (lineLength > limits.MaxLineBytes || lineLength > limits.MaxIcapHeaderBytes - 4)
            throw new ArgumentException("The ICAP service request line exceeds configured byte limits.", nameof(endpoint));
        ValidatePath(path);
        Target = $"{endpoint.Scheme}://{Authority}{separator}{path}";
    }

    internal string Host { get; }
    internal int Port { get; }
    internal string Authority { get; }
    internal string Target { get; }
    internal bool UseTls { get; }

    private static void ValidatePath(ReadOnlySpan<char> path)
    {
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c == '%')
            {
                if (i + 2 >= path.Length ||
                    !byte.TryParse(path.Slice(i + 1, 2), NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out byte octet) ||
                    octet is < 32 or 127)
                    throw Invalid();
                i += 2;
            }
            else if (!char.IsAsciiLetterOrDigit(c) && !"-._~!$&'()*+,;=:@/?[]".Contains(c, StringComparison.Ordinal))
            {
                throw Invalid();
            }
        }
    }

    private static ArgumentException Invalid() =>
        new("Use an absolute ICAP or ICAPS endpoint with an escaped service path and a host. ICAPS requires an explicit port.", "endpoint");
}
