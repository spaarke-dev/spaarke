using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// GitHub #3933 (ADR-002, "one server-side owner per invariant"; docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md): a
/// <c>sprk_event</c> column set that has ONE writer is named in a write only by that writer. The first row is the status triple
/// (<c>statuscode</c>, <c>statecode</c>, <c>sprk_completeddate</c>) and the due date (<c>sprk_duedate</c>), owned by
/// <see cref="EventStateColumns"/>: every update route (the complete core, the due-date/assignee write, the External SPA event PATCH,
/// the communication task apply and undo) builds those columns there, so a completion or due-date rule added to the owner runs on
/// every route.
/// </summary>
/// <remarks>
/// <para><b>What is a write site.</b> In a <c>.cs</c> file under <c>src/server</c> (test projects excluded) whose code names
/// <c>sprk_event</c> (<c>"sprk_event"</c>, <c>"sprk_events"</c>, <c>sprk_events(</c> or <c>EventStatusCode.</c>), or that lies in one of
/// <see cref="EventWriterFolders"/> (the rules engine's execution area, whose handlers build event columns without naming the table), a line (comments
/// removed) that puts one of the set's columns into a payload as a KEY: an indexer assignment (<c>body[K] = …</c>, <c>["K"] = …</c>), a
/// collection initializer pair (<c>{ K, … }</c>), <c>.Add(K, …)</c> / <c>.TryAdd</c> / <c>.SetAttributeValue</c>, a
/// <c>new ActionFieldMapping(K, …)</c> or a <c>new KeyValuePair&lt;…&gt;(K, …)</c>. A key K is the column's literal, a constant of the
/// set's holder type (<c>EventStateColumns.DueDate</c>, resolved by reflection), or a constant the same file declares with one of those
/// values (<c>const string F = "statuscode"</c>). Reads (<c>GetAttributeValue</c>, <c>$select</c>, <c>$filter</c>, JSON property names) are
/// not write sites. A call of the owner (<c>EventStateColumns.AddStatus(body, …)</c>) is not one either: it is the sanctioned shape.</para>
/// <para><b>Ratchet.</b> Every write site outside the set's owner files is counted per file. A file with a count not equal to its
/// <see cref="OwnedColumnSet.Baseline"/> entry fails: a new writer must go through the owner, and a baseline entry the code has worked
/// down (or removed) fails as stale, so the list only shrinks. The baseline holds the reviewed sites that remain, each with its reason:
/// the CREATE pipeline (a new row's initial status and due date have no transition and no reschedule; ADR-002 puts them in the create
/// pipeline, not the update owner), writes of OTHER tables in files that also name <c>sprk_event</c> (<c>sprk_todo</c>,
/// <c>sprk_document</c>, …; the column names are shared across tables), and one value never written.</para>
/// <para><b>Extending (the rules engine).</b> Another owned column set on <c>sprk_event</c> is one more row in <see cref="OwnedSets"/>: its
/// name, the holder type whose constants name the columns, the column list, the owner files, and its baseline. spaarke-rules-engine-r1
/// task 305's row is <c>new("sprk_event engine stamps …", typeof(EngineEventColumns), EngineEventColumns.WriterOnly,
/// ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs"], …)</c>: the writer is the one owner file
/// (<c>EngineEventColumns.cs</c> only names the columns), and the engine creator's create stamps are its baseline.</para>
/// <para><b>Not covered</b> (known limits): a column name built at run time; a generic pass-through writer whose table and columns are data
/// (the chat update tool, the Update Record node and action seam, Job B's proposal apply, the field-mapping push), which writes AS the person
/// or under a reviewed allow-list and is no more a typed owner than a model-driven form edit (#3933's PR names them as an owner decision);
/// and client writes through <c>Xrm.WebApi</c> (not server-side). Enforced by: this guard (CI and the Stop hook), with must-fire and
/// must-not-fire controls below.</para>
/// <para><b>Maintenance.</b> When this fails with a NEW site: build the columns with the owner (<see cref="EventStateColumns"/>) instead.
/// When the site is a create, or another table's column in a file that also names <c>sprk_event</c>, raise its baseline count with the
/// reason. When it fails as STALE: lower or remove the entry.</para>
/// </remarks>
public sealed class EventStateWriteOwnerGuardTests
{
    /// <summary>One <c>sprk_event</c> column set with one writer.</summary>
    /// <param name="Name">What the set is, for the failure message.</param>
    /// <param name="Holder">The type whose string constants name the columns (so <c>Holder.Constant</c> keys are found).</param>
    /// <param name="Columns">The columns only the owner writes.</param>
    /// <param name="OwnerFiles">Repo-relative paths (forward slashes) of the owner's files.</param>
    /// <param name="Baseline">Repo-relative path → (sites, reason) of the reviewed writes that remain outside the owner.</param>
    public sealed record OwnedColumnSet(
        string Name,
        Type Holder,
        IReadOnlyList<string> Columns,
        IReadOnlyList<string> OwnerFiles,
        IReadOnlyDictionary<string, (int Sites, string Reason)> Baseline);

    private const string Create = "CREATE pipeline: a new row's initial values (no transition, no reschedule), not an update owner";

    /// <summary>The owned column sets. Add a row for another set (see the class remarks).</summary>
    public static readonly IReadOnlyList<OwnedColumnSet> OwnedSets =
    [
        new(
            "sprk_event status triple and due date (#3933)",
            typeof(EventStateColumns),
            EventStateColumns.Owned,
            ["src/server/shared/Spaarke.Dataverse/EventStateColumns.cs"],
            new Dictionary<string, (int, string)>(StringComparer.Ordinal)
            {
                // ── Creates of sprk_event ──
                ["src/server/api/Sprk.Bff.Api/Services/Events/EventsCapability.cs"] =
                    (3, Create + " (POST /api/v1/events: Open + its statecode, and the due date)."),
                ["src/server/api/Sprk.Bff.Api/Services/Ai/Nodes/ActionCore/TaskActionCore.cs"] =
                    (2, Create + " (the action seam's CreateTaskAsync: Open and the due date)."),
                ["src/server/api/Sprk.Bff.Api/Services/Signals/Actions/DecisionActionExecutors.cs"] =
                    (8, Create + " (create-event and assign-task: due date + Open); and sprk_todo writes (mark-complete's statecode/statuscode, reschedule's and add-todo's due date), not sprk_event."),
                ["src/server/api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalDataService.cs"] =
                    (7, Create + " (the external event create: due date, status, its statecode); and the sprk_todo create and update (due date, status, statecode), not sprk_event."),
                // ── Other tables, in files that also name sprk_event ──
                ["src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs"] =
                    (10, "sprk_communication's own status (send, delivery, delete), not sprk_event."),
                ["src/server/api/Sprk.Bff.Api/Services/Communication/EmailUploadCaptureService.cs"] =
                    (2, "sprk_communication's status at capture, not sprk_event."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Notify/EmailDraftHandler.cs"] =
                    (2, "sprk_communication's Draft status and statecode at create (the rules engine's email draft, spaarke-rules-engine-r1 task 407b; "
                        + "Draft only, pinned by EmailDraftOutcomeGuardTests), not sprk_event: the file names sprk_event only as a filing table."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/Reminder/ReminderStore.cs"] =
                    (5, "sprk_docketreminder's own due date (the date a reminder was for, a key column; task 412) and its own statecode and statuscode (a snooze that ends undelivered is made inactive; a row a person sets again is made active, #4473), not sprk_event: the file names sprk_event only as the row's Task."),
                ["src/server/api/Sprk.Bff.Api/Services/Signals/SignalWriter.cs"] =
                    (3, "sprk_signal's due date (the subject's date it last saw, or that it closed Baselined on), not sprk_event."),
                ["src/server/api/Sprk.Bff.Api/Services/Workspace/TodoGenerationService.cs"] =
                    (5, "sprk_todo's create and settle (status, statecode, due date), not sprk_event."),
                ["src/server/shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs"] =
                    (7, "sprk_document (create and UpdateDocumentAsync), sprk_analysis, sprk_processingjob, sprk_emailartifact and sprk_attachmentartifact writes, not sprk_event."),
                ["src/server/api/Sprk.Bff.Api/Services/Signals/RuleBodyDescriber.cs"] =
                    (3, "Not a write: a column → words label map for rule descriptions (the detector reads its initializer as one)."),
                // ── A value that is never written ──
                ["src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationCreateTaskApplyService.cs"] =
                    (1, "An out-of-set statuscode sent as a String mapping so the metadata-driven coercion refuses it (422): never written."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Evaluation/RunRecorder.cs"] =
                    (2, "sprk_processingjob's own sprk_completeddate, set on finish and cleared on resume (the rules run row; the file names sprk_event only as the run's source Action), not sprk_event."),
                // ── Creates of sprk_event in an event-writer folder (no marker needed: see EventWriterFolders) ──
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/CreateTaskHandler.cs"] =
                    (1, Create + " (the engine CreateTask claim columns: an engine Task's working due date, written once by the engine creator; spaarke-rules-engine-r1 task 404 part 1)."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/RightNotice.cs"] =
                    (1, Create + " (a notice on a right: its working due date as its caller gave it, written once by the engine creator; spaarke-rules-engine-r1 task 405d)."),
                // ── The engine route's update of an engine Task's working due date (an SDK conditional update, not a Web API PATCH) ──
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs"] =
                    (4, "Not hand-written columns: each payload is BUILT by the owner and only TRANSLATED from its Web API shapes into SDK values for the engine's conditional writes. "
                        + "1 site: the due date (EventStateColumns.AddDueDate, with its reschedule stamp; spaarke-rules-engine-r1 task 413a-1, design escalation D1(a) / point 7). "
                        + "3 sites: the status triple of a person's close (EventStateColumns.AddStatus: statuscode, statecode, sprk_completeddate; task 409a design D1, the 'SDK form of AddStatus' of Q-404-2; the status owner is unchanged). "
                        + "Task 411a (design decision 2) reuses the SAME 3 sites, adding none: the miss sweep's Miss route (MarkMissedAsync, the sweep its only caller) builds its close "
                        + "with EventStateColumns.AddStatus(Closed) through the same CloseFields translation, so a miss moves the status only as the owner builds it."),
            }),
        new(
            "sprk_event engine stamps (spaarke-rules-engine-r1 task 305)",
            typeof(Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns),
            Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.WriterOnly,
            ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs"],
            new Dictionary<string, (int, string)>(StringComparer.Ordinal)
            {
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventCreator.cs"] =
                    (10, Create + " (the engine's own create: a new engine row's intent, member, block and closure-group stamps and source Action, and the seal over them (task 405h), through RecordCreationService's typed EngineRoute; task 402/403; and the completion outcome and its provenance of a Task created closed in that one create, task 405c; and the provenance of a renewal period's completion Action, which keeps its source Action's id, task 405h)."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateActionRecorder.cs"] =
                    (1, Create + " (task 500b: the claim key of a confirmed docket candidate's Action, a row of origin System without a rule stamp, through RecordCreationService's intake route)."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateEventCreator.cs"] =
                    (8, Create + " (task 500b: a docket candidate's key, id, channel, band, state, payload and finished marker (No), and the seal, through RecordCreationService's intake route)."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateRowReplacer.cs"] =
                    (4, "Task 500b: the one update of a docket candidate's row: its payload, state and band, and the finished marker (Yes) with a finished payload, on the row version that was read. The row has no rule stamp, so EngineEventWriter does not write it."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/Findings/RenewalFindingTasks.cs"] =
                    (1, Create + " (task 405m: the mark by which the renewal check knows its own Task, in the closure group; the Task is no engine row and has no other stamp; the mark is written once)."),
                ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Fields/FieldProvenance.cs"] =
                    (2, "Not a row's column: an entry of the provenance document, whose entries are named after the columns; the id in the source Action's entry is dropped there when the stored text does not give it strictly (task 405h), and so is the id of a close in the outcome's entry (task 408b-2)."),
            }),
    ];

    private static readonly Regex EventMarker = new(
        @"""sprk_events?""|sprk_events\(|\bEventStatusCode\.", RegexOptions.CultureInvariant);

    /// <summary>
    /// Folders whose files write only <c>sprk_event</c> rows, so every file in them is scanned whether or not it names the table
    /// (spaarke-rules-engine-r1 task 404 review: <c>CreateTaskHandler</c> builds the engine create's columns, the due date among them, and
    /// never names <c>sprk_event</c>; the engine creator does). Repo-relative, forward slashes, ending in a slash.
    /// </summary>
    internal static readonly IReadOnlyList<string> EventWriterFolders = ["src/server/api/Sprk.Bff.Api/Services/Rules/Execution/"];

    /// <summary>Whether a file must name <c>sprk_event</c> to be scanned (it need not inside <see cref="EventWriterFolders"/>).</summary>
    internal static bool RequiresEventMarker(string relativePath) =>
        !EventWriterFolders.Any(folder => Normalize(relativePath).StartsWith(folder, StringComparison.Ordinal));

    private static readonly Regex LocalStringConst = new(
        @"\bconst\s+string\s+(?<name>\w+)\s*=\s*(?<value>""[^""]*""|[\w.]+)\s*;", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "#3933: only the owner writes sprk_event's owned columns; every other write site is a reviewed baseline entry")]
    public void OwnedEventColumns_AreWrittenOnlyByTheirOwner_OrAReviewedBaselineSite()
    {
        var problems = new List<string>();
        var files = SourceScan.ServerSourceFiles()
            .Where(f => !IsTestProject(f))
            .Select(f => (Path: Normalize(SourceScan.Relative(f)), Text: File.ReadAllText(f)))
            .ToList();

        foreach (var set in OwnedSets)
        {
            foreach (var owner in set.OwnerFiles)
            {
                // Non-vacuity: the owner's own file is a writer the detector sees (it is excluded from the count, not from the scan).
                var ownerFile = files.FirstOrDefault(f => f.Path == owner);
                if (ownerFile.Path is null)
                    problems.Add($"[{set.Name}] owner file {owner} does not exist; fix OwnerFiles.");
                else if (WriteSites(ownerFile.Text, set, requireEventMarker: false).Count == 0)
                    problems.Add($"[{set.Name}] the detector finds no write in the owner {owner}; it lost its signal.");
            }

            var counts = files
                .Where(f => !set.OwnerFiles.Contains(f.Path))
                .Select(f => (f.Path, Sites: WriteSites(f.Text, set, requireEventMarker: RequiresEventMarker(f.Path))))
                .Where(f => f.Sites.Count > 0)
                .ToDictionary(f => f.Path, f => f.Sites, StringComparer.Ordinal);

            foreach (var (path, sites) in counts.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                if (!set.Baseline.TryGetValue(path, out var expected))
                    problems.Add($"[{set.Name}] NEW writer {path}: build these columns with {set.Holder.Name} instead (or, for a create or another "
                                 + $"table's column, add a baseline entry with its reason):\n    " + string.Join("\n    ", sites));
                else if (sites.Count != expected.Sites)
                    problems.Add($"[{set.Name}] {path}: {sites.Count} write sites, baseline {expected.Sites}. "
                                 + (sites.Count > expected.Sites ? "A new one must go through the owner" : "Lower the baseline (stale)")
                                 + ":\n    " + string.Join("\n    ", sites));
            }

            foreach (var stale in set.Baseline.Keys.Where(k => !counts.ContainsKey(k)).Order(StringComparer.Ordinal))
                problems.Add($"[{set.Name}] baseline entry {stale} no longer writes these columns; remove it (stale).");
        }

        Assert.True(problems.Count == 0,
            "A sprk_event column set with one owner (ADR-002, #3933) is written outside its owner:\n" + string.Join("\n", problems));
    }

    // ── Controls ──

    private static readonly OwnedColumnSet StatusSet = OwnedSets[0];

    [Theory(DisplayName = "#3933 control: the detector fires on a hand-written write of an owned sprk_event column")]
    [InlineData("var u = \"sprk_events\";\nbody[\"statuscode\"] = 659490002;")]
    [InlineData("var u = \"sprk_events\";\nvar p = new Dictionary<string, object?> { [\"sprk_duedate\"] = \"2026-12-01\" };")]
    [InlineData("var s = EventStatusCode.Completed;\npayload[EventStateColumns.CompletedDate] = \"2026-12-01\";")]
    [InlineData("var u = \"sprk_event\";\nmappings.Add(new ActionFieldMapping(\"statecode\", ActionFieldType.Number, \"1\"));")]
    [InlineData("var u = \"sprk_event\";\nprivate const string Due = \"sprk_duedate\";\nentity[Due] = d;")]
    [InlineData("var u = \"sprk_event\";\nprivate const string Status = EventStateColumns.StatusCode;\nbody[Status] = 1;")]
    [InlineData("var u = \"sprk_events\";\nvar d = new Dictionary<string, object> { { \"statuscode\", 1 } };")]
    [InlineData("var u = \"sprk_events\";\nbody.Add(\"sprk_completeddate\", x);")]
    [InlineData("var u = \"sprk_events\";\nentity.SetAttributeValue(\"statecode\", new OptionSetValue(1));")]
    public void Detector_FiresOnAHandWrittenWrite(string source) =>
        Assert.NotEmpty(WriteSites(source, StatusSet, requireEventMarker: true));

    [Theory(DisplayName = "#3933 control: the detector does not fire on reads, owner calls, other columns, comments or files that never name sprk_event")]
    [InlineData("var u = \"sprk_events\";\nEventStateColumns.AddStatus(body, EventStatusCode.Completed, date);")]
    [InlineData("var u = \"sprk_events\";\nvar s = row.GetAttributeValue<OptionSetValue>(\"statuscode\");")]
    [InlineData("var u = \"sprk_events\";\nvar q = \"sprk_events?$select=statuscode,sprk_duedate&$filter=statecode eq 0\";")]
    [InlineData("var u = \"sprk_events\";\nbody[\"sprk_eventname\"] = name;")]
    [InlineData("var u = \"sprk_events\";\n// body[\"statuscode\"] = 1;")]
    [InlineData("var u = \"sprk_events\";\nif (key == \"statuscode\") return;")]
    [InlineData("var u = \"sprk_events\";\n[JsonPropertyName(\"sprk_duedate\")] public string? Due { get; set; }")]
    [InlineData("var u = \"sprk_todos\";\nbody[\"statuscode\"] = 1;")]
    public void Detector_DoesNotFireOnTheSanctionedShapes(string source) =>
        Assert.Empty(WriteSites(source, StatusSet, requireEventMarker: true));

    [Theory(DisplayName = "#3933 control: inside an event-writer folder a file is scanned without naming sprk_event; outside it, it is not")]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/SomeHandler.cs", true)]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventCreator.cs", true)]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Rules/Evaluation/RunRecorder.cs", false)]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Workspace/TodoGenerationService.cs", false)]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Rules/ExecutionNotes.cs", false)]
    public void EventWriterFolder_ScansAFileThatNeverNamesTheTable(string path, bool fires)
    {
        const string source = "var columns = new Dictionary<string, object?>();\ncolumns[EventStateColumns.DueDate] = due;";

        var sites = WriteSites(source, StatusSet, requireEventMarker: RequiresEventMarker(path));

        Assert.Equal(fires, sites.Count > 0);
    }

    [Fact(DisplayName = "#3933 control: the engine CreateTask handler's create-time due date is a write site the guard sees")]
    public void CreateTaskHandler_DueDateAtCreate_IsSeen()
    {
        const string path = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/CreateTaskHandler.cs";
        var file = SourceScan.ServerSourceFiles().Single(f => Normalize(SourceScan.Relative(f)) == path);

        var sites = WriteSites(File.ReadAllText(file), StatusSet, requireEventMarker: RequiresEventMarker(path));

        Assert.Single(sites);
        Assert.Contains("EventStateColumns.DueDate", sites[0], StringComparison.Ordinal);
    }

    [Fact(DisplayName = "#3933 control: the engine writer's translations (due date, task 413a-1; status triple, task 409a) are the only sites the guard sees in it")]
    public void EngineEventWriter_DueDateAndStatusTranslations_AreSeen()
    {
        const string path = "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs";
        var file = SourceScan.ServerSourceFiles().Single(f => Normalize(SourceScan.Relative(f)) == path);
        var text = File.ReadAllText(file);

        var sites = WriteSites(text, StatusSet, requireEventMarker: RequiresEventMarker(path));

        Assert.Equal(4, sites.Count);
        Assert.Single(sites, s => s.Contains("fields[EventStateColumns.DueDate]", StringComparison.Ordinal));
        Assert.Single(sites, s => s.Contains("fields[EventStateColumns.StatusCode]", StringComparison.Ordinal));
        Assert.Single(sites, s => s.Contains("fields[EventStateColumns.StateCode]", StringComparison.Ordinal));
        Assert.Single(sites, s => s.Contains("fields[EventStateColumns.CompletedDate]", StringComparison.Ordinal));
        Assert.Contains("EventStateColumns.AddDueDate(body", text, StringComparison.Ordinal); // the payloads are the owner's, only translated
        Assert.Contains("EventStateColumns.AddStatus(body", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "409a control: a hand-written status write in the engine writer's folder fires; the owner-built translation shape is what the baseline admits")]
    public void EngineWriterFolder_HandWrittenStatus_Fires()
    {
        const string path = "src/server/api/Sprk.Bff.Api/Services/Rules/Closures/SomeCloser.cs";
        const string handWritten = "var u = \"sprk_events\";\nfields[\"statuscode\"] = new OptionSetValue(659490002);";

        Assert.NotEmpty(WriteSites(handWritten, StatusSet, requireEventMarker: RequiresEventMarker(path)));
        Assert.False(StatusSet.Baseline.ContainsKey(path), "a new closer file has no baseline: its status write fails the ratchet");
    }

    [Fact(DisplayName = "#3933 control: the owned list is the issue's four columns, and the holder's constants name them")]
    public void OwnedList_IsTheStatusTripleAndTheDueDate()
    {
        Assert.Equal(new[] { "statuscode", "statecode", "sprk_completeddate", "sprk_duedate" }, EventStateColumns.Owned.ToArray());
        Assert.Equal(
            new[] { "CompletedDate", "DueDate", "StateCode", "StatusCode" },
            HolderConstants(StatusSet).Keys.Order(StringComparer.Ordinal).ToArray());
    }

    // ── Controls of the engine-stamps row (spaarke-rules-engine-r1 task 305 columns, row checked by task 404) ──

    private static readonly OwnedColumnSet EngineSet = OwnedSets[1];

    [Theory(DisplayName = "305/404 control: the detector fires on a hand-written write of an engine stamp outside its owner")]
    [InlineData("var u = \"sprk_events\";\nbody[\"sprk_rulekey\"] = key;")]
    [InlineData("var u = \"sprk_event\";\nfields[EngineEventColumns.ReleaseId] = release;")]
    [InlineData("var u = \"sprk_events\";\nvar p = new Dictionary<string, object?> { [Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.CompletionOutcome] = 1 };")]
    [InlineData("var u = \"sprk_event\";\nprivate const string Hash = EngineEventColumns.ContentHash;\nentity[Hash] = h;")]
    [InlineData("var s = EventStatusCode.Completed;\nentity.SetAttributeValue(\"sprk_confirmationstate\", new OptionSetValue(1));")]
    public void EngineSet_Detector_FiresOnAHandWrittenWrite(string source) =>
        Assert.NotEmpty(WriteSites(source, EngineSet, requireEventMarker: true));

    [Theory(DisplayName = "305/404 control: the engine-stamps detector does not fire on reads, the owner's builder call, other columns or other tables")]
    [InlineData("var u = \"sprk_events\";\nforeach (var (c, v) in EngineEventWriter.CreateStampColumns(route, stamp)) body[c] = v;")]
    [InlineData("var u = \"sprk_events\";\nvar k = row.GetAttributeValue<string>(EngineEventColumns.RuleKey);")]
    [InlineData("var u = \"sprk_events\";\nquery.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.Equal, key);")]
    [InlineData("var u = \"sprk_events\";\nbody[EngineEventColumns.FinalDueDate] = due;")]
    [InlineData("var u = \"sprk_ruleset\";\nbody[\"sprk_releaseid\"] = release;")]
    public void EngineSet_Detector_DoesNotFireOnTheSanctionedShapes(string source) =>
        Assert.Empty(WriteSites(source, EngineSet, requireEventMarker: true));

    [Fact(DisplayName = "305/404 control: the engine-stamps row names the writer-only columns and EngineEventWriter as the one owner, whose writes the detector sees")]
    public void EngineSet_IsTheWriterOnlyColumns_OwnedByTheEngineWriter()
    {
        Assert.Equal(Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns.WriterOnly.ToArray(), EngineSet.Columns.ToArray());
        Assert.Equal(typeof(Sprk.Bff.Api.Services.Rules.Execution.EngineEventColumns), EngineSet.Holder);
        Assert.Equal(new[] { "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs" }, EngineSet.OwnerFiles.ToArray());

        // Must fire in the owner's own source (non-vacuity), and the owner is never a counted writer (it is excluded from the ratchet).
        var owner = SourceScan.ServerSourceFiles().Single(f => Normalize(SourceScan.Relative(f)) == EngineSet.OwnerFiles[0]);
        Assert.NotEmpty(WriteSites(File.ReadAllText(owner), EngineSet, requireEventMarker: false));
        Assert.False(EngineSet.Baseline.ContainsKey(EngineSet.OwnerFiles[0]), "the owner is not a baseline entry");
    }

    // ── The detector ──

    /// <summary>The write sites of <paramref name="set"/>'s columns in <paramref name="source"/>, as "line N: code".</summary>
    internal static IReadOnlyList<string> WriteSites(string source, OwnedColumnSet set, bool requireEventMarker)
    {
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(SourceScan.StripLineComment).ToList();
        var code = string.Join("\n", lines);
        if (requireEventMarker && !EventMarker.IsMatch(code))
            return [];

        var holder = HolderConstants(set);
        var keys = new List<string>();
        keys.AddRange(set.Columns.Select(c => Regex.Escape($"\"{c}\"")));
        keys.AddRange(holder.Keys.Select(name => $@"(?:[\w.]*\.)?{Regex.Escape(set.Holder.Name)}\.{Regex.Escape(name)}\b"));

        // A constant the file declares with an owned value, a literal or the holder's constant (const string F = "statuscode").
        foreach (Match m in LocalStringConst.Matches(code))
        {
            var value = m.Groups["value"].Value;
            var owned = value.StartsWith('"')
                ? set.Columns.Contains(value.Trim('"'))
                : holder.Keys.Any(name => value == $"{set.Holder.Name}.{name}" || value.EndsWith($".{set.Holder.Name}.{name}", StringComparison.Ordinal));
            if (owned)
                keys.Add($@"(?<![\w.]){Regex.Escape(m.Groups["name"].Value)}\b");
        }

        var key = "(?:" + string.Join("|", keys) + ")";
        var write = new Regex(
            $@"\[\s*{key}\s*\]\s*=(?!=)"
            + $@"|\{{\s*{key}\s*,"
            + $@"|\.(?:Add|TryAdd|SetAttributeValue)\(\s*{key}\s*,"
            + $@"|\bActionFieldMapping\(\s*{key}\s*,"
            + $@"|\bKeyValuePair<[^>]*>\(\s*{key}\s*,",
            RegexOptions.CultureInvariant);

        return lines
            .Select((line, i) => (line, i))
            .Where(l => write.IsMatch(l.line))
            .Select(l => $"line {l.i + 1}: {l.line.Trim()}")
            .ToList();
    }

    /// <summary>The holder's string constants whose value is one of the set's columns: name → value.</summary>
    private static IReadOnlyDictionary<string, string> HolderConstants(OwnedColumnSet set) =>
        set.Holder.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (f.Name, Value: (string)f.GetRawConstantValue()!))
            .Where(f => set.Columns.Contains(f.Value))
            .ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal);

    private static string Normalize(string relative) => relative.Replace('\\', '/');

    private static bool IsTestProject(string file) =>
        Normalize(file).Split('/').Any(segment => segment.EndsWith(".Tests", StringComparison.Ordinal));
}
