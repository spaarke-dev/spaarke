using FluentAssertions;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping.Users;

/// <summary>Task 035 (spec FR-10): source users become people, and no person is guessed.</summary>
public sealed class UsersMapTests : IDisposable
{
    private static readonly Guid Batch = Guid.Parse("03500000-0000-4000-8000-000000000001");

    private readonly MappingFixture _fixture = new();
    private readonly UsersDirectory _directory = new();
    private readonly UsersMapResolver _users;
    private readonly UserMapCounts _counts = new();

    public UsersMapTests() => _users = Resolver(_directory);

    public void Dispose()
    {
        _directory.Dataverse.Writes.Should().BeEmpty("the users map only reads (FR-01)");
        _fixture.Dispose();
    }

    private UsersMapResolver Resolver(ICustomerUnitRule units) =>
        new(_directory.Dataverse, _fixture.Get<TableDescriptorRegistry>(), units, _fixture.Logs.For<UsersMapResolver>());

    private MappingDefinition Definition(IEnumerable<string> map, string policy = "{ kind: contact }")
    {
        var yaml = $$"""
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
        var result = _fixture.Loader.Load(yaml);
        result.Errors.Should().BeEmpty();
        return result.Definition!;
    }

    private static string User(string name, string? upn = null) => $"{name}: {{ kind: systemuser, upn: {upn ?? Upn(name)} }}";

    private static string Upn(string name) => name.ToLowerInvariant() + "@example.test";

    private Task<IReadOnlyDictionary<string, UserOutcome>> PrepareAsync(MappingDefinition definition) =>
        _users.PrepareAsync(definition, CancellationToken.None);

    private TransformResult Apply(object? value) => new UserRefFunction(_users, _counts).Apply([value]);

    private string SourceKeyOf(params object?[] values) => (string)_fixture.Functions.Find("source_key")!.Apply(values).Value!;

    [Fact]
    public async Task PrepareAsync_UserWithALinkedContact_GivesThatContactAndTheUserAsCreator()
    {
        var contact = _directory.Contact();
        var user = _directory.User("A.Able@Example.Test", contact);

        var outcomes = await PrepareAsync(Definition([User("ABLE", "a.able@example.test")]));

        outcomes["able"].Should().Be(new UserOutcome(contact, null, user.Id, null));
        Apply(" Able ").Value.Should().Be(contact);
        _users.CreatorOf("ABLE").Should().Be(new CreatorAnswer(user.Id, null));
        _directory.UnitQuestions.Should().ContainSingle().Which.Should().Equal(UsersDirectory.CustomerUnit);
    }

    [Fact]
    public async Task PrepareAsync_UserThatCannotBeTaken_HasItsOwnCode()
    {
        _directory.User(Upn("Two"), _directory.Contact());
        _directory.User(Upn("Two"), _directory.Contact());
        var off = _directory.Contact();
        _directory.User(Upn("Off"), off, disabled: true);
        _directory.User(Upn("App"), _directory.Contact(), application: true);
        _directory.User(Upn("Out"), _directory.Contact(), unit: UsersDirectory.OtherUnit);
        var none = _directory.User(Upn("None"));
        var old = _directory.User(Upn("Old"), _directory.Contact(state: 1));
        var sharedContact = _directory.Contact();
        var shared = _directory.User(Upn("Shared"), sharedContact);
        _directory.User("other@example.test", sharedContact, disabled: true);

        var outcomes = await PrepareAsync(Definition(
            new[] { "Gone", "Two", "Off", "App", "Out", "None", "Old", "Shared" }.Select(name => User(name))));

        outcomes.ToDictionary(outcome => outcome.Key, outcome => outcome.Value.Code).Should().Equal(new Dictionary<string, string?>
        {
            ["Gone"] = "user-not-found",
            ["Two"] = "user-ambiguous",
            ["Off"] = "user-disabled",
            ["App"] = "user-application",
            ["Out"] = "user-outside-units",
            ["None"] = "user-without-contact",
            ["Old"] = "user-contact-inactive",
            ["Shared"] = "user-contact-shared",
        });
        outcomes.Values.Should().OnlyContain(outcome => outcome.Value == null);
        foreach (var name in new[] { "Gone", "Two", "Off", "App", "Out" })
        {
            _users.CreatorOf(name).Should().Be(new CreatorAnswer(null, outcomes[name].Code));
        }

        // A contact's problem leaves the question who created a record.
        _users.CreatorOf("None").Should().Be(new CreatorAnswer(none.Id, null));
        _users.CreatorOf("Old").Should().Be(new CreatorAnswer(old.Id, null));
        _users.CreatorOf("Shared").Should().Be(new CreatorAnswer(shared.Id, null));
        var failed = Apply("None");
        (failed.ErrorCode, failed.Value, failed.Reason).Should().Be(("user-without-contact", null, "The user is linked to no contact."));
    }

    [Fact]
    public async Task PrepareAsync_ContactAndDepartedEntries_GiveTheKeyThatSourceKeyGives()
    {
        _directory.Contact(sourceId: "P-100");
        var hashed = SourceKeyOf("ep", "P-200");
        hashed.Should().NotContain("P-200", "several values are hashed");

        var outcomes = await PrepareAsync(Definition(
        [
            "AOLD: { kind: contact, sourceKey: P-100 }",
            "BGONE: { kind: departed, sourceKey: [ep, P-200] }",
        ]));

        outcomes["AOLD"].Should().Be(new UserOutcome("P-100", null, null, "creator-contact"));
        outcomes["BGONE"].Should().Be(new UserOutcome(hashed, null, null, "creator-departed"));
        Apply("bgone").Value.Should().Be(hashed);
    }

    [Fact]
    public async Task PrepareAsync_EntryThatNamesTheContactOfAnEnabledUser_IsRefused()
    {
        _directory.User("someone@example.test", _directory.Contact(sourceId: "P-1"));
        _directory.User("left@example.test", _directory.Contact(sourceId: "P-2"), disabled: true);
        _directory.User("elsewhere@example.test", _directory.Contact(sourceId: "P-3", system: "another-system"));
        _directory.User("leaver@example.test", _directory.Contact(sourceId: SourceKeyOf("ep", "P-4")));

        var outcomes = await PrepareAsync(Definition(
        [
            "LINKED: { kind: contact, sourceKey: P-1 }",
            "DISABLED: { kind: contact, sourceKey: P-2 }",
            "OTHERSYSTEM: { kind: contact, sourceKey: P-3 }",
            "GONE: { kind: departed, sourceKey: [ep, P-4] }",
        ]));

        outcomes.ToDictionary(outcome => outcome.Key, outcome => outcome.Value.Code).Should().Equal(new Dictionary<string, string?>
        {
            ["LINKED"] = "user-contact-linked",
            ["DISABLED"] = null,
            ["OTHERSYSTEM"] = null,
            ["GONE"] = "user-contact-linked",
        });
        Apply("LINKED").ErrorCode.Should().Be("user-contact-linked");
    }

    [Fact]
    public async Task PrepareAsync_PlaceholderPolicy_GivesDepartedPeopleTheStandInAndNoCreator()
    {
        var contact = _directory.Contact();
        _directory.User("departed@example.test", contact);
        const string policy = "{ kind: placeholder, upn: departed@example.test }";

        var outcomes = await PrepareAsync(Definition(
        [
            "BGONE: { kind: departed, sourceKey: P-200 }",
            "CGONE: { kind: departed }",
            User("STANDIN", "Departed@Example.Test"),
        ], policy));

        outcomes["BGONE"].Should().Be(new UserOutcome(contact, null, null, "creator-departed"));
        outcomes["CGONE"].Should().Be(new UserOutcome(contact, null, null, "creator-departed"));
        outcomes["STANDIN"].Should().Be(new UserOutcome(contact, null, null, "creator-placeholder"));
        _users.CreatorOf("standin").UserId.Should().BeNull("an owner is never guessed from the placeholder");
    }

    [Fact]
    public async Task PrepareAsync_PlaceholderThatCannotBeTaken_FailsDepartedRows()
    {
        _directory.User("departed@example.test", _directory.Contact(), disabled: true);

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
    [InlineData]
    [InlineData("another_table")]
    public async Task PrepareAsync_LinkColumnNotProvenReadable_StopsTheRun(params string[] grantedTables)
    {
        _directory.User(Upn("ABLE"), _directory.Contact());
        _directory.Grants([.. grantedTables.Select(table => (table, false))]);

        var refused = await FluentActions.Awaiting(() => PrepareAsync(Definition([User("ABLE")])))
            .Should().ThrowAsync<StageRefusedException>();

        refused.Which.Code.Should().Be("ONBOARDING_USER_LINK_UNREADABLE");
        _directory.Queries.Should().BeEmpty("no user is read, so none reads as without a contact");
        FluentActions.Invoking(() => Apply("ABLE")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => _users.CreatorOf("ABLE")).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task PrepareAsync_LinkColumnGrantedThroughATeam_IsProven()
    {
        _directory.Grants(("systemuser", true));
        _directory.User(Upn("ABLE"), _directory.Contact());

        var outcomes = await PrepareAsync(Definition([User("ABLE")]));

        outcomes["ABLE"].Code.Should().BeNull();
        _directory.ProofReads.Should().Equal("own user", "own profiles", "team profiles");
    }

    [Fact]
    public async Task PrepareAsync_WithoutAUnitRule_StopsTheRun()
    {
        _directory.User(Upn("ABLE"), _directory.Contact());

        var missing = Resolver(new MissingCustomerUnitRule());
        (await FluentActions.Awaiting(() => missing.PrepareAsync(Definition([User("ABLE")]), CancellationToken.None))
            .Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_USER_UNIT_RULE_MISSING");
    }

    [Fact]
    public async Task PrepareAsync_RunAgain_ReplacesEveryOutcome()
    {
        var user = _directory.User(Upn("ABLE"), _directory.Contact());
        var definition = Definition([User("ABLE")]);
        await PrepareAsync(definition);
        Apply("ABLE").ErrorCode.Should().BeNull();

        user["isdisabled"] = true;
        await PrepareAsync(definition);

        Apply("ABLE").ErrorCode.Should().Be("user-disabled");
        _users.CreatorOf("ABLE").Should().Be(new CreatorAnswer(null, "user-disabled"));
    }

    [Fact]
    public async Task PrepareAsync_DataverseFault_PropagatesAndKeepsNoOutcome()
    {
        _directory.User(Upn("ABLE"), _directory.Contact());
        var definition = Definition([User("ABLE")]);
        await PrepareAsync(definition);
        _directory.Fault = new TimeoutException("no answer");

        await FluentActions.Awaiting(() => PrepareAsync(definition)).Should().ThrowAsync<TimeoutException>();

        FluentActions.Invoking(() => Apply("ABLE")).Should().Throw<InvalidOperationException>("an outcome of before the fault is not kept");
    }

    [Fact]
    public async Task PrepareAsync_ManyUsers_ReadsThemInSets()
    {
        var names = Enumerable.Range(0, 1201).Select(n => $"U{n:0000}").ToList();
        foreach (var name in names)
        {
            _directory.User(Upn(name), _directory.Contact());
        }

        _directory.RowsPerPage = 400;

        var outcomes = await PrepareAsync(Definition(names.Select(name => User(name))));

        outcomes.Values.Should().HaveCount(1201).And.OnlyContain(outcome => outcome.Code == null);
        _directory.Queries.Where(query => query.Page == 1).Select(query => (query.Table, query.Column, query.Values.Length)).Should().Equal(
            ("systemuser", "domainname", 500), ("systemuser", "domainname", 500), ("systemuser", "domainname", 201),
            ("systemuser", "sprk_primarycontact", 500), ("systemuser", "sprk_primarycontact", 500), ("systemuser", "sprk_primarycontact", 201),
            ("contact", "contactid", 500), ("contact", "contactid", 500), ("contact", "contactid", 201));
        _directory.Queries.Count(query => query.Page == 2).Should().Be(6, "a long answer is read to its end");
    }

    [Fact]
    public async Task PrepareAsync_DefinitionWithoutUsers_ReadsNothing()
    {
        var definition = Definition([User("ABLE")]) with { Users = null };

        (await PrepareAsync(definition)).Should().BeEmpty();

        _directory.ProofReads.Should().BeEmpty();
        _directory.Queries.Should().BeEmpty();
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
        _directory.User(Upn("None"));
        await PrepareAsync(Definition([User("None")]));
        Apply("None");
        Apply("none ");
        Apply("zed");
        Apply("Amy");

        await _counts.WriteAsync(_fixture.Staging, Batch, CancellationToken.None);
        var result = await CheckAsync();

        result.Blocks.Should().BeTrue();
        result.Content.ToJsonString().Should().Be(
            """{"user-unmapped":[{"user":"Amy","count":1},{"user":"zed","count":1}],"user-without-contact":[{"user":"None","count":2}]}""");
    }

    [Fact]
    public async Task Check_EveryUserTaken_DoesNotBlock()
    {
        await _counts.WriteAsync(_fixture.Staging, Batch, CancellationToken.None);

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
        var contact = _directory.Contact();
        _directory.User(Upn("Quill"), contact);
        _directory.User(Upn("None"));

        await PrepareAsync(Definition([User("Quill"), User("None"), "AOLD: { kind: contact, sourceKey: P-100 }"]));
        Apply("None");
        _directory.Grants();
        await FluentActions.Awaiting(() => PrepareAsync(Definition([User("Quill")]))).Should().ThrowAsync<StageRefusedException>();

        _fixture.Logs.Lines.Should().NotBeEmpty().And.OnlyContain(line =>
            !line.Contains("example.test", StringComparison.OrdinalIgnoreCase) && !line.Contains("Quill", StringComparison.Ordinal)
            && !line.Contains("AOLD", StringComparison.Ordinal) && !line.Contains("P-100", StringComparison.Ordinal)
            && !line.Contains(contact.ToString(), StringComparison.OrdinalIgnoreCase));
        _fixture.Logs.Lines.Should().Contain("Users resolved: 3 source user(s); not usable: user-without-contact=1.");
    }

    private Task<ValidationCheckResult> CheckAsync() => _fixture.Get<ValidationCheckRegistry>().Find("unresolvedUsers")!
        .CheckAsync(Batch, _ => throw new InvalidOperationException("The failed field is the map stage's finding."), CancellationToken.None);
}
