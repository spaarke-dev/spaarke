using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Authentication;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using static Sprk.Bff.Api.Api.Rules.RulesEndpoints;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the IP module's route group, <c>/api/ip</c> (ADR-001), behind authorization on every route
/// (ADR-008; root CLAUDE.md §9) and for internal users only: the one shared filter (<see cref="RequireInternalCallerAsync"/>) is on this group and on
/// every other group under <c>/api/ip</c>, and answers 403 before anything about the request is read. IP records are CREATED through the shared child-records route
/// (<c>POST /api/v1/child-records/{table}</c>, <c>RecordCreationService</c> with the IP table rules), not here.
/// </summary>
/// <remarks>
/// <para><b>Routes.</b> <c>PATCH /api/ip/{table}/{id}/key-fields</c>: the typed key-field change (owner 2026-12-08, E1;
/// <see cref="IpKeyFieldChange"/>). <c>PATCH /api/ip/rights/{id}/stage</c>: the typed stage change (task 023, FR-14;
/// <see cref="IpStageChange"/>). <c>PATCH /api/ip/rights/{id}/base-date</c>: the typed base-date change (B4;
/// <see cref="IpBaseDateChange"/>). <c>GET /api/ip/rights/{id}/reinstatement</c> and <c>POST /api/ip/rights/{id}/reinstate</c>: the reinstatement of a
/// lapsed right and its preview (task 064; <see cref="IpStageChange"/>). <c>GET</c> and <c>POST /api/ip/renewals/{id}/close-period</c>: a person closes a renewal
/// period, and what the form shows before that (<see cref="IpRenewalByHand"/>). <c>GET</c> and <c>POST /api/ip/renewals/{id}/closed-by-mistake</c> and
/// <c>POST /api/ip/renewals/{id}/true-outcome</c>: a person states that such a period was closed by mistake, and records its true outcome. <c>GET</c> and
/// <c>POST /api/ip/renewals/{id}/decision</c>: a user may change the decision on a renewal period until it is paid or the right has lapsed. Later IP tasks add their routes to this group.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>ChildRecordEndpoints</c> (the create and re-file of child
/// records). Extension: its update core is the generic path the owner locked the key fields out of, so the typed change cannot
/// live there without becoming the second update pipeline the owner rejected (E1, option A3). Cost of doing nothing: no route
/// changes a right's office, number or family after create. The reinstatement pair (task 064): existing, the stage route; extension, its body and its
/// write have no place for the office's date, the fee and the Decision Record they need; cost of doing nothing, a lapsed right goes back to an active
/// stage with no record of the fee. The close of a renewal period: existing, the engine's close of a Task and the generic update; extension, the first knows no
/// period that is closed without its Task, and the second refuses the outcome columns; cost of doing nothing, a fee that another channel paid stays an open
/// period for good. The decision on a renewal period: existing, the engine's close of a Task and the close of a period; extension, the first needs an open Task
/// that asks for the decision, and the second ends the period; cost of doing nothing, a decision cannot be changed once its Task is closed.</para>
/// </remarks>
public static class IpEndpoints
{
    /// <summary>What each of the three routes that change a renewal period says of its answer's followUp.</summary>
    private const string FollowUpDescription =
        " In the 200, followUp says what the change left to do in the Tasks: null when nothing is left to say, never_planned (the period had no Task), ended_not_paid (the " +
        "period ended without payment), not_taken (the Tasks were not updated yet; send the same request again), not_confirmed (whether they were updated is not known; send " +
        "the same request again), switched_off (renewals are switched off, so no Task or next period was planned), task_closed (the Task for it has already been closed) or " +
        "unassigned (the Task was created for nobody). A word that is not known here means that something is left to do.";

    /// <summary>What the two routes of a period's decision say of followUp.</summary>
    private const string DecisionFollowUpDescription =
        " followUp: null, missing_tasks_daily_check (the next daily check adds the missing Tasks) or open_tasks_stay_open (the period's open Tasks stay open and are " +
        "cancelled by a person).";

    public static void MapIpEndpoints(this WebApplication app)
    {
        // Task 028: the read lookups the wizards fill their pickers from (their own group, /api/ip/lookups).
        app.MapIpLookupEndpoints();

        var group = app.MapGroup("/api/ip")
            .WithTags("IP")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization()
            .AddEndpointFilter(RequireInternalCallerAsync);

        group.MapPatch("/{table}/{id:guid}/key-fields", ChangeKeyFieldsAsync)
            .WithName("ChangeIpKeyFields")
            .WithSummary("Change the key fields of an IP right or family")
            .WithDescription("Changes a right's office, IP type, filing type, application or international number, or family, or " +
                "a family's IP type or first filing right: the fields every generic update refuses. Body: a JSON object of logical names (a lookup as a bare " +
                "GUID or null, the IP type as its choice value, a number as printed text or null). Read and written as the caller, but a change that gives a right another " +
                "family, parent, filing type or filing date is written by the application, in one transaction and on the version read, after the caller's own rights on the right, on each new " +
                "record it names and on the parent or family the right had (403 record_creation.denied; 503 when a question gets no answer; nothing is written; 500 ip_check_failed when Dataverse refuses " +
                "the transaction, or when the route of a filing type or the filing date of a parent cannot be determined; nothing is written). A parent that is the right itself or is filed below it is " +
                "400 ip_parent_not_possible; a parent whose own parents can't be followed to the top, or are more than 20 with it, is 500 ip_check_failed; nothing is written. A right that is the first filing right of the family it would leave is 409 ip_first_filing_of_family; when the family it would leave changed since it was read, 409 ip_change_conflict; nothing is written. With another parent or family the right's owner is " +
                "settled in the same request: 403 record_creation.denied when the caller may not make the change, 409 with reasonCode record_owner_unsettled when it was not settled after the write " +
                "(the change may or may not be saved; reload the record). For a right, " +
                "the caller's Write on it is confirmed first (403 record_creation.denied; 503 when a question gets no answer), then its stored status " +
                "(500 ip_check_failed when it cannot be confirmed; 409 ip_change_conflict when the right changed); " +
                "every IP check runs on the row as it will be and the identity number is derived again. A duplicate identity is 409 " +
                "ip_identity_duplicate. A new filing type on a right in an active stage needs the base date its creating Action code names, " +
                "already on the right (400 ip_base_date_required; set it first through PATCH /api/ip/rights/{id}/base-date). A right on a phase " +
                "route takes the filing date recorded on its PCT application, in the same write (400 ip_filing_date_not_pct for another one named here), and a " +
                "validation or a unitary patent the one recorded on its European patent (400 ip_filing_date_not_european); " +
                "with none recorded, sprk_filingdate (yyyy-MM-dd or null) is sent beside a filing type that enters or leaves those routes (400 " +
                "ip_filing_date_required_with_type), and on a phase route is before the national-phase entry date (400 ip_filing_date_is_entry_date, " +
                "ip_filing_date_after_entry). sprk_filingdate is taken only with a filing type or parent change. Changing the parent or filing type " +
                "of a right on a phase route needs its PCT application to be open to the caller (400 ip_filing_date_from_pct), and of a validation or a unitary " +
                "patent its European patent (400 ip_filing_date_from_european). A right whose creating " +
                "Action runs from the filing date gets no other one here (400 ip_filing_date_has_action), unless the new filing type's creating Action " +
                "code is another one, or a validation gets another European patent and nothing else changes: then its Action takes the new date in the same transaction. " +
                "503 ip_save_not_confirmed: the change may be saved; reload the record. Answers 204, or 200 with notices (a code and a sentence each) when the change is saved and there is something to " +
                "check: ip_filing_type.action_left (the Action and Tasks of the earlier filing type stay and aren't recalculated), " +
                "ip_filing_type.action_deleted_earlier (the Action for this filing type was deleted earlier and is recorded by hand), " +
                "ip_filing_type.action_not_created (no Action was created for the new filing type) and " +
                "ip_filing_type.action_other_date (the Action of this filing type runs from another date than the right has; the date is set again on " +
                "the base-date route), and, when a right that is a PCT application or a European patent afterwards gets another filing date, " +
                "ip_filing_date.others_follow and ip_filing_date.tasks_keep_dates. While the setting Ip:PctFilingDateCorrection:Enabled is off, replacing or clearing the filing date of a right " +
                "that is a PCT application or a European patent before or after the change is 503 ip_pct_filing_date_not_available; the first filing date of a right that holds none is saved, without these two notices. " +
                "409 ip_filing_type_has_action, when that rule is on: the Action of the earlier filing type is deleted first; nothing is saved. " +
                "Another family, parent, filing type or filing date of a right is recorded for the follow-up before it is saved; when that can't be done nothing is " +
                "saved (503 ip_change_not_available, 500 ip_check_failed). A family's first filing right (sprk_firstfilingrightid) is one of the family's own rights, or null for none: it needs the " +
                "caller's Write on the family (403 record_creation.denied) and Read on the right (404 ip_record_not_found for a right that can't be read, does not exist or is not active; 400 " +
                "ip_first_filing_other_family for a right of another family; 503 when a question gets no answer), and is written as the caller on the version of the family read first (409 ip_change_conflict " +
                "when it changed). A refusal writes nothing.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<IpKeyFieldChange.KeyChangeNotices>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 035 (DEF-6): the typed party change; the columns the party rules decide on are fixed after create on the generic paths.
        group.MapPatch("/{table}/{id:guid}/party", ChangePartyAsync)
            .WithName("ChangeIpParty")
            .WithSummary("Change an inventor link or ownership row")
            .WithDescription("Changes an inventor link's order or share, or an ownership row's owner (organisation or contact), share, " +
                "from-date or to-date: the columns the party rules decide on, which every generic update refuses. Body: a JSON object of " +
                "logical names (a lookup as a bare GUID or null, a share as a number, a date as yyyy-MM-dd). The target (right or family) " +
                "never changes: delete the row and create it again. Read and written as the caller; the party rules and the inventor-order " +
                "rule run on the row as it will be, and the row stops following the family (sprk_inheritedfromfamily is cleared). " +
                "A duplicate order is 400 ip_inventor_order_duplicate.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        // Task 025: the one BFF delete of an IP link; every generic delete path refuses the table (GenericDeleteOnlyRefused).
        group.MapDelete("/iprightlinks/{id:guid}", DeleteLinkAsync)
            .WithName("DeleteIpRightLink")
            .WithSummary("Delete an IP link")
            .WithDescription("Deletes one link (sprk_iprightlink) as the caller, unless it is a link the right's filing type requires and the " +
                "right is not Planned: that is 400 ip_required_link_missing and nothing is deleted. A link, or a right, the caller cannot " +
                "read is 404. A link is retyped by deleting it and creating another; its type is fixed after create.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Task 023: the typed stage change (FR-14); the lifecycle is derived, never written.
        group.MapPatch("/rights/{id:guid}/stage", ChangeStageAsync)
            .WithName("ChangeIpRightStage")
            .WithSummary("Move an IP right to another stage")
            .WithDescription("Moves a right to the stage the body names; the lifecycle and the ST.27 state and stage are derived from the " +
                "stage row (the state of a Closed right from the closed-reason row) and never written directly. Body: sprk_stageid " +
                "(required), sprk_closedreasonid (a closing stage needs one), and optionally sprk_approvedbyuserid or " +
                "sprk_approvedbycontactid and sprk_approvedtofileon. A move to Approved to file stamps the acting user and today when " +
                "none is given. A move out of Planned needs the right's filing date or national-phase entry date (400 ip_base_date_required " +
                "and nothing written, unless it is a close or the filing type's creating Action code is NONE) and a filing type (400 ip_filing_type_required). The right is read as the caller, and their Write and Append on it are confirmed as the caller before any rule, and its stored status is confirmed (500 ip_check_failed when it cannot be); the classification and status checks run on the right as it will be. " +
                "A close without a reason is 400 ip_close_without_reason. A close for a non-routine reason (abandoned, withdrawn, " +
                "surrendered, stop prosecution) is written with its Decision Record in one transaction, and so are a close for any other reason, another closing stage or closed reason of a closed " +
                "right, and a reopening; the same stage and reason again is 204 and writes nothing. None of them takes the approval columns, and a reopening to " +
                "Approved to file is refused (400, nothing written). A right that is closed as lapsed is moved to an " +
                "active stage only by a reinstatement, once that is available (400 ip_stage.reinstatement_required), and so is one given another closed reason although its renewals " +
                "show a lapse (404 ip_record_not_found without the rights on those renewals, 503 ip_reinstatement.history_unreadable when they cannot be read). Before any write the caller's AppendTo on " +
                "the stage, the closed reason and the approver is confirmed as the caller. A question about the caller (who they are, their Write and Append on the right, " +
                "an AppendTo) that Dataverse does not answer is 503 record_creation.dataverse and nothing is written. A permission that is refused is 403 " +
                "record_creation.denied; an approver who is not found or not available to the caller is 404 " +
                "ip_record_not_found. The change is written by Spaarke, conditional on the version read (409 ip_change_conflict when the " +
                "right changed in between); 500 ip_save_not_confirmed when it could not be confirmed: reload before trying again.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 064 slice R1a: the reinstatement of a right closed as lapsed, and its preview.
        group.MapGet("/rights/{id:guid}/reinstatement", PreviewReinstatementAsync)
            .WithName("PreviewIpRightReinstatement")
            .WithSummary("What a reinstatement of a lapsed IP right would record")
            .WithDescription("Internal users only. For a right that is closed as lapsed (400 ip_reinstatement.not_lapsed otherwise). Query: reinstatedOn, the date of the " +
                "office's decision (yyyy-MM-dd; not in the future, not before the right's filing date or national-phase entry date, and not before the " +
                "due date of the lapsed period: 400 ip_reinstatement.invalid). Answers the lapsed renewal period (null when none is found), its due date, " +
                "whether it is still open, whether the right has renewal rows for design items, and the right's row version. Writes nothing. The " +
                "caller's Write and Append on the right are confirmed as the caller first (403 record_creation.denied when refused; 503 record_creation.dataverse when who " +
                "they are or those rights get no answer); then 409 ip_reinstatement.not_available, " +
                "before anything else is read, until the rules engine takes a reinstatement. Then 404 ip_record_not_found without Read on the right's renewals. A renewal history that " +
                "cannot be read is 503 ip_reinstatement.history_unreadable.")
            .Produces<IpStageChange.ReinstatementPreview>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/rights/{id:guid}/reinstate", ReinstateAsync)
            .WithName("ReinstateIpRight")
            .WithSummary("Reinstate a lapsed IP right")
            .WithDescription("Internal users only. Puts a right that is closed as lapsed back in an active stage and records the decision, both in one transaction. Body: " +
                "stageId (an active stage, not Will lapse), reinstatedOn (as for the preview), fee (PAID, NOT_PAID or NOT_APPLICABLE), feeDate (the paid date with PAID; " +
                "the date to pay by or follow up with NOT_PAID), feeDateKind (PAY_BY or FOLLOW_UP, with NOT_PAID only), shownLapsedPeriod (the " +
                "period the preview answered, null when none was found) and rowVersion (the version the preview answered). Every check of the stage " +
                "change runs first, as the caller; a question about the caller (who they are, their Write and Append on the right, an AppendTo) that " +
                "Dataverse does not answer is 503 record_creation.dataverse and nothing is written. Until the rules engine takes a reinstatement the answer after the caller's access is 409 " +
                "ip_reinstatement.not_available, for a repeat too, and nothing is read of the right's renewals or records. Then 404 ip_record_not_found without Read on the right's renewals. A lapsed period that is no longer the one shown is 409 ip_reinstatement.period_changed, and a right " +
                "that changed is 409 ip_change_conflict. The same request sent again by the same person answers 204 and writes nothing; any other " +
                "request for the same version is 409 ip_reinstatement.already_reinstated. 500 ip_reinstatement.not_confirmed: the right may already be " +
                "reinstated; send the same request again, which never records it twice. 503 ip_reinstatement.record_unreadable: whether it is already " +
                "reinstated could not be read; try again later.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // B4 (owner rule 2026-12-17, uac-r2 option (b)): the typed base-date change; the two base dates are fixed after create on the generic paths.
        group.MapPatch("/rights/{id:guid}/base-date", ChangeBaseDateAsync)
            .WithName("ChangeIpRightBaseDate")
            .WithSummary("Set, correct or clear an IP right's base dates")
            .WithDescription("Changes a right's filing date and/or national-phase entry date: the base dates every generic update refuses. Body: " +
                "sprk_filingdate and/or sprk_nationalphaseentrydate, each a date as yyyy-MM-dd (1753-01-01 or later) or null to clear it. The filing " +
                "date of a right on a phase route is the one recorded on its PCT application (400 ip_filing_date_not_pct; 400 ip_filing_date_from_pct " +
                "for a caller who can't open it), or with none recorded a day before the entry date (400 ip_filing_date_is_entry_date, " +
                "ip_filing_date_after_entry). That of a validation or a unitary patent is the one recorded on its European patent (400 " +
                "ip_filing_date_not_european; 400 ip_filing_date_from_european for a caller who can't open it), or with none recorded any date. Any other date may be set or corrected. Clearing the date the right's filing type's creating Action code needs while the right is in an active stage " +
                "(neither Planned nor Closed) is 400 ip_base_date_required and nothing is written; clearing the other date is allowed; a right with " +
                "no filing type is 400 ip_filing_type_required; a code that cannot be read or names no known date is 500 ip_check_failed. The right " +
                "is read and the code read as the caller, Write on the right is checked as the caller (403 when denied), its stored status is confirmed (500 ip_check_failed when it cannot be), and the dates are written " +
                "by the application, conditional on the version read (409 ip_change_conflict when the right changed in between). When the change sets " +
                "the date the filing type's code names and the right has a creating Action, that Action's base date is set to the same date in " +
                "the same transaction (both or neither; an Action the application did not write for this right is 500 ip_check_failed, nothing " +
                "written). Another filing date or entry date, or another base date of that Action while both dates stay, is recorded for the follow-up in that same transaction; when that can't be done nothing is written (503 " +
                "ip_change_not_available, 500 ip_check_failed). While the setting Ip:PctFilingDateCorrection:Enabled is off, replacing or clearing the filing date of a PCT application or a European patent is 503 " +
                "ip_pct_filing_date_not_available; the first filing date of one that holds none is saved and answers 204, and no other right is changed. On, the rights directly below that take their filing date from it (of a PCT application the national and regional " +
                "phase rights, of a European patent the validations and the unitary patent), that the caller can read and that hold the earlier date or none, get the " +
                "new one, a validation together with its creating Action's base date, and the answer is 200: rights (id, and outcome FOLLOWED, OTHER_DATE for a right that holds another date and is " +
                "not changed, or NOT_YET for one the follow-up still comes to) and notices (a code and a sentence each), always ip_filing_date.others_follow and " +
                "ip_filing_date.tasks_keep_dates. An Action that was created while the date was being changed is given the new date after it; when that can't be done the " +
                "answer is 200 too, with the notice ip_filing_type.action_other_date. ip_save_not_confirmed: the change may be saved; reload the record. Every other change answers 204.")
            .Produces(StatusCodes.Status204NoContent)
            .Produces<IpPctFilingDateCorrection.CorrectionAnswer>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Close a renewal period by hand, slice S5. The route names the renewal; the caller's rights are asked on the renewal's right.
        group.MapGet("/renewals/{id:guid}/close-period", PreviewClosePeriodAsync)
            .WithName("PreviewIpRenewalClosePeriod")
            .WithSummary("What closing a renewal period by hand would do")
            .WithDescription("Internal users only, with Read on the renewal's right and its renewals, and Write on this one (404 ip_record_not_found when the renewal is not there or the caller " +
                "does not have those rights; 503 ip_renewal_access_not_checked when that could not be checked). 503 ip_renewal_close_not_available when no period is closed by hand here " +
                "now. Answers the period, its due date, the last day the fee can be paid, the current outcome, the row version, each answer with whether it can be " +
                "given now, and what stands in the way (a code and a text; null when the period can be closed). The period's open Tasks are closed with it. " +
                "Writes nothing. 503 ip_renewal_tasks_unreadable when it cannot be told whether a Task of the period is being closed.")
            .Produces<IpRenewalByHand.PeriodClosePreview>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/renewals/{id:guid}/close-period", ClosePeriodAsync)
            .WithName("CloseIpRenewalPeriod")
            .WithSummary("Close a renewal period by hand")
            .WithDescription("Internal users only, with Read and Write on the renewal's right and on the renewal, and Read on the right's other renewals (404 ip_record_not_found otherwise, one answer for a renewal that is not there " +
                "and one the caller may not change). Body: outcome (PAID_OTHER_CHANNEL or NOT_PAYABLE), reason (1 to 2000 characters) and rowVersion (the version the " +
                "preview answered). 400 ip_renewal_close_invalid or ip_renewal_close_reason_required. 503 ip_renewal_close_not_available when this answer cannot be given " +
                "here now. 409 ip_renewal_close_design_item, ip_renewal_close_no_due_date, ip_renewal_period_not_open, ip_renewal_already_closed, ip_renewal.dates_do_not_fit, " +
                "ip_family_missing or ip_change_conflict. 409 ip_renewal_task_close_in_progress when somebody is closing a Task of the period. The decision is recorded first, then the period " +
                "is closed. The same request sent again by the same person answers 200 and records nothing. 500 ip_renewal_close_not_confirmed: the period may already be " +
                "closed; send the same request again." + FollowUpDescription)
            .Produces<IpRenewalByHand.PeriodClosed>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/renewals/{id:guid}/decision", PreviewDecisionAsync)
            .WithName("PreviewIpRenewalDecision")
            .WithSummary("The decision on a renewal period, and what it can be changed to")
            .WithDescription("Internal users only, with Read and Write on the renewal's right and on the renewal, and Read on the right's other renewals (404 ip_record_not_found otherwise, one " +
                "answer for a renewal that is not there, for one the caller may not change and for a check that was not answered). 503 ip_renewal_close_not_available when no decision is " +
                "changed here now. Answers the period, its due date, the last day the fee can be paid, the decision (UNDECIDED, PAY, HOLD or ABANDON) and who made it (PERSON, " +
                "INSTRUCTION or null), the outcome, the row version, whether a payment is under way, a sentence about the instruction (or null), each decision that can be " +
                "chosen with whether it needs a reason, its followUp and what stands in the way, and what stands in the way of every decision (a code and a text; null when a " +
                "decision can be made). Writes nothing. 503 ip_renewal_mistake_unreadable, ip_renewal.reinstatement_unavailable or ip_renewal_tasks_unreadable when one of these " +
                "could not be read." + DecisionFollowUpDescription)
            .Produces<IpRenewalByHand.PeriodDecisionPreview>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/renewals/{id:guid}/decision", ChangeDecisionAsync)
            .WithName("ChangeIpRenewalDecision")
            .WithSummary("Change the decision on a renewal period")
            .WithDescription("Internal users only, with the rights the GET asks for (the same 404 ip_record_not_found). A user may change the decision on a renewal period until it is paid or the " +
                "right has lapsed. Body: decision (PAY, HOLD or ABANDON), rowVersion (the version the GET answered) and reason (1 to 2000 characters; required for ABANDON and for " +
                "leaving it, else optional). 400 ip_renewal_close_invalid or ip_renewal_close_reason_required. 503 ip_renewal_close_not_available. 409 ip_renewal_close_design_item, " +
                "ip_renewal_close_no_due_date, ip_renewal_period_not_open, ip_renewal_mistake_already_stated, ip_renewal_decision_later_period, ip_renewal_decision_same, " +
                "ip_renewal_payment_under_way, ip_renewal.dates_do_not_fit, ip_renewal.decision_unknown, ip_family_missing, ip_renewal_task_close_in_progress or ip_change_conflict. The decision is recorded first, then the period is changed. The same request " +
                "sent again by the same person answers 200 and records nothing. 500 ip_check_failed: the decision was not changed. 500 ip_renewal_close_not_confirmed: it may " +
                "already be changed; send the same request again." + DecisionFollowUpDescription)
            .Produces<IpRenewalByHand.DecisionChanged>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Slice S6: a period closed by mistake, and its true outcome.
        group.MapGet("/renewals/{id:guid}/closed-by-mistake", PreviewMistakeAsync)
            .WithName("PreviewIpRenewalClosedByMistake")
            .WithSummary("How a renewal period is closed, and what can be corrected")
            .WithDescription("Internal users only, with Read on the renewal's right and its renewals (404 ip_record_not_found when the renewal is not there or the caller " +
                "does not have those rights). 503 ip_renewal_close_not_available when nothing can be corrected here now. Answers the period, its dates, the outcome and the date it " +
                "was paid, the row version, the mistake that is stated (its id, when, and whether its record can be used; null for none), why a mistake cannot be stated " +
                "now (null when it can), and each true outcome with why it cannot be recorded now (null when it can; without Write on this renewal, ip_record_not_found for each). 503 ip_renewal_mistake_unreadable when the " +
                "statements cannot be read. Writes nothing.")
            .Produces<IpRenewalByHand.MistakePreview>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/renewals/{id:guid}/closed-by-mistake", StateMistakeAsync)
            .WithName("StateIpRenewalClosedByMistake")
            .WithSummary("State that a renewal period was closed by mistake")
            .WithDescription("Internal users only, with Read and Write on the renewal's right and Read on its renewals (404 ip_record_not_found otherwise). Body: reason (1 to 2000 characters) and " +
                "rowVersion. Only a period closed by hand takes a statement (409 ip_renewal_mistake_not_applicable). From then on the period counts as not settled, until its " +
                "true outcome is recorded. 409 ip_renewal_mistake_already_stated, ip_renewal_period_not_open (the right is closed), ip_family_missing or ip_change_conflict. The same request " +
                "sent again by the same person answers 200 and records nothing. 500 ip_renewal_mistake_not_trusted: an IP administrator has to look at the record of " +
                "the mistake. 503 ip_renewal_mistake_unreadable and 500 ip_renewal_close_not_confirmed: send the same request again." + FollowUpDescription)
            .Produces<IpRenewalByHand.MistakeStated>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/renewals/{id:guid}/true-outcome", RecordTrueOutcomeAsync)
            .WithName("RecordIpRenewalTrueOutcome")
            .WithSummary("Record the true outcome of a period closed by mistake")
            .WithDescription("Internal users only, with Read and Write on the renewal's right and on the renewal, and Read on the right's other renewals (404 ip_record_not_found otherwise). Body: statementId (the mistake that was " +
                "shown), outcome (PAID, PAID_OTHER_CHANNEL, NOT_PAYABLE or ABANDONED), paidOn (yyyy-MM-dd, 1900-01-01 or later and not in the future) and reference (1 to 100 characters), both " +
                "required for PAID and refused otherwise, reason and rowVersion. 400 ip_renewal_correction_invalid or ip_renewal_close_reason_required. 409 " +
                "ip_renewal_mistake_not_stated, ip_renewal_true_outcome_recorded, ip_renewal_abandon_later_period (the right has a later period, so the Task stays open), " +
                "ip_renewal_period_not_open (the right is closed), ip_family_missing or ip_change_conflict. 500 ip_renewal_mistake_not_trusted: an IP administrator has to look at the " +
                "record of the mistake. The same request sent again by the same person answers 200 and records nothing." + FollowUpDescription)
            .Produces<IpRenewalByHand.TrueOutcomeRecorded>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // Task 027 (FR-04, FR-15, FR-27): the IP administrator routes, /api/ip/admin, behind the IP Administrator role. They declare their
        // own group (Api/Ip/IpAdminEndpoints.cs), so the route guard reads them in that file and no group is passed across files.
        app.MapIpAdminEndpoints();

        // Task 036 (FR-19): the family wizard's preview and commit routes, /api/ip/family-wizard (their own group and file, like the admin
        // routes, so the route guard reads the group where it is declared).
        app.MapIpFamilyWizardEndpoints();

        // Task 061 (FR-21): the fact read model, GET /api/ip/rights/{id}/facts (their own group and file, for the same reason).
        app.MapIpFactEndpoints();
    }

    internal static Task<IResult> ChangePartyAsync(
        string table,
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpPartyChange.ApplyAsync(table, id, body, user, logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> DeleteLinkAsync(
        Guid id,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpLinkChange.DeleteAsync(id, user, entities, logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> ChangeStageAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccess,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpStageChange.ApplyAsync(id, body, user, entities,
            new IpBaseDateChange.WriteAccess(callerAccess, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            logger, httpContext.TraceIdentifier, ct, clock: null, closeRecords: records,
            confirmed: new IpStageChange.ConfirmedRaise(
                // Resolved lazily, inside the hook's try (like the create hook): a fault building the raiser must not 500 the stage move.
                () => httpContext.RequestServices.GetService<Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser>(),
                Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            resolveGateway: () => httpContext.RequestServices.GetService<Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway>());

    internal static Task<IResult> PreviewReinstatementAsync(
        Guid id,
        [FromQuery] string? reinstatedOn,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccess,
        [FromServices] IpClosedByMistakeReader mistakes,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpStageChange.PreviewReinstatementAsync(id, reinstatedOn, user, entities,
            new IpBaseDateChange.WriteAccess(callerAccess, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            mistakes, logger, httpContext.TraceIdentifier, ct,
            resolveGateway: () => httpContext.RequestServices.GetService<Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway>());

    internal static Task<IResult> ReinstateAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] Sprk.Bff.Api.Services.Signals.DecisionRecordWriter records,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccess,
        [FromServices] IpClosedByMistakeReader mistakes,
        [FromServices] IConfiguration configuration,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpStageChange.ReinstateAsync(id, body, user, entities,
            new IpBaseDateChange.WriteAccess(callerAccess, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            mistakes, logger, httpContext.TraceIdentifier, ct, clock: null, records: records,
            confirmed: new IpStageChange.ConfirmedRaise(
                // Both resolved lazily, inside their hooks' try, as for the stage change: a fault building one must not change the answer.
                () => httpContext.RequestServices.GetService<Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser>(),
                Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            resolveGateway: () => httpContext.RequestServices.GetService<Sprk.Bff.Api.Services.Ip.Engine.IIpRulesEngineGateway>(),
            bffApplicationIds: Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.BffApplicationIdsFrom(configuration));

    internal static Task<IResult> PreviewClosePeriodAsync(
        Guid id,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.PreviewCloseAsync(id, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> ClosePeriodAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.CloseAsync(id, body, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> PreviewDecisionAsync(
        Guid id,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.PreviewDecisionAsync(id, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> ChangeDecisionAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.ChangeDecisionAsync(id, body, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> PreviewMistakeAsync(
        Guid id,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.PreviewMistakeAsync(id, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> StateMistakeAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.StateMistakeAsync(id, body, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> RecordTrueOutcomeAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IpRenewalByHand renewals,
        HttpContext httpContext,
        CancellationToken ct) =>
        renewals.RecordTrueOutcomeAsync(id, body, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext), httpContext.TraceIdentifier, ct);

    internal static Task<IResult> ChangeBaseDateAsync(
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] IConfiguration configuration,
        [FromServices] Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe callerAccess,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        IpBaseDateChange.ApplyAsync(id, body, user, entities, configuration,
            new IpBaseDateChange.WriteAccess(callerAccess, Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext)),
            logger, httpContext.TraceIdentifier, ct);

    internal static Task<IResult> ChangeKeyFieldsAsync(
        string table,
        Guid id,
        [FromBody] JsonElement body,
        [FromServices] IDataverseUserClient user,
        [FromServices] IGenericEntityService entities,
        [FromServices] IConfiguration configuration,
        [FromServices] IRecordOwnershipResolver ownership,
        [FromServices] CoreAncestorRestamper restamper,
        [FromServices] Sprk.Bff.Api.Services.Access.SecureChildReconciler children,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        // Task 030: another family or parent re-derives the owner; another family re-stamps the rows filed under the right too.
        IpKeyFieldChange.ApplyAsync(table, id, body, user, entities, configuration, logger, httpContext.TraceIdentifier, ct,
            new IpKeyFieldChange.FamilyMove(ownership, restamper, children, CallerObjectId(httpContext)),
            // The raise after a filing type change: resolved after the commit, as the stage change does.
            new IpKeyFieldChange.CreatingActionStep(new IpStageChange.ConfirmedRaise(
                () => httpContext.RequestServices.GetService<Sprk.Bff.Api.Services.Ip.Engine.IpCreatingActionRaiser>(),
                Sprk.Bff.Api.Infrastructure.Auth.TokenHelper.ExtractBearerTokenOrNull(httpContext))));

    /// <summary>The caller's Entra object id (the <c>oid</c> claim), for the reparent of a change of the family or the parent.</summary>
    private static Guid? CallerObjectId(HttpContext httpContext) =>
        Guid.TryParse(CallerResolution.ResolveObjectId(httpContext.User), out var oid) && oid != Guid.Empty ? oid : null;
}

