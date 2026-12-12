/**
 * Event Ribbon Commands - Task Completion Workflow
 *
 * Web resource for Event entity ribbon command bar buttons:
 *
 * Main Form Buttons:
 * - Complete: Mark event as complete         - POST  /api/v1/events/{id}/complete      (no body)
 * - Reschedule: Change event due date        - PATCH /api/v1/events/{id}/due-assignee  { dueDate: "YYYY-MM-DD" }
 * - Reassign: Assign event to another person - PATCH /api/v1/events/{id}/due-assignee  { assigneeContactId: "<contact id>" }
 * - Cancel: NOT on the ribbon. The BFF has no cancel route (EventEndpoints: POST /{id}/cancel was deleted), and the
 *   status is the server's to write (CLAUDE.md section 17), so CancelEvent below is not wired to any button.
 * - Add Memo: Create a memo for the event
 *
 * Complete, Reschedule and Reassign go through the BFF: the server owns statuscode/statecode, the dates, the
 * completed/reassigned/rescheduled stamps and the assignee, so these commands never write them through Xrm.WebApi or the
 * form. Each command loads, in order: sprk_/scripts/bff_auth.js (Spaarke.BffAuth - silent SSO, ADR-028),
 * sprk_/scripts/assignedaccess_postsave.js (Spaarke.AssignedAccess.getApiBaseUrl - the BFF host) and this file; the same
 * sign-in as sprk_/scripts/secure_child_ribbon.js. On success the form is refreshed; on failure the server's message is shown.
 *
 * Dialogs (sprk_event_complete_dialog.html, sprk_event_reschedule_dialog.html, sprk_event_reassign_dialog.html) open with
 * Xrm.Navigation.navigateTo (target 2). The result crosses the UCI iframes through sessionStorage (same origin, same tab):
 * the command passes a one-time key in `data`; on confirm the dialog writes its result under that key BEFORE it closes;
 * when the navigateTo promise settles the command reads and removes the key. Cancel / Escape write nothing. The dialog
 * then closes itself by clicking the platform's dialog close button (the shared xrmNavigationServiceAdapter.closeDialog
 * approach); where that button is not found it shows "Done - close this dialog" and the user closes it - the result is
 * already stored, so either way the command acts on it.
 *
 * Functions with no button on the deployed ribbon (kept, not wired):
 * - Close: Mark event as closed (no action taken)
 * - Archive: Archive event (sets status + deactivates)
 * - On Hold: Put event on hold
 * - Resume: Resume event from on hold
 * - Bulk grid commands (HomepageGrid, selected events):
 *   - Complete: Mark selected events as complete
 *   - Close: Close selected events
 *   - Cancel: Cancel selected events
 *   - On Hold: Put selected events on hold
 *   - Archive: Archive selected events
 *
 * Event Status Values (sprk_event.statuscode - D-28, task 066; the second status column is deprecated):
 * - 1: Draft, 659490001: Open, 659490002: Completed, 659490003: Closed, 659490006: On Hold
 * - 659490004: Cancelled, 659490007: Reassigned, 2: No Further Action (Archive), 659490005: Transferred
 *
 * Event History is stored as a JSON array in sprk_eventhistory field (Multiline Text).
 *
 * @see projects/events-workspace-apps-UX-r1/notes/design/event-completion-workflow.md
 * @see projects/events-workspace-apps-UX-r1/notes/design/statecode-statuscode-migration.md
 * @see docs/guides/RIBBON-WORKBENCH-HOW-TO-ADD-BUTTON.md
 *
 * Deployment:
 * 1. Upload as web resource: sprk_event_ribbon_commands.js (and the three dialogs under their file names)
 * 2. Ribbon: src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Event/RibbonDiff.xml (the source of truth)
 * 3. Publish customizations
 */

/* eslint-disable no-undef */
"use strict";

// Namespace for Spaarke Event commands
var Spaarke = Spaarke || {};
Spaarke.Event = Spaarke.Event || {};

// ─────────────────────────────────────────────────────────────────────────────
// Calendar dates (spaarke-ontology-platform-r1 task 098)
//
// sprk_duedate / sprk_finalduedate / sprk_basedate / sprk_completeddate / sprk_approveddate / sprk_meetingdate are
// Dataverse Date Only columns: the Web API returns and accepts ONLY "YYYY-MM-DD" (a timestamp is HTTP 400). A plain
// web resource cannot import @spaarke/ui-components, so these two helpers are local equivalents of its dateLocal
// `formatDateOnly` / `parseDueDate` with the same semantics: the browser's LOCAL calendar day, never the UTC one.
// ─────────────────────────────────────────────────────────────────────────────

/**
 * The LOCAL calendar date of a Date as "YYYY-MM-DD" (never toISOString(), which is the UTC date).
 * @param {Date} date
 * @returns {string}
 */
Spaarke.Event._toDateOnly = function(date) {
    var m = String(date.getMonth() + 1);
    var d = String(date.getDate());
    return date.getFullYear() + "-" + (m.length < 2 ? "0" + m : m) + "-" + (d.length < 2 ? "0" + d : d);
};

/**
 * Parse "YYYY-MM-DD" as that LOCAL calendar day (new Date("YYYY-MM-DD") is UTC midnight - the previous day west of
 * UTC). Anything else is parsed as an instant. Returns null for empty/invalid input.
 * @param {string} value
 * @returns {Date|null}
 */
Spaarke.Event._parseDateOnly = function(value) {
    if (!value) return null;
    var m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(value).trim());
    var date = m ? new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3])) : new Date(value);
    return isNaN(date.getTime()) ? null : date;
};

/**
 * Event Status values = sprk_event.statuscode (the LIVE option set; D-28, task 066: the second status column,
 * is deprecated and is no longer read or written). Pinned by the BFF test
 * EventStatusDeprecationTests against Spaarke.Dataverse.EventStatusCode and the live-verified data model.
 */
Spaarke.Event.EventStatus = {
    DRAFT: 1,
    OPEN: 659490001,
    COMPLETED: 659490002,
    CLOSED: 659490003,
    ON_HOLD: 659490006,
    REASSIGNED: 659490007,
    ARCHIVED: 2, // "No Further Action" - the status the Archive commands set
    CANCELLED: 659490004,
    TRANSFERRED: 659490005
};

/**
 * Open work (the BFF's EventStatusCode.IsOpenWork): the statuses Complete, Reschedule and Reassign act on.
 */
Spaarke.Event.OpenStatuses = [
    Spaarke.Event.EventStatus.DRAFT,
    Spaarke.Event.EventStatus.OPEN,
    Spaarke.Event.EventStatus.ON_HOLD,
    Spaarke.Event.EventStatus.REASSIGNED
];

/**
 * OOB State codes (only used when archiving)
 */
Spaarke.Event.StateCode = {
    ACTIVE: 0,
    INACTIVE: 1
};

/**
 * The statecode each statuscode belongs to. Dataverse rejects a status change that leaves the pair inconsistent;
 * Completed and Closed are ACTIVE, Cancelled / Transferred / No Further Action are INACTIVE.
 */
Spaarke.Event.StateOfStatus = {};
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.DRAFT] = Spaarke.Event.StateCode.ACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.OPEN] = Spaarke.Event.StateCode.ACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.COMPLETED] = Spaarke.Event.StateCode.ACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.CLOSED] = Spaarke.Event.StateCode.ACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.ON_HOLD] = Spaarke.Event.StateCode.ACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.REASSIGNED] = Spaarke.Event.StateCode.ACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.ARCHIVED] = Spaarke.Event.StateCode.INACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.CANCELLED] = Spaarke.Event.StateCode.INACTIVE;
Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.TRANSFERRED] = Spaarke.Event.StateCode.INACTIVE;

/**
 * The PATCH body that sets an event's status: statuscode plus the statecode it belongs to.
 * @param {number} status - A Spaarke.Event.EventStatus value
 * @returns {Object}
 */
Spaarke.Event._statusPayload = function(status) {
    return { statuscode: status, statecode: Spaarke.Event.StateOfStatus[status] };
};

/**
 * Save the form (dates, owner, history), then set the event's status with a statuscode + statecode PATCH, then
 * refresh the form. statuscode is not an attribute of the main form (only the statecode header is), so the status is
 * written through the Web API rather than formContext.getAttribute(...).setValue(...).
 * @param {Object} formContext - The form context
 * @param {number} status - A Spaarke.Event.EventStatus value
 * @returns {Promise}
 * @private
 */
Spaarke.Event._saveThenSetStatus = function(formContext, status) {
    var eventId = formContext.data.entity.getId().replace(/[{}]/g, '');
    return formContext.data.save().then(function() {
        return Xrm.WebApi.updateRecord("sprk_event", eventId, Spaarke.Event._statusPayload(status));
    }).then(function() {
        return formContext.data.refresh(false);
    });
};

/**
 * Action types for Event History JSON entries
 */
Spaarke.Event.ActionType = {
    COMPLETED: "completed",
    CANCELLED: "cancelled",
    RESCHEDULED: "rescheduled",
    REASSIGNED: "reassigned",
    MEMO_ADDED: "memo_added",
    STATUS_CHANGED: "status_changed"
};

// ─────────────────────────────────────────────────────────────────────────────
// Event History Helper (JSON field approach)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Create a new history entry object
 * @param {string} action - Action type (completed, cancelled, etc.)
 * @param {string} details - Optional details/reason
 * @returns {Object} History entry object
 */
Spaarke.Event._createHistoryEntry = function(action, details) {
    var xrm = (window.Xrm || window.parent.Xrm);
    var userSettings = xrm.Utility.getGlobalContext().userSettings;

    return {
        timestamp: new Date().toISOString(),
        action: action,
        userId: userSettings.userId.replace(/[{}]/g, ''),
        userName: userSettings.userName,
        details: details || null
    };
};

/**
 * Append a history entry to the sprk_eventhistory JSON field
 * @param {Object} formContext - The form context
 * @param {string} action - Action type
 * @param {string} details - Optional details/reason
 */
Spaarke.Event._appendHistoryEntry = function(formContext, action, details) {
    var historyAttr = formContext.getAttribute("sprk_eventhistory");
    if (!historyAttr) {
        console.warn("[Event Commands] sprk_eventhistory field not found on form");
        return;
    }

    // Get existing history or start empty array
    var existingHistory = [];
    var currentValue = historyAttr.getValue();
    if (currentValue) {
        try {
            existingHistory = JSON.parse(currentValue);
            if (!Array.isArray(existingHistory)) {
                existingHistory = [];
            }
        } catch (e) {
            console.warn("[Event Commands] Could not parse existing history, starting fresh");
            existingHistory = [];
        }
    }

    // Create and prepend new entry (most recent first)
    var newEntry = Spaarke.Event._createHistoryEntry(action, details);
    existingHistory.unshift(newEntry);

    // Update field
    historyAttr.setValue(JSON.stringify(existingHistory, null, 2));
    console.log("[Event Commands] History entry added:", newEntry);
};

// ─────────────────────────────────────────────────────────────────────────────
// Enable Rules (used by ribbon to enable/disable buttons)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Check if the current event is in an active state (can be completed/cancelled)
 * Active states: Draft, Open, On Hold, Reassigned
 * @param {Object} formContext - The form context (PrimaryControl)
 * @returns {boolean} True if event is active and can be modified
 */
Spaarke.Event.IsEventActive = function(formContext) {
    if (!formContext || !formContext.data || !formContext.data.entity) {
        return false;
    }

    var statusAttr = formContext.getAttribute("statuscode");
    if (!statusAttr) {
        // statuscode is not on the form: fall back to the header statecode
        var stateCode = formContext.getAttribute("statecode");
        return stateCode && stateCode.getValue() === Spaarke.Event.StateCode.ACTIVE;
    }

    return Spaarke.Event.OpenStatuses.indexOf(statusAttr.getValue()) !== -1;
};

/**
 * Check if the current event can be rescheduled
 * @param {Object} formContext - The form context (PrimaryControl)
 * @returns {boolean} True if event can be rescheduled
 */
Spaarke.Event.CanReschedule = function(formContext) {
    // Can reschedule if active and has a due date
    if (!Spaarke.Event.IsEventActive(formContext)) {
        return false;
    }

    var dueDate = formContext.getAttribute("sprk_duedate");
    return dueDate && dueDate.getValue() !== null;
};

// ─────────────────────────────────────────────────────────────────────────────
// BFF calls and dialogs (Complete, Reschedule, Reassign)
// ─────────────────────────────────────────────────────────────────────────────

/** The event routes on the BFF (EventEndpoints.cs). */
Spaarke.Event.Routes = {
    complete: function(eventId) { return "/api/v1/events/" + eventId + "/complete"; },
    dueAssignee: function(eventId) { return "/api/v1/events/" + eventId + "/due-assignee"; }
};

/** The dialog web resources (opened with Xrm.Navigation.navigateTo, target 2). */
Spaarke.Event.Dialogs = {
    complete: "sprk_event_complete_dialog.html",
    reschedule: "sprk_event_reschedule_dialog.html",
    reassign: "sprk_event_reassign_dialog.html"
};

/** The saved event's id without braces, or "" for an unsaved form. */
Spaarke.Event._eventId = function(formContext) {
    var entity = formContext && formContext.data && formContext.data.entity;
    return entity ? String(entity.getId() || "").replace(/[{}]/g, "").toLowerCase() : "";
};

/** The event's primary name (sprk_eventname), or "Event". */
Spaarke.Event._eventName = function(formContext) {
    var attr = formContext.getAttribute("sprk_eventname");
    return (attr && attr.getValue()) || "Event";
};

/** Whether the shared sign-in helpers (bff_auth.js, assignedaccess_postsave.js) are loaded. */
Spaarke.Event._helpersLoaded = function() {
    return typeof Spaarke.BffAuth !== "undefined" && !!Spaarke.BffAuth.getToken &&
        typeof Spaarke.AssignedAccess !== "undefined" && !!Spaarke.AssignedAccess.getApiBaseUrl;
};

/** The message of a failed BFF response: the ProblemDetails detail, else the first validation error, else the title. */
Spaarke.Event._problemText = function(response) {
    var fallback = "HTTP " + response.status;
    return response.text().then(function(text) {
        try {
            var problem = JSON.parse(text);
            if (problem.detail) return problem.detail;
            if (problem.errors) {
                for (var key in problem.errors) {
                    if (problem.errors.hasOwnProperty(key) && problem.errors[key] && problem.errors[key].length) {
                        return String(problem.errors[key][0]);
                    }
                }
            }
            return problem.title || fallback;
        } catch (e) {
            return text || fallback;
        }
    }, function() { return fallback; });
};

/**
 * Call a BFF route as the signed-in user (the secure_child_ribbon.js sign-in: Spaarke.AssignedAccess.getApiBaseUrl, then
 * Spaarke.BffAuth.getToken, then a Bearer fetch). Resolves with the parsed body (or null); rejects with an Error whose
 * message is the server's.
 * @param {string} method - "POST" | "PATCH"
 * @param {string} path - The route path, starting with /api/
 * @param {Object} [body] - JSON body; omitted when undefined
 * @returns {Promise<Object|null>}
 * @private
 */
Spaarke.Event._callBff = function(method, path, body) {
    if (!Spaarke.Event._helpersLoaded()) {
        return Promise.reject(new Error("The sign-in helper for this command is not loaded on this form. Reload the page " +
            "and try again; if it persists, ask an administrator to check the command's libraries."));
    }
    return Spaarke.AssignedAccess.getApiBaseUrl().then(function(baseUrl) {
        return Spaarke.BffAuth.getToken(baseUrl).then(function(token) {
            if (!token) {
                throw new Error("Sign-in needed - reload the page and retry.");
            }
            var init = { method: method, headers: { Accept: "application/json", Authorization: "Bearer " + token } };
            if (body !== undefined) {
                init.headers["Content-Type"] = "application/json";
                init.body = JSON.stringify(body);
            }
            return fetch(baseUrl + path, init);
        });
    }).then(function(response) {
        if (!response.ok) {
            return Spaarke.Event._problemText(response).then(function(text) { throw new Error(text); });
        }
        return response.text().then(function(text) {
            try { return text ? JSON.parse(text) : null; } catch (e) { return null; }
        });
    });
};

/**
 * Run one server-owned change: save the form first when it has unsaved edits (so the refresh does not drop them), call
 * the route, then refresh the form and its command bar and confirm. A failure shows the server's message and writes
 * nothing else.
 * @returns {Promise<boolean>} true when the server accepted the change
 * @private
 */
Spaarke.Event._runServerAction = function(formContext, failureText, successText, method, path, body) {
    var entity = formContext.data.entity;
    var dirty = entity && entity.getIsDirty ? entity.getIsDirty() : false;
    var saved = dirty ? formContext.data.save() : Promise.resolve();
    return saved.then(function() {
        return Spaarke.Event._callBff(method, path, body);
    }).then(function() {
        // The server call succeeded. A refresh that fails after it is NOT an action failure: say so and ask for a reload.
        return new Promise(function(resolve) { resolve(formContext.data.refresh(false)); }).then(function() {
            return true;
        }, function(error) {
            console.error("[Event Commands] The form refresh failed after the change was saved on the server:", error);
            return false;
        });
    }).then(function(refreshed) {
        if (refreshed) {
            try {
                if (formContext.ui && formContext.ui.refreshRibbon) formContext.ui.refreshRibbon();
            } catch (e) { /* the command bar re-evaluates on its own */ }
        }
        Xrm.App.addGlobalNotification({
            type: 2,
            level: 1,
            message: refreshed ? successText : successText + ". Reload the page to see the change.",
            showCloseButton: true
        });
        return true;
    }).catch(function(error) {
        console.error("[Event Commands] " + failureText, error);
        return Promise.resolve(Xrm.Navigation.openAlertDialog({
            title: "Error",
            text: failureText + ": " + (error && error.message ? error.message : String(error))
        })).then(function() { return false; }, function() { return false; });
    });
};

/** The tab's sessionStorage (same origin as the dialog iframes), or null. */
Spaarke.Event._sessionStorage = function() {
    try {
        return window.sessionStorage || null;
    } catch (e) {
        return null;
    }
};

/**
 * Open a dialog web resource and resolve with its result: the object the dialog stored under the one-time key, or null
 * when it was cancelled, escaped or closed without confirming. The key is removed whatever happens.
 * @param {string} webResourceName - A Spaarke.Event.Dialogs value
 * @param {Object} data - What the dialog shows (sent as JSON in navigateTo's data)
 * @param {{width:number,height:number,title:string}} size
 * @returns {Promise<Object|null>}
 * @private
 */
Spaarke.Event._openDialog = function(webResourceName, data, size) {
    var key = "sprk_event_dialog_" + Date.now().toString(36) + "_" + Math.random().toString(36).slice(2);
    var payload = { resultKey: key };
    for (var name in data) {
        if (data.hasOwnProperty(name)) payload[name] = data[name];
    }
    var forget = function() {
        var store = Spaarke.Event._sessionStorage();
        try {
            if (store) store.removeItem(key);
        } catch (e) { /* storage unavailable: nothing to remove */ }
    };
    var read = function() {
        var store = Spaarke.Event._sessionStorage();
        if (!store) return null;
        var raw = null;
        try {
            raw = store.getItem(key);
            store.removeItem(key);
        } catch (e) {
            return null;
        }
        if (!raw) return null;
        try {
            var result = JSON.parse(raw);
            return result && result.confirmed === true ? result : null;
        } catch (e) {
            return null;
        }
    };
    return Xrm.Navigation.navigateTo(
        { pageType: "webresource", webresourceName: webResourceName, data: JSON.stringify(payload) },
        {
            target: 2,
            position: 1,
            width: { value: size.width, unit: "px" },
            height: { value: size.height, unit: "px" },
            title: size.title
        }
    ).then(read, function(error) {
        // navigateTo rejecting means the dialog never opened (a closed or Escaped dialog resolves): not a Cancel.
        forget();
        console.error("[Event Commands] The dialog could not be opened:", error);
        return Promise.resolve(Xrm.Navigation.openAlertDialog({
            title: size.title,
            text: "The dialog could not be opened. " + (error && error.message ? error.message : String(error))
        })).then(function() { return null; }, function() { return null; });
    });
};

/** The words the open-status guard uses for a status the commands do not act on. */
Spaarke.Event._statusLabels = {};
Spaarke.Event._statusLabels[Spaarke.Event.EventStatus.COMPLETED] = "Completed";
Spaarke.Event._statusLabels[Spaarke.Event.EventStatus.CLOSED] = "Closed";
Spaarke.Event._statusLabels[Spaarke.Event.EventStatus.CANCELLED] = "Cancelled";
Spaarke.Event._statusLabels[Spaarke.Event.EventStatus.TRANSFERRED] = "Transferred";
Spaarke.Event._statusLabels[Spaarke.Event.EventStatus.ARCHIVED] = "No Further Action";

/**
 * Before a command opens its dialog: read the SAVED status (the form may not carry statuscode, so the enable rule can show
 * the button on a finished event) and refuse unless it is open work. The enable rules stay display-only; the server stays
 * the authority.
 * @param {string} eventId - The saved event's id
 * @param {string} title - The alert title
 * @param {string} verb - What the command does, past tense ("completed")
 * @returns {Promise<boolean|null>} true to go on; null when the status is not open (the user was told); false when the status could not be read (the user was told)
 * @private
 */
Spaarke.Event._requireOpen = function(eventId, title, verb) {
    return Promise.resolve(Xrm.WebApi.retrieveRecord("sprk_event", eventId, "?$select=statuscode")).then(function(row) {
        var status = row ? row.statuscode : null;
        if (Spaarke.Event.OpenStatuses.indexOf(status) !== -1) return true;
        var label = Spaarke.Event._statusLabels[status];
        return Promise.resolve(Xrm.Navigation.openAlertDialog({
            title: title,
            text: "This event" + (label ? " is " + label + " and" : "") + " cannot be " + verb + ". Only open events " +
                "(Draft, Open, On Hold or Reassigned) can be. Nothing was changed."
        })).then(function() { return null; });
    }, function(error) {
        console.error("[Event Commands] Could not read the event status:", error);
        return Promise.resolve(Xrm.Navigation.openAlertDialog({
            title: title,
            text: "The event's status could not be checked: " + (error && error.message ? error.message : String(error)) +
                " Nothing was changed."
        })).then(function() { return false; });
    });
};

/** True for a saved event; otherwise tells the user to save it first and returns false. */
Spaarke.Event._requireSaved = function(eventId, title) {
    if (eventId) return true;
    Xrm.Navigation.openAlertDialog({ title: title, text: "Save this event first." });
    return false;
};

// ─────────────────────────────────────────────────────────────────────────────
// Command Actions
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Complete Event
 * Opens the complete dialog (a confirmation: the route takes no date or notes - the server records today, in the
 * completing user's time zone, as sprk_completeddate), then POSTs /api/v1/events/{id}/complete.
 * @param {Object} formContext - The form context (PrimaryControl)
 * @returns {Promise<boolean|null>}
 */
Spaarke.Event.CompleteEvent = function(formContext) {
    var eventId = Spaarke.Event._eventId(formContext);
    if (!Spaarke.Event._requireSaved(eventId, "Complete Event")) return Promise.resolve(null);

    return Spaarke.Event._requireOpen(eventId, "Complete Event", "completed").then(function(open) {
        if (open !== true) return null;
        return Spaarke.Event._openDialog(Spaarke.Event.Dialogs.complete,
            { eventName: Spaarke.Event._eventName(formContext) },
            { width: 440, height: 280, title: "Complete Event" }
        );
    }).then(function(result) {
        return result ? Spaarke.Event._executeComplete(formContext) : null;
    });
};

/**
 * Internal: complete the event on the server (status Completed, completed date, event log - EventsCapability.CompleteCoreAsync).
 * @param {Object} formContext - The form context
 * @returns {Promise<boolean>}
 * @private
 */
Spaarke.Event._executeComplete = function(formContext) {
    var eventId = Spaarke.Event._eventId(formContext);
    return Spaarke.Event._runServerAction(formContext, "Failed to complete event", "Event completed successfully",
        "POST", Spaarke.Event.Routes.complete(eventId));
};

/**
 * Cancel Event
 * NOT on the ribbon: the BFF has no cancel route, and this function still writes the status through Xrm.WebApi.
 * Sets status to Cancelled and adds history entry with reason
 * @param {Object} formContext - The form context (PrimaryControl)
 */
Spaarke.Event.CancelEvent = function(formContext) {
    var eventNameAttr = formContext.getAttribute("sprk_eventname");
    var eventName = eventNameAttr ? eventNameAttr.getValue() : "Event";

    // Confirm action (for more sophisticated dialog with reason input, use custom HTML dialog)
    Xrm.Navigation.openConfirmDialog({
        title: "Cancel Event",
        text: "Are you sure you want to cancel \"" + eventName + "\"?",
        confirmButtonLabel: "Cancel Event",
        cancelButtonLabel: "Keep Active"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event._executeCancel(formContext, "");
        }
    });
};

/**
 * Internal: Execute the cancel action
 * @private
 */
Spaarke.Event._executeCancel = function(formContext, reason) {
    // Add history entry
    Spaarke.Event._appendHistoryEntry(
        formContext,
        Spaarke.Event.ActionType.CANCELLED,
        reason || null
    );

    // Save the form
    Spaarke.Event._saveThenSetStatus(formContext, Spaarke.Event.EventStatus.CANCELLED).then(function() {
        Xrm.App.addGlobalNotification({
            type: 2,
            level: 1,
            message: "Event cancelled",
            showCloseButton: true
        });
    }).catch(function(error) {
        console.error("[Event Commands] Cancel save failed:", error);
        Xrm.Navigation.openAlertDialog({
            title: "Error",
            text: "Failed to cancel event: " + error.message
        });
    });
};

/**
 * Reschedule Event
 * Opens the reschedule dialog (new due date, prefilled with the current one as the form shows it), then PATCHes
 * /api/v1/events/{id}/due-assignee with { dueDate }. The route takes no reason, so the dialog asks for none.
 * @param {Object} formContext - The form context (PrimaryControl)
 * @returns {Promise<boolean|null>}
 */
Spaarke.Event.RescheduleEvent = function(formContext) {
    var eventId = Spaarke.Event._eventId(formContext);
    if (!Spaarke.Event._requireSaved(eventId, "Reschedule Event")) return Promise.resolve(null);

    var dueDateAttr = formContext.getAttribute("sprk_duedate");
    var currentDueDate = dueDateAttr ? dueDateAttr.getValue() : null;

    return Spaarke.Event._requireOpen(eventId, "Reschedule Event", "rescheduled").then(function(open) {
        if (open !== true) return null;
        return Spaarke.Event._openDialog(Spaarke.Event.Dialogs.reschedule,
            {
                eventName: Spaarke.Event._eventName(formContext),
                // Task 098: the form's Date Only value is the user's local day - pass it as that calendar date.
                dueDate: currentDueDate ? Spaarke.Event._toDateOnly(currentDueDate) : ""
            },
            { width: 460, height: 360, title: "Reschedule Event" }
        );
    }).then(function(result) {
        if (!result) return null;
        return Spaarke.Event._executeReschedule(formContext, result.dueDate);
    });
};

/**
 * Internal: reschedule on the server. `dueDate` is the dialog's "YYYY-MM-DD" (a calendar day, sent as-is: the route's
 * DueDate is a DateOnly). Anything else is refused here and nothing is sent.
 * @param {Object} formContext - The form context
 * @param {string} dueDate - "YYYY-MM-DD"
 * @returns {Promise<boolean>}
 * @private
 */
Spaarke.Event._executeReschedule = function(formContext, dueDate) {
    var value = String(dueDate || "").trim();
    if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || !Spaarke.Event._parseDateOnly(value)) {
        return Promise.resolve(Xrm.Navigation.openAlertDialog({
            title: "Invalid Date",
            text: "Please choose a valid due date. The event was not changed."
        })).then(function() { return false; });
    }
    var eventId = Spaarke.Event._eventId(formContext);
    return Spaarke.Event._runServerAction(formContext, "Failed to reschedule event",
        "Event rescheduled to " + Spaarke.Event._parseDateOnly(value).toLocaleDateString(),
        "PATCH", Spaarke.Event.Routes.dueAssignee(eventId), { dueDate: value });
};

/** The id and name of one contact lookup from a Web API row, or null. */
Spaarke.Event._contactOf = function(row, column) {
    var id = row && row["_" + column + "_value"];
    if (!id) return null;
    return {
        id: String(id).replace(/[{}]/g, "").toLowerCase(),
        name: row["_" + column + "_value@OData.Community.Display.V1.FormattedValue"] || "(no name)"
    };
};

/**
 * Reassign Event
 * Reads the event's assignee, attorney and paralegal (all contact lookups), opens the reassign dialog, then PATCHes
 * /api/v1/events/{id}/due-assignee with { assigneeContactId }. The route reassigns to a CONTACT (sprk_assignedto), so the
 * choices are contacts: the Assigned Attorney, the Assigned Paralegal, or another contact picked after the dialog.
 * @param {Object} formContext - The form context (PrimaryControl)
 * @returns {Promise<boolean|null>}
 */
Spaarke.Event.ReassignEvent = function(formContext) {
    var eventId = Spaarke.Event._eventId(formContext);
    if (!Spaarke.Event._requireSaved(eventId, "Reassign Event")) return Promise.resolve(null);

    var people = null;
    var stopped = false;
    return Spaarke.Event._requireOpen(eventId, "Reassign Event", "reassigned").then(function(open) {
        if (open !== true) {
            stopped = true;
            return null;
        }
        return Xrm.WebApi.retrieveRecord("sprk_event", eventId,
            "?$select=_sprk_assignedto_value,_sprk_assignedattorney1_value,_sprk_assignedparalegal1_value"
        );
    }).then(function(row) {
        if (stopped) return null;
        people = {
            current: Spaarke.Event._contactOf(row, "sprk_assignedto"),
            attorney: Spaarke.Event._contactOf(row, "sprk_assignedattorney1"),
            paralegal: Spaarke.Event._contactOf(row, "sprk_assignedparalegal1")
        };
        return Spaarke.Event._openDialog(Spaarke.Event.Dialogs.reassign,
            {
                eventName: Spaarke.Event._eventName(formContext),
                currentName: people.current ? people.current.name : "",
                attorneyName: people.attorney ? people.attorney.name : "",
                paralegalName: people.paralegal ? people.paralegal.name : ""
            },
            { width: 480, height: 520, title: "Reassign Event" }
        );
    }).then(function(result) {
        if (!result) return null;
        if (result.choice === "attorney" || result.choice === "paralegal") {
            return people[result.choice];
        }
        if (result.choice === "other") {
            return Xrm.Utility.lookupObjects({ entityTypes: ["contact"], defaultEntityType: "contact", allowMultiSelect: false })
                .then(function(picked) {
                    if (!picked || picked.length === 0) return null;
                    return { id: String(picked[0].id).replace(/[{}]/g, "").toLowerCase(), name: picked[0].name };
                });
        }
        return null;
    }).then(function(assignee) {
        return assignee ? Spaarke.Event._executeReassign(formContext, assignee) : null;
    }).catch(function(error) {
        console.error("[Event Commands] Reassign failed before the server call:", error);
        return Promise.resolve(Xrm.Navigation.openAlertDialog({
            title: "Error",
            text: "Failed to reassign event: " + (error && error.message ? error.message : String(error))
        })).then(function() { return false; });
    });
};

/**
 * Internal: reassign on the server (sprk_assignedto, statuscode Reassigned, reassigned date/by - EventDueAssigneeWrite).
 * @param {Object} formContext - The form context
 * @param {{id:string,name:string}} assignee - The contact
 * @returns {Promise<boolean>}
 * @private
 */
Spaarke.Event._executeReassign = function(formContext, assignee) {
    var eventId = Spaarke.Event._eventId(formContext);
    return Spaarke.Event._runServerAction(formContext, "Failed to reassign event", "Event reassigned to " + assignee.name,
        "PATCH", Spaarke.Event.Routes.dueAssignee(eventId), { assigneeContactId: assignee.id });
};

/**
 * Add Memo to Event
 * Creates the memo through the BFF (POST /api/v1/child-records/sprk_memo: filed under this event, owned by the team the
 * ownership rule names, mapped and stamped by the server), then opens it. Never opens a quick create form and never creates
 * through Xrm.WebApi: a row created that way would bypass the server's field mapping, owner rule and stamp
 * (field-mapping-server-write-path-r1 task 051, FR-24).
 *
 * The command must load, in order: sprk_/scripts/bff_auth.js, sprk_/scripts/assignedaccess_postsave.js and
 * sprk_/scripts/secure_child_ribbon.js (the shared BFF create, Spaarke.SecureChild.Ribbon.createChild). Without them
 * nothing is created and the user is told so.
 * @param {Object} formContext - The form context (PrimaryControl)
 */
Spaarke.Event.AddMemo = function(formContext) {
    var ribbon = typeof Spaarke.SecureChild !== "undefined" ? Spaarke.SecureChild.Ribbon : null;
    if (!ribbon || !ribbon.createChild || !ribbon.hostOf) {
        Xrm.Navigation.openAlertDialog({
            title: "Add Memo",
            text: "The create helper for this command is not loaded on this form. Reload the page and try again; if it " +
                "persists, ask an administrator to check the command's libraries. Nothing was created."
        });
        return Promise.resolve(null);
    }

    var host = ribbon.hostOf(formContext);
    if (!host) {
        Xrm.Navigation.openAlertDialog({ title: "Add Memo", text: "Save this event first, then add a memo to it." });
        return Promise.resolve(null);
    }

    return ribbon.createChild("sprk_memo", host, null).then(function(created) {
        if (!created) {
            return null; // createChild already told the user why nothing was created
        }

        // Memo was created - add history entry, save to persist it, then open the new memo
        Spaarke.Event._appendHistoryEntry(
            formContext,
            Spaarke.Event.ActionType.MEMO_ADDED,
            "Memo: New memo"
        );
        // The memo exists on the server by now, so it opens whatever the event save does. A failed save is told to the user: the
        // history entry above is on the form but not stored, and silence here would look like a finished add.
        var openMemo = function() {
            return Xrm.Navigation.openForm({ entityName: "sprk_memo", entityId: created.id });
        };
        return formContext.data.save().then(function() {
            Xrm.App.addGlobalNotification({
                type: 2,
                level: 1,
                message: "Memo added to event",
                showCloseButton: true
            });
            return openMemo();
        }, function(saveError) {
            console.error("[Event Commands] Add Memo: the event could not be saved after the memo was created:", saveError);
            var told = Xrm.Navigation.openAlertDialog({
                title: "Add Memo",
                text: "The memo was created, but the event could not be saved."
            });
            return Promise.resolve(told).then(openMemo, openMemo);
        });
    }).catch(function(error) {
        console.error("[Event Commands] Add Memo failed:", error);
        return null;
    });
};

/**
 * Close Event
 * Sets status to Closed (no action taken or required)
 * @param {Object} formContext - The form context (PrimaryControl)
 */
Spaarke.Event.CloseEvent = function(formContext) {
    var eventNameAttr = formContext.getAttribute("sprk_eventname");
    var eventName = eventNameAttr ? eventNameAttr.getValue() : "Event";

    Xrm.Navigation.openConfirmDialog({
        title: "Close Event",
        text: "Close \"" + eventName + "\" without action?\n\nThis indicates no action was taken or required.",
        confirmButtonLabel: "Close Event",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event._executeClose(formContext);
        }
    });
};

/**
 * Internal: Execute the close action
 * @private
 */
Spaarke.Event._executeClose = function(formContext) {
    // Add history entry
    Spaarke.Event._appendHistoryEntry(
        formContext,
        Spaarke.Event.ActionType.STATUS_CHANGED,
        "Closed - no action taken or required"
    );

    // Save the form
    Spaarke.Event._saveThenSetStatus(formContext, Spaarke.Event.EventStatus.CLOSED).then(function() {
        Xrm.App.addGlobalNotification({
            type: 2,
            level: 1,
            message: "Event closed",
            showCloseButton: true
        });
    }).catch(function(error) {
        console.error("[Event Commands] Close save failed:", error);
        Xrm.Navigation.openAlertDialog({
            title: "Error",
            text: "Failed to close event: " + error.message
        });
    });
};

/**
 * Archive Event
 * Sets status to Archived AND sets statecode to Inactive to hide the record
 * @param {Object} formContext - The form context (PrimaryControl)
 */
Spaarke.Event.ArchiveEvent = function(formContext) {
    var eventNameAttr = formContext.getAttribute("sprk_eventname");
    var eventName = eventNameAttr ? eventNameAttr.getValue() : "Event";

    Xrm.Navigation.openConfirmDialog({
        title: "Archive Event",
        text: "Archive \"" + eventName + "\"?\n\nThis will hide the event from active views. The record will not be deleted.",
        confirmButtonLabel: "Archive",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event._executeArchive(formContext);
        }
    });
};

/**
 * Internal: Execute the archive action
 * Sets statuscode to No Further Action AND statecode to Inactive
 * @private
 */
Spaarke.Event._executeArchive = function(formContext) {
    // Add history entry before deactivating
    Spaarke.Event._appendHistoryEntry(
        formContext,
        Spaarke.Event.ActionType.STATUS_CHANGED,
        "Archived"
    );

    // Save (history), then set statuscode = No Further Action with statecode = Inactive in ONE update
    Spaarke.Event._saveThenSetStatus(formContext, Spaarke.Event.EventStatus.ARCHIVED).then(function() {
        Xrm.App.addGlobalNotification({
            type: 2,
            level: 1,
            message: "Event archived",
            showCloseButton: true
        });
    }).catch(function(error) {
        console.error("[Event Commands] Archive failed:", error);
        Xrm.Navigation.openAlertDialog({
            title: "Error",
            text: "Failed to archive event: " + error.message
        });
    });
};

/**
 * Put Event On Hold
 * Sets status to On Hold (temporarily paused)
 * @param {Object} formContext - The form context (PrimaryControl)
 */
Spaarke.Event.PutOnHold = function(formContext) {
    var eventNameAttr = formContext.getAttribute("sprk_eventname");
    var eventName = eventNameAttr ? eventNameAttr.getValue() : "Event";

    Xrm.Navigation.openConfirmDialog({
        title: "Put Event On Hold",
        text: "Put \"" + eventName + "\" on hold?",
        confirmButtonLabel: "Put On Hold",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event._executePutOnHold(formContext);
        }
    });
};

/**
 * Internal: Execute put on hold action
 * @private
 */
Spaarke.Event._executePutOnHold = function(formContext) {
    // Add history entry
    Spaarke.Event._appendHistoryEntry(
        formContext,
        Spaarke.Event.ActionType.STATUS_CHANGED,
        "Put on hold"
    );

    // Save the form
    Spaarke.Event._saveThenSetStatus(formContext, Spaarke.Event.EventStatus.ON_HOLD).then(function() {
        Xrm.App.addGlobalNotification({
            type: 2,
            level: 1,
            message: "Event put on hold",
            showCloseButton: true
        });
    }).catch(function(error) {
        console.error("[Event Commands] Put on hold save failed:", error);
        Xrm.Navigation.openAlertDialog({
            title: "Error",
            text: "Failed to put event on hold: " + error.message
        });
    });
};

/**
 * Resume Event (from On Hold)
 * Sets status back to Open
 * @param {Object} formContext - The form context (PrimaryControl)
 */
Spaarke.Event.ResumeEvent = function(formContext) {
    // Add history entry
    Spaarke.Event._appendHistoryEntry(
        formContext,
        Spaarke.Event.ActionType.STATUS_CHANGED,
        "Resumed from on hold"
    );

    // Save the form
    Spaarke.Event._saveThenSetStatus(formContext, Spaarke.Event.EventStatus.OPEN).then(function() {
        Xrm.App.addGlobalNotification({
            type: 2,
            level: 1,
            message: "Event resumed",
            showCloseButton: true
        });
    }).catch(function(error) {
        console.error("[Event Commands] Resume save failed:", error);
        Xrm.Navigation.openAlertDialog({
            title: "Error",
            text: "Failed to resume event: " + error.message
        });
    });
};

// ─────────────────────────────────────────────────────────────────────────────
// Grid Command Support (for bulk actions from Events grid)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Complete multiple events from grid selection
 * @param {Object} selectedControl - The grid control with selected rows
 */
Spaarke.Event.CompleteSelectedEvents = function(selectedControl) {
    var selectedIds = selectedControl.getSelectedRows().getAll().map(function(row) {
        return row.getData().getEntity().getId().replace(/[{}]/g, '');
    });

    if (selectedIds.length === 0) {
        Xrm.Navigation.openAlertDialog({
            title: "No Selection",
            text: "Please select one or more events to complete."
        });
        return;
    }

    Xrm.Navigation.openConfirmDialog({
        title: "Complete Events",
        text: "Mark " + selectedIds.length + " event(s) as complete?",
        confirmButtonLabel: "Complete All",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event._executeBulkComplete(selectedIds, selectedControl);
        }
    });
};

/**
 * Internal: Execute bulk complete
 * Note: Bulk complete updates status but cannot easily append to JSON history field
 * For full audit trail on bulk operations, consider a Power Automate flow
 * @private
 */
Spaarke.Event._executeBulkComplete = function(eventIds, gridControl) {
    // Task 098: sprk_completeddate is Date Only — "YYYY-MM-DD", the user's local day (a timestamp is HTTP 400).
    var now = Spaarke.Event._toDateOnly(new Date());
    var promises = eventIds.map(function(eventId) {
        return Xrm.WebApi.updateRecord("sprk_event", eventId, {
            statuscode: Spaarke.Event.EventStatus.COMPLETED,
            statecode: Spaarke.Event.StateOfStatus[Spaarke.Event.EventStatus.COMPLETED],
            sprk_completeddate: now
            // Note: Cannot append to sprk_eventhistory JSON via WebApi without read-modify-write
            // For bulk history entries, consider a Power Automate flow triggered on status change
        });
    });

    Promise.all(promises)
        .then(function() {
            gridControl.refresh();
            Xrm.App.addGlobalNotification({
                type: 2,
                level: 1,
                message: eventIds.length + " event(s) completed",
                showCloseButton: true
            });
        })
        .catch(function(error) {
            console.error("[Event Commands] Bulk complete failed:", error);
            Xrm.Navigation.openAlertDialog({
                title: "Error",
                text: "Some events failed to complete: " + error.message
            });
            gridControl.refresh();
        });
};

// ─────────────────────────────────────────────────────────────────────────────
// Homepage Grid Commands (Entity main view - bulk operations)
// These functions receive SelectedControlSelectedItemIds (array of GUIDs)
// and SelectedEntityTypeName (entity name string)
// ─────────────────────────────────────────────────────────────────────────────

Spaarke.Event.Homepage = Spaarke.Event.Homepage || {};

/**
 * Complete selected events from HomepageGrid (Entity main view)
 * @param {string[]} selectedIds - Array of selected event GUIDs
 * @param {string} entityName - Entity type name (sprk_event)
 */
Spaarke.Event.Homepage.CompleteSelected = function(selectedIds, entityName) {
    if (!selectedIds || selectedIds.length === 0) {
        Xrm.Navigation.openAlertDialog({
            title: "No Selection",
            text: "Please select one or more events to complete."
        });
        return;
    }

    Xrm.Navigation.openConfirmDialog({
        title: "Complete Events",
        text: "Mark " + selectedIds.length + " event(s) as complete?",
        confirmButtonLabel: "Complete",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event.Homepage._executeBulkStatusUpdate(
                selectedIds,
                Spaarke.Event.EventStatus.COMPLETED,
                "Completed",
                { sprk_completeddate: Spaarke.Event._toDateOnly(new Date()) } // task 098: Date Only, local day
            );
        }
    });
};

/**
 * Close selected events from HomepageGrid
 * @param {string[]} selectedIds - Array of selected event GUIDs
 * @param {string} entityName - Entity type name
 */
Spaarke.Event.Homepage.CloseSelected = function(selectedIds, entityName) {
    if (!selectedIds || selectedIds.length === 0) {
        Xrm.Navigation.openAlertDialog({
            title: "No Selection",
            text: "Please select one or more events to close."
        });
        return;
    }

    Xrm.Navigation.openConfirmDialog({
        title: "Close Events",
        text: "Close " + selectedIds.length + " event(s) without action?",
        confirmButtonLabel: "Close",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event.Homepage._executeBulkStatusUpdate(
                selectedIds,
                Spaarke.Event.EventStatus.CLOSED,
                "Closed"
            );
        }
    });
};

/**
 * Cancel selected events from HomepageGrid
 * @param {string[]} selectedIds - Array of selected event GUIDs
 * @param {string} entityName - Entity type name
 */
Spaarke.Event.Homepage.CancelSelected = function(selectedIds, entityName) {
    if (!selectedIds || selectedIds.length === 0) {
        Xrm.Navigation.openAlertDialog({
            title: "No Selection",
            text: "Please select one or more events to cancel."
        });
        return;
    }

    Xrm.Navigation.openConfirmDialog({
        title: "Cancel Events",
        text: "Cancel " + selectedIds.length + " event(s)?",
        confirmButtonLabel: "Cancel Events",
        cancelButtonLabel: "Keep Active"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event.Homepage._executeBulkStatusUpdate(
                selectedIds,
                Spaarke.Event.EventStatus.CANCELLED,
                "Cancelled"
            );
        }
    });
};

/**
 * Put selected events on hold from HomepageGrid
 * @param {string[]} selectedIds - Array of selected event GUIDs
 * @param {string} entityName - Entity type name
 */
Spaarke.Event.Homepage.OnHoldSelected = function(selectedIds, entityName) {
    if (!selectedIds || selectedIds.length === 0) {
        Xrm.Navigation.openAlertDialog({
            title: "No Selection",
            text: "Please select one or more events to put on hold."
        });
        return;
    }

    Xrm.Navigation.openConfirmDialog({
        title: "Put Events On Hold",
        text: "Put " + selectedIds.length + " event(s) on hold?",
        confirmButtonLabel: "Put On Hold",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event.Homepage._executeBulkStatusUpdate(
                selectedIds,
                Spaarke.Event.EventStatus.ON_HOLD,
                "On Hold"
            );
        }
    });
};

/**
 * Archive selected events from HomepageGrid
 * Sets statuscode=No Further Action AND statecode=Inactive
 * @param {string[]} selectedIds - Array of selected event GUIDs
 * @param {string} entityName - Entity type name
 */
Spaarke.Event.Homepage.ArchiveSelected = function(selectedIds, entityName) {
    if (!selectedIds || selectedIds.length === 0) {
        Xrm.Navigation.openAlertDialog({
            title: "No Selection",
            text: "Please select one or more events to archive."
        });
        return;
    }

    Xrm.Navigation.openConfirmDialog({
        title: "Archive Events",
        text: "Archive " + selectedIds.length + " event(s)?\n\nThis will hide them from active views.",
        confirmButtonLabel: "Archive",
        cancelButtonLabel: "Cancel"
    }).then(function(result) {
        if (result.confirmed) {
            Spaarke.Event.Homepage._executeBulkArchive(selectedIds);
        }
    });
};

/**
 * Internal: Execute bulk status update for HomepageGrid
 * @param {string[]} eventIds - Array of event GUIDs
 * @param {number} newStatus - New statuscode value (a Spaarke.Event.EventStatus)
 * @param {string} statusLabel - Status label for notification message
 * @param {Object} additionalFields - Optional additional fields to update
 * @private
 */
Spaarke.Event.Homepage._executeBulkStatusUpdate = function(eventIds, newStatus, statusLabel, additionalFields) {
    var updateData = Spaarke.Event._statusPayload(newStatus);

    // Merge additional fields if provided
    if (additionalFields) {
        for (var key in additionalFields) {
            if (additionalFields.hasOwnProperty(key)) {
                updateData[key] = additionalFields[key];
            }
        }
    }

    // Clean the IDs (remove braces if present)
    var cleanIds = eventIds.map(function(id) {
        return id.replace(/[{}]/g, '');
    });

    var promises = cleanIds.map(function(eventId) {
        return Xrm.WebApi.updateRecord("sprk_event", eventId, updateData);
    });

    Promise.all(promises)
        .then(function() {
            Xrm.App.addGlobalNotification({
                type: 2,
                level: 1,
                message: eventIds.length + " event(s) set to " + statusLabel,
                showCloseButton: true
            });
            // Refresh the view
            Xrm.Utility.getGlobalContext().getQueryStringParameters();
            // Force page refresh to show updated data
            location.reload();
        })
        .catch(function(error) {
            console.error("[Event Commands] Bulk status update failed:", error);
            Xrm.Navigation.openAlertDialog({
                title: "Error",
                text: "Some events failed to update: " + error.message
            });
        });
};

/**
 * Internal: Execute bulk archive for HomepageGrid
 * Sets statuscode=No Further Action AND statecode=Inactive
 * @param {string[]} eventIds - Array of event GUIDs
 * @private
 */
Spaarke.Event.Homepage._executeBulkArchive = function(eventIds) {
    // Clean the IDs (remove braces if present)
    var cleanIds = eventIds.map(function(id) {
        return id.replace(/[{}]/g, '');
    });

    // Archive = ONE update: statuscode No Further Action + its paired statecode Inactive.
    var promises = cleanIds.map(function(eventId) {
        return Xrm.WebApi.updateRecord("sprk_event", eventId, Spaarke.Event._statusPayload(Spaarke.Event.EventStatus.ARCHIVED));
    });

    Promise.all(promises)
        .then(function() {
            Xrm.App.addGlobalNotification({
                type: 2,
                level: 1,
                message: eventIds.length + " event(s) archived",
                showCloseButton: true
            });
            // Refresh the view
            location.reload();
        })
        .catch(function(error) {
            console.error("[Event Commands] Bulk archive failed:", error);
            Xrm.Navigation.openAlertDialog({
                title: "Error",
                text: "Some events failed to archive: " + error.message
            });
        });
};

/* eslint-enable no-undef */
