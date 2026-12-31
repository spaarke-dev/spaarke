using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The section <c>environment.role</c>: the planned world passes, and each departure from it is one gap or one open question.</summary>
public sealed class RoleCheckTests
{
    private readonly RoleWorld _world = new();

    private async Task<(string State, List<string> Gaps, List<string> Unread, bool Blocks)> CheckAsync()
    {
        var check = new RoleCheck(_world.Dataverse, new SdkColumnReadPermissionSource(_world.Dataverse));
        check.SectionName.Should().Be(RequiredChecks.EnvironmentRole);
        var result = await check.CheckAsync(null!, _ => throw new InvalidOperationException("The check judges no row."), CancellationToken.None);
        result.Content["rulesHash"]!.GetValue<string>().Should().Be(MigrationRolePlan.Embedded().Hash);
        result.Content.ToJsonString().Should().NotContain(RoleWorld.User.ToString(), "the section names no user");
        _world.Dataverse.Writes.Should().BeEmpty();
        return (result.Content["state"]!.GetValue<string>(), Lines("gaps"), Lines("unread"), result.Blocks);

        List<string> Lines(string list) => [.. result.Content[list]!["entries"]!.AsArray().Select(entry => string.Join(' ', entry!.AsObject().Select(member => member.Value!.GetValue<string>())))];
    }

    /// <summary>The section of a world with an unplanned role, another team and a question without an answer; the same at every call.</summary>
    internal static async Task<JsonObject> SectionWithFindingsAsync()
    {
        var world = new RoleWorld();
        var copy = new Guid("00000000-0000-0000-0000-0000000000c9");
        world.Roles.Add((copy, new Guid("00000000-0000-0000-0000-0000000000c8"), "Sample unplanned role"));
        world.Holds[copy] = [];
        world.OwnRoles.Add(copy);
        world.Teams.Add(new Guid("00000000-0000-0000-0000-0000000000d9"));
        world.Fails.Add("contact");
        var check = new RoleCheck(world.Dataverse, new SdkColumnReadPermissionSource(world.Dataverse));
        return (await check.CheckAsync(null!, _ => throw new InvalidOperationException("The check judges no row."), CancellationToken.None)).Content;
    }

    private async Task GapsAsync(params string[] gaps)
    {
        var (state, found, unread, blocks) = await CheckAsync();
        unread.Should().BeEmpty();
        found.Should().BeEquivalentTo(gaps);
        state.Should().Be("gaps");
        blocks.Should().BeTrue();
    }

    private async Task NotCheckedAsync(params string[] questions)
    {
        var (state, _, unread, blocks) = await CheckAsync();
        unread.Should().BeEquivalentTo(questions);
        state.Should().Be("could not be checked", "a question without an answer is never read as nothing found");
        blocks.Should().BeTrue();
    }

    [Fact]
    public async Task ThePlannedWorldPasses()
    {
        var (state, gaps, unread, blocks) = await CheckAsync();

        (state, blocks).Should().Be(("passed", false));
        gaps.Should().BeEmpty();
        unread.Should().BeEmpty();
    }

    [Fact]
    public Task AnotherTeamIsAGapByItself()
    {
        _world.Teams.Add(new Guid("00000000-0000-0000-0000-0000000000d9"));
        return GapsAsync("other_team 00000000-0000-0000-0000-0000000000d9");
    }

    [Theory]
    [InlineData(true, "direct")]
    [InlineData(false, "default team")]
    public Task ARoleThatIsNotPlannedIsAGap_AlsoUnderAPlannedName(bool isDirect, string route)
    {
        var (copy, root) = (Guid.NewGuid(), Guid.NewGuid());
        _world.Roles.Add((copy, root, "Spaarke Basic User"));
        _world.Holds[copy] = [];
        (isDirect ? _world.OwnRoles : _world.TeamRoles).Add(copy);
        return GapsAsync($"unplanned_role Spaarke Basic User {root} {route}");
    }

    [Fact]
    public Task APlannedRoleByAnotherRouteIsAGap()
    {
        _world.OwnRoles.Add(RoleWorld.BasicCopy);
        return GapsAsync($"other_route Spaarke Basic User {RoleWorld.BasicRoot} direct");
    }

    [Fact]
    public Task ACopyOfAPlannedRoleFromAnotherUnit_IsAGap()
    {
        var (copy, unit) = (Guid.NewGuid(), new Guid("00000000-0000-0000-0000-0000000000b2"));
        _world.Roles.Add((copy, RoleWorld.MigrationRoot, "Spaarke Onboarding Migration"));
        _world.Holds[copy] = _world.Holds[RoleWorld.MigrationCopy];
        _world.Units[copy] = unit;
        _world.OwnRoles.Add(copy);
        return GapsAsync($"other_unit Spaarke Onboarding Migration {RoleWorld.MigrationRoot} direct {unit}", $"other_unit {unit}");
    }

    [Fact]
    public Task ARightThatCountsFromAnotherUnit_IsAGap_WhateverTheRoleSays()
    {
        _world.Anchors[RoleWorld.BasicCopy] = new Guid("00000000-0000-0000-0000-0000000000b2");
        return GapsAsync("other_unit 00000000-0000-0000-0000-0000000000b2");
    }

    [Fact]
    public Task ARightWithoutAUnit_IsNotChecked()
    {
        _world.Anchors[RoleWorld.BasicCopy] = Guid.Empty;
        return NotCheckedAsync("what the identity can do InvalidDataException");
    }

    [Fact]
    public Task ARoleWithoutAUnit_IsNotChecked()
    {
        (_world.Units[RoleWorld.BasicCopy], _world.Anchors[RoleWorld.BasicCopy]) = (Guid.Empty, RoleWorld.Unit);
        return NotCheckedAsync("the roles of the default team InvalidDataException");
    }

    [Fact]
    public Task ABypassPrivilegeThatTheEffectiveAnswerLeavesOut_IsFoundInTheRole()
    {
        _world.Holds[RoleWorld.BasicCopy].Add(_world.Held("prvBypassCustomPlugins"));
        _world.LeftOut.Add("prvBypassCustomPlugins");
        return GapsAsync("bypass prvBypassCustomPlugins");
    }

    [Fact]
    public async Task TheOrderOfDataversesAnswers_DoesNotChangeTheSection()
    {
        _world.Teams.AddRange([Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()]);
        var (_, first, _, _) = await CheckAsync();
        _world.Teams.Reverse();

        (await CheckAsync()).Gaps.Should().HaveCount(3).And.Equal(first);
    }

    [Fact]
    public Task APlannedRoleThatIsNotThereIsAGap()
    {
        _world.TeamRoles.Clear();
        return GapsAsync($"planned_role_missing Spaarke Basic User {RoleWorld.BasicRoot} default team");
    }

    [Fact]
    public Task TheMigrationRole_LessThanPlanned_IsAGap()
    {
        Replace(RoleWorld.MigrationCopy, _world.Held("sprk_mattertype_ref", "Read", PrivilegeDepth.Global), _world.Held("sprk_mattertype_ref", "Read", PrivilegeDepth.Deep));
        return GapsAsync("privilege_missing sprk_mattertype_ref Read Deep");
    }

    [Fact]
    public Task TheMigrationRole_DeeperThanPlanned_IsAGap_AlsoInWhatTheIdentityCanDo()
    {
        Replace(RoleWorld.MigrationCopy, _world.Held("sprk_matter", "Write", PrivilegeDepth.Deep), _world.Held("sprk_matter", "Write", PrivilegeDepth.Global));
        return GapsAsync("privilege_not_planned sprk_matter Write Global", "effective_right sprk_matter Write Global");
    }

    [Fact]
    public Task TheMigrationRole_WithMoreThanPlanned_IsAGap()
    {
        var account = _world.Held("account", "Read", PrivilegeDepth.Basic);
        _world.Holds[RoleWorld.MigrationCopy].AddRange([_world.Held("sprk_matter", "Delete", PrivilegeDepth.Basic), account]);
        return GapsAsync(
            $"privilege_not_planned sprk_matter Delete {_world.Held("sprk_matter", "Delete", PrivilegeDepth.Basic).Id} Basic",
            $"privilege_not_planned {account.Id} Basic",
            "effective_right sprk_matter Delete Basic");
    }

    [Fact]
    public Task ABypassPrivilegeIsAGap_WhateverRoleGivesIt()
    {
        _world.Holds[RoleWorld.BasicCopy].Add(_world.Held("prvBypassCustomPlugins"));
        return GapsAsync("bypass prvBypassCustomPlugins");
    }

    [Theory]
    [InlineData("contact", "Delete", PrivilegeDepth.Local)]
    [InlineData("sprk_matter", "Share", PrivilegeDepth.Basic)]
    [InlineData("sprk_importbatch", "Assign", PrivilegeDepth.Basic)]
    public Task ATeamRoleThatAddsMoreThanTheClosedListIsAGap(string table, string right, PrivilegeDepth depth)
    {
        _world.Holds[RoleWorld.BasicCopy].Add(_world.Held(table, right, depth));
        return GapsAsync($"team_right Spaarke Basic User {table} {right} {depth}", $"effective_right {table} {right} {depth}");
    }

    [Fact]
    public Task ATeamRoleRight_LessDeepThanTheMigrationRoles_IsStillAGap()
    {
        _world.Holds[RoleWorld.BasicCopy].Add(_world.Held("sprk_matter", "Write", PrivilegeDepth.Basic));
        return GapsAsync("team_right Spaarke Basic User sprk_matter Write Basic");
    }

    [Theory]
    [InlineData("workflow")]
    [InlineData("sprk_fieldmappingrule")]
    public Task AFilteredReadIsNotTheWholeTable(string table)
    {
        Replace(RoleWorld.MigrationCopy, _world.Held(table, "Read", PrivilegeDepth.Global), _world.Held(table, "Read", PrivilegeDepth.Global, isFiltered: true));
        return GapsAsync($"privilege_missing {table} Read filtered", $"read_depth {table} Read filtered");
    }

    [Theory]
    [InlineData("systemuser", "the job's own user TimeoutException")]
    [InlineData("teammembership", "the teams the identity is in TimeoutException")]
    [InlineData("systemuserroles", "the roles of the identity TimeoutException")]
    [InlineData("teamroles", "the roles of the default team TimeoutException")]
    [InlineData("privilege", "the privileges by name TimeoutException")]
    [InlineData("sprk_matter", "the privileges of sprk_matter TimeoutException")]
    [InlineData("effective", "what the identity can do InvalidOperationException")]
    public Task AQuestionThatFailsIsNotChecked(string question, string line)
    {
        _world.Fails.Add(question);
        return NotCheckedAsync(line);
    }

    [Fact]
    public Task TheRolesNotReadAtAll_AreTwoOpenQuestions()
    {
        _world.Fails.Add("role");
        return NotCheckedAsync("the roles of the identity TimeoutException", "the roles of the default team TimeoutException");
    }

    [Fact]
    public Task ARoleThatIsNotShown_MakesTheAnswerIncomplete()
    {
        _world.OwnRoles.Add(Guid.NewGuid());
        _world.Holds[_world.OwnRoles[^1]] = [];
        return NotCheckedAsync("the roles of the identity InvalidDataException");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public Task NotOneDefaultTeam_IsNotChecked(int teams)
    {
        _world.DefaultTeams.Clear();
        _world.DefaultTeams.AddRange(Enumerable.Range(0, teams).Select(_ => Guid.NewGuid()));
        return NotCheckedAsync("the default team of the identity's unit InvalidDataException");
    }

    [Fact]
    public Task AMembershipWithoutTheDefaultTeam_IsNotChecked()
    {
        _world.Teams.Clear();
        return NotCheckedAsync("the teams the identity is in InvalidDataException");
    }

    [Fact]
    public Task AnAnswerThatLeavesOutAPlannedRight_ProvesNothing()
    {
        _world.LeftOut.Add("prvWritesprk_matter");
        return NotCheckedAsync("what the identity can do InvalidDataException");
    }

    [Fact]
    public Task NoBypassPrivilegeNamed_IsNotChecked()
    {
        _world.Named.RemoveAll(name => name.Contains("Bypass"));
        return NotCheckedAsync("the privileges by name InvalidDataException");
    }

    [Fact]
    public Task APlannedRightTheTableDoesNotHave_IsNotChecked()
    {
        _world.LackingRights.Add(("sprk_event", "Assign"));
        return NotCheckedAsync("the privileges of sprk_event InvalidDataException");
    }

    [Fact]
    public async Task AGapBesideAnOpenQuestion_IsStillListed()
    {
        _world.Teams.Add(Guid.NewGuid());
        _world.Fails.Add("effective");

        var (state, gaps, _, _) = await CheckAsync();

        state.Should().Be("could not be checked");
        gaps.Should().ContainSingle().Which.Should().StartWith("other_team ");
    }

    [Fact]
    public async Task ACancelledRunEnds()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _world.Dataverse.Reads = _ => throw new OperationCanceledException(cancelled.Token);
        var check = new RoleCheck(_world.Dataverse, new SdkColumnReadPermissionSource(_world.Dataverse));

        await check.Invoking(it => it.CheckAsync(null!, _ => ValueTask.CompletedTask, cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    private void Replace(Guid role, HeldPrivilege from, HeldPrivilege to)
    {
        _world.Holds[role].Remove(from).Should().BeTrue();
        _world.Holds[role].Add(to);
    }
}

/// <summary>The plan of the migration role as the job reads it. The values are pinned here a second time: a change of the file is uac-r2's
/// decision, and must be made in the Pester test of the scripts too.</summary>
public sealed class MigrationRolePlanTests
{
    private static readonly string Text = ReadEmbedded();

    private static string ReadEmbedded()
    {
        using var reader = new StreamReader(typeof(MigrationRolePlan).Assembly.GetManifestResourceStream(MigrationRolePlan.ResourceName)!);
        return reader.ReadToEnd();
    }

    [Fact]
    public void TheEmbeddedPlan_IsTheRuledOne()
    {
        var plan = MigrationRolePlan.Embedded();
        string[] loaded = ["sprk_organization", "contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document"];
        const string All = "Create Deep, Read Deep, Write Deep, Append Deep, AppendTo Deep, Assign Deep";
        var expected = loaded.ToDictionary(table => table, _ => All);
        expected["sprk_importbatch"] = "Create Deep, Read Deep, Write Deep, Append Deep, AppendTo Deep";
        expected["sprk_processingjob"] = All;
        foreach (var table in new[] { "sprk_mattertype_ref", "sprk_practicearea_ref", "sprk_eventtype_ref", "sprk_organizationtype_ref", "sprk_contacttype_ref", "sprk_projecttype_ref" })
        {
            expected[table] = "Read Global, AppendTo Global";
        }

        foreach (var table in new[] { "sprk_recordtype_ref", "sprk_fieldmappingprofile", "sprk_fieldmappingrule", "workflow", "team", "businessunit" })
        {
            expected[table] = "Read Global";
        }

        plan.Rights.ToDictionary(table => table.Key, table => string.Join(", ", table.Value.Select(right => $"{right.Key} {right.Value}"))).Should().Equal(expected);
        plan.Rights.Values.Sum(rights => rights.Count).Should().Be(71);
        plan.Role.Should().Be("743346f6-f4ef-4fcc-b6b0-b7185a301e82");
        plan.Written.Should().Equal([.. loaded, "sprk_importbatch", "sprk_processingjob"]);
        plan.ReadWhole.Should().Equal("sprk_recordtype_ref", "sprk_fieldmappingprofile", "sprk_fieldmappingrule", "workflow");
        plan.PlatformDefaults.Should().Equal(
            "prvReadPluginAssembly", "prvReadPluginType", "prvReadSdkMessage", "prvReadSdkMessageProcessingStep", "prvReadSdkMessageProcessingStepImage",
            "prvCreateSharePointData", "prvReadSharePointData", "prvWriteSharePointData", "prvReadSharePointDocument");
        plan.PlannedRoles.Should().Equal(
            new PlannedRole(RoleWorld.MigrationRoot, "Spaarke Onboarding Migration", true), new PlannedRole(RoleWorld.BasicRoot, "Spaarke Basic User", false));
        plan.TeamRefusedRights.Should().Equal("Create", "Write", "Delete", "Share", "Assign");
        plan.TeamRightExceptions.Should().Equal(new[] { "Create", "Write", "Assign", "Delete", "Share" }
            .Select(right => new TeamRightException(RoleWorld.BasicRoot, "contact", right, false, PrivilegeDepth.Basic)));
    }

    [Fact]
    public void TheHashDoesNotDependOnTheLineEnds()
    {
        var text = Text.Replace("\r\n", "\n");

        MigrationRolePlan.Parse(text.Replace("\n", "\r\n")).Hash.Should().Be(MigrationRolePlan.Parse(text).Hash).And.Be(MigrationRolePlan.Embedded().Hash);
        MigrationRolePlan.Parse(text + "\n").Hash.Should().NotBe(MigrationRolePlan.Embedded().Hash);
    }

    public static TheoryData<string, Action<JsonObject>> Broken => new()
    {
        { "a missing field", file => file.Remove("platformDefaults") },
        { "an unknown field", file => file["extra"] = 1 },
        { "a missing field of an exception", file => First(file, "teamRightExceptions").Remove("reason") },
        { "an unknown field of a planned role", file => First(file, "plannedRoles")["extra"] = 1 },
        { "an unknown depth", file => First(file, "tables")["rights"]!["Read"] = "All" },
        { "a depth as a number", file => First(file, "teamRightExceptions")["maxDepth"] = "3" },
        { "an unknown route", file => First(file, "plannedRoles")["route"] = "other team" },
        { "an unknown group", file => First(file, "tables")["group"] = "more" },
        { "a missing group", file => file["tables"]!.AsArray().RemoveAt(0) },
        { "a table in two places", file => file["tables"]![1]!["names"] = new JsonArray("contact") },
        { "a blank reason", file => First(file, "teamRightExceptions")["reason"] = " " },
        { "an empty list", file => file["platformDefaults"] = new JsonArray() },
        { "a plan without the role itself", file => file["plannedRoles"]!.AsArray().RemoveAt(0) },
        { "a null", file => file["role"]!["name"] = null },
        { "another first field", file => { var first = file["changesAreDecidedBy"]!.DeepClone(); file.Remove("changesAreDecidedBy"); file["changesAreDecidedBy"] = first; } },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void ABrokenPlanIsRefused(string what, Action<JsonObject> change)
    {
        var file = JsonNode.Parse(Text)!.AsObject();
        change(file);

        FluentActions.Invoking(() => MigrationRolePlan.Parse(file.ToJsonString())).Should().Throw<InvalidDataException>(what);
    }

    private static JsonObject First(JsonObject file, string list) => file[list]![0]!.AsObject();
}
