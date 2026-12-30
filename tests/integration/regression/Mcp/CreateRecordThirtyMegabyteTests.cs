// REGRESSION — spaarke_create_record takes a full 30 MB file set over the production MCP route inside 30 s, and every result of both create
// tools stays under 64 KiB (spaarkeai-mcp-bff-api-r3 task 024; spec FR-01 e, FR-02, FR-17, NFR-01, NFR-02). KEEP path: regression (the route
// once accepted only 256 KiB per request, decisions.md C-1; task 020 raised it to 48 MiB so 30 MB of base64 files fit).
//
// WHAT RUNS: RecordCreateHost (tests/integration/contract/Api/Mcp/Records/RecordCreateHost.cs) — the production MCP module and route on a real
// Kestrel listener behind a real JwtBearer scheme, the REAL create decision, RecordDraftStore and RecordPrefillQueue, over module-boundary doubles
// only. The 30 s bound is the HTTP client's own timeout (no Stopwatch, tests/CLAUDE.md): a call that takes longer fails with a timeout.

using FluentAssertions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Regression.Mcp;

public sealed class CreateRecordThirtyMegabyteTests
{
    private const int MiB = 1024 * 1024;

    private static readonly TimeSpan CallBound = TimeSpan.FromSeconds(30);

    /// <summary>Five files, 10 + 10 + 4 + 3 + 3 MiB: exactly the 30 MB total FR-02 allows, two files at the 10 MB per-file limit.</summary>
    private static object[] ThirtyMegabyteSet() =>
    [
        RecordCreateHost.Pdf(LongName('a'), 10 * MiB), RecordCreateHost.Pdf(LongName('b'), 10 * MiB), RecordCreateHost.Pdf(LongName('c'), 4 * MiB),
        RecordCreateHost.Pdf(LongName('d'), 3 * MiB), RecordCreateHost.Pdf(LongName('e'), 3 * MiB),
    ];

    /// <summary>A file name at the 255-character limit, of a character a file name may hold and JSON escapes to six bytes (so the widget's result is at its largest).</summary>
    private static string LongName(char tag) => tag + new string('&', RecordToolSupport.MaxFileNameChars - 5) + ".pdf";

    /// <summary>
    /// One of five hints that together fill <see cref="CreateRecordTool.HintsMaxJsonBytes"/>, of a character JSON escapes to six bytes
    /// (<c>\u003C</c>): the largest hints the tool accepts, as JSON.
    /// </summary>
    private static string LongHint() => new('<', CreateRecordTool.HintsMaxJsonBytes / 6 / 5);

    /// <summary>A pre-fill value far over every clip, of the same six-byte character.</summary>
    private static readonly string HugePrefillValue = new('<', 20_000);

    [Fact]
    public async Task CreateRecord_AThirtyMegabyteSet_IsStagedOverTheRoute_InsideThirtySeconds_AndBothResultsAreUnder64KiB()
    {
        await using var host = await RecordCreateHost.StartAsync(callTimeout: CallBound);
        var hint = LongHint();

        var created = await host.CreateAsync(new
        {
            recordType = "matter",
            fields = new { title = hint, description = hint, type = hint, practiceArea = hint, assignedTo = hint },
            files = ThirtyMegabyteSet(),
            idempotencyKey = "key-30mb",
        });

        IsError(created).Should().BeFalse(created.GetRawText());
        Text(created).Should().StartWith("Draft matter ready for review; 5 files attached.");
        Bytes(created).Should().BeLessThan(RecordToolSupport.ResultLimitBytes);

        // The pre-fill at its largest: every field it writes, each far over its clip.
        var draftId = Structured(created).GetProperty("draftId").GetString()!;
        var owner = RecordDraftOwner.TryCreate(RecordCreateHost.TenantId, RecordCreateHost.CallerOid.ToString("D"))!;
        var store = (RecordDraftStore)host.Services.GetService(typeof(RecordDraftStore))!;
        (await store.UpdateAsync(owner, Guid.Parse(draftId).ToString("N"), d => d with
        {
            PreFill = new RecordPreFillState(RecordPreFillStage.Done, new Dictionary<string, string?>
            {
                ["title"] = HugePrefillValue,
                ["description"] = HugePrefillValue,
                ["type"] = HugePrefillValue,
                ["practiceArea"] = HugePrefillValue,
            }),
        })).IsOk.Should().BeTrue();

        var draft = await host.GetDraftAsync(draftId);
        IsError(draft).Should().BeFalse(draft.GetRawText()[..Math.Min(2_000, draft.GetRawText().Length)]);
        Structured(draft).GetProperty("files").EnumerateArray().Sum(f => f.GetProperty("sizeBytes").GetInt64()).Should().Be(RecordDraftStore.MaxTotalBytes);
        Structured(draft).GetProperty("hints").GetProperty("description").GetString().Should().Be(hint, "the widget gets the hint whole");
        Structured(draft).GetProperty("preFill").GetProperty("stage").GetString().Should().Be("done");
        Bytes(draft).Should().BeLessThan(RecordToolSupport.ResultLimitBytes);
    }

    [Fact]
    public async Task CreateRecord_AThirtyMegabyteSetReplayed_AnswersTheSameDraft_InsideThirtySeconds()
    {
        await using var host = await RecordCreateHost.StartAsync(callTimeout: CallBound);
        var call = new { recordType = "project", files = ThirtyMegabyteSet(), idempotencyKey = "key-30mb-replay" };

        var first = await host.CreateAsync(call);
        var replay = await host.CreateAsync(call);

        IsError(replay).Should().BeFalse(replay.GetRawText());
        Structured(replay).GetProperty("draftId").GetString().Should().Be(Structured(first).GetProperty("draftId").GetString());
        Bytes(replay).Should().BeLessThan(RecordToolSupport.ResultLimitBytes);
        host.World.DraftsStored.Should().Be(1);
    }

    /// <summary>The UTF-8 length of the JSON-RPC result, as the route sent it.</summary>
    private static int Bytes(System.Text.Json.JsonElement result) => System.Text.Encoding.UTF8.GetByteCount(result.GetRawText());
}
