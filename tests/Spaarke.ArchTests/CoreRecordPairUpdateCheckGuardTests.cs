using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The core record pair (<c>sprk_corerecordtype</c> + <c>sprk_corerecordid</c>) of a Signal and a Decision Record is fixed after
/// create on BFF update paths (<c>RecordTableRule.FixedAfterCreateColumns</c>). Every BFF method that sends an update payload
/// through a generic update API must therefore ask <see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/>, or be listed
/// below with a one-line reason it cannot carry the pair (its table or its columns are fixed).
/// </summary>
/// <remarks>
/// <para><b>Generic update APIs</b>: <see cref="IFieldMappingDataverseService.UpdateRecordFieldsAsync"/> and its update-only
/// counterpart <c>UpdateExistingRecordFieldsAsync</c> (the field-dictionary update of the Update Record node, a playbook's
/// output mapping and the field-mapping push, which write update-only) and
/// <see cref="IDataverseUserClient.PatchAsync(string, string, CancellationToken)"/> with its row-version overload (the caller's
/// own PATCH, which the chat update tool sends). A call through the interface or through a type that implements it counts.</para>
/// <para><b>Why IL.</b> <see cref="IlCallScan"/> reads the compiled method references, so the receiver's TYPE decides (a Graph
/// SDK <c>PatchAsync</c> is not this API) and a comment, a string or a <c>nameof</c> is not a call. <b>Per source method</b>:
/// a lambda, a local function or an async state machine is attributed to the member it is written in (the
/// <c>&lt;Member&gt;</c> prefix the compiler gives it), so the check and the write must be in the same member; a check in a
/// caller does not cover a helper that writes, which is listed instead. Overloads of one name are one entry. Types that
/// implement a scanned API are the API itself and are not callers.</para>
/// <para><b>Not covered</b>: an update sent through another API (<c>IGenericEntityService.UpdateAsync</c>, a hand-written
/// <c>HttpClient</c> PATCH) and a method chosen at run time (<see cref="IlCallScan"/> remarks). Enforced by: this guard (ArchTests in CI and the Stop hook) and the behaviour tests
/// (<c>CoreRecordPairUpdateWriterTests</c>, <c>SecureChildOwnershipAiToolTests.CoreRecordPairUpdate</c>).</para>
/// <para><b>Closed list, no baseline</b>: a listed method that no longer calls a scanned API, or now asks the check, fails the
/// test, so the list only shrinks. <b>Controls</b>: <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector over
/// the <c>CoreRecordPairUpdateControl*</c> fixtures below.</para>
/// </remarks>
public class CoreRecordPairUpdateCheckGuardTests
{
    /// <summary>The closed list: methods that send an update through a scanned API without the check, each with its reason.</summary>
    private static readonly IReadOnlyList<(Type Type, string Method, string Reason)> FixedPayloadWriters = new[]
    {
        // A helper whose only caller asks the check first.
        (typeof(Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler), "PatchAsync",
            "Private write helper of UpdateAsync (through WriteAsync / UpdateWithOptimisticConcurrencyAsync), which asks the check first."),
        (typeof(Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite), "PatchEventOnVersionAsync",
            "rules-engine task 405ag: private write helper of RefileAsync, which asks the check first; it writes a sprk_event only."),

        // A helper whose callers ask the check first, on tables that hold no core record pair.
        (typeof(Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyCoreRecordGuard), "UpdateExistingAsync",
            "Writes a sprk_invoice or sprk_billingevent only (IsUpdateOnlyTarget); its callers' members ask the check first."),
        (typeof(Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite), "PatchAsCallerAsync",
            "#2799: the OBO write of ChildRecordEndpoints.UpdateAsync, RecordUpdateService.ApplyAsync (the chat update tool, task 041) and OwnedChildWrite.RefileAsync, " +
            "which ask the check first; it is itself a recognised generic update (IsGenericUpdate), so they stay seen."),

        // Fixed tables: none carries the core record pair.
        (typeof(Sprk.Bff.Api.Services.Finance.FinanceRollupService), "WriteRollupAsync",
            "Writes a matter's or project's finance rollup columns; a fixed column set."),
        (typeof(Sprk.Bff.Api.Services.Finance.InvoiceTotalsService), "RecalculateAsync",
            "Writes an adjustment sprk_billingevent's sprk_amount only; a fixed column set."),
        (typeof(Sprk.Bff.Api.Services.ScorecardCalculatorService), "UpdateEntityGradesAsync",
            "Writes a matter's or project's six grade columns; a fixed column set."),
        (typeof(Sprk.Bff.Api.Services.Dataverse.ProjectMatterFiling), "FileAsync",
            "Writes a sprk_project's regarding pair only."),
        (typeof(Sprk.Bff.Api.Api.Events.EventDueAssigneeWrite), "ApplyAsync",
            "Writes a sprk_event's due date and assignee columns; a fixed column set."),
        (typeof(Sprk.Bff.Api.Api.Reporting.ReportingEndpoints), "UpdateReport",
            "Writes a sprk_report row's own columns; a fixed table."),
        (typeof(Sprk.Bff.Api.Services.Ontology.OntologyAdminAuthoringService), "SavePolicyAsync",
            "Writes a sprk_policy's current-version pointer; a fixed column set."),
        (typeof(Sprk.Bff.Api.Services.Ontology.OntologyAdminAuthoringService), "StampAndMoveAsync",
            "Writes a sprk_policy's pointer and scope; a fixed column set."),
        (typeof(Sprk.Bff.Api.Services.Ontology.OntologyAdminAuthoringService), "StampInForceToAsync",
            "Writes a sprk_policyversion's sprk_inforceto only."),
        (typeof(Sprk.Bff.Api.Services.Ontology.OntologyAdminClassificationService), "PatchAsync",
            "Writes a sprk_triagecategory row; a fixed table."),
        (typeof(Sprk.Bff.Api.Services.Ontology.OntologyAdminRulesService), "WriteAsync",
            "Writes a sprk_policy row; a fixed table."),
        (typeof(Sprk.Bff.Api.Services.Signals.Actions.ExtendResponseDateExecutor), "WriteAsync",
            "Writes a sprk_workassignment's sprk_responseduedate only."),
        (typeof(Sprk.Bff.Api.Services.Signals.Actions.RecordTheResponseExecutor), "WriteAsync",
            "Writes a sprk_workassignment's sprk_respondedon and sprk_responseoutcome only."),
        (typeof(Sprk.Bff.Api.Services.Signals.Actions.ReviseBudgetExecutor), "ExecuteAsync",
            "Writes a sprk_budget's sprk_totalbudget only."),
        (typeof(Sprk.Bff.Api.Services.Signals.Actions.InquiryDispositionService), "CompleteTodoAsync",
            "Writes a sprk_todo's completion columns; a fixed column set."),
        (typeof(Sprk.Bff.Api.Services.Signals.Actions.InquiryDispositionService), "ConfirmSuggestedAssociationAsync",
            "Writes a sprk_communication's association columns; a fixed column set."),
        (typeof(Sprk.Bff.Api.Services.Signals.Actions.InquiryDispositionService), "RecordDispositionAsync",
            "Writes a sprk_servicerequest's disposition columns; a fixed column set."),

        // The typed writer of fixed-after-create columns (spaarke-ip-module-r1 task 021; owner 2026-12-08, E1).
        (typeof(Sprk.Bff.Api.Services.Ip.IpKeyFieldChange), "ApplyAsync",
            "The ONE typed change of an IP right's or family's key fields, which every generic update refuses: a closed column set " +
            "(ParseChange refuses any other column), written as the caller after the IP checks, or, with another parent, filing type or filing date, by the application after " +
            "the caller's rights were asked (IpKeyFieldChange.ApplicationColumns), version-conditional. Not a generic update."),
        (typeof(Sprk.Bff.Api.Services.Ip.IpPartyChange), "ApplyAsync",
            "spaarke-ip-module-r1 task 035 (DEF-6; owner E1): the ONE typed change of an inventor link's or ownership row's rule columns (order, " +
            "share, owner, period), which every generic update refuses (RecordTableRule.FixedAfterCreateColumns); a closed column set " +
            "(ParseChange refuses any other column and every target column), written as the caller after IpPartyRules.CheckAsync on the row as " +
            "it will be, version-conditional. Not a generic update."),
        (typeof(Sprk.Bff.Api.Services.Ip.IpKeyFieldChange), "MoveFamilyAsync",
            "Task 030: the same typed change's family move, the caller's write run inside the ONE reparent; the body is the one " +
            "ApplyAsync built (its closed key-field set plus the family stamp). Not a generic update."),
        (typeof(Sprk.Bff.Api.Services.Ip.IpAdminService), "ChangeFilingTypeAsync",
            "spaarke-ip-module-r1 task 027: updates a sprk_ipfilingtype_ref row's three firm columns only (ParseFilingTypeChange refuses any other " +
            "column as ip_reference_row_protected before any read), as the application for an IP administrator (IpFilingTypeAdministratorWriteGuardTests), version-conditional. A reference row, not a core record pair."),
        (typeof(Sprk.Bff.Api.Services.Ip.IpAdminService), "RenumberAsync",
            "spaarke-ip-module-r1 task 027: the ONE audited writer of a family's or right's reference number, key copy and alias, the columns every " +
            "generic update refuses; a fixed three-column body, as the caller, version-conditional. Not a generic update."),

        // A create, not an update.
        (typeof(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService), "CreateAsync",
            "The unified create (a fresh id): a create takes the pair; the fixed-after-create rule is update-only."),
    };

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    [Fact(DisplayName = "Core record pair: every BFF method that sends a generic update asks RefuseFixedAfterCreateColumns, or is listed")]
    public void EveryGenericUpdateWriter_AsksTheFixedAfterCreateCheck_OrIsListed()
    {
        var methods = Classify(BffTypes.Value);

        var problems = new List<string>();
        foreach (var ((type, method), asks) in methods.OrderBy(m => $"{m.Key.Type.FullName}.{m.Key.Method}", StringComparer.Ordinal))
        {
            var listed = FixedPayloadWriters.Any(a => a.Type == type && string.Equals(a.Method, method, StringComparison.Ordinal));
            if (!asks && !listed)
                problems.Add($"{type.FullName}.{method}: sends a generic update without asking RecordTableRules.RefuseFixedAfterCreateColumns");
            if (asks && listed)
                problems.Add($"STALE entry {type.FullName}.{method}: it now asks the check; remove it from the list.");
        }

        foreach (var (type, method, _) in FixedPayloadWriters)
        {
            if (!methods.ContainsKey((type, method)))
                problems.Add($"STALE entry {type.FullName}.{method}: it no longer sends a generic update; remove it from the list.");
        }

        // Non-vacuity: the update paths that ask the check in the member that writes are seen, with the check.
        foreach (var (type, method) in new[]
                 {
                     (typeof(Sprk.Bff.Api.Services.Records.RecordUpdateService), "ApplyAsync"),
                     (typeof(Sprk.Bff.Api.Services.Ai.Nodes.UpdateRecordActionCore), "UpdateAsync"),
                     (typeof(Sprk.Bff.Api.Api.FieldMappings.FieldMappingEndpoints), "ApplyMappingsToChildRecordsAsync"),
                     (typeof(Sprk.Bff.Api.Api.ChildRecordEndpoints), "UpdateAsync"),
                     (typeof(Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite), "RefileAsync"),
                     (typeof(Sprk.Bff.Api.Services.Ai.TopicRegistryWorkProductPersister), "PersistAsync"),
                 })
        {
            if (!methods.TryGetValue((type, method), out var asks) || !asks)
                problems.Add($"{type.FullName}.{method}: expected to be seen sending a generic update and asking the check; the scan lost its signal.");
        }

        // Non-vacuity: the output mapping's DataverseUpdateHandler.UpdateAsync writes through its listed PatchAsync helper, so it
        // is no writer here; it must still reference the check.
        var askers = Askers(BffTypes.Value);
        foreach (var (type, method) in new[] { (typeof(Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler), "UpdateAsync") })
        {
            if (!askers.Contains((type, method)))
                problems.Add($"{type.FullName}.{method}: expected to reference RecordTableRules.RefuseFixedAfterCreateColumns; the scan lost its signal.");
        }

        Assert.True(problems.Count == 0,
            "The core record pair of a Signal and a Decision Record is fixed after create on BFF update paths. A method that sends a "
            + "generic update (IFieldMappingDataverseService.UpdateRecordFieldsAsync or UpdateExistingRecordFieldsAsync, IDataverseUserClient.PatchAsync) asks "
            + "RecordTableRules.RefuseFixedAfterCreateColumns before it writes, or is listed in FixedPayloadWriters with the reason "
            + "its table or columns are fixed:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Core record pair guard control: an update without the check is found (direct, lambda, other member); with it, or another API, is not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fixtures = new[]
        {
            typeof(CoreRecordPairUpdateControlFieldsWithoutCheck), typeof(CoreRecordPairUpdateControlPatchInLambdaWithoutCheck),
            typeof(CoreRecordPairUpdateControlCheckInAnotherMember), typeof(CoreRecordPairUpdateControlCheckThenLocalFunctionWrite),
            typeof(CoreRecordPairUpdateControlNameOnly), typeof(CoreRecordPairUpdateControlOtherPatchApi),
            typeof(CoreRecordPairUpdateControlUpdateExistingWithoutCheck),
        };
        var methods = Classify(fixtures.SelectMany(IlCallScan.WithNested));

        // Must fire: the writers that do not ask, including a lambda's write and a check that sits in another member.
        Assert.Equal(
            new[]
            {
                $"{nameof(CoreRecordPairUpdateControlCheckInAnotherMember)}.Write",
                $"{nameof(CoreRecordPairUpdateControlFieldsWithoutCheck)}.Write",
                $"{nameof(CoreRecordPairUpdateControlPatchInLambdaWithoutCheck)}.Write",
                $"{nameof(CoreRecordPairUpdateControlUpdateExistingWithoutCheck)}.Write",
            },
            methods.Where(m => !m.Value).Select(m => $"{m.Key.Type.Name}.{m.Key.Method}").Order(StringComparer.Ordinal).ToArray());

        // Must not fire: the check then a write in a local function, as UpdateRecordActionCore does.
        Assert.Equal(
            new[] { $"{nameof(CoreRecordPairUpdateControlCheckThenLocalFunctionWrite)}.Write" },
            methods.Where(m => m.Value).Select(m => $"{m.Key.Type.Name}.{m.Key.Method}").ToArray());

        // Not a writer at all: a nameof of the API and another type's PatchAsync.
        Assert.DoesNotContain(methods.Keys, k => k.Type == typeof(CoreRecordPairUpdateControlNameOnly));
        Assert.DoesNotContain(methods.Keys, k => k.Type == typeof(CoreRecordPairUpdateControlOtherPatchApi));
    }

    /// <summary>
    /// uac-r2 review of task 035: <see cref="Sprk.Bff.Api.Services.Ip.IpPartyChange"/>.ApplyAsync is listed above as a writer that needs no
    /// check because its columns are a closed set every generic update refuses. This proves that list on ACTUAL columns, not only the
    /// detector: the registry refuses a real party rule column of each table (must fire), every column the typed change writes is one of
    /// them (so the typed change is the only writer), and a column left editable is not refused (must not fire).
    /// </summary>
    [Fact(DisplayName = "Core record pair guard control (IP party rows): an actual party rule column of each table is refused to a generic update (must fire); an editable one is not (must not fire)")]
    public void IpPartyLock_MustFireOnActualPartyColumns_AndMustNotFireOnAnEditableOne()
    {
        var mustFire = new[]
        {
            ("sprk_ipinventorlink", "sprk_sortorder"), ("sprk_ipinventorlink", "sprk_sharepercent"),
            ("sprk_ipinventorlink", "sprk_inheritedfromfamily"),
            ("sprk_ipownership", "sprk_fromdate"), ("sprk_ipownership", "sprk_todate"), ("sprk_ipownership", "sprk_sharepercent"),
            ("sprk_ipownership", "sprk_organizationid"), ("sprk_ipownership", "sprk_inheritedfromfamily"),
        };
        foreach (var (table, column) in mustFire)
        {
            Assert.True(RecordTableRules.RefuseFixedAfterCreateColumns(table, [column]) is not null,
                $"{table}.{column} must be refused to a generic update (RecordTableRule.FixedAfterCreateColumns); only IpPartyChange may write it.");
        }

        foreach (var table in Sprk.Bff.Api.Services.Ip.IpPartyChange.Tables)
        {
            foreach (var column in Sprk.Bff.Api.Services.Ip.IpPartyChange.ChangeableColumns(table))
            {
                Assert.True(RecordTableRules.RefuseFixedAfterCreateColumns(table, [column]) is not null,
                    $"{table}.{column} is written by IpPartyChange but a generic update may write it too: the typed change is not the only writer.");
            }
        }

        // Must not fire: the as-filed details and the remuneration facts stay editable through the generic update.
        foreach (var (table, column) in new[]
                 {
                     ("sprk_ipinventorlink", "sprk_asfiledname"), ("sprk_ipinventorlink", "sprk_remunerationnotes"),
                     ("sprk_ipownership", "sprk_recordedatofficedate"),
                 })
        {
            Assert.True(RecordTableRules.RefuseFixedAfterCreateColumns(table, [column]) is null,
                $"{table}.{column} stays editable through the generic update (the edit marks the row local); it must not be locked.");
        }
    }

    /// <summary>The member a compiled body was written in: a lambda, local function or state machine maps to its <c>&lt;Member&gt;</c>.</summary>
    private static readonly Regex GeneratedName = new(@"^<+([^<>]+)>", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string SourceMember(Type caller, MethodBase callerMethod)
    {
        // The source method's name, the body's own name, then the types it is nested in (inner to outer): the first generated
        // name ("<Member>b__0", "<Member>g__Local|1_0", "<<Member>b__0>d", "<Member>d__3") names the member it was written in.
        var source = IlCallScan.SourceMethod(caller, callerMethod);
        var names = new List<string>();
        if (source is not null)
            names.Add(source.Name);
        names.Add(callerMethod.Name);
        for (var t = caller; t != IlCallScan.Outermost(caller); t = t.DeclaringType!)
            names.Add(t.Name);

        foreach (var name in names)
        {
            var match = GeneratedName.Match(name);
            if (match.Success)
                return match.Groups[1].Value;
        }

        return IlCallScan.SourceMethodName(caller, callerMethod);
    }

    private static bool IsGenericUpdate(MethodBase target)
    {
        var declaring = target.DeclaringType;
        if (declaring is null)
            return false;

        return (target.Name is nameof(IFieldMappingDataverseService.UpdateRecordFieldsAsync)
                    or nameof(IFieldMappingDataverseService.UpdateExistingRecordFieldsAsync)
                && typeof(IFieldMappingDataverseService).IsAssignableFrom(declaring))
               || (target.Name == nameof(IDataverseUserClient.PatchAsync)
                   && typeof(IDataverseUserClient).IsAssignableFrom(declaring))
               // #2799: the caller's PATCH with its locked invoice-family columns written by the application; its callers
               // write their body through it, so they are held to the check as before.
               || (target.Name == nameof(Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.PatchAsCallerAsync)
                   && declaring == typeof(Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite));
    }

    private static bool IsTheCheck(MethodBase target) =>
        target.DeclaringType == typeof(RecordTableRules) && target.Name == nameof(RecordTableRules.RefuseFixedAfterCreateColumns);

    private static bool IsTheApiItself(Type type) =>
        typeof(IFieldMappingDataverseService).IsAssignableFrom(IlCallScan.Outermost(type))
        || typeof(IDataverseUserClient).IsAssignableFrom(IlCallScan.Outermost(type));

    private static List<((Type Type, string Method) Key, MethodBase Target)> References(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types.Where(t => !IsTheApiItself(t)))
            .Select(r => (Key: (IlCallScan.Outermost(r.Caller), SourceMember(r.Caller, r.CallerMethod)), r.Target))
            .ToList();

    /// <summary>Each (outermost type, source member) that references the check, whether or not it writes.</summary>
    internal static IReadOnlySet<(Type Type, string Method)> Askers(IEnumerable<Type> types) =>
        References(types).Where(r => IsTheCheck(r.Target)).Select(r => r.Key).ToHashSet();

    /// <summary>The detector: each (outermost type, source member) that sends a generic update, and whether it asks the check.</summary>
    internal static IReadOnlyDictionary<(Type Type, string Method), bool> Classify(IEnumerable<Type> types)
    {
        var references = References(types);

        var asks = references.Where(r => IsTheCheck(r.Target)).Select(r => r.Key).ToHashSet();
        return references.Where(r => IsGenericUpdate(r.Target))
            .Select(r => r.Key)
            .Distinct()
            .ToDictionary(k => k, asks.Contains);
    }
}

// Compiled control fixtures for CoreRecordPairUpdateCheckGuardTests.Detector_MustFireAndMustNotFire. Top-level types (the scan
// attributes nested types to their outermost one). Never run; only their IL is read.

/// <summary>MUST FIRE: a field-dictionary update with no check.</summary>
internal static class CoreRecordPairUpdateControlFieldsWithoutCheck
{
    internal static Task Write(IFieldMappingDataverseService writes, string table, Guid id, Dictionary<string, object?> fields) =>
        writes.UpdateRecordFieldsAsync(table, id, fields);
}

/// <summary>MUST FIRE: the update-only field-dictionary update (UpdateExistingRecordFieldsAsync) with no check.</summary>
internal static class CoreRecordPairUpdateControlUpdateExistingWithoutCheck
{
    internal static Task Write(IFieldMappingDataverseService writes, string table, Guid id, Dictionary<string, object?> fields) =>
        writes.UpdateExistingRecordFieldsAsync(table, id, fields);
}

/// <summary>MUST FIRE: the caller's PATCH inside a lambda, with no check.</summary>
internal static class CoreRecordPairUpdateControlPatchInLambdaWithoutCheck
{
    internal static Task Write(IDataverseUserClient user, string path, string body)
    {
        Func<Task> send = async () => await user.PatchAsync(path, body, CancellationToken.None);
        return send();
    }
}

/// <summary>MUST FIRE (Write): the check sits in another member of the same type, not in the one that writes.</summary>
internal static class CoreRecordPairUpdateControlCheckInAnotherMember
{
    internal static bool Allowed(string table, IEnumerable<string> keys) =>
        RecordTableRules.RefuseFixedAfterCreateColumns(table, keys) is null;

    internal static Task Write(IFieldMappingDataverseService writes, string table, Guid id, Dictionary<string, object?> fields) =>
        writes.UpdateRecordFieldsAsync(table, id, fields);
}

/// <summary>MUST NOT FIRE: asks the check, then writes in an async local function (the UpdateRecordActionCore shape).</summary>
internal static class CoreRecordPairUpdateControlCheckThenLocalFunctionWrite
{
    internal static async Task Write(IFieldMappingDataverseService writes, string table, Guid id, Dictionary<string, object?> fields)
    {
        if (RecordTableRules.RefuseFixedAfterCreateColumns(table, fields.Keys) is not null)
            return;

        async Task Patch() => await writes.UpdateRecordFieldsAsync(table, id, fields);
        await Patch();
    }
}

/// <summary>MUST NOT FIRE: only names the API (this comment calls UpdateRecordFieldsAsync; the code does not).</summary>
internal static class CoreRecordPairUpdateControlNameOnly
{
    internal static string Name() => nameof(IFieldMappingDataverseService.UpdateRecordFieldsAsync) + nameof(IDataverseUserClient.PatchAsync);
}

/// <summary>MUST NOT FIRE: a PatchAsync of another API (as the Graph SDK's) is not the caller's Dataverse PATCH.</summary>
internal static class CoreRecordPairUpdateControlOtherPatchApi
{
    internal sealed class OtherClient
    {
        internal Task PatchAsync(string path, string body, CancellationToken ct) => Task.CompletedTask;
    }

    internal static Task Write(OtherClient client) => client.PatchAsync("x", "{}", CancellationToken.None);
}
