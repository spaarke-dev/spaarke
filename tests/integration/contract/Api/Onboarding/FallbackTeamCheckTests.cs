using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;
using World = Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding.OwnerAnswersWorld;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// Which team may own the rows of a load that nothing else gives an owner (data-onboarding task 035, <see cref="FallbackTeamCheck"/>):
/// every rule passing, refusing and not to be told, over the directory of <see cref="OwnerAnswersWorld"/>.
/// </summary>
public sealed class FallbackTeamCheckTests
{
    private static readonly Guid Other = Guid.Parse("03530000-0000-4000-8000-0000000000a1");
    private static readonly Guid Unit = Guid.Parse("03530000-0000-4000-8000-0000000000b1");
    private static readonly Guid UnitBelow = Guid.Parse("03530000-0000-4000-8000-0000000000b2");
    private static readonly Guid SecondUnit = Guid.Parse("03530000-0000-4000-8000-0000000000b3");

    private readonly World _world = new();

    private FallbackTeamCheck Check() => new(_world.Entities(), _world.Configuration, _world.DirectTeam, _world.AnswersLog);

    private async Task<FallbackTeamAnswer> AskAsync(Guid team) => await Check().CheckAsync(team, CancellationToken.None);

    private async Task Expect(FallbackTeamVerdict verdict, string reason, Guid? team = null)
    {
        var answer = await AskAsync(team ?? World.FallbackTeam);

        answer.Reason.Should().Be(reason);
        answer.Verdict.Should().Be(verdict);
        answer.Name.Should().BeNull("only an allowed team is shown to a person");
        _world.AnswersLog.Entries.Should().ContainSingle()
            .Which.Level.Should().Be(verdict == FallbackTeamVerdict.CouldNotFinish ? LogLevel.Error : LogLevel.Warning);
    }

    private void FailReadsOf(string table, Func<QueryExpression, bool>? when = null, Exception? fault = null) =>
        _world.Directory.BeforeAnswer = query =>
        {
            if (query.EntityName == table && (when?.Invoke(query) ?? true))
                throw fault ?? new TimeoutException();
        };

    private static bool Reads(QueryExpression query, string column, object value) =>
        query.Criteria.Conditions.Any(c => c.AttributeName == column && c.Values.Contains(value));

    [Fact]
    public async Task ANamedOwnerTeamOfTheCustomersUnits_IsAllowed_WithItsName()
    {
        var answer = await AskAsync(World.FallbackTeam);

        answer.Should().Be(new FallbackTeamAnswer(FallbackTeamVerdict.Allowed, World.FallbackTeam, World.FallbackTeamName, "Allowed"));
        _world.AnswersLog.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ATeamOfAUnitBelowTheCustomersTopUnit_IsAllowed()
    {
        _world.Directory.WithTeam(Other, Directory.CustomerChildBu, isDefault: false, teamType: 0, "Below");

        (await AskAsync(Other)).Verdict.Should().Be(FallbackTeamVerdict.Allowed);
    }

    // ── 1. A non-default Owner team in the customer's units ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("no team")]
    [InlineData("a default team")]
    [InlineData("an access team")]
    [InlineData("a group team")]
    public async Task ATeamThatCannotOwnRecordsByChoice_IsNotAllowed(string kind)
    {
        if (kind != "no team")
        {
            _world.Directory.WithTeam(Other, Directory.ChildBu, isDefault: kind == "a default team",
                teamType: kind switch { "an access team" => 1, "a group team" => 2, _ => 0 }, "Another");
        }

        await Expect(FallbackTeamVerdict.NotAllowed, "NotFound", Other);
    }

    [Theory]
    [InlineData("the root unit")]
    [InlineData("another unit under the root")]
    [InlineData("the Secure Record unit")]
    [InlineData("a unit below the Secure Record unit")]
    public async Task ATeamOutsideTheCustomersUnits_IsNotAllowed(string place)
    {
        _world.Directory.WithBusinessUnit(Unit, "Another customer", parent: Directory.GeneralBu).WithBusinessUnit(UnitBelow, "Below", parent: Directory.SecureBu);
        _world.Directory.WithTeam(Other, place switch
        {
            "the root unit" => Directory.GeneralBu,
            "another unit under the root" => Unit,
            "the Secure Record unit" => Directory.SecureBu,
            _ => UnitBelow,
        }, isDefault: false, teamType: 0, "Another");

        await Expect(FallbackTeamVerdict.NotAllowed, "OutsideCustomerUnit", Other);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an id")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("06fbf21c-1872-f011-b4cb-7c1e52671ad0")]
    public async Task WithoutTheCustomersUnit_ItCannotFinish(string? setting)
    {
        _world.Directory.CustomerBusinessUnitSetting = setting;

        await Expect(FallbackTeamVerdict.CouldNotFinish, "CustomerUnitUnresolved");
    }

    [Theory]
    [InlineData("a unit above it is not there")]
    [InlineData("the units above it go in a circle")]
    public async Task AChainThatCannotBeRead_CannotFinish(string why)
    {
        _world.Directory.WithBusinessUnit(Unit, "Lost", parent: why == "a unit above it is not there" ? Guid.NewGuid() : UnitBelow)
            .WithBusinessUnit(UnitBelow, "Circle", parent: Unit)
            .WithTeam(Other, Unit, isDefault: false, teamType: 0, "Another");

        await Expect(FallbackTeamVerdict.CouldNotFinish, "PlacementUnread", Other);
    }

    /// <summary>A team row without its unit, and a unit that is gone when its top unit is looked for.</summary>
    [Theory]
    [InlineData("the team's unit")]
    [InlineData("the unit, the second time")]
    public async Task APlaceThatWasNotReturned_CannotFinish(string missing)
    {
        var unitReads = 0;
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                var rows = _world.Directory.Answer(query);
                if (missing == "the team's unit" && query.EntityName == "team")
                    rows.Entities.ToList().ForEach(team => team.Attributes.Remove("businessunitid"));
                if (missing != "the team's unit" && Reads(query, "businessunitid", Directory.CustomerChildBu) && ++unitReads == 2)
                    return new EntityCollection();
                return rows;
            });
        _world.Directory.WithTeam(Other, Directory.CustomerChildBu, isDefault: false, teamType: 0, "Below");

        var answer = await new FallbackTeamCheck(dataverse.Object, _world.Configuration, _world.DirectTeam, _world.AnswersLog)
            .CheckAsync(Other, CancellationToken.None);

        answer.Reason.Should().Be("PlacementUnread");
        answer.Verdict.Should().Be(FallbackTeamVerdict.CouldNotFinish);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ATeamWithoutAName_CannotFinish(string name)
    {
        _world.Directory.WithTeam(Other, Directory.ChildBu, isDefault: false, teamType: 0, name);

        await Expect(FallbackTeamVerdict.CouldNotFinish, "TeamIncomplete", Other);
    }

    // ── 2. Its unit and every unit above it are enabled ───────────────────────────────────────────────────────────────

    /// <summary>A team two units below the root: its own unit, the customer's top unit, and the root.</summary>
    public static TheoryData<string> ItsUnits() => new() { "its own", "the one above", "the root" };

    private static Guid UnitOf(string unit) =>
        unit switch { "its own" => Directory.CustomerChildBu, "the one above" => Directory.ChildBu, _ => Directory.GeneralBu };

    [Theory]
    [MemberData(nameof(ItsUnits))]
    public async Task ADisabledUnitOnTheWayToTheRoot_IsNotAllowed(string unit)
    {
        _world.Directory.WithTeam(Other, Directory.CustomerChildBu, isDefault: false, teamType: 0, "Below").WithBusinessUnitState(UnitOf(unit), disabled: true);

        await Expect(FallbackTeamVerdict.NotAllowed, "UnitDisabled", Other);
    }

    [Theory]
    [MemberData(nameof(ItsUnits))]
    public async Task AUnitWhoseStateWasNotReturned_CannotFinish(string unit)
    {
        _world.Directory.WithTeam(Other, Directory.CustomerChildBu, isDefault: false, teamType: 0, "Below").WithBusinessUnitState(UnitOf(unit), disabled: null);

        await Expect(FallbackTeamVerdict.CouldNotFinish, "UnitStateUnread", Other);
    }

    [Fact]
    public async Task ADisabledUnitThatIsNotAboveTheTeam_DoesNotMatter()
    {
        _world.Directory.WithBusinessUnitState(Directory.CustomerChildBu, disabled: true);

        (await AskAsync(World.FallbackTeam)).Verdict.Should().Be(FallbackTeamVerdict.Allowed);
    }

    // ── 3. The Secure Record owner team ───────────────────────────────────────────────────────────────────────────────

    /// <summary>The environment names a Secure Record owner team that its unit does not hold: no team can be told from it.</summary>
    [Fact]
    public async Task ASecureTeamThatCannotBeTold_CannotFinish()
    {
        _world.Settings["SecureRecord:BusinessUnitName"] = Directory.SecureBuName;
        _world.Settings["SecureRecord:OwnerTeamName"] = "A name no team has";

        await Expect(FallbackTeamVerdict.CouldNotFinish, "SecureTeamUndetermined");
    }

    // ── 4. The reserved units ─────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> ReservedNames() => new() { FallbackTeamCheck.OntologyWriterBusinessUnitName, ExternalCollaboratorPlacement.BusinessUnitName };

    [Theory]
    [MemberData(nameof(ReservedNames))]
    public async Task ATeamInOrBelowAReservedUnit_IsNotAllowed_AndTheLogDoesNotSayWhich(string name)
    {
        _world.Directory.WithBusinessUnit(Unit, name, parent: Directory.ChildBu).WithBusinessUnit(UnitBelow, "Below", parent: Unit)
            .WithTeam(Other, Unit, isDefault: false, teamType: 0, "In it").WithTeam(SecondUnit, UnitBelow, isDefault: false, teamType: 0, "Below it");

        foreach (var team in new[] { Other, SecondUnit })
        {
            _world.AnswersLog.Entries.Clear();
            await Expect(FallbackTeamVerdict.NotAllowed, "ReservedUnit", team);
        }

        (await AskAsync(World.FallbackTeam)).Verdict.Should().Be(FallbackTeamVerdict.Allowed, "it is beside the reserved unit, not in it");
        _world.AnswersLog.Written.Should().NotContain(line => line.Contains(name, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(ReservedNames))]
    public async Task AReservedNameThatTwoUnitsCarry_CannotFinish(string name)
    {
        _world.Directory.WithBusinessUnit(Unit, name, parent: Directory.GeneralBu).WithBusinessUnit(SecondUnit, name, parent: Directory.GeneralBu);

        await Expect(FallbackTeamVerdict.CouldNotFinish, "ReservedUnitAmbiguous");
    }

    [Theory]
    [MemberData(nameof(ReservedNames))]
    public async Task AReservedUnitThatCannotBeRead_CannotFinish(string name)
    {
        FailReadsOf("businessunit", query => Reads(query, "name", name));

        await Expect(FallbackTeamVerdict.CouldNotFinish, nameof(TimeoutException));
    }

    // ── 5. The Direct message owner team ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheDirectMessageOwnerTeam_IsNotAllowed_AndAnotherTeamIs()
    {
        _world.DirectTeam = new DirectMessageOwnerTeamDouble().WithDirectTeam(World.FallbackTeam).Lookup();
        await Expect(FallbackTeamVerdict.NotAllowed, "DirectTeam");

        _world.DirectTeam = new DirectMessageOwnerTeamDouble().WithDirectTeam(Other).Lookup();
        (await AskAsync(World.FallbackTeam)).Verdict.Should().Be(FallbackTeamVerdict.Allowed);
    }

    [Theory]
    [InlineData("the configured team is not there")]
    [InlineData("the read fails")]
    [InlineData("two teams carry the name")]
    public async Task ADirectMessageOwnerTeamThatCannotBeTold_CannotFinish(string why)
    {
        var directory = why switch
        {
            "the read fails" => new DirectMessageOwnerTeamDouble { Faults = true },
            "two teams carry the name" => new DirectMessageOwnerTeamDouble().WithDirectTeam(Other).WithDirectTeam(Unit),
            _ => new DirectMessageOwnerTeamDouble(),
        };
        _world.DirectTeam = directory.Lookup();

        await Expect(FallbackTeamVerdict.CouldNotFinish, "DirectTeamUndetermined");
    }

    // ── A read that fails, and what is kept for the call ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("team")]
    [InlineData("businessunit")]
    public async Task ATeamOrAUnitThatCannotBeRead_CannotFinish(string table)
    {
        FailReadsOf(table);

        await Expect(FallbackTeamVerdict.CouldNotFinish, nameof(TimeoutException));
    }

    [Fact]
    public async Task WhatWasTold_IsKeptForTheCall_AndAFaultIsNot()
    {
        var check = Check();
        FailReadsOf("team");
        (await check.CheckAsync(World.FallbackTeam, CancellationToken.None)).Verdict.Should().Be(FallbackTeamVerdict.CouldNotFinish);

        _world.Directory.BeforeAnswer = null;
        (await check.CheckAsync(World.FallbackTeam, CancellationToken.None)).Verdict.Should().Be(FallbackTeamVerdict.Allowed, "a fault is read again");
        (await check.CheckAsync(Directory.ChildTeam, CancellationToken.None)).Verdict.Should().Be(FallbackTeamVerdict.NotAllowed);

        _world.Directory.QueriedEntities.Clear();
        (await check.CheckAsync(World.FallbackTeam, CancellationToken.None)).Verdict.Should().Be(FallbackTeamVerdict.Allowed);
        (await check.CheckAsync(Directory.ChildTeam, CancellationToken.None)).Verdict.Should().Be(FallbackTeamVerdict.NotAllowed);
        _world.Directory.QueriedEntities.Should().BeEmpty();
    }

    [Fact]
    public async Task TheCallersCancellation_Propagates()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await FluentActions.Invoking(() => Check().CheckAsync(World.FallbackTeam, cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Invoking(() => Check().EnabledPeopleAsync(World.FallbackTeam, cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
        _world.AnswersLog.Entries.Should().BeEmpty();
    }

    // ── The people ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The team holds two enabled people, a disabled one and an application user.</summary>
    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task ThePeople_AreTheEnabledUsersThatAreNoApplication_OverEveryPage(int rowsPerPage)
    {
        _world.Directory.RowsPerPage = rowsPerPage;

        (await Check().EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None)).Should().Be(2);
    }

    [Fact]
    public async Task ATeamWithoutMembers_HasNoPeople_WhichIsKnown() =>
        (await Check().EnabledPeopleAsync(Directory.CustomerChildTeam, CancellationToken.None)).Should().Be(0);

    [Fact]
    public async Task PeopleThatCannotBeRead_AreNotKnown_AndAreReadAgain()
    {
        var check = Check();
        FailReadsOf("systemuser");
        (await check.EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None)).Should().BeNull();
        _world.AnswersLog.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);

        _world.Directory.BeforeAnswer = null;
        (await check.EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None)).Should().Be(2);
        _world.Directory.QueriedEntities.Clear();
        (await check.EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None)).Should().Be(2);
        _world.Directory.QueriedEntities.Should().BeEmpty();
    }

    [Fact]
    public async Task AMemberWhoseStateWasNotReturned_LeavesTheCountUnknown()
    {
        _world.Directory.WithUserState(World.Person, disabled: null);

        (await Check().EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None)).Should().BeNull();
    }

    /// <summary>The team holds two enabled people; one of them is made another kind of user.</summary>
    [Theory]
    [InlineData(0, false, 2)]
    [InlineData(1, false, 2)]
    [InlineData(2, false, 2)]
    [InlineData(3, false, 1)]
    [InlineData(4, false, 1)]
    [InlineData(5, false, 1)]
    [InlineData(0, true, 1)]
    public async Task ThePeople_AreCountedByTheirAccessModeAndApplicationId(int accessMode, bool isApplication, int people)
    {
        _world.Directory.WithPrincipalKind(World.Person, isApplication ? Guid.NewGuid() : null, accessMode);

        (await Check().EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None)).Should().Be(people);
    }

    [Fact]
    public async Task AMemberWhoseAccessModeWasNotReturned_LeavesTheCountUnknown()
    {
        _world.Directory.WithPrincipalKind(World.Person, applicationId: null, accessMode: null);

        (await Check().EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None)).Should().BeNull();
        _world.AnswersLog.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    // ── What a log may hold ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoLogAndNoText_NamesATeam()
    {
        (await AskAsync(World.FallbackTeam)).ToString().Should().NotContain(World.FallbackTeamName).And.Contain(World.FallbackTeam.ToString());

        _world.DirectTeam = new DirectMessageOwnerTeamDouble().WithDirectTeam(World.FallbackTeam).Lookup();
        await AskAsync(World.FallbackTeam);
        FailReadsOf("businessunit", fault: new InvalidOperationException(World.FallbackTeamName));
        await AskAsync(World.FallbackTeam);
        FailReadsOf("systemuser", fault: new InvalidOperationException(World.FallbackTeamName));
        await Check().EnabledPeopleAsync(World.FallbackTeam, CancellationToken.None);

        _world.AnswersLog.Written.Should().HaveCount(3).And.NotContain(line => line.Contains(World.FallbackTeamName, StringComparison.Ordinal));
    }
}
