using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Data;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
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

    [Theory(DisplayName = "405ap: the sentence on an open Task is written only at the version the caller read, to a proven open Task of a renewal period, by an evaluation; the write holds the description alone")]
    [InlineData("nothing", "Written", null)]
    [InlineData("said already", "Written", null)]
    [InlineData("another version", "Conflict", EngineEventWriter.RowChangedCode)]
    [InlineData("changed during the write", "Conflict", EngineEventWriter.RowChangedCode)]
    [InlineData("deleted before the read", "NotFound", null)]
    [InlineData("deleted during the write", "NotFound", null)]
    [InlineData("closed", "Refused", EngineEventWriter.NotOpenWorkCode)]
    [InlineData("inactive", "Refused", EngineEventWriter.NotOpenWorkCode)]
    [InlineData("still held", "Refused", EngineEventWriter.NotOpenWorkCode)]
    [InlineData("not proven", "Refused", "rules.exec.seal_refused")]
    [InlineData("another right", "Refused", EngineEventWriter.MatchKeyChangedCode)]
    [InlineData("no room", "Refused", EngineEventWriter.DescriptionFullCode)]
    [InlineData("a do-not-pay record", "Refused", EngineEventWriter.InvalidEventCode)]
    [InlineData("another route", "Refused", EngineEventWriter.HeldPlanRouteCode)]
    public async Task TheSentence_IsWrittenOnlyToWhatWasRead(string kind, string outcome, string? code)
    {
        var (action, right) = (Guid.NewGuid(), Guid.NewGuid());
        var member = kind == "a do-not-pay record" ? "period:3/do-not-pay" : "period:3/due";
        var row = EngineRow();
        row[EngineEventColumns.MemberKey] = member;
        row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, action);
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right);
        row[CreateTaskHandler.TypeCodeColumn] = "PAT.RENEWAL.PAY";
        row[EventStateColumns.StateCode] = new OptionSetValue(kind == "inactive" ? 1 : 0);
        row[EventStateColumns.StatusCode] = new OptionSetValue(kind == "closed" ? EventStatusCode.Completed : EventStatusCode.Open);
        row[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)(kind == "still held" ? EngineConfirmationState.Pending : EngineConfirmationState.AutoCreated));
        var stored = kind switch
        {
            "said already" => InstructionWalk.NotAppliedText,
            "no room" => new string('x', PlanExecutor.DescriptionMaxLength),
            _ => "a note",
        };
        row[PlanExecutor.DescriptionColumn] = stored;
        row.Sealed();
        if (kind == "not proven")
            row[EngineEventColumns.ReleaseId] = "another-release";
        var writes = new List<Dictionary<string, object>>();
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(kind == "deleted before the read" ? [] : [row]));
        dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, Row, "42", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (kind == "changed during the write")
                    return Task.FromException(new DBConcurrencyException("changed"));
                if (kind == "deleted during the write")
                {
                    return Task.FromException(DataverseServiceClientImpl.MapConditionalUpdateFailure(EngineEventColumns.Table, Row, "42", new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = ObjectDoesNotExist, Message = "sprk_event With Id = x Does Not Exist" }, new FaultReason("sprk_event With Id = x Does Not Exist"))));
                }

                writes.Add(fields);
                return Task.CompletedTask;
            });
        var writer = new EngineEventWriter(dataverse.Object, FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance);

        var result = await writer.SetNotAppliedTextAsync(
            kind == "another route" ? Route : new EngineRunRoute(EngineRunKind.Evaluation, RunId),
            new EngineEventNotAppliedText(Row, Stamp.RuleKey, action, kind == "another right" ? Guid.NewGuid() : right, member, kind == "another version" ? "41" : "42", Applies: true), CancellationToken.None);

        (result.Outcome.ToString(), result.ReasonCode).Should().Be((outcome, code));
        if (kind == "nothing")
            writes.Should().ContainSingle().Which.Should().Equal(new Dictionary<string, object> { [PlanExecutor.DescriptionColumn] = InstructionWalk.NotAppliedText + Environment.NewLine + "a note" });
        else
            writes.Should().BeEmpty();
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
