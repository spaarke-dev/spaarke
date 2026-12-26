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

    private static PersonAnswer Resolved(Guid contact, Guid? user = null) => new(PersonAnswerState.Resolved, contact, user);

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
        answers.ToDictionary(answer => answer.Key, answer => answer.Value.Code ?? answer.Value.State.ToString());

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
        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected("Undecided", "Undecided", "user-disabled", "user-not-usable", "Undecided", "contact-not-found"));
    }

    [Theory]
    [InlineData("sprk_externalobjectid")]
    [InlineData("sprk_identityplane")]
    public async Task ABindingThatIsNotProvenReadable_IsNeverUnbound(string column)
    {
        _world.Base.ReadGrants.Remove(("contact", column));

        Told(await AskOneOfEachAsync()).Should().Equal(
            Expected("Undecided", "user-without-contact", "user-disabled", "user-not-usable", "Undecided", "contact-not-found"));
    }

    [Fact]
    public async Task TheProofs_AreMadeForEveryCall()
    {
        _world.User(Able, _world.Contact());
        (await _world.AskUserAsync(Able)).State.Should().Be(PersonAnswerState.Resolved);

        _world.Base.ReadGrants.Clear();

        (await _world.AskUserAsync(Able)).Should().Be(PersonAnswer.Undecided);
    }

    [Theory]
    [InlineData("systemuser", "domainname", "Undecided", "Undecided", "Undecided", "Undecided", "Resolved", "contact-not-found")]
    [InlineData("contact", "sprk_sourceid", "Resolved", "user-without-contact", "user-disabled", "user-not-usable", "Undecided", "Undecided")]
    [InlineData("contact", "contactid", "Undecided", "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found")]
    [InlineData("systemuser", "sprk_primarycontact", "Undecided", "user-without-contact", "user-disabled", "user-not-usable", "Undecided", "contact-not-found")]
    [InlineData("contact", "sprk_externalobjectid", "Undecided", "user-without-contact", "user-disabled", "user-not-usable", "Resolved", "contact-not-found")]
    public async Task AReadThatFails_LeavesTheEntriesThatNeedItUndecided(
        string table, string column, string able, string none, string off, string gone, string first, string missing)
    {
        _world.Fault = (t, c, _) => (t, c) == (table, column) ? new TimeoutException() : null;

        Told(await AskOneOfEachAsync()).Should().Equal(Expected(able, none, off, gone, first, missing));

        _world.ServiceLog.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error)
            .Which.Message.Should().Contain("TimeoutException");
    }

    [Fact]
    public async Task UsersByObjectIdThatCannotBeRead_LeaveBoundContactsUndecided()
    {
        var oid = Guid.NewGuid();
        _world.User(Able, _world.Contact(boundTo: oid), oid: oid);
        _world.Contact("P-1", boundTo: Guid.NewGuid());
        _world.Fault = (_, column, _) => column == "azureactivedirectoryobjectid" ? new TimeoutException() : null;

        (await _world.AskAsync([Able], ["P-1"])).Values.Should().OnlyContain(answer => answer == PersonAnswer.Undecided);
    }

    [Fact]
    public async Task APageThatFailsHalfway_IsNotAnAnswerOfThePagesBefore()
    {
        var contact = _world.Contact("P-1");
        _world.User("left@example.test", contact, disabled: true);
        _world.User("other@example.test", contact);
        _world.RowsPerPage = 1;
        _world.Fault = (_, column, page) => column == "sprk_primarycontact" && page == 2 ? new TimeoutException() : null;

        (await _world.AskKeyAsync("P-1")).Should().Be(PersonAnswer.Undecided, "the first page shows a disabled user only");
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

        (await _world.AskKeyAsync("P-1")).Should().Be(PersonAnswer.Undecided);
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
            Expected("Undecided", "Undecided", "Undecided", "user-not-usable", "Resolved", "contact-not-found"));
        (await _world.AskUserAsync("out@example.test")).Should().Be(PersonAnswer.Undecided);
        _world.ServiceLog.Entries.Should().Contain(entry =>
            entry.Level == LogLevel.Error && entry.Message.Contains("ExternalAccess:CustomerBusinessUnitId", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AUserWhoseUnitCannotBeTold_IsUndecided()
    {
        _world.User(Able, _world.Contact()).Attributes.Remove("businessunitid");

        (await _world.AskUserAsync(Able)).Should().Be(PersonAnswer.Undecided);
    }

    [Theory]
    [InlineData("the user's state")]
    [InlineData("the contact's state")]
    [InlineData("the contact")]
    [InlineData("a binding that is no id")]
    [InlineData("a binding of an unknown plane")]
    public async Task ARowThatDoesNotSayWhatIsAsked_IsUndecided(string missing)
    {
        var oid = Guid.NewGuid();
        var contact = _world.Contact(state: missing == "the contact's state" ? null : 0);
        _world.User(Able, contact, disabled: missing == "the user's state" ? null : false, oid: oid);
        switch (missing)
        {
            case "the contact": _world.Remove(contact); break;
            case "a binding that is no id": _world.Row(contact)["sprk_externalobjectid"] = "text"; break;
            case "a binding of an unknown plane":
                _world.Row(contact)["sprk_externalobjectid"] = oid.ToString("D");
                _world.Row(contact)["sprk_identityplane"] = new OptionSetValue(7);
                break;
        }

        (await _world.AskUserAsync(Able)).Should().Be(PersonAnswer.Undecided);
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

        (await _world.AskKeyAsync("P-1")).Should().Be(PersonAnswer.Undecided);
    }

    [Fact]
    public async Task TwoContactsWithOneKey_AreUndecided()
    {
        _world.Contact("P-1");
        _world.Contact("p-1");

        (await _world.AskKeyAsync("P-1")).Should().Be(PersonAnswer.Undecided);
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

        answers["P-1"].Should().Be(PersonAnswer.Undecided, "it is not known where to look, so not that there is none");
        answers[Able].Should().Be(Resolved(contact, user.Id));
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
            ("systemuser", "sprk_primarycontact", 1), ("systemuser", "azureactivedirectoryobjectid", 1), ("contact", "sprk_externalobjectid", 1));
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await FluentActions.Awaiting(() => _world.AskAsync([Able], ct: cancel.Token)).Should().ThrowAsync<OperationCanceledException>();
    }
}
