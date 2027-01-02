// RecordDraftStore behaviour (spaarkeai-mcp-bff-api-r3 task 011, spec FR-15, FR-02; ADR-009, ADR-015, ADR-032).
// The cache is the only boundary faked: RecordingTenantCache wraps the repo's InMemoryTenantCache, records every write's TTL and tracks
// which keys are live, and throws on demand. Who-can-read-what (the tenant and caller boundary) is in
// tests/integration/tenant/Records/RecordDraftStoreTenantIsolationTests.cs.

using System.Collections.Concurrent;
using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Records;

public sealed class RecordDraftStoreTests
{
    private const string Tenant = "11111111-1111-4111-8111-111111111111";
    private const string OidA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string OidB = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";

    private static readonly RecordDraftOwner A = RecordDraftOwner.TryCreate(Tenant, OidA)!;

    private readonly RecordingTenantCache _cache = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));
    private readonly CapturingLog _log = new();

    private RecordDraftStore Store() => new(_cache, _log, _time);

    private static RecordDraftNew NewCreate(int files = 0, string? key = null, IReadOnlyDictionary<string, string>? hints = null) => new(
        RecordDraftKind.Create,
        RecordFieldSets.Matter,
        hints ?? new Dictionary<string, string> { ["title"] = "Acme v. Roadrunner" },
        Enumerable.Range(0, files).Select(i => new RecordDraftFileInput($"f{i}.pdf", "application/pdf", Bytes(i + 1, 64))).ToList(),
        key);

    private static byte[] Bytes(int seed, int length) => Enumerable.Range(0, length).Select(i => (byte)((i + seed) % 251)).ToArray();

    // ---- round trip ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_ThenGet_ReadsBackTheSameHintsFileDescriptorsAndBytes()
    {
        var store = Store();
        var created = await store.CreateAsync(A, NewCreate(files: 2));

        created.IsOk.Should().BeTrue();
        created.Created.Should().BeTrue();
        var read = await store.GetAsync(A, created.Value!.DraftId);

        read.IsOk.Should().BeTrue();
        read.Value!.Hints.Should().BeEquivalentTo(new Dictionary<string, string> { ["title"] = "Acme v. Roadrunner" });
        read.Value.Kind.Should().Be(RecordDraftKind.Create);
        read.Value.RecordType.Should().Be("matter");
        read.Value.Files.Select(f => (f.Name, f.ContentType, f.SizeBytes)).Should().Equal(
            ("f0.pdf", "application/pdf", 64L), ("f1.pdf", "application/pdf", 64L));
        read.Value.PreFill!.Stage.Should().Be(RecordPreFillStage.Queued, "a draft with files starts queued for the pre-fill job");
        for (var i = 0; i < 2; i++)
        {
            var file = await store.GetFileAsync(A, read.Value.DraftId, read.Value.Files[i].FileId);
            file.IsOk.Should().BeTrue();
            file.Value!.Content.Should().Equal(Bytes(i + 1, 64));
            file.Value.File.Name.Should().Be($"f{i}.pdf");
        }
    }

    [Fact]
    public async Task Create_WithoutFiles_HasNoPreFillState()
    {
        var created = await Store().CreateAsync(A, NewCreate(files: 0));

        created.Value!.PreFill.Should().BeNull();
        created.Value.Files.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_AnUpdateDraft_KeepsItsProposal()
    {
        var proposal = new RecordUpdateProposal(
            Guid.NewGuid().ToString("D"),
            "123",
            [new RecordDraftChange("name", "Old", "New", RecordChangeSource.Typed)],
            [new RecordLookupChoice("matterType", [new RecordLookupCandidate("1", "Litigation")])],
            [],
            SaveFileToRecord: null);
        var store = Store();

        var created = await store.CreateAsync(A, new RecordDraftNew(RecordDraftKind.Update, "matter", new Dictionary<string, string>(), [], null, proposal));
        var read = await store.GetAsync(A, created.Value!.DraftId);

        read.Value!.Kind.Should().Be(RecordDraftKind.Update);
        read.Value.Proposal.Should().BeEquivalentTo(proposal);
    }

    // ---- retry key ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_WithTheSameKey_ReturnsTheFirstDraftAndStoresNothingNew()
    {
        var store = Store();
        var first = await store.CreateAsync(A, NewCreate(files: 2, key: "retry-1"));
        var liveAfterFirst = _cache.LiveKeys.ToList();
        var writesAfterFirst = _cache.Writes.Count;

        var second = await store.CreateAsync(A, NewCreate(files: 2, key: "retry-1"));

        second.IsOk.Should().BeTrue();
        second.Created.Should().BeFalse();
        second.Value!.DraftId.Should().Be(first.Value!.DraftId);
        _cache.LiveKeys.Should().BeEquivalentTo(liveAfterFirst);
        _cache.Writes.Should().HaveCount(writesAfterFirst, "a sequential retry writes nothing");
    }

    [Fact]
    public async Task Create_WithTheSameKeyFromAnotherCaller_MakesAnotherDraft()
    {
        var store = Store();
        var b = RecordDraftOwner.TryCreate(Tenant, OidB)!;

        var first = await store.CreateAsync(A, NewCreate(key: "retry-1"));
        var other = await store.CreateAsync(b, NewCreate(key: "retry-1"));

        other.Created.Should().BeTrue();
        other.Value!.DraftId.Should().NotBe(first.Value!.DraftId);
    }

    [Fact]
    public async Task Create_TwoOverlappingCallsWithOneKey_LeaveOneLiveDraft()
    {
        var store = Store();
        _cache.HoldClaimsUntil(8); // all 8 have written their copy before any claims: the losers really lose the claim

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.CreateAsync(A, NewCreate(files: 1, key: "same"))));

        results.Select(r => r.Value!.DraftId).Distinct().Should().ContainSingle();
        results.Count(r => r.Created).Should().Be(1);
        _cache.ClaimLosses.Should().Be(7);
        _cache.LiveKeys.Count(k => k.Contains(RecordDraftStore.MetaResource)).Should().Be(1, "the losing calls remove their own copy");
        _cache.LiveKeys.Count(k => k.Contains(RecordDraftStore.FileResource)).Should().Be(1);
        _cache.LiveKeys.Count(k => k.Contains(RecordDraftStore.IdempotencyResource)).Should().Be(1, "the winner's claim is still there");
        var replay = await store.CreateAsync(A, NewCreate(files: 1, key: "same"));
        replay.Created.Should().BeFalse();
        replay.Value!.DraftId.Should().Be(results[0].Value!.DraftId);
    }

    [Fact]
    public async Task Create_WithTheSameKeyFromTwoCallers_KeepsEachCallersFirstDraft()
    {
        var store = Store();
        var b = RecordDraftOwner.TryCreate(Tenant, OidB)!;
        var firstA = await store.CreateAsync(A, NewCreate(key: "k"));
        var firstB = await store.CreateAsync(b, NewCreate(key: "k"));

        var replayA = await store.CreateAsync(A, NewCreate(key: "k"));
        var replayB = await store.CreateAsync(b, NewCreate(key: "k"));

        replayA.Created.Should().BeFalse();
        replayA.Value!.DraftId.Should().Be(firstA.Value!.DraftId, "B's use of the key did not touch A's claim");
        replayB.Created.Should().BeFalse();
        replayB.Value!.DraftId.Should().Be(firstB.Value!.DraftId);
    }

    [Fact]
    public async Task Delete_FreesTheRetryKey_SoTheKeyMakesANewDraft()
    {
        var store = Store();
        var first = await store.CreateAsync(A, NewCreate(key: "k"));
        await store.DeleteAsync(A, first.Value!.DraftId);

        var again = await store.CreateAsync(A, NewCreate(key: "k"));

        again.Created.Should().BeTrue();
        again.Value!.DraftId.Should().NotBe(first.Value.DraftId);
    }

    // ---- TTL ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_WritesEveryEntryWithAFourHourTtl()
    {
        await Store().CreateAsync(A, NewCreate(files: 3, key: "k"));

        _cache.Writes.Should().NotBeEmpty();
        _cache.Writes.Should().OnlyContain(w => w.Ttl == TimeSpan.FromHours(4), "metadata, every file entry and the retry claim live exactly 4 hours");
        _cache.Writes.Select(w => w.Resource).Should().Contain([RecordDraftStore.MetaResource, RecordDraftStore.FileResource, RecordDraftStore.IdempotencyResource]);
        _cache.Writes.Should().OnlyContain(w => w.Version == RecordDraftStore.CacheVersion);
    }

    [Fact]
    public async Task Update_RewritesTheMetadataWithTheTimeLeft_NeverMoreThanFourHours()
    {
        var store = Store();
        var created = await store.CreateAsync(A, NewCreate(files: 1));
        _cache.Writes.Clear();
        _time.Advance(TimeSpan.FromHours(1));

        var updated = await store.UpdateAsync(A, created.Value!.DraftId, d => d with { PreFill = new RecordPreFillState(RecordPreFillStage.Reading) });

        updated.IsOk.Should().BeTrue();
        updated.Value!.ExpiresAtUtc.Should().Be(created.Value.ExpiresAtUtc, "an update never moves the end of life");
        var meta = _cache.Writes.Single(w => w.Resource == RecordDraftStore.MetaResource);
        meta.Ttl.Should().Be(TimeSpan.FromHours(3));
    }

    [Fact]
    public async Task Get_AfterTheFourHours_IsNotFound()
    {
        var store = Store();
        var created = await store.CreateAsync(A, NewCreate(files: 1));
        _time.Advance(TimeSpan.FromHours(4) + TimeSpan.FromSeconds(1));

        (await store.GetAsync(A, created.Value!.DraftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await store.GetFileAsync(A, created.Value.DraftId, created.Value.Files[0].FileId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await store.UpdateAsync(A, created.Value.DraftId, d => d)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
    }

    // ---- delete -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Delete_RemovesTheMetadataEveryFileEntryAndTheClaim()
    {
        var store = Store();
        var created = await store.CreateAsync(A, NewCreate(files: 3, key: "k"));
        var draft = created.Value!;
        _cache.LiveKeys.Should().NotBeEmpty();

        var deleted = await store.DeleteAsync(A, draft.DraftId);

        deleted.IsOk.Should().BeTrue();
        _cache.LiveKeys.Should().BeEmpty("nothing of the draft remains in the cache");
        (await store.GetAsync(A, draft.DraftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        foreach (var file in draft.Files)
        {
            (await store.GetFileAsync(A, draft.DraftId, file.FileId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        }

        (await store.DeleteAsync(A, draft.DraftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound, "a second delete finds nothing");
    }

    // ---- update -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Update_WritesTheStageAndResult_AndALaterGetReturnsThem()
    {
        var store = Store();
        var created = await store.CreateAsync(A, NewCreate(files: 1));
        var result = new RecordPreFillState(
            RecordPreFillStage.Done,
            new Dictionary<string, string?> { ["matterName"] = "Acme", ["summary"] = null });

        await store.UpdateAsync(A, created.Value!.DraftId, d => d with { PreFill = new RecordPreFillState(RecordPreFillStage.Extracting) });
        var updated = await store.UpdateAsync(A, created.Value.DraftId, d => d with { PreFill = result });
        var read = await store.GetAsync(A, created.Value.DraftId);

        updated.Value!.Revision.Should().Be(3);
        read.Value!.PreFill!.Stage.Should().Be(RecordPreFillStage.Done);
        read.Value.PreFill.Fields.Should().BeEquivalentTo(result.Fields);
        read.Value.Revision.Should().Be(3);
    }

    [Fact]
    public async Task Update_TakesOnlyHintsPreFillAndProposal_NotTheIdFilesOrEndOfLife()
    {
        var store = Store();
        var created = await store.CreateAsync(A, NewCreate(files: 1));
        var original = created.Value!;

        var updated = await store.UpdateAsync(A, original.DraftId, d => d with
        {
            DraftId = new string('0', 32),
            Kind = RecordDraftKind.Update,
            RecordType = "project",
            Files = [],
            ExpiresAtUtc = d.ExpiresAtUtc.AddDays(30),
            Hints = new Dictionary<string, string> { ["title"] = "Changed" },
        });

        updated.Value!.DraftId.Should().Be(original.DraftId);
        updated.Value.Kind.Should().Be(RecordDraftKind.Create);
        updated.Value.RecordType.Should().Be("matter");
        updated.Value.Files.Should().BeEquivalentTo(original.Files);
        updated.Value.ExpiresAtUtc.Should().Be(original.ExpiresAtUtc);
        updated.Value.Hints["title"].Should().Be("Changed");
    }

    [Fact]
    public async Task Update_FiveOverlappingUpdates_AllApply()
    {
        // The system clock, not the fake one: the waiters' retry delay (real work in the store) elapses while the holder's real writes run.
        var store = new RecordDraftStore(_cache, _log, TimeProvider.System);
        var created = await store.CreateAsync(A, NewCreate());
        var lockId = $"{OidA}:{created.Value!.DraftId}";
        await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "holder"); // all five start while the lock is taken
        var all = Task.WhenAll(Enumerable.Range(0, 5).Select(i => store.UpdateAsync(
            A,
            created.Value.DraftId,
            d => d with { Hints = new Dictionary<string, string>(d.Hints) { [$"h{i}"] = "v" } })));
        await WaitUntilAsync(() => _cache.LockContentions >= 5);

        await _cache.ReleaseAsync(Tenant, RecordDraftStore.LockResource, lockId, "holder");
        var results = await all;

        results.Should().OnlyContain(r => r.IsOk);
        var read = await store.GetAsync(A, created.Value.DraftId);
        read.Value!.Hints.Keys.Should().Contain(Enumerable.Range(0, 5).Select(i => $"h{i}"), "no update overwrote another's change");
        read.Value.Revision.Should().Be(6);
        _cache.LiveKeys.Should().NotContain(k => k.Contains(RecordDraftStore.LockResource), "every update released its lock");
    }

    [Fact]
    public async Task Update_TakesTheProposal_AndALaterGetReturnsIt()
    {
        var store = Store();
        var created = await store.CreateAsync(A, new RecordDraftNew(RecordDraftKind.Update, "matter", new Dictionary<string, string>(), [], null,
            new RecordUpdateProposal("r1", "7", [], [], [])));
        var withFile = new RecordUpdateProposal(
            "r1",
            "7",
            [new RecordDraftChange("name", "Old", "New", RecordChangeSource.Typed)],
            [],
            [new RecordDraftChange("summary", null, "From the file", RecordChangeSource.File)],
            SaveFileToRecord: true);

        await store.UpdateAsync(A, created.Value!.DraftId, d => d with { Proposal = withFile });
        var read = await store.GetAsync(A, created.Value.DraftId);

        read.Value!.Proposal.Should().BeEquivalentTo(withFile);
    }

    [Fact]
    public async Task Update_WhoseLockLapsedMidWay_DoesNotDeleteTheNewHoldersLock_AndLogsTheLapse()
    {
        var store = Store();
        var draft = (await store.CreateAsync(A, NewCreate())).Value!;
        var lockId = $"{OidA}:{draft.DraftId}";

        var result = await store.UpdateAsync(A, draft.DraftId, d =>
        {
            // While the change runs, this call's lock lapses and another call takes it (all completed synchronously in the double).
            _cache.EvictAsync(Tenant, RecordDraftStore.LockResource, lockId).GetAwaiter().GetResult();
            _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "new-holder").GetAwaiter().GetResult();
            return d;
        });

        result.IsOk.Should().BeTrue();
        (await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "x")).Should().BeFalse("the new holder's lock is still there: only the holder deletes its lock");
        _log.Lines.Should().Contain(l => l.Contains("lapsed"), "a lapse is logged, not silent");
    }

    [Fact]
    public async Task Update_WhoseLockSetFaultedWhileAnotherHoldsIt_LeavesTheHoldersLock()
    {
        var store = Store();
        var draft = (await store.CreateAsync(A, NewCreate())).Value!;
        var lockId = $"{OidA}:{draft.DraftId}";
        await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "holder");
        _cache.ThrowOnSet = true;

        var result = await store.UpdateAsync(A, draft.DraftId, d => d);
        _cache.ThrowOnSet = false;

        result.Outcome.Should().Be(RecordDraftOutcome.Unavailable);
        (await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "x")).Should().BeFalse("a call that never held the lock never deletes it");
    }

    // ---- cache faults (ADR-032) ---------------------------------------------------------------------------------

    [Fact]
    public async Task EveryMethod_WhenTheCacheThrows_ReturnsUnavailableAndDoesNotThrow()
    {
        var store = Store();
        var created = await store.CreateAsync(A, NewCreate(files: 1));
        var draftId = created.Value!.DraftId;
        var fileId = created.Value.Files[0].FileId;
        _cache.ThrowOnSet = true;
        _cache.ThrowOnGet = true;
        _cache.ThrowOnRemove = true;

        var results = new (string Name, RecordDraftOutcome Outcome, string? Reason)[]
        {
            Describe("create", await store.CreateAsync(A, NewCreate(files: 1))),
            Describe("create with key", await store.CreateAsync(A, NewCreate(files: 1, key: "k"))),
            Describe("get", await store.GetAsync(A, draftId)),
            Describe("get file", await store.GetFileAsync(A, draftId, fileId)),
            Describe("update", await store.UpdateAsync(A, draftId, d => d)),
            Describe("delete", await store.DeleteAsync(A, draftId)),
        };

        results.Should().OnlyContain(r => r.Outcome == RecordDraftOutcome.Unavailable && r.Reason == "record.draft_store_unavailable", string.Join(", ", results.Select(r => r.Name + "=" + r.Outcome)));
    }

    [Fact]
    public async Task Create_WhenTheSecondWriteFails_RemovesTheFirstAndStoresNothing()
    {
        var store = Store();
        _cache.ThrowOnSetNumber = 2; // file 1 is written, file 2 throws

        var created = await store.CreateAsync(A, NewCreate(files: 3));

        created.Outcome.Should().Be(RecordDraftOutcome.Unavailable);
        created.ReasonCode.Should().Be("record.draft_store_unavailable");
        _cache.LiveKeys.Should().BeEmpty("the file that was written is rolled back");
    }

    [Fact]
    public async Task Create_WhenTheMetadataWriteFails_RemovesTheFiles()
    {
        var store = Store();
        _cache.ThrowOnSetNumber = 3; // two files written, the metadata throws

        var created = await store.CreateAsync(A, NewCreate(files: 2));

        created.Outcome.Should().Be(RecordDraftOutcome.Unavailable);
        _cache.LiveKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task Calls_WithACancelledToken_StillThrowTheCancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _cache.ThrowOnSet = true;
        _cache.ThrowCancellationOnSet = true;

        var act = () => Store().CreateAsync(A, NewCreate(files: 1), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>("the caller's own cancellation is not a cache fault");
    }

    // ---- limits (FR-02) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_WithSixFiles_IsLimitExceededAndStoresNothing()
    {
        var created = await Store().CreateAsync(A, NewCreate(files: 6));

        created.Outcome.Should().Be(RecordDraftOutcome.LimitExceeded);
        created.ReasonCode.Should().Be("record.files_too_many");
        _cache.Writes.Should().BeEmpty();
        _cache.LiveKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WithAFileOverTenMegabytes_IsLimitExceededAndStoresNothing()
    {
        var request = NewCreate() with { Files = [new RecordDraftFileInput("big.pdf", "application/pdf", new byte[(10 * 1024 * 1024) + 1])] };

        var created = await Store().CreateAsync(A, request);

        created.Outcome.Should().Be(RecordDraftOutcome.LimitExceeded);
        created.ReasonCode.Should().Be("record.files_too_large");
        _cache.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WithMoreThanThirtyMegabytesInAll_IsLimitExceededAndStoresNothing()
    {
        var tenMb = 10 * 1024 * 1024;
        var request = NewCreate() with
        {
            Files =
            [
                new RecordDraftFileInput("a.pdf", "application/pdf", new byte[tenMb]),
                new RecordDraftFileInput("b.pdf", "application/pdf", new byte[tenMb]),
                new RecordDraftFileInput("c.pdf", "application/pdf", new byte[tenMb]),
                new RecordDraftFileInput("d.pdf", "application/pdf", new byte[1]),
            ],
        };

        var created = await Store().CreateAsync(A, request);

        created.Outcome.Should().Be(RecordDraftOutcome.LimitExceeded);
        created.ReasonCode.Should().Be("record.files_too_large");
        _cache.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_AtExactlyTheLimits_Stores()
    {
        var tenMb = 10 * 1024 * 1024;
        var request = NewCreate() with
        {
            Files =
            [
                new RecordDraftFileInput("a.pdf", "application/pdf", new byte[tenMb]),
                new RecordDraftFileInput("b.pdf", "application/pdf", new byte[tenMb]),
                new RecordDraftFileInput("c.pdf", "application/pdf", new byte[tenMb]),
            ],
        };

        var created = await Store().CreateAsync(A, request);

        created.IsOk.Should().BeTrue();
        created.Value!.Files.Should().HaveCount(3);
    }

    [Fact]
    public async Task Create_WithFiveSmallFiles_Stores()
    {
        (await Store().CreateAsync(A, NewCreate(files: 5))).IsOk.Should().BeTrue();
    }

    // ---- ids ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("not-an-id")]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    [InlineData("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa")]
    [InlineData("00000000000000000000000000000000:other")]
    public async Task AMalformedDraftId_IsNotFound_WithoutTouchingTheCache(string draftId)
    {
        var store = Store();
        var reads = _cache.Calls;

        (await store.GetAsync(A, draftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await store.GetFileAsync(A, draftId, draftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await store.UpdateAsync(A, draftId, d => d)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        (await store.DeleteAsync(A, draftId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);

        _cache.Calls.Should().Be(reads);
    }

    [Theory]
    [InlineData(null, OidA, false)]
    [InlineData(Tenant, null, false)]
    [InlineData("", OidA, false)]
    [InlineData("tenant:evil", OidA, false)]
    [InlineData(Tenant, "oid:evil", false)]
    [InlineData(Tenant, "oid with space", false)]
    [InlineData(Tenant, OidA, true)]
    public void Owner_RefusesAnIdThatCouldMoveAKeyBoundary(string? tenant, string? oid, bool valid)
    {
        (RecordDraftOwner.TryCreate(tenant, oid) is not null).Should().Be(valid);
    }

    [Fact]
    public void Owner_UsesTheLowerCaseForm()
    {
        var owner = RecordDraftOwner.TryCreate("ABCDEF00-0000-4000-8000-000000000001", "AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA")!;

        owner.TenantId.Should().Be("abcdef00-0000-4000-8000-000000000001");
        owner.Oid.Should().Be(OidA);
    }

    // ---- no authorization, no sensitive logs --------------------------------------------------------------------

    [Fact]
    public void TheDraftModel_HasNoAuthorizationField()
    {
        var types = new[]
        {
            typeof(RecordDraft), typeof(RecordDraftFile), typeof(RecordPreFillState), typeof(RecordUpdateProposal),
            typeof(RecordDraftChange), typeof(RecordLookupChoice), typeof(RecordLookupCandidate),
        };
        var names = types.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name)).ToList();

        names.Should().NotContain(
            n => System.Text.RegularExpressions.Regex.IsMatch(n, "auth|privilege|permission|permitted|allow|role|grant|access|decision|editable|owner|tenant|^oid$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                 || System.Text.RegularExpressions.Regex.IsMatch(n, "^(May|Can|Is[A-Z]|Has[A-Z])[A-Z]?[a-z]*(Create|Update|Save|Edit|Write|Delete|Read)"),
            "a draft holds no authorization decision, and no owner (the key binds the caller)");
    }

    [Fact]
    public async Task Logs_CarryNoFileNameHintValueFieldValueOrRetryKey_OnAnyOutcome()
    {
        const string sentinel = "SENTINEL-9f3b";
        var store = Store();
        var request = new RecordDraftNew(
            RecordDraftKind.Create,
            "matter",
            new Dictionary<string, string> { ["title"] = sentinel + "-hint" },
            [new RecordDraftFileInput(sentinel + "-file.pdf", "application/pdf", new byte[8])],
            sentinel + "-key");

        var created = await store.CreateAsync(A, request);
        var draftId = created.Value!.DraftId;
        await store.CreateAsync(A, request); // replay
        await store.GetAsync(A, draftId);
        await store.GetFileAsync(A, draftId, created.Value.Files[0].FileId);
        await store.UpdateAsync(A, draftId, d => d with { Hints = new Dictionary<string, string> { ["title"] = sentinel + "-changed" }, PreFill = new RecordPreFillState(RecordPreFillStage.Done, new Dictionary<string, string?> { ["name"] = sentinel + "-field" }) });
        await store.CreateAsync(A, request with { Files = [.. Enumerable.Range(0, 6).Select(_ => new RecordDraftFileInput(sentinel + "-x.pdf", "application/pdf", new byte[1]))] });
        _cache.ThrowOnGet = true;
        _cache.ThrowOnSet = true;
        _cache.ThrowOnRemove = true;
        _cache.ExceptionMessage = "redis timeout";
        await store.GetAsync(A, draftId);
        await store.UpdateAsync(A, draftId, d => d);
        await store.CreateAsync(A, request with { IdempotencyKey = "other" });
        await store.DeleteAsync(A, draftId);

        _log.Lines.Should().NotBeEmpty("the store logs outcomes");
        _log.Lines.Should().NotContain(l => l.Contains(sentinel), "no file name, hint, field value or retry key is logged");
        _log.Lines.Should().Contain(l => l.Contains(OidA) && l.Contains(Tenant), "opaque ids are logged");
    }

    // ---- findings of verifier pass 1: stale claim, delete vs update, partial creates ------------------------------

    [Fact]
    public async Task Create_WhenTheClaimCommittedButItsReplyWasLost_RemovesTheClaim_SoTheRetryCreatesTheDraft()
    {
        var store = Store();
        _cache.FaultNextClaimAfterCommit();

        var first = await store.CreateAsync(A, NewCreate(files: 1, key: "k"));
        var retry = await store.CreateAsync(A, NewCreate(files: 1, key: "k"));

        first.Outcome.Should().Be(RecordDraftOutcome.Unavailable);
        retry.IsOk.Should().BeTrue("a claim left by a failed create must not block the key for 4 hours");
        retry.Created.Should().BeTrue();
        _cache.LiveKeys.Count(k => k.Contains(RecordDraftStore.MetaResource)).Should().Be(1);
        _cache.LiveKeys.Count(k => k.Contains(RecordDraftStore.IdempotencyResource)).Should().Be(1);
    }

    [Fact]
    public async Task Create_WhenTheClaimNamesADraftThatWasEvicted_TakesTheKeyOver()
    {
        var store = Store();
        var first = await store.CreateAsync(A, NewCreate(files: 1, key: "k"));
        await _cache.EvictAsync(Tenant, RecordDraftStore.MetaResource, $"{OidA}:{first.Value!.DraftId}");

        var retry = await store.CreateAsync(A, NewCreate(files: 1, key: "k"));

        retry.IsOk.Should().BeTrue();
        retry.Created.Should().BeTrue();
        retry.Value!.DraftId.Should().NotBe(first.Value.DraftId);
        _cache.Writes.Where(w => w.Resource == RecordDraftStore.IdempotencyResource).Should().OnlyContain(w => w.Ttl == TimeSpan.FromHours(4), "the taken-over claim lives 4 hours too");
        (await store.CreateAsync(A, NewCreate(files: 1, key: "k"))).Value!.DraftId.Should().Be(retry.Value.DraftId, "the key now names the new draft");
    }

    [Fact]
    public async Task Create_WithTheSameKeyForAnUpdateAndACreate_MakesTwoDrafts()
    {
        var store = Store();
        var create = await store.CreateAsync(A, NewCreate(key: "k"));

        var update = await store.CreateAsync(A, NewCreate(key: "k") with { Kind = RecordDraftKind.Update });
        var project = await store.CreateAsync(A, NewCreate(key: "k") with { RecordType = "project" });

        update.Created.Should().BeTrue();
        project.Created.Should().BeTrue();
        new[] { create.Value!.DraftId, update.Value!.DraftId, project.Value!.DraftId }.Distinct().Should().HaveCount(3);
    }

    [Fact]
    public async Task Create_WhenTheCallerCancelsMidStage_RemovesWhatWasWritten()
    {
        var store = Store();
        using var cts = new CancellationTokenSource();
        _cache.CancelSource = cts;
        _cache.ThrowCancellationOnSetNumber = 3; // two files written, the third write is cancelled

        var act = () => store.CreateAsync(A, NewCreate(files: 3), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _cache.LiveKeys.Should().BeEmpty("a cancelled stage leaves no orphaned file entries for 4 hours");
    }

    [Fact]
    public async Task Create_WhenAFileWriteCommittedButFaulted_RemovesThatFileToo()
    {
        var store = Store();
        _cache.ThrowAfterCommitOnSetNumber = 1; // the first file is stored, then the call times out

        var created = await store.CreateAsync(A, NewCreate(files: 2));

        created.Outcome.Should().Be(RecordDraftOutcome.Unavailable);
        _cache.LiveKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task Update_WhenTheLockIsHeldBySomeoneElse_WaitsAndThenApplies()
    {
        var store = Store();
        var draft = (await store.CreateAsync(A, NewCreate())).Value!;
        var lockId = $"{OidA}:{draft.DraftId}";
        (await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "someone-else")).Should().BeTrue();

        var update = store.UpdateAsync(A, draft.DraftId, d => d with { PreFill = new RecordPreFillState(RecordPreFillStage.Reading) });
        await WaitUntilAsync(() => _cache.LockContentions >= 1);

        update.IsCompleted.Should().BeFalse("the update waits for the holder");
        await _cache.ReleaseAsync(Tenant, RecordDraftStore.LockResource, lockId, "someone-else");
        var result = await RunAdvancingTimeAsync(update);

        result.IsOk.Should().BeTrue();
        result.Value!.PreFill!.Stage.Should().Be(RecordPreFillStage.Reading);
    }

    [Fact]
    public async Task Update_WhenTheLockStaysHeld_IsUnavailableAndLeavesTheHoldersLock()
    {
        var store = Store();
        var draft = (await store.CreateAsync(A, NewCreate())).Value!;
        var lockId = $"{OidA}:{draft.DraftId}";
        await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "someone-else");

        var result = await RunAdvancingTimeAsync(store.UpdateAsync(A, draft.DraftId, d => d));

        result.Outcome.Should().Be(RecordDraftOutcome.Unavailable);
        result.ReasonCode.Should().Be("record.draft_store_unavailable");
        _cache.LiveKeys.Should().NotContain(k => k.Contains(RecordDraftStore.LockResource), "the test double holds it outside the live-key tracking");
        (await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "x")).Should().BeFalse("the other holder's lock is still there: a non-holder never deletes it");
    }

    [Fact]
    public async Task Delete_WhileAnUpdateHoldsTheLock_WaitsSoTheDraftIsNotWrittenBack()
    {
        var store = Store();
        var draft = (await store.CreateAsync(A, NewCreate(files: 1))).Value!;
        var lockId = $"{OidA}:{draft.DraftId}";
        await _cache.HoldAsync(Tenant, RecordDraftStore.LockResource, lockId, "update-in-flight");

        var delete = store.DeleteAsync(A, draft.DraftId);
        await WaitUntilAsync(() => _cache.LockContentions >= 1);

        delete.IsCompleted.Should().BeFalse("a delete does not run under an update that already read the draft");
        _cache.LiveKeys.Should().Contain(k => k.Contains(RecordDraftStore.MetaResource), "nothing is removed while the update is in flight");
        await _cache.ReleaseAsync(Tenant, RecordDraftStore.LockResource, lockId, "update-in-flight");
        var deleted = await RunAdvancingTimeAsync(delete);

        deleted.IsOk.Should().BeTrue();
        _cache.LiveKeys.Should().BeEmpty();
        (await store.UpdateAsync(A, draft.DraftId, d => d)).Outcome.Should().Be(RecordDraftOutcome.NotFound, "an update after the delete finds no draft to write back");
    }

    [Fact]
    public async Task Update_WhenTheLockSetFaulted_ReturnsUnavailable_AndTheNextUpdateIsNotBlocked()
    {
        var store = Store();
        var draft = (await store.CreateAsync(A, NewCreate())).Value!;
        _cache.ThrowAfterCommitOnSetNumber = _cache.SetCalls + 1; // the lock is stored, then the reply is lost
        var faulted = await store.UpdateAsync(A, draft.DraftId, d => d);

        var next = await RunAdvancingTimeAsync(store.UpdateAsync(A, draft.DraftId, d => d));

        faulted.Outcome.Should().Be(RecordDraftOutcome.Unavailable);
        next.IsOk.Should().BeTrue();
    }

    /// <summary>Yields until <paramref name="condition"/> holds; fails the test (not the run) when it never does.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200_000 && !condition(); i++)
        {
            await Task.Yield();
        }

        condition().Should().BeTrue("the overlap the test sets up must happen");
    }

    /// <summary>Awaits a store call that may wait on the lock, moving the fake clock forward as the waits ask for it.</summary>
    private async Task<T> RunAdvancingTimeAsync<T>(Task<T> call, TimeSpan? step = null)
    {
        while (!call.IsCompleted)
        {
            _time.Advance(step ?? TimeSpan.FromMilliseconds(50));
            await Task.Yield();
        }

        return await call;
    }

    private static (string, RecordDraftOutcome, string?) Describe<T>(string name, RecordDraftResult<T> r) => (name, r.Outcome, r.ReasonCode);

}

/// <summary>
/// <see cref="InMemoryTenantCache"/> that records every write (resource, version, TTL), tracks the live keys, yields on every call (so
/// overlapping store calls really interleave) and faults on demand: the one boundary the store tests fake.
/// </summary>
internal sealed class RecordingTenantCache : ITenantCache
{
    private readonly InMemoryTenantCache _inner = new();
    private readonly object _gate = new();
    private readonly HashSet<string> _live = new(StringComparer.Ordinal);
    private int _setCount;
    private int _calls;
    private int _claimLosses;
    private int _lockContentions;
    private int _barrierArrived;
    private TaskCompletionSource? _barrier;
    private int _barrierParticipants;
    private bool _faultNextClaimAfterCommit;

    public record WriteRecord(string Resource, string Id, int Version, TimeSpan? Ttl);

    public List<WriteRecord> Writes { get; } = [];

    public bool ThrowOnSet { get; set; }

    public bool ThrowOnGet { get; set; }

    public bool ThrowOnRemove { get; set; }

    public bool ThrowCancellationOnSet { get; set; }

    /// <summary>The Nth write (1-based) cancels <see cref="CancelSource"/> and throws the cancellation, as a caller that gave up mid-call does. 0 = off.</summary>
    public int ThrowCancellationOnSetNumber { get; set; }

    public CancellationTokenSource? CancelSource { get; set; }

    /// <summary>
    /// When set, a set-if-absent and a compare-and-delete throw on a cancelled token before they do anything, as the production
    /// <c>TenantCache</c> does (the in-memory stand-in ignores the token). Off by default.
    /// </summary>
    public bool HonourCancellation { get; set; }

    /// <summary>Called with the resource of every <c>SetAsync</c> before it stores (a test's hook to act between two steps of a call).</summary>
    public Action<string>? OnSet { get; set; }

    /// <summary>How many value writes (Set and set-if-absent) have been attempted.</summary>
    public int SetCalls => Volatile.Read(ref _setCount);

    public string ExceptionMessage { get; set; } = "redis unreachable";

    /// <summary>Throws on the Nth write (1-based) and every write after it. 0 = off.</summary>
    public int ThrowOnSetNumber { get; set; }

    /// <summary>The Nth value write (1-based) commits and THEN throws (a timeout whose request had gone through). 0 = off.</summary>
    public int ThrowAfterCommitOnSetNumber { get; set; }

    /// <summary>Times a retry-key claim lost to an existing one.</summary>
    public int ClaimLosses => Volatile.Read(ref _claimLosses);

    /// <summary>Times a lock could not be taken because another holder had it.</summary>
    public int LockContentions => Volatile.Read(ref _lockContentions);

    public int Calls => Volatile.Read(ref _calls);

    public IReadOnlyCollection<string> LiveKeys
    {
        get
        {
            lock (_gate)
            {
                return _live.ToList();
            }
        }
    }

    /// <summary>Holds every retry-key claim until <paramref name="participants"/> callers have reached it, then releases them together.</summary>
    public void HoldClaimsUntil(int participants)
    {
        _barrierParticipants = participants;
        _barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The next retry-key claim commits and then throws, once (a claim whose reply was lost).</summary>
    public void FaultNextClaimAfterCommit() => _faultNextClaimAfterCommit = true;

    private static string Key(string tenantId, string resource, string id, int version) => $"tenant:{tenantId}:{resource}:{id}:v{version}";

    private void Touch() => Interlocked.Increment(ref _calls);

    private int BeforeWrite()
    {
        Touch();
        var n = Interlocked.Increment(ref _setCount);
        if (ThrowCancellationOnSet)
        {
            throw new OperationCanceledException();
        }

        if (ThrowCancellationOnSetNumber == n)
        {
            CancelSource?.Cancel();
            throw new OperationCanceledException();
        }

        if (ThrowOnSet || (ThrowOnSetNumber > 0 && n >= ThrowOnSetNumber))
        {
            throw new InvalidOperationException(ExceptionMessage);
        }

        return n;
    }

    private void Record(string tenantId, string resource, string id, int version, TimeSpan? ttl)
    {
        lock (_gate)
        {
            Writes.Add(new WriteRecord(resource, id, version, ttl));
            _live.Add(Key(tenantId, resource, id, version));
        }
    }

    public async Task<T?> GetAsync<T>(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
    {
        await Task.Yield();
        Touch();
        if (ThrowOnGet)
        {
            throw new InvalidOperationException(ExceptionMessage);
        }

        return await _inner.GetAsync<T>(tenantId, resource, id, version, cacheInstance, ct);
    }

    public async Task SetAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default)
    {
        await Task.Yield();
        var n = BeforeWrite();
        OnSet?.Invoke(resource);
        await _inner.SetAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
        Record(tenantId, resource, id, version, ttl);
        if (ThrowAfterCommitOnSetNumber == n)
        {
            throw new InvalidOperationException(ExceptionMessage);
        }
    }

    public async Task RemoveAsync(string tenantId, string resource, string id, int version, string cacheInstance = "default", CancellationToken ct = default)
    {
        await Task.Yield();
        Touch();
        if (ThrowOnRemove)
        {
            throw new InvalidOperationException(ExceptionMessage);
        }

        lock (_gate)
        {
            _live.Remove(Key(tenantId, resource, id, version));
        }

        await _inner.RemoveAsync(tenantId, resource, id, version, cacheInstance, ct);
    }

    public Task<T> GetOrCreateAsync<T>(string tenantId, string resource, string id, int version, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, string cacheInstance = "default", CancellationToken ct = default) =>
        throw new NotSupportedException("RecordDraftStore never calls GetOrCreateAsync.");

    public async Task<bool> TrySetIfAbsentAsync<T>(string tenantId, string resource, string id, int version, T value, TimeSpan ttl, string cacheInstance = "default", CancellationToken ct = default)
    {
        await Task.Yield();
        if (HonourCancellation)
        {
            ct.ThrowIfCancellationRequested();
        }

        var n = BeforeWrite();
        var isClaim = resource == RecordDraftStore.IdempotencyResource;
        if (isClaim && _barrier is { } barrier)
        {
            if (Interlocked.Increment(ref _barrierArrived) >= _barrierParticipants)
            {
                barrier.TrySetResult();
            }

            await barrier.Task;
        }

        var created = await _inner.TrySetIfAbsentAsync(tenantId, resource, id, version, value, ttl, cacheInstance, ct);
        if (created)
        {
            Record(tenantId, resource, id, version, ttl);
            if ((isClaim && _faultNextClaimAfterCommit) || ThrowAfterCommitOnSetNumber == n)
            {
                _faultNextClaimAfterCommit = false;
                throw new InvalidOperationException(ExceptionMessage);
            }
        }
        else if (isClaim)
        {
            Interlocked.Increment(ref _claimLosses);
        }
        else if (resource == RecordDraftStore.LockResource)
        {
            Interlocked.Increment(ref _lockContentions);
        }

        return created;
    }

    public async Task<bool> RemoveIfValueAsync<T>(string tenantId, string resource, string id, int version, T expected, string cacheInstance = "default", CancellationToken ct = default)
    {
        await Task.Yield();
        Touch();
        if (HonourCancellation)
        {
            ct.ThrowIfCancellationRequested();
        }

        if (ThrowOnRemove)
        {
            throw new InvalidOperationException(ExceptionMessage);
        }

        var removed = await _inner.RemoveIfValueAsync(tenantId, resource, id, version, expected, cacheInstance, ct);
        if (removed)
        {
            lock (_gate)
            {
                _live.Remove(Key(tenantId, resource, id, version));
            }
        }

        return removed;
    }

    /// <summary>Removes one entry behind the store's back (an eviction).</summary>
    public Task EvictAsync(string tenantId, string resource, string id) => _inner.RemoveAsync(tenantId, resource, id, RecordDraftStore.CacheVersion);

    /// <summary>Puts an entry under a key behind the store's back (another call's lock or claim).</summary>
    public Task<bool> HoldAsync<T>(string tenantId, string resource, string id, T value) =>
        _inner.TrySetIfAbsentAsync(tenantId, resource, id, RecordDraftStore.CacheVersion, value, TimeSpan.FromMinutes(5));

    public Task ReleaseAsync<T>(string tenantId, string resource, string id, T value) =>
        _inner.RemoveIfValueAsync(tenantId, resource, id, RecordDraftStore.CacheVersion, value);
}

/// <summary>An <see cref="ILogger{T}"/> that keeps every line as text: the message, its structured values and the exception.</summary>
internal sealed class CapturingLog : ILogger<RecordDraftStore>
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyCollection<string> Lines => _lines.ToArray();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var values = state is IEnumerable<KeyValuePair<string, object?>> kv ? string.Join(" ", kv.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
        _lines.Enqueue($"{formatter(state, exception)} | {values} | {exception}");
    }
}
