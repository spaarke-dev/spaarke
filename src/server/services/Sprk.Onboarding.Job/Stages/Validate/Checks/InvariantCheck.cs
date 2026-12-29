using System.Collections;
using System.Collections.Frozen;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Rows.Facts;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>invariants</c>: every row that is loaded as a new record is judged by the registered record rules, as the writer judges
/// it. A row that a rule refuses is rejected with the rule's code. It writes nothing.
/// </summary>
/// <remarks>
/// <para><b>Under a parent of the batch</b> the owner is not known yet, so the rules run without the owner's answer. One outcome then means
/// "decided at the load": <see cref="OwnerCheck.UndecidedCode"/> on the owner. Every other refusal rejects, and an accept ends the run.
/// <see cref="Waiting"/> are the rules that wait. Nothing found here counts at the load, where every rule runs again on the whole row.</para>
/// <para><b>Secure.</b> A row is rejected when it is Secure, when a row of the batch above it is, or when a record that it names is or stands
/// under a Secure one. Lookups of the second pass count as the others do. Rows of the batch are followed after the last table, over links
/// held in memory, so it does not matter which table is judged first.</para>
/// <para><b>On a circle</b> (<see cref="FilingCircles"/>) no order can load the rows, so each of them is rejected; it keeps its Secure line,
/// because its source has to put both right. Rows under a circle follow through <see cref="ParentCascade"/>. People and firms file nothing, so
/// a lookup to one is no part of a circle.</para>
/// <para><b>Field mapping.</b> What it came to is counted for each judged row and handed to <see cref="FieldMappingCheck"/>.</para>
/// <para><b>Not judged</b> are a dropped or skipped row, a row that the schema check rejected, a row that updates a record, and the rows of a
/// table without rules. The last two block.</para>
/// <para><b>Passes and memory.</b> One pass for the owner questions, so that they go out in full calls, one to judge, and one more over the
/// tables in which a row follows a Secure one or stands on a circle. Held are the questions with their answers, 12 bytes for each lookup of
/// a row to another row, a byte and two bits for each row, and the rows of the chunks at hand. The search for circles takes some 25 bytes for
/// each row while it lasts.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="RecordInvariantRegistry"/>, which judges a chunk. Extension: it
/// reads no staged row and knows no parent without a record. Cost of doing nothing: a person approves rows that the load refuses.</para>
/// </remarks>
internal sealed class InvariantCheck(
    KeyIndexes indexes, DedupeDecisions decisions, ParentRecords records, MappedRowReader rows, TableDescriptorRegistry descriptors,
    IGenericEntityService dataverse, OwnerAnswers owners, RecordRuleRegistries registries, FieldMappingOfRun mapping, IOptions<ValidationOptions> options,
    ILogger<InvariantCheck> logger) : IValidationCheck
{
    /// <summary>The rules of the record that only a look at the loaded records can check (<c>notes/invariant-registry-contract.md</c>
    /// section 5).</summary>
    internal static readonly IReadOnlyList<string> CheckedAtVerify =
        ["I-1 core ancestor backstop", "I-12 assigned-to access", "I-4 document container", "I-7 membership junction"];

    /// <summary>The rules that wait for the load when a row stands under a row of the batch, with what the report says of each.</summary>
    internal static readonly IReadOnlyDictionary<int, string> Waiting = new SortedDictionary<int, string>
    {
        [CoreAncestorStampCheck.Order] = "judged without its parent, judged again at the load",
        [SecureSinglePathCheck.Order] = AtTheLoad,
        [InheritedAccessPermissionCheck.Order] = AtTheLoad,
        [FieldMappingFromFilingParentDerivation.Order] = AtTheLoad,
        [OwnerCheck.Order] = AtTheLoad,
        [OwnerScopeCheck.Order] = AtTheLoad,
        [FieldMappingFromFilingParentCheck.Order] = AtTheLoad,
    };

    private const string AtTheLoad = "decided at the load";
    private const string Owner = "owner"; // of the row, not of a column of the files
    private const string OwnerColumn = "ownerid";
    private const string SecureFlag = RecordColumnSets.SecureFlagColumn;

    public string SectionName => RequiredChecks.Invariants;

    /// <exception cref="StageRefusedException">A fact could not be read, a reserved unit is unclear, there are more owner questions than calls
    /// allowed, the rules accepted a row without an owner, or the mapped rows are not those of the summary.</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        mapping.Forget();
        var index = await indexes.OfAsync(context, ct).ConfigureAwait(false);
        var rules = await FactsAsync(context, () => registries.OfRunAsync(
            (questions, token) => owners.AskAsync(context, SectionName, questions, token),
            table => context.ConferringColumns.GetValueOrDefault(table)?.ToHashSet(StringComparer.OrdinalIgnoreCase),
            ct), ct).ConfigureAwait(false);
        var rule = new InvariantWriteContext(new InvariantPrincipal.SystemPrincipal("OnboardingValidation"), context.BatchId.ToString("D"))
        {
            LoadingIdentityId = rules.LoadingIdentity,
        };
        var fields = await FactsAsync(context, () => FieldMappingRules.ReadAsync(context.Tables, rules.Loaders, rule, ct), ct).ConfigureAwait(false);
        var run = new Run(
            context, index, await decisions.OfAsync(context, ct).ConfigureAwait(false), new ParentKeys(context, descriptors), rules, report, rule,
            new JudgedFieldMapping(fields));
        foreach (var table in context.Tables)
        {
            var admission = rules.Whole.GetTableAdmission(table);
            run.Tables[table] = new TableRun(
                table, admission, new FindingCounts(index.RowsOf(table)),
                await dataverse.GetColumnMetadataAsync(table, ct).ConfigureAwait(false),
                descriptors.Find(table)!.ParentLookups.ToDictionary(lookup => lookup.Column, StringComparer.Ordinal),
                context.RejectedBySchema.GetValueOrDefault(table) ?? FrozenSet<StagedRowPosition>.Empty);
        }

        await AskAsync(run, ct).ConfigureAwait(false);
        foreach (var table in run.Tables.Values)
        {
            await JudgeAsync(run, table, ct).ConfigureAwait(false);
        }

        await FollowLinksAsync(run, ct).ConfigureAwait(false);
        mapping.Keep(context, run.Mapping);
        return Result(run);
    }

    /// <summary>Asks every owner question of the rows before the first is judged, in calls as full as they can be.</summary>
    private async Task AskAsync(Run run, CancellationToken ct)
    {
        var questions = new HashSet<OwnerQuestion>();
        foreach (var table in run.Tables.Values.Where(table => table.IsJudged && OwnershipLookups.ByTable.ContainsKey(table.Name)))
        {
            await foreach (var row in ReadAsync(run, table, ct).ConfigureAwait(false))
            {
                foreach (var question in row.Questions.Where(question => !owners.Has(run.Context, question)))
                {
                    if (questions.Add(question) && questions.Count > owners.Left(run.Context))
                    {
                        throw owners.TooMany(run.Context, SectionName);
                    }
                }
            }
        }

        await owners.AskAsync(run.Context, SectionName, questions, ct).ConfigureAwait(false);
    }

    /// <summary>Judges the rows of one table, some chunks at a time, and hands over what was found in row order.</summary>
    private async Task JudgeAsync(Run run, TableRun table, CancellationToken ct)
    {
        var group = new List<ReadRow>();
        await foreach (var row in ReadAsync(run, table, ct).ConfigureAwait(false))
        {
            group.Add(row);
            if (group.Count == options.Value.DataverseChunkSize * options.Value.DataverseParallelism)
            {
                await JudgeAsync(run, table, group, ct).ConfigureAwait(false);
                group.Clear();
            }
        }

        await JudgeAsync(run, table, group, ct).ConfigureAwait(false);
    }

    private async Task JudgeAsync(Run run, TableRun table, List<ReadRow> group, CancellationToken ct)
    {
        List<ReadRow> judged = [.. table.IsJudged ? group.Where(row => row.State == RowState.Read) : []];
        var answers = await owners.AskAsync(run.Context, SectionName, [.. judged.SelectMany(row => row.Questions)], ct).ConfigureAwait(false);
        foreach (var row in judged.Where(row => row.Own is not null && answers[row.Own].State == OwnerAnswerState.Owned))
        {
            BindOwnerToJudge(row.Rule!.Row, answers[row.Own!].TeamId);
        }

        // The two kinds stand in chunks of their own, so that a chunk is one call of one registry.
        var chunks = judged.GroupBy(row => row.IsUnderBatchParent).SelectMany(kind => kind.Chunk(options.Value.DataverseChunkSize)).ToList();
        await FactsAsync(run.Context, async () =>
        {
            await Parallel.ForEachAsync(
                chunks,
                new ParallelOptions { MaxDegreeOfParallelism = options.Value.DataverseParallelism, CancellationToken = ct },
                async (chunk, token) => await DecideAsync(run, table, chunk, token).ConfigureAwait(false)).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);

        foreach (var row in group)
        {
            table.Counts.NextRow();
            await TakeAsync(run, table, row, answers).ConfigureAwait(false);
        }
    }

    private static async Task DecideAsync(Run run, TableRun table, ReadRow[] chunk, CancellationToken ct)
    {
        var registry = chunk[0].IsUnderBatchParent ? run.Rules.UnderBatchParent : run.Rules.Whole;
        var found = await registry.EvaluateAsync(table.Name, [.. chunk.Select(row => row.Rule!)], run.Rule, ct).ConfigureAwait(false);
        for (var at = 0; at < chunk.Length; at++)
        {
            chunk[at].Decision = found[at];
            chunk[at].Fill = found[at].Fill;
        }

        // The rules ask for a taken number only where the table has no key on it; the load would stop at that key.
        if (KeyColumn.NumberOf(table.Name) is not { } number || RecordColumnSets.R1RecordNumberTablesWithoutKey.Contains(table.Name))
        {
            return;
        }

        var stated = chunk.Where(row => row.Decision!.IsAccepted && row.Rule!.Row.GetAttributeValue<object>(number.Column) is string)
            .ToDictionary(row => row, row => RecordNumberCheck.NumberKey(table.Name, row.Rule!.Row.GetAttributeValue<string>(number.Column)));
        if (stated.Count > 0)
        {
            var taken = await run.Rules.NumbersTaken([.. stated.Values], run.Rule, ct).ConfigureAwait(false);
            foreach (var row in stated.Where(row => taken.Contains(row.Value)))
            {
                row.Key.Decision = InvariantRowDecision.Reject(RecordNumberCheck.NumberTakenCode, number.Column, "taken");
            }
        }
    }

    /// <summary>Gives the row that the rules judge the owner that the load would give it. This row is never sent.</summary>
    private static void BindOwnerToJudge(Entity judged, Guid team) => judged[OwnerColumn] = new EntityReference(BusinessUnitScopes.TeamTable, team);

    private static bool IsOwnerUndecided(InvariantRowDecision decision) =>
        decision is { IsAccepted: false, Code: OwnerCheck.UndecidedCode, Column: OwnerColumn };

    /// <summary>Counts one row and hands over what was found about it.</summary>
    private async Task TakeAsync(Run run, TableRun table, ReadRow row, IReadOnlyDictionary<OwnerQuestion, OwnerAnswer> answers)
    {
        switch (row.State)
        {
            case RowState.Update:
                table.Updates++;
                return;
            case RowState.NotBound:
                foreach (var (column, code) in row.Bound!.Refusals)
                {
                    // A parent that is missing is the referential check's to say, and that is no fault of the job.
                    var isMissing = code == StageCodes.ParentMissing;
                    run.IsNotBound |= !isMissing;
                    await run.RejectAsync(table, row, column, isMissing ? code : StageCodes.RowNotBound).ConfigureAwait(false);
                }

                return;
            case RowState.Read when table.IsJudged:
                break;
            default:
                return;
        }

        table.Judged++;
        run.Hold(row);
        run.Mapping.Add(table.Name, waits: row.IsUnderBatchParent, row.Fill);
        var decision = row.Decision!;
        run.IsFaulted |= decision.Code == RecordInvariantRegistry.FaultCode; // it blocks, whatever the row is rejected for
        if (row.IsUnderBatchParent && decision.IsAccepted)
        {
            logger.LogError("A row was accepted without an owner. BatchId={BatchId} Table={Table}", run.Context.BatchId, table.Name);
            throw new StageRefusedException(StageCodes.RulesDisagree);
        }

        var own = row.Own is null ? default : answers[row.Own];
        var beside = row.Records is null ? default : answers[row.Records];
        if (row.Bound!.Columns.TryGetValue(SecureFlag, out var flag) && flag is not false && RecordColumnSets.R1SecureRootTables.Contains(table.Name))
        {
            // An earlier rule may have refused the row first, for the flag or for another column.
            run.Secure["own"]++;
            run.SecureBy[row.Number] = SecureCause.Row;
            await run.RejectAsync(table, row, SecureFlag, SecureSinglePathCheck.SecureCode).ConfigureAwait(false);
            if (decision is { IsAccepted: false, Column: { } other } && other != SecureFlag && !IsOwnerUndecided(decision))
            {
                await run.RejectAsync(table, row, other, decision.Code!).ConfigureAwait(false);
            }

            return;
        }

        var isOwnerOpen = IsOwnerUndecided(decision);
        var isNamed = own.State == OwnerAnswerState.Secure; // counts also when an earlier rule refused the row for something else
        if (isNamed || decision.Code == SecureSinglePathCheck.SecureCode)
        {
            run.Secure[isNamed ? "record" : "own"]++;
            run.SecureBy[row.Number] = isNamed ? SecureCause.Record : SecureCause.Row;
            await run.RejectAsync(table, row, isNamed ? Owner : decision.Column ?? Owner, SecureSinglePathCheck.SecureCode).ConfigureAwait(false);
        }
        else if (beside.State == OwnerAnswerState.Secure)
        {
            run.Secure[row.IsUnderBatchParent ? "recordBesides" : "secondPassRecord"]++;
            run.SecureBy[row.Number] = SecureCause.Record;
            await run.RejectAsync(table, row, Owner, SecureSinglePathCheck.SecureCode).ConfigureAwait(false);
        }
        else if (row.NeedsWalk is { } column)
        {
            table.NeedsWalk++;
            await run.RejectAsync(table, row, column, StageCodes.ParentNeedsWalk).ConfigureAwait(false);
        }
        else if (!decision.IsAccepted && !(isOwnerOpen && (row.IsUnderBatchParent || (row.Own is not null && own.State == OwnerAnswerState.Undecided))))
        {
            await run.RejectAsync(table, row, decision.Column ?? "row", decision.Code!, own.State == OwnerAnswerState.Refused ? own.RefusalCode : null)
                .ConfigureAwait(false);
        }
        else if (row.Records is not null && beside.State == OwnerAnswerState.Refused)
        {
            await run.RejectAsync(table, row, Owner, StageCodes.OwnerRefused, beside.RefusalCode).ConfigureAwait(false);
        }
        else if ((isOwnerOpen && !row.IsUnderBatchParent) || (row.Records is not null && beside.State == OwnerAnswerState.Undecided))
        {
            table.Undecided++;
        }
        else if (row.IsUnderBatchParent)
        {
            run.AtLoad[row.Number] = true;
        }
    }

    /// <summary>Rejects the rows that a Secure row of the batch stands above, and theirs in turn, and the rows that stand on a circle; both also
    /// through lookups of the second pass.</summary>
    private async Task FollowLinksAsync(Run run, CancellationToken ct)
    {
        var lines = run.Spread();
        var circles = run.Circles();
        foreach (var table in run.Tables.Values)
        {
            var (first, count) = (run.Index.FirstOf(table.Name), run.Index.RowsOf(table.Name));
            if (!lines.Keys.Any(row => row >= first && row < first + count) && circles?.AsSpan(first, count).ContainsAnyExcept(0) is not true)
            {
                continue;
            }

            await foreach (var row in ReadAsync(run, table, ct).ConfigureAwait(false))
            {
                table.Counts.NextRow();
                if (lines.TryGetValue(row.Number, out var line))
                {
                    run.Secure[line]++;
                    await run.RejectAsync(table, row, ColumnTo(table, row, above => run.SecureBy[above] != SecureCause.None), SecureSinglePathCheck.SecureCode)
                        .ConfigureAwait(false);
                }

                if (circles?[row.Number] is > 0 and var circle)
                {
                    await run.RejectAsync(table, row, ColumnTo(table, row, above => circles[above] == circle), StageCodes.FilingCircle).ConfigureAwait(false);
                }
            }
        }

        // The first lookup that files the row under such a row of the batch.
        static string ColumnTo(TableRun table, ReadRow row, Func<int, bool> isSuch) => row.Bound!.BatchParents.Concat(row.Bound.Deferred)
            .First(parent => table.Filing.Contains(parent.Column) && parent.Parent.Row is { } above && isSuch(above.Row)).Column;
    }

    private ValidationCheckResult Result(Run run)
    {
        var tables = new JsonObject();
        foreach (var table in run.Tables.Values)
        {
            var content = table.Counts.ToJson();
            content["state"] = table.State;
            content["judged"] = table.Judged;
            content["updatesNotJudged"] = table.Updates;
            content["ownerUndecided"] = table.Undecided;
            content["parentNeedsWalk"] = table.NeedsWalk;
            var first = run.Index.FirstOf(table.Name);
            var waiting = Enumerable.Range(first, (int)run.Index.RowsOf(table.Name)).LongCount(row => run.AtLoad[row] && !run.IsRejected[row]);
            content["rowsDecidedAtLoad"] = waiting;
            content["decidedAtLoad"] = new JsonArray([.. (waiting == 0 ? [] : RecordInvariants.Entries)
                .Where(entry => entry.TableLogicalName == table.Name && Waiting.ContainsKey(entry.Order))
                .DistinctBy(entry => entry.Order).OrderBy(entry => entry.Order)
                .Select(entry => (JsonNode)new JsonObject
                {
                    ["order"] = entry.Order, ["name"] = entry.Invariant.Name, ["rows"] = waiting, ["state"] = Waiting[entry.Order],
                })]);
            tables[table.Name] = content;
        }

        var all = run.Tables.Values;
        List<string> codes =
        [
            .. all.Any(table => table.State == "closed") ? [StageCodes.TableClosed] : Array.Empty<string>(),
            .. all.Any(table => table.State == "not registered") ? [StageCodes.TableNotRegistered] : Array.Empty<string>(),
            .. all.Any(table => table.Updates > 0) ? [StageCodes.UpdateNotJudged] : Array.Empty<string>(),
            .. all.Any(table => table.Undecided > 0) ? [StageCodes.OwnerUndecided] : Array.Empty<string>(),
            .. run.IsNotBound ? [StageCodes.RowNotBound] : Array.Empty<string>(),
            .. run.IsFaulted ? [RecordInvariantRegistry.FaultCode] : Array.Empty<string>(),
        ];
        return new ValidationCheckResult(
            new JsonObject
            {
                ["countsRejectedRows"] = true,
                ["codes"] = new JsonArray([.. codes.Order(StringComparer.Ordinal).Select(code => (JsonNode)code)]),
                ["secure"] = new JsonObject(run.Secure.Select(line => KeyValuePair.Create(line.Key, (JsonNode?)line.Value))),
                ["tables"] = tables,
            },
            Blocks: codes.Count > 0);
    }

    /// <summary>The rows of one table, each as the rules get it. A dropped or skipped row, and one the schema check rejected, says only that.</summary>
    private async IAsyncEnumerable<ReadRow> ReadAsync(
        Run run, TableRun table, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var number = run.Index.FirstOf(table.Name);
        await foreach (var row in rows.ReadAsync(run.Context.BatchId, run.Context.Mapping, table.Name, ct).ConfigureAwait(false))
        {
            yield return Read(run, table, row, number++);
        }
    }

    private ReadRow Read(Run run, TableRun table, MappedRow row, int number)
    {
        var read = new ReadRow(number, row.Position, TransformValues.Text(row.Values.GetValueOrDefault(LandingColumns.SourceId)));
        if (run.Decided.Gone[number] || table.RejectedBySchema.Contains(row.Position))
        {
            return read;
        }

        if (run.Decided.Records.ContainsKey(number))
        {
            read.State = RowState.Update;
            return read;
        }

        if (!table.IsJudged)
        {
            return read;
        }

        var parents = run.Keys.Of(table.Name, row.Values).ToDictionary(parent => parent.Lookup.Column, parent => TargetOf(run, parent), StringComparer.Ordinal);
        var values = row.Values;
        List<string> without = [.. parents.Where(parent => parent.Value == default && table.Lookups[parent.Key].Optional).Select(parent => parent.Key)];
        if (without.Count > 0) // the row is loaded without them
        {
            values = values.Where(member => !without.Contains(member.Key)).ToDictionary(StringComparer.Ordinal);
        }

        var bound = read.Bound = RowBinder.Bind(values, table.Columns, table.Lookups, parents);
        if (bound.Refusals.Count > 0)
        {
            read.State = RowState.NotBound;
            return read;
        }

        read.State = RowState.Read;
        read.IsUnderBatchParent = bound.BatchParents.Any(parent => table.Filing.Contains(parent.Column));
        var entity = new Entity(table.Name); // judged and never sent
        foreach (var (column, value) in bound.Columns)
        {
            entity[column] = value;
        }

        read.Rule = new InvariantRow(entity, InvariantOperation.Create)
        {
            // What the row names and the rules cannot see here counts as supplied by its name.
            SuppliedColumns = bound.Columns.Keys.Concat(bound.BatchParents.Concat(bound.Deferred).Select(parent => parent.Column))
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            MappedCreatorId = bound.Creator,
        };
        read.NeedsWalk = table.Filing.FirstOrDefault(column =>
            bound.Columns.GetValueOrDefault(column) is EntityReference parent && RecordFilingLookups.ByTable.ContainsKey(parent.LogicalName));
        read.Own = read.IsUnderBatchParent ? null
            : table.Owner!.FactsNeeded(read.Rule, run.Rule).Select(request => (OwnerQuestion)request.Key).SingleOrDefault();
        read.Records = RecordsOf(table, read);
        return read;
    }

    /// <summary>
    /// The question for all records that the row names, without a creator, or null when its own question holds them all: that is so unless it
    /// stands under a row of the batch or names a record in a lookup of the second pass.
    /// </summary>
    private static OwnerQuestion? RecordsOf(TableRun table, ReadRow read)
    {
        var bound = read.Bound!;
        var later = bound.Deferred.Where(parent => parent.Parent.Record is not null).ToDictionary(parent => parent.Column, parent => parent.Parent.Record!.Value);
        List<OwnerQuestionParent> named = [.. OwnershipLookups.ByTable[table.Name]
            .Select(lookup => (lookup.Column, lookup.Target, Id: later.TryGetValue(lookup.Column, out var id) ? id
                : (bound.Columns.GetValueOrDefault(lookup.Column) as EntityReference)?.Id))
            .Where(parent => parent.Id is not null).Select(parent => new OwnerQuestionParent(parent.Column, parent.Target, parent.Id!.Value))];
        (Guid Type, Guid Record)? pair = bound.Columns.GetValueOrDefault(RecordColumnSets.RegardingPairTypeColumn) is EntityReference type
            && Guid.TryParse(bound.Columns.GetValueOrDefault(RecordColumnSets.RegardingPairIdColumn) as string, out var record) && record != Guid.Empty
                ? (type.Id, record)
                : null; // half a pair is the rules' to refuse
        var isAsked = named.Exists(parent => later.ContainsKey(parent.Column)) || (read.IsUnderBatchParent && (named.Count > 0 || pair is not null));
        return isAsked ? new OwnerQuestion(table.Name, named, pair?.Type, pair?.Record) : null;
    }

    /// <summary>What a parent key names: a record, a row of the batch without one, or neither when it does not name one parent.</summary>
    private ParentTarget TargetOf(Run run, NamedParent parent)
    {
        if (parent.Column.IsSourceId && run.Index.Find(parent.Column, parent.Key).Count > 1)
        {
            return default;
        }

        if (records.RowOf(run.Index, run.Decided, parent) is >= 0 and var row)
        {
            return run.Decided.Records.TryGetValue(row, out var record) ? new ParentTarget(record.Id, null) : new ParentTarget(null, new BatchParentId(row));
        }

        return records.Find(parent.Column, parent.Key) is { Count: 1 } found && found.Record != Guid.Empty ? new ParentTarget(found.Record, null) : default;
    }

    /// <summary>Runs a read that the rules depend on. One that fails ends the run: it never reads as "nothing found".</summary>
    private async Task<T> FactsAsync<T>(ValidationContext context, Func<Task<T>> read, CancellationToken ct)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (OptionsValidationException ex)
        {
            logger.LogError("Settings of the record rules. BatchId={BatchId} Failures={Failures}", context.BatchId, string.Join(' ', ex.Failures)); // names, no value
            throw;
        }
        catch (Exception ex) when (ex is not StageRefusedException && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError("Facts of the record rules not read. BatchId={BatchId} MapRunId={MapRunId} ExceptionType={ExceptionType}",
                context.BatchId, context.MapRunId, ex.GetType().Name);
            throw new StageRefusedException(StageCodes.RuleFactsUndecided);
        }
    }

    /// <summary>The job's own words for a code: a rule's own reason may quote the row.</summary>
    private static string Words(string code, string? detail) => code switch
    {
        SecureSinglePathCheck.SecureCode => "the row is Secure, or stands under a Secure record; the Secure pass takes it.",
        RecordNumberCheck.NumberTakenCode => "the number is already used.",
        RecordNumberCheck.NumberRequiredCode => "a new record needs its number.",
        RecordNumberCheck.PlatformNumberShapeCode => "the number has the form that Spaarke gives its own.",
        StageCodes.ParentMissing => "the column does not name exactly one parent.",
        StageCodes.FilingCircle => "the lookups of the batch file this row under itself.",
        StageCodes.ParentNeedsWalk => "the parent is a record that is itself filed, and what is above it is not read yet.",
        StageCodes.RowNotBound => "the column does not take the value.",
        StageCodes.OwnerRefused or OwnerCheck.RefusedCode => $"Spaarke gives this row no owner ({detail}).",
        OwnerCheck.UndecidedCode => "the owner cannot be told.",
        OwnerScopeCheck.OutOfScopeCode => "the owner is not in a unit that this load writes to.",
        OwnerScopeCheck.UndecidedCode => "the unit of the owner cannot be told.",
        RecordInvariantRegistry.FaultCode => "a record rule failed.",
        _ => "a record rule refuses the row.",
    };

    private enum RowState
    {
        NotJudged,
        Update,
        NotBound,
        Read,
    }

    /// <summary>Why a row counts as Secure for the rows under it.</summary>
    private enum SecureCause : byte
    {
        None,
        Row,
        Record,
    }

    private sealed class ReadRow(int number, StagedRowPosition position, string? sourceId)
    {
        public int Number => number;

        public StagedRowPosition Position => position;

        public string? SourceId => sourceId;

        public RowState State { get; set; }

        public BoundRow? Bound { get; set; }

        public InvariantRow? Rule { get; set; }

        /// <summary>Whether a lookup that files the row names a row of the batch without a record.</summary>
        public bool IsUnderBatchParent { get; set; }

        /// <summary>The question the rules ask about the row, and that for all records it names.</summary>
        public OwnerQuestion? Own { get; set; }

        public OwnerQuestion? Records { get; set; }

        public IEnumerable<OwnerQuestion> Questions => new[] { Own, Records }.OfType<OwnerQuestion>();

        /// <summary>The column that names a filed record of Dataverse, or null.</summary>
        public string? NeedsWalk { get; set; }

        public InvariantRowDecision? Decision { get; set; }

        /// <summary>What the field mapping came to, whatever was decided about the row afterwards. It holds values: only its counts leave this
        /// check.</summary>
        public FilingParentFill? Fill { get; set; }
    }

    private sealed class TableRun(
        string name, RecordTableAdmission admission, FindingCounts counts, IReadOnlyDictionary<string, ColumnMetadata> columns,
        IReadOnlyDictionary<string, ParentLookup> lookups, IReadOnlySet<StagedRowPosition> rejectedBySchema)
    {
        public string Name => name;

        /// <summary>Whether the table has rules; those of a closed table are asked too.</summary>
        public bool IsJudged { get; } = admission is not RecordTableAdmission.Unregistered && RecordInvariants.Entries.Any(entry => entry.TableLogicalName == name);

        /// <summary>What the report says of the table: only a judged one may be loaded.</summary>
        public string State => admission is RecordTableAdmission.Unregistered ? "not registered"
            : admission is RecordTableAdmission.Admitted ? (IsJudged ? "judged" : "not registered")
            : "closed";

        public FindingCounts Counts => counts;

        public IReadOnlyDictionary<string, ColumnMetadata> Columns => columns;

        public IReadOnlyDictionary<string, ParentLookup> Lookups => lookups;

        public IReadOnlySet<StagedRowPosition> RejectedBySchema => rejectedBySchema;

        /// <summary>The lookups that file a row.</summary>
        public IReadOnlyList<string> Filing { get; } = [.. (OwnershipLookups.ByTable.GetValueOrDefault(name) ?? []).Select(lookup => lookup.Column)];

        public OwnerCheck? Owner { get; } = OwnershipLookups.ByTable.ContainsKey(name) ? new OwnerCheck(name) : null;

        public long Judged { get; set; }

        public long Updates { get; set; }

        public long Undecided { get; set; }

        public long NeedsWalk { get; set; }
    }

    private sealed class Run(
        ValidationContext context, KeyIndex index, DedupeResult decided, ParentKeys keys, RecordRules rules, Func<RowFinding, ValueTask> report,
        InvariantWriteContext rule, JudgedFieldMapping mapping)
    {
        private readonly List<(int Parent, int Row, bool IsLater)> _links = [];

        public ValidationContext Context => context;

        public KeyIndex Index => index;

        public DedupeResult Decided => decided;

        public ParentKeys Keys => keys;

        public RecordRules Rules => rules;

        public InvariantWriteContext Rule => rule;

        public JudgedFieldMapping Mapping => mapping;

        public Dictionary<string, TableRun> Tables { get; } = new(StringComparer.Ordinal);

        public SecureCause[] SecureBy { get; } = new SecureCause[index.Rows];

        public BitArray AtLoad { get; } = new(index.Rows);

        public BitArray IsRejected { get; } = new(index.Rows);

        public bool IsNotBound { get; set; }

        public bool IsFaulted { get; set; }

        /// <summary>The rejected rows by how Secure was seen.</summary>
        public SortedDictionary<string, long> Secure { get; } = new(StringComparer.Ordinal)
        {
            ["own"] = 0,
            ["record"] = 0,
            ["recordBesides"] = 0,
            ["parentInBatch"] = 0,
            ["aboveInDataverse"] = 0,
            ["secondPass"] = 0,
            ["secondPassRecord"] = 0,
        };

        /// <summary>Notes the rows of the batch that file the row.</summary>
        public void Hold(ReadRow row)
        {
            var filing = Tables[index.TableOf(row.Number)].Filing;
            _links.AddRange(row.Bound!.BatchParents.Select(parent => (parent, false)).Concat(row.Bound.Deferred.Select(parent => (parent, true)))
                .Where(link => link.parent.Parent.Row is not null && filing.Contains(link.parent.Column))
                .Select(link => (link.parent.Parent.Row!.Value.Row, row.Number, link.Item2)));
        }

        /// <summary>Marks every row that a marked one stands above, and gives the line of the report under which each counts: what the create
        /// needs comes before the second pass, and a Secure row before a Secure record.</summary>
        public Dictionary<int, string> Spread()
        {
            var lines = new Dictionary<int, string>();
            _links.Sort();
            var open = new PriorityQueue<(int Row, SecureCause Cause, string Line), int>();
            for (var row = 0; row < SecureBy.Length; row++)
            {
                Open(row);
            }

            while (open.TryDequeue(out var next, out _))
            {
                if (SecureBy[next.Row] == SecureCause.None)
                {
                    SecureBy[next.Row] = next.Cause;
                    lines[next.Row] = next.Line;
                    Open(next.Row);
                }
            }

            return lines;

            void Open(int parent)
            {
                var cause = SecureBy[parent];
                if (cause == SecureCause.None)
                {
                    return;
                }

                for (var at = ~_links.BinarySearch((parent, -1, false)); at < _links.Count && _links[at].Parent == parent; at++)
                {
                    var (_, row, isLater) = _links[at];
                    var line = isLater ? "secondPass" : cause == SecureCause.Row ? "parentInBatch" : "aboveInDataverse";
                    open.Enqueue((row, cause, line), (isLater ? 2 : 0) + (cause == SecureCause.Row ? 0 : 1));
                }
            }
        }

        /// <summary>The number of the circle each row stands on, 0 for none; null when there is no circle.</summary>
        public int[]? Circles() => FilingCircles.Of(index.Rows, _links);

        public ValueTask RejectAsync(TableRun table, ReadRow row, string column, string code, string? detail = null)
        {
            if (IsRejected[row.Number])
            {
                table.Counts.Warn(column, code); // the row is counted already
            }
            else
            {
                table.Counts.Reject(column, code);
                IsRejected[row.Number] = true;
            }

            return report(new RowFinding(table.Name, row.Position, row.SourceId, RowFindingSeverity.Rejected, code, $"{column}: {Words(code, detail)}"));
        }
    }
}
