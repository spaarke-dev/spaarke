using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// RUNNER CORE DEPENDENCY DIRECTION (spaarke-ai-platform-consolidation-r1 task 063a; design <c>notes/task-063-design.md</c> §2.4 and §5;
/// FR-25). The runner core extracted from intake's runner is generic: <c>Services.Intake</c> depends on
/// <c>Services.Ai.DurableWorkflows.Runner</c>, never the other way round. Intake-specific facts reach the core as predicates the caller
/// passes (<c>ExecutionBelongsToStep</c>, <c>AwaitsItsFirstSend</c>), so a second runner kind (064's schedules, contracts-r2's two-step
/// runs) can use the core without pulling in intake. The run-record writer (<c>PlaybookRuns</c>), which the core calls, is held to the
/// same rule.
/// </summary>
/// <remarks>
/// <para><b>What counts as a reference</b>, for every type (nested types included) in <see cref="CoreNamespaces"/>:</para>
/// <list type="number">
/// <item><b>Signatures</b>: the base type, interfaces, generic arguments and constraints, fields, properties, events, method and
/// constructor parameters and returns, and custom attributes (their type and any <c>typeof</c> argument).</item>
/// <item><b>Compiled bodies</b>: every type, method and field token the IL names (<see cref="IlCallScan"/>): a call, a
/// <c>newobj</c>, a cast, a <c>typeof</c>, a field load, with the declaring type and generic arguments of each.</item>
/// <item><b>Source</b> (comments removed): a <c>Services.Intake</c> qualifier or <c>using</c>, or a leading <c>Intake.</c> qualifier,
/// which a nested namespace resolves to <c>Sprk.Bff.Api.Services.Intake</c>. A <c>const</c> (intake's codes, column names) is folded
/// into the IL as a literal and leaves no token, so only the source sees it.</item>
/// </list>
/// <para>A referenced type is forbidden when its namespace starts with <see cref="ForbiddenPrefix"/> (<c>Services.Intake</c>,
/// <c>.Engine</c>, <c>.Harnesses</c>, ...). In 063a the core namespace is empty and the guard passes trivially; it pins the direction
/// before the first core type lands (063b).</para>
/// <para><b>Limits.</b> Reflection, a string type name, or a dependency through another assembly are not seen (K1: deliberate code in
/// our own repo).</para>
/// </remarks>
public sealed class RunnerCoreDependencyDirectionTests
{
    /// <summary>The runner core and the run-record writer it calls (design §5, "New tests").</summary>
    internal static readonly string[] CoreNamespaces =
    [
        "Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner",
        "Sprk.Bff.Api.Services.Ai.PlaybookRuns",
    ];

    /// <summary>The source folders of <see cref="CoreNamespaces"/>, relative to <c>src/server/api/Sprk.Bff.Api</c>.</summary>
    internal static readonly string[] CoreFolders =
    [
        "Services/Ai/DurableWorkflows/Runner",
        "Services/Ai/PlaybookRuns",
    ];

    internal const string ForbiddenPrefix = "Sprk.Bff.Api.Services.Intake";

    /// <summary>
    /// A source reference to intake's namespace: <c>Services.Intake</c> anywhere (a <c>using</c>, an alias, a qualified name), or
    /// <c>Intake.</c> as the FIRST qualifier of a name, which resolves to <c>Sprk.Bff.Api.Services.Intake</c> from inside
    /// <c>Sprk.Bff.Api.Services.Ai.*</c>. A member access such as <c>PlaybookRunTriggerSource.Intake</c> is preceded by a dot and is not one.
    /// </summary>
    internal static readonly Regex SourceReference = new(
        @"\bServices\s*\.\s*Intake\b|(?<!\.\s*)\bIntake\s*\.\s*[A-Z]",
        RegexOptions.CultureInvariant);

    [Fact(DisplayName = "Task 063a: the runner core and the run-record writer never reference Sprk.Bff.Api.Services.Intake (compiled)")]
    public void CoreTypes_NeverReferenceIntake_Compiled()
    {
        var assembly = typeof(Program).Assembly;
        var core = TypesIn(assembly, CoreNamespaces);
        var violations = CompiledViolations(core, ForbiddenPrefix);

        Assert.True(
            violations.Count == 0,
            "The runner core is generic (design §2.4): Services.Intake depends on Services.Ai.DurableWorkflows.Runner, never the other way "
            + "round. Pass an intake-specific fact in as a predicate from intake's side (as ExecutionBelongsToStep wraps "
            + "IntakeEngineDispatchId), or keep the code in Services/Intake.\n" + string.Join("\n", violations));

        // Non-vacuous: the scan read the run-record writer and, since 063b, the runner core itself.
        Assert.Contains(core, t => t.FullName == "Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore");
        Assert.Contains(core, t => t.FullName == "Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRowStore`1");
        Assert.Contains(core, t => t.FullName == "Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunHeartbeat");
    }

    [Fact(DisplayName = "Task 063a: the runner core's source names no intake namespace (const folding leaves no IL token)")]
    public void CoreSources_NeverNameIntake()
    {
        var files = CoreFolders
            .Select(f => Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", f.Replace('/', Path.DirectorySeparatorChar)))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .ToList();
        var violations = files
            .SelectMany(f => SourceViolations(Path.GetRelativePath(SourceScan.RepoRoot, f).Replace('\\', '/'), SourceScan.ReadText(f)))
            .ToList();

        Assert.True(violations.Count == 0, "The runner core names intake's namespace (design §2.4):\n" + string.Join("\n", violations));
        Assert.Contains(files, f => f.EndsWith("PlaybookRunRecordStore.cs", StringComparison.Ordinal));
        Assert.Contains(files, f => f.EndsWith("DurableRunRowStore.cs", StringComparison.Ordinal));
    }

    // =============================================================================================
    // Must fire / must not fire
    // =============================================================================================

    [Fact(DisplayName = "Task 063a must-fire: a planted core type that names an intake type in a signature, a call, a field load or a cast is reported")]
    public void CompiledViolations_PlantedCoreType_IsReportedForEachKind()
    {
        var planted = TypesIn(typeof(RunnerCoreDependencyDirectionTests).Assembly, [typeof(RunnerCoreFixtures.Runner.PlantedIntakeDependentCore).Namespace!]);
        var violations = CompiledViolations(planted, ForbiddenPrefix);

        Assert.Contains(violations, v => v.Contains("PlantedIntakeDependentCore", StringComparison.Ordinal) && v.Contains("field", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("PlantedIntakeDependentCore", StringComparison.Ordinal) && v.Contains("IL method", StringComparison.Ordinal)
                                         && v.Contains("RunIdFor", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("PlantedIntakeDependentCore", StringComparison.Ordinal) && v.Contains("IL field", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("PlantedIntakeDependentCore", StringComparison.Ordinal) && v.Contains("IL type", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("PlantedIntakeGenericCore", StringComparison.Ordinal) && v.Contains("base", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains("CleanCore", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 063a must-fire: a planted core source naming intake by using, alias, qualifier or leading Intake. is reported")]
    public void SourceViolations_PlantedSources_AreReported()
    {
        const string fixture = """
            using Sprk.Bff.Api.Services.Intake;
            using Codes = Sprk.Bff.Api.Services.Intake.IntakeRunCodes;
            namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
            internal static class Planted
            {
                internal const string A = global::Sprk.Bff.Api.Services.Intake.IntakeRunCodes.HarnessDisabled;
                internal const string B = Intake.IntakeRunCodes.AiDisabled;
            }
            """;

        var violations = SourceViolations("fixture.cs", fixture);

        Assert.Equal(4, violations.Count);
    }

    [Fact(DisplayName = "Task 063a must-not-fire: comments, an Intake enum member, and words that only contain 'Intake' are not reported")]
    public void SourceViolations_CommentsAndMemberAccess_AreNotReported()
    {
        const string fixture = """
            namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;
            /// <summary>Like <see cref="Sprk.Bff.Api.Services.Intake.IntakeRunStore"/>; Intake.IntakeRunStore claims the same way.</summary>
            internal static class Clean
            {
                // Services.Intake.IntakeRunStore is intake's; /* Intake.X */ too.
                /* using Sprk.Bff.Api.Services.Intake; */
                internal static bool IsIntake(PlaybookRunTriggerSource s) => s == PlaybookRunTriggerSource.Intake;
                internal static string Name => nameof(PlaybookRunTriggerSource.Intake) + IntakeLike.Value;
            }
            """;

        Assert.Empty(SourceViolations("fixture.cs", fixture));
    }

    // =============================================================================================
    // The scans
    // =============================================================================================

    internal static List<Type> TypesIn(Assembly assembly, IReadOnlyList<string> namespaces) =>
        assembly.GetTypes()
            .Where(t => t.Namespace is { } ns && namespaces.Any(n => ns == n || ns.StartsWith(n + ".", StringComparison.Ordinal)))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

    internal static List<string> CompiledViolations(IReadOnlyList<Type> types, string forbiddenPrefix)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        void Check(Type owner, string where, Type? referenced)
        {
            foreach (var t in Expand(referenced))
            {
                if (t.Namespace is { } ns && (ns == forbiddenPrefix || ns.StartsWith(forbiddenPrefix, StringComparison.Ordinal)))
                {
                    found.Add($"{IlCallScan.Outermost(owner).FullName}: {where} -> {t.FullName}");
                }
            }
        }

        const BindingFlags all = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        foreach (var type in types)
        {
            Check(type, "base", type.BaseType);
            foreach (var i in type.GetInterfaces())
            {
                Check(type, "interface", i);
            }

            if (type.IsGenericTypeDefinition)
            {
                foreach (var constraint in type.GetGenericArguments().SelectMany(a => a.GetGenericParameterConstraints()))
                {
                    Check(type, "constraint", constraint);
                }
            }

            foreach (var a in type.GetCustomAttributesData())
            {
                CheckAttribute(type, "attribute", a);
            }

            foreach (var f in type.GetFields(all))
            {
                Check(type, $"field {f.Name}", f.FieldType);
            }

            foreach (var p in type.GetProperties(all))
            {
                Check(type, $"property {p.Name}", p.PropertyType);
            }

            foreach (var e in type.GetEvents(all))
            {
                Check(type, $"event {e.Name}", e.EventHandlerType);
            }

            foreach (var m in IlCallScan.DeclaredBodies(type))
            {
                if (m is MethodInfo mi)
                {
                    Check(type, $"return of {m.Name}", mi.ReturnType);
                }

                foreach (var p in m.GetParameters())
                {
                    Check(type, $"parameter of {m.Name}", p.ParameterType);
                }

                foreach (var a in m.GetCustomAttributesData())
                {
                    CheckAttribute(type, $"attribute of {m.Name}", a);
                }

                foreach (var instruction in IlCallScan.Instructions(m))
                {
                    switch (instruction.OpCode.OperandType)
                    {
                        case OperandType.InlineMethod:
                        case OperandType.InlineTok when (instruction.Operand >> 24) is 0x06 or 0x0A or 0x2B:
                            if (IlCallScan.Resolve(m, instruction.Operand, (module, token, ta, ma) => module.ResolveMember(token, ta, ma)) is MethodBase target)
                            {
                                var name = $"IL method {target.DeclaringType?.Name}.{target.Name} in {m.Name}";
                                Check(type, name, target.DeclaringType);
                                if (target is MethodInfo targetInfo)
                                {
                                    Check(type, name, targetInfo.ReturnType);
                                    if (targetInfo.IsGenericMethod)
                                    {
                                        foreach (var arg in targetInfo.GetGenericArguments())
                                        {
                                            Check(type, name, arg);
                                        }
                                    }
                                }

                                foreach (var p in target.GetParameters())
                                {
                                    Check(type, name, p.ParameterType);
                                }
                            }

                            break;
                        case OperandType.InlineField:
                        case OperandType.InlineTok when (instruction.Operand >> 24) == 0x04:
                            if (IlCallScan.Resolve(m, instruction.Operand, (module, token, ta, ma) => module.ResolveField(token, ta, ma)) is { } field)
                            {
                                Check(type, $"IL field {field.DeclaringType?.Name}.{field.Name} in {m.Name}", field.DeclaringType);
                                Check(type, $"IL field {field.DeclaringType?.Name}.{field.Name} in {m.Name}", field.FieldType);
                            }

                            break;
                        case OperandType.InlineType:
                        case OperandType.InlineTok when (instruction.Operand >> 24) is 0x01 or 0x02 or 0x1B:
                            Check(type, $"IL type in {m.Name}",
                                IlCallScan.Resolve(m, instruction.Operand, (module, token, ta, ma) => module.ResolveType(token, ta, ma)));
                            break;
                    }
                }
            }
        }

        return found.ToList();

        void CheckAttribute(Type owner, string where, CustomAttributeData a)
        {
            Check(owner, where, a.AttributeType);
            foreach (var arg in a.ConstructorArguments.Concat(a.NamedArguments.Select(n => n.TypedValue)))
            {
                Check(owner, where, arg.Value as Type);
            }
        }
    }

    /// <summary>A type and every type it is built from: element types, generic arguments (recursively).</summary>
    private static IEnumerable<Type> Expand(Type? type)
    {
        if (type is null)
        {
            yield break;
        }

        if (type.HasElementType)
        {
            foreach (var t in Expand(type.GetElementType()))
            {
                yield return t;
            }

            yield break;
        }

        if (type.IsGenericParameter)
        {
            yield break;
        }

        yield return type.IsGenericType ? type.GetGenericTypeDefinition() : type;
        if (type.IsGenericType)
        {
            foreach (var t in type.GetGenericArguments().SelectMany(Expand))
            {
                yield return t;
            }
        }
    }

    /// <summary>The <see cref="SourceReference"/> matches in <paramref name="text"/> with every comment blanked (lines kept).</summary>
    internal static List<string> SourceViolations(string file, string text)
    {
        var code = WithoutComments(text);
        return SourceReference.Matches(code)
            .Select(m => $"{file}:{LineOf(code, m.Index)}: '{m.Value}'")
            .ToList();
    }

    /// <summary>
    /// The source with every comment (line, block and documentation) replaced by spaces, newlines kept, so a match index maps back
    /// to its line. Parsed by Roslyn: a <c>//</c> or <c>/*</c> inside a string literal is not a comment, and a string literal stays in
    /// (fail closed: text in a string reads as code).
    /// </summary>
    internal static string WithoutComments(string text)
    {
        var root = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
        var chars = text.ToCharArray();
        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                && !trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) && !trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                continue;
            }

            for (var i = trivia.FullSpan.Start; i < trivia.FullSpan.End && i < chars.Length; i++)
            {
                if (chars[i] is not ('\r' or '\n'))
                {
                    chars[i] = ' ';
                }
            }
        }

        return new string(chars);
    }

    internal static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;
}
