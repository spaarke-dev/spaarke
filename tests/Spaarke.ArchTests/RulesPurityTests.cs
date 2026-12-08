using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Xml.Linq;
using NodaTime;
using NodaTime.Text;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 100 (spec NFR-01, FR-01..FR-03): <c>Spaarke.Rules</c> is a pure core. Facts and a NodaTime
/// <c>LocalDate</c> or <c>Instant</c> go in; a deterministic plan comes out. It reads no clock, touches no file, environment
/// or network, references no Dataverse, ASP.NET or BFF assembly, takes no package but NodaTime, and never formats a date with a
/// culture-sensitive default. The same inputs must give byte-identical output on a Windows laptop, CI and Linux App Service.
/// </summary>
/// <remarks>
/// <para><b>How.</b> Three checks, all on the BUILT product, not on source text, so a comment or a string literal cannot hide or
/// fake a violation: (1) the assembly's referenced assemblies (metadata); (2) the compiled IL of every type, through the one IL
/// reader (<see cref="IlCallScan"/>), for banned method calls and boxing; (3) the project file's package and project references.</para>
///
/// <para><b>Enforced by this test.</b> Each check ships with a MUST-FIRE control (a fixture compiled into this test assembly, never
/// into <c>Spaarke.Rules</c>, that commits the violation, read by the same function) and a MUST-NOT-FIRE control (the sanctioned
/// shape: ISO patterns, time as data, the pinned zone provider) as well as the pass on the clean product assembly.</para>
///
/// <para><b>Banned, and why.</b></para>
/// <list type="bullet">
///   <item><b>Clock:</b> <c>DateTime.Now/UtcNow/Today</c>, <c>DateTimeOffset.Now/UtcNow</c>, <c>TimeProvider</c>, NodaTime's
///   <c>SystemClock</c>. Time is an argument.</item>
///   <item><b>Host:</b> <c>System.IO.File/Directory/FileStream</c>, <c>System.Environment</c>, <c>HttpClient</c>.</item>
///   <item><b>Zones:</b> <c>TimeZoneInfo</c> and <c>DateTimeZoneProviders.Bcl</c> read the host OS tz data, which differs between
///   hosts. Use <c>PinnedTimeZoneData.Zones</c> (NodaTime's embedded TZDB; notes/nodatime-net10.md section 2).</item>
///   <item><b>Culture-sensitive formatting of a NodaTime value:</b> <c>ToString()</c>, <c>ToString(string)</c>, string interpolation
///   and boxing of a <c>LocalDate</c>, <c>ZonedDateTime</c> and friends. The default output depends on the thread culture
///   ("Saturday, February 28, 2026") and changed a hash under invariant globalization (task 007 probe). Format with
///   <c>LocalDatePattern.Iso</c> or <c>ToString(pattern, CultureInfo.InvariantCulture)</c>.</item>
/// </list>
///
/// <para><b>Not covered (known limits).</b> A call made through reflection, a delegate, a dynamic call or an interface the scan
/// cannot resolve to a banned type; a banned API reached from a NodaTime or framework method (only <c>Spaarke.Rules</c>' own
/// bodies are read); a time source smuggled in as a parameter (that is the design). A culture-sensitive call that does not name
/// a NodaTime type or an interpolation handler, such as <c>int.ToString()</c>, is not banned. <c>DateTime</c> as plain data is
/// allowed here; FR-02 ("no DateTime arithmetic") is a review rule, not a guard.</para>
///
/// <para><b>Maintenance.</b> A failure is a prompt to move the code out of <c>Spaarke.Rules</c> (into the BFF or the content CLI),
/// not to widen the list. A new banned API goes in <see cref="Banned"/> with its reason, and a must-fire fixture below.</para>
/// </remarks>
public sealed class RulesPurityTests
{
    private static readonly Assembly RulesAssembly = typeof(Spaarke.Rules.PinnedTimeZoneData).Assembly;

    /// <summary>Referenced-assembly name prefixes the pure core may never have (ordinal; a prefix ends at a name boundary).</summary>
    private static readonly string[] ForbiddenAssemblyPrefixes =
    [
        "Microsoft.PowerPlatform.Dataverse", "Microsoft.Xrm", "Spaarke.Dataverse", "Spaarke.Core", "Spaarke.Scheduling",
        "Sprk.", "Microsoft.AspNetCore", "System.Net.Http",
    ];

    /// <summary>The only package the project file may reference (ADR-029, NFR-11).</summary>
    private const string OnlyAllowedPackage = "NodaTime";

    private sealed record BannedApi(string Type, string? Member, string Category, string Why);

    private static readonly BannedApi[] Banned =
    [
        new("System.DateTime", "get_Now", "clock", "reads the clock; time is an argument"),
        new("System.DateTime", "get_UtcNow", "clock", "reads the clock; time is an argument"),
        new("System.DateTime", "get_Today", "clock", "reads the clock; time is an argument"),
        new("System.DateTimeOffset", "get_Now", "clock", "reads the clock; time is an argument"),
        new("System.DateTimeOffset", "get_UtcNow", "clock", "reads the clock; time is an argument"),
        new("System.TimeProvider", null, "clock", "a clock; time is an argument"),
        new("NodaTime.SystemClock", null, "clock", "reads the clock; time is an argument"),
        new("System.Environment", null, "host", "reads the host environment"),
        new("System.IO.File", null, "host", "file I/O"),
        new("System.IO.Directory", null, "host", "file I/O"),
        new("System.IO.FileStream", null, "host", "file I/O"),
        new("System.Net.Http.HttpClient", null, "host", "network I/O"),
        new("System.TimeZoneInfo", null, "zone", "reads the host OS tz data; use PinnedTimeZoneData.Zones"),
        new("NodaTime.DateTimeZoneProviders", "get_Bcl", "zone", "reads the host OS tz data; use PinnedTimeZoneData.Zones"),
        new("NodaTime.TimeZones.BclDateTimeZone", null, "zone", "reads the host OS tz data; use PinnedTimeZoneData.Zones"),
    ];

    /// <summary>NodaTime value types whose default text depends on the thread culture.</summary>
    private static readonly HashSet<string> FormatSensitiveNodaTypes = new(StringComparer.Ordinal)
    {
        "NodaTime.LocalDate", "NodaTime.LocalDateTime", "NodaTime.LocalTime", "NodaTime.ZonedDateTime",
        "NodaTime.OffsetDateTime", "NodaTime.OffsetDate", "NodaTime.OffsetTime", "NodaTime.Instant", "NodaTime.Offset",
        "NodaTime.Duration",
    };

    private const string FormatAdvice = "culture-sensitive default; format with LocalDatePattern.Iso or ToString(pattern, CultureInfo.InvariantCulture)";

    // ── The product ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "NFR-01: Spaarke.Rules references no Dataverse, ASP.NET, HTTP or BFF assembly")]
    public void RulesReferencesNoForbiddenAssembly()
    {
        var violations = ReferenceViolations(RulesAssembly);

        Assert.True(
            violations.Count == 0,
            "Spaarke.Rules is the pure core (NFR-01) and must not reference: " + string.Join(", ", violations)
            + ". Move that code to the BFF or the content CLI; the core takes facts and a LocalDate or Instant as arguments.");
    }

    [Fact(DisplayName = "NFR-01: Spaarke.Rules reads no clock, file, environment or network and formats no date with the thread culture")]
    public void RulesCompiledCodeIsPure()
    {
        var types = RulesAssembly.GetTypes();
        var violations = CodeViolations(types);

        Assert.True(
            violations.Count == 0,
            "Spaarke.Rules must be deterministic and free of host state (NFR-01). Found:\n  " + string.Join("\n  ", violations));

        // Non-vacuous: the scan really reads the product's IL. PinnedTimeZoneData builds its zone cache from NodaTime's
        // embedded TZDB, so that call must be visible, and the assembly must have bodies to scan.
        Assert.Contains(types, t => t.FullName == "Spaarke.Rules.PinnedTimeZoneData");
        Assert.Contains(
            IlCallScan.MethodReferences(types),
            r => r.Target is { Name: "get_Default", DeclaringType.FullName: "NodaTime.TimeZones.TzdbDateTimeZoneSource" });
    }

    [Fact(DisplayName = "ADR-029: Spaarke.Rules.csproj references no project and no package but NodaTime")]
    public void RulesProjectFileTakesOnlyNodaTime()
    {
        var csproj = Path.Combine(SourceScan.RepoRoot, "src", "server", "shared", "Spaarke.Rules", "Spaarke.Rules.csproj");
        var violations = ProjectFileViolations(File.ReadAllText(csproj));

        Assert.True(
            violations.Count == 0,
            "Spaarke.Rules.csproj may reference NodaTime only (ADR-029, NFR-11) and no project. A new package or project needs an "
            + "escalation, not a guard edit: " + string.Join("; ", violations));
    }

    // ── Must-fire controls: the detector sees a seeded violation ──────────────────────────────────────────────────────

    [Fact(DisplayName = "NFR-01 control: the guard fires on DateTime.Now, DateTimeOffset.UtcNow and the other clock reads")]
    public void GuardFiresOnClockReads()
    {
        var violations = CodeViolations([typeof(RulesPurityControlClock)]);

        Assert.Contains(violations, v => v.Contains("clock: System.DateTime::get_Now", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("clock: System.DateTime::get_UtcNow", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("clock: System.DateTime::get_Today", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("clock: System.DateTimeOffset::get_Now", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("clock: System.DateTimeOffset::get_UtcNow", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("clock: NodaTime.SystemClock", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "NFR-01 control: the guard fires on file, environment, network and host time-zone use")]
    public void GuardFiresOnHostAccess()
    {
        var violations = CodeViolations([typeof(RulesPurityControlHost)]);

        Assert.Contains(violations, v => v.Contains("host: System.IO.File::ReadAllText", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("host: System.Environment::GetEnvironmentVariable", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("host: System.Net.Http.HttpClient::.ctor", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("zone: System.TimeZoneInfo::get_Local", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("zone: NodaTime.DateTimeZoneProviders::get_Bcl", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "NFR-01 control: the guard fires on culture-sensitive default formatting of a NodaTime value")]
    public void GuardFiresOnCultureSensitiveFormatting()
    {
        var violations = CodeViolations([typeof(RulesPurityControlFormat)]);

        // Each fixture method commits exactly one kind of default formatting; every one must be named.
        foreach (var method in new[] { "DirectToString", "ZonedToString", "Interpolated", "InterpolatedWithSpec", "Boxed" })
        {
            Assert.Contains(violations, v => v.StartsWith($"RulesPurityControlFormat::{method} ", StringComparison.Ordinal));
        }

        Assert.All(violations, v => Assert.Contains("format:", v, StringComparison.Ordinal));
        Assert.Equal(5, violations.Select(v => v[..v.IndexOf(" uses ", StringComparison.Ordinal)]).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact(DisplayName = "NFR-01 control: the reference check fires on an assembly that references Dataverse and ASP.NET")]
    public void GuardFiresOnForbiddenAssemblyReferences()
    {
        // This test assembly references the BFF, Spaarke.Dataverse, Spaarke.Core and ASP.NET Core.
        var violations = ReferenceViolations(typeof(RulesPurityTests).Assembly);

        Assert.Contains(violations, v => v.StartsWith("Spaarke.Dataverse", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("Spaarke.Core", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("Sprk.Bff.Api", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "ADR-029 control: the project-file check fires on a second package and on a project reference")]
    public void GuardFiresOnExtraPackagesAndProjects()
    {
        const string offending = """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="NodaTime" Version="3.3.7" />
                <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                <ProjectReference Include="..\Spaarke.Core\Spaarke.Core.csproj" />
              </ItemGroup>
            </Project>
            """;

        var violations = ProjectFileViolations(offending);

        Assert.Contains(violations, v => v.Contains("package Newtonsoft.Json", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("project reference ..\\Spaarke.Core\\Spaarke.Core.csproj", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains("package NodaTime", StringComparison.Ordinal));
    }

    // ── Must-not-fire controls: the sanctioned shape passes ───────────────────────────────────────────────────────────

    [Fact(DisplayName = "NFR-01 control: the guard does not fire on ISO formatting, time as data and the pinned zone provider")]
    public void GuardDoesNotFireOnTheSanctionedShape()
    {
        var violations = CodeViolations([typeof(RulesPurityControlClean)]);

        Assert.Empty(violations);

        // The clean fixture really contains the shapes it claims: it formats, it holds a NodaTime value and it reads zones.
        var references = IlCallScan.MethodReferences([typeof(RulesPurityControlClean)]).Select(r => r.Target).ToList();
        Assert.Contains(references, m => m.DeclaringType?.FullName == "NodaTime.Text.LocalDatePattern" && m.Name == "Format");
        Assert.Contains(references, m => m.DeclaringType?.FullName == "NodaTime.LocalDate" && m.Name == "ToString" && m.GetParameters().Length == 2);
        Assert.Contains(references, m => m.DeclaringType?.FullName == "NodaTime.LocalDate" && m.Name == "PlusMonths");
    }

    [Fact(DisplayName = "ADR-029 control: the project-file check does not fire on a NodaTime-only project")]
    public void GuardDoesNotFireOnANodaTimeOnlyProject()
    {
        const string clean = """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <PackageReference Include="NodaTime" Version="3.3.7" />
              </ItemGroup>
            </Project>
            """;

        Assert.Empty(ProjectFileViolations(clean));
    }

    // ── The detectors ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Referenced assemblies of <paramref name="assembly"/> whose name starts with a forbidden prefix, "name (reason)".</summary>
    private static List<string> ReferenceViolations(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => ForbiddenAssemblyPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(name => name + " (assembly reference)")
            .ToList();

    /// <summary>"Type::Method uses category: Declaring::Member (why)" for every banned call, interpolation or box in the compiled bodies of <paramref name="types"/>.</summary>
    private static List<string> CodeViolations(IEnumerable<Type> types)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            foreach (var body in IlCallScan.DeclaredBodies(type))
            {
                var owner = $"{IlCallScan.Outermost(type).Name}::{IlCallScan.SourceMethodName(type, body)}";

                foreach (var target in IlCallScan.ReferencedMethods(body))
                {
                    if (Classify(target) is { } reason)
                    {
                        found.Add($"{owner} uses {reason}");
                    }
                }

                var instructions = IlCallScan.Instructions(body);
                for (var i = 0; i < instructions.Count; i++)
                {
                    var instruction = instructions[i];
                    if (instruction.OpCode != OpCodes.Box && instruction.OpCode != OpCodes.Constrained)
                    {
                        continue;
                    }

                    var named = IlCallScan.Resolve<Type>(body, instruction.Operand, (module, token, typeArgs, methodArgs) => module.ResolveType(token, typeArgs, methodArgs));
                    if (named is null || !IsFormatSensitive(named))
                    {
                        continue;
                    }

                    if (instruction.OpCode == OpCodes.Box)
                    {
                        // string.Concat(object), string.Format, IFormattable: every route from a boxed value to text is culture-bound.
                        found.Add($"{owner} uses format: box {Unwrap(named).FullName} ({FormatAdvice})");
                    }
                    else if (i + 1 < instructions.Count
                             && instructions[i + 1].OpCode.OperandType == OperandType.InlineMethod
                             && IlCallScan.Resolve<MethodBase>(body, instructions[i + 1].Operand, (module, token, typeArgs, methodArgs) => module.ResolveMethod(token, typeArgs, methodArgs)) is { Name: "ToString" } toString
                             && toString.GetParameters().Length == 0)
                    {
                        // The compiler calls a struct's own ToString() as "constrained. <struct> callvirt Object::ToString()", so the
                        // call's declaring type is Object: the constrained type is the one that names the NodaTime value.
                        found.Add($"{owner} uses format: {Unwrap(named).FullName}::ToString() ({FormatAdvice})");
                    }
                }
            }
        }

        return found.ToList();
    }

    private static string? Classify(MethodBase target)
    {
        var declaring = target.DeclaringType;
        if (declaring is null)
        {
            return null;
        }

        var typeName = declaring.IsGenericType ? declaring.GetGenericTypeDefinition().FullName! : declaring.FullName!;

        var banned = Banned.FirstOrDefault(b => b.Type == typeName && (b.Member is null || b.Member == target.Name));
        if (banned is not null)
        {
            return $"{banned.Category}: {typeName}::{target.Name} ({banned.Why})";
        }

        // NodaTime's only other overload, ToString(string, IFormatProvider), names its culture; the parameterless one uses the thread's.
        if (FormatSensitiveNodaTypes.Contains(typeName) && target.Name == "ToString" && target.GetParameters().Length == 0)
        {
            return $"format: {typeName}::ToString() ({FormatAdvice})";
        }

        if (typeName == "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler"
            && target.Name == "AppendFormatted"
            && target.IsGenericMethod
            && target.GetGenericArguments() is [var argument]
            && IsFormatSensitive(argument))
        {
            return $"format: interpolation of {Unwrap(argument).FullName} ({FormatAdvice})";
        }

        return null;
    }

    private static Type Unwrap(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool IsFormatSensitive(Type type) =>
        Unwrap(type).FullName is { } name && FormatSensitiveNodaTypes.Contains(name);

    /// <summary>The project file's references that the pure core may not have: any project, any package but NodaTime.</summary>
    private static List<string> ProjectFileViolations(string csprojXml)
    {
        var project = XDocument.Parse(csprojXml).Root!;
        var violations = new List<string>();

        foreach (var reference in project.Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
        {
            violations.Add($"project reference {reference.Attribute("Include")?.Value}");
        }

        foreach (var package in project.Descendants().Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion"))
        {
            var id = package.Attribute("Include")?.Value ?? package.Attribute("Update")?.Value ?? "(unnamed)";
            if (!string.Equals(id, OnlyAllowedPackage, StringComparison.Ordinal))
            {
                violations.Add($"package {id}");
            }
        }

        return violations.Order(StringComparer.Ordinal).ToList();
    }
}

// ── Compiled fixtures for the controls. Never called; compiled into THIS assembly, never into Spaarke.Rules. ─────────────

/// <summary>MUST-FIRE control: every clock read.</summary>
internal static class RulesPurityControlClock
{
    internal static void Reads()
    {
        _ = DateTime.Now;
        _ = DateTime.UtcNow;
        _ = DateTime.Today;
        _ = DateTimeOffset.Now;
        _ = DateTimeOffset.UtcNow;
        _ = SystemClock.Instance.GetCurrentInstant();
    }
}

/// <summary>MUST-FIRE control: file, environment, network and host time-zone access.</summary>
internal static class RulesPurityControlHost
{
    internal static void Touches()
    {
        _ = File.ReadAllText("x");
        _ = Environment.GetEnvironmentVariable("x");
        using var client = new HttpClient();
        _ = TimeZoneInfo.Local;
        _ = DateTimeZoneProviders.Bcl;
    }
}

/// <summary>MUST-FIRE control: one culture-sensitive default per method.</summary>
internal static class RulesPurityControlFormat
{
    internal static string DirectToString(LocalDate date) => date.ToString();

    internal static string ZonedToString(ZonedDateTime moment) => moment.ToString();

    internal static string Interpolated(LocalDate date) => $"due {date}";

    internal static string InterpolatedWithSpec(LocalDate date) => $"due {date:yyyy-MM-dd}";

    internal static string Boxed(LocalDate date) => string.Concat("due ", (object)date);
}

/// <summary>MUST-NOT-FIRE control: the sanctioned shape. Time as data, ISO and invariant formatting, the pinned zones.</summary>
internal static class RulesPurityControlClean
{
    internal static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    internal static string Invariant(LocalDate date) => date.ToString("uuuu-MM-dd", CultureInfo.InvariantCulture);

    internal static LocalDate NextMonth(LocalDate date) => date.PlusMonths(1);

    internal static LocalDate InOfficeZone(Instant when, string zoneId) =>
        when.InZone(Spaarke.Rules.PinnedTimeZoneData.Zones[zoneId]).Date;

    internal static DateTime FixedPoint() => new(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc);

    internal static string Count(int count, string label) => $"{count} {label}";

    internal static Dictionary<LocalDate, int> Index(LocalDate date) => new() { [date] = 1, [default] = 0 };
}
