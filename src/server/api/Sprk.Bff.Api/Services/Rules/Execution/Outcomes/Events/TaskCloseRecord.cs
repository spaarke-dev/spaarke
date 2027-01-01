using System.Globalization;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// One close of a Task by a person (spaarke-rules-engine-r1 task 408b-2): which Task, as what, on which day, by whom, and the id of the close when it has one. Two of them are the same close
/// when they are equal.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>FieldProvenanceEntry</c> on the Task and the document of a close record, which each hold a part in a form of their own.
/// (2) Extension: neither can be compared with the other; <see cref="RecordedTaskOutcome"/> says what to record, without the person. (3) Cost of doing nothing: something recorded for one close
/// is finished for another.
/// </remarks>
/// <param name="TaskId">The Task.</param>
/// <param name="Outcome">The outcome.</param>
/// <param name="ClosedOn">The day of the close.</param>
/// <param name="ClosedBy">The person (<c>systemuser</c>).</param>
/// <param name="CloseId">The id of the close (<see cref="FieldProvenanceEntry.CloseId"/>); null for a close that has none.</param>
internal sealed record TaskCloseRecord(Guid TaskId, ContentCompletionOutcome Outcome, DateOnly ClosedOn, Guid ClosedBy, Guid? CloseId)
{
    /// <summary>What <see cref="Of"/> reads of a Task, with what its verification reads.</summary>
    internal static readonly string[] Columns = EngineRowSeal.With(
        EventStateColumns.StatusCode, EventStateColumns.CompletedDate, EngineEventColumns.CompletionOutcome, EngineEventColumns.FieldProvenance, EngineEventColumns.RunId);

    /// <summary>
    /// The close <paramref name="task"/> has now; null when it is not closed by a person, or that cannot be told. A Task that names a close id was closed in a run of that same id; when its run is
    /// another one the two do not belong together, and nothing is told.
    /// </summary>
    internal static TaskCloseRecord? Of(Entity task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var stored = task.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);
        if (task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value is not { } status || EventStatusCode.IsOpenWork(status)
            || task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value is not { } choice || EngineEventWriter.ClosureStatusFor(choice) != status
            || Enum.GetValues<ContentCompletionOutcome>().Where(o => CompletionOutcomeChoice.Of(o) == choice).ToList() is not [var outcome]
            || ClosureService.StoredCloseDate(task, status) is not { } closedOn
            || FieldProvenance.Read(stored)?.GetValueOrDefault(EngineEventColumns.CompletionOutcome) is not { } entry
            || !string.Equals(entry.Source, nameof(FieldValueSource.Human), StringComparison.Ordinal)
            || !Guid.TryParseExact(entry.ClosedBy, "D", out var person) || person == Guid.Empty)
        {
            return null;
        }

        var closeId = FieldProvenance.CloseIdOf(stored);
        return entry.CloseId is not null && closeId is null || closeId is { } id && !IsRun(task, id) ? null : new TaskCloseRecord(task.Id, outcome, closedOn, person, closeId);
    }

    /// <summary>The status a close with <paramref name="outcome"/> leaves a Task in.</summary>
    internal static int StatusOf(ContentCompletionOutcome outcome) => EngineEventWriter.ClosureStatusFor(CompletionOutcomeChoice.Of(outcome));

    /// <summary>Whether <paramref name="task"/> was last written in the run <paramref name="id"/>.</summary>
    internal static bool IsRun(Entity task, Guid id) =>
        string.Equals(task.GetAttributeValue<string>(EngineEventColumns.RunId), id.ToString("D", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
}
