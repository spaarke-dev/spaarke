using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.FeedWorld;
using static Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp.OdpWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Connectors.Odp;

/// <summary>
/// spaarke-rules-engine-r1 task 511: <see cref="OrdinaryRightCheck.OrdinaryAsync"/> for rights named by id. The rule itself is covered through
/// the poller (<see cref="OdpSecureRightTests"/>); here: which rights are read, and what a failed check does.
/// </summary>
public sealed class OrdinaryRightCheckTests
{
    private static readonly Guid Closed = Guid.Parse("50200000-0000-4000-8000-0000000000c1");

    private static OrdinaryRightCheck Check(OdpWorld world, bool hasSettings = true) => new(
        world.Rows.Mock.Object,
        new SecureChildShareSynchronizer(
            world.Rows.Mock.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
            hasSettings ? SecureChildShareWorld.Configuration() : new ConfigurationBuilder().Build(),
            NullLogger<SecureChildShareSynchronizer>.Instance),
        NullLogger.Instance);

    [Fact]
    public async Task Ordinary_rights_are_named_also_when_they_are_inactive_and_a_protected_or_missing_one_is_not()
    {
        using var world = new OdpWorld();
        var closed = RightRow(Closed, "99000003");
        closed["statecode"] = new OptionSetValue(1);
        var secure = RightRow(SecondRight, "99000002");
        secure["sprk_issecure"] = true;
        world.Parents.AddRange([RightRow(Right, WatchedNumber), closed, secure]);

        var ordinary = await Check(world).OrdinaryAsync([Right, Closed, SecondRight, Guid.NewGuid(), Right], CancellationToken.None);

        ordinary.Should().BeEquivalentTo([Right, Closed]);
    }

    [Fact]
    public async Task A_check_that_cannot_be_made_throws_and_names_no_right()
    {
        using var world = new OdpWorld();
        world.Parents.Add(RightRow(Right, WatchedNumber));
        world.AfterSecureTeamRead = () => throw new TimeoutException();

        var check = () => Check(world).OrdinaryAsync([Right], CancellationToken.None);

        await check.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public async Task Secure_settings_that_find_no_unit_or_team_leave_every_right_out_as_a_failed_check(bool hasSettings, bool hasUnit, bool isCleared)
    {
        using var world = new OdpWorld();
        world.SecureTeams.Clear();
        if (!hasUnit)
            world.SecureUnits.Clear();

        var (cleared, failed) = await Check(world, hasSettings).ClearedAsync([RightRow(Right, WatchedNumber)], CancellationToken.None);

        failed.Should().Be(!isCleared);
        cleared.Should().BeEquivalentTo(isCleared ? new[] { Right } : []);
    }

    [Fact]
    public async Task No_right_asks_nothing()
    {
        using var world = new OdpWorld();
        world.Rows.Mock.Invocations.Clear();

        (await Check(world).OrdinaryAsync([], CancellationToken.None)).Should().BeEmpty();

        world.Rows.Mock.Invocations.Should().BeEmpty();
    }
}
