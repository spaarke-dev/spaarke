using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): what is behind <c>GET /api/ip/admin/unfinished</c>, the administrators' list of what stays unfinished on
/// IP rights. It reads everything fresh, stores nothing and writes nothing.
/// </summary>
/// <remarks>
/// <para><b>Seven sources</b>, each found as the application:</para>
/// <list type="number">
/// <item>the change requests (<see cref="IpProcessingJobStore.UnfinishedRowsAsync"/>): open for <see cref="IpFactsChangedJob.OldAfter"/> or longer
/// (<see cref="ChangeOpen"/>; with <see cref="IpPctFilingDateCorrection.SettingOffCode"/> when only the setting of the copy holds it back, which is no
/// fault), and one entry, without a right, for all the rows that can't be used (<see cref="ChangeNotUsable"/>). A change that did not happen gives no entry (<see cref="DidNotHappen"/>);</item>
/// <item>rights that hold another filing date than the right directly above them that it comes from, or none while that one has one
/// (<see cref="OtherFilingDate"/>), compared as they are now: phase rights with their PCT application, validations and unitary patents with their European
/// patent. One without a date is compared with nothing: the date of the right below is then a person's;</item>
/// <item>rights the engine refused (<see cref="EngineRefused"/>), from open requests and from those closed with status Failed;</item>
/// <item>statements "closed by mistake" and settlements that are not trusted, and answers that differ, as <see cref="IpClosedByMistakeReader"/> says;</item>
/// <item>rights with a creating Action of another filing type than they have (<see cref="FilingTypeAction"/>), worded by the filing type change's own decision
/// (<see cref="IpKeyFieldChange.DecideAction"/>): an Action that is left, and one a person deleted earlier. No mark of a deleted Action is stored yet
/// (<see cref="IpCreatingActionWriter.NoDeletedMark"/>), so the second has no entries today;</item>
/// <item>rights that state "No priority claimed" and have a claimed priority link (<see cref="PriorityStatement"/>). A right that takes the answer of the right above it
/// has no entry of its own;</item>
/// <item>rights that are not closed and have a renewal period with the outcome Not paid (<see cref="NotPaidNotClosed"/>). A period that a reinstatement left behind
/// (<see cref="IpRenewalHistory.IsSkipped"/>) is not one of them.</item>
/// </list>
/// <para><b>What the caller sees.</b> Each right is then read AS THE CALLER (id and name). Only a right they can read is in the answer. An entry that is decided
/// on, or takes something from, another right as well needs that right too: a right with another filing date is shown only to a caller who can also read the
/// PCT application or European patent it is compared with, and a statement or true outcome only to one who can read every right that its records and its renewal name. An entry about a statement or true outcome, and one of <see cref="NotPaidNotClosed"/>, also
/// follows the caller's rights on the renewal rows of those rights (<see cref="IpRenewalReadRights.HeldAsync"/>, asked once for each right, before the answer is
/// made): without them it is one that is not shown, as for a right they can't read. The time of a refusal comes from the change request of
/// the changed right, and is given only to a caller who can read that one. When there is at least one entry that is not shown, the answer has one general mark
/// (<see cref="Answer.OthersExist"/>): no number, no kind, not beside a right. An entry of <see cref="PriorityStatement"/> is shown to a caller who can read its right and the
/// other right of at least one of its links, and one that is not shown is not part of the mark. The caller's read is made also when nothing was found, so its failure says nothing
/// about what exists; the log has ids and codes only.</para>
/// <para><b>Said, never shown as empty.</b> A source that could not be read, or not all of it, is named by its kinds (<see cref="Answer.NotRead"/>); the entries
/// of the others are shown. A source with more than its limit sets <see cref="Answer.NotComplete"/>. Both are the same for every caller,
/// except that rows that could not be read for the caller's rights on them name those kinds too.</para>
/// <para><b>Limits</b> are the constants below; every source has a fixed number of queries at most. <see cref="MaxEntriesPerKind"/> counts what was found, shown to the
/// caller or not, those of <see cref="PriorityStatement"/> included; <see cref="Answer.NotComplete"/> says that there are more.</para>
/// <para><b>Placement</b> (bff-extensions.md): the BFF, because it compares what the application reads with what the caller may read. No package, no
/// registration, no background work.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: the follow-up's heartbeat has counts, and each reader answers for rights that a caller
/// names. (2) Extension: none lists rights across the module, or trims them to a caller. (3) Cost of doing nothing: an administrator can't see that a change
/// has no follow-up, that a right kept an earlier date than the one it comes from, or that a statement can't be used.</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: ids, codes and exception types are logged, never a name or a date.</para>
/// </remarks>
internal static class IpUnfinishedList
{
    // ── The kinds: stable codes, in the order of the answer ──────────────────────────────────────────────────────────

    /// <summary>A change request of the right is open for an hour or longer. The code, if any, is <see cref="IpPctFilingDateCorrection.SettingOffCode"/>: only the setting
    /// of the copy holds it back, and nothing is to be corrected on the right.</summary>
    internal const string ChangeOpen = "CHANGE_OPEN";

    /// <summary>There are change requests that can't be used. One entry for all of them, without a right.</summary>
    internal const string ChangeNotUsable = "CHANGE_NOT_USABLE";

    /// <summary>The right does not hold the filing date of its PCT application or its European patent (<see cref="OtherDateCode"/>, <see cref="NoDateCode"/>).</summary>
    internal const string OtherFilingDate = "OTHER_FILING_DATE";

    /// <summary>The engine refused the right; the code is the engine's.</summary>
    internal const string EngineRefused = "ENGINE_REFUSED";

    /// <summary>A statement "closed by mistake" is in force and its record is not trusted; the code says why.</summary>
    internal const string MistakeNotTrusted = "MISTAKE_NOT_TRUSTED";

    /// <summary>A statement ended, but not with two trusted records; the code says why.</summary>
    internal const string SettlementNotTrusted = "SETTLEMENT_NOT_TRUSTED";

    /// <summary>The recorded true outcomes of one statement do not agree.</summary>
    internal const string AnswersDiffer = "ANSWERS_DIFFER";

    /// <summary>The creating Action of an earlier filing type; the code is the filing type change's
    /// (<c>ip_filing_type.action_left</c>, <c>ip_filing_type.action_deleted_earlier</c>).</summary>
    internal const string FilingTypeAction = "FILING_TYPE_ACTION";

    /// <summary>The right states that no priority is claimed, and a claimed link of it claims priority. Without a code and a time.</summary>
    internal const string PriorityStatement = "PRIORITY_STATEMENT";

    /// <summary>A renewal period of the right has the outcome Not paid, and the right is not closed. Without a code and a time. A period of a design item stays an entry after a
    /// reinstatement too: what a reinstatement leaves behind is known for the right's own periods only.</summary>
    internal const string NotPaidNotClosed = "NOT_PAID_NOT_CLOSED";

    /// <summary>Every kind, in the order of the answer.</summary>
    internal static readonly IReadOnlyList<string> Kinds =
        [ChangeOpen, ChangeNotUsable, OtherFilingDate, EngineRefused, MistakeNotTrusted, SettlementNotTrusted, AnswersDiffer, FilingTypeAction, PriorityStatement, NotPaidNotClosed];

    /// <summary>The right holds another date.</summary>
    internal const string OtherDateCode = "OTHER_DATE";

    /// <summary>The right holds no date.</summary>
    internal const string NoDateCode = "NO_DATE";

    /// <summary>"No priority claimed", as the right stores it (<see cref="IpFactCodes.PriorityNotClaimed"/>).</summary>
    internal const int NoPriorityClaimedOption = 100000001;

    private static readonly string[] ChangeKinds = [ChangeOpen, ChangeNotUsable, EngineRefused];
    private static readonly string[] MistakeKinds = [MistakeNotTrusted, SettlementNotTrusted, AnswersDiffer];
    private static readonly string[] NotPaidKinds = [NotPaidNotClosed];
    private static readonly string[][] RenewalKinds = [MistakeKinds, NotPaidKinds];

    // ── The limits ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The most entries of one kind.</summary>
    internal const int MaxEntriesPerKind = 200;

    /// <summary>The most change requests of each of the two queries: those not closed, and those closed with a refused right.</summary>
    internal const int MaxChangeRequests = 500;

    /// <summary>The most rights compared with the PCT application above them, and the most with the European patent: this many pages of
    /// <see cref="ComparedRightsPage"/>.</summary>
    internal const int MaxComparedRightPages = 5;

    internal const int ComparedRightsPage = 5000;

    /// <summary>The most claimed priority links that are looked at: this many pages of <see cref="PriorityLinksPage"/>.</summary>
    internal const int MaxPriorityLinkPages = 5;

    internal const int PriorityLinksPage = 5000;

    /// <summary>The most rights whose statements are read, <see cref="CorrectedCompletionActions.RightsPerRead"/> at a time.</summary>
    internal const int MaxRightsWithStatements = 200;

    /// <summary>The most Actions of one creating code that are looked at.</summary>
    internal const int MaxActionsPerCode = 200;

    /// <summary>The most renewal periods Not paid of rights that are not closed that are looked at, those a reinstatement left behind included.</summary>
    internal const int MaxNotPaidPeriods = 500;

    /// <summary>The filing types are one page of reference data; more than this is not read.</summary>
    internal const int MaxFilingTypes = 5000;

    /// <summary>The link types are one page of reference data too.</summary>
    internal const int MaxLinkTypes = 5000;

    /// <summary>How many rights one read of the application names, and one read of the caller.</summary>
    internal const int RightsPerRead = 500;

    internal const int RightsPerCallerRead = 50;

    /// <summary>The words when the list can't be given at all: the caller's own read failed.</summary>
    internal const string NotReadDetail = "The unfinished follow-ups could not be read. Try again in a few minutes.";

    // ── The answer ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One entry: its kind, the right (null for <see cref="ChangeNotUsable"/> only), a code, and since when, where known.</summary>
    internal sealed record Entry(string Kind, EntryRight? Right, string? Code, DateTime? Since);

    /// <summary>A right the caller can read, as they read it.</summary>
    internal sealed record EntryRight(Guid Id, string? Name);

    /// <param name="Entries">What the caller may see, by kind, oldest first.</param>
    /// <param name="OthersExist">There is at least one entry, of another kind than <see cref="PriorityStatement"/>, that needs a right the caller can't read.</param>
    /// <param name="NotRead">The kinds whose source could not be read, or not all of it.</param>
    /// <param name="NotComplete">A source has more than its limit.</param>
    internal sealed record Answer(IReadOnlyList<Entry> Entries, bool OthersExist, IReadOnlyList<string> NotRead, bool NotComplete);

    /// <summary>The list for one caller: 200 with <see cref="Answer"/>, or 500 <see cref="IpErrorCodes.CheckFailed"/> when the caller's own read failed.</summary>
    /// <param name="renewals">The caller's rights on the renewal rows, with every column that <paramref name="mistakes"/> uses (<see cref="RenewalRightsOf"/>).</param>
    internal static async Task<IResult> ReadAsync(
        IGenericEntityService entities, IpClosedByMistakeReader mistakes, IDataverseUserClient user, IpRenewalReadRights renewals, TimeProvider clock, ILogger logger,
        string traceId, CancellationToken ct, IpDeletedActionMark? deletedMark = null)
    {
        var found = new Findings();
        var types = new Lazy<Task<IReadOnlyList<FilingType>>>(() => FilingTypesAsync(entities, ct));
        await FromAsync(ChangeKinds, () => ChangesAsync(entities, found, clock.GetUtcNow().UtcDateTime, logger, ct)).ConfigureAwait(false);
        foreach (var origin in (IpFilingDateOrigin[])[IpFilingDateOrigin.PctApplication, IpFilingDateOrigin.EuropeanPatent])
            await FromAsync([OtherFilingDate], () => OtherDatesAsync(origin, entities, types, found, ct)).ConfigureAwait(false);
        await FromAsync(MistakeKinds, () => MistakesAsync(mistakes, found, ct)).ConfigureAwait(false);
        await FromAsync([FilingTypeAction], () => ActionsAsync(entities, types, deletedMark ?? IpCreatingActionWriter.NoDeletedMark, found, ct)).ConfigureAwait(false);
        await FromAsync([PriorityStatement], () => PriorityStatementsAsync(entities, types, found, logger, ct)).ConfigureAwait(false);
        await FromAsync(NotPaidKinds, () => NotPaidAsync(entities, mistakes, found, ct)).ConfigureAwait(false);

        IReadOnlyDictionary<Guid, string?> readable;
        try
        {
            await DropRightsThatAreGoneAsync(entities, found, logger, ct).ConfigureAwait(false);
            readable = await ReadableAsync(user, found.RightsToRead, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[IP-ADMIN] the unfinished follow-ups: the caller's rights could not be read ({ExceptionType}) (traceId={TraceId})", ex.GetType().Name, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, NotReadDetail, traceId);
        }

        // The renewal rows were judged as the application: what was found about a right is shown to a caller with the rights on its rows.
        var onRenewals = new HashSet<Guid>();
        foreach (var right in RenewalKinds.SelectMany(found.RightsOf).Distinct().Where(readable.ContainsKey))
        {
            string[] about = [.. RenewalKinds.Where(kinds => found.RightsOf(kinds).Contains(right)).SelectMany(kinds => kinds)];
            var answered = false;
            await FromAsync(about, async () =>
            {
                if (await renewals.HeldAsync(right, changes: null, ct).ConfigureAwait(false))
                    onRenewals.Add(right);
                answered = true;
            }).ConfigureAwait(false);
            if (!answered)
                found.Drop(about, right);
        }

        return Results.Ok(AnswerOf(found, readable, onRenewals));

        // A source that faults is named; what it had found by then stays.
        async Task FromAsync(string[] kinds, Func<Task> read)
        {
            try
            {
                await read().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                found.NotRead.UnionWith(kinds);
                logger.LogWarning("[IP-ADMIN] the unfinished follow-ups: {Kinds} could not be read ({ExceptionType}) (traceId={TraceId})",
                    string.Join(",", kinds), ex.GetType().Name, traceId);
            }
        }
    }

    /// <summary>The rights of <paramref name="person"/> on the renewal rows, with every column that the reader of the statements uses.</summary>
    internal static IpRenewalReadRights RenewalRightsOf(Guid person, CallerRecordAccessProbe probe, IGenericEntityService entities, ILogger logger) =>
        new(person, probe, entities, IpRenewalDecisionWriter.PersonCloseRowColumns, logger, "[IP-ADMIN]");

    /// <summary>What the caller gets of <paramref name="found"/>: the entries that need only rights in <paramref name="readable"/>, those of
    /// <see cref="RenewalKinds"/> only with rights in <paramref name="onRenewals"/> as well, and one mark for all others. Pure.</summary>
    private static Answer AnswerOf(Findings found, IReadOnlyDictionary<Guid, string?> readable, IReadOnlySet<Guid> onRenewals)
    {
        var order = Kinds.ToList();
        var (shown, others) = found.For((kind, right) => readable.ContainsKey(right) && (!RenewalKinds.Any(kinds => kinds.Contains(kind)) || onRenewals.Contains(right)));
        var entries = shown
            .Select(e => new Entry(e.Kind, e.RightId is { } right ? new EntryRight(right, readable[right]) : null, e.Code, e.Since))
            .OrderBy(e => order.IndexOf(e.Kind)).ThenBy(e => e.Since is null).ThenBy(e => e.Since)
            .ThenBy(e => e.Right?.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Right?.Id).ThenBy(e => e.Code, StringComparer.Ordinal)
            .ToList();
        return new Answer(entries, others, [.. Kinds.Where(found.NotRead.Contains)], found.NotComplete);
    }

    // =====================================================================================
    // The sources, read as the application
    // =====================================================================================

    private static async Task ChangesAsync(IGenericEntityService entities, Findings found, DateTime now, ILogger logger, CancellationToken ct)
    {
        var (rows, more) = await IpProcessingJobStore.UnfinishedRowsAsync(entities, ProcessingJobType.IpFactsChanged, MaxChangeRequests, ct).ConfigureAwait(false);
        found.NotComplete |= more;

        var changes = new List<(IpUnfinishedJobRow Row, IpFactsChange Change)>();
        var notUsable = new List<Guid>();
        foreach (var row in rows)
        {
            if (row.Usable && IpFactsChange.TryRead(row.Content, out var change))
            {
                changes.Add((row, change!));
                continue;
            }

            notUsable.Add(row.Id);
        }

        if (notUsable.Count > 0)
        {
            // No right and no time: what such a row says is not used, and it can be about a right the caller can't read.
            found.Add(ChangeNotUsable, null, IpProcessingJobStore.NotTrusted, null);
            logger.LogWarning("[IP-ADMIN] {Count} change request(s) can't be used, first {ChangeIds} | Code: {Code}",
                notUsable.Count, string.Join(",", notUsable.Take(20)), IpProcessingJobStore.NotTrusted);
        }

        var rights = await RightsAsync(entities, [.. changes.Select(c => c.Change.RightId).Distinct()], [IpBaseDateMap.FilingDateColumn], ct)
            .ConfigureAwait(false);
        foreach (var (row, change) in changes.OrderBy(c => c.Row.CreatedOn).ThenBy(c => c.Row.Id))
        {
            if (rights.TryGetValue(change.RightId, out var right) && DidNotHappen(row, change, right))
                continue;
            if (row.Status == ProcessingJobStatus.Pending && now - row.CreatedOn >= IpFactsChangedJob.OldAfter)
                found.Add(ChangeOpen, change.RightId, change.WaitsForSetting ? IpPctFilingDateCorrection.SettingOffCode : null, row.CreatedOn);
            foreach (var refused in change.Refused ?? [])
            {
                // The refusal is about the named right; its time is that of the changed right's request.
                found.Add(EngineRefused, refused.RightId, refused.Code, null);
                found.Add(EngineRefused, refused.RightId, refused.Code, row.CreatedOn, change.RightId);
            }

            found.NotComplete |= change.MoreRefused == true;
        }
    }

    /// <summary>
    /// Whether the change of a request did not happen, as far as the right shows it: it still has the filing date that the request says was replaced. In any other
    /// case the entry stays. A request is stored in the transaction of its change, so nothing else speaks against it. The second request of a parent change whose owner
    /// was not settled (<see cref="IpKeyFieldChange"/>) comes after the right was put back and names the date the change gave it, which that right doesn't hold: it stays.
    /// </summary>
    /// <remarks>A closed request no longer has the replaced date, and of an entry or Action date it names none.</remarks>
    private static bool DidNotHappen(IpUnfinishedJobRow row, IpFactsChange change, Entity right) =>
        row.Status == ProcessingJobStatus.Pending && change.Kinds.Contains(IpFactsChangeKind.FilingDate)
        && !change.Kinds.Any(k => k is IpFactsChangeKind.EntryDate or IpFactsChangeKind.ActionDate)
        && DateOf(right, IpBaseDateMap.FilingDateColumn) == change.ReplacedDate;

    /// <summary>The rights that take their filing date from <paramref name="origin"/> and do not hold it.</summary>
    private static async Task OtherDatesAsync(
        IpFilingDateOrigin origin, IGenericEntityService entities, Lazy<Task<IReadOnlyList<FilingType>>> types, Findings found, CancellationToken ct)
    {
        const string source = "source";
        var all = await types.Value.ConfigureAwait(false);
        var taking = all.Where(t => IpInternationalFilingDate.OriginOf(t.Route) == origin).Select(t => (object)t.Id).ToArray();
        var giving = all.Where(t => IpInternationalFilingDate.IsOrigin(origin, t.Code)).Select(t => (object)t.Id).ToArray();
        if (taking.Length == 0 || giving.Length == 0)
            return;

        var query = new QueryExpression(IpFamilyInvariant.RightTable)
        {
            ColumnSet = new ColumnSet(IpBaseDateMap.FilingDateColumn, IpClassificationRules.ParentColumn),
            PageInfo = new PagingInfo { Count = ComparedRightsPage, PageNumber = 1 },
        };
        query.Criteria.AddCondition(IpIdentity.FilingTypeColumn, ConditionOperator.In, taking);
        var above = query.AddLink(IpFamilyInvariant.RightTable, IpClassificationRules.ParentColumn, "sprk_iprightid", JoinOperator.Inner);
        above.EntityAlias = source;
        above.Columns = new ColumnSet(IpBaseDateMap.FilingDateColumn);
        above.LinkCriteria.AddCondition(IpIdentity.FilingTypeColumn, ConditionOperator.In, giving);
        above.LinkCriteria.AddCondition(IpBaseDateMap.FilingDateColumn, ConditionOperator.NotNull);
        query.AddOrder("sprk_iprightid", OrderType.Ascending);

        while (true)
        {
            var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The rights were not answered.");
            foreach (var right in page.Entities)
            {
                var held = DateOf(right, IpBaseDateMap.FilingDateColumn);
                if (held == DateOf(right, $"{source}.{IpBaseDateMap.FilingDateColumn}"))
                    continue;
                var from = right.GetAttributeValue<EntityReference>(IpClassificationRules.ParentColumn)?.Id
                    ?? throw new InvalidOperationException("The right that a filing date comes from was not answered.");
                found.Add(OtherFilingDate, right.Id, held is null ? NoDateCode : OtherDateCode, null, from);
            }

            if (!page.MoreRecords)
                return;
            if (query.PageInfo.PageNumber == MaxComparedRightPages)
            {
                found.NotComplete = true;
                return;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    /// <summary>
    /// The rights that state "No priority claimed" and have a claimed link, from them, of a type that claims an earlier filing date. Only a right that answers for itself whether it
    /// claims priority (<see cref="IpFactAssembly.PriorityClaimRight"/>): by its filing type's route its filing date is its own, or it has no filing type.
    /// </summary>
    private static async Task PriorityStatementsAsync(
        IGenericEntityService entities, Lazy<Task<IReadOnlyList<FilingType>>> types, Findings found, ILogger logger, CancellationToken ct)
    {
        const string stating = "stating";
        var taking = (await types.Value.ConfigureAwait(false)).Where(t => IpInternationalFilingDate.OriginOf(t.Route) != IpFilingDateOrigin.Own).Select(t => t.Id).ToHashSet();

        var query = new QueryExpression(IpFactRows.LinkTable)
        {
            ColumnSet = new ColumnSet(IpLinks.FromRightColumn, IpLinks.ToRightColumn),
            PageInfo = new PagingInfo { Count = PriorityLinksPage, PageNumber = 1 },
        };
        query.Criteria.AddCondition(IpFactRows.ClaimedColumn, ConditionOperator.Equal, true);
        query.Criteria.AddCondition(IpLinks.LinkTypeColumn, ConditionOperator.In, await PriorityLinkTypesAsync(entities, ct).ConfigureAwait(false));
        var from = query.AddLink(IpFamilyInvariant.RightTable, IpLinks.FromRightColumn, IpFactRows.RightIdColumn, JoinOperator.Inner);
        from.EntityAlias = stating;
        from.Columns = new ColumnSet(IpIdentity.FilingTypeColumn);
        from.LinkCriteria.AddCondition(IpKeyFieldChange.PriorityClaimColumn, ConditionOperator.Equal, NoPriorityClaimedOption);
        query.AddOrder("sprk_iprightlinkid", OrderType.Ascending);

        var rights = new HashSet<Guid>();
        while (true)
        {
            var page = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The links were not answered.");
            foreach (var link in page.Entities)
            {
                var type = (EntityReference?)link.GetAttributeValue<AliasedValue>($"{stating}.{IpIdentity.FilingTypeColumn}")?.Value;
                if (type is not null && taking.Contains(type.Id))
                    continue;
                var right = link.GetAttributeValue<EntityReference>(IpLinks.FromRightColumn)?.Id
                    ?? throw new InvalidOperationException("The right that a link is from was not answered.");
                rights.Add(right);
                // Only a link that names no other right is to one outside the portfolio.
                found.Add(PriorityStatement, right, null, null, link.GetAttributeValue<EntityReference>(IpLinks.ToRightColumn) is { } to ? [to.Id] : []);
            }

            if (!page.MoreRecords)
                break;
            if (query.PageInfo.PageNumber == MaxPriorityLinkPages)
            {
                found.NotComplete = true;
                break;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }

        logger.LogInformation("[IP-ADMIN] the unfinished follow-ups: {Count} right(s) with a statement about priority that does not agree with a link", rights.Count);
    }

    /// <summary>The ids of the link types that claim an earlier filing date (<see cref="IpFactCodes.IsPriorityClaimLinkType"/>). When one of their two codes is not there, this throws.</summary>
    private static async Task<object[]> PriorityLinkTypesAsync(IGenericEntityService entities, CancellationToken ct)
    {
        var query = new QueryExpression(IpFactRows.LinkTypeTable) { ColumnSet = new ColumnSet(IpLinks.LinkTypeCodeColumn), TopCount = MaxLinkTypes };
        var rows = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The link types were not answered.")).Entities;
        var claiming = rows.Where(t => IpFactCodes.IsPriorityClaimLinkType(t.GetAttributeValue<string>(IpLinks.LinkTypeCodeColumn))).ToList();
        if (rows.Count == MaxLinkTypes || claiming.Select(t => t.GetAttributeValue<string>(IpLinks.LinkTypeCodeColumn)).Distinct(StringComparer.Ordinal).Count() != 2)
            throw new InvalidOperationException("The link types that claim priority could not all be read.");
        return [.. claiming.Select(t => (object)t.Id)];
    }

    private static async Task MistakesAsync(IpClosedByMistakeReader mistakes, Findings found, CancellationToken ct)
    {
        var about = await mistakes.RightsWithRecordsAsync(MaxRightsWithStatements, ct).ConfigureAwait(false);
        found.NotComplete |= about.More;
        if (about.ChangedNotRead)
            found.NotRead.UnionWith(MistakeKinds);

        foreach (var rights in about.Rights.Chunk(CorrectedCompletionActions.RightsPerRead))
        {
            IpMistakeStatements read;
            try
            {
                read = await mistakes.ReadAsync(rights, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The reader has logged it with its code. The other rights are still read.
                found.NotRead.UnionWith(MistakeKinds);
                continue;
            }

            foreach (var statement in read.InForce.Where(s => !s.Trusted))
                found.Add(MistakeNotTrusted, statement.RightId, statement.NotTrustedCode, statement.StatedOn, read.OtherRightsOf(statement.StatementId));
            foreach (var settled in read.SettledNotTrusted)
                found.Add(SettlementNotTrusted, settled.RightId, settled.NotTrustedCode, settled.SettledOn, read.OtherRightsOf(settled.StatementId));
            foreach (var clash in read.Clashes)
                found.Add(AnswersDiffer, clash.RightId, IpClosedByMistakeReader.AnswersDifferCode, null, read.OtherRightsOf(clash.StatementId));
        }
    }

    /// <summary>The rights that are not closed and have a period with the outcome Not paid that no reinstatement left behind.</summary>
    private static async Task NotPaidAsync(IGenericEntityService entities, IpClosedByMistakeReader mistakes, Findings found, CancellationToken ct)
    {
        var query = new QueryExpression(IpRenewalPeriodWriter.Table)
        {
            ColumnSet = new ColumnSet(IpRenewalPeriodWriter.RightColumn, IpRenewalPeriodWriter.DesignItemColumn, IpRenewalPeriodWriter.PeriodColumn, IpRenewalPeriodWriter.PeriodsCoveredColumn),
            TopCount = MaxNotPaidPeriods + 1,
        };
        query.Criteria.AddCondition(IpRenewalDecisionRules.OutcomeColumn, ConditionOperator.Equal, (int)IpFactCodes.OutcomeNotPaid);
        var of = query.AddLink(IpFamilyInvariant.RightTable, IpRenewalPeriodWriter.RightColumn, IpFactRows.RightIdColumn, JoinOperator.Inner);
        var notClosed = of.LinkCriteria.AddFilter(LogicalOperator.Or);
        notClosed.AddCondition(IpStatusRules.LifecycleColumn, ConditionOperator.NotEqual, (int)IpStatusRules.ClosedLifecycle);
        notClosed.AddCondition(IpStatusRules.LifecycleColumn, ConditionOperator.Null);
        query.AddOrder("sprk_iprenewalid", OrderType.Ascending);

        var rows = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The renewal periods were not answered.")).Entities;
        found.NotComplete |= rows.Count > MaxNotPaidPeriods;
        var periods = rows.Take(MaxNotPaidPeriods).Select(IpRenewalDecisionWriter.RowOf)
            .ToLookup(r => r.RightId ?? throw new InvalidOperationException("The right of a renewal period was not answered."));
        foreach (var rights in periods.Select(p => p.Key).Chunk(CorrectedCompletionActions.RightsPerRead))
        {
            IReadOnlyDictionary<Guid, int?> skippedThrough;
            try
            {
                skippedThrough = await mistakes.SkippedThroughAsync(rights, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The reader has logged it with its code. The other rights are still read.
                found.NotRead.UnionWith(NotPaidKinds);
                continue;
            }

            foreach (var right in rights.Where(r => periods[r].Any(row => !IpRenewalHistory.IsSkipped(row, skippedThrough[r]))))
                found.Add(NotPaidNotClosed, right, null, null);
        }
    }

    private static async Task ActionsAsync(
        IGenericEntityService entities, Lazy<Task<IReadOnlyList<FilingType>>> types, IpDeletedActionMark deletedMark, Findings found, CancellationToken ct)
    {
        var me = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (me == Guid.Empty)
            throw new InvalidOperationException("The application's identity is not known, so no Action can be judged.");

        var all = await types.Value.ConfigureAwait(false);
        // A type whose creating code is missing or unknown says nothing about its rights' Actions.
        var unknown = all.Where(t => t.Creating is IpBaseDateMapKind.NoCode or IpBaseDateMapKind.Unknown).Select(t => t.Id).ToHashSet();
        var candidates = new HashSet<Guid>();
        foreach (var code in IpBaseDateMap.ColumnByActionCode.Where(c => c.Value is not null).Select(c => c.Key).Order(StringComparer.Ordinal))
        {
            var others = all.Where(t => !unknown.Contains(t.Id) && !string.Equals(t.CreatingCode, code, StringComparison.Ordinal)).Select(t => t.Id).ToList();
            var rows = await ActionsBesideTypesAsync(entities, me, code, others, orNoType: true, MaxActionsPerCode + 1, ct).ConfigureAwait(false);
            found.NotComplete |= rows.Count > MaxActionsPerCode;
            candidates.UnionWith(rows.Take(MaxActionsPerCode));
            if (unknown.Count > 0 && (await ActionsBesideTypesAsync(entities, me, code, unknown, orNoType: false, 1, ct).ConfigureAwait(false)).Count > 0)
                found.NotRead.Add(FilingTypeAction);
        }

        // Each right by itself, as the filing type change reads it: the rows at its own ids, of which only the application's count.
        var held = await IpCreatingActionWriter.ReadActionsOfManyAsync(entities, candidates, ct).ConfigureAwait(false);
        var rights = await RightsAsync(entities, candidates, [IpIdentity.FilingTypeColumn, IpStatusRules.LifecycleColumn, IpClassificationRules.StageColumn], ct)
            .ConfigureAwait(false);
        foreach (var id in IpPctFilingDateCorrection.InOrder(candidates))
        {
            if (!rights.TryGetValue(id, out var right))
                continue;
            var type = right.GetAttributeValue<EntityReference>(IpIdentity.FilingTypeColumn)?.Id is { } typeId ? all.FirstOrDefault(t => t.Id == typeId) : null;
            if (type is not null && unknown.Contains(type.Id))
                continue;

            var after = type?.CreatingCode;
            var codes = held[id].Where(a => IpCreatingActionWriter.IsAppWrittenActionOf(a, id, me)).Select(IpCreatingActionWriter.CodeOf).ToList();
            var before = codes.FirstOrDefault(c => !string.Equals(c, after, StringComparison.Ordinal));
            if (before is null)
                continue;

            var active = !IpStageChange.StoredIsNotActive(new Dictionary<string, object?>
            {
                [IpStatusRules.LifecycleColumn] = right.GetAttributeValue<OptionSetValue>(IpStatusRules.LifecycleColumn) is { } lifecycle ? (long)lifecycle.Value : null,
                [IpClassificationRules.StageColumn] = right.GetAttributeValue<EntityReference>(IpClassificationRules.StageColumn)?.Id,
            });
            var deleted = active && IpCreatingActionRaiser.BaseDateColumnOf(after) is not null
                && await IpCreatingActionWriter.DeletedEarlierAsync(deletedMark, entities, id, after!, ct).ConfigureAwait(false);
            foreach (var notice in IpKeyFieldChange.DecideAction(before, after, codes, onOtherDate: [], active, deleted, refusesBesideAction: false)!.Notices)
                found.Add(FilingTypeAction, id, notice.Code, null);
        }
    }

    /// <summary>The rights with an Action of <paramref name="code"/> that the application wrote, and one of <paramref name="types"/> now (or none).</summary>
    private static async Task<IReadOnlyList<Guid>> ActionsBesideTypesAsync(
        IGenericEntityService entities, Guid me, string code, IReadOnlyCollection<Guid> types, bool orNoType, int top, CancellationToken ct)
    {
        var query = new QueryExpression(IpCreatingActionWriter.Table) { ColumnSet = new ColumnSet(IpCreatingActionWriter.RightColumn), TopCount = top };
        query.Criteria.AddCondition(IpCreatingActionWriter.TypeCodeColumn, ConditionOperator.Equal, code);
        query.Criteria.AddCondition(IpCreatingActionWriter.CreatedByColumn, ConditionOperator.Equal, me);
        query.Criteria.AddCondition(IpCreatingActionWriter.CreatedOnBehalfByColumn, ConditionOperator.Null);
        var right = query.AddLink(IpFamilyInvariant.RightTable, IpCreatingActionWriter.RightColumn, "sprk_iprightid", JoinOperator.Inner);
        var type = right.LinkCriteria.AddFilter(LogicalOperator.Or);
        if (types.Count > 0)
            type.AddCondition(IpIdentity.FilingTypeColumn, ConditionOperator.In, types.Cast<object>().ToArray());
        if (orNoType)
            type.AddCondition(IpIdentity.FilingTypeColumn, ConditionOperator.Null);
        query.AddOrder(IpCreatingActionWriter.IdColumn, OrderType.Ascending);
        return [.. (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The Actions were not answered."))
            .Entities.Select(a => a.GetAttributeValue<EntityReference>(IpCreatingActionWriter.RightColumn)?.Id).OfType<Guid>()];
    }

    /// <summary>A filing type as the sources use it: its code, its route, and its creating code with what that means.</summary>
    private sealed record FilingType(Guid Id, string? Code, long? Route, string? CreatingCode, IpBaseDateMapKind Creating);

    private static async Task<IReadOnlyList<FilingType>> FilingTypesAsync(IGenericEntityService entities, CancellationToken ct)
    {
        var query = new QueryExpression(IpIdentity.FilingTypeTable)
        {
            ColumnSet = new ColumnSet("sprk_code", "sprk_route", IpBaseDateMap.CreatingActionCodeColumn),
            TopCount = MaxFilingTypes,
        };
        var rows = (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("The filing types were not answered.")).Entities;
        if (rows.Count is 0 or MaxFilingTypes)
            throw new InvalidOperationException("The filing types could not all be read.");
        return [.. rows.Select(r => new FilingType(
            r.Id, r.GetAttributeValue<string>("sprk_code"), r.GetAttributeValue<OptionSetValue>("sprk_route")?.Value,
            r.GetAttributeValue<string>(IpBaseDateMap.CreatingActionCodeColumn)?.Trim(),
            IpBaseDateMap.Resolve(r.GetAttributeValue<string>(IpBaseDateMap.CreatingActionCodeColumn)).Kind))];
    }

    /// <summary>The rights at <paramref name="ids"/> as the application reads them, by id; one that is not there is left out.</summary>
    private static async Task<IReadOnlyDictionary<Guid, Entity>> RightsAsync(
        IGenericEntityService entities, IReadOnlyCollection<Guid> ids, string[] columns, CancellationToken ct)
    {
        var rights = new Dictionary<Guid, Entity>();
        foreach (var batch in ids.Chunk(RightsPerRead))
        {
            var query = new QueryExpression(IpFamilyInvariant.RightTable) { ColumnSet = new ColumnSet(columns), TopCount = batch.Length };
            query.Criteria.AddCondition("sprk_iprightid", ConditionOperator.In, batch.Cast<object>().ToArray());
            foreach (var row in (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                                 ?? throw new InvalidOperationException("The rights were not answered.")).Entities)
            {
                rights[row.Id] = row;
            }
        }

        return rights;
    }

    /// <summary>A date column's value. One that can't be read throws: it is never "no date".</summary>
    private static DateOnly? DateOf(Entity right, string column)
    {
        var value = right.Attributes.TryGetValue(column, out var stored) ? stored : null;
        return IpInternationalFilingDate.TryReadDate(value is AliasedValue aliased ? aliased.Value : value, out var date)
            ? date
            : throw new InvalidOperationException("A filing date could not be read.");
    }

    // =====================================================================================
    // The caller
    // =====================================================================================

    /// <summary>A right that was deleted is nobody's to see: its entries go, so they are not taken for ones about a right the caller can't open
    /// (<see cref="Findings.Keep"/>). When this can't be read they stay.</summary>
    private static async Task DropRightsThatAreGoneAsync(IGenericEntityService entities, Findings found, ILogger logger, CancellationToken ct)
    {
        try
        {
            var there = await RightsAsync(entities, found.RightsToRead, ["sprk_iprightid"], ct).ConfigureAwait(false);
            found.Keep(there.ContainsKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[IP-ADMIN] the unfinished follow-ups: which rights are gone could not be read ({ExceptionType})", ex.GetType().Name);
        }
    }

    /// <summary>
    /// The rights of <paramref name="ids"/> that the caller can read, with the name as they read it. At least one read is made, whatever was found. A caller who
    /// may read no right at all (403) reads none; any other failure throws.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, string?>> ReadableAsync(IDataverseUserClient user, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var readable = new Dictionary<Guid, string?>();
        foreach (var batch in (ids.Count == 0 ? [Guid.Empty] : ids).Chunk(RightsPerCallerRead))
        {
            var answer = await user.GetAsync(
                $"sprk_iprights?$select=sprk_iprightid,sprk_name&$filter={string.Join(" or ", batch.Select(id => $"sprk_iprightid eq {id:D}"))}", ct).ConfigureAwait(false);
            if (answer is { IsSuccess: false, StatusCode: StatusCodes.Status403Forbidden })
                continue;
            if (answer is not { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } body } || !body.TryGetProperty("value", out var rows)
                || rows.ValueKind != JsonValueKind.Array || body.TryGetProperty("@odata.nextLink", out _))
            {
                throw new InvalidOperationException("The rights could not all be read as the caller.");
            }

            foreach (var row in rows.EnumerateArray())
            {
                if (batch.Contains(row.GetProperty("sprk_iprightid").GetGuid()))
                {
                    readable[row.GetProperty("sprk_iprightid").GetGuid()] =
                        row.TryGetProperty("sprk_name", out var name) && name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString())
                            ? name.GetString() : null;
                }
            }
        }

        return readable;
    }

    // =====================================================================================
    // What was found
    // =====================================================================================

    /// <summary>
    /// What the sources found: ids and codes, one entry for each kind, right and code. An entry has one basis or more: a time, and the rights besides its own that
    /// this basis is decided on or taken from. A caller gets the entry when they can read its right and every right of at least one basis, with the earliest time of
    /// the bases that are theirs to see.
    /// </summary>
    private sealed class Findings
    {
        private sealed record Basis(DateTime? Since, IReadOnlyList<Guid> With);

        private readonly Dictionary<(string Kind, Guid? RightId, string? Code), List<Basis>> _entries = [];

        public HashSet<string> NotRead { get; } = new(StringComparer.Ordinal);

        public bool NotComplete { get; set; }

        /// <summary>Every right that decides what a caller sees: those of the entries and those of their bases.</summary>
        public IReadOnlyCollection<Guid> RightsToRead =>
            [.. _entries.SelectMany(e => e.Value.SelectMany(b => b.With).Concat(e.Key.RightId is { } right ? [right] : [])).Distinct()];

        /// <summary>Every right that the entries of <paramref name="kinds"/> need, each once.</summary>
        public IReadOnlyCollection<Guid> RightsOf(IReadOnlyCollection<string> kinds) =>
            [.. _entries.Where(e => kinds.Contains(e.Key.Kind)).SelectMany(e => e.Value.SelectMany(b => b.With).Concat(e.Key.RightId is { } right ? [right] : [])).Distinct()];

        /// <param name="with">The other rights that this is decided on or taken from; the entry's own right does not count as one.</param>
        public void Add(string kind, Guid? rightId, string? code, DateTime? since, params IReadOnlyList<Guid> with)
        {
            var key = (kind, rightId, code);
            if (!_entries.TryGetValue(key, out var bases))
            {
                if (_entries.Keys.Count(k => k.Kind == kind) >= MaxEntriesPerKind)
                {
                    NotComplete = true;
                    return;
                }

                _entries[key] = bases = [];
            }

            Guid[] others = [.. with.Where(r => r != rightId).Distinct().Order()];
            var at = bases.FindIndex(b => b.With.SequenceEqual(others));
            if (at < 0)
                bases.Add(new(since, others));
            else
                bases[at] = new(Earliest([bases[at].Since, since]), others);
        }

        /// <summary>The entries for a caller who can see, for each kind, the rights that <paramref name="readable"/> says, and whether there are others. Those of
        /// <see cref="PriorityStatement"/> don't count as others.</summary>
        public (IReadOnlyList<(string Kind, Guid? RightId, string? Code, DateTime? Since)> Shown, bool Others) For(Func<string, Guid, bool> readable)
        {
            var shown = new List<(string Kind, Guid? RightId, string? Code, DateTime? Since)>();
            var others = false;
            foreach (var ((kind, rightId, code), bases) in _entries)
            {
                var seen = rightId is { } right && !readable(kind, right) ? [] : bases.Where(b => b.With.All(other => readable(kind, other))).ToList();
                if (seen.Count > 0)
                    shown.Add((kind, rightId, code, Earliest(seen.Select(b => b.Since))));
                else
                    others |= kind != PriorityStatement;
            }

            return (shown, others);
        }

        /// <summary>Takes out what the entries of <paramref name="kinds"/> say with <paramref name="right"/>, as if it had not been found.</summary>
        public void Drop(IReadOnlyCollection<string> kinds, Guid right)
        {
            foreach (var (key, bases) in _entries.Where(e => kinds.Contains(e.Key.Kind)).ToList())
            {
                bases.RemoveAll(b => key.RightId == right || b.With.Contains(right));
                if (bases.Count == 0)
                    _entries.Remove(key);
            }
        }

        /// <summary>Takes out what is about a right that is not <paramref name="there"/>: its entries, and those that compare with it or
        /// come from a link to it. A right that a statement or a request names and that is not there asks nothing of a caller, except for the time that comes from it.</summary>
        public void Keep(Func<Guid, bool> there)
        {
            foreach (var (key, bases) in _entries.ToList())
            {
                if (key.RightId is { } right && !there(right))
                    bases.Clear();
                else if (key.Kind is OtherFilingDate or EngineRefused or PriorityStatement)
                    bases.RemoveAll(b => !b.With.All(there));
                else
                    _entries[key] = [.. bases.Select(b => b with { With = [.. b.With.Where(there)] })];
                if (_entries[key].Count == 0)
                    _entries.Remove(key);
            }
        }

        private static DateTime? Earliest(IEnumerable<DateTime?> times) => times.Min();
    }
}
