using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>
/// <c>validate</c> (spec FR-10): the release gate. Exit 0 on the seed and on a valid release, 1 on any error; the positive controls
/// (valid trees) sit beside each negative so a failing run is known to come from the broken file and not from the fixture.
/// </summary>
public sealed class ValidateCommandTests
{
    [Fact(DisplayName = "validate: the committed seed (catalog/GENERIC.json, calendars, empty area folders) exits 0")]
    public void Seed_ExitsZero()
    {
        var run = Cli.Run("validate", RepoContent.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("0 error(s)");
    }

    [Fact(DisplayName = "validate: a valid release (catalog, parameters and the example DeadlineFamily rule) exits 0 at the publish stage")]
    public void ValidRelease_ExitsZero()
    {
        using var content = TempContent.WithValidRule();

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);
        run.Out.Should().Contain("Validated 1 rule file(s)");
    }

    [Fact(DisplayName = "validate (negative): an invalid rule file added to a copy of the seed exits 1 and names the file and the validator code")]
    public void InvalidRuleFile_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("rule.invalid.unknown-property.json"), "rules/US/PAT/US-PAT-BROKEN.json");

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error RV001 rules/US/PAT/US-PAT-BROKEN.json#");
    }

    [Theory(DisplayName = "validate (negative): each invalid rule example of task 001 exits 1")]
    [InlineData("rule.invalid.missing-roll.json")]
    [InlineData("rule.invalid.two-offsets.json")]
    [InlineData("rule.invalid.verified-assurance.json")]
    [InlineData("rule.invalid.external-email-auto.json")]
    [InlineData("rule.invalid.reserved-plus-business-days.json")]
    public void InvalidRuleExamples_ExitOne(string example)
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example(example), "rules/US/PAT/US-PAT-BROKEN.json");

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors, example + ": " + run.Out);
    }

    [Fact(DisplayName = "validate (negative): a rule that names a code the catalog lacks exits 1 with RV050")]
    public void UnknownActionCode_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["match"]!["trigger"] = "US.PAT.NO.SUCH.ACTION");

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error RV050 rules/US/PAT/US-PAT-OA-NONFINAL.json#/match/trigger");
    }

    [Fact(DisplayName = "validate: a rule with no sources is an error at the publish stage and a warning at the load stage")]
    public void MissingSources_ErrorAtPublishWarningAtLoad()
    {
        using var content = TempContent.WithValidRule();
        content.Edit("rules/US/PAT/US-PAT-OA-NONFINAL.json", rule => rule["sources"] = new JsonArray());

        var publish = Cli.Run("validate", content.Root);
        var load = Cli.Run("validate", content.Root, "--stage", "load");

        publish.Exit.Should().Be(ExitCodes.Errors);
        publish.Out.Should().Contain("error RV026");
        load.Exit.Should().Be(ExitCodes.Ok, load.Out);
        load.Out.Should().Contain("warning RV026");
    }

    [Theory(DisplayName = "405i: a rule that sets the service-start flag exits 1 with RV069 at the load and the publish stage; the same tree without the flag exits 0")]
    [InlineData("load")]
    [InlineData("publish")]
    public void ServiceStartFlag_ExitsOne(string stage)
    {
        using var flagged = TempContent.WithValidRule();
        flagged.AddCycleRule(serviceStartFlag: true);
        using var control = TempContent.WithValidRule();
        control.AddCycleRule(serviceStartFlag: false);

        var refused = Cli.Run("validate", flagged.Root, "--stage", stage);
        var passed = Cli.Run("validate", control.Root, "--stage", stage);

        passed.Exit.Should().Be(ExitCodes.Ok, passed.Out + passed.Err);
        passed.Out.Should().Contain("Validated 2 rule file(s)").And.NotContain("RV069");
        refused.Exit.Should().Be(ExitCodes.Errors, refused.Out);
        refused.Out.Should().Contain("error RV069 rules/US/PAT/US-PAT-MAINTENANCE.json#/cycle/paidOtherChannelBeforeServiceStart");
    }

    [Fact(DisplayName = "validate (negative): a malformed catalog exits 1 and the rule check is not drowned out by it")]
    public void MalformedCatalog_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Write("catalog/US-PAT.json", "{ not json");

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("catalog/US-PAT.json");
    }

    [Fact(DisplayName = "validate (negative): a catalog file whose name is not its catalogId exits 1 with LAYOUT-CATALOG-NAME")]
    public void CatalogFileNameMismatch_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        File.Move(Path.Combine(content.Root, "catalog", "US-PAT.json"), Path.Combine(content.Root, "catalog", "US-TM.json"));

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error LAYOUT-CATALOG-NAME catalog/US-TM.json");
    }

    [Fact(DisplayName = "validate (negative): a tree without catalog/GENERIC.json exits 1")]
    public void MissingGenericCatalog_ExitsOne()
    {
        using var content = TempContent.Seed();
        File.Delete(Path.Combine(content.Root, "catalog", "GENERIC.json"));

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error LAYOUT-CATALOG-GENERIC");
    }

    [Fact(DisplayName = "validate (negative): a rule file outside rules/{JUR}/{AREA}/ exits 1 with LAYOUT-RULE-PATH")]
    public void RuleFileAtWrongDepth_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("rule.valid.deadline-family.json"), "rules/US/US-PAT-OA-NONFINAL.json");
        File.Delete(Path.Combine(content.Root, "rules", "US", "PAT", "US-PAT-OA-NONFINAL.json"));

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error LAYOUT-RULE-PATH rules/US/US-PAT-OA-NONFINAL.json");
    }

    [Fact(DisplayName = "validate (negative): a signal-map file that is not named {JUR}-{AREA} exits 1 with LAYOUT-SIGNALMAP-NAME")]
    public void SignalMapFileNameWrong_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("signal-map.valid.us-pat.json"), "signal-map/us_pat.json");

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("error LAYOUT-SIGNALMAP-NAME signal-map/us_pat.json");
    }

    [Fact(DisplayName = "validate (negative): an invalid signal map exits 1 and a valid one beside the same catalog does not")]
    public void InvalidSignalMap_ExitsOne()
    {
        using var valid = TempContent.WithValidRule();
        foreach (var code in new[] { "US.PAT.OA.FINAL.MAILED", "US.PAT.ALLOWANCE.MAILED" })
        {
            valid.AddActionType(code);
        }

        valid.Copy(RepoContent.Example("signal-map.valid.us-pat.json"), "signal-map/US-PAT.json");
        using var invalid = TempContent.WithValidRule();
        invalid.Copy(RepoContent.Example("signal-map.invalid.unknown-precedence.json"), "signal-map/US-PAT.json");

        var withValid = Cli.Run("validate", valid.Root);
        var withInvalid = Cli.Run("validate", invalid.Root);

        withInvalid.Exit.Should().Be(ExitCodes.Errors);
        withInvalid.Out.Should().Contain("signal-map/US-PAT.json");
        withValid.Out.Should().NotContain("signal-map/US-PAT.json#", "the valid example map must give no finding of its own");
    }

    [Fact(DisplayName = "405t: validate checks the signal maps against the catalog: a map to an Action type the catalog lacks exits 1 with RV110 at the map's entry; the same tree with the Action types gives none")]
    public void SignalMapToAnUnknownActionType_ExitsOne()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("signal-map.valid.us-pat.json"), "signal-map/US-PAT.json");

        var without = Cli.Run("validate", content.Root);
        foreach (var code in new[] { "US.PAT.OA.FINAL.MAILED", "US.PAT.ALLOWANCE.MAILED" })
        {
            content.AddActionType(code);
        }

        var with = Cli.Run("validate", content.Root);

        without.Exit.Should().Be(ExitCodes.Errors, without.Out);
        without.Out.Should().Contain("error RV110 signal-map/US-PAT.json#/entries/");
        with.Out.Should().NotContain("RV110");
        with.Exit.Should().Be(ExitCodes.Ok, with.Out);
    }

    [Fact(DisplayName = "validate: a calendar file that does not load exits 1")]
    public void BrokenCalendar_ExitsOne()
    {
        using var content = TempContent.Seed();
        content.Copy(RepoContent.Example("calendar.invalid.bad-date.json"), "calendars/BROKEN.json");

        var run = Cli.Run("validate", content.Root);

        run.Exit.Should().Be(ExitCodes.Errors);
        run.Out.Should().Contain("calendars/BROKEN.json");
    }

    [Fact(DisplayName = "validate: the same tree gives the same bytes twice, in an order independent of the file system")]
    public void Output_IsDeterministic()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("rule.invalid.unknown-property.json"), "rules/US/PAT/US-PAT-BROKEN-A.json");
        content.Copy(RepoContent.Example("rule.invalid.missing-roll.json"), "rules/US/PAT/US-PAT-BROKEN-B.json");

        var first = Cli.Run("validate", content.Root);
        var second = Cli.Run("validate", content.Root);

        first.Out.Should().Be(second.Out);
        first.Out.IndexOf("US-PAT-BROKEN-A.json", StringComparison.Ordinal).Should().BeInRange(0, first.Out.IndexOf("US-PAT-BROKEN-B.json", StringComparison.Ordinal) - 1);
    }

    [Fact(DisplayName = "validate: the default content folder is found from Spaarke.sln when none is given")]
    public void NoContentFolder_UsesRepositoryContent()
    {
        var run = Cli.Run("validate");

        run.Exit.Should().Be(ExitCodes.Ok, run.Out + run.Err);

        // The count follows the committed content (the area packs add rules), so it is compared with the repository folder's run.
        var explicitRun = Cli.Run("validate", RepoContent.Root);
        run.Out.Should().Contain("Validated ").And.Contain(" rule file(s)").And.Be(explicitRun.Out);
    }

    [Fact(DisplayName = "validate: UpdateField outcomes need the allow-list at the publish stage (--updatable-field), as a caller-supplied list")]
    public void UpdatableFields_AreCallerSupplied()
    {
        using var content = TempContent.WithValidRule();
        content.Copy(RepoContent.Example("rule.valid.field-derivation.json"), "rules/US/PAT/US-PAT-FIELD-DERIVATION.json");
        var fieldPaths = JsonNode.Parse(content.Read("rules/US/PAT/US-PAT-FIELD-DERIVATION.json"))!["outcomes"]!.AsArray()
            .Select(o => o!["field"]?.GetValue<string>())
            .Where(f => f is not null)
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
        fieldPaths.Should().NotBeEmpty("the example derives at least one field");

        var without = Cli.Run("validate", content.Root);
        var args = new List<string> { "validate", content.Root };
        args.AddRange(fieldPaths.SelectMany(path => new[] { "--updatable-field", path }));
        var with = Cli.Run([.. args]);

        without.Out.Should().Contain("RV057", "the allow-list was not supplied");
        with.Out.Should().NotContain("RV057");
    }
}
