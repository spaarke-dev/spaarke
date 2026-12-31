using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Xunit;
using BffIpClassificationRules = Sprk.Bff.Api.Services.Ip.IpClassificationRules;
using BffIpErrorCodes = Sprk.Bff.Api.Services.Ip.IpErrorCodes;
using BffIpIdentity = Sprk.Bff.Api.Services.Ip.IpIdentity;
using BffIpLinkRules = Sprk.Bff.Api.Services.Ip.IpLinkRules;
using BffIpNumberNormalizer = Sprk.Bff.Api.Services.Ip.IpNumberNormalizer;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 029 (DEF-24, #4043; design-4043 §8, §12; ADR-002 one owner per invariant): the IP rule cores moved to
/// <c>Spaarke.Dataverse.Ip</c> stay pure, each IP refusal code is written once, a BFF name of a moved member only forwards, and a
/// check never keys a fact on a value a derivation fills. Slice 029a starts these guards with the numbering cores; 029b adds the
/// family, identity and classification cores and 029c the link and party cores (purity and order by namespace and entries, forwarding
/// below); 029d brings the status core.
/// </summary>
/// <remarks>
/// <para><b>Enforced by this test</b> (root CLAUDE.md §16 ladder: an ArchTest, because purity and "one implementation" are facts of the
/// compiled assembly and the source tree that a type cannot express). Each guard has must-fire and must-not-fire controls below.</para>
/// <para><b>Not covered (K1):</b> a call through an interface, a virtual or a delegate whose target is chosen at run time (the scan
/// reads declared targets), a static field read, and a type initialiser (as <see cref="BillingHandlerPurityGuardTests"/>).</para>
/// </remarks>
public sealed class IpRuleCoreGuardTests
{
    private const string CoreNamespace = "Spaarke.Dataverse.Ip";

    private static readonly Assembly SharedAssembly = typeof(IpNumbering).Assembly;

    /// <summary>Namespaces a pure core never calls into (I/O, network, data access, timing, threads, logging, the BFF).</summary>
    private static readonly string[] ForbiddenNamespaces =
    [
        "System.IO", "System.Net", "System.Data", "System.Reflection", "System.Diagnostics", "System.Threading",
        "System.Security.Cryptography", "Microsoft.Xrm.Sdk.Query", "Microsoft.Xrm.Sdk.Messages", "Microsoft.PowerPlatform",
        "Microsoft.Extensions.Logging", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Http", "Microsoft.Graph",
        "Azure", "Sprk.Bff.Api",
    ];

    /// <summary>Types a pure core never calls: the clock, randomness, the environment and the Dataverse service.</summary>
    private static readonly string[] ForbiddenTypes =
    [
        "System.TimeProvider", "System.Random", "System.Environment", "System.Activator", "System.Console",
        "Microsoft.Xrm.Sdk.IOrganizationService",
    ];

    /// <summary>Single members: the ambient clock and a fresh identity.</summary>
    private static readonly (string Type, string Member)[] ForbiddenMembers =
    [
        ("System.Guid", "NewGuid"), ("System.Guid", "CreateVersion7"),
        ("System.DateTime", "get_Now"), ("System.DateTime", "get_UtcNow"), ("System.DateTime", "get_Today"),
        ("System.DateTimeOffset", "get_Now"), ("System.DateTimeOffset", "get_UtcNow"),
    ];

    /// <summary>
    /// The one member of a forbidden namespace a core may call: the SHA-256 hash of a byte array, which depends on its input alone (the
    /// renewal row-id formula, <see cref="IpRenewalRowId.RowIdOf"/>). Every other member of <c>System.Security.Cryptography</c> stays
    /// forbidden, the stream overload included.
    /// </summary>
    private static bool IsHashOfBytes(MethodBase target) =>
        target.DeclaringType == typeof(SHA256) && target.Name == nameof(SHA256.HashData)
        && target.GetParameters() is [{ } only] && only.ParameterType == typeof(byte[]);

    /// <summary>Spaarke.Dataverse namespaces a core may call: the registry contract and the cores themselves (and the
    /// compiler's own collection-expression types, which the scan still follows into).</summary>
    private static readonly string[] AllowedSharedNamespaces = ["Spaarke.Dataverse.Invariants", CoreNamespace];

    private static Type[] CoreTypes() => SharedAssembly.GetTypes().Where(t => t.Namespace == CoreNamespace).ToArray();

    // ── 1. Purity ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 029: the IP rule cores are pure (no I/O, Dataverse client, clock, randomness or fresh ids)")]
    public void TheCoresReferenceNothingImpure()
    {
        var violations = Violations(CoreTypes(), follow: SharedAssembly).ToList();

        Assert.True(violations.Count == 0,
            "An IP rule core in Spaarke.Dataverse.Ip references something impure, directly or through a helper it calls. "
            + "A core decides over the row, the write context and the reference snapshot only; a read belongs in a BFF fact loader "
            + "(design-4043 §8, §12). " + string.Join("; ", violations));
    }

    [Fact(DisplayName = "Task 029: the purity scan is not vacuous (it reads the numbering cores, the normaliser and the pattern)")]
    public void ThePurityScanSeesTheCores()
    {
        var names = CoreTypes().Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in new[]
                 {
                     nameof(IpNumbering), nameof(IpReferenceNumberDerivation), nameof(IpNumberCollisionCheck), nameof(IpNumberNormalizer),
                     nameof(IpNumberPattern), nameof(IpRefusalCodes), nameof(IpFacts), nameof(IpSecondPassColumns),
                 })
        {
            Assert.Contains(expected, names);
        }

        var references = ReachableReferences(CoreTypes(), SharedAssembly).ToList();
        Assert.True(references.Count > 100, $"the scan found only {references.Count} method references; it is not reading the core bodies");
        Assert.Contains(references, r => r.Target.DeclaringType == typeof(IReferenceSnapshot) && r.Target.Name == nameof(IReferenceSnapshot.Lookup));
    }

    [Theory(DisplayName = "Task 029: the purity guard fires on each forbidden shape (must-fire controls)")]
    [InlineData(nameof(IpCorePurityControls.ReadsTheClock), "System.DateTime::get_UtcNow")]
    [InlineData(nameof(IpCorePurityControls.ReadsTheClockWithOffset), "System.DateTimeOffset::get_UtcNow")]
    [InlineData(nameof(IpCorePurityControls.ReadsAProvider), "System.TimeProvider")]
    [InlineData(nameof(IpCorePurityControls.DrawsRandomness), "System.Random")]
    [InlineData(nameof(IpCorePurityControls.DrawsCryptographicRandomness), "System.Security.Cryptography.RandomNumberGenerator")]
    [InlineData(nameof(IpCorePurityControls.HashesAStream), "System.Security.Cryptography.SHA256::HashData")]
    [InlineData(nameof(IpCorePurityControls.MintsAnIdentity), "System.Guid::NewGuid")]
    [InlineData(nameof(IpCorePurityControls.ReadsAFile), "System.IO")]
    [InlineData(nameof(IpCorePurityControls.CallsTheNetwork), "System.Net")]
    [InlineData(nameof(IpCorePurityControls.CallsDataverse), "Microsoft.Xrm.Sdk.IOrganizationService")]
    [InlineData(nameof(IpCorePurityControls.BuildsAQuery), "Microsoft.Xrm.Sdk.Query")]
    [InlineData(nameof(IpCorePurityControls.Waits), "System.Threading")]
    public void ThePurityGuardFiresOnItsControl(string fixtureMethod, string expectedFragment)
    {
        var violations = Violations([typeof(IpCorePurityControls)])
            .Where(v => v.StartsWith($"{nameof(IpCorePurityControls)}::{fixtureMethod} calls ", StringComparison.Ordinal))
            .ToList();

        Assert.Contains(violations, v => v.Contains(expectedFragment, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 029: a pure method, a snapshot read, a regular expression and a hash of bytes are not flagged (must-not-fire control)")]
    public void ThePurityGuardDoesNotFireOnAPureControl()
    {
        Assert.Empty(Violations([typeof(IpCorePurityPureControl)], follow: SharedAssembly));
    }

    // ── 2. One implementation per refusal code ──────────────────────────────────────────────────────────────────────

    /// <summary>Every IP refusal code value (the shared constants, not the bare prefix).</summary>
    private static IReadOnlyList<string> RefusalCodes() =>
        typeof(IpRefusalCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name != nameof(IpRefusalCodes.Prefix))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

    /// <summary>The lines of <paramref name="files"/> (code, not line comments) that write an IP refusal code as a string literal.</summary>
    private static IEnumerable<string> LiteralCodeUses(IEnumerable<(string Name, string[] Lines)> files, IReadOnlyList<string> codes)
    {
        foreach (var (name, lines) in files)
        {
            for (var i = 0; i < lines.Length; i++)
            {
                var code = SourceScan.StripLineComment(lines[i]);
                foreach (var value in codes)
                {
                    if (code.Contains($"\"{value}\"", StringComparison.Ordinal))
                    {
                        yield return $"{name}:{i + 1} writes \"{value}\"";
                    }
                }
            }
        }
    }

    private static IEnumerable<(string Name, string[] Lines)> BffSourceFiles()
    {
        var bff = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api") + Path.DirectorySeparatorChar;
        return SourceScan.ServerSourceFiles()
            .Where(f => f.StartsWith(bff, StringComparison.OrdinalIgnoreCase) || RulesDataLibrary.IsSource(f)) // the library holds IP code that was the BFF's
            .Select(f => (SourceScan.Relative(f), SourceScan.ReadLines(f)));
    }

    [Fact(DisplayName = "Task 029: no IP refusal code is written as a literal in Sprk.Bff.Api (one implementation, in Spaarke.Dataverse.Ip)")]
    public void NoRefusalCodeIsWrittenInTheBff()
    {
        var codes = RefusalCodes();
        Assert.Contains("ip_number_collision", codes);
        Assert.Contains("ip_nonroutine_close_needs_stage_change", codes);

        var files = BffSourceFiles().ToList();
        Assert.Contains(files, f => f.Name.EndsWith("IpErrorCodes.cs", StringComparison.Ordinal));
        Assert.Contains(files, f => f.Name.EndsWith("IpReinstatementReader.cs", StringComparison.Ordinal));

        var uses = LiteralCodeUses(files, codes).ToList();
        Assert.True(uses.Count == 0,
            "An IP refusal code is written as a string literal in the BFF. Its value lives once, in Spaarke.Dataverse.Ip.IpRefusalCodes; "
            + "use IpErrorCodes (which forwards) or IpRefusalCodes. " + string.Join("; ", uses));
    }

    [Fact(DisplayName = "Task 029: the refusal-code scan fires on a literal code (must-fire) and not on a forwarding constant or another ip_ word (must-not-fire)")]
    public void TheRefusalCodeScanFires_AndAllowsForwarding()
    {
        var codes = RefusalCodes();

        var fires = LiteralCodeUses([("Fixture.cs", ["        return Problem(409, \"ip_number_collision\", detail);"])], codes).ToList();
        Assert.Single(fires);

        var quiet = LiteralCodeUses(
        [
            ("Fixture.cs",
            [
                "    public const string NumberCollision = IpRefusalCodes.NumberCollision;",
                "    internal const string Matched = \"ip_number_matched\";",
                "    // the code \"ip_number_collision\" is named in a comment",
            ]),
        ], codes).ToList();
        Assert.Empty(quiet);
    }

    // ── 2b. One renewal row-id formula ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The start of the renewal row-id formula's input text (<see cref="IpRenewalRowId.RowIdOf"/>).</summary>
    private const string RenewalRowIdPrefix = "ip-renewal-period|";

    /// <summary>Every C# file under <c>src</c>, build output and packages excluded.</summary>
    private static IEnumerable<(string Name, string[] Lines)> AllSourceFiles()
    {
        var pending = new Stack<string>([Path.Combine(SourceScan.RepoRoot, "src")]);
        while (pending.TryPop(out var folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.cs"))
            {
                yield return (SourceScan.Relative(file), SourceScan.ReadLines(file));
            }

            foreach (var child in Directory.EnumerateDirectories(folder).Where(d => Path.GetFileName(d) is not ("bin" or "obj" or "node_modules")))
            {
                pending.Push(child);
            }
        }
    }

    /// <summary>The lines that hold the formula's prefix, comments included: a second copy is refused wherever it is written.</summary>
    private static List<string> RowIdFormulaUses(IEnumerable<(string Name, string[] Lines)> files) =>
        files.SelectMany(f => f.Lines.Select((line, i) => (f.Name, Line: line, Number: i + 1)))
            .Where(l => l.Line.Contains(RenewalRowIdPrefix, StringComparison.Ordinal))
            .Select(l => $"{l.Name}:{l.Number}")
            .ToList();

    [Fact(DisplayName = "The renewal row-id formula is written in one C# file under src: Spaarke.Dataverse.Ip.IpRenewalRowId")]
    public void TheRenewalRowIdFormula_IsWrittenOnce()
    {
        var use = Assert.Single(RowIdFormulaUses(AllSourceFiles()));

        Assert.True(use.Replace('\\', '/').StartsWith("src/server/shared/Spaarke.Dataverse/Ip/IpRenewalRowId.cs:", StringComparison.Ordinal),
            $"The renewal row-id formula is written in {use}. Its one copy is Spaarke.Dataverse.Ip.IpRenewalRowId; call IpRenewalRowId.RowIdOf.");
    }

    [Fact(DisplayName = "The renewal row-id scan fires on a second copy of the formula (must-fire) and not on a call or another ip- text (must-not-fire)")]
    public void TheRenewalRowIdScanFires_AndAllowsACall()
    {
        Assert.Equal(["Copy.cs:2"], RowIdFormulaUses(
            [("Copy.cs", ["// a second copy", "        $\"ip-renewal-period|{rightId:D}|{design}|{period}\"));"])]));

        Assert.Empty(RowIdFormulaUses(
        [
            ("Caller.cs",
            [
                "        var id = IpRenewalRowId.RowIdOf(rightId, designItemId, period);",
                "        var lease = $\"ip-renewal-write:{rightId:D}\";",
            ]),
        ]));
    }

    // ── 3. A BFF name of a moved member only forwards (design-4043 §12 decision 2) ─────────────────────────────────

    /// <summary>
    /// The methods of <paramref name="facade"/> that do more than forward to <paramref name="shared"/>: a method that calls nothing
    /// declared on a shared type (or a type nested in one), or that calls anything other than a shared type, a type nested in the
    /// facade, a forwarded method of the facade itself or <see cref="Nullable{T}"/>. With <paramref name="methods"/>, only the methods of
    /// those names are scanned (029b: a facade whose other members are the BFF's write-path wiring); <paramref name="alsoShared"/> names
    /// further shared types a forwarder may use (the shared input and finding records it converts).
    /// </summary>
    private static IEnumerable<string> ForwardingViolations(
        Type facade, Type shared, IReadOnlyCollection<string>? methods = null, params Type[] alsoShared)
    {
        var sharedTypes = new HashSet<Type>(alsoShared) { shared };
        bool IsShared(Type? t) => t is not null && (sharedTypes.Contains(t) || sharedTypes.Contains(IlCallScan.Outermost(t)));
        bool IsFacadeNested(Type? t) => t is not null && t != facade && IlCallScan.Outermost(t) == facade;
        bool IsNullable(Type? t) => t is { IsGenericType: true } && t.GetGenericTypeDefinition() == typeof(Nullable<>);
        bool InScope(MethodBase m) => methods is null || methods.Contains(m.Name);
        bool IsForwardedSelf(MethodBase m) => m.DeclaringType == facade && methods is not null && methods.Contains(m.Name);

        foreach (var method in IlCallScan.DeclaredBodies(facade).Where(InScope))
        {
            var targets = IlCallScan.ReferencedMethods(method).ToList();
            if (!targets.Any(t => IsShared(t.DeclaringType)))
            {
                yield return $"{facade.Name}::{method.Name} does not call {shared.FullName}";
            }

            foreach (var target in targets.Where(t => !IsShared(t.DeclaringType) && !IsFacadeNested(t.DeclaringType)
                                                      && !IsNullable(t.DeclaringType) && !IsForwardedSelf(t)))
            {
                yield return $"{facade.Name}::{method.Name} calls {target.DeclaringType?.FullName}::{target.Name}";
            }
        }
    }

    /// <summary>Task 029b: the BFF classification members that forward to <see cref="IpClassification"/> (the rest is write-path wiring).</summary>
    private static readonly string[] ClassificationForwarders =
        ["Evaluate", "OfficeAndType", "GenericShadowed", "ParentRule", "RequiredLinks", "RequiredFacts", "ToShared", "ToFinding"];

    [Fact(DisplayName = "Task 029b/c: the BFF's classification, identity and link rules only forward to the shared cores")]
    public void TheBffClassificationAndIdentityOnlyForward()
    {
        Assert.Empty(ForwardingViolations(typeof(BffIpClassificationRules), typeof(IpClassification), ClassificationForwarders,
            typeof(IpFinding), typeof(IpClassificationInput), typeof(IpParentInput)));
        Assert.Empty(ForwardingViolations(typeof(BffIpIdentity), typeof(IpIdentityRules), ["Derive"]));

        // Task 029c: the link rules' pure members forward to IpLinks (through the classification facade's finding converter, itself
        // under this guard above).
        Assert.Empty(ForwardingViolations(typeof(BffIpLinkRules), typeof(IpLinks), ["CheckParentChange", "LinkTypesAfter", "LostRequiredLink"],
            typeof(BffIpClassificationRules)));

        var declared = IlCallScan.DeclaredBodies(typeof(BffIpClassificationRules)).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(new HashSet<string>(ClassificationForwarders, StringComparer.Ordinal), declared);
    }

    [Fact(DisplayName = "Task 029b: the scoped forwarding guard fires on a scoped method with its own logic (must-fire) and not on a forwarder (must-not-fire)")]
    public void TheScopedForwardingGuardFires_AndAllowsPureForwarding()
    {
        var fires = ForwardingViolations(typeof(IpForwardingControls.Scoped), typeof(IpNumberNormalizer), ["Owned"]).ToList();
        Assert.Contains(fires, v => v.Contains("System.String::ToUpperInvariant", StringComparison.Ordinal));

        Assert.Empty(ForwardingViolations(typeof(IpForwardingControls.Scoped), typeof(IpNumberNormalizer), ["Forwarded"]));
    }

    [Fact(DisplayName = "Task 029: the BFF's IpNumberNormalizer and IpErrorCodes only forward to the shared implementation")]
    public void TheBffNamesOnlyForward()
    {
        Assert.Empty(ForwardingViolations(typeof(BffIpNumberNormalizer), typeof(IpNumberNormalizer)));
        Assert.Empty(ForwardingViolations(typeof(BffIpErrorCodes), typeof(IpRefusalCodes)));

        var forwarded = typeof(BffIpNumberNormalizer).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(new HashSet<string>(StringComparer.Ordinal) { "Normalise", "IdentityNumber", "NormaliseForOffice", "Split" }, forwarded);
    }

    [Fact(DisplayName = "Task 029: the forwarding guard fires on a facade with its own logic (must-fire) and not on a pure forwarder (must-not-fire)")]
    public void TheForwardingGuardFires_AndAllowsPureForwarding()
    {
        var fires = ForwardingViolations(typeof(IpForwardingControls.Reimplements), typeof(IpNumberNormalizer)).ToList();
        Assert.Contains(fires, v => v.Contains("does not call", StringComparison.Ordinal));
        Assert.Contains(fires, v => v.Contains("System.String::ToUpperInvariant", StringComparison.Ordinal));

        Assert.Empty(ForwardingViolations(typeof(IpForwardingControls.Forwards), typeof(IpNumberNormalizer)));
    }

    // ── 4. Derivations before checks (contract §2.3) ────────────────────────────────────────────────────────────────

    /// <summary>Entries where, per table in declaration order, a check comes before a derivation.</summary>
    private static IEnumerable<string> OrderViolations(IEnumerable<InvariantEntry> entries)
    {
        foreach (var table in entries.GroupBy(e => e.TableLogicalName, StringComparer.OrdinalIgnoreCase))
        {
            var seenCheck = false;
            foreach (var entry in table)
            {
                if (entry.Kind == InvariantKind.Check)
                {
                    seenCheck = true;
                }
                else if (seenCheck)
                {
                    yield return $"{table.Key}: derivation {entry.Invariant.Name} is listed after a check";
                }
            }
        }
    }

    /// <summary>
    /// Facts a check reads on the DERIVED row that its <see cref="IRowInvariant.FactsNeeded"/> did not ask for on the row as handed
    /// in (contract §2.2 "a key must come from those inputs, never from a derived value"): such a fact is never loaded, so the check
    /// would refuse every row as undecided.
    /// </summary>
    private static IEnumerable<string> DerivedKeyViolations(IReadOnlyList<InvariantEntry> entries, InvariantRow row, InvariantWriteContext context)
    {
        var derived = new Entity(row.Row.LogicalName, row.Row.Id);
        foreach (var attribute in row.Row.Attributes)
        {
            derived[attribute.Key] = attribute.Value;
        }

        foreach (var entry in entries.Where(e => e.Kind == InvariantKind.Derivation
                                                 && string.Equals(e.TableLogicalName, row.Row.LogicalName, StringComparison.OrdinalIgnoreCase)))
        {
            var proposed = ((IRowDerivation)entry.Invariant).Derive(row, context, ReferenceSnapshot.Empty);
            foreach (var (column, value) in proposed.Proposed)
            {
                derived[column] = value;
            }
        }

        var derivedRow = new InvariantRow(derived, row.Operation);
        foreach (var entry in entries.Where(e => e.Kind == InvariantKind.Check
                                                 && string.Equals(e.TableLogicalName, row.Row.LogicalName, StringComparison.OrdinalIgnoreCase)))
        {
            var asked = entry.Invariant.FactsNeeded(row, context).ToHashSet();
            var recording = new RecordingSnapshot();
            ((IRowCheck)entry.Invariant).Check(derivedRow, context, recording);
            foreach (var read in recording.Reads.Where(r => !asked.Contains(r)))
            {
                yield return $"{row.Row.LogicalName}: check {entry.Invariant.Name} reads {read.Kind.Name} {read.Key} that FactsNeeded did not ask for";
            }
        }
    }

    private static readonly InvariantWriteContext MigrationContext = new(
        new InvariantPrincipal.Migration("ip-import", Guid.Parse("a0290000-0000-4000-8000-0000000000b1"),
            Guid.Parse("a0290000-0000-4000-8000-0000000000a1"), "v1"), null);

    private static InvariantRow NamedRow(string table) =>
        new(new Entity(table) { [IpNumbering.NumberColumn] = "ACME-P2027-0012", [IpNumbering.IpTypeColumn] = new OptionSetValue(659490000) },
            InvariantOperation.Create);

    [Fact(DisplayName = "Task 029: per table the IP invariants list every derivation before every check, and no check keys a fact on a derived value")]
    public void DerivationsRunBeforeChecks()
    {
        var entries = IpInvariants.Entries;
        Assert.Contains(entries, e => e.Invariant is IpReferenceNumberDerivation);
        Assert.Contains(entries, e => e.Invariant is IpNumberCollisionCheck);

        Assert.Empty(OrderViolations(entries));
        foreach (var table in entries.Select(e => e.TableLogicalName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Assert.Empty(DerivedKeyViolations(entries, NamedRow(table), MigrationContext));
        }
    }

    [Fact(DisplayName = "Task 029: the order guard fires on a check listed before a derivation (must-fire) and not on the reverse (must-not-fire)")]
    public void TheOrderGuardFires_AndAllowsDerivationsFirst()
    {
        var derive = new InvariantEntry(IpNumbering.RightTable, 1, IpReferenceNumberDerivation.Instance);
        var check = new InvariantEntry(IpNumbering.RightTable, 1, IpNumberCollisionCheck.Instance);

        Assert.Single(OrderViolations([check, derive]));
        Assert.Empty(OrderViolations([derive, check]));
    }

    [Fact(DisplayName = "Task 029: the derived-key guard fires on a check keyed on a derived column (must-fire) and not on the collision check (must-not-fire)")]
    public void TheDerivedKeyGuardFires_AndAllowsSuppliedKeys()
    {
        var derive = new InvariantEntry(IpNumbering.RightTable, 1, IpReferenceNumberDerivation.Instance);
        var keyedOnDerived = new InvariantEntry(IpNumbering.RightTable, 1, new KeyedOnDerivedNormControl());
        var real = new InvariantEntry(IpNumbering.RightTable, 1, IpNumberCollisionCheck.Instance);

        Assert.NotEmpty(DerivedKeyViolations([derive, keyedOnDerived], NamedRow(IpNumbering.RightTable), MigrationContext));
        Assert.Empty(DerivedKeyViolations([derive, real], NamedRow(IpNumbering.RightTable), MigrationContext));
    }

    /// <summary>A snapshot that records what a check reads and has nothing loaded.</summary>
    private sealed class RecordingSnapshot : IReferenceSnapshot
    {
        internal List<ReferenceFactRequest> Reads { get; } = [];

        public FactLookup<TValue> Lookup<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, TKey key)
            where TKey : notnull
        {
            Reads.Add(kind.For(key));
            return FactLookup<TValue>.NotLoaded;
        }
    }

    /// <summary>Must-fire control: a check that keys the held-number fact on the key copy, which the derivation fills.</summary>
    private sealed class KeyedOnDerivedNormControl : IRowCheck
    {
        public string Name => "control-keyed-on-derived";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
            row.GetMergedValue(IpNumbering.NormColumn) is string norm ? [IpFacts.HeldNumber.For(new IpHeldNumberKey(row.Row.LogicalName, norm))] : [];

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            row.GetMergedValue(IpNumbering.NormColumn) is string norm
            && refs.Lookup(IpFacts.HeldNumber, new IpHeldNumberKey(row.Row.LogicalName, norm)).State == FactState.Absent
                ? CheckResult.Accept
                : CheckResult.Reject("control.undecided", null, "control");
    }

    // ── The scan (as BillingHandlerPurityGuardTests, over the shared assembly) ──────────────────────────────────────

    private static IEnumerable<(Type Caller, MethodBase CallerMethod, MethodBase Target)> ReachableReferences(IEnumerable<Type> roots, Assembly? follow)
    {
        var visited = new HashSet<(Module, int)>();
        var pending = new Queue<MethodBase>();

        void Enqueue(MethodBase method)
        {
            var definition = method.Module.ResolveMethod(method.MetadataToken)!;
            if (visited.Add((definition.Module, definition.MetadataToken)))
            {
                pending.Enqueue(definition);
                if (definition is MethodInfo info
                    && info.GetCustomAttribute<System.Runtime.CompilerServices.StateMachineAttribute>() is not null)
                {
                    Enqueue(IlCallScan.CompiledBody(info));
                }
            }
        }

        foreach (var root in roots)
        {
            foreach (var method in IlCallScan.DeclaredBodies(root))
            {
                Enqueue(method);
            }
        }

        while (pending.TryDequeue(out var current))
        {
            foreach (var target in IlCallScan.ReferencedMethods(current))
            {
                yield return (current.DeclaringType!, current, target);
                if (follow is not null && target.DeclaringType?.Assembly == follow)
                {
                    Enqueue(target);
                }
            }
        }
    }

    private static IEnumerable<string> Violations(IEnumerable<Type> types, Assembly? follow = null)
    {
        foreach (var (caller, callerMethod, target) in ReachableReferences(types, follow))
        {
            if (target.DeclaringType is not { } declaring || IsHashOfBytes(target))
            {
                continue;
            }

            var typeName = declaring.IsGenericType ? declaring.GetGenericTypeDefinition().FullName! : declaring.FullName!;
            var reason =
                ForbiddenNamespaces.FirstOrDefault(ns => typeName.StartsWith(ns + ".", StringComparison.Ordinal))
                ?? ForbiddenTypes.FirstOrDefault(t => typeName == t)
                ?? ForbiddenMembers.Where(m => m.Type == typeName && m.Member == target.Name).Select(m => $"{m.Type}.{m.Member}").FirstOrDefault()
                ?? (declaring.Assembly == SharedAssembly
                    && !IlCallScan.Outermost(declaring).IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)
                    && !AllowedSharedNamespaces.Any(ns => typeName.StartsWith(ns + ".", StringComparison.Ordinal))
                        ? "Spaarke.Dataverse outside the registry contract and the cores"
                        : null);

            if (reason is not null)
            {
                yield return $"{IlCallScan.Outermost(caller).Name}::{callerMethod.Name} calls {typeName}::{target.Name} ({reason})";
            }
        }
    }
}

/// <summary>Must-fire controls for <see cref="IpRuleCoreGuardTests"/>: each method does one impure thing.</summary>
internal static class IpCorePurityControls
{
    internal static int ReadsTheClock() => DateTime.UtcNow.Year;

    internal static int ReadsTheClockWithOffset() => DateTimeOffset.UtcNow.Year;

    internal static int ReadsAProvider() => TimeProvider.System.GetUtcNow().Year;

    internal static int DrawsRandomness() => Random.Shared.Next();

    internal static int DrawsCryptographicRandomness() => RandomNumberGenerator.GetInt32(10);

    internal static byte[] HashesAStream(Stream stream) => SHA256.HashData(stream);

    internal static Guid MintsAnIdentity() => Guid.NewGuid();

    internal static string ReadsAFile() => File.ReadAllText("held-numbers.txt");

    internal static object CallsTheNetwork() => new HttpClient();

    internal static Entity CallsDataverse(IOrganizationService service) =>
        service.Retrieve(IpNumbering.RightTable, Guid.Empty, new Microsoft.Xrm.Sdk.Query.ColumnSet(IpNumbering.NumberColumn));

    internal static object BuildsAQuery() => new Microsoft.Xrm.Sdk.Query.QueryExpression(IpNumbering.RightTable);

    internal static void Waits() => Thread.Sleep(1);
}

/// <summary>Must-not-fire control for <see cref="IpRuleCoreGuardTests"/>: decides over a snapshot fact and a regular expression, and hashes bytes.</summary>
internal static class IpCorePurityPureControl
{
    internal static byte[] HashesBytes(byte[] input) => SHA256.HashData(input);

    internal static bool Held(IReferenceSnapshot refs, string norm) =>
        IpNumbering.HolderOf(refs.Lookup(IpFacts.HeldNumber, new IpHeldNumberKey(IpNumbering.RightTable, norm)), null) == IpNumberHolder.Other
        && System.Text.RegularExpressions.Regex.IsMatch(norm, "^[A-Z0-9-]+$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
}

/// <summary>Controls for the forwarding guard.</summary>
internal static class IpForwardingControls
{
    /// <summary>Must-fire: a "facade" with its own normalising logic.</summary>
    internal static class Reimplements
    {
        internal static string? Normalise(string? printed) => printed?.Trim().ToUpperInvariant();
    }

    /// <summary>Task 029b: a facade with one forwarder (must-not-fire when scoped to it) and one owned method (must-fire).</summary>
    internal static class Scoped
    {
        internal static string? Forwarded(string? printed) => IpNumberNormalizer.Normalise(printed);

        internal static string? Owned(string? printed) => IpNumberNormalizer.Normalise(printed)?.ToUpperInvariant();
    }

    /// <summary>Must-not-fire: a pure forwarder.</summary>
    internal static class Forwards
    {
        internal static string? Normalise(string? printed) => IpNumberNormalizer.Normalise(printed);

        internal static string? IdentityNumber(string? office, string? printed) => IpNumberNormalizer.IdentityNumber(office, printed);
    }
}
