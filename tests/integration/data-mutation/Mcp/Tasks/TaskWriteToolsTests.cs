// DATA-MUTATION — spaarke_create_task and spaarke_complete_task (spaarkeai-mcp-bff-api-r2 task 036, FR-07 write half, NFR-06, ADR-028 A10).
// KEEP path: data-mutation.
//
// WHAT RUNS. The tools' RunAsync over the REAL EventsCapability, and for a create the REAL RecordCreationService, on the SAME seams the
// REST route is tested on (EventsAuthHost: the real route filters, the host's Dataverse doubles, the one app-only create captured).
// A tool whose create differed from POST /api/v1/events fails the first test here; a tool that wrote twice for a retried key fails the
// retry tests. Mocks sit only at module boundaries (Dataverse, the caller-rights probe).
//
// CONTROLS. A different key is a second task and a different caller's "same" key is not a retry (must-not-fire of the retry key); a
// refused create is not remembered (the same key succeeds once the caller may create); an already-completed task is success with no second write,
// and a cancelled one keeps its refusal (the success is not a blanket swallow of the capability's 400).

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Events;
using Sprk.Bff.Api.Api.Events.Dtos;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Tasks;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;
using EventsAuthHost = Sprk.Bff.Api.Tests.Api.Events.EventEndpointsAuthorizationContractTests.EventsAuthHost;

namespace Sprk.Bff.Api.Tests.DataMutation.Mcp.Tasks;

public sealed class TaskWriteToolsTests
{
    private const string MattersSet = "sprk_matters";
    private const string CreateEventPrivilege = "prvCreatesprk_Event";
    private const string ConsoleUrl = "https://spaarke-test.crm.dynamics.com";
    private const string OidOne = "6f0c1a52-0000-4000-8000-000000000361";
    private const string OidTwo = "6f0c1a52-0000-4000-8000-000000000362";

    // ---- the world --------------------------------------------------------------------------------------------------------------------

    /// <summary>The caller may create events and holds Read + AppendTo on a matter that has a name and a number.</summary>
    private static Guid CallerWithAMatter(EventsAuthHost host)
    {
        var matter = Guid.NewGuid();
        host.Probe.Hold(CreateEventPrivilege);
        host.Probe.Grant(MattersSet, matter, AccessRights.Read | AccessRights.AppendTo);
        host.Entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync(MattersSet);
        host.RecordTypes.Setup(r => r.QueryRecordTypeRefAsync("sprk_matter", It.IsAny<CancellationToken>()))
            .ReturnsAsync(host.InCallerCatalog("sprk_matter", new Entity("sprk_recordtype_ref", Guid.NewGuid())
            {
                [Spaarke.Dataverse.RegardingRecordType.RecordNumberFieldColumn] = "sprk_matternumber",
            }));
        host.Entities.Setup(e => e.RetrieveAsync("sprk_matter", matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_matter", matter) { ["sprk_mattername"] = "Acme Holdings", ["sprk_matternumber"] = "MAT-361" });
        return matter;
    }

    private static (EventsCapability Capability, Func<string, HttpContext> Request) CapabilityOver(EventsAuthHost host)
    {
        var capability = new EventsCapability(
            host.Events.Object, host.RecordTypes.Object, host.Caller.Object, host.Identity.Object, host.Entities.Object,
            host.RecordCreation, host.CallerClient, host.Ownership, host.Probe, NullLogger<EventsCapability>.Instance);

        var services = new ServiceCollection().AddSingleton<CallerRecordAccessProbe>(host.Probe)
            .AddSingleton(host.RenewalStamps.Renewals).AddSingleton(host.RenewalStamps.Releases).BuildServiceProvider();
        HttpContext Request(string oid)
        {
            var context = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", oid), new Claim("tid", "tenant-361")], "TaskWriteTools")),
                RequestServices = services,
            };
            context.Request.Headers.Authorization = "Bearer caller-token";
            return context;
        }

        return (capability, Request);
    }

    /// <summary>Arguments that cannot be a task are refused before the capability is asked anything: no privilege and no rights question.</summary>
    private static void NoAccessQuestion(EventsAuthHost host)
    {
        host.Probe.RightsCalls.Should().BeEmpty("no rights question is asked about arguments that cannot be a task");
        host.Probe.PrivilegeCalls.Should().BeEmpty("no privilege question either");
    }

    private static IDictionary<string, JsonElement> Args(object arguments) =>
        JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    private static Task<ModelContextProtocol.Protocol.CallToolResult> Create(
        EventsCapability capability, HttpContext request, ITenantCache cache, object arguments) =>
        CreateTaskTool.RunAsync(Args(arguments), request, cache, capability, ConsoleUrl, NullLogger.Instance, CancellationToken.None);

    private static Task<ModelContextProtocol.Protocol.CallToolResult> Complete(
        EventsCapability capability, HttpContext request, ITenantCache cache, object arguments) =>
        CompleteTaskTool.RunAsync(Args(arguments), request, cache, capability, ConsoleUrl, NullLogger.Instance, CancellationToken.None);

    private static JsonElement Body(ModelContextProtocol.Protocol.CallToolResult result) => result.StructuredContent!.Value;

    private static string ReasonOf(ModelContextProtocol.Protocol.CallToolResult result)
    {
        result.IsError.Should().BeTrue();
        return Body(result).GetProperty("reasonCode").GetString()!;
    }

    // ---- create -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_WritesTheSameRowAsPostEvents_AndAnswersItsIdAndALink()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var matter = CallerWithAMatter(host);
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);

        var rest = await host.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/v1/events")
        {
            Content = JsonContent.Create(new
            {
                subject = "File the response",
                description = "Draft first",
                dueDate = "2026-12-04",
                priority = EventPriority.All[0].Value,
                regardingRecordType = 1,
                regardingRecordId = matter,
            }),
        });
        rest.StatusCode.Should().Be(HttpStatusCode.Created, await rest.Content.ReadAsStringAsync());

        var tool = await Create(capability, request(OidOne), new InMemoryTenantCache(), new
        {
            subject = "File the response",
            description = "Draft first",
            dueDate = "2026-12-04",
            priority = "low", // labels (routing eval F6): the same columns as the route's numbers
            regardingRecordType = "matter",
            regardingRecordId = matter,
            idempotencyKey = "k-1",
        });

        tool.IsError.Should().NotBe(true, tool.StructuredContent?.ToString());
        creates.Should().HaveCount(2, "one row from the route, one from the tool");
        var (viaRoute, viaTool) = (creates[0], creates[1]);
        viaTool.Table.Should().Be(viaRoute.Table);
        viaTool.Payload.Keys.Should().BeEquivalentTo(viaRoute.Payload.Keys, "the same columns are written");
        foreach (var key in viaRoute.Payload.Keys.Where(k => !k.Contains("eventid", StringComparison.OrdinalIgnoreCase)))
        {
            viaTool.Payload[key].Should().Be(viaRoute.Payload[key], $"column {key} is the same as the route's");
        }

        Body(tool).GetProperty("id").GetString().Should().Be(viaTool.Id.ToString("D"));
        Body(tool).GetProperty("replayed").GetBoolean().Should().BeFalse();
        Body(tool).GetProperty("link").GetString().Should().StartWith(ConsoleUrl).And.Contain(viaTool.Id.ToString("D"));
        tool.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Single().Text
            .Should().NotContain("Draft first", "the description is not echoed to the model");
    }

    [Fact]
    public async Task Create_RetriedWithTheSameKey_WritesOnce_AndAnswersTheFirstTasksId()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { subject = "Call the client", idempotencyKey = "k-retry" };

        var first = await Create(capability, request(OidOne), cache, arguments);
        var retry = await Create(capability, request(OidOne), cache, arguments);

        first.IsError.Should().NotBe(true, first.StructuredContent?.ToString());
        retry.IsError.Should().NotBe(true);
        creates.Should().ContainSingle("a retried key writes nothing the second time");
        Body(retry).GetProperty("id").GetString().Should().Be(Body(first).GetProperty("id").GetString());
        Body(first).GetProperty("replayed").GetBoolean().Should().BeFalse();
        Body(retry).GetProperty("replayed").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Create_WithADifferentKey_IsASecondTask()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();

        var first = await Create(capability, request(OidOne), cache, new { subject = "Call the client", idempotencyKey = "k-a" });
        var second = await Create(capability, request(OidOne), cache, new { subject = "Call the client", idempotencyKey = "k-b" });

        creates.Should().HaveCount(2);
        Body(second).GetProperty("id").GetString().Should().NotBe(Body(first).GetProperty("id").GetString());
    }

    [Fact]
    public async Task Create_TheSameKeyFromAnotherCaller_IsNotTheFirstCallersRetry()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { subject = "Call the client", idempotencyKey = "shared-key" };

        var one = await Create(capability, request(OidOne), cache, arguments);
        var two = await Create(capability, request(OidTwo), cache, arguments);

        one.IsError.Should().NotBe(true);
        two.IsError.Should().NotBe(true);
        creates.Should().HaveCount(2, "a key is per caller: caller two's key is not caller one's");
        Body(two).GetProperty("replayed").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Create_TheSameKeyWithDifferentInputs_IsRefusedAsKeyReused_AndWritesNothingNew()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();

        await Create(capability, request(OidOne), cache, new { subject = "Call the client", idempotencyKey = "k-reuse" });
        var reused = await Create(capability, request(OidOne), cache, new { subject = "Something else entirely", idempotencyKey = "k-reuse" });

        ReasonOf(reused).Should().Be(McpIdempotency.KeyReusedReasonCode);
        creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Create_ARefusedCreate_IsNotRemembered_SoTheSameKeyCanBeRetried()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { subject = "Call the client", idempotencyKey = "k-after-refusal" };

        var refused = await Create(capability, request(OidOne), cache, arguments); // no Create privilege in the world yet
        creates.Should().BeEmpty();
        host.Probe.Hold(CreateEventPrivilege);
        var retried = await Create(capability, request(OidOne), cache, arguments);

        refused.IsError.Should().BeTrue();
        retried.IsError.Should().NotBe(true, retried.StructuredContent?.ToString());
        creates.Should().ContainSingle("the refusal left no entry behind");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"subject\":\"x\"}")]
    [InlineData("{\"idempotencyKey\":\"k\"}")]
    [InlineData("{\"subject\":\"x\",\"idempotencyKey\":\"k\",\"owner\":\"someone\"}")]
    [InlineData("{\"subject\":\"x\",\"idempotencyKey\":\"k\",\"dueDate\":\"04/12/2026\"}")]
    [InlineData("{\"subject\":\"x\",\"idempotencyKey\":\"k\",\"priority\":\"highest\"}")]
    [InlineData("{\"subject\":\"x\",\"idempotencyKey\":\"k\",\"regardingRecordType\":\"court\"}")]
    [InlineData("{\"subject\":\"x\",\"idempotencyKey\":\"k\",\"regardingRecordType\":1.5}")]
    [InlineData("{\"subject\":\"x\",\"idempotencyKey\":\"k\",\"regardingRecordId\":\"not-a-guid\"}")]
    public async Task Create_WithWrongArguments_IsRefusedBeforeAnyAccessQuestion_AndWritesNothing(string json)
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);

        var result = await CreateTaskTool.RunAsync(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json), request(OidOne), new InMemoryTenantCache(),
            capability, ConsoleUrl, NullLogger.Instance, CancellationToken.None);

        result.IsError.Should().BeTrue();
        creates.Should().BeEmpty();
        NoAccessQuestion(host);
    }

    [Fact]
    public async Task Create_ARegardingTypeWithoutAnId_IsTheCapabilitysBadRequest_AndWritesNothing()
    {
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        var creates = host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);

        var result = await Create(capability, request(OidOne), new InMemoryTenantCache(), new { subject = "x", regardingRecordType = 1, idempotencyKey = "k" });

        ReasonOf(result).Should().Be(TaskToolSupport.InvalidArgumentReasonCode);
        Body(result).GetProperty("status").GetInt32().Should().Be(400);
        creates.Should().BeEmpty();
    }

    // ---- create: a create whose outcome is unknown (review F1) --------------------------------------------------------------------------

    private const string UnknownText = "may or may not have been created";

    [Fact]
    public async Task Create_WhenTheAppOnlyCreateFaultsAfterTheRowLanded_RemembersTheKey_AndARetryCreatesNothing()
    {
        // The app-only create can fault AFTER Dataverse stored the row (RecordCreationService: "a create that faulted may have landed"). The
        // capability answers Failed; "Nothing was saved" would be false, and forgetting the key makes the host's retry create a second task.
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        host.CaptureCreates();
        host.AppOnly.Setup(a => a.UpdateRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>(), It.IsAny<Guid?>()))
            .Callback<string, Guid, Dictionary<string, object?>, CancellationToken, Guid?>((table, id, fields, _, _) => host.AppOnlyCreates.Add((table, id, fields)))
            .ThrowsAsync(new HttpRequestException("The request timed out after the row was stored."));
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { subject = "Call the client", idempotencyKey = "k-landed" };

        var first = await Create(capability, request(OidOne), cache, arguments);
        var retry = await Create(capability, request(OidOne), cache, arguments);

        host.AppOnlyCreates.Should().ContainSingle("the row landed once; the retry with the same key must not create a second task");
        foreach (var answer in new[] { first, retry })
        {
            ReasonOf(answer).Should().Be(CreateTaskTool.CreateFailedReasonCode);
            Body(answer).GetProperty("message").GetString().Should().Contain(UnknownText).And.Contain("spaarke_list_tasks").And.NotContain("Nothing was saved");
        }
    }

    [Fact]
    public async Task Create_WhenTheCallerCancelsAfterTheRowLanded_StillAnswersItsId_AndARetryCreatesNothing()
    {
        // The caller goes away while the audit row is being written (a timeout on the host's side). The row exists. The create must not
        // be cancelled in flight, and the key must be left behind so the host's retry replays the id.
        await using var host = await EventsAuthHost.StartAsync();
        host.Probe.Hold(CreateEventPrivilege);
        host.CaptureCreates();
        using var caller = new CancellationTokenSource();
        host.Events.Setup(e => e.CreateEventLogAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback(() => caller.Cancel())
            .ThrowsAsync(new OperationCanceledException());
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { subject = "Call the client", idempotencyKey = "k-cancelled" };

        ModelContextProtocol.Protocol.CallToolResult? first = null;
        try
        {
            first = await CreateTaskTool.RunAsync(Args(arguments), request(OidOne), cache, capability, ConsoleUrl, NullLogger.Instance, caller.Token);
        }
        catch (OperationCanceledException)
        {
            // The old behaviour: the call threw and left no key.
        }

        var retry = await Create(capability, request(OidOne), cache, arguments);

        host.AppOnlyCreates.Should().ContainSingle("a retry after a caller who went away must not create a second task");
        first.Should().NotBeNull("the create was not cancelled in flight, so it answers");
        first!.IsError.Should().NotBe(true, first.StructuredContent?.ToString());
        retry.IsError.Should().NotBe(true, retry.StructuredContent?.ToString());
        Body(retry).GetProperty("replayed").GetBoolean().Should().BeTrue();
        Body(retry).GetProperty("id").GetString().Should().Be(Body(first).GetProperty("id").GetString());
    }

    [Fact]
    public async Task Create_ACreateThatWasRefusedWritesNothing_AndIsNotRemembered_SoItAnswersTheRefusalAgain()
    {
        // Must-not-fire: a Refused create is guaranteed to have written nothing, so it is NOT the "may or may not" answer and the key stays free.
        await using var host = await EventsAuthHost.StartAsync();
        var analysis = Guid.NewGuid();
        const string analysesSet = "sprk_analysises";
        host.Probe.Hold(CreateEventPrivilege);
        host.Probe.Grant(analysesSet, analysis, AccessRights.Read | AccessRights.AppendTo);
        host.Entities.Setup(e => e.GetEntitySetNameAsync("sprk_analysis", It.IsAny<CancellationToken>())).ReturnsAsync(analysesSet);
        host.RecordTypes.Setup(r => r.QueryRecordTypeRefAsync("sprk_analysis", It.IsAny<CancellationToken>())).ReturnsAsync((Entity?)null);
        host.ColumnProbe = (_, _) => throw new InvalidOperationException("metadata unavailable");
        host.CaptureCreates();
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { subject = "Review", regardingRecordType = 3, regardingRecordId = analysis, idempotencyKey = "k-refused" };

        var first = await Create(capability, request(OidOne), cache, arguments);
        var again = await Create(capability, request(OidOne), cache, arguments);

        foreach (var answer in new[] { first, again })
        {
            ReasonOf(answer).Should().Be("events.regarding_stamp_failed");
            Body(answer).GetProperty("message").GetString().Should().NotContain(UnknownText);
        }

        host.AppOnlyCreates.Should().BeEmpty("a refused create writes nothing");
    }

    // ---- complete ---------------------------------------------------------------------------------------------------------------------

    /// <summary>An event the caller may write, whose live status is <paramref name="initial"/> and follows what the capability writes.</summary>
    private static (Guid Id, Func<int> Status) WritableEvent(EventsAuthHost host, int initial)
    {
        var id = Guid.NewGuid();
        var status = initial;
        host.Probe.Grant(EventEndpoints.EventEntitySet, id, AccessRights.Read | AccessRights.Write);
        host.Events.Setup(e => e.GetEventAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Spaarke.Dataverse.EventEntity { Id = id, Name = "Filing deadline", StatusCode = status });
        host.Events.Setup(e => e.UpdateEventStatusAsync(id, EventStatusCode.Completed, It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
            .Callback(() => status = EventStatusCode.Completed)
            .Returns(Task.CompletedTask);
        host.Events.Setup(e => e.CreateEventLogAsync(id, EventLogAction.Completed, It.IsAny<string?>(), It.IsAny<Guid?>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());
        return (id, () => status);
    }

    private static void VerifyWrites(EventsAuthHost host, Guid id, Times times) =>
        host.Events.Verify(e => e.UpdateEventStatusAsync(id, EventStatusCode.Completed, It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), times);

    [Fact]
    public async Task Complete_AnOpenTask_IsCompletedOnce_AndAnswersItsStatusAndALink()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, status) = WritableEvent(host, EventStatusCode.Open);
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-1" });

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        status().Should().Be(EventStatusCode.Completed);
        VerifyWrites(host, id, Times.Once());
        Body(result).GetProperty("id").GetString().Should().Be(id.ToString("D"));
        Body(result).GetProperty("alreadyCompleted").GetBoolean().Should().BeFalse();
        Body(result).GetProperty("link").GetString().Should().StartWith(ConsoleUrl);
    }

    [Fact]
    public async Task Complete_RetriedWithTheSameKey_ReplaysTheFirstAnswer_WithoutCallingTheCapabilityAgain()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { taskId = id, idempotencyKey = "c-retry" };

        await Complete(capability, request(OidOne), cache, arguments);
        var retry = await Complete(capability, request(OidOne), cache, arguments);

        retry.IsError.Should().NotBe(true);
        Body(retry).GetProperty("replayed").GetBoolean().Should().BeTrue();
        VerifyWrites(host, id, Times.Once());
        host.Events.Verify(e => e.GetEventAsync(id, It.IsAny<CancellationToken>()), Times.Once, "the retry never reached the capability");
    }

    [Fact]
    public async Task Complete_AnAlreadyCompletedTask_WithANewKey_IsSuccess_AndWritesNothing()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Completed);
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-again" });

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        Body(result).GetProperty("alreadyCompleted").GetBoolean().Should().BeTrue();
        VerifyWrites(host, id, Times.Never());
    }

    [Fact(DisplayName = "405d must-fire: the MCP tool refuses a notice on a right under its own code; nothing is written")]
    public async Task Complete_ARightNotice_IsRefused_AndWritesNothing()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.MemberKeys[id] = "notice:sample-a:s1";
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-notice" });

        ReasonOf(result).Should().Be("rules.close.use_closure_route.notice");
        Body(result).GetProperty("status").GetInt32().Should().Be(409);
        VerifyWrites(host, id, Times.Never());
    }

    [Theory(DisplayName = "405b must-fire: the MCP tool refuses a renewal due Task with rules.close.use_closure_route, and a failed check as unavailable; nothing is written")]
    [InlineData(false, "rules.close.use_closure_route", 409)]
    [InlineData(true, "rules.close.use_closure_route.check_unavailable", 503)]
    public async Task Complete_ARenewalTask_IsRefused_AndWritesNothing(bool fault, string code, int status)
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RenewalDue;
        host.RenewalStamps.Fault = fault ? new TimeoutException("down") : null;
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-renewal" });

        ReasonOf(result).Should().Be(code);
        Body(result).GetProperty("status").GetInt32().Should().Be(status);
        VerifyWrites(host, id, Times.Never());
    }

    [Theory(DisplayName = "405b: the MCP tool says where a renewal Task is completed, and that one without its Action can't be closed any more")]
    [InlineData(false, "docket task list", "can't be closed any more")]
    [InlineData(true, "can't be closed any more; someone who may delete records can delete it", "docket task list")]
    public async Task Complete_ARenewalTask_SaysWhatWorks(bool actionGone, string says, string neverSays)
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RenewalDue;
        if (actionGone)
            host.RenewalStamps.ActionGone.Add(id);
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-renewal-words" });

        ReasonOf(result).Should().Be("rules.close.use_closure_route");
        Body(result).GetProperty("message").GetString().Should().Contain(says).And.NotContain(neverSays);
        VerifyWrites(host, id, Times.Never());
    }

    [Theory(DisplayName = "#4428 must-fire: the MCP tool refuses an engine Task whose type records an Action, in both positions of the renewals switch, in words that do not speak of a renewal, and answers a missing release as unavailable; nothing is written")]
    [InlineData(true, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.InForce, "rules.close.use_closure_route", 409)]
    [InlineData(false, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.InForce, "rules.close.use_closure_route", 409)]
    [InlineData(false, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.None, "rules.close.use_closure_route.check_unavailable", 503)]
    [InlineData(true, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.Faults, "rules.close.use_closure_route.check_unavailable", 503)]
    public async Task Complete_ATaskThatRecordsAnAction_IsRefused(
        bool renewalsOn, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead release, string code, int status)
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.BlockMember;
        host.RenewalStamps.TypeCodes[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction;
        host.RenewalStamps.RenewalsOn = renewalsOn;
        host.RenewalStamps.Release = release;
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-records" });

        ReasonOf(result).Should().Be(code);
        Body(result).GetProperty("status").GetInt32().Should().Be(status);
        var message = Body(result).GetProperty("message").GetString();
        message.Should().NotContainEquivalentOf("renewal").And.NotContain(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.TheAction);
        if (status == 409)
            message.Should().Be("This task was not completed. It has to be completed in the docket task list in Spaarke with Close, so that its next steps are started.");
        VerifyWrites(host, id, Times.Never());
    }

    [Fact(DisplayName = "#4428: the MCP tool's own words for a refusal that brings none are the complete core's words for a Task, not only of a renewal")]
    public void Complete_ARefusalWithoutWords_SpeaksOfATask() =>
        CompleteTaskTool.ErrorOf(new EventCapabilityResult<EventActionResponse>(EventCapabilityStatus.UseClosureRoute))
            .Message.Should().Be("This task was not completed. It has to be completed in the docket task list in Spaarke with Close, so that its next steps are started.");

    [Theory(DisplayName = "#4428 must-not-fire: the MCP tool completes a person's Task, also while the release in force cannot be read")]
    [InlineData(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.None)]
    [InlineData(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.Faults)]
    public async Task Complete_APersonsTask_WithoutARelease_IsCompleted(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead release)
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.Release = release;
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-person" });

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        VerifyWrites(host, id, Times.Once());
        host.RenewalStamps.ReleaseReads.Should().Be(0);
    }

    [Fact(DisplayName = "#4428 must-not-fire: an engine Task that is already completed, whose type records an Action, is the usual success: nothing is written, nothing refused")]
    public async Task Complete_AnAlreadyCompletedTaskThatRecordsAnAction_IsSuccess_AndWritesNothing()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Completed);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.BlockMember;
        host.RenewalStamps.TypeCodes[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction;
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-records-done" });

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        Body(result).GetProperty("alreadyCompleted").GetBoolean().Should().BeTrue();
        VerifyWrites(host, id, Times.Never());
    }

    [Theory(DisplayName = "#4428 access first: a caller without the right to an engine Task gets the access answer (the uniform not-found; for a reader, the usual 403), never 409 or 503; neither the stamps nor the release are read")]
    [InlineData(false, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.InForce, 404)]
    [InlineData(false, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.Faults, 404)]
    [InlineData(true, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.InForce, 403)]
    [InlineData(true, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.Faults, 403)]
    public async Task Complete_ATaskTheCallerMayNotComplete_IsTheAccessAnswer(
        bool reader, Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead release, int status)
    {
        await using var host = await EventsAuthHost.StartAsync();
        var id = Guid.NewGuid();
        if (reader)
            host.Probe.Grant(EventEndpoints.EventEntitySet, id, AccessRights.Read);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.BlockMember;
        host.RenewalStamps.TypeCodes[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction;
        host.RenewalStamps.Release = release;
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-no-right" });

        Body(result).GetProperty("status").GetInt32().Should().Be(status);
        if (status == 404)
        {
            ReasonOf(result).Should().Be(TaskToolSupport.NotFound.ReasonCode);
            Body(result).GetProperty("message").GetString().Should().Be(TaskToolSupport.NotFound.Message);
        }

        VerifyWrites(host, id, Times.Never());
        host.RenewalStamps.Asked.Should().BeEmpty();
        host.RenewalStamps.ReleaseReads.Should().Be(0);
    }

    [Fact(DisplayName = "#4428: the same retry key after a 503, and after a 409, gets a fresh answer")]
    public async Task Complete_TheSameKeyAfterARefusal_AnswersAfresh()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.BlockMember;
        host.RenewalStamps.TypeCodes[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction;
        host.RenewalStamps.Release = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.Faults;
        var (capability, request) = CapabilityOver(host);
        var cache = new InMemoryTenantCache();
        var arguments = new { taskId = id, idempotencyKey = "c-same-key" };

        var unavailable = await Complete(capability, request(OidOne), cache, arguments);
        host.RenewalStamps.Release = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.ReleaseRead.InForce;
        var refused = await Complete(capability, request(OidOne), cache, arguments);
        VerifyWrites(host, id, Times.Never());
        host.RenewalStamps.TypeCodes[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsNothing;
        var completed = await Complete(capability, request(OidOne), cache, arguments);

        Body(unavailable).GetProperty("status").GetInt32().Should().Be(503);
        Body(refused).GetProperty("status").GetInt32().Should().Be(409);
        completed.IsError.Should().NotBe(true, completed.StructuredContent?.ToString());
        Body(completed).GetProperty("replayed").GetBoolean().Should().BeFalse();
        VerifyWrites(host, id, Times.Once());
    }

    [Fact(DisplayName = "#4428 must-not-fire: the MCP tool completes an engine Task whose type records nothing as before")]
    public async Task Complete_ATaskThatRecordsNothing_IsCompleted()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.BlockMember;
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-records-nothing" });

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        VerifyWrites(host, id, Times.Once());
    }

    [Fact(DisplayName = "405b switch off: the MCP tool completes a renewal due Task as before; its stamps are read once, for whether it is a notice on a right (task 405d)")]
    public async Task Complete_ARenewalTask_WhileRenewalsAreOff_IsCompleted()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Open);
        host.RenewalStamps.MemberKeys[id] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RenewalDue;
        host.RenewalStamps.RenewalsOn = false;
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-renewal-off" });

        result.IsError.Should().NotBe(true, result.StructuredContent?.ToString());
        VerifyWrites(host, id, Times.Once());
        host.RenewalStamps.Asked.Should().ContainSingle();
    }

    [Fact]
    public async Task Complete_ACancelledTask_KeepsTheRefusal_AndWritesNothing()
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (id, _) = WritableEvent(host, EventStatusCode.Cancelled);
        var (capability, request) = CapabilityOver(host);

        var result = await Complete(capability, request(OidOne), new InMemoryTenantCache(), new { taskId = id, idempotencyKey = "c-cancelled" });

        ReasonOf(result).Should().Be(CompleteTaskTool.InvalidTransitionReasonCode);
        Body(result).GetProperty("status").GetInt32().Should().Be(400);
        VerifyWrites(host, id, Times.Never());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"taskId\":\"not-a-guid\",\"idempotencyKey\":\"k\"}")]
    [InlineData("{\"taskId\":\"00000000-0000-0000-0000-000000000000\",\"idempotencyKey\":\"k\"}")]
    [InlineData("{\"taskId\":\"e0360000-0000-4000-8000-000000000001\"}")]
    [InlineData("{\"taskId\":\"e0360000-0000-4000-8000-000000000001\",\"idempotencyKey\":\"k\",\"status\":\"cancelled\"}")]
    public async Task Complete_WithWrongArguments_IsRefusedBeforeAnyAccessQuestion_AndWritesNothing(string json)
    {
        await using var host = await EventsAuthHost.StartAsync();
        var (capability, request) = CapabilityOver(host);

        var result = await CompleteTaskTool.RunAsync(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json), request(OidOne), new InMemoryTenantCache(),
            capability, ConsoleUrl, NullLogger.Instance, CancellationToken.None);

        result.IsError.Should().BeTrue();
        NoAccessQuestion(host);
        host.Events.Invocations.Should().BeEmpty();
    }
}
