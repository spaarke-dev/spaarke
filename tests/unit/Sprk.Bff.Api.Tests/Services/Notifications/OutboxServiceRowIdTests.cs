using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Notifications;

/// <summary>
/// spaarke-rules-engine-r1 task 407a (main-session ruling P3): <see cref="OutboxService.WriteAsync{TEnvelope}"/> takes an optional
/// caller-supplied row id, so a producer that must not write twice (the rules engine's Notify outcome) creates under a deterministic id and
/// reads a second create's duplicate-key fault (<see cref="OutboxService.IsDuplicateRow"/>) as "already written". Without an id the row id is
/// the store's, as before.
/// </summary>
public sealed class OutboxServiceRowIdTests
{
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);

    [Fact(DisplayName = "407a (P3): a caller-supplied row id is the created row's id")]
    public async Task ASuppliedRowId_IsTheCreatedRowsId()
    {
        var rowId = Guid.NewGuid();
        Entity? created = null;
        _entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => created = e)
            .ReturnsAsync(rowId);

        var id = await Service().WriteAsync(Guid.NewGuid(), NotificationKind.RulesNotice, new { kind = "rules-notice" }, rowId: rowId);

        id.Should().Be(rowId);
        created!.Id.Should().Be(rowId);
    }

    [Fact(DisplayName = "407a (P3, must not fire): without a row id the store assigns it, as before")]
    public async Task NoRowId_TheStoreAssignsIt()
    {
        Entity? created = null;
        _entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => created = e)
            .ReturnsAsync(Guid.NewGuid());

        await Service().WriteAsync(Guid.NewGuid(), NotificationKind.Suggestion, new { kind = "suggestion" });

        created!.Id.Should().Be(Guid.Empty);
    }

    [Fact(DisplayName = "407a (P3): an empty row id is refused, never sent as 'let the store choose'")]
    public async Task AnEmptyRowId_IsRefused()
    {
        var act = () => Service().WriteAsync(Guid.NewGuid(), NotificationKind.RulesNotice, new { kind = "rules-notice" }, rowId: Guid.Empty);

        await act.Should().ThrowAsync<ArgumentException>();
        _entities.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "407a (P3): IsDuplicateRow reads the duplicate-key fault (0x80040237) anywhere in the chain, and nothing else")]
    public void IsDuplicateRow_ReadsTheDuplicateKeyFault()
    {
        var duplicate = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, new FaultReason("duplicate"));
        var ownerRead = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040299) }, new FaultReason("owner"));

        OutboxService.IsDuplicateRow(duplicate).Should().BeTrue();
        OutboxService.IsDuplicateRow(new InvalidOperationException("wrapped", duplicate)).Should().BeTrue();
        OutboxService.IsDuplicateRow(ownerRead).Should().BeFalse();
        OutboxService.IsDuplicateRow(new TimeoutException()).Should().BeFalse();
        OutboxService.IsDuplicateRow(null).Should().BeFalse();
    }

    private OutboxService Service() => new(_entities.Object, NullLogger<OutboxService>.Instance);
}
