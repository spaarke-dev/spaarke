using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Contract.Api.Ip.IpFactAssemblyTests;
using static Sprk.Bff.Api.Tests.Shared.Ip.InMemoryEntityWorld;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactHarness;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactsScenario;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: <see cref="IpFactPageReader"/>. For ordinary rights it gives the document <c>IpFactSource</c> gives a background caller; a right that is not
/// ordinary, or that has to do with one, is only counted, and no fact of the one that is not ordinary is asked for.
/// </summary>
/// <remarks>Scope (one justification line): the contract between two readers of the same rows, and the order in which a background reader may ask for them.</remarks>
public class IpFactPageReaderTests
{
    private const string RightTable = "sprk_ipright";
    private const string FamilyTable = "sprk_ipfamily";
    private const string LinkTable = "sprk_iprightlink";
    private const string RenewalTable = "sprk_iprenewal";
    private const string RecordTable = "sprk_decisionrecord";
    private const string RunTable = "sprk_ipwizardrun";
    private const string OwnershipTable = "sprk_ipownership";
    private const string FamilyColumn = "sprk_familyid";
    private const string ParentColumn = "sprk_parentrightid";

    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);

    /// <summary>A right with a family of its own that has to do with no other.</summary>
    private static readonly Guid Alone = Id(1);
    private static readonly Guid AloneFamily = Id(2);

    /// <summary>A right that a case brings in, and a family.</summary>
    private static readonly Guid Added = Id(3);
    private static readonly Guid AddedFamily = Id(4);
    private static readonly Guid SecureTeam = Id(5);
    private static readonly Guid OrdinaryTeam = Id(6);
    private static readonly Guid OwnType = Id(7);
    private static readonly Guid ClosedReason = Id(8);

    private static readonly Guid[] Everyone = [Open, Parent, Child, ReadableTarget, WalledTarget, OriginOfTarget, Walled, Alone];

    /// <summary>What may be asked of a right or a family that is not ordinary.</summary>
    private static readonly HashSet<string> RestrictionColumns = [.. OrdinaryIpRightChain.Columns, "sprk_iprightid"];

    // ── The same document as the fact source ────────────────────────────────────────────────────

    private static readonly Dictionary<string, Action<InMemoryEntityWorld>> Cases = new()
    {
        ["as it is"] = _ => { },
        ["a wizard run that is pending"] = w => AddRun(w, 100000001, FamilyId),
        ["a wizard run that has completed"] = w => AddRun(w, 100000002, FamilyId),
        ["a wizard run that failed"] = w => AddRun(w, 100000003, FamilyId),
        ["a wizard run without a status"] = w => AddRun(w, null, FamilyId),
        ["a wizard run of another family"] = w => AddRun(w, 100000001, OtherFamilyId),
        ["a wizard run of no family"] = w => AddRun(w, 100000001, null),
        ["a batch id that is no run id"] = w =>
        {
            AddRun(w, 100000001, FamilyId);
            w.Row(RightTable, Open)["sprk_filingbatchid"] = "import 7";
        },
        ["a closed right"] = w =>
        {
            w.Row(RightTable, Open)["sprk_lifecycle"] = Opt(659490003);
            w.Row(RightTable, Open)["sprk_closedreasonid"] = Ref("sprk_ipclosedreason_ref", ClosedReason);
        },
        ["a reinstatement that is not trusted"] = w =>
        {
            w.RemoveWhere(RecordTable, _ => true);
            IpReinstatementSamples.Store(w, IpReinstatementSamples.ChangedForAPerson(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Open, 2))));
        },
        ["an earlier reinstatement that is not trusted"] = w => IpReinstatementSamples.Store(w, IpReinstatementSamples.ChangedForAPerson(
            IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Open, 3, reinstatedOn: "2026-01-01", version: "3"), createdOn: "2026-01-02"))),
        ["no reinstatement"] = w => w.RemoveWhere(RecordTable, _ => true),
        ["a reinstatement of the parent"] = w => IpReinstatementSamples.Store(w, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Parent, 1))),
        ["a statement that a period was closed by mistake"] = w =>
            IpReinstatementSamples.Store(w, IpPeriodCloseSamples.Record(IpPeriodCloseSamples.Mistake(right: Open, period: 1))),
        ["a filing date judged by the parent that is the procedural parent too"] = w => w.Row(RightTable, ReadableTarget)["sprk_parentrightid"] = Ref(RightTable, Parent),
        ["a filing date judged by a parent of a type that nothing else names"] = w => w.Row(RightTable, OriginOfTarget)["sprk_filingtypeid"] = Ref("sprk_ipfilingtype_ref", OwnType),
        ["a parent that is the end of a link too"] = w => AddLink(w, Open, Parent),
        ["a child that is the end of a link too"] = w => AddLink(w, Child, Open),
    };

    public static TheoryData<string> CaseNames() => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task APage_GivesEachRightTheDocumentOfTheFactSource(string name)
    {
        var scenario = Scene();
        Cases[name](scenario.World);

        await AssertSameDocumentsAsync(scenario);
    }

    public static TheoryData<string, bool> RenewalCases()
    {
        var data = new TheoryData<string, bool>();
        foreach (var c in IpRenewalHistoryCases.All)
        {
            data.Add(c.Id, false);
            data.Add(c.Id, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RenewalCases))]
    public async Task WhoeverCreatedTheRenewalRows_TheDocumentsAreTheSame(string id, bool ofTheParent)
    {
        var scenario = Scene();
        var owner = ofTheParent ? Parent : Open;
        scenario.World.RemoveWhere(RenewalTable, r => r.GetAttributeValue<EntityReference>("sprk_rightid")?.Id == owner);
        IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById(id), owner);

        await AssertSameDocumentsAsync(scenario);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AReinstatementThatCannotBeCheckedNow_FailsBoth_AndNeitherGivesADocument(bool lookupFault)
    {
        var scenario = Scene();
        IpReinstatementSamples.StoreUndecidable(scenario.World, IpReinstatementSamples.Facts(Open, 2, version: "8"), lookupFault);
        var ids = IpReinstatementSamples.BffIds(lookupFault);
        var reader = await ReaderAsync(scenario.World, bffApplicationIds: ids);

        var source = () => SourceFor(scenario, s => s.Insider(), bffApplicationIds: ids).Source.ReadAsync(Open, Now, FactCaller.ForBackgroundRun());
        var page = () => reader.ReadAsync([Alone, Open], Now, CancellationToken.None);

        await source.Should().ThrowAsync<InvalidOperationException>();
        await page.Should().ThrowAsync<IpFactsNotReadException>();
    }

    [Fact]
    public async Task TwoRowsOfOneWizardRun_FailBoth()
    {
        var scenario = Scene();
        AddRun(scenario.World, 100000002, FamilyId);
        AddRun(scenario.World, 100000002, FamilyId);
        var reader = await ReaderAsync(scenario.World);

        var source = () => SourceFor(scenario, s => s.Insider()).Source.ReadAsync(Open, Now, FactCaller.ForBackgroundRun());
        var page = () => reader.ReadAsync([Open], Now, CancellationToken.None);

        await source.Should().ThrowAsync<InvalidOperationException>();
        await page.Should().ThrowAsync<IpFactsNotReadException>();
    }

    [Fact]
    public async Task APageOfMoreRightsThanOneQueryTakes_GivesTheSameDocuments()
    {
        const int Count = IpFactPageReader.RightsPerQuery + 5;
        var scenario = Scene();
        var w = scenario.World;
        var rights = Enumerable.Range(2000, Count).Select(Id).ToArray();
        foreach (var right in rights)
        {
            scenario.AddRight(right, OtherFamilyId, "2026-01-01");
            w.Add("sprk_iptrademarkclass", Guid.NewGuid(), ("sprk_rightid", Ref(RightTable, right)), ("sprk_niceclass", 9));
            w.Add(OwnershipTable, Guid.NewGuid(), ("sprk_rightid", Ref(RightTable, right)), ("sprk_ownershiprole", Opt(100000001)));
            foreach (var row in new[] { IpRenewalHistoryCases.Row(right, 1, IpFactCodes.OutcomePaid), IpRenewalHistoryCases.Row(right, 2) })
                w.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray());
        }

        // A link and a parent across the two groups, and a renewal row that both of its rights find.
        AddLink(w, rights[0], rights[^1]);
        w.Row(RightTable, rights[1])["sprk_parentrightid"] = Ref(RightTable, rights[^2]);
        w.Row(RenewalTable, IpRenewalRowId.RowIdOf(rights[0], null, 2))["sprk_rightid"] = Ref(RightTable, rights[^1]);
        MakeOrdinary(w);

        await AssertSameDocumentsAsync(scenario, rights);
    }

    [Fact]
    public async Task ADocument_NamesEveryRightThatWentIntoIt()
    {
        var page = await (await ReaderAsync(Scene().World)).ReadAsync([Open, Alone], Now, CancellationToken.None);

        page.Items.Select(i => i.RightId).Should().Equal(Open, Alone);
        page.Items[0].Rights.Should().BeEquivalentTo([Open, Parent, Child, ReadableTarget, WalledTarget, OriginOfTarget]);
        page.Items[1].Rights.Should().BeEquivalentTo([Alone]);
    }

    [Fact]
    public async Task TheOwnersOfAnAncestorsFamily_AreNotTheRights_AndItsOwnRowMayNameThatFamily()
    {
        // The parent is in another ordinary family. That family's rows are its own; the right's own row counts as the right's, whichever family it names too.
        var scenario = Scene();
        var w = scenario.World;
        w.Row(RightTable, Parent)[FamilyColumn] = Ref(FamilyTable, AddedFamily);
        var (ofTheFamily, ofTheRight) = (Id(60), Id(61));
        w.Add(OwnershipTable, ofTheFamily, (FamilyColumn, Ref(FamilyTable, AddedFamily)), ("sprk_ownershiprole", Opt(100000001)));
        w.Add(OwnershipTable, ofTheRight, (FamilyColumn, Ref(FamilyTable, AddedFamily)), ("sprk_rightid", Ref(RightTable, Open)), ("sprk_ownershiprole", Opt(100000000)));

        await AssertSameDocumentsAsync(scenario);

        var document = (await (await ReaderAsync(w)).ReadAsync([Open, Parent], Now, CancellationToken.None)).Items[0].Document.GetRawText();
        document.Should().Contain(ofTheRight.ToString("D")).And.NotContain(ofTheFamily.ToString("D")).And.NotContain(AddedFamily.ToString("D"));
    }

    [Fact]
    public async Task TheRowsOfTheIdentityGiven_CountAsTheApplications_NotThoseOfTheIdentityThatReads()
    {
        var bff = Id(20);
        var scenario = Scene();
        var w = scenario.World;
        w.Add("systemuser", InMemoryEntityWorld.ApplicationIdentity, ("applicationid", Id(21)));
        foreach (var id in w.IdsOf(RenewalTable).Where(id => w.Row(RenewalTable, id).GetAttributeValue<EntityReference>("createdby").Id == InMemoryEntityWorld.ApplicationIdentity))
            w.Row(RenewalTable, id)["createdby"] = Ref("systemuser", bff);

        var page = await (await ReaderAsync(w, me: bff)).ReadAsync([Open], Now, CancellationToken.None);
        w.Entities.Verify(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>()), Times.Never);
        page.Items[0].Document.GetProperty("renewal").GetProperty("lastPaidPeriod").GetInt32().Should().Be(1);

        // The same rows, read as if the reading identity were the BFF: its own rows are another application's now.
        var other = await (await ReaderAsync(w)).ReadAsync([Open], Now, CancellationToken.None);
        other.Items[0].Document.TryGetProperty("renewal", out _).Should().BeFalse("the history has rows of another application");

        // And it is what the BFF says of them as itself.
        w.Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(bff);
        page.Items[0].Document.GetRawText().Should().Be(await OfTheFactSourceAsync(scenario, Open));

        await FluentActions.Awaiting(() => ReaderAsync(w, me: Guid.Empty)).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ADocument_HoldsTheIdsOfPeopleAndOrganisations_AndNeverAName()
    {
        const string Mark = "Name of";
        var (provider, approver, contact, owner) = (Id(70), Id(71), Id(72), Id(73));
        var w = Scene().World;
        w.Row(RightTable, Open)["sprk_annuityproviderid"] = Ref("sprk_organization", provider);
        w.Row(RightTable, Open)["sprk_approvedbyuserid"] = Ref("systemuser", approver);
        w.Row(RightTable, Alone)["sprk_approvedbycontactid"] = Ref("contact", contact);
        w.Add(OwnershipTable, Id(74), ("sprk_rightid", Ref(RightTable, Alone)), ("sprk_contactid", Ref("contact", owner)), ("sprk_ownershiprole", Opt(100000001)));
        var plain = await (await ReaderAsync(w)).ReadAsync([Open, Alone, Parent], Now, CancellationToken.None);

        Name(w, Mark);
        var reader = await ReaderAsync(w);
        w.Entities.Invocations.Clear();
        w.Questions.Clear();
        var page = await reader.ReadAsync([Open, Alone, Parent], Now, CancellationToken.None);

        var documents = page.Items.Select(i => i.Document.GetRawText()).ToList();
        documents.Should().Equal(plain.Items.Select(i => i.Document.GetRawText()));
        string.Concat(documents).Should().NotContain(Mark);
        documents[0].Should().ContainAll(new[] { ClientId, Owner, provider, approver }.Select(id => id.ToString("D")));
        documents[1].Should().ContainAll(new[] { contact, owner }.Select(id => id.ToString("D")));

        // Nobody is looked up, but the creator of a renewal row: whether that user is an application.
        w.Questions.Select(q => q.Table).Should().NotContain(["sprk_organization", "account", "contact", "systemuser"]);
        var byId = w.Entities.Invocations.Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync)).Select(i => i.Arguments).ToList();
        byId.Should().OnlyContain(a => (string)a[0] == "systemuser" && ((string[])a[2]).SequenceEqual(new[] { "applicationid" }));
        byId.Select(a => (Guid)a[1]).Should().Equal(IpRenewalHistoryCases.Person);
        w.Entities.Invocations.Select(i => i.Method.Name).Distinct().Should().BeEquivalentTo(
            [nameof(IGenericEntityService.RetrieveMultipleAsync), nameof(IGenericEntityService.RetrieveAsync)]);
    }

    /// <summary>Gives every lookup and every choice of every stored row the text Dataverse sends with it.</summary>
    private static void Name(InMemoryEntityWorld w, string mark)
    {
        var number = 0;
        foreach (var row in IpFactReadList.ByTable.Keys.SelectMany(table => w.IdsOf(table).Select(id => w.Row(table, id))))
        {
            foreach (var (column, value) in row.Attributes.Where(a => a.Value is EntityReference or OptionSetValue).ToList())
            {
                row.FormattedValues[column] = $"{mark} {++number}";
                if (value is EntityReference reference)
                    row[column] = new EntityReference(reference.LogicalName, reference.Id) { Name = row.FormattedValues[column] };
            }
        }
    }

    // ── A right that is not ordinary, or has to do with one ─────────────────────────────────────

    /// <summary>Each brings in or takes a record that has to do with <see cref="Open"/>, and gives it back to be made restricted.</summary>
    private static readonly Dictionary<string, Func<InMemoryEntityWorld, Entity>> Ways = new()
    {
        ["the right itself"] = w => w.Row(RightTable, Open),
        ["its family"] = w => w.Row(FamilyTable, FamilyId),
        ["the family its stamp names"] = w =>
        {
            w.Row(RightTable, Open)["sprk_regardingipfamily"] = Ref(FamilyTable, AddedFamily);
            return w.Row(FamilyTable, AddedFamily);
        },
        ["its parent"] = w => w.Row(RightTable, Parent),
        ["the parent of its parent"] = w =>
        {
            w.Row(RightTable, Parent)["sprk_parentrightid"] = Ref(RightTable, Added);
            return w.Row(RightTable, Added);
        },
        ["a child"] = w => w.Row(RightTable, Child),
        ["the end of a link from it"] = w => w.Row(RightTable, WalledTarget),
        ["the start of a link into it"] = w =>
        {
            AddLink(w, Added, Open);
            return w.Row(RightTable, Added);
        },
        ["the end of a link of its parent"] = w =>
        {
            AddLink(w, Parent, Added);
            return w.Row(RightTable, Added);
        },
        ["the parent of the end of a link"] = w =>
        {
            w.Row(RightTable, WalledTarget)["sprk_filingtypeid"] = Ref("sprk_ipfilingtype_ref", OwnType);
            w.Row(RightTable, WalledTarget)["sprk_parentrightid"] = Ref(RightTable, Added);
            return w.Row(RightTable, Added);
        },
        ["the parent that a filing date is judged by"] = w => w.Row(RightTable, OriginOfTarget),
        ["the family of the end of a link"] = w =>
        {
            w.Row(RightTable, WalledTarget)["sprk_familyid"] = Ref(FamilyTable, AddedFamily);
            return w.Row(FamilyTable, AddedFamily);
        },
        ["the first filing right of its family"] = w =>
        {
            w.Row(FamilyTable, FamilyId)["sprk_firstfilingrightid"] = Ref(RightTable, Added);
            return w.Row(RightTable, Added);
        },
    };

    /// <summary>The ways that step 1 leaves out: nothing of such a right is asked for but its restriction columns.</summary>
    private static readonly IReadOnlySet<string> LeftOutByItsChain = new HashSet<string>
    {
        "the right itself", "its family", "the family its stamp names", "its parent", "the parent of its parent",
    };

    public static TheoryData<string, string> RestrictedWays()
    {
        var data = new TheoryData<string, string>();
        foreach (var way in Ways.Keys)
        {
            foreach (var how in new[] { "secure", "Restricted", "secure team" })
                data.Add(way, how);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RestrictedWays))]
    public async Task ARightThatHasToDoWithARestrictedRecord_IsOnlyCounted_AndNoFactOfThatRecordIsAskedFor(string way, string how)
    {
        var scenario = Scene();
        var w = scenario.World;
        var restricted = Ways[way](w);
        var before = await (await ReaderAsync(w)).ReadAsync([Open], Now, CancellationToken.None);
        before.Items.Should().ContainSingle("the record is ordinary before the change");
        Restrict(restricted, how);
        w.Questions.Clear();
        w.UsersRead.Clear();
        var log = new Log();

        var page = await (await ReaderAsync(w, log: log)).ReadAsync([Open, Alone], Now, CancellationToken.None);

        page.LeftOut.Should().Be(1);
        page.NotRead.Should().BeEmpty();
        page.Items.Select(i => i.RightId).Should().Equal(Alone);
        AssertNoFactAsked(w, restricted.Id);
        w.Questions.Where(q => q.Rows.Contains(Open)).SelectMany(q => q.Columns).Should().BeSubsetOf(
            LeftOutByItsChain.Contains(way) ? RestrictionColumns : [.. RestrictionColumns, "sprk_filingtypeid"],
            "the right that is left out is not read either; one whose own chain is ordinary only for the filing type that says whose links count for priorityClaim");
        log.Text.Should().NotContain(Open.ToString("D")).And.NotContain(restricted.Id.ToString("D"));
        page.Items[0].Document.GetRawText().Should().Be(await OfTheFactSourceAsync(scenario, Alone));
    }

    private static readonly Dictionary<string, Action<InMemoryEntityWorld>> CannotBeTold = new()
    {
        ["the secure team owns the topmost family only"] = w =>
        {
            w.Row(RightTable, Parent)["sprk_familyid"] = Ref(FamilyTable, AddedFamily);
            w.Row(FamilyTable, AddedFamily)["owningteam"] = Ref("team", SecureTeam);
        },
        ["a right without a family"] = w => w.Row(RightTable, Open).Attributes.Remove("sprk_familyid"),
        ["a parent without a family"] = w => w.Row(RightTable, Parent).Attributes.Remove("sprk_familyid"),
        ["a link's end without a family"] = w => w.Row(RightTable, WalledTarget).Attributes.Remove("sprk_familyid"),
        ["a parent without an owner that could be read"] = w => w.Row(RightTable, Parent).Attributes.Remove("owningteam"),
        ["a link's end with an empty flag"] = w => w.Row(RightTable, WalledTarget).Attributes.Remove("sprk_issecure"),
        ["a link's end that has no row"] = w => AddLink(w, Open, Id(99)),
        ["a parent that has no row"] = w => w.Row(RightTable, Parent)["sprk_parentrightid"] = Ref(RightTable, Id(99)),
        ["a loop"] = w => w.Row(RightTable, Parent)["sprk_parentrightid"] = Ref(RightTable, Open),
        ["twenty-one parents"] = w => AddParents(w, 21),
    };

    public static TheoryData<string> CannotBeToldNames() => new(CannotBeTold.Keys);

    [Theory]
    [MemberData(nameof(CannotBeToldNames))]
    public async Task WhatCannotBeTold_IsNotOrdinary(string name)
    {
        var scenario = Scene();
        CannotBeTold[name](scenario.World);

        var page = await (await ReaderAsync(scenario.World)).ReadAsync([Alone, Open], Now, CancellationToken.None);

        page.LeftOut.Should().Be(1);
        page.Items.Select(i => i.RightId).Should().Equal(Alone);
    }

    [Fact]
    public async Task TwentyParents_AreRead_AndTheDocumentIsTheSame()
    {
        // Without its child, which has one parent more.
        var scenario = Scene();
        scenario.World.Remove(RightTable, Child);
        AddParents(scenario.World, 20);

        await AssertSameDocumentsAsync(scenario, Open);
    }

    [Fact]
    public async Task ARightWithTwentyParentsAndAChild_IsLeftOut_BecauseTheChildCannotBeTold()
    {
        var scenario = Scene();
        AddParents(scenario.World, 20);

        (await (await ReaderAsync(scenario.World)).ReadAsync([Open], Now, CancellationToken.None)).LeftOut.Should().Be(1);
    }

    [Fact]
    public async Task TheRightsLeftOut_AreANumber_AndOneWithoutARowIsNamed()
    {
        var scenario = Scene();
        Restrict(scenario.World.Row(RightTable, Walled), "secure");
        Restrict(scenario.World.Row(RightTable, Child), "secure");

        var page = await (await ReaderAsync(scenario.World)).ReadAsync([Walled, Unknown, Child, Alone, Alone], Now, CancellationToken.None);

        page.LeftOut.Should().Be(2);
        page.NotRead.Should().Equal(Unknown);
        page.Items.Should().ContainSingle();
        (await (await ReaderAsync(scenario.World)).ReadAsync([], Now, CancellationToken.None)).Should().BeEquivalentTo(new IpFactPage([], [], 0));
    }

    [Fact]
    public async Task ARightLeftOut_IsNotNamedInTheLog_AsTheParentOfAnotherEither()
    {
        // The parent has a second child that is restricted: the parent is left out, and the right under it is not.
        var scenario = Scene();
        var w = scenario.World;
        w.Row(RightTable, Added)["sprk_parentrightid"] = Ref(RightTable, Parent);
        Restrict(w.Row(RightTable, Added), "secure");
        foreach (var owner in new[] { Parent, Open })
            IpRenewalHistoryCases.Store(w, IpRenewalHistoryCases.ById("our row, its outcome not a known value"), owner);
        w.RemoveWhere(RecordTable, _ => true);
        foreach (var owner in new[] { Parent, Open })
            IpReinstatementSamples.Store(w, IpReinstatementSamples.ChangedForAPerson(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(owner, 2))));
        var log = new Log();

        var page = await (await ReaderAsync(w, log: log)).ReadAsync([Parent, Open], Now, CancellationToken.None);

        page.Items.Select(i => i.RightId).Should().Equal(Open);
        page.LeftOut.Should().Be(1);
        log.Text.Should().Contain(IpRenewalCodes.HistoryUnreadableCode).And.Contain(IpReinstatementRecord.ChangedCode).And.Contain(Open.ToString("D"));
        log.Text.Should().NotContain(Parent.ToString("D")).And.NotContain(Added.ToString("D"));
    }

    [Fact]
    public async Task APageWithRightsLeftOut_LogsNothingOfThem_AndNoNumber()
    {
        const int Restricted = 7;
        var scenario = Scene();
        var rights = Enumerable.Range(300, Restricted).Select(Id).ToList();
        foreach (var right in rights)
        {
            scenario.AddRight(right, OtherFamilyId, "2026-01-01", ("owningteam", Ref("team", OrdinaryTeam)));
            Restrict(scenario.World.Row(RightTable, right), "secure");
        }

        var log = new Log();
        var reader = await ReaderAsync(scenario.World, log: log);
        var page = await reader.ReadAsync([.. rights, Alone, Unknown], Now, CancellationToken.None);
        await reader.StillOrdinaryAsync(page, CancellationToken.None);

        page.LeftOut.Should().Be(Restricted);
        log.Text.Should().BeEmpty("with any number of the page the number of those left out could be worked out, and it is for a whole run only");
    }

    // ── The Secure Record owner team ────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnEnvironmentWithoutASecureTeam_HasOrdinaryRights_AndATeamThatCannotBeToldHasNoAnswer()
    {
        var w = Scene().World;

        (await (await ReaderAsync(w, team: _ => Task.FromResult<Guid?>(null))).ReadAsync([Open], Now, CancellationToken.None)).Items.Should().ContainSingle();
        var empty = await ReaderAsync(w, team: _ => Task.FromResult<Guid?>(Guid.Empty));
        var fault = await ReaderAsync(w, team: _ => throw new TimeoutException());
        w.Questions.Clear();

        await empty.Invoking(r => r.ReadAsync([Open], Now, CancellationToken.None)).Should().ThrowAsync<IpFactsNotReadException>();
        await fault.Invoking(r => r.ReadAsync([Open], Now, CancellationToken.None)).Should().ThrowAsync<TimeoutException>();
        w.Questions.Should().BeEmpty("the team is asked for before the first row");
    }

    [Fact]
    public async Task TheTeam_IsAskedForOnce_AndAgainBeforeTheResultsAreStored()
    {
        var asked = 0;
        var reader = await ReaderAsync(Scene().World, team: _ => Task.FromResult<Guid?>(++asked > 0 ? SecureTeam : null));

        var page = await reader.ReadAsync(Everyone, Now, CancellationToken.None);
        asked.Should().Be(1);
        await reader.StillOrdinaryAsync(page, CancellationToken.None);
        asked.Should().Be(2);
    }

    // ── A record that changes while the page is read ────────────────────────────────────────────

    /// <summary>Each happens after the ids were cleared and before the first fact is read, and names a record that was not cleared.</summary>
    private static readonly Dictionary<string, Action<InMemoryEntityWorld>> Between = new()
    {
        ["a child"] = w => w.Row(RightTable, Added)["sprk_parentrightid"] = Ref(RightTable, Open),
        ["a link from it"] = w => AddLink(w, Open, Added),
        ["a link into it"] = w => AddLink(w, Added, Open),
        ["a link of its parent"] = w => AddLink(w, Parent, Added),
        ["another parent"] = w => w.Row(RightTable, Open)["sprk_parentrightid"] = Ref(RightTable, Added),
        ["another parent of the end of a link"] = w => w.Row(RightTable, ReadableTarget)["sprk_parentrightid"] = Ref(RightTable, Added),
        ["another family"] = w => w.Row(RightTable, Open)["sprk_familyid"] = Ref(FamilyTable, AddedFamily),
        ["another family of the end of a link"] = w => w.Row(RightTable, ReadableTarget)["sprk_familyid"] = Ref(FamilyTable, AddedFamily),
        ["another family of a child"] = w => w.Row(RightTable, Child)["sprk_familyid"] = Ref(FamilyTable, AddedFamily),
        ["another first filing right"] = w => w.Row(FamilyTable, FamilyId)["sprk_firstfilingrightid"] = Ref(RightTable, Added),
        ["a renewal row that names another right"] = w => w.Row(RenewalTable, IpRenewalRowId.RowIdOf(Open, null, 2))["sprk_rightid"] = Ref(RightTable, Added),
        ["a renewal row of its parent that names another right"] = w => w.Row(RenewalTable, IpRenewalRowId.RowIdOf(Parent, null, 1))["sprk_rightid"] = Ref(RightTable, Added),
        ["an owner of the right that names another family"] = w =>
            w.Add(OwnershipTable, Guid.NewGuid(), ("sprk_rightid", Ref(RightTable, Open)), ("sprk_familyid", Ref(FamilyTable, AddedFamily))),
    };

    public static TheoryData<string, bool> BetweenNames()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in Between.Keys)
        {
            data.Add(name, true);
            data.Add(name, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BetweenNames))]
    public async Task ARecordAddedAfterTheIdsWereCleared_LeavesTheRightOut_AndIsNotRead(string name, bool restricted)
    {
        var scenario = Scene();
        var w = scenario.World;
        if (restricted)
        {
            Restrict(w.Row(RightTable, Added), "secure");
            Restrict(w.Row(FamilyTable, AddedFamily), "secure");
        }

        var reader = await ReaderAsync(w);
        BeforeTheFacts(w, () => Between[name](w));
        w.Questions.Clear();

        var page = await reader.ReadAsync([Open, Alone], Now, CancellationToken.None);

        page.LeftOut.Should().Be(1);
        page.NotRead.Should().BeEmpty();
        page.Items.Select(i => i.RightId).Should().Equal(Alone);
        AssertNoFactAsked(w, Added);
        AssertNoFactAsked(w, AddedFamily);
    }

    private static readonly Dictionary<string, Action<InMemoryEntityWorld>> Gone = new()
    {
        ["the right"] = w => w.Remove(RightTable, Open),
        ["its parent, and it names none now"] = w =>
        {
            w.Row(RightTable, Open).Attributes.Remove("sprk_parentrightid");
            w.Remove(RightTable, Parent);
        },
        ["the end of a link"] = w => w.Remove(RightTable, WalledTarget),
        ["the parent that a filing date is judged by"] = w => w.Remove(RightTable, OriginOfTarget),
    };

    public static TheoryData<string> GoneNames() => new(Gone.Keys);

    [Theory]
    [MemberData(nameof(GoneNames))]
    public async Task ARowThatIsGoneWhenTheFactsAreRead_MakesTheRightNotRead_NotADocumentWithoutIt(string name)
    {
        var w = Scene().World;
        var reader = await ReaderAsync(w);
        BeforeTheFacts(w, () => Gone[name](w));

        var page = await reader.ReadAsync([Open, Alone], Now, CancellationToken.None);

        page.NotRead.Should().Equal(Open);
        page.LeftOut.Should().Be(0);
        page.Items.Select(i => i.RightId).Should().Equal(Alone);
    }

    [Fact]
    public async Task AFamilyThatHasNoRow_AndAReferenceRowThatWasNotLoaded_Throw()
    {
        var w = Scene().World;
        var reader = await ReaderAsync(w);
        BeforeTheFacts(w, () => w.Remove(FamilyTable, FamilyId));
        await reader.Invoking(r => r.ReadAsync([Open], Now, CancellationToken.None)).Should().ThrowAsync<IpFactsNotReadException>();

        var other = Scene().World;
        var before = await ReaderAsync(other);
        other.Row(RightTable, Open)["sprk_stageid"] = Ref("sprk_ipstage_ref", Id(98));
        await before.Invoking(r => r.ReadAsync([Open], Now, CancellationToken.None)).Should().ThrowAsync<IpFactsNotReadException>();
    }

    // ── Before the results are stored ───────────────────────────────────────────────────────────

    public static TheoryData<string, Guid> WhatWentIn() => new()
    {
        { RightTable, Open }, { RightTable, Parent }, { RightTable, Child }, { RightTable, ReadableTarget }, { RightTable, WalledTarget }, { RightTable, OriginOfTarget },
        { FamilyTable, FamilyId }, { FamilyTable, OtherFamilyId },
    };

    [Theory]
    [MemberData(nameof(WhatWentIn))]
    public async Task ARecordRestrictedAfterItWasRead_KeepsTheResultFromBeingStored(string table, Guid id)
    {
        var w = Scene().World;
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync([Open, Alone], Now, CancellationToken.None);
        w.Questions.Clear();
        (await reader.StillOrdinaryAsync(page, CancellationToken.None)).Items.Should().Equal(page.Items);

        Restrict(w.Row(table, id), "Restricted");

        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [Alone], [], leftOut: 1);
        w.Questions.SelectMany(q => q.Columns).Should().BeSubsetOf(RestrictionColumns);
    }

    [Fact]
    public async Task AnotherSecureTeam_OrARightThatIsGone_KeepsTheResultFromBeingStored()
    {
        var w = Scene().World;
        var team = SecureTeam;
        var reader = await ReaderAsync(w, team: _ => Task.FromResult<Guid?>(team));
        var page = await reader.ReadAsync([Open, Alone], Now, CancellationToken.None);

        w.Row(RightTable, ReadableTarget)["owningteam"] = Ref("team", Id(30));
        team = Id(30);
        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [Alone], [], leftOut: 1);

        w.Remove(RightTable, Alone);
        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [], [Alone], leftOut: 1);

        // Of a right whose row went in, a row that is gone is a right that cannot be told.
        w.Row(RightTable, ReadableTarget)["owningteam"] = Ref("team", OrdinaryTeam);
        w.Remove(RightTable, WalledTarget);
        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [], [Alone], leftOut: 1);
    }

    /// <summary>What happens to a right after its page was read, whether it is an item of a page still to be stored, and what becomes of it.</summary>
    private static readonly Dictionary<string, (Action<InMemoryEntityWorld> Change, bool Stored, bool NotRead)> Moves = new()
    {
        ["nothing"] = (_ => { }, true, false),
        ["another family"] = (w => Move(w, FamilyColumn, AddedFamily), false, true),
        ["another family, and the one it had is restricted now"] = (w =>
        {
            Move(w, FamilyColumn, AddedFamily);
            Restrict(w.Row(FamilyTable, AloneFamily), "secure");
        }, false, true),
        ["another family that is restricted"] = (w =>
        {
            Move(w, FamilyColumn, AddedFamily);
            Restrict(w.Row(FamilyTable, AddedFamily), "secure");
        }, false, false),
        ["no family"] = (w => Move(w, FamilyColumn, null), false, false),
        ["another parent"] = (w => Move(w, ParentColumn, OriginOfTarget), false, true),
        ["another parent, and the one it had is restricted now"] = (w =>
        {
            Move(w, ParentColumn, OriginOfTarget);
            Restrict(w.Row(RightTable, Added), "secure");
        }, false, false),
        ["another parent that is restricted"] = (w =>
        {
            Move(w, ParentColumn, OriginOfTarget);
            Restrict(w.Row(RightTable, OriginOfTarget), "secure");
        }, false, false),
        ["no parent"] = (w => Move(w, ParentColumn, null), false, true),
    };

    public static TheoryData<string> MoveNames() => new(Moves.Keys);

    [Theory]
    [MemberData(nameof(MoveNames))]
    public async Task ARightThatMovedAfterItWasRead_IsNotStored_AndTheNextRunReadsIt(string name)
    {
        var w = Scene().World;
        Move(w, ParentColumn, Added);
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync([Alone, ReadableTarget], Now, CancellationToken.None);
        page.Items.Select(i => (i.RightId, i.ParentId, i.FamilyId)).Should().Equal((Alone, Added, AloneFamily), (ReadableTarget, OriginOfTarget, OtherFamilyId));

        // The other right of the page has to do with none that a case changes, but where its parent becomes restricted.
        var (change, stored, notRead) = Moves[name];
        change(w);
        var otherStays = name != "another parent that is restricted";

        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None),
            [.. stored ? new[] { Alone } : [], .. otherStays ? new[] { ReadableTarget } : []], notRead ? [Alone] : [], leftOut: (stored || notRead ? 0 : 1) + (otherStays ? 0 : 1));
    }

    [Fact]
    public async Task ARightWithoutAParent_IsStoredWhileItHasNone_AndNotWhenItGotOne()
    {
        var w = Scene().World;
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync([Alone], Now, CancellationToken.None);
        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [Alone], [], leftOut: 0);

        Move(w, ParentColumn, Added);

        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [], [Alone], leftOut: 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARightWithoutAFamily_IsLeftOut_UntilItHasAnOrdinaryOne(bool restricted)
    {
        var w = Scene().World;
        Move(w, FamilyColumn, null);
        var page = await (await ReaderAsync(w)).ReadAsync([Alone], Now, CancellationToken.None);
        page.Items.Should().BeEmpty();
        page.LeftOut.Should().Be(1);

        Move(w, FamilyColumn, AddedFamily);
        if (restricted)
            Restrict(w.Row(FamilyTable, AddedFamily), "secure");

        page = await (await ReaderAsync(w)).ReadAsync([Alone], Now, CancellationToken.None);
        page.Items.Select(i => i.RightId).Should().Equal(restricted ? [] : [Alone]);
        page.LeftOut.Should().Be(restricted ? 1 : 0);
    }

    private static void Move(InMemoryEntityWorld w, string column, Guid? to)
    {
        w.Row(RightTable, Alone).Attributes.Remove(column);
        if (to is { } id)
            w.Row(RightTable, Alone)[column] = Ref(column == FamilyColumn ? FamilyTable : RightTable, id);
    }

    private static void AssertToStore(IpFactPageToStore answer, Guid[] stored, Guid[] notRead, int leftOut)
    {
        answer.Items.Select(i => i.RightId).Should().Equal(stored);
        answer.NotRead.Should().Equal(notRead);
        answer.LeftOut.Should().Be(leftOut);
    }

    // ── The priority claim of a right two steps up ──────────────────────────────────────────────

    /// <summary>What is stored about the PCT application two steps above <see cref="Alone"/>, and the answer.</summary>
    private static readonly Dictionary<string, (Action<InMemoryEntityWorld> Change, string? Code)> PriorityClaims = new()
    {
        ["nothing"] = (_ => { }, null),
        ["a claimed link"] = (w => IpFactSourcePriorityClaimTests.Claim(w), "CLAIMED"),
        ["a claimed link to a right outside the portfolio"] = (w => IpFactSourcePriorityClaimTests.ClaimOf(w, null), "CLAIMED"),
        ["a link that is not claimed"] = (w => IpFactSourcePriorityClaimTests.Claim(w, claimed: false), null),
        ["no priority is stated"] = (w => IpFactSourcePriorityClaimTests.State(w, 100000001), "NONE"),
        ["no priority is stated, and there is a claimed link"] = (w =>
        {
            IpFactSourcePriorityClaimTests.State(w, 100000001);
            IpFactSourcePriorityClaimTests.Claim(w);
        }, null),
        ["a wizard run that is pending"] = (w => IpFactSourcePriorityClaimTests.AddRun(w, IpFactSourcePriorityClaimTests.Pct, 100000001), null),
        ["a wizard run that has completed"] = (w => IpFactSourcePriorityClaimTests.AddRun(w, IpFactSourcePriorityClaimTests.Pct, 100000002), null),
    };

    public static TheoryData<string> PriorityClaimNames() => new(PriorityClaims.Keys);

    [Theory]
    [MemberData(nameof(PriorityClaimNames))]
    public async Task ThePriorityClaimOfARightTwoStepsUp_GivesTheDocumentOfTheFactSource_AndNoFactOfTheLinksEndIsAskedFor(string name)
    {
        var scenario = ValidationScene();
        var (change, code) = PriorityClaims[name];
        change(scenario.World);

        await AssertSameDocumentsAsync(scenario, Alone, Open);

        var reader = await ReaderAsync(scenario.World);
        scenario.World.Questions.Clear();
        var item = (await reader.ReadAsync([Alone], Now, CancellationToken.None)).Items.Single();
        PriorityClaimOf(item).Should().Be(code);
        item.Document.TryGetProperty("unavailableFacts", out _).Should().Be(name == "a wizard run that is pending");
        item.Rights.Contains(IpFactSourcePriorityClaimTests.Earlier).Should().Be(scenario.World.IdsOf(LinkTable).Select(id => scenario.World.Row(LinkTable, id)).Any(l =>
            l.GetAttributeValue<bool>("sprk_claimed") && l.GetAttributeValue<EntityReference>("sprk_torightid")?.Id == IpFactSourcePriorityClaimTests.Earlier));
        AssertNoFactAsked(scenario.World, IpFactSourcePriorityClaimTests.Earlier);
        scenario.World.Questions.Where(q => q.Table == RenewalTable).SelectMany(q => q.Named).Should().NotContain(IpFactSourcePriorityClaimTests.Pct);
    }

    [Theory]
    [InlineData("secure", false)]
    [InlineData("Restricted", false)]
    [InlineData("secure team", false)]
    [InlineData("secure", true)]
    public async Task ARightWhosePriorityClaimLinkNamesARestrictedRight_IsOnlyCounted_AndNoFactOfThatRightIsAskedFor(string how, bool theFamily)
    {
        var scenario = ValidationScene();
        var w = scenario.World;
        IpFactSourcePriorityClaimTests.Claim(w);
        w.Row(RightTable, IpFactSourcePriorityClaimTests.Earlier)[FamilyColumn] = Ref(FamilyTable, AddedFamily);
        (await (await ReaderAsync(w)).ReadAsync([Alone], Now, CancellationToken.None)).Items.Should().ContainSingle("the record is ordinary before the change");
        Restrict(theFamily ? w.Row(FamilyTable, AddedFamily) : w.Row(RightTable, IpFactSourcePriorityClaimTests.Earlier), how);
        var log = new Log();
        var reader = await ReaderAsync(w, log: log);
        w.Questions.Clear();

        var page = await reader.ReadAsync([Alone, Open], Now, CancellationToken.None);

        page.LeftOut.Should().Be(1);
        page.NotRead.Should().BeEmpty();
        page.Items.Select(i => i.RightId).Should().Equal(Open);
        AssertNoFactAsked(w, IpFactSourcePriorityClaimTests.Earlier);
        w.Questions.Where(q => q.Rows.Contains(Alone)).SelectMany(q => q.Columns).Should().BeSubsetOf([.. RestrictionColumns, "sprk_filingtypeid"]);
        log.Text.Should().NotContain(Alone.ToString("D")).And.NotContain(IpFactSourcePriorityClaimTests.Earlier.ToString("D"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARightThatAPriorityClaimLinkNamesOnlyAfterTheIdsWereCleared_LeavesTheRightOut_AndIsNotRead(bool theTypeChanges)
    {
        var w = ValidationScene().World;
        var type = w.Row(RightTable, Alone)["sprk_filingtypeid"];
        if (theTypeChanges)
        {
            // Another right answers until the filing type is the validation's again.
            w.Row(RightTable, Alone)["sprk_filingtypeid"] = Ref("sprk_ipfilingtype_ref", OwnType);
            IpFactSourcePriorityClaimTests.Claim(w);
        }

        var reader = await ReaderAsync(w);
        BeforeTheFacts(w, () =>
        {
            if (theTypeChanges)
                w.Row(RightTable, Alone)["sprk_filingtypeid"] = type;
            else
                IpFactSourcePriorityClaimTests.Claim(w);
        });
        w.Questions.Clear();

        var page = await reader.ReadAsync([Alone, Open], Now, CancellationToken.None);

        page.LeftOut.Should().Be(1);
        page.Items.Select(i => i.RightId).Should().Equal(Open);
        AssertNoFactAsked(w, IpFactSourcePriorityClaimTests.Earlier);
    }

    [Fact]
    public async Task TheEndOfAPriorityClaimLinkRestrictedAfterItWasRead_KeepsTheResultFromBeingStored()
    {
        var w = ValidationScene().World;
        IpFactSourcePriorityClaimTests.Claim(w);
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync([Alone, Open], Now, CancellationToken.None);
        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [Alone, Open], [], leftOut: 0);

        Restrict(w.Row(RightTable, IpFactSourcePriorityClaimTests.Earlier), "Restricted");

        AssertToStore(await reader.StillOrdinaryAsync(page, CancellationToken.None), [Open], [], leftOut: 1);
    }

    /// <summary>The scene, with <see cref="Alone"/> a validation of a European patent, <see cref="Added"/>, that entered from the PCT; all of it ordinary.</summary>
    private static IpFactsScenario ValidationScene()
    {
        var scenario = Scene();
        IpFactSourcePriorityClaimTests.ValidationFromThePct(scenario, Alone, Added);
        MakeOrdinary(scenario.World);
        return scenario;
    }

    private static string? PriorityClaimOf(IpFactPageItem item) => item.Document.GetProperty("priorityClaim").GetProperty("code").GetString();

    // ── A read that is not whole ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryReadFollowsItsPages_AndTheDocumentsAreTheSame()
    {
        var scenario = Scene();
        AddRun(scenario.World, 100000001, FamilyId);
        AddRun(scenario.World, 100000001, AloneFamily, Id(40));
        scenario.World.Row(RightTable, Alone)["sprk_filingbatchid"] = Id(40).ToString("D");
        IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Parent, 1)));
        scenario.World.PageSize = 1;

        await AssertSameDocumentsAsync(scenario);

        var tables = scenario.World.Questions.Select(q => q.Table).Distinct().ToList();
        tables.Should().HaveCount(14).And.Contain(RecordTable);
        scenario.World.Questions.Where(q => q.Page == 2).Select(q => q.Table).Distinct().Should().BeEquivalentTo(tables);
    }

    [Theory]
    [InlineData("breaks off")]
    [InlineData("no answer")]
    [InlineData("a fault")]
    public async Task EachQueryThatIsNotAnsweredWhole_Throws_AndNamesNoRecord(string how)
    {
        async Task<int> RunAsync(int broken)
        {
            var w = Scene().World;
            AddRun(w, 100000001, FamilyId);
            var number = 0;
            w.AnswerFault = (_, answer) =>
            {
                if (number++ != broken)
                    return answer;
                if (how == "no answer")
                    return null;
                if (how == "a fault")
                    throw new TimeoutException();
                return new EntityCollection([.. answer.Entities.SkipLast(1)]) { MoreRecords = true };
            };
            var reader = await ReaderAsync(w);
            await reader.StillOrdinaryAsync(await reader.ReadAsync([Open, Alone], Now, CancellationToken.None), CancellationToken.None);
            return number;
        }

        var queries = await RunAsync(-1);
        queries.Should().BeGreaterThan(20);
        for (var broken = 0; broken < queries; broken++)
        {
            var thrown = await FluentActions.Awaiting(() => RunAsync(broken)).Should().ThrowAsync<Exception>($"query {broken} of {queries} was not answered whole");
            if (how != "a fault")
                thrown.Which.Should().BeOfType<IpFactsNotReadException>();
            thrown.Which.Message.Should().NotMatchRegex("[0-9a-f]{8}-");
        }
    }

    [Theory]
    [InlineData("an empty page before the last")]
    [InlineData("no cookie")]
    [InlineData("the same cookie again")]
    [InlineData("pages without end")]
    public async Task ARead_EndsInAnException_WhenItsPagesDoNotEnd(string how)
    {
        var w = new InMemoryEntityWorld();
        var pages = 0;
        w.AnswerFault = (_, _) => new EntityCollection([.. how.StartsWith("an empty", StringComparison.Ordinal) ? Array.Empty<Entity>() : [new Entity(RightTable, Guid.NewGuid())]])
        {
            MoreRecords = true,
            PagingCookie = how switch { "no cookie" => null, "the same cookie again" => "same", _ => $"{pages++}" },
        };

        await FluentActions.Awaiting(() => WholeRead.RowsAsync(w.Entities.Object, new QueryExpression(RightTable), CancellationToken.None))
            .Should().ThrowAsync<IpFactsNotReadException>();

        w.Questions.Should().HaveCount(how switch { "the same cookie again" => 2, "pages without end" => WholeRead.MaxPages, _ => 1 });
    }

    [Fact]
    public async Task ARead_GivesEveryRowOnce_ShowsAnIdWithoutARow_AndRefusesATop()
    {
        var w = new InMemoryEntityWorld { PageSize = 150 };
        var ids = Enumerable.Range(100, 401).Select(Id).ToList();
        foreach (var id in ids.Skip(1))
            w.Add(RightTable, id);

        var rows = await WholeRead.ByIdsAsync(w.Entities.Object, RightTable, "sprk_iprightid", ["sprk_familyid"], ids.Concat(ids), CancellationToken.None);

        rows.Keys.Should().BeEquivalentTo(ids.Skip(1));
        w.Questions.Select(q => (q.Named.Count, q.Page)).Should().Equal((200, 1), (200, 2), (200, 1), (200, 2), (1, 1));
        await FluentActions.Awaiting(() => WholeRead.RowsAsync(w.Entities.Object, new QueryExpression(RightTable) { TopCount = 1 }, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
    }

    /// <summary>The Decision Records and their check are read by IP's own reader, which sends its own queries: one of them asks for the first two users of an application id.</summary>
    [Theory]
    [InlineData("breaks off", false)]
    [InlineData("no answer", false)]
    [InlineData("a fault", false)]
    [InlineData("no answer", true)]
    [InlineData("a fault", true)]
    public async Task ADecisionRecordOrItsChanger_ThatWasNotReadWhole_Throws(string how, bool theChanger)
    {
        var scenario = Scene();
        var w = scenario.World;
        var (application, user) = (Id(50), Id(51));
        w.Add("systemuser", user, ("applicationid", application));
        w.Row(RecordTable, w.IdsOf(RecordTable).Single())["modifiedby"] = Ref("systemuser", user);
        var ids = new HashSet<Guid> { application };
        var whole = await (await ReaderAsync(w, bffApplicationIds: ids)).ReadAsync([Open], Now, CancellationToken.None);
        whole.Items[0].Document.GetRawText().Should().Be(await OfTheFactSourceAsync(scenario, Open, ids));

        w.AnswerFault = (query, answer) => query.EntityName != (theChanger ? "systemuser" : RecordTable) ? answer
            : how switch
            {
                "no answer" => null,
                "a fault" => throw new TimeoutException(),
                _ => new EntityCollection([.. answer.Entities]) { MoreRecords = true },
            };

        var reader = await ReaderAsync(w, bffApplicationIds: ids);
        await reader.Invoking(r => r.ReadAsync([Open], Now, CancellationToken.None)).Should().ThrowAsync<IpFactsNotReadException>();
    }

    /// <summary>With two applications of the BFF, a cut-off look-up of the first must not pass as "no such user" and make the change that of a stranger.</summary>
    [Fact]
    public async Task ACutOffLookUpOfOneOfTwoApplications_Throws_AndIsNotAStrangersChange()
    {
        var scenario = Scene();
        var w = scenario.World;
        var (first, second, user, other) = (Id(50), Id(51), Id(52), Id(53));
        w.Add("systemuser", user, ("applicationid", first));
        w.Add("systemuser", other, ("applicationid", second));
        w.Row(RecordTable, w.IdsOf(RecordTable).Single())["modifiedby"] = Ref("systemuser", user);
        w.AnswerFault = (query, answer) => query.EntityName == "systemuser" && answer.Entities.Any(u => u.Id == user) ? new EntityCollection { MoreRecords = true } : answer;

        var reader = await ReaderAsync(w, bffApplicationIds: new HashSet<Guid> { first, second });
        await reader.Invoking(r => r.ReadAsync([Open], Now, CancellationToken.None)).Should().ThrowAsync<IpFactsNotReadException>();
    }

    [Fact]
    public async Task AQueryWithATop_IsSentAsItIs_AndNoAnswerOrACutOffOneThrows()
    {
        var w = new InMemoryEntityWorld();
        foreach (var number in Enumerable.Range(100, 3))
            w.Add(RightTable, Id(number));
        var service = WholeRead.Over(w.Entities.Object);
        w.AnswerFault = (_, answer) => new EntityCollection([.. answer.Entities]) { MoreRecords = true };

        var firstTwo = await service.RetrieveMultipleAsync(new QueryExpression(RightTable) { TopCount = 2 });

        firstTwo.Entities.Should().HaveCount(2);
        firstTwo.MoreRecords.Should().BeTrue("the caller judges it");
        w.Questions.Should().ContainSingle().Which.Page.Should().Be(0, "a query cannot have a top and pages");
        foreach (var answer in new[] { null, new EntityCollection { MoreRecords = true }, new EntityCollection([new Entity(RightTable, Id(100))]) { MoreRecords = true } })
        {
            w.AnswerFault = (_, _) => answer;
            await service.Invoking(s => s.RetrieveMultipleAsync(new QueryExpression(RightTable) { TopCount = 2 })).Should().ThrowAsync<IpFactsNotReadException>();
        }
    }

    [Fact]
    public void AnOwnerWithoutAnAnswerAboutItsReinstatement_IsSeen()
    {
        var answers = new Dictionary<Guid, IpLastingReinstatement> { [Open] = new IpLastingReinstatement.None() };

        IpFactPageReader.EveryOwnerIsAnswered([Open], answers).Should().BeTrue();
        IpFactPageReader.EveryOwnerIsAnswered([Open, Parent], answers).Should().BeFalse();
    }

    // ── The number of queries, and the names ────────────────────────────────────────────────────

    [Theory]
    [InlineData(1, 15)]
    [InlineData(5, 15)]
    [InlineData(10, 16)]
    [InlineData(50, 24)]
    public async Task ThePagesQueries_DoNotGrowWithItsRights_ButForTheRenewalRows(int count, int queries)
    {
        var scenario = new IpFactsScenario();
        var rights = Enumerable.Range(1000, count).Select(Id).ToList();
        foreach (var right in rights)
            scenario.AddRight(right, OtherFamilyId, "2026-01-01");
        MakeOrdinary(scenario.World);
        var reader = await ReaderAsync(scenario.World);
        scenario.World.Questions.Clear();

        var page = await reader.ReadAsync(rights, Now, CancellationToken.None);

        page.Items.Should().HaveCount(count);
        scenario.World.Questions.Count.Should().Be(queries);
        scenario.World.Questions.Count(q => q.Table == RenewalTable).Should().Be((count + 4) / 5);
        scenario.World.Questions.Max(q => q.Named.Count).Should().BeLessThanOrEqualTo(5 * (1 + IpRenewalRowId.MaxPeriod), "SQL Server takes at most 2,100 parameters in one query");
    }

    [Fact]
    public async Task TheQueriesForThePriorityClaimTwoStepsUp_DoNotGrowWithTheRights()
    {
        // Each right with a European patent, a PCT application and a claimed link of its own. The renewal rows are asked for five owners at a time.
        var scenario = Scene();
        var w = scenario.World;
        IpFactSourcePriorityClaimTests.ValidationFromThePct(scenario, Alone, Added);
        EntityReference TypeOf(Guid right) => w.Row(RightTable, right).GetAttributeValue<EntityReference>("sprk_filingtypeid");
        var rights = Enumerable.Range(1000, 5).Select(Id).ToList();
        foreach (var (right, number) in rights.Select((right, n) => (right, n)))
        {
            var (patent, pct, earlier) = (Id(1100 + number), Id(1200 + number), Id(1300 + number));
            scenario.AddRight(right, OtherFamilyId, "2024-09-01", ("sprk_filingtypeid", TypeOf(Alone)), (ParentColumn, Ref(RightTable, patent)));
            scenario.AddRight(patent, OtherFamilyId, "2024-09-01", ("sprk_filingtypeid", TypeOf(Added)), (ParentColumn, Ref(RightTable, pct)));
            scenario.AddRight(pct, OtherFamilyId, "2024-09-01", ("sprk_filingtypeid", TypeOf(IpFactSourcePriorityClaimTests.Pct)));
            scenario.AddRight(earlier, OtherFamilyId, "2023-09-01");
            AddLink(w, pct, earlier);
        }

        MakeOrdinary(w);
        var reader = await ReaderAsync(w);
        async Task<int> QueriesAsync(int count)
        {
            w.Questions.Clear();
            var page = await reader.ReadAsync(rights.Take(count).ToList(), Now, CancellationToken.None);
            page.Items.Should().HaveCount(count).And.OnlyContain(i => PriorityClaimOf(i) == "CLAIMED");
            return w.Questions.Count(q => q.Table != RenewalTable);
        }

        (await QueriesAsync(5)).Should().Be(await QueriesAsync(1));
    }

    [Fact]
    public async Task TheReferenceRows_AreReadOnceForARun()
    {
        var w = Scene().World;
        var reader = await ReaderAsync(w);
        var loaded = w.Questions.Select(q => q.Table).ToList();
        loaded.Should().OnlyHaveUniqueItems().And.HaveCount(5);
        w.Questions.Clear();

        await reader.ReadAsync(Everyone, Now, CancellationToken.None);
        await reader.ReadAsync([Alone], Now, CancellationToken.None);

        w.Questions.Select(q => q.Table).Should().NotIntersectWith(loaded);
    }

    [Fact]
    public void TheNamesOfAWizardRun_AreThoseOfItsWriter()
    {
        IpWizardRunRows.Table.Should().Be(IpWizardRunWriter.Table);
        IpWizardRunRows.Columns.Should().Equal(IpWizardRunWriter.RunIdColumn, IpWizardRunWriter.FamilyColumn, IpWizardRunWriter.StatusColumn);
        IpWizardRunRows.CompletedStatus.Should().Be((int)IpWizardRunStatus.Completed);
    }

    // ── The stage ───────────────────────────────────────────────────────────────────────────────

    /// <summary>The full scenario, all of it ordinary, with a right that has to do with no other, two records a case can bring in, and reference rows that nothing names.</summary>
    private static IpFactsScenario Scene()
    {
        var s = FullScenario(null);
        var w = s.World;
        w.Add(FamilyTable, AloneFamily, ("sprk_iptype", Opt(659490000)));
        w.Add(FamilyTable, AddedFamily, ("sprk_iptype", Opt(659490000)));
        s.AddRight(Alone, AloneFamily, "2026-02-01");
        s.AddRight(Added, OtherFamilyId, "2023-02-01");
        w.Add("sprk_iptrademarkclass", Guid.NewGuid(), ("sprk_rightid", Ref(RightTable, Alone)), ("sprk_niceclass", 25));
        w.Add("sprk_ipdesignitem", Guid.NewGuid(), ("sprk_rightid", Ref(RightTable, Alone)), ("sprk_itemnumber", 1));
        w.Add(OwnershipTable, Guid.NewGuid(), ("sprk_familyid", Ref(FamilyTable, FamilyId)), ("sprk_rightid", Ref(RightTable, Walled)), ("sprk_ownershiprole", Opt(100000001)));

        // Their release is in no document: a document states the release of the rows it names.
        w.Add("sprk_ipfilingtype_ref", OwnType, ("sprk_code", "US-PAT"), ("sprk_route", Opt(659490000)), ("sprk_contentversion", "ip-ref-other.1"));
        w.Add("sprk_ipclosedreason_ref", ClosedReason, ("sprk_code", "ABANDONED"), ("sprk_continuedinlaterfilings", true), ("sprk_contentversion", "ip-ref-other.2"));
        foreach (var table in new[] { "sprk_ipstage_ref", "sprk_ipclosedreason_ref", "sprk_iplinktype_ref", "sprk_countryregion_ref" })
            w.Add(table, Guid.NewGuid(), ("sprk_code", "UNUSED"), ("sprk_contentversion", "ip-ref-other.3"));
        MakeOrdinary(w);
        return s;
    }

    /// <summary>Makes every right and family that is stored now ordinary.</summary>
    internal static void MakeOrdinary(InMemoryEntityWorld w)
    {
        foreach (var row in new[] { RightTable, FamilyTable }.SelectMany(table => w.IdsOf(table).Select(id => w.Row(table, id))))
        {
            row["sprk_issecure"] = false;
            row["owningteam"] = Ref("team", OrdinaryTeam);
        }
    }

    private static void Restrict(Entity row, string how)
    {
        switch (how)
        {
            case "secure": row["sprk_issecure"] = true; break;
            case "Restricted": row["sprk_accesspermission"] = new OptionSetValue(AccessPermissionLevels.Restricted); break;
            case "secure team": row["owningteam"] = Ref("team", SecureTeam); break;
            default: throw new ArgumentOutOfRangeException(nameof(how), how, null);
        }
    }

    /// <summary>Gives <see cref="Open"/> as many parents as said, <see cref="Parent"/> the first.</summary>
    private static void AddParents(InMemoryEntityWorld w, int count)
    {
        var below = w.Row(RightTable, Parent);
        for (var number = 2; number <= count; number++)
        {
            var next = w.Add(RightTable, Id(200 + number), ("sprk_familyid", Ref(FamilyTable, FamilyId)), ("sprk_issecure", false), ("owningteam", Ref("team", OrdinaryTeam)));
            below["sprk_parentrightid"] = Ref(RightTable, next.Id);
            below = next;
        }
    }

    private static void AddLink(InMemoryEntityWorld w, Guid from, Guid to) => w.Add(LinkTable, Guid.NewGuid(),
        ("sprk_fromrightid", Ref(RightTable, from)), ("sprk_torightid", Ref(RightTable, to)), ("sprk_linktypeid", Ref("sprk_iplinktype_ref", PriorityType)), ("sprk_claimed", true));

    private static void AddRun(InMemoryEntityWorld w, long? status, Guid? family, Guid? runId = null) => w.Add(RunTable, Guid.NewGuid(),
        ("sprk_runid", (runId ?? RunId).ToString("D")), ("sprk_status", status is { } s ? Opt(s) : null), ("sprk_regardingipfamily", family is { } f ? Ref(FamilyTable, f) : null));

    /// <summary>Does <paramref name="change"/> once, when the first query for a right's facts is about to be answered.</summary>
    private static void BeforeTheFacts(InMemoryEntityWorld w, Action change)
    {
        var done = false;
        w.QueryFault = query =>
        {
            if (done || query.EntityName != RightTable || !query.ColumnSet.Columns.Contains("sprk_lifecycle"))
                return;
            done = true;
            change();
        };
    }

    /// <summary>The two reads of <see cref="WholeReadService"/>. Every other member of the interface is asked by the test below, one that is added later too.</summary>
    private static bool IsARead(MethodInfo member) =>
        member.Name == nameof(IGenericEntityService.RetrieveAsync)
        || member.Name == nameof(IGenericEntityService.RetrieveMultipleAsync) && member.GetParameters()[0].ParameterType == typeof(QueryExpression);

    public static TheoryData<string> NotReads() =>
        new(typeof(IGenericEntityService).GetInterfaces().Append(typeof(IGenericEntityService)).SelectMany(t => t.GetMethods()).Where(m => !IsARead(m)).Select(m => m.ToString()!));

    [Theory(DisplayName = "414c: every member of the service but the two reads throws, and nothing of it reaches the connection")]
    [MemberData(nameof(NotReads))]
    public async Task TheReadService_RefusesEveryOtherMember(string signature)
    {
        var inner = new Mock<IGenericEntityService>(MockBehavior.Loose);
        var member = typeof(IGenericEntityService).GetInterfaces().Append(typeof(IGenericEntityService)).SelectMany(t => t.GetMethods()).Single(m => m.ToString() == signature);
        var arguments = member.GetParameters().Select(p => p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();

        await FluentActions.Awaiting(async () =>
        {
            try
            {
                await (Task)member.Invoke(WholeRead.Over(inner.Object), arguments)!;
            }
            catch (TargetInvocationException ex)
            {
                throw ex.InnerException!;
            }
        }).Should().ThrowAsync<NotSupportedException>();
        inner.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "414c: reinstatements that are read over another connection than the proven one are refused")]
    [InlineData("the connection without the proof")]
    [InlineData("the connection of another proof")]
    [InlineData("a wrapper around the proven connection")]
    public async Task ReinstatementsOverAnotherConnection_AreRefused(string which)
    {
        var w = new InMemoryEntityWorld();
        var proof = await IpFactProofWorld.OverAsync(w.Entities);
        var references = await IpFactReferenceTables.LoadAsync(proof, CancellationToken.None);
        var other = which switch
        {
            "the connection without the proof" => w.Entities.Object,
            "the connection of another proof" => (await IpFactProofWorld.OverAsync(w.Entities)).Entities,
            _ => WholeRead.Over(proof.Entities),
        };
        IpFactPageReader Over(IGenericEntityService connection) => new(proof, InMemoryEntityWorld.ApplicationIdentity, IpReinstatementSamples.Reader(connection), references,
            _ => Task.FromResult<Guid?>(SecureTeam), NullLogger<IpFactPageReader>.Instance);

        FluentActions.Invoking(() => Over(other)).Should().Throw<ArgumentException>().WithParameterName("reinstatements");
        FluentActions.Invoking(() => Over(proof.Entities)).Should().NotThrow();
    }

    private static async Task<IpFactPageReader> ReaderAsync(
        InMemoryEntityWorld w, Guid? me = null, Func<CancellationToken, Task<Guid?>>? team = null, Log? log = null, IReadOnlySet<Guid>? bffApplicationIds = null)
    {
        var proof = await IpFactProofWorld.OverAsync(w.Entities);
        return new(proof, me ?? InMemoryEntityWorld.ApplicationIdentity,
            IpReinstatementSamples.Reader(proof.Entities, logger: log?.For<IpReinstatementReader>(), bffApplicationIds: bffApplicationIds),
            await IpFactReferenceTables.LoadAsync(proof, CancellationToken.None),
            team ?? (_ => Task.FromResult<Guid?>(SecureTeam)), log?.For<IpFactPageReader>() ?? NullLogger<IpFactPageReader>.Instance);
    }

    private static async Task<string> OfTheFactSourceAsync(IpFactsScenario scenario, Guid right, IReadOnlySet<Guid>? bffApplicationIds = null)
    {
        var read = await SourceFor(scenario, s => s.Insider(), bffApplicationIds: bffApplicationIds).Source.ReadAsync(right, Now, FactCaller.ForBackgroundRun());
        read.Status.Should().Be(IpFactReadStatus.Found);
        return read.Document!.Value.GetRawText();
    }

    private static async Task AssertSameDocumentsAsync(IpFactsScenario scenario, params Guid[] rights)
    {
        var asked = rights.Length > 0 ? rights : Everyone;
        var page = await (await ReaderAsync(scenario.World)).ReadAsync(asked, Now, CancellationToken.None);

        page.NotRead.Should().BeEmpty();
        page.LeftOut.Should().Be(0);
        page.Items.Select(i => i.RightId).Should().Equal(asked);
        foreach (var item in page.Items)
            item.Document.GetRawText().Should().Be(await OfTheFactSourceAsync(scenario, item.RightId));
    }

    /// <summary>No query that names the record, or was answered with it, asked for more than who may read it.</summary>
    private static void AssertNoFactAsked(InMemoryEntityWorld w, Guid id) =>
        w.Questions.Where(q => q.Named.Contains(id) || q.Rows.Contains(id)).SelectMany(q => q.Columns).Should().BeSubsetOf(RestrictionColumns);

    private static Guid Id(int number) => Guid.Parse($"a4143000-0000-4000-8000-{number:D12}");

    /// <summary>Everything that is logged, as text.</summary>
    private sealed class Log
    {
        private readonly List<string> _lines = [];

        internal string Text => string.Join('\n', _lines);

        internal ILogger<T> For<T>() => new Of<T>(_lines);

        private sealed class Of<T>(List<string> lines) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Add($"{logLevel} {formatter(state, exception)} {exception}");
        }
    }
}
