using System.Text.Json.Nodes;
using FluentAssertions;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ValidateSample;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// The reports that the BFF's tests hold the view of a report to (task 042 slice 4): the stage writes each of them itself. After an intended
/// change of the report, run one test with the file's path in <c>SPRK_WRITE_GOLDEN</c>, then build again.
/// </summary>
public class ValidateShownReportTests
{
    private const string Lookup = "sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }\n";
    private const string Title = "sprk_mattername: { fn: trim, args: [TITLE] }\n";
    private const string Yak = "      Yak-User: { kind: systemuser, upn: yak@example.test }";

    /// <summary>Matters with a user, a person, a creator and two lists of codes, one of them with a default.</summary>
    private static string Wide(params string[] users) => Definition.ReplaceLineEndings("\n")
        .Replace(Lookup, Lookup + "      sprk_assignedattorney1: { parent: people, fn: parent_key, args: [PERSON] }\n", StringComparison.Ordinal)
        .Replace(Title, Title + "        sprk_assignedattorney2: { fn: user_ref, args: [LAWYER] }\n        sprk_billingstatus: { fn: code_list, args: [STATE, { const: other }] }\n", StringComparison.Ordinal)
        .Replace("  users:\n", "    other:\n      target: { kind: choice, table: sprk_matter, column: sprk_billingstatus }\n      values: { OPEN: 1 }\n      default: 2\n  users:\n    creators: { matters: MAKER }\n", StringComparison.Ordinal)
        .Replace(Yak, string.Join('\n', users.Prepend(Yak)), StringComparison.Ordinal);

    private static string User(string name) => $"      {name}-User: {{ kind: systemuser, upn: {name.ToLowerInvariant()}@example.test }}";

    private static void AddColumns(ValidateSample sample)
    {
        foreach (var column in new[] { "sprk_assignedattorney1", "sprk_assignedattorney2" })
        {
            sample.Schema.Column(Matters, new ColumnMetadata(column, "Lookup", true, false, null, Targets: [People], IsValidForCreate: true));
        }

        sample.Schema.Column(Matters, new ColumnMetadata("sprk_billingstatus", "Picklist", true, false, null, OptionValues: [1, 2], IsValidForCreate: true));
    }

    private static async Task<JsonObject> GoldenAsync(ValidateSample sample, string file)
    {
        (await sample.ValidateAsync()).Should().Be(StageCodes.ValidationBlocked);
        var (_, written, report) = sample.Report()!.Value;
        if (Environment.GetEnvironmentVariable("SPRK_WRITE_GOLDEN") is { Length: > 0 } path)
        {
            await File.WriteAllBytesAsync(path, written);
        }

        System.Text.Encoding.UTF8.GetString(written).Should().Be(
            await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Stages", "Validate", "Fixtures", file)));
        return report;
    }

    [Fact]
    public async Task AReportWithPeopleCodesAndAnEnvironmentThatDeviates()
    {
        const string Rows = """
            CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,PERSON,LAWYER,MAKER
            1,PAT,Zebra-Title,2026-02-01,10,OPEN,21,Yak-User,Yak-User
            2,PAT,Walrus-Title,2019-01-02,10,HALF,22,Gnu-User,Gnu-User
            3,PAT,Lynx-Title,2026-03-01,11,SHUT,21,Newt-User,Newt-User
            4,PAT,Otter-Title,2026-03-01,11,OPEN,22,Vole-User,Vole-User
            5,PAT,Ibis-Title,2026-03-01,11,OPEN,21,Nobody-User,Nobody-User
            6,PAT,Emu-Title,2026-03-01,11,OPEN,21,,
            """;
        var guest = "      Owl-User: { kind: systemuser, upn: \"owl_firm.test#EXT#@example.test\" }";
        using var sample = await ExtractedAsync(cases: Rows, definition: Wide(User("Gnu"), User("Newt"), User("Vole"), guest));
        AddColumns(sample);
        var people = sample.Routes.People;
        people.Resolved("yak@example.test", Id(1), Id(2));
        people.Resolved("owl_firm.test#EXT#@example.test", Id(3), Id(4));
        people.Refused("gnu@example.test", PersonAnswersContract.UserDisabled);
        people.Refused("newt@example.test", PersonAnswersContract.UserWithoutContact, Id(5));
        people.Refused("vole@example.test", PersonAnswersContract.UserContactShared, Id(6));
        people.Refused("22", PersonAnswersContract.ContactLinked);
        var (role, automations) = (await RoleCheckTests.SectionWithFindingsAsync(), await AutomationCheckTests.SectionWithFindingsAsync());
        sample.StandIns.Add(RequiredChecks.EnvironmentRole, new StandInCheck(RequiredChecks.EnvironmentRole) { Content = () => role });
        sample.StandIns.Add(RequiredChecks.EnvironmentAutomations, new StandInCheck(RequiredChecks.EnvironmentAutomations) { Content = () => automations });
        (await sample.MapAsync()).Should().BeNull();

        var sections = (await GoldenAsync(sample, "validation-report-with-people.json"))["sections"]!;

        sections["unresolvedUsers"]!.AsObject().Select(member => member.Key).Should().Contain(
            [PersonAnswersContract.UserDisabled, PersonAnswersContract.UserWithoutContact, PersonAnswersContract.UserContactShared, "user-unmapped", "guests"]);
        sections["people"]!.ToJsonString().Should().Contain(PersonAnswersContract.ContactLinked);
        sections["owners"]!["tables"]![Matters]!["noActingUser"]!.ToJsonString().Should().Contain(PersonAnswersContract.UserDisabled).And.Contain("creator-blank");
        sections["unmappedCodeValues"]!.ToJsonString().Should().Contain("HALF").And.Contain("SHUT");
        sections["environment.role"]!["gaps"]!["entries"]!.AsArray().Should().NotBeEmpty();
        sections["environment.automations"]!["items"]!.AsObject().Should().NotBeEmpty();
    }

    [Fact]
    public async Task AReportAfterAMapThatStoppedForUndecidedUsers()
    {
        using var sample = await ExtractedAsync(definition: Definition.ReplaceLineEndings("\n")
            .Replace(Yak, string.Join('\n', Yak, User("Gnu"), User("Newt"), User("Vole"), User("Owl")), StringComparison.Ordinal));
        sample.Routes.People.Undecided("yak@example.test", PersonAnswersContract.CauseReadFailed);
        sample.Routes.People.Undecided("gnu@example.test", PersonAnswersContract.CauseRecordIncomplete);
        sample.Routes.People.Undecided("newt@example.test", PersonAnswersContract.CauseConfiguration);
        sample.Routes.People.Undecided("vole@example.test");
        sample.Routes.People.Undecided("owl@example.test", PersonAnswersContract.CauseRecordIncomplete);
        (await sample.MapAsync()).Should().Be("ONBOARDING_USERS_UNDECIDED");

        var report = await GoldenAsync(sample, "validation-report-users-undecided.json");

        report["sections"]!["unresolvedUsers"]!.AsObject().Select(member => member.Key).Should().Equal(
            "cause-unknown", PersonAnswersContract.CauseConfiguration, PersonAnswersContract.CauseReadFailed, PersonAnswersContract.CauseRecordIncomplete);
    }

    [Fact]
    public async Task AReportAfterAMapThatStoppedForAWrongCodeList()
    {
        using var sample = await ExtractedAsync(definition: Definition.Replace("SHUT: 2", "SHUT: 99123", StringComparison.Ordinal));
        (await sample.MapAsync()).Should().Be("ONBOARDING_CODE_LISTS_INVALID");

        var report = await GoldenAsync(sample, "validation-report-code-lists-invalid.json");

        report["sections"]!["unmappedCodeValues"]!["errors"]!["entries"]!.AsArray().Should().ContainSingle();
    }

    private static Guid Id(int number) => Guid.Parse($"03400000-0000-4000-8000-0000000000c{number}");
}
