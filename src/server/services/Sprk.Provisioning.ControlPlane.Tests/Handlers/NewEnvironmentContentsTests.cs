// -----------------------------------------------------------------------------
// NewEnvironmentContentsTests.cs
//
// Owner directive 2026-12-23: provisioning must state clearly what a new environment does and does not contain, and
// must never recreate the two retired client secrets. The one list is docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md
// section 6.0; these tests hold it equal to the code that builds an environment:
//   - customer vault: the entries the default (secret-free) catalog reader serves;
//   - platform vault: the Seed-PlatformKeyVault.ps1 plan, which prerequisite PRQ-E-09 must require exactly;
//   - Azure resources: the checked-in compile of customer.bicep, each with the switch that turns it on.
//
// Existing guards stay where they are: FileKvSecretManifestTests (omit rule), H3EntraAppRegHandlerTests (secret-free
// dispatch), ControlPlaneSecretFreeTemplateTests (control-plane template), Seed-PlatformKeyVault.Tests.ps1 (seeder run).
// None of them reads the guide or PRQ-E-09, which is how PRQ-E-09 came to demand secrets that must not be created.
// MAINTAIN-class structural fitness test (tests/CLAUDE.md).
// -----------------------------------------------------------------------------

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Handlers.KvSecretsPopulation;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class NewEnvironmentContentsTests
{
    private const string Guide = "docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md";

    /// <summary>Switches of customer.bicep that provisioning never turns on: the intake engine, the rules engine job
    /// (spaarke-rules-engine-r1 414b) and the data onboarding job (spaarke-data-onboarding-r1 047). If a run can deploy one, move it to the included list.</summary>
    private static readonly string[] SwitchesNeverTurnedOn = ["deployIntakeEngine", "deployRulesJob", "deployOnboardingJob"];
    private static readonly string[] RetiredSecrets = ["BFF-API-ClientSecret", "Dataverse-ClientSecret"];

    [Fact(DisplayName = "The guide's customer-vault list is exactly what provisioning writes")]
    public async Task CustomerVaultList_MatchesTheServedCatalog()
    {
        var served = await ServedSecretsAsync();

        GuideNames("customer-vault").Should().BeEquivalentTo(served,
            $"{Guide} section 6.0 must list every secret a new customer vault gets, and nothing else");
    }

    [Fact(DisplayName = "The guide's platform-vault list, the seeder and PRQ-E-09 name the same secrets")]
    public void PlatformVaultList_MatchesTheSeederAndThePrerequisite()
    {
        var seeded = SeededPlatformSecrets();

        GuideNames("platform-vault").Should().BeEquivalentTo(seeded);
        SecretsRequiredByPrqE09().Should().BeEquivalentTo(seeded,
            "a prerequisite that requires a secret the seeder does not create can never pass on a new environment");
    }

    [Fact(DisplayName = "The guide lists both retired client secrets as never included, and overlaps nothing it includes")]
    public async Task NotIncludedSecrets_CoverTheRetiredOnes_AndAreNotWritten()
    {
        var notIncluded = GuideNames("secrets-not-included");

        notIncluded.Should().Contain(RetiredSecrets);
        notIncluded.Should().Contain(FileKvSecretManifest.SecretFreeIdentityOmitTargets);
        notIncluded.Should().NotIntersectWith(await ServedSecretsAsync());
        notIncluded.Should().NotIntersectWith(SeededPlatformSecrets());
    }

    [Theory(DisplayName = "Neither retired client secret is written, seeded or required for a new environment")]
    [InlineData("BFF-API-ClientSecret")]
    [InlineData("Dataverse-ClientSecret")]
    public async Task RetiredClientSecret_IsNotPartOfANewEnvironment(string name)
    {
        (await ServedSecretsAsync()).Should().NotContain(name);
        SeededPlatformSecrets().Should().NotContain(name);
        ActivePrerequisites()
            .Where(p => p.Value.Contains(name, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Key)
            .Should().BeEmpty("no prerequisite may ask an operator for a secret that must not be created");
    }

    [Fact(DisplayName = "The guide's Azure resource list is exactly what customer.bicep deploys, with its switches")]
    public void AzureResourceList_MatchesTheCustomerTemplate()
    {
        var template = TemplateResources();

        GuideRows("azure-resources").Select(r => $"{Code(r[1])} | {Code(r[2])}").ToList().Should().BeEquivalentTo(
            template.Where(r => !SwitchesNeverTurnedOn.Contains(r.Switch)).Select(r => $"{r.Type} | {r.Switch}").ToList(),
            $"{Guide} section 6.0 must list every Azure resource type a new customer environment can get");
    }

    [Fact(DisplayName = "The intake engine, the rules engine job and the data onboarding job are listed as not included, and provisioning never turns them on")]
    public void JobsBehindASwitchThatStaysOff_AreNotPartOfANewEnvironment()
    {
        var template = TemplateResources();
        var notIncludedOnly = template.Where(r => SwitchesNeverTurnedOn.Contains(r.Switch)).Select(r => r.Type)
            .Except(template.Where(r => !SwitchesNeverTurnedOn.Contains(r.Switch)).Select(r => r.Type));
        var parameters = JsonNode.Parse(Read("infrastructure/bicep/customer.json"))!["parameters"]!;
        var runner = Read("src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/BicepInfraDeploy/ArmDeploymentRunner.cs");

        GuideNames("azure-not-included").Should().BeEquivalentTo(notIncludedOnly);
        foreach (var @switch in SwitchesNeverTurnedOn)
        {
            template.Should().Contain(r => r.Switch == @switch, "a switch that no longer exists must leave this list");
            ((bool)parameters[@switch]!["defaultValue"]!).Should().BeFalse($"{@switch} must be off unless someone sets it");
            runner.Should().NotContain(@switch, "if a run can deploy it, move it to the included list");
            Read(Guide).Should().Contain($"`{@switch}`", "section 6.0 names every switch that stays off");
        }
    }

    [Fact(DisplayName = "The provisioning skill sends the operator to the list")]
    public void ProvisioningSkill_PointsAtTheList() =>
        Read(".claude/skills/provision-environment/SKILL.md")
            .Should().Contain("SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md#60-what-a-new-environment-contains-and-does-not-contain");

    // ---------- the code side ----------

    private static async Task<IReadOnlyList<string>> ServedSecretsAsync()
    {
        var manifest = new FileKvSecretManifest(
            NullLogger<FileKvSecretManifest>.Instance, Options.Create(new KvSecretsPopulationOptions()));
        var result = await manifest.ReadAsync(CancellationToken.None);
        return result.Should().BeOfType<KvSecretManifestReadResult.Success>().Subject
            .Entries.Select(e => e.CanonicalName).ToList();
    }

    private static IReadOnlyList<string> SeededPlatformSecrets()
    {
        var plan = Regex.Match(Read("scripts/provisioning/Seed-PlatformKeyVault.ps1"),
            @"^\$secretPlan = @\((?<body>.*?)^\)", RegexOptions.Multiline | RegexOptions.Singleline);
        plan.Success.Should().BeTrue("the seeder declares its secrets in $secretPlan");
        var names = Regex.Matches(plan.Groups["body"].Value, @"^\s*Name\s*=\s*'([^']+)'", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToList();
        names.Should().NotBeEmpty();
        return names;
    }

    /// <summary>Prerequisite id → its check recipe, for every entry that is not retired.</summary>
    private static Dictionary<string, string> ActivePrerequisites()
    {
        var entries = Regex.Split(Read("scripts/provisioning-prereqs/prereqs.yaml"), @"^  - id: ", RegexOptions.Multiline)
            .Skip(1)
            .Where(e => !Regex.IsMatch(e, @"^    status: retired", RegexOptions.Multiline))
            .Select(e => (Id: e[..e.IndexOf('\n')].Trim(),
                Cli: Regex.Match(e, @"^      cli: (?<cli>.*?)^      expect:", RegexOptions.Multiline | RegexOptions.Singleline)))
            .ToList();
        entries.Should().NotBeEmpty();
        entries.Should().OnlyContain(e => e.Cli.Success, "every active prerequisite has a check recipe");
        return entries.ToDictionary(e => e.Id, e => e.Cli.Groups["cli"].Value);
    }

    private static IReadOnlyList<string> SecretsRequiredByPrqE09()
    {
        var loop = Regex.Match(ActivePrerequisites()["PRQ-E-09"], @"for s in (?<names>[^;]+); do");
        loop.Success.Should().BeTrue("PRQ-E-09 names the secrets it requires in its 'for s in ...; do' loop");
        return loop.Groups["names"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private sealed record TemplateResource(string Type, string Switch);

    /// <summary>
    /// Every top-level Azure resource type in customer.json with the parameter that switches it on. Role assignments,
    /// role definitions and diagnostic settings are wiring on those resources, not things an environment "contains".
    /// </summary>
    private static IReadOnlyList<TemplateResource> TemplateResources()
    {
        var found = new HashSet<TemplateResource>();
        Walk(JsonNode.Parse(Read("infrastructure/bicep/customer.json"))!["resources"]!, "always");
        found.Should().Contain(new TemplateResource("Microsoft.KeyVault/vaults", "always"));
        return found.ToList();

        void Walk(JsonNode resources, string inherited)
        {
            var items = resources is JsonObject byName ? byName.Select(p => p.Value!) : resources.AsArray().Select(r => r!);
            foreach (var resource in items)
            {
                if ((bool?)resource["existing"] == true) continue;
                var type = (string)resource["type"]!;
                var condition = (string?)resource["condition"] ?? string.Empty;
                var top = Regex.Match(condition, @"^\[parameters\('(signalrEnabled|deploy\w+)'\)\]$");
                var @switch = top.Success ? top.Groups[1].Value : inherited;

                if (type == "Microsoft.Resources/deployments")
                    Walk(resource["properties"]!["template"]!["resources"]!, @switch);
                else if (type.Count(c => c == '/') == 1
                    && !type.StartsWith("Microsoft.Authorization/", StringComparison.Ordinal)
                    && type != "Microsoft.Insights/diagnosticSettings")
                    found.Add(new TemplateResource(
                        type == "Microsoft.CognitiveServices/accounts" ? $"{type} ({(string)resource["kind"]!})" : type,
                        @switch));
            }
        }
    }

    // ---------- the guide side ----------

    private static IReadOnlyList<string> GuideNames(string block) => GuideRows(block).Select(r => Code(r[0])).ToList();

    /// <summary>The table rows between <c>&lt;!-- contents:{block} --&gt;</c> and <c>&lt;!-- /contents:{block} --&gt;</c>.</summary>
    private static IReadOnlyList<string[]> GuideRows(string block)
    {
        var match = Regex.Match(Read(Guide),
            $@"<!-- contents:{block} -->(?<body>.*?)<!-- /contents:{block} -->", RegexOptions.Singleline);
        match.Success.Should().BeTrue($"{Guide} section 6.0 must hold the '{block}' table");
        var rows = match.Groups["body"].Value.Split('\n')
            .Where(l => l.StartsWith('|'))
            .Skip(2) // header + separator
            .Select(l => l.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray())
            .ToList();
        rows.Should().NotBeEmpty();
        return rows;
    }

    /// <summary>The cell's single backticked value.</summary>
    private static string Code(string cell)
    {
        var match = Regex.Match(cell, "^`([^`]+)`$");
        match.Success.Should().BeTrue($"'{cell}' must be exactly one backticked name so it can be compared with the code");
        return match.Groups[1].Value;
    }

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot(), relativePath)).Replace("\r\n", "\n");

    private static string RepoRoot()
    {
        // A worktree's .git is a FILE; a regular checkout's is a directory (parity with ControlPlaneSecretFreeTemplateTests).
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var gitMarker = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(gitMarker) || File.Exists(gitMarker)) return dir.FullName;
        }
        throw new InvalidOperationException($"Could not locate the repo root walking up from '{AppContext.BaseDirectory}'.");
    }
}
