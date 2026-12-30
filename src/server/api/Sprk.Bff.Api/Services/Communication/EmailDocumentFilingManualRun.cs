using System.Globalization;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>What a manual run of the email-document filing job does with the documents it finds.</summary>
internal enum EmailDocumentFilingRunMode
{
    /// <summary>Read and report. Writes nothing: no document, no marker, no index job.</summary>
    Report,

    /// <summary>Write (an administrator's explicit go).</summary>
    Apply,
}

/// <summary>
/// One manual run of <see cref="EmailDocumentFilingAlignmentJob"/> (spaarkeai-word-add-in-r1 task 158 part 2C2, uac-r2 M8): the
/// backfill pass over email communications in id order after <see cref="AfterId"/>, started by an administrator through
/// <c>POST /api/admin/jobs/email-document-filing-alignment/runs</c>.
/// </summary>
/// <remarks>
/// <para><b>Only a valid run exists.</b> The constructor is private: an instance comes only from <see cref="TryCreate"/>. The route
/// hands it to the job as a typed value in <c>JobRunContext.Parameters</c> under <see cref="ParameterKey"/>; the job runs the manual
/// pass only for a <c>ManualAdmin</c> run that carries one (<see cref="EmailDocumentFilingAlignmentJob.ManualRunOf"/>). A persisted
/// <c>ConfigJson</c> reaches a run as one string, so it can never carry one, and the generic trigger stays parameterless.</para>
/// <para><b>Report is the default.</b> A missing or unknown <c>mode</c> is <see cref="EmailDocumentFilingRunMode.Report"/>: only the
/// word <c>apply</c> (any case) writes.</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <c>RecordRepairOnDemandRun</c> is the same device for the repair
/// pass. (2) Extension — it validates that job's table and window, which this run has none of; sharing a type would couple two
/// jobs' request rules. (3) Cost of doing nothing — the route could pass a raw body to the job, which then reads an unvalidated
/// mode.</para>
/// </remarks>
internal sealed class EmailDocumentFilingManualRun
{
    /// <summary>The key of the run in <c>JobRunContext.Parameters</c>. Only an instance of this type under it counts.</summary>
    internal const string ParameterKey = "emailDocumentFilingAlignment.manualRun";

    private EmailDocumentFilingManualRun(EmailDocumentFilingRunMode mode, Guid? afterId)
    {
        Mode = mode;
        AfterId = afterId;
    }

    /// <summary>Report or apply.</summary>
    internal EmailDocumentFilingRunMode Mode { get; }

    /// <summary>Where a run that the per-run cap stopped continues: only communications whose id is after this one are read.
    /// <see langword="null"/>: from the start.</summary>
    internal Guid? AfterId { get; }

    /// <summary>A run for the request's <paramref name="mode"/> and <paramref name="afterId"/>, or <see langword="null"/> and the
    /// refusal (<paramref name="afterId"/> present but not a non-empty GUID).</summary>
    internal static EmailDocumentFilingManualRun? TryCreate(string? mode, string? afterId, out EmailDocumentFilingRunRefusal? refusal)
    {
        Guid? after = null;
        if (!string.IsNullOrWhiteSpace(afterId))
        {
            if (!Guid.TryParseExact(afterId.Trim(), "D", out var parsed) || parsed == Guid.Empty)
            {
                refusal = new EmailDocumentFilingRunRefusal(EmailDocumentFilingRunReason.AfterIdInvalid,
                    "afterId must be the id of a communication (a GUID, for example the resumeAfter of an earlier run).");
                return null;
            }

            after = parsed;
        }

        refusal = null;
        return new EmailDocumentFilingManualRun(
            string.Equals(mode?.Trim(), "apply", StringComparison.OrdinalIgnoreCase)
                ? EmailDocumentFilingRunMode.Apply
                : EmailDocumentFilingRunMode.Report,
            after);
    }

    /// <summary>The run for the heartbeat.</summary>
    public override string ToString() =>
        Mode.ToString().ToLowerInvariant() + (AfterId is { } after ? " after " + after.ToString("D", CultureInfo.InvariantCulture) : string.Empty);
}

/// <summary>Why a manual run was refused: a stable <see cref="EmailDocumentFilingRunReason"/> code and a plain sentence.</summary>
internal sealed record EmailDocumentFilingRunRefusal(string Code, string Detail);

/// <summary>The stable reason codes of a refused manual run, carried as <c>reasonCode</c>.</summary>
internal static class EmailDocumentFilingRunReason
{
    /// <summary>The request body is not a JSON object.</summary>
    internal const string BodyInvalid = "email_document_filing_run.body_invalid";

    /// <summary><c>afterId</c> is present but is not a (non-empty) GUID.</summary>
    internal const string AfterIdInvalid = "email_document_filing_run.after_id_invalid";

    /// <summary>An apply was requested while writes are off (<c>EmailDocumentFilingAlignment:WritesEnabled</c> is not true, #3876).</summary>
    internal const string WritesDisabled = "email_document_filing_run.writes_disabled";
}
