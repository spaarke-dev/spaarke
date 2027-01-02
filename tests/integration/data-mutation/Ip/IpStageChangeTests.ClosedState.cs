using System.Reflection;
using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a stage change into, out of or within Closed for a routine reason writes the right and ONE Decision Record that names the person, in
/// one transaction by the writer identity; the application writes nothing. The same stage with the same reason writes nothing. The writer is the real
/// <see cref="DecisionRecordWriter"/> over <see cref="DecisionRecordWriterTests.Harness"/>'s Dataverse doubles.
/// </summary>
public partial class IpStageChangeTests
{
    private const string TransactionSent = "[writer transaction]";
    private const int VersionMoved = unchecked((int)0x80060882), RecordIdTaken = unchecked((int)0x80040237), OtherFault = unchecked((int)0x80040265);
    private static readonly Guid OtherClosedStage = Guid.Parse("a0230000-0000-4000-8000-0000000000e6");

    private readonly DecisionRecordWriterTests.Harness _h = new();
    private readonly FakeTimeProvider _writerClock = new(Now);
    private DecisionRecordWriter _records = null!;

    /// <summary>The transactions that were sent; the right's update of each that committed is in <see cref="_writes"/> too.</summary>
    private readonly List<ExecuteTransactionRequest> _recorded = [];

    /// <summary>What answers the writer's look for a record: unless a test says otherwise, none is stored.</summary>
    private Func<QueryExpression, CancellationToken, Task<EntityCollection>> _recordRead = (_, _) => Task.FromResult(new EntityCollection());
    private readonly List<QueryExpression> _recordReads = [];

    private void TheWriterRecordsTheClosedState()
    {
        _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                DecisionRecordWriterTests.SecureOwner with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        IpReinstatementTests.FiledUnder(_h, RightId, Family);
        // An after-create step that does not finish leaves one line in the writer's log, so each run of it is counted.
        _records = IpReinstatementTests.WriterOver(_h, AfterCreateSteps.Of(AfterCreateSteps.Fails), _writerClock);
        _h.Entities.Setup(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken token) =>
            {
                _recordReads.Add(query);
                return _recordRead(query, token);
            });
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Returns((OrganizationRequest sent, CancellationToken _) =>
            {
                var transaction = Sent(sent);
                var right = transaction.Requests.OfType<UpdateRequest>().Single().Target;
                var fields = right.Attributes.ToDictionary(a => a.Key, a => a.Value ?? DBNull.Value);
                IsOfClosed(fields).Should().BeTrue("the writer identity writes only a change into, out of or within Closed");
                _writes.Add((right.LogicalName, right.Id, right.RowVersion, fields));
                return Task.FromResult<OrganizationResponse>(new ExecuteTransactionResponse());
            });
    }

    private ExecuteTransactionRequest Sent(OrganizationRequest request)
    {
        var transaction = (ExecuteTransactionRequest)request;
        _caller.Reads.Add(TransactionSent);
        _recorded.Add(transaction);
        return transaction;
    }

    private bool IsOfClosed(IReadOnlyDictionary<string, object> fields) =>
        Equals(StoredRight["sprk_lifecycle"], Closed) || fields["sprk_lifecycle"] is OptionSetValue { Value: (int)Closed };

    private static FaultException<OrganizationServiceFault> Fault(int code) => new(new OrganizationServiceFault { ErrorCode = code }, "Test fault");

    /// <summary>The transaction is sent, <paramref name="then"/> sees it, and it gives <paramref name="fault"/>.</summary>
    private void TheTransactionFaults(Exception fault, Action<ExecuteTransactionRequest>? then = null) =>
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Returns((OrganizationRequest sent, CancellationToken _) =>
            {
                var transaction = Sent(sent);
                then?.Invoke(transaction);
                return Task.FromException<OrganizationResponse>(fault);
            });

    private static Entity CreateOf(ExecuteTransactionRequest transaction) => transaction.Requests.OfType<CreateRequest>().Single().Target;

    /// <summary>The record as Dataverse holds it, created by the writer and changed by <paramref name="change"/>: a look finds it when each condition holds on it.</summary>
    private void IsStored(Entity created, Action<Entity>? change = null)
    {
        var row = new Entity(created.LogicalName, created.Id);
        foreach (var (column, value) in created.Attributes.Where(a => a.Value is not null))
            row[column] = value;
        row["createdby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        change?.Invoke(row);
        _recordRead = (query, _) => Task.FromResult(new EntityCollection(query.Criteria.Conditions.All(c =>
        {
            var held = c.AttributeName == "sprk_decisionrecordid" ? row.Id : row.Contains(c.AttributeName) ? row[c.AttributeName] : null;
            return c.Operator == ConditionOperator.Null ? held is null : c.Values.Single().Equals(held is EntityReference reference ? reference.Id : held);
        }) ? [row] : []));
    }

    /// <summary>The one record of the one change, created in the transaction that holds the right's update and nothing else, and naming the caller.</summary>
    private Entity RecordOfTheChange()
    {
        var transaction = _recorded.Should().ContainSingle().Subject;
        transaction.Requests.Should().HaveCount(2);
        var update = transaction.Requests[0].Should().BeOfType<UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.Attributes.Keys.Should().BeEquivalentTo(IpStageChange.NonRoutineCloseColumns);
        update.Target.GetAttributeValue<EntityReference>(IpKeyChangePerson.Column).Should().Be(Ref("systemuser", ActingUser));
        var record = transaction.Requests[1].Should().BeOfType<CreateRequest>().Subject.Target;
        record.LogicalName.Should().Be("sprk_decisionrecord");
        record.Id.Should().Be(DecisionRecordWriter.DecisionRecordIdOf(IpRightStateDecisionKey.IdOf(RightId, update.Target.RowVersion)));
        record.GetAttributeValue<EntityReference>("sprk_regardingipright").Should().Be(Ref("sprk_ipright", RightId));
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Should().Be(Ref("systemuser", ActingUser));
        record.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(ActingUser);
        _h.Created.Should().BeEmpty("the record is created only inside the transaction");
        return record;
    }

    private void NothingIsWritten()
    {
        _writes.Should().BeEmpty();
        _recorded.Should().BeEmpty("a refused change is not sent");
        _h.Created.Should().BeEmpty();
    }

    private static object CloseFor(Guid reason, Guid? stage = null) =>
        new { sprk_stageid = (stage ?? ClosedStage).ToString("D"), sprk_closedreasonid = reason.ToString("D") };

    private const string ACloseOfAPlannedRight = "a close of a Planned right", ACloseOfAnActiveRight = "a close of an active right",
        ToAnActiveStage = "a reopening to an active stage", ToPlanned = "a reopening to Planned",
        AnotherReason = "another reason", AnotherClosingStage = "another closing stage, the same reason";

    /// <summary>The right is stored where <paramref name="change"/> starts, and its request is returned.</summary>
    private object TheChange(string change)
    {
        Stage(OtherClosedStage, "CONVERTED", Closed, Unspecified, 659490005);
        switch (change)
        {
            case ACloseOfAPlannedRight: return CloseFor(NotFiled);
            case ACloseOfAnActiveRight: StoredAt(Granted, InForce); return CloseFor(NationalPhaseFiled);
            case ToAnActiveStage: StoredClosedAs(NotFiled); return To(Granted);
            case ToPlanned: StoredClosedAs(NotFiled); return To(Draft);
            case AnotherReason: StoredClosedAs(NotFiled); return CloseFor(NationalPhaseFiled);
            case AnotherClosingStage: StoredClosedAs(NotFiled); return CloseFor(NotFiled, OtherClosedStage);
            default: throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    // =====================================================================================
    // One change, one record with the person
    // =====================================================================================

    [Theory]
    [InlineData(ACloseOfAPlannedRight, "ip-right-closed", null, "NOT_FILED", "CLOSED", Closed)]
    [InlineData(ACloseOfAnActiveRight, "ip-right-closed", null, "NATIONAL_PHASE_FILED", "CLOSED", Closed)]
    [InlineData(ToAnActiveStage, "ip-right-reopened", "NOT_FILED", null, "GRANTED", InForce)]
    [InlineData(ToPlanned, "ip-right-reopened", "NOT_FILED", null, "DRAFT", Planned)]
    [InlineData(AnotherReason, "ip-right-closed", "NOT_FILED", "NATIONAL_PHASE_FILED", "CLOSED", Closed)]
    [InlineData(AnotherClosingStage, "ip-right-closed", "NOT_FILED", "NOT_FILED", "CONVERTED", Closed)]
    public async Task ClosedState_EachChange_WritesTheRightAndOneRecordWithThePerson_InOneTransaction(
        string change, string code, string? before, string? after, string stage, long lifecycle)
    {
        (await Change(TheChange(change))).Should().BeOfType<NoContent>();

        Choice(Written(), "sprk_lifecycle").Should().Be(lifecycle);
        var record = RecordOfTheChange();
        record.GetAttributeValue<string>("sprk_actioncode").Should().Be(code);
        record.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Routine);
        var facts = JsonDocument.Parse(record.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts");
        var expected = new Dictionary<string, string?> { ["rightId"] = RightId.ToString("D"), ["closedReasonBefore"] = before, ["stage"] = stage };
        if (after is not null)
            expected["closedReason"] = after;
        facts.EnumerateObject().ToDictionary(f => f.Name, f => f.Value.GetString()).Should().BeEquivalentTo(expected);
        _caller.Reads.Should().NotContain(ApplicationWrote);
        _caller.Reads.IndexOf(ProbeAsked).Should().BeInRange(0, _caller.Reads.IndexOf(TransactionSent), "the caller's access is asked before the write");
    }

    [Fact]
    public async Task ClosedState_ARightClosedWithNoReason_Reopens_WithARecordWhoseReasonBeforeIsEmpty()
    {
        StoredAt(ClosedStage, Closed);

        (await Change(To(Granted))).Should().BeOfType<NoContent>();

        JsonDocument.Parse(RecordOfTheChange().GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts")
            .GetProperty("closedReasonBefore").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedState_TheSameStageAndReasonAgain_Is204_AndWritesNothing(bool wired)
    {
        StoredClosedAs(NotFiled);

        (await Change(CloseFor(NotFiled), wired)).Should().BeOfType<NoContent>();

        _asked.Should().ContainSingle("the caller's access is still asked first");
        NothingIsWritten();
    }

    [Fact]
    public async Task ClosedState_AMoveThatNeverTouchesClosed_IsTheApplicationsWrite_WithNoRecord()
    {
        (await Change(To(Filed))).Should().BeOfType<NoContent>();

        Written();
        _caller.Reads.Should().Contain(ApplicationWrote).And.NotContain(TransactionSent);
        _recorded.Should().BeEmpty();
    }

    // =====================================================================================
    // Refused before any write
    // =====================================================================================

    [Fact]
    public async Task ClosedState_AReopeningToApprovedToFile_Is400_AndNothingIsWritten()
    {
        StoredClosedAs(NotFiled);

        Problem(await Change(To(ApprovedToFile)), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid)
            .ProblemDetails.Detail.Should().Be("Reopen the right to another stage first, then approve it.");

        NothingIsWritten();
    }

    [Theory]
    [InlineData(ACloseOfAPlannedRight, "a close for this reason")]
    [InlineData(ACloseOfAnActiveRight, "a close for this reason")]
    [InlineData(AnotherReason, "a close for this reason")]
    [InlineData(ToAnActiveStage, "a reopening")]
    [InlineData(ToPlanned, "a reopening")]
    public async Task ClosedState_WithAnApprovalColumnInTheSameRequest_Is400_AndNothingIsWritten(string change, string named)
    {
        var body = JsonSerializer.SerializeToNode(TheChange(change))!.AsObject();
        foreach (var (column, value) in new[]
                 {
                     ("sprk_approvedtofileon", "2026-12-01"), ("sprk_approvedbyuserid", OtherUser.ToString("D")), ("sprk_approvedbycontactid", ClientContact.ToString("D")),
                 })
        {
            var request = body.DeepClone().AsObject();
            request[column] = value;
            Problem(await Change(request), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid).ProblemDetails.Detail.Should().Be(
                $"Nothing was changed: {named} does not change the filing approval; send the approval in a separate change.");
        }

        NothingIsWritten();
    }

    public static TheoryData<string, string> RefusalsOfEachChange()
    {
        var data = new TheoryData<string, string>();
        foreach (var change in new[] { ACloseOfAPlannedRight, ACloseOfAnActiveRight, ToAnActiveStage, ToPlanned, AnotherReason, AnotherClosingStage })
        {
            foreach (var refusal in new[] { "no Write on the right", "the rights are not known", "no AppendTo on the stage", "the right is not read" })
                data.Add(change, refusal);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RefusalsOfEachChange))]
    public async Task ClosedState_TheCallersChecks_AnswerAsForEveryMove_AndNothingIsWritten(string change, string refusal)
    {
        var request = TheChange(change);
        var (status, code) = (StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
        switch (refusal)
        {
            case "no Write on the right": _rightsOnRight = AccessRights.Read | AccessRights.Append; break;
            case "the rights are not known":
                _rightsOnRight = null;
                (status, code) = (StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);
                break;
            case "no AppendTo on the stage": _caller.NoAppendToPrivilege.Add("sprk_ipstage_ref"); break;
            default:
                _caller.Rows.Remove(RightPath);
                (status, code) = (StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
                break;
        }

        Problem(await Change(request), status, code);

        NothingIsWritten();
    }

    [Theory]
    [InlineData(ACloseOfAPlannedRight, "no writer", "close")]
    [InlineData(ToAnActiveStage, "no writer", "reopening")]
    [InlineData(ToPlanned, "no writer", "reopening")]
    [InlineData(AnotherReason, "no writer", "close")]
    [InlineData(ACloseOfAPlannedRight, "the writer does not answer", "close")]
    [InlineData(ToAnActiveStage, "the writer does not answer", "reopening")]
    [InlineData(ACloseOfAPlannedRight, "the record's owner is refused", "close")]
    [InlineData(ToAnActiveStage, "the right is under no family", "reopening")]
    public async Task ClosedState_ThatCannotBeRecorded_Is500CheckFailed_AndNothingIsWritten(string change, string why, string named)
    {
        switch (why)
        {
            case "the writer does not answer": _h.WhoAmIFault = new TimeoutException("scripted"); break;
            case "the record's owner is refused":
                _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureOwnerTeamUnresolved, "scripted"));
                break;
            case "the right is under no family": _h.Rows.Clear(); break;
        }

        Problem(await Change(TheChange(change), wired: why != "no writer"), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be($"The {named} could not be recorded as a Decision, so nothing was changed.");

        NothingIsWritten();
    }

    /// <summary>The application's write takes no such change, whatever its caller decided.</summary>
    [Theory]
    [InlineData("into Closed")]
    [InlineData("out of Closed")]
    [InlineData("within Closed")]
    public async Task ClosedState_TheApplicationsWrite_RefusesAChangeIntoOutOfOrWithinClosed_BeforeItWrites(string change)
    {
        var (from, to) = change switch { "into Closed" => (Planned, Closed), "out of Closed" => (Closed, InForce), _ => (Closed, Closed) };

        (await TheApplicationsWrite(from, to).Should().ThrowAsync<InvalidOperationException>()).WithMessage("*written with its Decision Record*");
        _writes.Should().BeEmpty();
        _caller.Reads.Should().BeEmpty();

        await TheApplicationsWrite(Planned, Pending).Should().NotThrowAsync("the pair: any other change is written");
        _writes.Should().ContainSingle();
    }

    /// <summary>WriteStageAsync itself: its checked write can be made only inside the class, so it is made here by reflection.</summary>
    private Func<Task> TheApplicationsWrite(long from, long to)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        object Make(string type, params object[] arguments) =>
            typeof(IpStageChange).GetNestedType(type, any)!.GetConstructors(any).Single(c => c.GetParameters().Length == arguments.Length).Invoke(arguments);

        var stored = new IpKeyFieldChange.StoredRow(default, 7, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["sprk_lifecycle"] = from }, []);
        var fields = new Dictionary<string, object> { ["sprk_lifecycle"] = new OptionSetValue((int)to) };
        var write = Make("CheckedWrite", Make("CallerOnRight", RightId, ActingUser, stored), fields);
        var member = typeof(IpStageChange).GetMethod("WriteStageAsync", any)!;
        return () => (Task)member.Invoke(null, [write, _appOnly.Object, TimeProvider.System, _log, "trace", CancellationToken.None])!;
    }

    // =====================================================================================
    // The transaction gives a fault: this change's own record decides
    // =====================================================================================

    private static Exception FaultOf(string fault) => fault switch
    {
        "the version moved" => Fault(VersionMoved),
        "the record id is taken" => Fault(RecordIdTaken),
        "no answer" => new TimeoutException("scripted fault text"),
        "a fault that names no request" => Fault(OtherFault),
        _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null),
    };

    public static TheoryData<string, string> EachFaultOfACloseAndAReopening()
    {
        var data = new TheoryData<string, string>();
        foreach (var change in new[] { ACloseOfAPlannedRight, ToAnActiveStage })
        {
            foreach (var fault in new[] { "the version moved", "the record id is taken", "no answer", "a fault that names no request" })
                data.Add(change, fault);
        }

        return data;
    }

    private const string StampStep = "core-ancestor stamp";

    /// <summary>A change with each thing that follows a save wired: the creating Action's raise and the reopen signal.</summary>
    private async Task<IResult> Followed(object request, CancellationToken ct = default)
    {
        GatewayAnswers(new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, "test.enqueued"));
        var raiser = RaiserForStage();
        return await IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(request), _caller, _appOnly.Object, Access, _reopenLog, "trace-closed",
            ct, new FixedClock(Now), _records, new IpStageChange.ConfirmedRaise(() => raiser, RaiseToken), () => _reopenGateway.Object);
    }

    /// <summary>What follows a saved change ran once each (a reopening to an active stage is raised too), or, for a change that is not saved, not at all.</summary>
    private void FollowedOnce(string change, bool saved = true)
    {
        var recordId = CreateOf(_recorded.Should().ContainSingle().Subject).Id;
        var times = saved ? 1 : 0;
        _h.Log.Entries.Count(e => e.Message.Contains(StampStep) && e.Message.Contains(recordId.ToString())).Should().Be(times);
        _h.Org.Verify(o => o.RetrieveAsync("sprk_decisionrecord", recordId, It.IsAny<ColumnSet>(), It.IsAny<CancellationToken>()),
            Times.Exactly(times), "the secure record's owner is read back");
        _h.Log.Entries.Count(e => e.Message.Contains($"Decision Record {recordId} written with the ")).Should().Be(times);
        _reopenLog.Messages.Count(m => m.Contains("moved to stage") && m.Contains(ActingUser.ToString("D"))).Should().Be(times);
        var raises = saved && change == ToAnActiveStage ? 1 : 0;
        _raiseActions.Should().HaveCount(raises);
        _raiseEngine.Calls.Should().HaveCount(raises);
        _reopens.Should().HaveCount(raises);
    }

    [Theory]
    [InlineData(ACloseOfAPlannedRight)]
    [InlineData(ACloseOfAnActiveRight)]
    [InlineData(AnotherReason)]
    [InlineData(ToAnActiveStage)]
    [InlineData(ToPlanned)]
    public async Task ClosedState_WhatFollowsASavedChange_RunsOnce_AndNoRecordIsLookedFor(string change)
    {
        (await Followed(TheChange(change))).Should().BeOfType<NoContent>();

        FollowedOnce(change);
        _recordReads.Should().BeEmpty();
        _h.Log.Entries.Should().NotContain(e => e.Level == LogLevel.Error || e.Message.Contains(IpProcessingJobStore.LandedAfterFaultCode));
        ReopenErrors.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(EachFaultOfACloseAndAReopening))]
    public async Task ClosedState_AFaultOfAChangeThatIsStored_Is204_AndWhatFollowsRunsOnce_InThisRequest(string change, string fault)
    {
        var request = TheChange(change);
        TheTransactionFaults(FaultOf(fault), sent =>
        {
            IsStored(CreateOf(sent));
            StoredRight["versionnumber"] = Version + 1;
        });

        (await Followed(request)).Should().BeOfType<NoContent>();

        FollowedOnce(change);
        _recordReads.Should().ContainSingle();
        _h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(IpProcessingJobStore.LandedAfterFaultCode)).Which.Level.Should().Be(LogLevel.Warning);
        _h.Log.Entries.Should().NotContain(e => e.Level == LogLevel.Error || e.EventId == DecisionRecordEvents.WriteRefused, "a stored change is no failure of the writer");
        ReopenErrors.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(EachFaultOfACloseAndAReopening))]
    public async Task ClosedState_AFaultOfAChangeThatIsNotStored_IsRefused_AndNothingFollows(string change, string fault)
    {
        var request = TheChange(change);
        var refused = fault is "the version moved" or "the record id is taken";
        TheTransactionFaults(FaultOf(fault), _ =>
        {
            if (refused)
                StoredRight["versionnumber"] = Version + 1;
        });

        var result = await Followed(request);

        Problem(result, refused ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError,
            refused ? IpErrorCodes.ChangeConflict : IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(refused
            ? "The record changed while this change was being checked, so nothing was changed. Reload it and try again."
            : NotConfirmedDetail);
        FollowedOnce(change, saved: false);
        _recordReads.Should().ContainSingle();
        _h.Log.Entries.Count(e => e.EventId == DecisionRecordEvents.WriteRefused).Should().Be(1, "one line per refusal");
        _h.Log.Entries.Should().NotContain(e => e.Message.Contains("fault text"));
        _reopenLog.Messages.Should().NotContain(m => m.Contains("fault text"));
    }

    [Theory]
    [MemberData(nameof(EachFaultOfACloseAndAReopening))]
    public async Task ClosedState_WhenNeitherTheRecordNorTheRightCanBeRead_Is500NotConfirmed_AndOnlyAReopeningIsSignalled(string change, string fault)
    {
        var request = TheChange(change);
        TheTransactionFaults(FaultOf(fault), _ =>
        {
            _recordRead = (_, _) => Task.FromException<EntityCollection>(new TimeoutException("scripted"));
            _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("scripted"));
        });

        Problem(await Followed(request), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(NotConfirmedDetail);

        _reopens.Should().HaveCount(change == ToAnActiveStage ? 1 : 0);
        _raiseActions.Should().BeEmpty();
        _h.Log.Entries.Should().NotContain(e => e.Message.Contains(StampStep) || e.Message.Contains(" written with the "));
        _h.Log.Entries.Count(e => e.EventId == DecisionRecordEvents.WriteRefused).Should().Be(1);
        _reopenLog.Messages.Should().NotContain(m => m.Contains("moved to stage"));
    }

    /// <summary>A reopening to Planned is no raise, also when its outcome is not known.</summary>
    [Fact]
    public async Task ClosedState_AReopeningToPlanned_WithNoKnownOutcome_IsNotSignalled()
    {
        TheTransactionFaults(FaultOf("no answer"));
        _recordRead = (_, _) => Task.FromException<EntityCollection>(new TimeoutException("scripted"));

        Problem(await Followed(TheChange(ToPlanned)), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed);

        _reopens.Should().BeEmpty();
    }

    [Fact]
    public async Task ClosedState_ALookThatDoesNotEnd_Is500NotConfirmed_AfterItsTimeLimit()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TheTransactionFaults(FaultOf("no answer"));
        _recordRead = (_, _) =>
        {
            asked.SetResult();
            return new TaskCompletionSource<EntityCollection>().Task;
        };

        var running = Change(CloseFor(NotFiled));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _writerClock.Advance(IpProcessingJobStore.MaxLandingRead - TimeSpan.FromSeconds(1));
        running.IsCompleted.Should().BeFalse();
        _writerClock.Advance(TimeSpan.FromSeconds(1));

        Problem(await running.WaitAsync(TimeSpan.FromSeconds(30)), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed);
    }

    /// <summary>Two requests on one version have one record id: a stored record counts only when it is this change's own.</summary>
    [Theory]
    [InlineData("another person")]
    [InlineData("another action")]
    [InlineData("another closed reason")]
    [InlineData("created by somebody else")]
    public async Task ClosedState_ARecordThatIsNotThisChanges_Is409_AndNothingFollows(string held)
    {
        TheTransactionFaults(Fault(RecordIdTaken), sent =>
        {
            IsStored(CreateOf(sent), row =>
            {
                switch (held)
                {
                    case "another person": row["sprk_confirmedby"] = Ref("systemuser", OtherUser); break;
                    case "another action": row["sprk_actioncode"] = DecisionActionCatalog.IpRightReopenedCode; break;
                    case "another closed reason":
                        row["sprk_factsnapshot"] = row.GetAttributeValue<string>("sprk_factsnapshot").Replace("NOT_FILED", "NATIONAL_PHASE_FILED");
                        break;
                    default: row["createdby"] = Ref("systemuser", OtherUser); break;
                }
            });
            StoredRight["versionnumber"] = Version + 1;
        });

        Problem(await Followed(CloseFor(NotFiled)), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        FollowedOnce(ACloseOfAPlannedRight, saved: false);
    }

    [Theory]
    [InlineData(ACloseOfAPlannedRight, "close")]
    [InlineData(ToAnActiveStage, "reopening")]
    public async Task ClosedState_ATakenRecordId_WithTheRightUnchanged_Is500CloseBlockedByExistingRecord(string change, string named)
    {
        TheTransactionFaults(Fault(RecordIdTaken));

        Problem(await Change(TheChange(change)), StatusCodes.Status500InternalServerError, IpErrorCodes.CloseBlockedByExistingRecord)
            .ProblemDetails.Detail.Should().Be(
                $"An existing Decision Record blocks this {named}, so nothing was changed. Retrying will not help: ask an administrator to resolve it.");
    }

    [Theory]
    [InlineData(ACloseOfAPlannedRight, 0, "close")]
    [InlineData(ACloseOfAPlannedRight, 1, "close")]
    [InlineData(ToAnActiveStage, 1, "reopening")]
    public async Task ClosedState_AFaultThatNamesTheRefusedRequest_Is500CheckFailed_WithNoLook_AndNothingFollows(string change, int index, string named)
    {
        var request = TheChange(change);
        TheTransactionFaults(new FaultException<OrganizationServiceFault>(
            new ExecuteTransactionFault { ErrorCode = OtherFault, FaultedRequestIndex = index }, "Test fault"));

        Problem(await Followed(request), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be($"The {named} could not be recorded as a Decision, so nothing was changed.");

        _recordReads.Should().BeEmpty();
        FollowedOnce(change, saved: false);
    }

    [Theory]
    [InlineData(ACloseOfAPlannedRight)]
    [InlineData(ToAnActiveStage)]
    public async Task ClosedState_ACallerWhoDisconnectsDuringTheTransaction_StopsNeitherItNorWhatFollows(string change)
    {
        using var request = new CancellationTokenSource();
        var body = TheChange(change);
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Returns((OrganizationRequest sent, CancellationToken token) =>
            {
                Sent(sent);
                request.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult<OrganizationResponse>(new ExecuteTransactionResponse());
            });

        (await Followed(body, request.Token)).Should().BeOfType<NoContent>();

        FollowedOnce(change);
    }

    [Fact]
    public async Task ClosedState_ACloseAndAReopeningAfterIt_LeaveOneRecordEach()
    {
        (await Change(CloseFor(NotFiled))).Should().BeOfType<NoContent>();
        StoredClosedAs(NotFiled);
        StoredRight["versionnumber"] = Version + 1;
        (await Change(To(Granted))).Should().BeOfType<NoContent>();

        _recorded.Select(t => CreateOf(t).GetAttributeValue<string>("sprk_actioncode")).Should().Equal("ip-right-closed", "ip-right-reopened");
        _recorded.Select(t => CreateOf(t).Id).Should().OnlyHaveUniqueItems();
        _writes.Select(w => w.Version).Should().Equal("7", "8");
    }
}
