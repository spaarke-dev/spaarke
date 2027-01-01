using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mono.Cecil;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using static Spaarke.ArchTests.IpCloseWriterCallSiteGuardTests;
using static Spaarke.ArchTests.IpStageChangeAppWriteGuardTests;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 "last changed by" (uac-r2's rulings, 2026-12-23): an application write that changes a watched column of an IP right
/// (<see cref="IpKeyChangePerson.WatchedColumns"/>) also sets or clears <c>sprk_keychangebyid</c> in the same request. The audit history is read by that
/// rule (ruling 2), so one application write without it would show an earlier person for a change they did not make.
/// <list type="number">
/// <item><b>Every application writer.</b> A type that writes as the application, names the right and names a watched column must have the name in every
/// one of its writes (<see cref="Problems"/>), or be in <see cref="Reviewed"/> with the reason its writes change no watched column.</item>
/// <item><b>The create and Repair</b> write through one shared service whose writes serve every table, so their calls are pinned by method
/// (<see cref="SharedServiceCalls"/>); the behaviour tests prove the writes.</item>
/// <item><b>Writers of a later slice</b> (<see cref="LaterSlices"/>) are named with the reason, and an entry whose method no longer writes, or now names
/// the person, fails as stale.</item>
/// <item><b>The generic paths</b> pass columns through from data, which no scan sees: the registry refuses them every watched column except
/// <see cref="OpenToGenericWrites"/>, which is pinned.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls for a write that sets, one that clears and one with neither.
/// </summary>
/// <remarks>
/// <para><b>Limits.</b> Those of <see cref="IpStageChangeAppWriteGuardTests"/>' column scan: it does not see columns built in another type, raw Web API
/// JSON, a table name passed as a parameter, or a new write inside a reviewed type that uses only its listed columns. A call of the helper counts wherever it stands in the
/// method before the write, inside an <c>if</c> too: the condition (does the write change anything) is the behaviour tests' to prove. A write as the user
/// is not asked for the name: its audit row names them.</para>
/// <para><b>Maintenance.</b> A new writer that fires: call <see cref="IpKeyChangePerson.Set"/> or <see cref="IpKeyChangePerson.Clear"/> on the update's
/// columns before the write. Add to <see cref="Reviewed"/> only a type that reads the column and writes something else.</para>
/// </remarks>
public class IpKeyChangePersonGuardTests
{
    private const string Helper = "Sprk.Bff.Api.Services.Ip.IpKeyChangePerson";
    private const string CreationService = "Sprk.Bff.Api.Services.RecordCreation.RecordCreationService";
    private const string FixtureNamespace = "Spaarke.ArchTests.";

    private static readonly HashSet<string> Naming = new(StringComparer.Ordinal) { "Set", "Clear", "CreateBind" };

    /// <summary>The watched columns, from the one list, and the shared lists that hold them.</summary>
    private static readonly ColumnScan Watched = new(
        WholeName(IpKeyChangePerson.WatchedColumns),
        new HashSet<string>(StringComparer.Ordinal)
        {
            "WatchedColumns", "StageChangeColumns", "NonRoutineCloseColumns", "DerivedColumns", "KeyColumns", "BaseDateColumns", "FactColumns",
        },
        new HashSet<string>(StringComparer.Ordinal)
        {
            "IpKeyChangePerson", "IpStageChange", "IpStatusRules", "IpStatus", "IpKeyFieldChange", "IpBaseDateRule", "IpClassificationRules", "IpClassification",
        });

    /// <summary>The types the scan must find and prove: the writers that name the person themselves.</summary>
    private static readonly string[] Writers =
        [StageChange, "Sprk.Bff.Api.Services.Ip.IpBaseDateChange", "Sprk.Bff.Api.Services.Ip.IpKeyFieldChange", "Sprk.Bff.Api.Services.Ip.IpPctFilingDateCorrection"];

    /// <summary>Application writers that name the right and a watched column and change none on a stored right: exactly the columns each may name, and the
    /// reviewed reason. Another column in the same type fires.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Columns, string Reason)> Reviewed = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.Signals.DecisionRecordWriter"] = ("NonRoutineCloseColumns, sprk_familyid",
            "Sends the right's update that IpStageChange.BuildCloseUpdate made from the checked write (the person included; that request is proved there), and creates the record. "
            + "It reads whether a right names its family, for a Don't Monitor decision, and never writes it."),
        ["Sprk.Bff.Api.Services.Ip.IpWizardMemberWriter"] = ("FactColumns, sprk_ApprovedByUserId@odata.bind, sprk_FamilyId@odata.bind, sprk_FilingTypeId@odata.bind, "
            + "sprk_OfficeId@odata.bind, sprk_ParentRightId@odata.bind, sprk_StageId@odata.bind, sprk_approvedtofileon, sprk_iptype",
            "Creates a member through RecordCreationService, which names the requester; it writes no stored right."),
        ["Sprk.Bff.Api.Services.Ip.IpWizardLinkWriter"] = ("sprk_familyid", "Reads the family's rights; writes link rows only."),
        ["Sprk.Bff.Api.Services.Ip.IpWizardRunWriter"] = ("sprk_familyid", "Reads the family's rights; writes the wizard's run row only."),
        ["Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionWriter"] = ("sprk_closedreasonid, sprk_familyid, sprk_lifecycle, sprk_parentrightid",
            "Reads the right's status and the levels above it; writes the renewal row and the standing instruction. Its stage move joins with task 064f: naming the stage fires here."),
        ["Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalPeriodWriter"] = ("sprk_familyid, sprk_lifecycle",
            "Reads the right's family and lifecycle; writes the renewal row and the right's next renewal date, which is not watched."),
        ["Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver"] = ("sprk_parentrightid",
            "A list of lookups that do not decide a row's owner; it writes the owner. Its one write of a watched column is in LaterSlices."),
    };

    /// <summary>The shared service's two calls: the method, the helper it calls, once, and what that write is.</summary>
    internal static readonly IReadOnlyList<(string Method, string Call, string Reason)> SharedServiceCalls =
    [
        ("RecordCreationService::DecideAsync", "CreateBind", "The create names the checked requester."),
        ("RecordCreationService::RepairAsync", "Clear", "Repair fills empty columns for no person, so it clears the name when it fills a watched one."),
    ];

    /// <summary>Application writes that can change a watched column and join in the slice that owns them.</summary>
    internal static readonly IReadOnlyList<(string Type, string Method, string Reason)> LaterSlices =
    [
        ("Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver", "PutBackFilingAsync",
            "Puts back the family, or the parent and what was written with it, when the owner assignment after the change fails. Only IpKeyFieldChange reaches it for a right; "
            + "the person's name stays, as the one who made the change."),
        ("Sprk.Bff.Api.Services.Dataverse.DataverseUpdateHandler", "PatchAsync",
            "A generic update: of the watched columns the registry leaves it the filing approval only (OpenToGenericWrites). It joins with the DEF-44 decision."),
        ("Sprk.Bff.Api.Services.Ai.Nodes.UpdateRecordActionCore", "UpdateAsync",
            "The Update Record node: as the generic update above."),
    ];

    /// <summary>The watched columns the generic update paths still accept (DEF-44: whether the filing approval becomes fixed after create).</summary>
    internal static readonly string[] OpenToGenericWrites = ["sprk_approvedbycontactid", "sprk_approvedbyuserid", "sprk_approvedtofileon"];

    private static ModuleDefinition Bff() => ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

    private static ModuleDefinition Controls() => ModuleDefinition.ReadModule(typeof(IpKeyChangeSetsFixture).Assembly.Location);

    [Fact(DisplayName = "IP key change person: every application write of a watched column of a right sets or clears the person in the same request")]
    public void EveryApplicationWriteOfAWatchedColumnNamesOrClearsThePerson()
    {
        using var bff = Bff();
        using var shared = ModuleDefinition.ReadModule(typeof(DataverseServiceClientImpl).Assembly.Location);
        var found = RightWriters(bff, Watched, applicationOnly: true).Concat(RightWriters(shared, Watched, applicationOnly: true))
            .ToDictionary(f => f.Type, f => f.Columns, StringComparer.Ordinal);
        var references = References(bff).Concat(References(shared)).ToList();

        Assert.All(Writers, w => Assert.True(found.ContainsKey(w), $"The scan does not see {w}: it is looking at the wrong assembly or shape."));
        var problems = found.Keys.Where(t => t != CreationService && (!Reviewed.TryGetValue(t, out var reviewed) || reviewed.Columns != found[t]))
            .SelectMany(t => Problems(references, t).Select(p => $"{p} (names {found[t]})")).ToList();
        Assert.True(problems.Count == 0,
            "An application write of a right's watched column must set or clear sprk_keychangebyid in the same request (IpKeyChangePerson.Set or Clear):\n  "
            + string.Join("\n  ", problems));

        var stale = Reviewed.Keys.Where(k => !found.ContainsKey(k) || Problems(references, k).Count == 0).ToList();
        Assert.True(stale.Count == 0, "Stale Reviewed entries (no longer found, or now naming the person): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "IP key change person: the create and Repair name or clear the person, and nothing else calls the helper")]
    public void TheHelperIsCalledWhereExpected()
    {
        using var bff = Bff();
        var calls = References(bff).Where(r => r.TargetType == Helper && Naming.Contains(r.TargetName))
            .Select(r => $"{MethodName(r.Source)} -> {r.TargetName}").Order(StringComparer.Ordinal).ToList();

        Assert.Equal(
            SharedServiceCalls.Select(c => $"{c.Method} -> {c.Call}")
                .Concat(["CheckedWrite::CheckLookupsAsync -> Set", "IpBaseDateChange::ApplyAsync -> Set", "IpKeyFieldChange::ApplyAsync -> Set",
                    "IpPctFilingDateCorrection::CopyAsync -> Set"]).Order(StringComparer.Ordinal),
            calls);
    }

    [Fact(DisplayName = "IP key change person: each writer left to a later slice still writes and still needs it")]
    public void TheLaterSlicesAreCurrent()
    {
        using var bff = Bff();
        var references = References(bff);
        var stale = LaterSlices.Where(l => !references.Any(r => r.Outer == l.Type && MethodName(r.Source).EndsWith($"::{l.Method}", StringComparison.Ordinal)
                                                               && r.TargetType != UserClient && IsDataClient(r.TargetType) && IsWriteName(r.TargetName))
                                           || references.Any(r => r.Outer == l.Type && r.TargetType == Helper && Naming.Contains(r.TargetName)))
            .Select(l => $"{l.Type}::{l.Method}").ToList();
        Assert.True(stale.Count == 0, "Stale LaterSlices entries (the method is gone, or the type now names the person): " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "IP key change person: the generic paths refuse the person and every watched column but the three approval columns")]
    public void TheRegistryKeepsTheWatchedColumnsFromGenericWrites()
    {
        var rule = RecordTableRules.Get(IpFamilyInvariant.RightTable);
        Assert.Contains(IpKeyChangePerson.Column, rule.WriterOnlyColumns);
        Assert.Contains(IpKeyChangePerson.Column, rule.MappingProtectedColumns);

        var open = IpKeyChangePerson.WatchedColumns.Where(c => !rule.WriterOnlyColumns.Contains(c) && !rule.FixedAfterCreateColumns.Contains(c));
        Assert.Equal(OpenToGenericWrites, open.Order(StringComparer.Ordinal));
    }

    /// <summary>The compared columns that may be field-secured: the change compares the status with the application's own read first, and takes the two base dates
    /// from that read.</summary>
    private static readonly string[] ComparedWithTheApplicationsRead =
        ["sprk_closedreasonid", "sprk_filingdate", "sprk_lifecycle", "sprk_nationalphaseentrydate", "sprk_stageid"];

    /// <summary>The columns that <see cref="IpKeyChangePerson.Changes"/> judges on the caller's own read. The field-security script names a secured one
    /// (<see cref="IpFieldSecurityTargetsGuardTests"/> keeps its list equal).</summary>
    internal static IReadOnlyList<string> ComparedOnTheCallersRead { get; } = IpStageChange.StageChangeColumns.Concat(IpBaseDateRule.BaseDateColumns)
        .Except([IpKeyChangePerson.Column, .. ComparedWithTheApplicationsRead], StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// The columns that <see cref="IpKeyChangePerson.Changes"/> judges on the caller's read and that <paramref name="entityXml"/> marks as secured. A
    /// secured column comes back empty to a caller without its profile, so clearing it would look like no change.
    /// </summary>
    internal static List<string> SecuredAndComparedOnTheCallersRead(string entityXml) =>
        IpStageChangeFieldSecurityGuardTests.SecuredColumns(entityXml, ComparedOnTheCallersRead);

    /// <summary>The watched columns that <paramref name="entityXml"/> does not mark as audited.</summary>
    internal static List<string> NotAudited(string entityXml)
    {
        var audited = XDocument.Parse(entityXml).Descendants("attribute").Where(a => (string?)a.Element("IsAuditEnabled") == "1")
            .Select(a => (string?)a.Element("LogicalName") ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return IpKeyChangePerson.WatchedColumns.Append(IpKeyChangePerson.Column).Where(c => !audited.Contains(c)).Order(StringComparer.Ordinal).ToList();
    }

    private static string RightXml() => File.ReadAllText(
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipright", "Entity.xml"));

    /// <summary>The real source with one element of one column changed.</summary>
    private static string With(string column, string element, string value)
    {
        var document = XDocument.Parse(RightXml());
        document.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == column).Element(element)!.Value = value;
        return document.ToString();
    }

    // Limit: it reads the solution source, so it does not see a column secured by hand in an environment. The field-security script's -Verify reports that.
    [Fact(DisplayName = "IP key change person: a column compared on the caller's read is not field-secured in the solution source; only stage, lifecycle, closed reason and the two base dates may be")]
    public void NoColumnComparedOnTheCallersReadIsSecured()
    {
        var secured = SecuredAndComparedOnTheCallersRead(RightXml());
        Assert.True(secured.Count == 0,
            "Field-secured, but IpKeyChangePerson.Changes judges it on the caller's own read. Compare it with the application's read first, as the stage change does "
            + "for stage, lifecycle and closed reason, or take it from that read, as the changes do for the base dates, then add it to ComparedWithTheApplicationsRead:\n  "
            + string.Join("\n  ", secured));

        Assert.Equal(["sprk_approvedbyuserid"], SecuredAndComparedOnTheCallersRead(With("sprk_approvedbyuserid", "IsSecured", "1")));
        Assert.Equal(["sprk_st27state"], SecuredAndComparedOnTheCallersRead(With("sprk_st27state", "IsSecured", "1")));
        Assert.Equal(["sprk_approvedtofileon"], SecuredAndComparedOnTheCallersRead(With("sprk_approvedtofileon", "IsSecured", "1")));
        Assert.All((string[])[.. ComparedWithTheApplicationsRead, "sprk_applicationnumber"],
            c => Assert.Empty(SecuredAndComparedOnTheCallersRead(With(c, "IsSecured", "1"))));
    }

    [Fact(DisplayName = "IP key change person: every watched column, and the name, is audited in the solution source")]
    public void EveryWatchedColumnIsAudited()
    {
        var missing = NotAudited(RightXml());
        Assert.True(missing.Count == 0, "The audit history says who changed these columns, so each needs IsAuditEnabled 1 (a lookup also joins $AuditedRightColumns in "
                                        + "scripts/Set-IpRecordSchema.ps1):\n  " + string.Join("\n  ", missing));
        Assert.Equal(["sprk_officeid"], NotAudited(With("sprk_officeid", "IsAuditEnabled", "0")));
    }

    [Fact(DisplayName = "IP key change person controls: a write that sets, one that clears and one behind a checked result pass; one with neither, one before the name and a second write in another method fire")]
    public void AWriteWithoutThePersonFires()
    {
        using var module = Controls();
        var found = RightWriters(module, Watched, applicationOnly: true).Select(f => f.Type).ToHashSet(StringComparer.Ordinal);
        var references = References(module);
        List<string> Of(string fixture)
        {
            Assert.Contains(FixtureNamespace + fixture, found);
            return Problems(references, FixtureNamespace + fixture);
        }

        Assert.Empty(Of(nameof(IpKeyChangeSetsFixture)));
        Assert.Empty(Of(nameof(IpKeyChangeClearsFixture)));
        Assert.Empty(Of(nameof(IpKeyChangeCheckedResultFixture)));
        Assert.Single(Of(nameof(IpKeyChangeNeitherFixture)));
        Assert.Single(Of(nameof(IpKeyChangeAfterTheWriteFixture)));
        Assert.Single(Of(nameof(IpKeyChangeSecondWriteFixture)));
        Assert.Single(Of(nameof(IpKeyChangeUnnamedRequestFixture)));
        Assert.DoesNotContain(FixtureNamespace + nameof(IpKeyChangeAsTheUserFixture), found);
        Assert.DoesNotContain(FixtureNamespace + nameof(IpKeyChangeUnwatchedFixture), found);
    }

    /// <summary>
    /// The application writes of <paramref name="type"/> (a data client's write, or an SDK update, create or upsert request) that go out without the
    /// person. A write has it when, before it, its own method calls the helper; or its method takes a result that only a method calling the helper makes
    /// (the stage change's checked write); or every caller of its method, all in this type, has it before the call.
    /// </summary>
    internal static List<string> Problems(IReadOnlyList<Reference> references, string type)
    {
        var own = references.Where(r => r.Outer == type).ToList();
        bool IsWrite(Reference r) => r.TargetType != UserClient && IsDataClient(r.TargetType) && IsWriteName(r.TargetName)
                                     || r.TargetName == ".ctor" && WriteRequests.Contains(r.TargetType[(r.TargetType.LastIndexOf('.') + 1)..]);
        bool Names(Reference r) => r.TargetType == Helper && Naming.Contains(r.TargetName);

        bool Has(Reference at, HashSet<string> seen)
        {
            if (own.TakeWhile(r => !ReferenceEquals(r, at)).Any(r => r.Source == at.Source && Names(r)))
                return true;
            if (!seen.Add(at.Source))
                return false;

            // A nested type in the signature, made (and so only obtainable) where the helper is called.
            var made = Regex.Matches(at.Source, Regex.Escape(type) + @"/[A-Za-z0-9_]+(?=[,)])").Select(m => m.Value)
                .Select(t => own.Where(r => r.TargetType == t && r.TargetName == ".ctor").ToList());
            if (made.Any(m => m.Count > 0 && m.All(c => Has(c, seen))))
                return true;

            var calls = references.Where(r => r.Target == at.Source).ToList();
            return calls.Count > 0 && calls.All(c => c.Outer == type && Has(c, [.. seen]));
        }

        return own.Where(w => IsWrite(w) && !Has(w, [])).Select(w => $"{w.Source} -> {w.TargetType}::{w.TargetName}").Distinct(StringComparer.Ordinal).ToList();
    }
}

// CONTROL FIXTURES for IpKeyChangePersonGuardTests: never called. The guard scans the BFF, so they are not themselves violations.

/// <summary>MUST NOT FIRE: a watched column with the person set in the same update.</summary>
internal static class IpKeyChangeSetsFixture
{
    internal static async Task Move(IGenericEntityService entities, Guid id, Guid person, CancellationToken ct)
    {
        var fields = new Dictionary<string, object> { ["sprk_stageid"] = id };
        if (id != person)
            IpKeyChangePerson.Set(fields, person);
        await entities.UpdateIfRowVersionMatchesAsync("sprk_ipright", id, "1", fields, ct);
    }
}

/// <summary>MUST NOT FIRE: a watched column with the person cleared in the same update.</summary>
internal static class IpKeyChangeClearsFixture
{
    internal static async Task Sweep(IGenericEntityService entities, Guid id, CancellationToken ct)
    {
        var fields = new Dictionary<string, object> { ["sprk_filingdate"] = DBNull.Value };
        IpKeyChangePerson.Clear(fields);
        await entities.UpdateIfRowVersionMatchesAsync("sprk_ipright", id, "1", fields, ct);
    }
}

/// <summary>MUST NOT FIRE: the write takes a result that only the method naming the person makes.</summary>
internal static class IpKeyChangeCheckedResultFixture
{
    internal sealed class Write
    {
        private Write(Dictionary<string, object> fields) => Fields = fields;

        internal Dictionary<string, object> Fields { get; }

        internal static Write Check(Guid person)
        {
            var fields = new Dictionary<string, object> { ["sprk_stageid"] = person };
            IpKeyChangePerson.Set(fields, person);
            return new Write(fields);
        }
    }

    internal static Task Apply(IGenericEntityService entities, Guid person, CancellationToken ct) => Send(Write.Check(person), entities, ct);

    private static Task Send(Write write, IGenericEntityService entities, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_ipright", Guid.Empty, "1", write.Fields, ct);
}

/// <summary>MUST FIRE: a watched column and nothing about the person.</summary>
internal static class IpKeyChangeNeitherFixture
{
    internal static Task Move(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateIfRowVersionMatchesAsync("sprk_ipright", id, "1", new Dictionary<string, object> { ["sprk_stageid"] = id }, ct);
}

/// <summary>MUST FIRE: the person is named after the write, so not in its request.</summary>
internal static class IpKeyChangeAfterTheWriteFixture
{
    internal static async Task Move(IGenericEntityService entities, Guid id, CancellationToken ct)
    {
        var fields = new Dictionary<string, object> { ["sprk_stageid"] = id };
        await entities.UpdateIfRowVersionMatchesAsync("sprk_ipright", id, "1", fields, ct);
        IpKeyChangePerson.Set(fields, id);
    }
}

/// <summary>MUST FIRE: one write names the person and a second one, in another method, does not.</summary>
internal static class IpKeyChangeSecondWriteFixture
{
    internal static async Task Move(IGenericEntityService entities, Guid id, CancellationToken ct)
    {
        var fields = new Dictionary<string, object> { ["sprk_stageid"] = id };
        IpKeyChangePerson.Set(fields, id);
        await entities.UpdateIfRowVersionMatchesAsync("sprk_ipright", id, "1", fields, ct);
    }

    internal static Task Correct(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipright", id, new Dictionary<string, object> { ["sprk_parentrightid"] = id }, ct);
}

/// <summary>MUST FIRE: an SDK update request of a watched column for a transaction, with nothing about the person.</summary>
internal static class IpKeyChangeUnnamedRequestFixture
{
    internal static Microsoft.Xrm.Sdk.Messages.UpdateRequest Close(Guid id) =>
        new() { Target = new Microsoft.Xrm.Sdk.Entity("sprk_ipright", id) { ["sprk_approvedtofileon"] = null } };
}

/// <summary>MUST NOT FIRE: written as the user, whose audit row names them.</summary>
internal static class IpKeyChangeAsTheUserFixture
{
    internal static Task Move(IDataverseUserClient user, Guid id, CancellationToken ct) =>
        user.PatchAsync($"/sprk_iprights({id})", "{\"sprk_stageid\":null}", 1, ct);
}

/// <summary>MUST NOT FIRE: no watched column.</summary>
internal static class IpKeyChangeUnwatchedFixture
{
    internal static Task Note(IGenericEntityService entities, Guid id, CancellationToken ct) =>
        entities.UpdateAsync("sprk_ipright", id, new Dictionary<string, object> { ["sprk_nextrenewaldate"] = DBNull.Value }, ct);
}
