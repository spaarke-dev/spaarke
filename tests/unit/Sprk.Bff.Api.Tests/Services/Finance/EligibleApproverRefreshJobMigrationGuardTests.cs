using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// <see cref="EligibleApproverRefreshJob"/> and MigrationGuard (spaarke-data-onboarding-r1 task 016, owner decision E-4, 2026-12-14):
/// <c>sprk_invoice</c> carries the <c>sprk_importbatch</c> lookup, so an approval whose invoice is in an unreleased batch is skipped before
/// any resolve, stored-approver read or write; one of a released batch is refreshed as before. The invoice's lookup is selected only where
/// it exists (tolerant read: the job keeps working before task 012's invoice lookup is applied). The seam is the
/// <see cref="IGenericEntityService"/> the job, the real resolver and the real guard read through.
/// </summary>
public sealed class EligibleApproverRefreshJobMigrationGuardTests
{
    private static readonly Guid UnreleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e4101");
    private static readonly Guid ReleasedBatch = Guid.Parse("01600000-0000-4000-8000-0000000e4102");
    private static readonly Guid SuppressedApproval = Guid.Parse("01600000-0000-4000-8000-0000000a0001");
    private static readonly Guid ReleasedApproval = Guid.Parse("01600000-0000-4000-8000-0000000a0002");
    private static readonly Guid SuppressedMatter = Guid.Parse("01600000-0000-4000-8000-0000000c0001");
    private static readonly Guid ReleasedMatter = Guid.Parse("01600000-0000-4000-8000-0000000c0002");

    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Loose);
    private readonly CapturingLogger<EligibleApproverRefreshJob> _log = new();
    private readonly List<QueryExpression> _queries = new();
    private readonly List<IReadOnlyList<OrganizationRequest>> _transactions = new();

    // The invoice's matter lookup (the first of its core lookups) and its core table.
    private static readonly (string Column, string CoreEntity) MatterLookup =
        InvoiceFamilyCoreRecordGuard.CoreRecordLookups["sprk_invoice"].First(l => l.CoreEntity == "sprk_matter");

    public EligibleApproverRefreshJobMigrationGuardTests()
    {
        _entities.WithBatch(UnreleasedBatch, ImportBatchStatus.Loaded);
        _entities.WithBatch(ReleasedBatch, ImportBatchStatus.Released);
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => _queries.Add(q))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => q.EntityName == EligibleApproverResolver.ApprovalEntity
                ? new EntityCollection(new List<Entity> { Portion(SuppressedApproval, SuppressedMatter, UnreleasedBatch), Portion(ReleasedApproval, ReleasedMatter, ReleasedBatch) })
                : new EntityCollection());
        _entities
            .Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<OrganizationRequest>, CancellationToken>((r, _) => _transactions.Add(r))
            .Returns(Task.CompletedTask);
    }

    private static Entity Portion(Guid approvalId, Guid matterId, Guid batchId) => new(EligibleApproverResolver.ApprovalEntity, approvalId)
    {
        [EligibleApproverRefreshJob.InvoiceAlias + "." + MatterLookup.Column] =
            new AliasedValue("sprk_invoice", MatterLookup.Column, new EntityReference(MatterLookup.CoreEntity, matterId)),
        [EligibleApproverRefreshJob.InvoiceAlias + "." + MigrationGuard.ImportBatchColumn] =
            new AliasedValue("sprk_invoice", MigrationGuard.ImportBatchColumn, new EntityReference(ImportBatchStore.EntityName, batchId)),
    };

    private EligibleApproverRefreshJob Job()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_entities.Object);
        services.AddSingleton(new EligibleApproverResolver(
            _entities.Object, Mock.Of<IEbillingSettingsReader>(), NullLogger<EligibleApproverResolver>.Instance));
        services.AddSingleton(TestMigrationGuard.Over(_entities.Object));
        return new EligibleApproverRefreshJob(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new EbillingOptions { Enabled = true }),
            TimeProvider.System,
            _log);
    }

    private static JobRunContext Context() => new(Guid.NewGuid(), "corr", JobRunTrigger.Scheduled, new Dictionary<string, object>());

    private bool ReadsFor(Guid id) => _queries.Any(q => q.EntityName != EligibleApproverResolver.ApprovalEntity
                                                        && q.Criteria.Conditions.Any(c => c.Values.Contains(id)));

    private bool WritesFor(Guid approvalId) => _transactions.SelectMany(t => t).Any(r =>
        r is UpdateRequest u && u.Target.Id == approvalId
        || r is AssociateRequest a && a.Target.Id == approvalId
        || r is DisassociateRequest d && d.Target.Id == approvalId);

    [Fact]
    public async Task AnApprovalWhoseInvoiceIsInAnUnreleasedBatch_IsSkippedBeforeAnyResolveOrWrite()
    {
        _entities.WithColumns("sprk_invoice", MigrationGuard.ImportBatchColumn);

        var result = await Job().ExecuteAsync(Context(), CancellationToken.None);

        result.Success.Should().BeTrue();
        ReadsFor(SuppressedMatter).Should().BeFalse("the suppressed invoice's core record is not resolved");
        ReadsFor(SuppressedApproval).Should().BeFalse("its stored approvers are not read");
        WritesFor(SuppressedApproval).Should().BeFalse("nothing is written for it");
        ReadsFor(ReleasedMatter).Should().BeTrue("an approval of a released batch is refreshed as before");
        WritesFor(ReleasedApproval).Should().BeTrue("its never-stamped portion is stamped");
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty("suppressed").GetInt32().Should().Be(1);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Information && e.Message.Contains(SuppressedApproval.ToString())
                                           && e.Message.Contains(MigrationGuard.ReasonUnreleasedBatch));
        _queries.First(q => q.EntityName == EligibleApproverResolver.ApprovalEntity).LinkEntities.Single().Columns.Columns
            .Should().Contain(MigrationGuard.ImportBatchColumn, "the invoice's batch is read with the portion");
    }

    [Fact]
    public async Task AnApprovalWhoseInvoiceIsInAReleasedBatch_IsReadAndProcessed_NothingIsSuppressed()
    {
        // Positive control: only a released approval exists, so a guard that suppressed everything would fail here.
        _entities.WithColumns("sprk_invoice", MigrationGuard.ImportBatchColumn);
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => _queries.Add(q))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => q.EntityName == EligibleApproverResolver.ApprovalEntity
                ? new EntityCollection(new List<Entity> { Portion(ReleasedApproval, ReleasedMatter, ReleasedBatch) })
                : new EntityCollection());

        var result = await Job().ExecuteAsync(Context(), CancellationToken.None);

        result.Success.Should().BeTrue();
        ReadsFor(ReleasedMatter).Should().BeTrue("the released approval's core record is resolved");
        WritesFor(ReleasedApproval).Should().BeTrue("its never-stamped portion is stamped");
        var counts = JsonDocument.Parse(result.ResultJson!).RootElement;
        counts.GetProperty("examined").GetInt32().Should().Be(1);
        counts.GetProperty("suppressed").GetInt32().Should().Be(0);
        _log.Entries.Should().NotContain(e => e.Message.Contains(ReleasedApproval.ToString()), "nothing is logged as skipped for it");
    }

    [Fact]
    public async Task WhereTheInvoiceBatchLookupIsAbsent_ThePortionQueryLeavesItOut()
    {
        _entities.WithColumns("sprk_invoice"); // E-4's lookup not applied in this environment

        var result = await Job().ExecuteAsync(Context(), CancellationToken.None);

        result.Success.Should().BeTrue();
        _queries.First(q => q.EntityName == EligibleApproverResolver.ApprovalEntity).LinkEntities.Single().Columns.Columns
            .Should().NotContain(MigrationGuard.ImportBatchColumn, "selecting a column the table lacks fails the whole read");
    }
}
