using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Xunit;
using static Sprk.Bff.Api.Tests.AccessControl.AssignedAccessTestDoubles;

namespace Sprk.Bff.Api.Tests.Services.Records;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 041 (spec FR-12, FR-13): <see cref="RecordUpdateService"/>, the one owner of the rules of a caller's
/// update, extracted from the chat update tool. The chat tool's own behaviour is pinned byte for byte by the task 040 frozen-bytes
/// tests (<c>tests/integration/regression/RecordUpdate</c>) and <c>DataverseUpdateRecordHandlerTests</c>; these tests cover what is
/// new or what a second caller relies on: the concurrency mode (the versioned PATCH, 412 → <c>record.changed</c> with nothing else
/// written, the refusal of an update only an unconditional write could apply), the refusals equal to the chat tool's, and the
/// caller's own error when its client refuses (no app-only fallback).
/// </summary>
/// <remarks>
/// The Dataverse boundary is <see cref="IDataverseUserClient"/> (a recording fake), except in the two wire tests, which run the REAL
/// <see cref="DataverseUserClient"/> over a recording <see cref="HttpMessageHandler"/> subclass (<see cref="RealCallerClientRig"/>,
/// no mocked handler, ADR-038) to pin the <c>If-Match</c> header each mode sends — the gap task 040 recorded.
/// </remarks>
public sealed class RecordUpdateServiceTests : TypedToolHandlerTestFixture
{
    private const string Matter = "11111111-1111-4111-8111-111111111111";
    private const string MatterMetadataPath = "EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName,PrimaryIdAttribute";
    private const string MatterPatch =
        "sprk_matters(11111111-1111-4111-8111-111111111111) {\"sprk_mattername\":\"Renamed Matter\"}";

    private readonly RecordingUserClient _user = new();
    private readonly StampWorld _world = new();

    private readonly Harness _access = new();

    private RecordUpdateService Service(
        IDataverseUserClient? user = null, IServiceScopeFactory? scopes = null, IHttpContextAccessor? requests = null) =>
        new(user ?? _user, _world.AfterWriteRestamp, NullLogger<RecordUpdateService>.Instance,
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure(),
            scopes,
            appOnlyEntities: Sprk.Bff.Api.Tests.DataMutation.Communication.PrivateMessageGuardFixtures.NoPrivateMessage(),
            requests: requests);

    /// <summary>The scopes the "Assigned *" after-write step opens, over the PRODUCTION materializer and its test doubles.</summary>
    private IServiceScopeFactory AccessScopes()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => _access.Materializer);
        services.AddSingleton(Sprk.Bff.Api.Tests.TestInfrastructure.EntitySetNameFixtures.Service());
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }

    /// <summary>An update of a matter's "Assigned attorney": an after-write effect (the materializer's grant) a successful write has.</summary>
    private (RecordUpdateRequest Request, Guid Contact) AssignAttorney()
    {
        var contact = _access.Contact();
        _access.Store.Assign(ExternalGrantRootType.Matter, Guid.Parse(Matter), "sprk_assignedattorney1", contact);
        return (Request("sprk_matter", Matter, $$"""{"sprk_assignedattorney1":"{{contact:D}}"}"""), contact);
    }

    private static RecordUpdateRequest Request(string table, string recordId, string itemJson) =>
        new(table, Guid.Parse(recordId), Json(itemJson), CallerUserId: null, CorrelationId: Guid.Parse("99999999-9999-4999-8999-999999999999"));

    private static RecordUpdateRequest RenameMatter() => Request("sprk_matter", Matter, """{"sprk_mattername":"Renamed Matter"}""");

    private void ScriptMetadata(string path, string entitySet, string primaryId) =>
        _user.OnGet(path, DataverseUserResponse.Ok(200, Json($$"""{"EntitySetName":"{{entitySet}}","PrimaryIdAttribute":"{{primaryId}}"}""")));

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    // ── #4817: an update of a standing-grant table forgets the request's access reads ─────────────

    [Theory]
    [InlineData("sprk_organization", false, false, true)]
    [InlineData("sprk_organization", true, false, true)]
    [InlineData("sprk_organization", false, true, true)]
    [InlineData("sprk_organization", true, true, true)]
    [InlineData("contact", false, false, true)]
    [InlineData("sprk_matter", false, false, false)]
    public async Task ApplyAsync_OnAContactOrAnOrganization_MakesTheRequestForgetItsAccessReads_AlsoWhenTheWriteThrows(
        string table, bool versioned, bool writeThrows, bool forgets)
    {
        ScriptMetadata($"EntityDefinitions(LogicalName='{table}')", $"{table}s", $"{table}id");
        _user.PatchFault = writeThrows ? new HttpRequestException("the write timed out") : null;
        var request = new DefaultHttpContext();
        var memo = RequestAccessMemo.For(request)!;
        await memo.GetOrReadAsync(
            RequestAccessMemo.StandingGrantKey(table, Guid.Parse(Matter)), _ => Task.FromResult(StandingGrantState.NotHeld),
            standing => standing.IsProven, CancellationToken.None);
        memo.Count.Should().Be(1);

        var apply = () => Service(requests: new HttpContextAccessorOf(request)).ApplyAsync(
            Request(table, Matter, """{"sprk_name":"Renamed"}"""),
            versioned ? RecordUpdateConcurrency.CopilotVersioned(42) : RecordUpdateConcurrency.ChatUnconditional, CancellationToken.None);
        if (writeThrows)
        {
            await apply.Should().ThrowAsync<HttpRequestException>();
        }
        else
        {
            (await apply()).Kind.Should().Be(RecordUpdateOutcomeKind.Written);
        }

        memo.Count.Should().Be(forgets ? 0 : 1);
    }

    private sealed class HttpContextAccessorOf(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }

    // ── concurrency: versioned (Copilot) and unconditional (chat) ─────────────

    [Fact]
    public async Task ApplyAsync_CopilotVersioned_PatchesWithTheExpectedVersion_AndNeverTheUnconditionalOverload()
    {
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");

        var outcome = await Service().ApplyAsync(RenameMatter(), RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None);

        outcome.Kind.Should().Be(RecordUpdateOutcomeKind.Written);
        outcome.Item!.Columns.Should().Equal("sprk_mattername");
        _user.Calls.Should().Equal($"GET {MatterMetadataPath}", $"PATCH(version=42) {MatterPatch}");
    }

    /// <summary>spaarke-ip-module-r1 DEF-58 (#4661): an edit of an inventor link or ownership row marks it local in the same versioned
    /// PATCH when the edited column follows the family, and in no other case; the outcome names the caller's own columns.</summary>
    [Theory]
    [InlineData("sprk_ipinventorlink", "sprk_asfiledname", true)]
    [InlineData("sprk_ipownership", "sprk_recordedatofficedate", true)]
    [InlineData("sprk_ipinventorlink", "sprk_name", false)]
    [InlineData("sprk_ipownership", "sprk_name", false)]
    public async Task ApplyAsync_CopilotVersioned_AnEditOfAPartyRow_ClearsTheInheritedFlag_InTheVersionedPatch(string table, string column, bool marked)
    {
        var metadataPath = $"EntityDefinitions(LogicalName='{table}')?$select=EntitySetName,PrimaryIdAttribute";
        ScriptMetadata(metadataPath, $"{table}s", $"{table}id");

        var outcome = await Service().ApplyAsync(
            Request(table, Matter, $$"""{"{{column}}":"2026-01-15"}"""), RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None);

        outcome.Kind.Should().Be(RecordUpdateOutcomeKind.Written, outcome.Message);
        outcome.Item!.Columns.Should().Equal(column);
        var mark = marked ? ",\"sprk_inheritedfromfamily\":false" : string.Empty;
        _user.Calls.Should().Equal(
            $"GET {metadataPath}", $"PATCH(version=42) {table}s({Matter}) {{\"{column}\":\"2026-01-15\"{mark}}}");
    }

    [Fact]
    public async Task ApplyAsync_CopilotVersioned_A412_IsRecordChanged_AndNoAfterWriteStepRuns()
    {
        ScriptMetadata("EntityDefinitions(LogicalName='sprk_matter')", "sprk_matters", "sprk_matterid");
        _user.PatchResponse = DataverseUserResponse.Fail(
            412, DataverseUserClientErrorCodes.BadRequest, "The version of the existing record doesn't match the RowVersion property provided.");
        var (request, contact) = AssignAttorney();

        var outcome = await Service(scopes: AccessScopes()).ApplyAsync(request, RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None);

        outcome.Kind.Should().Be(RecordUpdateOutcomeKind.Refused);
        outcome.ReasonCode.Should().Be("record.changed");
        outcome.Message.Should().Be(
            "The update was NOT written: the record changed after it was read. Read it again and ask again (record.changed).");
        outcome.Item.Should().BeNull();
        outcome.Wrote.Should().BeFalse("task 043: the Copilot save keeps the proposal only for a refusal that wrote nothing");
        _user.Calls.Where(c => c.StartsWith("PATCH", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Should().StartWith("PATCH(version=42) ", "the one conditional PATCH is the only write: no retry, no unconditional PATCH");
        _access.Grants.ActiveRowsOf(Guid.Parse(Matter), contact).Should().BeEmpty("the materializer does not run after a 412");
        _access.TotalWrites.Should().Be(0);
        _world.Patches.Should().BeEmpty("no app-only after-write step (re-stamp, securing) runs after a 412");
    }

    [Fact]
    public async Task ApplyAsync_CopilotVersioned_ASuccessfulWriteOfAnAssignedColumn_RunsTheMaterializer()
    {
        // The twin of the 412 test above: the same update, the same assignment, a 204. The after-write effect it asserts absent
        // on a 412 is present here, so the 412 test's "nothing ran" is a real observation, not a vacuous one.
        ScriptMetadata("EntityDefinitions(LogicalName='sprk_matter')", "sprk_matters", "sprk_matterid");
        var (request, contact) = AssignAttorney();

        var outcome = await Service(scopes: AccessScopes()).ApplyAsync(request, RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None);

        outcome.Kind.Should().Be(RecordUpdateOutcomeKind.Written);
        _access.Grants.ActiveRowsOf(Guid.Parse(Matter), contact).Should().ContainSingle("the materializer ran after the PATCH committed");
    }

    [Fact]
    public async Task ApplyAsync_TheTokenCancelledAfterThePatchCommitted_StillReturnsTheWrittenOutcome_AndTheMaterializerRan()
    {
        // Fix round 1, F1: the write has landed, so a cancellation that arrives after it must not turn the call into a throw (the
        // materializer rethrows OperationCanceledException for a token it is given), lose the outcome, or skip the access grant.
        ScriptMetadata("EntityDefinitions(LogicalName='sprk_matter')", "sprk_matters", "sprk_matterid");
        using var cts = new CancellationTokenSource();
        _user.AfterPatch = cts.Cancel;
        var (request, contact) = AssignAttorney();

        var outcome = await Service(scopes: AccessScopes()).ApplyAsync(request, RecordUpdateConcurrency.ChatUnconditional, cts.Token);

        cts.IsCancellationRequested.Should().BeTrue("the token was cancelled by the PATCH, before the after-write steps");
        outcome.Kind.Should().Be(RecordUpdateOutcomeKind.Written);
        _access.Grants.ActiveRowsOf(Guid.Parse(Matter), contact).Should().ContainSingle("the new assignee gets access although the request was cancelled");
    }

    /// <summary>The ways a PATCH's outcome is unknown, on both paths: no answer (0), a gateway fault (504), a throw (null).</summary>
    public static TheoryData<bool, int?> UnknownOutcomes => new()
    {
        { true, 0 }, { true, 504 }, { true, null },
        { false, 0 }, { false, 504 }, { false, null },
    };

    /// <summary>Runs one update whose PATCH answer is lost; checks the caller's answer and that one PATCH was sent.</summary>
    private async Task ApplyWithALostAnswerAsync(RecordUpdateRequest request, bool copilot, int? status)
    {
        _user.Calls.Clear();
        _user.PatchFault = status is null ? new HttpRequestException("connection reset after the request was sent") : null;
        _user.PatchResponse = DataverseUserResponse.Fail(status ?? 0, DataverseUserClientErrorCodes.ServiceError, "no usable answer");
        var concurrency = copilot ? RecordUpdateConcurrency.CopilotVersioned(42) : RecordUpdateConcurrency.ChatUnconditional;
        using var cts = new CancellationTokenSource();
        _user.AfterPatch = cts.Cancel; // the caller's token is spent by then: the steps must not depend on it

        var act = () => Service(scopes: AccessScopes()).ApplyAsync(request, concurrency, cts.Token);

        if (status is null)
        {
            await act.Should().ThrowAsync<HttpRequestException>("the PATCH's own fault reaches the caller");
        }
        else
        {
            var outcome = await act();
            outcome.Kind.Should().Be(RecordUpdateOutcomeKind.Refused);
            outcome.Message.Should().Be("no usable answer");
            outcome.OutcomeUnknown.Should().Be(copilot);
            outcome.Wrote.Should().BeFalse();
        }

        _user.Calls.Where(c => c.StartsWith("PATCH", StringComparison.Ordinal)).Should().ContainSingle("the PATCH is never sent again");
    }

    [Theory]
    [MemberData(nameof(UnknownOutcomes))]
    public async Task ApplyAsync_TheOutcomeIsUnknown_AndTheRowChanged_TheNewAssigneeGetsAccess(bool copilot, int? status)
    {
        ScriptMetadata("EntityDefinitions(LogicalName='sprk_matter')", "sprk_matters", "sprk_matterid");
        var (request, contact) = AssignAttorney(); // the row holds the new assignee: the PATCH landed

        await ApplyWithALostAnswerAsync(request, copilot, status);

        _access.Grants.ActiveRowsOf(Guid.Parse(Matter), contact).Should().ContainSingle("the access step works from the row as it is now");
    }

    [Theory]
    [MemberData(nameof(UnknownOutcomes))]
    public async Task ApplyAsync_TheOutcomeIsUnknown_AndTheRowDidNotChange_NoAccessChanges(bool copilot, int? status)
    {
        ScriptMetadata("EntityDefinitions(LogicalName='sprk_matter')", "sprk_matters", "sprk_matterid");
        var (first, current) = AssignAttorney();
        (await Service(scopes: AccessScopes()).ApplyAsync(first, RecordUpdateConcurrency.ChatUnconditional, CancellationToken.None))
            .Kind.Should().Be(RecordUpdateOutcomeKind.Written);
        var writesBefore = _access.TotalWrites;
        var asked = _access.Contact(); // named in the update, but the row still holds the current assignee: the PATCH did not land

        await ApplyWithALostAnswerAsync(
            Request("sprk_matter", Matter, $$"""{"sprk_assignedattorney1":"{{asked:D}}"}"""), copilot, status);

        _access.Grants.ActiveRowsOf(Guid.Parse(Matter), current).Should().ContainSingle("the current assignee keeps access");
        _access.Grants.ActiveRowsOf(Guid.Parse(Matter), asked).Should().BeEmpty();
        _access.TotalWrites.Should().Be(writesBefore);
        _world.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_CopilotVersioned_AnotherFailure_IsTheCallersOwnError_NotRecordChanged()
    {
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");
        _user.PatchResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "No write privilege.");

        var outcome = await Service().ApplyAsync(RenameMatter(), RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None);

        outcome.ReasonCode.Should().Be(DataverseUserClientErrorCodes.AccessDenied);
        outcome.Message.Should().Be("No write privilege.");
    }

    [Fact]
    public async Task ApplyAsync_ChatUnconditional_PatchesWithThe3ArgumentOverload()
    {
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");

        var outcome = await Service().ApplyAsync(RenameMatter(), RecordUpdateConcurrency.ChatUnconditional, CancellationToken.None);

        outcome.Kind.Should().Be(RecordUpdateOutcomeKind.Written);
        _user.Calls.Should().Equal($"GET {MatterMetadataPath}", $"PATCH {MatterPatch}");
    }

    [Theory]
    [InlineData("sprk_event", "sprk_events", "sprk_eventid", """{"sprk_eventname":"x"}""")] // a child row: the re-file core writes it
    [InlineData("sprk_invoice", "sprk_invoices", "sprk_invoiceid", """{"sprk_name":"x"}""")] // invoice family: its own locked write
    [InlineData("sprk_invoicesubmission", "sprk_invoicesubmissions", "sprk_invoicesubmissionid", """{"sprk_name":"x"}""")] // locked columns only: refused by LockedColumnsOf alone
    public async Task ApplyAsync_CopilotVersioned_AnUpdateOnlyAnUnconditionalWriteCouldApply_IsRefused_BeforeAnyWrite(
        string table, string entitySet, string primaryId, string itemJson)
    {
        var metadataPath = $"EntityDefinitions(LogicalName='{table}')?$select=EntitySetName,PrimaryIdAttribute";
        ScriptMetadata(metadataPath, entitySet, primaryId);

        var outcome = await Service().ApplyAsync(
            Request(table, Matter, itemJson), RecordUpdateConcurrency.CopilotVersioned(7), CancellationToken.None);

        outcome.ReasonCode.Should().Be("record.versioned_update_unsupported");
        outcome.Message.Should().Be(
            $"The update was NOT written: a '{table}' record cannot be updated here (record.versioned_update_unsupported).");
        _user.Calls.Should().Equal(new[] { $"GET {metadataPath}" }, "nothing is written, by either PATCH overload");
    }

    [Fact]
    public async Task ApplyAsync_WithoutAConcurrency_Throws_AndCallsNothing()
    {
        var act = () => Service().ApplyAsync(RenameMatter(), null!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("concurrency");
        _user.Calls.Should().BeEmpty("no mode defaults to the unconditional write");
    }

    // ── the real caller client: the If-Match header each mode puts on the wire ─

    [Fact]
    public async Task ApplyAsync_OnTheRealCallerClient_ChatSendsIfMatchStar_AndCopilotSendsTheWeakVersionTag()
    {
        var wire = new RecordingWire(patchStatus: HttpStatusCode.NoContent);
        new HttpContextAccessor().HttpContext = RealCallerClientRig.Request();
        var rig = RealCallerClientRig.Create();

        (await Service(rig.NewClient(wire)).ApplyAsync(RenameMatter(), RecordUpdateConcurrency.ChatUnconditional, CancellationToken.None))
            .Kind.Should().Be(RecordUpdateOutcomeKind.Written);
        (await Service(rig.NewClient(wire)).ApplyAsync(RenameMatter(), RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None))
            .Kind.Should().Be(RecordUpdateOutcomeKind.Written);

        wire.Patches.Should().Equal(
            ("/api/data/v9.2/sprk_matters(11111111-1111-4111-8111-111111111111)", "*", "{\"sprk_mattername\":\"Renamed Matter\"}"),
            ("/api/data/v9.2/sprk_matters(11111111-1111-4111-8111-111111111111)", "W/\"42\"", "{\"sprk_mattername\":\"Renamed Matter\"}"));
    }

    [Fact]
    public async Task ApplyAsync_OnTheRealCallerClient_ADataverse412_IsRecordChanged()
    {
        var wire = new RecordingWire(patchStatus: HttpStatusCode.PreconditionFailed);
        new HttpContextAccessor().HttpContext = RealCallerClientRig.Request();
        var rig = RealCallerClientRig.Create();

        var outcome = await Service(rig.NewClient(wire))
            .ApplyAsync(RenameMatter(), RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None);

        outcome.ReasonCode.Should().Be("record.changed");
        wire.Patches.Should().ContainSingle().Which.IfMatch.Should().Be("W/\"42\"");
    }

    // ── refusals: the same reason code and words as the chat tool's ───────────

    /// <summary>A server-owned (fixed after create), a writer-only table and a writer-only column payload.</summary>
    public static TheoryData<string, string, string> RefusedPayloads => new()
    {
        { "sprk_signal", """{"sprk_corerecordid":"x"}""", "record_update.fixed_after_create" },
        { "sprk_ipinventorlink", """{"sprk_asfiledname":"x","sprk_inheritedfromfamily":false}""", "record_update.fixed_after_create" },
        { "sprk_communication", """{"sprk_sentby":"x"}""", "sdap.access.communication_bff_column_server_only" },
        { "sprk_signal", """{"sprk_name":"x"}""", "record_update.changed_only_by_its_writer" },
        { "sprk_invoice", """{"sprk_billingexport":"x"}""", "record_update.changed_only_by_its_writer.column" },
    };

    [Theory]
    [MemberData(nameof(RefusedPayloads))]
    public async Task CheckColumnsAndApplyAsync_ARefusedPayload_AreRefusedWithTheChatToolsCodeAndWords_BeforeAnyCall(
        string table, string itemJson, string code)
    {
        var handler = new DataverseUpdateRecordHandler(
            _user, _world.AfterWriteRestamp, CreateLogger<DataverseUpdateRecordHandler>(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure());
        var chat = await handler.ExecuteChatAsync(
            BuildChatInvocationContext(toolArgumentsJson: $$"""{"tablename":"{{table}}","recordId":"{{Matter}}","item":{{itemJson}}}"""),
            BuildAnalysisTool(handlerClass: nameof(DataverseUpdateRecordHandler)), CancellationToken.None);

        var columns = RecordUpdateService.CheckColumns(table, Json(itemJson));
        var versioned = await Service().ApplyAsync(
            Request(table, Matter, itemJson), RecordUpdateConcurrency.CopilotVersioned(1), CancellationToken.None);

        chat.ErrorCode.Should().Be(code);
        columns.Should().Be(new RecordUpdateRefusal(code, chat.ErrorMessage!));
        versioned.Should().Be(RecordUpdateOutcome.Refused(chat.ErrorMessage!, code));
        _user.Calls.Should().BeEmpty("refused on the item's shape alone: nothing read, nothing written");
    }

    // ── caller only (ADR-028) ─────────────────────────────────────────────────

    [Fact]
    public async Task ApplyAsync_TheCallersClientRefuses_IsTheCallersOwnError_AndNothingIsWritten()
    {
        _user.OnGet(MatterMetadataPath, DataverseUserResponse.Fail(
            401, DataverseUserClientErrorCodes.UserContextRequired, "No user context."));

        var outcome = await Service().ApplyAsync(RenameMatter(), RecordUpdateConcurrency.CopilotVersioned(42), CancellationToken.None);

        outcome.Should().Be(RecordUpdateOutcome.Refused("No user context.", DataverseUserClientErrorCodes.UserContextRequired));
        _user.Calls.Should().Equal($"GET {MatterMetadataPath}");
        _world.Patches.Should().BeEmpty();
    }

    // ── fakes ─────────────────────────────────────────────────────────────────

    /// <summary>The caller's client at the module boundary: records each call; GETs answered by path prefix.</summary>
    private sealed class RecordingUserClient : IDataverseUserClient
    {
        private readonly List<(string Prefix, DataverseUserResponse Response)> _gets = new();

        public List<string> Calls { get; } = new();

        public DataverseUserResponse PatchResponse { get; set; } = DataverseUserResponse.Ok(204, body: null);

        /// <summary>When set, a PATCH is recorded and then throws it (sent, no answer).</summary>
        public Exception? PatchFault { get; set; }

        /// <summary>Runs after a PATCH is recorded (the write has "committed"): a test cancels its token here.</summary>
        public Action? AfterPatch { get; set; }

        public void OnGet(string pathPrefix, DataverseUserResponse response) => _gets.Add((pathPrefix, response));

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Calls.Add($"GET {relativePath}");
            foreach (var (prefix, response) in _gets)
            {
                if (relativePath.StartsWith(prefix, StringComparison.Ordinal))
                    return Task.FromResult(response);
            }

            throw new InvalidOperationException($"Unscripted GET {relativePath}");
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An update never POSTs.");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An update never POSTs.");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken)
        {
            Calls.Add($"PATCH {relativePath} {jsonBody}");
            AfterPatch?.Invoke();
            return PatchFault is { } fault ? Task.FromException<DataverseUserResponse>(fault) : Task.FromResult(PatchResponse);
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
        {
            Calls.Add($"PATCH(version={expectedVersion}) {relativePath} {jsonBody}");
            AfterPatch?.Invoke();
            return PatchFault is { } fault ? Task.FromException<DataverseUserResponse>(fault) : Task.FromResult(PatchResponse);
        }

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An update never DELETEs.");
    }

    /// <summary>The wire under the real client: answers the table metadata read and records each PATCH with its If-Match.</summary>
    private sealed class RecordingWire(HttpStatusCode patchStatus) : HttpMessageHandler
    {
        public List<(string Path, string? IfMatch, string Body)> Patches { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.Contains("EntityDefinitions", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"EntitySetName":"sprk_matters","PrimaryIdAttribute":"sprk_matterid"}""", Encoding.UTF8, "application/json"),
                };
            }

            if (request.Method == HttpMethod.Patch)
            {
                Patches.Add((
                    request.RequestUri!.AbsolutePath,
                    request.Headers.TryGetValues("If-Match", out var values) ? string.Join(",", values) : null,
                    await request.Content!.ReadAsStringAsync(cancellationToken)));
                return patchStatus == HttpStatusCode.PreconditionFailed
                    ? new HttpResponseMessage(patchStatus)
                    {
                        Content = new StringContent("""{"error":{"code":"0x80060882","message":"The version of the existing record doesn't match."}}""",
                            Encoding.UTF8, "application/json"),
                    }
                    : new HttpResponseMessage(patchStatus);
            }

            throw new InvalidOperationException($"Unscripted {request.Method} {request.RequestUri}");
        }
    }
}
