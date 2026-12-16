namespace KeelMatrix.IcapResMod;

/// <summary>The category of an unsuccessful ICAP exchange.</summary>
public enum IcapFailureKind
{
    /// <summary>Malformed or out-of-sequence protocol data.</summary>
    Protocol,
    /// <summary>A response outside this client's supported protocol.</summary>
    UnsupportedResponse,
    /// <summary>The ICAP service returned a 4xx or 5xx error.</summary>
    Server,
    /// <summary>A connection or network I/O error.</summary>
    Transport,
    /// <summary>TLS authentication or negotiation failed.</summary>
    Tls,
    /// <summary>A body or metadata ceiling was exceeded.</summary>
    Limit,
    /// <summary>The caller's input failed or ended before the declared length.</summary>
    Input,
    /// <summary>The caller's destination failed.</summary>
    Output,
    /// <summary>The connection or total operation deadline elapsed.</summary>
    Timeout
}

/// <summary>The operation stage associated with failure and cancellation.</summary>
public enum IcapExchangeStage
{
    /// <summary>Socket setup, name resolution or TCP connection.</summary>
    Connect,
    /// <summary>TLS negotiation.</summary>
    Tls,
    /// <summary>Sending ICAP and encapsulated HTTP metadata.</summary>
    SendHeaders,
    /// <summary>Reading or writing the preview prefix.</summary>
    SendPreview,
    /// <summary>Reading or writing the main input body.</summary>
    SendBody,
    /// <summary>Reading ICAP and encapsulated HTTP metadata.</summary>
    ReadHeaders,
    /// <summary>Reading chunks or writing adapted bytes.</summary>
    ReadBody
}

/// <summary>An unsuccessful exchange. Any partial output belongs to the caller and is invalid.</summary>
public sealed class IcapExchangeException : IOException
{
    internal IcapExchangeException(IcapFailureKind kind, IcapExchangeStage stage, Progress progress, Exception? inner)
        : base(MessageFor(kind), inner)
    {
        Kind = kind;
        Stage = stage;
        IcapStatusCode = progress.Status;
        InputBytesConsumed = progress.Input;
        AdaptedBodyBytesWritten = progress.Output;
        CountsMayBeLowerBounds = progress.CountsMayBeLowerBounds;
    }

    /// <summary>The category of failure.</summary>
    public IcapFailureKind Kind { get; }
    /// <summary>The stage in which failure was observed.</summary>
    public IcapExchangeStage Stage { get; }
    /// <summary>The ICAP status code when available.</summary>
    public int? IcapStatusCode { get; }
    /// <summary>Bytes reported by completed source reads.</summary>
    public long InputBytesConsumed { get; }
    /// <summary>Bytes written by completed destination writes.</summary>
    public long AdaptedBodyBytesWritten { get; }
    /// <summary>Whether a throwing caller stream may have advanced further than the counts indicate.</summary>
    public bool CountsMayBeLowerBounds { get; }

    private static string MessageFor(IcapFailureKind kind) => kind switch
    {
        IcapFailureKind.Protocol => "The ICAP peer sent invalid or incomplete protocol data.",
        IcapFailureKind.UnsupportedResponse => "The ICAP peer sent an unsupported response.",
        IcapFailureKind.Server => "The ICAP service returned an error status.",
        IcapFailureKind.Transport => "The ICAP connection or network I/O failed.",
        IcapFailureKind.Tls => "ICAPS authentication or negotiation failed.",
        IcapFailureKind.Limit => "The ICAP exchange exceeded a configured limit.",
        IcapFailureKind.Input => "Reading the ICAP exchange input failed.",
        IcapFailureKind.Output => "Writing the adapted response failed.",
        IcapFailureKind.Timeout => "The ICAP exchange reached its deadline.",
        _ => "The ICAP exchange failed."
    };
}

/// <summary>A canceled exchange with the original caller token and observed progress.</summary>
public sealed class IcapExchangeCanceledException : OperationCanceledException
{
    internal IcapExchangeCanceledException(IcapExchangeStage stage, Progress progress, CancellationToken token)
        : base("The ICAP exchange was canceled.", token)
    {
        Stage = stage;
        IcapStatusCode = progress.Status;
        InputBytesConsumed = progress.Input;
        AdaptedBodyBytesWritten = progress.Output;
        CountsMayBeLowerBounds = progress.CountsMayBeLowerBounds;
    }

    /// <summary>The last observed exchange stage.</summary>
    public IcapExchangeStage Stage { get; }
    /// <summary>The ICAP status code when available.</summary>
    public int? IcapStatusCode { get; }
    /// <summary>Bytes reported by completed source reads.</summary>
    public long InputBytesConsumed { get; }
    /// <summary>Bytes written by completed destination writes.</summary>
    public long AdaptedBodyBytesWritten { get; }
    /// <summary>Whether a throwing caller stream may have advanced further than the counts indicate.</summary>
    public bool CountsMayBeLowerBounds { get; }
}

internal sealed class Progress
{
    internal long Input;
    internal long Output;
    internal int? Status;
    internal bool CountsMayBeLowerBounds;
    internal IcapExchangeStage Stage;
}

internal sealed class ExchangeFault(IcapFailureKind kind, IcapExchangeStage stage, Exception? inner = null)
    : Exception("The ICAP exchange failed.", inner)
{
    internal IcapFailureKind Kind { get; } = kind;
    internal IcapExchangeStage Stage { get; } = stage;
}
