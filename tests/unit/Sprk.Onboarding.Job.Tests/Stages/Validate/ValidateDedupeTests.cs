using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.ValidateSample;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>
/// Task 034 slice 5, through the job's own registration: every decision about a row stands alike in the counts, the decision list, the list of
/// rows, the accepted rows and their hash. <see cref="ValidateSample.ValidateAsync"/> looks for planted values.
/// </summary>
public class ValidateDedupeTests
{
    /// <summary>Person 23 is person 21 in another spelling. Case 5 has a title that is too long.</summary>
    private const string Persons = "PERSON_ID,LAST_NAME\n21,Ibis-Name\n22,Vole-Name\n23,IBIS NAME\n24,Gnu-Name\n";

    private const string Cases = """
        CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,PERSON
        1,PAT,Zebra-Title,2026-02-01,10,OPEN,21
        2,PAT,Walrus-Title,2019-01-02,10,OPEN,23
        3,PAT,Lynx-Title,2026-03-01,11,SHUT,22
        5,PAT,Otter-Title-That-Is-Too-Long,2026-03-01,11,OPEN,23
        """;

    /// <summary>With <paramref name="more"/>, the people have a mail address, "id@example.test", and what it holds stands after the first dedupe rule.</summary>
    private static async Task<ValidateSample> MappedAsync(
        string withinSource = "keepFirst", string againstDataverse = "skip", string cases = Cases, string persons = Persons, string? more = null,
        bool mattersByTitle = false)
    {
        if (more is not null)
        {
            persons = "PERSON_ID,LAST_NAME,MAIL\n" + string.Concat(persons.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => $"{line},{line.Split(',')[0]}@example.test\n"));
        }

        var definition = Definition.ReplaceLineEndings("\n")
            .Replace("sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }\n",
                "sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }\n      sprk_assignedattorney1: { parent: people, fn: parent_key, args: [PERSON] }\n",
                StringComparison.Ordinal)
            .TrimEnd('\n') + $"\n      dedupe:\n        by_name: {{ key: [lastname], withinSource: {withinSource}, againstDataverse: {againstDataverse} }}{more}\n";
        if (mattersByTitle)
        {
            const string Rules = "name_required: { rule: required, args: [sprk_mattername] }\n";
            definition = definition.Replace(
                Rules, Rules + "      dedupe:\n        by_title: { key: [sprk_mattername], withinSource: keepFirst, againstDataverse: skip }\n",
                StringComparison.Ordinal);
        }

        if (more is not null)
        {
            definition = definition.Replace("lastname: { fn: trim, args: [LAST_NAME] }\n",
                "lastname: { fn: trim, args: [LAST_NAME] }\n        emailaddress1: { fn: trim, args: [MAIL] }\n", StringComparison.Ordinal);
        }

        var sample = await ValidateSample.MappedAsync(cases, persons, definition);
        sample.Schema.Column(People, new ColumnMetadata("emailaddress1", "String", true, false, 100, IsValidForCreate: true));
        sample.Schema.Column(Matters, new ColumnMetadata("sprk_assignedattorney1", "Lookup", true, false, null, Targets: [People], IsValidForCreate: true));
        return sample;
    }

    private static Entity AddRecord(ValidateSample sample, string? sourceId, string name, Guid? batch) =>
        sample.Stored.Add(People, sourceId, columns: batch is { } id
            ? [("lastname", name), ("sprk_importbatch", new EntityReference("sprk_importbatch", id))]
            : [("lastname", name)]);

    /// <summary>The lines of a table's decision list, as "row action" with the record and its version or the column and its keys.</summary>
    private static async Task<string[]> LinesAsync(ValidateSample sample, string table)
    {
        var list = new StagedDecisionList(table, (string)sample.Report()!.Value.Json["tables"]![table]!["decisionsSha256"]!);
        return [.. (await new DecisionLists(sample.Job.Staging.Inner).ReadAsync(StageFixture.BatchId, list, default).ToListAsync())
            .Select(line => $"{line.Position.RowNumber} {line.Action} {line.RecordId}{line.RowVersion}{line.Column}{line.From}{line.To}{line.By} {line.Tie}{line.Rule}".TrimEnd())];
    }

    private static int[] Counts(ValidateSample sample, string table) =>
        [.. new[] { "mapped", "rejected", "dropped", "skipped", "accepted", "creates", "updates" }
            .Select(count => sample.Report()!.Value.Json["tables"]![table]![count]!.GetValue<int>())];

    /// <summary>Lets the route name no lookup of the matters as one that gives access.</summary>
    private static void NameNoLookup(ValidateSample sample) => sample.Routes.Owners = response =>
        response with { ConferringColumns = response.ConferringColumns!.ToDictionary(table => table.Key, _ => (IReadOnlyList<string>)["sprk_sampleperson"]) };

    private static string[] SectionCodes(ValidateSample sample) =>
        [.. sample.Report()!.Value.Json["sections"]!["dedupe"]!["codes"]!["entries"]!.AsArray().Select(code => (string)code!)];

    private static string[] Blocking(ValidateSample sample) =>
        [.. sample.Report()!.Value.Json["blockingChecks"]!.AsArray().Select(name => (string)name!)];

    [Fact]
    public async Task Validate_DroppedSkippedMatchedAndRepointedRows_StandAlikeInEveryPartOfTheReport()
    {
        using var sample = await MappedAsync();
        NameNoLookup(sample);
        var own = AddRecord(sample, "22", "Newt-Name", StageFixture.BatchId);
        var other = AddRecord(sample, null, "gnu name", batch: null);

        (await sample.ValidateAsync()).Should().BeNull();

        var report = sample.Report()!.Value;
        Counts(sample, People).Should().Equal(4, 0, 1, 1, 2, 1, 1);
        Counts(sample, Matters).Should().Equal(4, 1, 0, 0, 3, 3, 0);
        (await LinesAsync(sample, People)).Should().Equal($"2 Match {own.Id}1000 SourceKey", "3 Drop", $"4 Skip {other.Id}1001");
        (await LinesAsync(sample, Matters)).Should().Equal("2 Repoint sprk_assignedattorney12321", "4 Reject");
        sample.Rows().Select(row => row.Trim('"').Split("\",\"")).Select(cells => $"{cells[0]} {cells[3]} {cells[4]} {cells[5]} {cells[6]}").Should().Equal(
            "contact 23 dedupe warned ONBOARDING_DUPLICATE_DROPPED",
            "contact 24 dedupe warned ONBOARDING_RECORD_SKIPPED",
            "sprk_matter 2 referential warned ONBOARDING_PARENT_REPOINTED",
            "sprk_matter 5 schema rejected record_repair.mapped_value_too_long");
        var decided = report.Json["sections"]!["dedupe"]!["decided"]!;
        decided[People]!.ToJsonString().Should().Be(
            """{"dropped":1,"repointed":0,"skipped":1,"updatesByKey":0,"updatesBySourceKey":1,"updatesOfAnotherBatch":0}""");
        decided[Matters]!.ToJsonString().Should().Be(
            """{"dropped":0,"repointed":1,"skipped":0,"updatesByKey":0,"updatesBySourceKey":0,"updatesOfAnotherBatch":0}""");

        var accepted = new AcceptedRows(new(sample.Job.Staging.Inner), new(sample.Job.Staging.Inner));
        var summary = (await sample.MappingAsync())!;
        foreach (var (table, expected) in new[] { (People, new[] { "21 ", $"22 {own.Id}" }), (Matters, ["1 ", "2 ", "3 "]) })
        {
            var stated = report.Json["tables"]![table]!;
            var list = new StagedDecisionList(table, (string)stated["decisionsSha256"]!);
            var rows = await accepted.ReadAsync(StageFixture.BatchId, summary, list, default).ToListAsync();
            rows.Select(row => $"{row.SourceId} {row.RecordId}").Should().Equal(expected);
            rows.Select(row => row.Tie).Should().Equal(rows.Select(row => row.RecordId is null ? null : (RecordTie?)RecordTie.SourceKey));
            (await accepted.HashAsync(StageFixture.BatchId, summary, list, null, default)).Sha256.Should().Be((string)stated["contentSha256"]!);
            if (table == Matters)
            {
                rows.Select(row => row.Values["sprk_assignedattorney1"]).Should().Equal("21", "21", "22");
            }
        }

        sample.Job.SetStatus(ImportBatchStatus.Staged);
        (await sample.ValidateAsync()).Should().BeNull();
        sample.Report()!.Value.Bytes.Should().Equal(report.Bytes);
    }

    /// <summary>
    /// The file is a report with a record in every list of the section about existing records, each with an id that ends in "ec" and a digit. The
    /// BFF's tests hold what a person is shown to it: none of these ids. A new member of the report changes the file.
    /// </summary>
    [Fact]
    public async Task Validate_AReportWithARecordInEveryList_IsTheOneThatShowingItIsTestedWith() // task 042 slice 4
    {
        const string Names = "PERSON_ID,LAST_NAME\n21,Ibis-Name\n22,Vole-Name\n23,IBIS NAME\n24,Gnu-Name\n25,Emu-Name\n26,Yak-Name\n27,Owl-Name\n28,Elk-Name\n";
        var cases = Cases.Replace("Otter-Title-That-Is-Too-Long,2026-03-01,11,OPEN,23", "Otter-Title,2026-03-01,11,OPEN,24", StringComparison.Ordinal)
            .Replace("SHUT,22", "SHUT,27", StringComparison.Ordinal);
        using var sample = await MappedAsync(persons: Names, cases: cases);
        sample.Schema.Column(People, new ColumnMetadata("lastname", "String", true, false, 100, IsValidForCreate: true));
        Record(1, "22", "Newt-Name", StageFixture.BatchId);
        Record(2, null, "gnu name", batch: null);
        Record(3, null, "emu name", batch: null)[EventStateColumns.StateCode] = new OptionSetValue(1);
        Record(4, "26", "Yak-Name", Guid.Parse("03400000-0000-4000-8000-0000000000b9"));
        Record(5, "23", "Newt-Name", StageFixture.BatchId);
        Record(6, null, "owl name", batch: null);
        sample.Routes.People.Confirmed = question => question.RecordId == IdOf(6);

        (await sample.ValidateAsync()).Should().Be(StageCodes.ValidationBlocked);

        var (_, written, report) = sample.Report()!.Value;
        if (Environment.GetEnvironmentVariable("SPRK_WRITE_GOLDEN") is { Length: > 0 } path)
        {
            await File.WriteAllBytesAsync(path, written);
        }

        var dedupe = report["sections"]!["dedupe"]!;
        foreach (var list in new[] { "matched", "anotherBatch", "droppedWithRecord", "toConfirm", "confirmed" })
        {
            dedupe[list]!["entries"]!.AsArray().Should().Contain(entry => entry!["recordId"] != null, list);
        }

        dedupe["matched"]!["entries"]!.AsArray().Should().Contain(entry => (string?)entry!["action"] == "refused" && (string?)entry["state"] == "inactive");
        System.Text.Encoding.UTF8.GetString(written).Should().Be(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Stages", "Validate", "Fixtures", "validation-report-with-records.json")));

        static Guid IdOf(int number) => Guid.Parse($"03400000-0000-4000-8000-000000000ec{number}");

        Entity Record(int number, string? sourceId, string name, Guid? batch)
        {
            var record = AddRecord(sample, sourceId, name, batch);
            record.Id = IdOf(number);
            return record;
        }
    }

    [Fact]
    public async Task Validate_AFirmWhoseMainContactIsRefusedOrMissing_IsAcceptedWithoutIt() // D-ON-30
    {
        var definition = Definition.ReplaceLineEndings("\n").Replace(
            "relationships:\n", "relationships:\n    clients:\n      sprk_primarycontact1: { parent: people, fn: parent_key, args: [MAIN] }\n", StringComparison.Ordinal)
            .Replace("allOrNothing: true", "allOrNothing: false", StringComparison.Ordinal);
        using var sample = await ValidateSample.MappedAsync(
            persons: "PERSON_ID,LAST_NAME\n21,Ibis-Name\n22,Vole-Name-That-Is-Too-Long\n", definition: definition, firms: "CLIENT_ID,MAIN\n10,21\n11,22\n12,29\n13,\n");
        sample.Schema.Column(People, new ColumnMetadata("lastname", "String", true, false, 9, IsValidForCreate: true));
        sample.Schema.Column(Clients, new ColumnMetadata("sprk_primarycontact1", "Lookup", true, false, null, Targets: [People], IsValidForCreate: true));

        (await sample.ValidateAsync()).Should().BeNull();

        (await LinesAsync(sample, Clients)).Should().Equal("2 Without sprk_primarycontact122", "3 Without sprk_primarycontact129");
        Counts(sample, Clients).Should().Equal(4, 0, 0, 0, 4, 4, 0);
        Counts(sample, Matters).Should().Equal(3, 0, 0, 0, 3, 3, 0);
        var report = sample.Report()!.Value.Json;
        report["tables"]![Clients]!["warned"]!.GetValue<int>().Should().Be(2);
        report["sections"]!["referential"]!["loadedWithout"]!.ToJsonString().Should().Be("""{"tables":{"sprk_organization":{"sprk_primarycontact1":{"rows":2,"withoutIt":"E-mails to the organization go to main contact 2. Without both, reminders have no address to fall back on."}}}}""");
        report["sections"]!["dedupe"]!["decided"]![Clients]!["repointed"]!.GetValue<int>().Should().Be(0);
        var list = new StagedDecisionList(Clients, (string)report["tables"]![Clients]!["decisionsSha256"]!);
        var rows = await new AcceptedRows(new(sample.Job.Staging.Inner), new(sample.Job.Staging.Inner))
            .ReadAsync(StageFixture.BatchId, (await sample.MappingAsync())!, list, default).ToListAsync();
        rows.Select(row => row.Values.ContainsKey("sprk_primarycontact1")).Should().Equal(true, false, false, true);
    }

    [Fact]
    public async Task Validate_TheRunNamesThePairsFileItStored_AlsoWhenItBlocks_AndAConfirmationLetsTheNextRunPass() // slice 10b
    {
        using var sample = await MappedAsync();
        sample.Schema.Column(People, new ColumnMetadata("lastname", "String", true, false, 100, IsValidForCreate: true));

        (await sample.ValidateAsync()).Should().Be(StageCodes.ValidationBlocked);

        SectionCodes(sample).Should().Contain("ONBOARDING_MATCH_UNCONFIRMED");
        var blocked = sample.PairsFile();
        NotedReport(sample).Should().Be(sample.Report()!.Value.Hash, "task 042: a person may see the report that blocks");
        blocked.Pairs.Should().NotBeEmpty();
        sample.Job.SetStatus(ImportBatchStatus.Staged);
        sample.Routes.People.Confirmed = _ => true;

        await sample.ValidateAsync();

        SectionCodes(sample).Should().NotContain("ONBOARDING_MATCH_UNCONFIRMED");
        sample.Report()!.Value.Json["forTheApprover"]![People]!["confirmedMatches"]!.GetValue<int>().Should().Be(blocked.Pairs.Count);
        sample.PairsFile().Should().BeEquivalentTo(blocked, "a confirmation changes nothing about the pairs");
    }

    private static string? NotedReport(ValidateSample sample) =>
        sample.Job.Tables[OnboardingTables.Runs, sample.ValidateRun].GetAttributeValue<string>("sprk_result") is { } noted
            ? (string?)JsonNode.Parse(noted)!["blockedReport"] : null;

    [Fact]
    public async Task Validate_WhenTheBlockedReportCannotBeNoted_TheRunEndsTheSame() // task 042
    {
        using var sample = await MappedAsync();
        sample.Schema.Column(People, new ColumnMetadata("lastname", "String", true, false, 100, IsValidForCreate: true));
        sample.Job.Tables.UpdateFault = (_, fields) =>
            fields.TryGetValue("sprk_result", out var result) && ((string)result).Contains("blockedReport", StringComparison.Ordinal) ? new TimeoutException() : null;

        (await sample.ValidateAsync()).Should().Be(StageCodes.ValidationBlocked);

        NotedReport(sample).Should().BeNull();
        sample.Report().Should().NotBeNull();
        sample.PairsFile().Pairs.Should().NotBeEmpty();
        sample.Job.Status.Should().Be(ImportBatchStatus.Staged);
    }

    [Fact]
    public async Task Validate_AReportThatDoesNotBlock_IsNotNotedOnTheRun() // task 042: the batch itself names it
    {
        using var sample = await MappedAsync();
        NameNoLookup(sample);

        (await sample.ValidateAsync()).Should().BeNull();

        NotedReport(sample).Should().BeNull();
    }

    [Fact]
    public async Task Validate_WhenTheRunCannotNameItsPairsFile_EndsWithoutAReport()
    {
        using var sample = await MappedAsync();
        sample.Schema.Column(People, new ColumnMetadata("lastname", "String", true, false, 100, IsValidForCreate: true));
        sample.Routes.People.Confirmed = _ =>
        {
            sample.Job.Tables.Change(OnboardingTables.Runs, sample.ValidateRun, ("sprk_status", new OptionSetValue(0)));
            return true;
        };

        await FluentActions.Awaiting(() => sample.ValidateAsync()).Should().ThrowAsync<Exception>("the run is no longer this job's to end, and the sample says so");

        sample.Job.Staging.Writes.Should().Contain("pairs file");
        sample.Report().Should().BeNull();
        sample.Job.Status.Should().Be(ImportBatchStatus.Staged);
    }

    [Fact]
    public async Task Validate_AnotherVersionOfAMatchedRecord_ChangesTheHashOfItsTableAndOfTheReport()
    {
        using var sample = await MappedAsync();
        var own = AddRecord(sample, "22", "Newt-Name", StageFixture.BatchId);
        await sample.ValidateAsync();
        var before = sample.Report()!.Value;

        own["versionnumber"] = 2000L;
        sample.Job.SetStatus(ImportBatchStatus.Staged);
        await sample.ValidateAsync();
        var after = sample.Report()!.Value;

        after.Hash.Should().NotBe(before.Hash);
        ((string)after.Json["tables"]![People]!["contentSha256"]!).Should().NotBe((string)before.Json["tables"]![People]!["contentSha256"]!);
        ((string)after.Json["tables"]![Matters]!["contentSha256"]!).Should().Be((string)before.Json["tables"]![Matters]!["contentSha256"]!);
    }

    [Fact]
    public async Task Validate_ARejectedRowThatIsDroppedOrHasARecord_HasOnlyTheLineThatRejectsIt()
    {
        using var sample = await MappedAsync(persons: Persons.Replace("21,Ibis-Name", "21,Ibis - - Name", StringComparison.Ordinal));
        sample.Schema.Column(People, new ColumnMetadata("lastname", "String", true, false, 9, IsValidForCreate: true));
        sample.Stored.Add(Matters, "5", columns: [("sprk_importbatch", new EntityReference("sprk_importbatch", StageFixture.BatchId))]);

        await sample.ValidateAsync();

        (await LinesAsync(sample, People)).Should().Equal("1 Reject", "3 Reject");
        (await LinesAsync(sample, Matters)).Should().Equal("1 Reject", "2 Reject", "4 Reject");
        Counts(sample, People).Should().Equal(4, 2, 0, 0, 2, 2, 0);
        Counts(sample, Matters).Should().Equal(4, 3, 0, 0, 1, 1, 0);
    }

    [Fact]
    public async Task Validate_ADroppedRowWithARecordOfItsOwn_IsListedWithTheRecord_AndBlocks()
    {
        foreach (var isOfThisBatch in new[] { true, false })
        {
            using var sample = await MappedAsync();
            NameNoLookup(sample);
            var record = AddRecord(sample, "23", "Newt-Name", isOfThisBatch ? StageFixture.BatchId : Guid.NewGuid());

            (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED");

            Blocking(sample).Should().Equal("dedupe");
            SectionCodes(sample).Should().Equal(
                isOfThisBatch ? ["ONBOARDING_DROPPED_ROW_HAS_RECORD"] : ["ONBOARDING_DROPPED_ROW_HAS_RECORD", "onboarding.row_owned_by_other_batch"]);
            var listed = sample.Report()!.Value.Json["sections"]!["dedupe"]!["droppedWithRecord"]!;
            (listed["total"]!.GetValue<int>(), (string)listed["entries"]![0]!["recordId"]!).Should().Be((1, record.Id.ToString("D")));
            (await LinesAsync(sample, People)).Should().Equal("3 Drop");
            Counts(sample, People).Should().Equal(4, 0, 1, 0, 3, 3, 0);
        }
    }

    [Fact]
    public async Task Validate_ARecordThatOnlyADroppedRowIsTiedTo_RefusesTheRowThatStandsForIt()
    {
        using var sample = await MappedAsync(more: "\n        by_mail: { key: [emailaddress1], withinSource: keepFirst, againstDataverse: skip }");
        NameNoLookup(sample);
        sample.Stored.Add(People, null, columns: [("emailaddress1", "23@example.test")]);

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED", "the table loses no row");

        (await LinesAsync(sample, People)).Should().Equal("1 Reject", "3 Reject");
        (await LinesAsync(sample, Matters)).Should().Equal("1 Reject", "2 Reject", "4 Reject");
        sample.Rows().Should().Contain(row => row.Contains("ONBOARDING_DUPLICATE_UNDECIDED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Validate_ALookupByAColumnThatOnlyADroppedRowHasTheValueIn_IsAcceptedWithTheSourceIdOfTheOtherRow()
    {
        const string Fields = "sprk_sourceid: { fn: source_key, args: [CLIENT_ID] }\n";
        var definition = Definition.ReplaceLineEndings("\n")
            .Replace(Fields, Fields + "        sprk_organizationname: { fn: trim, args: [NAME] }\n        sprk_organization_number: { fn: trim, args: [CODE] }\n", StringComparison.Ordinal)
            .Replace("sprk_assignedlawfirm1: { parent: clients, fn: parent_key,", "sprk_billingfirm: { parent: clients, matchOn: sprk_organizationname, fn: trim,", StringComparison.Ordinal)
            .TrimEnd('\n') + "\n    clients:\n      dedupe:\n        by_code: { key: [sprk_organization_number], withinSource: keepFirst, againstDataverse: skip }\n";
        using var sample = await ValidateSample.MappedAsync(definition: definition, firms: "CLIENT_ID,NAME,CODE\n91,10,7\n92,11,7\n");
        sample.Schema.Column(Clients, new ColumnMetadata("sprk_organizationname", "String", true, false, 100, IsValidForCreate: true));
        sample.Schema.Column(Clients, new ColumnMetadata("sprk_organization_number", "String", true, false, 100, IsValidForCreate: true));
        sample.Schema.Column(Matters, new ColumnMetadata("sprk_billingfirm", "Lookup", true, false, null, Targets: [Clients], IsValidForCreate: true));

        (await sample.ValidateAsync()).Should().BeNull();

        (await LinesAsync(sample, Clients)).Should().Equal("2 Drop");
        (await LinesAsync(sample, Matters)).Should().Equal("3 Repoint sprk_billingfirm1191sprk_sourceid");
        var stated = sample.Report()!.Value.Json["tables"]![Matters]!;
        var rows = await new AcceptedRows(new(sample.Job.Staging.Inner), new(sample.Job.Staging.Inner)).ReadAsync(
            StageFixture.BatchId, (await sample.MappingAsync())!, new StagedDecisionList(Matters, (string)stated["decisionsSha256"]!), default).ToListAsync();
        rows.Select(row => $"{row.Values["sprk_billingfirm"]} {row.Values.GetValueOrDefault("$parentby.sprk_billingfirm")}".TrimEnd())
            .Should().Equal("10", "10", "91 sprk_sourceid");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Validate_ALookupByAColumnWithAValueThatADroppedRowAndAnotherRowHave_BlocksOnlyWhenTheLookupIsGuarded(bool isGuarded)
    {
        const string Fields = "sprk_sourceid: { fn: source_key, args: [CLIENT_ID] }\n";
        var definition = Definition.ReplaceLineEndings("\n")
            .Replace(Fields, Fields + "        sprk_organizationname: { fn: trim, args: [NAME] }\n        sprk_organization_number: { fn: trim, args: [CODE] }\n", StringComparison.Ordinal)
            .Replace("sprk_assignedlawfirm1: { parent: clients, fn: parent_key,", "sprk_billingfirm: { parent: clients, matchOn: sprk_organizationname, fn: trim,", StringComparison.Ordinal)
            .TrimEnd('\n') + "\n    clients:\n      dedupe:\n        by_code: { key: [sprk_organization_number], withinSource: keepFirst, againstDataverse: skip }\n";
        using var sample = await ValidateSample.MappedAsync(definition: definition, firms: "CLIENT_ID,NAME,CODE\n91,10,7\n92,11,7\n93,11,8\n");
        sample.Schema.Column(Clients, new ColumnMetadata("sprk_organizationname", "String", true, false, 100, IsValidForCreate: true));
        sample.Schema.Column(Clients, new ColumnMetadata("sprk_organization_number", "String", true, false, 100, IsValidForCreate: true));
        sample.Schema.Column(Matters, new ColumnMetadata("sprk_billingfirm", "Lookup", true, false, null, Targets: [Clients], IsValidForCreate: true));
        if (isGuarded)
        {
            sample.Routes.Owners = response => response with
            {
                ConferringColumns = response.ConferringColumns!.ToDictionary(
                    table => table.Key, table => table.Key == Matters ? (IReadOnlyList<string>)["sprk_billingfirm"] : table.Value),
            };
        }

        (await sample.ValidateAsync()).Should().Be(isGuarded ? "ONBOARDING_VALIDATION_BLOCKED" : null);

        // An access-giving column that is filled by matchOn also blocks the section of the people.
        Blocking(sample).Should().Equal(isGuarded ? ["dedupe", "people"] : []);
        SectionCodes(sample).Should().Equal(isGuarded ? ["ONBOARDING_MATCH_UNCONFIRMED"] : []);
        var section = sample.Report()!.Value.Json["sections"]!["dedupe"]!;
        (section["unconfirmedKinds"]!["moved"]!.GetValue<int>(), section["movedOther"]!.GetValue<int>()).Should().Be(isGuarded ? (1, 0) : (0, 1));
        section["toConfirm"]!["entries"]!.AsArray().Select(pair => $"{pair!["table"]} {pair["row"]}>{pair["standingRow"]}")
            .Should().Equal(isGuarded ? [$"{Clients} 2>1"] : []);
        (await LinesAsync(sample, Matters)).Should().NotContain(line => line.Contains("Repoint", StringComparison.Ordinal));
    }

    /// <summary>Case 2 is case 1 once more, with another assigned person or none.</summary>
    [Theory]
    [InlineData("22", "24")]
    [InlineData("22", "")]
    [InlineData("", "24")]
    public async Task Validate_ADroppedRowWithAnotherAssignedPerson_BlocksUnderDedupe_AndNamesPairAndColumn(string standing, string dropped)
    {
        using var sample = await MappedAsync(
            cases: "CASE_ID,KIND,TITLE,OPENED,CLIENT,STATE,PERSON\n"
                + $"1,PAT,Zebra-Title,2026-02-01,10,OPEN,{standing}\n2,PAT,Zebra-Title,2026-02-01,10,OPEN,{dropped}\n",
            mattersByTitle: true);

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED");

        Blocking(sample).Should().Equal("dedupe");
        SectionCodes(sample).Should().Equal("ONBOARDING_MATCH_UNCONFIRMED");
        var section = sample.Report()!.Value.Json["sections"]!["dedupe"]!;
        section["unconfirmed"]!["entries"]!.ToJsonString().Should().Be(
            """[{"column":"sprk_assignedattorney1","kind":"differs","part":0,"row":2,"table":"sprk_matter"}]""");
        section["toConfirm"]!["entries"]!.ToJsonString().Should().Be(
            """[{"action":"drop","differsIn":{"entries":["sprk_assignedattorney1"],"total":1},"part":0,"row":2,"rule":"by_title","standingPart":0,"standingRow":1,"table":"sprk_matter"}]""");
        sample.Rows().Should().ContainSingle(row => row.Contains("ONBOARDING_MATCH_UNCONFIRMED", StringComparison.Ordinal))
            .Which.Should().Contain("sprk_assignedattorney1: this row and the one that stands for it differ.");
    }

    [Theory]
    [InlineData("keepFirst", "2")]
    [InlineData("keepLast", "1")]
    public async Task Validate_AnAccessGivingLookupThatADropMoves_BlocksUnderDedupe(string withinSource, string matter)
    {
        using var sample = await MappedAsync(withinSource, cases: Cases.Replace("Otter-Title-That-Is-Too-Long", "Otter-Title", StringComparison.Ordinal));

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED");

        Blocking(sample).Should().Equal("dedupe");
        SectionCodes(sample).Should().Equal("ONBOARDING_MATCH_UNCONFIRMED");
        sample.Rows().Select(row => row.Trim('"').Split("\",\"")).Where(cells => cells[6] == "ONBOARDING_MATCH_UNCONFIRMED").Select(cells => cells[3]).Should().Contain(matter);
        Counts(sample, Matters)[1].Should().Be(0);
    }

    [Fact]
    public async Task Validate_FlaggedRowsOfAnAllOrNothingTable_BlockUnderDedupe()
    {
        using var sample = await MappedAsync(withinSource: "flag");

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED");

        Blocking(sample).Should().Equal("dedupe");
        Counts(sample, People).Should().Equal(4, 2, 0, 0, 2, 2, 0);
        Counts(sample, Matters)[1].Should().Be(3, "the rows of cases 1, 2 and 5");
    }

    [Fact]
    public async Task Validate_AnUpdateByAKey_AndARecordOfAnotherLoad_AreCountedApart_AndEachBlocks()
    {
        using var byKey = await MappedAsync(againstDataverse: "update");
        AddRecord(byKey, null, "Gnu-Name", batch: null);
        using var ofAnother = await MappedAsync();
        AddRecord(ofAnother, "24", "Gnu-Name", Guid.NewGuid());

        foreach (var (sample, code, count) in new[]
                 {
                     (byKey, "ONBOARDING_RECORD_MATCHED", "updatesByKey"), (ofAnother, "onboarding.row_owned_by_other_batch", "updatesOfAnotherBatch"),
                 })
        {
            (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED");
            Blocking(sample).Should().Equal("dedupe");
            var section = sample.Report()!.Value.Json["sections"]!["dedupe"]!;
            SectionCodes(sample).Should().Contain(code);
            (await LinesAsync(sample, People)).Should().Contain(line => line.EndsWith(count == "updatesByKey" ? " Updateby_name" : " AnotherBatch", StringComparison.Ordinal));
            section["decided"]![People]![count]!.GetValue<int>().Should().Be(1);
            section["decided"]![People]!["updatesBySourceKey"]!.GetValue<int>().Should().Be(0);
            Counts(sample, People).Should().Equal(4, 0, 1, 0, 3, 2, 1);
        }
    }

    [Fact]
    public async Task Validate_AnAccessGivingColumnThatNamesASkippedPerson_BlocksUnderDedupeAndPeople()
    {
        using var sample = await MappedAsync(cases: Cases.Replace("SHUT,22", "SHUT,24", StringComparison.Ordinal));
        AddRecord(sample, null, "Gnu-Name", batch: null);

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED");

        Blocking(sample).Should().Equal("dedupe", "people");
        JsonNode section = sample.Report()!.Value.Json["sections"]!["dedupe"]!;
        SectionCodes(sample).Should().Equal("ONBOARDING_MATCH_UNCONFIRMED");
        section["unconfirmedKinds"]!["record"]!.GetValue<int>().Should().Be(1);
        section["toConfirm"]!["entries"]!.AsArray().Select(pair => (string)pair!["action"]!).Should().BeEquivalentTo("drop", "skip");
    }

    [Fact]
    public async Task Validate_WhenDataverseDoesNotAnswerAboutTheRecords_EndsWithoutAReport()
    {
        using var sample = await MappedAsync();
        sample.Schema.Reads = _ => throw new TimeoutException("Zebra-Title");

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_RECORDS_UNDECIDED");

        (sample.Report(), sample.Job.Status).Should().Be((null, ImportBatchStatus.Staged));
    }
}
