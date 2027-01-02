using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Billing;
using Sprk.Bff.Api.Tests.Domain.Signals.Billing;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Finance.Submission;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Jobs.Handlers.InvoiceSubmissionProcessingJobHandlerTests;
using ProcessorHarness = Sprk.Bff.Api.Tests.Services.Finance.Submission.InvoiceSubmissionProcessorTests.Harness;

namespace Sprk.Bff.Api.Tests.Services.Jobs.Handlers;

/// <summary>
/// ebilling-r1 task 049 part E, end to end: <see cref="InvoiceSubmissionProcessingJobHandler"/> over the REAL processor (part B harness: real
/// 072 evaluation and 073 decision), the REAL persister (part C) and the REAL after-steps (part D), all over ONE in-memory Dataverse double, so
/// what is asserted is what the pipeline actually wrote: one transaction, one invoice, the Signals, the Decision Record, the job, the
/// notification and the order of the submission's statuses. Only the leaves are doubles: Dataverse, the Signal writer's call, the queue, the cache.
/// </summary>
/// <remarks>
/// <para>Maintain-class (ADR-038): the all-or-nothing and idempotent-redelivery guarantees of FR-20 / NFR-08.</para>
/// <para><b>ResumeAsync.</b> The redelivery tests go through the REAL <see cref="IInvoiceSubmissionAfterSteps.ResumeAsync"/>: a Processing
/// submission that links its invoice is resumed from the stored state, and the handler never calls the processor or the persister
/// (<c>flow.Spy.Calls == 0</c>). A resume is observable in what it does: it re-runs the invoice totals (016) once more, then the steps. The
/// handler's own routing contract is also proved against the strict fake in <see cref="InvoiceSubmissionProcessingJobHandlerTests"/>.</para>
/// <para><b>The Dataverse double behaves like Dataverse.</b> The submission row has a row version that every write bumps (a transaction update,
/// a plain update and a conditional bulk update alike); <c>BulkUpdateIfRowVersionsMatchAsync</c> applies only when the expected version is the
/// current one and otherwise throws <see cref="System.Data.DBConcurrencyException"/>, as <c>DataverseServiceClientImpl</c> does. The version is
/// returned on a read only when <c>versionnumber</c> is requested.</para>
/// </remarks>
public sealed class InvoiceSubmissionProcessingFlowTests
{
    private static readonly Guid Matter = Guid.Parse("04900000-0000-4000-8000-0000000000a1");
    private static readonly Guid TeamId = Guid.Parse("04900000-0000-4000-8000-0000000000e7");
    private static readonly Guid RecordTypeId = Guid.Parse("04900000-0000-4000-8000-0000000000e8");
    private static readonly Guid Submitter = Guid.Parse("04900000-0000-4000-8000-0000000000c9");

    private sealed class Crash : Exception
    {
        public Crash() : base("simulated process crash") { }
    }

    /// <summary>Wraps the processor to count and, for the concurrency test, hold the first evaluation open.</summary>
    private sealed class SpyProcessor(IInvoiceSubmissionProcessor inner, Flow flow) : IInvoiceSubmissionProcessor
    {
        public int Calls { get; private set; }

        public async Task<SubmissionEvaluationOutcome> EvaluateAsync(
            Entity submission, Func<SubmissionSnapshot, CancellationToken, Task<InvoiceReadRequest>> loadDocument, bool finalDelivery,
            CancellationToken ct = default)
        {
            Calls++;
            flow.Entered.TrySetResult();
            if (flow.Gate is { } gate)
            {
                await gate.Task;
            }

            return flow.LastOutcome = await inner.EvaluateAsync(submission, loadDocument, finalDelivery, ct);
        }
    }

    private sealed class Flow
    {
        public Entity Row { get; } = SubmissionRow((int)InvoiceSubmissionStatus.Received);
        public ProcessorHarness Harness { get; }
        public bool Enabled { get; set; } = true;
        public SubmissionEvaluationOutcome? LastOutcome { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<IReadOnlyList<OrganizationRequest>> Transactions { get; } = [];
        public List<Entity> Created { get; } = [];
        public List<Guid> TotalsCalls { get; } = [];
        public List<SignalWriteRequest> SignalWrites { get; } = [];
        /// <summary>D-122: every automated close (signal, record).</summary>
        public List<(Guid Signal, Guid Record)> Closes { get; } = [];
        public Dictionary<string, Entity> Signals { get; } = new(StringComparer.Ordinal);
        public List<SubmissionDecidedNotification> Notified { get; } = [];
        /// <summary>Task 095b: every appnotification (bell) created, as the real notifier wrote it over this Dataverse double.</summary>
        public List<Entity> Bells { get; } = [];
        public List<int> StatusHistory { get; } = [];
        public Locks Locks { get; } = new();

        public Exception? TransactionFault { get; set; }

        /// <summary>#5041: what another copy of the job does after the persister's re-read, just before its commit reaches Dataverse.</summary>
        public Func<Task>? BeforeCommit { get; set; }
        public int CrashAtSignalWrite { get; set; } = -1;
        public DecisionRecordWriterTests.Harness Records { get; }
        public BillingDecisionRecorder Recorder { get; }
        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        /// <summary>
        /// Task 092: the Finance file store (real service, in-memory blob gateway and Dataverse). The intake's upload is staged and scanned clean
        /// in the constructor; the transaction's Stored File create lands in its Dataverse (one Dataverse in production), so the flip is real.
        /// </summary>
        public StoredFileRig Files { get; } = new();
        public int RecordCreates => Records.Created.Count(e => e.LogicalName == "sprk_decisionrecord");

        public Flow(ProcessorHarness? harness = null)
        {
            Harness = harness ?? new ProcessorHarness();
            Row["sprk_createdbyperson"] = new EntityReference("systemuser", Submitter);

            var upload = InvoiceSubmissionService.UploadFileSpec(SubmissionId, "invoice.pdf", InvoiceSubmissionChannel.Spa);
            var staged = Files.Service.StageAsync(upload, new MemoryStream("%PDF-1.7 flow"u8.ToArray()), CancellationToken.None).GetAwaiter().GetResult().Blob!;
            Files.Gateway.Get(staged.Container, staged.BlobPath)!.Tags = StoredFileRig.CleanTags(Files.Gateway.Now.AddMinutes(1));

            Records = DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness());
            Records.Rows[("sprk_invoice", InvoiceId)] = new Entity("sprk_invoice", InvoiceId) { ["sprk_matter"] = new EntityReference("sprk_matter", Matter) };
            Recorder = new BillingDecisionRecorder(Records.Writer, new Mock<IIdentityNormalizationService>(MockBehavior.Strict).Object, NullLogger<BillingDecisionRecorder>.Instance);

            Entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string entity, Guid id, string[] columns, CancellationToken _) => entity switch
                {
                    FinanceBaseValues.SubmissionEntity => ReadSubmission(columns),
                    // 130e-1 (C1): the plan replay re-reads each rule's policy version for its firm description; none here.
                    "sprk_policyversion" => new Entity(entity, id),
                    _ => new Entity(entity, id) { [RegardingRecordType.GetPrimaryNameField(entity)!] = "Acme v. Roe", ["sprk_matternumber"] = "M-1" },
                });
            Entities.Setup(e => e.CreateAsync(It.Is<Entity>(x => x.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
                .Returns((Entity bell, CancellationToken _) =>
                {
                    Bells.Add(bell);
                    return Task.FromResult(Guid.NewGuid());
                });
            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) => q.EntityName switch
                {
                    "sprk_signal" => SignalRows(q),
                    "sprk_policy" => new EntityCollection(),
                    // 104 (D-43): the persister asks for an earlier Returned to Firm invoice of the same firm and number; none here.
                    "sprk_invoice" => new EntityCollection(),
                    "sprk_billingevent" => new EntityCollection(Created.Where(c => c.LogicalName == "sprk_billingevent").ToList()),
                    _ => throw new InvalidOperationException($"unexpected query on {q.EntityName}"),
                });
            Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns(async (IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
                {
                    Transactions.Add(requests);
                    if (BeforeCommit is { } before)
                    {
                        await before();
                    }

                    if (TransactionFault is { } fault)
                    {
                        throw fault; // all or nothing: nothing below is applied
                    }

                    for (var index = 0; index < requests.Count; index++)
                    {
                        if (requests[index] is UpdateRequest { ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches } link
                            && link.Target.LogicalName == FinanceBaseValues.SubmissionEntity
                            && link.Target.RowVersion != Version.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        {
                            throw new DataverseTransactionException("ConcurrencyVersionMismatch", failedRequestIndex: index, outcomeUnknown: false, null);
                        }
                    }

                    foreach (var request in requests)
                    {
                        switch (request)
                        {
                            case CreateRequest create:
                                Created.Add(create.Target);
                                if (create.Target.LogicalName == StoredFileSchema.Entity)
                                {
                                    var row = new Entity(create.Target.LogicalName, create.Target.Id);
                                    foreach (var (column, value) in create.Target.Attributes)
                                    {
                                        row[column] = value;
                                    }

                                    Files.Dataverse.AddRow(row);
                                }

                                break;
                            case UpdateRequest update when update.Target.LogicalName == FinanceBaseValues.SubmissionEntity:
                                Apply(update.Target.Attributes);
                                break;
                        }
                    }
                });
            Entities.Setup(e => e.UpdateAsync(FinanceBaseValues.SubmissionEntity, SubmissionId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    Apply(fields);
                    return Task.CompletedTask;
                });
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    FinanceBaseValues.SubmissionEntity, SubmissionId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    if (version != Version.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    {
                        return Task.FromException(new System.Data.DBConcurrencyException("the submission changed since it was read"));
                    }

                    Apply(fields);
                    return Task.CompletedTask;
                });
            // Dataverse's conditional bulk update: every row must be at the expected version, else nothing is applied and the call throws
            // DBConcurrencyException (DataverseServiceClientImpl.MapConditionalBulkFailure).
            Entities.Setup(e => e.BulkUpdateIfRowVersionsMatchAsync(FinanceBaseValues.SubmissionEntity, It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates, CancellationToken _) =>
                {
                    ConditionalUpdates++;
                    if (updates.Any(u => u.id != SubmissionId || u.rowVersion != Version))
                    {
                        return Task.FromException(new System.Data.DBConcurrencyException("the submission changed since it was read"));
                    }

                    foreach (var update in updates)
                    {
                        Apply(update.fields);
                    }

                    return Task.CompletedTask;
                });
        }

        /// <summary>The submission's row version: starts at 1 and every write (any path) bumps it, as Dataverse's <c>versionnumber</c> does.</summary>
        public long Version { get; private set; } = 1;

        public int ConditionalUpdates { get; private set; }

        private Entity ReadSubmission(string[]? columns)
        {
            var copy = Copy(Row);
            copy.RowVersion = Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (columns is not null && columns.Contains("versionnumber", StringComparer.Ordinal))
            {
                copy["versionnumber"] = Version;
            }

            return copy;
        }

        public Guid? LinkedInvoice => Row.GetAttributeValue<EntityReference>("sprk_invoice")?.Id;

        public int Status => Row.GetAttributeValue<OptionSetValue>("sprk_processingstatus").Value;

        public IEnumerable<Entity> CreatedOf(string table) => Created.Where(c => c.LogicalName == table);

        public InvoiceSubmissionProcessingJobHandler BuildHandler()
        {
            var processor = new SpyProcessor(Harness.Build(), this);
            Spy = processor;
            var persister = BuildPersister();
            var after = BuildAfterSteps();

            var spe = new Mock<ISpeFileOperations>(MockBehavior.Strict);
            spe.Setup(s => s.DownloadFileAsync("drive-1", "item-1", It.IsAny<CancellationToken>())).ReturnsAsync(() => new MemoryStream([1, 2, 3]));

            return new InvoiceSubmissionProcessingJobHandler(
                Entities.Object,
                spe.Object,
                TestRecordContainerResolver.ForBusinessUnitContainers("drive-1"),
                processor,
                persister,
                after,
                BuildSink(),
                new SubmissionOutcomeNotifier(
                    Entities.Object,
                    new Sprk.Bff.Api.Services.NotificationService(Entities.Object, NullLogger<Sprk.Bff.Api.Services.NotificationService>.Instance),
                    NullLogger<SubmissionOutcomeNotifier>.Instance),
                Locks,
                Mock.Of<IOptionsMonitor<EbillingOptions>>(m => m.CurrentValue == new EbillingOptions { Enabled = Enabled }),
                Files.Service,
                CommitGate,
                new QuietLog());
        }

        /// <summary>Task 094: the REAL commit gate over this flow's Dataverse and file store (an upload has no source, so no isolation walk).</summary>
        public SubmissionCommitGate CommitGate => _gate ??= new SubmissionCommitGate(
            Entities.Object,
            Files.Service,
            Sprk.Bff.Api.Tests.Services.Finance.Submission.InvoiceSubmissionServiceTests.IsolationOver(
                Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.Standard),
            Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.SynchronizerOver(
                Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.Standard, new Sprk.Bff.Api.Tests.AccessControl.FakeRecordShareTable()),
            new InvoiceLifecycleService(new Mock<IFieldMappingDataverseService>().Object, NullLogger<InvoiceLifecycleService>.Instance),
            NullLogger<SubmissionCommitGate>.Instance);

        private SubmissionCommitGate? _gate;

        public SpyProcessor? Spy { get; private set; }

        private IEbillingNotificationSink? _sink;

        private IEbillingNotificationSink BuildSink()
        {
            if (_sink is not null)
            {
                return _sink;
            }

            var sink = new Mock<IEbillingNotificationSink>(MockBehavior.Strict);
            sink.Setup(s => s.SubmissionDecidedAsync(It.IsAny<SubmissionDecidedNotification>(), It.IsAny<CancellationToken>()))
                .Returns((SubmissionDecidedNotification n, CancellationToken _) =>
                {
                    Notified.Add(n);
                    return Task.CompletedTask;
                });
            return _sink = sink.Object;
        }

        private InvoiceSubmissionPersister BuildPersister()
        {
            var recordTypes = new Mock<ICommunicationDataverseService>();
            recordTypes.Setup(r => r.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("sprk_recordtype_ref", RecordTypeId) { [RegardingRecordType.RecordNumberFieldColumn] = "sprk_matternumber" });
            var ownership = new Mock<IRecordOwnershipResolver>(MockBehavior.Strict);
            ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(RecordOwnerResolution.Owned(TeamId));
            var totals = BuildTotals();
            return new InvoiceSubmissionPersister(
                Entities.Object,
                recordTypes.Object,
                ownership.Object,
                new InvoiceLifecycleService(new Mock<IFieldMappingDataverseService>().Object, NullLogger<InvoiceLifecycleService>.Instance),
                totals.Object,
                Sprk.Bff.Api.Tests.Services.Finance.Submission.InvoiceSubmissionServiceTests.IsolationOver(
                    Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.Standard),
                Files.Service,
                CommitGate,
                NullLogger<InvoiceSubmissionPersister>.Instance);
        }

        // One totals double for the persister and the after-steps (the after-steps re-run the totals on resume, 13a A).
        private Mock<IInvoiceTotalsService> BuildTotals()
        {
            var totals = new Mock<IInvoiceTotalsService>(MockBehavior.Strict);
            totals.Setup(t => t.RecalculateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, CancellationToken _) =>
                {
                    TotalsCalls.Add(id);
                    return Task.FromResult(new InvoiceTotalsCalculation(0m, 0m, 0m, 0m, 0m, new Dictionary<Guid, decimal>(), null));
                });
            return totals;
        }

        private InvoiceSubmissionAfterSteps BuildAfterSteps() => new(
            Entities.Object,
            Locks,
            BuildTotals().Object,
            BuildSink(),
            NullLogger<InvoiceSubmissionAfterSteps>.Instance,
            WriteSignalAsync,
            (_, _, _, _) => Task.FromResult(SignalCloseOutcome.Closed),
            CloseActedAsync,
            (decision, ct) =>
            {
                // F4-1: the record's policy versions exist (the evaluation named them).
                foreach (var version in (LastOutcome?.Evaluation?.Findings ?? []).Select(f => f.PolicyVersionId).Distinct())
                {
                    Records.Rows[("sprk_policyversion", version)] = new Entity("sprk_policyversion", version);
                }

                // D-122: the writer reads the resolved Signals through its own reader (the Signal table as it is now).
                foreach (var signal in Signals.Values)
                {
                    Records.Rows[("sprk_signal", signal.Id)] = Copy(signal);
                }

                return Recorder.RecordAsync(decision, ct);
            },
            Recorder.Preflight,
            commitGate: CommitGate.RunAsync);

        /// <summary>D-122: SignalWriter.CloseActedByDecisionAsync's rule over the in-memory table (open -> Acted + the record).</summary>
        private Task<SignalAutomatedCloseOutcome> CloseActedAsync(Guid id, Guid recordId, DateTime setReadAt, string policyCode, CancellationToken _)
        {
            Closes.Add((id, recordId));
            var row = Signals.Values.Single(s => s.Id == id);
            var status = row.GetAttributeValue<OptionSetValue>("sprk_signalstatus").Value;
            if (status == SignalWriter.SignalStatusResolved && row.GetAttributeValue<EntityReference>("sprk_decisionrecord")?.Id == recordId)
            {
                return Task.FromResult(SignalAutomatedCloseOutcome.AlreadyClosedByThisRecord);
            }

            if (status is not (SignalWriter.SignalStatusOpen or SignalWriter.SignalStatusAcknowledged))
            {
                return Task.FromResult(SignalAutomatedCloseOutcome.LeftAsIs);
            }

            row["sprk_signalstatus"] = new OptionSetValue(SignalWriter.SignalStatusResolved);
            row["sprk_decisionrecord"] = new EntityReference("sprk_decisionrecord", recordId);
            return Task.FromResult(SignalAutomatedCloseOutcome.Closed);
        }

        private Task<SignalWriteResult> WriteSignalAsync(SignalWriteRequest request, CancellationToken _)
        {
            if (SignalWrites.Count == CrashAtSignalWrite)
            {
                CrashAtSignalWrite = -1;
                throw new Crash();
            }

            SignalWrites.Add(request);
            var key = SignalWriter.BuildDedupeKey(request.PolicyCode, request.SubjectEntityLogicalName, request.SubjectId.ToString("D"), request.Episode);
            var evidence = JsonSerializer.Serialize(request.EvidenceRefs ?? [], new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            if (Signals.TryGetValue(key, out var existing))
            {
                existing["sprk_evidencerefs"] = evidence;
                existing.RowVersion = (long.Parse(existing.RowVersion!) + 1).ToString();
                return Task.FromResult(new SignalWriteResult(existing.Id, false, Guid.Empty, Guid.Empty));
            }

            var row = new Entity("sprk_signal", Guid.NewGuid())
            {
                ["sprk_dedupekey"] = key,
                ["sprk_signalstatus"] = new OptionSetValue(SignalWriter.SignalStatusOpen),
                ["sprk_evidencerefs"] = evidence,
                // Filed as the writer files a Signal: the pair id and the subject lookup that repeats it.
                ["sprk_regardingrecordid"] = request.SubjectId.ToString("D"),
                [SignalWriter.RegardingLookupByEntity[request.SubjectEntityLogicalName]] = new EntityReference(request.SubjectEntityLogicalName, request.SubjectId),
                RowVersion = "1",
            };
            Signals[key] = row;
            return Task.FromResult(new SignalWriteResult(row.Id, true, Guid.Empty, Guid.Empty));
        }

        private EntityCollection SignalRows(QueryExpression q)
        {
            if (!q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_dedupekey"))
            {
                // D-122: the open-set read by subject lookup (the invoice OR its lines).
                return new EntityCollection(Signals.Values.Where(s => q.Criteria.Conditions.Any(c =>
                    s.GetAttributeValue<EntityReference>(c.AttributeName)?.Id is { } id && c.Values.Contains(id))).Select(Copy).ToList());
            }

            var prefix = (string)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_dedupekey" && c.Operator == ConditionOperator.BeginsWith).Values[0];
            return new EntityCollection(Signals.Where(s => s.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(s => Copy(s.Value)).ToList());
        }

        private void Apply(IEnumerable<KeyValuePair<string, object>> attributes)
        {
            foreach (var (column, value) in attributes)
            {
                if (column == "sprk_processingstatus")
                {
                    StatusHistory.Add(((OptionSetValue)value).Value);
                }

                Row[column] = value;
            }

            Version++;
        }

        private static Entity Copy(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (k, v) in source.Attributes)
            {
                copy[k] = v;
            }

            return copy;
        }
    }

    private sealed class QuietLog : Microsoft.Extensions.Logging.ILogger<InvoiceSubmissionProcessingJobHandler>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => false;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
        }
    }

    private static Entity Target(OrganizationRequest request) => request switch
    {
        CreateRequest c => c.Target,
        UpdateRequest u => u.Target,
        _ => throw new InvalidOperationException(request.GetType().Name),
    };

    private static ProcessorHarness Aged(int consequence)
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject() with { Consequence = consequence }] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        return harness;
    }

    /// <summary>One old line and a Reject rule: SPA is AutoRejected, Internal is Blocked. The channel is read from the row the handler re-reads.</summary>
    private static Flow AgedLineRejecting(InvoiceSubmissionChannel channel = InvoiceSubmissionChannel.Spa)
    {
        var flow = new Flow(Aged((int)BillingConsequence.Reject));
        flow.Row["sprk_channel"] = new OptionSetValue((int)channel);
        return flow;
    }

    // ── Accepted ──

    [Fact(DisplayName = "049 E criterion 1 / 092: Accepted - exactly one invoice In Review, its lines, one approval, its Servable Stored File (no document), totals, Signals, Accepted with sprk_invoice, no indexing (092 gap), notify once")]
    public async Task Accepted_WritesEverythingOnce()
    {
        // A flag-only rule that fires: the invoice is Accepted WITH a finding, and the finding becomes a Signal.
        var flow = new Flow(Aged((int)BillingConsequence.Flag));

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.LastOutcome!.Kind.Should().Be(SubmissionEvaluationKind.Accepted);
        flow.Transactions.Should().ContainSingle("FR-20: one transaction");
        flow.CreatedOf("sprk_invoice").Should().ContainSingle().Which.Should().Match<Entity>(i =>
            i.Id == InvoiceId && i.GetAttributeValue<OptionSetValue>("statuscode").Value == InvoiceStatusCodes.InReview);
        flow.CreatedOf("sprk_billingevent").Should().HaveCount(1);
        flow.CreatedOf("sprk_invoiceapproval").Should().ContainSingle();
        // Task 092: an upload links no document; its PDF is ONE Stored File under the invoice, created in the transaction and Servable after it.
        flow.Transactions[0].Select(Target).Should().NotContain(t => t.LogicalName == "sprk_document");
        var file = flow.Transactions[0].Select(Target).Should().ContainSingle(t => t.LogicalName == StoredFileSchema.Entity).Subject;
        file.GetAttributeValue<EntityReference>(StoredFileSchema.InvoiceTable).Id.Should().Be(InvoiceId);
        flow.Files.Dataverse.Rows[file.Id].GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value
            .Should().Be((int)StoredFileStatus.Servable, "flipped right after the commit, before the after-steps");
        flow.TotalsCalls.Should().Equal(InvoiceId);
        flow.SignalWrites.Should().NotBeEmpty("the finding is a Signal");
        flow.LinkedInvoice.Should().Be(InvoiceId);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Accepted);
        flow.ConditionalUpdates.Should().Be(1, "the terminal status is one conditional write on the row version (13a B)");
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().BeNull();
        flow.Notified.Should().ContainSingle().Which.Outcome.Should().Be(SubmissionDecisionOutcome.Accepted);
        flow.RecordCreates.Should().Be(0, "an Accepted submission has no Decision Record");
        flow.StatusHistory.Should().Equal([(int)InvoiceSubmissionStatus.Processing, (int)InvoiceSubmissionStatus.Accepted], "Received -> Processing -> one terminal, in order");
    }

    [Fact(DisplayName = "049 E (I-5, reused from part B 'AiObservationAlone_NeverRejects'): no AI output alone rejects - a failing AiObservation with reliable reads is Accepted end to end")]
    public async Task NoAiOutputAloneRejects_EndToEnd()
    {
        var harness = new ProcessorHarness
        {
            Rules = [BillingEvaluationKit.Version("BILL-AI", RuleType.AiObservation) with { Consequence = (int)BillingConsequence.Reject }],
            StoredRejectBypassesTheGate = true,
        };
        harness.Coding.Observations = [new InvoiceLineObservation { Type = InvoiceLineObservationType.BlockBilling, Confidence = 0.99m, QuotedText = "x" }];
        var flow = new Flow(harness);

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Accepted);
        flow.CreatedOf("sprk_invoice").Single().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        flow.RecordCreates.Should().Be(0);
    }

    [Theory(DisplayName = "160 D1 (FR-24), end to end: a published Reject rule whose raw type is unknown never rejects - the SPA submission is Accepted, the invoice In Review with its approval, its line flagged rules.not_checked, no Signal for it, no Decision Record")]
    [InlineData("Bogus")]
    [InlineData("100000099")]
    public async Task AnUnknownRuleTypeWithReject_NeverRejects_TheLineIsFlaggedNotChecked_EndToEnd(string rawType)
    {
        // Must-not-fire control: RejectedSpa_InvoiceCreatedRejected_NoApproval runs this same row with its real type and is AutoRejected.
        var unknown = InvoiceSubmissionProcessorTests.InvoiceAgeReject() with { Consequence = (int)BillingConsequence.Reject, RuleType = rawType };
        var harness = new ProcessorHarness { Rules = [unknown] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var flow = new Flow(harness);

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.LastOutcome!.Kind.Should().NotBe(SubmissionEvaluationKind.AutoRejected).And.NotBe(SubmissionEvaluationKind.Blocked);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Accepted);
        flow.CreatedOf("sprk_invoice").Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        flow.CreatedOf("sprk_invoiceapproval").Should().ContainSingle();
        flow.CreatedOf("sprk_billingevent").Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value
            .Should().Be(InvoiceSubmissionPersister.LineStatusFlagged, "a rule that could not be checked flags the line for review");
        var notChecked = JsonNode.Parse(flow.Row.GetAttributeValue<string>("sprk_findingsjson"))![InvoiceSubmissionPersister.LineFindingsMember]!
            .AsArray().OfType<JsonObject>().Where(e => e["code"]!.GetValue<string>() == InvoiceSubmissionPersister.LineFindingRulesNotChecked).ToList();
        notChecked.Should().ContainSingle().Which["message"]!.GetValue<string>().Should().NotContain(rawType).And.NotContain(unknown.PolicyCode,
            "the firm-facing message names no internal code");
        flow.LastOutcome.Evaluation!.Refusals.Should().ContainSingle().Which.PolicyVersionId.Should().Be(unknown.PolicyVersionId);
        flow.SignalWrites.Should().BeEmpty("the only rule was refused, so no Signal is raised");
        flow.RecordCreates.Should().Be(0, "nothing was rejected");
    }

    // ── Rejected (D-101) ──

    [Fact(DisplayName = "049 E criterion 2 (D-101): a Rejected SPA invoice is created Rejected; no approval; the submission is Rejected with the reason code and the findings JSON; one Decision Record")]
    public async Task RejectedSpa_InvoiceCreatedRejected_NoApproval()
    {
        var flow = AgedLineRejecting();

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.LastOutcome!.Kind.Should().Be(SubmissionEvaluationKind.AutoRejected);
        flow.CreatedOf("sprk_invoice").Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.Rejected);
        flow.CreatedOf("sprk_invoiceapproval").Should().BeEmpty("a rejected invoice has no approval");
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Rejected);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(flow.LastOutcome.ReasonCode).And.NotBeNullOrEmpty();
        using (var findings = JsonDocument.Parse(flow.Row.GetAttributeValue<string>("sprk_findingsjson")))
        {
            findings.RootElement.GetProperty("findings").GetArrayLength().Should().BeGreaterThan(0);
        }

        flow.RecordCreates.Should().Be(1, "the automatic rejection's Decision Record, filed under the invoice");
        flow.Notified.Should().ContainSingle().Which.Should().Match<SubmissionDecidedNotification>(n =>
            n.Outcome == SubmissionDecisionOutcome.Rejected && n.InvoiceId == InvoiceId && n.ReasonCode == flow.LastOutcome.ReasonCode);
        flow.SignalWrites.Should().NotBeEmpty();
        flow.StatusHistory.Should().Equal([(int)InvoiceSubmissionStatus.Processing, (int)InvoiceSubmissionStatus.Rejected]);

        // D-122 (13c): the record resolves every open Signal on the invoice and its lines; each is closed as Acted by that one record, and
        // the set is stored in the findings JSON.
        flow.Signals.Should().NotBeEmpty();
        flow.Closes.Select(c => c.Signal).Should().BeEquivalentTo(flow.Signals.Values.Select(s => s.Id));
        flow.Closes.Select(c => c.Record).Distinct().Should().ContainSingle();
        flow.Signals.Values.Should().OnlyContain(s => s.GetAttributeValue<OptionSetValue>("sprk_signalstatus").Value == SignalWriter.SignalStatusResolved
            && s.GetAttributeValue<EntityReference>("sprk_decisionrecord").Id == flow.Closes[0].Record);
        using (var findings = JsonDocument.Parse(flow.Row.GetAttributeValue<string>("sprk_findingsjson")))
        {
            findings.RootElement.GetProperty("resolvedSignalSet").GetProperty("signals").EnumerateArray()
                .Select(e => Guid.Parse(e.GetProperty("id").GetString()!)).Should().BeEquivalentTo(flow.Signals.Values.Select(s => s.Id));
        }
    }

    [Fact(DisplayName = "049 E (D-101): a blocked internal submission is created In Review with its approval and ends Rejected + ebilling.submission.blocked; no Decision Record")]
    public async Task BlockedInternal_InvoiceInReview_SubmissionRejectedBlocked()
    {
        var flow = AgedLineRejecting(InvoiceSubmissionChannel.Internal);

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.LastOutcome!.Kind.Should().Be(SubmissionEvaluationKind.Blocked);
        flow.CreatedOf("sprk_invoice").Single().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        flow.CreatedOf("sprk_invoiceapproval").Should().ContainSingle();
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Rejected);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(SubmissionReasonCodes.Blocked);
        flow.RecordCreates.Should().Be(0);
        flow.SignalWrites.Should().NotBeEmpty();
        flow.Closes.Should().BeEmpty("D-122 applies to the automatic rejection only; a blocked invoice's Signals stay open for review");
        flow.Signals.Values.Should().OnlyContain(s => s.GetAttributeValue<OptionSetValue>("sprk_signalstatus").Value == SignalWriter.SignalStatusOpen);
    }

    // ── reason-code mapping ──

    [Theory(DisplayName = "049 E criterion (reason codes): a document-level read failure is Rejected with that code, and creates no invoice")]
    [InlineData("invoice.read.unreadable")]
    [InlineData("invoice.read.page_limit")]
    [InlineData("invoice.read.no_invoice")]
    public async Task DocumentLevelReadFailure_IsRejected_NoInvoice(string code)
    {
        var flow = new Flow(new ProcessorHarness { ReadFailure = new InvoiceAiException(code, InvoiceAiException.ReadCapability, "read failed") });

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Rejected);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(code);
        flow.Transactions.Should().BeEmpty();
        flow.Created.Should().BeEmpty();
        flow.LinkedInvoice.Should().BeNull();
        flow.Notified.Should().ContainSingle().Which.InvoiceId.Should().BeNull();
        flow.StatusHistory.Should().Equal([(int)InvoiceSubmissionStatus.Processing, (int)InvoiceSubmissionStatus.Rejected]);
    }

    [Fact(DisplayName = "049 E criterion (reason codes): invoice.read.service_failed retries, then the submission is Failed with that code; no invoice")]
    public async Task ServiceFailed_RetriesThenFailed_NoInvoice()
    {
        var flow = new Flow(new ProcessorHarness { ReadFailure = new InvoiceAiException(InvoiceAiException.ReadServiceFailed, InvoiceAiException.ReadCapability, "down") });

        var first = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);
        var second = await flow.BuildHandler().ProcessAsync(Job(attempt: 2), CancellationToken.None);
        var final = await flow.BuildHandler().ProcessAsync(FinalJob(), CancellationToken.None);

        first.Status.Should().Be(JobStatus.Failed);
        second.Status.Should().Be(JobStatus.Failed);
        final.Status.Should().Be(JobStatus.Poisoned);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Failed);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be("invoice.read.service_failed");
        flow.Created.Should().BeEmpty();
        flow.StatusHistory.Should().Equal([(int)InvoiceSubmissionStatus.Processing, (int)InvoiceSubmissionStatus.Failed]);
    }

    private static ProcessorHarness GappedHarness(InvoiceSubmissionChannel channel = InvoiceSubmissionChannel.Spa)
    {
        var kit = new ProcedureKit().Procedure("Ended", to: new DateOnly(2026, 3, 10));
        kit.Rule("Ended", "ENDED-INCREMENT", RuleType.TimeIncrement);
        return new ProcessorHarness { Procedures = kit.Build(), Channel = channel };
    }

    [Fact(DisplayName = "082c-2 C11, end to end (SPA): a Procedure gap is persisted Accepted + procedure_gap, the invoice In Review, its lines rules.not_checked with the gap cause; the system policy missing still holds")]
    public async Task AProcedureGap_Spa_IsAcceptedAndHeld_EndToEnd()
    {
        var flow = new Flow(GappedHarness());

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Accepted);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(SubmissionReasonCodes.ProcedureGap);
        flow.CreatedOf("sprk_invoice").Single().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        var json = flow.Row.GetAttributeValue<string>("sprk_findingsjson");
        var root = JsonNode.Parse(json)!.AsObject();
        root["kind"]!.GetValue<string>().Should().Be(nameof(SubmissionEvaluationKind.Accepted));
        root["pipelineFindings"]!.AsArray().Select(p => p!["reasonCode"]!.GetValue<string>()).Should().Contain(SubmissionReasonCodes.ProcedureGap);
        var lineFindings = root[InvoiceSubmissionPersister.LineFindingsMember]!.AsArray().OfType<JsonObject>()
            .Where(e => e["code"]!.GetValue<string>() == InvoiceSubmissionPersister.LineFindingRulesNotChecked).ToList();
        lineFindings.Should().NotBeEmpty().And.OnlyContain(e => e[InvoiceFirmHold.LineFindingCauseMember]!.GetValue<string>() == SubmissionReasonCodes.ProcedureGap);
        InvoiceProcedureHold.ReasonsOf(flow.Row).Should().BeEquivalentTo([SubmissionReasonCodes.ProcedureGap], "the approval hold reads exactly this stored state");
    }

    [Fact(DisplayName = "082c-2 C11, end to end (Internal): a Procedure gap is Blocked: the submission Rejected + blocked, the invoice In Review")]
    public async Task AProcedureGap_Internal_IsBlocked_EndToEnd()
    {
        var flow = new Flow(GappedHarness(InvoiceSubmissionChannel.Internal));
        flow.Row["sprk_channel"] = new OptionSetValue((int)InvoiceSubmissionChannel.Internal);

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.LastOutcome!.Kind.Should().Be(SubmissionEvaluationKind.Blocked);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Rejected);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(SubmissionReasonCodes.Blocked);
        flow.CreatedOf("sprk_invoice").Single().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        InvoiceProcedureHold.ReasonsOf(flow.Row).Should().BeEquivalentTo([SubmissionReasonCodes.ProcedureGap]);
    }

    [Fact(DisplayName = "082c-2 C14 (1), end to end: the first delivery's resolver fault persists nothing; the retry succeeds Accepted with no hold and no unresolved finding")]
    public async Task AResolverFault_FirstDelivery_ThenRetrySucceeds_NoHold()
    {
        var harness = new ProcessorHarness { EvaluationFault = new ProcedureResolutionFaultException("two versions in force") };
        var flow = new Flow(harness);

        var first = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        first.Status.Should().Be(JobStatus.Failed, "retry");
        flow.Created.Should().BeEmpty("no persist on a delivery that is not the final one");
        flow.Transactions.Should().BeEmpty();
        flow.StatusHistory.Should().Equal([(int)InvoiceSubmissionStatus.Processing]);

        harness.EvaluationFault = null;
        var second = await flow.BuildHandler().ProcessAsync(Job(attempt: 2), CancellationToken.None);

        second.Status.Should().Be(JobStatus.Completed);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Accepted);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().BeNull();
        flow.Row.GetAttributeValue<string>("sprk_findingsjson").Should().NotContain(SubmissionReasonCodes.ProceduresUnresolved);
    }

    [Theory(DisplayName = "082c-2 C14 (2), end to end: a resolver fault on the final delivery is held with its cause, both channels; every line rules.not_checked; no rule finding")]
    [InlineData(InvoiceSubmissionChannel.Spa)]
    [InlineData(InvoiceSubmissionChannel.Internal)]
    public async Task AResolverFault_FinalDelivery_IsHeld_EndToEnd(InvoiceSubmissionChannel channel)
    {
        // 082c-2 fix round 2 (F3, uac-r2): the fault's message is the operator text the resolver writes, which names ids of rows and a record
        // rule's BRR- code. It is planted here and must reach no reader surface and no stored column.
        var plantedId = Guid.NewGuid();
        var planted = "chain unreadable: Procedure row " + plantedId.ToString("D") + " names "
            + Sprk.Bff.Api.Services.Finance.Procedures.ProcedureAssignmentService.RecordRuleCode(Guid.NewGuid());
        var flow = new Flow(new ProcessorHarness { EvaluationFault = new CoreRecordChainUnreadableException(planted), Channel = channel });
        flow.Row["sprk_channel"] = new OptionSetValue((int)channel);

        var outcome = await flow.BuildHandler().ProcessAsync(FinalJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        flow.Status.Should().Be(channel == InvoiceSubmissionChannel.Spa ? (int)InvoiceSubmissionStatus.Accepted : (int)InvoiceSubmissionStatus.Rejected);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(
            channel == InvoiceSubmissionChannel.Spa ? SubmissionReasonCodes.ProceduresUnresolved : SubmissionReasonCodes.Blocked);
        flow.CreatedOf("sprk_invoice").Single().GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        var root = JsonNode.Parse(flow.Row.GetAttributeValue<string>("sprk_findingsjson"))!.AsObject();
        root["findings"]!.AsArray().Should().BeEmpty("no rule finding at all");
        root["signalPlan"]!.AsArray().Should().BeEmpty();
        var unresolved = root["pipelineFindings"]!.AsArray().OfType<JsonObject>()
            .Single(p => p["reasonCode"]!.GetValue<string>() == SubmissionReasonCodes.ProceduresUnresolved);
        unresolved["values"]![SubmissionReasonCodes.ProcedureCauseValue]!.GetValue<string>().Should().Be(SubmissionReasonCodes.CauseChainUnreadable);
        var lines = flow.LastOutcome!.Read!.Lines.Count;
        root[InvoiceSubmissionPersister.LineFindingsMember]!.AsArray().OfType<JsonObject>()
            .Where(e => e["code"]!.GetValue<string>() == InvoiceSubmissionPersister.LineFindingRulesNotChecked
                && e[InvoiceFirmHold.LineFindingCauseMember]!.GetValue<string>() == SubmissionReasonCodes.ProceduresUnresolved)
            .Should().HaveCount(lines);
        InvoiceProcedureHold.ReasonsOf(flow.Row).Should().BeEquivalentTo([SubmissionReasonCodes.ProceduresUnresolved]);

        // ── The sentinel, end to end through the handler's real persist path (F3) ──
        var invoice = flow.CreatedOf("sprk_invoice").Single();
        var view = InvoiceSubmissionService.ToView(flow.Row);
        // The row's OWN ids (the submission, its invoice, its firm, document and core record) are links the answer is about, not a planted one:
        // they are taken out of each surface so the scan reads the rest. The planted id and the BRR- code are not among them.
        var ownIds = new Guid?[] { flow.Row.Id, invoice.Id, view.SubmissionId, view.FirmId, view.DocumentId, view.CoreRecord?.RecordId, Matter }
            .OfType<Guid>().Distinct().ToList();
        string WithoutOwnIds(string text) => ownIds.Aggregate(text, (t, id) => t.Replace(id.ToString("D"), string.Empty).Replace(id.ToString("N"), string.Empty));

        var readerSurfaces = new Dictionary<string, string>
        {
            ["findings: pipelineFindings"] = root["pipelineFindings"]!.ToJsonString(),
            ["findings: lineFindings"] = root[InvoiceSubmissionPersister.LineFindingsMember]!.ToJsonString(),
            ["sprk_adminattention"] = flow.Row.GetAttributeValue<string>("sprk_adminattention") ?? string.Empty,
            ["the created invoice's text attributes"] = WithoutOwnIds(string.Join("\n", invoice.Attributes.Values.OfType<string>())),
            ["the status view"] = WithoutOwnIds(JsonSerializer.Serialize(view, new JsonSerializerOptions(JsonSerializerDefaults.Web))),
        };
        readerSurfaces["findings: pipelineFindings"].Should().Contain(SubmissionReasonCodes.ProceduresUnresolved, "control: the scan reads the hold's finding");
        readerSurfaces["the status view"].Should().Contain(channel == InvoiceSubmissionChannel.Spa ? "warning" : SubmissionReasonCodes.Blocked,
            "control: the scan reads the status view's hold warning (SPA) or its blocked outcome (Internal)");
        foreach (var (surface, text) in readerSurfaces)
        {
            ReaderSentinel.Scan(text).Should().BeEmpty($"{surface} is a reader surface and holds no id and no BRR- code");
        }

        // The planted text is nowhere in the whole submission row (every column, whatever its type), nor in what the Signals and the invoice hold.
        static string Flat(Entity e) => string.Join("\n", e.Attributes.Select(a => a.Value switch
        {
            EntityReference r => r.LogicalName + " " + r.Id.ToString("D") + " " + r.Name,
            OptionSetValue o => o.Value.ToString(),
            null => string.Empty,
            var other => other.ToString(),
        }));
        foreach (var (what, text) in new[] { ("the submission row", Flat(flow.Row)), ("the invoice", Flat(invoice)), ("the Signals", string.Join("\n", flow.Signals.Values.Select(Flat))) })
        {
            text.Should().NotContain(plantedId.ToString("D")).And.NotContain(plantedId.ToString("N")).And.NotContain("Procedure row")
                .And.NotContain("chain unreadable").And.NotContain(Sprk.Bff.Api.Services.Finance.Procedures.ProcedureAssignmentService.RecordRuleCodePrefix, $"{what} holds nothing of the fault's message");
        }
    }

    [Fact(DisplayName = "049 E criterion (reason codes): Ebilling:Enabled false is Failed ebilling.disabled and Poisoned; nothing is read")]
    public async Task FlagOff_IsFailed_EbillingDisabled()
    {
        var flow = new Flow(new ProcessorHarness { Enabled = false }) { Enabled = false };

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Failed);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be("ebilling.disabled");
        flow.Spy!.Calls.Should().Be(0);
        flow.Harness.Reads.Should().Be(0);
    }

    [Fact(DisplayName = "049 E criterion (reason codes): the Null AI facade is Failed ai.invoice.disabled and Poisoned")]
    public async Task NullAiFacade_IsFailed_AiInvoiceDisabled()
    {
        var flow = new Flow(new ProcessorHarness { Ai = new NullInvoiceAi(NullLogger<NullInvoiceAi>.Instance) });

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Failed);
        flow.Row.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be("ai.invoice.disabled");
        flow.Created.Should().BeEmpty();
    }

    // ── FR-20: all or nothing ──

    [Fact(DisplayName = "049 E criterion 3: a fault after the transaction is built commits nothing; the submission is not Accepted and no later step ran")]
    public async Task TransactionFault_CommitsNothing_NeverAccepted()
    {
        var flow = new Flow
        {
            TransactionFault = new DataverseTransactionException("line refused", failedRequestIndex: 1, outcomeUnknown: false, null),
        };

        var outcome = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "retry");
        flow.Transactions.Should().ContainSingle();
        flow.Created.Should().BeEmpty("nothing of the transaction was committed");
        flow.LinkedInvoice.Should().BeNull();
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Processing).And.NotBe((int)InvoiceSubmissionStatus.Accepted);
        flow.SignalWrites.Should().BeEmpty();
        flow.Notified.Should().BeEmpty();
        flow.TotalsCalls.Should().BeEmpty();
        flow.RecordCreates.Should().Be(0);
    }

    // ── NFR-08: redelivery ──

    [Fact(DisplayName = "049 E criterion 4: re-delivery of a completed job creates nothing new (no second transaction, job, Signal or notification)")]
    public async Task RedeliveryOfACompletedJob_IsANoOp()
    {
        var flow = AgedLineRejecting();
        var job = Job();
        await flow.BuildHandler().ProcessAsync(job, CancellationToken.None);
        var before = (flow.Transactions.Count, flow.SignalWrites.Count, flow.Notified.Count, flow.RecordCreates, flow.Created.Count);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Rejected);

        var handler = flow.BuildHandler();
        var again = await handler.ProcessAsync(job, CancellationToken.None);

        again.Status.Should().Be(JobStatus.Completed);
        (flow.Transactions.Count, flow.SignalWrites.Count, flow.Notified.Count, flow.RecordCreates, flow.Created.Count).Should().Be(before);
        flow.Spy!.Calls.Should().Be(0, "the second delivery never reached the processor");
    }

    [Fact(DisplayName = "049 E criterion 5: re-delivery after a Signal-write failure completes the Signals and the terminal status; there is never a second invoice")]
    public async Task RedeliveryAfterASignalWriteFailure_CompletesWithoutASecondInvoice()
    {
        var flow = AgedLineRejecting();
        flow.CrashAtSignalWrite = 0;
        var job = Job();

        var first = await flow.BuildHandler().ProcessAsync(job, CancellationToken.None);

        first.Status.Should().Be(JobStatus.Failed, "a Signal write fault is transient");
        flow.Transactions.Should().ContainSingle();
        flow.LinkedInvoice.Should().Be(InvoiceId, "the invoice is committed");
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Processing, "not terminal until the after-steps finish");
        flow.SignalWrites.Should().BeEmpty();
        flow.Notified.Should().BeEmpty();
        flow.RecordCreates.Should().Be(0, "the Decision Record comes after the Signals");

        var redelivered = flow.BuildHandler();
        var second = await redelivered.ProcessAsync(job, CancellationToken.None);

        second.Status.Should().Be(JobStatus.Completed);
        flow.TotalsCalls.Should().Equal([InvoiceId, InvoiceId], "the real resume re-runs the invoice totals once (the first run's, then the resume's)");
        flow.Spy!.Calls.Should().Be(0, "a resume never re-runs the read, the coding or the evaluation");
        flow.Transactions.Should().ContainSingle("no second invoice, ever");
        flow.CreatedOf("sprk_invoice").Should().ContainSingle();
        flow.SignalWrites.Should().NotBeEmpty("the missing Signals are completed");
        flow.RecordCreates.Should().Be(1);
        flow.Notified.Should().ContainSingle();
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Rejected);
        flow.StatusHistory.Should().Equal([(int)InvoiceSubmissionStatus.Processing, (int)InvoiceSubmissionStatus.Rejected]);
    }

    // ── 074 K1 / K-4: serialisation ──

    [Fact(DisplayName = "049 E criterion (074 K1): two concurrent deliveries of one submission - one runs, the other returns Failure; exactly one invoice create and one Decision Record")]
    public async Task TwoConcurrentDeliveries_OneRuns_TheOtherFails()
    {
        var flow = AgedLineRejecting();
        flow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = flow.BuildHandler();
        var second = flow.BuildHandler();

        var running = first.ProcessAsync(Job(), CancellationToken.None);
        await flow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var rejected = await second.ProcessAsync(Job(), CancellationToken.None);
        flow.Gate.SetResult();
        var finished = await running;

        rejected.Status.Should().Be(JobStatus.Failed, "the lock is held by the first delivery");
        finished.Status.Should().Be(JobStatus.Completed);
        flow.CreatedOf("sprk_invoice").Should().ContainSingle("exactly one invoice create");
        flow.Transactions.Should().ContainSingle();
        flow.RecordCreates.Should().Be(1, "exactly one record call");
        flow.Notified.Should().ContainSingle();
        flow.Locks.Held.Should().BeEmpty("the owner released the lock");
    }

    // ── #5041: a final delivery that never got the lock's answer, beside a copy that is still running ──

    [Theory(DisplayName = "#5041: the final delivery writes Failed while an earlier copy still works: that copy creates no invoice, the submission stays Failed and the submitter is told once")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedWrittenBesideARunningCopy_IsNeverCommittedOver(bool afterTheReRead)
    {
        var flow = new Flow(Aged((int)BillingConsequence.Flag));
        JobOutcome? last = null;
        async Task FinalDeliveryWithoutTheLock()
        {
            flow.Locks.Unavailable = true;
            last = await flow.BuildHandler().ProcessAsync(FinalJob(), CancellationToken.None);
            flow.Locks.Unavailable = false;
        }

        if (afterTheReRead)
        {
            flow.BeforeCommit = FinalDeliveryWithoutTheLock;
        }
        else
        {
            flow.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        var running = flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);
        if (!afterTheReRead)
        {
            await flow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await FinalDeliveryWithoutTheLock();
            flow.Gate!.SetResult();
        }

        (await running).Status.Should().Be(JobStatus.Completed, "the submission is final: nothing is left to do");

        last!.Status.Should().Be(JobStatus.Poisoned);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Failed);
        flow.Row.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull();
        flow.CreatedOf("sprk_invoice").Should().BeEmpty();
        flow.Bells.Should().ContainSingle().Subject.GetAttributeValue<string>("title").Should().Be("Invoice INV-100 could not be processed");
    }

    // ── 095b: the submitter's bell, end to end over the REAL after-steps ──

    [Fact(DisplayName = "095b: Accepted - one bell for the submitter after the terminal status is written, linking to the invoice; a redelivery and a replay add none")]
    public async Task Accepted_TellsTheSubmitterOnce_ARedeliveryAddsNone()
    {
        var flow = new Flow(Aged((int)BillingConsequence.Flag));
        var job = Job();

        await flow.BuildHandler().ProcessAsync(job, CancellationToken.None);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Accepted);
        var bell = flow.Bells.Should().ContainSingle().Subject;
        bell.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Submitter);
        bell.GetAttributeValue<string>("title").Should().Be("Invoice INV-100 accepted");
        System.Text.Json.JsonDocument.Parse(bell.GetAttributeValue<string>("data")!).RootElement.GetProperty("actionUrl").GetString()
            .Should().Contain($"etn=sprk_invoice&id={InvoiceId:D}");

        await flow.BuildHandler().ProcessAsync(job, CancellationToken.None);
        await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);

        flow.Bells.Should().ContainSingle("the redelivery and the replay find Accepted at step 0");
    }

    [Fact(DisplayName = "095b: a crash before the terminal status tells nobody; the resume that writes it tells the submitter once, and a later delivery adds none")]
    public async Task ResumeThatWritesTheTerminal_TellsOnce()
    {
        var flow = AgedLineRejecting();
        flow.CrashAtSignalWrite = 0;
        var job = Job();

        await flow.BuildHandler().ProcessAsync(job, CancellationToken.None);
        flow.Bells.Should().BeEmpty("the submission is not final yet");

        await flow.BuildHandler().ProcessAsync(job, CancellationToken.None);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Rejected);
        flow.Bells.Should().ContainSingle().Subject.GetAttributeValue<string>("title").Should().Be("Invoice INV-100 refused");

        await flow.BuildHandler().ProcessAsync(job, CancellationToken.None);

        flow.Bells.Should().ContainSingle();
    }

    [Fact(DisplayName = "095b: Failed after the last delivery - one bell with no invoice link; a replay of the dead-lettered message adds none")]
    public async Task FailedAfterTheLastDelivery_TellsOnce_TheReplayAddsNone()
    {
        var flow = new Flow
        {
            TransactionFault = new DataverseTransactionException("line refused", failedRequestIndex: 1, outcomeUnknown: false, null),
        };

        var early = await flow.BuildHandler().ProcessAsync(Job(), CancellationToken.None);
        early.Status.Should().Be(JobStatus.Failed);
        flow.Bells.Should().BeEmpty("the broker redelivers; the submission is not final");

        var last = await flow.BuildHandler().ProcessAsync(FinalJob(), CancellationToken.None);
        last.Status.Should().Be(JobStatus.Poisoned);
        flow.Status.Should().Be((int)InvoiceSubmissionStatus.Failed);
        var bell = flow.Bells.Should().ContainSingle().Subject;
        bell.GetAttributeValue<string>("title").Should().Be("Invoice INV-100 could not be processed");
        System.Text.Json.JsonDocument.Parse(bell.GetAttributeValue<string>("data")!).RootElement.GetProperty("actionUrl").GetString()
            .Should().Contain("etn=sprk_invoicesubmission").And.NotContain("etn=sprk_invoice&");

        var replay = await flow.BuildHandler().ProcessAsync(FinalJob(), CancellationToken.None);

        replay.Status.Should().Be(JobStatus.Completed, "a Failed submission is a no-op on replay");
        flow.Bells.Should().ContainSingle();
    }
}
