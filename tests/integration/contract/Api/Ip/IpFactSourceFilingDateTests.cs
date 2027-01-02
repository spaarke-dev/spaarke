using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactHarness;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1, contract 1.11.0 and 1.12.0: how <see cref="IpFactSource"/> reads what a filing date that comes from the parent is judged by. The subject's parent comes with the
/// chain; the parent of a link's other end, or of the last loaded ancestor, is read for the judgement only: asked first for a person, in one read, never in the
/// document. The rule itself is in <c>IpFilingDateFactTests</c>.
/// </summary>
/// <remarks>
/// Scope (one justification line): the stated reads and the stated difference between the application, a person who can read the PCT application and one who
/// can't, over the in-memory Dataverse boundary (ADR-038) and the access probe double.
/// </remarks>
public class IpFactSourceFilingDateTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);
    private static readonly Guid Pct = Guid.Parse("a0610000-0000-4000-8000-000000000131");
    private static readonly Guid PctType = Guid.Parse("a0610000-0000-4000-8000-000000000132");
    private static readonly Guid Child = Guid.Parse("a0610000-0000-4000-8000-000000000134");
    private const string RightSet = "sprk_iprights";
    private const string PctRelease = "ip-ref-pct.7";
    private const string OpenFiled = "2026-07-15";
    private const string TargetFiled = "2024-01-15";

    // =====================================================================================
    // The subject and its parent
    // =====================================================================================

    [Fact]
    public async Task AsTheApplication_ThePctApplicationTheEntryAndADisagreement_EachGiveTheStatedDateAndBasis()
    {
        Dates(await ApplicationAsync(ParentOfOpen(OpenFiled))).Should().Be((OpenFiled, "PCT_RECORDED"));
        Dates(await ApplicationAsync(_ => { })).Should().Be((OpenFiled, "ENTERED"), "no parent is recorded");
        Dates(await ApplicationAsync(ParentOfOpen(null))).Should().Be((OpenFiled, "ENTERED"), "the PCT application has no filing date");
        Dates(await ApplicationAsync(ParentOfOpen("2025-01-10"))).Should().Be((null, null), "the two disagree");
        Dates(await ApplicationAsync(s => Parent(s, IpFactsScenario.Open))).Should().Be((null, null), "the parent it names was not found: not 'none recorded'");

        var entered = await ApplicationAsync(s => s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_nationalphaseentrydate"] = InMemoryEntityWorld.Day(OpenFiled));
        Dates(entered).Should().Be((null, null), "the entry day is not the filing date");
    }

    [Fact]
    public async Task AsAPerson_WhoCanReadThePctApplication_TheBasisIsPctRecorded_AndADisagreementIsNoDate()
    {
        Dates(await PersonAsync(ParentOfOpen(OpenFiled), Reads)).Should().Be((OpenFiled, "PCT_RECORDED"));
        Dates(await PersonAsync(ParentOfOpen("2025-01-10"), Reads)).Should().Be((null, null));
    }

    // ── A validation and its European patent ──────────────────────────────────────────────────────────────────────────

    /// <summary>The European patent (the row of <see cref="Pct"/>, with a European filing type) above <paramref name="right"/>, which becomes a validation.</summary>
    private static Action<IpFactsScenario> PatentOf(Guid right, string? filed) => s =>
    {
        var validation = Guid.Parse("a0610000-0000-4000-8000-000000000135");
        AddPct(s, filed);
        var patent = s.World.Row("sprk_ipfilingtype_ref", PctType);
        patent["sprk_code"] = "EP-PAT-APP";
        patent["sprk_route"] = InMemoryEntityWorld.Opt(659490003);
        s.World.Add("sprk_ipfilingtype_ref", validation, ("sprk_code", "XX-PAT-VAL"), ("sprk_route", InMemoryEntityWorld.Opt(659490006)),
            ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
        s.World.Row("sprk_ipright", right)["sprk_filingtypeid"] = InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", validation);
        s.World.Row("sprk_ipright", right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Pct);
    };

    [Fact]
    public async Task AValidation_IsJudgedByItsEuropeanPatent_WithWhatThisReaderCanRead()
    {
        var open = IpFactsScenario.Open;
        Dates(await ApplicationAsync(PatentOf(open, OpenFiled))).Should().Be((OpenFiled, "PARENT_RECORDED"));
        Dates(await ApplicationAsync(PatentOf(open, "2025-01-10"))).Should().Be((null, null), "the two disagree");
        Dates(await ApplicationAsync(PatentOf(open, null))).Should().Be((OpenFiled, "ENTERED"), "the European patent has no filing date");

        Dates(await PersonAsync(PatentOf(open, OpenFiled), Reads)).Should().Be((OpenFiled, "PARENT_RECORDED"));
        Dates(await PersonAsync(PatentOf(open, "2025-01-10"), Reads)).Should().Be((null, null));
        foreach (var filed in new[] { OpenFiled, "2025-01-10", null })
        {
            var hidden = await PersonAsync(PatentOf(open, filed), MayNotRead);
            Dates(hidden).Should().Be((OpenFiled, null), "one answer, whatever that record holds");
            hidden.GetRawText().Should().NotContain(Pct.ToString("D"));
        }
    }

    [Fact]
    public async Task TheEuropeanPatentOfALinksOtherEnd_JudgesTheLinkDate_AndIsNowhereInTheDocument()
    {
        var target = IpFactsScenario.ReadableTarget;
        var agrees = await ApplicationAsync(PatentOf(target, TargetFiled));
        var disagrees = await ApplicationAsync(PatentOf(target, "2023-02-01"));

        (LinkDate(agrees), EarliestPriority(agrees)).Should().Be((TargetFiled, TargetFiled));
        (LinkDate(disagrees), EarliestPriority(disagrees)).Should().Be((null, "2024-06-01"), "the other claim is what is left");
        LinkDate(await PersonAsync(PatentOf(target, "2023-02-01"), Reads)).Should().BeNull();
        LinkDate(await PersonAsync(PatentOf(target, "2023-02-01"), MayNotRead)).Should().Be(TargetFiled, "from that right's own row");
        disagrees.GetRawText().Should().NotContain(Pct.ToString("D"));
    }

    /// <summary>A person who can't read the PCT application gets the document of a right without a parent, whole, whatever the two dates are.</summary>
    [Theory]
    [InlineData(OpenFiled, null)]
    [InlineData("2025-01-10", null)]
    [InlineData(OpenFiled, OpenFiled)]
    [InlineData("2025-01-10", "2026-07-20")]
    public async Task AsAPerson_WhoCantReadThePctApplication_TheDocumentIsTheOneOfARightWithoutAParent(string pctFiled, string? entry)
    {
        void Entered(IpFactsScenario s)
        {
            if (entry is not null)
                s.World.Row("sprk_ipright", IpFactsScenario.Open)["sprk_nationalphaseentrydate"] = InMemoryEntityWorld.Day(entry);
        }

        var hidden = await PersonAsync(s => { ParentOfOpen(pctFiled)(s); Entered(s); }, MayNotRead);
        var alone = await PersonAsync(Entered, MayNotRead);

        hidden.GetRawText().Should().Be(alone.GetRawText());
        Dates(hidden).Should().Be((entry == OpenFiled ? null : OpenFiled, null));
        hidden.GetRawText().Should().NotContain(Pct.ToString("D"));
    }

    // =====================================================================================
    // A parent the document does not show: of a link's other end, of the last loaded ancestor
    // =====================================================================================

    [Fact]
    public async Task TheParentOfALinksOtherEnd_JudgesTheLinkDateAndTheEarliestPriority_AndIsNowhereInTheDocument()
    {
        var agrees = await ApplicationAsync(ParentOfTarget(TargetFiled));
        var disagrees = await ApplicationAsync(ParentOfTarget("2023-02-01"));
        var person = await PersonAsync(ParentOfTarget("2023-02-01"), Reads);

        (LinkDate(agrees), EarliestPriority(agrees)).Should().Be((TargetFiled, TargetFiled));
        (LinkDate(disagrees), EarliestPriority(disagrees)).Should().Be((null, "2024-06-01"), "the other claim is what is left");
        (LinkDate(person), EarliestPriority(person)).Should().Be((null, "2024-06-01"), "this person can read the PCT application");
        foreach (var document in new[] { agrees, disagrees, person })
        {
            document.GetRawText().Should().NotContain(Pct.ToString("D")).And.NotContain(PctType.ToString("D")).And.NotContain(IpInternationalFilingDate.PctApplicationCode);
            document.GetProperty("referenceRelease").GetString().Should().Be("ip-ref-test.1", "its filing type is no reference row of the document");
        }

        IpFactDocument.Read(agrees).ContractVersion.Should().Be("1.15.0");
    }

    [Fact]
    public async Task TheParentOfTheLastLoadedAncestor_JudgesItsChainEntry()
    {
        // 25 ancestors are loaded; the last one names the PCT application, which is one step too far for the chain.
        var ancestors = Enumerable.Range(1, 25).Select(n => Guid.Parse($"a0610000-0000-4000-8000-0000000002{n:00}")).ToList();
        Action<IpFactsScenario> Chain(string? pctFiled) => s =>
        {
            if (pctFiled is not null)
                AddPct(s, pctFiled);
            for (var i = 0; i < ancestors.Count; i++)
            {
                s.AddRight(ancestors[i], IpFactsScenario.FamilyId, "2025-03-01",
                    ("sprk_parentrightid", InMemoryEntityWorld.Ref("sprk_ipright", i + 1 < ancestors.Count ? ancestors[i + 1] : Pct)));
            }

            Parent(s, IpFactsScenario.Open, ancestors[0]);
        };

        static List<string?> Entries(JsonElement document) => document.GetProperty("parentChain").EnumerateArray().Select(a => a.GetProperty("filingDate").GetString()).ToList();
        var agrees = Entries(await ApplicationAsync(Chain("2025-03-01")));
        var disagrees = Entries(await ApplicationAsync(Chain("2025-01-10")));
        var missing = Entries(await ApplicationAsync(Chain(null)));

        agrees.Should().HaveCount(25).And.OnlyContain(d => d == "2025-03-01");
        foreach (var entries in new[] { disagrees, missing })
        {
            entries.Should().HaveCount(25);
            entries.Take(24).Should().OnlyContain(d => d == "2025-03-01");
            entries[24].Should().BeNull("another date, or a parent that was not found, is no date for the application");
        }
    }

    [Fact]
    public async Task AsAPerson_AParentTheyCantRead_ChangesNothing_AndItsRowIsNeverAskedFor()
    {
        var scenario = Build(ParentOfTarget("2023-02-01"));
        var rowsAsked = RightsAskedFor(scenario);
        // Its row can't be read at all: not a reason for this person's document to fail.
        FaultOn(scenario, Pct);
        var (source, probe) = SourceFor(scenario, MayNotRead);

        var read = await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller());

        read.Status.Should().Be(IpFactReadStatus.Found);
        read.Document!.Value.GetRawText().Should().Be((await PersonAsync(_ => { }, MayNotRead)).GetRawText(), "as if that right had no parent");
        LinkDate(read.Document!.Value).Should().Be(TargetFiled, "from that right's own row");
        probe.AppOnlyCalls.Count(c => c.RecordId == Pct).Should().Be(1, "the access question comes first, once");
        rowsAsked.Should().NotContain(Pct).And.Contain(IpFactsScenario.ReadableTarget);
    }

    /// <summary>
    /// An ancestor, a child and the other end of a link: access is asked by id first, and the row of one the person can't read is not requested. Its own
    /// read fails here, and the document is the one of a world without that row. The query that finds the children gives their ids only.
    /// </summary>
    [Theory]
    [InlineData("ancestor")]
    [InlineData("second ancestor")]
    [InlineData("child")]
    [InlineData("link end")]
    public async Task AsAPerson_ARelatedRightTheyCantRead_IsNeverAskedFor_AndTheDocumentIsTheOneWithoutIt(string kind)
    {
        var second = Guid.Parse("a0610000-0000-4000-8000-000000000133");
        void Related(IpFactsScenario s, bool present)
        {
            switch (kind)
            {
                case "ancestor":
                    ParentOfOpen(OpenFiled)(s);
                    break;
                case "second ancestor":
                    s.AddRight(second, IpFactsScenario.FamilyId, "2025-03-01");
                    Parent(s, IpFactsScenario.Open, second);
                    AddPct(s, OpenFiled);
                    Parent(s, second);
                    break;
                case "child":
                    AddPct(s, OpenFiled);
                    Parent(s, Pct, IpFactsScenario.Open);
                    break;
                default:
                    ParentOfTarget(TargetFiled)(s);
                    s.World.Row("sprk_iprightlink", IpFactsScenario.ReadableLink)["sprk_torightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Pct);
                    break;
            }

            if (!present)
                s.World.Remove("sprk_ipright", Pct);
        }

        CallerRecordAccessProbeDouble Probe(IpFactsScenario s) => MayNotRead(s).AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, second, AccessRights.Read);
        var scenario = Build(s => Related(s, present: true));
        var rowsAsked = RightsAskedFor(scenario);
        var childQueries = ChildQueries(scenario);
        FaultOn(scenario, Pct);
        var (source, probe) = SourceFor(scenario, Probe);

        var read = await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller());

        read.Status.Should().Be(IpFactReadStatus.Found);
        read.Document!.Value.GetRawText().Should().Be((await ReadAsync(s => Related(s, present: false), Probe, UserCaller())).GetRawText())
            .And.NotContain(Pct.ToString("D"));
        rowsAsked.Should().NotContain(Pct);
        probe.AppOnlyCalls.Count(c => c.RecordId == Pct).Should().Be(1, "the access question comes first, once");
        childQueries.Should().ContainSingle().Which.Should().Equal("sprk_iprightid");
    }

    /// <summary>What the application and a person who can read everything get from the related rights is the same as the rows say.</summary>
    [Fact]
    public async Task ReadableRelatedRights_AreInTheDocument_ForAPersonAsForTheApplication()
    {
        void Related(IpFactsScenario s)
        {
            ParentOfOpen(OpenFiled)(s);
            var designation = Guid.NewGuid();
            s.World.Add("sprk_ipfilingtype_ref", designation, ("sprk_code", "XX-TM-MAD"), ("sprk_route", InMemoryEntityWorld.Opt(659490008)), ("sprk_contentversion", "ip-ref-test.1"));
            s.AddRight(Child, IpFactsScenario.FamilyId, "2026-09-01", ("sprk_filingtypeid", InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", designation)));
            Parent(s, Child, IpFactsScenario.Open);
        }

        var person = await PersonAsync(Related, s => Reads(s).AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, Child, AccessRights.Read));
        var application = await ApplicationAsync(Related);

        person.GetRawText().Should().Be(application.GetRawText());
        person.GetProperty("parentChain").GetArrayLength().Should().Be(1);
        person.GetRawText().Should().Contain(Child.ToString("D")).And.Contain(IpFactsScenario.ReadableTarget.ToString("D"));
    }

    [Theory]
    [InlineData("ancestor")]
    [InlineData("child")]
    public async Task AsAPerson_NoAnswerAboutARelatedRight_RefusesTheRead(string kind)
    {
        void Related(IpFactsScenario s)
        {
            AddPct(s, OpenFiled);
            if (kind == "ancestor")
                Parent(s, IpFactsScenario.Open);
            else
                Parent(s, Pct, IpFactsScenario.Open);
        }

        var (source, _) = SourceFor(Build(Related), s => Reads(s).AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, Pct, null));

        (await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);
    }

    /// <summary>No Read on the parent, and a parent whose row is not found, are one answer for a person: the document without a PCT application, never a fault.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AsAPerson_NoAccessToTheParent_AndAParentWhoseRowIsNotFound_GiveTheSameDocument(bool ofTheSubject)
    {
        var right = ofTheSubject ? IpFactsScenario.Open : IpFactsScenario.ReadableTarget;
        var stored = ofTheSubject ? ParentOfOpen("2023-02-01") : ParentOfTarget("2023-02-01");

        var noAccess = (await PersonAsync(stored, MayNotRead)).GetRawText();
        var notFound = (await PersonAsync(s => Parent(s, right), MayNotRead)).GetRawText();
        var goneAfterTheAnswer = (await PersonAsync(s => Parent(s, right), Reads)).GetRawText();
        var noParent = (await PersonAsync(_ => { }, MayNotRead)).GetRawText();
        var readable = (await PersonAsync(stored, Reads)).GetRawText();

        notFound.Should().Be(noAccess);
        goneAfterTheAnswer.Should().Be(noAccess, "a row that is gone after the access answer is not a fault");
        noParent.Should().Be(noAccess);
        readable.Should().NotBe(noAccess, "must fire: with Read on the row the two dates are compared");
    }

    [Fact]
    public async Task AsAPerson_AParentThePlatformDoesNotAnswerAbout_RefusesTheRead_AndFailsABatch()
    {
        var (source, _) = SourceFor(Build(ParentOfTarget(TargetFiled)), s => Reads(s).AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, Pct, null));

        (await source.ReadAsync(IpFactsScenario.Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);
        (await source.ReadAfterAccessCheckAsync(IpFactsScenario.Open, Now, RouteContext(IpFactsScenario.Open), CancellationToken.None)).Status.Should().Be(IpFactReadStatus.Forbidden);
        var batch = () => source.ReadManyAsync([IpFactsScenario.Open], Now, UserCaller());
        await batch.Should().ThrowAsync<IpFactAccessUnansweredException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFaultOfTheReadOfTheParents_FailsTheWholeRead(bool asApplication)
    {
        var scenario = Build(ParentOfTarget(TargetFiled));
        FaultOn(scenario, Pct);
        var (source, _) = SourceFor(scenario, Reads);

        var read = () => source.ReadAsync(IpFactsScenario.Open, Now, asApplication ? FactCaller.ForBackgroundRun() : UserCaller());

        await read.Should().ThrowAsync<TimeoutException>("never a document without the date, and never 'not readable'");
    }

    [Fact]
    public async Task TheParentsAreReadInOneQuery_AndNoneIsSentWhenNoRightNeedsOne()
    {
        async Task<(int Rights, int Types)> QueriesAsync(Action<IpFactsScenario> mutate)
        {
            var scenario = Build(mutate);
            (await SourceFor(scenario, Reads).Source.ReadAsync(IpFactsScenario.Open, Now, FactCaller.ForBackgroundRun())).Status.Should().Be(IpFactReadStatus.Found);
            return (scenario.World.Queried.Count(t => t == "sprk_ipright"), scenario.World.Queried.Count(t => t == "sprk_ipfilingtype_ref"));
        }

        var none = await QueriesAsync(_ => { });
        var two = await QueriesAsync(s => { ParentOfTarget(TargetFiled)(s); Parent(s, IpFactsScenario.WalledTarget, Guid.NewGuid()); });
        var otherRoute = await QueriesAsync(s =>
        {
            ParentOfTarget(TargetFiled)(s);
            s.World.Row("sprk_ipright", IpFactsScenario.ReadableTarget)["sprk_filingtypeid"] = InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", PctType);
        });

        none.Should().Be((3, 1), "the right, its children, the ends of its links; and their filing types");
        two.Should().Be((4, 2), "one read for both parents, and one for the filing type the document does not name");
        otherRoute.Should().Be((3, 1), "a right on another route needs no parent");
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private static void Parent(IpFactsScenario s, Guid right, Guid? parent = null) =>
        s.World.Row("sprk_ipright", right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", parent ?? Pct);

    private static void AddPct(IpFactsScenario s, string? filed)
    {
        s.World.Add("sprk_ipfilingtype_ref", PctType, ("sprk_code", IpInternationalFilingDate.PctApplicationCode), ("sprk_route", InMemoryEntityWorld.Opt(659490001)),
            ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", PctRelease));
        var row = s.AddRight(Pct, IpFactsScenario.OtherFamilyId, filed ?? OpenFiled, ("sprk_filingtypeid", InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", PctType)));
        if (filed is null)
            row.Attributes.Remove("sprk_filingdate");
    }

    /// <summary>The PCT application is the subject's parent.</summary>
    private static Action<IpFactsScenario> ParentOfOpen(string? filed) => s => { AddPct(s, filed); Parent(s, IpFactsScenario.Open); };

    /// <summary>The PCT application is the parent of the right the subject claims priority from.</summary>
    private static Action<IpFactsScenario> ParentOfTarget(string filed) => s => { AddPct(s, filed); Parent(s, IpFactsScenario.ReadableTarget); };

    private static CallerRecordAccessProbeDouble Reads(IpFactsScenario s) => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, Pct, AccessRights.Read);

    private static CallerRecordAccessProbeDouble MayNotRead(IpFactsScenario s) => s.Insider().AnswerAppOnly(IpFactsScenario.CallerSystemUser, RightSet, Pct, AccessRights.None);

    private static IpFactsScenario Build(Action<IpFactsScenario> mutate)
    {
        var scenario = new IpFactsScenario();
        mutate(scenario);
        return scenario;
    }

    private static Task<JsonElement> ApplicationAsync(Action<IpFactsScenario> mutate) => ReadAsync(mutate, Reads, FactCaller.ForBackgroundRun());

    private static Task<JsonElement> PersonAsync(Action<IpFactsScenario> mutate, Func<IpFactsScenario, CallerRecordAccessProbeDouble> probe) => ReadAsync(mutate, probe, UserCaller());

    private static async Task<JsonElement> ReadAsync(Action<IpFactsScenario> mutate, Func<IpFactsScenario, CallerRecordAccessProbeDouble> probe, FactCaller caller)
    {
        var result = await SourceFor(Build(mutate), probe).Source.ReadAsync(IpFactsScenario.Open, Now, caller);
        result.Status.Should().Be(IpFactReadStatus.Found);
        return result.Document!.Value;
    }

    /// <summary>The read of the row of <paramref name="right"/>, alone or with others, fails.</summary>
    private static void FaultOn(IpFactsScenario scenario, Guid right) =>
        scenario.World.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => Names(q, right)), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());

    private static bool Names(QueryExpression query, Guid right) => IdsOf(query).Contains(right);

    private static IEnumerable<Guid> IdsOf(QueryExpression query) =>
        query.EntityName == "sprk_ipright" ? query.Criteria.Conditions.Where(c => c.AttributeName == "sprk_iprightid").SelectMany(c => c.Values).OfType<Guid>() : [];

    /// <summary>The ids of every right whose row is asked for by id, in order.</summary>
    private static List<Guid> RightsAskedFor(IpFactsScenario scenario)
    {
        var asked = new List<Guid>();
        scenario.World.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => Record(q, asked)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        return asked;
    }

    /// <summary>The columns each query for the rights under a right asks for.</summary>
    private static List<IReadOnlyList<string>> ChildQueries(IpFactsScenario scenario)
    {
        var queries = new List<IReadOnlyList<string>>();
        scenario.World.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => RecordChildQuery(q, queries)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        return queries;
    }

    private static bool RecordChildQuery(QueryExpression query, List<IReadOnlyList<string>> queries)
    {
        if (query.EntityName == "sprk_ipright" && query.Criteria.Conditions.Any(c => c.AttributeName == "sprk_parentrightid"))
            queries.Add([.. query.ColumnSet.Columns]);
        return false;
    }

    /// <summary>Notes the ids a query asks for and never matches it: the world answers.</summary>
    private static bool Record(QueryExpression query, List<Guid> asked)
    {
        asked.AddRange(IdsOf(query));
        return false;
    }

    private static (string? Filing, string? Basis) Dates(JsonElement document)
    {
        var dates = document.GetProperty("dates");
        return (dates.GetProperty("filing").GetString(), dates.TryGetProperty("filingBasis", out var basis) ? basis.GetString() ?? "null" : null);
    }

    private static string? LinkDate(JsonElement document) => document.GetProperty("links").EnumerateArray()
        .Single(l => l.GetProperty("otherRightId").GetString() == IpFactsScenario.ReadableTarget.ToString("D")).GetProperty("date").GetString();

    private static string? EarliestPriority(JsonElement document) => document.GetProperty("dates").GetProperty("earliestPriority").GetString();
}
