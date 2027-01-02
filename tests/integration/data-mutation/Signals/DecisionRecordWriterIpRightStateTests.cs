using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// spaarke-ip-module-r1: the Decision Record of a routine close or a reopening (<see cref="DecisionRecordWriter.BuildIpRightStateDecisionAsync"/>) and its two
/// commit entries. Each is as strict as the non-routine close's and takes one direction only, whatever its caller checked. What the stage route makes of
/// them is in <c>IpStageChangeTests.ClosedState.cs</c>. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class DecisionRecordWriterIpRightStateTests
{
    private static readonly Guid RightId = Guid.Parse("064d4000-0000-4000-8000-0000000000a1");
    private static readonly Guid Family = Guid.Parse("064d4000-0000-4000-8000-0000000000f1");
    private static readonly Guid Person = Guid.Parse("064d4000-0000-4000-8000-0000000000e1");
    private static readonly IpClosedReasonRef NotFiled = new(Guid.Parse("064d4000-0000-4000-8000-0000000000c1"), "NOT_FILED");
    private static readonly IpClosedReasonRef Expired = new(Guid.Parse("064d4000-0000-4000-8000-0000000000c2"), "EXPIRED");
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private const string Version = "1234567";
    private const int Planned = 659490000, Active = 659490002, Closed = 659490003;

    private readonly DecisionRecordWriterTests.Harness _h = new();
    private readonly DecisionRecordWriter _writer;

    public DecisionRecordWriterIpRightStateTests()
    {
        IpReinstatementTests.FiledUnder(_h, RightId, Family);
        _writer = IpReinstatementTests.WriterOver(_h);
    }

    private static IpRightStateDecisionRequest Close(IpClosedReasonRef? before = null) =>
        new(RightId, Version, before, NotFiled, Guid.NewGuid(), "CLOSED", Person, Now);

    private static IpRightStateDecisionRequest Reopening(IpClosedReasonRef? before) =>
        new(RightId, Version, before, null, Guid.NewGuid(), "GRANTED", Person, Now);

    private static UpdateRequest Update(int lifecycle, IpClosedReasonRef? reason) => new()
    {
        Target = new Entity("sprk_ipright", RightId)
        {
            RowVersion = Version,
            ["sprk_stageid"] = new EntityReference("sprk_ipstage_ref", Guid.NewGuid()),
            ["sprk_lifecycle"] = new OptionSetValue(lifecycle),
            ["sprk_closedreasonid"] = reason is null ? null : new EntityReference("sprk_ipclosedreason_ref", reason.Id),
        },
        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
    };

    private static UpdateRequest Closing => Update(Closed, NotFiled);

    private static UpdateRequest Opening => Update(Active, null);

    private async Task Refused(Func<Task> act, string? because = null)
    {
        var refusal = (await act.Should().ThrowAsync<DecisionRecordRefusedException>()).Which;
        refusal.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        if (because is not null)
            refusal.Message.Should().Contain(because);
        _h.Org.Verify(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _h.Created.Should().BeEmpty();
    }

    // ── The key and the codes ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheId_ComesFromTheRightAndItsVersion_AndIsNoOtherEntrysId()
    {
        IpRightStateDecisionKey.Of(RightId, Version).Should().Be($"ip-right-state-dr-sprk_ipright-{RightId:D}-{Version}");
        var id = (await _writer.BuildIpRightStateDecisionAsync(Close(), default)).RecordId;
        id.Should().Be(DecisionRecordWriter.DecisionRecordIdOf(IpRightStateDecisionKey.IdOf(RightId, Version)));
        new[]
        {
            id, DecisionRecordWriter.DecisionRecordIdOf(IpRightStateDecisionKey.IdOf(RightId, "1234568")),
            DecisionRecordWriter.DecisionRecordIdOf(IpCloseDecisionKey.IdOf(RightId, Version)), IpReinstateDecisionKey.RecordIdOf(RightId, Version),
        }.Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(DecisionActionCatalog.IpRightClosedCode, "ip-right-closed")]
    [InlineData(DecisionActionCatalog.IpRightReopenedCode, "ip-right-reopened")]
    public void EachCode_IsRoutine_AndInNoOtherCatalogSet(string code, string text)
    {
        code.Should().Be(text);
        DecisionActionCatalog.IpRightStateActions.Select(a => a.Code).Should().Equal("ip-right-closed", "ip-right-reopened");
        DecisionActionCatalog.TryGetIpRightState(code, out var definition).Should().BeTrue();
        definition.RecordClass.Should().Be(DecisionRecordClass.Routine);
        DecisionActionCatalog.TryGet(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpClose(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpReinstate(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpFamilyWizard(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpRenewal(code, out _).Should().BeFalse();
    }

    // ── Build ────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARequestThatIsNotComplete_IsRefused_BeforeAnyRead()
    {
        foreach (var request in new[]
                 {
                     Close() with { RightId = Guid.Empty }, Close() with { RowVersion = " " }, Close() with { StageId = Guid.Empty }, Close() with { StageCode = "" },
                     Close() with { ConfirmedByUserId = Guid.Empty }, Close() with { ReasonAfter = NotFiled with { Code = "" } },
                     Close() with { ReasonAfter = NotFiled with { Id = Guid.Empty } }, Reopening(NotFiled with { Code = " " }),
                 })
        {
            await Refused(() => _writer.BuildIpRightStateDecisionAsync(request, default));
        }

        _h.Entities.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("LAPSED")]
    [InlineData(" lapsed ")]
    public async Task ARightClosedAsLapsed_IsNotReopened_ByTheBuild_NorByTheCommit(string code)
    {
        var lapsed = new IpClosedReasonRef(Guid.NewGuid(), code);
        await Refused(() => _writer.BuildIpRightStateDecisionAsync(Reopening(lapsed), default), "reinstated, never reopened");

        // The commit asks it again by itself, of a record that has everything else in order.
        var built = (await _writer.BuildIpRightStateDecisionAsync(Reopening(NotFiled), default)).Create;
        await Refused(() => _writer.CommitIpRightReopenedAsync(IpRightStateDecisionRecord.Of(built.Id, built, code, null), Opening, default),
            "reinstated, never reopened");

        (await _writer.BuildIpRightStateDecisionAsync(Close(lapsed), default)).Create.GetAttributeValue<string>("sprk_actioncode")
            .Should().Be("ip-right-closed", "another reason of a closed right is a close");
    }

    // ── Commit: one direction each, and as strict as the non-routine close's ─────────────────────────────────────────────────────

    [Fact]
    public async Task EachCommit_SendsTheRightsUpdateAndItsRecord_InOneTransaction()
    {
        var sent = new List<ExecuteTransactionRequest>();
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) => sent.Add((ExecuteTransactionRequest)r)).ReturnsAsync(new ExecuteTransactionResponse());

        await _writer.CommitIpRightClosedAsync(await _writer.BuildIpRightStateDecisionAsync(Close(), default), Closing, default);
        await _writer.CommitIpRightReopenedAsync(await _writer.BuildIpRightStateDecisionAsync(Reopening(NotFiled), default), Opening, default);
        await _writer.CommitIpRightReopenedAsync(await _writer.BuildIpRightStateDecisionAsync(Reopening(NotFiled), default), Update(Planned, null), default);

        sent.Should().HaveCount(3).And.OnlyContain(t => t.Requests.Count == 2 && t.Requests[0] is UpdateRequest && t.Requests[1] is CreateRequest);
        sent.Select(t => t.Requests.OfType<CreateRequest>().Single().Target.GetAttributeValue<string>("sprk_actioncode"))
            .Should().Equal("ip-right-closed", "ip-right-reopened", "ip-right-reopened");
    }

    [Fact]
    public async Task EachCommit_RefusesTheOthersDirection_AndTheOthersRecord()
    {
        var close = await _writer.BuildIpRightStateDecisionAsync(Close(), default);
        var reopening = await _writer.BuildIpRightStateDecisionAsync(Reopening(NotFiled), default);

        await Refused(() => _writer.CommitIpRightClosedAsync(close, Opening, default), "sets the Closed lifecycle and a closed reason");
        await Refused(() => _writer.CommitIpRightClosedAsync(close, Update(Closed, null), default), "sets the Closed lifecycle and a closed reason");
        await Refused(() => _writer.CommitIpRightReopenedAsync(reopening, Closing, default), "a lifecycle other than Closed");
        await Refused(() => _writer.CommitIpRightReopenedAsync(reopening, Update(Active, NotFiled), default), "a lifecycle other than Closed");
        await Refused(() => _writer.CommitIpRightClosedAsync(reopening, Closing, default), "writes only the record of a routine close");
        await Refused(() => _writer.CommitIpRightReopenedAsync(close, Opening, default), "writes only the record of a reopening");
    }

    [Theory]
    [InlineData("names no lifecycle")]
    [InlineData("an empty lifecycle")]
    [InlineData("names no stage")]
    [InlineData("does not name the closed reason")]
    public async Task AReopening_NamesItsLifecycleItsStage_AndClearsTheReason(string how)
    {
        var record = await _writer.BuildIpRightStateDecisionAsync(Reopening(NotFiled), default);
        var update = Opening;
        switch (how)
        {
            case "names no lifecycle": update.Target.Attributes.Remove("sprk_lifecycle"); break;
            case "an empty lifecycle": update.Target["sprk_lifecycle"] = null; break;
            case "names no stage": update.Target["sprk_stageid"] = null; break;
            default: update.Target.Attributes.Remove("sprk_closedreasonid"); break;
        }

        await Refused(() => _writer.CommitIpRightReopenedAsync(record, update, default), "a lifecycle other than Closed");
    }

    public static TheoryData<bool, string> Strictness()
    {
        var data = new TheoryData<bool, string>();
        foreach (var closes in new[] { true, false })
        {
            foreach (var how in DecisionRecordWriterIpReinstateTests.StrictnessCases().Select(c => (string)c[0]))
                data.Add(closes, how);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Strictness))]
    public async Task EachCommit_IsAsStrictAsTheNonRoutineCloses(bool closes, string how)
    {
        var record = await _writer.BuildIpRightStateDecisionAsync(closes ? Close() : Reopening(NotFiled), default);
        var update = closes ? Closing : Opening;
        var related = new EntityCollection(new List<Entity> { new("sprk_ipfamily", Guid.NewGuid()) });
        switch (how)
        {
            case "no version": update.Target.RowVersion = null; break;
            case "not conditional": update.ConcurrencyBehavior = ConcurrencyBehavior.Default; break;
            case "another table": update.Target.LogicalName = "sprk_ipfamily"; break;
            case "no right": update.Target.Id = Guid.Empty; break;
            case "a column outside the status columns": update.Target["sprk_approvedtofileon"] = new DateTime(2026, 12, 1); break;
            case "another right's key": update.Target["sprk_iprightid"] = Guid.NewGuid(); break;
            case "a related record": update.Target.RelatedEntities.Add(new Relationship("x"), related); break;
            case "a key attribute": update.Target.KeyAttributes["sprk_name"] = "x"; break;
            case "an extra parameter": update.Parameters["SuppressDuplicateDetection"] = true; break;
            case "another request name": update.RequestName = "Upsert"; break;
            case "a related record on the create": record.Create.RelatedEntities.Add(new Relationship("x"), related); break;
            case "another right": update.Target.Id = Guid.NewGuid(); break;
            case "another version": update.Target.RowVersion = "1234999"; break;
            case "another record id": record.Create.Id = Guid.NewGuid(); break;
            default: throw new ArgumentOutOfRangeException(nameof(how), how, null);
        }

        await Refused(() => closes ? _writer.CommitIpRightClosedAsync(record, update, default) : _writer.CommitIpRightReopenedAsync(record, update, default));
    }

    [Theory]
    [InlineData(unchecked((int)0x80040237), DecisionRecordRefusalReason.IpRightStateAlreadyRecorded, 1)]
    [InlineData(unchecked((int)0x80060882), DecisionRecordRefusalReason.IpRightStateRightChanged, 1)]
    [InlineData(unchecked((int)0x80040220), DecisionRecordRefusalReason.DataverseAccessDenied, 0)]
    [InlineData(unchecked((int)0x80040265), DecisionRecordRefusalReason.CreateFailed, 1)]
    public async Task AFault_OfAChangeThatIsNotStored_IsRefusedWithItsReason_LoggedOnce(int fault, string reason, int looks)
    {
        var reads = 0;
        _h.Entities.Setup(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                reads++;
                return new EntityCollection();
            });
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = fault }, "Test fault"));
        var record = await _writer.BuildIpRightStateDecisionAsync(Close(), default);

        (await _writer.Invoking(w => w.CommitIpRightClosedAsync(record, Closing, default)).Should().ThrowAsync<DecisionRecordRefusedException>())
            .Which.Reason.Should().Be(reason);

        reads.Should().Be(looks);
        _h.Log.Entries.Should().ContainSingle(e => e.EventId == DecisionRecordEvents.WriteRefused).Which.Level.Should().Be(LogLevel.Error);
    }

    [Fact]
    public void TheBuiltRecord_HasOnlyAPrivateConstructor() =>
        typeof(IpRightStateDecisionRecord).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                                                           | System.Reflection.BindingFlags.NonPublic).Should().OnlyContain(c => c.IsPrivate);
}
