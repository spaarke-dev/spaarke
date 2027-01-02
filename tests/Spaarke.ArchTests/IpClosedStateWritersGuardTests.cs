using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: the exact list of what sets or clears the closed state of an IP right. Each change of a stored right goes through the Decision Record
/// writer, with its record; a create can leave a right closed in one way only, the landed row of an import.
/// <list type="number">
/// <item><b>A stored right.</b> <see cref="Writers"/>: the non-routine close, the reinstatement, and the routine close and the reopening of the stage route.
/// Every reference to a commit of an IP right (<c>DecisionRecordWriter.CommitIp*</c>) is one of them, and the status columns they send are built
/// (<c>IpStageChange.StatusFields</c>) in the two methods that decide a move. The application's own stage write refuses such a change before it writes
/// (<c>IpStageChangeTests.ClosedState.cs</c>).</item>
/// <item><b>The closed reason.</b> No type that writes and names a right names its closed reason outside <see cref="ClosedReasonNamers"/>.</item>
/// <item><b>A create.</b> The create route refuses a closed reason, and a closing stage without one is refused, so it creates no closed right; the family
/// wizard names no closed reason; the import lands one under the <c>Migration</c> principal only, which one method makes.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls.
/// </summary>
/// <remarks>
/// <para><b>Maintenance.</b> A new way to close or reopen a right is refused on purpose: send it through one of the commits listed here, or have uac-r2 review
/// it and add it with its record. The full signatures of the four commits and of their callers are pinned in
/// <see cref="IpCloseWriterCallSiteGuardTests"/>.</para>
/// <para><b>Not covered.</b> Reflection, a column name built at run time, and a raw HTTP write, as in <see cref="IpStageChangeAppWriteGuardTests"/>.</para>
/// </remarks>
public sealed class IpClosedStateWritersGuardTests
{
    /// <summary>Each commit that sets or clears the closed state of a stored right, and the one method that calls it.</summary>
    private static readonly IReadOnlyList<(MemberSig Commit, MemberSig Caller)> Writers =
    [
        (CommitIpClose, CloseNonRoutine),
        (CommitIpReinstate, CommitReinstatement),
        (CommitIpRightClosed, WriteClosedState),
        (CommitIpRightReopened, WriteClosedState),
    ];

    /// <summary>The builder of a right's status columns, and the two methods that decide a move.</summary>
    private static readonly MemberSig StatusFields = Sig(StageChange, "StatusFields",
        "Sprk.Bff.Api.Services.Ip.IpStatusRules/IpStage", "Sprk.Bff.Api.Services.Ip.IpStatusRules/IpClosedReason", "Sprk.Bff.Api.Services.Ip.IpStatusRules/Derived");

    private static readonly IReadOnlySet<MemberSig> StatusFieldsCallers =
        new HashSet<MemberSig> { IpCreatingActionWriterGuardTests.StageChangeApply, WriteReinstatement };

    /// <summary>The types that write, name the right and name its closed reason, each with what it does with it.</summary>
    private static readonly IReadOnlyDictionary<string, string> ClosedReasonNamers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [StageChange] = "Builds the columns of every change of a right's stage; a change into, out of or within Closed is sent by the Decision Record writer only.",
        [RecordsWriter] = "Sends them in the transactions of Writers, and refuses any other column.",
        ["Sprk.Bff.Api.Services.Ip.IpKeyFieldChange"] = "Reads the stored status for the rules; its change admits key fields only.",
        ["Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter"] = "Reads whether the right is closed; writes the renewal row and the standing instruction.",
    };

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition SharedDataverse() => ModuleDefinition.ReadModule(typeof(DataverseServiceClientImpl).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpClosedStateWriterControl).Assembly.Location);

    // ── A stored right ──

    /// <summary>"Caller -&gt; commit" of every reference to a commit of an IP right, whatever its name after <c>CommitIp</c>.</summary>
    private static List<string> CommitCalls(IEnumerable<Reference> references) =>
        [.. references.Where(r => r.TargetType == RecordsWriter && r.TargetName.StartsWith("CommitIp", StringComparison.Ordinal))
            .Select(r => $"{r.Source} -> {r.Target}").Distinct().Order(StringComparer.Ordinal)];

    private static List<string> Listed => [.. Writers.Select(w => $"{w.Caller} -> {w.Commit}").Order(StringComparer.Ordinal)];

    [Fact(DisplayName = "Closed state: exactly the listed changes of a stored right commit through the Decision Record writer, and two methods build its status columns")]
    public void OnlyTheListedChangesCommit()
    {
        using var module = Bff();
        var references = References(module);

        Assert.Equal(Listed, CommitCalls(references));
        Assert.Empty(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, StatusFields, StatusFieldsCallers, module));
        Assert.Empty(DeclarationProblems(module, StatusFields, "pinned target"));
    }

    [Fact(DisplayName = "Closed state control (must fire): another caller of a commit, and another builder of the status columns")]
    public void AnotherCaller_Fires()
    {
        using var module = Controls();
        var references = References(module).Where(r => r.Outer == typeof(IpClosedStateWriterControl).FullName).ToList();

        var unlisted = CommitCalls(references).Except(Listed).ToList();
        Assert.Contains(unlisted, c => c.Contains(nameof(IpClosedStateWriterControl.Closes), StringComparison.Ordinal));
        Assert.Contains(unlisted, c => c.Contains(nameof(IpClosedStateWriterControl.ReopensInALambda), StringComparison.Ordinal));
        Assert.Contains(IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, StatusFields, StatusFieldsCallers),
            p => p.Contains(nameof(IpClosedStateWriterControl.BuildsTheColumns), StringComparison.Ordinal));
    }

    // ── The closed reason ──

    private static readonly IpStageChangeAppWriteGuardTests.ColumnScan ClosedReasonScan = new(
        IpStageChangeAppWriteGuardTests.WholeName(["sprk_closedreasonid"]),
        new HashSet<string>(StringComparer.Ordinal) { "StageChangeColumns", "NonRoutineCloseColumns" },
        new HashSet<string>(StringComparer.Ordinal) { "IpStageChange" });

    private static IEnumerable<string> NamersOfTheClosedReason(ModuleDefinition module) =>
        IpStageChangeAppWriteGuardTests.RightWriters(module, ClosedReasonScan).Select(f => f.Type);

    [Fact(DisplayName = "Closed state: exactly the listed types write a right and name its closed reason; a writer of it elsewhere fires, a reader does not (controls)")]
    public void OnlyTheListedTypesNameTheClosedReason()
    {
        using var bff = Bff();
        using var shared = SharedDataverse();
        using var controls = Controls();

        Assert.Equal(ClosedReasonNamers.Keys.Order(StringComparer.Ordinal),
            NamersOfTheClosedReason(bff).Concat(NamersOfTheClosedReason(shared)).Order(StringComparer.Ordinal));

        var found = NamersOfTheClosedReason(controls).ToList();
        Assert.Contains(typeof(IpClosedReasonWriterControl).FullName!, found);
        Assert.DoesNotContain(typeof(IpClosedReasonReaderControl).FullName!, found);
    }

    // ── A create ──

    [Theory(DisplayName = "Closed state: the create route refuses a closed reason, however the column is written")]
    [InlineData("sprk_closedreasonid")]
    [InlineData("sprk_ClosedReasonId@odata.bind")]
    [InlineData("SPRK_CLOSEDREASONID")]
    public void TheCreateRouteRefusesAClosedReason(string column)
    {
        Assert.NotNull(RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", [column]));
        Assert.Null(RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_stageid"]));
    }

    private static readonly Regex Wizard = new(@"^Sprk\.Bff\.Api\.Services\.Ip\.Ip(Family)?Wizard", RegexOptions.CultureInvariant);

    /// <summary>"Method: the text" of each text of <paramref name="types"/> that names the closed reason.</summary>
    private static List<string> ClosedReasonTexts(IEnumerable<TypeDefinition> types) =>
        [.. types.SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions.Select(i => (Method: m.FullName, Text: i.Operand as string)))
            .Where(x => x.Text?.Contains("closedreasonid", StringComparison.OrdinalIgnoreCase) == true).Select(x => $"{x.Method}: {x.Text}").Distinct()];

    private static IEnumerable<TypeDefinition> WithNested(TypeDefinition type) => type.NestedTypes.SelectMany(WithNested).Prepend(type);

    [Fact(DisplayName = "Closed state: the family wizard names no closed reason, which a closing stage needs; a type that does fires (control)")]
    public void TheWizardCreatesNoClosedRight()
    {
        using var module = Bff();
        var wizard = module.Types.Where(t => Wizard.IsMatch(t.FullName)).SelectMany(WithNested).ToList();

        Assert.Contains(wizard, t => t.Name == "IpWizardMemberWriter"); // the scan sees the member's create
        Assert.Empty(ClosedReasonTexts(wizard));

        using var controls = Controls();
        Assert.Single(ClosedReasonTexts(WithNested(controls.GetType(typeof(IpClosedReasonWriterControl).FullName))));
    }

    [Fact(DisplayName = "Closed state: one method makes the import's principal, under which a right may land closed; another fires (control)")]
    public void OnlyTheBulkWriterActsAsTheImport()
    {
        const string import = "Spaarke.Dataverse.Invariants.InvariantPrincipal/Migration";
        static List<string> Makers(ModuleDefinition module) =>
            [.. References(module).Where(r => r.TargetType == import && r.TargetName == ".ctor" && !r.Source.StartsWith(import, StringComparison.Ordinal))
                .Select(r => r.Outer).Distinct()];

        using var bff = Bff();
        using var shared = SharedDataverse();
        using var controls = Controls();

        Assert.Empty(Makers(bff));
        Assert.Equal(["Spaarke.Dataverse.Bulk.BulkRecordWriter"], Makers(shared));
        Assert.Contains(typeof(IpClosedStateWriterControl).FullName!, Makers(controls));
    }

    // ── The two codes ──

    private const string Catalog = "Sprk.Bff.Api.Services.Signals.Actions.DecisionActionCatalog";

    /// <summary>The list of the codes' set, its lookup, and who may use each: the entry that refuses a code from a person or a tool, and the build's own check.</summary>
    private static readonly IReadOnlyList<(MemberSig Target, IReadOnlySet<MemberSig> Callers)> CodeUses =
    [
        (Sig(Catalog, "get_IpRightStateActions"), new HashSet<MemberSig>()),
        (Sig(Catalog, "TryGetIpRightState", "System.String", "Sprk.Bff.Api.Services.Signals.Actions.DecisionActionDefinition&"), new HashSet<MemberSig>
        {
            Sig(RecordsWriter, "ValidateGate", "Sprk.Bff.Api.Services.Signals.GateDecisionRecordRequest"),
            Sig(RecordsWriter, "ValidateIpRightState", "Sprk.Bff.Api.Services.Signals.IpRightStateDecisionRequest"),
        }),
    ];

    [Fact(DisplayName = "Closed state: only the refusing entry and the build of the record look the two codes up; another fires (control)")]
    public void OnlyTheListedEntriesLookTheCodesUp()
    {
        using var module = Bff();
        var references = References(module);
        Assert.Empty(CodeUses.SelectMany(u => IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(references, u.Target, u.Callers, module)
            .Concat(DeclarationProblems(module, u.Target, "pinned target"))));

        using var controls = Controls();
        var own = References(controls).Where(r => r.Outer == typeof(IpClosedStateWriterControl).FullName).ToList();
        var problems = string.Join("\n", CodeUses.SelectMany(u => IpFamilyWizardDecisionCallSiteGuardTests.CallerProblems(own, u.Target, u.Callers)));
        Assert.Contains(nameof(IpClosedStateWriterControl.ListsTheCodes), problems);
        Assert.Contains(nameof(IpClosedStateWriterControl.LooksACodeUp), problems);
    }
}

/// <summary>MUST FIRE: each method does what only a listed one may. Never run.</summary>
internal static class IpClosedStateWriterControl
{
    internal static Task Closes(
        Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records, Sprk.Bff.Api.Services.Signals.IpRightStateDecisionRecord record,
        Microsoft.Xrm.Sdk.Messages.UpdateRequest update) => records.CommitIpRightClosedAsync(record, update, CancellationToken.None);

    internal static Func<Task> ReopensInALambda(
        Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records, Sprk.Bff.Api.Services.Signals.IpRightStateDecisionRecord record,
        Microsoft.Xrm.Sdk.Messages.UpdateRequest update) => () => records.CommitIpRightReopenedAsync(record, update, CancellationToken.None);

    internal static object BuildsTheColumns() => Sprk.Bff.Api.Services.Ip.IpStageChange.StatusFields(null!, null, null!);

    internal static object ActsAsTheImport() => new Spaarke.Dataverse.Invariants.InvariantPrincipal.Migration("import", Guid.Empty, Guid.Empty, null);

    internal static string ListsTheCodes() => DecisionActionCatalog.IpRightStateActions[0].Code;

    internal static bool LooksACodeUp(string code) => DecisionActionCatalog.TryGetIpRightState(code, out _);
}

/// <summary>MUST FIRE: a right's closed reason written as the application.</summary>
internal static class IpClosedReasonWriterControl
{
    internal static Task Set(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipright", id, new Dictionary<string, object> { ["sprk_closedreasonid"] = Guid.Empty }, ct);
}

/// <summary>Must not fire: a read of a right's closed reason.</summary>
internal static class IpClosedReasonReaderControl
{
    internal static Task Read(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.RetrieveAsync("sprk_ipright", id, ["sprk_closedreasonid"], ct);
}
