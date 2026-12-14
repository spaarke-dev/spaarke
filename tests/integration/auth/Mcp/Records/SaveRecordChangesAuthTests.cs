// AUTH — spaarke_save_record_changes runs only as the caller, on the caller's own proposal, and decides every check again
// (spaarkeai-mcp-bff-api-r3 task 043; spec FR-12, FR-15 b, d, NFR-04, NFR-05; ADR-009, ADR-015, ADR-028 A10). KEEP path: auth.
//
// WHAT RUNS: SaveRig (tests/integration/data-mutation/Mcp/Records/SaveRig.cs) over task 042's RecordUpdateHost: the REAL RecordUpdateService
// over the caller's recorded Dataverse, the REAL RecordDraftStore, task 022's StagedSaveRig per file save.
//
// Seeding proof (recorded in notes/task-043-notes.md): dropping the caller's oid from RecordDraftStore.MetaCacheId makes
// Save_AnotherCallersProposal_IsDraftNotFound_AndWritesNothing fail (the other caller's save finds the proposal and writes); restored, it passes.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Records.SaveRig;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Records;

[Trait("category", "authorization")]
public sealed class SaveRecordChangesAuthTests
{
    private const string OtherTenant = "0b7c3a52-9d4e-4f1a-8c6b-2e5d7f9a1c3e";

    private static readonly Guid OtherCaller = Guid.Parse("5d2e8c1a-7b3f-4e9d-a6c4-1f8b2d7e3a90");

    // ---- the proposal is the caller's own (FR-15 d) -----------------------------------------------------------------------------

    [Fact]
    public async Task Save_AnotherCallersProposal_IsDraftNotFound_AndWritesNothing()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);

        var save = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true, http: rig.Host.DirectContext(oid: OtherCaller)));
        var discard = JsonOf(await rig.DiscardAsync(draftId, http: rig.Host.DirectContext(oid: OtherCaller)));

        Code(save).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Code(discard).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.User.Patches.Should().BeEmpty();
        rig.SaveRequests.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the owner's proposal is untouched");
    }

    [Fact]
    public async Task Save_AnotherTenantsCallerWithTheSameOid_IsDraftNotFound_AndWritesNothing()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);

        var save = JsonOf(await rig.SaveAsync(draftId, ["title"], http: rig.Host.DirectContext(tid: OtherTenant)));
        var discard = JsonOf(await rig.DiscardAsync(draftId, http: rig.Host.DirectContext(tid: OtherTenant)));

        Code(save).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Code(discard).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.User.Patches.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    [Fact]
    public async Task Save_AnExpiredProposal_IsDraftNotFound_AndWritesNothing()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        rig.Host.World.Time.Advance(RecordDraftStore.DraftLifetime + TimeSpan.FromSeconds(1));

        var save = JsonOf(await rig.SaveAsync(draftId, ["title"]));
        var discard = JsonOf(await rig.DiscardAsync(draftId));

        Code(save).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Code(discard).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.User.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task Save_ACreateDraftsId_IsDraftNotFound_AndWritesNothing()
    {
        await using var rig = await StartAsync();
        var owner = rig.Owner;
        var created = await rig.Drafts.CreateAsync(owner, new RecordDraftNew(RecordDraftKind.Create, "matter", new Dictionary<string, string>(), []));
        var draftId = Guid.ParseExact(created.Value!.DraftId, "N").ToString("D");

        var save = JsonOf(await rig.SaveAsync(draftId, ["title"]));
        var discard = JsonOf(await rig.DiscardAsync(draftId));

        Code(save).Should().Be(RecordDraftStore.NotFoundReasonCode, "only an update proposal can be saved here");
        Code(discard).Should().Be(RecordDraftStore.NotFoundReasonCode, "nor discarded: the create draft is spaarke_commit_record_create's");
        (await rig.Drafts.GetAsync(owner, created.Value.DraftId)).Value.Should().NotBeNull();
        rig.User.Patches.Should().BeEmpty();
    }

    // ---- no caller (ADR-028 A10) ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("unauthenticated")]
    [InlineData("no tid")]
    [InlineData("no context")]
    public async Task SaveAndDiscard_NoCaller_AreUserContextRequired_AndNothingIsReadOrWritten(string shape)
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        var http = shape switch
        {
            "unauthenticated" => rig.Host.DirectContext(authenticated: false),
            "no tid" => rig.Host.DirectContext(tid: null),
            _ => null,
        };

        foreach (var arguments in new object[]
                 {
                     new { draftId, fields = new[] { "title" }, idempotencyKey = "press-1" },
                     new { draftId, action = "discard", idempotencyKey = "cancel-1" },
                 })
        {
            var result = JsonOf(await SaveRecordChangesTool.RunAsync(
                Args(arguments), http, rig.Host.World.Cache, rig.Drafts, rig.Updates, (_, _, _) => throw new InvalidOperationException("no save"),
                rig.User, RecordToolsHost.EnvironmentUrl, NullLogger.Instance, CancellationToken.None));
            Code(result).Should().Be(DataverseUserClientErrorCodes.UserContextRequired, shape);
        }

        rig.User.Patches.Should().BeEmpty();
        rig.User.PickReads.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    [Fact]
    public async Task Save_ThePickReadAnswersUserContextRequired_IsUserContextRequired_AndNothingIsWritten()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Practice Area", "Employment")]);
        rig.Host.World.User.Lookups.Override = () =>
            DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.UserContextRequired, "no user token");

        // The pick read goes through the lookup tables' stub: an override there answers it as the client would without a caller token.
        rig.Host.World.User.Lookups.Tables.Remove("sprk_practicearea_refs");
        var result = JsonOf(await rig.SaveAsync(
            draftId, ["practiceArea"], picks: new Dictionary<string, string> { ["practiceArea"] = RecordUpdateHost.EmploymentId.ToString("D") }));

        Code(result).Should().Be(DataverseUserClientErrorCodes.UserContextRequired, "no app-only fallback for the pick check (ADR-028 A10)");
        rig.User.Patches.Should().BeEmpty("an unverified pick writes nothing, whatever the reason");
    }

    // ---- app-only (NFR-04, ADR-015) ---------------------------------------------------------------------------------------------

    [Fact]
    public void Tool_IsAppOnlyByName_AndANonDestructiveIdempotentWrite()
    {
        var tool = new SaveRecordChangesTool().Create(new ServiceCollection().BuildServiceProvider());

        tool.ProtocolTool.Meta!["ui"]!["visibility"]!.AsArray().Select(v => v!.GetValue<string>()).Should().Equal("app");
        tool.ProtocolTool.Annotations!.ReadOnlyHint.Should().BeFalse();
        tool.ProtocolTool.Annotations.DestructiveHint.Should().BeFalse();
        tool.ProtocolTool.Annotations.IdempotentHint.Should().BeTrue();
        tool.ProtocolTool.Title.Should().NotBeNullOrWhiteSpace();
        SaveRecordChangesTool.Description.Length.Should().BeLessThanOrEqualTo(1_024);
        McpToolAuthorization.AppOnlyTools.Should().Contain(SaveRecordChangesTool.ToolName);
        McpToolAuthorization.ModelCallableWrites.Should().NotContain(SaveRecordChangesTool.ToolName);

        // Must fire: declared model-visible, the startup validation refuses it.
        tool.ProtocolTool.Meta = null;
        var refuse = () => McpToolAuthorization.ValidateTool(tool, typeof(SaveRecordChangesTool));
        refuse.Should().Throw<InvalidOperationException>();
    }

    // ---- no value or file name in logs or model text (NFR-05) -------------------------------------------------------------------

    [Fact]
    public async Task Save_SentinelTitleAndFileName_AppearInNoLogLineAndNotInTheModelText()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync(
            [Change("Title", RecordUpdateHost.ValueSentinel)], [RecordCreateHost.Pdf(RecordUpdateHost.FileNameSentinel)]);
        rig.FailSaveOf.Add(1);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true));
        var replay = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-2", saveFile: true));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.User.Patches.Should().ContainSingle().Which.Body.Should().Contain(RecordUpdateHost.ValueSentinel, "the value is written (non-vacuous)");
        foreach (var modelVisible in new[] { result, replay })
        {
            Text(modelVisible).Should().NotContain("SENTINEL");
            Structured(modelVisible).GetProperty("warnings").GetRawText().Should().NotContain("SENTINEL", "a warning names the file's position");
        }

        rig.Host.Logs.Entries.Should().Contain(e => e.Message.Contains(SaveRecordChangesTool.ToolName), "the tool's lines are captured (non-vacuous)");
        foreach (var entry in rig.Host.Logs.Entries)
        {
            entry.Message.Should().NotContain("SENTINEL");
            foreach (var property in entry.Properties)
            {
                (property.Value?.ToString() ?? string.Empty).Should().NotContain("SENTINEL", property.Key);
            }
        }
    }
}
