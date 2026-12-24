using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Access;

namespace Sprk.Bff.Api.Services.Dataverse.FieldMapping;

/// <summary>Where a resolved mapping source came from (FR-03).</summary>
internal enum MappingSourceOrigin
{
    /// <summary>No source: nothing was named and the row is filed under no parent. A silent no-op.</summary>
    None,

    /// <summary>The caller named the source (<c>mappingSource</c>: entity + id).</summary>
    Explicit,

    /// <summary>Inferred from the row's ADR-024 regarding pair.</summary>
    RegardingPair,

    /// <summary>Inferred from the row's single typed parent lookup.</summary>
    TypedParent,

    /// <summary>Something was named but no one source can be told from it: no source, with a warning.</summary>
    Undetermined,
}

/// <summary>The resolver's answer: the source (or none), where it came from, and at most one warning.</summary>
internal sealed record MappingSourceResolution(MappingSource? Source, MappingSourceOrigin Origin, string? Warning);

/// <summary>
/// field-mapping-server-write-path-r1 task 003 (FR-03) — which record a new row inherits its mapped fields from.
/// </summary>
/// <remarks>
/// <para><b>Precedence</b> (spec FR-03, owner Q7, ADR-024):</para>
/// <list type="number">
/// <item>The explicit <c>mappingSource</c> (entity + id) when the caller names one. It always wins; a half-named or malformed
/// one is <see cref="MappingSourceOrigin.Undetermined"/>, never a cue to infer some other record.</item>
/// <item>Else the ADR-024 regarding pair (<see cref="SecureRootInheritance.PairIdColumn"/> +
/// <see cref="SecureRootInheritance.PairTypeColumn"/>). With a type, the record-type catalog names its table; without one,
/// only a typed parent lookup of the row with the same id says what it names (the regarding builders' shape). A pair that
/// names nothing that can be told is <see cref="MappingSourceOrigin.Undetermined"/> — it never falls through to a typed
/// lookup that may name a different record.</item>
/// <item>Else the row's single typed parent lookup — the filed-under parents as
/// <see cref="RecordOwnershipContext.ParentsOf(IEnumerable{KeyValuePair{string, object}}, string?)"/> defines them (the
/// same lookups the owner rule reads; citations excluded). Several distinct parents are
/// <see cref="MappingSourceOrigin.Undetermined"/>; none is <see cref="MappingSourceOrigin.None"/>.</item>
/// </list>
/// <para><b>Decided from the payload and the catalog only</b> — never from the record the source names — so no answer here
/// depends on whether that record exists or whom it is visible to. Read authorization on the source is
/// <see cref="MappingSourceReadProbe.ReadAsync"/>'s, after this. Every warning is one constant that echoes no caller value.
/// Never throws except a cancellation of <c>ct</c>.</para>
/// <para>ADR-010: static, no DI registration, no interface. The catalog read is the owner's (a delegate), so this stays
/// free of I/O.</para>
/// <para>Data-onboarding task 015 slice 4d-4: the precedence is the shared <see cref="MappingSourcePrecedence"/>, which also tells a
/// failed catalog read (<see cref="MappingSourceAnswerKind.Undecided"/>) from a source that cannot be told
/// (<see cref="MappingSourceAnswerKind.Unclear"/>). Both are <see cref="MappingSourceOrigin.Undetermined"/> here.</para>
/// </remarks>
internal static class MappingSourceResolver
{
    /// <summary>The ONE warning for "something was named, but no single source can be told from it". Echoes nothing.</summary>
    internal const string SourceUndeterminedWarning =
        "The record to copy fields from could not be determined, so no fields were copied.";

    private static readonly MappingSourceResolution NoSource = new(null, MappingSourceOrigin.None, null);

    private static readonly MappingSourceResolution Undetermined =
        new(null, MappingSourceOrigin.Undetermined, SourceUndeterminedWarning);

    /// <summary>Resolve the mapping source of a <paramref name="table"/> row being created.</summary>
    /// <param name="table">The new row's table (logical name) — it scopes which lookups cite rather than file.</param>
    /// <param name="explicitEntityLogicalName">The caller's <c>mappingSource</c> entity, if any.</param>
    /// <param name="explicitRecordId">The caller's <c>mappingSource</c> id, if any.</param>
    /// <param name="fields">The CALLER's payload as SDK attributes (lookups as <see cref="EntityReference"/>, the pair id as
    /// text), before any mapped value is merged in.</param>
    /// <param name="recordTypeTable">The record-type catalog read: the table (<c>sprk_recordlogicalname</c>) a
    /// <c>sprk_recordtype_ref</c> id names, or <see langword="null"/>. A throw is read as "cannot be told".</param>
    /// <param name="ct">Cancellation.</param>
    internal static async Task<MappingSourceResolution> ResolveAsync(
        string table,
        string? explicitEntityLogicalName,
        Guid? explicitRecordId,
        IEnumerable<KeyValuePair<string, object>> fields,
        Func<Guid, CancellationToken, Task<string?>> recordTypeTable,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(recordTypeTable);

        var row = fields as IReadOnlyCollection<KeyValuePair<string, object>> ?? fields.ToArray();
        var recordType = MappingSourcePrecedence.RecordTypeToRead(explicitEntityLogicalName, explicitRecordId, row) is { } typeId
            ? await ReadRecordTypeAsync(typeId, recordTypeTable, ct).ConfigureAwait(false)
            : (RecordTypeAnswer?)null;
        var parents = RecordOwnershipContext.ParentsOf(row, table)
            .Select(p => new MappingSourceRecord(p.EntityLogicalName, p.RecordId))
            .ToArray();

        var answer = MappingSourcePrecedence.Decide(explicitEntityLogicalName, explicitRecordId, row, parents, recordType);
        return answer.Kind switch
        {
            MappingSourceAnswerKind.None => NoSource,
            MappingSourceAnswerKind.Explicit => Resolved(answer, MappingSourceOrigin.Explicit),
            MappingSourceAnswerKind.RegardingPair => Resolved(answer, MappingSourceOrigin.RegardingPair),
            MappingSourceAnswerKind.TypedParent => Resolved(answer, MappingSourceOrigin.TypedParent),
            _ => Undetermined,
        };
    }

    private static MappingSourceResolution Resolved(MappingSourceAnswer answer, MappingSourceOrigin origin) =>
        answer.Source is { } source
            ? new MappingSourceResolution(new MappingSource(source.Table, source.RecordId), origin, null)
            : Undetermined;

    /// <summary>The catalog read as the shared rule takes it: a throw is a fault. A cancellation of <paramref name="ct"/> is rethrown.</summary>
    private static async Task<RecordTypeAnswer> ReadRecordTypeAsync(
        Guid typeId, Func<Guid, CancellationToken, Task<string?>> recordTypeTable, CancellationToken ct)
    {
        try
        {
            return new RecordTypeAnswer(await recordTypeTable(typeId, ct).ConfigureAwait(false), Faulted: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return RecordTypeAnswer.Fault;
        }
    }
}
