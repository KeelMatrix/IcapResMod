using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KeelMatrix.IcapResMod;

internal sealed class Endpoint
{
    private const string DnsDots = ".\u3002\uff0e\uff61";
    private const string AsciiIdnPrefix = "xn--";
    private const int MaxDnsWireBytes = 255;
    private const int MaxDnsLabelBytes = 63;
    private static readonly IdnMapping Idn = new();

    internal Endpoint(Uri endpoint, IcapProtocolLimits limits)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        string original = endpoint.OriginalString;
        UseTls = original.StartsWith("icaps://", StringComparison.OrdinalIgnoreCase);
        string scheme = UseTls ? "icaps" : "icap";
        if (!endpoint.IsAbsoluteUri ||
            (!UseTls && !original.StartsWith("icap://", StringComparison.OrdinalIgnoreCase)) ||
            original.AsSpan().IndexOfAnyInRange('\0', ' ') >= 0 ||
            original.AsSpan().ContainsAny('\u007f', '#', '\\'))
            throw Invalid();

        // Registered URI parsers can supply ports and classify hosts differently.
        // Read the written authority before deriving the routing and wire values.
        int start = scheme.Length + 3;
        int authorityEnd = original.IndexOfAny(['/', '?'], start);
        if (authorityEnd < 0)
            authorityEnd = original.Length;
        ReadOnlySpan<char> authority = original.AsSpan(start, authorityEnd - start);
        if (authority.IsEmpty || authority.Contains('@'))
            throw Invalid();

        bool ipv6 = authority[0] == '[';
        ReadOnlySpan<char> host;
        ReadOnlySpan<char> suffix;
        if (ipv6)
        {
            int closing = authority.IndexOf(']');
            ReadOnlySpan<char> literal = closing < 0 ? authority : authority[..closing];
            if (literal.Contains('%'))
                throw new ArgumentException("IPv6 zone identifiers are unsupported.", nameof(endpoint));
            if (closing < 0)
                throw Invalid();

            host = authority[1..closing];
            suffix = authority[(closing + 1)..];
        }
        else
        {
            int colon = authority.IndexOf(':');
            host = colon < 0 ? authority : authority[..colon];
            suffix = colon < 0 ? [] : authority[colon..];
        }

        if (suffix.IsEmpty && !UseTls)
            Port = 1344;
        else if (!suffix.IsEmpty && suffix[0] == ':' &&
            ushort.TryParse(suffix[1..], NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) && port > 0)
            Port = port;
        else
            throw Invalid();

        // Uri may normalize escaped dot segments. Use the original escaped service identifier.
        ReadOnlySpan<char> path = original.AsSpan(authorityEnd);
        string separator = path.IsEmpty || path[0] != '/' ? "/" : "";
        string portSuffix = suffix.IsEmpty ? "" : ":" + Port.ToString(CultureInfo.InvariantCulture);
        int hostBudget = Math.Min(limits.MaxLineBytes, limits.MaxIcapHeaderBytes - 4) -
            RequestFraming.IcapRequestLineSyntaxBytes - scheme.Length - "://".Length -
            portSuffix.Length - (ipv6 ? 2 : 0) - separator.Length - path.Length;
        if (hostBudget <= 0)
            throw Limit();

        ValidatePath(path);
        Host = ReadHost(host, ipv6, hostBudget);
        Authority = (ipv6 ? $"[{Host}]" : Host) + portSuffix;
        Target = $"{scheme}://{Authority}{separator}{path}";
    }

    internal string Host { get; }
    internal int Port { get; }
    internal string Authority { get; }
    internal string Target { get; }
    internal bool UseTls { get; }

    private static string ReadHost(ReadOnlySpan<char> configured, bool ipv6, int hostBudget)
    {
        if (IPAddress.TryParse(configured, out IPAddress? address) &&
            address.AddressFamily == (ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork))
        {
            string literal = address.ToString();
            if (literal.Length > hostBudget)
                throw Limit();
            return literal;
        }
        if (ipv6)
            throw Invalid();

        RequireDnsHostRoom(configured, hostBudget);
        var name = new StringBuilder(Math.Min(hostBudget, MaxDnsWireBytes));
        while (true)
        {
            int dot = configured.IndexOfAny(DnsDots);
            ReadOnlySpan<char> label = dot < 0 ? configured : configured[..dot];
            if (!Ascii.IsValid(label))
                label = ToAsciiLabel(label);
            ValidateDnsLabel(label);
            name.Append(label);
            // On the wire, separators become label-length octets and the root takes one octet.
            if (name.Length + 2 > MaxDnsWireBytes)
                throw Invalid();
            if (dot >= 0)
                name.Append('.');
            if (name.Length > hostBudget)
                throw Limit();

            if (dot < 0 || dot == configured.Length - 1)
                return name.ToString().ToLowerInvariant();
            configured = configured[(dot + 1)..];
        }
    }

    private static string ToAsciiLabel(ReadOnlySpan<char> label)
    {
        string text;
        if (label.IndexOfAnyInRange('\u200e', '\u202e') < 0)
        {
            text = label.ToString();
        }
        else
        {
            // Keep the prior normalization of embedded bidirectional marks, within the same label.
            var visible = new StringBuilder(Math.Min(label.Length, MaxDnsLabelBytes));
            foreach (char c in label)
            {
                if (c is not ('\u200e' or '\u200f' or >= '\u202a' and <= '\u202e'))
                    visible.Append(c);
            }
            text = visible.ToString();
        }

        try { return Idn.GetAscii(text); }
        catch (ArgumentException) { throw Invalid(); }
    }

    private static void ValidateDnsLabel(ReadOnlySpan<char> label)
    {
        if (label.IsEmpty || label.Length > MaxDnsLabelBytes ||
            !char.IsAsciiLetterOrDigit(label[0]) || !char.IsAsciiLetterOrDigit(label[^1]))
            throw Invalid();
        foreach (char c in label)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-')
                throw Invalid();
        }
        if (!label.StartsWith(AsciiIdnPrefix, StringComparison.OrdinalIgnoreCase))
            return;

        // Validate an already-encoded label by checking its Unicode round trip.
        try
        {
            string unicode = Idn.GetUnicode(label.ToString());
            if (!Ascii.IsValid(unicode) && label.Equals(Idn.GetAscii(unicode), StringComparison.OrdinalIgnoreCase))
                return;
        }
        catch (ArgumentException)
        {
            throw Invalid();
        }
        throw Invalid();
    }

    private static void RequireDnsHostRoom(ReadOnlySpan<char> host, int remaining)
    {
        // ASCII labels retain their length. A non-ASCII label can
        // shrink during normalization, but it still needs an octet as well as any separator.
        while (!host.IsEmpty)
        {
            int dot = host.IndexOfAny(DnsDots);
            ReadOnlySpan<char> label = dot < 0 ? host : host[..dot];
            if (label.IsEmpty)
                throw Invalid();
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
