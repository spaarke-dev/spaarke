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

/// <summary>The stable reasons of the extract, profile, map and validate stages. Safe to log. The batch's and the run's own codes stand on
/// <c>ImportBatchStore</c>, <c>ImportBatchStateMachine</c> and <c>ImportBatchStageRuns</c>.</summary>
public static class StageCodes
{
    /// <summary>The stage failed for a reason it did not foresee; the job's log line names the exception type.</summary>
    public const string Failed = "ONBOARDING_STAGE_FAILED";

    /// <summary>The host stopped or the stage's time ran out.</summary>
    public const string Cancelled = "ONBOARDING_STAGE_CANCELLED";

    /// <summary>The batch's customer and source system have no mapping version.</summary>
    public const string MappingMissing = "ONBOARDING_MAPPING_MISSING";

    /// <summary>The newest mapping version does not load any more.</summary>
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

    /// <summary>A code list names a target that Dataverse does not have; the mapping summary names them.</summary>
    public const string CodeListsInvalid = "ONBOARDING_CODE_LISTS_INVALID";

    /// <summary>Staging holds another number of rows than the stage that wrote them states.</summary>
    public const string StagedRowsDiffer = "ONBOARDING_STAGED_ROWS_DIFFER";

    /// <summary>The decisions about a table's rows contradict each other, fit no row, or are not those that were stated.</summary>
    public const string DecisionsInvalid = "ONBOARDING_DECISIONS_INVALID";

    /// <summary>The validation report is larger than the limit; it was not stored.</summary>
    public const string ReportTooLarge = "ONBOARDING_REPORT_TOO_LARGE";
}
