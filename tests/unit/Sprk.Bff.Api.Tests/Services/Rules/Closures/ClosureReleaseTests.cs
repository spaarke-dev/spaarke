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

        // uac-r2 ruling on lone members: the release's own definition of a block member, never a row's block column.
        foreach (var rule in withMembers)
        {
            foreach (var member in rule.Members!)
                release.BlockMembership(rule.RuleKey, rule.Version, member.Key).Should().Be(ReleaseMembership.BlockMember);
        }

        release.BlockMembership(any.RuleKey, any.Version, "period:1/due").Should().Be(ReleaseMembership.NotBlockMember, "the rule is held and lists no such member");
        release.BlockMembership(any.RuleKey, any.Version + 1000, "period:1/due").Should().Be(ReleaseMembership.RuleUnknown, "the release does not hold that version");
        release.BlockMembership(any.RuleKey, any.Version + 1000, any.Members![0].Key)
            .Should().Be(ReleaseMembership.BlockMember, "a member of any held version of the rule stays a block member");
        release.BlockMembership("no-such-rule", 1, "period:1/due").Should().Be(ReleaseMembership.RuleUnknown);

        var withoutMembers = content.Rules.Select(r => r.Document).FirstOrDefault(d => d.Members is not { Count: > 0 });
        if (withoutMembers is not null)
        {
            release.BlockMembership(withoutMembers.RuleKey, withoutMembers.Version, "period:1/due")
                .Should().Be(ReleaseMembership.NotBlockMember, "a rule with no block members (a CycleSchedule rule) makes no key a block member");
        }
    }

    [Fact(DisplayName = "409a lone member: the committed release's CycleSchedule Tasks resolve to the rule's close mode and class at that exact version; anything else is null")]
    public async Task CommittedRelease_ResolvesCycleScheduleTasks()
    {
        var rig = new RulesStoreRig();
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var load = await rig.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        var content = load.Index!.Content;
        var release = ClosureRelease.From(content);

        var cycles = content.Rules.Select(r => r.Document).Where(d => d.Cycle is not null).ToList();
        cycles.Should().NotBeEmpty("the committed release has CycleSchedule rules");
        foreach (var rule in cycles)
        {
            var cycle = rule.Cycle!;
            release.FindLoneMember(rule.RuleKey, rule.Version, "period:3/due").Should().Be(new ClosureLoneRule(cycle.CloseMode, cycle.Class));
            release.FindLoneMember(rule.RuleKey, rule.Version, "period:3/grace")
                .Should().Be(cycle.Grace is { AsTier: true } ? new ClosureLoneRule(cycle.CloseMode, cycle.Class) : null);
            release.FindLoneMember(rule.RuleKey, rule.Version, "period:3/instruction")
                .Should().Be(cycle.InstructionTaskType is not null ? new ClosureLoneRule(cycle.InstructionCloseMode!.Value, cycle.Class) : null);
            release.FindLoneMember(rule.RuleKey, rule.Version + 1000, "period:3/due").Should().BeNull("only the Task's own version answers");
            foreach (var part in new[] { "/due", "/grace", "/instruction" }) // task 405ah: a period with a mark takes the same
            {
                release.FindLoneMember(rule.RuleKey, rule.Version, "period:3~4051ee00aaaa4000800000000000c105" + part)
                    .Should().Be(release.FindLoneMember(rule.RuleKey, rule.Version, "period:3" + part));
            }

            release.FindLoneMember(rule.RuleKey, rule.Version, "period:3~4051EE00AAAA4000800000000000C105/due").Should().BeNull("its mark is not one");
            release.FindLoneMember(rule.RuleKey, rule.Version, "period:x/due").Should().BeNull();
            release.FindLoneMember(rule.RuleKey, rule.Version, "period:3/other").Should().BeNull();
            release.FindLoneMember(rule.RuleKey, rule.Version, "due").Should().BeNull();
        }

        var block = content.Rules.Select(r => r.Document).First(d => d.Members is { Count: > 0 } && d.Cycle is null);
        release.FindLoneMember(block.RuleKey, block.Version, "period:3/due").Should().BeNull("a rule that is not a CycleSchedule has no lone Tasks");
    }

    [Fact(DisplayName = "409a lone member: a release built without a membership answer never says 'not a block member' (fail closed)")]
    public void ReleaseWithoutMembership_NeverSaysNotABlockMember()
    {
        var rule = new ClosureMemberRule(Spaarke.Rules.Model.ContentCloseMode.Quick, Spaarke.Rules.Model.ContentTaskClass.Recommended,
            Spaarke.Rules.Model.RuleClosurePolicy.FirstCompletes, Spaarke.Rules.Model.ContentGate.Auto);
        var release = new ClosureRelease(Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.EventOutcomeTestData.Catalog(),
            (_, _, member) => member == "known" ? rule : null);

        release.BlockMembership("r", 1, "known").Should().Be(ReleaseMembership.BlockMember);
        release.BlockMembership("r", 1, "period:1/due").Should().Be(ReleaseMembership.RuleUnknown);
        release.FindLoneMember("r", 1, "period:1/due").Should().BeNull("no lone-member answer means none (fail closed)");
    }
}
