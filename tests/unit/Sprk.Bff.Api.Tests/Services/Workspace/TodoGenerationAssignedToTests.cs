// unified-access-control-r2 task 152 — server-generated to-dos name a PERSON (#1044 split agreed with
// word-add-in-r1), and the job runs as an IScheduledJob (ADR-052 §1 migration).
//
// Created By is the BFF application user for every to-do this job creates, so the people-targeting surface can only
// find the to-do through sprk_assignedto. Precedence (AssignedToDefaults): a supplied assignee is kept; else the
// TRIGGERING person's contact; else the regarding parent's responsible internal contact (sprk_assignedtointernal,
// then sprk_assignedattorney1); else blank + todo_unassigned. Never a team, never an email match.

using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Workspace;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Workspace;

[Trait("status", "task-152-uac-r2")]
public class TodoGenerationAssignedToTests
{
    private static readonly Guid MatterId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid EventId = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly Guid InvoiceId = Guid.Parse("33333333-0000-0000-0000-000000000003");
    private static readonly Guid InternalContact = Guid.Parse("44444444-0000-0000-0000-000000000004");
    private static readonly Guid AttorneyContact = Guid.Parse("55555555-0000-0000-0000-000000000005");
    private static readonly Guid TriggeringContact = Guid.Parse("66666666-0000-0000-0000-000000000006");
    private static readonly Guid SuppliedContact = Guid.Parse("77777777-0000-0000-0000-000000000007");
    private static readonly Guid JobIdentity = Guid.Parse("eeeeeeee-0000-0000-0000-00000000000e");
    private static readonly Guid PersonUser = Guid.Parse("eeeeeeee-0000-0000-0000-0000000000f1");

    private readonly Mock<IDataverseService> _dataverse = new(MockBehavior.Loose);
    private readonly Mock<IEventDataverseService> _events = new(MockBehavior.Loose);
    private readonly Mock<ICommunicationDataverseService> _comm = new(MockBehavior.Loose);
    private readonly CapturingLogger<TodoGenerationService> _logger = new();
    private readonly List<Entity> _created = new();
    private readonly Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble _ownership = new();

    public TodoGenerationAssignedToTests()
    {
        _comm.Setup(c => c.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((Entity?)null);
        _dataverse.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => _created.Add(e))
            .ReturnsAsync(Guid.NewGuid());
        // No duplicates exist (idempotency query returns nothing).
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        _events.Setup(e => e.QueryEventsAsync(
                It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(),
                It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<EventEntity>(), 0));
        // Task 202b: the identity the job runs as (WhoAmI), which Dataverse stamps in createdby of the rows it creates.
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(JobIdentity);
        // Rules 2 and 5 find nothing unless a test says so, so a pass's failure count is the rule under test's (task 202b).
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_matter" || q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        // Rule 4 (EB-D-278): no Pending approval portion and no stored approver unless a test says so.
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == ApprovalEntity), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == EligibleRelationship), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
    }

    private const string ApprovalEntity = "sprk_invoiceapproval";
    private const string EligibleRelationship = "sprk_invoiceapproval_eligibleapprover_contact";

    private TodoGenerationService CreateService(bool eventSourced = false, bool ebilling = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_dataverse.Object);
        services.AddSingleton(_events.Object);
        services.AddSingleton(_comm.Object);
        // Rule 4 reads the eBilling switch itself (EB-D-278).
        services.AddSingleton(Options.Create(new Sprk.Bff.Api.Configuration.EbillingOptions { Enabled = ebilling }));
        // Task 146 (merged after 152): every generated to-do's OWNER comes from the one resolver; the double owns it by
        // a fixed team so these tests stay about the person it is FOR (sprk_assignedto).
        services.AddSingleton<Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver>(_ownership);
        services.AddSingleton(new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);
        var svc = new TodoGenerationService(
            services.BuildServiceProvider(),
            _logger,
            Options.Create(new TodoGenerationOptions { EnableEventSourcedGeneration = eventSourced }));

        svc.SetDataverseForTest(_dataverse.Object, _events.Object); // B8: the internal seam, not reflection
        svc.SetRegardingBuilderForTest(new TodoRegardingBuilder(
            _comm.Object,
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            Mock.Of<ILogger<TodoRegardingBuilder>>()));
        svc.SetOwnershipResolverForTest(_ownership);
        return svc;
    }

    private void ParentHas(string entity, Guid id, Guid? internalContact, Guid? attorney)
    {
        var row = new Entity(entity, id);
        if (internalContact is { } i) row["sprk_assignedtointernal"] = new EntityReference("contact", i);
        if (attorney is { } a) row["sprk_assignedattorney1"] = new EntityReference("contact", a);
        _dataverse.Setup(d => d.RetrieveAsync(entity, id, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(row);
    }

    private static Guid? AssignedTo(Entity todo) =>
        todo.Contains("sprk_assignedto") && todo["sprk_assignedto"] is EntityReference r ? r.Id : null;

    // ── The precedence rule ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SuppliedAssignee_IsNeverOverwritten()
    {
        ParentHas("sprk_matter", MatterId, InternalContact, AttorneyContact);

        await CreateService().CreateTodoAsync("Budget Alert: X", "sprk_matter", MatterId, "X",
            assignedToContactId: SuppliedContact, triggeringContactId: TriggeringContact, ct: CancellationToken.None);

        AssignedTo(_created.Single()).Should().Be(SuppliedContact);
    }

    [Fact]
    public async Task TriggeringPerson_WinsOverTheParent()
    {
        ParentHas("sprk_matter", MatterId, InternalContact, AttorneyContact);

        await CreateService().CreateTodoAsync("Budget Alert: X", "sprk_matter", MatterId, "X",
            triggeringContactId: TriggeringContact, ct: CancellationToken.None);

        AssignedTo(_created.Single()).Should().Be(TriggeringContact);
    }

    [Fact]
    public async Task NoTriggeringPerson_ParentInternalContactThenAttorney()
    {
        ParentHas("sprk_matter", MatterId, internalContact: null, attorney: AttorneyContact);

        await CreateService().CreateTodoAsync("Budget Alert: X", "sprk_matter", MatterId, "X", ct: CancellationToken.None);

        AssignedTo(_created.Single()).Should().Be(AttorneyContact, "sprk_assignedtointernal is empty, so sprk_assignedattorney1");
    }

    [Fact]
    public async Task NobodyToName_LeftBlank_TodoUnassignedLogged_NoTeamNoEmail()
    {
        ParentHas("sprk_matter", MatterId, internalContact: null, attorney: null);

        await CreateService().CreateTodoAsync("Budget Alert: X", "sprk_matter", MatterId, "X", ct: CancellationToken.None);

        var todo = _created.Single();
        todo.Contains("sprk_assignedto").Should().BeFalse();
        todo.Attributes.Where(a => a.Key != "ownerid").Select(a => a.Value).OfType<EntityReference>()
            .Should().NotContain(r => r.LogicalName == "team", "a team is never named as the person a to-do is for");
        todo.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(
            Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble.DefaultTeamId,
            "the OWNER is the record's team (task 146) — a different column from the person it is for");
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("todo_unassigned"));
        _dataverse.Verify(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "contact"), It.IsAny<CancellationToken>()),
            Times.Never, "no email/name lookup of a contact");
    }

    // ── Each of the five rules ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Rule1_OverdueEvent_AssignsTheEventsResponsibleContact()
    {
        _events.Setup(e => e.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d == null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { new EventEntity { Id = EventId, Name = "Filing", StatusCode = EventStatusCode.Open, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(-3)) } }, 1));
        ParentHas("sprk_event", EventId, InternalContact, AttorneyContact);

        await CreateService(eventSourced: true).RunGenerationPassAsync(CancellationToken.None);

        AssignedTo(_created.Single(t => ((string)t["sprk_name"]).StartsWith("Overdue:"))).Should().Be(InternalContact);
    }

    [Fact]
    public async Task Rule2_BudgetAlert_AssignsTheMattersResponsibleContact()
    {
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_matter"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("sprk_matter", MatterId) { ["sprk_name"] = "Acme" } }));
        ParentHas("sprk_matter", MatterId, InternalContact, null);

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        AssignedTo(_created.Single(t => ((string)t["sprk_name"]).StartsWith("Budget Alert:"))).Should().Be(InternalContact);
    }

    [Fact]
    public async Task Rule3_Deadline_AssignsTheEventsResponsibleContact()
    {
        _events.Setup(e => e.QueryEventsAsync(It.IsAny<int?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.Is<DateTime?>(d => d != null), It.Is<DateTime?>(d => d != null), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<IReadOnlyCollection<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((new[] { new EventEntity { Id = EventId, Name = "Hearing", StatusCode = EventStatusCode.Open, DueDate = DateOnly.FromDateTime(DateTime.UtcNow.Date.AddDays(4)) } }, 1));
        ParentHas("sprk_event", EventId, null, AttorneyContact);

        await CreateService(eventSourced: true).RunGenerationPassAsync(CancellationToken.None);

        AssignedTo(_created.Single(t => ((string)t["sprk_name"]).StartsWith("Deadline:"))).Should().Be(AttorneyContact);
    }

    [Fact]
    public async Task Rule4_PendingInvoice_ParentWithoutResponsibleColumns_LeftBlankWhenNoCoreRecordStamped()
    {
        // sprk_invoice carries no responsible-contact columns; the rule defers to the core record FR-26 stamps on the
        // to-do. With no stamp (the inert core-ancestor fixture), nobody can be named: blank + todo_unassigned.
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("sprk_invoice", InvoiceId) { ["sprk_name"] = "INV-005" } }));

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        var todo = _created.Single(t => ((string)t["sprk_name"]).StartsWith("Invoice Pending:"));
        todo.Contains("sprk_assignedto").Should().BeFalse();
        _dataverse.Verify(d => d.RetrieveAsync("sprk_invoice", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never,
            "the invoice has no responsible columns to read");
        _logger.Entries.Should().Contain(e => e.Message.Contains("todo_unassigned"));
    }

    [Fact]
    public async Task Rule4_PendingInvoice_UsesTheStampedCoreMatter()
    {
        var todoWithStamp = new Entity("sprk_todo") { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId) };
        ParentHas("sprk_matter", MatterId, InternalContact, null);

        // The core-ancestor path in isolation: an invoice parent defers to the stamped core matter.
        var outcome = await Sprk.Bff.Api.Services.Dataverse.AssignedToDefaults.ApplyAsync(
            _dataverse.Object, todoWithStamp, triggeringContactId: null, "sprk_invoice", InvoiceId, _logger, CancellationToken.None);

        outcome.Should().Be(Sprk.Bff.Api.Services.Dataverse.AssignedToDefaults.Outcome.ParentResponsibleContact);
        AssignedTo(todoWithStamp).Should().Be(InternalContact);
    }

    // ── Rule 4 (ebilling-r1 EB-D-278, uac-r2 2026-12-08): eBilling switch, eligible approvers, dedup per invoice ──
    // In scope: the switch, one to-do per stored approver, the empty-set fallback, the (invoice, assignee) dedup in any
    // status, the owned-child path for a secure invoice, and a failed approver read creating nothing (the one fail-closed
    // branch the rule adds).

    private static readonly Guid SecondInvoiceId = Guid.Parse("33333333-0000-0000-0000-000000000013");
    private static readonly Guid PortionId = Guid.Parse("88888888-0000-0000-0000-000000000008");
    private static readonly Guid ApproverA = Guid.Parse("99999999-0000-0000-0000-00000000000a");
    private static readonly Guid ApproverB = Guid.Parse("99999999-0000-0000-0000-00000000000b");

    private void InvoicesUnderReview(params (Guid Id, string Name)[] invoices) =>
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(invoices.Select(i => new Entity("sprk_invoice", i.Id) { ["sprk_name"] = i.Name }).ToList()));

    /// <summary>
    /// The invoice's Pending portion and its stored approvers. The fakes answer only a query that asks for them: the
    /// portion only to a Pending-status query whose invoice In list holds the invoice, the approver rows only to an
    /// intersect query whose portion In list holds the portion, so a dropped or wrong condition loses the approvers.
    /// </summary>
    private void PendingPortionWithApprovers(Guid invoiceId, params Guid[] approvers)
    {
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == ApprovalEntity), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                AsksFor(q, "sprk_approvalstatus", ConditionOperator.Equal, 100000000) && AsksFor(q, "sprk_invoice", ConditionOperator.In, invoiceId)
                    ? new EntityCollection(new List<Entity>
                    {
                        new(ApprovalEntity, PortionId) { ["sprk_invoice"] = new EntityReference("sprk_invoice", invoiceId) },
                    })
                    : new EntityCollection());
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == EligibleRelationship), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                AsksFor(q, "sprk_invoiceapprovalid", ConditionOperator.In, PortionId)
                    ? new EntityCollection(approvers.Select(a => new Entity(EligibleRelationship, Guid.NewGuid())
                    {
                        ["sprk_invoiceapprovalid"] = PortionId,
                        ["contactid"] = a,
                    }).ToList())
                    : new EntityCollection());
    }

    private static bool AsksFor(QueryExpression q, string attribute, ConditionOperator op, object value) =>
        q.Criteria.Conditions.Any(c => c.AttributeName == attribute && c.Operator == op && c.Values.Contains(value));

    private List<Entity> InvoiceTodos() => _created.Where(t => ((string)t["sprk_name"]).StartsWith("Invoice Pending: ")).ToList();

    /// <summary>The to-do table as the job sees it: the rows created so far in this run, filtered by the query's conditions.</summary>
    private void TodoTableIsWhatWasCreated() =>
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                new EntityCollection(_created.Where(t => q.Criteria.Conditions.All(c => Holds(c, t))).ToList()));

    [Fact]
    public async Task Rule4_TwoInvoicesWithTheSameName_EachGetsATodo()
    {
        // The to-do table holds what this run created, so a title-keyed dedup would find the first invoice's to-do and
        // skip the second.
        InvoicesUnderReview((InvoiceId, "INV-100"), (SecondInvoiceId, "INV-100"));
        TodoTableIsWhatWasCreated();

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Select(t => t.GetAttributeValue<EntityReference>("sprk_regardinginvoice").Id)
            .Should().BeEquivalentTo(new[] { InvoiceId, SecondInvoiceId }, "the dedup key is the invoice, not the title");
    }

    [Fact]
    public async Task Rule4_PendingPortionWithTwoApprovers_OneTodoAssignedToEach()
    {
        InvoicesUnderReview((InvoiceId, "INV-200"));
        PendingPortionWithApprovers(InvoiceId, ApproverA, ApproverB);
        TodoTableIsWhatWasCreated();

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Select(AssignedTo).Should().BeEquivalentTo(new Guid?[] { ApproverA, ApproverB });
        InvoiceTodos().Should().OnlyContain(t => !t.Contains("sprk_createdbyperson"), "system work: no creator person");
    }

    // ── Rule 4 and MigrationGuard (data onboarding task 016, owner decision E-4, 2026-12-14) ───────────────────────────
    // sprk_invoice carries the sprk_importbatch lookup. An invoice of an unreleased batch is skipped before the approver read and
    // any to-do; a released one is handled as native. Where the lookup does not exist yet, the query leaves it out (tolerant).

    private static readonly Guid UnreleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e4001");
    private static readonly Guid ReleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e4002");

    private readonly List<QueryExpression> _invoiceQueries = new();

    private void InvoicesUnderReviewInBatches(params (Guid Id, string Name, Guid? Batch)[] invoices) =>
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => _invoiceQueries.Add(q))
            .ReturnsAsync(new EntityCollection(invoices.Select(i =>
            {
                var row = new Entity("sprk_invoice", i.Id) { ["sprk_name"] = i.Name };
                if (i.Batch is { } batch) row["sprk_importbatch"] = new EntityReference("sprk_importbatch", batch);
                return row;
            }).ToList()));

    [Fact]
    public async Task Rule4_AnInvoiceOfAnUnreleasedBatch_IsSkippedBeforeTheApproverReadAndAnyTodo()
    {
        _dataverse.WithBatch(UnreleasedBatch, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Verified);
        _dataverse.WithBatch(ReleasedBatch, Spaarke.Dataverse.Onboarding.ImportBatchStatus.Released);
        _dataverse.WithColumns("sprk_invoice", "sprk_importbatch");
        InvoicesUnderReviewInBatches((InvoiceId, "INV-E4-1", UnreleasedBatch), (SecondInvoiceId, "INV-E4-2", ReleasedBatch));
        var portionQueries = new List<QueryExpression>();
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == ApprovalEntity), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => portionQueries.Add(q))
            .ReturnsAsync(new EntityCollection());
        TodoTableIsWhatWasCreated();

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Select(t => t.GetAttributeValue<EntityReference>("sprk_regardinginvoice").Id)
            .Should().Equal(new[] { SecondInvoiceId }, "only the released invoice gets a to-do");
        portionQueries.Should().NotBeEmpty();
        portionQueries.Should().OnlyContain(q => !AsksFor(q, "sprk_invoice", ConditionOperator.In, InvoiceId),
            "a suppressed invoice is skipped before the approver read");
        _invoiceQueries.Should().OnlyContain(q => q.ColumnSet.Columns.Contains("sprk_importbatch"), "the rule reads the batch with the row");
        _logger.Entries.Should().Contain(e => e.Message.Contains("Rule 4") && e.Message.Contains(InvoiceId.ToString())
                                              && e.Message.Contains(Spaarke.Dataverse.Onboarding.MigrationGuard.ReasonUnreleasedBatch));
        _logger.Entries.Should().NotContain(e => e.Message.Contains("INV-E4-1") && e.Message.Contains("suppressed"), "ids and a code only");
    }

    [Fact]
    public async Task Rule4_WhereTheInvoiceBatchLookupIsAbsent_TheQueryLeavesItOut_AndEveryInvoiceIsHandled()
    {
        _dataverse.WithColumns("sprk_invoice"); // E-4's lookup not applied in this environment
        InvoicesUnderReviewInBatches((InvoiceId, "INV-E4-3", null));
        TodoTableIsWhatWasCreated();

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _invoiceQueries.Should().NotBeEmpty();
        _invoiceQueries.Should().OnlyContain(q => !q.ColumnSet.Columns.Contains("sprk_importbatch"),
            "selecting a column the table lacks fails the whole read");
        InvoiceTodos().Should().ContainSingle("the invoice reads as native");
    }

    [Fact]
    public async Task Rule4_ApproversOfTheInvoiceAfterTheFirstBatch_AreReadWithTheSecondBatch()
    {
        // 101 invoices: the approver read runs per batch of 100, and only the last invoice (alone in the second batch)
        // has a Pending portion with an approver.
        var invoices = Enumerable.Range(1, TodoGenerationService.ApproverReadBatchSize + 1)
            .Select(n => (Id: Guid.Parse($"33333333-0000-0000-0001-{n:D12}"), Name: $"INV-B{n}"))
            .ToArray();
        var last = invoices[^1].Id;
        InvoicesUnderReview(invoices);
        PendingPortionWithApprovers(last, ApproverA);
        var portionQueries = new List<QueryExpression>();
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == ApprovalEntity), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => portionQueries.Add(q))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                AsksFor(q, "sprk_approvalstatus", ConditionOperator.Equal, 100000000) && AsksFor(q, "sprk_invoice", ConditionOperator.In, last)
                    ? new EntityCollection(new List<Entity>
                    {
                        new(ApprovalEntity, PortionId) { ["sprk_invoice"] = new EntityReference("sprk_invoice", last) },
                    })
                    : new EntityCollection());

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        portionQueries.Select(q => q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_invoice").Values.Count)
            .Should().Equal(TodoGenerationService.ApproverReadBatchSize, 1);
        InvoiceTodos().Single(t => t.GetAttributeValue<EntityReference>("sprk_regardinginvoice").Id == last)
            .Should().Match<Entity>(t => AssignedTo(t) == ApproverA);
        InvoiceTodos().Should().HaveCount(invoices.Length, "every other invoice gets its one default-assignee to-do");
    }

    [Theory]
    [InlineData(2)]          // Completed
    [InlineData(659490002)]  // Dismissed
    public async Task Rule4_AnExistingTodoForTheSameInvoiceAndApprover_IsNotCreatedAgain(int existingStatus)
    {
        InvoicesUnderReview((InvoiceId, "INV-300"));
        PendingPortionWithApprovers(InvoiceId, ApproverA, ApproverB);
        var stored = new Entity("sprk_todo", Guid.NewGuid())
        {
            ["sprk_name"] = "Invoice Pending: INV-300",
            ["sprk_regardinginvoice"] = InvoiceId,
            ["sprk_assignedto"] = ApproverA,
            ["statuscode"] = existingStatus,
        };
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => q.Criteria.Conditions.All(c => Holds(c, stored))
                ? new EntityCollection(new List<Entity> { stored })
                : new EntityCollection());

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Select(AssignedTo).Should().Equal(new Guid?[] { ApproverB }, "approver A already has one, in any status");
    }

    [Fact]
    public async Task Rule4_NoStoredApprover_OneTodoWithTheDefaultAssignee_DedupIgnoresTheAssignee()
    {
        InvoicesUnderReview((InvoiceId, "INV-400"));
        var dedupQueries = new List<QueryExpression>();
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => dedupQueries.Add(q))
            .ReturnsAsync(new EntityCollection());

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Should().ContainSingle();
        AssignedTo(InvoiceTodos().Single()).Should().BeNull(
            "no approver is supplied: AssignedToDefaults decides, and with no stamped core record it names nobody");
        // TopCount 1 is the dedup; the paged one with the same lookup is task 202b's close read.
        var rule4Query = dedupQueries.Single(q => q.TopCount == 1 && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_regardinginvoice"));
        rule4Query.Criteria.Conditions.Select(c => c.AttributeName).Should().BeEquivalentTo(new[] { "sprk_regardinginvoice", "sprk_name" },
            "the fallback counts any Rule 4 to-do on the invoice; no assignee and no status condition");
    }

    [Fact]
    public async Task Rule4_EbillingOff_ReadsNoInvoiceAndCreatesNothing()
    {
        InvoicesUnderReview((InvoiceId, "INV-500"));

        await CreateService(ebilling: false).RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Should().BeEmpty();
        _dataverse.Verify(d => d.RetrieveMultipleAsync(
            It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice" || q.EntityName == ApprovalEntity || q.EntityName == EligibleRelationship
                || (q.EntityName == "sprk_todo" && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_regardinginvoice"))),
            It.IsAny<CancellationToken>()), Times.Never, "the switch is read before any Rule 4 query, the task 202b close read included");
        _dataverse.Verify(d => d.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()),
            Times.Never, "nothing is closed with eBilling off");
    }

    // ── Task 202b: closing the to-dos once the invoice leaves In Review ────────────────────────────────────────────

    private static readonly Guid ApprovedInvoiceId = Guid.Parse("33333333-0000-0000-0000-000000000023");
    private static readonly Guid PersonContact = Guid.Parse("99999999-0000-0000-0000-0000000000cc");
    private readonly List<(Guid Id, Dictionary<string, object> Fields)> _updates = new();

    /// <summary>
    /// The invoice table: a status read (an <c>sprk_invoiceid</c> In list) gets the rows in its list, with their state and
    /// status; the Rule 4 scan gets the rows still In Review.
    /// </summary>
    private void Invoices(params (Guid Id, int State, int Status)[] rows) =>
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "sprk_invoiceid" && c.Operator == ConditionOperator.In) is { } inList
                    ? new EntityCollection(rows.Where(r => inList.Values.Contains(r.Id)).Select(r => new Entity("sprk_invoice", r.Id)
                    {
                        ["statecode"] = new OptionSetValue(r.State),
                        ["statuscode"] = new OptionSetValue(r.Status),
                    }).ToList())
                    : new EntityCollection(rows.Where(r => r.State == 0 && r.Status == 1)
                        .Select(r => new Entity("sprk_invoice", r.Id) { ["sprk_name"] = "INV-" + r.Id.ToString()[^4..] }).ToList()));

    /// <summary>An open "Invoice Pending" to-do on <paramref name="invoiceId"/>; <paramref name="madeBy"/> marks a person-made one.</summary>
    private static Entity OpenInvoiceTodo(Guid invoiceId, Guid? madeBy = null, Guid? createdBy = null)
    {
        var todo = new Entity("sprk_todo", Guid.NewGuid())
        {
            ["sprk_name"] = "Invoice Pending: INV-1",
            ["sprk_regardinginvoice"] = new EntityReference("sprk_invoice", invoiceId),
            ["statecode"] = new OptionSetValue(0),
            ["createdby"] = new EntityReference("systemuser", createdBy ?? JobIdentity),
        };
        if (madeBy is { } person)
            todo["sprk_createdbyperson"] = new EntityReference("contact", person);
        return todo;
    }

    /// <summary>The stored to-dos, answered by the query's conditions; updates are captured.</summary>
    private void TodoTable(params Entity[] rows)
    {
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_todo"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                new EntityCollection(rows.Where(t => q.Criteria.Conditions.All(c => Holds(c, t))).ToList()));
        _dataverse.Setup(d => d.UpdateAsync("sprk_todo", It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object>, CancellationToken>((_, id, fields, _) => _updates.Add((id, fields)))
            .Returns(Task.CompletedTask);
    }

    private static int Value(Dictionary<string, object> fields, string column) => ((OptionSetValue)fields[column]).Value;

    [Theory]
    [InlineData(0, 659490000)] // Approved
    [InlineData(0, 659490001)] // Sent to AP
    [InlineData(1, 659490002)] // Paid
    [InlineData(1, 659490003)] // Rejected
    [InlineData(1, 659490004)] // Returned to Firm
    public async Task Rule4Close_InvoiceNoLongerInReview_TodoClosedWithStateAndStatusOnly(int state, int status)
    {
        var todo = OpenInvoiceTodo(ApprovedInvoiceId);
        Invoices((ApprovedInvoiceId, state, status));
        TodoTable(todo);

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        var update = _updates.Should().ContainSingle().Subject;
        update.Id.Should().Be(todo.Id);
        update.Fields.Keys.Should().BeEquivalentTo(new[] { "statecode", "statuscode" }, "a state change only: no owner, regarding or person");
        Value(update.Fields, "statecode").Should().Be(1);
        Value(update.Fields, "statuscode").Should().Be(TodoGenerationService.SettledInvoiceTodoStatusCode);
        failed.Should().Be(0);
    }

    [Theory]
    [InlineData(0, 1)]          // still In Review
    [InlineData(1, 659490005)]  // Superseded: the supersede undo can put it back In Review (review F1)
    public async Task Rule4Close_InvoiceInReviewOrSuperseded_TodoStaysOpen(int state, int status)
    {
        Invoices((InvoiceId, state, status));
        TodoTable(OpenInvoiceTodo(InvoiceId));

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Rule4Close_OnlyOpenRule4TodosAreClosed_NotAnAlreadyClosedOneOrAnotherRulesTodo()
    {
        var generated = OpenInvoiceTodo(ApprovedInvoiceId);
        var dismissed = OpenInvoiceTodo(ApprovedInvoiceId);
        dismissed["statecode"] = new OptionSetValue(1);
        dismissed["statuscode"] = new OptionSetValue(659490002);
        var otherRule = OpenInvoiceTodo(ApprovedInvoiceId);
        otherRule["sprk_name"] = "Budget Alert: INV-1";
        Invoices((ApprovedInvoiceId, 0, 659490000));
        TodoTable(generated, dismissed, otherRule);

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Select(u => u.Id).Should().Equal(new[] { generated.Id },
            "a dismissed to-do keeps its status, and a to-do without the Rule 4 title is not Rule 4's");
    }

    [Fact]
    public async Task Rule4Close_PersonMadeTodoOnTheSameInvoice_StaysOpen()
    {
        var generated = OpenInvoiceTodo(ApprovedInvoiceId);
        var own = OpenInvoiceTodo(ApprovedInvoiceId, madeBy: PersonContact);
        Invoices((ApprovedInvoiceId, 0, 659490000));
        TodoTable(generated, own);

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Select(u => u.Id).Should().Equal(new[] { generated.Id }, "a to-do with a maker is that person's own, never Rule 4's");
    }

    [Fact]
    public async Task Rule4Close_NativeFormTodoWithNoPersonColumn_CreatedByAPerson_StaysOpen()
    {
        // A to-do a person made in the model-driven form: the person column is empty, createdby is the person (uac-r2 gate on #3958).
        var generated = OpenInvoiceTodo(ApprovedInvoiceId);
        var nativeForm = OpenInvoiceTodo(ApprovedInvoiceId, createdBy: PersonUser);
        Invoices((ApprovedInvoiceId, 0, 659490000));
        TodoTable(generated, nativeForm);

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Select(u => u.Id).Should().Equal(new[] { generated.Id }, "only rows the job itself created are Rule 4's");
    }

    [Fact]
    public async Task Rule4Close_JobIdentityCannotBeRead_ClosesNothingAndCountsOneFailure()
    {
        Invoices((ApprovedInvoiceId, 0, 659490000));
        TodoTable(OpenInvoiceTodo(ApprovedInvoiceId));
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("WhoAmI failed"));

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Should().BeEmpty();
        failed.Should().Be(1);
    }

    [Fact]
    public async Task Rule4Close_InvoiceNotReturnedByTheRead_ClosesNothing()
    {
        // Deleted, or not readable: the status read does not return it.
        Invoices();
        TodoTable(OpenInvoiceTodo(ApprovedInvoiceId));

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Rule4Close_InvoiceStatusReadFaults_ClosesNothingAndCountsFailed()
    {
        TodoTable(OpenInvoiceTodo(ApprovedInvoiceId));
        // Only the status read (an id In list) faults; the in-review scan answers, so the count is the close step's alone.
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_invoiceid" && c.Operator == ConditionOperator.In)
                    ? throw new InvalidOperationException("read failed")
                    : new EntityCollection());

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Should().BeEmpty();
        failed.Should().Be(1, "the one invoice of the faulted batch");
    }

    [Fact]
    public async Task Rule4Close_InvoiceStatusReadCutOff_ClosesNothingForThatBatch()
    {
        TodoTable(OpenInvoiceTodo(ApprovedInvoiceId));
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_invoiceid" && c.Operator == ConditionOperator.In)
                    ? new EntityCollection(new List<Entity>
                    {
                        new("sprk_invoice", ApprovedInvoiceId) { ["statecode"] = new OptionSetValue(0), ["statuscode"] = new OptionSetValue(659490000) },
                    })
                    { MoreRecords = true }
                    : new EntityCollection());

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Should().BeEmpty("a cut-off status read is not answered from part of its rows");
        failed.Should().Be(1, "the one invoice of the cut-off batch");
    }

    [Fact]
    public async Task Rule4Close_ItsFailuresStillCount_WhenTheInReviewScanThenFaults()
    {
        var todo = OpenInvoiceTodo(ApprovedInvoiceId);
        TodoTable(todo);
        _dataverse.Setup(d => d.UpdateAsync("sprk_todo", todo.Id, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("update failed"));
        // The status read settles the invoice; the in-review scan (no id In list) faults.
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_invoiceid" && c.Operator == ConditionOperator.In)
                    ? new EntityCollection(new List<Entity>
                    {
                        new("sprk_invoice", ApprovedInvoiceId) { ["statecode"] = new OptionSetValue(1), ["statuscode"] = new OptionSetValue(659490002) },
                    })
                    : throw new InvalidOperationException("scan failed"));

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        failed.Should().Be(2, "the failed close and the failed scan (review F1: the close count was dropped)");
    }

    [Fact]
    public async Task Rule4Close_TheSecondBatchOfInvoices_IsStillClosedWhenTheFirstBatchReadFaults()
    {
        // 101 invoices with one to-do each: the first status read (100 invoices) faults, the second (1 invoice) answers.
        var invoices = Enumerable.Range(0, TodoGenerationService.ApproverReadBatchSize + 1)
            .Select(i => Guid.Parse($"33333333-0000-0000-0001-{i:D12}")).ToList();
        var last = invoices[^1];
        TodoTable(invoices.Select(i => OpenInvoiceTodo(i)).ToArray());
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_invoice"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                var inList = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "sprk_invoiceid" && c.Operator == ConditionOperator.In);
                if (inList is null)
                    return new EntityCollection();
                if (inList.Values.Count > 1)
                    throw new InvalidOperationException("first batch read failed");
                return new EntityCollection(new List<Entity>
                {
                    new("sprk_invoice", last) { ["statecode"] = new OptionSetValue(1), ["statuscode"] = new OptionSetValue(659490002) },
                });
            });

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Should().ContainSingle("only the second batch's invoice was read and is settled");
        failed.Should().Be(TodoGenerationService.ApproverReadBatchSize, "the faulted batch's invoices count as failed");
    }

    [Fact]
    public async Task Rule4Close_AFailedUpdate_CountsFailedAndTheNextTodoIsStillClosed()
    {
        var first = OpenInvoiceTodo(ApprovedInvoiceId);
        var second = OpenInvoiceTodo(ApprovedInvoiceId);
        Invoices((ApprovedInvoiceId, 1, 659490003));
        TodoTable(first, second);
        _dataverse.Setup(d => d.UpdateAsync("sprk_todo", first.Id, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("update failed"));

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        _updates.Select(u => u.Id).Should().Equal(new[] { second.Id });
        failed.Should().Be(1);
    }

    [Fact]
    public async Task Rule4_SecureInvoice_TodoOwnedByTheSecureTeamThroughTheInvoice()
    {
        var secureTeam = Guid.Parse("abababab-0000-0000-0000-0000000000ab");
        _ownership.TeamId = secureTeam;
        _ownership.IsSecureOwner = true;
        InvoicesUnderReview((InvoiceId, "INV-600"));
        PendingPortionWithApprovers(InvoiceId, ApproverA);

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Single().GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(secureTeam);
        _ownership.Requests.Should().Contain(r => r.Parents.Any(p => p.EntityLogicalName == "sprk_invoice" && p.RecordId == InvoiceId),
            "the owner is resolved over the invoice regarding (owned-child path), not set from the approver");
    }

    [Fact]
    public async Task Rule4_ApproverReadFails_CreatesNothingForThoseInvoices()
    {
        InvoicesUnderReview((InvoiceId, "INV-700"));
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == ApprovalEntity), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("read failed"));

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Should().BeEmpty("no fallback to the default person when the approvers could not be read");
        failed.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Rule4_ApproverReadCutOff_CreatesNothingForThoseInvoices()
    {
        // A result with more rows than it holds would be a partial set: the invoice must not look approver-less.
        InvoicesUnderReview((InvoiceId, "INV-710"));
        PendingPortionWithApprovers(InvoiceId, ApproverA);
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == EligibleRelationship), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity>
            {
                new(EligibleRelationship, Guid.NewGuid()) { ["sprk_invoiceapprovalid"] = PortionId, ["contactid"] = ApproverA },
            })
            { MoreRecords = true });

        var (_, _, failed) = await CreateService().RunGenerationPassAsync(CancellationToken.None);

        InvoiceTodos().Should().BeEmpty("a cut-off approver read fails the batch rather than handing the invoice to the default person");
        failed.Should().BeGreaterThan(0);
    }

    private static bool Holds(ConditionExpression c, Entity row)
    {
        var actual = !row.Contains(c.AttributeName) ? null
            : row[c.AttributeName] is EntityReference reference ? reference.Id.ToString()
            : row[c.AttributeName] is OptionSetValue option ? option.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : row[c.AttributeName]?.ToString();
        return c.Operator switch
        {
            ConditionOperator.Null => actual is null,
            ConditionOperator.NotNull => actual is not null,
            ConditionOperator.Equal => Equals(actual, c.Values[0]?.ToString()),
            ConditionOperator.BeginsWith => actual is not null && actual.StartsWith((string)c.Values[0], StringComparison.Ordinal),
            _ => throw new NotSupportedException($"Fake does not evaluate {c.Operator}"),
        };
    }

    [Fact]
    public async Task Rule5_AssignedTask_TheSourceEventsAssigneeIsTheTriggeringPerson()
    {
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity>
            {
                new("sprk_event", EventId)
                {
                    ["sprk_eventname"] = "Review NDA",
                    ["sprk_assignedto"] = new EntityReference("contact", TriggeringContact),
                },
            }));
        ParentHas("sprk_event", EventId, InternalContact, AttorneyContact);

        await CreateService().RunGenerationPassAsync(CancellationToken.None);

        AssignedTo(_created.Single(t => ((string)t["sprk_name"]).StartsWith("Assigned:"))).Should().Be(TriggeringContact);
    }

    // ── ADR-052 §1 migration: an IScheduledJob, not a timer ──────────────────────────────────────────────

    [Theory]
    [InlineData(24, 2, "0 2 * * *")]
    [InlineData(48, 5, "0 5 * * *")]
    [InlineData(6, 2, "0 2/6 * * *")]
    [InlineData(6, 8, "0 2/6 * * *")]
    public void BuildCronSchedule_CompilesTheOptions(int intervalHours, int startHour, string expected)
    {
        TodoGenerationService.BuildCronSchedule(new TodoGenerationOptions { IntervalHours = intervalHours, StartHourUtc = startHour })
            .Should().Be(expected);
        Cronos.CronExpression.Parse(expected); // a value the host (Cronos) accepts
    }

    [Fact]
    public async Task ExecuteAsync_RunsOnePass_AndReportsCreatedCount()
    {
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_matter"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("sprk_matter", MatterId) { ["sprk_name"] = "Acme" } }));
        ParentHas("sprk_matter", MatterId, InternalContact, null);

        var result = await CreateService().ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr", JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);

        result.Success.Should().BeTrue();
        result.ProcessedItems.Should().Be(1);
        result.ResultJson.Should().Contain("\"created\":1");
    }
}
