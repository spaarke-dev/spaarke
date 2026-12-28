// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156 review item B6 (part 1) — the floor of the re-file completion step's inherited
//     Access Permission refresh. A To Do re-filed through the child-records core (ChildRecordEndpoints.UpdateAsync) is not a stamped
//     child (no core-ancestor re-stamp rewrites its value) and no mirror runs for it, so RefileCompletionStep.AfterWriteAsync's refresh
//     is the ONLY refresh: a Standard -> Restricted move ends Restricted, an inherited Restricted -> Standard move ends Standard.
//     Removing the refresh from the step fails both (seed-checked). (A communication cannot show this: its re-stamp, and for an email
//     its mirror, refresh the value too; see CommunicationRefileAccessFloorTests.) Owner decision #4311: a communication narrowed by
//     hand keeps its level on a re-file; nothing here asserts otherwise.
//
// The REAL core, resolver and restamper run over EmailFilingMirrorWorld (Dataverse and the caller's rights are the only doubles,
// ADR-038 §4).

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class ChildRecordRefileInheritedAccessFloorTests
{
    private static readonly Guid Todo = Guid.Parse("15600000-0000-4000-8000-0000000000b6");

    private readonly EmailFilingMirrorWorld _world = new();

    /// <summary>A To Do filed to <see cref="OldMatter"/> (level <paramref name="oldLevel"/>), with <see cref="NewMatter"/> at
    /// <paramref name="newLevel"/>, the To Do's stored Access Permission <paramref name="todoLevel"/>.</summary>
    private void ToDo(int oldLevel, int newLevel, int todoLevel)
    {
        _world.Directory.WithRecord("sprk_todo", Todo, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam,
            extra: new Dictionary<string, object> { ["sprk_regardingmatter"] = MatterRef(OldMatter) });
        _world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(oldLevel)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(newLevel)))
            .Add("sprk_todo", Todo, ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_accesspermission", new OptionSetValue(todoLevel)));
        _world.Shares.Add("sprk_todo", Todo, ("sprk_regardingmatter", MatterRef(OldMatter)));
    }

    private async Task<IResult> RefileToNewMatterAsync()
    {
        var user = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId)
        {
            // The PATCH lands on the row; the stamp and share worlds read the row as it is filed now (as the world's RefileAsync does).
            OnPatch = (path, body) =>
            {
                _world.Directory.ApplyPatch(path, body);
                var held = MatterRef(NewMatter);
                _world.Stamps.Set("sprk_todo", Todo, "sprk_regardingmatter", held);
                _world.Shares.Set("sprk_todo", Todo, "sprk_regardingmatter", held);
            },
        };
        return await ChildRecordEndpoints.UpdateAsync(
            "sprk_todo", Todo,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({NewMatter:D})" }),
            user, _world.Resolver, _world.Restamper, _world.Children, new DefaultHttpContext(), NullLogger<Program>.Instance,
            CancellationToken.None);
    }

    [Fact]
    public async Task ReFilingAToDo_FromAStandardToARestrictedParent_EndsRestricted()
    {
        ToDo(oldLevel: Standard, newLevel: Restricted, todoLevel: Standard);

        var result = await RefileToNewMatterAsync();

        ((IStatusCodeHttpResult)result).StatusCode.Should().BeInRange(200, 299);
        Held(_world.Directory.Row("sprk_todo", Todo), "sprk_regardingmatter").Should().Be(NewMatter);
        _world.StampedAccess("sprk_todo", Todo).Should().Be(Restricted, "the completion step refreshes the inherited value from the new parent");
    }

    [Fact]
    public async Task ReFilingAToDo_FromARestrictedToAStandardParent_InheritedRestrictedEndsStandard()
    {
        // Restricted only because its matter is (inherited, no own narrowing): it follows the new parent.
        ToDo(oldLevel: Restricted, newLevel: Standard, todoLevel: Restricted);

        var result = await RefileToNewMatterAsync();

        ((IStatusCodeHttpResult)result).StatusCode.Should().BeInRange(200, 299);
        Held(_world.Directory.Row("sprk_todo", Todo), "sprk_regardingmatter").Should().Be(NewMatter);
        _world.StampedAccess("sprk_todo", Todo).Should().Be(Standard, "an inherited value follows the new parent");
    }
}
