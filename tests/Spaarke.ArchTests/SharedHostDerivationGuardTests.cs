using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// bff-test-host-sharing-r1 FR-11 (task 003; design section 4.7): a test class that takes a shared-host fixture derives from
/// <c>SharedHostTest&lt;TFixture&gt;</c>.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> A shared host keeps its state between tests. <c>SharedHostTest&lt;T&gt;</c> is what resets that state before each
/// test (<c>SharedHostFixture.BeginTest</c>) and what fails a test loudly when two tests of the class overlap
/// (<c>SharedHostOverlapException</c>). A class that takes the fixture without deriving from it gets neither: its tests see the
/// previous test's mocks, slots and cache entries, and the failure shows up in whichever test runs second, in an order that
/// changes between runs. Nothing about the class looks wrong in review, so this is a guard rather than a convention.</para>
/// <para><b>Enforced by:</b> this source scan (CI and the Stop hook; a structural fitness function, ADR-038 Amendment A1). It reads each <c>.cs</c> file through <see cref="SourceScan.ReadText"/>
/// and parses it as a C# syntax tree (no semantic model), so the base list, constructors and attributes are read exactly. Rules:</para>
/// <list type="bullet">
/// <item>A <b>shared-host fixture type</b> is <c>SharedHostFixture</c>, <c>ISharedHostFixture</c>, or any class that lists one of them, or another
/// shared-host fixture type, in its base list, to any depth (task 001: a factory is <c>XFactory : WebApplicationFactory&lt;Program&gt;,
/// ISharedHostFixture</c>, and a class derived from a base factory that implements it is one too). A fixture type is identified by
/// namespace and nested path: a reference is resolved against the referring class's nested types, each enclosing class and namespace,
/// and the file's namespace <c>using</c>s, so two classes named <c>Fixture</c> stay apart; a reference that does not resolve to a scanned
/// type falls back to its simple name.</item>
/// <item>A <b>consumer</b> is a class that names a shared-host fixture type as the argument of <c>IClassFixture&lt;T&gt;</c> or
/// <c>ICollectionFixture&lt;T&gt;</c> in its base list, or takes one as a constructor (or primary-constructor) parameter and is
/// recognisably a test class (it has a <c>[Fact]</c>/<c>[Theory]</c>-style method, a <c>[Collection]</c> attribute, or a fixture interface).
/// A <c>[CollectionDefinition]</c> marker and the fixture types themselves are not consumers.</item>
/// <item>A consumer must <b>derive from <c>SharedHostTest&lt;T&gt;</c></b>, directly or through a base class that does. Partial declarations of a
/// class are merged first, so a base list or fixture interface in one file counts for the whole class.</item>
/// </list>
/// <para><b>Scope.</b> <see cref="SharedHostGuardScope.Roots"/>: <c>tests/unit/Sprk.Bff.Api.Tests</c> and the KEEP folders compiled into it.</para>
/// <para><b>Today's tree</b> has one consumer (<c>SharedHostTestLifetimeControlTests</c>, task 001) and no violation, so there is no
/// allowlist. Conversion tasks (010-051) add consumers; each derives as it converts.</para>
/// <para><b>Known limits (K-class).</b> No semantic model: a fixture reference that resolves to no scanned type by the lookup above
/// (a <c>global using</c>, a nested type inherited from a base class) falls back to its simple name, and the "derives" test matches base
/// classes by simple name (lenient: it passes if any class of that name derives). A fixture reached only through a generic argument or an alias is not
/// seen. A test class whose fixture is injected some other way (a static, a service locator) is not a consumer. A class that cannot derive
/// because it already has another base class makes that base derive from <c>SharedHostTest&lt;T&gt;</c> instead.</para>
/// <para><b>Maintenance procedure.</b></para>
/// <list type="number">
/// <item>On a failure, make the class derive from <c>SharedHostTest&lt;TFixture&gt;</c> and pass the fixture to <c>base(fixture)</c>; do not
/// add an exemption. If the class has its own base class, make that base class derive from it.</item>
/// <item>If the fixture contract changes (task 001 shapes: <c>ISharedHostFixture</c>, <c>SharedHostFixture</c>, <c>SharedHostTest&lt;T&gt;</c>), change
/// <see cref="FixtureSeeds"/> and <see cref="BaseTestName"/> with it, and a row in <see cref="MustFire"/> / <see cref="MustNotFire"/>.</item>
/// <item>The vacuity control (<see cref="TheScanSeesTheBuildingBlocksAndAConsumer"/>) fails if the scan stops seeing the building blocks
/// or a consumer; fix the scan, do not lower the floor.</item>
/// </list>
/// An allowlist is added only on an owner decision, as a dictionary of repo-relative path to written reason and ADR citation (ADR-038 A1),
/// with a stale-entry check like <see cref="SharedHostProcessLocalGuardTests"/>.
/// </remarks>
public sealed class SharedHostDerivationGuardTests
{
    /// <summary>The names every shared-host fixture type derives from (task 001).</summary>
    private static readonly string[] FixtureSeeds = ["ISharedHostFixture", "SharedHostFixture"];

    /// <summary>The base class a consumer derives from (task 001).</summary>
    private const string BaseTestName = "SharedHostTest";

    internal sealed record Analysis(IReadOnlyList<string> Offenders, IReadOnlySet<string> FixtureTypes, IReadOnlySet<string> AllTypes, int Consumers);

    /// <summary>A type as written in source: its last name segment and the segments before it (empty when unqualified).</summary>
    private sealed record TypeRef(string Name, string[] Qualifier)
    {
        public string Written => Qualifier.Length == 0 ? Name : $"{string.Join('.', Qualifier)}.{Name}";
    }

    private sealed class TypeFacts(string key, string name)
    {
        public string Key { get; } = key;
        public string Name { get; } = name;
        public string Path { get; set; } = "";
        public int Line { get; set; }
        public HashSet<string> Bases { get; } = new(StringComparer.Ordinal);
        public List<TypeRef> BaseRefs { get; } = [];
        public List<TypeRef> FixtureArgs { get; } = [];
        public List<TypeRef> CtorParameterTypes { get; } = [];
        public HashSet<string> Usings { get; } = new(StringComparer.Ordinal);
        public bool HasTestMethod { get; set; }
        public bool HasCollectionAttribute { get; set; }
        public bool IsCollectionDefinition { get; set; }
    }

    [Fact]
    public void EveryClassUsingASharedHostFixtureDerivesFromSharedHostTest()
    {
        var analysis = Analyze(SharedHostGuardScope.Files);

        Assert.True(analysis.Offenders.Count == 0,
            "A test class takes a shared-host fixture without deriving from SharedHostTest<TFixture>, so nothing resets the shared "
            + "host's state before each of its tests and nothing fails when two of its tests overlap. Derive from it:\n\n"
            + "    public sealed class XTests : SharedHostTest<XFactory>, IClassFixture<XFactory>\n"
            + "    {\n"
            + "        public XTests(XFactory fixture) : base(fixture) { }\n"
            + "    }\n\n"
            + "(a class with its own base class: make that base derive from SharedHostTest<TFixture>). See "
            + "projects/bff-test-host-sharing-r1/notes/task-001-sharedhost-building-blocks.md.\n\n"
            + string.Join("\n", analysis.Offenders));
    }

    // ---- Controls ------------------------------------------------------------------------------------------------------

    /// <summary>Common planted declarations. The factory base is fictional so no other tests/** scan takes these for a real fixture.</summary>
    private const string Factories = """
        class PlantedFactoryBase { }
        class XFactory : PlantedFactoryBase, ISharedHostFixture { public SharedHostFixture SharedHost => null; }
        class OtherFixture { }
        """;

    public static TheoryData<string, string> MustFire => new()
    {
        { "IClassFixture without the base", Factories + "\nclass T : IClassFixture<XFactory> { }" },
        { "IClassFixture without the base (fact method)", Factories + "\nclass T : IClassFixture<XFactory> { [Fact] public void A() { } }" },
        { "ICollectionFixture consumer through [Collection]", Factories + "\n[Collection(\"c\")] class T { public T(XFactory f) { } }" },
        { "constructor parameter on a test class", Factories + "\nclass T { public T(XFactory f) { } [Fact] public void A() { } }" },
        { "primary-constructor parameter on a test class", Factories + "\nclass T(XFactory f) { [Theory] public void A() { } }" },
        { "fixture reached through a base factory", Factories + "\nclass SubFactory : XFactory { }\nclass T : IClassFixture<SubFactory> { }" },
        { "fixture deriving SharedHostFixture directly", "class Counting : SharedHostFixture { }\nclass T : IClassFixture<Counting> { }" },
        { "a different base class", Factories + "\nclass Helper { }\nclass T : Helper, IClassFixture<XFactory> { }" },
        { "a base class that does not derive", Factories + "\nclass Helper : IClassFixture<XFactory> { }\nclass T : Helper { }" },
        { "qualified IClassFixture", Factories + "\nclass T : Xunit.IClassFixture<XFactory> { }" },
        { "two same-named fixtures: the consumer's own is the shared-host one", SameNamedFixtures(sharedInB: true) },
    };

    /// <summary>
    /// Two nested fixtures named <c>Fixture</c> in two namespaces (11 test classes have one today). Only one implements
    /// <c>ISharedHostFixture</c>; <c>BTests</c> takes its own <c>Fixture</c> unqualified and does not derive from the base.
    /// </summary>
    private static string SameNamedFixtures(bool sharedInB) =>
        "class PlantedFactoryBase { }\n"
        + "namespace PlantedA { class ATests : SharedHostTest<ATests.Fixture>, IClassFixture<ATests.Fixture> { public ATests(Fixture f) : base(f) { } [Fact] public void X() { } "
        + $"public sealed class Fixture{(sharedInB ? "" : " : ISharedHostFixture")} {{ }} }} }}\n"
        + "namespace PlantedB { class BTests : IClassFixture<Fixture> { public BTests(Fixture f) { } [Fact] public void Y() { } "
        + $"public sealed class Fixture{(sharedInB ? " : ISharedHostFixture" : "")} {{ }} }} }}";

    public static TheoryData<string, string> MustNotFire => new()
    {
        { "derives from SharedHostTest", Factories + "\nclass T : SharedHostTest<XFactory>, IClassFixture<XFactory> { public T(XFactory f) : base(f) { } [Fact] public void A() { } }" },
        { "derives through a base class", Factories + "\nabstract class Base : SharedHostTest<XFactory> { protected Base(XFactory f) : base(f) { } }\nclass T : Base, IClassFixture<XFactory> { public T(XFactory f) : base(f) { } }" },
        { "qualified SharedHostTest", Factories + "\nclass T : Tests.SharedHostTest<XFactory>, IClassFixture<XFactory> { }" },
        { "collection member deriving from the base", Factories + "\n[Collection(\"c\")] class T : SharedHostTest<XFactory> { public T(XFactory f) : base(f) { } }" },
        { "collection definition marker", Factories + "\n[CollectionDefinition(\"c\")] class Def : ICollectionFixture<XFactory> { }" },
        { "fixture type itself", Factories + "\nclass Fixture2 : XFactory, IClassFixture<OtherFixture> { }" },
        { "fixture that is not a shared-host fixture", Factories + "\nclass T : IClassFixture<OtherFixture> { public T(OtherFixture f) { } [Fact] public void A() { } }" },
        { "helper that takes the fixture and is no test class", Factories + "\nclass Driver { public Driver(XFactory f) { } public void Run() { } }" },
        { "class that only builds a SharedHostFixture", "class T { [Fact] public void A() { var s = new SharedHostFixture(typeof(T)); } }" },
        { "comment and string mentions", Factories + "\n// class T : IClassFixture<XFactory> { }\nclass T { const string S = \"class U : IClassFixture<XFactory> { }\"; }" },
        { "two same-named fixtures: the consumer's own is not a shared-host one", SameNamedFixtures(sharedInB: false) },
    };

    [Theory]
    [MemberData(nameof(MustFire))]
    public void NegativeControl_AClassUsingTheFixtureWithoutTheBaseIsFlagged(string description, string source)
    {
        var analysis = Analyze([("planted.cs", SharedHostGuardScope.Parse(source))]);

        Assert.True(analysis.Offenders.Count >= 1, $"'{description}' should be flagged but the scan reported nothing.");
        Assert.Contains(analysis.Offenders, o => o.Contains("planted.cs", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(MustNotFire))]
    public void PositiveControl_SanctionedShapesAreNotFlagged(string description, string source)
    {
        var analysis = Analyze([("planted.cs", SharedHostGuardScope.Parse(source))]);

        Assert.True(analysis.Offenders.Count == 0, $"'{description}' is a sanctioned shape but was flagged: {string.Join("; ", analysis.Offenders)}");
    }

    [Fact]
    public void PositiveControl_PartialDeclarationsAreMergedAcrossFiles()
    {
        // The fixture interface is in one file and the base class in another (tests do this: AccessCacheInvalidationTests).
        var derives = Analyze(
        [
            ("a.cs", SharedHostGuardScope.Parse(Factories + "\npartial class T : SharedHostTest<XFactory> { }")),
            ("b.cs", SharedHostGuardScope.Parse("partial class T : IClassFixture<XFactory> { [Fact] public void A() { } }")),
        ]);
        var missing = Analyze(
        [
            ("a.cs", SharedHostGuardScope.Parse(Factories + "\npartial class T { }")),
            ("b.cs", SharedHostGuardScope.Parse("partial class T : IClassFixture<XFactory> { [Fact] public void A() { } }")),
        ]);

        Assert.Empty(derives.Offenders);
        Assert.Single(missing.Offenders);
    }

    [Fact]
    public void PositiveControl_SameNamedFixturesInTwoFilesAreKeptApart()
    {
        // The real tree's shape: file-scoped namespaces, one file each, a shared-host Fixture in one and a plain Fixture in the
        // other. Matched by simple name, BTests would be flagged for a fixture it does not use.
        var analysis = Analyze(
        [
            ("a.cs", SharedHostGuardScope.Parse(
                "namespace PlantedA;\nclass ATests : SharedHostTest<ATests.Fixture>, IClassFixture<ATests.Fixture> { public ATests(Fixture f) : base(f) { } [Fact] public void X() { } "
                + "public sealed class Fixture : ISharedHostFixture { } }")),
            ("b.cs", SharedHostGuardScope.Parse(
                "namespace PlantedB;\nclass BTests : IClassFixture<Fixture> { public BTests(Fixture f) { } [Fact] public void Y() { } public sealed class Fixture { } }")),
        ]);

        Assert.True(analysis.Offenders.Count == 0, "BTests uses its own plain Fixture but was flagged: " + string.Join("; ", analysis.Offenders));
        Assert.Contains("PlantedA.ATests.Fixture", analysis.FixtureTypes);
        Assert.DoesNotContain("PlantedB.BTests.Fixture", analysis.FixtureTypes);
        Assert.Equal(1, analysis.Consumers);
    }

    [Fact]
    public void NegativeControl_TheReportNamesTheClassTheFileAndTheFixture()
    {
        var analysis = Analyze([("planted.cs", SharedHostGuardScope.Parse(Factories + "\nnamespace Planted.Area { class T : IClassFixture<XFactory> { } }"))]);

        var offender = Assert.Single(analysis.Offenders);
        Assert.Contains("planted.cs:", offender, StringComparison.Ordinal);
        Assert.Contains("Planted.Area.T", offender, StringComparison.Ordinal);
        Assert.Contains("XFactory", offender, StringComparison.Ordinal);
    }

    [Fact]
    public void TheScanSeesTheBuildingBlocksAndAConsumer()
    {
        // Guards against the vacuous pass: if the folders or the parse were wrong, the rule above would be green while checking
        // nothing. Task 001's building blocks and its lifetime control (a real consumer) are in scope today.
        var analysis = Analyze(SharedHostGuardScope.Files);

        Assert.Contains(BaseTestName, analysis.AllTypes);
        Assert.Contains("SharedHostFixture", analysis.AllTypes);
        Assert.True(analysis.Consumers >= 1,
            $"Expected at least one class using a shared-host fixture (SharedHostTestLifetimeControlTests); the scan found {analysis.Consumers}. "
            + "Either the scan no longer reaches the tests (making the rule above vacuous) or the consumer was removed; verify which before lowering this floor.");
        Assert.True(analysis.FixtureTypes.Count >= FixtureSeeds.Length + 1,
            "Expected at least one fixture type besides the seeds (CountingHostFixture).");
    }

    // ---- The scan ------------------------------------------------------------------------------------------------------

    internal static Analysis Analyze(IEnumerable<(string Path, SyntaxTree Tree)> files)
    {
        var types = Collect(files);
        var byName = types.Values.ToLookup(t => t.Name, StringComparer.Ordinal);

        // Shared-host fixture types, by key (namespace + nested path): every class listing a seed, or another shared-host fixture
        // type, as a base, to any depth. A reference is resolved to a key first, so two fixtures of one name in different
        // namespaces or outer classes stay apart; an unresolved reference falls back to its simple name.
        var fixtureKeys = new HashSet<string>(StringComparer.Ordinal);
        bool IsFixture(TypeRef reference, TypeFacts from)
        {
            if (FixtureSeeds.Contains(reference.Name, StringComparer.Ordinal))
            {
                return true;
            }

            return ResolveKey(reference, from, types) is { } key
                ? fixtureKeys.Contains(key)
                : byName[reference.Name].Any(t => fixtureKeys.Contains(t.Key));
        }

        bool changed;
        do
        {
            changed = false;
            foreach (var type in types.Values)
            {
                if (!fixtureKeys.Contains(type.Key) && type.BaseRefs.Any(b => IsFixture(b, type)))
                {
                    fixtureKeys.Add(type.Key);
                    changed = true;
                }
            }
        }
        while (changed);

        // Classes deriving from SharedHostTest<T>, to any depth.
        var derivers = new HashSet<string>(StringComparer.Ordinal) { BaseTestName };
        Close(types, derivers);

        var offenders = new List<string>();
        var consumers = 0;

        foreach (var type in types.Values.OrderBy(t => t.Path, StringComparer.Ordinal).ThenBy(t => t.Line))
        {
            if (fixtureKeys.Contains(type.Key) || type.IsCollectionDefinition)
            {
                continue;
            }

            var isTestClass = type.HasTestMethod || type.HasCollectionAttribute || type.FixtureArgs.Count > 0;
            var used = type.FixtureArgs
                .Concat(isTestClass ? type.CtorParameterTypes : Enumerable.Empty<TypeRef>())
                .Where(r => IsFixture(r, type))
                .Select(r => r.Written)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            if (used.Count == 0)
            {
                continue;
            }

            consumers++;
            if (!type.Bases.Any(derivers.Contains))
            {
                offenders.Add($"{type.Path}:{type.Line}  {type.Key} uses {string.Join(", ", used)} but does not derive from {BaseTestName}<T>");
            }
        }

        var fixtureTypes = new HashSet<string>(FixtureSeeds.Concat(fixtureKeys), StringComparer.Ordinal);
        return new Analysis(offenders, fixtureTypes, types.Values.Select(t => t.Name).ToHashSet(StringComparer.Ordinal), consumers);
    }

    /// <summary>
    /// The key of the scanned type a reference names, looked up as the compiler would within what a syntax tree shows: the nested
    /// types of the referring class and of each enclosing class, then each enclosing namespace (inner first), then the file's
    /// namespace <c>using</c>s. Null when no scanned type matches (an external type, or a name only a semantic model could place).
    /// </summary>
    private static string? ResolveKey(TypeRef reference, TypeFacts from, IReadOnlyDictionary<string, TypeFacts> types)
    {
        var written = reference.Written;
        for (var scope = from.Key; ; scope = scope.LastIndexOf('.') is var dot and >= 0 ? scope[..dot] : "")
        {
            var candidate = scope.Length == 0 ? written : $"{scope}.{written}";
            if (types.ContainsKey(candidate))
            {
                return candidate;
            }

            if (scope.Length == 0)
            {
                break;
            }
        }

        return from.Usings.Select(u => $"{u}.{written}").FirstOrDefault(types.ContainsKey);
    }

    /// <summary>Adds to <paramref name="names"/> every type whose base list names a member of it, until nothing changes.</summary>
    private static void Close(IReadOnlyDictionary<string, TypeFacts> types, HashSet<string> names)
    {
        bool changed;
        do
        {
            changed = false;
            foreach (var type in types.Values)
            {
                if (!names.Contains(type.Name) && type.Bases.Any(names.Contains))
                {
                    names.Add(type.Name);
                    changed = true;
                }
            }
        }
        while (changed);
    }

    private static Dictionary<string, TypeFacts> Collect(IEnumerable<(string Path, SyntaxTree Tree)> files)
    {
        var types = new Dictionary<string, TypeFacts>(StringComparer.Ordinal);

        foreach (var (path, tree) in files)
        {
            foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (!declaration.IsKind(SyntaxKind.ClassDeclaration) && !declaration.IsKind(SyntaxKind.RecordDeclaration))
                {
                    continue;
                }

                var key = QualifiedName(declaration);
                if (!types.TryGetValue(key, out var facts))
                {
                    facts = new TypeFacts(key, declaration.Identifier.ValueText)
                    {
                        Path = path,
                        Line = declaration.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    };
                    types[key] = facts;
                }

                AddBases(declaration, facts);
                AddMembers(declaration, facts);
                AddUsings(declaration, facts);
            }
        }

        return types;
    }

    private static void AddBases(TypeDeclarationSyntax declaration, TypeFacts facts)
    {
        foreach (var baseType in declaration.BaseList?.Types ?? default)
        {
            var (name, arguments) = Simple(baseType.Type);
            if (name is null)
            {
                continue;
            }

            facts.Bases.Add(name);
            if (Ref(baseType.Type) is { } baseRef)
            {
                facts.BaseRefs.Add(baseRef);
            }

            if (name is "IClassFixture" or "ICollectionFixture")
            {
                foreach (var argument in arguments)
                {
                    if (Ref(argument) is { } fixtureRef)
                    {
                        facts.FixtureArgs.Add(fixtureRef);
                    }
                }
            }
        }
    }

    /// <summary>The namespace <c>using</c>s (not aliases, not <c>using static</c>) of the declaration's file and enclosing namespaces.</summary>
    private static void AddUsings(TypeDeclarationSyntax declaration, TypeFacts facts)
    {
        var usings = declaration.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(n => n.Usings)
            .Concat(declaration.SyntaxTree.GetCompilationUnitRoot().Usings);
        foreach (var directive in usings)
        {
            if (directive.Alias is null && directive.StaticKeyword.IsKind(SyntaxKind.None) && directive.Name is { } name)
            {
                facts.Usings.Add(name.ToString());
            }
        }
    }

    /// <summary>A type as written: its last name segment and its qualifier segments (nullable unwrapped; null for other shapes).</summary>
    private static TypeRef? Ref(TypeSyntax type) => type switch
    {
        NullableTypeSyntax nullable => Ref(nullable.ElementType),
        SimpleNameSyntax simple => new TypeRef(simple.Identifier.ValueText, []),
        QualifiedNameSyntax qualified => new TypeRef(qualified.Right.Identifier.ValueText, Segments(qualified.Left)),
        AliasQualifiedNameSyntax alias => Ref(alias.Name),
        _ => null,
    };

    private static string[] Segments(NameSyntax name) => name switch
    {
        QualifiedNameSyntax qualified => [.. Segments(qualified.Left), qualified.Right.Identifier.ValueText],
        AliasQualifiedNameSyntax alias => [alias.Name.Identifier.ValueText],
        SimpleNameSyntax simple => [simple.Identifier.ValueText],
        _ => [],
    };

    private static void AddMembers(TypeDeclarationSyntax declaration, TypeFacts facts)
    {
        var parameterLists = declaration.Members.OfType<ConstructorDeclarationSyntax>().Select(c => c.ParameterList)
            .Concat(declaration.ParameterList is null ? Enumerable.Empty<ParameterListSyntax>() : new[] { declaration.ParameterList });
        foreach (var parameter in parameterLists.SelectMany(list => list.Parameters))
        {
            if (parameter.Type is { } type && Ref(type) is { } typeRef)
            {
                facts.CtorParameterTypes.Add(typeRef);
            }
        }

        foreach (var method in declaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (method.AttributeLists.SelectMany(l => l.Attributes).Select(AttributeName)
                .Any(a => a.EndsWith("Fact", StringComparison.Ordinal) || a.EndsWith("Theory", StringComparison.Ordinal)))
            {
                facts.HasTestMethod = true;
            }
        }

        foreach (var attribute in declaration.AttributeLists.SelectMany(l => l.Attributes).Select(AttributeName))
        {
            facts.HasCollectionAttribute |= attribute == "Collection";
            facts.IsCollectionDefinition |= attribute == "CollectionDefinition";
        }
    }

    /// <summary>Attribute name without namespace and without the <c>Attribute</c> suffix.</summary>
    private static string AttributeName(AttributeSyntax attribute)
    {
        var name = Simple(attribute.Name).Name ?? "";
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    /// <summary>The last name segment of a type, with its type arguments (empty when not generic).</summary>
    private static (string? Name, IReadOnlyList<TypeSyntax> Arguments) Simple(TypeSyntax type) => type switch
    {
        GenericNameSyntax generic => (generic.Identifier.ValueText, generic.TypeArgumentList.Arguments),
        IdentifierNameSyntax identifier => (identifier.Identifier.ValueText, []),
        QualifiedNameSyntax qualified => Simple(qualified.Right),
        AliasQualifiedNameSyntax alias => Simple(alias.Name),
        _ => (null, []),
    };

    /// <summary>Namespace plus nested type path, so two partial parts of one class merge and two classes of one name do not.</summary>
    private static string QualifiedName(TypeDeclarationSyntax declaration)
    {
        var parts = new List<string> { declaration.Identifier.ValueText };
        for (var node = declaration.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case TypeDeclarationSyntax outer:
                    parts.Add(outer.Identifier.ValueText);
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    parts.Add(ns.Name.ToString());
                    break;
            }
        }

        parts.Reverse();
        return string.Join(".", parts);
    }
}
