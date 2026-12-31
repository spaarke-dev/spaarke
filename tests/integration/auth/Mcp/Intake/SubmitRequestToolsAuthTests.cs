// AUTH — spaarke_submit_request and spaarke_commit_request_submit act only as the caller, and the Submit asks everything itself
// (spaarke-intake-pipeline-r1 task 044, FR-21 a; NFR-02, ADR-028 A10). KEEP path: security-auth.
//
// WHAT RUNS: both production tools over the REAL IntakeDocumentSubmit, submit service, run store and retry key (SubmitAsRequestWorld: Dataverse in
// memory; the caller's reads and rights are doubles). NOT HERE: the token refusals of the route (tests/integration/auth/Mcp/McpAuthTests.cs).

using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Microsoft.Xrm.Sdk;
using Spaarke.Core.Auth;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Intake.SubmitRequestToolHost;
using CapturingLoggerProvider = Sprk.Bff.Api.Tests.Api.Mcp.Tasks.CapturingLoggerProvider;
using World = Sprk.Bff.Api.Tests.Services.Communication.SubmitAsRequestWorld;

namespace Sprk.Bff.Api.Tests.Auth.Mcp.Intake;

public sealed class SubmitRequestToolsAuthTests
{
    private const string Name = "PRIVATE-stored.docx";

    private static readonly Guid Document = Guid.Parse("04400000-0000-4000-8000-0000000000d1");
    private static readonly Guid Unknown = Guid.Parse("04400000-0000-4000-8000-0000000000ee");
    private static readonly Guid Card = Guid.Parse("04400000-0000-4000-8000-0000000000ca");

    /// <summary>The tools over one world, with one retry cache.</summary>
    private sealed class Rig
    {
        private readonly InMemoryTenantCache _cache = new();

        public World World { get; } = new();

        public CapturingLoggerProvider Logs { get; } = new();

        public Rig()
        {
            World.Intake.Bed.Options.CurrentValue.Doors[IntakeDocumentSubmit.DoorName] = true;
            World.SeedDocument(Document, Name);
        }

        public Task<JsonElement> OpenAsync(Guid document, HttpContext? http = null, World.Person? person = null) => JsonOf(
            SubmitRequestTool.RunAsync(
                Args(new { documentId = document }), http ?? World.Http(person ?? World.Alex), World.DocumentSubmit(person), World.Dataverse.Object,
                Logs.CreateLogger("open"), CancellationToken.None));

        public Task<JsonElement> PressAsync(Guid document, Guid? card = null, HttpContext? http = null, World.Person? person = null) => JsonOf(
            CommitRequestSubmitTool.RunAsync(
                Args(new { documentId = document, requestType = "nda", idempotencyKey = card ?? Card }), http ?? World.Http(person ?? World.Alex),
                _cache, World.DocumentSubmit(person), World.Intake.Service(), EnvironmentUrl, TimeProvider.System, Logs.CreateLogger("press"), CancellationToken.None));

        private static Dictionary<string, JsonElement> Args(object arguments) =>
            JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(p => p.Name, p => p.Value);

        private static async Task<JsonElement> JsonOf(Task<CallToolResult> call) =>
            JsonSerializer.SerializeToElement(await call, McpJsonUtilities.DefaultOptions);
    }

    private static JsonElement Body(JsonElement result) => result.GetProperty("structuredContent");

    private static void ShouldBe(JsonElement result, string reasonCode, int status)
    {
        IsError(result).Should().BeTrue(result.GetRawText());
        Body(result).GetProperty("reasonCode").GetString().Should().Be(reasonCode);
        Body(result).GetProperty("status").GetInt32().Should().Be(status);
        result.GetRawText().Should().NotContain("PRIVATE");
    }

    private static string WithoutCorrelation(JsonElement result)
    {
        var node = JsonNode.Parse(result.GetRawText())!.AsObject();
        node["structuredContent"]!.AsObject().Remove("correlationId");
        return node.ToJsonString();
    }

    // ---- who may call --------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("no context")]
    [InlineData("not signed in")]
    [InlineData("no token")]
    [InlineData("no tenant")]
    public async Task WithoutASignedInPersonAndTheirToken_NothingIsAskedOrWritten(string missing)
    {
        var rig = new Rig();
        var http = rig.World.Http(World.Alex);
        switch (missing)
        {
            case "not signed in":
                http.User = new ClaimsPrincipal(new ClaimsIdentity(http.User.Claims)); // the claims without an authentication
                break;
            case "no token":
                http.Request.Headers.Remove("Authorization");
                break;
            case "no tenant":
                http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", World.Alex.Oid)], "test"));
                break;
        }

        rig.World.Dataverse.Mock.Invocations.Clear();
        var context = missing == "no context" ? null : http;
        var open = await SubmitRequestTool.RunAsync(
            null, context, rig.World.DocumentSubmit(), rig.World.Dataverse.Object, rig.Logs.CreateLogger("open"), CancellationToken.None);
        var press = await CommitRequestSubmitTool.RunAsync(
            null, context, new InMemoryTenantCache(), rig.World.DocumentSubmit(), rig.World.Intake.Service(), EnvironmentUrl, TimeProvider.System,
            rig.Logs.CreateLogger("press"), CancellationToken.None);

        foreach (var result in new[] { open, press })
        {
            ShouldBe(JsonSerializer.SerializeToElement(result, McpJsonUtilities.DefaultOptions), "DATAVERSE_USER_CONTEXT_REQUIRED", 401);
        }

        rig.World.Dataverse.Mock.Invocations.Should().BeEmpty();
    }

    [Fact]
    public void TheCommit_IsAppOnlyByName_AndANonDestructiveIdempotentWrite()
    {
        var tool = new CommitRequestSubmitTool().Create(new ServiceCollection().BuildServiceProvider());

        tool.ProtocolTool.Meta!["ui"]!["visibility"]!.AsArray().Select(v => v!.GetValue<string>()).Should().Equal("app");
        tool.ProtocolTool.Annotations!.ReadOnlyHint.Should().BeFalse();
        tool.ProtocolTool.Annotations.DestructiveHint.Should().BeFalse();
        tool.ProtocolTool.Annotations.IdempotentHint.Should().BeTrue();
        McpToolAuthorization.AppOnlyTools.Should().Contain("spaarke_commit_request_submit").And.NotContain("spaarke_submit_request");
        McpToolAuthorization.ModelCallableWrites.Should().NotContain(["spaarke_commit_request_submit", "spaarke_submit_request"]);

        // Must fire: declared model-visible, the startup validation refuses it.
        tool.ProtocolTool.Meta = null;
        var refuse = () => McpToolAuthorization.ValidateTool(tool, typeof(CommitRequestSubmitTool));
        refuse.Should().Throw<InvalidOperationException>();
    }

    // ---- the opening tool ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Open_ARefusedDocument_AndAnUnknownOne_AreOneNotFound()
    {
        var rig = new Rig();
        rig.World.DocumentRead = _ => World.Denied;

        var refused = await rig.OpenAsync(Document);
        var unknown = await rig.OpenAsync(Unknown);

        ShouldBe(refused, IntakeSubmitEndpoints.DocumentNotFoundCode, 404);
        WithoutCorrelation(unknown).Should().Be(WithoutCorrelation(refused));
    }

    [Fact]
    public async Task Open_ReadsOnlyTheRead_SoADocumentTheSubmitRefusesOpensLikeAnyOther()
    {
        var ordinary = await new Rig().OpenAsync(Document);
        var rig = new Rig();
        Restrict(rig);
        rig.World.Privileges[SubmitAsRequestAccept.CreateDocumentPrivilege] = CallerPrivilegeAnswerNotHeld;

        var opened = await rig.OpenAsync(Document);

        WithoutKey(opened).Should().Be(WithoutKey(ordinary), "the opening says nothing of the answer at Submit");
        ShouldBe(await rig.PressAsync(Document), IntakeSubmitEndpoints.ForbiddenCode, 403);

        static string WithoutKey(JsonElement result)
        {
            var node = JsonNode.Parse(result.GetRawText())!.AsObject();
            node["structuredContent"]!.AsObject().Remove("cardKey").Should().BeTrue();
            return node.ToJsonString();
        }
    }

    // ---- the submit --------------------------------------------------------------------------------------------------------------------

    private const Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrivilegeAnswer CallerPrivilegeAnswerNotHeld =
        Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrivilegeAnswer.NotHeld;

    private static void Restrict(Rig rig) => rig.World.Set(
        IntakeRunStore.DocumentEntity, Document, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));

    [Theory]
    [InlineData("nothing", null, 0)]
    [InlineData("the read", IntakeSubmitEndpoints.DocumentNotFoundCode, 404)]
    [InlineData("the read, not told", IntakeSubmitEndpoints.UnavailableCode, 503)]
    [InlineData("the right to create", IntakeSubmitEndpoints.ForbiddenCode, 403)]
    [InlineData("the document", CommitRequestSubmitTool.DocumentRefusedCode, 409)]
    [InlineData("the door", IntakeSubmitEndpoints.DisabledCode, 503)]
    public async Task Press_AsksEverythingItself_WithOrWithoutAnOpeningBefore(string withheld, string? reasonCode, int status)
    {
        async Task<(JsonElement Result, World World)> PressedAsync(bool openedBefore)
        {
            var rig = new Rig();
            if (openedBefore)
                IsError(await rig.OpenAsync(Document)).Should().BeFalse("everything was allowed when the card opened");
            switch (withheld)
            {
                case "the read":
                    rig.World.DocumentRead = _ => World.Denied;
                    break;
                case "the read, not told":
                    rig.World.DocumentRead = _ => new AuthorizationResult
                    {
                        IsAllowed = false,
                        ReasonCode = AuthorizationResult.SystemFailureReasonCode,
                        RuleName = "test",
                    };
                    break;
                case "the right to create":
                    rig.World.Privileges[SubmitAsRequestAccept.CreateDocumentPrivilege] = CallerPrivilegeAnswerNotHeld;
                    break;
                case "the document":
                    Restrict(rig);
                    break;
                case "the door":
                    rig.World.Intake.Bed.Options.CurrentValue.Doors[IntakeDocumentSubmit.DoorName] = false;
                    break;
            }

            return (await rig.PressAsync(Document), rig.World);
        }

        var (direct, directWorld) = await PressedAsync(openedBefore: false);
        var (opened, openedWorld) = await PressedAsync(openedBefore: true);

        WithoutCorrelation(direct).Should().Be(WithoutCorrelation(opened));
        if (reasonCode is null)
        {
            IsError(direct).Should().BeFalse(direct.GetRawText());
            directWorld.Requests.Should().ContainSingle();
            return;
        }

        ShouldBe(direct, reasonCode, status);
        directWorld.Requests.Should().BeEmpty();
        openedWorld.Requests.Should().BeEmpty();
        openedWorld.Intake.Uploads.Should().BeEmpty();
    }

    [Fact]
    public async Task Press_AfterARefusal_AsksAgain_AndAfterASuccess_AnswersTheSameRequest()
    {
        var rig = new Rig();
        Restrict(rig);
        ShouldBe(await rig.PressAsync(Document), CommitRequestSubmitTool.DocumentRefusedCode, 409);

        rig.World.Set(IntakeRunStore.DocumentEntity, Document, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Standard));
        var submitted = await rig.PressAsync(Document);
        var repeated = await rig.PressAsync(Document);

        IsError(submitted).Should().BeFalse(submitted.GetRawText());
        Body(repeated).GetRawText().Should().Be(Body(submitted).GetRawText());
        rig.World.Requests.Should().ContainSingle().Which.Id.Should().Be(Guid.Parse(Body(submitted).GetProperty("requestId").GetString()!));
    }

    [Fact]
    public async Task Press_WithTheKeyOfAnotherPersonsCard_AsksThatPerson_AndMakesTheirOwnRequest()
    {
        var rig = new Rig();
        var alex = await rig.PressAsync(Document);
        rig.World.DocumentRead = _ => World.Denied;
        ShouldBe(await rig.PressAsync(Document, person: World.Robin), IntakeSubmitEndpoints.DocumentNotFoundCode, 404);

        rig.World.DocumentRead = null;
        var robin = await rig.PressAsync(Document, person: World.Robin);

        IsError(robin).Should().BeFalse(robin.GetRawText());
        Body(robin).GetProperty("requestId").GetString().Should().NotBe(Body(alex).GetProperty("requestId").GetString());
        rig.World.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task NothingOfTheFileName_IsLogged()
    {
        var rig = new Rig();
        await rig.OpenAsync(Document);
        await rig.PressAsync(Document);
        rig.World.Unreadable(IntakeRunStore.DocumentEntity, Document);
        await rig.OpenAsync(Document);
        await rig.PressAsync(Document, Guid.NewGuid());

        rig.World.Requests.Should().ContainSingle("the first press submitted (non-vacuous)");
        rig.Logs.Lines.Should().NotBeEmpty().And.NotContain(l => l.Contains("PRIVATE"));
        rig.World.Intake.Bed.Logs.AllText().Should().NotBeEmpty().And.NotContain("PRIVATE");
    }
}
