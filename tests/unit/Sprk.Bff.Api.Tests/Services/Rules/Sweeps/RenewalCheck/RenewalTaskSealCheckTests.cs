using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using World = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>spaarke-rules-engine-r1 task 405l: what the renewal check's one seal check answers about a row, for each start of sealing.</summary>
public sealed class RenewalTaskSealCheckTests
{
    private const string Due = "period:1/due";

    [Fact(DisplayName = "405l seal: verified, changed, made before the start and unsealed after it are four answers; a verified row comes with it")]
    public async Task TheFourAnswersOfARow()
    {
        var world = await World.CreateAsync();
        var seal = await world.SealAsync();
        var changed = world.AddTask(Due);
        changed[EngineEventColumns.RuleVersion] = "2";

        Of(seal, world.AddTask(Due)).Should().Be((true, RenewalSealState.Verified, true));
        Of(seal, changed).Should().Be((true, RenewalSealState.Mismatch, false));
        Of(seal, Unsealed(world, World.SealStart.AddSeconds(-1))).Should().Be((true, RenewalSealState.MadeBeforeSeal, false));
        Of(seal, Unsealed(world, World.SealStart.AddSeconds(1))).Should().Be((true, RenewalSealState.HasNoSeal, false));
    }

    [Fact(DisplayName = "405l seal: a row created at the very start of sealing has no seal; it was not made before it")]
    public async Task AtTheVeryStart()
    {
        var world = await World.CreateAsync();

        Of(await world.SealAsync(), Unsealed(world, World.SealStart)).State.Should().Be(RenewalSealState.HasNoSeal);
    }

    [Fact(DisplayName = "405l seal: with no start recorded no row is made before it")]
    public async Task WithNoStartRecorded()
    {
        var world = await World.CreateAsync();
        world.Table("environmentvariablevalue").Clear();
        var seal = await world.SealAsync();

        seal.StartIsKnown.Should().BeTrue("the read answered that there is none");
        Of(seal, Unsealed(world, World.SealStart.AddYears(-1))).State.Should().Be(RenewalSealState.HasNoSeal);
        Of(seal, world.AddTask(Due)).State.Should().Be(RenewalSealState.Verified);
    }

    [Fact(DisplayName = "405l seal: with a start that cannot be read an unsealed row is not classed; a sealed row does not need the start")]
    public async Task WithAStartThatCannotBeRead()
    {
        var world = await World.CreateAsync();
        world.Fault = q => q.EntityName == "environmentvariablevalue" ? new TimeoutException() : null;
        var seal = await world.SealAsync();

        seal.StartIsKnown.Should().BeFalse();
        var unsealed = seal.Ask(Unsealed(world, World.SealStart.AddYears(-1)));
        unsealed.State.Should().Be(RenewalSealState.NotAvailable);
        FluentActions.Invoking(() => unsealed.ForComparison).Should().Throw<InvalidOperationException>();
        Of(seal, world.AddTask(Due)).State.Should().Be(RenewalSealState.Verified);
    }

    [Fact(DisplayName = "405l seal: the start is read once for a tick, and the fault of one tick is not kept for the next")]
    public async Task TheStartIsReadOncePerTick()
    {
        var world = await World.CreateAsync();
        world.Fault = q => q.EntityName == "environmentvariablevalue" ? new TimeoutException() : null;
        (await world.SealAsync()).StartIsKnown.Should().BeFalse();
        world.Fault = null;

        var seal = await world.SealAsync();
        world.Queries.Clear();
        for (var i = 0; i < 3; i++)
            seal.Ask(Unsealed(world, World.SealStart));

        seal.StartIsKnown.Should().BeTrue();
        world.Queries.Should().BeEmpty();
    }

    [Fact(DisplayName = "405l seal: a row this application did not create for nobody has no answer of its own, whatever it holds")]
    public async Task ARowOfAPerson_HasNoAnswer()
    {
        var world = await World.CreateAsync();
        var seal = await world.SealAsync();
        foreach (var row in new[] { world.AddTask(Due), Unsealed(world, World.SealStart.AddSeconds(-1)) })
        {
            row["createdby"] = new EntityReference("systemuser", World.Person);
            Of(seal, row).Should().Be((false, null, false));
            seal.Ask(row).ForComparison.Should().BeNull();
        }
    }

    [Theory(DisplayName = "405l seal: the comparison's code for each answer")]
    [InlineData(nameof(RenewalSealState.Verified), nameof(RenewalTaskSeal.Verified))]
    [InlineData(nameof(RenewalSealState.Mismatch), nameof(RenewalTaskSeal.Mismatch))]
    [InlineData(nameof(RenewalSealState.MadeBeforeSeal), nameof(RenewalTaskSeal.MadeBeforeSeal))]
    [InlineData(nameof(RenewalSealState.HasNoSeal), nameof(RenewalTaskSeal.HasNoSeal))]
    public void TheComparisonsCode(string state, string expected) =>
        new RenewalSealAnswer(true, Enum.Parse<RenewalSealState>(state), null).ForComparison.Should().Be(Enum.Parse<RenewalTaskSeal>(expected));

    private static Entity Unsealed(RenewalCheckReaderWorld world, DateTime createdOn) => world.AddTask(Due, isSealed: false, change: r => r["createdon"] = createdOn);

    private static (bool AppCreated, RenewalSealState? State, bool HasRow) Of(RenewalTaskSealCheck seal, Entity row)
    {
        var answer = seal.Ask(row);
        return (answer.AppCreated, answer.State, answer.Verified is not null);
    }
}
