using System.Globalization;
using System.Text.Json;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;

namespace Sprk.Bff.Api.Services.RecordCreation;

/// <summary>
/// Task 014 (field-mapping-server-write-path-r1, spec FR-06 steps 3 to 5, FR-08, NFR-01): field mapping applied INSIDE the
/// create, and the caller checks run on the merged payload.
/// </summary>
/// <remarks>
/// <para><b>Step 3 — fill-only, from a source the caller may read.</b> The source is resolved
/// (<see cref="MappingSourceResolver"/>: the explicit <c>mappingSource</c>, else the regarding pair, else the single typed
/// parent), the profile is read (keyed by the two TABLES only), the caller is probed for Read on the source BEFORE it is
/// read (<see cref="MappingSourceReadProbe"/>), and <see cref="CreateTimeFieldMapping.ApplyFillOnly"/> fills only what the
/// caller did not supply, with the table's Money columns from its metadata (DI-001 / #2124). A missing, denied or unreadable
/// source is ONE outcome — nothing mapped, one warning, never a refusal — so it is not an existence oracle. What the rules
/// wrote is the ORIGIN set (<c>mappedColumns</c>): every other column is the caller's. Each mapped value is checked against
/// the column it targets (exists, takes a value on create, of a type that fits) before it is merged; one that does not fit
/// is dropped with a warning rather than failing the create at Dataverse.</para>
/// <para><b>Step 4 — one merged item.</b> The caller's item and the mapped values are mapped together as the caller
/// (<see cref="DataverseWriteItemMapper.MapAsync"/>), so every mapped lookup has its entity set (ebilling-r1's review of
/// 013, item 2) and the body binds it by the table's own navigation property.</para>
/// <para><b>Step 5 — the merged payload, by origin</b> (owner decision 2026-10-19; FR-08 amendment 2026-10-20). The
/// caller's own values are asked first, alone, exactly as with no mapping: a failure refuses unchanged, a fault propagates.
/// Then the merged row is asked whole. If that fails or faults, the CALLER's values — together with every mapped FILING lookup
/// (<see cref="IsFilingLookup(string, DataverseWriteItemMapper.MappedLookup)"/>), which files the row as a caller's lookup would — are asked: a failure refuses with the
/// unchanged uniform outcome, and a fault propagates (refused, NFR-01). Task 064 (owner 2026-10-27 4b/4c): an ORDINARY value
/// mapped from the record the caller's row is filed under is then written without the caller's checks
/// (<see cref="MayCopyWithoutCallerChecks"/>). Every other mapped value — from another source, an adapter's default, or a
/// BFF-owned invariant column (<see cref="IsCopyInvariantColumn"/>) — is asked on its own: one that fails AppendTo, Append or
/// field security, or whose check faults, is dropped with a warning and never written. The row as it will be written, less
/// the values copied without the caller's checks, is asked whole once more; a failure then is no single value's, so it
/// refuses. Task 065: a value from a field-secured source column reaches step 5 only from the filing parent (step 3 drops it
/// from any other source, <see cref="FieldSecuredSourceRule.Split"/>). With nothing mapped, step 5 is the one check it was
/// (task 013), unchanged.</para>
/// <para><b>ADR-008 path A:</b> every check is <see cref="CallerWriteAuthorization"/>'s, unchanged, asked here. <b>ADR-010:</b>
/// no registration — the collaborators are static or the service's own. <b>ADR-019:</b> every warning is a
/// <see cref="RecordCreationWarning"/> with a stable code, the column when there is one, and no source id, name or value.</para>
/// </remarks>
internal sealed partial class RecordCreationService
{
    /// <summary>The Office create's words for a profile that could not be read (its <c>ApplyFieldMappingsAsync</c>).</summary>
    internal const string MappingConfigurationUnreadable =
        "Field-mapping configuration could not be read, so no fields were copied from the related record.";

    /// <summary>The words for a mapping step that faulted: nothing was mapped, the caller's row is still created.</summary>
    internal const string MappingFaulted =
        "Fields could not be copied from the related record, so none were; the record was created with the values you gave.";

    /// <summary>The words for a target table whose column metadata could not be read as the caller.</summary>
    internal const string MappingTargetUnreadable =
        "The new record's columns could not be read, so no fields were copied from the related record.";

    /// <summary>Why a mapped value was not written (<see cref="Dropped"/>): words for the caller, never the value.</summary>
    private const string NoSuchColumn = "the new record has no such column that can be set when it is created";
    private const string CannotTakeValue = "the column cannot take the mapped value";
    private const string DateBehaviourUnknown = "how the column stores a date could not be read";
    private const string CouldNotBeChecked = "it could not be checked";
    private const string NotPermitted = "you do not have permission to set it";
    private const string NotUsable = "it was not found, or you do not have permission to use it";

    /// <summary>Task 064 (owner 2026-10-27 boundary 3; task 065: a source that is not the filing parent): why a value copied
    /// from a field-secured source column is not written.</summary>
    internal const string SourceColumnFieldSecured = FieldSecuredSourceRule.NotCopiedReason;

    /// <summary>Task 064: the words when whether the source's columns are field-secured could not be read: nothing is mapped
    /// (task 065: from a source that is not the filing parent).</summary>
    internal const string MappingSourceColumnsUnreadable =
        "The related record's columns could not be checked, so no fields were copied from it.";

    private static readonly IReadOnlyDictionary<string, JsonElement> NoMappedValues = new Dictionary<string, JsonElement>();

    private static readonly IReadOnlyDictionary<string, TargetAttribute> NoAttributes =
        new Dictionary<string, TargetAttribute>(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex LogicalNamePattern = new(@"^[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// What step 3 (or step 5) produced: the item the next steps read, and each mapped column's value as the create's item
    /// value — the origin set (its keys). Or a refusal.
    /// </summary>
    private sealed record MappingStep(
        DataverseWriteItemMapper.MappedItem? Item, IReadOnlyDictionary<string, JsonElement> Values, RecordCreationRefusal? Refusal)
    {
        /// <summary>Task 022 fix round 2: the source the values were mapped from and its app-only gate read, for the check before
        /// the create (<see cref="EnforceMappingSourceOwnerAsync"/>). Set whenever a value was mapped.</summary>
        public MappedSourceGate? Gate { get; init; }

        /// <summary>Task 064: the values were mapped from the record the caller's own row is filed under, by table and id
        /// (<see cref="SourceIsCallersFilingRecordAsync"/>), so step 5 may write an ordinary one without the caller's checks
        /// (<see cref="MayCopyWithoutCallerChecks"/>).</summary>
        public bool FromFilingParent { get; init; }

        /// <summary>#4315 (uac-r2 ruling): the columns Copy rules filled from the record the caller's row is filed under (by table
        /// and id), and no other kind of rule targets. Empty when the source is any other record. Only such a value of the row's own
        /// Access Permission is inherited (<see cref="OwnAccessPermissionMapped"/>); every other one is the row's own.</summary>
        public IReadOnlySet<string> CopiedFromFilingParent { get; init; } = NoDefaultColumns;

        /// <summary>Task 064c: how many mapped values step 5 wrote without the caller's checks (for the step trace).</summary>
        public int CopiedWithoutCallerChecks { get; init; }

        /// <summary>
        /// DEF-31: the source is the family a right is filed under, and these are the columns it gave no value that landed, but that are
        /// recorded all the same (<see cref="FamilyValuesNotFilled"/>). <c>null</c>: the source is anything else, and nothing is recorded.
        /// </summary>
        public IReadOnlyList<IpFamilyValues.Candidate>? FamilyValues { get; init; }

        /// <summary>
        /// DEF-31: the family's values may be copied to any right: it is not secure, and its Access Permission was read as not Restricted. When it
        /// is not so, only a mapped value that is still in the row says that they may be copied to this one.
        /// </summary>
        public bool FamilyIsOpen { get; init; }

        public static MappingStep Unmapped(DataverseWriteItemMapper.MappedItem caller) => new(caller, NoMappedValues, null);

        public static MappingStep Refused(RecordCreationRefusal refusal) => new(null, NoMappedValues, refusal);
    }

    /// <summary>One target column as the table's metadata declares it (read as the caller).</summary>
    private sealed record TargetAttribute(string Type, bool ValidForCreate);

    /// <summary>A mapping source's table and its app-only read, holding at least <see cref="MappingSourceCopyGate.SourceGateColumns"/>.
    /// Task 022b (review K2): with no read, the table may be unknown (<see langword="null"/>); it is never the target's.</summary>
    private sealed record MappedSourceGate(string? SourceTable, Entity? Read);

    /// <summary>The words for a secure source whose fields are not copied (step 3): the create is neither secure from creation
    /// nor filed by the caller under that source.</summary>
    internal const string MappingSourceSecureNotMapped =
        "Some fields weren't copied from the related record because it is secure. A secure record's fields are copied only " +
        "into a record that is secure from creation or filed under it.";

    /// <summary>The words for mapped values removed before the create: the row is not owned by the source's secure owner.</summary>
    internal const string MappingSourceSecureStripped =
        "Some fields weren't copied from the related record because it is secure. A secure record's fields are copied only " +
        "into a record its secure owner owns.";

    /// <summary>Task 022 fix round 4: the words for a source whose fields are not copied because whether it is secure could
    /// not be told (the copy gate's <see cref="MappingSourceCopyVerdict.Unknown"/>), at step 3 or before the create. Never
    /// "because it is secure".</summary>
    internal const string MappingSourceUndeterminedNotMapped =
        "No fields were copied from the related record because it could not be checked whether it is secure. Try again later.";

    /// <summary>Task 022b: the words for mapped values removed before the create because the source's access is Restricted and
    /// the new record is not Restricted once created.</summary>
    internal const string MappingSourceRestrictedStripped =
        "Some fields weren't copied from the related record because its access is Restricted. A Restricted record's fields " +
        "are copied only into a record that is Restricted when it is created.";

    /// <summary>Task 022b: the words when the source's access could not be read, or whether the new record is Restricted could
    /// not be told. Never "because its access is Restricted".</summary>
    internal const string MappingSourceRestrictedUndetermined =
        "No fields were copied from the related record because it could not be checked whether they may be copied into this " +
        "record. Try again later.";

    /// <summary>
    /// True for a lookup of <paramref name="table"/> that FILES the row under a record (FR-08 amendment, owner 2026-10-20,
    /// unified-access-control-r2 condition c): a lineage lookup (<see cref="SecureChildLineage"/>), an ownership-parent
    /// lookup (<see cref="RecordReparent.FilingParentOf"/>), or a work assignment's or project's filing column
    /// (<see cref="SecureRootInheritance.FilingColumnsOf"/>). A MAPPED one is checked as the caller's own: AppendTo it fails
    /// refuses, never drops — dropping it would file the row somewhere other than where its source says.
    /// </summary>
    internal static bool IsFilingLookup(string table, string column) =>
        IsChildFilingLookup(table, column)
        || (SecureRootInheritance.Inherits(table) && SecureRootInheritance.FilingColumnsOf(table).Contains(column));

    /// <summary>
    /// Task 014 fix round 3 (UAC-r2 review, F-B; closes review K-5): <see cref="IsFilingLookup(string, string)"/>'s column
    /// lists, OR the owner decision's own test (<see cref="FilesUnderOwnershipParent"/>) — so every lookup step 7 files the row
    /// under is a filing lookup here too, whatever its column (e.g. <c>sprk_workassignment.sprk_regardingcommunication</c>,
    /// which no list names). A union, not a replacement: a lineage lookup that is no ownership parent (a message's thread)
    /// stays a filing lookup, as before.
    /// </summary>
    internal static bool IsFilingLookup(string table, DataverseWriteItemMapper.MappedLookup lookup) =>
        IsFilingLookup(table, lookup.Column) || FilesUnderOwnershipParent(table, lookup);

    /// <summary>
    /// Whether the owner decision (step 7, <see cref="OwnedChildWrite.ParentsOf"/>) files a row of <paramref name="table"/>
    /// under <paramref name="lookup"/>'s record: a lookup to an ownership-parent table that does not merely cite it. Asked of
    /// <see cref="OwnedChildWrite.ParentsOf"/> itself, never a copy of its predicate, so the two cannot drift.
    /// </summary>
    private static bool FilesUnderOwnershipParent(string table, DataverseWriteItemMapper.MappedLookup lookup) =>
        OwnedChildWrite.ParentsOf(table, new DataverseWriteItemMapper.MappedItem("{}", [lookup.Column]) { Lookups = [lookup] })
            .Count > 0;

    /// <summary>A child's lineage or ownership-parent lookup (the K-2 guard's set; see <see cref="ServerSetFilingColumn"/>).</summary>
    private static bool IsChildFilingLookup(string table, string column) =>
        (SecureChildLineage.Children.TryGetValue(table, out var lineage) && lineage.Lookups.ContainsKey(column))
        || RecordReparent.FilingParentOf(table, column) is not null;

    /// <summary>
    /// UAC-r2's review of 013 (K-2): a lookup the SERVER set costs no AppendTo at step 5
    /// (<see cref="RecordCreationRequest.ServerSetLookupColumns"/>), so a lineage or ownership-parent lookup must never be one
    /// — it would file the row under a record nobody asked about. The first such column, or <c>null</c>. Fix round 3 (F-B):
    /// on any table other than a work assignment or project, a server-set lookup of <paramref name="item"/> that the owner
    /// decision files the row under (<see cref="FilesUnderOwnershipParent"/>) is refused too, whatever its column. A work
    /// assignment's or project's own filing lookup is not refused here: <see cref="ServerSetRootFilingLookups"/> has it asked
    /// AppendTo, as the caller, at step 6 before the plan (refused in the plan's own not-found shape, which task 013's
    /// secure-parent test pins). Server-set columns are never mapped (<see cref="ProtectedFromMapping"/>), so the caller's
    /// item and the merged one carry the same server-set lookups.
    /// </summary>
    private static string? ServerSetFilingColumn(
        string table, DataverseWriteItemMapper.MappedItem item, IReadOnlySet<string>? serverSetLookupColumns)
    {
        if (serverSetLookupColumns is not { Count: > 0 })
            return null;

        // The set is the request's, already trimmed and lower-cased (RecordCreationRequest.ServerSetLookupColumns, R3-1).
        if (serverSetLookupColumns.FirstOrDefault(c => IsChildFilingLookup(table, c)) is { } listed)
            return listed;

        if (SecureRootInheritance.Inherits(table))
            return null;

        return item.Lookups.FirstOrDefault(l => serverSetLookupColumns.Contains(l.Column) && FilesUnderOwnershipParent(table, l))?.Column;
    }

    /// <summary>
    /// UAC-r2's review of 013 (K-2), task 014 review rounds 1 and 2: the lookups of <paramref name="item"/> that file a work
    /// assignment or project (<see cref="SecureRootInheritance.FilingColumnsOf"/>, and — fix round 3, F-B — every lookup the
    /// owner decision files it under, <see cref="FilesUnderOwnershipParent"/>) and that the SERVER set. Step 5 skipped
    /// their AppendTo and the plan asks it on a secure record only, so step 6 asks it, as the caller, whatever the record and
    /// before the plan reads it — none is ever filed under unasked. Empty for any other table, and when the server set
    /// nothing.
    /// </summary>
    private static DataverseWriteItemMapper.MappedLookup[] ServerSetRootFilingLookups(
        string table, DataverseWriteItemMapper.MappedItem item, IReadOnlySet<string>? serverSetLookupColumns)
    {
        if (serverSetLookupColumns is not { Count: > 0 } || !SecureRootInheritance.Inherits(table))
            return [];

        var filing = SecureRootInheritance.FilingColumnsOf(table);
        return item.Lookups
            .Where(l => serverSetLookupColumns.Contains(l.Column) && (filing.Contains(l.Column) || FilesUnderOwnershipParent(table, l)))
            .ToArray();
    }

    private static RecordCreationRefusal ServerSetFilingRefused(string column, string noun) => new(
        RecordCreationRefusalKind.Undecided, RecordCreationRefusal.ServerSetFilingLookupCode,
        $"The {noun} was not created: the server set '{column}', which files it under a record, without asking whether you " +
        "may file under that record. Nothing was written.");

    /// <summary>
    /// The columns a mapping rule may not write on <paramref name="table"/>: every column a caller's payload may not name
    /// (step 2: the common server-owned columns, the table's own, its autonumber and the creator person), the registry's
    /// mapping-protected columns (<see cref="RecordTableRule.MappingProtectedColumns"/>), the access record and secure flag
    /// a work assignment or project create is refused for (<see cref="SecureRootFilingGate.PlanCreateAsync"/>), and the
    /// lookups the server set (K-2: never filled by a mapped value the AppendTo check would then skip), and the contact-plane
    /// creator and requester (<c>sprk_createdbycontact</c>, <c>sprk_requestedby</c>, task 018b-K2). What an app-only write is
    /// refused is dropped separately, by <see cref="DropAppOnlyRefusedRules"/>.
    /// <c>internal</c> (was private) so the secure-root parity test (#2220) reads the very set the service applies.
    /// </summary>
    internal static IReadOnlySet<string> ProtectedFromMapping(
        string table, RecordTableRule rule, IReadOnlySet<string>? serverSetLookupColumns)
    {
        var columns = new HashSet<string>(RecordTableRules.CommonServerOwnedColumns, StringComparer.OrdinalIgnoreCase);
        columns.UnionWith(rule.TableServerOwnedColumns);
        columns.UnionWith(rule.MappingProtectedColumns);
        if (rule.AutonumberColumn is { } number)
            columns.Add(number);
        columns.Add(RecordCreatorPerson.Column);
        // Task 018b-K2 (UAC-r2 condition (b)): the owner and the creator columns (#2247: the creator person, the contact-plane
        // creator and the requester) are the server's alone. A rule that filled the contact ones app-only would give that
        // contact creator or requester rights on the external plane. The sets are the app-only refusal's own, so they never drift.
        columns.UnionWith(InheritedAccessPermission.OwnerColumns);
        columns.UnionWith(InheritedAccessPermission.CreatorColumns);
        if (SecureRootInheritance.Inherits(table))
        {
            columns.Add(AccessInheritance.Column);
            columns.Add(AccessFollowsParent.SecureFlagColumn);
        }

        if (serverSetLookupColumns is not null)
            columns.UnionWith(serverSetLookupColumns);
        return columns;
    }

    /// <summary>
    /// Task 018b-K2: the one target <see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/> refuses that create-time mapping
    /// still fills: a document's Access Permission (<see cref="InheritedAccessPermission.Column"/>). UAC-r2 D7 decided it stays
    /// fill-only at create (<c>RecordTableRules.cs</c>, the <c>sprk_document</c> entry, lines 195-201): on a CREATE a document has
    /// no own narrowing for a mapped value to lower, so a fill is safe. The refusal guards UPDATE writers, which could lower an
    /// existing narrowing. #4311: a communication records its own narrowing too, so the same holds for it (every
    /// <c>InheritedAccessPermission.RecordTables</c> table).
    /// </summary>
    private static bool IsFillOnlyAtCreateExemption(string table, string target) =>
        InheritedAccessPermission.RecordsOwnNarrowing(table.Trim())
        && string.Equals(target.Trim(), InheritedAccessPermission.Column, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Task 018b-K2: drops each rule whose target <see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/> refuses for
    /// <paramref name="table"/> (mapping writes app-only, as the create's origin set, so it may write nothing that refusal
    /// guards), with a <see cref="RecordCreationWarning.MappingRuleSkippedCode"/> warning that names the column and the
    /// refusal code and no value. Keeps the refusal and this list from drifting apart. Never refuses the create (FR-08).
    /// </summary>
    private static List<FieldMappingRuleEntity> DropAppOnlyRefusedRules(
        string table, List<FieldMappingRuleEntity> rules, List<RecordCreationWarning> warnings)
    {
        var kept = new List<FieldMappingRuleEntity>(rules.Count);
        foreach (var rule in rules)
        {
            var target = rule.TargetField;
            if (!string.IsNullOrWhiteSpace(target)
                && !IsFillOnlyAtCreateExemption(table, target)
                && InheritedAccessPermission.RefuseAppOnlyWrite(
                    table, [target], InheritedAccessPermission.WriteIdentity.AppOnly) is { } refused)
            {
                var code = refused.RefusalCode ?? InheritedAccessPermission.AppOnlyDocumentWriteReasonCode;
                // Task 015 slice 4b commit 3: a malformed target (not a column name) gets its own words; only this rule is skipped.
                warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingRuleSkippedCode, target,
                    code == InheritedAccessPermission.ColumnKeyMalformedReasonCode
                        ? InheritedAccessPermission.MalformedMappingTargetSkipped(target)
                        : $"Field-mapping rule targeting \"{target}\" was skipped: that field is managed by the server and cannot be " +
                          $"set by a field-mapping rule ({code})."));
                continue;
            }

            kept.Add(rule);
        }

        return kept;
    }

    /// <summary>
    /// Step 3 (and the merge of step 4) for a caller. Never refuses: whatever cannot be mapped is not mapped, with a
    /// warning, and the caller's own item goes on. A fault propagates to step 3's caller, which maps nothing (fail closed).
    /// </summary>
    private async Task<MappingStep> MapFieldsAsync(
        string table, RecordTableRule rule, RecordCreationRequest request, RecordCreationMapping mapping,
        IDataverseUserClient user, DataverseWriteItemMapper.MappedItem callerItem,
        List<RecordCreationWarning> warnings, MappingReadsPrefetch? prefetched,
        Func<CancellationToken, Task<(Guid? TeamId, string? Refusal)>> secureOwnerTeam, CancellationToken ct)
    {
        var unmapped = MappingStep.Unmapped(callerItem);
        var target = CallerEntity(table, callerItem);

        // FR-03: which record — from the payload and the record-type catalog (read as the caller) only.
        var resolution = await MappingSourceResolver.ResolveAsync(
                table, mapping.SourceTable, mapping.SourceId, target.Attributes.Where(a => a.Value is not null).ToArray(),
                (typeId, token) => RecordTypeTableAsync(user, typeId, token), ct)
            .ConfigureAwait(false);
        if (resolution.Source is not { } source)
        {
            if (resolution.Warning is { } undetermined)
                warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingSourceUndeterminedCode, null, undetermined));
            return unmapped;
        }

        // Task 049c (NFR-02): the reads below depend only on the source and the two tables, never on the caller's row, so an
        // explicitly named source has them started at step 1 (MappingReadsPrefetch.Start) and awaited here. Same reads, same order
        // within them, same answers; a fault surfaces here, at step 3, as before.
        var reads = prefetched?.FitsSource(source) == true
            ? await prefetched.Task.ConfigureAwait(false)
            : await ReadMappingInputsAsync(table, mapping, user, source, ct).ConfigureAwait(false);
        warnings.AddRange(reads.Warnings);
        if (reads.Rules is not { } rules)
            return unmapped;

        // Task 065 / 067: whether the source is the record the caller's row is filed under, by table AND id
        // (SourceIsCallersFilingRecordAsync), asked of the caller's row before any rule fills it (never a mapped lookup).
        var fromFilingParent = SourceIsCallersFilingParent(table, resolution, target);
        var callersOwnRow = CopyOf(target); // the caller's row before any rule fills it (never a mapped lookup)
        var sourceIsFilingRecord = fromFilingParent
            && await SourceIsCallersFilingRecordAsync(
                    table, resolution, callersOwnRow, (typeId, token) => RecordTypeTableAsync(user, typeId, token), ct)
                .ConfigureAwait(false);

        // #2188 (DI-004): the app-only read ignores field-level security, so it is masked down to the columns the CALLER can
        // read (one caller read of the same row) before any rule sees it; a caller read that cannot be made or answered makes
        // the source unavailable — the same single warning as FR-04's, never the app-read values. A Default-only profile maps
        // no source column (the read holds only the gate's columns), so there is nothing to mask. Masked here, beside the
        // engine call, so the #2188 guard sees both.
        // Task 067 (owner 2026-11-27): from the filing record (table and id) the mapped columns are copied whatever the caller
        // can read on them, except the access-model columns, which keep the mask. The FR-04 Read probe as the caller has already
        // answered Read before the app read (ReadMappingInputsAsync), so a caller who cannot read the record maps nothing.
        Entity? masked = null;
        if (reads.AppRead is { } appRead && reads.SourceColumns.Count > 0)
        {
            masked = await MappingSourceCallerMask
                .ApplyOrLiftForFilingParentAsync(
                    sourceIsFilingRecord, user, source.EntityLogicalName, source.RecordId, appRead, reads.SourceColumns, _logger, ct)
                .ConfigureAwait(false);
            if (masked is null)
            {
                warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingSourceUnavailableCode, null,
                    MappingSourceReadProbe.SourceUnavailableWarning));
                return unmapped;
            }
        }

        // Task 022 fix round 2 (the mapping-source rule): a secure source maps only into a create that is secure from creation
        // or that the caller files under that source (record-first ownership then owns the row by the source's secure owner).
        // "Secure" is the 032b copy gate's own predicate, asked app-only of the columns read with the source, once the source is
        // available to the caller (an unavailable source keeps its one warning). A source whose answer cannot be told maps
        // nothing (fail closed). The owner is checked again before the create, on every path (EnforceMappingSourceOwnerAsync).
        var gate = new MappedSourceGate(source.EntityLogicalName, reads.AppRead);
        var early = await DecideMappingSourceAsync(gate, rowOwner: null, secureOwnerTeam, ct).ConfigureAwait(false);
        if (!SourceMapsBeforeOwner(early.Verdict, request.SecureFromCreation, fromFilingParent))
        {
            _logger.LogInformation(
                "[RECORD-CREATE] the mapping source of a {Table} is {Verdict} ({Reason}); nothing was mapped",
                table, early.Verdict, early.Reason);
            warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingSourceSecureCode, null,
                early.Verdict == MappingSourceCopyVerdict.Unknown ? MappingSourceUndeterminedNotMapped : MappingSourceSecureNotMapped));
            return unmapped;
        }

        // The target columns, read beside the source: answered only now, after the source, as when they were read after it.
        reads.AttributesFault?.Throw();
        if (reads.Attributes is not { } attributes)
        {
            warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingUnavailableCode, null, MappingTargetUnreadable));
            return unmapped;
        }

        // Task 065 (owner 2026-11-26, superseding task 064's boundary 3 for the filing parent): a value from the record the
        // caller's row is filed under, by table AND id (sourceIsFilingRecord above), is copied whatever its source column's field
        // security. Task 067 (owner 2026-11-27): it is read past the caller's column view (above), so a column the caller cannot
        // read is copied too, except an access-model column. A copied value is readable by whoever can read the target column.
        // From any other source a value read from a field-secured source column is not copied: its rule is not applied and the
        // column it targets is named. Whether the source's columns are secured is read beside the target's; unread, nothing is
        // mapped from that source (fail closed).
        var securedSourceRuleApplies =
            (reads.SecuredSourceColumns is { Count: > 0 } || (masked is not null && reads.SecuredSourceColumns is null))
            && !sourceIsFilingRecord;
        if (securedSourceRuleApplies && masked is not null && reads.SecuredSourceColumns is null)
        {
            warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingUnavailableCode, null, MappingSourceColumnsUnreadable));
            return unmapped;
        }

        var (copyable, securedSourced) = securedSourceRuleApplies
            ? FieldSecuredSourceRule.Split(rules, reads.SecuredSourceColumns)
            : ([.. rules], []);
        var protectedColumns = ProtectedFromMapping(table, rule, request.ServerSetLookupColumns);
        var moneyAttributes = attributes.Where(a => a.Value.Type == "Money").Select(a => a.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Task 080: a rule onto a column this row refuses (EmailDocumentMappingTargets: on a document its parent-document and
        // communication links, and on an email document every record lookup) fills nothing. Whether the row is an email document
        // is decided from the payload being written (the caller's values and what the server added before mapping), never from the
        // rule. A value the caller supplied is the caller's and is not touched (fill-only).
        var isEmailDocument = EmailDocumentMappingTargets.IsEmailDocument(target);
        var refusedForRow = copyable.Where(r => EmailDocumentMappingTargets.Refuses(table, r.TargetField, isEmailDocument)).ToList();
        if (refusedForRow.Count > 0)
            copyable = copyable.Where(r => !refusedForRow.Contains(r)).ToList();

        var engineWarnings = new List<string>();
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CreateTimeFieldMapping.ApplyFillOnly(
            copyable, target, masked, protectedColumns, engineWarnings, _logger,
            moneyAttributes: moneyAttributes,
            mappedColumns: written);
        warnings.AddRange(engineWarnings.Select(w => new RecordCreationWarning(RecordCreationWarning.MappingRuleSkippedCode, null, w)));

        // Task 067 (C3, C7): from the filing record, a rule that reads an access-model column is named (it copies only what the
        // caller can read: the same words whatever the source holds), and each value copied past the caller's column view is
        // logged by rule, source and target column (never the value).
        if (sourceIsFilingRecord && masked is not null)
        {
            foreach (var accessModelTarget in AccessModelSourceColumns.TargetsOfRulesReadingOne(copyable))
            {
                warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingRuleSkippedCode, accessModelTarget,
                    AccessModelSourceColumns.ReadAsTheCallerWarning(accessModelTarget)));
            }

            MappingSourceCallerMask.LogCopiesPastTheMask(_logger, "create", source.EntityLogicalName, copyable, written);
        }

        // Each column a secured-source rule would still have filled (the engine decides, on a copy of the row, after the copyable
        // rules) is named once, with why it is not copied (FieldSecuredSourceRule.NotCopiedReasonFor). An empty column fills nothing.
        if (securedSourced.Count > 0)
        {
            var wouldFill = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CreateTimeFieldMapping.ApplyFillOnly(
                securedSourced, CopyOf(target), masked, protectedColumns, [], _logger,
                moneyAttributes: moneyAttributes,
                mappedColumns: wouldFill);
            foreach (var column in wouldFill.OrderBy(c => c, StringComparer.Ordinal))
                warnings.Add(Dropped(column, FieldSecuredSourceRule.NotCopiedReasonFor(securedSourced, column, reads.SourceColumnSecurity)));
        }

        // Task 080: each column a refused rule would still have filled (decided as above, on a copy of the row) is named once.
        if (refusedForRow.Count > 0)
        {
            var wouldFill = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CreateTimeFieldMapping.ApplyFillOnly(
                refusedForRow, CopyOf(target), masked, protectedColumns, [], _logger,
                moneyAttributes: moneyAttributes,
                mappedColumns: wouldFill);
            foreach (var column in wouldFill.OrderBy(c => c, StringComparer.Ordinal))
            {
                warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingRuleSkippedCode, column,
                    EmailDocumentMappingTargets.SkipWarning(column)));
            }
        }

        // DEF-31: what a right's record of its family's values says of the columns this step does not fill.
        if (sourceIsFilingRecord && IpFamilyValues.Tracks(table)
            && string.Equals(source.EntityLogicalName, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase))
        {
            var usable = copyable.Where(r => !string.IsNullOrWhiteSpace(r.TargetField)
                && attributes.TryGetValue(r.TargetField.Trim(), out var type) && type.ValidForCreate
                && !protectedColumns.Contains(r.TargetField.Trim())).ToList();
            unmapped = unmapped with
            {
                FamilyValues = FamilyValuesNotFilled(usable, callersOwnRow, written, reads.AppRead, row =>
                {
                    var wouldFill = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    CreateTimeFieldMapping.ApplyFillOnly(
                        usable, row, masked, protectedColumns, [], _logger, moneyAttributes: moneyAttributes, mappedColumns: wouldFill);
                    wouldFill.RemoveWhere(c => !row.Attributes.TryGetValue(c, out var value) || !Fits(attributes[c].Type, value));
                    return wouldFill;
                }),
                FamilyIsOpen = early.Verdict == MappingSourceCopyVerdict.Allowed
                    && MappingSourceAccessOf(source.EntityLogicalName, reads.AppRead) is MappingSourceAccess.NoColumn or MappingSourceAccess.NotRestricted,
            };
        }

        if (written.Count == 0)
            return unmapped;

        // Each mapped value as the create's item value — or not written, with its column named.
        // Only a logical name reaches the metadata filter (a rule's target is admin-written text).
        var dateColumns = written
            .Where(c => LogicalNamePattern.IsMatch(c) && target.Attributes.TryGetValue(c, out var v) && v is DateTime)
            .ToArray();
        var dateBehaviours = dateColumns.Length == 0
            ? null
            : await DateBehavioursAsync(user, table, dateColumns, ct).ConfigureAwait(false);

        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var column in written.OrderBy(c => c, StringComparer.Ordinal))
        {
            target.Attributes.TryGetValue(column, out var value);
            string? dateBehaviour = null;
            string? notWritten = null;
            if (!attributes.TryGetValue(column, out var attribute) || !attribute.ValidForCreate)
                notWritten = NoSuchColumn;
            else if (!Fits(attribute.Type, value))
                notWritten = CannotTakeValue;
            else if (value is DateTime && (dateBehaviours is null || !dateBehaviours.TryGetValue(column, out dateBehaviour)))
                notWritten = DateBehaviourUnknown;
            else if (ToItemValue(value, dateBehaviour) is { } itemValue)
                values[column] = itemValue;
            else
                notWritten = CannotTakeValue;

            if (notWritten is not null)
                warnings.Add(Dropped(column, notWritten));
        }

        if (values.Count == 0)
            return unmapped;

        // Task 064c: step 5's skip asks for the filing parent by table AND id (the gate above keeps its own question).
        return (await MapMergedAsync(user, table, callerItem, values, warnings, ct).ConfigureAwait(false))
            with
        {
            Gate = gate,
            FromFilingParent = sourceIsFilingRecord,
            CopiedFromFilingParent = sourceIsFilingRecord ? CopiedOnly(copyable, values.Keys) : NoDefaultColumns,
            FamilyValues = unmapped.FamilyValues,
            FamilyIsOpen = unmapped.FamilyIsOpen,
        };
    }

    /// <summary>
    /// DEF-31: of the columns the family's rules target and this create does not fill, those whose entry is known all the same:
    /// <list type="bullet">
    /// <item>the family has nothing for it (every source column of its rules is empty, as the application read them) and the caller sent
    /// no value: the entry says "nothing";</item>
    /// <item>the caller named it as empty and the mapping leaves it so (the engine does for a choice and a yes/no; any other type it
    /// fills): the entry is the family's value, so the column reads as emptied on the right;</item>
    /// <item>the caller sent a value and the family's was evaluated: when the two differ, also when the family has nothing, the column was typed
    /// over; when they are the same, its entry is that of any value the family gave.</item>
    /// </list>
    /// A value of the family's that was not mapped for any reason has no entry. The callers whose source is the family send only what the request
    /// held; a value the server adds is added after this step, and is not in <paramref name="callersRow"/>.
    /// </summary>
    /// <param name="fill">Runs the rules on a row and answers the columns they fill it with.</param>
    private static List<IpFamilyValues.Candidate> FamilyValuesNotFilled(
        IReadOnlyCollection<FieldMappingRuleEntity> rules, Entity callersRow, IReadOnlySet<string> written, Entity? familyRead,
        Func<Entity, IReadOnlySet<string>> fill)
    {
        bool IsEmpty(Entity? row, string column) =>
            row is not null && (!row.Attributes.TryGetValue(column, out var value) || IpFamilyValues.Canonical(value) == IpFamilyValues.Empty);

        static bool IsTheSame(object? sent, object? familys) =>
            IpFamilyValues.KindOf(familys) is { } kind && IpFamilyValues.Canonical(sent, kind) is { } one && one == IpFamilyValues.Canonical(familys, kind);

        var candidates = new List<IpFamilyValues.Candidate>();
        var emptied = CopyOf(callersRow);
        foreach (var target in rules.GroupBy(r => r.TargetField.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            if (written.Contains(target.Key))
                continue;

            if (target.All(r => CreateTimeFieldMapping.CollectSourceColumns([r]) is { Count: > 0 } sources && sources.All(s => IsEmpty(familyRead, s))))
            {
                candidates.Add(IsEmpty(callersRow, target.Key)
                    ? new IpFamilyValues.Candidate(target.Key, null)
                    : IpFamilyValues.Candidate.TypedOverInTheCreate(target.Key));
            }
            else if (callersRow.Attributes.ContainsKey(target.Key))
                emptied.Attributes.Remove(target.Key);
        }

        if (emptied.Attributes.Count < callersRow.Attributes.Count)
        {
            var filled = fill(emptied);
            candidates.AddRange(callersRow.Attributes
                .Where(a => filled.Contains(a.Key) && !written.Contains(a.Key))
                .Select(a => IsEmpty(callersRow, a.Key) ? new IpFamilyValues.Candidate(a.Key, emptied[a.Key], null)
                    : IsTheSame(a.Value, emptied[a.Key]) ? new IpFamilyValues.Candidate(a.Key, emptied[a.Key])
                    : IpFamilyValues.Candidate.TypedOverInTheCreate(a.Key)));
        }

        return candidates;
    }

    /// <summary>
    /// #4315: of the <paramref name="mapped"/> columns, those every rule targeting them is a Copy rule of the SAME column (its
    /// source field names the target column): what the parent holds in that column, passed down. A column a Default, Concat or
    /// Template rule also targets, or a Copy from another column, is left out, whichever rule filled it (uac-r2 pass 2: when
    /// unsure, the value is the row's own). Case- and space-insensitive, as the engine names a column. Pure.
    /// </summary>
    internal static IReadOnlySet<string> CopiedOnly(IEnumerable<FieldMappingRuleEntity> rules, IEnumerable<string> mapped)
    {
        var byTarget = rules
            .Where(r => !string.IsNullOrWhiteSpace(r.TargetField))
            .GroupBy(r => r.TargetField.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.All(r => r.MappingType == CreateTimeFieldMapping.MappingTypeCopy
                                && string.Equals(r.SourceField?.Trim(), g.Key, StringComparison.OrdinalIgnoreCase)),
                StringComparer.OrdinalIgnoreCase);
        return mapped
            .Where(c => byTarget.TryGetValue(c.Trim(), out var copyOnly) && copyOnly)
            .Select(c => c.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A copy of <paramref name="row"/> (its name, id and values), so a probe of the engine leaves the row as it is.</summary>
    private static Entity CopyOf(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
            copy[attribute.Key] = attribute.Value;
        return copy;
    }

    /// <summary>
    /// Task 064: the invariant column families matched by prefix, so a new column of the family is covered without an edit:
    /// every Assigned-To column (it confers access on the row), every regarding / core-ancestor stamp, every related filing
    /// lookup (a filing one is still refused as the caller's own at step 5, <see cref="IsFilingLookup(string, string)"/>).
    /// </summary>
    internal static readonly IReadOnlyList<string> CopyInvariantPrefixes =
        [InheritedAccessPermission.AssignedToColumnPrefix, "sprk_regarding", "sprk_related"];

    /// <summary>
    /// Task 064: whether <paramref name="column"/> of <paramref name="table"/> is a BFF-owned invariant column
    /// (<see cref="CopyInvariantColumns"/>, <see cref="CopyInvariantPrefixes"/>, an access-conferring (Assigned-To) column of the
    /// registry, or a column an app-only write of the table is refused: owner, creator, a secure root's access columns, contact
    /// identity and binding, an access table such as the No Access list). Task 064c: the Assigned-To class is the prefix
    /// family united with <paramref name="isAssignedToColumn"/> (<see cref="AssignedToColumnsOfRegistries"/>: the canonical and
    /// the bound access-conferring registries), so a registry column without the prefix keeps the caller's checks. Pure.
    /// </summary>
    internal static bool IsCopyInvariantColumn(string table, string column, Func<string, string, bool>? isAssignedToColumn = null)
    {
        var name = column.Trim();
        return CopyInvariantColumns.Contains(name)
               || CopyInvariantPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
               || isAssignedToColumn?.Invoke(table, name) == true
               || InheritedAccessPermission.RefuseAppOnlyWrite(table, [name], InheritedAccessPermission.WriteIdentity.AppOnly) is not null;
    }

    /// <summary>
    /// Task 064c: the Assigned-To columns of the access-conferring registries, for any table — the canonical one
    /// (<see cref="MembershipOptionsDefaults.CanonicalAccessConferringRegistry"/>) united with the bound one
    /// (<see cref="MembershipOptions.AccessConferringRoles"/>), each read by the push's classifier
    /// (<see cref="Api.FieldMappings.PushRuleSelection.AssignedToColumnsOf"/>), so neither can be narrowed past the other (as
    /// Repair's <see cref="ColumnsRepairNeverMaps"/>). A fault reading the bound registry classes every column as Assigned-To,
    /// so every mapped value keeps the caller's checks (fail closed).
    /// </summary>
    private Func<string, string, bool> AssignedToColumnsOfRegistries()
    {
        try
        {
            var canonical = Api.FieldMappings.PushRuleSelection.AssignedToColumnsOf(null);
            AccessConferringRegistry? bound;
            using (var scope = _scopes.CreateScope())
                bound = scope.ServiceProvider.GetService<IOptions<MembershipOptions>>()?.Value.AccessConferringRoles;
            var boundColumns = Api.FieldMappings.PushRuleSelection.AssignedToColumnsOf(bound);
            return (table, column) => canonical(table, column) || boundColumns(table, column);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-CREATE] the access-conferring registry could not be read; every mapped value keeps the caller's checks");
            return (_, _) => true;
        }
    }

    /// <summary>
    /// Task 064 (owner 2026-10-27 4b/4c, reconfirmed 2026-11-26): field mapping is a data consistency rule, so step 5 writes an
    /// ORDINARY mapped value without asking the caller's AppendTo or field security. The one predicate. Every other mapped value
    /// keeps the caller's checks: a value mapped from a source that is not the record the caller's row is filed under
    /// (<paramref name="fromFilingParent"/>), an adapter's default (<paramref name="isDefault"/>), a filing lookup
    /// (<paramref name="isFilingLookup"/>: refused as the caller's own when it fails), and a BFF-owned invariant column
    /// (<see cref="IsCopyInvariantColumn"/>). Task 065: a value from a field-secured source column reaches step 5 only from the
    /// filing parent; from any other source step 3 drops it (<see cref="FieldSecuredSourceRule.Split"/>). Pure.
    /// </summary>
    internal static bool MayCopyWithoutCallerChecks(
        string table, string column, bool fromFilingParent, bool isDefault, bool isFilingLookup,
        Func<string, string, bool>? isAssignedToColumn = null) =>
        fromFilingParent && !isDefault && !isFilingLookup && !IsCopyInvariantColumn(table, column, isAssignedToColumn);

    /// <summary>
    /// Task 022 fix round 2: the 032b copy gate (<see cref="MappingSourceCopyGate.DecideAsync"/>) over a mapping source's gate
    /// read, for a row owned by <paramref name="rowOwner"/> (none: a row in no isolation). A read that did not come back, or a
    /// fault, is <see cref="MappingSourceCopyVerdict.Unknown"/> (fail closed). Cancellation is rethrown.
    /// </summary>
    private static async Task<MappingSourceCopyDecision> DecideMappingSourceAsync(
        MappedSourceGate gate, EntityReference? rowOwner,
        Func<CancellationToken, Task<(Guid? TeamId, string? Refusal)>> secureOwnerTeam, CancellationToken ct)
    {
        if (gate.Read is not { } read || gate.SourceTable is not { } sourceTable)
            return MappingSourceCopyDecision.Unknown(MappingSourceCopyGate.ReasonSourceOwnerMissing);

        try
        {
            return await MappingSourceCopyGate.DecideAsync(sourceTable, read, rowOwner, secureOwnerTeam, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return MappingSourceCopyDecision.Unknown(MappingSourceCopyGate.ReasonFault, ex);
        }
    }

    /// <summary>
    /// Task 022 fix round 2 (the mapping-source rule, step 3's narrowing): whether a source the 032b copy gate answered
    /// <paramref name="verdict"/> for (a row in no isolation) may be mapped before the owner is decided. A source that is not
    /// secure: yes. A secure one: only (a) into a create that is secure from creation, or (b) into a row the caller files under
    /// that source. A source whose answer cannot be told: no (fail closed).
    /// </summary>
    internal static bool SourceMapsBeforeOwner(MappingSourceCopyVerdict verdict, bool secureFromCreation, bool filedUnderSource) =>
        verdict switch
        {
            MappingSourceCopyVerdict.Allowed => true,
            MappingSourceCopyVerdict.Secure => secureFromCreation || filedUnderSource,
            _ => false,
        };

    /// <summary>
    /// Task 022 fix round 2: whether the mapping source is a record the CALLER's own row is filed under — the regarding pair or
    /// the single typed parent the source was resolved from (FR-03, from the caller's payload before anything is mapped), or an
    /// explicit source that one of those same filing parents names. Never a mapped lookup. It matches the regarding pair by id
    /// alone, for step 3's owner gate; <see cref="SourceIsCallersFilingRecordAsync"/> (step 5's skip) also requires the table to
    /// match, and the two differ on purpose.
    /// </summary>
    internal static bool SourceIsCallersFilingParent(string table, MappingSourceResolution resolution, Entity callerRow)
    {
        if (resolution.Origin is MappingSourceOrigin.RegardingPair or MappingSourceOrigin.TypedParent)
            return true;
        if (resolution is not { Origin: MappingSourceOrigin.Explicit, Source: { } source })
            return false;

        var row = callerRow.Attributes.Where(a => a.Value is not null).ToArray();
        if (RecordOwnershipContext.ParentsOf(row, table).Any(p =>
                p.RecordId == source.RecordId
                && string.Equals(p.EntityLogicalName, source.EntityLogicalName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return callerRow.Attributes.TryGetValue(SecureRootInheritance.PairIdColumn, out var pairId)
               && pairId is string text && Guid.TryParse(text.Trim(), out var id) && id == source.RecordId;
    }

    /// <summary>
    /// Task 064c: whether the mapping source is the record the caller's row is filed under, for step 5's skip
    /// (<see cref="MayCopyWithoutCallerChecks"/>). An explicit mapping source is the filing parent only when its table and id
    /// both match a record the caller's row is filed under: one of the row's filing lookups, or the regarding pair as
    /// <see cref="MappingSourceResolver"/> resolves it (its record type names the table, read as the caller). A pair whose
    /// table cannot be told is no match (fail closed). A source resolved from the pair or the typed parent is the filing
    /// parent by construction. <paramref name="callerRow"/> is the caller's row before any rule filled it, so a mapped lookup
    /// never makes a source the filing parent. Never throws except a cancellation of <paramref name="ct"/>.
    /// </summary>
    internal static async Task<bool> SourceIsCallersFilingRecordAsync(
        string table, MappingSourceResolution resolution, Entity callerRow,
        Func<Guid, CancellationToken, Task<string?>> recordTypeTable, CancellationToken ct)
    {
        if (resolution.Origin is MappingSourceOrigin.RegardingPair or MappingSourceOrigin.TypedParent)
            return true;
        if (resolution is not { Origin: MappingSourceOrigin.Explicit, Source: { } source })
            return false;

        var row = callerRow.Attributes.Where(a => a.Value is not null).ToArray();
        if (RecordOwnershipContext.ParentsOf(row, table).Any(p =>
                p.RecordId == source.RecordId
                && string.Equals(p.EntityLogicalName, source.EntityLogicalName, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // The pair: asked only when its id is the source's, then matched by the table its record type names.
        var pairNamesSourceId = callerRow.Attributes.TryGetValue(SecureRootInheritance.PairIdColumn, out var pairId)
            && (pairId is string text && Guid.TryParse(text.Trim(), out var id) ? id : pairId as Guid?) == source.RecordId;
        if (!pairNamesSourceId)
            return false;

        var pair = await MappingSourceResolver.ResolveAsync(table, null, null, row, recordTypeTable, ct).ConfigureAwait(false);
        return pair is { Origin: MappingSourceOrigin.RegardingPair, Source: { } named }
               && named.RecordId == source.RecordId
               && string.Equals(named.EntityLogicalName, source.EntityLogicalName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Task 022 fix round 2 (the mapping-source rule, the invariant): values mapped from a secure source are written only into
    /// a row owned by that source's secure owner. Asked after step 7, before the create, on EVERY path that mapped a value: the
    /// 032b copy gate over the source's gate read for a row owned by <paramref name="owningTeam"/>. Allowed: nothing changes.
    /// Otherwise (secure, or not told — fail closed) every mapped value is removed and the caller's values stay, with the
    /// adapter's own defaults (a default copied from a mapped value is removed with it), and one warning. A removed value that
    /// files the row (a lineage, ownership-parent or stamp lookup, or the regarding pair) was read by steps 6 to 7, so the
    /// create is refused instead (nothing is written). The pre-write rules are asked again on the row as it will be written.
    /// DI-024: an adapter default a removed value had displaced at step 3½ is filled again (<see cref="RefillDisplacedDefaultsAsync"/>);
    /// <c>DefaultColumns</c> is <paramref name="defaultColumns"/> with the columns so filled.
    /// </summary>
    private async Task<(RecordCreationRefusal? Refusal, DataverseWriteItemMapper.MappedItem Item, IReadOnlyDictionary<string, JsonElement> Values,
            IReadOnlySet<string> DefaultColumns)>
        EnforceMappingSourceOwnerAsync(
            string table, RecordTableRule rule, IDataverseUserClient user, MappedSourceGate gate, Guid owningTeam,
            DataverseWriteItemMapper.MappedItem callerItem, DataverseWriteItemMapper.MappedItem item,
            IReadOnlyDictionary<string, JsonElement> mappedValues, IReadOnlySet<string> defaultColumns,
            IReadOnlyCollection<(string Column, string Source)> copiedDefaults, IReadOnlySet<string> stepThreeMappedColumns,
            DisplacedDefaults displaced, Func<CancellationToken, Task<(Guid? TeamId, string? Refusal)>> secureOwnerTeam,
            List<RecordCreationWarning> warnings, string noun, CancellationToken ct)
    {
        var decision = await DecideMappingSourceAsync(gate, new EntityReference("team", owningTeam), secureOwnerTeam, ct)
            .ConfigureAwait(false);
        if (decision.Verdict == MappingSourceCopyVerdict.Allowed)
            return (null, item, mappedValues, defaultColumns);

        var removed = MappedSourceValues(mappedValues, defaultColumns, copiedDefaults, stepThreeMappedColumns);
        if (removed.Count == 0)
            return (null, item, mappedValues, defaultColumns);

        _logger.LogWarning(decision.Fault,
            "[RECORD-CREATE] the mapping source of a {Table} is {Verdict} ({Reason}) and the row's owner is not its secure owner; " +
            "{Count} mapped value(s) removed before the create", table, decision.Verdict, decision.Reason, removed.Count);

        // Task 022 fix round 4: a secure source refuses as the request (400, the same answer every time); a source whose answer
        // could not be told refuses as a check that failed (503), which may be retried.
        var undetermined = decision.Verdict == MappingSourceCopyVerdict.Unknown;
        return await StripMappedSourceValuesAsync(
                table, rule, user, callerItem, item, mappedValues, removed, defaultColumns, displaced, warnings,
                new RecordCreationWarning(RecordCreationWarning.MappingSourceSecureCode, null,
                    undetermined ? MappingSourceUndeterminedNotMapped : MappingSourceSecureStripped),
                undetermined ? MappingSourceCheckFailed(noun) : MappingSourceFilingRefused(noun), noun, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The values from the mapping source (task 022 fix round 3): every mapped value that is not an adapter default, and every
    /// default copied from a column step 3 mapped — matched against step 3's columns, so a copy is removed even when step 5
    /// dropped its source and kept the copy. A plain adapter default is not one. Pure.
    /// </summary>
    private static HashSet<string> MappedSourceValues(
        IReadOnlyDictionary<string, JsonElement> mappedValues, IReadOnlySet<string> defaultColumns,
        IReadOnlyCollection<(string Column, string Source)> copiedDefaults, IReadOnlySet<string> stepThreeMappedColumns)
    {
        var mapped = mappedValues.Keys.Where(k => !defaultColumns.Contains(k)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return mappedValues.Keys
            .Where(k => mapped.Contains(k) || copiedDefaults.Any(c => string.Equals(c.Column, k, StringComparison.OrdinalIgnoreCase)
                                                                      && stepThreeMappedColumns.Contains(c.Source)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The strip (task 022 fix rounds 2 and 3; shared by the secure-source and the Restricted-source rules): the
    /// <paramref name="removed"/> values come out of the row, the caller's values and the plain adapter defaults stay, and
    /// <paramref name="warning"/> replaces any warning about a removed column. A removed value that files the row was read by
    /// steps 6 to 7, so the create is refused with <paramref name="filingRefusal"/> instead (nothing is written). The rebuild
    /// and the pre-write rules' re-run on the row as it will be written fail closed: a row that cannot be rebuilt, or a
    /// refusal or fault in either, refuses the whole create. DI-024 (#2648): before the pre-write rules, the adapter defaults a
    /// removed value had displaced at step 3½ are filled again over the removed columns (<see cref="RefillDisplacedDefaultsAsync"/>);
    /// <c>DefaultColumns</c> is <paramref name="defaultColumns"/> with the columns so filled.
    /// </summary>
    private async Task<(RecordCreationRefusal? Refusal, DataverseWriteItemMapper.MappedItem Item, IReadOnlyDictionary<string, JsonElement> Values,
            IReadOnlySet<string> DefaultColumns)>
        StripMappedSourceValuesAsync(
            string table, RecordTableRule rule, IDataverseUserClient user, DataverseWriteItemMapper.MappedItem callerItem,
            DataverseWriteItemMapper.MappedItem item, IReadOnlyDictionary<string, JsonElement> mappedValues, IReadOnlySet<string> removed,
            IReadOnlySet<string> defaultColumns, DisplacedDefaults displaced,
            List<RecordCreationWarning> warnings, RecordCreationWarning warning, RecordCreationRefusal filingRefusal, string noun,
            CancellationToken ct)
    {
        var filing = removed.FirstOrDefault(c => FilesTheRow(table, item, c));
        if (filing is not null)
        {
            _logger.LogWarning("[RECORD-CREATE] a removed mapped value of a {Table} files the row ({Column}); refused", table, filing);
            return (filingRefusal, item, mappedValues, defaultColumns);
        }

        IReadOnlyDictionary<string, JsonElement> kept =
            mappedValues.Where(kv => !removed.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var stripped = callerItem;
        if (kept.Count > 0)
        {
            var remapped = await DataverseWriteItemMapper.MapAsync(user, table, MergedItem(callerItem, kept.Keys, kept), ct)
                .ConfigureAwait(false);
            if (remapped.Item is not { } withDefaults)
                return (MappingSourceCheckFailed(noun), item, mappedValues, defaultColumns);
            stripped = withDefaults;
        }

        warnings.RemoveAll(w => w.Column is { } column && removed.Contains(column));
        warnings.Add(warning);

        // DI-024: after the warnings about removed columns are cleared, so a re-filled default that is dropped stays named.
        var refilled = await RefillDisplacedDefaultsAsync(
                table, user, callerItem, stripped, kept, removed, defaultColumns, displaced, warnings, noun, ct)
            .ConfigureAwait(false);
        stripped = refilled.Item;
        kept = refilled.Values;

        if (rule.PreWriteRules.Count > 0)
        {
            var preWrite = await RunPreWriteRulesAsync(table, rule, user, displaced.Me, stripped, noun, ct).ConfigureAwait(false);
            if (preWrite.Refusal is { } preWriteRefusal)
                return (preWriteRefusal, item, mappedValues, defaultColumns);

            // Task 045d: the row is rebuilt from the caller's values, so the columns the rules derive are set on it again.
            stripped = OwnedChildWrite.WithColumnsSet(table, stripped, preWrite.Columns);
        }

        return (null, stripped, kept, refilled.DefaultColumns);
    }

    /// <summary>
    /// DI-024 (#2648): what the strip needs to fill again an adapter default that a removed mapped value had displaced at step 3½:
    /// the request's defaults (with the table's copied ones), and step 5's caller and the lookups it asks no AppendTo of, so a
    /// re-filled default is asked exactly as step 5 asks any adapter default.
    /// </summary>
    private sealed record DisplacedDefaults(
        IReadOnlyDictionary<string, PostMappingDefault> Defaults, Guid Me, IReadOnlySet<string>? AppendToSkip);

    /// <summary>Why a displaced default is not filled again after the strip: the row's owner and filing were decided without it.</summary>
    private const string WouldFileTheRowAfterTheOwner = "it would file the record after its owner was decided";

    /// <summary>
    /// DI-024 (#2648): the defaults fill run again after the strip, over the removed columns only. A default is filled again only
    /// where step 3½ did not fill it because a mapped value had (a default step 3½ filled, or one copied from a mapped value, is
    /// never one), only where the stripped row still leaves the column unset (fill-only, <see cref="FillDefaultsAsync"/>: a
    /// caller's value and a surviving mapped value always win), and never one that would file the row (steps 6 and 7 decided the
    /// row without it: dropped, named). What is filled keeps the caller's checks, asked as step 5 asks them of any adapter default
    /// (<see cref="CheckMergedPayloadAsync"/>): one that fails is dropped with a warning. Never a refusal: a check that refuses as
    /// a whole, or faults, drops every re-filled default (each named once) and the stripped row stands as it was. Returns the row,
    /// its values and <paramref name="defaultColumns"/> with the columns it set out to fill.
    /// </summary>
    private async Task<(DataverseWriteItemMapper.MappedItem Item, IReadOnlyDictionary<string, JsonElement> Values, IReadOnlySet<string> DefaultColumns)>
        RefillDisplacedDefaultsAsync(
            string table, IDataverseUserClient user, DataverseWriteItemMapper.MappedItem callerItem,
            DataverseWriteItemMapper.MappedItem stripped, IReadOnlyDictionary<string, JsonElement> kept, IReadOnlySet<string> removed,
            IReadOnlySet<string> defaultColumns, DisplacedDefaults displaced, List<RecordCreationWarning> warnings, string noun,
            CancellationToken ct)
    {
        // Known limit (DI-024): a copied default (RecordTableRules.CopiedDefaultsFor, a ServerDefault with CopiedFrom) is decided
        // once, at step 3½, on the row as mapped. A CopiedFrom target is not copied again from a source column this re-fill fills:
        // a target whose source was a removed mapped value is removed with it and stays unset.
        var candidates = displaced.Defaults
            .Where(kv => removed.Contains(kv.Key) && !defaultColumns.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        foreach (var column in candidates.Where(kv => WouldFileTheRow(table, kv.Key, kv.Value.Value)).Select(kv => kv.Key).ToArray())
        {
            candidates.Remove(column);
            warnings.Add(Dropped(column, WouldFileTheRowAfterTheOwner, new HashSet<string>([column], StringComparer.OrdinalIgnoreCase)));
        }

        if (candidates.Count == 0)
            return (stripped, kept, defaultColumns);

        var (columns, filled) = await FillDefaultsAsync(user, table, stripped, candidates, warnings, ct).ConfigureAwait(false);
        var withRefilled = columns.Count == 0
            ? defaultColumns
            : defaultColumns.Concat(columns).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (filled is not { Item: { } refilledRow })
            return (stripped, kept, withRefilled);

        var values = new Dictionary<string, JsonElement>(kept, StringComparer.Ordinal);
        foreach (var (column, value) in filled.Values)
            values[column] = value;

        // Step 5's checks on the row with the re-filled defaults. Every value after the strip is a default, so none is copied
        // without the caller's checks.
        var warningsBeforeCheck = warnings.Count;
        MappingStep checkedRow;
        try
        {
            checkedRow = await CheckMergedPayloadAsync(
                    table, user, displaced.Me, callerItem, refilledRow, values, displaced.AppendToSkip, noun, warnings, ct,
                    withRefilled, fromFilingParent: false)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-CREATE] the check of a {Table}'s re-filled defaults faulted; none is written", table);
            checkedRow = MappingStep.Refused(MappingSourceCheckFailed(noun));
        }

        if (checkedRow.Refusal is not null || checkedRow.Item is null)
        {
            // What the refused or faulted check had said about single values no longer applies: each re-filled default is
            // named once, and the row is the stripped row, which step 5 already checked.
            warnings.RemoveRange(warningsBeforeCheck, warnings.Count - warningsBeforeCheck);
            // As step 5 words a single value's drop: a Dataverse failure or fault is "could not be checked", never "not permitted".
            var why = checkedRow.Refusal switch
            {
                { ClientFailure: not null } or { Kind: RecordCreationRefusalKind.Unavailable or RecordCreationRefusalKind.Upstream }
                    => CouldNotBeChecked,
                { Kind: RecordCreationRefusalKind.Invalid } => CannotTakeValue, // the row with them could not be mapped (RemapAsync)
                _ => NotPermitted,
            };
            foreach (var column in filled.Values.Keys)
                warnings.Add(Dropped(column, why, withRefilled));
            return (stripped, kept, withRefilled);
        }

        _logger.LogInformation(
            "[RECORD-CREATE] {Count} adapter default(s) of a {Table} filled again after the mapping-source strip",
            filled.Values.Keys.Count(checkedRow.Values.ContainsKey), table);
        return (checkedRow.Item, checkedRow.Values, withRefilled);
    }

    /// <summary>Task 022b: what a mapping source's Access Permission says for the Restricted-source rule.</summary>
    internal enum MappingSourceAccess
    {
        /// <summary>The source's table carries no <see cref="InheritedAccessPermission.Column"/>: the rule does not apply.</summary>
        NoColumn,

        /// <summary>Standard or Limited (an empty value counts as Standard, the inheritance walk's own rule).</summary>
        NotRestricted,

        /// <summary>Restricted.</summary>
        Restricted,

        /// <summary>The table carries the column, and its value could not be read: no read, or a value that is no known level.</summary>
        Unreadable,
    }

    /// <summary>Task 022b: the source column the Restricted-source rule reads, in step 3's one app-only read, when the source's
    /// table carries it as a source (<see cref="InheritedAccessPermission.SourceCarriesColumn"/>); none otherwise. Pure.</summary>
    internal static IEnumerable<string> MappingSourceAccessColumns(string sourceTable) =>
        InheritedAccessPermission.SourceCarriesColumn(sourceTable) ? [InheritedAccessPermission.Column] : [];

    /// <summary>
    /// Task 022b: the source's Access Permission from step 3's app-only read (<paramref name="read"/>, which holds
    /// <see cref="MappingSourceAccessColumns"/>). No read is <see cref="MappingSourceAccess.Unreadable"/> before the table is
    /// looked at (review K2: the source may be unknown, and is never taken to be the target). Otherwise a table without the
    /// column is <see cref="MappingSourceAccess.NoColumn"/> whatever the read holds; a value of another type, or an option
    /// that is not Standard, Limited or Restricted, is <see cref="MappingSourceAccess.Unreadable"/> (fail closed). Pure.
    /// </summary>
    internal static MappingSourceAccess MappingSourceAccessOf(string? sourceTable, Entity? read)
    {
        if (read is null || sourceTable is null)
            return MappingSourceAccess.Unreadable;
        if (!InheritedAccessPermission.SourceCarriesColumn(sourceTable))
            return MappingSourceAccess.NoColumn;
        if (!read.Attributes.TryGetValue(InheritedAccessPermission.Column, out var value) || value is null)
            return MappingSourceAccess.NotRestricted;

        return value is OptionSetValue option
            ? option.Value switch
            {
                InheritedAccessPermission.Restricted => MappingSourceAccess.Restricted,
                InheritedAccessPermission.Standard or InheritedAccessPermission.Limited => MappingSourceAccess.NotRestricted,
                _ => MappingSourceAccess.Unreadable,
            }
            : MappingSourceAccess.Unreadable;
    }

    /// <summary>Task 022c: the column the Restricted-source rule reads on a STORED row (a row Repair maps into, a child a push
    /// writes), when the row's table carries it (<see cref="InheritedAccessPermission.CarriesColumn"/>); none otherwise. Pure.</summary>
    internal static IEnumerable<string> StoredRowAccessColumns(string table) =>
        InheritedAccessPermission.CarriesColumn(table) ? [InheritedAccessPermission.Column] : [];

    /// <summary>
    /// Task 022c: the one answer to "is this stored row Restricted" for the Restricted-source rule on Repair and on the
    /// field-mapping push (UAC-r2, 2026-11-12: the row's stored <see cref="InheritedAccessPermission.Column"/> is its answer).
    /// True only when <paramref name="table"/> carries the column (<see cref="StoredRowAccessColumns"/>) and
    /// <paramref name="row"/> holds the Restricted option. No row, a table without the column, an absent or null value, a value
    /// of another type, or any other option is not Restricted (fail closed: a Restricted source then maps nothing). Pure.
    /// </summary>
    internal static bool StoredRowIsRestricted(string table, Entity? row) =>
        row is not null
        && InheritedAccessPermission.CarriesColumn(table)
        && row.Attributes.TryGetValue(InheritedAccessPermission.Column, out var value)
        && value is OptionSetValue { Value: InheritedAccessPermission.Restricted };

    /// <summary>
    /// Task 022b (the Restricted-source rule): values mapped from a source whose Access Permission is Restricted — or from a
    /// source table with the column whose value could not be read — are written only into a row that ends Restricted in this
    /// create (<see cref="InCreateAccessPermissionAsync"/>, step 10's own value; one that cannot be told is not Restricted). A
    /// source read as Standard or Limited, or a table without the column, maps unchanged. Otherwise the strip of task 022 fix
    /// round 2 (<see cref="StripMappedSourceValuesAsync"/>), with <see cref="RecordCreationWarning.MappingSourceRestrictedCode"/>.
    /// Asked after the owner and before the create. <c>Access</c> is the step-10 answer when the item is returned unchanged
    /// (step 10 then uses it, never deciding twice); <see langword="null"/> after a strip (step 10 decides on the stripped row).
    /// </summary>
    private async Task<(RecordCreationRefusal? Refusal, DataverseWriteItemMapper.MappedItem Item,
            IReadOnlyDictionary<string, JsonElement> Values, IReadOnlySet<string> DefaultColumns, InCreateAccessPermission? Access)>
        EnforceMappingSourceRestrictedAsync(
            string table, RecordTableRule rule, IDataverseUserClient user, MappedSourceGate gate,
            DataverseWriteItemMapper.MappedItem callerItem, DataverseWriteItemMapper.MappedItem item,
            IReadOnlyDictionary<string, JsonElement> mappedValues, IReadOnlySet<string> defaultColumns,
            IReadOnlyCollection<(string Column, string Source)> copiedDefaults, IReadOnlySet<string> stepThreeMappedColumns,
            DisplacedDefaults displaced, IReadOnlyDictionary<string, object>? stampPlan, AccessPermissionFloor? rootFloor,
            bool ownMapped, List<RecordCreationWarning> warnings, string noun, CancellationToken ct)
    {
        var source = MappingSourceAccessOf(gate.SourceTable, gate.Read);
        if (source is MappingSourceAccess.NoColumn or MappingSourceAccess.NotRestricted)
            return (null, item, mappedValues, defaultColumns, null);

        var access = await InCreateAccessPermissionAsync(table, item, stampPlan, rootFloor, ownMapped, ct).ConfigureAwait(false);
        if (access.EndsRestricted)
            return (null, item, mappedValues, defaultColumns, access);

        var removed = MappedSourceValues(mappedValues, defaultColumns, copiedDefaults, stepThreeMappedColumns);
        if (removed.Count == 0)
            return (null, item, mappedValues, defaultColumns, access);

        // A source value that cannot be read, or a row whose answer cannot be told, is a check that could not be made (503 when a
        // removed value files the row, which may be retried); a Restricted source into a row known not to end Restricted is the
        // request's own answer (400, the same every time).
        var undetermined = source == MappingSourceAccess.Unreadable || access.Undetermined;
        _logger.LogWarning(
            "[RECORD-CREATE] the mapping source of a {Table} is {Source} and the row does not end Restricted in this create " +
            "(undetermined: {Undetermined}); {Count} mapped value(s) removed before the create",
            table, source, access.Undetermined, removed.Count);
        var stripped = await StripMappedSourceValuesAsync(
                table, rule, user, callerItem, item, mappedValues, removed, defaultColumns, displaced, warnings,
                new RecordCreationWarning(RecordCreationWarning.MappingSourceRestrictedCode, null,
                    undetermined ? MappingSourceRestrictedUndetermined : MappingSourceRestrictedStripped),
                undetermined ? MappingSourceCheckFailed(noun) : MappingSourceRestrictedFilingRefused(noun), noun, ct)
            .ConfigureAwait(false);
        return (stripped.Refusal, stripped.Item, stripped.Values, stripped.DefaultColumns, null);
    }

    /// <summary>
    /// Task 022b: a value copied from a Restricted source files the row, and the row is not Restricted once created. The same
    /// refusal as a secure source's (<see cref="RecordCreationRefusal.MappingSourceSecureFilingCode"/>, 400): the same request
    /// is refused every time.
    /// </summary>
    internal static RecordCreationRefusal MappingSourceRestrictedFilingRefused(string noun) => new(
        RecordCreationRefusalKind.Invalid, RecordCreationRefusal.MappingSourceSecureFilingCode,
        $"This {noun} can't be created with values copied from a record whose access is Restricted, because it would not be " +
        "Restricted. File it under a different record.");

    /// <summary>Whether <paramref name="column"/> of <paramref name="item"/> files the row: the regarding pair, or a lookup
    /// Repair's own test (<see cref="WouldFileTheRow"/>) says files it.</summary>
    private static bool FilesTheRow(string table, DataverseWriteItemMapper.MappedItem item, string column)
    {
        if (string.Equals(column, SecureRootInheritance.PairIdColumn, StringComparison.OrdinalIgnoreCase)
            || string.Equals(column, SecureRootInheritance.PairTypeColumn, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var lookup = item.Lookups.FirstOrDefault(l => string.Equals(l.Column, column, StringComparison.OrdinalIgnoreCase));
        return WouldFileTheRow(table, column, lookup is null ? column : new EntityReference(lookup.RelatedTable, lookup.RecordId));
    }

    /// <summary>
    /// A value copied from a secure source files the row, and the row's owner is not that source's secure owner: the same
    /// request answers the same way every time, so it is refused as the request (400) with its own code, never as a check that
    /// could be retried.
    /// </summary>
    internal static RecordCreationRefusal MappingSourceFilingRefused(string noun) => new(
        RecordCreationRefusalKind.Invalid, RecordCreationRefusal.MappingSourceSecureFilingCode,
        $"This {noun} can't be created with values copied from a secure record, because it would not be secure. " +
        $"Create it as secure, or file it under a different record.");

    /// <summary>
    /// spaarke-ip-module-r1 task 034 (rules engine requirement 2026-12-08): the refusal for a create whose mapping names a purpose
    /// not on <see cref="CreateTimeFieldMapping.KnownPurposes"/> (400, <see cref="RecordCreationRefusal.MappingPurposeUnknownCode"/>),
    /// asked before anything is read or written. <see langword="null"/> when the create names no purpose or a known one. The
    /// same typed refusal for the REST route and an in-process caller, never an exception. The detail names the codes, never the
    /// value given.
    /// </summary>
    internal static RecordCreationRefusal? MappingPurposeRefusal(RecordCreationRequest request) =>
        request.Mapping is { Purpose: { } named } && !CreateTimeFieldMapping.TryNormalizePurpose(named, out _)
            ? MappingPurposeUnknown
            : null;

    /// <summary>Task 034: the one refusal for an unknown mapping purpose (also the child-record route's for a purpose with no
    /// mapping to apply it to, in its own words there).</summary>
    internal static readonly RecordCreationRefusal MappingPurposeUnknown = new(
        RecordCreationRefusalKind.Invalid, RecordCreationRefusal.MappingPurposeUnknownCode,
        "The field-mapping purpose is not one this service knows, so nothing was created. Known purposes: " +
        string.Join(", ", CreateTimeFieldMapping.KnownPurposes.Order(StringComparer.Ordinal)) + ".");

    private static RecordCreationRefusal MappingSourceCheckFailed(string noun) => new(
        RecordCreationRefusalKind.Unavailable, RecordCreationRefusal.CheckFailedCode,
        $"A check before the {noun} was created could not be completed, so it was not created. Try again later.");

    /// <summary>
    /// What step 3 reads before it maps anything (task 049c: the first half of <see cref="MapFieldsAsync"/>, moved here
    /// unchanged so it can start early): the warnings so far, in their order, and — when there is something to map — the
    /// profile's rules and source columns, the app-only read of a source the caller may Read (NOT yet masked: step 3 masks it,
    /// #2188), and the target columns' answer. <see cref="Rules"/> <see langword="null"/>: nothing is mapped (the warnings say
    /// why, as before). The target columns' answer is taken by step 3 only after the source is masked: <see cref="Attributes"/>
    /// <see langword="null"/> with no <see cref="AttributesFault"/> is "target unreadable", a fault is rethrown there.
    /// </summary>
    private sealed record MappingReads(
        IReadOnlyList<RecordCreationWarning> Warnings,
        List<FieldMappingRuleEntity>? Rules,
        IReadOnlyCollection<string> SourceColumns,
        Entity? AppRead,
        IReadOnlyDictionary<string, TargetAttribute>? Attributes,
        ExceptionDispatchInfo? AttributesFault)
    {
        public static MappingReads Nothing(IReadOnlyList<RecordCreationWarning> warnings) => new(warnings, null, [], null, null, null);

        /// <summary>Task 064: the source columns the rules read that are field-secured (read as the caller, beside the target's
        /// columns); <see langword="null"/> when that could not be read (step 3 then maps nothing, unless the source is the filing record).</summary>
        public IReadOnlySet<string>? SecuredSourceColumns { get; init; }

        /// <summary>DI-052 (#3280): the same answer with the columns the table does not name told apart (the words of the
        /// not-copied warning only; <see cref="SecuredSourceColumns"/> alone decides what is copied).</summary>
        public FieldSecuredSourceRule.SourceColumnSecurity? SourceColumnSecurity { get; init; }
    }

    /// <summary>
    /// Step 3's reads for <paramref name="source"/>: the profile (app-only, keyed by the two tables), the source (Read as the
    /// caller FIRST, FR-04; then app-only — step 3 masks it to what the caller may read, #2188) and the target table's columns
    /// (as the caller). Never refuses; a fault propagates to step 3, which maps nothing (fail closed).
    /// </summary>
    /// <remarks>Task 049c (NFR-02): the target columns' read needs neither the source nor the caller's view of it, so it is asked
    /// beside them — started second, so a double that answers at once sees the order it always saw. The answers are taken in
    /// the order they always were: an unreadable source answers first (the target read is then cancelled and awaited, its
    /// answer and fault dropped, as when it was never asked); then step 3's mask; then the target's answer.</remarks>
    private async Task<MappingReads> ReadMappingInputsAsync(
        string table, RecordCreationMapping mapping, IDataverseUserClient user, MappingSource source, CancellationToken ct)
    {
        var warnings = new List<RecordCreationWarning>();

        // The profile is keyed by the two TABLES, so whether it exists says nothing about the source record.
        // spaarke-ip-module-r1 task 034: and by the purpose the flow named, when it named one (CreateTimeFieldMapping.SelectProfile:
        // that purpose's profile, else the pair's blank one). With no purpose named, the read is the pair read it always was. An
        // unknown purpose was refused before step 1 (MappingPurposeRefusal); reaching here with one is a fault, never the pair read.
        FieldMappingProfileEntity? profile;
        try
        {
            if (mapping.Purpose is null)
            {
                profile = await _appOnly
                    .GetFieldMappingProfileWithRulesAsync(source.EntityLogicalName, table, activeRulesOnly: true, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                if (!CreateTimeFieldMapping.TryNormalizePurpose(mapping.Purpose, out var purpose))
                    throw new InvalidOperationException("An unknown mapping purpose reached the profile read.");
                var candidates = await _appOnly
                    .GetFieldMappingProfilesForPurposeWithRulesAsync(source.EntityLogicalName, table, purpose, activeRulesOnly: true, ct)
                    .ConfigureAwait(false);
                profile = CreateTimeFieldMapping.SelectProfile(candidates, purpose);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-CREATE] the field-mapping profile {Source} -> {Table} could not be read; nothing was mapped",
                source.EntityLogicalName, table);
            warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingUnavailableCode, null, MappingConfigurationUnreadable));
            return MappingReads.Nothing(warnings);
        }

        if (profile is null)
            return MappingReads.Nothing(warnings); // no profile for the two tables: the silent no-op

        var rules = (profile.Rules ?? []).Select(NormalizedRule).ToList();
        if (rules.Count == 0)
        {
            warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingRuleSkippedCode, null,
                $"Field-mapping profile \"{profile.Name}\" has no rules; nothing was applied."));
            return MappingReads.Nothing(warnings);
        }

        // Task 018b-K2: a rule aimed at a column an app-only write is refused (InheritedAccessPermission.RefuseAppOnlyWrite) is
        // dropped with a warning that names the column and the refusal code. Mapping never refuses (FR-08).
        rules = DropAppOnlyRefusedRules(table, rules, warnings);
        // spaarke-ip-module-r1: a rule that reads a right's value record is dropped with a warning, before a source column is collected.
        warnings.AddRange(rules.Where(IpFamilyValues.IsReadBy).Select(r => new RecordCreationWarning(
            RecordCreationWarning.MappingRuleSkippedCode, r.TargetField, IpFamilyValues.RuleSkippedWarning(r.TargetField))));
        rules.RemoveAll(IpFamilyValues.IsReadBy);
        if (rules.Count == 0)
            return MappingReads.Nothing(warnings);

        var sourceColumns = CreateTimeFieldMapping.CollectSourceColumns(rules);

        // The target columns as the table declares them, read as the caller: its Money columns (DI-001 / #2124), and which
        // exist and take a value on create.
        var targetColumns = rules
            .Select(r => r.TargetField)
            .Where(c => c is not null && LogicalNamePattern.IsMatch(c))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // FR-04: Read as the caller FIRST, then app-only. Missing, denied, unmapped type, a failed probe or read: ONE outcome —
        // nothing mapped (not even a Default rule), one warning that names nothing.
        // Task 022 fix round 2: the columns the 032b copy gate reads to tell whether the source is secure are read in the same
        // one app-only read (never copied: step 3 masks the read down to the rules' own columns before the engine sees it).
        // Task 022b: and the source's Access Permission, when its table carries the column (never asked of one that does not).
        var readColumns = sourceColumns
            .Concat(MappingSourceCopyGate.SourceGateColumns(source.EntityLogicalName))
            .Concat(MappingSourceAccessColumns(source.EntityLogicalName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        using var attributesCancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sourceTask = MappingSourceReadProbe.ReadAsync(mapping.Reader, source, readColumns, _entities, _logger, ct);
        var attributesTask = targetColumns.Length == 0
            ? Task.FromResult<IReadOnlyDictionary<string, TargetAttribute>?>(NoAttributes)
            : TargetAttributesAsync(user, table, targetColumns, attributesCancel.Token);

        // Task 064 (boundary 3): which of the rules' source columns are field-secured, read as the caller beside the target's
        // columns (metadata only: it says nothing about the source record). Only a logical name reaches the filter.
        // Task 064d: by the trimmed, lower-case name (a Concat or Template placeholder may be spelled otherwise), as Dataverse names it.
        var securedNames = sourceColumns
            .Select(c => c.Trim().ToLowerInvariant())
            .Where(c => LogicalNamePattern.IsMatch(c))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var securedTask = securedNames.Length == 0
            ? Task.FromResult<FieldSecuredSourceRule.SourceColumnSecurity?>(new FieldSecuredSourceRule.SourceColumnSecurity(
                new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
            : SecuredColumnsAsync(user, source.EntityLogicalName, securedNames, attributesCancel.Token);

        MappingSourceRead read;
        try
        {
            read = await sourceTask.ConfigureAwait(false);
        }
        catch
        {
            await NotTakenAsync(attributesCancel, Task.WhenAll(attributesTask, securedTask)).ConfigureAwait(false);
            throw;
        }

        if (!read.Readable)
        {
            await NotTakenAsync(attributesCancel, Task.WhenAll(attributesTask, securedTask)).ConfigureAwait(false);
            warnings.Add(new RecordCreationWarning(RecordCreationWarning.MappingSourceUnavailableCode, null,
                read.Warning ?? MappingSourceReadProbe.SourceUnavailableWarning));
            return MappingReads.Nothing(warnings);
        }

        // A source-columns read that faulted or was not answered is "not told": step 3 then maps nothing (fail closed), except from the
        // filing record (table and id), which never asks the answer.
        FieldSecuredSourceRule.SourceColumnSecurity? security;
        try
        {
            security = await securedTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await SettledAsync(attributesTask).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-CREATE] whether the mapping source's columns are field-secured could not be read");
            security = null;
        }
        var secured = security?.Secured;

        // Awaited here, so nothing of it is in flight when the reads answer; its answer (a fault included) is taken by step 3
        // after the source is masked, in the order it always was.
        try
        {
            var attributes = await attributesTask.ConfigureAwait(false);
            return new MappingReads(warnings, rules, sourceColumns, read.Record, attributes, null)
            {
                SecuredSourceColumns = secured,
                SourceColumnSecurity = security,
            };
        }
        catch (Exception ex)
        {
            return new MappingReads(warnings, rules, sourceColumns, read.Record, null, ExceptionDispatchInfo.Capture(ex))
            {
                SecuredSourceColumns = secured,
                SourceColumnSecurity = security,
            };
        }
    }

    /// <summary>
    /// Task 064: the columns of <paramref name="columns"/> that <paramref name="table"/>'s metadata marks <c>IsSecured</c>, read AS
    /// THE CALLER (the request shape <see cref="CallerWriteAuthorization"/>'s field-security check reads); <c>null</c> when
    /// Dataverse did not answer. Task 064c: a column asked for that the answer does not name counts as secured (fail closed; DI-052:
    /// and is named in <see cref="FieldSecuredSourceRule.SourceColumnSecurity.NotFound"/> too), as does one whose <c>IsSecured</c> is anything but an explicit false (<see cref="FieldSecuredSourceRule.CountsAsSecured"/>).
    /// </summary>
    internal static async Task<FieldSecuredSourceRule.SourceColumnSecurity?> SecuredColumnsAsync(
        IDataverseUserClient user, string table, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        // Task 064d: asked and compared by the trimmed, lower-case column name (Dataverse's logical names are lower case).
        columns = [.. columns.Select(c => c.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal)];
        var filter = string.Join(" or ", columns.Select(c => $"LogicalName eq '{c}'"));
        var response = await user.GetAsync(
                $"EntityDefinitions(LogicalName='{table}')/Attributes?$select=LogicalName,IsSecured&$filter={Uri.EscapeDataString(filter)}", ct)
            .ConfigureAwait(false);
        if (!response.IsSuccess || response.Body is not { } body
            || !body.TryGetProperty("value", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var secured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var answered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in list.EnumerateArray())
        {
            if (attribute.TryGetProperty("LogicalName", out var name) && name.ValueKind == JsonValueKind.String)
            {
                var answeredName = name.GetString()!.Trim().ToLowerInvariant();
                answered.Add(answeredName);

                // Anything but an explicit false is secured (fail closed): the one predicate (FieldSecuredSourceRule).
                if (FieldSecuredSourceRule.CountsAsSecured(
                        attribute.TryGetProperty(FieldSecuredSourceRule.IsSecuredProperty, out var isSecured) ? isSecured : null))
                {
                    secured.Add(answeredName);
                }
            }
        }

        // A column asked for and not answered: its security cannot be told, so it counts as secured (nothing is copied from it).
        // DI-052 (#3280): it is also named apart, since the table has no such column; only the warning's words differ.
        var notFound = new HashSet<string>(columns.Where(c => !answered.Contains(c)), StringComparer.OrdinalIgnoreCase);
        secured.UnionWith(notFound);
        return new FieldSecuredSourceRule.SourceColumnSecurity(secured, notFound);
    }

    /// <summary>A read whose answer is not taken (an earlier answer in the fixed order decided): cancelled and awaited, so
    /// nothing of it is still in flight when the step answers; its answer and its fault are dropped.</summary>
    private static async Task NotTakenAsync(CancellationTokenSource cancel, Task read)
    {
        if (!read.IsCompleted)
            await cancel.CancelAsync().ConfigureAwait(false);
        await SettledAsync(read).ConfigureAwait(false);
    }

    /// <summary>Waits for a check whose answer is not taken, so nothing it asks is still in flight after the step answers; its
    /// answer and its fault are dropped.</summary>
    private static async Task SettledAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // Not taken: an earlier answer in the fixed order decided the step.
        }
    }

    /// <summary>
    /// Task 049c (NFR-02, option b): step 3's reads (<see cref="ReadMappingInputsAsync"/>) started at step 1, beside step 2,
    /// for a source the caller NAMED (an explicit <c>mappingSource</c>, which the resolver takes whole, whatever the row
    /// holds): they read the source and the two tables only, never the caller's row or another step's answer.
    /// </summary>
    /// <remarks>
    /// <para><b>Nothing decided early.</b> The reads only read. Their answers (warnings included) are taken at step 3, in step
    /// order, so a refusal at step 2 answers exactly as before, and a fault surfaces at step 3 as before (nothing mapped).</para>
    /// <para><b>A create refused before step 3</b> made these reads for nothing: they are cancelled and awaited
    /// (<see cref="DisposeAsync"/>), so nothing of them runs after the answer, and their answers are dropped. The source is read
    /// app-only only after the caller's Read allowed it (FR-04), so nothing the caller could not read is read for them.</para>
    /// </remarks>
    private sealed class MappingReadsPrefetch : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cancel;
        private readonly MappingSource _source;

        private MappingReadsPrefetch(CancellationTokenSource cancel, MappingSource source, Task<MappingReads> task)
        {
            _cancel = cancel;
            _source = source;
            Task = task;
        }

        /// <summary>The reads, in flight or answered.</summary>
        public Task<MappingReads> Task { get; }

        /// <summary>Started for <paramref name="source"/>: the source step 3 resolved.</summary>
        public bool FitsSource(MappingSource source) => _source == source;

        public static MappingReadsPrefetch Start(
            MappingSource source, Func<CancellationToken, Task<MappingReads>> read, CancellationToken ct)
        {
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            return new MappingReadsPrefetch(cancel, source, read(cancel.Token));
        }

        public async ValueTask DisposeAsync()
        {
            if (!Task.IsCompleted)
                _cancel.Cancel();
            try
            {
                await Task.ConfigureAwait(false);
            }
            catch
            {
                // Not taken (a refusal or a fault before step 3), or already surfaced at step 3: dropped here.
            }

            _cancel.Dispose();
        }
    }

    /// <summary>
    /// Task 049c: the explicitly named mapping source of a caller's create, when step 3 would read one whatever the row holds
    /// (so its reads may start at step 1), else <see langword="null"/>: no mapping, a table that is not mapped, a system
    /// principal, a source not named whole, or a server-set lookup (whose K-2 guard may refuse before step 3 reads anything).
    /// </summary>
    private static MappingSource? NamedMappingSource(
        RecordTableRule rule, RecordCreationRequest request, RecordCreationPrincipal principal)
    {
        if (rule.MappingExclusion is not null || request.Mapping is not { } mapping
            || principal is not RecordCreationPrincipal.CallerPrincipal || request.ServerSetLookupColumns is { Count: > 0 }
            || string.IsNullOrWhiteSpace(mapping.SourceTable) || mapping.SourceId is null)
        {
            return null;
        }

        // The resolver's own first rule (explicit wins, whole or not at all), with no row: it reads nothing for this.
        var explicitOnly = MappingSourceResolver.ResolveAsync(
            request.Table.Trim().ToLowerInvariant(), mapping.SourceTable, mapping.SourceId, [],
            static (_, _) => Task.FromResult<string?>(null), CancellationToken.None);
        return explicitOnly.IsCompletedSuccessfully
               && explicitOnly.Result is { Origin: MappingSourceOrigin.Explicit, Source: { } named }
            ? named
            : null;
    }

    /// <summary>
    /// Step 4: the caller's item and the mapped values mapped together, AS THE CALLER. When the whole does not map, each
    /// mapped value is mapped on its own: one the table cannot take as written (a lookup whose column does not reference
    /// the record's table) or whose mapping Dataverse did not answer is dropped, named. Never a refusal — the caller's own
    /// item mapped at step 1, and a mapped value only ever costs itself.
    /// </summary>
    private static async Task<MappingStep> MapMergedAsync(
        IDataverseUserClient user, string table, DataverseWriteItemMapper.MappedItem caller,
        IReadOnlyDictionary<string, JsonElement> values, List<RecordCreationWarning> warnings, CancellationToken ct,
        IReadOnlySet<string>? defaultColumns = null)
    {
        var whole = await DataverseWriteItemMapper.MapAsync(user, table, MergedItem(caller, values.Keys, values), ct)
            .ConfigureAwait(false);
        if (whole.Item is { } merged)
            return new MappingStep(merged, values, null);

        var kept = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (column, value) in values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var one = await DataverseWriteItemMapper.MapAsync(
                    user, table, MergedItem(caller, values.Keys, [new KeyValuePair<string, JsonElement>(column, value)]), ct)
                .ConfigureAwait(false);
            if (one.Item is null)
            {
                warnings.Add(Dropped(column, one.ClientFailure is null ? CannotTakeValue : CouldNotBeChecked, defaultColumns));
                continue;
            }

            kept[column] = value;
        }

        if (kept.Count == 0)
            return MappingStep.Unmapped(caller);

        var remapped = await DataverseWriteItemMapper.MapAsync(user, table, MergedItem(caller, kept.Keys, kept), ct)
            .ConfigureAwait(false);
        if (remapped.Item is { } item)
            return new MappingStep(item, kept, null);

        // Each mapped on its own but not together: none is written (which one cannot be told).
        foreach (var column in kept.Keys)
            warnings.Add(Dropped(column, remapped.ClientFailure is null ? CannotTakeValue : CouldNotBeChecked, defaultColumns));
        return MappingStep.Unmapped(caller);
    }

    /// <summary>The caller's item with <paramref name="kept"/> merged in, mapped as the caller (the caller's own when none is kept).</summary>
    private static async Task<MappingStep> RemapAsync(
        IDataverseUserClient user, string table, DataverseWriteItemMapper.MappedItem caller,
        IReadOnlyDictionary<string, JsonElement> kept, string noun, CancellationToken ct)
    {
        if (kept.Count == 0)
            return MappingStep.Unmapped(caller);

        var mapped = await DataverseWriteItemMapper.MapAsync(user, table, MergedItem(caller, kept.Keys, kept), ct).ConfigureAwait(false);
        return mapped switch
        {
            { Item: { } item } => new MappingStep(item, kept, null),
            { ClientFailure: { } failure } => MappingStep.Refused(Upstream(failure, noun)),
            _ => MappingStep.Refused(new RecordCreationRefusal(RecordCreationRefusalKind.Invalid,
                RecordCreationRefusal.InvalidPayloadCode, mapped.ValidationError ?? $"The {noun} could not be mapped.")),
        };
    }

    /// <summary>
    /// Step 5 with mapped values (see the remarks): the caller's own values alone, as with no mapping (refuse); the merged
    /// row whole; on a failure or fault, the caller's values with the mapped filing lookups (refuse), then each other mapped
    /// value on its own (drop), then the row as written (refuse).
    /// </summary>
    private async Task<MappingStep> CheckMergedPayloadAsync(
        string table, IDataverseUserClient user, Guid me, DataverseWriteItemMapper.MappedItem callerItem,
        DataverseWriteItemMapper.MappedItem merged, IReadOnlyDictionary<string, JsonElement> mappedValues,
        IReadOnlySet<string>? serverSetLookupColumns, string noun, List<RecordCreationWarning> warnings, CancellationToken ct,
        IReadOnlySet<string>? defaultColumns = null, bool fromFilingParent = false)
    {
        // The caller's own values first, exactly task 013's one check: a failure refuses unchanged and a fault propagates
        // (NFR-01). Fix round 1 (review K-3): asked whole first, a mapped lookup could complete a caller's untyped pair that
        // is refused without mapping — no mapped value may make the caller's own payload pass.
        //
        // Task 049c (NFR-02, option b): the two checks read only the input, never each other's answer, so they are asked
        // together (started in this order) and their answers are taken in this order, as before: the caller's own first — its
        // refusal answers and its fault propagates, whatever the merged check came to (that answer is then dropped, unread, as
        // when it was never asked) — then the merged row's. Nothing is written before both have returned.
        //
        // Fix round 1 (049c, K): both checks take a token linked to the request's, and the caller's own refusal or fault cancels
        // it before the merged check is waited for, so a merged check that is not taken stops asking (as step 3's NotTakenAsync).
        // The cancellation is this step's own: it is dropped with the merged check's answer and never surfaces; only the
        // request's own cancellation (ct) propagates, as before.
        using var checksCancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var callersOwnCheck = CallerWriteAuthorization.CheckCallerMayCreateAsync(user, me, table, callerItem, serverSetLookupColumns, checksCancel.Token);
        var wholeCheck = CallerWriteAuthorization.CheckCallerMayCreateAsync(user, me, table, merged, serverSetLookupColumns, checksCancel.Token);
        OwnedChildWrite.Outcome callersOwn;
        try
        {
            callersOwn = await callersOwnCheck.ConfigureAwait(false);
        }
        catch
        {
            await NotTakenAsync(checksCancel, wholeCheck).ConfigureAwait(false);
            throw;
        }

        if (!callersOwn.Succeeded)
        {
            await NotTakenAsync(checksCancel, wholeCheck).ConfigureAwait(false);
            return MappingStep.Refused(CallerCheckRefused(callersOwn, noun));
        }

        OwnedChildWrite.Outcome? whole;
        try
        {
            whole = await wholeCheck.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Not a pass and not yet a refusal: which value's check faulted is asked below (NFR-01 per origin).
            _logger.LogWarning(ex, "[RECORD-CREATE] the merged {Table} payload's caller check faulted; each origin is asked on its own", table);
            whole = null;
        }

        if (whole is { Succeeded: true })
            return new MappingStep(merged, mappedValues, null);

        // The caller's values, with every mapped FILING lookup (FR-08 amendment): a failure refuses, as with no mapping; a
        // fault propagates and is refused (NFR-01). With no mapped filing lookup this is the check above, already passed.
        var filing = merged.Lookups
            .Where(l => mappedValues.ContainsKey(l.Column) && IsFilingLookup(table, l))
            .ToArray();
        if (filing.Length > 0)
        {
            var callers = new DataverseWriteItemMapper.MappedItem(
                callerItem.JsonBody,
                callerItem.Columns.Concat(filing.Select(l => l.Column)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            {
                Lookups = callerItem.Lookups.Concat(filing).ToArray(),
                ClearedColumns = callerItem.ClearedColumns,
            };
            var callersCheck = await CallerWriteAuthorization.CheckCallerMayCreateAsync(user, me, table, callers, serverSetLookupColumns, ct)
                .ConfigureAwait(false);
            if (!callersCheck.Succeeded)
                return MappingStep.Refused(CallerCheckRefused(callersCheck, noun));
        }

        // Task 064 (owner 2026-10-27 4b/4c): an ORDINARY mapped value from the record the caller's row is filed under is written
        // without the caller's AppendTo or field-security check (MayCopyWithoutCallerChecks). Every other mapped value on its
        // own: one that fails, or whose check faults, is dropped — never written.
        var filingColumns = filing.Select(l => l.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var isAssignedToColumn = fromFilingParent ? AssignedToColumnsOfRegistries() : null;
        var copied = mappedValues.Keys
            .Where(c => MayCopyWithoutCallerChecks(
                table, c, fromFilingParent, defaultColumns?.Contains(c) == true, filingColumns.Contains(c), isAssignedToColumn))
            .ToHashSet(StringComparer.Ordinal);
        var kept = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (column, value) in mappedValues.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (filingColumns.Contains(column) || copied.Contains(column))
            {
                kept[column] = value;
                continue;
            }

            var alone = new DataverseWriteItemMapper.MappedItem("{}", [column])
            {
                Lookups = merged.Lookups.Where(l => string.Equals(l.Column, column, StringComparison.OrdinalIgnoreCase)).ToArray(),
            };
            string? notWritten;
            try
            {
                var answer = await CallerWriteAuthorization.CheckCallerMayCreateAsync(user, me, table, alone, serverSetLookupColumns, ct)
                    .ConfigureAwait(false);
                notWritten = answer.Succeeded ? null
                    : answer.ClientFailure is not null ? CouldNotBeChecked
                    : NotPermitted;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[RECORD-CREATE] the check of the mapped {Table}.{Column} faulted; the value is dropped", table, column);
                notWritten = CouldNotBeChecked;
            }

            if (notWritten is null)
                kept[column] = value;
            else
                warnings.Add(Dropped(column, notWritten, defaultColumns));
        }

        // The row as it will be written, asked whole once more: a failure now is no single value's, so it refuses. Task 064: the
        // values copied without the caller's checks are left out of that question, and written.
        var final = kept.Count == mappedValues.Count
            ? new MappingStep(merged, mappedValues, null)
            : await RemapAsync(user, table, callerItem, kept, noun, ct).ConfigureAwait(false);
        if (final.Refusal is not null)
            return final;

        var asked = final.Item!;
        if (copied.Count > 0)
        {
            var checkedValues = kept.Where(kv => !copied.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            var checkedRow = await RemapAsync(user, table, callerItem, checkedValues, noun, ct).ConfigureAwait(false);
            if (checkedRow.Refusal is not null)
                return checkedRow;
            asked = checkedRow.Item!;
        }

        var finalCheck = await CallerWriteAuthorization.CheckCallerMayCreateAsync(user, me, table, asked, serverSetLookupColumns, ct)
            .ConfigureAwait(false);
        return finalCheck.Succeeded
            ? final with { CopiedWithoutCallerChecks = copied.Count }
            : MappingStep.Refused(CallerCheckRefused(finalCheck, noun));
    }

    /// <summary>
    /// A dropped mapped value's warning: the column, why, and nothing of the value or its source (ADR-019). A column in
    /// <paramref name="defaultColumns"/> is a post-mapping default (task 018a, K-7), named as one.
    /// </summary>
    private static RecordCreationWarning Dropped(string column, string why, IReadOnlySet<string>? defaultColumns = null) =>
        defaultColumns?.Contains(column) == true
            ? new(RecordCreationWarning.DefaultValueDroppedCode, column, $"The default value for '{column}' was not written: {why}.")
            : new(RecordCreationWarning.MappedValueDroppedCode, column, $"The mapped value for '{column}' was not written: {why}.");

    // ── Task 018a: references (K-3) and post-mapping defaults (K-7) ───────────────────────────────────────────────────────

    private static readonly IReadOnlySet<string> NoDefaultColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, PostMappingDefault> NoDefaults = new Dictionary<string, PostMappingDefault>();

    /// <summary>
    /// Task 018a fix round (F4-1): the columns that confer access on a row — never an optional reference, whatever a table
    /// declares (the secure flag, the access record, the security business unit, the SPE container).
    /// </summary>
    private static readonly IReadOnlySet<string> AccessConferringColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        AccessFollowsParent.SecureFlagColumn, SecurableEntityRegistry.SecureFlagAttribute, InheritedAccessPermission.Column,
        AccessInheritance.Column, SecurableEntityRegistry.SecurityBusinessUnitAttribute, "sprk_containerid",
    };

    /// <summary>
    /// Task 064 (owner 2026-10-27 boundary 2; UAC-r2 review 2026-11-26): the BFF-owned invariant columns, a closed list. A
    /// mapped value aimed at one is never written without the caller's own checks: step 5 asks it as today and drops it with a
    /// warning when it fails, whatever its source (<see cref="MayCopyWithoutCallerChecks"/>). Most are not mapped at all
    /// (<see cref="ProtectedFromMapping"/>, <see cref="DropAppOnlyRefusedRules"/>). Extends <see cref="AccessConferringColumns"/>
    /// (declared just above in this file, so it is initialised first); the prefix families are
    /// <see cref="CopyInvariantPrefixes"/>, and every column an app-only write is refused
    /// (<see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/>) is one too.
    /// </summary>
    internal static readonly IReadOnlySet<string> CopyInvariantColumns = new HashSet<string>(
        [
            .. AccessConferringColumns,
            .. InheritedAccessPermission.OwnerColumns,
            .. InheritedAccessPermission.CreatorColumns,
            .. CreateTimeFieldMapping.RegardingPairAndResolverColumns,
            RecordOwnershipContext.CoreRecordTypeColumn,
            RecordOwnershipContext.CoreRecordIdColumn,
            "sprk_graphitemid",
            "sprk_graphitemidbound",
            "sprk_isexternal",
        ],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>A post-mapping default: the SDK value the adapter gave (its type is its FR-02 kind) and its item form.</summary>
    internal sealed record PostMappingDefault(object Value, JsonElement ItemValue);

    /// <summary>
    /// Task 018a fix round (F4-1): whether <paramref name="column"/> of <paramref name="table"/> may NEVER be an optional
    /// reference — the "for" person (<see cref="RecordTableRule.ForPerson"/>), a column field mapping never writes
    /// (<see cref="ProtectedFromMapping"/>), the regarding pair and its resolver columns, a filing lookup
    /// (<see cref="IsFilingLookup(string, string)"/>), an access-conferring column, or any Assigned* column. Such a lookup is
    /// the caller's own: one they may not use is refused, never dropped. Asked of every registry entry
    /// (<see cref="RecordTableRule.OptionalReferenceLookups"/>) by the registry tests and of every request by
    /// <see cref="ValidateReferenceLookupColumns"/>.
    /// </summary>
    internal static bool IsNeverAReference(string table, RecordTableRule rule, string column)
    {
        var name = column.Trim();
        return string.Equals(rule.ForPerson?.Column, name, StringComparison.OrdinalIgnoreCase)
            || ProtectedFromMapping(table, rule, serverSetLookupColumns: null).Contains(name)
            || CreateTimeFieldMapping.RegardingPairAndResolverColumns.Contains(name)
            || IsFilingLookup(table, name.ToLowerInvariant())
            || AccessConferringColumns.Contains(name)
            || name.StartsWith("sprk_assigned", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Task 018a fix round (F4-1): a request may mark as references only the lookups its table declares
    /// (<see cref="RecordTableRule.OptionalReferenceLookups"/>) and never one <see cref="IsNeverAReference"/> names. Any
    /// other is the adapter's defect: an <see cref="ArgumentException"/>, thrown before anything is read.
    /// </summary>
    private static void ValidateReferenceLookupColumns(string table, RecordTableRule rule, RecordCreationRequest request)
    {
        if (request.ReferenceLookupColumns is not { Count: > 0 } references)
            return;

        foreach (var reference in references)
        {
            var column = reference?.Trim() ?? string.Empty;
            if (!rule.OptionalReferenceLookups.Contains(column) || IsNeverAReference(table, rule, column))
            {
                throw new ArgumentException(
                    $"'{reference}' is not an optional reference of a {NounOf(table)}: only " +
                    (rule.OptionalReferenceLookups.Count == 0 ? "none" : string.Join(", ", rule.OptionalReferenceLookups.Order(StringComparer.Ordinal))) +
                    " may be dropped with a warning.", nameof(request));
            }
        }
    }

    /// <summary>
    /// The request's post-mapping defaults (<see cref="RecordCreationRequest.PostMappingDefaults"/>), keyed by logical name
    /// (trimmed, lower-case). Each is the adapter's defect, an <see cref="ArgumentException"/> thrown before anything is
    /// read, when: its table maps nothing (<see cref="RecordTableRule.MappingExclusion"/>, as field mapping); two keys name
    /// the same column; it is aimed at a column field mapping may never write (<see cref="ProtectedFromMapping"/>, the
    /// regarding pair and its resolver columns); or its value is in a form a mapping rule could not write either (no Web API
    /// form; a date, whose storage behaviour a default cannot state).
    /// </summary>
    private static IReadOnlyDictionary<string, PostMappingDefault> PostMappingDefaultValues(
        string table, RecordTableRule rule, RecordCreationRequest request)
    {
        if (request.PostMappingDefaults is not { Count: > 0 } supplied)
            return NoDefaults;

        if (rule.MappingExclusion is { } exclusion)
        {
            throw new ArgumentException(
                $"A {NounOf(table)} takes no post-mapping default: field mapping does not apply to it ({exclusion.Name}).", nameof(request));
        }

        var protectedColumns = ProtectedFromMapping(table, rule, request.ServerSetLookupColumns);
        var values = new Dictionary<string, PostMappingDefault>(StringComparer.Ordinal);
        foreach (var (key, value) in supplied)
        {
            var column = key?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(column) || !LogicalNamePattern.IsMatch(column))
                throw new ArgumentException($"A post-mapping default names '{key}', which is not a column's logical name.", nameof(request));

            if (values.ContainsKey(column))
                throw new ArgumentException($"Two post-mapping defaults name '{column}'.", nameof(request));

            if (protectedColumns.Contains(column) || CreateTimeFieldMapping.RegardingPairAndResolverColumns.Contains(column))
            {
                throw new ArgumentException(
                    $"A post-mapping default may not set '{column}' of a {NounOf(table)}: field mapping never writes it.", nameof(request));
            }

            if (value is null or DateTime || ToItemValue(value, dateBehaviour: null) is not { } itemValue)
            {
                throw new ArgumentException(
                    $"The post-mapping default for '{column}' is not a value a mapping rule writes.", nameof(request));
            }

            values[column] = new PostMappingDefault(value, itemValue);
        }

        return values;
    }

    /// <summary>
    /// Task 037 (FR-36): <paramref name="defaults"/> plus the table's copied defaults on the row as mapped
    /// (<see cref="RecordTableRules.CopiedDefaultsFor"/>): each lookup the row binds in the source column, as-is, for a target
    /// the row leaves UNSET — so an explicit null the caller sent is never filled (it is in the row's columns). A default the
    /// request already names for that column is the adapter's and is kept. A source the row leaves unset adds nothing and
    /// is reported as a structured warning: the column stays blank — unless a default the request names fills that source
    /// (task 017, 037 review K2: the copy runs after the defaults merge), which is then copied, as the caller's own.
    /// </summary>
    /// <returns>The defaults, and each (column, source column) pair a copied default was added for — so a copy of a
    /// SERVER-set source can be server-set too (the rule of the owned create this replaced, <c>OwnedChildWrite.CreateAsync</c>,
    /// deleted in 017).</returns>
    internal (IReadOnlyDictionary<string, PostMappingDefault> Defaults, IReadOnlyList<(string Column, string Source)> Copied) WithCopiedDefaults(
        string table, RecordTableRule rule, DataverseWriteItemMapper.MappedItem item,
        IReadOnlyDictionary<string, PostMappingDefault> defaults)
    {
        var fills = RecordTableRules.CopiedDefaultsFor(rule, item);
        if (fills.Count == 0)
            return (defaults, []);

        var copied = new List<(string Column, string Source)>();
        var merged = new Dictionary<string, PostMappingDefault>(defaults, StringComparer.Ordinal);
        foreach (var fill in fills)
        {
            var column = fill.Default.Column.Trim().ToLowerInvariant();
            if (fill.Source is null
                && fill.Default.CopiedFrom?.Trim().ToLowerInvariant() is { } sourceColumn
                && defaults.TryGetValue(sourceColumn, out var sourceDefault)
                && sourceDefault.Value is EntityReference { Id: var defaultId } defaultSource
                && defaultId != Guid.Empty)
            {
                // Task 017 (037 review K2): the copy runs AFTER the adapter's post-mapping defaults are merged — a source the
                // row leaves unset but an adapter default fills is copied too, so the target names the record the source will.
                // Such a copy is never server-set: a default may not name a server-set column (PostMappingDefaultValues), so it
                // is not added to the copies the request's server-set set is widened by; step 5 asks it as the caller's own.
                var copy = new EntityReference(defaultSource.LogicalName, defaultId);
                if (ToItemValue(copy, dateBehaviour: null) is { } copyValue)
                {
                    merged.TryAdd(column, new PostMappingDefault(copy, copyValue));
                }
                else
                {
                    _logger.LogWarning(
                        "copied_default_value_unconvertible: entity={Entity} column={Column} source={Source} — the source's default " +
                        "has no Web API form, so the column stays blank (task 017, 037 review K2)",
                        table, column, fill.Default.CopiedFrom);
                }

                continue;
            }

            if (fill.Source is not { } source)
            {
                _logger.LogWarning(
                    "copied_default_source_unset: entity={Entity} column={Column} source={Source} — the create leaves both " +
                    "unset, so the column stays blank (task 037, FR-36)",
                    table, column, fill.Default.CopiedFrom);
                continue;
            }

            var value = new EntityReference(source.RelatedTable, source.RecordId);
            // A default the request names for the column is the adapter's: it is kept, and is never made server-set.
            if (ToItemValue(value, dateBehaviour: null) is { } itemValue && merged.TryAdd(column, new PostMappingDefault(value, itemValue)))
                copied.Add((column, source.Column));
        }

        return (merged, copied);
    }

    /// <summary>
    /// The defaults the row still lacks after step 3 — FR-02's "not supplied", as <see cref="CreateTimeFieldMapping.ApplyFillOnly"/>
    /// tests it: a flag or a choice (single or multi-select) is supplied whenever its key is present, an explicit null
    /// included; any other column is supplied unless absent, null, blank text, or a lookup with no id. A caller's value or a
    /// mapped one always wins.
    /// </summary>
    private static Dictionary<string, PostMappingDefault> DefaultsToFill(
        string table, DataverseWriteItemMapper.MappedItem item, IReadOnlyDictionary<string, PostMappingDefault> defaults)
    {
        var row = CallerEntity(table, item);
        var unfilled = new Dictionary<string, PostMappingDefault>(StringComparer.Ordinal);
        foreach (var (column, value) in defaults)
        {
            var present = row.Attributes.TryGetValue(column, out var held);
            var supplied = value.Value is bool or OptionSetValue or OptionSetValueCollection
                ? present
                : present && held switch
                {
                    null => false,
                    string text => !string.IsNullOrWhiteSpace(text),
                    EntityReference reference => reference.Id != Guid.Empty,
                    _ => true,
                };
            if (!supplied)
                unfilled[column] = value;
        }

        return unfilled;
    }

    /// <summary>
    /// The defaults fill: step 3½ (task 018a, K-7) over the step-3 item, and the strip's re-fill over the columns it removed
    /// (DI-024, <see cref="RefillDisplacedDefaultsAsync"/>). The defaults <paramref name="item"/> still lacks
    /// (<see cref="DefaultsToFill"/>, fill-only), only those the table can take (<see cref="FittingDefaultsAsync"/>), mapped over
    /// <paramref name="item"/> (<see cref="MapMergedAsync"/>). Returns the columns it set out to fill (each named as a default in
    /// any warning) and the row with the defaults filled, or <see langword="null"/> when none was.
    /// </summary>
    private async Task<(IReadOnlySet<string> Columns, MappingStep? Filled)> FillDefaultsAsync(
        IDataverseUserClient user, string table, DataverseWriteItemMapper.MappedItem item,
        IReadOnlyDictionary<string, PostMappingDefault> defaults, List<RecordCreationWarning> warnings, CancellationToken ct)
    {
        var unfilled = DefaultsToFill(table, item, defaults);
        if (unfilled.Count == 0)
            return (NoDefaultColumns, null);

        var defaultColumns = unfilled.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Fix round (F4-3): only what the table can take, by field mapping's own checks; the rest dropped, named.
        var fitting = await FittingDefaultsAsync(user, table, unfilled, defaultColumns, warnings, ct).ConfigureAwait(false);
        if (fitting.Count == 0)
            return (defaultColumns, null);

        // Fix round (K-4): mapped over the item, so a default that does not map costs only itself — the item and its mapped
        // values stand whatever the defaults come to.
        MappingStep withDefaults;
        var warningsBeforeMerge = warnings.Count;
        try
        {
            withDefaults = await MapMergedAsync(user, table, item, fitting, warnings, ct, defaultColumns).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A fault costs the defaults only: none is written, each named; the row goes on (as a mapping fault maps nothing,
            // NFR-01 — a value that could not be checked is never written).
            _logger.LogWarning(ex, "[RECORD-CREATE] the post-mapping defaults of a {Table} could not be mapped; none is written",
                table);

            // Re-check K-2: what the faulted merge had already said about single defaults no longer applies — each default is
            // named once.
            warnings.RemoveRange(warningsBeforeMerge, warnings.Count - warningsBeforeMerge);
            foreach (var column in fitting.Keys)
                warnings.Add(Dropped(column, CouldNotBeChecked, defaultColumns));
            withDefaults = MappingStep.Unmapped(item);
        }

        return (defaultColumns, withDefaults is { Item: not null, Values.Count: > 0 } ? withDefaults : null);
    }

    /// <summary>
    /// Task 018a fix round (F4-3): the unfilled defaults the table can take, judged by field mapping's own checks on the
    /// target columns read as the caller (<see cref="TargetAttributesAsync"/>, <see cref="Fits"/>): a column that does not
    /// exist or takes no value on create, or a value of the wrong kind, is dropped with
    /// <see cref="RecordCreationWarning.DefaultValueDroppedCode"/> — never a fault that fails the create. Metadata that
    /// cannot be read drops every default ("it could not be checked").
    /// </summary>
    private async Task<Dictionary<string, JsonElement>> FittingDefaultsAsync(
        IDataverseUserClient user, string table, IReadOnlyDictionary<string, PostMappingDefault> unfilled,
        IReadOnlySet<string> defaultColumns, List<RecordCreationWarning> warnings, CancellationToken ct)
    {
        IReadOnlyDictionary<string, TargetAttribute>? attributes;
        try
        {
            attributes = await TargetAttributesAsync(user, table, unfilled.Keys.ToArray(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-CREATE] the {Table} columns of the post-mapping defaults could not be read; none is written",
                table);
            attributes = null;
        }

        var fitting = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (column, value) in unfilled.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var notWritten = attributes is null ? CouldNotBeChecked
                : !attributes.TryGetValue(column, out var attribute) || !attribute.ValidForCreate ? NoSuchColumn
                : !Fits(attribute.Type, value.Value) ? CannotTakeValue
                : null;
            if (notWritten is null)
                fitting[column] = value.ItemValue;
            else
                warnings.Add(Dropped(column, notWritten, defaultColumns));
        }

        return fitting;
    }

    /// <summary>
    /// Task 018a (K-3): each lookup of <paramref name="item"/> that <paramref name="references"/> names, asked ALONE as the
    /// caller (the check a mapped value gets, <see cref="CallerWriteAuthorization.CheckCallerMayCreateAsync"/>). One the caller
    /// may not use, or whose check faulted or could not be answered, is dropped with a warning naming the column — the same
    /// words for "not permitted" and "does not exist", so a dropped reference tells nothing about the record. A FILING lookup
    /// (<see cref="IsFilingLookup(string, DataverseWriteItemMapper.MappedLookup)"/>) and a server-set lookup are never
    /// references: they are left for step 5 (and step 6) to judge as the caller's own. What is left is mapped again as the
    /// caller; a mapping Dataverse refuses then is that refusal.
    /// </summary>
    private async Task<MappingStep> DropUnusableReferencesAsync(
        string table, IDataverseUserClient user, Guid me, DataverseWriteItemMapper.MappedItem item, IReadOnlySet<string> references,
        IReadOnlySet<string>? serverSetLookupColumns, string noun, List<RecordCreationWarning> warnings, CancellationToken ct)
    {
        var named = references.Select(c => c.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var serverSet = serverSetLookupColumns ?? NoDefaultColumns;
        var dropped = new List<string>();
        foreach (var lookup in item.Lookups)
        {
            if (!named.Contains(lookup.Column) || serverSet.Contains(lookup.Column) || IsFilingLookup(table, lookup))
                continue;

            var alone = new DataverseWriteItemMapper.MappedItem("{}", [lookup.Column]) { Lookups = [lookup] };
            string? notWritten;
            try
            {
                var answer = await CallerWriteAuthorization.CheckCallerMayCreateAsync(user, me, table, alone, serverSetLookupColumns, ct)
                    .ConfigureAwait(false);
                notWritten = answer.Succeeded ? null
                    : answer.ClientFailure is not null ? CouldNotBeChecked
                    : NotUsable;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[RECORD-CREATE] the check of the reference {Table}.{Column} faulted; the value is dropped",
                    table, lookup.Column);
                notWritten = CouldNotBeChecked;
            }

            if (notWritten is null)
                continue;

            dropped.Add(lookup.Column);
            warnings.Add(new RecordCreationWarning(RecordCreationWarning.ReferenceValueDroppedCode, lookup.Column,
                $"The value you chose for '{lookup.Column}' was not written: {notWritten}; the {noun} was created without it."));
        }

        if (dropped.Count == 0)
            return new MappingStep(item, NoMappedValues, null);

        var remapped = await DataverseWriteItemMapper.MapAsync(user, table, MergedItem(item, dropped, NoMappedValues), ct)
            .ConfigureAwait(false);
        return remapped switch
        {
            { Item: { } kept } => new MappingStep(kept, NoMappedValues, null),
            { ClientFailure: { } failure } => MappingStep.Refused(Upstream(failure, noun)),
            _ => MappingStep.Refused(new RecordCreationRefusal(RecordCreationRefusalKind.Invalid,
                RecordCreationRefusal.InvalidPayloadCode, remapped.ValidationError ?? $"The {noun} could not be mapped.")),
        };
    }

    /// <summary>
    /// The caller's item as SDK attributes — lookups as <see cref="EntityReference"/>, the pair id as text, clears as
    /// <c>null</c> — the fill-only snapshot's and the source resolver's input.
    /// </summary>
    private static Entity CallerEntity(string table, DataverseWriteItemMapper.MappedItem item)
    {
        var entity = new Entity(table);
        using (var body = JsonDocument.Parse(item.JsonBody))
        {
            foreach (var property in body.RootElement.EnumerateObject())
            {
                if (property.Name.Contains('@', StringComparison.Ordinal))
                    continue; // a lookup's bind or clear: taken from Lookups and ClearedColumns below

                entity[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    JsonValueKind.Number => property.Value.TryGetDecimal(out var number) ? number : property.Value.GetRawText(),
                    _ => property.Value.GetRawText(),
                };
            }
        }

        foreach (var lookup in item.Lookups)
            entity[lookup.Column] = new EntityReference(lookup.RelatedTable, lookup.RecordId);
        foreach (var cleared in item.ClearedColumns)
        {
            if (!entity.Attributes.ContainsKey(cleared))
                entity[cleared] = null;
        }

        return entity;
    }

    /// <summary>
    /// The item <see cref="DataverseWriteItemMapper.MapAsync"/> maps: the caller's values except <paramref name="notFromCaller"/>
    /// (the columns the mapped values fill — a column the caller left empty or cleared), then <paramref name="mapped"/>.
    /// </summary>
    private static JsonElement MergedItem(
        DataverseWriteItemMapper.MappedItem caller, IEnumerable<string> notFromCaller, IEnumerable<KeyValuePair<string, JsonElement>> mapped)
    {
        var skip = new HashSet<string>(notFromCaller, StringComparer.OrdinalIgnoreCase);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            var plain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var body = JsonDocument.Parse(caller.JsonBody))
            {
                foreach (var property in body.RootElement.EnumerateObject())
                {
                    if (property.Name.Contains('@', StringComparison.Ordinal))
                        continue; // a lookup's bind or clear: written from Lookups and ClearedColumns below
                    plain.Add(property.Name);
                    if (!skip.Contains(property.Name))
                        property.WriteTo(writer);
                }
            }

            foreach (var lookup in caller.Lookups.Where(l => !skip.Contains(l.Column)))
            {
                writer.WriteStartObject(lookup.Column);
                writer.WriteString("relatedTable", lookup.RelatedTable);
                writer.WriteString("recordId", lookup.RecordId.ToString("D"));
                writer.WriteEndObject();
            }

            foreach (var cleared in caller.ClearedColumns.Where(c => !plain.Contains(c) && !skip.Contains(c)))
                writer.WriteNull(cleared); // a lookup's clear (its bind is the navigation property's, re-derived)

            foreach (var (column, value) in mapped)
            {
                writer.WritePropertyName(column);
                value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var merged = JsonDocument.Parse(stream.ToArray());
        return merged.RootElement.Clone();
    }

    /// <summary>The record-type catalog read AS THE CALLER (the resolver's delegate): the table a type row names, or <c>null</c>.</summary>
    private static async Task<string?> RecordTypeTableAsync(IDataverseUserClient user, Guid typeId, CancellationToken ct)
    {
        var row = await user.GetAsync(
                $"{OwnedChildWrite.RecordTypeEntitySet}({typeId:D})?$select={OwnedChildWrite.RecordTypeLogicalNameColumn}", ct)
            .ConfigureAwait(false);
        return row.IsSuccess
               && row.Body is { } body
               && body.TryGetProperty(OwnedChildWrite.RecordTypeLogicalNameColumn, out var name)
               && name.ValueKind == JsonValueKind.String
            ? name.GetString()
            : null;
    }

    /// <summary>The target columns' type and create-validity, read AS THE CALLER; <c>null</c> when Dataverse did not answer.</summary>
    private static async Task<IReadOnlyDictionary<string, TargetAttribute>?> TargetAttributesAsync(
        IDataverseUserClient user, string table, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        var filter = string.Join(" or ", columns.Select(c => $"LogicalName eq '{c}'"));
        var response = await user.GetAsync(
                $"EntityDefinitions(LogicalName='{table}')/Attributes?$select=LogicalName,AttributeType,IsValidForCreate" +
                $"&$filter={Uri.EscapeDataString(filter)}", ct)
            .ConfigureAwait(false);
        if (!response.IsSuccess || response.Body is not { } body
            || !body.TryGetProperty("value", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var attributes = new Dictionary<string, TargetAttribute>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in list.EnumerateArray())
        {
            if (attribute.TryGetProperty("LogicalName", out var name) && name.ValueKind == JsonValueKind.String
                && attribute.TryGetProperty("AttributeType", out var type) && type.ValueKind == JsonValueKind.String)
            {
                attributes[name.GetString()!] = new TargetAttribute(type.GetString()!,
                    attribute.TryGetProperty("IsValidForCreate", out var valid) && valid.ValueKind == JsonValueKind.True);
            }
        }

        return attributes;
    }

    /// <summary>
    /// How each date column stores a date (<c>DateTimeBehavior</c>: <c>DateOnly</c>, <c>UserLocal</c>,
    /// <c>TimeZoneIndependent</c>), read AS THE CALLER — a date-only column takes <c>yyyy-MM-dd</c> on the Web API, any other
    /// a UTC timestamp. <c>null</c> when Dataverse did not answer.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, string>?> DateBehavioursAsync(
        IDataverseUserClient user, string table, IReadOnlyCollection<string> columns, CancellationToken ct)
    {
        var filter = string.Join(" or ", columns.Select(c => $"LogicalName eq '{c}'"));
        var response = await user.GetAsync(
                $"EntityDefinitions(LogicalName='{table}')/Attributes/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata" +
                $"?$select=LogicalName,DateTimeBehavior&$filter={Uri.EscapeDataString(filter)}", ct)
            .ConfigureAwait(false);
        if (!response.IsSuccess || response.Body is not { } body
            || !body.TryGetProperty("value", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var behaviours = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in list.EnumerateArray())
        {
            if (attribute.TryGetProperty("LogicalName", out var name) && name.ValueKind == JsonValueKind.String
                && attribute.TryGetProperty("DateTimeBehavior", out var behaviour) && behaviour.ValueKind == JsonValueKind.Object
                && behaviour.TryGetProperty("Value", out var kind) && kind.ValueKind == JsonValueKind.String)
            {
                behaviours[name.GetString()!] = kind.GetString()!;
            }
        }

        return behaviours;
    }

    /// <summary>Whether a mapped SDK value fits a column of <paramref name="attributeType"/> (the Web API's <c>AttributeType</c>).</summary>
    internal static bool Fits(string attributeType, object? value) => attributeType switch
    {
        "String" or "Memo" => value is string,
        "Integer" => value is int,
        "BigInt" => value is int or long,
        "Decimal" or "Double" or "Money" => value is int or long or decimal or double or Money,
        "Boolean" => value is bool,
        "Picklist" or "State" or "Status" => value is OptionSetValue,
        "Virtual" => value is OptionSetValueCollection, // a multi-select choice
        "DateTime" => value is DateTime,
        "Lookup" or "Customer" => value is EntityReference,
        _ => false,
    };

    /// <summary>
    /// A mapped SDK value as the create's item value (<see cref="DataverseWriteItemMapper"/>'s contract): a lookup as
    /// <c>{relatedTable, recordId}</c>, a choice as its number, money as its amount, a multi-select choice as its
    /// comma-separated numbers, a date as the column stores it. <c>null</c> for a value the Web API has no form for.
    /// </summary>
    internal static JsonElement? ToItemValue(object? value, string? dateBehaviour)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            switch (value)
            {
                case string text:
                    writer.WriteStringValue(text);
                    break;
                case bool flag:
                    writer.WriteBooleanValue(flag);
                    break;
                case int whole:
                    writer.WriteNumberValue(whole);
                    break;
                case long big:
                    writer.WriteNumberValue(big);
                    break;
                case decimal number:
                    writer.WriteNumberValue(number);
                    break;
                case double real when double.IsFinite(real):
                    writer.WriteNumberValue(real);
                    break;
                case Money money:
                    writer.WriteNumberValue(money.Value);
                    break;
                case OptionSetValue option:
                    writer.WriteNumberValue(option.Value);
                    break;
                case OptionSetValueCollection options when options.Count > 0:
                    writer.WriteStringValue(string.Join(",", options.Select(o => o.Value.ToString(CultureInfo.InvariantCulture))));
                    break;
                case DateTime date:
                    writer.WriteStringValue(string.Equals(dateBehaviour, "DateOnly", StringComparison.Ordinal)
                        ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : (date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date)
                            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                    break;
                case EntityReference reference when reference.Id != Guid.Empty && !string.IsNullOrWhiteSpace(reference.LogicalName):
                    writer.WriteStartObject();
                    writer.WriteString("relatedTable", reference.LogicalName.Trim().ToLowerInvariant());
                    writer.WriteString("recordId", reference.Id.ToString("D"));
                    writer.WriteEndObject();
                    break;
                default:
                    return null;
            }
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    /// <summary>
    /// A rule with its target and its source as logical names (trimmed, lower-case): the caller's columns are logical names, so
    /// a rule spelled <c>"  SPRK_Name "</c> sees the caller's <c>sprk_name</c> as supplied (fill-only), and one aimed at a
    /// protected column is refused whatever its spelling. Task 064d: Dataverse names every column in lower case, so the
    /// source's column is found, and asked about for field security, by the same name. A copy: the profile reader's rules are
    /// never changed.
    /// </summary>
    internal static FieldMappingRuleEntity NormalizedRule(FieldMappingRuleEntity rule) => new()
    {
        Id = rule.Id,
        Name = rule.Name,
        ProfileId = rule.ProfileId,
        SourceField = rule.SourceField?.Trim().ToLowerInvariant()!,
        SourceFieldType = rule.SourceFieldType,
        TargetField = rule.TargetField?.Trim().ToLowerInvariant()!,
        TargetFieldType = rule.TargetFieldType,
        MappingType = rule.MappingType,
        CompatibilityMode = rule.CompatibilityMode,
        IsRequired = rule.IsRequired,
        DefaultValue = rule.DefaultValue,
        Expression = rule.Expression,
        IsCascadingSource = rule.IsCascadingSource,
        ExecutionOrder = rule.ExecutionOrder,
        IsActive = rule.IsActive,
        SyncMode = rule.SyncMode,
    };
}
