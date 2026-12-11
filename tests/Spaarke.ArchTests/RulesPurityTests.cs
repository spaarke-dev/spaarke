using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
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
///   <item><b>Host:</b> <c>System.IO.File/Directory/FileStream/FileInfo/DirectoryInfo/FileSystemInfo/DriveInfo</c>, the path-string
///   constructors of <c>StreamReader</c> and <c>StreamWriter</c> (a <c>Stream</c> the caller supplies is fine), <c>System.Environment</c>,
///   <c>HttpClient</c>, and any referenced <c>System.Net.*</c> assembly (sockets, mail, DNS, WebClient and the rest).</item>
///   <item><b>Randomness and timing:</b> <c>Guid.NewGuid/CreateVersion7</c>, <c>System.Random</c> (every member, seeded or not),
///   <c>RandomNumberGenerator</c>, <c>Stopwatch</c>. The same inputs must give the same bytes, and nothing times itself.</item>
///   <item><b>Zones:</b> <c>TimeZoneInfo</c> and <c>DateTimeZoneProviders.Bcl</c> read the host OS tz data, which differs between
///   hosts. Use <c>PinnedTimeZoneData.Zones</c> (NodaTime's embedded TZDB; notes/nodatime-net10.md section 2). So do the host-zone
///   conversions <c>DateTime.ToLocalTime/ToUniversalTime</c>, <c>DateTimeOffset.ToLocalTime/LocalDateTime</c>.</item>
///   <item><b>Culture-sensitive formatting of a NodaTime value:</b> <c>ToString()</c>, <c>ToString(string)</c>, string interpolation
///   and boxing of a <c>LocalDate</c>, <c>ZonedDateTime</c> and friends. The default output depends on the thread culture
///   ("Saturday, February 28, 2026") and changed a hash under invariant globalization (task 007 probe). Format with
///   <c>LocalDatePattern.Iso</c> or <c>ToString(pattern, CultureInfo.InvariantCulture)</c>. The same holds for the interpolation
///   handlers of <c>StringBuilder.Append($"...")</c>, <c>Span.TryWrite($"...")</c> and any other type marked
///   <c>[InterpolatedStringHandler]</c>, for <c>string.Join/Concat</c> and <c>StringBuilder.AppendJoin</c> over a NodaTime value
///   type, for every NodaTime <c>*Pattern.CreateWithCurrentCulture</c>, and for reading the thread culture at all
///   (<c>CultureInfo.CurrentCulture/CurrentUICulture</c>, <c>Thread.CurrentCulture</c>). Name the culture instead:
///   <c>CreateWithInvariantCulture</c>, <c>Create(text, CultureInfo.InvariantCulture)</c>.</item>
/// </list>
///
/// <para><b>Not covered (known limits).</b> A call made through reflection, a delegate, a dynamic call or an interface the scan
/// cannot resolve to a banned type; a banned API reached from a NodaTime or framework method (only <c>Spaarke.Rules</c>' own
/// bodies are read), including a NodaTime or <c>System.Net.WebUtility</c> call that reads host state inside itself; a time source
/// or <c>IClock</c> smuggled in as a parameter (that is the design). A culture-sensitive call that does not name a NodaTime type
/// or an interpolation handler, such as <c>int.ToString()</c> or <c>DateTime.Parse(string)</c>, is not banned. A NodaTime
/// <c>ToString(pattern, null)</c> (a null provider means the thread culture) is not seen: the guard does not read arguments.
/// A generic <c>T: IFormattable</c> formatted through a type parameter is not seen, and neither is a call inside a lambda of a
/// must-fire fixture (a fixture is scanned without its nested types). The csproj check reads the project file only: a package
/// that arrives through a <c>Directory.Build.props</c>, an import or a transitive dependency of NodaTime is not seen by it (the
/// referenced-assembly check still sees what it brings into the compiled code). Other nondeterminism not listed
/// (<c>Process</c>, <c>Thread.Sleep</c>, <c>Task.Delay</c>, <c>Path.GetTempPath/GetFullPath</c>, <c>AppContext</c>,
/// <c>Console</c>, <c>GC</c>, <c>DateTime.Parse</c> of a culture-bound string) is a review rule. <c>DateTime</c> as plain data is
/// allowed here; FR-02 ("no DateTime arithmetic") is a review rule, not a guard.</para>
///
/// <para><b>Maintenance.</b> A failure is a prompt to move the code out of <c>Spaarke.Rules</c> (into the BFF or the content CLI),
/// not to widen the list. A new banned API goes in <see cref="Banned"/> with its reason, and a must-fire fixture below.</para>
/// </remarks>
public sealed class RulesPurityTests
{
    private static readonly Assembly RulesAssembly = typeof(Spaarke.Rules.PinnedTimeZoneData).Assembly;

    /// <summary>
    /// Referenced-assembly name prefixes the pure core may never have (ordinal; see <see cref="MatchesAssemblyPrefix"/>: a prefix
    /// ends at a name boundary). <c>System.Net.</c> covers every network assembly (Http, Sockets, Mail, NameResolution,
    /// NetworkInformation, Security, Ping, WebClient, WebSockets, Requests); the core needs none of them.
    /// </summary>
    private static readonly string[] ForbiddenAssemblyPrefixes =
    [
        "Microsoft.PowerPlatform.Dataverse", "Microsoft.Xrm", "Spaarke.Dataverse", "Spaarke.Core", "Spaarke.Scheduling",
        "Sprk.", "Microsoft.AspNetCore", "System.Net.",
    ];

    /// <summary>The only package the project file may reference (ADR-029, NFR-11).</summary>
    private const string OnlyAllowedPackage = "NodaTime";

    /// <param name="When">Narrows a row to some overloads (null: every overload of <paramref name="Member"/>).</param>
    private sealed record BannedApi(string Type, string? Member, string Category, string Why, Func<MethodBase, bool>? When = null);

    private static bool FirstParameterIsString(MethodBase method) =>
        method.GetParameters() is [{ ParameterType: var first }, ..] && first == typeof(string);

    private const string ZoneWhy = "reads the host OS time zone; use PinnedTimeZoneData.Zones";
    private const string CultureWhy = "reads the thread culture; name a culture (CultureInfo.InvariantCulture) or use LocalDatePattern.Iso";
    private const string RandomWhy = "randomness; the core takes every input as an argument";

    private static readonly BannedApi[] Banned =
    [
        new("System.DateTime", "get_Now", "clock", "reads the clock; time is an argument"),
        new("System.DateTime", "get_UtcNow", "clock", "reads the clock; time is an argument"),
        new("System.DateTime", "get_Today", "clock", "reads the clock; time is an argument"),
        new("System.DateTimeOffset", "get_Now", "clock", "reads the clock; time is an argument"),
        new("System.DateTimeOffset", "get_UtcNow", "clock", "reads the clock; time is an argument"),
        new("System.DateTime", "ToLocalTime", "zone", ZoneWhy),
        new("System.DateTime", "ToUniversalTime", "zone", "a Local or Unspecified DateTime is converted with the host OS time zone; use PinnedTimeZoneData.Zones"),
        new("System.DateTimeOffset", "ToLocalTime", "zone", ZoneWhy),
        new("System.DateTimeOffset", "get_LocalDateTime", "zone", ZoneWhy),
        new("System.TimeProvider", null, "clock", "a clock; time is an argument"),
        new("NodaTime.SystemClock", null, "clock", "reads the clock; time is an argument"),
        new("System.Environment", null, "host", "reads the host environment"),
        new("System.IO.File", null, "host", "file I/O"),
        new("System.IO.Directory", null, "host", "file I/O"),
        new("System.IO.FileStream", null, "host", "file I/O"),
        new("System.IO.FileInfo", null, "host", "file I/O"),
        new("System.IO.DirectoryInfo", null, "host", "file I/O"),
        new("System.IO.FileSystemInfo", null, "host", "file I/O"),
        new("System.IO.DriveInfo", null, "host", "reads the host drives"),
        new("System.IO.StreamReader", ".ctor", "host", "file I/O when given a path; read a Stream the caller supplies", FirstParameterIsString),
        new("System.IO.StreamWriter", ".ctor", "host", "file I/O when given a path; write to a Stream the caller supplies", FirstParameterIsString),
        new("System.Net.Http.HttpClient", null, "host", "network I/O"),
        new("System.TimeZoneInfo", null, "zone", "reads the host OS tz data; use PinnedTimeZoneData.Zones"),
        new("NodaTime.DateTimeZoneProviders", "get_Bcl", "zone", "reads the host OS tz data; use PinnedTimeZoneData.Zones"),
        new("NodaTime.TimeZones.BclDateTimeZone", null, "zone", "reads the host OS tz data; use PinnedTimeZoneData.Zones"),
        new("System.Guid", "NewGuid", "random", RandomWhy),
        new("System.Guid", "CreateVersion7", "random", RandomWhy + " (and it reads the clock)"),
        new("System.Random", null, "random", RandomWhy + " (a seeded Random is banned too: the sequence is the framework's to change)"),
        new("System.Security.Cryptography.RandomNumberGenerator", null, "random", RandomWhy),
        new("System.Diagnostics.Stopwatch", null, "timing", "reads a timer; the core is not timed from inside"),
        new("System.Globalization.CultureInfo", "get_CurrentCulture", "culture", CultureWhy),
        new("System.Globalization.CultureInfo", "get_CurrentUICulture", "culture", CultureWhy),
        new("System.Globalization.CultureInfo", "get_InstalledUICulture", "culture", CultureWhy),
        new("System.Globalization.CultureInfo", "get_DefaultThreadCurrentCulture", "culture", CultureWhy),
        new("System.Globalization.CultureInfo", "get_DefaultThreadCurrentUICulture", "culture", CultureWhy),
        new("System.Threading.Thread", "get_CurrentCulture", "culture", CultureWhy),
        new("System.Threading.Thread", "get_CurrentUICulture", "culture", CultureWhy),
    ];

    /// <summary>
    /// NodaTime value types whose default text depends on the thread culture, or may. Probed 2026-12-08 under 11 cultures (en-US,
    /// fr-FR, sv-SE, ar-SA, th-TH, fa-IR, ja-JP, de-DE, he-IL, hi-IN, ps-AF): <c>LocalDate</c>, <c>LocalDateTime</c>, <c>LocalTime</c>
    /// and <c>YearMonth</c> differ per culture; the others listed here printed the same, and stay because the guard errs towards
    /// banning the default. <c>AnnualDate</c>, <c>Period</c>, <c>Interval</c> and <c>DateInterval</c> printed the same under all
    /// 11 (fixed ISO-style patterns) and are NOT listed; add one if a probe ever shows a difference.
    /// </summary>
    private static readonly HashSet<string> FormatSensitiveNodaTypes = new(StringComparer.Ordinal)
    {
        "NodaTime.LocalDate", "NodaTime.LocalDateTime", "NodaTime.LocalTime", "NodaTime.ZonedDateTime",
        "NodaTime.OffsetDateTime", "NodaTime.OffsetDate", "NodaTime.OffsetTime", "NodaTime.Instant", "NodaTime.Offset",
        "NodaTime.Duration", "NodaTime.YearMonth",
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

    [Fact(DisplayName = "NFR-01 control: the guard fires on StringBuilder and span interpolation, Join/Concat, current-culture patterns and YearMonth")]
    public void GuardFiresOnTheOtherCultureRoutes()
    {
        var violations = CodeViolations([typeof(RulesPurityControlFormatMore)]);

        AssertEachMethodIsNamed(
            violations,
            nameof(RulesPurityControlFormatMore),
            new Dictionary<string, string>
            {
                [nameof(RulesPurityControlFormatMore.AppendInterpolated)] = "format: interpolation of NodaTime.LocalDate",
                [nameof(RulesPurityControlFormatMore.TryWriteInterpolated)] = "format: interpolation of NodaTime.LocalDate",
                [nameof(RulesPurityControlFormatMore.JoinArray)] = "format: System.String::Join<NodaTime.LocalDate>",
                [nameof(RulesPurityControlFormatMore.JoinEnumerable)] = "format: System.String::Join<NodaTime.LocalDate>",
                [nameof(RulesPurityControlFormatMore.ConcatEnumerable)] = "format: System.String::Concat<NodaTime.LocalDate>",
                [nameof(RulesPurityControlFormatMore.AppendJoin)] = "format: System.Text.StringBuilder::AppendJoin<NodaTime.LocalDate>",
                [nameof(RulesPurityControlFormatMore.CurrentCulturePattern)] = "culture: NodaTime.Text.LocalDatePattern::CreateWithCurrentCulture",
                [nameof(RulesPurityControlFormatMore.YearMonthCurrentCulturePattern)] = "culture: NodaTime.Text.YearMonthPattern::CreateWithCurrentCulture",
                [nameof(RulesPurityControlFormatMore.CurrentCulture)] = "culture: System.Globalization.CultureInfo::get_CurrentCulture",
                [nameof(RulesPurityControlFormatMore.CurrentUiCulture)] = "culture: System.Globalization.CultureInfo::get_CurrentUICulture",
                [nameof(RulesPurityControlFormatMore.ThreadCulture)] = "culture: System.Threading.Thread::get_CurrentCulture",
                [nameof(RulesPurityControlFormatMore.YearMonthToString)] = "format: NodaTime.YearMonth::ToString()",
                [nameof(RulesPurityControlFormatMore.YearMonthInterpolated)] = "format: interpolation of NodaTime.YearMonth",
            });
    }

    [Fact(DisplayName = "NFR-01 control: the guard fires on path-based file I/O, host time-zone conversion, randomness and timers")]
    public void GuardFiresOnTheOtherHostRoutes()
    {
        var violations = CodeViolations([typeof(RulesPurityControlHostMore)]);

        AssertEachMethodIsNamed(
            violations,
            nameof(RulesPurityControlHostMore),
            new Dictionary<string, string>
            {
                [nameof(RulesPurityControlHostMore.ReaderByPath)] = "host: System.IO.StreamReader::.ctor",
                [nameof(RulesPurityControlHostMore.WriterByPath)] = "host: System.IO.StreamWriter::.ctor",
                [nameof(RulesPurityControlHostMore.FileStreamByPath)] = "host: System.IO.FileStream::.ctor",
                [nameof(RulesPurityControlHostMore.FileInfoByPath)] = "host: System.IO.FileInfo::.ctor",
                [nameof(RulesPurityControlHostMore.DirectoryInfoByPath)] = "host: System.IO.DirectoryInfo::.ctor",
                [nameof(RulesPurityControlHostMore.Drive)] = "host: System.IO.DriveInfo::.ctor",
                [nameof(RulesPurityControlHostMore.DateTimeToLocal)] = "zone: System.DateTime::ToLocalTime",
                [nameof(RulesPurityControlHostMore.DateTimeToUniversal)] = "zone: System.DateTime::ToUniversalTime",
                [nameof(RulesPurityControlHostMore.OffsetToLocal)] = "zone: System.DateTimeOffset::ToLocalTime",
                [nameof(RulesPurityControlHostMore.OffsetLocalDateTime)] = "zone: System.DateTimeOffset::get_LocalDateTime",
                [nameof(RulesPurityControlHostMore.NewGuid)] = "random: System.Guid::NewGuid",
                [nameof(RulesPurityControlHostMore.Version7)] = "random: System.Guid::CreateVersion7",
                [nameof(RulesPurityControlHostMore.RandomCtor)] = "random: System.Random::.ctor",
                [nameof(RulesPurityControlHostMore.SeededRandom)] = "random: System.Random::.ctor",
                [nameof(RulesPurityControlHostMore.RandomShared)] = "random: System.Random::get_Shared",
                [nameof(RulesPurityControlHostMore.CryptoRandom)] = "random: System.Security.Cryptography.RandomNumberGenerator::GetBytes",
                [nameof(RulesPurityControlHostMore.StopwatchStart)] = "timing: System.Diagnostics.Stopwatch::StartNew",
                [nameof(RulesPurityControlHostMore.StopwatchCtor)] = "timing: System.Diagnostics.Stopwatch::.ctor",
            });
    }

    /// <summary>Each fixture method in <paramref name="expected"/> is named, with its reason; nothing else in the fixture is.</summary>
    private static void AssertEachMethodIsNamed(List<string> violations, string fixture, Dictionary<string, string> expected)
    {
        foreach (var (method, reason) in expected)
        {
            Assert.Contains(violations, v => v.StartsWith($"{fixture}::{method} uses ", StringComparison.Ordinal) && v.Contains(reason, StringComparison.Ordinal));
        }

        var owners = violations.Select(v => v[..v.IndexOf(" uses ", StringComparison.Ordinal)]).Distinct(StringComparer.Ordinal).ToList();
        Assert.Equal(expected.Count, owners.Count);
    }

    [Fact(DisplayName = "NFR-01 control: an assembly-name prefix ends at a name boundary and a prefix ending in a dot matches any continuation")]
    public void GuardMatchesAssemblyPrefixesAtANameBoundary()
    {
        // Fire: the name, a dotted continuation, a dotted prefix, the whole System.Net family.
        var fired = ReferenceViolations(
        [
            "Spaarke.Core", "Spaarke.Core.Abstractions", "Sprk.Bff.Api", "System.Net.Http", "System.Net.Sockets",
            "System.Net.Mail", "System.Net.NameResolution", "System.Net.WebClient", "Microsoft.Xrm.Sdk",
        ]);

        Assert.Equal(9, fired.Count);

        // Do not fire: a name that merely starts with the same letters, and the pure parts of System.
        var quiet = ReferenceViolations(
        [
            "Spaarke.CoreTools", "Spaarke.Dataverses", "Sprk", "Microsoft.AspNetCoreExtras", "System.Network", "System.Runtime",
            "System.Collections", "System.Globalization", "NodaTime",
        ]);

        Assert.Empty(quiet);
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

        // The fixtures use HttpClient, so this assembly references System.Net.Http: the System.Net. prefix must catch it.
        Assert.Contains(violations, v => v.StartsWith("System.Net.", StringComparison.Ordinal));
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

        // ...and the look-alikes of the banned routes: the Stream constructors, the invariant pattern, a string-only Join, a
        // non-NodaTime interpolation through the StringBuilder handler, a UTC conversion that needs no host zone.
        Assert.Contains(references, m => m.DeclaringType?.FullName == "System.IO.StreamReader" && m.IsConstructor && m.GetParameters()[0].ParameterType == typeof(Stream));
        Assert.Contains(references, m => m.DeclaringType?.FullName == "System.IO.StreamWriter" && m.IsConstructor && m.GetParameters()[0].ParameterType == typeof(Stream));
        Assert.Contains(references, m => m.DeclaringType?.FullName == "NodaTime.Text.LocalDatePattern" && m.Name == "CreateWithInvariantCulture");
        Assert.Contains(references, m => m.DeclaringType?.FullName == "System.String" && m.Name == "Join" && m.IsGenericMethod);
        Assert.Contains(references, m => m.DeclaringType?.FullName == "System.Text.StringBuilder+AppendInterpolatedStringHandler" && m.Name == "AppendFormatted");
        Assert.Contains(references, m => m.DeclaringType?.FullName == "System.DateTimeOffset" && m.Name == "ToUniversalTime");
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
        ReferenceViolations(assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty));

    private static List<string> ReferenceViolations(IEnumerable<string> assemblyNames) =>
        assemblyNames
            .Where(name => ForbiddenAssemblyPrefixes.Any(p => MatchesAssemblyPrefix(name, p)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(name => name + " (assembly reference)")
            .ToList();

    /// <summary>
    /// True when <paramref name="name"/> is the prefix, or continues it at a name boundary: the next character is '.'. A prefix that
    /// itself ends in '.' (<c>Sprk.</c>, <c>System.Net.</c>) is already a boundary and matches any continuation. So
    /// <c>Spaarke.Core</c> matches <c>Spaarke.Core</c> and <c>Spaarke.Core.Abstractions</c>, not <c>Spaarke.CoreTools</c>.
    /// </summary>
    private static bool MatchesAssemblyPrefix(string name, string prefix) =>
        name.StartsWith(prefix, StringComparison.Ordinal)
        && (prefix.EndsWith('.') || name.Length == prefix.Length || name[prefix.Length] == '.');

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

        var banned = Banned.FirstOrDefault(b => b.Type == typeName && (b.Member is null || b.Member == target.Name) && (b.When is null || b.When(target)));
        if (banned is not null)
        {
            return $"{banned.Category}: {typeName}::{target.Name} ({banned.Why})";
        }

        // Every NodaTime pattern factory that binds the thread culture (LocalDatePattern.CreateWithCurrentCulture and its siblings).
        // The ones that name a culture (CreateWithInvariantCulture, Create(text, culture)) are the sanctioned route.
        if (target.Name == "CreateWithCurrentCulture"
            && typeName.StartsWith("NodaTime.Text.", StringComparison.Ordinal)
            && typeName.EndsWith("Pattern", StringComparison.Ordinal))
        {
            return $"culture: {typeName}::CreateWithCurrentCulture ({CultureWhy})";
        }

        // NodaTime's only other overload, ToString(string, IFormatProvider), names its culture; the parameterless one uses the thread's.
        if (FormatSensitiveNodaTypes.Contains(typeName) && target.Name == "ToString" && target.GetParameters().Length == 0)
        {
            return $"format: {typeName}::ToString() ({FormatAdvice})";
        }

        // Interpolation: the compiler lowers $"{value}" to handler.AppendFormatted<T>(value) on the handler type the callee names:
        // DefaultInterpolatedStringHandler for a plain string, StringBuilder.AppendInterpolatedStringHandler for sb.Append($"..."),
        // MemoryExtensions.TryWriteInterpolatedStringHandler, the Debug handlers. Every one is marked [InterpolatedStringHandler].
        if (target.Name == "AppendFormatted"
            && target.IsGenericMethod
            && IsInterpolatedStringHandler(declaring)
            && target.GetGenericArguments() is [var argument]
            && IsFormatSensitive(argument))
        {
            return $"format: interpolation of {Unwrap(argument).FullName} ({FormatAdvice})";
        }

        // string.Join<T>/string.Concat<T>/StringBuilder.AppendJoin<T> over a NodaTime value type call T.ToString() inside the framework.
        if (target.IsGenericMethod
            && ((typeName == "System.String" && target.Name is "Join" or "Concat")
                || (typeName == "System.Text.StringBuilder" && target.Name == "AppendJoin"))
            && target.GetGenericArguments().FirstOrDefault(IsFormatSensitive) is { } element)
        {
            return $"format: {typeName}::{target.Name}<{Unwrap(element).FullName}> ({FormatAdvice})";
        }

        return null;
    }

    private static bool IsInterpolatedStringHandler(Type type) =>
        type.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.CompilerServices.InterpolatedStringHandlerAttribute");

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

/// <summary>MUST-FIRE control: the other routes to a thread-culture default (one per method; no lambdas, which would be nested types).</summary>
internal static class RulesPurityControlFormatMore
{
    internal static void AppendInterpolated(StringBuilder sb, LocalDate date) => sb.Append($"due {date}");

    internal static bool TryWriteInterpolated(Span<char> buffer, LocalDate date) => buffer.TryWrite($"due {date}", out _);

    internal static string JoinArray(LocalDate[] dates) => string.Join(", ", dates);

    internal static string JoinEnumerable(IEnumerable<LocalDate> dates) => string.Join(", ", dates);

    internal static string ConcatEnumerable(IEnumerable<LocalDate> dates) => string.Concat(dates);

    internal static StringBuilder AppendJoin(StringBuilder sb, IEnumerable<LocalDate> dates) => sb.AppendJoin(", ", dates);

    internal static LocalDatePattern CurrentCulturePattern() => LocalDatePattern.CreateWithCurrentCulture("d");

    internal static YearMonthPattern YearMonthCurrentCulturePattern() => YearMonthPattern.CreateWithCurrentCulture("g");

    internal static CultureInfo CurrentCulture() => CultureInfo.CurrentCulture;

    internal static CultureInfo CurrentUiCulture() => CultureInfo.CurrentUICulture;

    internal static CultureInfo ThreadCulture() => Thread.CurrentThread.CurrentCulture;

    internal static string YearMonthToString(LocalDate date) => date.ToYearMonth().ToString();

    internal static string YearMonthInterpolated(YearMonth month) => $"{month}";
}

/// <summary>MUST-FIRE control: path-based file I/O, host time-zone conversion, randomness and timers (one per method).</summary>
internal static class RulesPurityControlHostMore
{
    internal static object ReaderByPath() => new StreamReader("x");

    internal static object WriterByPath() => new StreamWriter("x");

    internal static object FileStreamByPath() => new FileStream("x", FileMode.Open);

    internal static object FileInfoByPath() => new FileInfo("x");

    internal static object DirectoryInfoByPath() => new DirectoryInfo("x");

    internal static object Drive() => new DriveInfo("C");

    internal static DateTime DateTimeToLocal(DateTime value) => value.ToLocalTime();

    internal static DateTime DateTimeToUniversal(DateTime value) => value.ToUniversalTime();

    internal static DateTimeOffset OffsetToLocal(DateTimeOffset value) => value.ToLocalTime();

    internal static DateTime OffsetLocalDateTime(DateTimeOffset value) => value.LocalDateTime;

    internal static Guid NewGuid() => Guid.NewGuid();

    internal static Guid Version7() => Guid.CreateVersion7();

    internal static object RandomCtor() => new Random();

    internal static object SeededRandom() => new Random(42);

    internal static object RandomShared() => Random.Shared;

    internal static byte[] CryptoRandom() => RandomNumberGenerator.GetBytes(4);

    internal static object StopwatchStart() => Stopwatch.StartNew();

    internal static object StopwatchCtor() => new Stopwatch();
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

    // The sanctioned look-alikes of the banned routes above: a caller-supplied Stream, an explicit culture, a non-NodaTime element.

    internal static string ReadAll(Stream stream)
    {
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static void WriteAll(Stream stream)
    {
        using var writer = new StreamWriter(stream);
        writer.Write("x");
    }

    internal static StringBuilder AppendCount(StringBuilder sb, int count) => sb.Append($"n={count}");

    internal static StringBuilder AppendIso(StringBuilder sb, LocalDate date) => sb.Append(LocalDatePattern.Iso.Format(date));

    internal static string JoinStrings(string[] parts) => string.Join(", ", parts);

    internal static string JoinInts(IEnumerable<int> numbers) => string.Join(", ", numbers);

    internal static LocalDatePattern InvariantPattern() => LocalDatePattern.CreateWithInvariantCulture("uuuu-MM-dd");

    internal static LocalDatePattern NamedCulturePattern() => LocalDatePattern.Create("d", CultureInfo.GetCultureInfo("de-DE"));

    internal static string MonthIso(LocalDate date) => YearMonthPattern.Iso.Format(date.ToYearMonth());

    internal static CultureInfo Invariant() => CultureInfo.InvariantCulture;

    internal static DateTimeOffset UtcOffset(DateTimeOffset value) => value.ToUniversalTime();

    internal static Guid FixedGuid() => Guid.Parse("00000000-0000-0000-0000-000000000001");

    internal static Guid EmptyGuid() => Guid.Empty;
}
