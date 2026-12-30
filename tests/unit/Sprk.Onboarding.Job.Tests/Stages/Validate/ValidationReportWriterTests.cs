using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.MappedRowsFixture;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The validation report (task 034): every member, one form for one content, the name and the note on the last validation.</summary>
public class ValidationReportWriterTests
{
    private static readonly Guid Run = Guid.Parse("03400000-0000-4000-8000-0000000000f1");
    private static readonly Guid Team = Guid.Parse("03400000-0000-4000-8000-0000000000A1");

    private readonly InMemoryStagingStore _staging = new();

    private static ValidationReportTable Counts() => new()
    {
        In = 12,
        Filtered = 2,
        Mapped = 10,
        Rejected = 3,
        Dropped = 2,
        Skipped = 1,
        Warned = 5,
        Creates = 3,
        Updates = 1,
        Live = 2,
        Baselined = 1,
        DontMonitor = 1,
        Decisions = new StagedDecisionList(Table, Hash),
        Accepted = new AcceptedRowsContent(4, Hash),
    };

    private static ValidationReport Report() => new()
    {
        BatchId = Batch,
        ExtractRunId = ExtractRun,
        MapRunId = MapRun,
        MappingVersion = 3,
        MappingHash = Hash,
        Blocked = false,
        BlockingChecks = [],
        NotBuilt = ["environment.role", "environment.automations"],
        NotRun = new Dictionary<string, string>(),
        TriggerPolicyHash = Hash,
        FallbackTeam = Team,
        FallbackTeamPeople = 2,
        Tables = new Dictionary<string, ValidationReportTable> { [Table] = Counts() },
        Sections = new Dictionary<string, JsonObject> { ["volume"] = new() { ["b"] = 1, ["a"] = 2 }, ["schema"] = [] },
        Profile = new Dictionary<string, JsonNode?> { ["generic"] = new JsonObject { ["sets"] = new JsonArray(1, 2) } },
        CheckedAtVerify = ["rule-b", "rule-a"],
        RowsCsv = new StagedRowsCsv(new StagedTextFile($"rows-{Hash}.csv", Hash), 8),
    };

    private static ValidationReport Blocked() => Report() with { Blocked = true, BlockingChecks = ["volume", "schema"], TriggerPolicyHash = null };

    private Task<string> WriteAsync(ValidationReport report, Guid? run = null, int maxBytes = ValidationOptions.DefaultMaxReportBytes) =>
        new ValidationReportWriter(_staging, Options.Create(new ValidationOptions { MaxReportBytes = maxBytes })).WriteAsync(report, run ?? Run, CancellationToken.None);

    private byte[] Stored(string hash) => _staging.Stored($"{Batch:D}/reports/validation-{hash}.json")!;

    private async Task<JsonObject> WrittenAsync(ValidationReport report) => JsonNode.Parse(Stored(await WriteAsync(report)))!.AsObject();

    // ---- members ----

    [Fact]
    public async Task EveryMember_IsInTheStoredBytes()
    {
        var hash = await WriteAsync(Report());

        Encoding.UTF8.GetString(Stored(hash)).Should().Be(
            "{\"batchId\":\"03400000-0000-4000-8000-0000000000b1\",\"blocked\":false,\"blockingChecks\":[],\"checkedAtVerify\":[\"rule-a\",\"rule-b\"],"
            + "\"extractRunId\":\"03400000-0000-4000-8000-0000000000c2\",\"fallbackTeam\":\"03400000-0000-4000-8000-0000000000a1\",\"fallbackTeamPeople\":2,"
            + "\"forTheApprover\":{\"sprk_matter\":{\"confirmedMatches\":null,\"decidedAtLoad\":null,\"externalAccessNotKnown\":null,\"filedInSecondPass\":null,"
            + "\"otherContacts\":null,\"otherTables\":null,\"rulesDecidedAtLoad\":null,\"severalParents\":null,\"underBatchParent\":null}},"
            + $"\"mapRunId\":\"03400000-0000-4000-8000-0000000000c1\",\"mappingHash\":\"{Hash}\",\"mappingVersion\":3,"
            + "\"notBuilt\":[\"environment.automations\",\"environment.role\"],\"notRun\":{},\"profile\":{\"generic\":{\"sets\":[1,2]}},"
            + $"\"rowsCsv\":{{\"name\":\"rows-{Hash}.csv\",\"rows\":8,\"sha256\":\"{Hash}\"}},\"schemaVersion\":1,"
            + "\"sections\":{\"schema\":{},\"volume\":{\"a\":2,\"b\":1}},"
            + $"\"tables\":{{\"sprk_matter\":{{\"accepted\":4,\"baselined\":1,\"contentSha256\":\"{Hash}\",\"creates\":3,\"decisionsSha256\":\"{Hash}\","
            + "\"decisionsTable\":\"d0123456789abcdef0123456789abcdef_sprk_matter\",\"dontMonitor\":1,\"dropped\":2,\"filtered\":2,\"in\":12,\"live\":2,\"mapped\":10,"
            + "\"mappedTable\":\"m034000000000400080000000000000c1_sprk_matter\",\"rejected\":3,\"skipped\":1,\"updates\":1,\"warned\":5}},"
            + $"\"triggerPolicyHash\":\"{Hash}\"}}");
        hash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Stored(hash))));
    }

    [Fact]
    public async Task ABlockedReportWithoutATeamAndWithoutRows_HasTheSameMembers()
    {
        var whole = await WrittenAsync(Report());

        var report = await WrittenAsync(Blocked() with
        {
            FallbackTeam = null,
            FallbackTeamPeople = null,
            NotRun = new Dictionary<string, string> { ["schema"] = "ONBOARDING_USERS_UNDECIDED" },
            Tables = new Dictionary<string, ValidationReportTable>(),
        });

        report.Select(member => member.Key).Should().Equal(whole.Select(member => member.Key));
        foreach (var member in new[] { "triggerPolicyHash", "fallbackTeam", "fallbackTeamPeople" })
        {
            report.TryGetPropertyValue(member, out var value).Should().BeTrue();
            value.Should().BeNull();
        }

        ((string?)report["notRun"]!["schema"]).Should().Be("ONBOARDING_USERS_UNDECIDED");
        report["blockingChecks"]!.ToJsonString().Should().Be("[\"schema\",\"volume\"]");
    }

    [Fact]
    public async Task ACountThatIsNotKnown_IsAMemberOfABlockedReport()
    {
        var counts = Counts() with { Creates = null, Live = null };

        var report = await WrittenAsync(Blocked() with { Tables = new Dictionary<string, ValidationReportTable> { [Table] = counts } });

        report["tables"]![Table]!.AsObject().Should().HaveCount(17).And.ContainKey("live").And.ContainKey("creates");
    }

    // ---- one form ----

    [Fact]
    public async Task TheSameParts_InAnotherOrder_AreTheSameBytes_AndAnotherRunChangesNothing()
    {
        var report = Report() with { Tables = new Dictionary<string, ValidationReportTable> { [Table] = Counts(), ["contact"] = Counts() with { Decisions = new("contact", Hash) } } };
        var first = await WriteAsync(report);

        var second = await WriteAsync(
            report with
            {
                NotBuilt = [.. report.NotBuilt.Reverse()],
                CheckedAtVerify = [.. report.CheckedAtVerify.Reverse()],
                Tables = new Dictionary<string, ValidationReportTable>(report.Tables.Reverse()),
                Sections = new Dictionary<string, JsonObject> { ["schema"] = [], ["volume"] = new() { ["a"] = 2, ["b"] = 1 } },
            },
            Guid.NewGuid());

        second.Should().Be(first);
        _staging.Names.Should().HaveCount(2, "the report stands once, beside the note");
    }

    [Fact]
    public async Task AnotherContent_StandsBesideTheFirst()
    {
        var first = await WriteAsync(Report());
        var content = Counts() with { Accepted = new AcceptedRowsContent(4, new string('0', 64)) };

        var second = await WriteAsync(Report() with { Tables = new Dictionary<string, ValidationReportTable> { [Table] = content } });

        second.Should().NotBe(first);
        Stored(first).Should().NotBeNull();
        Stored(second).Should().NotBeNull();
    }

    // ---- lists, profile, size ----

    [Theory]
    [InlineData(0, 0)]
    [InlineData(200, 200)]
    [InlineData(201, 200)]
    public async Task AListOfASection_HoldsAtMost200Entries_AndStatesHowManyThereAre(int entries, int kept)
    {
        var given = new JsonArray([.. Enumerable.Range(0, entries).Select(entry => (JsonNode)entry)]);
        var counted = new ReportList();
        Enumerable.Range(0, entries).ToList().ForEach(entry => counted.Add(entry));
        var sections = new Dictionary<string, JsonObject> { ["schema"] = new() { ["inner"] = new JsonObject { ["rows"] = given, ["counted"] = counted.ToJson() } } };

        var inner = (await WrittenAsync(Report() with { Sections = sections }))["sections"]!["schema"]!["inner"]!;

        foreach (var list in new[] { inner["rows"]!, inner["counted"]! })
        {
            ((long)list["total"]!, list["entries"]!.AsArray().Count).Should().Be((entries, kept));
        }

        inner["rows"]!.ToJsonString().Should().Be(inner["counted"]!.ToJsonString());
        given.Should().HaveCount(entries, "the check's own section stays as it was");
    }

    [Fact]
    public async Task AListWithinAnEntry_IsBoundedToo_AndAnObjectThatOnlyLooksLikeAListIsNone()
    {
        var long300 = () => new JsonArray([.. Enumerable.Range(0, 300).Select(entry => (JsonNode)entry)]);
        var sections = new Dictionary<string, JsonObject>
        {
            ["schema"] = new() { ["rows"] = new JsonArray(new JsonObject { ["columns"] = long300() }), ["fake"] = new JsonObject { ["total"] = 300, ["entries"] = long300() } },
        };

        var schema = (await WrittenAsync(Report() with { Sections = sections }))["sections"]!["schema"]!;

        schema["rows"]!["entries"]![0]!["columns"]!["entries"]!.AsArray().Should().HaveCount(200);
        schema["fake"]!["entries"]!["entries"]!.AsArray().Should().HaveCount(200);
    }

    [Fact]
    public async Task AProfileSectionOver512KiB_IsLeftOut_WithItsSizeAndHash()
    {
        static JsonNode Section(int bytes) => new string('x', bytes - 2); // with its quotes
        var report = Report() with { Profile = new Dictionary<string, JsonNode?> { ["fits"] = Section(512 * 1024), ["generic"] = Section((512 * 1024) + 1), ["none"] = null } };

        var profile = (await WrittenAsync(report))["profile"]!;

        ((string)profile["fits"]!).Should().HaveLength((512 * 1024) - 2);
        profile["none"].Should().BeNull();
        var hash = Convert.ToHexStringLower(SHA256.HashData(CanonicalJson.Write(Section((512 * 1024) + 1))));
        profile["generic"]!.ToJsonString().Should().Be($"{{\"bytes\":524289,\"omitted\":true,\"sha256\":\"{hash}\"}}");
    }

    [Fact]
    public async Task AReportOverTheLimit_IsRefused_AndNothingIsStored()
    {
        var size = Stored(await WriteAsync(Report())).Length;
        (await WriteAsync(Report(), maxBytes: size)).Should().NotBeEmpty();
        var before = _staging.Names;

        var act = () => WriteAsync(Report() with { CheckedAtVerify = ["another-one"] }, maxBytes: 100);

        (await act.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_REPORT_TOO_LARGE");
        _staging.Names.Should().Equal(before);
        await FluentActions.Awaiting(() => WriteAsync(Report(), maxBytes: size - 1)).Should().ThrowAsync<StageRefusedException>();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(ValidationOptions.MaxMaxReportBytes, true)]
    [InlineData(ValidationOptions.MaxMaxReportBytes + 1, false)]
    public void TheLimit_IsBounded(int maxBytes, bool isValid) =>
        new ValidationOptionsValidator().Validate(null, new ValidationOptions { MaxReportBytes = maxBytes }).Succeeded.Should().Be(isValid);

    // ---- the note ----

    [Fact]
    public async Task TheNote_NamesTheLastRunAndItsReport_AndIsReplaced()
    {
        await WriteAsync(Report());
        var other = Guid.Parse("03400000-0000-4000-8000-0000000000f2");

        var hash = await WriteAsync(Blocked(), other);

        Encoding.UTF8.GetString(_staging.Stored($"{Batch:D}/reports/validation-latest.json")!).Should().Be(
            $"{{\"blocked\":true,\"blockingChecks\":[\"schema\",\"volume\"],\"reportHash\":\"{hash}\",\"validateRunId\":\"{other:D}\"}}");
    }

    // ---- parts that contradict each other ----

    public static TheoryData<string> Contradictions() =>
    new() {
        "blocked without a reason", "a blocking check in a report that does not block", "a check that did not run", "no policy", "a policy that is no hash",
        "a policy in a blocked report", "people without a team", "a team without people", "a team with an unknown count", "the empty team", "decisions of another table",
        "accepted rows that are not left", "an unknown count", "a mapping without a hash", "no batch",
    };

    [Theory]
    [MemberData(nameof(Contradictions))]
    public async Task PartsThatContradictEachOther_AreRefused_AndNothingIsStored(string what)
    {
        static ValidationReport With(ValidationReportTable counts) => Report() with { Tables = new Dictionary<string, ValidationReportTable> { [Table] = counts } };
        var report = what switch
        {
            "blocked without a reason" => Blocked() with { BlockingChecks = [], NotBuilt = [] },
            "a blocking check in a report that does not block" => Report() with { BlockingChecks = ["schema"] },
            "a check that did not run" => Report() with { NotRun = new Dictionary<string, string> { ["schema"] = "x" } },
            "no policy" => Report() with { TriggerPolicyHash = null },
            "a policy that is no hash" => Report() with { TriggerPolicyHash = Hash.ToUpperInvariant() },
            "a policy in a blocked report" => Blocked() with { TriggerPolicyHash = Hash },
            "people without a team" => Blocked() with { FallbackTeam = null },
            "a team without people" => Report() with { FallbackTeamPeople = 0 },
            "a team with an unknown count" => Report() with { FallbackTeamPeople = null },
            "the empty team" => Report() with { FallbackTeam = Guid.Empty },
            "decisions of another table" => With(Counts() with { Decisions = new StagedDecisionList("contact", Hash) }),
            "accepted rows that are not left" => With(Counts() with { Accepted = new AcceptedRowsContent(5, Hash) }),
            "an unknown count" => With(Counts() with { Live = null }),
            "a mapping without a hash" => Report() with { MappingHash = "x" },
            _ => Report() with { BatchId = Guid.Empty },
        };

        await FluentActions.Awaiting(() => WriteAsync(report)).Should().ThrowAsync<ArgumentException>();
        _staging.Names.Should().BeEmpty();
    }
}
