using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.InMemoryEntityWorld;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactHarness;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactsScenario;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1, fact contract 1.14.0: what <see cref="IpFactSource"/> reads to answer <c>priorityClaim</c>. The right is a validation of a European patent that entered from the
/// PCT, so the PCT application two steps up answers, and its claimed links are read for this fact only. The rule itself is in <c>IpPriorityClaimFactTests</c>.
/// </summary>
/// <remarks>
/// Scope (one justification line): the stated reads and their order for the application and for a person, over the in-memory Dataverse boundary (ADR-038) and the access probe double.
/// </remarks>
public class IpFactSourcePriorityClaimTests
{
    private const string RightTable = "sprk_ipright";
    private const string LinkTable = "sprk_iprightlink";
    private const string FilingTypeTable = "sprk_ipfilingtype_ref";
    private const string RunTable = "sprk_ipwizardrun";
    private const string RightSet = "sprk_iprights";
    private const long None = 100000001;

    private static readonly Instant Now = Instant.FromUtc(2026, 12, 31, 9, 0);

    /// <summary>The European patent, the PCT application above it, and the right whose priority that one claims.</summary>
    internal static readonly Guid Patent = Id(1);
    internal static readonly Guid Pct = Id(2);
    internal static readonly Guid Earlier = Id(3);
    private static readonly Guid ClaimType = Id(4);
    private static readonly Guid PctType = Id(5);
    private static readonly Guid Run = Id(6);

    // ── The application ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ThePctApplicationTwoStepsUp_Answers_AndNotTheRightOrTheEuropeanPatent()
    {
        // The right has two claimed links of its own.
        Answer(await ApplicationAsync(_ => { })).Should().Be((null, false));
        Answer(await ApplicationAsync(s => Claim(s.World))).Should().Be(("CLAIMED", false));
        Answer(await ApplicationAsync(s => ClaimOf(s.World, null))).Should().Be(("CLAIMED", false), "a right outside the portfolio");
        Answer(await ApplicationAsync(s => Claim(s.World, claimed: false))).Should().Be((null, false));
        Answer(await ApplicationAsync(s => State(s.World, None))).Should().Be(("NONE", false));
        Answer(await ApplicationAsync(s => { State(s.World, None); Claim(s.World); })).Should().Be((null, false));
        Answer(await ApplicationAsync(s => State(s.World, 100000007))).Should().Be((null, true));
        Answer(await ApplicationAsync(s => s.World.Remove(RightTable, Pct))).Should().Be((null, false));
    }

    [Fact]
    public async Task TheClaimedLinkTwoStepsUp_ChangesNothingElse_AndNoFactOfItsEndNorARenewalRowUpThereIsAskedFor()
    {
        var scenario = Build(s => Claim(s.World));
        var with = await ReadAsync(scenario, FactCaller.ForBackgroundRun());
        var without = await ApplicationAsync(_ => { });

        Rest(with).Should().Be(Rest(without));
        with.GetRawText().Should().NotContain(Earlier.ToString("D"));
        with.GetProperty("dates").GetProperty("earliestPriority").GetString().Should().Be("2024-01-15", "from the right's own links; the other one is of 2020");
        with.GetProperty("referenceRelease").GetString().Should().Be("ip-ref-test.1", "the link's type is no reference row of the document");
        scenario.World.Questions.SelectMany(q => q.Named).Should().NotContain(Earlier);
        scenario.World.Questions.Where(q => q.Table == "sprk_iprenewal").SelectMany(q => q.Named).Should().Contain(Patent).And.NotContain(Pct);
    }

    [Fact]
    public async Task AClaimedLinkFromThePctApplicationToTheRightItself_IsInTheDocumentsLinksOnce()
    {
        var with = await ApplicationAsync(s => ClaimOf(s.World, Open));
        var without = await ApplicationAsync(_ => { });

        Answer(with).Should().Be(("CLAIMED", false));
        with.GetProperty("links").GetArrayLength().Should().Be(without.GetProperty("links").GetArrayLength() + 1);
    }

    [Theory]
    [InlineData(false, 100000001, null, false, false, 1)]
    [InlineData(true, 100000001, null, false, true, 1)]
    [InlineData(true, 100000002, null, false, false, 1)]
    [InlineData(true, 100000001, None, false, false, 0)]
    [InlineData(true, 100000001, 100000000L, false, false, 0)]
    [InlineData(true, 100000001, null, true, false, 0)]
    public async Task TheRunOfThePctApplication_SaysWhetherItsLinksAreAllWritten_AndIsReadOnlyWhenItMatters(bool ofThePct, int status, long? stated, bool claimedLink, bool named, int runsRead)
    {
        var scenario = Build(s =>
        {
            AddRun(s.World, ofThePct ? Pct : Open, status);
            if (claimedLink)
                Claim(s.World);
            if (stated is { } value)
                State(s.World, value);
        });

        var document = await ReadAsync(scenario, FactCaller.ForBackgroundRun());

        Answer(document).Named.Should().Be(named);
        document.GetProperty("linksPending").GetBoolean().Should().Be(!ofThePct);
        scenario.World.Queried.Count(t => t == RunTable).Should().Be(runsRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFaultOfTheReadOfTheClaimedLinks_FailsTheWholeRead(bool asApplication)
    {
        var scenario = Build(s => Claim(s.World));
        scenario.World.QueryFault = query =>
        {
            if (query.EntityName == LinkTable && query.Criteria.Conditions.Any(c => c.Values.Contains(Pct)))
                throw new TimeoutException();
        };

        await FluentActions.Awaiting(() => ReadAsync(scenario, asApplication ? FactCaller.ForBackgroundRun() : UserCaller())).Should().ThrowAsync<TimeoutException>();
    }

    // ── A person ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AsAPerson_WhoCanReadEveryRight_TheDocumentIsTheApplications()
    {
        foreach (var to in new Guid?[] { Earlier, null })
        {
            var application = await ApplicationAsync(s => ClaimOf(s.World, to));
            var person = await PersonAsync(s => ClaimOf(s.World, to));

            person.GetRawText().Should().Be(application.GetRawText());
            Answer(person).Should().Be(("CLAIMED", false));
        }
    }

    /// <summary>Of the PCT application two steps up, and of the one directly above a right on a phase route.</summary>
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(None, "NONE", false)]
    [InlineData(null, null, true)]
    [InlineData(None, "NONE", true)]
    public async Task AsAPerson_ALinkWhoseOtherEndTheyCantRead_IsNotUsed_AndTheDocumentIsTheOneWithoutThatLink(long? stated, string? code, bool directlyAbove)
    {
        void Stated(IpFactsScenario s)
        {
            if (stated is { } value)
                State(s.World, value);
            if (directlyAbove)
                PhaseOfThePct(s.World);
        }

        var scenario = Build(s => { Claim(s.World); Stated(s); });
        var (probe, log) = (Probe(scenario, notReadable: Earlier), new Lines());

        var hidden = await ReadAsync(scenario, UserCaller(), probe, log);

        Answer(hidden).Should().Be((code, false));
        hidden.GetRawText().Should().Be((await PersonAsync(Stated, notReadable: Earlier)).GetRawText());
        probe.AppOnlyCalls.Count(c => c.RecordId == Earlier).Should().Be(1);
        scenario.World.Questions.SelectMany(q => q.Named).Should().NotContain(Earlier);
        log.Text.Should().Contain(Open.ToString("D"), "must fire: the read is logged").And.NotContain(Earlier.ToString("D")).And.NotContain(Pct.ToString("D"));
    }

    /// <summary>The PCT application two steps up, and the one directly above a right on a phase route.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AsAPerson_APctApplicationTheyCantRead_GivesNoAnswer_AndNothingOfItIsAskedFor(bool directlyAbove)
    {
        void Mutate(IpFactsScenario s)
        {
            Claim(s.World);
            State(s.World, 100000000);
            if (directlyAbove)
                PhaseOfThePct(s.World);
        }

        var scenario = Build(Mutate);
        var probe = Probe(scenario, notReadable: Pct);

        var hidden = await ReadAsync(scenario, UserCaller(), probe);

        Answer(await ApplicationAsync(Mutate)).Should().Be(("CLAIMED", false), "must fire: the same rows give the application the answer");
        Answer(hidden).Should().Be((null, false));
        hidden.GetRawText().Should().Be((await PersonAsync(s => { Mutate(s); s.World.Remove(RightTable, Pct); })).GetRawText());
        probe.AppOnlyCalls.Count(c => c.RecordId == Pct).Should().Be(1);
        probe.AppOnlyCalls.Should().NotContain(c => c.RecordId == Earlier);
        scenario.World.Questions.SelectMany(q => q.Named).Should().NotContain(Pct);
    }

    [Fact]
    public async Task AsAPerson_AEuropeanPatentTheyCantRead_GivesNoAnswer_AlsoWhenItAndThePctApplicationStateAClaim()
    {
        static void Mutate(IpFactsScenario s)
        {
            Claim(s.World);
            State(s.World, 100000000);
            s.World.Row(RightTable, Patent)["sprk_priorityclaim"] = Opt(100000000);
        }

        var scenario = Build(Mutate);

        var hidden = await ReadAsync(scenario, UserCaller(), Probe(scenario, notReadable: Patent));

        Answer(await ApplicationAsync(Mutate)).Should().Be(("CLAIMED", false), "must fire: the same rows give the application the answer");
        Answer(hidden).Should().Be((null, false));
        hidden.GetRawText().Should().Be((await PersonAsync(s => { Mutate(s); s.World.Remove(RightTable, Patent); })).GetRawText());
        scenario.World.Questions.SelectMany(q => q.Named).Should().NotContain(Patent).And.NotContain(Pct);
    }

    [Fact]
    public async Task AsAPerson_NoAnswerAboutTheOtherEnd_RefusesTheRead()
    {
        var scenario = Build(s => Claim(s.World));
        var probe = Probe(scenario).AnswerAppOnly(CallerSystemUser, RightSet, Earlier, null);

        (await SourceFor(scenario, _ => probe).Source.ReadAsync(Open, Now, UserCaller())).Status.Should().Be(IpFactReadStatus.Forbidden);
    }

    [Fact]
    public async Task TheObjectIsInEveryDocument_AndOnlyItsCodeIsNull()
    {
        foreach (var document in new[] { await ApplicationAsync(_ => { }), await PersonAsync(_ => { }), await PersonAsync(_ => { }, notReadable: Patent) })
        {
            document.GetProperty("priorityClaim").EnumerateObject().Select(p => p.Name).Should().Equal("code");
            document.GetProperty("priorityClaim").GetProperty("code").ValueKind.Should().Be(JsonValueKind.Null);
        }
    }

    // ── The stage ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Makes <paramref name="right"/> a validation of a European patent, <paramref name="patent"/>, that entered from the PCT application <see cref="Pct"/>, and adds the right
    /// <see cref="Earlier"/>, which nothing names yet.</summary>
    internal static void ValidationFromThePct(IpFactsScenario s, Guid right, Guid patent)
    {
        var (validation, euroPct) = (Id(11), Id(12));
        foreach (var (id, code, route) in new[] { (validation, "XX-PAT-VAL", 659490006L), (euroPct, "EP-PAT-EPCT", 659490004L), (PctType, IpInternationalFilingDate.PctApplicationCode, 659490001L) })
        {
            s.World.Add(FilingTypeTable, id, ("sprk_code", code), ("sprk_route", Opt(route)), ("sprk_filingkind", Opt(659490000)), ("sprk_iptype", Opt(659490000)),
                ("sprk_contentversion", "ip-ref-test.1"));
        }

        s.World.Add("sprk_iplinktype_ref", ClaimType, ("sprk_code", "US_PROVISIONAL_BENEFIT"), ("sprk_contentversion", "ip-ref-claim.1"));
        s.AddRight(Pct, OtherFamilyId, "2024-09-01", ("sprk_filingtypeid", Ref(FilingTypeTable, PctType)));
        s.AddRight(Earlier, OtherFamilyId, "2020-01-01");
        s.World.Row(RightTable, right)["sprk_filingtypeid"] = Ref(FilingTypeTable, validation);
        s.World.Row(RightTable, patent)["sprk_filingtypeid"] = Ref(FilingTypeTable, euroPct);
        Above(s.World, right, patent);
        Above(s.World, patent, Pct);
    }

    /// <summary>Adds a link by which the PCT application claims the priority of a right, by default <see cref="Earlier"/>.</summary>
    internal static void Claim(InMemoryEntityWorld w, bool claimed = true) => ClaimOf(w, Earlier, claimed);

    /// <summary>The same for the right given; null: one outside the portfolio.</summary>
    internal static void ClaimOf(InMemoryEntityWorld w, Guid? to, bool claimed = true) => w.Add(LinkTable, Guid.NewGuid(), ("sprk_fromrightid", Ref(RightTable, Pct)),
        ("sprk_torightid", to is { } id ? Ref(RightTable, id) : null), ("sprk_linktypeid", Ref("sprk_iplinktype_ref", ClaimType)), ("sprk_claimed", claimed));

    /// <summary>States on the PCT application whether it claims priority.</summary>
    internal static void State(InMemoryEntityWorld w, long value) => w.Row(RightTable, Pct)["sprk_priorityclaim"] = Opt(value);

    /// <summary>Makes the right a national phase of the PCT application.</summary>
    private static void PhaseOfThePct(InMemoryEntityWorld w)
    {
        w.Row(RightTable, Open)["sprk_filingtypeid"] = Ref(FilingTypeTable, FilingType);
        Above(w, Open, Pct);
    }

    private static void Above(InMemoryEntityWorld w, Guid right, Guid parent) => w.Row(RightTable, right)["sprk_parentrightid"] = Ref(RightTable, parent);

    /// <summary>Gives a right a wizard run of its own family.</summary>
    internal static void AddRun(InMemoryEntityWorld w, Guid right, int status)
    {
        w.Row(RightTable, right)["sprk_filingbatchid"] = Run.ToString("D");
        w.Add(RunTable, Guid.NewGuid(), ("sprk_runid", Run.ToString("D")), ("sprk_status", Opt(status)),
            ("sprk_regardingipfamily", w.Row(RightTable, right).GetAttributeValue<EntityReference>("sprk_familyid")));
    }

    private static IpFactsScenario Build(Action<IpFactsScenario> mutate)
    {
        var scenario = new IpFactsScenario();
        scenario.AddRight(Patent, FamilyId, "2024-09-01");
        ValidationFromThePct(scenario, Open, Patent);
        mutate(scenario);
        return scenario;
    }

    /// <summary>A person who can read every right of the scenario but <paramref name="notReadable"/>.</summary>
    private static CallerRecordAccessProbeDouble Probe(IpFactsScenario s, Guid? notReadable = null)
    {
        var probe = s.Insider();
        foreach (var id in new[] { Patent, Pct, Earlier })
            probe.AnswerAppOnly(CallerSystemUser, RightSet, id, id == notReadable ? AccessRights.None : AccessRights.Read);
        return probe;
    }

    private static Task<JsonElement> ApplicationAsync(Action<IpFactsScenario> mutate) => ReadAsync(Build(mutate), FactCaller.ForBackgroundRun());

    private static Task<JsonElement> PersonAsync(Action<IpFactsScenario> mutate, Guid? notReadable = null)
    {
        var scenario = Build(mutate);
        return ReadAsync(scenario, UserCaller(), Probe(scenario, notReadable));
    }

    private static async Task<JsonElement> ReadAsync(IpFactsScenario scenario, FactCaller caller, CallerRecordAccessProbeDouble? probe = null, Lines? log = null)
    {
        var read = await SourceFor(scenario, s => probe ?? Probe(s), log).Source.ReadAsync(Open, Now, caller);
        read.Status.Should().Be(IpFactReadStatus.Found);
        return read.Document!.Value;
    }

    private static (string? Code, bool Named) Answer(JsonElement document) =>
        (document.GetProperty("priorityClaim").GetProperty("code").GetString(),
            document.TryGetProperty("unavailableFacts", out var named) && named.EnumerateArray().Any(f => f.GetString() == "priorityClaim"));

    /// <summary>The document without <c>priorityClaim</c>.</summary>
    private static string Rest(JsonElement document)
    {
        var rest = JsonNode.Parse(document.GetRawText())!.AsObject();
        rest.Remove("priorityClaim").Should().BeTrue();
        return rest.ToJsonString();
    }

    private static Guid Id(int number) => Guid.Parse($"a0651000-0000-4000-8000-{number:D12}");

    /// <summary>Everything that is logged, as text.</summary>
    private sealed class Lines : ILogger<IpFactSource>
    {
        private readonly List<string> _lines = [];

        internal string Text => string.Join('\n', _lines);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Add(formatter(state, exception));
    }
}
