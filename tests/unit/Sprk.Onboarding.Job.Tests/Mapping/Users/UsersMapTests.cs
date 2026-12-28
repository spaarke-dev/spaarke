using System.Net;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping.Users;

/// <summary>Task 035 (spec FR-10): source users become people, and no person is guessed.</summary>
public sealed class UsersMapTests : IDisposable
{
    private static readonly Guid Batch = Guid.Parse("03500000-0000-4000-8000-000000000001");
    private static readonly Guid MapRun = Guid.Parse("03500000-0000-4000-8000-0000000000a1");
    private static readonly Guid LaterMapRun = Guid.Parse("03500000-0000-4000-8000-0000000000a2");

    private readonly MappingFixture _fixture = new();
    private readonly PersonAnswersRoute _route = new();
    private readonly UsersMapResolver _users;
    private readonly UserMapCounts _counts = new();

    public UsersMapTests() => _users = new(_route.Client(_fixture.Logs), _fixture.Staging, _fixture.Logs.For<UsersMapResolver>());

    public void Dispose() => _fixture.Dispose();

    private MappingDefinition Definition(IEnumerable<string> map, string policy = "{ kind: contact }")
    {
        var result = _fixture.Loader.Load(Yaml(map, policy));
        result.Errors.Should().BeEmpty();
        return result.Definition!;
    }

    private static string Yaml(IEnumerable<string> map, string policy) => $$"""
            mapping:
              name: Sample users
              source: { system: legacy-ipms, format: csv }
              entities:
                matters:
                  table: sprk_matter
                  source: CASES
                  fields:
                    sprk_sourceid: { fn: source_key, args: [CASE_ID] }
                    sprk_assignedattorney1: { fn: user_ref, args: [ATTORNEY] }
              users:
                departedPolicy: {{policy}}
                map:
            {{string.Join("\n", map.Select(entry => "      " + entry))}}
            """;

    private static string User(string name, string? upn = null) => $"{name}: {{ kind: systemuser, upn: {upn ?? Upn(name)} }}";

    private static string Upn(string name) => name.ToLowerInvariant() + "@example.test";

    private Task<IReadOnlyDictionary<string, UserOutcome>> PrepareAsync(
        MappingDefinition definition, OwnerAnswerUse use = OwnerAnswerUse.Write) =>
        _users.PrepareAsync(definition, Batch, MapRun, use, CancellationToken.None);

    private List<(string? Upn, string? SourceKey)> Asked =>
        [.. _route.Calls.SelectMany(call => call.Request.Entries).Select(entry => (entry.Upn, entry.SourceKey))];

    private TransformResult Apply(object? value) => new UserRefFunction(_users, _counts).Apply([value]);

    private string SourceKeyOf(params object?[] values) => (string)_fixture.Functions.Find("source_key")!.Apply(values).Value!;

    [Fact]
    public async Task PrepareAsync_UserWithALinkedContact_GivesThatContactAndTheUserAsCreator()
    {
        var (contact, user) = (Guid.NewGuid(), Guid.NewGuid());
        _route.Resolved("a.able@example.test", contact, user);

        var outcomes = await PrepareAsync(Definition([User("ABLE", "a.able@example.test")]));

        outcomes["able"].Should().Be(new UserOutcome(contact, null, user, null));
        Apply(" Able ").Value.Should().Be(contact);
        _users.CreatorOf("ABLE").Should().Be(new CreatorAnswer(user, null));
        _route.Calls.Should().ContainSingle().Which.Address.Should().EndWith($"/batches/{Batch:D}/person-answers");
    }

    [Fact]
    public async Task PrepareAsync_UserThatCannotBeTaken_HasItsCode()
    {
        var acting = new[] { "None", "Shared", "Old", "Differs" }.ToDictionary(name => name, _ => Guid.NewGuid());
        _route.Refused(Upn("Off"), "user-disabled");
        _route.Refused(Upn("None"), "user-without-contact", acting["None"]);
        _route.Refused(Upn("Shared"), "user-contact-shared", acting["Shared"]);
        _route.Refused(Upn("Old"), "user-contact-inactive", acting["Old"]);
        _route.Refused(Upn("Differs"), "user-contact-differs", acting["Differs"]);

        var outcomes = await PrepareAsync(Definition(
            new[] { "Gone", "Off", "None", "Shared", "Old", "Differs" }.Select(name => User(name))));

        outcomes.ToDictionary(outcome => outcome.Key, outcome => outcome.Value.Code).Should().Equal(new Dictionary<string, string?>
        {
            ["Gone"] = "user-not-usable",
            ["Off"] = "user-disabled",
            ["None"] = "user-without-contact",
            ["Shared"] = "user-contact-shared",
            ["Old"] = "user-contact-inactive",
            ["Differs"] = "user-contact-differs",
        });
        outcomes.Values.Should().OnlyContain(outcome => outcome.Value == null);
        _users.CreatorOf("Gone").Should().Be(new CreatorAnswer(null, "user-not-usable"));
        _users.CreatorOf("Off").Should().Be(new CreatorAnswer(null, "user-disabled"));

        // A contact's problem leaves the question who created a record.
        acting.Should().OnlyContain(user => _users.CreatorOf(user.Key) == new CreatorAnswer(user.Value, null));
        var failed = Apply("None");
        (failed.ErrorCode, failed.Value, failed.Reason).Should().Be(("user-without-contact", null, "The user is linked to no contact."));
    }

    [Fact]
    public async Task PrepareAsync_ContactAndDepartedEntries_GiveTheKeyThatSourceKeyGives()
    {
        _route.Resolved("P-100", Guid.NewGuid());
        var hashed = SourceKeyOf("ep", "P-200"); // the route does not find it yet
        hashed.Should().NotContain("P-200", "several values are hashed");

        var outcomes = await PrepareAsync(Definition(
        [
            "AOLD: { kind: contact, sourceKey: P-100 }",
            "BGONE: { kind: departed, sourceKey: [ep, P-200] }",
        ]));

        outcomes["AOLD"].Should().Be(new UserOutcome("P-100", null, null, "creator-contact"));
        outcomes["BGONE"].Should().Be(new UserOutcome(hashed, null, null, "creator-departed", false), "a contact that is not there yet is no error of the map");
        Apply("bgone").Value.Should().Be(hashed);
        Asked.Should().Equal((null, "P-100"), (null, hashed));
    }

    [Fact]
    public async Task PrepareAsync_ContactThatCannotStandForThePerson_IsRefused()
    {
        _route.Refused("P-1", "contact-linked");
        _route.Refused("P-2", "contact-inactive");

        var outcomes = await PrepareAsync(Definition(
        [
            "LINKED: { kind: contact, sourceKey: P-1 }",
            "OLD: { kind: contact, sourceKey: P-2 }",
            "GONE: { kind: departed, sourceKey: P-1 }",
        ]));

        outcomes["LINKED"].Should().Be(new UserOutcome(null, "contact-linked", null, "creator-contact"));
        outcomes["OLD"].Should().Be(new UserOutcome(null, "contact-inactive", null, "creator-contact"));
        outcomes["GONE"].Should().Be(new UserOutcome(null, "contact-linked", null, "creator-departed"));
        Apply("LINKED").Reason.Should().Be("The entry names the contact of an enabled user.");
    }

    [Fact]
    public async Task PrepareAsync_PlaceholderPolicy_GivesDepartedPeopleTheStandInAndNoCreator()
    {
        var contact = Guid.NewGuid();
        _route.Resolved("departed@example.test", contact, Guid.NewGuid());
        _route.Refused("P-1", "contact-linked");
        _route.Refused("P-2", "contact-inactive");

        var outcomes = await PrepareAsync(Definition(
        [
            "LINKED: { kind: departed, sourceKey: P-1 }",
            "OLD: { kind: departed, sourceKey: P-2 }",
            "GONE: { kind: departed, sourceKey: P-200 }",
            "NOKEY: { kind: departed }",
            User("STANDIN", "Departed@Example.Test"),
        ], "{ kind: placeholder, upn: departed@example.test }"));

        outcomes["LINKED"].Should().Be(new UserOutcome(null, "contact-linked", null, "creator-departed"), "the person still has an enabled user");
        foreach (var name in new[] { "OLD", "GONE", "NOKEY" })
        {
            outcomes[name].Should().Be(new UserOutcome(contact, null, null, "creator-departed"));
        }

        outcomes["STANDIN"].Should().Be(new UserOutcome(contact, null, null, "creator-placeholder"));
        _users.CreatorOf("standin").UserId.Should().BeNull("an owner is never guessed from the placeholder");
    }

    [Fact]
    public async Task PrepareAsync_PlaceholderThatCannotBeTaken_FailsDepartedRows()
    {
        _route.Refused("departed@example.test", "user-disabled");

        var outcomes = await PrepareAsync(Definition(["CGONE: { kind: departed }"], "{ kind: placeholder, upn: departed@example.test }"));

        outcomes["CGONE"].Should().Be(new UserOutcome(null, "user-disabled", null, "creator-departed"));
    }

    [Fact]
    public async Task CreatorOf_NoUser_SaysWhy()
    {
        await PrepareAsync(Definition([User("ABLE")]));

        _users.CreatorOf(null).Should().Be(new CreatorAnswer(null, "creator-blank"));
        _users.CreatorOf("  ").Should().Be(new CreatorAnswer(null, "creator-blank"));
        _users.CreatorOf("NOBODY").Should().Be(new CreatorAnswer(null, "user-unmapped"));
    }

    [Theory]
    [InlineData("able@example.test")]
    [InlineData("P-1")]
    [InlineData("departed@example.test")]
    public async Task PrepareAsync_OneEntryUndecided_StopsTheStageAndKeepsNoOutcome(string undecided)
    {
        _route.Resolved("able@example.test", Guid.NewGuid(), Guid.NewGuid());
        _route.Resolved("departed@example.test", Guid.NewGuid(), Guid.NewGuid());
        var definition = Definition(
            [User("ABLE"), "AOLD: { kind: contact, sourceKey: P-1 }", "GONE: { kind: departed }"],
            "{ kind: placeholder, upn: departed@example.test }");
        await PrepareAsync(definition);
        Apply("ABLE").ErrorCode.Should().BeNull();
        _route.Undecided(undecided);

        var refused = await FluentActions.Awaiting(() => PrepareAsync(definition)).Should().ThrowAsync<StageRefusedException>();

        refused.Which.Code.Should().Be("ONBOARDING_USERS_UNDECIDED");
        FluentActions.Invoking(() => Apply("ABLE")).Should().Throw<InvalidOperationException>("an outcome of an earlier run is not kept");
        FluentActions.Invoking(() => _users.CreatorOf("ABLE")).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task PrepareAsync_CallRefused_StopsTheStage()
    {
        _route.Resolved(Upn("ABLE"), Guid.NewGuid(), Guid.NewGuid());
        _route.Failures.Enqueue(HttpStatusCode.NotFound);

        (await FluentActions.Awaiting(() => PrepareAsync(Definition([User("ABLE")]))).Should().ThrowAsync<StageRefusedException>())
            .Which.Code.Should().Be("ONBOARDING_USERS_UNDECIDED");
    }

    [Fact]
    public async Task PrepareAsync_BatchNotLoading_CountsForThePreviewOnly()
    {
        _route.BatchStatus = OwnerAnswersContract.StagedStatus;
        _route.Resolved(Upn("ABLE"), Guid.NewGuid(), Guid.NewGuid());
        var definition = Definition([User("ABLE")]);

        (await PrepareAsync(definition, OwnerAnswerUse.Preview))["ABLE"].Code.Should().BeNull();
        await FluentActions.Awaiting(() => PrepareAsync(definition)).Should().ThrowAsync<StageRefusedException>();

        FluentActions.Invoking(() => Apply("ABLE")).Should().Throw<InvalidOperationException>("a preview's outcome does not serve a load");
    }

    [Fact]
    public async Task PrepareAsync_RunAgain_ReplacesEveryOutcome()
    {
        _route.Resolved(Upn("ABLE"), Guid.NewGuid(), Guid.NewGuid());
        var definition = Definition([User("ABLE")]);
        await PrepareAsync(definition);
        Apply("ABLE").ErrorCode.Should().BeNull();

        _route.Refused(Upn("ABLE"), "user-disabled");
        await PrepareAsync(definition);

        Apply("ABLE").ErrorCode.Should().Be("user-disabled");
        _users.CreatorOf("ABLE").Should().Be(new CreatorAnswer(null, "user-disabled"));
    }

    [Fact]
    public async Task PrepareAsync_ManyUsers_AsksInCallsOfTheRoutesSize()
    {
        var names = Enumerable.Range(0, 450).Select(n => $"U{n:000}").ToList();
        names.ForEach(name => _route.Resolved(Upn(name), Guid.NewGuid(), Guid.NewGuid()));

        var outcomes = await PrepareAsync(Definition(names.Select(name => User(name))));

        outcomes.Values.Should().HaveCount(450).And.OnlyContain(outcome => outcome.Code == null);
        _route.Calls.Select(call => call.Request.Entries.Count).Should().Equal(200, 200, 50);
    }

    [Theory]
    [InlineData("\"a\\u0007@example.test\"")]
    [InlineData("long")]
    public void Load_NameTheRouteWouldRefuse_IsAnErrorOfTheFile(string upn)
    {
        var name = upn == "long" ? new string('a', 257) : upn;

        foreach (var (entry, policy, line) in new[]
        {
            ($"ABLE: {{ kind: systemuser, upn: {name} }}", "{ kind: contact }", 14),
            ("GONE: { kind: departed }", $"{{ kind: placeholder, upn: {name} }}", 12),
        })
        {
            _fixture.Loader.Load(Yaml([entry], policy)).Errors.Should().ContainSingle(error => error.Line == line)
                .Which.Reason.Should().StartWith("This is no user principal name");
        }
    }

    [Fact]
    public async Task PrepareAsync_DefinitionWithoutUsers_AsksNothing()
    {
        var definition = Definition([User("ABLE")]) with { Users = null };

        (await PrepareAsync(definition)).Should().BeEmpty();

        _route.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_BlankGivesNull_AndAnUnmappedUserFailsTheField()
    {
        await PrepareAsync(Definition([User("ABLE")]));

        foreach (var value in new[] { null, "", "  " })
        {
            Apply(value).Should().Be(TransformResult.Of(null));
        }

        var failed = Apply("NOBODY");

        (failed.ErrorCode, failed.Value, failed.Reason).Should()
            .Be(("user-unmapped", null, "The source user is not in the users map."));
    }

    [Fact]
    public async Task Check_UsersTheRunCouldNotTake_AreCountedByCodeAndBlock()
    {
        _route.Refused(Upn("None"), "user-without-contact", Guid.NewGuid());
        await PrepareAsync(Definition([User("None")]));
        Apply("None");
        Apply("none ");
        Apply("zed");
        Apply("Amy");

        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);
        var result = await CheckAsync();

        result.Blocks.Should().BeTrue();
        result.Content.ToJsonString().Should().Be(
            """{"user-unmapped":[{"user":"Amy","count":1},{"user":"zed","count":1}],"user-without-contact":[{"user":"None","count":2}]}""");
    }

    [Fact]
    public async Task Check_MoreUsersThanAreKept_CountsTheRowsOfTheOthersPerCode_AndStillBlocks()
    {
        _route.Refused(Upn("None"), "user-without-contact", Guid.NewGuid());
        await PrepareAsync(Definition([User("None")]));
        for (var i = 1; i <= 10_001; i++)
        {
            Apply(FormattableString.Invariant($"u{i:D5}"));
        }

        Apply("U10001"); // not kept
        Apply("U00001"); // kept
        Apply("None"); // a code of its own

        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);
        var result = await CheckAsync();

        result.Blocks.Should().BeTrue();
        var users = result.Content["user-unmapped"]!.AsArray();
        users.Should().HaveCount(10_000);
        users[0]!.ToJsonString().Should().Be("""{"user":"u00001","count":2}""");
        users.Sum(user => (long)user!["count"]!).Should().Be(10_003 - 2, "with the rows left out it is every row");
        result.Content["user-without-contact"]!.ToJsonString().Should().Be("""[{"user":"None","count":1}]""");
        result.Content["leftOut"]!.ToJsonString().Should().Be("""{"user-unmapped":2}""");
    }

    [Fact]
    public async Task Check_ALongUser_IsKeptShortened_AndSaysSo()
    {
        await PrepareAsync(Definition([User("ABLE")]));
        Apply(new string('u', 257));

        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);

        (await CheckAsync()).Content.ToJsonString().Should().Be(
            $$"""{"user-unmapped":[{"user":"{{new string('u', 256)}}","count":1,"shortened":true}]}""");
    }

    [Fact]
    public async Task Check_EveryUserTaken_DoesNotBlock()
    {
        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);

        var result = await CheckAsync();

        (result.Blocks, result.Content.ToJsonString()).Should().Be((false, "{}"));
    }

    [Fact]
    public async Task Check_CountsNotWritten_IsRefused()
    {
        var refused = await FluentActions.Awaiting(CheckAsync).Should().ThrowAsync<StageRefusedException>();

        refused.Which.Code.Should().Be(StageCodes.StagedRowsDiffer);
    }

    [Fact]
    public async Task Logs_HoldCodesAndCounts_NeverAPerson()
    {
        var (contact, user) = (Guid.NewGuid(), Guid.NewGuid());
        _route.Resolved(Upn("Quill"), contact, user);
        _route.Refused(Upn("None"), "user-without-contact", user);

        await PrepareAsync(Definition([User("Quill"), User("None"), "AOLD: { kind: contact, sourceKey: P-100 }"]));
        Apply("None");
        _route.Undecided(Upn("Quill"));
        await FluentActions.Awaiting(() => PrepareAsync(Definition([User("Quill")]))).Should().ThrowAsync<StageRefusedException>();

        _fixture.Logs.Lines.Should().NotBeEmpty().And.OnlyContain(line =>
            !line.Contains("example.test", StringComparison.OrdinalIgnoreCase) && !line.Contains("Quill", StringComparison.Ordinal)
            && !line.Contains("AOLD", StringComparison.Ordinal) && !line.Contains("P-100", StringComparison.Ordinal)
            && !line.Contains(contact.ToString(), StringComparison.OrdinalIgnoreCase)
            && !line.Contains(user.ToString(), StringComparison.OrdinalIgnoreCase));
        _fixture.Logs.Lines.Should().Contain("Users resolved: 3 source user(s); not usable: user-without-contact=1.")
            .And.Contain("Users not resolved: 1 of 1 undecided (ONBOARDING_USERS_UNDECIDED): cause-unknown=1. The server gave no usable answer: when a call failed, its log line above says why. Correct that before the stage runs again.");
    }

    [Fact]
    public async Task PrepareAsync_EntriesUndecided_StandWithTheirCauseInABlockingReportSection()
    {
        _route.Resolved(Upn("ABLE"), Guid.NewGuid(), Guid.NewGuid());
        _route.Undecided(Upn("HALF"), "record-incomplete");
        _route.Undecided(Upn("MASKED"), "read-unproven");
        _route.Undecided("P-1", "read-failed");
        _route.Undecided("P-2", "another-word");
        _route.Undecided("P-3", "read-failed");
        _route.Undecided("departed@example.test", "configuration");
        await _fixture.Staging.WriteRowsAsync(
            Batch, StagingArea.Mapped, StagingPaths.MappedTable(MapRun, UserMapCounts.StagedTable), 0, Rows(), overwrite: true, CancellationToken.None);

        await FluentActions.Awaiting(() => PrepareAsync(Definition(
        [
            User("ABLE"), User("HALF"), User("MASKED"), "AOLD: { kind: contact, sourceKey: P-1 }", "BOLD: { kind: contact, sourceKey: P-2 }",
            "GONE: { kind: departed, sourceKey: P-3 }", "LEFT: { kind: departed }",
        ], "{ kind: placeholder, upn: departed@example.test }"))).Should().ThrowAsync<StageRefusedException>();

        var result = await CheckAsync();
        result.Blocks.Should().BeTrue();
        result.Content.ToJsonString().Should().Be(
            """{"cause-unknown":[{"user":"BOLD"}],"configuration":[{"user":"departedPolicy"}],"read-failed":[{"user":"AOLD"},{"user":"GONE"}]"""
            + ""","read-unproven":[{"user":"MASKED"}],"record-incomplete":[{"user":"HALF"}]}""");
        _fixture.Logs.Lines.Should().Contain(
            "Users not resolved: 6 of 7 undecided (ONBOARDING_USERS_UNDECIDED): cause-unknown=1, configuration=1, read-failed=2, read-unproven=1, "
            + "record-incomplete=1. The report's section unresolvedUsers names what to repair before the stage runs again.");
        _fixture.Logs.Lines.Should().NotContain(line => line.Contains("HALF", StringComparison.OrdinalIgnoreCase) || line.Contains("P-1", StringComparison.Ordinal));

        // A later run that maps its rows has counts of its own.
        await _counts.WriteAsync(_fixture.Staging, Batch, LaterMapRun, CancellationToken.None);
        (await CheckAsync(LaterMapRun)).Blocks.Should().BeFalse();
        (await CheckAsync()).Blocks.Should().BeTrue();

        static async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> Rows()
        {
            yield return new Dictionary<string, object?> { [UserMapCounts.RowsColumn] = 0L };
            await Task.CompletedTask;
        }
    }

    [Fact]
    public async Task PrepareAsync_NoAnswerAtAll_NamesEveryEntryAndPointsToTheFailedCall()
    {
        _route.Failures.Enqueue(HttpStatusCode.NotFound);

        await FluentActions.Awaiting(() => PrepareAsync(Definition([User("ABLE"), "AOLD: { kind: contact, sourceKey: P-1 }"])))
            .Should().ThrowAsync<StageRefusedException>();

        (await CheckAsync()).Content.ToJsonString().Should().Be("""{"cause-unknown":[{"user":"ABLE"},{"user":"AOLD"}]}""");
        _fixture.Logs.Lines.Should().Contain(line => line.Contains("cause-unknown=2. The server gave no usable answer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("read-failed", true)]
    [InlineData("cause-unknown", false)]
    [InlineData("read-unproven", false)]
    [InlineData("configuration", false)]
    [InlineData("record-incomplete", false)]
    public void OnlyAFailedRead_MayPassByItself(string cause, bool isPassing) => UserCodes.IsPassing(cause).Should().Be(isPassing);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task PrepareAsync_WhetherExternalAccessWasRemoved_StandsBesideTheValue(bool? removed)
    {
        _route.Resolved(Upn("ABLE"), Guid.NewGuid(), Guid.NewGuid(), removed);
        _route.Resolved("P-1", Guid.NewGuid(), removed: removed);
        _route.Resolved("departed@example.test", Guid.NewGuid(), Guid.NewGuid(), removed);
        _route.Refused(Upn("NONE"), "user-without-contact", Guid.NewGuid());
        string[] map = [User("ABLE"), "AOLD: { kind: contact, sourceKey: P-1 }", "NEW: { kind: contact, sourceKey: P-2 }", User("NONE"), "GONE: { kind: departed }"];

        var outcomes = await PrepareAsync(Definition(map, "{ kind: placeholder, upn: departed@example.test }"));

        outcomes.ToDictionary(outcome => outcome.Key, outcome => outcome.Value.ExternalAccessRemoved).Should().Equal(new Dictionary<string, bool?>
        {
            ["ABLE"] = removed,
            ["AOLD"] = removed,
            ["NEW"] = false,
            ["NONE"] = null,
            ["GONE"] = removed,
        });
        outcomes.Values.Count(outcome => outcome.Code is null).Should().Be(4, "it refuses nothing");
    }

    [Fact]
    public async Task CheckAsync_TheMapRunWroteNoCounts_ThrowsThoughAnOlderRunDid()
    {
        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);

        var check = () => CheckAsync(LaterMapRun);

        (await check.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.StagedRowsDiffer);
    }

    [Fact]
    public async Task Check_Guests_AreListedByEntry_AndBlockNothing()
    {
        const string Guest = "zoe_partner.test#EXT#@example.test";
        const string Placeholder = "left_partner.test#ext#@example.test";
        _route.Resolved(Guest, Guid.NewGuid(), Guid.NewGuid());
        _route.Resolved(Placeholder, Guid.NewGuid(), Guid.NewGuid());
        _route.Refused("off_partner.test#EXT#@example.test", "user-disabled");
        var definition = Definition(
            [User("ZOE", Guest), User("Amy", Guest), User("OFF", "off_partner.test#EXT#@example.test"), User("ABLE"), "GONE: { kind: departed }"],
            $"{{ kind: placeholder, upn: '{Placeholder}' }}");
        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);

        var result = await CheckAsync(MapRun, definition);

        (result.Blocks, result.Content.ToJsonString()).Should().Be((false, """{"guests":["Amy","ZOE","departedPolicy"]}"""));
        Asked.Select(entry => entry.Upn).Should().BeEquivalentTo([Guest, "off_partner.test#EXT#@example.test", Placeholder], "nobody else is asked about again");
    }

    [Fact]
    public async Task Check_AGuestWhoIsNotTold_BlocksWithTheCause()
    {
        _route.Undecided("zoe_partner.test#EXT#@example.test", "read-failed");
        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);

        var result = await CheckAsync(MapRun, Definition([User("ZOE", "zoe_partner.test#EXT#@example.test")]));

        (result.Blocks, result.Content.ToJsonString()).Should().Be((true, """{"read-failed":[{"user":"ZOE"}]}"""));
    }

    [Fact]
    public async Task Check_WithoutAGuest_OrAfterAStop_AsksNobody()
    {
        await _counts.WriteAsync(_fixture.Staging, Batch, MapRun, CancellationToken.None);

        await CheckAsync(MapRun, Definition([User("ABLE")]));
        await CheckAsync(
            MapRun, Definition([User("ZOE", "zoe_partner.test#EXT#@example.test")]), new MappingStop(UserCodes.Undecided, [], new Dictionary<string, long>(), []));

        _route.Calls.Should().BeEmpty();
    }

    private Task<ValidationCheckResult> CheckAsync() => CheckAsync(MapRun);

    private Task<ValidationCheckResult> CheckAsync(Guid mapRun, MappingDefinition? definition = null, MappingStop? stop = null) =>
        new UnresolvedUsersCheck(_fixture.Staging, _route.Client(_fixture.Logs)).CheckAsync(
            ValidationContexts.Of(Batch, mapRun, definition, stop),
            _ => throw new InvalidOperationException("The failed field is the map stage's finding."), CancellationToken.None);
}
