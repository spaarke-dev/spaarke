using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Json.Schema;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.Workflows;
using Sprk.Bff.Api.Services.Finance;
using Xunit;
using static Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow;

namespace Sprk.Bff.Api.Tests.Domain.Ai.Workflows;

/// <summary>
/// spaarkeai-mcp-bff-api-r2 task 032b: <see cref="MatterSummaryWorkflow"/>, the coded capability behind <c>SUM-MATTER@v1</c>.
/// The boundaries are doubled only where the workflow leaves the BFF: the caller's Dataverse client
/// (<see cref="IDataverseUserClient"/>, a sanctioned module boundary), the catalog read, the prompted executor
/// (<see cref="IActionRunner"/>, the LLM boundary) and the finance service. Proves: the subject is only the server-set host
/// matter; a missing or non-matter host is refused with no Dataverse call; every record read goes through the caller client and
/// never selects a secured column; unreadable and missing matters fail alike; the prompt input is bounded; hidden documents are
/// left out; and the output is normalized to, and validates against, <c>sum-chat-v1</c>.
/// </summary>
public sealed class MatterSummaryWorkflowTests
{
    private static readonly Guid MatterId = Guid.Parse("6d2b1f0e-4a77-4c1e-9b5a-1a2b3c4d5e6f");
    private static readonly Guid OtherMatterId = Guid.Parse("0f0f0f0f-1111-2222-3333-444444444444");
    private static readonly Guid AttorneyId = Guid.Parse("a1a1a1a1-0000-0000-0000-000000000001");
    private static readonly Guid FirmId = Guid.Parse("f1f1f1f1-0000-0000-0000-000000000001");
    private static readonly Guid TypeId = Guid.Parse("71717171-0000-0000-0000-000000000001");
    private static readonly Guid VisibleDocId = Guid.Parse("d0c00000-0000-0000-0000-000000000001");
    private static readonly Guid HiddenDocId = Guid.Parse("d0c00000-0000-0000-0000-000000000002");

    private const string ValidOutput =
        """{"tldr":["Matter is active and on budget"],"summary":"The matter is active.","keywords":"matter, active","entities":{"organizations":["Acme"],"persons":["Jane Smith"]}}""";

    // ── Refusals (no Dataverse call) ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_NoHostRecord_IsRefusedBeforeAnyDataverseCall()
    {
        var world = new World();

        var act = () => world.Workflow.ExecuteAsync(new CodedWorkflowContext { ArgumentsJson = "{}" }, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().StartWith(HostRequiredCode);
        world.UserClient.Invocations.Should().BeEmpty("a refused invocation reads nothing");
        world.Runner.Invocations.Should().BeEmpty();
        world.Finance.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("project")]
    [InlineData("sprk_project")]
    [InlineData("account")]
    [InlineData("sprk_analysisoutput")]
    public async Task ExecuteAsync_HostIsNotAMatter_IsRefusedBeforeAnyDataverseCall(string entityType)
    {
        var world = new World();

        var act = () => world.Workflow.ExecuteAsync(
            new CodedWorkflowContext { HostRecord = new CodedWorkflowHostRecord(entityType, MatterId) }, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().StartWith(HostNotMatterCode);
        world.UserClient.Invocations.Should().BeEmpty();
        world.Runner.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("matter")]
    [InlineData("sprk_matter")]
    [InlineData("SPRK_MATTER")]
    public async Task ExecuteAsync_HostIsAMatterInEitherForm_Runs(string entityType)
    {
        var world = new World();

        var result = await world.Workflow.ExecuteAsync(
            new CodedWorkflowContext { HostRecord = new CodedWorkflowHostRecord(entityType, MatterId) }, CancellationToken.None);

        result.Should().BeOfType<JsonElement>();
        world.Runner.Invocations.Should().ContainSingle();
    }

    // ── Reads: only the host matter, only through the caller client, no secured column ───────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_ReadsOnlyTheHostMatterThroughTheCallerClient_IgnoringArguments()
    {
        var world = new World();

        await world.Workflow.ExecuteAsync(
            new CodedWorkflowContext
            {
                // A caller- or model-supplied id must not move the subject: the Action's input schema is {}.
                ArgumentsJson = $$"""{"matterId":"{{OtherMatterId}}","recordId":"{{OtherMatterId}}"}""",
                HostRecord = new CodedWorkflowHostRecord("matter", MatterId),
            },
            CancellationToken.None);

        world.Paths.Should().Contain(p => p.StartsWith($"sprk_matters({MatterId:D})?$select=", StringComparison.Ordinal));
        world.Paths.Should().Contain(p => p.StartsWith("sprk_events?", StringComparison.Ordinal)
            && p.Contains($"_sprk_regardingmatter_value eq {MatterId:D}", StringComparison.Ordinal));
        world.Paths.Should().Contain(p => p.StartsWith("sprk_documents?", StringComparison.Ordinal)
            && p.Contains($"_sprk_matter_value eq {MatterId:D}", StringComparison.Ordinal));
        world.Paths.Should().NotContain(p => p.Contains(OtherMatterId.ToString("D"), StringComparison.OrdinalIgnoreCase));

        // The finance service reads app-only behind THE matter finance rule; a caller the rule does not allow (here: no
        // authenticated user) never reaches it.
        world.Finance.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_NeverSelectsAFieldSecuredColumn()
    {
        var world = new World();

        await world.RunAsync();

        SecuredColumns.Should().NotBeEmpty();
        foreach (var path in world.Paths)
        {
            foreach (var secured in SecuredColumns)
            {
                path.Should().NotContain(secured, $"'{path}' must not select the field-secured column {secured}");
            }
        }

        MatterColumns.Should().NotIntersectWith(SecuredColumns);
        EventColumns.Should().NotIntersectWith(SecuredColumns);
        DocumentColumns.Should().NotIntersectWith(SecuredColumns);
    }

    [Theory]
    [InlineData(404, DataverseUserClientErrorCodes.NotFound)]
    [InlineData(403, DataverseUserClientErrorCodes.AccessDenied)]
    public async Task ExecuteAsync_UnreadableAndMissingMatter_FailAlike_AndNarrateNothing(int status, string errorCode)
    {
        var world = new World();
        world.MatterResponse = DataverseUserResponse.Fail(status, errorCode, "x");

        var act = () => world.RunAsync();

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Be($"{MatterNotFoundCode}: the matter was not found.");
        world.Runner.Invocations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("sprk_matters(")]
    [InlineData("sprk_mattertype_refs(")]
    [InlineData("contacts?")]
    [InlineData("sprk_organizations?")]
    [InlineData("sprk_events?")]
    [InlineData("sprk_documents?")]
    public async Task ExecuteAsync_TokenExchangeFailsOnAnyCallerRead_FailsClosed_AndNarratesNothing(string read)
    {
        // Task 032 review (ADR-052 condition 5): the caller client reports an expired grant as OboExchangeFailed, never as an exception.
        var world = new World { TokenExchangeFailsFor = read };

        var act = () => world.RunAsync();

        var thrown = (await act.Should().ThrowAsync<DataverseCallerTokenException>()).Which;
        thrown.NeedsTheCaller.Should().BeTrue();
        thrown.Message.Should().StartWith($"{CallerTokenFailedCode}:");
        world.Runner.Invocations.Should().BeEmpty("a section that could not be read as the caller is not narrated around");
    }

    [Fact]
    public async Task ExecuteAsync_TokenExchangeFailsForTheServer_StillFailsClosed_ButNeedsNoSignIn()
    {
        var world = new World
        {
            TokenExchangeFailsFor = "sprk_events?",
            TokenExchangeFailure = DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.OboExchangeFailed, "temporarily_unavailable"),
        };

        var act = () => world.RunAsync();

        (await act.Should().ThrowAsync<DataverseCallerTokenException>()).Which.NeedsTheCaller.Should().BeFalse();
        world.Runner.Invocations.Should().BeEmpty();
    }

    // ── Input bound ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_OversizedRecords_GiveABoundedPromptInput()
    {
        var world = new World
        {
            EventRows = Enumerable.Range(0, 35).Select(i => Event($"Event {i} " + new string('e', 5_000), new string('d', 10_000))).ToList(),
            DocumentRows = Enumerable.Range(0, 35)
                .Select(i => Document(Guid.NewGuid(), new string('n', 3_000), new string('t', 5_000), new string('s', 20_000)))
                .ToList(),
        };
        world.MatterResponse = DataverseUserResponse.Ok(200, Json(MatterRow(description: new string('x', 50_000),
            performanceSummary: new string('h', 50_000))));

        await world.RunAsync();

        var input = world.CapturedInput!.Value;
        input.GetRawText().Length.Should().BeLessThanOrEqualTo(MaxPromptInputChars);
        input.GetProperty("events").GetProperty("items").GetArrayLength().Should().Be(MaxEvents);
        input.GetProperty("documents").GetProperty("items").GetArrayLength().Should().Be(MaxDocuments);
        input.GetProperty("matter").GetProperty("description").GetString()!.Length.Should().Be(MaxDescriptionChars);
        input.GetProperty("health").GetProperty("text").GetString()!.Length.Should().Be(MaxHealthChars);
        var firstEvent = input.GetProperty("events").GetProperty("items")[0];
        firstEvent.GetProperty("name").GetString()!.Length.Should().Be(MaxNameChars);
        firstEvent.GetProperty("description").GetString()!.Length.Should().Be(MaxEventDescriptionChars);
        var firstDoc = input.GetProperty("documents").GetProperty("items")[0];
        firstDoc.GetProperty("summary").GetString()!.Length.Should().Be(MaxDocumentSummaryChars);
        firstDoc.GetProperty("tldr").GetString()!.Length.Should().Be(MaxDocumentTldrChars);

        // The queries themselves ask for no more rows than the caps.
        world.Paths.Should().Contain(p => p.StartsWith("sprk_events?", StringComparison.Ordinal) && p.EndsWith($"$top={MaxEvents}", StringComparison.Ordinal));
        world.Paths.Should().Contain(p => p.StartsWith("sprk_documents?", StringComparison.Ordinal) && p.EndsWith($"$top={MaxDocuments}", StringComparison.Ordinal));
    }

    [Fact]
    public void WorstCaseInput_StaysUnderTheInputBound()
    {
        string Full(int n) => new('w', n);
        var input = new MatterSummaryInput(
            new MatterFacts
            {
                Name = Full(MaxNameChars),
                Number = Full(MaxCodeChars),
                Type = Full(MaxNameChars),
                PracticeArea = Full(MaxNameChars),
                Description = Full(MaxDescriptionChars),
                Status = "Inactive",
                OpenedOn = "2026-01-01",
                ClosedOn = "2026-01-01",
                NextReviewOn = "2026-01-01",
                CreatedOn = "2026-01-01",
                Attorneys = Enumerable.Repeat(Full(MaxNameChars), MaxPeoplePerRole).ToList(),
                Paralegals = Enumerable.Repeat(Full(MaxNameChars), MaxPeoplePerRole).ToList(),
                LawFirms = Enumerable.Repeat(Full(MaxNameChars), MaxPeoplePerRole).ToList(),
                InternalAssignee = Full(MaxNameChars),
            },
            new HealthSection(true, Full(MaxHealthChars)),
            new FinanceSection(true, decimal.MaxValue, decimal.MaxValue, decimal.MinValue, decimal.MaxValue,
                Enumerable.Repeat(new SignalFact(Full(MaxCodeChars), Full(MaxCodeChars)), MaxSignals).ToList()),
            new EventsSection(true, Enumerable.Repeat(new EventFact
            {
                Name = Full(MaxNameChars),
                Type = Full(MaxCodeChars),
                Status = "closed",
                DueOn = "2026-01-01",
                CompletedOn = "2026-01-01",
                CreatedOn = "2026-01-01",
                Description = Full(MaxEventDescriptionChars),
            }, MaxEvents).ToList()),
            new DocumentsSection(true, Enumerable.Repeat(new DocumentFact
            {
                Name = Full(MaxNameChars),
                Tldr = Full(MaxDocumentTldrChars),
                Summary = Full(MaxDocumentSummaryChars),
                CreatedOn = "2026-01-01",
            }, MaxDocuments).ToList()));

        // The bound holds for the section the model is actually shown (PromptInputSection renders the operand indented).
        var operand = ToOperand(input);
        operand.GetRawText().Length.Should().BeLessThanOrEqualTo(MaxPromptInputChars);
        PromptInputSection.Render(operand).Length.Should().BeLessThanOrEqualTo(MaxPromptInputChars);
    }

    // ── Document narrowing ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_DocumentsTheNarrowingHides_AreLeftOut()
    {
        var world = new World
        {
            DocumentRows = [Document(VisibleDocId, "Engagement letter.pdf", "tldr", "summary"), Document(HiddenDocId, "Restricted memo.docx", "t", "s")],
        };
        world.HiddenDocuments.Add(HiddenDocId);

        await world.RunAsync();

        var names = world.CapturedInput!.Value.GetProperty("documents").GetProperty("items").EnumerateArray()
            .Select(d => d.GetProperty("name").GetString()).ToList();
        names.Should().Equal("Engagement letter.pdf");
    }

    [Fact]
    public async Task ExecuteAsync_NoRequestContext_WithholdsTheDocumentsSection()
    {
        var world = new World
        {
            DocumentRows = [Document(VisibleDocId, "Engagement letter.pdf", "tldr", "summary")],
            HasRequestContext = false,
        };

        await world.RunAsync();

        var documents = world.CapturedInput!.Value.GetProperty("documents");
        documents.GetProperty("available").GetBoolean().Should().BeFalse();
        documents.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    // ebilling-r1 task 201 (D5; ontology-r1 condition 6): a run with no signed-in user (a background run) reads no alerts and passes none.
    // THE matter finance rule already refuses such a run, so the workflow's own no-user guard on the alert read is a second line; the
    // reader's NoUser answer is proved on the real reader (SignalReadRouteTests.Task201_NoUser_IsNoUser_AndNothingIsRead).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_NoSignedInUser_ReadsNoAlerts_AndPassesNone(bool hasRequestContext)
    {
        var world = new World { HasRequestContext = hasRequestContext };

        await world.RunAsync();

        world.Alerts.Invocations.Should().BeEmpty("no user, no alert read: never an app-only fallback");
        world.CapturedInput!.Value.GetProperty("finance").TryGetProperty("activeSignals", out _).Should().BeFalse();
    }

    // ── Output: passed through, normalized to sum-chat-v1 ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExecuteAsync_ReturnsTheNarratorOutputNormalizedToSumChatV1()
    {
        var world = new World
        {
            RunnerOutput = """{"tldr":["One","Two","Three","Four"],"summary":"S","keywords":"k","entities":{"organizations":[],"persons":["P"]},"extra":"dropped"}""",
        };

        var result = (JsonElement)(await world.RunAsync())!;

        result.GetProperty("tldr").EnumerateArray().Select(e => e.GetString()).Should().Equal("One", "Two", "Three");
        result.GetProperty("summary").GetString().Should().Be("S");
        result.TryGetProperty("extra", out _).Should().BeFalse();
        SumChatV1Errors(result).Should().BeEmpty();
        world.CapturedAction!.Id.Should().Be(World.NarrateActionId, "the workflow narrates through the catalog Action it loaded by code");
    }

    [Fact]
    public void NormalizeOutput_OverLongText_IsClippedAndValidatesAgainstSumChatV1()
    {
        var raw = JsonSerializer.SerializeToElement(new
        {
            tldr = new[] { new string('a', 500), "two", "three", "four", "five" },
            summary = new string('s', 9_000),
            keywords = "a, b",
            entities = new { organizations = new[] { "Acme" }, persons = Array.Empty<string>() },
        });

        var normalized = NormalizeOutput(raw);

        normalized.GetProperty("tldr").GetArrayLength().Should().Be(MaxTldrItems);
        normalized.GetProperty("tldr")[0].GetString()!.Length.Should().Be(MaxTldrChars);
        normalized.GetProperty("summary").GetString()!.Length.Should().Be(MaxSummaryChars);
        SumChatV1Errors(normalized).Should().BeEmpty();
        SumChatV1Errors(raw).Should().NotBeEmpty("the raw output broke the schema's limits, so the normalization is what makes it valid");
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""{"summary":"s","keywords":"k","entities":{"organizations":[],"persons":[]}}""")]
    [InlineData("""{"tldr":[],"summary":"s","keywords":"k","entities":{"organizations":[],"persons":[]}}""")]
    [InlineData("""{"tldr":["  "],"summary":"s","keywords":"k","entities":{"organizations":[],"persons":[]}}""")]
    [InlineData("""{"tldr":[1],"summary":"s","keywords":"k","entities":{"organizations":[],"persons":[]}}""")]
    [InlineData("""{"tldr":["t"],"keywords":"k","entities":{"organizations":[],"persons":[]}}""")]
    [InlineData("""{"tldr":["t"],"summary":"s","entities":{"organizations":[],"persons":[]}}""")]
    [InlineData("""{"tldr":["t"],"summary":"s","keywords":"k"}""")]
    [InlineData("""{"tldr":["t"],"summary":"s","keywords":"k","entities":{"organizations":[]}}""")]
    [InlineData("""{"tldr":["t"],"summary":"s","keywords":"k","entities":{"organizations":[2],"persons":[]}}""")]
    public void NormalizeOutput_StructurallyInvalid_Throws(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        var element = doc.RootElement.Clone();

        var act = () => NormalizeOutput(element);

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().StartWith(OutputInvalidCode);
    }

    [Fact]
    public async Task ExecuteAsync_NarrateActionNotInTheCatalog_FailsWithoutNarrating()
    {
        var world = new World { NarrateActionExists = false };

        var act = () => world.RunAsync();

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().StartWith(NarrateActionMissingCode);
        world.Runner.Invocations.Should().BeEmpty();
    }

    // ── Pure builders ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{"schemaVersion":"1.0","body":"Composite grade C+; budget pressure.","dimensions":["composite-grade"]}""", "Composite grade C+; budget pressure.")]
    [InlineData("""{"schemaVersion":"1.0","generatedAt":"2026-11-30T00:00:00Z","payload":{"summary":"Envelope summary."}}""", "Envelope summary.")]
    [InlineData("""{"summary":"Bare summary."}""", "Bare summary.")]
    [InlineData("Plain legacy text.", "Plain legacy text.")]
    [InlineData("{not json", "{not json")]
    public void BuildHealth_ReadsTheTextOfEachKnownShape(string column, string expected)
    {
        var health = BuildHealth(column);

        health.Available.Should().BeTrue();
        health.Text.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("""{"schemaVersion":"1.0","dimensions":[]}""")]
    public void BuildHealth_EmptyOrTextless_IsUnavailable(string? column) =>
        BuildHealth(column).Available.Should().BeFalse();

    [Fact]
    public void BuildFinance_CarriesTotalsAndSignalKinds_NotSignalMessagesOrInvoices()
    {
        // ebilling-r1 task 201: the alerts come from the caller's read, never from the cached summary's own list.
        var finance = BuildFinance(
            new FinanceSummaryDto
            {
                CurrentSpend = 1200m,
                Budget = 5000m,
                BudgetVariance = 3800m,
                VelocityPct = 12.5m,
                ActiveSignals = [new SpendSignalDto { SignalType = "CachedList", Severity = "Warning", Message = "SECRET-CACHED" }],
                RecentInvoices = [new RecentInvoiceDto()],
            },
            new MatterFinanceAlerts(MatterFinanceAlertOutcome.Ok, Enumerable.Range(0, 15)
                .Select(i => new SpendSignalDto { SignalType = "Budget", Severity = "Warning", Message = "SECRET-MESSAGE" }).ToList()));

        var json = ToOperand(new MatterSummaryInput(new MatterFacts(), HealthSection.Unavailable, finance,
            EventsSection.Unavailable, DocumentsSection.Unavailable)).GetRawText();

        finance.Available.Should().BeTrue();
        finance.ActiveSignals.Should().HaveCount(MaxSignals).And.OnlyContain(s => s.Type == "Budget");
        json.Should().NotContain("SECRET-MESSAGE").And.NotContain("SECRET-CACHED").And.NotContain("CachedList").And.NotContain("recentInvoices");
        BuildFinance(null).Available.Should().BeFalse();
    }

    // ebilling-r1 task 198 (owner decision 2026-12-07, EB-D-275): a matter with a budget and no counted invoice now has a summary with spend
    // 0. The narrator gets it as an available section with the zero spend and the budget, and no velocity (null is omitted), so it is
    // narrated as "nothing spent against the budget", not as missing finance.
    [Fact]
    public void BuildFinance_ZeroSpendBudgetOnlySummary_IsAvailableWithZeroSpendAndNoVelocity()
    {
        var finance = BuildFinance(new FinanceSummaryDto { CurrentSpend = 0m, Budget = 5000m, BudgetVariance = 5000m, VelocityPct = null });

        var json = ToOperand(new MatterSummaryInput(new MatterFacts(), HealthSection.Unavailable, finance,
            EventsSection.Unavailable, DocumentsSection.Unavailable)).GetProperty("finance");

        finance.Available.Should().BeTrue();
        json.GetProperty("available").GetBoolean().Should().BeTrue();
        json.GetProperty("currentSpend").GetDecimal().Should().Be(0m, "a zero spend is a figure, not an absent one");
        json.GetProperty("budget").GetDecimal().Should().Be(5000m);
        json.GetProperty("budgetVariance").GetDecimal().Should().Be(5000m);
        json.TryGetProperty("velocityPct", out _).Should().BeFalse("no velocity without prior-month spend; the null is omitted");
        json.TryGetProperty("activeSignals", out _).Should().BeFalse("no alerts were read for it; none is passed");
    }

    // ebilling-r1 task 198 round 4: the summary's velocity is month to date, and the narrator's prompt does not explain it, so the facts carry
    // velocityBasis beside velocityPct, exactly when velocityPct is present. Before, the operand had a bare velocityPct.
    [Theory]
    [InlineData("-100", true)]
    [InlineData("12.5", true)]
    [InlineData(null, false)]
    public void BuildFinance_VelocityBasis_TravelsExactlyWithVelocity(string? velocity, bool present)
    {
        var finance = BuildFinance(new FinanceSummaryDto
        {
            CurrentSpend = 100m,
            Budget = 1000m,
            BudgetVariance = 900m,
            VelocityPct = velocity is null ? null : decimal.Parse(velocity, System.Globalization.CultureInfo.InvariantCulture),
        });

        var json = ToOperand(new MatterSummaryInput(new MatterFacts(), HealthSection.Unavailable, finance,
            EventsSection.Unavailable, DocumentsSection.Unavailable)).GetProperty("finance");

        json.TryGetProperty("velocityPct", out _).Should().Be(present);
        json.TryGetProperty("velocityBasis", out var basis).Should().Be(present, "the basis travels with the figure and only with it");
        if (present)
        {
            basis.GetString().Should().Be("this month so far compared with all of last month; low early in a month");
        }
    }

    // EB-D-277 (owner, 2026-12-07) and ebilling-r1 task 201: alerts that were not read (no user) or could not be read are passed as nothing,
    // so the narrator cannot report an over-budget matter as having "no alerts". Only a successful read with none passes [].
    [Fact]
    public void BuildFinance_OverBudgetWithNoSignals_PassesNoAlertListToTheNarrator()
    {
        var summary = new FinanceSummaryDto { CurrentSpend = 1500m, Budget = 1000m, BudgetVariance = -500m, ActiveSignals = [] };

        foreach (var alerts in new MatterFinanceAlerts?[] { null, MatterFinanceAlerts.NotAvailable, MatterFinanceAlerts.NoUser })
        {
            var finance = BuildFinance(summary, alerts);
            var json = ToOperand(new MatterSummaryInput(new MatterFacts(), HealthSection.Unavailable, finance,
                EventsSection.Unavailable, DocumentsSection.Unavailable)).GetProperty("finance");

            finance.ActiveSignals.Should().BeNull();
            json.GetProperty("budgetVariance").GetDecimal().Should().Be(-500m);
            json.TryGetProperty("activeSignals", out _).Should().BeFalse("an empty list would read as \"no alerts\"; alerts are not known here");
        }

        var none = ToOperand(new MatterSummaryInput(new MatterFacts(), HealthSection.Unavailable,
            BuildFinance(summary, new MatterFinanceAlerts(MatterFinanceAlertOutcome.Ok, [])), EventsSection.Unavailable, DocumentsSection.Unavailable));
        none.GetProperty("finance").GetProperty("activeSignals").GetRawText().Should().Be("[]", "a successful read with none is known to be none");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static List<string> SumChatV1Errors(JsonElement output)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(
            FindRepoRoot(), "infra", "dataverse", "outputschemas", "sum-chat-v1.schema.json")))!.AsObject();
        node.Remove("$id"); // never collide in the global schema registry
        var schema = JsonSchema.FromText(node.ToJsonString());
        var result = schema.Evaluate(output, new EvaluationOptions { OutputFormat = OutputFormat.List });
        return result.IsValid
            ? []
            : result.Details.Where(d => !d.IsValid && d.Errors is not null).Select(d => d.InstanceLocation.ToString()).ToList();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "infra", "dataverse", "outputschemas")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (infra/dataverse/outputschemas) not found.");
    }

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    private static Dictionary<string, object?> MatterRow(string? description = "A commercial dispute.", string? performanceSummary = null) => new()
    {
        ["sprk_mattername"] = "Acme v. Globex",
        ["sprk_matternumber"] = "M-0042",
        ["sprk_matterdescription"] = description,
        ["statecode"] = 0,
        ["sprk_openeddate"] = "2026-03-01",
        ["createdon"] = "2026-03-01T10:00:00Z",
        ["sprk_performancesummary"] = performanceSummary,
        ["_sprk_mattertype_value"] = TypeId.ToString(),
        ["_sprk_assignedattorney1_value"] = AttorneyId.ToString(),
        ["_sprk_assignedlawfirm1_value"] = FirmId.ToString(),
    };

    private static Dictionary<string, object?> Event(string name, string description) => new()
    {
        ["sprk_eventname"] = name,
        ["sprk_eventtypecode"] = "DEADLINE",
        ["sprk_description"] = description,
        ["sprk_duedate"] = "2026-12-01",
        ["statecode"] = 0,
        ["createdon"] = "2026-11-01T09:00:00Z",
    };

    private static Dictionary<string, object?> Document(Guid id, string name, string tldr, string summary) => new()
    {
        ["sprk_documentid"] = id.ToString(),
        ["sprk_documentname"] = name,
        ["sprk_filetldr"] = tldr,
        ["sprk_filesummary"] = summary,
        ["createdon"] = "2026-11-02T09:00:00Z",
    };

    /// <summary>The workflow over its boundary doubles. The caller client answers by path; every path asked is recorded.</summary>
    private sealed class World
    {
        public static readonly Guid NarrateActionId = Guid.Parse("5a5a5a5a-0000-0000-0000-000000000001");

        public Mock<IDataverseUserClient> UserClient { get; } = new(MockBehavior.Strict);
        public Mock<IActionRunner> Runner { get; } = new(MockBehavior.Strict);
        public Mock<IFinanceSummaryService> Finance { get; } = new(MockBehavior.Strict);

        /// <summary>ebilling-r1 task 201: strict, so a read of the alerts this world does not expect fails the case.</summary>
        public Mock<IMatterFinanceAlertReader> Alerts { get; } = new(MockBehavior.Strict);
        public Mock<AnalysisActionService> Actions { get; }
        public List<string> Paths { get; } = [];
        public HashSet<Guid> HiddenDocuments { get; } = [];
        public DataverseUserResponse MatterResponse { get; set; } = DataverseUserResponse.Ok(200, Json(MatterRow()));
        public List<Dictionary<string, object?>> EventRows { get; init; } = [Event("Filing deadline", "Respond to motion.")];
        public List<Dictionary<string, object?>> DocumentRows { get; init; } = [];
        public string RunnerOutput { get; init; } = ValidOutput;
        public bool NarrateActionExists { get; init; } = true;
        public bool HasRequestContext { get; init; } = true;

        /// <summary>Reads whose path starts with this prefix answer <see cref="TokenExchangeFailure"/>.</summary>
        public string? TokenExchangeFailsFor { get; init; }

        /// <summary>What the caller client answers when the caller's grant has expired (its MSAL catch, caller-fixable).</summary>
        public DataverseUserResponse TokenExchangeFailure { get; init; } =
            DataverseUserResponse.Fail(0, DataverseUserClientErrorCodes.OboExchangeFailed, "invalid_grant") with { IsCallerFixable = true };
        public JsonElement? CapturedInput { get; private set; }
        public AnalysisAction? CapturedAction { get; private set; }

        public World()
        {
            Actions = new Mock<AnalysisActionService>(MockBehavior.Loose,
                new HttpClient { BaseAddress = new Uri("https://example.crm.dynamics.com/api/data/v9.2/") },
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dataverse:ServiceUrl"] = "https://example.crm.dynamics.com/api/data/v9.2/",
                }).Build(),
                new NoopTokenCredential(),
                NullLogger<AnalysisActionService>.Instance);

            UserClient
                .Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string path, CancellationToken _) =>
                {
                    Paths.Add(path);
                    return Respond(path);
                });
        }

        public MatterSummaryWorkflow Workflow
        {
            get
            {
                Actions.Setup(a => a.GetActionByCodeAsync(NarrateActionCode, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(NarrateActionExists
                        ? new AnalysisAction
                        {
                            Id = NarrateActionId,
                            Name = NarrateActionCode,
                            SystemPrompt = "Summarize the matter in ## Input.",
                            OutputSchemaJson = "{}",
                        }
                        : null);

                Runner
                    .Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((AnalysisAction action, BoundInputs inputs, LinearRunContext _, CancellationToken _) =>
                    {
                        CapturedAction = action;
                        CapturedInput = inputs.Operand.Input;
                        inputs.Operand.Channel.Should().Be(OperandChannel.Input);
                        using var doc = JsonDocument.Parse(RunnerOutput);
                        return doc.RootElement.Clone();
                    });

                var accessor = new HttpContextAccessor();
                if (HasRequestContext)
                {
                    // No caller resolver is registered, so the narrowing treats the caller as not-internal and asks the seam:
                    // the strictest path. No authenticated user, so THE matter finance rule answers UserContextRequired.
                    var services = new ServiceCollection();
                    services.AddSingleton<InternalRouteDocumentNarrowing>((ids, _) => Task.FromResult(new DocumentNarrowingResult(
                        ids.ToDictionary(
                            id => new DocumentNarrowingRow(id, DocumentPermission.NotNarrowed, Guid.Empty, Guid.Empty),
                            id => HiddenDocuments.Contains(id) ? DocumentNarrowingReason.OwnRestricted : DocumentNarrowingReason.Visible),
                        faulted: false)));
                    accessor.HttpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider(), TraceIdentifier = "trace-032b" };
                }

                return new MatterSummaryWorkflow(UserClient.Object, Actions.Object, Runner.Object, Finance.Object, Alerts.Object, accessor,
                    NullLogger<MatterSummaryWorkflow>.Instance);
            }
        }

        public Task<object?> RunAsync() => Workflow.ExecuteAsync(
            new CodedWorkflowContext { HostRecord = new CodedWorkflowHostRecord("matter", MatterId) }, CancellationToken.None);

        private DataverseUserResponse Respond(string path)
        {
            if (TokenExchangeFailsFor is { } failing && path.StartsWith(failing, StringComparison.Ordinal))
                return TokenExchangeFailure;
            if (path.StartsWith("sprk_matters(", StringComparison.Ordinal))
                return MatterResponse;
            if (path.StartsWith("sprk_mattertype_refs(", StringComparison.Ordinal))
                return DataverseUserResponse.Ok(200, Json(new { sprk_mattertypename = "Litigation" }));
            if (path.StartsWith("contacts?", StringComparison.Ordinal))
                return DataverseUserResponse.Ok(200, Json(new { value = new[] { new { contactid = AttorneyId.ToString(), fullname = "Jane Smith" } } }));
            if (path.StartsWith("sprk_organizations?", StringComparison.Ordinal))
                return DataverseUserResponse.Ok(200, Json(new { value = new[] { new { sprk_organizationid = FirmId.ToString(), sprk_organizationname = "Smith Legal" } } }));
            if (path.StartsWith("sprk_events?", StringComparison.Ordinal))
                return DataverseUserResponse.Ok(200, Json(new { value = EventRows }));
            if (path.StartsWith("sprk_documents?", StringComparison.Ordinal))
                return DataverseUserResponse.Ok(200, Json(new { value = DocumentRows }));
            return DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "unexpected path");
        }
    }

    private sealed class NoopTokenCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext c, CancellationToken ct) =>
            new("test-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext c, CancellationToken ct) =>
            new(new Azure.Core.AccessToken("test-token", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
