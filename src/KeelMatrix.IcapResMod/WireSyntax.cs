namespace KeelMatrix.IcapResMod;

internal static class WireSyntax
{
    internal static bool IsToken(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
            return false;

        foreach (char c in value)
            if (!IsTokenChar(c))
                return false;

        return true;
    }

    internal static bool IsTokenChar(char c) =>
        char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_\u0060|~".Contains(c, StringComparison.Ordinal);

    internal static bool IsFieldValue(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
            if ((c < ' ' && c != '\t') || c is '\u007f' or > '\u00ff')
                return false;

        return true;
    }

    internal static bool TryDecimal(ReadOnlySpan<char> value, out long result)
    {
        result = 0;
        if (value.IsEmpty)
            return false;

        foreach (char c in value)
        {
            int digit = c - '0';
            if (digit is < 0 or > 9 || result > (long.MaxValue - digit) / 10)
                return false;
            result = result * 10 + digit;
        }

        return true;
    }

    internal static string TrimOws(string value) => value.Trim(' ', '\t');
}
