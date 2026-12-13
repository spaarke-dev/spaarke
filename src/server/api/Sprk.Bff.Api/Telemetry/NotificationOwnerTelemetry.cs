using System.Diagnostics.Metrics;

namespace Sprk.Bff.Api.Telemetry;

/// <summary>
/// <c>customMetrics/notification.owner_refused</c> (#4177): a notice that was NOT written because its recipient could not own the
/// outbox row. Each <c>sprk_notificationoutbox</c> row is owned by its recipient (<c>OutboxService.WriteAsync</c>), and Dataverse refuses
/// an owner whose roles hold no Read on the table (0x80040299, "Read Privilege Check For Owner"); the producers swallow every failure
/// so the path that triggered them never fails (NFR-05), which made a refused owner indistinguishable from "nothing to notify".
/// </summary>
/// <remarks>
/// <para>Tags, both closed sets (ADR-015: never an id or free text): <c>producer</c> — one of the <c>Producer*</c> constants of
/// <c>Services/Notifications/NotificationOwnerRefusal.cs</c>; <c>reason</c> — <see cref="ReasonOwnerReadMissing"/> or
/// <see cref="ReasonTeamOwner"/>.</para>
/// <para>App Insights: <c>customMetrics | where name == "notification.owner_refused" | summarize sum(value) by
/// tostring(customDimensions.producer), tostring(customDimensions.reason)</c>. Any sustained nonzero rate means a role that receives
/// notices lacks Read on <c>sprk_notificationoutbox</c> (owner-read-missing), or a communication owned by a team reached the RI action
/// (team-owner).</para>
/// <para><c>notification.recipient_skipped</c> (#4177, owner decision "internal only"): a recipient skipped before any write, tagged the same
/// way: <see cref="ReasonExternalRecipient"/> (no communication notices to external users this release), <see cref="ReasonAccessRefused"/> and
/// <see cref="ReasonAccessUnverified"/> (the per-recipient record access check, fail closed) and <see cref="ReasonOutboxWriteFailed"/> (a write fault that is not the owner refusal). Same meter, so the one <c>AddMeter</c> covers it.</para>
/// <para><b>Component justification (root CLAUDE.md §11).</b> <i>Existing:</i> <see cref="CommunicationTelemetry"/> is a DI instance on
/// the communication pipeline and is not reachable from the Daily Briefing producer; <see cref="OntologyWriterTelemetry"/> counts the
/// ontology writer. <i>Extension:</i> neither fits a counter shared by three producers in two areas, and widening either would make one
/// meter mean two subjects. <i>Cost of doing nothing:</i> a notice lost to a role gap stays a Warning line nobody aggregates (#4177).
/// Static, as <see cref="OntologyWriterTelemetry"/> and <see cref="ComposeSaveTelemetry"/>, so the producers' catch blocks need no new
/// constructor dependency. MUST stay registered in <c>TelemetryModule</c> (<c>metrics.AddMeter(MeterName)</c>): an unregistered meter
/// is silently dropped from the App Insights export.</para>
/// </remarks>
public static class NotificationOwnerTelemetry
{
    /// <summary>Meter name registered in <c>TelemetryModule.AddMeter(...)</c>.</summary>
    public const string MeterName = "Sprk.Bff.Api.Notifications";

    /// <summary>The counter's name.</summary>
    public const string OwnerRefusedInstrument = "notification.owner_refused";

    /// <summary>Dataverse refused the recipient as the outbox row's owner: none of its roles holds Read on the table (0x80040299).</summary>
    public const string ReasonOwnerReadMissing = "owner-read-missing";

    /// <summary>The notice's target is a team, which cannot own a per-user outbox row: refused before anything is written.</summary>
    public const string ReasonTeamOwner = "team-owner";

    /// <summary>The counter of a notice not written because its recipient was skipped before the write (#4177): see <see cref="RecordRecipientSkipped"/>.</summary>
    public const string RecipientSkippedInstrument = "notification.recipient_skipped";

    /// <summary>The recipient is flagged external (<c>systemuser.sprk_isexternal</c> true, or unresolvable, so fail closed): no communication notices to external users this release (owner decision, #4177).</summary>
    public const string ReasonExternalRecipient = "external-recipient";

    /// <summary>The recipient access check answered Refused: the recipient cannot read the thread, or a rule hides it from them.</summary>
    public const string ReasonAccessRefused = "access-refused";

    /// <summary>The recipient access check could not be made (a fault): fail closed, nothing is written.</summary>
    public const string ReasonAccessUnverified = "access-unverified";

    /// <summary>A recipient's outbox write failed for a reason that is not the owner-Read refusal (a fault): that recipient is skipped and the rest still get theirs (#4177).</summary>
    public const string ReasonOutboxWriteFailed = "outbox-write-failed";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> OwnerRefusedCounter = Meter.CreateCounter<long>(
        name: OwnerRefusedInstrument,
        unit: "{notice}",
        description: "Count of notices not written because the recipient could not own the outbox row, by producer and reason "
                     + "(owner-read-missing: the recipient's roles hold no Read on sprk_notificationoutbox; team-owner: the target is a team).");

    private static readonly Counter<long> RecipientSkippedCounter = Meter.CreateCounter<long>(
        name: RecipientSkippedInstrument,
        unit: "{notice}",
        description: "Count of notices not written because the recipient was skipped first, by producer and reason "
                     + "(external-recipient, access-refused, access-unverified, outbox-write-failed).");

    /// <summary>Counts one notice skipped before any write, for a closed-set <paramref name="reason"/> (one of the <c>Reason*</c> constants).</summary>
    public static void RecordRecipientSkipped(string producer, string reason) =>
        RecipientSkippedCounter.Add(1,
            new KeyValuePair<string, object?>("producer", producer),
            new KeyValuePair<string, object?>("reason", reason));

    /// <summary>Counts one refused notice.</summary>
    public static void RecordOwnerRefused(string producer, string reason) =>
        OwnerRefusedCounter.Add(1,
            new KeyValuePair<string, object?>("producer", producer),
            new KeyValuePair<string, object?>("reason", reason));
}
