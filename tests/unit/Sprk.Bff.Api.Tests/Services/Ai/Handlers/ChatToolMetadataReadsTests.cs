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

    private DataverseDescribeHandler DescribeTool(IHttpContextAccessor requests)
    {
        var callerResolver = new Mock<ICallerSystemUserResolver>();
        callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(Guid.NewGuid().ToString("D")));
        var identityResolver = new Mock<ISystemUserIdentityResolver>();
        identityResolver.Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        return new DataverseDescribeHandler(
            _rig.NewClient(_wire), CreateLogger<DataverseDescribeHandler>(), requests, callerResolver.Object, identityResolver.Object,
            new AppOnlyDocumentWorld().Narrowing,
            Sprk.Bff.Api.Tests.Api.ExternalAccess.InvoiceFamilyHidingStubs.ChildTablesShown,
            Sprk.Bff.Api.Tests.TestInfrastructure.ExternalVisibilitySeams.AllVisible);
    }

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
        _wire.Count(HttpMethod.Get, AccountMetadata).Should().Be(1,
            "the describe tool read the table's metadata; both deletes in the same request were answered from the request's store");
        _wire.Count(HttpMethod.Delete).Should().Be(2, "each delete still goes to Dataverse");
        _wire.Calls.Select(c => c.Authorization).Distinct().Should().Equal(
            new[] { "Bearer " + RealCallerClientRig.DataverseTokenFor() },
            "every read and write, the one metadata read included, went out with the caller's own Dataverse token");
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
