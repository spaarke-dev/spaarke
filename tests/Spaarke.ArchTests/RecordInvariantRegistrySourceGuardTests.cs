using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 (uac-r2 merge condition 3, task 015 slice 4a): production code builds a
/// <see cref="RecordInvariantRegistry"/> from <see cref="RecordInvariants.Entries"/> and nothing else, in a reviewed module
/// (<see cref="RegistryModules"/>), and nothing outside that module builds or registers an <see cref="InvariantEntry"/> or an
/// <see cref="IReferenceFactLoader"/>. A registry built from another list would judge a load by fewer rules than the reviewed ones.
/// </summary>
/// <remarks>
/// <para><b>What is read.</b> The compiled code (<see cref="IlCallScan"/>) of
/// <see cref="EventWriterOnlyColumnsRefusalOnlyGuardTests.ProductionAssemblies"/>, which
/// <see cref="TheScan_CoversEveryAssemblyThatCanNameTheRegistry"/> proves is every production assembly that references
/// <c>Spaarke.Dataverse</c>, and, for the first argument, the source of <c>src/server</c> as syntax.</para>
/// <list type="number">
/// <item><b>Construction.</b> Each construction is in a registry module, in a body that reads <see cref="RecordInvariants.Entries"/>, and is
/// spelled <c>new RecordInvariantRegistry(RecordInvariants.Entries, …)</c>: the list itself, not a copy, a filter or a variable. The number
/// spelled so equals the number compiled, so an alias or a target-typed <c>new(…)</c> cannot hide one.</item>
/// <item><b>DI.</b> A registration of the registry (or of <see cref="IRecordInvariantRegistry"/>) passes a factory or an instance: the
/// container never builds it, because it would take its entries from the container. No registration of an entry, and none of a loader
/// outside a registry module, by a generic argument or by <c>typeof</c>. Resolving is free.</item>
/// <item><b>Around it.</b> Only <see cref="RecordInvariants"/> and the IP module's list (<see cref="EntryLists"/>) build an
/// <see cref="InvariantEntry"/>, only a registry module or the IP module's loader types (<see cref="LoaderBuilders"/>) build a loader, and <see cref="RecordInvariantRegistry"/> is the only production <see cref="IRecordInvariantRegistry"/>.</item>
/// </list>
/// <para><b>Known limits.</b> A type found by reflection or by an assembly-scanning registration is not seen. That the loaders of a module
/// fill every fact the entries need is the module's own test. Enforced by: this ArchTest (CI and the Stop hook).</para>
/// </remarks>
public class RecordInvariantRegistrySourceGuardTests
{
    /// <summary>
    /// The types that may build the registry and its fact loaders, by full name, each with its reason.
    /// Another host that builds the registry is added in the same change, reviewed by uac-r2.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> RegistryModules = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Onboarding.Job.Stages.Rows.RecordRuleRegistries"] =
            "The record rules of an onboarding run (data-onboarding task 034 slice 8b): the full registry and the one without the owner's two facts.",
    };

    /// <summary>
    /// spaarke-ip-module-r1 task 029e: the IP module's own entry list. No registry takes it: a registry is built from
    /// <see cref="RecordInvariants.Entries"/> itself (the source rule below), so these entries reach a load only by being added there,
    /// reviewed by uac-r2. Exact types, never a namespace.
    /// </summary>
    private static readonly IReadOnlySet<Type> EntryLists = new HashSet<Type> { typeof(RecordInvariants), typeof(InvariantEntry), typeof(IpInvariants) };

    /// <summary>
    /// The IP module's loaders, which its own write paths run without a registry (spaarke-ip-module-r1 task 029e). They fill facts and hold no
    /// entry. Exact types; the registration of a loader is still found, in these too.
    /// </summary>
    private static readonly IReadOnlySet<Type> LoaderBuilders = new HashSet<Type>
    {
        typeof(IpNumberingFactLoaders), typeof(IpRegistrySetLoaders), typeof(IpRuleFactLoaders),
    };

    private static readonly Lazy<Type[]> ProductionTypes = new(() =>
        [.. EventWriterOnlyColumnsRefusalOnlyGuardTests.ProductionAssemblies.SelectMany(a => a.GetTypes())]);

    private static readonly MethodInfo EntriesGetter = typeof(RecordInvariants).GetProperty(nameof(RecordInvariants.Entries))!.GetMethod!;

    private static readonly Regex TheEntries = new(@"^(?:global::)?(?:\w+\.)*RecordInvariants\.Entries$", RegexOptions.CultureInvariant);

    // ── The compiled rules ───────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The members that construct the registry, one item per construction.</summary>
    internal static List<string> Constructions(IReadOnlyCollection<Type> types) =>
        [.. IlCallScan.MethodReferences(types)
            .Where(r => r.Target.IsConstructor && r.Target.DeclaringType == typeof(RecordInvariantRegistry))
            .Select(r => Member(r.Caller, r.CallerMethod))];

    /// <summary>Every breach of the rules in the compiled code of <paramref name="types"/>.</summary>
    internal static List<string> CompiledViolations(IReadOnlyCollection<Type> types, IReadOnlyCollection<string> modules)
    {
        var found = new List<string>();
        foreach (var (caller, method, target) in IlCallScan.MethodReferences(types))
        {
            var member = Member(caller, method);
            var type = IlCallScan.Outermost(caller);
            var inAModule = modules.Contains(type.FullName);
            if (target.IsConstructor)
            {
                if (target.DeclaringType == typeof(RecordInvariantRegistry))
                {
                    if (!inAModule)
                    {
                        found.Add($"{member} builds the registry outside a registry module");
                    }

                    if (!IlCallScan.ReferencedMethods(method).Any(EntriesGetter.HasSameMetadataDefinitionAs))
                    {
                        found.Add($"{member} builds the registry without reading RecordInvariants.Entries");
                    }
                }
                else if (target.DeclaringType == typeof(InvariantEntry) && !EntryLists.Contains(type))
                {
                    found.Add($"{member} builds an InvariantEntry");
                }
                else if (!inAModule && !LoaderBuilders.Contains(type) && IsALoader(target.DeclaringType) && !target.DeclaringType!.IsAbstract)
                {
                    found.Add($"{member} builds the fact loader {target.DeclaringType.Name} outside a registry module");
                }
            }
            else if (IsARegistration(target))
            {
                var named = target.GetGenericArguments();
                if (named.Any(Holds<InvariantEntry>))
                {
                    found.Add($"{member} registers an InvariantEntry");
                }

                if (!inAModule && named.Any(HoldsALoader))
                {
                    found.Add($"{member} registers a fact loader outside a registry module");
                }

                if (named.Any(IsTheRegistry) && !TakesAFactoryOrAnInstance(target, named))
                {
                    found.Add($"{member} lets the container build the registry");
                }
            }
        }

        foreach (var type in types)
        {
            foreach (var body in IlCallScan.DeclaredBodies(type))
            {
                foreach (var named in TypesByToken(body).Where(t => t != type && (IsTheRegistry(t) || Holds<InvariantEntry>(t) || HoldsALoader(t))))
                {
                    found.Add($"{Member(type, body)} names typeof({named.Name})");
                }
            }
        }

        found.AddRange(types
            .Where(t => t is { IsInterface: false } && t != typeof(RecordInvariantRegistry) && typeof(IRecordInvariantRegistry).IsAssignableFrom(t))
            .Select(t => $"{t.FullName} is a second IRecordInvariantRegistry"));
        return [.. found.Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>A generic method of the DI extensions that is not a resolve: a registration, or <c>ActivatorUtilities</c>.</summary>
    private static bool IsARegistration(MethodBase target) =>
        target is { IsGenericMethod: true, DeclaringType: { } declaring }
        && declaring.Namespace?.StartsWith("Microsoft.Extensions.DependencyInjection", StringComparison.Ordinal) == true
        && declaring != typeof(ServiceProviderServiceExtensions) && declaring != typeof(ServiceProviderKeyedServiceExtensions);

    /// <summary>Whether a registration is given the object, or the code that makes it. <c>ActivatorUtilities</c> never is.</summary>
    private static bool TakesAFactoryOrAnInstance(MethodBase registration, Type[] named) =>
        registration.DeclaringType != typeof(ActivatorUtilities)
        && registration.GetParameters().Any(p => typeof(Delegate).IsAssignableFrom(p.ParameterType) || named.Contains(p.ParameterType));

    private static bool IsTheRegistry(Type type) => type == typeof(RecordInvariantRegistry) || type == typeof(IRecordInvariantRegistry);

    private static bool IsALoader(Type? type) => type is not null && typeof(IReferenceFactLoader).IsAssignableFrom(type);

    private static bool HoldsALoader(Type type) => Parts(type).Any(IsALoader);

    private static bool Holds<T>(Type type) => Parts(type).Contains(typeof(T));

    /// <summary>A type with its element type and its generic arguments, at any depth (<c>IEnumerable&lt;InvariantEntry&gt;</c>).</summary>
    private static IEnumerable<Type> Parts(Type type) =>
        new[] { type }
            .Concat(type.HasElementType ? Parts(type.GetElementType()!) : [])
            .Concat(type.IsGenericType ? type.GetGenericArguments().SelectMany(Parts) : []);

    /// <summary>The types a body names by <c>typeof</c>.</summary>
    private static IEnumerable<Type> TypesByToken(MethodBase body) =>
        IlCallScan.Instructions(body)
            .Where(i => i.OpCode == OpCodes.Ldtoken && (i.Operand >> 24) is 0x01 or 0x02 or 0x1B)
            .Select(i => IlCallScan.Resolve(body, i.Operand, (module, token, ta, ma) => module.ResolveType(token, ta, ma)))
            .OfType<Type>();

    private static string Member(Type caller, MethodBase method) =>
        $"{IlCallScan.Outermost(caller).FullName}.{IlCallScan.SourceMethodName(caller, method)}";

    // ── The source rule: the first argument is the list itself ───────────────────────────────────────────────────────────────────────────

    /// <summary>The constructions of the registry spelled in <paramref name="source"/>: how many take the entries themselves, and the others.</summary>
    internal static (int FromTheEntries, List<string> Others) Spelled(string file, string source)
    {
        var fromTheEntries = 0;
        var others = new List<string>();
        foreach (var creation in CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot()
                     .DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                     .Where(c => c.Type.ToString().Split('.', ':')[^1].Trim() == nameof(RecordInvariantRegistry)))
        {
            var arguments = creation.ArgumentList?.Arguments;
            var entries = arguments?.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == "entries") ?? arguments?.FirstOrDefault();
            if (entries is not null && entries.NameColon?.Name.Identifier.Text is null or "entries" && TheEntries.IsMatch(entries!.Expression.ToString()))
            {
                fromTheEntries++;
            }
            else
            {
                others.Add($"{file}:{creation.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: builds the registry from '{entries?.Expression}'");
            }
        }

        return (fromTheEntries, others);
    }

    // ── The guard ────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Merge condition 3: production builds the invariant registry from RecordInvariants.Entries only, and registers no entry or loader around it")]
    public void TheRegistry_IsBuiltFromTheReviewedEntriesOnly()
    {
        var types = ProductionTypes.Value;
        var violations = CompiledViolations(types, [.. RegistryModules.Keys]);
        var constructions = Constructions(types);
        var spelled = SourceScan.ServerSourceFiles()
            .Select(f => (File: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f)))
            .Where(f => f.Text.Contains(nameof(RecordInvariantRegistry), StringComparison.Ordinal))
            .Select(f => Spelled(f.File, f.Text))
            .ToList();
        violations.AddRange(spelled.SelectMany(s => s.Others));
        if (spelled.Sum(s => s.FromTheEntries) != constructions.Count)
        {
            violations.Add($"{constructions.Count} construction(s) are compiled ({string.Join(", ", constructions)}) and "
                + $"{spelled.Sum(s => s.FromTheEntries)} are spelled new RecordInvariantRegistry(RecordInvariants.Entries, …)");
        }

        violations.AddRange(RegistryModules.Keys
            .Where(module => !constructions.Any(c => c.StartsWith(module + ".", StringComparison.Ordinal)))
            .Select(module => $"{module} is listed as a registry module and builds no registry"));

        Assert.True(violations.Count == 0,
            "The invariant registry is built from RecordInvariants.Entries, in a module listed here (uac-r2): new RecordInvariantRegistry("
            + "RecordInvariants.Entries, loaders). A rule is added to RecordInvariants, a loader in the registry module:\n" + string.Join("\n", violations));
    }

    [Fact(DisplayName = "Merge conditions 2 and 3: the compiled scan covers every production assembly that can name the invariant registry, the onboarding job among them")]
    public void TheScan_CoversEveryAssemblyThatCanNameTheRegistry()
    {
        var home = typeof(RecordInvariantRegistry).Assembly.GetName().Name!;
        var canNameIt = RouteAuthorizationGuardTests.ServerProductionAssemblies()
            .Where(a => a.Assembly == home || ReferencesOf(a.Path).Contains(home)).Select(a => a.Assembly).ToList();
        var scanned = EventWriterOnlyColumnsRefusalOnlyGuardTests.ProductionAssemblies.Select(a => a.GetName().Name!).ToList();

        Assert.Subset(canNameIt.ToHashSet(StringComparer.Ordinal), new HashSet<string>(["Sprk.Bff.Api", "Sprk.Onboarding.Job", home]));
        Assert.Empty(canNameIt.Except(scanned));
        Assert.Contains(IlCallScan.MethodReferences(ProductionTypes.Value), r => r.Target.HasSameMetadataDefinitionAs(EntriesGetter)); // the bodies are read
    }

    private static HashSet<string> ReferencesOf(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        return [.. reader.AssemblyReferences.Select(h => reader.GetString(reader.GetAssemblyReference(h).Name))];
    }

    // ── Controls ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Merge condition 3 control (must fire): each way around the reviewed entries, by the member that takes it")]
    [InlineData(nameof(RegistrySourceFixture.FromAnotherList), "without reading RecordInvariants.Entries")]
    [InlineData(nameof(RegistrySourceFixture.TargetTyped), "without reading RecordInvariants.Entries")]
    [InlineData(nameof(RegistrySourceFixture.LetsTheContainerBuildIt), "lets the container build the registry")]
    [InlineData(nameof(RegistrySourceFixture.LetsTheContainerBuildItKeyed), "lets the container build the registry")]
    [InlineData(nameof(RegistrySourceFixture.ActivatesIt), "lets the container build the registry")]
    [InlineData(nameof(RegistrySourceFixture.BuildsAnEntry), "builds an InvariantEntry")]
    [InlineData(nameof(RegistrySourceFixture.RegistersAnEntry), "registers an InvariantEntry")]
    [InlineData(nameof(RegistrySourceFixture.RegistersAListOfEntries), "registers an InvariantEntry")]
    [InlineData(nameof(RegistrySourceFixture.RegistersByType), "names typeof(InvariantEntry)")]
    [InlineData(nameof(RegistrySourceFixture.RegistersTheRegistryByType), "names typeof(RecordInvariantRegistry)")]
    public void Control_AWayAroundTheEntries_IsFound_EvenInAModule(string member, string breach) =>
        Assert.Contains(FixtureViolations(typeof(RegistrySourceFixture), [typeof(RegistrySourceFixture).FullName!]),
            v => v.Contains($".{member}", StringComparison.Ordinal) && v.Contains(breach, StringComparison.Ordinal));

    [Fact(DisplayName = "Merge condition 3 control: a module builds the registry and its loaders when it is listed (must not fire), and not when it is not (must fire)")]
    public void Control_TheModuleIsListed()
    {
        var module = typeof(RegistryModuleFixture);

        Assert.Empty(FixtureViolations(module, [module.FullName!]));

        var unlisted = FixtureViolations(module, []);
        Assert.Contains(unlisted, v => v.Contains("builds the registry outside a registry module", StringComparison.Ordinal));
        Assert.Contains(unlisted, v => v.Contains("builds the fact loader MappingPlanLoader", StringComparison.Ordinal));
        Assert.Contains(unlisted, v => v.Contains("registers a fact loader", StringComparison.Ordinal));
        Assert.Single(Constructions([.. IlCallScan.WithNested(module)]));
    }

    [Fact(DisplayName = "Merge condition 3 control: a second registry implementation is found (must fire); reading the entries and resolving the registry are not (must not fire)")]
    public void Control_ASecondRegistry_AndAReader()
    {
        Assert.Equal([$"{typeof(PassThroughRegistryFixture).FullName} is a second IRecordInvariantRegistry"], FixtureViolations(typeof(PassThroughRegistryFixture), []));
        Assert.Empty(FixtureViolations(typeof(RegistryReaderFixture), []));
    }

    [Fact(DisplayName = "Merge condition 3 control: each IP type excepted by name still builds what it is excepted for")]
    public void Control_TheIpExceptions_AreLive()
    {
        var builds = IlCallScan.MethodReferences(ProductionTypes.Value).Where(r => r.Target.IsConstructor)
            .Select(r => (By: IlCallScan.Outermost(r.Caller), Built: r.Target.DeclaringType!)).ToHashSet();

        Assert.Contains((typeof(IpInvariants), typeof(InvariantEntry)), builds);
        Assert.All(LoaderBuilders, type => Assert.Contains(builds, b => b.By == type && IsALoader(b.Built)));
    }

    [Theory(DisplayName = "Merge condition 3 control: only the list itself counts as the first argument")]
    [InlineData("new RecordInvariantRegistry(RecordInvariants.Entries, loaders)", true)]
    [InlineData("new Spaarke.Dataverse.Invariants.RecordInvariantRegistry(Spaarke.Dataverse.Invariants.RecordInvariants.Entries, [])", true)]
    [InlineData("new RecordInvariantRegistry(loaders: loaders, entries: RecordInvariants.Entries)", true)]
    [InlineData("new RecordInvariantRegistry(RecordInvariants.Entries.Where(e => e.Order > 1), loaders)", false)]
    [InlineData("new RecordInvariantRegistry([.. RecordInvariants.Entries, extra], loaders)", false)]
    [InlineData("new RecordInvariantRegistry(entries, loaders)", false)]
    [InlineData("new RecordInvariantRegistry(IpInvariants.Entries, loaders)", false)]
    [InlineData("new RecordInvariantRegistry([.. RecordInvariants.Entries, .. IpInvariantRegistration.Entries], loaders)", false)]
    [InlineData("new RecordInvariantRegistry(MyRecordInvariants.Entries, loaders)", false)]
    [InlineData("new RecordInvariantRegistry([], loaders)", false)]
    public void Control_TheFirstArgument(string construction, bool fromTheEntries)
    {
        var (counted, others) = Spelled("Host.cs", $"class C {{ object M() => {construction}; }}");

        Assert.Equal(fromTheEntries ? (1, 0) : (0, 1), (counted, others.Count));
    }

    private static List<string> FixtureViolations(Type fixture, IReadOnlyCollection<string> modules) =>
        CompiledViolations([.. IlCallScan.WithNested(fixture)], modules);
}

/// <summary>Compiled must-fire fixtures for <see cref="RecordInvariantRegistrySourceGuardTests"/>: one way around the reviewed entries each. Never called.</summary>
internal static class RegistrySourceFixture
{
    internal static IRecordInvariantRegistry FromAnotherList(List<InvariantEntry> entries) => new RecordInvariantRegistry(entries, []);

    internal static void TargetTyped(List<InvariantEntry> entries, Action<RecordInvariantRegistry> use)
    {
        RecordInvariantRegistry registry = new(entries, []);
        use(registry);
    }

    internal static void LetsTheContainerBuildIt(IServiceCollection services) =>
        services.AddSingleton<IRecordInvariantRegistry, RecordInvariantRegistry>();

    internal static void LetsTheContainerBuildItKeyed(IServiceCollection services) => services.AddKeyedScoped<RecordInvariantRegistry>("load");

    internal static object ActivatesIt(IServiceProvider services) => ActivatorUtilities.CreateInstance<RecordInvariantRegistry>(services);

    internal static object BuildsAnEntry() => new InvariantEntry("sprk_matter", 1, new DerivationSnapshotFixture.DeclaresNothing());

    internal static void RegistersAnEntry(IServiceCollection services) => services.AddSingleton(RecordInvariants.Entries[0]);

    internal static void RegistersAListOfEntries(IServiceCollection services) =>
        services.AddSingleton<IEnumerable<InvariantEntry>>(_ => RecordInvariants.Entries.Take(1));

    internal static void RegistersByType(IServiceCollection services) => services.AddSingleton(typeof(InvariantEntry), RecordInvariants.Entries[0]);

    internal static void RegistersTheRegistryByType(IServiceCollection services) =>
        services.AddSingleton(typeof(IRecordInvariantRegistry), typeof(RecordInvariantRegistry));
}

/// <summary>A well-formed registry module, for <see cref="RecordInvariantRegistrySourceGuardTests"/>. Never called.</summary>
internal static class RegistryModuleFixture
{
    internal static void Register(IServiceCollection services, MappingPlanSource plans)
    {
        services.AddSingleton<IReferenceFactLoader>(_ => new MappingPlanLoader(plans));
        services.AddSingleton<IReferenceFactLoader, MappingParentLoader>();
        services.AddSingleton<IRecordInvariantRegistry>(sp =>
            new RecordInvariantRegistry(RecordInvariants.Entries, sp.GetServices<IReferenceFactLoader>()));
    }
}

/// <summary>A registry that lets every row through, for <see cref="RecordInvariantRegistrySourceGuardTests"/>. Never called.</summary>
internal sealed class PassThroughRegistryFixture : IRecordInvariantRegistry
{
    public RecordTableAdmission GetTableAdmission(string tableLogicalName) => RecordTableAdmission.Admitted;

    public Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
        string tableLogicalName, IReadOnlyList<InvariantRow> rows, InvariantWriteContext context, CancellationToken ct = default) =>
        throw new NotSupportedException();
}

/// <summary>Must-not-fire: reads the entries, resolves the registry and registers another service. Never called.</summary>
internal static class RegistryReaderFixture
{
    internal static int Reads() => RecordInvariants.Entries.Count(entry => entry.Order > 1);

    internal static IRecordInvariantRegistry Resolves(IServiceProvider services) => services.GetRequiredService<IRecordInvariantRegistry>();

    internal static void RegistersAnother(IServiceCollection services) =>
        services.AddSingleton(sp => new Lazy<int>(() => sp.GetRequiredService<ILoggerFactory>().GetHashCode()));
}
