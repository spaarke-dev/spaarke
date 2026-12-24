using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Data-onboarding task 015 slice 4b (uac-r2 condition 3 and clarification a): <see cref="RecordColumnSets"/> is the ONE source of
/// each shared refusal set. No SET in <c>src/server</c> outside <c>src/server/shared/Spaarke.Dataverse/Invariants</c> may name two
/// or more members of the same shared set, whether it writes them as string literals or as constants whose value is the member.
/// Existing copies are listed in <see cref="Baseline"/> and worked down.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> The BFF's single-record path and the onboarding bulk path read the same sets. A second set of a shared set's
/// members drifts from it silently: a member added to the shared set is refused on one path and not the other.</para>
/// <para><b>Enforced by:</b> this source scan (CI and the Stop hook), over the Roslyn syntax tree of every server file (parsed
/// once). Refusal sets only (uac-r2 clarification a): a <b>set-shaped collection</b> is
/// (1) a <c>new HashSet&lt;string&gt;(…)</c> or <c>new SortedSet&lt;string&gt;(…)</c>, explicit or target-typed (<c>new(…)</c> where the
/// declared type is one), with its initializer and any array or collection expression among its arguments;
/// (2) a <c>.ToHashSet()</c>, <c>.ToFrozenSet()</c> or <c>.ToImmutableHashSet()</c> call on an array or collection expression, or a
/// <c>FrozenSet.Create</c>, <c>FrozenSet.ToFrozenSet</c> or <c>ImmutableHashSet.Create</c> call;
/// (3) an array or collection expression that initializes (or is the expression body of) a field, property or local whose declared
/// type is a set (<c>ISet&lt;&gt;</c>, <c>IReadOnlySet&lt;&gt;</c>, <c>HashSet&lt;&gt;</c>, <c>SortedSet&lt;&gt;</c>, <c>FrozenSet&lt;&gt;</c>,
/// <c>ImmutableHashSet&lt;&gt;</c>);
/// (4) a call to a method declared in <c>src/server</c> with a <c>params</c> parameter that returns a set (<c>Columns(…)</c>,
/// <c>Of(…)</c>), with its arguments, or the array or collection expression that is its one argument.
/// Arrays, lists and strings used for <c>$select</c>, retrieve or fetch are out of scope.
/// An element <b>names</b> a member when it is a string literal equal to it (any case), or a constant whose value is: a
/// <c>const string</c> declared anywhere in <c>src/server</c>, found by name (<c>Name</c>: the same file's first, else the one value
/// every declaration of that name has; <c>Type.Name</c>: the constant of that type), through aliases and <c>+</c> concatenation.
/// Spreads (<c>.. X</c>) name nothing. The shared sets are read from <see cref="RecordColumnSets"/> itself, so a new member is
/// covered at once.</para>
/// <para><b>Ratchet.</b> A copy not in <see cref="Baseline"/> fails; a baseline entry that no longer copies fails too, so the
/// list only shrinks. Controls: a planted set of two literal members fires, as does one of two constant members, in every set shape;
/// a single member, a single constant, a read list (<c>string[]</c>, a <c>ColumnSet</c>, a retrieve's array) and a logger call do
/// not, and the shared file itself is outside the scan.</para>
/// <para><b>Known limits.</b> Syntax only: a <c>static readonly</c> string, a value built at run time, a constant reached through a
/// <c>using</c> alias, a set assigned to a property in an object initializer (its declared type is not in the syntax), and a set
/// built from a list by a helper the rules above do not name are not seen.</para>
/// </remarks>
public sealed class SharedColumnSetNoCopyGuardTests
{
    /// <summary>The one folder allowed to name the members: the shared sets themselves and the rules that read them.</summary>
    internal const string SharedFolder = "src/server/shared/Spaarke.Dataverse/Invariants/";

    // Baseline reasons. Citation for every entry: ADR-038 Amendment A1 (an ArchTests allowlist entry needs a reason and an ADR
    // citation); the decision it follows is uac-r2 condition 3 and clarification (a) for data-onboarding task 015 slice 4b
    // (notes/015-invariant-registry.md), which asks for this ratchet with a baseline of the copies that exist today.

    /// <summary>
    /// Known copies (<c>path | set</c>, repo-relative, forward slashes) and why each stays. Worked down, never added to without the
    /// set owner's decision recorded beside the entry.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> Baseline = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["src/server/api/Sprk.Bff.Api/Api/ExternalAccess/ExternalModuleDataEndpoints.cs | CreatorColumns"] =
            "an external module's readable-column allow-list (what a partner may read), not a refusal set",
        ["src/server/api/Sprk.Bff.Api/Infrastructure/DI/ExternalAccessModule.cs | CreatorColumns"] =
            "a module registration's ReadableColumns allow-list (what a partner may read), not a refusal set",
        ["src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalModuleRegistry.cs | BffOwnedDocumentColumns"] =
            "PointerColumns: the file-pointer columns the external modules withhold from a partner's read",
        ["src/server/api/Sprk.Bff.Api/Services/Access/SecureRootInheritance.Cascade.cs | SecureRootColumns"] =
            "LockedColumns: the secure child columns locked to the parent (AccessFollowsParent), a different rule on different tables",
        ["src/server/api/Sprk.Bff.Api/Services/Ai/Membership/MembershipResolverService.cs | OwnerColumns"] =
            "Platform/PersonOwnershipColumns: which ownership columns confer membership, a classification, not a refusal",
        ["src/server/api/Sprk.Bff.Api/Services/Communication/EmailDocumentWriteGate.cs | DocumentLinkColumns"] =
            "IdentityLinkColumns: the D7 links an email document write gate checks; candidate to read DocumentLinkColumns",
        ["src/server/api/Sprk.Bff.Api/Services/Dataverse/FieldMapping/AccessModelSourceColumns.cs | BffOwnedDocumentColumns"] =
            "Exact: the field-mapping SOURCE refusal (access-model columns may not be mapped from), spanning several tables",
        ["src/server/api/Sprk.Bff.Api/Services/Dataverse/FieldMapping/AccessModelSourceColumns.cs | SecureRootColumns"] =
            "Exact: the field-mapping SOURCE refusal; it names three secure-root columns, not the set",
        ["src/server/api/Sprk.Bff.Api/Services/Dataverse/FieldMapping/EmailDocumentMappingTargets.cs | DocumentLinkColumns"] =
            "AlwaysRefusedColumns: the email-document mapping-target refusal; candidate to read DocumentLinkColumns",
        ["src/server/api/Sprk.Bff.Api/Services/Dataverse/ParentLineage.cs | BffOwnedDocumentColumns"] =
            "AccessColumns[sprk_communicationattachment]: an attachment's drive and item, another table whose columns share the names",
        ["src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.Mapping.cs | BffOwnedDocumentColumns"] =
            "CopyInvariantColumns: the create-time mapping's copy refusal (pointer and binding), a different rule",
        ["src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.Mapping.cs | SecureRootColumns"] =
            "AccessConferringColumns: all five secure-root columns, a literal copy; candidate to read SecureRootColumns",
        ["src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.Repair.cs | SecureRootColumns"] =
            "AccessColumnsNeverMapped: all five secure-root columns, a literal copy; candidate to read SecureRootColumns",
    };

    /// <summary>The shared refusal sets the guard protects, by name.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<string>> SharedSets { get; } = BuildSharedSets();

    private static Dictionary<string, IReadOnlySet<string>> BuildSharedSets()
    {
        var sets = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [nameof(RecordColumnSets.DocumentLinkColumns)] = RecordColumnSets.DocumentLinkColumns,
            [nameof(RecordColumnSets.BffOwnedDocumentColumns)] = RecordColumnSets.BffOwnedDocumentColumns,
            [nameof(RecordColumnSets.SecureRootColumns)] = RecordColumnSets.SecureRootColumns,
            [nameof(RecordColumnSets.ContactAccessColumns)] = RecordColumnSets.ContactAccessColumns,
            [nameof(RecordColumnSets.OrganizationAccessColumns)] = RecordColumnSets.OrganizationAccessColumns,
            [nameof(RecordColumnSets.OwnerColumns)] = RecordColumnSets.OwnerColumns,
            [nameof(RecordColumnSets.CreatorColumns)] = RecordColumnSets.CreatorColumns,

            // Data-onboarding task 015 slice 4c: the new column refusal set. Not listed, by this guard's scope (column refusal sets,
            // uac-r2 clarification a): the TABLE sets R1SearchIndexedTables and R1RecordNumberTablesWithoutKey (like
            // R1SecureRootTables), because any set of table names holding two of matter, project, event and document matches them
            // (15 such sets in src/server on 2026-12-21: chat contexts, signal tables, share synchronisers), none a copy; they are
            // pinned to the BFF instead (SearchIndexColumnsCheckTests, RecordNumberCheckTests). R1RecordNumberPrefixes is a
            // table-to-prefix map, not a set.
            [nameof(RecordColumnSets.SearchIndexColumns)] = RecordColumnSets.SearchIndexColumns,
        };
        foreach (var (table, columns) in RecordColumnSets.BffOwnedCommunicationColumns.OrderBy(e => e.Key, StringComparer.Ordinal))
            sets[$"{nameof(RecordColumnSets.BffOwnedCommunicationColumns)}[{table}]"] = columns;
        return sets;
    }

    internal sealed record SourceFile(string Path, SyntaxNode Root);

    /// <summary>One set-shaped collection that names two or more members of <paramref name="Set"/>.</summary>
    internal sealed record Copy(string Path, string Set, int Line, IReadOnlyList<string> Members)
    {
        internal string Key => $"{Path} | {Set}";
    }

    private static readonly Lazy<IReadOnlyList<SourceFile>> ServerTree = new(() =>
        SourceScan.ServerSourceFiles()
            .Select(f => new SourceFile(SourceScan.Relative(f).Replace('\\', '/'), Parse(SourceScan.ReadText(f)).GetRoot()))
            .ToList());

    private static SyntaxTree Parse(string code) => CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));

    /// <summary>Whether the guard scans <paramref name="path"/> (repo-relative, forward slashes).</summary>
    internal static bool IsScanned(string path) => !path.StartsWith(SharedFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every copy in <paramref name="files"/>, with constants and set-returning params methods found across <paramref name="sources"/>.</summary>
    internal static IReadOnlyList<Copy> Copies(IReadOnlyList<SourceFile> files, IReadOnlyList<SourceFile> sources)
    {
        var constants = new ConstantTable(sources);
        var setMethods = SetParamsMethods(sources);
        var copies = new List<Copy>();
        foreach (var file in files)
        {
            foreach (var (node, elements) in SetCollections(file.Root, setMethods))
            {
                var values = elements
                    .Select(e => constants.Resolve(e, file.Path))
                    .OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (values.Count < 2)
                    continue;

                foreach (var (name, set) in SharedSets)
                {
                    var members = values.Where(set.Contains).ToList();
                    if (members.Count >= 2)
                        copies.Add(new Copy(file.Path, name, node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, members));
                }
            }
        }

        return copies;
    }

    // ── Set shapes ───────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly HashSet<string> SetTypeNames = new(StringComparer.Ordinal)
    {
        "ISet", "IReadOnlySet", "HashSet", "SortedSet", "FrozenSet", "ImmutableHashSet",
    };

    private static readonly HashSet<string> ConstructedSetTypeNames = new(StringComparer.Ordinal) { "HashSet", "SortedSet" };

    private static readonly HashSet<string> ToSetMethods = new(StringComparer.Ordinal) { "ToHashSet", "ToFrozenSet", "ToImmutableHashSet" };

    /// <summary>Whether <paramref name="type"/> names a set type (<see cref="SetTypeNames"/>), qualified, generic or nullable.</summary>
    internal static bool IsSetType(TypeSyntax? type, IReadOnlySet<string>? names = null) =>
        SimpleTypeName(type) is { } name && (names ?? SetTypeNames).Contains(name);

    private static string? SimpleTypeName(TypeSyntax? type) => type switch
    {
        NullableTypeSyntax nullable => SimpleTypeName(nullable.ElementType),
        QualifiedNameSyntax qualified => SimpleTypeName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleTypeName(alias.Name),
        GenericNameSyntax generic => generic.Identifier.Text,
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        _ => null,
    };

    /// <summary>The names of the methods declared in <paramref name="sources"/> with a <c>params</c> parameter that return a set.</summary>
    internal static IReadOnlySet<string> SetParamsMethods(IEnumerable<SourceFile> sources) =>
        sources.SelectMany(f => f.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            .Where(m => IsSetType(m.ReturnType) && m.ParameterList.Parameters.Any(p => p.Modifiers.Any(SyntaxKind.ParamsKeyword)))
            .Select(m => m.Identifier.Text)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>The set-shaped collections of <paramref name="root"/> and the elements each names (spreads excluded).</summary>
    internal static IEnumerable<(SyntaxNode Node, IReadOnlyList<ExpressionSyntax> Elements)> SetCollections(
        SyntaxNode root, IReadOnlySet<string> setMethods)
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                // (1) new HashSet<string>(…) { … } / new SortedSet<string>(…), explicit or target-typed.
                case ObjectCreationExpressionSyntax creation when IsSetType(creation.Type, ConstructedSetTypeNames):
                    yield return (creation, ConstructorElements(creation.ArgumentList, creation.Initializer));
                    break;
                case ImplicitObjectCreationExpressionSyntax implicitCreation when IsSetType(DeclaredTypeOf(implicitCreation), ConstructedSetTypeNames):
                    yield return (implicitCreation, ConstructorElements(implicitCreation.ArgumentList, implicitCreation.Initializer));
                    break;

                // (2) [...].ToHashSet() / new[] { … }.ToFrozenSet(), and FrozenSet.Create / FrozenSet.ToFrozenSet / ImmutableHashSet.Create.
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation
                    when ToSetMethods.Contains(member.Name.Identifier.Text) || IsStaticSetFactory(member):
                    yield return (invocation, IsStaticSetFactory(member)
                        ? ArgumentElements(invocation.ArgumentList)
                        : ElementsOf(member.Expression));
                    break;

                // (4) a params call to a method that returns a set: Columns(a, b), Of(a, b), Columns([a, b]).
                case InvocationExpressionSyntax invocation when InvokedName(invocation) is { } name && setMethods.Contains(name):
                    yield return (invocation, ArgumentElements(invocation.ArgumentList));
                    break;

                // (3) an array or collection expression whose declared target is a set.
                case CollectionExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax
                    when IsSetType(DeclaredTypeOf((ExpressionSyntax)node)):
                    yield return (node, ElementsOf((ExpressionSyntax)node));
                    break;
                case InitializerExpressionSyntax { Parent: EqualsValueClauseSyntax } arrayInitializer
                    when arrayInitializer.IsKind(SyntaxKind.ArrayInitializerExpression) && IsSetType(DeclaredTypeOf(arrayInitializer)):
                    yield return (arrayInitializer, arrayInitializer.Expressions.ToList());
                    break;
            }
        }
    }

    private static bool IsStaticSetFactory(MemberAccessExpressionSyntax member) =>
        SimpleTypeName(member.Expression as TypeSyntax) is "FrozenSet" or "ImmutableHashSet"
        && member.Name.Identifier.Text is "Create" or "ToFrozenSet" or "CreateRange";

    private static string? InvokedName(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        _ => null,
    };

    /// <summary>The declared type of the field, property or local that <paramref name="expression"/> initializes or is the body of.</summary>
    private static TypeSyntax? DeclaredTypeOf(ExpressionSyntax expression) => expression.Parent switch
    {
        EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } } => declaration.Type,
        EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Type,
        ArrowExpressionClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Type,
        _ => null,
    };

    private static IReadOnlyList<ExpressionSyntax> ConstructorElements(ArgumentListSyntax? arguments, InitializerExpressionSyntax? initializer)
    {
        var elements = new List<ExpressionSyntax>();
        if (initializer is not null && initializer.IsKind(SyntaxKind.CollectionInitializerExpression))
            elements.AddRange(initializer.Expressions);
        if (arguments is not null)
            elements.AddRange(arguments.Arguments.SelectMany(a => ElementsOf(a.Expression)));
        return elements;
    }

    /// <summary>A call's arguments, or the elements of its one array or collection-expression argument.</summary>
    private static IReadOnlyList<ExpressionSyntax> ArgumentElements(ArgumentListSyntax arguments) =>
        arguments.Arguments.Count == 1 && ElementsOf(arguments.Arguments[0].Expression) is { Count: > 0 } inner
            ? inner
            : arguments.Arguments.Select(a => a.Expression).ToList();

    /// <summary>The elements of an array or collection expression; none for anything else.</summary>
    private static IReadOnlyList<ExpressionSyntax> ElementsOf(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => ElementsOf(parenthesized.Expression),
        CollectionExpressionSyntax collection => collection.Elements.OfType<ExpressionElementSyntax>().Select(e => e.Expression).ToList(),
        ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.ToList(),
        ImplicitArrayCreationExpressionSyntax implicitArray => implicitArray.Initializer.Expressions.ToList(),
        InitializerExpressionSyntax initializer when initializer.IsKind(SyntaxKind.ArrayInitializerExpression) => initializer.Expressions.ToList(),
        _ => [],
    };

    /// <summary>
    /// The <c>const string</c> declarations of a set of files, resolved by name (<c>Name</c>: the same file's first, else the one
    /// value every declaration has) or by type and name (<c>Type.Name</c>), through aliases and <c>+</c>.
    /// </summary>
    internal sealed class ConstantTable
    {
        private const int MaxDepth = 12;
        private readonly Dictionary<string, List<(string Path, ExpressionSyntax Value)>> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(string Path, ExpressionSyntax Value)>> _byQualified = new(StringComparer.Ordinal);

        internal ConstantTable(IEnumerable<SourceFile> files)
        {
            foreach (var file in files)
            {
                foreach (var field in file.Root.DescendantNodes().OfType<FieldDeclarationSyntax>())
                {
                    if (!field.Modifiers.Any(SyntaxKind.ConstKeyword))
                        continue;
                    var type = (field.Parent as BaseTypeDeclarationSyntax)?.Identifier.Text ?? string.Empty;
                    foreach (var variable in field.Declaration.Variables)
                    {
                        if (variable.Initializer is not { } initializer)
                            continue;
                        Add(_byName, variable.Identifier.Text, (file.Path, initializer.Value));
                        Add(_byQualified, $"{type}.{variable.Identifier.Text}", (file.Path, initializer.Value));
                    }
                }
            }
        }

        internal int Count => _byName.Values.Sum(v => v.Count);

        /// <summary>The string <paramref name="expression"/> stands for in <paramref name="path"/>, or null when it is not a constant.</summary>
        internal string? Resolve(ExpressionSyntax expression, string path) => Resolve(expression, path, 0);

        private string? Resolve(ExpressionSyntax expression, string path, int depth)
        {
            if (depth > MaxDepth)
                return null;

            switch (expression)
            {
                case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                    return literal.Token.ValueText;
                case ParenthesizedExpressionSyntax parenthesized:
                    return Resolve(parenthesized.Expression, path, depth + 1);
                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression):
                    return Resolve(binary.Left, path, depth + 1) is { } left && Resolve(binary.Right, path, depth + 1) is { } right
                        ? left + right
                        : null;
                case IdentifierNameSyntax identifier:
                    return ByName(identifier.Identifier.Text, path, depth);
                case MemberAccessExpressionSyntax member:
                    {
                        var owner = member.Expression switch
                        {
                            IdentifierNameSyntax id => id.Identifier.Text,
                            MemberAccessExpressionSyntax inner => inner.Name.Identifier.Text,
                            _ => null,
                        };
                        return owner is not null && _byQualified.TryGetValue($"{owner}.{member.Name.Identifier.Text}", out var declared)
                            ? Unique(declared, depth)
                            : null;
                    }
                default:
                    return null;
            }
        }

        private string? ByName(string name, string path, int depth)
        {
            if (!_byName.TryGetValue(name, out var declared))
                return null;
            var local = declared.Where(d => d.Path == path).ToList();
            return local.Count > 0 ? Unique(local, depth) : Unique(declared, depth);
        }

        private string? Unique(IReadOnlyList<(string Path, ExpressionSyntax Value)> declared, int depth)
        {
            var values = declared.Select(d => Resolve(d.Value, d.Path, depth + 1)).Distinct(StringComparer.Ordinal).ToList();
            return values.Count == 1 ? values[0] : null;
        }

        private static void Add(Dictionary<string, List<(string, ExpressionSyntax)>> map, string key, (string, ExpressionSyntax) value)
        {
            if (!map.TryGetValue(key, out var list))
                map[key] = list = [];
            list.Add(value);
        }
    }

    // ── The guard ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 015 4b (uac-r2 condition 3): no set outside Spaarke.Dataverse/Invariants copies two members of a shared set, except the listed baseline")]
    public void NoSet_CopiesASharedSet_ExceptTheBaseline()
    {
        var all = ServerTree.Value;
        Assert.True(all.Count > 1000, $"Only {all.Count} server source files were found; the guard would be vacuous.");
        var setMethods = SetParamsMethods(all);
        Assert.True(all.Sum(f => SetCollections(f.Root, setMethods).Count()) > 200,
            "The scan found few set-shaped collections in src/server; the guard would be vacuous.");

        var copies = Copies([.. all.Where(f => IsScanned(f.Path))], all);
        var found = copies.GroupBy(c => c.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var problems = new List<string>();
        foreach (var (key, at) in found.Where(f => !Baseline.ContainsKey(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            problems.Add($"{key}: names {string.Join(", ", at.SelectMany(c => c.Members).Distinct(StringComparer.OrdinalIgnoreCase))} "
                + $"(line {string.Join(", ", at.Select(c => c.Line))}); read the set from Spaarke.Dataverse.Invariants.RecordColumnSets instead of copying it");
        }

        foreach (var (key, reason) in Baseline.Where(b => !found.ContainsKey(b.Key)).OrderBy(b => b.Key, StringComparer.Ordinal))
            problems.Add($"{key} ({reason}): in the baseline but no longer copies the set; remove the entry");

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact(DisplayName = "Task 015 4b: the scan resolves the BFF's own constants (vacuity control)")]
    public void TheScan_ResolvesTheBffConstants()
    {
        var all = ServerTree.Value;
        var constants = new ConstantTable(all);
        Assert.True(constants.Count > 1000, $"Only {constants.Count} constants were found; the resolver would be vacuous.");
        Assert.Contains("Columns", SetParamsMethods(all)); // RecordTableRules.Columns(params string[]) returns a set

        var fixture = Source("Fixture.cs", """
            namespace Fixture;
            internal static class Uses
            {
                internal static readonly IReadOnlySet<string> Names =
                [
                    ExternalDocumentNarrowing.ParentDocumentAttribute,
                    Sprk.Bff.Api.Services.Communication.CrossPathLink.EmailMessageIdAttribute,
                    InheritedAccessPermission.Column,
                    "sprk_" + "name",
                ];
            }
            """);
        var (_, elements) = SetCollections(fixture.Root, new HashSet<string>()).Single();
        Assert.Equal(
            new[] { "sprk_parentdocument", "sprk_emailmessageid", "sprk_accesspermission", "sprk_name" },
            elements.Select(e => constants.Resolve(e, fixture.Path) ?? "<unresolved>").ToArray());
    }

    // ── Controls ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Task 015 4b: a planted SET of two LITERAL members of a shared set fires, in every set shape (must-fire control)")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { \"sprk_parentdocument\", \"SPRK_RelatedCommunication\" };", "DocumentLinkColumns")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = new[] { \"sprk_name\", \"ownerid\", \"owningteam\" };", "OwnerColumns")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = new HashSet<string>([\"sprk_issecure\", \"sprk_containerid\"], StringComparer.OrdinalIgnoreCase);", "SecureRootColumns")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = Of(\"sprk_sentby\", \"sprk_directrecipient\");", "BffOwnedCommunicationColumns[sprk_communication]")]
    [InlineData("internal static readonly object Columns = Of([\"sprk_sentby\", \"sprk_directrecipient\"]);", "BffOwnedCommunicationColumns[sprk_communication]")]
    [InlineData("internal static readonly object Columns = new[] { \"sprk_standinggrant\", \"sprk_accesspermissiongrant\" }.ToFrozenSet();", "OrganizationAccessColumns")]
    [InlineData("internal static readonly object Columns = FrozenSet.Create(StringComparer.Ordinal, \"sprk_standinggrant\", \"sprk_accesspermissiongrant\");", "OrganizationAccessColumns")]
    [InlineData("internal static readonly object Columns = ImmutableHashSet.Create(\"ownerid\", \"owninguser\");", "OwnerColumns")]
    [InlineData("private static readonly HashSet<string> Columns = new(StringComparer.OrdinalIgnoreCase) { \"ownerid\", \"owninguser\" };", "OwnerColumns")]
    [InlineData("internal static FrozenSet<string> Columns { get; } = [\"sprk_threadtype\", \"sprk_isdefaultthread\"];", "BffOwnedCommunicationColumns[sprk_communicationthread]")]
    [InlineData("internal static ISet<string> Columns => new SortedSet<string> { \"sprk_createdbycontact\", \"sprk_requestedby\" };", "CreatorColumns")]
    [InlineData("internal static void M() { IReadOnlySet<string> local = [\"sprk_filepath\", \"sprk_driveitemid\"]; }", "BffOwnedDocumentColumns")]
    [InlineData("internal static void M() { var local = [\"sprk_filepath\", \"sprk_driveitemid\"].ToHashSet(); }", "BffOwnedDocumentColumns")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { \"sprk_ai_search_index\", \"SPRK_SearchIndexName\" };", "SearchIndexColumns")]
    [InlineData("internal static void M() { var local = [\"sprk_ai_search_index\", \"sprk_searchindexname\"].ToHashSet(); }", "SearchIndexColumns")]
    public void TwoLiteralMembers_Fire(string member, string set)
    {
        var fixture = Source("src/server/api/Fixture/Planted.cs", $$"""
            namespace Fixture;
            internal static class Planted
            {
                {{member}}
                private static IReadOnlySet<string> Of(params string[] columns) => columns.ToHashSet();
            }
            """);

        var copies = Copies([fixture], [fixture]);

        Assert.Contains(copies, c => c.Set == set && c.Path == fixture.Path);
    }

    [Fact(DisplayName = "Task 015 4b: a planted SET of two CONSTANT members of a shared set fires, bare and qualified (must-fire control)")]
    public void TwoConstantMembers_Fire()
    {
        var holder = Source("src/server/api/Fixture/Holder.cs", """
            namespace Fixture;
            internal static class Holder
            {
                internal const string Parent = "sprk_parentdocument";
                internal const string Related = Parent2;
                private const string Parent2 = "sprk_relatedcommunication";
                internal const string Creator = "sprk_createdby" + "contact";
            }
            """);
        var planted = Source("src/server/api/Fixture/Planted.cs", """
            namespace Fixture;
            internal static class Planted
            {
                private const string Requester = "sprk_requestedby";
                internal static readonly IReadOnlySet<string> Links = [Holder.Parent, Fixture.Holder.Related];
                internal static readonly IReadOnlySet<string> Creators = new HashSet<string> { Holder.Creator, Requester };
            }
            """);

        var copies = Copies([planted], [holder, planted]);

        Assert.Contains(copies, c => c.Set == "DocumentLinkColumns");
        Assert.Contains(copies, c => c.Set == "CreatorColumns");
    }

    [Fact(DisplayName = "Task 015 4c: a planted SET of the two search-index constants fires, as SearchIndexNameResolver names them (must-fire control)")]
    public void TheSearchIndexConstants_Fire()
    {
        var holder = Source("src/server/api/Fixture/Resolver.cs", """
            namespace Fixture;
            internal static class SearchIndexNameResolver
            {
                internal const string LookupColumn = "sprk_ai_search_index";
                internal const string LegacyTextColumn = "sprk_searchindexname";
            }
            """);
        var planted = Source("src/server/api/Fixture/Planted.cs", """
            namespace Fixture;
            internal static class Planted
            {
                internal static readonly IReadOnlySet<string> Index =
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SearchIndexNameResolver.LookupColumn, SearchIndexNameResolver.LegacyTextColumn };
            }
            """);

        var copies = Copies([planted], [holder, planted]);

        Assert.Contains(copies, c => c.Set == "SearchIndexColumns" && c.Members.Count == 2);
        Assert.Empty(Copies([Planted("internal static readonly IReadOnlySet<string> Columns = [\"sprk_ai_search_index\", \"sprk_name\"];")], [HolderSource]));
    }

    [Theory(DisplayName = "Task 015 4b: a single member, a single constant, two members of DIFFERENT sets, or a logger call does not fire (must-not-fire control)")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = [Holder.Parent, \"sprk_name\"];")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = [Holder.Parent];")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = [\"ownerid\", \"sprk_createdbycontact\"];")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = [Holder.Parent, .. Spaarke.Dataverse.Invariants.RecordColumnSets.DocumentLinkColumns];")]
    [InlineData("internal static readonly IReadOnlySet<string> Columns = [NotAConstant.Parent, \"sprk_relatedcommunication\"];")]
    [InlineData("internal static void M() { Logger.LogError(\"{A} {B}\", Holder.Parent, \"sprk_relatedcommunication\"); }")]
    public void ASingleMember_DoesNotFire(string member)
    {
        Assert.Empty(Copies([Planted(member)], [HolderSource, Planted(member)]));
    }

    [Theory(DisplayName = "Task 015 4b: a read list (a string[] $select, a List, a ColumnSet, a retrieve's array, a select string) naming two members does not fire (must-not-fire control)")]
    [InlineData("internal static readonly string[] SelectColumns = [Holder.Parent, \"sprk_relatedcommunication\"];")]
    [InlineData("internal static readonly string[] SelectColumns = { \"ownerid\", \"owningteam\" };")]
    [InlineData("internal static readonly IReadOnlyList<string> SelectColumns = new[] { \"ownerid\", \"owningteam\" };")]
    [InlineData("internal static void M() { var columns = new List<string> { \"ownerid\", \"owningteam\" }; }")]
    [InlineData("internal static void M() { var query = new QueryExpression(\"sprk_document\") { ColumnSet = new ColumnSet(\"sprk_parentdocument\", \"sprk_relatedcommunication\") }; }")]
    [InlineData("internal static async Task M() { await client.RetrieveAsync(\"sprk_document\", id, new[] { \"sprk_graphdriveid\", \"sprk_graphitemid\" }, ct); }")]
    [InlineData("internal static readonly string Select = string.Join(\",\", \"ownerid\", \"owningteam\");")]
    public void AReadList_DoesNotFire(string member)
    {
        Assert.Empty(Copies([Planted(member)], [HolderSource, Planted(member)]));
    }

    [Fact(DisplayName = "Task 015 4b: the shared file itself names the members, and is outside the scan (must-not-fire control)")]
    public void TheSharedFile_IsOutsideTheScan()
    {
        var shared = ServerTree.Value.Single(f => f.Path == SharedFolder + "RecordColumnSets.cs");

        Assert.NotEmpty(Copies([shared], ServerTree.Value));
        Assert.False(IsScanned(shared.Path));
        Assert.False(IsScanned(SharedFolder + "AppOnlyColumnRule.cs"));
        Assert.True(IsScanned("src/server/api/Sprk.Bff.Api/Services/Dataverse/ParentLineage.cs"));
    }

    private static readonly SourceFile HolderSource = Source("src/server/api/Fixture/Holder.cs", """
        namespace Fixture;
        internal static class Holder { internal const string Parent = "sprk_parentdocument"; }
        """);

    private static SourceFile Planted(string member) => Source("src/server/api/Fixture/Planted.cs", $$"""
        namespace Fixture;
        internal static class Planted
        {
            {{member}}
        }
        """);

    private static SourceFile Source(string path, string code) => new(path, Parse(code).GetRoot());
}
