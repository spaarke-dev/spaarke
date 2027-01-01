using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405h: an engine row's stamps are relied on only after the one check (<see cref="EngineRowSeal.Verify"/>). Three pins on the
/// compiled BFF, each with must-fire and must-not-fire controls:
/// <list type="number">
/// <item><b>Who names a stamp.</b> A method that names a sealed column or asks one of the two older trust questions (<see cref="EngineEventColumns.IsEngineStamped"/>,
/// <see cref="EngineTaskRow.IsAppCreated"/>) also asks the check in the same method, or is in <see cref="NamesWithoutAsking"/> with the reason it need
/// not. A stamp read from a <see cref="VerifiedEngineRow"/> names no column.</item>
/// <item><b>Who uses the seal.</b> Every declaration that computes, writes, selects or looks at the seal, and every shared list of sealed columns, has a closed list of
/// users (<see cref="SealUsers"/>): the creator seals in its create, the writer reseals in its conditional write, nothing else gives a row a seal.</item>
/// <item><b>Who selects it.</b> No class that reads as the signed-in person takes the seal or a list that holds it.</item>
/// </list>
/// A listed method that no longer needs its entry fails too.
/// </summary>
/// <remarks>
/// Scope of pin 1: the columns only the rules engine uses are looked for in the whole BFF; the five that other tables or features use as well
/// (<see cref="SharedColumns"/>) in the rules engine's namespace. Known limit: a column name put together at run time is not seen, and neither is a method
/// that asks the check and then ignores the answer (review covers the use).
/// Enforced by: this guard (ArchTests, Stop hook and CI).
/// </remarks>
public sealed class EngineRowSealGuardTests
{
    private const string Bff = "Sprk.Bff.Api.";
    private const string Rules = Bff + "Services.Rules.";

    /// <summary>Task 414c: the names and the two older trust questions that the BFF and the rules job share.</summary>
    private const string Library = RulesDataLibrary.Name + "." + nameof(RulesEventColumns) + ".";

    /// <summary>The types of the BFF and of the library <c>Spaarke.Rules.Data</c>, which runs in it.</summary>
    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => [.. typeof(Program).Assembly.GetTypes(), .. RulesDataLibrary.Types]);

    [Fact(DisplayName = "414c control: the scan reads the library Spaarke.Rules.Data too")]
    public void TheLibrary_IsScanned() => Assert.Contains(typeof(IpRenewalHistorySource), BffTypes.Value);
    private static readonly Lazy<IReadOnlyList<Use>> BffUses = new(() => UsesIn(BffTypes.Value));

    /// <summary>Sealed columns that other tables or features also have: looked for in the rules engine's namespace only.</summary>
    private static readonly string[] SharedColumns =
        [EngineEventColumns.Source, EngineEventColumns.BaseDate, EngineEventRegardingLock.TypeCodeColumn, EngineEventRegardingLock.RightColumn, EngineEventColumns.OfficeTimeZone];

    /// <summary>The methods that ARE the check, or answer from it: calling one is asking. Each is pinned to call the check itself.</summary>
    private static readonly string[] Checks =
    [
        Rules + "Execution.EngineRowSeal.Verify",
        Rules + "Execution.EngineRowSeal.VerifyAndLog",
        Rules + "Execution.EngineEventColumns.ReadEngineRight",
        Rules + "Execution.EngineEventColumns.ReadOfficeTimeZone",
        Rules + "Execution.EngineEventWriter.Verify",
        Rules + "Execution.Outcomes.Events.EngineTaskOrigin.RefusalAsync",
        Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.Verified",
        Rules + "Evaluation.EvaluateActionJobHandler.EngineActionRefusalAsync",
        Rules + "Sweeps.RenewalCheck.RenewalTaskSealCheck.Ask", // task 405l
    ];

    /// <summary>Task 500b: a docket candidate's own check. The row has the engine's origin and seal and no rule stamp, so it is never a <see cref="VerifiedEngineRow"/>.</summary>
    private const string CandidateCheck = Rules + "Execution.Intake.CandidateRow.StampsOf";

    /// <summary>The lists a row is read with before it is checked. Each holds the seal.</summary>
    private static readonly string[] ReadLists =
    [
        Rules + "Execution.EngineRowSeal." + nameof(EngineRowSeal.ReadColumns),
        Rules + "Execution.EngineRowSeal." + nameof(EngineRowSeal.With),
        Rules + "Execution.EngineEventColumns." + nameof(EngineEventColumns.EngineRightReadColumns),
        Rules + "Execution.Outcomes.Events.EngineTaskOrigin." + nameof(EngineTaskOrigin.TaskColumns),
        Rules + "Evaluation.EvaluateActionJobHandler." + nameof(EvaluateActionJobHandler.ClaimsEngineReadColumns),
    ];

    /// <summary>The lists of columns only the engine writes. Each holds the seal, and is used to refuse a payload.</summary>
    private static readonly string[] WriterLists =
    [
        Rules + "Execution.EngineEventColumns." + nameof(EngineEventColumns.WriterOnly),
        "Spaarke.Dataverse.Invariants.RecordColumnSets." + nameof(RecordColumnSets.EventWriterOnlyColumns),
    ];

    /// <summary>The two older trust questions, neither of which looks at the seal.</summary>
    private static readonly string[] OlderQuestions =
    [
        Rules + "Execution.EngineEventColumns." + nameof(EngineEventColumns.IsEngineStamped),
        Rules + "Execution.EngineTaskRow." + nameof(EngineTaskRow.IsAppCreated),
        Library + nameof(RulesEventColumns.IsEngineStamped), // task 414c: what the two above ask
        Library + nameof(RulesEventColumns.IsAppCreated),
        Rules + "Execution.Outcomes.Events.EngineTaskOrigin." + nameof(EngineTaskOrigin.IsCreatedBy),
    ];

    /// <summary>The methods that name a sealed column and do not ask the check, each with why it need not.</summary>
    internal static readonly IReadOnlyDictionary<string, string> NamesWithoutAsking = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Rules + "Execution.EngineEventColumns..cctor"] = "declares the column names",
        [Rules + "Execution.EngineRowSeal..cctor"] = "declares the check's own column list",
        [Rules + "Execution.EngineEventRegardingLock..cctor"] = "declares the columns the lock refuses",
        [Rules + "Execution.EngineEventCreator..cctor"] = "declares the columns a create may not name itself",
        [Rules + "Execution.ClaimOnlyRow..cctor"] = "declares the columns a claim-only row leaves empty",
        [Rules + "Execution.RenewalTaskMember..cctor"] = "declares the columns the renewal close guard reads",
        [Rules + "Execution.Outcomes.Fields.FieldAllowList..cctor"] = "declares which columns a rule may set",
        [Rules + "Recalculation.ChangeSetItem..cctor"] = "declares which columns a change set may name",
        [Rules + "Closures.ClosureRight..cctor"] = "declares the columns the source Action is read with, the check's among them",
        [Rules + "Provenance.ProvenanceService..cctor"] = "display only: the columns it shows",
        [Rules + "Timeline.ActualEventReader..cctor"] = "display only: the columns it shows",
        [Rules + "Catalog.EventTypeColumns..cctor"] = "another table: the event type catalog's own code",
        [Rules + "Catalog.EventTypeCatalogSync.Read"] = "another table: the event type catalog's own code",
        [Rules + "Catalog.EventTypeCatalogSync.SyncAsync"] = "another table: the event type catalog's own code",
        [Rules + "Catalog.EventTypeSyncPlanner.Created"] = "another table: the event type catalog's own code",
        [Rules + "Release.ReleaseManifestRow.TryReadContentHash"] = "another table: a release's content hash",
        [Rules + "Store.ReleaseImporter.CreateRowAsync"] = "another table: a release row",
        [Rules + "Store.ReleaseRow.From"] = "another table: a release row",
        [Rules + "Store.RuleStore..cctor"] = "another table: a release row",
        [Rules + "Execution.Outcomes.Ip.IpRenewalRowReader.ReadAsync"] = "another table: IP's renewal row",
        [Rules + "Execution.Outcomes.Ip.IpRenewalRowReader..cctor"] = "another table: IP's renewal row",
        [Rules + "Execution.Outcomes.Ip.IpRenewalRowReader.ReadForCheckAsync"] = "another table: IP's renewal row (task 405l: its rule and office zone)",
        [Rules + "Execution.Core.RenewalPeriodTaskGuard.MayConcern"] = "refuses only: a row the check refused keeps a second Task from being created, and is never the period's Task",
        [Rules + "Execution.Core.RenewalPeriodTaskGuard.Names"] = "display only: the id of a row the check refused is shown as a look-alike; the Task is created",
        [Rules + "Execution.Core.SourceActionNow.Of"] = "display and refusal only (task 405ag): EvaluateActionJobHandler.ActionRightOfAsync checked the Action and found no right to trust; an emptied right is told from one that is not verified, and neither gives a right",
        [Rules + "Execution.EngineRowSeal.ForCreate"] = "the check itself: seals a row that does not exist yet",
        [Rules + "Execution.EngineRowSeal.HasSeal"] = "the check itself",
        [Rules + "Execution.EngineRowSeal.IsSealOf"] = "the check itself: compares the stored seal, as text",
        [Rules + "Execution.VerifiedEngineRow.Check"] = "the check itself",
        [Rules + "Execution.VerifiedEngineRow.ValuesOf"] = "the check itself",
        [Rules + "Execution.EngineEventColumns.IsEngineStamped"] = "one of the check's questions; its callers are held to this rule",
        [Rules + "Execution.EngineTaskRow.IsAppCreated"] = "one of the check's questions, asked in the library; its callers are held to this rule",
        [Library + "IsEngineStamped"] = "one of the check's questions; its callers are held to this rule",
        [Library + "RequiredStamps"] = "declares the names of the stamps",
        [Library + "TypeColumns"] = "another table: the event type catalog's own code",
        [Library + "RestrictionColumns"] = "declares the columns that say whether a row may be read at all",
        [Library + "FactColumns"] = "declares the columns of a row that may be read; the seal is not among them",
        [LibraryEventTypes + "Row.Of"] = "reads the facts of a row that was cleared; the seal is not asked, and the standing it gives says so (EngineSealAndHoldNotChecked, never valid)",
        [LibraryEventTypes + "Row.EngineTexts"] = "declares the stamps a row of the engine must have as texts",
        [LibraryEventTypes + "Row.StandingOf"] = "asks the older questions, and never answers more than that the seal and the hold are not checked",
        [LibraryEventTypes + "PageReader.ReadAsync"] = "a query's filter; RulesEventRow.StandingOf says of every row that its seal is not checked",
        [LibraryEventTypes + "PageReader.Where"] = "a query's filter; RulesEventRow.StandingOf says of every row that its seal is not checked",
        [LibraryEventTypes + "PageReader.KindOf"] = "compares the row's type code with its type's own; two that differ are not checked",
        [LibraryEventTypes + "PageReader.MayStand"] = "leaves out only: a row with a link to a right in any other column",
        [LibraryEventTypes + "PageReader.SourceOf"] = "leaves out only: a row whose source Action may not be read",
        [LibraryEventTypes + "PageReader.Judge.RightsOf"] = "leaves out only: a row that names a right outside the page",
        [LibraryEventTypes + "PageReader.Judge.EventsAbove"] = "leaves out only: a row with an event above it that may not be read",
        [Rules + "Execution.Outcomes.Events.EngineTaskOrigin.IsCreatedBy"] = "one of the check's questions; its callers are held to this rule",
        [Rules + "Execution.EngineEventCreator.BodyOf"] = "writes: the body of a new row",
        [Rules + "Execution.EngineEventCreator.CreateAsync"] = "writes: seals the new row in its one create",
        [CandidateCheck] = "the check of a docket candidate (task 500b): it asks the seal, the creator and the payload, and gives no VerifiedEngineRow",
        [Rules + "Execution.Intake.CandidateActionCheck..cctor"] = "declares the columns CandidateOf needs to have been read",
        [Rules + "Execution.Intake.CandidateActionCheck.CandidateOf"] = "asks for an Action of origin System, which has no rule stamp and no seal (task 500b): the derived id, the claim, created by this application for nobody",
        [Rules + "Execution.Intake.CandidateActionCheck.CompareRowAsync"] = "compares only (task 500b): CandidateOf proves the row and ClaimsEngine refuses one with engine marks before its type and date are compared; it gives an answer, never a right or a write",
        [Rules + "Execution.Intake.CandidateActionRecorder..cctor"] = "declares the columns the holder of an Action's id or claim is read with",
        [Rules + "Execution.Intake.CandidateActionRecorder.HoldersAsync"] = "a query's filter; IsActionOf judges every row it answers",
        [Rules + "Execution.Intake.CandidateActionRecorder.IsActionOf"] = "asks for an Action of origin System, which has no rule stamp and no seal (task 500b): created by this application for nobody, about the same right",
        [Rules + "Execution.Intake.CandidateActionRecorder.JudgeHoldersAsync"] = "judges who holds an Action's id or claim (task 500b): IsActionOf proves the candidate's own Action, any other holder is refused; it writes no event",
        [Rules + "Execution.Intake.CandidateActionRecorder.RequestFor"] = "writes: a new Action's type code, base date and claim key",
        [Rules + "Intake.Gate.FactResolverCandidateAccess.FindReadableActionsAsync"] = "a query's filter, as the caller; the ids it finds are shown to that caller and compared with the ones they name, and give no right",
        [Rules + "Execution.Intake.CandidateEventCreator.BodyOf"] = "writes: the body of a new candidate row",
        [Rules + "Execution.Intake.CandidateEventCreator.CreateAsync"] = "writes: seals the new candidate row in its one create",
        [Rules + "Connectors.ConnectorPollService.PermissionCanBeToldAsync"] = "no row (task 502): the filing a new candidate row would have, asked for its Access Permission; it reads and writes no event",
        [Rules + "Execution.Intake.DataverseCandidateStore.ReadRightAsync"] = "a query's filter; CandidateRow.Check checks every row it answers",
        [Rules + "Execution.Intake.CandidateRow.HasOnlyTheType"] = "leaves out only: a row with a candidate's type and no seal, key or payload is an ordinary event and is skipped; CandidateRow.Check checks every other row",
        [Rules + "Execution.Intake.DataverseCandidateStore.RefuseForeignHolderAsync"] = "refuses only: any row at a new candidate's key stops the create and is logged by its id",
        [Rules + "Execution.Intake.DataverseCandidateStore.ScanQuery"] = "a query's filter; CandidateRow.Check checks every row it answers",
        [Rules + "Execution.EngineEventCreator.OwnedByTheCreator"] = "refuses only: a create that names a column the creator sets",
        [Rules + "Execution.EngineEventCreator.ResolveEventTypeAsync"] = "another table: the event type of a new row, by its code",
        [Rules + "Execution.EngineEventUpdate.Fields"] = "names the columns a write asks for; the writer checks the row",
        [Rules + "Execution.EngineEventWriter.CreateProvenanceColumns"] = "names the columns of a new row whose provenance is recorded",
        [Rules + "Execution.EngineEventWriter.CreateStampColumns"] = "writes: the stamp of a new row",
        [Rules + "Execution.EngineEventWriter.HeldChangeRefreshed"] = "writes: the new run's stamp and seal of a held change its caller verified",
        [Rules + "Execution.EngineEventWriter.StampColumns"] = "writes: the stamp the writer's own conditional write stores, after its check",
        [Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.ClaimAndEnqueueAsync"] = "writes: a new Action's type code and base date",
        [Rules + "Execution.Outcomes.Events.CreateTaskHandler.ClaimColumns"] = "writes: a new Task's type code and base date",
        [Rules + "Execution.Outcomes.Fields.FieldProvenance.With"] = "names an entry of the provenance text; it reads no column",
        [Rules + "Execution.Outcomes.Fields.FieldProvenance.SourceActionIdOf"] = "names an entry of the provenance text: a candidate id, which SourceDeletedAction holds against the seal",
        [Rules + "Execution.Outcomes.Fields.FieldProvenance.NamesSourceAction"] = "refuses only: names an entry of the provenance text, to choose which refusals a person is shown",
        [Rules + "Execution.Outcomes.Fields.HeldFieldChange.Columns"] = "writes: a new held change's type code",
        [Rules + "Execution.Outcomes.Events.RightNotice.ColumnsOf"] = "writes: a new notice's type code",
        [Rules + "Execution.Outcomes.Fields.UpdateFieldHandler.WriteFieldAsync"] = "compares the name of the column to write; the writer checks the row",
        [Rules + "Evaluation.Ip.IpActionEntry.RaiseAsync"] = "IP's creating Action, which no engine row can be: ClaimsEngine refuses one here",
        [Rules + "Execution.EngineEventRegardingLock.LockedNamed"] = "refuses only: the names in a payload",
        [Rules + "Execution.EngineEventRegardingLock.NamesBaseDate"] = "refuses only: the names in a payload",
        [Rules + "Execution.EngineEventRegardingLock.RefuseUpdateAsync"] = "refuses only: any origin or seal the engine gives locks the row",
        [Rules + "Execution.EngineEventRegardingLock.RealChanges"] = "narrows only: whether the update changes a column of an Action; the seal decides nothing here",
        [Rules + "Execution.EngineEventRegardingLock.HasEngineRowAsync"] = "refuses only: any row that names the Action as its source, verified or not",
        [Rules + "Execution.EngineEventRegardingLock.ActionRefusalAsync"] = "an Action the seal says nothing of; the rows made from it are checked in EveryRowIsOfRightAsync",
        [Rules + "Execution.RenewalTaskCloseGuard.RefuseCompletionAsync"] = "writes nothing: answers whether a completion outside the closure service is refused; the stamps and the Task type (#4428) are taken as the row has them, whether or not its seal holds",
        [Rules + "Execution.RenewalTaskMember.IsDueOrGraceTask"] = "read by the renewal close guard, as the row has it: a renewal Task is refused while renewals are on, and passes with the renewals switch off",
        [Bff + "Services.RecordCreation.RecordCreationService.EngineClaimHeldAsync"] = "refuses only: whether any row holds the intent key",
        [Rules + "Evaluation.EvaluateActionJobHandler.ClaimsEngine"] = "narrows only: a row with any engine mark is held to the check",
        [Rules + "Execution.EngineEventColumns.StillNames"] = "refuses only: a changed row keeps the code it had; the writer's check follows",
        [Rules + "Execution.Outcomes.Events.EngineTaskOrigin.LostItsAction"] = "refuses only: chooses the words for a Task whose Action is gone",
        [Rules + "Execution.Outcomes.Events.EngineTaskOrigin.AwaitsAPerson"] = "refuses only: the shape of a held item, asked of a row the caller verifies",
        [Rules + "Closures.ClosureService.BlockPlan.CountNotAmong"] = "narrows only: adds to what a group close reports as not closed",
        [Rules + "Recalculation.RecalculationService.IsTypedEngineRow"] = "narrows only: adds to what recalculation counts as not selected",
        [Rules + "Recalculation.RecalculationService.NamedMemberOf"] = "narrows only: leaves the member of a refused row out of the plan's new Tasks",
        [Rules + "Closures.ClosedTaskQuery.Page"] = "a query's filter; TaskRowCloseSource.MarksOf verifies every row before its close is finished",
        [Rules + "Closures.TaskRowCloseSource.EvaluatedAsync"] = "builds the keys to look for: the type code a row names is looked up in the releases; the Action found under a key is verified, and it alone answers",
        [Rules + "Closures.TaskRowCloseSource.ShownRightOf"] = "display only: under which right a close whose row is not verified is listed, and only when the engine's right and the shown one agree",
        [Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.RecordedAsync"] = "a query's filter; EngineEventCreator.HolderOf verifies every row it answers",
        [Rules + "Closures.ClosureService.ReadBlockAsync"] = "a query's filter; the close verifies every row it answers",
        [Rules + "Evaluation.EngineOpenBlockReader.ReadRowsAsync"] = "a query's filter; Classify verifies every row it answers",
        [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.ReadPeriodRowsAsync"] = "a query's filter; Verified checks every row it answers",
        [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.WasNeverRaised"] = "refuses only: a row the check refused is a doubt too, and keeps a period from being answered as never raised",
        [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.DeletedProblemAsync"] = "refuses only (task 405an): a claim row the check refused is a doubt too, and keeps an old mark from being asked",
        [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.KeptAsync"] =
            "a query's filter, and which rows are asked about (task 405an); a row counts only by the proof of SourceDeletedAction, and its values are taken from that",
        [Rules + "Execution.Outcomes.Ip.EngineRenewalCloseInProgress.MayBeOf"] = "refuses only: a row the check refused may be the period's Task, and then no close by hand is allowed; it is never taken for the Task",
        [Rules + "Recalculation.RecalculationJobHandler.AffectedActionsAsync"] = "narrows only: which Actions to look at; the service verifies their Tasks",
        [Rules + "Recalculation.RecalculationService.ReadTasksAsync"] = "a query's filter; the service verifies every row it answers",
        [Rules + "Recalculation.RecalculationService.DateOf"] = "takes only a VerifiedEngineRow; reads one of its dates",
        [Rules + "Recalculation.ChangeSetItem.IsGuardedPeriodTask"] = "compares the name of the column an item of a change set is about; reads no row",
        [Rules + "Recalculation.RecalculationService.PlannedDates"] = "names the columns of the dates a plan gives; reads no row",
        [Rules + "Sweeps.Miss.MissQuery.Page"] = "a query's filter; MissDecision.Decide verifies every row it answers",
        [Rules + "Sweeps.Reminder.ReminderQuery.Open"] = "a query's filter; ReminderPlanner.BasisOfAsync verifies every row it answers",
        [Rules + "Sweeps.RenewalCheck.RenewalCheckReader.TasksOf"] = "a query's filter; RenewalCheckReader.TaskOf asks the check about every row it answers",
        [Rules + "Sweeps.RenewalCheck.RenewalCheckReader.NamedRight"] = "groups a page's rows by the right each names; RenewalCheckReader.TaskOf asks the check about every one, and the right of one that is not verified comes from its run",
        [Rules + "Sweeps.RenewalCheck.RenewalCheckReader.ActionsOf"] = "a query's filter; the ids of its Actions lead to runs, which are judged by the run's own trust, and RenewalCheckReader.PageActionsAsync asks the check about every row of a page before it counts as a completion Action",
        [Rules + "Sweeps.RenewalCheck.RenewalCheckReader.WithoutClaimAsync"] = "names a reason only: a claim row the check refused is said to be there and not verified; ClaimsIn asked the check about every row before",
        [Rules + "Sweeps.RenewalCheck.RenewalCheckReader.HoldersAsync"] = "a query's filter by the period's own key; WithoutActionAsync asks the check about every row it answers",
        [Rules + "Sweeps.RenewalCheck.Findings.RenewalFindingTasks.RightTask.NoTaskAsync"] = "writes: the body of a new row, which is no engine row and has no seal (task 405m)",
        [Rules + "Sweeps.RenewalCheck.Findings.RenewalFindingTasks.RightTask.AfterCreateAsync"] = "names the column the after-create step is about (task 405m); RightTask.TaskOf asked who made the row, and of which right it is, before",
        ["Sprk.Bff.Api.Services.Workspace.TodoGenerationService.QueryAssignedTasksAsync"] =
            "a query's filter, narrows only (task 405m): leaves out the events that hold the mark of the renewal check's own Task, which is no engine row; such an event gets no To Do",
        [Rules + "Sweeps.Miss.MissNotifier.NotifyAsync"] = "the sweep's row, which MissDecision.Decide verified; the key is a notice's text",
        [Rules + "Evaluation.ActionPlanEvaluator.EvaluateAsync"] = "after TrustedRightOfAsync, which checks the same row",
        [Rules + "Evaluation.EvaluateActionJobHandler.ReadActionAsync"] = "the job's read; ActionRightOfAsync checks the same row before anything is used",
        [Rules + "Execution.Intake.CandidateActionCheck.ReadAllAsync"] = "a query's filter by claim (task 500b): CandidateOf proves every row it answers, and only the candidates of proven ones are read",
        [Rules + "Execution.Intake.CandidateRegisterCheck.ActionsOfAsync"] = "reads the rows with a candidate's derived ids and prefers the one with its claim (task 500b); CandidateActionCheck proves the row before it is compared",
        [Rules + "Evaluation.EvaluateActionJobHandler.ChangeEntryOfAsync"] = "names a register entry only (tasks 500b, 408b-2): the entry of the candidate the claim names, and only when the Action has one of that candidate's derived ids; nothing else is decided from it",
        [Rules + "Provenance.ProvenanceService.GetAsync"] = "display only: what a row says of its origin; nothing is decided from it",
        [Rules + "Provenance.ProvenanceService.OriginOf"] = "display only",
        [Rules + "Provenance.ReportByVersionService.IsSystemRow"] = "display only",
        [Rules + "Provenance.ReportByVersionService.ReportAsync"] = "display only: a report as the signed-in person, who cannot read the seal",
        [Rules + "Provenance.ReportByVersionService.TryStamp"] = "display only",
        [Rules + "Timeline.ActualEventReader.EventOf"] = "display only: a timeline as the signed-in person, who cannot read the seal",
        [Rules + "Timeline.ActualEventReader.FetchXmlOf"] = "display only: the timeline's filter",
    };

    /// <summary>
    /// Everything that computes, writes, selects or looks at the seal, and the shared lists of sealed columns, with the only methods that may use each. A
    /// new reader that selects one asks the check in its read's method (pin 1) and is added here.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> SealUsers = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // Computing and writing it: the creator in its one create, the writer in its conditional write.
        ["Spaarke.Rules.Plans.EventSeal.Compute"] = [Rules + "Execution.EngineRowSeal.Seal"],
        [Rules + "Execution.EngineRowSeal.Seal"] =
            [Rules + "Execution.EngineRowSeal.ForCreate", Rules + "Execution.EngineRowSeal.Reseal", Rules + "Execution.EngineRowSeal.IsSealOf"],
        [Rules + "Execution.EngineRowSeal.IsSealOf"] =
            [Rules + "Execution.VerifiedEngineRow.Check", Rules + "Execution.SourceDeletedAction.ProveAsync", CandidateCheck],
        [Rules + "Execution.EngineRowSeal.ForCreate"] =
            [Rules + "Execution.EngineEventCreator.CreateAsync", Rules + "Execution.Intake.CandidateEventCreator.CreateAsync"], // task 500b: a docket candidate's one create
        [Rules + "Execution.EngineRowSeal.Reseal"] =
            [Rules + "Execution.EngineEventWriter.UpdateAsync", Rules + "Execution.EngineEventWriter.ConfirmAsync", Rules + "Execution.EngineEventWriter.HeldChangeRefreshed",
             Rules + "Execution.EngineEventWriter.PlanHeldItemAgainAsync"], // task 405n: a held renewal Task that an evaluation plans again

        // Making a verified row.
        [Rules + "Execution.VerifiedEngineRow..ctor"] = [Rules + "Execution.VerifiedEngineRow.Check"],
        [Rules + "Execution.VerifiedEngineRow.Check"] = [Rules + "Execution.EngineRowSeal.Verify"],
        [Rules + "Execution.VerifiedEngineRow.ValuesOf"] =
        [
            Rules + "Execution.EngineRowSeal.Reseal", Rules + "Execution.VerifiedEngineRow.Check",
            Rules + "Execution.SourceDeletedAction.IsAbout", Rules + "Execution.SourceDeletedAction.ProveAsync", CandidateCheck,
        ],

        // The answer "verified, source deleted": given by one proof, behind two questions. The one about a renewal period's completion Action is asked for the
        // evaluation of that very Action and by the right check of IP's completion intake; the one about any completion Action, or an Action of a passed date, by the right check of a close
        // or confirm, and (task 405an) by the read of what hangs on an Action, of the chosen Action alone, when that one was kept before: only its right, period, date, key and source
        // Action are shown or marked. Both right checks have a call of their own, only to compare its right with the row's own.
        // Task 405ad (uac-r2 2026-12-26): the secure check of an Action asks the second one too, in this one method. It compares and names: whether the Action waits, or the
        // code of a deleted source Action. Nothing is evaluated or written from it.
        // Task 405an (uac-r2 2026-12-27): IP's completion intake asks the first one also for a period whose own Action a person deleted (KeptAsync), to answer that the period is
        // recorded already. No Action is recorded or evaluated from it.
        [Rules + "Execution.SourceDeletedAction..ctor"] = [Rules + "Execution.SourceDeletedAction.ProveAsync"],
        [Question] = [PeriodQuestion, WiderQuestion],
        [PeriodQuestion] =
        [
            Rules + "Evaluation.EvaluateActionJobHandler.ActionRightInRunAsync", Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.SourceDeletedProblemAsync",
            Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.KeptAsync",
        ],
        [WiderQuestion] =
        [
            Rules + "Closures.ClosureRight.SourceDeletedProblemAsync", Rules + "Execution.Outcomes.Fields.UpdateFieldHandler.HeldSecureActionAsync",
            Rules + "Execution.Deletion.ActionDeletion.ChosenAsync",
        ],
        // The two that ask about a period's Action first ask whether the row says it is one of the engine's completion Actions with an empty link.
        [Rules + "Execution.SourceDeletedAction.IsAbout"] =
        [
            Rules + "Evaluation.EvaluateActionJobHandler.ActionRightInRunAsync", Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.SourceDeletedProblemAsync",
        ],
        [Rules + "Execution.SourceDeletedAction.RightId"] =
        [
            Rules + "Evaluation.EvaluateActionJobHandler.ActionRightInRunAsync", Rules + "Execution.Outcomes.Events.CompletionRegarding.ResolveAsync",
            Rules + "Closures.ClosureRight.SourceDeletedProblemAsync", Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.SourceDeletedProblemAsync",
            Rules + "Execution.Outcomes.Fields.UpdateFieldHandler.HeldSecureActionAsync", // task 405ad: compares and names; nothing is evaluated or written from it
            Rules + "Execution.Deletion.ActionDeletion.ChosenAsync", // task 405an: the right of a kept Action that is deleted now
            Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.KeptAsync", // task 405an: compares it with the raised right
        ],
        // Task 405an: the proven source Action, for the marks of a kept Action that is deleted now, and for the claim of the period a kept Action recorded; the stamp and type for the latter.
        [Rules + "Execution.SourceDeletedAction.SourceActionId"] =
            [Rules + "Execution.Deletion.ActionDeletion.ChosenAsync", Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.KeptAsync"],
        [Rules + "Execution.SourceDeletedAction.Stamp"] = [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.KeptAsync"],
        [Rules + "Execution.SourceDeletedAction.TypeCode"] = [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.KeptAsync"],
        [Rules + "Closures.ClosureRight.SourceDeletedProblemAsync"] = [Rules + "Closures.ClosureRight.CheckAsync"],
        [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.SourceDeletedProblemAsync"] = [Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.RaiseAsync"],
        [Rules + "Evaluation.EvaluateActionJobHandler.ActionRightInRunAsync"] =
            [Rules + "Evaluation.EvaluateActionJobHandler.RunAsync", Rules + "Evaluation.RenewalInputsReader.ReadRunActionAsync"],

        // Its candidate id: asked for by the completion enqueuer's two creates (a completion Action, and task 405af's Action of a passed date), written by the creator from the value it seals, kept by later writes.
        [Rules + "Execution.EngineEventCreate.set_KeepsSourceActionId"] =
        [
            Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.ClaimAndEnqueueAsync", Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.RecordMissAsync",
        ],
        [Rules + "Execution.Outcomes.Fields.FieldProvenanceEntry.set_SourceAction"] =
            [Rules + "Execution.EngineEventCreator.BodyOf", Rules + "Execution.Outcomes.Fields.FieldProvenance.With"],
        [Rules + "Execution.Outcomes.Fields.FieldProvenanceEntry.SourceAction"] =
            [Rules + "Execution.Outcomes.Fields.FieldProvenance.With", Rules + "Execution.Outcomes.Fields.FieldProvenanceEntry.PrintMembers"],
        [Rules + "Execution.Outcomes.Fields.FieldProvenance.SourceActionIdOf"] =
            [Rules + "Execution.SourceDeletedAction.ProveAsync", Rules + "Execution.Outcomes.Fields.FieldProvenance.With",
             Rules + "Execution.Deletion.ActionDeletion.WhenKeptOf"], // task 405an: of a verified row, to say what the proof will answer later; it grants nothing

        // Looking at whether there is one.
        [Rules + "Execution.EngineRowSeal.HasSeal"] =
        [
            Rules + "Execution.VerifiedEngineRow.Check", Rules + "Execution.EngineRowSeal.MissingSealKind",
            Rules + "Execution.EngineEventRegardingLock.RefuseUpdateAsync", Rules + "Evaluation.EvaluateActionJobHandler.ClaimsEngine",
            Rules + "Execution.Core.RenewalPeriodTaskGuard.FindAsync", CandidateCheck,
            Rules + "Execution.Intake.CandidateRow.HasOnlyTheType", // task 500b: one of three signs that a row with a candidate's type is an ordinary event
            Rules + "Sweeps.RenewalCheck.RenewalTaskSealCheck.Ask", // task 405l: a seal that does not match is told from no seal
        ],

        // The column's own name.
        [EngineEventColumns.EngineSeal] =
        [
            Rules + "Execution.EngineEventColumns..cctor", Rules + "Execution.EngineRowSeal..cctor", Rules + "Execution.EngineRowSeal.HasSeal",
            Rules + "Execution.EngineRowSeal.IsSealOf", Rules + "Execution.EngineEventCreator.CreateAsync", Rules + "Execution.EngineEventWriter.UpdateAsync",
            Rules + "Execution.Intake.CandidateEventCreator.CreateAsync",
            Rules + "Execution.EngineEventWriter.ConfirmAsync", Rules + "Execution.EngineEventRegardingLock..cctor",
            Rules + "Execution.EngineEventWriter.HeldChangeRefreshed", // task 405n: a held change that takes the stamp of the run that proposed its date again
            Rules + "Execution.EngineEventWriter.PlanHeldItemAgainAsync", // task 405n: a held renewal Task that an evaluation plans again
        ],

        // The columns that say who made a row: read with the check's own list only (CreatorPersonProvenanceOnlyGuardTests counts who names them).
        [Rules + "Execution.EngineTaskRow." + nameof(EngineTaskRow.CreatorColumns)] = [Rules + "Execution.EngineTaskRow..cctor", Rules + "Execution.EngineRowSeal..cctor"],

        // The lists of sealed columns.
        [Rules + "Execution.EngineRowSeal." + nameof(EngineRowSeal.SealedColumns)] =
            [Rules + "Execution.EngineRowSeal..cctor", Rules + "Execution.EngineRowSeal.ForCreate", Rules + "Execution.EngineRowSeal.Reseal"],
        [Rules + "Execution.EngineEventColumns." + nameof(EngineEventColumns.RequiredStamps)] =
        [
            Rules + "Evaluation.EvaluateActionJobHandler.ClaimsEngine",
            Rules + "Execution.EngineEventColumns..cctor",
            Rules + "Execution.RenewalTaskMember..cctor",
        ],
        // Task 414c: the same two lists in the library.
        [Library + nameof(RulesEventColumns.CreatorColumns)] = [Rules + "Execution.EngineTaskRow..cctor", Library + nameof(RulesEventColumns.FactColumns)],
        [Library + nameof(RulesEventColumns.RequiredStamps)] =
            [Rules + "Execution.EngineEventColumns..cctor", Library + nameof(RulesEventColumns.IsEngineStamped), Library + nameof(RulesEventColumns.FactColumns),
             LibraryEventTypes + "Row.EngineTexts"],
        [Rules + "Execution.EngineEventColumns." + nameof(EngineEventColumns.IdentityStamps)] =
        [
            Rules + "Execution.EngineEventColumns..cctor",
            Rules + "Execution.EngineEventWriter.UpdateAsync",
            Rules + "Execution.EngineEventWriter.HeldChangeRefreshed",
            Rules + "Execution.EngineEventWriter.PlanHeldItemAgainAsync", // task 405n: leaves them out of what it writes
        ],
        [WriterLists[0]] =
        [
            Bff + "Services.RecordCreation.RecordCreationService.WriterOnlyColumnsAsked",
            Bff + "Services.RecordCreation.RecordTableRules..cctor",
            Rules + "Execution.EngineEventColumns..cctor",
            Rules + "Execution.EngineEventCreator.OwnedByTheCreator",
        ],
        [WriterLists[1]] =
        [
            Bff + "Services.RecordCreation.RecordTableRules..cctor",
        ],
        [ReadLists[0]] =
        [
            Rules + "Evaluation.ActionPlanEvaluator..cctor",
            Rules + "Execution.EngineEventColumns.EngineRightReadColumns",
            Rules + "Execution.EngineEventRegardingLock.EveryRowIsOfRightAsync", // task 405ag: the rows made from an Action, for the way back
            Rules + "Execution.EngineRowSeal..cctor",
            Rules + "Execution.EngineRowSeal.With",
            Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer..cctor",
            Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.ReadTaskAsync",
            Rules + "Execution.Outcomes.Events.EngineTaskOrigin.TaskColumns",
            Rules + "Execution.Outcomes.Fields.AcceptHeldChangeService.ReadTargetAsync", // task 405n: whether the held date is a renewal period's
            Rules + "Interactive.InteractiveRulesService..cctor",
            Rules + "Recalculation.RecalculationCorrections.RecordedAsync", // task 405ad: whether an Action is a renewal period's completion Action
        ],
        [ReadLists[1]] =
        [
            Rules + "Closures.ClosedTaskQuery..cctor", // task 405as: a closed Task, verified before its close is finished
            Rules + "Closures.ClosureRight..cctor",
            Rules + "Closures.ClosureService..cctor",
            Rules + "Evaluation.EngineOpenBlockReader..cctor",
            Rules + "Evaluation.EvaluateActionJobHandler..cctor",
            Rules + "Evaluation.RunRecorder.IsCurrentAsync",
            Rules + "Execution.Deletion.ActionDeletion..cctor", // task 405an: an Action and the rows that hang on it, each verified in the same method
            Rules + "Execution.Core.RenewalPeriodTaskGuard.FindAsync", // task 405ah: with the row's state, so that a Task under the period's other form of key counts while it is open
            Rules + "Execution.Core.RenewalPeriodTaskGuard.FindHeldAsync", // task 405n: the period's items that are still held for a person
            Rules + "Execution.Core.RenewalPeriodTaskGuard.FindOpenAsync", // task 405ap: the right's open renewal Tasks, with the description each has
            Rules + "Execution.Intake.CandidateActionCheck..cctor", // task 500b: a confirmed candidate's Action, proven to be nobody's engine row before it is compared
            Rules + "Execution.EngineEventCreator.FindClaimAsync",
            Rules + "Execution.EngineEventWriter.PlanHeldItemAgainAsync", // task 405n: the read its one write is bound to
            Rules + "Execution.EngineEventWriter.ReadAsync",
            Rules + "Execution.EngineEventWriter.ReadForCloseAsync",
            Rules + "Execution.EngineEventWriter.ReadForConfirmAsync",
            Rules + "Execution.EngineEventWriter.ReplaceHeldChangesAsync", // task 405n: a recalculation's held change replaces the ones before it
            Rules + "Execution.EngineEventWriter.SetNotAppliedTextAsync", // task 405ap: the read its one write, of the description, is bound to
            Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer..cctor",
            Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.OwnMissActionBesideAsync",
            Rules + "Execution.Intake.CandidateRow..cctor", // task 500b: the columns a candidate row is checked with
            Rules + "Execution.Outcomes.Events.TaskCloseRecord..cctor", // task 408b-2: a closed Task, verified by each method that reads these
            Rules + "Execution.Outcomes.Events.CompletionRegarding..cctor",
            Rules + "Execution.Outcomes.Events.RightNotice.ReadTasksAsync", // task 405d: a right's notices of one kind
            Rules + "Execution.Outcomes.Events.TaskMissedRegarding..cctor",
            Rules + "Execution.Outcomes.Events.UndoService.ReadAsync",
            Rules + "Execution.Outcomes.Fields.AcceptHeldChangeService.ReadAsync",
            Rules + "Execution.Outcomes.Fields.UpdateFieldHandler.SettledCodeAsync", // task 405n: how the held change a proposal found stands
            Rules + "Execution.Outcomes.Ip.EngineRenewalCloseInProgress..cctor", // task 405ad: a period's Tasks, for the question whether one is being closed
            Rules + "Execution.Outcomes.Ip.EngineRenewalTaskConfirmation..cctor",
            Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake..cctor",
            Rules + "Execution.Outcomes.Ip.IpRenewalCorrectionIntake..cctor", // task 405ad: a period's rows, for the Action and the people of a correction Task
            Rules + "Recalculation.RecalculationService.ReadTasksAsync",
            Rules + "Recalculation.RollbackService.HeldChangesOfRunAsync",
            Rules + "Sweeps.Miss.MissQuery..cctor",
            Rules + "Sweeps.RenewalCheck.RenewalTaskSealCheck..cctor", // task 405l: the columns the renewal check reads a Task with
            Rules + "Sweeps.Reminder.ReminderQuery..cctor", // task 412: read as the miss sweep's rows
        ],
        [ReadLists[2]] =
        [
            Rules + "Evaluation.EvaluateActionJobHandler.ClaimsEngineReadColumns",
            Rules + "Recalculation.RecalculationService.TaskEngineRightAsync",
        ],
        [ReadLists[3]] = [],
        [ReadLists[4]] =
        [
            Rules + "Evaluation.Ip.IpActionEntry..cctor",
            Rules + "Evaluation.Ip.IpActionEntry.CheckBaseDateAsync",
        ],
    };

    /// <summary>One thing a source method names or uses: a string, a method or a field.</summary>
    internal sealed record Use(string Method, string? Text, string? Member);

    // ── 1. Who names a stamp ──

    private static IReadOnlyList<string> NamersWithoutAsking(IReadOnlyList<Use> uses)
    {
        var asks = uses.Where(u => u.Member is { } m && Checks.Contains(m)).Select(u => u.Method).ToHashSet(StringComparer.Ordinal);
        return uses.Where(Names).Select(u => u.Method).Where(m => !asks.Contains(m)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    private static bool Names(Use use) =>
        use.Text is { } text
            ? EngineRowSeal.SealedColumns.Append(EngineEventColumns.EngineSeal).Any(column =>
                HoldsColumn(text, column) && (!SharedColumns.Contains(column) || !IsOtherFeature(use.Method)))
            : OlderQuestions.Contains(use.Member);

    /// <summary>The types of the library <c>Spaarke.Rules.Data</c> that are about events: <c>RulesEventColumns</c>, <c>RulesEventRow</c> and <c>RulesEventPageReader</c> (task 414c).</summary>
    private const string LibraryEventTypes = RulesDataLibrary.Name + ".RulesEvent";

    /// <summary>Code of the BFF outside the rules engine's namespace, or of the library <c>Spaarke.Rules.Data</c> but for its types about events: its other tables are not the engine's.</summary>
    private static bool IsOtherFeature(string method) =>
        (method.StartsWith(Bff, StringComparison.Ordinal) && !method.StartsWith(Rules, StringComparison.Ordinal))
        || (method.StartsWith(RulesDataLibrary.Name + ".", StringComparison.Ordinal) && !method.StartsWith(LibraryEventTypes, StringComparison.Ordinal));

    [Fact(DisplayName = "405h controls: in the library Spaarke.Rules.Data a column only the engine uses fires; one that other tables have too does not, as in a BFF feature")]
    public void TheLibrary_IsHeldToTheEnginesOwnColumns()
    {
        static IReadOnlyList<string> Of(string method, string column) => NamersWithoutAsking([new Use(method, column, null)]);
        const string InLibrary = RulesDataLibrary.Name + ".NewReader.ReadAsync";

        Assert.All(EngineRowSeal.SealedColumns.Append(EngineEventColumns.EngineSeal).Except(SharedColumns), column => Assert.Equal([InLibrary], Of(InLibrary, column)));
        Assert.All(SharedColumns, column =>
        {
            Assert.Empty(Of(InLibrary, column));
            Assert.Empty(Of(Bff + "Services.Ip.NewReader.ReadAsync", column));
            Assert.Single(Of(Rules + "NewReader.ReadAsync", column));
            Assert.Single(Of(LibraryEventTypes + "NewReader.ReadAsync", column));
        });
    }

    [Fact(DisplayName = "414c: in the library Spaarke.Rules.Data only its types about events, and the list a run proves, name the table the shared columns are sealed on")]
    public void TheLibrary_NamesTheEventTable_InItsEventTypesOnly()
    {
        var naming = BffUses.Value
            .Where(u => u.Method.StartsWith(RulesDataLibrary.Name + ".", StringComparison.Ordinal) && u.Text is { } text && HoldsColumn(text, EngineEventColumns.Table))
            .Select(u => u.Method).Distinct().ToList();

        Assert.Contains(naming, m => m.StartsWith(LibraryEventTypes, StringComparison.Ordinal));
        Assert.All(naming, m => Assert.True(
            m.StartsWith(LibraryEventTypes, StringComparison.Ordinal) || m.StartsWith($"{RulesDataLibrary.Name}.{nameof(IpFactReadList)}.", StringComparison.Ordinal),
            m + " names sprk_event. The shared columns (SharedColumns) are looked for in the types RulesEvent* only (IsOtherFeature); a new one needs a review by uac-r2."));
    }

    /// <summary>The column as a name of its own: alone, as a bind, or inside a query's text; in any case.</summary>
    private static bool HoldsColumn(string text, string column) =>
        text.Contains(column, StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(text, $@"(?<![A-Za-z0-9_]){Regex.Escape(column)}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // ── The scan ──

    /// <summary>
    /// Every string, method and field the bodies of <paramref name="types"/> use, by source method: a lambda, a local function and an async body count as
    /// the method they are written in.
    /// </summary>
    internal static IReadOnlyList<Use> UsesIn(IEnumerable<Type> types)
    {
        var list = types.ToList();
        var uses = new HashSet<Use>();
        foreach (var (caller, method, value) in IlCallScan.StringLoads(list))
            uses.Add(new Use(SourceName(caller, method), value, null));
        foreach (var (caller, method, target) in IlCallScan.MethodReferences(list).Where(r => !(r.Target.IsConstructor && r.Target.DeclaringType!.Name.StartsWith('<'))))
            uses.Add(new Use(SourceName(caller, method), null, MemberName(target)));
        foreach (var type in list)
        {
            foreach (var method in IlCallScan.DeclaredBodies(type))
            {
                foreach (var instruction in IlCallScan.Instructions(method).Where(i => i.OpCode.OperandType == OperandType.InlineField))
                {
                    if (IlCallScan.Resolve(method, instruction.Operand, (module, token, ta, ma) => module.ResolveField(token, ta, ma)) is { } field)
                        uses.Add(new Use(SourceName(type, method), null, OwnerName(field.DeclaringType!) + "." + field.Name));
                }
            }
        }

        return uses.Where(u => u.Member != u.Method).ToList();
    }

    private static string MemberName(MethodBase target)
    {
        var name = target.IsSpecialName && target.Name.StartsWith("get_", StringComparison.Ordinal) ? target.Name[4..] : target.Name;
        return OwnerName(target.DeclaringType ?? typeof(object)) + "." + name;
    }

    /// <summary>The source type and method a body belongs to. A property's getter has the property's name.</summary>
    private static string SourceName(Type type, MethodBase method)
    {
        var name = MemberName(method);
        var generated = Regex.Match(method.Name, @"^<([\w.]+)>");
        if (generated.Success)
            return OwnerName(type) + "." + generated.Groups[1].Value;
        for (var t = type; t is not null; t = t.DeclaringType)
        {
            if (Regex.Match(t.Name, @"^<([\w.]+)>") is { Success: true } machine)
                return OwnerName(type) + "." + machine.Groups[1].Value;
        }

        return name;
    }

    /// <summary>The nearest type a person wrote.</summary>
    private static string OwnerName(Type type)
    {
        while (type.DeclaringType is { } outer && type.Name.StartsWith('<'))
            type = outer;
        if (type.IsConstructedGenericType)
            type = type.GetGenericTypeDefinition();
        return (type.FullName ?? type.Name).Replace('+', '.');
    }

    [Fact(DisplayName = "405h: every BFF method that names a sealed column asks the check, or is listed with why it need not; no entry is stale")]
    public void EveryMethodThatNamesAStamp_AsksTheCheck()
    {
        var namers = NamersWithoutAsking(BffUses.Value);

        var unlisted = namers.Where(m => !NamesWithoutAsking.ContainsKey(m)).ToArray();
        Assert.True(unlisted.Length == 0,
            "These methods name a sealed column of an engine row and do not ask EngineRowSeal.Verify. Verify the row and work on the VerifiedEngineRow, or, when the " +
            "method only shows, refuses, narrows or declares, list it in NamesWithoutAsking with the reason:\n" + string.Join("\n", unlisted));

        var stale = NamesWithoutAsking.Keys.Except(namers, StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Listed, but no longer naming a sealed column without the check (renamed, or fixed? remove the entry):\n" + string.Join("\n", stale));

        // Armed: each method taken for the check does ask it.
        foreach (var check in Checks.Skip(1))
            Assert.Contains(BffUses.Value, u => u.Method == check && u.Member is { } m && Checks.Contains(m));
    }

    [Fact(DisplayName = "405h controls: a reader that uses a stamp without the check fires, also when it asks an older question first or names the column in a query or a bind; one that asks the check, or names another column, does not")]
    public void WhoNamesAStamp_MustFireAndMustNotFire()
    {
        var fired = NamersWithoutAsking(UsesIn(IlCallScan.WithNested(typeof(SealedStampProbes))));

        Assert.Equal(
            new[]
            {
                nameof(SealedStampProbes.AsksAnOlderQuestionOnly), nameof(SealedStampProbes.BindsASourceAction), nameof(SealedStampProbes.FiltersInFetchXml),
                nameof(SealedStampProbes.ReadsInALambda), nameof(SealedStampProbes.ReadsLater), nameof(SealedStampProbes.ReadsTheEngineRight),
            }.Order(StringComparer.Ordinal),
            fired.Select(m => m.Split('.')[^1]));
    }

    [Fact(DisplayName = "405h controls: a stale entry of either list is reported")]
    public void AStaleEntry_IsReported()
    {
        var uses = UsesIn(IlCallScan.WithNested(typeof(SealedStampProbes)));
        Assert.NotEmpty(NamesWithoutAsking.Keys.Except(NamersWithoutAsking(uses), StringComparer.Ordinal));
        Assert.Contains(SealUserProblems(uses, SealUsers), p => p.Contains("no longer uses", StringComparison.Ordinal));
    }

    // ── 2. Who uses the seal ──

    [Fact(DisplayName = "405h: only the listed methods compute, write, select or look at the seal, or use a shared list of sealed columns; no entry is stale")]
    public void OnlyTheListedMethods_UseTheSeal()
    {
        var problems = SealUserProblems(BffUses.Value, SealUsers);

        Assert.True(problems.Count == 0,
            "The seal is computed by the creator in its create and by the writer in its conditional write, and selected only for the check:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "405h controls: a seal computed, written, resealed or selected elsewhere, a verified row made elsewhere, and a stamp taken through a shared list fire; reading a verified row does not")]
    public void WhoUsesTheSeal_MustFireAndMustNotFire()
    {
        var problems = SealUserProblems(UsesIn(IlCallScan.WithNested(typeof(SealUseProbes))), SealUsers)
            .Where(p => p.Contains(nameof(SealUseProbes), StringComparison.Ordinal)).ToArray();

        foreach (var (probe, target) in new[]
                 {
                     (nameof(SealUseProbes.ComputesOne), "EventSeal.Compute"), (nameof(SealUseProbes.WritesOne), EngineEventColumns.EngineSeal),
                     (nameof(SealUseProbes.Reseals), "EngineRowSeal.Reseal"), (nameof(SealUseProbes.SealsACreate), "EngineRowSeal.ForCreate"),
                     (nameof(SealUseProbes.TakesAStampThroughTheList), "EngineRowSeal.SealedColumns"), (nameof(SealUseProbes.SelectsIt), "EngineRowSeal.With"),
                     (nameof(SealUseProbes.SelectsTheCreator), "EngineTaskRow.CreatorColumns"),
                     (nameof(SealUseProbes.AsksAboutADeletedSource), PeriodQuestion),
                     (nameof(SealUseProbes.AsksTheWiderQuestion), WiderQuestion),
                     (nameof(SealUseProbes.TakesTheRunsRight), "EvaluateActionJobHandler.ActionRightInRunAsync"),
                     (nameof(SealUseProbes.KeepsAnId), "EngineEventCreate.set_KeepsSourceActionId"),
                     (nameof(SealUseProbes.AddsAnId), "FieldProvenanceEntry.set_SourceAction"),
                     (nameof(SealUseProbes.ReadsTheId), "FieldProvenanceEntry.SourceAction"),
                     (nameof(SealUseProbes.ReadsTheCandidate), "FieldProvenance.SourceActionIdOf"),
                 })
            Assert.Contains(problems, p => p.Contains("." + probe + " uses ", StringComparison.Ordinal) && p.Contains(target, StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains(nameof(SealUseProbes.ReadsAVerifiedRow), StringComparison.Ordinal)
                                             || p.Contains(nameof(SealUseProbes.TakesTheRightAsAlways), StringComparison.Ordinal)
                                             || p.Contains(nameof(SealUseProbes.NamesACloser), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "405h: the answer \"verified, source deleted\" is made only by its question, and is no verified row: private constructor, sealed, nothing that gives one")]
    public void ASourceDeletedAnswer_IsMadeOnlyByItsQuestion_AndIsNoVerifiedRow()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        Assert.True(Assert.Single(typeof(SourceDeletedAction).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)).IsPrivate);
        Assert.True(typeof(SourceDeletedAction).IsSealed);
        Assert.Equal(typeof(object), typeof(SourceDeletedAction).BaseType);
        Assert.DoesNotContain(typeof(SourceDeletedAction).GetProperties(all), p => p.CanWrite || p.PropertyType == typeof(VerifiedEngineRow));
        Assert.DoesNotContain(typeof(SourceDeletedAction).GetMethods(all), m => m.ReturnType == typeof(VerifiedEngineRow) || m.ReturnType == typeof(EngineSealVerdict));
    }

    [Theory(DisplayName = "405h must-not-call: the right of an Action as every other reader takes it, and the path of a Task whose date passed, never lead to that question")]
    [InlineData("Execution.Outcomes.Events.CompletionActionEnqueuer.RecordMissAsync")]
    [InlineData("Execution.Outcomes.Events.CompletionActionEnqueuer.ConfirmedRightOfAsync")]
    [InlineData("Evaluation.EvaluateActionJobHandler.ActionRightOfAsync")]
    [InlineData("Execution.Outcomes.Events.UndoService.DecideAsync")]
    public void NoOtherPath_LeadsToTheQuestion(string method)
    {
        Assert.Contains(BffUses.Value, u => u.Method == Rules + method);
        Assert.DoesNotContain(Question, CalledFrom(BffUses.Value, Rules + method));
    }

    [Fact(DisplayName = "405h controls: the question is found through the calls in between, in the BFF and in a probe; the path of a Task whose date passed does take the right of its Action")]
    public void ThePathsToTheQuestion_AreFound()
    {
        Assert.Contains(Question, CalledFrom(BffUses.Value, Rules + "Execution.Outcomes.Ip.IpRenewalCompletionIntake.RaiseAsync"));
        Assert.Contains(Question, CalledFrom(BffUses.Value, Rules + "Closures.ClosureRight.CheckAsync"));

        // Which question each of the three leads to: the wider one from a close or confirm, and from nothing else.
        foreach (var (method, asks, not) in new[]
                 {
                     ("Closures.ClosureRight.CheckAsync", WiderQuestion, PeriodQuestion),
                     ("Execution.Outcomes.Ip.IpRenewalCompletionIntake.RaiseAsync", PeriodQuestion, WiderQuestion),
                     ("Evaluation.EvaluateActionJobHandler.RunAsync", PeriodQuestion, WiderQuestion),
                     ("Evaluation.RenewalInputsReader.ReadAsAsync", PeriodQuestion, WiderQuestion),
                 })
        {
            var led = CalledFrom(BffUses.Value, Rules + method);
            Assert.Contains(asks, led);
            Assert.DoesNotContain(not, led);
        }

        var probes = UsesIn(IlCallScan.WithNested(typeof(SealUseProbes)));
        Assert.Contains(PeriodQuestion, CalledFrom(probes, typeof(SealUseProbes).FullName + "." + nameof(SealUseProbes.AsksThroughAnother)));
        Assert.DoesNotContain(CalledFrom(probes, typeof(SealUseProbes).FullName + "." + nameof(SealUseProbes.TakesTheRightAsAlways)),
            member => member is PeriodQuestion or WiderQuestion);
        Assert.Contains(Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.ConfirmedRightOfAsync",
            CalledFrom(BffUses.Value, Rules + "Execution.Outcomes.Events.CompletionActionEnqueuer.RecordMissAsync"));
    }

    /// <summary>The one proof both questions ask.</summary>
    private const string Question = Rules + "Execution.SourceDeletedAction.ProveAsync";

    /// <summary>The question about a renewal period's completion Action.</summary>
    private const string PeriodQuestion = Rules + "Execution.SourceDeletedAction.AskOfPeriodActionAsync";

    /// <summary>The question about any completion Action, for the right check of a close or confirm, and for the secure check of an Action.</summary>
    private const string WiderQuestion = Rules + "Execution.SourceDeletedAction.AskToCompareRightsAsync";

    /// <summary>Every member <paramref name="method"/> uses, directly or through the methods it calls. A call through an interface or a delegate ends there.</summary>
    private static HashSet<string> CalledFrom(IReadOnlyList<Use> uses, string method)
    {
        var next = uses.Where(u => u.Member is not null).ToLookup(u => u.Method, u => u.Member!, StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var open = new Stack<string>([method]);
        while (open.TryPop(out var current))
        {
            foreach (var member in next[current].Where(found.Add))
                open.Push(member);
        }

        return found;
    }

    [Fact(DisplayName = "405h: a verified row is made only by the check: its one constructor is private and it has no other way in")]
    public void AVerifiedRow_IsMadeOnlyByTheCheck()
    {
        var constructors = typeof(VerifiedEngineRow).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.True(Assert.Single(constructors).IsPrivate);
        Assert.True(typeof(VerifiedEngineRow).IsSealed);
        Assert.DoesNotContain(typeof(VerifiedEngineRow).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance), p => p.CanWrite);
    }

    private static IReadOnlyList<string> SealUserProblems(IReadOnlyList<Use> uses, IReadOnlyDictionary<string, string[]> listed)
    {
        var problems = new List<string>();
        foreach (var (target, users) in listed)
        {
            var found = uses.Where(u => target == EngineEventColumns.EngineSeal ? u.Text is { } text && HoldsColumn(text, target) : u.Member == target)
                .Select(u => u.Method).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(found.Except(users, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(m => $"{m} uses {target}"));
            problems.AddRange(users.Except(found, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(m => $"{m} is listed for {target} and no longer uses it"));
        }

        return problems;
    }

    // ── 3. Who selects it ──

    [Fact(DisplayName = "405h: no class that reads as the signed-in person names the seal or takes a list a row is checked with")]
    public void NoReadAsThePerson_SelectsTheSeal()
    {
        var problems = PersonReadProblems(BffUses.Value);
        Assert.True(problems.Count == 0, "Only the application can read the seal; a read as the person never asks for it:\n" + string.Join("\n", problems));

        // Armed: the two readers of engine rows as the person are among the classes looked at.
        var classes = ClassesReadingAsThePerson(BffUses.Value);
        Assert.Contains(Rules + "Provenance.ReportByVersionService", classes);
        Assert.Contains(Rules + "Timeline.ActualEventReader", classes);
    }

    [Fact(DisplayName = "405h controls: a read as the person that names the seal, or takes a list that holds it, fires; one that names a stamp to show it does not")]
    public void WhoSelectsTheSeal_MustFireAndMustNotFire()
    {
        Assert.Single(PersonReadProblems(UsesIn(IlCallScan.WithNested(typeof(PersonReadNamesTheSealProbe)))));
        Assert.Single(PersonReadProblems(UsesIn(IlCallScan.WithNested(typeof(PersonReadTakesTheListProbe)))));
        Assert.Single(PersonReadProblems(UsesIn(IlCallScan.WithNested(typeof(PersonReadTakesTheWriterListProbe)))));
        Assert.Empty(PersonReadProblems(UsesIn(IlCallScan.WithNested(typeof(PersonReadShowsAStampProbe)))));
        Assert.Contains(typeof(PersonReadShowsAStampProbe).FullName!, ClassesReadingAsThePerson(UsesIn(IlCallScan.WithNested(typeof(PersonReadShowsAStampProbe)))));
    }

    private static readonly string PersonClient = typeof(IDataverseUserClient).FullName + ".";

    private static string ClassOf(Use use) => use.Method.EndsWith("..cctor", StringComparison.Ordinal) || use.Method.EndsWith("..ctor", StringComparison.Ordinal)
        ? use.Method[..use.Method.LastIndexOf("..", StringComparison.Ordinal)]
        : use.Method[..use.Method.LastIndexOf('.')];

    private static HashSet<string> ClassesReadingAsThePerson(IReadOnlyList<Use> uses) =>
        uses.Where(u => u.Member?.StartsWith(PersonClient, StringComparison.Ordinal) == true).Select(ClassOf).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The whole class for the column's name and the lists a row is read with; the method for the writer lists, which a class that writes as the person also
    /// uses to refuse a payload.
    /// </summary>
    private static List<string> PersonReadProblems(IReadOnlyList<Use> uses)
    {
        var classes = ClassesReadingAsThePerson(uses);
        var methods = uses.Where(u => u.Member?.StartsWith(PersonClient, StringComparison.Ordinal) == true).Select(u => u.Method).ToHashSet(StringComparer.Ordinal);
        return uses
            .Where(u => classes.Contains(ClassOf(u)) && (u.Text is { } text ? HoldsColumn(text, EngineEventColumns.EngineSeal) : ReadLists.Contains(u.Member))
                        || methods.Contains(u.Method) && WriterLists.Contains(u.Member))
            .Select(u => $"{u.Method} takes {u.Text ?? u.Member}")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }
}

// Compiled control fixtures for EngineRowSealGuardTests. Never run; only their IL is read.

/// <summary>Readers of an engine row's stamps.</summary>
internal static class SealedStampProbes
{
    /// <summary>MUST FIRE: uses the right as it is stored.</summary>
    internal static Guid? ReadsTheEngineRight(Entity row) => row.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight)?.Id;

    /// <summary>MUST FIRE: decides trust on the origin and the stamps alone.</summary>
    internal static bool AsksAnOlderQuestionOnly(Entity row, Guid app) => EngineEventColumns.IsEngineStamped(row) && EngineTaskRow.IsAppCreated(row, app);

    /// <summary>MUST FIRE: the read is in a lambda.</summary>
    internal static Func<Entity, string?> ReadsInALambda() => row => row.GetAttributeValue<string>(EngineEventColumns.IntentKey);

    /// <summary>MUST FIRE: the read is in an async body.</summary>
    internal static async Task<string?> ReadsLater(Task<Entity> row) => (await row.ConfigureAwait(false)).GetAttributeValue<string>(EngineEventColumns.MemberKey);

    /// <summary>MUST FIRE: names a stamp inside a query's text.</summary>
    internal static string FiltersInFetchXml(string block) => "<condition attribute='sprk_blockid' operator='eq' value='" + block + "'/>";

    /// <summary>MUST FIRE: names a stamp as a bind, in another case.</summary>
    internal static string BindsASourceAction() => "sprk_SourceAction@odata.bind";

    /// <summary>MUST NOT FIRE: asks the check in the same method.</summary>
    internal static string? AsksTheCheck(Entity row, Guid app) =>
        EngineRowSeal.Verify(row, app).Verified is null ? null : row.GetAttributeValue<string>(EngineEventColumns.RuleKey);

    /// <summary>MUST NOT FIRE: a column whose name only begins like a stamp's, and one the seal does not cover.</summary>
    internal static string[] NamesOtherColumns() => ["sprk_rulekeyset", "my_sprk_rulekey", "sprk_runid"];
}

/// <summary>Uses of the seal outside the creator, the writer, the lock and the check.</summary>
internal static class SealUseProbes
{
    /// <summary>MUST FIRE.</summary>
    internal static string ComputesOne(EventSealValues values) => EventSeal.Compute(values);

    /// <summary>MUST FIRE: a write of the column by name.</summary>
    internal static void WritesOne(Entity row, string seal) => row[EngineEventColumns.EngineSeal] = seal;

    /// <summary>MUST FIRE: the right method, called by another class.</summary>
    internal static string Reseals(VerifiedEngineRow row, IReadOnlyDictionary<string, object> writes) => EngineRowSeal.Reseal(row, writes);

    /// <summary>MUST FIRE.</summary>
    internal static string? SealsACreate(Guid id, IReadOnlyDictionary<string, object?> body) => EngineRowSeal.ForCreate(id, body);

    /// <summary>MUST FIRE: a stamp read without naming its column.</summary>
    internal static object? TakesAStampThroughTheList(Entity row) => row[EngineRowSeal.SealedColumns[6]];

    /// <summary>MUST FIRE: a new read that selects it.</summary>
    internal static string[] SelectsIt() => EngineRowSeal.With("sprk_duedate");

    /// <summary>MUST FIRE: a read that selects who made the row and not the seal.</summary>
    internal static string[] SelectsTheCreator() => EngineTaskRow.CreatorColumns;

    /// <summary>MUST FIRE: another reader that asks for the answer "verified, source deleted".</summary>
    internal static async Task<bool> AsksAboutADeletedSource(IGenericEntityService entities, Entity row, CancellationToken ct) =>
        (await SourceDeletedAction.AskOfPeriodActionAsync(entities, row, ct)).Action is not null;

    /// <summary>MUST FIRE: another reader that asks it of any completion Action.</summary>
    internal static async Task<bool> AsksTheWiderQuestion(IGenericEntityService entities, Entity row, CancellationToken ct) =>
        (await SourceDeletedAction.AskToCompareRightsAsync(entities, row, ct)).Action is not null;

    /// <summary>Leads to that question through another method.</summary>
    internal static Task<bool> AsksThroughAnother(IGenericEntityService entities, Entity row, CancellationToken ct) => AsksAboutADeletedSource(entities, row, ct);

    /// <summary>MUST FIRE: a second reader that takes the right the run takes.</summary>
    internal static Task<EvaluateActionJobHandler.RunActionRight> TakesTheRunsRight(IGenericEntityService entities, Entity row, Guid right, CancellationToken ct) =>
        EvaluateActionJobHandler.ActionRightInRunAsync(entities, row, right, ct);

    /// <summary>MUST FIRE: another create that keeps its source Action's id.</summary>
    internal static EngineEventCreate KeepsAnId(EngineEventCreate create) => create with { KeepsSourceActionId = true };

    /// <summary>MUST FIRE: a later write that adds the id.</summary>
    internal static FieldProvenanceEntry AddsAnId(FieldProvenanceEntry entry, string id) => entry with { SourceAction = id };

    /// <summary>MUST FIRE: a reader of the provenance that looks at the id.</summary>
    internal static string? ReadsTheId(FieldProvenanceEntry entry) => entry.SourceAction;

    /// <summary>MUST FIRE.</summary>
    internal static Guid? ReadsTheCandidate(string? stored) => FieldProvenance.SourceActionIdOf(stored);

    /// <summary>MUST NOT FIRE.</summary>
    internal static string? ReadsAVerifiedRow(VerifiedEngineRow row) => row.MemberKey;

    /// <summary>MUST NOT FIRE: the right as every other reader takes it.</summary>
    internal static Task<EvaluateActionJobHandler.ActionRight> TakesTheRightAsAlways(IGenericEntityService entities, Entity row, CancellationToken ct) =>
        EvaluateActionJobHandler.ActionRightOfAsync(entities, row, ct);

    /// <summary>MUST NOT FIRE: another member of an entry.</summary>
    internal static FieldProvenanceEntry NamesACloser(FieldProvenanceEntry entry, string person) => entry with { ClosedBy = person };
}

/// <summary>MUST FIRE: a read as the person that names the seal.</summary>
internal static class PersonReadNamesTheSealProbe
{
    internal static Task<DataverseUserResponse> Read(IDataverseUserClient user, CancellationToken ct) => user.GetAsync("sprk_events?$select=sprk_engineseal", ct);
}

/// <summary>MUST FIRE: a read as the person of the columns a row is checked with, selected in another member of the class.</summary>
internal static class PersonReadTakesTheListProbe
{
    private static readonly string Select = string.Join(',', EngineRowSeal.ReadColumns);

    internal static Task<DataverseUserResponse> Read(IDataverseUserClient user, CancellationToken ct) => user.GetAsync("sprk_events?$select=" + Select, ct);
}

/// <summary>MUST FIRE: a read as the person of the columns only the engine writes.</summary>
internal static class PersonReadTakesTheWriterListProbe
{
    internal static Task<DataverseUserResponse> Read(IDataverseUserClient user, CancellationToken ct) =>
        user.GetAsync("sprk_events?$select=" + string.Join(',', EngineEventColumns.WriterOnly), ct);
}

/// <summary>MUST NOT FIRE: a read as the person that shows a stamp and never the seal.</summary>
internal static class PersonReadShowsAStampProbe
{
    internal static Task<DataverseUserResponse> Read(IDataverseUserClient user, CancellationToken ct) => user.GetAsync("sprk_events?$select=sprk_rulekey", ct);
}
