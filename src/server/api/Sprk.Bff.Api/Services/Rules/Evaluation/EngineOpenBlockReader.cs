using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>How an engine open-block read ended.</summary>
internal enum EngineOpenBlocksOutcome
{
    /// <summary>The blocks are in <see cref="EngineOpenBlocksResult.Blocks"/> (possibly none).</summary>
    Ok,

    /// <summary>A read faulted or answered a page that could not be followed: nothing is returned, never a partial list.</summary>
    Unavailable,

    /// <summary>More than <see cref="EngineOpenBlockReader.MaxRows"/> engine rows carry the right(s): nothing is returned.</summary>
    TooLarge,
}

/// <summary>
/// The outcome of <see cref="EngineOpenBlockReader.ReadAsync"/>: the open blocks, or a refusal with none. <see cref="Excluded"/> counts the rows
/// left out, by code (<see cref="EngineOpenBlockCodes"/>); they are logged by code with ids only, never shown to anyone.
/// </summary>
internal sealed record EngineOpenBlocksResult(EngineOpenBlocksOutcome Outcome, IReadOnlyList<OpenBlock> Blocks, IReadOnlyDictionary<string, int> Excluded)
{
    /// <summary>A refusal: no blocks, so a caller can never read it as "no open blocks".</summary>
    public static EngineOpenBlocksResult Refused(EngineOpenBlocksOutcome outcome) =>
        new(outcome, [], new Dictionary<string, int>(StringComparer.Ordinal));

    /// <summary>
    /// Task 411c-3: the regarded member (<c>regardedMemberId</c> of <see cref="EngineOpenBlockReader.ReadAsync(IReadOnlyCollection{Guid}, Guid, Instant?, Guid?, CancellationToken)"/>)
    /// as this read classified it: its block and member key, when it passed every row check; null when it was left out, carries no block id, or
    /// none was asked. The one owner of the identity checks, so a TaskMissed evaluation regards exactly the member the read lists.
    /// </summary>
    public EngineRegardedMember? Regarded { get; init; }

    /// <summary>The stable code of a refusal; null when the read answered.</summary>
    public string? RefusalCode => Outcome switch
    {
        EngineOpenBlocksOutcome.Ok => null,
        EngineOpenBlocksOutcome.TooLarge => EngineOpenBlockCodes.TooLarge,
        _ => EngineOpenBlockCodes.Unavailable,
    };
}

/// <summary>A block member as <see cref="EngineOpenBlockReader"/> classified it: its verified block id and its member key (task 411c-3).</summary>
internal sealed record EngineRegardedMember(string BlockId, string MemberKey);

/// <summary>Stable codes of <see cref="EngineOpenBlockReader"/>: the two refusals and the reasons a row is left out (counted, logged by code).</summary>
internal static class EngineOpenBlockCodes
{
    /// <summary>Refusal: a read faulted, or a page could not be followed. Passing: the same read may answer later.</summary>
    internal const string Unavailable = "rules.open_blocks.unavailable";

    /// <summary>Refusal: more than <see cref="EngineOpenBlockReader.MaxRows"/> engine rows carry the right(s). Final for the same docket.</summary>
    internal const string TooLarge = "rules.open_blocks.too_large";

    /// <summary>Left out: not an engine row this application created for nobody (uac-r2 K3), or a trusted row with no engine right.</summary>
    internal const string Untrusted = "rules.open_blocks.row_untrusted";

    /// <summary>Left out: a trusted row whose engine right is not one asked for (the query's bound, held again on what came back).</summary>
    internal const string OtherRight = "rules.open_blocks.row_other_right";

    /// <summary>Left out: a trusted row with a block id and no member key, rule key or source Action, or an unreadable rule version.</summary>
    internal const string Unreadable = "rules.open_blocks.row_unreadable";

    /// <summary>
    /// Left out: the row's intent key is not the CreateTask intent id of its own source Action, rule key and member key for any version up to its
    /// stamped one (<c>EngineTaskRow.CreatingVersionOf</c>), so the version that created it is unknown.
    /// </summary>
    internal const string IdentityMismatch = "rules.open_blocks.identity_mismatch";

    /// <summary>Left out: the stored block id is not <c>BlockKeys.BlockId</c> of the row's own source Action, rule key and creating version.</summary>
    internal const string BlockIdMismatch = "rules.open_blocks.block_id_mismatch";

    /// <summary>Left out: a remedy member (<c>{blockId}/{member}</c>) whose block has no member that passed the block id check.</summary>
    internal const string RemedyUnanchored = "rules.open_blocks.remedy_unanchored";

    /// <summary>
    /// Left out: a creating Action's base date, because the Action read by id is not of an asked right (an engine Action K3 does not trust or
    /// whose <c>sprk_engineright</c> is not asked; a person's Action whose <c>sprk_regardingipright</c> is not asked). The block stays listed, its
    /// base date unknown.
    /// </summary>
    internal const string BaseDateUntrusted = "rules.open_blocks.base_date_untrusted";

    /// <summary>Left out: a creating Action's base date, because the Action is not found by id (deleted, or not readable). The block stays listed.</summary>
    internal const string CreatingActionMissing = "rules.open_blocks.creating_action_missing";

    internal static readonly IReadOnlyList<string> RowCodes =
        [Untrusted, OtherRight, Unreadable, IdentityMismatch, BlockIdMismatch, RemedyUnanchored, BaseDateUntrusted, CreatingActionMissing];
}

/// <summary>
/// The open blocks of a right (or a set of rights) for the rules engine's own DECISIONS (spaarke-rules-engine-r1 task 411c R3 S3, the task 403
/// hand-off): the evaluate job and recalculation's evaluation list them in <see cref="EvaluationContext.OpenBlocks"/>. App-only: it reads
/// every engine row of the right whatever any person may see, so its answer is never shown to a person, never put in a response and never
/// reached from an endpoint (uac-r2 condition 3; pinned by <c>EngineOpenBlockReaderGuardTests</c>). The interactive preview and commit, the
/// person's path, evaluate with no open blocks (uac-r2 ruling 1 (c)). Anything shown to a person is read as that person.
/// </summary>
/// <remarks>
/// <para><b>By the engine's own stamp.</b> The rows are the <c>sprk_event</c> rows whose <see cref="EngineEventColumns.EngineRight"/> is one of
/// the rights (uac-r2 rulings of 2026-12-15, R3: set once at create, writer-only, never followed on a re-file), never
/// <c>sprk_regardingipright</c>. The stamp is a TARGET source only, never authorization: who may see or change the right is decided elsewhere.</para>
/// <para><b>Which rows.</b> The rows carrying a block id (<c>sprk_blockid</c> not null): claim rows of a close, a field write or a system Action
/// carry a member key and no block id, and are not read. A row whose event type is of the Action kind and whose block id is not its own (a
/// watch's lapse Action carries its block's id, filed under the TaskMissed Action) is not a member and is not counted; an Action-kind row
/// whose block id IS its own (a member Task a person re-typed) stays a member, toward alerting. A row with no bound type is a candidate too.</para>
/// <para><b>Every row checked (K3).</b> A row counts only when <see cref="EngineEventColumns.ReadEngineRight"/> trusts it (an engine-stamped row
/// this application created for nobody) and its right is one asked for. A block member's <c>sprk_blockid</c> is never trusted as stored: the
/// version that created the row is read from its intent key (<see cref="EngineTaskRow.CreatingVersionOf(Entity, Guid)"/>; recalculation
/// re-stamps <c>sprk_ruleversion</c> on a moved Task, but never its block id or intent key), and the block id is recomputed as
/// <c>BlockKeys.BlockId(source Action, rule key, creating version)</c>; a row whose stored id differs is left out. A remedy member
/// (<c>BlockKeys.Remedy</c> form, filed under the Action that activated it) is kept only beside a member of its block that passed that check.
/// Blocks are grouped by the creating version. Every row left out is counted by code (<see cref="EngineOpenBlockCodes"/>) and logged with ids
/// and counts only (ADR-015).</para>
/// <para><b>Fail toward alerting (uac-r2 condition 4).</b> A row left out never makes a block open and never makes one closed; only trusted
/// members do. A read that faults, a page that cannot be followed, or more than <see cref="MaxRows"/> rows is refused WHOLE
/// (<see cref="EngineOpenBlocksResult.Refused"/>): a partial list could read as a closed block or as no open blocks, and a caller must take its
/// refusing branch, never evaluate with none.</para>
/// <para><b>Grouping.</b> <see cref="OpenBlockGrouping.Group"/>, the timeline's own rule (one rule, two hosts). A block's base date is its creating
/// Action's, read app-only by id. A creating Action that claims to be an engine row (<see cref="EvaluateActionJobHandler.ClaimsEngine"/>) gives
/// its base date only when K3 trusts it and its engine right is one asked for; a person's Action only when its <c>sprk_regardingipright</c> is
/// one asked for. A creating Action that is gone or of another right leaves the base date unknown (counted), and a remedy anchored on it
/// reports the missing fact (a review item, never a guess).</para>
/// <para><b>Scope of an evaluation.</b> A caller re-evaluating an Action as of an earlier run leaves out every member created at or after that
/// run (<c>createdBefore</c> of <see cref="ReadAsync"/>; Dataverse's <c>createdon</c> against the run's own instant), except the evaluated
/// Action's own remedy members in other blocks, which its own plan created after its run instant. Openness is then decided
/// over every trusted member. Last, what the evaluated Action filed itself is taken out: the blocks it created, whole (they did not exist when
/// it was first evaluated), and its own remedy members from the blocks that remain, which stay listed when such a remedy is what holds them
/// open (a re-evaluation plans the remedy again and matches its own Task, never lists it Superseded).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>ActualEventReader</c> (the timeline's read, AS THE CALLER, by
/// <c>sprk_regardingipright</c>) and <c>ClosureService.ReadBlockAsync</c> (one block's siblings by block id, for a close). (2) Extension: the
/// timeline's read is caller-scoped and by the person-writable lookup, which engine decisions must not use, and the closure read takes one
/// known block, not a right's; the grouping itself is shared, not copied. (3) Cost of doing nothing: every evaluation passes
/// <c>OpenBlocks = []</c>, so no close or remedy of an earlier block is ever planned, and the watch lapse and <c>on: missed</c> remedies of
/// 411c-2 (once an Action carries its <c>Regarding</c>) would have no block to act on (task 403 hand-off).</para>
/// </remarks>
internal sealed class EngineOpenBlockReader
{
    /// <summary>The most engine rows one read takes (a right's engine rows are in the tens to hundreds; a family's in the low thousands).</summary>
    public const int MaxRows = 5_000;

    /// <summary>Rows per page.</summary>
    internal const int PageSize = 500;

    /// <summary>The most Action ids one base-date read names.</summary>
    internal const int IdsPerRead = 200;

    private const string EventIdColumn = "sprk_eventid";
    private const string StatusColumn = EventStateColumns.StatusCode;

    /// <summary>The columns read from each engine row: the K3 columns, the block and identity stamps, the status and dates.</summary>
    internal static readonly string[] Columns = EngineRowSeal.With(
        StatusColumn, EventStateColumns.DueDate, EventStateColumns.CompletedDate, CreatedOnColumn);

    /// <summary>The columns read from each creating Action: its base date and what <see cref="EvaluateActionJobHandler.ClaimsEngine"/> and K3 read.</summary>
    internal static readonly string[] ActionColumns = EngineRowSeal.With(EventIdColumn);

    /// <summary>The alias of the event type link, whose catalog kind tells an Action row from a member.</summary>
    internal const string TypeAlias = "eventtype";

    /// <summary>The aliased catalog kind column of a row (<see cref="TypeAlias"/>).</summary>
    internal const string KindColumn = TypeAlias + "." + Catalog.EventTypeColumns.Kind;

    private const string CreatedOnColumn = "createdon";

    private readonly IGenericEntityService _entities;
    private readonly ILogger<EngineOpenBlockReader> _logger;

    public EngineOpenBlockReader(IGenericEntityService entities, ILogger<EngineOpenBlockReader> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The open blocks of <paramref name="rightIds"/> (see the remarks), leaving out the blocks <paramref name="evaluatedActionId"/> created and,
    /// when <paramref name="createdBefore"/> is given, the blocks whose first member was created at or after it. Reads app-only; writes nothing.
    /// Caller cancellation propagates; any other fault is <see cref="EngineOpenBlocksOutcome.Unavailable"/>.
    /// </summary>
    public Task<EngineOpenBlocksResult> ReadAsync(
        IReadOnlyCollection<Guid> rightIds, Guid evaluatedActionId, Instant? createdBefore, CancellationToken ct) =>
        ReadAsync(rightIds, evaluatedActionId, createdBefore, regardedMemberId: null, ct);

    /// <summary>
    /// As <see cref="ReadAsync(IReadOnlyCollection{Guid}, Guid, Instant?, CancellationToken)"/>, for an Action about one block member
    /// (task 411c-3, H-1: a TaskMissed Action's missed Task, <paramref name="regardedMemberId"/>). The sweep closes that Task as missed before or
    /// while its Action is evaluated, so read as stored it no longer holds its block open; here it counts as open (as it was when it was missed),
    /// so an <c>on: missed</c> remedy or a watch lapse can act on its block even when it was the block's last open member. Only a member that
    /// passed every check below counts; an untrusted row named here changes nothing.
    /// </summary>
    public async Task<EngineOpenBlocksResult> ReadAsync(
        IReadOnlyCollection<Guid> rightIds, Guid evaluatedActionId, Instant? createdBefore, Guid? regardedMemberId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        var rights = rightIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (rights.Length == 0 || rights.Length != rightIds.Count)
            throw new ArgumentException("One or more distinct, non-empty right ids are required.", nameof(rightIds));

        try
        {
            if (await ReadRowsAsync(rights, ct).ConfigureAwait(false) is not { } rows)
            {
                _logger.LogWarning("[RULES-OPENBLOCKS] Action {ActionId}: more than {MaxRows} engine rows carry the right(s) ({Code}); nothing returned.",
                    evaluatedActionId, MaxRows, EngineOpenBlockCodes.TooLarge);
                return EngineOpenBlocksResult.Refused(EngineOpenBlocksOutcome.TooLarge);
            }

            var app = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            var excluded = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var members = Classify(rows, rights, app, excluded);
            EngineRegardedMember? regardedMember = null;
            if (regardedMemberId is { } regarded && members.FirstOrDefault(m => m.Row.EventId == regarded) is { } found)
            {
                regardedMember = new EngineRegardedMember(found.Row.BlockId, found.Row.MemberKey);
                members = members
                    .Select(m => m.Row.EventId == regarded ? m with { Row = m.Row with { StatusCode = EventStatusCode.Open } } : m)
                    .ToList();
            }

            // As at the run: with createdBefore, every member created at or after it is left out (a block whose every member is left out is gone),
            // except the evaluated Action's own remedy members in other blocks: its run instant is taken when the run starts, before its plan
            // creates them, so they always fall after it (uac-r2 pass 2). They stay to decide openness and are stripped below.
            bool OwnRemedy(Member m) => m.SourceActionId == evaluatedActionId && m.Row.CreatingActionId != evaluatedActionId;
            var asAtRun = members
                .Where(m => OwnRemedy(m) || createdBefore is not { } before || m.CreatedOn is not { } created
                            || Instant.FromDateTimeUtc(DateTime.SpecifyKind(created, DateTimeKind.Utc)) < before)
                .ToList();

            // Openness is decided over every trusted member (uac-r2 pass 1 F2: a block held open only by the evaluated Action's own remedy is
            // still open). Then what the evaluated Action filed itself is taken out: the blocks it created, whole, and its own remedy members from
            // the blocks that remain (a re-evaluation plans them again and matches its own Tasks, never lists them Superseded).
            // The base dates are read only for the blocks listed (open, not created by the evaluated Action; every member of a block shares its
            // creating Action, so a member-level filter drops a block whole).
            var open = OpenBlockGrouping.Group(asAtRun.Select(m => m.Row), _ => null).Select(b => (b.BlockId, b.RuleKey, b.RuleVersion)).ToHashSet();
            var listed = asAtRun
                .Where(m => open.Contains((m.Row.BlockId, m.Row.RuleKey, m.Row.RuleVersion)) && m.Row.CreatingActionId != evaluatedActionId)
                .ToList();
            var baseDates = await BaseDatesAsync(listed.Select(m => m.Row.CreatingActionId!.Value), rights, app, excluded, ct).ConfigureAwait(false);
            var ownRemedies = listed
                .Where(OwnRemedy)
                .Select(m => (m.Row.BlockId, m.Row.RuleKey, m.Row.RuleVersion, m.Row.MemberKey))
                .ToHashSet();
            var blocks = OpenBlockGrouping.Group(listed.Select(m => m.Row), id => baseDates.GetValueOrDefault(id))
                .Select(b => WithoutOwn(b, ownRemedies))
                .ToList();
            var scoped = blocks.Sum(b => b.Members.Count);
            var level = excluded.Count == 0 ? LogLevel.Information : LogLevel.Warning;
            _logger.Log(level,
                "[RULES-OPENBLOCKS] Action {ActionId}: {Rows} engine row(s), {Members} block member(s), {Blocks} open block(s); left out: {Excluded}.",
                evaluatedActionId, rows.Count, scoped, blocks.Count, Describe(excluded));
            return new EngineOpenBlocksResult(EngineOpenBlocksOutcome.Ok, blocks, excluded) { Regarded = regardedMember };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-OPENBLOCKS] Action {ActionId}: the engine rows could not be read ({ExceptionType}, {Code}); nothing returned.",
                evaluatedActionId, ex.GetType().Name, EngineOpenBlockCodes.Unavailable);
            return EngineOpenBlocksResult.Refused(EngineOpenBlocksOutcome.Unavailable);
        }
    }

    /// <summary><paramref name="block"/> without the members the evaluated Action filed itself (<paramref name="own"/>).</summary>
    private static OpenBlock WithoutOwn(OpenBlock block, HashSet<(string, string, int, string)> own) =>
        own.Count == 0 ? block : new OpenBlock
        {
            BlockId = block.BlockId,
            RuleKey = block.RuleKey,
            RuleVersion = block.RuleVersion,
            BaseDate = block.BaseDate,
            Members = block.Members.Where(m => !own.Contains((block.BlockId, block.RuleKey, block.RuleVersion, m.MemberKey))).ToList(),
        };

    /// <summary>A trusted block member, the Action it is filed under and the instant its row was created (null when not read).</summary>
    private sealed record Member(OpenBlockRow Row, Guid SourceActionId, DateTime? CreatedOn);

    /// <summary>Every engine row of the rights, paged, in id order; null when there are more than <see cref="MaxRows"/>.</summary>
    private async Task<List<Entity>?> ReadRowsAsync(Guid[] rights, CancellationToken ct)
    {
        var rows = new List<Entity>();
        string? cookie = null;
        for (var page = 1; ; page++)
        {
            var query = new QueryExpression(EngineEventColumns.Table)
            {
                ColumnSet = new ColumnSet(Columns),
                PageInfo = new PagingInfo { PageNumber = page, Count = PageSize, PagingCookie = cookie },
            };
            query.Criteria.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.In, rights.Cast<object>().ToArray());
            query.Criteria.AddCondition(EngineEventColumns.BlockId, ConditionOperator.NotNull);

            // The row's event type, for its catalog kind (an Action-kind row is not a member). Outer: a row with no bound type is still read.
            var type = query.AddLink(Catalog.EventTypeColumns.Table, Catalog.EventTypeColumns.Table, Catalog.EventTypeColumns.Id, JoinOperator.LeftOuter);
            type.EntityAlias = TypeAlias;
            type.Columns = new ColumnSet(Catalog.EventTypeColumns.Kind);
            query.AddOrder(EventIdColumn, OrderType.Ascending);

            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("The engine rows read answered no result.");
            rows.AddRange(result.Entities);
            if (rows.Count > MaxRows)
                return null;
            if (!result.MoreRecords)
                return rows;
            if (result.Entities.Count == 0)
                throw new InvalidOperationException("The engine rows read announced a further page and returned an empty one.");

            cookie = result.PagingCookie;
        }
    }

    /// <summary>The trusted block members among <paramref name="rows"/>; every other candidate row is counted in <paramref name="excluded"/> by code.</summary>
    private List<Member> Classify(List<Entity> rows, Guid[] rights, Guid app, SortedDictionary<string, int> excluded)
    {
        void Exclude(string code) => excluded[code] = excluded.GetValueOrDefault(code) + 1;

        var bases = new List<Member>();
        var remedies = new List<(Entity Row, string BlockId, string RuleKey, int Version, string MemberKey, Guid Source)>();
        foreach (var row in rows)
        {
            // The query's bound held again (a store that ignored it must not widen the set).
            if (Text(row, EngineEventColumns.BlockId) is null)
                continue;

            // Task 405h: a row whose seal is missing or different is left out under its own code.
            var verdict = EngineRowSeal.VerifyAndLog(row, app, _logger, "open blocks");
            if (verdict.IsSealReason)
            {
                Exclude(Execution.Core.ExecutorCodes.SealRefused);
                continue;
            }

            if (verdict.Verified is not { RightId: { } rightId, BlockId: { } blockId } own || rightId == Guid.Empty)
            {
                Exclude(EngineOpenBlockCodes.Untrusted);
                continue;
            }

            if (!rights.Contains(rightId))
            {
                Exclude(EngineOpenBlockCodes.OtherRight);
                continue;
            }

            var ruleKey = own.RuleKey;
            if (own.MemberKey is not { } memberKey || own.SourceActionId is not { } sourceAction || sourceAction == Guid.Empty
                || !int.TryParse(own.RuleVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var stamped)
                || stamped < 1 || stamped > EngineTaskRow.MaxRuleVersion)
            {
                Exclude(EngineOpenBlockCodes.Unreadable);
                continue;
            }

            // The version that CREATED the row, from its intent key: recalculation re-stamps the rule version of a moved Task, never its block id.
            if (EngineTaskRow.CreatingVersionOf(own, sourceAction) is not { } version)
            {
                Exclude(EngineOpenBlockCodes.IdentityMismatch);
                continue;
            }

            if (memberKey.Length > blockId.Length + 1 && memberKey.StartsWith(blockId + "/", StringComparison.Ordinal))
            {
                remedies.Add((row, blockId, ruleKey, version, memberKey, sourceAction)); // anchored below, once every base member is known
                continue;
            }

            string recomputed;
            try
            {
                recomputed = BlockKeys.BlockId(sourceAction.ToString("D", CultureInfo.InvariantCulture), ruleKey, version);
            }
            catch (ArgumentException)
            {
                Exclude(EngineOpenBlockCodes.Unreadable);
                continue;
            }

            if (!string.Equals(recomputed, blockId, StringComparison.Ordinal))
            {
                // A watch's lapse Action carries its block's id but is filed under the TaskMissed Action: an Action-kind row is not a member and
                // is not counted. Asked only here, so a member Task a person re-typed to an Action type still passes above and keeps its block
                // open (uac-r2 condition 4: an edited row never closes a block early).
                if (!IsActionKind(row))
                    Exclude(EngineOpenBlockCodes.BlockIdMismatch);
                continue;
            }

            bases.Add(new Member(RowOf(row, blockId, ruleKey, version, memberKey, sourceAction), sourceAction, row.GetAttributeValue<DateTime?>(CreatedOnColumn)));
        }

        // A remedy member is filed under the Action that activated it, so its block id is not its own source Action's: it is kept only in a
        // block a base member anchors (same block id, rule key and creating version), and takes that block's creating Action.
        var anchors = bases
            .GroupBy(b => (b.Row.BlockId, b.Row.RuleKey, b.Row.RuleVersion))
            .ToDictionary(g => g.Key, g => g.First().SourceActionId);
        var members = new List<Member>(bases);
        foreach (var (row, blockId, ruleKey, version, memberKey, source) in remedies)
        {
            if (!anchors.TryGetValue((blockId, ruleKey, version), out var creating))
            {
                Exclude(EngineOpenBlockCodes.RemedyUnanchored);
                continue;
            }

            members.Add(new Member(RowOf(row, blockId, ruleKey, version, memberKey, creating), source, row.GetAttributeValue<DateTime?>(CreatedOnColumn)));
        }

        return members;
    }

    /// <summary>Whether the row's bound event type is of the Action kind (an Action row, never a block member).</summary>
    private static bool IsActionKind(Entity row) =>
        row.GetAttributeValue<AliasedValue>(KindColumn)?.Value is OptionSetValue { Value: var kind } && kind == (int)Catalog.EventTypeCatalogKind.Action;

    private static OpenBlockRow RowOf(Entity row, string blockId, string ruleKey, int version, string memberKey, Guid creatingAction) => new(
        row.Id, blockId, ruleKey, version, memberKey, row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value,
        DateOf(row, EventStateColumns.DueDate), DateOf(row, EventStateColumns.CompletedDate), creatingAction);

    /// <summary>
    /// The base dates of the blocks' creating Actions, read app-only by id. The ids come only from members that passed K3 on an asked right. A
    /// creating Action that claims to be an engine row gives its base date only when K3 trusts it and its <c>sprk_engineright</c> is asked; a
    /// person's Action only when its <c>sprk_regardingipright</c> is asked (uac-r2 pass 1, ruling A). Otherwise the date stays unknown and is
    /// counted (<see cref="EngineOpenBlockCodes.BaseDateUntrusted"/>); an Action not found by id is counted too
    /// (<see cref="EngineOpenBlockCodes.CreatingActionMissing"/>) and has no entry in the answer. <see cref="EngineLeftOutTaskReader"/> asks it for the
    /// Actions of its choices, whose ids come from trusted choice rows of the asked rights.
    /// </summary>
    internal async Task<Dictionary<Guid, LocalDate?>> BaseDatesAsync(
        IEnumerable<Guid> actionIds, Guid[] rights, Guid app, SortedDictionary<string, int> excluded, CancellationToken ct)
    {
        var creating = actionIds.Distinct().OrderBy(id => id).ToList();
        var dates = new Dictionary<Guid, LocalDate?>();
        foreach (var chunk in creating.Chunk(IdsPerRead))
        {
            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(ActionColumns) };
            query.Criteria.AddCondition(EventIdColumn, ConditionOperator.In, chunk.Cast<object>().ToArray());
            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("The creating Actions read answered no result.");
            foreach (var action in result.Entities.Where(a => chunk.Contains(a.Id)))
            {
                var engine = EvaluateActionJobHandler.ClaimsEngine(action) ? EngineEventColumns.ReadEngineRight(action, app) : null;
                if (engine?.SealReason is { } sealReason)
                    EngineRowSeal.LogRefused(_logger, action.Id, sealReason, "open blocks, creating Action");
                var right = engine is not null ? engine.RightId : action.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id;
                var trusted = right is { } r && rights.Contains(r);
                if (!trusted)
                    excluded[EngineOpenBlockCodes.BaseDateUntrusted] = excluded.GetValueOrDefault(EngineOpenBlockCodes.BaseDateUntrusted) + 1;
                dates[action.Id] = trusted ? DateOf(action, EngineEventColumns.BaseDate) : null;
            }

            var missing = chunk.Count(id => !dates.ContainsKey(id));
            if (missing > 0)
                excluded[EngineOpenBlockCodes.CreatingActionMissing] = excluded.GetValueOrDefault(EngineOpenBlockCodes.CreatingActionMissing) + missing;
        }

        return dates;
    }

    private static string? Text(Entity row, string column) =>
        row.GetAttributeValue<string>(column) is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>A Date Only column's calendar date as stored, never converted through a time zone.</summary>
    private static LocalDate? DateOf(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } d ? new LocalDate(d.Year, d.Month, d.Day) : null;

    private static string Describe(IReadOnlyDictionary<string, int> excluded) =>
        excluded.Count == 0 ? "none" : string.Join(", ", excluded.Select(e => $"{e.Key}={e.Value.ToString(CultureInfo.InvariantCulture)}"));
}
