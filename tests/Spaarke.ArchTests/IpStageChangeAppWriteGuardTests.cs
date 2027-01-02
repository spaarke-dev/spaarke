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
/// <see cref="IpCloseWriterCallSiteGuardTests"/>') pins three things.
/// <list type="number">
/// <item><b>One checked write.</b> <c>IpStageChange</c> makes exactly one application write, a version-conditional update in <c>WriteStageAsync</c>, and
/// none as the user. <c>WriteStageAsync</c> and <c>CloseNonRoutineAsync</c> take a <c>CheckedWrite</c>; it and the <c>CallerOnRight</c> it is made from
/// have private constructors that only their own check calls, are sealed classes (a record could be copied with other columns), and every step is reached
/// from <c>ApplyAsync</c> only. The reinstatement (task 064) uses the same two checks, named step by step in <see cref="ReinstatementSteps"/>; its write is the
/// writer identity's, takes the same result first, and is pinned by <see cref="IpCloseWriterCallSiteGuardTests"/>, as is <c>WriteClosedStateAsync</c>'s (a routine close or a reopening). The compiler already refuses a write without the check; this guard stops the check from being widened.</item>
/// <item><b>No second status writer.</b> No other type that writes and names the right names one of its five status columns (stage, closed reason, lifecycle,
/// ST.27 state and stage), in the BFF or the shared Dataverse library, outside <see cref="Reviewed"/>.</item>
/// <item><b>Every change of a stored right compares its status first</b> (uac-r2, 2026-12-22). No other type that writes and names the right names one of its
/// key fields or base dates, outside <see cref="ReviewedKeyWriters"/>. The key-field and base-date changes write only where <see cref="Changes"/> says, and
/// in <c>ApplyAsync</c> the comparison (<c>IpKeyFieldChange.StoredStatusRefusalAsync</c>) comes before every write. In the stage change the comparison is
/// inside the check that makes <c>CallerOnRight</c>.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire and must-not-fire controls.
/// </summary>
/// <remarks>
/// <para><b>Limits.</b> The column scans work per outer type. They see a column by its whole name, alone or inside a longer string, on a type that also names
/// the right's table or entity set and calls a write; they cannot see a name built at run time or read from data, a table name held by another type or
/// inside a longer string, a raw HTTP write, or a client behind an interface of another name. A lookup's <c>_column_value</c> is a read's name and is not
/// matched. The generic paths that pass a caller's columns through are covered by the write-path refusals (<c>RecordTableRules</c>), which have their own tests. The three approval
/// columns are ordinary editable columns and are not scanned (DEF-44).</para>
/// <para><b>Maintenance.</b> (a) A renamed or re-typed method fails with the declared signature in the message: update <see cref="Real"/>. (b) A second write or
/// a new way to make a check result is refused on purpose: put the columns in the one write, or have uac-r2 review the change. (c) A new type that
/// fires the status scan: if it writes a right's status, send it through the stage change; if it only reads the column and writes something else, add
/// it to <see cref="Reviewed"/> with the exact columns and the reason. The same holds for the key fields and base dates and <see cref="ReviewedKeyWriters"/>.</para>
/// </remarks>
public class IpStageChangeAppWriteGuardTests
{
    private const string Entities = "Spaarke.Dataverse.IGenericEntityService";
    internal const string UserClient = "Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient";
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
        Sig(StageChange, "WriteStageAsync", StageChange + "/CheckedWrite", Entities, "System.TimeProvider", Logger, "System.String", Ct),
        CloseNonRoutine);

    /// <summary>Task 064 slice R1a: the reinstatement's own use of the two checks, each once. A step not named here has <c>ApplyAsync</c> as its one caller.</summary>
    internal static readonly IReadOnlyList<(MemberSig Step, MemberSig Caller)> ReinstatementSteps =
    [
        (Real.RightCheck, PreviewReinstatement),
        (Real.RightCheck, Reinstate),
        (Real.WriteCheck, WriteReinstatement),
    ];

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
        var problems = Problems(module, References(module), Real, ReinstatementSteps);
        // The reinstatement's write, and the one of a routine close or a reopening, take the same check result first, as the non-routine close's does.
        foreach (var write in new[] { CommitReinstatement, WriteClosedState })
        {
            if (write.Parameters.Split(',')[0] != Real.WriteType)
                problems.Add($"{write.Name} does not take the check's result ({Real.WriteType}) first");
            problems.AddRange(DeclarationProblems(module, write, "write of the writer identity"));
        }

        Assert.True(problems.Count == 0,
            "The stage change writes as the application, so its write must stay single and behind the caller's record-rights check (uac-r2, DEF-40 (c)):\n  "
            + string.Join("\n  ", problems));
    }

    /// <summary>Whether, in the compiled BFF, the stage change's writes exist and require the caller's record-rights check (both halves of uac-r2 OQ-2).
    /// The field-security guard's condition.</summary>
    internal static bool WritesRequireTheCallerRecordRightsCheck()
    {
        using var module = Bff();
        return Problems(module, References(module), Real, ReinstatementSteps).Count == 0;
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

    [Fact(DisplayName = "IP stage change guard control (must fire): a second caller of a check that is not reviewed, and a reviewed caller that is gone")]
    public void AnUnreviewedCallerOfACheckFires()
    {
        using var module = Controls();
        var references = FixtureReferences(module, nameof(IpStageChangeSecondRouteFixture));
        var shape = FixtureShape(nameof(IpStageChangeSecondRouteFixture));
        var other = Sig(shape.Outer, "OtherAsync", UserClient, Ct);

        Assert.Contains(Problems(module, references, shape), p => p.Contains("CheckRightAsync is referenced from", StringComparison.Ordinal));
        Assert.Empty(Problems(module, references, shape, [(shape.RightCheck, other)]));
        Assert.Contains(Problems(module, references, shape, [(shape.RightCheck, other), (shape.WriteCheck, other)]),
            p => p.Contains("CheckLookups is referenced from", StringComparison.Ordinal));
    }

    internal static List<string> Problems(
        ModuleDefinition module, IReadOnlyList<Reference> references, Shape shape, IReadOnlyList<(MemberSig Step, MemberSig Caller)>? reviewed = null)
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
            var callers = references.Where(r => r.Target == step.ToString()).Select(r => r.Source).Order(StringComparer.Ordinal).ToList();
            var expected = (reviewed ?? []).Where(r => r.Step == step).Select(r => r.Caller).Prepend(shape.Caller).ToList();
            if (!callers.SequenceEqual(expected.Select(e => e.ToString()).Order(StringComparer.Ordinal), StringComparer.Ordinal))
                problems.Add($"{step.Name} is referenced from [{string.Join("; ", callers)}], expected once from {string.Join(" and once from ", expected.Select(e => e.Name))}");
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
            "The transactions of the closes, the reinstatement and the reopening: the list only refuses an attribute outside it. The update is built by "
            + "IpStageChange.BuildCloseUpdate from a CheckedWrite, and the callers are pinned (IpCloseWriterCallSiteGuardTests)."),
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

    private static readonly Regex StatusColumn = WholeName(["sprk_stageid", "sprk_closedreasonid", "sprk_lifecycle", "sprk_st27state", "sprk_st27stage"]);

    /// <summary>One of <paramref name="columns"/> (or its bind) anywhere in a string: alone, in a <c>$select</c> or in a JSON literal, but as a whole name,
    /// so neither a longer column name nor a read's <c>_column_value</c>.</summary>
    internal static Regex WholeName(IEnumerable<string> columns) =>
        new("(?<![A-Za-z0-9_])(" + string.Join("|", columns.Select(Regex.Escape)) + ")(@odata\\.bind)?(?![A-Za-z0-9_])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The shared lists of those columns: a type that loads one names them all.</summary>
    private static readonly HashSet<string> StatusLists = new(StringComparer.Ordinal) { "StageChangeColumns", "NonRoutineCloseColumns", "DerivedColumns" };

    private static readonly HashSet<string> StatusListOwners = new(StringComparer.Ordinal) { "IpStageChange", "IpStatusRules", "IpStatus" };

    internal static readonly HashSet<string> WriteRequests = new(StringComparer.Ordinal) { "UpdateRequest", "CreateRequest", "UpsertRequest" };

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

    [Fact(DisplayName = "IP stage change status-writer controls: a write as the user, one as the application, one through the SDK's client, one through a shared column list and one inside a JSON literal fire; a longer name, a reference-table writer and a reader do not")]
    public void StatusWriterControls()
    {
        using var module = Controls();
        var found = StatusWriters(module).Select(f => f.Type).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(FixtureNamespace + nameof(IpStatusUserWriterFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpStatusAppWriterFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpStatusListWriterFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpStatusSdkClientFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpStatusInALongerStringFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpStatusSdkClientReaderFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpStatusPartOfALongerNameFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpStatusReferenceTableFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpStatusReaderFixture), found);
    }

    /// <summary>The columns one scan looks for: by name, and through the shared lists that hold them.</summary>
    internal sealed record ColumnScan(Regex Column, IReadOnlySet<string> Lists, IReadOnlySet<string> ListOwners);

    private static List<(string Type, string Columns)> StatusWriters(ModuleDefinition module) =>
        RightWriters(module, new ColumnScan(StatusColumn, StatusLists, StatusListOwners));

    /// <summary>The outer types that write, name the right and name one of the scan's columns, each with the columns it names.
    /// <paramref name="applicationOnly"/>: a write through the user's client does not count.</summary>
    internal static List<(string Type, string Columns)> RightWriters(ModuleDefinition module, ColumnScan scan, bool applicationOnly = false)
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
                        foreach (Match column in scan.Column.Matches(text))
                            columns.Add(column.Value);
                        break;
                    case FieldReference field when scan.Lists.Contains(field.Name) && scan.ListOwners.Contains(field.DeclaringType.Name):
                        columns.Add(field.Name);
                        break;
                    case MethodReference method:
                        writes |= IsDataClient(method.DeclaringType.FullName) && IsWriteName(method.Name)
                                  && !(applicationOnly && method.DeclaringType.FullName == UserClient)
                                  || method.Name == ".ctor" && WriteRequests.Contains(method.DeclaringType.Name);
                        var list = method.Name.StartsWith("get_", StringComparison.Ordinal) ? method.Name[4..] : method.Name;
                        if (scan.Lists.Contains(list) && scan.ListOwners.Contains(method.DeclaringType.Name))
                            columns.Add(list);
                        break;
                }
            }

            if (writes && namesRight && columns.Count > 0)
                found.Add((type.FullName, string.Join(", ", columns)));
        }

        return found;
    }

    // =====================================================================================
    // (3) Every change of a stored right compares its status first
    // =====================================================================================

    private const string KeyFieldChange = "Sprk.Bff.Api.Services.Ip.IpKeyFieldChange";
    private const string BaseDateChange = "Sprk.Bff.Api.Services.Ip.IpBaseDateChange";
    private const string Comparison = "StoredStatusRefusalAsync";

    /// <summary>The right's key fields and base dates, from the lists the two changes use, so a new one is scanned without an edit here.</summary>
    private static readonly ColumnScan KeyScan = new(
        WholeName(IpKeyFieldChange.KeyColumns(IpFamilyInvariant.RightTable).Concat(IpBaseDateRule.BaseDateColumns)),
        new HashSet<string>(StringComparer.Ordinal) { "KeyColumns", "BaseDateColumns", "FactColumns" },
        new HashSet<string>(StringComparer.Ordinal) { "IpKeyFieldChange", "IpBaseDateRule", "IpClassificationRules", "IpClassification" });

    /// <summary>The outer types that write, name the right and name a key field or base date, besides the two changes: exactly the columns each may name, and
    /// the reviewed reason it does not change them on a stored right.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Columns, string Reason)> ReviewedKeyWriters = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        [StageChange] = ("BaseDateColumns, sprk_filingtypeid",
            "Reads the dates and the filing type for the base-date rule; its one write is of StageChangeColumns, behind its own comparison (Real)."),
        ["Sprk.Bff.Api.Services.Ip.IpPctFilingDateCorrection"] = ("sprk_filingdate, sprk_filingtypeid, sprk_parentrightid",
            "The corrected date of a PCT application or a European patent, copied to a right below it that takes it, in every stage: the filing date and the person only, "
            + "conditional on the version it read, and only over the replaced date or none; with a creating Action that runs from it, that Action's base date too. It reads and decides on no status."),
        ["Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"] = ("sprk_iptype, sprk_officeid",
            "The create: reads the new row's office and type to confirm a duplicate identity. Its repair of a stored row fills mapped columns, and these are "
            + "fixed after create there (RecordTableRules)."),
        ["Sprk.Bff.Api.Services.Ip.IpWizardMemberWriter"] = ("FactColumns, sprk_FamilyId@odata.bind, sprk_FilingTypeId@odata.bind, sprk_OfficeId@odata.bind, sprk_ParentRightId@odata.bind, sprk_iptype",
            "Creates a member through RecordCreationService; it updates no stored right."),
        ["Sprk.Bff.Api.Services.Ip.IpWizardLinkWriter"] = ("sprk_familyid", "Reads the family's rights; writes link rows only."),
        ["Sprk.Bff.Api.Services.Ip.IpWizardRunWriter"] = ("sprk_familyid", "Reads the family's rights; writes the wizard's run row only."),
        ["Sprk.Bff.Api.Services.Ip.IpLinkChange"] = ("sprk_filingtypeid", "Reads the right's filing type for the required-link rule; its one write deletes a link."),
        ["Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter"] = ("sprk_familyid, sprk_parentrightid",
            "Reads the levels above the right; writes the renewal row and the standing instruction."),
        ["Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter"] = ("sprk_familyid",
            "Reads the family; writes the renewal row and the right's next renewal date."),
        ["Sprk.Bff.Api.Services.Signals.DecisionRecordWriter"] = ("sprk_familyid",
            "Reads whether a right names its family, for a Don't Monitor decision (RequireFiledAsync). The right's update that it sends with a close or a reinstatement "
            + "is refused when it has a column outside NonRoutineCloseColumns, and the family is not one of them."),
        ["Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver"] = ("sprk_parentrightid",
            "A list of lookups that do not decide a row's owner. It writes the owner; when a family move's owner assignment fails it puts back the family that move "
            + "replaced, and a right's family move reaches it only from IpKeyFieldChange.MoveParentAsync, after the comparison."),
    };

    [Fact(DisplayName = "IP right changes: no other type that writes a right names a key field or a base date, outside the reviewed list")]
    public void NoOtherTypeWritesARightsKeyFieldsOrBaseDates()
    {
        using var bff = Bff();
        using var shared = SharedDataverse();
        var found = RightWriters(bff, KeyScan).Concat(RightWriters(shared, KeyScan)).ToDictionary(f => f.Type, f => f.Columns, StringComparer.Ordinal);

        Assert.True(found.ContainsKey(KeyFieldChange) && found.ContainsKey(BaseDateChange), "The scan does not see the two changes: it is looking at the wrong assembly or shape.");
        var problems = found.Where(f => f.Key is not (KeyFieldChange or BaseDateChange) && (!ReviewedKeyWriters.TryGetValue(f.Key, out var reviewed) || reviewed.Columns != f.Value))
            .Select(f => $"{f.Key}: {f.Value}" + (ReviewedKeyWriters.TryGetValue(f.Key, out var reviewed) ? $" (reviewed for: {reviewed.Columns})" : string.Empty)).ToList();
        Assert.True(problems.Count == 0,
            "A type that writes and names sprk_ipright also names one of its key fields or base dates. A stored right's are changed only by IpKeyFieldChange and "
            + "IpBaseDateChange, which compare its stored status first (DEF-40 (c)):\n  " + string.Join("\n  ", problems));

        var stale = ReviewedKeyWriters.Keys.Where(k => !found.ContainsKey(k)).ToList();
        Assert.True(stale.Count == 0, "Stale ReviewedKeyWriters entries: " + string.Join(", ", stale));
    }

    /// <summary>A change that asks the comparison itself: its type, and the methods its writes may sit in (<c>ApplyAsync</c>, or one only it calls).</summary>
    internal sealed record Change(string Type, IReadOnlyList<string> WriteMethods);

    /// <summary>The two changes as shipped. A write anywhere else in the type is refused, so a second route in it must go through <c>ApplyAsync</c>.</summary>
    internal static readonly IReadOnlyList<Change> Changes =
    [
        new(KeyFieldChange, ["ApplyAsync", "MoveParentAsync"]),
        new(BaseDateChange, ["ApplyAsync", "RightUpdate"]),
    ];

    [Fact(DisplayName = "IP right changes: the key-field and base-date changes compare the stored status before every write, and the stage change's check asks it")]
    public void EveryChangeComparesTheStoredStatusBeforeItWrites()
    {
        using var module = Bff();
        var references = References(module);
        var problems = Changes.SelectMany(c => ComparisonProblems(references, c, KeyFieldChange)).ToList();

        var asked = references.Where(r => r.TargetType == KeyFieldChange && r.TargetName == Comparison).Select(r => MethodName(r.Source)).ToList();
        Assert.Equal(["CallerOnRight::CheckRightAsync", "IpBaseDateChange::ApplyAsync", "IpKeyFieldChange::ApplyAsync"], asked.Order(StringComparer.Ordinal));
        Assert.True(problems.Count == 0, "A change of a stored right must compare its status with the application's read before it writes (DEF-40 (c)):\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "IP right changes controls: a new writer of a key field or base date, a write before the comparison, no comparison and a write in another method fire; a reader, another table and the shipped order do not")]
    public void KeyWriterControls()
    {
        using var module = Controls();
        var found = RightWriters(module, KeyScan).Select(f => f.Type).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(FixtureNamespace + nameof(IpKeyUserWriterFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpBaseDateListWriterFixture), found);
        Assert.Contains(FixtureNamespace + nameof(IpKeyInASelectFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpKeyReaderFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpKeyOtherTableFixture), found);

        var references = References(module);
        List<string> Of(string fixture) => ComparisonProblems(references, new Change(FixtureNamespace + fixture, ["ApplyAsync", "StepAsync"]), FixtureNamespace + nameof(IpComparisonFixture));
        Assert.Empty(Of(nameof(IpComparedChangeFixture)));
        Assert.Contains(Of(nameof(IpLateComparisonFixture)), p => p.Contains("before the comparison", StringComparison.Ordinal));
        Assert.Contains(Of(nameof(IpLateStepFixture)), p => p.Contains("before the comparison", StringComparison.Ordinal));
        Assert.Contains(Of(nameof(IpNoComparisonFixture)), p => p.Contains("does not ask", StringComparison.Ordinal));
        Assert.Contains(Of(nameof(IpSecondRouteFixture)), p => p.Contains("writes in OtherAsync", StringComparison.Ordinal));
        Assert.Contains(Of(nameof(IpSecondCallerFixture)), p => p.Contains("is called from OtherAsync", StringComparison.Ordinal));
    }

    /// <summary>What is wrong with one change: a write outside its write methods, a write method called from elsewhere, no comparison in <c>ApplyAsync</c>, or
    /// a write (or a call of a write method) that comes before it. An async method's calls keep their source order in the compiled body.</summary>
    internal static List<string> ComparisonProblems(IReadOnlyList<Reference> references, Change change, string comparer)
    {
        var problems = new List<string>();
        var own = references.Where(r => r.Outer == change.Type).ToList();
        bool IsWrite(Reference r) => IsDataClient(r.TargetType) && IsWriteName(r.TargetName) || r.TargetName == ".ctor" && WriteRequests.Contains(r.TargetType[(r.TargetType.LastIndexOf('.') + 1)..]);
        string Method(Reference r) => MethodName(r.Source)[(MethodName(r.Source).IndexOf("::", StringComparison.Ordinal) + 2)..];

        foreach (var write in own.Where(r => IsWrite(r) && !change.WriteMethods.Contains(Method(r))))
            problems.Add($"{change.Type} writes in {Method(write)} ({write.TargetName}); its writes sit in {string.Join(", ", change.WriteMethods)}");
        foreach (var call in references.Where(r => r.TargetType == change.Type && r.TargetName != "ApplyAsync" && change.WriteMethods.Contains(r.TargetName)
                                                   && !(r.Outer == change.Type && Method(r) == "ApplyAsync")))
            problems.Add($"{change.Type}::{call.TargetName} is called from {Method(call)}; only ApplyAsync may");

        var apply = own.Where(r => Method(r) == "ApplyAsync").ToList();
        var compared = apply.FindIndex(r => r.TargetType == comparer && r.TargetName == Comparison);
        if (compared < 0)
            problems.Add($"{change.Type}::ApplyAsync does not ask {Comparison}");
        foreach (var early in apply.Take(Math.Max(compared, 0)).Where(r => IsWrite(r) || r.TargetType == change.Type && change.WriteMethods.Contains(r.TargetName)))
            problems.Add($"{change.Type}::ApplyAsync reaches a write ({early.TargetName}) before the comparison");
        return problems;
    }

    /// <summary><c>Type::Method</c> of a reference's source, without the namespace, outer types and parameters.</summary>
    internal static string MethodName(string source)
    {
        var name = source[..source.IndexOf('(')];
        return name[(name[..name.IndexOf("::", StringComparison.Ordinal)].LastIndexOfAny(['.', '/']) + 1)..];
    }

    private static IEnumerable<TypeDefinition> Tree(TypeDefinition type) => new[] { type }.Concat(type.NestedTypes.SelectMany(Tree));

    /// <summary>Whether <paramref name="type"/> is a Dataverse client or service (the user's, the application's, the writer's or the SDK's).</summary>
    internal static bool IsDataClient(string type)
    {
        if (type == "Microsoft.PowerPlatform.Dataverse.Client.ServiceClient")
            return true;
        var name = type[(type.LastIndexOfAny(['.', '/']) + 1)..];
        return (name.Contains("Dataverse", StringComparison.Ordinal) || name.Contains("EntityService", StringComparison.Ordinal) || name.Contains("OrganizationService", StringComparison.Ordinal))
               && (name.EndsWith("Service", StringComparison.Ordinal) || name.EndsWith("Client", StringComparison.Ordinal)
                   || name.EndsWith("Impl", StringComparison.Ordinal) || name.EndsWith("Async", StringComparison.Ordinal) || name.EndsWith("Async2", StringComparison.Ordinal));
    }

    /// <summary>Whether a client method writes: every method that is not plainly a read or a property (fail closed on a new verb).</summary>
    internal static bool IsWriteName(string method) =>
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

/// <summary>MUST FIRE unless reviewed: a second route in the type asks the check.</summary>
internal static class IpStageChangeSecondRouteFixture
{
    internal static async Task ApplyAsync(IDataverseUserClient user, IGenericEntityService entities, CancellationToken ct)
    {
        var write = IpStageChangeShippedFixture.Write.CheckLookups(await IpStageChangeShippedFixture.Right.CheckRightAsync(user, ct));
        await CloseNonRoutineAsync(write);
        await WriteStageAsync(write, entities, ct);
    }

    internal static Task OtherAsync(IDataverseUserClient user, CancellationToken ct) => IpStageChangeShippedFixture.Right.CheckRightAsync(user, ct);

    private static Task WriteStageAsync(IpStageChangeShippedFixture.Write write, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_x", Guid.Empty, write.ToString()!, [], ct);

    private static Task CloseNonRoutineAsync(IpStageChangeShippedFixture.Write write) => Task.FromResult(write);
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

/// <summary>MUST FIRE: a right's lifecycle written with the SDK's own client.</summary>
internal static class IpStatusSdkClientFixture
{
    internal static Task Set(Microsoft.PowerPlatform.Dataverse.Client.ServiceClient client, Guid id, CancellationToken ct) =>
        client.UpdateAsync(new Microsoft.Xrm.Sdk.Entity("sprk_ipright", id) { ["sprk_lifecycle"] = 1 }, ct);
}

/// <summary>MUST NOT FIRE: the SDK's own client reading a right's status.</summary>
internal static class IpStatusSdkClientReaderFixture
{
    internal static Task Read(Microsoft.PowerPlatform.Dataverse.Client.ServiceClient client, Guid id, CancellationToken ct) =>
        client.RetrieveAsync("sprk_ipright", id, new Microsoft.Xrm.Sdk.Query.ColumnSet("sprk_lifecycle"), ct);
}

/// <summary>MUST FIRE: a right's stage named inside a JSON literal.</summary>
internal static class IpStatusInALongerStringFixture
{
    internal static Task Move(IDataverseUserClient user, Guid id, CancellationToken ct) =>
        user.PatchAsync($"sprk_iprights({id:D})", "{\"sprk_name\":\"x\",\"sprk_StageId@odata.bind\":null}", ct);
}

/// <summary>MUST NOT FIRE: a longer name that holds a status column's, and a read's lookup value name.</summary>
internal static class IpStatusPartOfALongerNameFixture
{
    internal static Task Write(IDataverseUserClient user, Guid id, CancellationToken ct) =>
        user.PatchAsync($"sprk_iprights({id:D})?$select=_sprk_stageid_value,sprk_lifecyclenote", "{\"sprk_name\":\"x\"}", ct);
}

/// <summary>MUST FIRE: a right's writer that names a key field inside a <c>$select</c>.</summary>
internal static class IpKeyInASelectFixture
{
    internal static Task Write(IDataverseUserClient user, Guid id, CancellationToken ct) =>
        user.PatchAsync($"sprk_iprights({id:D})?$select=sprk_name,sprk_applicationnumber", "{\"sprk_name\":\"x\"}", ct);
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

/// <summary>MUST FIRE: a right's office changed as the user, outside the key-field change.</summary>
internal static class IpKeyUserWriterFixture
{
    internal static Task Move(IDataverseUserClient user, Guid id, Guid office, CancellationToken ct) =>
        user.PatchAsync($"sprk_iprights({id:D})", new System.Text.Json.Nodes.JsonObject { ["sprk_OfficeId@odata.bind"] = $"/sprk_countryregion_refs({office:D})" }.ToJsonString(), ct);
}

/// <summary>MUST FIRE: a right's base dates cleared through the shared list, outside the base-date change.</summary>
internal static class IpBaseDateListWriterFixture
{
    internal static Task Clear(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipright", id, IpBaseDateRule.BaseDateColumns.ToDictionary(c => c, _ => (object)DBNull.Value), ct);
}

/// <summary>MUST NOT FIRE: a reader of a right's key fields.</summary>
internal static class IpKeyReaderFixture
{
    internal static Task Read(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.RetrieveAsync("sprk_ipright", id, ["sprk_officeid", "sprk_filingtypeid"], ct);
}

/// <summary>MUST NOT FIRE: the same column name on another table.</summary>
internal static class IpKeyOtherTableFixture
{
    internal static Task Seed(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipfilingtype_ref", id, new Dictionary<string, object> { ["sprk_officeid"] = id }, ct);
}

/// <summary>Stands in for the shared comparison.</summary>
internal static class IpComparisonFixture
{
    internal static Task<bool> StoredStatusRefusalAsync(CancellationToken ct) => Task.FromResult(ct.IsCancellationRequested);
}

/// <summary>MUST NOT FIRE: the comparison, then a write and a step that writes.</summary>
internal static class IpComparedChangeFixture
{
    internal static async Task ApplyAsync(IGenericEntityService entities, CancellationToken ct)
    {
        await entities.RetrieveAsync("sprk_x", Guid.Empty, ["sprk_name"], ct);
        if (await IpComparisonFixture.StoredStatusRefusalAsync(ct))
            return;
        await StepAsync(entities, ct);
        await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
    }

    private static async Task StepAsync(IGenericEntityService entities, CancellationToken ct) => await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
}

/// <summary>MUST FIRE: the write comes first.</summary>
internal static class IpLateComparisonFixture
{
    internal static async Task ApplyAsync(IGenericEntityService entities, CancellationToken ct)
    {
        await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
        await IpComparisonFixture.StoredStatusRefusalAsync(ct);
    }
}

/// <summary>MUST FIRE: a step that writes comes first.</summary>
internal static class IpLateStepFixture
{
    internal static async Task ApplyAsync(IGenericEntityService entities, CancellationToken ct)
    {
        await StepAsync(entities, ct);
        await IpComparisonFixture.StoredStatusRefusalAsync(ct);
    }

    private static async Task StepAsync(IGenericEntityService entities, CancellationToken ct) => await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
}

/// <summary>MUST FIRE: no comparison.</summary>
internal static class IpNoComparisonFixture
{
    internal static async Task ApplyAsync(IGenericEntityService entities, CancellationToken ct) => await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
}

/// <summary>MUST FIRE: a second route in the same type writes on its own.</summary>
internal static class IpSecondRouteFixture
{
    internal static async Task ApplyAsync(IGenericEntityService entities, CancellationToken ct)
    {
        await IpComparisonFixture.StoredStatusRefusalAsync(ct);
        await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
    }

    internal static async Task OtherAsync(IGenericEntityService entities, CancellationToken ct) => await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
}

/// <summary>MUST FIRE: a second route in the same type reaches the writing step.</summary>
internal static class IpSecondCallerFixture
{
    internal static async Task ApplyAsync(IGenericEntityService entities, CancellationToken ct)
    {
        await IpComparisonFixture.StoredStatusRefusalAsync(ct);
        await StepAsync(entities, ct);
    }

    internal static async Task OtherAsync(IGenericEntityService entities, CancellationToken ct) => await StepAsync(entities, ct);

    private static async Task StepAsync(IGenericEntityService entities, CancellationToken ct) => await entities.UpdateAsync("sprk_x", Guid.Empty, [], ct);
}
