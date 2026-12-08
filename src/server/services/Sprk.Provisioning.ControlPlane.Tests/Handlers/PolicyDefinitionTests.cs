// -----------------------------------------------------------------------------
// PolicyDefinitionTests.cs
//
// #2300: the three ontology policy definitions H12b seeds (scope "policies") and the lint that gates them.
//
//   - Lint (the port of scripts/Apply-DoLanePolicies.ps1 Test-Definition): the embedded definitions lint clean
//     (must-not-fire) and every rule fires on a definition that breaks it (must-fire).
//   - Kind lists: the C# KindRules / NextStepCodes equal the lists the script hard-codes (the script is parsed, so they cannot
//     drift). The parser has its own controls: a changed script text is reported.
//   - Embedded definitions are byte-equal to config/{do-lane,know-promotion,intake-approval}.policies.json (the csproj embeds
//     the repo files, not copies).
// -----------------------------------------------------------------------------

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed partial class PolicyDefinitionTests
{
    private const string DoLane = "do-lane.policies.json";
    private const string KnowPromotion = "know-promotion.policies.json";
    private const string IntakeApproval = "intake-approval.policies.json";

    // ======================= embedded definitions =======================

    [Fact]
    public void EmbeddedDefinitions_AreTheThreeFilesInApplyOrder_AndLintClean()
    {
        var definitions = PolicyDefinition.Embedded;

        definitions.Select(d => d.Source).Should().Equal(DoLane, KnowPromotion, IntakeApproval);
        definitions.Select(d => d.Kind).Should().Equal("do-lane-policies", "know-promotion-policies", "intake-approval-policies");
        definitions.Should().OnlyContain(d => d.Problems.Count == 0, "these files are what H12b writes to every stamp");
        definitions.Select(d => d.Policies.Count).Should().Equal(4, 2, 2);
        definitions[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET").Versions.Select(v => v.VersionNumber).Should().Equal(1, 2, 3);
        definitions[1].Policies.Single(p => p.Code == "POL-MATTER-NOBUDGET").CurrentVersion.Should().Be(3);
    }

    [Fact]
    public void ISS071_TheCommitBudgetPolicy_IsDevsRow_WithDevsIds_RuleAndDecisionPlan()
    {
        // spaarkedev1, 2026-12-05: sprk_policy 4d204810-61bf-f111-aaaf-0022482913fc and its current version 2.
        const string devRuleBody =
            "{\"type\":\"Existence\",\"subject\":\"sprk_matter\",\"when\":{},\"all\":[{\"exists\":\"sprk_communication\",\"path\":\"sprk_regardingmatter\"," +
            "\"filter\":{\"sprk_triagecategory\":[\"8b62dd84-1fbc-f111-aaaf-3833c5e9614d\",\"8d62dd84-1fbc-f111-aaaf-3833c5e9614d\"]," +
            "\"sprk_receiveddate\":{\">=\":\"now-30d\"},\"sprk_reviewoutcome\":{\"<>\":100000003}}},{\"notExists\":\"sprk_budgetrevision\"," +
            "\"path\":\"sprk_matter\",\"filter\":{\"sprk_revisedon\":{\">=\":\"now-30d\"}}}]}";

        var policy = PolicyDefinition.Embedded[1].Policies.Single(p => p.Code == "POL-COMMIT-BUDGET");

        policy.PolicyId.Should().Be(Guid.Parse("4d204810-61bf-f111-aaaf-0022482913fc"));
        (policy.Name, policy.Lane, policy.SubjectType, policy.WorkType, policy.Priority, policy.CountsTowardSuppression)
            .Should().Be(("Classified fee or scope change, with no budget revision since", "Decide", "Matter", "Approve or rebudget", 500, true));
        policy.Current.VersionId.Should().Be(Guid.Parse("e51906ea-62c2-f111-a05a-7c1e520a989f"));
        policy.Current.RuleBodyCompact.Should().Be(devRuleBody, "the stamp evaluates exactly dev's rule");
        policy.Current.DecisionPlanCompact.Should().Be("{\"actions\":[\"send-budget-inquiry\",\"revise-budget\",\"approve-variance\"],\"nextSteps\":[]}");

        // The rule names the two triage categories by id: both must be rows every stamp receives (ISS-039 seed).
        var seeded = ReferenceDataSet.Tables.Single(t => t.Table == "sprk_triagecategory").Rows.Select(r => r.Id).ToList();
        seeded.Should().Contain([Guid.Parse("8b62dd84-1fbc-f111-aaaf-3833c5e9614d"), Guid.Parse("8d62dd84-1fbc-f111-aaaf-3833c5e9614d")]);
    }

    [Theory]
    [InlineData(DoLane)]
    [InlineData(KnowPromotion)]
    [InlineData(IntakeApproval)]
    public void EmbeddedResource_IsByteEqualToTheRepoFile(string fileName)
    {
        var resourceName = PolicyDefinition.EmbeddedFiles.Single(f => f.FileName == fileName).ResourceName;
        using var stream = typeof(PolicyDefinition).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"embedded resource {resourceName} is missing");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var repoBytes = File.ReadAllBytes(Path.Combine(RepoRoot(), "config", fileName));

        BytesEqual(memory.ToArray(), repoBytes).Should().BeTrue("the csproj embeds the repo file, not a copy");
    }

    [Fact]
    public void BytesEqual_FiresOnOneChangedByte_AndOnALengthDifference()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepoRoot(), "config", DoLane));
        var changed = (byte[])bytes.Clone();
        changed[10] ^= 1;

        BytesEqual(bytes, changed).Should().BeFalse();
        BytesEqual(bytes, bytes[..^1]).Should().BeFalse();
        BytesEqual(bytes, (byte[])bytes.Clone()).Should().BeTrue();
    }

    // ======================= lint: must fire =======================

    public static TheoryData<string, string, string> MustFireCases() => new()
    {
        { DoLane, "version", "definition must have _version 1.0 and kind one of" },
        { DoLane, "kind", "definition must have _version 1.0 and kind one of" },
        { DoLane, "noPolicies", "policies must be a non-empty array" },
        { DoLane, "laneNotTheKinds", "POL-TASK-OVERDUE: lane must be Do (kind do-lane-policies)" },
        { KnowPromotion, "laneNotTheKinds", "POL-MATTER-NOBUDGET: lane must be Decide" },
        { DoLane, "policyIdNotGuid", "POL-TASK-OVERDUE: policyId is not a GUID" },
        { DoLane, "versionIdNotGuid", "POL-TASK-OVERDUE v1: versionId is not a GUID" },
        { DoLane, "duplicatePolicyId", "ids are not unique" },
        { DoLane, "policyIdEqualsVersionId", "ids are not unique" },
        { DoLane, "duplicateCode", "policy codes are not unique" },
        { DoLane, "shortName101", "shortName exceeds 100 characters" },
        { DoLane, "headline201", "shortHeadline exceeds 200 characters" },
        { DoLane, "proposedAction401", "proposedAction exceeds 400 characters" },
        { DoLane, "workTypeMissing", "POL-TASK-OVERDUE: workType is required (kind do-lane-policies)" },
        { KnowPromotion, "workTypeMissing", "workType is required (kind know-promotion-policies)" },
        { KnowPromotion, "duplicateVersionNumber", "version numbers must be present and unique" },
        { KnowPromotion, "currentVersionNotHighest", "currentVersion must be the highest version number" },
        { KnowPromotion, "currentVersionAbsent", "currentVersion 9 is not one of the versions" },
        { KnowPromotion, "inForceFromEqual", "v2 inForceFrom must be after v1 inForceFrom" },
        { KnowPromotion, "inForceFromBackwards", "v3 inForceFrom must be after v2 inForceFrom" },
        { DoLane, "inForceFromDateOnly", "inForceFrom must be an ISO UTC instant" },
        { DoLane, "inForceFromText", "inForceFrom must be an ISO UTC instant" },
        { DoLane, "ruleTypeMismatch", "ruleBody must be an object whose type equals ruleType" },
        { DoLane, "ruleBodyNotObject", "ruleBody must be an object whose type equals ruleType" },
        { DoLane, "finalDueDate", "a body must not read sprk_finalduedate (D-27)" },
        { DoLane, "finalDueDateNested", "a body must not read sprk_finalduedate (D-27)" },
        { DoLane, "templateToken", "messageTemplate must be literal (no tokens)" },
        { DoLane, "actionFromAnotherKind", "decision plan names 'approve-intake', not a Do-lane catalog code" },
        { KnowPromotion, "actionFromDoLane", "decision plan names 'reschedule', not a Decide-lane catalog code" },
        { DoLane, "nextStepUnknown", "decision plan Next step 'launch-rocket' is not a catalog Next-step code" },
        { IntakeApproval, "nextStepOnIntake", "decision plan Next step 'add-todo' is not a catalog Next-step code" },
        { DoLane, "noActions", "decision plan has no actions" },
        { DoLane, "planMissing", "decisionPlan must be an object" },
    };

    [Theory]
    [MemberData(nameof(MustFireCases))]
    public void Lint_FiresOnEachBrokenRule(string file, string mutation, string expectedProblem)
    {
        var root = Load(file);
        Mutate(root, mutation);

        var definition = PolicyDefinition.FromJson(file, root.ToJsonString());

        definition.Problems.Should().Contain(p => p.Contains(expectedProblem), $"mutation {mutation} must be reported");
        definition.Policies.Should().BeEmpty("entries are built only from a clean lint");
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("null")]
    public void FromJson_NeverThrows_AnUnreadableDefinitionIsALintProblem(string json)
    {
        var definition = PolicyDefinition.FromJson("x.json", json);

        definition.Problems.Should().ContainSingle();
        definition.Policies.Should().BeEmpty();
    }

    // ======================= lint: must not fire =======================

    public static TheoryData<string, string> MustNotFireCases() => new()
    {
        { IntakeApproval, "workTypeNullOnIntake" },
        { DoLane, "shortName100" },
        { DoLane, "headline200" },
        { DoLane, "proposedAction400" },
        { DoLane, "inForceFromOffset" },
        { DoLane, "inForceFromFractionalSeconds" },
        { DoLane, "singleBraceInTemplate" },
        { DoLane, "nextStepInList" },
        { KnowPromotion, "actionFromItsOwnList" },
        { DoLane, "idsInUpperCase" },
        { KnowPromotion, "versionsReversedInFile" },
    };

    [Theory]
    [MemberData(nameof(MustNotFireCases))]
    public void Lint_DoesNotFireOnTheEdgeJustInsideEachRule(string file, string mutation)
    {
        var root = Load(file);
        Mutate(root, mutation);

        var definition = PolicyDefinition.FromJson(file, root.ToJsonString());

        definition.Problems.Should().BeEmpty($"mutation {mutation} stays inside the rule");
        definition.Policies.Should().NotBeEmpty();
    }

    [Fact]
    public void NormalizeInstant_ReadsOffsetsAndIsStrictAboutShape()
    {
        PolicyDefinition.NormalizeInstant("2026-10-14T00:00:00Z").Should().Be("2026-10-14T00:00:00Z");
        PolicyDefinition.NormalizeInstant("2026-10-14T02:00:00+02:00").Should().Be("2026-10-14T00:00:00Z");
        PolicyDefinition.NormalizeInstant("2026-10-14T00:00:00.000Z").Should().Be("2026-10-14T00:00:00Z");
        PolicyDefinition.NormalizeInstant("2026-10-14").Should().BeNull();
        PolicyDefinition.NormalizeInstant("2026-10-14T00:00:00").Should().BeNull("no offset is not UTC");
        PolicyDefinition.NormalizeInstant(null).Should().BeNull();
    }

    // ======================= kind lists against the script =======================

    [Fact]
    public void KindLists_EqualTheListsTheScriptHardCodes()
        => ScriptListProblems(File.ReadAllText(ScriptPath())).Should().BeEmpty(
            "C# PolicyDefinition.KindRules / NextStepCodes and scripts/Apply-DoLanePolicies.ps1 $KindRules / $NextStepCodes must be one list");

    [Theory]
    [InlineData("'mark-complete', 'reschedule', 'reassign', 'send-reminder'", "'mark-complete', 'reschedule-x', 'reassign', 'send-reminder'")]
    [InlineData("'add-todo', 'create-event'", "'add-todo', 'create-event', 'extra-step'")]
    [InlineData("Lane = 'Do';", "Lane = 'Decide';")]
    [InlineData("'complete-triage'); AllowNoWorkType = $true", "'complete-triage')")]
    [InlineData("'know-promotion-policies' =", "'renamed-policies' =")]
    public void KindListParity_FiresWhenTheScriptChanges(string find, string replace)
    {
        var text = File.ReadAllText(ScriptPath());
        text.Should().Contain(find, "the control mutates a text the script really has");

        ScriptListProblems(text.Replace(find, replace, StringComparison.Ordinal)).Should().NotBeEmpty();
    }

    [Fact]
    public void KindListParity_ReportsAScriptWithoutTheLists()
        => ScriptListProblems("param()").Should().NotBeEmpty();

    /// <summary>Parses the script's $NextStepCodes and $KindRules and reports every difference from the C# lists.</summary>
    private static List<string> ScriptListProblems(string script)
    {
        var problems = new List<string>();
        var nextMatch = NextStepCodesPattern().Match(script);
        var kindsBlock = KindRulesPattern().Match(script);
        if (!nextMatch.Success || !kindsBlock.Success)
        {
            problems.Add("the script no longer declares $NextStepCodes and $KindRules in the expected shape");
            return problems;
        }

        var scriptNext = Quoted(nextMatch.Groups["items"].Value);
        if (!scriptNext.SequenceEqual(PolicyDefinition.NextStepCodes))
        {
            problems.Add($"NextStepCodes: script [{string.Join(", ", scriptNext)}] vs C# [{string.Join(", ", PolicyDefinition.NextStepCodes)}]");
        }

        var seen = new HashSet<string>();
        foreach (Match line in KindLinePattern().Matches(kindsBlock.Groups["body"].Value))
        {
            var kind = line.Groups["kind"].Value;
            seen.Add(kind);
            if (!PolicyDefinition.KindRules.TryGetValue(kind, out var rule))
            {
                problems.Add($"kind '{kind}' is in the script but not in C#");
                continue;
            }

            var fields = line.Groups["fields"].Value;
            var lane = LanePattern().Match(fields).Groups["lane"].Value;
            if (lane != rule.Lane)
            {
                problems.Add($"{kind}: lane script '{lane}' vs C# '{rule.Lane}'");
            }

            var nextSteps = NextStepsFieldPattern().Match(fields);
            var scriptSteps = !nextSteps.Success
                ? new List<string> { "<missing>" }
                : nextSteps.Groups["ref"].Success ? scriptNext : Quoted(nextSteps.Groups["items"].Value);
            if (!scriptSteps.SequenceEqual(rule.NextSteps))
            {
                problems.Add($"{kind}: NextSteps script [{string.Join(", ", scriptSteps)}] vs C# [{string.Join(", ", rule.NextSteps)}]");
            }

            var codes = Quoted(CodesPattern().Match(fields).Groups["items"].Value);
            if (!codes.SequenceEqual(rule.Codes))
            {
                problems.Add($"{kind}: Codes script [{string.Join(", ", codes)}] vs C# [{string.Join(", ", rule.Codes)}]");
            }

            if (fields.Contains("AllowNoWorkType = $true", StringComparison.Ordinal) != rule.AllowNoWorkType)
            {
                problems.Add($"{kind}: AllowNoWorkType differs");
            }
        }

        foreach (var kind in PolicyDefinition.KindRules.Keys.Where(k => !seen.Contains(k)))
        {
            problems.Add($"kind '{kind}' is in C# but not in the script");
        }

        return problems;
    }

    private static List<string> Quoted(string items) => QuotedItem().Matches(items).Select(m => m.Groups[1].Value).ToList();

    [GeneratedRegex(@"\$NextStepCodes\s*=\s*@\((?<items>[^)]*)\)")]
    private static partial Regex NextStepCodesPattern();

    [GeneratedRegex(@"\$KindRules\s*=\s*@\{(?<body>.*?)^\}", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex KindRulesPattern();

    [GeneratedRegex(@"^\s*'(?<kind>[a-z-]+)'\s*=\s*@\{(?<fields>.*)\}\s*$", RegexOptions.Multiline)]
    private static partial Regex KindLinePattern();

    [GeneratedRegex(@"Lane\s*=\s*'(?<lane>[A-Za-z]+)'")]
    private static partial Regex LanePattern();

    [GeneratedRegex(@"NextSteps\s*=\s*(?:(?<ref>\$NextStepCodes)|@\((?<items>[^)]*)\))")]
    private static partial Regex NextStepsFieldPattern();

    [GeneratedRegex(@"Codes\s*=\s*@\((?<items>[^)]*)\)")]
    private static partial Regex CodesPattern();

    [GeneratedRegex("'([^']*)'")]
    private static partial Regex QuotedItem();

    // ======================= helpers =======================

    private static bool BytesEqual(byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b);

    private static JsonObject Load(string file) => JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "config", file)))!.AsObject();

    private static JsonObject FirstPolicy(JsonObject root) => root["policies"]!.AsArray()[0]!.AsObject();

    private static JsonObject FirstVersion(JsonObject root) => FirstPolicy(root)["versions"]!.AsArray()[0]!.AsObject();

    private static JsonObject Version(JsonObject root, int index) => FirstPolicy(root)["versions"]!.AsArray()[index]!.AsObject();

    private static void Mutate(JsonObject root, string mutation)
    {
        var policy = FirstPolicy(root);
        var version = FirstVersion(root);
        switch (mutation)
        {
            case "version": root["_version"] = "2.0"; break;
            case "kind": root["kind"] = "grid"; break;
            case "noPolicies": root["policies"] = new JsonArray(); break;
            case "laneNotTheKinds": policy["lane"] = policy["lane"]!.GetValue<string>() == "Do" ? "Decide" : "Do"; break;
            case "policyIdNotGuid": policy["policyId"] = "00000000-0000-4000-8000-00000000610"; break;
            case "versionIdNotGuid": version["versionId"] = "not-a-guid"; break;
            case "duplicatePolicyId": root["policies"]!.AsArray()[1]!["policyId"] = policy["policyId"]!.GetValue<string>(); break;
            case "policyIdEqualsVersionId": policy["policyId"] = version["versionId"]!.GetValue<string>(); break;
            case "duplicateCode": root["policies"]!.AsArray()[1]!["code"] = policy["code"]!.GetValue<string>(); break;
            case "shortName101": policy["shortName"] = new string('n', 101); break;
            case "shortName100": policy["shortName"] = new string('n', 100); break;
            case "headline201": version["shortHeadline"] = new string('h', 201); break;
            case "headline200": version["shortHeadline"] = new string('h', 200); break;
            case "proposedAction401": version["proposedAction"] = new string('p', 401); break;
            case "proposedAction400": version["proposedAction"] = new string('p', 400); break;
            case "workTypeMissing": policy["workType"] = null; break;
            case "workTypeNullOnIntake": policy["workType"] = null; break;
            case "duplicateVersionNumber": Version(root, 1)["versionNumber"] = 1; break;
            case "currentVersionNotHighest": policy["currentVersion"] = 2; break;
            case "currentVersionAbsent": policy["currentVersion"] = 9; break;
            case "inForceFromEqual": Version(root, 1)["inForceFrom"] = Version(root, 0)["inForceFrom"]!.GetValue<string>(); break;
            case "inForceFromBackwards": Version(root, 2)["inForceFrom"] = "2026-10-01T00:00:00Z"; break;
            case "inForceFromDateOnly": version["inForceFrom"] = "2026-10-14"; break;
            case "inForceFromText": version["inForceFrom"] = "soon"; break;
            case "inForceFromOffset": version["inForceFrom"] = "2026-10-14T02:00:00+02:00"; break;
            case "inForceFromFractionalSeconds": version["inForceFrom"] = "2026-10-14T00:00:00.000Z"; break;
            case "ruleTypeMismatch": version["ruleType"] = "Threshold"; break;
            case "ruleBodyNotObject": version["ruleBody"] = "Existence"; break;
            case "finalDueDate": version["ruleBody"]!["sprk_finalduedate"] = "x"; break;
            case "finalDueDateNested": version["ruleBody"]!["when"] = new JsonObject { ["sprk_finalduedate"] = new JsonObject { ["lt"] = "today" } }; break;
            case "templateToken": version["messageTemplate"] = "Due {{sprk_duedate}}"; break;
            case "singleBraceInTemplate": version["messageTemplate"] = "Due {soon}"; break;
            case "actionFromAnotherKind": version["decisionPlan"]!["actions"] = new JsonArray("mark-complete", "approve-intake"); break;
            case "actionFromDoLane": Version(root, 2)["decisionPlan"]!["actions"] = new JsonArray("revise-budget", "reschedule"); break;
            case "actionFromItsOwnList": Version(root, 2)["decisionPlan"]!["actions"] = new JsonArray("send-budget-inquiry", "approve-variance"); break;
            case "nextStepUnknown": version["decisionPlan"]!["nextSteps"] = new JsonArray("launch-rocket"); break;
            case "nextStepOnIntake": version["decisionPlan"]!["nextSteps"] = new JsonArray("add-todo"); break;
            case "nextStepInList": version["decisionPlan"]!["nextSteps"] = new JsonArray("add-todo", "send-email"); break;
            case "noActions": version["decisionPlan"]!["actions"] = new JsonArray(); break;
            case "planMissing": version.Remove("decisionPlan"); break;
            case "idsInUpperCase": policy["policyId"] = policy["policyId"]!.GetValue<string>().ToUpperInvariant(); break;
            case "versionsReversedInFile":
                {
                    var versions = FirstPolicy(root)["versions"]!.AsArray();
                    var reversed = versions.Select(v => v!.DeepClone()).Reverse().ToList();
                    versions.Clear();
                    foreach (var item in reversed)
                    {
                        versions.Add(item);
                    }

                    break;
                }

            default: throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "config", DoLane)))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repo root not found above " + AppContext.BaseDirectory);
    }

    private static string ScriptPath() => Path.Combine(RepoRoot(), "scripts", "Apply-DoLanePolicies.ps1");
}
