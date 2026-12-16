using System.Globalization;

namespace KeelMatrix.IcapResMod;

internal sealed class Endpoint
{
    internal Endpoint(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("icap" or "icaps") ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            throw Invalid();

        string original = uri.OriginalString;
        if (!original.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase) ||
            original.AsSpan().IndexOfAnyInRange('\0', ' ') >= 0 ||
            original.Contains('\u007f', StringComparison.Ordinal) ||
            original.Contains('#', StringComparison.Ordinal) || original.Contains('\\', StringComparison.Ordinal))
            throw Invalid();

        int start = uri.Scheme.Length + 3;
        int authorityEnd = original.IndexOfAny(['/', '?'], start);
        if (authorityEnd < 0)
            authorityEnd = original.Length;
        string authority = original[start..authorityEnd];
        if (authority.Length == 0 || authority.Contains('@', StringComparison.Ordinal) ||
            authority.EndsWith(':'))
            throw Invalid();

        UseTls = uri.Scheme == "icaps";
        Port = uri.Port;
        if (Port == -1 && !UseTls)
            Port = 1344;
        if (Port <= 0)
            throw Invalid();

        Host = uri.IdnHost;
        string hostField = uri.HostNameType == UriHostNameType.IPv6 ? $"[{Host}]" : Host;
        Authority = uri.Port == -1 ? hostField : $"{hostField}:{Port.ToString(CultureInfo.InvariantCulture)}";

        // Uri may normalize escaped dot segments. Use the original escaped service identifier.
        string path = original[authorityEnd..];
        if (!path.StartsWith('/'))
            path = "/" + path;
        ValidatePath(path);
        Target = $"{uri.Scheme}://{Authority}{path}";
    }

    internal string Host { get; }
    internal int Port { get; }
    internal string Authority { get; }
    internal string Target { get; }
    internal bool UseTls { get; }

    private static void ValidatePath(string path)
    {
        for (int i = 0; i < path.Length; i++)
        {
            char c = path[i];
            if (c == '%')
            {
                if (i + 2 >= path.Length ||
                    !byte.TryParse(path.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier,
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
