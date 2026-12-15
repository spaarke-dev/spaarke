using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b slice b3a (owner 2026-12-11 decision 3; uac-r2 037b background-job conditions and b3a rulings): the family
/// wizard run's completion job, an ADR-004 <see cref="IJobHandler"/>. The commit submits it (<c>IpFamilyWizardService.RunCompletionJobSeam</c>)
/// when it leaves a run Completing; the message carries the run key only. The job writes the run's priority links, marks each member's links
/// complete, and moves the run to Completed, or to Failed with a reason code after its final delivery.
/// </summary>
/// <remarks>
/// <para><b>What it trusts.</b> Nothing from the message but the run id (<see cref="TryReadRunId"/>: a payload with any other property is
/// poisoned). It re-reads the run row through the run writer, as the application (the BFF managed identity; no person), and refuses, coded and
/// with nothing written, a row whose run key is not the message's or whose inputs are not the inputs its hash names, and a run that is not
/// Completing (ruling 1b; a Completed run is done and answered Success), and a row that records no systemuser requester
/// (<see cref="IpWizardLinkWriter.NoRequesterCode"/>: every link records the row's requester, never a fallback). Every link id comes from the
/// row (<see cref="IpWizardLinkWriter"/>).</para>
/// <para><b>The run's members (DEF-26 item 1).</b> The rights of the run's family under the run key (<c>sprk_filingbatchid</c> = run id), read
/// as the application, are matched to the row's recorded members by member key, with the commit's checks: the same parent, office and filing
/// type the row's canonical inputs record (version 2). A right that fails them is not adopted (coded). A right the row's list does not hold
/// (a refused completion's creates) is adopted and listed; a right the list holds that is no longer under the run key is a coded drop. A run
/// recorded before version 2 adopts no unlisted right (coded), since its inputs carry no office or parent to check.</para>
/// <para><b>Idempotent per run key.</b> The atomic claim per link is its derived id (a create never overwrites; the writer judges a taken id by
/// the 407b D3 rule); the completion marker is the row's Completed status, written conditional on the row version read. A redelivery,
/// or two deliveries at once, write each link once and the run once: the loser of the row-version race fails retryably and its next delivery
/// finds the run Completed. The completer is the run writer's to stamp at Completed (the pending completer of b2c); this job names none.</para>
/// <para><b>Failure.</b> A fault (a read, an owner, a create) fails the delivery retryably (ADR-004: redelivered 1/2/4/8 minutes, five
/// deliveries). On the final delivery (<see cref="JobContract.IsFinalDelivery"/>) the run is written Failed with <see cref="LinksFailedReason"/>,
/// so it is never left silently Completing; the starter's re-drive (a commit of the same run) sets it Completing and submits the job again.</para>
/// <para><b>Out of scope here.</b> The Decision Record (b3b), the creating Actions and the rules engine trigger (b4), and the stalled-run sweep
/// (DEF-26 item 2).</para>
/// <para><b>Dependencies are resolved when a job runs.</b> <c>ServiceBusJobProcessor</c> builds every registered handler for every message;
/// the constructor takes only the service provider and the logger, as <c>EvaluateActionJobHandler</c> does.</para>
/// <para><b>Placement (ADR-052).</b> A queue consumer on the BFF's main queue: a few Dataverse reads and at most a few hundred small creates per
/// run, no workload of its own, and the writers it uses (the run writer, the ownership resolver) live in the BFF.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: no handler completes a wizard run; <c>EvaluateActionJobHandler</c>
/// evaluates an Action. (2) Extension: the owner's decision 3 puts links in a background job on a server-recorded run, a job type of its own.
/// (3) Cost of doing nothing: a Completing run stays links-pending forever; its links are never written and the rules engine never
/// evaluates its members.</para>
/// </remarks>
internal sealed class IpWizardRunCompletionJobHandler : IJobHandler
{
    /// <summary>The job type.</summary>
    internal const string JobTypeName = "ip.wizard.run-completion";

    /// <summary>The payload's one property.</summary>
    internal const string RunIdProperty = "runId";

    internal const string PayloadInvalidCode = "ip_wizard_job.payload_invalid";
    internal const string RunNotFoundCode = "ip_wizard_job.run_not_found";
    internal const string RunNotBindableCode = "ip_wizard_job.run_not_bindable";
    internal const string RunNotCompletingCode = "ip_wizard_job.run_not_completing";
    internal const string InputsUnreadableCode = "ip_wizard_job.inputs_unreadable";
    internal const string RunMovedCode = "ip_wizard_job.run_moved";
    internal const string FaultCode = "ip_wizard_job.fault";

    /// <summary>A member's right under the run key fails the commit's checks (parent, office, filing type): not adopted.</summary>
    internal const string RunKeyRightMismatchCode = "ip_wizard_job.run_key_right_mismatch";

    /// <summary>A right the row lists is no longer a right of the run (family and run key): not linked.</summary>
    internal const string ListedRightMissingCode = "ip_wizard_job.listed_right_missing";

    /// <summary>A run recorded before inputs version 2: a right under the run key the row does not list is not adopted.</summary>
    internal const string UnlistedNotAdoptableCode = "ip_wizard_job.unlisted_not_adoptable";

    /// <summary>The Failed run's reason after the final delivery.</summary>
    internal const string LinksFailedReason = "ip_wizard_job.links_failed";

    /// <summary>The Completed run's reason when a member or a link was a coded drop (nothing silent).</summary>
    internal const string LinksDroppedReason = "ip_wizard_job.links_dropped";

    private const string RightTable = IpFamilyInvariant.RightTable;
    private const string RightIdColumn = "sprk_iprightid";
    private const string FilingBatchColumn = "sprk_filingbatchid";
    private const string MemberKeyColumn = "sprk_wizardmemberkey";

    private readonly IServiceProvider _services;
    private readonly ILogger<IpWizardRunCompletionJobHandler> _logger;

    public IpWizardRunCompletionJobHandler(IServiceProvider services, ILogger<IpWizardRunCompletionJobHandler> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string JobType => JobTypeName;

    /// <summary>The job for run <paramref name="runId"/>: the run key only, keyed on the run, five deliveries.</summary>
    internal static JobContract CreateJob(Guid runId, string correlationId)
    {
        if (runId == Guid.Empty)
            throw new ArgumentException("The run id is empty.", nameof(runId));
        return new JobContract
        {
            JobId = Guid.NewGuid(),
            JobType = JobTypeName,
            SubjectId = runId.ToString("D", CultureInfo.InvariantCulture),
            CorrelationId = correlationId ?? string.Empty,
            IdempotencyKey = $"{JobTypeName}:{runId:D}",
            Attempt = 1,
            MaxAttempts = JobContract.MaxDeliveryCount,
            CreatedAt = DateTimeOffset.UtcNow,
            Payload = JsonSerializer.SerializeToDocument(new Dictionary<string, string> { [RunIdProperty] = runId.ToString("D", CultureInfo.InvariantCulture) }),
        };
    }

    /// <summary>The run id of <paramref name="job"/>'s payload: an object with exactly one property, <see cref="RunIdProperty"/>, a non-empty GUID.
    /// Anything else (another property, a member list, an id of something else) is not a payload of this job.</summary>
    internal static bool TryReadRunId(JobContract job, out Guid runId)
    {
        runId = Guid.Empty;
        if (job.Payload?.RootElement is not { ValueKind: JsonValueKind.Object } root)
            return false;
        var properties = root.EnumerateObject().ToList();
        return properties is [{ Name: RunIdProperty, Value.ValueKind: JsonValueKind.String } only]
               && Guid.TryParseExact(only.Value.GetString(), "D", out runId) && runId != Guid.Empty;
    }

    /// <inheritdoc />
    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var clock = Stopwatch.StartNew();
        if (!TryReadRunId(job, out var runId))
        {
            _logger.LogError("[IP-WIZARD-JOB] job {JobId}: unreadable payload | Code: {Code}", job.JobId, PayloadInvalidCode);
            return JobOutcome.Poisoned(job.JobId, JobType, PayloadInvalidCode, job.Attempt, clock.Elapsed);
        }

        var runs = _services.GetRequiredService<IpWizardRunWriter>();
        try
        {
            return await CompleteAsync(job, runId, runs, clock, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-WIZARD-JOB] run {RunRef} (job {JobId}) faulted ({ExceptionType}) | Final: {Final}",
                IpWizardRunTokenProtector.RunReference(runId), job.JobId, ex.GetType().Name, job.IsFinalDelivery);
            if (job.IsFinalDelivery)
                await FailAsync(runId, runs, ct).ConfigureAwait(false);
            return JobOutcome.Failure(job.JobId, JobType, job.IsFinalDelivery ? LinksFailedReason : FaultCode, job.Attempt, clock.Elapsed);
        }
    }

    /// <summary>The run's completion, from its row. Refusals are coded and write nothing; faults throw for <see cref="ProcessAsync"/>.</summary>
    private async Task<JobOutcome> CompleteAsync(JobContract job, Guid runId, IpWizardRunWriter runs, Stopwatch clock, CancellationToken ct)
    {
        var run = await runs.FindAsync(runId, ct).ConfigureAwait(false);
        if (run is null)
            return Refused(RunNotFoundCode);
        if (run.RunId != runId || !string.Equals(IpWizardRunWriter.InputsHashOf(run.InputsJson), run.InputsHash, StringComparison.Ordinal))
            return Refused(RunNotBindableCode);
        if (run.Status == IpWizardRunStatus.Completed)
        {
            _logger.LogInformation("[IP-WIZARD-JOB] run {RunRef} is already Completed; nothing written", IpWizardRunTokenProtector.RunReference(runId));
            return JobOutcome.Success(job.JobId, JobType, clock.Elapsed);
        }

        if (run.Status != IpWizardRunStatus.Completing)
            return Refused(RunNotCompletingCode);
        // The links record the row's requester (owner-approved column, uac-r2 ruling): a row that names no systemuser writes nothing at all.
        if (IpWizardLinkWriter.RequesterOf(run) is null)
            return Refused(IpWizardLinkWriter.NoRequesterCode);
        var inputs = IpWizardRunInputs.Read(run.InputsJson);
        if (inputs is null || !IpWizardActionMap.TryGet(run.Action, out _) || !TryReadMembers(run.MembersJson, out var rowMembers))
            return Refused(InputsUnreadableCode);

        // The run's members: its rights under the run key, matched to the row's recorded members with the commit's checks (DEF-26 item 1).
        var runKeyRights = await RunKeyRightsAsync(run, ct).ConfigureAwait(false);
        var linked = new Dictionary<int, Guid>();
        var drops = new List<string>();
        foreach (var member in inputs.Members)
        {
            var listed = rowMembers.FirstOrDefault(m => (int?)m["index"] == member.Index)?["rightId"] is JsonValue v && Guid.TryParse((string?)v, out var l) ? l : (Guid?)null;
            if (member.MemberKey is not { } key || !runKeyRights.TryGetValue(key, out var right))
            {
                if (listed is not null)
                    drops.Add(ListedRightMissingCode);
                continue;
            }

            if (inputs.Version >= 2
                    ? right.ParentId != member.ParentRightId || right.OfficeId != member.OfficeId || right.FilingTypeId != member.FilingTypeId
                      || (listed is { } held && held != right.Id)
                    : listed != right.Id)
            {
                drops.Add(inputs.Version < 2 && listed is null ? UnlistedNotAdoptableCode : RunKeyRightMismatchCode);
                continue;
            }

            linked[member.Index] = right.Id;
        }

        var result = await _services.GetRequiredService<IpWizardLinkWriter>().WriteAsync(run, linked.Values.ToList(), ct).ConfigureAwait(false);
        var unlinked = result.Dropped.Where(d => d.Code == IpWizardLinkWriter.NotARunMemberCode).Select(d => d.MemberRightId).ToHashSet();

        // Each linked member: its right on the row (an adopted one listed as already created) and its links complete.
        foreach (var (index, rightId) in linked)
        {
            if (unlinked.Contains(rightId))
                continue;
            var entry = rowMembers.FirstOrDefault(m => (int?)m["index"] == index);
            if (entry is null)
            {
                entry = new JsonObject { ["index"] = index, ["memberKey"] = inputs.Members.First(m => m.Index == index).MemberKey };
                rowMembers.Add(entry);
            }

            if (!Guid.TryParse((string?)entry["rightId"], out var onRow) || onRow != rightId)
            {
                entry["rightId"] = rightId.ToString("D");
                entry["status"] = IpWizardCommitMemberStatus.AlreadyCreated;
                entry["code"] = null;
            }

            entry["linksPending"] = false;
        }

        var ordered = new JsonArray(rowMembers.OrderBy(m => (int?)m["index"] ?? int.MaxValue).Select(m => (JsonNode)m.DeepClone()).ToArray());
        var created = ordered.Count(m => m?["rightId"] is JsonValue r && Guid.TryParse((string?)r, out _));
        var dropped = drops.Count + result.Dropped.Count;
        var progress = new IpWizardRunProgress(
            IpWizardRunStatus.Completed, created, ordered.ToJsonString(), LinksPending: ordered.Any(m => (bool?)m?["linksPending"] == true),
            run.Attempts, dropped > 0 ? LinksDroppedReason : null);
        try
        {
            await runs.UpdateProgressAsync(run, progress, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            // A commit of the run (or another delivery) moved the row since it was read: retry; the next delivery decides from the row as it is.
            _logger.LogInformation("[IP-WIZARD-JOB] run {RunRef} moved since it was read; the delivery will be retried | Code: {Code}",
                IpWizardRunTokenProtector.RunReference(runId), RunMovedCode);
            return JobOutcome.Failure(job.JobId, JobType, RunMovedCode, job.Attempt, clock.Elapsed);
        }

        _logger.LogInformation(
            "[IP-WIZARD-JOB] run {RunRef} Completed | Members: {Linked} | Links written: {Written} | Already: {Already} | Dropped: {Dropped} | Codes: {Codes} | {ElapsedMs} ms",
            IpWizardRunTokenProtector.RunReference(runId), linked.Count - unlinked.Count, result.Written, result.AlreadyWritten, dropped,
            string.Join(",", drops.Concat(result.Dropped.Select(d => d.Code)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
            clock.ElapsedMilliseconds);
        return JobOutcome.Success(job.JobId, JobType, clock.Elapsed);

        JobOutcome Refused(string code)
        {
            _logger.LogWarning("[IP-WIZARD-JOB] run {RunRef} (job {JobId}) refused; nothing written | Code: {Code}",
                IpWizardRunTokenProtector.RunReference(runId), job.JobId, code);
            return JobOutcome.Poisoned(job.JobId, JobType, code, job.Attempt, clock.Elapsed);
        }
    }

    /// <summary>The final delivery faulted: the run, if still Completing, is written Failed with <see cref="LinksFailedReason"/>. Best effort.</summary>
    private async Task FailAsync(Guid runId, IpWizardRunWriter runs, CancellationToken ct)
    {
        try
        {
            var run = await runs.FindAsync(runId, ct).ConfigureAwait(false);
            if (run is not { Status: IpWizardRunStatus.Completing })
                return;
            await runs.UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Failed, run.CreatedCount, null, LinksPending: true,
                run.Attempts, LinksFailedReason), ct).ConfigureAwait(false);
            _logger.LogWarning("[IP-WIZARD-JOB] run {RunRef} Failed after its final delivery | Code: {Code}",
                IpWizardRunTokenProtector.RunReference(runId), LinksFailedReason);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-WIZARD-JOB] run {RunRef}: the Failed status could not be written ({ExceptionType})",
                IpWizardRunTokenProtector.RunReference(runId), ex.GetType().Name);
        }
    }

    /// <summary>The run's member list as the row holds it (a JSON array of objects); an empty list when the row holds none.</summary>
    private static bool TryReadMembers(string? membersJson, out List<JsonObject> members)
    {
        members = [];
        if (string.IsNullOrEmpty(membersJson))
            return true;
        try
        {
            if (JsonNode.Parse(membersJson) is not JsonArray array || array.Any(n => n is not JsonObject))
                return false;
            members = array.Select(n => (JsonObject)n!.DeepClone()).ToList();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A right of the run's family under the run key, with the columns the commit's member checks compare.</summary>
    private sealed record RunKeyRight(Guid Id, Guid? ParentId, Guid? OfficeId, Guid? FilingTypeId);

    /// <summary>The run's rights in its family under its run key (<c>sprk_filingbatchid</c> = run id), by member key, read as the application.</summary>
    private async Task<IReadOnlyDictionary<string, RunKeyRight>> RunKeyRightsAsync(IpWizardRunRow run, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet(RightIdColumn, IpClassification.ParentColumn, IpIdentity.OfficeColumn, IpIdentity.FilingTypeColumn, MemberKeyColumn),
            TopCount = IpWizardRunWriter.MaxMembers + 1,
        };
        query.Criteria.AddCondition(IpFamilyInvariant.FamilyColumn, ConditionOperator.Equal, run.FamilyId);
        query.Criteria.AddCondition(FilingBatchColumn, ConditionOperator.Equal, run.RunId.ToString("D"));
        var rows = (await _services.GetRequiredService<IGenericEntityService>().RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                   ?? throw new InvalidOperationException("The run's rights could not be read.");
        if (rows.Count > IpWizardRunWriter.MaxMembers)
            throw new InvalidOperationException("The run holds more rights than its members.");
        return rows
            .Where(r => !string.IsNullOrEmpty(r.GetAttributeValue<string>(MemberKeyColumn)))
            .GroupBy(r => r.GetAttributeValue<string>(MemberKeyColumn), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First() is var r
                ? new RunKeyRight(r.Id, Ref(r, IpClassification.ParentColumn), Ref(r, IpIdentity.OfficeColumn), Ref(r, IpIdentity.FilingTypeColumn))
                : null!, StringComparer.Ordinal);

        static Guid? Ref(Microsoft.Xrm.Sdk.Entity e, string column) => e.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(column)?.Id;
    }
}
