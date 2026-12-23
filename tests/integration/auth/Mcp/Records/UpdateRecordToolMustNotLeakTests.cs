// AUTH — spaarke_update_record runs as the caller and leaks nothing (spaarkeai-mcp-bff-api-r3 task 042, spec FR-10, NFR-05; ADR-028 A10,
// ADR-015). KEEP path: security-auth. No caller is UserContextRequired with nothing read; a record the caller cannot read (another
// tenant's id included) is the one not-found; a proposal and its retry key are the caller's own (tid + oid); a store fault is a reason
// code, never an exception; no value, lookup name or file name reaches the model, a log line or the pre-fill job.
//
// WHAT RUNS: see RecordUpdateHost (production MCP module, resolver, caller read, lookup search, RecordUpdateService, draft store, pre-fill queue).

using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Auth.Mcp.Records;

public sealed class UpdateRecordToolMustNotLeakTests
{
    private static object Update(string record = "2026-0142", string title = "Acme v. Initech", string key = "key-1") => new
    {
        recordType = "matter",
        record,
        changes = new[] { new { field = "Title", value = title } },
        idempotencyKey = key,
    };

    // ---- ADR-028 A10: no caller ---------------------------------------------------------------------------------------

    public static TheoryData<string> NoCallers => new() { "unauthenticated", "no tid", "no http context" };

    [Theory]
    [MemberData(nameof(NoCallers))]
    public async Task UpdateRecord_WithNoCaller_IsUserContextRequired_AndReadsAndStagesNothing(string caller)
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var http = caller switch
        {
            "unauthenticated" => host.DirectContext(authenticated: false),
            "no tid" => host.DirectContext(tid: null),
            _ => null,
        };

        var result = JsonOf(http is null
            ? await UpdateRecordTool.RunAsync(
                Args(Update()), null, host.World.Cache, host.Drafts, null!, null!, host.World.User, host.World.Probe, host.World.Time,
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None)
            : await host.RunUpdateAsync(Update(), http));

        IsError(result).Should().BeTrue(caller);
        Code(result).Should().Be(DocumentToolSupport.UserContextRequired.ReasonCode, caller);
        host.World.User.Reads.Should().BeEmpty(caller);
        host.World.Probe.Asked.Should().BeEmpty(caller);
        host.World.DraftsStored.Should().Be(0, caller);
        host.World.Cache.Writes.Should().BeEmpty("not even a retry key is written without a caller");
    }

    // ---- the record is read as the caller -------------------------------------------------------------------------------

    [Fact]
    public async Task UpdateRecord_ByTheIdOfARecordTheCallerCannotRead_IsNotFound_AndTheRowIsNeverRead()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        // A row that exists (another tenant's, or one the caller has no right to) but is not granted to the caller.
        var foreign = Guid.Parse("a1b2c3d4-0000-4000-8000-0000000009f1");
        host.World.User.Records.Rows[(RecordUpdateHost.Matters, foreign)] = MatterRow(number: "2026-9999");

        var result = JsonOf(await host.RunUpdateAsync(Update(record: foreign.ToString("D"))));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordToolSupport.NotFoundReasonCode);
        host.World.User.Reads.Should().NotContain(r => r.Contains(foreign.ToString("D"), StringComparison.OrdinalIgnoreCase));
        host.World.DraftsStored.Should().Be(0);
        Text(result).Should().NotContain("2026-9999");
    }

    [Fact]
    public async Task UpdateRecord_ByTheIdOfAReadableRecord_ReadsItAsTheCaller()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = JsonOf(await host.RunUpdateAsync(Update(record: RecordUpdateHost.MatterId.ToString("D"))));

        IsError(result).Should().BeFalse(result.GetRawText());
        host.World.Probe.Asked.Should().Contain((RecordUpdateHost.Matters, RecordUpdateHost.MatterId), "the record routes' Read decision asked");
        host.World.User.Reads.Should().Contain(r => r.Contains(RecordUpdateHost.MatterId.ToString("D"), StringComparison.OrdinalIgnoreCase));
    }

    // ---- the proposal and its retry key are the caller's own ----------------------------------------------------------

    [Fact]
    public async Task GetRecordDraft_AnotherCallersUpdateProposal_IsNotFound()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var draftId = Structured(await host.UpdateAsync(Update())).GetProperty("draftId").GetString()!;

        foreach (var http in new[]
        {
            host.DirectContext(oid: Guid.Parse("6f0c1a52-0000-4000-8000-0000000000ff")),
            host.DirectContext(tid: "99999999-2222-4333-8444-555555555555"),
        })
        {
            var result = JsonOf(await GetRecordDraftTool.RunAsync(Args(new { draftId }), http, host.Drafts, CancellationToken.None));

            IsError(result).Should().BeTrue();
            Code(result).Should().Be(GetRecordDraftTool.NotFound.ReasonCode);
            result.GetRawText().Should().NotContain("Acme v. Initech");
        }
    }

    [Fact]
    public async Task GetRecordDraft_TheCallerLosesReadAfterStaging_IsNotFound_AndHoldsNoRecordValue()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var draftId = Structured(await host.UpdateAsync(Update())).GetProperty("draftId").GetString()!;
        IsError(await host.GetDraftAsync(draftId)).Should().BeFalse("the caller can read the record, so the proposal is shown");
        host.World.Probe.Rights.Remove((RecordUpdateHost.Matters, RecordUpdateHost.MatterId));
        host.World.User.Reads.Clear();

        var result = await host.GetDraftAsync(draftId);

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(GetRecordDraftTool.NotFound.ReasonCode);
        result.GetRawText().Should().NotContain("Acme").And.NotContain("2026-0142").And.NotContain("Globex");
        host.World.User.Reads.Should().BeEmpty("Read is decided before any lookup is resolved");
    }

    [Fact]
    public async Task GetRecordDraft_WithNoReadDecisionAvailable_IsUnavailable_AndHoldsNoRecordValue()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var draftId = Structured(await host.UpdateAsync(Update())).GetProperty("draftId").GetString()!;

        var result = JsonOf(await GetRecordDraftTool.RunAsync(
            Args(new { draftId }), host.DirectContext(), host.Drafts, CancellationToken.None, host.World.User));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(GetRecordDraftTool.Unavailable.ReasonCode);
        result.GetRawText().Should().NotContain("Acme");
    }

    [Fact]
    public async Task UpdateRecord_TheSameKeyFromAnotherCaller_IsNotAReplay_OfTheFirstCallersProposal()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var first = Structured(await host.UpdateAsync(Update())).GetProperty("draftId").GetString();
        var other = host.DirectContext(oid: Guid.Parse("6f0c1a52-0000-4000-8000-0000000000ff"));
        host.Grant(RecordUpdateHost.Matters, RecordUpdateHost.MatterId);

        var second = JsonOf(await host.RunUpdateAsync(Update(), other));

        IsError(second).Should().BeFalse(second.GetRawText());
        Structured(second).GetProperty("draftId").GetString().Should().NotBe(first);
        Text(second).Should().NotContain("already staged");
        host.World.DraftsStored.Should().Be(2);
    }

    // ---- faults are reason codes ------------------------------------------------------------------------------------

    // A cache that fails only on reads still stores the proposal: the retry key fails open (as spaarke_create_record) and the store's create
    // only writes. Each case here makes the store's write fail.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UpdateRecord_WhenTheCacheThrows_IsTheStoreUnavailableReason_WithNoUnhandledException(bool throwOnSet, bool throwOnGet)
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.Cache.ThrowOnSet = throwOnSet;
        host.World.Cache.ThrowOnGet = throwOnGet;

        var result = JsonOf(await host.RunUpdateAsync(Update()));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordDraftStore.UnavailableReasonCode);
        host.World.Submitted.Should().BeEmpty();
    }

    // ---- NFR-05 / FR-10 c: no value reaches the model, a log line or the job --------------------------------------------

    [Fact]
    public async Task UpdateRecord_SentinelValueLookupNameAndFileName_AppearInNoLogLine_NoModelVisibleResult_AndNoJob()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.User.Lookups.Tables["contacts"].Add(
            RecordUpdateHost.Contact(Guid.NewGuid(), RecordUpdateHost.ValueSentinel + " Contact", "sentinel@contoso.com"));

        var result = await host.UpdateAsync(new
        {
            recordType = "matter",
            record = "2026-0142",
            changes = new[]
            {
                new { field = "Title", value = RecordUpdateHost.ValueSentinel },
                new { field = "Description", value = RecordUpdateHost.ValueSentinel },
                new { field = "Assigned To", value = RecordUpdateHost.ValueSentinel },
            },
            files = new[] { RecordCreateHost.Pdf(RecordUpdateHost.FileNameSentinel) },
            idempotencyKey = "key-sentinel",
        });
        var refused = await host.UpdateAsync(new
        {
            recordType = "matter",
            record = "2026-0142",
            changes = new[] { new { field = "assigned attorney", value = RecordUpdateHost.ValueSentinel } },
            files = new[] { new { name = RecordUpdateHost.FileNameSentinel.Replace(".pdf", ".exe"), content = Convert.ToBase64String([1, 2, 3]) } },
            idempotencyKey = "key-sentinel-2",
        });
        var replay = await host.UpdateAsync(new
        {
            recordType = "matter",
            record = "2026-0142",
            changes = new[]
            {
                new { field = "Title", value = RecordUpdateHost.ValueSentinel },
                new { field = "Description", value = RecordUpdateHost.ValueSentinel },
                new { field = "Assigned To", value = RecordUpdateHost.ValueSentinel },
            },
            files = new[] { RecordCreateHost.Pdf(RecordUpdateHost.FileNameSentinel) },
            idempotencyKey = "key-sentinel",
        });
        var widget = await host.GetDraftAsync(Structured(result).GetProperty("draftId").GetString()!);

        IsError(result).Should().BeFalse(result.GetRawText());
        IsError(refused).Should().BeTrue();
        IsError(replay).Should().BeFalse(replay.GetRawText());
        foreach (var modelVisible in new[] { result, refused, replay })
        {
            modelVisible.GetRawText().Should().NotContain("SENTINEL", "the model sees field labels, never a value, a name or a file name (FR-10 c)");
        }

        // The card (app-only) is the one place the values come back.
        var changes = Structured(widget).GetProperty("proposal").GetProperty("changes");
        changes.EnumerateArray().Should().Contain(c => c.GetProperty("newValue").GetString() == RecordUpdateHost.ValueSentinel);
        Structured(widget).GetProperty("files")[0].GetProperty("name").GetString().Should().Be(RecordUpdateHost.FileNameSentinel);

        host.Logs.Entries.Should().Contain(e => e.Message.Contains(UpdateRecordTool.ToolName), "the tool's telemetry line is written (non-vacuous)");
        foreach (var entry in host.Logs.Entries)
        {
            entry.Message.Should().NotContain("SENTINEL", "NFR-05: a log line carries no value, name or file name");
            foreach (var value in entry.Properties.Values)
            {
                (value?.ToString() ?? string.Empty).Should().NotContain("SENTINEL");
            }
        }

        host.World.Submitted.Should().ContainSingle()
            .Which.Payload!.RootElement.GetRawText().Should().NotContain("SENTINEL", "the job carries ids, never bytes or names");
    }

    [Fact]
    public async Task UpdateRecord_ARecordWithNoNumberWhoseTitleIsChanging_IsNamedByItsKind_NeverByTheTitleBeingReplaced()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.User.Records.Rows[(RecordUpdateHost.Matters, RecordUpdateHost.MatterId)] = MatterRow(number: string.Empty);

        var result = JsonOf(await host.RunUpdateAsync(Update(record: RecordUpdateHost.MatterId.ToString("D"), title: RecordUpdateHost.ValueSentinel)));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().Contain("the matter").And.NotContain("Acme v. Globex", "the title is a value this call replaces").And.NotContain("SENTINEL");
    }

    [Fact]
    public async Task UpdateRecord_ARecordWithNoNumberWhoseTitleIsNotChanging_IsNamedByItsTitle()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.User.Records.Rows[(RecordUpdateHost.Matters, RecordUpdateHost.MatterId)] = MatterRow(number: string.Empty);

        var result = JsonOf(await host.RunUpdateAsync(new
        {
            recordType = "matter",
            record = RecordUpdateHost.MatterId.ToString("D"),
            changes = new[] { new { field = "Description", value = RecordUpdateHost.ValueSentinel } },
            idempotencyKey = "key-desc",
        }));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().Contain("matter Acme v. Globex").And.NotContain("SENTINEL");
    }

    // ---- field security: a field the caller cannot read is staged, not "unchanged" ---------------------------------------

    [Fact]
    public async Task UpdateRecord_ADescriptionTheCallerCannotRead_IsStagedWithNoCurrentValue_NotDroppedAsUnchanged()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        // The read returns the secured column as null, and the caller-read attribute catalog says it is secured: unreadable, not blank.
        host.World.User.Records.Rows[(RecordUpdateHost.Matters, RecordUpdateHost.MatterId)] = MatterRow(description: null);
        host.World.User.Records.Catalog["sprk_matter"] = [("sprk_matterdescription", true), ("sprk_mattername", false)];

        var result = await host.UpdateAsync(new
        {
            recordType = "matter",
            record = "2026-0142",
            changes = new[] { new { field = "Description", value = RecordUpdateHost.ValueSentinel } },
            idempotencyKey = "key-secured",
        });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("mode").GetString().Should().Be("confirm", "an unreadable current value is never equal to the new one");
        Text(result).Should().Contain("Description").And.NotContain("already").And.NotContain("SENTINEL").And.NotContain("No change");
        var view = Structured(await host.GetDraftAsync(Structured(result).GetProperty("draftId").GetString()!))
            .GetProperty("proposal").GetProperty("changes").EnumerateArray().Single(c => c.GetProperty("field").GetString() == "description");
        view.TryGetProperty("currentValue", out var current).Should().BeFalse(current.ToString());
        view.GetProperty("newValue").GetString().Should().Be(RecordUpdateHost.ValueSentinel);
    }
}
