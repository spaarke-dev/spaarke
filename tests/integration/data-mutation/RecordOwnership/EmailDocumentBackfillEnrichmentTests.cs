// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 2C2 (spa-r4 items b and c; the POML's escalation trigger) — the manual
//     run's report enrichment: whether the records a backfill would file documents to have an external path, are Restricted, or
//     resolve to a secure container other than the drive the file sits in. Dataverse reads only, one read per record per run.
//
// The REAL enrichment over delegate sources (the Dataverse reads are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentBackfillEnrichmentTests
{
    private static readonly Guid Matter = Guid.Parse("15415415-0000-4000-8000-0000000c0001");
    private static readonly Guid OtherMatter = Guid.Parse("15415415-0000-4000-8000-0000000c0002");
    private static readonly Guid ServiceRequest = Guid.Parse("15415415-0000-4000-8000-0000000c0003");
    private static readonly Guid Requester = Guid.Parse("15415415-0000-4000-8000-0000000c0004");
    private static readonly Guid Doc1 = Guid.Parse("15415415-0000-4000-8000-0000000c0011");
    private static readonly Guid Doc2 = Guid.Parse("15415415-0000-4000-8000-0000000c0012");
    private static readonly Guid Invoice = Guid.Parse("15415415-0000-4000-8000-0000000c0005");

    private sealed class Reads
    {
        public HashSet<Guid> MattersWithGrant { get; } = [];

        public Dictionary<Guid, Guid?> RequesterOf { get; } = new();

        public HashSet<Guid> ContactsWithGrant { get; } = [];

        public Dictionary<Guid, int?> Access { get; } = new();

        public Dictionary<Guid, ContainerDecision> Containers { get; } = new();

        public HashSet<Guid> Throwing { get; } = [];

        public List<string> Calls { get; } = [];

        public EmailDocumentEnrichmentSources Sources => new(
            (root, id, _) =>
            {
                Calls.Add($"grant {root} {id}");
                if (Throwing.Contains(id))
                    throw new InvalidOperationException("Test: a read failed.");
                return Task.FromResult(MattersWithGrant.Contains(id));
            },
            (id, _) =>
            {
                Calls.Add($"requester {id}");
                if (Throwing.Contains(id))
                    throw new InvalidOperationException("Test: a read failed.");
                return Task.FromResult(RequesterOf.GetValueOrDefault(id));
            },
            (contact, _) =>
            {
                Calls.Add($"contact {contact}");
                if (Throwing.Contains(contact))
                    throw new InvalidOperationException("Test: a read failed.");
                return Task.FromResult(ContactsWithGrant.Contains(contact));
            },
            (table, id, _) =>
            {
                Calls.Add($"container {table} {id}");
                if (Throwing.Contains(id))
                    throw new InvalidOperationException("Test: a read failed.");
                return Task.FromResult(Containers[id]);
            },
            (table, id, _) =>
            {
                Calls.Add($"access {table} {id}");
                if (Throwing.Contains(id))
                    throw new InvalidOperationException("Test: a read failed.");
                return Task.FromResult(Access.GetValueOrDefault(id));
            });
    }

    private static EmailDocumentBackfillFact Fact(
        Guid id, BackfillDocumentOutcome outcome, string? drive, string table, Guid record, params string[] columns) => new(
        id, EmailDocumentClass.Archive, outcome, IsEml: true, table, record, columns.FirstOrDefault(),
        columns, SetsRelatedServiceRequest: columns.Contains("sprk_relatedservicerequest"), drive, BackfillOwnerChange.Unknown);

    private static EmailDocumentBackfillResult Result(
        IReadOnlyList<BackfillTargetRecord> targets, params EmailDocumentBackfillFact[] documents) => new()
        {
            CommunicationId = Guid.NewGuid(),
            Targets = targets,
            Documents = documents,
        };

    private static EmailDocumentBackfillEnrichment Enrichment(Reads reads) =>
        new(reads.Sources, NullLogger<EmailDocumentBackfillEnrichment>.Instance);

    private static BackfillTargetRecord MatterTarget => new("sprk_matter", "sprk_matter", Matter);

    [Fact]
    public async Task AMatterWithAnActiveGrant_IsAnExternalPath_AndOnlyFilledOrReshapedDocumentsAreEnriched()
    {
        var reads = new Reads();
        reads.MattersWithGrant.Add(Matter);
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        var result = Result([MatterTarget],
            Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-a", "sprk_matter", Matter, "sprk_matter"),
            Fact(Doc2, BackfillDocumentOutcome.LeftFiled, "drive-a", "sprk_matter", Matter));

        var enriched = await Enrichment(reads).EnrichAsync(result, CancellationToken.None);

        enriched.Keys.Should().Equal(Doc1);
        enriched[Doc1].External.Should().BeTrue();
        enriched[Doc1].ExternalColumns.Should().Equal("sprk_matter");
        enriched[Doc1].RestrictedTarget.Should().BeFalse();
        enriched[Doc1].Container.Should().Be(DocumentContainerFinding.Stays);
    }

    [Fact]
    public async Task AMatterWithNoGrant_IsNotExternal()
    {
        var reads = new Reads();
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        var result = Result([MatterTarget], Fact(Doc1, BackfillDocumentOutcome.Filled, "drive-a", "sprk_matter", Matter, "sprk_matter"));

        var enriched = await Enrichment(reads).EnrichAsync(result, CancellationToken.None);

        enriched[Doc1].External.Should().BeFalse();
        enriched[Doc1].ExternalColumns.Should().BeEmpty();
    }

    [Fact]
    public async Task ARelatedColumnToAGrantedRoot_CountsToo_NotOnlyTheGoverningRecord()
    {
        // Governing: an invoice (no grant root). Related matter column: a matter with an active grant.
        var reads = new Reads();
        reads.MattersWithGrant.Add(Matter);
        reads.Containers[Invoice] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        var targets = new BackfillTargetRecord[]
        {
            new("sprk_invoice", "sprk_invoice", Invoice),
            new("sprk_relatedmatter", "sprk_matter", Matter),
        };
        var result = Result(targets,
            Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-a", "sprk_invoice", Invoice, "sprk_invoice", "sprk_relatedmatter"));

        var enriched = await Enrichment(reads).EnrichAsync(result, CancellationToken.None);

        enriched[Doc1].External.Should().BeTrue();
        enriched[Doc1].ExternalColumns.Should().Equal("sprk_relatedmatter");
    }

    [Fact]
    public async Task AServiceRequestWhoseRequesterHoldsAGrant_IsExternal_AndTheRequesterIsReadOncePerRun()
    {
        var reads = new Reads();
        reads.RequesterOf[ServiceRequest] = Requester;
        reads.ContactsWithGrant.Add(Requester);
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        reads.Containers[ServiceRequest] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        var targets = new BackfillTargetRecord[]
        {
            MatterTarget,
            new("sprk_relatedservicerequest", "sprk_servicerequest", ServiceRequest),
        };
        var result = Result(targets,
            Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-a", "sprk_matter", Matter, "sprk_matter", "sprk_relatedservicerequest"),
            Fact(Doc2, BackfillDocumentOutcome.WouldFill, "drive-a", "sprk_matter", Matter, "sprk_matter", "sprk_relatedservicerequest"));

        var enriched = await Enrichment(reads).EnrichAsync(result, CancellationToken.None);

        enriched[Doc1].ExternalColumns.Should().Equal("sprk_relatedservicerequest");
        enriched[Doc2].External.Should().BeTrue();
        reads.Calls.Count(c => c.StartsWith("requester", StringComparison.Ordinal)).Should().Be(1, "cached per record within a run");
        reads.Calls.Count(c => c.StartsWith("contact", StringComparison.Ordinal)).Should().Be(1, "cached per contact within a run");
        reads.Calls.Count(c => c.StartsWith("grant", StringComparison.Ordinal)).Should().Be(1, "the matter is read once for two documents");
    }

    [Fact]
    public async Task AServiceRequestWithNoRequester_OrARequesterWithNoGrant_IsNotExternal()
    {
        var reads = new Reads();
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        reads.Containers[ServiceRequest] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        var targets = new BackfillTargetRecord[] { MatterTarget, new("sprk_relatedservicerequest", "sprk_servicerequest", ServiceRequest) };
        var documents = new[]
        {
            Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-a", "sprk_matter", Matter, "sprk_matter", "sprk_relatedservicerequest"),
        };

        reads.RequesterOf[ServiceRequest] = null;
        (await Enrichment(reads).EnrichAsync(Result(targets, documents), CancellationToken.None))[Doc1].External.Should().BeFalse();

        reads.RequesterOf[ServiceRequest] = Requester;
        (await Enrichment(reads).EnrichAsync(Result(targets, documents), CancellationToken.None))[Doc1].External.Should().BeFalse(
            "a contact with no active grant is not external");
    }

    [Fact]
    public async Task ARecordThatCannotBeRead_IsReportedNotKnown_NeverAsNone()
    {
        var reads = new Reads();
        reads.Throwing.Add(Matter);
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        var result = Result([MatterTarget], Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-a", "sprk_matter", Matter, "sprk_matter"));

        var enriched = await Enrichment(reads).EnrichAsync(result, CancellationToken.None);

        enriched[Doc1].External.Should().BeNull();
        enriched[Doc1].RestrictedTarget.Should().BeNull();
        enriched[Doc1].Container.Should().Be(DocumentContainerFinding.Undecided);
    }

    [Fact]
    public async Task ARestrictedTarget_IsCountedAsInformation_AStandardOneIsNot()
    {
        var reads = new Reads();
        reads.Access[Matter] = InheritedAccessPermission.Restricted;
        reads.Access[OtherMatter] = InheritedAccessPermission.Standard;
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        reads.Containers[OtherMatter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a");
        var restricted = Result([MatterTarget], Fact(Doc1, BackfillDocumentOutcome.Filled, "drive-a", "sprk_matter", Matter, "sprk_matter"));
        var standard = Result([new BackfillTargetRecord("sprk_matter", "sprk_matter", OtherMatter)],
            Fact(Doc2, BackfillDocumentOutcome.Filled, "drive-a", "sprk_matter", OtherMatter, "sprk_matter"));

        var enrichment = Enrichment(reads);
        (await enrichment.EnrichAsync(restricted, CancellationToken.None))[Doc1].RestrictedTarget.Should().BeTrue();
        (await enrichment.EnrichAsync(standard, CancellationToken.None))[Doc2].RestrictedTarget.Should().BeFalse();
    }

    [Fact]
    public async Task ASecureTargetContainerOtherThanTheCurrentDrive_IsCrossSecure_ASameDriveStays_ANonSecureOtherRelocates()
    {
        var reads = new Reads();
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, "drive-secure");
        reads.Containers[OtherMatter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-bu");
        var secure = Result([MatterTarget], Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-shared", "sprk_matter", Matter, "sprk_matter"));
        var sameDrive = Result([MatterTarget], Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-secure", "sprk_matter", Matter, "sprk_matter"));
        var other = Result([new BackfillTargetRecord("sprk_matter", "sprk_matter", OtherMatter)],
            Fact(Doc2, BackfillDocumentOutcome.WouldFill, "drive-shared", "sprk_matter", OtherMatter, "sprk_matter"));

        var enrichment = Enrichment(reads);
        (await enrichment.EnrichAsync(secure, CancellationToken.None))[Doc1].Container.Should().Be(DocumentContainerFinding.RelocatesToSecure);
        (await enrichment.EnrichAsync(sameDrive, CancellationToken.None))[Doc1].Container.Should().Be(DocumentContainerFinding.Stays);
        (await enrichment.EnrichAsync(other, CancellationToken.None))[Doc2].Container.Should().Be(DocumentContainerFinding.Relocates);
    }

    [Fact]
    public async Task ASecureSecondaryRecord_WinsOverANonSecureGoverningOne()
    {
        var reads = new Reads();
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-bu");
        reads.Containers[OtherMatter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, "drive-secure");
        var targets = new BackfillTargetRecord[]
        {
            MatterTarget,
            new("sprk_relatedmatter", "sprk_matter", OtherMatter),
        };
        var result = Result(targets,
            Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-bu", "sprk_matter", Matter, "sprk_matter", "sprk_relatedmatter"));

        var enriched = await Enrichment(reads).EnrichAsync(result, CancellationToken.None);

        enriched[Doc1].Container.Should().Be(DocumentContainerFinding.RelocatesToSecure);
    }

    [Fact]
    public async Task TwoDifferentSecureContainers_ARefusal_OrNoContainer_AreUndecided_NeverGuessed()
    {
        var reads = new Reads();
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, "drive-s1");
        reads.Containers[OtherMatter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, "drive-s2");
        var two = Result(
            [MatterTarget, new BackfillTargetRecord("sprk_relatedmatter", "sprk_matter", OtherMatter)],
            Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-x", "sprk_matter", Matter, "sprk_matter", "sprk_relatedmatter"));
        (await Enrichment(reads).EnrichAsync(two, CancellationToken.None))[Doc1].Container.Should().Be(DocumentContainerFinding.Undecided);

        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.FailClosed, null);
        var refused = Result([MatterTarget], Fact(Doc1, BackfillDocumentOutcome.WouldFill, "drive-x", "sprk_matter", Matter, "sprk_matter"));
        (await Enrichment(reads).EnrichAsync(refused, CancellationToken.None))[Doc1].Container.Should().Be(DocumentContainerFinding.Undecided);

        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.Unresolved, null);
        (await Enrichment(reads).EnrichAsync(refused, CancellationToken.None))[Doc1].Container.Should().Be(DocumentContainerFinding.Undecided);
    }

    [Fact]
    public async Task ADocumentWithNoDrive_HasNoFileToMove()
    {
        var reads = new Reads();
        reads.Containers[Matter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, "drive-secure");
        var result = Result([MatterTarget], Fact(Doc1, BackfillDocumentOutcome.WouldFill, null, "sprk_matter", Matter, "sprk_matter"));

        var enriched = await Enrichment(reads).EnrichAsync(result, CancellationToken.None);

        enriched[Doc1].Container.Should().Be(DocumentContainerFinding.NoFile);
    }

    [Fact]
    public async Task Round6_Item3_PendingOnRestricted_CountsADocumentOnARestrictedRecord_AndAnUnreadableAnswerAsNotKnown()
    {
        // Round 6 item 3 (uac-r2): Doc1 is filed to a Restricted matter (and an ordinary one); Doc2 only to the ordinary one; a third
        // to a record whose answer could not be read (null), never counted as Restricted, never dropped. Each record is asked once.
        var doc3 = Guid.NewGuid();
        var unreadable = Guid.NewGuid();
        var asked = new List<Guid>();
        var filing = new Dictionary<Guid, IReadOnlySet<(string Table, Guid Id)>>
        {
            [Doc1] = new HashSet<(string, Guid)> { ("sprk_matter", Matter), ("sprk_matter", OtherMatter) },
            [Doc2] = new HashSet<(string, Guid)> { ("sprk_matter", OtherMatter) },
            [doc3] = new HashSet<(string, Guid)> { ("sprk_matter", OtherMatter), ("sprk_project", unreadable) },
        };
        var sources = new Reads().Sources with
        {
            FiledRecordsOfDocument = (document, _) => Task.FromResult(filing[document]),
            EffectivelyRestricted = (_, id, _) =>
            {
                asked.Add(id);
                return Task.FromResult<bool?>(id == Matter ? true : id == unreadable ? null : false);
            },
        };
        var enrichment = new EmailDocumentBackfillEnrichment(sources, NullLogger<EmailDocumentBackfillEnrichment>.Instance);

        var count = await enrichment.PendingOnRestrictedAsync([Doc1, Doc2, doc3], CancellationToken.None);

        count.Should().Be(new PendingOnRestrictedCount(1, 1));
        asked.Should().OnlyHaveUniqueItems("one read per record per run");
    }

    [Fact]
    public async Task Round6_Item3_PendingOnRestricted_WithoutItsReads_CountsEveryPendingDocumentAsNotKnown()
    {
        var count = await Enrichment(new Reads()).PendingOnRestrictedAsync([Doc1, Doc2], CancellationToken.None);

        count.Should().Be(new PendingOnRestrictedCount(0, 2), "never dropped");
    }
}
