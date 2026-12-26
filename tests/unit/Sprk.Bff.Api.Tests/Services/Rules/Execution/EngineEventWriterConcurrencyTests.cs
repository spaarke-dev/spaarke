using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Data;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 404 (task 403 hand-off; task 305 review known limit): the engine route's conditional write ends in a defined
/// outcome when the row moves under it. A person's edit between the read and the write is a <see cref="EngineEventWriteOutcome.Conflict"/>; a
/// row deleted between them is <see cref="EngineEventWriteOutcome.NotFound"/>, never a fault the job retries. Any other failure still faults.
/// The rest of the writer's invariants are <c>tests/integration/data-mutation/Rules/EngineInvariantTests</c>.
/// </summary>
public sealed class EngineEventWriterConcurrencyTests
{
    private static readonly Guid Row = Guid.Parse("40400000-0000-4000-8000-0000000e0e01");
    private static readonly Guid App = Guid.Parse("40400000-0000-4000-8000-0000000e0e99");
    private static readonly Guid RunId = Guid.Parse("40400000-0000-4000-8000-0000000e0e7a");
    private const string Hash = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static readonly EngineRunRoute Route = new(EngineRunKind.Recalculation, RunId);
    private static readonly EngineEventStamp Stamp = new("US-TM-OA-RESPONSE", "2", "docketing/us/2027.Q1.1", Hash);

    /// <summary>Dataverse <c>ObjectDoesNotExist</c>.</summary>
    private const int ObjectDoesNotExist = unchecked((int)0x80040217);

    [Fact]
    public async Task ARowChangedBetweenTheReadAndTheWrite_IsAConflict_AndNothingIsWritten()
    {
        var result = await WriteWhenTheUpdateThrows(new DBConcurrencyException("changed"));

        result.Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        result.ReasonCode.Should().Be(EngineEventWriter.RowChangedCode);
        result.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task ARowDeletedBetweenTheReadAndTheWrite_IsNotFound_AndNothingIsWritten()
    {
        // The shape DataverseServiceClientImpl.UpdateIfRowVersionMatchesAsync throws: its InvalidOperationException around the SDK fault.
        var deleted = DataverseServiceClientImpl.MapConditionalUpdateFailure(EngineEventColumns.Table, Row, "42",
            new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = ObjectDoesNotExist, Message = "sprk_event With Id = x Does Not Exist" },
                new FaultReason("sprk_event With Id = x Does Not Exist")));

        var result = await WriteWhenTheUpdateThrows(deleted);

        result.Outcome.Should().Be(EngineEventWriteOutcome.NotFound);
        result.ReasonCode.Should().BeNull();
        result.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task AnyOtherWriteFailure_StillFaults()
    {
        var denied = DataverseServiceClientImpl.MapConditionalUpdateFailure(EngineEventColumns.Table, Row, "42",
            new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220), Message = "Principal user is missing privilege" },
                new FaultReason("Principal user is missing privilege")));

        var act = () => WriteWhenTheUpdateThrows(denied);

        await act.Should().ThrowAsync<InvalidOperationException>("only a deleted row is NotFound; a denied or transient write is a fault");
    }

    [Theory(DisplayName = "405n: an update that names the version it was decided on writes only to that version; another one is a conflict with nothing written and no second try; without one it is as before")]
    [InlineData("41", false)]
    [InlineData("42", true)]
    [InlineData(null, true)]
    public async Task AnExpectedVersion_DecidesTheWrite(string? expected, bool written)
    {
        var writes = new List<string>();
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([EngineRow()]));
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, Row, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string version, Dictionary<string, object> _, CancellationToken _) =>
            {
                writes.Add(version);
                return Task.CompletedTask;
            });
        var writer = new EngineEventWriter(dataverse.Object, FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance);

        var result = await writer.UpdateAsync(Route,
            new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30), ExpectedRowVersion = expected }, CancellationToken.None);

        writes.Should().Equal(written ? ["42"] : Array.Empty<string>());
        (result.Outcome, result.ReasonCode).Should().Be(written
            ? (EngineEventWriteOutcome.Written, null) : (EngineEventWriteOutcome.Conflict, EngineEventWriter.RowChangedCode));
    }

    [Theory(DisplayName = "405h with 405n must-fire: a write that names its version checks the old seal first, and stores the new seal with the date in the one conditional write")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnExpectedVersion_IsWrittenWithTheNewSeal_OrNotAtAll(bool verified)
    {
        var row = EngineRow();
        if (!verified)
            row[EngineEventColumns.ReleaseId] = "another-release";
        Dictionary<string, object>? written = null;
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection([row]));
        dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, Row, "42", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid _, string _, Dictionary<string, object> fields, CancellationToken _) => written = fields).Returns(Task.CompletedTask);
        var writer = new EngineEventWriter(dataverse.Object, FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance);

        var result = await writer.UpdateAsync(Route,
            new EngineEventUpdate(Row, Stamp) { BaseDate = new DateOnly(2027, 6, 30), ExpectedRowVersion = "42" }, CancellationToken.None);

        if (!verified)
        {
            (result.Outcome, result.ReasonCode).Should().Be((EngineEventWriteOutcome.Refused, Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused));
            written.Should().BeNull();
            return;
        }

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        written.Should().ContainKeys(EngineEventColumns.BaseDate, EngineEventColumns.EngineSeal);
        foreach (var (column, value) in written!)
            row[column] = value;
        EngineRowSeal.Verify(row, App).Verified.Should().NotBeNull("the stored seal is the one of the stored values");
    }

    private static async Task<EngineEventWriteResult> WriteWhenTheUpdateThrows(Exception failure)
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([EngineRow()]));
        dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, Row, "42", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);

        var writer = new EngineEventWriter(dataverse.Object, FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance);
        return await writer.UpdateAsync(Route, new EngineEventUpdate(Row, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) }, CancellationToken.None);
    }

    /// <summary>A stored engine Task: origin Engine, the four stamps, row version 42, no final due date (so the bar is written).</summary>
    private static Entity EngineRow()
    {
        var row = new Entity(EngineEventColumns.Table, Row)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = Stamp.RuleKey,
            [EngineEventColumns.RuleVersion] = Stamp.RuleVersion,
            [EngineEventColumns.ReleaseId] = Stamp.ReleaseId,
            [EngineEventColumns.ContentHash] = Stamp.ContentHash,
            [EngineTaskOrigin.CreatedByColumn] = new EntityReference("systemuser", App),
            ["versionnumber"] = 42L,
        };
        row.RowVersion = "42";
        return row.Sealed();
    }
}
