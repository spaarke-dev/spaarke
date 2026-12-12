using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
        public bool MatterPendingStale { get; set; }
        public bool ProjectPendingStale { get; set; }
        public bool EbillingEnabled { get; set; } = true;
        public List<QueryExpression> Reads { get; } = [];
        public List<Guid> MatterCalls { get; } = [];
        public List<Guid> ProjectCalls { get; } = [];

        /// <summary>The handler's logger, so a test can read what was logged (level, rendered state, exception object).</summary>
        public Mock<ILogger<InvoiceParentRollupJobHandler>> Log { get; } = new();

        /// <summary>Every log entry as (level, rendered message, exception object).</summary>
        public IEnumerable<(LogLevel Level, string Message, object? Exception)> LogEntries() =>
            Log.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log))
                .Select(i => ((LogLevel)i.Arguments[0], i.Arguments[2]?.ToString() ?? "", (object?)i.Arguments[3]));

        public InvoiceParentRollupJobHandler Build()
        {
            Log.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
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
                    return MatterFault is { } fault ? throw fault : Task.FromResult(new RecalculateFinanceResponse { PendingSpendUpdated = !MatterPendingStale });
                });
            rollup.Setup(r => r.RecalculateProjectAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid id, CancellationToken _) =>
                {
                    ProjectCalls.Add(id);
                    return ProjectFault is { } fault ? throw fault : Task.FromResult(new RecalculateFinanceResponse { PendingSpendUpdated = !ProjectPendingStale });
                });

            var ebilling = Mock.Of<IOptionsMonitor<EbillingOptions>>(m => m.CurrentValue == new EbillingOptions { Enabled = EbillingEnabled });
            return new InvoiceParentRollupJobHandler(entities.Object, rollup.Object, ebilling, Log.Object);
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

    [Fact(DisplayName = "203 ADR-015: a fault in the matter recalculation is a retryable failure whose message is the exception TYPE, never its text, and the project is still recalculated")]
    public async Task MatterRecalculationFault_IsARetryableFailure_WithoutTheMessage_AndTheProjectStillRuns()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId), MatterFault = new InvalidOperationException("write failed: 1234567.89") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(nameof(InvalidOperationException));
        h.MatterCalls.Should().Equal(MatterId);
        h.ProjectCalls.Should().Equal(new[] { ProjectId }, "a matter fault must not skip the project: the two parents are independent");
        h.LogEntries().Should().NotBeEmpty().And.OnlyContain(e => !e.Message.Contains("1234567.89") && !e.Message.Contains("write failed"));
        h.LogEntries().Should().OnlyContain(e => e.Exception == null, "no exception object is logged (its message can echo a money value)");
        h.LogEntries().Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains(nameof(InvalidOperationException)) && e.Message.Contains(MatterId.ToString()));
    }

    [Fact(DisplayName = "203: a fault in the project recalculation is a retryable failure after the matter was recalculated, and carries the type only")]
    public async Task ProjectRecalculationFault_IsARetryableFailure()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId), ProjectFault = new InvalidOperationException("write failed") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(nameof(InvalidOperationException));
        h.MatterCalls.Should().Equal(MatterId);
        h.ProjectCalls.Should().Equal(ProjectId);
    }

    [Fact(DisplayName = "203 (PR #4004 review): Pending Spend not updated on the matter is a retryable failure, not success, and the project still runs")]
    public async Task MatterPendingSpendNotUpdated_IsARetryableFailure()
    {
        var h = new Harness { InvoiceRow = Invoice(MatterId, ProjectId), MatterPendingStale = true };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "completing would leave a stale Pending Spend that no later change may correct");
        outcome.ErrorMessage.Should().Be(InvoiceParentRollupJobHandler.PendingSpendNotUpdated);
        h.MatterCalls.Should().Equal(MatterId);
        h.ProjectCalls.Should().Equal(ProjectId);
        h.LogEntries().Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(MatterId.ToString()));
    }

    [Fact(DisplayName = "203 (PR #4004 review): Pending Spend not updated on the project alone is a retryable failure")]
    public async Task ProjectPendingSpendNotUpdated_IsARetryableFailure()
    {
        var h = new Harness { InvoiceRow = Invoice(null, ProjectId), ProjectPendingStale = true };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(InvoiceParentRollupJobHandler.PendingSpendNotUpdated);
    }

    [Fact(DisplayName = "203: both recalculations faulting is one failure naming both exception types, and both were attempted")]
    public async Task BothRecalculationsFault_NameBothTypes()
    {
        var h = new Harness
        {
            InvoiceRow = Invoice(MatterId, ProjectId),
            MatterFault = new InvalidOperationException("matter secret"),
            ProjectFault = new TimeoutException("project secret"),
        };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be($"{nameof(InvalidOperationException)}, {nameof(TimeoutException)}");
        h.MatterCalls.Should().Equal(MatterId);
        h.ProjectCalls.Should().Equal(ProjectId);
        h.LogEntries().Should().OnlyContain(e => !e.Message.Contains("secret") && e.Exception == null);
    }

    [Fact(DisplayName = "203 ADR-015: a fault in the invoice read is a failure whose message is the exception type only, and nothing logged carries its text or object")]
    public async Task ReadFault_CarriesTheTypeOnly()
    {
        var h = new Harness { ReadFault = new HttpRequestException("dataverse said 9999999.99") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(nameof(HttpRequestException));
        h.LogEntries().Should().OnlyContain(e => !e.Message.Contains("9999999.99") && e.Exception == null);
    }

    // ── Scheduling ──

    [Fact(DisplayName = "203: EnqueueDelay is 60 s and ScheduleAsync schedules the job that long after the clock's now, never an immediate send")]
    public async Task ScheduleAsync_SchedulesTheJobAfterTheDelay()
    {
        var scheduled = new List<(JobContract Job, DateTimeOffset At)>();
        var jobs = new Mock<JobSubmissionService>(
            Options.Create(new ServiceBusOptions { QueueName = "q", CommunicationQueueName = "c" }),
            Mock.Of<ILogger<JobSubmissionService>>(),
            new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        jobs.Setup(j => j.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Callback<JobContract, DateTimeOffset, CancellationToken>((job, at, _) => scheduled.Add((job, at)))
            .Returns(Task.CompletedTask);
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.Parse("2026-12-09T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

        await InvoiceParentRollupJobHandler.ScheduleAsync(jobs.Object, InvoiceId, "v7", "corr-203", clock, CancellationToken.None);

        InvoiceParentRollupJobHandler.EnqueueDelay.Should().Be(TimeSpan.FromSeconds(60));
        var (job, at) = scheduled.Should().ContainSingle().Subject;
        at.Should().Be(clock.GetUtcNow() + TimeSpan.FromSeconds(60));
        job.IdempotencyKey.Should().Be($"invoice-rollup-{InvoiceId:N}-v7");
        job.CorrelationId.Should().Be("corr-203");
        jobs.Verify(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()), Times.Never);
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
