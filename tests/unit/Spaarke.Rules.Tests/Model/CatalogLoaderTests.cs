using System.Globalization;
using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Task 102 (spec FR-06, FR-07, design 6.7): the Action and Task type catalog loads from the task-001 examples, a duplicate code is
/// a load error that names the code and where, and the rules the schema states between fields are enforced.
/// </summary>
public class CatalogLoaderTests
{
    private const string UsPat = "catalog.valid.us-pat.json";

    [Fact(DisplayName = "FR-06: the valid catalog example loads with its Action types, Task types and reference codes")]
    public void ValidCatalogLoads()
    {
        var result = CatalogLoader.Load(CatalogExampleFiles.Read(UsPat), UsPat);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Empty(result.Diagnostics);
        var catalog = result.Value!;
        Assert.Equal("US-PAT", catalog.CatalogId);
        Assert.Equal(ContentAssurance.AuthoredDraft, catalog.Assurance);
        Assert.Equal(6, catalog.ActionTypes.Count);
        Assert.Equal(3, catalog.TaskTypes.Count);

        var nonFinal = catalog.ActionTypes[0];
        Assert.Equal("US.PAT.OA.NONFINAL.MAILED", nonFinal.Code);
        Assert.Equal(CatalogActionKind.Office, nonFinal.Kind);
        Assert.Equal(["US"], nonFinal.Scope.Offices);
        Assert.Equal([ContentIpType.Patent], nonFinal.Scope.IpTypes);
        Assert.Equal(CatalogFactType.Date, nonFinal.FindFact("mailDate")!.Type);
        Assert.True(nonFinal.FindFact("mailDate")!.Required);
        Assert.False(nonFinal.FindFact("shortenedPeriod")!.Required);
        Assert.Null(nonFinal.FindFact("nope"));

        var granted = catalog.ActionTypes.Single(a => a.Kind == CatalogActionKind.Milestone);
        Assert.Equal("asset.dates.grant", granted.RecordsFact);

        var system = catalog.ActionTypes.Single(a => a.Kind == CatalogActionKind.System);
        Assert.Equal(5, system.Scope.IpTypes.Count);

        var respond = catalog.TaskTypes[0];
        Assert.Equal(CatalogTaskCategory.Response, respond.Category);
        Assert.Equal("US.PAT.OA.RESPONSE.FILED", respond.FindOutcome(ContentCompletionOutcome.Completed)!.CompletionActionCode);
        Assert.Equal("US.PAT.EXTENSION.FILED", respond.FindOutcome(ContentCompletionOutcome.Extended)!.CompletionActionCode);
        Assert.Null(respond.FindOutcome(ContentCompletionOutcome.Abandoned)!.CompletionActionCode);
        Assert.Null(respond.FindOutcome(ContentCompletionOutcome.Missed));

        Assert.Equal("ip-ref-2027.1", catalog.ReferenceCodes!.ReferenceRelease);
        Assert.Equal(["PENDING", "GRANTED"], catalog.ReferenceCodes.Stages.Select(s => s.Code));
        Assert.Equal(["ABANDONED", "EXPIRED"], catalog.ReferenceCodes.ClosedReasons.Select(s => s.Code));
    }

    [Fact(DisplayName = "FR-06: every valid catalog example loads")]
    public void EveryValidCatalogExampleLoads()
    {
        var names = CatalogExampleFiles.Names("catalog", "valid");

        Assert.NotEmpty(names);
        foreach (var name in names)
        {
            var result = CatalogLoader.Load(CatalogExampleFiles.Read(name), name);
            Assert.True(result.Succeeded, name + ": " + string.Join("; ", result.Diagnostics));
        }
    }

    [Fact(DisplayName = "FR-06: every invalid catalog example fails to load, with an error and no document")]
    public void EveryInvalidCatalogExampleFails()
    {
        var names = CatalogExampleFiles.Names("catalog", "invalid");

        Assert.Equal(4, names.Count);
        foreach (var name in names)
        {
            var result = CatalogLoader.Load(CatalogExampleFiles.Read(name), name);
            Assert.Null(result.Value);
            Assert.NotEmpty(result.Errors);
        }
    }

    [Theory(DisplayName = "FR-07: each invalid catalog example is rejected for its stated reason, at the stated place")]
    [InlineData("catalog.invalid.not-applicable-with-action.json", "CATALOG-OUTCOME-ACTION-FORBIDDEN", "/taskTypes/0/completionOutcomes/3")]
    [InlineData("catalog.invalid.maintenance-without-completion-action.json", "CATALOG-COMPLETION-ACTION-REQUIRED", "/taskTypes/1/completionOutcomes")]
    [InlineData("catalog.invalid.milestone-without-fact.json", "CATALOG-MILESTONE-FACT", "/actionTypes/3")]
    [InlineData("catalog.invalid.not-payable-on-a-response.json", "CATALOG-NOT-PAYABLE-CATEGORY", "/taskTypes/0/notPayableAction")]
    public void InvalidExampleIsRejectedForItsReason(string file, string id, string pointer)
    {
        var result = CatalogLoader.Load(CatalogExampleFiles.Read(file), file);

        var error = Assert.Single(result.Errors);
        Assert.Equal(id, error.Id);
        Assert.Equal(pointer, error.Pointer);
        Assert.Equal(file + "#" + pointer, error.Location);
    }

    [Fact(DisplayName = "Negative: a duplicate Action type code is a load error naming the code and both locations")]
    public void DuplicateActionTypeCodeIsAnErrorWithCodeAndLocation()
    {
        var json = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["actionTypes"]![1]!["code"] = "US.PAT.OA.NONFINAL.MAILED");

        var result = CatalogLoader.Load(json, "catalog/US-PAT.json");

        Assert.Null(result.Value);
        var error = Assert.Single(result.Errors);
        Assert.Equal("CATALOG-DUPLICATE-CODE", error.Id);
        Assert.Equal("US.PAT.OA.NONFINAL.MAILED", error.Code);
        Assert.Equal("/actionTypes/1/code", error.Pointer);
        Assert.Equal("catalog/US-PAT.json#/actionTypes/1/code", error.Location);
        Assert.Contains("/actionTypes/0/code", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Negative: a duplicate Task type code is a load error naming the code and location")]
    public void DuplicateTaskTypeCodeIsAnError()
    {
        var json = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["taskTypes"]![2]!["code"] = "PAT.RESP.OA");

        var result = CatalogLoader.Load(json);

        var error = Assert.Single(result.Errors);
        Assert.Equal("CATALOG-DUPLICATE-CODE", error.Id);
        Assert.Equal("PAT.RESP.OA", error.Code);
        Assert.Equal("/taskTypes/2/code", error.Pointer);
    }

    [Fact(DisplayName = "Design 6.7: codes are case-sensitive ordinal strings; a lower-case code is not a code")]
    public void CodesAreCaseSensitive()
    {
        var json = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["actionTypes"]![1]!["code"] = "us.pat.oa.response.filed");

        var result = CatalogLoader.Load(json);

        Assert.Null(result.Value);
        Assert.Contains(result.Errors, e => e.Id == "PATTERN" && e.Pointer == "/actionTypes/1/code");
    }

    [Fact(DisplayName = "FR-07: an outcome listed twice, and a Task type without Completed, are load errors")]
    public void OutcomeRules()
    {
        var twice = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["taskTypes"]![2]!["completionOutcomes"]![1]!["outcome"] = "Completed");
        var none = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["taskTypes"]![2]!["completionOutcomes"]![0]!["outcome"] = "Waived");

        var duplicate = Assert.Single(CatalogLoader.Load(twice).Errors);
        var missing = CatalogLoader.Load(none).Errors.ToList();

        Assert.Equal("CATALOG-DUPLICATE-OUTCOME", duplicate.Id);
        Assert.Equal("/taskTypes/2/completionOutcomes/1/outcome", duplicate.Pointer);
        Assert.Contains(missing, e => e.Id == "CATALOG-MISSING-COMPLETED" && e.Pointer == "/taskTypes/2/completionOutcomes");
    }

    // ── The Not payable Action of a Task type (task 405ad, rule 19) ──────────────────────────────────────────────────────

    private const string NotPayable = "US.PAT.MAINT_FEE.NOT_PAYABLE";

    /// <summary>The index of the maintenance fee Task type of the example. Its Completed records US.PAT.MAINT_FEE.PAID.</summary>
    private const int MaintenanceFee = 1;

    /// <summary>The example with notPayableAction <paramref name="code"/> on Task type <paramref name="task"/>, and what <paramref name="edit"/> adds.</summary>
    internal static string WithNotPayable(string code, int task = MaintenanceFee, Action<JsonObject>? edit = null) =>
        CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root =>
            {
                root["taskTypes"]![task]!["notPayableAction"] = code;
                edit?.Invoke(root);
            });

    [Fact(DisplayName = "405ad: notPayableAction is read; it is one of the Actions the Task type can record, and no outcome records it")]
    public void NotPayableAction_IsRead()
    {
        var result = CatalogLoader.Load(WithNotPayable(NotPayable));

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        var fee = result.Value!.TaskTypes[MaintenanceFee];
        Assert.Equal(NotPayable, fee.NotPayableActionCode);
        Assert.Equal(["US.PAT.MAINT_FEE.PAID", NotPayable], fee.RecordedActionCodes);
        Assert.DoesNotContain(fee.CompletionOutcomes, o => o.CompletionActionCode == NotPayable);
    }

    [Fact(DisplayName = "405ad: a Task type without notPayableAction is valid, and records what its outcomes record, each Action once")]
    public void NotPayableAction_LeftOut_IsValid()
    {
        var json = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["taskTypes"]![0]!["completionOutcomes"]![1]!["completionAction"] = "US.PAT.OA.RESPONSE.FILED");

        var result = CatalogLoader.Load(json);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.All(result.Value!.TaskTypes, t => Assert.Null(t.NotPayableActionCode));
        Assert.Equal(["US.PAT.MAINT_FEE.PAID"], result.Value.TaskTypes[MaintenanceFee].RecordedActionCodes);
        Assert.Equal(["US.PAT.OA.RESPONSE.FILED"], result.Value.TaskTypes[0].RecordedActionCodes);
    }

    [Theory(DisplayName = "405ad: notPayableAction is an Action type code")]
    [InlineData("\"fee not payable\"", "PATTERN")]
    [InlineData("true", "TYPE-MISMATCH")]
    public void NotPayableAction_OfAnotherShape_IsRefused(string value, string id)
    {
        var json = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["taskTypes"]![MaintenanceFee]!["notPayableAction"] = JsonNode.Parse(value));

        var error = Assert.Single(CatalogLoader.Load(json).Errors);

        Assert.Equal(id, error.Id);
        Assert.Equal("/taskTypes/1/notPayableAction", error.Pointer);
    }

    [Fact(DisplayName = "405ad: the Not payable Action is not the one Completed records")]
    public void NotPayableAction_SameAsPaid_IsRefused() => AssertSameAction(WithNotPayable("US.PAT.MAINT_FEE.PAID"), "Completed", "US.PAT.MAINT_FEE.PAID");

    [Fact(DisplayName = "405ad: the Not payable Action is not the one Abandoned records")]
    public void NotPayableAction_SameAsLapse_IsRefused()
    {
        const string lapse = "US.PAT.MAINT_FEE.LAPSE_INSTRUCTED";
        static void AddLapse(JsonObject root) =>
            root["taskTypes"]![MaintenanceFee]!["completionOutcomes"] = JsonNode.Parse(
                "[{ \"outcome\": \"Completed\", \"completionAction\": \"US.PAT.MAINT_FEE.PAID\" }, { \"outcome\": \"Abandoned\", \"completionAction\": \"" + lapse + "\" }]");

        AssertSameAction(WithNotPayable(lapse, edit: AddLapse), "Abandoned", lapse);
        Assert.True(CatalogLoader.Load(WithNotPayable(NotPayable, edit: AddLapse)).Succeeded);
    }

    [Theory(DisplayName = "405ad: the Not payable Action is not the one any other outcome records")]
    [InlineData("Extended")]
    [InlineData("Waived")]
    public void NotPayableAction_SameAsAnotherOutcome_IsRefused(string outcome)
    {
        const string other = "US.PAT.OA.RESPONSE.FILED";
        void AddOutcome(JsonObject root) =>
            root["taskTypes"]![MaintenanceFee]!["completionOutcomes"] = JsonNode.Parse(
                "[{ \"outcome\": \"Completed\", \"completionAction\": \"US.PAT.MAINT_FEE.PAID\" }, { \"outcome\": \"" + outcome + "\", \"completionAction\": \"" + other + "\" }]");

        AssertSameAction(WithNotPayable(other, edit: AddOutcome), outcome, other);
        Assert.True(CatalogLoader.Load(WithNotPayable(NotPayable, edit: AddOutcome)).Succeeded);
    }

    private static void AssertSameAction(string json, string outcome, string action)
    {
        var error = Assert.Single(CatalogLoader.Load(json).Errors);

        Assert.Equal("CATALOG-NOT-PAYABLE-ACTION", error.Id);
        Assert.Equal("/taskTypes/1/notPayableAction", error.Pointer);
        Assert.Equal(action, error.Code);
        Assert.Contains(outcome, error.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "405ad: notPayableAction is for a renewal, annuity or maintenance Task type only")]
    [InlineData("renewal", true)]
    [InlineData("annuity", true)]
    [InlineData("maintenance", true)]
    [InlineData("response", false)]
    [InlineData("filing", false)]
    [InlineData("fee", false)]
    [InlineData("report", false)]
    [InlineData("review", false)]
    [InlineData("watch", false)]
    [InlineData("decision", false)]
    [InlineData("other", false)]
    public void NotPayableAction_OnAnotherCategory_IsRefused(string category, bool allowed)
    {
        var errors = CatalogLoader.Load(WithNotPayable(NotPayable, edit: root => root["taskTypes"]![MaintenanceFee]!["category"] = category)).Errors.ToList();

        if (allowed)
        {
            Assert.Empty(errors);
            return;
        }

        var error = Assert.Single(errors);
        Assert.Equal("CATALOG-NOT-PAYABLE-CATEGORY", error.Id);
        Assert.Equal("/taskTypes/1/notPayableAction", error.Pointer);
        Assert.Equal("PAT.MAINT.FEE", error.Code);
    }

    [Fact(DisplayName = "405ad: Not applicable still records no completion Action, also on a Task type with a notPayableAction")]
    public void NotApplicableWithAnAction_IsStillRefused()
    {
        var json = WithNotPayable(NotPayable, edit: root => root["taskTypes"]![MaintenanceFee]!["completionOutcomes"]![2]!["completionAction"] = NotPayable);

        Assert.Equal(
            [("CATALOG-OUTCOME-ACTION-FORBIDDEN", "/taskTypes/1/completionOutcomes/2"), ("CATALOG-NOT-PAYABLE-ACTION", "/taskTypes/1/notPayableAction")],
            CatalogLoader.Load(json).Errors.Select(e => (e.Id, e.Pointer)));
    }

    [Fact(DisplayName = "FR-04: a non-milestone Action type may not declare recordsFact")]
    public void RecordsFactOnlyOnMilestones()
    {
        var json = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["actionTypes"]![0]!["recordsFact"] = "asset.dates.grant");

        var error = Assert.Single(CatalogLoader.Load(json).Errors);

        Assert.Equal("CATALOG-RECORDS-FACT", error.Id);
        Assert.Equal("/actionTypes/0/recordsFact", error.Pointer);
    }

    [Fact(DisplayName = "Negative: unknown property, unknown kind, bad schema version, bad date-like value and broken JSON each fail with a named diagnostic")]
    public void StructuralErrors()
    {
        var unknownProperty = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["actionTypes"]![0]!["colour"] = "red");
        var unknownKind = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["actionTypes"]![0]!["kind"] = "event");
        var version = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["schemaVersion"] = "2.0");
        var missing = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root.Remove("taskTypes"));

        Assert.Contains(CatalogLoader.Load(unknownProperty).Errors, e => e.Id == "UNKNOWN-PROPERTY" && e.Pointer == "/actionTypes/0/colour");
        Assert.Contains(CatalogLoader.Load(unknownKind).Errors, e => e.Id == "UNKNOWN-VALUE" && e.Pointer == "/actionTypes/0/kind");
        Assert.Contains(CatalogLoader.Load(version).Errors, e => e.Id == "SCHEMA-VERSION");
        Assert.Contains(CatalogLoader.Load(missing).Errors, e => e.Id == "REQUIRED-PROPERTY" && e.Pointer == "/taskTypes");
        Assert.Equal("JSON-SYNTAX", Assert.Single(CatalogLoader.Load("{ \"schemaVersion\": ").Errors).Id);
        Assert.Equal("JSON-SYNTAX", Assert.Single(CatalogLoader.Load(string.Empty).Errors).Id);
        Assert.Equal("TYPE-MISMATCH", Assert.Single(CatalogLoader.Load("[]").Errors).Id);
    }

    [Fact(DisplayName = "FR-06: a repeated property name in one object is an error, not 'last one wins'")]
    public void RepeatedPropertyIsAnError()
    {
        var json = CatalogExampleFiles.Read(UsPat).Replace("\"catalogId\": \"US-PAT\",", "\"catalogId\": \"US-PAT\", \"catalogId\": \"US-TM\",", StringComparison.Ordinal);

        Assert.Contains(CatalogLoader.Load(json).Errors, e => e.Id == "DUPLICATE-PROPERTY" && e.Pointer == "/catalogId");
    }

    [Fact(DisplayName = "NFR-01: loading is deterministic and does not depend on the thread culture")]
    public void LoadingIsDeterministicAcrossCultures()
    {
        var broken = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root =>
            {
                root["actionTypes"]![1]!["code"] = "US.PAT.OA.NONFINAL.MAILED";
                root["taskTypes"]![0]!["category"] = "bogus";
            });
        var valid = CatalogExampleFiles.Read(UsPat);

        var baseline = Snapshot(valid, broken);
        var original = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "tr-TR", "de-DE", "ar-SA", "th-TH" })
            {
                CultureInfo culture;
                try
                {
                    culture = CultureInfo.GetCultureInfo(name);
                }
                catch (CultureNotFoundException)
                {
                    continue;
                }

                CultureInfo.CurrentCulture = culture;
                Assert.Equal(baseline, Snapshot(valid, broken));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        static string Snapshot(string valid, string broken)
        {
            var good = CatalogLoader.Load(valid, "a");
            var bad = CatalogLoader.Load(broken, "b");
            return string.Join("\n", good.Value!.ActionTypes.Select(a => a.Code))
                + "\n" + string.Join("\n", bad.Diagnostics.Select(d => d.ToString()));
        }
    }

    [Fact(DisplayName = "Task 008: the domain value is not in the type names, and the trigger kind is an open set with only the Action type code implemented")]
    public void DomainStaysOutOfTypeNamesAndTriggerKindIsOpen()
    {
        var names = typeof(CatalogLoader).Assembly.GetTypes()
            .Where(t => t.Namespace == "Spaarke.Rules.Model" && (t.Name.StartsWith("Catalog", StringComparison.Ordinal) || t.Name.StartsWith("SignalMap", StringComparison.Ordinal)
                || t.Name.StartsWith("Parameters", StringComparison.Ordinal) || t.Name.StartsWith("Content", StringComparison.Ordinal)))
            .Select(t => t.Name)
            .ToList();
        Assert.NotEmpty(names);
        Assert.DoesNotContain(names, n => n.Contains("Docket", StringComparison.OrdinalIgnoreCase));

        Assert.True(CatalogTriggerKind.TryParse("actionTypeCode", out var kind));
        Assert.Equal(CatalogTriggerKind.ActionTypeCode, kind);
        Assert.True(kind.IsKnown);
        Assert.Null(CatalogTriggerKind.Diagnose("actionTypeCode", "f", "/x"));

        Assert.False(CatalogTriggerKind.TryParse("schedule", out _));
        Assert.Equal("TRIGGER-KIND-RESERVED", CatalogTriggerKind.Diagnose("schedule", "f", "/match/trigger")!.Id);
        Assert.Equal("TRIGGER-KIND-RESERVED", CatalogTriggerKind.Diagnose("recordEvent", "f", "/match/trigger")!.Id);
        Assert.Equal("TRIGGER-KIND-UNKNOWN", CatalogTriggerKind.Diagnose("ActionTypeCode", "f", "/match/trigger")!.Id);
        Assert.Equal("f#/match/trigger", CatalogTriggerKind.Diagnose("nope", "f", "/match/trigger")!.Location);

        var action = CatalogLoader.Load(CatalogExampleFiles.Read(UsPat)).Value!.ActionTypes[0];
        Assert.Equal(CatalogTriggerKind.ActionTypeCode, action.TriggerKind);
    }

    [Fact(DisplayName = "Schema names: every enum member of the content models has a distinct JSON spelling that round-trips")]
    public void EnumSpellingsRoundTrip()
    {
        RoundTrip<ContentAssurance>();
        RoundTrip<ContentIpType>();
        RoundTrip<ContentCompletionOutcome>();
        RoundTrip<CatalogActionKind>();
        RoundTrip<CatalogTaskCategory>();
        RoundTrip<SignalMapKind>();
        RoundTrip<SignalMapPrecedence>();
        RoundTrip<ParametersCycleFeeFactor>();

        Assert.Equal("UTILITY_MODEL", ContentEnumNames.ToSchemaName(ContentIpType.UtilityModel));
        Assert.False(ContentEnumNames.TryParse<ContentIpType>("patent", out _));
        Assert.False(ContentEnumNames.TryParse<ContentIpType>("0", out _));

        static void RoundTrip<T>()
            where T : struct, Enum
        {
            var all = Enum.GetValues<T>();
            Assert.Equal(all.Length, ContentEnumNames.AllNames<T>().Count);
            foreach (var value in all)
            {
                Assert.True(ContentEnumNames.TryParse<T>(ContentEnumNames.ToSchemaName(value), out var parsed));
                Assert.Equal(value, parsed);
            }
        }
    }
}

/// <summary>Task 102: cross-file catalog checks (codes unique across the release, completion Actions exist).</summary>
public class CatalogSetTests
{
    private const string UsPat = "catalog.valid.us-pat.json";

    [Fact(DisplayName = "FR-06: a release of two catalogs loads, and a Task type may record an Action defined in the other file")]
    public void TwoCatalogsLoadAndCrossReference()
    {
        // GENERIC holds the system Action and the response Action; US-PAT's Task type PAT.RESP.OA records that response Action.
        static bool IsShared(JsonNode? action) =>
            action!["kind"]!.GetValue<string>() == "system" || action["code"]!.GetValue<string>() == "US.PAT.OA.RESPONSE.FILED";

        var generic = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root =>
            {
                root["catalogId"] = "GENERIC";
                root["taskTypes"] = new JsonArray();
                root["actionTypes"] = new JsonArray(root["actionTypes"]!.AsArray().Where(IsShared).Select(a => a!.DeepClone()).ToArray());
            });
        var usPat = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["actionTypes"] = new JsonArray(root["actionTypes"]!.AsArray().Where(a => !IsShared(a)).Select(a => a!.DeepClone()).ToArray()));

        var alone = CatalogSet.Load([new CatalogSource("catalog/US-PAT.json", usPat)]);
        var result = CatalogSet.Load([new CatalogSource("catalog/GENERIC.json", generic), new CatalogSource("catalog/US-PAT.json", usPat)]);

        Assert.Null(alone.Value);
        Assert.Contains(alone.Errors, e => e.Id == "CATALOG-UNKNOWN-ACTION" && e.Code == "US.PAT.OA.RESPONSE.FILED");
        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        var set = result.Value!;
        Assert.Equal(2, set.Documents.Count);
        Assert.Equal("system", ContentEnumNames.ToSchemaName(set.FindActionType("SYS.TASK.MISSED")!.Kind));
        Assert.Equal("filing", ContentEnumNames.ToSchemaName(set.FindActionType("US.PAT.OA.RESPONSE.FILED")!.Kind));
        Assert.Equal("PAT.MAINT.FEE", set.FindTaskType("PAT.MAINT.FEE")!.Code);
        Assert.Null(set.FindActionType("sys.task.missed"));
        Assert.Null(set.FindActionType(null));
    }

    [Fact(DisplayName = "Negative: a code defined in two catalog files is a load error naming the code, the second location and the first")]
    public void DuplicateCodeAcrossFilesIsAnError()
    {
        var first = CatalogExampleFiles.Read(UsPat);
        var second = CatalogExampleFiles.Edit(
            first,
            root =>
            {
                root["catalogId"] = "US-TM";
                root["taskTypes"] = new JsonArray();
            });

        var result = CatalogSet.Load([new CatalogSource("catalog/US-PAT.json", first), new CatalogSource("catalog/US-TM.json", second)]);

        Assert.Null(result.Value);
        var duplicates = result.Errors.Where(e => e.Id == "CATALOG-DUPLICATE-CODE").ToList();
        Assert.Equal(6, duplicates.Count);
        var nonFinal = duplicates.Single(e => e.Code == "US.PAT.OA.NONFINAL.MAILED");
        Assert.Equal("catalog/US-TM.json#/actionTypes/0/code", nonFinal.Location);
        Assert.Contains("catalog/US-PAT.json#/actionTypes/0/code", nonFinal.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FR-07: a completion Action that no catalog of the release defines is a load error")]
    public void UnknownCompletionActionIsAnError()
    {
        var json = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["taskTypes"]![0]!["completionOutcomes"]![0]!["completionAction"] = "US.PAT.NOT.DEFINED");

        var result = CatalogSet.Load([new CatalogSource("catalog/US-PAT.json", json)]);

        Assert.Null(result.Value);
        var error = Assert.Single(result.Errors);
        Assert.Equal("CATALOG-UNKNOWN-ACTION", error.Id);
        Assert.Equal("US.PAT.NOT.DEFINED", error.Code);
        Assert.Equal("catalog/US-PAT.json#/taskTypes/0/completionOutcomes/0/completionAction", error.Location);
    }

    [Fact(DisplayName = "405ad: a notPayableAction that no catalog of the release defines is a load error; one that another file defines is not")]
    public void NotPayableAction_UnknownCode_IsRefused()
    {
        const string notPayable = "US.PAT.MAINT_FEE.NOT_PAYABLE";
        var usPat = new CatalogSource("catalog/US-PAT.json", CatalogLoaderTests.WithNotPayable(notPayable));
        var generic = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root =>
            {
                root["catalogId"] = "GENERIC";
                root["taskTypes"] = new JsonArray();
                var action = root["actionTypes"]!.AsArray().Single(a => a!["code"]!.GetValue<string>() == "US.PAT.MAINT_FEE.PAID")!.DeepClone();
                action["code"] = notPayable;
                root["actionTypes"] = new JsonArray(action);
            });

        var alone = CatalogSet.Load([usPat]);
        var both = CatalogSet.Load([usPat, new CatalogSource("catalog/GENERIC.json", generic)]);

        Assert.Null(alone.Value);
        var error = Assert.Single(alone.Errors);
        Assert.Equal("CATALOG-UNKNOWN-ACTION", error.Id);
        Assert.Equal(notPayable, error.Code);
        Assert.Equal("catalog/US-PAT.json#/taskTypes/1/notPayableAction", error.Location);
        Assert.True(both.Succeeded, string.Join("; ", both.Diagnostics));
        Assert.Equal(notPayable, both.Value!.FindTaskType("PAT.MAINT.FEE")!.NotPayableActionCode);
    }

    [Fact(DisplayName = "A file that does not load stops the cross-check, so its errors are not buried in noise")]
    public void BrokenFileStopsCrossCheck()
    {
        var result = CatalogSet.Load([new CatalogSource("a.json", CatalogExampleFiles.Read(UsPat)), new CatalogSource("b.json", "{")]);

        Assert.Null(result.Value);
        Assert.All(result.Errors, e => Assert.Equal("JSON-SYNTAX", e.Id));
    }
}
