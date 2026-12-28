using System.Collections.Frozen;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;
using World = Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding.OwnerAnswersWorld;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// What the owner-answers route answers (data-onboarding task 015 slice 4e-2): the single create's decision for the same row, over the
/// parents the import job compares with, and never a person, an application user or the Secure team's id.
/// </summary>
public sealed class OwnerAnswersDecisionTests
{
    private const string Event = "sprk_event";
    private const string Communication = "sprk_communication";
    private const string Document = "sprk_document";
    private const string Project = "sprk_project";
    private const string MatterTable = "sprk_matter";
    private const string Contact = "contact";

    private readonly World _world = new();

    private static OwnerQuestion Ask(
        string table, (string Target, Guid Id)[]? parents = null, Guid? pairType = null, Guid? pairRecord = null, Guid? actingUser = null) =>
        new(table, (parents ?? []).Select(p => new OwnerQuestionParent(Column(table, p.Target), p.Target, p.Id)), pairType, pairRecord, actingUser);

    /// <summary>The table's ownership lookup to <paramref name="target"/> (the document's canonical document, not its parent).</summary>
    private static string Column(string table, string target) =>
        OwnershipLookups.ByTable[table].First(l => l.Target == target && l.Column != "sprk_parentdocument").Column;

    // ── Parity with the single create ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Per row: what the import job asks, and the lookups and pair of the same row as the single create gets it.</summary>
    /// <remarks>A project under a Secure matter is not here: the create gives it to the Secure team in its isolation plan, with the
    /// creator's rights and shares, and does not reach the owner step. <see cref="SecureRows"/> pins the answer for it, and
    /// <c>RecordCreationServiceSecureRootSeamTests</c> compares it with that create.</remarks>
    private static readonly Dictionary<string, (OwnerQuestion Question, (string Column, string Target, Guid Id)[] Lookups, Guid? Pair)> Rows = new()
    {
        ["contact, filed under nothing"] = (Ask(Contact), [], null),
        ["contact, an invoice"] = (Ask(Contact, [("sprk_invoice", World.Invoice)]), [("sprk_invoice", "sprk_invoice", World.Invoice)], null),
        ["matter, filed under nothing"] = (Ask(MatterTable, actingUser: World.Person), [], null),
        ["project, filed under nothing"] = (Ask(Project, actingUser: World.Person), [], null),
        ["project, a matter"] = (Ask(Project, pairType: World.MatterType, pairRecord: World.MatterInSubUnit),
            [("sprk_regardingrecordtype", "sprk_recordtype_ref", World.MatterType)], World.MatterInSubUnit),
        ["project, a matter whose unit has no team"] = (Ask(Project, pairType: World.MatterType, pairRecord: World.TeamlessMatter),
            [("sprk_regardingrecordtype", "sprk_recordtype_ref", World.MatterType)], World.TeamlessMatter),
        ["event, filed under nothing"] = (Ask(Event, actingUser: World.Person), [], null),
        ["event, a matter"] = (Ask(Event, [(MatterTable, World.MatterInSubUnit)]),
            [("sprk_regardingmatter", MatterTable, World.MatterInSubUnit)], null),
        ["event, an invoice of another unit's matter"] = (Ask(Event, [("sprk_invoice", World.Invoice)]),
            [("sprk_regardinginvoice", "sprk_invoice", World.Invoice)], null),
        ["event, a pair with an empty lookup"] = (Ask(Event, pairType: World.MatterType, pairRecord: World.MatterInSubUnit, actingUser: World.Person),
            [("sprk_regardingrecordtype", "sprk_recordtype_ref", World.MatterType), ("sprk_regardingmatter", MatterTable, World.MatterInSubUnit)],
            World.MatterInSubUnit),
        ["event, a Secure matter"] = (Ask(Event, [(MatterTable, World.SecureMatter)]), [("sprk_regardingmatter", MatterTable, World.SecureMatter)], null),
        ["event, a matter whose unit has no team"] = (Ask(Event, [(MatterTable, World.TeamlessMatter)]),
            [("sprk_regardingmatter", MatterTable, World.TeamlessMatter)], null),
        ["communication, a matter"] = (Ask(Communication, [(MatterTable, World.MatterInSubUnit)]),
            [("sprk_regardingmatter", MatterTable, World.MatterInSubUnit)], null),
        ["communication, an invoice of another unit's matter"] = (Ask(Communication, [("sprk_invoice", World.Invoice)]),
            [("sprk_regardinginvoice", "sprk_invoice", World.Invoice)], null),
        ["communication, a Secure matter"] = (Ask(Communication, [(MatterTable, World.SecureMatter)]),
            [("sprk_regardingmatter", MatterTable, World.SecureMatter)], null),
        ["document, filed under nothing"] = (Ask(Document, actingUser: World.Person), [], null),
        ["document, a matter"] = (Ask(Document, [(MatterTable, World.MatterInSubUnit)]), [(Column(Document, MatterTable), MatterTable, World.MatterInSubUnit)], null),
        ["document, an invoice"] = (Ask(Document, [("sprk_invoice", World.Invoice)]), [(Column(Document, "sprk_invoice"), "sprk_invoice", World.Invoice)], null),
        ["document, a Secure matter"] = (Ask(Document, [(MatterTable, World.SecureMatter)]), [(Column(Document, MatterTable), MatterTable, World.SecureMatter)], null),
        ["document, a canonical document only"] = (Ask(Document, [(Document, World.CanonicalDocument)], actingUser: World.Person),
            [("sprk_canonicaldocument", Document, World.CanonicalDocument)], null),
    };

    public static TheoryData<string> RowNames() => new(Rows.Keys);

    [Theory]
    [MemberData(nameof(RowNames))]
    public async Task TheAnswer_IsWhatTheSingleCreateDecides(string name)
    {
        var (question, lookups, pair) = Rows[name];

        var answer = await _world.AskAsync(question);
        var (team, refusal) = await CreateAsync(question.Table, lookups, pair);

        if (team is null)
        {
            answer.State.Should().Be(OwnerAnswerState.Refused, refusal);
            answer.RefusalCode.Should().Be(refusal);
        }
        else if (team == Directory.SecureNamedTeam)
        {
            answer.State.Should().Be(OwnerAnswerState.Secure);
        }
        else
        {
            answer.State.Should().Be(OwnerAnswerState.Owned, answer.ToString());
            answer.TeamId.Should().Be(team.Value);
        }
    }

    [Fact]
    public void EveryTable_IsComparedFiledAndUnfiled()
    {
        foreach (var table in OwnershipLookups.ByTable.Keys)
        {
            var rows = Rows.Values.Where(r => r.Question.Table == table).ToList();
            rows.Should().NotBeEmpty(table);
            if (table != MatterTable)
                rows.Should().Contain(r => r.Lookups.Length > 0, table);
            if (table != Communication) // An_UnfiledCommunication_... states the one difference
                rows.Should().Contain(r => r.Lookups.Length == 0, table);
        }
    }

    /// <summary>The team the single create gives the row, as the person <see cref="World.Person"/>, or the code it refuses with.</summary>
    private async Task<(Guid? Team, string? Refusal)> CreateAsync(string table, (string Column, string Target, Guid Id)[] lookups, Guid? pair)
    {
        var body = lookups.ToDictionary(l => $"{l.Column}@odata.bind", l => $"/{l.Target}s({l.Id:D})");
        if (pair is { } record)
            body[RecordColumnSets.RegardingPairIdColumn] = record.ToString("D");
        var item = new DataverseWriteItemMapper.MappedItem(
            JsonSerializer.Serialize(body), [.. lookups.Select(l => l.Column), .. pair is null ? [] : new[] { RecordColumnSets.RegardingPairIdColumn }])
        {
            Lookups = [.. lookups.Select(l => new DataverseWriteItemMapper.MappedLookup(l.Column, l.Target, l.Target + "s", l.Id))],
        };
        var person = new SecureChildOwnershipAiToolTests.ScriptedUserClient(World.Person);
        person.Held.UnionWith(["prvCreateContact", "prvAppendContact"]);
        foreach (var (type, named) in World.Types)
            person.RecordTypes[type] = named;

        var outcome = await _world.Creation(writes: true).CreateAsync(
            new RecordCreationRequest(table, new RecordCreationPayload.Mapped(item)),
            RecordCreationPrincipal.ForCaller(person, World.PersonOid), CancellationToken.None);
        return (outcome.Succeeded ? outcome.OwningTeamId : null, outcome.Refusal is { } r ? r.Code : null);
    }

    /// <summary>The one stated difference (design §2, owner decision B3): the create refuses an unfiled message, because an application
    /// cannot keep its creator; the route is asked with the mapped creator, whose business unit's team owns it.</summary>
    [Fact]
    public async Task AnUnfiledCommunication_IsItsMappedCreatorsTeams_AndWithoutOneTheCreatesRefusal()
    {
        var (team, refusal) = await CreateAsync(Communication, [], null);
        team.Should().BeNull();

        (await _world.AskAsync(Ask(Communication))).RefusalCode.Should().Be(refusal).And.Be(RecordCreationRefusal.OwnershipExceptionCode);
        (await _world.AskAsync(Ask(Communication, actingUser: World.Person))).TeamId.Should().Be(Directory.CustomerChildTeam);
    }

    // ── Secure ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, OwnerQuestion> SecureRows = new()
    {
        ["an event's lookup"] = Ask(Event, [(MatterTable, World.SecureMatter)]),
        ["a document's lookup"] = Ask(Document, [(MatterTable, World.SecureMatter)]),
        ["a pair with an empty lookup"] = Ask(Event, pairType: World.MatterType, pairRecord: World.SecureMatter, actingUser: World.Person),
        ["a message's pair with an empty lookup"] = Ask(Communication, pairType: World.MatterType, pairRecord: World.SecureMatter),
        ["a Secure project beside an ordinary matter"] = Ask(Event, [(MatterTable, World.Matter), (Project, World.SecureProject)]),
        ["a project's pair"] = Ask(Project, pairType: World.MatterType, pairRecord: World.SecureMatter, actingUser: World.Person),
        ["a project's pair naming a Secure project"] = Ask(Project, pairType: World.ProjectType, pairRecord: World.SecureProject),
        ["a contact's invoice"] = Ask(Contact, [("sprk_invoice", World.SecureInvoice)]),
    };

    public static TheoryData<string> SecureNames() => new(SecureRows.Keys);

    [Theory]
    [MemberData(nameof(SecureNames))]
    public async Task ASecureOwner_IsSecure_AndTheTeamIsNeverNamed(string name)
    {
        var id = Guid.NewGuid();

        var answers = await _world.Answers().AnswerAsync([new AskedOwnerQuestion(id, SecureRows[name])], null, CancellationToken.None);

        var answer = answers.Should().ContainSingle().Subject;
        (answer.State, answer.TeamId, answer.Code).Should().Be(("secure", null, null));
        answer.Parents.Should().NotBeEmpty();
        JsonSerializer.Serialize(answers).Should().NotContain(Directory.SecureNamedTeam.ToString("D"));
    }

    [Theory]
    [InlineData(MatterTable)]
    [InlineData(Project)]
    public async Task ARoot_WhoseOwnerIsSecure_IsSecure_AndNotTheCreatesRefusal(string root)
    {
        _world.ResolverAnswer = RecordOwnerResolution.Owned(Directory.SecureNamedTeam) with { IsSecureOwner = true };

        (await _world.AskAsync(Ask(root, actingUser: World.Person))).Should().Be(OwnerAnswer.Secure([]));
    }

    [Fact]
    public async Task ARecordAnInvoiceLeadsTo_ThatIsSecure_MakesTheRowSecure()
    {
        _world.InvoiceUnder(World.Invoice, World.SecureMatter);

        var answer = await _world.AskAsync(Ask(Event, [("sprk_invoice", World.Invoice)]));

        answer.Should().Be(OwnerAnswer.Secure([("sprk_invoice", World.Invoice), (MatterTable, World.SecureMatter)]));
    }

    // ── The pair ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APairThatAgreesWithItsLookup_IsTheLookup() =>
        (await _world.AskAsync(Ask(Event, [(MatterTable, World.Matter)], World.MatterType, World.Matter)))
            .Should().Be(OwnerAnswer.Owned(Directory.ChildTeam, [(MatterTable, World.Matter)]));

    [Fact]
    public async Task APairThatNamesAnotherRecordThanItsLookup_IsRefused() =>
        (await _world.AskAsync(Ask(Event, [(MatterTable, World.Matter)], World.MatterType, World.MatterInSubUnit)))
            .RefusalCode.Should().Be("onboarding.owner_answers.pair_disagrees");

    [Fact]
    public async Task APairOfATableTheRowHasNoLookupTo_IsRefused() =>
        (await _world.AskAsync(Ask(Event, pairType: World.TodoType, pairRecord: Guid.NewGuid(), actingUser: World.Person)))
            .RefusalCode.Should().Be("onboarding.owner_answers.pair_table_unsupported");

    [Theory]
    [InlineData(Event)]
    [InlineData(Communication)]
    public async Task APairNamingAParty_OwnsNothing_AndIsNoParent(string table)
    {
        (await _world.AskAsync(Ask(table, pairType: World.ContactType, pairRecord: World.Contact, actingUser: World.Person)))
            .Should().Be(OwnerAnswer.Owned(Directory.CustomerChildTeam, []));
        (await _world.AskAsync(Ask(table, pairType: World.ContactType, pairRecord: World.Contact)))
            .State.Should().Be(OwnerAnswerState.Refused, "nothing says whose it is");
    }

    [Theory]
    [InlineData(Event)]
    [InlineData(Project)]
    public async Task ARecordTypeThatDoesNotExist_IsAParentThatCannotBeUsed(string table) =>
        (await _world.AskAsync(Ask(table, pairType: World.UnknownType, pairRecord: World.Matter, actingUser: World.Person)))
            .RefusalCode.Should().Be(RecordOwnerRefusal.ParentUnresolved);

    // ── The acting user ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("disabled")]
    [InlineData("application user")]
    [InlineData("in the root unit")]
    [InlineData("in another customer's unit")]
    [InlineData("unknown")]
    public async Task AnActingUserWhoIsNotAnEnabledPersonOfTheCustomer_IsRefused_WithOneCode(string who)
    {
        var user = who switch
        {
            "disabled" => World.DisabledPerson,
            "application user" => World.Application,
            "in the root unit" => World.Outsider,
            _ => Guid.NewGuid(),
        };
        if (who == "in another customer's unit")
        {
            var unit = Guid.NewGuid();
            _world.Directory.WithBusinessUnit(unit, "Another customer", parent: Directory.GeneralBu).WithUser(user, Guid.NewGuid(), unit);
        }

        foreach (var table in Unfiled)
            (await _world.AskAsync(Ask(table, actingUser: user))).RefusalCode.Should().Be("onboarding.owner_answers.acting_user_refused", table);
        _world.AnswersLog.Entries.Should().NotContain(e => e.Level == LogLevel.Error, "nothing is wrong with the configuration");
    }

    private static readonly string[] Unfiled = [MatterTable, Project, Event, Communication, Document];

    [Theory]
    [InlineData("not set", "NotSet")]
    [InlineData("no GUID", "NotSet")]
    [InlineData("all zeros", "NotSet")]
    [InlineData("the root", "AnswerIsRootBusinessUnit")]
    [InlineData("a unit that does not exist", "ParentChainUnreadable")]
    [InlineData("a unit that cannot be read", "TimeoutException")]
    public async Task ACustomerUnitThatNamesNoCustomer_IsAFaultOfTheConfiguration_LoggedOncePerCall(string setting, string status)
    {
        _world.Directory.CustomerBusinessUnitSetting = setting switch
        {
            "not set" => null,
            "no GUID" => "the customer",
            "all zeros" => Guid.Empty.ToString("D"),
            "the root" => Directory.GeneralBu.ToString("D"),
            "a unit that does not exist" => Guid.NewGuid().ToString("D"),
            _ => Directory.ChildBu.ToString("D"),
        };
        if (setting == "a unit that cannot be read")
            DenyReadsOf("businessunit", new TimeoutException(), IsWalkFrom(Directory.ChildBu));

        await RowsOfAnUndecidedPerson(World.Person);

        var logged = _world.AnswersLog.Entries.Where(e => e.Level == LogLevel.Error).Should().ContainSingle().Subject;
        logged.Message.Should().Contain("ExternalAccess:CustomerBusinessUnitId").And.Contain(status);
    }

    [Theory]
    [InlineData("a parent that does not exist", "ParentChainUnreadable")]
    [InlineData("a parent of its own", "ParentChainLoops")]
    [InlineData("a unit that cannot be read", "TimeoutException")]
    public async Task APersonWhoseUnitChainCannotBeRead_IsUndecided_AndNotRefused(string chain, string status)
    {
        var (person, unit) = (Guid.NewGuid(), Guid.NewGuid());
        _world.Directory
            .WithBusinessUnit(unit, "Tax", parent: chain switch
            {
                "a parent that does not exist" => Guid.NewGuid(),
                "a parent of its own" => unit,
                _ => Directory.ChildBu,
            })
            .WithUser(person, Guid.NewGuid(), unit);
        if (chain == "a unit that cannot be read")
            DenyReadsOf("businessunit", new TimeoutException(), IsWalkFrom(unit));

        await RowsOfAnUndecidedPerson(person);

        _world.AnswersLog.Entries.Where(e => e.Level == LogLevel.Error).Should().NotBeEmpty().And.OnlyContain(e => e.Message.Contains(status));
    }

    private static Func<QueryExpression, bool> IsWalkFrom(Guid unit) =>
        query => query.Criteria.Conditions.Any(c => c.AttributeName == "businessunitid" && unit.Equals(c.Values.Single()));

    /// <summary>In one call: a row the person would decide is undecided, and a row something else owns gets its owner.</summary>
    private async Task RowsOfAnUndecidedPerson(Guid person)
    {
        var owned = Ask(Event, pairType: World.MatterType, pairRecord: World.MatterInSubUnit, actingUser: person);
        var secure = Ask(Project, pairType: World.MatterType, pairRecord: World.SecureMatter, actingUser: person);
        var asked = Unfiled.Select(table => Ask(table, actingUser: person)).Append(owned).Append(secure)
            .Select(question => new AskedOwnerQuestion(Guid.NewGuid(), question)).ToList();

        var answers = await _world.Answers().AnswerAsync(asked, null, CancellationToken.None);

        answers.Take(Unfiled.Length).Should().OnlyContain(a => a.State == "refused" && a.Code == "onboarding.owner_answers.unavailable");
        (answers[^2].State, answers[^2].TeamId).Should().Be(("owned", Directory.CustomerChildTeam), answers[^2].Code);
        answers[^1].State.Should().Be("secure", answers[^1].Code);
        OwnerAnswersContract.Read(new OwnerAnswersResponse(OwnerAnswersContract.LoadingStatus, answers), asked.Select(a => a.Id), OwnerAnswerUse.Write)
            .Values.Take(Unfiled.Length).Should().OnlyContain(a => a.Equals(OwnerAnswer.Undecided));
    }

    [Fact]
    public async Task AFault_IsNotKept_ForTheSameQuestionAskedAgainInTheCall()
    {
        var failed = false;
        DenyReadsOf("businessunit", new TimeoutException(), _ => !failed && (failed = true));
        var question = Ask(MatterTable, actingUser: World.Person);

        var answers = await _world.Answers().AnswerAsync([new(Guid.NewGuid(), question), new(Guid.NewGuid(), question)], null, CancellationToken.None);

        answers.Select(a => a.Code ?? a.State).Should().Equal("onboarding.owner_answers.unavailable", "owned");
    }

    private static readonly Guid[] UnusableUsers = [World.DisabledPerson, World.Application, World.Outsider, Guid.Parse("4e2fffff-0000-4000-8000-000000000002")];

    [Fact]
    public async Task AFiledRow_IsItsRecordsTeams_WhoeverItsActingUserIs()
    {
        foreach (var user in UnusableUsers)
        {
            (await _world.AskAsync(Ask(Event, pairType: World.MatterType, pairRecord: World.Matter, actingUser: user)))
                .Should().Be(OwnerAnswer.Owned(Directory.ChildTeam, [(MatterTable, World.Matter)]));
            (await _world.AskAsync(Ask(Communication, pairType: World.MatterType, pairRecord: World.MatterInSubUnit, actingUser: user)))
                .Should().Be(OwnerAnswer.Owned(Directory.CustomerChildTeam, [(MatterTable, World.MatterInSubUnit)]));
        }
    }

    [Fact]
    public async Task ASecureRow_IsSecure_WhoeverItsActingUserIs()
    {
        foreach (var user in UnusableUsers)
        {
            (await _world.AskAsync(Ask(Project, pairType: World.MatterType, pairRecord: World.SecureMatter, actingUser: user)))
                .Should().Be(OwnerAnswer.Secure([(MatterTable, World.SecureMatter)]));
            (await _world.AskAsync(Ask(Document, [(Document, World.SecureDocument)], actingUser: user)))
                .Should().Be(OwnerAnswer.Secure([(Document, World.SecureDocument)]));
        }
    }

    [Fact]
    public async Task ARowThatNamesARecordWhichDecidesNoOwner_IsRefusedForItsActingUser()
    {
        foreach (var user in UnusableUsers)
        {
            (await _world.AnswerAsync(Ask(Document, [(Document, World.CanonicalDocument)], actingUser: user)))
                .Code.Should().Be("onboarding.owner_answers.acting_user_refused");
            (await _world.AnswerAsync(Ask(Communication, pairType: World.ContactType, pairRecord: World.Contact, actingUser: user)))
                .Code.Should().Be("onboarding.owner_answers.acting_user_refused");
        }
    }

    [Fact]
    public async Task ARefusalThatIsNotAboutTheActingUser_KeepsItsOwnCode()
    {
        var user = World.DisabledPerson;

        (await _world.AnswerAsync(Ask(Event, pairType: World.TodoType, pairRecord: Guid.NewGuid(), actingUser: user)))
            .Code.Should().Be("onboarding.owner_answers.pair_table_unsupported");
        (await _world.AnswerAsync(Ask(Event, pairType: World.UnknownType, pairRecord: World.Matter, actingUser: user)))
            .Code.Should().Be(RecordOwnerRefusal.ParentUnresolved);
        (await _world.AnswerAsync(Ask(Event, pairType: World.MatterType, pairRecord: World.TeamlessMatter, actingUser: user)))
            .Code.Should().Be(RecordOwnerRefusal.NoDefaultOwnerTeam);
        _world.ResolverAnswer = new RecordOwnerResolution(RecordOwnerOutcome.Unchanged, null, null, "keeps its creator");
        (await _world.AnswerAsync(Ask(MatterTable, actingUser: user))).Code.Should().Be("onboarding.owner_answers.keeps_creator");
    }

    [Fact]
    public async Task AnActingUserWhoCouldNotBeRead_RefusesOnlyARowHeWouldDecide()
    {
        _world.Directory.BeforeAnswer = query =>
        {
            if (query.EntityName == "systemuser")
                throw new TimeoutException();
        };

        (await _world.AskAsync(Ask(Event, pairType: World.MatterType, pairRecord: World.Matter, actingUser: World.Person)))
            .Should().Be(OwnerAnswer.Owned(Directory.ChildTeam, [(MatterTable, World.Matter)]));
        (await _world.AskAsync(Ask(Project, pairType: World.MatterType, pairRecord: World.SecureMatter, actingUser: World.Person)))
            .State.Should().Be(OwnerAnswerState.Secure);
        foreach (var table in new[] { MatterTable, Project, Event, Communication, Document })
            (await _world.AnswerAsync(Ask(table, actingUser: World.Person))).Code.Should().Be("onboarding.owner_answers.unavailable", table);
    }

    [Fact]
    public async Task ARowFiledUnderNothing_WithNoActingUser_HasNoOwner()
    {
        foreach (var table in new[] { MatterTable, Project, Event, Document })
            (await _world.AskAsync(Ask(table))).RefusalCode.Should().Be(RecordOwnerRefusal.NoOwnerSource, table);
    }

    [Fact]
    public async Task ARowThatWouldKeepItsCreator_IsRefused_WithACodeOfItsOwn()
    {
        _world.ResolverAnswer = new RecordOwnerResolution(RecordOwnerOutcome.Unchanged, null, null, "keeps its creator");

        foreach (var table in new[] { MatterTable, Event, Document })
            (await _world.AskAsync(Ask(table, actingUser: World.Person))).RefusalCode.Should().Be("onboarding.owner_answers.keeps_creator", table);
    }

    // ── What cannot be read ───────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> UnusableParents() => new()
    {
        { Event, MatterTable }, { Communication, MatterTable }, { Document, MatterTable }, { Event, "sprk_invoice" },
        { Communication, "sprk_invoice" }, { Document, "sprk_invoice" }, { Contact, "sprk_invoice" }, { Document, Communication }, { Project, MatterTable },
    };

    [Theory]
    [MemberData(nameof(UnusableParents))]
    public async Task ARecordThatDoesNotExist_AndOneThatMayNotBeRead_AreOneAnswer(string table, string target)
    {
        var missing = Guid.Parse("4e2fffff-0000-4000-8000-000000000001");
        var question = table == Project
            ? Ask(Project, pairType: World.MatterType, pairRecord: missing)
            : Ask(table, [(target, missing)]);
        var none = await _world.AskAsync(question);

        _world.Directory.WithRecord(target, missing, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        var denied = World.Fault(unchecked((int)0x80040220));
        _world.Stamps.FailRead(target, missing, denied);
        _world.Directory.BeforeAnswer = query =>
        {
            if (query.EntityName == target)
                throw denied;
        };
        var unreadable = await _world.AskAsync(question);

        none.Should().Be(OwnerAnswer.Refused(RecordOwnerRefusal.ParentUnresolved, []));
        unreadable.Should().Be(none);
    }

    [Fact]
    public async Task AFaultOnOneQuestion_RefusesThatQuestionOnly_InTheOrderAsked()
    {
        _world.Directory.WithUnreadable("sprk_project");
        _world.Stamps.FailRead("sprk_invoice", World.Invoice);
        AskedOwnerQuestion[] asked =
        [
            new(Guid.NewGuid(), Ask(Event, [(Project, World.Project)])),
            new(Guid.NewGuid(), Ask(Event, [(MatterTable, World.Matter)])),
            new(Guid.NewGuid(), Ask(Event, [("sprk_invoice", World.Invoice)])),
            new(Guid.NewGuid(), Ask(Document, [(MatterTable, World.Matter)])),
        ];

        var answers = await _world.Answers().AnswerAsync(asked, null, CancellationToken.None);

        answers.Select(a => a.Id).Should().Equal(asked.Select(a => a.Id));
        answers.Select(a => a.Code).Should().Equal(
            "onboarding.owner_answers.unavailable", null, "onboarding.owner_answers.unavailable", null);
    }

    [Fact]
    public async Task AFaultReadingTheRecordTypeOrTheActingUser_RefusesTheQuestion()
    {
        _world.Directory.BeforeAnswer = query =>
        {
            if (query.EntityName is "sprk_recordtype_ref" or "systemuser")
                throw new TimeoutException();
        };

        (await _world.AnswerAsync(Ask(Event, pairType: World.MatterType, pairRecord: World.Matter))).Code
            .Should().Be("onboarding.owner_answers.unavailable");
        (await _world.AnswerAsync(Ask(Event, actingUser: World.Person))).Code.Should().Be("onboarding.owner_answers.unavailable");
        (await _world.AskAsync(Ask(Event, actingUser: World.Person))).Should().Be(OwnerAnswer.Undecided, "it is asked again");
    }

    [Fact]
    public async Task ADeniedReadOfATablesColumns_IsAFault()
    {
        _world.Stamps.ProbeFault = World.Fault(unchecked((int)0x80040220));

        (await _world.AnswerAsync(Ask(Event, [("sprk_invoice", World.Invoice)]))).Code.Should().Be("onboarding.owner_answers.unavailable");
    }

    private void DenyReadsOf(string table, Exception denied, Func<QueryExpression, bool>? only = null) =>
        _world.Directory.BeforeAnswer = query =>
        {
            if (query.EntityName == table && (only?.Invoke(query) ?? true))
                throw denied;
        };

    [Theory]
    [InlineData("systemuser")]
    [InlineData("businessunit")]
    [InlineData("team")]
    public async Task ADeniedReadForARowThatNamesNoRecord_IsAFault(string table)
    {
        DenyReadsOf(table, World.Fault(unchecked((int)0x80040220)));

        foreach (var asked in new[] { MatterTable, Event, Document })
            (await _world.AnswerAsync(Ask(asked, actingUser: World.Person))).Code.Should().Be("onboarding.owner_answers.unavailable", asked);
    }

    [Fact]
    public async Task ADeniedReadOfTheActingUsersUnit_IsAFault_WhenTheOwnerStepAsksIt()
    {
        DenyReadsOf("systemuser", World.Fault(unchecked((int)0x80040220)),
            query => query.Criteria.Conditions.Any(c => c.AttributeName == "isdisabled"));

        (await _world.AnswerAsync(Ask(MatterTable, actingUser: World.Person))).Code.Should().Be("onboarding.owner_answers.unavailable");
    }

    [Theory]
    [InlineData("team", "prvReadTeam", "onboarding.owner_answers.unavailable")]
    [InlineData("businessunit", "prvReadBusinessUnit", "onboarding.owner_answers.unavailable")]
    [InlineData(MatterTable, "prvReadsprk_Matter", "record_owner_parent_unresolved")]
    [InlineData("sprk_recordtype_ref", "prvReadsprk_RecordType_Ref", "record_owner_parent_unresolved")]
    public async Task ADeniedRead_OfAFiledRow_IsTheParentsOnlyWhenItWasOfTheParentOrItsType(string table, string privilege, string code)
    {
        DenyReadsOf(table, World.Denied(privilege));

        (await _world.AnswerAsync(Ask(Event, pairType: World.MatterType, pairRecord: World.Matter))).Code.Should().Be(code);
        (await _world.AnswerAsync(Ask(Project, pairType: World.MatterType, pairRecord: World.Matter))).Code.Should().Be(code);
    }

    private static HttpRequestException Http403(string reason) => new(reason, null, HttpStatusCode.Forbidden);

    [Theory]
    [InlineData("Response status code does not indicate success: 403 (Forbidden).", "onboarding.owner_answers.unavailable")]
    [InlineData("Principal user is missing prvReadsprk_Matter privilege", "record_owner_parent_unresolved")]
    [InlineData("Principal user is missing prvReadTeam privilege", "onboarding.owner_answers.unavailable")]
    public async Task AnHttpRefusal_IsTheParentsOnlyWhenItNamesThePrivilege(string reason, string code)
    {
        // The parent's own read (an event's, a project's) and the read of the record an invoice is stamped from.
        DenyReadsOf(MatterTable, Http403(reason));
        _world.Stamps.FailRead("sprk_invoice", World.Invoice, Http403(reason));

        (await _world.AnswerAsync(Ask(Event, [(MatterTable, World.Matter)]))).Code.Should().Be(code);
        (await _world.AnswerAsync(Ask(Project, pairType: World.MatterType, pairRecord: World.Matter))).Code.Should().Be(code);
        (await _world.AnswerAsync(Ask(Event, [("sprk_invoice", World.Invoice)]))).Code.Should().Be(code);
    }

    [Fact]
    public async Task Cancellation_EndsTheCall()
    {
        using var cancelled = new CancellationTokenSource();
        _world.Directory.BeforeAnswer = _ => { cancelled.Cancel(); cancelled.Token.ThrowIfCancellationRequested(); };

        var act = () => _world.Answers().AnswerAsync([new(Guid.NewGuid(), Ask(Event, actingUser: World.Person))], null, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Reads ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Documents_FiledUnderMatters_ReadEachMatterOnce_AndTheConfigurationOncePerCall()
    {
        var matters = Enumerable.Range(1, 5).Select(i => Guid.Parse($"4e2eeeee-0000-4000-8000-00000000000{i}")).ToList();
        foreach (var matter in matters)
            _world.Directory.WithOrdinaryRoot(MatterTable, matter);
        var asked = matters.Concat(matters).Select(m => new AskedOwnerQuestion(Guid.NewGuid(), Ask(Document, [(MatterTable, m)]))).ToList();

        var answers = await _world.Answers().AnswerAsync(asked, null, CancellationToken.None);

        answers.Should().HaveCount(10).And.OnlyContain(a => a.TeamId == Directory.ChildTeam);
        _world.Directory.QueriedEntities.GroupBy(e => e).ToDictionary(g => g.Key, g => g.Count()).Should().Equal(
            new Dictionary<string, int> { [MatterTable] = 5, ["businessunit"] = 1, ["team"] = 1 });
    }

    [Fact]
    public async Task AFurtherActingUser_CostsHisOwnRead_AndAWalkOnlyWhenHisUnitIsNew()
    {
        var newUnit = Guid.Parse("4e200000-0000-4000-8000-000000000042");
        var (sameUnit, customerUnit, elsewhere) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _world.Directory
            .WithBusinessUnit(newUnit, "Tax", parent: Directory.ChildBu)
            .WithTeam(Guid.NewGuid(), newUnit, isDefault: true, teamType: 0, "Tax")
            .WithUser(sameUnit, Guid.NewGuid(), Directory.CustomerChildBu)
            .WithUser(customerUnit, Guid.NewGuid(), Directory.ChildBu)
            .WithUser(elsewhere, Guid.NewGuid(), newUnit);
        var answers = _world.Answers();

        // Users: his check and the owner step's own read. Units: the customer's unit and the root (2), a unit below it (3).
        (await ReadsOf(World.Person)).Should().Be((2, 5));
        (await ReadsOf(sameUnit)).Should().Be((2, 0));
        (await ReadsOf(customerUnit)).Should().Be((2, 0));
        (await ReadsOf(elsewhere)).Should().Be((2, 3));

        async Task<(int Users, int Units)> ReadsOf(Guid user)
        {
            var (users, units) = (_world.Directory.UserKeyColumns.Count, _world.Directory.BusinessUnitIdReads);
            var answer = (await answers.AnswerAsync([new(Guid.NewGuid(), Ask(MatterTable, actingUser: user))], null, CancellationToken.None)).Single();
            answer.State.Should().Be("owned", answer.Code);
            return (_world.Directory.UserKeyColumns.Count - users, _world.Directory.BusinessUnitIdReads - units);
        }
    }

    [Fact]
    public async Task ABusinessUnitThatCouldNotBeRead_IsReadAgainForTheNextActingUser()
    {
        var other = Guid.NewGuid();
        _world.Directory.WithUser(other, Guid.NewGuid(), Directory.CustomerChildBu);
        var failed = false;
        DenyReadsOf("businessunit", new TimeoutException(), _ => !failed && (failed = true));

        var answers = await _world.Answers().AnswerAsync(
            [new(Guid.NewGuid(), Ask(MatterTable, actingUser: World.Person)), new(Guid.NewGuid(), Ask(MatterTable, actingUser: other))],
            null, CancellationToken.None);

        answers.Select(a => a.Code ?? a.State).Should().Equal("onboarding.owner_answers.unavailable", "owned");
    }

    // ── End to end: the row the job writes is accepted over the answer ────────────────────────────────────────────

    public static TheoryData<string> LoadedRows() => new()
    {
        "a document under an invoice whose matter is stamped", "an event under an invoice whose matter is stamped",
        "a pair with an empty lookup", "a party pair", "a document with only its canonical document", "a contact with an invoice",
        "an unfiled matter", "a document under a service request",
    };

    [Theory]
    [MemberData(nameof(LoadedRows))]
    public async Task TheAnswersParents_AreTheRows_SoTheLoadAcceptsIt(string name)
    {
        var (table, values, team) = name switch
        {
            "a document under an invoice whose matter is stamped" => (Document,
                new (string, object)[] { (Column(Document, "sprk_invoice"), new EntityReference("sprk_invoice", World.Invoice)) }, Directory.ChildTeam),
            "an event under an invoice whose matter is stamped" => (Event,
                [("sprk_regardinginvoice", new EntityReference("sprk_invoice", World.Invoice))], Directory.ChildTeam),
            "a pair with an empty lookup" => (Event, Pair(World.MatterType, World.Matter), Directory.ChildTeam),
            "a party pair" => (Event,
                [.. Pair(World.ContactType, World.Contact), ("sprk_regardingcontact", new EntityReference(Contact, World.Contact))], Directory.CustomerChildTeam),
            "a document with only its canonical document" => (Document,
                [("sprk_canonicaldocument", new EntityReference(Document, World.CanonicalDocument))], Directory.CustomerChildTeam),
            "a contact with an invoice" => (Contact, [("sprk_invoice", new EntityReference("sprk_invoice", World.Invoice))], Directory.ChildTeam),
            "a document under a service request" => (Document,
                [("sprk_relatedservicerequest", new EntityReference("sprk_servicerequest", World.ServiceRequest))], Directory.CustomerChildTeam),
            _ => (MatterTable, Array.Empty<(string, object)>(), Directory.CustomerChildTeam),
        };

        var row = new Entity(table) { ["sprk_description"] = "d" };
        foreach (var (column, value) in values)
            row[column] = value;
        var written = RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        })) with
        { MappedCreatorId = World.Person };
        written.Row["ownerid"] = new EntityReference("team", team);
        var answers = new OwnerFixture.FactLoader<OwnerQuestion, OwnerAnswer>(OwnerAnswer.Fact, ThroughTheWire);

        var decision = (await new RecordInvariantRegistry(RecordInvariants.Entries,
        [
            answers,
            RecordNumberFixture.NoNumberTaken,
            RecordNumberFixture.EveryParentStandard,
            new OwnerFixture.FactLoader<Guid, OwnerTeamScope>(OwnerScopeCheck.TeamScope, _ => OwnerTeamScope.InScope),
            new OwnerFixture.FactLoader<MappingPlanKey, MappingPlan>(MappingPlan.Fact, _ => MappingPlan.NoProfile),
            new OwnerFixture.FactLoader<Guid, string>(RegardingRecordUrlCheck.RecordTypeTable, id => World.Types[id]),
            new OwnerFixture.FactLoader<IntermediateRowKey, CoreAncestorRowDerivation>(CoreAncestorStampCheck.IntermediateRow,
                key => new(CoreAncestorRowKind.Derived, [new CoreAncestorStamp(MatterTable, "sprk_regardingmatter", World.MatterInSubUnit)])
                { RowVersion = OwnerFixture.ParentVersion }),
        ]).EvaluateAsync(table, [written], OwnerFixture.Context)).Single();

        answers.Asked.Should().ContainSingle();
        decision.Code.Should().BeNull(decision.Reason);
    }

    private static (string, object)[] Pair(Guid type, Guid record) =>
        [(RecordColumnSets.RegardingPairTypeColumn, new EntityReference("sprk_recordtype_ref", type)), (RecordColumnSets.RegardingPairIdColumn, record.ToString("D"))];

    /// <summary>The question through the route's own request reader and the answer through the loader's own response reader.</summary>
    private OwnerAnswer ThroughTheWire(OwnerQuestion question)
    {
        var id = Guid.NewGuid();
        var request = JsonSerializer.SerializeToUtf8Bytes(new OwnerAnswersRequest
        {
            Questions =
            [
                new OwnerAnswersQuestion
                {
                    Id = id,
                    Table = question.Table,
                    Parents = [.. question.Parents.Select(p => new OwnerAnswersQuestionParent { Column = p.Column, Id = p.Id })],
                    PairTypeId = question.PairTypeId,
                    PairRecordId = question.PairRecordId,
                    ActingUserId = question.ActingUserId,
                },
            ],
        });
        var (asked, invalid) = OwnerAnswersRequestReader.Read(request);
        invalid.Should().BeNull();
        asked!.Single().Question.Should().Be(question);

        var answers = _world.Answers().AnswerAsync(asked!, null, CancellationToken.None).GetAwaiter().GetResult();
        var response = JsonSerializer.Deserialize<OwnerAnswersResponse>(
            JsonSerializer.Serialize(new OwnerAnswersResponse(OwnerAnswersContract.LoadingStatus, answers)));
        return OwnerAnswersContract.Read(response, [id], OwnerAnswerUse.Write)[id];
    }
}
