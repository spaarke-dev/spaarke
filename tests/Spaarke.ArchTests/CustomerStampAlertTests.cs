using System.Text.Json.Nodes;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Every Model 1 customer stamp mails its alerts to Spaarke (owner decision 2026-12-29). A rule that is gone, switched off or without an
/// action deploys without an error, and the only sign is an outage nobody hears about.
/// </summary>
/// <remarks>
/// Reads the checked-in compile of <c>customer.bicep</c>, like <see cref="CustomerStampKeylessTemplateTests"/>; regenerate it after an edit.
/// Removing an alert on purpose means removing it from <see cref="ExpectedRules"/> and from the table in
/// <c>docs/guides/MONITORING-AND-ALERTING-GUIDE.md</c>. MAINTAIN-class structural fitness test (<c>tests/CLAUDE.md</c>).
/// </remarks>
public sealed class CustomerStampAlertTests
{
    private const string OnlyWithAddresses = "[not(empty(parameters('alertEmailAddresses')))]";

    /// <summary>H2a sends the control plane's principal for Model 1 only, so this is "Spaarke for Model 1, nobody for Model 2".</summary>
    private const string DefaultAddressesStart = "[if(empty(parameters('controlPlaneUamiPrincipalId')), createArray(), createArray('";

    private static readonly string[] RuleTypes =
        ["Microsoft.Insights/metricAlerts", "Microsoft.Insights/scheduledQueryRules", "Microsoft.Insights/activityLogAlerts"];

    private static readonly string[] ExpectedRules =
    [
        "api-server-errors", "api-unhealthy", "api-unreachable", "azure-resource-unavailable", "azure-service-incident",
        "messages-failed", "ontology-evaluator-stalled", "ontology-writer-failures",
    ];

    [Fact(DisplayName = "A Model 1 customer stamp deploys every alert, switched on and mailing Spaarke")]
    public void TheStampMailsItsAlerts() => Assert.Empty(Violations(CustomerStampKeylessTemplateTests.CustomerTemplate()));

    [Fact(DisplayName = "The alert check fires on each way to silence a stamp (controls)")]
    public void TheCheckFires()
    {
        Fires(t => Alerts(t)["condition"] = "[parameters('signalrEnabled')]");
        Fires(t => t["parameters"]!["alertEmailAddresses"]!["defaultValue"] = new JsonArray());
        Fires(t => One(t, "actionGroups")["properties"]!["enabled"] = false);
        Fires(t => One(t, "actionGroups")["properties"]!["copy"] = null);
        Fires(t => One(t, "webtests")["properties"]!["Enabled"] = false);
        Fires(t => MetricRules(t).RemoveAt(0));

        var count = Resources(Alerts(CustomerStampKeylessTemplateTests.CustomerTemplate())).Count;
        for (var i = 0; i < count; i++)
        {
            var index = i;
            Fires(t => Resources(Alerts(t))[index]["condition"] = "[parameters('x')]");
            if (IsRule(Resources(Alerts(CustomerStampKeylessTemplateTests.CustomerTemplate()))[index]))
            {
                Fires(t => Resources(Alerts(t))[index]["properties"]!.AsObject().Remove("actions"));
                Fires(t => Resources(Alerts(t))[index]["properties"]!["enabled"] = false);
                Fires(t => Resources(Alerts(t))[index]["type"] = "Microsoft.Insights/other");
            }
        }
    }

    private static void Fires(Action<JsonNode> change)
    {
        var template = CustomerStampKeylessTemplateTests.CustomerTemplate();
        change(template);
        Assert.NotEmpty(Violations(template));
    }

    private static List<string> Violations(JsonNode template)
    {
        var violations = new List<string>();
        void Check(bool holds, string violation)
        {
            if (!holds)
            {
                violations.Add(violation);
            }
        }

        var alerts = Alerts(template);
        Check((string?)alerts["condition"] == OnlyWithAddresses, "the alerts depend on something other than having an address");
        Check(
            template["parameters"]!["alertEmailAddresses"]!["defaultValue"] is JsonValue addresses
                && addresses.ToString().StartsWith(DefaultAddressesStart, StringComparison.Ordinal),
            "a Model 1 stamp has no default address");

        var resources = Resources(alerts);
        violations.AddRange(resources.Where(r => r["condition"] is not null).Select(r => $"{r["name"]} has a condition of its own"));

        var group = One(template, "actionGroups")["properties"]!;
        Check(IsTrue(group["enabled"]), "the action group is off");
        Check(
            group["copy"]?[0] is { } copy && copy["name"]!.ToString() == "emailReceivers" && copy["count"]!.ToString() == "[length(parameters('emailAddresses'))]",
            "the action group mails nobody");
        Check(IsTrue(One(template, "webtests")["properties"]!["Enabled"]), "the test from outside is off");

        var rules = resources.Where(IsRule).ToList();
        violations.AddRange(rules
            .Where(r => r["properties"]!["actions"]?.ToJsonString().Contains("actionGroup", StringComparison.Ordinal) != true)
            .Select(r => $"{r["name"]} has no action group"));
        violations.AddRange(rules.Where(r => !IsTrue(r["properties"]!["enabled"])).Select(r => $"{r["name"]} is not enabled"));

        // A rule's name ends in its fixed part, except for the platform metric rules: one resource, named from the variable metricRules.
        var names = rules.Select(r => r["name"]!.ToString())
            .SelectMany(n => n.Contains("variables('metricRules')", StringComparison.Ordinal)
                ? MetricRules(template).Select(m => m!["name"]!.ToString())
                : ExpectedRules.Where(e => n.Contains($"-{e}'", StringComparison.Ordinal)))
            .Order(StringComparer.Ordinal);
        Check(names.SequenceEqual(ExpectedRules, StringComparer.Ordinal), $"the alert rules are not exactly {string.Join(", ", ExpectedRules)}");
        return violations;
    }

    private static bool IsTrue(JsonNode? value) => value?.ToJsonString() == "true";

    private static bool IsRule(JsonObject resource) => RuleTypes.Contains((string?)resource["type"]);

    private static JsonObject Alerts(JsonNode template) =>
        template["resources"]!.AsArray().Select(r => r!.AsObject())
            .Single(r => r["name"]!.ToString().Contains("customerAlerts-", StringComparison.Ordinal));

    private static JsonObject One(JsonNode template, string type) =>
        Resources(Alerts(template)).Single(r => (string?)r["type"] == $"Microsoft.Insights/{type}");

    private static JsonArray MetricRules(JsonNode template) =>
        Alerts(template)["properties"]!["template"]!["variables"]!["metricRules"]!.AsArray();

    /// <summary>The resources of a deployment, with the deployments inside it and their resources.</summary>
    private static List<JsonObject> Resources(JsonObject deployment) =>
        deployment["properties"]!["template"]!["resources"]!.AsArray().Select(r => r!.AsObject())
            .SelectMany(r => (string?)r["type"] == "Microsoft.Resources/deployments" ? Resources(r).Prepend(r) : [r])
            .ToList();
}
