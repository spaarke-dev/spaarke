using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>One enabled policy and its current version, as the evaluator needs them (task 031).</summary>
/// <param name="Lane"><see cref="SignalWriter.LaneDecide"/> or <see cref="SignalWriter.LaneDo"/> (<c>sprk_policy.sprk_lane</c>).</param>
/// <param name="RuleType"><c>sprk_policyversion.sprk_ruletype</c>, by name or option value.</param>
public sealed record SignalEvaluationPolicy(
    Guid PolicyId,
    string PolicyCode,
    int Lane,
    Guid PolicyVersionId,
    string? RuleType,
    string? RuleBody,
    string? MessageTemplate);

/// <summary>
/// One subject the policy's predicate holds for (task 031). <see cref="Core"/> is the core record the writer would group it
/// under; when the writer refuses to derive one, <see cref="Core"/> is null and <see cref="CoreRefusalReason"/> carries the
/// writer's bounded reason (D-38: a refusal, never a skip).
/// </summary>
/// <param name="DueDate">The subject's date the Signal carries (D-27), or null for a subject without one.</param>
/// <param name="FactValues">The detection-time facts the predicate read for this subject (FR-03 snapshot, §0.3).</param>
/// <param name="Evidence">One witness line per <c>exists</c> clause (D-23, FR-48), when a witness row was found.</param>
/// <param name="CoreRefusalCause">Task 143 (review F1): the writer's escalation behind <see cref="CoreRefusalReason"/> (its
/// message and inner fault), so the job's Error log names the cause, not only the reason tag.</param>
public sealed record SignalHit(
    string SubjectEntity,
    Guid SubjectId,
    string? DisplayName,
    string? RecordNumber,
    SignalCoreRecord? Core,
    string? CoreRefusalReason,
    DateTime? DueDate,
    IReadOnlyDictionary<string, object?> FactValues,
    IReadOnlyList<SignalEvidenceRef> Evidence,
    Exception? CoreRefusalCause = null)
{
    /// <summary>Every row that satisfies an <c>exists</c> clause for this subject, of a baseline pass only
    /// (<see cref="SignalEvaluator.EvaluateWithWitnessesAsync"/>); empty otherwise. <see cref="Evidence"/> holds the latest one per clause.</summary>
    public IReadOnlyList<SignalWitness> Witnesses { get; init; } = Array.Empty<SignalWitness>();
}

/// <summary>One row that satisfies an <c>exists</c> clause. <paramref name="Date"/> is the value of the clause's date column, null when the row
/// holds none or the clause names none.</summary>
public sealed record SignalWitness(string Table, Guid Id, string Clause, DateTime? Date);

/// <summary>A subject a rule could not judge for want of an input (task 025b). <see cref="Reason"/> is a bounded sentence with no
/// record values beyond the figures the rule reads.</summary>
public sealed record SignalMissingInput(string SubjectEntity, Guid SubjectId, string Field, string Reason);

/// <summary>The result of <see cref="SignalEvaluator.EvaluateAsync"/>. <see cref="PolicyValid"/> false means the version
/// failed the evaluation-time gate (already logged and metered by <see cref="PolicyVersionValidator"/>): no hits, and the
/// caller must not close anything on the strength of it.</summary>
/// <param name="MissingInputs">Subjects the rule could not judge because an input it needs was absent (task 025b: a utilization
/// rule over a subject with no budget above zero). They are not hits, and each is named here with the reason, never silently
/// dropped. Empty for every rule that has no such input.</param>
public sealed record SignalEvaluation(
    bool PolicyValid,
    string? SubjectEntity,
    DateTimeOffset WindowAnchorUtc,
    int QuietWindowDays,
    IReadOnlyList<SignalHit> Hits,
    IReadOnlyList<SignalMissingInput>? MissingInputs = null)
{
    internal static SignalEvaluation Invalid { get; } =
        new(false, null, default, PredicateCompiler.DefaultQuietWindowDays, Array.Empty<SignalHit>());

    /// <summary>Task 232 (D-230, #1767): the matter or project column a base-derived Threshold compared (spend, budget or utilization,
    /// <see cref="FinanceBaseValues.IsDerived"/>), judged from the invoice and budget rows; null for every other rule. The job recalculates
    /// the stored roll-up of each subject it raises such a Signal for, so the form shows the figure the Signal states.</summary>
    public string? DerivedThresholdField { get; init; }
}

/// <summary>
/// The side-effect-free evaluation core (task 031; reconciliation B.2 row 031, M-7): <c>Evaluate(version, scope)</c> returns,
/// per subject the predicate holds for, the hit, its core record, its witness evidence and its facts. It WRITES NOTHING and
/// takes no lock: every read goes through the shared app-only <see cref="IGenericEntityService"/>, and the core record comes
/// from <see cref="SignalWriter.DeriveCoreRecordAsync"/>, which only reads. The nightly job (<see cref="SignalReevaluationJob"/>)
/// wraps it with the writes; the event triggers (task 032) and the admin dry run (task 101) reuse it as is.
/// </summary>
/// <remarks>
/// <para><b>The gate.</b> The compiled predicate comes only from <see cref="PolicyVersionValidator.TryPrepareForEvaluation"/>
/// (task 022 F6). The compiled query is copied as TEXT and widened; the <see cref="CompiledPredicate"/> itself is never
/// cloned (<c>PredicateCompilerCallerGuardTests</c>).</para>
/// <para><b>Per-item today (D-25, FR-47).</b> For a <c>when</c> field that is a Date Only column
/// (<see cref="CompiledPredicate.DateOnlyWhenFields"/>), a relative bound (<c>now</c>, <c>now-Nd</c>) means a calendar day in
/// the item's own zone: the assignee's, else UTC (D-129: never the owner's, records are owned by teams), through the shared <see cref="DataverseRecipientDays"/>
/// (task 098). The compiled bound is instant-anchored, so it can both include and exclude an item near midnight; the query
/// is therefore WIDENED by two days on each such bound and every returned row is re-judged against its own today. A row
/// whose judgement is the same for every possible today needs no time-zone lookup.</para>
/// <para><b>Facts (§0.3).</b> A <c>when</c> field's fact is the subject's own value; an <c>exists</c> field's fact is the
/// clause's pinned literal (the one value it fixes the field to). A <c>notExists</c> field is never a fact.</para>
/// <para><b>Witnesses (D-23, FR-48).</b> For each <c>exists</c> clause, the matching related row with the latest date is the
/// witness: kind, ref, the row's display text and source, its date as <c>asOf</c>, and the clause id <c>all[N]</c> (task
/// 026's convention). Witness values go to <c>sprk_evidencerefs</c> only, never into the sentence.</para>
/// <para>§11: <i>Existing</i> — <see cref="PolicyVersionValidator"/> compiles, <see cref="SignalWriter"/> writes one Signal;
/// nothing runs a compiled predicate. <i>Extension</i> — the writer is the write side and must stay free of query logic, and
/// the validator must stay side-effect free of Dataverse reads; the admin dry run (101) and event triggers (032) need this
/// core without the writes. <i>Cost of doing nothing</i> — no Signal is ever raised or closed (FR-11, FR-15).</para>
/// </remarks>
public sealed class SignalEvaluator
{
    /// <summary>FetchXML page size for the subject query and the witness queries.</summary>
    internal const int PageSize = 500;

    /// <summary>Pages read before the evaluation stops. Reaching it is the POML's escalation trigger (a full pass too
    /// expensive): the policy fails loudly rather than being silently narrowed.</summary>
    internal const int MaxPages = 200;

    /// <summary>Days each Date Only relative bound is widened by before the per-item judgement (zones span UTC-12..UTC+14).</summary>
    internal const int DateOnlyWideningDays = 2;

    /// <summary>The contact column naming who an item is FOR (D-25), on the Do-lane subjects that have one. To Do and event carry
    /// <c>sprk_assignedto</c>; a work assignment's individual is its Assigned To Internal (D-129, task 227), read from
    /// <see cref="OwnedChildWrite.ForPersonColumns"/> so the evaluator and the worklist's "mine" test cannot diverge.</summary>
    internal static readonly FrozenDictionary<string, string> AssigneeColumnBySubject =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sprk_todo"] = "sprk_assignedto",
            ["sprk_event"] = "sprk_assignedto",
            ["sprk_workassignment"] = OwnedChildWrite.ForPersonColumns["sprk_workassignment"].Column,
        }.ToFrozenDictionary();

    /// <summary>The witness row's display text and source columns per related table (FR-48). A table not listed gives a
    /// witness line with no text.</summary>
    internal static readonly FrozenDictionary<string, (string? Text, string? Source)> WitnessColumnsByEntity =
        new Dictionary<string, (string? Text, string? Source)>(StringComparer.Ordinal)
        {
            ["sprk_communication"] = ("sprk_subject", "sprk_from"),
            ["sprk_budgetrevision"] = ("sprk_name", null),
        }.ToFrozenDictionary();

    private readonly PolicyVersionValidator _validator;
    private readonly IGenericEntityService _entities;
    private readonly SignalWriter _writer;
    private readonly OntologyWriterDataverseClient _writerClient;
    private readonly ILogger<SignalEvaluator> _logger;
    private readonly SignalEvaluationProbe _probe;

    /// <param name="writerClient">Task 165b-4 (ontology-r1 Q2): the one writer-id source
    /// (<see cref="OntologyWriterDataverseClient.GetWriterUserIdAsync"/>, cached WhoAmI), as <c>DecisionCommitService</c> takes it. Read only when a
    /// policy reads spend and its candidates have counted invoices: counted spend keeps an invoice only when the writer created its approve record.</param>
    public SignalEvaluator(
        PolicyVersionValidator validator, IGenericEntityService entities, SignalWriter writer, OntologyWriterDataverseClient writerClient,
        ILogger<SignalEvaluator> logger)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _writerClient = writerClient ?? throw new ArgumentNullException(nameof(writerClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // The connection of every read below, so the proof is about the hit query.
        _probe = new SignalEvaluationProbe(_entities, ReportRefusal, ReportNoEnd);
    }

    /// <summary>
    /// Begins a run (data-onboarding task 041): proves that this connection reads the Don't Monitor flag and the import batches, and reads
    /// which batches have ended. Every path that evaluates starts here; nothing evaluates without the run it returns.
    /// </summary>
    /// <param name="alsoCounted">One batch whose rows count in this run although it has not ended; null for every run but that batch's own.</param>
    /// <param name="despiteFlag">One record that counts in this run although it is flagged; null for every run but that record's own.
    /// Only <see cref="SignalBaseline"/> passes either (Enforced by: <c>SignalBaselineRunGuardTests</c>).</param>
    /// <exception cref="SignalEvaluationRefusedException">Not proven: nothing may be evaluated or written. Already logged and
    /// metered.</exception>
    public Task<SignalEvaluationRun> BeginRunAsync(CancellationToken ct = default, Guid? alsoCounted = null, (string Table, Guid Id)? despiteFlag = null) =>
        _probe.BeginAsync(alsoCounted, despiteFlag, ct);

    /// <summary>Whether <paramref name="table"/> carries the Don't Monitor flag.</summary>
    internal static bool HasFlag(string? table) => table is not null && SignalGuardTerms.FlagTables.Contains(table);

    /// <summary>The guard's own codes for the same facts (<see cref="MigrationGuard"/>): one Warning per batch and run. A null status: the batch
    /// came back without one.</summary>
    private void ReportNoEnd(Guid batchId, ImportBatchStatus? status)
    {
        if (status is { } end)
        {
            _logger.LogWarning(
                "{Code}: import batch {ImportBatchId} is {Status} and names no person for it; its rows do not count in this run of Signal evaluation.",
                MigrationGuard.BatchPersonMissingCode, batchId, end);
            return;
        }

        _logger.LogWarning(
            "{Code}: import batch {ImportBatchId} was read without a status; its rows do not count in this run of Signal evaluation.",
            MigrationGuard.BatchUnreadableCode, batchId);
    }

    /// <summary>One Error log and one <c>ontology.writer.failures</c> count per refused run, whatever path it is on: the existing
    /// writer-failures alert fires on any count.</summary>
    private void ReportRefusal(SignalEvaluationRefusedException refused)
    {
        OntologyWriterTelemetry.RecordFailure(OntologyWriterFailureReason.EvaluationRefused);
        _logger.LogError(OntologyWriterEvents.EvaluationRefused, refused,
            "Signal evaluation was refused ({Code}, {Reason}); nothing more is evaluated or written in this run.",
            SignalEvaluationRefusedException.Code, refused.Reason);
    }

    /// <summary>
    /// Which of <paramref name="ids"/>, records of <paramref name="table"/>, a guard term leaves out of <paramref name="run"/>, and which term.
    /// The rule did not judge them. A record that no longer exists is not in the answer.
    /// </summary>
    /// <param name="dueColumn">The table's date column (<see cref="SignalWriter.DueDateColumnBySubject"/>) to read with it, or null; the date is
    /// taken as <see cref="SignalHit.DueDate"/> takes it.</param>
    internal async Task<IReadOnlyList<(Guid Id, SignalGuardVerdict Verdict, DateTime? DueDate)>> LeftOutAsync(
        SignalEvaluationRun run, string table, IReadOnlyCollection<Guid> ids, string? dueColumn, CancellationToken ct) =>
        (await JudgeAsync(run, table, ids, dueColumn, ct).ConfigureAwait(false)).Where(row => row.Verdict != SignalGuardVerdict.Counts).ToList();

    /// <summary><see cref="LeftOutAsync"/> with the records that count too: a record of a table with a guard term that is not in the answer was
    /// not returned by the read.</summary>
    internal async Task<IReadOnlyList<(Guid Id, SignalGuardVerdict Verdict, DateTime? DueDate)>> JudgeAsync(
        SignalEvaluationRun run, string table, IReadOnlyCollection<Guid> ids, string? dueColumn, CancellationToken ct)
    {
        var columns = SignalGuardTerms.ColumnsFor(table);
        if (columns.Length == 0)
        {
            return Array.Empty<(Guid, SignalGuardVerdict, DateTime?)>();
        }

        if (dueColumn is not null)
        {
            columns = [.. columns, dueColumn];
        }

        var judged = new List<(Guid, SignalGuardVerdict, DateTime?)>();
        foreach (var chunk in ids.Distinct().Chunk(PageSize))
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns) };
            query.Criteria.AddCondition(table + "id", ConditionOperator.In, chunk.Cast<object>().ToArray());
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            judged.AddRange(rows.Entities
                .Select(row => (row.Id, SignalGuardTerms.Judge(row, run.EndedBatches),
                    dueColumn is null ? null : row.GetAttributeValue<DateTime?>(dueColumn)?.Date)));
        }

        return judged;
    }

    /// <summary>
    /// Evaluates <paramref name="policy"/>'s current version over every subject (<paramref name="subjectId"/> null) or one.
    /// Writes nothing. A Dataverse read failure propagates: the caller must treat the policy's truth as unknown this run.
    /// </summary>
    /// <param name="run">The run this evaluation belongs to (<see cref="BeginRunAsync"/>).</param>
    public Task<SignalEvaluation> EvaluateAsync(
        SignalEvaluationPolicy policy, Guid? subjectId, SignalEvaluationRun run, CancellationToken ct = default) =>
        EvaluateAsync(policy, subjectId, run, amongWithOpenBatches: null, everyWitness: false, ct);

    /// <summary><see cref="EvaluateAsync(SignalEvaluationPolicy, Guid?, SignalEvaluationRun, CancellationToken)"/> with
    /// <see cref="SignalHit.Witnesses"/> filled, every page read. A read that fails or does not reach the end throws.</summary>
    internal Task<SignalEvaluation> EvaluateWithWitnessesAsync(
        SignalEvaluationPolicy policy, Guid? subjectId, SignalEvaluationRun run, CancellationToken ct) =>
        EvaluateAsync(policy, subjectId, run, amongWithOpenBatches: null, everyWitness: true, ct);

    /// <summary>The subjects of <paramref name="policy"/> whose condition can depend on <paramref name="record"/> counting: the record itself when
    /// the rule is about its table, and the record each <c>exists</c> clause over its table joins it to.</summary>
    /// <exception cref="SignalPolicyUnevaluableException">A column that joins the clause is not in this environment's schema.</exception>
    internal async Task<IReadOnlyList<Guid>> SubjectsDependingOnAsync(SignalEvaluationPolicy policy, (string Table, Guid Id) record, CancellationToken ct)
    {
        using var body = PredicateCompiler.ParseBounded(policy.RuleBody);
        var subject = body.RootElement.GetProperty("subject").GetString();
        var subjects = new HashSet<Guid>();
        if (subject == record.Table)
        {
            subjects.Add(record.Id);
        }

        var paths = ReadClauses(body.RootElement).Where(c => c.IsExists && c.Related == record.Table).Select(c => c.Path).Distinct(StringComparer.Ordinal).ToArray();
        if (paths.Length > 0)
        {
            Entity row;
            try
            {
                row = await _entities.RetrieveAsync(record.Table, record.Id, paths, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException
                && TryClassifyMissingSchema(ex, record.Table, paths.Select(p => (record.Table, p)), out var reason))
            {
                throw new SignalPolicyUnevaluableException(reason, ex);
            }

            subjects.UnionWith(paths.Select(p => row.GetAttributeValue<EntityReference>(p)).OfType<EntityReference>().Select(r => r.Id));
        }

        return subjects.ToList();
    }

    /// <summary>
    /// Data-onboarding task 041: which of <paramref name="subjectIds"/>, subjects that are no hit, the same rule holds for when rows of an
    /// import batch that has not ended count too. Their condition is not known to be false. The other guard terms stay. Empty, without a
    /// query, when no <c>exists</c> clause of the rule reads a table that has the batch term. A read failure propagates.
    /// </summary>
    internal async Task<IReadOnlySet<Guid>> HeldByRowsOfAnOpenBatchAsync(
        SignalEvaluationPolicy policy, IReadOnlyCollection<Guid> subjectIds, SignalEvaluationRun run, CancellationToken ct)
    {
        var held = new HashSet<Guid>();
        using var body = PredicateCompiler.ParseBounded(policy.RuleBody);
        if (!ReadClauses(body.RootElement).Any(c => c.IsExists && SignalGuardTerms.BatchTables.Contains(c.Related)))
        {
            return held;
        }

        foreach (var chunk in subjectIds.Distinct().Chunk(PredicateCompiler.MaxInListLength))
        {
            var evaluation = await EvaluateAsync(policy, subjectId: null, run, chunk, everyWitness: false, ct).ConfigureAwait(false);
            if (!evaluation.PolicyValid)
            {
                throw new InvalidOperationException($"Policy {policy.PolicyCode} was valid at the start of its pass and is not now.");
            }

            held.UnionWith(evaluation.Hits.Select(h => h.SubjectId));
        }

        return held;
    }

    /// <param name="amongWithOpenBatches">Null for an evaluation. Otherwise only these subjects, without the batch term, and each hit names its
    /// subject only: no core record, facts or witnesses are read (<see cref="HeldByRowsOfAnOpenBatchAsync"/>).</param>
    /// <param name="everyWitness">True: each hit also names every witness row (<see cref="SignalHit.Witnesses"/>).</param>
    private async Task<SignalEvaluation> EvaluateAsync(
        SignalEvaluationPolicy policy, Guid? subjectId, SignalEvaluationRun run, IReadOnlyCollection<Guid>? amongWithOpenBatches, bool everyWitness,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var snapshot = new PolicyVersionSnapshot(
            policy.PolicyVersionId, policy.PolicyCode, policy.RuleType, policy.RuleBody, policy.MessageTemplate);
        if (!_validator.TryPrepareForEvaluation(snapshot, subjectId, run, out var compiled, withBatchTerm: amongWithOpenBatches is null))
        {
            return SignalEvaluation.Invalid;
        }

        using var body = PredicateCompiler.ParseBounded(policy.RuleBody);
        var root = body.RootElement;
        var anchor = compiled.WindowAnchorUtc;
        var subject = compiled.SubjectEntity;

        var whenFields = root.TryGetProperty("when", out var when) && when.ValueKind == JsonValueKind.Object
            ? when.EnumerateObject().Select(p => p.Name).ToList()
            : new List<string>();
        // Task 025: a Threshold body's compared column is read from the subject like a 'when' field, so its value is a
        // fact too (section 0.3: a template may name it). Nothing else about the evaluation depends on the rule type.
        if (root.TryGetProperty("threshold", out var threshold) && threshold.ValueKind == JsonValueKind.Object
            && threshold.TryGetProperty("field", out var thresholdField) && thresholdField.GetString() is { } comparedColumn
            && !whenFields.Contains(comparedColumn))
        {
            whenFields.Add(comparedColumn);
        }

        var dateBounds = ReadDateOnlyBounds(when, compiled.DateOnlyWhenFields);
        var catalog = await ReadCatalogFieldsAsync(subject, ct).ConfigureAwait(false);
        SignalWriter.DueDateColumnBySubject.TryGetValue(subject, out var dueColumn);
        var assigneeColumn = dateBounds.Count > 0 && AssigneeColumnBySubject.TryGetValue(subject, out var a) ? a : null;

        // Task 025b (D-122): a Threshold on a matter's or project's spend, budget or utilization is judged from the invoice and
        // budget rows, never from the stored copy (a plain column that only a form edit refreshes, so it can be arbitrarily stale).
        var derived = compiled.Threshold is { BaseDerived: true } comparison ? comparison : null;

        var columns = new List<string>(whenFields);
        if (derived is not null) columns.RemoveAll(c => c == derived.Field);
        if (dueColumn is not null) columns.Add(dueColumn);
        if (catalog.DisplayField is not null) columns.Add(catalog.DisplayField);
        if (catalog.NumberField is not null) columns.Add(catalog.NumberField);
        if (dateBounds.Count > 0 && assigneeColumn is not null)
        {
            // D-25 as amended by D-129: "today" is the assignee's alone. ownerid is never read as a person (records are owned by teams).
            columns.Add(assigneeColumn);
        }

        var fetch = XDocument.Parse(compiled.FetchXml);
        var entity = fetch.Root!.Element("entity")!;
        if (derived is not null)
        {
            RemoveThresholdCondition(entity, derived);
        }

        WidenDateOnlyBounds(entity, dateBounds, anchor);
        if (amongWithOpenBatches is not null)
        {
            var among = new XElement("condition", new XAttribute("attribute", compiled.SubjectIdAttribute), new XAttribute("operator", "in"),
                amongWithOpenBatches.Select(id => new XElement("value", id.ToString("D", CultureInfo.InvariantCulture))));
            if (entity.Element("filter") is { } rootFilter)
            {
                rootFilter.Add(among);
            }
            else
            {
                entity.Add(new XElement("filter", new XAttribute("type", "and"), among));
            }
        }

        foreach (var column in columns.Distinct(StringComparer.Ordinal).Where(c => c != compiled.SubjectIdAttribute))
        {
            entity.AddFirst(new XElement("attribute", new XAttribute("name", column)));
        }

        var rows = await GuardRuleReadAsync(() => RetrieveAllAsync(fetch, ct), compiled).ConfigureAwait(false);

        var recipientDays = dateBounds.Count > 0 ? new DataverseRecipientDays(_entities, anchor) : null;
        var candidates = new List<Entity>();
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
        {
            var id = row.GetAttributeValue<Guid?>(compiled.SubjectIdAttribute) ?? row.Id;
            if (id == Guid.Empty || !seen.Add(id))
            {
                continue;
            }

            row.Id = id;
            if (recipientDays is null || await HoldsForRecipientAsync(row, dateBounds, assigneeColumn, recipientDays, ct).ConfigureAwait(false))
            {
                candidates.Add(row);
            }
        }

        // The candidates are the subjects the rule's scope selects (its 'when' and, for a triggered run, the one subject). Now the
        // comparison: spend and budget per candidate from reads per chunk of candidates (never one per subject), utilization in C#,
        // then the operator and number the author declared.
        var computed = new Dictionary<Guid, decimal>();
        var missing = new List<SignalMissingInput>();
        if (derived is not null)
        {
            var (needSpend, needBudget) = FinanceBaseValues.Needs(derived.Field);
            // Task 165b-4: counted spend decides only from server-written sources (an invoice counts only with the writer's approve record).
            // The writer id is a provider the reader calls lazily (round 2): only when the candidates have counted invoice rows. With none,
            // spend is 0 and WhoAmI is not asked; with some, a fault or an empty id throws and this policy's truth is unknown this run. A
            // policy that reads no spend never asks.
            var bases = await FinanceBaseValues.ReadAsync(
                _entities, subject, candidates.Select(r => r.Id).ToList(), needSpend, needBudget, _writerClient.GetWriterUserIdAsync, ct, _logger)
                .ConfigureAwait(false);
            var judged = new List<Entity>(candidates.Count);
            foreach (var row in candidates)
            {
                var (spend, budget) = bases[row.Id];
                if (FinanceBaseValues.ValueOf(derived.Field, spend, budget, out var reason) is not { } value)
                {
                    missing.Add(new SignalMissingInput(subject, row.Id, derived.Field, reason!));
                    continue;
                }

                if (ThresholdHolds(value, derived.FetchOperator, derived.Value))
                {
                    computed[row.Id] = value;
                    judged.Add(row);
                }
            }

            candidates = judged;
            if (missing.Count > 0)
            {
                _logger.LogInformation(
                    "Policy {PolicyCode}: {Count} {SubjectEntity} subject(s) could not be judged on {Field} (missing input, first: {Reason}); " +
                    "they do not fire.", policy.PolicyCode, missing.Count, subject, derived.Field, missing[0].Reason);
            }
        }

        if (amongWithOpenBatches is not null)
        {
            return new SignalEvaluation(true, subject, anchor, compiled.QuietWindowDays, candidates.Select(row => new SignalHit(
                subject, row.Id, DisplayName: null, RecordNumber: null, Core: null, CoreRefusalReason: null, DueDate: null,
                FactValues: new Dictionary<string, object?>(), Evidence: Array.Empty<SignalEvidenceRef>())).ToList(), missing);
        }

        var clauses = ReadClauses(root);
        var witnessRows = everyWitness ? new Dictionary<Guid, List<SignalWitness>>() : null;
        var witnesses = await GuardRuleReadAsync(
            () => ReadWitnessesAsync(entity, clauses, candidates.Select(r => r.Id).ToList(), anchor, witnessRows, ct), compiled).ConfigureAwait(false);
        var pinnedFacts = ReadPinnedFacts(clauses, anchor);

        var hits = new List<SignalHit>(candidates.Count);
        var recordTypes = everyWitness ? new Dictionary<string, Guid>(StringComparer.Ordinal) : null; // a baseline pass can have very many hits
        foreach (var row in candidates)
        {
            SignalCoreRecord? core = null;
            string? refusal = null;
            SignalWriterEscalationException? refusalCause = null;
            try
            {
                core = await _writer.DeriveCoreRecordAsync(subject, row.Id, policy.Lane, ct, recordTypes).ConfigureAwait(false);
            }
            catch (SignalWriterEscalationException ex)
            {
                // Its core record, or (task 143) a no-core item's owner, cannot be derived. The job logs it at Error with this cause.
                refusal = ex.Reason;
                refusalCause = ex;
                _logger.LogDebug(
                    "Policy {PolicyCode}: {SubjectEntity} {SubjectId} cannot be planned (reason={Reason}).",
                    policy.PolicyCode, subject, row.Id, ex.Reason);
            }

            var facts = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var field in whenFields)
            {
                facts[field] = NormalizeValue(row.Attributes.TryGetValue(field, out var v) ? v : null);
            }

            if (derived is not null)
            {
                // §0.3: the sentence states the value the rule read, which is the computed one (never the stored copy).
                facts[derived.Field] = computed[row.Id];
            }

            foreach (var (field, value) in pinnedFacts)
            {
                facts.TryAdd(field, value);
            }

            hits.Add(new SignalHit(
                SubjectEntity: subject,
                SubjectId: row.Id,
                DisplayName: catalog.DisplayField is null ? null : TextOf(row, catalog.DisplayField),
                RecordNumber: catalog.NumberField is null ? null : TextOf(row, catalog.NumberField),
                Core: core,
                CoreRefusalReason: refusal,
                DueDate: dueColumn is null ? null : row.GetAttributeValue<DateTime?>(dueColumn)?.Date,
                FactValues: facts,
                Evidence: witnesses.TryGetValue(row.Id, out var lines) ? lines : Array.Empty<SignalEvidenceRef>(),
                CoreRefusalCause: refusalCause)
            {
                Witnesses = witnessRows is not null && witnessRows.TryGetValue(row.Id, out var every) ? every : Array.Empty<SignalWitness>(),
            });
        }

        return new SignalEvaluation(true, subject, anchor, compiled.QuietWindowDays, hits, missing) { DerivedThresholdField = derived?.Field };
    }

    // ── Base-derived Threshold (task 025b, D-122) ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Removes the Threshold's own condition (the FIRST root-filter condition on its column with its operator and operand; the
    /// compiler adds it before any 'when' condition) so the query returns the rule's scope, not the subjects whose STORED value
    /// passes. An emptied root filter is dropped. Throws when the condition is not there: evaluating on a stored value would
    /// silently reintroduce the staleness this exists to remove.
    /// </summary>
    internal static void RemoveThresholdCondition(XElement entity, ThresholdComparison comparison)
    {
        var rootFilter = entity.Elements("filter").FirstOrDefault();
        var condition = rootFilter?.Elements("condition").FirstOrDefault(c =>
            c.Attribute("entityname") is null
            && (string?)c.Attribute("attribute") == comparison.Field
            && (string?)c.Attribute("operator") == comparison.FetchOperator
            && (string?)c.Attribute("value") == comparison.Operand)
            ?? throw new InvalidOperationException(
                $"The compiled predicate has no '{comparison.FetchOperator}' condition on '{comparison.Field}' to take out, so it cannot " +
                "be judged from the base rows. Refusing to evaluate on the stored value.");
        condition.Remove();
        if (!rootFilter!.HasElements)
        {
            rootFilter.Remove();
        }
    }

    /// <summary>The Threshold operator (<c>ge/gt/le/lt</c>) applied to a computed value.</summary>
    internal static bool ThresholdHolds(decimal actual, string fetchOperator, decimal declared) => fetchOperator switch
    {
        "ge" => actual >= declared,
        "gt" => actual > declared,
        "le" => actual <= declared,
        "lt" => actual < declared,
        _ => throw new InvalidOperationException($"'{fetchOperator}' is not a Threshold operator."),
    };

    // ── Date Only bounds (D-25) ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>One relative bound on a Date Only <c>when</c> field: the FetchXML operator and the day offset from today.
    /// <c>in</c> carries several offsets.</summary>
    internal sealed record DateOnlyBound(string Field, string Operator, IReadOnlyList<int> Days);

    internal static List<DateOnlyBound> ReadDateOnlyBounds(JsonElement when, IReadOnlySet<string> dateOnlyFields)
    {
        var bounds = new List<DateOnlyBound>();
        if (when.ValueKind != JsonValueKind.Object || dateOnlyFields.Count == 0)
        {
            return bounds;
        }

        foreach (var field in when.EnumerateObject().Where(p => dateOnlyFields.Contains(p.Name)))
        {
            var value = field.Value;
            switch (value.ValueKind)
            {
                case JsonValueKind.String when PredicateCompiler.TryParseRelativeDays(value.GetString(), out var days):
                    bounds.Add(new DateOnlyBound(field.Name, "eq", new[] { days }));
                    break;
                case JsonValueKind.Array:
                    var offsets = new List<int>();
                    foreach (var element in value.EnumerateArray())
                    {
                        if (element.ValueKind == JsonValueKind.String && PredicateCompiler.TryParseRelativeDays(element.GetString(), out var d))
                        {
                            offsets.Add(d);
                        }
                    }

                    // A list mixing relative and literal dates keeps its compiled condition as is (it is exact for the
                    // literal values); only an all-relative list is widened and re-judged.
                    if (offsets.Count > 0 && offsets.Count == value.GetArrayLength())
                    {
                        bounds.Add(new DateOnlyBound(field.Name, "in", offsets));
                    }

                    break;
                case JsonValueKind.Object:
                    foreach (var op in value.EnumerateObject())
                    {
                        if (op.Value.ValueKind == JsonValueKind.String && PredicateCompiler.TryParseRelativeDays(op.Value.GetString(), out var od))
                        {
                            var mapped = op.Name switch
                            {
                                ">=" => "ge",
                                ">" => "gt",
                                "<=" => "le",
                                "<" => "lt",
                                "<>" => "ne",
                                "=" => "eq",
                                _ => null,
                            };
                            if (mapped is not null)
                            {
                                bounds.Add(new DateOnlyBound(field.Name, mapped, new[] { od }));
                            }
                        }
                    }

                    break;
            }
        }

        return bounds;
    }

    /// <summary>
    /// Replaces each relative Date Only condition in the subject's root filter with a condition widened by
    /// <see cref="DateOnlyWideningDays"/> (an <c>ne</c> bound is dropped: every row is re-judged), so the query returns a
    /// superset that the per-item judgement narrows. Conditions on the same field with a literal date are left as compiled.
    /// </summary>
    internal static void WidenDateOnlyBounds(XElement entity, IReadOnlyList<DateOnlyBound> bounds, DateTimeOffset anchor)
    {
        if (bounds.Count == 0)
        {
            return;
        }

        var rootFilter = entity.Elements("filter").FirstOrDefault()
            ?? throw new InvalidOperationException("The compiled predicate has Date Only bounds but no root filter.");
        var widen = TimeSpan.FromDays(DateOnlyWideningDays);

        foreach (var bound in bounds)
        {
            var instants = bound.Days.Select(d => PredicateCompiler.FormatInstantForFetch(anchor.AddDays(d))).ToList();
            var condition = rootFilter.Elements("condition").FirstOrDefault(c =>
                c.Attribute("entityname") is null
                && (string?)c.Attribute("attribute") == bound.Field
                && (string?)c.Attribute("operator") == bound.Operator
                && (bound.Operator == "in"
                    ? c.Elements("value").Select(v => v.Value).SequenceEqual(instants)
                    : (string?)c.Attribute("value") == instants[0]))
                ?? throw new InvalidOperationException(
                    $"The compiled predicate has no '{bound.Operator}' condition on Date Only field '{bound.Field}' at the expected " +
                    "anchor, so it cannot be widened for the per-item judgement (D-25). Refusing to evaluate on an exact-instant bound.");
            condition.Remove();

            var lowest = anchor.AddDays(bound.Days.Min()) - widen;
            var highest = anchor.AddDays(bound.Days.Max()) + widen;
            if (bound.Operator is "eq" or "in" or "ge" or "gt")
            {
                rootFilter.Add(Condition(bound.Field, "ge", PredicateCompiler.FormatInstantForFetch(lowest)));
            }

            if (bound.Operator is "eq" or "in" or "le" or "lt")
            {
                rootFilter.Add(Condition(bound.Field, "le", PredicateCompiler.FormatInstantForFetch(highest)));
            }
        }
    }

    /// <summary>True when every Date Only bound holds for <paramref name="row"/> against ITS today (D-25).</summary>
    private static async Task<bool> HoldsForRecipientAsync(
        Entity row, IReadOnlyList<DateOnlyBound> bounds, string? assigneeColumn, DataverseRecipientDays days, CancellationToken ct)
    {
        var verdicts = days.PossibleTodays.Select(today => Holds(row, bounds, today)).Distinct().ToList();
        if (verdicts.Count == 1)
        {
            return verdicts[0];
        }

        var assignee = assigneeColumn is null ? null : row.GetAttributeValue<EntityReference>(assigneeColumn)?.Id;
        // D-129: no owner fallback. The assignee contact's linked user gives the zone (DataverseRecipientDays); no assignee, or an
        // assignee who is not a user, is the UTC date.
        var recipient = await days.ForAsync(assignee, owner: null, ct).ConfigureAwait(false);
        return Holds(row, bounds, recipient.Today);
    }

    internal static bool Holds(Entity row, IReadOnlyList<DateOnlyBound> bounds, DateOnly today)
    {
        foreach (var bound in bounds)
        {
            var raw = row.GetAttributeValue<DateTime?>(bound.Field);
            if (raw is not { } value)
            {
                // Dataverse 'ne' matches a null column; every other operator does not.
                if (bound.Operator != "ne") return false;
                continue;
            }

            var date = DateOnly.FromDateTime(value);
            var holds = bound.Operator switch
            {
                "eq" => date == today.AddDays(bound.Days[0]),
                "ne" => date != today.AddDays(bound.Days[0]),
                "lt" => date < today.AddDays(bound.Days[0]),
                "le" => date <= today.AddDays(bound.Days[0]),
                "gt" => date > today.AddDays(bound.Days[0]),
                "ge" => date >= today.AddDays(bound.Days[0]),
                "in" => bound.Days.Any(d => date == today.AddDays(d)),
                _ => false,
            };
            if (!holds) return false;
        }

        return true;
    }

    // ── Clauses, facts and witnesses (§0.3, D-23) ───────────────────────────────────────────────────────────────────

    private sealed record Clause(int Index, string Related, string Path, bool IsExists, JsonElement Filter);

    private static List<Clause> ReadClauses(JsonElement root)
    {
        var clauses = new List<Clause>();
        if (!root.TryGetProperty("all", out var all) || all.ValueKind != JsonValueKind.Array)
        {
            return clauses;
        }

        var index = 0;
        foreach (var clause in all.EnumerateArray())
        {
            var isExists = clause.TryGetProperty("exists", out var existsEl);
            var related = isExists ? existsEl.GetString()! : clause.GetProperty("notExists").GetString()!;
            clauses.Add(new Clause(index, related, clause.GetProperty("path").GetString()!, isExists, clause.GetProperty("filter").Clone()));
            index++;
        }

        return clauses;
    }

    /// <summary>The literal each POSITIVE clause pins a field to: a scalar, <c>{"=": v}</c> or a one-element list. A
    /// relative-date pin is the instant the predicate tested. Never a <c>notExists</c> field.</summary>
    private static List<(string Field, object? Value)> ReadPinnedFacts(IEnumerable<Clause> clauses, DateTimeOffset anchor)
    {
        var facts = new List<(string, object?)>();
        foreach (var clause in clauses.Where(c => c.IsExists))
        {
            foreach (var field in clause.Filter.EnumerateObject())
            {
                JsonElement? pinned = field.Value.ValueKind switch
                {
                    JsonValueKind.Array when field.Value.GetArrayLength() == 1 => field.Value[0],
                    JsonValueKind.Object when field.Value.EnumerateObject().Count() == 1
                        && field.Value.EnumerateObject().First().Name == "=" => field.Value.EnumerateObject().First().Value,
                    JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => field.Value,
                    _ => null,
                };
                if (pinned is { } p)
                {
                    facts.Add((field.Name, JsonLiteral(p, anchor)));
                }
            }
        }

        return facts;
    }

    private static object? JsonLiteral(JsonElement value, DateTimeOffset anchor) => value.ValueKind switch
    {
        JsonValueKind.String when PredicateCompiler.TryParseRelativeDays(value.GetString(), out var days) => anchor.AddDays(days),
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    /// <summary>The first field of a clause filter compared with a relative date: the witness's "as of" date.</summary>
    private static string? DateFieldOf(Clause clause)
    {
        foreach (var field in clause.Filter.EnumerateObject())
        {
            var value = field.Value;
            if (value.ValueKind == JsonValueKind.String && PredicateCompiler.TryParseRelativeDays(value.GetString(), out _))
            {
                return field.Name;
            }

            if (value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any(op =>
                    op.Value.ValueKind == JsonValueKind.String && PredicateCompiler.TryParseRelativeDays(op.Value.GetString(), out _)))
            {
                return field.Name;
            }
        }

        return null;
    }

    /// <summary>
    /// One witness per <c>exists</c> clause per hit: the clause's own compiled filter (copied from the compiled link-entity,
    /// so the witness satisfies exactly what was tested) plus the join to the hit, latest date first.
    /// </summary>
    /// <param name="everyRow">Not null: filled with every witness row of each hit.</param>
    private async Task<Dictionary<Guid, IReadOnlyList<SignalEvidenceRef>>> ReadWitnessesAsync(
        XElement compiledEntity, IReadOnlyList<Clause> clauses, IReadOnlyList<Guid> subjectIds, DateTimeOffset anchor,
        Dictionary<Guid, List<SignalWitness>>? everyRow, CancellationToken ct)
    {
        var lines = new Dictionary<Guid, List<SignalEvidenceRef>>();
        if (subjectIds.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<SignalEvidenceRef>>();
        }

        foreach (var clause in clauses.Where(c => c.IsExists))
        {
            var alias = "c" + clause.Index.ToString(CultureInfo.InvariantCulture);
            var link = compiledEntity.Elements("link-entity").FirstOrDefault(l => (string?)l.Attribute("alias") == alias)
                ?? throw new InvalidOperationException($"The compiled predicate has no link-entity '{alias}' for clause all[{clause.Index}].");
            var compiledFilter = link.Element("filter");
            WitnessColumnsByEntity.TryGetValue(clause.Related, out var display);
            var dateField = DateFieldOf(clause);

            foreach (var batch in subjectIds.Chunk(PredicateCompiler.MaxInListLength))
            {
                var witnessEntity = new XElement("entity", new XAttribute("name", clause.Related),
                    new XElement("attribute", new XAttribute("name", clause.Related + "id")),
                    new XElement("attribute", new XAttribute("name", clause.Path)));
                foreach (var column in new[] { display.Text, display.Source, dateField }.OfType<string>().Distinct(StringComparer.Ordinal))
                {
                    witnessEntity.Add(new XElement("attribute", new XAttribute("name", column)));
                }

                if (dateField is not null)
                {
                    witnessEntity.Add(new XElement("order", new XAttribute("attribute", dateField), new XAttribute("descending", "true")));
                }

                witnessEntity.Add(new XElement("order", new XAttribute("attribute", clause.Related + "id")));
                var filter = new XElement("filter", new XAttribute("type", "and"),
                    new XElement("condition", new XAttribute("attribute", clause.Path), new XAttribute("operator", "in"),
                        batch.Select(id => new XElement("value", id.ToString("D", CultureInfo.InvariantCulture)))));
                if (compiledFilter is not null)
                {
                    filter.Add(new XElement(compiledFilter));
                }

                witnessEntity.Add(filter);
                var rows = await RetrieveAllAsync(new XDocument(new XElement("fetch", witnessEntity)), ct).ConfigureAwait(false);

                foreach (var row in rows)
                {
                    var subjectId = row.GetAttributeValue<EntityReference>(clause.Path)?.Id ?? Guid.Empty;
                    if (subjectId == Guid.Empty)
                    {
                        continue;
                    }

                    if (!lines.TryGetValue(subjectId, out var list))
                    {
                        list = new List<SignalEvidenceRef>();
                        lines[subjectId] = list;
                    }

                    var clauseId = $"all[{clause.Index.ToString(CultureInfo.InvariantCulture)}]";
                    var asOf = dateField is null ? null : row.GetAttributeValue<DateTime?>(dateField);
                    if (everyRow is not null)
                    {
                        if (!everyRow.TryGetValue(subjectId, out var rowsOfHit))
                        {
                            everyRow[subjectId] = rowsOfHit = new List<SignalWitness>();
                        }

                        rowsOfHit.Add(new SignalWitness(clause.Related, row.Id, clauseId, asOf));
                    }

                    if (list.Any(l => l.Clause == clauseId))
                    {
                        continue; // ordered latest first: the first row is the witness
                    }

                    list.Add(new SignalEvidenceRef(
                        Kind: clause.Related.StartsWith("sprk_", StringComparison.Ordinal) ? clause.Related[5..] : clause.Related,
                        Ref: $"{clause.Related}:{row.Id.ToString("D", CultureInfo.InvariantCulture)}",
                        Tier: "Fact")
                    {
                        Text = display.Text is null ? null : TextOf(row, display.Text),
                        Source = display.Source is null ? null : TextOf(row, display.Source),
                        AsOf = asOf is { } t
                            ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                            : null,
                        Clause = clauseId,
                    });
                }
            }
        }

        return lines.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<SignalEvidenceRef>)kv.Value);
    }

    // ── Reads ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record CatalogFields(string? DisplayField, string? NumberField);

    /// <summary>D-36: the subject table's display-name and number fields come from its <c>sprk_recordtype_ref</c> catalog row.
    /// A table with no catalog row (communication, verified live 2026-10-10) has neither.</summary>
    private async Task<CatalogFields> ReadCatalogFieldsAsync(string subjectEntity, CancellationToken ct)
    {
        var query = new QueryExpression("sprk_recordtype_ref")
        {
            ColumnSet = new ColumnSet("sprk_recorddisplaynamefield", "sprk_regardingrecordnumberfield"),
            TopCount = 2,
        };
        query.Criteria.AddCondition("sprk_recordlogicalname", ConditionOperator.Equal, subjectEntity);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (rows.Entities.Count != 1)
        {
            return new CatalogFields(null, null);
        }

        static string? Field(Entity row, string column) =>
            row.GetAttributeValue<string>(column)?.Trim() is { Length: > 0 } f && IsLogicalName(f) ? f : null;
        return new CatalogFields(Field(rows.Entities[0], "sprk_recorddisplaynamefield"), Field(rows.Entities[0], "sprk_regardingrecordnumberfield"));
    }

    private static bool IsLogicalName(string value) =>
        value.Length > 0 && char.IsAsciiLetterLower(value[0]) && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    /// <summary>The most characters of the Dataverse fault message carried as an unevaluable policy's reason.</summary>
    internal const int MaxUnevaluableReasonLength = 300;

    /// <summary>
    /// ISS-064: runs one of the rule's own reads (the subject query, the witness queries). When it faults because the rule's subject or
    /// related table, or a column the rule names, is not in this environment's schema, throws <see cref="SignalPolicyUnevaluableException"/>;
    /// every other fault (including one naming a column the RULE does not own, such as a catalog display column or the due-date column)
    /// propagates unchanged and fails the run.
    /// </summary>
    private static async Task<T> GuardRuleReadAsync<T>(Func<Task<T>> read, CompiledPredicate compiled)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            && TryClassifyMissingSchema(ex, compiled.SubjectEntity, compiled.ReadColumns, out var reason))
        {
            throw new SignalPolicyUnevaluableException(reason, ex);
        }
    }

    /// <summary>
    /// ISS-064: whether <paramref name="ex"/> (or an exception it wraps) says a table or column the RULE names is not in this environment:
    /// the subject table, a related (exists / notExists) table or any <paramref name="readColumns"/> entry, by
    /// <see cref="DataverseSchemaFaults"/>. A timeout, a privilege refusal, a throttle or any fault about a table or column outside the
    /// rule's read set is NOT one. <paramref name="reason"/> is the matching fault's message, capped.
    /// </summary>
    internal static bool TryClassifyMissingSchema(
        Exception ex, string subjectEntity, IEnumerable<(string Entity, string Column)>? readColumns, out string reason)
    {
        var columns = (readColumns ?? Array.Empty<(string, string)>()).ToList();
        var tables = columns.Select(c => c.Entity).Append(subjectEntity).Distinct(StringComparer.Ordinal).ToList();
        if (tables.Any(t => DataverseSchemaFaults.IsMissingTableFault(ex, t))
            || columns.Select(c => c.Column).Distinct(StringComparer.Ordinal).Any(c => DataverseSchemaFaults.IsMissingColumnFault(ex, c)))
        {
            var message = ex.Message ?? string.Empty;
            for (var e = ex.InnerException; e is not null && message.Length == 0; e = e.InnerException) message = e.Message;
            reason = message.Length <= MaxUnevaluableReasonLength ? message : message[..MaxUnevaluableReasonLength] + "...";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    /// <summary>Pages a FetchXML query to the end (paging cookie). More than <see cref="MaxPages"/> pages throws.</summary>
    private async Task<List<Entity>> RetrieveAllAsync(XDocument fetch, CancellationToken ct)
    {
        var rows = new List<Entity>();
        string? cookie = null;
        for (var page = 1; ; page++)
        {
            if (page > MaxPages)
            {
                throw new InvalidOperationException(
                    $"The evaluation read more than {MaxPages} pages of {PageSize} rows. Stopping rather than narrowing the pass " +
                    "(task 031 escalation: a full re-evaluation is too expensive at this volume).");
            }

            var root = fetch.Root!;
            root.SetAttributeValue("count", PageSize.ToString(CultureInfo.InvariantCulture));
            root.SetAttributeValue("page", page.ToString(CultureInfo.InvariantCulture));
            root.SetAttributeValue("paging-cookie", cookie);
            var result = await _entities.RetrieveMultipleAsync(new FetchExpression(fetch.ToString(SaveOptions.DisableFormatting)), ct)
                .ConfigureAwait(false);
            rows.AddRange(result.Entities);
            if (!result.MoreRecords)
            {
                return rows;
            }

            cookie = result.PagingCookie;
        }
    }

    private static XElement Condition(string attribute, string op, string value) =>
        new("condition", new XAttribute("attribute", attribute), new XAttribute("operator", op), new XAttribute("value", value));

    private static string? TextOf(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) ? NormalizeValue(value)?.ToString() : null;

    /// <summary>An SDK attribute value as the plain fact the predicate compared (option value, lookup id, money amount).</summary>
    internal static object? NormalizeValue(object? value) => value switch
    {
        null => null,
        AliasedValue aliased => NormalizeValue(aliased.Value),
        OptionSetValue option => option.Value,
        OptionSetValueCollection options => options.Select(o => o.Value).ToArray(),
        EntityReference reference => reference.Id,
        Money money => money.Value,
        DateTime dateTime => DateTime.SpecifyKind(dateTime, DateTimeKind.Utc),
        _ => value,
    };
}

/// <summary>
/// ISS-064: a policy's own read faulted because its subject or related table, or a column its rule names, is not in this environment's
/// Dataverse schema, so it cannot be evaluated HERE. Thrown only by <see cref="SignalEvaluator"/>'s guarded rule reads; the job reports the
/// policy as unevaluable instead of failing the run.
/// </summary>
internal sealed class SignalPolicyUnevaluableException : Exception
{
    public SignalPolicyUnevaluableException(string reason, Exception inner) : base(reason, inner)
    {
        Reason = reason;
    }

    /// <summary>The Dataverse fault's message, capped; names a table or column, never record data.</summary>
    public string Reason { get; }
}
