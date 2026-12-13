using NodaTime;
using Spaarke.Rules.Calendars;

namespace Spaarke.Rules.Dates;

/// <summary>
/// What a <c>notificationFiction</c> step did, as structured data on its trace step (<see cref="DateTraceStep.Fiction"/>): the
/// fiction entry the document date selected and the days it added. The explanation renderer (task 112) reads this, not the text.
/// </summary>
public sealed class NotificationFictionTrace
{
    internal NotificationFictionTrace(string calendarId, NotificationFiction fiction, LocalDate documentDate, LocalDate? receivedDate, int? daysAfterDocument, int addedDays)
    {
        CalendarId = calendarId;
        Code = fiction.Code;
        Kind = fiction.Kind;
        Days = fiction.Days;
        ThresholdDays = fiction.ThresholdDays;
        SourceRef = fiction.SourceRef;
        DocumentDate = documentDate;
        ReceivedDate = receivedDate;
        DaysAfterDocument = daysAfterDocument;
        AddedDays = addedDays;
    }

    /// <summary>The calendar that defines the fiction.</summary>
    public string CalendarId { get; }

    /// <summary>The fiction code (<c>EPO.R126</c>).</summary>
    public string Code { get; }

    /// <summary>The kind of the entry the document date selected.</summary>
    public NotificationFictionKind Kind { get; }

    /// <summary>The entry's fixed days (plus-days kind); otherwise null.</summary>
    public int? Days { get; }

    /// <summary>The entry's threshold (excess kind); otherwise null.</summary>
    public int? ThresholdDays { get; }

    /// <summary>The source id of the entry in its calendar.</summary>
    public string SourceRef { get; }

    /// <summary>The document date that selected the entry.</summary>
    public LocalDate DocumentDate { get; }

    /// <summary>The receipt date (excess kind); otherwise null.</summary>
    public LocalDate? ReceivedDate { get; }

    /// <summary>Days from the document date to receipt (excess kind); otherwise null.</summary>
    public int? DaysAfterDocument { get; }

    /// <summary>The days the step added to the date: the fixed days, or the excess over the threshold (0 when none).</summary>
    public int AddedDays { get; }
}
