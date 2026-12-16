using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The manual run of <see cref="EmailDocumentFilingAlignmentJob"/> (spaarkeai-word-add-in-r1 task 158 part 2C2; uac-r2 M8, M9; owner
/// rulings 2026-12-06): <c>POST /api/admin/jobs/email-document-filing-alignment/runs</c> walks EMAIL communications in id order
/// after <c>afterId</c>, at most <see cref="ManualMaxPerRunKey"/> per run, and for each runs the parent-only child stamp
/// (<see cref="EmailDocumentFilingMirror.StampArchiveChildrenAsync"/>) and then the fill-empty backfill
/// (<see cref="EmailDocumentFilingMirror.BackfillAsync"/>), in report or apply mode.
/// </summary>
/// <remarks>
/// <para><b>Component justification</b> (CLAUDE.md §11). <i>Existing</i> — this job's scheduled tick (the marker retry) and
/// <c>POST /api/admin/jobs/record-repair-pass/runs</c> (the repair pass's typed manual run). <i>Extension</i> — the generic
/// <c>/{jobId}/trigger</c> takes no parameters and must not (every other job would receive admin-chosen values it never
/// validated), so a mode and a resume point need a typed route like the repair pass's; the backfill is the mirror's own entry, so
/// the job is where its caller already lives and no second job or file surface is made. <i>Cost of doing nothing</i> — the
/// documents of communications filed before E-1 stay filed to nothing, and nobody can see what a backfill would do (the external
/// plane, the restamp, the owner and the container) before it is run.</para>
/// <para><b>Report mode writes nothing.</b> Neither this class nor the mirror entries it calls write a document, a marker or an
/// index job when <c>apply</c> is false; the run only adds Dataverse READS (the enrichment) to the mirror's. Every id in the result
/// is an id: no name, address or file name.</para>
/// <para><b>Result</b> (<see cref="JobRunResult.ResultJson"/>): <c>mode</c>, <c>afterId</c>, <c>resumeAfter</c> (the last
/// communication covered), <c>passComplete</c> (the listing ended before the cap), the C-level <c>skips</c>, the <c>stamp</c> and
/// <c>backfill</c> totals, the <c>enrichment</c> totals with the definitions they use, the <c>pending</c> totals of the skipped
/// communications' retry markers (task 158 round 5e item 2: the pending documents, and pendingOnSecure, a proxy; round 6 item 3: pendingOnRestricted, a proxy), and <c>communications</c> with each
/// document's decision and findings. The caller loops <c>afterId</c> = <c>resumeAfter</c> until <c>passComplete</c>.</para>
/// <para><b>The write switch</b> (<see cref="WritesEnabledKey"/> not <c>true</c>, #3876) also refuses an apply: the route answers 409, and the
/// job fails an apply run that reaches it, so a stopped system is stopped for every writer of this job.</para>
/// </remarks>
public sealed partial class EmailDocumentFilingAlignmentJob
{
    /// <summary>Communications one manual run covers (<c>EmailDocumentFilingAlignment__ManualMaxPerRun</c>).</summary>
    public const string ManualMaxPerRunKey = "EmailDocumentFilingAlignment:ManualMaxPerRun";

    internal const int DefaultManualMaxPerRun = 200;

    /// <summary>The most communications one manual run covers, whatever is configured (each pass reads up to 500 documents).</summary>
    internal const int ManualMaxPerRunCeiling = 1000;

    private const string CommunicationTypeColumn = "sprk_communicationtype";

    /// <summary>Task 158 round 5e (item 2, uac-r2 option b, condition 2): the label of the pending-on-secure sub-count, as the report
    /// and the script show it.</summary>
    internal const string PendingOnSecureLabel = "pendingOnSecure (proxy: may over-count; a person may be needed)";

    /// <summary>Task 158 round 6 (item 3, uac-r2): the label of the pending-on-Restricted sub-count, as the report and the script
    /// show it.</summary>
    internal const string PendingOnRestrictedLabel = "pendingOnRestricted (proxy: may over-count; a person may be needed)";

    /// <summary>The definitions the run's enrichment counts use, written into every result so a report is self-explanatory.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Definitions = new Dictionary<string, string>
    {
        ["externalPath"] = "A document counts as having an external path when ANY record its write sets has one: a matter, project "
            + "or work assignment with at least one ACTIVE sprk_externalrecordaccess grant, or a service request whose requester "
            + "(sprk_requestedby) holds at least one active external grant. Contacts store no is-external flag (the flag is on the "
            + "system user), so holding an active grant is what makes a contact external here.",
        ["restricted"] = "The code holds NO Restricted veto: the mirror and the document write path write a document whatever its "
            + "target's Access Permission is. restrictedTarget only counts documents whose written records hold sprk_accesspermission "
            + "= Restricted (100000002), as information.",
        ["container"] = "crossSecureContainer counts documents whose new filing resolves (RecordContainerResolver, Dataverse reads "
            + "only) to a SECURE container other than the drive the file sits in now (sprk_graphdriveid). willRelocate counts every "
            + "document whose target container differs from that drive, secure or not (it includes crossSecureContainer); the file "
            + "is moved later by DocumentContainerRelocator, not by the backfill. containerUndecided: the container could not be "
            + "decided. noFile: the document records no drive.",
        ["pendingOnSecure"] = PendingOnSecureLabel + ". Of the pending documents a skipped communication's retry marker lists "
            + "(parsed from the marker), those owned in the Secure Record business unit (owningbusinessunit, by the one shared "
            + "Secure Record unit rule). The */2 retry has no person, and the core refuses to move a document off a secure record "
            + "without one, so these may need a person; some may not (the move may keep them under a secure record). "
            + "pendingOnSecureUnknown: the owner could not be read, or the Secure Record unit could not be decided. An overflow or "
            + "unreadable marker lists no documents: counted in overflowMarkers / unreadableMarkers. createEntries: the marker's "
            + "\"unfiled at create\" entries (documents created unfiled that the retry files), counted apart and never in "
            + "pendingOnSecure. Reads only.",
        ["pendingOnRestricted"] = PendingOnRestrictedLabel + ". Of the pending documents a skipped communication's retry marker "
            + "lists, those filed now to at least one effectively Restricted record: its own sprk_accesspermission ranks as "
            + "Restricted, or it is Restricted through what it is filed under (the rule the BFF enforces). The */2 retry has no "
            + "person, and a move with no person off such a record waits for a person, as a secure exit does; some may not need "
            + "one (the move may keep them on that record). pendingOnRestrictedUnknown: the document's filing, or whether one of "
            + "its records is Restricted, could not be read. Reads only.",
    };

    /// <summary>
    /// The manual run this context carries, or <see langword="null"/> for the scheduled tick. Only a
    /// <see cref="JobRunTrigger.ManualAdmin"/> run whose parameters hold a <see cref="EmailDocumentFilingManualRun"/> instance (built
    /// by the admin route through its validation) under <see cref="EmailDocumentFilingManualRun.ParameterKey"/> is manual.
    /// </summary>
    internal static EmailDocumentFilingManualRun? ManualRunOf(JobRunContext context) =>
        context.Trigger == JobRunTrigger.ManualAdmin
        && context.Parameters is { } parameters
        && parameters.TryGetValue(EmailDocumentFilingManualRun.ParameterKey, out var value)
        && value is EmailDocumentFilingManualRun run
            ? run
            : null;

    private async Task<JobRunResult> ExecuteManualAsync(EmailDocumentFilingManualRun run, JobRunContext context, CancellationToken cancellationToken)
    {
        var started = _timeProvider.GetTimestamp();
        var writesAllowed = WritesEnabled(_configuration, _logger);
        var apply = run.Mode == EmailDocumentFilingRunMode.Apply;
        var configuredCap = PositiveInt(_configuration[ManualMaxPerRunKey], DefaultManualMaxPerRun);
        var cap = Math.Min(configuredCap, ManualMaxPerRunCeiling);
        var report = new ManualReport();
        var problems = new List<string>();
        var status = StatusOk;

        if (apply && !writesAllowed)
        {
            status = StatusError;
            problems.Add($"An apply run was refused: {WritesEnabledKey} is not true (writes are off). Nothing was read or written.");
            _logger.LogWarning("{Prefix} A manual apply run was refused: writes are off. runId={RunId} correlationId={CorrelationId}",
                LogPrefix, context.RunId, context.CorrelationId);
        }
        else
        {
            try
            {
                await RunManualAsync(run, apply, cap, report, problems, context, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                status = StatusCancelled;
                problems.Add("Cancelled before the run finished.");
            }
            catch (Exception ex)
            {
                status = StatusError;
                problems.Add(ex.Message);
                _logger.LogError(ex, "{Prefix} Manual run failed. correlationId={CorrelationId}", LogPrefix, context.CorrelationId);
            }
        }

        if (status == StatusOk)
        {
            if (report.EnumerationFailed)
                status = StatusError;
            else if (report.Failed.Count > 0 || report.ListingTooLarge > 0 || report.StampListingTooLarge > 0)
                status = StatusPartial;
        }

        var duration = _timeProvider.GetElapsedTime(started);
        var mode = apply ? "apply" : "report";
        _logger.Log(
            status != StatusOk ? LogLevel.Warning : LogLevel.Information,
            "{Prefix} manual heartbeat status={Status} mode={Mode} examined={Examined} failed={Failed} passComplete={PassComplete} "
            + "filled={Filled} wouldFill={WouldFill} reshaped={Reshaped} wouldReshape={WouldReshape} stamped={Stamped} wouldStamp={WouldStamp} "
            + "durationMs={DurationMs} runId={RunId} correlationId={CorrelationId}",
            LogPrefix, status, mode, report.Examined, report.Failed.Count, report.PassComplete,
            report.Backfill.Filled, report.Backfill.WouldFill, report.Backfill.Reshaped, report.Backfill.WouldReshape,
            report.Stamp.Stamped, report.Stamp.WouldStamp, (long)duration.TotalMilliseconds, context.RunId, context.CorrelationId);

        return new JobRunResult(
            Success: status == StatusOk,
            ErrorMessage: problems.Count > 0 ? string.Join(" ", problems) : null,
            ProcessedItems: report.Examined,
            Duration: duration,
            ResultJson: JsonSerializer.Serialize(
                new
                {
                    status,
                    mode,
                    manual = true,
                    writesEnabled = writesAllowed,
                    afterId = run.AfterId,
                    resumeAfter = report.EndAt,
                    passComplete = report.PassComplete,
                    enumerationFailed = report.EnumerationFailed,
                    cap = new { configured = configuredCap, effective = cap, clamped = configuredCap > cap },
                    examined = report.Examined,
                    failed = report.Failed.Count,
                    failedCommunications = report.Failed,
                    skips = new
                    {
                        suggested = report.Suggested,
                        pendingReview = report.PendingReview,
                        unresolved = report.Unresolved,
                        ambiguous = report.Ambiguous,
                        noStatus = report.NoStatus,
                        otherStatus = report.OtherStatus,
                        notEmail = report.NotEmail,
                        submission = report.Submission,
                        marker = report.Marker,
                        listingTooLarge = report.ListingTooLarge,
                    },
                    stamp = new
                    {
                        stamped = report.Stamp.Stamped,
                        wouldStamp = report.Stamp.WouldStamp,
                        conflict = report.Stamp.Conflict,
                        failed = report.Stamp.Failed,
                        skippedSubmission = report.StampSkippedSubmission,
                        listingTooLarge = report.StampListingTooLarge,
                    },
                    backfill = new
                    {
                        filled = report.Backfill.Filled,
                        wouldFill = report.Backfill.WouldFill,
                        reshaped = report.Backfill.Reshaped,
                        wouldReshape = report.Backfill.WouldReshape,
                        leftEqual = report.Backfill.LeftEqual,
                        leftFiled = report.Backfill.LeftFiled,
                        linkedOnly = report.Backfill.LinkedOnly,
                        heldSecureExit = report.Backfill.HeldSecureExit,
                        conflict = report.Backfill.Conflict,
                        failed = report.Backfill.Failed,
                        indexRefreshesPending = report.IndexRefreshesPending,
                    },
                    enrichment = new
                    {
                        external = report.External,
                        externalUnknown = report.ExternalUnknown,
                        restrictedTarget = report.RestrictedTarget,
                        restrictedUnknown = report.RestrictedUnknown,
                        crossSecureContainer = report.CrossSecureContainer,
                        willRelocate = report.WillRelocate,
                        containerUndecided = report.ContainerUndecided,
                        noFile = report.NoFile,
                        definitions = Definitions,
                    },
                    pending = new
                    {
                        documents = report.PendingDocuments,
                        createEntries = report.CreateEntries,
                        pendingOnSecure = report.PendingOnSecure,
                        pendingOnSecureUnknown = report.PendingOnSecureUnknown,
                        pendingOnSecureLabel = PendingOnSecureLabel,
                        pendingOnRestricted = report.PendingOnRestricted,
                        pendingOnRestrictedUnknown = report.PendingOnRestrictedUnknown,
                        pendingOnRestrictedLabel = PendingOnRestrictedLabel,
                        overflowMarkers = report.OverflowMarkers,
                        unreadableMarkers = report.UnreadableMarkers,
                    },
                    communications = report.Communications,
                },
                ResultJsonOptions));
    }

    private async Task RunManualAsync(
        EmailDocumentFilingManualRun run, bool apply, int cap, ManualReport report, List<string> problems, JobRunContext context,
        CancellationToken ct)
    {
        // The run's own scope holds the enrichment (one read per record and contact for the whole run); each communication gets a
        // scope of its own for the Scoped mirror, as the tick's retry does.
        using var runScope = _scopeFactory.CreateScope();
        IReadOnlyList<Entity> listed;
        EmailDocumentBackfillEnrichment enrichment;
        try
        {
            var entityService = runScope.ServiceProvider.GetRequiredService<IGenericEntityService>();
            enrichment = runScope.ServiceProvider.GetRequiredService<EmailDocumentBackfillEnrichment>();
            listed = (await entityService.RetrieveMultipleAsync(BuildEmailQuery(run.AfterId, cap), ct).ConfigureAwait(false)).Entities;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            report.EnumerationFailed = true;
            problems.Add($"The email communications could not be read ({ex.Message}).");
            _logger.LogError(ex, "{Prefix} The email communications could not be read; the manual run is FAILED. correlationId={CorrelationId}",
                LogPrefix, context.CorrelationId);
            return;
        }

        foreach (var communication in listed)
        {
            ct.ThrowIfCancellationRequested();
            report.Examined++;
            report.EndAt = communication.Id;
            ArchiveChildStampResult? stamp = null;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var mirror = scope.ServiceProvider.GetRequiredService<EmailDocumentFilingMirror>();
                stamp = await mirror.StampArchiveChildrenAsync(communication.Id, apply, ct).ConfigureAwait(false);
                var backfill = await mirror.BackfillAsync(communication.Id, apply, ct).ConfigureAwait(false);
                var enriched = await enrichment.EnrichAsync(backfill, ct).ConfigureAwait(false);
                var pendingOnSecure = await enrichment.PendingOnSecureAsync(backfill.MarkerPending, ct).ConfigureAwait(false);
                var pendingOnRestricted = await enrichment.PendingOnRestrictedAsync(backfill.MarkerPending, ct).ConfigureAwait(false);
                report.Add(communication.Id, stamp, backfill, enriched, pendingOnSecure, pendingOnRestricted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Counted and named; the next run (or this one's resume) looks again. Nothing is half-reported for C.
                report.Failed.Add(communication.Id);

                // The stamp may already have written: never lose what was done for C.
                if (stamp is not null)
                {
                    report.Add(communication.Id, stamp, new EmailDocumentBackfillResult { CommunicationId = communication.Id, Applied = apply },
                        new Dictionary<Guid, EmailDocumentEnrichment>(), default, default);
                }

                _logger.LogWarning(ex, "{Prefix} Manual run: communication {CommunicationId} faulted and is counted as failed. correlationId={CorrelationId}",
                    LogPrefix, communication.Id, context.CorrelationId);
            }
        }

        report.PassComplete = listed.Count < cap;
    }

    /// <summary>The next <paramref name="take"/> communications whose documents follow them (an Email or, #3880, a Message:
    /// <see cref="EmailDocumentClassifier.HasFollowers"/>) after <paramref name="after"/>, in id order.</summary>
    internal static QueryExpression BuildEmailQuery(Guid? after, int take)
    {
        var query = new QueryExpression(CommunicationTable)
        {
            ColumnSet = new ColumnSet(CommunicationTypeColumn),
            TopCount = take,
        };
        query.Criteria.AddCondition(
            CommunicationTypeColumn, ConditionOperator.In, (int)CommunicationType.Email, (int)CommunicationType.Message);
        if (after is { } cursor)
            query.Criteria.AddCondition(CommunicationPk, ConditionOperator.GreaterThan, cursor);

        query.AddOrder(CommunicationPk, OrderType.Ascending);
        return query;
    }

    private static string Camel(Enum value)
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// <summary>One manual run's tallies and per-communication detail (ids and flags only).</summary>
    private sealed class ManualReport
    {
        public Guid? EndAt { get; set; }

        public bool PassComplete { get; set; }

        public bool EnumerationFailed { get; set; }

        public int Examined { get; set; }

        public List<Guid> Failed { get; } = [];

        public int Suggested { get; private set; }

        // Task 158 ruling 1: every unconfirmed status is counted on its own.
        public int PendingReview { get; private set; }

        public int Unresolved { get; private set; }

        public int Ambiguous { get; private set; }

        public int NoStatus { get; private set; }

        public int OtherStatus { get; private set; }

        public int NotEmail { get; private set; }

        public int Submission { get; private set; }

        public int Marker { get; private set; }

        public int ListingTooLarge { get; private set; }

        // Task 158 round 5e (item 2): the pending documents the skipped communications' markers list, and the proxy sub-count.
        public int PendingDocuments { get; private set; }

        public int PendingOnSecure { get; private set; }

        public int PendingOnSecureUnknown { get; private set; }

        // Task 158 round 6 (item 3): the proxy sub-count of pending documents filed to an effectively Restricted record.
        public int PendingOnRestricted { get; private set; }

        public int PendingOnRestrictedUnknown { get; private set; }

        // Task 158 round 5f (item 1): the markers' "unfiled at create" entries, apart from the pending documents.
        public int CreateEntries { get; private set; }

        public int OverflowMarkers { get; private set; }

        public int UnreadableMarkers { get; private set; }

        public int StampSkippedSubmission { get; private set; }

        public int StampListingTooLarge { get; private set; }

        public int IndexRefreshesPending { get; private set; }

        public int External { get; private set; }

        public int ExternalUnknown { get; private set; }

        public int RestrictedTarget { get; private set; }

        public int RestrictedUnknown { get; private set; }

        public int CrossSecureContainer { get; private set; }

        public int WillRelocate { get; private set; }

        public int ContainerUndecided { get; private set; }

        public int NoFile { get; private set; }

        public List<object> Communications { get; } = [];

        /// <summary>The sums of the communications' stamp results (the counts come from each result's own documents).</summary>
        public StampTotals Stamp { get; } = new();

        public BackfillTotals Backfill { get; } = new();

        public void Add(
            Guid communicationId, ArchiveChildStampResult stamp, EmailDocumentBackfillResult backfill,
            IReadOnlyDictionary<Guid, EmailDocumentEnrichment> enriched, PendingOnSecureCount pendingOnSecure,
            PendingOnRestrictedCount pendingOnRestricted)
        {
            Stamp.Add(stamp);
            if (stamp.Skipped == BackfillSkipReason.Submission)
                StampSkippedSubmission++;
            if (stamp.ListingTooLarge)
                StampListingTooLarge++;

            switch (backfill.Skipped)
            {
                case BackfillSkipReason.Suggested:
                    Suggested++;
                    break;
                case BackfillSkipReason.PendingReview:
                    PendingReview++;
                    break;
                case BackfillSkipReason.Unresolved:
                    Unresolved++;
                    break;
                case BackfillSkipReason.Ambiguous:
                    Ambiguous++;
                    break;
                case BackfillSkipReason.NoStatus:
                    NoStatus++;
                    break;
                case BackfillSkipReason.OtherStatus:
                    OtherStatus++;
                    break;
                case BackfillSkipReason.NotEmail:
                    NotEmail++;
                    break;
                case BackfillSkipReason.Submission:
                    Submission++;
                    break;
                case BackfillSkipReason.Marker:
                    Marker++;
                    break;
            }

            CreateEntries += backfill.MarkerCreateEntries;
            switch (backfill.MarkerPendingState)
            {
                case BackfillMarkerPending.Listed:
                    PendingDocuments += backfill.MarkerPending.Count;
                    PendingOnSecure += pendingOnSecure.OnSecure;
                    PendingOnSecureUnknown += pendingOnSecure.Unknown;
                    PendingOnRestricted += pendingOnRestricted.OnRestricted;
                    PendingOnRestrictedUnknown += pendingOnRestricted.Unknown;
                    break;
                case BackfillMarkerPending.Overflow:
                    OverflowMarkers++;
                    break;
                case BackfillMarkerPending.Unreadable:
                    UnreadableMarkers++;
                    break;
            }

            if (backfill.ListingTooLarge)
                ListingTooLarge++;

            Backfill.Add(backfill);
            IndexRefreshesPending += backfill.IndexRefreshesPending;
            foreach (var enrichment in enriched.Values)
            {
                if (enrichment.External == true)
                    External++;
                else if (enrichment.External is null)
                    ExternalUnknown++;

                if (enrichment.RestrictedTarget == true)
                    RestrictedTarget++;
                else if (enrichment.RestrictedTarget is null)
                    RestrictedUnknown++;

                switch (enrichment.Container)
                {
                    case DocumentContainerFinding.RelocatesToSecure:
                        CrossSecureContainer++;
                        WillRelocate++;
                        break;
                    case DocumentContainerFinding.Relocates:
                        WillRelocate++;
                        break;
                    case DocumentContainerFinding.Undecided:
                        ContainerUndecided++;
                        break;
                    case DocumentContainerFinding.NoFile:
                        NoFile++;
                        break;
                }
            }

            // A communication with nothing to say (no skip, no document, no stamp) is not listed: its id is in no list.
            if (stamp.Documents.Count == 0 && backfill.Documents.Count == 0 && stamp.Skipped == BackfillSkipReason.None
                && backfill.Skipped == BackfillSkipReason.None && !backfill.ListingTooLarge && !stamp.ListingTooLarge)
            {
                return;
            }

            Communications.Add(new
            {
                id = communicationId,
                skipped = backfill.Skipped == BackfillSkipReason.None ? null : Camel(backfill.Skipped),
                stampSkipped = stamp.Skipped == BackfillSkipReason.None ? null : Camel(stamp.Skipped),
                listingTooLarge = backfill.ListingTooLarge || stamp.ListingTooLarge ? true : (bool?)null,
                markerPending = backfill.MarkerPendingState == BackfillMarkerPending.None ? null : Camel(backfill.MarkerPendingState),
                pending = backfill.MarkerPendingState == BackfillMarkerPending.Listed ? backfill.MarkerPending.Count : (int?)null,
                pendingOnSecure = backfill.MarkerPendingState == BackfillMarkerPending.Listed ? pendingOnSecure.OnSecure : (int?)null,
                pendingOnSecureUnknown = backfill.MarkerPendingState == BackfillMarkerPending.Listed ? pendingOnSecure.Unknown : (int?)null,
                pendingOnRestricted = backfill.MarkerPendingState == BackfillMarkerPending.Listed ? pendingOnRestricted.OnRestricted : (int?)null,
                pendingOnRestrictedUnknown = backfill.MarkerPendingState == BackfillMarkerPending.Listed ? pendingOnRestricted.Unknown : (int?)null,
                createEntries = backfill.MarkerPendingState == BackfillMarkerPending.None ? (int?)null : backfill.MarkerCreateEntries,
                targets = backfill.Targets.Select(t => new { column = t.Column, table = t.Table, record = t.RecordId }).ToArray(),
                stamp = stamp.Documents.Select(d => new { id = d.DocumentId, outcome = Camel(d.Outcome) }).ToArray(),
                documents = backfill.Documents.Select(d => DocumentJson(d, enriched.GetValueOrDefault(d.DocumentId))).ToArray(),
            });
        }

        private static object DocumentJson(EmailDocumentBackfillFact d, EmailDocumentEnrichment? e)
        {
            if (d.ColumnsChanged.Count == 0 && e is null)
                return new { id = d.DocumentId, @class = Camel(d.Class), outcome = Camel(d.Outcome) };

            return new
            {
                id = d.DocumentId,
                @class = Camel(d.Class),
                outcome = Camel(d.Outcome),
                eml = d.IsEml,
                table = d.TargetTable,
                record = d.TargetRecordId,
                column = d.TargetColumn,
                columns = d.ColumnsChanged,
                setsRelatedServiceRequest = d.SetsRelatedServiceRequest,
                owner = Camel(d.OwnerChange),
                externalColumns = e?.ExternalColumns,
                external = e?.External,
                restrictedTarget = e?.RestrictedTarget,
                container = e is null ? null : Camel(e.Container),
            };
        }
    }

    private sealed class StampTotals
    {
        public int Stamped { get; private set; }

        public int WouldStamp { get; private set; }

        public int Conflict { get; private set; }

        public int Failed { get; private set; }

        public void Add(ArchiveChildStampResult result)
        {
            Stamped += result.Stamped;
            WouldStamp += result.WouldStamp;
            Conflict += result.Conflict;
            Failed += result.Failed;
        }
    }

    private sealed class BackfillTotals
    {
        public int Filled { get; private set; }

        public int WouldFill { get; private set; }

        public int Reshaped { get; private set; }

        public int WouldReshape { get; private set; }

        public int LeftEqual { get; private set; }

        public int LeftFiled { get; private set; }

        public int LinkedOnly { get; private set; }

        public int HeldSecureExit { get; private set; }

        public int Conflict { get; private set; }

        public int Failed { get; private set; }

        public void Add(EmailDocumentBackfillResult result)
        {
            Filled += result.Filled;
            WouldFill += result.WouldFill;
            Reshaped += result.Reshaped;
            WouldReshape += result.WouldReshape;
            LeftEqual += result.LeftEqual;
            LeftFiled += result.LeftFiled;
            LinkedOnly += result.LinkedOnly;
            HeldSecureExit += result.HeldSecureExit;
            Conflict += result.Conflict;
            Failed += result.Failed;
        }
    }
}
