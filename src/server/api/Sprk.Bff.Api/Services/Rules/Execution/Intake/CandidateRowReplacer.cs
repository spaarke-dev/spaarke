using System.Data;
using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>How a candidate row's replace ended.</summary>
internal enum CandidateReplaceOutcome
{
    /// <summary>The columns were written.</summary>
    Replaced,

    /// <summary>The row changed since it was read. Nothing was written.</summary>
    Changed,

    /// <summary>The row is gone. Nothing was written.</summary>
    Gone,
}

/// <summary>
/// The one update of a docket candidate's row (spaarke-rules-engine-r1 task 500b): its payload, and the state and band columns that repeat it for lists. With a
/// finished payload it also sets <c>sprk_candidatefinished</c> to Yes, in the same update; it never sets it to No. It writes those columns, of a row
/// <see cref="CandidateRow.Check"/> gave, and only when the row still has the version it was read with. It creates nothing.
/// </summary>
/// <remarks>
/// <b>The register.</b> The write that finishes a candidate closes its register entry in the same transaction (<see cref="RunRecorder.CandidateCompletionAsync"/>).
/// An entry that cannot take part (none, changed, not readable) does not hold the candidate up: the row is then written alone and
/// <see cref="CandidateRegisterCheck"/> closes the entry.
/// </remarks>
internal sealed class CandidateRowReplacer
{
    private readonly IGenericEntityService _dataverse;
    private readonly RunRecorder _register;

    public CandidateRowReplacer(IGenericEntityService dataverse, RunRecorder register)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _register = register ?? throw new ArgumentNullException(nameof(register));
    }

    /// <summary>Stores <paramref name="next"/> over <paramref name="row"/>. The id, the right and the first key are the row's own.</summary>
    internal async Task<CandidateReplaceOutcome> ReplaceAsync(CandidateRow row, DocketCandidate next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(next);
        if (next.Id != row.EventId || next.RightId != row.Candidate.RightId
            || !string.Equals(CandidateRow.FirstKeyOf(next), row.FirstKey, StringComparison.Ordinal))
        {
            throw new ArgumentException("A candidate keeps its id, its right and the key it was created with.", nameof(next));
        }

        if (row.Candidate.IsFinished && !next.IsFinished)
            throw new ArgumentException("A finished candidate stays finished.", nameof(next));

        var fields = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [EngineEventColumns.CandidatePayload] = CandidatePayload.SerializeStored(next),
            [EngineEventColumns.ConfirmationState] = new OptionSetValue((int)next.State),
            [EngineEventColumns.ConfidenceBand] = new OptionSetValue((int)next.ShownBand),
        };
        if (next.IsFinished)
            fields[EngineEventColumns.CandidateFinished] = true;
        var completion = next.IsFinished && !row.Candidate.IsFinished ? await _register.CandidateCompletionAsync(row.EventId, ct).ConfigureAwait(false) : null;
        try
        {
            if (completion is null || !await WriteBothAsync(row, fields, completion, ct).ConfigureAwait(false))
                await _dataverse.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, row.EventId, row.RowVersion, fields, ct).ConfigureAwait(false);
            return CandidateReplaceOutcome.Replaced;
        }
        catch (Exception ex) when (ex is DBConcurrencyException || DataverseConcurrencyFault.IsVersionMismatch(ex))
        {
            return CandidateReplaceOutcome.Changed;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return CandidateReplaceOutcome.Gone;
        }
    }

    /// <summary>
    /// The row and its register entry in one transaction, each at the version it was read with; false when nothing was written and the row's own update was not
    /// the reason. The row's own failure, and an outcome that is not known, are thrown.
    /// </summary>
    private async Task<bool> WriteBothAsync(CandidateRow row, Dictionary<string, object> fields, UpdateRequest completion, CancellationToken ct)
    {
        var update = DataverseServiceClientImpl.BuildBulkUpdateTransaction(
            EngineEventColumns.Table, [(row.EventId, fields)], [long.Parse(row.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture)]).Requests[0];
        try
        {
            await _dataverse.ExecuteTransactionAsync([update, completion], ct).ConfigureAwait(false);
            return true;
        }
        catch (DataverseTransactionException ex) when (ex is { OutcomeUnknown: false, FailedRequestIndex: not 0 })
        {
            return false;
        }
    }
}
