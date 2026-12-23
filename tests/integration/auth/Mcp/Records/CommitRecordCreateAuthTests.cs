// AUTH — spaarke_commit_record_create runs only as the caller, on the caller's own draft, and decides every check again (spaarkeai-mcp-bff-api-r3
// task 026; spec FR-06 d, e, FR-15 b, d, NFR-05; ADR-009, ADR-015, ADR-028 A10). KEEP path: auth.
//
// WHAT RUNS: CommitRig (tests/integration/data-mutation/Mcp/Records/CommitRecordCreateToolTests.cs) over RecordCreateHost: the REAL
// RecordCreationService (the child-records route's create), the REAL RecordDraftStore, the caller's scripted Dataverse; the app-only writer
// is a strict mock, so any create is seen.
//
// Seeding proof (recorded in notes/task-026-notes.md): dropping the caller's oid from RecordDraftStore.MetaCacheId makes
// Commit_AnotherCallersDraft_IsDraftNotFound_AndWritesNothing fail (the other caller's commit finds the draft and creates); restored, it passes.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Records;

[Trait("category", "authorization")]
public sealed class CommitRecordCreateAuthTests
{
    private const int StatusCodesConflict = 409;

    private const string OtherTenant = "0b7c3a52-9d4e-4f1a-8c6b-2e5d7f9a1c3e";

    private static readonly Guid OtherCaller = Guid.Parse("5d2e8c1a-7b3f-4e9d-a6c4-1f8b2d7e3a90");

    private static Dictionary<string, object?> Matter(string name = "Acme v. Widget") => new() { ["sprk_mattername"] = name };

    // ---- the draft is the caller's own (FR-06 d) --------------------------------------------------------------------------------

    [Fact]
    public async Task Commit_AnotherCallersDraft_IsDraftNotFound_AndWritesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("letter.pdf"));

        var result = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1", rig.Host.DirectContext(oid: OtherCaller)));
        var discard = JsonOf(await rig.DiscardAsync(draftId, rig.Host.DirectContext(oid: OtherCaller)));

        Code(result).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Code(discard).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.CreateAttempts.Should().Be(0);
        rig.SaveRequests.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the owner's draft is untouched");
    }

    [Fact]
    public async Task Commit_AnotherTenantsCallerWithTheSameOid_IsDraftNotFound_AndWritesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");

        var result = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1", rig.Host.DirectContext(tid: OtherTenant)));

        Code(result).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.CreateAttempts.Should().Be(0);
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    [Fact]
    public async Task Commit_AnExpiredDraft_IsDraftNotFound_AndWritesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        rig.Host.World.Time.Advance(RecordDraftStore.DraftLifetime + TimeSpan.FromSeconds(1));

        var result = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));
        var discard = JsonOf(await rig.DiscardAsync(draftId));

        Code(result).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Code(discard).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.CreateAttempts.Should().Be(0);
    }

    // ---- every check is decided again, as the route decides it (FR-06 e, FR-15 d) ----------------------------------------------

    [Fact]
    public async Task Commit_CallerLostCreatePrivilegeSinceStaging_IsTheRoutesReasonCode_NothingIsCreated_AndTheDraftRemains()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        rig.Host.World.Dataverse.Held.Remove("prvCreatesprk_matter");

        var result = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(await RouteCodeAsync(rig, Matter())).And.Be(ChildRecordEndpoints.DeniedCode);
        Text(result).Should().Contain("nothing was created").And.Contain("The draft is kept");
        rig.CreateAttempts.Should().Be(0);
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the user can correct and retry");
    }

    [Fact]
    public async Task Commit_CallerMayNotAppendToABoundRecord_IsTheRoutesReasonCode_NothingIsCreated_AndTheDraftRemains()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        var contact = Guid.Parse("7c1d0000-0000-4000-8000-0000000000c7");
        rig.Host.World.Dataverse.NoAppendToIn.Add(("contacts", contact));
        var payload = new Dictionary<string, object?>
        {
            ["sprk_mattername"] = "Acme v. Widget",
            ["sprk_AssignedToInternal@odata.bind"] = $"/contacts({contact:D})",
        };

        var result = JsonOf(await rig.CommitAsync(draftId, payload, "press-1"));
        var routeCode = await RouteCodeAsync(rig, payload);

        IsError(result).Should().BeTrue(result.GetRawText());
        routeCode.Should().NotBeNull("the route refuses this payload");
        Code(result).Should().Be(routeCode);
        rig.CreateAttempts.Should().Be(0);
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    [Theory]
    [InlineData("sprk_matternumber", "MAT-999999")] // writer-only: the platform's autonumber (RecordTableRules MappingProtectedColumns)
    [InlineData("sprk_containerid", "b!container")] // server-owned on a root (RecordTableRules RootServerOwnedColumns)
    public async Task Commit_PayloadNamingAServerColumn_IsRefusedWithTheRoutesCode_AndNothingIsCreated(string column, string value)
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        var payload = new Dictionary<string, object?> { ["sprk_mattername"] = "Acme v. Widget", [column] = value };

        var result = JsonOf(await rig.CommitAsync(draftId, payload, "press-1"));
        var routeCode = await RouteCodeAsync(rig, payload);

        IsError(result).Should().BeTrue(result.GetRawText());
        routeCode.Should().NotBeNull($"the route refuses {column} in a caller's payload");
        Code(result).Should().Be(routeCode);
        rig.CreateAttempts.Should().Be(0);
    }

    [Theory]
    [InlineData("Conflict", "record_number_unavailable", "conflict in Spaarke")]
    [InlineData("OwnerUnresolved", "record_creation.owner_unresolved", "who would own it")]
    public void CommitRefusal_A409_IsWordedForItsKind_WithTheRoutesCode(string kind, string code, string words)
    {
        var refusal = new RecordCreationRefusal(Enum.Parse<RecordCreationRefusalKind>(kind), code, "detail");

        var set = RecordFieldSets.Get("matter")!;
        var error = RecordToolSupport.CreateRefusalError(refusal, set, "trace-026", atCommit: true);
        var atStaging = RecordToolSupport.CreateRefusalError(refusal, set, "trace-026");

        error.Status.Should().Be(StatusCodesConflict);
        (error.ReasonCode, error.Status).Should().Be((atStaging.ReasonCode, atStaging.Status), "only the words differ from the route's mapping");
        error.Message.Should().Contain(words).And.Contain("nothing was created");
    }

    // ---- no caller --------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("unauthenticated")]
    [InlineData("no tid")]
    [InlineData("no context")]
    public async Task CommitAndDiscard_NoCaller_AreUserContextRequired_AndNothingIsReadOrWritten(string shape)
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        var http = shape switch
        {
            "unauthenticated" => rig.Host.DirectContext(authenticated: false),
            "no tid" => rig.Host.DirectContext(tid: null),
            _ => null,
        };
        var store = rig.Drafts;

        var commit = JsonOf(await CommitRecordCreateTool.RunAsync(
            Args(new { draftId, payload = Matter(), idempotencyKey = "press-1" }), http, rig.Host.World.Cache, rig.Host.World.Recording, store,
            (_, _, _) => throw new InvalidOperationException("no save without a caller"), rig.Host.World.Dataverse, CommitRig.EnvironmentUrl,
            NullLogger.Instance, CancellationToken.None));
        var discard = JsonOf(await CommitRecordCreateTool.RunAsync(
            Args(new { draftId, action = "discard" }), http, rig.Host.World.Cache, rig.Host.World.Recording, store,
            (_, _, _) => throw new InvalidOperationException("no save without a caller"), rig.Host.World.Dataverse, CommitRig.EnvironmentUrl,
            NullLogger.Instance, CancellationToken.None));

        foreach (var result in new[] { commit, discard })
        {
            Code(result).Should().Be(DataverseUserClientErrorCodes.UserContextRequired, shape);
        }

        rig.CreateAttempts.Should().Be(0);
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    // ---- app-only; no value or file name in logs or model text (ADR-015, NFR-05) ----------------------------------------------

    [Fact]
    public void Tool_IsAppOnly_AndANonDestructiveIdempotentWrite()
    {
        var tool = new CommitRecordCreateTool().Create(new ServiceCollection().BuildServiceProvider()).ProtocolTool;

        tool.Meta!["ui"]!["visibility"]!.AsArray().Select(v => v!.GetValue<string>()).Should().Equal("app");
        tool.Annotations!.ReadOnlyHint.Should().BeFalse();
        tool.Annotations.DestructiveHint.Should().BeFalse();
        tool.Annotations.IdempotentHint.Should().BeTrue();
        CommitRecordCreateTool.Description.Length.Should().BeLessThanOrEqualTo(1_024);
        McpToolAuthorization.AppOnlyTools.Should().Contain(CommitRecordCreateTool.ToolName);
    }

    [Fact]
    public async Task Commit_SentinelFieldValueAndFileName_AppearInNoLogLineAndNotInTheModelText()
    {
        await using var rig = await CommitRig.StartAsync();
        rig.FailSaveOf.Add(2);
        var draftId = await rig.StageAsync(
            "matter", RecordCreateHost.Pdf(RecordCreateHost.FileNameSentinel), RecordCreateHost.Pdf("second-" + RecordCreateHost.FileNameSentinel));

        var result = JsonOf(await rig.CommitAsync(draftId, Matter(RecordCreateHost.HintSentinel), "press-1"));

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("title").GetString().Should().Be(RecordCreateHost.HintSentinel, "the widget shows the title (non-vacuous)");
        Text(result).Should().NotContain(RecordCreateHost.HintSentinel).And.NotContain("SENTINEL");
        Structured(result).GetProperty("warnings").GetRawText().Should().NotContain("SENTINEL", "a warning names the file's position, not its name");
        rig.Host.Logs.Entries.Should().Contain(e => e.Message.Contains(CommitRecordCreateTool.ToolName), "the tool's lines are captured (non-vacuous)");
        foreach (var entry in rig.Host.Logs.Entries)
        {
            entry.Message.Should().NotContain("SENTINEL");
            foreach (var property in entry.Properties)
            {
                (property.Value?.ToString() ?? string.Empty).Should().NotContain("SENTINEL", property.Key);
            }
        }

        foreach (var save in rig.Saves)
        {
            save.Log.Lines.Should().NotContain(l => l.Contains("SENTINEL", StringComparison.Ordinal));
        }
    }

    /// <summary>The child-records route's reasonCode for the same payload and caller (null when it creates).</summary>
    private static async Task<string?> RouteCodeAsync(CommitRig rig, Dictionary<string, object?> payload)
    {
        var before = rig.CreateAttempts;
        var result = await ChildRecordEndpoints.CreateAsync(
            "sprk_matter", JsonSerializer.SerializeToElement(payload), rig.Host.World.Dataverse, rig.Host.World.Recording,
            rig.Host.DirectContext(), NullLogger<Program>.Instance, CancellationToken.None);
        if (result is not Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult { ProblemDetails: { } problem })
        {
            return null;
        }

        rig.CreateAttempts.Should().Be(before, "the route refused before its write");
        return problem.Extensions.TryGetValue("reasonCode", out var reason) && reason is string r ? r
            : problem.Extensions.TryGetValue("errorCode", out var error) && error is string e ? e : null;
    }
}
