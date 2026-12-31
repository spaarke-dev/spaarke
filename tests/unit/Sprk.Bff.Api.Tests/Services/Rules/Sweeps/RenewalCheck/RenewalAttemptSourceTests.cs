using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>spaarke-rules-engine-r1 task 405l: the place where the newest attempt of a period comes from.</summary>
public sealed class RenewalAttemptSourceTests
{
    [Fact(DisplayName = "405l attempts: with no store of attempts the answer is \"none\"")]
    public async Task WithoutAStore_None() =>
        (await new RenewalAttemptSource().ReadAsync(Guid.NewGuid(), "slot", CancellationToken.None)).Should().BeEmpty();

    [Fact(DisplayName = "405l attempts: the store's attempts are given for the right and slot that were asked")]
    public async Task TheStoresAttempts()
    {
        var right = Guid.NewGuid();
        var attempt = new RenewalAttempt { TaskIds = [Guid.NewGuid()], Run = null, CloseRefusedNoRow = false };
        var source = new RenewalAttemptSource((r, s, _) => Task.FromResult<IReadOnlyDictionary<int, RenewalAttempt>>(
            r == right && s == "slot" ? new Dictionary<int, RenewalAttempt> { [4] = attempt } : new Dictionary<int, RenewalAttempt>()));

        (await source.ReadAsync(right, "slot", CancellationToken.None))[4].Should().BeSameAs(attempt);
        (await source.ReadAsync(right, "other", CancellationToken.None)).Should().BeEmpty();
    }

    [Fact(DisplayName = "405l attempts: a fault, and no answer, are thrown and are never \"none\"")]
    public async Task AFault_IsThrown()
    {
        await new RenewalAttemptSource((_, _, _) => throw new TimeoutException())
            .Invoking(s => s.ReadAsync(Guid.NewGuid(), "slot", CancellationToken.None)).Should().ThrowAsync<TimeoutException>();
        await new RenewalAttemptSource((_, _, _) => Task.FromResult<IReadOnlyDictionary<int, RenewalAttempt>>(null!))
            .Invoking(s => s.ReadAsync(Guid.NewGuid(), "slot", CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
    }
}
