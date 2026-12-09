// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3f (uac-r2 ruling 2026-12-07, round 129's primary-parent rule): a NEW
//     email communication with parents in more than one business unit is owned by its PRIMARY record's unit (the regarding pair
//     it is written with), through each create builder — the inbound engine's (IncomingAssociationResolver), the row builder the
//     outbound send and the generic create use (RecordOwnershipContext.ForChild / ForRow) — and the reconciler's question about
//     the written row agrees. A secure parent still wins; a primary that is no ownership parent (a person) keeps the lineage
//     order; every other table is unchanged.
//
// Doubles are module boundaries only (ADR-038 §4): the REAL resolver over OwnershipDirectory, the REAL inbound engine.

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailCommunicationPrimaryOwnerCreateTests
{
    /// <summary>A matter in the first business unit (BU1), owned by its default team.</summary>
    private static readonly Guid BuOneMatter = Guid.Parse("15415415-0000-4000-8000-000000000a01");

    /// <summary>A project in the second business unit (BU2), owned by its default team.</summary>
    private static readonly Guid BuTwoProject = Guid.Parse("15415415-0000-4000-8000-000000000a02");

    /// <summary>A Secure matter, owned by the Secure Record owner team.</summary>
    private static readonly Guid SecureMatter = Guid.Parse("15415415-0000-4000-8000-000000000a03");

    /// <summary>A person (no ownership parent).</summary>
    private static readonly Guid Person = Guid.Parse("15415415-0000-4000-8000-000000000a04");

    private readonly OwnershipDirectory _directory = OwnershipDirectory.Standard()
        .WithOrdinaryRoot("sprk_matter", BuOneMatter)
        .WithRecord("sprk_project", BuTwoProject, OwnershipDirectory.CustomerChildBu, isSecure: false,
            owningTeam: OwnershipDirectory.CustomerChildTeam)
        .WithSecureRoot("sprk_matter", SecureMatter);

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    private IGenericEntityService Entities()
    {
        var entities = new Mock<IGenericEntityService>();
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken _) => _directory.Answer(query));
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => _directory.Row(table, id));
        return entities.Object;
    }

    private IncomingAssociationResolver Engine() => new(
        [], Mock.Of<ICommunicationDataverseService>(), Entities(),
        new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m =>
                m.CurrentValue == new AutoFileOptions { Enabled = true, Threshold = 0.85 })),
            NullLogger<AssociationStatusMapper>.Instance),
        CoreAncestorResolverFixtures.Inert(), _directory.Resolver(), NullLogger<IncomingAssociationResolver>.Instance);

    /// <summary>A Resolved decision filing a new email to <paramref name="writes"/>, <paramref name="primaryField"/> its primary.</summary>
    private static AssociationDecision Decision(string primaryField, params (string Field, EntityReference Target)[] writes) => new()
    {
        Status = AssociationStatusCodes.Resolved,
        RegardingWrites = writes.ToDictionary(w => w.Field, w => w.Target, StringComparer.OrdinalIgnoreCase),
        PrimaryRegardingField = primaryField,
        AutoFiled = true,
        Provenance = new AssociationProvenance
        {
            Direction = "Incoming",
            Decision = new AssociationDecisionTrace
            {
                Status = AssociationStatusCodes.Name(AssociationStatusCodes.Resolved),
                AutoFiled = true,
                KillSwitchEnabled = true,
                AutoFileThreshold = 0.85,
                TopDeterministicConfidence = 1,
                TopConfidence = 1,
                AiInvolved = false,
                Reason = "test",
            },
            RungsFired = ["ExplicitReference"],
            Candidates = [],
            Signals = [],
        },
    };

    /// <summary>The email as written: <paramref name="lookups"/> and the pair naming <paramref name="pairId"/>.</summary>
    private static Entity Email(Guid pairId, params (string Column, EntityReference Target)[] lookups)
    {
        var row = new Entity("sprk_communication", Guid.NewGuid());
        foreach (var (column, target) in lookups)
            row[column] = target;
        row[CoreAncestorResolver.RegardingRecordIdColumn] = pairId.ToString("D");
        return row;
    }

    private Task<RecordOwnerResolution> OwnerAsync(RecordOwnershipContext context) =>
        _directory.Resolver().ResolveOwnerAsync(context, CancellationToken.None);

    /// <summary>The reconciler's answer for the written row (its question, RecordOwnershipContext.ForExistingRowAsync).</summary>
    private async Task<RecordOwnerResolution> ReconcilerAnswerAsync(Entity written)
    {
        var question = await RecordOwnershipContext.ForExistingRowAsync(
            written, new ExistingRowReads(Entities(), null, null), CancellationToken.None);
        question.Undetermined.Should().BeNull();
        return await OwnerAsync(question.Context);
    }

    [Fact]
    public async Task ANewEmailWhosePrimaryIsTheBuTwoProject_IsOwnedInBuTwo_ThroughEveryCreateBuilder_AsTheReconcilerOwnsIt()
    {
        // Must fire. The matter comes before the project in sprk_communication's lineage order, so before part 3f every builder
        // asked the BU1 matter first and the email was owned in BU1 while its pair (and its documents) named the BU2 project.
        var lookups = new[]
        {
            ("sprk_regardingmatter", Ref("sprk_matter", BuOneMatter)),
            ("sprk_regardingproject", Ref("sprk_project", BuTwoProject)),
        };

        var inbound = await Engine().OwnershipContextForNewRecordAsync(
            Decision("sprk_regardingproject", lookups), CancellationToken.None);
        var written = Email(BuTwoProject, lookups);
        var built = RecordOwnershipContext.ForChild(written);

        inbound.Parents.Should().HaveElementAt(0, new RecordOwnershipParent("sprk_project", BuTwoProject),
            "the inbound engine asks the primary record first");
        built.Parents.Should().Equal(inbound.Parents, "the outbound send and the generic create ask the same question");
        (await OwnerAsync(inbound)).OwningTeamId.Should().Be(OwnershipDirectory.CustomerChildTeam);
        (await OwnerAsync(built)).OwningTeamId.Should().Be(OwnershipDirectory.CustomerChildTeam);
        (await ReconcilerAnswerAsync(written)).OwningTeamId.Should().Be(OwnershipDirectory.CustomerChildTeam,
            "the reconciler asks the written row the same question");
    }

    [Fact]
    public async Task ANewEmailWhosePrimaryIsTheMatter_KeepsTheMattersUnit()
    {
        // Must not fire: the primary is first in lineage order too, so the answer is today's (BU1).
        var lookups = new[]
        {
            ("sprk_regardingmatter", Ref("sprk_matter", BuOneMatter)),
            ("sprk_regardingproject", Ref("sprk_project", BuTwoProject)),
        };

        var inbound = await Engine().OwnershipContextForNewRecordAsync(
            Decision("sprk_regardingmatter", lookups), CancellationToken.None);

        (await OwnerAsync(inbound)).OwningTeamId.Should().Be(OwnershipDirectory.ChildTeam);
        (await ReconcilerAnswerAsync(Email(BuOneMatter, lookups))).OwningTeamId.Should().Be(OwnershipDirectory.ChildTeam);
    }

    [Fact]
    public async Task ANewEmailWithASecureParent_IsOwnedByTheSecureTeam_WhateverItsPrimary()
    {
        // Must not fire: the BU2 project is the primary, but the Secure matter is a parent too, and a secure parent wins.
        var lookups = new[]
        {
            ("sprk_regardingmatter", Ref("sprk_matter", SecureMatter)),
            ("sprk_regardingproject", Ref("sprk_project", BuTwoProject)),
        };

        var inbound = await Engine().OwnershipContextForNewRecordAsync(
            Decision("sprk_regardingproject", lookups), CancellationToken.None);
        var written = Email(BuTwoProject, lookups);

        (await OwnerAsync(inbound)).OwningTeamId.Should().Be(OwnershipDirectory.SecureNamedTeam);
        (await OwnerAsync(RecordOwnershipContext.ForChild(written))).OwningTeamId.Should().Be(OwnershipDirectory.SecureNamedTeam);
        (await ReconcilerAnswerAsync(written)).OwningTeamId.Should().Be(OwnershipDirectory.SecureNamedTeam);
    }

    [Fact]
    public async Task ANewEmailWhosePrimaryIsAPerson_KeepsTheLineageOrderAmongItsParents()
    {
        // Must not fire: a person is no ownership parent, so the pair names none of the email's parents; the lineage order
        // (the matter before the project) decides, as before.
        var lookups = new[]
        {
            ("sprk_regardingmatter", Ref("sprk_matter", BuOneMatter)),
            ("sprk_regardingproject", Ref("sprk_project", BuTwoProject)),
            ("sprk_regardingperson", Ref("contact", Person)),
        };

        var inbound = IncomingAssociationResolver.OwnershipContextOf(
            lookups.Select(l => KeyValuePair.Create(l.Item1, l.Item2)), [], Person.ToString("D"));
        var written = Email(Person, lookups);

        RecordOwnershipContext.SubjectColumnOf(written).Should().Be("sprk_regardingperson", "the pair names the person");
        inbound.Parents.Should().Equal(
            new RecordOwnershipParent("sprk_matter", BuOneMatter), new RecordOwnershipParent("sprk_project", BuTwoProject));
        RecordOwnershipContext.ForChild(written).Parents.Should().Equal(inbound.Parents);
        (await OwnerAsync(inbound)).OwningTeamId.Should().Be(OwnershipDirectory.ChildTeam);
        (await ReconcilerAnswerAsync(written)).OwningTeamId.Should().Be(OwnershipDirectory.ChildTeam);
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData("sprk_communicationthread")]
    public async Task AnotherTablesRow_IsUnchanged_ItsPairOrdersNothing(string table)
    {
        // Must not fire: only sprk_communication learns its subject through RegardingFieldMap; another table holding the same
        // lookups and a pair naming the project keeps its lineage order (the matter first) and its answer.
        var row = new Entity(table, Guid.NewGuid())
        {
            ["sprk_regardingmatter"] = Ref("sprk_matter", BuOneMatter),
            ["sprk_regardingproject"] = Ref("sprk_project", BuTwoProject),
            [CoreAncestorResolver.RegardingRecordIdColumn] = BuTwoProject.ToString("D"),
        };

        RecordOwnershipContext.SubjectColumnOf(row).Should().BeNull();
        var asked = RecordOwnershipContext.ForChild(row);
        asked.Parents.Should().HaveElementAt(0, new RecordOwnershipParent("sprk_matter", BuOneMatter));
        asked.Parents.Should().Equal(
            RecordOwnershipContext.ForRow(table, RecordOwnershipContext.LookupsOf(row), pairId: null).Parents);
        (await OwnerAsync(asked)).OwningTeamId.Should().Be(OwnershipDirectory.ChildTeam);
    }
}
