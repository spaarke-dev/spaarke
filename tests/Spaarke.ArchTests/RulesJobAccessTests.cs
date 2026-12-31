using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spaarke.Rules.Runs;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Rules.Job;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// What the rules job may reach (spaarke-rules-engine-r1 piece 414b, D-DK-19). It will read restricted rights, so its identity gets exactly the
/// roles below, and its results are deleted on the owner's dates.
/// </summary>
public sealed class RulesJobAccessTests
{
    private const string Job = "Sprk.Rules.Job";

    [Fact(DisplayName = "414b: the rules job references neither the BFF nor a Dataverse library (ADR-052)")]
    public void TheJobReferencesNoBffAndNoDataverse()
    {
        var references = Assembly.Load("Sprk.Rules.Job").GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.Contains("Spaarke.Rules", references);
        Assert.DoesNotContain(references, n => n == "Sprk.Bff.Api" || n.Contains("Dataverse", StringComparison.Ordinal));

        // Nor through a library it references.
        var reached = AssemblyReferenceWalk.From(Job);
        Assert.Contains("Spaarke.Rules", reached.Keys);
        Assert.Empty(BffOrDataverse(reached));
    }

    private static List<string> BffOrDataverse(IReadOnlyDictionary<string, string> reached) =>
        AssemblyReferenceWalk.Problems(reached, n => n == "Sprk.Bff.Api" || n.Contains("Dataverse", StringComparison.Ordinal));

    [Fact(DisplayName = "414b control (must fire): a Dataverse library the job reaches through Spaarke.Rules.Data is reported with the way to it")]
    public void ADataverseLibraryBehindAnotherLibrary_IsReported()
    {
        var reached = AssemblyReferenceWalk.From(Job, name => name == Job
            ? [.. AssemblyReferenceWalk.ReferencesOf(name), RulesDataLibrary.Name]
            : AssemblyReferenceWalk.ReferencesOf(name));

        Assert.Contains($"{Job} → {RulesDataLibrary.Name} → Spaarke.Dataverse", BffOrDataverse(reached));
    }

    [Fact(DisplayName = "414b: the rules job is off by default, and the switch holds back all four of its deployments")]
    public void TheSwitchIsOff_AndHoldsBackEverything() => Assert.Empty(SwitchViolations(CustomerStampKeylessTemplateTests.CustomerTemplate()));

    [Fact(DisplayName = "414b: the rules job's modules make exactly these role assignments, to the job's own identity and the BFF's")]
    public void TheGrantsAreExactlyTheseSix() => Assert.Empty(AccessViolations(CustomerStampKeylessTemplateTests.CustomerTemplate()));

    [Fact(DisplayName = "414b: the switch and access checks fire on each widening (controls)")]
    public void TheChecksFire()
    {
        Assert.NotEmpty(SwitchViolations(Changed(t => t["parameters"]!["deployRulesJob"]!["defaultValue"] = true)));
        foreach (var deployment in Deployments)
        {
            Assert.NotEmpty(SwitchViolations(Changed(t => Deployment(t, deployment).Remove("condition"))));
        }

        Assert.NotEmpty(AccessViolations(Changed(t =>
            Inner(t, "rules-job-")["variables"]!["serviceBusDataReceiverRoleId"] = "090c5cfd-751d-490a-894a-3ce6f1109419"))); // Service Bus Data Owner
        Assert.NotEmpty(AccessViolations(Changed(t =>
        {
            var extra = Assignments(Inner(t, "rulesRunStorage-")).First().DeepClone().AsObject();
            extra["scope"] = "[resourceId('Microsoft.Storage/storageAccounts', parameters('storageAccountName'))]";
            Inner(t, "rulesRunStorage-")["resources"]!.AsArray().Add(extra);
        })));
        Assert.NotEmpty(AccessViolations(Changed(t =>
            Parameters(t, "rules-job-")["identityPrincipalId"] = Parameters(t, "rules-job-")["bffPrincipalId"]!.DeepClone())));
        Assert.NotEmpty(AccessViolations(Changed(t =>
            Parameters(t, "rulesStorage-")["userAssignedIdentityPrincipalId"] = Parameters(t, "rules-job-")["identityPrincipalId"]!.DeepClone())));
        Assert.NotEmpty(AccessViolations(Changed(t =>
            RunsRole(t)["dataActions"]!.AsArray().Add("Microsoft.Storage/storageAccounts/blobServices/containers/blobs/delete"))));
    }

    [Fact(DisplayName = "414b: runs are deleted 30 and 90 days after creation, soft delete included, in the folders the contract uses")]
    public void RunsAreDeletedOnTheOwnersDates()
    {
        var storage = Module("rules-run-storage.bicep");

        Assert.Contains("param previewRetentionDays int = 30", storage);
        Assert.Contains("param docketRetentionDays int = 90", storage);
        Assert.Contains("{ name: 'previews', days: previewRetentionDays - softDeleteDays }", storage);
        Assert.Contains("{ name: 'dockets', days: docketRetentionDays - softDeleteDays }", storage);
        Assert.Equal("previews", RulesRunContract.FolderOf(RulesRunContract.NoopKind));

        Assert.Single(Regex.Matches(storage, @"^\s*enabled: true\n\s*type: 'Lifecycle'$", RegexOptions.Multiline));
        Assert.Single(Regex.Matches(storage, @"delete: \{\n\s*daysAfterCreationGreaterThan: folder\.days\n"));

        // The one place the stamp sets the days: no override of the owner's numbers.
        var stamp = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "infrastructure", "bicep", "customer.bicep"));
        Assert.DoesNotContain("previewRetentionDays", stamp);
        Assert.DoesNotContain("docketRetentionDays", stamp);
        Assert.Contains("var rulesStorageSoftDeleteDays = 7", stamp);
        Assert.Contains("blobSoftDeleteRetentionDays: rulesStorageSoftDeleteDays", stamp);
        Assert.Contains("softDeleteDays: rulesStorageSoftDeleteDays", stamp);
    }

    [Fact(DisplayName = "414b: the job reads a request exactly as the BFF's JobSubmissionService writes a JobContract")]
    public void TheJobReadsTheBffsEnvelope()
    {
        var runId = Guid.NewGuid();
        var contract = new JobContract
        {
            JobType = RulesRunContract.RequestJobType,
            SubjectId = runId.ToString("D"),
            CorrelationId = "corr-1",
            IdempotencyKey = RulesRunContract.IdempotencyKey(runId),
            MaxAttempts = JobContract.MaxDeliveryCount,
            Payload = JsonSerializer.SerializeToDocument(
                new RulesRunRequestPayload { RunId = runId, Kind = RulesRunContract.NoopKind, ManifestSha256 = new string('a', 64) }),
        };

        // JobSubmissionService's options. The job refuses unknown fields, so a new JobContract property must be added to its envelope too.
        var body = JsonSerializer.SerializeToUtf8Bytes(contract, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var request = RunRequest.TryParse(body, out var refusal);

        Assert.Equal(string.Empty, refusal);
        Assert.Equal(runId, request!.RunId);
        Assert.Equal(JobContract.MaxDeliveryCount, RunProcessor.MaxDeliveryCount);
    }

    private static string Module(string name) =>
        File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "infrastructure", "bicep", "modules", name)).ReplaceLineEndings("\n");

    // ---- the compiled stamp template (customer.json) ----

    private static readonly string[] Deployments = ["uami-rules-job-", "rulesStorage-", "rulesRunStorage-", "rules-job-"];

    private const string Queue = "[resourceId('Microsoft.ServiceBus/namespaces/queues', parameters('serviceBusNamespaceName'), parameters('{0}'))]";
    private const string RunsContainer =
        "[resourceId('Microsoft.Storage/storageAccounts/blobServices/containers', parameters('storageAccountName'), 'default', parameters('containerName'))]";
    private const string RoleId = "[subscriptionResourceId('Microsoft.Authorization/roleDefinitions', {0})]";
    private const string RunsRoleName = "guid(resourceGroup().id, 'spaarke-rules-runs-blob-role')";
    private const string ServiceBusDataSender = "'69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'";
    private const string ServiceBusDataReceiver = "'4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0'";

    private static List<string> SwitchViolations(JsonNode template)
    {
        var violations = new List<string>();
        if (template["parameters"]!["deployRulesJob"]!["defaultValue"]!.ToJsonString() != "false")
        {
            violations.Add("deployRulesJob is not false by default");
        }

        violations.AddRange(Deployments
            .Where(d => Deployment(template, d)["condition"]?.GetValue<string>() != "[parameters('deployRulesJob')]")
            .Select(d => $"{d} does not depend on deployRulesJob"));
        return violations;
    }

    private static List<string> AccessViolations(JsonNode template)
    {
        var violations = new List<string>();
        void Expect(string what, IEnumerable<string> expected, IEnumerable<string> actual)
        {
            var (want, have) = (expected.Order(StringComparer.Ordinal).ToList(), actual.Order(StringComparer.Ordinal).ToList());
            if (!want.SequenceEqual(have, StringComparer.Ordinal))
            {
                violations.Add($"{what}: unexpected [{string.Join("; ", have.Except(want))}], missing [{string.Join("; ", want.Except(have))}], {have.Count} of {want.Count}");
            }
        }

        // Who gets what, where: every assignment in the two modules, whoever it is for.
        Expect(
            "role assignments of rules-job.bicep",
            [
                Grant(string.Format(Queue, "requestQueueName"), "identityPrincipalId", ServiceBusDataReceiver),
                Grant(string.Format(Queue, "completionQueueName"), "identityPrincipalId", ServiceBusDataSender),
                Grant(string.Format(Queue, "requestQueueName"), "bffPrincipalId", ServiceBusDataSender),
                Grant(string.Format(Queue, "completionQueueName"), "bffPrincipalId", ServiceBusDataReceiver),
            ],
            GrantsOf(Inner(template, "rules-job-")));
        Expect(
            "role assignments of rules-run-storage.bicep",
            [Grant(RunsContainer, "jobPrincipalId", RunsRoleName), Grant(RunsContainer, "bffPrincipalId", RunsRoleName)],
            GrantsOf(Inner(template, "rulesRunStorage-")));

        // The runs role: read, write and add on blobs, nothing on the account or the container.
        const string blobs = "Microsoft.Storage/storageAccounts/blobServices/containers/blobs/";
        Expect("data actions of the runs role", [blobs + "read", blobs + "write", blobs + "add/action"], RunsRole(template)["dataActions"]!.AsArray().Select(a => a!.GetValue<string>()));
        Expect("actions of the runs role", [], RunsRole(template)["actions"]!.AsArray().Select(a => a!.GetValue<string>()));

        // The shared storage module can grant too, but only to an identity it is given.
        Expect("containers passed to storage-account.bicep", [], Parameters(template, "rulesStorage-")["containers"]!["value"]!.AsArray().Select(c => c!.ToJsonString()));
        Expect("identities passed to storage-account.bicep", [], Parameters(template, "rulesStorage-").Select(p => p.Key).Where(k => k.Contains("dentity", StringComparison.Ordinal)));

        // Every identity value comes from the identity it is named for, and nothing else in the stamp uses the job's.
        Expect(
            "identity parameters",
            [
                "rules-job-.bffPrincipalId=uami-.principalId",
                "rules-job-.identityClientId=uami-rules-job-.clientId",
                "rules-job-.identityPrincipalId=uami-rules-job-.principalId",
                "rules-job-.identityResourceId=uami-rules-job-.id",
                "rulesRunStorage-.bffPrincipalId=uami-.principalId",
                "rulesRunStorage-.jobPrincipalId=uami-rules-job-.principalId",
            ],
            new[] { "rules-job-", "rulesRunStorage-" }.SelectMany(d => Parameters(template, d)
                .Where(p => p.Key.Contains("rincipalId", StringComparison.Ordinal) || p.Key.StartsWith("identity", StringComparison.Ordinal))
                .Select(p => $"{d}.{p.Key}={SourceOf(p.Value!["value"]!.GetValue<string>())}")));
        Expect(
            "deployments that use the job's identity",
            ["rules-job-", "rulesRunStorage-"],
            template["resources"]!.AsArray().OfType<JsonObject>()
                .Where(r => r["properties"]?["parameters"]?.ToString().Contains("uami-rules-job-", StringComparison.Ordinal) == true)
                .Select(r => Deployments.FirstOrDefault(d => IsDeployment(r, d)) ?? r["name"]!.ToString()));
        Expect(
            "identities the job runs as",
            ["[format('{0}', parameters('identityResourceId'))]"],
            CustomerStampKeylessTemplateTests.Resources(Inner(template, "rules-job-")).Select(r => r.Resource)
                .Where(r => r["type"]!.GetValue<string>() == "Microsoft.App/jobs")
                .SelectMany(r => r["identity"]!["userAssignedIdentities"]!.AsObject().Select(i => i.Key)));
        return violations;
    }

    private static string Grant(string scope, string principal, string role) => $"{scope} | [parameters('{principal}')] | {string.Format(RoleId, role)}";

    private static IEnumerable<string> GrantsOf(JsonObject module) => Assignments(module).Select(a =>
        $"{a["scope"]?.GetValue<string>() ?? "(whole resource group)"} | {a["properties"]!["principalId"]} | " +
        Regex.Replace(a["properties"]!["roleDefinitionId"]!.GetValue<string>(), @"variables\('(\w+)'\)", v => $"'{module["variables"]![v.Groups[1].Value]}'"));

    private static List<JsonObject> Assignments(JsonObject module) => CustomerStampKeylessTemplateTests.Resources(module)
        .Select(r => r.Resource)
        .Where(r => r["type"]!.GetValue<string>() == "Microsoft.Authorization/roleAssignments")
        .ToList();

    private static JsonObject RunsRole(JsonNode template) => Assert.Single(
        Assert.Single(CustomerStampKeylessTemplateTests.Resources(Inner(template, "rulesRunStorage-")).Select(r => r.Resource),
            r => r["type"]!.GetValue<string>() == "Microsoft.Authorization/roleDefinitions")["properties"]!["permissions"]!.AsArray())!.AsObject();

    /// <summary>The deployment and output a parameter value reads: <c>uami-.principalId</c>.</summary>
    private static string SourceOf(string expression)
    {
        var match = Regex.Match(expression, @"format\('([\w-]+-)\{0\}', variables\('baseName'\)\)\), '[\d-]+'\)\.outputs\.(\w+)\.value\]$");
        return match.Success ? $"{match.Groups[1].Value}.{match.Groups[2].Value}" : expression;
    }

    private static bool IsDeployment(JsonObject resource, string prefix) =>
        resource["name"]!.GetValue<string>() == $"[format('{prefix}{{0}}', variables('baseName'))]";

    private static JsonObject Deployment(JsonNode template, string prefix) =>
        Assert.Single(template["resources"]!.AsArray().OfType<JsonObject>(), r => IsDeployment(r, prefix));

    private static JsonObject Inner(JsonNode template, string prefix) => Deployment(template, prefix)["properties"]!["template"]!.AsObject();

    private static JsonObject Parameters(JsonNode template, string prefix) => Deployment(template, prefix)["properties"]!["parameters"]!.AsObject();

    private static JsonNode Changed(Action<JsonNode> change)
    {
        var template = CustomerStampKeylessTemplateTests.CustomerTemplate();
        change(template);
        return template;
    }
}
