using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactHarness;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// <see cref="IpFactAssembly"/>: the same rows give the same document whichever reader read them, and each of its decisions about what is read next.
/// </summary>
/// <remarks>Scope (one justification line): the contract between the readers of an IP right's rows, so that no two of them can answer differently.</remarks>
public class IpFactAssemblyTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);
    private static readonly Guid A = Guid.Parse("a4142000-0000-4000-8000-000000000001");
    private static readonly Guid B = Guid.Parse("a4142000-0000-4000-8000-000000000002");
    private static readonly Guid C = Guid.Parse("a4142000-0000-4000-8000-000000000003");
    private static readonly Guid Phase = Guid.Parse("a4142000-0000-4000-8000-000000000011");
    private static readonly Guid Direct = Guid.Parse("a4142000-0000-4000-8000-000000000012");
    internal static readonly Guid RunId = Guid.Parse("a4142000-0000-4000-8000-000000000021");
    internal static readonly Guid Child = Guid.Parse("a4142000-0000-4000-8000-000000000031");
    internal static readonly Guid Parent = Guid.Parse("a4142000-0000-4000-8000-000000000032");
    internal static readonly Guid OriginOfTarget = Guid.Parse("a4142000-0000-4000-8000-000000000033");

    private static readonly IReadOnlyDictionary<Guid, IpFactFilingType> Types = new Dictionary<Guid, IpFactFilingType>
    {
        [Phase] = new(Phase, "US-PAT-NS", 659490002, null, null, null, null),
        [Direct] = new(Direct, "US-PAT", 659490000, null, null, null, null),
    };

    // ── The same rows, two readers, one document ────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData(100000001)]
    [InlineData(100000002)]
    public async Task TheSameRows_GiveTheSameDocument_ThroughTheFactSourceAndDirectly(int? runStatus)
    {
        var scenario = FullScenario(runStatus);

        var read = await SourceFor(scenario, s => s.Insider()).Source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun());
        var world = await WorldFromRowsAsync(scenario);

        read.Status.Should().Be(IpFactReadStatus.Found);
        IpFactReadModel.ToElement(IpFactReadModel.Build(world, Now)).GetRawText().Should().Be(read.Document!.Value.GetRawText());

        // The scenario fills every part, so an empty part on both sides cannot make the two equal.
        world.Rights.Should().ContainKeys(IpFactsScenario.Open, Parent, IpFactsScenario.ReadableTarget, IpFactsScenario.WalledTarget);
        world.FilingDateParents.Rights.Should().ContainKey(OriginOfTarget);
        world.Children.Should().ContainSingle();
        world.Links.Should().HaveCount(3);
        world.Classes.Should().ContainSingle();
        world.DesignItems.Should().ContainSingle();
        world.RightOwnership.Should().ContainSingle();
        world.FamilyOwnership.Should().ContainSingle();
        world.RenewalHistories.Should().HaveCount(2);
        world.Reinstatements[IpFactsScenario.Open].SkippedThroughPeriod.Should().NotBeNull();
        world.LinksPending.Should().Be(runStatus == 100000001);
    }

    /// <summary>A right with a row in every part of its document, for each reader of these rows.</summary>
    internal static IpFactsScenario FullScenario(int? runStatus)
    {
        var s = new IpFactsScenario();
        var w = s.World;
        s.AddRight(Parent, IpFactsScenario.FamilyId, "2026-07-15");
        s.AddRight(OriginOfTarget, IpFactsScenario.OtherFamilyId, "2024-01-15");
        s.AddRight(Child, IpFactsScenario.FamilyId, "2026-09-01", ("sprk_parentrightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)));
        var open = w.Row("sprk_ipright", IpFactsScenario.Open);
        open["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        open["sprk_filingbatchid"] = RunId.ToString("D");
        w.Row("sprk_ipright", IpFactsScenario.ReadableTarget)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", OriginOfTarget);
        w.Add("sprk_iprightlink", Guid.NewGuid(), ("sprk_fromrightid", InMemoryEntityWorld.Ref("sprk_ipright", Parent)),
            ("sprk_torightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.ReadableTarget)),
            ("sprk_linktypeid", InMemoryEntityWorld.Ref("sprk_iplinktype_ref", IpFactsScenario.PriorityType)), ("sprk_claimed", true));
        w.Add("sprk_iptrademarkclass", Guid.NewGuid(), ("sprk_rightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)), ("sprk_niceclass", 9));
        w.Add("sprk_ipdesignitem", Guid.NewGuid(), ("sprk_rightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)), ("sprk_itemnumber", 1));
        w.Add("sprk_ipownership", Guid.NewGuid(), ("sprk_rightid", InMemoryEntityWorld.Ref("sprk_ipright", IpFactsScenario.Open)),
            ("sprk_organizationid", InMemoryEntityWorld.Ref("sprk_organization", IpFactsScenario.Owner)), ("sprk_ownershiprole", InMemoryEntityWorld.Opt(100000000)));

        IpRenewalHistoryCases.StoreUsers(w);
        foreach (var row in new[]
                 {
                     IpRenewalHistoryCases.Row(IpFactsScenario.Open, 1, IpFactCodes.OutcomePaid),
                     IpRenewalHistoryCases.Row(IpFactsScenario.Open, 2),
                     IpRenewalHistoryCases.Row(Parent, 1, IpFactCodes.OutcomePaid),
                     IpRenewalHistoryCases.Row(Parent, 2, IpFactCodes.OutcomePaid, creator: IpRenewalHistoryCases.Person, id: Guid.NewGuid()),
                 })
            w.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray()).RowVersion = "1";
        IpReinstatementSamples.Store(w, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(IpFactsScenario.Open, 2)));

        if (runStatus is { } status)
        {
            w.Add("sprk_ipwizardrun", Guid.NewGuid(), ("sprk_runid", RunId.ToString("D")), ("sprk_status", InMemoryEntityWorld.Opt(status)),
                ("sprk_regardingipfamily", InMemoryEntityWorld.Ref("sprk_ipfamily", IpFactsScenario.FamilyId)));
        }

        return s;
    }

    /// <summary>Another reader: it takes the stored rows as they are, all tables at once, and leaves every rule to the assembly.</summary>
    private static async Task<IpFactWorld> WorldFromRowsAsync(IpFactsScenario scenario)
    {
        var w = scenario.World;
        List<Entity> Rows(string table) => w.IdsOf(table).Select(id => w.Row(table, id)).ToList();
        Dictionary<Guid, T> Named<T>(string table, IEnumerable<Guid> ids, Func<Entity, T> map) =>
            ids.Distinct().ToDictionary(id => id, id => map(w.Row(table, id)));

        var stored = Rows("sprk_ipright").Select(IpFactRows.RightOf).ToDictionary(r => r.Id);
        var subject = stored[IpFactsScenario.Open];
        var rights = new Dictionary<Guid, IpFactRight> { [subject.Id] = subject };
        IpFactRight? parent = null;
        var next = subject.ParentId;
        for (var read = 0; IpFactAssembly.NextAncestor(rights, next, read) is { } id; read++)
        {
            rights[id] = stored[id];
            parent ??= stored[id];
            next = stored[id].ParentId;
        }

        var children = stored.Values.Where(r => r.ParentId == subject.Id).ToList();
        var owners = IpFactAssembly.Owners(subject, parent);
        var links = Rows("sprk_iprightlink").Select(IpFactRows.LinkOf)
            .Where(l => (l.FromRightId is { } from && owners.Contains(from)) || l.ToRightId == subject.Id).ToList();
        foreach (var id in IpFactAssembly.OtherEnds(links, rights))
            rights[id] = stored[id];

        var references = IpFactAssembly.ReferencesOf(rights.Values, children, links);
        var filingTypes = Named("sprk_ipfilingtype_ref", references.FilingTypes, IpFactRows.FilingTypeOf);
        var origins = IpFactAssembly.FilingDateParentIds(rights, filingTypes).ToDictionary(id => id, id => stored[id]);
        var originTypes = Named("sprk_ipfilingtype_ref", IpFactAssembly.MissingFilingTypes(origins.Values, filingTypes), IpFactRows.FilingTypeOf);

        var renewals = Rows("sprk_iprenewal").Select(IpFactRows.RenewalOf).ToList();
        var creators = await IpRenewalHistorySource.CreatorKindsAsync(
            w.Entities.Object, renewals, InMemoryEntityWorld.ApplicationIdentity, NullLogger.Instance, CancellationToken.None);
        var reader = IpReinstatementSamples.Reader(w.Entities.Object);
        var reinstatements = await reader.ReadAsync(owners, reader.NewIdentities(), IpReinstatementReader.EveryRecord, CancellationToken.None);
        var histories = IpFactAssembly.JudgeHistories(owners, renewals, InMemoryEntityWorld.ApplicationIdentity, creators, reinstatements);

        var run = Rows("sprk_ipwizardrun").SingleOrDefault(r => r.GetAttributeValue<string>("sprk_runid") == IpFactAssembly.WizardRunIdOf(subject)?.ToString("D"));
        return IpFactAssembly.World(
            subject,
            readAsApplication: true,
            rights,
            children,
            new IpFactFilingDateParents(origins, originTypes),
            Named("sprk_ipfamily", [subject.FamilyId!.Value], IpFactRows.FamilyOf),
            filingTypes,
            Named("sprk_countryregion_ref", references.Offices, IpFactRows.OfficeOf),
            Named("sprk_ipstage_ref", references.Stages, IpFactRows.StageOf),
            Named("sprk_ipclosedreason_ref", references.ClosedReasons, IpFactRows.ClosedReasonOf),
            Named("sprk_iplinktype_ref", references.LinkTypes, IpFactRows.LinkTypeOf),
            links,
            Rows("sprk_iptrademarkclass").Select(IpFactRows.ClassOf).ToList(),
            Rows("sprk_ipdesignitem").Select(IpFactRows.DesignItemOf).ToList(),
            histories,
            nextRenewalUnavailable: false,
            reinstatements,
            Rows("sprk_ipownership").Select(IpFactRows.OwnershipOf).ToList(),
            linksPending: run is not null && IpFactAssembly.LinksPending(
                subject, run.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id, run.GetAttributeValue<OptionSetValue>("sprk_status").Value == 100000002),
            priorityClaimLinks: [],
            priorityClaimLinksPending: false);
    }

    // ── What is read next ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheChainOfAncestors_EndsWithoutAParent_AtARightThatIsThere_AndAfterTwentyFive()
    {
        var rights = ById(Right(A));

        IpFactAssembly.NextAncestor(rights, B, 0).Should().Be(B);
        IpFactAssembly.NextAncestor(rights, B, 24).Should().Be(B, "it is the twenty-fifth");
        IpFactAssembly.NextAncestor(rights, B, 25).Should().BeNull();
        IpFactAssembly.NextAncestor(rights, null, 0).Should().BeNull();
        IpFactAssembly.NextAncestor(rights, A, 1).Should().BeNull("the chain came back to a right it has");
    }

    [Fact]
    public void TheOwners_AreTheSubjectAndItsParent()
    {
        IpFactAssembly.Owners(Right(A), null).Should().Equal(A);
        IpFactAssembly.Owners(Right(A), Right(B)).Should().Equal(A, B);
    }

    [Fact]
    public void TheOtherEndsOfTheLinks_AreAskedForOnce_AndNotWhenTheyAreThere()
    {
        var links = new[] { Link(A, B), Link(C, A), Link(A, B), Link(A, null) };

        IpFactAssembly.OtherEnds(links, ById(Right(A))).Should().Equal(B, C);
        IpFactAssembly.OtherEnds(links, ById(Right(A), Right(B))).Should().Equal(C);
    }

    [Fact]
    public void AFilingDateThatComesFromAParent_NamesThatParent_UnlessItIsTheProceduralParentThatWasRead()
    {
        var entry = Right(A) with { FilingTypeId = Phase, FilingDate = new DateOnly(2026, 7, 15), ParentId = B };

        IpFactAssembly.FilingDateParentIds(ById(entry), Types).Should().Equal(B);
        IpFactAssembly.FilingDateParentIds(ById(entry, Right(B)), Types).Should().BeEmpty("the procedural parent is there already and is not read a second time");
        IpFactAssembly.FilingDateParentIds(ById(entry with { FilingDate = null }), Types).Should().BeEmpty("there is no date to judge");
        IpFactAssembly.FilingDateParentIds(ById(entry with { FilingTypeId = Direct }), Types).Should().BeEmpty("the date is the right's own");
        IpFactAssembly.FilingDateParentIds(ById(entry with { ParentId = null }), Types).Should().BeEmpty();
        IpFactAssembly.FilingDateParentIds(ById(entry, Right(C) with { FilingTypeId = Phase, FilingDate = new DateOnly(2026, 1, 1), ParentId = B }), Types)
            .Should().Equal([B], "one parent of two rights is read once");
    }

    [Fact]
    public void OnlyTheFilingTypesThatAreNotThereYet_AreRead() =>
        IpFactAssembly.MissingFilingTypes([Right(A) with { FilingTypeId = Phase }, Right(B) with { FilingTypeId = C }, Right(C)], Types).Should().Equal(C);

    // ── The histories, the owners and the wizard run ────────────────────────────────────────────

    [Fact]
    public void AnOwnerWithoutAnAnswer_HasAWithheldHistory_AndTheOtherIsJudged()
    {
        var histories = IpFactAssembly.JudgeHistories([A, B], [], InMemoryEntityWorld.ApplicationIdentity, new Dictionary<Guid, IpRenewalCreatorKind>(),
            new Dictionary<Guid, IpLastingReinstatement> { [A] = new IpLastingReinstatement.None() });

        histories[A].Should().BeOfType<IpRenewalJudgedHistory<IpFactRenewal>.Readable>();
        histories[B].Should().BeOfType<IpRenewalJudgedHistory<IpFactRenewal>.Unreadable>();
    }

    [Theory]
    [InlineData("a4142000-0000-4000-8000-000000000021", true)]
    [InlineData("not-a-run-id", false)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TheFilingBatchId_NamesARun_OnlyWhenItIsAnId(string? batchId, bool names) =>
        IpFactAssembly.WizardRunIdOf(Right(A) with { FilingBatchId = batchId }).Should().Be(names ? RunId : null);

    [Fact]
    public void ARun_OwesTheLinks_OnlyWhenItIsOfTheRightsFamily_AndHasNotCompleted()
    {
        var right = Right(A) with { FamilyId = B };

        IpFactAssembly.LinksPending(right, B, runCompleted: false).Should().BeTrue();
        IpFactAssembly.LinksPending(right, B, runCompleted: true).Should().BeFalse();
        IpFactAssembly.LinksPending(right, C, runCompleted: false).Should().BeFalse("a run of another family says nothing about this right");
        IpFactAssembly.LinksPending(right, null, runCompleted: false).Should().BeFalse();
    }

    private static IpFactRight Right(Guid id) => new() { Id = id };

    private static IpFactLink Link(Guid from, Guid? to) => new(Guid.NewGuid(), from, to, null, true, null, null, null);

    private static Dictionary<Guid, IpFactRight> ById(params IpFactRight[] rights) => rights.ToDictionary(r => r.Id);
}
