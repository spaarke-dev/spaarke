using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405h slice 6 (criterion 333): the five engine columns of <c>sprk_event</c> that change during an event's
/// life (<see cref="Columns"/>) are read as the application only. They get field security with
/// <c>scripts/rules/Deploy-RulesEventSchema.ps1 -SecureChangingValues</c>; from then on a read made as a person returns them empty, so code
/// that reads one in a person's context would silently decide or show nothing.
/// </summary>
/// <remarks>
/// <para><b>Server (compiled IL of the BFF, the onboarding job and their data layer).</b> A type names a column when it loads a string that holds the name (a
/// <c>const</c> and an interpolated path compile to such a load), or when it reads a static list of another type that holds it
/// (<c>ClaimOnlyRow.ReadColumns</c>, for example; the lists are found by their values, not by their names). Such a type, closures and state
/// machines included, may neither call nor declare a caller-identity Dataverse seam; what a seam is, is
/// <see cref="FindingsJsonAppOnlyReadGuardTests.CallerIdentityReason"/>. A method that names a column only to refuse a write is listed in
/// <see cref="RefusalOnly"/>, with its reason; an entry that is no longer needed fails.</para>
/// <para><b>Client and solution source (text).</b> No file under <c>src/client</c>, <c>src/solutions</c> or <c>src/dataverse</c> names one
/// of the five, except a table's own column definitions (<c>Entities/*/Entity.xml</c>): code pages, controls, web resources, forms, views and
/// charts all run as the signed-in person.</para>
/// <para><b>Not covered.</b> A name built at run time; a read of all columns; a list of names returned by a method or handed on as an
/// argument; a table query whose columns the person chooses (advanced find, the chat's read tools); views, forms, charts and flows that exist
/// only in an environment, which the script lists before it secures the columns.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <see cref="FindingsJsonAppOnlyReadGuardTests"/> is the same rule for one
/// invoice column, and its seam test is reused; <c>EngineSealColumnLockSourceGuardTests</c> pins the seal's definition, not reads. (2) Extension:
/// that guard lists every reviewed reader, which for these five would fail each new engine reader although it is right, and it has no client
/// scan. (3) Without it, a later screen or endpoint that reads one of the five as the person ships and shows nothing.</para>
/// <para><b>Enforced by</b> this ArchTest (CLAUDE.md §16 ladder), with must-fire and must-not-fire controls; there is no baseline, because
/// there is no such read.</para>
/// </remarks>
public sealed class EngineChangingValuesAppOnlyReadGuardTests
{
    /// <summary>The five columns; <see cref="TheScriptSecuresTheSameFive"/> pins them to the script's own list.</summary>
    internal static readonly string[] Columns =
    [
        EngineEventColumns.RunId, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand, EngineEventColumns.CompletionOutcome,
        EngineEventColumns.FieldProvenance,
    ];

    /// <summary>One of the five, also inside a longer name (<c>sprk_confidencebandname</c>); <c>sprk_completionoutcomes</c> is another table's column.</summary>
    private static readonly Regex Named = new($"(?:{string.Join('|', Columns)})(?!s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Methods that name a column only to decide whether a WRITE may name it, in a type that also works as the caller. Nothing is read.</summary>
    private static readonly (Type Type, string Method, string Why)[] RefusalOnly =
    [
        (typeof(RecordCreationService), nameof(RecordCreationService.WriterOnlyColumnsAsked), "which columns of a create the writer-only refusal is asked about"),
    ];

    private static readonly Assembly[] Scanned = [typeof(EngineEventColumns).Assembly, typeof(IGenericEntityService).Assembly, OnboardingJobHostAssembly.Value, RulesDataLibrary.Assembly];

    [Fact(DisplayName = "414c control: the scan reads the library Spaarke.Rules.Data too")]
    public void TheLibrary_IsScanned() => Assert.Contains(typeof(IpRenewalHistorySource), Scanned.SelectMany(a => a.GetTypes()));

    private static readonly Lazy<Naming[]> ServerNaming = new(() => FindNaming(Scanned.SelectMany(a => a.GetTypes()).Where(t => !t.IsNested)));

    [Fact(DisplayName = "405h slice 6: no server type that names one of the five changing values reads or writes Dataverse as the caller")]
    public void NoServerTypeNamesAChangingValueAndWorksAsTheCaller()
    {
        var violations = Violations(ServerNaming.Value, RefusalOnly);

        Assert.True(violations.Length == 0,
            "These types name a column that only the application can read, and also reach Dataverse as the caller. Read the column through "
            + "IGenericEntityService, in a type of its own; a method that only refuses a write goes into RefusalOnly with its reason:\n"
            + string.Join("\n", violations));
    }

    [Fact(DisplayName = "405h slice 6: the server scan sees the engine's readers and the static lists that hold a changing value, and every refusal-only entry is needed")]
    public void TheServerScanIsArmed()
    {
        var naming = ServerNaming.Value;
        Assert.Contains(naming, n => n.Type == typeof(EngineEventWriter));
        Assert.Contains(naming, n => n.Through == $"{nameof(EngineEventColumns)}.{nameof(EngineEventColumns.WriterOnly)}");
        Assert.Contains(naming, n => n.Through == $"{nameof(ClaimOnlyRow)}.{nameof(ClaimOnlyRow.ReadColumns)}");

        foreach (var entry in RefusalOnly)
        {
            Assert.True(Violations(naming, RefusalOnly.Where(e => e != entry).ToArray()).Length > 0,
                $"{entry.Type.Name}.{entry.Method} no longer needs its RefusalOnly entry ({entry.Why}); remove it.");
        }
    }

    [Fact(DisplayName = "405h slice 6: no client, form, view or chart source names one of the five changing values")]
    public void NoClientOrSolutionSourceNamesAChangingValue()
    {
        var files = ClientAndSolutionFiles().Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f))).ToList();

        // Armed: the scan reads client code, the event's forms and views, and the definitions of the five.
        Assert.Contains(files, f => f.Path.StartsWith("src/client/", StringComparison.Ordinal) && f.Path.EndsWith(".tsx", StringComparison.Ordinal));
        Assert.Contains(files, f => f.Path.StartsWith("src/solutions/", StringComparison.Ordinal) && f.Path.EndsWith(".tsx", StringComparison.Ordinal));
        Assert.Contains(files, f => f.Path.Contains("/Entities/sprk_Event/FormXml/main/", StringComparison.Ordinal));
        Assert.Contains(files, f => f.Path.Contains("/Entities/sprk_Event/SavedQueries/", StringComparison.Ordinal));
        var definition = Assert.Single(files, f => f.Path.EndsWith("/SpaarkeMaster/Entities/sprk_Event/Entity.xml", StringComparison.Ordinal)).Text;
        Assert.All(Columns, c => Assert.Contains($"<LogicalName>{c}</LogicalName>", definition, StringComparison.Ordinal));

        var found = files.SelectMany(f => SourceNames(f.Path, f.Text)).ToList();
        Assert.True(found.Count == 0,
            "These files name an engine column that a person reads as empty. Show it from a BFF answer instead, which reads it as the application:\n"
            + string.Join("\n", found));
    }

    [Fact(DisplayName = "405h slice 6: the script secures the same five columns this guard protects")]
    public void TheScriptSecuresTheSameFive()
    {
        var script = SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, "scripts", "rules", "Deploy-RulesEventSchema.ps1"));
        var changing = Regex.Matches(script, @"Column = '(sprk_[a-z]+)';[^\r\n]*Changing = \$true").Select(m => m.Groups[1].Value);

        Assert.Equal(Columns.Order(StringComparer.Ordinal), changing.Order(StringComparer.Ordinal));
    }

    // -- Controls --

    [Theory(DisplayName = "405h slice 6 controls: the server rule fires on each way to name a changing value next to a caller-identity seam")]
    [InlineData(typeof(ChangingValuesCallerSelect))]
    [InlineData(typeof(ChangingValuesCallerSelectInAClosure))]
    [InlineData(typeof(ChangingValuesCallerThroughAList))]
    [InlineData(typeof(ChangingValuesCallerThroughAListProperty))]
    [InlineData(typeof(ChangingValuesImpersonatedDeclaration))]
    public void TheServerRule_Fires(Type planted) =>
        Assert.Contains(Violations(FindNaming([planted, .. Lists]), []), v => v.StartsWith(planted.Name + ".", StringComparison.Ordinal));

    [Theory(DisplayName = "405h slice 6 controls: the server rule does not fire on an app-only read, on a caller read of other columns or on another table's similar name")]
    [InlineData(typeof(ChangingValuesAppOnlySelect))]
    [InlineData(typeof(ChangingValuesCallerOtherColumns))]
    [InlineData(typeof(ChangingValuesCallerSimilarName))]
    [InlineData(typeof(ChangingValuesCallerThroughAnotherList))]
    public void TheServerRule_DoesNotFire(Type planted) =>
        Assert.Empty(Violations(FindNaming([planted, .. Lists]), []));

    [Fact(DisplayName = "405h slice 6 controls: a refusal-only entry covers its own method, never another method of the type")]
    public void ARefusalOnlyEntry_CoversOnlyItsMethod()
    {
        var naming = FindNaming([typeof(ChangingValuesCallerSelect)]);

        Assert.Empty(Violations(naming, [(typeof(ChangingValuesCallerSelect), nameof(ChangingValuesCallerSelect.ReadAsync), "control")]));
        Assert.NotEmpty(Violations(naming, [(typeof(ChangingValuesCallerSelect), "Other", "control")]));
    }

    [Theory(DisplayName = "405h slice 6 controls: the source rule fires on client, form, view and chart text, and not on a column definition or a similar name")]
    [InlineData("src/client/x/a.ts", "`?$select=sprk_eventid,sprk_runid`", true)]
    [InlineData("src/solutions/x/a.tsx", "row['sprk_confirmationstate@OData.Community.Display.V1.FormattedValue']", true)]
    [InlineData("src/solutions/x/a.tsx", "attributes: ['SPRK_ConfidenceBand']", true)]
    [InlineData("src/dataverse/solutions/S/Entities/sprk_Event/FormXml/main/a.xml", "<control datafieldname=\"sprk_completionoutcome\" />", true)]
    [InlineData("src/dataverse/solutions/S/Entities/sprk_Event/SavedQueries/a.xml", "<cell name=\"sprk_confidencebandname\" />", true)]
    [InlineData("src/dataverse/solutions/S/Entities/sprk_Event/Visualizations/a.xml", "<attribute name=\"sprk_fieldprovenance\" />", true)]
    [InlineData("src/dataverse/solutions/S/Entities/sprk_Event/Entity.xml", "<LogicalName>sprk_runid</LogicalName>", false)]
    [InlineData("src/client/x/a.ts", "sprk_completionoutcomes, sprk_eventid", false)]
    public void TheSourceRule_Controls(string path, string text, bool fires) => Assert.Equal(fires, SourceNames(path, text).Any());

    private static readonly Type[] Lists = [typeof(ChangingValuesListFixture), typeof(ChangingValuesOtherListFixture)];

    // -- The scan --

    /// <summary>One place that names a changing value: the type, its source method, and the list it was read through, if any.</summary>
    private sealed record Naming(Type Type, string Method, string? Through);

    private static Naming[] FindNaming(IEnumerable<Type> outermost)
    {
        var types = outermost.SelectMany(IlCallScan.WithNested).ToArray();
        var direct = IlCallScan.StringLoads(types)
            .Where(s => Named.IsMatch(s.Value))
            .Select(s => new Naming(IlCallScan.Outermost(s.Caller), IlCallScan.SourceMethodName(s.Caller, s.CallerMethod), null))
            .ToArray();
        var lists = direct.SelectMany(n => ListsOf(n.Type)).DistinctBy(l => Key(l.Member)).ToDictionary(l => Key(l.Member), l => l.Name);

        var through = from type in types
                      from method in IlCallScan.DeclaredBodies(type)
                      from member in StaticMembersRead(method)
                      where IlCallScan.Outermost(type) != IlCallScan.Outermost(member.DeclaringType!) && lists.ContainsKey(Key(member))
                      select new Naming(IlCallScan.Outermost(type), IlCallScan.SourceMethodName(type, method), lists[Key(member)]);
        return [.. direct.Concat(through).Distinct()];
    }

    /// <summary>The static lists of <paramref name="type"/> whose values hold a changing value: the field, and the getter of a property over it.</summary>
    private static IEnumerable<(MemberInfo Member, string Name)> ListsOf(Type type)
    {
        const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var field in IlCallScan.WithNested(type).Where(t => !t.ContainsGenericParameters).SelectMany(t => t.GetFields(statics)))
        {
            if (field.IsLiteral || !typeof(IEnumerable<string>).IsAssignableFrom(field.FieldType)
                || field.GetValue(null) is not IEnumerable<string> values || !values.Any(v => v is not null && Named.IsMatch(v)))
            {
                continue;
            }

            var property = Regex.Match(field.Name, "^<(.+)>k__BackingField$").Groups[1].Value;
            var name = $"{type.Name}.{(property.Length > 0 ? property : field.Name)}";
            yield return (field, name);
            if (property.Length > 0 && field.DeclaringType!.GetProperty(property, statics)?.GetMethod is { } getter)
            {
                yield return (getter, name);
            }
        }
    }

    private static IEnumerable<MemberInfo> StaticMembersRead(MethodBase method) =>
        IlCallScan.Instructions(method)
            .Where(i => i.OpCode == OpCodes.Ldsfld || i.OpCode == OpCodes.Ldsflda)
            .Select(i => (MemberInfo)IlCallScan.Resolve(method, i.Operand, (m, token, t, a) => m.ResolveField(token, t, a))!)
            .Concat(IlCallScan.ReferencedMethods(method).Where(m => m.IsStatic && m.IsSpecialName))
            .Where(m => m.DeclaringType is not null);

    private static (Module, int) Key(MemberInfo member) => (member.Module, member.MetadataToken);

    private static string[] Violations(IEnumerable<Naming> naming, (Type Type, string Method, string Why)[] refusalOnly) =>
        [.. naming.Where(n => !refusalOnly.Any(e => e.Type == n.Type && e.Method == n.Method))
            .GroupBy(n => n.Type)
            .SelectMany(g => CallerSeams(g.Key).Take(1).Select(seam =>
                $"{g.Key.Name}.{string.Join(", ", g.Select(n => n.Through is null ? n.Method : $"{n.Method} (through {n.Through})"))} names a changing value; {seam}"))];

    /// <summary>The caller-identity seams <paramref name="type"/> calls or declares.</summary>
    private static IEnumerable<string> CallerSeams(Type type) =>
        IlCallScan.MethodReferences(IlCallScan.WithNested(type)).Select(r => r.Target).Concat(type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Select(m => (Method: m, Why: FindingsJsonAppOnlyReadGuardTests.CallerIdentityReason(m)))
            .Where(m => m.Why is not null)
            .Select(m => $"{IlCallScan.Describe(m.Method)} is {m.Why}");

    private static readonly string[] SkippedFolders =
        ["node_modules", "dist", "out", "obj", "bin", "coverage", "__tests__", "__mocks__", ".vite"];

    private static readonly string[] BinaryExtensions =
        [".png", ".jpg", ".jpeg", ".gif", ".ico", ".svg", ".zip", ".dll", ".pdf", ".docx", ".woff", ".woff2", ".ttf", ".wasm", ".map"];

    /// <summary>Every text file under the three client and solution roots, except tests, installed packages and build output.</summary>
    private static IEnumerable<string> ClientAndSolutionFiles()
    {
        var pending = new Stack<string>(new[] { "client", "solutions", "dataverse" }.Select(r => Path.Combine(SourceScan.RepoRoot, "src", r)));
        while (pending.TryPop(out var folder))
        {
            foreach (var child in Directory.EnumerateDirectories(folder).Where(d => !SkippedFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)))
            {
                pending.Push(child);
            }

            foreach (var file in Directory.EnumerateFiles(folder).Where(f => !BinaryExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)
                         && !Regex.IsMatch(Path.GetFileName(f), @"\.(test|spec)\.[jt]sx?$", RegexOptions.IgnoreCase)))
            {
                yield return file;
            }
        }
    }

    /// <summary>The names in one file, as "path: name"; none for a table's own column definitions.</summary>
    private static IEnumerable<string> SourceNames(string path, string text) =>
        Regex.IsMatch(path, "^src/dataverse/.*/Entities/[^/]+/Entity\\.xml$")
            ? []
            : Named.Matches(text).Select(m => $"{path}: {m.Value}").Distinct();
}

// Must-fire and must-not-fire controls for EngineChangingValuesAppOnlyReadGuardTests. Never run; only their IL is read.

internal static class ChangingValuesListFixture
{
    internal static readonly string[] Field = ["sprk_eventname", EngineEventColumns.RunId];

    internal static IReadOnlyList<string> Property { get; } = ["sprk_eventname", EngineEventColumns.ConfirmationState];
}

internal static class ChangingValuesOtherListFixture
{
    internal static readonly string[] Field = ["sprk_eventname", "sprk_completionoutcomes"];
}

internal sealed class ChangingValuesCallerSelect(IDataverseUserClient user)
{
    public Task<DataverseUserResponse> ReadAsync(Guid id, CancellationToken ct) =>
        user.GetAsync($"sprk_events({id:D})?$select=sprk_eventname,{EngineEventColumns.ConfidenceBand}", ct);
}

internal sealed class ChangingValuesCallerSelectInAClosure(IDataverseUserClient user)
{
    public async Task<int> ReadAsync(Guid[] ids, CancellationToken ct) =>
        (await Task.WhenAll(ids.Select(async id => await user.GetAsync($"sprk_events({id:D})?$select=sprk_completionoutcome", ct)))).Length;
}

internal sealed class ChangingValuesCallerThroughAList(IDataverseUserClient user)
{
    public Task<DataverseUserResponse> ReadAsync(CancellationToken ct) =>
        user.GetAsync("sprk_events?$select=" + string.Join(',', ChangingValuesListFixture.Field), ct);
}

internal sealed class ChangingValuesCallerThroughAListProperty(IDataverseUserClient user)
{
    public Task<DataverseUserResponse> ReadAsync(CancellationToken ct) =>
        user.GetAsync("sprk_events?$select=" + string.Join(',', ChangingValuesListFixture.Property), ct);
}

internal sealed class ChangingValuesImpersonatedDeclaration(HttpClient http)
{
    public Task<string> QueryAsync(Guid callerSystemUserId, CancellationToken ct) =>
        http.GetStringAsync($"sprk_events?$select=sprk_fieldprovenance&caller={callerSystemUserId:D}", ct);
}

internal sealed class ChangingValuesAppOnlySelect(IGenericEntityService entities)
{
    public Task<Microsoft.Xrm.Sdk.Entity> ReadAsync(Guid id, CancellationToken ct) =>
        entities.RetrieveAsync("sprk_event", id, [EngineEventColumns.RunId, .. ChangingValuesListFixture.Field], ct);
}

internal sealed class ChangingValuesCallerOtherColumns(IDataverseUserClient user)
{
    public Task<DataverseUserResponse> ReadAsync(Guid id, CancellationToken ct) =>
        user.GetAsync($"sprk_events({id:D})?$select=sprk_eventname,{EngineEventColumns.RuleKey}", ct);
}

internal sealed class ChangingValuesCallerSimilarName(IDataverseUserClient user)
{
    public Task<DataverseUserResponse> ReadAsync(CancellationToken ct) =>
        user.GetAsync("sprk_eventtype_refs?$select=sprk_completionoutcomes", ct);
}

internal sealed class ChangingValuesCallerThroughAnotherList(IDataverseUserClient user)
{
    public Task<DataverseUserResponse> ReadAsync(CancellationToken ct) =>
        user.GetAsync("sprk_events?$select=" + string.Join(',', ChangingValuesOtherListFixture.Field), ct);
}
