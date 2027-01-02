using System.ServiceModel;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4, slice B (owner option a, 2026-12-09; uac-r2 conditions 1-7): a non-routine close on the stage
/// route (<see cref="IpStageChange.ApplyAsync"/>) is checked AS THE CALLER, by the check every stage change runs (DEF-40 (c): Write and Append on
/// the right through <see cref="CallerRecordAccessProbe"/>, AppendTo on the stage and closed reason, which Dataverse answers by the table's
/// privilege because both tables are organization-owned), then written as the writer identity: the right's close and its Decision Record in ONE transaction (<see cref="DecisionRecordWriter.CommitIpCloseAsync"/>). The caller's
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
    private static readonly Guid Withdrawn = Guid.Parse("a023b000-0000-4000-8000-0000000000f4");
    private static readonly Guid Lapsed = Guid.Parse("a023b000-0000-4000-8000-0000000000f3");
    private static readonly Guid ActingUser = Guid.Parse("a023b000-0000-4000-8000-0000000000b1");

    private const AccessRights WriteAndAppend = AccessRights.Read | AccessRights.Write | AccessRights.Append;

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);
    private readonly DecisionRecordWriterTests.Harness _h = new();
    private readonly DecisionRecordWriter _writer;
    private readonly FakeTimeProvider _writerClock = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly Mock<CallerRecordAccessProbe> _probe = new(
        MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
    private readonly List<ExecuteTransactionRequest> _transactions = [];
    private readonly List<IReadOnlyList<(string EntitySet, Guid RecordId)>> _asked = [];

    /// <summary>The routine (application) writes: always empty for a non-routine close.</summary>
    private readonly List<(string Table, Guid Id, string Version, Dictionary<string, object> Fields)> _writes = [];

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
        _caller.Rows[$"sprk_ipclosedreason_refs({Withdrawn:D})"] = ReasonRow("WITHDRAWN", true, 659490002);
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
        // A step after a commit that does not finish leaves one line in the writer's log, so each run of it is counted.
        _writer = new DecisionRecordWriter(
            new OntologyWriterDataverseClient(() => _h.Org.Object, NullLogger<OntologyWriterDataverseClient>.Instance),
            _h.Ownership.Object, coreAncestors, _h.Entities.Object, new RecordTypeCatalogStub(catalog),
            _writerClock, _h.Log, new GateSharingWorld().Sharing, AfterCreateSteps.Of(AfterCreateSteps.Fails));

        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) => _transactions.Add((ExecuteTransactionRequest)r))
            .ReturnsAsync(new ExecuteTransactionResponse());
        _caller.OnPatch = () => throw new InvalidOperationException("the stage change never writes as the user (DEF-40 (c))");
        _appOnly.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, Dictionary<string, object>, CancellationToken>((table, id, version, fields, _) => _writes.Add((table, id, version, fields)))
            .Returns(Task.CompletedTask);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(_appOnly, _caller, RightId);
        TheWriterReadsItsRecords();
        Rights(WriteAndAppend);
    }

    /// <summary>The writer's queries after a refused close transaction, and what answers them: unless a test says otherwise, no row is stored.</summary>
    private readonly List<QueryExpression> _recordReads = [];
    private Func<QueryExpression, CancellationToken, Task<EntityCollection>> _recordRead = (_, _) => Task.FromResult(new EntityCollection());

    private void TheWriterReadsItsRecords() =>
        _h.Entities.Setup(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken token) =>
            {
                _recordReads.Add(query);
                return _recordRead(query, token);
            });

    /// <summary><paramref name="row"/> is stored: a query is answered with it when every one of its conditions holds on the row.</summary>
    private void IsStored(Entity row) => _recordRead = (query, _) => Task.FromResult(
        new EntityCollection(Answers(query, row) ? new List<Entity> { row } : new List<Entity>()));

    private static bool Answers(QueryExpression query, Entity row) =>
        query.EntityName == row.LogicalName && query.Criteria.Filters.Count == 0 && query.Criteria.Conditions.All(c =>
        {
            var held = c.AttributeName == row.LogicalName + "id" ? row.Id : row.Contains(c.AttributeName) ? row[c.AttributeName] : null;
            return c.Operator switch
            {
                ConditionOperator.Null => held is null,
                ConditionOperator.Equal => c.Values.Single().Equals(held is EntityReference reference ? reference.Id : held),
                _ => throw new NotSupportedException(c.Operator.ToString()),
            };
        });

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

    /// <summary>The caller's rights on the right, as <see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateOrUnknownAsync"/> answers them
    /// (null: unknown).</summary>
    private void Rights(AccessRights? right) =>
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync("caller-token", It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<string?, string, Guid, CancellationToken>((_, entitySet, id, _) => _asked.Add([(entitySet, id)]))
            .ReturnsAsync(right);

    private Task<IResult> Change(object body, bool wired = true, CancellationToken ct = default, ILogger? log = null) =>
        IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object,
            new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), log ?? NullLogger.Instance, "trace-023b",
            ct, new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)), wired ? _writer : null);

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
        _writes.Should().BeEmpty("a non-routine close is never the routine write");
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
        update.Target.GetAttributeValue<EntityReference>(IpKeyChangePerson.Column).Should().Be(new EntityReference("systemuser", ActingUser),
            "the right's update names the checked caller, not the writer identity");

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

        _writes.Should().BeEmpty("the close is the writer's transaction, not the routine write");
        _h.Created.Should().BeEmpty("the record is created only inside the transaction");
        _asked.Should().ContainSingle().Which.Should().Equal(("sprk_iprights", RightId));
        // The stage and the closed reason are organization-owned: Dataverse answers no record-level question about them (400), so the close is
        // allowed by the tables' AppendTo privilege. Before DEF-40 (c) the close asked the record-level question and could never be confirmed.
        _caller.Reads.Should().Contain(r => r.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal)
                                            && r.Contains("prvAppendTosprk_ipstage_ref", StringComparison.Ordinal))
            .And.Contain(r => r.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal)
                              && r.Contains("prvAppendTosprk_ipclosedreason_ref", StringComparison.Ordinal));
    }

    [Fact]
    public void TheCloseUpdate_SetsOnlyStageChangeColumns_AndNoOwnerStateOrAccessColumn()
    {
        var fields = IpStageChange.StatusFields(
            new IpStatusRules.IpStage(ClosedStage, "CLOSED", Patent, Closed, Unspecified, 659490005),
            new IpStatusRules.IpClosedReason(Abandoned, "ABANDONED", true, NotActive, false),
            new IpStatusRules.Derived(Closed, NotActive, null));
        IpKeyChangePerson.Set(fields, ActingUser);
        var update = IpStageChange.BuildCloseUpdate(RightId, "7", fields);

        IpStageChange.NonRoutineCloseColumns.Should().BeSubsetOf(IpStageChange.StageChangeColumns);
        IpStageChange.StageChangeColumns.Should().BeEquivalentTo(
            ["sprk_stageid", "sprk_closedreasonid", "sprk_lifecycle", "sprk_st27state", "sprk_st27stage",
             "sprk_approvedbyuserid", "sprk_approvedbycontactid", "sprk_approvedtofileon", "sprk_keychangebyid"]);
        update.Target.Attributes.Keys.Should().BeEquivalentTo(IpStageChange.NonRoutineCloseColumns);
        update.Target["sprk_st27stage"].Should().BeNull("a cleared column is a null attribute here (the SDK's clear), never a DBNull");
        foreach (var forbidden in new[] { "ownerid", "owninguser", "owningteam", "owningbusinessunit", "statecode", "statuscode", "sprk_issecure" })
            update.Target.Attributes.Keys.Should().NotContain(forbidden);
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
    }

    // =====================================================================================
    // Condition 1: fail closed before any write
    // =====================================================================================

    [Theory]
    [InlineData(AccessRights.Read | AccessRights.Append)] // lacks Write on the right
    [InlineData(AccessRights.Read | AccessRights.Write)] // lacks Append on the right
    [InlineData(AccessRights.None)] // Dataverse said no
    public async Task ACallerWithoutWriteAndAppendOnTheRight_IsTheOne403_BeforeAnyRule_AndNothingIsWritten(AccessRights right)
    {
        Rights(right);

        Problem(await Change(AbandonClose), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode)
            .ProblemDetails.Detail.Should().Be("Your permission to make this change could not be confirmed, so nothing was changed.");

        NoRuleWasReached();
        NothingWritten();
    }

    [Theory]
    [InlineData("sprk_ipstage_ref")]
    [InlineData("sprk_ipclosedreason_ref")]
    public async Task ACallerWithoutAppendToOnTheStageOrTheClosedReason_IsTheSame403_AndNothingIsWritten(string table)
    {
        _caller.NoAppendToPrivilege.Add(table);

        Problem(await Change(AbandonClose), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode)
            .ProblemDetails.Detail.Should().Be("Your permission to make this change could not be confirmed, so nothing was changed.");

        NothingWritten();
    }

    [Fact]
    public async Task AProbeThatFaults_Is503_AndNothingIsWritten()
    {
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(It.IsAny<string?>(), "sprk_iprights", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("transport"));

        Problem(await Change(AbandonClose), StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);
        NoRuleWasReached();
        NothingWritten();
    }

    [Fact]
    public async Task AnAppendToQuestionWithoutAnAnswer_Is503_AndNothingIsWritten()
    {
        _caller.OnGet = path => path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal) ? throw new HttpRequestException("transport") : null;

        Problem(await Change(AbandonClose), StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);
        NothingWritten();
    }

    [Fact]
    public async Task NoCloseWriterWired_IsCheckFailed_AndNothingIsWritten()
    {
        Problem(await Change(AbandonClose, wired: false), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingWritten();
    }

    /// <summary>The filing type, the first thing the classification reads, was never read.</summary>
    private void NoRuleWasReached() =>
        _caller.Reads.Should().NotContain(r => r.StartsWith("sprk_ipfilingtype_refs", StringComparison.Ordinal), "the caller's access is asked before any rule");

    // =====================================================================================
    // Condition 4: the BFF gates still run, unchanged, after the caller's Write and Append on the right and before any write
    // =====================================================================================

    [Fact]
    public async Task AClassificationRefusal_StillStopsTheClose_BeforeAppendToAndTheWriter()
    {
        // Leaving Planned for Closed with a required link missing is refused by the classification before the close is reached.
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] =
            IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null, requiredLinks: "MADRID_BASIC");

        Problem(await Change(AbandonClose), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);

        _asked.Should().ContainSingle("the caller could make the change, so they are told what the rule needs");
        _caller.Reads.Should().NotContain(r => r.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal));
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

        Problem(await Change(AbandonClose), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed);

        _transactions.Should().ContainSingle("the right's update rode in the failed transaction, so it rolled back with the create");
        _writes.Should().BeEmpty("the right is never written outside the transaction");
        _h.Org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _h.Org.Verify(o => o.ExecuteAsync(It.Is<OrganizationRequest>(r => r is UpdateRequest), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>A fault that names the refused request: the transaction was rolled back, so the answer says that nothing was changed.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task WhenOneRequestOfTheTransactionIsRefused_NothingWasChanged(int index)
    {
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(
                new ExecuteTransactionFault { ErrorCode = unchecked((int)0x80040265), FaultedRequestIndex = index }, "Test fault"));

        Problem(await Change(AbandonClose), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("The close could not be recorded as a Decision, so nothing was changed.");

        NothingWritten();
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
        var first = _transactions.Single().Requests.OfType<CreateRequest>().Single().Target;
        var firstId = first.Id;
        IsStored(AsStored(first));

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
        (await Change(AbandonClose)).Should().BeOfType<NoContent>("the record of this close is there");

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the transaction was sent, so a caller who went away does not change the answer
    public async Task ADuplicateWhoseReReadIsCancelled_KeepsThe409_WhoeverCancelled(bool byTheCaller)
    {
        using var request = new CancellationTokenSource();
        TransactionFaults(unchecked((int)0x80040237));
        _caller.OnGet = path =>
        {
            if (path != $"sprk_iprights({RightId:D})?$select=versionnumber")
                return null;
            if (byTheCaller)
                request.Cancel();
            throw new TaskCanceledException("scripted: the call timed out");
        };

        Problem(await Change(AbandonClose, ct: request.Token), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        request.IsCancellationRequested.Should().Be(byTheCaller);
        _writes.Should().BeEmpty();
        _h.Created.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStrayRecordAtTheDerivedId_WithTheRightUnchanged_Is500CloseBlockedByExistingRecord_NotTheReloadAndRetry409(bool anotherPersons)
    {
        // uac-r2 review item 7: a Decision Record that existed before this change (an administrator's, an import's) holds the derived id. The
        // right's version has NOT moved, so no attempt of this change committed: retrying can never help, and the answer says so.
        TransactionFaults(unchecked((int)0x80040237));
        if (anotherPersons)
        {
            var stray = new Entity("sprk_decisionrecord", DecisionRecordWriter.DecisionRecordIdOf(IpCloseDecisionKey.IdOf(RightId, "7")))
            {
                ["createdby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser),
                ["sprk_confirmedby"] = new EntityReference("systemuser", Guid.NewGuid()),
                ["sprk_actioncode"] = "ip-close-abandoned",
            };
            IsStored(stray);
        }

        var problem = Problem(await Change(AbandonClose), StatusCodes.Status500InternalServerError, IpErrorCodes.CloseBlockedByExistingRecord);

        problem.ProblemDetails.Detail.Should().Contain("existing Decision Record blocks this close").And.Contain("administrator");
        _transactions.Should().ContainSingle();
        _recordReads.Should().ContainSingle("the record is read once, and it is not this close's");
        _caller.Reads.Should().Contain($"sprk_iprights({RightId:D})?$select=versionnumber", "the version is re-read as the caller to tell a stray record from a retry");
        _writes.Should().BeEmpty();
        _h.Created.Should().BeEmpty();
    }

    // =====================================================================================
    // #4980: the client can send the transaction once more by itself, so after these two refusals this close's stored record decides
    // =====================================================================================

    private const int VersionMoved = unchecked((int)0x80060882), RecordIdTaken = unchecked((int)0x80040237);

    /// <summary>A row as the writer's create stores it: a cleared column is absent, a lookup carries its name, the creator is the writer.</summary>
    private static Entity AsStored(Entity sent)
    {
        var row = new Entity(sent.LogicalName, sent.Id);
        foreach (var (column, value) in sent.Attributes)
        {
            if (value is not null)
            {
                row[column] = value switch
                {
                    EntityReference reference => new EntityReference(reference.LogicalName, reference.Id) { Name = "A name" },
                    OptionSetValue option => new OptionSetValue(option.Value),
                    _ => value,
                };
            }
        }

        row["createdby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        return row;
    }

    /// <summary>The transaction is refused with <paramref name="code"/> after the right's version moved. The record it sends is stored, changed by
    /// <paramref name="record"/>; <paramref name="then"/> runs before the refusal is answered.</summary>
    private void TheTransactionIsRefused(int code, Action<Entity>? record = null, bool noRecord = false, Action? then = null) =>
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) =>
            {
                var transaction = (ExecuteTransactionRequest)r;
                _transactions.Add(transaction);
                var stored = AsStored(transaction.Requests.OfType<CreateRequest>().Single().Target);
                record?.Invoke(stored);
                if (!noRecord)
                    IsStored(stored);
                _caller.Rows[$"sprk_iprights({RightId:D})"]["versionnumber"] = Version + 1;
                then?.Invoke();
            })
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = code }, "Test fault"));

    private const string Written = "written with the close of IP right", StampStep = "core-ancestor stamp";

    [Theory]
    [InlineData(VersionMoved)]
    [InlineData(RecordIdTaken)]
    public async Task ARefusedCloseWhoseRecordIsStored_Is204_AndEachStepAfterACommitRunsOnce(int code)
    {
        var log = new IpCreatingActionRaiseTests.ListLogger<object>();
        _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                DecisionRecordWriterTests.SecureOwner with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        TheTransactionIsRefused(code);

        (await Change(AbandonClose, log: log)).Should().BeOfType<NoContent>();

        var recordId = _transactions.Should().ContainSingle().Subject.Requests.OfType<CreateRequest>().Single().Target.Id;
        _recordReads.Should().ContainSingle();
        _h.Org.Verify(o => o.RetrieveAsync("sprk_decisionrecord", recordId, It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>(), It.IsAny<CancellationToken>()),
            Times.Once, "the secure record's owner is read back");
        _h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(StampStep)).Which.Message.Should().Contain(recordId.ToString());
        _h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(Written));
        var landed = _h.Log.Entries.Should().ContainSingle(e => e.Message.Contains(IpProcessingJobStore.LandedAfterFaultCode)).Which;
        landed.Level.Should().Be(LogLevel.Warning);
        landed.Message.Should().Contain(recordId.ToString()).And.Contain(RightId.ToString()).And.Contain("FaultException").And.NotContain("Test fault");
        _h.Log.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
        log.Messages.Should().ContainSingle(m => m.Contains("closed for non-routine reason ABANDONED") && m.Contains(recordId.ToString()));
        log.Entries.Should().NotContain(e => e.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData(VersionMoved)]
    [InlineData(RecordIdTaken)]
    public async Task ARefusedCloseWhoseRecordIsStored_Is204_AlthoughTheRightWasChangedAgainSince(int code)
    {
        var appReads = 0;
        TheTransactionIsRefused(code, then: () =>
        {
            var right = _caller.Rows[$"sprk_iprights({RightId:D})"];
            right["_sprk_stageid_value"] = Draft.ToString("D");
            right["_sprk_keychangebyid_value"] = Guid.NewGuid().ToString("D");
            right["versionnumber"] = Version + 2;
            appReads = _appOnly.Invocations.Count;
        });

        (await Change(AbandonClose)).Should().BeOfType<NoContent>();

        _appOnly.Invocations.Count.Should().Be(appReads, "what the right holds now does not say whether this close was saved");
    }

    public static TheoryData<int, string> NotThisClose()
    {
        var cases = new TheoryData<int, string>();
        foreach (var code in new[] { VersionMoved, RecordIdTaken })
        {
            foreach (var held in new[] { "no record", "another person", "another action", "created by somebody else", "created on behalf of somebody" })
                cases.Add(code, held);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(NotThisClose))]
    public async Task ARefusedCloseWhoseRecordIsNotStored_Is409(int code, string held)
    {
        var log = new IpCreatingActionRaiseTests.ListLogger<object>();
        var other = new EntityReference("systemuser", Guid.NewGuid());
        TheTransactionIsRefused(code,
            record: row =>
            {
                if (held == "another person")
                    row["sprk_confirmedby"] = other;
                if (held == "another action")
                    row["sprk_actioncode"] = "ip-close-withdrawn";
                if (held == "created by somebody else")
                    row["createdby"] = other;
                if (held == "created on behalf of somebody")
                    row["createdonbehalfby"] = other;
            },
            noRecord: held == "no record");

        Problem(await Change(AbandonClose, log: log), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)
            .ProblemDetails.Detail.Should().Be("The record changed while this change was being checked, so nothing was changed. Reload it and try again.");

        _recordReads.Should().ContainSingle();
        _h.Log.Entries.Should().NotContain(e => e.Message.Contains(Written) || e.Message.Contains(StampStep)
            || e.Message.Contains(IpProcessingJobStore.LandedAfterFaultCode));
        log.Messages.Should().NotContain(m => m.Contains("closed for non-routine reason"));
    }

    private const string NotConfirmedDetail = "The close could not be confirmed. Reload the record to see whether it was closed before trying again.";

    [Theory]
    [InlineData(VersionMoved, "the read fails")]
    [InlineData(RecordIdTaken, "the read fails")]
    [InlineData(VersionMoved, "the read is not answered")]
    [InlineData(RecordIdTaken, "the writer's identity is not known")]
    public async Task ARefusedCloseWhoseRecordCannotBeRead_Is500NotConfirmed(int code, string read)
    {
        var log = new IpCreatingActionRaiseTests.ListLogger<object>();
        TheTransactionIsRefused(code, noRecord: true, then: () =>
        {
            if (read == "the read fails")
                _recordRead = (_, _) => Task.FromException<EntityCollection>(new TimeoutException("scripted"));
            if (read == "the read is not answered")
                _recordRead = (_, _) => Task.FromResult<EntityCollection>(null!);
            if (read == "the writer's identity is not known")
                _h.WhoAmIFault = new TimeoutException("scripted");
        });

        Problem(await Change(AbandonClose, log: log), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(NotConfirmedDetail);

        _h.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("it was not read"))
            .Which.Message.Should().NotContain("scripted");
        _h.Log.Entries.Should().NotContain(e => e.Message.Contains(Written) || e.Message.Contains(StampStep));
        log.Messages.Should().NotContain(m => m.Contains("closed for non-routine reason"));
    }

    [Fact]
    public async Task ARefusedCloseWhoseReadDoesNotEnd_Is500NotConfirmed_AfterItsTimeLimit()
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        TheTransactionIsRefused(VersionMoved, noRecord: true);
        _recordRead = (_, token) =>
        {
            entered.SetResult(token);
            return new TaskCompletionSource<EntityCollection>().Task; // ends neither by itself nor with its token
        };

        var running = Change(AbandonClose);
        var readToken = await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _writerClock.Advance(IpProcessingJobStore.MaxLandingRead - TimeSpan.FromSeconds(1));
        readToken.IsCancellationRequested.Should().BeFalse();
        running.IsCompleted.Should().BeFalse();

        _writerClock.Advance(TimeSpan.FromSeconds(1));

        Problem(await running.WaitAsync(TimeSpan.FromSeconds(30)), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(NotConfirmedDetail);
        readToken.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task ANormalClose_MakesNoExtraRead()
    {
        (await Change(AbandonClose)).Should().BeOfType<NoContent>();

        _transactions.Should().ContainSingle();
        _recordReads.Should().BeEmpty();
        _h.WhoAmICalls.Should().Be(0);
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

    [Fact]
    public async Task ClosingAClosedRightAgainForAnotherNonRoutineReason_WritesIt_WithItsDecisionRecord()
    {
        var right = _caller.Rows[$"sprk_iprights({RightId:D})"];
        right["_sprk_stageid_value"] = ClosedStage.ToString("D");
        right["_sprk_closedreasonid_value"] = Abandoned.ToString("D");
        right["sprk_lifecycle"] = Closed;

        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = Withdrawn.ToString("D") })).Should().BeOfType<NoContent>();

        var requests = _transactions.Should().ContainSingle().Subject.Requests;
        requests.OfType<UpdateRequest>().Should().ContainSingle().Subject.Target.GetAttributeValue<EntityReference>("sprk_closedreasonid")
            .Should().Be(new EntityReference("sprk_ipclosedreason_ref", Withdrawn));
        requests.OfType<CreateRequest>().Should().ContainSingle().Subject.Target.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-close-withdrawn");
        _writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the writer's read", false)]
    [InlineData("the writer's read", true)]
    [InlineData("the transaction", false)]
    [InlineData("the transaction", true)] // the transaction does not carry the caller's token: a refusal, whoever went away
    public async Task ACancelledCallOfTheClose_IsARefusal_OrRethrownWhenTheCallerCausedItBeforeTheTransaction(string call, bool byTheCaller)
    {
        using var request = new CancellationTokenSource();
        TaskCanceledException Cancelled()
        {
            if (byTheCaller)
                request.Cancel();
            return new TaskCanceledException("scripted");
        }

        if (call == "the transaction")
        {
            _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromException<OrganizationResponse>(Cancelled()));
        }
        else
        {
            _h.Ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                .Returns(() => Task.FromException<RecordOwnerResolution>(Cancelled()));
        }

        var act = () => Change(AbandonClose, ct: request.Token);

        if (byTheCaller && call != "the transaction")
        {
            await act.Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            Problem(await act(), StatusCodes.Status500InternalServerError,
                call == "the transaction" ? IpErrorCodes.SaveNotConfirmed : IpErrorCodes.CheckFailed).ProblemDetails.Detail.Should().Be(call == "the transaction"
                ? "The close could not be confirmed. Reload the record to see whether it was closed before trying again."
                : "The close could not be recorded as a Decision, so nothing was changed.");
        }

        NothingWritten();
    }

    [Fact]
    public async Task ACallerWhoDisconnectsDuringTheTransaction_StillGetsTheCloseItsLogLine()
    {
        using var request = new CancellationTokenSource();
        var log = new IpCreatingActionRaiseTests.ListLogger<IpStageChangeNonRoutineCloseTests>();
        // Dataverse commits, the caller goes away, and the call answers as the SDK does for the token it was given.
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Returns((OrganizationRequest sent, CancellationToken token) =>
            {
                _transactions.Add((ExecuteTransactionRequest)sent);
                request.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult<OrganizationResponse>(new ExecuteTransactionResponse());
            });

        (await Change(AbandonClose, ct: request.Token, log: log)).Should().BeOfType<NoContent>();

        request.IsCancellationRequested.Should().BeTrue();
        var record = _transactions.Should().ContainSingle().Subject.Requests.OfType<CreateRequest>().Single().Target;
        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information
            && e.Message == $"[IP-STAGE-CHANGE] {RightId:D}: closed for non-routine reason ABANDONED with Decision Record {record.Id:D} (traceId=trace-023b)");
    }

    // =====================================================================================
    // A routine close has its own record, never a non-routine one
    // =====================================================================================

    [Fact]
    public async Task ARoutineClose_IsTheWritersTransaction_WithItsOwnRecord_AndNoNonRoutineOne()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NotFiled.ToString("D") })).Should().BeOfType<NoContent>();

        RoutinelyClosed(NotFiled);
        _asked.Should().ContainSingle("a routine close is checked as the caller by the same check").Which.Should().Equal(("sprk_iprights", RightId));
    }

    /// <summary>The one transaction of a routine close: the right's conditional update, and the record of the routine close that names the caller.</summary>
    private void RoutinelyClosed(Guid reason)
    {
        var requests = _transactions.Should().ContainSingle().Subject.Requests;
        requests.Should().HaveCount(2);
        var right = requests.OfType<UpdateRequest>().Should().ContainSingle().Subject.Target;
        (right.LogicalName, right.Id, right.RowVersion).Should().Be(("sprk_ipright", RightId, "7"));
        right["sprk_lifecycle"].Should().Be(new OptionSetValue((int)Closed));
        right["sprk_closedreasonid"].Should().Be(new EntityReference("sprk_ipclosedreason_ref", reason));
        var record = requests.OfType<CreateRequest>().Should().ContainSingle().Subject.Target;
        record.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-right-closed");
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(ActingUser);
        _writes.Should().BeEmpty("the application writes no close");
        _h.Created.Should().BeEmpty("the record is created only inside the transaction");
    }

    /// <summary>
    /// Task 064a (task-064-notes.md §4, AC2; owner R8): after the renewal's abandon (W5 ABANDON or a standing DO_NOT_RENEW, whose Decision
    /// Record is the decision of record), a person closing the right as Lapsed is a ROUTINE close: it has the routine close's own record, and no second
    /// record of the abandon. The stage route reads no renewal, so nothing about the abandon changes this.
    /// </summary>
    [Fact]
    public async Task AfterTheRenewalsAbandon_ALapsedClose_IsRoutine_WithNoSecondRecordOfTheAbandon()
    {
        (await Change(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = Lapsed.ToString("D") })).Should().BeOfType<NoContent>();

        RoutinelyClosed(Lapsed);
        _h.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _caller.Rows.Keys.Should().NotContain(k => k.StartsWith("sprk_iprenewal", StringComparison.Ordinal));
    }
}
