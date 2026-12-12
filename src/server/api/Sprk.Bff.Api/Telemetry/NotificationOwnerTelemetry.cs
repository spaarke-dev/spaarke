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

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    private static readonly Counter<long> OwnerRefusedCounter = Meter.CreateCounter<long>(
        name: OwnerRefusedInstrument,
        unit: "{notice}",
        description: "Count of notices not written because the recipient could not own the outbox row, by producer and reason "
                     + "(owner-read-missing: the recipient's roles hold no Read on sprk_notificationoutbox; team-owner: the target is a team).");

    /// <summary>Counts one refused notice.</summary>
    public static void RecordOwnerRefused(string producer, string reason) =>
        OwnerRefusedCounter.Add(1,
            new KeyValuePair<string, object?>("producer", producer),
            new KeyValuePair<string, object?>("reason", reason));
}
