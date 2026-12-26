using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using FamilyKind = Sprk.Bff.Api.Services.Dataverse.RecordFamilyEdges.FamilyKind;
using Fake = Sprk.Bff.Api.Tests.Domain.Dataverse.RecordFamilyReaderTests.FakeCallerScopedDataverse;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarkeai-word-add-in-r1 task 158, #3866 — a communication of ANY type is owned by its primary record's unit (the pair
/// <c>sprk_regardingrecordid</c>, part 3f), so the family view lists it under that primary record, not under its lineage-first
/// parent: <see cref="RecordFamilyReader"/> asks <see cref="RecordOwnershipContext.SubjectColumnOf(Entity)"/> and
/// <see cref="RecordOwnershipContext.InPrimaryOrder{TValue}"/>, the owner rule's own members, over the row it read. Display only:
/// every row is still read as the caller. The in-memory seam is <see cref="RecordFamilyReaderTests"/>'s.
/// KEEP path: tests/unit/domain/** (ADR-038 §2).
/// </summary>
public class RecordFamilyReaderCommunicationPrimaryTests
{
    private const string Matter = "sprk_matter";
    private const string Project = "sprk_project";
    private const string Communication = "sprk_communication";
    private const string PairIdColumn = "sprk_regardingrecordid";

    // Business unit 1 holds the matter, unit 2 the project: the lineage-first parent and the primary record differ in unit.
    private static readonly Guid Unit1 = new("0b000000-0000-4000-8000-000000000001");
    private static readonly Guid Unit2 = new("0b000000-0000-4000-8000-000000000003");
    private static readonly RecordFamilyCaller Caller =
        new(new Guid("0a000000-0000-4000-8000-000000000001"), new Guid("0a000000-0000-4000-8000-000000000002"));

    // sprk_communicationtype values; the reader does not read the type (every communication type is one table and one rule).
    private const int EmailType = 100000000;
    private const int TeamsMessageType = 100000001;

    private readonly Fake _dv = new();
    private readonly EphemeralDataProtectionProvider _keys = new();
    private int _next;

    private Guid Add(string table, Guid unit, params (string Column, object? Value)[] values)
    {
        var id = new Guid($"{++_next:x8}-0000-4000-8000-{_next:x12}");
        _dv.Add(table, id, unit, values);
        return id;
    }

    private Task<RecordFamilyRead> ReadAsync(string table, Guid id) =>
        new RecordFamilyReader(_dv, _keys, _dv.Columns, NullLogger<RecordFamilyReader>.Instance)
            .ReadAsync(Caller, FamilyKind.Filing, table, id, RecordFamilyDirection.Full, null, CancellationToken.None);

    private static RecordFamilyRecordRef? ParentOf(RecordFamilyRead read, Guid id) => read.Members.Single(m => m.Id == id).Parent;

    // A communication regarding a matter (unit 1) and a project (unit 2), the pair naming `primary`.
    private (Guid Matter, Guid Project, Guid Message) FileMessage(int type, Func<Guid, Guid, string?> pairOf, params (string, object?)[] more)
    {
        var matter = Add(Matter, Unit1);
        var project = Add(Project, Unit2);
        var values = new List<(string Column, object? Value)>
        {
            ("sprk_communicationtype", type), ("sprk_regardingmatter", matter), ("sprk_regardingproject", project),
        };
        if (pairOf(matter, project) is { } pair)
            values.Add((PairIdColumn, pair));
        values.AddRange(more);
        return (matter, project, Add(Communication, Unit1, values.ToArray()));
    }

    // ── must fire: the primary record, not the lineage-first parent ──

    [Fact]
    public async Task Email_WhosePrimaryIsAProjectInUnit2AndAlsoHoldsAMatterInUnit1_IsListedUnderTheProject()
    {
        var (matter, project, email) = FileMessage(EmailType, (_, p) => p.ToString("D"));

        // Both anchors reach the one placement: from the matter's side the email is not its child, from the project's it is.
        var fromProject = await ReadAsync(Project, project);
        var fromMatter = await ReadAsync(Matter, matter);

        ParentOf(fromProject, email).Should().Be(new RecordFamilyRecordRef(Project, project), "the pair names the project");
        fromMatter.Members.Select(m => m.Id).Should().NotContain(email, "the matter is no longer its primary parent");
    }

    [Fact]
    public async Task Email_ReadFromItself_RootsItsChainAtThePrimaryRecord()
    {
        var (_, project, email) = FileMessage(EmailType, (_, p) => p.ToString("D"));

        var read = await ReadAsync(Communication, email);

        read.Anchor!.Parent.Should().Be(new RecordFamilyRecordRef(Project, project));
    }

    [Fact]
    public async Task TeamsMessage_WithTheSameShape_IsListedUnderItsPair()
    {
        var (_, project, message) = FileMessage(TeamsMessageType, (_, p) => p.ToString("D"));

        var read = await ReadAsync(Project, project);

        ParentOf(read, message).Should().Be(new RecordFamilyRecordRef(Project, project));
    }

    [Fact]
    public async Task PairNamingTheMatter_KeepsTheMatter_SoThePlacementFollowsThePairNotAColumnOrder()
    {
        var (matter, _, email) = FileMessage(EmailType, (m, _) => m.ToString("D"));

        var read = await ReadAsync(Matter, matter);

        ParentOf(read, email).Should().Be(new RecordFamilyRecordRef(Matter, matter));
    }

    // ── must not fire: no subject among the parents, so the lineage order stands ──

    [Theory]
    [InlineData(EmailType)]
    [InlineData(TeamsMessageType)]
    public async Task APrimaryThatIsAPerson_KeepsTheLineageOrder(int type)
    {
        // The pair names a contact: no ownership parent carries it, so the owner rule has no subject and the matter ranks first.
        var (matter, _, message) = FileMessage(type, (_, _) => Guid.NewGuid().ToString("D"));

        var read = await ReadAsync(Matter, matter);

        ParentOf(read, message).Should().Be(new RecordFamilyRecordRef(Matter, matter));
    }

    [Fact]
    public async Task APrimaryThatIsAnOrganization_KeepsTheLineageOrder()
    {
        var organization = Guid.NewGuid();
        var (matter, _, email) = FileMessage(
            EmailType, (_, _) => organization.ToString("D"), ("sprk_regardingorganization", organization));

        var read = await ReadAsync(Matter, matter);

        ParentOf(read, email).Should().Be(new RecordFamilyRecordRef(Matter, matter));
    }

    [Fact]
    public async Task ACommunicationWithNoPair_KeepsTheLineageOrder()
    {
        var (matter, _, email) = FileMessage(EmailType, (_, _) => null);

        var read = await ReadAsync(Matter, matter);

        ParentOf(read, email).Should().Be(new RecordFamilyRecordRef(Matter, matter));
    }

    [Fact]
    public async Task APairNoParentCarries_KeepsTheLineageOrder()
    {
        // A malformed pair and an id that matches none of the row's lookups: the same "no subject" the owner rule answers.
        var (matterA, _, malformed) = FileMessage(EmailType, (_, _) => "not-a-guid");
        var (matterB, _, stranger) = FileMessage(EmailType, (_, _) => Guid.NewGuid().ToString("D"));

        (await ReadAsync(Matter, matterA)).Members.Single(m => m.Id == malformed).Parent!.Id.Should().Be(matterA);
        (await ReadAsync(Matter, matterB)).Members.Single(m => m.Id == stranger).Parent!.Id.Should().Be(matterB);
    }

    // ── one rule: the reader and the owner resolver answer the same for the same row ──

    [Theory]
    [InlineData(EmailType, "project")]
    [InlineData(TeamsMessageType, "project")]
    [InlineData(EmailType, "matter")]
    [InlineData(EmailType, "none")]
    [InlineData(EmailType, "person")]
    public async Task TheReaderAndTheOwnerResolver_NameTheSameSubjectAndTheSamePrimaryForTheSameRow(int type, string pairNames)
    {
        var (matter, project, message) = FileMessage(type, (m, p) => pairNames switch
        {
            "project" => p.ToString("D"),
            "matter" => m.ToString("D"),
            "person" => Guid.NewGuid().ToString("D"),
            _ => null,
        });

        // The row exactly as the reader's own lookups and pair describe it, handed to the owner rule's members.
        var row = new Entity(Communication, message);
        row["sprk_regardingmatter"] = new EntityReference(Matter, matter);
        row["sprk_regardingproject"] = new EntityReference(Project, project);
        var pair = pairNames switch
        {
            "project" => project.ToString("D"),
            "matter" => matter.ToString("D"),
            "person" => Guid.NewGuid().ToString("D"),
            _ => null,
        };
        if (pair is not null)
            row[PairIdColumn] = pair;

        var ownerPrimary = RecordOwnershipContext.OrderedParentsOf(row).First();
        var read = await ReadAsync(Communication, message);

        read.Anchor!.Parent.Should().Be(new RecordFamilyRecordRef(ownerPrimary.EntityLogicalName, ownerPrimary.RecordId),
            "the family view lists a communication under the parent that decides its owner");
        RecordOwnershipContext.SubjectColumnOf(row).Should().Be(pairNames switch
        {
            "project" => "sprk_regardingproject",
            "matter" => "sprk_regardingmatter",
            _ => null,
        });
    }

    // ── the pair is read with the row: no extra query per communication ──

    [Fact]
    public async Task ThePairIsReadWithTheCommunicationRows_NotByAnExtraQueryPerRow()
    {
        var matter = Add(Matter, Unit1);
        var project = Add(Project, Unit2);
        for (var i = 0; i < 5; i++)
            Add(Communication, Unit1, ("sprk_regardingmatter", matter), ("sprk_regardingproject", project), (PairIdColumn, project.ToString("D")));

        await ReadAsync(Project, project);

        _dv.Calls.Where(c => c.EntitySet == "sprk_communications")
            .Should().OnlyContain(c => c.Query.Contains(PairIdColumn), "the pair column is in the one batched select");
        _dv.Calls.Count(c => c.EntitySet == "sprk_communications" && c.Query.Contains("$top=1")).Should().Be(0,
            "no per-row read of a communication");
    }
}
