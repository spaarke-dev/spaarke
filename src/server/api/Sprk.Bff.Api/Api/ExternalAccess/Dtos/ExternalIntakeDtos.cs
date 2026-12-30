using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Bff.Api.Api.ExternalAccess.Dtos;

/// <summary>
/// The body of <c>POST /api/v1/external/servicerequests</c> (spaarke-SPA-external-access-platform-r3 task 035, FR-05): one
/// Legal Front Door wizard submission. A CLOSED DTO — a requester, owner or creator named in the request does not bind, so
/// <c>sprk_requestedby</c> is always the resolved caller's contact.
/// </summary>
public sealed class SubmitServiceRequestRequest
{
    /// <summary>The <c>sprk_requesttype</c> option value: NDA Assessment 100000000, Invention Submission 100000001, Policy
    /// Question 100000002, Trademark Search 100000003. Anything else is a 400.</summary>
    [JsonPropertyName("requestType")]
    public int? RequestType { get; init; }

    /// <summary>The request's title, written to <c>sprk_name</c> (required, at most 850 characters).</summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>The wizard's answers: a JSON object of at most 100 KB (UTF-8), stored as JSON in
    /// <c>sprk_intakedata</c>.</summary>
    [JsonPropertyName("answers")]
    public JsonElement? Answers { get; init; }
}

/// <summary>The 201 body of <c>POST /api/v1/external/servicerequests</c>: the created request's id.</summary>
public sealed class ExternalServiceRequestCreatedDto
{
    [JsonPropertyName("sprk_servicerequestid")]
    public required string SprkServicerequestid { get; init; }
}

/// <summary>
/// The 200 body of <c>POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification</c> (spaarke-intake-pipeline-r1
/// task 021c-4; the contract is notes/021c-design.md §8). Every field is always written, nulls included. Never the reasoning or any
/// document text.
/// </summary>
public sealed class ExternalDocumentClassificationDto
{
    [JsonPropertyName("documentId")]
    public required string DocumentId { get; init; }

    /// <summary><c>classified</c>, <c>unreadable</c> or <c>unavailable</c>.</summary>
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("typeKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? TypeKey { get; init; }

    [JsonPropertyName("typeLabel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? TypeLabel { get; init; }

    [JsonPropertyName("confidence")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? Confidence { get; init; }

    [JsonPropertyName("matchesRequestType")]
    public bool MatchesRequestType { get; init; }

    [JsonPropertyName("suggested")]
    public bool Suggested { get; init; }

    /// <summary><c>classifier</c> or <c>profile</c>.</summary>
    [JsonPropertyName("source")]
    public required string Source { get; init; }

    /// <summary>
    /// Task 021 review: true when the file is a format the request type's harness can review (NDA: .docx only; a type with no such rule:
    /// always true). A file that is not reviewable is never suggested, and submit refuses it (400 <c>EXT_INTAKE_SUBJECTS_INVALID</c>).
    /// </summary>
    [JsonPropertyName("reviewable")]
    public bool Reviewable { get; init; }
}

/// <summary>
/// The body of <c>POST /api/v1/external/servicerequests/{id}/submit</c> (spaarke-intake-pipeline-r1 task 021c-5; notes/021c-design.md §8):
/// the documents the requester ticked for review, and optionally a note on a ticked document the classifier did not recognise. A CLOSED
/// DTO: nothing else binds.
/// </summary>
public sealed class SubmitForReviewRequest
{
    /// <summary>1 to <c>IntakePipeline:MaxSubjectsPerRun</c> distinct ids of documents the caller uploaded to this request, in tick order.</summary>
    [JsonPropertyName("subjectDocumentIds")]
    public List<Guid>? SubjectDocumentIds { get; init; }

    /// <summary>At most one per ticked document. Optional.</summary>
    [JsonPropertyName("assertions")]
    public List<SubjectAssertionRequest>? Assertions { get; init; }
}

/// <summary>The requester's note on one ticked document (design §8): why it is the request type's document. Never shown to another user.</summary>
public sealed class SubjectAssertionRequest
{
    [JsonPropertyName("documentId")]
    public Guid DocumentId { get; init; }

    /// <summary>Optional, at most <see cref="Sprk.Bff.Api.Services.Intake.FrontDoorIntake.MaxAssertionReasonLength"/> (150) characters; a longer one is refused.</summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }
}

/// <summary>The 202 body of the submit route: the request's Front Door run.</summary>
public sealed class SubmitForReviewAcceptedDto
{
    [JsonPropertyName("runId")]
    public required string RunId { get; init; }
}
