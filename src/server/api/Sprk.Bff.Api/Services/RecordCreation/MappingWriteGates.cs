using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.RecordCreation;

// field-mapping-server-write-path-r1 task 032b-1 (design notes/task-032-design.md §5.3, notes/task-032b-design.md §10): the
// app-only mapping write gates, MOVED unchanged out of RecordCreationService.Repair.cs so a second app-only writer (032b-2's
// invoice step) reuses them instead of re-implementing them (UAC-r2 Q-U5: "reuse, not a re-implementation"). Repair calls them
// through thin private wrappers that keep its log lines and its outcomes; one copy, no mode, no new input.
// Data-onboarding task 015 slice 4d-4: the pure rules (the copy decision, the target fit, the copyable source columns) live in
// Spaarke.Dataverse.FieldMapping, which the bulk load reads too. What stays here is the I/O around them and the names callers use.

/// <summary>
/// Review F1-e (ii), belt and braces over the owner gate: whether a mapping source's data may be copied into a row, decided
/// app-only from the source's own secure status (moved from Repair's <c>SourceMayBeCopiedAsync</c>, task 032b-1).
/// </summary>
internal static class MappingSourceCopyGate
{
    /// <summary>The source's owner did not come back in the read.</summary>
    internal const string ReasonSourceOwnerMissing = MappingSourceCopyRule.ReasonSourceOwnerMissing;

    /// <summary>A team owns the source (or a flagged source meets a team-owned row), the Secure Record business unit exists, and
    /// its Secure Record owner team is missing.</summary>
    internal const string ReasonSecureTeamMissing = MappingSourceCopyRule.ReasonSecureTeamMissing;

    /// <summary>As <see cref="ReasonSecureTeamMissing"/>, with the Secure Record owner team ambiguous.</summary>
    internal const string ReasonSecureTeamAmbiguous = MappingSourceCopyRule.ReasonSecureTeamAmbiguous;

    /// <summary>A fault while deciding (the exception is <see cref="MappingSourceCopyDecision.Fault"/>).</summary>
    internal const string ReasonFault = MappingSourceCopyRule.ReasonFault;

    /// <summary>The source columns the gate reads to tell whether the source may be copied (review F1-e (ii)).</summary>
    internal static IEnumerable<string> SourceGateColumns(string sourceTable) =>
        MappingSourceCopyRule.SourceColumns(SecureChildLineage.IsRoot(sourceTable));

    /// <summary>
    /// Whether the source's data may be copied into the row. Not when the source is a secure-flagged root whose flag is not an
    /// explicit <c>false</c> (empty reads as flagged), or is owned by the Secure Record owner team, unless the row is owned by
    /// that Secure team. Anything that cannot be told — an owner that did not come back, a fault deciding the team, or (review
    /// pass 3) a Secure Record owner team that is set up but missing or ambiguous when a team owns the source — is
    /// <see cref="MappingSourceCopyVerdict.Unknown"/> (fail closed). Task 022 fix round 6: in an environment with no Secure
    /// Record setup (no Secure Record business unit: <paramref name="secureOwnerTeam"/> answers <c>(null, null)</c>) no team
    /// can own a secure record, so the source's flag alone decides: a flagged source is secure and no row is isolated with
    /// it; an unflagged source is not secure. Cancellation is rethrown. The decision is the shared
    /// <see cref="MappingSourceCopyRule.Decide"/>; this method asks the team when it is needed, and turns a fault into an answer.
    /// </summary>
    /// <param name="sourceTable">The source's table.</param>
    /// <param name="read">The source row, read with at least <see cref="SourceGateColumns"/>.</param>
    /// <param name="rowOwner">The owner of the row the data would be copied into, or <c>null</c>.</param>
    /// <param name="secureOwnerTeam">The Secure Record owner team
    /// (<c>SecureChildShareSynchronizer.ResolveSecureOwnerTeamForCopyGateAsync</c>): the id; <c>(null, null)</c> when this
    /// environment has no Secure Record business unit; <c>(null, refusal)</c> when it is set up and the team cannot be told
    /// (<c>SecureChildShareSynchronizer.SecureOwnerTeamNotFoundRefusal</c> for a missing team).</param>
    /// <param name="ct">Cancellation.</param>
    internal static async Task<MappingSourceCopyDecision> DecideAsync(
        string sourceTable,
        Entity read,
        EntityReference? rowOwner,
        Func<CancellationToken, Task<(Guid? TeamId, string? Refusal)>> secureOwnerTeam,
        CancellationToken ct)
    {
        try
        {
            var isSecureRoot = SecureChildLineage.IsRoot(sourceTable);
            SecureOwnerTeamAnswer? team = MappingSourceCopyRule.NeedsSecureOwnerTeam(isSecureRoot, read, rowOwner)
                ? TeamAnswerOf(await secureOwnerTeam(ct).ConfigureAwait(false))
                : null;
            return MappingSourceCopyRule.Decide(isSecureRoot, read, rowOwner, team);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return MappingSourceCopyDecision.Unknown(ReasonFault, ex);
        }
    }

    /// <summary>
    /// Review pass 3, task 022 fix round 6: the team read in the shared rule's words. A Secure Record owner team that is set up but
    /// missing, ambiguous or unreadable cannot tell a Secure-team owner from any other, so the rule fails closed on it. An environment
    /// with no Secure Record setup at all (<c>(null, null)</c>) has no team that can own a secure record: the flag alone decides.
    /// </summary>
    private static SecureOwnerTeamAnswer TeamAnswerOf((Guid? TeamId, string? Refusal) resolved) => resolved switch
    {
        { TeamId: { } known } => new SecureOwnerTeamAnswer(SecureOwnerTeamState.Known, known),
        { Refusal: null } => new SecureOwnerTeamAnswer(SecureOwnerTeamState.NotSetUp),
        { Refusal: SecureChildShareSynchronizer.SecureOwnerTeamNotFoundRefusal } => new SecureOwnerTeamAnswer(SecureOwnerTeamState.Missing),
        _ => new SecureOwnerTeamAnswer(SecureOwnerTeamState.Ambiguous),
    };
}

/// <summary>
/// Whether a mapped value fits a column of a row that is UPDATED (task 052a): the shared <see cref="MappedValueFit.Check"/>, whose
/// refusals are <see cref="RecordRepairReason"/>'s codes.
/// </summary>
internal static class MappedTargetFit
{
    /// <summary>The mapped <paramref name="value"/> as the SDK writes it to <paramref name="column"/> in an update, or why it is not
    /// written.</summary>
    internal static (string? Refusal, object? Value) Check(
        IReadOnlyDictionary<string, ColumnMetadata> columns, string column, object value) =>
        MappedValueFit.Check(columns, column, value, MappedValueOperation.Update);
}

/// <summary>A table's column metadata read: <see cref="Columns"/>, or <c>null</c> with the <see cref="Fault"/> (a failed read)
/// or without one (an empty answer, which cannot be told from a failed read).</summary>
internal sealed record MappingColumnMetadataRead(IReadOnlyDictionary<string, ColumnMetadata>? Columns, Exception? Fault);

/// <summary>
/// Column metadata for an app-only mapping (task 052a; moved from Repair's <c>ColumnMetadataForRepairAsync</c> and
/// <c>SourceColumnsRepairMayCopyAsync</c>, task 032b-1): read per call, never cached; a field-secured source column is never
/// read nor copied; metadata that cannot be read, comes back empty, or does not say maps nothing (UAC-r2 condition 1).
/// </summary>
internal static class MappingColumnMetadata
{
    /// <summary>
    /// <paramref name="table"/>'s column metadata, read app-only (<see cref="IGenericEntityService.GetColumnMetadataAsync"/>),
    /// or no columns when it faulted or came back empty. Cancellation is rethrown.
    /// </summary>
    internal static async Task<MappingColumnMetadataRead> ReadAsync(IGenericEntityService entities, string table, CancellationToken ct)
    {
        try
        {
            var columns = await entities.GetColumnMetadataAsync(table, ct).ConfigureAwait(false);
            return new MappingColumnMetadataRead(columns is { Count: > 0 } ? columns : null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new MappingColumnMetadataRead(null, ex);
        }
    }

    /// <summary>
    /// The mapped source columns a system-principal mapping may read and copy (owner decision 2026-10-21, field security option 1):
    /// with no caller to mask the source against (#2188), every column the source's metadata states is field-secured is left out,
    /// and so is a column the table does not have. <see cref="MappingCopyableSourceColumns.Copyable"/> is <c>null</c> when the
    /// metadata does not say whether a mapped column is secured (fail closed).
    /// </summary>
    internal static MappingCopyableSourceColumns CopyableSourceColumns(
        IReadOnlyDictionary<string, ColumnMetadata> columns, IEnumerable<string> mappedSourceColumns) =>
        MappingColumnRules.CopyableSourceColumns(columns, mappedSourceColumns);
}
