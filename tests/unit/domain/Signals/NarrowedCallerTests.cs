using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// #4478: the one answer to "is this caller narrowed", which the worklist, the decision plan and the commit share: not asked until needed,
/// asked once, a failed lookup is narrowed, the caller's own cancellation is not an answer. And the privilege sources that use it.
/// </summary>
public sealed class NarrowedCallerTests
{
    private static NarrowedCaller Caller(CallerDouble who, CancellationToken ct = default) =>
        new(who.Resolver, who.SystemUsers, DecisionCapabilityFixtures.SignedIn().User, NullLogger.Instance, ct);

    [Theory]
    [InlineData("internal", false)]
    [InlineData("external", true)]
    [InlineData("unresolved", true)]
    [InlineData("resolver-throws", true)]
    [InlineData("flag-read-throws", true)]
    [InlineData("lookup-failed", true)]
    public async Task Narrowed_IsEveryCallerButAResolvedInternalOne_AskedLazily_AndOnce(string caller, bool narrowed)
    {
        var who = new CallerDouble(caller);
        var reader = Caller(who);
        who.Lookups.Should().Be(0, "nothing is looked up until it is asked");

        (await reader.Narrowed.Value).Should().Be(narrowed);
        (await reader.Narrowed.Value).Should().Be(narrowed);

        who.Lookups.Should().Be(1);
    }

    [Theory]
    [InlineData("resolver-throws")]
    [InlineData("flag-read-throws")]
    [InlineData("lookup-failed")]
    public async Task ExternalOrUnknown_ThrowsAFailedLookup_AndSharesTheOneLookup(string caller)
    {
        var who = new CallerDouble(caller);
        var reader = Caller(who);

        await reader.Invoking(r => r.ExternalOrUnknown.Value).Should().ThrowAsync<Exception>();
        (await reader.Narrowed.Value).Should().BeTrue();

        who.Lookups.Should().Be(1);
    }

    [Fact]
    public async Task TheCallersOwnCancellation_PassesThrough_AndIsNotAnAnswer()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Caller(new CallerDouble(), cts.Token).Invoking(r => r.Narrowed.Value).Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SourcesForCaller_AreUndetermined_OnlyForANarrowedCallerAndAnItemAboutACommunication(bool narrowed)
    {
        var mail = Guid.NewGuid();
        var asked = 0;
        var answer = new Lazy<Task<bool>>(() =>
        {
            asked++;
            return Task.FromResult(narrowed);
        });

        (await WorkItemPrivilege.SourcesForCallerAsync("sprk_matter", Guid.NewGuid(), null, answer)).Should().Be(WorkItemPrivilegeSources.None);
        (await WorkItemPrivilege.SourcesForCallerAsync("sprk_matter", Guid.NewGuid(), "{}", answer)).Should().Be(WorkItemPrivilegeSources.Unknown);
        asked.Should().Be(0, "an item that names no communication asks nothing about the caller");

        var sources = await WorkItemPrivilege.SourcesForCallerAsync("sprk_communication", mail, null, answer);

        sources.Should().BeEquivalentTo(narrowed ? WorkItemPrivilegeSources.Unknown : new WorkItemPrivilegeSources([mail], false));
        asked.Should().Be(1);
    }
}
