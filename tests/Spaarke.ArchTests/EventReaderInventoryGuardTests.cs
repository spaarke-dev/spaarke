using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: a docket candidate is an <c>sprk_event</c> of the type <c>SYS.DOCKET_CANDIDATE</c>. This is the list of every server file
/// that names the table, with what it does with a row of that type. The default is that it leaves the row out.
/// </summary>
/// <remarks>
/// <para>A new file that names the table fails until it is listed. Before you list it: does it read more than one row, and can a candidate be one of
/// them? A candidate is filed under its IP right and that right's family only; it has no due date, person, member, block, rule stamp or source Action. If it
/// can, leave the type out in the query (<see cref="EventReading.LeavesTheTypeOut"/>).</para>
/// <para>A listed file is listed with the number of its lines that name the table, so one more query in it fails too: decide the same for that query, then
/// change the number.</para>
/// <para>Enforced by: this source scan (CI and the Stop hook). It sees the table by its literal names, by the constants of <c>Names</c> and by a constant of the
/// same file; dashboards, views and client code are outside it.</para>
/// </remarks>
public sealed class EventReaderInventoryGuardTests
{
    /// <summary>What a file does with a row of the candidate type.</summary>
    internal enum EventReading
    {
        /// <summary>It names the table (a map, a filing, a write) and lists no events.</summary>
        NamesOnly,

        /// <summary>It reads the row it is given the id of.</summary>
        OneById,

        /// <summary>Its query leaves the type out by its code.</summary>
        LeavesTheTypeOut,

        /// <summary>Its query asks for something a candidate never has.</summary>
        OwnCondition,

        /// <summary>It uses a row only after the engine row check or the rule's stamps, which a candidate does not pass.</summary>
        EngineCheck,

        /// <summary>A policy's own conditions decide.</summary>
        RulePredicate,

        /// <summary>The candidate store.</summary>
        CandidateStore,
    }

    /// <summary>
    /// Path under <c>src/server/</c>, what it does with the type, how many of its lines name the table (<see cref="LinesNamingTheTable"/>), and with which rows.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (EventReading Reading, int Lines, string Rows)> Readers = new Dictionary<string, (EventReading, int, string)>(StringComparer.Ordinal)
    {
        ["shared/Spaarke.Rules.Data/IpFactReadList.cs"] = (EventReading.NamesOnly, 1, "the tables and columns a run proves it may read"),
        ["shared/Spaarke.Rules.Data/RulesEventColumns.cs"] = (EventReading.NamesOnly, 2, "declares the table's name and the lookups that file an event"),
        ["shared/Spaarke.Rules.Data/RulesEventPageReader.cs"] = (EventReading.LeavesTheTypeOut, 5, "the Actions and Tasks about a page of rights, without the type; what an Action caused, which a candidate never is; and events by their ids"),
        ["api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs"] = (EventReading.NamesOnly, 3, "the child tables and their filing"),
        ["api/Sprk.Bff.Api/Api/DocumentPutEmailRefile.cs"] = (EventReading.NamesOnly, 1, "a document's link to an event"),
        ["api/Sprk.Bff.Api/Api/Events/EventDueAssigneeWrite.cs"] = (EventReading.NamesOnly, 3, "the entity set of an update"),
        ["api/Sprk.Bff.Api/Api/Events/EventEndpoints.cs"] = (EventReading.NamesOnly, 2, "the table of a re-filing"),
        ["api/Sprk.Bff.Api/Api/ExternalAccess/WorkforceRoleCeilingGate.cs"] = (EventReading.NamesOnly, 10, "the table a role ceiling is asked for"),
        ["api/Sprk.Bff.Api/Api/Filters/EntityAccessFilter.cs"] = (EventReading.NamesOnly, 2, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Api/Rules/RulesClosuresEndpoints.cs"] = (EventReading.NamesOnly, 6, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Api/Rules/RulesFieldOutcomesEndpoints.cs"] = (EventReading.NamesOnly, 3, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Api/Rules/RulesInteractiveEndpoints.cs"] = (EventReading.NamesOnly, 2, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Api/Rules/RulesProvenanceEndpoints.cs"] = (EventReading.NamesOnly, 2, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Api/Rules/RulesReminderSweepEndpoints.cs"] = (EventReading.NamesOnly, 4, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Infrastructure/Dataverse/RecordContainerResolver.cs"] = (EventReading.NamesOnly, 7, "the storage lineage of a record"),
        ["api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalDataService.cs"] = (EventReading.LeavesTheTypeOut, 17, "the lists by project, matter or work assignment, and the one event by its id; its status read is by id"),
        ["api/Sprk.Bff.Api/Services/Access/ExternalTeamShareSynchronizer.cs"] = (EventReading.NamesOnly, 1, "the tables a share reaches"),
        ["api/Sprk.Bff.Api/Services/Access/SecureChildLineage.cs"] = (EventReading.NamesOnly, 9, "the lineage of a secure record's children, for ownership"),
        ["api/Sprk.Bff.Api/Services/Access/SecureRootInheritance.cs"] = (EventReading.NamesOnly, 1, "the lineage of a secure root"),
        ["api/Sprk.Bff.Api/Services/Ai/Membership/MembershipReconciliationOptions.cs"] = (EventReading.NamesOnly, 1, "the tables membership covers, by the people on a row; a candidate names nobody"),
        ["api/Sprk.Bff.Api/Services/Ai/Narrators/DailyBriefingCollector.cs"] = (EventReading.OwnCondition, 5, "the plain task type, or flagged events of a person; a candidate has another type, no flag and no person"),
        ["api/Sprk.Bff.Api/Services/Ai/Nodes/ActionCore/TaskActionCore.cs"] = (EventReading.NamesOnly, 4, "the table of a new task, and of the stamp step for that one row after its create"),
        ["api/Sprk.Bff.Api/Services/Ai/PublicContracts/CommunicationClassificationAi.cs"] = (EventReading.NamesOnly, 1, "a value of a prompt's schema"),
        ["api/Sprk.Bff.Api/Services/Ai/Sessions/SessionTabContentRules.cs"] = (EventReading.NamesOnly, 1, "an allowed value of a tab's record type"),
        ["api/Sprk.Bff.Api/Services/Ai/Workflows/MatterSummaryWorkflow.cs"] = (EventReading.LeavesTheTypeOut, 2, "a matter's latest events"),
        ["api/Sprk.Bff.Api/Services/Communication/CommunicationCreateTaskApplyService.cs"] = (EventReading.NamesOnly, 5, "the table of a new task"),
        ["api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs"] = (EventReading.NamesOnly, 1, "a communication's link to an event"),
        ["api/Sprk.Bff.Api/Services/Communication/EmailUploadCaptureService.cs"] = (EventReading.NamesOnly, 1, "a name map"),
        ["api/Sprk.Bff.Api/Services/Communication/Engine/RegardingFieldMap.cs"] = (EventReading.NamesOnly, 1, "a name map"),
        ["api/Sprk.Bff.Api/Services/Communication/RegardingNameFields.cs"] = (EventReading.NamesOnly, 1, "a name map"),
        ["api/Sprk.Bff.Api/Services/Dataverse/AssignedToDefaults.cs"] = (EventReading.NamesOnly, 1, "the tables with an assignee default"),
        ["api/Sprk.Bff.Api/Services/Dataverse/DocumentIndexParentResolver.cs"] = (EventReading.NamesOnly, 1, "a document's parent"),
        ["api/Sprk.Bff.Api/Services/Dataverse/OwnedChildWrite.cs"] = (EventReading.NamesOnly, 2, "the tables of an owned write"),
        ["api/Sprk.Bff.Api/Services/Dataverse/ParentLineage.cs"] = (EventReading.NamesOnly, 1, "the lineage tables"),
        ["api/Sprk.Bff.Api/Services/Dataverse/RecordCreatorPerson.cs"] = (EventReading.NamesOnly, 1, "the tables with a creator person"),
        ["api/Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs"] = (EventReading.NamesOnly, 14, "the record family's edges, for ownership"),
        ["api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs"] = (EventReading.NamesOnly, 1, "a document's link to an event"),
        ["api/Sprk.Bff.Api/Services/Events/EventsCapability.cs"] = (EventReading.OneById, 5, "the event a person opens or changes, after their access is checked"),
        ["api/Sprk.Bff.Api/Services/Ip/Engine/IpCreatingActionWriter.cs"] = (EventReading.NamesOnly, 6, "the table of IP's creating Action, and of the stamp step for that one row after its create"),
        ["api/Sprk.Bff.Api/Services/Ip/IpRenewalByHand.cs"] = (EventReading.NamesOnly, 1, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Services/Ontology/OntologyAdminAuthoringService.cs"] = (EventReading.NamesOnly, 1, "a choice value"),
        ["api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.EngineRoute.cs"] = (EventReading.OwnCondition, 5, "whether a row holds an intent key; a candidate's key starts with its own prefix"),
        ["api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.cs"] = (EventReading.NamesOnly, 1, "the tables a new row is indexed for"),
        ["api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs"] = (EventReading.NamesOnly, 1, "the table's create rules"),
        ["api/Sprk.Bff.Api/Services/Rules/Closures/ClosureRightSource.cs"] = (EventReading.OneById, 2, "the source Action of a closed Task"),
        ["api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.Confirm.cs"] = (EventReading.EngineCheck, 3, "the item a person confirms: it needs the rule's stamps"),
        ["api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.cs"] = (EventReading.EngineCheck, 3, "the Tasks of a block: they need the rule's stamps"),
        ["api/Sprk.Bff.Api/Services/Rules/Connectors/ConnectorPollService.cs"] = (EventReading.NamesOnly, 1, "the table of a new candidate row, whose Access Permission it asks for"),
        ["api/Sprk.Bff.Api/Services/Rules/Evaluation/ActionPlanEvaluator.cs"] = (EventReading.OneById, 1, "the Action of a run"),
        ["api/Sprk.Bff.Api/Services/Rules/Evaluation/EngineOpenBlockReader.cs"] = (EventReading.OwnCondition, 2, "rows of a block; a candidate has no block"),
        ["api/Sprk.Bff.Api/Services/Rules/Evaluation/EvaluateActionJobHandler.cs"] = (EventReading.OneById, 2, "the Action of a job, and the rows it is given the ids of, which count only after the engine row check"),
        ["api/Sprk.Bff.Api/Services/Rules/Evaluation/Ip/IpActionEntry.cs"] = (EventReading.OneById, 2, "the Action IP raises"),
        ["api/Sprk.Bff.Api/Services/Rules/Evaluation/LeftOutTaskVisibility.cs"] = (EventReading.OneById, 2, "the Action of a stored choice, as the caller: only whether the caller can read it"),
        ["api/Sprk.Bff.Api/Services/Rules/Evaluation/RunRecorder.cs"] = (EventReading.NamesOnly, 2, "the table of an Action"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Core/RenewalPeriodTaskGuard.cs"] = (EventReading.EngineCheck, 3, "a right's engine rows: a candidate is not a verified row and names no member"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Core/RenewalRightGuard.cs"] = (EventReading.OneById, 1, "a Task's row version"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Deletion/ActionDeletion.cs"] = (EventReading.EngineCheck, 2, "the Action a person deletes, by its id, and the rows made from it: a candidate names no source Action, and is no verified row when it is the one asked about"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventColumns.cs"] = (EventReading.NamesOnly, 1, "declares the table's name"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventCreator.cs"] = (EventReading.EngineCheck, 12, "the holder of an engine row's own key"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventRegardingLock.cs"] = (EventReading.OneById, 16, "the row an update names, and the rows made from an Action"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/EngineEventWriter.cs"] = (EventReading.EngineCheck, 17, "the row a write names"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/EngineRowSeal.cs"] = (EventReading.NamesOnly, 1, "the check itself; it names a candidate's kind"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateActionCheck.cs"] = (EventReading.CandidateStore, 6, "the candidate of a proven Action, by its id, checked by CandidateRow.Check: one, or those of a recalculation, whose Actions are read by id and claim first"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateActionRecorder.cs"] = (EventReading.OwnCondition, 4, "the rows at the ids or the claim of a candidate's Action, which a candidate has none of; whether a row exists, by its id"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateEventCreator.cs"] = (EventReading.CandidateStore, 1, "creates the row"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateRow.cs"] = (EventReading.CandidateStore, 1, "the column metadata: whether the payload is field-secured"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateRegisterCheck.Actions.cs"] = (EventReading.OwnCondition, 2, "the Actions of confirmed candidates, by their derived ids; a candidate has no such id"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Intake/CandidateRowReplacer.cs"] = (EventReading.CandidateStore, 2, "replaces its payload, state and band"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Intake/DataverseCandidateStore.cs"] = (EventReading.CandidateStore, 7, "reads candidates by type, key or id and checks each row; the look for another row at a key takes its id for the log and refuses the create"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/CompletionActionEnqueuer.cs"] = (EventReading.OwnCondition, 9, "rows made from an Action, and the completion Actions of closes by their keys; a candidate names none and has no such key"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/EngineTaskOrigin.cs"] = (EventReading.OneById, 2, "the source Action of a Task"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/RightNotice.cs"] = (EventReading.OwnCondition, 1, "a right's rows with the member key of a notice; a candidate has no member"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/UndoService.cs"] = (EventReading.EngineCheck, 2, "the completion Action and its rows"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Fields/AcceptHeldChange.cs"] = (EventReading.EngineCheck, 4, "the held change and its Task, by id"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Fields/UpdateFieldHandler.cs"] = (EventReading.EngineCheck, 4, "the Task a rule changes"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/EngineRenewalCloseInProgress.cs"] = (EventReading.EngineCheck, 2, "a right's engine rows: a candidate is not a verified row, and names no member and no source Action, so it is not taken for the period's Task"),
        ["api/Sprk.Bff.Api/Services/Rules/Closures/ClosedTaskQuery.cs"] = (EventReading.OwnCondition, 3, "task 405as: closed rows with a rule key, which a candidate has not; the same rows again, by id"),
        ["api/Sprk.Bff.Api/Services/Rules/Closures/TaskRowCloseSource.cs"] = (EventReading.NamesOnly, 2, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/EngineRenewalTaskConfirmation.cs"] = (EventReading.EngineCheck, 2, "the renewal Task, by id"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Ip/IpRenewalCompletionIntake.cs"] = (EventReading.LeavesTheTypeOut, 3, "a right's completion Actions that were kept, without the type; the other two ask for the members of a renewal period, and a candidate has no member"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Notify/EmailDraftHandler.cs"] = (EventReading.NamesOnly, 1, "a draft's link to its Task"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/RenewalTaskCloseGuard.cs"] = (EventReading.OneById, 8, "the Task an update completes"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/SourceDeletedAction.cs"] = (EventReading.OneById, 1, "whether an Action exists"),
        ["api/Sprk.Bff.Api/Services/Rules/Intake/Gate/FactResolverCandidateAccess.cs"] = (EventReading.OwnCondition, 3, "an Action by its type code, date and right, as the caller; a candidate's own type is another; and which of the Tasks it is given the ids of the caller can read"),
        ["api/Sprk.Bff.Api/Services/Rules/Interactive/InteractiveRulesService.cs"] = (EventReading.OneById, 1, "the Action a person asks about"),
        ["api/Sprk.Bff.Api/Services/Rules/Provenance/ProvenanceService.cs"] = (EventReading.OneById, 1, "the Task a person asks about: it needs the rule's stamps"),
        ["api/Sprk.Bff.Api/Services/Rules/Provenance/ReportByVersionService.cs"] = (EventReading.OwnCondition, 2, "rows with a rule key; a candidate has none"),
        ["api/Sprk.Bff.Api/Services/Rules/Recalculation/RecalculationCorrections.cs"] = (EventReading.EngineCheck, 2, "the Actions it is given the ids of"),
        ["api/Sprk.Bff.Api/Services/Rules/Recalculation/RecalculationJobHandler.cs"] = (EventReading.OwnCondition, 1, "rows with a source Action; a candidate names none"),
        ["api/Sprk.Bff.Api/Services/Rules/Recalculation/RecalculationService.cs"] = (EventReading.OwnCondition, 3, "rows made from an Action; a candidate names none"),
        ["api/Sprk.Bff.Api/Services/Rules/Recalculation/RollbackService.cs"] = (EventReading.OwnCondition, 1, "held changes made from an Action; a candidate names none"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Miss/MissNotifier.cs"] = (EventReading.NamesOnly, 1, "a notice's link to its Task"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Miss/MissQuery.cs"] = (EventReading.OwnCondition, 3, "rows with a rule key and a due date; a candidate has neither"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/Findings/RenewalFindingTasks.cs"] = (EventReading.OneById, 6, "the one Task of a right that lists its findings, by its computed id"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalCheckReader.cs"] = (EventReading.EngineCheck, 2, "rows with a rule key and a renewal member, which a candidate has not; the Tasks a run names, by id; Actions, whose ids alone are used; and the open rows with a rule key or a member key, neither of which a candidate has"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Reminder/ReminderNotifier.cs"] = (EventReading.NamesOnly, 1, "a notice's link to its Task"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Reminder/ReminderPlanner.cs"] = (EventReading.OwnCondition, 2, "rows with a rule key; a candidate has none"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Reminder/ReminderStore.cs"] = (EventReading.NamesOnly, 6, "a reminder's link to its Task"),
        ["api/Sprk.Bff.Api/Services/Rules/Timeline/ActualEventReader.cs"] = (EventReading.LeavesTheTypeOut, 5, "a right's timeline"),
        ["api/Sprk.Bff.Api/Services/Signals/Actions/DecisionActionExecutors.cs"] = (EventReading.NamesOnly, 12, "the subject a person acts on, by its id"),
        ["api/Sprk.Bff.Api/Services/Signals/AssignTaskNotifier.cs"] = (EventReading.NamesOnly, 2, "the table of an assigned task"),
        ["api/Sprk.Bff.Api/Services/Signals/AssignTaskRecipientGate.cs"] = (EventReading.NamesOnly, 2, "the entity set of an access check"),
        ["api/Sprk.Bff.Api/Services/Signals/DecisionRecordWriter.cs"] = (EventReading.NamesOnly, 1, "the table of the one record a decision is about, or that gives its record the owner, read by its id"),
        ["api/Sprk.Bff.Api/Services/Signals/PolicyVersionValidator.cs"] = (EventReading.NamesOnly, 3, "the columns a policy may name"),
        ["api/Sprk.Bff.Api/Services/Signals/PredicateCompiler.cs"] = (EventReading.LeavesTheTypeOut, 9, "a policy's own conditions choose the events, and this one is added to them"),
        ["api/Sprk.Bff.Api/Services/Signals/RuleBodyDescriber.cs"] = (EventReading.NamesOnly, 12, "the words for a rule"),
        ["api/Sprk.Bff.Api/Services/Signals/SignalEvaluator.cs"] = (EventReading.RulePredicate, 1, "runs the policy's query"),
        ["api/Sprk.Bff.Api/Services/Signals/SignalGuardTerms.cs"] = (EventReading.NamesOnly, 2, "the tables of two terms added to a policy's query"),
        ["api/Sprk.Bff.Api/Services/Signals/SignalReadService.cs"] = (EventReading.NamesOnly, 3, "the Do lane's owners; it reads signals"),
        ["api/Sprk.Bff.Api/Services/Signals/SignalWriter.cs"] = (EventReading.NamesOnly, 2, "a signal's subject"),
        ["api/Sprk.Bff.Api/Services/Workspace/PortfolioService.cs"] = (EventReading.OwnCondition, 1, "the plain task type, by matter"),
        ["api/Sprk.Bff.Api/Services/Workspace/TodoGenerationService.cs"] = (EventReading.LeavesTheTypeOut, 9, "Rule 5's scan for an assignee; Rules 1 and 3 read through DataverseWebApiService"),
        ["api/Sprk.Bff.Api/Services/Workspace/TodoRegardingBuilder.cs"] = (EventReading.NamesOnly, 2, "a name map"),
        ["api/Sprk.Bff.Api/Services/Workspace/WorkspaceAiService.cs"] = (EventReading.OneById, 4, "the event a person asks about, as that person"),
        ["services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/DataverseWebApiFieldMappingSeeder.cs"] = (EventReading.NamesOnly, 1, "seed data"),
        ["services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/DataverseWebApiRecordTypeSeeder.cs"] = (EventReading.NamesOnly, 1, "seed data"),
        ["services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/ExternalRecordEventsGridConfiguration.cs"] = (EventReading.NamesOnly, 6, "seed data: a grid by its record, as ExternalDataService"),
        ["services/Sprk.Provisioning.ControlPlane.Core/Handlers/GuestExternalFlag/ExternalAccessSwitches.cs"] = (EventReading.NamesOnly, 2, "column switches"),
        ["services/Sprk.Provisioning.ControlPlane.Core/Handlers/SecureRecordSetup/MonitoringFlagProfilesSetup.cs"] = (EventReading.NamesOnly, 2, "the tables whose column permissions a provisioning run sets"),
        ["shared/Spaarke.Dataverse/Bulk/SourceKey.cs"] = (EventReading.NamesOnly, 1, "the tables whose rows a load may create with the Don't Monitor stamp"),
        ["shared/Spaarke.Dataverse/CoreAncestorTaxonomy.cs"] = (EventReading.NamesOnly, 9, "the stamp's topology"),
        ["shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs"] = (EventReading.NamesOnly, 1, "a document's link to an event"),
        ["shared/Spaarke.Dataverse/DataverseWebApiService.cs"] = (EventReading.LeavesTheTypeOut, 5, "the event list and the To Do scan; its other read is by id, and it asks once whether a column exists"),
        ["shared/Spaarke.Dataverse/FieldMapping/ConferringColumns.cs"] = (EventReading.NamesOnly, 1, "column rules"),
        ["shared/Spaarke.Dataverse/FieldMapping/MappingFloor.cs"] = (EventReading.NamesOnly, 1, "column rules"),
        ["shared/Spaarke.Dataverse/Invariants/OwnershipLookups.cs"] = (EventReading.NamesOnly, 1, "ownership lookups"),
        ["shared/Spaarke.Dataverse/Invariants/OwnershipParents.cs"] = (EventReading.NamesOnly, 2, "ownership parents"),
        ["shared/Spaarke.Dataverse/Invariants/RecordColumnSets.cs"] = (EventReading.NamesOnly, 10, "column sets"),
        ["shared/Spaarke.Dataverse/Invariants/RecordColumnSupply.cs"] = (EventReading.NamesOnly, 2, "column rules"),
        ["shared/Spaarke.Dataverse/Invariants/RecordFilingLookups.cs"] = (EventReading.NamesOnly, 3, "filing lookups"),
        ["shared/Spaarke.Dataverse/Onboarding/MigrationGuard.cs"] = (EventReading.NamesOnly, 4, "the tables an import load writes"),
        ["shared/Spaarke.Dataverse/Models.cs"] = (EventReading.NamesOnly, 7, "name maps"),
    };

    private static readonly Regex Names = new(
        @"""sprk_events?""|sprk_events[(?]|/sprk_events|name=.{0,2}sprk_event\b|\bEngineEventColumns\.Table\b|\bRulesEventColumns\.Table\b|\bRunRecorder\.ActionEntity\b",
        RegexOptions.CultureInvariant);

    /// <summary>A constant of the file itself that holds the table's name or its set's.</summary>
    private static readonly Regex OwnConstants = new(@"\bconst string (\w+)\s*=\s*""sprk_events?""\s*;", RegexOptions.CultureInvariant);

    /// <summary>How many lines of code name the table, by <see cref="Names"/> or by a constant of the same file.</summary>
    private static int LinesNamingTheTable(string text)
    {
        var own = OwnConstants.Matches(text).Select(m => m.Groups[1].Value).ToArray();
        var ownNames = own.Length == 0 ? null : new Regex($@"(?<![\w.])(?:{string.Join('|', own)})\b", RegexOptions.CultureInvariant);
        return text.Split('\n').Select(l => SourceScan.StripLineComment(l).TrimStart())
            .Count(l => !l.StartsWith('*') && (Names.IsMatch(l) || ownNames?.IsMatch(l) == true));
    }

    private static string[] OtherCounts(IEnumerable<(string Path, string Text)> files, IReadOnlyDictionary<string, int> listed) =>
        [.. files.Where(f => listed.ContainsKey(f.Path)).Select(f => (f.Path, Found: LinesNamingTheTable(f.Text)))
            .Where(f => f.Found > 0 && f.Found != listed[f.Path]).Select(f => $"{f.Path}: {f.Found} lines, listed with {listed[f.Path]}").Order(StringComparer.Ordinal)];

    private static (string[] New, string[] Stale) Differences(IEnumerable<(string Path, string Text)> files, IEnumerable<string> listed)
    {
        var naming = files.Where(f => LinesNamingTheTable(f.Text) > 0).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var known = listed.ToHashSet(StringComparer.Ordinal);
        return ([.. naming.Except(known).Order(StringComparer.Ordinal)], [.. known.Except(naming).Order(StringComparer.Ordinal)]);
    }

    private static IReadOnlyList<(string Path, string Text)> ServerFiles() =>
        [.. SourceScan.ServerSourceFiles().Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: SourceScan.ReadText(f)))
            .Where(f => f.Path.StartsWith("src/server/", StringComparison.Ordinal) && !f.Path.Contains(".Tests/", StringComparison.Ordinal)).Select(f => (f.Path["src/server/".Length..], f.Text))];

    [Fact(DisplayName = "500b: every server file that names sprk_event is listed with what it does with a docket candidate")]
    public void EveryReader_IsListed()
    {
        var (added, stale) = Differences(ServerFiles(), Readers.Keys);

        Assert.True(added.Length == 0, "These files name sprk_event and are not listed. Decide what each does with a docket candidate (remarks above) and list it:\n" + string.Join("\n", added));
        Assert.True(stale.Length == 0, "These files no longer name sprk_event. Remove them from the list:\n" + string.Join("\n", stale));
    }

    [Fact(DisplayName = "500b: a listed file names sprk_event on as many lines as it is listed with, so a new query in it is decided too")]
    public void EveryQueryOfAListedFile_IsCounted()
    {
        var other = OtherCounts(ServerFiles(), Readers.ToDictionary(r => r.Key, r => r.Value.Lines, StringComparer.Ordinal));

        Assert.True(other.Length == 0,
            "These files name sprk_event on more or fewer lines than listed. For a new query decide what it does with a docket candidate (remarks above), then change the number:\n"
            + string.Join("\n", other));
    }

    [Theory(DisplayName = "500b control: one more query in a listed file fires, also by a constant of the file; a comment does not")]
    [InlineData("var again = new QueryExpression(\"sprk_event\");", true)]
    [InlineData("var again = new QueryExpression(Table);", true)]
    [InlineData("var again = $\"{Set}?$select=sprk_eventid\";", true)]
    [InlineData("var other = new QueryExpression(Other.Table);", false)]
    [InlineData("// a second query of Table", false)]
    public void ANewQueryInAListedFile_Fires(string added, bool fires)
    {
        const string Listed = "const string Table = \"sprk_event\";\nconst string Set = \"sprk_events\";\nvar one = new QueryExpression(Table);\n";
        var counts = new Dictionary<string, int> { ["Listed.cs"] = 3 };

        Assert.Empty(OtherCounts([("Listed.cs", Listed)], counts));
        Assert.Equal(fires ? ["Listed.cs: 4 lines, listed with 3"] : [], OtherCounts([("Listed.cs", Listed + added)], counts));
    }

    [Fact(DisplayName = "500b: the queries listed as leaving the type out do so by its code")]
    public void TheQueriesThatLeaveTheTypeOut_NameIt()
    {
        var files = ServerFiles().ToDictionary(f => f.Path, f => f.Text, StringComparer.Ordinal);
        var listed = Readers.Where(r => r.Value.Reading == EventReading.LeavesTheTypeOut).Select(r => r.Key).ToList();

        Assert.Equal(8, listed.Count);
        string[] ways =
        [
            $"ne '{DocketCandidate.TypeCode}'", "DataverseWebApiService.NoDocketCandidates",
            "new XAttribute(\"operator\", \"ne\"), new XAttribute(\"value\", DocketCandidate.TypeCode)",
            "Condition(\"sprk_eventtypecode\", \"ne\", Sprk.Bff.Api.Services.Rules.Intake.Gate.DocketCandidate.TypeCode)",
            "AddCondition(\"sprk_eventtypecode\", ConditionOperator.NotEqual, Sprk.Bff.Api.Services.Rules.Intake.Gate.DocketCandidate.TypeCode)",
            "AddCondition(EngineEventRegardingLock.TypeCodeColumn, ConditionOperator.NotEqual, DocketCandidate.TypeCode)",
            "AddCondition(RulesEventColumns.TypeCode, ConditionOperator.NotEqual, RulesEventColumns.CandidateTypeCode)", // task 414c
        ];
        foreach (var path in listed)
            Assert.True(ways.Any(w => files[path].Contains(w, StringComparison.Ordinal)), path + " no longer leaves the type out");
    }

    [Theory(DisplayName = "500b control: a new file that names the table fires, by its name, its set or its constants")]
    [InlineData("var q = new QueryExpression(\"sprk_event\");")]
    [InlineData("var u = $\"sprk_events?$select=sprk_eventname\";")]
    [InlineData("var u = $\"{root}/sprk_events({id})\";")]
    [InlineData("var f = \"<fetch><entity name='sprk_event'>\";")]
    [InlineData("var q = new QueryExpression(EngineEventColumns.Table);")]
    [InlineData("var q = new QueryExpression(RulesEventColumns.Table);")]
    [InlineData("await entities.RetrieveAsync(RunRecorder.ActionEntity, id, columns, ct);")]
    public void ANewReader_Fires(string source) => Assert.Equal("New.cs", Assert.Single(Differences([("New.cs", source)], []).New));

    [Theory(DisplayName = "500b control: another table, a comment and a listed file do not fire; a listed file that names it no more is stale")]
    [InlineData("var q = new QueryExpression(\"sprk_eventlog\");")]
    [InlineData("// reads \"sprk_event\"")]
    [InlineData("/// <c>\"sprk_event\"</c>")]
    [InlineData("var c = \"sprk_eventtype_ref\";")]
    public void AnotherTableOrAComment_DoesNotFire(string source)
    {
        Assert.Empty(Differences([("New.cs", source)], []).New);
        Assert.Empty(Differences([("Listed.cs", "\"sprk_event\"")], ["Listed.cs"]).New);
        Assert.Equal("Listed.cs", Assert.Single(Differences([("Listed.cs", source)], ["Listed.cs"]).Stale));
    }
}
