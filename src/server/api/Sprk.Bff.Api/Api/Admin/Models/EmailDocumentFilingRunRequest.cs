namespace Sprk.Bff.Api.Api.Admin.Models;

/// <summary>
/// Request body of <c>POST /api/admin/jobs/email-document-filing-alignment/runs</c> (spaarkeai-word-add-in-r1 task 158 part 2C2): the
/// backfill pass over email communications, in report or apply mode. <paramref name="AfterId"/> is a string so a malformed value
/// gets its own reason code.
/// </summary>
/// <param name="Mode"><c>report</c> or <c>apply</c>. Missing or unknown: <c>report</c> (nothing is written).</param>
/// <param name="AfterId">Optional: the <c>resumeAfter</c> of an earlier run that its per-run cap stopped; the run covers only
/// communications after this id.</param>
public sealed record EmailDocumentFilingRunRequest(string? Mode = null, string? AfterId = null);
