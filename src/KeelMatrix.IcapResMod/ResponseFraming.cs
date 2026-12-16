namespace KeelMatrix.IcapResMod;

internal sealed record ResponseHead(int Status, IcapHeaders Fields, string? Encapsulated);

internal sealed class ResponseFraming(WireReader reader, IcapProtocolLimits limits, Progress progress)
{
    internal async ValueTask<ResponseHead> ReadHeadAsync(CancellationToken token)
    {
        string line = await reader.ReadLineAsync(limits.MaxLineBytes, limits.MaxIcapHeaderBytes, token)
            .ConfigureAwait(false);
        if (!line.StartsWith("ICAP/1.0 ", StringComparison.Ordinal) || line.Length < 13 ||
            line[12] != ' ' || !WireSyntax.TryDecimal(line.AsSpan(9, 3), out long code) ||
            code is < 100 or > 599 || !WireSyntax.IsFieldValue(line.AsSpan(13)))
            throw reader.Fail();

        progress.Status = (int)code;
        var (fields, _) = await reader.ReadFieldsAsync(
            limits.MaxIcapHeaderBytes - line.Length - 2, limits.MaxIcapHeaderFields, token).ConfigureAwait(false);

        string? encapsulated = Single(fields, "Encapsulated");
        if (fields.Any(field => IsLengthField(field.Name) || NameEquals(field.Name, "Trailer") ||
                                NameEquals(field.Name, "Upgrade")))
            throw reader.Fail();
        return new ResponseHead((int)code, fields, encapsulated);
    }

    internal void RequireSupportedStatus(ResponseHead head, bool allow204)
    {
        if (head.Status is >= 400 and <= 599)
            throw reader.Fail(IcapFailureKind.Server);
        if (head.Status == 204 && allow204)
        {
            RequireNoBody(head.Encapsulated);
            return;
        }

        if (head.Status != 200)
            throw reader.Fail(head.Status is 100 or 204 ? IcapFailureKind.Protocol : IcapFailureKind.UnsupportedResponse);
    }

    internal void RequireNoBody(string? encapsulated)
    {
        if (encapsulated is not null)
        {
            var (name, offset) = Section(encapsulated);
            if (!NameEquals(name, "null-body") || offset != 0)
                throw reader.Fail();
        }
    }

    internal bool ReadOptionsLayout(ResponseHead head)
    {
        if (head.Encapsulated is null)
            throw reader.Fail();

        var (name, offset) = Section(head.Encapsulated);
        bool hasBody = NameEquals(name, "opt-body");
        string? bodyType = Single(head.Fields, "Opt-Body-Type");
        if (offset != 0 || (!hasBody && !NameEquals(name, "null-body")) ||
            (bodyType is not null && (!hasBody || !WireSyntax.IsToken(bodyType))))
            throw reader.Fail();
        return hasBody;
    }

    internal (int? HeaderBytes, bool HasBody) ReadAdaptedLayout(string? encapsulated)
    {
        if (encapsulated is null)
            throw reader.Fail();
        string[] sections = encapsulated.Split(',');
        if (sections.Length is < 1 or > 2)
            throw reader.Fail();

        var (first, firstOffset) = Section(sections[0]);
        if (firstOffset != 0)
            throw reader.Fail();

        if (sections.Length == 1)
            return (null, IsResponseBody(first));

        var (last, headerBytes) = Section(sections[1]);
        if (!NameEquals(first, "res-hdr") || headerBytes <= 0)
            throw reader.Fail();
        if (headerBytes > limits.MaxHttpHeaderBytes)
            throw reader.Fail(IcapFailureKind.Limit);

        return ((int)headerBytes, IsResponseBody(last));
    }

    private bool IsResponseBody(string name)
    {
        if (NameEquals(name, "res-body"))
            return true;
        if (NameEquals(name, "null-body"))
            return false;
        throw reader.Fail();
    }

    private (string Name, long Offset) Section(string section)
    {
        int equals = section.IndexOf('=', StringComparison.Ordinal);
        if (equals < 1 || !WireSyntax.TryDecimal(WireSyntax.TrimOws(section[(equals + 1)..]), out long offset))
            throw reader.Fail();
        return (WireSyntax.TrimOws(section[..equals]), offset);
    }

    internal string? Single(IcapHeaders fields, string name)
    {
        string? result = null;
        foreach (string value in fields.GetValues(name))
        {
            if (result is not null)
                throw reader.Fail();
            result = value;
        }
        return result;
    }

    internal string[] Tokens(IcapHeaders headers, string name, bool required)
    {
        var values = headers.GetValues(name).SelectMany(value => value.Split(','))
            .Select(WireSyntax.TrimOws).ToArray();
        if ((required && values.Length == 0) || values.Any(value => !WireSyntax.IsToken(value)))
            throw reader.Fail();
        return values;
    }

    internal async ValueTask<(IcapHeaders Trailers, long Total)> ReadChunksAsync(
        Stream? destination, long maximum, CancellationToken token, long? expectedLength = null)
    {
        reader.Stage = IcapExchangeStage.ReadBody;
        long total = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            string line = await reader.ReadLineAsync(limits.MaxChunkLineBytes, int.MaxValue, token)
                .ConfigureAwait(false);
            long size = ParseChunkLine(line);
            if (size == 0)
                break;
            if (size > maximum - total)
                throw reader.Fail(IcapFailureKind.Limit);

            if (expectedLength is long expected && size > expected - total)
                throw reader.Fail();

            long remaining = size;
            while (remaining != 0)
            {
                var part = await reader.TakeAsync((int)Math.Min(remaining, 64 * 1024), token).ConfigureAwait(false);
                if (destination is not null)
                {
                    try
                    {
                        await destination.WriteAsync(part, token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        progress.CountsMayBeLowerBounds = true;
                        throw new ExchangeFault(IcapFailureKind.Output, reader.Stage, ex);
                    }
                    progress.Output += part.Length;
                }
                remaining -= part.Length;
            }

            total += size;
            await reader.RequireCrLfAsync(token).ConfigureAwait(false);
        }

        var (trailers, _) = await reader.ReadFieldsAsync(limits.MaxTrailerBytes, limits.MaxTrailerFields, token)
            .ConfigureAwait(false);
        if (trailers.Any(field => IsLengthField(field.Name) || IsHopByHop(field.Name) ||
                                  NameEquals(field.Name, "Encapsulated") || NameEquals(field.Name, "Preview") ||
                                  NameEquals(field.Name, "Allow") || NameEquals(field.Name, "Host") ||
                                  NameEquals(field.Name, "use-original-body")))
            throw reader.Fail();
        return (trailers, total);
    }

    private long ParseChunkLine(string line)
    {
        int pos = 0;
        long size = 0;
        while (pos < line.Length && char.IsAsciiHexDigit(line[pos]))
        {
            char c = line[pos++];
            int digit = c <= '9' ? c - '0' : (c | 32) - 'a' + 10;
            if (size > (long.MaxValue - digit) / 16)
                throw reader.Fail();
            size = size * 16 + digit;
        }
        if (pos == 0)
            throw reader.Fail();

        while (pos < line.Length)
        {
            SkipOws(line, ref pos);
            if (pos == line.Length || line[pos++] != ';')
                throw reader.Fail();
            SkipOws(line, ref pos);
            int start = pos;
            while (pos < line.Length && WireSyntax.IsTokenChar(line[pos]))
                pos++;
            if (start == pos)
                throw reader.Fail();
            if (line.AsSpan(start, pos - start).Equals("use-original-body", StringComparison.OrdinalIgnoreCase))
                throw reader.Fail(IcapFailureKind.UnsupportedResponse);

            int endOfName = pos;
            SkipOws(line, ref pos);
            if (pos < line.Length && line[pos] == '=')
            {
                pos++;
                SkipOws(line, ref pos);
                ReadExtensionValue(line, ref pos);
            }
            else
            {
                pos = endOfName;
            }
        }
        return size;
    }

    private void ReadExtensionValue(string line, ref int pos)
    {
        if (pos < line.Length && line[pos] == '"')
        {
            pos++;
            while (pos < line.Length)
            {
                char c = line[pos++];
                if (c == '"')
                    return;
                if (c == '\\')
                {
                    if (pos == line.Length)
                        throw reader.Fail();
                    c = line[pos++];
                }
                if ((c < ' ' && c != '\t') || c == '\u007f')
                    throw reader.Fail();
            }
            throw reader.Fail();
        }

        int start = pos;
        while (pos < line.Length && WireSyntax.IsTokenChar(line[pos]))
            pos++;
        if (start == pos)
            throw reader.Fail();
    }

    private static void SkipOws(string line, ref int pos)
    {
        while (pos < line.Length && line[pos] is ' ' or '\t')
            pos++;
    }

    internal static bool NameEquals(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    internal static bool IsLengthField(string name) => NameEquals(name, "Content-Length") ||
        NameEquals(name, "Transfer-Encoding");

    internal static bool IsHopByHop(string name) =>
        name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("TE", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Trailer", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase);
}
