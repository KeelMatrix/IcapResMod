using System.Globalization;
using System.Text;

namespace KeelMatrix.IcapResMod;

internal sealed class Endpoint
{
    private const string DnsDots = ".\u3002\uff0e\uff61";

    internal Endpoint(Uri endpoint, IcapProtocolLimits limits)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("icap" or "icaps"))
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

        if (authority[0] == '[')
        {
            // Uri.IdnHost retains the zone, including any escapes. Reject it in the
            // original authority before Uri normalizes the host or copies the zone.
            if (authority.Contains('%'))
                throw new ArgumentException("IPv6 zone identifiers are unsupported.", nameof(endpoint));
            if (!authority.Contains(']'))
                throw Invalid();
        }

        UriHostNameType hostType = endpoint.HostNameType;
        if (hostType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            throw Invalid();
        UseTls = endpoint.Scheme == "icaps";
        int explicitPort = endpoint.Port;
        Port = explicitPort == -1 && !UseTls ? 1344 : explicitPort;
        if (Port <= 0)
            throw Invalid();

        // Uri may normalize escaped dot segments. Use the original escaped service identifier.
        ReadOnlySpan<char> path = original.AsSpan(authorityEnd);
        string separator = path.IsEmpty || path[0] != '/' ? "/" : "";
        string portSuffix = explicitPort == -1 ? "" : ":" + Port.ToString(CultureInfo.InvariantCulture);
        bool ipv6 = hostType == UriHostNameType.IPv6;
        int hostBudget = Math.Min(limits.MaxLineBytes, limits.MaxIcapHeaderBytes - 4) -
            RequestFraming.IcapRequestLineSyntaxBytes - endpoint.Scheme.Length - "://".Length -
            portSuffix.Length - (ipv6 ? 2 : 0) - separator.Length - path.Length;
        if (hostBudget <= 0)
            throw Limit();

        bool hasRootDot = false;
        if (hostType == UriHostNameType.Dns)
        {
            int colon = authority.IndexOf(':');
            ReadOnlySpan<char> dnsHost = colon < 0 ? authority : authority[..colon];
            RequireDnsHostRoom(dnsHost, hostBudget);
            hasRootDot = DnsDots.Contains(dnsHost[^1]);
        }
        ValidatePath(path);

        // IdnHost can expand IDN labels. All remaining target components are already ASCII.
        try
        {
            Host = endpoint.IdnHost;
        }
        catch (UriFormatException)
        {
            throw Invalid();
        }
        if (!Ascii.IsValid(Host))
            throw Invalid();
        if (Host.Length > hostBudget)
            throw Limit();
        // IDN conversion can erase a label made entirely of ignored characters.
        // Accept a final root dot only when it comes from a configured separator.
        if (hostType == UriHostNameType.Dns &&
            (Uri.CheckHostName(Host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) ||
             hasRootDot != Host.EndsWith('.')))
            throw Invalid();
        Authority = (ipv6 ? $"[{Host}]" : Host) + portSuffix;
        Target = $"{endpoint.Scheme}://{Authority}{separator}{path}";
    }

    internal string Host { get; }
    internal int Port { get; }
    internal string Authority { get; }
    internal string Target { get; }
    internal bool UseTls { get; }

    private static void RequireDnsHostRoom(ReadOnlySpan<char> host, int remaining)
    {
        // Uri bounds each DNS label. ASCII labels retain their length. A non-ASCII label can
        // shrink during normalization, but it still needs an octet as well as any separator.
        while (!host.IsEmpty)
        {
            int dot = host.IndexOfAny(DnsDots);
            ReadOnlySpan<char> label = dot < 0 ? host : host[..dot];
            remaining -= Ascii.IsValid(label) ? label.Length : 1;
            if (dot < 0)
                break;
            if (--remaining < 0)
                throw Limit();
            host = host[(dot + 1)..];
        }
        if (remaining < 0)
            throw Limit();
    }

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
        new("Use an absolute ICAP or ICAPS endpoint with a valid host and an escaped service path. ICAPS requires an explicit port.", "endpoint");

    private static ArgumentException Limit() =>
        new("The ICAP service request line exceeds configured byte limits.", "endpoint");
}
