using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// Who the person-answers route says an entry of a users map is (data-onboarding task 035, notes/035-users-owners.md section 8). A wrong
/// person is worse than a refused row, and what could not be read is undecided, never a "no".
/// </summary>
public sealed class PersonAnswersDecisionTests
{
    private const string Able = "able@example.test";
    private const int Inactive = 1;

    private readonly PersonAnswersWorld _world = new();

    private const string ReadFailed = "read-failed";
    private const string Unproven = "read-unproven";
    private const string Configuration = "configuration";
    private const string Incomplete = "record-incomplete";

    private static readonly Guid Home = Guid.Parse("a9000000-0000-4000-8000-000000000001");
    private static readonly Guid AnotherDirectory = Guid.Parse("a9000000-0000-4000-8000-000000000002");

    private static PersonAnswer Resolved(Guid contact, Guid? user = null, bool? removed = false) =>
        new(PersonAnswerState.Resolved, contact, user, ExternalAccessRemoved: removed);

    private static PersonAnswer Undecided(string cause) => new(PersonAnswerState.Undecided, Cause: cause);

    private static PersonAnswer Refused(string code, Guid? user = null) => new(PersonAnswerState.Refused, UserId: user, Code: code);

    // ---- By user principal name -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEnabledPersonOfTheCustomer_IsTheLinkedContactAndTheUser(bool bound)
    {
        var oid = Guid.NewGuid();
        var contact = _world.Contact(boundTo: bound ? oid : null);
        var user = _world.User("Able@Example.Test", contact, oid: oid);

        (await _world.AskUserAsync(Able)).Should().Be(Resolved(contact, user.Id));
    }

    [Fact]
    public async Task NoUser_TwoUsers_AnApplication_AndAnOutsider_AreOneCodeWithoutAnId()
    {
        _world.User("two@example.test", _world.Contact());
        _world.User("TWO@example.test", _world.Contact(), disabled: true, unit: Directory.GeneralBu);
        _world.User("app@example.test", _world.Contact(), application: true);
        _world.User("out@example.test", _world.Contact(), unit: Directory.SecureBu);
        _world.User("root@example.test", _world.Contact(), unit: Directory.GeneralBu);

        var answers = await _world.AskAsync(
            ["gone@example.test", "two@example.test", "app@example.test", "out@example.test", "root@example.test"]);

        answers.Values.Should().HaveCount(5).And.OnlyContain(answer => answer == Refused("user-not-usable", null));
    }

    [Fact]
    public async Task ADisabledUser_IsToldOnlyInsideTheCustomersUnits()
    {
        _world.User("off@example.test", _world.Contact(), disabled: true);
        _world.User("offout@example.test", _world.Contact(), disabled: true, unit: Directory.SecureBu);
        _world.User("offapp@example.test", _world.Contact(), disabled: true, application: true);

        var answers = await _world.AskAsync(["off@example.test", "offout@example.test", "offapp@example.test"]);

        answers["off@example.test"].Should().Be(Refused("user-disabled"));
        answers["offout@example.test"].Should().Be(Refused("user-not-usable"), "nothing more is told of a user outside the units");
        answers["offapp@example.test"].Should().Be(Refused("user-not-usable"));
    }

    [Fact]
    public async Task AUserWithoutAContact_StillHasHisUserId()
    {
        var user = _world.User(Able);

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-without-contact", user.Id));
    }

    [Theory]
    [InlineData("in another unit")]
    [InlineData("disabled")]
    [InlineData("an application")]
    [InlineData("of an unknown state")]
    public async Task AContactThatAnotherUserIsLinkedTo_IsNobodys(string other)
    {
        var contact = _world.Contact();
        var user = _world.User(Able, contact);
        _world.User("other@example.test", contact, disabled: other switch { "disabled" => true, "of an unknown state" => null, _ => false },
            application: other == "an application", unit: other == "in another unit" ? Directory.GeneralBu : null);

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-shared", user.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AContactBoundToTheObjectIdOfAnotherUser_IsNobodys(bool disabled)
    {
        var oid = Guid.NewGuid();
        var user = _world.User(Able, _world.Contact(boundTo: oid));
        _world.User("other@example.test", disabled: disabled, unit: Directory.GeneralBu, oid: oid);

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-shared", user.Id));
    }

    [Fact]
    public async Task AnInactiveContact_IsRefused()
    {
        var user = _world.User(Able, _world.Contact(state: Inactive));

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-inactive", user.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Inactive)]
    public async Task ALinkAndABindingThatNameDifferentContacts_AreRefused(int stateOfTheBoundOne)
    {
        var oid = Guid.NewGuid();
        var user = _world.User(Able, _world.Contact(), oid: oid);
        _world.Contact(boundTo: oid, state: stateOfTheBoundOne);

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-differs", user.Id));
    }

    [Fact]
    public async Task ALinkedContactBoundToAnObjectIdThatIsNoUsers_IsRefused()
    {
        var user = _world.User(Able, _world.Contact(boundTo: Guid.NewGuid()));

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-differs", user.Id));
    }

    // ---- By source key ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnActiveContactOfTheBatchsSourceSystem_IsTheContact()
    {
        var contact = _world.Contact("P-1");
        var external = _world.Contact("P-2", boundTo: Guid.NewGuid(), plane: 100000000);

        var answers = await _world.AskAsync(keys: ["P-1", "p-2"]);

        answers["P-1"].Should().Be(Resolved(contact));
        answers["p-2"].Should().Be(Resolved(external), "a sign-in that is no user's does not make the contact a user's");
    }

    [Fact]
    public async Task AKeyNobodyHas_AndAKeyOfAnotherSourceSystem_AreNotFound()
    {
        _world.Contact("P-1", system: "another-system");

        var answers = await _world.AskAsync(keys: ["P-1", "P-9"]);

        answers.Values.Should().HaveCount(2).And.OnlyContain(answer => answer == Refused("contact-not-found", null));
    }

    [Theory]
    [InlineData("link", false)]
    [InlineData("link", true)]
    [InlineData("binding", false)]
    [InlineData("binding", true)]
    public async Task TheContactOfAnEnabledUser_InAnyUnit_IsLinked(string by, bool inactive)
    {
        var oid = Guid.NewGuid();
        var contact = _world.Contact("P-1", state: inactive ? Inactive : 0, boundTo: by == "binding" ? oid : null);
        _world.User("other@example.test", by == "link" ? contact : null, unit: Directory.GeneralBu, oid: oid);

        (await _world.AskKeyAsync("P-1")).Should().Be(Refused("contact-linked"));
    }

    [Theory]
    [InlineData("link")]
    [InlineData("binding")]
    public async Task TheContactOfADisabledUser_IsTheContact(string by)
    {
        var oid = Guid.NewGuid();
        var contact = _world.Contact("P-1", boundTo: by == "binding" ? oid : null);
        _world.User("left@example.test", by == "link" ? contact : null, disabled: true, oid: oid);

        (await _world.AskKeyAsync("P-1")).Should().Be(Resolved(contact));
    }

    [Fact]
    public async Task AnInactiveContactByKey_IsRefused()
    {
        _world.Contact("P-1", state: Inactive);

        (await _world.AskKeyAsync("P-1")).Should().Be(Refused("contact-inactive"));
    }

    // ---- What cannot be read is undecided ---------------------------------------------------------------------------------------------

    /// <summary>A world with one entry of every kind of answer.</summary>
    private async Task<IReadOnlyDictionary<string, PersonAnswer>> AskOneOfEachAsync()
    {
        _world.User(Able, _world.Contact());
        _world.User("none@example.test");
        _world.User("off@example.test", disabled: true);
        _world.Contact("P-1");
        return await _world.AskAsync([Able, "none@example.test", "off@example.test", "gone@example.test"], ["P-1", "P-9"]);
    }

    private static Dictionary<string, string> Told(IReadOnlyDictionary<string, PersonAnswer> answers) =>
        answers.ToDictionary(answer => answer.Key, answer => answer.Value.Code ?? answer.Value.Cause ?? answer.Value.State.ToString());

    private static Dictionary<string, string> Expected(string able, string none, string off, string gone, string first, string missing) => new()
    {
        [Able] = able,
        ["none@example.test"] = none,
        ["off@example.test"] = off,
        ["gone@example.test"] = gone,
        ["P-1"] = first,
        ["P-9"] = missing,
    };

    [Fact]
    public async Task EverythingRead_TellsEveryEntry() => Told(await AskOneOfEachAsync()).Should().Equal(
        Expected("Resolved", "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found"));

    [Theory]
    [InlineData("not granted")]
    [InlineData("granted on another table")]
    [InlineData("the proof fails")]
    public async Task ALinkThatIsNotProvenReadable_IsNeverWithoutContactAndNeverUnlinked(string why)
    {
        switch (why)
        {
            case "the proof fails":
                _world.Base.ProofFault = new TimeoutException();
                break;
            default:
                _world.Base.ReadGrants.Remove(("systemuser", "sprk_primarycontact"));
                if (why == "granted on another table")
                    _world.Base.ReadGrants.Add(("contact", "sprk_primarycontact"));
                break;
        }

        // What needs no link is still told.
        var cause = why == "the proof fails" ? ReadFailed : Unproven;
        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected(cause, cause, "user-disabled", "user-not-usable", cause, "contact-not-found"));
    }

    [Theory]
    [InlineData("sprk_externalobjectid")]
    [InlineData("sprk_identityplane")]
    public async Task ABindingThatIsNotProvenReadable_IsNeverUnbound(string column)
    {
        _world.Base.ReadGrants.Remove(("contact", column));

        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected(Unproven, "user-without-contact", "user-disabled", "user-not-usable", Unproven, "contact-not-found"));
    }

    [Theory]
    [InlineData("sprk_externalobjectid")]
    [InlineData("sprk_identityplane")]
    public async Task HalfABindingThatMayBeHidden_IsTheMissingRead_NotADamagedRecord(string column)
    {
        _world.Base.ReadGrants.Remove(("contact", column));
        _world.Contact("P-1", boundTo: Guid.NewGuid());

        (await _world.AskKeyAsync("P-1")).Should().Be(Undecided(Unproven));
    }

    [Fact]
    public async Task TheProofs_AreMadeForEveryCall()
    {
        _world.User(Able, _world.Contact());
        (await _world.AskUserAsync(Able)).State.Should().Be(PersonAnswerState.Resolved);

        _world.Base.ReadGrants.Clear();

        (await _world.AskUserAsync(Able)).Should().Be(Undecided(Unproven));
    }

    [Theory]
    [InlineData("systemuser", "domainname", ReadFailed, ReadFailed, ReadFailed, ReadFailed, "Resolved", "contact-not-found")]
    [InlineData("contact", "sprk_sourceid", "Resolved", "user-without-contact", "user-disabled", "user-not-usable", ReadFailed, ReadFailed)]
    [InlineData("contact", "contactid", ReadFailed, "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found")]
    [InlineData("systemuser", "sprk_primarycontact", ReadFailed, "user-without-contact", "user-disabled", "user-not-usable", ReadFailed, "contact-not-found")]
    [InlineData("systemuser", "systemuserid", ReadFailed, "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found")]
    [InlineData("contact", "sprk_externalobjectid", ReadFailed, "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found")]
    public async Task AReadThatFails_LeavesTheEntriesThatNeedItUndecided(
        string table, string column, string able, string none, string off, string gone, string first, string missing)
    {
        _world.Fault = (t, c, _) => (t, c) == (table, column) ? new TimeoutException() : null;

        Told(await AskOneOfEachAsync()).Should().Equal(Expected(able, none, off, gone, first, missing));

        _world.ServiceLog.Entries.Where(entry => entry.Level == LogLevel.Error).Should().NotBeEmpty()
            .And.OnlyContain(entry => entry.Message.Contains("TimeoutException", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UsersByObjectIdThatCannotBeRead_LeaveBoundContactsUndecided()
    {
        var oid = Guid.NewGuid();
        _world.User(Able, _world.Contact(boundTo: oid), oid: oid);
        _world.Contact("P-1", boundTo: Guid.NewGuid());
        _world.Fault = (_, column, _) => column == "azureactivedirectoryobjectid" ? new TimeoutException() : null;

        (await _world.AskAsync([Able], ["P-1"])).Values.Should().OnlyContain(answer => answer == Undecided(ReadFailed));
    }

    [Fact]
    public async Task APageThatFailsHalfway_IsNotAnAnswerOfThePagesBefore()
    {
        var contact = _world.Contact("P-1");
        _world.User("left@example.test", contact, disabled: true);
        _world.User("other@example.test", contact);
        _world.RowsPerPage = 1;
        _world.Fault = (_, column, page) => column == "sprk_primarycontact" && page == 2 ? new TimeoutException() : null;

        (await _world.AskKeyAsync("P-1")).Should().Be(Undecided(ReadFailed), "the first page shows a disabled user only");
    }

    [Fact]
    public async Task EveryPage_IsRead()
    {
        var contact = _world.Contact();
        var user = _world.User(Able, contact);
        var keyed = _world.Contact("P-1");
        for (var i = 0; i < 3; i++)
            _world.User($"left{i}@example.test", keyed, disabled: true);
        _world.User("other@example.test", keyed);
        _world.RowsPerPage = 1;

        var answers = await _world.AskAsync([Able], ["P-1"]);

        answers[Able].Should().Be(Resolved(contact, user.Id));
        answers["P-1"].Should().Be(Refused("contact-linked"), "the enabled user stands on the last page");
        _world.Reads.Should().Contain(("systemuser", "sprk_primarycontact", 5));
    }

    [Fact]
    public async Task AReadWithoutAnEnd_IsAFault()
    {
        var contact = _world.Contact("P-1");
        for (var i = 0; i < 21; i++)
            _world.User($"left{i}@example.test", contact, disabled: true);
        _world.RowsPerPage = 1;

        (await _world.AskKeyAsync("P-1")).Should().Be(Undecided(ReadFailed));
        _world.Reads.Count(read => read.Column == "sprk_primarycontact").Should().Be(20);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an id")]
    [InlineData("the root unit")]
    [InlineData("an unknown unit")]
    public async Task AMissingCustomerUnit_IsUndecided_ForEveryoneItWouldTell(string? setting)
    {
        _world.Base.Directory.CustomerBusinessUnitSetting = setting switch
        {
            "the root unit" => Directory.GeneralBu.ToString("D"),
            "an unknown unit" => Guid.NewGuid().ToString("D"),
            _ => setting,
        };
        _world.User("out@example.test", unit: Directory.SecureBu);

        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected(Configuration, Configuration, Configuration, "user-not-usable", "Resolved", "contact-not-found"));
        (await _world.AskUserAsync("out@example.test")).Should().Be(Undecided(Configuration));
        _world.ServiceLog.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Error && entry.Message.Contains("ExternalAccess:CustomerBusinessUnitId", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AUserWhoseUnitCannotBeTold_IsUndecided()
    {
        _world.User(Able, _world.Contact()).Attributes.Remove("businessunitid");

        (await _world.AskUserAsync(Able)).Should().Be(Undecided(Incomplete));
    }

    [Theory]
    [InlineData("the customer's")]
    [InlineData("the user's")]
    public async Task AUnitThatCannotBeRead_IsAFailedRead_NotAMissingSetting(string whose)
    {
        _world.User(Able, _world.Contact());
        var customer = Guid.Parse(_world.Base.Directory.CustomerBusinessUnitSetting!);
        customer.Should().NotBe(Directory.CustomerChildBu);
        _world.UnitFault = unit => unit == (whose == "the customer's" ? customer : Directory.CustomerChildBu) ? new TimeoutException() : null;

        (await _world.AskUserAsync(Able)).Should().Be(Undecided(ReadFailed));
    }

    [Theory]
    [InlineData("the user's state")]
    [InlineData("the contact's state")]
    [InlineData("the contact")]
    [InlineData("a binding that is no id")]
    [InlineData("a binding of an unknown plane")]
    [InlineData("the user's access mode")]
    public async Task ARowThatDoesNotSayWhatIsAsked_IsUndecided(string missing)
    {
        var oid = Guid.NewGuid();
        var contact = _world.Contact(state: missing == "the contact's state" ? null : 0);
        _world.User(Able, contact, disabled: missing == "the user's state" ? null : false, oid: oid);
        switch (missing)
        {
            case "the contact": _world.Remove(contact); break;
            case "the user's access mode": _world.UserNamed(Able).Attributes.Remove("accessmode"); break;
            case "a binding that is no id": _world.Row(contact)["sprk_externalobjectid"] = "text"; break;
            case "a binding of an unknown plane":
                _world.Row(contact)["sprk_externalobjectid"] = oid.ToString("D");
                _world.Row(contact)["sprk_identityplane"] = new OptionSetValue(7);
                break;
        }

        (await _world.AskUserAsync(Able)).Should().Be(Undecided(missing == "the contact" ? ReadFailed : Incomplete));
    }

    [Theory]
    [InlineData("the contact's state")]
    [InlineData("the linked user's state")]
    [InlineData("a binding that is no id")]
    public async Task AContactByKeyThatDoesNotSayWhatIsAsked_IsUndecided(string missing)
    {
        var contact = _world.Contact("P-1", state: missing == "the contact's state" ? null : 0);
        if (missing == "the linked user's state")
            _world.User("other@example.test", contact, disabled: null);
        if (missing == "a binding that is no id")
            _world.Row(contact)["sprk_externalobjectid"] = "text";

        (await _world.AskKeyAsync("P-1")).Should().Be(Undecided(Incomplete));
    }

    [Fact]
    public async Task TwoContactsWithOneKey_AreUndecided()
    {
        _world.Contact("P-1");
        _world.Contact("p-1");

        (await _world.AskKeyAsync("P-1")).Should().Be(Undecided(Incomplete));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("Not A System")]
    public async Task ABatchWithoutAUsableSourceSystem_LeavesKeysUndecided(string? system)
    {
        var contact = _world.Contact();
        var user = _world.User(Able, contact);

        var answers = await _world.AskAsync([Able], ["P-1"], system);

        answers["P-1"].Should().Be(Undecided(Configuration), "it is not known where to look, so not that there is none");
        answers[Able].Should().Be(Resolved(contact, user.Id));
    }

    // ---- Only people ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(3)] // support
    [InlineData(4)] // non-interactive
    [InlineData(5)] // delegated administrator
    public async Task AUserWhoIsNoPerson_IsNotUsable_AndNothingMoreIsTold(int accessMode)
    {
        _world.User(Able, _world.Contact(), accessMode: accessMode);
        _world.User("off@example.test", accessMode: accessMode, disabled: true);
        _world.User("no-state@example.test", accessMode: accessMode, disabled: null);
        _world.User("no-unit@example.test", accessMode: accessMode).Attributes.Remove("businessunitid");

        var answers = await _world.AskAsync([Able, "off@example.test", "no-state@example.test", "no-unit@example.test"]);

        answers.Values.Should().HaveCount(4).And.OnlyContain(answer => answer == Refused("user-not-usable", null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task EveryAccessModeOfAPerson_IsUsable(int accessMode)
    {
        var contact = _world.Contact();
        var user = _world.User(Able, contact, accessMode: accessMode);

        (await _world.AskUserAsync(Able)).Should().Be(Resolved(contact, user.Id));
    }

    [Fact]
    public async Task AnAccessModeThatIsNotGiven_IsToldOfNobodyOutsideTheUnits_AndOfNoDisabledOne()
    {
        _world.User("out@example.test", unit: Directory.SecureBu, accessMode: null);
        _world.User("app@example.test", application: true, accessMode: null);
        _world.User("off@example.test", disabled: true, accessMode: null);

        var answers = await _world.AskAsync(["out@example.test", "app@example.test", "off@example.test"]);

        answers["out@example.test"].Should().Be(Refused("user-not-usable"));
        answers["app@example.test"].Should().Be(Refused("user-not-usable"));
        answers["off@example.test"].Should().Be(Undecided(Incomplete), "he may be no person, and then nothing is told of him");
    }

    // ---- The home directory's binding: the key is the pair ----------------------------------------------------------------------------

    [Fact]
    public async Task AContactBoundToTheUsersHomePair_IsHis()
    {
        var oid = Guid.NewGuid();
        var contact = _world.HomeContact(Home, oid);
        var user = _world.User(Able, contact, home: (Home, oid));

        (await _world.AskUserAsync(Able)).Should().Be(Resolved(contact, user.Id));
    }

    [Theory]
    [InlineData("the same object id in another directory")]
    [InlineData("the object id of his own directory")]
    [InlineData("nobody's pair")]
    public async Task ALinkedHomeContactThatIsNotBoundToTheUsersPair_Differs(string binding)
    {
        var (oid, own) = (Guid.NewGuid(), Guid.NewGuid());
        var contact = binding switch
        {
            "the same object id in another directory" => _world.HomeContact(AnotherDirectory, oid),
            "the object id of his own directory" => _world.HomeContact(Home, own),
            _ => _world.HomeContact(Home, Guid.NewGuid()),
        };
        var user = _world.User(Able, contact, oid: own, home: (Home, oid));

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-differs", user.Id));
    }

    [Fact]
    public async Task ALinkedHomeContactOfAUserWithoutAPair_Differs()
    {
        var user = _world.User(Able, _world.HomeContact(Home, Guid.NewGuid()));

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-differs", user.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Inactive)]
    public async Task ASecondContactWithTheUsersPair_Differs_AndOneOfAnotherDirectoryDoesNot(int state)
    {
        var (oid, other) = (Guid.NewGuid(), Guid.NewGuid());
        var (held, free) = (_world.Contact(), _world.Contact());
        var user = _world.User(Able, held, home: (Home, oid));
        var second = _world.User("second@example.test", free, oid: other, home: (Home, other));
        _world.HomeContact(Home, oid, state: state);
        _world.HomeContact(AnotherDirectory, other, state: state);

        var answers = await _world.AskAsync([Able, "second@example.test"]);

        answers[Able].Should().Be(Refused("user-contact-differs", user.Id));
        answers["second@example.test"].Should().Be(Resolved(free, second.Id), "neither his pair nor, on this plane, his object id");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(null)]
    public async Task AHomeContactThatHoldsAnotherUsersPair_IsNobodys(bool? disabled)
    {
        var oid = Guid.NewGuid();
        var user = _world.User(Able, _world.HomeContact(Home, oid));
        _world.User("other@example.test", disabled: disabled, unit: Directory.GeneralBu, home: (Home, oid));

        (await _world.AskUserAsync(Able)).Should().Be(Refused("user-contact-shared", user.Id));
    }

    [Theory]
    [InlineData("one enabled", "contact-linked")]
    [InlineData("two enabled", "contact-linked")]
    [InlineData("one enabled, one disabled", "contact-linked")]
    [InlineData("one enabled, one of an unknown state", "contact-linked")]
    [InlineData("two disabled", "Resolved")]
    [InlineData("one of an unknown state", Incomplete)]
    [InlineData("one enabled in another directory", "Resolved")]
    [InlineData("one enabled with it as his own object id", "Resolved")]
    public async Task AHomeContactByKey_IsAnEnabledUsers_WhenOneHoldsItsPair(string holders, string told)
    {
        var oid = Guid.NewGuid();
        _world.HomeContact(Home, oid, "P-1");
        bool?[] states = holders switch
        {
            "one enabled" => [false],
            "two enabled" => [false, false],
            "one enabled, one disabled" => [true, false],
            "one enabled, one of an unknown state" => [null, false],
            "two disabled" => [true, true],
            "one of an unknown state" => [true, null],
            _ => [],
        };
        foreach (var disabled in states)
            _world.User($"{Guid.NewGuid()}@example.test", disabled: disabled, unit: Directory.GeneralBu, home: (Home, oid));
        if (holders == "one enabled in another directory")
            _world.User("other@example.test", home: (AnotherDirectory, oid));
        if (holders == "one enabled with it as his own object id")
            _world.User("other@example.test", oid: oid);

        Told(await _world.AskAsync(keys: ["P-1"]))["P-1"].Should().Be(told);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("text")]
    public async Task AHomeContactWithoutADirectory_IsUndecided(string? directory)
    {
        var (oid, second) = (Guid.NewGuid(), Guid.NewGuid());
        var linked = _world.HomeContact(null, oid);
        Guid[] contacts = [linked, _world.HomeContact(null, Guid.NewGuid(), "P-1"), _world.HomeContact(null, second)];
        if (directory is not null)
            contacts.ToList().ForEach(id => _world.Row(id)["sprk_externaltenantid"] = directory);
        _world.User(Able, linked, home: (Home, oid));
        _world.User("second@example.test", _world.Contact(), home: (Home, second));

        var answers = await _world.AskAsync([Able, "second@example.test"], ["P-1"]);

        answers.Values.Should().HaveCount(3).And.OnlyContain(answer => answer == Undecided(Incomplete));
    }

    [Theory]
    [InlineData("sprk_hometenantid", null)]
    [InlineData("sprk_homeobjectid", null)]
    [InlineData("sprk_hometenantid", "text")]
    [InlineData("sprk_homeobjectid", "text")]
    public async Task HalfAPair_IsNoPairAndNotNone(string column, string? value)
    {
        var user = _world.User(Able, _world.Contact(), home: (Home, Guid.NewGuid()));
        user[column] = value;

        (await _world.AskUserAsync(Able)).Should().Be(Undecided(Incomplete));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("text")]
    public async Task AUserWithTheObjectIdAndNoDirectory_MayHoldTheHomeContact(string? directory)
    {
        var oid = Guid.NewGuid();
        _world.User(Able, _world.HomeContact(Home, oid, "P-1"), home: (Home, oid));
        _world.User("second@example.test", contact: null, home: (Home, oid))["sprk_hometenantid"] = directory;

        var answers = await _world.AskAsync([Able], ["P-1"]);

        answers.Values.Should().OnlyContain(answer => answer == Undecided(Incomplete));
    }

    [Theory]
    [InlineData("sprk_hometenantid")]
    [InlineData("sprk_homeobjectid")]
    public async Task APairThatIsNotProvenReadable_LeavesWhatNeedsItUndecided(string column)
    {
        _world.Base.ReadGrants.Remove(("systemuser", column));
        _world.User("home@example.test", _world.Contact(), home: (Home, Guid.NewGuid()));
        _world.HomeContact(Home, Guid.NewGuid(), "P-2");

        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected(Unproven, "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found"));
        Told(await _world.AskAsync(["home@example.test"], ["P-2"])).Values.Should().Equal(Unproven, Unproven);
    }

    [Fact]
    public async Task ADirectoryThatIsNotProvenReadable_LeavesHomeContactsUndecided()
    {
        _world.Base.ReadGrants.Remove(("contact", "sprk_externaltenantid"));
        var (oid, second) = (Guid.NewGuid(), Guid.NewGuid());
        _world.User("home@example.test", _world.HomeContact(Home, oid), home: (Home, oid));
        _world.User("second@example.test", _world.Contact(), home: (Home, second));
        _world.HomeContact(Home, second, "P-2");

        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected("Resolved", "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found"));
        Told(await _world.AskAsync(["home@example.test", "second@example.test"], ["P-2"])).Values.Should().Equal(Unproven, Unproven, Unproven);
    }

    [Theory]
    [InlineData("sprk_hometenantid")]
    [InlineData("sprk_homeobjectid")]
    [InlineData("sprk_externaltenantid")]
    public async Task AnEnvironmentWithoutTheColumns_AnswersEverybodyButHomeContacts(string column)
    {
        _world.MissingColumns.Add(column);
        _world.Base.ReadGrants.RemoveAll(grant => grant.Column == column);
        _world.User("home@example.test", _world.HomeContact(Home, Guid.NewGuid()));
        _world.HomeContact(Home, Guid.NewGuid(), "P-2");

        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected("Resolved", "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found"));
        Told(await _world.AskAsync(["home@example.test"], ["P-2"])).Values.Should().Equal(Configuration, Configuration);
        _world.ServiceLog.Entries.Should().NotContain(entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AWorkforceContact_IsNotLookedUpByThePair_NorAnExternalOne()
    {
        var oid = Guid.NewGuid();
        var contact = _world.Contact();
        var user = _world.User(Able, contact, home: (Home, oid));
        var workforce = _world.Contact("P-1", boundTo: oid);
        var external = _world.Contact("P-2", boundTo: oid, plane: PersonAnswersWorld.ExternalPlane);

        var answers = await _world.AskAsync([Able], ["P-1", "P-2"]);

        answers.Values.Should().Equal(Resolved(contact, user.Id), Resolved(workforce), Resolved(external));
        _world.Reads.Should().NotContain(read => read.Column == "sprk_homeobjectid");
    }

    [Theory]
    [InlineData("sprk_homeobjectid", "systemuser")]
    [InlineData("systemuserid", "systemuser")]
    [InlineData("contactid", "contact")]
    public async Task AHomeReadThatFails_OnItsSecondPage_IsNoAnswerOfTheFirst(string column, string table)
    {
        var oid = Guid.NewGuid();
        var contact = _world.HomeContact(Home, oid, "P-1");
        _world.User(Able, contact, home: (Home, oid));
        _world.User("second@example.test", _world.HomeContact(Home, Guid.NewGuid()));
        _world.User("left@example.test", disabled: true, home: (Home, oid));
        _world.RowsPerPage = 1;

        // Contacts are read by id twice before the markers: the linked ones, then those of the home directory's plane.
        _world.Fault = (t, c, page) => (t, c) == (table, column) && page == 2
            && _world.Reads.Count(read => read.Column == column && read.Page == 1) == (column == "contactid" ? 2 : 1) ? new TimeoutException() : null;

        (await _world.AskAsync([Able, "second@example.test"]))[Able].Should().Be(Undecided(ReadFailed));
        _world.Reads.Clear();
        if (column == "sprk_homeobjectid")
            (await _world.AskKeyAsync("P-1")).Should().Be(Undecided(ReadFailed));
    }

    [Fact]
    public async Task EveryPageOfTheHomeReads_IsRead()
    {
        var oids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        var contacts = oids.Select(oid => _world.HomeContact(Home, oid)).ToList();
        var users = oids.Select((oid, n) => _world.User($"u{n}@example.test", contacts[n], home: (Home, oid))).ToList();
        var shared = Guid.NewGuid();
        _world.HomeContact(Home, shared, "P-1");
        for (var i = 0; i < 3; i++)
            _world.User($"left{i}@example.test", disabled: true, home: (Home, shared));
        _world.User("last@example.test", home: (Home, shared));
        _world.RowsPerPage = 1;

        var answers = await _world.AskAsync(["u0@example.test", "u1@example.test", "u2@example.test"], ["P-1"]);

        answers.Values.Should().Equal(
            Resolved(contacts[0], users[0].Id), Resolved(contacts[1], users[1].Id), Resolved(contacts[2], users[2].Id), Refused("contact-linked"));
        _world.Reads.Should().Contain([("systemuser", "systemuserid", 3), ("systemuser", "sprk_homeobjectid", 7), ("contact", "contactid", 4)]);
    }

    [Fact]
    public async Task AHomeReadWithoutAnEnd_IsAFault()
    {
        var oid = Guid.NewGuid();
        _world.HomeContact(Home, oid, "P-1");
        for (var i = 0; i < 21; i++)
            _world.User($"left{i}@example.test", disabled: true, home: (Home, oid));
        _world.RowsPerPage = 1;

        (await _world.AskKeyAsync("P-1")).Should().Be(Undecided(ReadFailed));
    }

    // ---- A binding whose plane is not given -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("nobody", Incomplete, Incomplete)]
    [InlineData("the user himself", "Resolved", "contact-linked")]
    [InlineData("another enabled user", "user-contact-shared", "contact-linked")]
    [InlineData("a disabled user", "user-contact-shared", "Resolved")]
    public async Task ABindingWithoutAPlane_IsJudgedByTheUserItNames_AndUndecidedWhenItNamesNone(string names, string byName, string byKey)
    {
        var (own, other) = (Guid.NewGuid(), Guid.NewGuid());
        var bound = names switch { "nobody" => Guid.NewGuid(), "the user himself" => own, _ => other };
        _world.User(Able, _world.Contact(boundTo: bound, plane: null), oid: own);
        _world.Contact("P-1", boundTo: bound, plane: null);
        if (names is "another enabled user" or "a disabled user")
            _world.User("other@example.test", disabled: names == "a disabled user", oid: other);

        // Two contacts bound to one object id of the user would differ, so the one by key is taken away for the question by name.
        Told(await _world.AskAsync(keys: ["P-1"]))["P-1"].Should().Be(byKey);
        _world.Remove(_world.ContactWithKey("P-1"));
        Told(await _world.AskAsync([Able]))[Able].Should().Be(byName);
    }

    [Theory]
    [InlineData("without a plane", true)]
    [InlineData("without a plane", false)]
    [InlineData("of an unknown plane", false)]
    public async Task ASecondContactWithoutAKnownPlane_ThatHoldsAnObjectIdOfTheUser(string plane, bool isHisOwn)
    {
        var (own, home) = (Guid.NewGuid(), Guid.NewGuid());
        var user = _world.User(Able, _world.Contact(), oid: own, home: (Home, home));
        _world.Contact(boundTo: isHisOwn ? own : home, plane: plane == "without a plane" ? null : 7);

        (await _world.AskUserAsync(Able)).Should().Be(isHisOwn ? Refused("user-contact-differs", user.Id) : Undecided(Incomplete));
    }

    [Fact]
    public async Task TheExternalPlane_IsComparedWithTheUsersObjectId()
    {
        var oid = Guid.NewGuid();
        var user = _world.User(Able, _world.Contact(), oid: oid);
        var keyed = _world.Contact("P-1", boundTo: oid, plane: PersonAnswersWorld.ExternalPlane);

        var answers = await _world.AskAsync([Able], ["P-1"]);

        answers[Able].Should().Be(Refused("user-contact-differs", user.Id));
        answers["P-1"].Should().Be(Refused("contact-linked"));
        _world.Row(keyed)["sprk_externalobjectid"] = Guid.NewGuid().ToString("D");
        (await _world.AskKeyAsync("P-1")).Should().Be(Resolved(keyed), "its plane is known, and it is no user's");
    }

    // ---- External access removed: told, and it refuses nothing ------------------------------------------------------------------------

    [Theory]
    [InlineData("removed", true)]
    [InlineData("not removed", false)]
    [InlineData("removed, and the read is not proven", true)]
    [InlineData("not proven", null)]
    [InlineData("the read fails", null)]
    [InlineData("no such column", null)]
    public async Task WhetherExternalAccessWasRemoved_IsToldOnAResolvedAnswer(string marker, bool? told)
    {
        const string column = "sprk_externalaccessremovedon";
        var (contact, keyed) = (_world.Contact(), _world.Contact("P-1"));
        var user = _world.User(Able, contact);
        var none = _world.User("none@example.test");
        if (marker.StartsWith("removed", StringComparison.Ordinal))
            new[] { contact, keyed }.ToList().ForEach(id => _world.Row(id)[column] = DateTime.UtcNow);
        if (marker.EndsWith("not proven", StringComparison.Ordinal))
            _world.Base.ReadGrants.Remove(("contact", column));
        if (marker == "removed, and the read is not proven")
            _world.SharedWithTheBff.Add(("contact", column));
        if (marker == "no such column")
            _world.MissingColumns.Add(column);
        if (marker == "the read fails")
            _world.Fault = (_, _, _) => _world.Reads.Count(read => read.Column == "contactid") == 2 ? new TimeoutException() : null;

        var answers = await _world.AskAsync([Able, "none@example.test"], ["P-1", "P-9"]);

        answers.Values.Should().Equal(
            Resolved(contact, user.Id, told), Refused("user-without-contact", none.Id), Resolved(keyed, removed: told), Refused("contact-not-found"));
    }

    // ---- The call ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ManyEntries_AreReadInSets_EachWithItsOwnAnswer()
    {
        var upns = Enumerable.Range(0, 100).Select(n => $"u{n}@example.test").ToList();
        var keys = Enumerable.Range(0, 100).Select(n => $"P-{n}").ToList();
        var people = upns.ToDictionary(upn => upn, upn =>
        {
            var oid = Guid.NewGuid();
            var contact = _world.Contact(boundTo: oid);
            return Resolved(contact, _world.User(upn, contact, oid: oid).Id);
        });
        var contacts = keys.ToDictionary(key => key, key => Resolved(_world.Contact(key)));

        var answers = await _world.AskAsync(upns, keys);

        answers.Should().BeEquivalentTo(people.Concat(contacts).ToDictionary());
        _world.Reads.Should().Equal(
            ("systemuser", "domainname", 1), ("contact", "sprk_sourceid", 1), ("contact", "contactid", 1),
            ("systemuser", "sprk_primarycontact", 1), ("systemuser", "systemuserid", 1), ("contact", "sprk_externalobjectid", 1),
            ("systemuser", "azureactivedirectoryobjectid", 1), ("contact", "contactid", 1));
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await FluentActions.Awaiting(() => _world.AskAsync([Able], ct: cancel.Token)).Should().ThrowAsync<OperationCanceledException>();
    }
}
