using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3 S2b (uac-r2 ruling 2026-12-15): <c>sprk_event.sprk_eventtype_ref</c> is bound once, at create, by
/// <c>EngineEventCreator</c>, from the row's type code; no engine update path writes it (the lookup is locked after create by
/// <c>EngineEventRegardingLock</c>, and the confirm path writes the code as text only). Two pins, each with must-fire and must-not-fire controls:
/// <list type="number">
/// <item><b>Where the bind is named (source).</b> Within <c>Services/Rules</c>, the bind (<c>EventTypeBind</c>, the navigation property
/// <c>sprk_EventType_Ref@odata.bind</c>) and the lock's lookup constant (<c>TypeLookupColumn</c>) are named only by
/// <c>EngineEventCreator.cs</c> and <c>EngineEventRegardingLock.cs</c>; never by <c>EngineEventWriter.cs</c> or any other Rules file. The
/// reads (<c>$expand=sprk_EventType_Ref</c> of the by-version report and the timeline) are not binds and are not matched.</item>
/// <item><b>What it files (runtime).</b> The creator's bind is no filing lookup, family edge, lineage or core-ancestor lookup, and
/// <c>sprk_eventtype_ref</c> is no ownership parent.</item>
/// </list>
/// Enforced by: this source scan and runtime check (CI and the Stop hook).
/// </summary>
public sealed class EngineEventTypeBindGuardTests
{
    private const string Column = "sprk_eventtype_ref";

    private static readonly string[] BindingFiles =
    [
        "Services/Rules/Execution/EngineEventCreator.cs",
        "Services/Rules/Execution/EngineEventRegardingLock.cs",
        "Services/Rules/Execution/Intake/CandidateActionRecorder.cs", // task 500b: the one Action of a confirmed docket candidate, by the creator's own type look-up
        "Services/Rules/Execution/Intake/CandidateEventCreator.cs", // task 500b: a docket candidate's one create, by the creator's own type look-up
        "Services/Rules/Sweeps/RenewalCheck/Findings/RenewalFindingTasks.cs", // task 405m: in the one create of the renewal check's own Task, the fixed type Task; no update names it
    ];

    /// <summary>
    /// The forms that name the lookup to write it: the creator's constant, the lock's constant, the Web API bind, the SDK attribute as a quoted
    /// literal (<c>fields["sprk_eventtype_ref"] = new EntityReference(...)</c>; case-sensitive, so the PascalCase navigation of a read does not match),
    /// and the formatted-value read column <c>_sprk_eventtype_ref_value</c> (uac-r2 pass 2 F3).
    /// </summary>
    private static readonly Regex Binds = new(
        "(?i:EventTypeBind\\b|TypeLookupColumn\\b|eventtype_ref@odata\\.bind|_sprk_eventtype_ref_value)|(?-i:\"sprk_eventtype_ref\")",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Caller-scoped READERS that name the lookup only to read it (a FetchXML link and attribute), never to write it: the #4333 timeline reader
    /// (<c>Timeline/ActualEventReader.cs</c>, read as the caller through IDataverseUserClient, labels a row by its type). Reviewed by uac-r2 in #4345.
    /// A new reader joins this list only with a review.
    /// </summary>
    private static readonly string[] ReaderFiles =
    [
        "Services/Rules/Timeline/ActualEventReader.cs",
    ];

    /// <summary>The catalog files use the name as a TABLE (the type rows themselves), never as a lookup on <c>sprk_event</c>.</summary>
    private const string CatalogFolder = "/Sprk.Bff.Api/Services/Rules/Catalog/";

    private static string[] BoundOutside(IEnumerable<(string Path, string Text)> files) =>
        files.Select(f => (Path: f.Path.Replace('\\', '/'), f.Text))
            .Where(f => f.Path.Contains("/Sprk.Bff.Api/Services/Rules/", StringComparison.Ordinal) && !f.Path.Contains(CatalogFolder, StringComparison.Ordinal)
                        && Binds.IsMatch(f.Text))
            .Where(f => !BindingFiles.Concat(ReaderFiles).Any(allowed => f.Path.EndsWith("/Sprk.Bff.Api/" + allowed, StringComparison.Ordinal)))
            .Select(f => f.Path)
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "411c S2b: within Services/Rules only EngineEventCreator.cs binds sprk_eventtype_ref (and the lock names it); the engine writer and every other Rules file never do")]
    public void TheTypeLookup_IsBoundOnlyByTheCreator()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f), SourceScan.ReadText(f))).ToArray();

        var outside = BoundOutside(files);
        Assert.True(outside.Length == 0,
            "sprk_eventtype_ref is set once at create by EngineEventCreator (uac-r2 ruling 2026-12-15); an update path writing it would be refused by " +
            "EngineEventRegardingLock at run time and is a defect here. Named by:\n" + string.Join("\n", outside));

        // Armed, and not stale: both reviewed files are found naming it.
        foreach (var allowed in BindingFiles)
            Assert.Contains(files, f => f.Item1.Replace('\\', '/').EndsWith("/Sprk.Bff.Api/" + allowed, StringComparison.Ordinal) && Binds.IsMatch(f.Item2));
    }

    [Fact(DisplayName = "411c S2b controls: a Rules file other than the creator naming the bind fires (the writer, the closure service, in any casing); the creator, the lock and a $expand read do not")]
    public void WhereTheBindIsNamed_MustFireAndMustNotFire()
    {
        (string, string)[] fire =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs", "fields[EngineEventCreator.EventTypeBind] = id;"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs", "fields[\"sprk_EventType_Ref@odata.bind\"] = id;"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.cs", "fields[\"SPRK_EVENTTYPE_REF@ODATA.BIND\"] = id;"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/CreateTaskHandler.cs", "var c = EngineEventRegardingLock.TypeLookupColumn;"),
            // The SDK form and the formatted-value form (uac-r2 pass 2 F3).
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs", "fields[\"sprk_eventtype_ref\"] = new EntityReference(\"sprk_eventtype_ref\", id);"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.cs", "query.ColumnSet.AddColumn(\"_sprk_eventtype_ref_value\");"),
        ];
        foreach (var file in fire)
            Assert.True(BoundOutside([file]).Length == 1, file.Item1 + " must fire");

        (string, string)[] quiet =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventCreator.cs", "body[EventTypeBind] = x;"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventRegardingLock.cs", "internal const string TypeLookupColumn = \"sprk_eventtype_ref\";"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Provenance/ReportByVersionService.cs", "private const string EventTypeNavigation = \"sprk_EventType_Ref\";"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Catalog/EventTypeColumns.cs", "internal const string Table = \"sprk_eventtype_ref\";"),
            ("src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalDataService.cs", "internal const string EventTypeBindKey = \"sprk_EventType_Ref@odata.bind\";"),
        ];
        Assert.Empty(BoundOutside(quiet));
    }

    /// <summary>
    /// Write forms that must never appear in a <see cref="ReaderFiles"/> entry, so its file-level exemption cannot hide a write (uac-r2 condition on #4358):
    /// the Web API bind, the creator's and the lock's constants, an SDK EntityReference to the type table, and any Create/Update/Upsert call.
    /// </summary>
    private static readonly Regex ReaderWriteForms = new(
        "(?i:eventtype_ref@odata\\.bind)|\\bEventTypeBind\\b|\\bTypeLookupColumn\\b|EntityReference\\(\\s*\"sprk_eventtype_ref\"|\\b(?:Create|Update|Upsert)[A-Za-z]*(?:Async)?\\s*\\(",
        RegexOptions.CultureInvariant);

    private static bool ReaderWrites(string text) => ReaderWriteForms.IsMatch(text);

    [Fact(DisplayName = "411c S2b: each exempt reader file holds no write form (no bind, no creator or lock constant, no EntityReference to the type, no Create/Update/Upsert)")]
    public void ExemptReaders_HoldNoWriteForm()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f))).ToArray();
        foreach (var reader in ReaderFiles)
        {
            var match = files.Where(f => f.Path.EndsWith("/Sprk.Bff.Api/" + reader, StringComparison.Ordinal)).ToArray();
            Assert.True(match.Length == 1, reader + " is listed as an exempt reader but was not found (stale list)");
            Assert.False(ReaderWrites(match[0].Text), reader + " is exempt only as a reader, and now holds a write form: " + ReaderWriteForms.Match(match[0].Text).Value);
        }

        // Must fire: reader text that gains a write.
        string[] fire =
        [
            "fields[\"sprk_EventType_Ref@odata.bind\"] = id;",
            "body[EngineEventCreator.EventTypeBind] = x;",
            "var c = EngineEventRegardingLock.TypeLookupColumn;",
            "e[\"sprk_eventtype_ref\"] = new EntityReference(\"sprk_eventtype_ref\", id);",
            "await client.UpdateAsync(\"sprk_events\", id, body, ct);",
            "await _store.CreateAsync(row, ct);",
            "service.Upsert(entity);",
        ];
        foreach (var text in fire)
            Assert.True(ReaderWrites(text), "must fire: " + text);

        // Must not fire: read forms the real reader uses.
        string[] quiet =
        [
            "private const string EventTypeLookup = \"sprk_eventtype_ref\";",
            "<link-entity name=\"sprk_eventtype_ref\" from=\"sprk_eventtype_refid\" to=\"sprk_eventtype_ref\" link-type=\"outer\" alias=\"et\">",
            "var hasLookup = row.TryGetProperty(\"_sprk_eventtype_ref_value\", out _);",
        ];
        foreach (var text in quiet)
            Assert.False(ReaderWrites(text), "must not fire: " + text);
    }

    [Fact(DisplayName = "411c S2b: the creator's type bind files nothing: no filing lookup, family edge, lineage or core-ancestor lookup; sprk_eventtype_ref is no ownership parent")]
    public void TheTypeLookup_FilesNothing()
    {
        var bind = new DataverseWriteItemMapper.MappedLookup(Column, "sprk_eventtype_ref", "sprk_eventtype_refs", Guid.NewGuid());

        Assert.False(RecordCreationService.IsFilingLookup(EngineEventColumns.Table, bind), "the creator's bind would file the engine row under its type");
        Assert.DoesNotContain(RecordFamilyEdges.All, e => string.Equals(e.LookupColumn, Column, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Column, SecureChildLineage.Children[EngineEventColumns.Table].Lookups.Keys);
        Assert.DoesNotContain(CoreAncestorResolver.CoreAncestorLookups, l => string.Equals(l.LookupAttribute, Column, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("sprk_eventtype_ref", RecordOwnershipResolver.OwnershipParentEntities);
    }
}
