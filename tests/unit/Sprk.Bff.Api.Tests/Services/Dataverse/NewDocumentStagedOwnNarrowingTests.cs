// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: unit (module-boundary doubles only, ADR-038 §4)
//   - Justification: spaarkeai-word-add-in-r1 #3880 (uac-r2 request on the shared fix b60773984f) — the new-document Access
//     Permission decision (CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync) takes an own narrowing the server
//     staged on the create payload, with its record, as the row's stored record: an own Restricted equal to what the parent
//     gives is recorded as its own and stays the floor when the parent loosens (round 87). A value with no own narrowing still
//     follows its parent, and rows already stored are not rewritten by it.
//
// The REAL CoreAncestorResolver over an in-memory Dataverse (the module boundary); every update it makes is recorded.

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Dataverse;

public sealed class NewDocumentStagedOwnNarrowingTests
{
    private const int Standard = InheritedAccessPermission.Standard;
    private const int Restricted = InheritedAccessPermission.Restricted;
    private const string Document = "sprk_document";

    private static readonly Guid MatterId = Guid.Parse("38803880-0000-4000-8000-00000000d001");
    private static readonly Guid DocumentId = Guid.Parse("38803880-0000-4000-8000-00000000d101");
    private static readonly Guid ExistingId = Guid.Parse("38803880-0000-4000-8000-00000000d102");

    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = new();
    private readonly List<(string Table, Guid Id, Dictionary<string, object> Fields)> _updates = new();
    private readonly CoreAncestorResolver _resolver;

    public NewDocumentStagedOwnNarrowingTests()
    {
        _rows[("sprk_matter", MatterId)] = new Entity("sprk_matter", MatterId)
        {
            [InheritedAccessPermission.Column] = new OptionSetValue(Restricted),
        };

        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Loose);
        dataverse.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) =>
                _rows.TryGetValue((table, id), out var row) ? Copy(row) : new Entity(table, id));
        dataverse.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                var wanted = query.Criteria.Conditions
                    .Where(c => c.AttributeName == query.EntityName + "id")
                    .SelectMany(c => c.Values.OfType<Guid>())
                    .ToHashSet();
                return new EntityCollection(_rows
                    .Where(r => r.Key.Table == query.EntityName && wanted.Contains(r.Key.Id))
                    .Select(r => Copy(r.Value)).ToList());
            });
        dataverse.Setup(s => s.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Callback((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _updates.Add((table, id, new Dictionary<string, object>(fields)));
                foreach (var (column, value) in fields)
                    _rows[(table, id)][column] = value;
            })
            .Returns(Task.CompletedTask);

        _resolver = new CoreAncestorResolver(
            dataverse.Object,
            CoreAncestorResolverFixtures.ProbeReturning(
            [
                .. CoreAncestorResolverFixtures.AllRootColumns,
                InheritedAccessPermission.Column,
                AccessInheritance.Column,
            ]),
            NullLogger<CoreAncestorResolver>.Instance);
    }

    // ── (1) must fire: an own Restricted equal to the parent's value is recorded as its own and is the floor ─────────────

    [Fact]
    public async Task ADocumentCreatedWithAnOwnRestricted_UnderARestrictedParent_StaysRestricted_WhenTheParentLoosens()
    {
        await CreateAsync(DocumentId, ownRestricted: true);
        var (record, _) = AccessInheritance.Parse(_rows[(Document, DocumentId)].GetAttributeValue<string>(AccessInheritance.Column));
        record!.OwnPermission.Should().Be(Restricted, "the staged own narrowing is the decision's stored record");

        await LoosenTheParentAndRefreshAsync(DocumentId);

        StoredValue(DocumentId).Should().Be(Restricted, "its own Restricted is the floor");
    }

    // ── (2) control: no own value, so the inherited value follows the parent ─────────────────────────────────────────────

    [Fact]
    public async Task Control_ADocumentCreatedWithNoOwnValue_UnderARestrictedParent_FollowsItToStandard()
    {
        await CreateAsync(DocumentId, ownRestricted: false);
        StoredValue(DocumentId).Should().Be(Restricted, "inherited from the Restricted parent");
        var (record, _) = AccessInheritance.Parse(_rows[(Document, DocumentId)].GetAttributeValue<string>(AccessInheritance.Column));
        record!.OwnPermission.Should().BeNull();

        await LoosenTheParentAndRefreshAsync(DocumentId);

        StoredValue(DocumentId).Should().Be(Standard);
    }

    // ── (4) must not fire: a row already stored with an inherited record (no own narrowing) is not rewritten ─────────────

    [Fact]
    public async Task AnExistingRowWithAnInheritedRecord_IsNotRewritten_ByTheRefreshOrByAnotherDocumentsCreate()
    {
        // The row as the create stored it before the fix: Restricted with an inherited record (ownPermission null).
        await CreateAsync(ExistingId, ownRestricted: false);
        var storedRecord = _rows[(Document, ExistingId)].GetAttributeValue<string>(AccessInheritance.Column);
        AccessInheritance.Parse(storedRecord).Value!.OwnPermission.Should().BeNull();

        await _resolver.RefreshInheritedAccessPermissionAsync(Document, ExistingId, CancellationToken.None);
        await CreateAsync(DocumentId, ownRestricted: true);

        _updates.Should().BeEmpty("the parent did not change, and nothing re-decides an existing row's record");
        _rows[(Document, ExistingId)].GetAttributeValue<string>(AccessInheritance.Column).Should().Be(storedRecord);
        StoredValue(ExistingId).Should().Be(Restricted);
    }

    /// <summary>The create decision for a document filed to the matter, and the row as the one create would store it.</summary>
    private async Task CreateAsync(Guid id, bool ownRestricted)
    {
        var fields = new Dictionary<string, object> { ["sprk_matter"] = new EntityReference("sprk_matter", MatterId) };
        if (ownRestricted)
        {
            // As CommunicationService.StageEmbeddedAttachmentNarrowing stages it.
            fields[InheritedAccessPermission.Column] = new OptionSetValue(Restricted);
            fields[AccessInheritance.Column] = AccessInheritance.OwnNarrowing(Restricted).Serialize();
        }

        var decided = await _resolver.DecideNewDocumentAccessPermissionAsync(
            Document, fields, ownRestricted ? Restricted : null, CancellationToken.None);
        decided.Target.Should().Be(Restricted);

        var row = new Entity(Document, id);
        foreach (var (column, value) in fields)
            row[column] = value;
        if (decided.Write is { } write)
            row[InheritedAccessPermission.Column] = new OptionSetValue(write);
        if (decided.Record is { } record)
            row[AccessInheritance.Column] = record;
        _rows[(Document, id)] = row;
    }

    private async Task LoosenTheParentAndRefreshAsync(Guid id)
    {
        _rows[("sprk_matter", MatterId)][InheritedAccessPermission.Column] = new OptionSetValue(Standard);
        await _resolver.RefreshInheritedAccessPermissionAsync(Document, id, CancellationToken.None);
    }

    private int? StoredValue(Guid id) => _rows[(Document, id)].GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;

    private static Entity Copy(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
            copy[attribute.Key] = attribute.Value;
        return copy;
    }
}
