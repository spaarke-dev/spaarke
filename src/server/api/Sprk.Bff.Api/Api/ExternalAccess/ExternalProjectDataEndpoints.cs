using System.Text.Json;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>
/// Maps all project data endpoints for authenticated external users.
///
/// Routes (all under /api/v1/external — RequireAuthorization + CallerPrincipalAuthorizationFilter):
///   GET  /projects                       — list user's accessible projects
///   GET  /projects/{id}                  — single project by ID
///   GET  /projects/{id}/documents        — documents for a project
///   POST /projects/{id}/documents        — upload a file + create its sprk_document row
///   GET  /projects/{id}/todos            — to-dos for a project (sprk_todo, regarding=project)
///   POST /projects/{id}/todos            — create a new to-do regarding the project
///   GET  /projects/{id}/events           — CALENDAR events for a project (sprk_event)
///   POST /projects/{id}/events           — create a calendar event on the project
///   GET  /matters/{id}/events            — CALENDAR events for a matter (task 039)
///   POST /matters/{id}/events            — create a calendar event on the matter (R4 task 002, FR-08)
///   GET  /workassignments/{id}/events    — CALENDAR events for a work assignment (task 039)
///   POST /workassignments/{id}/events    — create a calendar event on the work assignment (R4 task 002, FR-08)
///   GET  /projects/{id}/contacts         — contacts with access to the project
///   GET  /projects/{id}/organizations    — organizations linked to project contacts
///   GET  /matters/{id}/todos             — to-dos for a matter (sprk_todo, regarding=matter)
///   POST /matters/{id}/todos             — create a new to-do regarding the matter
///   GET  /workassignments/{id}/todos     — to-dos for a work assignment
///   POST /workassignments/{id}/todos     — create a new to-do regarding the work assignment
///   PATCH /todos/{id}                    — update a to-do (scoped to its own accessible root)
///   GET  /{matters|workassignments|servicerequests}/{id}/documents                          — documents (task 031)
///   GET  /{matters|workassignments|servicerequests}/{id}/documents/{documentId}/content     — download
///   POST /{matters|workassignments|servicerequests}/{id}/documents                          — upload
///   GET  /{matters|workassignments|servicerequests}/{id}/documents/{documentId}/versions    — version history
///   DELETE /{documents|todos|events}/{id} — delete a record the caller created, with Read on its parent (task 032)
///
/// DOCUMENTS ON EVERY CORE RECORD (task 031 / FR-24): one list, download, versions and upload handler,
/// generalized over the document parent (ExternalDataService.DocumentParentKind). Project, matter and
/// work assignment rights come from RightsForRoot; a service request's from the submitter scope (the
/// Service Requests module's accessible set). An invoice's rights are inherited from its matter and project
/// (owner decision 2026-10-11, option A — the union, RightsForInvoiceAsync); they still decide delete-own of a
/// document under an invoice. The four /invoices/{id}/documents routes retired with ebilling-r1 task 093: a firm
/// reads an invoice's files only through GET /invoices/{id}/files (ExternalInvoiceSubmissionEndpoints), which
/// serves Stored Files, not SPE documents.
///
/// READ routes verify the caller holds Read on the requested record (HoldsReadOnProject /
/// ListTodosForRoot, both through RightsForRoot). Returns 403 if not; NEVER an empty collection, which
/// would be indistinguishable from "this record has no children" (ADR-003). GET /projects lists only
/// projects the caller can read.
///
/// ⚠️ Until unified-access-control-r2 task 136 (defect C2, 2026-10-01) the paragraph above was FALSE for
/// every project read route except the to-do list: they asked HasProjectAccess, which was "the id is in
/// the caller's map", and two live paths put ids there with no rights — a Secure project reached only
/// through an organization grant, and a level-less grant row. Such a caller listed the project, its
/// documents, events, contacts and organizations, and streamed document content app-only. The old note
/// claimed "every participation carries a level", which stopped being true once the map carried the
/// evaluator's answer rather than grant rows.
///
/// MUTATING routes additionally require the specific right from the evaluator's answer FOR THAT
/// RECORD (unified-access-control-r2 task 033 / FR-19): Create on the POSTs, Write on the PATCH.
/// A View Only grant does not permit a write on any route, for ANY root type. These gates existed
/// before task 033 but could not fire on the workforce plane, which blanket-stamped Collaborate
/// over every accessible project; that stamp is deleted.
///
/// TO-DO PARITY (task 029 / FR-08): list, create and update all reach the same three accessible
/// roots — project, matter, work assignment. They previously did not: task 009 widened the PATCH
/// and left list/create project-only, so the WRITE surface was wider than the READ surface and a
/// caller could edit a to-do this plane refused to list. All three verbs now resolve a root's
/// rights through the single RightsForRoot helper, and the create's parent flows from the ROUTE
/// (the request DTO carries no regarding member, so a caller cannot name a parent it was not gated
/// against). The fourth root — service request — is task 028.
///
/// PATCH /todos/{id} takes a to-do id rather than a project id, so it resolves the to-do's root
/// first (ExternalDataService.GetTodoRootAsync — project, matter OR work assignment) and gates on
/// that root's rights — see FR-08 / finding A-7. All three root types are gated identically; the
/// former "matter/WA membership implies write" asymmetry is gone (register A-8).
///
/// smart-todo-decoupling-r3 (FR-29): Routes formerly exposed an event-based to-do model
/// (GET/POST /events, PATCH /events/{id}). Replaced with sprk_todo routes here. See
/// projects/smart-todo-decoupling-r3/notes/external-access-contract-change.md for the
/// breaking-contract migration guide consumed by the external-spa (task 008).
///
/// unified-access-control-r2 (2026-09-02): GET/POST /projects/{id}/events are BACK — but for
/// CALENDAR events only, and this is NOT a reversal of FR-29. FR-29 retired the event-AS-todo
/// model (sprk_event + sprk_todoflag standing in for a to-do); removing the routes also removed
/// the only way an external user could see genuine calendar events, which the external SPA's
/// EventsCalendar component still renders. The restored routes serve real sprk_event records and
/// deliberately do NOT select, accept, or return sprk_todoflag. To-dos remain exclusively on
/// sprk_todo via /todos. If a future change makes these two surfaces overlap again, that is the
/// regression FR-29 existed to prevent — keep them disjoint.
/// PATCH /events/{id} was NOT restored by uac-r2 (no consumer then). spaarke-SPA-external-access-platform-r4 task 014b (FR-36,
/// owner Q-5/Q-6) adds it with its own gate — GET /events/{id}, PATCH /events/{id} and GET /{root}/{id}/assignable-people — still
/// calendar events only, never sprk_todoflag.
///
/// ADR-001: Minimal API — no controllers.
/// ADR-008: Authorization applied via route group + CallerPrincipalAuthorizationFilter.
/// ADR-024: To-do regarding context applied via the four resolver fields + sprk_regardingproject lookup.
/// </summary>
public static class ExternalProjectDataEndpoints
{
    public static void MapExternalProjectDataEndpoints(this RouteGroupBuilder group)
    {
        // GET /api/v1/external/projects — list all projects the user has access to
        group.MapGet("/projects", GetProjects)
            .WithName("GetExternalProjects")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjects)
            .ReadsRootTypes(ExternalGrantRootType.Project)
            .WithSummary("List all Secure Projects the authenticated user can access")
            .Produces<ExternalCollectionResponse<ExternalProjectDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // GET /api/v1/external/projects/{id} — single project
        group.MapGet("/projects/{id:guid}", GetProjectById)
            .WithName("GetExternalProjectById")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjects)
            .ReadsRootTypes(ExternalGrantRootType.Project)
            .WithSummary("Get a single Secure Project by ID")
            .Produces<ExternalProjectDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // GET /api/v1/external/projects/{id}/documents
        group.MapGet("/projects/{id:guid}/documents", GetDocuments)
            .WithName("GetExternalProjectDocuments")
            .RequireWorkforceCeiling(ReadCeiling(ExternalDataService.DocumentParentKind.Project))
            .WithSummary("Get documents for a Secure Project")
            .Produces<ExternalDocumentListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // GET /api/v1/external/projects/{id}/documents/{documentId}/content — download document bytes.
        // Authz-before-stream (broker-only, app-only): Read on the project (task 136) + document->project
        // scoping are enforced BEFORE any SPE pointer resolution or Graph read (ADR-028 A1, NFR-03).
        group.MapGet("/projects/{id:guid}/documents/{documentId:guid}/content", DownloadDocumentContent)
            .WithName("DownloadExternalProjectDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjectDocuments)
            .WithSummary("Download a Secure Project document's content (authz-before-stream, app-only)")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // GET /api/v1/external/projects/{id}/todos
        group.MapGet("/projects/{id:guid}/todos", GetTodos)
            .WithName("GetExternalProjectTodos")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjectTodos)
            .WithSummary("Get to-dos for a Secure Project (sprk_todo records regarding the project)")
            .Produces<ExternalCollectionResponse<ExternalTodoDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // POST /api/v1/external/projects/{id}/todos — create a new to-do regarding the project
        group.MapPost("/projects/{id:guid}/todos", CreateTodo)
            .WithName("CreateExternalProjectTodo")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.CreateProjectTodo)
            .WithSummary("Create a new sprk_todo regarding a Secure Project (ADR-024 resolver fields applied)")
            .Produces<ExternalTodoDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict) // task 146: no owner resolvable from the root
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable); // task 036 fix round 4: Dataverse gave no answer

        // ---------------------------------------------------------------------------------------
        // To-do parity for the other two accessible roots (task 029 / FR-08).
        //
        // Task 009 widened PATCH /todos/{id} to matter- and work-assignment-parented to-dos, and
        // left list + create on project alone. The plane's WRITE surface was therefore WIDER than
        // its READ surface: a caller could edit a to-do the same plane refused to list and could not
        // create. These four routes close that, additively — no shipped route's shape changes.
        //
        // Why routes and not a registered ExternalModuleDescriptor: the generic scoped-fetch plane
        // serves READS only, so a module could carry the list half and never the create half, and
        // moving the list there would change what the shipped SPA must call. Full reasoning in
        // projects/unified-access-control-r2/notes/task-029-external-todo-parity.md §2.
        // ---------------------------------------------------------------------------------------

        group.MapGet("/matters/{id:guid}/todos", GetMatterTodos)
            .WithName("GetExternalMatterTodos")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadMatterTodos)
            .WithSummary("Get to-dos regarding an accessible matter (sprk_regardingmatter)")
            .Produces<ExternalCollectionResponse<ExternalTodoDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/matters/{id:guid}/todos", CreateMatterTodo)
            .WithName("CreateExternalMatterTodo")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.CreateMatterTodo)
            .WithSummary("Create a new sprk_todo regarding a matter (ADR-024 resolver fields applied)")
            .Produces<ExternalTodoDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict) // task 146
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable); // task 036 fix round 4: Dataverse gave no answer

        group.MapGet("/workassignments/{id:guid}/todos", GetWorkAssignmentTodos)
            .WithName("GetExternalWorkAssignmentTodos")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadWorkAssignmentTodos)
            .WithSummary("Get to-dos regarding an accessible work assignment (sprk_regardingworkassignment)")
            .Produces<ExternalCollectionResponse<ExternalTodoDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/workassignments/{id:guid}/todos", CreateWorkAssignmentTodo)
            .WithName("CreateExternalWorkAssignmentTodo")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.CreateWorkAssignmentTodo)
            .WithSummary("Create a new sprk_todo regarding a work assignment (ADR-024 resolver fields applied)")
            .Produces<ExternalTodoDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict) // task 146
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable); // task 036 fix round 4: Dataverse gave no answer

        // POST /api/v1/external/projects/{id}/documents — upload a file and create its document row.
        // Container is SERVER-DERIVED from the project (never client-named) and the upload uses
        // ConflictBehavior.Fail so a same-named file can never be overwritten by an external caller.
        group.MapPost("/projects/{id:guid}/documents", UploadDocument)
            .WithName("UploadExternalProjectDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.UploadProjectDocument)
            .WithSummary("Upload a document to a Secure Project (server-derived container, app-only)")
            .Accepts<IFormFile>("multipart/form-data")
            .DisableAntiforgery() // multipart upload; auth is the JWT + participation gate, not a form token
            .Produces<ExternalDocumentDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // GET /api/v1/external/projects/{id}/documents/{documentId}/versions — SPE version history
        group.MapGet("/projects/{id:guid}/documents/{documentId:guid}/versions", GetDocumentVersions)
            .WithName("GetExternalDocumentVersions")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjectDocuments)
            .WithSummary("Get SPE version history for a document in a Secure Project")
            .Produces<ExternalDocumentVersionsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // ---------------------------------------------------------------------------------------
        // Documents on the other core records (spaarke-SPA-external-access-platform-r3 task 031, FR-24).
        //
        // The same four document routes as the project's, for matters, work assignments and service
        // requests, through the SAME four handlers (generalized over the document parent). Each checks
        // Tier-2 on the route record: Read to list, download and read versions, Create to upload. A
        // service request is checked through the submitter scope (the requester is the caller). Invoice
        // routes follow below (owner option A, 2026-10-11). The templates are literal, one registration
        // per route, so the route-authorization ArchTest reads each one.
        // ---------------------------------------------------------------------------------------

        group.MapGet("/matters/{id:guid}/documents", GetMatterDocuments)
            .WithName("GetExternalMatterDocuments")
            .RequireWorkforceCeiling(ReadCeiling(ExternalDataService.DocumentParentKind.Matter))
            .WithSummary("Get documents for a matter the caller can read")
            .Produces<ExternalDocumentListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/matters/{id:guid}/documents/{documentId:guid}/content", DownloadMatterDocumentContent)
            .WithName("DownloadExternalMatterDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadMatterDocuments)
            .WithSummary("Download a matter document's content (authz-before-stream, app-only)")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/matters/{id:guid}/documents", UploadMatterDocument)
            .WithName("UploadExternalMatterDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.UploadMatterDocument)
            .WithSummary("Upload a document to a matter (server-derived container, app-only)")
            .Accepts<IFormFile>("multipart/form-data")
            .DisableAntiforgery() // multipart upload; auth is the JWT + Tier-2 gate, not a form token
            .Produces<ExternalDocumentDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/matters/{id:guid}/documents/{documentId:guid}/versions", GetMatterDocumentVersions)
            .WithName("GetExternalMatterDocumentVersions")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadMatterDocuments)
            .WithSummary("Get SPE version history for a document on a matter")
            .Produces<ExternalDocumentVersionsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/workassignments/{id:guid}/documents", GetWorkAssignmentDocuments)
            .WithName("GetExternalWorkAssignmentDocuments")
            .RequireWorkforceCeiling(ReadCeiling(ExternalDataService.DocumentParentKind.WorkAssignment))
            .WithSummary("Get documents for a work assignment the caller can read")
            .Produces<ExternalDocumentListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/workassignments/{id:guid}/documents/{documentId:guid}/content", DownloadWorkAssignmentDocumentContent)
            .WithName("DownloadExternalWorkAssignmentDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadWorkAssignmentDocuments)
            .WithSummary("Download a work assignment document's content (authz-before-stream, app-only)")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/workassignments/{id:guid}/documents", UploadWorkAssignmentDocument)
            .WithName("UploadExternalWorkAssignmentDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.UploadWorkAssignmentDocument)
            .WithSummary("Upload a document to a work assignment (server-derived container, app-only)")
            .Accepts<IFormFile>("multipart/form-data")
            .DisableAntiforgery() // multipart upload; auth is the JWT + Tier-2 gate, not a form token
            .Produces<ExternalDocumentDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/workassignments/{id:guid}/documents/{documentId:guid}/versions", GetWorkAssignmentDocumentVersions)
            .WithName("GetExternalWorkAssignmentDocumentVersions")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadWorkAssignmentDocuments)
            .WithSummary("Get SPE version history for a document on a work assignment")
            .Produces<ExternalDocumentVersionsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/servicerequests/{id:guid}/documents", GetServiceRequestDocuments)
            .WithName("GetExternalServiceRequestDocuments")
            .RequireWorkforceCeiling(ReadCeiling(ExternalDataService.DocumentParentKind.ServiceRequest))
            .WithSummary("Get documents for a service request the caller submitted")
            .Produces<ExternalDocumentListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/servicerequests/{id:guid}/documents/{documentId:guid}/content", DownloadServiceRequestDocumentContent)
            .WithName("DownloadExternalServiceRequestDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadServiceRequestDocuments)
            .WithSummary("Download a service request document's content (authz-before-stream, app-only)")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/servicerequests/{id:guid}/documents", UploadServiceRequestDocument)
            .WithName("UploadExternalServiceRequestDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.UploadServiceRequestDocument)
            .WithSummary("Upload a document to a service request the caller submitted (server-derived container, app-only)")
            .Accepts<IFormFile>("multipart/form-data")
            .DisableAntiforgery() // multipart upload; auth is the JWT + Tier-2 gate, not a form token
            .Produces<ExternalDocumentDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/servicerequests/{id:guid}/documents/{documentId:guid}/versions", GetServiceRequestDocumentVersions)
            .WithName("GetExternalServiceRequestDocumentVersions")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadServiceRequestDocuments)
            .WithSummary("Get SPE version history for a document on a service request the caller submitted")
            .Produces<ExternalDocumentVersionsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // GET /api/v1/external/projects/{id}/events — calendar events for the project
        group.MapGet("/projects/{id:guid}/events", GetEvents)
            .WithName("GetExternalProjectEvents")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjectEvents)
            .WithSummary("Get calendar events for a Secure Project (sprk_event records regarding the project)")
            .Produces<ExternalCollectionResponse<ExternalEventDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // Task 039 (FR-03): the same read for the other two roots that have events. The handler is ListEventsForRoot, the
        // project route's own, so the Read check and the DTO are identical. Event CREATE on these two roots is below (R4).
        group.MapGet("/matters/{id:guid}/events", GetMatterEvents)
            .WithName("GetExternalMatterEvents")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadMatterEvents)
            .WithSummary("Get calendar events regarding an accessible matter (sprk_event, sprk_regardingmatter)")
            .Produces<ExternalCollectionResponse<ExternalEventDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/workassignments/{id:guid}/events", GetWorkAssignmentEvents)
            .WithName("GetExternalWorkAssignmentEvents")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadWorkAssignmentEvents)
            .WithSummary("Get calendar events regarding an accessible work assignment (sprk_event, sprk_regardingworkassignment)")
            .Produces<ExternalCollectionResponse<ExternalEventDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // POST /api/v1/external/projects/{id}/events — create a calendar event on the project
        group.MapPost("/projects/{id:guid}/events", CreateEvent)
            .WithName("CreateExternalProjectEvent")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.CreateProjectEvent)
            .WithSummary("Create a new sprk_event regarding a Secure Project")
            .Produces<ExternalEventDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict) // task 146
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable); // task 036 fix round 4: Dataverse gave no answer

        // spaarke-SPA-external-access-platform-r4 task 002 (FR-08): event create on the other two roots that have events.
        // ONE handler (CreateEventForRoot) decides all three; these are thin adapters that name their root kind, as the
        // to-do creates are. Same group (ExternalCollaboration + CallerPrincipalAuthorizationFilter), same response set.
        group.MapPost("/matters/{id:guid}/events", CreateMatterEvent)
            .WithName("CreateExternalMatterEvent")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.CreateMatterEvent)
            .WithSummary("Create a new sprk_event regarding a matter (sprk_regardingmatter)")
            .Produces<ExternalEventDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict) // task 146: no owner resolvable from the root
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable); // Dataverse gave no answer

        group.MapPost("/workassignments/{id:guid}/events", CreateWorkAssignmentEvent)
            .WithName("CreateExternalWorkAssignmentEvent")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.CreateWorkAssignmentEvent)
            .WithSummary("Create a new sprk_event regarding a work assignment (sprk_regardingworkassignment)")
            .Produces<ExternalEventDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict) // task 146: no owner resolvable from the root
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable); // Dataverse gave no answer

        // ---------------------------------------------------------------------------------------
        // spaarke-SPA-external-access-platform-r4 task 014b (FR-36, FR-37; owner Q-3/Q-5/Q-6/Q-7, S-1–S-4; uac-r2 review of
        // task 014, Q1–Q6). Same group (ExternalCollaboration + CallerPrincipalAuthorizationFilter) and the same style of
        // workforce ceiling as the event routes above. GET /events/{id}: Read on EVERY parent (the delete rule's parent check),
        // else the uniform 404. PATCH /events/{id}: the edit right, re-checked on every request (uac-r2 Q1). The assignable-people
        // routes are the ONLY external routes that return contact ids for assigning (names only, never email).
        // ---------------------------------------------------------------------------------------

        group.MapGet("/events/{id:guid}", GetEvent)
            .WithName("GetExternalEvent")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadEvent)
            .WithSummary("Get one calendar event the caller can read on every record it is filed under (else the uniform 404)")
            .Produces<ExternalEventDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPatch("/events/{id:guid}", UpdateEvent)
            .WithName("UpdateExternalEvent")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.UpdateEvent)
            .WithSummary("Edit a calendar event, change its status or reassign it (Collaborate or Full Access on every record it is " +
                "filed under; a reassign needs open work and an assignee with access to every one of them)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/projects/{id:guid}/assignable-people", GetProjectAssignablePeople)
            .WithName("GetExternalProjectAssignablePeople")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjectAssignablePeople)
            .WithSummary("The people an event on this project may be assigned to (names only)")
            .Produces<ExternalCollectionResponse<ExternalAssignablePersonDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/matters/{id:guid}/assignable-people", GetMatterAssignablePeople)
            .WithName("GetExternalMatterAssignablePeople")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadMatterAssignablePeople)
            .WithSummary("The people an event on this matter may be assigned to (names only)")
            .Produces<ExternalCollectionResponse<ExternalAssignablePersonDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/workassignments/{id:guid}/assignable-people", GetWorkAssignmentAssignablePeople)
            .WithName("GetExternalWorkAssignmentAssignablePeople")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadWorkAssignmentAssignablePeople)
            .WithSummary("The people an event on this work assignment may be assigned to (names only)")
            .Produces<ExternalCollectionResponse<ExternalAssignablePersonDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // GET /api/v1/external/projects/{id}/contacts
        group.MapGet("/projects/{id:guid}/contacts", GetContacts)
            .WithName("GetExternalProjectContacts")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjectContacts)
            .WithSummary("Get contacts with access to a Secure Project")
            .Produces<ExternalCollectionResponse<ExternalContactDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // GET /api/v1/external/projects/{id}/organizations
        group.MapGet("/projects/{id:guid}/organizations", GetOrganizations)
            .WithName("GetExternalProjectOrganizations")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.ReadProjectOrganizations)
            .WithSummary("Get organizations linked to contacts on a Secure Project")
            .Produces<ExternalCollectionResponse<ExternalOrganizationDto>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // PATCH /api/v1/external/todos/{id} — update a to-do
        group.MapPatch("/todos/{id:guid}", UpdateTodo)
            .WithName("UpdateExternalTodo")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.UpdateTodo)
            .WithSummary("Update a to-do (PATCH semantics — only provided fields are changed)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---------------------------------------------------------------------------------------
        // Delete-own (spaarke-SPA-external-access-platform-r3 task 032, FR-26) — the first DELETE routes on this plane.
        //
        // Hard delete of a document, to-do or event the CALLER created (the task-030 stamp), while the caller still holds
        // Read on every parent this plane authorizes (the modelled parent lookups; other lookups on the row are not
        // consulted). One check decides all three (AuthorizeDeleteOwnAsync); no access level
        // and no Dataverse role lets a caller delete someone else's row here. General delete stays a Dataverse role in the
        // model-driven app. There is no DELETE for messages (owner 2026-10-10: messages are not deletable). The service
        // request delete (owner 2026-10-11, option A) is the fourth route below.
        // ---------------------------------------------------------------------------------------

        group.MapDelete("/documents/{id:guid}", DeleteOwnDocument)
            .WithName("DeleteOwnExternalDocument")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.DeleteDocument)
            .WithSummary("Delete a document the caller created, and its file (creator stamp + Read on its parent)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapDelete("/todos/{id:guid}", DeleteOwnTodo)
            .WithName("DeleteOwnExternalTodo")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.DeleteTodo)
            .WithSummary("Delete a to-do the caller created (creator stamp + Read on its root)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapDelete("/events/{id:guid}", DeleteOwnEvent)
            .WithName("DeleteOwnExternalEvent")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.DeleteEvent)
            .WithSummary("Delete a calendar event the caller created (creator stamp + Read on its root)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Owner decision 2026-10-11 (task 032 follow-up, FR-26), option A: the REQUESTER may delete a service request that has
        // no related row at all; any related row (documents, messages, threads, events, to-dos, memos, analyses, signals)
        // is a 409 has_related_records, and the requester asks legal to recall it by posting on the request's thread
        // (POST /servicerequests/{id}/messages, task 034). Hard delete.
        group.MapDelete("/servicerequests/{id:guid}", DeleteOwnServiceRequest)
            .WithName("DeleteOwnExternalServiceRequest")
            .RequireWorkforceCeiling(WorkforceRoleCeilingGate.DeleteServiceRequest)
            .WithSummary("Delete a service request the caller requested, while it is open and has no related records (else 409 service_request_closed or has_related_records)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    // =========================================================================
    // Handlers
    // =========================================================================

    private static async Task<IResult> GetProjects(
        HttpContext httpContext,
        ExternalDataService dataService,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // Read-bearing projects only (task 136 · C2): GetAccessibleProjectIds is a Read-filtered view, so a
        // project the caller holds nothing on is never listed — its name and id are not disclosed.
        var projectIds = callerContext.GetAccessibleProjectIds().ToList();
        if (projectIds.Count == 0)
            return Results.Ok(new ExternalCollectionResponse<ExternalProjectDto>());

        // Task 105: the service's response carries `truncated` when the list was cut short (additive field).
        return Results.Ok(await dataService.GetProjectsAsync(projectIds, ct));
    }

    private static async Task<IResult> GetProjectById(
        Guid id,
        HttpContext httpContext,
        ExternalDataService dataService,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        if (!HoldsReadOnProject(callerContext, id))
            return DenyProject();

        // Fix round 3: a project in the caller's set that is no longer there gets the same response, body included.
        var project = await dataService.GetProjectByIdAsync(id, ct);
        return project is null ? DenyProject() : Results.Ok(project);
    }

    /// <summary>The ONE refusal of the single-project read: no Read on it, or it is not there.</summary>
    private static IResult DenyProject() =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: "You do not have access to this project");

    // -------------------------------------------------------------------------------------------
    // Documents on every core record (spaarke-SPA-external-access-platform-r3 task 031, FR-24).
    //
    // ONE implementation each of list, download, versions and upload, generalized over the document
    // parent (project, matter, work assignment, service request), as task 029 did for to-dos. The route
    // handlers are thin adapters that name their parent kind. The project routes keep their templates,
    // names, statuses and messages: "project" is now one row of the parent map, not a separate code path.
    // -------------------------------------------------------------------------------------------

    private static async Task<IResult> ListDocumentsForParent(
        ExternalDataService.DocumentParentKind parentKind,
        Guid parentId,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges,
        ILogger logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // ADR-003: an inaccessible parent DENIES, never an empty list (task 136).
        // Task 036 fix round 1 (F4): the rights are confirmed against Dataverse exactly as the upload route confirms them, so
        // `canCreate` is the upload route's own answer for a caller whose access Dataverse decided (one probe for the record
        // in hand, plus the sprk_document Create privilege when Dataverse answers AppendTo). Read is unchanged: Dataverse
        // only widens a parent that already holds Read. Every other caller is asked nothing (WithDataverseRightsAsync).
        // An unanswered Dataverse question offers no upload (canCreate: false, a UI affordance only; fix round 4, F1).
        var (rights, upstreamFault, _) = await RightsForDocumentParentAsync(
            callerContext, parentKind, parentId, dataService, modules, ct, CallerRightsReader(probe, httpContext), logger,
            CallerPrivilegeReader(probe, httpContext), hideInvoices);
        if (upstreamFault is not null) return upstreamFault;
        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return DenyDocumentParent(parentKind);

        var documents = await VisibleDocumentsAsync(parentKind, parentId, callerContext, dataService, hideInvoices, logger, ct);

        // #3154 review round 2 (#3619): each affordance is decided on the principal its write route would hand its handler, so a
        // right only the linked WorkforceHome contact's grants give is not offered where the role does not let that contact use
        // it (the same principal unless that term is bound; otherwise the parent's rights are read again on it).
        async Task<Spaarke.Dataverse.AccessRights> RightsForRouteAsync(IReadOnlyList<WorkforceCeilingRequirement> routeCeiling)
        {
            var bound = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(callerContext, privileges, routeCeiling, ct);
            if (ReferenceEquals(bound, callerContext))
                return rights;
            var (boundRights, boundFault, _) = await RightsForDocumentParentAsync(
                bound, parentKind, parentId, dataService, modules, ct, CallerRightsReader(probe, httpContext), logger,
                CallerPrivilegeReader(probe, httpContext), hideInvoices);
            return boundFault is null ? boundRights : Spaarke.Dataverse.AccessRights.None;
        }

        // The upload route's own Create check, on the rights just used for Read (task 054 review: a ViewOnly reader
        // must not be offered an upload that can only fail) — and, since R4 task 002, the workforce ceiling the upload
        // route declares, so a workforce contact whose role cannot create a document is not offered an upload that the
        // route's ceiling filter refuses (FR-06).
        var canCreate = rights.HasFlag(Spaarke.Dataverse.AccessRights.Create)
                        && await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, UploadCeiling(parentKind), ct)
                        && (await RightsForRouteAsync(UploadCeiling(parentKind))).HasFlag(Spaarke.Dataverse.AccessRights.Create);

        // R4 D-27 (#2962): the delete-own route's list-level answer, so a workforce contact whose role cannot delete a
        // document is not offered a Delete the route's ceiling filter refuses. That route asks Read on the row's parents
        // (this parent's Read was just confirmed above) and declares DeleteCeiling; for a Dataverse-decided caller it also
        // asks Dataverse's Delete on the row, so the list asks that caller's sprk_document Delete privilege (review F4).
        var canDelete = rights.HasFlag(Spaarke.Dataverse.AccessRights.Read)
                        && await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, DeleteCeiling(parentKind), ct)
                        && (await RightsForRouteAsync(DeleteCeiling(parentKind))).HasFlag(Spaarke.Dataverse.AccessRights.Read)
                        && await DataverseAdmitsDeleteAsync(callerContext, CallerPrivilegeReader(probe, httpContext), DeleteDocumentPrivilege, logger, ct);

        // #3433, D-58 (#3744): every row says whether the delete route would admit it — the list-level answer AND the route's own
        // row decision (DeleteOwnRowDecisionAsync: the creator stamp, Read on EVERY parent the row is filed under, and for a
        // Dataverse-decided caller Dataverse's Delete on the row), asked for the principal the route's ceiling filter would hand
        // its handler. Never the creator stamp alone: a row also filed under a record the caller cannot read is false. The route
        // still decides every delete. Review F1: when that principal is narrower than the list's (#3154), the row must also pass
        // the list's own hiding rules for it (the route's steps 3 and 4), decided over what the list already read.
        var deletePrincipal = canDelete
            ? await WorkforceRoleCeilingGate.PrincipalForRouteAsync(callerContext, privileges, DeleteCeiling(parentKind), ct)
            : callerContext;
        var rowCanDelete = await RowDeleteAffordancesAsync(
            ExternalDataService.DeletableKind.Document,
            documents.Value.Select(d => new DeleteAffordanceRow(d.SprkDocumentid, d.DeleteTarget, d.RuleRoots, d.InvoiceLinks)).ToList(),
            canDelete, callerContext, deletePrincipal,
            // The list's own parent: its Read was just decided above (unless the route binds another principal, then it is read).
            ReferenceEquals(deletePrincipal, callerContext)
                ? (new ExternalDataService.DeleteTargetParent(parentKind, parentId), rights & Spaarke.Dataverse.AccessRights.Read)
                : null,
            hiding => RouteParentReader(deletePrincipal, dataService, modules, hiding),
            RememberedRowRightsReader(deletePrincipal, probe, httpContext), dataService, hideInvoices, logger, ct);
        for (var i = 0; i < documents.Value.Count; i++)
            documents.Value[i].CanDelete = rowCanDelete[i];

        return Results.Ok(new ExternalDocumentListResponse
        {
            Value = documents.Value,
            Truncated = documents.Truncated,
            CanCreate = canCreate,
            // R4 D-27 (#2962): the list-level answer computed above; the per-row half is on each row (#3433).
            CanDelete = canDelete,
        });
    }

    /// <summary>
    /// The documents the list route returns for a parent the caller already holds Read on: the parent's documents
    /// (<see cref="ExternalDataService.GetDocumentsAsync"/>, with its root rule and narrowing) minus those of an invoice the caller may
    /// not see.
    /// </summary>
    private static async Task<ExternalCollectionResponse<ExternalDocumentDto>> VisibleDocumentsAsync(
        ExternalDataService.DocumentParentKind parentKind, Guid parentId, CallerPrincipal caller, ExternalDataService dataService,
        ExternalInvoiceHiding? hideInvoices, ILogger logger, CancellationToken ct) =>
        // Task 130-0 fix round 1: a document that belongs to an invoice the caller may not see (sprk_invoice or sprk_relatedinvoice)
        // is hidden, even when it is also filed under this record (one seam call per page).
        await HideInvoiceLinkedAsync(
            await dataService.GetDocumentsAsync(parentKind, parentId, caller, ct), caller, hideInvoices, logger, "documents", ct);

    /// <summary>
    /// The ids of the documents the caller's own <c>GET /{parent}/{id}/documents</c> would list (spaarke-intake-pipeline-r1 task 024, for
    /// the run-status route's output ids): the list route's workforce ceiling (<see cref="ReadCeiling"/>, the set its group filter checks),
    /// its Read check on the parent (<see cref="RightsForDocumentParentAsync"/>, app-only, as the download route asks it) and its query and
    /// invoice rule (<see cref="VisibleDocumentsAsync"/>). A ceiling the caller does not meet, and no Read, are the empty set;
    /// <see langword="null"/> when the check could not be made (its 503), so the caller can answer "unavailable", never a partial list.
    /// Issue #3519: the result also says whether the list was cut short (<see cref="ExternalCollectionResponse{T}.Truncated"/>: it hit its row
    /// cap, or a narrowing, invoice-hiding or ancestor read failed part-way and dropped rows), so a caller does not read an id the list did
    /// not reach as one the list would not show. A complete list (a ceiling or Read refusal included) says <c>false</c>.
    /// </summary>
    internal static async Task<ListedDocumentIds?> ListedDocumentIdsAsync(
        ExternalDataService.DocumentParentKind parentKind, Guid parentId, CallerPrincipal caller, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDataversePrivilegeChecker privileges, ExternalInvoiceHiding? hideInvoices, ILogger logger,
        CancellationToken ct)
    {
        // Review 2 F4: the list route's ceiling first — a caller the list would refuse (403) sees none of its ids here either.
        if (!await WorkforceRoleCeilingGate.AdmitsAsync(caller, privileges, ReadCeiling(parentKind), ct))
            return new ListedDocumentIds(new HashSet<Guid>(), Truncated: false);

        var (rights, upstreamFault, _) = await RightsForDocumentParentAsync(
            caller, parentKind, parentId, dataService, modules, ct, hideInvoices: hideInvoices);
        if (upstreamFault is not null)
            return null;
        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return new ListedDocumentIds(new HashSet<Guid>(), Truncated: false);

        var documents = await VisibleDocumentsAsync(parentKind, parentId, caller, dataService, hideInvoices, logger, ct);
        return new ListedDocumentIds(
            documents.Value
                .Select(d => Guid.TryParse(d.SprkDocumentid, out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty)
                .ToHashSet(),
            documents.Truncated);
    }

    /// <summary>The ids <see cref="ListedDocumentIdsAsync"/> found, and whether the list they came from was cut short (issue #3519).</summary>
    /// <param name="Ids">The ids the caller's own document list returned.</param>
    /// <param name="Truncated">The list was cut short (it hit its row cap, or a narrowing, invoice-hiding or ancestor read failed part-way),
    /// so it may hold more than <paramref name="Ids"/>.</param>
    internal sealed record ListedDocumentIds(IReadOnlySet<Guid> Ids, bool Truncated);

    /// <summary>The workforce ceiling the document LIST route of a parent kind declares (its <c>RequireWorkforceCeiling</c>), so the
    /// route and <see cref="ListedDocumentIdsAsync"/> read one definition.</summary>
    private static IReadOnlyList<WorkforceCeilingRequirement> ReadCeiling(ExternalDataService.DocumentParentKind parentKind) =>
        parentKind switch
        {
            ExternalDataService.DocumentParentKind.Project => WorkforceRoleCeilingGate.ReadProjectDocuments,
            ExternalDataService.DocumentParentKind.Matter => WorkforceRoleCeilingGate.ReadMatterDocuments,
            ExternalDataService.DocumentParentKind.WorkAssignment => WorkforceRoleCeilingGate.ReadWorkAssignmentDocuments,
            ExternalDataService.DocumentParentKind.ServiceRequest => WorkforceRoleCeilingGate.ReadServiceRequestDocuments,
            _ => Array.Empty<WorkforceCeilingRequirement>(), // AdmitsAsync refuses an empty set
        };

    /// <summary>The <c>sprk_document</c> Delete privilege, as the privilege reader names it.</summary>
    internal const string DeleteDocumentPrivilege = "prvDeletesprk_Document";

    /// <summary>The <c>sprk_event</c> Delete privilege, as the privilege reader names it (the events lists' and GET's <c>canDelete</c>).</summary>
    internal const string DeleteEventPrivilege = "prvDeletesprk_Event";

    /// <summary>
    /// R4 D-27 review F4: for a caller whose access Dataverse decides (<see cref="CallerPrincipal.DataverseConfirmsWrites"/>), the
    /// delete route also needs Dataverse's Delete on the row (<see cref="AuthorizeDeleteOwnAsync"/> step 2b), so the list offers
    /// Delete only when the caller holds the row kind's Delete privilege (<c>sprk_document</c>: <see cref="DeleteDocumentPrivilege"/>;
    /// <c>sprk_event</c>: <see cref="DeleteEventPrivilege"/>), asked through the same reader the list's
    /// <c>canCreate</c> uses. Every other caller is asked nothing (<see langword="true"/>). An unanswered question (no
    /// answer, or a throw) is <see langword="false"/>; only the caller's own cancellation is rethrown. Whether that privilege's
    /// depth reaches a given row's owner is per row: since #3433 the lists answer it on each row the caller created
    /// (<see cref="RowDeleteAffordancesAsync"/>) and <c>GET /events/{id}</c> on its row, through the route's own
    /// <see cref="RowDeleteDecisionAsync"/>.
    /// </summary>
    private static async Task<bool> DataverseAdmitsDeleteAsync(
        CallerPrincipal caller,
        Func<string, CancellationToken, Task<bool?>> readCallerPrivilege,
        string privilege,
        ILogger logger,
        CancellationToken ct)
    {
        if (!caller.DataverseConfirmsWrites)
            return true;

        bool? holds;
        try
        {
            holds = await readCallerPrivilege(privilege, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogWarning(ex,
                "[WF-AUTHZ] Whether the caller holds {Privilege} could not be read: the list offers no Delete.", privilege);
            return false;
        }

        if (holds is null)
        {
            logger.LogWarning(
                "[WF-AUTHZ] Dataverse gave no answer whether the caller holds {Privilege}: the list offers no Delete.",
                privilege);
            return false;
        }

        return holds.Value;
    }

    /// <summary>
    /// The workforce ceiling the document delete route (<c>DELETE /documents/{id}</c>, its <c>RequireWorkforceCeiling</c>)
    /// declares for a document under a parent of this kind: one route serves every kind, so every kind maps to its set.
    /// </summary>
    private static IReadOnlyList<WorkforceCeilingRequirement> DeleteCeiling(ExternalDataService.DocumentParentKind parentKind) =>
        parentKind switch
        {
            ExternalDataService.DocumentParentKind.Project
                or ExternalDataService.DocumentParentKind.Matter
                or ExternalDataService.DocumentParentKind.WorkAssignment
                or ExternalDataService.DocumentParentKind.ServiceRequest => WorkforceRoleCeilingGate.DeleteDocument,
            _ => Array.Empty<WorkforceCeilingRequirement>(), // AdmitsAsync refuses an empty set
        };

    /// <summary>The workforce ceiling the upload route of a document parent kind declares (its <c>RequireWorkforceCeiling</c>).</summary>
    private static IReadOnlyList<WorkforceCeilingRequirement> UploadCeiling(ExternalDataService.DocumentParentKind parentKind) =>
        parentKind switch
        {
            ExternalDataService.DocumentParentKind.Project => WorkforceRoleCeilingGate.UploadProjectDocument,
            ExternalDataService.DocumentParentKind.Matter => WorkforceRoleCeilingGate.UploadMatterDocument,
            ExternalDataService.DocumentParentKind.WorkAssignment => WorkforceRoleCeilingGate.UploadWorkAssignmentDocument,
            ExternalDataService.DocumentParentKind.ServiceRequest => WorkforceRoleCeilingGate.UploadServiceRequestDocument,
            _ => Array.Empty<WorkforceCeilingRequirement>(), // AdmitsAsync refuses an empty set
        };

    /// <summary>
    /// Streams a document's content to an authorized external caller.
    ///
    /// <b>Authz-before-stream (highest-consequence property).</b> Authorization — Read on the parent AND
    /// document→parent scoping — is fully enforced BEFORE any SPE pointer resolution or Graph read.
    /// An unauthorized caller receives 403 with NO bytes and NO Graph call. Broker-only: streaming uses
    /// the existing app-only <see cref="SpeFileStore.DownloadFileAsync(string, string, CancellationToken)"/>
    /// — NOT the OBO path — and no Graph pointer (driveId/itemId) is ever returned to the client.
    /// </summary>
    private static async Task<IResult> DownloadDocumentForParent(
        ExternalDataService.DocumentParentKind parentKind,
        Guid id,
        Guid documentId,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        IDocumentStorageResolver storageResolver,
        ISpeFileOperations fileStore,
        ILogger<Program> logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // ── AUTHORIZATION FIRST — nothing below reads SPE/Graph until BOTH checks pass ──
        // (1) Read on the parent (task 136 · C2). Presence in the caller's map is NOT enough: a Secure
        //     project reached only through an organization grant used to sit there with no rights, and this
        //     route then streamed its documents app-only.
        var (rights, upstreamFault, _) = await RightsForDocumentParentAsync(
            callerContext, parentKind, id, dataService, modules, ct, hideInvoices: hideInvoices);
        if (upstreamFault is not null) return upstreamFault;
        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
        {
            logger.LogWarning("[EXT-DOWNLOAD] Contact {ContactId} denied — no access to {ParentKind} {ParentId}",
                callerContext.ContactId, parentKind, id);
            return DenyDocumentParent(parentKind);
        }

        // (2) Document→parent scoping — the requested document MUST belong to the requested record through
        //     that record type's own lookup. A mismatch OR a non-existent document is a uniform 403 (do not
        //     leak document existence). This is an app-only Dataverse authorization read — it resolves NO
        //     Graph pointer.
        //     Fix round for task 039 (ExternalMultiRootRule, owner decision 2026-10-12, option B): a document also filed to
        //     a SECURE root the caller cannot read (or one whose secure state cannot be read) is withheld exactly as one not
        //     under this parent, with the SAME response, so the answer cannot be used to tell whether such a document
        //     exists. Without it a reader of project P who knew the id of a document filed to P and to secure matter M
        //     downloaded it through P's route.
        var document = await dataService.GetDocumentParentAndNameAsync(parentKind, documentId, ct);
        var documentName = document.DocumentName;
        var (readable, invoiceFaulted) = await IsDocumentReadableUnderAsync(
            document, documentId, id, callerContext, dataService, ct, hideInvoices, logger);
        if (invoiceFaulted) return InvoiceUnreadableProblem();
        if (!readable)
        {
            logger.LogWarning(
                "[EXT-DOWNLOAD] Contact {ContactId} denied — document {DocumentId} not in {ParentKind} {ParentId}, also filed to a secure record the caller cannot read, or hidden by the document narrowing",
                callerContext.ContactId, documentId, parentKind, id);
            return DenyDocumentNotUnderParent(parentKind);
        }

        // ── AUTHORIZED — only now resolve SPE pointers (server-side) and stream app-only ──
        try
        {
            var (driveId, itemId) = await storageResolver.GetSpePointersAsync(documentId, ct);

            // App-only download (broker-only). MUST NOT be the OBO DownloadFileAsUserAsync path.
            var stream = await fileStore.DownloadFileAsync(driveId, itemId, ct);
            if (stream is null)
            {
                return DocumentContentNotAvailable();
            }

            // An email file goes out without its blind-copy line; one whose header cannot be read does not go out.
            stream = await PortalEmailFile.OpenAsync(document, stream, ct);
            if (stream is null)
            {
                logger.LogWarning(
                    "[EXT-DOWNLOAD] Document {DocumentId} is an email file whose header could not be read; not served", documentId);
                return DocumentContentNotAvailable();
            }

            logger.LogInformation(
                "[EXT-DOWNLOAD] Contact {ContactId} downloaded document {DocumentId} from {ParentKind} {ParentId}",
                callerContext.ContactId, documentId, parentKind, id);

            // application/octet-stream + attachment: force download of untrusted external content
            // (no inline rendering). Pointers are never surfaced to the client.
            var downloadName = string.IsNullOrWhiteSpace(documentName) ? documentId.ToString() : documentName;
            return Results.File(stream, "application/octet-stream", fileDownloadName: downloadName);
        }
        catch (SdapProblemException ex)
        {
            // Post-authorization storage-state problems (document_not_found / no_file_attached /
            // mapping_missing_*) — surface the resolver's stable code + status.
            return Results.Problem(statusCode: ex.StatusCode, title: ex.Title, detail: ex.Detail,
                extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
        }
    }

    private static IResult DocumentContentNotAvailable() =>
        Results.Problem(statusCode: 404, title: "Not Found", detail: "Document content is not available.");

    // -------------------------------------------------------------------------------------------
    // To-do list + create, shared across all three accessible roots (task 029 / FR-08).
    //
    // There is ONE implementation of list-a-to-do and ONE of create-a-to-do. The six route handlers
    // below are thin adapters that name their root kind. Three copies of an authorization sequence
    // is how the read plane and the write plane drifted apart in the first place.
    // -------------------------------------------------------------------------------------------

    private static async Task<IResult> ListTodosForRoot(
        ExternalDataService.TodoRootKind rootKind,
        Guid rootId,
        HttpContext httpContext,
        ExternalDataService dataService,
        CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges,
        ILogger logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // ADR-003: an out-of-scope root DENIES. It must never fall through to an empty collection —
        // "[]" is indistinguishable from "this root has no to-dos", so a denial rendered as an empty
        // list is a denial the caller (and any auditor) cannot see.
        //
        // Read is the gate. For a project this is exactly the membership test it replaces: every
        // participation carries a level, and the lowest (ViewOnly) already maps to Read — so no
        // caller who could list project to-dos before can be denied now.
        var rights = RightsForRoot(callerContext, rootKind, rootId);
        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return DenyRoot(rootKind);

        // Task 130-0 fix round 1: a to-do that belongs to an invoice the caller may not see is hidden (one seam call per page).
        var todos = await HideInvoiceLinkedAsync(
            await dataService.GetTodosAsync(rootKind, rootId, callerContext, ct), callerContext, hideInvoices, logger, "todos", ct);

        // Task 036 fix round 1 (F4) told a caller whose access Dataverse decided whether the to-do create route would admit
        // them on THIS root. R4 task 002 (FR-06) tells EVERY caller: their /me level does not carry a per-record right on a
        // matter or work assignment, so the SPA asks the record. See CanCreateUnderRootAsync for what is asked of whom.
        return Results.Ok(new ExternalCollectionResponse<ExternalTodoDto>
        {
            Value = todos.Value,
            Truncated = todos.Truncated,
            CanCreate = await CanCreateUnderRootAsync(
                callerContext, rootKind, rootId, TodoSourceAccessFilter.CreateTodoPrivilege, CreateTodoCeiling(rootKind),
                httpContext, probe, privileges, logger, ct),
        });
    }

    /// <summary>
    /// Whether the create route for a child of one root kind would admit this caller on this root — the <c>canCreate</c> of
    /// the root's to-do and event lists (spaarke-SPA-external-access-platform-r4 task 002, FR-06; task 036 F4 before it,
    /// for Dataverse-decided callers only). It is the create route's own decision, in the create route's order, minus the
    /// request-body checks:
    /// </summary>
    /// <remarks>
    /// <list type="number">
    /// <item>the workforce ceiling the create route declares (<see cref="WorkforceRoleCeilingGate.AdmitsAsync"/>): read only
    /// for a workforce contact, and then the role read the list route's own ceiling filter has just made (cached);</item>
    /// <item>Create in <see cref="RightsForRootWriteAsync"/> — the principal's rights on the root, widened by Dataverse's
    /// answer (AppendTo on the root + <paramref name="childCreatePrivilege"/>) ONLY for a caller whose access Dataverse
    /// decides: one probe for the record in hand, the same the create route makes. Every other caller is asked
    /// nothing.</item>
    /// </list>
    /// <para>An unanswered Dataverse question offers no create (<c>false</c>, a UI affordance only; task 036 fix round 4,
    /// F1); the create route itself answers that caller a retry-able 503. The caller's Read on the root has already been
    /// checked by the list.</para>
    /// </remarks>
    private static async Task<bool> CanCreateUnderRootAsync(
        CallerPrincipal caller, ExternalDataService.TodoRootKind rootKind, Guid rootId, string childCreatePrivilege,
        IReadOnlyList<WorkforceCeilingRequirement> createCeiling, HttpContext httpContext, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges, ILogger logger, CancellationToken ct)
    {
        if (!await WorkforceRoleCeilingGate.AdmitsAsync(caller, privileges, createCeiling, ct))
            return false;

        // #3154 review round 2 (#3619): decided on the principal the create route would hand its handler — a right only the
        // linked WorkforceHome contact gives is not offered where the role does not let that contact create.
        caller = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(caller, privileges, createCeiling, ct);
        var createRights = await RightsForRootWriteAsync(
            caller, rootKind, rootId, CallerRightsReader(probe, httpContext), logger, ct,
            childCreatePrivilege, CallerPrivilegeReader(probe, httpContext));
        return createRights.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Create);
    }

    /// <summary>The workforce ceiling the to-do create route of a root kind declares (its <c>RequireWorkforceCeiling</c>).</summary>
    private static IReadOnlyList<WorkforceCeilingRequirement> CreateTodoCeiling(ExternalDataService.TodoRootKind rootKind) =>
        rootKind switch
        {
            ExternalDataService.TodoRootKind.Project => WorkforceRoleCeilingGate.CreateProjectTodo,
            ExternalDataService.TodoRootKind.Matter => WorkforceRoleCeilingGate.CreateMatterTodo,
            ExternalDataService.TodoRootKind.WorkAssignment => WorkforceRoleCeilingGate.CreateWorkAssignmentTodo,
            _ => Array.Empty<WorkforceCeilingRequirement>(), // a deny state: AdmitsAsync refuses an empty set
        };

    /// <summary>The workforce ceiling the event create route of a root kind declares (its <c>RequireWorkforceCeiling</c>).</summary>
    private static IReadOnlyList<WorkforceCeilingRequirement> CreateEventCeiling(ExternalDataService.TodoRootKind rootKind) =>
        rootKind switch
        {
            ExternalDataService.TodoRootKind.Project => WorkforceRoleCeilingGate.CreateProjectEvent,
            ExternalDataService.TodoRootKind.Matter => WorkforceRoleCeilingGate.CreateMatterEvent,
            ExternalDataService.TodoRootKind.WorkAssignment => WorkforceRoleCeilingGate.CreateWorkAssignmentEvent,
            _ => Array.Empty<WorkforceCeilingRequirement>(), // a deny state: AdmitsAsync refuses an empty set
        };

    /// <summary>The events list's own ceiling for a root (Read on the root's table and on <c>sprk_event</c>) — what
    /// <c>GET /events/{id}</c> asks of each parent (R4 task 014b, uac-r2 gate F1).</summary>
    private static IReadOnlyList<WorkforceCeilingRequirement> ReadEventsCeiling(ExternalDataService.TodoRootKind rootKind) =>
        rootKind switch
        {
            ExternalDataService.TodoRootKind.Project => WorkforceRoleCeilingGate.ReadProjectEvents,
            ExternalDataService.TodoRootKind.Matter => WorkforceRoleCeilingGate.ReadMatterEvents,
            ExternalDataService.TodoRootKind.WorkAssignment => WorkforceRoleCeilingGate.ReadWorkAssignmentEvents,
            _ => Array.Empty<WorkforceCeilingRequirement>(), // a deny state: AdmitsAsync refuses an empty set
        };

    private static async Task<IResult> CreateTodoForRoot(
        ExternalDataService.TodoRootKind rootKind,
        Guid rootId,
        CreateExternalTodoRequest request,
        HttpContext httpContext,
        ExternalDataService dataService,
        IRecordOwnershipResolver ownership,
        CallerRecordAccessProbe probe,
        ILogger logger,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // 🔴 THE CREATE-SIDE LEVEL DECISION (task 029), made HERE and not left implicit.
        //
        // The task file framed this as a forced choice: either follow task 009's precedent that
        // "membership implies write" for matter/work assignment, or block create on those roots
        // entirely — because their accessible sets were bare id sets carrying no level.
        //
        // BOTH BRANCHES ARE OBSOLETE. Tasks 032 + 033 (FR-19) gave CallerPrincipal a per-record
        // (id -> AccessRights) map for matters and work assignments too; the id sets are DERIVED
        // from those maps. So all three roots are gated identically on Create, with no root for
        // which membership implies anything. A ViewOnly matter participant cannot create here, which
        // is the same answer a ViewOnly project participant has always got.
        //
        // ADR-003 fail closed: this runs BEFORE any Dataverse write, and RightsForRoot returns None
        // for a root the caller cannot reach — so out-of-scope and insufficient-rights are one
        // check, and a root type added to one branch cannot be forgotten in the other.
        // Task 036 (FR-20): a caller whose access Dataverse decided is confirmed against Dataverse on the root (AppendTo) AND,
        // since fix round 1 (F1), on their own Create privilege on sprk_todo — the to-do is written app-only.
        // Fix round 4 (F1): Create missing only because Dataverse gave no answer is a retry-able 503, not a denial.
        var confirmed = await RightsForRootWriteAsync(
            callerContext, rootKind, rootId, CallerRightsReader(probe, httpContext), logger, ct,
            TodoSourceAccessFilter.CreateTodoPrivilege, CallerPrivilegeReader(probe, httpContext));
        if (confirmed.IsUnavailableFor(Spaarke.Dataverse.AccessRights.Create))
            return DataverseRightsUnavailable();
        if (!confirmed.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Create))
            return Results.Problem(statusCode: 403, title: "Forbidden",
                detail: "Your access level does not permit creating to-dos on this record",
                extensions: new Dictionary<string, object?>
                {
                    ["reasonCode"] = "sdap.access.deny.insufficient_rights"
                });

        if (string.IsNullOrWhiteSpace(request.SprkName))
            return Results.Problem(statusCode: 400, title: "Bad Request",
                detail: "sprk_name is required");

        // Task 106: sprk_todo.sprk_duedate is a calendar date (Dataverse Date Only); refuse what is not one rather than
        // let Dataverse answer 400 behind a 500.
        if (DueDateProblem(request.SprkDuedate) is { } badDueDate)
            return badDueDate;

        // The parent flows from the ROUTE — the owner's "flows from the creation context". The
        // caller cannot name a parent in the body: CreateExternalTodoRequest is a closed DTO with no
        // regarding member, so the root gated above is necessarily the root written.
        //
        // Task 146: the to-do is owned by its ROOT's team — the named Secure team when the root is secure — resolved
        // before anything is written. A refusal is a ProblemDetails, and nothing is created.
        var rootEntity = ExternalDataService.TryGetRootBinding(rootKind)!.EntityLogicalName;
        var (owningTeamId, refusal) = await ResolveChildOwnerAsync(ownership, rootEntity, rootId, "to-do", ct);
        if (refusal is not null)
            return refusal;

        // Task 152 (#1044 split): the calling contact is the triggering person — it becomes Assigned To. A workforce
        // systemuser with no linked contact carries Guid.Empty here; the to-do is then created unassigned (logged).
        // Task 030 (FR-25): the resolved principal is also the creator stamp — never anything from the request body.
        var created = await dataService.CreateTodoAsync(
            rootKind,
            rootId,
            request,
            owningTeamId,
            callerContext.ContactId == Guid.Empty ? null : callerContext.ContactId,
            callerContext,
            ct);
        return Results.Created($"/api/v1/external/todos/{created.SprkTodoid}", created);
    }

    /// <summary>
    /// The owner of a child created on this surface (unified-access-control-r2 task 146, C10 part 2): resolved
    /// record-first from the ROOT the route names, through the ONE resolver — the named Secure team when the root is
    /// secure, the root's business-unit default team otherwise. Every create here is app-only, so without it
    /// Dataverse makes the BFF application user the owner, in the root business unit, readable by any root-BU user
    /// with ordinary depth: the hole that left a secure project's children unisolated.
    /// </summary>
    /// <remarks>
    /// <para><b>A refusal</b> (the root missing or unreadable, flagged secure but not isolated, its team missing) is
    /// a 409 ProblemDetails carrying the stable <see cref="RecordOwnerRefusal"/> code as <c>reasonCode</c> and a detail
    /// naming the reason. Nothing is written — the external upload resolves this BEFORE the bytes go to SPE.</para>
    /// <para><b>A Dataverse fault</b> during resolution is not a refusal: it propagates as the request's 5xx
    /// (PR #1045 F2), so a throttled read is retried rather than reported as a configuration problem.</para>
    /// <para>Contact access is untouched: contacts reach a root's children through these app-only routes, keyed on
    /// the root, whatever the child's owner.</para>
    /// </remarks>
    private static async Task<(Guid OwningTeamId, IResult? Refusal)> ResolveChildOwnerAsync(
        IRecordOwnershipResolver ownership, string rootEntityLogicalName, Guid rootId, string childNoun,
        CancellationToken ct)
    {
        var resolution = await ownership.ResolveOwnerAsync(
            new RecordOwnershipContext { TargetEntityLogicalName = rootEntityLogicalName, TargetRecordId = rootId },
            ct);

        if (resolution.IsOwned)
            return (resolution.OwningTeamId!.Value, null);

        return (Guid.Empty, Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerRefused(resolution, childNoun));
    }

    /// <summary>
    /// The caller's rights on one accessible root, whichever kind it is.
    /// </summary>
    /// <remarks>
    /// Hoisted out of <see cref="UpdateTodo"/> by task 029, which now shares it with list and create.
    /// Its own comment warned that "a future root type cannot be added to the scope branch while
    /// being forgotten in the rights branch" — three copies of the switch would have reintroduced
    /// exactly that risk one level up. Adding the fourth root (service request, task 028) is one arm
    /// here plus one row in <c>TodoRootBinding</c>.
    ///
    /// <para>None and Ambiguous return <see cref="Spaarke.Dataverse.AccessRights.None"/>, so they
    /// deny through the same expression as an out-of-scope root, and the caller cannot tell which
    /// happened.</para>
    /// </remarks>
    private static Spaarke.Dataverse.AccessRights RightsForRoot(
        CallerPrincipal caller, ExternalDataService.TodoRootKind rootKind, Guid rootId) => rootKind switch
        {
            ExternalDataService.TodoRootKind.Project => caller.GetEffectiveRights(rootId),
            ExternalDataService.TodoRootKind.Matter => caller.GetMatterRights(rootId),
            ExternalDataService.TodoRootKind.WorkAssignment => caller.GetWorkAssignmentRights(rootId),
            _ => Spaarke.Dataverse.AccessRights.None,
        };

    /// <summary>
    /// FR-20 (unified-access-control-r2 task 036, owner round 59 item 2): the ONE Dataverse confirmation of a write on this
    /// surface. For a caller whose own access Dataverse decided (<see cref="CallerPrincipal.DataverseConfirmsWrites"/>), the
    /// rights a write route checks are <paramref name="composed"/> widened by what Dataverse itself grants the caller on the
    /// target record, asked app-only naming the caller's resolved systemuser (<see cref="CallerRightsReader"/>; never OBO on
    /// this plane, task 036 option C, owner 2026-10-20). For every other caller it returns
    /// <paramref name="composed"/> unchanged and asks nothing, so their routes decide exactly as before.
    /// </summary>
    /// <remarks>
    /// <para><b>Why widen, not replace.</b> With the flag on, the caller's own term is Read only (the impersonated set
    /// confers Read). <paramref name="composed"/> can carry more only through the contact-grants union (a systemuser who is
    /// also a granted contact keeps those grants, B-17). So the write is allowed when the grants allow it OR Dataverse does,
    /// and never through a constant: no membership term reaches a flag-on composition.</para>
    /// <para><b>Read first.</b> Nothing is asked unless <paramref name="composed"/> holds Read: a record outside the caller's
    /// accessible set, or removed by the deny list or the Restricted veto, is refused by the route without a Dataverse
    /// call, so the vetoes stay in force.</para>
    /// <para><b>Fail closed (NFR-01), and a fault is not a denial</b> (fix round 4, F1). Dataverse's "no access" answer adds
    /// None, and the route refuses the write (403) unless the grants alone allow it. When Dataverse gives NO answer — the
    /// reader answers <see langword="null"/> (a timeout, a throttle or 5xx, an answer that is not about the user's access,
    /// no app-only client) or throws — it also adds None, and the rights it could not confirm are returned as
    /// <see cref="ConfirmedRights.Unanswered"/>: a gate that then lacks the right it needs answers a retry-able 503
    /// (<see cref="ConfirmedRights.IsUnavailableFor"/>) and writes nothing, rather than telling the user they have no
    /// access. No reader at all (a wiring defect) adds None as an answer. There is no fallback to membership, an app-only
    /// read or a constant. The caller's own cancellation is rethrown.</para>
    /// <para><b>A child create needs the child table's Create privilege too</b> (task 036 fix round 1, F1). The BFF writes
    /// the child app-only, so Dataverse never checks the caller's own Create privilege on the CHILD table. Dataverse adds
    /// <see cref="Spaarke.Dataverse.AccessRights.Create"/> here only when it answers AppendTo on the parent AND the caller
    /// holds <paramref name="childCreatePrivilege"/> (<see cref="CallerRecordAccessProbe.PrincipalHoldsPrivilegeAppOnlyAsync"/>,
    /// app-only naming the systemuser, uncached — the rule of the task 166 / G5 pairing of <c>TodoSourceAccessFilter</c> and
    /// <c>CommunicationRecordAuthorizationFilter</c>). The privilege is asked only when it can change the answer: Dataverse
    /// answered AppendTo and <paramref name="composed"/> does not already carry Create. No privilege named (a route that
    /// creates nothing — not a refusal, so nothing is logged), no reader or a false answer: Dataverse adds no Create
    /// (NFR-01). An unanswered privilege (<see langword="null"/> or a throw) adds no Create either, and marks Create
    /// <see cref="ConfirmedRights.Unanswered"/> (fix round 4, F1). Read, Write and Delete are unaffected, so the PATCH and
    /// delete-own confirmations (which name no child table) are unchanged.</para>
    /// <para>One Dataverse round trip per confirmed write (NFR-02), for the single record in hand; a child create that
    /// Dataverse answers with AppendTo adds the privilege read (<c>RetrieveUserSetOfPrivilegesByNames</c> on the
    /// systemuser).</para>
    /// </remarks>
    /// <param name="caller">The resolved principal.</param>
    /// <param name="composed">The rights the route computed from the principal.</param>
    /// <param name="entitySet">The target record's entity set (plural), as the probe needs it.</param>
    /// <param name="recordId">The target record.</param>
    /// <param name="readCallerRights">Asks Dataverse for the caller's rights on (entity set, id): the probe app-only, naming
    /// the caller's resolved systemuser (<see cref="CallerRightsReader"/>).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="childCreatePrivilege">The child table's Create privilege, by its live name (for example
    /// <c>prvCreatesprk_Todo</c>), on a route that creates a child under <paramref name="recordId"/>; <c>null</c> on a route
    /// that creates nothing (Dataverse then adds no Create).</param>
    /// <param name="readCallerPrivilege">Asks Dataverse whether the caller holds a named privilege
    /// (<see cref="CallerPrivilegeReader"/>).</param>
    internal static async Task<ConfirmedRights> WithDataverseRightsAsync(
        CallerPrincipal caller,
        Spaarke.Dataverse.AccessRights composed,
        string entitySet,
        Guid recordId,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>>? readCallerRights,
        ILogger logger,
        CancellationToken ct,
        string? childCreatePrivilege = null,
        Func<string, CancellationToken, Task<bool?>>? readCallerPrivilege = null)
    {
        if (!caller.DataverseConfirmsWrites || !composed.HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return new ConfirmedRights(composed, Spaarke.Dataverse.AccessRights.None);

        var dataverse = Spaarke.Dataverse.AccessRights.None;
        var unanswered = Spaarke.Dataverse.AccessRights.None;
        if (readCallerRights is null)
        {
            logger.LogError(
                "[WF-AUTHZ] No Dataverse rights reader for systemuser {SystemUserId} on {EntitySet} {RecordId}: the write is " +
                "confirmed by nothing and adds no rights (fail closed, task 036).",
                caller.SystemUserId, entitySet, recordId);
        }
        else
        {
            Spaarke.Dataverse.AccessRights? answer;
            try
            {
                answer = await readCallerRights(entitySet, recordId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
            {
                logger.LogError(ex,
                    "[WF-AUTHZ] Dataverse's rights for systemuser {SystemUserId} on {EntitySet} {RecordId} could not be read: " +
                    "the write adds no rights and is unavailable, not refused (NFR-01, task 036 fix round 4, F1).",
                    caller.SystemUserId, entitySet, recordId);
                answer = null;
            }

            if (answer is { } rights)
            {
                dataverse = rights;
            }
            else
            {
                // Fix round 4 (F1): no answer is not "no access". Nothing is granted, and the rights Dataverse could have
                // added are marked unanswered, so a gate that lacks one answers "try again" (503), not a denial.
                unanswered = SurfaceWriteRights;
                logger.LogWarning(
                    "[WF-AUTHZ] Dataverse gave no answer for systemuser {SystemUserId} on {EntitySet} {RecordId} (a timeout, " +
                    "a fault, or an answer not about the user): the write adds no rights and is unavailable, not refused " +
                    "(task 036 fix round 4, F1).",
                    caller.SystemUserId, entitySet, recordId);
            }
        }

        var surface = SurfaceRightsFromDataverse(dataverse);
        if (surface.HasFlag(Spaarke.Dataverse.AccessRights.Create) && !composed.HasFlag(Spaarke.Dataverse.AccessRights.Create))
        {
            // A route that creates nothing (PATCH to-do, delete-own) names no child privilege: Dataverse's AppendTo simply
            // adds no Create there, and that is not a refusal worth a warning (fix round 2, F2).
            if (childCreatePrivilege is null)
            {
                surface &= ~Spaarke.Dataverse.AccessRights.Create;
            }
            else
            {
                var holds = await CallerHoldsChildCreateAsync(caller, childCreatePrivilege, readCallerPrivilege, logger, ct)
                    .ConfigureAwait(false);
                if (holds != true)
                    surface &= ~Spaarke.Dataverse.AccessRights.Create;
                if (holds is null)
                    unanswered |= Spaarke.Dataverse.AccessRights.Create;
            }
        }

        logger.LogInformation(
            "[WF-AUTHZ] Dataverse-confirmed write rights for systemuser {SystemUserId} on {EntitySet} {RecordId}: Dataverse " +
            "{Dataverse} -> {Surface} (composed {Composed}; unanswered {Unanswered}; answered via {Path}).",
            caller.SystemUserId, entitySet, recordId, dataverse, surface, composed, unanswered,
            CallerRecordAccessProbe.AppOnlyNamedPrincipalPath);
        return new ConfirmedRights(composed | surface, unanswered);
    }

    /// <summary>The rights a Dataverse answer can add on this surface (<see cref="SurfaceRightsFromDataverse"/>).</summary>
    private const Spaarke.Dataverse.AccessRights SurfaceWriteRights =
        Spaarke.Dataverse.AccessRights.Read | Spaarke.Dataverse.AccessRights.Write
        | Spaarke.Dataverse.AccessRights.Delete | Spaarke.Dataverse.AccessRights.Create;

    /// <summary>
    /// <see cref="WithDataverseRightsAsync"/>'s answer (task 036 fix round 4, F1): the rights the write may use, and the
    /// rights Dataverse was asked about but gave no answer for.
    /// </summary>
    /// <param name="Rights">The composed rights widened by Dataverse's answer. Nothing unanswered is ever in here.</param>
    /// <param name="Unanswered">The rights Dataverse could have added but did not answer for (a timeout, a throttle or 5xx,
    /// an answer that is not about the user, no app-only client). Never a grant; only the reason a refusal is a 503.</param>
    internal readonly record struct ConfirmedRights(
        Spaarke.Dataverse.AccessRights Rights, Spaarke.Dataverse.AccessRights Unanswered)
    {
        /// <summary>
        /// Whether a gate that needs <paramref name="needed"/> must answer "try again" (a 503, nothing written) rather than
        /// "no access" (403): the right is missing, and only because Dataverse did not answer for it. A real denial, or a
        /// right the caller holds, is <c>false</c>.
        /// </summary>
        public bool IsUnavailableFor(Spaarke.Dataverse.AccessRights needed) =>
            !Rights.HasFlag(needed) && Unanswered.HasFlag(needed);
    }

    /// <summary>
    /// The reason code of a write refused because Dataverse could not confirm the caller's rights right now (task 036 fix
    /// round 4, F1): a timeout, a throttle or 5xx, or an answer that is not about the user. Retry-able; nothing was written.
    /// The PATCH and delete-own routes keep their own 503s (<see cref="TodoWriteUnavailableReasonCode"/>,
    /// <see cref="DeleteOwnUnavailableReasonCode"/>).
    /// </summary>
    internal const string DataverseUnavailableReasonCode = "sdap.access.dataverse_unavailable";

    /// <summary>
    /// The 503 of a create (to-do, event, document upload, message) whose rights Dataverse could not confirm right now
    /// (<see cref="ConfirmedRights.IsUnavailableFor"/>): the user is told to try again, never that they lack access.
    /// </summary>
    internal static IResult DataverseRightsUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Access check unavailable",
            detail: "Your access could not be confirmed right now, and nothing was written. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = DataverseUnavailableReasonCode });

    /// <summary>
    /// Whether the caller holds the child table's Create privilege (task 036 fix round 1, F1), for
    /// <see cref="WithDataverseRightsAsync"/>, on a route that names one. A blank name, no reader or a false answer is
    /// <c>false</c>; an unanswered read (<see langword="null"/> or a throw) is <see langword="null"/> (fix round 4, F1).
    /// Neither grants. Only the caller's own cancellation is rethrown.
    /// </summary>
    private static async Task<bool?> CallerHoldsChildCreateAsync(
        CallerPrincipal caller,
        string childCreatePrivilege,
        Func<string, CancellationToken, Task<bool?>>? readCallerPrivilege,
        ILogger logger,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(childCreatePrivilege) || readCallerPrivilege is null)
        {
            logger.LogWarning(
                "[WF-AUTHZ] The child-table Create privilege {Privilege} cannot be confirmed for systemuser {SystemUserId} " +
                "(blank name or no privilege reader): Dataverse's AppendTo adds no Create (fail closed, task 036 F1).",
                childCreatePrivilege, caller.SystemUserId);
            return false;
        }

        bool? holds;
        try
        {
            holds = await readCallerPrivilege(childCreatePrivilege, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError(ex,
                "[WF-AUTHZ] Whether systemuser {SystemUserId} holds {Privilege} could not be read: Dataverse adds no Create, " +
                "and the create is unavailable, not refused (NFR-01, task 036 fix round 4, F1).",
                caller.SystemUserId, childCreatePrivilege);
            return null;
        }

        if (holds is null)
        {
            logger.LogWarning(
                "[WF-AUTHZ] Dataverse gave no answer whether systemuser {SystemUserId} holds {Privilege}: Dataverse adds no " +
                "Create, and the create is unavailable, not refused (task 036 fix round 4, F1).",
                caller.SystemUserId, childCreatePrivilege);
            return null;
        }

        logger.LogInformation(
            "[WF-AUTHZ] Systemuser {SystemUserId} holds {Privilege}: {Holds} (task 036 F1).",
            caller.SystemUserId, childCreatePrivilege, holds);
        return holds;
    }

    /// <summary>
    /// Dataverse's rights on a record, in this surface's vocabulary (task 036): Read, Write and Delete as Dataverse answers
    /// them; <see cref="Spaarke.Dataverse.AccessRights.Create"/> — "may add a child (a to-do, document, event or message)
    /// under this record" — from Dataverse's <see cref="Spaarke.Dataverse.AccessRights.AppendTo"/> on it.
    /// </summary>
    /// <remarks>
    /// AppendTo, not Dataverse's own CreateAccess, because RetrievePrincipalAccess's CreateAccess on an existing record
    /// speaks of the caller's create privilege on the record's TABLE, not of attaching to this record: a user who can never
    /// create a project but can file a to-do against one would be refused, and the reverse let through. Attaching to a
    /// record is AppendTo everywhere else in the BFF (<c>OperationAccessPolicy</c>: <c>entity.associate_document</c>,
    /// <c>event.attach_regarding</c>, which also asks Read since #3181). Append, Share and Dataverse's CreateAccess carry nothing here.
    /// <para>The Create mapped here is then kept only when the caller also holds the child table's Create privilege
    /// (<see cref="WithDataverseRightsAsync"/>, task 036 fix round 1, F1): AppendTo says "may attach to this record", the
    /// privilege says "may create that kind of row", and Dataverse asks both of a user creating the child in MDA.</para>
    /// </remarks>
    internal static Spaarke.Dataverse.AccessRights SurfaceRightsFromDataverse(Spaarke.Dataverse.AccessRights dataverse) =>
        (dataverse & (Spaarke.Dataverse.AccessRights.Read | Spaarke.Dataverse.AccessRights.Write
                      | Spaarke.Dataverse.AccessRights.Delete))
        | (dataverse.HasFlag(Spaarke.Dataverse.AccessRights.AppendTo)
            ? Spaarke.Dataverse.AccessRights.Create
            : Spaarke.Dataverse.AccessRights.None);

    /// <summary>
    /// The Dataverse rights reader for <see cref="WithDataverseRightsAsync"/>: the question asked APP-ONLY, naming the
    /// caller's resolved systemuser (<see cref="AppOnlyConfirmationPrincipal"/>,
    /// <see cref="CallerRecordAccessProbe.GetPrincipalRightsAppOnlyOrUnknownAsync"/>) — for every systemuser on this plane.
    /// <see langword="null"/> when Dataverse gave no answer (fix round 4, F1).
    /// </summary>
    /// <remarks>
    /// <para><b>No OBO on <c>/api/v1/external</c></b> (task 036 option C, owner 2026-10-20; ADR-028 A1–A3, A5). The
    /// caller's token is never exchanged here: the plane's read set and its write confirmation are both Dataverse's
    /// answer about the same resolved systemuser, asked app-only with <c>MSCRMCallerID</c> impersonation (ADR-028 A5's
    /// mechanism). The probe's OBO questions stay for the internal routes only.</para>
    /// <para>Enforced by: <c>tests/Spaarke.ArchTests/ExternalPlaneNoOboGuardTests.cs</c> (no token-taking probe call, OBO
    /// exchange or caller-token read in <c>Api/ExternalAccess/External*.cs</c> or in any filter or handler file the
    /// <c>/api/v1/external</c> mappings bind).</para>
    /// </remarks>
    internal static Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> CallerRightsReader(
        CallerRecordAccessProbe probe, HttpContext httpContext)
    {
        var systemUserId = AppOnlyConfirmationPrincipal(GetCallerPrincipal(httpContext));
        return (entitySet, recordId, ct) => probe.GetPrincipalRightsAppOnlyOrUnknownAsync(systemUserId, entitySet, recordId, ct);
    }

    /// <summary>
    /// The privilege reader for <see cref="WithDataverseRightsAsync"/> (task 036 fix round 1, F1): the privilege asked
    /// APP-ONLY, naming the caller's resolved systemuser
    /// (<see cref="CallerRecordAccessProbe.PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync"/>) — for every systemuser on this
    /// plane, never OBO (task 036 option C; see <see cref="CallerRightsReader"/>). <see langword="null"/> when Dataverse gave
    /// no answer (fix round 4, F1).
    /// </summary>
    internal static Func<string, CancellationToken, Task<bool?>> CallerPrivilegeReader(
        CallerRecordAccessProbe probe, HttpContext httpContext)
    {
        var systemUserId = AppOnlyConfirmationPrincipal(GetCallerPrincipal(httpContext));
        return (privilege, ct) => probe.PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync(systemUserId, privilege, ct);
    }

    /// <summary>
    /// The systemuser a write confirmation names app-only for <paramref name="caller"/>: the principal's resolved
    /// <see cref="CallerPrincipal.SystemUserId"/>, however the caller signed in (a Spaarke-tenant token or the WorkforceHome
    /// home link) — task 036 option C, owner 2026-10-20, widening decision (a) of 2026-10-18 from home-linked users to
    /// every systemuser. The id is the one the validated token was resolved to, never client input (ADR-028 A5's trust
    /// basis).
    /// </summary>
    /// <remarks>Fail closed: no principal, or a principal with no systemuser id (a contact, or a defaulted id), is
    /// <see cref="Guid.Empty"/>, which both app-only probe questions refuse with no Dataverse call (no rights). There is no
    /// other path to fall back to.</remarks>
    internal static Guid AppOnlyConfirmationPrincipal(CallerPrincipal? caller) =>
        caller?.SystemUserId ?? Guid.Empty;

    /// <summary>
    /// A root's rights for a write route: <see cref="RightsForRoot"/>, confirmed against Dataverse (task 036). A route that
    /// creates a child under the root names the child table's Create privilege (fix round 1, F1).
    /// </summary>
    private static Task<ConfirmedRights> RightsForRootWriteAsync(
        CallerPrincipal caller, ExternalDataService.TodoRootKind rootKind, Guid rootId,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        ILogger logger, CancellationToken ct,
        string? childCreatePrivilege = null,
        Func<string, CancellationToken, Task<bool?>>? readCallerPrivilege = null) =>
        WithDataverseRightsAsync(
            caller, RightsForRoot(caller, rootKind, rootId),
            ExternalDataService.TryGetRootBinding(rootKind)?.EntitySet ?? string.Empty, rootId, readCallerRights, logger, ct,
            childCreatePrivilege, readCallerPrivilege);

    /// <summary>
    /// The read gate every project-scoped GET route uses (unified-access-control-r2 task 136 · defect C2):
    /// does the caller hold <see cref="Spaarke.Dataverse.AccessRights.Read"/> on the project?
    /// </summary>
    /// <remarks>
    /// The same test <see cref="ListTodosForRoot"/> already applied, through the same <see cref="RightsForRoot"/>
    /// expression. These routes previously asked <c>HasProjectAccess</c> — "is the id in the caller's map?" — and
    /// two live paths put ids there with no rights (a Secure project reached only through an organization grant;
    /// a level-less grant row), so a caller holding nothing listed the project's documents and streamed their
    /// content app-only. Absent and None-rights both deny here: <c>HasFlag(Read)</c> is false for None.
    /// </remarks>
    private static bool HoldsReadOnProject(CallerPrincipal caller, Guid projectId) =>
        RightsForRoot(caller, ExternalDataService.TodoRootKind.Project, projectId)
            .HasFlag(Spaarke.Dataverse.AccessRights.Read);

    /// <summary>
    /// The caller's rights on one document parent (task 031, FR-24): Read gates list, download and versions;
    /// Create gates upload. Fail-closed: a parent the caller cannot reach is <see cref="Spaarke.Dataverse.AccessRights.None"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Project, matter, work assignment</b> are accessible roots: their rights are the evaluator's answer on
    /// the principal, through the same <see cref="RightsForRoot"/> the to-do routes use.</para>
    /// <para><b>A service request is not a root.</b> It is authorized through the submitter scope, the Service
    /// Requests module's accessible set (<c>sprk_requestedby</c> = the caller's contact; CIAM partners only when
    /// <c>ExternalAccess:PartnerServiceRequestsEnabled</c> is on). The requester alone gets Read and Create; anyone
    /// else, and a request that does not exist, gets None. Both deny identically, so an id cannot be probed. A missing
    /// module descriptor, or a module that grants the caller nothing, denies before any read. A requester read that
    /// FAILS (throttle, outage) is a 503 <see cref="ServiceRequestUnreadableReasonCode"/>, never a 403.</para>
    /// <para><b>An invoice is not a root either</b> (owner decision 2026-10-11, option A): it INHERITS the caller's
    /// Read from its parent records (<see cref="RightsForInvoiceAsync"/>), Read only. Since ebilling-r1 task 093 retired the
    /// <c>/invoices/{id}/documents</c> routes, only delete-own names an invoice parent here. An invoice read that FAILS is a
    /// 503 <see cref="InvoiceUnreadableReasonCode"/>.</para>
    /// </remarks>
    /// <param name="confirmWrites">Task 036: set by the upload route and (fix round 1, F4) the document LIST, whose
    /// <c>canCreate</c> is the upload route's answer. Confirms the rights against Dataverse for a caller whose access
    /// Dataverse decided (<see cref="WithDataverseRightsAsync"/>) on the root. It only widens a parent that already holds
    /// Read, so the list's Read gate is unchanged. A service request's requester scope is not confirmed (see the task 036
    /// notes), and an invoice parent takes none (Read only). Download and versions pass nothing and ask Dataverse
    /// nothing.</param>
    /// <param name="logger">Logger for the confirmation; required when <paramref name="confirmWrites"/> is set.</param>
    /// <param name="readCallerPrivilege">Fix round 1 (F1): with <paramref name="confirmWrites"/>, Dataverse's Create also
    /// needs the caller's <see cref="CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege"/> (the document is
    /// written app-only).</param>
    /// <returns>The rights; a fault to answer instead (a 503); and, with <paramref name="confirmWrites"/>, the rights
    /// Dataverse gave no answer for (<see cref="ConfirmedRights.Unanswered"/>, fix round 4 F1: the upload answers a 503 when
    /// Create is missing only for that reason). Without <paramref name="confirmWrites"/> it is always None.</returns>
    // Internal since spaarke-intake-pipeline-r1 task 021c-4: the service-request classify route (ExternalIntakeClassificationEndpoints) asks this same
    // gate. Only the access modifier changed; the behaviour is unchanged.
    internal static async Task<(Spaarke.Dataverse.AccessRights Rights, IResult? Fault, Spaarke.Dataverse.AccessRights Unanswered)>
        RightsForDocumentParentAsync(
        CallerPrincipal caller,
        ExternalDataService.DocumentParentKind parentKind,
        Guid parentId,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        CancellationToken ct,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>>? confirmWrites = null,
        ILogger? logger = null,
        Func<string, CancellationToken, Task<bool?>>? readCallerPrivilege = null,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        const Spaarke.Dataverse.AccessRights none = Spaarke.Dataverse.AccessRights.None;
        switch (parentKind)
        {
            case ExternalDataService.DocumentParentKind.Project:
                return WithoutFault(await RootRightsForParentAsync(ExternalDataService.TodoRootKind.Project));
            case ExternalDataService.DocumentParentKind.Matter:
                return WithoutFault(await RootRightsForParentAsync(ExternalDataService.TodoRootKind.Matter));
            case ExternalDataService.DocumentParentKind.WorkAssignment:
                return WithoutFault(await RootRightsForParentAsync(ExternalDataService.TodoRootKind.WorkAssignment));
            case ExternalDataService.DocumentParentKind.ServiceRequest:
                try
                {
                    var serviceRequest = await RightsForServiceRequestAsync(
                        caller, parentId, dataService, modules, withState: false, ct, hideInvoices);
                    // F3b: a decision on the request's invoice that could not be made is the invoice-unreadable 503.
                    return serviceRequest.InvoiceFaulted ? (none, InvoiceUnreadableProblem(), none) : (serviceRequest.Rights, null, none);
                }
                catch (ExternalDataService.DataverseUnavailableException)
                {
                    // The requester could not be READ — a fault, not an answer. "Could not tell" must never read as
                    // "no access" (a throttle would 403 the real requester), and it must not read as access either.
                    // Nothing has touched SPE or been written. The detail is generic, so it leaks nothing.
                    return (none, ServiceRequestUnreadableProblem(), none);
                }
            case ExternalDataService.DocumentParentKind.Invoice:
                try
                {
                    // Read only (delete-own, the one route that still names an invoice parent); confirmWrites does not apply.
                    return WithoutFault(await RightsForInvoiceAsync(caller, parentId, dataService, ct, hideInvoices));
                }
                catch (ExternalDataService.DataverseUnavailableException)
                {
                    // Same posture as the service request: an unreadable invoice is a fault (503), never "no access" and
                    // never access. Nothing has touched SPE or been written.
                    return (none, InvoiceUnreadableProblem(), none);
                }
            default:
                return (none, null, none);
        }

        static (Spaarke.Dataverse.AccessRights, IResult?, Spaarke.Dataverse.AccessRights) WithoutFault(ConfirmedRights confirmed) =>
            (confirmed.Rights, null, confirmed.Unanswered);

        Task<ConfirmedRights> RootRightsForParentAsync(ExternalDataService.TodoRootKind rootKind) =>
            confirmWrites is null
                ? Task.FromResult(new ConfirmedRights(RightsForRoot(caller, rootKind, parentId), none))
                : RightsForRootWriteAsync(caller, rootKind, parentId, confirmWrites,
                    logger ?? throw new ArgumentNullException(nameof(logger)), ct,
                    CommunicationRecordAuthorizationFilter.CreateDocumentPrivilege, readCallerPrivilege);
    }

    /// <summary>The 503 reason code when a service request's requester could not be read (task 031 review).</summary>
    internal const string ServiceRequestUnreadableReasonCode = "sdap.access.service_request_unreadable";

    /// <summary>The 503 answered when a service request's row could not be read (generic detail; leaks nothing).</summary>
    private static IResult ServiceRequestUnreadableProblem() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Service request unavailable",
            detail: "The service request could not be checked right now. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = ServiceRequestUnreadableReasonCode });

    /// <summary>The 503 reason code when an invoice's parents could not be read (task 031, owner option A).</summary>
    internal const string InvoiceUnreadableReasonCode = "sdap.access.invoice_unreadable";

    /// <summary>The 503 answered when an invoice could not be checked (generic detail; leaks nothing). Since ebilling-r1 task 130-0
    /// fix round 1 (K1) also the message routes' answer when the invoice decision faulted for a caller who reaches the invoice.</summary>
    internal static IResult InvoiceUnreadableProblem() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Invoice unavailable",
            detail: "The invoice could not be checked right now. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = InvoiceUnreadableReasonCode });

    /// <summary>
    /// ebilling-r1 task 098: whether the (a') predicate leaves <paramref name="invoiceId"/> visible to <paramref name="caller"/>.
    /// Not visible when no predicate is given, when it hides the invoice, and when its read failed (fail closed).
    /// Task 130-0 fix round 1 (K1): <c>Faulted</c> says the read failed (<see cref="InvoiceVisibilityResult.Faulted"/>), so a caller
    /// already known to reach the invoice can be told "could not check" (503) rather than "no access".
    /// </summary>
    private static async Task<(bool Visible, bool Faulted)> InvoiceVisibleToAsync(
        CallerPrincipal caller, Guid invoiceId, ExternalInvoiceHiding? hideInvoices, ILogger logger, CancellationToken ct) =>
        (await InvoicesVisibleToAsync(caller, new[] { invoiceId }, hideInvoices, logger, ct).ConfigureAwait(false))[invoiceId];

    /// <summary>
    /// <see cref="InvoiceVisibleToAsync"/> for several invoices at once: ONE call of the (a') predicate for all of
    /// <paramref name="invoiceIds"/> (D-58 review F3, the list's per-row <c>canDelete</c>), the answer of each as the one-invoice form
    /// gives it. The predicate decides per invoice (<see cref="InvoiceVisibilityResult.IsVisible"/>), but one call is ONE question to
    /// the source reads behind it: a batch that hits their bounds (for example more than
    /// <c>ExternalInvoiceVisibility.MaxSourceFilesPerChunk</c> source files in a chunk) hides every invoice of that chunk as truncated,
    /// and a predicate that faults, faults for all of them. Either way an invoice is reported NOT visible (fail closed), so a row the
    /// single-invoice question would have allowed can read <c>false</c> in the list; the delete route, which asks per invoice,
    /// still decides every delete.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, (bool Visible, bool Faulted)>> InvoicesVisibleToAsync(
        CallerPrincipal caller, IReadOnlyCollection<Guid> invoiceIds, ExternalInvoiceHiding? hideInvoices, ILogger logger,
        CancellationToken ct)
    {
        var answers = new Dictionary<Guid, (bool Visible, bool Faulted)>();
        if (hideInvoices is null)
        {
            foreach (var invoiceId in invoiceIds)
            {
                logger.LogError(
                    "[EXT-INVOICE-DOCS] No invoice (a') predicate is configured; invoice {InvoiceId} is denied (fail closed).", invoiceId);
                answers[invoiceId] = (false, false);
            }

            return answers;
        }

        var decision = await hideInvoices(caller, invoiceIds, ct).ConfigureAwait(false);
        foreach (var invoiceId in invoiceIds)
        {
            if (decision.IsVisible(invoiceId))
            {
                answers[invoiceId] = (true, false);
                continue;
            }

            logger.LogInformation(
                "[EXT-INVOICE-DOCS] Invoice {InvoiceId} hidden by the (a') predicate ({Reasons}); denied like a missing invoice.",
                invoiceId, decision.HiddenSummary());
            // Fix round 3 (Q2): this invoice's own failed decision is a fault too, not only a whole failed read.
            answers[invoiceId] = (false, decision.IsFaultedFor(invoiceId));
        }

        return answers;
    }

    /// <summary>
    /// Whether <paramref name="caller"/> holds a grant on no matter, project or work assignment at all: no invoice parent can give it
    /// Read, so the invoice's parents need not be read (the read could not change the answer).
    /// </summary>
    private static bool HoldsNoInvoiceParentRoot(CallerPrincipal caller) =>
        caller.GetAccessibleMatterIds().Count == 0 && !caller.GetAccessibleProjectIds().Any()
        && caller.GetAccessibleWorkAssignmentIds().Count == 0;

    /// <summary>
    /// The caller's rights on an invoice through <paramref name="parents"/>, the invoice's parent records (its <c>sprk_matter</c>,
    /// <c>sprk_project</c> and work assignment, through the same <see cref="RightsForRoot"/> the root routes use):
    /// <see cref="Spaarke.Dataverse.AccessRights.None"/> for a missing invoice (<paramref name="parents"/> null). THE reach of
    /// <see cref="RightsForInvoiceAsync"/>, before its invoice decision, and of the list's per-row <c>canDelete</c>
    /// (<see cref="InvoiceParentsReadableAsync"/>), which each read the parents themselves. Reads nothing.
    /// </summary>
    private static Spaarke.Dataverse.AccessRights RightsThroughInvoiceParents(
        CallerPrincipal caller, (Guid? MatterId, Guid? ProjectId, Guid? WorkAssignmentId)? parents)
    {
        if (parents is not { } invoiceParents)
            return Spaarke.Dataverse.AccessRights.None;

        // Task 130-0 fix round 2 (K3, D-28): the invoice's core record is exactly one of matter, project or work assignment, so the
        // union covers all three, through the same RightsForRoot the root routes use.
        var rights = Spaarke.Dataverse.AccessRights.None;
        if (invoiceParents.MatterId is { } matterId)
            rights |= RightsForRoot(caller, ExternalDataService.TodoRootKind.Matter, matterId);
        if (invoiceParents.ProjectId is { } projectId)
            rights |= RightsForRoot(caller, ExternalDataService.TodoRootKind.Project, projectId);
        if (invoiceParents.WorkAssignmentId is { } workAssignmentId)
            rights |= RightsForRoot(caller, ExternalDataService.TodoRootKind.WorkAssignment, workAssignmentId);
        return rights;
    }
    /// <summary>
    /// The caller's Read on a document's invoice parent, for delete-own (task 031, owner decision 2026-10-11, option A "inherit"):
    /// Read when the caller holds Read on any of the invoice's parent records (its <c>sprk_matter</c>, <c>sprk_project</c> or work
    /// assignment, through the same <see cref="RightsForRoot"/> the root routes use) and the (a') predicate leaves the invoice
    /// visible; otherwise <see cref="Spaarke.Dataverse.AccessRights.None"/>.
    /// </summary>
    /// <remarks>
    /// <para>Read only. The four <c>/invoices/{id}/documents</c> routes, which also asked Create (upload) here, retired with
    /// ebilling-r1 task 093; its only caller now is delete-own (<see cref="AuthorizeDeleteOwnAsync"/>, through
    /// <see cref="RightsForDocumentParentAsync"/>), which asks Read on every parent of the row.</para>
    /// <para>A caller holding Read on no matter, project or work assignment is denied before any read (the read could not change the
    /// answer). A missing invoice and an invoice under records the caller cannot read deny identically (no oracle). A parent read
    /// that fails, and an (a') decision that could not be made for a caller who reaches the invoice, throw
    /// <see cref="ExternalDataService.DataverseUnavailableException"/>, which <see cref="RightsForDocumentParentAsync"/> answers with
    /// the <see cref="InvoiceUnreadableReasonCode"/> 503.</para>
    /// </remarks>
    private static async Task<ConfirmedRights> RightsForInvoiceAsync(
        CallerPrincipal caller,
        Guid invoiceId,
        ExternalDataService dataService,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        var denied = new ConfirmedRights(Spaarke.Dataverse.AccessRights.None, Spaarke.Dataverse.AccessRights.None);

        // A caller holding Read on no matter, project or work assignment is denied before any read.
        if (HoldsNoInvoiceParentRoot(caller))
            return denied;

        // Task 130-0 fix round 2 (K1): no Read through any parent is the uniform refusal BEFORE the invoice decision, so the seam is
        // asked only for a caller who reaches the invoice (no timing difference).
        var parents = await dataService.GetInvoiceParentsAsync(invoiceId, ct);
        if (!RightsThroughInvoiceParents(caller, parents).HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return denied;

        // ebilling-r1 task 098 (model 9.1, (a')): an invoice whose Submit Invoice source is isolated is denied exactly like a
        // missing one (the same `denied`). No predicate and a failed predicate read deny too (fail closed; never "unknown means
        // visible").
        // Task 130-0 fix round 1 (K1): a failed predicate read is the InvoiceUnreadableReasonCode 503 instead, but only AFTER the record
        // check: the invoice exists (its parents were read) and the caller holds Read through one of them. Any other caller gets the
        // uniform `denied`, so the 503 is no existence oracle.
        var (invoiceVisible, invoiceFaulted) =
            await InvoiceVisibleToAsync(caller, invoiceId, hideInvoices, dataService.Logger, ct).ConfigureAwait(false);
        if (!invoiceVisible)
        {
            if (invoiceFaulted)
                throw new ExternalDataService.DataverseUnavailableException("The invoice could not be decided for the caller.");
            return denied;
        }

        return new ConfirmedRights(Spaarke.Dataverse.AccessRights.Read, Spaarke.Dataverse.AccessRights.None);
    }

    /// <summary>
    /// The caller's rights on a service request (the requester gate) and, when <paramref name="withState"/> is set, its
    /// open / closed state from the SAME row read (the delete route: one read, not two). The state is
    /// <see cref="ExternalDataService.ServiceRequestOpenState.Unknown"/> unless it was asked for AND the caller holds
    /// rights: a caller without rights never has a state to use.
    /// </summary>
    private static async Task<(Spaarke.Dataverse.AccessRights Rights, ExternalDataService.ServiceRequestOpenState State, bool InvoiceFaulted)>
        RightsForServiceRequestAsync(
            CallerPrincipal caller,
            Guid serviceRequestId,
            ExternalDataService dataService,
            ExternalModuleRegistry modules,
            bool withState,
            CancellationToken ct,
            ExternalInvoiceHiding? hideInvoices = null)
    {
        const ExternalDataService.ServiceRequestOpenState noState = ExternalDataService.ServiceRequestOpenState.Unknown;
        var entity = ExternalDataService
            .GetDocumentParentBinding(ExternalDataService.DocumentParentKind.ServiceRequest).EntityLogicalName;
        var module = modules.FindByEntity(entity);
        if (module is null)
            return (Spaarke.Dataverse.AccessRights.None, noState, false);

        // The module grants this caller nothing at all (a CIAM partner with PartnerServiceRequestsEnabled off, or a
        // principal with no contact): deny BEFORE any Dataverse read. The read could not change the answer.
        if (!module.EffectiveDimensions.Any(d => d.AccessibleIds(caller).Count > 0))
            return (Spaarke.Dataverse.AccessRights.None, noState, false);

        // A genuine "no such request" is null (uniform 403, no oracle); a read that failed throws
        // DataverseUnavailableException, which the caller turns into 503.
        Guid? requester;
        var state = noState;
        if (withState)
        {
            var read = await dataService.GetServiceRequestRequesterAndStateAsync(serviceRequestId, ct);
            requester = read?.RequesterId;
            state = read?.State ?? noState;
        }
        else
        {
            requester = await dataService.GetServiceRequestRequesterAsync(serviceRequestId, ct);
        }

        if (requester is not { } requesterId || !module.IsRecordAccessible(caller, requesterId))
            return (Spaarke.Dataverse.AccessRights.None, noState, false);

        // ebilling-r1 task 130-0b F3b (uac-r2 ruling): a service request follows the child rule - one that links to an invoice the
        // caller may not see is refused like an absent one (the uniform refusal), and a decision that could not be made is the
        // invoice-unreadable 503. Only a caller who passed the requester gate reaches this read, so it is no existence oracle.
        var links = await dataService.GetServiceRequestInvoiceLinksAsync(serviceRequestId, ct);
        if (links is { Length: > 0 })
        {
            var decided = await ExternalDataService.DecideInvoiceLinkedRowAsync(
                caller, links, hideInvoices, dataService.Logger, "service request", ct);
            if (decided == ExternalDataService.InvoiceLinkedRowState.Faulted)
                return (Spaarke.Dataverse.AccessRights.None, noState, true);
            if (decided == ExternalDataService.InvoiceLinkedRowState.Hidden)
                return (Spaarke.Dataverse.AccessRights.None, noState, false);
        }

        return (Spaarke.Dataverse.AccessRights.Read | Spaarke.Dataverse.AccessRights.Create, state, false);
    }

    /// <summary>The noun a document parent is named by in a ProblemDetails detail.</summary>
    private static string DocumentParentNoun(ExternalDataService.DocumentParentKind parentKind) => parentKind switch
    {
        ExternalDataService.DocumentParentKind.Matter => "matter",
        ExternalDataService.DocumentParentKind.WorkAssignment => "work assignment",
        ExternalDataService.DocumentParentKind.ServiceRequest => "service request",
        _ => "project",
    };

    private static IResult DenyDocumentParent(ExternalDataService.DocumentParentKind parentKind) =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: $"You do not have access to this {DocumentParentNoun(parentKind)}");

    /// <summary>
    /// The single-document check (download, versions): the document is under the route parent AND the caller holds Read on
    /// every SECURE root it is filed to (<see cref="ExternalMultiRootRule"/>, owner decision 2026-10-12, option B) AND
    /// (task 188, D7) the document narrowing does not hide it (<see cref="ExternalDataService.IsDocumentVisibleAsync"/>: own
    /// or ancestor Restricted, or an internal-only / non-Open communication on the bounded parent walk). The secure flags
    /// of its unreadable linked roots are read app-only, only once the document is known to be under the route parent; a
    /// document not under it is refused without that read, and one the root rule refuses without the narrowing read.
    /// <para>ebilling-r1 task 130-0 fix round 1: AND every invoice the document links to (<c>sprk_invoice</c>,
    /// <c>sprk_relatedinvoice</c>; <see cref="InvoiceLinks"/>) is visible to the caller (<paramref name="hideInvoices"/>, the
    /// caller-aware seam). A document of an invoice the caller may not see, no seam and a faulted decision all give the same
    /// refusal, decided last, so the answer cannot tell why.</para>
    /// <para>Task 130-0 fix round 2 (fault ruling) and round 3 (Q2): a document that passes every other check but whose invoice
    /// decision could not be made (the caller's firms could not be read, no seam is configured, or a linked invoice's own decision
    /// failed) is not refused: <c>InvoiceFaulted</c> is set and the route answers the invoice-unreadable 503. A linked invoice that is
    /// decided not visible keeps the refusal.</para>
    /// </summary>
    internal static async Task<(bool Readable, bool InvoiceFaulted)> IsDocumentReadableUnderAsync(
        ExternalDataService.DocumentScopeRead document, Guid documentId, Guid routeParentId, CallerPrincipal caller,
        ExternalDataService dataService, CancellationToken ct, ExternalInvoiceHiding? hideInvoices, ILogger logger)
    {
        if (!document.IsUnder(routeParentId))
            return (false, false);
        // Task 187: the live roots of the document's other parents join its own root links (one bounded walk, then the one
        // secure-flag read over the union).
        var live = await dataService.ReadLiveParentRootsAsync(new[] { document.Roots.LiveParents }, ct);
        var roots = document.Roots.RuleInput(live);
        var flags = await dataService.ReadSecureRootFlagsAsync(
            caller, new[] { (IEnumerable<(ExternalGrantRootType, string?)>)roots }, ct);
        if (!document.IsReadableUnder(routeParentId, caller, flags, live))
            return (false, false);
        // Task 188: the same refusal for a document the narrowing hides, so the answer cannot tell why.
        if (!await dataService.IsDocumentVisibleAsync(caller, documentId, document, ct))
            return (false, false);
        // Task 130-0 fix round 1: the same refusal for a document whose invoice the caller may not see.
        // Fix round 2: a faulted decision is the 503, not the refusal.
        // Fix round 3 (Q2): a decision that could not be made, whether the caller's firms or this document's own invoice decision,
        // is the 503; only a decided "not visible" is the refusal.
        // F3b: and by EVERY invoice link up its parent document chain (the list's walk and bound); a chain that cannot be read or
        // decided is the same 503 unless a read link is decided not visible.
        InvoiceLinks.RowInvoiceLinks chain;
        try
        {
            chain = await dataService.ReadDocumentAncestorLinksAsync(documentId, document.Roots.Row, ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return (false, true);
        }

        var links = ExternalDataService.InvoiceLinksOf(ExternalDocumentNarrowing.DocumentTable, document.Roots.Row)
            .Concat(chain.Invoices.Where(invoice => invoice != ExternalDocumentNarrowing.UnreadableLink))
            .Distinct()
            .ToList();
        var state = await ExternalDataService.DecideInvoiceLinkedRowAsync(
            caller, links, hideInvoices, logger, "document", ct, chain.ChainUndecidable);
        return (state == ExternalDataService.InvoiceLinkedRowState.Visible, state == ExternalDataService.InvoiceLinkedRowState.Faulted);
    }

    /// <summary>
    /// ebilling-r1 task 130-0 fix round 1: <paramref name="page"/> minus the rows that belong to an invoice <paramref name="caller"/> may
    /// not see (<see cref="ExternalDataService.HideInvoiceLinkedRowsAsync"/>: one seam call for the page; a fault hides every
    /// invoice-linked row and the list says <c>Truncated</c>). Every other field of the response is kept.
    /// </summary>
    private static async Task<ExternalCollectionResponse<T>> HideInvoiceLinkedAsync<T>(
        ExternalCollectionResponse<T> page, CallerPrincipal caller, ExternalInvoiceHiding? hideInvoices, ILogger logger,
        string surface, CancellationToken ct)
    {
        var (visible, truncated) = await ExternalDataService.HideInvoiceLinkedRowsAsync(
            caller, page.Value, InvoiceLinksOfDto, hideInvoices, logger, surface, ct);
        return visible.Count == page.Value.Count
            ? page
            : new ExternalCollectionResponse<T>
            {
                Value = visible,
                Truncated = page.Truncated || truncated,
                CanCreate = page.CanCreate,
            };

        // Task 130-0 fix round 2 (K1): a row whose links were never set (null) is hidden, as an unreadable link is.
        static IReadOnlyList<Guid> InvoiceLinksOfDto(T row) => (row switch
        {
            ExternalTodoDto todo => todo.InvoiceLinks,
            ExternalEventDto calendarEvent => calendarEvent.InvoiceLinks,
            ExternalDocumentDto document => document.InvoiceLinks,
            _ => throw new InvalidOperationException($"{typeof(T).Name} carries no invoice links."),
        }) ?? LinksNotRead;
    }

    /// <summary>Task 130-0 fix round 2 (K1): what a row whose invoice links were not read decides as (never visible).</summary>
    private static readonly IReadOnlyList<Guid> LinksNotRead = new[] { ExternalDocumentNarrowing.UnreadableLink };

    /// <summary>
    /// The ONE response for "this document is not (readably) under this record": not filed to the route's parent, absent,
    /// (fix round for task 039) also filed to a secure root the caller cannot read, or (task 188) hidden by the document
    /// narrowing. A single body for all four, so the refusal cannot be used to probe whether a document exists, where else
    /// it is filed or why it is hidden.
    /// </summary>
    private static IResult DenyDocumentNotUnderParent(ExternalDataService.DocumentParentKind parentKind) =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: $"This document is not part of the requested {DocumentParentNoun(parentKind)}");

    // Route adapters (task 031). Each names its parent kind; the behaviour lives in the four *ForParent handlers.

    private static Task<IResult> GetDocuments(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentsForParent(
            ExternalDataService.DocumentParentKind.Project, id, httpContext, dataService, modules, probe, privileges, logger, ct,
            hideInvoices);

    private static Task<IResult> GetMatterDocuments(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentsForParent(
            ExternalDataService.DocumentParentKind.Matter, id, httpContext, dataService, modules, probe, privileges, logger, ct,
            hideInvoices);

    private static Task<IResult> GetWorkAssignmentDocuments(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentsForParent(
            ExternalDataService.DocumentParentKind.WorkAssignment, id, httpContext, dataService, modules, probe, privileges, logger, ct,
            hideInvoices);

    private static Task<IResult> GetServiceRequestDocuments(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentsForParent(
            ExternalDataService.DocumentParentKind.ServiceRequest, id, httpContext, dataService, modules, probe, privileges, logger, ct,
            hideInvoices);

    private static Task<IResult> DownloadDocumentContent(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        DownloadDocumentForParent(ExternalDataService.DocumentParentKind.Project, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, logger, ct, hideInvoices);

    private static Task<IResult> DownloadMatterDocumentContent(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        DownloadDocumentForParent(ExternalDataService.DocumentParentKind.Matter, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, logger, ct, hideInvoices);

    private static Task<IResult> DownloadWorkAssignmentDocumentContent(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        DownloadDocumentForParent(ExternalDataService.DocumentParentKind.WorkAssignment, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, logger, ct, hideInvoices);

    private static Task<IResult> DownloadServiceRequestDocumentContent(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        DownloadDocumentForParent(ExternalDataService.DocumentParentKind.ServiceRequest, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, logger, ct, hideInvoices);

    private static Task<IResult> UploadDocument(
        Guid id, IFormFile file, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, RecordContainerResolver containerResolver, ISpeFileOperations fileStore,
        IRecordOwnershipResolver ownership, IRelocatedFileIndexing indexing, JobSubmissionService jobs,
        CallerRecordAccessProbe probe, ILogger<Program> logger, CancellationToken ct) =>
        UploadDocumentForParent(ExternalDataService.DocumentParentKind.Project, id, file, httpContext, dataService,
            modules, containerResolver, fileStore, ownership, indexing, jobs, probe, logger, ct);

    private static Task<IResult> UploadMatterDocument(
        Guid id, IFormFile file, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, RecordContainerResolver containerResolver, ISpeFileOperations fileStore,
        IRecordOwnershipResolver ownership, IRelocatedFileIndexing indexing, JobSubmissionService jobs,
        CallerRecordAccessProbe probe, ILogger<Program> logger, CancellationToken ct) =>
        UploadDocumentForParent(ExternalDataService.DocumentParentKind.Matter, id, file, httpContext, dataService,
            modules, containerResolver, fileStore, ownership, indexing, jobs, probe, logger, ct);

    private static Task<IResult> UploadWorkAssignmentDocument(
        Guid id, IFormFile file, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, RecordContainerResolver containerResolver, ISpeFileOperations fileStore,
        IRecordOwnershipResolver ownership, IRelocatedFileIndexing indexing, JobSubmissionService jobs,
        CallerRecordAccessProbe probe, ILogger<Program> logger, CancellationToken ct) =>
        UploadDocumentForParent(ExternalDataService.DocumentParentKind.WorkAssignment, id, file, httpContext, dataService,
            modules, containerResolver, fileStore, ownership, indexing, jobs, probe, logger, ct);

    private static Task<IResult> UploadServiceRequestDocument(
        Guid id, IFormFile file, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, RecordContainerResolver containerResolver, ISpeFileOperations fileStore,
        IRecordOwnershipResolver ownership, IRelocatedFileIndexing indexing, JobSubmissionService jobs,
        CallerRecordAccessProbe probe, [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger, CancellationToken ct) =>
        UploadDocumentForParent(ExternalDataService.DocumentParentKind.ServiceRequest, id, file, httpContext, dataService,
            modules, containerResolver, fileStore, ownership, indexing, jobs, probe, logger, ct, hideInvoices);

    private static Task<IResult> GetDocumentVersions(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        Spaarke.Dataverse.IGenericEntityService entityService, [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentVersionsForParent(ExternalDataService.DocumentParentKind.Project, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, entityService, logger, ct, hideInvoices);

    private static Task<IResult> GetMatterDocumentVersions(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        Spaarke.Dataverse.IGenericEntityService entityService, [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentVersionsForParent(ExternalDataService.DocumentParentKind.Matter, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, entityService, logger, ct, hideInvoices);

    private static Task<IResult> GetWorkAssignmentDocumentVersions(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        Spaarke.Dataverse.IGenericEntityService entityService, [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentVersionsForParent(ExternalDataService.DocumentParentKind.WorkAssignment, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, entityService, logger, ct, hideInvoices);

    private static Task<IResult> GetServiceRequestDocumentVersions(
        Guid id, Guid documentId, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, IDocumentStorageResolver storageResolver, ISpeFileOperations fileStore,
        Spaarke.Dataverse.IGenericEntityService entityService, [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger, CancellationToken ct) =>
        ListDocumentVersionsForParent(ExternalDataService.DocumentParentKind.ServiceRequest, id, documentId, httpContext,
            dataService, modules, storageResolver, fileStore, entityService, logger, ct, hideInvoices);

    private static IResult DenyRoot(ExternalDataService.TodoRootKind rootKind) =>
        Results.Problem(statusCode: 403, title: "Forbidden", detail: $"You do not have access to this {RootNoun(rootKind)}",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = "sdap.access.deny.insufficient_rights" }); // ADR-019: the siblings' stable code

    /// <summary>The user-facing noun of a root kind in a problem detail ("project", "matter", "work assignment").</summary>
    private static string RootNoun(ExternalDataService.TodoRootKind rootKind) => rootKind switch
    {
        ExternalDataService.TodoRootKind.Matter => "matter",
        ExternalDataService.TodoRootKind.WorkAssignment => "work assignment",
        _ => "project",
    };

    private static Task<IResult> GetTodos(
        Guid id, HttpContext httpContext, ExternalDataService dataService, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListTodosForRoot(ExternalDataService.TodoRootKind.Project, id, httpContext, dataService, probe, privileges, logger, ct,
            hideInvoices);

    private static Task<IResult> GetMatterTodos(
        Guid id, HttpContext httpContext, ExternalDataService dataService, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListTodosForRoot(ExternalDataService.TodoRootKind.Matter, id, httpContext, dataService, probe, privileges, logger, ct,
            hideInvoices);

    private static Task<IResult> GetWorkAssignmentTodos(
        Guid id, HttpContext httpContext, ExternalDataService dataService, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListTodosForRoot(ExternalDataService.TodoRootKind.WorkAssignment, id, httpContext, dataService, probe, privileges,
            logger, ct, hideInvoices);

    private static Task<IResult> CreateTodo(
        Guid id, CreateExternalTodoRequest request, HttpContext httpContext,
        ExternalDataService dataService, IRecordOwnershipResolver ownership, CallerRecordAccessProbe probe,
        ILogger<Program> logger, CancellationToken ct) =>
        CreateTodoForRoot(ExternalDataService.TodoRootKind.Project, id, request, httpContext, dataService, ownership,
            probe, logger, ct);

    private static Task<IResult> CreateMatterTodo(
        Guid id, CreateExternalTodoRequest request, HttpContext httpContext,
        ExternalDataService dataService, IRecordOwnershipResolver ownership, CallerRecordAccessProbe probe,
        ILogger<Program> logger, CancellationToken ct) =>
        CreateTodoForRoot(ExternalDataService.TodoRootKind.Matter, id, request, httpContext, dataService, ownership,
            probe, logger, ct);

    private static Task<IResult> CreateWorkAssignmentTodo(
        Guid id, CreateExternalTodoRequest request, HttpContext httpContext,
        ExternalDataService dataService, IRecordOwnershipResolver ownership, CallerRecordAccessProbe probe,
        ILogger<Program> logger, CancellationToken ct) =>
        CreateTodoForRoot(ExternalDataService.TodoRootKind.WorkAssignment, id, request, httpContext, dataService, ownership,
            probe, logger, ct);

    /// <summary>
    /// POST /api/v1/external/{projects|matters|workassignments|servicerequests}/{id}/documents — upload a file
    /// and create its <c>sprk_document</c> (task 031 generalized it from project to every document parent).
    /// </summary>
    /// <remarks>
    /// <para><b>Two-stage gate, mirroring <see cref="CreateEvent"/>:</b> Read on the parent, then the
    /// <c>Create</c> right (<see cref="RightsForDocumentParentAsync"/>). A View-Only participant can read
    /// documents but must never add one.</para>
    ///
    /// <para><b>The container is SERVER-DERIVED and the client cannot name it</b> (#858). The request
    /// carries only the file; the container comes from
    /// <c>RecordContainerResolver.ResolveForRecordAsync(parent entity, id)</c>, so the authorization key
    /// and the storage target both derive from the same record id and no code path lets them disagree.
    /// The old route this replaces (<c>POST /api/v1/external/documents/upload</c>) never existed
    /// server-side at all, so there is no prior contract to preserve here.</para>
    ///
    /// <para><b>Unresolved fails honestly.</b> A project with no resolvable container is a configuration
    /// state, not a licence to write somewhere else: it returns 422 rather than falling back to a shared
    /// container. <c>FailClosed</c> — a secure project whose own container is missing — is the case the
    /// resolver exists to refuse, and is likewise never substituted.</para>
    ///
    /// <para><b>Upload is app-only with <see cref="ConflictBehavior.Fail"/>.</b> App-only because an
    /// external CIAM contact is not a Dataverse principal and holds no delegated permission on the drive
    /// (same reason the versions and download routes are app-only). <c>Fail</c> because the alternative
    /// is letting an external participant overwrite an existing document by uploading a file of the same
    /// name — the collision returns 409 with the stored file untouched.</para>
    ///
    /// <para><b>The path is a BARE FILE NAME.</b> Any prefix would make Graph implicitly create folder
    /// segments — the phantom-folder defect. Enforced by <c>SpeUploadPathIsFlatGuardTests</c>.</para>
    ///
    /// <para><b>Ordering:</b> bytes first, then the Dataverse row. A failed row-create leaves an
    /// orphaned file in the container rather than a document record pointing at nothing — the recoverable
    /// direction, and the same order the wizard's pipeline uses.</para>
    /// </remarks>
    private static async Task<IResult> UploadDocumentForParent(
        ExternalDataService.DocumentParentKind parentKind,
        Guid id,
        IFormFile file,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        RecordContainerResolver containerResolver,
        ISpeFileOperations fileStore,
        IRecordOwnershipResolver ownership,
        IRelocatedFileIndexing indexing,
        JobSubmissionService jobs,
        CallerRecordAccessProbe probe,
        ILogger<Program> logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        var noun = DocumentParentNoun(parentKind);
        var parentEntity = ExternalDataService.GetDocumentParentBinding(parentKind).EntityLogicalName;

        // ── AUTHORIZATION FIRST — nothing below touches SPE, or writes Dataverse, until both checks pass ──
        // (A service request's rights need one app-only read of its requester; nothing is written.)
        // Task 036 (FR-20): the rights are confirmed against Dataverse for a caller whose access Dataverse decided.
        var (rights, upstreamFault, unanswered) = await RightsForDocumentParentAsync(
            callerContext, parentKind, id, dataService, modules, ct, CallerRightsReader(probe, httpContext), logger,
            CallerPrivilegeReader(probe, httpContext), hideInvoices);
        if (upstreamFault is not null) return upstreamFault;
        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
        {
            logger.LogWarning("[EXT-UPLOAD] Contact {ContactId} denied — no access to {ParentKind} {ParentId}",
                callerContext.ContactId, parentKind, id);
            return DenyDocumentParent(parentKind);
        }

        // Fix round 4 (F1): Create missing only because Dataverse gave no answer is a retry-able 503 — nothing touches SPE.
        if (new ConfirmedRights(rights, unanswered).IsUnavailableFor(Spaarke.Dataverse.AccessRights.Create))
        {
            logger.LogWarning(
                "[EXT-UPLOAD] Upload to {ParentKind} {ParentId} unavailable: Dataverse gave no answer for the caller's Create",
                parentKind, id);
            return DataverseRightsUnavailable();
        }

        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Create))
        {
            logger.LogWarning(
                "[EXT-UPLOAD] Contact {ContactId} denied — access level lacks Create on {ParentKind} {ParentId}",
                callerContext.ContactId, parentKind, id);
            return Results.Problem(statusCode: 403, title: "Forbidden",
                detail: $"Your access level does not permit uploading documents to this {noun}",
                extensions: new Dictionary<string, object?>
                {
                    ["reasonCode"] = "sdap.access.deny.insufficient_rights"
                });
        }

        // FR-25 (task 030): the document row is stamped with its creator AFTER the SPE write, and the stamp fails closed
        // for an unattributable principal. Refuse here, before the bytes land, so that failure cannot leave an orphaned
        // file in the container (same rule StampCreator enforces).
        if (!ExternalDataService.CanStampCreator(callerContext))
        {
            logger.LogWarning(
                "[EXT-UPLOAD] Refused upload to {ParentKind} {ParentId}: the caller resolves to neither a systemuser nor a contact",
                parentKind, id);
            return Results.Problem(statusCode: 403, title: "Forbidden",
                detail: "Your identity could not be attributed, so the document cannot be uploaded");
        }

        if (file is null || file.Length == 0)
            return Results.Problem(statusCode: 400, title: "Bad Request",
                detail: "A non-empty file is required");

        // Named `uploadPath`, not `fileName`, because that is what the value IS: a client-supplied file
        // name becomes the upload path verbatim, and an unsanitized one containing "/" makes Graph
        // create folders (an operator found real folders minted from a typed date). Sanitizing collapses
        // it to a single bare segment. Both facts are enforced by SpeUploadPathIsFlatGuardTests.
        var uploadPath = SpeUploadPath.SanitizeFileName(file.FileName);

        // ── AUTHORIZED — resolve the document's OWNER from the parent BEFORE any write (task 146) ──
        // A document filed to a secure record is owned by the named Secure team. Resolved before the SPE upload so a
        // refusal leaves neither bytes nor a row behind.
        var (owningTeamId, ownerRefusal) = await ResolveChildOwnerAsync(ownership, parentEntity, id, "document", ct);
        if (ownerRefusal is not null)
        {
            logger.LogWarning(
                "[EXT-UPLOAD] Refused upload to {ParentKind} {ParentId}: no owner could be resolved for the document",
                parentKind, id);
            return ownerRefusal;
        }

        // ── Derive the container from the PARENT RECORD, never from the request ──
        ContainerDecision decision;
        try
        {
            decision = await containerResolver.ResolveForRecordAsync(parentEntity, id, ct);
        }
        catch (SdapProblemException ex)
        {
            return Results.Problem(statusCode: ex.StatusCode, title: ex.Title, detail: ex.Detail,
                extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
        }

        if (decision.Outcome is ContainerDecisionOutcome.Unresolved or ContainerDecisionOutcome.FailClosed
            || string.IsNullOrWhiteSpace(decision.ContainerId))
        {
            // Refuse rather than write into whatever container happens to be reachable. For a secure
            // record that substitution IS the leak this project exists to close.
            logger.LogWarning(
                "[EXT-UPLOAD] No usable container for {ParentKind} {ParentId} (outcome {Outcome}) — refusing upload",
                parentKind, id, decision.Outcome);
            return Results.Problem(statusCode: 422, title: "Storage not configured",
                detail: $"This {noun} has no storage container configured, so the document cannot be "
                        + $"uploaded. Please contact the {noun} owner.");
        }

        FileHandleDto? uploaded;
        try
        {
            await using var content = file.OpenReadStream();
            uploaded = await fileStore.UploadSmallAsync(
                decision.ContainerId, uploadPath, content, ConflictBehavior.Fail, ct);
        }
        catch (SpaarkeStorageException ex) when (ex.StatusCode == 409)
        {
            // Nothing was written — the existing document is intact. Stated plainly so the SPA can tell
            // the user to rename, rather than the upload silently replacing someone else's file.
            logger.LogInformation(
                "[EXT-UPLOAD] Contact {ContactId} hit a name collision on '{FileName}' in {ParentKind} {ParentId}",
                callerContext.ContactId, uploadPath, parentKind, id);
            return Results.Problem(statusCode: 409, title: "File already exists",
                detail: $"A file named '{uploadPath}' already exists in this {noun}. Nothing was uploaded "
                        + "or changed — rename the file and try again.");
        }

        if (uploaded is null)
        {
            logger.LogError("[EXT-UPLOAD] Upload returned no handle for {ParentKind} {ParentId}", parentKind, id);
            return Results.Problem(statusCode: 502, title: "Upload failed",
                detail: "The document could not be stored. Please try again.");
        }

        // One value feeds both the row and the post-upload index request, so the two cannot name different items.
        var pointers = new ExternalUploadedFilePointers(
            // FileHandleDto.DriveId is the drive resolved during the upload; fall back to the
            // container we resolved rather than persisting a null pointer.
            DriveId: uploaded.DriveId ?? decision.ContainerId,
            ItemId: uploaded.Id,
            FileName: uploaded.Name,
            FileSizeBytes: uploaded.Size,
            WebUrl: uploaded.WebUrl);

        var created = await dataService.CreateDocumentAsync(
            parentKind,
            id,
            pointers,
            owningTeamId,
            callerContext, // task 030 (FR-25): the creator stamp comes from the resolved principal
            ct);

        logger.LogInformation(
            "[EXT-UPLOAD] Contact {ContactId} uploaded '{FileName}' to {ParentKind} {ParentId} as document {DocumentId}",
            callerContext.ContactId, uploadPath, parentKind, id, created.SprkDocumentid);

        // Task 063 (owner decision 2026-10-13): index AND profile the new document, both app-only. Only reached once
        // the bytes and the row exist; neither queue can change the 201.
        // Task 022: the follow-up moved to the shared PostUploadFollowUp (the Console door runs the same one).
        await PostUploadFollowUp.QueueIndexingAndProfileAsync(
            parentKind.ToString(), id, created.SprkDocumentid,
            new PostUploadFilePointers(pointers.DriveId, pointers.ItemId, pointers.FileName, pointers.FileSizeBytes, pointers.WebUrl),
            file.ContentType, ExternalUploadSource, "[EXT-UPLOAD]",
            indexing, jobs, httpContext.TraceIdentifier, logger);

        // Response carries the document row only — Graph pointers are never surfaced on this surface.
        // #2687 (R4 D-2): Location names a route that exists — the document's content read under the same parent (no
        // GET …/documents/{documentId} is mapped on this plane). It is authorized like every read here.
        return Results.Created(
            $"/api/v1/external/{DocumentParentSegment(parentKind)}/{id}/documents/{created.SprkDocumentid}/content", created);
    }

    /// <summary>The <c>Source</c> the external upload's index request and profile job carry (telemetry only).</summary>
    private const string ExternalUploadSource = "ExternalUpload";

    /// <summary>The route segment of a document parent, for the Location of a created document.</summary>
    private static string DocumentParentSegment(ExternalDataService.DocumentParentKind parentKind) => parentKind switch
    {
        ExternalDataService.DocumentParentKind.Matter => "matters",
        ExternalDataService.DocumentParentKind.WorkAssignment => "workassignments",
        ExternalDataService.DocumentParentKind.ServiceRequest => "servicerequests",
        _ => "projects",
    };

    /// <summary>
    /// GET /api/v1/external/{projects|matters|workassignments|servicerequests}/{id}/documents/{documentId}/versions
    /// — SPE version history.
    /// </summary>
    /// <remarks>
    /// Authorization is the SAME two-stage gate as <c>DownloadDocumentForParent</c>, deliberately
    /// mirrored rather than reinvented, and for the same reason: nothing touches SPE/Graph until BOTH
    /// checks pass.
    ///   (1) Read on the parent (task 136 — was project presence; task 031 — any document parent), and
    ///   (2) document→parent scoping — a mismatch OR a non-existent document is a UNIFORM 403, so
    ///       this route cannot be used to probe which document ids exist.
    /// Only then are the SPE pointers resolved and the version list read APP-ONLY. It must not use
    /// the OBO ListFileVersionsAsUserAsync path: an external CIAM contact is not a Dataverse
    /// principal and holds no delegated permission on the drive item.
    /// </remarks>
    private static async Task<IResult> ListDocumentVersionsForParent(
        ExternalDataService.DocumentParentKind parentKind,
        Guid id,
        Guid documentId,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        IDocumentStorageResolver storageResolver,
        ISpeFileOperations fileStore,
        Spaarke.Dataverse.IGenericEntityService entityService,
        ILogger<Program> logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // ── AUTHORIZATION FIRST — nothing below reads SPE/Graph until BOTH checks pass ──
        var (rights, upstreamFault, _) = await RightsForDocumentParentAsync(
            callerContext, parentKind, id, dataService, modules, ct, hideInvoices: hideInvoices);
        if (upstreamFault is not null) return upstreamFault;
        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
        {
            logger.LogWarning("[EXT-VERSIONS] Contact {ContactId} denied — no access to {ParentKind} {ParentId}",
                callerContext.ContactId, parentKind, id);
            return DenyDocumentParent(parentKind);
        }

        // Fix round for task 039 (ExternalMultiRootRule, owner option B): as the download route, a document also filed to a
        // SECURE root the caller cannot read is the same uniform 403 as one not under this parent.
        var document = await dataService.GetDocumentParentAndNameAsync(parentKind, documentId, ct);
        var (readable, invoiceFaulted) = await IsDocumentReadableUnderAsync(
            document, documentId, id, callerContext, dataService, ct, hideInvoices, logger);
        if (invoiceFaulted) return InvoiceUnreadableProblem();
        if (!readable)
        {
            logger.LogWarning(
                "[EXT-VERSIONS] Contact {ContactId} denied — document {DocumentId} not in {ParentKind} {ParentId}, also filed to a secure record the caller cannot read, or hidden by the document narrowing",
                callerContext.ContactId, documentId, parentKind, id);
            return DenyDocumentNotUnderParent(parentKind);
        }

        // ── AUTHORIZED — resolve SPE pointers server-side and read app-only ──
        try
        {
            var (driveId, itemId) = await storageResolver.GetSpePointersAsync(documentId, ct);

            var listed = await fileStore.ListFileVersionsAsync(driveId, itemId, ct);
            if (listed is null)
            {
                return Results.Problem(statusCode: 404, title: "Not Found",
                    detail: "Document content is not available.");
            }

            // unified-access-control-r2 task 166, owner round 45 item 1: a version a relocation replayed into a moved
            // file reports its ORIGINAL author and date, so the history an external participant sees is unchanged.
            var versions = await Sprk.Bff.Api.Services.Documents.RelocatedVersionHistory.WithOriginalAuthorshipAsync(
                entityService, documentId, itemId, listed, logger, ct);

            // Project to the external contract. Graph pointers (driveId/itemId) are NEVER surfaced —
            // same rule the content-download route states explicitly.
            var dto = versions
                .Select(v => new ExternalDocumentVersionDto
                {
                    VersionId = v.Id,
                    // For a SharePoint driveItemVersion the id IS the human version label
                    // ("1.0", "2.0", …), so this is the same value, not a fabricated one.
                    VersionLabel = v.Id,
                    CreatedAt = v.LastModifiedDateTime.ToString("o"),
                    // An email's versions are listed without a size.
                    FileSizeBytes = document.IsEmailFile ? null : v.Size,
                    // CreatedByName stays null on the EXTERNAL surface: an external participant has never been shown
                    // who wrote a version, and task 166 f1-v2 (round 45 item 1: "the history a user sees is unchanged")
                    // keeps it so — only the dates of replayed versions are the recorded originals. Showing internal
                    // authors to external contacts is a disclosure decision of its own, not a side effect of a move.
                })
                .ToList();

            return Results.Ok(new ExternalDocumentVersionsResponse { Versions = dto });
        }
        catch (SdapProblemException ex)
        {
            return Results.Problem(statusCode: ex.StatusCode, title: ex.Title, detail: ex.Detail);
        }
    }

    /// <summary>
    /// The calendar events of one accessible root, shared by the project, matter and work-assignment routes (task 039,
    /// FR-03): ONE implementation, three thin adapters that name their root kind, as <see cref="ListTodosForRoot"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Gate:</b> Read on the route root from <see cref="RightsForRoot"/>, or 403 before any Dataverse read. A root
    /// the caller cannot reach, one that does not exist and one the caller holds nothing on are the same answer
    /// (<see cref="DenyRoot"/>), so an id cannot be probed. The rights come from the principal, so there is no Dataverse
    /// read in the decision and nothing here can be a 503; an unreadable events read is flagged <c>truncated</c> like
    /// every other list on this plane (task 105).</para>
    /// <para><b>The project route is the shipped one:</b> the same Read test (<see cref="HoldsReadOnProject"/> is
    /// <c>RightsForRoot(Project)</c>), the same 403 body, the same DTO.</para>
    /// <para><b>Secure records:</b> a secure matter or work assignment is reachable only through the rights the principal
    /// holds on it (a grant row with a level), exactly as for its to-dos and documents; nothing here widens that. An
    /// event also filed to a root the caller cannot read is withheld (<c>ExternalDataService.GetEventsAsync</c>), the same
    /// rule delete-own applies.</para>
    /// </remarks>
    private static async Task<IResult> ListEventsForRoot(
        ExternalDataService.TodoRootKind rootKind,
        Guid rootId,
        HttpContext httpContext,
        ExternalDataService dataService,
        CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // ADR-003: an out-of-scope root DENIES, never an empty list.
        if (!RightsForRoot(callerContext, rootKind, rootId).HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return DenyRoot(rootKind);

        // Task 130-0 fix round 1: an event that belongs to an invoice the caller may not see is hidden (one seam call per page).
        var events = await HideInvoiceLinkedAsync(
            await dataService.GetEventsAsync(rootKind, rootId, callerContext, ct), callerContext, hideInvoices, logger, "events", ct);

        // Task 036 fix round 1 (F4) said this for a project, to a caller whose access Dataverse decided. R4 task 002
        // (FR-06): every root has an event create route now (CreateEventForRoot), and every caller is told whether it would
        // admit them here (AppendTo on the root + prvCreatesprk_Event, asked only of a Dataverse-decided caller).
        var canCreate = await CanCreateUnderRootAsync(
            callerContext, rootKind, rootId, Sprk.Bff.Api.Api.Events.EventEndpoints.CreateEventPrivilege,
            CreateEventCeiling(rootKind), httpContext, probe, privileges, logger, ct);

        // R4 task 014b (FR-35, owner Q-1, uac-r2 Q3): the types the create route would accept from this caller — the ACTIVE rows,
        // narrowed by configuration, and for a Dataverse-decided caller by AppendTo on each row (ONE memoized composite read per
        // request, CreatableEventTypesForCallerAsync). Asked only when canCreate is already true. A type read that could not be
        // completed offers no create at all (canCreate false, no types): a UI affordance only — the create route answers 503.
        IReadOnlyList<ExternalDataService.EventTypeOption> creatable = Array.Empty<ExternalDataService.EventTypeOption>();
        if (canCreate)
        {
            var read = await CreatableEventTypesForCallerAsync(callerContext, dataService, configuration, httpContext, probe, logger, ct);
            if (read is null)
                canCreate = false;
            else
                creatable = read;
        }

        // R4 task 008 review round 1 (F2-1, FR-07) asked AppendTo on the Task row for canCreateTask; since task 014b that is ONE
        // question of the creatable set above, so the two cannot disagree.
        var canCreateTask = canCreate && creatable.Any(t => t.Id == Spaarke.Dataverse.EventTypeRef.Task);

        // R4 task 014b (FR-36, uac-r2 Q1): each row says whether the PATCH route would admit this caller — the SAME edit decision
        // (EventEditDecisionAsync). An undecidable row offers no edit (false); the PATCH itself answers that caller a 503.
        var rows = await WithEventEditAffordancesAsync(
            events.Value, callerContext, httpContext, probe, privileges, logger, ct);

        // R4 review F1 (FR-06/07): the event delete route's list-level answer (the documents list's D-27 rule): Read on the
        // root was confirmed above; the route's own ceiling (DeleteEvent) and, for a Dataverse-decided caller, the sprk_event
        // Delete privilege.
        // #3154 review round 2 (#3619): that Read again on the principal the delete route would hand its handler.
        var deletePrincipal = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(
            callerContext, privileges, WorkforceRoleCeilingGate.DeleteEvent, ct);
        var canDelete = await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, WorkforceRoleCeilingGate.DeleteEvent, ct)
                        && RightsForRoot(deletePrincipal, rootKind, rootId).HasFlag(Spaarke.Dataverse.AccessRights.Read)
                        && await DataverseAdmitsDeleteAsync(callerContext, CallerPrivilegeReader(probe, httpContext), DeleteEventPrivilege, logger, ct);

        // #3433, D-58 (#3744): every row says whether the delete route would admit it — the list-level answer AND the route's own
        // row decision (DeleteOwnRowDecisionAsync: the creator stamp, Read on EVERY root the event is filed under, and for a
        // Dataverse-decided caller Dataverse's Delete on the row, through the edit decision's remembered row question,
        // EventRowRightsReader, so a row is asked once for both), for the principal the route would hand its handler. Never the
        // creator stamp alone: an event also filed under a record the caller cannot read is false. An event's parents are roots,
        // decided from the principal's rights, so no parent is read. The route still decides every delete. Review F1: when that
        // principal is narrower than the caller's (#3154), the row must also pass the list's own hiding rules for it.
        var rowCanDelete = await RowDeleteAffordancesAsync(
            ExternalDataService.DeletableKind.Event,
            rows.Select(e => new DeleteAffordanceRow(e.SprkEventid, e.DeleteTarget, e.RuleRoots, e.InvoiceLinks)).ToList(),
            canDelete, callerContext, deletePrincipal, routeParentRead: null,
            // The route's parent read (RightsForDocumentParentAsync) for a root parent is RightsForRoot on the principal: no read.
            // A parent that is not a root (never an event's) is None, so its row is false.
            _ => (parent, _) => Task.FromResult<(Spaarke.Dataverse.AccessRights, IResult?)>(
                (RightsForRoot(deletePrincipal, RootKindOf(parent.Kind), parent.Id), null)),
            EventRowRightsReader(deletePrincipal, probe, httpContext, logger), dataService, hideInvoices, logger, ct);
        for (var i = 0; i < rows.Count; i++)
            rows[i].CanDelete = rowCanDelete[i];

        return Results.Ok(new ExternalCollectionResponse<ExternalEventDto>
        {
            Value = rows,
            Truncated = events.Truncated,
            CanCreate = canCreate,
            CanDelete = canDelete,
            CanCreateTask = canCreateTask,
            CreatableEventTypes = creatable.Select(ToTypeOptionDto).ToList(),
        });
    }

    /// <summary>GET /api/v1/external/projects/{id}/events — calendar events for a project.</summary>
    private static Task<IResult> GetEvents(
        Guid id, HttpContext httpContext, ExternalDataService dataService, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges, IConfiguration configuration,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListEventsForRoot(ExternalDataService.TodoRootKind.Project, id, httpContext, dataService, probe, privileges, configuration,
            logger, ct, hideInvoices);

    /// <summary>GET /api/v1/external/matters/{id}/events — calendar events for a matter (task 039).</summary>
    private static Task<IResult> GetMatterEvents(
        Guid id, HttpContext httpContext, ExternalDataService dataService, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges, IConfiguration configuration,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListEventsForRoot(ExternalDataService.TodoRootKind.Matter, id, httpContext, dataService, probe, privileges, configuration,
            logger, ct, hideInvoices);

    /// <summary>GET /api/v1/external/workassignments/{id}/events — calendar events for a work assignment (task 039).</summary>
    private static Task<IResult> GetWorkAssignmentEvents(
        Guid id, HttpContext httpContext, ExternalDataService dataService, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges, IConfiguration configuration,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct) =>
        ListEventsForRoot(ExternalDataService.TodoRootKind.WorkAssignment, id, httpContext, dataService, probe, privileges,
            configuration, logger, ct, hideInvoices);

    /// <summary>POST /api/v1/external/projects/{id}/events — create a calendar event on a project.</summary>
    private static Task<IResult> CreateEvent(
        Guid id, CreateExternalEventRequest request, HttpContext httpContext,
        ExternalDataService dataService, IRecordOwnershipResolver ownership, CallerRecordAccessProbe probe,
        RecordContactAccessService contactAccess, IConfiguration configuration, IDataversePrivilegeChecker privileges,
        ILogger<Program> logger, CancellationToken ct) =>
        CreateEventForRoot(ExternalDataService.TodoRootKind.Project, id, request, httpContext, dataService, ownership,
            probe, contactAccess, configuration, privileges, logger, ct);

    /// <summary>POST /api/v1/external/matters/{id}/events — create a calendar event on a matter (R4 task 002, FR-08).</summary>
    private static Task<IResult> CreateMatterEvent(
        Guid id, CreateExternalEventRequest request, HttpContext httpContext,
        ExternalDataService dataService, IRecordOwnershipResolver ownership, CallerRecordAccessProbe probe,
        RecordContactAccessService contactAccess, IConfiguration configuration, IDataversePrivilegeChecker privileges,
        ILogger<Program> logger, CancellationToken ct) =>
        CreateEventForRoot(ExternalDataService.TodoRootKind.Matter, id, request, httpContext, dataService, ownership,
            probe, contactAccess, configuration, privileges, logger, ct);

    /// <summary>POST /api/v1/external/workassignments/{id}/events — create a calendar event on a work assignment (R4 task 002, FR-08).</summary>
    private static Task<IResult> CreateWorkAssignmentEvent(
        Guid id, CreateExternalEventRequest request, HttpContext httpContext,
        ExternalDataService dataService, IRecordOwnershipResolver ownership, CallerRecordAccessProbe probe,
        RecordContactAccessService contactAccess, IConfiguration configuration, IDataversePrivilegeChecker privileges,
        ILogger<Program> logger, CancellationToken ct) =>
        CreateEventForRoot(ExternalDataService.TodoRootKind.WorkAssignment, id, request, httpContext, dataService, ownership,
            probe, contactAccess, configuration, privileges, logger, ct);

    /// <summary>
    /// Create a calendar event on one accessible root — project, matter or work assignment. ONE implementation; the three
    /// route handlers are thin adapters that name their root kind (spaarke-SPA-external-access-platform-r4 task 002, FR-08;
    /// the shape of <see cref="CreateTodoForRoot"/>).
    /// </summary>
    /// <remarks>
    /// <para>Two-stage gate, mirroring <see cref="CreateTodoForRoot"/>: Read on the route root first
    /// (<see cref="RightsForRoot"/>, the same test the project route's <c>HasProjectAccess</c> made), then the
    /// <c>Create</c> right. Read access alone must not permit a write — a View-Only external user can list events but
    /// never add one.</para>
    /// <para><b>The project route's responses do not change:</b> the first 403 is <see cref="DenyRoot"/> ("You do not have
    /// access to this project"), the insufficient-rights 403 keeps its detail and <c>reasonCode</c>, and the Location is
    /// <c>/api/v1/external/projects/{id}/events/{eventId}</c>.</para>
    /// <para>The parent comes only from the ROUTE: <see cref="CreateExternalEventRequest"/> has no regarding member, so the
    /// root gated here is necessarily the root written (<see cref="ExternalDataService.BuildEventCreatePayload"/> binds
    /// through <see cref="ExternalDataService.TryGetRootBinding"/>).</para>
    /// </remarks>
    private static async Task<IResult> CreateEventForRoot(
        ExternalDataService.TodoRootKind rootKind,
        Guid id,
        CreateExternalEventRequest request,
        HttpContext httpContext,
        ExternalDataService dataService,
        IRecordOwnershipResolver ownership,
        CallerRecordAccessProbe probe,
        RecordContactAccessService contactAccess,
        IConfiguration configuration,
        IDataversePrivilegeChecker privileges,
        ILogger logger,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        var binding = ExternalDataService.TryGetRootBinding(rootKind);
        if (binding is null || !RightsForRoot(callerContext, rootKind, id).HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return DenyRoot(rootKind);

        // Require Create on THIS root (see CreateTodoForRoot — effective as of task 033). Task 036 (FR-20): confirmed against
        // Dataverse (AppendTo on the root, and since fix round 1 the caller's prvCreatesprk_Event) for a caller whose
        // access Dataverse decided.
        // Fix round 4 (F1): Create missing only because Dataverse gave no answer is a retry-able 503, not a denial.
        var confirmed = await RightsForRootWriteAsync(
            callerContext, rootKind, id, CallerRightsReader(probe, httpContext), logger, ct,
            Sprk.Bff.Api.Api.Events.EventEndpoints.CreateEventPrivilege, CallerPrivilegeReader(probe, httpContext));
        if (confirmed.IsUnavailableFor(Spaarke.Dataverse.AccessRights.Create))
            return DataverseRightsUnavailable();
        if (!confirmed.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Create))
            return DenyEventCreate(rootKind);

        if (string.IsNullOrWhiteSpace(request.SprkName))
            return Results.Problem(statusCode: 400, title: "Bad Request",
                detail: "sprk_name is required");
        // Review pass 2 (K2): longer than the column is the caller's 400, not a Dataverse 400 behind a 503. Applies to every body,
        // the legacy untyped one included (Dataverse refused it before 014b too, as a fault).
        if (request.SprkName.Length > ExternalDataService.EventNameMaxLength)
            return EventNameTooLong();

        // Task 097 review F9: never write an arbitrary status integer. Draft or Open only; omitted ⇒ Open. Checked
        // before the owner is resolved, so a malformed body costs no Dataverse read.
        if (request.SprkStatus is { } status && !ExternalDataService.ExternalCreatableStatuses.Contains(status))
            return Results.Problem(statusCode: 400, title: "Bad Request",
                detail: "sprk_status must be Draft (1) or Open (659490001); omit it to create the event Open.");

        // R4 task 008 (uac-r2 review 2026-11-13, B; ADR-019): the event type is a CLOSED set — "task" or omitted. Anything else is
        // a 400 with a stable errorCode, before any Dataverse read, and nothing is created. Omitted is today's create exactly.
        if (!ExternalDataService.IsCreatableEventType(request.EventType))
            return Results.Problem(statusCode: 400, title: "Bad Request",
                detail: "eventType must be \"task\"; omit it to create an event with no type.",
                extensions: new Dictionary<string, object?>
                {
                    ["errorCode"] = ExternalDataService.EventTypeNotAllowedErrorCode
                });

        // R4 task 014b (FR-35, owner Q-1): a new-shape body names its type — eventTypeId, or eventType "task" (one release).
        // Both sent and naming different types is the same 400. LEGACY-EVENT-CREATE-R4: a legacy untyped body
        // (CreateExternalEventRequest.IsLegacyUntypedCreate) names none and is not refused for it.
        if (request.EventTypeId is { } namedType && namedType != Guid.Empty
            && request.EventType is ExternalDataService.TaskEventType && namedType != Spaarke.Dataverse.EventTypeRef.Task)
            return EventBadRequest("eventType and eventTypeId name different types.", ExternalDataService.EventTypeNotAllowedErrorCode);
        var namedEventTypeId = ExternalDataService.EventTypeIdOf(request);
        if (namedEventTypeId is null && !request.IsLegacyUntypedCreate)
            return EventBadRequest("eventTypeId is required.", ExternalDataService.EventTypeRequiredErrorCode);

        // R4 task 014b (owner Q-4): priority is one of the four, description at most 2,000 characters.
        if (request.SprkPriority is { } priority && !ExternalDataService.EventPriorities.Contains(priority))
            return EventBadRequest("sprk_priority must be Low, Normal, High or Urgent.", ExternalDataService.EventPriorityInvalidErrorCode);
        if (request.SprkDescription is { Length: > ExternalDataService.EventDescriptionMaxLength })
            return EventBadRequest("sprk_description is longer than 2,000 characters.", ExternalDataService.EventDescriptionTooLongErrorCode);

        // Task 098: sprk_event.sprk_duedate is a calendar date (Dataverse Date Only); refuse what is not one rather than let
        // Dataverse answer 400 behind a 500.
        if (DueDateProblem(request.SprkDuedate) is { } badDueDate)
            return badDueDate;

        // LEGACY-EVENT-CREATE-R4 (CreateExternalEventRequest.IsLegacyUntypedCreate; remove in R5 with the "task" alias): the old
        // SPA's untyped "Event" body, having passed every check it had before 014b, creates an untyped event exactly as before —
        // no type read, no type rule, no assignee.
        if (namedEventTypeId is not { } eventTypeId)
            return await CreateEventAfterOwnerAsync(rootKind, id, binding, request, callerContext, dataService, ownership, ct);

        // R4 task 014b (FR-35, uac-r2 Q3): the type must be in the CREATABLE set — active, allowed by configuration. A type read
        // that could not be completed is a 503 and nothing is written; an unknown, inactive or not-allowed id is the same 400.
        IReadOnlyList<ExternalDataService.EventTypeOption> types;
        try
        {
            types = await dataService.GetEventTypesAsync(ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return EventTypesUnavailable();
        }

        var chosen = ExternalDataService.CreatableEventTypes(
            types, ExternalDataService.AllowedEventTypeIds(configuration), appendTo: null).FirstOrDefault(t => t.Id == eventTypeId);
        if (chosen is null)
            return EventBadRequest("This event type cannot be created here.", ExternalDataService.EventTypeNotAllowedErrorCode);

        // R4 task 008 (uac-r2 B1), widened by task 014b to every type: the event binds a row of sprk_eventtype_ref, and the BFF writes
        // app-only, so Dataverse never asks the caller's AppendTo on that row itself. For a caller whose access Dataverse decides (a
        // systemuser), ask it here, through the same app-only reader that names the caller's systemuser (CallerRightsReader — never
        // OBO on this plane), before anything is written: no AppendTo is the route's own create refusal (403); no answer is the
        // retry-able 503. A contact is not asked: an event type confers no access.
        if (callerContext.DataverseConfirmsWrites)
        {
            var typeRefusal = await EventTypeAppendToRefusalAsync(
                rootKind, eventTypeId, CallerRightsReader(probe, httpContext), httpContext.TraceIdentifier, logger, ct);
            if (typeRefusal is not null)
                return typeRefusal;
        }

        // R4 task 014b (owner Q-1): a type that requires a due date gets one.
        if (chosen.RequiresDueDate && string.IsNullOrWhiteSpace(request.SprkDuedate))
            return EventBadRequest("This event type requires a due date.", ExternalDataService.EventDueDateRequiredErrorCode);

        // R4 task 014b (owner Q-5, uac-r2 Q4 + 2026-11-16 condition 2): the first assignee must be in the record's server-computed
        // assignable set (RecordContactAccessService, Known only). The event is filed under THIS root only (one root, one bind), so
        // the root's set is every parent's. Unknown is the 503 and nothing is written; outside the set is the 400.
        if (request.AssignedToContactId is { } assignee)
        {
            // uac-r2 gate F3: naming an assignee asks the assignable set, which is contact data; the caller's role must read contacts,
            // as assignable-people requires — checked BEFORE the set is asked, so 400-vs-201 cannot reveal who has access.
            if (!await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, WorkforceRoleCeilingGate.AssignEventContact, ct))
                return DenyEventAssign(rootKind);

            // #3154 review round 2 (owner decision B): when the create right on the root is only the linked WorkforceHome contact's,
            // the role must also let that contact read contacts, as the contact signing in itself would be asked (a systemuser too).
            // #3154 part 5b: a Create Dataverse itself grants on the root (AppendTo plus the event Create privilege) is not linked-only.
            if (!await WorkforceRoleCeilingGate.AdmitsLinkedTermAsync(
                    callerContext, privileges, WorkforceRoleCeilingGate.AssignEventContact,
                    GrantRootsOf(new[] { (rootKind, id) }), Spaarke.Dataverse.AccessRights.Create,
                    RightsWithoutLinkedTerm(callerContext, CallerRightsReader(probe, httpContext), logger,
                        Sprk.Bff.Api.Api.Events.EventEndpoints.CreateEventPrivilege, CallerPrivilegeReader(probe, httpContext)),
                    ct))
                return DenyEventAssign(rootKind);

            // A create is filed under the route root only, so checking the root's assignable set is sufficient (coordinator, 2026-11-16).
            if (await AssigneeDecisionAsync(contactAccess, rootKind, id, assignee, ct) is { } assigneeRefusal)
                return assigneeRefusal;
        }

        return await CreateEventAfterOwnerAsync(rootKind, id, binding, request, callerContext, dataService, ownership, ct);
    }

    /// <summary>The tail every event create shares, once its body has passed its rules: the owner, then the write.</summary>
    private static async Task<IResult> CreateEventAfterOwnerAsync(
        ExternalDataService.TodoRootKind rootKind, Guid id, ExternalDataService.TodoRootBinding binding,
        CreateExternalEventRequest request, CallerPrincipal callerContext, ExternalDataService dataService,
        IRecordOwnershipResolver ownership, CancellationToken ct)
    {
        // Task 146: owned by the ROOT's team (the named Secure team for a secure root), or refused.
        var (owningTeamId, ownerRefusal) = await ResolveChildOwnerAsync(ownership, binding.EntityLogicalName, id, "event", ct);
        if (ownerRefusal is not null)
            return ownerRefusal;

        // Task 030 (FR-25): the creator stamp comes from the resolved principal.
        var created = await dataService.CreateEventAsync(rootKind, id, request, owningTeamId, callerContext, ct);
        // #2687 (R4 D-2): Location names the event read that exists (GET /events/{id}); no GET …/{root}/{id}/events/{eventId}
        // is mapped on this plane. That read re-checks Read on every parent of the event.
        return Results.Created($"/api/v1/external/events/{created.SprkEventid}", created);
    }

    /// <summary>The event create's insufficient-rights 403 (its detail and <c>reasonCode</c> are the shipped ones).</summary>
    private static IResult DenyEventCreate(ExternalDataService.TodoRootKind rootKind) =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: $"Your access level does not permit creating events on this {RootNoun(rootKind)}",
            extensions: new Dictionary<string, object?>
            {
                ["reasonCode"] = "sdap.access.deny.insufficient_rights"
            });

    /// <summary>
    /// R4 task 008 (uac-r2 review 2026-11-13, B1; task 014b widened it from the Task row to every type): the create route's answer
    /// to a type from a Dataverse-decided caller, from <see cref="EventTypeAppendToAsync"/> (the same question the event lists'
    /// <c>creatableEventTypes</c> asks). <see langword="null"/> when the caller holds AppendTo on the type row;
    /// <see cref="DenyEventCreate"/> (403) for "no"; <see cref="DataverseRightsUnavailable"/> (503, nothing written) when Dataverse
    /// gave no answer or the read threw — a fault is never a denial (task 036 fix round 4, F1).
    /// </summary>
    private static async Task<IResult?> EventTypeAppendToRefusalAsync(
        ExternalDataService.TodoRootKind rootKind,
        Guid eventTypeId,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        string traceId,
        ILogger logger,
        CancellationToken ct)
    {
        switch (await EventTypeAppendToAsync(eventTypeId, readCallerRights, traceId, logger, ct).ConfigureAwait(false))
        {
            case null:
                return DataverseRightsUnavailable();
            case false:
                logger.LogWarning(
                    "[EXT-EVENT] Refused an event on a {RootKind}: Dataverse does not grant the caller AppendTo on its event type. TraceId={TraceId}",
                    rootKind, traceId);
                return DenyEventCreate(rootKind);
            default:
                return null;
        }
    }

    /// <summary>
    /// R4 task 008 (uac-r2 B1; review round 1, F2-1; task 014b: any type row): whether a Dataverse-decided caller holds AppendTo on
    /// one row of <c>sprk_eventtype_ref</c>, asked through <paramref name="readCallerRights"/> (the route's
    /// <see cref="CallerRightsReader"/>: app-only, naming the caller's resolved systemuser — never OBO on this plane). The ONE
    /// question behind both the create's refusal (<see cref="EventTypeAppendToRefusalAsync"/>) and the lists' creatable set
    /// (<see cref="ReadEventTypeAppendToAsync"/>), so the two cannot drift. <see langword="true"/>/<see langword="false"/> is
    /// Dataverse's answer; <see langword="null"/> is no answer (the read returned none or threw), logged at Information with the
    /// trace id and nothing that names the caller. Only the caller's own cancellation is rethrown.
    /// </summary>
    private static async Task<bool?> EventTypeAppendToAsync(
        Guid eventTypeId,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        string traceId,
        ILogger logger,
        CancellationToken ct)
    {
        Spaarke.Dataverse.AccessRights? answer;
        try
        {
            answer = await readCallerRights(Spaarke.Dataverse.EventTypeRef.EntitySet, eventTypeId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            // #3313 (R4 D-46): the exception's type only, never its text (NFR-04: no tenant, oid, UPN, email or token in logs).
            logger.LogInformation(
                "[EXT-EVENT] AppendTo on event type {EventTypeId} could not be read | ExceptionType {ExceptionType}. TraceId={TraceId}",
                eventTypeId, ex.GetType().Name, traceId);
            return null;
        }

        if (answer is not { } rights)
        {
            logger.LogInformation(
                "[EXT-EVENT] Dataverse gave no answer for AppendTo on event type {EventTypeId}. TraceId={TraceId}", eventTypeId, traceId);
            return null;
        }

        return rights.HasFlag(Spaarke.Dataverse.AccessRights.AppendTo);
    }

    // -------------------------------------------------------------------------------------------
    // R4 task 014b — event types, assignees, the event record check, GET/PATCH /events/{id}
    // -------------------------------------------------------------------------------------------

    /// <summary>The 503 reason code when the event types could not be read completely (nothing was written).</summary>
    internal const string EventTypesUnavailableReasonCode = "sdap.event.types_unavailable";

    /// <summary>The 503 reason code when the people with access to the record could not be decided (nothing was written).</summary>
    internal const string AssigneesUnavailableReasonCode = "sdap.event.assignees_unavailable";

    /// <summary>The 503 reason code of an event GET or PATCH that could not be checked right now (nothing was written).</summary>
    internal const string EventUnavailableReasonCode = "sdap.event.unavailable";

    /// <summary>The reason code of an event PATCH from a caller who can read the event but not edit it (uac-r2 Q1).</summary>
    internal const string EventUpdateDeniedReasonCode = "sdap.access.deny.event_update";

    /// <summary>The reason code of an assignable-people read from a caller who may neither create nor edit an event there.</summary>
    internal const string EventAssignDeniedReasonCode = "sdap.access.deny.event_assign";

    /// <summary>The 400 errorCode of an event PATCH whose body sets no editable field.</summary>
    internal const string EventUpdateEmptyErrorCode = "sdap.event.update_empty";

    /// <summary>A 400 with the stable <c>errorCode</c> (ADR-019) of an event create or PATCH; nothing is written.</summary>
    private static IResult EventBadRequest(string detail, string errorCode) =>
        Results.Problem(statusCode: 400, title: "Bad Request", detail: detail,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });

    /// <summary>Review pass 2 (K2): <c>sprk_name</c> longer than the column (create and PATCH).</summary>
    private static IResult EventNameTooLong() =>
        EventBadRequest($"sprk_name is longer than {ExternalDataService.EventNameMaxLength:N0} characters.", ExternalDataService.EventNameTooLongErrorCode);

    private static IResult EventTypesUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Event types unavailable",
            detail: "The event types could not be read right now, and nothing was written. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = EventTypesUnavailableReasonCode });

    private static IResult AssigneesUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "People unavailable",
            detail: "The people with access to this record could not be read right now, and nothing was written. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = AssigneesUnavailableReasonCode });

    private static IResult EventUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Event unavailable",
            detail: "The event could not be checked right now, and nothing was changed. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = EventUnavailableReasonCode });

    private static IResult DenyEventUpdate() =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: "Your access level does not permit changing this event.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = EventUpdateDeniedReasonCode });

    private static IResult DenyEventAssign(ExternalDataService.TodoRootKind rootKind) =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: $"Your access level does not permit assigning events on this {RootNoun(rootKind)}",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = EventAssignDeniedReasonCode });

    private static ExternalEventTypeOptionDto ToTypeOptionDto(ExternalDataService.EventTypeOption t) =>
        new() { Id = t.Id.ToString(), Name = t.Name, RequiresDueDate = t.RequiresDueDate };

    /// <summary>The grant root type of a route root kind (the three are the same set); null for a deny state.</summary>
    private static ExternalGrantRootType? GrantRootTypeOf(ExternalDataService.TodoRootKind rootKind) => rootKind switch
    {
        ExternalDataService.TodoRootKind.Project => ExternalGrantRootType.Project,
        ExternalDataService.TodoRootKind.Matter => ExternalGrantRootType.Matter,
        ExternalDataService.TodoRootKind.WorkAssignment => ExternalGrantRootType.WorkAssignment,
        _ => null,
    };

    /// <summary>The route root kind of an event parent (an event's parents are its three regarding lookups only).</summary>
    private static ExternalDataService.TodoRootKind RootKindOf(ExternalDataService.DocumentParentKind parentKind) => parentKind switch
    {
        ExternalDataService.DocumentParentKind.Project => ExternalDataService.TodoRootKind.Project,
        ExternalDataService.DocumentParentKind.Matter => ExternalDataService.TodoRootKind.Matter,
        ExternalDataService.DocumentParentKind.WorkAssignment => ExternalDataService.TodoRootKind.WorkAssignment,
        _ => ExternalDataService.TodoRootKind.None,
    };

    /// <summary>
    /// THE creatable event-type set for this caller (FR-35, owner Q-1, uac-r2 Q3): every ACTIVE <c>sprk_eventtype_ref</c> row,
    /// narrowed by <c>ExternalAccess:EventTypes:Allowed</c>, and for a Dataverse-decided caller to the rows it holds AppendTo on
    /// (<see cref="ReadEventTypeAppendToAsync"/>; a row with no answer is left out). A contact gets every active (allowed) row: an
    /// event type confers no access. <see langword="null"/> when the type rows could not be read completely.
    /// </summary>
    private static async Task<IReadOnlyList<ExternalDataService.EventTypeOption>?> CreatableEventTypesForCallerAsync(
        CallerPrincipal caller, ExternalDataService dataService, IConfiguration configuration, HttpContext httpContext,
        CallerRecordAccessProbe probe, ILogger logger, CancellationToken ct)
    {
        IReadOnlyList<ExternalDataService.EventTypeOption> types;
        try
        {
            types = await dataService.GetEventTypesAsync(ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            logger.LogWarning("[EXT-EVENT] The event types could not be read; no create is offered. TraceId={TraceId}",
                httpContext.TraceIdentifier);
            return null;
        }

        var allowed = ExternalDataService.AllowedEventTypeIds(configuration);
        if (!caller.DataverseConfirmsWrites)
            return ExternalDataService.CreatableEventTypes(types, allowed, appendTo: null);

        // Only the rows that could be offered are asked about.
        var candidates = ExternalDataService.CreatableEventTypes(types, allowed, appendTo: null);
        var appendTo = await ReadEventTypeAppendToAsync(
            caller, candidates.Select(t => t.Id).ToList(), CallerRightsReader(probe, httpContext), httpContext, logger, ct);
        return ExternalDataService.CreatableEventTypes(candidates, allowed, appendTo);
    }

    /// <summary>
    /// AppendTo on each of <paramref name="typeIds"/> for a Dataverse-decided caller: ONE composite read per request
    /// (<see cref="RequestAccessMemo"/>; key = the principal kind, its id and the sorted type ids), fanned out over the existing
    /// app-only probe question (<see cref="EventTypeAppendToAsync"/>) at most <see cref="EventTypeProbeConcurrency"/> at a time —
    /// the probe has no batch form. Remembered only when EVERY row was answered; a row with no answer is <see langword="null"/>.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, bool?>> ReadEventTypeAppendToAsync(
        CallerPrincipal caller, IReadOnlyList<Guid> typeIds,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        HttpContext httpContext, ILogger logger, CancellationToken ct)
    {
        var sorted = typeIds.Distinct().OrderBy(id => id).ToList();
        if (sorted.Count == 0)
            return new Dictionary<Guid, bool?>();

        async Task<IReadOnlyDictionary<Guid, bool?>> ReadAsync(CancellationToken token)
        {
            var answers = new System.Collections.Concurrent.ConcurrentDictionary<Guid, bool?>();
            await Parallel.ForEachAsync(sorted,
                new ParallelOptions { MaxDegreeOfParallelism = EventTypeProbeConcurrency, CancellationToken = token },
                async (typeId, inner) =>
                    answers[typeId] = await EventTypeAppendToAsync(typeId, readCallerRights, httpContext.TraceIdentifier, logger, inner)
                        .ConfigureAwait(false)).ConfigureAwait(false);
            return answers;
        }

        var memo = RequestAccessMemo.For(httpContext);
        if (memo is null)
            return await ReadAsync(ct);

        var key = $"event-type-appendto:systemuser:{AppOnlyConfirmationPrincipal(caller):N}:{string.Join(",", sorted.Select(id => id.ToString("N")))}";
        return await memo.GetOrReadAsync(key, ReadAsync, answers => answers.Values.All(a => a is not null), ct);
    }

    /// <summary>The bound on concurrent AppendTo questions for the creatable set (the probe's own record-lookup bound).</summary>
    private const int EventTypeProbeConcurrency = 4;

    /// <summary>
    /// The assignee rule (owner Q-5; uac-r2 Q4, condition 2 of 2026-11-16): <paramref name="assignee"/> must be in the record's
    /// server-computed assignable set (<see cref="RecordContactAccessService"/>, Known only). <see langword="null"/> when it is;
    /// the 400 <c>assignee_not_allowed</c> when it is not; the 503 when the set is Unknown — never a write.
    /// </summary>
    private static async Task<IResult?> AssigneeDecisionAsync(
        RecordContactAccessService contactAccess, ExternalDataService.TodoRootKind rootKind, Guid rootId, Guid assignee,
        CancellationToken ct)
    {
        if (GrantRootTypeOf(rootKind) is not { } rootType)
            return EventBadRequest("This person cannot be assigned here.", ExternalDataService.EventAssigneeNotAllowedErrorCode);

        switch (await contactAccess.GetContactsWithAccessAsync(rootType, rootId, ct))
        {
            case RecordContactAccess.Known known:
                return assignee != Guid.Empty && known.Contacts.Any(c => c.ContactId == assignee)
                    ? null
                    : EventBadRequest("This person cannot be assigned here.", ExternalDataService.EventAssigneeNotAllowedErrorCode);
            default:
                return AssigneesUnavailable();
        }
    }

    /// <summary>The edit decision on one event (uac-r2 Q1).</summary>
    private enum EventEditDecision
    {
        Allowed,
        Denied,
        Unavailable,

        /// <summary>Dataverse answered that the systemuser cannot READ the event row (uac-r2 Q1: can't read is the uniform 404).</summary>
        NotReadable,
    }

    /// <summary>
    /// THE edit right on an event (FR-36, uac-r2 Q1), re-checked on every request: Write (Collaborate or Full Access) on EVERY
    /// parent the event is filed under (<see cref="RightsForRootWriteAsync"/>), and for a caller whose access Dataverse decides,
    /// ALSO Dataverse's Write on the event ROW (<see cref="WithDataverseRightsAsync"/>, app-only naming the systemuser — no OBO).
    /// No parent, or a parent that is not one of the three roots, is Denied. A right missing only because Dataverse gave no
    /// answer is Unavailable (the PATCH's 503). Dataverse's answer WITHOUT Read on the event row is NotReadable (the PATCH's
    /// uniform 404, uac-r2 Q1). The list and GET use the SAME decision for <c>canEdit</c> (only Allowed is true).
    /// <para>NotReadable refuses only the PATCH: the GET's readability is the parent rule (owner decision Q-7), so the same
    /// systemuser gets the GET's 200 with <c>canEdit</c> false. The asymmetry is deliberate (uac-r2 K6; see <see cref="GetEvent"/>).</para>
    /// </summary>
    /// <param name="rootCache">Root answers already decided in this request (the list asks many rows under few roots).</param>
    /// <param name="httpContext">The request whose <see cref="RequestAccessMemo"/> remembers the row answer.</param>
    private static async Task<EventEditDecision> EventEditDecisionAsync(
        CallerPrincipal caller, Guid eventId, IReadOnlyList<(ExternalDataService.TodoRootKind Kind, Guid Id)> parents,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        ILogger logger, CancellationToken ct,
        IDictionary<(ExternalDataService.TodoRootKind, Guid), ConfirmedRights>? rootCache = null,
        HttpContext? httpContext = null)
    {
        if (parents.Count == 0)
            return EventEditDecision.Denied;

        var unavailable = false;
        foreach (var (kind, id) in parents)
        {
            if (kind is ExternalDataService.TodoRootKind.None or ExternalDataService.TodoRootKind.Ambiguous)
                return EventEditDecision.Denied;

            ConfirmedRights rights;
            if (rootCache is not null && rootCache.TryGetValue((kind, id), out var cached))
            {
                rights = cached;
            }
            else
            {
                rights = await RightsForRootWriteAsync(caller, kind, id, readCallerRights, logger, ct);
                if (rootCache is not null)
                    rootCache[(kind, id)] = rights;
            }

            if (rights.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Write))
                continue;
            if (!rights.IsUnavailableFor(Spaarke.Dataverse.AccessRights.Write))
                return EventEditDecision.Denied;
            unavailable = true;
        }

        if (unavailable)
            return EventEditDecision.Unavailable;

        if (!caller.DataverseConfirmsWrites)
            return EventEditDecision.Allowed;

        // uac-r2 Q1: a systemuser ALSO needs Dataverse's Write on the event row itself (the parent rule alone is not enough), and
        // Dataverse's own answer decides Read on the row too (review pass 2, F4): an answer without Read is "can't read".
        var answer = await EventRowRightsAsync(caller, eventId, readCallerRights, httpContext, logger, ct);
        if (answer is not { } rowRights)
            return EventEditDecision.Unavailable;
        var surface = SurfaceRightsFromDataverse(rowRights);
        if (!surface.HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return EventEditDecision.NotReadable;
        return surface.HasFlag(Spaarke.Dataverse.AccessRights.Write) ? EventEditDecision.Allowed : EventEditDecision.Denied;
    }

    /// <summary>
    /// Dataverse's answer about a Dataverse-decided caller on ONE event row (app-only naming the systemuser — no OBO,
    /// <see cref="CallerRightsReader"/>), remembered for the request in <see cref="RequestAccessMemo"/> (key: the principal kind,
    /// its id and the event id) only when Dataverse answered. <see langword="null"/> when it gave no answer or the read threw:
    /// never "no access" (task 036 fix round 4, F1).
    /// </summary>
    private static async Task<Spaarke.Dataverse.AccessRights?> EventRowRightsAsync(
        CallerPrincipal caller, Guid eventId,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        HttpContext? httpContext, ILogger logger, CancellationToken ct)
    {
        var entitySet = ExternalDataService.GetDeletableBinding(ExternalDataService.DeletableKind.Event).EntitySet;

        async Task<Spaarke.Dataverse.AccessRights?> ReadAsync(CancellationToken token)
        {
            try
            {
                return await readCallerRights(entitySet, eventId, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
            {
                logger.LogError(ex,
                    "[EXT-EVENT] Dataverse's rights on event {EventId} could not be read for the caller: unavailable, not refused.",
                    eventId);
                return null;
            }
        }

        var memo = RequestAccessMemo.For(httpContext);
        if (memo is null)
            return await ReadAsync(ct);

        var key = $"event-row-rights:systemuser:{AppOnlyConfirmationPrincipal(caller):N}:{eventId:N}";
        return await memo.GetOrReadAsync(key, ReadAsync, rights => rights is not null, ct);
    }

    /// <summary>
    /// The list's per-row edit affordances (FR-36): <c>canEdit</c>/<c>canChangeStatus</c> from <see cref="EventEditDecisionAsync"/>
    /// behind the PATCH route's own workforce ceiling, and <c>allowedStatuses</c> (every event status but the current one) when
    /// the caller may edit. The rows shown have already passed the list's own withholding rules (the multi-root rule, THE external
    /// visibility predicate, the invoice chain) — the PATCH's other checks. Unanswered is false: a UI affordance only.
    /// </summary>
    /// <remarks>
    /// Cost (review pass 2, F3): a Dataverse-decided caller costs one row question per event. The roots are decided first, once
    /// each; the row questions then fan out at most <see cref="EventRowProbeConcurrency"/> at a time, each remembered for the
    /// request. Above <see cref="EventEditAffordanceRowLimit"/> rows a Dataverse-decided caller's rows say <c>canEdit</c> false
    /// WITHOUT asking: hiding the affordance is safe, because the PATCH re-checks the edit right on every request — the user can
    /// still edit (from the event itself, whose GET asks). A contact asks Dataverse nothing here and is unaffected.
    /// </remarks>
    private static async Task<IReadOnlyList<ExternalEventDto>> WithEventEditAffordancesAsync(
        IReadOnlyList<ExternalEventDto> rows, CallerPrincipal caller, HttpContext httpContext, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges, ILogger logger, CancellationToken ct)
    {
        if (rows.Count == 0)
            return rows;

        var ceiling = await WorkforceRoleCeilingGate.AdmitsAsync(caller, privileges, WorkforceRoleCeilingGate.UpdateEvent, ct);
        // #3154 review round 2 (#3619): canEdit is decided on the principal the PATCH would hand its handler.
        caller = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(caller, privileges, WorkforceRoleCeilingGate.UpdateEvent, ct);
        if (!ceiling || (caller.DataverseConfirmsWrites && rows.Count > EventEditAffordanceRowLimit))
        {
            if (ceiling)
                logger.LogInformation(
                    "[EXT-EVENT] {Rows} events exceed the {Limit}-row edit-affordance limit: canEdit is false without asking Dataverse.",
                    rows.Count, EventEditAffordanceRowLimit);
            return rows.Select(row => WithAffordances(row, canEdit: false, mayAssign: false)).ToList();
        }

        // R4 task 014c: the Contact Read ceiling behind canReassign, asked ONCE for the request (it is the caller's, not the row's).
        var mayAssign = await AdmitsEventAssignAsync(caller, privileges, ct);
        var readCallerRights = CallerRightsReader(probe, httpContext);
        var parentsOf = rows.Select(row => row.Parents.Select(p => (p.Kind, p.Id)).ToList()).ToList();

        // The roots first, once each and in order (few roots under many rows); the row questions below only read this cache.
        var rootCache = new System.Collections.Concurrent.ConcurrentDictionary<(ExternalDataService.TodoRootKind, Guid), ConfirmedRights>();
        foreach (var (kind, id) in parentsOf.SelectMany(p => p).Distinct())
        {
            if (kind is not (ExternalDataService.TodoRootKind.None or ExternalDataService.TodoRootKind.Ambiguous))
                rootCache[(kind, id)] = await RightsForRootWriteAsync(caller, kind, id, readCallerRights, logger, ct);
        }

        var canEdit = new bool[rows.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, rows.Count),
            new ParallelOptions { MaxDegreeOfParallelism = EventRowProbeConcurrency, CancellationToken = ct },
            async (i, inner) =>
                canEdit[i] = Guid.TryParse(rows[i].SprkEventid, out var eventId)
                    && await EventEditDecisionAsync(caller, eventId, parentsOf[i], readCallerRights, logger, inner, rootCache, httpContext)
                        .ConfigureAwait(false) == EventEditDecision.Allowed).ConfigureAwait(false);

        // #3154 review round 2 (owner decision B): a reassign whose edit right on the row's roots is only the linked contact's also
        // needs the Contact Read ceiling, as that contact would (asked only for an editable row).
        var mayAssignRow = new bool[rows.Count];
        for (var i = 0; i < rows.Count; i++)
            mayAssignRow[i] = mayAssign && canEdit[i]
                && await AdmitsEventReassignAsync(caller, privileges, parentsOf[i], readCallerRights, logger, ct);

        return rows.Select((row, i) => WithAffordances(row, canEdit[i], mayAssignRow[i])).ToList();
    }

    /// <summary>The bound on concurrent event-row questions for the list's <c>canEdit</c> (as <see cref="EventTypeProbeConcurrency"/>).</summary>
    private const int EventRowProbeConcurrency = EventTypeProbeConcurrency;

    /// <summary>
    /// Above this many rows, a Dataverse-decided caller's list rows say <c>canEdit</c> false without asking Dataverse (review
    /// pass 2, F3): one row question per event is bounded here, below the list's own row cap. The PATCH still re-checks.
    /// </summary>
    internal const int EventEditAffordanceRowLimit = 100;

    /// <summary>
    /// R4 task 014c: THE open-work rule of a reassign, on the event's CURRENT status — <see cref="Spaarke.Dataverse.EventStatusCode.IsOpenWork"/>,
    /// with no status being "not open work" (as the internal gate, <c>EventDueAssigneeWrite.ReadStatusAsync</c>). The PATCH and
    /// <c>canReassign</c> both ask it.
    /// </summary>
    private static bool IsReassignable(int? currentStatus) =>
        currentStatus is { } status && Spaarke.Dataverse.EventStatusCode.IsOpenWork(status);

    /// <summary>
    /// R4 task 014c: whether the caller's role may name an assignee — the Contact Read ceiling
    /// (<see cref="WorkforceRoleCeilingGate.AssignEventContact"/>, uac-r2 gate F3). The PATCH reassign and <c>canReassign</c> both ask it.
    /// </summary>
    private static Task<bool> AdmitsEventAssignAsync(CallerPrincipal caller, IDataversePrivilegeChecker privileges, CancellationToken ct) =>
        WorkforceRoleCeilingGate.AdmitsAsync(caller, privileges, WorkforceRoleCeilingGate.AssignEventContact, ct);

    /// <summary>
    /// #3154 review round 2 (owner decision B): the Contact Read ceiling a reassign needs when the edit right it uses on the
    /// event's roots is only the linked WorkforceHome contact's (<see cref="WorkforceRoleCeilingGate.AdmitsLinkedTermAsync"/>
    /// with Write): asked of a systemuser too, as the contact signing in itself would be asked. The PATCH reassign and
    /// <c>canReassign</c> both ask it, after <see cref="AdmitsEventAssignAsync"/>.
    /// </summary>
    /// <remarks>#3154 part 5b: an edit right Dataverse itself grants on a root is not linked-only (<see cref="RightsWithoutLinkedTerm"/>).</remarks>
    private static Task<bool> AdmitsEventReassignAsync(
        CallerPrincipal caller, IDataversePrivilegeChecker privileges,
        IEnumerable<(ExternalDataService.TodoRootKind Kind, Guid Id)> roots,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        ILogger logger, CancellationToken ct) =>
        WorkforceRoleCeilingGate.AdmitsLinkedTermAsync(
            caller, privileges, WorkforceRoleCeilingGate.AssignEventContact, GrantRootsOf(roots),
            Spaarke.Dataverse.AccessRights.Write, RightsWithoutLinkedTerm(caller, readCallerRights, logger), ct);

    /// <summary>
    /// #3154 part 5b (review round 3: "a right Dataverse itself grants is never linked-only"): the reader
    /// <see cref="WorkforceRoleCeilingGate.AdmitsLinkedTermAsync"/> asks for a Dataverse-decided caller — the caller's rights on a
    /// root WITHOUT the linked WorkforceHome contact's term, widened by Dataverse's own answer exactly as the write route widens
    /// them (<see cref="RightsForRootWriteAsync"/>, the same app-only reader; a route that creates a child names its Create
    /// privilege as the route does). An unanswered right adds nothing, so the ceiling is then still asked (fail closed).
    /// </summary>
    private static Func<(ExternalGrantRootType RootType, Guid RootId), CancellationToken, Task<Spaarke.Dataverse.AccessRights>>
        RightsWithoutLinkedTerm(
            CallerPrincipal caller,
            Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
            ILogger logger,
            string? childCreatePrivilege = null,
            Func<string, CancellationToken, Task<bool?>>? readCallerPrivilege = null)
    {
        var own = caller.WithoutLinkedContactOnlyRights();
        return async (root, ct) => RootKindOf(root.RootType) is { } kind
            ? (await RightsForRootWriteAsync(own, kind, root.RootId, readCallerRights, logger, ct,
                childCreatePrivilege, readCallerPrivilege)).Rights
            : Spaarke.Dataverse.AccessRights.None;
    }

    /// <summary>The route root kind of a grant root type (<see cref="GrantRootTypeOf"/> reversed); null for any other value.</summary>
    private static ExternalDataService.TodoRootKind? RootKindOf(ExternalGrantRootType rootType) => rootType switch
    {
        ExternalGrantRootType.Project => ExternalDataService.TodoRootKind.Project,
        ExternalGrantRootType.Matter => ExternalDataService.TodoRootKind.Matter,
        ExternalGrantRootType.WorkAssignment => ExternalDataService.TodoRootKind.WorkAssignment,
        _ => null,
    };

    /// <summary>The grant roots of event parents (the ones a grant can name; others are skipped).</summary>
    private static IEnumerable<(ExternalGrantRootType RootType, Guid RootId)> GrantRootsOf(
        IEnumerable<(ExternalDataService.TodoRootKind Kind, Guid Id)> roots) =>
        roots.Select(r => (Type: GrantRootTypeOf(r.Kind), r.Id))
            .Where(r => r.Type is not null)
            .Select(r => (r.Type!.Value, r.Id))
            .ToList();

    /// <summary>
    /// The DTO with its edit affordances set (and, for the single GET, its regarding record). <c>canReassign</c> (R4 task 014c) is
    /// the PATCH reassign's own predicates: <paramref name="canEdit"/> (the edit right), <paramref name="mayAssign"/>
    /// (<see cref="AdmitsEventAssignAsync"/>, the Contact Read ceiling) and <see cref="IsReassignable"/> on the row's status.
    /// </summary>
    private static ExternalEventDto WithAffordances(ExternalEventDto row, bool canEdit, bool mayAssign, bool withRegarding = false)
    {
        row.CanEdit = canEdit;
        row.CanChangeStatus = canEdit;
        row.CanReassign = canEdit && mayAssign && IsReassignable(row.SprkStatus);
        row.AllowedStatuses = canEdit
            ? Spaarke.Dataverse.EventStatusCode.All.Select(s => s.Value).Where(v => v != row.SprkStatus).ToList()
            : Array.Empty<int>();
        if (withRegarding && row.Parents.Count > 0)
        {
            var first = row.Parents[0];
            row.Regarding = new ExternalEventRegardingDto
            {
                Kind = RootRouteSegment(first.Kind) switch
                {
                    "matters" => "matter",
                    "workassignments" => "workassignment",
                    _ => "project",
                },
                Id = first.Id.ToString(),
                Name = first.Name,
            };
        }

        return row;
    }

    /// <summary>
    /// THE event record check of GET and PATCH <c>/events/{id}</c> (FR-36; uac-r2 Q1 and G5). <see langword="null"/> when the
    /// caller can read the event; otherwise the response to send. The order:
    /// </summary>
    /// <remarks>
    /// <list type="number">
    /// <item>The event's parent lookups (the delete-own row read, <see cref="ExternalDataService.GetDeleteTargetAsync"/>, app-only):
    /// a read that FAILED is the 503; no row is the uniform 404. Nothing else of the row is read before step 2 — the parents can
    /// only come from the row.</item>
    /// <item>Read on EVERY parent through the contact-plane evaluator (<see cref="RightsForDocumentParentAsync"/>, delete-own's
    /// parent part). No parent, an unreadable link or a parent without Read is the SAME uniform 404 as a missing id
    /// (<c>sdap.access.deny.record_unavailable</c>), so an id cannot be probed.</item>
    /// <item>With <paramref name="writeChecks"/> (the PATCH): the live-parent rule, THE external visibility predicate and the
    /// invoice links (the to-do PATCH's checks) — each "hidden" is the uniform 404, each undecided the 503. The GET leaves the
    /// first two to its read (<see cref="ExternalDataService.GetEventByIdAsync"/> withholds by the lists' rules) and applies the
    /// lists' invoice hiding to the row it read (<see cref="HideInvoiceLinkedAsync"/>, review pass 2 F1).</item>
    /// </list>
    /// </remarks>
    private static async Task<IResult?> CheckEventReadableAsync(
        CallerPrincipal caller, Guid id, bool writeChecks, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, ILogger logger, CancellationToken ct, ExternalInvoiceHiding? hideInvoices,
        Action<ExternalDataService.DeleteTarget>? onTarget = null)
    {
        var notFound = Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);

        ExternalDataService.DeleteTarget? target;
        try
        {
            target = await dataService.GetDeleteTargetAsync(ExternalDataService.DeletableKind.Event, id, ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return EventUnavailable();
        }

        if (target is null || target.Parents.Count == 0 || target.HasUnreadableParentLink)
            return notFound;

        foreach (var parent in target.Parents)
        {
            var (rights, fault, _) = await RightsForDocumentParentAsync(
                caller, parent.Kind, parent.Id, dataService, modules, ct, hideInvoices: hideInvoices);
            if (fault is not null)
                return EventUnavailable();
            if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
            {
                logger.LogInformation("[EXT-EVENT] Event {Id} withheld: no Read on its {ParentKind}", id, parent.Kind);
                return notFound;
            }
        }

        onTarget?.Invoke(target);
        if (!writeChecks)
            return null;

        var live = await dataService.CheckLiveParentsAsync(ExternalDataService.DeletableKind.Event, id, caller, ct);
        if (live == ExternalDataService.LiveParentDecision.Unavailable) return EventUnavailable();
        if (live != ExternalDataService.LiveParentDecision.Readable) return notFound;

        var visibility = await dataService.CheckExternalVisibilityAsync(ExternalDataService.DeletableKind.Event, id, caller, ct);
        if (visibility == ExternalDataService.LiveParentDecision.Unavailable) return EventUnavailable();
        if (visibility != ExternalDataService.LiveParentDecision.Readable) return notFound;

        var (linksAllowed, linksFaulted) = await InvoiceLinkWriteDecisionAsync(
            caller, target.InvoiceLinks, hideInvoices, logger, "event-update", ct);
        if (!linksAllowed)
            return linksFaulted ? EventUnavailable() : notFound;

        return null;
    }

    private static IReadOnlyList<(ExternalDataService.TodoRootKind Kind, Guid Id)> RootsOf(ExternalDataService.DeleteTarget target) =>
        target.Parents.Select(p => (RootKindOf(p.Kind), p.Id)).ToList();

    /// <summary>
    /// GET /api/v1/external/events/{id} (R4 task 014b, FR-36, owner Q-7): one event, the list DTO plus its regarding record, when
    /// the caller can read EVERY record it is filed under (<see cref="CheckEventReadableAsync"/>); otherwise — and when it does
    /// not exist — the uniform 404. <c>canEdit</c> is the PATCH's own decision (<see cref="EventEditDecisionAsync"/>).
    /// </summary>
    /// <remarks>
    /// <para>Every parent also passes the events list's own workforce ceiling (<see cref="ReadEventsCeiling"/>: Read on the parent's
    /// table and on <c>sprk_event</c>), because the response names the parent in <c>regarding</c> (uac-r2 gate F1): a refusal is
    /// the uniform 404, an unreadable role the 503. The row served must be filed under exactly the parents checked (F2).</para>
    /// <para><b>Deliberate asymmetry</b> (uac-r2 K6): readability here is the PARENT rule (owner decision Q-7), so a systemuser
    /// whom Dataverse gives no Read on the event ROW still gets this 200, with <c>canEdit</c> false, while its PATCH is the
    /// uniform 404 (uac-r2 Q1, <see cref="EventEditDecision.NotReadable"/>). Not a defect; do not "fix" one to match the other
    /// without both decisions changing.</para>
    /// </remarks>
    private static async Task<IResult> GetEvent(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        ExternalDataService.DeleteTarget? target = null;
        if (await CheckEventReadableAsync(callerContext, id, writeChecks: false, httpContext, dataService, modules, logger, ct,
                hideInvoices, t => target = t) is { } refusal)
            return refusal;

        // uac-r2 gate F1: each parent's table under the lists' ceiling, as the parent's own events list asks it.
        var roots = RootsOf(target!);
        var ceiling = await WorkforceRoleCeilingGate.CeilingForAsync(callerContext, privileges, ct);
        if (ceiling is { IsAvailable: false })
            return EventUnavailable();
        foreach (var (kind, rootId) in roots)
        {
            if (!await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, ReadEventsCeiling(kind), ct))
            {
                logger.LogInformation("[EXT-EVENT] Event {Id} withheld: the workforce role does not read its {ParentKind}", id, kind);
                return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
            }

            // #3154 part 5a: AdmitsAsync always admits a systemuser, and the route binds the linked WorkforceHome contact's term to
            // Event Read only. A parent read ONLY through that contact's grants stays readable only where the role lets that
            // contact read the parent's events list (ReadEventsCeiling), as the contact signing in itself gets the 404 above.
            var bound = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(callerContext, privileges, ReadEventsCeiling(kind), ct);
            if (!RightsForRoot(bound, kind, rootId).HasFlag(Spaarke.Dataverse.AccessRights.Read))
            {
                logger.LogInformation(
                    "[EXT-EVENT] Event {Id} withheld: its {ParentKind} is read only through the linked contact, whose role does not read it",
                    id, kind);
                return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
            }
        }

        var read = await dataService.GetEventByIdAsync(id, callerContext, ct);
        if (read.Truncated)
            return EventUnavailable();

        // Review pass 2 (F1): the list's invoice hiding, the SAME call (HideInvoiceLinkedAsync — the read only reads the links):
        // an event linked to an invoice the caller may not see is the uniform 404; a decision that could not be made, the 503.
        var shown = await HideInvoiceLinkedAsync(read, callerContext, hideInvoices, logger, "event", ct);
        if (shown.Value.Count == 0)
            return shown.Truncated
                ? EventUnavailable()
                : Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        // uac-r2 gate F2: the parents were checked from one read and the row is served from another; a row re-filed in between
        // would name a parent nobody checked in `regarding`. Served only when it is filed under exactly the parents checked.
        var served = shown.Value[0];
        if (!roots.ToHashSet().SetEquals(served.Parents.Select(p => (p.Kind, p.Id))))
        {
            logger.LogInformation("[EXT-EVENT] Event {Id} withheld: its parents changed between the check and the read", id);
            return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }

        // #3154 review round 2 (#3619): each affordance is decided on the principal its write route would hand its handler, so a
        // right only the linked WorkforceHome contact's grants give is not offered where the role does not let that contact use it.
        var editPrincipal = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(
            callerContext, privileges, WorkforceRoleCeilingGate.UpdateEvent, ct);
        var canEdit = await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, WorkforceRoleCeilingGate.UpdateEvent, ct)
            && await EventEditDecisionAsync(editPrincipal, id, roots, CallerRightsReader(probe, httpContext), logger, ct,
                httpContext: httpContext) == EventEditDecision.Allowed;
        var mayAssign = canEdit && await AdmitsEventAssignAsync(callerContext, privileges, ct)
                        && await AdmitsEventReassignAsync(
                            editPrincipal, privileges, roots, CallerRightsReader(probe, httpContext), logger, ct);
        var affordances = WithAffordances(served, canEdit, mayAssign, withRegarding: true);
        // R4 review F1: the delete route's answer (the lists' canDelete; Read on every parent was just proved above — and, #3154
        // review round 2, is proved again on the principal the delete route would hand its handler).
        // #3433, D-58 (#3744): and the route's own row decision (DeleteOwnRowDecisionAsync — the creator stamp, Read on every parent
        // through the route's parent read, and for a Dataverse-decided caller Dataverse's Delete on this event, through the edit
        // decision's remembered row question), for the principal the delete route would hand its handler; unanswered is false. An
        // event the caller did not create (the stamps this GET already read) is false without asking anything, as on the lists.
        // Review F1: when that principal is narrower than the caller's (#3154), the event must also pass, for it, the hiding rules
        // this GET applied for the caller (the route's steps 3 and 4), decided over what this GET already read.
        var deletePrincipal = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(
            callerContext, privileges, WorkforceRoleCeilingGate.DeleteEvent, ct);
        affordances.CanDelete = ExternalDataService.IsCreatedByCaller(target!, deletePrincipal)
                                && await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, WorkforceRoleCeilingGate.DeleteEvent, ct)
                                && await DataverseAdmitsDeleteAsync(callerContext, CallerPrivilegeReader(probe, httpContext), DeleteEventPrivilege, logger, ct)
                                && (ReferenceEquals(deletePrincipal, callerContext)
                                    || (await ListedForAsync(deletePrincipal, new[] { (served.RuleRoots, served.InvoiceLinks) },
                                        dataService, hideInvoices, logger, "event-delete-affordance", ct))[0])
                                && OffersDelete((await DeleteOwnRowDecisionAsync(
                                    deletePrincipal, ExternalDataService.DeletableKind.Event, id, target!,
                                    RouteParentReader(deletePrincipal, dataService, modules, hideInvoices),
                                    EventRowRightsReader(deletePrincipal, probe, httpContext, logger), logger, ct)).Outcome);
        return Results.Ok(affordances);
    }

    /// <summary>
    /// PATCH /api/v1/external/events/{id} (R4 task 014b, FR-36; owner S-3/S-4; uac-r2 Q1–Q4 and the conditions of 2026-11-16).
    /// </summary>
    /// <remarks>
    /// <para><b>Order.</b> (1) The body's shape, with no I/O: the type is immutable (400 <c>type_immutable</c>); an empty
    /// assignee id is 400 <c>assignee_not_allowed</c> (the internal shape rule); then name, priority, description, status and
    /// date. (2) The record check (<see cref="CheckEventReadableAsync"/>) — can't read is the uniform 404. (3) The edit right
    /// (<see cref="EventEditDecisionAsync"/>): unknown 503, read-not-edit 403 <c>event_update</c>. (4) Only then any app-only read
    /// of the event's own fields (the due-date rule; the reassign rules, below) and (5) the write,
    /// <see cref="ExternalDataService.UpdateEventAsync"/>, of ONLY the allow-listed columns
    /// (<see cref="BuildEventUpdateWithReassign"/>).</para>
    /// <para>Any status may be set; its <c>statecode</c> is written with it (<see cref="Spaarke.Dataverse.EventStatusCode.GetStateCode"/>).</para>
    /// <para><b>#3933 (ADR-002, one owner per invariant).</b> The status triple and the due date are built by their one owner,
    /// <see cref="Spaarke.Dataverse.EventStateColumns"/>. A due date brings the reschedule stamps (rescheduled-by = the caller's
    /// contact, left out when there is none). A move to Completed from another status brings the completion date
    /// (<see cref="Sprk.Bff.Api.Services.Events.EventsCapability.CompletionDateForCallerAsync"/>) and, after the write, the Completed
    /// event log (<see cref="Sprk.Bff.Api.Services.Events.EventsCapability.LogCompletionAsync"/>), as the complete core does. Whether it
    /// is a transition is judged on the CURRENT status, read in (4): the full read when a reassign or due-date rule needs it, else
    /// <see cref="ExternalDataService.GetEventStatusAsync"/> (the status column alone).</para>
    /// <para><b>Reassign</b> (R4 task 014c, owner option (a) "match internal reassign"; uac-r2 conditions). A non-null
    /// <c>assignedToContactId</c>, after (3): (a) the role's Contact Read ceiling (<see cref="WorkforceRoleCeilingGate.AssignEventContact"/>)
    /// before any assignable set is asked — refused is 403 <c>event_assign</c>; (b) open work only, judged on the event's CURRENT
    /// status read app-only (the internal gate reads the row before its write and has no status in its request) — otherwise 400
    /// <c>reassign_not_open</c>; (c) the contact in EVERY parent's Known assignable set (<see cref="AssigneeDecisionAsync"/>) — an
    /// Unknown set is the 503, outside any set the 400 <c>assignee_not_allowed</c>. The columns are the internal reassign's
    /// (<see cref="Sprk.Bff.Api.Api.Events.EventDueAssigneeWrite.AddReassignColumns"/>), reassigned-by = the caller's contact
    /// (a systemuser's linked contact; none → left out, as internally; one that could not be READ → the 503, review K4). The list's
    /// and GET's <c>canReassign</c> ask the same predicates (<see cref="AdmitsEventAssignAsync"/>, <see cref="IsReassignable"/>).
    /// As internally, null is "no reassign" and naming the
    /// current assignee again is still a reassign.</para>
    /// </remarks>
    private static async Task<IResult> UpdateEvent(
        Guid id, UpdateExternalEventRequest request, HttpContext httpContext, ExternalDataService dataService,
        ExternalModuleRegistry modules, CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        RecordContactAccessService contactAccess,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger,
        [Microsoft.AspNetCore.Mvc.FromServices] Spaarke.Dataverse.IEventDataverseService events,
        [Microsoft.AspNetCore.Mvc.FromServices] IRecordOwnershipResolver ownership,
        [Microsoft.AspNetCore.Mvc.FromServices] Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver callerResolver,
        [Microsoft.AspNetCore.Mvc.FromServices] Spaarke.Dataverse.IGenericEntityService entities,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // (1) Shape, no I/O.
        if (request.EventTypeIdSent)
            return EventBadRequest("The event type cannot be changed.", ExternalDataService.EventTypeImmutableErrorCode);
        // R4 task 014c: the internal shape rule (EventDueAssigneeWrite.ShapeProblem) — an assignee must be a contact id.
        if (request.AssignedToContactId is { } emptyAssignee && emptyAssignee == Guid.Empty)
            return EventBadRequest("This person cannot be assigned here.", ExternalDataService.EventAssigneeNotAllowedErrorCode);
        if (request.NameSent && string.IsNullOrWhiteSpace(request.SprkName))
            return EventBadRequest("sprk_name cannot be empty.", ExternalDataService.EventNameRequiredErrorCode);
        if (request.NameSent && request.SprkName is { Length: > ExternalDataService.EventNameMaxLength })
            return EventNameTooLong();
        if (request.PrioritySent && (request.SprkPriority is not { } p || !ExternalDataService.EventPriorities.Contains(p)))
            return EventBadRequest("sprk_priority must be Low, Normal, High or Urgent.", ExternalDataService.EventPriorityInvalidErrorCode);
        if (request.DescriptionSent && request.SprkDescription is { Length: > ExternalDataService.EventDescriptionMaxLength })
            return EventBadRequest("sprk_description is longer than 2,000 characters.", ExternalDataService.EventDescriptionTooLongErrorCode);
        if (request.StatusSent && (request.SprkStatus is not { } s || !Spaarke.Dataverse.EventStatusCode.IsDefined(s)))
            return EventBadRequest("sprk_status must be an event status.", ExternalDataService.EventStatusInvalidErrorCode);
        if (request.DueDateSent && DueDateProblem(request.SprkDuedate) is { } badDueDate)
            return badDueDate;

        var reassignTo = request.AssignedToContactId;
        var payload = BuildEventUpdateWithReassign(request, callerContext.ContactId,
            (httpContext.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow());
        if (payload.Count == 0)
            return EventBadRequest("Nothing to change.", EventUpdateEmptyErrorCode);

        // (2) Can the caller read it? (G5: before any read of the event's own fields and before any write.)
        ExternalDataService.DeleteTarget? target = null;
        if (await CheckEventReadableAsync(callerContext, id, writeChecks: true, httpContext, dataService, modules, logger, ct,
                hideInvoices, t => target = t) is { } refusal)
            return refusal;

        // (3) May the caller edit it? Re-checked on every request (uac-r2 Q1).
        switch (await EventEditDecisionAsync(callerContext, id, RootsOf(target!), CallerRightsReader(probe, httpContext), logger, ct,
                    httpContext: httpContext))
        {
            case EventEditDecision.Unavailable:
                return EventUnavailable();
            case EventEditDecision.NotReadable:
                // Review pass 2 (F4; uac-r2 Q1): Dataverse says the systemuser cannot read the row — can't read is the uniform 404.
                logger.LogInformation("[EXT-EVENT] Update of event {Id} withheld: Dataverse gives the caller no Read on the row", id);
                return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
            case EventEditDecision.Denied:
                logger.LogInformation("[EXT-EVENT] Update of event {Id} refused: the caller can read it but not edit it", id);
                return DenyEventUpdate();
        }

        // R4 task 014c review (K4): reassigned-by is the caller's contact. A linked contact that could not be READ is unknown, not
        // absent (CallerPrincipal.ContactUnreadable): writing without sprk_ReassignedBy would lose the audit column for good on a
        // transient fault, so it is the retry-able 503 and nothing is written. A systemuser with NO linked contact keeps the internal
        // behaviour (the column is left out). Only the reassign path; the internal route is unchanged.
        if (reassignTo is not null && callerContext.ContactUnreadable)
        {
            logger.LogWarning("[EXT-EVENT] Reassign of event {Id} withheld: the caller's linked contact could not be read. TraceId={TraceId}",
                id, httpContext.TraceIdentifier);
            return EventUnavailable();
        }

        // R4 task 014c (a): naming an assignee asks the assignable set, which is contact data: the role must read contacts, checked
        // BEFORE any set is asked (uac-r2 gate F3, as the create does). The edit right above already ran (G5).
        if (reassignTo is not null
            && (!await AdmitsEventAssignAsync(callerContext, privileges, ct)
                || !await AdmitsEventReassignAsync(callerContext, privileges, RootsOf(target!),
                    CallerRightsReader(probe, httpContext), logger, ct)))
            return DenyEventAssign(RootsOf(target!)[0].Kind);

        // (4) The app-only read of the event's own fields, once, only when a rule needs it — after the right check (G5).
        // #3933: a move to Completed needs the CURRENT status too, so the completion (its date and event log, the complete core's
        // side effects) is recorded only on the transition, never re-dated on an event that is already Completed. When no other
        // rule needs the full read, that is ONE read of the status column alone (GetEventStatusAsync): it applies none of the
        // lists' rules, so the PATCH answers as it did before #3933 (a missing row is the 404 the write would give; only a read
        // that fails is the 503, and then nothing is written).
        var clearsDueDate = request.DueDateSent && request.SprkDuedate is null;
        var setsCompleted = request.StatusSent && request.SprkStatus == Spaarke.Dataverse.EventStatusCode.Completed;
        int? previousStatus = null;
        if (setsCompleted && !clearsDueDate && reassignTo is null)
        {
            try
            {
                if (await dataService.GetEventStatusAsync(id, ct) is not { } status)
                    return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
                previousStatus = status.Status;
            }
            catch (ExternalDataService.DataverseUnavailableException)
            {
                return EventUnavailable();
            }
        }
        else if (clearsDueDate || reassignTo is not null)
        {
            try
            {
                var current = await dataService.GetEventByIdAsync(id, callerContext, ct);
                if (current.Truncated)
                    return EventUnavailable();
                if (current.Value.Count == 0)
                    return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
                previousStatus = current.Value[0].SprkStatus;

                // R4 task 014c (b): only open work is reassigned, judged on the CURRENT status (the internal gate,
                // EventDueAssigneeWrite.ReadStatusAsync, reads the row's status before its write); a status in the same PATCH does
                // not make a closed event reassignable. An unreadable status is not open work, as internally.
                if (reassignTo is not null && !IsReassignable(current.Value[0].SprkStatus))
                    return EventBadRequest(
                        "Only an event that is open work (Draft, Open, On Hold or Reassigned) can be reassigned.",
                        ExternalDataService.EventReassignNotOpenErrorCode);

                // Clearing the due date of a type that requires one (owner Q-1, uac-r2 Q3: the event's own type, active or not).
                if (clearsDueDate && Guid.TryParse(current.Value[0].EventTypeId, out var typeId))
                {
                    var types = await dataService.GetEventTypesAsync(ct);
                    if (types.Any(t => t.Id == typeId && t.RequiresDueDate))
                        return EventBadRequest("This event type requires a due date.", ExternalDataService.EventDueDateRequiredErrorCode);
                }
            }
            catch (ExternalDataService.DataverseUnavailableException)
            {
                return EventUnavailable();
            }
        }

        // R4 task 014c (c): the assignee must have effective access to EVERY parent the event is filed under (uac-r2 condition 2):
        // each parent's Known set (RecordContactAccessService). ANY Unknown is the 503 (a parent whose set lacks the contact does
        // not stop the loop, so the answer does not depend on the parents' order); otherwise outside any set is the 400 — never a write.
        if (reassignTo is { } assignee)
        {
            var inEverySet = true;
            foreach (var (kind, parentId) in RootsOf(target!))
            {
                if (GrantRootTypeOf(kind) is not { } rootType)
                {
                    inEverySet = false;
                    continue;
                }

                switch (await contactAccess.GetContactsWithAccessAsync(rootType, parentId, ct))
                {
                    case RecordContactAccess.Known known:
                        inEverySet &= known.Contacts.Any(c => c.ContactId == assignee);
                        break;
                    default:
                        logger.LogWarning("[EXT-EVENT] Reassign of event {Id} withheld: the people with access to a {RootKind} " +
                            "could not be decided. TraceId={TraceId}", id, kind, httpContext.TraceIdentifier);
                        return AssigneesUnavailable();
                }
            }

            if (!inEverySet)
                return EventBadRequest("This person cannot be assigned here.", ExternalDataService.EventAssigneeNotAllowedErrorCode);
        }

        // #3933 (ADR-002): a move to Completed carries the completion date, as the complete core's does: the caller's local date,
        // the UTC date when it cannot be resolved (it never fails). Only on the transition.
        var completes = setsCompleted && previousStatus != Spaarke.Dataverse.EventStatusCode.Completed;
        if (completes)
        {
            // rules-engine task 405b (#4428, uac-r2 ruling 2026-12-22): a renewal due or grace Task, and an engine Task whose type records an Action when it is
            // completed, is completed on the closure route only. After the read and edit checks above, before the write.
            if (await Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.RefuseCompletionAsync(
                    entities, httpContext.RequestServices?.GetService<Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>>(),
                    httpContext.RequestServices?.GetService<Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce>(), id, logger, ct) is { } renewalRefusal)
            {
                // Task 405d: a notice on a right is refused the same way, without the word renewal. #4428: so is any other Task, and its words name no screen,
                // because this caller may not have one that closes it.
                var another = Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.IsAnotherTask(renewalRefusal.RefusalCode, renewalRefusal.Reason);
                var task = another || renewalRefusal.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteNoticeCode ? "task" : "renewal task";
                return renewalRefusal.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.CheckUnavailableCode
                    ? EventUnavailable()
                    : Results.Problem(
                        statusCode: StatusCodes.Status409Conflict,
                        title: Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerRefusedTitle(renewalRefusal.RefusalCode, renewalRefusal.Reason),
                        detail: Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.ActionIsGone(renewalRefusal)
                            ? $"This {task} no longer names the Action it came from (deleted or removed). It can't be closed any more; someone who may delete records can delete it."
                            : Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.HasNoTaskType(renewalRefusal)
                                ? "This task has no task type, so it can't be completed."
                                : another
                                    ? "This task can't be completed here. Ask the team you work with to close it for you."
                                    : $"This {task} cannot be completed here. It is completed inside Spaarke, in the docket task list, with Close.",
                        extensions: new Dictionary<string, object?> { ["errorCode"] = renewalRefusal.RefusalCode });
            }

            var completedDate = await Sprk.Bff.Api.Services.Events.EventsCapability.CompletionDateForCallerAsync(
                httpContext, callerResolver, entities, logger, ct);
            Spaarke.Dataverse.EventStateColumns.AddStatus(payload, Spaarke.Dataverse.EventStatusCode.Completed, completedDate);
        }

        // (5) The write: only the allow-listed columns the body sent.
        try
        {
            if (!await dataService.UpdateEventAsync(id, payload, ct))
                return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.UniformRecordNotFound(httpContext);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return EventUnavailable();
        }

        // #3933: the completion's event log after the write committed, as the complete core writes it (best effort, never a failure).
        if (completes)
            await Sprk.Bff.Api.Services.Events.EventsCapability.LogCompletionAsync(events, ownership, id,
                previousStatus is { } previous ? Spaarke.Dataverse.EventStatusCode.GetDisplayName(previous) : "Unknown",
                logger, httpContext, ct);

        return Results.NoContent();
    }

    /// <summary>
    /// The complete PATCH body of an external event edit (R4 task 014c): with a non-null <c>assignedToContactId</c>, the internal
    /// reassign's columns FIRST (<see cref="Sprk.Bff.Api.Api.Events.EventDueAssigneeWrite.AddReassignColumns"/> — the same code
    /// the internal route's <c>BuildPatchJson</c> runs, reassigned-by = <paramref name="callerContactId"/>, left out when it is
    /// empty), THEN <see cref="ExternalDataService.BuildEventUpdatePayload"/>'s fields, so an explicit <c>sprk_status</c> in the
    /// same PATCH overwrites Reassigned and brings its paired <c>statecode</c> (owner: the explicit status wins). Pure; every key is
    /// in <see cref="ExternalDataService.EventUpdateColumns"/>. A null assignee adds nothing (internally null is "no reassign").
    /// </summary>
    internal static Dictionary<string, object?> BuildEventUpdateWithReassign(
        UpdateExternalEventRequest request, Guid callerContactId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (request.AssignedToContactId is { } assignee)
        {
            if (assignee == Guid.Empty)
                throw new ArgumentOutOfRangeException(nameof(request), "The assignee must be a contact id.");
            Sprk.Bff.Api.Api.Events.EventDueAssigneeWrite.AddReassignColumns(body, assignee, callerContactId, now);
        }

        // #3933: a due date is stamped rescheduled by the caller's contact (left out when there is none), as the internal reschedule.
        foreach (var (column, value) in ExternalDataService.BuildEventUpdatePayload(request, now, callerContactId))
            body[column] = value;
        return body;
    }

    /// <summary>
    /// GET /api/v1/external/{root}/{id}/assignable-people (R4 task 014b, owner Q-5, uac-r2 Q4): the people an event on this record
    /// may be assigned to — <see cref="RecordContactAccessService"/>'s Known set, names only; the ONLY external route that returns
    /// contact ids for assigning. Gate: Read on the record (else <see cref="DenyRoot"/>), then the event create right
    /// (<see cref="CreateEventCeiling"/> + Create, as <see cref="CreateEventForRoot"/>) or the edit right (the PATCH's ceiling +
    /// Write on the record); neither is 403 <c>event_assign</c>. A right missing only because Dataverse gave no answer, and an
    /// Unknown set, are the 503 — never <c>[]</c>.
    /// </summary>
    private static async Task<IResult> ListAssignablePeopleForRoot(
        ExternalDataService.TodoRootKind rootKind, Guid id, HttpContext httpContext, CallerRecordAccessProbe probe,
        IDataversePrivilegeChecker privileges, RecordContactAccessService contactAccess, ILogger logger, CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        if (GrantRootTypeOf(rootKind) is not { } rootType
            || !RightsForRoot(callerContext, rootKind, id).HasFlag(Spaarke.Dataverse.AccessRights.Read))
            return DenyRoot(rootKind);

        // #3154 review round 2 (#3619): the create right and the edit right are each decided on the principal the create route and
        // the PATCH would hand their handlers, so a right only the linked WorkforceHome contact's grants give opens this set only
        // where the role lets that contact create or edit an event (the same principal, and one read, unless that term is bound).
        Task<ConfirmedRights> RightsOnAsync(CallerPrincipal principal) =>
            RightsForRootWriteAsync(
                principal, rootKind, id, CallerRightsReader(probe, httpContext), logger, ct,
                Sprk.Bff.Api.Api.Events.EventEndpoints.CreateEventPrivilege, CallerPrivilegeReader(probe, httpContext));

        var createPrincipal = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(callerContext, privileges, CreateEventCeiling(rootKind), ct);
        var editPrincipal = await WorkforceRoleCeilingGate.PrincipalForRouteAsync(callerContext, privileges, WorkforceRoleCeilingGate.UpdateEvent, ct);
        var createRights = await RightsOnAsync(createPrincipal);
        var editRights = ReferenceEquals(editPrincipal, createPrincipal) ? createRights : await RightsOnAsync(editPrincipal);
        var mayCreate = createRights.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Create)
            && await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, CreateEventCeiling(rootKind), ct);
        var mayEdit = editRights.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Write)
            && await WorkforceRoleCeilingGate.AdmitsAsync(callerContext, privileges, WorkforceRoleCeilingGate.UpdateEvent, ct);
        if (!mayCreate && !mayEdit)
        {
            if (createRights.IsUnavailableFor(Spaarke.Dataverse.AccessRights.Create) || editRights.IsUnavailableFor(Spaarke.Dataverse.AccessRights.Write))
                return DataverseRightsUnavailable();
            return DenyEventAssign(rootKind);
        }

        switch (await contactAccess.GetContactsWithAccessAsync(rootType, id, ct))
        {
            case RecordContactAccess.Known known:
                return Results.Ok(new ExternalCollectionResponse<ExternalAssignablePersonDto>
                {
                    Value = known.Contacts
                        .Select(c => new ExternalAssignablePersonDto
                        {
                            ContactId = c.ContactId.ToString(),
                            Name = c.Name,
                            IsMe = callerContext.ContactId is { } me && me == c.ContactId,
                        })
                        .ToList(),
                });
            default:
                logger.LogWarning("[EXT-EVENT] The people with access to a {RootKind} could not be decided. TraceId={TraceId}",
                    rootKind, httpContext.TraceIdentifier);
                return AssigneesUnavailable();
        }
    }

    private static Task<IResult> GetProjectAssignablePeople(
        Guid id, HttpContext httpContext, CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        RecordContactAccessService contactAccess, ILogger<Program> logger, CancellationToken ct) =>
        ListAssignablePeopleForRoot(ExternalDataService.TodoRootKind.Project, id, httpContext, probe, privileges, contactAccess, logger, ct);

    private static Task<IResult> GetMatterAssignablePeople(
        Guid id, HttpContext httpContext, CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        RecordContactAccessService contactAccess, ILogger<Program> logger, CancellationToken ct) =>
        ListAssignablePeopleForRoot(ExternalDataService.TodoRootKind.Matter, id, httpContext, probe, privileges, contactAccess, logger, ct);

    private static Task<IResult> GetWorkAssignmentAssignablePeople(
        Guid id, HttpContext httpContext, CallerRecordAccessProbe probe, IDataversePrivilegeChecker privileges,
        RecordContactAccessService contactAccess, ILogger<Program> logger, CancellationToken ct) =>
        ListAssignablePeopleForRoot(ExternalDataService.TodoRootKind.WorkAssignment, id, httpContext, probe, privileges,
            contactAccess, logger, ct);

    /// <summary>The route segment of a root kind, as the event and to-do routes are mapped (<c>projects</c>,
    /// <c>matters</c>, <c>workassignments</c>).</summary>
    private static string RootRouteSegment(ExternalDataService.TodoRootKind rootKind) => rootKind switch
    {
        ExternalDataService.TodoRootKind.Matter => "matters",
        ExternalDataService.TodoRootKind.WorkAssignment => "workassignments",
        _ => "projects",
    };

    private static async Task<IResult> GetContacts(
        Guid id,
        HttpContext httpContext,
        ExternalDataService dataService,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        if (!HoldsReadOnProject(callerContext, id))
            return Results.Problem(statusCode: 403, title: "Forbidden",
                detail: "You do not have access to this project");

        return Results.Ok(await dataService.GetContactsAsync(id, ct));
    }

    private static async Task<IResult> GetOrganizations(
        Guid id,
        HttpContext httpContext,
        ExternalDataService dataService,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        if (!HoldsReadOnProject(callerContext, id))
            return Results.Problem(statusCode: 403, title: "Forbidden",
                detail: "You do not have access to this project");

        return Results.Ok(await dataService.GetOrganizationsAsync(id, ct));
    }

    private static async Task<IResult> UpdateTodo(
        Guid id,
        UpdateExternalTodoRequest request,
        HttpContext httpContext,
        ExternalDataService dataService,
        CallerRecordAccessProbe probe,
        ILogger<Program> logger,
        CancellationToken ct,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices = null)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // FR-08 / finding A-7 (task 009, 2026-08-24) — scope the write BEFORE mutating.
        //
        // This handler previously applied the PATCH with no record-scope check at all: any caller
        // who resolved to a CallerPrincipal could modify ANY to-do by GUID. The old comment
        // justified it as "low blast radius (only the authenticated user's linked data)" — which
        // was wrong: the route takes an arbitrary to-do id, not one derived from the caller.
        //
        // ADR-003 fail closed: an unreadable to-do, a to-do with no resolvable root, an ambiguous
        // root, and a root outside the caller's accessible set ALL deny. The PATCH is never applied
        // on a failed or ambiguous read. GetTodoRootAsync cannot distinguish "absent" from
        // "unreadable" (see its remarks) — both land in the deny paths below, which is the point.
        var (rootKind, rootId, todoName) = await dataService.GetTodoRootAsync(id, ct);

        // Fix round 3: a to-do that is not there gets the same response, body included, as one the caller may not change.
        if (todoName is null)
            return DenyTodoWrite();

        // Scope on whichever of the three A-9 root sets the to-do is parented to. Owner decision
        // 2026-08-24: matter and work assignment get the same functionality as project.
        //
        // ✅ THE ASYMMETRY IS GONE (unified-access-control-r2 task 033 / FR-19 / register A-8).
        //
        // This block used to carry a long comment explaining that matter and work-assignment access
        // were "bare id sets with no level anywhere in the pipeline", so for those two root types
        // MEMBERSHIP IMPLIED WRITE — a caller who would have been ViewOnly on a project could edit
        // matter-parented to-dos. That was an accurate description of the code, and it was load-bearing
        // in the wrong direction: it read as a settled design decision, so the next reader honoured it
        // instead of fixing it (FAILURE-MODES AP-12).
        //
        // Tasks 032 + 033 removed the premise. Grant rows always carried sprk_accesslevel for all three
        // root types; the level was simply dropped at partitioning. CallerPrincipal now carries
        // (recordId -> AccessRights) for projects, matters AND work assignments, so all three are gated
        // identically below. There is no root type left for which membership implies write.
        //
        // Task 029 hoisted this switch to RightsForRoot and now shares it with the list and create
        // handlers, so all three verbs resolve a root's rights through ONE expression. None (absent
        // parent, or one of the eleven non-scopeable regarding types) and Ambiguous (more than one
        // root lookup populated) both return None there, so they deny with the same response as an
        // out-of-scope root and the caller cannot infer WHY.
        var rights = RightsForRoot(callerContext, rootKind, rootId ?? Guid.Empty);

        // Task 036 (FR-20): for a caller whose access Dataverse decided, the write is confirmed against Dataverse on the
        // TARGET record — this to-do (Write on it), not its root. The root's Read (above) is still the scope check, so a
        // to-do under a root outside the set, or vetoed, asks Dataverse nothing.
        var confirmed = await WithDataverseRightsAsync(
            callerContext, rights,
            ExternalDataService.GetDeletableBinding(ExternalDataService.DeletableKind.Todo).EntitySet, id,
            CallerRightsReader(probe, httpContext), logger, ct);

        // Fix round 4 (F1): Write missing only because Dataverse gave no answer is the to-do PATCH's own retry-able 503
        // (nothing was changed), not a denial. Only an in-scope caller (Read on the root) ever asks Dataverse, so the 503
        // says nothing about a to-do outside the caller's set.
        if (confirmed.IsUnavailableFor(Spaarke.Dataverse.AccessRights.Write))
            return TodoWriteUnavailable();

        // Out-of-scope and insufficient-rights are ONE check: every accessor above returns None for a
        // record the caller cannot reach, so an absent record can never satisfy Write. Keeping them as
        // one expression means a future root type cannot be added to the scope branch while being
        // forgotten in the rights branch.
        if (!confirmed.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Write))
            return DenyTodoWrite();

        // Task 187 (owner round 99, D-123; #1857): the to-do's root is its STAMP, a copy. A to-do whose live parent (the
        // communication, document, event, invoice ... it is filed under) sits under a SECURE root the caller cannot read is
        // behind that root's wall, so it is refused with the same response, and nothing is written. A read that could not
        // decide refuses too (fail closed), as a 503: a transient failure is not "no access" (fix round 1, R4).
        switch (await dataService.CheckLiveParentsAsync(ExternalDataService.DeletableKind.Todo, id, callerContext, ct))
        {
            case ExternalDataService.LiveParentDecision.Readable:
                break;
            case ExternalDataService.LiveParentDecision.Unavailable:
                return TodoWriteUnavailable();
            default:
                return DenyTodoWrite();
        }

        // uac-r2 task 191h fix round 1 (F1): the same rule for THE external visibility predicate. A to-do the external lists hide
        // (about an internal-only communication, under a Restricted root, Undecided) is refused with the same response; a decision
        // that could not be made is the 503. An internal systemuser is not asked.
        switch (await dataService.CheckExternalVisibilityAsync(ExternalDataService.DeletableKind.Todo, id, callerContext, ct))
        {
            case ExternalDataService.LiveParentDecision.Readable:
                break;
            case ExternalDataService.LiveParentDecision.Unavailable:
                return TodoWriteUnavailable();
            default:
                return DenyTodoWrite();
        }

        // ebilling-r1 task 130-0 fix round 2 (F1): a caller cannot change what it cannot see. A to-do that links to an invoice the caller
        // may not see (any invoice link column, InvoiceLinks) is refused with the same response, and nothing is written; a decision that
        // could not be made is the 503. Asked only after the rights and live-parent checks, so neither answer is an existence oracle. The
        // links are read by the delete-own row read (the one app-only by-id read of a to-do with a fault contract).
        ExternalDataService.DeleteTarget? linkRead;
        try
        {
            linkRead = await dataService.GetDeleteTargetAsync(ExternalDataService.DeletableKind.Todo, id, ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return TodoWriteUnavailable();
        }

        var (linksAllowed, linksFaulted) = await InvoiceLinkWriteDecisionAsync(
            callerContext, linkRead?.InvoiceLinks, hideInvoices, logger, "todo-update", ct);
        if (!linksAllowed)
            return linksFaulted ? TodoWriteUnavailable() : DenyTodoWrite();

        if (DueDateProblem(request.SprkDuedate) is { } badDueDate)
            return badDueDate;

        // Task 106: only a to-do status reason (its state is written with it — ExternalDataService.TodoStateCodeFor).
        if (request.Statuscode is { } status && ExternalDataService.TodoStateCodeFor(status) is null)
            return Results.Problem(statusCode: 400, title: "Bad Request",
                detail: "statuscode must be Open (1), In Progress (659490001), Completed (2) or Dismissed (659490002).");

        await dataService.UpdateTodoAsync(id, request, ct);
        return Results.NoContent();
    }

    /// <summary>The reason code when a to-do PATCH could not be checked right now (nothing was written): a live-parent read
    /// that could not decide (task 187), or Dataverse giving no answer for the caller's Write (task 036 fix round 4, F1).</summary>
    internal const string TodoWriteUnavailableReasonCode = "sdap.access.todo_write_unavailable";

    /// <summary>The ONE refusal of a to-do PATCH: out of scope, too few rights, or (task 187) behind a live parent's secure root.</summary>
    private static IResult DenyTodoWrite() =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: "You do not have access to this to-do",
            extensions: new Dictionary<string, object?>
            {
                ["reasonCode"] = "sdap.access.deny.insufficient_rights"
            });

    /// <summary>
    /// A to-do PATCH whose live parents could not be checked right now (task 187, fix round 1 R4): the delete-own 503's
    /// shape with its own reasonCode, so the SPA can say "try again" rather than "no access". Nothing was written.
    /// </summary>
    private static IResult TodoWriteUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Update unavailable",
            detail: "The to-do could not be checked right now, and nothing was changed. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = TodoWriteUnavailableReasonCode });

    // -------------------------------------------------------------------------------------------
    // Delete-own (spaarke-SPA-external-access-platform-r3 task 032, FR-26)
    // -------------------------------------------------------------------------------------------

    /// <summary>The reason code of every delete-own refusal: one code, so a refusal says nothing about WHY.</summary>
    internal const string DeleteOwnDeniedReasonCode = "sdap.access.deny.delete_own";

    /// <summary>The reason code when the row could not be read or deleted right now (nothing was deleted).</summary>
    internal const string DeleteOwnUnavailableReasonCode = "sdap.access.delete_own_unavailable";

    /// <summary>
    /// THE delete-own check (FR-26): every external delete runs it, and nothing is deleted unless it returns
    /// <see langword="null"/>. Otherwise it returns the response to send.
    /// </summary>
    /// <remarks>
    /// <para><b>Both halves must hold</b> (project CLAUDE.md §2):</para>
    /// <list type="number">
    /// <item><b>The caller created the row</b>: <see cref="ExternalDataService.IsCreatedByCaller"/> over the row's
    /// task-030 stamps (owner decision 2026-10-11, option (b) widened). A row with no stamp is nobody's. No access level
    /// (FullAccess included) and no Dataverse role can stand in for the stamp.</item>
    /// <item><b>The caller still holds Read on EVERY parent this plane authorizes</b>, through the same
    /// <see cref="RightsForDocumentParentAsync"/> the list and download routes use (a project, matter or work assignment
    /// from the principal's rights; a service request through the requester scope). The parents consulted are the
    /// lookups <c>ExternalDataService</c> models for the kind: a document's <c>sprk_project</c>, <c>sprk_matter</c>,
    /// <c>sprk_workassignment</c>, <c>sprk_relatedservicerequest</c> and — since the owner's invoice decision of
    /// 2026-10-11 (option A) — <c>sprk_invoice</c>, whose Read is inherited from the invoice's matter and project; a
    /// to-do's or event's <c>sprk_regardingproject</c>, <c>sprk_regardingmatter</c> and
    /// <c>sprk_regardingworkassignment</c>. Other lookups on the row (for example <c>sprk_relatedinvoice</c>,
    /// <c>sprk_relatedagreement</c>, <c>sprk_relatedcontact</c>, <c>sprk_parentdocument</c>, <c>sprk_email</c>) are not
    /// consulted. A row filed to none of the modelled parents is refused. Every modelled
    /// parent, not any: a document also filed by staff to a modelled record the caller can no longer read is not the
    /// caller's to destroy.</item>
    /// </list>
    /// <para><b>No existence oracle.</b> A row that does not exist, someone else's row, an unstamped row and a row whose
    /// parent the caller lost all get the SAME 403 (<see cref="DeleteOwnDeniedReasonCode"/>). A read that FAILED is a 503
    /// (<see cref="DeleteOwnUnavailableReasonCode"/>, or the service-request 503 of
    /// <see cref="RightsForDocumentParentAsync"/>), never a 403 and never a delete.</para>
    /// <para>App-only, like every read on this plane: no OBO (ADR-028). Step (2b), for a caller whose access Dataverse
    /// decided (task 036), asks Dataverse about the caller app-only, naming their systemuser
    /// (<see cref="CallerRightsReader"/>).</para>
    /// </remarks>
    private static async Task<IResult?> AuthorizeDeleteOwnAsync(
        CallerPrincipal caller,
        ExternalDataService.DeletableKind kind,
        Guid id,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        ILogger logger,
        CancellationToken ct,
        ExternalInvoiceHiding? hideInvoices = null)
    {
        ExternalDataService.DeleteTarget? target;
        try
        {
            target = await dataService.GetDeleteTargetAsync(kind, id, ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return DeleteOwnUnavailable();
        }

        // (1) The creator stamp. Absent and not-yours deny identically.
        if (target is null)
        {
            logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: absent or not created by the caller", kind, id);
            return DenyDeleteOwn();
        }

        // (1)-(2b) D-58 (#3744): ONE row decision (DeleteOwnRowDecisionAsync), which the document lists' per-row canDelete also
        // asks, so the list cannot offer a Delete this route refuses. Here each parent is read live, in order, as before.
        var verdict = await DeleteOwnRowDecisionAsync(
            caller, kind, id, target, RouteParentReader(caller, dataService, modules, hideInvoices), readCallerRights, logger, ct);
        if (DeleteOwnRefusal(verdict, kind, id, logger) is { } refusal)
            return refusal;

        // (3) Task 187 (owner round 99, D-123): a to-do, event or (fix round 1, owner decision D3) document whose LIVE parent
        //     sits under a SECURE root the caller cannot read is behind that root's wall (the creator may have lost access
        //     through a re-file). Refused with the same 403; a read that could not decide is the 503, never a delete.
        if (kind is ExternalDataService.DeletableKind.Todo or ExternalDataService.DeletableKind.Event
            or ExternalDataService.DeletableKind.Document)
        {
            switch (await dataService.CheckLiveParentsAsync(kind, id, caller, ct))
            {
                case ExternalDataService.LiveParentDecision.Readable:
                    break;
                case ExternalDataService.LiveParentDecision.Unavailable:
                    logger.LogWarning("[EXT-DELETE] {Kind} {Id}: its live parents could not be checked; nothing deleted", kind, id);
                    return DeleteOwnUnavailable();
                default:
                    logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: a live parent is under a secure record the caller cannot read",
                        kind, id);
                    return DenyDeleteOwn();
            }
        }

        // (3b) uac-r2 task 191h fix round 1 (F1): a to-do or event the external lists hide (THE external visibility predicate) is
        //      refused with the same 403; a decision that could not be made is the 503, nothing deleted. Internal systemusers are
        //      not asked.
        if (kind is ExternalDataService.DeletableKind.Todo or ExternalDataService.DeletableKind.Event)
        {
            switch (await dataService.CheckExternalVisibilityAsync(kind, id, caller, ct))
            {
                case ExternalDataService.LiveParentDecision.Readable:
                    break;
                case ExternalDataService.LiveParentDecision.Unavailable:
                    logger.LogWarning("[EXT-DELETE] {Kind} {Id}: its external visibility could not be decided; nothing deleted", kind, id);
                    return DeleteOwnUnavailable();
                default:
                    logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: hidden from the caller by the external visibility predicate",
                        kind, id);
                    return DenyDeleteOwn();
            }
        }

        // (4) ebilling-r1 task 130-0 fix round 2 (F1): a caller cannot change what it cannot see. A row that links to an invoice the
        //     caller may not see, through ANY invoice link column of its table (InvoiceLinks: a document's sprk_invoice AND
        //     sprk_relatedinvoice), is refused with the same 403; links not read refuse too (fail closed). A decision that could not be
        //     made is the 503, reached only after the record and rights checks above, and nothing is deleted.
        var (linksAllowed, linksFaulted) = await InvoiceLinkWriteDecisionAsync(
            caller, target.InvoiceLinks, hideInvoices, logger, $"delete-{kind}", ct);
        if (!linksAllowed)
        {
            logger.LogWarning("[EXT-DELETE] {Kind} {Id}: it belongs to an invoice the caller may not see (faulted={Faulted}); nothing deleted",
                kind, id, linksFaulted);
            return linksFaulted ? DeleteOwnUnavailable() : DenyDeleteOwn();
        }

        return null;
    }

    /// <summary>The row's own Dataverse Delete, as <see cref="RowDeleteDecisionAsync"/> decides it (#3433).</summary>
    internal enum RowDeleteDecision
    {
        Allowed,
        Denied,

        /// <summary>Dataverse gave no answer for Delete: the route's 503; the per-row <c>canDelete</c> says <c>false</c>.</summary>
        Unavailable,
    }

    /// <summary>
    /// THE row half of delete-own (<see cref="AuthorizeDeleteOwnAsync"/> step 2b, task 036; factored out for #3433): a caller whose
    /// access Dataverse decided (<see cref="CallerPrincipal.DataverseConfirmsWrites"/>) must hold Dataverse's Delete on the row
    /// itself, asked app-only naming the systemuser (<see cref="WithDataverseRightsAsync"/> — no OBO). Every other caller is asked
    /// nothing (<see cref="RowDeleteDecision.Allowed"/>: its per-row rule is the creator stamp). The route answers Denied with its
    /// 403 and Unavailable with its 503; the per-row <c>canDelete</c> of the document and event lists
    /// (<see cref="RowDeleteAffordancesAsync"/>) and of <c>GET /events/{id}</c> offers Delete only on Allowed. It is per row
    /// because the Delete privilege's depth is judged against the row's owner, which the lists' privilege question cannot see.
    /// </summary>
    private static async Task<RowDeleteDecision> RowDeleteDecisionAsync(
        CallerPrincipal caller,
        ExternalDataService.DeletableKind kind,
        Guid id,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readCallerRights,
        ILogger logger,
        CancellationToken ct)
    {
        if (!caller.DataverseConfirmsWrites)
            return RowDeleteDecision.Allowed;

        var confirmed = await WithDataverseRightsAsync(
            caller, Spaarke.Dataverse.AccessRights.Read, ExternalDataService.GetDeletableBinding(kind).EntitySet, id,
            readCallerRights, logger, ct);
        if (confirmed.IsUnavailableFor(Spaarke.Dataverse.AccessRights.Delete))
            return RowDeleteDecision.Unavailable;
        return confirmed.Rights.HasFlag(Spaarke.Dataverse.AccessRights.Delete)
            ? RowDeleteDecision.Allowed
            : RowDeleteDecision.Denied;
    }

    /// <summary>The outcome of <see cref="DeleteOwnRowDecisionAsync"/> (D-58, #3744).</summary>
    internal enum DeleteOwnRowOutcome
    {
        Allowed,

        /// <summary>Step 1: the caller did not create the row (the stamps match nobody, or someone else).</summary>
        NotCreatedByCaller,

        /// <summary>Step 2: filed to no parent this plane authorizes, or one parent link could not be read.</summary>
        NoAuthorizedParent,

        /// <summary>Step 2: a parent's Read could not be decided (the route answers that parent's fault, a 503).</summary>
        ParentUnavailable,

        /// <summary>Step 2: the caller does not hold Read on one of the row's parents.</summary>
        NoReadOnParent,

        /// <summary>Step 2b: Dataverse gave no answer for the caller's Delete on the row (the route's 503).</summary>
        RowDeleteUnavailable,

        /// <summary>Step 2b: Dataverse does not grant the caller Delete on the row.</summary>
        RowDeleteDenied,
    }

    /// <summary>A <see cref="DeleteOwnRowOutcome"/>, with the fault to answer (<see cref="DeleteOwnRowOutcome.ParentUnavailable"/>)
    /// or the parent that decided it (<see cref="DeleteOwnRowOutcome.ParentUnavailable"/>, <see cref="DeleteOwnRowOutcome.NoReadOnParent"/>).</summary>
    internal readonly record struct DeleteOwnRowVerdict(
        DeleteOwnRowOutcome Outcome, IResult? Fault = null, ExternalDataService.DeleteTargetParent? Parent = null);

    /// <summary>
    /// THE row decision of delete-own (D-58, #3744): <see cref="AuthorizeDeleteOwnAsync"/> steps 1, 2 and 2b, extracted so the
    /// delete route, the document and event lists' per-row <c>canDelete</c> (<see cref="RowDeleteAffordancesAsync"/>) and
    /// <c>GET /events/{id}</c>'s ask the SAME
    /// question and cannot drift: (1) the creator stamp (<see cref="ExternalDataService.IsCreatedByCaller"/>); (2) the row is filed
    /// to at least one parent this plane authorizes and carries no unreadable parent link, and the caller holds Read on EVERY such
    /// parent (in the row's order; the first fault or missing Read decides); (2b) the row's own Dataverse Delete
    /// (<see cref="RowDeleteDecisionAsync"/>, asked for a Dataverse-decided caller only). Nothing is logged here: the route logs
    /// each refusal as before, and a list says nothing per row.
    /// </summary>
    /// <param name="readParent">The caller's rights on one parent, and the fault to answer when they could not be read. The route
    /// reads each parent live (<see cref="RightsForDocumentParentAsync"/>); a list hands in the answers it read once per request.</param>
    /// <param name="readRowRights">The rights reader for step 2b (<see cref="RowDeleteDecisionAsync"/>).</param>
    private static async Task<DeleteOwnRowVerdict> DeleteOwnRowDecisionAsync(
        CallerPrincipal caller,
        ExternalDataService.DeletableKind kind,
        Guid id,
        ExternalDataService.DeleteTarget target,
        DeleteParentReader readParent,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readRowRights,
        ILogger logger,
        CancellationToken ct)
    {
        // (1) The creator stamp.
        if (!ExternalDataService.IsCreatedByCaller(target, caller))
            return new(DeleteOwnRowOutcome.NotCreatedByCaller);

        // (2) Read on every parent this plane authorizes (the modelled lookups only).
        if (target.Parents.Count == 0 || target.HasUnreadableParentLink)
            return new(DeleteOwnRowOutcome.NoAuthorizedParent);

        foreach (var parent in target.Parents)
        {
            var (rights, fault) = await readParent(parent, ct).ConfigureAwait(false);
            if (fault is not null)
                return new(DeleteOwnRowOutcome.ParentUnavailable, fault, parent);
            if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
                return new(DeleteOwnRowOutcome.NoReadOnParent, Parent: parent);
        }

        // (2b) Task 036 (FR-20, owner round 59 item 2): a caller whose access Dataverse decided must ALSO hold Delete on the
        //      row itself in Dataverse, asked as the caller. The creator stamp stays required (FR-26): Dataverse adds its own
        //      answer, it never stands in for the stamp. A question Dataverse gave no answer to (a timeout, a fault, an answer
        //      not about the user) is the route's 503 — a read that FAILED, never a 403 (fix round 4, F1) — and nothing is
        //      deleted. #3433: ONE decision (RowDeleteDecisionAsync), which GET /events/{id}'s canDelete also asks.
        return new(OutcomeOf(await RowDeleteDecisionAsync(caller, kind, id, readRowRights, logger, ct).ConfigureAwait(false)));
    }

    /// <summary>
    /// Step 2b's answer as a <see cref="DeleteOwnRowOutcome"/> (D-58 review F2): exhaustive and fail closed. Only
    /// <see cref="RowDeleteDecision.Allowed"/> allows; a value this mapping does not name (a future decision) is
    /// <see cref="DeleteOwnRowOutcome.RowDeleteDenied"/>, never Allowed.
    /// </summary>
    internal static DeleteOwnRowOutcome OutcomeOf(RowDeleteDecision decision) => decision switch
    {
        RowDeleteDecision.Allowed => DeleteOwnRowOutcome.Allowed,
        RowDeleteDecision.Denied => DeleteOwnRowOutcome.RowDeleteDenied,
        RowDeleteDecision.Unavailable => DeleteOwnRowOutcome.RowDeleteUnavailable,
        _ => DeleteOwnRowOutcome.RowDeleteDenied,
    };

    /// <summary>
    /// Whether a list or <c>GET /events/{id}</c> offers Delete on a row the delete-own decision answered (D-58 review F2):
    /// exhaustive and fail closed. Only <see cref="DeleteOwnRowOutcome.Allowed"/> offers it; every refusal, every answer that could
    /// not be made and any outcome this switch does not name (a future one) offers nothing.
    /// </summary>
    internal static bool OffersDelete(DeleteOwnRowOutcome outcome) => outcome switch
    {
        DeleteOwnRowOutcome.Allowed => true,
        DeleteOwnRowOutcome.NotCreatedByCaller or DeleteOwnRowOutcome.NoAuthorizedParent or DeleteOwnRowOutcome.ParentUnavailable
            or DeleteOwnRowOutcome.NoReadOnParent or DeleteOwnRowOutcome.RowDeleteUnavailable or DeleteOwnRowOutcome.RowDeleteDenied => false,
        _ => false,
    };

    /// <summary>
    /// The delete route's answer to a row decision (<see cref="AuthorizeDeleteOwnAsync"/> steps 1-2b, D-58 review F2):
    /// <see langword="null"/> only for <see cref="DeleteOwnRowOutcome.Allowed"/> (the route goes on to step 3); otherwise the
    /// response, each refusal logged as before. Exhaustive and fail closed: an outcome this switch does not name (a future one) is
    /// the uniform 403, and a parent fault that carries no response is the delete-own 503, never a pass.
    /// </summary>
    internal static IResult? DeleteOwnRefusal(
        DeleteOwnRowVerdict verdict, ExternalDataService.DeletableKind kind, Guid id, ILogger logger)
    {
        switch (verdict.Outcome)
        {
            case DeleteOwnRowOutcome.Allowed:
                return null;
            case DeleteOwnRowOutcome.NotCreatedByCaller:
                logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: absent or not created by the caller", kind, id);
                return DenyDeleteOwn();
            case DeleteOwnRowOutcome.NoAuthorizedParent:
                logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: filed to no parent this plane authorizes", kind, id);
                return DenyDeleteOwn();
            case DeleteOwnRowOutcome.ParentUnavailable:
                return verdict.Fault ?? DeleteOwnUnavailable();
            case DeleteOwnRowOutcome.NoReadOnParent:
                logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: no Read on its {ParentKind} {ParentId}",
                    kind, id, verdict.Parent?.Kind, verdict.Parent?.Id);
                return DenyDeleteOwn();
            case DeleteOwnRowOutcome.RowDeleteUnavailable:
                logger.LogWarning(
                    "[EXT-DELETE] {Kind} {Id}: Dataverse gave no answer for the caller's Delete on it; nothing deleted", kind, id);
                return DeleteOwnUnavailable();
            case DeleteOwnRowOutcome.RowDeleteDenied:
                logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: Dataverse does not grant the caller Delete on it", kind, id);
                return DenyDeleteOwn();
            default:
                logger.LogWarning("[EXT-DELETE] Refused {Kind} {Id}: an unrecognised row decision ({Outcome}) refuses (fail closed)",
                    kind, id, verdict.Outcome);
                return DenyDeleteOwn();
        }
    }

    /// <summary>A principal's rights on one parent of a delete-own row, and the fault to answer when they could not be read.</summary>
    private delegate Task<(Spaarke.Dataverse.AccessRights Rights, IResult? Fault)> DeleteParentReader(
        ExternalDataService.DeleteTargetParent parent, CancellationToken ct);

    /// <summary>
    /// THE parent read of delete-own (D-58 review F6): <paramref name="principal"/>'s rights on one parent through
    /// <see cref="RightsForDocumentParentAsync"/> (no write confirmation), and its fault. The delete route, the document list's
    /// per-row <c>canDelete</c> and <c>GET /events/{id}</c>'s use this one reader, so they cannot read a parent differently.
    /// </summary>
    private static DeleteParentReader RouteParentReader(
        CallerPrincipal principal, ExternalDataService dataService, ExternalModuleRegistry modules, ExternalInvoiceHiding? hideInvoices) =>
        async (parent, ct) =>
        {
            var (rights, fault, _) = await RightsForDocumentParentAsync(
                principal, parent.Kind, parent.Id, dataService, modules, ct, hideInvoices: hideInvoices).ConfigureAwait(false);
            return (rights, fault);
        };

    /// <summary>
    /// One list row as <see cref="RowDeleteAffordancesAsync"/> decides it (D-58, #3744): its id, its delete-own facts
    /// (<see cref="ExternalDocumentDto.DeleteTarget"/> / <see cref="ExternalEventDto.DeleteTarget"/>), the multi-root rule input the
    /// list decided it on (<c>RuleRoots</c>) and the invoice links the list hid it by (its own and its ancestors', the same set the
    /// delete route's step 4 decides). All taken from what the list read; nothing is read again.
    /// </summary>
    private readonly record struct DeleteAffordanceRow(
        string? Id, ExternalDataService.DeleteTarget? Target, ChildRowRoots RuleRoots, IReadOnlyList<Guid>? InvoiceLinks);

    /// <summary>
    /// D-58 review F1: whether each row would still be served to <paramref name="principal"/> by the list's own hiding rules — THE
    /// multi-root rule (<see cref="ExternalMultiRootRule.ChildRowReadable"/>) over the rule input the list decided the row on
    /// (<c>RuleRoots</c>: its root links and the live roots of its other parents), and the invoice decision
    /// (<see cref="ExternalDataService.HideInvoiceLinkedRowsAsync"/>) over its invoice links. These are the delete route's steps 3
    /// (<see cref="ExternalDataService.CheckLiveParentsAsync"/>) and 4 (<see cref="InvoiceLinkWriteDecisionAsync"/>) for that
    /// principal. The list applied them for its own principal; this asks them again only for a NARROWER principal (#3154: a
    /// licensed user whose linked WorkforceHome contact's grants the delete route does not let it use).
    /// </summary>
    /// <remarks>
    /// Exact, not a guess: the secure flags are read for <paramref name="principal"/> (one batched app-only read over the distinct
    /// roots it cannot read, none when it reads them all; <see cref="ExternalDataService.ReadSecureRootFlagsAsync"/>), and the
    /// invoice decision is ONE call for every invoice the rows link to. The live roots are the list's own (no walk again). Fail
    /// closed: a row without rule input (default <see cref="ChildRowRoots"/>), a flag read that failed, an unreadable or unread link
    /// and a decision that could not be made are <c>false</c>.
    /// </remarks>
    private static async Task<bool[]> ListedForAsync(
        CallerPrincipal principal,
        IReadOnlyList<(ChildRowRoots RuleRoots, IReadOnlyList<Guid>? InvoiceLinks)> rows,
        ExternalDataService dataService,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger,
        string surface,
        CancellationToken ct)
    {
        var listed = new bool[rows.Count];
        if (rows.Count == 0)
            return listed;

        var flags = await dataService.ReadSecureRootFlagsAsync(
            principal, rows.Select(r => (IEnumerable<(ExternalGrantRootType, string?)>)r.RuleRoots), ct).ConfigureAwait(false);
        var (visible, _) = await ExternalDataService.HideInvoiceLinkedRowsAsync(
            principal, rows.Select((r, i) => (Index: i, Links: r.InvoiceLinks ?? LinksNotRead)).ToList(), r => r.Links,
            hideInvoices, logger, surface, ct, undecidableTruncates: false).ConfigureAwait(false);
        foreach (var (index, _) in visible)
            listed[index] = ExternalMultiRootRule.ChildRowReadable(principal, flags, rows[index].RuleRoots);
        return listed;
    }

    /// <summary>
    /// D-58 review F3: which of <paramref name="invoices"/> (the invoice parents of one list's rows) <paramref name="principal"/>
    /// holds Read on, as the delete route's own parent read decides each (<see cref="RightsForInvoiceAsync"/>): Read through one of
    /// the invoice's parent records (<see cref="RightsThroughInvoiceParents"/> over one read of each invoice's parents) AND the invoice
    /// visible under the (a') predicate. The predicate is asked ONCE, for the invoices the principal reaches through a parent: the
    /// route never puts an unreachable invoice to it (the uniform refusal comes first), so neither does this.
    /// </summary>
    /// <remarks>
    /// Fail closed, and not always the answer the route would give. One call is ONE question to the source reads behind the predicate:
    /// a batch that hits their bounds (see <see cref="InvoicesVisibleToAsync"/>) hides a whole chunk as truncated, and a predicate that
    /// faults, faults for every invoice asked. Those invoices read <c>false</c> here although the route, which asks per invoice, could
    /// allow the delete. An invoice whose parents could not be read, or whose decision could not be made, is <c>false</c> too; the list
    /// itself is never failed (a UI hint only).
    /// </remarks>
    private static async Task<IReadOnlyDictionary<Guid, bool>> InvoiceParentsReadableAsync(
        CallerPrincipal principal, IReadOnlyList<Guid> invoices, ExternalDataService dataService, ExternalInvoiceHiding? hideInvoices,
        ILogger logger, CancellationToken ct)
    {
        var reach = new Spaarke.Dataverse.AccessRights[invoices.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, invoices.Count),
            new ParallelOptions { MaxDegreeOfParallelism = EventRowProbeConcurrency, CancellationToken = ct },
            async (i, inner) =>
            {
                try
                {
                    // As RightsForInvoiceAsync: a principal holding no root is not read for, and its parents are read once.
                    reach[i] = HoldsNoInvoiceParentRoot(principal)
                        ? Spaarke.Dataverse.AccessRights.None
                        : RightsThroughInvoiceParents(principal, await dataService.GetInvoiceParentsAsync(invoices[i], inner).ConfigureAwait(false));
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !inner.IsCancellationRequested)
                {
                    logger.LogWarning(ex,
                        "[EXT-DELETE] The parents of invoice {InvoiceId} could not be read: the rows filed under it carry canDelete false.",
                        invoices[i]);
                }
            }).ConfigureAwait(false);

        var answers = invoices.ToDictionary(invoice => invoice, _ => false);
        var reached = invoices.Where((_, i) => reach[i].HasFlag(Spaarke.Dataverse.AccessRights.Read)).ToList();
        if (reached.Count == 0)
            return answers;

        try
        {
            foreach (var (invoice, (visible, _)) in await InvoicesVisibleToAsync(principal, reached, hideInvoices, logger, ct).ConfigureAwait(false))
                answers[invoice] = visible;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "[EXT-DELETE] The invoice decision for {Count} invoice(s) could not be made: the rows filed under them carry canDelete false.",
                reached.Count);
        }

        return answers;
    }
    /// <summary>
    /// D-58 (#3744): the per-row <c>canDelete</c> of a document or event list, for EVERY caller: the list-level
    /// <paramref name="listCanDelete"/> AND the delete route's own row decision (<see cref="DeleteOwnRowDecisionAsync"/>) for
    /// <paramref name="deletePrincipal"/>, the principal the delete route's ceiling filter would hand its handler. Only
    /// <see cref="DeleteOwnRowOutcome.Allowed"/> is <c>true</c>. A row the caller did not create is <c>false</c> without any read; so
    /// is a row whose facts were not read (<see cref="ExternalDocumentDto.DeleteTarget"/> or <see cref="ExternalEventDto.DeleteTarget"/>
    /// null), and every row when the list-level
    /// answer is false. A parent read that faulted or threw, a parent or row past the bounds below, and a row question Dataverse
    /// did not answer make THAT row <c>false</c>; the list itself is never failed (a UI hint only: the route decides every delete).
    /// </summary>
    /// <remarks>
    /// <para><b>Cost per list request.</b> No row is read again: each row's parents and stamps come from the columns the list read
    /// already selected (the DTO's <c>DeleteTarget</c>). An event's parents are its roots only, so an event list reads no parent.
    /// Each DISTINCT parent (kind + id) of the rows the caller
    /// created is decided once, before any row (<see cref="RightsForDocumentParentAsync"/>, the route's own call; an invoice by the same
    /// two questions, asked together, review F3 below): a project, matter
    /// or work assignment from the principal's rights (no read); a service request or an invoice with its own read, at most
    /// <see cref="EventRowProbeConcurrency"/> at a time and at most <see cref="RowDeleteAffordanceRowLimit"/> of them (past that bound
    /// the rows filed under an unread parent are <c>false</c>). The list's own parent is not read again: its Read was just decided
    /// (<paramref name="routeParentRead"/>). Then, for a Dataverse-decided caller only, each such row whose parents all hold Read asks
    /// Dataverse's Delete on the row once (<see cref="RowDeleteDecisionAsync"/>, remembered for the request), at most
    /// <see cref="EventRowProbeConcurrency"/> at a time; above <see cref="RowDeleteAffordanceRowLimit"/> rows to decide no row is asked
    /// and those rows are <c>false</c> (the client hides Delete; the route would still decide a delete).</para>
    /// <para><b>Review F3.</b> The invoice parents are decided together (<see cref="InvoiceParentsReadableAsync"/>): each invoice's
    /// parents are read once, and the invoice decision is ONE call for the invoices the principal reaches through a parent (an
    /// invoice it cannot reach is never put to it, as the route never does). That one call is fail closed but can say <c>false</c>
    /// where the route's per-invoice question would allow (a batch over the predicate's source-file bound, or a predicate fault,
    /// takes every invoice of the batch with it); the delete route still decides every delete. A service request is its requester
    /// read and its invoice-link read, as the route reads them (<paramref name="parentReaderFor"/>; no batched read exists).</para>
    /// <para><b>Review F1.</b> The route decides its steps 3 (live parents) and 4 (invoice links) for <paramref name="deletePrincipal"/>;
    /// the list hid its rows by the same rules for <paramref name="listPrincipal"/>. When the two differ (a narrower delete principal,
    /// #3154), each row the caller created must also pass those rules for <paramref name="deletePrincipal"/>
    /// (<see cref="ListedForAsync"/>: one secure-flag read and one invoice decision for the rows, over the rule input and links the
    /// list already read). When they are the same principal the list already applied them.</para>
    /// </remarks>
    private static async Task<bool[]> RowDeleteAffordancesAsync(
        ExternalDataService.DeletableKind kind,
        IReadOnlyList<DeleteAffordanceRow> rows,
        bool listCanDelete,
        CallerPrincipal listPrincipal,
        CallerPrincipal deletePrincipal,
        (ExternalDataService.DeleteTargetParent Parent, Spaarke.Dataverse.AccessRights Rights)? routeParentRead,
        Func<ExternalInvoiceHiding?, DeleteParentReader> parentReaderFor,
        Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> readRowRights,
        ExternalDataService dataService,
        ExternalInvoiceHiding? hideInvoices,
        ILogger logger,
        CancellationToken ct)
    {
        var answers = new bool[rows.Count];
        if (!listCanDelete)
            return answers;

        // Only the rows the caller created are decided; every other row stays false without any read.
        var decided = new List<(int Index, Guid Id, ExternalDataService.DeleteTarget Target, ChildRowRoots RuleRoots, IReadOnlyList<Guid>? InvoiceLinks)>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Target is { } target
                && Guid.TryParse(rows[i].Id, out var rowId)
                && ExternalDataService.IsCreatedByCaller(target, deletePrincipal))
            {
                decided.Add((i, rowId, target, rows[i].RuleRoots, rows[i].InvoiceLinks));
            }
        }

        if (decided.Count == 0)
            return answers;

        // The row question (step 2b) is asked of Dataverse for a Dataverse-decided caller only, and only up to the row bound;
        // above it those rows cannot be answered, so they are false and nothing else is read for them.
        if (deletePrincipal.DataverseConfirmsWrites && decided.Count > RowDeleteAffordanceRowLimit)
        {
            logger.LogInformation(
                "[EXT-DELETE] {Rows} {Kind} rows the caller created exceed the {Limit}-row delete-affordance limit: their canDelete " +
                "is false without asking Dataverse (the delete route decides).",
                decided.Count, kind, RowDeleteAffordanceRowLimit);
            return answers;
        }

        // Review F1: the route's steps 3 and 4 for a narrower delete principal, over what the list read (see ListedForAsync).
        if (!ReferenceEquals(deletePrincipal, listPrincipal))
        {
            var listed = await ListedForAsync(
                deletePrincipal, decided.Select(r => (r.RuleRoots, r.InvoiceLinks)).ToList(), dataService, hideInvoices, logger,
                $"delete-{kind}-affordance", ct).ConfigureAwait(false);
            decided = decided.Where((_, i) => listed[i]).ToList();
            if (decided.Count == 0)
                return answers;
        }

        // Each distinct parent once, in row order (so the bound below is deterministic). A parent that is not answered is a fault
        // here, which the row decision turns into false for every row filed under it.
        var unanswered = (Spaarke.Dataverse.AccessRights.None, (IResult?)DeleteOwnUnavailable());
        var parents = new Dictionary<ExternalDataService.DeleteTargetParent, (Spaarke.Dataverse.AccessRights Rights, IResult? Fault)>();
        if (routeParentRead is { } known)
            parents[known.Parent] = (known.Rights, null);

        var toRead = new List<ExternalDataService.DeleteTargetParent>();
        var remoteReads = 0;
        var pastBound = 0;
        foreach (var parent in decided.Where(r => !r.Target.HasUnreadableParentLink).SelectMany(r => r.Target.Parents).Distinct())
        {
            if (parents.ContainsKey(parent))
                continue;
            if (parent.Kind is ExternalDataService.DocumentParentKind.ServiceRequest or ExternalDataService.DocumentParentKind.Invoice)
            {
                if (remoteReads >= RowDeleteAffordanceRowLimit)
                {
                    parents[parent] = unanswered;
                    pastBound++;
                    continue;
                }

                remoteReads++;
            }

            toRead.Add(parent);
        }

        if (pastBound > 0)
        {
            logger.LogInformation(
                "[EXT-DELETE] {Count} {Kind} parent(s) past the {Limit}-parent delete-affordance bound were not read: the rows filed " +
                "under them carry canDelete false (the delete route decides).",
                pastBound, kind, RowDeleteAffordanceRowLimit);
        }

        // Review F3: every invoice parent is decided together, one read of its parents and ONE invoice-visibility call for the ones the
        // principal reaches (InvoiceParentsReadableAsync); every other remote parent is read as the route reads it.
        var invoiceParents = toRead.Where(p => p.Kind == ExternalDataService.DocumentParentKind.Invoice).ToList();
        if (invoiceParents.Count > 0)
        {
            var readable = await InvoiceParentsReadableAsync(
                deletePrincipal, invoiceParents.Select(p => p.Id).ToList(), dataService, hideInvoices, logger, ct).ConfigureAwait(false);
            foreach (var parent in invoiceParents)
                parents[parent] = (readable[parent.Id] ? Spaarke.Dataverse.AccessRights.Read : Spaarke.Dataverse.AccessRights.None, null);
            toRead = toRead.Except(invoiceParents).ToList();
        }

        var readParent = parentReaderFor(hideInvoices);
        var read = new (Spaarke.Dataverse.AccessRights Rights, IResult? Fault)[toRead.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, toRead.Count),
            new ParallelOptions { MaxDegreeOfParallelism = EventRowProbeConcurrency, CancellationToken = ct },
            async (i, inner) =>
            {
                try
                {
                    read[i] = await readParent(toRead[i], inner).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !inner.IsCancellationRequested)
                {
                    logger.LogWarning(ex,
                        "[EXT-DELETE] The caller's Read on {Kind} parent {ParentKind} {ParentId} could not be decided: the rows " +
                        "filed under it carry canDelete false.",
                        kind, toRead[i].Kind, toRead[i].Id);
                    read[i] = unanswered;
                }
            }).ConfigureAwait(false);
        for (var i = 0; i < toRead.Count; i++)
            parents[toRead[i]] = read[i];

        await Parallel.ForEachAsync(decided,
            new ParallelOptions { MaxDegreeOfParallelism = EventRowProbeConcurrency, CancellationToken = ct },
            async (row, inner) =>
            {
                var verdict = await DeleteOwnRowDecisionAsync(
                    deletePrincipal, kind, row.Id, row.Target,
                    (parent, _) => Task.FromResult(parents.TryGetValue(parent, out var answer) ? answer : unanswered),
                    readRowRights, logger, inner).ConfigureAwait(false);
                answers[row.Index] = OffersDelete(verdict.Outcome);
            }).ConfigureAwait(false);
        return answers;
    }

    /// <summary>
    /// Above this many rows the caller created, a Dataverse-decided caller's list rows say <c>canDelete</c> false without asking
    /// Dataverse (#3433; D-58, #3744: false, no longer omitted); it also bounds the parent reads of one list
    /// (<see cref="RowDeleteAffordancesAsync"/>). The same bound as <see cref="EventEditAffordanceRowLimit"/>, below the lists' own
    /// row cap. The delete route decides.
    /// </summary>
    internal const int RowDeleteAffordanceRowLimit = EventEditAffordanceRowLimit;

    /// <summary>
    /// The app-only rights reader (<see cref="CallerRightsReader"/>), each answer remembered for the request in
    /// <see cref="RequestAccessMemo"/> (key: the entity set, the named systemuser and the row) only when Dataverse answered (#3433,
    /// the document list's per-row <c>canDelete</c>). No request, no memo: every read is live.
    /// </summary>
    private static Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> RememberedRowRightsReader(
        CallerPrincipal caller, CallerRecordAccessProbe probe, HttpContext httpContext)
    {
        var read = CallerRightsReader(probe, httpContext);
        var memo = RequestAccessMemo.For(httpContext);
        if (memo is null)
            return read;

        var principal = AppOnlyConfirmationPrincipal(caller);
        return (entitySet, rowId, ct) => memo.GetOrReadAsync(
            $"row-rights:{entitySet}:systemuser:{principal:N}:{rowId:N}",
            token => read(entitySet, rowId, token), rights => rights is not null, ct);
    }

    /// <summary>
    /// The event-row rights reader for <see cref="RowDeleteDecisionAsync"/> (#3433): <see cref="EventRowRightsAsync"/>, so the delete
    /// question shares the request's remembered answer with the edit decision's (one Dataverse question per event row).
    /// </summary>
    private static Func<string, Guid, CancellationToken, Task<Spaarke.Dataverse.AccessRights?>> EventRowRightsReader(
        CallerPrincipal caller, CallerRecordAccessProbe probe, HttpContext httpContext, ILogger logger)
    {
        var read = CallerRightsReader(probe, httpContext);
        return (_, eventId, ct) => EventRowRightsAsync(caller, eventId, read, httpContext, logger, ct);
    }

    /// <summary>
    /// ebilling-r1 task 130-0 fix round 2 (F1): whether a write may touch a row that links to <paramref name="links"/>: every linked invoice
    /// must be visible to <paramref name="caller"/> (the full decision, <see cref="ExternalDataService.HideInvoiceLinkedRowsAsync"/>). No
    /// link allows it and asks nothing. Links not read (<see langword="null"/>), an unreadable link and a hidden invoice refuse; no seam,
    /// a throw and a faulted decision refuse with <c>Faulted</c> (the route's 503).
    /// </summary>
    internal static async Task<(bool Allowed, bool Faulted)> InvoiceLinkWriteDecisionAsync(
        CallerPrincipal caller, IReadOnlyList<Guid>? links, ExternalInvoiceHiding? hideInvoices, ILogger logger, string surface,
        CancellationToken ct)
    {
        if (links is null)
            return (false, false);
        if (links.Count == 0)
            return (true, false);
        // EB-D-215: a single-record WRITE (delete-own, to-do PATCH) refuses an undecidable link with the uniform 403, so it never says
        // truncated; only a list does. A single-record READ with an undecidable chain (the document GET, decided by
        // ExternalDataService.DecideInvoiceLinkedRowAsync) answers 503 instead, per D-70 (a single faulted record returns 503); that
        // is pinned by Single_AMalformedLinkOnTheChain_IsThe503.
        var (visible, faulted) = await ExternalDataService.HideInvoiceLinkedRowsAsync(
            caller, new[] { links }, l => l, hideInvoices, logger, surface, ct, undecidableTruncates: false).ConfigureAwait(false);
        return (visible.Count == 1, visible.Count == 0 && faulted);
    }

    private static IResult DenyDeleteOwn() =>
        Results.Problem(statusCode: 403, title: "Forbidden",
            detail: "You can only delete a record you created, on a record you can still open.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = DeleteOwnDeniedReasonCode });

    private static IResult DeleteOwnUnavailable() =>
        Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Delete unavailable",
            detail: "The record could not be checked or deleted right now, and nothing was deleted. Try again shortly.",
            extensions: new Dictionary<string, object?> { ["reasonCode"] = DeleteOwnUnavailableReasonCode });

    /// <summary>
    /// DELETE /api/v1/external/documents/{id} — hard-delete a document the caller created, and its SPE file.
    /// </summary>
    /// <remarks>
    /// <para>Authorized by <see cref="AuthorizeDeleteOwnAsync"/>, then deleted through the internal plane's delete,
    /// <see cref="DocumentCheckoutService.DeleteAsync(Guid, string, DocumentFileDeletePolicy, CancellationToken)"/>
    /// (reused, not forked): the checkout lock is honoured, then the file goes app-only through <see cref="SpeFileStore"/>
    /// (<c>SpeContainerOwnershipGuard</c>), then the row.</para>
    /// <para><b>Order and partial failure</b> (<see cref="DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure"/>,
    /// ADR-007): the row's pointer is verified, the FILE is deleted first, and only then the row. If the file cannot be
    /// deleted the row is kept and this answers 409 (pointer refused) or 503 (try again). If the file went but the row
    /// could not be deleted, this answers 500: the row then points at a deleted file. A retry deletes the row: the
    /// pointer check (<see cref="Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.VerifyDocumentPointerForDeleteAsync"/>)
    /// reports an item that is gone from this stamp's container, under the pointer the BFF bound to the row, as already
    /// deleted (R3 ISS-004 review F1; this closed the task 032 known limit). An unbound, mismatched or unowned pointer is
    /// still refused (409), and a Graph or Dataverse fault in the check is a retryable 503.</para>
    /// <para><b>One problem key.</b> Every problem body on the delete routes (403, 409, 500, 503, including the
    /// service-request 503 of <see cref="RightsForDocumentParentAsync"/>) carries its code in <c>reasonCode</c>, so the
    /// SPA reads one key. The older <c>code</c> key of the upload and download routes is not used here.</para>
    /// </remarks>
    private static async Task<IResult> DeleteOwnDocument(
        Guid id,
        HttpContext httpContext,
        ExternalDataService dataService,
        ExternalModuleRegistry modules,
        DocumentCheckoutService documents,
        CallerRecordAccessProbe probe,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        if (await AuthorizeDeleteOwnAsync(callerContext, ExternalDataService.DeletableKind.Document, id, dataService,
                modules, CallerRightsReader(probe, httpContext), logger, ct, hideInvoices) is { } refusal)
            return refusal;

        DeleteResult result;
        try
        {
            result = await documents.DeleteAsync(
                id, httpContext.TraceIdentifier, DocumentFileDeletePolicy.VerifiedFileFirstKeepRowOnFailure, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // DeleteAsync throws only from its token, document read and child-document read (task 188 slice D), before
            // anything is deleted. An HttpClient timeout
            // is a TaskCanceledException while ct is NOT cancelled: that is a failed read (503), not the caller leaving.
            logger.LogError(ex, "[EXT-DELETE] Document {DocumentId} could not be read for the delete", id);
            return DeleteOwnUnavailable();
        }

        switch (result)
        {
            case SuccessDeleteResult:
            case NotFoundDeleteResult: // gone between the check and the delete: the end state the caller asked for
                logger.LogInformation("[EXT-DELETE] Document {DocumentId} deleted by its creator (or already gone)", id);
                return Results.NoContent();

            case CheckedOutDeleteResult:
                // The lock holder's name is not shown on the external plane.
                return Results.Problem(statusCode: 409, title: "Document checked out",
                    detail: "This document is being edited, so it cannot be deleted now. Nothing was deleted.",
                    extensions: new Dictionary<string, object?> { ["reasonCode"] = "document_locked" });

            case HasChildDocumentsDeleteResult hasChildren:
                // Task 188 slice D: other documents name this one as their parent. No count on this plane: a child the
                // caller cannot see (D7) must not be counted to them. FileGone: Dataverse's Restrict refused the row
                // after the file went (a child created after the pre-check); the row is kept.
                logger.LogInformation(
                    "[EXT-DELETE] Document {DocumentId}: refused, it has child documents; file already gone: {FileGone}",
                    id, hasChildren.FileGone);
                return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.DocumentHasChildDocuments(
                    childCount: null, fileGone: hasChildren.FileGone);

            case InvoiceSourceDeleteResult:
                // ebilling-r1 task 094 fix round (F1-c; EB-D-166): an invoice was submitted from the document. Generic on this plane: no
                // count, no invoice, no reason beyond "in use". Nothing was deleted.
                logger.LogInformation("[EXT-DELETE] Document {DocumentId}: refused, it is in use", id);
                return Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.DocumentInUse();

            case FileNotDeletedDeleteResult notDeleted:
                return Results.Problem(statusCode: notDeleted.FailureStatusCode, title: "Document not deleted",
                    detail: "The document's file could not be deleted, so the document was kept. Nothing was deleted.",
                    extensions: new Dictionary<string, object?> { ["reasonCode"] = notDeleted.Code });

            case FailedDeleteResult:
                // Under VerifiedFileFirstKeepRowOnFailure the file step ran first and succeeded, so a failed result is
                // the row delete failing after the file went.
                logger.LogError(
                    "[EXT-DELETE] Document {DocumentId}: the file was deleted but the row was not ({Result})",
                    id, result.GetType().Name);
                return Results.Problem(statusCode: 500, title: "Document not fully deleted",
                    detail: "The document's file was deleted, but its record could not be removed. Ask the record's "
                            + "owner to remove it.",
                    extensions: new Dictionary<string, object?> { ["reasonCode"] = "document_row_not_deleted" });

            default:
                // A result this route does not map. It makes no claim about what was deleted.
                logger.LogError(
                    "[EXT-DELETE] Document {DocumentId}: unmapped delete result {Result}", id, result.GetType().Name);
                return Results.Problem(statusCode: 500, title: "Document delete failed",
                    detail: "The document could not be deleted. Try again shortly.",
                    extensions: new Dictionary<string, object?> { ["reasonCode"] = "document_delete_failed" });
        }
    }

    /// <summary>DELETE /api/v1/external/todos/{id} — hard-delete a to-do the caller created (FR-26).</summary>
    private static async Task<IResult> DeleteOwnTodo(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe, [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        if (await AuthorizeDeleteOwnAsync(callerContext, ExternalDataService.DeletableKind.Todo, id, dataService,
                modules, CallerRightsReader(probe, httpContext), logger, ct, hideInvoices) is { } refusal)
            return refusal;

        return await DeleteAuthorizedRowAsync(ExternalDataService.DeletableKind.Todo, id, dataService, logger, ct);
    }

    /// <summary>DELETE /api/v1/external/events/{id} — hard-delete a calendar event the caller created (FR-26).</summary>
    private static async Task<IResult> DeleteOwnEvent(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        CallerRecordAccessProbe probe, [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        if (await AuthorizeDeleteOwnAsync(callerContext, ExternalDataService.DeletableKind.Event, id, dataService,
                modules, CallerRightsReader(probe, httpContext), logger, ct, hideInvoices) is { } refusal)
            return refusal;

        return await DeleteAuthorizedRowAsync(ExternalDataService.DeletableKind.Event, id, dataService, logger, ct);
    }

    /// <summary>The 409 reason code when a service request has related records (owner decision 2026-10-11, option A).</summary>
    internal const string HasRelatedRecordsReasonCode = "has_related_records";

    /// <summary>The 409 reason code when a service request is closed (owner decision 2026-10-12: no deleting once closed).</summary>
    internal const string ServiceRequestClosedReasonCode = "service_request_closed";

    /// <summary>
    /// DELETE /api/v1/external/servicerequests/{id} — hard-delete a service request the caller REQUESTED, while NOTHING is
    /// related to it (owner decision 2026-10-11, option A; FR-26).
    /// </summary>
    /// <remarks>
    /// <para><b>1. Requester only.</b> <c>sprk_requestedby</c> must be the caller's contact: the same requester scope the
    /// message and document routes use (<see cref="RightsForDocumentParentAsync"/>, the Service Requests module's accessible
    /// set), so the partner switch (<c>ExternalAccess:PartnerServiceRequestsEnabled</c>) is honoured. Absent, someone
    /// else's and a no-access caller get the SAME 403 as the other delete routes (<see cref="DeleteOwnDeniedReasonCode"/>);
    /// an unreadable requester is the existing 503 (<see cref="ServiceRequestUnreadableReasonCode"/>).</para>
    /// <para><b>2. Open only (owner decision 2026-10-12).</b> A closed (inactive) request is never deleted: 409
    /// <see cref="ServiceRequestClosedReasonCode"/>, decided BEFORE the related-records probe and before any delete. The state
    /// is <c>statecode</c> (0 open, 1 closed; the table has no other status), read in the SAME row read as the requester. A
    /// state that is not a readable 0 or 1 fails closed: refused with the retryable 503 <c>delete_own_unavailable</c>,
    /// nothing deleted.</para>
    /// <para><b>3. Option A.</b> If ANY row is related (every 1:N relationship from <c>sprk_servicerequest</c>:
    /// documents, messages, threads, events, to-dos, memos, analyses, signals - active or not), nothing is deleted and the
    /// answer is 409 <c>has_related_records</c>: the nine listed relationships (<c>ExternalDataService.ServiceRequestRelations</c>)
    /// are <c>RemoveLink</c>, so a delete would orphan staff records. The processing-job link (an intake run,
    /// <c>sprk_processingjob.sprk_servicerequest</c>) is <c>RemoveLink</c> too but is not probed: a run is processing history,
    /// not a filed child, so the delete goes ahead and the run is kept, unlinked (owner decision 2026-12-05). The relationship
    /// probes are app-only; one that cannot be read is a 503 and nothing is deleted.</para>
    /// <para><b>4. Recall.</b> The 409 tells the user to ask legal to recall it. That request is a plain message posted on
    /// the request's own thread, <c>POST /api/v1/external/servicerequests/{id}/messages</c> (task 034, requester only, no
    /// email) - no endpoint or column of its own.</para>
    /// <para>Known limits: the state read, the probe and the delete are separate calls. A related row created between the
    /// probe and the delete (for example by staff) is unlinked, not deleted. A request closed by staff between the state
    /// read and the delete is still deleted (an <c>If-Match</c> delete would close that window; not done).</para>
    /// </remarks>
    private static async Task<IResult> DeleteOwnServiceRequest(
        Guid id, HttpContext httpContext, ExternalDataService dataService, ExternalModuleRegistry modules,
        [Microsoft.AspNetCore.Mvc.FromServices] ExternalInvoiceHiding? hideInvoices, ILogger<Program> logger, CancellationToken ct)
    {
        var callerContext = GetCallerPrincipal(httpContext);
        if (callerContext is null) return MissingContextResult();

        // ONE row read gives the requester and the state. The requester gate decides first (a non-requester never has the
        // state used); a read that fails is the existing 503 service_request_unreadable and nothing is deleted.
        // F3b: a request that links to an invoice the caller may not see is the uniform refusal; an undecidable one is the
        // invoice-unreadable 503; nothing is deleted either way.
        Spaarke.Dataverse.AccessRights rights;
        ExternalDataService.ServiceRequestOpenState state;
        bool invoiceFaulted;
        try
        {
            (rights, state, invoiceFaulted) = await RightsForServiceRequestAsync(
                callerContext, id, dataService, modules, withState: true, ct, hideInvoices);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return ServiceRequestUnreadableProblem();
        }

        if (invoiceFaulted)
            return InvoiceUnreadableProblem();

        if (!rights.HasFlag(Spaarke.Dataverse.AccessRights.Read))
        {
            logger.LogWarning("[EXT-DELETE] Refused ServiceRequest {Id}: absent or not requested by the caller", id);
            return DenyDeleteOwn();
        }

        // Owner decision 2026-10-12: no deleting once the request is closed. Before the related-records probe and any delete.
        if (state == ExternalDataService.ServiceRequestOpenState.Closed)
        {
            logger.LogInformation("[EXT-DELETE] Refused ServiceRequest {Id}: it is closed", id);
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Service request is closed",
                detail: "This request is closed, so it can't be deleted.",
                extensions: new Dictionary<string, object?> { ["reasonCode"] = ServiceRequestClosedReasonCode });
        }

        if (state != ExternalDataService.ServiceRequestOpenState.Open)
        {
            // Fail closed: a state this check cannot read as Active is never treated as open.
            logger.LogWarning("[EXT-DELETE] Refused ServiceRequest {Id}: its state could not be read as open or closed", id);
            return DeleteOwnUnavailable();
        }

        bool hasRelated;
        try
        {
            hasRelated = await dataService.HasRelatedRecordsAsync(id, ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return DeleteOwnUnavailable();
        }

        if (hasRelated)
        {
            logger.LogInformation("[EXT-DELETE] Refused ServiceRequest {Id}: it has related records", id);
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Service request has activity",
                detail: "This request already has activity (documents, messages or other records), so it can't be deleted. "
                        + "You can ask legal to recall it by sending a request to recall.",
                extensions: new Dictionary<string, object?> { ["reasonCode"] = HasRelatedRecordsReasonCode });
        }

        return await DeleteAuthorizedRowAsync(ExternalDataService.DeletableKind.ServiceRequest, id, dataService, logger, ct);
    }

    /// <summary>
    /// The to-do, event and service request row delete, app-only. Call ONLY after <see cref="AuthorizeDeleteOwnAsync"/>
    /// returned <see langword="null"/> (a service request: after <see cref="DeleteOwnServiceRequest"/>'s own checks).
    /// </summary>
    private static async Task<IResult> DeleteAuthorizedRowAsync(
        ExternalDataService.DeletableKind kind,
        Guid id,
        ExternalDataService dataService,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            // A row gone between the check and the delete (false) is the end state the caller asked for.
            await dataService.DeleteRecordAsync(kind, id, ct);
        }
        catch (ExternalDataService.DataverseUnavailableException)
        {
            return DeleteOwnUnavailable();
        }

        logger.LogInformation("[EXT-DELETE] {Kind} {Id} deleted by its creator", kind, id);
        return Results.NoContent();
    }

    /// <summary>
    /// Tasks 098 / 106: an event or to-do <c>sprk_duedate</c> (Dataverse Date Only) must be a calendar date
    /// (<c>yyyy-MM-dd</c>, or a timestamp from an earlier SPA build, read as its leading ten characters by
    /// <see cref="Spaarke.Dataverse.DataverseDateOnly"/>); anything else is a 400 here rather than Dataverse's 400 behind
    /// a 500. Null (not sent) passes.
    /// </summary>
    private static IResult? DueDateProblem(string? dueDate) =>
        dueDate is not null && !Spaarke.Dataverse.DataverseDateOnly.TryParse(dueDate, out _)
            ? Results.Problem(statusCode: 400, title: "Bad Request", detail: "sprk_duedate must be a calendar date (yyyy-MM-dd).")
            : null;

    // =========================================================================
    // Helpers
    // =========================================================================

    // Principal-agnostic caller (teams-app-r1 task 025): the CallerPrincipalAuthorizationFilter
    // (group-level) resolves EITHER a CIAM external contact OR a workforce user to a CallerPrincipal.
    // CallerPrincipal exposes the same record-scope surface the handlers use — HasProjectAccess,
    // GetAccessibleProjectIds, GetEffectiveRights — so every handler is plane-agnostic without change.
    // Since task 136 the first two require Read as well, so the mutating routes' presence check means
    // "holds Read" before they test Create.
    private static CallerPrincipal? GetCallerPrincipal(HttpContext httpContext) =>
        httpContext.Items[CallerPrincipal.HttpContextItemsKey] as CallerPrincipal;

    private static IResult MissingContextResult() =>
        Results.Problem(
            statusCode: 500,
            title: "Internal Server Error",
            detail: "Authentication context not available — ensure AddCallerPrincipalAuthorizationFilter is applied");
}
