// TENANT AND CALLER ISOLATION - a draft is readable by the caller (tenant + oid) that made it and by no other (spaarkeai-mcp-bff-api-r3 task 011,
// spec FR-15a; ADR-009). tests/integration/tenant/** is the tenant-isolation KEEP category (ADR-038 section 2, path 4).
//
// WHAT IS PINNED. Another caller in the same tenant, and the same caller id in another tenant, get NotFound from every read and every write
// of an existing draft, and that NotFound is identical to the one an unknown draft id gets (no "forbidden" answer that would reveal the draft
// exists). The tests make REAL reads through RecordDraftStore over a keyed in-memory ITenantCache: they would fail if the oid or the tenant
// left the cache key, whatever the key looks like.
// NOT HERE: that a Redis fault is "unavailable" and the draft's lifetime and limits (tests/unit/Sprk.Bff.Api.Tests/Services/Records/RecordDraftStoreTests.cs).

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.Tenant.Records;

public sealed class RecordDraftStoreTenantIsolationTests
{
    private const string TenantT = "11111111-1111-4111-8111-111111111111";
    private const string TenantU = "22222222-2222-4222-8222-222222222222";
    private const string OidA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string OidB = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string UnknownId = "0123456789abcdef0123456789abcdef";

    private static readonly RecordDraftOwner TenantTCallerA = RecordDraftOwner.TryCreate(TenantT, OidA)!;
    private static readonly RecordDraftOwner TenantTCallerB = RecordDraftOwner.TryCreate(TenantT, OidB)!;
    private static readonly RecordDraftOwner TenantUCallerA = RecordDraftOwner.TryCreate(TenantU, OidA)!;

    private readonly RecordDraftStore _store = new(
        new InMemoryTenantCache(),
        NullLogger<RecordDraftStore>.Instance,
        new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero)));

    private async Task<RecordDraft> StageDraftAsync(RecordDraftOwner owner, string? key = null)
    {
        var created = await _store.CreateAsync(
            owner,
            new RecordDraftNew(
                RecordDraftKind.Create,
                "matter",
                new Dictionary<string, string> { ["title"] = "Confidential matter" },
                [new RecordDraftFileInput("contract.pdf", "application/pdf", [1, 2, 3, 4])],
                key));
        created.IsOk.Should().BeTrue();
        return created.Value!;
    }

    public static TheoryData<string> OtherCallers => new() { "sameTenantOtherCaller", "otherTenantSameCaller" };

    private static RecordDraftOwner Other(string which) => which == "sameTenantOtherCaller" ? TenantTCallerB : TenantUCallerA;

    [Theory]
    [MemberData(nameof(OtherCallers))]
    public async Task Get_OfADraftAnotherCallerOrTenantMade_IsNotFound_LikeAnUnknownId(string which)
    {
        var draft = await StageDraftAsync(TenantTCallerA);

        var theirs = await _store.GetAsync(Other(which), draft.DraftId);
        var unknown = await _store.GetAsync(TenantTCallerA, UnknownId);

        theirs.Outcome.Should().Be(RecordDraftOutcome.NotFound);
        theirs.Value.Should().BeNull();
        theirs.ReasonCode.Should().Be(unknown.ReasonCode, "the answer is the same as for an id that never existed: nothing says the draft exists");
        theirs.Outcome.Should().Be(unknown.Outcome);
    }

    [Theory]
    [MemberData(nameof(OtherCallers))]
    public async Task GetFile_OfADraftAnotherCallerOrTenantMade_IsNotFound_AndGivesNoBytes(string which)
    {
        var draft = await StageDraftAsync(TenantTCallerA);

        var theirs = await _store.GetFileAsync(Other(which), draft.DraftId, draft.Files[0].FileId);
        var unknown = await _store.GetFileAsync(TenantTCallerA, UnknownId, UnknownId);

        theirs.Outcome.Should().Be(RecordDraftOutcome.NotFound);
        theirs.Value.Should().BeNull();
        theirs.ReasonCode.Should().Be(unknown.ReasonCode);

        var mine = await _store.GetFileAsync(TenantTCallerA, draft.DraftId, draft.Files[0].FileId);
        mine.IsOk.Should().BeTrue("the owner still reads its own file");
        mine.Value!.Content.Should().Equal(1, 2, 3, 4);
    }

    [Theory]
    [MemberData(nameof(OtherCallers))]
    public async Task Update_OfADraftAnotherCallerOrTenantMade_IsNotFound_AndChangesNothing(string which)
    {
        var draft = await StageDraftAsync(TenantTCallerA);

        var attempt = await _store.UpdateAsync(
            Other(which),
            draft.DraftId,
            d => d with { Hints = new Dictionary<string, string> { ["title"] = "Tampered" }, PreFill = new RecordPreFillState(RecordPreFillStage.Failed) });

        attempt.Outcome.Should().Be(RecordDraftOutcome.NotFound);
        var mine = await _store.GetAsync(TenantTCallerA, draft.DraftId);
        mine.Value!.Hints["title"].Should().Be("Confidential matter");
        mine.Value.PreFill!.Stage.Should().Be(RecordPreFillStage.Queued);
        mine.Value.Revision.Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(OtherCallers))]
    public async Task Delete_OfADraftAnotherCallerOrTenantMade_IsNotFound_AndLeavesTheDraft(string which)
    {
        var draft = await StageDraftAsync(TenantTCallerA, key: "retry-1");

        var attempt = await _store.DeleteAsync(Other(which), draft.DraftId);

        attempt.Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await _store.GetAsync(TenantTCallerA, draft.DraftId)).IsOk.Should().BeTrue();
        (await _store.GetFileAsync(TenantTCallerA, draft.DraftId, draft.Files[0].FileId)).IsOk.Should().BeTrue();
        var replay = await _store.CreateAsync(TenantTCallerA, new RecordDraftNew(RecordDraftKind.Create, "matter", new Dictionary<string, string>(), [], "retry-1"));
        replay.Value!.DraftId.Should().Be(draft.DraftId, "the owner's retry key was not freed by someone else's delete");
    }

    [Theory]
    [MemberData(nameof(OtherCallers))]
    public async Task Create_WithTheSameRetryKeyAsAnotherCallerOrTenant_NeverReturnsTheirDraft(string which)
    {
        var theirs = await StageDraftAsync(Other(which), key: "retry-1");

        var mine = await _store.CreateAsync(
            TenantTCallerA,
            new RecordDraftNew(RecordDraftKind.Create, "matter", new Dictionary<string, string>(), [], "retry-1"));

        mine.Created.Should().BeTrue();
        mine.Value!.DraftId.Should().NotBe(theirs.DraftId);
        (await _store.GetAsync(Other(which), theirs.DraftId)).IsOk.Should().BeTrue();
    }

    [Fact]
    public async Task Get_ByTheOwnerWithTheIdsInAnotherLetterCase_ReadsTheSameDraft()
    {
        var draft = await StageDraftAsync(TenantTCallerA);
        var shouting = RecordDraftOwner.TryCreate(TenantT.ToUpperInvariant(), OidA.ToUpperInvariant())!;

        (await _store.GetAsync(shouting, draft.DraftId)).IsOk.Should().BeTrue("one caller has one canonical (lower-case) key, not a second one");
    }

    [Fact]
    public async Task Get_WithADraftIdThatNamesAnotherCallersKey_IsNotFound()
    {
        var draft = await StageDraftAsync(TenantTCallerA);

        // An id that tries to carry a key boundary: refused as malformed, never combined into another caller's key.
        (await _store.GetAsync(TenantTCallerB, $"{OidA}:{draft.DraftId}")).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await _store.GetAsync(TenantTCallerB, draft.DraftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
    }
}
