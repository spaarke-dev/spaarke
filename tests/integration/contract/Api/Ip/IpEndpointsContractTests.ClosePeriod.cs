using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slices S5 and S6): the routes about a renewal through the host as it is registered. What each refusal of
/// the routes looks like is in <see cref="IpRenewalDecisionWriterTests"/>.
/// </summary>
public partial class IpEndpointsContractTests
{
    /// <summary>A Dataverse that answers one question, which right a renewal belongs to, and throws for any other read and for every write.</summary>
    private Mock<IGenericEntityService> OnlyTheRightOfARenewal(bool exists = true)
    {
        var application = new Mock<IGenericEntityService>(MockBehavior.Strict);
        application.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table && q.ColumnSet.Columns.Single() == IpRenewalPeriodWriter.RightColumn),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection(exists
                ? [new Entity(IpRenewalPeriodWriter.Table, Renewal) { [IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Right) }]
                : []));
        _factory.AppSlot.Set(application.Object);
        return application;
    }

    private static async Task<(HttpStatusCode Status, string Code, string Body)> RefusalAsync(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        var code = body.RootElement.GetProperty("errorCode").GetString()!;
        body.RootElement.GetProperty("reasonCode").GetString().Should().Be(code);
        return (response.StatusCode, code, body.RootElement.GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task TheRoutesAboutARenewal_WithoutAuthentication_Return401()
    {
        foreach (var (method, path, body) in RenewalRequests)
        {
            var response = await _factory.CreateClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = body is null ? null : JsonContent.Create(body) });
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, path);
        }
    }

    [Fact]
    public void TheRoutesAboutARenewal_AreInTheAuthorizedRateLimitedGroup_AndEachHasATestRequest()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/ip/renewals/", StringComparison.Ordinal)).ToList();

        endpoints.Select(e => $"{e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods.Single()} {e.RoutePattern.RawText}")
            .Should().BeEquivalentTo(RenewalRequests.Select(r => $"{r.Method} {r.Path.Replace(Renewal.ToString("D"), "{id:guid}", StringComparison.Ordinal)}"));
        foreach (var endpoint in endpoints)
        {
            endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Should().NotBeEmpty(endpoint.RoutePattern.RawText);
            endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("dataverse-query");
            endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode).Should().Contain([200, 404, 409, 500, 503]);
        }
    }

    /// <summary>The metadata client of a host whose caller holds the IP Administrator role.</summary>
    private static IpRenewalCloseAvailabilityTests.Metadata AnAdministrator(IpRenewalCloseAvailabilityTests.Metadata? metadata = null)
    {
        metadata ??= new IpRenewalCloseAvailabilityTests.Metadata();
        metadata.Answers[IpAdminOptions.DefaultAdministratorRoleName] = $$"""[{"roleid":"{{Guid.NewGuid():D}}"}]""";
        return metadata;
    }

    /// <summary>The administrator's way for a statement that is not trusted. Its role gate is tested with the other administrator routes; here the gate says yes.</summary>
    private static (string Method, string Path, object? Body) AdministratorsRequest =>
        ("POST", $"/api/ip/admin/renewals/{Renewal:D}/true-outcome", new { statementId = Right, outcome = "NOT_PAYABLE", reason = "why", rowVersion = "1" });

    /// <summary>As the host is registered, the engine takes none of the raises, so no route does its work: a caller with access gets "not available" after the one
    /// read that the access check needs, and nothing is written.</summary>
    [Fact]
    public async Task TheRoutesAboutARenewal_AreNotAvailable_WhileTheRulesEngineTakesNoRaiseForThem()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            IpRenewalCloseAvailability.MissingOf(IpRenewalCloseRoute.Close, IpRenewalDecisionKey.OutcomePaidOtherChannel,
                    scope.ServiceProvider.GetRequiredService<Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway>().Capabilities, switchedOn: true, "99.0")
                .Should().Be(IpRenewalCloseAvailability.EngineCode);
        }

        var application = OnlyTheRightOfARenewal();
        var caller = new IpRenewalDecisionWriterTests.CallerDouble { Token = "test-token" };
        _factory.ProbeSlot.Set(caller);
        _factory.MetadataSlot.Set(AnAdministrator());

        foreach (var request in RenewalRequests.Append(AdministratorsRequest))
        {
            application.Invocations.Clear();

            var refusal = await RefusalAsync(await SendAsync(request));

            (refusal.Status, refusal.Code).Should().Be((HttpStatusCode.ServiceUnavailable, IpErrorCodes.RenewalCloseNotAvailable), request.Path);
            application.Invocations.Should().ContainSingle(request.Path);
        }
    }

    /// <summary>The administrators' list through the host: the wire names the page reads, a right by name, and the general mark for the other one.</summary>
    [Fact]
    public async Task TheUnfinishedFollowUps_AnswerWithTheWireNamesOfThePage()
    {
        var world = new InMemoryEntityWorld();
        var (pct, shown, hidden) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (pctType, phaseType) = (Guid.NewGuid(), Guid.NewGuid());
        world.Add("sprk_ipfilingtype_ref", pctType, ("sprk_code", "WO-PAT-PCT"), ("sprk_route", new OptionSetValue(659490001)), ("sprk_creatingactioncode", "NONE"));
        world.Add("sprk_ipfilingtype_ref", phaseType, ("sprk_code", "US-PAT-NS"), ("sprk_route", new OptionSetValue(659490002)), ("sprk_creatingactioncode", "NONE"));
        world.Add("sprk_ipright", pct, ("sprk_filingtypeid", new EntityReference("sprk_ipfilingtype_ref", pctType)), ("sprk_filingdate", new DateTime(2026, 1, 10)));
        foreach (var right in new[] { shown, hidden })
        {
            world.Add("sprk_ipright", right, ("sprk_filingtypeid", new EntityReference("sprk_ipfilingtype_ref", phaseType)),
                ("sprk_parentrightid", new EntityReference("sprk_ipright", pct)), ("sprk_filingdate", new DateTime(2027, 7, 15)));
        }

        var user = new Mock<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>(MockBehavior.Strict);
        user.Setup(u => u.GetAsync(It.Is<string>(path => path.StartsWith("sprk_iprights?", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserResponse.Ok(200,
                JsonSerializer.SerializeToElement(new
                {
                    value = new[] { new { sprk_iprightid = shown, sprk_name = "A widget" }, new { sprk_iprightid = pct, sprk_name = "Its PCT application" } },
                })));
        _factory.AppSlot.Set(world.Entities.Object);
        _factory.CallerSlot.Set(user.Object);
        _factory.ProbeSlot.Set(new IpRenewalDecisionWriterTests.CallerDouble { Token = "test-token" });
        _factory.MetadataSlot.Set(AnAdministrator());

        var response = await SendAsync(("GET", "/api/ip/admin/unfinished", null));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync();
        text.Should().NotContain(hidden.ToString("D"));
        var body = JsonDocument.Parse(text).RootElement;
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("entries", "othersExist", "notRead", "notComplete");
        body.GetProperty("othersExist").GetBoolean().Should().BeTrue();
        var entry = body.GetProperty("entries").EnumerateArray().Should().ContainSingle().Subject;
        entry.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("kind", "right", "code", "since");
        (entry.GetProperty("kind").GetString(), entry.GetProperty("code").GetString(), entry.GetProperty("since").ValueKind).Should().Be(
            (IpUnfinishedList.OtherFilingDate, IpUnfinishedList.OtherDateCode, JsonValueKind.Null));
        entry.GetProperty("right").EnumerateObject().Select(p => (p.Name, p.Value.GetString())).Should().BeEquivalentTo(
            new[] { ("id", (string?)shown.ToString("D")), ("name", "A widget") });
    }

    /// <summary>The same list through the host: a mistake about a renewal follows the rights on the renewal rows of the administrator who asks.</summary>
    [Fact]
    public async Task TheUnfinishedFollowUps_ShowAMistake_OnlyWithTheAdministratorsOwnRightsOnTheRenewalRows()
    {
        var world = new InMemoryEntityWorld();
        var mistake = IpPeriodCloseSamples.Mistake();
        world.Add("sprk_ipright", mistake.RightId, ("sprk_name", "A widget"));
        world.Add(IpRenewalPeriodWriter.Table, mistake.RenewalId, ("createdon", mistake.RowCreatedOn), ("sprk_rightid", new EntityReference("sprk_ipright", mistake.RightId)),
            ("sprk_periodnumber", mistake.PeriodNumber), ("sprk_outcome", new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel)), ("sprk_decidedon", IpPeriodCloseSamples.ClosedAt));
        var record = IpPeriodCloseSamples.Record(mistake, writer: DecisionRecordWriterTests.WriterUser);
        record["modifiedonbehalfby"] = new EntityReference("systemuser", Guid.NewGuid());
        IpReinstatementSamples.Store(world, record);
        var user = new Mock<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>(MockBehavior.Strict);
        user.Setup(u => u.GetAsync(It.Is<string>(path => path.StartsWith("sprk_iprights?", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserResponse.Ok(200,
                JsonSerializer.SerializeToElement(new { value = new[] { new { sprk_iprightid = mistake.RightId, sprk_name = "A widget" } } })));
        var administrator = Guid.NewGuid();
        var caller = new IpRenewalDecisionWriterTests.CallerDouble { Token = "test-token", Person = administrator };
        caller.OnRenewals.On(world.Entities);
        _factory.AppSlot.Set(world.Entities.Object);
        _factory.CallerSlot.Set(user.Object);
        _factory.ProbeSlot.Set(caller);
        _factory.RecordsSlot.Set(IpReinstatementTests.WriterOver(new DecisionRecordWriterTests.Harness()));
        _factory.MetadataSlot.Set(AnAdministrator());
        async Task<IReadOnlyList<string?>> MistakesShown()
        {
            var response = await SendAsync(("GET", "/api/ip/admin/unfinished", null));
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            body.RootElement.GetProperty("notRead").EnumerateArray().Select(k => k.GetString()).Should().NotContain(IpUnfinishedList.MistakeNotTrusted);
            return [.. body.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("kind").GetString())];
        }

        (await MistakesShown()).Should().Equal(IpUnfinishedList.MistakeNotTrusted);
        caller.OnRenewals.Asked.Should().Equal((administrator, RenewalRowRights.Privilege), (administrator, mistake.RenewalId.ToString("D")));

        caller.OnRenewals.Rows[mistake.RenewalId] = AccessRights.None;
        (await MistakesShown()).Should().BeEmpty();
    }

    /// <summary>On the same host, a caller without access gets the answer for a renewal that does not exist, and is told nothing of the availability.</summary>
    [Fact]
    public async Task TheRoutesAboutARenewal_WithoutAccess_AnswerAsForARenewalThatIsNotThere()
    {
        _factory.MetadataSlot.Set(AnAdministrator());
        foreach (var request in RenewalRequests.Append(AdministratorsRequest))
        {
            var answers = new List<(HttpStatusCode, string, string)>();
            foreach (var (exists, rights) in new[] { (true, AccessRights.None), (true, AccessRights.Write), (false, AccessRights.None) })
            {
                var application = OnlyTheRightOfARenewal(exists);
                _factory.ProbeSlot.Set(new IpRenewalDecisionWriterTests.CallerDouble { Token = "test-token", Rights = rights });
                answers.Add(await RefusalAsync(await SendAsync(request)));
                application.Invocations.Should().ContainSingle(request.Path);
            }

            answers.Distinct().Should().ContainSingle(request.Path);
            (answers[0].Item1, answers[0].Item2).Should().Be((HttpStatusCode.NotFound, IpErrorCodes.RecordNotFound), request.Path);
        }
    }

    /// <summary>The close through the writer that the host itself builds (<c>IpModule</c>): recorded, written and raised, with doubles only for Dataverse, the
    /// caller's rights and the engine.</summary>
    [Fact]
    public async Task ClosePeriod_ThroughTheHostsOwnWriter_WritesTheRowAndRaisesTheClose()
    {
        var world = InTheHost();
        using var switchedOn = new SwitchedOn(_factory.Services.GetRequiredService<IConfiguration>());

        var preview = await SendAsync(("GET", $"/api/ip/renewals/{world.RenewalId:D}/close-period", null));
        preview.StatusCode.Should().Be(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        using var shown = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
        shown.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "period", "dueDate", "lastPayableDate", "outcome", "rowVersion", "answers", "refusal", "closesOpenTasks", "paymentNotice");
        var rowVersion = shown.RootElement.GetProperty("rowVersion").GetString();

        var response = await SendAsync(("POST", $"/api/ip/renewals/{world.RenewalId:D}/close-period",
            new { outcome = IpRenewalDecisionKey.OutcomePaidOtherChannel, reason = "why", rowVersion }));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonSerializer.Deserialize<JsonElement>(body).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()).Should().BeEquivalentTo(
            new Dictionary<string, string>
            {
                ["renewalId"] = world.RenewalId.ToString("D"),
                ["outcome"] = IpRenewalDecisionKey.OutcomePaidOtherChannel,
                ["alreadyRecorded"] = "False",
                ["followsWithDailyCheck"] = "False",
                ["followUp"] = string.Empty,
                ["paymentNotice"] = string.Empty,
            });
        world.Row().GetAttributeValue<OptionSetValue>("sprk_outcome").Value.Should().Be((int)IpFactCodes.OutcomePaidOtherChannel);
        world.Written.Should().ContainSingle();
        world.Engine.Raises.Should().ContainSingle();
    }

    /// <summary>The decision on a period through the writer that the host itself builds: the members of both answers, by their names on the wire, and no raise.</summary>
    [Fact]
    public async Task ChangeDecision_ThroughTheHostsOwnWriter_WritesTheRowAndRaisesNothing()
    {
        var world = InTheHost();
        using var switchedOn = new SwitchedOn(_factory.Services.GetRequiredService<IConfiguration>());
        var path = $"/api/ip/renewals/{world.RenewalId:D}/decision";

        var preview = await SendAsync(("GET", path, null));
        preview.StatusCode.Should().Be(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        using var shown = JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
        shown.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(
            "period", "dueDate", "lastPayableDate", "decision", "decidedBy", "outcome", "rowVersion", "paymentUnderWay", "instructionNotice", "answers", "refusal");
        var answers = shown.RootElement.GetProperty("answers").EnumerateArray().ToList();
        answers.Should().HaveCount(3);
        foreach (var answer in answers)
            answer.EnumerateObject().Select(p => p.Name).Should().Equal("decision", "reasonRequired", "followUp", "refusal");
        (shown.RootElement.GetProperty("decidedBy").ValueKind, shown.RootElement.GetProperty("refusal").ValueKind).Should().Be((JsonValueKind.Null, JsonValueKind.Null));
        var rowVersion = shown.RootElement.GetProperty("rowVersion").GetString();

        var invalid = await RefusalAsync(await SendAsync(("POST", path, new { decision = "PAY", rowVersion, outcome = "PAID" })));
        (invalid.Status, invalid.Code).Should().Be((HttpStatusCode.BadRequest, IpErrorCodes.RenewalCloseInvalid));
        world.Written.Should().BeEmpty();

        var response = await SendAsync(("POST", path, new { decision = "HOLD", reason = "why", rowVersion }));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonSerializer.Deserialize<JsonElement>(body).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()).Should().BeEquivalentTo(
            new Dictionary<string, string>
            {
                ["renewalId"] = world.RenewalId.ToString("D"),
                ["decision"] = "HOLD",
                ["alreadyRecorded"] = "False",
                ["followUp"] = string.Empty,
            });
        world.Row().GetAttributeValue<OptionSetValue>("sprk_decision").Value.Should().Be((int)IpRenewalDecisionRules.DecisionHold);
        world.Written.Should().ContainSingle();
        world.Engine.Raises.Should().BeEmpty();
    }

    /// <summary>A mistake stated and settled through the host's own parts: in the ordinary way, and in the administrator's when the statement's record is not trusted.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMistake_IsStatedAndSettled_ThroughTheHostsOwnWriterAndReader(bool administrator)
    {
        var world = InTheHost();
        using var switchedOn = new SwitchedOn(_factory.Services.GetRequiredService<IConfiguration>());
        var renewal = $"/api/ip/renewals/{world.RenewalId:D}";
        async Task<JsonElement> Ok((string, string, object?) request)
        {
            var response = await SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return JsonSerializer.Deserialize<JsonElement>(body);
        }

        await Ok(("POST", $"{renewal}/close-period", new { outcome = IpRenewalDecisionKey.OutcomePaidOtherChannel, reason = "why", rowVersion = world.Row().RowVersion }));
        var stated = await Ok(("POST", $"{renewal}/closed-by-mistake", new { reason = "wrong", rowVersion = world.Row().RowVersion }));
        stated.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("renewalId", "statementId", "alreadyRecorded", "followsWithDailyCheck", "followUp");
        var statementId = stated.GetProperty("statementId").GetGuid();
        if (administrator)
        {
            world.LosesItsFacts(statementId);
            AnAdministrator(world.Columns);
        }

        var shown = await Ok(("GET", $"{renewal}/closed-by-mistake", null));
        shown.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "period", "dueDate", "lastPayableDate", "outcome", "paidOn", "rowVersion", "stated", "statementRefusal", "answers");
        shown.GetProperty("stated").GetProperty("trusted").GetBoolean().Should().Be(!administrator);
        var answer = new
        {
            statementId,
            outcome = IpRenewalDecisionKey.OutcomePaid,
            paidOn = "2026-05-01",
            reference = "a",
            reason = "it was paid",
            rowVersion = shown.GetProperty("rowVersion").GetString(),
        };
        if (administrator)
        {
            var refusal = await RefusalAsync(await SendAsync(("POST", $"{renewal}/true-outcome", answer)));
            (refusal.Status, refusal.Code).Should().Be((HttpStatusCode.InternalServerError, IpErrorCodes.RenewalMistakeNotTrusted));
        }

        var recorded = await Ok(("POST", administrator ? $"/api/ip/admin/renewals/{world.RenewalId:D}/true-outcome" : $"{renewal}/true-outcome", answer));

        recorded.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("renewalId", "outcome", "alreadyRecorded", "followsWithDailyCheck", "followUp");
        world.Row().GetAttributeValue<OptionSetValue>("sprk_outcome").Value.Should().Be((int)IpFactCodes.OutcomePaid);
        world.Written.Should().HaveCount(3);
        world.Engine.Raises.Should().HaveCount(3);
    }

    private IpRenewalDecisionWriterTests.World InTheHost()
    {
        var world = new IpRenewalDecisionWriterTests().ForAHost();
        _factory.AppSlot.Set(world.Entities);
        _factory.ProbeSlot.Set(world.Caller);
        _factory.RecordsSlot.Set(world.Records);
        _factory.GatewaySlot.Set(world.Engine);
        _factory.InProgressSlot.Set(world.InProgress);
        _factory.MetadataSlot.Set(world.Columns);
        return world;
    }

    /// <summary>The renewals switch of the shared host, on for one test.</summary>
    private sealed class SwitchedOn : IDisposable
    {
        private readonly IConfiguration _configuration;
        private readonly string? _before;

        public SwitchedOn(IConfiguration configuration)
        {
            (_configuration, _before) = (configuration, configuration[IpRenewalsOptions.EnabledKey]);
            configuration[IpRenewalsOptions.EnabledKey] = "true";
        }

        public void Dispose() => _configuration[IpRenewalsOptions.EnabledKey] = _before;
    }
}
