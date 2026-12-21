using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4, slice B (owner option a, 2026-12-09; uac-r2 conditions 1-7): a non-routine close on the stage
/// route (<see cref="IpStageChange.ApplyAsync"/>) is checked AS THE CALLER (<see cref="CallerRecordAccessProbe"/>), then written as the writer
/// identity: the right's close and its Decision Record in ONE transaction (<see cref="DecisionRecordWriter.CommitIpCloseAsync"/>). The caller's
/// client is <see cref="IpKeyFieldChangeTests.ScriptedCaller"/>; the writer is the real <see cref="DecisionRecordWriter"/> over
/// <see cref="DecisionRecordWriterTests.Harness"/>'s Dataverse doubles (the transaction is the organization service's ExecuteTransaction).
/// KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class IpStageChangeNonRoutineCloseTests
{
    private const long Patent = 100000000;
    private const long Planned = 659490000, Closed = 659490003;
    private const long NotActive = 659490001, Unspecified = 659490003;
    private const long Version = 7;

    private static readonly Guid RightId = Guid.Parse("a023b000-0000-4000-8000-0000000000d1");
    private static readonly Guid Office = Guid.Parse("a023b000-0000-4000-8000-0000000000d2");
    private static readonly Guid FilingType = Guid.Parse("a023b000-0000-4000-8000-0000000000d3");
    private static readonly Guid Family = Guid.Parse("a023b000-0000-4000-8000-0000000000d4");
    private static readonly Guid Draft = Guid.Parse("a023b000-0000-4000-8000-0000000000e1");
    private static readonly Guid ClosedStage = Guid.Parse("a023b000-0000-4000-8000-0000000000e4");
    private static readonly Guid NotFiled = Guid.Parse("a023b000-0000-4000-8000-0000000000f1");
    private static readonly Guid Abandoned = Guid.Parse("a023b000-0000-4000-8000-0000000000f2");
    private static readonly Guid Lapsed = Guid.Parse("a023b000-0000-4000-8000-0000000000f3");
    private static readonly Guid ActingUser = Guid.Parse("a023b000-0000-4000-8000-0000000000b1");

    private const AccessRights Full = AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo;

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);
    private readonly DecisionRecordWriterTests.Harness _h = new();
    private readonly DecisionRecordWriter _writer;
    private readonly Mock<CallerRecordAccessProbe> _probe = new(
        MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
    private readonly List<ExecuteTransactionRequest> _transactions = [];
    private readonly List<IReadOnlyList<(string EntitySet, Guid RecordId)>> _asked = [];

    public IpStageChangeNonRoutineCloseTests()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = Office.ToString("D"),
            ["sprk_iptype"] = Patent,
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["_sprk_stageid_value"] = Draft.ToString("D"),
            ["sprk_lifecycle"] = Planned,
            ["_sprk_familyid_value"] = Family.ToString("D"),
            ["_owningteam_value"] = Guid.NewGuid().ToString("D"),
            ["versionnumber"] = Version,
        };
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        _caller.Rows[$"sprk_countryregion_refs({Office:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = ActingUser.ToString("D") };
        _caller.Rows[$"sprk_ipstage_refs({Draft:D})"] = StageRow("DRAFT", Planned, Unspecified, 659490006);
        _caller.Rows[$"sprk_ipstage_refs({ClosedStage:D})"] = StageRow("CLOSED", Closed, Unspecified, 659490005);
        _caller.Rows[$"sprk_ipclosedreason_refs({NotFiled:D})"] = ReasonRow("NOT_FILED", false, Unspecified);
        _caller.Rows[$"sprk_ipclosedreason_refs({Abandoned:D})"] = ReasonRow("ABANDONED", true, NotActive);
        // As seeded (sprk_ipclosedreason_ref.json: routine, Not active); DecisionRecordWriterIpCloseTests pins the seed's non-routine set.
        _caller.Rows[$"sprk_ipclosedreason_refs({Lapsed:D})"] = ReasonRow("LAPSED", false, NotActive);

        // The real resolver stamps the person who asked (RecordOwnershipResolver.ResolveOwnerAsync: context.RequestedBy -> CreatedByPerson, which
        // ApplyTo writes as sprk_createdbyperson). The harness's default answer carries no person, so it is echoed here the way the real one does:
        // the attribution assertion below then proves the column is written from the requester the writer handed over (uac-r2 review item 6).
        _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback<RecordOwnershipContext, CancellationToken>((c, _) => _h.OwnerAsks.Add(c))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                RecordOwnerResolution.Owned(Guid.NewGuid()) with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        // The writer's world: the right filed under its family (the record's core), the record-type catalog, the resolver's owner.
        _h.Rows[("sprk_ipright", RightId)] = new Entity("sprk_ipright", RightId)
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", Family),
        };
        var catalog = new Dictionary<string, Guid>(RecordTypeCatalogStub.SpaarkeDev1, StringComparer.Ordinal)
        {
            ["sprk_ipfamily"] = Guid.NewGuid(),
            ["sprk_ipright"] = Guid.NewGuid(),
        };
        var coreAncestors = new CoreAncestorResolver(
            _h.Entities.Object,
            (_, _) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(
                CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute)
                    .Concat(CoreAncestorResolver.IntermediateRootColumns.Values.SelectMany(c => c.Select(x => x.Column))),
                StringComparer.OrdinalIgnoreCase)),
            NullLogger<CoreAncestorResolver>.Instance);
        _writer = new DecisionRecordWriter(
            new OntologyWriterDataverseClient(() => _h.Org.Object, NullLogger<OntologyWriterDataverseClient>.Instance),
            _h.Ownership.Object, coreAncestors, _h.Entities.Object, new RecordTypeCatalogStub(catalog),
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero)), _h.Log, new GateSharingWorld().Sharing);

        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) => _transactions.Add((ExecuteTransactionRequest)r))
            .ReturnsAsync(new ExecuteTransactionResponse());
        Rights(Full, Full, Full);
    }

    private static Dictionary<string, object?> StageRow(string code, long lifecycle, long state, long stage) => new()
    {
        ["sprk_code"] = code,
        ["sprk_iptype"] = Patent,
        ["sprk_lifecycle"] = lifecycle,
        ["sprk_st27state"] = state,
        ["sprk_st27stage"] = stage,
    };

    private static Dictionary<string, object?> ReasonRow(string code, bool nonRoutine, long state) => new()
    {
        ["sprk_code"] = code,
        ["sprk_nonroutine"] = nonRoutine,
        ["sprk_st27state"] = state,
        ["sprk_continuedinlaterfilings"] = false,
    };

    /// <summary>The caller's rights, as <see cref="CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync"/> answers them (null: unknown).</summary>
    private void Rights(AccessRights? right, AccessRights? stage, AccessRights? reason) =>
        _probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync("caller-token", It.IsAny<IReadOnlyList<(string, Guid)>>(), It.IsAny<CancellationToken>()))
            .Callback<string?, IReadOnlyList<(string, Guid)>, CancellationToken>((_, targets, _) => _asked.Add(targets))
            .ReturnsAsync(new AccessRights?[] { right, stage, reason });

    private IpStageChange.NonRoutineCloseWriter CloseWriter => new(_writer, _probe.Object, "caller-token");

    private Task<IResult> Change(object body, IpStageChange.NonRoutineCloseWriter? closeWriter = null, bool wired = true) =>
        IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, NullLogger.Instance, "trace-023b",
            CancellationToken.None, new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)),
            wired ? closeWriter ?? CloseWriter : null);

    private static object AbandonClose => new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = Abandoned.ToString("D") };

    private static ProblemHttpResult Problem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        return problem;
    }

    private void NothingWritten()
    {
        _transactions.Should().BeEmpty("a refusal never reaches the writer's transaction");
        _caller.Patches.Should().BeEmpty("a non-routine close is never the caller's PATCH");
        _h.Created.Should().BeEmpty();
        _h.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _h.Org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // =====================================================================================
    // The close: one transaction, the right and exactly one record, attributed (conditions 3, 5, 6)
    // =====================================================================================

    [Fact]
    public async Task ANonRoutineClose_WritesTheRightAndExactlyOneDecisionRecord_InOneTransaction_AttributedToTheCaller()
    {
        (await Change(AbandonClose)).Should().BeOfType<NoContent>();

        var transaction = _transactions.Should().ContainSingle().Subject;
        transaction.Requests.Should().HaveCount(2);
        var update = transaction.Requests[0].Should().BeOfType<UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.LogicalName.Should().Be("sprk_ipright");
        update.Target.Id.Should().Be(RightId);
        update.Target.RowVersion.Should().Be("7", "the version the SERVER read in this request (condition 5), never a client value");
        update.Target.GetAttributeValue<EntityReference>("sprk_stageid").Should().Be(new EntityReference("sprk_ipstage_ref", ClosedStage));
        update.Target.GetAttributeValue<EntityReference>("sprk_closedreasonid").Should().Be(new EntityReference("sprk_ipclosedreason_ref", Abandoned));
        update.Target.GetAttributeValue<OptionSetValue>("sprk_lifecycle").Value.Should().Be((int)Closed);
        update.Target.GetAttributeValue<OptionSetValue>("sprk_st27state").Value.Should().Be((int)NotActive, "the state of a Closed right comes from its reason");
        update.Target.Attributes.Keys.Should().BeEquivalentTo(IpStageChange.NonRoutineCloseColumns,
            "condition 3: the writer sets the fixed column set only, built server-side");

        var create = transaction.Requests.OfType<CreateRequest>().Should().ContainSingle().Subject;
        create.Target.LogicalName.Should().Be("sprk_decisionrecord");
        create.Target.GetAttributeValue<EntityReference>("sprk_regardingipright").Should().Be(new EntityReference("sprk_ipright", RightId));
        create.Target.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-close-abandoned");
        // Condition 6: the acting person, resolved server-side (WhoAmI as the caller).
        create.Target.GetAttributeValue<EntityReference>("sprk_confirmedby").Should().Be(new EntityReference("systemuser", ActingUser));
        // uac-r2 review item 6: the column must be THERE (a null-conditional would skip the check when it is absent).
        create.Target.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().NotBeNull("condition 6: the requester column is written")
            .And.Subject.As<EntityReference>().Id.Should().Be(ActingUser);
        create.Target.Id.Should().Be(DecisionRecordWriter.DecisionRecordIdOf(IpCloseDecisionKey.IdOf(RightId, "7")));

        _caller.Patches.Should().BeEmpty("the close is the writer's transaction, not the caller's PATCH");
        _h.Created.Should().BeEmpty("the record is created only inside the transaction");
        _asked.Should().ContainSingle().Which.Should().Equal(
            ("sprk_iprights", RightId), ("sprk_ipstage_refs", ClosedStage), ("sprk_ipclosedreason_refs", Abandoned));
    }

    [Fact]
    public void TheCloseUpdate_SetsOnlyStageChangeColumns_AndNoOwnerStateOrAccessColumn()
    {
        var update = IpStageChange.BuildCloseUpdate(RightId, "7",
            new IpStatusRules.IpStage(ClosedStage, "CLOSED", Patent, Closed, Unspecified, 659490005),
            new IpStatusRules.IpClosedReason(Abandoned, "ABANDONED", true, NotActive, false),
            new IpStatusRules.Derived(Closed, NotActive, 659490005));

        IpStageChange.NonRoutineCloseColumns.Should().BeSubsetOf(IpStageChange.StageChangeColumns);
        IpStageChange.StageChangeColumns.Should().BeEquivalentTo(
            ["sprk_stageid", "sprk_closedreasonid", "sprk_lifecycle", "sprk_st27state", "sprk_st27stage",
             "sprk_approvedbyuserid", "sprk_approvedbycontactid", "sprk_approvedtofileon"]);
        update.Target.Attributes.Keys.Should().BeSubsetOf(IpStageChange.StageChangeColumns);
        foreach (var forbidden in new[] { "ownerid", "owninguser", "owningteam", "owningbusinessunit", "statecode", "statuscode", "sprk_issecure" })
            update.Target.Attributes.Keys.Should().NotContain(forbidden);
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
    }

    // =====================================================================================
    // Condition 1: fail closed before any write
    // =====================================================================================

    public static TheoryData<string, AccessRights, AccessRights, AccessRights> Denials() => new()
    {
        { "lacks Write on the right", Full & ~AccessRights.Write, Full, Full },
        { "lacks Append on the right", Full & ~AccessRights.Append, Full, Full },
        { "lacks AppendTo on the stage", Full, Full & ~AccessRights.AppendTo, Full },
        { "lacks AppendTo on the closed reason", Full, Full, Full & ~AccessRights.AppendTo },
        { "Dataverse said no on the right", AccessRights.None, Full, Full },
    };

    [Theory]
    [MemberData(nameof(Denials))]
    public async Task ACallerWhoLacksARight_Is403_AndNothingIsWritten(string because, AccessRights right, AccessRights stage, AccessRights reason)
    {
        Rights(right, stage, reason);

        Problem(await Change(AbandonClose), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);

        NothingWritten();
        _ = because;
    }

    public static TheoryData<string, AccessRights?, AccessRights?, AccessRights?> Unknowns() => new()
    {
        { "the right's answer is unknown", null, Full, Full },
        { "the stage's answer is unknown", Full, null, Full },
        { "the closed reason's answer is unknown", Full, Full, null },
    };

    [Theory]
    [MemberData(nameof(Unknowns))]
    public async Task AnUnknownAnswer_Is403CloseAccessUnverified_AndNothingIsWritten(string because, AccessRights? right, AccessRights? stage, AccessRights? reason)
    {
        Rights(right, stage, reason);

        Problem(await Change(AbandonClose), StatusCodes.Status403Forbidden, IpErrorCodes.CloseAccessUnverified);

        NothingWritten();
        _ = because;
    }

    [Fact]
    public async Task AProbeThatFaults_Is403CloseAccessUnverified_AndNothingIsWritten()
    {
        _probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync(It.IsAny<string?>(), It.IsAny<IReadOnlyList<(string, Guid)>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("transport"));

        Problem(await Change(AbandonClose), StatusCodes.Status403Forbidden, IpErrorCodes.CloseAccessUnverified);
        NothingWritten();
    }

    [Fact]
    public async Task NoCloseWriterWired_IsUnverified_FailClosed_AndNothingIsWritten()
    {
        Problem(await Change(AbandonClose, wired: false), StatusCodes.Status403Forbidden, IpErrorCodes.CloseAccessUnverified);
        NothingWritten();
    }

    // =====================================================================================
    // Condition 4: the BFF gates still run first, unchanged
    // =====================================================================================

    [Fact]
    public async Task AClassificationRefusal_StillRunsFirst_AndTheProbeIsNeverAsked()
    {
        // Leaving Planned for Closed with a required link missing is refused by the classification before the close is reached.
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] =
            IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null, requiredLinks: "MADRID_BASIC");

        Problem(await Change(AbandonClose), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);

        _asked.Should().BeEmpty();
        NothingWritten();
    }

    [Fact]
    public async Task ARightTheCallerCannotRead_IsTheUniform404_BeforeTheProbe()
    {
        _caller.Denied.Add($"sprk_iprights({RightId:D})");

        Problem(await Change(AbandonClose), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);

        _asked.Should().BeEmpty();
        NothingWritten();
    }

    [Fact]
    public async Task ApprovalColumnsOnANonRoutineClose_Are400_AndNothingFromTheBodyReachesTheWriter()
    {
        Problem(await Change(new
        {
            sprk_stageid = ClosedStage.ToString("D"),
            sprk_closedreasonid = Abandoned.ToString("D"),
            sprk_approvedbyuserid = ActingUser.ToString("D"),
        }), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);

        _asked.Should().BeEmpty();
        NothingWritten();
    }

    // =====================================================================================
    // Rollback and retry (condition 7)
    // =====================================================================================

    private void TransactionFaults(int code) =>
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) => _transactions.Add((ExecuteTransactionRequest)r))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = code }, "Test fault"));

    [Fact]
    public async Task WhenTheDecisionRecordCreateFails_TheRightIsUnchanged()
    {
        TransactionFaults(unchecked((int)0x80040265));

        Problem(await Change(AbandonClose), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _transactions.Should().ContainSingle("the right's update rode in the failed transaction, so it rolled back with the create");
        _caller.Patches.Should().BeEmpty("the right is never written outside the transaction");
        _h.Org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _h.Org.Verify(o => o.ExecuteAsync(It.Is<OrganizationRequest>(r => r is UpdateRequest), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WhenTheRightsUpdateFails_NoRecordExists()
    {
        TransactionFaults(unchecked((int)0x80060882)); // the right's version moved: ConcurrencyVersionMismatch

        Problem(await Change(AbandonClose), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        _transactions.Should().ContainSingle();
        _h.Created.Should().BeEmpty("the record is created only inside the transaction that failed");
        _h.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _h.Org.Verify(o => o.ExecuteAsync(It.Is<OrganizationRequest>(r => r is CreateRequest), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ARetryThatHitsTheDeterministicIdDuplicate_WritesNoSecondRecord()
    {
        (await Change(AbandonClose)).Should().BeOfType<NoContent>();
        var firstId = _transactions.Single().Requests.OfType<CreateRequest>().Single().Target.Id;

        // The same change again (same right, same version read): the same derived id, which Dataverse refuses (DuplicateRecord). A genuine
        // retry races an attempt that DID commit, so by the time the duplicate comes back the right's version has moved (that commit moved it).
        TransactionFaults(unchecked((int)0x80040237));
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) =>
            {
                _transactions.Add((ExecuteTransactionRequest)r);
                _caller.Rows[$"sprk_iprights({RightId:D})"]["versionnumber"] = Version + 1;
            })
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, "Test fault"));
        Problem(await Change(AbandonClose), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        _transactions.Should().HaveCount(2);
        _transactions[1].Requests.OfType<CreateRequest>().Single().Target.Id.Should().Be(firstId, "one change derives one record id");
        _h.Created.Should().BeEmpty();
        _h.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ADuplicateWhoseReReadCannotAnswer_KeepsThe409()
    {
        TransactionFaults(unchecked((int)0x80040237));
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) =>
            {
                _transactions.Add((ExecuteTransactionRequest)r);
                _caller.Faulted.Add($"sprk_iprights({RightId:D})");
            })
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237) }, "Test fault"));

        Problem(await Change(AbandonClose), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
    }

    [Fact]
    public async Task AStrayRecordAtTheDerivedId_WithTheRightUnchanged_Is500CloseBlockedByExistingRecord_NotTheReloadAndRetry409()
    {
        // uac-r2 review item 7: a Decision Record that existed before this change (an administrator's, an import's) holds the derived id. The
        // right's version has NOT moved, so no attempt of this change committed: retrying can never help, and the answer says so.
        TransactionFaults(unchecked((int)0x80040237));

        var problem = Problem(await Change(AbandonClose), StatusCodes.Status500InternalServerError, IpErrorCodes.CloseBlockedByExistingRecord);

        problem.ProblemDetails.Detail.Should().Contain("existing Decision Record blocks this close").And.Contain("administrator");
        _transactions.Should().ContainSingle();
        _caller.Reads.Should().Contain($"sprk_iprights({RightId:D})?$select=versionnumber", "the version is re-read as the caller to tell a stray record from a retry");
        _caller.Patches.Should().BeEmpty();
        _h.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task ReSendingTheCloseTheRightAlreadyHas_WritesNothing_AndNoSecondRecord()
    {
        var right = _caller.Rows[$"sprk_iprights({RightId:D})"];
        right["_sprk_stageid_value"] = ClosedStage.ToString("D");
        right["_sprk_closedreasonid_value"] = Abandoned.ToString("D");
        right["sprk_lifecycle"] = Closed;

        (await Change(AbandonClose)).Should().BeOfType<NoContent>();

        _asked.Should().ContainSingle("the caller's access is still checked first");
        NothingWritten();
    }

    // =====================================================================================
    // The routine close stays the caller's PATCH (no Decision Record)
    // =====================================================================================

    [Fact]
    public async Task ARoutineClose_TakesTheCallersPatch_WithNoDecisionRecord_AndNoWriterTransaction()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") })).Should().BeOfType<NoContent>();

        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_iprights({RightId:D})");
        version.Should().Be(Version);
        JsonDocument.Parse(json).RootElement.GetProperty("sprk_lifecycle").GetInt64().Should().Be(Closed);
        _transactions.Should().BeEmpty();
        _asked.Should().BeEmpty("a routine close is decided by Dataverse on the caller's own PATCH");
    }

    /// <summary>
    /// Task 064a (task-064-notes.md §4, AC2; owner R8): after the renewal's abandon (W5 ABANDON or a standing DO_NOT_RENEW, whose Decision
    /// Record is the decision of record), a person closing the right as Lapsed is a ROUTINE close: the caller's own PATCH, with no second
    /// Decision Record and no writer transaction. The stage route reads no renewal, so nothing about the abandon changes this.
    /// </summary>
    [Fact]
    public async Task AfterTheRenewalsAbandon_ALapsedClose_IsRoutine_WithNoSecondDecisionRecord()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = Lapsed.ToString("D") })).Should().BeOfType<NoContent>();

        var (_, json, _) = _caller.Patches.Should().ContainSingle().Subject;
        var body = JsonDocument.Parse(json).RootElement;
        body.GetProperty("sprk_lifecycle").GetInt64().Should().Be(Closed);
        body.EnumerateObject().Should().Contain(p => p.Name == "sprk_ClosedReasonId@odata.bind"
                                                   && p.Value.ToString().Contains(Lapsed.ToString("D")));
        _transactions.Should().BeEmpty();
        _h.Created.Should().BeEmpty("the abandon's record is the decision of record; the lapse close writes none");
        _h.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _asked.Should().BeEmpty();
        _caller.Rows.Keys.Should().NotContain(k => k.StartsWith("sprk_iprenewal", StringComparison.Ordinal));
    }
}
