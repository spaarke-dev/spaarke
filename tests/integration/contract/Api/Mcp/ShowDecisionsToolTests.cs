// CONTRACT — spaarke_show_decisions and spaarke_list_decision_page on POST /mcp/legal-operations (spaarkeai-mcp-bff-api-r1 task 022;
// spec FR-03, FR-05, FR-14, NFR-02, NFR-05). KEEP path: endpoint-contract.
//
// WHAT RUNS: the two PRODUCTION tools on the production MCP host (DecisionToolsTestHost: AddMcpModule, MapMcpEndpoints, RateLimitingModule,
// Kestrel, JwtBearer), over a boundary double of IDecisionCapability that pages a 200-item seed through the PRODUCTION DecideLanePaging
// and DecideCursor. NOT HERE: the FR-04 privilege reduction (tests/integration/auth/Mcp/DecisionsPrivilegeReductionTests.cs); the
// capability's own reads, ordering and privilege derivation (tasks 015 and 018, DecideLanePagingTests); the category partition's parity
// with the Console (DecideLaneCategoriesParityTests and laneCountFilters.parity.test.ts, one shared fixture).

using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp;

public sealed class ShowDecisionsToolTests
{
    private const int MaxResultBytes = 64 * 1024;
    private const string ConsoleLink =
        DecisionToolsTestHost.EnvironmentUrl + "/main.aspx?pagetype=webresource&webresourceName=" + DecisionsTextSummary.ConsoleWebResource;

    private static readonly string Token = DecisionToolsTestHost.MintToken(Guid.Parse("0220aaaa-0000-4000-8000-000000000022"));

    // ---- tools/list -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_ShowDecisions_IsReadOnly_ModelAndAppVisible_WithTheWidget_AndAOneEnumSchema()
    {
        await using var host = await DecisionToolsTestHost.StartAsync(new DecideLaneDouble(DecideLaneSeed.Build()));

        var show = (await host.ListToolsAsync(Token))[ShowDecisionsTool.Name];

        show.GetProperty("title").GetString().Should().Be("Show my decisions");
        var description = show.GetProperty("description").GetString()!;
        description.Length.Should().BeLessThanOrEqualTo(1024);
        description.Should().Contain("Use for:").And.Contain("Not for:");
        show.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        show.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
        var ui = show.GetProperty("_meta").GetProperty("ui");
        ui.GetProperty("resourceUri").GetString().Should().Be("ui://spaarke/decisions.html");
        ui.GetProperty("visibility").EnumerateArray().Select(v => v.GetString()).Should().Equal("model", "app");

        var schema = show.GetProperty("inputSchema");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.TryGetProperty("required", out _).Should().BeFalse("category is optional");
        var properties = schema.GetProperty("properties").EnumerateObject().ToList();
        properties.Select(p => p.Name).Should().Equal("category");
        properties[0].Value.GetProperty("enum").EnumerateArray().Select(v => v.GetString())
            .Should().Equal("all", "invoiceDecisions", "reviewIntake", "askOutsideCounsel", "approveOrRebudget", "chaseReply", "other");
    }

    [Fact]
    public async Task ToolsList_ThePagingTool_IsAppOnly_AndReadOnly_WithOnlyACursor_AndNoWriteToolIsModelVisible()
    {
        await using var host = await DecisionToolsTestHost.StartAsync(new DecideLaneDouble(DecideLaneSeed.Build()));

        var tools = await host.ListToolsAsync(Token);
        var page = tools[ListDecisionPageTool.Name];

        page.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        page.GetProperty("_meta").GetProperty("ui").GetProperty("visibility").EnumerateArray().Select(v => v.GetString()).Should().Equal("app");
        page.GetProperty("inputSchema").GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().Equal("cursor");
        page.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();

        // FR-14: every tool the model can see is read-only (a tool with no visibility is model-visible by default).
        foreach (var (name, tool) in tools)
        {
            var modelVisible = !tool.TryGetProperty("_meta", out var meta)
                               || !meta.TryGetProperty("ui", out var toolUi)
                               || !toolUi.TryGetProperty("visibility", out var visibility)
                               || visibility.EnumerateArray().Any(v => v.GetString() == "model");
            if (modelVisible)
            {
                tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeTrue($"{name} is model-visible");
            }
        }
    }

    // ---- arguments ----------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("\"decisions\"")]
    [InlineData("\"ChaseReply\"")]
    [InlineData("5")]
    public async Task ShowDecisions_AnInvalidCategory_IsAnIsErrorResult_ListingTheValidValues_AndReadsNothing(string categoryJson)
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build());
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, new { category = JsonDocument.Parse(categoryJson).RootElement }, Token);

        result.GetProperty("isError").GetBoolean().Should().BeTrue("a bad argument is a tool result the model can fix, not a transport error");
        var error = result.GetProperty("structuredContent");
        error.GetProperty("reasonCode").GetString().Should().Be(DecisionCommitReasons.InvalidParameter);
        var message = error.GetProperty("message").GetString()!;
        foreach (var key in DecideLaneCategories.Keys)
        {
            message.Should().Contain(key);
        }

        lane.LaneReads.Should().Be(0);
        lane.PageReads.Should().Be(0);
    }

    [Fact]
    public async Task BothTools_AnArgumentTheyDoNotTake_IsAnIsErrorResult_NotIgnored()
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build());
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var show = await host.CallAsync(ShowDecisionsTool.Name, new { category = "all", matter = "MAT-0001" }, Token);
        var page = await host.CallAsync(ListDecisionPageTool.Name, new { cursor = (string?)null, pageSize = 200 }, Token);

        foreach (var result in new[] { show, page })
        {
            result.GetProperty("isError").GetBoolean().Should().BeTrue();
            result.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be(DecisionCommitReasons.InvalidParameter);
        }

        lane.LaneReads.Should().Be(0);
        lane.PageReads.Should().Be(0);
    }

    // ---- the caller (FR-10) --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task BothTools_ReadAsTheRequestsCaller_HandingTheCapabilityThePrincipalOfTheRequestsToken()
    {
        var oid = Guid.Parse("0220cccc-0000-4000-8000-000000000022");
        var lane = new DecideLaneDouble(DecideLaneSeed.Build());
        await using var host = await DecisionToolsTestHost.StartAsync(lane);
        var token = DecisionToolsTestHost.MintToken(oid);

        await host.CallAsync(ShowDecisionsTool.Name, null, token);
        await host.CallAsync(ListDecisionPageTool.Name, null, token);

        lane.Users.Should().HaveCount(3, "show reads the lane once, through page 1 (NFR-01), and the closed-today set once (FR-13); the paging tool reads one page");
        lane.Users.Should().AllSatisfy(user =>
        {
            user.Should().NotBeNull();
            user!.Identity!.IsAuthenticated.Should().BeTrue();
            var claim = user.FindFirst("oid") ?? user.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier");
            claim!.Value.Should().Be(oid.ToString(), "the capability reads as the request's own caller, not a service identity");
        });
    }

    [Fact]
    public async Task BothTools_WithNoContextOrAnUnauthenticatedPrincipal_AreUserContextRequired_AndCallNoCapabilityMember()
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build());
        var anonymous = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) };
        var signedIn = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Guid.NewGuid().ToString())], authenticationType: "test")),
        };

        foreach (HttpContext? http in new[] { null, anonymous })
        {
            var show = await ShowDecisionsTool.RunAsync(null, http, lane, DecisionToolsTestHost.EnvironmentUrl, CancellationToken.None);
            var page = await ListDecisionPageTool.RunAsync(null, http, lane, CancellationToken.None);

            foreach (var result in new[] { show.Result, page.Result })
            {
                result.IsError.Should().BeTrue();
                var body = result.StructuredContent!.Value;
                body.GetProperty("reasonCode").GetString().Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
                body.GetProperty("status").GetInt32().Should().Be(401);
            }
        }

        lane.LaneReads.Should().Be(0);
        lane.PageReads.Should().Be(0);
        lane.Users.Should().BeEmpty("no principal was ever handed to the capability, so nothing fell back to an app-only read");

        // The control: a signed-in context is not refused by the same guard.
        var ok = await ListDecisionPageTool.RunAsync(null, signedIn, lane, CancellationToken.None);
        ok.Result.IsError.Should().NotBe(true);
        lane.Users.Should().ContainSingle().Which.Should().BeSameAs(signedIn.User);
    }

    // ---- counts and the text (FR-03, FR-14) -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ShowDecisions_With200Items_CountsEveryCategoryOverTheWholeLane_AndContentAloneListsCountsTopItemsAndLinks()
    {
        var seed = DecideLaneSeed.Build();
        await using var host = await DecisionToolsTestHost.StartAsync(new DecideLaneDouble(seed));

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        AssertNotError(result);
        var structured = result.GetProperty("structuredContent");
        structured.GetProperty("total").GetInt32().Should().Be(200, "the Do-lane item is not counted");
        structured.GetProperty("category").GetString().Should().Be("all");
        structured.GetProperty("categories").EnumerateArray()
            .Select(c => (c.GetProperty("key").GetString(), c.GetProperty("count").GetInt32()))
            .Should().Equal(("all", 200), ("invoiceDecisions", 40), ("askOutsideCounsel", 40), ("approveOrRebudget", 40), ("chaseReply", 40), ("other", 40));
        structured.GetProperty("consoleBaseUrl").GetString().Should().Be(DecisionToolsTestHost.EnvironmentUrl);

        // FR-14: the text alone answers. Page 1 in Console order is P's 10 (privileged) then A-0 .. A-39; the top five visible are A-0
        // (billing), A-1, A-3, A-4 and A-6.
        var text = Text(result);
        text.Should().Contain("Spaarke Decide lane: 200 items need your decision.");
        text.Should().Contain("By category: Invoice decisions 40; Ask outside counsel 40; Approve or rebudget 40; Chase a reply 40; Other 40.");
        var top = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 2 && char.IsDigit(l[0]) && l[1] == '.').ToList();
        top.Should().HaveCount(DecisionsTextSummary.TopItems);
        top.Select(Headline).Should().Equal("Subject A-0", "Subject A-1", "Subject A-3", "Subject A-4", "Subject A-6");
        top.Should().AllSatisfy(l => l.Should().Contain("(Alpha matter)"));

        var a0 = seed.Groups[1].Items[0];
        top[0].Should().EndWith(
            ". Finding: decide it in Invoice Review: " + DecisionToolsTestHost.EnvironmentUrl
            + "/main.aspx?pagetype=webresource&webresourceName=sprk_invoicereviewpage&data="
            + Uri.EscapeDataString($"invoiceId={a0.InvoiceReview!.InvoiceId:D}&lineId={a0.InvoiceReview.LineId!.Value:D}"));
        top.Skip(1).Should().AllSatisfy(l => l.Should().EndWith(". Open in Spaarke: " + ConsoleLink));
        text.Should().Contain("Open the Spaarke Console to see and decide every item: " + ConsoleLink);
    }

    [Fact]
    public async Task ShowDecisions_ACategory_NarrowsTheTopItemsOnly_AndTheCountsStayWhole()
    {
        await using var host = await DecisionToolsTestHost.StartAsync(new DecideLaneDouble(DecideLaneSeed.Build()));

        var result = await host.CallAsync(ShowDecisionsTool.Name, new { category = "chaseReply" }, Token);

        var structured = result.GetProperty("structuredContent");
        structured.GetProperty("category").GetString().Should().Be("chaseReply");
        structured.GetProperty("total").GetInt32().Should().Be(200);
        var text = Text(result);
        text.Should().Contain("Showing Chase a reply (40).");
        // Chase-reply items of page 1 are A-3, A-8, A-13, ... (global index % 5 == 3, after P's 10).
        var top = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 2 && char.IsDigit(l[0]) && l[1] == '.').Select(Headline);
        top.Should().Equal("Subject A-3", "Subject A-8", "Subject A-13", "Subject A-18", "Subject A-23");
    }

    // ---- done today (FR-13, DEF-001 #2832) ------------------------------------------------------------------------------------------------
    // The Console's "done today" is the number of the Decide lane's items in the caller's closedToday set (WorklistWidget.doneToday). The set
    // itself (what "today" is, whose items) is SignalReadService's, pinned by SignalReadRouteTests; the tool only reads that set as the caller
    // and partitions it by category, which is what these pin.

    private const string ClosedMarker = "ZQX-CLOSED-9921";

    private static WorklistItemRow Closed(string lane, string? workType, bool billing) =>
        new(
            SignalId: Guid.NewGuid(),
            Lane: lane,
            Status: "Resolved",
            Title: $"{ClosedMarker} title",
            SubjectName: $"{ClosedMarker} subject",
            RuleShortName: $"{ClosedMarker} reason",
            WorkType: billing ? null : workType,
            PastDueWording: "late",
            RaisedOn: DateTimeOffset.Parse("2026-09-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            DueDate: null,
            EvidenceRefs: null,
            PolicyVersionId: null,
            ResolvedOn: DateTimeOffset.Parse("2026-11-26T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            InvoiceReview: billing ? new WorklistInvoiceReview(Guid.NewGuid(), null) : null);

    private static WorklistGroup ClosedGroup(params WorklistItemRow[] items) =>
        new(new WorklistCoreRecord("sprk_matter", Guid.NewGuid(), "Matter", $"{ClosedMarker} matter", $"{ClosedMarker}-NUM"), false, items);

    private static IReadOnlyDictionary<string, int> ClosedToday(JsonElement result) =>
        result.GetProperty("structuredContent").GetProperty("closedToday").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());

    [Fact]
    public async Task ShowDecisions_ClosedToday_IsTheCountPerCategoryOfTheClosedTodaySet_AndAllIsTheLanesTotal()
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build());
        lane.ClosedTodayGroups.Add(ClosedGroup(
            Closed("Decide", null, billing: true), Closed("Decide", null, billing: true), Closed("Decide", null, billing: true),
            Closed("Decide", "askOutsideCounsel", false), Closed("Decide", "askOutsideCounsel", false),
            Closed("Decide", "approveOrRebudget", false),
            Closed("Decide", null, false),
            Closed("Decide", "finishOrReschedule", false)));
        lane.ClosedTodayGroups.Add(ClosedGroup(Closed("Decide", "chaseReply", false)));
        // The Do lane is the Console's other lane: it is not "done today" of the Decide cards.
        lane.ClosedTodayGroups.Add(ClosedGroup(Closed("Do", "chaseReply", false), Closed("Do", null, false)));
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        AssertNotError(result);
        ClosedToday(result).Should().Equal(new Dictionary<string, int>
        {
            ["all"] = 9,
            ["invoiceDecisions"] = 3,
            ["reviewIntake"] = 0, // task 019: the closed-today counts carry every key, zero when none (the card itself shows only while it holds an item)
            ["askOutsideCounsel"] = 2,
            ["approveOrRebudget"] = 1,
            ["chaseReply"] = 1,
            ["other"] = 2, // no work type, and a work type the Decide cards do not have
        });
        lane.ClosedTodayReads.Should().Be(1, "one extra read of the caller's closed-today set per call");
        // The open counts are the lane's, unchanged by it.
        result.GetProperty("structuredContent").GetProperty("total").GetInt32().Should().Be(200);
        lane.LaneReads.Should().Be(0);
        lane.PageReads.Should().Be(1);
    }

    [Fact]
    public async Task ShowDecisions_ClosedToday_IsZeroForEveryCategory_WhenNothingWasClosedToday_AndItemsClosedEarlierAreNotCounted()
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build());
        // Closed yesterday: the closedEarlier set holds them. Only a read of that set would see them.
        lane.ClosedEarlierGroups.Add(ClosedGroup(Closed("Decide", "chaseReply", false), Closed("Decide", null, billing: true)));
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        ClosedToday(result).Should().Equal(DecideLaneCategories.Keys.ToDictionary(k => k, _ => 0), "a zero is an answer; the widget shows 0 done");
        lane.OtherSetReads.Should().Be(0, "the closedEarlier set is never read, so an item closed yesterday cannot be counted");
    }

    [Fact]
    public async Task ShowDecisions_ClosedToday_IsReadAsTheRequestsCaller_SoAnotherUsersClosedItemIsNotCounted()
    {
        var alice = Guid.Parse("0220aaaa-0000-4000-8000-0000000000a1");
        var bob = Guid.Parse("0220bbbb-0000-4000-8000-0000000000b2");
        var lane = new DecideLaneDouble(DecideLaneSeed.Build())
        {
            // The capability answers for the principal it is handed; each user has their own closed-today set.
            ClosedTodayFor = principal => OidOf(principal) == alice
                ? [ClosedGroup(Closed("Decide", "chaseReply", false), Closed("Decide", "chaseReply", false))]
                : [ClosedGroup(Closed("Decide", "askOutsideCounsel", false), Closed("Decide", null, true), Closed("Decide", null, false), Closed("Decide", "chaseReply", false), Closed("Decide", "approveOrRebudget", false))],
        };
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var forAlice = await host.CallAsync(ShowDecisionsTool.Name, null, DecisionToolsTestHost.MintToken(alice));
        var forBob = await host.CallAsync(ShowDecisionsTool.Name, null, DecisionToolsTestHost.MintToken(bob));

        ClosedToday(forAlice)["all"].Should().Be(2, "Alice's items only: Bob's five are not hers");
        ClosedToday(forAlice)["chaseReply"].Should().Be(2);
        ClosedToday(forBob)["all"].Should().Be(5, "Bob's items only");
        ClosedToday(forBob)["chaseReply"].Should().Be(1);
        lane.Users.Where(u => OidOf(u) == alice).Should().HaveCount(2, "Alice's page read and Alice's closed-today read, both as Alice");
        lane.Users.Where(u => OidOf(u) == bob).Should().HaveCount(2);
    }

    [Fact]
    public async Task ShowDecisions_ClosedToday_CarriesCountsOnly_NoClosedItemTextNorId_InTheResultTheModelSees()
    {
        var closed = new[] { Closed("Decide", "chaseReply", false), Closed("Decide", null, billing: true) };
        var lane = new DecideLaneDouble(DecideLaneSeed.Build());
        lane.ClosedTodayGroups.Add(ClosedGroup(closed));
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        var member = result.GetProperty("structuredContent").GetProperty("closedToday");
        member.EnumerateObject().Select(p => p.Name).Should().Equal(DecideLaneCategories.Keys, "one entry per category key, nothing else");
        member.EnumerateObject().Should().AllSatisfy(p => p.Value.ValueKind.Should().Be(JsonValueKind.Number));
        var raw = result.GetRawText();
        raw.Should().NotContain(ClosedMarker, "no title, subject, reason or matter of a closed item");
        foreach (var row in closed)
        {
            raw.Should().NotContain(row.SignalId.ToString(), "no closed item's id");
        }
    }

    [Theory]
    [InlineData("too_many_signals")]
    [InlineData("fault")]
    public async Task ShowDecisions_WhenTheClosedTodayReadFails_TheLaneIsStillAnswered_AndClosedTodayIsAbsent(string reason)
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build()) { ClosedTodayFailure = SignalReadResult.Unavailable(reason) };
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        AssertNotError(result);
        var structured = result.GetProperty("structuredContent");
        structured.GetProperty("total").GetInt32().Should().Be(200);
        lane.ClosedTodayReads.Should().Be(1, "the read was made and failed; it is not skipped");
        structured.TryGetProperty("closedToday", out _).Should().BeFalse("absent, not zero: the widget shows no line, as the Console does when its set did not load");
    }

    public static TheoryData<Exception> ClosedTodayFaults() => new()
    {
        new InvalidOperationException("ZQX-FAULT-4410 unexpected"),
        new HttpRequestException("ZQX-FAULT-4410 dataverse"),
        // A timeout surfaces as a cancellation the caller did not ask for: it is a fault, not the caller's cancel.
        new TaskCanceledException("ZQX-FAULT-4410 timeout"),
    };

    [Theory]
    [MemberData(nameof(ClosedTodayFaults))]
    public async Task ShowDecisions_WhenTheClosedTodayReadThrows_TheLaneIsStillAnswered_AndClosedTodayIsAbsent(Exception fault)
    {
        // mcp-r2 review: Task.WhenAll rethrows a faulted closed read, so without the catch the whole call failed for the closed figure.
        var lane = new DecideLaneDouble(DecideLaneSeed.Build()) { ClosedTodayThrows = fault };
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        AssertNotError(result);
        var structured = result.GetProperty("structuredContent");
        structured.GetProperty("total").GetInt32().Should().Be(200, "the lane is answered in full");
        lane.ClosedTodayReads.Should().Be(1);
        structured.TryGetProperty("closedToday", out _).Should().BeFalse("absent, as for a failed read");
        result.GetRawText().Should().NotContain("ZQX-FAULT-4410", "the exception's message never reaches the result");
    }

    [Fact]
    public async Task ShowDecisions_WhenTheCallerCancels_TheCancellationFromTheClosedTodayReadIsNotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var lane = new DecideLaneDouble(DecideLaneSeed.Build()) { ClosedTodayThrows = new OperationCanceledException(cts.Token) };
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Guid.NewGuid().ToString())], authenticationType: "test")),
        };

        var run = () => ShowDecisionsTool.RunAsync(null, http, lane, DecisionToolsTestHost.EnvironmentUrl, cts.Token);

        await run.Should().ThrowAsync<OperationCanceledException>("the caller's own cancellation ends the call; it is not a closed-read fault");
    }

    [Fact]
    public async Task ShowDecisions_ClosedToday_CountsPrivilegedItemsExactlyAsTheCategoryCardsDo()
    {
        // FR-04 parity (mcp-r2 review): the seed's lane holds privileged items (all of matter P and three of A). Given the same items as its
        // closed-today set, the closed-today counts must equal the cards' counts key for key: both include a privileged item as a bare count.
        var seed = DecideLaneSeed.Build();
        var lane = new DecideLaneDouble(seed);
        lane.ClosedTodayGroups.AddRange(seed.Groups);
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        AssertNotError(result);
        var cards = result.GetProperty("structuredContent").GetProperty("categories").EnumerateArray()
            .ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("count").GetInt32());
        seed.Privileged.Should().NotBeEmpty("the parity is only shown over a set that holds privileged items");
        cards["all"].Should().Be(200, "the cards count the privileged items");
        // A conditional card (Invoice decisions, Review intake requests, Other) is absent from the cards while empty; the closed-today counts carry every key, zero when none.
        ClosedToday(result).Should().Equal(DecideLaneCategories.Keys.ToDictionary(k => k, k => cards.GetValueOrDefault(k)));
    }

    private static Guid? OidOf(ClaimsPrincipal? user) =>
        Guid.TryParse((user?.FindFirst("oid") ?? user?.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier"))?.Value, out var oid) ? oid : null;

    // ---- size and paging (FR-05, NFR-02) ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task With200Items_EveryResultIsUnder64KiB_AndPagingReturnsEachItemOnceInConsoleOrder()
    {
        var seed = DecideLaneSeed.Build();
        await using var host = await DecisionToolsTestHost.StartAsync(new DecideLaneDouble(seed));

        var show = await host.CallAsync(ShowDecisionsTool.Name, null, Token);
        Bytes(show).Should().BeLessThan(MaxResultBytes);

        var first = await host.CallAsync(ListDecisionPageTool.Name, null, Token);
        Bytes(first).Should().BeLessThan(MaxResultBytes);
        var ids = Ids(first).ToList();
        ids.Should().HaveCount(50);

        // The widget continues from spaarke_show_decisions' cursor: page 1 of both tools ends at the same place.
        var cursor = show.GetProperty("structuredContent").GetProperty("nextCursor").GetString();
        cursor.Should().Be(first.GetProperty("structuredContent").GetProperty("nextCursor").GetString());
        var pages = 1;
        while (cursor is not null)
        {
            var page = await host.CallAsync(ListDecisionPageTool.Name, new { cursor }, Token);
            Bytes(page).Should().BeLessThan(MaxResultBytes);
            ids.AddRange(Ids(page));
            cursor = page.GetProperty("structuredContent").TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
            pages++;
        }

        pages.Should().Be(4);
        ids.Should().Equal(seed.ConsoleOrder, "every item exactly once, in Console order");
    }

    [Fact]
    public async Task ThePagingTool_AStaleCursor_ReturnsTheRemainingItems_WithNoDuplicate()
    {
        var seed = DecideLaneSeed.Build();
        var lane = new DecideLaneDouble(seed);
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var first = await host.CallAsync(ListDecisionPageTool.Name, null, Token);
        var seen = Ids(first).ToList();
        var cursor = first.GetProperty("structuredContent").GetProperty("nextCursor").GetString();

        // The lane moves on: two items of page 1 are decided, and two items not yet returned (in A after the cursor, and in C) go away.
        var gone = new HashSet<Guid> { seen[12], seen[30], seed.Groups[1].Items[45].SignalId, seed.Groups[3].Items[10].SignalId };
        for (var g = 0; g < lane.Groups.Count; g++)
        {
            lane.Groups[g] = lane.Groups[g] with { Items = lane.Groups[g].Items.Where(i => !gone.Contains(i.SignalId)).ToList() };
        }

        var rest = new List<Guid>();
        while (cursor is not null)
        {
            var page = await host.CallAsync(ListDecisionPageTool.Name, new { cursor }, Token);
            AssertNotError(page);
            rest.AddRange(Ids(page));
            cursor = page.GetProperty("structuredContent").TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
        }

        rest.Should().OnlyHaveUniqueItems().And.NotContain(seen, "nothing returned before comes again");
        rest.Should().Equal(seed.ConsoleOrder.Skip(50).Where(id => !gone.Contains(id)), "what remains, once, in Console order");
    }

    [Theory]
    [InlineData("\"not-a-cursor\"")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("42")]
    public async Task ThePagingTool_AMalformedCursor_IsAnIsErrorResult_CursorInvalid(string cursorJson)
    {
        await using var host = await DecisionToolsTestHost.StartAsync(new DecideLaneDouble(DecideLaneSeed.Build()));

        var result = await host.CallAsync(ListDecisionPageTool.Name, new { cursor = JsonDocument.Parse(cursorJson).RootElement }, Token);

        result.GetProperty("isError").GetBoolean().Should().BeTrue();
        result.GetProperty("structuredContent").GetProperty("reasonCode").GetString().Should().Be(SignalReadEndpoints.CursorInvalidReasonCode);
    }

    // ---- failures: an isError result through DecisionResultMapper, never a partial list ---------------------------------------------------

    [Theory]
    [InlineData("too_many_signals")]
    [InlineData("core_pair_read_failed")]
    public async Task ShowDecisions_WhenTheLanesReadIsUnavailable_IsAnIsErrorResult_WithTheWorklistsReasonCode_AndNoList(string reason)
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build()) { LaneFailure = SignalReadResult.Unavailable(reason) };
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        var result = await host.CallAsync(ShowDecisionsTool.Name, null, Token);

        AssertWorklistUnavailable(result, reason);
        lane.LaneReads.Should().Be(0, "show reads the lane once, through the page (NFR-01)");
        lane.PageReads.Should().Be(1, "the one read of the lane is the page's");
    }

    [Fact]
    public async Task ShowDecisions_WhenAnOkPageCarriesNoLane_IsTheWorklistUnavailableError_NeverCountsOfZero()
    {
        var seed = DecideLaneSeed.Build();
        var (items, cores, next) = DecideLanePaging.Page(seed.Groups, seed.Extras, null);
        var lane = new DecideLaneDouble(seed) { PageFailure = DecidePageResult.Ok(items, cores, next) }; // no lane
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        AssertWorklistUnavailable(await host.CallAsync(ShowDecisionsTool.Name, null, Token), "fault");
        lane.LaneReads.Should().Be(0, "the tool never falls back to a second read of the lane");
    }

    [Theory]
    [InlineData("too_many_signals")]
    [InlineData("core_pair_read_failed")]
    public async Task BothTools_WhenThePageReadFails_AreAnIsErrorResult_NeverAPartialList(string reason)
    {
        var lane = new DecideLaneDouble(DecideLaneSeed.Build()) { PageFailure = DecidePageResult.ReadFailed(SignalReadResult.Unavailable(reason)) };
        await using var host = await DecisionToolsTestHost.StartAsync(lane);

        AssertWorklistUnavailable(await host.CallAsync(ShowDecisionsTool.Name, null, Token), reason);
        AssertWorklistUnavailable(await host.CallAsync(ListDecisionPageTool.Name, null, Token), reason);
    }

    // ---- telemetry (NFR-05) -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EachCall_LogsOneLine_WithToolLatencyRowsOutcomeAndCorrelation_AndNoArgumentOrRecordText()
    {
        var seed = DecideLaneSeed.Build();
        await using var host = await DecisionToolsTestHost.StartAsync(new DecideLaneDouble(seed));

        await host.CallAsync(ShowDecisionsTool.Name, new { category = "chaseReply" }, Token);
        var first = await host.CallAsync(ListDecisionPageTool.Name, null, Token);
        var cursor = first.GetProperty("structuredContent").GetProperty("nextCursor").GetString()!;
        await host.CallAsync(ListDecisionPageTool.Name, new { cursor }, Token);
        await host.CallAsync(ShowDecisionsTool.Name, new { category = "notACategory" }, Token);

        var lines = host.Logs.Entries.Where(e => e.Category.EndsWith("." + nameof(ShowDecisionsTool), StringComparison.Ordinal)
                                                 || e.Category.EndsWith("." + nameof(ListDecisionPageTool), StringComparison.Ordinal)).ToList();
        lines.Select(e => ((string)e.State["ToolName"]!, (string)e.State["Outcome"]!, (int)e.State["RowCount"]!)).Should().Equal(
            (ShowDecisionsTool.Name, "ok", 50),
            (ListDecisionPageTool.Name, "ok", 50),
            (ListDecisionPageTool.Name, "ok", 50),
            (ShowDecisionsTool.Name, DecisionCommitReasons.InvalidParameter, 0));
        lines.Should().AllSatisfy(e =>
        {
            ((long)e.State["ElapsedMs"]!).Should().BeGreaterThanOrEqualTo(0);
            ((string?)e.State["CorrelationId"]).Should().NotBeNullOrWhiteSpace();
        });

        // Nothing the caller sent or the lane holds in anything the tools log: no argument value, no cursor, no record text, no token.
        var logged = string.Join("\n", lines.Select(e => e.Message + " " + string.Join(" ", e.State.Values)));
        logged.Should().NotContain("chaseReply").And.NotContain("notACategory").And.NotContain(cursor).And.NotContain(Token);
        logged.Should().NotContain(DecideLaneSeed.Marker).And.NotContain("Subject ").And.NotContain("Alpha matter").And.NotContain("Title ");
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------------

    private static void AssertWorklistUnavailable(JsonElement result, string internalReason)
    {
        result.GetProperty("isError").GetBoolean().Should().BeTrue("a read failure is a tool result, not a transport error");
        var error = result.GetProperty("structuredContent");
        error.EnumerateObject().Select(p => p.Name).Should().Equal(["reasonCode", "message", "status", "correlationId"], "the error only: no items, no counts");
        error.GetProperty("status").GetInt32().Should().Be(503, "the status the worklist route answers");
        error.GetProperty("correlationId").GetString().Should().NotBeNullOrWhiteSpace();
        error.GetProperty("reasonCode").GetString().Should().Be(SignalReadEndpoints.WorklistUnavailableReasonCode);
        result.GetRawText().Should().NotContain(internalReason, "the worklist route's 503 hides the internal reason; so does the tool");
        result.GetRawText().Should().NotContain("Subject ").And.NotContain("Alpha matter");
    }

    private static void AssertNotError(JsonElement result) =>
        (!result.TryGetProperty("isError", out var isError) || isError.ValueKind == JsonValueKind.False)
            .Should().BeTrue($"the call succeeds: {result.GetRawText()}");

    private static string Text(JsonElement result) =>
        string.Join("\n", result.GetProperty("content").EnumerateArray().Select(c => c.GetProperty("text").GetString()));

    private static string Headline(string topLine) => topLine[(topLine.IndexOf(". ", StringComparison.Ordinal) + 2)..].Split(':')[0];

    private static int Bytes(JsonElement result) => Encoding.UTF8.GetByteCount(result.GetRawText());

    private static IEnumerable<Guid> Ids(JsonElement pageResult) =>
        pageResult.GetProperty("structuredContent").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("signalId").GetGuid());
}
