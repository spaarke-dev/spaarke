using Spaarke.Dataverse;

namespace Spaarke.Core.Auth;

/// <summary>
/// Defines 1:1 mapping between SharePoint Embedded/Microsoft Graph API operations and required Dataverse AccessRights.
/// Ensures complete coverage of all SPE container and DriveItem operations.
/// </summary>
/// <remarks>
/// **Design Principle**: Tight integration with SPE/Graph API
/// - Operation names match Graph API methods (e.g., "driveitem.get", "container.create")
/// - Every SPE operation has explicit permission requirements
/// - Dataverse permissions control SPE access (Read/Write/Delete/Create/Append/AppendTo/Share)
///
/// **Business Rule**: Download requires Write access (not just Read) for security compliance
///
/// All methods are static for performance. Thread-safe for concurrent access.
/// </remarks>
public static class OperationAccessPolicy
{
    /// <summary>
    /// Complete mapping of SharePoint Embedded/Graph API operations to required Dataverse AccessRights.
    /// Covers all DriveItem operations, Container operations, and collaboration features.
    /// </summary>
    private static readonly Dictionary<string, AccessRights> _operationRequirements = new(StringComparer.OrdinalIgnoreCase)
    {
        // ========================================================================
        // DRIVEITEM METADATA OPERATIONS
        // ========================================================================
        ["driveitem.get"] = AccessRights.Read,                           // Retrieve DriveItem metadata
        ["driveitem.update"] = AccessRights.Write,                       // Update DriveItem properties
        ["driveitem.list.children"] = AccessRights.Read,                 // List child items in folder

        // ========================================================================
        // DRIVEITEM CONTENT OPERATIONS
        // ========================================================================
        ["driveitem.content.download"] = AccessRights.Write,             // CRITICAL: Download requires Write (security policy)
        ["driveitem.content.upload"] = AccessRights.Write | AccessRights.Create,  // Upload new file
        ["driveitem.content.replace"] = AccessRights.Write,              // Replace existing file content
        ["driveitem.preview"] = AccessRights.Read,                       // Generate preview URL (read-only)

        // ========================================================================
        // DRIVEITEM FILE MANAGEMENT
        // ========================================================================
        ["driveitem.create.folder"] = AccessRights.Create | AccessRights.Write,  // Create new folder
        ["driveitem.move"] = AccessRights.Write | AccessRights.Delete,   // Move item (delete from source, write to destination)
        ["driveitem.copy"] = AccessRights.Read | AccessRights.Create,    // Copy item (read source, create destination)
        ["driveitem.delete"] = AccessRights.Delete,                      // Delete item (soft delete to recycle bin)
        ["driveitem.permanentdelete"] = AccessRights.Delete,             // Permanently delete (bypass recycle bin)

        // ========================================================================
        // DRIVEITEM SHARING & PERMISSIONS
        // ========================================================================
        ["driveitem.createlink"] = AccessRights.Share,                   // Create sharing link
        ["driveitem.permissions.add"] = AccessRights.Share,              // Invite users to access
        ["driveitem.permissions.list"] = AccessRights.Read,              // View current permissions
        ["driveitem.permissions.delete"] = AccessRights.Share,           // Remove specific permission

        // ========================================================================
        // DRIVEITEM VERSIONING
        // ========================================================================
        ["driveitem.versions.list"] = AccessRights.Read,                 // View file version history
        ["driveitem.versions.restore"] = AccessRights.Write,             // Restore previous version

        // ========================================================================
        // DRIVEITEM ADVANCED OPERATIONS
        // ========================================================================
        ["driveitem.search"] = AccessRights.Read,                        // Search for items
        ["driveitem.delta"] = AccessRights.Read,                         // Track changes (sync)
        ["driveitem.follow"] = AccessRights.Read,                        // Follow item for updates
        ["driveitem.unfollow"] = AccessRights.Read,                      // Unfollow item
        ["driveitem.thumbnails.get"] = AccessRights.Read,                // Get thumbnail images
        ["driveitem.createuploadsession"] = AccessRights.Write | AccessRights.Create,  // Large file upload

        // ========================================================================
        // DRIVEITEM COMPLIANCE & GOVERNANCE
        // ========================================================================
        ["driveitem.sensitivitylabel.get"] = AccessRights.Read,          // Get sensitivity label
        ["driveitem.sensitivitylabel.assign"] = AccessRights.Write,      // Assign sensitivity label
        ["driveitem.retentionlabel.get"] = AccessRights.Read,            // Get retention label
        ["driveitem.retentionlabel.set"] = AccessRights.Write,           // Set retention label
        ["driveitem.lock"] = AccessRights.Write,                         // Lock as record
        ["driveitem.unlock"] = AccessRights.Write,                       // Unlock record

        // ========================================================================
        // DRIVEITEM COLLABORATION
        // ========================================================================
        ["driveitem.checkin"] = AccessRights.Write,                      // Check in file
        ["driveitem.checkout"] = AccessRights.Write,                     // Check out file

        // ========================================================================
        // CONTAINER CRUD OPERATIONS
        // ========================================================================
        ["container.list"] = AccessRights.Read,                          // List all containers
        ["container.create"] = AccessRights.Create | AccessRights.Write, // Create new container
        ["container.get"] = AccessRights.Read,                           // Get container details
        ["container.update"] = AccessRights.Write,                       // Update container properties
        ["container.delete"] = AccessRights.Delete,                      // Soft delete container

        // ========================================================================
        // CONTAINER LIFECYCLE
        // ========================================================================
        ["container.activate"] = AccessRights.Write,                     // Activate container
        ["container.restore"] = AccessRights.Write | AccessRights.Create,// Restore deleted container
        ["container.permanentdelete"] = AccessRights.Delete,             // Permanently delete container
        ["container.lock"] = AccessRights.Write,                         // Lock container
        ["container.unlock"] = AccessRights.Write,                       // Unlock container

        // ========================================================================
        // CONTAINER PERMISSIONS
        // ========================================================================
        ["container.permissions.list"] = AccessRights.Read,              // List container permissions
        ["container.permissions.add"] = AccessRights.Share,              // Add container permissions
        ["container.permissions.update"] = AccessRights.Share,           // Update container permissions
        ["container.permissions.delete"] = AccessRights.Share,           // Delete container permissions

        // ========================================================================
        // CONTAINER CUSTOM PROPERTIES
        // ========================================================================
        ["container.customproperties.list"] = AccessRights.Read,         // List custom properties
        ["container.customproperties.add"] = AccessRights.Write,         // Add custom property
        ["container.customproperties.update"] = AccessRights.Write,      // Update custom property
        ["container.customproperties.delete"] = AccessRights.Write,      // Delete custom property

        // ========================================================================
        // CONTAINER ADDITIONAL OPERATIONS
        // ========================================================================
        ["container.drive.get"] = AccessRights.Read,                     // Get associated drive
        ["container.columns.list"] = AccessRights.Read,                  // List columns (metadata schema)
        ["container.recyclebin.settings.update"] = AccessRights.Write,   // Update recycle bin settings
        ["container.recyclebin.items.list"] = AccessRights.Read,         // List recycle bin items
        ["container.recyclebin.items.restore"] = AccessRights.Write,     // Restore from recycle bin
        ["container.recyclebin.items.delete"] = AccessRights.Delete,     // Delete from recycle bin

        // ========================================================================
        // LEGACY/COMPATIBILITY OPERATIONS (Business-level names)
        // These map to the new Graph API operations above but use friendlier names
        // ========================================================================
        ["preview_file"] = AccessRights.Read,                            // → driveitem.preview
        ["download_file"] = AccessRights.Write,                          // → driveitem.content.download
        ["upload_file"] = AccessRights.Write | AccessRights.Create,      // → driveitem.content.upload
        ["replace_file"] = AccessRights.Write,                           // → driveitem.content.replace
        ["delete_file"] = AccessRights.Delete,                           // → driveitem.delete
        ["read_metadata"] = AccessRights.Read,                           // → driveitem.get
        ["update_metadata"] = AccessRights.Write,                        // → driveitem.update
        ["share_document"] = AccessRights.Share,                         // → driveitem.createlink
        ["create_container"] = AccessRights.Create | AccessRights.Write, // → container.create
        ["delete_container"] = AccessRights.Delete,                      // → container.delete

        // ========================================================================
        // RECORD-SCOPED OPERATIONS (unified-access-control-r2 task 003 · spec FR-03)
        // ========================================================================
        // Findings A-3 / A-20: each string below is passed by a LIVE authorization filter but was
        // absent from this table, so OperationAccessRule.EvaluateAsync:35-46 denied it as
        // "unknown_operation" for every caller regardless of rights — an unconditional 403 on the
        // finance surface, the Office save path, and three document read routes.
        //
        // Rights are least-privilege against the resource the FILTER actually authorizes, which is
        // not always the record being written:

        // "read" — DocumentAuthorizationFilter (FileAccessEndpoints.cs:118 eml-render),
        // DataverseDocumentsEndpoints.cs:443, ChatDocumentEndpoints.cs:915. Resource = the document.
        ["read"] = AccessRights.Read,

        // "finance.read" — Read on the PARENT record (sprk_matters / sprk_projects) named by the route or
        // the query, evaluated through the entity-generic path (GetCallerRecordAccessAsync). Used by
        // FinanceAuthorizationFilter on: GET /api/finance/matters/{matterId}/summary, GET
        // /api/finance/invoices/search (query matterId, REQUIRED), and the four recalculate routes —
        // POST /api/finance/{matters|projects}/{id}/recalculate and POST /api/{matters|projects}/{id}/
        // recalculate-grades. Resource = the matter or project. (Corrected by task 130, defect C8: this
        // comment used to say "matter / document / invoice id", describing a route→query fallback chain
        // that evaluated every one of those ids against sprk_documents — which is why the summary route
        // denied every caller. That chain is deleted; each route now names its one resource.)
        ["finance.read"] = AccessRights.Read,

        // "finance.confirm" — Write on the request-BODY DocumentId of POST /api/finance/invoice-review/
        // confirm and /reject, through the document path (AuthorizeAsync). Both MUTATE the document's own
        // state (review status → Confirmed / RejectedNotInvoice), so Write is the requirement. NOT Create
        // on the document: confirm creates an sprk_invoice, which is a DIFFERENT entity. The caller's
        // Create privilege on sprk_invoice was consulted for confirm (owner decision G5, 2026-10-01) until
        // ebilling-r1 task 050c (EB-D-264): confirm now asks what the manual internal submission asks
        // ("finance.submit_invoice" on the core record, "finance.attach_invoice" on the firm) and no table privilege.
        ["finance.confirm"] = AccessRights.Write,

        // "finance.attach_invoice" — AppendTo on each PARENT record the new sprk_invoice's own lookups point
        // at: the body MatterId (sprk_matters, sprk_invoice.sprk_matter) and VendorOrgId
        // (sprk_organizations, sprk_invoice.sprk_vendororg). Added by task 130 (defect C8). AppendTo, not
        // Write: attaching a child to a parent is the right Dataverse itself demands of the parent ("other
        // records can be attached to this record"), and Write does not imply it — the same reasoning as
        // "entity.associate_document" below. A separate key rather than reusing that one because it names an
        // OFFICE document being associated to an entity; reusing it here would misdescribe the operation in
        // every deny log. (Until 2026-10-01 this key was also asked of the DOCUMENT; the live schema puts the
        // lookup on the document instead — see "finance.link_invoice".)
        ["finance.attach_invoice"] = AccessRights.AppendTo,

        // "finance.submit_invoice" — Read AND AppendTo on the CORE record (sprk_matters / sprk_projects /
        // sprk_workassignments) named by the route of POST /api/finance/{core}/{id}/invoice-submissions (ebilling-r1
        // task 044, FR-17 internal channel, D-24). The application then writes a new sprk_document and
        // sprk_invoicesubmission whose lookups point AT the core record, so AppendTo is the "finance.attach_invoice"
        // reasoning; Read because the receipt and the status route surface the record's submission to its submitter
        // (the "analysis.attach" reasoning). A separate key so deny logs name the operation.
        ["finance.submit_invoice"] = AccessRights.Read | AccessRights.AppendTo,

        // "ebilling.invoice.decide" — Write on the INVOICE named by the route (sprk_invoices, route invoiceId) of the Invoice Review
        // line-decision routes: POST /api/finance/invoices/{invoiceId}/lines/{lineId}/decision, .../lines/decisions and
        // .../lines/accept-clean (ebilling-r1 task 100, FR-31, D-77: any user with Write on the invoice decides its lines, not only the
        // eligible approvers). Deciding a line changes the invoice's lines and totals, which is a Write on the invoice (the
        // "finance.confirm" reasoning); a Read-only viewer cannot decide. Tasks 101-104 (corrections, adjustments, approval, reject /
        // return) reuse this one key for their invoice-level writes, and so does Add line (task 164,
        // POST /api/finance/invoices/{invoiceId}/lines, EB-D-188). A separate key from "finance.confirm" (which names a DOCUMENT) so a
        // deny log names the act.
        ["ebilling.invoice.decide"] = AccessRights.Write,
        // "ebilling.submission.decide" — Read AND Write on the SUBMISSION (sprk_invoicesubmissions) named by the route of
        // POST /api/finance/submissions/{submissionId}/override and /return (ebilling-r1 task 105, FR-19, FR-37, D-24, D-73). Both
        // decide a blocked internal submission: the application then sets the submission's status and reason code and files a Decision
        // Record under its invoice, so the caller must be able to change the submission (Write) and see it (Read). D-73: Return needs only
        // this (no privilege); Override needs this AND the "eBilling Override" table privilege, which the service asks of the caller
        // separately (EbillingOverridePrivilege). A separate key so deny logs name the act.
        ["ebilling.submission.decide"] = AccessRights.Read | AccessRights.Write,
        // "ebilling.record.override" — Write AND AppendTo on the CORE RECORD (sprk_matters / sprk_projects / sprk_workassignments) named by
        // the route of /api/finance/{matters|projects|workassignments}/{recordId}/procedure-assignments and .../rule-overrides/exclude
        // (ebilling-r1 task 089b, procedure model 5.1 F1-c, 6.2, 6.3). Assigning, pinning or excluding a Procedure, or excluding a rule,
        // changes how that record's invoices are checked (Write on the record), and the application then creates a row whose lookup
        // attaches it TO the record (AppendTo, the "finance.submit_invoice" reasoning). Task 089c's change-rule and remove routes reuse it.
        // A separate key so deny logs name the act.
        ["ebilling.record.override"] = AccessRights.Write | AccessRights.AppendTo,
        // "ebilling.invoice.assign_firm" — Write on the INVOICE (sprk_invoices, route invoiceId) of POST /api/finance/invoices/{invoiceId}/firm
        // (ebilling-r1 task 095d-1b, notes/095c-from-email-firm-optional.md 16.4): Set firm on a held no-firm invoice. The application then
        // writes the invoice's firm, tracking number and hold, and renames its lines, approval and files, so the caller must be able to
        // change the invoice (the "ebilling.invoice.decide" reasoning). The invoice also HOLDS the firm lookup (sprk_vendororg) this route
        // sets, and in Dataverse the row that holds a lookup needs Append, which Write does not imply (the "finance.link_invoice"
        // reasoning; uac-r2 review of #2822, F4). Known limit: the lines, approval and files also carry the firm lookup and are written
        // under the invoice's Write and Append, with no per-row check (the same rule as task 095g's R1). The firm in the body is asked
        // separately ("read" and "finance.attach_invoice"). Write and Append are existing rights: no new privilege or role. A separate
        // key so deny logs name the act.
        ["ebilling.invoice.assign_firm"] = AccessRights.Write | AccessRights.Append,
        // "ebilling.record.assign_firm" — Read, Write AND Append on the CORE RECORD (sprk_matters / sprk_projects / sprk_workassignments)
        // named by the route of POST /api/finance/core-records/{entityType}/{entityId}/firms when the body ADDS a firm (an add or a replace;
        // ebilling-r1 task 095g, EB-D-224). The application then sets an Assigned Law Firm lookup ON the record: Write for the column update,
        // and Append because the record HOLDS the lookup (the "finance.link_invoice" reasoning; Append is not implied by Write). Read because
        // every answer tells the caller about the record: its assigned firms by name, and whether a firm is on it (uac-r2 review of 095g).
        // All three come from ONE caller snapshot. The firm in the body is asked separately ("read" and "finance.attach_invoice"). A separate
        // key so deny logs name the act.
        ["ebilling.record.assign_firm"] = AccessRights.Read | AccessRights.Write | AccessRights.Append,
        // "ebilling.record.remove_firm" — Read AND Write on the CORE RECORD of the same route when the body only CLEARS a firm (ebilling-r1
        // task 095g): clearing a lookup sets nothing to attach, so Append is not asked. Read for the same reason as the add: the answer says
        // whether the named firm was on the record and lists its firms. A separate key so deny logs name the act.
        ["ebilling.record.remove_firm"] = AccessRights.Read | AccessRights.Write,

        // "analysis.attach" — Read AND AppendTo on each PARENT record a NEW app-created sprk_analysis will point
        // at: the document and the regarding matter/project of POST /api/ai/analysis/promote (body, or the
        // session's own document). Added by unified-access-control-r2 task 162 (G5, owner rounds 3b / 7 item 3 /
        // 9: check as the user, then the app writes). AppendTo for the "finance.attach_invoice" reasoning (the
        // new row's lookup attaches it to the parent); Read because the analysis then surfaces the parent's
        // metadata to its creator. A separate key so deny logs name the operation.
        ["analysis.attach"] = AccessRights.Read | AccessRights.AppendTo,

        // "finance.link_invoice" — Write AND Append on the body DocumentId of POST /api/finance/invoice-review/
        // confirm, through the entity-generic record path. Added by task 130 (owner decision G5, 2026-10-01).
        // The live schema has NO sprk_invoice → sprk_document lookup; the link is sprk_document.sprk_invoice,
        // so confirm WRITES the document's own lookup column. In Dataverse the record that HOLDS the lookup
        // needs Append ("this record can be attached to another"), not AppendTo, and Write for the column
        // update itself — the owner's "Write+Append on the document". Append is not implied by Write.
        ["finance.link_invoice"] = AccessRights.Write | AccessRights.Append,

        // "entity.associate_document" — EntityAccessFilter.cs:64, attached at OfficeEndpoints.cs:173
        // (POST /api/office/save). The authorized resource is the TARGET entity
        // ("{EntityType}:{EntityId}", e.g. a matter), and the operation attaches a document TO it.
        // In Dataverse that is AppendTo on the target ("other records can be attached to this
        // record"), not Write — saving an email to a matter does not modify the matter's own fields.
        //
        // ⚠️ First use of AppendTo in this table. Task 005 (FR-04, lifting the Read ceiling in
        // DataverseAccessDataSource.QueryUserPermissionsAsync:305-379) MUST map Dataverse's
        // AppendToAccess into the snapshot, or this route stays permanently 403 — a silent failure.
        // Recorded as an explicit obligation on task 005.
        ["entity.associate_document"] = AccessRights.AppendTo,

        // "event.attach_regarding" — Read AND AppendTo on the REGARDING record an sprk_event is filed under: the body
        // RegardingRecordType/RegardingRecordId of POST /api/v1/events. Added by unified-access-control-r2 task 159
        // (#1098). The event HOLDS the typed lookup; the record it points AT is the one being attached to, and
        // Dataverse asks AppendTo of that record ("other records can be attached to this record") — the
        // "finance.attach_invoice" reasoning. Not Write: filing an event under a matter does not modify the matter.
        // A separate key rather than "entity.associate_document" (which names an Office DOCUMENT being filed) or
        // "finance.attach_invoice" (which names an invoice): reusing either would misdescribe the act in every deny
        // log. Resource = the regarding record, in the entity set Dataverse's own metadata names for its type.
        // Why Read as well (#3181, owner D-3181, 2026-11-27): the create copies the regarding record's name and number
        // onto the new event (sprk_regardingrecordname / sprk_regardingrecordnumber, read app-only after this check), and
        // the caller then reads that event back. AppendTo does not imply Read, so a caller who may attach but not read the
        // record would learn its name and number. Requiring Read here proves the caller may see what is copied. The deny
        // is unchanged: the same 403 "insufficient_rights" with the one fixed detail, which names no right.
        ["event.attach_regarding"] = AccessRights.Read | AccessRights.AppendTo,
        // "memory.pin_matter" — AppendTo on the MATTER a pinned-memory item names: the body matterId of
        // POST /api/memory/pins and PUT /api/memory/pins/{pinId} (PinnedMemoryEndpoints.AuthorizePinMatterAsync).
        // Added by unified-access-control-r2 task 166 (findings S-43 / S-68). A pin carrying a matter id is not
        // private to its author: PinnedContextRepository.GetByMatterAsync returns every user's pins for the matter
        // and ContextBinder injects them into the prompt of everyone who chats on it as "authoritative context".
        // Writing one ATTACHES content to the matter, so it costs the same right Dataverse asks of a record other
        // records are attached to — AppendTo, not Write (pinning does not modify the matter's own fields) and not
        // Read (a reader of a matter is not thereby entitled to steer every colleague's AI context on it).
        // A separate key rather than "entity.associate_document": a pin is not a document, and two acts sharing a
        // key would make every deny log misdescribe one of them and couple their rights forever.
        // Resource = the matter, in sprk_matters, asked of the CALLER through CallerRecordAccessProbe.
        ["memory.pin_matter"] = AccessRights.AppendTo,

        // "project.link_matter" / "matter.link_project" — the two sides of PUT
        // /api/v1/child-records/sprk_project/{projectId}/matters/{matterId} (spaarkeai-mcp-bff-api-r3 task 028, FR-16; owner
        // 2026-12-13, ADR-002 path C): the Create Project and Create Matter wizards link an existing project and an existing
        // matter through the N:N sprk_Project_Matter_nn AS THE CALLER. The route carries RecordRouteAccessAuthorizationFilter
        // twice, once per record. The rule (Microsoft Learn, "Security roles and privileges for Dataverse",
        // https://learn.microsoft.com/power-platform/admin/security-roles-privileges, table privileges): "For many-to-many
        // relationships, a user must have Append privilege for both tables being associated or disassociated." The
        // sprk_Project_Matter_nn relationship is a symmetric N:N (SpaarkeMaster/Other/Relationships/sprk_Matter.xml), so the
        // side the association is written from does not change the right: BOTH the project and the matter cost Append (not
        // AppendTo, which is the one-to-many "attached TO a parent" right). Neither is Write: linking does not change either
        // record's own fields. Read is part of the right, as for "event.attach_regarding": a caller who may attach to a record
        // but not read it gets the filter's uniform 404, never a 403 that would confirm it exists. Two keys, not one, because the
        // filter decides one (record, operation) pair at a time and the two records are authorised separately; separate from
        // "entity.associate_document" / "event.attach_regarding" so a deny log names this act. Dataverse still decides the
        // write itself as the caller; a refusal there is the route's 403.
        ["project.link_matter"] = AccessRights.Read | AccessRights.Append,
        ["matter.link_project"] = AccessRights.Read | AccessRights.Append,

        // ========================================================================
        // RECORD-SCOPED MUTATION OPERATIONS (unified-access-control-r2 task 022)
        // ========================================================================
        // DocumentAuthorizationFilterExtensions.AddDocumentAuthorizationFilter's own <param> doc
        // reads: 'The operation being authorized (e.g., "read", "write", "delete")'. Task 003 added
        // "read"; "write" and "delete" were advertised by that contract but never registered. Every
        // ungated mutation route on the document surface therefore had no key to be gated WITH — and
        // attaching a filter with an unregistered string is not a no-op, it is an unconditional 403
        // for every caller (the incident recorded above). So these land BEFORE any filter uses them.
        //
        // Naming follows task 003's record-scoped convention (bare names, resource = the Dataverse
        // record named by the route), NOT the driveitem.*/container.* Graph-shaped families above.
        // These filters authorize an sprk_document ROW; driveitem.delete authorizes an SPE item. The
        // rights happen to coincide, but reusing a driveitem.* key here would misdescribe the
        // resource, and the legacy delete_file/download_file aliases already show what happens when
        // one table carries two conventions for the same act.
        //
        // ⚠️ BOTH depend on RetrievePrincipalAccess being live. DataverseAccessDataSource's fallback
        // probe (QueryReadAccessByProbeAsync) caps rights at Read by construction, so on an RPA
        // outage every "write"/"delete" gate denies. That is the correct fail-closed direction and
        // the same trade task 008 accepted deliberately for the delegation gate — but it does mean
        // these routes are unavailable, not merely degraded, if RPA is misconfigured. Live RPA
        // verification is owned by task 034; see the RPA-FALLBACK log marker.

        // "write" — mutation of the authorized record's own fields, and the checkout family, which mints an
        // EDITABLE url and moves the record's lock state. (Its first consumer, PUT /api/v1/documents/{id}, is the Compose
        // re-file since unified-access-control-r2 task 147; task 166 S-36 made it refuse the SPE pointer fields, and task
        // 146 asks AppendTo on any new parent.)
        // Deliberately not Write|Create: these change an existing row, they do not create one.
        ["write"] = AccessRights.Write,

        // "delete" — destruction of the authorized record. Delete alone, not Delete|Write: Dataverse
        // models these as independent rights and a principal holding Delete without Write may still
        // legitimately destroy. Requiring both would deny that caller for no security gain.
        ["delete"] = AccessRights.Delete,

        // ========================================================================
        // RECORD-SCOPED SHARING OPERATION (unified-access-control-r2 task 072)
        // ========================================================================
        // "share" — minting a shareable credential for the authorized record. Its first consumer,
        // POST /api/documents/{documentId}/share-link, was RETIRED 2026-10-16 (unified-access-control-r2, #1350:
        // Graph refuses createLink in SPE containers); no route asks for "share" today. The key stays so the
        // right is already decided if a record-scoped share act returns. The right is NOT a judgement call: this table
        // already answers it twice for the same act — "driveitem.createlink" (Share) and its legacy alias
        // "share_document" (Share). Task 072 follows that precedent rather than re-deriving it, and it
        // matches Graph's own permission model for driveitem.createLink.
        //
        // Why a BARE name and not simply reusing "driveitem.createlink": the resource differs. The
        // driveitem.* family authorizes an SPE item; DocumentAuthorizationFilter authorizes an
        // sprk_document ROW, which is the record-scoped convention established by task 003 and spelled
        // out above ("reusing a driveitem.* key here would misdescribe the resource"). The rights
        // coincide; the subject does not.
        //
        // Why Share and not Read — the eight sibling routes on this group carry "read": those routes
        // return content TO AN AUTHENTICATED CALLER the platform can still identify and revoke. This one
        // mints a URL that outlives revocation and, for anonymous scope, is openable by parties with no
        // Spaarke identity at all. Reading a document and publishing a durable handle to it are different
        // acts, and Dataverse models the second as Share.
        //
        // ⚠️ Same RPA dependency as "write"/"delete" above: DataverseAccessDataSource's fallback probe
        // (QueryReadAccessByProbeAsync) caps rights at Read by construction, so on a RetrievePrincipalAccess
        // outage every "share" gate denies, so the act is unavailable rather than degraded.
        // That is the correct fail-closed direction and the same trade tasks 008/022 accepted; it is
        // recorded here so the behaviour is not mistaken for a bug. Watch the RPA-FALLBACK log marker.
        ["share"] = AccessRights.Share
    };

    /// <summary>
    /// Gets the required AccessRights for a given SPE/Graph API operation.
    /// </summary>
    /// <param name="operation">Operation name (e.g., "driveitem.content.download", "container.create")</param>
    /// <returns>Required AccessRights flags</returns>
    /// <exception cref="ArgumentException">Thrown if operation is unknown</exception>
    public static AccessRights GetRequiredRights(string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation, nameof(operation));

        if (_operationRequirements.TryGetValue(operation, out var rights))
        {
            return rights;
        }

        throw new ArgumentException($"Unknown operation '{operation}'. Valid operations: {string.Join(", ", _operationRequirements.Keys)}", nameof(operation));
    }

    /// <summary>
    /// Checks if a user has the required rights for an operation.
    /// Uses bitwise AND to check if all required flags are present.
    /// </summary>
    /// <param name="userRights">User's current AccessRights (from AccessSnapshot)</param>
    /// <param name="operation">Operation to check (e.g., "driveitem.content.download")</param>
    /// <returns>True if user has all required rights; false otherwise</returns>
    /// <example>
    /// <code>
    /// // User with Read only
    /// var userRights = AccessRights.Read;
    /// HasRequiredRights(userRights, "driveitem.preview");           // → true (Read is sufficient)
    /// HasRequiredRights(userRights, "driveitem.content.download");  // → false (needs Write)
    ///
    /// // User with Read + Write
    /// var userRights = AccessRights.Read | AccessRights.Write;
    /// HasRequiredRights(userRights, "driveitem.content.download");  // → true (has Write)
    /// HasRequiredRights(userRights, "driveitem.delete");            // → false (needs Delete)
    ///
    /// // User with Write + Create
    /// var userRights = AccessRights.Write | AccessRights.Create;
    /// HasRequiredRights(userRights, "driveitem.content.upload");    // → true (has both)
    /// </code>
    /// </example>
    public static bool HasRequiredRights(AccessRights userRights, string operation)
    {
        var required = GetRequiredRights(operation);

        // Bitwise AND check: (userRights & required) == required
        // This ensures ALL required flags are present in userRights
        return (userRights & required) == required;
    }

    /// <summary>
    /// Gets the missing AccessRights needed for an operation.
    /// Useful for generating detailed error messages.
    /// </summary>
    /// <param name="userRights">User's current AccessRights</param>
    /// <param name="operation">Operation to check</param>
    /// <returns>AccessRights flags that are missing; None if user has all required rights</returns>
    /// <example>
    /// <code>
    /// var userRights = AccessRights.Read;
    /// var missing = GetMissingRights(userRights, "driveitem.content.download");
    /// // → AccessRights.Write (user has Read but needs Write)
    ///
    /// var missing2 = GetMissingRights(userRights, "driveitem.content.upload");
    /// // → AccessRights.Write | AccessRights.Create (missing both)
    /// </code>
    /// </example>
    public static AccessRights GetMissingRights(AccessRights userRights, string operation)
    {
        var required = GetRequiredRights(operation);

        // XOR to find what's required but not present
        // Then AND with required to isolate only the missing required rights
        return required & ~userRights;
    }

    /// <summary>
    /// Gets all supported operations grouped by category.
    /// </summary>
    /// <returns>Dictionary of category → operation names</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> GetOperationsByCategory()
    {
        return new Dictionary<string, IReadOnlyList<string>>
        {
            ["DriveItem - Metadata"] = _operationRequirements.Keys.Where(k => k.StartsWith("driveitem.") && (k.Contains(".get") || k.Contains(".update") || k.Contains(".list.children"))).ToList(),
            ["DriveItem - Content"] = _operationRequirements.Keys.Where(k => k.Contains(".content.") || k.Contains(".preview")).ToList(),
            ["DriveItem - File Management"] = _operationRequirements.Keys.Where(k => k.Contains(".create.") || k.Contains(".move") || k.Contains(".copy") || k.Contains(".delete")).ToList(),
            ["DriveItem - Sharing"] = _operationRequirements.Keys.Where(k => k.Contains(".createlink") || k.Contains(".permissions.")).ToList(),
            ["DriveItem - Versioning"] = _operationRequirements.Keys.Where(k => k.Contains(".versions.")).ToList(),
            ["DriveItem - Advanced"] = _operationRequirements.Keys.Where(k => k.Contains(".search") || k.Contains(".delta") || k.Contains(".follow") || k.Contains(".thumbnails") || k.Contains(".uploadsession")).ToList(),
            ["DriveItem - Compliance"] = _operationRequirements.Keys.Where(k => k.Contains("label") || k.Contains(".lock") || k.Contains(".unlock")).ToList(),
            ["DriveItem - Collaboration"] = _operationRequirements.Keys.Where(k => k.Contains(".checkin") || k.Contains(".checkout")).ToList(),
            ["Container - CRUD"] = _operationRequirements.Keys.Where(k => k.StartsWith("container.") && !k.Contains(".") || (k.Contains(".list") || k.Contains(".create") || k.Contains(".get") || k.Contains(".update") || k.Contains(".delete")) && !k.Contains("permissions") && !k.Contains("custom") && !k.Contains("recycle")).ToList(),
            ["Container - Lifecycle"] = _operationRequirements.Keys.Where(k => k.Contains(".activate") || k.Contains(".restore") || k.Contains(".permanentdelete") || k.Contains(".lock") || k.Contains(".unlock")).ToList(),
            ["Container - Permissions"] = _operationRequirements.Keys.Where(k => k.StartsWith("container.permissions.")).ToList(),
            ["Container - Custom Properties"] = _operationRequirements.Keys.Where(k => k.StartsWith("container.customproperties.")).ToList(),
            ["Container - Additional"] = _operationRequirements.Keys.Where(k => k.Contains(".drive.") || k.Contains(".columns.") || k.Contains(".recyclebin.")).ToList(),
            ["Legacy/Compatibility"] = _operationRequirements.Keys.Where(k => !k.Contains(".")).ToList()
        };
    }

    /// <summary>
    /// Gets all supported operations.
    /// </summary>
    /// <returns>Read-only collection of supported operation names</returns>
    public static IReadOnlyCollection<string> GetSupportedOperations()
    {
        return _operationRequirements.Keys.ToList().AsReadOnly();
    }

    /// <summary>
    /// Checks if an operation is supported.
    /// </summary>
    /// <param name="operation">Operation name to check</param>
    /// <returns>True if operation is defined; false otherwise</returns>
    public static bool IsOperationSupported(string operation)
    {
        return _operationRequirements.ContainsKey(operation);
    }

    /// <summary>
    /// Gets a human-readable description of the security requirement for an operation.
    /// </summary>
    /// <param name="operation">Operation name</param>
    /// <returns>Human-readable description (e.g., "Read", "Write and Create")</returns>
    public static string GetRequirementDescription(string operation)
    {
        var required = GetRequiredRights(operation);
        return GetAccessRightsDescription(required);
    }

    /// <summary>
    /// Converts AccessRights flags to a human-readable string ("Read, Write, ..."; "None" when empty).
    /// Display only. Public so the permissions endpoint shows the same text instead of keeping its own copy.
    /// </summary>
    public static string GetAccessRightsDescription(AccessRights rights)
    {
        if (rights == AccessRights.None)
        {
            return "None";
        }

        var parts = new List<string>();

        if (rights.HasFlag(AccessRights.Read)) parts.Add("Read");
        if (rights.HasFlag(AccessRights.Write)) parts.Add("Write");
        if (rights.HasFlag(AccessRights.Delete)) parts.Add("Delete");
        if (rights.HasFlag(AccessRights.Create)) parts.Add("Create");
        if (rights.HasFlag(AccessRights.Append)) parts.Add("Append");
        if (rights.HasFlag(AccessRights.AppendTo)) parts.Add("AppendTo");
        if (rights.HasFlag(AccessRights.Share)) parts.Add("Share");

        return string.Join(", ", parts);
    }
}
