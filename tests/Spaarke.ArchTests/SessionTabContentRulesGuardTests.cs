// THE CLIENT'S WIDGET REGISTRY AND THE SERVER'S TABLE OF STORED TABS STAY IN STEP.
//
// `SessionTabContentRules` decides per workspace widget type what a stored tab holds and what comes back when a chat session is
// reopened. A type without a row is left out, so a widget registered in the client alone would lose its tab without a message.
// This guard compares the two:
//   1. every type registered in the files of RegisterFiles has a row in the table, and every row is a registered type or named
//      in RowsWithoutAWidget;
//   2. no other client file registers a type.
// Both read SOURCE: the TypeScript half has no CLR representation. Every registration found must resolve to a widget type, so a
// new way of writing one fails here instead of being skipped.
//
// MAINTENANCE. A new widget type: add its row to SessionTabContentRules (its ids and settings only, each with a form check).
// A new file that registers types: add it to RegisterFiles. A type named through a constant: the constant is looked up in the
// register file itself or in ConstantFiles.
//
// KEEP path: tests/Spaarke.ArchTests/** (ADR-038 Amendment A1): a structural fitness function with must-fire and
// must-not-fire controls.

using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Xunit;

namespace Spaarke.ArchTests;

public class SessionTabContentRulesGuardTests
{
    private const string WorkspaceWidgets = "src/client/shared/Spaarke.AI.Widgets/src/widgets/workspace/";

    private static readonly string[] RegisterFiles =
    [
        WorkspaceWidgets + "register-workspace-widgets.ts",
        WorkspaceWidgets + "register-document-viewer-widget.ts",
        WorkspaceWidgets + "register-search-criteria-result-widget.ts",
        WorkspaceWidgets + "register-structured-output-stream-widget.ts",
        "src/solutions/SpaarkeAi/src/components/workspace/registerComposeWidget.ts",
    ];

    /// <summary>Where the constants and enum members live that a registration names its type with.</summary>
    private static readonly string[] ConstantRoots = ["src/client/shared/Spaarke.AI.Widgets/src", "src/solutions/SpaarkeAi/src"];

    private static readonly string[] ClientRoots = ["src/client", "src/solutions"];

    /// <summary>Rows for types that a session can hold although this client registers no widget for them.</summary>
    private static readonly string[] RowsWithoutAWidget = ["docketing", "docket-review-queue"];

    /// <summary>A registration call: one of the registry's two functions or the local wrapper around the first.</summary>
    private static readonly Regex Registration = new(
        @"(?<!function\s)\b(?:registerWorkspaceWidget|replaceWorkspaceWidget|safeRegisterWidget)\s*(?:<[^>(]*>)?\(\s*(?<type>[^,\s)]+)", RegexOptions.Compiled);

    // ── the detectors, over source text ───────────────────────────────────────────────────────────────────────────

    /// <summary>The source without comments; string literals stay whole.</summary>
    internal static string WithoutComments(string source) => Regex.Replace(
        source,
        @"(?<keep>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`)|/\*.*?\*/|//[^\n]*",
        match => match.Groups["keep"].Value, RegexOptions.Singleline);

    /// <summary>The first argument of every registration call. The wrapper's own call to the registry passes its parameter on and is not one.</summary>
    internal static IReadOnlyList<string> RegisteredArguments(string source)
    {
        var code = WithoutComments(source);
        var wrapperParameter = Regex.Match(code, @"function\s+safeRegisterWidget\s*(?:<[^>(]*>)?\(\s*(?<name>(?:\.\.\.)?\w+)").Groups["name"].Value;
        return Registration.Matches(code)
            .Select(match => match.Groups["type"].Value)
            .Where(argument => wrapperParameter.Length == 0 || argument != wrapperParameter)
            .ToList();
    }

    /// <summary>The widget type an argument stands for: a literal, or a constant or enum member of <paramref name="constants"/>.</summary>
    internal static string? Resolve(string argument, IReadOnlyDictionary<string, string> constants)
    {
        var literal = Regex.Match(argument, @"^(['""])(?<value>[^'""]+)\1$");
        return literal.Success ? literal.Groups["value"].Value : constants.GetValueOrDefault(argument);
    }

    /// <summary><c>const NAME = 'value'</c> by name, and the members of <c>OutputWidgetType</c> as <c>OutputWidgetType.Member</c>.</summary>
    internal static IReadOnlyDictionary<string, string> ConstantsOf(IEnumerable<string> sources)
    {
        var constants = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var code = WithoutComments(source);
            foreach (Match match in Regex.Matches(code, @"\bconst\s+(?<name>\w+)\s*(?::[^=;]+)?=\s*(['""])(?<value>[^'""]+)\1"))
            {
                constants.TryAdd(match.Groups["name"].Value, match.Groups["value"].Value);
            }

            var members = Regex.Match(code, @"\b(?:enum\s+OutputWidgetType|const\s+OutputWidgetType\s*=)\s*\{(?<body>[^}]*)\}").Groups["body"].Value;
            foreach (Match match in Regex.Matches(members, @"(?<name>\w+)\s*[=:]\s*(['""])(?<value>[^'""]+)\1"))
            {
                constants["OutputWidgetType." + match.Groups["name"].Value] = match.Groups["value"].Value;
            }
        }

        return constants;
    }

    // ── the rules ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void EveryRegisteredWidgetType_HasARowInTheTable_AndEveryRowIsRegistered()
    {
        var constants = ConstantsOf(ClientFiles(ConstantRoots)
            .Where(file => file.Path.Contains("widget", StringComparison.OrdinalIgnoreCase) || file.Path.Contains("workspace", StringComparison.OrdinalIgnoreCase))
            .Select(file => file.Source));
        var registered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in RegisterFiles)
        {
            var arguments = RegisteredArguments(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, file)));
            Assert.True(arguments.Count > 0, $"{file} registers no widget type any more: update RegisterFiles.");
            foreach (var argument in arguments)
            {
                var type = Resolve(argument, constants);
                Assert.True(type is not null, $"{file}: the widget type '{argument}' could not be resolved to its value.");
                registered.Add(type!);
            }
        }

        Assert.True(registered.Contains("ontology-admin"), "the type registered after a capability check must be found too");

        var withoutRow = registered.Except(SessionTabContentRules.KnownTypes).Order().ToList();
        Assert.True(withoutRow.Count == 0,
            "Registered widget types without a row in SessionTabContentRules (their tabs would be left out when a session is reopened): "
            + string.Join(", ", withoutRow));

        var withoutWidget = SessionTabContentRules.KnownTypes.Except(registered).Except(RowsWithoutAWidget).Order().ToList();
        Assert.True(withoutWidget.Count == 0, "Rows in SessionTabContentRules that no widget is registered for: " + string.Join(", ", withoutWidget));
    }

    [Fact]
    public void NoOtherClientFile_RegistersAWidgetType()
    {
        var others = ClientFiles(ClientRoots)
            .Where(file => !RegisterFiles.Contains(file.Path) && RegisteredArguments(file.Source).Count > 0)
            .Select(file => file.Path)
            .ToList();

        Assert.True(others.Count == 0, "Widget types are registered outside the files this guard reads; add them to RegisterFiles: " + string.Join(", ", others));
    }

    // ── controls ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("registerWorkspaceWidget('new-widget', () => import('./X'), {});", "new-widget")]
    [InlineData("safeRegisterWidget(\n  // the new one\n  \"new-widget\",\n  factory);", "new-widget")]
    [InlineData("registerWorkspaceWidget<Data>(NEW_WIDGET_TYPE, factory);", "new-widget")]
    [InlineData("replaceWorkspaceWidget('new-widget', factory, metadata);", "new-widget")]
    [InlineData("function late() { if (ok) { registerWorkspaceWidget(OutputWidgetType.New, factory); } }", "NewOutput")]
    public void MustFire_ARegistrationIsFound(string source, string type)
    {
        var constants = ConstantsOf(["export const NEW_WIDGET_TYPE = 'new-widget' as const;", "export enum OutputWidgetType { New = 'NewOutput' }"]);

        var found = Resolve(Assert.Single(RegisteredArguments(source)), constants);

        Assert.Equal(type, found);
        Assert.DoesNotContain(found!, SessionTabContentRules.KnownTypes);
    }

    [Fact]
    public void MustFire_ATypeThatCannotBeResolved_IsNotSkipped() =>
        Assert.Null(Resolve(Assert.Single(RegisteredArguments("registerWorkspaceWidget(typeOf(x), factory);")), new Dictionary<string, string>()));

    [Theory]
    [InlineData("// registerWorkspaceWidget('in-a-comment', factory);")]
    [InlineData("/** registerWorkspaceWidget('in-a-comment', factory) */")]
    [InlineData("export function registerWorkspaceWidget(type: string, factory: Factory): void {}")]
    [InlineData("function safeRegisterWidget(type: string, f: Factory) { try { registerWorkspaceWidget(type, f); } catch {} }")]
    [InlineData("function safeRegisterWidget(...args: Args): void { registerWorkspaceWidget(...args); }")]
    [InlineData("import { registerWorkspaceWidget } from './WorkspaceWidgetRegistry';")]
    [InlineData("export function replaceWorkspaceWidget(type: string, factory: Factory): void {}")]
    [InlineData("import { replaceWorkspaceWidget } from './WorkspaceWidgetRegistry';")]
    [InlineData("const label = 'call registerWorkspaceWidget first';")]
    public void MustNotFire_ANonRegistration(string source) => Assert.Empty(RegisteredArguments(source));

    // ── files ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static IEnumerable<(string Path, string Source)> ClientFiles(IEnumerable<string> roots)
    {
        var root = SourceScan.RepoRoot;
        foreach (var file in roots.SelectMany(relative => SourceFiles(Path.Combine(root, relative))))
        {
            yield return (Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllText(file));
        }
    }

    /// <summary>TypeScript sources; packages, build output, tests and mocks are not read (and package folders are not entered).</summary>
    private static IEnumerable<string> SourceFiles(string directory)
    {
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            if (Path.GetFileName(child) is not ("node_modules" or "dist" or "out" or "build" or "coverage" or "__tests__" or "__mocks__" or "tests" or "test"))
            {
                foreach (var file in SourceFiles(child))
                {
                    yield return file;
                }
            }
        }

        foreach (var file in Directory.EnumerateFiles(directory))
        {
            if (Regex.IsMatch(file, @"\.(ts|tsx|js|jsx|mts)\z") && !Regex.IsMatch(file, @"\.(test|spec|stories|d)\.\w+\z"))
            {
                yield return file;
            }
        }
    }
}
