// spaarkeai-compose-r2 (FR-30, #629) — CAPTURE→RECALL seam test for the durable memory facade.
//
// This is a facade→store ROUND-TRIP over the REAL FakeMemoryItemStore (this repo has NO live-Cosmos CI
// tier — the sibling MemoryWriteCaptureRecallEvalTests uses the same fake). The fake replicates the
// PRODUCTION MemoryItemStore's deterministic upsert-by-(scope, fact.Type, fact.Key) supersession + the
// DataverseFieldMirrorGuard rejection, so this proves the CAPTURE→RECALL logic end-to-end at the
// facade+store CONTRACT level: ComposeMemoryCapture.CaptureRecordInsightsAsync(...) → store.UpsertAsync
// → store.GetForRecordAsync reads the same facts back.
//
// The true through-the-wire Cosmos E2E (capture on Save, then recall) is dev/UAT-verified (compose E2E
// DoD ✅◐ E2E-pending: needs Cosmos) — not runnable in CI without a Cosmos emulator tier. NOTE: the HTTP
// recall route this comment used to name (GET /api/memory/records/sprk_document/{id}) was RETIRED by
// unified-access-control-r2 task 166 (no caller; it authorized a record read with a table privilege), so a
// live recall check reads the memory container directly or goes through in-session chat recall.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Seam.Ai.Memory;

public sealed class ComposeMemoryCaptureRecallTests
{
    private const string Tenant = "tenant-compose-recall-fr30";
    private const string SubjectType = "sprk_document";

    [Fact]
    public async Task Capture_ThenRecall_RoundTripsRecordScopeInsightsThroughTheStore()
    {
        var store = new FakeMemoryItemStore();
        var sut = new ComposeMemoryCapture(store, SavedTexts.AllPass.Check, NullLogger<ComposeMemoryCapture>.Instance);
        var documentId = Guid.NewGuid().ToString();

        var insights = new List<ComposeInsight>
        {
            new("defined-term", "Confidential Information", "information marked confidential by either party",
                MemoryOrigin.AiDerived, Confidence: null, BindingId: "compose-defined-terms", LedgerRef: "compose-defined-terms@t1"),
            new("defined-term", "Effective Date", "the date on which this agreement takes effect",
                MemoryOrigin.User, Confidence: null, BindingId: null, LedgerRef: null),
        };

        // CAPTURE
        var outcome = await sut.CaptureRecordInsightsAsync(
            SubjectType, documentId, insights,
            new ComposeMemoryProvenance { TenantId = Tenant, SessionId = "session-recall-1", CreatedBy = "user-7" },
            CancellationToken.None);

        outcome.Status.Should().Be(ComposeMemoryCaptureStatus.Captured);
        outcome.Count.Should().Be(2);

        // RECALL — read the SAME facts back through the store's Record-scope query.
        var recalled = await store.GetForRecordAsync(SubjectType, documentId, CancellationToken.None);

        recalled.Should().HaveCount(2);
        recalled.Should().OnlyContain(i => i.Scope == MemoryScope.Record && i.SubjectId == documentId);

        var confidential = recalled.Single(i => i.Fact.Key == "Confidential Information");
        confidential.Fact.Value.Should().Be("information marked confidential by either party");
        confidential.Fact.Type.Should().Be(MemoryFactType.KeyFact);
        confidential.Source.Should().Be(MemoryOrigin.AiDerived);
        confidential.BindingId.Should().Be("compose-defined-terms");
        confidential.LedgerRef.Should().Be("compose-defined-terms@t1");
        confidential.SessionId.Should().Be("session-recall-1");
        confidential.TrustLevel.Should().BeNull();               // gate deferred (#629) — carried inert
        confidential.DeletionPolicy.Should().Be("user-erasable"); // Tier-3 (ADR-015)
    }

    [Fact]
    public async Task Capture_RepeatedSameKey_SupersedesRatherThanDuplicates()
    {
        var store = new FakeMemoryItemStore();
        var sut = new ComposeMemoryCapture(store, SavedTexts.AllPass.Check, NullLogger<ComposeMemoryCapture>.Instance);
        var documentId = Guid.NewGuid().ToString();

        static ComposeInsight Term(string value) =>
            new("defined-term", "Governing Law", value, MemoryOrigin.AiDerived, null, null, null);

        await sut.CaptureRecordInsightsAsync(SubjectType, documentId, new[] { Term("Delaware") },
            new ComposeMemoryProvenance { TenantId = Tenant }, CancellationToken.None);
        await sut.CaptureRecordInsightsAsync(SubjectType, documentId, new[] { Term("New York") },
            new ComposeMemoryProvenance { TenantId = Tenant }, CancellationToken.None);

        // Deterministic upsert-by-(scope, Type, Key) supersession — one document, latest value wins.
        var recalled = await store.GetForRecordAsync(SubjectType, documentId, CancellationToken.None);
        recalled.Should().ContainSingle();
        recalled[0].Fact.Value.Should().Be("New York");
    }

    // A capture checks its texts together in one call; a refused one does not drop the others.
    [Fact]
    public async Task Capture_LeavesOutTheRefusedInsight_AndKeepsTheOthers()
    {
        var store = new FakeMemoryItemStore();
        var texts = SavedTexts.Refusing("two");
        var documentId = Guid.NewGuid().ToString();

        var outcome = await new ComposeMemoryCapture(store, texts.Check, NullLogger<ComposeMemoryCapture>.Instance)
            .CaptureRecordInsightsAsync(SubjectType, documentId, [Term("A", "one"), Term("B", "two"), Term("C", "three")],
                new ComposeMemoryProvenance { TenantId = Tenant }, CancellationToken.None);

        outcome.Count.Should().Be(2);
        (await store.GetForRecordAsync(SubjectType, documentId)).Select(i => i.Fact.Key).Should().BeEquivalentTo("A", "C");
        texts.Checked.Should().HaveCount(5, "one check of all three, one of each, one of the two that are left");
        texts.Checked[^1].Should().ContainAll("one", "three").And.NotContain("two");
    }

    // What is saved is read together later, so it has to pass together.
    [Theory]
    [InlineData("one", "two", "three", 4)] // each passes alone, the three together do not
    [InlineData("one", "REFUSED", "two", 5)] // one is refused alone, and the other two together
    public async Task Capture_StoresNothing_WhenWhatIsLeftIsRefusedTogether(string a, string b, string c, int checks)
    {
        var store = new FakeMemoryItemStore();
        var texts = SavedTexts.RefusingWhen(text =>
            text.Contains("REFUSED", StringComparison.Ordinal)
            || (text.Contains("one", StringComparison.Ordinal) && text.Contains("two", StringComparison.Ordinal)));

        var outcome = await new ComposeMemoryCapture(store, texts.Check, NullLogger<ComposeMemoryCapture>.Instance)
            .CaptureRecordInsightsAsync(SubjectType, Guid.NewGuid().ToString(), [Term("A", a), Term("B", b), Term("C", c)],
                new ComposeMemoryProvenance { TenantId = Tenant }, CancellationToken.None);

        outcome.Count.Should().Be(0);
        store.All.Should().BeEmpty();
        texts.Checked.Should().HaveCount(checks);
    }

    // The person's save waits for the capture: a check that does not end is given up, and the save goes on.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Capture_GivesUpACheckThatDoesNotEnd(bool onlyTheSingleOnes)
    {
        var store = new FakeMemoryItemStore();
        var texts = SavedTexts.NeverEnding(text => !onlyTheSingleOnes || !text.Contains("Two", StringComparison.Ordinal));

        var capture = new ComposeMemoryCapture(store, texts.Check, NullLogger<ComposeMemoryCapture>.Instance)
            .CaptureRecordInsightsAsync(SubjectType, Guid.NewGuid().ToString(), [Term("A", "one"), Term("Two", "two")],
                new ComposeMemoryProvenance { TenantId = Tenant }, CancellationToken.None);

        (await capture.WaitAsync(TimeSpan.FromSeconds(30))).Count.Should().Be(0);
        store.All.Should().BeEmpty();
    }

    [Fact]
    public async Task Capture_ChecksAllInsightsInOneCall_WhenNoneIsRefused()
    {
        var store = new FakeMemoryItemStore();
        var texts = SavedTexts.AllPass;

        await new ComposeMemoryCapture(store, texts.Check, NullLogger<ComposeMemoryCapture>.Instance)
            .CaptureRecordInsightsAsync(SubjectType, Guid.NewGuid().ToString(), [Term("A", "one"), Term("B", "two")],
                new ComposeMemoryProvenance { TenantId = Tenant }, CancellationToken.None);

        texts.Checked.Should().ContainSingle().Which.Should().ContainAll("A", "one", "B", "two");
        store.All.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("not in full")]
    [InlineData("no answer")]
    public async Task Capture_StoresNothing_WhenTheCheckGaveNoFullAnswer(string answer)
    {
        var store = new FakeMemoryItemStore();

        var outcome = await new ComposeMemoryCapture(store, SavedTexts.Answering(answer).Check, NullLogger<ComposeMemoryCapture>.Instance)
            .CaptureRecordInsightsAsync(SubjectType, Guid.NewGuid().ToString(), [Term("A", "one")],
                new ComposeMemoryProvenance { TenantId = Tenant }, CancellationToken.None);

        outcome.Count.Should().Be(0);
        store.All.Should().BeEmpty();
    }

    private static ComposeInsight Term(string key, string value) =>
        new("defined-term", key, value, MemoryOrigin.AiDerived, null, null, null);
}
