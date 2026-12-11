using Xunit;

using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Tests.Canonical;
using Spaarke.Rules.Tests.Validation;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Tests.Analysis.Structural;

/// <summary>
/// Static analysis I (task 110, FR-06, FR-08): the structural, code and reference checks. The case table
/// (<see cref="StructuralCases"/>) carries a must-fire and a must-not-fire case for every check; the tests here match the check id
/// and the pointer, never the message.
/// </summary>
public sealed partial class StructuralChecksTests
{
    public static IEnumerable<object[]> FireRows() => StructuralCases.FireRows();

    public static IEnumerable<object[]> QuietRows() => StructuralCases.QuietRows();

    public static IEnumerable<object[]> ValidExamples() => RuleTestContent.ValidRuleExampleRows();

    [GeneratedRegex("^SA[0-9]{3}$")]
    private static partial Regex CheckIdPattern();

    private static string Describe(AnalysisReport report) =>
        report.Findings.Count == 0 ? "(no findings)" : string.Join(Environment.NewLine, report.Findings.Select(f => f.ToString()));

    private static IEnumerable<string> CheckIds(AnalysisReport report) => report.Findings.Select(f => f.CheckId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    // ── The case table ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "A must-fire case reports its check at its source, rule key and pointer, and no other check")]
    [MemberData(nameof(FireRows))]
    public void MustFireCaseReportsItsCheckAtItsPointer(string id)
    {
        var testCase = StructuralCases.ById[id];

        var report = testCase.Run();

        var where = testCase.Where;
        Assert.True(
            report.Of(testCase.CheckId).Any(f => f.Source == where.Source && f.RuleKey == where.RuleKey && f.Pointer == where.Pointer),
            "expected " + testCase.CheckId + " at " + where.Source + "#" + where.Pointer + " of rule '" + where.RuleKey + "'; got:" + Environment.NewLine + Describe(report));
        var expected = new[] { testCase.CheckId }.Concat(testCase.Also).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.True(expected.SequenceEqual(CheckIds(report)), "expected exactly the checks [" + string.Join(", ", expected) + "]; got:" + Environment.NewLine + Describe(report));
        Assert.All(report.Findings, f => Assert.Equal(AnalysisChecks.Find(f.CheckId)!.DefaultSeverity, f.Severity));
    }

    [Theory(DisplayName = "A must-not-fire case does not report its check, and nothing else beyond the expected neighbours")]
    [MemberData(nameof(QuietRows))]
    public void MustNotFireCaseIsQuiet(string id)
    {
        var testCase = StructuralCases.ById[id];

        var report = testCase.Run();

        Assert.False(report.Has(testCase.CheckId), testCase.CheckId + " must not fire here; got:" + Environment.NewLine + Describe(report));
        var expected = testCase.Also.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.True(expected.SequenceEqual(CheckIds(report)), "expected exactly the checks [" + string.Join(", ", expected) + "]; got:" + Environment.NewLine + Describe(report));
    }

    [Fact(DisplayName = "Every structural check has at least one must-fire and one must-not-fire case, and every case names a registered check")]
    public void EveryCheckHasBothKindsOfCase()
    {
        // The SA2xx family has its own table (Analysis/Deep/DeepCases.cs, task 111).
        foreach (var info in StructuralChecks.Info)
        {
            Assert.True(StructuralCases.All.Any(c => c.CheckId == info.Id && c.Fires), info.Id + " has no must-fire case");
            Assert.True(StructuralCases.All.Any(c => c.CheckId == info.Id && !c.Fires), info.Id + " has no must-not-fire case");
        }

        Assert.All(StructuralCases.All, c => Assert.NotNull(AnalysisChecks.Find(c.CheckId)));
        Assert.All(StructuralCases.All.SelectMany(c => c.Also), id => Assert.NotNull(AnalysisChecks.Find(id)));
        Assert.Equal(StructuralCases.All.Count, StructuralCases.ById.Count);
    }

    // ── The clean release ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A clean rule set gives an empty report at the load stage")]
    public void CleanReleaseGivesAnEmptyReportAtLoad()
    {
        var report = new ReleaseFixture().Run();

        Assert.True(report.IsClean, Describe(report));
        Assert.Empty(report.Findings);
        Assert.False(report.HasErrors);
        Assert.Empty(report.Errors);
        Assert.Empty(report.Warnings);
    }

    [Fact(DisplayName = "A clean rule set gives an empty report at the publish stage")]
    public void CleanReleaseGivesAnEmptyReportAtPublish()
    {
        var report = new ReleaseFixture { Stage = RuleValidationStage.Publish }.Run();

        Assert.True(report.IsClean, Describe(report));
    }

    [Theory(DisplayName = "A valid 001 rule example gives no structural finding when no reference data is supplied")]
    [MemberData(nameof(ValidExamples))]
    public void ValidExampleHasNoStructuralFinding(string file)
    {
        var rule = RuleJson.Parse(RuleTestContent.ReadExample(file));

        var report = StructuralChecks.Run(new AnalysisInput { Rules = [new AnalysisRuleFile(file, rule)] });

        Assert.True(report.IsClean, Describe(report));
    }

    [Fact(DisplayName = "No rules, no catalog and no signal maps give an empty report")]
    public void NothingGivesAnEmptyReport()
    {
        var report = StructuralChecks.Run(new AnalysisInput { Rules = [] });

        Assert.True(report.IsClean);
    }

    // ── The report ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A finding gives the check id, severity, rule key and pointer")]
    public void FindingGivesCheckSeverityRuleKeyAndPointer()
    {
        var fixture = new ReleaseFixture();
        JsonEdit.Set(fixture.Deadline, "/match/trigger", JsonEdit.Parse("\"US.PAT.NOPE\""));

        var finding = Assert.Single(fixture.Run().Findings);

        Assert.Equal(StructuralChecks.UnknownActionCode, finding.CheckId);
        Assert.Equal(AnalysisChecks.Find(StructuralChecks.UnknownActionCode)!.DefaultSeverity, finding.Severity);
        Assert.Equal(StructuralCases.DeadlineKey, finding.RuleKey);
        Assert.Equal("/match/trigger", finding.Pointer);
        Assert.Equal(ReleaseFixture.DeadlineFile, finding.Source);
        Assert.Equal("US.PAT.NOPE", finding.Value);
        Assert.False(string.IsNullOrWhiteSpace(finding.Message));
        Assert.Equal(ReleaseFixture.DeadlineFile + "#/match/trigger", finding.Location);
        Assert.Contains("[SA111]", finding.ToString(), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Errors and warnings are told apart, and HasErrors follows the errors")]
    public void ErrorsAndWarningsAreTold()
    {
        var fixture = new ReleaseFixture();
        fixture.AddAction("US.PAT.UNUSED");

        var warningOnly = fixture.Run();

        Assert.False(warningOnly.HasErrors);
        Assert.Equal(StructuralChecks.UnusedActionType, Assert.Single(warningOnly.Warnings).CheckId);
        Assert.Empty(warningOnly.Errors);

        JsonEdit.Set(fixture.Deadline, "/match/trigger", JsonEdit.Parse("\"US.PAT.NOPE\""));
        var both = fixture.Run();

        Assert.True(both.HasErrors);
        Assert.Equal(StructuralChecks.UnknownActionCode, Assert.Single(both.Errors).CheckId);
        Assert.Equal(StructuralChecks.UnusedActionType, Assert.Single(both.Warnings).CheckId);
    }

    [Fact(DisplayName = "Findings come out in the report's own order, whatever order they were found in")]
    public void FindingsAreInTheReportOrder()
    {
        var report = BrokenFixture().Run();

        Assert.True(report.Findings.Count > 5, Describe(report));
        for (var i = 1; i < report.Findings.Count; i++)
        {
            Assert.True(AnalysisReport.Order(report.Findings[i - 1], report.Findings[i]) <= 0, "out of order at " + i + ":" + Environment.NewLine + Describe(report));
        }
    }

    // ── The acceptance cases named by the task ───────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A signal-map entry pointing at an unknown Action code is reported, not ignored")]
    public void SignalMapEntryWithUnknownActionIsReported()
    {
        var clean = new ReleaseFixture().Run();
        var fixture = new ReleaseFixture();
        fixture.AddSignalEntry("US-PAT-0002", "CTFR", "US.PAT.NOPE");

        var report = fixture.Run();

        Assert.False(clean.Has(StructuralChecks.SignalMapUnknownActionType));
        var finding = Assert.Single(report.Findings);
        Assert.Equal(StructuralChecks.SignalMapUnknownActionType, finding.CheckId);
        Assert.Equal(ContentSeverity.Error, finding.Severity);
        Assert.Equal(ReleaseFixture.SignalMapFile, finding.Source);
        Assert.Equal("/entries/1/actionTypeCode", finding.Pointer);
        Assert.Equal("US.PAT.NOPE", finding.Value);
        Assert.True(report.HasErrors);
    }

    [Fact(DisplayName = "An unused catalog code is reported with its own check id, apart from the unknown-code ids")]
    public void UnusedCatalogCodesHaveTheirOwnCheckIds()
    {
        var fixture = new ReleaseFixture();
        fixture.AddAction("US.PAT.UNUSED");
        fixture.AddTask("PAT.UNUSED");

        var report = fixture.Run();

        var action = Assert.Single(report.Of(StructuralChecks.UnusedActionType));
        var task = Assert.Single(report.Of(StructuralChecks.UnusedTaskType));
        Assert.Equal("US.PAT.UNUSED", action.Value);
        Assert.Equal("PAT.UNUSED", task.Value);
        Assert.Equal(2, report.Findings.Count);
        Assert.NotEqual(StructuralChecks.UnusedActionType, StructuralChecks.UnknownActionCode);
        Assert.NotEqual(StructuralChecks.UnusedTaskType, StructuralChecks.UnknownTaskCode);
        Assert.Equal(4, new[] { StructuralChecks.UnusedActionType, StructuralChecks.UnusedTaskType, StructuralChecks.UnknownActionCode, StructuralChecks.UnknownTaskCode }.Distinct().Count());
    }

    [Fact(DisplayName = "Stage and closed-reason codes missing from the catalog's mirror of the reference release are reported (IP OQ-9)")]
    public void StageAndClosedReasonCodesAreCheckedAgainstTheCatalogMirror()
    {
        var fixture = new ReleaseFixture();
        JsonEdit.Set(fixture.Derivation, "/outcomes/0/value", JsonEdit.Parse("\"NOT_A_STAGE\""));
        JsonEdit.Append(
            fixture.Derivation,
            "/outcomes",
            JsonEdit.Parse("{ \"type\": \"UpdateField\", \"gate\": \"Confirm\", \"field\": \"asset.status.closedReasonCode\", \"valueKind\": \"code\", \"value\": \"NOT_A_REASON\" }"));

        var report = fixture.Run();

        Assert.Equal("NOT_A_STAGE", Assert.Single(report.Of(StructuralChecks.UnknownStageCode)).Value);
        Assert.Equal("NOT_A_REASON", Assert.Single(report.Of(StructuralChecks.UnknownClosedReasonCode)).Value);
        Assert.Equal(2, report.Findings.Count);
    }

    // ── Settings ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Overriding a check's severity changes only that check")]
    public void OverridingASeverityChangesOnlyThatCheck()
    {
        var fixture = BrokenFixture();
        var baseline = fixture.Run();
        fixture.Settings = AnalysisSettings.Create(
            [
                new KeyValuePair<string, ContentSeverity>(StructuralChecks.UnusedActionType, ContentSeverity.Error),
                new KeyValuePair<string, ContentSeverity>(StructuralChecks.UnknownActionCode, ContentSeverity.Warning),
            ]).Value!;

        var changed = fixture.Run();

        Assert.Contains(baseline.Findings, f => f.CheckId == StructuralChecks.UnusedActionType && f.Severity == ContentSeverity.Warning);
        Assert.Contains(baseline.Findings, f => f.CheckId == StructuralChecks.UnknownActionCode && f.Severity == ContentSeverity.Error);
        Assert.Contains(baseline.Findings, f => f.CheckId == StructuralChecks.UnusedTaskType && f.Severity == ContentSeverity.Warning);
        Assert.Equal(baseline.Findings.Select(Key), changed.Findings.Select(Key));
        for (var i = 0; i < baseline.Findings.Count; i++)
        {
            var expected = baseline.Findings[i].CheckId switch
            {
                StructuralChecks.UnusedActionType => ContentSeverity.Error,
                StructuralChecks.UnknownActionCode => ContentSeverity.Warning,
                _ => baseline.Findings[i].Severity,
            };
            Assert.Equal(expected, changed.Findings[i].Severity);
        }
    }

    [Fact(DisplayName = "An override leaves every other check at its registered default")]
    public void OverrideLeavesOtherChecksAtTheirDefaults()
    {
        var settings = AnalysisSettings.Create([new KeyValuePair<string, ContentSeverity>(StructuralChecks.NoClosurePath, ContentSeverity.Warning)]).Value!;

        Assert.Equal(ContentSeverity.Warning, settings.SeverityOf(StructuralChecks.NoClosurePath));
        foreach (var info in AnalysisChecks.All.Where(c => c.Id != StructuralChecks.NoClosurePath))
        {
            Assert.Equal(info.DefaultSeverity, settings.SeverityOf(info.Id));
        }

        var overrides = Assert.Single(settings.SeverityOverrides);
        Assert.Equal(StructuralChecks.NoClosurePath, overrides.Key);
        Assert.Empty(AnalysisSettings.Default.SeverityOverrides);
    }

    [Fact(DisplayName = "A severity override can turn an error into a warning and so clear HasErrors")]
    public void OverrideChangesHasErrors()
    {
        var fixture = new ReleaseFixture();
        JsonEdit.Set(fixture.Deadline, "/match/trigger", JsonEdit.Parse("\"US.PAT.NOPE\""));
        Assert.True(fixture.Run().HasErrors);

        fixture.Settings = AnalysisSettings.Create([new KeyValuePair<string, ContentSeverity>(StructuralChecks.UnknownActionCode, ContentSeverity.Warning)]).Value!;

        var report = fixture.Run();
        Assert.False(report.HasErrors);
        Assert.Single(report.Warnings);
    }

    [Theory(DisplayName = "An override naming no registered check is rejected, not ignored")]
    [InlineData("SA999")]
    [InlineData("sa113")]
    [InlineData("SA11")]
    [InlineData("RV050")]
    [InlineData("")]
    public void UnknownCheckIdInSettingsIsRejected(string checkId)
    {
        var result = AnalysisSettings.Create([new KeyValuePair<string, ContentSeverity>(checkId, ContentSeverity.Warning)]);

        Assert.Null(result.Value);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(AnalysisSettings.UnknownCheckId, diagnostic.Id);
        Assert.Equal(ContentSeverity.Error, diagnostic.Severity);
        Assert.Equal("/severityOverrides/" + checkId, diagnostic.Pointer);
        Assert.Equal(checkId, diagnostic.Code);
    }

    [Fact(DisplayName = "One unknown id among valid overrides rejects the whole settings, so no override is half-applied")]
    public void OneUnknownIdRejectsAllSettings()
    {
        var result = AnalysisSettings.Create(
            [
                new KeyValuePair<string, ContentSeverity>(StructuralChecks.UnusedActionType, ContentSeverity.Error),
                new KeyValuePair<string, ContentSeverity>("SA999", ContentSeverity.Error),
            ]);

        Assert.Null(result.Value);
        Assert.Equal("/severityOverrides/SA999", Assert.Single(result.Diagnostics).Pointer);
    }

    [Fact(DisplayName = "A check overridden twice is rejected")]
    public void DuplicateOverrideIsRejected()
    {
        var result = AnalysisSettings.Create(
            [
                new KeyValuePair<string, ContentSeverity>(StructuralChecks.UnusedActionType, ContentSeverity.Error),
                new KeyValuePair<string, ContentSeverity>(StructuralChecks.UnusedActionType, ContentSeverity.Warning),
            ]);

        Assert.Null(result.Value);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(AnalysisSettings.DuplicateOverride, diagnostic.Id);
        Assert.Equal("/severityOverrides/" + StructuralChecks.UnusedActionType, diagnostic.Pointer);
    }

    [Fact(DisplayName = "SeverityOf refuses an id that is not a registered check")]
    public void SeverityOfRefusesAnUnregisteredId() =>
        Assert.Throws<ArgumentException>(() => AnalysisSettings.Default.SeverityOf("SA999"));

    [Fact(DisplayName = "Creation-time date facts default to the filing and earliest priority dates, ordered, and can be replaced")]
    public void CreationTimeDateFactsDefaultAndReplace()
    {
        Assert.Equal(new[] { "asset.dates.earliestPriority", "asset.dates.filing" }, AnalysisSettings.Default.CreationTimeDateFacts);

        var replaced = AnalysisSettings.Create([], ["asset.dates.z", "asset.dates.a", "asset.dates.z"]).Value!;
        Assert.Equal(new[] { "asset.dates.a", "asset.dates.z" }, replaced.CreationTimeDateFacts);
    }

    // ── The registry ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Check ids are SAnnn, unique, in order, and each has a name, a summary and a severity")]
    public void RegistryIsWellFormed()
    {
        Assert.NotEmpty(AnalysisChecks.All);
        Assert.All(AnalysisChecks.All, info =>
        {
            Assert.Matches(CheckIdPattern(), info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Name), info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Summary), info.Id);
            Assert.True(Enum.IsDefined(info.DefaultSeverity), info.Id);
        });
        Assert.Equal(AnalysisChecks.All.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count(), AnalysisChecks.All.Count);
        Assert.Equal(AnalysisChecks.All.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count(), AnalysisChecks.All.Count);
        Assert.Equal(AnalysisChecks.All.Select(c => c.Id).Order(StringComparer.Ordinal), AnalysisChecks.All.Select(c => c.Id));
    }

    [Fact(DisplayName = "Every SAnnn constant of StructuralChecks is registered, and every registered id has a constant of the same name")]
    public void ConstantsAndRegistryAgree()
    {
        var constants = typeof(StructuralChecks)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);

        Assert.Equal(StructuralChecks.Info.Select(c => c.Id).Order(StringComparer.Ordinal), constants.Values.Order(StringComparer.Ordinal));
        Assert.All(StructuralChecks.Info, info => Assert.Equal(info.Id, constants[info.Name]));
    }

    [Fact(DisplayName = "A check that repeats a validator code names a code that exists, and no two checks name the same one")]
    public void ValidatorCodesExistAndAreNotShared()
    {
        var withCode = AnalysisChecks.All.Where(c => c.ValidatorCode is not null).ToList();

        Assert.NotEmpty(withCode);
        Assert.All(withCode, info => Assert.NotNull(DiagnosticCodes.Find(info.ValidatorCode!)));
        Assert.Equal(withCode.Count, withCode.Select(c => c.ValidatorCode).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact(DisplayName = "Find returns the registered check and null for anything else")]
    public void FindReturnsTheCheckOrNull()
    {
        Assert.Equal(StructuralChecks.NoClosurePath, AnalysisChecks.Find("SA128")!.Id);
        Assert.Null(AnalysisChecks.Find("SA999"));
        Assert.Null(AnalysisChecks.Find(null));
        Assert.Null(AnalysisChecks.Find("sa128"));
    }

    // ── Reference data ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "At publish, a missing catalog and a missing stage list are each a finding of their own")]
    public void PublishWithNoCatalogReportsWhatCouldNotRun()
    {
        var report = new ReleaseFixture { Stage = RuleValidationStage.Publish, OmitCatalog = true }.Run();

        Assert.Equal(new[] { "Stage", "catalog" }, report.Of(StructuralChecks.ReferenceDataUnavailable).Select(f => f.Value).Order(StringComparer.Ordinal));
        Assert.Equal(2, report.Findings.Count);
        Assert.All(report.Findings, f => Assert.Equal(ContentSeverity.Error, f.Severity));
    }

    [Fact(DisplayName = "At publish, each code list a used kind lacks is a finding naming the kind")]
    public void PublishWithNoCodeListsNamesTheKinds()
    {
        var report = new ReleaseFixture { Stage = RuleValidationStage.Publish, OmitIpLists = true }.Run();

        Assert.Equal(new[] { "Route", "Subtype" }, report.Of(StructuralChecks.ReferenceDataUnavailable).Select(f => f.Value).Order(StringComparer.Ordinal));
        Assert.Equal(2, report.Findings.Count);
    }

    [Fact(DisplayName = "A kind no rule uses needs no list, even at publish")]
    public void UnusedKindNeedsNoList()
    {
        var fixture = new ReleaseFixture { Stage = RuleValidationStage.Publish };
        fixture.IpLists.Remove(IpReferenceKind.FilingType);
        fixture.IpLists.Remove(IpReferenceKind.FilingKind);
        fixture.IpLists.Remove(IpReferenceKind.LinkType);

        Assert.True(fixture.Run().IsClean);
    }

    [Fact(DisplayName = "A supplied stage list takes precedence over the catalog's mirror, in both directions")]
    public void SuppliedListBeatsTheMirror()
    {
        var fixture = new ReleaseFixture();
        fixture.IpLists[IpReferenceKind.Stage] = ["GRANTED"];
        JsonEdit.Set(fixture.Derivation, "/outcomes/0/value", JsonEdit.Parse("\"PENDING\""));

        var report = fixture.Run();

        Assert.Equal("PENDING", Assert.Single(report.Of(StructuralChecks.UnknownStageCode)).Value);
    }

    [Fact(DisplayName = "IpReferenceCodes answers per kind, and a kind with no list is not the same as an empty list")]
    public void IpReferenceCodesAnswersPerKind()
    {
        var codes = new IpReferenceCodes(
            "ip-ref-test",
            new Dictionary<IpReferenceKind, IReadOnlyCollection<string>>
            {
                [IpReferenceKind.Stage] = ["PENDING"],
                [IpReferenceKind.Route] = [],
            });

        Assert.Equal("ip-ref-test", codes.Release);
        Assert.True(codes.Has(IpReferenceKind.Stage));
        Assert.True(codes.Has(IpReferenceKind.Route));
        Assert.False(codes.Has(IpReferenceKind.Subtype));
        Assert.True(codes.Contains(IpReferenceKind.Stage, "PENDING"));
        Assert.False(codes.Contains(IpReferenceKind.Stage, "pending"));
        Assert.False(codes.Contains(IpReferenceKind.Route, "NATIONAL"));
        Assert.False(codes.Contains(IpReferenceKind.Subtype, "UTILITY"));
    }

    // ── Determinism ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "The same input gives the same report, finding for finding")]
    public void SameInputGivesTheSameReport()
    {
        var fixture = BrokenFixture();

        var first = fixture.Run();
        var second = fixture.Run();

        Assert.True(first.Findings.Count > 5);
        Assert.Equal(first.Findings.Select(Describe1), second.Findings.Select(Describe1));
    }

    [Fact(DisplayName = "The order of the rule files does not change the report")]
    public void RuleOrderDoesNotChangeTheReport()
    {
        var input = BrokenFixture().Build();
        var reversed = new AnalysisInput
        {
            Rules = input.Rules.Reverse().ToList(),
            Catalog = input.Catalog,
            CatalogNames = input.CatalogNames,
            SignalMaps = input.SignalMaps,
            IpReferenceCodes = input.IpReferenceCodes,
            Stage = input.Stage,
        };

        var forward = StructuralChecks.Run(input);
        var backward = StructuralChecks.Run(reversed);

        Assert.True(forward.Findings.Count > 5);
        Assert.Equal(forward.Findings.Select(Describe1), backward.Findings.Select(Describe1));
    }

    [Fact(DisplayName = "A duplicate rule version is reported on the same file whatever order the files come in")]
    public void DuplicateVersionReportDoesNotDependOnInputOrder()
    {
        var fixture = new ReleaseFixture();
        fixture.AddRule("AAA-copy-of-watch.json", fixture.Watch.DeepClone().AsObject());
        var input = fixture.Build();
        var reversed = new AnalysisInput
        {
            Rules = input.Rules.Reverse().ToList(),
            Catalog = input.Catalog,
            CatalogNames = input.CatalogNames,
            SignalMaps = input.SignalMaps,
            IpReferenceCodes = input.IpReferenceCodes,
            Stage = input.Stage,
        };

        var forward = StructuralChecks.Run(input);
        var backward = StructuralChecks.Run(reversed);

        var finding = Assert.Single(forward.Findings);
        Assert.Equal(StructuralChecks.DuplicateRuleVersion, finding.CheckId);
        Assert.Equal(ReleaseFixture.WatchFile, finding.Source);
        Assert.Equal(forward.Findings.Select(Describe1), backward.Findings.Select(Describe1));
    }

    [Theory(DisplayName = "The report does not depend on the current culture")]
    [InlineData("tr-TR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void ReportDoesNotDependOnTheCulture(string culture)
    {
        var fixture = BrokenFixture();
        var invariant = CultureScope.Run("", () => fixture.Run().Findings.Select(Describe1).ToList());

        var other = CultureScope.Run(culture, () => fixture.Run().Findings.Select(Describe1).ToList());

        Assert.True(invariant.Count > 5);
        Assert.Equal(invariant, other);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Key(AnalysisFinding finding) => finding.Source + "|" + finding.RuleKey + "|" + finding.Pointer + "|" + finding.CheckId + "|" + finding.Value;

    private static string Describe1(AnalysisFinding finding) =>
        finding.CheckId + "|" + finding.Severity.ToString() + "|" + finding.Source + "|" + finding.RuleKey + "|" + finding.Pointer + "|" + finding.Value + "|" + finding.Message;

    /// <summary>A release with defects in every rule and in the catalog, so the report has findings of several checks in several files.</summary>
    private static ReleaseFixture BrokenFixture()
    {
        var fixture = new ReleaseFixture();
        JsonEdit.Set(fixture.Deadline, "/scope/offices", JsonEdit.Parse("[\"EP\"]"));
        JsonEdit.Set(fixture.Deadline, "/members/1/taskType", JsonEdit.Parse("\"PAT.NOPE\""));
        JsonEdit.Set(fixture.Deadline, "/match/trigger", JsonEdit.Parse("\"US.PAT.NOPE\""));
        JsonEdit.Set(fixture.Derivation, "/outcomes/1/formula/0/fact", JsonEdit.Parse("\"asset.dates.publication\""));
        JsonEdit.Set(fixture.Derivation, "/outcomes/0/value", JsonEdit.Parse("\"BOGUS\""));
        JsonEdit.Set(fixture.Watch, "/match/tests/0/values/0", JsonEdit.Parse("\"BOGUS_ROUTE\""));
        JsonEdit.Set(fixture.Cycle, "/cycle/startStageCodes/0", JsonEdit.Parse("\"BOGUS\""));
        fixture.AddAction("US.PAT.UNUSED");
        fixture.AddTask("PAT.UNUSED");
        fixture.AddSignalEntry("US-PAT-0002", "CTFR", "US.PAT.NOPE");
        return fixture;
    }
}
