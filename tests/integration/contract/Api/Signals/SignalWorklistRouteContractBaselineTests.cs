using System.Net;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.Contract.Signals;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

// spaarkeai-mcp-bff-api-r1 task 011 (FR-09): byte-level golden contract tests of GET /api/v1/signals/worklist, recorded from the code as
// it is before the decision-capability extraction (tasks 012-017). The route runs through the REAL BFF pipeline of SignalReadRouteTests
// (routing, RequireAuthorization, the handler, SignalReadService) over the same scripted caller Dataverse (World). This file is a part of
// SignalReadRouteTests so it reuses that harness; it lives under tests/integration/contract/ (a KEEP path) and is compiled into the
// IntegrationTests assembly by the link in its csproj, and removed from the unit-test assembly's contract glob.
//
// World mints its ids with Guid.NewGuid(), so these cases compare with generatedGuids: true (each GUID becomes <guid-N>, N the order of
// first appearance). Nothing else is normalised. The golden files are in Baselines/ and are never edited to make a refactor pass.
public sealed partial class SignalReadRouteTests
{
    private static async Task<GoldenContract.Observed> ObserveAsync(HttpResponseMessage response)
    {
        using (response)
        {
            return await GoldenContract.ObserveAsync(response);
        }
    }

    private static void VerifyWorklist(string caseName, GoldenContract.Observed observed, int status, string? reasonCode = null)
    {
        observed.Status.Should().Be(status, observed.Body);
        if (reasonCode is not null)
        {
            JsonDocument.Parse(observed.Body).RootElement.GetProperty("reasonCode").GetString().Should().Be(reasonCode, observed.Body);
        }

        GoldenContract.AssertMatches(caseName, observed, generatedGuids: true);
    }

    /// <summary>One world that exercises every member of a row: a Decide matter item with its evidence and sentence, a Do item the
    /// caller owns, a billing line item and a billing invoice item (both carry invoiceReview, task 174), and one item in each of the
    /// closedToday, closedEarlier and suppressed sets.</summary>
    private static World ContractWorld()
    {
        var world = new World();
        var m = world.Matter(readers: [Alice], name: "Acme v Widget", number: "MAT-0042");
        world.Signal(Decide, core: (MatterType, m), severity: Critical, workType: 100000001, shortName: "Budget gap",
            title: "Fee change without a budget revision", subjectName: "RE: revised fees", firstDetected: "2026-10-01T09:00:00Z",
            evidence: "[{\"type\":\"sprk_communication\"}]", sentence: "Fees rose 12% with no budget revision on file.");
        world.Signal(Do, core: (MatterType, m), subject: (EventType, world.Event(owner: Alice)), severity: Warning, shortName: "Event follow-up",
            title: "Prepare for the hearing", subjectName: "Hearing", firstDetected: "2026-10-02T09:00:00Z");

        var invoice = world.Invoice([Alice], VendorOrg, matter: m);
        var line = world.BillingEvent([Alice], invoice);
        // Distinct raise dates, so the order of equal-severity rows never depends on a generated id.
        world.Signal(Decide, core: (MatterType, m), subject: (BillingEventType, line), title: DuplicateTitle, evidence: "[]", sentence: QuotedSentence,
            firstDetected: "2026-10-03T09:00:00Z");
        var invoiceSubject = world.Invoice([Alice], VendorOrg, matter: m);
        world.Signal(Decide, core: (MatterType, m), subject: (NotCoreType, invoiceSubject), title: DuplicateTitle, evidence: "[]", sentence: QuotedSentence,
            firstDetected: "2026-10-04T09:00:00Z");

        var now = world.Now;
        world.Signal(Decide, core: (MatterType, m), title: "Closed today item", shortName: "Closed rule", sets: ["closedToday", "closedEarlier"], resolvedOn: now.AddSeconds(-1));
        world.Signal(Decide, core: (MatterType, m), title: "Closed earlier item", shortName: "Closed rule", sets: ["closedToday", "closedEarlier"], resolvedOn: now.AddHours(-49));
        world.Signal(Decide, core: (MatterType, m), title: "Suppressed item", shortName: "Quiet rule", sets: ["suppressed"], suppressedUntil: now.AddDays(10));
        return world;
    }

    [Fact]
    public async Task ContractBaseline_Worklist_200_Lanes() =>
        VerifyWorklist("worklist.200.lanes", await ObserveAsync(await GetAsync(ContractWorld(), Alice)), 200);

    [Fact]
    public async Task ContractBaseline_Worklist_200_ClosedToday() =>
        VerifyWorklist("worklist.200.closed-today", await ObserveAsync(await GetAsync(ContractWorld(), Alice, "?set=closedToday")), 200);

    [Fact]
    public async Task ContractBaseline_Worklist_200_ClosedEarlier() =>
        VerifyWorklist("worklist.200.closed-earlier", await ObserveAsync(await GetAsync(ContractWorld(), Alice, "?set=closedEarlier")), 200);

    [Fact]
    public async Task ContractBaseline_Worklist_200_Suppressed() =>
        VerifyWorklist("worklist.200.suppressed", await ObserveAsync(await GetAsync(ContractWorld(), Alice, "?set=suppressed")), 200);

    [Fact]
    public async Task ContractBaseline_Worklist_200_DecidedAndEmpty() =>
        VerifyWorklist("worklist.200.decided-empty", await ObserveAsync(await GetAsync(new World(), Alice, "?set=decided")), 200);

    /// <summary>Task 226 (#2015, D-231): the Decided set read record-first. A Signal reviewed twice (an inquiry, then the decision) is
    /// two items, each with its own record; an email-gate record on the same matter is in the group's <c>records</c> with its summary;
    /// a gate record with no core record whose communication the caller reads is a Not filed group with only <c>records</c>.</summary>
    [Fact]
    public async Task ContractBaseline_Worklist_200_Decided()
    {
        var world = new World();
        var m = world.Matter(readers: [Alice], name: "Acme v Widget", number: "MAT-0042");
        var inquiry = world.Decision(readers: [Alice], number: "DR-00010", decidedOn: "2026-10-01T09:00:00Z", steps: StepsEnvelope);
        var decision = world.Decision(readers: [Alice], number: "DR-00011", decidedOn: "2026-10-12T09:00:00Z");
        var s = world.Signal(Decide, core: (MatterType, m), shortName: "Budget gap", title: "Fee change without a budget revision",
            firstDetected: "2026-09-30T09:00:00Z", sets: ["closedEarlier", "decided"], resolvedOn: world.Now.AddDays(-2), decisionRecord: decision);
        world.Resolves(inquiry, s);
        world.GateDecision(readers: [Alice], core: (MatterType, m), number: "DR-00900", decidedOn: "2026-10-14T09:30:00Z");
        world.GateDecision(readers: [Alice], communication: world.Record("sprk_communication", [Alice]), number: "DR-00901",
            name: "Judgement: denied (recipient outside the matter)", decidedOn: "2026-10-13T09:30:00Z");

        VerifyWorklist("worklist.200.decided", await ObserveAsync(await GetAsync(world, Alice, "?set=decided")), 200);
    }

    /// <summary>Task 235 (#3283, D-234): the Decided set lists the writer's Record Procedure, billing and assign-firm records that resolved
    /// no Signal in their core record's <c>records</c> (D-236: invoice-level billing codes only, never a line decision), with their summary
    /// and confirming user and no item to open, beside a Signal's item on the same matter; on a project with no item they are a group of
    /// their own. The existing Decided baseline above is unchanged.</summary>
    [Fact]
    public async Task ContractBaseline_Worklist_200_Decided_SignalLessRecords()
    {
        const string NoSignal = "{\"reviewId\":\"0b7a9b5e-5555-4c2e-9a54-000000000235\",\"resolvedSignalIds\":[],\"steps\":[]}";
        var world = new World();
        var m = world.Matter(readers: [Alice], name: "Acme v Widget", number: "MAT-0042");
        var p = world.Record("sprk_project", [Alice], new() { ["sprk_projectname"] = "Office move", ["sprk_projectnumber"] = "PRJ-0007" });
        var decision = world.Decision(readers: [Alice], number: "DR-00011", decidedOn: "2026-10-12T09:00:00Z");
        world.Signal(Decide, core: (MatterType, m), shortName: "Budget gap", title: "Fee change without a budget revision",
            firstDetected: "2026-09-30T09:00:00Z", sets: ["closedEarlier", "decided"], resolvedOn: world.Now.AddDays(-2), decisionRecord: decision);
        world.Decision(readers: [Alice], number: "DR-00700", decidedOn: "2026-10-14T09:30:00Z", name: "Judgement: Assign Procedure",
            core: (MatterType, m), actionCode: "assign-procedure", steps: NoSignal);
        world.Decision(readers: [Alice], number: "DR-00701", decidedOn: "2026-10-13T09:30:00Z", name: "Judgement: Set firm",
            core: (MatterType, m), actionCode: "assign-firm", steps: NoSignal);
        world.Decision(readers: [Alice], number: "DR-00702", decidedOn: "2026-10-11T09:30:00Z", name: "Judgement: Approve invoice",
            core: (ProjectType, p), actionCode: "approve-invoice", steps: NoSignal);

        VerifyWorklist("worklist.200.decided-signal-less", await ObserveAsync(await GetAsync(world, Alice, "?set=decided")), 200);
    }

    [Fact]
    public async Task ContractBaseline_Worklist_400_UnknownSet() =>
        VerifyWorklist("worklist.400.unknown-set", await ObserveAsync(await GetAsync(new World(), Alice, "?set=everything")), 400);

    [Fact]
    public async Task ContractBaseline_Worklist_401_Anonymous()
    {
        using var client = _factory.CreateClient();
        VerifyWorklist("worklist.401.anonymous", await ObserveAsync(await client.GetAsync(Route)), 401);
    }

    [Fact]
    public async Task ContractBaseline_Worklist_403_CallerUnresolved()
    {
        var world = new World();
        world.Signal(Decide, core: (MatterType, world.Matter(readers: [Alice])), title: "x");
        VerifyWorklist("worklist.403.caller-unresolved", await ObserveAsync(await GetAsync(world, actingAs: null)), 403, "sdap.access.deny.caller_unresolved");
    }

    [Fact]
    public async Task ContractBaseline_Worklist_503_Unavailable_ACoreReadFaults()
    {
        var world = new World();
        world.Signal(Decide, core: (MatterType, world.Matter(readers: [Alice])), title: "x");
        world.FaultingTables.Add("sprk_matter");
        VerifyWorklist("worklist.503.unavailable", await ObserveAsync(await GetAsync(world, Alice)), 503, "ontology.signal.worklist_unavailable");
    }

    [Fact]
    public async Task ContractBaseline_Worklist_503_TooManySignals_MoreThanMaxPagesOfSignals()
    {
        // The service reports internal reason "too_many_signals"; the route answers the same 503 worklist_unavailable body as any fault
        // (the internal reason is logged, never returned). The case pins that: no truncated list, and no new reason code on the wire.
        var world = new World { PageSize = 1 };
        var m = world.Matter(readers: [Alice]);
        for (var i = 0; i < SignalReadService.MaxPages + 1; i++)
        {
            world.Signal(Decide, core: (MatterType, m), title: "Signal " + i);
        }

        VerifyWorklist("worklist.503.too-many-signals", await ObserveAsync(await GetAsync(world, Alice)), 503, "ontology.signal.worklist_unavailable");
    }

    // ── spaarke-intake-pipeline-r1 task 025: the row's claim (the same fact as the decision plan's prerequisite) ─────────────────────

    /// <summary>Three intake Work Items, each its request's own core record: unclaimed, the caller's, someone else's (named only by the
    /// display text the caller's read returned), and a matter item beside them that needs no claim.</summary>
    private static (World World, Guid Unclaimed, Guid Mine, Guid Other, Guid Matter) ClaimWorld()
    {
        var world = new World();
        var unclaimed = world.Record("sprk_servicerequest", readers: [Alice]);
        var mine = world.Record("sprk_servicerequest", readers: [Alice]);
        var other = world.Record("sprk_servicerequest", readers: [Alice]);
        world.Signal(Decide, core: (ServiceRequestType, unclaimed), shortName: "Intake approval", title: "Unclaimed request", firstDetected: "2026-11-01T09:00:00Z");
        world.Signal(Decide, core: (ServiceRequestType, mine), shortName: "Intake approval", title: "My request", firstDetected: "2026-11-02T09:00:00Z");
        world.Signal(Decide, core: (ServiceRequestType, other), shortName: "Intake approval", title: "Their request", firstDetected: "2026-11-03T09:00:00Z");
        var matter = world.Matter(readers: [Alice], name: "Acme v Widget", number: "MAT-0042");
        world.Signal(Decide, core: (MatterType, matter), shortName: "Budget gap", title: "Fee change without a budget revision", firstDetected: "2026-11-04T09:00:00Z");
        world.Claims.Claims = new()
        {
            [unclaimed] = new WorklistClaim(WorkItemClaimStates.Unclaimed, CanClaim: true),
            [mine] = new WorklistClaim(WorkItemClaimStates.Mine),
            [other] = new WorklistClaim(WorkItemClaimStates.Other, "Team Member B"),
        };
        return (world, unclaimed, mine, other, matter);
    }

    /// <summary>The items in the lanes ("To decide" and Do), by title, with their claim member.</summary>
    private static Dictionary<string, JsonElement?> ClaimsByTitle(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("lanes").EnumerateArray()
            .SelectMany(l => l.GetProperty("groups").EnumerateArray())
            .SelectMany(g => g.GetProperty("items").EnumerateArray())
            .ToDictionary(i => i.GetProperty("title").GetString()!, i => i.TryGetProperty("claim", out var c) ? c : (JsonElement?)null);

    /// <summary>Owner 2026-12-11: the items the response lists as waiting on someone else (out of the lanes), by title, with their claim.</summary>
    private static Dictionary<string, JsonElement?> WaitingByTitle(string body) =>
        JsonDocument.Parse(body).RootElement.TryGetProperty("waiting", out var waiting)
            ? waiting.EnumerateArray()
                .SelectMany(g => g.GetProperty("items").EnumerateArray())
                .ToDictionary(i => i.GetProperty("title").GetString()!, i => i.TryGetProperty("claim", out var c) ? c : (JsonElement?)null)
            : new Dictionary<string, JsonElement?>();

    [Fact]
    public async Task ContractBaseline_Worklist_200_Lanes_IntakeItemsCarryTheirClaimState()
    {
        var (world, unclaimed, mine, other, _) = ClaimWorld();

        var observed = await ObserveAsync(await GetAsync(world, Alice));

        var claims = ClaimsByTitle(observed.Body);
        claims["Unclaimed request"]!.Value.GetProperty("state").GetString().Should().Be(WorkItemClaimStates.Unclaimed);
        claims["Unclaimed request"]!.Value.GetProperty("canClaim").GetBoolean().Should().BeTrue("the caller could claim it, so the row may offer Claim");
        claims["My request"]!.Value.GetProperty("state").GetString().Should().Be(WorkItemClaimStates.Mine);
        claims["My request"]!.Value.TryGetProperty("claimedByName", out _).Should().BeFalse();
        claims["My request"]!.Value.TryGetProperty("canClaim", out _).Should().BeFalse("only an unclaimed item the caller could claim carries it");
        // Owner 2026-12-11: someone else's item is not the caller's to decide: it leaves the lanes (and their counts) for "waiting".
        claims.Should().NotContainKey("Their request");
        var waiting = WaitingByTitle(observed.Body);
        waiting["Their request"]!.Value.TryGetProperty("canClaim", out _).Should().BeFalse();
        waiting["Their request"]!.Value.GetProperty("claimedByName").GetString().Should().Be("Team Member B");
        claims["Fee change without a budget revision"].Should().BeNull("a matter item needs no claim, so it carries no member");
        world.Claims.Asked.Should().ContainSingle("ONE describe for all of the handler's items").Which.Should().BeEquivalentTo(new[] { unclaimed, mine, other });
        VerifyWorklist("worklist.200.lanes.claims", observed, 200);
    }

    [Fact]
    public async Task Worklist_TheClaimFactCannotBeRead_ListsTheItemsWithoutClaim_NeverFailsTheList()
    {
        var (world, _, _, _, _) = ClaimWorld();
        world.Claims.Claims = null;

        var observed = await ObserveAsync(await GetAsync(world, Alice));

        observed.Status.Should().Be(200, observed.Body);
        var claims = ClaimsByTitle(observed.Body);
        claims.Should().HaveCount(4, "every item is still listed: a claim that could not be read never hides an item (fail visible)");
        claims.Values.Should().OnlyContain(c => c == null, "a state that could not be read is omitted, never guessed");
        JsonDocument.Parse(observed.Body).RootElement.TryGetProperty("waiting", out _).Should().BeFalse("nothing is known to be someone else's");
    }

    /// <summary>
    /// Owner 2026-12-11 (task 029 sitting): "To decide" lists an item with a claim handler only when the caller can act on it: unclaimed
    /// AND claimable by the caller, or claimed by the caller. Someone else's, and an unclaimed one the caller cannot claim, move to
    /// <c>waiting</c> with their claim, so the counts follow and a record's own page can still say who holds it. An item whose core
    /// table has no claim handler (a matter) is untouched.
    /// </summary>
    [Fact]
    public async Task Worklist_ToDecide_ListsOnlyTheItemsTheCallerCanActOn_AndTheRestAsWaiting_2026_12_11()
    {
        var (world, _, _, _, _) = ClaimWorld();
        var notClaimable = world.Record("sprk_servicerequest", readers: [Alice]);
        world.Signal(Decide, core: (ServiceRequestType, notClaimable), shortName: "Intake approval", title: "Another team's request", firstDetected: "2026-11-05T09:00:00Z");
        world.Claims.Claims![notClaimable] = new WorklistClaim(WorkItemClaimStates.Unclaimed);

        var observed = await ObserveAsync(await GetAsync(world, Alice));

        observed.Status.Should().Be(200, observed.Body);
        ClaimsByTitle(observed.Body).Keys.Should().BeEquivalentTo(
            ["Unclaimed request", "My request", "Fee change without a budget revision"],
            "unclaimed and claimable, mine, and an item with no claim handler are the caller's to decide");
        var waiting = WaitingByTitle(observed.Body);
        waiting.Keys.Should().BeEquivalentTo(["Their request", "Another team's request"]);
        waiting["Their request"]!.Value.GetProperty("state").GetString().Should().Be(WorkItemClaimStates.Other);
        waiting["Another team's request"]!.Value.GetProperty("state").GetString().Should().Be(WorkItemClaimStates.Unclaimed);
        waiting["Another team's request"]!.Value.TryGetProperty("canClaim", out _).Should().BeFalse();
        JsonDocument.Parse(observed.Body).RootElement.GetProperty("waiting").EnumerateArray()
            .Select(g => g.GetProperty("core").GetProperty("recordType").GetString()).Should().OnlyContain(t => t == "sprk_servicerequest",
                "a waiting item keeps its core record, so a record's page can find it");
    }

    [Fact]
    public async Task Worklist_AnItemWhoseClaimabilityCouldNotBeRead_StaysInTheDecideLane_WithNoClaimMember_NotWaiting_2026_12_11()
    {
        // Re-check F1: the intake handler answers Unclaimed / CanClaim=false marked "claimability unknown" on a faulted team read or rights
        // probe (so the plan keeps its claim gate). The worklist must read that as "no answer", not as "cannot claim": the item stays in
        // the lane with no claim member (the existing claim-read-fault rule), the marker is never serialized, and a real "cannot claim"
        // (the control) still moves to waiting.
        var (world, _, _, _, _) = ClaimWorld();
        var unknown = world.Record("sprk_servicerequest", readers: [Alice]);
        world.Signal(Decide, core: (ServiceRequestType, unknown), shortName: "Intake approval", title: "Unknown claimability", firstDetected: "2026-11-05T09:00:00Z");
        world.Claims.Claims![unknown] = new WorklistClaim(WorkItemClaimStates.Unclaimed, ClaimabilityUnknown: true);

        var observed = await ObserveAsync(await GetAsync(world, Alice));

        observed.Status.Should().Be(200, observed.Body);
        var claims = ClaimsByTitle(observed.Body);
        claims.Should().ContainKey("Unknown claimability", "an item whose claimability is unknown stays in the Decide lane");
        claims["Unknown claimability"].Should().BeNull("no claim member: a state nobody could read is omitted, never guessed");
        WaitingByTitle(observed.Body).Should().NotContainKey("Unknown claimability");
        WaitingByTitle(observed.Body).Should().ContainKey("Their request", "control: a real 'someone else holds it' answer still waits");
        observed.Body.Should().NotContain("laimabilityUnknown", "the marker is server-side only");
    }

    [Fact]
    public async Task Worklist_ASecondarySet_IsNotFilteredByClaim_2026_12_11()
    {
        var world = new World();
        var request = world.Record("sprk_servicerequest", readers: [Alice]);
        world.Signal(Decide, core: (ServiceRequestType, request), shortName: "Intake approval", title: "Approved request",
            sets: ["closedToday", "closedEarlier"], resolvedOn: world.Now.AddSeconds(-1));
        world.Claims.Claims = new() { [request] = new WorklistClaim(WorkItemClaimStates.Other, "Team Member B") };

        var observed = await ObserveAsync(await GetAsync(world, Alice, "?set=closedToday"));

        observed.Status.Should().Be(200, observed.Body);
        ClaimsByTitle(observed.Body).Should().ContainKey("Approved request");
        JsonDocument.Parse(observed.Body).RootElement.TryGetProperty("waiting", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Worklist_ACallerWhoCannotReadTheRequest_GetsNoRow_AndTheClaimFactIsNotAskedForIt()
    {
        var (world, _, _, _, _) = ClaimWorld();

        var observed = await ObserveAsync(await GetAsync(world, Bob));

        observed.Status.Should().Be(200, observed.Body);
        ClaimsByTitle(observed.Body).Should().BeEmpty();
        world.Claims.Asked.Should().BeEmpty("the claim fact is read only for rows the caller already reads");
    }

    [Fact]
    public async Task Worklist_AClosedIntakeItem_CarriesNoClaim_AndTheFactIsNotRead()
    {
        var world = new World();
        var request = world.Record("sprk_servicerequest", readers: [Alice]);
        world.Signal(Decide, core: (ServiceRequestType, request), shortName: "Intake approval", title: "Approved request",
            sets: ["closedToday", "closedEarlier"], resolvedOn: world.Now.AddSeconds(-1));
        world.Claims.Claims = new() { [request] = new WorklistClaim(WorkItemClaimStates.Mine) };

        var observed = await ObserveAsync(await GetAsync(world, Alice, "?set=closedToday"));

        observed.Status.Should().Be(200, observed.Body);
        ClaimsByTitle(observed.Body)["Approved request"].Should().BeNull();
        world.Claims.Asked.Should().BeEmpty("only the open lanes carry a claim");
    }
}
