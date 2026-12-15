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

    /// <summary>The stable code of a refusal; null when the read answered.</summary>
    public string? RefusalCode => Outcome switch
    {
        EngineOpenBlocksOutcome.Ok => null,
        EngineOpenBlocksOutcome.TooLarge => EngineOpenBlockCodes.TooLarge,
        _ => EngineOpenBlockCodes.Unavailable,
    };
}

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

    /// <summary>Left out: a trusted row with a block id and no member key (or the reverse), an unreadable rule version or no source Action.</summary>
    internal const string Unreadable = "rules.open_blocks.row_unreadable";

    /// <summary>Left out: the stored block id is not <c>BlockKeys.BlockId</c> of the row's own source Action, rule key and version.</summary>
    internal const string BlockIdMismatch = "rules.open_blocks.block_id_mismatch";

    /// <summary>Left out: a remedy member (<c>{blockId}/{member}</c>) whose block has no member that passed the block id check.</summary>
    internal const string RemedyUnanchored = "rules.open_blocks.remedy_unanchored";

    internal static readonly IReadOnlyList<string> RowCodes = [Untrusted, OtherRight, Unreadable, BlockIdMismatch, RemedyUnanchored];
}

/// <summary>
/// The open blocks of a right (or a set of rights) for the rules engine's own DECISIONS (spaarke-rules-engine-r1 task 411c R3 S3, the task 403
/// hand-off): the evaluate job, recalculation's evaluation and the interactive commit's evaluation list them in
/// <see cref="EvaluationContext.OpenBlocks"/>. App-only: it reads every engine row of the right whatever any person may see, so its answer is
/// never shown to a person, never put in a response and never reached from an endpoint except through a decision (uac-r2 condition 3; pinned
/// by <c>EngineOpenBlockReaderGuardTests</c>). Anything shown to a person is read as that person.
/// </summary>
/// <remarks>
/// <para><b>By the engine's own stamp.</b> The rows are the <c>sprk_event</c> rows whose <see cref="EngineEventColumns.EngineRight"/> is one of
/// the rights (uac-r2 rulings of 2026-12-15, R3: set once at create, writer-only, never followed on a re-file), never
/// <c>sprk_regardingipright</c>. The stamp is a TARGET source only, never authorization: who may see or change the right is decided elsewhere.</para>
/// <para><b>Every row checked (K3).</b> A row counts only when <see cref="EngineEventColumns.ReadEngineRight"/> trusts it (an engine-stamped row
/// this application created for nobody) and its right is one asked for. A block member's <c>sprk_blockid</c> is never trusted as stored: it is
/// recomputed as <c>BlockKeys.BlockId(source Action, rule key, rule version)</c> from the row's own writer-only stamps, and a row whose stored id
/// differs is left out. A remedy member (<c>BlockKeys.Remedy</c> form, filed under the Action that activated it) is kept only beside a member of
/// its block that passed that check. Every row left out is counted by code (<see cref="EngineOpenBlockCodes"/>) and logged with ids and counts
/// only (ADR-015).</para>
/// <para><b>Fail toward alerting (uac-r2 condition 4).</b> A row left out never makes a block open and never makes one closed; only trusted
/// members do. A read that faults, a page that cannot be followed, or more than <see cref="MaxRows"/> rows is refused WHOLE
/// (<see cref="EngineOpenBlocksResult.Refused"/>): a partial list could read as a closed block or as no open blocks, and a caller must take its
/// refusing branch, never evaluate with none.</para>
/// <para><b>Grouping.</b> <see cref="OpenBlockGrouping.Group"/>, the timeline's own rule (one rule, two hosts). A block's base date is its creating
/// Action's: from the engine Action rows read here when it is one of them, else read app-only by id (a person's Action carries no engine
/// stamp). A creating Action that is gone leaves the base date unknown, and a remedy anchored on it reports the missing fact.</para>
/// <para><b>Scope of an evaluation.</b> The blocks the evaluated Action created itself are never its open blocks (they did not exist when it
/// was first evaluated), and a caller re-evaluating an Action as of an earlier run may leave out blocks created after that run
/// (<c>createdBefore</c> of <see cref="ReadAsync"/>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>ActualEventReader</c> (the timeline's read, AS THE CALLER, by
/// <c>sprk_regardingipright</c>) and <c>ClosureService.ReadBlockAsync</c> (one block's siblings by block id, for a close). (2) Extension: the
/// timeline's read is caller-scoped and by the person-writable lookup, which engine decisions must not use, and the closure read takes one
/// known block, not a right's; the grouping itself is shared, not copied. (3) Cost of doing nothing: every evaluation passes
/// <c>OpenBlocks = []</c>, so no close, remedy or watch lapse of an earlier block is ever planned (task 403 hand-off, 411c).</para>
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

    /// <summary>The columns read from each engine row: the K3 columns, the block stamps, the status and dates.</summary>
    internal static readonly string[] Columns =
    [
        .. EngineEventColumns.EngineRightReadColumns, EngineEventColumns.BlockId, EngineEventColumns.MemberKey, EngineEventColumns.SourceAction,
        StatusColumn, EventStateColumns.DueDate, EventStateColumns.CompletedDate, EngineEventColumns.BaseDate, CreatedOnColumn,
    ];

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
    public async Task<EngineOpenBlocksResult> ReadAsync(
        IReadOnlyCollection<Guid> rightIds, Guid evaluatedActionId, Instant? createdBefore, CancellationToken ct)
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
            var (members, actions) = Classify(rows, rights, app, excluded);

            var scoped = members
                .GroupBy(m => (m.Row.BlockId, m.Row.RuleKey, m.Row.RuleVersion))
                .Where(g => g.First().Row.CreatingActionId != evaluatedActionId)
                .Where(g => createdBefore is not { } before || FirstCreated(g) is not { } first || Instant.FromDateTimeUtc(DateTime.SpecifyKind(first, DateTimeKind.Utc)) < before)
                .SelectMany(g => g)
                .ToList();

            var baseDates = await BaseDatesAsync(scoped, actions, rows, ct).ConfigureAwait(false);
            var blocks = OpenBlockGrouping.Group(scoped.Select(m => m.Row), id => baseDates.GetValueOrDefault(id));
            _logger.LogInformation(
                "[RULES-OPENBLOCKS] Action {ActionId}: {Rows} engine row(s), {Members} block member(s), {Blocks} open block(s); left out: {Excluded}.",
                evaluatedActionId, rows.Count, scoped.Count, blocks.Count, Describe(excluded));
            return new EngineOpenBlocksResult(EngineOpenBlocksOutcome.Ok, blocks, excluded);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-OPENBLOCKS] Action {ActionId}: the engine rows could not be read ({ExceptionType}, {Code}); nothing returned.",
                evaluatedActionId, ex.GetType().Name, EngineOpenBlockCodes.Unavailable);
            return EngineOpenBlocksResult.Refused(EngineOpenBlocksOutcome.Unavailable);
        }
    }

    /// <summary>A trusted block member and the instant its row was created (null when not read).</summary>
    private sealed record Member(OpenBlockRow Row, DateTime? CreatedOn, bool IsRemedy);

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

    /// <summary>
    /// The trusted block members and the trusted engine Actions (rows with no block stamps) among <paramref name="rows"/>; every other row is
    /// counted in <paramref name="excluded"/> by code.
    /// </summary>
    private static (List<Member> Members, Dictionary<Guid, Entity> Actions) Classify(
        List<Entity> rows, Guid[] rights, Guid app, SortedDictionary<string, int> excluded)
    {
        void Exclude(string code) => excluded[code] = excluded.GetValueOrDefault(code) + 1;

        var bases = new List<Member>();
        var remedies = new List<(Entity Row, string BlockId, string RuleKey, int Version, string MemberKey)>();
        var actions = new Dictionary<Guid, Entity>();
        foreach (var row in rows)
        {
            var right = EngineEventColumns.ReadEngineRight(row, app);
            if (right.RightId is not { } rightId)
            {
                Exclude(EngineOpenBlockCodes.Untrusted);
                continue;
            }

            if (!rights.Contains(rightId))
            {
                Exclude(EngineOpenBlockCodes.OtherRight);
                continue;
            }

            var blockId = Text(row, EngineEventColumns.BlockId);
            var memberKey = Text(row, EngineEventColumns.MemberKey);
            if (blockId is null && memberKey is null)
            {
                actions[row.Id] = row; // not a block member: an engine Action, a claim-only row or a held item; a base date source only
                continue;
            }

            var ruleKey = Text(row, EngineEventColumns.RuleKey);
            var source = row.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id;
            if (blockId is null || memberKey is null || ruleKey is null || source is not { } sourceAction || sourceAction == Guid.Empty
                || !int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                || version < 1 || version > EngineTaskRow.MaxRuleVersion)
            {
                Exclude(EngineOpenBlockCodes.Unreadable);
                continue;
            }

            if (memberKey.Length > blockId.Length + 1 && memberKey.StartsWith(blockId + "/", StringComparison.Ordinal))
            {
                remedies.Add((row, blockId, ruleKey, version, memberKey)); // anchored below, once every base member is known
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
                Exclude(EngineOpenBlockCodes.BlockIdMismatch);
                continue;
            }

            bases.Add(new Member(RowOf(row, blockId, ruleKey, version, memberKey, sourceAction), row.GetAttributeValue<DateTime?>(CreatedOnColumn), false));
        }

        // A remedy member is filed under the Action that activated it, so its block id is not its own source Action's: it is kept only in a
        // block a base member anchors (same block id, rule key and version), and takes that block's creating Action.
        var anchors = bases
            .GroupBy(b => (b.Row.BlockId, b.Row.RuleKey, b.Row.RuleVersion))
            .ToDictionary(g => g.Key, g => g.First().Row.CreatingActionId!.Value);
        var members = new List<Member>(bases);
        foreach (var (row, blockId, ruleKey, version, memberKey) in remedies)
        {
            if (!anchors.TryGetValue((blockId, ruleKey, version), out var creating))
            {
                Exclude(EngineOpenBlockCodes.RemedyUnanchored);
                continue;
            }

            members.Add(new Member(RowOf(row, blockId, ruleKey, version, memberKey, creating), row.GetAttributeValue<DateTime?>(CreatedOnColumn), true));
        }

        return (members, actions);
    }

    private static OpenBlockRow RowOf(Entity row, string blockId, string ruleKey, int version, string memberKey, Guid creatingAction) => new(
        row.Id, blockId, ruleKey, version, memberKey, row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value,
        DateOf(row, EventStateColumns.DueDate), DateOf(row, EventStateColumns.CompletedDate), creatingAction);

    /// <summary>When the block's first base member was created; null when a base member's creation time was not read (then it is kept).</summary>
    private static DateTime? FirstCreated(IEnumerable<Member> block)
    {
        var bases = block.Where(m => !m.IsRemedy).ToList();
        return bases.Any(m => m.CreatedOn is null) ? null : bases.Min(m => m.CreatedOn);
    }

    /// <summary>
    /// The base dates of the blocks' creating Actions: from the trusted engine Actions read with the rows, else read by id app-only (a person's
    /// Action has no engine stamp). An id that was among the rows but not trusted is not read again: its base date stays unknown.
    /// </summary>
    private async Task<Dictionary<Guid, LocalDate?>> BaseDatesAsync(
        List<Member> members, Dictionary<Guid, Entity> actions, List<Entity> rows, CancellationToken ct)
    {
        var creating = members.Select(m => m.Row.CreatingActionId!.Value).Distinct().ToList();
        var dates = new Dictionary<Guid, LocalDate?>();
        foreach (var id in creating.Where(actions.ContainsKey))
            dates[id] = DateOf(actions[id], EngineEventColumns.BaseDate);

        var seen = rows.Select(r => r.Id).ToHashSet();
        var toRead = creating.Where(id => !seen.Contains(id)).OrderBy(id => id).ToList();
        foreach (var chunk in toRead.Chunk(IdsPerRead))
        {
            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EventIdColumn, EngineEventColumns.BaseDate) };
            query.Criteria.AddCondition(EventIdColumn, ConditionOperator.In, chunk.Cast<object>().ToArray());
            var result = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                         ?? throw new InvalidOperationException("The creating Actions read answered no result.");
            foreach (var action in result.Entities.Where(a => chunk.Contains(a.Id)))
                dates[action.Id] = DateOf(action, EngineEventColumns.BaseDate);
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
