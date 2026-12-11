using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 409a: the production view of the applied release (<see cref="ClosureRelease.From"/>) over the committed release
/// (content/docketing/releases/2027.Q1-draft): every rule member resolves to its own close mode, class and its group's policy and gate.
/// </summary>
public sealed class ClosureReleaseTests
{
    [Fact(DisplayName = "409a: the committed release's members resolve with their close mode, class, group policy and close gate; anything else is null")]
    public async Task CommittedRelease_ResolvesEveryMember()
    {
        var rig = new RulesStoreRig();
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var load = await rig.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        var content = load.Index!.Content;

        var release = ClosureRelease.From(content);

        release.Catalog.Should().BeSameAs(content.Catalog);
        var withMembers = content.Rules.Select(r => r.Document).Where(d => d.Members is { Count: > 0 }).ToList();
        withMembers.Should().NotBeEmpty("the committed release has block rules");
        foreach (var rule in withMembers)
        {
            foreach (var member in rule.Members!)
            {
                var group = rule.ClosureGroups!.Single(g => g.Code == member.ClosureGroup);
                release.FindMember(rule.RuleKey, rule.Version, member.Key)
                    .Should().Be(new ClosureMemberRule(member.CloseMode, member.Class, group.Policy, group.CloseGate));
            }
        }

        var any = withMembers[0];
        release.FindMember(any.RuleKey, any.Version + 1000, any.Members![0].Key).Should().BeNull("another version is another rule");
        release.FindMember(any.RuleKey, any.Version, "no-such-member").Should().BeNull();
    }
}
