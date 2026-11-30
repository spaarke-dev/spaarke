/**
 * Service request ribbon commands - Claim, Approve and Reject on the model-driven sprk_servicerequest main form
 * (spaarke-intake-pipeline-r1 task 018, FR-11).
 *
 * Web Resource Name: sprk_servicerequestribbon.js   (namespace Spaarke.ServiceRequestRibbon)
 *
 * Commands:
 * - "Claim"   - POST {host}/api/v1/intake/requests/{requestId}/claim. The server sets the caller's own linked contact as the
 *               request's claimer (conditional write); this script never writes the claimer.
 * - "Approve" / "Reject" - ONE decision on the request's open intake approval Work Item, through the SAME route the Spaarke
 *               Console's Decision wizard uses (owner 2026-11-28 / 2026-11-30: one decision route, no second writer):
 *                 1. GET  {host}/api/v1/signals/worklist             -> the Decide-lane rows whose core record is this request
 *                 2. GET  {host}/api/v1/signals/{signalId}/decision-plan -> the row whose plan offers `approve-intake`
 *                 3. POST {host}/api/v1/signals/{signalId}/decision  -> ONE DecisionReview
 *               A browser cannot read sprk_signal (D-15: the BFF is the only reader), so step 1 is how the Signal id is found.
 *               The review is exactly: a fresh reviewId, confirmed true (the confirm dialog is the Confirm step), every plan
 *               action once (the chosen one taken with its values, the others not taken), and nothing else - no dismissal, no
 *               alsoResolve, no nextSteps, never `retry` or `sendChoice`. An `unfinished` review in the plan stops the command
 *               ("finish it from the Spaarke Console"): the ribbon never resumes one.
 *
 * Enable rules (show or hide only; they are NOT authorization - the routes decide):
 *   canClaim            - stage Awaiting approval or Needs triage AND no claimer.
 *   isAwaitingApproval  - stage Awaiting approval (Approve and Reject).
 * Both read the SAVED row (sprk_intakestage is on no form column; the claimer is read from the same row so the two agree) with
 * Xrm.WebApi.retrieveRecord, once per evaluation burst. Anything that cannot be read hides the commands (fail closed).
 *
 * Triage (Complete triage) stays in the Console in this task: only Claim covers a Needs-triage request here.
 *
 * Libraries: every command definition and enable rule lists, IN THIS ORDER (ribbon commands do not load form libraries):
 *   1. sprk_/scripts/bff_auth.js          - Spaarke.BffAuth (delegated token by silent SSO; never a popup - ADR-028 INV-5)
 *   2. sprk_servicerequestribbon.js       - this file
 *
 * Standing rules (.claude/constraints/webresource.md; ADR-002, ADR-006, ADR-015, ADR-028):
 *  - every BFF call goes through Spaarke.BffAuth.authenticatedFetch; no token means an error message and NO request;
 *  - the base URL is the sprk_BffApiBaseUrl environment variable treated as HOST ONLY (a trailing /api is stripped; paths add
 *    /api/... themselves - never .../api/api/...);
 *  - no Xrm.WebApi WRITE of any kind (stage, claimer, Signal, Decision Record are written by the BFF only);
 *  - console logging carries ids, status and reason codes only - never the rejection reason or the approval note;
 *  - UI is limited to Xrm.Navigation.openConfirmDialog / openAlertDialog, one text prompt (window.prompt: the platform's own
 *    dialog, no overlay of ours - hand-rolled DOM overlays are retired, ADR-050) and form notifications. The script adds no
 *    colours or styles.
 */

/* eslint-disable no-undef */
"use strict";

var Spaarke = Spaarke || {};
Spaarke.ServiceRequestRibbon = Spaarke.ServiceRequestRibbon || {};

(function (ns) {
    ns.VERSION = "1.0.0";

    var LOG = "[ServiceRequestRibbon v" + ns.VERSION + "]";

    /** The table this script serves. */
    ns.ENTITY = "sprk_servicerequest";

    /** sprk_intakestage values (docs/data-model/sprk_servicerequest.md). */
    ns.STAGE = Object.freeze({ NEEDS_TRIAGE: 100000002, AWAITING_APPROVAL: 100000003 });

    /** The Decide-lane plan action codes (DecisionActionCatalog.ApproveIntakeCode / RejectIntakeCode). */
    ns.ACTION = Object.freeze({ APPROVE: "approve-intake", REJECT: "reject-intake" });

    var CLAIM_PATH = "/api/v1/intake/requests/{id}/claim";
    var WORKLIST_PATH = "/api/v1/signals/worklist";
    var PLAN_PATH = "/api/v1/signals/{id}/decision-plan";
    var DECISION_PATH = "/api/v1/signals/{id}/decision";
    var NOTIFICATION_ID = "sprk_servicerequest_ribbon";
    var STATE_TTL_MS = 5000;

    // =========================================================================================================
    // Copy: every message the commands show, in ONE place (the outcome maps of task 018 step 4)
    // =========================================================================================================

    ns.MESSAGES = Object.freeze({
        // Claim
        CLAIMED: "You have claimed this request",
        CLAIM_NOT_TEAM: "Only the request's owning team can claim it",
        NO_LONGER_NEEDS_DECISION: "This request no longer needs a decision",
        ALREADY_CLAIMED: "Someone else has claimed this request",
        WRONG_STATE: "This request is no longer waiting for approval or triage",
        DISABLED: "Intake approval is switched off right now",
        UNREACHABLE: "Could not reach Spaarke. Try again.",
        // Approve / Reject
        APPROVED: "You approved this request",
        REJECTED: "You rejected this request",
        NO_ITEM: "This request has no open approval item yet. Refresh in a minute.",
        UNFINISHED: "A decision on this request was started but not finished. Finish it from the Spaarke Console.",
        DECIDE_FORBIDDEN: "You cannot decide this request (claim it first, or you are not on its owning team)",
        ITEM_GONE: "This approval item no longer exists",
        ALREADY_DECIDED: "This request was already decided or is not claimed by you",
        NOT_ACCEPTED: "Spaarke could not accept this decision",
        NOT_FINISHED: "The decision did not finish. Open the Spaarke Console to finish it.",
        CANNOT_RECORD_NOW: "Could not record the decision right now. Try again.",
        CANNOT_READ_ITEM: "Could not read this request's approval item right now. Try again.",
        // Both
        NO_SIGN_IN: "Sign-in needed. Reload the page and try again. Nothing was changed.",
        NOT_LOADED: "The sign-in helper for this command is not loaded on this form. Reload the page and try again.",
        SAVE_FIRST: "Save the request first.",
        REASON_REQUIRED: "A reason is required to reject a request. Nothing was changed.",
        COULD_NOT_RUN: "This command could not run now. Reload the page and try again.",
        // Dialogs
        APPROVE_NOTE_PROMPT: "Optional note for the approval (leave empty for none). Cancel to stop.",
        REJECT_REASON_PROMPT: "Reason for rejecting this request (required). Cancel to stop.",
        APPROVE_CONFIRM_TITLE: "Approve this request?",
        APPROVE_CONFIRM_TEXT: "The reviewed output will be returned to the requester. This records your approval.",
        APPROVE_CONFIRM_BUTTON: "Approve",
        REJECT_CONFIRM_TITLE: "Reject this request?",
        REJECT_CONFIRM_TEXT: "The request goes back to In review and its output is not returned. This records your rejection.",
        REJECT_CONFIRM_BUTTON: "Reject",
        CANCEL_BUTTON: "Cancel"
    });

    // =========================================================================================================
    // Pure helpers (exercised directly by the Jest suite)
    // =========================================================================================================

    /**
     * The BFF HOST from a sprk_BffApiBaseUrl value: trimmed, no trailing slashes, no trailing /api (route paths carry their own
     * /api/...). The same rule as sprk_registrationribbon.js:136-137. "" for anything that is not a string.
     * @param {*} raw
     * @returns {string}
     */
    ns.normalizeBaseUrl = function (raw) {
        if (typeof raw !== "string") {
            return "";
        }

        return raw.trim().replace(/\/+$/, "").replace(/\/api$/i, "").replace(/\/+$/, "");
    };

    /** A GUID without braces, lower case; "" when there is none. */
    ns.cleanGuid = function (value) {
        return typeof value === "string" ? value.replace(/[{}]/g, "").trim().toLowerCase() : "";
    };

    /** Claim is offered while an approval or a triage waits and nobody has claimed it. */
    ns.canClaimFor = function (stage, claimerId) {
        var waiting = stage === ns.STAGE.AWAITING_APPROVAL || stage === ns.STAGE.NEEDS_TRIAGE;
        return waiting && ns.cleanGuid(claimerId) === "";
    };

    /** Approve and Reject are offered while an approval waits. */
    ns.isAwaitingApprovalFor = function (stage) {
        return stage === ns.STAGE.AWAITING_APPROVAL;
    };

    function sameText(a, b) {
        return typeof a === "string" && typeof b === "string" && a.toLowerCase() === b.toLowerCase();
    }

    /**
     * The Signal ids of the Decide-lane rows whose core record is this request, in worklist order. The worklist body is
     * { lanes: [{ lane, groups: [{ core: { recordType, recordId }, items: [{ signalId, lane }] }] }] }; a row counts when its
     * own lane (or, when it has none, its lane group's) is Decide. Anything else in the body is ignored.
     * @param {object} worklist
     * @param {string} requestId
     * @returns {string[]}
     */
    ns.candidateSignalIds = function (worklist, requestId) {
        var wanted = ns.cleanGuid(requestId);
        var found = [];
        var lanes = worklist && Array.isArray(worklist.lanes) ? worklist.lanes : [];
        if (!wanted) {
            return found;
        }

        lanes.forEach(function (lane) {
            var groups = lane && Array.isArray(lane.groups) ? lane.groups : [];
            groups.forEach(function (group) {
                var core = group && group.core;
                if (!core || !sameText(core.recordType, ns.ENTITY) || ns.cleanGuid(core.recordId) !== wanted) {
                    return;
                }

                (Array.isArray(group.items) ? group.items : []).forEach(function (item) {
                    var itemLane = item && typeof item.lane === "string" ? item.lane : lane.lane;
                    if (item && typeof item.signalId === "string" && sameText(itemLane, "Decide")) {
                        found.push(item.signalId);
                    }
                });
            });
        });

        return found;
    };

    /** The plan's actions, or []. */
    function planActions(plan) {
        return plan && Array.isArray(plan.actions) ? plan.actions : [];
    }

    /** True when the plan offers an action with this code. */
    ns.planOffers = function (plan, code) {
        return planActions(plan).some(function (action) { return action && action.code === code; });
    };

    /** True when the plan carries the caller's unfinished review (the Console finishes those; the ribbon never does). */
    ns.hasUnfinishedReview = function (plan) {
        return !!(plan && plan.unfinished);
    };

    /** A fresh review id: crypto.randomUUID when the browser has it, else a v4 UUID from getRandomValues. */
    ns.newReviewId = function () {
        var c = typeof window !== "undefined" ? window.crypto : null;
        if (c && typeof c.randomUUID === "function") {
            return c.randomUUID();
        }

        var bytes = new Uint8Array(16);
        c.getRandomValues(bytes);
        bytes[6] = (bytes[6] & 0x0f) | 0x40;
        bytes[8] = (bytes[8] & 0x3f) | 0x80;
        var hex = Array.prototype.map.call(bytes, function (b) { return ("0" + b.toString(16)).slice(-2); }).join("");
        return hex.slice(0, 8) + "-" + hex.slice(8, 12) + "-" + hex.slice(12, 16) + "-" + hex.slice(16, 20) + "-" + hex.slice(20);
    };

    /**
     * The ONE DecisionReview the ribbon posts. `chosenCode` is taken with `values`; every other plan action is listed once, not
     * taken. confirmed is true (the confirm dialog ran); nothing else is set: no dismissal, alsoResolve, nextSteps, retry or
     * sendChoice. Returns null when the plan does not offer the chosen action.
     * @param {object} plan - the decision-plan body
     * @param {string} chosenCode - approve-intake or reject-intake
     * @param {object} values - the chosen action's parameter values (empty ones are left out by the callers)
     * @param {string} reviewId
     * @returns {object|null}
     */
    ns.buildReview = function (plan, chosenCode, values, reviewId) {
        if (!ns.planOffers(plan, chosenCode)) {
            return null;
        }

        return {
            reviewId: reviewId,
            confirmed: true,
            actions: planActions(plan).map(function (action) {
                return action.code === chosenCode
                    ? { code: action.code, taken: true, values: values || {} }
                    : { code: action.code, taken: false };
            })
        };
    };

    // ---- outcome maps -------------------------------------------------------------------------------------

    function reasonCodeOf(result) {
        return result && result.body && typeof result.body.reasonCode === "string" ? result.body.reasonCode : null;
    }

    function outcome(text, level, refresh) {
        return { text: text, level: level, refresh: refresh === true };
    }

    /**
     * The notification for a claim answer. `result` is { ok, status, body, skipped } (callBff). Levels are the platform's form
     * notification levels: INFO, WARNING, ERROR.
     */
    ns.claimOutcome = function (result) {
        var M = ns.MESSAGES;
        if (result && result.skipped) {
            return outcome(M.NO_SIGN_IN, "ERROR");
        }

        if (result && result.ok) {
            return outcome(M.CLAIMED, "INFO", true);
        }

        var status = result ? result.status : 0;
        var code = reasonCodeOf(result);
        if (status === 401 || status === 403) {
            return outcome(M.CLAIM_NOT_TEAM, "ERROR");
        }

        if (status === 404) {
            return outcome(M.NO_LONGER_NEEDS_DECISION, "ERROR");
        }

        if (status === 409) {
            return code === "INTAKE_ALREADY_CLAIMED"
                ? outcome(M.ALREADY_CLAIMED, "ERROR", true)
                : outcome(M.WRONG_STATE, "ERROR", true); // INTAKE_RUN_WRONG_STATE, and any other 409
        }

        if (status === 503 && code === "INTAKE_DISABLED") {
            return outcome(M.DISABLED, "ERROR");
        }

        return outcome(M.UNREACHABLE, "ERROR"); // other 503, any other status, network
    };

    /**
     * The notification for a decision-commit answer. `actionCode` says which success text a 200 gets.
     */
    ns.commitOutcome = function (result, actionCode) {
        var M = ns.MESSAGES;
        if (result && result.skipped) {
            return outcome(M.NO_SIGN_IN, "ERROR");
        }

        if (result && result.ok) {
            return outcome(actionCode === ns.ACTION.REJECT ? M.REJECTED : M.APPROVED, "INFO", true);
        }

        switch (result ? result.status : 0) {
            case 403: return outcome(M.DECIDE_FORBIDDEN, "ERROR");
            case 404: return outcome(M.ITEM_GONE, "ERROR", true);
            case 409: return outcome(M.ALREADY_DECIDED, "ERROR", true);
            case 422: return outcome(M.NOT_ACCEPTED, "ERROR");
            case 500: return outcome(M.NOT_FINISHED, "ERROR");
            default: return outcome(M.CANNOT_RECORD_NOW, "ERROR"); // 503, network, anything else
        }
    };

    /** The notification for a failed worklist or plan read (the decision flow's two reads). */
    ns.readOutcome = function (result) {
        var M = ns.MESSAGES;
        if (result && result.skipped) {
            return outcome(M.NO_SIGN_IN, "ERROR");
        }

        switch (result ? result.status : 0) {
            case 403: return outcome(M.DECIDE_FORBIDDEN, "ERROR");
            case 404: return outcome(M.ITEM_GONE, "ERROR", true);
            default: return outcome(M.CANNOT_READ_ITEM, "ERROR");
        }
    };

    // =========================================================================================================
    // Platform edges
    // =========================================================================================================

    function helperLoaded() {
        return typeof Spaarke.BffAuth !== "undefined" && !!Spaarke.BffAuth && typeof Spaarke.BffAuth.authenticatedFetch === "function";
    }

    function recordIdOf(formContext) {
        try {
            return ns.cleanGuid(formContext.data.entity.getId());
        } catch (error) {
            return "";
        }
    }

    /** Counts the messages shown, so an INFO message's timer never clears a NEWER message that reused the same id. */
    var noticeSeq = 0;

    function notify(formContext, outcomeToShow) {
        try {
            var mine = ++noticeSeq;
            formContext.ui.setFormNotification(outcomeToShow.text, outcomeToShow.level, NOTIFICATION_ID);
            if (outcomeToShow.level === "INFO") {
                setTimeout(function () {
                    if (mine !== noticeSeq) {
                        return;
                    }

                    try { formContext.ui.clearFormNotification(NOTIFICATION_ID); } catch (clearError) { /* the form closed */ }
                }, 8000);
            }
        } catch (error) {
            // No form notification (never expected on a main form): fall back to an alert so the outcome is never silent.
            try {
                Xrm.Navigation.openAlertDialog({ title: "Service request", text: outcomeToShow.text });
            } catch (alertError) {
                console.error(LOG, "Could not show a message (status shown to nobody).", alertError);
            }
        }
    }

    function clearNotice(formContext) {
        try { formContext.ui.clearFormNotification(NOTIFICATION_ID); } catch (error) { /* nothing shown */ }
    }

    /** Forgets the cached row state, refreshes the form, then its command bar so every rule reads the new state. */
    function refreshForm(formContext) {
        stateCache = {};
        try {
            Promise.resolve(formContext.data.refresh(false)).then(function () {
                try { formContext.ui.refreshRibbon(); } catch (ribbonError) { /* the next evaluation re-reads */ }
            }, function (refreshError) {
                console.warn(LOG, "The form could not be refreshed.", refreshError && refreshError.name);
            });
        } catch (error) {
            console.warn(LOG, "The form could not be refreshed.", error && error.name);
        }
    }

    function present(formContext, outcomeToShow) {
        notify(formContext, outcomeToShow);
        if (outcomeToShow.refresh) {
            refreshForm(formContext);
        }
    }

    // ---- base URL ------------------------------------------------------------------------------------------

    var baseUrlPromise = null;

    /**
     * The BFF host from the sprk_BffApiBaseUrl environment variable (override value first, then the default), as
     * normalizeBaseUrl. Cached; a failure is not cached, so the next click retries.
     * @returns {Promise<string>}
     */
    ns.getBaseUrl = function () {
        if (baseUrlPromise) {
            return baseUrlPromise;
        }

        baseUrlPromise = Promise.resolve(Xrm.WebApi.retrieveMultipleRecords(
            "environmentvariabledefinition",
            "?$filter=schemaname eq 'sprk_BffApiBaseUrl'&$select=environmentvariabledefinitionid,defaultvalue" +
            "&$expand=environmentvariabledefinition_environmentvariablevalue($select=value)"
        )).then(function (result) {
            var definition = result && result.entities && result.entities.length > 0 ? result.entities[0] : null;
            var values = definition ? definition.environmentvariabledefinition_environmentvariablevalue : null;
            var raw = values && values.length > 0 && values[0].value ? values[0].value : (definition ? definition.defaultvalue : null);
            var base = ns.normalizeBaseUrl(raw);
            if (!base) {
                throw new Error("sprk_BffApiBaseUrl has no value.");
            }

            return base;
        }).catch(function (error) {
            baseUrlPromise = null;
            throw error;
        });

        return baseUrlPromise;
    };

    /**
     * ONE BFF call through Spaarke.BffAuth.authenticatedFetch. Resolves - never rejects - with
     * { ok, status, body, skipped, reason }: skipped (reason "no-token") when no delegated token could be had (the helper sent
     * NO request), status 0 and reason "network" when the request failed.
     */
    function callBff(baseUrl, method, path, body) {
        var init = { method: method, headers: { "Accept": "application/json" } };
        if (body !== undefined) {
            init.headers["Content-Type"] = "application/json";
            init.body = JSON.stringify(body);
        }

        return Promise.resolve().then(function () {
            return Spaarke.BffAuth.authenticatedFetch(baseUrl + path, init, baseUrl);
        }).then(function (response) {
            if (!response) {
                return { ok: false, skipped: true, reason: "no-token", status: 0, body: null };
            }

            return response.json().then(function (parsed) { return parsed; }, function () { return null; }).then(function (parsed) {
                console.info(LOG, method, "answered", response.status, reasonCodeOfBody(parsed));
                return { ok: response.ok, skipped: false, status: response.status, body: parsed };
            });
        }, function (error) {
            console.warn(LOG, method, "failed before an answer:", error && error.name);
            return { ok: false, skipped: false, reason: "network", status: 0, body: null };
        });
    }

    function reasonCodeOfBody(body) {
        return body && typeof body.reasonCode === "string" ? body.reasonCode : "";
    }

    function fill(path, id) {
        return path.replace("{id}", encodeURIComponent(id));
    }

    // =========================================================================================================
    // Enable rules
    // =========================================================================================================

    var stateCache = {};

    /**
     * The saved row's stage and claimer, ONE read per request id per STATE_TTL_MS (the rules of one command-bar evaluation share
     * it). Rejects when it cannot be read; the rules turn that into false.
     */
    function readState(formContext) {
        var id = recordIdOf(formContext);
        if (!id) {
            return Promise.reject(new Error("unsaved"));
        }

        var cached = stateCache[id];
        if (cached && Date.now() - cached.at < STATE_TTL_MS) {
            return cached.promise;
        }

        var promise = Promise.resolve(Xrm.WebApi.retrieveRecord(
            ns.ENTITY, id, "?$select=sprk_intakestage,_sprk_assignedtointernal_value"
        )).then(function (row) {
            return {
                stage: row && typeof row.sprk_intakestage === "number" ? row.sprk_intakestage : null,
                claimerId: row ? row["_sprk_assignedtointernal_value"] : null
            };
        });

        stateCache[id] = { at: Date.now(), promise: promise };
        promise.catch(function () { delete stateCache[id]; });
        return promise;
    }

    function rule(formContext, decide) {
        try {
            return readState(formContext).then(function (state) {
                return state.stage !== null && decide(state) === true;
            }).catch(function (error) {
                console.warn(LOG, "The request's stage could not be read; the command stays hidden.", error && error.name);
                return false;
            });
        } catch (error) {
            console.error(LOG, "An enable rule failed:", error && error.name);
            return false;
        }
    }

    /** EnableRule "Claim": stage Awaiting approval or Needs triage AND no claimer. */
    ns.canClaim = function (primaryControl) {
        return rule(primaryControl, function (state) { return ns.canClaimFor(state.stage, state.claimerId); });
    };

    /** EnableRule "Approve" / "Reject": stage Awaiting approval. */
    ns.isAwaitingApproval = function (primaryControl) {
        return rule(primaryControl, function (state) { return ns.isAwaitingApprovalFor(state.stage); });
    };

    /** Test seam: clears the row-state and base-URL caches. */
    ns._reset = function () {
        stateCache = {};
        baseUrlPromise = null;
        busy = {};
    };

    // =========================================================================================================
    // Commands
    // =========================================================================================================

    /** Request ids with a command in flight: a second click while one runs is ignored (one decision, exactly once). */
    var busy = {};

    /** Runs `work(baseUrl, requestId)` with the shared guards: helper loaded, record saved, one command at a time per request. */
    function command(formContext, work) {
        try {
            if (!helperLoaded()) {
                notify(formContext, outcome(ns.MESSAGES.NOT_LOADED, "ERROR"));
                return Promise.resolve();
            }

            var requestId = recordIdOf(formContext);
            if (!requestId) {
                notify(formContext, outcome(ns.MESSAGES.SAVE_FIRST, "ERROR"));
                return Promise.resolve();
            }

            if (busy[requestId]) {
                return Promise.resolve();
            }

            busy[requestId] = true;
            clearNotice(formContext);
            var release = function () { delete busy[requestId]; };
            return ns.getBaseUrl().then(function (baseUrl) {
                return work(baseUrl, requestId);
            }, function (error) {
                console.error(LOG, "The BFF address could not be resolved:", error && error.name);
                present(formContext, outcome(ns.MESSAGES.UNREACHABLE, "ERROR"));
            }).then(release, function (error) {
                release();
                throw error;
            }).catch(function (error) {
                console.error(LOG, "A command failed:", error && error.name);
                present(formContext, outcome(ns.MESSAGES.COULD_NOT_RUN, "ERROR"));
            });
        } catch (error) {
            console.error(LOG, "A command failed:", error && error.name);
            notify(formContext, outcome(ns.MESSAGES.COULD_NOT_RUN, "ERROR"));
            return Promise.resolve();
        }
    }

    /**
     * "Claim": one POST to the claim route. No confirm: a claim is not a decision and is not recorded as one.
     * @param {object} primaryControl - the form context
     * @returns {Promise} settles when the command has finished (a test seam; the ribbon ignores it)
     */
    ns.claim = function (primaryControl) {
        return command(primaryControl, function (baseUrl, requestId) {
            return callBff(baseUrl, "POST", fill(CLAIM_PATH, requestId)).then(function (result) {
                present(primaryControl, ns.claimOutcome(result));
            });
        });
    };

    /** Shows the Confirm step; resolves true only when the user chose the primary button. */
    function confirm(title, text, confirmLabel) {
        return Promise.resolve(Xrm.Navigation.openConfirmDialog(
            { title: title, text: text, confirmButtonLabel: confirmLabel, cancelButtonLabel: ns.MESSAGES.CANCEL_BUTTON },
            { height: 200, width: 480 }
        )).then(function (answer) {
            return !!answer && answer.confirmed === true;
        });
    }

    /** The platform text prompt: the entered text (untrimmed), or null when cancelled. */
    function promptText(text) {
        var answer = window.prompt(text, "");
        return typeof answer === "string" ? answer : null;
    }

    /**
     * Steps 1-2 of the decision flow: the worklist, then the plan of each candidate row until one offers `approve-intake`.
     * Resolves { stop: outcome } when the flow must end (a message, nothing posted) or { signalId, plan } to post to.
     */
    function findItem(baseUrl, requestId) {
        return callBff(baseUrl, "GET", WORKLIST_PATH).then(function (list) {
            if (!list.ok) {
                return { stop: ns.readOutcome(list) };
            }

            var ids = ns.candidateSignalIds(list.body, requestId);
            var index = 0;
            var next = function () {
                if (index >= ids.length) {
                    return Promise.resolve({ stop: outcome(ns.MESSAGES.NO_ITEM, "WARNING") });
                }

                var signalId = ids[index++];
                return callBff(baseUrl, "GET", fill(PLAN_PATH, signalId)).then(function (planResult) {
                    if (planResult.ok) {
                        var plan = planResult.body;
                        if (!ns.planOffers(plan, ns.ACTION.APPROVE)) {
                            return next(); // another item of this request (for instance a triage item)
                        }

                        return ns.hasUnfinishedReview(plan)
                            ? { stop: outcome(ns.MESSAGES.UNFINISHED, "WARNING") }
                            : { signalId: signalId, plan: plan };
                    }

                    // The row vanished between the list and the read: look at the next one; anything else ends the flow.
                    return planResult.status === 404 ? next() : { stop: ns.readOutcome(planResult) };
                });
            };

            return next();
        });
    }

    /** Steps 1-4 once the user has confirmed: find the item, post the review, show the outcome. */
    function decide(formContext, baseUrl, requestId, actionCode, values) {
        return findItem(baseUrl, requestId).then(function (found) {
            if (found.stop) {
                present(formContext, found.stop);
                return null;
            }

            var review = ns.buildReview(found.plan, actionCode, values, ns.newReviewId());
            if (!review) {
                present(formContext, outcome(ns.MESSAGES.NO_ITEM, "WARNING"));
                return null;
            }

            return callBff(baseUrl, "POST", fill(DECISION_PATH, found.signalId), review).then(function (result) {
                present(formContext, ns.commitOutcome(result, actionCode));
            });
        });
    }

    /** True for a non-empty value after trimming. */
    function hasText(value) {
        return typeof value === "string" && value.trim().length > 0;
    }

    /**
     * "Approve": an optional note (prompt; Cancel stops), the Confirm step, then ONE decision through the commit route. Cancel at
     * either step makes no call at all.
     * @param {object} primaryControl - the form context
     * @returns {Promise}
     */
    ns.approve = function (primaryControl) {
        return command(primaryControl, function (baseUrl, requestId) {
            var note = promptText(ns.MESSAGES.APPROVE_NOTE_PROMPT);
            if (note === null) {
                return null;
            }

            return confirm(ns.MESSAGES.APPROVE_CONFIRM_TITLE, ns.MESSAGES.APPROVE_CONFIRM_TEXT, ns.MESSAGES.APPROVE_CONFIRM_BUTTON)
                .then(function (confirmed) {
                    if (!confirmed) {
                        return null;
                    }

                    var values = hasText(note) ? { note: note.trim() } : {};
                    return decide(primaryControl, baseUrl, requestId, ns.ACTION.APPROVE, values);
                });
        });
    };

    /**
     * "Reject": a REQUIRED non-empty reason (prompt), the Confirm step, then ONE decision through the commit route. A cancelled or
     * empty reason makes no call; an empty one says why.
     * @param {object} primaryControl - the form context
     * @returns {Promise}
     */
    ns.reject = function (primaryControl) {
        return command(primaryControl, function (baseUrl, requestId) {
            var reason = promptText(ns.MESSAGES.REJECT_REASON_PROMPT);
            if (reason === null) {
                return null;
            }

            if (!hasText(reason)) {
                notify(primaryControl, outcome(ns.MESSAGES.REASON_REQUIRED, "WARNING"));
                return null;
            }

            return confirm(ns.MESSAGES.REJECT_CONFIRM_TITLE, ns.MESSAGES.REJECT_CONFIRM_TEXT, ns.MESSAGES.REJECT_CONFIRM_BUTTON)
                .then(function (confirmed) {
                    return confirmed
                        ? decide(primaryControl, baseUrl, requestId, ns.ACTION.REJECT, { reason: reason.trim() })
                        : null;
                });
        });
    };
})(Spaarke.ServiceRequestRibbon);
