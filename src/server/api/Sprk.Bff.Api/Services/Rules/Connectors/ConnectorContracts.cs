using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

// The shape every office connector speaks (spaarke-rules-engine-r1 task 502; task 503 TSDR reuses it). Plain records, no Sprk.Connect
// dependency (owner decision for 502): a connector supplies a fetch and a mapping to ConnectorPoller, so it can move to Connect later.

/// <summary>A right an office connector watches.</summary>
/// <param name="RightId">The <c>sprk_ipright</c>.</param>
/// <param name="Number">The normalised office number the connector asks about. Client data: never logged.</param>
/// <param name="IpType">The right's IP type, for the signal map's scope.</param>
/// <param name="FilingTypeCode">The right's filing-type code, for the signal map's scope.</param>
/// <param name="SharedNumber">Another watched right holds the same number: the match is weak and a person decides.</param>
internal sealed record WatchedAsset(Guid RightId, string Number, ContentIpType? IpType, string? FilingTypeCode, bool SharedNumber);

/// <summary>One office event: its code and the office's date of it.</summary>
internal sealed record OfficeEvent(string Code, DateOnly Date);

/// <summary>How one request to an office ended.</summary>
internal enum ConnectorFetchState
{
    /// <summary>Answered; <see cref="ConnectorFetch.Events"/> holds what could be read.</summary>
    Ok,

    /// <summary>The office holds no record for the number (an unpublished application, for example).</summary>
    NoRecord,

    /// <summary>429: the office asks the caller to slow down.</summary>
    RateLimited,

    /// <summary>No request can be made with this key (missing, unusable or refused). The run stops.</summary>
    KeyRefused,

    /// <summary>A server, transport or response-shape failure.</summary>
    Failed,
}

/// <summary>The answer to one request.</summary>
/// <param name="State">How it ended.</param>
/// <param name="Events">The events read.</param>
/// <param name="Malformed">Items left out because a required field was missing or unreadable.</param>
/// <param name="RetryAfter">The wait the office asked for, when it named one (429).</param>
/// <param name="Code">A stable code for a failure. Never a response body or an exception message.</param>
internal sealed record ConnectorFetch(
    ConnectorFetchState State, IReadOnlyList<OfficeEvent> Events, int Malformed = 0, TimeSpan? RetryAfter = null, string? Code = null)
{
    internal static ConnectorFetch Of(ConnectorFetchState state, string? code = null, TimeSpan? retryAfter = null) =>
        new(state, [], 0, retryAfter, code);
}

/// <summary>A connector's limits for one run. All come from options; none is an office's published quota.</summary>
/// <param name="MaxRequestsPerRun">Requests per run; the rest of the rights wait for the next run.</param>
/// <param name="MinRetryDelay">The wait after a 429 that names none.</param>
/// <param name="MaxInlineRetryWait">The longest wait spent inside a run; a longer one ends the run and is honoured by the next.</param>
/// <param name="InitialLookbackDays">How far back the first poll of a right reads.</param>
/// <param name="MaxConsecutiveFailures">Failed requests in a row that end the run.</param>
internal sealed record ConnectorLimits(
    int MaxRequestsPerRun, TimeSpan MinRetryDelay, TimeSpan MaxInlineRetryWait, int InitialLookbackDays, int MaxConsecutiveFailures);

/// <summary>The counts of one run. Ids, counts and codes only (ADR-015).</summary>
internal sealed class ConnectorPollSummary
{
    private const int MaxUnmappedCodes = 50;
    private readonly SortedSet<string> _unmappedCodes = new(StringComparer.Ordinal);

    public int Watched { get; set; }

    public int Requests { get; set; }

    public int Polled { get; set; }

    public int NoRecord { get; set; }

    public int Failed { get; set; }

    public int Events { get; set; }

    public int Created { get; set; }

    public int Merged { get; set; }

    public int Unchanged { get; set; }

    public int Unmapped { get; set; }

    public int BeforeWindow { get; set; }

    public int Refused { get; set; }

    public int Malformed { get; set; }

    /// <summary>Why the run ended before every right was polled (<see cref="ConnectorPoller"/> codes), or null.</summary>
    public string? StopCode { get; set; }

    /// <summary>The distinct office codes the signal map did not place (the office's public codes), for content curation.</summary>
    public IReadOnlyCollection<string> UnmappedCodes => _unmappedCodes;

    /// <summary>A run that stopped at its request bound, or waits out a delay, is healthy; anything lost or left unread is not.</summary>
    public bool Success => StopCode is null or ConnectorPoller.RequestLimitCode or ConnectorPoller.WaitingCode
        && Failed == 0 && Malformed == 0 && Refused == 0;

    internal void AddUnmapped(string code)
    {
        Unmapped++;
        if (_unmappedCodes.Count < MaxUnmappedCodes)
            _unmappedCodes.Add(code);
    }
}
