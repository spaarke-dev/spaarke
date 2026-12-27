using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Recalculation;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 422 (uac-r2 K1, ADR-008, ADR-003): <c>POST /api/rules/events/{targetId}/held-changes/{heldChangeId}/accept</c> over the
/// real <see cref="RulesEndpoints.MapRulesEndpoints"/>, its three real filters (the internal-caller filter over <see cref="CallerExternality"/>, then
/// <c>RecordRouteAccessAuthorizationFilter</c> Read on the held change and Write on the target) and the real <see cref="AcceptHeldChangeService"/> →
/// <see cref="UpdateFieldHandler"/> → <see cref="EngineEventWriter"/> chain over an in-memory <c>sprk_event</c> table, so "nothing was written" is a count.
/// The caller's rights are a per-record table behind the probe seam; the caller's identity is a resolver double.
/// </summary>
/// <remarks>The host is local to this file on purpose (the shared Rules auth host is being reworked); it registers only what the mapped routes bind.</remarks>
public sealed class HeldChangeAcceptAuthTests : IAsyncLifetime
{
    private const string Set = "sprk_events";
    private const string RuleKey = "US-TM-RENEWAL";
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private static readonly Guid Person = Guid.Parse("42200000-0000-4000-8000-000000000001");

    /// <summary>The BFF application's own systemuser: the creator and last modifier of a genuine held change.</summary>
    private static readonly Guid App = Guid.Parse("42200000-0000-4000-8000-0000000000a9");
    private static readonly Guid TargetId = Guid.Parse("42200000-0000-4000-8000-0000000000e1");
    private static readonly Guid OtherTargetId = Guid.Parse("42200000-0000-4000-8000-0000000000e2");
    private static readonly Guid HeldId = Guid.Parse("42200000-0000-4000-8000-0000000000c1");
    private static readonly Guid PlainEventId = Guid.Parse("42200000-0000-4000-8000-0000000000d1");
    private static readonly DateOnly Stored = new(2027, 5, 1);
    private static readonly DateOnly Proposed = new(2027, 6, 30);

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    private RightsProbe Probe { get; } = new();

    private Dictionary<Guid, Entity> Rows { get; } = new();

    private List<(Guid Id, Dictionary<string, object> Fields)> Updates { get; } = [];

    private int DataverseReads { get; set; }

    // Task 405n (slice 2c): what a renewal period's date meets before it is accepted.
    private readonly RenewalInputsDouble _inputs = new(RenewalGuards.NoRows());
    private readonly ExpiringLease _lease = new();
    private static readonly Guid RenewalRight = Guid.Parse("42200000-0000-4000-8000-0000000000f1");
    private static readonly Guid RenewalAction = Guid.Parse("42200000-0000-4000-8000-0000000000f2");
    private static readonly Guid RecalculationRun = Guid.Parse("42200000-0000-4000-8000-0000000000f3");
    private readonly ChangeSetStoreRig _changeSets = new();

    /// <summary>The rows' versions, and no renewal row, for the renewal guard.</summary>
    private IGenericEntityService Versions()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((query, _) => Task.FromResult(query.EntityName == IpRenewalPeriodWriter.RightTable
                ? new EntityCollection([new Entity(IpRenewalPeriodWriter.RightTable, RenewalRight) { [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0) }])
                : new EntityCollection()));
        entities.Setup(e => e.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string[], CancellationToken>((_, id, _, _) => Task.FromResult(Rows[id]));
        return entities.Object;
    }

    /// <summary>Who the caller is: internal, flagged external, a contact (no systemuser), or a lookup that faults.</summary>
    private string Caller { get; set; } = "internal";

    public Task InitializeAsync()
    {
        Rows[TargetId] = EngineRow(TargetId, Stored);
        Rows[OtherTargetId] = EngineRow(OtherTargetId, Stored);
        Rows[HeldId] = HeldRow(HeldId, TargetId);
        Rows[PlainEventId] = EngineRow(PlainEventId, Stored);
        return StartHostAsync(handlerRegistered: true);
    }

    /// <summary>
    /// The host. <paramref name="handlerRegistered"/>: <c>RulesModule.AddUpdateFieldOutcomeHandler</c> ran, the one registration the accept route is
    /// mapped behind (uac-r2 second pass).
    /// </summary>
    private async Task StartHostAsync(bool handlerRegistered)
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns<QueryExpression, CancellationToken>((query, _) =>
            {
                DataverseReads++;
                if (query.EntityName == "businessunit")
                    return Task.FromResult(new EntityCollection()); // task 405ad: the check of a renewal date's records; no Secure Record business unit here
                var id = (Guid)query.Criteria.Conditions.Single().Values.Single();
                return Task.FromResult(Rows.TryGetValue(id, out var row) ? new EntityCollection([row]) : new EntityCollection());
            });
        // Task 405ad: the source Action by its id, for the right it is about.
        dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string[], CancellationToken>((_, id, _, _) => Task.FromResult(Rows[id]));
        dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, id, _, fields, _) =>
            {
                Updates.Add((id, fields));
                foreach (var (column, value) in fields)
                    Rows[id][column] = value;
                return Task.CompletedTask;
            });

        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Caller switch
            {
                "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                _ => Task.FromResult(CallerSystemUserResolution.Resolved(Person.ToString("D"))),
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(Person, It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = EventsAuthzTestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = EventsAuthzTestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, EventsAuthzTestAuthHandler>(EventsAuthzTestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<CallerRecordAccessProbe>(Probe);
        builder.Services.AddSingleton(callers.Object);
        builder.Services.AddSingleton(identities.Object);
        // The aggregator maps every Rules area; the other areas' handlers only need their parameters to be services (never built here).
        builder.Services.AddScoped<ReleaseImporter>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<RuleStore>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ReleaseRulesReader>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ProvenanceService>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ReportByVersionService>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped(_ =>
        {
            var writer = new EngineEventWriter(dataverse.Object,
                new TrustOrderManualValueGuard(Mock.Of<IOptionsMonitor<FieldWriteOptions>>(m => m.CurrentValue == new FieldWriteOptions())),
                NullLogger<EngineEventWriter>.Instance);
            var handler = new UpdateFieldHandler(writer,
                new HeldFieldChange(Mock.Of<IEngineEventCreator>(MockBehavior.Strict), NullLogger<HeldFieldChange>.Instance), dataverse.Object,
                new SecureChildShareSynchronizer(dataverse.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
                    new ConfigurationBuilder().Build(), NullLogger<SecureChildShareSynchronizer>.Instance),
                NullLogger<UpdateFieldHandler>.Instance);
            return new AcceptHeldChangeService(dataverse.Object, handler, RenewalGuards.Guard(Versions(), _inputs, _lease), _changeSets.Store,
                new Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip.SettledMistakes().Judge(Mock.Of<IEngineEventCreator>(MockBehavior.Strict)),
                NullLogger<AcceptHeldChangeService>.Instance);
        });
        if (handlerRegistered)
            builder.Services.AddUpdateFieldOutcomeHandler();

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRulesEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
            await _app.DisposeAsync();
    }

    // ── AC1: the allowed path writes the proposed value through the 404 writer's route ──

    [Fact(DisplayName = "422 AC1: an internal user with Write on the target and Read on the held change accepts it: the target takes the proposed value")]
    public async Task InternalUser_WithWriteAndRead_AcceptsTheHeldChange()
    {
        Allow();

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["heldChangeId"]!.GetValue<Guid>().Should().Be(HeldId);
        body["targetId"]!.GetValue<Guid>().Should().Be(TargetId);
        Value(TargetId).Should().Be(Proposed);
        Updates.Should().ContainSingle().Which.Id.Should().Be(TargetId);
        Rows[TargetId].GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Contain(Person.ToString("D"), "the person accepting is the caller's own systemuser");
        Probe.Calls.Should().BeEquivalentTo([(Set, HeldId, true), (Set, TargetId, true)], o => o.WithStrictOrdering(),
            "Read on the held change, then Write on the target, each asked with the caller's own token");
    }

    // ── AC2: Write on the TARGET row (seeding proof: removing the target filter turns these green tests red) ──

    [Fact(DisplayName = "422 AC2: Read without Write on the target row is 403 and nothing is written")]
    public async Task ReadWithoutWriteOnTheTarget_Is403_AndWritesNothing()
    {
        Probe.Grant(HeldId, AccessRights.Read);
        Probe.Grant(TargetId, AccessRights.Read);

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        NothingTouched();
    }

    [Fact(DisplayName = "422 AC2: no rights at all on the target row is the uniform 404 and nothing is written")]
    public async Task NoRightsOnTheTarget_Is404_AndWritesNothing()
    {
        Probe.Grant(HeldId, AccessRights.Read);

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        NothingTouched();
    }

    // ── AC3: Read on the held-change Task ──

    [Fact(DisplayName = "422 AC3: no Read on the held-change Task is the uniform 404 and nothing is read or written, even with Write on the target")]
    public async Task NoReadOnTheHeldChange_Is404_AndWritesNothing()
    {
        Probe.Grant(TargetId, AccessRights.Read | AccessRights.Write);

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        NothingTouched();
        Probe.Calls.Should().NotContain(c => c.Id == TargetId, "the held change is checked first and refuses before the target is asked");
    }

    // ── AC4: internal callers only ──

    [Theory(DisplayName = "422 AC4: a contact or an external caller is 403 before any record is asked about, and nothing is written")]
    [InlineData("contact")]
    [InlineData("external")]
    public async Task ContactOrExternalCaller_Is403_AndWritesNothing(string caller)
    {
        Allow();
        Caller = caller;

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ReasonCode(response)).Should().Be(RulesEndpoints.InternalCallersOnlyReasonCode);
        Probe.Calls.Should().BeEmpty();
        NothingTouched();
    }

    // ── AC5: fail closed on a fault or timeout of either access check ──

    public static TheoryData<string, string> Faults() => new()
    {
        { "held change", "fault" }, { "held change", "timeout" }, { "target", "fault" }, { "target", "timeout" },
    };

    [Theory(DisplayName = "422 AC5: a fault or timeout of either record check refuses (uniform 404) and nothing is written")]
    [MemberData(nameof(Faults))]
    public async Task RecordCheckFaultOrTimeout_FailsClosed(string check, string kind)
    {
        Allow();
        Probe.Faults[check == "target" ? TargetId : HeldId] = kind == "timeout"
            ? new TaskCanceledException("the HttpClient timeout elapsed")
            : new HttpRequestException("dataverse down");

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        NothingTouched();
    }

    [Fact(DisplayName = "422 AC5: a fault or timeout deciding whether the caller is internal refuses (403) and nothing is asked or written")]
    public async Task CallerCheckFault_FailsClosed()
    {
        Allow();
        Caller = "fault";

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Probe.Calls.Should().BeEmpty();
        NothingTouched();
    }

    // ── AC6 (as decided by uac-r2, D-422-10): the filters' refusals are the uniform 404; after them, one 409 that never says which ──

    [Fact(DisplayName = "422 AC6 / D-422-10: an unknown id and an unreadable held change are one 404; a readable non-held-change and a held change for another row are one 409 not_acceptable")]
    public async Task NoSuchHeldChange_IsOne404_AndNotAcceptable_IsOne409()
    {
        Probe.Grant(PlainEventId, AccessRights.Read);
        Probe.Grant(OtherTargetId, AccessRights.Read | AccessRights.Write);

        var unknown = await AcceptAsync(OtherTargetId, Guid.Parse("42200000-0000-4000-8000-0000000000ff"));
        var unreadable = await AcceptAsync(OtherTargetId, HeldId);
        Probe.Grant(HeldId, AccessRights.Read);
        var notHeld = await AcceptAsync(OtherTargetId, PlainEventId);
        var anotherRow = await AcceptAsync(OtherTargetId, HeldId);

        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Normalised(unreadable)).Should().Be(await Normalised(unknown), "no byte tells a held change the caller cannot read from one that does not exist");
        unreadable.StatusCode.Should().Be(HttpStatusCode.NotFound);
        notHeld.StatusCode.Should().Be(HttpStatusCode.Conflict);
        anotherRow.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCode(notHeld)).Should().Be(RulesEndpoints.HeldChangeNotAcceptableCode);
        (await Normalised(anotherRow)).Should().Be(await Normalised(notHeld), "after filter 2 one answer covers every unacceptable row and never says which");
        Updates.Should().BeEmpty();
        Value(OtherTargetId).Should().Be(Stored);
        Value(TargetId).Should().Be(Stored);
    }

    // ── uac-r2: a held change a person created or last wrote is not acceptable ──

    [Theory(DisplayName = "422 (uac-r2): a held change a person created or last modified is the 409 not_acceptable and nothing is written; the app's own is accepted")]
    [InlineData("created by a person")]
    [InlineData("modified by a person")]
    public async Task AHeldChangeNotWrittenByTheAppAlone_IsNotAcceptable_AndWritesNothing(string kind)
    {
        Allow();
        Probe.Grant(PlainEventId, AccessRights.Read);
        var notHeld = await AcceptAsync(TargetId, PlainEventId);
        Rows[HeldId][kind == "created by a person" ? RunRecorder.CreatedByColumn : RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", Person);

        var forged = await AcceptAsync(TargetId, HeldId);

        forged.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Normalised(forged)).Should().Be(await Normalised(notHeld), "a forged held change answers exactly as any other unacceptable row");
        Updates.Should().BeEmpty();
        Value(TargetId).Should().Be(Stored);

        // Must not fire: the same row, created and last modified by the app alone, is accepted.
        Rows[HeldId] = HeldRow(HeldId, TargetId);
        (await AcceptAsync(TargetId, HeldId)).StatusCode.Should().Be(HttpStatusCode.OK);
        Value(TargetId).Should().Be(Proposed);
    }

    // ── uac-r2 second pass: no accept route before UpdateFieldHandler is a registered outcome handler ──

    [Fact(DisplayName = "422 (uac-r2): where UpdateFieldHandler is not a registered outcome handler the accept route is not mapped: 404, nothing asked or written")]
    public async Task WithoutTheHandlerRegistration_TheRouteIsNotMapped()
    {
        await DisposeAsync();
        await StartHostAsync(handlerRegistered: false);
        Allow();

        var response = await AcceptAsync(TargetId, HeldId);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty("no endpoint answered: routing found nothing");
        _app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName).Should().NotContain("AcceptRulesHeldFieldChange");
        Probe.Calls.Should().BeEmpty();
        NothingTouched();
    }

    // ── AC7: sign-in ──

    [Fact(DisplayName = "422 AC7: an unauthenticated request is 401 and nothing is asked, read or written")]
    public async Task Anonymous_Is401()
    {
        Allow();

        var response = await AcceptAsync(TargetId, HeldId, authenticated: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Probe.Calls.Should().BeEmpty();
        NothingTouched();
    }

    // ── Task 405n (slice 2c): a date of a renewal period's Task ──

    /// <summary>The target and its held change are now a renewal period's: a period member key, and one right and source Action on both.</summary>
    private void MakeRenewal()
    {
        foreach (var id in new[] { TargetId, HeldId })
        {
            Rows[id][EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, RenewalRight);
            Rows[id][EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, RenewalAction);
            Rows[id][EngineEventColumns.RunId] = RecalculationRun.ToString("D");
        }

        Rows[RenewalAction] = new Entity(EngineEventColumns.Table, RenewalAction);
        Rows[TargetId][EngineEventColumns.MemberKey] = "period:4/due";
        Rows[TargetId].Sealed();
        Rows[HeldId].Sealed();
    }

    [Theory(DisplayName = "405n must-fire: a caller without access to a renewal period's held date never reaches the comparison: no lease is taken, no change set and no fact is read, nothing is written")]
    [InlineData("read only", HttpStatusCode.Forbidden)]
    [InlineData("no rights on the target", HttpStatusCode.NotFound)]
    [InlineData("no read on the held change", HttpStatusCode.NotFound)]
    [InlineData("a check faults", HttpStatusCode.NotFound)]
    [InlineData("external", HttpStatusCode.Forbidden)]
    [InlineData("contact", HttpStatusCode.Forbidden)]
    public async Task ARenewalDate_WithoutAccess_ReadsNoFact(string kind, HttpStatusCode expected)
    {
        MakeRenewal();
        if (kind is "external" or "contact")
            Caller = kind;
        if (kind != "no read on the held change")
            Probe.Grant(HeldId, AccessRights.Read);
        if (kind != "no rights on the target")
            Probe.Grant(TargetId, kind == "read only" ? AccessRights.Read : AccessRights.Read | AccessRights.Write);
        if (kind == "a check faults")
            Probe.Faults[TargetId] = new HttpRequestException("dataverse down");

        var response = await AcceptAsync(TargetId, HeldId, body: "{\"version\":\"42\"}");

        response.StatusCode.Should().Be(expected);
        NothingTouched();
        _lease.Calls.Should().BeEmpty();
        _inputs.Reads.Should().Be(0);
        _changeSets.Rows.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "405n: with access the same request reaches the comparison: over the route a renewal date without a version is 400, at another one 409 with the new version, and one no change set explains 409 out of date, naming the held change")]
    public async Task ARenewalDate_OverTheRoute()
    {
        Allow();
        MakeRenewal();
        Rows[HeldId][CreateTaskHandler.NameColumn] = "Date change to check";

        var without = await AcceptAsync(TargetId, HeldId);
        var malformed = await AcceptAsync(TargetId, HeldId, body: "{\"version\":\"x\"}");
        var old = await AcceptAsync(TargetId, HeldId, body: "{\"version\":\"41\"}");
        var outOfDate = await AcceptAsync(TargetId, HeldId, body: "{\"version\":\"42\"}");

        (without.StatusCode, await ErrorCode(without)).Should().Be((HttpStatusCode.BadRequest, "rules.renewal.version_required"));
        (malformed.StatusCode, await ErrorCode(malformed)).Should().Be((HttpStatusCode.BadRequest, "rules.field.invalid_request"));
        (old.StatusCode, await ErrorCode(old)).Should().Be((HttpStatusCode.Conflict, "rules.renewal.item_updated"));
        var body = JsonNode.Parse(await old.Content.ReadAsStringAsync())!;
        body["currentVersion"]!.GetValue<string>().Should().Be("42");
        body["proposedDate"]!.GetValue<string>().Should().Be("2027-06-30");
        body["field"]!.GetValue<string>().Should().Be(EngineEventColumns.FinalDueDate);
        body["detail"]!.GetValue<string>().Should().Be("This item was updated while you were looking at it. Check the new dates, then accept again.");
        (outOfDate.StatusCode, await ErrorCode(outOfDate)).Should().Be((HttpStatusCode.Conflict, "rules.renewal.item_out_of_date"));
        body = JsonNode.Parse(await outOfDate.Content.ReadAsStringAsync())!;
        body["heldChangeId"]!.GetValue<Guid>().Should().Be(HeldId);
        body["heldChangeName"]!.GetValue<string>().Should().Be("Date change to check");
        Updates.Should().BeEmpty();
        _inputs.Reads.Should().Be(0);
    }

    [Fact(DisplayName = "405n (the control of the test above): with access and the change set that explains it, the renewal date is compared and accepted over the route")]
    public async Task ARenewalDate_WithAccess_IsComparedAndAccepted()
    {
        Allow();
        MakeRenewal();
        await StoreItsChangeSetAsync();

        var response = await AcceptAsync(TargetId, HeldId, body: "{\"version\":\"42\"}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Value(TargetId).Should().Be(Proposed);
        _inputs.Reads.Should().Be(1);
        _lease.Calls.Should().NotBeEmpty();
    }

    [Fact(DisplayName = "405ad must-fire: over the route a renewal date whose source Action is Restricted waits: 422 with its code, no record named, nothing written")]
    public async Task ARenewalDate_OfARestrictedAction_Waits()
    {
        Allow();
        MakeRenewal();
        await StoreItsChangeSetAsync();
        Rows[RenewalAction][InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);

        var response = await AcceptAsync(TargetId, HeldId, body: "{\"version\":\"42\"}");

        (response.StatusCode, await ErrorCode(response)).Should().Be((HttpStatusCode.UnprocessableEntity, "rules.field.held_secure_waiting"));
        (await response.Content.ReadAsStringAsync()).Should().NotContain(RenewalAction.ToString("D"));
        Value(TargetId).Should().Be(Stored);
        Updates.Should().BeEmpty();
    }

    /// <summary>The change set of the run that raised the held change: this Task's date, and what it was made from.</summary>
    private async Task StoreItsChangeSetAsync()
    {
        const string Member = "period:4/due";
        var rule = new PlanRuleReference { RuleKey = RuleKey, Version = 3, ContentHash = Hash };
        var task = RecalculationWorld.TaskIntent(Member, 1, null, NodaTime.LocalDate.FromDateOnly(Proposed), RenewalAction);
        var plan = RecalculationWorld.PlanFor(RenewalAction, "docketing/us/2027.Q1.1", task with
        {
            IntentId = IntentId.Compute(RenewalAction.ToString("D"), rule, IntentKind.CreateTask, Member),
            Trace = task.Trace with { Rule = rule },
        });
        var item = ChangeSetItem.Changed(TargetId, EngineEventColumns.FinalDueDate, Stored, Proposed, new ChangeSetMatchKey(RenewalAction, RuleKey, Member),
            plan.Intents[0].IntentId, "3", Hash, ChangeSets.EarlierStamp, "engine-1", "USPTO 2027.1");
        var set = new RecalculationChangeSet(RecalculationRun, [item])
        {
            ReleaseId = "docketing/us/2027.Q1.1",
            Origin = ChangeSetOrigin.Release,
            Renewals = [new ActionRenewalInputs(RenewalAction, null, Hash, RenewalInputsDouble.InputsOf(plan, RenewalRight)!)],
        };
        (await _changeSets.SaveAsync(set)).Outcome.Should().Be(ChangeSetSaveOutcome.Stored);
    }

    private void Allow()
    {
        Probe.Grant(HeldId, AccessRights.Read);
        Probe.Grant(TargetId, AccessRights.Read | AccessRights.Write);
    }

    private void NothingTouched()
    {
        Updates.Should().BeEmpty();
        DataverseReads.Should().Be(0, "the filters refused before the acceptance read anything");
        Value(TargetId).Should().Be(Stored);
    }

    private DateOnly? Value(Guid id) =>
        Rows[id].GetAttributeValue<DateTime?>(EngineEventColumns.FinalDueDate) is { } stored ? DateOnly.FromDateTime(stored) : null;

    private async Task<HttpResponseMessage> AcceptAsync(Guid target, Guid heldChange, bool authenticated = true, string? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/rules/events/{target:D}/held-changes/{heldChange:D}/accept");
        if (authenticated)
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        if (body is not null)
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        return await _client.SendAsync(request);
    }

    private static async Task<string> ReasonCode(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["reasonCode"]!.GetValue<string>();

    private static async Task<string> ErrorCode(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>();

    /// <summary>The body with its per-request correlation id removed: everything else must be byte-identical.</summary>
    private static async Task<string> Normalised(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body.Remove("correlationId");
        body.Remove("traceId");
        return body.ToJsonString();
    }

    private static Entity EngineRow(Guid id, DateOnly finalDue)
    {
        var row = new Entity(EngineEventColumns.Table, id)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = RuleKey,
            [EngineEventColumns.RuleVersion] = "3",
            [EngineEventColumns.ReleaseId] = "docketing/us/2027.Q1.1",
            [EngineEventColumns.ContentHash] = Hash,
            [EngineEventColumns.FinalDueDate] = finalDue.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            [EventStateColumns.StateCode] = new OptionSetValue(0),
            [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open),
            ["versionnumber"] = 42L,

            // Written by the engine's app-only route: created and last modified by the application's own systemuser.
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", App),
            [RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", App),
        };
        row.RowVersion = "42";
        return row.Sealed();
    }

    /// <summary>An open held change raised over <see cref="Stored"/> proposing <see cref="Proposed"/> for <paramref name="target"/>'s final due date.</summary>
    private static Entity HeldRow(Guid id, Guid target)
    {
        var row = EngineRow(id, Stored);
        row.Attributes.Remove(EngineEventColumns.FinalDueDate);
        row[CreateTaskHandler.TypeCodeColumn] = HeldFieldChange.TypeCode;
        row[EngineEventColumns.IntentKey] = HeldFieldChange.KeyFor(target, EngineEventColumns.FinalDueDate, Stored, Proposed)
            ?? throw new InvalidOperationException("the held change key could not be built");
        return row.Sealed();
    }

    /// <summary>The caller's rights per <c>sprk_events</c> record, and a fault per record, behind the probe seam (as the caller: no token, no rights).</summary>
    private sealed class RightsProbe : CallerRecordAccessProbe
    {
        private readonly Dictionary<Guid, AccessRights> _rights = new();

        public RightsProbe()
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
        {
        }

        public List<(string Set, Guid Id, bool HasToken)> Calls { get; } = [];

        public Dictionary<Guid, Exception> Faults { get; } = new();

        public void Grant(Guid id, AccessRights rights) => _rights[id] = rights;

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Calls.Add((entitySet, recordId, !string.IsNullOrEmpty(callerBearerToken)));
            if (Faults.TryGetValue(recordId, out var fault))
                return Task.FromException<AccessRights>(fault);

            return Task.FromResult(string.IsNullOrEmpty(callerBearerToken) || entitySet != Set
                ? AccessRights.None
                : _rights.GetValueOrDefault(recordId, AccessRights.None));
        }
    }
}
