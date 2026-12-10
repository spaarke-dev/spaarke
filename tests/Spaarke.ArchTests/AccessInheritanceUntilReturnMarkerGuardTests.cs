using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021b (uac-r2's release shape, point 1): the UNTIL-RETURN marker on a document's own narrowing
/// (<c>AccessInheritance.OwnUntilReturn</c>) cannot be forged in code. The Front Door's Return release lifts an own Restricted only
/// while this marker is on the row, so a marker set anywhere else would let the release widen a document a person narrowed.
/// Precedent: <see cref="AccessInheritanceProvisionalMarkerGuardTests"/> (owner round 122).
/// </summary>
/// <remarks>
/// <para><b>Layers.</b> The type comes first: the property's setter is <c>private init</c>, so the compiler refuses any assignment,
/// object initializer or <c>with</c> outside the record. This scan covers the record itself and every server file:</para>
/// <list type="bullet">
/// <item>the marker is set to <c>true</c> only in <c>OwnNarrowingUntilReturn</c> (the factory);</item>
/// <item>the only other assignments are <c>Parse</c> reading the stored value back (<c>= stored.OwnUntilReturn</c>) and
/// <c>KeepingUntilReturnWith</c> keeping the record's own marker (<c>= OwnUntilReturn</c>); every <c>with</c> drops the marker,
/// because the record's copy constructor does not copy it;</item>
/// <item>no <c>with { … OwnUntilReturn … }</c> anywhere, the factory included;</item>
/// <item>the factory is called only by <c>NdaIntakeHarness.RestrictUntilReturn</c> (the one system hold; approved entry, reason:
/// the NDA intake outputs are hidden from the requester until the request's Return, task 015a, and released only by the Return,
/// task 021b).</item>
/// </list>
/// <para><b>Signal and limits.</b> A source scan of <c>src/server/**</c> code text (line comments stripped), as the precedent. An
/// assignment through reflection or a JSON payload is not seen: the record column on a document is not field-secured, and a user with
/// Write could write the marker there, but such a user can already lower the value directly (D7), so it widens nothing they could
/// not. <b>Maintenance:</b> a new caller of the factory is a new system hold; it needs uac-r2's review, then an entry in
/// <see cref="FactoryCallers"/> with its reason. Enforced by: this guard (ArchTests in CI and the Stop hook) and the private setter.</para>
/// </remarks>
public class AccessInheritanceUntilReturnMarkerGuardTests
{
    private const string RecordFile = "src/server/api/Sprk.Bff.Api/Services/Access/SecureRootInheritance.Cascade.cs";
    private const string Factory = "OwnNarrowingUntilReturn";
    private const string ParseMethod = "Parse";
    private const string KeepMethod = "KeepingUntilReturnWith";

    /// <summary>The approved callers of the factory: file, member, reason.</summary>
    private static readonly (string File, string Method, string Reason)[] FactoryCallers =
    {
        ("src/server/api/Sprk.Bff.Api/Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs", "RestrictUntilReturn",
            "spaarke-intake-pipeline-r1 task 015a/021b: every NDA intake output is created Restricted as a system hold until the " +
            "request's Return; the Front Door Return release (CoreAncestorResolver.PlanReturnReleaseAsync) lifts it for the " +
            "ReturnRoles outputs only, after approval. uac-r2 reviews (owner 2026-12-02: we build, uac-r2 reviews)."),
    };

    private static readonly Regex Assignment = new(
        @"\bOwnUntilReturn\s*(?:\?\?|[-+*/%&|^]|<<|>>)?=(?![=>])", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SetTrue = new(@"\bOwnUntilReturn\s*=\s*true\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ReadBack = new(
        @"\bOwnUntilReturn\s*=\s*stored\.OwnUntilReturn\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeepOwn = new(
        @"\bOwnUntilReturn\s*=\s*OwnUntilReturn\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>A parameter's default of <c>false</c> (the serialized <c>Stored</c> record's): a declaration, never a marker set.</summary>
    private static readonly Regex FalseParameterDefault = new(
        @"\bbool\s+OwnUntilReturn\s*=\s*false\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WithMarker = new(@"\bwith\s*\{[^}]*\bOwnUntilReturn\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FactoryCall = new(@"\b" + Factory + @"\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FactoryDeclaration = new(
        @"\bAccessInheritance\s+" + Factory + @"\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// The marker writes in <paramref name="source"/> that are not sanctioned: every assignment, except (in the record file) one
    /// <c>= true</c> in the factory, one <c>= stored.OwnUntilReturn</c> in <c>Parse</c> and one <c>= OwnUntilReturn</c> in
    /// <c>KeepingUntilReturnWith</c>; and every <c>with</c> that names the marker.
    /// </summary>
    internal static int ForgedMarkerWrites(string source, bool isRecordFile)
    {
        var code = SourceScan.CodeText(source.Split('\n'));
        var forged = Assignment.Matches(code).Count - FalseParameterDefault.Matches(code).Count + WithMarker.Matches(code).Count;
        if (!isRecordFile)
            return forged;

        var factory = DocumentCreateStagesCommunicationFieldsGuardTests.MethodBody(source, Factory);
        var parse = DocumentCreateStagesCommunicationFieldsGuardTests.MethodBody(source, ParseMethod);
        var keep = DocumentCreateStagesCommunicationFieldsGuardTests.MethodBody(source, KeepMethod);
        var sanctioned = Math.Min(factory is null ? 0 : SetTrue.Matches(factory).Count, 1)
                         + Math.Min(parse is null ? 0 : ReadBack.Matches(parse).Count, 1)
                         + Math.Min(keep is null ? 0 : KeepOwn.Matches(keep).Count, 1);
        return forged - sanctioned;
    }

    /// <summary>The calls of the factory in <paramref name="source"/> outside the approved callers listed for <paramref name="relative"/>.</summary>
    internal static int FactoryCallsOutsideTheApprovedCallers(string source, string relative, IReadOnlyList<(string File, string Method, string Reason)> callers)
    {
        var code = SourceScan.CodeText(source.Split('\n'));
        var calls = FactoryCall.Matches(code).Count - FactoryDeclaration.Matches(code).Count;
        var approved = callers.Where(c => c.File == relative)
            .Sum(c => DocumentCreateStagesCommunicationFieldsGuardTests.MethodBody(source, c.Method) is { } body ? FactoryCall.Matches(body).Count : 0);
        return calls - approved;
    }

    [Fact(DisplayName = "Task 021b: the until-return marker is set only by its factory, and read back only by Parse")]
    public void OwnUntilReturn_IsSetOnlyByTheFactory()
    {
        var problems = new List<string>();
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var forged = ForgedMarkerWrites(SourceScan.ReadText(file), relative == RecordFile);
            if (forged != 0)
                problems.Add($"{relative}: {forged} write(s) of OwnUntilReturn outside {Factory} (and Parse's read-back, {KeepMethod})");
        }

        var recordSource = SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, RecordFile.Replace('/', Path.DirectorySeparatorChar)));
        Assert.True(
            DocumentCreateStagesCommunicationFieldsGuardTests.MethodBody(recordSource, Factory) is { } factory
            && SetTrue.Matches(factory).Count == 1,
            $"{RecordFile} {Factory} should set OwnUntilReturn = true once: the scan lost its signal.");
        Assert.True(problems.Count == 0,
            "AccessInheritance.OwnUntilReturn (task 021b) lets the Return release lift a document's own Restricted, so it is set only " +
            $"by AccessInheritance.{Factory}, read back by Parse and kept by {KeepMethod}:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 021b: only the approved system hold (NdaIntakeHarness.RestrictUntilReturn) calls the until-return factory")]
    public void TheFactory_IsCalledOnlyByTheApprovedCallers()
    {
        var problems = new List<string>();
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var outside = FactoryCallsOutsideTheApprovedCallers(SourceScan.ReadText(file), relative, FactoryCallers);
            if (outside != 0)
                problems.Add($"{relative}: {outside} call(s) of {Factory} outside an approved caller");
        }

        foreach (var (file, method, _) in FactoryCallers)
        {
            var source = SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, file.Replace('/', Path.DirectorySeparatorChar)));
            Assert.True(
                DocumentCreateStagesCommunicationFieldsGuardTests.MethodBody(source, method) is { } body && FactoryCall.Matches(body).Count == 1,
                $"{file} {method} should call {Factory} once: the scan lost its signal, or the entry is stale.");
        }

        Assert.True(problems.Count == 0,
            $"A call of {Factory} is a new system hold the Return release would lift; it needs uac-r2's review and an entry in " +
            "FactoryCallers with its reason:\n" + string.Join("\n", problems));
    }

    // ── Controls ──────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 021b guard control (must fire): a forged until-return marker is counted, in the record file and elsewhere")]
    public void Control_ForgedMarkers_AreCounted()
    {
        const string record = """
            internal static AccessInheritance OwnNarrowingUntilReturn(int permission)
            {
                return new AccessInheritance(Array.Empty<string>(), false, Standard, false, permission) { OwnUntilReturn = true };
            }

            internal static (AccessInheritance? Value, bool Unreadable) Parse(string? text)
            {
                return (new AccessInheritance(p, false, f, false, o) { OwnUntilReturn = stored.OwnUntilReturn }, false);
            }

            private AccessInheritance(AccessInheritance original)
            {
                Parents = original.Parents;
                OwnUntilReturn = original.OwnUntilReturn;
            }

            internal AccessInheritance Forge() => this with { OwnUntilReturn = true };
            internal AccessInheritance Forge2() => new(p, false, f, false, o) { OwnUntilReturn = true };
            internal AccessInheritance Forge3(bool b) => new(p, false, f, false, o) { OwnUntilReturn = b };
            """;
        const string elsewhere = """
            var record = AccessInheritance.OwnNarrowing(2) with { OwnUntilReturn = true };
            var other = new AccessInheritance(p, false, f, false, o) { OwnUntilReturn = true };
            flag.OwnUntilReturn |= true;
            private sealed record Forged(bool OwnUntilReturn = true);
            """;

        // The copy constructor copying the marker: one. Forge: a with (assignment + with). Forge2, Forge3: one each.
        Assert.Equal(5, ForgedMarkerWrites(record, isRecordFile: true));
        Assert.Equal(5, ForgedMarkerWrites(elsewhere, isRecordFile: false)); // a parameter default of true counts; only false is a declaration
    }

    [Fact(DisplayName = "Task 021b guard control (must not fire): the factory, Parse's read-back, the keep, reads and comments are not counted")]
    public void Control_SanctionedShapes_AreNotCounted()
    {
        const string record = """
            /// <summary>Sets <c>OwnUntilReturn = true</c>; never <c>with { OwnUntilReturn = x }</c>.</summary>
            internal static AccessInheritance OwnNarrowingUntilReturn(int permission)
            {
                return new AccessInheritance(Array.Empty<string>(), false, Standard, false, permission)
                {
                    OwnUntilReturn = true,
                };
            }

            internal static (AccessInheritance? Value, bool Unreadable) Parse(string? text)
            {
                if (stored.OwnUntilReturn && stored.OwnProvisional) return (null, true);
                return (new AccessInheritance(p, false, f, false, o) { OwnProvisional = stored.OwnProvisional, OwnUntilReturn = stored.OwnUntilReturn }, false);
            }

            internal AccessInheritance KeepingUntilReturnWith(AccessInheritance facts)
            {
                return new AccessInheritance(facts.Parents, false, f, false, o) { OwnUntilReturn = OwnUntilReturn && facts.OwnPermission == OwnPermission };
            }

            internal bool SameAs(AccessInheritance other) => OwnUntilReturn == other.OwnUntilReturn;

            private sealed record Stored(
                int Version,
                [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OwnUntilReturn = false);
            """;
        const string elsewhere = """
            // record.OwnUntilReturn = true;   (commented out: does not count)
            if (record is not { OwnUntilReturn: true } && record.OwnUntilReturn == true) { }
            var next = record.KeepingUntilReturnWith(facts);
            """;

        Assert.Equal(0, ForgedMarkerWrites(record, isRecordFile: true));
        Assert.Equal(0, ForgedMarkerWrites(elsewhere, isRecordFile: false));
    }

    [Fact(DisplayName = "Task 021b guard control: a factory call outside the approved caller is counted; the caller and the declaration are not")]
    public void Control_FactoryCalls()
    {
        const string harness = """
            internal static void RestrictUntilReturn(CreateDocumentRequest create)
            {
                create.AccessInheritanceRecord = AccessInheritance.OwnNarrowingUntilReturn(restricted).Serialize();
            }

            void Elsewhere()
            {
                // AccessInheritance.OwnNarrowingUntilReturn(2);   (commented out: does not count)
                var forged = AccessInheritance.OwnNarrowingUntilReturn(2);
            }
            """;
        const string declaration = """
            internal static AccessInheritance OwnNarrowingUntilReturn(int permission)
            {
                return null!;
            }
            """;
        var approved = new[] { ("harness.cs", "RestrictUntilReturn", "control") };

        Assert.Equal(1, FactoryCallsOutsideTheApprovedCallers(harness, "harness.cs", approved));
        Assert.Equal(2, FactoryCallsOutsideTheApprovedCallers(harness, "other.cs", approved));
        Assert.Equal(0, FactoryCallsOutsideTheApprovedCallers(declaration, "record.cs", approved));
    }
}
