using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Resolution;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Billing;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// ebilling-r1 task 102 (FR-32, FR-07, D-42, D-74, I-1, NFR-09, D-128 / D-129 / D-130): <see cref="InvoiceAdjustmentService"/>. It runs over the REAL
/// <see cref="InvoiceTotalsService"/> (016) with the Dataverse boundary modelled in memory (row versions, a conditional deactivation, inactive
/// rows that the query's own filter must leave out), so each test proves the stored state (the row, <c>sprk_approvedtotal</c>), not the calls the
/// service makes.
/// </summary>
public sealed partial class InvoiceAdjustmentServiceTests
{
    private static readonly Guid Reviewer = Guid.Parse("02000000-0000-4000-8000-000000000001");
    private static readonly Guid Remover = Guid.Parse("02000000-0000-4000-8000-000000000002");
    private static readonly Guid Core = Guid.Parse("02000000-0000-4000-8000-0000000000c0");
    private static readonly Guid Firm = Guid.Parse("02000000-0000-4000-8000-0000000000f1");
    private static readonly Guid Team = Guid.Parse("02000000-0000-4000-8000-0000000000d0");
    private static readonly Guid RuleSet = Guid.Parse("02000000-0000-4000-8000-0000000000a1");
    private const string Why = "Volume discount agreed in the engagement letter";

    private sealed class InMemoryLocks : IIdempotencyService
    {
        private readonly ConcurrentDictionary<string, string> _held = new();

        public int Acquired;

        /// <summary>True: the locks' store gives no answer (#4300).</summary>
        public bool Unavailable { get; set; }

        public void Hold(string key) => _held[key] = key;

        public Task<bool> IsEventProcessedAsync(string eventId, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task MarkEventAsProcessedAsync(string eventId, TimeSpan? expiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> TryAcquireProcessingLockAsync(string eventId, string ownerId, TimeSpan? lockDuration = null, CancellationToken cancellationToken = default)
        {
            if (Unavailable)
            {
                return Task.FromException<bool>(new ProcessingLockUnavailableException("Redis is not connected"));
            }

            var granted = _held.TryAdd(eventId, eventId);
            if (granted)
            {
                Interlocked.Increment(ref Acquired);
            }

            return Task.FromResult(granted);
        }

        public Task ReleaseProcessingLockAsync(string eventId, string ownerId, CancellationToken cancellationToken = default)
        {
            _held.TryRemove(eventId, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class World
    {
        public readonly Guid InvoiceId;
        public readonly Entity Invoice;
        public readonly List<Entity> Lines = [];
        /// <summary>095d-0: the submissions linked to the invoice (the firm gate reads their reason and stored findings).</summary>
        public readonly List<Entity> Submissions = [];
        public readonly InMemoryLocks Locks = new();
        public readonly Mock<IGenericEntityService> Entities = new();
        public readonly Mock<IFieldMappingDataverseService> Records = new();
        public readonly Mock<IRecordOwnershipResolver> Ownership = new();
        public readonly List<BillingRuleCandidate> Candidates = [];
        public readonly Dictionary<Guid, string> RuleSetNames = new() { [RuleSet] = "Acme Billing Guidelines" };
        public readonly List<Guid> FirmsAsked = [];
        /// <summary>082c: the core record and date each rule read was asked for.</summary>
        public readonly List<(CoreRecordReference? Core, DateOnly Date)> RulesAsked = [];
        /// <summary>082c K1: the latest dated line's work date each rule read was given (rule (c)).</summary>
        public readonly List<DateOnly?> WorkDatesAsked = [];
        /// <summary>082c: the Procedure stream the rule read resolves (none by default).</summary>
        public ProcedureResolution Procedures = Sprk.Bff.Api.Tests.Domain.Signals.Billing.BillingEvaluationKit.NoProcedures();
        public RecordOwnerResolution Owner = RecordOwnerResolution.Owned(Team);
        /// <summary>194b R3b-2: when set, the REAL resolver (over an <see cref="TestInfrastructure.OwnershipDirectory"/>) replaces the mock.</summary>
        public IRecordOwnershipResolver? Resolver;
        public int CreateCount;
        public int DeactivationCount;
        public int TotalsWriteCount;
        public Exception? TotalsFault;
        public Exception? CreateFault;
        public Action? AfterCreate;
        public Action? AfterDeactivate;
        private long _nextVersion = 100;

        /// <summary>095f-2b: the Decision Record writer's harness (its created records), over the billing lookups.</summary>
        public readonly Sprk.Bff.Api.Tests.Services.Signals.DecisionRecordWriterTests.Harness H =
            Sprk.Bff.Api.Tests.Services.Signals.DecisionRecordWriterTests.WithBillingLookups(new Sprk.Bff.Api.Tests.Services.Signals.DecisionRecordWriterTests.Harness());

        /// <summary>095f-2b: the deciding user's linked contact, read only when a record is going to be written.</summary>
        public readonly Mock<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService> Identity = new();

        /// <summary>095f-2b: every field set the totals step wrote to the invoice, in order (the note column included when written).</summary>
        public readonly List<Dictionary<string, object?>> TotalsWrites = [];

        /// <summary>095f-2b: the service's and the recorder's log lines.</summary>
        public readonly ApprovalListLogger<InvoiceAdjustmentService> Log = new();
        public readonly ApprovalListLogger<BillingDecisionRecorder> RecorderLog = new();
        public readonly ApprovalListLogger<InvoiceTotalsService> TotalsLog = new();

        public BillingDecisionRecorder Recorder() => new(H.Writer, Identity.Object, RecorderLog);

        /// <summary>095f-2b: the Decision Records the writer created.</summary>
        public List<Entity> DecisionRecords => H.Created.Where(c => c.LogicalName == "sprk_decisionrecord").ToList();

        /// <param name="invoiceId">095f-2b: a fixed invoice id (the golden content hashes name the invoice); a new one when null.</param>
        public World(decimal billedTotal = 1100m, int status = InvoiceStatusCodes.InReview, bool withLines = true, Guid? invoiceId = null)
        {
            InvoiceId = invoiceId ?? Guid.NewGuid();
            Invoice = new Entity("sprk_invoice", InvoiceId)
            {
                ["statuscode"] = new OptionSetValue(status),
                ["sprk_totalamount"] = new Money(billedTotal),
                ["sprk_invoicedate"] = new DateTime(2026, 9, 15, 0, 0, 0, DateTimeKind.Utc),
                ["createdon"] = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc),
                ["sprk_vendororg"] = new EntityReference("sprk_organization", Firm),
                ["sprk_project"] = new EntityReference("sprk_project", Core),
                ["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", Guid.NewGuid()),
                ["sprk_regardingrecordid"] = Core.ToString("D"),
                ["sprk_regardingrecordname"] = "Project",
                ["sprk_regardingrecordurl"] = "https://example.invalid/p",
                ["sprk_regardingrecordnumber"] = "P-1",
            };

            if (withLines)
            {
                // Fees 1,000 (800 + 200 reduced to 100: a line adjustment of 100) and expenses 100: billed 1,100.
                Lines.Add(Line(InvoiceLineCostType.Fee, 800m, InvoiceLineStatus.Accepted, approved: 800m, sequence: 1));
                Lines.Add(Line(InvoiceLineCostType.Fee, 200m, InvoiceLineStatus.Reduced, approved: 100m, sequence: 2));
                Lines.Add(Line(InvoiceLineCostType.Expense, 100m, InvoiceLineStatus.Accepted, approved: 100m, sequence: 3));
            }

            Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => Owner);

            // 095f-2b: the writer files the record under the invoice, whose core record it reads; the decider has a linked contact.
            H.Rows[("sprk_invoice", InvoiceId)] = new Entity("sprk_invoice", InvoiceId) { ["sprk_project"] = new EntityReference("sprk_project", Core) };
            Identity.Setup(i => i.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid user, CancellationToken _) =>
                    new Sprk.Bff.Api.Services.Ai.Membership.Models.PersonIdentity(user, ContactId: Guid.Parse("02000000-0000-4000-8000-0000000000e1")));

            // Reads. The 'not an inactive Adjustment' filter is modelled as Dataverse evaluates it, so a query that does NOT carry it returns the
            // inactive rows and the tests fail; a row is also returned by id in any state (the service's own repeat / remove read).
            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    lock (Lines)
                    {
                        return Task.FromResult(query.EntityName switch
                        {
                            "sprk_invoice" => new EntityCollection([Copy(Invoice)]),
                            "sprk_invoicesubmission" => new EntityCollection(Submissions.Select(Copy).ToList()),
                            "sprk_billingevent" => new EntityCollection(LinesFor(query).Select(Copy).ToList()),
                            "sprk_ruleset" => new EntityCollection(RuleSetNames
                                .Select(n => new Entity("sprk_ruleset", n.Key) { ["sprk_name"] = n.Value }).ToList()),
                            _ => new EntityCollection(),
                        });
                    }
                });

            Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
                {
                    if (CreateFault is not null)
                    {
                        return Task.FromException(CreateFault);
                    }

                    lock (Lines)
                    {
                        foreach (var create in requests.OfType<CreateRequest>())
                        {
                            var row = Copy(create.Target);
                            row["versionnumber"] = ++_nextVersion;
                            row["statecode"] = new OptionSetValue(0);
                            Lines.Add(row);
                            CreateCount++;
                        }
                    }

                    AfterCreate?.Invoke();
                    return Task.CompletedTask;
                });

            Entities.Setup(e => e.BulkUpdateIfRowVersionsMatchAsync(
                    It.IsAny<string>(), It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, List<(Guid id, Dictionary<string, object> fields, long rowVersion)> updates, CancellationToken _) =>
                {
                    lock (Lines)
                    {
                        if (updates.Any(u => Lines.Single(l => l.Id == u.id).GetAttributeValue<long>("versionnumber") != u.rowVersion))
                        {
                            throw new DBConcurrencyException("simulated row version mismatch: nothing applied");
                        }

                        foreach (var (id, fields, _) in updates)
                        {
                            Apply(Lines.Single(l => l.Id == id), fields);
                            DeactivationCount++;
                        }
                    }

                    AfterDeactivate?.Invoke();
                    return Task.CompletedTask;
                });

            Entities.Setup(e => e.UpdateAsync("sprk_billingevent", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    lock (Lines)
                    {
                        Apply(Lines.Single(l => l.Id == id), fields);
                        DeactivationCount++;
                    }

                    return Task.CompletedTask;
                });

            // 016's reads and writes, over the same rows.
            Records.Setup(r => r.RetrieveRecordFieldsAsync("sprk_invoice", InvoiceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string[] _, CancellationToken token) => TotalsFault is not null
                    ? Task.FromException<Dictionary<string, object?>>(TotalsFault)
                    : token.IsCancellationRequested
                        ? Task.FromCanceled<Dictionary<string, object?>>(token)
                        : Task.FromResult(new Dictionary<string, object?>
                        {
                            ["sprk_totalamount"] = Invoice.GetAttributeValue<Money>("sprk_totalamount").Value,
                            ["versionnumber"] = 5L,
                        }));
            Records.Setup(r => r.UpdateRecordFieldsIfUnchangedAsync("sprk_invoice", InvoiceId, It.IsAny<Dictionary<string, object?>>(), 5L, It.IsAny<CancellationToken>()))
                .Callback((string _, Guid _, Dictionary<string, object?> fields, long _, CancellationToken _) =>
                {
                    TotalsWriteCount++;
                    TotalsWrites.Add(new Dictionary<string, object?>(fields));
                    foreach (var (name, value) in fields)
                    {
                        // 095f-2b: the decision note is text; every other field the totals write is money.
                        Invoice[name] = value is string text ? text : new Money((decimal)value!);
                    }
                })
                .Returns(Task.CompletedTask);
            Records.Setup(r => r.UpdateExistingRecordFieldsAsync("sprk_billingevent", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
                .Callback((string _, Guid id, Dictionary<string, object?> fields, CancellationToken _) =>
                {
                    lock (Lines)
                    {
                        var line = Lines.Single(l => l.Id == id);
                        foreach (var (name, value) in fields)
                        {
                            line[name] = value;
                        }
                    }
                })
                .Returns(Task.CompletedTask);
        }

        private IEnumerable<Entity> LinesFor(QueryExpression query)
        {
            // By primary key: any state. By invoice: the query's own filter decides whether an inactive Adjustment line is returned.
            var byId = query.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "sprk_billingeventid");
            if (byId is not null)
            {
                return Lines.Where(l => l.Id == (Guid)byId.Values[0]);
            }

            var filtersInactive = query.Criteria.Filters.Any(f => f.Conditions.Any(c => c.AttributeName == "statecode"));
            return Lines.Where(l => l.GetAttributeValue<EntityReference>("sprk_invoice")?.Id == InvoiceId
                && (!filtersInactive || InvoiceTotalsService.IsCounted(l)));
        }

        /// <summary>Task 152: the queue the service's re-index is submitted to.</summary>
        public IndexQueueDouble Queue { get; } = new();

        public InvoiceAdjustmentService Service()
        {
            var totals = new InvoiceTotalsService(Records.Object, Entities.Object, TotalsLog);
            return new InvoiceAdjustmentService(
                Entities.Object, totals, Locks, Resolver ?? Ownership.Object,
                (firm, core, date, work, _) =>
                {
                    FirmsAsked.Add(firm);
                    RulesAsked.Add((core, date));
                    WorkDatesAsked.Add(work);
                    // The loader's own pure selection (082c): one legacy version per policy in force on the date, plus the Procedure rules.
                    return Task.FromResult(BillingFactLoader.RulesInForceOn(Candidates.ToList(), Procedures, date, work));
                },
                Recorder(),
                Log,
                new FixedTime(new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero)),
                Queue.Submitter);
        }

        public Entity Row(Guid id) => Lines.Single(l => l.Id == id);

        public IEnumerable<Entity> Adjustments => Lines.Where(l => l.GetAttributeValue<OptionSetValue>("sprk_costtype")?.Value == (int)InvoiceLineCostType.Adjustment);

        public decimal Stored(string column) => Invoice.GetAttributeValue<Money>(column).Value;

        public Entity Line(InvoiceLineCostType type, decimal amount, InvoiceLineStatus status, decimal? approved, int sequence)
        {
            var line = new Entity("sprk_billingevent", Guid.NewGuid())
            {
                ["sprk_invoice"] = new EntityReference("sprk_invoice", InvoiceId),
                ["sprk_linesequence"] = sequence,
                ["sprk_costtype"] = new OptionSetValue((int)type),
                ["sprk_amount"] = new Money(amount),
                ["sprk_linestatus"] = new OptionSetValue((int)status),
                ["statecode"] = new OptionSetValue(0),
                ["versionnumber"] = ++_nextVersion,
            };
            if (approved is { } a)
            {
                line["sprk_approvedamount"] = new Money(a);
            }

            return line;
        }

        public Entity InactiveAdjustment(decimal fixedValue)
        {
            var line = new Entity("sprk_billingevent", Guid.NewGuid())
            {
                ["sprk_invoice"] = new EntityReference("sprk_invoice", InvoiceId),
                ["sprk_linesequence"] = 9,
                ["sprk_costtype"] = new OptionSetValue((int)InvoiceLineCostType.Adjustment),
                ["sprk_amount"] = new Money(fixedValue),
                ["sprk_adjustmentmethod"] = new OptionSetValue((int)InvoiceAdjustmentMethod.Fixed),
                ["sprk_adjustmentvalue"] = fixedValue,
                ["statecode"] = new OptionSetValue(1),
                ["statuscode"] = new OptionSetValue(2),
                ["versionnumber"] = ++_nextVersion,
            };
            Lines.Add(line);
            return line;
        }

        private static void Apply(Entity row, Dictionary<string, object> fields)
        {
            foreach (var (name, value) in fields)
            {
                row[name] = value;
            }
        }

        private static Entity Copy(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id);
            foreach (var (name, value) in source.Attributes)
            {
                copy[name] = value;
            }

            return copy;
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static AddAdjustmentCommand Add(World w, string method = "percent", decimal? value = 10m, string? reason = Why, Guid? rule = null, Guid? id = null) =>
        new(w.InvoiceId, id ?? Guid.NewGuid(), method, value, reason, rule, Reviewer);

    private static BillingRuleCandidate Rule(
        Guid? version = null, Guid? policy = null, string code = "BILL-DISCOUNT", RuleType type = RuleType.ApprovedRate,
        DateOnly? from = null, DateOnly? to = null, bool current = true, int number = 1, RuleSetScope scope = RuleSetScope.ClientDefault, Guid? ruleSet = null,
        string? ruleTypeText = null) => new()
        {
            PolicyId = policy ?? Guid.NewGuid(),
            PolicyCode = code,
            PolicyVersionId = version ?? Guid.NewGuid(),
            RuleSetId = ruleSet ?? RuleSet,
            Scope = scope,
            RuleType = ruleTypeText ?? ((int)type).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ClauseReference = "Volume discounts: 5% above 10,000 dollars a month.",
            ClauseLocation = "Section 4.2, page 3",
            ShortHeadline = "Volume discount",
            InForceFrom = from ?? new DateOnly(2026, 1, 1),
            InForceTo = to,
            IsCurrent = current,
            VersionNumber = number,
        };

    // =========================================================================================
    // Add: the amount and the totals are 016's (FR-32, FR-07, D-42, I-1, D-130)
    // =========================================================================================

    [Fact]
    public async Task TenPercent_TakesTenPercentOfFeesAfterLineAdjustments_AndLeavesExpensesAlone()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, "percent", 10m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        // Fees 1,000, the Reduced line took 100 off, so the base is 900 and 10% is 90. Expenses (100) are not in the base.
        result.Adjustment!.Amount.Should().Be(90m);
        result.Totals!.Fees.Should().Be(1000m);
        result.Totals.Expenses.Should().Be(100m);
        result.Totals.LineAdjustments.Should().Be(100m);
        result.Totals.InvoiceAdjustments.Should().Be(90m);
        result.Totals.Approved.Should().Be(910m);
        // D-130: the STORED approved total moved (nothing else recalculates it after submission).
        w.Stored("sprk_approvedtotal").Should().Be(910m);
        w.Stored("sprk_invoiceadjustmentstotal").Should().Be(90m);
        w.Stored("sprk_expensestotal").Should().Be(100m);
        w.Adjustments.Should().ContainSingle().Which.GetAttributeValue<Money>("sprk_amount").Value.Should().Be(90m);
    }

    [Fact]
    public async Task FixedAmount_ReducesTheApprovedTotalByThatAmount()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, "fixed", 150m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        result.Adjustment!.Amount.Should().Be(150m);
        w.Stored("sprk_approvedtotal").Should().Be(850m);
    }

    [Fact]
    public async Task TheRow_IsAnAdjustmentLine_OfTheInvoice_WithItsCoreRecordFieldsOwnerAndAttribution()
    {
        var w = new World();
        var rule = Rule();
        w.Candidates.Add(rule);

        var result = await w.Service().AddAsync(Add(w, "percent", 12.5m, rule: rule.PolicyVersionId), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        var row = w.Row(result.Adjustment!.LineId);
        row.GetAttributeValue<OptionSetValue>("sprk_costtype").Value.Should().Be((int)InvoiceLineCostType.Adjustment);
        row.GetAttributeValue<OptionSetValue>("sprk_adjustmentmethod").Value.Should().Be((int)InvoiceAdjustmentMethod.Percent);
        row.GetAttributeValue<decimal>("sprk_adjustmentvalue").Should().Be(12.5m);
        row.GetAttributeValue<string>("sprk_adjustmentreason").Should().Be(Why);
        row.GetAttributeValue<EntityReference>("sprk_adjustmentrule").Should().Be(new EntityReference("sprk_policyversion", rule.PolicyVersionId));
        row.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(w.InvoiceId);
        row.GetAttributeValue<EntityReference>("sprk_reviewedby").Should().Be(new EntityReference("systemuser", Reviewer));
        row.GetAttributeValue<DateTime>("sprk_reviewedon").Should().Be(new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc));
        row.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be((int)InvoiceLineStatus.Accepted);
        row.GetAttributeValue<int>("sprk_linesequence").Should().Be(4, "after the invoice's three lines");

        // 013: exactly one core-record lookup, plus the resolver fields copied from the invoice; the firm; the owner; the creator person.
        row.GetAttributeValue<EntityReference>("sprk_project").Id.Should().Be(Core);
        row.Contains("sprk_matter").Should().BeFalse();
        row.Contains("sprk_regardingworkassignment").Should().BeFalse();
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Core.ToString("D"));
        row.GetAttributeValue<EntityReference>("sprk_regardingrecordtype").Should().Be(w.Invoice.GetAttributeValue<EntityReference>("sprk_regardingrecordtype"));
        row.GetAttributeValue<EntityReference>("sprk_vendororg").Id.Should().Be(Firm);
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", Team));
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().Be(new EntityReference("systemuser", Reviewer));
    }

    [Fact]
    public async Task AFixedAdjustmentThatTakesTheApprovedTotalToExactlyZero_IsAllowed()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, "fixed", 1000m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied, "the floor is below zero, not at zero");
        w.Stored("sprk_approvedtotal").Should().Be(0m);
    }

    [Fact]
    public async Task OneHundredPercent_TakesTheWholeFeeBaseAfterLineAdjustments_AndLeavesTheExpenses()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, "percent", 100m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        result.Adjustment!.Amount.Should().Be(900m);
        w.Stored("sprk_approvedtotal").Should().Be(100m, "1,100 billed - 100 line adjustment - 900 = the 100 of expenses");
    }

    [Fact]
    public async Task AnAdjustmentThatWouldMakeTheApprovedTotalNegative_Is400_AndWritesNothing()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, "fixed", 1000.01m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.NegativeTotal);
        result.Code.Should().Be("ebilling.adjustment.negative_total");
        w.CreateCount.Should().Be(0);
        w.Adjustments.Should().BeEmpty();
        w.TotalsWriteCount.Should().Be(0);
        w.Invoice.Contains("sprk_approvedtotal").Should().BeFalse("nothing was written");
    }

    [Fact]
    public async Task ASecondAdjustment_ThatTogetherWithTheFirstWouldGoNegative_IsRefused_AndTheFirstStays()
    {
        var w = new World();
        var service = w.Service();
        (await service.AddAsync(Add(w, "fixed", 1000m), CancellationToken.None)).Status.Should().Be(AdjustmentStatus.Applied);

        var second = await service.AddAsync(Add(w, "fixed", 200m), CancellationToken.None);

        second.Status.Should().Be(AdjustmentStatus.NegativeTotal);
        w.Adjustments.Should().ContainSingle();
        w.Stored("sprk_approvedtotal").Should().Be(0m);
    }

    [Fact]
    public async Task ACreditMemo_HasNoExtraLimit_D129()
    {
        // D-129 (1): the FR-32 floor applies only to an invoice billed at zero or more. A credit memo (billed -500) takes a fixed adjustment
        // and stays negative; this task adds no refusal of a negative line or total.
        var w = new World(billedTotal: -500m, withLines: false);
        w.Lines.Add(w.Line(InvoiceLineCostType.Fee, -500m, InvoiceLineStatus.Accepted, approved: -500m, sequence: 1));

        var result = await w.Service().AddAsync(Add(w, "fixed", 100m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.Stored("sprk_approvedtotal").Should().Be(-600m);
    }

    [Fact]
    public async Task APercentAdjustmentOnANetNegativeFeeBase_AdjustsNothing_D129()
    {
        var w = new World(billedTotal: -700m, withLines: false);
        w.Lines.Add(w.Line(InvoiceLineCostType.Fee, -700m, InvoiceLineStatus.Accepted, approved: -700m, sequence: 1));

        var result = await w.Service().AddAsync(Add(w, "percent", 10m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        result.Adjustment!.Amount.Should().Be(0m);
        w.Stored("sprk_approvedtotal").Should().Be(-700m);
    }

    // =========================================================================================
    // Add: the request (400s), the invoice (404 / 409)
    // =========================================================================================

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AMissingReason_Is400_AndReadsNothing(string? reason)
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, reason: reason), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.InvalidRequest);
        result.Code.Should().Be("ebilling.adjustment.reason_required");
        w.Locks.Acquired.Should().Be(0);
        w.Entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task AReasonOverTheLimit_Is400()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, reason: new string('x', InvoiceAdjustmentService.ReasonMaxLength + 1)), CancellationToken.None);

        result.Code.Should().Be("ebilling.adjustment.reason_too_long");
        w.CreateCount.Should().Be(0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("amount")]
    [InlineData("percentage-ish")]
    public async Task AnUnknownMethod_Is400(string? method)
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, method!), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.InvalidRequest);
        result.Code.Should().Be("ebilling.adjustment.method_invalid");
    }

    [Theory]
    [InlineData("percent", null)]
    [InlineData("percent", 0.0)]
    [InlineData("percent", -5.0)]
    [InlineData("percent", 100.01)]
    [InlineData("percent", 10.005)]
    [InlineData("fixed", 0.0)]
    [InlineData("fixed", -1.0)]
    [InlineData("fixed", 12.345)]
    [InlineData("fixed", 1000000000.01)]
    public async Task AValueOutsideTheRange_Is400(string method, double? value)
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w, method, value is null ? null : (decimal)value), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.InvalidRequest);
        result.Code.Should().Be("ebilling.adjustment.value_invalid");
        w.CreateCount.Should().Be(0);
    }

    [Fact]
    public async Task TheBoundaryValues_AreAccepted()
    {
        var w = new World(billedTotal: 1100m);
        var service = w.Service();

        (await service.AddAsync(Add(w, "percent", 100m), CancellationToken.None)).Status.Should().Be(AdjustmentStatus.Applied);
        (await service.AddAsync(Add(w, "fixed", 0.01m), CancellationToken.None)).Status.Should().Be(AdjustmentStatus.Applied);
    }

    [Fact]
    public async Task EmptyIds_AreRefused_BeforeAnyRead()
    {
        var w = new World();
        var service = w.Service();

        (await service.AddAsync(Add(w, id: Guid.Empty), CancellationToken.None)).Code.Should().Be("ebilling.request.invalid");
        (await service.AddAsync(Add(w, rule: Guid.Empty), CancellationToken.None)).Code.Should().Be("ebilling.request.invalid");
        (await service.AddAsync(Add(w) with { ReviewerSystemUserId = Guid.Empty }, CancellationToken.None)).Code.Should().Be("ebilling.request.invalid");
        w.Entities.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(InvoiceStatusCodes.Approved)]
    [InlineData(InvoiceStatusCodes.SentToAp)]
    [InlineData(InvoiceStatusCodes.Rejected)]
    public async Task NotInReview_Is409_AndWritesNothing(int status)
    {
        var w = new World(status: status);

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.NotInReview);
        result.Code.Should().Be("ebilling.invoice.not_in_review");
        w.CreateCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
    }

    [Fact]
    public async Task AnInvoiceThatIsNotThere_IsNotFound()
    {
        var w = new World();
        w.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.InvoiceNotFound);
        w.CreateCount.Should().Be(0);
        (await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None)).Status.Should().Be(AdjustmentStatus.InvoiceNotFound);
        (await w.Service().RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, Guid.NewGuid(), Remover), CancellationToken.None)).Status
            .Should().Be(AdjustmentStatus.InvoiceNotFound);
    }

    [Fact]
    public async Task AnInvoiceBeingChangedByAnotherRequest_Is409Busy_AndReadsNothing()
    {
        var w = new World();
        w.Locks.Hold(InvoiceLineDecisionService.LockKeyPrefix + w.InvoiceId.ToString("N"));

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Busy);
        result.Code.Should().Be("ebilling.invoice.busy");
        w.Entities.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "#4300: a lock whose store gives no answer is 503 unavailable, and nothing is read or written")]
    public async Task ALockThatCannotBeAskedFor_IsUnavailable()
    {
        var w = new World();
        w.Locks.Unavailable = true;

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Unavailable);
        result.Code.Should().Be("ebilling.decision.unavailable");
        w.Entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task TheLock_IsReleased_AfterTheRequest()
    {
        var w = new World();
        var service = w.Service();

        await service.AddAsync(Add(w), CancellationToken.None);
        var second = await service.AddAsync(Add(w, "fixed", 5m), CancellationToken.None);

        second.Status.Should().Be(AdjustmentStatus.Applied);
        w.Locks.Acquired.Should().Be(2);
    }

    [Fact]
    public async Task AnInvoiceWithNoResolvedOwner_IsRefused_AndWritesNothing()
    {
        var w = new World { Owner = RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no team") };

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.OwnerUnresolved);
        w.CreateCount.Should().Be(0);
    }

    [Fact(DisplayName = "#2455: an invoice naming no core record is refused as owner-unresolved, and nothing is written or asked")]
    public async Task AnInvoiceNamingNoCoreRecord_IsRefusedOwnerUnresolved_AndWritesNothing()
    {
        var w = new World();
        w.Invoice.Attributes.Remove("sprk_project");

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.OwnerUnresolved);
        result.Code.Should().Be(AdjustmentCodes.OwnerUnresolved);
        AssertNothingWritten(w);
    }

    [Fact(DisplayName = "#2455: an invoice naming two core records is refused as owner-unresolved (never the first found), and nothing is written or asked")]
    public async Task AnInvoiceNamingTwoCoreRecords_IsRefusedOwnerUnresolved_AndWritesNothing()
    {
        var w = new World();
        w.Invoice["sprk_matter"] = new EntityReference("sprk_matter", Guid.NewGuid());

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.OwnerUnresolved);
        result.Code.Should().Be(AdjustmentCodes.OwnerUnresolved);
        AssertNothingWritten(w);
    }

    [Fact(DisplayName = "#2455: control: an invoice naming exactly one core record is applied as before")]
    public async Task AnInvoiceNamingOneCoreRecord_IsApplied()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.CreateCount.Should().Be(1);
    }

    private static void AssertNothingWritten(World w)
    {
        w.CreateCount.Should().Be(0);
        w.DeactivationCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
        w.Ownership.Verify(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "194b R3b-2: the Adjustment line asks its own question (ForChild): sprk_billingevent, the invoice primary, then the core record")]
    public async Task TheAdjustmentLine_AsksTheRowsOwnQuestion_InvoicePrimary()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        var ask = w.Ownership.Invocations
            .Where(i => i.Method.Name == nameof(IRecordOwnershipResolver.ResolveOwnerAsync))
            .Select(i => (RecordOwnershipContext)i.Arguments[0])
            .Should().ContainSingle().Subject;
        ask.ChildEntityLogicalName.Should().Be("sprk_billingevent", "the question is built for the line's table (ForChild)");
        ask.Parents.Should().Equal(
            new RecordOwnershipParent("sprk_invoice", w.InvoiceId),
            new RecordOwnershipParent("sprk_project", Core));
    }

    [Theory(DisplayName = "194b R3b-2: an ordinary invoice's Adjustment line is owned by its business unit's team; a Secure invoice's by the Secure Record owner team")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheAdjustmentLine_IsOwnedLikeItsInvoice_OrdinaryOrSecure(bool secure)
    {
        var w = new World();
        var directory = TestInfrastructure.OwnershipDirectory.Standard();
        if (secure)
        {
            directory.WithSecureRoot("sprk_project", Core)
                .WithRecord("sprk_invoice", w.InvoiceId, TestInfrastructure.OwnershipDirectory.SecureBu, owningTeam: TestInfrastructure.OwnershipDirectory.SecureNamedTeam);
        }
        else
        {
            directory.WithOrdinaryRoot("sprk_project", Core)
                .WithRecord("sprk_invoice", w.InvoiceId, TestInfrastructure.OwnershipDirectory.ChildBu, owningTeam: TestInfrastructure.OwnershipDirectory.ChildTeam);
        }

        w.Resolver = directory.Resolver();

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        var owner = w.Row(result.Adjustment!.LineId).GetAttributeValue<EntityReference>("ownerid");
        owner.LogicalName.Should().Be("team");
        if (secure)
        {
            owner.Id.Should().Be(TestInfrastructure.OwnershipDirectory.SecureNamedTeam, "a Secure invoice's line goes to the named Secure Record owner team");
            directory.IsTeamOfTheSecureRecordBusinessUnit(owner.Id).Should().BeTrue();
        }
        else
        {
            owner.Id.Should().Be(TestInfrastructure.OwnershipDirectory.ChildTeam, "an ordinary invoice's line goes to its business unit's default team");
            directory.IsTeamOfTheSecureRecordBusinessUnit(owner.Id).Should().BeFalse();
        }
    }

    [Fact]
    public async Task ARead_ThatFails_ChangesNothing()
    {
        var w = new World();
        w.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Unavailable);
        w.CreateCount.Should().Be(0);
    }

    // =========================================================================================
    // Add: the cited rule (F-8, D-74)
    // =========================================================================================

    [Fact]
    public async Task ARuleThatIsNotAnOption_Is400_AndWritesNothing()
    {
        var w = new World();
        w.Candidates.Add(Rule());

        var result = await w.Service().AddAsync(Add(w, rule: Guid.NewGuid()), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.InvalidRequest);
        result.Code.Should().Be("ebilling.adjustment.rule_not_allowed");
        w.CreateCount.Should().Be(0);
    }

    [Fact]
    public async Task ARuleThatIsNotInForceOnTheInvoiceDate_IsNotAnOption()
    {
        var w = new World();
        var future = Rule(from: new DateOnly(2026, 10, 1)); // the invoice is dated 2026-09-15
        w.Candidates.Add(future);

        var result = await w.Service().AddAsync(Add(w, rule: future.PolicyVersionId), CancellationToken.None);

        result.Code.Should().Be("ebilling.adjustment.rule_not_allowed");
    }

    [Fact]
    public async Task AnAnnotationOnly_NoRule_NeedsNoRuleCheck()
    {
        var w = new World();

        var result = await w.Service().AddAsync(Add(w), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.FirmsAsked.Should().BeEmpty("the rules are read only when a rule is cited");
        w.Adjustments.Single().Contains("sprk_adjustmentrule").Should().BeFalse();
    }

    // =========================================================================================
    // Remove (NFR-09): deactivated, never deleted; totals restored; D-130
    // =========================================================================================

    [Fact]
    public async Task Remove_DeactivatesTheRow_RestoresTheTotals_AndKeepsTheRow()
    {
        var w = new World();
        var service = w.Service();
        var added = await service.AddAsync(Add(w, "percent", 10m), CancellationToken.None);
        w.Stored("sprk_approvedtotal").Should().Be(910m);

        var removed = await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, added.Adjustment!.LineId, Remover), CancellationToken.None);

        removed.Status.Should().Be(AdjustmentStatus.Applied);
        removed.RemovedLineId.Should().Be(added.Adjustment.LineId);
        removed.Totals!.Approved.Should().Be(1000m);
        removed.Totals.InvoiceAdjustments.Should().Be(0m);
        w.Stored("sprk_approvedtotal").Should().Be(1000m, "D-130: the stored approved total follows the removal");
        w.Stored("sprk_invoiceadjustmentstotal").Should().Be(0m);
        var row = w.Row(added.Adjustment.LineId);
        row.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(1);
        row.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(2);
        row.GetAttributeValue<EntityReference>("sprk_reviewedby").Should().Be(new EntityReference("systemuser", Remover));
        w.Lines.Should().Contain(l => l.Id == added.Adjustment.LineId, "never deleted");
        w.Entities.Verify(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "152 FR-43: an add and a removal each queue the invoice's re-index under their own key (the adjustment id, the removed line id); a failed enqueue never fails either")]
    public async Task AddAndRemove_QueueTheReindex_EachUnderItsOwnKey_AndAFailedEnqueueNeverFailsThem()
    {
        var w = new World();
        var service = w.Service();
        var command = Add(w, "percent", 10m);

        var added = await service.AddAsync(command, CancellationToken.None);

        added.Status.Should().Be(AdjustmentStatus.Applied);
        var job = w.Queue.Sent.Should().ContainSingle().Subject;
        job.JobType.Should().Be("InvoiceIndexing");
        job.SubjectId.Should().Be(w.InvoiceId.ToString());
        job.IdempotencyKey.Should().Be($"invoice-index-{w.InvoiceId:N}-a{command.AdjustmentId:N}");
        w.Queue.RollupSent.Should().ContainSingle().Which.IdempotencyKey.Should().Be($"invoice-rollup-{w.InvoiceId:N}-a{command.AdjustmentId:N}");

        var removed = await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, added.Adjustment!.LineId, Remover), CancellationToken.None);

        removed.Status.Should().Be(AdjustmentStatus.Applied);
        w.Queue.Sent.Select(j => j.IdempotencyKey).Should().Equal(
            $"invoice-index-{w.InvoiceId:N}-a{command.AdjustmentId:N}", $"invoice-index-{w.InvoiceId:N}-r{added.Adjustment.LineId:N}");

        // Task 203: the removal also schedules the parent roll-up, under the removal's own key (r{lineId}), and the roll-ups are never sent at once.
        w.Queue.RollupSent.Select(j => j.IdempotencyKey).Should().Equal(
            $"invoice-rollup-{w.InvoiceId:N}-a{command.AdjustmentId:N}", $"invoice-rollup-{w.InvoiceId:N}-r{added.Adjustment.LineId:N}");
        w.Queue.RollupSent[1].JobType.Should().Be("InvoiceParentRollup");
        w.Queue.RollupSent[1].SubjectId.Should().Be(w.InvoiceId.ToString());
        w.Queue.RollupSentImmediately.Should().BeEmpty();

        // A queue outage is logged, not raised.
        w.Queue.Fault = new InvalidOperationException("service bus down");
        var faulted = await service.AddAsync(Add(w, "fixed", 50m), CancellationToken.None);
        faulted.Status.Should().Be(AdjustmentStatus.Applied);
        w.Queue.Sent.Should().HaveCount(2, "nothing more was queued, and the add still answered Applied");
        w.Queue.RollupSent.Should().HaveCount(2, "the faulted roll-up schedule is best effort too");
    }

    [Fact]
    public async Task Remove_Twice_ChangesNothingTheSecondTime()
    {
        var w = new World();
        var service = w.Service();
        var added = await service.AddAsync(Add(w, "fixed", 50m), CancellationToken.None);
        var command = new RemoveAdjustmentCommand(w.InvoiceId, added.Adjustment!.LineId, Remover);
        await service.RemoveAsync(command, CancellationToken.None);
        var deactivations = w.DeactivationCount;

        var again = await service.RemoveAsync(command, CancellationToken.None);

        again.Status.Should().Be(AdjustmentStatus.Applied);
        again.AlreadyApplied.Should().BeTrue();
        w.DeactivationCount.Should().Be(deactivations);
        w.Stored("sprk_approvedtotal").Should().Be(1000m);
    }

    [Fact]
    public async Task AnInactiveAdjustmentLine_IsNotCounted_ByTheDryRunNorTheStoredTotals()
    {
        // 016's totals and 100's read model leave a removed Adjustment line out; without that a removed 400 would still sit in every total.
        var w = new World();
        w.InactiveAdjustment(400m);

        var result = await w.Service().AddAsync(Add(w, "fixed", 50m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.Stored("sprk_invoiceadjustmentstotal").Should().Be(50m);
        w.Stored("sprk_approvedtotal").Should().Be(950m);
    }

    [Fact]
    public async Task Remove_OfALineThatIsNotAnAdjustment_OrNotTheInvoices_IsTheUniformNotFound()
    {
        var w = new World();
        var service = w.Service();
        var fee = w.Lines.First(l => l.GetAttributeValue<OptionSetValue>("sprk_costtype").Value == (int)InvoiceLineCostType.Fee);
        var foreign = w.Line(InvoiceLineCostType.Adjustment, 10m, InvoiceLineStatus.Accepted, null, 7);
        foreign["sprk_invoice"] = new EntityReference("sprk_invoice", Guid.NewGuid());
        w.Lines.Add(foreign);

        (await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, fee.Id, Remover), CancellationToken.None)).Status
            .Should().Be(AdjustmentStatus.AdjustmentNotFound);
        (await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, foreign.Id, Remover), CancellationToken.None)).Status
            .Should().Be(AdjustmentStatus.AdjustmentNotFound);
        (await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, Guid.NewGuid(), Remover), CancellationToken.None)).Status
            .Should().Be(AdjustmentStatus.AdjustmentNotFound);
        w.DeactivationCount.Should().Be(0);
        fee.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(0);
        foreign.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(0);
    }

    [Fact]
    public async Task Remove_NotInReview_Is409()
    {
        var w = new World(status: InvoiceStatusCodes.Approved);
        var adjustment = w.Line(InvoiceLineCostType.Adjustment, 10m, InvoiceLineStatus.Accepted, null, 7);
        w.Lines.Add(adjustment);

        var result = await w.Service().RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, adjustment.Id, Remover), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.NotInReview);
        w.DeactivationCount.Should().Be(0);
    }

    [Fact]
    public async Task Remove_WhenTheRowChangedSinceItWasRead_Is409_AndChangesNothing()
    {
        var w = new World();
        var adjustment = w.Line(InvoiceLineCostType.Adjustment, 10m, InvoiceLineStatus.Accepted, null, 7);
        adjustment["sprk_adjustmentmethod"] = new OptionSetValue((int)InvoiceAdjustmentMethod.Fixed);
        adjustment["sprk_adjustmentvalue"] = 10m;
        w.Lines.Add(adjustment);
        var service = w.Service();
        // Another writer bumps the row after the service read its version: the conditional write is refused.
        w.Entities.Setup(e => e.BulkUpdateIfRowVersionsMatchAsync(
                It.IsAny<string>(), It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DBConcurrencyException("changed"));

        var result = await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, adjustment.Id, Remover), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Changed);
        result.Code.Should().Be("ebilling.line.changed");
        adjustment.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
    }

    // =========================================================================================
    // Idempotence and recovery
    // =========================================================================================

    [Fact]
    public async Task ARepeatOfTheSameRequest_AddsNothingTwice()
    {
        var w = new World();
        var service = w.Service();
        var command = Add(w, "percent", 10m);
        var first = await service.AddAsync(command, CancellationToken.None);

        var repeat = await service.AddAsync(command, CancellationToken.None);

        repeat.Status.Should().Be(AdjustmentStatus.Applied);
        repeat.AlreadyApplied.Should().BeTrue();
        repeat.Adjustment!.LineId.Should().Be(first.Adjustment!.LineId);
        repeat.Adjustment.Amount.Should().Be(90m);
        w.Adjustments.Should().ContainSingle();
        w.CreateCount.Should().Be(1);
        w.Stored("sprk_approvedtotal").Should().Be(910m);
    }

    [Fact]
    public async Task TheSameIdWithOtherContent_Is409IdReused_AndChangesNothing()
    {
        var w = new World();
        var service = w.Service();
        var id = Guid.NewGuid();
        await service.AddAsync(Add(w, "percent", 10m, id: id), CancellationToken.None);

        var other = await service.AddAsync(Add(w, "percent", 20m, id: id), CancellationToken.None);

        other.Status.Should().Be(AdjustmentStatus.IdReused);
        other.Code.Should().Be("ebilling.adjustment.id_reused");
        w.Stored("sprk_approvedtotal").Should().Be(910m);
    }

    [Fact]
    public async Task TheSameIdAfterTheAdjustmentWasRemoved_Is409IdReused_NotAResurrection()
    {
        var w = new World();
        var service = w.Service();
        var command = Add(w, "fixed", 40m);
        var added = await service.AddAsync(command, CancellationToken.None);
        await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, added.Adjustment!.LineId, Remover), CancellationToken.None);

        var again = await service.AddAsync(command, CancellationToken.None);

        again.Status.Should().Be(AdjustmentStatus.IdReused);
        w.Stored("sprk_approvedtotal").Should().Be(1000m);
        w.CreateCount.Should().Be(1);
    }

    [Fact]
    public void TheSameAdjustmentId_OnAnotherInvoice_IsAnotherRow()
    {
        var id = Guid.NewGuid();
        var invoice = Guid.NewGuid();

        InvoiceAdjustmentService.LineIdFor(Guid.NewGuid(), id).Should().NotBe(InvoiceAdjustmentService.LineIdFor(invoice, id));
        InvoiceAdjustmentService.LineIdFor(invoice, id).Should().Be(InvoiceAdjustmentService.LineIdFor(invoice, id));
    }

    [Fact]
    public async Task ATotalsFailureAfterTheWrite_Is503Incomplete_AndARepeatFinishesIt()
    {
        var w = new World();
        var service = w.Service();
        var command = Add(w, "percent", 10m);
        w.TotalsFault = new TimeoutException("totals");

        var failed = await service.AddAsync(command, CancellationToken.None);

        failed.Status.Should().Be(AdjustmentStatus.Incomplete);
        failed.Code.Should().Be("ebilling.adjustment.incomplete");
        w.Adjustments.Should().ContainSingle("the line was written");
        w.Invoice.Contains("sprk_approvedtotal").Should().BeFalse();

        w.TotalsFault = null;
        var repeat = await service.AddAsync(command, CancellationToken.None);

        repeat.Status.Should().Be(AdjustmentStatus.Applied);
        repeat.AlreadyApplied.Should().BeTrue();
        w.Adjustments.Should().ContainSingle("a repeat adds no second line");
        w.Stored("sprk_approvedtotal").Should().Be(910m);
    }

    [Fact]
    public async Task ARequestCancelledAfterTheCreate_StillStoresTheTotals_D130()
    {
        // The reviewer closes the tab after the line committed: the totals step must still run, or the stored total omits an active adjustment.
        var w = new World();
        using var cts = new CancellationTokenSource();
        w.AfterCreate = cts.Cancel;

        var result = await w.Service().AddAsync(Add(w, "percent", 10m), cts.Token);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.Adjustments.Should().ContainSingle();
        w.Stored("sprk_approvedtotal").Should().Be(910m);
    }

    [Fact]
    public async Task ARequestCancelledAfterTheRemoval_StillStoresTheTotals_D130()
    {
        var w = new World();
        var service = w.Service();
        var added = await service.AddAsync(Add(w, "fixed", 50m), CancellationToken.None);
        using var cts = new CancellationTokenSource();
        w.AfterDeactivate = cts.Cancel;

        var result = await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, added.Adjustment!.LineId, Remover), cts.Token);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.Stored("sprk_approvedtotal").Should().Be(1000m, "the removed 50 is added back");
    }

    [Fact]
    public async Task ATotalsFailureAfterTheRemoval_SaysTheAdjustmentWasRemoved_NotSaved()
    {
        var w = new World();
        var service = w.Service();
        var added = await service.AddAsync(Add(w, "fixed", 50m), CancellationToken.None);
        w.TotalsFault = new TimeoutException("totals");

        var failed = await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, added.Adjustment!.LineId, Remover), CancellationToken.None);

        failed.Status.Should().Be(AdjustmentStatus.Incomplete);
        failed.Detail.Should().Contain("removed").And.NotContain("saved");
    }

    [Fact]
    public async Task ACreateFailure_Is503_AndARepeatAddsTheLineOnce()
    {
        var w = new World();
        var service = w.Service();
        var command = Add(w, "fixed", 25m);
        w.CreateFault = new TimeoutException("create");

        (await service.AddAsync(command, CancellationToken.None)).Status.Should().Be(AdjustmentStatus.Unavailable);
        w.Adjustments.Should().BeEmpty();

        w.CreateFault = null;
        (await service.AddAsync(command, CancellationToken.None)).Status.Should().Be(AdjustmentStatus.Applied);
        w.Adjustments.Should().ContainSingle();
    }

    [Fact]
    public async Task IfTheTotalsAreRefusedAfterTheWrite_TheNewLineIsDeactivated_NothingStaysHalfApplied()
    {
        // The dry run passed; then another writer lowered the billed total, so 016's recalculation refuses (FR-32). The line is undone.
        var w = new World();
        w.AfterCreate = () => w.Invoice["sprk_totalamount"] = new Money(100m);

        var result = await w.Service().AddAsync(Add(w, "fixed", 150m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.NegativeTotal);
        var row = w.Adjustments.Should().ContainSingle().Subject;
        row.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(1, "the line the refused calculation counted is deactivated");
        w.TotalsWriteCount.Should().Be(0);
    }

    // =========================================================================================
    // The rule options (F-8, D-74, FR-24)
    // =========================================================================================

    [Fact]
    public async Task Options_AreThePublishedRulesInForceOnTheInvoiceDate_WithNameVersionAndClause()
    {
        var w = new World();
        var inForce = Rule(code: "BILL-A", number: 2, scope: RuleSetScope.Firm);
        w.Candidates.Add(inForce);

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        result.AsOf.Should().Be(new DateOnly(2026, 9, 15));
        var option = result.Rules.Should().ContainSingle().Subject;
        option.RuleId.Should().Be(inForce.PolicyVersionId);
        option.RuleSetName.Should().Be("Acme Billing Guidelines");
        option.RuleSetId.Should().Be(RuleSet);
        option.Version.Should().Be(2);
        option.Scope.Should().Be("Firm");
        option.ClauseReference.Should().Be("Volume discounts: 5% above 10,000 dollars a month.");
        option.ClauseLocation.Should().Be("Section 4.2, page 3");
        option.PolicyCode.Should().Be("BILL-A");
        w.FirmsAsked.Should().Equal([Firm], "the invoice's own firm is the one whose rule sets apply");
    }

    [Fact(DisplayName = "082c: on a Procedure invoice the options list the Procedure's rule in force (Scope \"Procedure\") beside the legacy one, asked for the invoice's core record and date")]
    public async Task Options_OnAProcedureInvoice_ListTheProcedureRule_WithScopeProcedure()
    {
        var w = new World();
        var kit = new Sprk.Bff.Api.Tests.Domain.Signals.Billing.ProcedureKit().Procedure("Guidelines");
        var procedureRule = kit.Rule("Guidelines", "PROC-A", RuleType.TimeIncrement);
        w.Procedures = kit.Build();
        w.Candidates.Add(Rule(code: "BILL-A"));

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);
        var cited = await w.Service().AddAsync(Add(w, rule: procedureRule.PolicyVersionId), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        result.Rules!.Select(r => (r.PolicyCode, r.Scope)).Should().BeEquivalentTo(new[] { ("BILL-A", "ClientDefault"), ("PROC-A", "Procedure") });
        w.RulesAsked.Should().AllSatisfy(asked =>
        {
            asked.Core.Should().Be(new CoreRecordReference(CoreRecordKind.Project, Core));
            asked.Date.Should().Be(new DateOnly(2026, 9, 15));
        });
        cited.Status.Should().Be(AdjustmentStatus.Applied, "a Procedure rule in force is a rule the reviewer may cite");
    }

    /// <summary>A Procedure that ended on 10 September (the invoice is dated 15 September) with one rule; the world's first line is dated <paramref name="lineDate"/>.</summary>
    private static (World World, ResolvedPolicyVersion Rule) WorldWithAnEndedProcedure(DateTime? lineDate)
    {
        var w = new World();
        var kit = new Sprk.Bff.Api.Tests.Domain.Signals.Billing.ProcedureKit().Procedure("Ended", to: new DateOnly(2026, 9, 10));
        var rule = kit.Rule("Ended", "PROC-ENDED", RuleType.TimeIncrement);
        w.Procedures = kit.Build();
        if (lineDate is { } date)
        {
            w.Lines[0]["sprk_eventdate"] = date;
        }

        return (w, rule);
    }

    [Fact(DisplayName = "082c-1 K1 must-fire: a Procedure that ended before the invoice date is offered (and citable) through the latest dated line's work date")]
    public async Task Options_OfAProcedureEndedBeforeTheInvoiceDate_FallBackToTheLatestLinesWorkDate_K1()
    {
        var (w, rule) = WorldWithAnEndedProcedure(new DateTime(2026, 9, 5, 0, 0, 0, DateTimeKind.Utc));

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);
        var cited = await w.Service().AddAsync(Add(w, rule: rule.PolicyVersionId), CancellationToken.None);

        result.Rules!.Select(r => r.PolicyCode).Should().Equal("PROC-ENDED");
        w.WorkDatesAsked.Should().AllSatisfy(asked => asked.Should().Be(new DateOnly(2026, 9, 5)));
        cited.Status.Should().Be(AdjustmentStatus.Applied, "the rule that judged the invoice subject is a rule the reviewer may cite");
    }

    [Fact(DisplayName = "082c-1 K1 control: with no dated line the ended Procedure is not offered, and citing it is refused")]
    public async Task Options_OfAProcedureEndedBeforeTheInvoiceDate_WithNoDatedLine_AreEmpty_K1()
    {
        var (w, rule) = WorldWithAnEndedProcedure(lineDate: null);

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);
        var cited = await w.Service().AddAsync(Add(w, rule: rule.PolicyVersionId), CancellationToken.None);

        result.Rules.Should().BeEmpty();
        w.WorkDatesAsked.Should().AllSatisfy(asked => asked.Should().BeNull());
        cited.Code.Should().Be(AdjustmentCodes.RuleNotAllowed);
    }

    [Fact(DisplayName = "082c-1 K1: the latest of several line dates is the fallback date; an Adjustment line's date is never one")]
    public async Task Options_UseTheLatestDatedLine_NotAnAdjustmentLine_K1()
    {
        var (w, _) = WorldWithAnEndedProcedure(new DateTime(2026, 9, 2, 0, 0, 0, DateTimeKind.Utc));
        w.Lines[1]["sprk_eventdate"] = new DateTime(2026, 9, 8, 0, 0, 0, DateTimeKind.Utc);
        var adjustment = w.Line(InvoiceLineCostType.Adjustment, 10m, InvoiceLineStatus.Accepted, approved: null, sequence: 9);
        adjustment["sprk_eventdate"] = new DateTime(2026, 9, 12, 0, 0, 0, DateTimeKind.Utc);
        w.Lines.Add(adjustment);

        await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        w.WorkDatesAsked.Should().ContainSingle().Which.Should().Be(new DateOnly(2026, 9, 8));
    }

    [Fact(DisplayName = "082c: an invoice naming two core records has no single Procedure chain: the options are Unavailable and no rule is read")]
    public async Task Options_OnAnInvoiceNamingTwoCoreRecords_AreUnavailable()
    {
        var w = new World();
        w.Candidates.Add(Rule());
        w.Invoice["sprk_matter"] = new EntityReference("sprk_matter", Guid.NewGuid());

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Unavailable);
        result.Rules.Should().BeNull();
        w.RulesAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task Options_CarryNoDocumentLink()
    {
        var w = new World();
        w.Candidates.Add(Rule());

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        var json = JsonSerializer.Serialize(result.Rules!.Single()).ToLowerInvariant();
        json.Should().NotContain("document").And.NotContain("url").And.NotContain("source").And.NotContain("link");
    }

    [Fact]
    public async Task Options_LeaveOutADraft_AFutureVersion_ASupersededVersionOutsideItsWindow_AndPickTheVersionInForce()
    {
        var w = new World();
        var policy = Guid.NewGuid();
        var superseded = Rule(policy: policy, code: "BILL-P", current: false, from: new DateOnly(2026, 1, 1), to: new DateOnly(2026, 9, 1), number: 1); // ended before 09-15
        var inForceOnDate = Rule(policy: policy, code: "BILL-P", current: true, from: new DateOnly(2026, 9, 1), number: 2);
        var future = Rule(policy: Guid.NewGuid(), code: "BILL-FUTURE", from: new DateOnly(2026, 12, 1));
        var draft = Rule(policy: Guid.NewGuid(), code: "BILL-DRAFT", current: false, to: null); // neither current nor ended: an abandoned edit
        w.Candidates.AddRange([superseded, inForceOnDate, future, draft]);

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Rules.Should().ContainSingle().Which.RuleId.Should().Be(inForceOnDate.PolicyVersionId);
    }

    [Fact]
    public async Task Options_ASupersededVersionStillInItsWindow_IsTheOneInForce()
    {
        var w = new World();
        var policy = Guid.NewGuid();
        var old = Rule(policy: policy, current: false, from: new DateOnly(2026, 1, 1), to: new DateOnly(2026, 10, 1), number: 1);
        var next = Rule(policy: policy, current: true, from: new DateOnly(2026, 10, 1), number: 2);
        w.Candidates.AddRange([old, next]); // the invoice is dated 2026-09-15

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Rules.Should().ContainSingle().Which.RuleId.Should().Be(old.PolicyVersionId);
    }

    [Theory]
    [InlineData("999999")] // a number the closed set does not name
    [InlineData("Quantum")] // a name it does not have
    [InlineData("")]
    [InlineData(null)]
    public async Task Options_AnUnknownRuleType_IsNeverOffered_FailClosed_FR24(string? type)
    {
        var w = new World();
        var unknown = Rule(ruleTypeText: type ?? string.Empty);
        var known = Rule(code: "BILL-OK");
        w.Candidates.AddRange([unknown, known]);

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Rules.Should().ContainSingle().Which.RuleId.Should().Be(known.PolicyVersionId);
    }

    [Fact]
    public async Task Options_ASystemRuleAndAnOntologyRule_AreNeverOffered()
    {
        var w = new World();
        var system = Rule(type: RuleType.SubmissionIntegrity, code: "BILL-SYSTEM");
        var ontology = Rule(type: RuleType.Threshold, code: "ONT-THRESHOLD");
        var billing = Rule(type: RuleType.Discount, code: "BILL-DISCOUNT");
        w.Candidates.AddRange([system, ontology, billing]);

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Rules.Should().ContainSingle().Which.RuleId.Should().Be(billing.PolicyVersionId);
    }

    [Fact]
    public async Task Options_AreOrderedByRuleSetThenCode()
    {
        var w = new World();
        var other = Guid.NewGuid();
        w.RuleSetNames[other] = "Aardvark Rate Card";
        w.Candidates.AddRange([Rule(code: "B"), Rule(code: "A"), Rule(code: "Z", ruleSet: other)]);

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Rules!.Select(r => r.PolicyCode).Should().Equal("Z", "A", "B");
    }

    [Fact]
    public async Task Options_WithNoInvoiceDate_UseTheDayTheInvoiceWasCreated()
    {
        var w = new World();
        w.Invoice.Attributes.Remove("sprk_invoicedate");
        var byCreation = Rule(from: new DateOnly(2026, 10, 1)); // in force from the creation day (2026-10-01), not on 2026-09-15
        w.Candidates.Add(byCreation);

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.AsOf.Should().Be(new DateOnly(2026, 10, 1));
        result.Rules.Should().ContainSingle();
    }

    [Fact]
    public async Task Options_WithNeitherDate_AreEmpty_AndNothingIsLoaded()
    {
        var w = new World();
        w.Invoice.Attributes.Remove("sprk_invoicedate");
        w.Invoice.Attributes.Remove("createdon");
        w.Candidates.Add(Rule());

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        result.Rules.Should().BeEmpty();
        w.FirmsAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task Options_AreListedInAnyInvoiceStatus()
    {
        var w = new World(status: InvoiceStatusCodes.Approved);
        w.Candidates.Add(Rule());

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        result.Rules.Should().ContainSingle();
    }

    [Fact]
    public async Task Options_ALoadFault_Is503_NotAnEmptyList()
    {
        var w = new World();
        var service = new InvoiceAdjustmentService(
            w.Entities.Object, Mock.Of<IInvoiceTotalsService>(), w.Locks, w.Ownership.Object,
            (_, _, _, _, _) => Task.FromException<IReadOnlyList<BillingRuleCandidate>>(new TimeoutException()), w.Recorder(),
            NullLogger<InvoiceAdjustmentService>.Instance);

        var result = await service.ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Unavailable);
        result.Rules.Should().BeNull();
    }

    // =========================================================================================
    // Task 095c-4: an invoice with no firm - no rule can be cited, an uncited adjustment is allowed
    // =========================================================================================

    [Fact(DisplayName = "095c-4: the rule options of an invoice with no firm are 409 firm_missing; no firm is asked (never the empty id)")]
    public async Task NoFirm_ListRules_Is409FirmMissing()
    {
        var w = new World();
        w.Invoice.Attributes.Remove("sprk_vendororg");
        w.Candidates.Add(Rule());

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.FirmMissing);
        result.Code.Should().Be(AdjustmentCodes.FirmMissing);
        result.Rules.Should().BeNull();
        w.FirmsAsked.Should().BeEmpty("Guid.Empty is never asked for rule sets");
    }

    [Fact(DisplayName = "095c-4: an adjustment citing a rule on an invoice with no firm is 409 firm_missing and writes nothing")]
    public async Task NoFirm_CitedAdjustment_Is409_WritesNothing()
    {
        var w = new World();
        w.Invoice.Attributes.Remove("sprk_vendororg");
        var rule = Rule();
        w.Candidates.Add(rule);

        var result = await w.Service().AddAsync(Add(w, "percent", 10m, rule: rule.PolicyVersionId), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.FirmMissing);
        result.Code.Should().Be(AdjustmentCodes.FirmMissing);
        w.CreateCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
        w.FirmsAsked.Should().BeEmpty();
    }

    [Fact(DisplayName = "095d-0 must-fire (EB-D-197; was 095c-4 'applied'): an UNCITED adjustment on an invoice with no firm is now 409 firm_missing and writes nothing")]
    public async Task NoFirm_UncitedAdjustment_Is409_WritesNothing()
    {
        var w = new World();
        w.Invoice.Attributes.Remove("sprk_vendororg");

        var result = await w.Service().AddAsync(Add(w, "fixed", 150m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.FirmMissing);
        result.Code.Should().Be(AdjustmentCodes.FirmMissing);
        result.Detail.Should().Be(AdjustmentCodes.AdjustFirmMissingDetail);
        w.CreateCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
        w.Queue.Sent.Should().BeEmpty("no re-index queued");
        w.Invoice.Contains("sprk_approvedtotal").Should().BeFalse("the stored total is untouched");
    }

    // ── 095c-5 review K2: a held invoice that shows a firm is refused as one with no firm (the hold is read app-only) ──

    [Fact(DisplayName = "095c-5 K2 (must fire): the rule options of an invoice held for a firm, firm column set, are 409 firm_missing with the held sentence; no firm is asked")]
    public async Task HeldWithAFirm_ListRules_Is409FirmMissing()
    {
        var w = new World();
        w.Invoice[Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldColumn] = Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldValue;
        w.Invoice.Contains("sprk_vendororg").Should().BeTrue("the firm column is set");
        w.Candidates.Add(Rule());

        var result = await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.FirmMissing);
        result.Code.Should().Be(AdjustmentCodes.FirmMissing);
        result.Detail.Should().Be(AdjustmentCodes.FirmHeldDetail).And.NotContain("has no firm");
        result.Rules.Should().BeNull();
        w.FirmsAsked.Should().BeEmpty();
    }

    [Fact(DisplayName = "095c-5 K2 (must fire): an adjustment citing a rule on an invoice held for a firm, firm column set, is 409 firm_missing and writes nothing")]
    public async Task HeldWithAFirm_CitedAdjustment_Is409_WritesNothing()
    {
        var w = new World();
        w.Invoice[Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldColumn] = Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldValue;
        var rule = Rule();
        w.Candidates.Add(rule);

        var result = await w.Service().AddAsync(Add(w, "percent", 10m, rule: rule.PolicyVersionId), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.FirmMissing);
        result.Code.Should().Be(AdjustmentCodes.FirmMissing);
        result.Detail.Should().Be(AdjustmentCodes.AdjustFirmHeldDetail);
        w.CreateCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
        w.FirmsAsked.Should().BeEmpty();
    }

    // ── 095c-5 pass-2 review: no unconfirmed firm on a line. EB-D-197: a rule-less adjustment on a held invoice is now refused outright. ──

    [Fact(DisplayName = "095d-0 must-fire (EB-D-197; was 095c-5 pass-2 'applied with no firm'): a rule-less adjustment on an invoice held for a firm, firm column set directly, is 409 firm_missing and writes nothing")]
    public async Task HeldWithAFirm_RuleLessAdjustment_Is409_WritesNothing()
    {
        var w = new World();
        w.Invoice[Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldColumn] = Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldValue;
        w.Invoice.Contains("sprk_vendororg").Should().BeTrue("the firm column was set directly");

        var result = await w.Service().AddAsync(Add(w, "fixed", 150m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.FirmMissing);
        result.Detail.Should().Be(AdjustmentCodes.AdjustFirmHeldDetail);
        w.CreateCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
    }

    // ── 095d-0 (EB-D-197): no adjustment - add or remove, rule-less or rule-cited - while the invoice has no firm, is held, or its Set-firm re-run is pending ──

    public enum GateState { NoFirm, HeldOwnColumn, HeldBySubmission, MarkerRerunPending, SubmissionRerunPending, UnknownOwnValue }

    private static void PutInGateState(World w, GateState state)
    {
        const string findingsKey = "sprk_findingsjson";
        switch (state)
        {
            case GateState.NoFirm:
                w.Invoice.Attributes.Remove("sprk_vendororg");
                break;
            case GateState.HeldOwnColumn:
                w.Invoice[InvoiceFirmHold.InvoiceHoldColumn] = InvoiceFirmHold.InvoiceHoldValue;
                break;
            case GateState.HeldBySubmission:
                w.Submissions.Add(new Entity("sprk_invoicesubmission", Guid.NewGuid())
                {
                    ["sprk_invoice"] = new EntityReference("sprk_invoice", w.InvoiceId),
                    ["sprk_outcomereasoncode"] = SubmissionReasonCodes.FirmMissing,
                    [findingsKey] = "{\"pipelineFindings\":[],\"lineFindings\":[]}",
                });
                break;
            case GateState.MarkerRerunPending:
                // The row Set firm leaves: the marker, plus the submission still storing the firm_missing reason beside the pending decision.
                w.Invoice[InvoiceFirmHold.InvoiceHoldColumn] = InvoiceFirmHold.InvoiceRerunPendingValue;
                w.Submissions.Add(new Entity("sprk_invoicesubmission", Guid.NewGuid())
                {
                    ["sprk_invoice"] = new EntityReference("sprk_invoice", w.InvoiceId),
                    ["sprk_outcomereasoncode"] = SubmissionReasonCodes.FirmMissing,
                    [findingsKey] = InvoiceFirmGateTests.FindingsWithAssignFirm(InvoiceAssignFirmService.RulesRerunPending, Firm),
                });
                break;
            case GateState.SubmissionRerunPending:
                w.Submissions.Add(new Entity("sprk_invoicesubmission", Guid.NewGuid())
                {
                    ["sprk_invoice"] = new EntityReference("sprk_invoice", w.InvoiceId),
                    [findingsKey] = InvoiceFirmGateTests.FindingsWithAssignFirm(InvoiceAssignFirmService.RulesRerunPending, Firm),
                });
                break;
            default:
                w.Invoice[InvoiceFirmHold.InvoiceHoldColumn] = "ebilling.submission.something_new";
                break;
        }
    }

    private static InvoiceFirmGateResult ExpectedGate(GateState state) => state switch
    {
        GateState.NoFirm => InvoiceFirmGateResult.NoFirm,
        GateState.MarkerRerunPending or GateState.SubmissionRerunPending => InvoiceFirmGateResult.RerunPending,
        _ => InvoiceFirmGateResult.HeldForFirm,
    };

    [Theory(DisplayName = "095d-0 must-fire (EB-D-197): an adjustment - rule-less or rule-cited - on an invoice with no firm, held for one, or with the Set-firm re-run pending is 409 ebilling.adjustment.firm_missing; nothing written, no re-index")]
    [InlineData(GateState.NoFirm, false)]
    [InlineData(GateState.NoFirm, true)]
    [InlineData(GateState.HeldOwnColumn, false)]
    [InlineData(GateState.HeldOwnColumn, true)]
    [InlineData(GateState.HeldBySubmission, false)]
    [InlineData(GateState.HeldBySubmission, true)]
    [InlineData(GateState.MarkerRerunPending, false)]
    [InlineData(GateState.MarkerRerunPending, true)]
    [InlineData(GateState.SubmissionRerunPending, false)]
    [InlineData(GateState.SubmissionRerunPending, true)]
    [InlineData(GateState.UnknownOwnValue, false)]
    [InlineData(GateState.UnknownOwnValue, true)]
    public async Task Add_WithoutAnOpenFirmGate_Is409_WritesNothing(GateState state, bool cited)
    {
        var w = new World();
        var rule = Rule();
        w.Candidates.Add(rule);
        PutInGateState(w, state);

        var result = await w.Service().AddAsync(cited ? Add(w, "percent", 10m, rule: rule.PolicyVersionId) : Add(w, "fixed", 150m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.FirmMissing);
        result.Code.Should().Be("ebilling.adjustment.firm_missing");
        result.Detail.Should().Be(AdjustmentCodes.AdjustFirmDetailFor(ExpectedGate(state)));
        w.CreateCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
        w.DeactivationCount.Should().Be(0);
        w.Queue.Sent.Should().BeEmpty();
        w.FirmsAsked.Should().BeEmpty();
        w.Invoice.Contains("sprk_approvedtotal").Should().BeFalse("the stored total is untouched");
    }

    [Theory(DisplayName = "095d-0 must-fire (EB-D-197): removing an adjustment on an invoice that is not open is 409 ebilling.adjustment.firm_missing; the row stays active, totals untouched")]
    [InlineData(GateState.NoFirm)]
    [InlineData(GateState.HeldOwnColumn)]
    [InlineData(GateState.MarkerRerunPending)]
    public async Task Remove_WithoutAnOpenFirmGate_Is409_ChangesNothing(GateState state)
    {
        var w = new World();
        var service = w.Service();
        var added = await service.AddAsync(Add(w, "percent", 10m), CancellationToken.None);
        added.Status.Should().Be(AdjustmentStatus.Applied);
        var totalsWrites = w.TotalsWriteCount;
        PutInGateState(w, state);

        var removed = await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, added.Adjustment!.LineId, Remover), CancellationToken.None);

        removed.Status.Should().Be(AdjustmentStatus.FirmMissing);
        removed.Code.Should().Be(AdjustmentCodes.FirmMissing);
        removed.Detail.Should().Be(AdjustmentCodes.AdjustFirmDetailFor(ExpectedGate(state)));
        w.DeactivationCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(totalsWrites);
        w.Row(added.Adjustment.LineId).GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(0, "still active");
        w.Stored("sprk_approvedtotal").Should().Be(910m);
    }

    [Fact(DisplayName = "095d-0 must-not-fire (EB-D-197): a firm, no hold and a Set-firm re-run 'completed' takes a rule-less and a cited adjustment and removes one")]
    public async Task OpenGate_TakesAnAdjustment_AndRemovesOne()
    {
        var w = new World();
        w.Submissions.Add(new Entity("sprk_invoicesubmission", Guid.NewGuid())
        {
            ["sprk_invoice"] = new EntityReference("sprk_invoice", w.InvoiceId),
            ["sprk_findingsjson"] = InvoiceFirmGateTests.FindingsWithAssignFirm(InvoiceAssignFirmService.RulesRerunCompleted, Firm),
        });
        var rule = Rule();
        w.Candidates.Add(rule);
        var service = w.Service();

        var plain = await service.AddAsync(Add(w, "fixed", 150m), CancellationToken.None);
        var cited = await service.AddAsync(Add(w, "percent", 10m, rule: rule.PolicyVersionId), CancellationToken.None);
        var removed = await service.RemoveAsync(new RemoveAdjustmentCommand(w.InvoiceId, plain.Adjustment!.LineId, Remover), CancellationToken.None);

        plain.Status.Should().Be(AdjustmentStatus.Applied);
        cited.Status.Should().Be(AdjustmentStatus.Applied);
        removed.Status.Should().Be(AdjustmentStatus.Applied);
    }

    [Fact(DisplayName = "095d-0 must-fire (EB-D-197): a fault reading the firm gate for an adjustment is Unavailable with nothing written (fail closed)")]
    public async Task Add_WhenTheFirmGateCannotBeRead_IsUnavailable()
    {
        var w = new World();
        w.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoicesubmission"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("dataverse"));

        var result = await w.Service().AddAsync(Add(w, "fixed", 150m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Unavailable);
        w.CreateCount.Should().Be(0);
        w.TotalsWriteCount.Should().Be(0);
    }

    [Fact(DisplayName = "095c-5 pass-2 must not fire: a rule-less adjustment on an ordinary firm invoice carries the invoice's firm on its line")]
    public async Task OrdinaryFirmInvoice_RuleLessAdjustment_TheLineCarriesTheFirm()
    {
        var w = new World();
        w.Invoice[Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldColumn] = null;

        var result = await w.Service().AddAsync(Add(w, "fixed", 150m), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.Row(result.Adjustment!.LineId).GetAttributeValue<EntityReference>("sprk_vendororg").Id.Should().Be(Firm);
    }

    [Fact(DisplayName = "095c-5 K2 must not fire: an ordinary firm invoice (hold column present and empty) lists its rules and takes a cited adjustment")]
    public async Task OrdinaryFirmInvoice_HoldColumnEmpty_ListsRules_AndTakesACitedAdjustment()
    {
        var w = new World();
        w.Invoice[Sprk.Bff.Api.Services.Finance.Submission.InvoiceFirmHold.InvoiceHoldColumn] = null;
        var rule = Rule();
        w.Candidates.Add(rule);

        (await w.Service().ListRulesAsync(w.InvoiceId, CancellationToken.None)).Status.Should().Be(AdjustmentStatus.Applied);
        var result = await w.Service().AddAsync(Add(w, "percent", 10m, rule: rule.PolicyVersionId), CancellationToken.None);

        result.Status.Should().Be(AdjustmentStatus.Applied);
        w.CreateCount.Should().Be(1);
    }
}
