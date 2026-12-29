using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Stages.Validate;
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

    private static async Task<ValidateSample> MappedAsync(string withinSource = "keepFirst", string againstDataverse = "skip", string cases = Cases, string persons = Persons)
    {
        var definition = Definition.ReplaceLineEndings("\n")
            .Replace("sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }\n",
                "sprk_assignedlawfirm1: { parent: clients, fn: parent_key, args: [CLIENT] }\n      sprk_assignedattorney1: { parent: people, fn: parent_key, args: [PERSON] }\n",
                StringComparison.Ordinal)
            .TrimEnd('\n') + $"\n      dedupe:\n        by_name: {{ key: [lastname], withinSource: {withinSource}, againstDataverse: {againstDataverse} }}\n";
        var sample = await ValidateSample.MappedAsync(cases, persons, definition);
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
            .Select(line => $"{line.Position.RowNumber} {line.Action} {line.RecordId}{line.RowVersion}{line.Column}{line.From}{line.To}".TrimEnd())];
    }

    private static int[] Counts(ValidateSample sample, string table) =>
        [.. new[] { "mapped", "rejected", "dropped", "skipped", "accepted", "creates", "updates" }
            .Select(count => sample.Report()!.Value.Json["tables"]![table]![count]!.GetValue<int>())];

    private static string[] Blocking(ValidateSample sample) =>
        [.. sample.Report()!.Value.Json["blockingChecks"]!.AsArray().Select(name => (string)name!)];

    [Fact]
    public async Task Validate_DroppedSkippedMatchedAndRepointedRows_StandAlikeInEveryPartOfTheReport()
    {
        using var sample = await MappedAsync();
        var own = AddRecord(sample, "22", "Newt-Name", StageFixture.BatchId);
        var other = AddRecord(sample, null, "gnu name", batch: null);

        (await sample.ValidateAsync()).Should().BeNull();

        var report = sample.Report()!.Value;
        Counts(sample, People).Should().Equal(4, 0, 1, 1, 2, 1, 1);
        Counts(sample, Matters).Should().Equal(4, 1, 0, 0, 3, 3, 0);
        (await LinesAsync(sample, People)).Should().Equal($"2 Match {own.Id}1000", "3 Drop", $"4 Skip {other.Id}1001");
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
    public async Task Validate_ADroppedRowWithARecordOfItsOwn_HasOnlyTheLineThatDropsIt()
    {
        using var sample = await MappedAsync();
        AddRecord(sample, "23", "Newt-Name", StageFixture.BatchId);

        await sample.ValidateAsync();

        (await LinesAsync(sample, People)).Should().Equal("3 Drop");
        Counts(sample, People).Should().Equal(4, 0, 1, 0, 3, 3, 0);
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
            ((string)section["codes"]!["entries"]![0]!).Should().Be(code);
            section["decided"]![People]![count]!.GetValue<int>().Should().Be(1);
            section["decided"]![People]!["updatesBySourceKey"]!.GetValue<int>().Should().Be(0);
            Counts(sample, People).Should().Equal(4, 0, 1, 0, 3, 2, 1);
        }
    }

    [Fact]
    public async Task Validate_AnAccessGivingColumnThatNamesASkippedPerson_BlocksUnderDedupe()
    {
        using var sample = await MappedAsync(cases: Cases.Replace("SHUT,22", "SHUT,24", StringComparison.Ordinal));
        AddRecord(sample, null, "Gnu-Name", batch: null);

        (await sample.ValidateAsync()).Should().Be("ONBOARDING_VALIDATION_BLOCKED");

        Blocking(sample).Should().Equal("dedupe");
        JsonNode section = sample.Report()!.Value.Json["sections"]!["dedupe"]!;
        ((string)section["codes"]!["entries"]![0]!).Should().Be("ONBOARDING_MATCH_UNCONFIRMED");
        section["toConfirm"]!["total"]!.GetValue<int>().Should().Be(1);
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
