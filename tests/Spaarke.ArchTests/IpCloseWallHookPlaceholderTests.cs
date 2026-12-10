using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4 (uac-r2 review item 8, K3): the non-routine close runs as the writer identity, which holds a Global
/// grant on <c>sprk_ipright</c>, so an ethical wall around the right must be checked by the close itself, at
/// <c>IpStageChange.NonRoutineCloseWallHook</c> (after the caller's access, before the transaction). Walls on IP families arrive with task 031;
/// until then the hook is empty. This PLACEHOLDER fails as soon as task 031's wall rules exist in <c>Sprk.Bff.Api</c> while the hook is still
/// empty, so 031 cannot land without filling it. It passes today (no IP wall rule yet, hook empty).
/// Enforced by: this guard (<c>Spaarke.ArchTests</c>, Stop hook and CI).
/// </summary>
/// <remarks>
/// <para><b>"Wall rules exist" means</b> any of: an IP table name (<c>sprk_ip*</c>, as a string literal or a <c>const</c>) in the ethical-wall
/// enforcement types (<c>NoAccess*</c>, <c>AccessibleRecordSetService</c>: task 031 adds <c>sprk_ipfamily</c> to the wall roots there), or a
/// type whose name contains <c>EthicalWall</c> or <c>IpWall</c>. <b>"The hook is empty" means</b> its IL is only <c>nop</c> and <c>ret</c>.</para>
/// <para><b>Maintenance.</b> Task 031 fills the hook, then REPLACES this test with real must-fire wall tests (a walled caller's non-routine close
/// is refused before the writer's transaction, and nothing is written). Do not widen the detector to make it pass; fill the hook.</para>
/// </remarks>
public sealed class IpCloseWallHookPlaceholderTests
{
    private const string StageChange = "Sprk.Bff.Api.Services.Ip.IpStageChange";
    private const string Hook = "NonRoutineCloseWallHook";

    [Fact(DisplayName = "IP close walls placeholder: once task 031's wall rules exist, NonRoutineCloseWallHook must not be empty")]
    public void WallRulesExistOnlyWithAFilledHook()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);
        var hook = module.GetType(StageChange)?.Methods.SingleOrDefault(m => m.Name == Hook);
        Assert.True(hook is not null, $"{StageChange}::{Hook} not found: if 031 moved the wall check, move this placeholder with it.");

        var wallRules = WallRules(module);
        Assert.False(wallRules.Count > 0 && IsEmpty(hook!),
            "Task 031's ethical-wall rules exist but IpStageChange.NonRoutineCloseWallHook is still empty, so a walled caller's non-routine close "
            + "would be written by the writer identity (uac-r2 review item 8). Fill the hook, then replace this placeholder with real must-fire wall "
            + "tests. Wall rules found:\n  " + string.Join("\n  ", wallRules));
    }

    [Fact(DisplayName = "IP close walls placeholder control: today the hook is empty and no IP wall rule exists (the placeholder is armed, not tripped)")]
    public void TodayTheHookIsEmptyAndNoWallRuleExists()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        Assert.True(IsEmpty(module.GetType(StageChange).Methods.Single(m => m.Name == Hook)));
        Assert.Empty(WallRules(module));
        // The enforcement types it reads exist (a rename would silently disarm the detector).
        Assert.Contains(module.GetTypes(), t => t.Name.StartsWith("NoAccess", StringComparison.Ordinal));
        Assert.Contains(module.GetTypes(), t => t.Name == "AccessibleRecordSetService");
    }

    [Fact(DisplayName = "IP close walls placeholder control (must fire): an IP wall root in a NoAccess type, an IP const there, and a wall type are each found; a filled hook is not empty")]
    public void DetectorsFireOnTheirControls()
    {
        using var module = ModuleDefinition.ReadModule(typeof(NoAccessIpRootControlFixture).Assembly.Location);
        var rules = WallRules(module);

        Assert.Contains(rules, r => r.Contains(nameof(NoAccessIpRootControlFixture), StringComparison.Ordinal) && r.Contains("'sprk_ipfamily'", StringComparison.Ordinal));
        Assert.Contains(rules, r => r.Contains(nameof(NoAccessIpRootControlFixture), StringComparison.Ordinal) && r.Contains("const", StringComparison.Ordinal));
        Assert.Contains(rules, r => r.Contains(nameof(IpWallControlFixture), StringComparison.Ordinal));

        var fixtures = module.GetType(typeof(WallHookControlFixtures).FullName);
        Assert.True(IsEmpty(fixtures.Methods.Single(m => m.Name == nameof(WallHookControlFixtures.EmptyHook))));
        Assert.False(IsEmpty(fixtures.Methods.Single(m => m.Name == nameof(WallHookControlFixtures.FilledHook))));

        // Together: wall rules present and the hook empty is exactly the state the placeholder refuses.
        Assert.True(rules.Count > 0 && IsEmpty(fixtures.Methods.Single(m => m.Name == nameof(WallHookControlFixtures.EmptyHook))));
    }

    private static bool IsEmpty(MethodDefinition method) =>
        !method.HasBody || method.Body.Instructions.All(i => i.OpCode.Code is Code.Nop or Code.Ret);

    private static List<string> WallRules(ModuleDefinition module)
    {
        var found = new List<string>();
        foreach (var type in module.GetTypes())
        {
            var outer = type;
            while (outer.DeclaringType is not null) outer = outer.DeclaringType;

            if (type.Name.Contains("EthicalWall", StringComparison.Ordinal) || type.Name.Contains("IpWall", StringComparison.Ordinal))
                found.Add($"{type.FullName}: a wall type");

            var enforcement = outer.Name.StartsWith("NoAccess", StringComparison.Ordinal) || outer.Name == "AccessibleRecordSetService";
            if (!enforcement)
                continue;

            foreach (var field in type.Fields.Where(f => f.HasConstant && f.Constant is string s && s.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase)))
                found.Add($"{type.FullName}::{field.Name}: an IP table const '{field.Constant}'");

            foreach (var method in type.Methods.Where(m => m.HasBody))
            {
                foreach (var i in method.Body.Instructions)
                {
                    if (i.OpCode.Code == Code.Ldstr && i.Operand is string s && s.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase))
                        found.Add($"{type.FullName}::{method.Name}: names the IP table '{s}'");
                }
            }
        }

        return found;
    }
}

/// <summary>Must-fire control: an ethical-wall enforcement type that names an IP family as a wall root (never used).</summary>
internal static class NoAccessIpRootControlFixture
{
    internal const string FamilyRoot = "sprk_ipfamily_const";

    internal static string[] Roots() => ["sprk_project", "sprk_matter", "sprk_workassignment", "sprk_ipfamily"];
}

/// <summary>Must-fire control: a wall type (never used).</summary>
internal sealed class IpWallControlFixture
{
}

/// <summary>Controls for the hook-emptiness detector (never called).</summary>
internal static class WallHookControlFixtures
{
    internal static void EmptyHook()
    {
    }

    internal static void FilledHook() => Console.Out.Flush();
}
