using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The four-column playbook export's producer (specialist-legal-agents-contracts-r2 task 025, FR-22): the compiled profile for one practice and side becomes
/// <c>playbook.json</c> and <c>catalogue.json</c>, gated by the schema's rules before anything is staged. The golden file below is the exact text the
/// real renderer's <c>--check</c> was run over (task report).
/// </summary>
public sealed class PlaybookExportMapperTests
{
    private static AgentPosition Position(string topic, string side, string text, string source) =>
        new() { TopicId = topic, Side = side, Text = text, Source = source };

    /// <summary>Firm (term, governing law, an msa position, a receiving-side position) with a person layer that overrides the term.</summary>
    private static CompiledAgentProfile Compiled(bool person = true)
    {
        var firm = new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_export_playbook"],
            AllowedModelTiers = [AiModelTier.Fast, AiModelTier.Standard],
            DefaultModelTier = AiModelTier.Standard,
            Positions =
            [
                Position("nda.term", "mutual", "Two years from disclosure.", "firm"),
                Position("nda.governing-law", "mutual", "New York law.", "firm"),
                Position("msa.liability", "customer", "Cap at twelve months of fees.", "firm"),
                Position("nda.residuals", "disclosing", "No residuals clause.", "firm"),
            ],
        };
        var personLayer = new ProfileLayer
        {
            Kind = ProfileLayerKind.Person,
            Positions = [Position("nda.term", "mutual", "Three years from disclosure.", "person")],
        };

        var result = new AgentProfileCompiler().Compile(person ? [firm, personLayer] : [firm]);
        result.IsCompiled.Should().BeTrue();
        return result.Profile!;
    }

    private static string Text(byte[]? bytes) => Encoding.UTF8.GetString(bytes!);

    [Fact]
    public void Golden_NdaMutual_MapsToTheExactPlaybookAndCatalogue()
    {
        var profile = Compiled();
        var mapped = PlaybookExportMapper.Map(profile, "nda", "mutual");

        mapped.IsMapped.Should().BeTrue();
        mapped.TopicCount.Should().Be(2);
        const string topics = "[{\"id\":\"nda.term\",\"preferred\":\"Three years from disclosure.\",\"fallback\":null,\"escalate\":null,\"model_language\":null,\"rationale\":null,\"priority\":\"Medium\"},"
            + "{\"id\":\"nda.governing-law\",\"preferred\":\"New York law.\",\"fallback\":null,\"escalate\":null,\"model_language\":null,\"rationale\":null,\"priority\":\"Medium\"}]";
        const string catalogueTopics = "[{\"id\":\"nda.term\",\"title\":\"Term\"},{\"id\":\"nda.governing-law\",\"title\":\"Governing law\"}]";
        var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("mutual\n" + topics + "\n" + catalogueTopics)))[..12];
        Text(mapped.PlaybookJson).Should().Be(
            "{\"title\":\"NDA playbook - mutual\",\"meta\":{\"version\":\"" + version + "\",\"side\":\"mutual\",\"status\":\"Positions in force (layers: firm, person)\"},"
            + "\"topics\":" + topics + ",\"silent_topics\":[]}");
        Text(mapped.CatalogueJson).Should().Be("{\"topics\":" + catalogueTopics + "}");
    }

    [Theory]
    [InlineData("Prices fixed. Acceptable fallback: Increases capped at 5%.", "Prices fixed.", "Increases capped at 5%.")]
    [InlineData("Prices fixed.", "Prices fixed.", null)]
    [InlineData("Prices fixed. Acceptable fallback:", "Prices fixed. Acceptable fallback:", null)] // nothing after the label: the text stays whole
    [InlineData("Acceptable fallback: Increases capped at 5%.", "Acceptable fallback: Increases capped at 5%.", null)] // no position before it
    public void APositionsFallback_GoesToTheCompromiseColumn_NotTheInstructions(string text, string preferred, string? fallback)
    {
        var layer = new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_export_playbook"],
            AllowedModelTiers = [AiModelTier.Standard],
            DefaultModelTier = AiModelTier.Standard,
            Positions = [Position("msa.price-changes", "customer", text, "firm")],
        };

        var mapped = PlaybookExportMapper.Map(new AgentProfileCompiler().Compile([layer]).Profile!, "msa", "customer");

        mapped.IsMapped.Should().BeTrue();
        var topic = JsonNode.Parse(mapped.PlaybookJson!)!["topics"]!.AsArray().Should().ContainSingle().Subject!;
        topic["preferred"]!.GetValue<string>().Should().Be(preferred);
        topic["fallback"]?.GetValue<string>().Should().Be(fallback);
    }

    private static string VersionIn(PlaybookExportMapped mapped) =>
        JsonNode.Parse(mapped.PlaybookJson!)!["meta"]!["version"]!.GetValue<string>();

    [Fact]
    public void TheVersion_DescribesTheExport_NotTheProfile()
    {
        var first = PlaybookExportMapper.Map(Compiled(), "nda", "mutual");
        var again = PlaybookExportMapper.Map(Compiled(), "nda", "mutual");
        VersionIn(first).Should().MatchRegex("^[0-9a-f]{12}$").And.Be(VersionIn(again));

        // A profile change that touches no exported row (another practice's position) leaves the version alone.
        var firm = new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_export_playbook"],
            AllowedModelTiers = [AiModelTier.Fast, AiModelTier.Standard],
            DefaultModelTier = AiModelTier.Standard,
            Positions =
            [
                Position("nda.term", "mutual", "Two years from disclosure.", "firm"),
                Position("nda.governing-law", "mutual", "New York law.", "firm"),
                Position("msa.liability", "customer", "A different cap.", "firm"),
            ],
        };
        var person = new ProfileLayer { Kind = ProfileLayerKind.Person, Positions = [Position("nda.term", "mutual", "Three years from disclosure.", "person")] };
        var otherProfile = new AgentProfileCompiler().Compile([firm, person]).Profile!;
        otherProfile.VersionHash.Should().NotBe(Compiled().VersionHash);
        VersionIn(PlaybookExportMapper.Map(otherProfile, "nda", "mutual")).Should().Be(VersionIn(first));

        // A changed row or a changed title is a new version.
        VersionIn(PlaybookExportMapper.Map(Compiled(person: false), "nda", "mutual")).Should().NotBe(VersionIn(first));
        var titles = new Dictionary<string, string> { ["nda.term"] = "Term of agreement" };
        VersionIn(PlaybookExportMapper.Map(Compiled(), "nda", "mutual", titles)).Should().NotBe(VersionIn(first));
    }

    // ---- characters python-docx cannot write ----

    /// <summary>A compiled profile built directly (the compiler would refuse some of these texts), with one NDA position.</summary>
    private static CompiledAgentProfile Direct(string text) => new()
    {
        Positions = [Position("nda.term", "mutual", text, "firm")],
        GateFloor = GateRiskTier.Tier2a,
        AllowedTools = [],
        AllowedModelTiers = [AiModelTier.Fast],
        DefaultModelTier = AiModelTier.Fast,
        Layers = [ProfileLayerKind.Firm],
        VersionHash = "sha256:" + new string('a', 64),
    };

    [Theory]
    [InlineData('\uFFFE')]
    [InlineData('\uFFFF')]
    public void ANoncharacterInAPosition_ThroughTheCompiler_IsRefused(char bad)
    {
        // The compiler accepts these (they are not control characters), so this is a real path.
        var firm = new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_export_playbook"],
            AllowedModelTiers = [AiModelTier.Fast],
            DefaultModelTier = AiModelTier.Fast,
            Positions = [Position("nda.term", "mutual", "Two years" + bad + " from disclosure.", "firm")],
        };
        var compiled = new AgentProfileCompiler().Compile([firm]);
        compiled.IsCompiled.Should().BeTrue();

        var mapped = PlaybookExportMapper.Map(compiled.Profile!, "nda", "mutual");
        mapped.Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);
        mapped.PlaybookJson.Should().BeNull();
    }

    // A Fact, not a Theory: the test host's serialisation of theory data replaces an unpaired surrogate with U+FFFD, which would make the case pass for the wrong reason.
    [Fact]
    public void ALoneSurrogateInAPosition_ReachingMapDirectly_IsRefusedByTheTextCheck_NotByAnException()
    {
        var texts = new[] { new string(['a', (char)0xD800, 'b']), new string(['a', (char)0xDC00, 'b']), new string(['e', 'n', 'd', (char)0xD800]) };
        foreach (var text in texts)
        {
            text.Any(char.IsSurrogate).Should().BeTrue();
            var mapped = PlaybookExportMapper.Map(Direct(text), "nda", "mutual");
            mapped.Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);
            mapped.PlaybookJson.Should().BeNull();
        }
    }

    [Fact]
    public void APairedSurrogate_IsAccepted()
    {
        PlaybookExportMapper.Map(Direct("Two years \U0001F600 from disclosure."), "nda", "mutual").IsMapped.Should().BeTrue();
    }

    [Fact]
    public void ABadCharacterInATitle_IsRefusedAsACatalogueFault()
    {
        var titles = new Dictionary<string, string> { ["nda.term"] = "Te\uD800rm" };
        PlaybookExportMapper.Map(Direct("Two years."), "nda", "mutual", titles).Code.Should().Be(PlaybookExportCodes.CatalogueInvalid);
    }

    [Theory]
    [InlineData("\\uFFFE")]
    [InlineData("\\uFFFF")]
    public void ANoncharacterEscapeInJson_IsRefusedByTheGate(string escape) =>
        PlaybookExportMapper.Finish(Playbook("{\"id\":\"nda.term\",\"preferred\":\"a" + escape + "b\",\"priority\":\"High\"}"), GoodCatalogue)
            .Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);

    [Fact]
    public void TheGatesSideList_IsTheSchemasSideEnum()
    {
        var path = Path.Combine(FindRepoRoot(), "src", "accelerators", "core", "schemas", "legal-playbook.schema.json");
        var schemaSides = JsonNode.Parse(File.ReadAllText(path))!["properties"]!["meta"]!["properties"]!["side"]!["enum"]!
            .AsArray().Select(n => n!.GetValue<string>()).ToArray();

        schemaSides.Should().HaveCount(10);
        AgentProfileCompiler.Sides.Should().BeEquivalentTo(schemaSides);

        // And the gate itself accepts exactly those ten.
        foreach (var side in schemaSides)
        {
            PlaybookExportMapper.Finish(Playbook().Replace("\"side\":\"mutual\"", $"\"side\":\"{side}\"", StringComparison.Ordinal), GoodCatalogue)
                .IsMapped.Should().BeTrue(side);
        }

        PlaybookExportMapper.Finish(Playbook().Replace("\"side\":\"mutual\"", "\"side\":\"buyer\"", StringComparison.Ordinal), GoodCatalogue)
            .Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Spaarke.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("The repository root (Spaarke.sln) was not found above the test binaries.");
    }

    [Fact]
    public void AWorstCaseOfNonAsciiText_TwoHundredPositionsOf1500BmpCharacters_FitsTheBounds()
    {
        // CJK (U+4E00..) is outside ASCII but inside the BMP: the default encoder writes each as a 6-byte escape.
        var text = new string(Enumerable.Range(0, AgentProfileCompiler.MaxTextLength).Select(i => (char)('\u4E00' + (i % 100))).ToArray());
        var firm = new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_export_playbook"],
            AllowedModelTiers = [AiModelTier.Fast],
            DefaultModelTier = AiModelTier.Fast,
            Positions = Enumerable.Range(0, AgentProfileCompiler.MaxPositionsPerType).Select(i => Position($"nda.topic-{i}", "mutual", text, "firm")).ToList(),
        };
        var compiled = new AgentProfileCompiler().Compile([firm]);
        compiled.IsCompiled.Should().BeTrue();

        var mapped = PlaybookExportMapper.Map(compiled.Profile!, "nda", "mutual");
        mapped.IsMapped.Should().BeTrue();
        mapped.TopicCount.Should().Be(AgentProfileCompiler.MaxPositionsPerType);
        mapped.PlaybookJson!.Length.Should().BeLessThan((int)ContractEngineLimits.MaxExportPlaybookFileBytes);
        (mapped.PlaybookJson.Length + mapped.CatalogueJson!.Length).Should().BeLessThan((int)ContractEngineLimits.MaxExportPlaybookTotalInputBytes);
    }

    [Fact]
    public void TextOutsideTheBmp_CanBeRefusedAsTooLarge()
    {
        // 12 bytes per character as escapes: 200 positions of 1,500 such characters is about 3.6 MB, over the 2 MB file bound.
        var text = string.Concat(Enumerable.Repeat("\U00020000", AgentProfileCompiler.MaxTextLength));
        var firm = new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_export_playbook"],
            AllowedModelTiers = [AiModelTier.Fast],
            DefaultModelTier = AiModelTier.Fast,
            Positions = Enumerable.Range(0, AgentProfileCompiler.MaxPositionsPerType).Select(i => Position($"nda.topic-{i}", "mutual", text, "firm")).ToList(),
        };
        var compiled = new AgentProfileCompiler().Compile([firm]);
        compiled.IsCompiled.Should().BeTrue();

        PlaybookExportMapper.Map(compiled.Profile!, "nda", "mutual").Code.Should().Be(PlaybookExportCodes.TooLarge);
    }

    [Fact]
    public void ThePersonLayerOverride_IsWhatIsExported_NotTheFirmsText()
    {
        var withPerson = Text(PlaybookExportMapper.Map(Compiled(person: true), "nda", "mutual").PlaybookJson);
        withPerson.Should().Contain("Three years from disclosure.").And.NotContain("Two years from disclosure.").And.Contain("layers: firm, person");

        var firmOnly = Text(PlaybookExportMapper.Map(Compiled(person: false), "nda", "mutual").PlaybookJson);
        firmOnly.Should().Contain("Two years from disclosure.").And.NotContain("Three years").And.Contain("layers: firm)");
    }

    [Fact]
    public void OnlyThePracticeAndSideAskedFor_AreExported()
    {
        var disclosing = Text(PlaybookExportMapper.Map(Compiled(), "nda", "disclosing").PlaybookJson);
        disclosing.Should().Contain("No residuals clause.").And.NotContain("New York law.").And.NotContain("liability");

        var msa = PlaybookExportMapper.Map(Compiled(), "msa", "customer");
        msa.IsMapped.Should().BeTrue();
        Text(msa.PlaybookJson).Should().Contain("Master services agreement playbook - customer").And.Contain("Cap at twelve months of fees.").And.NotContain("nda.");
    }

    [Fact]
    public void ATitleLookup_IsUsed_WhenItHasOne()
    {
        var titles = new Dictionary<string, string> { ["nda.term"] = "Term of agreement", ["nda.governing-law"] = "  " };
        var catalogue = Text(PlaybookExportMapper.Map(Compiled(), "nda", "mutual", titles).CatalogueJson);
        catalogue.Should().Contain("\"title\":\"Term of agreement\"").And.Contain("\"title\":\"Governing law\"");
    }

    [Fact]
    public void NoProfile_AtTheEntryPoint_IsNoProfile_AndNothingIsMapped()
    {
        var refused = PlaybookExportMapper.Map(AgentProfileResolution.Refused(AgentProfileResolutionCodes.NoProfile, "no-firm-layer"), "nda", "mutual");
        refused.Code.Should().Be(AgentProfileResolutionCodes.NoProfile);
        refused.IsMapped.Should().BeFalse();
        refused.PlaybookJson.Should().BeNull();
        refused.CatalogueJson.Should().BeNull();

        PlaybookExportMapper.Map(AgentProfileResolution.Refused(AgentProfileResolutionCodes.CallerUnresolved, "x"), "nda", "mutual").Code
            .Should().Be(AgentProfileResolutionCodes.CallerUnresolved);

        PlaybookExportMapper.Map(new AgentProfileResolution { Profile = Compiled() }, "nda", "mutual").IsMapped.Should().BeTrue();
    }

    [Theory]
    [InlineData("xyz", "mutual", ContractReviewCodes.PracticeUnknown)]
    [InlineData(null, "mutual", ContractReviewCodes.PracticeUnknown)]
    [InlineData("nda", "buyer", ContractReviewCodes.InvalidInput)]
    [InlineData("nda", "", ContractReviewCodes.InvalidInput)]
    [InlineData("dpa", "controller", ContractReviewCodes.NoPositionsForType)]
    [InlineData("nda", "receiving", ContractReviewCodes.SideMismatch)]
    public void ARequestTheProfileCannotAnswer_IsRefusedWithTheReviewsCode(string? practice, string side, string code)
    {
        var mapped = PlaybookExportMapper.Map(Compiled(), practice, side);
        mapped.Code.Should().Be(code);
        mapped.PlaybookJson.Should().BeNull();
    }

    // ---- the producer gate: schema rules, line breaks, bounds ----

    private const string GoodCatalogue = "{\"topics\":[{\"id\":\"nda.term\",\"title\":\"Term\"}]}";

    private static string Playbook(string topicJson = "{\"id\":\"nda.term\",\"preferred\":\"Two years.\",\"priority\":\"High\"}", string extra = "")
        => "{\"title\":\"T\",\"meta\":{\"version\":\"1\",\"side\":\"mutual\"},\"topics\":[" + topicJson + "],\"silent_topics\":[]" + extra + "}";

    [Fact]
    public void AMinimalValidPlaybook_IsAccepted()
    {
        var finished = PlaybookExportMapper.Finish(Playbook(), GoodCatalogue);
        finished.IsMapped.Should().BeTrue();
        finished.TopicCount.Should().Be(1);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"title\":\"T\",\"meta\":{\"version\":\"1\",\"side\":\"mutual\"},\"silent_topics\":[]}")] // topics missing
    [InlineData("{\"title\":\"T\",\"meta\":{\"version\":\"1\",\"side\":\"mutual\"},\"topics\":[],\"silent_topics\":[]}")] // no rows
    [InlineData("{\"title\":\"T\",\"meta\":{\"version\":\"1\",\"side\":\"buyer\"},\"topics\":[{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\"}],\"silent_topics\":[]}")]
    [InlineData("{\"title\":\"T\",\"meta\":{\"side\":\"mutual\"},\"topics\":[{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\"}],\"silent_topics\":[]}")] // version missing
    [InlineData("{\"title\":\"T\",\"meta\":{\"version\":\"1\",\"side\":\"mutual\"},\"topics\":[{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\"}],\"silent_topics\":[],\"intro\":\"x\"}")] // closed members
    [InlineData("{\"title\":\"T\",\"meta\":{\"version\":\"1\",\"side\":\"mutual\",\"extra\":\"x\"},\"topics\":[{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\"}],\"silent_topics\":[]}")]
    public void AMalformedPlaybook_IsRefused_BeforeStaging(string playbook)
    {
        var finished = PlaybookExportMapper.Finish(playbook, GoodCatalogue);
        finished.Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);
        finished.PlaybookJson.Should().BeNull();
        finished.CatalogueJson.Should().BeNull();
    }

    [Theory]
    [InlineData("{\"id\":\"nda.term\",\"priority\":\"High\"}")] // preferred missing
    [InlineData("{\"id\":\"nda.term\",\"preferred\":null,\"priority\":\"High\"}")]
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"   \",\"priority\":\"High\"}")]
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"Urgent\"}")]
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"x\"}")] // priority missing
    [InlineData("{\"id\":\"NDA.term\",\"preferred\":\"x\",\"priority\":\"High\"}")]
    [InlineData("{\"id\":\"nda.term\\n\",\"preferred\":\"x\",\"priority\":\"High\"}")]
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\",\"intro\":\"x\"}")]
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\",\"fallback\":5}")]
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\",\"model_language_na\":false}")]
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"a\\u0001b\",\"priority\":\"High\"}")] // a control character python-docx cannot write
    [InlineData("{\"id\":\"nda.term\",\"preferred\":\"a\\ud800b\",\"priority\":\"High\"}")] // an unpaired surrogate ESCAPE: refused by the JSON parse (the text check is tested with ALoneSurrogateInAPosition_*)
    public void AMalformedTopic_IsRefused(string topic) =>
        PlaybookExportMapper.Finish(Playbook(topic), GoodCatalogue).Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);

    [Fact]
    public void ADuplicateTopicId_OrASilentTopicRepeatingATopic_IsRefused()
    {
        var topic = "{\"id\":\"nda.term\",\"preferred\":\"x\",\"priority\":\"High\"}";
        PlaybookExportMapper.Finish(Playbook(topic + "," + topic), GoodCatalogue).Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);

        var silentRepeats = Playbook().Replace("\"silent_topics\":[]", "\"silent_topics\":[\"nda.term\"]", StringComparison.Ordinal);
        PlaybookExportMapper.Finish(silentRepeats, GoodCatalogue).Code.Should().Be(PlaybookExportCodes.PlaybookInvalid);
    }

    [Fact]
    public void AllowedOptionalMembers_PassTheSchemaRules()
    {
        var topic = "{\"id\":\"nda.term\",\"preferred\":\"x\",\"fallback\":null,\"escalate\":\"y\",\"model_language\":\"z\",\"model_language_na\":true,\"rationale\":\"r\",\"priority\":\"Low\"}";
        var playbook = Playbook(topic).Replace("\"side\":\"mutual\"", "\"side\":\"mutual\",\"owner\":\"o\",\"effective\":\"e\",\"jurisdiction_default\":\"j\",\"status\":\"s\"", StringComparison.Ordinal)
            .Replace("\"silent_topics\":[]", "\"silent_topics\":[\"nda.other\"]", StringComparison.Ordinal);
        var finished = PlaybookExportMapper.Finish(playbook, GoodCatalogue);
        finished.IsMapped.Should().BeTrue();
        finished.TopicCount.Should().Be(2);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"topics\":[]}")]
    [InlineData("{\"topics\":[{\"id\":\"nda.term\"}]}")] // title missing
    [InlineData("{\"topics\":[{\"id\":\"nda.term\",\"title\":\"\"}]}")]
    [InlineData("{\"topics\":[{\"id\":\"nda term\",\"title\":\"T\"}]}")]
    [InlineData("{\"topics\":[{\"id\":\"nda.term\",\"title\":\"T\"},{\"id\":\"nda.term\",\"title\":\"U\"}]}")]
    [InlineData("{\"topics\":{\"id\":\"nda.term\",\"title\":\"T\"}}")]
    public void AMalformedCatalogue_IsRefused(string catalogue)
    {
        var finished = PlaybookExportMapper.Finish(Playbook(), catalogue);
        finished.Code.Should().Be(PlaybookExportCodes.CatalogueInvalid);
        finished.PlaybookJson.Should().BeNull();
    }

    [Fact]
    public void EveryLineBreakStyle_BecomesLf_InValuesAndTheyStayOut()
    {
        var topic = "{\"id\":\"nda.term\",\"preferred\":\"a\\r\\nb\\rc\\nd\",\"priority\":\"High\"}";
        var finished = PlaybookExportMapper.Finish(Playbook(topic), "{\"topics\":[{\"id\":\"nda.term\",\"title\":\"T\\r\\nU\"}]}");
        finished.IsMapped.Should().BeTrue();

        var topics = JsonNode.Parse(finished.PlaybookJson!)!["topics"]!.AsArray();
        topics[0]!["preferred"]!.GetValue<string>().Should().Be("a\nb\nc\nd");
        JsonNode.Parse(finished.CatalogueJson!)!["topics"]![0]!["title"]!.GetValue<string>().Should().Be("T\nU");
        Text(finished.PlaybookJson).Should().NotContain("\\r");
    }

    [Fact]
    public void TheStagingBounds_AreTheEngineContractsOwn_AndAreHeld()
    {
        // One file over its bound: refused, not staged.
        var big = new string('a', (int)ContractEngineLimits.MaxExportPlaybookFileBytes);
        PlaybookExportMapper.Finish(Playbook("{\"id\":\"nda.term\",\"preferred\":\"" + big + "\",\"priority\":\"High\"}"), GoodCatalogue)
            .Code.Should().Be(PlaybookExportCodes.TooLarge);
        PlaybookExportMapper.Finish(Playbook(), "{\"topics\":[{\"id\":\"nda.term\",\"title\":\"" + big + "\"}]}")
            .Code.Should().Be(PlaybookExportCodes.TooLarge);

        // Just under the per-file bound is fine.
        var fits = new string('a', (int)ContractEngineLimits.MaxExportPlaybookFileBytes - 1_000);
        PlaybookExportMapper.Finish(Playbook("{\"id\":\"nda.term\",\"preferred\":\"" + fits + "\",\"priority\":\"High\"}"), GoodCatalogue)
            .IsMapped.Should().BeTrue();
    }

    [Fact]
    public void AMappedProfileAtItsLargest_StaysInsideTheBounds()
    {
        // 200 positions of one type is the compiler's ceiling; each text at its 1500-character ceiling.
        var positions = Enumerable.Range(0, AgentProfileCompiler.MaxPositionsPerType)
            .Select(i => Position($"nda.topic-{i}", "mutual", new string('x', AgentProfileCompiler.MaxTextLength), "firm"))
            .ToList();
        var firm = new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_export_playbook"],
            AllowedModelTiers = [AiModelTier.Fast],
            DefaultModelTier = AiModelTier.Fast,
            Positions = positions,
        };
        var compiled = new AgentProfileCompiler().Compile([firm]);
        compiled.IsCompiled.Should().BeTrue();

        var mapped = PlaybookExportMapper.Map(compiled.Profile!, "nda", "mutual");
        mapped.IsMapped.Should().BeTrue();
        mapped.TopicCount.Should().Be(AgentProfileCompiler.MaxPositionsPerType);
        mapped.PlaybookJson!.Length.Should().BeLessThan((int)ContractEngineLimits.MaxExportPlaybookFileBytes);
    }
}
