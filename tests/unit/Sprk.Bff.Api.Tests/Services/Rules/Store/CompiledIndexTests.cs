using FluentAssertions;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Store;

/// <summary>spaarke-rules-engine-r1 task 210: the compiled index of the committed release and the in-memory cache that holds it.</summary>
public sealed class CompiledIndexTests
{
    private static readonly ReleaseBundleContent Content = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!;
    private static readonly CompiledIndexKey Key = new("t", RulesReleaseFiles.ReleaseId, RulesReleaseFiles.ManifestHash, "s1");

    [Fact(DisplayName = "Index: for every Action type of the committed release, RulesForAction returns every version of each rule key the type can trigger, and nothing else")]
    public void RulesForAction_MatchesABruteForceScan()
    {
        var index = CompiledRuleIndex.Build(Key, Content);
        var triggers = Content.Rules.Select(r => r.Document.Match.Trigger).OfType<ActionTypeTrigger>().SelectMany(t => t.Codes).Distinct().ToList();
        triggers.Should().NotBeEmpty();

        foreach (var trigger in triggers)
        {
            var keys = Content.Rules.Where(r => r.Document.Match.Trigger is ActionTypeTrigger t && t.Answers(trigger)).Select(r => r.Document.RuleKey).ToHashSet();
            var expected = Content.Rules.Where(r => keys.Contains(r.Document.RuleKey)).ToList();

            index.RulesForAction(trigger, [], []).SequenceEqual(expected).Should().BeTrue("the rules of " + trigger + " are the scan's, in bundle order");
            expected.Count.Should().BeLessThan(Content.Rules.Count, "the control: the index narrows the release");
        }

        index.Key.Should().Be(Key);
    }

    [Fact(DisplayName = "Cache: a build that fails is not kept; the next request builds again")]
    public async Task FailedBuild_IsNotKept()
    {
        var cache = new CompiledIndexCache();
        var calls = 0;

        var first = () => cache.GetOrBuildAsync(Key, _ => ++calls == 1 ? throw new InvalidOperationException("boom") : Task.FromResult(CompiledRuleIndex.Build(Key, Content)), CancellationToken.None);
        await first.Should().ThrowAsync<InvalidOperationException>();
        var second = await cache.GetOrBuildAsync(Key, _ => Task.FromResult(CompiledRuleIndex.Build(Key, Content)), CancellationToken.None);

        second.Should().NotBeNull();
        cache.Builds.Should().Be(2);
    }

    [Fact(DisplayName = "Cache: a build that fails with a cancellation of its own (a timeout's TaskCanceledException, the caller's token NOT cancelled) is not kept either")]
    public async Task BuildCancelledByItsOwnTimeout_IsNotKept()
    {
        var cache = new CompiledIndexCache();
        var calls = 0;

        var first = () => cache.GetOrBuildAsync(Key, _ => ++calls == 1 ? throw new TaskCanceledException("the blob read timed out") : Task.FromResult(CompiledRuleIndex.Build(Key, Content)), CancellationToken.None);
        await first.Should().ThrowAsync<TaskCanceledException>();
        var second = await cache.GetOrBuildAsync(Key, _ => Task.FromResult(CompiledRuleIndex.Build(Key, Content)), CancellationToken.None);

        second.Should().NotBeNull();
        cache.Builds.Should().Be(2, "a faulted shared build must not be served to every later request until the process restarts");
    }

    [Fact(DisplayName = "Cache: a request whose caller cancels does not cancel the shared build another caller is waiting for")]
    public async Task CancelledFirstCaller_DoesNotCancelTheSharedBuild()
    {
        var cache = new CompiledIndexCache();
        var release = new TaskCompletionSource();
        using var cts = new CancellationTokenSource();

        var first = cache.GetOrBuildAsync(Key, async _ =>
        {
            await release.Task;
            return CompiledRuleIndex.Build(Key, Content);
        }, cts.Token);
        var second = cache.GetOrBuildAsync(Key, _ => throw new InvalidOperationException("a second build must not start"), CancellationToken.None);
        cts.Cancel();
        await first.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
        release.SetResult();

        (await second).Key.Should().Be(Key);
        cache.Builds.Should().Be(1);
    }

    [Fact(DisplayName = "Cache: Invalidate drops the tenant's index only")]
    public async Task Invalidate_DropsTheTenantOnly()
    {
        var cache = new CompiledIndexCache();
        var other = Key with { Tenant = "other" };
        await cache.GetOrBuildAsync(Key, _ => Task.FromResult(CompiledRuleIndex.Build(Key, Content)), CancellationToken.None);
        await cache.GetOrBuildAsync(other, _ => Task.FromResult(CompiledRuleIndex.Build(other, Content)), CancellationToken.None);

        cache.Invalidate("t");
        await cache.GetOrBuildAsync(Key, _ => Task.FromResult(CompiledRuleIndex.Build(Key, Content)), CancellationToken.None);
        await cache.GetOrBuildAsync(other, _ => throw new InvalidOperationException("the other tenant's index was kept"), CancellationToken.None);

        cache.Builds.Should().Be(3);
    }

    [Fact(DisplayName = "Cache (negative): an empty tenant is refused")]
    public async Task EmptyTenant_Refused()
    {
        var cache = new CompiledIndexCache();

        await FluentActions.Awaiting(() => cache.GetOrBuildAsync(Key with { Tenant = "" }, _ => Task.FromResult(CompiledRuleIndex.Build(Key, Content)), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
    }
}
