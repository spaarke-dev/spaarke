// -----------------------------------------------------------------------------
// DataverseWebApiAiContentSeederTests.cs
//
// L56 / demo plan W2: H12a writes the exported AI content set with FIXED primary
// keys, create-if-missing, in dependency order (types → tools → skills →
// knowledge → actions → playbooks → playbook N:N → nodes → node N:N → canvas →
// routing rows), and REFUSES a set with a missing dependency before any call.
// ADR-038: a real HttpClient over a hand-rolled in-memory Dataverse (no
// Mock<HttpMessageHandler>), parity with the sibling seeder tests.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.AiSeedChain;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class DataverseWebApiAiContentSeederTests
{
    private const string EnvUrl = "https://acme.crm.dynamics.com/";

    private const string ToolType = "10000000-0000-f011-8406-000000000001";
    private const string Tool = "20000000-0000-f011-8406-000000000002";
    private const string Skill = "30000000-0000-f011-8406-000000000003";
    private const string Knowledge = "40000000-0000-f011-8406-000000000004";
    private const string Action = "50000000-0000-f011-8406-000000000005";
    private const string Playbook = "60000000-0000-f011-8406-000000000006";
    private const string Node = "70000000-0000-f011-8406-000000000007";
    private const string Consumer = "80000000-0000-f011-8406-000000000008";
    private const string Other = "99999999-0000-f011-8406-000000000009";
    private const string TopicRegistry = "a0000000-0000-f011-8406-00000000000a";
    private const string Persona = "b0000000-0000-f011-8406-00000000000b";
    private const string ContextMap = "c0000000-0000-f011-8406-00000000000c";

    // ---- dependency order ------------------------------------------------------------------------------------------

    [Fact]
    public async Task W2_AFreshEnvironment_IsWrittenInDependencyOrder_WithTheSourceIds()
    {
        var dataverse = new InMemoryDataverse();

        var outcome = await Seed(dataverse, Files());

        outcome.Should().BeOfType<AiContentSeedOutcome.Success>();
        dataverse.Writes.Should().Equal(
            "POST sprk_aitooltypes",
            "POST sprk_analysistools",
            "POST sprk_analysisskills",
            "POST sprk_analysisknowledges",
            "POST sprk_analysisactions",
            "POST sprk_analysisplaybooks",
            "LINK sprk_analysisplaybook_action",
            "LINK sprk_playbook_skill",
            "POST sprk_playbooknodes",
            "LINK sprk_playbooknode_tool",
            "PATCH sprk_analysisplaybooks canvas",
            "POST sprk_playbookconsumers",
            "POST sprk_aichatcontextmaps",
            "POST sprk_aipersonas",
            "POST sprk_aitopicregistries");

        dataverse.Row("sprk_analysisplaybooks", Playbook).Should().NotBeNull("the playbook keeps its source id");
        dataverse.Row("sprk_aipersonas", Persona).Should().NotBeNull("the default chat persona keeps its source id");
        dataverse.Body("sprk_aitopicregistries", TopicRegistry).GetProperty("sprk_topicname").GetString().Should().Be("matter-health");
        dataverse.Body("sprk_aichatcontextmaps", ContextMap).GetProperty("sprk_PlaybookId@odata.bind").GetString()
            .Should().Be($"/sprk_analysisplaybooks({Playbook})", "a chat context row is written after the playbook it selects");
        var node = dataverse.Body("sprk_playbooknodes", Node);
        node.GetProperty("sprk_playbooknodeid").GetString().Should().Be(Node);
        node.GetProperty("sprk_playbookid@odata.bind").GetString().Should().Be($"/sprk_analysisplaybooks({Playbook})");
        node.GetProperty("sprk_actionid@odata.bind").GetString().Should().Be($"/sprk_analysisactions({Action})");
        node.TryGetProperty("sprk_conditionjson", out _).Should().BeFalse("a null source value is not sent");
        dataverse.Body("sprk_analysistools", Tool).GetProperty("sprk_ToolTypeId@odata.bind").GetString()
            .Should().Be($"/sprk_aitooltypes({ToolType})");
        dataverse.Body("sprk_analysisactions", Action).GetProperty("sprk_systemprompt").GetString()
            .Should().Be("line one\nline two", "the export's line array is joined with LF");
        var consumer = dataverse.Body("sprk_playbookconsumers", Consumer);
        consumer.GetProperty("sprk_Playbook@odata.bind").GetString().Should().Be($"/sprk_analysisplaybooks({Playbook})");
        consumer.GetProperty("sprk_Action@odata.bind").GetString().Should().Be($"/sprk_analysisactions({Action})");
        dataverse.Canvas(Playbook).Should().Be("{\"nodes\":[]}");
    }

    // ---- idempotence -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task W2_ASecondRun_WritesNothing()
    {
        var dataverse = new InMemoryDataverse();
        await Seed(dataverse, Files());
        dataverse.Writes.Clear();

        var outcome = await Seed(dataverse, Files());

        var success = outcome.Should().BeOfType<AiContentSeedOutcome.Success>().Subject;
        dataverse.Writes.Should().BeEmpty("every row, link and canvas is already there");
        success.Summary.Should().Contain("0 row(s) created").And.Contain("0 link(s) created").And.Contain("0 canvas(es) written")
            .And.Contain("nothing to report");
    }

    [Fact]
    public async Task W2_ARunThatStoppedAfterThePlaybook_IsCompletedByTheNextRun()
    {
        var dataverse = new InMemoryDataverse { FailPostTo = "sprk_playbooknodes" };
        var first = await Seed(dataverse, Files());
        first.Should().BeOfType<AiContentSeedOutcome.Failed>().Which.Diagnostic.Should().Contain("sprk_playbooknodes");

        dataverse.FailPostTo = null;
        dataverse.Writes.Clear();
        var second = await Seed(dataverse, Files());

        second.Should().BeOfType<AiContentSeedOutcome.Success>();
        dataverse.Writes.Should().Equal(
            "POST sprk_playbooknodes", "LINK sprk_playbooknode_tool", "PATCH sprk_analysisplaybooks canvas", "POST sprk_playbookconsumers",
            "POST sprk_aichatcontextmaps", "POST sprk_aipersonas", "POST sprk_aitopicregistries");
    }

    [Fact]
    public async Task W2_AnExistingRow_IsNeverUpdated_DifferencesAreReported()
    {
        var dataverse = new InMemoryDataverse();
        await Seed(dataverse, Files());
        dataverse.Row("sprk_analysisactions", Action)!["sprk_systemprompt"] = "tuned by the customer";
        dataverse.Row("sprk_analysisplaybooks", Playbook)!["sprk_canvaslayoutjson"] = "{\"maker\":true}";
        dataverse.Writes.Clear();

        var outcome = await Seed(dataverse, Files());

        var success = outcome.Should().BeOfType<AiContentSeedOutcome.Success>().Subject;
        dataverse.Writes.Should().BeEmpty();
        success.Summary.Should().Contain($"sprk_analysisaction/{Action} 'Summarize' differs in sprk_systemprompt");
        dataverse.Canvas(Playbook).Should().Be("{\"maker\":true}", "a canvas is only written when it is empty");
    }

    // ---- missing dependency ------------------------------------------------------------------------------------------

    [Fact]
    public async Task W2_ANodeWhosePlaybookIsNotInTheSet_IsRefused_BeforeAnyCall()
    {
        var files = Files(nodePlaybook: Other);
        var dataverse = new InMemoryDataverse();
        var credential = new CountingCredential();

        var outcome = await Seed(dataverse, files, credential);

        var refused = outcome.Should().BeOfType<AiContentSeedOutcome.Refused>().Subject;
        refused.Diagnostic.Should().Contain($"sprk_analysisplaybook/{Other}").And.Contain("nothing was written");
        dataverse.Requests.Should().Be(0);
        credential.Calls.Should().Be(0, "a refused set never signs in to the environment");
    }

    [Fact]
    public async Task W2_ALinkToARowNotInTheSet_IsRefused()
    {
        var files = Files();
        files["associations/sprk_playbook_skill.json"] = Link("sprk_playbook_skill", "sprk_analysisplaybook", "sprk_analysisskill", (Playbook, Other));
        var dataverse = new InMemoryDataverse();

        var outcome = await Seed(dataverse, files);

        outcome.Should().BeOfType<AiContentSeedOutcome.Refused>().Which.Diagnostic.Should().Contain(Other);
        dataverse.Requests.Should().Be(0);
    }

    [Fact]
    public async Task W2_AnOrderThatWritesNodesBeforePlaybooks_IsRefused()
    {
        var phases = AiContentSet.Phases.Where(p => p is not AiContentPhase.Rows { Table: "sprk_playbooknode" }).ToList();
        phases.Insert(phases.FindIndex(p => p is AiContentPhase.Rows { Table: "sprk_analysisplaybook" }), new AiContentPhase.Rows("sprk_playbooknode"));
        var set = AiContentSet.FromFiles(Files(), phases);

        set.Validate().Should().Contain(p => p.Contains("sprk_playbooknode.sprk_playbookid points at sprk_analysisplaybook, which is not written before"));
        AiContentSet.FromFiles(Files()).Validate().Should().BeEmpty("the production order is valid");
    }

    // ---- collisions ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task W2_APlaybookAlreadyThereUnderAnotherId_IsNotCreated_AndDependentRowsLinkToIt()
    {
        var dataverse = new InMemoryDataverse();
        dataverse.Seed("sprk_analysisplaybooks", "sprk_analysisplaybookid", Other, new() { ["sprk_name"] = "  DOCUMENT PROFILE " });
        dataverse.Seed("sprk_aitooltypes", "sprk_aitooltypeid", Other, new() { ["sprk_name"] = "Analysis" });

        var outcome = await Seed(dataverse, Files());

        var success = outcome.Should().BeOfType<AiContentSeedOutcome.Success>().Subject;
        dataverse.Row("sprk_analysisplaybooks", Playbook).Should().BeNull("the customer's row holds the name");
        dataverse.Body("sprk_playbookconsumers", Consumer).GetProperty("sprk_Playbook@odata.bind").GetString()
            .Should().Be($"/sprk_analysisplaybooks({Other})", "a routing row resolves to the row that holds the name");
        dataverse.Row("sprk_playbooknodes", Node).Should().BeNull("a node would change what the customer's playbook runs");
        dataverse.Writes.Should().NotContain(w => w.StartsWith("LINK ", StringComparison.Ordinal),
            "neither the customer's playbook nor a node that was not created gets links from the seed");
        dataverse.Writes.Should().NotContain("PATCH sprk_analysisplaybooks canvas");
        success.Summary.Should().Contain("COLLISION").And.Contain(Other);
        success.Summary.Should().Contain($"sprk_playbooknode/{Node} 'Analyze' was NOT created");
        dataverse.Body("sprk_analysistools", Tool).GetProperty("sprk_ToolTypeId@odata.bind").GetString()
            .Should().Be($"/sprk_aitooltypes({Other})", "a type row matches by name");
        success.Summary.Should().NotContain("sprk_aitooltype '", "a type matched by name is expected, not reported");
    }

    [Fact]
    public async Task W2_AReExportThatRenamesARowAndReusesItsCode_CreatesTheNewRow_NotACollision()
    {
        var dataverse = new InMemoryDataverse();
        await Seed(dataverse, Files());
        dataverse.Writes.Clear();

        // The next export renamed Action (SUM@v1 -> SUM@v2) and added Other under the old code and name.
        var files = Files();
        files["sprk_analysisaction.json"] = Table("sprk_analysisaction", "sprk_analysisactions", "fixedId", [["sprk_actioncode"], ["sprk_name"]],
            ["sprk_actioncode", "sprk_name", "sprk_systemprompt", "sprk_temperature"], [],
            (Action, new() { ["sprk_actioncode"] = "SUM@v2", ["sprk_name"] = "Summarize v2", ["sprk_systemprompt"] = "new", ["sprk_temperature"] = 0.2 }),
            (Other, new() { ["sprk_actioncode"] = "SUM@v1", ["sprk_name"] = "Summarize", ["sprk_systemprompt"] = "old", ["sprk_temperature"] = 0.2 }));

        var outcome = await Seed(dataverse, files);

        var success = outcome.Should().BeOfType<AiContentSeedOutcome.Success>().Subject;
        dataverse.Writes.Should().Equal("POST sprk_analysisactions");
        dataverse.Row("sprk_analysisactions", Other).Should().NotBeNull("Action is present under its own id, so it is not a customer row");
        success.Summary.Should().NotContain("COLLISION");
        success.Summary.Should().Contain($"sprk_analysisaction/{Action} 'Summarize v2' differs in", "the renamed row is reported, never written");
    }

    // ---- ISS-071: AI configuration rows --------------------------------------------------------------------------------

    [Fact]
    public void Iss071_TheSeedOrder_WritesTheChatContextMapAfterThePlaybooks_AndTheLeafTablesAfterTheRoutingRows()
    {
        var order = AiContentSet.Phases.Select(p => p is AiContentPhase.Rows rows ? rows.Table : p.ToString()).ToList();

        order.IndexOf("sprk_aichatcontextmap").Should().BeGreaterThan(order.IndexOf("sprk_analysisplaybook"),
            "a chat context row looks up the playbook it selects");
        foreach (var leaf in new[] { "sprk_aipersona", "sprk_aitopicregistry" })
        {
            order.IndexOf(leaf).Should().BeGreaterThan(order.IndexOf("sprk_playbookconsumer"),
                $"{leaf} has no dependents, so a failure there must not block tools, actions, playbooks or routing rows");
        }

        order.Should().NotContain("sprk_analysisactiontype", "action types are seeded by name from type-lookups.json (manifest.yaml)");
        AiContentSet.Embedded.Validate().Should().BeEmpty("the production order is valid for the embedded set");
    }

    [Fact]
    public void Iss071_NoSeedValueCarriesAReplacementCharacter_ExceptTheRatchetedDevRows()
    {
        // U+FFFD is text that was mis-decoded on its way into dev (an arrow or a dash). A name with it is also a different match key from
        // the correctly-spelt row an older deploy script created, so a stamp would get a duplicate.
        var found = AiContentSet.Embedded.Tables.Values
            .SelectMany(t => t.Rows
                .Where(r => r.Values.Values.Any(v => v.ValueKind == JsonValueKind.String && v.GetString()!.Contains('\uFFFD')))
                .Select(r => $"{t.Table} '{r.DisplayName}'"))
            .ToList();

        found.Should().BeEquivalentTo(KnownDevReplacementCharacterRows);
    }

    [Fact]
    public void Iss071_TheEmbeddedExport_CarriesTheAiConfigurationRowsProductCodeReads()
    {
        var set = AiContentSet.Embedded;

        // PlaybookChatContextProvider: "production deployments MUST keep the SYS-DEFAULT row seeded".
        set.Tables["sprk_aipersona"].Rows.Should().ContainSingle(r => r.Id == Guid.Parse("4fe49430-aa62-f111-ab0c-70a8a58ae145"))
            .Which.DisplayName.Should().Be("SYS-DEFAULT");
        // InsightSummaryCard / GetMatterSummaryTool topic registry.
        set.Tables["sprk_aitopicregistry"].Rows.Select(r => r.DisplayName).Should().BeEquivalentTo("matter-health/single", "matter-summary/single");
        // ChatEndpoints context mapping: three rows, all selecting PB-002 Document Profile.
        set.Tables["sprk_aichatcontextmap"].Rows.Should().HaveCount(3).And.OnlyContain(r =>
            r.Lookups["sprk_playbookid"] == Guid.Parse("18cf3cc8-02ec-f011-8406-7c1e520aa4df"));
        // Names from data/chat-context-mappings.json (dev's names are mis-decoded), so a stamp that ran Deploy-ChatContextMappings.ps1 matches.
        set.Tables["sprk_aichatcontextmap"].Rows.Select(r => r.DisplayName).Should().BeEquivalentTo(
            "Matter Form \u2192 Document Profile", "Matter List \u2192 Document Profile", "Global Fallback \u2192 Document Profile");
        // Only global SYS- personas ship (AnalysisPersonaService's SYS-/CUST- boundary); tenant overrides are customer rows.
        set.Tables["sprk_aipersona"].Rows.Should().OnlyContain(r =>
            r.Values["sprk_scopetype"].GetInt32() == 100000000 && r.DisplayName.StartsWith("SYS-", StringComparison.Ordinal));
        set.Tables.Should().NotContainKey("sprk_analysisactiontype");
        set.Tables["sprk_aioutputtype"].Rows.Select(r => r.DisplayName).Should().Contain("Review Summary Memo");
        set.Tables["sprk_analysisplaybook"].Rows.Select(r => r.DisplayName).Should().Contain("predict-matter-cost@v1");
        set.Tables["sprk_analysisaction"].Rows.Select(r => r.DisplayName).Should().Contain(["Agreement Edit Plan", "Agreement Edit Replan"]);
        set.Tables["sprk_playbookconsumer"].Rows.Select(r => r.Values["sprk_consumertype"].GetString())
            .Should().Contain(["agreement-edit-plan", "agreement-edit-replan", "intake-harness"]);
    }

    // ---- the embedded export ---------------------------------------------------------------------------------------------

    [Fact]
    public void W2_TheEmbeddedCanvases_DisagreeWithTheNodeRowsOnlyWhereDevDoes()
    {
        // Ratchet: these are dev's own canvas/node drifts (2026-11-26), copied as they are, because a playbook run syncs the
        // canvas into node rows and only logs a bad reference per node (NodeService.SyncCanvasToNodesAsync), so a stamp behaves
        // as dev does. A re-export that adds drift fails here: fix the canvas on dev first, or accept it in review and add it here.
        AiContentSet.Embedded.CanvasGaps().Should().BeEquivalentTo(KnownDevCanvasGaps);
    }

    [Fact]
    public void W2_CanvasGaps_FindsAMissingReference_ACanvasOnlyNode_AndANodeOffTheCanvas()
    {
        var files = Files();
        files[AiContentSet.CanvasFile] = JsonSerializer.Serialize(new
        {
            table = "sprk_analysisplaybook",
            column = "sprk_canvaslayoutjson",
            rows = new[]
            {
                new Dictionary<string, string>
                {
                    ["sprk_analysisplaybookid"] = Playbook,
                    ["sprk_canvaslayoutjson"] = JsonSerializer.Serialize(new
                    {
                        nodes = new object[]
                        {
                            new { id = "c1", data = new { actionId = Other, toolIds = new[] { Tool }, skillIds = Array.Empty<string>() } },
                        },
                    }),
                },
            },
        });

        var gaps = AiContentSet.FromFiles(files).CanvasGaps();

        gaps.Should().BeEquivalentTo(
            $"{Playbook} canvas node c1: actionId {Other} is not in sprk_analysisaction",
            $"{Playbook} node row {Node} 'Analyze' is not on the canvas",
            $"{Playbook} canvas node c1 has no node row");
    }

    [Fact]
    public void W2_TheEmbeddedExport_IsComplete_AndHasNoMissingDependency()
    {
        var set = AiContentSet.Embedded;

        set.Validate().Should().BeEmpty();
        set.ContentHash.Should().MatchRegex("^[0-9a-f]{64}$");
        set.Associations.Select(a => a.Relationship).Should().BeEquivalentTo(AiContentSet.RelationshipNames);
        var playbooks = set.Tables["sprk_analysisplaybook"].Rows.Select(r => r.Id.ToString()).ToList();
        playbooks.Should().Contain(new[]
        {
            "18cf3cc8-02ec-f011-8406-7c1e520aa4df", // PB-002 Document Profile (useAiSummary.ts)
            "4a72f99c-a119-f111-8343-7ced8d1dc988", // PB-015 Summarize File (DocumentEmailWizard, SemanticSearch, DocumentRelationshipViewer)
        });
        set.Tables["sprk_analysisplaybook"].Rows.Should().OnlyContain(r =>
            r.Values["sprk_playbookid"].ValueKind == JsonValueKind.Null || r.Values["sprk_playbookid"].GetString() == r.Id.ToString(),
            "where set, the stable-id alternate key mirrors the primary key (a GUID lookup resolves by primary key either way)");
        set.Tables["sprk_playbookconsumer"].Rows.Should().Contain(r => r.Values["sprk_consumertype"].GetString() == "summarize-file");
        set.Tables["sprk_playbooknode"].Lookups.Select(l => l.Column).Should().NotContain("sprk_modeldeploymentid",
            "model deployments are H12c's rows with stamp-generated ids");
    }

    [Fact]
    public void W2_EveryExportedFile_IsEmbedded()
    {
        var folder = Path.Combine(RepoRoot(), "scripts", "seed-data", "ai-content");
        var onDisk = Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Length;
        var embedded = typeof(AiContentSet).Assembly.GetManifestResourceNames().Count(n => n.StartsWith(AiContentSet.ResourcePrefix, StringComparison.Ordinal));
        embedded.Should().Be(onDisk);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Seed rows whose dev text carries U+FFFD and that have no repo source to correct them from (ISS-071 review F5). Fix the text on dev
    /// (or add a repo source and a $RepoSourcedColumns entry), re-export, and remove the row here. Shrink this list, never grow it silently.
    /// </summary>
    private static readonly string[] KnownDevReplacementCharacterRows =
    [
        "sprk_analysisaction 'Insights \u2014 Update Record (Persist Envelope)'", // sprk_description: a dash before UpdateRecordNodeExecutor
        "sprk_analysisaction 'Insights \u2014 KPI Assessment Fetch (QueryDataverse)'", // sprk_description: a dash before QueryDataverseNodeExecutor
        "sprk_analysisaction 'File Summary'", // ACT-025 sprk_systemprompt: every dash in the JPS prompt
    ];

    /// <summary>Dev's canvas/node drift on 2026-11-26 (filed for a dev-side fix; see the W2 PR). Shrink this list, never grow it silently.</summary>
    private static readonly string[] KnownDevCanvasGaps =
    [
        // PB-002 Document Profile: the canvas names an action deleted on dev; "Save Profile" was never synced to a row.
        "18cf3cc8-02ec-f011-8406-7c1e520aa4df canvas node node_1772304431311_wnrfaowez: actionId ec2ef00f-7c16-f111-8343-7c1e520aa4df is not in sprk_analysisaction",
        "18cf3cc8-02ec-f011-8406-7c1e520aa4df canvas node node_1772236478565_0h13rtirj has no node row",
        // PB-008 Create New Matter Pre-Fill: "Entity Name Validator" is on the canvas only.
        "2d660cad-d418-f111-8343-7ced8d1dc988 canvas node node_1782477270462_pehsxfjnu has no node row",
        // PB-009 NDA and PB-003 Email Analysis: one unconfigured "AI Analysis" canvas node, no node rows.
        "86c243fe-2eda-f011-8406-7ced8d1dc988 canvas node node_1768579935609_2dtvqmzsx has no node row",
        "bc71facf-6af1-f011-8406-7ced8d1dc988 canvas node node_1768839166775_8ueg2ag72 has no node row",
        // matter-health-single: the canvas uses the node rows' primary keys as canvas ids, but no row carries __canvasNodeId.
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row 1e5ff113-4a65-f111-ab0c-70a8a590c51c 'declineInsufficient' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row 669c5310-4a65-f111-ab0c-7ced8ddc4cc6 'queryKpiAssessments' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row 679c5310-4a65-f111-ab0c-7ced8ddc4cc6 'synthesize' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row 689c5310-4a65-f111-ab0c-7ced8ddc4cc6 'groundCitations' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row a2d49d0d-4a65-f111-ab0c-70a8a590c51c 'queryMatterContext' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row a3d49d0d-4a65-f111-ab0c-70a8a590c51c 'checkSufficiency' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row c4284512-4a65-f111-ab0c-7ced8ddc4a05 'retrieveObservations' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row d7284512-4a65-f111-ab0c-7ced8ddc4a05 'ReturnInsightArtifactNode' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c node row de284512-4a65-f111-ab0c-7ced8ddc4a05 'persistEnvelope' is not on the canvas",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node 1e5ff113-4a65-f111-ab0c-70a8a590c51c has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node 669c5310-4a65-f111-ab0c-7ced8ddc4cc6 has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node 679c5310-4a65-f111-ab0c-7ced8ddc4cc6 has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node 689c5310-4a65-f111-ab0c-7ced8ddc4cc6 has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node a2d49d0d-4a65-f111-ab0c-70a8a590c51c has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node a3d49d0d-4a65-f111-ab0c-70a8a590c51c has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node c4284512-4a65-f111-ab0c-7ced8ddc4a05 has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node d7284512-4a65-f111-ab0c-7ced8ddc4a05 has no node row",
        "a0d49d0d-4a65-f111-ab0c-70a8a590c51c canvas node de284512-4a65-f111-ab0c-7ced8ddc4a05 has no node row",
        // Create New Project Pre-Fill: the "Start" row is not on the canvas.
        "fc343e9c-3460-f111-ab0b-7c1e521b425f node row f6c3b5d7-aa75-f111-ab0e-7ced8ddc4cc6 'Start' is not on the canvas",
        // predict-matter-cost@v1 (ISS-071, exported 2026-12-05): same shape as matter-health-single — the canvas uses the node
        // rows' primary keys as canvas ids, but no row carries __canvasNodeId.
        "fd584739-965e-f111-ab0c-7c1e521b425f node row 10594739-965e-f111-ab0c-7c1e521b425f 'synthesize' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f node row 2b594739-965e-f111-ab0c-7c1e521b425f 'groundCitations' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f node row 41594739-965e-f111-ab0c-7c1e521b425f 'ReturnInsightArtifactNode' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f node row c8051d3c-965e-f111-a825-70a8a59455f4 'resolveLiveFacts' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f node row cc051d3c-965e-f111-a825-70a8a59455f4 'retrievePrecedents' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f node row cd051d3c-965e-f111-a825-70a8a59455f4 'checkSufficiency' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f node row cf051d3c-965e-f111-a825-70a8a59455f4 'declineInsufficient' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f node row fe584739-965e-f111-ab0c-7c1e521b425f 'retrieveCohortObservations' is not on the canvas",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node 10594739-965e-f111-ab0c-7c1e521b425f has no node row",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node 2b594739-965e-f111-ab0c-7c1e521b425f has no node row",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node 41594739-965e-f111-ab0c-7c1e521b425f has no node row",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node c8051d3c-965e-f111-a825-70a8a59455f4 has no node row",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node cc051d3c-965e-f111-a825-70a8a59455f4 has no node row",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node cd051d3c-965e-f111-a825-70a8a59455f4 has no node row",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node cf051d3c-965e-f111-a825-70a8a59455f4 has no node row",
        "fd584739-965e-f111-ab0c-7c1e521b425f canvas node fe584739-965e-f111-ab0c-7c1e521b425f has no node row",
    ];

    private static async Task<AiContentSeedOutcome> Seed(InMemoryDataverse dataverse, Dictionary<string, string> files, CountingCredential? credential = null)
    {
        credential ??= new CountingCredential();
        var seeder = new DataverseWebApiAiContentSeeder(
            new HttpClient(dataverse),
            Options.Create(new AiSeedChainOptions()),
            NullLogger<DataverseWebApiAiContentSeeder>.Instance,
            _ => credential,
            () => AiContentSet.FromFiles(files));
        return await seeder.SeedAsync(new SeedManifestInvocationRequest("acme", "tenant", EnvUrl), CancellationToken.None);
    }

    /// <summary>A minimal set: one row in most tables, every lookup kind, links from both sources, one canvas.</summary>
    private static Dictionary<string, string> Files(string nodePlaybook = Playbook)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sprk_aitooltype.json"] = Table("sprk_aitooltype", "sprk_aitooltypes", "naturalKey", [["sprk_name"]], ["sprk_name"], [],
                (ToolType, new() { ["sprk_name"] = "analysis" })),
            ["sprk_aiskilltype.json"] = Table("sprk_aiskilltype", "sprk_aiskilltypes", "naturalKey", [["sprk_name"]], ["sprk_name"], []),
            ["sprk_aiknowledgetype.json"] = Table("sprk_aiknowledgetype", "sprk_aiknowledgetypes", "naturalKey", [["sprk_name"]], ["sprk_name"], []),
            ["sprk_aioutputtype.json"] = Table("sprk_aioutputtype", "sprk_aioutputtypes", "naturalKey", [["sprk_name"]], ["sprk_name"], []),
            ["sprk_aipersona.json"] = Table("sprk_aipersona", "sprk_aipersonas", "fixedId", [["sprk_personacode"], ["sprk_name"]],
                ["sprk_name", "sprk_personacode", "sprk_systemprompt"], [],
                (Persona, new() { ["sprk_name"] = "SYS-DEFAULT", ["sprk_personacode"] = "SYS-DEF", ["sprk_systemprompt"] = new[] { "You are", "Spaarke AI." } })),
            ["sprk_aitopicregistry.json"] = Table("sprk_aitopicregistry", "sprk_aitopicregistries", "fixedId", [["sprk_topicname", "sprk_mode"]],
                ["sprk_mode", "sprk_name", "sprk_topicname"], [],
                (TopicRegistry, new() { ["sprk_mode"] = "single", ["sprk_name"] = "matter-health/single", ["sprk_topicname"] = "matter-health" })),
            ["sprk_analysistool.json"] = Table("sprk_analysistool", "sprk_analysistools", "fixedId", [["sprk_toolcode"], ["sprk_name"]],
                ["sprk_name", "sprk_toolcode"], [("sprk_tooltypeid", "sprk_ToolTypeId", "sprk_aitooltype")],
                (Tool, new() { ["sprk_name"] = "Extractor", ["sprk_toolcode"] = "EXT@v1", ["sprk_tooltypeid"] = ToolType })),
            ["sprk_analysisskill.json"] = Table("sprk_analysisskill", "sprk_analysisskills", "fixedId", [["sprk_name"]], ["sprk_name"], [],
                (Skill, new() { ["sprk_name"] = "Clause reading" })),
            ["sprk_analysisknowledge.json"] = Table("sprk_analysisknowledge", "sprk_analysisknowledges", "fixedId", [["sprk_name"]], ["sprk_name"], [],
                (Knowledge, new() { ["sprk_name"] = "Standards" })),
            ["sprk_analysisaction.json"] = Table("sprk_analysisaction", "sprk_analysisactions", "fixedId", [["sprk_actioncode"], ["sprk_name"]],
                ["sprk_actioncode", "sprk_name", "sprk_systemprompt", "sprk_temperature"], [],
                (Action, new() { ["sprk_actioncode"] = "SUM@v1", ["sprk_name"] = "Summarize", ["sprk_systemprompt"] = new[] { "line one", "line two" }, ["sprk_temperature"] = 0.2 })),
            ["sprk_analysisplaybook.json"] = Table("sprk_analysisplaybook", "sprk_analysisplaybooks", "fixedId", [["sprk_playbookid"], ["sprk_name"]],
                ["sprk_name", "sprk_playbookid"], [],
                (Playbook, new() { ["sprk_name"] = "Document Profile", ["sprk_playbookid"] = Playbook })),
            ["sprk_playbooknode.json"] = Table("sprk_playbooknode", "sprk_playbooknodes", "fixedId", [], ["sprk_conditionjson", "sprk_name"],
                [("sprk_actionid", "sprk_actionid", "sprk_analysisaction"), ("sprk_playbookid", "sprk_playbookid", "sprk_analysisplaybook")],
                (Node, new() { ["sprk_conditionjson"] = null, ["sprk_name"] = "Analyze", ["sprk_actionid"] = Action, ["sprk_playbookid"] = nodePlaybook })),
            ["sprk_playbookconsumer.json"] = Table("sprk_playbookconsumer", "sprk_playbookconsumers", "fixedId",
                [["sprk_consumertype", "sprk_consumercode", "sprk_environment"]],
                ["sprk_consumercode", "sprk_consumertype", "sprk_environment", "sprk_name"],
                [("sprk_action", "sprk_Action", "sprk_analysisaction"), ("sprk_playbook", "sprk_Playbook", "sprk_analysisplaybook")],
                (Consumer, new()
                {
                    ["sprk_consumercode"] = "default",
                    ["sprk_consumertype"] = "document-profile",
                    ["sprk_environment"] = "*",
                    ["sprk_name"] = "Document profile",
                    ["sprk_action"] = Action,
                    ["sprk_playbook"] = Playbook
                })),
            ["sprk_aichatcontextmap.json"] = Table("sprk_aichatcontextmap", "sprk_aichatcontextmaps", "fixedId", [["sprk_name"]],
                ["sprk_entitytype", "sprk_name"], [("sprk_playbookid", "sprk_PlaybookId", "sprk_analysisplaybook")],
                (ContextMap, new() { ["sprk_entitytype"] = "*", ["sprk_name"] = "Global Fallback", ["sprk_playbookid"] = Playbook })),
            ["associations/sprk_analysisplaybook_action.json"] = Link("sprk_analysisplaybook_action", "sprk_analysisplaybook", "sprk_analysisaction", (Playbook, Action)),
            ["associations/sprk_playbook_skill.json"] = Link("sprk_playbook_skill", "sprk_analysisplaybook", "sprk_analysisskill", (Playbook, Skill)),
            ["associations/sprk_playbooknode_tool.json"] = Link("sprk_playbooknode_tool", "sprk_playbooknode", "sprk_analysistool", (Node, Tool)),
            [AiContentSet.CanvasFile] = JsonSerializer.Serialize(new
            {
                table = "sprk_analysisplaybook",
                column = "sprk_canvaslayoutjson",
                rows = new[] { new Dictionary<string, string> { ["sprk_analysisplaybookid"] = Playbook, ["sprk_canvaslayoutjson"] = "{\"nodes\":[]}" } },
            }),
        };
        return files;
    }

    private static string Table(
        string table, string entitySet, string match, string[][] matchKeys, string[] columns,
        (string Column, string Nav, string Target)[] lookups, params (string Id, Dictionary<string, object?> Values)[] rows)
    {
        var primaryKey = $"{table}id";
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["table"] = table,
            ["entitySet"] = entitySet,
            ["primaryKey"] = primaryKey,
            ["nameColumn"] = "sprk_name",
            ["match"] = match,
            ["matchKeys"] = matchKeys,
            ["columns"] = columns,
            ["lookups"] = lookups.Select(l => new { column = l.Column, navigationProperty = l.Nav, target = l.Target }).ToArray(),
            ["rows"] = rows.Select(r =>
            {
                var row = new Dictionary<string, object?> { [primaryKey] = r.Id };
                foreach (var (k, v) in r.Values)
                {
                    row[k] = v;
                }

                return row;
            }).ToArray(),
        });
    }

    private static string Link(string relationship, string source, string target, params (string Source, string Target)[] pairs)
        => JsonSerializer.Serialize(new
        {
            relationship,
            source,
            navigationProperty = relationship,
            target,
            pairs = pairs.Select(p => new { source = p.Source, target = p.Target }).ToArray(),
        });

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "scripts", "seed-data")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found above the test output folder.");
    }

    private sealed class CountingCredential : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            return new AccessToken("token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    /// <summary>
    /// An in-memory Dataverse Web API: collection GET (with $filter on the key), POST create, $ref associate, collection-valued
    /// navigation GET, PATCH. It records every write as "POST set", "LINK relationship" or "PATCH set canvas".
    /// </summary>
    private sealed partial class InMemoryDataverse : HttpMessageHandler
    {
        private readonly Dictionary<string, Dictionary<string, Dictionary<string, object?>>> _tables = new(StringComparer.Ordinal);
        private readonly Dictionary<string, JsonElement> _bodies = new(StringComparer.Ordinal);
        private readonly HashSet<string> _links = new(StringComparer.Ordinal);

        public List<string> Writes { get; } = [];
        public int Requests { get; private set; }
        public string? FailPostTo { get; set; }

        public void Seed(string set, string primaryKey, string id, Dictionary<string, object?> values)
        {
            values[primaryKey] = id;
            values["statecode"] = 0;
            Table(set)[id] = values;
        }

        public Dictionary<string, object?>? Row(string set, string id) => Table(set).GetValueOrDefault(id);

        public JsonElement Body(string set, string id) => _bodies[$"{set}/{id}"];

        public string? Canvas(string id) => Row("sprk_analysisplaybooks", id)?.GetValueOrDefault("sprk_canvaslayoutjson") as string;

        private Dictionary<string, Dictionary<string, object?>> Table(string set)
        {
            if (!_tables.TryGetValue(set, out var table))
            {
                _tables[set] = table = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            }

            return table;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath)["/api/data/v9.2/".Length..];
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            if (request.Method == HttpMethod.Get && NavigationPath().Match(path) is { Success: true } nav)
            {
                var source = $"{nav.Groups["set"].Value}({nav.Groups["id"].Value})/{nav.Groups["nav"].Value}";
                var pk = Regex.Match(query, @"\$select=(\w+)").Groups[1].Value;
                var rows = _links.Where(l => l.StartsWith(source + "|", StringComparison.Ordinal))
                    .Select(l => new Dictionary<string, object?> { [pk] = l.Split('|')[1] });
                return Json(new { value = rows });
            }

            if (request.Method == HttpMethod.Get)
            {
                var filter = Regex.Match(query, @"\$filter=\w+ eq ([0-9a-f-]{36})");
                IEnumerable<Dictionary<string, object?>> rows = !filter.Success
                    ? Table(path).Values
                    : Table(path).TryGetValue(filter.Groups[1].Value, out var one) ? [one] : [];
                return Json(new { value = rows });
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/$ref", StringComparison.Ordinal))
            {
                var nav2 = NavigationPath().Match(path[..^"/$ref".Length]);
                var target = Regex.Match(JsonDocument.Parse(body!).RootElement.GetProperty("@odata.id").GetString()!, @"\(([0-9a-f-]{36})\)$").Groups[1].Value;
                _links.Add($"{nav2.Groups["set"].Value}({nav2.Groups["id"].Value})/{nav2.Groups["nav"].Value}|{target}");
                Writes.Add($"LINK {nav2.Groups["nav"].Value}");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Post)
            {
                if (FailPostTo == path)
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{\"error\":\"busy\"}") };
                }

                var element = JsonDocument.Parse(body!).RootElement.Clone();
                var id = element.EnumerateObject().First(p => p.Name.EndsWith("id", StringComparison.Ordinal) && !p.Name.Contains('@', StringComparison.Ordinal)).Value.GetString()!;
                var row = new Dictionary<string, object?> { ["statecode"] = 0 };
                foreach (var property in element.EnumerateObject().Where(p => !p.Name.Contains('@', StringComparison.Ordinal)))
                {
                    row[property.Name] = property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString(),
                        JsonValueKind.Number => property.Value.GetDecimal(),
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => null,
                    };
                }

                Table(path)[id] = row;
                _bodies[$"{path}/{id}"] = element;
                Writes.Add($"POST {path}");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Patch)
            {
                var key = Regex.Match(path, @"^(?<set>\w+)\((?<id>[0-9a-f-]{36})\)$");
                var row = Row(key.Groups["set"].Value, key.Groups["id"].Value)!;
                foreach (var property in JsonDocument.Parse(body!).RootElement.EnumerateObject())
                {
                    row[property.Name] = property.Value.GetString();
                }

                Writes.Add($"PATCH {key.Groups["set"].Value} canvas");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        private static HttpResponseMessage Json(object value)
            => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

        [GeneratedRegex(@"^(?<set>\w+)\((?<id>[0-9a-f-]{36})\)/(?<nav>\w+)$")]
        private static partial Regex NavigationPath();
    }
}
