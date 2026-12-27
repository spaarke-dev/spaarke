using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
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
/// <item><b>The generic paths</b> carry columns through from data, which no scan sees: the registry keeps the column from them
/// (<see cref="TheRegistryKeepsTheColumnFromTheGenericPaths"/>).</item>
/// <item><b>Other server projects</b> (services, tools) do not name the column.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls that fire and controls that do not.
/// </summary>
/// <remarks>
/// <para><b>Limits.</b> The column passed from a method that names it to another that sets it is not seen, nor a name put together from parts.</para>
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
            "The base-date change: PhaseFilingDateRefusalAsync (IpInternationalFilingDate.Decide and AgainstEntry), then the base-date rule on a clear.",
        ["Sprk.Bff.Api.Services.Ip.IpPctFilingDateCorrection::CopyAsync"] =
            "The corrected date of a PCT application, to one phase right below it: read again, on the replaced date or none. IpInternationalFilingDate.Decide.",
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
        ["Sprk.Bff.Api.Services.Ip.IpKeyFieldChange::ParseChange"] = (false, "Reads the request body into the named key fields, without this date; ApplyAsync decides and writes."),
        ["Sprk.Bff.Api.Services.Ip.IpStageChange::ApplyAsync"] = (true, "Reads both base dates with the right, for the base-date rule; the write sets the stage."),
        ["Sprk.Bff.Api.Services.Ip.IpUnfinishedList::ActionsAsync"] = (true, "The administrators' list: takes the creating Actions' codes from the shared map, and hands the lifecycle and stage it read to the active-right test; it writes nothing."),
    };

    /// <summary>The shared lists and lookups that hold the column.</summary>
    private static readonly HashSet<string> Lists = new(StringComparer.Ordinal) { "BaseDateColumns", "BaseDateColumnOf", "ColumnByActionCode", "RightDateColumns" };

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
            FieldReference field => Lists.Contains(field.Name),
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
        var found = Found(bff).Concat(Found(shared)).ToList();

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
        var asking = new[] { bff, shared }.SelectMany(m => m.GetTypes())
            .Where(t => t.Methods.Any(m => m.HasBody && m.Body.Instructions.Any(i =>
                i.Operand is MethodReference { Name: nameof(IpInternationalFilingDate.Decide), DeclaringType.Name: nameof(IpInternationalFilingDate) })))
            .Select(t => t.FullName).ToList();

        Assert.All(Writers.Keys.Select(k => k[..k.IndexOf("::", StringComparison.Ordinal)]), w => Assert.Contains(asking, t => t == w || t.StartsWith(w + "/", StringComparison.Ordinal)));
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
        var scanned = new[] { "src/server/api/Sprk.Bff.Api/", "src/server/shared/Spaarke.Dataverse/" };
        var named = SourceScan.ServerSourceFiles().Select(f => (File: f, Path: SourceScan.Relative(f).Replace('\\', '/')))
            .Where(f => !scanned.Any(s => f.Path.StartsWith(s, StringComparison.Ordinal)) && NamesInCode(SourceScan.ReadLines(f.File)))
            .Select(f => f.Path).ToList();

        Assert.True(named.Count == 0, "Name the filing date only in the BFF or Spaarke.Dataverse, which this guard scans, or widen the scan:\n  " + string.Join("\n  ", named));
        Assert.True(NamesInCode(["row[\"sprk_filingdate\"] = date;"]));
        Assert.True(NamesInCode(["row[IpBaseDateMap.FilingDateColumn] = date;"]));
        Assert.False(NamesInCode(["// sprk_filingdate", "row[\"sprk_targetfilingdate\"] = date;"]));
    }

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
                 })
        {
            Assert.Contains((FixtureNamespace + fires, listOnly), found);
        }

        foreach (var quiet in new[] { nameof(IpFilingDateReaderFixture), nameof(IpFilingDateLongerNameFixture), nameof(IpFilingDateOtherColumnFixture) })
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
