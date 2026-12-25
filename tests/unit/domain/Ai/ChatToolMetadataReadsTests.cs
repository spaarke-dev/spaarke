using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Handlers;

/// <summary>
/// bff-performance-r1 task 011 (FR-07): the <c>dataverse.*</c> chat tool handlers read a table's metadata once per request
/// (<c>ChatToolMetadataReads</c> over <see cref="CallerMetadataReadMemo"/>), still as the caller; a table the caller cannot
/// read still fails at that read, before any write; and a failed read is not kept.
/// </summary>
/// <remarks>
/// The client is the REAL <see cref="DataverseUserClient"/> over a counting wire (<see cref="RealCallerClientRig"/>), not a
/// mock of <see cref="IDataverseUserClient"/>: the request's store is shared only for that concrete type
/// (<see cref="CallerMetadataReadMemo.For"/>), so a mocked client would prove nothing about sharing, and the wire is where the
/// caller's token can be seen. Each handler gets its own fresh client, as production resolves a transient client per scope.
/// </remarks>
public sealed class ChatToolMetadataReadsTests : TypedToolHandlerTestFixture
{
    private const string AccountMetadata = "EntityDefinitions(LogicalName='account')?$select=EntitySetName,PrimaryIdAttribute";

    /// <summary>The create tool's entity-set read (it also asks for the ownership type, so its path is its own).</summary>
    private const string AccountCreateMetadata =
        "EntityDefinitions(LogicalName='account')?$select=EntitySetName,PrimaryIdAttribute,OwnershipType";

    /// <summary>The write mapper's relationships read (a cleared column is resolved against the table's lookups).</summary>
    private const string AccountRelationships =
        "EntityDefinitions(LogicalName='account')?$select=LogicalName" +
        "&$expand=ManyToOneRelationships($select=ReferencingAttribute,ReferencingEntityNavigationPropertyName,ReferencedEntity)";

    private readonly RealCallerClientRig _rig = RealCallerClientRig.Create();
    private readonly CountingWire _wire = new();

    /// <summary>The caller's Dataverse wire, answered in memory; every request recorded with its method and Authorization header.</summary>
    private sealed class CountingWire : HttpMessageHandler
    {
        public ConcurrentQueue<(HttpMethod Method, string Path, string? Authorization)> Calls { get; } = new();

        /// <summary>A status to answer a GET of the path with instead of success (null: success).</summary>
        public Func<string, HttpStatusCode?>? Fault { get; set; }

        public int Count(HttpMethod method, string path) => Calls.Count(c => c.Method == method && c.Path == path);

        public int Count(HttpMethod method) => Calls.Count(c => c.Method == method);

        /// <summary>Every GET of <paramref name="table"/>'s <c>EntityDefinitions(…)</c> metadata, whatever its query shape.</summary>
        public int MetadataReads(string table) => Calls.Count(c =>
            c.Method == HttpMethod.Get
            && c.Path.StartsWith($"EntityDefinitions(LogicalName='{table}')", StringComparison.Ordinal));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var original = request.RequestUri!.OriginalString;
            var path = original[(original.IndexOf("/api/data/v9.2/", StringComparison.Ordinal) + "/api/data/v9.2/".Length)..];
            Calls.Enqueue((request.Method, path, request.Headers.Authorization?.ToString()));

            if (request.Method != HttpMethod.Get)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));

            if (Fault?.Invoke(path) is { } status)
                return Task.FromResult(new HttpResponseMessage(status));

            var body = path.StartsWith("EntityDefinitions(", StringComparison.Ordinal)
                ? JsonSerializer.Serialize(new { EntitySetName = "accounts", PrimaryIdAttribute = "accountid" })
                : path.StartsWith("accounts?", StringComparison.Ordinal)
                    ? JsonSerializer.Serialize(new { value = Array.Empty<object>() }) // a list query
                    : JsonSerializer.Serialize(new { accountid = Guid.Empty, name = "Contoso" });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    /// <summary>The chat request, made the ambient request the real client takes the caller's bearer token from.</summary>
    private static HttpContextAccessor InAChatRequest()
    {
        var request = RealCallerClientRig.Request();
        request.User = new ClaimsPrincipal(new ClaimsIdentity("test"));
        var accessor = new HttpContextAccessor { HttpContext = request };
        return accessor;
    }

    private DataverseDeleteRecordHandler DeleteTool(IHttpContextAccessor requests) =>
        new(_rig.NewClient(_wire), CreateLogger<DataverseDeleteRecordHandler>(), requests);

    private static (ICallerSystemUserResolver Caller, ISystemUserIdentityResolver Identity) InternalCaller()
    {
        var callerResolver = new Mock<ICallerSystemUserResolver>();
        callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(Guid.NewGuid().ToString("D")));
        var identityResolver = new Mock<ISystemUserIdentityResolver>();
        identityResolver.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        return (callerResolver.Object, identityResolver.Object);
    }

    private DataverseDescribeHandler DescribeTool(IHttpContextAccessor requests)
    {
        var (caller, identity) = InternalCaller();
        return new DataverseDescribeHandler(
            _rig.NewClient(_wire), CreateLogger<DataverseDescribeHandler>(), requests, caller, identity,
            new AppOnlyDocumentWorld().Narrowing,
            Sprk.Bff.Api.Tests.Api.ExternalAccess.InvoiceFamilyHidingStubs.ChildTablesShown,
            Sprk.Bff.Api.Tests.TestInfrastructure.ExternalVisibilitySeams.AllVisible);
    }

    private DataverseReadQueryHandler ReadQueryTool(IHttpContextAccessor requests)
    {
        var (caller, identity) = InternalCaller();
        return new DataverseReadQueryHandler(
            _rig.NewClient(_wire), CreateLogger<DataverseReadQueryHandler>(), requests, caller, identity,
            new AppOnlyDocumentWorld().Narrowing,
            Sprk.Bff.Api.Tests.Api.ExternalAccess.InvoiceFamilyHidingStubs.ChildTablesShown,
            Sprk.Bff.Api.Tests.TestInfrastructure.ExternalVisibilitySeams.AllVisible);
    }

    private DataverseCreateRecordHandler CreateTool(IHttpContextAccessor requests) =>
        new(_rig.NewClient(_wire), CreateLogger<DataverseCreateRecordHandler>(),
            new Sprk.Bff.Api.Services.Ai.Handoff.HandoffUrlBuilder("https://spaarkedev1.crm.dynamics.com"),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Sprk.Bff.Api.Tests.TestInfrastructure.IdentityNormalizationFixtures.NoLinkedContact(),
            Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.RouteRecordCreation.Default(
                new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
                new Mock<Spaarke.Dataverse.IFieldMappingDataverseService>().Object,
                Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure()),
            requests: requests);

    private Task<ToolResult> CreateAsync(IHttpContextAccessor requests) =>
        CreateTool(requests).ExecuteChatAsync(
            // A null column is a clear: the write mapper reads the table's relationships to tell whether it is a lookup.
            BuildChatInvocationContext(toolArgumentsJson: """{"tablename":"account","item":{"name":"Contoso","description":null}}"""),
            BuildAnalysisTool(handlerClass: nameof(DataverseCreateRecordHandler), name: "SYS-Dataverse Create Record"),
            CancellationToken.None);

    private Task<ToolResult> ReadQueryAsync(IHttpContextAccessor requests) =>
        ReadQueryTool(requests).ExecuteChatAsync(
            BuildChatInvocationContext(toolArgumentsJson: JsonSerializer.Serialize(new { querytext = "SELECT name FROM account" })),
            BuildAnalysisTool(handlerClass: nameof(DataverseReadQueryHandler), name: "SYS-Dataverse Read Query"),
            CancellationToken.None);

    private Task<ToolResult> DeleteAsync(IHttpContextAccessor requests, Guid recordId) =>
        DeleteTool(requests).ExecuteChatAsync(
            BuildChatInvocationContext(toolArgumentsJson: $$"""{"tablename":"account","hasUserApproved":true,"recordId":"{{recordId:D}}"}"""),
            BuildAnalysisTool(handlerClass: nameof(DataverseDeleteRecordHandler), name: "SYS-Dataverse Delete Record"),
            CancellationToken.None);

    [Fact(DisplayName = "Task 011: two tool calls on one table in one request read its metadata once, every call as the caller")]
    public async Task InOneRequest_TheDescribeAndDeleteTools_OnOneTable_ReadItsMetadataOnce_AsTheCaller()
    {
        var requests = InAChatRequest();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        var described = await DescribeTool(requests).ExecuteChatAsync(
            BuildChatInvocationContext(toolArgumentsJson: $$"""{"path":"tables/account/records/{{first:D}}"}"""),
            BuildAnalysisTool(handlerClass: nameof(DataverseDescribeHandler), name: "SYS-Dataverse Describe"),
            CancellationToken.None);
        var deletedFirst = await DeleteAsync(requests, first);
        var deletedSecond = await DeleteAsync(requests, second);

        described.Success.Should().BeTrue("the tool succeeded: {0}", described.ErrorMessage);
        deletedFirst.Success.Should().BeTrue("the tool succeeded: {0}", deletedFirst.ErrorMessage);
        deletedSecond.Success.Should().BeTrue("the tool succeeded: {0}", deletedSecond.ErrorMessage);
        // Every metadata GET of the table, whatever its query shape: the tools do not all ask the same one, so counting a
        // single path would miss a read that was never shared.
        _wire.MetadataReads("account").Should().Be(1,
            "the describe tool read the table's metadata; both deletes in the same request were answered from the request's store");
        _wire.Count(HttpMethod.Delete).Should().Be(2, "each delete still goes to Dataverse");
        _wire.Calls.Select(c => c.Authorization).Distinct().Should().Equal(
            new[] { "Bearer " + RealCallerClientRig.DataverseTokenFor() },
            "every read and write, the one metadata read included, went out with the caller's own Dataverse token");
    }

    [Fact(DisplayName = "Task 011: two creates on one table in one request read its entity set and its relationships once each, every call as the caller")]
    public async Task InOneRequest_TwoCreates_OnOneTable_ReadItsEntitySetOnce_AndItsRelationshipsOnce_AsTheCaller()
    {
        var requests = InAChatRequest();

        var first = await CreateAsync(requests);
        var second = await CreateAsync(requests);

        first.Success.Should().BeTrue("the tool succeeded: {0}", first.ErrorMessage);
        second.Success.Should().BeTrue("the tool succeeded: {0}", second.ErrorMessage);
        _wire.Count(HttpMethod.Get, AccountCreateMetadata).Should().Be(1, "the second create's entity-set read came from the request's store");
        _wire.Count(HttpMethod.Get, AccountRelationships).Should().Be(1, "the second create's relationships read came from the request's store");
        _wire.MetadataReads("account").Should().Be(2, "no other metadata read of the table was made");
        _wire.Count(HttpMethod.Post).Should().Be(2, "each create still goes to Dataverse");
        _wire.Calls.Select(c => c.Authorization).Distinct().Should().Equal(
            new[] { "Bearer " + RealCallerClientRig.DataverseTokenFor() },
            "every read and write went out with the caller's own Dataverse token");
    }

    [Fact(DisplayName = "Task 011: two read_query calls on one table in one request read its metadata once, as the caller")]
    public async Task InOneRequest_TwoReadQueries_OnOneTable_ReadItsMetadataOnce_AsTheCaller()
    {
        var requests = InAChatRequest();

        var first = await ReadQueryAsync(requests);
        var second = await ReadQueryAsync(requests);

        first.Success.Should().BeTrue("the tool succeeded: {0}", first.ErrorMessage);
        second.Success.Should().BeTrue("the tool succeeded: {0}", second.ErrorMessage);
        _wire.MetadataReads("account").Should().Be(1, "the second query's metadata read came from the request's store");
        _wire.Calls.Count(c => c.Method == HttpMethod.Get && c.Path.StartsWith("accounts?", StringComparison.Ordinal))
            .Should().Be(2, "each query still goes to Dataverse");
        _wire.Calls.Select(c => c.Authorization).Distinct().Should().Equal(
            new[] { "Bearer " + RealCallerClientRig.DataverseTokenFor() },
            "every read, the one metadata read included, went out with the caller's own Dataverse token");
    }

    // ---- uac-r2 access review conditions: the request's store is the request's alone --------------------------------------
    //
    // A real DataverseUserClient fails closed without an ambient HttpContext (it never reaches the wire), so code that truly has
    // no request (a detached runner, a job, a continuation) cannot be watched on the wire. These tests therefore separate the two
    // contexts the production code never separates: the AMBIENT request (what the client takes its bearer from, so the read can
    // be sent and counted) and the accessor handed to ChatToolMetadataReads.For (what picks the store). An accessor whose
    // HttpContext is null is exactly what a continuation that outlived its request holds; the ambient request only lets the
    // wire see whether that call shared anything.

    private static IHttpContextAccessor NoRequest()
    {
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.SetupGet(a => a.HttpContext).Returns((HttpContext?)null);
        return accessor.Object;
    }

    [Fact(DisplayName = "uac-r2 condition: with no HttpContext, each call gets a memo of its own; two calls both read Dataverse")]
    public async Task WithNoHttpContext_EachCall_GetsAMemoOfItsOwn_SoTwoCallsBothReadDataverse()
    {
        _ = InAChatRequest(); // the ambient request only so the client can send; the accessor below is the detached one
        var detached = NoRequest();

        var first = ChatToolMetadataReads.For(_rig.NewClient(_wire), detached);
        var second = ChatToolMetadataReads.For(_rig.NewClient(_wire), detached);
        await first.GetAsync(AccountMetadata, CancellationToken.None);
        await second.GetAsync(AccountMetadata, CancellationToken.None);

        first.Should().NotBeSameAs(second);
        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(2,
            "no request means no shared store: the second detached call read Dataverse itself");
    }

    [Fact(DisplayName = "uac-r2 condition: with no HttpContext, nothing from an earlier request's store is reused")]
    public async Task WithNoHttpContext_NothingFromAnEarlierRequestsStore_IsReused()
    {
        var requests = InAChatRequest();

        // Control: inside the request the store IS shared (else this test could pass for the wrong reason).
        await ChatToolMetadataReads.For(_rig.NewClient(_wire), requests).GetAsync(AccountMetadata, CancellationToken.None);
        await ChatToolMetadataReads.For(_rig.NewClient(_wire), requests).GetAsync(AccountMetadata, CancellationToken.None);
        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(1, "control: the request's own second call was answered from its store");

        // The same table, asked with no HttpContext after the request populated its store: asked again, never answered from it.
        await ChatToolMetadataReads.For(_rig.NewClient(_wire), NoRequest()).GetAsync(AccountMetadata, CancellationToken.None);

        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(2, "the detached call read Dataverse; it did not reuse the request's answer");
    }

    [Fact(DisplayName = "uac-r2 condition: two different HttpContexts never share an answer")]
    public async Task TwoDifferentHttpContexts_NeverShareAnAnswer()
    {
        var requests = new HttpContextAccessor { HttpContext = RealCallerClientRig.Request() };
        var requestA = requests.HttpContext!;

        await ChatToolMetadataReads.For(_rig.NewClient(_wire), requests).GetAsync(AccountMetadata, CancellationToken.None);
        await ChatToolMetadataReads.For(_rig.NewClient(_wire), requests).GetAsync(AccountMetadata, CancellationToken.None);
        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(1, "control: request A shares its own answer");

        requests.HttpContext = RealCallerClientRig.Request(); // a different request B
        requests.HttpContext.Should().NotBeSameAs(requestA);
        await ChatToolMetadataReads.For(_rig.NewClient(_wire), requests).GetAsync(AccountMetadata, CancellationToken.None);
        await ChatToolMetadataReads.For(_rig.NewClient(_wire), requests).GetAsync(AccountMetadata, CancellationToken.None);

        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(2,
            "request B read Dataverse once for itself (not answered from A's store), then shared its own");
    }

    [Fact(DisplayName = "Task 011 negative: a table the caller cannot read fails at the metadata read, and nothing is deleted")]
    public async Task ATableTheCallerCannotRead_FailsAtTheMetadataRead_BeforeAnyWrite()
    {
        _wire.Fault = path => path == AccountMetadata ? HttpStatusCode.NotFound : null;
        var requests = InAChatRequest();

        var result = await DeleteAsync(requests, Guid.NewGuid());

        result.Success.Should().BeFalse();
        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(1);
        _wire.Count(HttpMethod.Delete).Should().Be(0, "the caller's failed metadata read stops the tool before any write");
    }

    [Fact(DisplayName = "Task 011 negative: a failed metadata read is not kept; the next call in the request asks again")]
    public async Task AFailedMetadataRead_IsNotKept_TheNextCallInTheRequestAsksAgain()
    {
        var faults = 1;
        _wire.Fault = path => path == AccountMetadata && faults-- > 0 ? HttpStatusCode.ServiceUnavailable : null;
        var requests = InAChatRequest();

        var failed = await DeleteAsync(requests, Guid.NewGuid());
        var retried = await DeleteAsync(requests, Guid.NewGuid());

        failed.Success.Should().BeFalse();
        retried.Success.Should().BeTrue("the tool succeeded: {0}", retried.ErrorMessage);
        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(2, "a failure is never remembered");
        _wire.Count(HttpMethod.Delete).Should().Be(1, "only the call whose metadata read succeeded deleted");
    }
}
