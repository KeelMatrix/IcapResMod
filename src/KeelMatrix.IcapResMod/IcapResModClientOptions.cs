using System.Security.Cryptography.X509Certificates;

namespace KeelMatrix.IcapResMod;

/// <summary>Limits for one exchange. Defaults are also the maximum permitted metadata limits.</summary>
public sealed class IcapProtocolLimits
{
    /// <summary>Maximum ICAP request or response header block in bytes, including its line, fields and CRLF terminator.</summary>
    public int MaxIcapHeaderBytes { get; init; } = 32 * 1024;
    /// <summary>Maximum ICAP fields.</summary>
    public int MaxIcapHeaderFields { get; init; } = 128;
    /// <summary>Maximum individual encapsulated HTTP header block in bytes, including terminators.</summary>
    public int MaxHttpHeaderBytes { get; init; } = 64 * 1024;
    /// <summary>Maximum fields in each encapsulated HTTP header block.</summary>
    public int MaxHttpHeaderFields { get; init; } = 128;
    /// <summary>Maximum ICAP and HTTP header line length, excluding CRLF.</summary>
    public int MaxLineBytes { get; init; } = 8 * 1024;
    /// <summary>Maximum chunk size line length, excluding CRLF.</summary>
    public int MaxChunkLineBytes { get; init; } = 1024;
    /// <summary>Maximum trailer block in bytes, including its terminator.</summary>
    public int MaxTrailerBytes { get; init; } = 8 * 1024;
    /// <summary>Maximum trailer fields.</summary>
    public int MaxTrailerFields { get; init; } = 32;

    internal void Validate()
    {
        CheckLimit(MaxIcapHeaderBytes, 32 * 1024, nameof(MaxIcapHeaderBytes));
        CheckLimit(MaxIcapHeaderFields, 128, nameof(MaxIcapHeaderFields));
        CheckLimit(MaxHttpHeaderBytes, 64 * 1024, nameof(MaxHttpHeaderBytes));
        CheckLimit(MaxHttpHeaderFields, 128, nameof(MaxHttpHeaderFields));
        CheckLimit(MaxLineBytes, 8 * 1024, nameof(MaxLineBytes));
        CheckLimit(MaxChunkLineBytes, 1024, nameof(MaxChunkLineBytes));
        CheckLimit(MaxTrailerBytes, 8 * 1024, nameof(MaxTrailerBytes));
        CheckLimit(MaxTrailerFields, 32, nameof(MaxTrailerFields));
    }

    internal static void CheckLimit(long value, long maximum, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, maximum, name);
    }
}

/// <summary>Construction-time connection and resource settings.</summary>
public sealed class IcapResModClientOptions
{
    /// <summary>Maximum time for name resolution, TCP connection and TLS negotiation. Defaults to 10 seconds.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Total time budget, including connection and caller stream I/O. Defaults to 120 seconds.</summary>
    public TimeSpan OperationTimeout { get; init; } = TimeSpan.FromSeconds(120);
    /// <summary>Maximum input bytes, from 1 byte to 1 TiB. Defaults to 1 GiB.</summary>
    public long MaxInputBytes { get; init; } = 1L << 30;
    /// <summary>Maximum adapted body bytes, from 1 byte to 1 TiB. Defaults to 1 GiB.</summary>
    public long MaxAdaptedBodyBytes { get; init; } = 1L << 30;
    /// <summary>Optional caller-owned client certificate for ICAPS.</summary>
    /// <remarks>Provide its private key and make any required intermediates available locally. TLS disables issuer downloads.</remarks>
    public X509Certificate2? ClientCertificate { get; init; }
    /// <summary>Metadata limits for requests and responses.</summary>
    public IcapProtocolLimits Limits { get; init; } = new();

    internal void Validate()
    {
        ValidateTimeout(ConnectTimeout, nameof(ConnectTimeout));
        ValidateTimeout(OperationTimeout, nameof(OperationTimeout));
        IcapProtocolLimits.CheckLimit(MaxInputBytes, 1L << 40, nameof(MaxInputBytes));
        IcapProtocolLimits.CheckLimit(MaxAdaptedBodyBytes, 1L << 40, nameof(MaxAdaptedBodyBytes));
        ArgumentNullException.ThrowIfNull(Limits);
        Limits.Validate();
    }

    private static void ValidateTimeout(TimeSpan timeout, string name)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.FromMilliseconds(1), name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(timeout, TimeSpan.FromHours(24), name);
    }
}
