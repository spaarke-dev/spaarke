// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154, uac-r2 gate round 2 on 9499d6d1ae — "follows C" reads every filing link
//     of a document, not only the columns the mapping owns (F-1).
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorGateRound2Tests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>An email document of C filed to the old matter AND to a record of another kind.</summary>
    private static readonly Guid AlsoElsewhere = Guid.Parse("15415415-0000-4000-8000-000000000401");

    private static readonly Guid OtherRecord = Guid.Parse("15415415-0000-4000-8000-000000000402");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // F-1: every filing link counts
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, string, bool> OtherFilingLinks => new()
    {
        { "sprk_relatedagreement", "sprk_agreement", true },
        { "sprk_relatedagreement", "sprk_agreement", false },
        { "sprk_relatedtodo", "sprk_todo", true },
        { "sprk_relatedtodo", "sprk_todo", false },
        { "sprk_canonicaldocument", "sprk_document", true },
        { "sprk_canonicaldocument", "sprk_document", false },
    };

    [Theory]
    [MemberData(nameof(OtherFilingLinks))]
    public async Task ADocumentAlsoFiledThroughALinkTheMappingDoesNotOwn_DoesNotFollow_AndIsNeverWritten(
        string column, string table, bool byAPerson)
    {
        // F-1: D is filed to matter A and to G (an agreement, a to-do, or its canonical document). C moves A → B. G is not a record
        // C was filed to before the move, so D was filed on its own: it keeps A and G, with no write.
        var world = new EmailFilingMirrorWorld().StandardDocuments();
        world.Document(AlsoElsewhere,
            ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(OldMatter)),
            (column, new EntityReference(table, OtherRecord)));
        var version = world.Directory.Version("sprk_document", AlsoElsewhere);

        var answer = await world.RefileAsync(MoveTo(NewMatter, byAPerson ? world.Caller(ReadAndAppendTo) : null));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.EmailDocumentsFiledOnTheirOwn.Should().Equal(AlsoElsewhere);
        Held(world.Row(AlsoElsewhere), "sprk_matter").Should().Be(OldMatter);
        Held(world.Row(AlsoElsewhere), column).Should().Be(OtherRecord);
        world.Directory.Version("sprk_document", AlsoElsewhere).Should().Be(version, "no write of any kind reaches the document");
        world.DocumentWrites.Should().NotContain(w => w.Id == AlsoElsewhere);
        foreach (var document in EmailDocuments)
            Held(world.Row(document), "sprk_matter").Should().Be(NewMatter, "the documents that follow C still move");

        // The link is read with the documents (the world answers every column; Dataverse answers only those asked for).
        world.AppOnly.Invocations
            .Where(i => i.Method.Name == "RetrieveMultipleAsync")
            .Select(i => (QueryExpression)i.Arguments[0])
            .Where(q => q.EntityName == "sprk_document" && !q.ColumnSet.AllColumns
                        && q.Criteria.Conditions.Any(c => c.AttributeName is "sprk_relatedcommunication" or "sprk_parentdocument"))
            .Should().NotBeEmpty()
            .And.OnlyContain(q => q.ColumnSet.Columns.Contains(column));
    }
}
