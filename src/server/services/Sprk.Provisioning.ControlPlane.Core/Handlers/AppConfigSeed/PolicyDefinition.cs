// -----------------------------------------------------------------------------
// PolicyDefinition.cs
//
// #2300: the ontology policy definitions H12b seeds (scope "policies"): config/do-lane.policies.json,
// config/know-promotion.policies.json and config/intake-approval.policies.json, embedded at build time (one source of
// truth, the files scripts/Apply-DoLanePolicies.ps1 applies by hand today).
//
// This class is the C# port of that script's Test-Definition (the lint), without its live-column half: the option
// labels are checked against the live picklist metadata by DataverseWebApiPolicySeeder, which reads it. The lint:
//   _version 1.0 and a known kind; the kind's lane; GUID ids; unique ids and codes; text limits (shortName 100,
//   shortHeadline 200, proposedAction 400); workType required unless the kind allows none; version numbers present and
//   unique, currentVersion the highest; inForceFrom strictly increasing and an ISO instant; ruleBody an object whose type
//   equals ruleType; no sprk_finalduedate in a body (D-27); messageTemplate literal (no "{{"); every decision-plan action
//   in the kind's code list and every next step in the next-step list; at least one action.
//
// KIND RULES are hard-coded here exactly as the script hard-codes $KindRules / $NextStepCodes. Both copies are guarded:
// PolicyDefinitionTests.KindLists_EqualTheListsTheScriptHardCodes parses the script and fails when the two lists differ, so they cannot drift.
//
// PUBLIC AND STATIC ON PURPOSE: with PolicyComparison this is the HTTP-free reader of the definitions, shared by the H12b seeder and
// any read-only check built on it (a presence / in-sync probe reads the rows itself and judges them with PolicyComparison).
//
// A definition that does not parse or lint is a list of problems, never an exception (so a bad file is a Failed seed with a
// diagnostic, not a crashed handler). Entries are built only from a clean lint.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed;

/// <summary>What one definition kind allows: its lane, its decision-plan action codes and next steps (the script's $KindRules).</summary>
public sealed record PolicyKindRule(string Lane, IReadOnlyList<string> NextSteps, IReadOnlyList<string> Codes, bool AllowNoWorkType = false);

/// <summary>One version of a policy, immutable once published (FR-49).</summary>
public sealed record PolicyVersionEntry(
    Guid VersionId,
    int VersionNumber,
    string InForceFrom,
    string RuleType,
    JsonNode RuleBody,
    string ShortHeadline,
    string MessageTemplate,
    string ProposedAction,
    JsonNode DecisionPlan)
{
    /// <summary>The rule body as written to sprk_rulebody.</summary>
    internal string RuleBodyCompact => RuleBody.ToJsonString(PolicyDefinition.CompactOptions);

    /// <summary>The decision plan as written to sprk_decisionplan.</summary>
    internal string DecisionPlanCompact => DecisionPlan.ToJsonString(PolicyDefinition.CompactOptions);
}

/// <summary>One policy of a definition, with its versions.</summary>
public sealed record PolicyEntry(
    Guid PolicyId,
    string Code,
    string Name,
    string ShortName,
    string Lane,
    string SubjectType,
    string? WorkType,
    string Severity,
    int Priority,
    bool CountsTowardSuppression,
    int CurrentVersion,
    IReadOnlyList<PolicyVersionEntry> Versions)
{
    /// <summary>The version sprk_currentversion must point at.</summary>
    public PolicyVersionEntry Current => Versions.Single(v => v.VersionNumber == CurrentVersion);

    /// <summary>The version after <paramref name="version"/> when it has been superseded (its number is below the current version); else null.</summary>
    public PolicyVersionEntry? NextAfter(PolicyVersionEntry version)
        => version.VersionNumber >= CurrentVersion
            ? null
            : Versions.Where(v => v.VersionNumber > version.VersionNumber).OrderBy(v => v.VersionNumber).FirstOrDefault();

    /// <summary>Where <paramref name="version"/> must end: the next version's inForceFrom for a superseded one, null (no end) for the current one.</summary>
    public string? ExpectedInForceTo(PolicyVersionEntry version) => NextAfter(version)?.InForceFrom;
}

/// <summary>An ontology policy definition file: parsed, linted, and (when the lint is clean) its policies.</summary>
public sealed partial class PolicyDefinition
{
    public const int MaxHeadline = 200;
    public const int MaxProposedAction = 400;
    public const int MaxShortName = 100;

    /// <summary>The Next-step codes of the closed action catalog (the script's $NextStepCodes); the same set for every lane.</summary>
    public static readonly IReadOnlyList<string> NextStepCodes = ["add-todo", "create-event", "send-email", "assign-work"];

    /// <summary>
    /// Per definition kind: the lane and the plan codes the lint accepts (the script's $KindRules; the C# source of truth for the
    /// catalog is DecisionActionCatalog.cs, guarded by DecisionActionCatalogScriptListsTests for the script).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, PolicyKindRule> KindRules = new Dictionary<string, PolicyKindRule>(StringComparer.Ordinal)
    {
        ["do-lane-policies"] = new("Do", NextStepCodes,
            ["mark-complete", "reschedule", "reassign", "send-reminder", "extend-response-date", "record-the-response"]),
        ["know-promotion-policies"] = new("Decide", NextStepCodes,
            ["send-budget-inquiry", "revise-budget", "approve-variance", "assign-work", "assign-task"]),
        // The intake approval plan offers only its own actions and no Next steps, and its policies may leave workType empty
        // (the Console shows them under Other until an approval work type exists).
        ["intake-approval-policies"] = new("Decide", [],
            ["approve-intake", "reject-intake", "complete-triage"], AllowNoWorkType: true),
    };

    /// <summary>The embedded definitions, in apply order, as (file name, resource name).</summary>
    public static readonly IReadOnlyList<(string FileName, string ResourceName)> EmbeddedFiles =
    [
        ("do-lane.policies.json", ResourcePrefix + "do-lane.policies.json"),
        ("know-promotion.policies.json", ResourcePrefix + "know-promotion.policies.json"),
        ("intake-approval.policies.json", ResourcePrefix + "intake-approval.policies.json"),
    ];

    internal static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // the stored text matches what the script writes
    };

    private const string ResourcePrefix = "Sprk.Provisioning.ControlPlane.Handlers.AppConfigSeed.Policies.";

    private static readonly Lazy<IReadOnlyList<PolicyDefinition>> EmbeddedDefinitions = new(() =>
        EmbeddedFiles.Select(f => FromJson(f.FileName, ReadEmbedded(f.ResourceName))).ToList());

    private PolicyDefinition(string source, string kind, IReadOnlyList<PolicyEntry> policies, IReadOnlyList<string> problems)
    {
        Source = source;
        Kind = kind;
        Policies = policies;
        Problems = problems;
    }

    /// <summary>The file name, for diagnostics (config/{Source}).</summary>
    public string Source { get; }

    /// <summary>The definition kind (empty when the file does not carry a readable one).</summary>
    public string Kind { get; }

    /// <summary>The policies; empty unless <see cref="Problems"/> is empty.</summary>
    public IReadOnlyList<PolicyEntry> Policies { get; }

    /// <summary>Lint problems; empty means the definition may be written.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The three embedded definitions in apply order (throws if a resource is missing: a build defect).</summary>
    public static IReadOnlyList<PolicyDefinition> Embedded => EmbeddedDefinitions.Value;

    /// <summary>Parses and lints a definition. Never throws for bad content: an unparseable file is one lint problem.</summary>
    public static PolicyDefinition FromJson(string source, string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            return new PolicyDefinition(source, string.Empty, [], [$"the definition is not valid JSON ({ex.Message})"]);
        }

        if (root is not JsonObject definition)
        {
            return new PolicyDefinition(source, string.Empty, [], ["the definition must be a JSON object"]);
        }

        var problems = new List<string>();
        var kindText = Str(definition["kind"]);
        if (Str(definition["_version"]) != "1.0" || kindText is null || !KindRules.TryGetValue(kindText, out var rules))
        {
            problems.Add($"definition must have _version 1.0 and kind one of: {string.Join(", ", KindRules.Keys)}");
            return new PolicyDefinition(source, kindText ?? string.Empty, [], problems);
        }

        Lint(definition, rules, problems);
        var policies = problems.Count == 0 ? Build(definition) : [];
        return new PolicyDefinition(source, kindText, policies, problems);
    }

    /// <summary>
    /// An ISO 8601 instant normalised to <c>yyyy-MM-ddTHH:mm:ssZ</c> (the script's Get-Instant), or null when the text is not a
    /// date-time with a time part and an offset (so a date alone, or "tomorrow", is not an instant).
    /// </summary>
    public static string? NormalizeInstant(string? text)
    {
        if (text is null || !IsoInstant().IsMatch(text)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            return null;
        }

        return parsed.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    private static void Lint(JsonObject definition, PolicyKindRule rules, List<string> problems)
    {
        var ids = new List<string>();
        var codes = new List<string>();
        if (definition["policies"] is not JsonArray policies || policies.Count == 0)
        {
            problems.Add("policies must be a non-empty array");
            return;
        }

        for (var index = 0; index < policies.Count; index++)
        {
            if (policies[index] is not JsonObject p)
            {
                problems.Add($"policy #{index + 1} must be an object");
                continue;
            }

            var code = Str(p["code"]);
            var at = string.IsNullOrWhiteSpace(code) ? $"policy #{index + 1}" : code;
            if (string.IsNullOrWhiteSpace(code))
            {
                problems.Add($"{at}: code is required");
            }
            else
            {
                codes.Add(code);
            }

            var policyId = Str(p["policyId"]);
            if (policyId is null || !GuidText().IsMatch(policyId))
            {
                problems.Add($"{at}: policyId is not a GUID");
            }
            else
            {
                ids.Add(policyId.ToLowerInvariant());
            }

            if (string.IsNullOrWhiteSpace(Str(p["name"])))
            {
                problems.Add($"{at}: name is required");
            }

            var shortName = Str(p["shortName"]);
            if (string.IsNullOrWhiteSpace(shortName))
            {
                problems.Add($"{at}: shortName is required");
            }
            else if (shortName.Length > MaxShortName)
            {
                problems.Add($"{at}: shortName exceeds {MaxShortName} characters");
            }

            if (Str(p["lane"]) != rules.Lane)
            {
                problems.Add($"{at}: lane must be {rules.Lane} (kind {Str(definition["kind"])})");
            }

            if (string.IsNullOrWhiteSpace(Str(p["subjectType"])))
            {
                problems.Add($"{at}: subjectType is required");
            }

            if (p["workType"] is null)
            {
                if (!rules.AllowNoWorkType)
                {
                    problems.Add($"{at}: workType is required (kind {Str(definition["kind"])})");
                }
            }
            else if (string.IsNullOrWhiteSpace(Str(p["workType"])))
            {
                problems.Add($"{at}: workType must be a label or null");
            }

            if (string.IsNullOrWhiteSpace(Str(p["severity"])))
            {
                problems.Add($"{at}: severity is required");
            }

            if (Int(p["priority"]) is null)
            {
                problems.Add($"{at}: priority must be an integer");
            }

            if (Bool(p["countsTowardSuppression"]) is null)
            {
                problems.Add($"{at}: countsTowardSuppression must be true or false");
            }

            LintVersions(p, at, rules, ids, problems);
        }

        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
        {
            problems.Add("ids are not unique");
        }

        if (codes.Distinct(StringComparer.Ordinal).Count() != codes.Count)
        {
            problems.Add("policy codes are not unique");
        }
    }

    private static void LintVersions(JsonObject p, string at, PolicyKindRule rules, List<string> ids, List<string> problems)
    {
        var currentVersion = Int(p["currentVersion"]);
        if (currentVersion is null)
        {
            problems.Add($"{at}: currentVersion must be an integer");
        }

        if (p["versions"] is not JsonArray versions || versions.Count == 0)
        {
            problems.Add($"{at}: version numbers must be present and unique");
            return;
        }

        var numbers = versions.Select(v => v is JsonObject o ? Int(o["versionNumber"]) : null).ToList();
        if (numbers.Any(n => n is null) || numbers.Distinct().Count() != numbers.Count)
        {
            problems.Add($"{at}: version numbers must be present and unique");
        }
        else if (currentVersion is { } current)
        {
            if (!numbers.Contains(current))
            {
                problems.Add($"{at}: currentVersion {current} is not one of the versions");
            }
            else if (current != numbers.Max())
            {
                problems.Add($"{at}: currentVersion must be the highest version number (the seed advances to the newest version and ends the ones before it)");
            }
        }

        // Strictly increasing: an equal pair is refused too (the superseded version would end at the instant it began).
        if (numbers.All(n => n is not null))
        {
            var byNumber = versions.OfType<JsonObject>().OrderBy(v => Int(v["versionNumber"])).ToList();
            for (var i = 1; i < byNumber.Count; i++)
            {
                var previous = NormalizeInstant(Str(byNumber[i - 1]["inForceFrom"]));
                var next = NormalizeInstant(Str(byNumber[i]["inForceFrom"]));
                if (previous is not null && next is not null && string.CompareOrdinal(next, previous) <= 0)
                {
                    problems.Add($"{at}: v{Int(byNumber[i]["versionNumber"])} inForceFrom must be after v{Int(byNumber[i - 1]["versionNumber"])} inForceFrom");
                }
            }
        }

        foreach (var node in versions)
        {
            if (node is not JsonObject v)
            {
                problems.Add($"{at}: each version must be an object");
                continue;
            }

            var va = $"{at} v{Int(v["versionNumber"])}";
            var versionId = Str(v["versionId"]);
            if (versionId is null || !GuidText().IsMatch(versionId))
            {
                problems.Add($"{va}: versionId is not a GUID");
            }
            else
            {
                ids.Add(versionId.ToLowerInvariant());
            }

            var ruleType = Str(v["ruleType"]);
            if (string.IsNullOrWhiteSpace(ruleType))
            {
                problems.Add($"{va}: ruleType is required");
            }

            if (v["ruleBody"] is not JsonObject body || Str(body["type"]) != ruleType)
            {
                problems.Add($"{va}: ruleBody must be an object whose type equals ruleType");
            }
            else if (body.ToJsonString().Contains("sprk_finalduedate", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{va}: a body must not read sprk_finalduedate (D-27)");
            }

            var headline = Str(v["shortHeadline"]);
            if (string.IsNullOrWhiteSpace(headline))
            {
                problems.Add($"{va}: shortHeadline is required");
            }
            else if (headline.Length > MaxHeadline)
            {
                problems.Add($"{va}: shortHeadline exceeds {MaxHeadline} characters");
            }

            var proposed = Str(v["proposedAction"]);
            if (proposed is null)
            {
                problems.Add($"{va}: proposedAction is required");
            }
            else if (proposed.Length > MaxProposedAction)
            {
                problems.Add($"{va}: proposedAction exceeds {MaxProposedAction} characters");
            }

            var template = Str(v["messageTemplate"]);
            if (template is null)
            {
                problems.Add($"{va}: messageTemplate is required");
            }
            else if (template.Contains("{{", StringComparison.Ordinal))
            {
                problems.Add($"{va}: messageTemplate must be literal (no tokens)");
            }

            if (NormalizeInstant(Str(v["inForceFrom"])) is null)
            {
                problems.Add($"{va}: inForceFrom must be an ISO UTC instant");
            }

            LintPlan(v, va, rules, problems);
        }
    }

    private static void LintPlan(JsonObject v, string va, PolicyKindRule rules, List<string> problems)
    {
        if (v["decisionPlan"] is not JsonObject plan)
        {
            problems.Add($"{va}: decisionPlan must be an object");
            return;
        }

        var actions = Strings(plan["actions"]);
        foreach (var code in actions)
        {
            if (!rules.Codes.Contains(code, StringComparer.Ordinal))
            {
                problems.Add($"{va}: decision plan names '{code}', not a {rules.Lane}-lane catalog code");
            }
        }

        foreach (var code in Strings(plan["nextSteps"]))
        {
            if (!rules.NextSteps.Contains(code, StringComparer.Ordinal))
            {
                problems.Add($"{va}: decision plan Next step '{code}' is not a catalog Next-step code");
            }
        }

        if (actions.Count == 0)
        {
            problems.Add($"{va}: decision plan has no actions");
        }
    }

    /// <summary>Builds the entries of a definition whose lint is clean (every type is already checked).</summary>
    private static List<PolicyEntry> Build(JsonObject definition)
    {
        var entries = new List<PolicyEntry>();
        foreach (var p in definition["policies"]!.AsArray().Select(n => n!.AsObject()))
        {
            var versions = p["versions"]!.AsArray().Select(n => n!.AsObject()).Select(v => new PolicyVersionEntry(
                Guid.Parse(Str(v["versionId"])!),
                Int(v["versionNumber"])!.Value,
                NormalizeInstant(Str(v["inForceFrom"]))!,
                Str(v["ruleType"])!,
                v["ruleBody"]!.DeepClone(),
                Str(v["shortHeadline"])!,
                Str(v["messageTemplate"])!,
                Str(v["proposedAction"])!,
                v["decisionPlan"]!.DeepClone())).OrderBy(v => v.VersionNumber).ToList();
            entries.Add(new PolicyEntry(
                Guid.Parse(Str(p["policyId"])!),
                Str(p["code"])!,
                Str(p["name"])!,
                Str(p["shortName"])!,
                Str(p["lane"])!,
                Str(p["subjectType"])!,
                p["workType"] is null ? null : Str(p["workType"]),
                Str(p["severity"])!,
                Int(p["priority"])!.Value,
                Bool(p["countsTowardSuppression"])!.Value,
                Int(p["currentVersion"])!.Value,
                versions));
        }

        return entries;
    }

    private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static bool? Bool(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    /// <summary>The string items of an array; a missing array is empty, a non-string item is its JSON text (so the lint names it).</summary>
    private static List<string> Strings(JsonNode? node)
        => node is JsonArray array ? array.Select(n => Str(n) ?? n?.ToJsonString() ?? "null").ToList() : [];

    private static string ReadEmbedded(string resourceName)
    {
        using var stream = typeof(PolicyDefinition).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' is missing (Sprk.Provisioning.ControlPlane.Core.csproj).");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex("^[0-9a-f]{8}-([0-9a-f]{4}-){3}[0-9a-f]{12}$", RegexOptions.IgnoreCase)]
    private static partial Regex GuidText();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex IsoInstant();
}
