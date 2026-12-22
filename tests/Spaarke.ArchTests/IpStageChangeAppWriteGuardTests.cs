using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (c) (uac-r2 rulings 2026-12-22): the stage change writes an IP right as the application, so the caller's rights must be
/// asked before every write, and no other code may write a right's status. An IL scan (Mono.Cecil; the reference reader is
/// <see cref="IpCloseWriterCallSiteGuardTests"/>') pins two things.
/// <list type="number">
/// <item><b>One checked write.</b> <c>IpStageChange</c> makes exactly one application write, a version-conditional update in <c>WriteStageAsync</c>, and
/// none as the user. <c>WriteStageAsync</c> and <c>CloseNonRoutineAsync</c> take a <c>CheckedWrite</c>; it and the <c>CallerOnRight</c> it is made from
/// have private constructors that only their own check calls, are sealed classes (a record could be copied with other columns), and every step is reached
/// from <c>ApplyAsync</c> only. The compiler already refuses a write without the check; this guard stops the check from being widened.</item>
/// <item><b>No second status writer.</b> No other type that writes and names the right names one of its five status columns (stage, closed reason, lifecycle,
/// ST.27 state and stage), in the BFF or the shared Dataverse library, outside <see cref="Reviewed"/>.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls.
/// </summary>
/// <remarks>
/// <para><b>Limits.</b> The status-writer scan works per outer type and cannot see a column name built at run time or read from data. The generic paths that
/// pass a caller's columns through are covered by the write-path refusals (<c>RecordTableRules</c>), which have their own tests. The three approval
/// columns are ordinary editable columns and are not scanned (DEF-44).</para>
/// <para><b>Maintenance.</b> (a) A renamed or re-typed method fails with the declared signature in the message: update <see cref="Real"/>. (b) A second write or
/// a new way to make a check result is refused on purpose: put the columns in the one write, or have uac-r2 review the change. (c) A new type that
/// fires the status scan: if it writes a right's status, send it through the stage change; if it only reads the column and writes something else, add
/// it to <see cref="Reviewed"/> with the exact columns and the reason.</para>
/// </remarks>
public class IpStageChangeAppWriteGuardTests
{
    private const string Entities = "Spaarke.Dataverse.IGenericEntityService";
    private const string UserClient = "Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient";
    private const string Logger = "Microsoft.Extensions.Logging.ILogger";
    private const string Ct = "System.Threading.CancellationToken";
    private const string ConditionalUpdate = "UpdateIfRowVersionMatchesAsync";

    /// <summary>The parts of a checked write: its caller, the two check results and their checks, and the two writers.</summary>
    internal sealed record Shape(
        string Outer, MemberSig Caller, string RightType, MemberSig RightCheck, string WriteType, MemberSig WriteCheck, MemberSig Write, MemberSig Close);

    /// <summary>The stage change as shipped.</summary>
    internal static readonly Shape Real = new(
        StageChange,
        IpCreatingActionWriterGuardTests.StageChangeApply,
        StageChange + "/CallerOnRight",
        Sig(StageChange + "/CallerOnRight", "CheckRightAsync", "System.Guid", "Sprk.Bff.Api.Services.Ip.IpKeyFieldChange/StoredRow",
            "Sprk.Bff.Api.Services.Ip.IpBaseDateChange/WriteAccess", UserClient, Entities, Logger, "System.String", Ct),
        StageChange + "/CheckedWrite",
        Sig(StageChange + "/CheckedWrite", "CheckLookupsAsync", StageChange + "/CallerOnRight",
            "System.Collections.Generic.IReadOnlyDictionary`2<System.String,System.Object>", UserClient, Logger, "System.String", Ct),
        Sig(StageChange, "WriteStageAsync", StageChange + "/CheckedWrite", Entities, Logger, "System.String", Ct),
        CloseNonRoutine);

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition SharedDataverse() => ModuleDefinition.ReadModule(typeof(DataverseServiceClientImpl).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpStageChangeShippedFixture).Assembly.Location);

    // =====================================================================================
    // (1) One checked write
    // =====================================================================================

    [Fact(DisplayName = "IP stage change: one application write, none as the user, and both writers take the result only the caller check can make")]
    public void TheStageChangeWritesOnce_AndOnlyWithTheCallerChecksResult()
    {
        using var module = Bff();
        var problems = Problems(module, References(module), Real);
        Assert.True(problems.Count == 0,
            "The stage change writes as the application, so its write must stay single and behind the caller's record-rights check (uac-r2, DEF-40 (c)):\n  "
            + string.Join("\n  ", problems));
    }

    /// <summary>Whether, in the compiled BFF, the stage change's writes exist and require the caller's record-rights check (both halves of uac-r2 OQ-2).
    /// The field-security guard's condition.</summary>
    internal static bool WritesRequireTheCallerRecordRightsCheck()
    {
        using var module = Bff();
        return WritesRequireTheCallerRecordRightsCheck(module, References(module), Real);
    }

    internal static bool WritesRequireTheCallerRecordRightsCheck(ModuleDefinition module, IReadOnlyList<Reference> references, Shape shape) =>
        Problems(module, references, shape).Count == 0;

    /// <summary>The same question of a control fixture (for the field-security guard's controls).</summary>
    internal static bool FixtureWritesRequireTheCheck(string fixture)
    {
        using var module = Controls();
        return WritesRequireTheCallerRecordRightsCheck(module, FixtureReferences(module, fixture), FixtureShape(fixture));
    }

    [Fact(DisplayName = "IP stage change guard control (must not fire): the shipped shape, user-client reads and application reads")]
    public void TheShippedShape_IsClean()
    {
        using var module = Controls();
        Assert.Empty(Problems(module, FixtureReferences(module, nameof(IpStageChangeShippedFixture)), FixtureShape(nameof(IpStageChangeShippedFixture))));
    }

    [Theory(DisplayName = "IP stage change guard control (must fire): a user PATCH, a second application write, an unconditional write, an unchecked write, a second construction")]
    [InlineData(nameof(IpStageChangeUserPatchFixture), "writes as the user")]
    [InlineData(nameof(IpStageChangeSecondAppWriteFixture), "application writes, expected exactly 1")]
    [InlineData(nameof(IpStageChangeUnconditionalWriteFixture), "is not the version-conditional update")]
    [InlineData(nameof(IpStageChangeUncheckedWriteFixture), "does not take the check's result")]
    [InlineData(nameof(IpStageChangeSecondConstructionFixture), "is constructed outside its check")]
    [InlineData(nameof(IpStageChangeSecondConstructionFixture), "constructor is not private")]
    public void EachForbiddenShapeFires(string fixture, string problem)
    {
        using var module = Controls();
        var own = fixture == nameof(IpStageChangeSecondConstructionFixture);
        var references = FixtureReferences(module, fixture);
        var shape = FixtureShape(fixture, own);

        Assert.Contains(Problems(module, references, shape), p => p.Contains(problem, StringComparison.Ordinal));
        Assert.False(WritesRequireTheCallerRecordRightsCheck(module, references, shape));
    }

    internal static List<string> Problems(ModuleDefinition module, IReadOnlyList<Reference> references, Shape shape)
    {
        var problems = new List<string>();
        foreach (var (member, role) in new[]
                 {
                     (shape.Caller, "caller"), (shape.RightCheck, "rights check"), (shape.WriteCheck, "lookup check"), (shape.Write, "write"), (shape.Close, "close"),
                 })
        {
            problems.AddRange(DeclarationProblems(module, member, role));
        }

        var own = references.Where(r => r.Outer == shape.Outer).ToList();
        foreach (var r in own.Where(r => r.TargetType == UserClient && IsWriteName(r.TargetName)))
            problems.Add($"{r.Source} writes as the user ({r.TargetName})");

        var writes = own.Where(r => r.TargetType != UserClient && IsDataClient(r.TargetType) && IsWriteName(r.TargetName)).ToList();
        if (writes.Count != 1)
            problems.Add($"{writes.Count} application writes, expected exactly 1: " + string.Join("; ", writes.Select(w => $"{w.Source} -> {w.TargetName}")));
        foreach (var w in writes)
        {
            if (w.Source != shape.Write.ToString())
                problems.Add($"{w.Source} makes an application write ({w.TargetName}); only {shape.Write.Name} may");
            if (w.TargetType != Entities || w.TargetName != ConditionalUpdate)
                problems.Add($"{w.Source} -> {w.TargetName} is not the version-conditional update ({ConditionalUpdate})");
        }

        foreach (var (writer, result) in new[] { (shape.Write, shape.WriteType), (shape.Close, shape.WriteType), (shape.WriteCheck, shape.RightType) })
        {
            var declared = module.GetType(writer.Type)?.Methods.Where(m => m.Name == writer.Name).ToList() ?? [];
            if (declared.Count == 0 || declared.Any(m => m.Parameters.FirstOrDefault()?.ParameterType.FullName != result))
                problems.Add($"{writer.Name} does not take the check's result ({result}) first");
        }

        foreach (var (type, check) in new[] { (shape.RightType, shape.RightCheck), (shape.WriteType, shape.WriteCheck) })
        {
            if (module.GetType(type) is not { } definition)
            {
                problems.Add($"{type} is not in the assembly");
                continue;
            }

            if (definition.Methods.Any(m => m.IsConstructor && !m.IsStatic && !m.IsPrivate))
                problems.Add($"{type}: a constructor is not private");
            if (!definition.IsSealed || definition.Methods.Any(m => m.Name == "<Clone>$"))
                problems.Add($"{type} is not a sealed class (a record can be copied with other values)");
            var made = references.Where(r => r.TargetType == type && r.TargetName == ".ctor").ToList();
            if (made.Count != 1 || made[0].Source != check.ToString())
                problems.Add($"{type} is constructed outside its check, or not exactly once: " + string.Join("; ", made.Select(m => m.Source)));
        }

        foreach (var step in new[] { shape.RightCheck, shape.WriteCheck, shape.Write, shape.Close })
        {
            var callers = references.Where(r => r.Target == step.ToString()).Select(r => r.Source).ToList();
            if (callers.Count != 1 || callers[0] != shape.Caller.ToString())
                problems.Add($"{step.Name} is referenced from [{string.Join("; ", callers)}], expected once from {shape.Caller.Name}");
        }

        return problems;
    }

    // The fixtures are named by their simple type name; the ones that break only the writing share the shipped fixture's check types.
    private const string FixtureNamespace = "Spaarke.ArchTests.";
    private const string Shipped = FixtureNamespace + nameof(IpStageChangeShippedFixture);

    /// <summary>The fixture's own references, plus the shared check types' own (their one construction each).</summary>
    private static List<Reference> FixtureReferences(ModuleDefinition module, string fixture) =>
        References(module).Where(r => r.Outer == FixtureNamespace + fixture || r.Source.StartsWith(Shipped + "/", StringComparison.Ordinal)).ToList();

    private static Shape FixtureShape(string fixture, bool ownCheckTypes = false)
    {
        var outer = FixtureNamespace + fixture;
        var types = ownCheckTypes ? outer : Shipped;
        var (right, write) = (types + "/Right", types + "/Write");
        return new Shape(outer, Sig(outer, "ApplyAsync", UserClient, Entities, Ct),
            right, Sig(right, "CheckRightAsync", UserClient, Ct),
            write, Sig(write, "CheckLookups", right),
            Sig(outer, "WriteStageAsync", write, Entities, Ct), Sig(outer, "CloseNonRoutineAsync", write));
    }

    // =====================================================================================
    // (2) No second status writer
    // =====================================================================================

    /// <summary>The outer types that write, name the right and name one of its status columns, besides the stage change: exactly the columns each may
    /// name, and the reviewed reason it does not change a stored right's status. Another column in the same type fires.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Columns, string Reason)> Reviewed = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.Signals.DecisionRecordWriter"] = ("NonRoutineCloseColumns",
            "The non-routine close's transaction: the list only refuses an attribute outside it. The update is built by IpStageChange.BuildCloseUpdate from a "
            + "CheckedWrite, and its one caller is pinned (IpCloseWriterCallSiteGuardTests)."),
        ["Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"] = ("sprk_lifecycle",
            "The create: reads the lifecycle the status rule derived, to log a create with no creating-action request. The status columns are writer-only or derived there."),
        ["Sprk.Bff.Api.Services.Ip.IpKeyFieldChange"] = ("DerivedColumns, sprk_closedreasonid, sprk_lifecycle, sprk_stageid",
            "Reads the stored status for the rules and refuses the lifecycle by name; ParseChange admits key fields only, and the derived status columns are dropped from its PATCH."),
        ["Sprk.Bff.Api.Services.Ip.IpLinkChange"] = ("sprk_stageid",
            "Reads the right's stage for the required-link rule; its one write deletes a link."),
        ["Sprk.Bff.Api.Services.Ip.IpWizardMemberWriter"] = ("sprk_StageId@odata.bind",
            "Creates a member at a Planned stage through RecordCreationService, which derives the status; its update is not of a stored right's stage."),
        ["Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter"] = ("sprk_closedreasonid, sprk_lifecycle",
            "Reads whether the right is closed; writes the renewal row and the standing instruction. Its stage move is an empty seam until task 064f: naming the stage fires here."),
        ["Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter"] = ("sprk_lifecycle",
            "Reads whether the right is closed; writes the renewal row and the right's next renewal date."),
    };

    private static readonly Regex StatusColumn = new(
        "^(sprk_stageid|sprk_closedreasonid|sprk_lifecycle|sprk_st27state|sprk_st27stage)(@odata\\.bind)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The shared lists of those columns: a type that loads one names them all.</summary>
    private static readonly HashSet<string> StatusLists = new(StringComparer.Ordinal) { "StageChangeColumns", "NonRoutineCloseColumns", "DerivedColumns" };

    private static readonly HashSet<string> StatusListOwners = new(StringComparer.Ordinal) { "IpStageChange", "IpStatusRules", "IpStatus" };

    private static readonly HashSet<string> WriteRequests = new(StringComparer.Ordinal) { "UpdateRequest", "CreateRequest", "UpsertRequest" };

    [Fact(DisplayName = "IP stage change: no other type that writes a right names a status column (stage, closed reason, lifecycle, ST.27), outside the reviewed list")]
    public void NoOtherTypeWritesARightsStatus()
    {
        using var bff = Bff();
        using var shared = SharedDataverse();
        var found = StatusWriters(bff).Concat(StatusWriters(shared)).ToDictionary(f => f.Type, f => f.Columns, StringComparer.Ordinal);

        Assert.True(found.ContainsKey(StageChange), "The scan does not see the stage change itself: it is looking at the wrong assembly or shape.");
        var problems = found.Where(f => f.Key != StageChange && (!Reviewed.TryGetValue(f.Key, out var reviewed) || reviewed.Columns != f.Value))
            .Select(f => $"{f.Key}: {f.Value}" + (Reviewed.TryGetValue(f.Key, out var reviewed) ? $" (reviewed for: {reviewed.Columns})" : string.Empty)).ToList();
        Assert.True(problems.Count == 0,
            "A type that writes and names sprk_ipright also names one of its status columns; only IpStageChange writes them after create (DEF-40 (c)):\n  "
            + string.Join("\n  ", problems));

        var stale = Reviewed.Keys.Where(k => !found.ContainsKey(k)).ToList();
        Assert.True(stale.Count == 0, "Stale Reviewed entries: " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "IP stage change status-writer controls: a write as the user, one as the application and one through a shared column list fire; a reference-table writer and a reader do not")]
    public void StatusWriterControls()
    {
        using var module = Controls();
        var found = StatusWriters(module).Select(f => f.Type).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(FixtureNamespace + nameof(IpStatusUserWriterFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpStatusAppWriterFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpStatusListWriterFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpStatusReferenceTableFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpStatusReaderFixture), found);
    }

    private static List<(string Type, string Columns)> StatusWriters(ModuleDefinition module)
    {
        var found = new List<(string, string)>();
        foreach (var type in module.Types)
        {
            var columns = new SortedSet<string>(StringComparer.Ordinal);
            bool writes = false, namesRight = false;
            foreach (var instruction in Tree(type).SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions))
            {
                switch (instruction.Operand)
                {
                    case string text when instruction.OpCode.Code == Code.Ldstr:
                        namesRight |= text.TrimStart('/') is "sprk_ipright" or "sprk_iprights" || text.TrimStart('/').StartsWith("sprk_iprights(", StringComparison.Ordinal);
                        if (StatusColumn.IsMatch(text))
                            columns.Add(text);
                        break;
                    case FieldReference field when StatusLists.Contains(field.Name) && StatusListOwners.Contains(field.DeclaringType.Name):
                        columns.Add(field.Name);
                        break;
                    case MethodReference method:
                        writes |= IsDataClient(method.DeclaringType.FullName) && IsWriteName(method.Name)
                                  || method.Name == ".ctor" && WriteRequests.Contains(method.DeclaringType.Name);
                        if (method.Name.StartsWith("get_", StringComparison.Ordinal) && StatusLists.Contains(method.Name[4..]) && StatusListOwners.Contains(method.DeclaringType.Name))
                            columns.Add(method.Name[4..]);
                        break;
                }
            }

            if (writes && namesRight && columns.Count > 0)
                found.Add((type.FullName, string.Join(", ", columns)));
        }

        return found;
    }

    private static IEnumerable<TypeDefinition> Tree(TypeDefinition type) => new[] { type }.Concat(type.NestedTypes.SelectMany(Tree));

    /// <summary>Whether <paramref name="type"/> is a Dataverse client or service (the user's, the application's, the writer's or the SDK's).</summary>
    private static bool IsDataClient(string type)
    {
        var name = type[(type.LastIndexOfAny(['.', '/']) + 1)..];
        return (name.Contains("Dataverse", StringComparison.Ordinal) || name.Contains("EntityService", StringComparison.Ordinal) || name.Contains("OrganizationService", StringComparison.Ordinal))
               && (name.EndsWith("Service", StringComparison.Ordinal) || name.EndsWith("Client", StringComparison.Ordinal)
                   || name.EndsWith("Impl", StringComparison.Ordinal) || name.EndsWith("Async", StringComparison.Ordinal) || name.EndsWith("Async2", StringComparison.Ordinal));
    }

    /// <summary>Whether a client method writes: every method that is not plainly a read or a property (fail closed on a new verb).</summary>
    private static bool IsWriteName(string method) =>
        !method.StartsWith("Get", StringComparison.Ordinal) && !method.StartsWith("get_", StringComparison.Ordinal) && !method.StartsWith("set_", StringComparison.Ordinal)
        && !method.StartsWith("Retrieve", StringComparison.Ordinal) && !method.StartsWith("Query", StringComparison.Ordinal) && !method.StartsWith("Dispose", StringComparison.Ordinal)
        && method != ".ctor";
}

// CONTROL FIXTURES for IpStageChangeAppWriteGuardTests: never called. The guard scans the BFF, so they are not themselves violations.

/// <summary>The shipped shape: one conditional application write behind both checks; reads as the user and as the application.</summary>
internal static class IpStageChangeShippedFixture
{
    internal sealed class Right
    {
        private Right() { }

        internal static async Task<Right> CheckRightAsync(IDataverseUserClient user, CancellationToken ct)
        {
            await user.GetAsync("WhoAmI()", ct);
            return new Right();
        }
    }

    internal sealed class Write
    {
        private Write(Right right) => Checked = right;

        internal Right Checked { get; }

        internal static Write CheckLookups(Right right) => new(right);
    }

    internal static async Task ApplyAsync(IDataverseUserClient user, IGenericEntityService entities, CancellationToken ct)
    {
        await entities.RetrieveAsync("sprk_x", Guid.Empty, ["sprk_name"], ct);
        var write = Write.CheckLookups(await Right.CheckRightAsync(user, ct));
        await CloseNonRoutineAsync(write);
        await WriteStageAsync(write, entities, ct);
    }

    private static Task WriteStageAsync(Write write, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_x", Guid.Empty, write.Checked.ToString()!, [], ct);

    private static Task CloseNonRoutineAsync(Write write) => Task.FromResult(write);
}

/// <summary>MUST FIRE: the change is also sent as the user.</summary>
internal static class IpStageChangeUserPatchFixture
{
    internal static async Task ApplyAsync(IDataverseUserClient user, IGenericEntityService entities, CancellationToken ct)
    {
        var write = IpStageChangeShippedFixture.Write.CheckLookups(await IpStageChangeShippedFixture.Right.CheckRightAsync(user, ct));
        await user.PatchAsync("sprk_xs(1)", "{}", 1, ct);
        await CloseNonRoutineAsync(write);
        await WriteStageAsync(write, entities, ct);
    }

    private static Task WriteStageAsync(IpStageChangeShippedFixture.Write write, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_x", Guid.Empty, write.ToString()!, [], ct);

    private static Task CloseNonRoutineAsync(IpStageChangeShippedFixture.Write write) => Task.FromResult(write);
}

/// <summary>MUST FIRE: a second application write beside the checked one.</summary>
internal static class IpStageChangeSecondAppWriteFixture
{
    internal static async Task ApplyAsync(IDataverseUserClient user, IGenericEntityService entities, CancellationToken ct)
    {
        var write = IpStageChangeShippedFixture.Write.CheckLookups(await IpStageChangeShippedFixture.Right.CheckRightAsync(user, ct));
        await CloseNonRoutineAsync(write);
        await WriteStageAsync(write, entities, ct);
        await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
    }

    private static Task WriteStageAsync(IpStageChangeShippedFixture.Write write, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_x", Guid.Empty, write.ToString()!, [], ct);

    private static Task CloseNonRoutineAsync(IpStageChangeShippedFixture.Write write) => Task.FromResult(write);
}

/// <summary>MUST FIRE: the one write is not conditional on a version.</summary>
internal static class IpStageChangeUnconditionalWriteFixture
{
    internal static async Task ApplyAsync(IDataverseUserClient user, IGenericEntityService entities, CancellationToken ct)
    {
        var write = IpStageChangeShippedFixture.Write.CheckLookups(await IpStageChangeShippedFixture.Right.CheckRightAsync(user, ct));
        await CloseNonRoutineAsync(write);
        await WriteStageAsync(write, entities, ct);
    }

    private static Task WriteStageAsync(IpStageChangeShippedFixture.Write write, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateAsync(write.ToString()!, Guid.Empty, [], ct);

    private static Task CloseNonRoutineAsync(IpStageChangeShippedFixture.Write write) => Task.FromResult(write);
}

/// <summary>MUST FIRE: the check is gone from the write (it takes an id).</summary>
internal static class IpStageChangeUncheckedWriteFixture
{
    internal static async Task ApplyAsync(IDataverseUserClient user, IGenericEntityService entities, CancellationToken ct)
    {
        var write = IpStageChangeShippedFixture.Write.CheckLookups(await IpStageChangeShippedFixture.Right.CheckRightAsync(user, ct));
        await CloseNonRoutineAsync(write);
        await WriteStageAsync(Guid.Empty, entities, ct);
    }

    private static Task WriteStageAsync(Guid id, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_x", id, "1", [], ct);

    private static Task CloseNonRoutineAsync(IpStageChangeShippedFixture.Write write) => Task.FromResult(write);
}

/// <summary>MUST FIRE: the check's result can be made without the check.</summary>
internal static class IpStageChangeSecondConstructionFixture
{
    internal sealed class Right
    {
        private Right() { }

        internal static async Task<Right> CheckRightAsync(IDataverseUserClient user, CancellationToken ct)
        {
            await user.GetAsync("WhoAmI()", ct);
            return new Right();
        }
    }

    internal sealed class Write
    {
        internal Write(Right? right) => Checked = right;

        internal Right? Checked { get; }

        internal static Write CheckLookups(Right right) => new(right);
    }

    internal static async Task ApplyAsync(IDataverseUserClient user, IGenericEntityService entities, CancellationToken ct)
    {
        await CloseNonRoutineAsync(Write.CheckLookups(await Right.CheckRightAsync(user, ct)));
        await WriteStageAsync(new Write(null), entities, ct);
    }

    private static Task WriteStageAsync(Write write, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_x", Guid.Empty, write.ToString()!, [], ct);

    private static Task CloseNonRoutineAsync(Write write) => Task.FromResult(write);
}

/// <summary>MUST FIRE: a right's stage written as the user.</summary>
internal static class IpStatusUserWriterFixture
{
    internal static Task Move(IDataverseUserClient user, Guid id, Guid stage, CancellationToken ct) =>
        user.PatchAsync($"sprk_iprights({id:D})", new System.Text.Json.Nodes.JsonObject { ["sprk_StageId@odata.bind"] = $"/sprk_ipstage_refs({stage:D})" }.ToJsonString(), ct);
}

/// <summary>MUST FIRE: a right's lifecycle written as the application.</summary>
internal static class IpStatusAppWriterFixture
{
    internal static Task Set(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipright", id, new Dictionary<string, object> { ["sprk_lifecycle"] = 1 }, ct);
}

/// <summary>MUST FIRE: a right's status columns taken from the shared list.</summary>
internal static class IpStatusListWriterFixture
{
    internal static Task Clear(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipright", id, IpStageChange.NonRoutineCloseColumns.ToDictionary(c => c, _ => (object)DBNull.Value), ct);
}

/// <summary>MUST NOT FIRE: the same column names on a reference table.</summary>
internal static class IpStatusReferenceTableFixture
{
    internal static Task Seed(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipstage_ref", id, new Dictionary<string, object> { ["sprk_lifecycle"] = 1, ["sprk_st27state"] = 1 }, ct);
}

/// <summary>MUST NOT FIRE: a reader of a right's status.</summary>
internal static class IpStatusReaderFixture
{
    internal static Task Read(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.RetrieveAsync("sprk_ipright", id, ["sprk_stageid", "sprk_lifecycle"], ct);
}
