using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using static Spaarke.ArchTests.IpStageChangeAppWriteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: every place in <c>src/server</c> that writes a right's filing date (<c>sprk_filingdate</c>) is on <see cref="Writers"/>, with
/// the rule it runs. The filing date of a right on a phase route is the one recorded on its PCT application, and every writer asks the one
/// decision (<see cref="IpInternationalFilingDate"/>).
/// <list type="number">
/// <item><b>The scan.</b> A method that names the column (a literal, an inlined constant, a JSON text, or a shared list that holds it) and sets a
/// value in a row, a field map or a JSON body, or calls a Dataverse write, is found (a closure or an async body counts as the method it was
/// written in). The found methods equal <see cref="Writers"/> and <see cref="Reviewed"/>, so a new writer fires and a stale entry fires.</item>
/// <item><b>The decision.</b> From each method on <see cref="Writers"/> the calls lead to <see cref="IpInternationalFilingDate.Decide"/> without leaving its
/// type (<see cref="AsksTheDecision"/>). A check that no call leads to does not count, nor one of another type.</item>
/// <item><b>The generic paths</b> carry columns through from data, which no scan sees: the registry keeps the column from them
/// (<see cref="TheRegistryKeepsTheColumnFromTheGenericPaths"/>).</item>
/// <item><b>Other server projects</b> (services, tools) do not name the column.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls that fire and controls that do not.
/// </summary>
/// <remarks>
/// <para><b>Limits.</b> The column passed from a method that names it to another that sets it is not seen, nor a name put together from parts. That the writer
/// calls the decision is seen, not that it does so on every path or keeps to the answer: the writers' own tests cover that. Methods with one name count as one.</para>
/// <para><b>Maintenance.</b> A new writer: ask <see cref="IpInternationalFilingDate.Decide"/> before the write, then add it to
/// <see cref="Writers"/> with the rule. Add to <see cref="Reviewed"/> only a method that reads the column and sets something else.</para>
/// </remarks>
public class IpFilingDateWriterGuardTests
{
    private const string Column = "sprk_filingdate";
    private const string FixtureNamespace = "Spaarke.ArchTests.";

    /// <summary>The writers, each with the rule it runs before the write.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Writers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.Ip.IpInternationalFilingDateRule::CheckCreateAsync"] =
            "The create's pre-write rule (CreateRule): every create of a right, a wizard's member included. IpInternationalFilingDate.Decide.",
        ["Sprk.Bff.Api.Services.Ip.IpBaseDateChange::ApplyAsync"] =
            "The base-date change: PhaseFilingDateAsync (IpInternationalFilingDate.Decide and AgainstEntry), then the base-date rule on a clear.",
        ["Sprk.Bff.Api.Services.Ip.IpPctFilingDateCorrection::CopyAsync"] =
            "The corrected date of a PCT application or a European patent, to one right below it that takes it: read again, on the replaced date or none. IpInternationalFilingDate.Decide.",
        ["Sprk.Bff.Api.Services.Ip.IpKeyFieldChange::ApplyAsync"] =
            "Another parent or filing type: PhaseBeforeAsync and FilingDateAfterAsync (IpInternationalFilingDate.Decide), then the base-date rule.",
        ["Spaarke.Dataverse.Ip.IpInternationalFilingDateDerivation::Derive"] =
            "The import: IpInternationalFilingDate.Decide, and IpInternationalFilingDateCheck on the row as derived.",
    };

    /// <summary>
    /// Methods the scan finds that name the column and set something else, with the reviewed reason. One marked <c>ListOnly</c> asks for the
    /// column through a shared list; it fires again when it names the column itself.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (bool ListOnly, string Reason)> Reviewed = new Dictionary<string, (bool, string)>(StringComparer.Ordinal)
    {
        ["Spaarke.Dataverse.Ip.IpBaseDateMap::.cctor"] = (false, "The shared map from a creating Action's code to its date column; no row is touched."),
        ["Sprk.Bff.Api.Services.Ip.IpBaseDateChange::ParseChange"] = (true, "Reads the request body into the named dates; ApplyAsync decides and writes."),
        ["Sprk.Bff.Api.Services.Dataverse.CallerWriteAuthorization::.cctor"] = (false, "The secured columns a person may still name on a new right; the create's own rule decides the date."),
        ["Sprk.Bff.Api.Services.Ip.IpFactSource::ReadCoreAsync"] = (true, "Reads the right and its related rights with the library's list of columns; it sets only its own in-memory maps by id, and writes no row."),
        ["Spaarke.Rules.Data.IpFactReadList::get_ByTable"] = (true, "The map from a table to the names of the columns a run must be able to read; no row is touched."),
        ["Spaarke.Rules.Data.IpFactPageReader::ReadRightsAsync"] = (true, "Reads a page of rights and the parents of their filing dates with the library's lists of columns; it sets only its own in-memory maps by id, and writes no row."),
        ["Sprk.Bff.Api.Services.Ip.IpFactsChangedJob::TakersBelowAsync"] = (false,
            "Looks for the rights below that still need the date, or the move of an Action that runs from it; IpPctFilingDateCorrection.CopyAsync decides and writes."),
        ["Sprk.Bff.Api.Services.Ip.IpKeyFieldChange::.cctor"] = (false, "The closed set of columns of the application's write (IpKeyFieldApplicationWriteGuardTests); ApplyAsync decides and writes."),
        ["Sprk.Bff.Api.Services.Ip.IpKeyFieldChange::ParseChange"] = (false, "Reads the request body into the named key fields, without this date; ApplyAsync decides and writes."),
        ["Sprk.Bff.Api.Services.Ip.IpKeyFieldChange::WithStoredBaseDates"] = (true, "Puts the application's read of both base dates into the row as read, in memory, for the checks after it; it writes nothing."),
        ["Sprk.Bff.Api.Services.Ip.IpStageChange::ApplyAsync"] = (true, "Reads both base dates with the right, for the base-date rule; the write sets the stage."),
        ["Sprk.Bff.Api.Services.Ip.IpUnfinishedList::ActionsAsync"] = (true, "The administrators' list: takes the creating Actions' codes from the shared map, and hands the lifecycle and stage it read to the active-right test; it writes nothing."),
    };

    /// <summary>The shared lists and lookups that hold the column.</summary>
    private static readonly HashSet<string> Lists = new(StringComparer.Ordinal) { "BaseDateColumns", "BaseDateColumnOf", "ColumnByActionCode", "RightDateColumns" };

    /// <summary>The library's lists that hold the column, by type too: another type has a list with one of these names.</summary>
    private static readonly HashSet<string> LibraryLists = new(StringComparer.Ordinal) { nameof(IpFactRows.RightColumns), nameof(IpFactRows.FilingDateParentColumns) };

    private static readonly HashSet<string> SetNames = new(StringComparer.Ordinal) { "set_Item", "Add", "TryAdd", "SetAttributeValue", "Propose" };

    private static readonly HashSet<string> Holders = new(StringComparer.Ordinal)
    {
        "Entity", "AttributeCollection", "DataCollection`2", "Dictionary`2", "IDictionary`2", "JsonObject", "JsonNode", "DerivationResult",
    };

    private static readonly Regex Named = WholeName([Column]);

    private static ModuleDefinition Module(Type type) => ModuleDefinition.ReadModule(type.Assembly.Location);

    private static readonly Regex Generated = new("<([A-Za-z_][A-Za-z0-9_]*)>", RegexOptions.CultureInvariant);

    /// <summary><c>Outer type::method</c> as written in the source: a closure's or an async body's own method.</summary>
    private static string Authored(MethodDefinition method)
    {
        var name = Generated.Match(method.Name) is { Success: true } inner ? inner.Groups[1].Value : null;
        var type = method.DeclaringType;
        for (; type.DeclaringType is not null; type = type.DeclaringType)
            name ??= Generated.Match(type.Name) is { Success: true } nested ? nested.Groups[1].Value : null;
        return $"{type.FullName}::{name ?? method.Name}";
    }

    private static bool IsTheColumn(Instruction instruction) =>
        instruction.OpCode.Code == Code.Ldstr && instruction.Operand is string text && Named.IsMatch(text);

    /// <summary>The methods that name the column and set a value or write, and whether each names it only through a shared list.</summary>
    internal static List<(string Method, bool ListOnly)> Found(ModuleDefinition module)
    {
        static bool Names(Instruction instruction) => instruction.Operand switch
        {
            string => IsTheColumn(instruction),
            FieldReference field => Lists.Contains(field.Name)
                || LibraryLists.Contains(field.Name) && field.DeclaringType.FullName == typeof(IpFactRows).FullName,
            MethodReference method => Lists.Contains(method.Name.StartsWith("get_", StringComparison.Ordinal) ? method.Name[4..] : method.Name),
            _ => false,
        };

        static bool Sets(Instruction instruction) => instruction.Operand is MethodReference method
            && (SetNames.Contains(method.Name) && Holders.Contains(method.DeclaringType.GetElementType().Name)
                || IsDataClient(method.DeclaringType.FullName) && IsWriteName(method.Name)
                || method.Name == ".ctor" && WriteRequests.Contains(method.DeclaringType.Name));

        return module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody && m.Body.Instructions.Any(Names) && m.Body.Instructions.Any(Sets))
            .Select(m => (Method: Authored(m), Itself: m.Body.Instructions.Any(IsTheColumn)))
            .GroupBy(m => m.Method, StringComparer.Ordinal).Select(g => (g.Key, !g.Any(m => m.Itself))).OrderBy(m => m.Key, StringComparer.Ordinal).ToList();
    }

    [Fact(DisplayName = "IP filing date: every place that writes a right's filing date is listed with the rule it runs")]
    public void EveryWriterOfTheFilingDateIsListed()
    {
        using var bff = Module(typeof(Program));
        using var shared = Module(typeof(DataverseServiceClientImpl));
        using var library = Module(typeof(IpRenewalHistorySource)); // code the BFF uses from the library
        Assert.Contains(library.GetTypes(), t => t.FullName == typeof(IpFilingDateFact).FullName);
        var found = Found(bff).Concat(Found(shared)).Concat(Found(library)).ToList();

        var unlisted = found.Where(m => !Writers.ContainsKey(m.Method) && !(Reviewed.TryGetValue(m.Method, out var reviewed) && (m.ListOnly || !reviewed.ListOnly)))
            .Select(m => m.Method).ToList();
        var stale = Writers.Keys.Concat(Reviewed.Keys).Where(listed => !found.Any(m => m.Method == listed)).ToList();
        Assert.True(unlisted.Count == 0,
            "A method names a right's filing date and sets a value or writes. Ask IpInternationalFilingDate.Decide before the write and list it in Writers with the "
            + "rule, or list it in Reviewed with the reason it sets something else:\n  " + string.Join("\n  ", unlisted) + "\nStale entries: " + string.Join(", ", stale));
        Assert.True(stale.Count == 0, "Stale entries (the scan no longer finds them): " + string.Join(", ", stale));
        Assert.All(Writers.Values.Concat(Reviewed.Values.Select(r => r.Reason)), reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact(DisplayName = "IP filing date: each writer asks the one decision")]
    public void EveryWriterAsksTheDecision()
    {
        using var bff = Module(typeof(Program));
        using var shared = Module(typeof(DataverseServiceClientImpl));
        var silent = Writers.Keys.Where(writer => !AsksTheDecision(bff, writer) && !AsksTheDecision(shared, writer)).ToList();

        Assert.True(silent.Count == 0, "From these writers of a right's filing date no call leads to IpInternationalFilingDate.Decide. Ask it before the write:\n  "
            + string.Join("\n  ", silent));
    }

    /// <summary>Whether the calls from <paramref name="writer"/> (<c>type::method</c> as written in the source) lead to the one decision, through methods of its
    /// own type only. A closure, an async body and a method handed on as a delegate count as called where they are named.</summary>
    internal static bool AsksTheDecision(ModuleDefinition module, string writer)
    {
        var type = writer[..writer.IndexOf("::", StringComparison.Ordinal)];
        var bodies = module.GetTypes().Where(t => t.FullName == type || t.FullName.StartsWith(type + "/", StringComparison.Ordinal))
            .SelectMany(t => t.Methods).Where(m => m.HasBody).ToLookup(Authored, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { writer };
        var open = new Queue<string>(seen);
        while (open.TryDequeue(out var method))
        {
            foreach (var called in bodies[method].SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<MethodReference>())
            {
                if (called is { Name: nameof(IpInternationalFilingDate.Decide), DeclaringType.Name: nameof(IpInternationalFilingDate) })
                    return true;
                var owner = called.DeclaringType.GetElementType().FullName;
                if ((owner == type || owner.StartsWith(type + "/", StringComparison.Ordinal)) && called.Resolve() is { } own && seen.Add(Authored(own)))
                    open.Enqueue(Authored(own));
            }
        }

        return false;
    }

    [Theory(DisplayName = "IP filing date controls (must fire): a writer whose check is not called, or that only calls another type's")]
    [InlineData(nameof(IpFilingDateUnusedCheckFixture))]
    [InlineData(nameof(IpFilingDateOtherTypesCheckFixture))]
    public void AWriterThatDoesNotAsk_Fires(string fixture)
    {
        using var module = Module(typeof(IpFilingDateUnusedCheckFixture));
        Assert.Contains(module.GetTypes(), t => t.FullName == FixtureNamespace + fixture);
        Assert.False(AsksTheDecision(module, FixtureNamespace + fixture + "::Write"));
    }

    [Theory(DisplayName = "IP filing date controls (must not fire): a writer that asks itself, through its own async check, or in a closure")]
    [InlineData(nameof(IpFilingDateAskingFixture), "Write")]
    [InlineData(nameof(IpFilingDateAskingFixture), "WriteAsync")]
    [InlineData(nameof(IpFilingDateAskingFixture), "WriteInAClosure")]
    public void AWriterThatAsks_DoesNotFire(string fixture, string method)
    {
        using var module = Module(typeof(IpFilingDateAskingFixture));
        Assert.True(AsksTheDecision(module, FixtureNamespace + fixture + "::" + method));
    }

    [Fact(DisplayName = "IP filing date: the registry keeps it from the generic updates and from mapping, and runs the rule on every create and import")]
    public void TheRegistryKeepsTheColumnFromTheGenericPaths()
    {
        var rule = RecordTableRules.Get(IpFamilyInvariant.RightTable);
        Assert.Contains(Column, rule.FixedAfterCreateColumns);
        Assert.Contains(Column, rule.MappingProtectedColumns);
        Assert.Contains(IpInternationalFilingDateRule.CreateRule, rule.PreWriteRules);

        var onRight = IpInvariants.Entries.Where(e => e.TableLogicalName == IpFamilyInvariant.RightTable).Select(e => e.Invariant).ToList();
        Assert.Contains(IpInternationalFilingDateDerivation.Instance, onRight);
        Assert.Contains(IpInternationalFilingDateCheck.Instance, onRight);
    }

    [Fact(DisplayName = "IP filing date: no other server project names it")]
    public void NoOtherServerProjectNamesTheColumn()
    {
        var named = SourceScan.ServerSourceFiles().Select(f => (File: f, Path: SourceScan.Relative(f).Replace('\\', '/')))
            .Where(f => NamedOutside(f.Path, () => SourceScan.ReadLines(f.File)))
            .Select(f => f.Path).ToList();

        Assert.True(named.Count == 0, "Name the filing date only in the BFF, Spaarke.Dataverse or Spaarke.Rules.Data, which this guard scans, or widen the scan:\n  " + string.Join("\n  ", named));
        Assert.True(NamesInCode(["row[\"sprk_filingdate\"] = date;"]));
        Assert.True(NamesInCode(["row[IpBaseDateMap.FilingDateColumn] = date;"]));
        Assert.False(NamesInCode(["// sprk_filingdate", "row[\"sprk_targetfilingdate\"] = date;"]));
    }

    [Theory(DisplayName = "IP filing date controls: a file outside the three scanned folders that names it fires, one inside does not")]
    [InlineData("src/server/services/Sprk.Rules.Job/NewWriter.cs", true)]
    [InlineData("src/server/shared/Spaarke.Rules/NewWriter.cs", true)]
    [InlineData("src/server/shared/Spaarke.Rules.Data/NewReader.cs", false)]
    [InlineData("src/server/shared/Spaarke.Dataverse/NewReader.cs", false)]
    [InlineData("src/server/api/Sprk.Bff.Api/NewReader.cs", false)]
    public void AFileOutsideTheScannedFolders_Fires(string path, bool fires) =>
        Assert.Equal(fires, NamedOutside(path, () => ["row[\"sprk_filingdate\"] = date;"]));

    /// <summary>The folders whose compiled code <see cref="EveryWriterOfTheFilingDateIsListed"/> reads.</summary>
    private static readonly string[] ScannedFolders = ["src/server/api/Sprk.Bff.Api/", "src/server/shared/Spaarke.Dataverse/", RulesDataLibrary.Folder];

    private static bool NamedOutside(string path, Func<IEnumerable<string>> lines) =>
        !ScannedFolders.Any(s => path.StartsWith(s, StringComparison.Ordinal)) && NamesInCode(lines());

    private static bool NamesInCode(IEnumerable<string> lines)
    {
        var code = SourceScan.CodeText(lines);
        return Named.IsMatch(code) || code.Contains(nameof(IpBaseDateMap) + "." + nameof(IpBaseDateMap.FilingDateColumn), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "IP filing date controls: a literal, a constant, a list, an attribute, a derivation and a JSON text that write fire; a reader, a longer name and another column do not")]
    public void Controls()
    {
        using var module = Module(typeof(IpFilingDateLiteralWriterFixture));
        var found = Found(module);
        foreach (var (fires, listOnly) in new[]
                 {
                     (nameof(IpFilingDateLiteralWriterFixture) + "::Write", false), (nameof(IpFilingDateConstantWriterFixture) + "::Derive", false),
                     (nameof(IpFilingDateListWriterFixture) + "::Copy", true), (nameof(IpFilingDateAttributeWriterFixture) + "::Set", false),
                     (nameof(IpFilingDateJsonWriterFixture) + "::Write", false),
                     (nameof(IpFilingDateRightColumnsWriterFixture) + "::Copy", true), (nameof(IpFilingDateParentColumnsWriterFixture) + "::Copy", true),
                 })
        {
            Assert.Contains((FixtureNamespace + fires, listOnly), found);
        }

        foreach (var quiet in new[] { nameof(IpFilingDateReaderFixture), nameof(IpFilingDateLongerNameFixture), nameof(IpFilingDateOtherColumnFixture), nameof(IpFilingDateOtherListFixture) })
            Assert.DoesNotContain(found, m => m.Method.StartsWith(FixtureNamespace + quiet, StringComparison.Ordinal));
    }
}

// CONTROL FIXTURES for IpFilingDateWriterGuardTests: never called. The guard scans the server's assemblies, so they are not themselves violations.

/// <summary>MUST FIRE: the literal, in a field map sent as the application.</summary>
internal static class IpFilingDateLiteralWriterFixture
{
    internal static async Task Write(IGenericEntityService entities, Guid id, CancellationToken ct)
    {
        await Task.Yield();
        await entities.UpdateAsync("sprk_ipright", id, new Dictionary<string, object> { ["sprk_filingdate"] = DBNull.Value }, ct);
    }
}

/// <summary>MUST FIRE: the shared constant, in a derived column.</summary>
internal static class IpFilingDateConstantWriterFixture
{
    internal static Dictionary<string, object?> Derive(DateTime date) => new() { [IpBaseDateMap.FilingDateColumn] = date };
}

/// <summary>MUST FIRE: a shared list that holds the column.</summary>
internal static class IpFilingDateListWriterFixture
{
    internal static void Copy(Dictionary<string, object?> from, Dictionary<string, object?> to)
    {
        foreach (var column in IpBaseDateMap.BaseDateColumns)
            to[column] = from[column];
    }
}

/// <summary>MUST FIRE: an SDK row's attribute.</summary>
internal static class IpFilingDateAttributeWriterFixture
{
    internal static void Set(Microsoft.Xrm.Sdk.Entity right, DateTime date) => right["sprk_filingdate"] = date;
}

/// <summary>MUST FIRE: a JSON text sent as the user.</summary>
internal static class IpFilingDateJsonWriterFixture
{
    internal static Task Write(IDataverseUserClient user, Guid id, CancellationToken ct) =>
        user.PatchAsync($"sprk_iprights({id})", "{\"sprk_filingdate\":null}", 1, ct);
}

/// <summary>MUST FIRE: the library's columns of a right.</summary>
internal static class IpFilingDateRightColumnsWriterFixture
{
    internal static void Copy(Dictionary<string, object?> from, Dictionary<string, object?> to)
    {
        foreach (var column in IpFactRows.RightColumns)
            to[column] = from[column];
    }
}

/// <summary>MUST FIRE: the library's columns of a filing date's origin.</summary>
internal static class IpFilingDateParentColumnsWriterFixture
{
    internal static void Copy(Dictionary<string, object?> from, Dictionary<string, object?> to)
    {
        foreach (var column in IpFactRows.FilingDateParentColumns)
            to[column] = from[column];
    }
}

/// <summary>MUST NOT FIRE: another type's list with the same name.</summary>
internal static class IpFilingDateOtherListFixture
{
    private static readonly string[] RightColumns = ["sprk_grantdate"];

    internal static void Copy(Dictionary<string, object?> from, Dictionary<string, object?> to)
    {
        foreach (var column in RightColumns)
            to[column] = from[column];
    }
}

/// <summary>MUST NOT FIRE: reads the column and sets nothing.</summary>
internal static class IpFilingDateReaderFixture
{
    internal static DateTime? Read(Microsoft.Xrm.Sdk.Entity right) => right.GetAttributeValue<DateTime?>("sprk_filingdate");
}

/// <summary>MUST NOT FIRE: a longer name is another column.</summary>
internal static class IpFilingDateLongerNameFixture
{
    internal static void Set(Microsoft.Xrm.Sdk.Entity right, DateTime date) => right["sprk_targetfilingdate"] = date;
}

/// <summary>MUST NOT FIRE: another date of the right.</summary>
internal static class IpFilingDateOtherColumnFixture
{
    internal static void Set(Microsoft.Xrm.Sdk.Entity right, DateTime date) => right["sprk_grantdate"] = date;
}

/// <summary>MUST FIRE: the check is there, and the writer does not call it.</summary>
internal static class IpFilingDateUnusedCheckFixture
{
    internal static async Task Write(IGenericEntityService entities, Guid id, DateTime date, CancellationToken ct) =>
        await entities.UpdateAsync("sprk_ipright", id, new Dictionary<string, object> { ["sprk_filingdate"] = date }, ct);

    internal static bool Check(IpPctParent parent) => IpInternationalFilingDate.Decide(IpFilingDateOrigin.PctApplication, parent, true, null, null) == IpFilingDateDecision.Admit;
}

/// <summary>MUST FIRE: the only decision its calls lead to is another writer's.</summary>
internal static class IpFilingDateOtherTypesCheckFixture
{
    internal static Task Write(IGenericEntityService entities, Guid id, IpPctParent parent, DateTime date, CancellationToken ct)
    {
        IpFilingDateAskingFixture.Write(parent);
        return entities.UpdateAsync("sprk_ipright", id, new Dictionary<string, object> { ["sprk_filingdate"] = date }, ct);
    }
}

/// <summary>MUST NOT FIRE: each method asks the decision, by itself or through a method of this type.</summary>
internal static class IpFilingDateAskingFixture
{
    internal static bool Write(IpPctParent parent) => IpInternationalFilingDate.Decide(IpFilingDateOrigin.PctApplication, parent, true, null, null) == IpFilingDateDecision.Admit;

    internal static async Task<bool> WriteAsync(IpPctParent parent)
    {
        await Task.Yield();
        return await CheckAsync(parent);
    }

    internal static bool WriteInAClosure(IEnumerable<IpPctParent> parents) => parents.All(p => Write(p));

    private static async Task<bool> CheckAsync(IpPctParent parent)
    {
        await Task.Yield();
        return Write(parent);
    }
}
