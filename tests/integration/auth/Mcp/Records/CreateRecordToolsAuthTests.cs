// AUTH — spaarke_create_record and spaarke_get_record_draft run only as the caller (spaarkeai-mcp-bff-api-r3 task 024; spec FR-01 b, c,
// FR-01 f, FR-15, NFR-05; ADR-009, ADR-015, ADR-028 A10). KEEP path: auth.
//
// WHAT RUNS: RecordCreateHost (tests/integration/contract/Api/Mcp/Records/RecordCreateHost.cs) — the production MCP module and route, the
// REAL RecordCreationService decision (the child-records route's), RecordDraftStore and RecordPrefillQueue, over module-boundary doubles
// only (tenant cache, the caller's scripted Dataverse, Service Bus).
//
// Seeding proof (recorded in notes/task-024-notes.md): dropping the caller's oid from RecordDraftStore.MetaCacheId makes
// GetRecordDraft_AnotherCallersDraft_IsTheSameNotFoundAsAnUnknownId fail (the other caller reads the draft); restored, it passes.

using FluentAssertions;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Records;

[Trait("category", "authorization")]
public sealed class CreateRecordToolsAuthTests
{
    private const string OtherTenant = "0b7c3a52-9d4e-4f1a-8c6b-2e5d7f9a1c3e";

    private static readonly Guid OtherCaller = Guid.Parse("5d2e8c1a-7b3f-4e9d-a6c4-1f8b2d7e3a90");

    private static object Create(string recordType = "matter", string key = "key-1", object[]? files = null) =>
        files is null
            ? new { recordType, fields = new { title = "Acme dispute" }, idempotencyKey = key }
            : new { recordType, fields = new { title = "Acme dispute" }, files, idempotencyKey = key };

    // ---- the create decision is the child-records route's ---------------------------------------------------------------------

    [Theory]
    [InlineData("matter", "prvCreatesprk_matter")]
    [InlineData("project", "prvCreatesprk_project")]
    public async Task CreateRecord_CallerWithoutCreatePrivilege_IsTheRoutesDenied_AndNothingIsStagedOrQueued(string recordType, string privilege)
    {
        await using var host = await RecordCreateHost.StartAsync();
        host.World.Dataverse.Held.Remove(privilege);

        var result = JsonOf(await host.RunCreateAsync(Create(recordType, files: [RecordCreateHost.Pdf("letter.pdf")])));

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be(ChildRecordEndpoints.DeniedCode, "the child-records route answers a caller without Create privilege so");
        Text(result).Should().Contain("may not create");
        host.World.Dataverse.PrivilegeQuestions.SelectMany(q => q).Should().Contain(privilege, "the decision asked the table's Create privilege");
        host.World.DraftsStored.Should().Be(0);
        host.World.Submitted.Should().BeEmpty();
        host.World.Dataverse.Posts.Should().BeEmpty("the decision writes nothing");
        host.World.Dataverse.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateRecord_CallerWithCreatePrivilege_IsDecidedAsTheCaller_AndWritesNothingToDataverse()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(Create()));

        IsError(result).Should().BeFalse(result.GetRawText());
        host.World.Dataverse.PrivilegeQuestions.SelectMany(q => q).Should().Contain("prvCreatesprk_matter");
        host.World.Dataverse.Posts.Should().BeEmpty();
        host.World.Dataverse.Patches.Should().BeEmpty();
        host.World.DraftsStored.Should().Be(1);
    }

    [Fact]
    public async Task CreateRecord_PrivilegeCheckFaults_FailsClosed_AndNothingIsStaged()
    {
        await using var host = await RecordCreateHost.StartAsync();
        host.World.Dataverse.PrivilegesThrowFor = "prvCreatesprk_matter";

        var result = JsonOf(await host.RunCreateAsync(Create()));

        IsError(result).Should().BeTrue(result.GetRawText());
        host.World.DraftsStored.Should().Be(0);
        host.World.Submitted.Should().BeEmpty();
    }

    [Theory]
    [InlineData("matter", "{\"sprk_mattername\":null}")]
    [InlineData("project", "{\"sprk_projectname\":null}")]
    public void DecisionPayload_IsThePrimaryNameSetToNull_AndNothingElse(string recordType, string expected)
    {
        // Owner decision 2026-12-13: no user text and no invented value enters the decision.
        CreateRecordTool.DecisionPayloadOf(RecordFieldSets.Get(recordType)!).GetRawText().Should().Be(expected);
    }

    // ---- no caller ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("unauthenticated")]
    [InlineData("no tid")]
    [InlineData("no context")]
    public async Task BothTools_NoCaller_AreUserContextRequired_AndNothingIsStoredOrRead(string shape)
    {
        await using var host = await RecordCreateHost.StartAsync();
        var draftId = Structured(JsonOf(await host.RunCreateAsync(Create()))).GetProperty("draftId").GetString()!;
        var writesBefore = host.World.Cache.Writes.Count;
        var http = shape switch
        {
            "unauthenticated" => host.DirectContext(authenticated: false),
            "no tid" => host.DirectContext(tid: null),
            _ => null,
        };

        var create = JsonOf(await CallCreateAsync(host, Create(key: "key-2"), http));
        var get = JsonOf(await CallGetAsync(host, draftId, http));

        foreach (var result in new[] { create, get })
        {
            IsError(result).Should().BeTrue(shape);
            Code(result).Should().Be(DataverseUserClientErrorCodes.UserContextRequired, shape);
            result.GetRawText().Should().NotContain("Acme dispute");
        }

        host.World.Cache.Writes.Count.Should().Be(writesBefore, "no caller stores nothing");
        host.World.Submitted.Should().BeEmpty();
    }

    // ---- the draft is the caller's alone ------------------------------------------------------------------------------------

    [Fact]
    public async Task GetRecordDraft_AnotherCallersDraft_IsTheSameNotFoundAsAnUnknownId()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var draftId = Structured(JsonOf(await host.RunCreateAsync(Create()))).GetProperty("draftId").GetString()!;

        var other = JsonOf(await host.RunGetAsync(draftId, host.DirectContext(oid: OtherCaller)));
        var unknown = JsonOf(await host.RunGetAsync(Guid.NewGuid().ToString("D"), host.DirectContext(oid: OtherCaller)));

        IsError(other).Should().BeTrue(other.GetRawText());
        Code(other).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Normalised(other).Should().Be(Normalised(unknown), "nothing tells another caller's draft from one that does not exist");
        other.GetRawText().Should().NotContain("Acme dispute").And.NotContain("letter.pdf");

        IsError(JsonOf(await host.RunGetAsync(draftId))).Should().BeFalse("the owner still reads it");
    }

    [Fact]
    public async Task GetRecordDraft_AnotherTenantsDraft_IsTheSameNotFoundAsAnUnknownId()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var draftId = Structured(JsonOf(await host.RunCreateAsync(Create()))).GetProperty("draftId").GetString()!;

        // The same oid in another tenant is another caller.
        var other = JsonOf(await host.RunGetAsync(draftId, host.DirectContext(tid: OtherTenant)));
        var unknown = JsonOf(await host.RunGetAsync(Guid.NewGuid().ToString("D"), host.DirectContext(tid: OtherTenant)));

        Code(other).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Normalised(other).Should().Be(Normalised(unknown));
        other.GetRawText().Should().NotContain("Acme dispute");
    }

    [Fact]
    public async Task GetRecordDraft_AnExpiredDraft_IsTheSameNotFoundAsAnUnknownId()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var draftId = Structured(JsonOf(await host.RunCreateAsync(Create()))).GetProperty("draftId").GetString()!;

        host.World.Time.Advance(RecordDraftStore.DraftLifetime + TimeSpan.FromSeconds(1));
        var expired = JsonOf(await host.RunGetAsync(draftId));
        var unknown = JsonOf(await host.RunGetAsync(Guid.NewGuid().ToString("D")));

        Code(expired).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Normalised(expired).Should().Be(Normalised(unknown));
    }

    [Fact]
    public async Task CreateRecord_TheSameKeyFromAnotherCaller_StagesThatCallersOwnDraft()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var mine = Structured(JsonOf(await host.RunCreateAsync(Create()))).GetProperty("draftId").GetString();
        var theirs = JsonOf(await host.RunCreateAsync(Create(), host.DirectContext(oid: OtherCaller)));

        IsError(theirs).Should().BeFalse(theirs.GetRawText());
        Structured(theirs).GetProperty("draftId").GetString().Should().NotBe(mine, "a retry key is the caller's alone");
        host.World.DraftsStored.Should().Be(2);
    }

    // ---- NFR-05 / FR-01 f: no value reaches the model or a log line ---------------------------------------------------------

    [Fact]
    public async Task CreateRecord_SentinelHintAndFileName_AppearInNoLogLine_NoModelText_AndNoJob()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = await host.CreateAsync(new
        {
            recordType = "matter",
            fields = new { title = RecordCreateHost.HintSentinel, description = RecordCreateHost.HintSentinel },
            files = new[] { RecordCreateHost.Pdf(RecordCreateHost.FileNameSentinel) },
            idempotencyKey = "key-sentinel",
        });
        var draftId = Structured(result).GetProperty("draftId").GetString()!;
        var refused = await host.CreateAsync(new
        {
            recordType = "matter",
            fields = new { title = RecordCreateHost.HintSentinel },
            files = new[] { new { name = RecordCreateHost.FileNameSentinel.Replace(".pdf", ".exe"), content = Convert.ToBase64String([1, 2, 3]) } },
            idempotencyKey = "key-sentinel-2",
        });
        var widget = await host.GetDraftAsync(draftId);

        IsError(result).Should().BeFalse(result.GetRawText());
        IsError(refused).Should().BeTrue();
        foreach (var modelVisible in new[] { result, refused })
        {
            modelVisible.GetRawText().Should().NotContain("SENTINEL", "the model sees counts, never a hint or a file name (FR-01 f)");
        }

        // The widget (app-only) is the one place the values come back.
        Structured(widget).GetProperty("hints").GetProperty("title").GetString().Should().Be(RecordCreateHost.HintSentinel);

        host.Logs.Entries.Should().Contain(e => e.Message.Contains(CreateRecordTool.ToolName), "the tool's telemetry line is written (non-vacuous)");
        host.Logs.Entries.Should().Contain(e => e.Message.Contains(GetRecordDraftTool.ToolName));
        foreach (var entry in host.Logs.Entries)
        {
            entry.Message.Should().NotContain("SENTINEL", "NFR-05: a log line carries no value or file name");
            foreach (var value in entry.Properties.Values)
            {
                (value?.ToString() ?? string.Empty).Should().NotContain("SENTINEL");
            }
        }

        host.World.Submitted.Should().ContainSingle()
            .Which.Payload!.RootElement.GetRawText().Should().NotContain("SENTINEL", "the job carries ids, never bytes or names");
    }

    private static Task<ModelContextProtocol.Protocol.CallToolResult> CallCreateAsync(RecordCreateHost host, object arguments, Microsoft.AspNetCore.Http.HttpContext? http) =>
        http is null
            ? CreateRecordTool.RunAsync(
                Args(arguments), null, host.World.Cache, host.World.Recording,
                (RecordDraftStore)host.Services.GetService(typeof(RecordDraftStore))!,
                null!, host.World.Dataverse, host.World.Probe, host.World.Time,
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None)
            : host.RunCreateAsync(arguments, http);

    private static Task<ModelContextProtocol.Protocol.CallToolResult> CallGetAsync(RecordCreateHost host, string draftId, Microsoft.AspNetCore.Http.HttpContext? http) =>
        http is null
            ? GetRecordDraftTool.RunAsync(Args(new { draftId }), null, (RecordDraftStore)host.Services.GetService(typeof(RecordDraftStore))!, CancellationToken.None)
            : host.RunGetAsync(draftId, http);
}
