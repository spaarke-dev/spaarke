namespace Sprk.Bff.Api.Services.Monitoring;

/// <summary>The body of the Don't Monitor route. A value the server decides (the person, the table, the record) has no member here.</summary>
/// <param name="DontMonitor">True to set the flag, false to clear it.</param>
/// <param name="Reason">Why: 10 to 500 characters. Stored in the Decision Record.</param>
/// <param name="RequestId">An id the client chooses for this decision and sends again when it repeats the request.</param>
/// <param name="Confirm">For a clear that was answered with <c>MONITORING_CONFIRMATION_REQUIRED</c>: the <c>confirm</c> of that answer.</param>
public sealed record DontMonitorRequest(bool? DontMonitor, string? Reason, Guid? RequestId, DontMonitorConfirmation? Confirm = null);

/// <summary>What a person has to know before a flag is cleared.</summary>
/// <param name="WillRaise">How many Signals rise at most once the record is monitored again.</param>
/// <param name="Refused">How many conditions could not be taken as the starting point, and rise as soon as they can.</param>
/// <param name="PassedOver">The codes of the policies that could not be judged, as far as the person may read them.</param>
/// <param name="PassedOverOthers">How many more could not be judged.</param>
public sealed record DontMonitorConfirmation(int WillRaise, int Refused, IReadOnlyList<string>? PassedOver, int PassedOverOthers)
{
    internal bool IsNeeded => WillRaise > 0 || Refused > 0 || PassedOver is { Count: > 0 } || PassedOverOthers > 0;

    internal bool Says(DontMonitorConfirmation other) =>
        WillRaise == other.WillRaise && Refused == other.Refused && PassedOverOthers == other.PassedOverOthers
        && (PassedOver ?? []).ToHashSet(StringComparer.Ordinal).SetEquals(other.PassedOver ?? []);
}

/// <summary>The 200 of the Don't Monitor route.</summary>
/// <param name="DontMonitor">The value the request decided.</param>
/// <param name="Changed">Whether this call changed the flag; null when that cannot be told.</param>
/// <param name="DecisionRecordId">The Decision Record that holds the decision.</param>
/// <param name="Baselined">For a clear that this call made: how many Signals stand as baselined when the flag was cleared; earlier ones count
/// too. Null when the flag was found off; the Decision Record has the count of a pass that ran.</param>
/// <param name="PastDue">As <paramref name="Baselined"/>: how many of them are items past their due date, for a person to check.</param>
public sealed record DontMonitorResponse(bool DontMonitor, bool? Changed, Guid DecisionRecordId, int? Baselined = null, int? PastDue = null);

/// <summary>How a Don't Monitor request ended.</summary>
public enum DontMonitorStatus
{
    /// <summary>A question was not answered, or a write could not be told; the default, so that nothing is allowed by omission.</summary>
    Unavailable = 0,
    Ok,
    RecordNotFound,
    WriteRequired,
    AdminRequired,
    RequestIdUsed,
    DecisionRefused,

    /// <summary>No Decision Record can be filed about the record, because the record is filed under nothing.</summary>
    RecordUnfiled,

    /// <summary>No Decision Record can be filed about the record, because the record it belongs to is not filed.</summary>
    ParentUnfiled,
    BaselineBusy,
    BaselineFailed,
    ConfirmationRequired,

    /// <summary>The record changed while the request ran: its flag write met another row version, and no Decision Record was written.</summary>
    RecordChanged,

    /// <summary>The flag was changed, and its Decision Record could not be written.</summary>
    DecisionNotRecorded,
}

/// <summary>The end of a request: with <see cref="DontMonitorStatus.Ok"/> the response, with
/// <see cref="DontMonitorStatus.ConfirmationRequired"/> what to confirm.</summary>
public sealed record DontMonitorResult(
    DontMonitorStatus Status, DontMonitorResponse? Response = null, DontMonitorConfirmation? Confirm = null, int? PastDue = null);

/// <summary>The baseline of one flagged record (<see cref="Signals.SignalBaseline.BaselineRecordAsync"/>): a delegate, so that the order of a clear
/// is tested without the Signal evaluation.</summary>
public delegate Task<Signals.SignalBaselineResult> RecordBaseline(string table, Guid id, CancellationToken ct);
