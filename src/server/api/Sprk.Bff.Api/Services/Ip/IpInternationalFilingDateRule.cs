using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1: the BFF's side of the filing date rule of a right that takes it from its parent (<see cref="IpInternationalFilingDate"/>, the
/// one decision). It holds the create's pre-write rule (<see cref="CreateRule"/>) and the reads the typed changes share
/// (<see cref="IpBaseDateChange"/>, <see cref="IpKeyFieldChange"/>): the filing type's route and the parent, AS THE CALLER; then, for two questions only, whether a
/// parent they opened without a filing type or without a date has one stored (<see cref="ParentAsync"/>), as the application.
/// </summary>
/// <remarks>
/// <para><b>The create</b> (every one, a wizard's member included). A right that gives no filing date gets the one recorded on its PCT
/// application; the same date is admitted; another one is 400 <see cref="IpErrorCodes.FilingDateNotPct"/>. With none recorded, the entry day and a
/// later day are 400 <see cref="IpErrorCodes.FilingDateIsEntryDate"/> and <see cref="IpErrorCodes.FilingDateAfterEntry"/>. A validation and
/// a unitary patent get the date of their European patent the same way (<see cref="IpErrorCodes.FilingDateNotEuropean"/>); with none recorded, any date is
/// admitted. It runs after the
/// classification, which refuses a parent that is missing or not read; a read that faults here is 500 <see cref="IpErrorCodes.CheckFailed"/>.</para>
/// <para><b>Not in <see cref="IpRightChecks"/></b>: the key-field change runs that list on every change, and it asks this rule only for a change of
/// the parent or the filing type.</para>
/// <para><b>Limit.</b> The parent is read before the right is written. What was read may be used for <see cref="MaxParentAge"/>, measured from before the
/// read (<see cref="WriteTimeLimit"/>): the create, the typed changes and the copy of a corrected date send nothing later than that. A right that is written
/// within it with a date that changed in between is found by the follow-up (<see cref="IpFactsChangedJob.LateAfter"/>), not here. A right on another route, or
/// with no parent, has no limit on the create.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="IpBaseDateRule"/> asks which date an active right needs.
/// (2) Extension: this rule sets a value, holds in every stage and reads the parent, none of which that rule does. (3) Cost of doing nothing: a
/// right entered from the PCT is created with no filing date, or with one that is not the international one.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; a refusal names dates, never a value.</para>
/// </remarks>
internal static class IpInternationalFilingDateRule
{
    /// <summary>The rule's name.</summary>
    internal const string RuleCode = "IpInternationalFilingDate";

    /// <summary>The refusal of a change by a person who can't open the right's parent: the whole text, the same for every change of these fields.</summary>
    internal const string FromPctDetail = "The filing date comes from the PCT application, which you can't open.";

    /// <summary>The same refusal for a validation or a unitary patent: the whole text, the same for every change of these fields.</summary>
    internal const string FromEuropeanDetail = "The filing date comes from the European patent, which you can't open.";

    /// <summary>The refusal of a filing type change that does not name the filing date, when that comes from elsewhere after it: the whole text.</summary>
    internal const string RequiredWithTypeDetail = "Give the filing date for the new filing type.";

    /// <summary>The refusal of a filing type or parent change that would move the date the right's creating Action runs from, when that date is the right's own
    /// before the change.</summary>
    internal const string HasActionDetail =
        "The right has an Action that runs from the filing date. Change the filing date on its own, in a separate change. Nothing was changed.";

    /// <summary>The same refusal for a right that takes its filing date from its parent before the change.</summary>
    internal const string HasActionFromParentDetail =
        "The right has an Action that runs from the filing date, so a change that brings another filing date can't be saved here. Nothing was changed.";

    /// <summary>The server-log code of a read that faulted on the create (<see cref="PreWriteRefusal.LogCode"/>, Warning).</summary>
    internal const string ReadFaultCode = "ip_filing_date.read_fault";

    /// <summary>The server-log code of a create whose filing type's route is not a known one, or whose parent's type or dates could not be read.</summary>
    internal const string NotReadCode = "ip_filing_date.not_read";

    /// <summary>The server-log code of a create whose parent the caller can't open, or holds a filing type or a filing date their read does not show.</summary>
    internal const string ParentNotOpenCode = "ip_filing_date.parent_not_open";

    /// <summary>The server-log code of a create that came to its write later than <see cref="MaxParentAge"/> after the read of the parent.</summary>
    internal const string TooLateCode = "ip_filing_date.parent_read_too_long_ago";

    /// <summary>How long what was read of a right's parent may be used for a write, from before the read to directly before the send.</summary>
    internal static readonly TimeSpan MaxParentAge = TimeSpan.FromMinutes(5);

    private const string RouteColumn = "sprk_route";

    /// <summary>The create path's pre-write rule over <see cref="CheckCreateAsync"/>: registered on the right after its checks, before the base-date rule.</summary>
    internal static readonly PreWriteRule CreateRule = IpRuleRow.Rule(
        new NamedRule(RuleCode,
            "spaarke-ip-module-r1: the filing date of a right on a phase route is the one recorded on its PCT application, and that of a validation or a " +
            "unitary patent the one on its European patent, set when the create gives none; with none recorded, that of a right on a phase route is before the " +
            "national-phase entry date. Read as the caller, and whether a parent without a date has one stored as the application; fails closed. Create only."),
        CheckCreateAsync);

    /// <summary>The create-path core: the row as it will be created, read through <paramref name="read"/> (the create's caller reader).</summary>
    internal static async Task<PreWriteResult> CheckCreateAsync(IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            || row.Lookup(IpIdentity.FilingTypeColumn) is not { } filingTypeId)
        {
            return PreWriteResult.Admit;
        }

        IpFilingDateOrigin? origin;
        IpPctParent? parent;
        PreWriteTimeLimit? limit = null;
        try
        {
            origin = await OriginAsync(read.ToShared(), filingTypeId, ct).ConfigureAwait(false);
            if (origin == IpFilingDateOrigin.Own)
                return PreWriteResult.Admit;
            var parentId = row.Lookup(IpClassificationRules.ParentColumn);
            if (parentId is not null)
                limit = new(WriteTimeLimit.Starting(row.Clock, MaxParentAge), Undecided(TooLateCode));
            parent = origin is { } known
                ? await ParentAsync(read.ToShared(), row.StoredFilingDate, row.StoredParentType, known, parentId, ct).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return CheckFailed(ReadFaultCode);
        }

        if (origin is not { } from || parent is null
            || !IpInternationalFilingDate.TryReadDate(row.Values.GetValueOrDefault(IpBaseDateMap.FilingDateColumn), out var filingDate)
            || !IpInternationalFilingDate.TryReadDate(row.Values.GetValueOrDefault(IpBaseDateMap.NationalPhaseEntryDateColumn), out var entryDate))
        {
            return CheckFailed(NotReadCode);
        }

        // An empty filing date on a create is none given, not a clear.
        var decision = IpInternationalFilingDate.Decide(from, parent, namesFilingDate: filingDate is not null, filingDate, entryDate);
        return decision.Kind switch
        {
            IpFilingDateDecisionKind.Admit => PreWriteResult.Admit with { Limit = limit },
            IpFilingDateDecisionKind.Set => PreWriteResult.Add(new Dictionary<string, object?>
            {
                [IpBaseDateMap.FilingDateColumn] = Text(decision.Date!.Value),
            }) with
            { Limit = limit },
            IpFilingDateDecisionKind.Refuse => PreWriteResult.Refuse(PreWriteRefusal.Refused(decision.Code!,
                $"{IpInternationalFilingDate.Detail(decision.Code!)} Nothing was created.")),
            _ => CheckFailed(ParentNotOpenCode),
        };
    }

    private static PreWriteResult CheckFailed(string logCode) => PreWriteResult.Refuse(Undecided(logCode));

    private static PreWriteRefusal Undecided(string logCode) =>
        PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, IpBaseDateRule.CreateCheckFailedDetail) with { LogCode = logCode };

    /// <summary>A date as the Web API takes a date-only column.</summary>
    internal static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // =====================================================================================
    // The reads: as the caller, and what a parent has stored as the application
    // =====================================================================================

    /// <summary>The filing date right <paramref name="rightId"/> holds, by the application's read; <c>null</c> when it could not be read. A fault is thrown.</summary>
    internal delegate Task<(long Version, DateOnly? Date)?> StoredFilingDate(Guid rightId, CancellationToken ct);

    /// <summary>The application's read of a right's filing date (<see cref="IpKeyFieldChange.StoredBaseDateAsApplicationAsync"/>), for <see cref="ParentAsync"/>.</summary>
    internal static StoredFilingDate ApplicationReads(Spaarke.Dataverse.IGenericEntityService entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return (id, ct) => IpKeyFieldChange.StoredBaseDateAsApplicationAsync(id, IpBaseDateMap.FilingDateColumn, entities, ct);
    }

    /// <summary>
    /// The application's answer whether a right has a filing type stored, for a parent the caller opened without one. A read that fails, or finds no row, is no
    /// answer. The filing type itself goes nowhere from here.
    /// </summary>
    internal static IpFilingTypeReader.StoredFilingType StoredTypeReads(Spaarke.Dataverse.IGenericEntityService entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return async (id, ct) =>
        {
            try
            {
                var row = await entities.RetrieveAsync(IpFamilyInvariant.RightTable, id, [IpIdentity.FilingTypeColumn], ct).ConfigureAwait(false);
                return row is null ? null : row.Attributes.TryGetValue(IpIdentity.FilingTypeColumn, out var type) && type is not null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return null;
            }
        };
    }

    /// <summary>
    /// The caller's own reads for a typed change: rights and filing types. A row they may not read and a row that is not found are both
    /// <c>null</c> (missing) and nothing is asked as the application. Any other failed read throws.
    /// </summary>
    internal static IpRecordLookup CallerReads(IDataverseUserClient user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return async (table, id, columns, ct) =>
        {
            var set = table == IpFamilyInvariant.RightTable ? "sprk_iprights"
                : table == IpIdentity.FilingTypeTable ? "sprk_ipfilingtype_refs"
                : throw new ArgumentOutOfRangeException(nameof(table), table, "Not a table this rule reads.");
            var read = await user.GetAsync($"{set}({id:D})?$select={string.Join(",", columns)}", ct).ConfigureAwait(false);
            if (read is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } values })
            {
                var row = new Entity(table, id);
                foreach (var column in columns)
                {
                    row[column] = values.TryGetProperty(column, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                        ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
                        : null;
                }

                return row;
            }

            return !read.IsSuccess && read.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                ? null
                : throw new InvalidOperationException("The record could not be read as the caller.");
        };
    }

    /// <summary>A date column of a stored row in the Web API's shape: as the caller read it, or with the application's dates in it
    /// (<see cref="IpKeyFieldChange.StoredStatusRefusalAsync"/>); <c>false</c> when what it holds is not a date.</summary>
    internal static bool TryReadStoredDate(JsonElement row, string column, out DateOnly? date)
    {
        date = null;
        return !row.TryGetProperty(column, out var value)
               || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
               || (value.ValueKind == JsonValueKind.String && IpInternationalFilingDate.TryReadDate(value.GetString(), out date));
    }

    /// <summary>The refusal of a change by a person who can't open the parent the filing date comes from: the code and the whole text.</summary>
    internal static (string Code, string Detail) CantOpen(IpFilingDateOrigin origin) => origin == IpFilingDateOrigin.EuropeanPatent
        ? (IpErrorCodes.FilingDateFromEuropean, FromEuropeanDetail)
        : (IpErrorCodes.FilingDateFromPct, FromPctDetail);

    /// <summary>Where the filing date of a right with this filing type comes from, by the type's route; <c>null</c> when it could not be read, is empty or is
    /// not one of the known routes (<see cref="IpInternationalFilingDate.KnownOriginOf"/>). With no filing type: from the right itself.</summary>
    internal static async Task<IpFilingDateOrigin?> OriginAsync(IpRecordLookup? read, Guid? filingTypeId, CancellationToken ct)
    {
        if (filingTypeId is not { } id)
            return IpFilingDateOrigin.Own;
        var (state, row) = await IpFilingTypeReader.ReadRowAsync(read, IpIdentity.FilingTypeTable, id, [RouteColumn], ct).ConfigureAwait(false);
        return state == IpRecordReadState.Read ? IpInternationalFilingDate.KnownOriginOf(IpFilingTypeReader.NumberOf(row!, RouteColumn)) : null;
    }

    /// <summary>
    /// The parent as the decision takes it: none, one the caller can't open (<see cref="IpPctParent.Unreadable"/>), or read. <c>null</c> when the
    /// parent was opened and its filing type or filing date could not be read. A read that faults throws.
    /// </summary>
    /// <remarks>The caller's read comes first. When it opened a parent and showed no filing type, <paramref name="storedType"/> is asked, as the application,
    /// whether one is stored. Only when it opened a parent of the type <paramref name="origin"/> names and showed no filing date is
    /// <paramref name="storedDate"/> asked the same of the date. One that is stored, and a filing type nobody can say of, is the answer of a parent the caller can't
    /// open: "none recorded" is said only of a parent that has none. The filing type and the date go nowhere from here: not into the decision, an answer or a log.</remarks>
    internal static async Task<IpPctParent?> ParentAsync(
        IpRecordLookup? read, StoredFilingDate? storedDate, IpFilingTypeReader.StoredFilingType? storedType, IpFilingDateOrigin origin, Guid? parentId,
        CancellationToken ct)
    {
        if (parentId is not { } id)
            return IpPctParent.None;
        var parent = await IpFilingTypeReader.ReadParentRightAsync(read, id, storedType ?? IpRuleFactAdapters.NotKnown, ct).ConfigureAwait(false);
        if (parent.State != IpRecordReadState.Read)
            return IpPctParent.Unreadable;
        if (parent.Value!.FilingDate is not { State: IpReadState.Read } date)
            return null;
        var filed = date.Value?.Date;
        if (parent.Value.FilingTypeId is not { } filingType)
            return IpPctParent.Of(null, filed);
        var code = await IpFilingTypeReader.ReadFilingTypeCodeAsync(read, filingType, ct).ConfigureAwait(false);
        if (code.State != IpRecordReadState.Read)
            return null;
        if (filed is null && IpInternationalFilingDate.IsOrigin(origin, code.Value))
        {
            if (storedDate is null || await storedDate(id, ct).ConfigureAwait(false) is not { } stored)
                return null;
            if (stored.Date is not null)
                return IpPctParent.Unreadable;
        }

        return IpPctParent.Of(code.Value, filed);
    }
}
