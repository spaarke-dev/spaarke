using System.Security.Cryptography;
using System.Text;
using Spaarke.Rules.Model;

namespace Sprk.Bff.Api.Services.Rules.Connectors;

// The shape every office connector speaks (spaarke-rules-engine-r1 tasks 502 ODP and 503 TSDR). Plain records, no Sprk.Connect
// dependency (owner decision for 502): a connector supplies a fetch and a mapping to ConnectorPoller, so it can move to Connect later.

/// <summary>A right an office connector watches.</summary>
/// <param name="RightId">The <c>sprk_ipright</c>.</param>
/// <param name="Number">The normalised office number the connector asks about. Client data: never logged.</param>
/// <param name="IpType">The right's IP type, for the signal map's scope.</param>
/// <param name="FilingTypeCode">The right's filing-type code, for the signal map's scope.</param>
/// <param name="SharedNumber">Another watched right holds the same number: the match is weak and a person decides.</param>
internal sealed record WatchedAsset(Guid RightId, string Number, ContentIpType? IpType, string? FilingTypeCode, bool SharedNumber)
{
    /// <summary>
    /// The number as a hash: how a cursor knows which number it was kept for. It takes the right in, so two rights with one number do not show
    /// the same value. Client data like the number: never logged or shown.
    /// </summary>
    internal string NumberHash =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{RightId:N}|{Number}")).AsSpan(0, 8));

    /// <summary>
    /// The right together with the number asked about, without the number itself: what source references are kept under. A right whose number
    /// is corrected gets another one, so an event of the earlier number is not taken for one of the new number.
    /// </summary>
    internal string FeedKey => $"{RightId:N}.{NumberHash}";
}

/// <summary>One office event.</summary>
/// <param name="Code">The office's code of it.</param>
/// <param name="Date">The office's date of it.</param>
/// <param name="Wording">The office's wording of it, when the feed's signal map goes by it. Not logged: an office can put a proceeding's number in it.</param>
internal sealed record OfficeEvent(string Code, DateOnly Date, string? Wording = null)
{
    /// <summary>
    /// The event within its right's history: <c>code|yyyyMMdd</c>, and a hash of the wording when there is one (an office gives two events of
    /// one day the same code).
    /// </summary>
    internal string Key => Wording is null
        ? FormattableString.Invariant($"{Code}|{Date:yyyyMMdd}")
        : FormattableString.Invariant($"{Code}|{Date:yyyyMMdd}|{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Wording)).AsSpan(0, 8))}");
}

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
/// <param name="MaxConsecutiveFailures">Rights in a row that cannot be read, mapped or stored that end the run.</param>
/// <param name="MaxRunTime">No further right is started after this; kept well under the scheduler's own run limit.</param>
/// <param name="MinRequestInterval">The least time between the start of two requests, which the connector's client waits before it sends.</param>
internal sealed record ConnectorLimits(
    int MaxRequestsPerRun, TimeSpan MinRetryDelay, TimeSpan MaxInlineRetryWait, int InitialLookbackDays, int MaxConsecutiveFailures,
    TimeSpan MaxRunTime, TimeSpan MinRequestInterval);

/// <summary>The counts of one run. Ids, counts and codes only (ADR-015).</summary>
internal sealed class ConnectorPollSummary
{
    private const int MaxUnmappedCodes = 50;
    private readonly SortedSet<string> _unmappedCodes = new(StringComparer.Ordinal);

    public int Watched { get; set; }

    /// <summary>Watched rights not asked about: secure, Restricted or not determined, or no longer as first read when their turn came. Not in
    /// <see cref="Watched"/>.</summary>
    public int LeftOut { get; set; }

    public int Requests { get; set; }

    public int Polled { get; set; }

    public int NoRecord { get; set; }

    public int Failed { get; set; }

    /// <summary>Rights whose events the candidate store could not take; their cursors did not move.</summary>
    public int NotStored { get; set; }

    public int Events { get; set; }

    public int Created { get; set; }

    public int Merged { get; set; }

    public int Unchanged { get; set; }

    public int Unmapped { get; set; }

    public int BeforeWindow { get; set; }

    /// <summary>Events of a right's corrected number that joined a candidate a person had already dismissed, or changed to another key, on the
    /// earlier number's account. Counted in the run in which they joined, and in each later one in which nobody could be told of them yet.</summary>
    public int DecidedForEarlierNumber { get; set; }

    /// <summary>Those of <see cref="DecidedForEarlierNumber"/> of which nobody was told, and which no docketing administrator sees either. The next run offers them again.</summary>
    public int NobodyTold { get; set; }

    public int Refused { get; set; }

    public int Malformed { get; set; }

    /// <summary>Why the run ended early or did not succeed (<see cref="ConnectorPoller"/> codes), or null.</summary>
    public string? StopCode { get; set; }

    /// <summary>The distinct office codes the signal map did not place (the office's public codes), for content curation.</summary>
    public IReadOnlyCollection<string> UnmappedCodes => _unmappedCodes;

    /// <summary>A run that stopped at its request or time bound, or waits out a delay, is healthy; anything lost or left unread is not.</summary>
    public bool Success => StopCode is null or ConnectorPoller.RequestLimitCode or ConnectorPoller.TimeLimitCode or ConnectorPoller.WaitingCode
        && Failed == 0 && NotStored == 0 && Malformed == 0 && Refused == 0 && DecidedForEarlierNumber == 0;

    /// <summary>Records that the secure check could not be made for some rights. A healthy stop gives way to it; a fault's code stays.</summary>
    internal void RecordCheckFailed()
    {
        if (StopCode is null or ConnectorPoller.RequestLimitCode or ConnectorPoller.TimeLimitCode or ConnectorPoller.WaitingCode)
            StopCode = ConnectorPoller.SecureCheckFailedCode;
    }

    internal void AddUnmapped(string code)
    {
        Unmapped++;
        if (_unmappedCodes.Count < MaxUnmappedCodes)
            _unmappedCodes.Add(code);
    }
}
