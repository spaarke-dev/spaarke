using Spaarke.Dataverse.Onboarding;

namespace Sprk.Onboarding.Job.Stages;

/// <summary>
/// A stage stopped for a reason it knows. It carries a stable code only, which the job logs and the stage run records; there is no text
/// and no inner exception, so nothing of a customer can travel with it.
/// </summary>
public sealed class StageRefusedException(string code) : Exception("The stage was refused.")
{
    /// <summary>The reason: a <see cref="StageCodes"/> value or a code of the batch or the run.</summary>
    public string Code { get; } = code;
}

/// <summary>The stable reasons of the extract, profile, map, validate and load stages. Safe to log. The batch's and the run's own codes stand on
/// <c>ImportBatchStore</c>, <c>ImportBatchStateMachine</c> and <c>ImportBatchStageRuns</c>.</summary>
public static class StageCodes
{
    /// <summary>The stage failed for a reason it did not foresee; the job's log line names the exception type.</summary>
    public const string Failed = "ONBOARDING_STAGE_FAILED";

    /// <summary>The host stopped or the stage's time ran out.</summary>
    public const string Cancelled = "ONBOARDING_STAGE_CANCELLED";

    /// <summary>The batch's customer and source system have no mapping version.</summary>
    public const string MappingMissing = "ONBOARDING_MAPPING_MISSING";

    /// <summary>The mapping version does not load any more, or is not the one the map run applied.</summary>
    public const string MappingInvalid = "ONBOARDING_MAPPING_INVALID";

    /// <summary>The mapping names a source format that no adapter reads.</summary>
    public const string SourceFormatUnknown = "ONBOARDING_SOURCE_FORMAT_UNKNOWN";

    /// <summary>The source as a whole cannot be read; the log holds the adapter's code.</summary>
    public const string SourceUnreadable = "ONBOARDING_SOURCE_UNREADABLE";

    /// <summary>The source holds no source set.</summary>
    public const string SourceEmpty = "ONBOARDING_SOURCE_EMPTY";

    /// <summary>A row had other columns than the schema read before the batch's move: the source changed in between.</summary>
    public const string SourceChanged = "ONBOARDING_SOURCE_CHANGED";

    /// <summary>A source column has the name staging keeps for the row number.</summary>
    public const string SourceColumnReserved = "ONBOARDING_SOURCE_COLUMN_RESERVED";

    /// <summary>The batch has no extract summary, or none of its last extract run.</summary>
    public const string ExtractSummaryMissing = "ONBOARDING_EXTRACT_SUMMARY_MISSING";

    /// <summary>The batch has no extract run, or its last one is not Completed.</summary>
    public const string ExtractNotFinished = "ONBOARDING_EXTRACT_NOT_FINISHED";

    /// <summary>
    /// The last extract does not serve the newest mapping version: that version reads a source set or a column the extract did not take, or
    /// names another source format or other options than the version the extract used, or that version cannot be read. Extract again. The
    /// mapping summary names what is missing.
    /// </summary>
    public const string ExtractOutdated = "ONBOARDING_EXTRACT_OUTDATED";

    /// <summary>The mapping names a source set or a column the source does not have, and the extract used the same version: correct the
    /// mapping. The mapping summary names them.</summary>
    public const string MappingSourceUnknown = "ONBOARDING_MAPPING_SOURCE_UNKNOWN";

    /// <summary>The batch has no map run, or its last one is not Completed and did not stop at a code list or an undecided user.</summary>
    public const string MapNotFinished = "ONBOARDING_MAP_NOT_FINISHED";

    /// <summary>The batch has no mapping summary, or none of its last map run over its last extract.</summary>
    public const string MapSummaryMissing = "ONBOARDING_MAP_SUMMARY_MISSING";

    /// <summary>The batch has no profile, or one of another extract than the last.</summary>
    public const string ProfileOutdated = "ONBOARDING_PROFILE_OUTDATED";

    /// <summary>A secured column of the batch came back empty, and the job's identity is not proven to read it.</summary>
    public const string BatchColumnUnreadable = "ONBOARDING_BATCH_COLUMN_UNREADABLE";

    /// <summary>The batch has more mapped rows than the limit; none was read.</summary>
    public const string BatchTooLarge = "ONBOARDING_BATCH_TOO_LARGE";

    /// <summary>The validation report is written, and it blocks: it says why.</summary>
    public const string ValidationBlocked = ImportBatchStageRuns.ValidationBlockedCode;

    /// <summary>In the report: the batch has no trigger policy request.</summary>
    public const string TriggerPolicyMissing = "ONBOARDING_TRIGGER_POLICY_MISSING";

    /// <summary>In the report: the trigger policy request does not make a policy.</summary>
    public const string TriggerPolicyInvalid = "ONBOARDING_TRIGGER_POLICY_INVALID";

    /// <summary>In the report: the batch's fallback team was not confirmed with somebody in it, or the owner route decided nothing.</summary>
    public const string FallbackTeamUnchecked = "ONBOARDING_FALLBACK_TEAM_UNCHECKED";

    /// <summary>In the report: the columns that give somebody access are not known for every table.</summary>
    public const string ConferringColumnsUnknown = "ONBOARDING_CONFERRING_COLUMNS_UNKNOWN";

    /// <summary>Whether Dataverse has the parents that rows name could not be told: a question failed, or its answer was not whole.</summary>
    public const string ParentsUndecided = "ONBOARDING_PARENTS_UNDECIDED";

    /// <summary>In the report: neither the batch nor Dataverse has the parent that a row names.</summary>
    public const string ParentMissing = "ONBOARDING_PARENT_MISSING";

    /// <summary>In the report: more than one row or record has the key by which a row names its parent.</summary>
    public const string ParentNotUnique = "ONBOARDING_PARENT_NOT_UNIQUE";

    /// <summary>In the report: the parent that a row names is a rejected row of the batch.</summary>
    public const string ParentRejected = "ONBOARDING_PARENT_REJECTED";

    /// <summary>In the report: the parent that a row names was dropped as a duplicate, and the lookup names the row that stands for it.</summary>
    public const string ParentRepointed = "ONBOARDING_PARENT_REPOINTED";

    /// <summary>In the report: the parent that a row names was dropped as a duplicate, and the row that stands for it is the row itself.</summary>
    public const string ParentIsItself = "ONBOARDING_PARENT_IS_ITSELF";

    /// <summary>Whether Dataverse has records with the keys of the rows could not be told: a question failed, or its answer was not whole.</summary>
    public const string RecordsUndecided = "ONBOARDING_RECORDS_UNDECIDED";

    /// <summary>In the report: other rows of the table have the same dedupe key, and the rule leaves it to a person.</summary>
    public const string DuplicateRow = "ONBOARDING_DUPLICATE_ROW";

    /// <summary>In the report: the dedupe rules lead to different answers about a row.</summary>
    public const string DuplicateUndecided = "ONBOARDING_DUPLICATE_UNDECIDED";

    /// <summary>In the report: a row was dropped; another row of the table stands for it.</summary>
    public const string DuplicateDropped = "ONBOARDING_DUPLICATE_DROPPED";

    /// <summary>In the report: the row that stands for a duplicate is rejected.</summary>
    public const string DuplicateRejected = "ONBOARDING_DUPLICATE_REJECTED";

    /// <summary>In the report: a dropped row has a record by its source id. The record stays, and the lookups that name the row move.</summary>
    public const string DroppedRowHasRecord = "ONBOARDING_DROPPED_ROW_HAS_RECORD";

    /// <summary>In the report: a record has the dedupe key of a row, and the rule leaves it to a person.</summary>
    public const string RecordExists = "ONBOARDING_RECORD_EXISTS";

    /// <summary>In the report: more than one record is found for a row, or more than one row for a record.</summary>
    public const string RecordNotUnique = "ONBOARDING_RECORD_NOT_UNIQUE";

    /// <summary>In the report: the one record with the dedupe key of a row is inactive.</summary>
    public const string RecordInactive = "ONBOARDING_RECORD_INACTIVE";

    /// <summary>In the report: a row is not loaded, because a record has its dedupe key.</summary>
    public const string RecordSkipped = "ONBOARDING_RECORD_SKIPPED";

    /// <summary>In the report: a row is to update a record that only a dedupe key ties to it. The load cannot write it yet.</summary>
    public const string RecordMatched = "ONBOARDING_RECORD_MATCHED";

    /// <summary>In the report: a person has to confirm a pair that only a dedupe key makes, two rows or a row and a record, before the batch goes on.</summary>
    public const string MatchUnconfirmed = "ONBOARDING_MATCH_UNCONFIRMED";

    /// <summary>In the report: a dedupe rule has a column whose values cannot be compared; the rule was not applied.</summary>
    public const string DedupeColumnUnsupported = "ONBOARDING_DEDUPE_COLUMN_UNSUPPORTED";

    /// <summary>In the report: a row fills more than one lookup of the second pass that files it.</summary>
    public const string FilingAmbiguous = "ONBOARDING_FILING_AMBIGUOUS";

    /// <summary>A check has more distinct questions for an answer route than its calls allow; none was made.</summary>
    public const string TooManyQuestions = "ONBOARDING_TOO_MANY_QUESTIONS";

    /// <summary>In the report: who owns a row could not be told.</summary>
    public const string OwnerUndecided = "ONBOARDING_OWNER_UNDECIDED";

    /// <summary>In the report: the owner-answers route refuses a row an owner; the reason holds its code.</summary>
    public const string OwnerRefused = "ONBOARDING_OWNER_REFUSED";

    /// <summary>In the report: the users map gives another person than the map stage staged. Map again.</summary>
    public const string PersonChanged = "ONBOARDING_PERSON_CHANGED";

    /// <summary>In the report: a relationship fills a column that gives somebody access by <c>matchOn</c>.</summary>
    public const string AccessColumnMatched = "ONBOARDING_ACCESS_COLUMN_MATCHED";

    /// <summary>In the report: a column that gives somebody access has a value that no descriptor makes a lookup.</summary>
    public const string AccessColumnUnreadable = "ONBOARDING_ACCESS_COLUMN_UNREADABLE";

    /// <summary>In the report: the person-answers route refuses the person a row names; the reason holds its code.</summary>
    public const string PersonRefused = "ONBOARDING_PERSON_REFUSED";

    /// <summary>In the report: who a row names could not be told.</summary>
    public const string PersonUndecided = "ONBOARDING_PERSON_UNDECIDED";

    /// <summary>A code list names a target that Dataverse does not have; the mapping summary names them.</summary>
    public const string CodeListsInvalid = "ONBOARDING_CODE_LISTS_INVALID";

    /// <summary>Staging holds another number of rows than the stage that wrote them states.</summary>
    public const string StagedRowsDiffer = "ONBOARDING_STAGED_ROWS_DIFFER";

    /// <summary>The decisions about a table's rows contradict each other, fit no row, or are not those that were stated.</summary>
    public const string DecisionsInvalid = "ONBOARDING_DECISIONS_INVALID";

    /// <summary>What the record rules need to know of Dataverse could not be read, or not whole.</summary>
    public const string RuleFactsUndecided = "ONBOARDING_RULE_FACTS_UNDECIDED";

    /// <summary>The record rules accepted a row whose owner they were not told.</summary>
    public const string RulesDisagree = "ONBOARDING_RULES_DISAGREE";

    /// <summary>The name of the Secure Record unit in the job's settings does not name exactly one business unit.</summary>
    public const string SecureRecordUnitUnclear = "ONBOARDING_SECURE_RECORD_UNIT_UNCLEAR";

    /// <summary>The name of the direct messages unit in the job's settings does not name exactly one business unit of its own.</summary>
    public const string DirectMessagesUnitUnclear = "ONBOARDING_DIRECT_MESSAGES_UNIT_UNCLEAR";

    /// <summary>There is not exactly one business unit External Collaborators.</summary>
    public const string ExternalCollaboratorsUnitUnclear = "ONBOARDING_EXTERNAL_COLLABORATORS_UNIT_UNCLEAR";

    /// <summary>There is not exactly one business unit Spaarke Ontology Writer.</summary>
    public const string OntologyWriterUnitUnclear = "ONBOARDING_ONTOLOGY_WRITER_UNIT_UNCLEAR";

    /// <summary>The job's own business unit is the root, a reserved one, or below a reserved one.</summary>
    public const string OwnUnitNotAllowed = "ONBOARDING_OWN_UNIT_NOT_ALLOWED";

    /// <summary>In the report: the record rules of a table are not complete, so nothing is loaded into it.</summary>
    public const string TableClosed = "ONBOARDING_TABLE_CLOSED";

    /// <summary>In the report: a table has no record rules, so its rows were not judged.</summary>
    public const string TableNotRegistered = "ONBOARDING_TABLE_NOT_REGISTERED";

    /// <summary>In the report: a row updates a record that exists, and the record rules did not judge it.</summary>
    public const string UpdateNotJudged = "ONBOARDING_UPDATE_NOT_JUDGED";

    /// <summary>In the report: a row that the schema check passed has a value its column does not take.</summary>
    public const string RowNotBound = "ONBOARDING_ROW_NOT_BOUND";

    /// <summary>In the report: a row stands under a record of Dataverse that is itself filed, and what is above it is not known here.</summary>
    public const string ParentNeedsWalk = "ONBOARDING_PARENT_NEEDS_WALK";

    /// <summary>In the report: the lookups of the batch file a row under itself, directly or through other rows.</summary>
    public const string FilingCircle = "ONBOARDING_FILING_CIRCLE";

    /// <summary>In the report: more than one active field-mapping profile maps between two tables.</summary>
    public const string FieldMappingProfilesNotUnique = "ONBOARDING_FIELD_MAPPING_PROFILES_NOT_UNIQUE";

    /// <summary>In the report: a field-mapping rule is on the Access Permission of a document or a communication and does not copy the filing
    /// parent's own.</summary>
    public const string FieldMappingSetsAccess = "ONBOARDING_FIELD_MAPPING_SETS_ACCESS";

    /// <summary>In the report: the field-mapping rules between two tables could not be read, or not whole.</summary>
    public const string FieldMappingUndecided = "ONBOARDING_FIELD_MAPPING_UNDECIDED";

    /// <summary>The validation report is larger than the limit; it was not stored.</summary>
    public const string ReportTooLarge = "ONBOARDING_REPORT_TOO_LARGE";

    /// <summary>The job's build does not say which commit it is, so which release of the checks would judge the rows is not known.</summary>
    public const string ChecksVersionUnknown = "ONBOARDING_CHECKS_VERSION_UNKNOWN";
}
