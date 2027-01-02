using System.Globalization;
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
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: the reinstatement of a lapsed right (<see cref="IpStageChange.ReinstateAsync"/>), its preview, and the
/// stage route's rule that sends a lapsed right here. The caller is <see cref="IpKeyFieldChangeTests.ScriptedCaller"/>; the writer is the real
/// <see cref="DecisionRecordWriter"/> over <see cref="DecisionRecordWriterTests.Harness"/>'s doubles. A transaction that succeeds changes the stored
/// right and its version and stores the record as the writer creates it, so a repeat is judged on what the first try left. KEEP path:
/// tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpReinstatementTests
{
    private const long Patent = 100000000;
    private const long Planned = 659490000, Active = 659490002, Closed = 659490003;
    private const long ActiveState = 659490000, NotActive = 659490001, Unspecified = 659490003;
    private const string FirstVersion = "7";

    private static readonly Guid RightId = Guid.Parse("a064b000-0000-4000-8000-0000000000d1");
    private static readonly Guid Office = Guid.Parse("a064b000-0000-4000-8000-0000000000d2");
    private static readonly Guid FilingType = Guid.Parse("a064b000-0000-4000-8000-0000000000d3");
    private static readonly Guid Family = Guid.Parse("a064b000-0000-4000-8000-0000000000d4");
    private static readonly Guid Draft = Guid.Parse("a064b000-0000-4000-8000-0000000000e1");
    private static readonly Guid Granted = Guid.Parse("a064b000-0000-4000-8000-0000000000e2");
    private static readonly Guid WillLapse = Guid.Parse("a064b000-0000-4000-8000-0000000000e3");
    private static readonly Guid ClosedStage = Guid.Parse("a064b000-0000-4000-8000-0000000000e4");
    private static readonly Guid NotFiled = Guid.Parse("a064b000-0000-4000-8000-0000000000f1");
    private static readonly Guid Abandoned = Guid.Parse("a064b000-0000-4000-8000-0000000000f2");
    private static readonly Guid Lapsed = Guid.Parse("a064b000-0000-4000-8000-0000000000f3");
    private static readonly Guid ActingUser = Guid.Parse("a064b000-0000-4000-8000-0000000000b1");
    private static readonly Guid AnotherUser = Guid.Parse("a064b000-0000-4000-8000-0000000000b2");
    private static readonly Guid App = Guid.Parse("a064b000-0000-4000-8000-0000000000aa");
    private static readonly Guid DesignItem = Guid.Parse("a064b000-0000-4000-8000-0000000000c1");
    private static readonly DateTime CreatedAt = new(2026, 12, 9, 10, 0, 1, DateTimeKind.Utc);

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);
    private readonly DecisionRecordWriterTests.Harness _h = new();
    private readonly DecisionRecordWriter _writer;
    private readonly Mock<CallerRecordAccessProbe> _probe = new(
        MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
    private readonly Mock<IIpRulesEngineGateway> _gateway = new(MockBehavior.Strict);

    /// <summary>The caller's rights on the renewal rows.</summary>
    private readonly RenewalRowRights _onRenewals = new();

    /// <summary>Whether the rules engine takes a reinstatement: true for the routes as they are once it does (<c>IpReinstatementTests.Availability.cs</c> has the other
    /// half).</summary>
    private bool _engineTakesIt = true;
    private readonly List<ExecuteTransactionRequest> _transactions = [];
    private readonly List<(Guid Record, Guid Right, Guid Person)> _raises = [];
    private readonly List<Dictionary<string, object>> _routineWrites = [];

    /// <summary>The right's stored renewal rows, and the Decision Records the application can read.</summary>
    private readonly List<Entity> _renewals = [];
    private readonly List<Entity> _records = [];
    private readonly List<string> _applicationQueries = [];

    /// <summary>The query that only finds which renewal rows the right has (<see cref="RenewalRowRights.IsWhichRows"/>).</summary>
    private const string WhichRows = "which renewal rows";
    private string? _faultedTable;
    private bool _statementsFail;

    /// <summary>The BFF's two application users, by application id.</summary>
    private readonly Dictionary<Guid, Guid> _bffUsers = new() { [Guid.NewGuid()] = App, [Guid.NewGuid()] = Guid.NewGuid() };
    private int _confirmedRaises;

    /// <summary>The raiser of the right's creating Action; none unless a test wires one (<see cref="RaiserOver"/>).</summary>
    private IpCreatingActionRaiser? _raiser;

    /// <summary>The BFF's application ids are configured, and the environment has no user for either.</summary>
    private bool _bffUsersAreAbsent;

    private readonly IpCreatingActionRaiseTests.ListLogger<IpReinstatementTests> _log = new();

    private Dictionary<string, object?> StoredRight => _caller.Rows[$"sprk_iprights({RightId:D})"];

    public IpReinstatementTests()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = Office.ToString("D"),
            ["sprk_iptype"] = Patent,
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["_sprk_familyid_value"] = Family.ToString("D"),
            ["_owningteam_value"] = Guid.NewGuid().ToString("D"),
            ["sprk_filingdate"] = "2020-03-01",
        };
        StoreRight(ClosedStage, Closed, Lapsed, version: 7);
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_creatingactioncode"] = IpCreatingActionRaiser.FilingCode;
        _caller.Rows[$"sprk_countryregion_refs({Office:D})"] = IpKeyFieldChangeTests.OfficeRow("TT");
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        SignedInAs(ActingUser);
        StageRow(Draft, "DRAFT", Planned, Unspecified, 659490006);
        StageRow(Granted, "GRANTED", Active, ActiveState, 659490003);
        StageRow(WillLapse, "WILL_LAPSE", Active, ActiveState, 659490003);
        StageRow(ClosedStage, "CLOSED", Closed, Unspecified, 659490005);
        ReasonRow(NotFiled, "NOT_FILED", nonRoutine: false, Unspecified);
        ReasonRow(Abandoned, "ABANDONED", nonRoutine: true, NotActive);
        ReasonRow(Lapsed, "LAPSED", nonRoutine: false, NotActive);
        _caller.OnPatch = () => throw new InvalidOperationException("a reinstatement never writes as the user");

        _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                RecordOwnerResolution.Owned(Guid.NewGuid()) with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        FiledUnder(_h, RightId, Family);
        _writer = WriterOver(_h);
        TransactionsCommit();

        _appOnly.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(Answer(query)));
        _appOnly.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, _, _, fields, _) => _routineWrites.Add(fields))
            .Returns(Task.CompletedTask);
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(_appOnly, _caller, RightId);
        Rights(AccessRights.Read | AccessRights.Write | AccessRights.Append);
        _onRenewals.On(_appOnly);
        _onRenewals.On(_probe);

        _gateway.Setup(g => g.RaiseReinstatementAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid, Guid, CancellationToken>((record, right, person, _) => _raises.Add((record, right, person)))
            .ReturnsAsync(IpRaiseOutcome.NoEngine);
        _gateway.Setup(g => g.RaiseReopenedAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(IpRaiseOutcome.NoEngine);
        _gateway.SetupGet(g => g.Capabilities).Returns(() => new IpRulesEngineCapabilities(false, false, _engineTakesIt));
    }

    // ── The world ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The right as the writer reads it: filed under <paramref name="family"/>.</summary>
    internal static void FiledUnder(DecisionRecordWriterTests.Harness harness, Guid right, Guid family) =>
        harness.Rows[("sprk_ipright", right)] = new Entity("sprk_ipright", right)
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", family),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", family),
        };

    /// <summary>The real writer over the harness's doubles, with a record-type catalog that has the two IP tables.</summary>
    internal static DecisionRecordWriter WriterOver(
        DecisionRecordWriterTests.Harness harness, CoreAncestorAfterWriteRestamp? restamp = null, TimeProvider? clock = null)
    {
        var catalog = new Dictionary<string, Guid>(RecordTypeCatalogStub.SpaarkeDev1, StringComparer.Ordinal)
        {
            ["sprk_ipfamily"] = Guid.NewGuid(),
            ["sprk_ipright"] = Guid.NewGuid(),
        };
        var coreAncestors = new CoreAncestorResolver(
            harness.Entities.Object,
            (_, _) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(
                CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute)
                    .Concat(CoreAncestorResolver.IntermediateRootColumns.Values.SelectMany(c => c.Select(x => x.Column))),
                StringComparer.OrdinalIgnoreCase)),
            NullLogger<CoreAncestorResolver>.Instance);
        return new DecisionRecordWriter(
            new OntologyWriterDataverseClient(() => harness.Org.Object, NullLogger<OntologyWriterDataverseClient>.Instance),
            harness.Ownership.Object, coreAncestors, harness.Entities.Object, new RecordTypeCatalogStub(catalog),
            clock ?? new FakeTimeProvider(Now), harness.Log, new GateSharingWorld().Sharing,
            restamp ?? new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    /// <summary>The clock of <see cref="Reinstate"/>.</summary>
    private readonly FakeTimeProvider _clock = new(Now);

    private void StoreRight(Guid stage, long lifecycle, Guid? closedReason, long version)
    {
        var right = StoredRight;
        right["_sprk_stageid_value"] = stage.ToString("D");
        right["sprk_lifecycle"] = lifecycle;
        right["_sprk_closedreasonid_value"] = closedReason?.ToString("D");
        right["versionnumber"] = version;
    }

    private void SignedInAs(Guid user) => _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = user.ToString("D") };

    private void StageRow(Guid id, string code, long lifecycle, long state, long stage) => _caller.Rows[$"sprk_ipstage_refs({id:D})"] = new()
    {
        ["sprk_code"] = code,
        ["sprk_iptype"] = Patent,
        ["sprk_lifecycle"] = lifecycle,
        ["sprk_st27state"] = state,
        ["sprk_st27stage"] = stage,
    };

    private void ReasonRow(Guid id, string code, bool nonRoutine, long state) => _caller.Rows[$"sprk_ipclosedreason_refs({id:D})"] = new()
    {
        ["sprk_code"] = code,
        ["sprk_nonroutine"] = nonRoutine,
        ["sprk_st27state"] = state,
        ["sprk_continuedinlaterfilings"] = false,
    };

    private void Rights(AccessRights? right) =>
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync("caller-token", "sprk_iprights", RightId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(right);

    private EntityCollection Answer(QueryExpression query)
    {
        _applicationQueries.Add(RenewalRowRights.IsWhichRows(query) ? WhichRows : query.EntityName);
        if (query.EntityName == _faultedTable)
            throw new HttpRequestException("scripted: the read failed");
        return query.EntityName switch
        {
            "sprk_iprenewal" => QueriedColumns.Of(query, new EntityCollection(_renewals)),
            "role" or "fieldpermission" when _onRenewals.Secured.Count > 0 => new EntityCollection(),
            "systemuser" when _bffUsersAreAbsent => new EntityCollection(),
            "systemuser" => QueriedColumns.Of(query, new EntityCollection(
                _bffUsers.Where(u => u.Key.Equals(query.Criteria.Conditions.Single(c => c.AttributeName == "applicationid").Values.Single()))
                    .Select(u => new Entity("systemuser", u.Value)).ToList())),
            // The statements "closed by mistake" about a right's periods, and its lasting reinstatement: a search by the right.
            "sprk_decisionrecord" when query.Criteria.Conditions.Count > 1 => _statementsFail
                ? throw new HttpRequestException("scripted: the read failed")
                : QueriedColumns.Of(query, new EntityCollection(_records.Where(r => InMemoryEntityWorld.Matches(r, query.Criteria)).ToList())),
            "sprk_decisionrecord" => QueriedColumns.Of(query,
                new EntityCollection(_records.Where(r => r.Id.Equals(query.Criteria.Conditions.Single().Values.Single())).ToList())),
            _ => throw new InvalidOperationException($"No read of {query.EntityName} was expected."),
        };
    }

    /// <summary>A renewal row the application wrote, at its computed id.</summary>
    private Entity Renewal(int period, long? outcome = null, string due = "2026-03-31", long? pipeline = null, Guid? designItem = null, string? graceEnd = null,
        string? zone = "Europe/London", int? covered = null)
    {
        var row = new Entity("sprk_iprenewal", IpRenewalRowId.RowIdOf(RightId, designItem, period))
        {
            ["createdby"] = new EntityReference("systemuser", App),
            ["sprk_rightid"] = new EntityReference("sprk_ipright", RightId),
            ["sprk_periodnumber"] = period,
            ["sprk_duedate"] = Date(due),
        };
        if (designItem is { } item) row["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", item);
        if (outcome is { } o) row["sprk_outcome"] = new OptionSetValue((int)o);
        if (pipeline is { } p) row["sprk_pipeline"] = new OptionSetValue((int)p);
        if (graceEnd is not null) row[IpRenewalPeriodWriter.GraceEndColumn] = Date(graceEnd);
        if (zone is not null) row[IpRenewalPeriodWriter.OfficeZoneColumn] = zone;
        if (covered is { } c) row[IpRenewalPeriodWriter.PeriodsCoveredColumn] = c;
        _renewals.Add(row);
        return row;
    }

    private static DateTime Date(string date) => DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private void TransactionsCommit() =>
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) =>
            {
                var transaction = (ExecuteTransactionRequest)r;
                _transactions.Add(transaction);
                Committed(transaction);
            })
            .ReturnsAsync(new ExecuteTransactionResponse());

    /// <summary>What Dataverse holds after the transaction.</summary>
    private void Committed(ExecuteTransactionRequest transaction)
    {
        var right = transaction.Requests.OfType<UpdateRequest>().Single().Target;
        StoreRight(right.GetAttributeValue<EntityReference>("sprk_stageid").Id, right.GetAttributeValue<OptionSetValue>("sprk_lifecycle").Value,
            right.GetAttributeValue<EntityReference>("sprk_closedreasonid")?.Id, Convert.ToInt64(StoredRight["versionnumber"], CultureInfo.InvariantCulture) + 1);
        _records.Add(AsStored(transaction.Requests.OfType<CreateRequest>().Single().Target));
    }

    /// <summary>The record as Dataverse stores it: created and last modified by the writer's own user, at one time.</summary>
    private static Entity AsStored(Entity created)
    {
        var stored = new Entity(created.LogicalName, created.Id);
        foreach (var (column, value) in created.Attributes)
            stored[column] = value;
        stored["createdby"] = stored["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        stored["createdon"] = stored["modifiedon"] = CreatedAt;
        return stored;
    }

    private void TransactionFaults(int code, Action<ExecuteTransactionRequest>? before = null) =>
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) =>
            {
                _transactions.Add((ExecuteTransactionRequest)r);
                before?.Invoke((ExecuteTransactionRequest)r);
            })
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = code }, "Test fault"));

    private const int DuplicateRecord = unchecked((int)0x80040237), VersionMismatch = unchecked((int)0x80060882), Generic = unchecked((int)0x80040265);

    // ── The requests ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A complete request: paid, period 5 shown.</summary>
    private static Dictionary<string, object?> Body(params (string Name, object? Value)[] changes)
    {
        var body = new Dictionary<string, object?>
        {
            ["stageId"] = Granted.ToString("D"),
            ["reinstatedOn"] = "2026-12-01",
            ["fee"] = "PAID",
            ["feeDate"] = "2026-11-20",
            ["shownLapsedPeriod"] = 5,
            ["rowVersion"] = FirstVersion,
        };
        foreach (var (name, value) in changes)
            body[name] = value;
        return body;
    }

    /// <summary>The real reader of statements, over the same application Dataverse.</summary>
    private IpClosedByMistakeReader Mistakes => IpPeriodCloseSamples.MistakeReader(_appOnly.Object, new IpReinstatementReader(
        _appOnly.Object, _ => Task.FromResult(DecisionRecordWriterTests.WriterUser), _bffUsers.Keys.ToHashSet(), NullLogger<IpReinstatementReader>.Instance));

    private Task<IResult> Reinstate(Dictionary<string, object?>? body = null, bool wired = true, CancellationToken ct = default, DecisionRecordWriter? writer = null) =>
        IpStageChange.ReinstateAsync(RightId, JsonSerializer.SerializeToElement(body ?? Body()), _caller, _appOnly.Object,
            new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), Mistakes, _log, "trace-064", ct,
            _clock, wired ? writer ?? _writer : null, Confirmed, () => _gateway.Object,
            _bffUsers.Keys.ToHashSet());

    private IpStageChange.ConfirmedRaise Confirmed => new(
        () =>
        {
            _confirmedRaises++;
            return _raiser;
        },
        "caller-token");

    private Task<IResult> Preview(string? reinstatedOn = "2026-12-01") =>
        IpStageChange.PreviewReinstatementAsync(RightId, reinstatedOn, _caller, _appOnly.Object,
            new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), Mistakes, NullLogger.Instance, "trace-064", CancellationToken.None,
            new FakeTimeProvider(Now), () => _gateway.Object);

    private Task<IResult> ChangeStage(Guid stage, Guid? closedReason = null) =>
        IpStageChange.ApplyAsync(RightId,
            JsonSerializer.SerializeToElement(new { sprk_stageid = stage.ToString("D"), sprk_closedreasonid = closedReason?.ToString("D") }),
            _caller, _appOnly.Object, new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"), _log, "trace-064",
            CancellationToken.None, new FakeTimeProvider(Now), _writer, Confirmed, () => _gateway.Object);

    private static ProblemHttpResult Problem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        problem.StatusCode.Should().Be(status);
        return problem;
    }

    /// <summary>Whether this version was already reinstated could not be read. The text does not say that nothing was changed: an earlier try of the request may have been recorded.</summary>
    private static void NotReadNow(IResult result) =>
        Problem(result, StatusCodes.Status503ServiceUnavailable, IpErrorCodes.ReinstatementRecordUnreadable).ProblemDetails.Detail
            .Should().Contain("could not be checked").And.Contain("Try again").And.NotContain("nothing was changed");

    private static void Done(IResult result) => result.Should().BeOfType<NoContent>();

    private void NothingWrittenOrRaised()
    {
        _transactions.Should().BeEmpty("a refusal never reaches the writer's transaction");
        NoOtherWriteOrRaise();
    }

    private void NoOtherWriteOrRaise()
    {
        _routineWrites.Should().BeEmpty("a reinstatement is never the routine write");
        _h.Created.Should().BeEmpty("the record is created only inside the transaction");
        _raises.Should().BeEmpty();
        _confirmedRaises.Should().Be(0);
    }

    // =====================================================================================
    // The preview
    // =====================================================================================

    [Theory]
    [InlineData(null, true)]                  // no outcome yet
    [InlineData(IpFactCodes.OutcomeOnHold, true)]
    [InlineData(IpFactCodes.OutcomeAbandoned, false)]
    public async Task ThePreview_AnswersTheLapsedPeriod_WhetherItIsOpen_AndTheRowVersion_AndWritesNothing(long? outcome, bool open)
    {
        Renewal(4, IpFactCodes.OutcomePaid, due: "2025-03-31");
        Renewal(5, outcome, due: "2026-03-31", pipeline: IpRenewalDecisionRules.PipelineLapsed);

        (await Preview()).Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>().Which.Value
            .Should().Be(new IpStageChange.ReinstatementPreview(5, "2026-03-31", open, HasDesignItemRows: false, FirstVersion));

        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task ThePreview_WithNoLapsedPeriod_SaysSo_AndTellsOfDesignItemRows()
    {
        Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed, designItem: DesignItem);

        (await Preview()).Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>().Which.Value
            .Should().Be(new IpStageChange.ReinstatementPreview(null, null, null, HasDesignItemRows: true, FirstVersion));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("01/12/2026")]
    [InlineData("2026-12-11")] // after today everywhere
    public async Task ThePreview_NeedsADateThatIsNotInTheFuture_BeforeAnyRead(string? date)
    {
        Problem(await Preview(date), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid);
        _caller.Reads.Should().BeEmpty();
    }

    /// <summary>At 10:00 UTC on 9 December it is already the 10th in UTC+14, and nowhere the 11th.</summary>
    [Theory]
    [InlineData("2026-12-10", true)]
    [InlineData("2026-12-11", false)]
    public async Task ADateThatIsTodayOnlyInTheEarliestTimeZone_IsAccepted_AndTheDayAfterItIsNot(string date, bool accepted)
    {
        Renewal(5);
        var paid = Body(("feeDate", date));
        var decided = Body(("reinstatedOn", date));

        if (accepted)
        {
            (await Preview(date)).Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>();
            Done(await Reinstate(Body(("reinstatedOn", date), ("feeDate", date))));
            return;
        }

        Problem(await Preview(date), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid);
        Problem(await Reinstate(paid), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid);
        Problem(await Reinstate(decided), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid);
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData(AccessRights.Read | AccessRights.Append)]
    [InlineData(AccessRights.None)]
    public async Task ThePreview_ForACallerWithoutWrite_IsTheOne403_BeforeTheHistoryIsRead(AccessRights rights)
    {
        Rights(rights);

        Problem(await Preview(), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
        _applicationQueries.Should().BeEmpty();
    }

    [Fact]
    public async Task ThePreview_OfARightThatIsNotLapsed_IsRefused()
    {
        StoreRight(ClosedStage, Closed, Abandoned, version: 7);

        Problem(await Preview(), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementNotLapsed);
        _applicationQueries.Should().Equal(WhichRows);
    }

    [Fact]
    public async Task ThePreview_WithAHistoryThatCannotBeRead_IsARetryableRefusal()
    {
        _faultedTable = "sprk_iprenewal";
        Problem(await Preview(), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalHistoryUnreadable);
    }

    // =====================================================================================
    // A period stated as closed by mistake (close a renewal period by hand, slice S7)
    // =====================================================================================

    /// <summary>Period 5, closed by a person as paid by another channel, and the trusted statement that this was a mistake.</summary>
    private Entity AStatedMistake(bool stated = true)
    {
        var row = Renewal(5, IpFactCodes.OutcomePaidOtherChannel);
        (row["createdon"], row["sprk_decidedon"]) = (IpPeriodCloseSamples.RowCreatedAt, IpPeriodCloseSamples.ClosedAt);
        var record = IpPeriodCloseSamples.Record(IpPeriodCloseSamples.Mistake(RightId, 5), writer: DecisionRecordWriterTests.WriterUser);
        if (stated)
            _records.Add(record);
        return record;
    }

    private async Task<(int? Period, string? Due, bool? Open)> Shown()
    {
        var shown = (await Preview()).Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>().Subject.Value!;
        return (shown.LapsedPeriod, shown.LapsedPeriodDueDate, shown.LapsedPeriodOpen);
    }

    [Fact]
    public async Task APeriodClosedByHand_IsNotTheLapsedOne_UntilItIsStatedAsAMistake()
    {
        var statement = AStatedMistake(stated: false);
        (await Shown()).Should().Be((null, null, null));

        _records.Add(statement);
        (await Shown()).Should().Be((5, "2026-03-31", false));

        Done(await Reinstate());
        (RecordedFacts().Answers.LapsedPeriod, RecordedFacts().LapsedPeriodOpen).Should().Be((5, false));
    }

    /// <summary>What the reinstatement was shown before the statement no longer holds after it.</summary>
    [Fact]
    public async Task AStatementMadeInBetween_IsAnotherLapsedPeriod_AndTheRequestIsAConflict()
    {
        AStatedMistake();

        Problem(await Reinstate(Body(("shownLapsedPeriod", null))), StatusCodes.Status409Conflict, IpErrorCodes.ReinstatementPeriodChanged);
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // its facts cannot be read, so it names no period
    public async Task AStatementThatIsNotTrusted_CountsAsOneThatIs(bool unreadable)
    {
        var statement = AStatedMistake();
        if (unreadable)
            statement["sprk_factsnapshot"] = "{}";
        else
            IpReinstatementSamples.ChangedForAPerson(statement);

        (await Shown()).Should().Be((5, "2026-03-31", false));
    }

    [Fact]
    public async Task StatementsThatCannotBeRead_AreARetryableRefusal_AndNeverNoStatement()
    {
        AStatedMistake();
        _statementsFail = true;

        foreach (var refused in new[] { await Preview(), await Reinstate(), await Reinstate(Body(("shownLapsedPeriod", null))) })
            Problem(refused, StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalHistoryUnreadable);
        NothingWrittenOrRaised();
    }

    /// <summary>The stage route goes by the row's own lapse: a stated mistake alone is none, so the closed reason can be corrected.</summary>
    [Fact]
    public async Task AStatedMistakeAlone_AsksForNoReinstatement_WhenTheClosedReasonIsCorrected()
    {
        AStatedMistake();
        Done(await ChangeStage(ClosedStage, NotFiled));

        StoreRight(ClosedStage, Closed, Lapsed, version: 7);
        Renewal(4, pipeline: IpRenewalDecisionRules.PipelineLapsed);
        Problem(await ChangeStage(ClosedStage, NotFiled), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementRequired);
    }

    // =====================================================================================
    // The earliest date of the office's decision: one rule for the preview and the reinstatement
    // =====================================================================================

    /// <summary>A date the right does not have sets no bound, and the date its filing type does not run from never counts.</summary>
    [Theory]
    [InlineData(IpCreatingActionRaiser.FilingCode, "2026-12-01", null, null)] // the same day
    [InlineData(IpCreatingActionRaiser.FilingCode, "2026-12-02", null, "filing date")]
    [InlineData(IpCreatingActionRaiser.FilingCode, "2020-03-01", "2026-12-02", null)]
    [InlineData(IpCreatingActionRaiser.NationalPhaseEntryCode, "2020-03-01", "2026-12-01", null)]
    [InlineData(IpCreatingActionRaiser.NationalPhaseEntryCode, "2020-03-01", "2026-12-02", "national-phase entry date")]
    [InlineData(IpCreatingActionRaiser.NationalPhaseEntryCode, "2026-12-02", "2020-03-01", null)]
    [InlineData(IpCreatingActionRaiser.NoActionSentinel, "2026-12-02", null, "filing date")]
    [InlineData(IpCreatingActionRaiser.NoActionSentinel, null, "2026-12-02", null)]
    public async Task ADecisionBeforeTheDateTheRightStartsFrom_IsRefused_BeforeTheHistoryIsRead(
        string code, string? filing, string? entry, string? refusedFor)
    {
        Renewal(5);
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_creatingactioncode"] = code;
        StoredRight["sprk_filingdate"] = filing;
        StoredRight["sprk_nationalphaseentrydate"] = entry;

        var preview = await Preview();
        if (refusedFor is null)
        {
            preview.Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>();
            Done(await Reinstate());
            return;
        }

        foreach (var refused in new[] { preview, await Reinstate() })
        {
            Problem(refused, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid)
                .ProblemDetails.Detail.Should().Be($"'reinstatedOn' cannot be before the right's {refusedFor}.");
        }

        _applicationQueries.Should().NotContain("sprk_iprenewal");
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task ThePreview_OfARightWithoutTheDateItNeeds_SetsNoBound()
    {
        Renewal(5);
        StoredRight["sprk_filingdate"] = null;

        (await Preview()).Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>();
    }

    [Theory]
    [InlineData("the filing type")]
    [InlineData("the date")]
    public async Task WhenTheRightsDateCannotBeRead_NothingIsAnswered(string what)
    {
        Renewal(5);
        switch (what)
        {
            case "the filing type": _caller.Faulted.Add($"sprk_ipfilingtype_refs({FilingType:D})"); break;
            default: StoredRight["sprk_filingdate"] = "1 March 2020"; break;
        }

        Problem(await Preview(), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        (await Reinstate()).Should().BeOfType<ProblemHttpResult>();
        _applicationQueries.Should().NotContain("sprk_iprenewal");
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData("2026-12-02", true)]
    [InlineData("2026-12-01", false)] // the same day
    [InlineData(null, false)]         // a row without a due date sets no bound
    public async Task ADecisionBeforeTheLapsedPeriodWasDue_IsRefused(string? due, bool refused)
    {
        var row = Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);
        if (due is null)
            row.Attributes.Remove("sprk_duedate");
        else
            row["sprk_duedate"] = Date(due);

        var preview = await Preview();
        if (!refused)
        {
            preview.Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>().Which.Value!.LapsedPeriod.Should().Be(5);
            Done(await Reinstate());
            return;
        }

        foreach (var answer in new[] { preview, await Reinstate() })
        {
            Problem(answer, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid)
                .ProblemDetails.Detail.Should().Be("'reinstatedOn' cannot be before the due date of the lapsed renewal period.");
        }

        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task ALapsedRowWithALaterPaidPeriod_SetsNoBound()
    {
        Renewal(5, due: "2026-12-02", pipeline: IpRenewalDecisionRules.PipelineLapsed);
        Renewal(6, IpFactCodes.OutcomePaid, due: "2027-12-02");

        (await Preview()).Should().BeOfType<Ok<IpStageChange.ReinstatementPreview>>().Which.Value!.LapsedPeriod.Should().BeNull();
        Done(await Reinstate(Body(("shownLapsedPeriod", null))));
    }

    [Fact]
    public async Task ARepeat_IsDecidedByItsRecord_BeforeTheRightsDates()
    {
        var row = Renewal(5);
        Done(await Reinstate());
        StoredRight["sprk_filingdate"] = "2026-12-05";
        row["sprk_duedate"] = Date("2026-12-05");
        row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed);

        Done(await Reinstate());
        _raises.Should().HaveCount(2);
    }

    // =====================================================================================
    // The reinstatement: one transaction, the right and one record
    // =====================================================================================

    [Fact]
    public async Task AReinstatement_WritesTheRightAndOneRecord_InOneTransaction_ThenRaisesBoth()
    {
        Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);

        Done(await Reinstate());

        var transaction = _transactions.Should().ContainSingle().Subject;
        transaction.Requests.Should().HaveCount(2);
        var update = transaction.Requests[0].Should().BeOfType<UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.Id.Should().Be(RightId);
        update.Target.RowVersion.Should().Be(FirstVersion);
        update.Target.Attributes.Keys.Should().BeEquivalentTo(IpStageChange.NonRoutineCloseColumns);
        update.Target.GetAttributeValue<EntityReference>("sprk_stageid").Id.Should().Be(Granted);
        update.Target.GetAttributeValue<OptionSetValue>("sprk_lifecycle").Value.Should().Be((int)Active);
        update.Target["sprk_closedreasonid"].Should().BeNull("the closed reason is cleared");
        update.Target.GetAttributeValue<EntityReference>(IpKeyChangePerson.Column).Should().Be(new EntityReference("systemuser", ActingUser));

        var record = transaction.Requests[1].Should().BeOfType<CreateRequest>().Which.Target;
        record.LogicalName.Should().Be("sprk_decisionrecord");
        record.Id.Should().Be(IpReinstateDecisionKey.RecordIdOf(RightId, FirstVersion));
        record.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-reinstate");
        record.GetAttributeValue<EntityReference>("sprk_regardingipright").Id.Should().Be(RightId);
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(ActingUser);
        IpReinstatementFacts.Parse(record.GetAttributeValue<string>("sprk_factsnapshot")).Should().Be(new IpReinstatementFacts(
            RightId, FirstVersion, "LAPSED", "GRANTED",
            new IpReinstatementAnswers(Granted, new DateOnly(2026, 12, 1), "PAID", new DateOnly(2026, 11, 20), null, 5),
            LapsedPeriodOpen: true, HasDesignItemRows: false));

        _routineWrites.Should().BeEmpty();
        _h.Created.Should().BeEmpty();
        _raises.Should().Equal((record.Id, RightId, ActingUser));
        _confirmedRaises.Should().Be(1);
    }

    [Fact]
    public async Task TheRecord_SaysThatTheLapsedPeriodWasNotOpen()
    {
        Renewal(5, IpFactCodes.OutcomeAbandoned, pipeline: IpRenewalDecisionRules.PipelineLapsed);

        Done(await Reinstate());

        RecordedFacts().LapsedPeriodOpen.Should().BeFalse();
    }

    [Fact]
    public async Task WithNoLapsedPeriodShownAndNoneFound_TheRecordSaysNone_AndTellsOfDesignItemRows()
    {
        Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed, designItem: DesignItem);

        Done(await Reinstate(Body(("shownLapsedPeriod", null))));

        var facts = RecordedFacts();
        facts.Answers.LapsedPeriod.Should().BeNull();
        facts.LapsedPeriodOpen.Should().BeNull();
        facts.HasDesignItemRows.Should().BeTrue();
    }

    [Theory]
    [InlineData("NOT_PAID", "2027-02-01", "PAY_BY")]
    [InlineData("NOT_PAID", "2027-02-01", "FOLLOW_UP")]
    [InlineData("NOT_APPLICABLE", null, null)]
    public async Task EachFeeAnswer_IsRecorded(string fee, string? date, string? kind)
    {
        Renewal(5);

        Done(await Reinstate(Body(("fee", fee), ("feeDate", date), ("feeDateKind", kind))));

        var answers = RecordedFacts().Answers;
        (answers.Fee, answers.FeeDate is { } d ? IpReinstatementFacts.Text(d) : null, answers.FeeDateKind).Should().Be((fee, date, kind));
    }

    private IpReinstatementFacts RecordedFacts() =>
        IpReinstatementFacts.Parse(_transactions.Single().Requests.OfType<CreateRequest>().Single().Target.GetAttributeValue<string>("sprk_factsnapshot"))!;

    // =====================================================================================
    // Refusals before the write
    // =====================================================================================

    public static TheoryData<string, string> InvalidRequests() => new()
    {
        { "{\"fee\":null}", "'fee'" },
        { "{\"fee\":\"paid\"}", "'fee'" },
        { "{\"fee\":\"MAYBE\"}", "'fee'" },
        { "{\"reinstatedOn\":null}", "'reinstatedOn'" },
        { "{\"reinstatedOn\":\"1 December 2026\"}", "'reinstatedOn'" },
        { "{\"reinstatedOn\":\"2026-12-11\"}", "'reinstatedOn' cannot be in the future" },
        { "{\"feeDate\":null}", "'feeDate' is required" },
        { "{\"feeDate\":\"2026-12-11\"}", "'feeDate' cannot be in the future" },
        { "{\"feeDateKind\":\"PAY_BY\"}", "'feeDateKind'" },
        { "{\"fee\":\"NOT_PAID\"}", "'feeDateKind'" },
        { "{\"fee\":\"NOT_PAID\",\"feeDate\":null,\"feeDateKind\":\"PAY_BY\"}", "'feeDate' is required" },
        { "{\"fee\":\"NOT_PAID\",\"feeDateKind\":\"SOON\"}", "'feeDateKind'" },
        { "{\"fee\":\"NOT_APPLICABLE\"}", "are not sent" },
        { "{\"fee\":\"NOT_APPLICABLE\",\"feeDate\":null,\"feeDateKind\":\"FOLLOW_UP\"}", "are not sent" },
        { "{\"stageId\":null}", "'stageId'" },
        { "{\"stageId\":\"00000000-0000-0000-0000-000000000000\"}", "'stageId'" },
        { "{\"shownLapsedPeriod\":\"5\"}", "'shownLapsedPeriod'" },
        { "{\"shownLapsedPeriod\":0}", "'shownLapsedPeriod'" },
        { "{\"rowVersion\":7}", "'rowVersion'" },
        { "{\"rowVersion\":\"-7\"}", "'rowVersion'" },
        { "{\"lapsedPeriod\":5}", "'lapsedPeriod' is not part of" },
        { "{\"sprk_lifecycle\":1}", "'sprk_lifecycle' is not part of" },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task ARequestThatIsNotComplete_IsRefused_BeforeAnyRead(string changes, string words)
    {
        Renewal(5);
        var body = Body();
        foreach (var change in JsonDocument.Parse(changes).RootElement.EnumerateObject())
            body[change.Name] = change.Value;

        Problem(await Reinstate(body), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid).ProblemDetails.Detail.Should().Contain(words);

        _caller.Reads.Should().BeEmpty();
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData("stageId")]
    [InlineData("reinstatedOn")]
    [InlineData("fee")]
    [InlineData("feeDate")]
    [InlineData("shownLapsedPeriod")]
    [InlineData("rowVersion")]
    public async Task ARequiredPropertyThatIsLeftOut_IsRefused(string name)
    {
        var body = Body();
        body.Remove(name);

        Problem(await Reinstate(body), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementInvalid).ProblemDetails.Detail.Should().Contain($"'{name}'");
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData(AccessRights.Read | AccessRights.Append)]
    [InlineData(AccessRights.Read | AccessRights.Write)]
    [InlineData(AccessRights.None)]
    public async Task ACallerWithoutWriteAndAppend_IsTheOne403_BeforeAnyRuleAndTheHistory(AccessRights rights)
    {
        Rights(rights);
        StoreRight(ClosedStage, Closed, Abandoned, version: 9); // every later rule would refuse this one too

        Problem(await Reinstate(), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);

        _applicationQueries.Should().BeEmpty("no record and no renewal is read for someone who may not change the right");
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task ACallerWithoutAppendToOnTheStage_IsTheSame403()
    {
        Renewal(5);
        _caller.NoAppendToPrivilege.Add("sprk_ipstage_ref");

        Problem(await Reinstate(), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task ARightTheCallerCannotRead_IsTheUniform404()
    {
        _caller.Denied.Add($"sprk_iprights({RightId:D})");

        Problem(await Reinstate(), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData("active")]
    [InlineData("planned")]
    [InlineData("closed for another reason")]
    [InlineData("closed with no reason")]
    public async Task ARightThatIsNotLapsed_IsRefused(string state)
    {
        Renewal(5);
        switch (state)
        {
            case "active": StoreRight(Granted, Active, null, 7); break;
            case "planned": StoreRight(Draft, Planned, null, 7); break;
            case "closed for another reason": StoreRight(ClosedStage, Closed, Abandoned, 7); break;
            default: StoreRight(ClosedStage, Closed, null, 7); break;
        }

        Problem(await Reinstate(), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementNotLapsed);
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData("WILL_LAPSE")]
    [InlineData("DRAFT")]
    [InlineData("CLOSED")]
    public async Task AStageThatIsNotActive_OrWillLapse_IsRefused(string stage)
    {
        Renewal(5);
        var id = stage switch { "WILL_LAPSE" => WillLapse, "DRAFT" => Draft, _ => ClosedStage };

        Problem(await Reinstate(Body(("stageId", id.ToString("D")))), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementStageNotActive);
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task AMissingRequiredLink_StopsTheReinstatement_AsItStopsAStageChange()
    {
        Renewal(5);
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"]["sprk_requiredlinktypes"] = "MADRID_BASIC";

        Problem(await Reinstate(), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task AMissingBaseDate_StopsTheReinstatement_AsItStopsAStageChange()
    {
        Renewal(5);
        StoredRight["sprk_filingdate"] = null;

        Problem(await Reinstate(), StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired);
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task AChangedRowVersion_IsAConflict()
    {
        Renewal(5);
        StoredRight["versionnumber"] = 8L;

        Problem(await Reinstate(), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData(5, 6)]
    [InlineData(5, null)]
    [InlineData(null, 5)]
    public async Task APeriodThatIsNotTheOneShown_IsAConflict_ThatSaysLookAgain(int? found, int? shown)
    {
        if (found is { } period)
            Renewal(period);

        Problem(await Reinstate(Body(("shownLapsedPeriod", shown))), StatusCodes.Status409Conflict, IpErrorCodes.ReinstatementPeriodChanged)
            .ProblemDetails.Detail.Should().Contain("Look again");
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData(true)]  // the read fails
    [InlineData(false)] // a row in it cannot be judged
    public async Task AHistoryThatCannotBeRead_IsARetryableRefusal_AndNothingIsWritten(bool readFails)
    {
        if (readFails)
            _faultedTable = "sprk_iprenewal";
        else
            Renewal(5)["sprk_outcome"] = new OptionSetValue(1);

        Problem(await Reinstate(), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalHistoryUnreadable);
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task NoDecisionRecordWriter_IsCheckFailed_AndNothingIsWritten()
    {
        Renewal(5);
        Problem(await Reinstate(wired: false), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingWrittenOrRaised();
    }

    // =====================================================================================
    // Both or neither, and the raises after the commit
    // =====================================================================================

    [Fact]
    public async Task WhenOneOfTheTwoWritesFails_NeitherLands_AndNothingIsRaised()
    {
        Renewal(5);
        TransactionFaults(Generic);

        Problem(await Reinstate(), StatusCodes.Status500InternalServerError, IpErrorCodes.ReinstatementNotConfirmed);

        _transactions.Should().ContainSingle().Which.Requests.Should().HaveCount(2, "both writes rode in the transaction that failed");
        _h.Org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        _h.Org.Verify(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
        NoOtherWriteOrRaise();
    }

    /// <summary>The filing type or the parent the caller's read does not hold: as for a stage it does not hold, before any rule, with nothing written.</summary>
    [Theory]
    [InlineData("_sprk_filingtypeid_value")]
    [InlineData("_sprk_parentrightid_value")]
    public async Task AFilingTypeOrParentTheCallersReadDoesNotHold_IsCheckFailed_AndNothingIsWritten(string column)
    {
        Renewal(5);
        StoredRight["_sprk_parentrightid_value"] = Guid.NewGuid().ToString("D");
        _caller.Masked.Add(column);

        Problem(await Reinstate(), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("The record could not be checked, so nothing was changed. Ask your administrator to check the record.");

        _transactions.Should().BeEmpty();
        NoOtherWriteOrRaise();
    }

    /// <summary>After a failed transaction it is not known whether it committed, and the answer has a code of its own; after any other refusal nothing was
    /// sent or Dataverse took nothing, and the answer says so.</summary>
    [Theory]
    [InlineData("the transaction fails", false)]
    [InlineData("the transaction times out", false)]
    [InlineData("Dataverse refuses one of the two writes by its number", true)]
    [InlineData("Dataverse refuses for lack of a privilege", true)]
    [InlineData("the record's owner is refused", true)]
    [InlineData("the writer cannot be reached", true)]
    public async Task AFailedReinstatement_SaysThatNothingWasChanged_OnlyWhenThatIsKnown(string what, bool known)
    {
        Renewal(5);
        switch (what)
        {
            case "the transaction fails": TransactionFaults(Generic); break;
            case "the transaction times out":
                _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("scripted"));
                break;
            case "Dataverse refuses one of the two writes by its number":
                _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new FaultException<OrganizationServiceFault>(new ExecuteTransactionFault { ErrorCode = Generic, FaultedRequestIndex = 1 }, "scripted"));
                break;
            case "Dataverse refuses for lack of a privilege": TransactionFaults(unchecked((int)0x80040220)); break;
            case "the writer cannot be reached": _h.WhoAmIFault = new HttpRequestException("scripted"); break;
            default:
                _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureOwnerTeamUnresolved, "scripted"));
                break;
        }

        var detail = Problem(await Reinstate(), StatusCodes.Status500InternalServerError, known ? IpErrorCodes.CheckFailed : IpErrorCodes.ReinstatementNotConfirmed)
            .ProblemDetails.Detail;

        if (known)
            detail.Should().Contain("nothing was changed").And.NotContain("may already be reinstated");
        else
            detail.Should().Contain("may already be reinstated").And.NotContain("nothing was changed");
        if (what is "the writer cannot be reached" or "the record's owner is refused")
            _transactions.Should().BeEmpty("nothing was sent");
        _log.Entries.Should().NotContain(e => e.Message.Contains("scripted"), "a log line carries ids and codes");
        NoOtherWriteOrRaise();
    }

    /// <summary>The answer to a commit is lost, whether or not Dataverse took it. The identical request, sent again, succeeds, and there is one record.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACommitWhoseAnswerIsLost_IsNotConfirmed_AndTheIdenticalRequestAgainSucceeds_WithOneRecord(bool landed)
    {
        Renewal(5);
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((sent, _) =>
            {
                _transactions.Add((ExecuteTransactionRequest)sent);
                if (landed)
                    Committed((ExecuteTransactionRequest)sent);
            })
            .ThrowsAsync(new TimeoutException("scripted"));

        Problem(await Reinstate(), StatusCodes.Status500InternalServerError, IpErrorCodes.ReinstatementNotConfirmed);
        _transactions.Should().ContainSingle();
        _records.Should().HaveCount(landed ? 1 : 0, "the test's premise");
        NoOtherWriteOrRaise();

        TransactionsCommit();
        Done(await Reinstate());

        _transactions.Should().HaveCount(landed ? 1 : 2, "a reinstatement that is recorded is not written again");
        var record = _records.Should().ContainSingle().Subject;
        _raises.Should().Equal((record.Id, RightId, ActingUser));
        _confirmedRaises.Should().Be(1);
    }

    [Fact]
    public async Task ARightThatChangesBeforeTheWrite_IsAConflict_AndNothingIsRaised()
    {
        Renewal(5);
        TransactionFaults(VersionMismatch);

        Problem(await Reinstate(), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        NoOtherWriteOrRaise();
    }

    [Fact]
    public async Task ACallerWhoDisconnectsDuringTheTransaction_StopsNothingThatFollowsIt()
    {
        Renewal(5);
        using var request = new CancellationTokenSource();
        var secureTeam = Guid.NewGuid();
        _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordOwnerResolution.Owned(secureTeam) with { IsSecureOwner = true });
        // Dataverse commits, the caller goes away, and the call answers as the SDK does for the token it was given.
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Returns((OrganizationRequest sent, CancellationToken token) =>
            {
                _transactions.Add((ExecuteTransactionRequest)sent);
                Committed((ExecuteTransactionRequest)sent);
                request.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult<OrganizationResponse>(new ExecuteTransactionResponse());
            });
        var ownerReadBack = 0;
        _h.Org.Setup(o => o.RetrieveAsync("sprk_decisionrecord", It.IsAny<Guid>(), It.IsAny<ColumnSet>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, ColumnSet _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                ownerReadBack++;
                return Task.FromResult(new Entity(table, id) { ["owningteam"] = new EntityReference("team", secureTeam) });
            });

        Done(await Reinstate(ct: request.Token));

        request.IsCancellationRequested.Should().BeTrue();
        _transactions.Should().ContainSingle();
        var record = _records.Should().ContainSingle().Subject;
        ownerReadBack.Should().Be(1, "a secure record's owner is read back after the transaction");
        _raises.Should().Equal((record.Id, RightId, ActingUser));
        _confirmedRaises.Should().Be(1);
    }

    [Fact]
    public async Task TheCreatingActionsRaise_GetsTheActingUser()
    {
        Renewal(5);
        var raised = new List<(Guid Right, IpCreatingTrigger Trigger, Guid Person)>();
        _raiser = RaiserOver(raised);

        Done(await Reinstate());

        raised.Should().Equal((RightId, IpCreatingTrigger.Confirmed, ActingUser));
    }

    /// <summary>The real raiser over the application's Dataverse: the right, its filing type's code, and no Action yet.</summary>
    private IpCreatingActionRaiser RaiserOver(List<(Guid Right, IpCreatingTrigger Trigger, Guid Person)> raised)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => query.EntityName switch
            {
                "sprk_ipright" => new EntityCollection(
                [
                    new Entity("sprk_ipright", RightId)
                    {
                        ["sprk_familyid"] = new EntityReference("sprk_ipfamily", Family),
                        ["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", FilingType),
                        ["sprk_filingdate"] = Date("2020-03-01"),
                    },
                ]),
                "sprk_ipfilingtype_ref" => new EntityCollection(
                    [new Entity("sprk_ipfilingtype_ref", FilingType) { ["sprk_creatingactioncode"] = IpCreatingActionRaiser.FilingCode }]),
                _ => new EntityCollection(),
            });
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ReturnsAsync((Entity row, CancellationToken _) => row.Id);
        _probe.Setup(p => p.GetCallerRightsAsync("caller-token", "sprk_iprights", RightId, It.IsAny<CancellationToken>())).ReturnsAsync(AccessRights.AppendTo);
        _gateway.Setup(g => g.RaiseCreatingActionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<IpCreatingTrigger>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid, Guid?, IpCreatingTrigger, Guid, CancellationToken>((_, right, _, trigger, person, _) => raised.Add((right, trigger, person)))
            .ReturnsAsync(IpRaiseOutcome.NoEngine);
        return new IpCreatingActionRaiser(entities.Object, _probe.Object,
            new IpCreatingActionWriter(entities.Object, new RecordOwnershipResolverDouble(), new CoreAncestorStamping.StampWorld().AfterWriteRestamp,
                NullLogger<IpCreatingActionWriter>.Instance),
            _gateway.Object, NullLogger<IpCreatingActionRaiser>.Instance);
    }

    [Fact]
    public async Task ARaiseThatFails_NeverChangesTheAnswer()
    {
        Renewal(5);
        _gateway.Setup(g => g.RaiseReinstatementAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("scripted"));

        Done(await Reinstate());
        _transactions.Should().ContainSingle();
    }

    // =====================================================================================
    // A repeat
    // =====================================================================================

    [Fact]
    public async Task TheSameRequestAgain_AfterTheFirstMovedTheRightsVersion_IsSuccess_WritesNoSecondRecord_AndRaisesAgain()
    {
        Renewal(5);
        Done(await Reinstate());
        StoredRight["versionnumber"].Should().Be(8L, "the first try moved the version");

        Done(await Reinstate());

        _transactions.Should().ContainSingle("a repeat writes nothing");
        _records.Should().ContainSingle();
        _raises.Should().HaveCount(2).And.OnlyContain(r => r.Equals(_raises[0]));
        _confirmedRaises.Should().Be(2);
    }

    /// <summary>A repeat on a right that is still active raises both (<see cref="TheSameRequestAgain_AfterTheFirstMovedTheRightsVersion_IsSuccess_WritesNoSecondRecord_AndRaisesAgain"/>).</summary>
    [Theory]
    [InlineData("LAPSED")]
    [InlineData("ABANDONED")]
    public async Task ARepeat_OnARightThatIsClosedAgain_IsSuccess_AndRaisesNothing(string reason)
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        StoreRight(ClosedStage, Closed, reason == "LAPSED" ? Lapsed : Abandoned, version: 20);

        Done(await Reinstate());

        _transactions.Should().ContainSingle();
        NoOtherWriteOrRaise();
        _log.Messages.Should().ContainSingle(m => m.Contains(ClosedAgain));
    }

    private const string ClosedAgain = "the right is closed again";

    /// <summary>The first try commits between the repeat's read of the right and its read of the record: Closed is what the right was before.</summary>
    [Fact]
    public async Task ARepeatThatReadTheRight_BeforeTheFirstTryCommitted_IsSuccess_WritesNothing_AndRaisesBoth()
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        _log.Entries.Clear();
        StoreRight(ClosedStage, Closed, Lapsed, version: 7);

        Done(await Reinstate());

        _transactions.Should().ContainSingle("the repeat writes nothing");
        _raises.Should().Equal((_records.Single().Id, RightId, ActingUser));
        _confirmedRaises.Should().Be(1);
        _log.Messages.Should().NotContain(m => m.Contains(ClosedAgain));
    }

    public static TheoryData<string, string> OtherAnswers() => new()
    {
        { "fee", "{\"fee\":\"NOT_APPLICABLE\",\"feeDate\":null}" },
        { "fee date", "{\"feeDate\":\"2026-11-21\"}" },
        { "date", "{\"reinstatedOn\":\"2026-12-02\"}" },
        { "stage", $"{{\"stageId\":\"{Draft:D}\"}}" },
        { "period", "{\"shownLapsedPeriod\":4}" },
    };

    [Theory]
    [MemberData(nameof(OtherAnswers))]
    public async Task ARepeatWithAnotherAnswer_IsAlreadyReinstated(string what, string changes)
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        var body = Body();
        foreach (var change in JsonDocument.Parse(changes).RootElement.EnumerateObject())
            body[change.Name] = change.Value;

        Problem(await Reinstate(body), StatusCodes.Status409Conflict, IpErrorCodes.AlreadyReinstated);

        _transactions.Should().ContainSingle(what);
        NoOtherWriteOrRaise();
    }

    [Fact]
    public async Task ARepeatByAnotherPerson_IsAlreadyReinstated()
    {
        Renewal(5);
        Done(await Reinstate());
        SignedInAs(AnotherUser);

        Problem(await Reinstate(), StatusCodes.Status409Conflict, IpErrorCodes.AlreadyReinstated);
        _raises.Should().ContainSingle();
    }

    [Fact]
    public async Task ARepeatByACallerWhoNoLongerMayWrite_IsTheOne403()
    {
        Renewal(5);
        Done(await Reinstate());
        _applicationQueries.Clear();
        Rights(AccessRights.Read);

        Problem(await Reinstate(), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
        _applicationQueries.Should().BeEmpty();
        _raises.Should().ContainSingle();
    }

    [Theory]
    [InlineData("created by the application")]
    [InlineData("created for a person")]
    [InlineData("changed by a person")]
    [InlineData("changed for a person")]
    public async Task ARecordThatIsNotTheApplicationsOwn_NeverMakesARepeatSucceed(string how)
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        Spoil(_records.Single(), how);

        Problem(await Reinstate(), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
        _transactions.Should().ContainSingle();
        NoOtherWriteOrRaise();
    }

    [Fact]
    public async Task ARecordAtTheId_ThatIsNotTheWritersOwn_OnARightThatDidNotChange_BlocksTheReinstatement_AndSaysSo()
    {
        Renewal(5);
        Done(await Reinstate());
        _transactions.Clear();
        _raises.Clear();
        _confirmedRaises = 0;
        Spoil(_records.Single(), "created by the application");
        StoreRight(ClosedStage, Closed, Lapsed, version: 7); // no try of this request committed

        Problem(await Reinstate(), StatusCodes.Status500InternalServerError, IpErrorCodes.ReinstatementBlockedByExistingRecord)
            .ProblemDetails.Detail.Should().Contain("administrator");
        NothingWrittenOrRaised();
    }

    private static void Spoil(Entity record, string how)
    {
        switch (how)
        {
            case "created by the application": record["createdby"] = new EntityReference("systemuser", App); break;
            case "created for a person": record["createdonbehalfby"] = new EntityReference("systemuser", ActingUser); break;
            case "changed by a person": record["modifiedby"] = new EntityReference("systemuser", AnotherUser); break;
            default: record["modifiedonbehalfby"] = new EntityReference("systemuser", AnotherUser); break;
        }
    }

    [Fact]
    public async Task ARepeat_AfterEitherOfTheBffsUsersChangedTheRecordsOwner_IsStillASuccess()
    {
        Renewal(5);
        Done(await Reinstate());

        foreach (var bff in _bffUsers.Values)
        {
            _records.Single()["modifiedby"] = new EntityReference("systemuser", bff);
            _records.Single()["modifiedon"] = CreatedAt.AddDays(1);
            Done(await Reinstate());
        }

        _transactions.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARepeat_WhenTheLastChangerCannotBeCheckedNow_IsARetryableRefusal(bool faults)
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        _records.Single()["modifiedby"] = new EntityReference("systemuser", App);
        if (faults)
            _faultedTable = "systemuser";
        else
            _bffUsers.Clear();

        NotReadNow(await Reinstate());
        NoOtherWriteOrRaise();
    }

    /// <summary>No BFF identity in the configuration or the environment has a log code of its own, once; a look-up that failed does not carry it. The
    /// answer is the same for all three.</summary>
    [Theory]
    [InlineData("none is configured", 1)]
    [InlineData("none has a user in the environment", 1)]
    [InlineData("the look-up fails", 0)]
    public async Task ARepeat_WhenNoBffIdentityIsKnown_LogsItsOwnCodeOnce(string why, int times)
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        _log.Entries.Clear();
        _records.Single()["modifiedby"] = new EntityReference("systemuser", App);
        switch (why)
        {
            case "none is configured": _bffUsers.Clear(); break;
            case "none has a user in the environment": _bffUsersAreAbsent = true; break;
            default: _faultedTable = "systemuser"; break;
        }

        NotReadNow(await Reinstate());

        NoOtherWriteOrRaise();
        var logged = _log.Entries.Where(e => e.Message.Contains("application_decision_record.no_bff_identity")).ToList();
        logged.Should().HaveCount(times);
        logged.Count(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error && e.Message.Contains(_records.Single().Id.ToString("D"))).Should().Be(times);
    }

    [Fact]
    public async Task WhetherItIsRecordedAlready_CannotBeRead_IsARetryableRefusal_AndNothingIsWritten()
    {
        Renewal(5);
        _faultedTable = "sprk_decisionrecord";

        NotReadNow(await Reinstate());
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task ARepeat_WhenTheWritersIdentityIsNotKnown_IsNotASuccess()
    {
        Renewal(5);
        Done(await Reinstate());
        _raises.Clear();
        _confirmedRaises = 0;
        var noIdentity = new OntologyWriterDataverseClient(() => throw new InvalidOperationException("scripted"), NullLogger<OntologyWriterDataverseClient>.Instance);
        (await IpReinstatementRecord.ReadAsync(_appOnly.Object, noIdentity.GetWriterUserIdAsync, _bffUsers.Keys.ToHashSet(), _records.Single().Id, RightId, default))
            .Should().Be(new IpReinstatementTrust.Unavailable());

        // A writer that has not read its identity yet (it keeps it once read): another instance of the BFF answers the repeat.
        _h.WhoAmIFault = new HttpRequestException("scripted");
        NotReadNow(await Reinstate(writer: WriterOver(_h)));
        NoOtherWriteOrRaise();
    }

    [Theory]
    [InlineData(DuplicateRecord)]
    [InlineData(VersionMismatch)]
    public async Task ATryThatMeetsItsOwnEarlierCommit_IsSuccess(int fault)
    {
        // Two tries of one request at the same time: the other one commits while this one is being checked.
        Renewal(5);
        TransactionFaults(fault, before: Committed);

        Done(await Reinstate());

        _records.Should().ContainSingle();
        _raises.Should().ContainSingle();
    }

    [Fact]
    public async Task ATryThatMeetsAnotherPersonsCommit_IsAlreadyReinstated()
    {
        Renewal(5);
        TransactionFaults(DuplicateRecord, before: transaction =>
        {
            Committed(transaction);
            _records.Single()["sprk_confirmedby"] = new EntityReference("systemuser", AnotherUser);
        });

        Problem(await Reinstate(), StatusCodes.Status409Conflict, IpErrorCodes.AlreadyReinstated);
        NoOtherWriteOrRaise();
    }

    [Fact]
    public async Task ASecondReinstatement_AfterASecondLapse_HasItsOwnRecordAndRaise()
    {
        Renewal(5);
        Done(await Reinstate());
        StoreRight(ClosedStage, Closed, Lapsed, version: 20);

        Done(await Reinstate(Body(("rowVersion", "20"))));

        _transactions.Should().HaveCount(2);
        _records.Select(r => r.Id).Should().Equal(
            IpReinstateDecisionKey.RecordIdOf(RightId, "7"), IpReinstateDecisionKey.RecordIdOf(RightId, "20"));
        _raises.Select(r => r.Record).Should().Equal(_records.Select(r => r.Id));
    }

    // =====================================================================================
    // The stage route
    // =====================================================================================

    [Theory]
    [InlineData("GRANTED")]
    [InlineData("WILL_LAPSE")]
    [InlineData("DRAFT")]
    public async Task TheStageRoute_NeverMovesALapsedRightToAStageThatDoesNotClose(string stage)
    {
        var id = stage switch { "GRANTED" => Granted, "WILL_LAPSE" => WillLapse, _ => Draft };

        Problem(await ChangeStage(id), StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementRequired)
            .ProblemDetails.Detail.Should().Contain("Reinstate it first");
        NothingWrittenOrRaised();
    }

    [Theory]
    [InlineData("a lapsed row", false)]
    [InlineData("a lapsed row of a design item", false)]
    [InlineData("an abandoned row whose grace period has ended", false)]
    [InlineData("an abandoned row, due date passed and no grace period", false)]
    [InlineData("an abandoned row with no usable office zone", false)]
    [InlineData("an abandoned row whose grace period has not ended", true)]
    [InlineData("a paid row", true)]
    [InlineData("no row", true)]
    public async Task AnotherClosedReasonOnALapsedRight_IsACorrection_OnlyWhenItsRenewalsShowNoLapse(string history, bool allowed)
    {
        switch (history)
        {
            case "a lapsed row": Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed); break;
            case "a lapsed row of a design item": Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed, designItem: DesignItem); break;
            case "an abandoned row whose grace period has ended":
                Renewal(5, IpFactCodes.OutcomeAbandoned, graceEnd: "2026-12-08"); break;
            case "an abandoned row, due date passed and no grace period": Renewal(5, IpFactCodes.OutcomeAbandoned, due: "2026-12-08"); break;
            case "an abandoned row with no usable office zone":
                Renewal(5, IpFactCodes.OutcomeAbandoned, due: "2027-12-08", zone: null); break;
            case "an abandoned row whose grace period has not ended":
                Renewal(5, IpFactCodes.OutcomeAbandoned, due: "2026-06-30", graceEnd: "2026-12-09"); break;
            case "a paid row": Renewal(5, IpFactCodes.OutcomePaid); break;
        }

        var result = await ChangeStage(ClosedStage, NotFiled);

        if (allowed)
        {
            Done(result);
            RecordedAs("ip-right-closed")["sprk_closedreasonid"].Should().Be(new EntityReference("sprk_ipclosedreason_ref", NotFiled));
        }
        else
        {
            Problem(result, StatusCodes.Status400BadRequest, IpErrorCodes.ReinstatementRequired);
            NothingWrittenOrRaised();
        }
    }

    /// <summary>The right's update in the one transaction, whose record has <paramref name="code"/> and names the caller; the application wrote nothing.</summary>
    private Entity RecordedAs(string code)
    {
        _routineWrites.Should().BeEmpty();
        var requests = _transactions.Should().ContainSingle().Subject.Requests;
        var record = requests.OfType<CreateRequest>().Should().ContainSingle().Subject.Target;
        record.GetAttributeValue<string>("sprk_actioncode").Should().Be(code);
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(ActingUser);
        return requests.OfType<UpdateRequest>().Should().ContainSingle().Subject.Target;
    }

    private const string Corrected = "closed reason corrected";

    /// <summary>Each is recorded in the writer's transaction: NOT_FILED as a routine close, ABANDONED as the non-routine one.</summary>
    [Theory]
    [InlineData("NOT_FILED", "ip-right-closed")]
    [InlineData("ABANDONED", "ip-close-abandoned")]
    public async Task ACorrectedLapsedReason_IsLoggedOnce_WithBothCodesAndThePerson(string after, string recorded)
    {
        Renewal(5, IpFactCodes.OutcomePaid);

        Done(await ChangeStage(ClosedStage, after == "ABANDONED" ? Abandoned : NotFiled));

        RecordedAs(recorded);
        _log.Entries.Where(e => e.Message.Contains(Corrected)).Should().Equal((Microsoft.Extensions.Logging.LogLevel.Information,
            $"[IP-STAGE-CHANGE] {RightId:D}: closed reason corrected from LAPSED to {after} by {ActingUser:D} (traceId=trace-064)"));
    }

    /// <summary>#4980: the close transaction is refused (the right's version moved, or the record's id is taken) and this close's record is there.</summary>
    [Theory]
    [InlineData(unchecked((int)0x80060882))]
    [InlineData(unchecked((int)0x80040237))]
    public async Task ACorrectedLapsedReason_WhoseRefusedCloseIsStored_IsLoggedOnce_AsAfterTheCommit(int code)
    {
        Renewal(5, IpFactCodes.OutcomePaid);
        Guid recordId = default;
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) =>
                recordId = ((ExecuteTransactionRequest)r).Requests.OfType<CreateRequest>().Single().Target.Id)
            .ThrowsAsync(new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = code }, "Test fault"));
        _h.Entities.Setup(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(new List<Entity> { new("sprk_decisionrecord", recordId) }));

        Done(await ChangeStage(ClosedStage, Abandoned));

        _log.Entries.Where(e => e.Message.Contains(Corrected)).Should().Equal((Microsoft.Extensions.Logging.LogLevel.Information,
            $"[IP-STAGE-CHANGE] {RightId:D}: closed reason corrected from LAPSED to ABANDONED by {ActingUser:D} (traceId=trace-064)"));
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("closed for non-routine reason ABANDONED"));
    }

    [Theory]
    [InlineData("the routine close fails")]
    [InlineData("the routine close meets another version")]
    [InlineData("the non-routine close fails")]
    [InlineData("the non-routine close meets another version")]
    [InlineData("the history shows a lapse")]
    [InlineData("the history cannot be read")]
    [InlineData("the lapsed reason again")]
    [InlineData("a right closed for another reason, corrected")]
    [InlineData("a right closed for another reason, reopened")]
    [InlineData("an active right, closed")]
    public async Task NoCorrectionIsLogged_WhenNothingWasWritten_OrForAnotherChange(string change)
    {
        if (change == "the history shows a lapse")
            Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);
        switch (change)
        {
            case "the routine close fails":
            case "the non-routine close fails": TransactionFaults(Generic); break;
            case "the routine close meets another version":
            case "the non-routine close meets another version": TransactionFaults(VersionMismatch); break;
            case "the history cannot be read": _faultedTable = "sprk_iprenewal"; break;
            case "a right closed for another reason, corrected":
            case "a right closed for another reason, reopened": StoreRight(ClosedStage, Closed, Abandoned, version: 7); break;
            case "an active right, closed": StoreRight(Granted, Active, null, version: 7); break;
        }

        var result = await (change switch
        {
            "the non-routine close fails" or "the non-routine close meets another version" => ChangeStage(ClosedStage, Abandoned),
            "the lapsed reason again" => ChangeStage(ClosedStage, Lapsed),
            "a right closed for another reason, reopened" => ChangeStage(Granted),
            _ => ChangeStage(ClosedStage, NotFiled),
        });

        if (change is "the lapsed reason again" or "an active right, closed" || change.StartsWith("a right closed", StringComparison.Ordinal))
            Done(result);
        else
            result.Should().BeOfType<ProblemHttpResult>();
        _log.Messages.Should().NotContain(m => m.Contains(Corrected));
    }

    [Fact]
    public async Task AnotherClosedReasonOnALapsedRight_WithAHistoryThatCannotBeRead_IsARetryableRefusal()
    {
        _faultedTable = "sprk_iprenewal";

        Problem(await ChangeStage(ClosedStage, Abandoned), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.RenewalHistoryUnreadable);
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task TheLapsedReasonAgain_IsNotAChangeOfReason()
    {
        Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);

        Done(await ChangeStage(ClosedStage, Lapsed));
        _applicationQueries.Should().BeEmpty();
        NothingWrittenOrRaised();
    }

    [Fact]
    public async Task ARightClosedForAnotherReason_StillReopensThroughTheStageRoute()
    {
        Renewal(5, pipeline: IpRenewalDecisionRules.PipelineLapsed);
        StoreRight(ClosedStage, Closed, Abandoned, version: 7);

        Done(await ChangeStage(Granted));
        RecordedAs("ip-right-reopened")["sprk_closedreasonid"].Should().BeNull();
        _applicationQueries.Should().BeEmpty();
    }

    [Fact]
    public async Task TheStageRoute_AsksTheCallersWriteBeforeTheRenewalHistory()
    {
        Rights(AccessRights.Read);

        Problem(await ChangeStage(ClosedStage, NotFiled), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);
        _applicationQueries.Should().BeEmpty();
    }

    [Fact]
    public async Task ALapsedRightWhoseClosedReasonCannotBeRead_IsNotMoved()
    {
        _caller.Faulted.Add($"sprk_ipclosedreason_refs({Lapsed:D})");

        Problem(await ChangeStage(Granted), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        NothingWrittenOrRaised();
    }
}
