using System.Text;

namespace KeelMatrix.IcapResMod;

internal static partial class RequestFraming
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
