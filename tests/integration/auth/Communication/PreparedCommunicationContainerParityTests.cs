using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// messaging-communication-app-r4 task 005 (FR-09 rule (a), unified-access-control-r2 decision 2026-12-08, option A): the
/// Message pre-flight decides the message's destination container over the PREPARED (unsaved) <c>sprk_communication</c> row
/// (<see cref="CommunicationContainerResolver.ResolvePreparedContainerAsync"/>), and the materializer later decides it over the
/// SAVED row (<see cref="CommunicationContainerResolver.ResolveContainerAsync"/>). This pins that the two are one decision: for
/// every link the communication's <see cref="RecordContainerResolver.ChildAncestorLinks"/> entry walks — each followed root link,
/// each intermediate link and the polymorphic pair — the same values on a prepared row and on a saved row give the same answer
/// (the secure container, the archive fallback, or the same refusal).
/// </summary>
/// <remarks>
/// <para>Real: <see cref="RecordContainerResolver"/> and <see cref="CommunicationContainerResolver"/>. Doubled at the two seams the
/// resolver reads through: <see cref="ISecurableEntityRegistry"/> (classified by <see cref="TestEntityCatalog"/>) and
/// <see cref="IGenericEntityService"/> (a dictionary world that, like Dataverse, returns only the requested columns of a row and
/// faults on a row that does not exist).</para>
/// <para>The link list is read from the production table on every run, so a link added to the communication's entry is covered
/// without editing this file. A test that fails here means the prepared-row entry and the row-keyed entry disagree: rule (a)
/// would then compare a source against a container the materializer does not write to.</para>
/// </remarks>
public class PreparedCommunicationContainerParityTests
{
    private const string Communication = "sprk_communication";
    private const string ArchiveContainer = "b!archive-container";
    private const string SecureMatterContainer = "b!secure-matter-container";
    private const string SecureProjectContainer = "b!secure-project-container";

    private static readonly Guid SavedCommunicationId = Guid.Parse("c0000000-0000-4000-8000-000000000005");
    private static readonly Guid SecureMatter = Guid.Parse("a0000000-0000-4000-8000-000000000005");
    private static readonly Guid SecureProject = Guid.Parse("a1000000-0000-4000-8000-000000000005");
    private static readonly Guid PlainMatter = Guid.Parse("a2000000-0000-4000-8000-000000000005");
    private static readonly Guid MissingRecord = Guid.Parse("a3000000-0000-4000-8000-000000000005");
    private static readonly Guid RecordTypeRef = Guid.Parse("a4000000-0000-4000-8000-000000000005");

    private static readonly IReadOnlySet<string> Securable =
        new HashSet<string>(StringComparer.Ordinal) { "sprk_project", "sprk_matter", "sprk_workassignment", "sprk_invoice" };

    private static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal)
    {
        "sprk_project", "sprk_matter", "sprk_workassignment", "sprk_invoice", "sprk_servicerequest", "sprk_event",
        "sprk_analysis", "sprk_budget", "sprk_reportcard", "sprk_communication", "sprk_recordtype_ref", "businessunit",
        "contact", "account", "sprk_organization", "sprk_document", "sprk_todo", "sprk_agreement",
    };

    /// <summary>One shape of the communication row: the link values it carries, and a name for the failure message.</summary>
    public sealed record Shape(string Name, IReadOnlyDictionary<string, object> Links)
    {
        public override string ToString() => Name;
    }

    /// <summary>
    /// Every link column of the communication's <see cref="RecordContainerResolver.ChildAncestorLinks"/> entry (read from the
    /// production table), each in every state the decision distinguishes: a secure record, a non-secure record, a record that does
    /// not exist; plus the polymorphic pair, a row naming two different secure roots, and a row naming nothing.
    /// </summary>
    public static TheoryData<Shape> Shapes()
    {
        var links = RecordContainerResolver.ChildAncestorLinks.For(Communication)!;
        var data = new TheoryData<Shape>();

        foreach (var (target, column) in links.FollowedLinks)
        {
            var secure = target == "sprk_project" ? SecureProject : target == "sprk_matter" ? SecureMatter : SecureWorkAssignment;
            data.Add(new Shape($"{column} -> secure {target}", Links((column, new EntityReference(target, secure)))));
            data.Add(new Shape($"{column} -> non-secure {target}", Links((column, new EntityReference(target, PlainRecordOf(target))))));
            data.Add(new Shape($"{column} -> missing {target}", Links((column, new EntityReference(target, MissingRecord)))));
        }

        foreach (var (column, target) in links.IntermediateColumns)
        {
            var intermediate = IntermediateOf(target);
            // Filed under the intermediate, with (and without) the copy of its root the communication engine stamps.
            data.Add(new Shape($"{column} -> {target} under the secure matter, copy carried", Links(
                (column, new EntityReference(target, intermediate)),
                ("sprk_regardingmatter", new EntityReference("sprk_matter", SecureMatter)))));
            data.Add(new Shape($"{column} -> {target} under the secure matter, no copy", Links(
                (column, new EntityReference(target, intermediate)))));
            data.Add(new Shape($"{column} -> missing {target}", Links((column, new EntityReference(target, MissingRecord)))));
        }

        // The polymorphic pair alone naming the secure matter (task 155 f3).
        data.Add(new Shape("the polymorphic pair -> secure matter", Links(
            ("sprk_regardingrecordid", SecureMatter.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", RecordTypeRef)))));

        // Two DIFFERENT secure roots: ambiguous on both.
        data.Add(new Shape("two different secure roots", Links(
            ("sprk_regardingmatter", new EntityReference("sprk_matter", SecureMatter)),
            ("sprk_regardingproject", new EntityReference("sprk_project", SecureProject)))));

        // Nothing named: the archive fallback.
        data.Add(new Shape("no link", Links()));
        return data;
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task ResolvePreparedContainerAsync_TheSameLinksAsASavedRow_GiveTheSameAnswer(Shape shape)
    {
        var resolver = Resolver(shape, out var preparedRow);

        var saved = await AnswerAsync(() => resolver.ResolveContainerAsync(SavedCommunicationId, ArchiveContainer));
        var prepared = await AnswerAsync(() => resolver.ResolvePreparedContainerAsync(preparedRow, ArchiveContainer));

        prepared.Should().Be(saved, $"the prepared row and the saved row carry the same links ({shape.Name})");
    }

    /// <summary>
    /// The fixed fallback is the caller's, never a business unit's, on both entries: with no archive configured and nothing secure
    /// the answer is "no container" on both.
    /// </summary>
    [Fact]
    public async Task ResolvePreparedContainerAsync_WithNoArchiveConfiguredAndNothingSecure_IsNoContainer_AsForTheSavedRow()
    {
        var shape = new Shape("non-secure matter, no archive", Links(("sprk_regardingmatter", new EntityReference("sprk_matter", PlainMatter))));
        var resolver = Resolver(shape, out var preparedRow);

        var saved = await AnswerAsync(() => resolver.ResolveContainerAsync(SavedCommunicationId, archiveContainerId: null));
        var prepared = await AnswerAsync(() => resolver.ResolvePreparedContainerAsync(preparedRow, archiveContainerId: null));

        saved.Should().Be(new Answer(null, null, null));
        prepared.Should().Be(saved);
    }

    /// <summary>
    /// A communication filed under an intermediate whose stored copy of the root (here: a non-secure matter) differs from the
    /// intermediate's live root (the secure matter) is STALE. The saved row refuses (409) and enqueues itself for re-stamping; the
    /// prepared row refuses with the same code but has no id to re-stamp, so nothing is enqueued for
    /// (<c>sprk_communication</c>, <see cref="Guid.Empty"/>).
    /// </summary>
    [Fact]
    public async Task ResolvePreparedContainerAsync_WithAStaleCopyOfTheRoot_RefusesLikeASavedRow_AndEnqueuesNothingForTheUnsavedRow()
    {
        var links = RecordContainerResolver.ChildAncestorLinks.For(Communication)!;
        var (column, target) = links.IntermediateColumns.First();
        var shape = new Shape($"{column} -> {target} with a stale copy", Links(
            (column, new EntityReference(target, IntermediateOf(target))),
            ("sprk_regardingmatter", new EntityReference("sprk_matter", PlainMatter))));

        var savedQueue = new RecordingRestampQueue();
        var savedResolver = Resolver(shape, out _, savedQueue);
        var saved = await AnswerAsync(() => savedResolver.ResolveContainerAsync(SavedCommunicationId, ArchiveContainer));

        var preparedQueue = new RecordingRestampQueue();
        var preparedResolver = Resolver(shape, out var preparedRow, preparedQueue);
        var prepared = await AnswerAsync(() => preparedResolver.ResolvePreparedContainerAsync(preparedRow, ArchiveContainer));

        saved.Code.Should().Be(RecordContainerResolver.AncestorStaleCode, "the premise: this shape is a stale copy");
        saved.Status.Should().Be(409);
        savedQueue.Children.Should().Equal(new (string, Guid)[] { (Communication, SavedCommunicationId) }, "a saved row is re-stamped");
        prepared.Should().Be(saved, "the prepared row is refused with the saved row's answer");
        preparedQueue.Children.Should().BeEmpty("an unsaved row (Guid.Empty) has nothing to re-stamp");
    }

    /// <summary>A sanity anchor for the theory: the shapes do reach the three kinds of answer (a container, the archive, a refusal).</summary>
    [Fact]
    public async Task Shapes_CoverASecureContainer_TheArchiveFallback_AndARefusal()
    {
        var answers = new List<Answer>();
        foreach (var row in Shapes())
        {
            var shape = (Shape)row[0];
            var resolver = Resolver(shape, out var preparedRow);
            answers.Add(await AnswerAsync(() => resolver.ResolvePreparedContainerAsync(preparedRow, ArchiveContainer)));
        }

        answers.Should().Contain(a => a.Container == SecureMatterContainer);
        answers.Should().Contain(a => a.Container == ArchiveContainer);
        answers.Should().Contain(a => a.Code == RecordContainerResolver.AncestorAmbiguousCode);
        answers.Should().Contain(a => a.Code != null && a.Code != RecordContainerResolver.AncestorAmbiguousCode);
    }

    // ── Rig ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Guid SecureWorkAssignment = Guid.Parse("a5000000-0000-4000-8000-000000000005");

    /// <summary>A container, or a refusal's code and status. Equality is the parity under test.</summary>
    private sealed record Answer(string? Container, string? Code, int? Status);

    private static async Task<Answer> AnswerAsync(Func<Task<string?>> decide)
    {
        try
        {
            return new Answer(await decide(), null, null);
        }
        catch (SdapProblemException ex)
        {
            return new Answer(null, ex.Code, ex.StatusCode);
        }
    }

    private static IReadOnlyDictionary<string, object> Links(params (string Column, object Value)[] links)
        => links.ToDictionary(l => l.Column, l => l.Value, StringComparer.Ordinal);

    private static Guid PlainRecordOf(string target) => target switch
    {
        "sprk_matter" => PlainMatter,
        "sprk_project" => Guid.Parse("a6000000-0000-4000-8000-000000000005"),
        _ => Guid.Parse("a7000000-0000-4000-8000-000000000005"),
    };

    private static Guid IntermediateOf(string target)
        => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("intermediate:" + target)));

    /// <summary>
    /// The resolver over a world holding the saved communication (with <paramref name="shape"/>'s links), the records those links
    /// name, and the same links on an unsaved row (<paramref name="preparedRow"/>, no id).
    /// </summary>
    private static CommunicationContainerResolver Resolver(Shape shape, out Entity preparedRow, CoreAncestorRestampQueue? restampQueue = null)
    {
        var rows = new Dictionary<(string, Guid), Entity>();

        void Add(Entity row) => rows[(row.LogicalName, row.Id)] = row;

        Add(new Entity("sprk_matter", SecureMatter) { ["sprk_issecure"] = true, ["sprk_containerid"] = SecureMatterContainer });
        Add(new Entity("sprk_project", SecureProject) { ["sprk_issecure"] = true, ["sprk_containerid"] = SecureProjectContainer });
        Add(new Entity("sprk_workassignment", SecureWorkAssignment) { ["sprk_issecure"] = true, ["sprk_containerid"] = "b!secure-wa-container" });
        foreach (var target in new[] { "sprk_matter", "sprk_project", "sprk_workassignment" })
            Add(new Entity(target, PlainRecordOf(target)) { ["sprk_issecure"] = false });
        Add(new Entity("sprk_recordtype_ref", RecordTypeRef) { ["sprk_recordlogicalname"] = "sprk_matter" });

        // Each intermediate the communication can name, filed under the secure matter through its own first matter link.
        foreach (var (_, target) in RecordContainerResolver.ChildAncestorLinks.For(Communication)!.IntermediateColumns)
        {
            var row = new Entity(target, IntermediateOf(target));
            var matterLink = RecordContainerResolver.ChildAncestorLinks.For(target)?.FollowedLinks
                .FirstOrDefault(l => l.Target == "sprk_matter").LinkColumn;
            if (matterLink is not null)
                row[matterLink] = new EntityReference("sprk_matter", SecureMatter);
            if (Securable.Contains(target))
                row["sprk_issecure"] = false;
            Add(row);
        }

        var saved = new Entity(Communication, SavedCommunicationId);
        preparedRow = new Entity(Communication)
        {
            // Columns a prepared message carries that are not links: ignored by the decision on both rows.
            ["sprk_name"] = "Message: parity",
            ["sprk_body"] = "hello",
        };
        foreach (var (column, value) in shape.Links)
        {
            saved[column] = value;
            preparedRow[column] = value;
        }

        Add(saved);

        var registry = new Mock<ISecurableEntityRegistry>();
        registry.Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Securable);
        // #3980: the resolver asks which securable tables carry the container column; here every one does.
        registry.Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Securable);
        registry.Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => TestEntityCatalog.Classify(name, Securable, Known));

        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string entity, Guid id, string[] columns, CancellationToken _) =>
            {
                if (!rows.TryGetValue((entity, id), out var row))
                    throw new System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault>(
                        new Microsoft.Xrm.Sdk.OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) },
                        $"{entity} With Id = {id} Does Not Exist");

                // As Dataverse: only the requested columns, and a null one omitted.
                var read = new Entity(entity, id);
                foreach (var column in columns)
                {
                    if (row.Attributes.TryGetValue(column, out var value) && value is not null)
                        read[column] = value;
                }

                return read;
            });

        return new CommunicationContainerResolver(
            new RecordContainerResolver(registry.Object, entities.Object, NullLogger<RecordContainerResolver>.Instance, restampQueue),
            registry.Object,
            NullLogger<CommunicationContainerResolver>.Instance);
    }
}
