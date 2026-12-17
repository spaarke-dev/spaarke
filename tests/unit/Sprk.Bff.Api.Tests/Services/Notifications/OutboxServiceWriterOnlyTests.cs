using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Notifications;

/// <summary>
/// See #4168 (must not fire): <c>sprk_notificationoutbox</c> is writer-only (<see cref="RecordTableRule.CreatedOnlyByItsWriter"/>), so every
/// generic create, update and delete path refuses it. Its one writer, <see cref="OutboxService"/>, still creates and dismisses rows: it writes
/// through <see cref="IGenericEntityService"/>, the app-only connection, which asks no generic refusal.
/// </summary>
public sealed class OutboxServiceWriterOnlyTests
{
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);

    [Fact(DisplayName = "#4168 (must not fire): OutboxService.WriteAsync still creates the row the generic paths refuse")]
    public async Task WriteAsync_StillCreatesTheRow_ThoughTheTableIsWriterOnly()
    {
        RecordTableRules.Find("sprk_notificationoutbox")!.CreatedOnlyByItsWriter.Should().BeTrue("the generic paths refuse the table");

        var recipient = Guid.NewGuid();
        var rowId = Guid.NewGuid();
        DataverseEntity? created = null;
        _entities
            .Setup(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()))
            .Callback<DataverseEntity, CancellationToken>((e, _) => created = e)
            .ReturnsAsync(rowId);

        var id = await Service().WriteAsync(recipient, NotificationKind.CommunicationArrived, new { kind = "communication-arrived" });

        id.Should().Be(rowId);
        created.Should().NotBeNull();
        created!.LogicalName.Should().Be("sprk_notificationoutbox");
        created.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("ownerid").Id.Should().Be(recipient);
        _entities.Verify(e => e.CreateAsync(It.IsAny<DataverseEntity>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "#4168 (must not fire): OutboxService.DismissAsync still stamps the row the generic update paths refuse")]
    public async Task DismissAsync_StillUpdatesTheRow_ThoughTheTableIsWriterOnly()
    {
        RecordTableRules.RefuseWriterOnlyTableUpdate("sprk_notificationoutbox").Should().NotBeNull("the generic update paths refuse the table");

        var rowId = Guid.NewGuid();
        _entities
            .Setup(e => e.UpdateAsync("sprk_notificationoutbox", rowId,
                It.Is<Dictionary<string, object>>(f => f.Count == 1 && f.ContainsKey("sprk_dismissed")), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await Service().DismissAsync(rowId);

        _entities.VerifyAll();
    }

    private OutboxService Service() => new(_entities.Object, NullLogger<OutboxService>.Instance);
}
