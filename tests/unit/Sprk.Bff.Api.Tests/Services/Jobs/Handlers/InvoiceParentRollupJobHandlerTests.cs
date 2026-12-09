using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Jobs.Handlers;

/// <summary>
/// <see cref="InvoiceParentRollupJobHandler"/> (ebilling-r1 task 203, owner 2026-12-09): an invoice change recalculates the stored finance
/// roll-up of the invoice's matter and project, so the Financials figures follow the invoice without a manual Refresh.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): which parents the job recalculates, that a deleted invoice completes, that the flag-off job reads nothing and that a
/// fault is retried (never success) decide whether the figures follow the invoice at all. The Dataverse boundary is a Moq double of
/// <see cref="IGenericEntityService"/>; the roll-up is <see cref="FinanceRollupService"/> with its two virtual entry points as the seam (ADR-010).
/// </remarks>
public sealed class InvoiceParentRollupJobHandlerTests
{
    private static readonly Guid InvoiceId = Guid.Parse("20300000-0000-4000-8000-000000000001");
    private static readonly Guid MatterId = Guid.Parse("20300000-0000-4000-8000-0000000000a1");
    private static readonly Guid ProjectId = Guid.Parse("20300000-0000-4000-8000-0000000000a2");

    private sealed class Harness
    {
        public Entity? InvoiceRow { get; set; }
        public Exception? ReadFault { get; set; }
        public Exception? MatterFault { get; set; }
        public Exception? ProjectFault { get; set; }
        public bool EbillingEnabled { get; set; } = true;
        public List<QueryExpression> Reads { get; } = [];
        public List<Guid> MatterCalls { get; } = [];
        public List<Guid> ProjectCalls { get; } = [];

        public InvoiceParentRollupJobHandler Build()
        {
            var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
            entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken _) =>
                {
                    Reads.Add(q);
                    return ReadFault is { } fault
                        ? throw fault
                        : Task.FromResult(new EntityCollection(InvoiceRow is null ? new List<Entity>() : new List<Entity> { InvoiceRow }));
                });

            var rollup = new Mock<FinanceRollupService>(
                new Mock<IDataverseService>().Object,
                new Mock<IFieldMappingDataverseService>().Object,
                new BillingDecisionRecorder(
                    new DecisionRecordWriterTests.Harness().Writer,
                    Mock.Of<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService>(),
                    NullLogger<BillingDecisionRecorder>.Instance),
                NullLogger<FinanceRollupService>.Instance);
            rollup.Setup(r => r.RecalculateMatterAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, CancellationToken _) =>
                {
                    MatterCalls.Add(id);
                    return MatterFault is { } fault ? throw fault : Task.FromResult(new RecalculateFinanceResponse());
                });
            rollup.Setup(r => r.RecalculateProjectAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, CancellationToken _) =>
                {
                    ProjectCalls.Add(id);
                    return ProjectFault is { } fault ? throw fault : Task.FromResult(new RecalculateFinanceResponse());
                });

            var ebilling = Mock.Of<IOptionsMonitor<EbillingOptions>>(m => m.CurrentValue == new EbillingOptions { Enabled = EbillingEnabled });
            return new InvoiceParentRollupJobHandler(entities.Object, rollup.Object, ebilling, NullLogger<InvoiceParentRollupJobHandler>.Instance);
        }
    }

    private static Entity Invoice(Guid? matter, Guid? project)
    {
        var invoice = new Entity("sprk_invoice", InvoiceId);
        if (matter is { } m)
        {
            invoice["sprk_matter"] = new EntityReference("sprk_matter", m);
        }

        if (project is { } p)
        {
            invoice["sprk_project"] = new EntityReference("sprk_project", p);
        }

        return invoice;
    }

    private static JobContract Job(string change = "v7") => InvoiceParentRollupJobHandler.BuildJob(InvoiceId, change, "corr-203");

    private static JobContract JobWithPayload(string? json) => new()
    {
        JobId = Guid.NewGuid(),
        JobType = InvoiceParentRollupJobHandler.JobTypeName,
        SubjectId = InvoiceId.ToString(),
        CorrelationId = "corr",
        IdempotencyKey = "k",
        Attempt = 1,
        MaxAttempts = 3,
        CreatedAt = DateTimeOffset.UtcNow,
        Payload = json is null ? null : JsonDocument.Parse(json),
    };

    // ── Which parents are recalculated ──

    [Fact(DisplayName = "203: an invoice on a matter recalculates that matter once and does not call the project entry point")]
    public async Task MatterInvoice_RecalculatesTheMatterOnly()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, null) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.MatterCalls.Should().Equal(MatterId);
        h.ProjectCalls.Should().BeEmpty();
        h.Reads.Should().ContainSingle().Which.EntityName.Should().Be("sprk_invoice");
    }

    [Fact(DisplayName = "203: an invoice on a project recalculates that project once and does not call the matter entry point")]
    public async Task ProjectInvoice_RecalculatesTheProjectOnly()
    {
        var h = new Harness { InvoiceRow = Invoice(null, ProjectId) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.ProjectCalls.Should().Equal(ProjectId);
        h.MatterCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "203: an invoice with both a matter and a project recalculates both, once each")]
    public async Task BothParents_AreRecalculatedOnceEach()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.MatterCalls.Should().Equal(MatterId);
        h.ProjectCalls.Should().Equal(ProjectId);
    }

    // ── Degrade by completing ──

    [Fact(DisplayName = "203: an invoice that is not found (deleted) completes successfully and recalculates nothing")]
    public async Task MissingInvoice_CompletesWithNothingDone()
    {
        var h = new Harness { InvoiceRow = null };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Reads.Should().ContainSingle();
        h.MatterCalls.Should().BeEmpty();
        h.ProjectCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "203 ADR-018: with Ebilling:Enabled off the job completes with nothing done - no read, no recalculation")]
    public async Task EbillingOff_CompletesWithNothingDone()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId), EbillingEnabled = false };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Reads.Should().BeEmpty();
        h.MatterCalls.Should().BeEmpty();
        h.ProjectCalls.Should().BeEmpty();
    }

    // ── Payloads ──

    [Theory(DisplayName = "203: an invalid payload (no, empty or malformed invoice id) is poisoned, not retried, and reads nothing")]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"InvoiceId\":\"00000000-0000-0000-0000-000000000000\",\"Change\":\"v1\"}")]
    [InlineData("{\"InvoiceId\":\"not-a-guid\"}")]
    public async Task InvalidPayload_IsPoisoned(string? json)
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId) };

        var outcome = await h.Build().ProcessAsync(JobWithPayload(json), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        h.Reads.Should().BeEmpty();
        h.MatterCalls.Should().BeEmpty();
        h.ProjectCalls.Should().BeEmpty();
    }

    // ── Faults are retried ──

    [Fact(DisplayName = "203: a fault in the invoice read is a retryable failure, not success, and recalculates nothing")]
    public async Task ReadFault_IsARetryableFailure()
    {
        var h = new Harness { ReadFault = new HttpRequestException("dataverse unavailable") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        h.MatterCalls.Should().BeEmpty();
        h.ProjectCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "203: a fault in the matter recalculation is a retryable failure, not success")]
    public async Task MatterRecalculationFault_IsARetryableFailure()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId), MatterFault = new InvalidOperationException("write failed") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Contain("write failed");
    }

    [Fact(DisplayName = "203: a fault in the project recalculation is a retryable failure after the matter was recalculated")]
    public async Task ProjectRecalculationFault_IsARetryableFailure()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId), ProjectFault = new InvalidOperationException("write failed") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        h.MatterCalls.Should().Equal(MatterId);
        h.ProjectCalls.Should().Equal(ProjectId);
    }

    // ── Enqueue keys ──

    [Fact(DisplayName = "203 ADR-004: the enqueue key is invoice-rollup-{invoiceId:N}-{change}; two changes never share a key, one change always does")]
    public void BuildJob_KeysCarryTheChange()
    {
        var approved = InvoiceParentRollupJobHandler.BuildJob(InvoiceId, "v7", null);
        var sentToAp = InvoiceParentRollupJobHandler.BuildJob(InvoiceId, "v9", null);
        var approvedAgain = InvoiceParentRollupJobHandler.BuildJob(InvoiceId, "v7", null);

        approved.IdempotencyKey.Should().Be($"invoice-rollup-{InvoiceId:N}-v7");
        sentToAp.IdempotencyKey.Should().Be($"invoice-rollup-{InvoiceId:N}-v9").And.NotBe(approved.IdempotencyKey);
        approvedAgain.IdempotencyKey.Should().Be(approved.IdempotencyKey);
        approved.JobType.Should().Be("InvoiceParentRollup");
        approved.SubjectId.Should().Be(InvoiceId.ToString());
        approved.Payload!.RootElement.GetProperty("InvoiceId").GetGuid().Should().Be(InvoiceId);
        approved.Payload.RootElement.GetProperty("Change").GetString().Should().Be("v7");
        approved.JobId.Should().NotBe(approvedAgain.JobId, "a job is a new message even when its key repeats");
    }

    [Fact(DisplayName = "203: BuildJob refuses an empty invoice id and a blank change")]
    public void BuildJob_RefusesEmptyInputs()
    {
        FluentActions.Invoking(() => InvoiceParentRollupJobHandler.BuildJob(Guid.Empty, "v1", null)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => InvoiceParentRollupJobHandler.BuildJob(InvoiceId, " ", null)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => InvoiceParentRollupJobHandler.BuildJob(InvoiceId, "", null)).Should().Throw<ArgumentException>();
    }

    // ── Registration ──

    [Fact(DisplayName = "203: FinanceModule registers the handler unconditionally - with DocumentIntelligence:Enabled OFF too (every invoice change queues this job, so a missing handler would dead-letter each one NoHandler)")]
    public void FinanceModule_RegistersTheHandler_WithTheFlagsOff()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DocumentIntelligence:Enabled"] = "false" })
            .Build();

        Sprk.Bff.Api.Infrastructure.DI.FinanceModule.AddFinanceModule(services, configuration);

        services.Should().ContainSingle(d =>
            d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(InvoiceParentRollupJobHandler) && d.Lifetime == ServiceLifetime.Scoped);
    }
}
