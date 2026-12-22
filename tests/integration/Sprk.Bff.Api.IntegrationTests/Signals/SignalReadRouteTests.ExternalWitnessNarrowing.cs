// #4155 (agreed with unified-access-control-r2): the worklist's witness rule (D-142) for a caller who is not a resolved internal
// systemuser. The caller's own read deciding a witness is readable is not enough for such a caller: the internal plane's EXTERNAL
// narrowing applies too, by its existing decisions (SignalReadService.ExternalWitnessRules), and a witness it hides is shaped exactly as
// one the caller cannot read (NFR-01). Same harness as the D-142 tests: the real route, the caller's Dataverse faked per user, and THE
// document narrowing seam (InternalRouteDocumentNarrowing) answered by the world.
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

public sealed partial class SignalReadRouteTests
{
    private static object ContextLine(string table, Guid id, string label) =>
        new { kind = "document", @ref = $"{table}:{id:D}", tier = "Fact", text = label };

    private static object ClauseLine(string table, Guid id, string label, int clause) =>
        new { kind = "document", @ref = $"{table}:{id:D}", tier = "Fact", text = label, source = WitnessSender, clause = $"all[{clause}]" };

    private static string Evidence(params object[] lines) => JsonSerializer.Serialize(lines);

    private static bool CarriesNoWithheldFlag(JsonElement line) => !line.TryGetProperty("withheld", out _);

    private static string RawEvidenceOf(JsonElement body, Guid signalId) =>
        AllItems(body).Single(i => i.GetProperty("signalId").GetGuid() == signalId).GetProperty("evidenceRefs").GetString()!;

    // ---------------------------------------------------------------------------------------------------------------
    // (a) the map is closed over the lineage
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The lineage tables with no entry in <paramref name="rules"/>, and the entries naming no lineage table.</summary>
    private static List<string> WitnessRuleGaps(IEnumerable<string> lineageTables, IReadOnlyDictionary<string, SignalReadService.ExternalWitnessRule> rules)
    {
        var tables = lineageTables.ToHashSet(StringComparer.Ordinal);
        return [.. tables.Where(t => !rules.ContainsKey(t)).Select(t => "no rule: " + t)
            .Concat(rules.Keys.Where(k => !tables.Contains(k)).Select(k => "not a lineage table: " + k)).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void Issue4155_EveryWitnessTable_HasAnExplicitExternalRule()
    {
        WitnessRuleGaps(SecureChildLineage.Children.Keys, SignalReadService.ExternalWitnessRules).Should().BeEmpty(
            "a new lineage table can be a witness (SignalSuppressionService.WitnessOf), so its external decision must be stated");
        SignalReadService.ExternalWitnessRules.Where(r => r.Value != SignalReadService.ExternalWitnessRule.Withheld).Select(r => r.Key)
            .Should().BeEquivalentTo(["sprk_document"], "only the document has a reusable internal-plane decision the worklist applies whole");
        SignalReadService.ExternalWitnessRules["sprk_analysis"].Should().Be(SignalReadService.ExternalWitnessRule.Withheld,
            "the analysis routes' rule for such a caller covers its anchor and creator too, which the worklist does not apply");
    }

    [Fact]
    public void Issue4155_TheMapGuard_FiresOnAMissingOrStrayTable_AndNotOnAClosedMap()
    {
        var rules = new Dictionary<string, SignalReadService.ExternalWitnessRule> { ["sprk_document"] = SignalReadService.ExternalWitnessRule.DocumentNarrowing };
        WitnessRuleGaps(["sprk_document", "sprk_newtable"], rules).Should().Equal("no rule: sprk_newtable");
        WitnessRuleGaps(["sprk_newtable"], new Dictionary<string, SignalReadService.ExternalWitnessRule> { ["sprk_newtable"] = default, ["sprk_gone"] = default })
            .Should().Equal("not a lineage table: sprk_gone");
        WitnessRuleGaps(["sprk_document"], rules).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (e) must-fire, one per family
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Issue4155_AnExternalCaller_DoesNotSeeADocumentWitnessTheNarrowingHides_ContextLineLeftOut_ClauseLineWithheld()
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var hidden = world.Record("sprk_document", readers: [Alice]);
        var shown = world.Record("sprk_document", readers: [Alice]);
        world.HiddenByNarrowing.Add(hidden);
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ContextLine("sprk_document", shown, "External Redline"),
            ContextLine("sprk_document", hidden, "Clean copy"),
            ClauseLine("sprk_document", hidden, "Restricted memo", 0)));

        var body = await OkAsync(world, Alice);

        var raw = RawEvidenceOf(body, s);
        raw.Should().NotContain("Clean copy").And.NotContain("Restricted memo").And.NotContain(WitnessSender);
        var lines = EvidenceOf(body, s);
        lines.Should().HaveCount(2, "the hidden document's context line is left out");
        lines[0].GetProperty("text").GetString().Should().Be("External Redline", "a document the narrowing shows keeps its label");
        IsWithheldLine(lines[1]).Should().BeTrue("the clause line keeps the D-142 withheld shape");
        lines[1].GetProperty("ref").GetString().Should().Be($"sprk_document:{hidden:D}");
        world.NarrowingCalls.Should().ContainSingle("ONE narrowing call per request").Which.Should().BeEquivalentTo(new[] { hidden, shown });
    }

    /// <summary>A world whose caller is external (<c>external</c>, a resolved external systemuser; <c>unresolved</c>, no matching systemuser)
    /// or whose externality lookup fails (<c>resolver-throws</c>, <c>flag-read-throws</c>, <c>lookup-failed</c>).</summary>
    private static World NarrowedCallerWorld(string caller) => caller switch
    {
        "external" => new World { CallerIsExternal = true },
        "unresolved" => new World { CallerUnresolved = true },
        "resolver-throws" => new World { CallerResolverThrows = true },
        "flag-read-throws" => new World { ExternalFlagReadThrows = true },
        "lookup-failed" => new World { CallerUnresolved = true, CallerUnresolvedReason = SignalReadService.CallerLookupFailedReason },
        _ => throw new ArgumentOutOfRangeException(nameof(caller), caller, "unknown caller"),
    };

    public static TheoryData<string> NarrowedCallers => new() { "external", "unresolved", "resolver-throws", "flag-read-throws", "lookup-failed" };

    [Theory]
    [MemberData(nameof(NarrowedCallers))]
    public async Task Issue4155_AnAnalysisWitness_IsAlwaysWithheld_FromACallerWhoIsNotAResolvedInternalSystemuser(string caller)
    {
        var world = NarrowedCallerWorld(caller);
        var m = world.Matter(readers: [Alice]);
        var shownDocument = world.Record("sprk_document", readers: [Alice]);
        var onShownDocument = world.Analysis(readers: [Alice], document: shownDocument);
        var standalone = world.Analysis(readers: [Alice]);
        var onRequest = world.Analysis(readers: [Alice], serviceRequest: Guid.NewGuid());
        // No policy on the row: the enrichment (which answers a failed lookup with 503) reads nothing, so the witness rule alone decides.
        var s = world.Signal(Decide, core: (MatterType, m), policy: Guid.Empty, evidence: Evidence(
            ClauseLine("sprk_analysis", onShownDocument, "Shown clause table", 0),
            ClauseLine("sprk_analysis", standalone, "Standalone analysis", 1),
            ClauseLine("sprk_analysis", onRequest, "Intake clause table", 2),
            ContextLine("sprk_analysis", standalone, "Standalone context")));

        var body = await OkAsync(world, Alice);

        Ids(body).Should().Equal(s);
        RawEvidenceOf(body, s).Should().NotContain("clause table").And.NotContain("Standalone").And.NotContain(WitnessSender);
        EvidenceOf(body, s).Should().HaveCount(3, "the analysis context line is left out").And.OnlyContain(l => IsWithheldLine(l));
        world.Requests.Should().Contain(r => r.StartsWith("sprk_analysises?", StringComparison.Ordinal), "the caller's own read returned them");
        world.AnalysisAppReads.Should().Be(0, "no app-only analysis read: the analysis is withheld whole");
        world.NarrowingCalls.Should().BeEmpty("no document decision is asked for an analysis");
    }

    [Fact]
    public async Task Issue4155_AnAnalysisWitness_IsStillShown_ToAnInternalCaller()
    {
        var world = new World();
        var m = world.Matter(readers: [Alice]);
        var document = world.Record("sprk_document", readers: [Alice]);
        world.HiddenByNarrowing.Add(document);
        var onDocument = world.Analysis(readers: [Alice], document: document);
        var onRequest = world.Analysis(readers: [Alice], serviceRequest: Guid.NewGuid());
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ClauseLine("sprk_analysis", onDocument, "Derived clause table", 0),
            ClauseLine("sprk_analysis", onRequest, "Intake clause table", 1)));

        var lines = EvidenceOf(await OkAsync(world, Alice), s);

        lines.Select(l => l.GetProperty("text").GetString()).Should().Equal("Derived clause table", "Intake clause table");
        lines.Should().OnlyContain(l => CarriesNoWithheldFlag(l));
        world.AnalysisAppReads.Should().Be(0);
        world.NarrowingCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_emailartifact")] // Never
    [InlineData("sprk_storedfile")] // HardDeny
    public async Task Issue4155_AnExternalCaller_DoesNotSeeANeverOrHardDenyWitness(string table)
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var witness = world.Record(table, readers: [Alice]);
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(ClauseLine(table, witness, "Never shown externally", 0)));

        var body = await OkAsync(world, Alice);

        RawEvidenceOf(body, s).Should().NotContain("Never shown externally");
        IsWithheldLine(EvidenceOf(body, s).Single()).Should().BeTrue();
        world.Requests.Should().Contain(r => r.StartsWith(table + "s?", StringComparison.Ordinal), "the caller's own read returned it");
    }

    [Fact]
    public async Task Issue4155_AnExternalCaller_DoesNotSeeACommunicationOrThreadWitness()
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var communication = world.AppCommunication(secureOwned: false, ("sprk_regardingmatter", "sprk_matter", m));
        var thread = world.Record("sprk_communicationthread", readers: [Alice]);
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ClauseLine("sprk_communication", communication, WitnessSubject, 0),
            ClauseLine("sprk_communicationthread", thread, "Thread subject", 1)));

        var body = await OkAsync(world, Alice);

        RawEvidenceOf(body, s).Should().NotContain(WitnessSubject).And.NotContain("Thread subject").And.NotContain(WitnessSender);
        EvidenceOf(body, s).Should().HaveCount(2).And.OnlyContain(l => IsWithheldLine(l));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (b) NFR-01: a narrowed witness cannot be told from one the caller cannot read
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Issue4155_ANarrowedWitness_IsByteForByteTheResponse_OfAWitnessTheCallersReadDoesNotReturn()
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var witness = world.Record("sprk_document", readers: [Alice]);
        var other = world.Record("sprk_document", readers: [Alice]);
        world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ContextLine("sprk_document", other, "External Redline"),
            ContextLine("sprk_document", witness, "Clean copy"),
            ClauseLine("sprk_document", witness, "Restricted memo", 0)));

        // 1. The caller reads the witness; the external narrowing hides it.
        world.HiddenByNarrowing.Add(witness);
        var narrowed = await (await GetAsync(world, Alice)).Content.ReadAsStringAsync();

        // 2. The caller's own read does not return the witness (the narrowing would show it).
        world.HiddenByNarrowing.Clear();
        world.OnlyReadableBy(witness, Bob);
        var unreadable = await (await GetAsync(world, Alice)).Content.ReadAsStringAsync();

        narrowed.Should().NotContain("Clean copy").And.NotContain("Restricted memo");
        narrowed.Should().Be(unreadable, "the clause line and the context line are shaped exactly as for a witness the caller cannot read");
    }

    /// <summary>The Decide-lane page as the MCP tools read it (<see cref="IDecisionCapability.ListDecidePageAsync"/>), serialized whole.</summary>
    private async Task<string> DecidePageJsonAsync(World world, Guid actingAs)
    {
        _factory.World = world;
        world.ActingAs = actingAs;
        using var scope = _factory.Services.CreateScope();
        var decisions = scope.ServiceProvider.GetRequiredService<IDecisionCapability>();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", actingAs.ToString("D"))], "Test"));

        var page = await decisions.ListDecidePageAsync(user, cursor: null, CancellationToken.None);

        page.Outcome.Should().Be(DecidePageOutcome.Ok);
        return JsonSerializer.Serialize(new { page.Items, page.Cores, page.NextCursor }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    [Fact]
    public async Task Issue4155_ANarrowedCommunication_IsByteForByteAnUnreadableOne_OnTheWorklistAndOnTheDecidePage()
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var communication = world.AppCommunication(secureOwned: false, ("sprk_regardingmatter", "sprk_matter", m));
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ClauseLine("sprk_communication", communication, WitnessSubject, 0),
            ContextLine("sprk_communication", communication, "Thread context")));
        var plain = world.Signal(Decide, core: (MatterType, m));

        // 1. The caller reads the communication (classified none); the external narrowing withholds it.
        var narrowedRest = await (await GetAsync(world, Alice)).Content.ReadAsStringAsync();
        var narrowedPage = await DecidePageJsonAsync(world, Alice);

        // 2. The caller's own read does not return the communication.
        world.OnlyReadableBy(communication, Bob);
        var unreadableRest = await (await GetAsync(world, Alice)).Content.ReadAsStringAsync();
        var unreadablePage = await DecidePageJsonAsync(world, Alice);

        Ids(JsonDocument.Parse(narrowedRest).RootElement).Should().BeEquivalentTo([s, plain], "the narrowing removes detail, never a row");
        narrowedRest.Should().NotContain(WitnessSubject).And.NotContain("Thread context");
        narrowedRest.Should().Be(unreadableRest, "the worklist shapes a narrowed communication exactly as one the caller cannot read");
        var items = JsonDocument.Parse(narrowedPage).RootElement.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("signalId").GetGuid()).Should().BeEquivalentTo([s, plain]);
        items.Single(i => i.GetProperty("signalId").GetGuid() == s).GetProperty("privilegeFlagged").GetBoolean()
            .Should().BeTrue("a communication the caller may not see flags its item, whichever rule hides it");
        narrowedPage.Should().Be(unreadablePage, "the Decide page's privilege flag cannot tell a narrowed communication from an unreadable one");
    }

    /// <summary>A communication line stored with no <c>text</c> and no <c>source</c>: the witness rule has no detail to judge on it.</summary>
    private static object BareCommunicationLine(Guid id) => new { kind = "communication", @ref = $"sprk_communication:{id:D}", tier = "Fact" };

    private static bool PrivilegeFlaggedOn(string pageJson, Guid signalId) =>
        JsonDocument.Parse(pageJson).RootElement.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("signalId").GetGuid() == signalId).GetProperty("privilegeFlagged").GetBoolean();

    [Fact]
    public async Task Issue4155_ACommunicationLineStoredWithoutDetail_FlagsItsItem_ForANarrowedCaller_AsAnUnreadableOneDoes()
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var communication = world.AppCommunication(secureOwned: false, ("sprk_regardingmatter", "sprk_matter", m));
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(BareCommunicationLine(communication)));
        var plain = world.Signal(Decide, core: (MatterType, m));

        // 1. The caller reads the communication (classified none); it is not a resolved internal systemuser.
        var narrowedRest = await (await GetAsync(world, Alice)).Content.ReadAsStringAsync();
        var narrowedPage = await DecidePageJsonAsync(world, Alice);

        // 2. The caller's own read does not return the communication.
        world.OnlyReadableBy(communication, Bob);
        var unreadableRest = await (await GetAsync(world, Alice)).Content.ReadAsStringAsync();
        var unreadablePage = await DecidePageJsonAsync(world, Alice);

        narrowedRest.Should().Be(unreadableRest);
        PrivilegeFlaggedOn(narrowedPage, s).Should().BeTrue("a line with no detail still names the communication the flag is derived from");
        PrivilegeFlaggedOn(narrowedPage, plain).Should().BeFalse("an item about no communication keeps its flag");
        narrowedPage.Should().Be(unreadablePage, "the Decide page cannot tell a narrowed reader's communication from an unreadable one");
    }

    [Fact]
    public async Task Issue4155_ACommunicationSubject_FlagsItsItem_ForANarrowedCaller_AsAnUnreadableOneDoes()
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var communication = world.AppCommunication(secureOwned: false, ("sprk_regardingmatter", "sprk_matter", m));
        // A communication subject is an untyped pair (it has no record-type catalog row).
        var s = world.Signal(Decide, core: (MatterType, m), subject: (null, communication));
        var plain = world.Signal(Decide, core: (MatterType, m));

        var narrowedPage = await DecidePageJsonAsync(world, Alice);
        world.OnlyReadableBy(communication, Bob);
        var unreadablePage = await DecidePageJsonAsync(world, Alice);

        PrivilegeFlaggedOn(narrowedPage, s).Should().BeTrue("the Signal's own communication subject decides the flag too");
        PrivilegeFlaggedOn(narrowedPage, s).Should().Be(PrivilegeFlaggedOn(unreadablePage, s));
        PrivilegeFlaggedOn(narrowedPage, plain).Should().BeFalse("an item about no communication keeps its flag");
    }

    [Fact]
    public async Task Issue4155_AnInternalCaller_AReadableUnclassifiedCommunication_DoesNotFlagItsItem_HoweverTheItemNamesIt()
    {
        var world = new World();
        var m = world.Matter(readers: [Alice]);
        var communication = world.AppCommunication(secureOwned: false, ("sprk_regardingmatter", "sprk_matter", m));
        var asClause = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(ClauseLine("sprk_communication", communication, WitnessSubject, 0)));
        var asBareLine = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(BareCommunicationLine(communication)));
        var asSubject = world.Signal(Decide, core: (MatterType, m), subject: (null, communication));

        var page = await DecidePageJsonAsync(world, Alice);

        new[] { asClause, asBareLine, asSubject }.Select(s => PrivilegeFlaggedOn(page, s))
            .Should().Equal([false, false, false], "an internal caller's own read of the classification decides, as before");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (c) fail closed
    // ---------------------------------------------------------------------------------------------------------------

    public static TheoryData<string> ExternalityLookupFaults => new() { "resolver-throws", "flag-read-throws", "lookup-failed" };

    [Theory]
    [MemberData(nameof(ExternalityLookupFaults))]
    public async Task Issue4155_WhenTheCallersExternalityCannotBeRead_TheWitnessesAreNarrowed_AndTheListIs200(string fault)
    {
        var world = fault switch
        {
            "resolver-throws" => new World { CallerResolverThrows = true },
            "flag-read-throws" => new World { ExternalFlagReadThrows = true },
            _ => new World { CallerUnresolved = true, CallerUnresolvedReason = SignalReadService.CallerLookupFailedReason },
        };
        var m = world.Matter(readers: [Alice]);
        var communication = world.AppCommunication(secureOwned: false, ("sprk_regardingmatter", "sprk_matter", m));
        var hidden = world.Record("sprk_document", readers: [Alice]);
        world.HiddenByNarrowing.Add(hidden);
        // No policy on the rows: the enrichment (which answers this fault with 503) reads nothing, so the witness rule alone decides.
        var s = world.Signal(Decide, core: (MatterType, m), policy: Guid.Empty, evidence: Evidence(
            ClauseLine("sprk_communication", communication, WitnessSubject, 0),
            ContextLine("sprk_document", hidden, "Clean copy")));
        var plain = world.Signal(Decide, core: (MatterType, m), policy: Guid.Empty);
        _factory.Logs.Warnings.Clear();

        var body = await OkAsync(world, Alice);

        Ids(body).Should().BeEquivalentTo([s, plain]);
        RawEvidenceOf(body, s).Should().NotContain(WitnessSubject).And.NotContain("Clean copy");
        EvidenceOf(body, s).Should().ContainSingle().Which.Should().Match<JsonElement>(l => IsWithheldLine(l));
        _factory.Logs.Warnings.Should().Contain(w => w.Contains("the caller's external flag could not be read", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Issue4155_WhenTheDocumentNarrowingFaults_EveryDocumentWitnessIsWithheld_AndTheListIsUnchanged(bool throws)
    {
        var world = new World { CallerIsExternal = true, NarrowingThrows = throws, NarrowingUnanswered = !throws };
        var m = world.Matter(readers: [Alice]);
        var document = world.Record("sprk_document", readers: [Alice]);
        var otherDocument = world.Record("sprk_document", readers: [Alice]);
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ContextLine("sprk_document", document, "Engagement letter"),
            ClauseLine("sprk_document", otherDocument, "Clause text", 0)));
        var plain = world.Signal(Decide, core: (MatterType, m));
        _factory.Logs.Warnings.Clear();

        var response = await GetAsync(world, Alice);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

        Ids(body).Should().BeEquivalentTo([s, plain]);
        EvidenceOf(body, s).Should().ContainSingle("the document's context line is left out").Which.Should().Match<JsonElement>(l => IsWithheldLine(l));
        _factory.Logs.Warnings.Should().Contain(w => w.Contains("the external narrowing of sprk_document witnesses failed", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (d) an internal caller: nothing is narrowed, nothing more is read
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Issue4155_AnInternalCaller_IsNotNarrowed_NoNarrowingOrAppOnlyAnalysisRead_AndOneExternalFlagRead()
    {
        var world = new World();
        var m = world.Matter(readers: [Alice]);
        var document = world.Record("sprk_document", readers: [Alice]);
        world.HiddenByNarrowing.Add(document);
        var analysis = world.Analysis(readers: [Alice], serviceRequest: Guid.NewGuid());
        var communication = world.AppCommunication(secureOwned: false, ("sprk_regardingmatter", "sprk_matter", m));
        var never = world.Record("sprk_emailartifact", readers: [Alice]);
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ContextLine("sprk_document", document, "Clean copy"),
            ClauseLine("sprk_analysis", analysis, "Intake clause table", 0),
            ClauseLine("sprk_communication", communication, WitnessSubject, 1),
            ClauseLine("sprk_emailartifact", never, "Email artifact", 2)));

        var body = await OkAsync(world, Alice);

        EvidenceOf(body, s).Select(l => l.GetProperty("text").GetString())
            .Should().Equal("Clean copy", "Intake clause table", WitnessSubject, "Email artifact");
        EvidenceOf(body, s).Should().OnlyContain(l => CarriesNoWithheldFlag(l));
        world.NarrowingCalls.Should().BeEmpty("an internal systemuser is never narrowed");
        world.AnalysisAppReads.Should().Be(0);
        world.ExternalFlagReads.Should().Be(1, "the enrichment and the witness rule share the one lookup");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Follow-up round: the map build, no request, a failed lookup in either order, a table outside the lineage
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Issue4155_TheMapBuild_ARegistryNeverOrHardDenyMarking_OverridesAListedEntry_AndYieldsWithheld()
    {
        var build = () => SignalReadService.BuildExternalWitnessRules(
        [
            ("sprk_document", ExternalMarkerKind.Never), // listed (document narrowing) and re-marked by the registry
            ("sprk_analysis", ExternalMarkerKind.HardDeny), // listed (withheld) and re-marked by the registry
            ("sprk_memo", ExternalMarkerKind.HardDeny), // listed (withheld) and re-marked by the registry
            ("sprk_newneverchild", ExternalMarkerKind.Never), // not listed: taken from the registry
            ("sprk_newnonechild", ExternalMarkerKind.None), // not listed, no marker that adds it
        ]);

        var rules = build.Should().NotThrow("a registry re-marking must never throw at type initialisation").Subject;
        rules["sprk_document"].Should().Be(SignalReadService.ExternalWitnessRule.Withheld, "a never-show marking fails closed over a listed narrowing");
        rules["sprk_analysis"].Should().Be(SignalReadService.ExternalWitnessRule.Withheld);
        rules["sprk_memo"].Should().Be(SignalReadService.ExternalWitnessRule.Withheld);
        rules["sprk_newneverchild"].Should().Be(SignalReadService.ExternalWitnessRule.Withheld);
        rules.Should().NotContainKey("sprk_newnonechild");
    }

    /// <summary>The tables listed with a narrowing rule (document narrowing) that <paramref name="registryMarkers"/>
    /// marks <see cref="ExternalMarkerKind.Never"/> or <see cref="ExternalMarkerKind.HardDeny"/>: the build withholds them, and a person
    /// decides whether the listing or the marking is wrong.</summary>
    private static List<string> ListedNarrowingMarkedNeverShown(
        IEnumerable<(string Table, ExternalMarkerKind Kind)> registryMarkers,
        IReadOnlyDictionary<string, SignalReadService.ExternalWitnessRule> listed) =>
        [.. registryMarkers
            .Where(m => m.Kind is ExternalMarkerKind.Never or ExternalMarkerKind.HardDeny
                && listed.TryGetValue(m.Table, out var rule)
                && rule is SignalReadService.ExternalWitnessRule.DocumentNarrowing)
            .Select(m => $"{m.Table} is listed as {listed[m.Table]} but the registry marks it {m.Kind}")
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void Issue4155_NoListedNarrowingTable_IsMarkedNeverOrHardDeny_InTheRealRegistry()
    {
        ListedNarrowingMarkedNeverShown(
                SecureChildLineage.Children.Values.Select(t => (t.LogicalName, t.External.Kind)),
                SignalReadService.ListedExternalWitnessRules)
            .Should().BeEmpty("the registry's never-show marking silently withholds a listed narrowing table; resolve the conflict");
    }

    [Fact]
    public void Issue4155_TheListedVersusRegistryGuard_FiresOnAConflict_AndNotWithout()
    {
        var listed = SignalReadService.ListedExternalWitnessRules;
        ListedNarrowingMarkedNeverShown(
            [("sprk_document", ExternalMarkerKind.Never), ("sprk_analysis", ExternalMarkerKind.HardDeny), ("sprk_memo", ExternalMarkerKind.HardDeny)],
            listed)
            .Should().Equal("sprk_document is listed as DocumentNarrowing but the registry marks it Never");
        ListedNarrowingMarkedNeverShown(
            [("sprk_document", ExternalMarkerKind.Predicate), ("sprk_memo", ExternalMarkerKind.Never), ("sprk_newneverchild", ExternalMarkerKind.Never)],
            listed)
            .Should().BeEmpty("a withheld listed table or an unlisted table marked never-show is no conflict");
    }

    /// <summary>An accessor with no current request (a host that reads outside one).</summary>
    private sealed class NoRequestAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get => null; set { } }
    }

    [Fact]
    public async Task Issue4155_WithNoRequestOnTheAccessor_AnExternalCallersDocumentWitnesses_AreWithheld()
    {
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var document = world.Record("sprk_document", readers: [Alice]);
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ContextLine("sprk_document", document, "Engagement letter"),
            ClauseLine("sprk_document", document, "Clause text", 0)));
        _factory.Logs.Warnings.Clear();
        using var noRequest = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<SignalReadService>();
            services.AddScoped(sp => ActivatorUtilities.CreateInstance<SignalReadService>(sp, (IHttpContextAccessor)new NoRequestAccessor()));
        }));
        _factory.World = world;
        world.ActingAs = Alice;
        using var client = noRequest.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test");

        var response = await client.GetAsync(Route);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        RawEvidenceOf(body, s).Should().NotContain("Engagement letter").And.NotContain("Clause text");
        EvidenceOf(body, s).Should().ContainSingle("the document's context line is left out").Which.Should().Match<JsonElement>(l => IsWithheldLine(l));
        world.NarrowingCalls.Should().BeEmpty("no request: the narrowing seam cannot be resolved");
        _factory.Logs.Warnings.Should().Contain(w => w.Contains("witnesses could not run (no-request)", StringComparison.Ordinal));
    }

    public static TheoryData<string, bool> FailedLookupInEitherOrder
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var fault in new[] { "resolver-throws", "flag-read-throws", "lookup-failed" })
            {
                data.Add(fault, false);
                data.Add(fault, true);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(FailedLookupInEitherOrder))]
    public async Task Issue4155_AFailedExternalityLookup_IsNeverReadAsInternal_WhicheverConsumerAsksFirst(string fault, bool narrowingFirst)
    {
        var world = fault switch
        {
            "resolver-throws" => new World { CallerResolverThrows = true },
            "flag-read-throws" => new World { ExternalFlagReadThrows = true },
            _ => new World { CallerUnresolved = true, CallerUnresolvedReason = SignalReadService.CallerLookupFailedReason },
        };
        var m = world.Matter(readers: [Alice]);
        var document = world.Record("sprk_document", readers: [Alice]);
        var evidence = Evidence(ClauseLine("sprk_document", document, "Clause text", 0));
        if (narrowingFirst)
        {
            // The Decided set starts no policy read beside the witness rule: the witness narrowing (9) asks first, the enrichment (11) after.
            var record = world.Decision(readers: [Alice], number: "DR-04155");
            world.Signal(Decide, core: (MatterType, m), sets: ["decided"], resolvedOn: world.Now.AddDays(-2), decisionRecord: record, evidence: evidence);
        }
        else
        {
            // The open sets start the policy read before the witness rule: the enrichment asks first.
            world.Signal(Decide, core: (MatterType, m), evidence: evidence);
        }

        _factory.Logs.Warnings.Clear();

        var response = await GetAsync(world, Alice, narrowingFirst ? "?set=decided" : "");

        world.FirstLookupStack.Should().Contain(narrowingFirst ? "NarrowedForExternalCallerAsync" : "ReadPolicyColumnsAsync", "the order under test");
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "the enrichment never reads a failed lookup as an answer");
        (await Problem(response)).GetProperty("reasonCode").GetString().Should().Be("ontology.signal.worklist_unavailable");
        world.PolicyReads.Should().BeEmpty();
        world.NarrowingCalls.Should().ContainSingle("the witness narrowing treated the failed lookup as external, never as internal")
            .Which.Should().Equal(document);
        _factory.Logs.Warnings.Should().Contain(w => w.Contains("the caller's external flag could not be read", StringComparison.Ordinal));
        world.ExternalFlagReads.Should().BeLessThanOrEqualTo(1, "one lookup per request, shared by both consumers");
    }

    [Fact]
    public async Task Issue4155_AnExternalCaller_DoesNotSeeAWitnessNamingATableOutsideTheLineage()
    {
        // WitnessOf rejects a table that is not a lineage child before any read or narrowing, so the map's default (withheld) is never
        // reached for it: the line is withheld because no read returns its ref, for this caller as for any other.
        var world = new World { CallerIsExternal = true };
        var m = world.Matter(readers: [Alice]);
        var madeUp = Guid.NewGuid();
        var s = world.Signal(Decide, core: (MatterType, m), evidence: Evidence(
            ClauseLine("sprk_madeuptable", madeUp, "Made-up clause", 0),
            ContextLine("sprk_madeuptable", madeUp, "Made-up context")));

        var body = await OkAsync(world, Alice);

        SignalSuppressionService.WitnessOf($"sprk_madeuptable:{madeUp:D}").Should().BeNull();
        RawEvidenceOf(body, s).Should().NotContain("Made-up").And.NotContain(WitnessSender);
        EvidenceOf(body, s).Should().HaveCount(2).And.OnlyContain(l => IsWithheldLine(l),
            "a ref naming no witness table is not a context line, so both keep the withheld shape");
        world.Requests.Should().NotContain(r => r.StartsWith("sprk_madeuptable", StringComparison.Ordinal));
        world.NarrowingCalls.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // (9b) the Duplicate sentence: no earlier-invoice detail for a caller who is not a resolved internal systemuser
    // ---------------------------------------------------------------------------------------------------------------

    public static TheoryData<string> DuplicateCallers => new() { "internal", "external", "unresolved", "resolver-throws", "flag-read-throws", "lookup-failed" };

    [Theory]
    [MemberData(nameof(DuplicateCallers))]
    public async Task Issue4155_ADuplicatesEarlierInvoiceDetail_IsShownOnlyToAResolvedInternalCaller(string caller)
    {
        var world = caller == "internal" ? new World() : NarrowedCallerWorld(caller);
        var m = world.Matter(readers: [Alice]);
        var current = world.Invoice([Alice], VendorOrg);
        var earlier = world.Invoice([Alice], VendorOrg);
        // No policy on the row: the enrichment (which answers a failed lookup with 503) reads nothing, so the Duplicate rule alone decides.
        var s = world.Signal(Decide, core: (MatterType, m), subject: (NotCoreType, current), title: DuplicateTitle,
            evidence: DuplicateEvidence(earlier), sentence: QuotedSentence, policy: Guid.Empty);

        var body = await OkAsync(world, Alice);

        Ids(body).Should().Equal(s);
        if (caller == "internal")
        {
            ShouldKeepTheEarlierInvoice(body, s, storedLines: 5);
            world.Requests.Should().Contain(r => r.StartsWith(EarlierInvoiceRead, StringComparison.Ordinal));
            return;
        }

        ShouldWithholdTheEarlierInvoice(body, s, earlier.ToString("D"));
        Item(body, s).GetProperty("evidenceRefs").GetString().Should().NotContain(EarlierNumber);
        world.Requests.Should().NotContain(r => r.StartsWith(EarlierInvoiceRead, StringComparison.Ordinal),
            "nothing is shown to such a caller, so the earlier invoice is not read");
    }
}
