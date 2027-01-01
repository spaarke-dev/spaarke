using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;

/// <summary>Shared data of the task 403 event-outcome tests: a small catalog and stored engine rows.</summary>
internal static class EventOutcomeTestData
{
    internal const string RenewalTaskType = "TM.RENEWAL.S8S9";
    internal const string RenewalFiled = "US.TM.RENEWAL.FILED";
    internal const string RuleKey = "US-TM-RENEWAL";
    internal const string ContentHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    internal static CatalogSet Catalog() => Catalog(moreRenewalOutcomes: null);

    /// <summary>The same catalog with another declared outcome of the renewal Task type (task 405b: Abandoned).</summary>
    /// <param name="moreRenewalOutcomes">The outcome, as JSON.</param>
    /// <param name="completionAction">The Action a completed renewal Task records (task 408b-2: one the committed release plans Tasks for); null: none, and the type is a filing, because a renewal must have one.</param>
    internal static CatalogSet Catalog(string? moreRenewalOutcomes, string? completionAction = RenewalFiled)
    {
        var loaded = CatalogSet.Load([new CatalogSource("catalog/US-TM.json", """
            {
              "schemaVersion": "1.0",
              "catalogId": "US-TM",
              "assurance": "authored-draft",
              "actionTypes": [
                { "code": "US.TM.RENEWAL.FILED", "label": "Renewal filed", "kind": "completion", "scope": { "offices": ["US"], "ipTypes": ["TRADEMARK"] } }
              ],
              "taskTypes": [
                { "code": "TM.RENEWAL.S8S9", "label": "File renewal", "category": "renewal", "completionOutcomes": [
                  { "outcome": "Completed", "completionAction": "US.TM.RENEWAL.FILED" },
                  { "outcome": "NotApplicable" } ] },
                { "code": "PAT.REPORT.CLIENT", "label": "Report to client", "category": "report", "completionOutcomes": [{ "outcome": "Completed" }] }
              ],
              "referenceCodes": {
                "referenceRelease": "ip-ref-2027.1",
                "stages": [{ "code": "PENDING", "label": "Pending" }],
                "closedReasons": [{ "code": "EXPIRED", "label": "Expired" }]
              }
            }
            """.Replace(", \"completionAction\": \"US.TM.RENEWAL.FILED\"", completionAction is null ? string.Empty : $", \"completionAction\": \"{RenewalFiled}\"", StringComparison.Ordinal)
                .Replace("\"category\": \"renewal\"", completionAction is null ? "\"category\": \"filing\"" : "\"category\": \"renewal\"", StringComparison.Ordinal)
                .Replace("""{ "outcome": "NotApplicable" }""",
                moreRenewalOutcomes is null ? """{ "outcome": "NotApplicable" }""" : $$"""{ "outcome": "NotApplicable" }, {{moreRenewalOutcomes}}""", StringComparison.Ordinal).Replace(RenewalFiled, completionAction ?? RenewalFiled, StringComparison.Ordinal))]);
        return loaded.Value ?? throw new InvalidOperationException("The test catalog did not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString())));
    }

    /// <summary>A stored engine row (origin Engine and the four required stamps) with the given columns, sealed as the engine's create seals it (task 405h).</summary>
    internal static Entity EngineRow(Guid id, params (string Column, object? Value)[] columns)
    {
        var row = new Entity(EngineEventColumns.Table, id)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = RuleKey,
            [EngineEventColumns.RuleVersion] = "3",
            [EngineEventColumns.ReleaseId] = "2027.Q1-full-draft",
            [EngineEventColumns.ContentHash] = ContentHash,
        };
        foreach (var (column, value) in columns)
            row[column] = value;
        return row.Sealed();
    }
}
