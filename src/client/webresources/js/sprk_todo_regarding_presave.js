/**
 * Smart To Do — Regarding Pre-Save Handler
 *
 * Companion form script for the RegardingResolver virtual PCF
 * (`Spaarke.Controls.RegardingResolver`) bound to the OOB MDA To Do main form
 * `eca59df4-1364-f111-ab0c-7ced8ddc4cc6`. Smart To Do R4 task R4-051 (D).
 *
 * # Purpose
 *
 * The RegardingResolver PCF writes the 5 polymorphic-regarding fields via
 * `Xrm.WebApi.updateRecord` through the shared
 * `PolymorphicResolverService.applyResolverFields` (ADR-024, FR-21). This call
 * succeeds when the host record already has a GUID (UPDATE mode). On a NEW
 * record (CREATE mode, form type === 1), the PCF cannot call `updateRecord`
 * because the row does not yet exist — the resolver payload it computes
 * returns from `applyRegardingSelection` but is not persisted.
 *
 * The bound `regardingRecordType` output property IS propagated to the form
 * natively via `notifyOutputChanged()`, so on CREATE the form already has the
 * lookup discriminator set. This handler bridges the gap for the OTHER FOUR
 * resolver fields (`sprk_regardingrecordid`, `sprk_regardingrecordname`,
 * `sprk_regardingrecordurl`, and the chosen `sprk_regarding<X>` lookup) so they
 * ride the form's INSERT transaction.
 *
 * Mirrors the AssociationResolver convention of calling
 * `Xrm.Page.getAttribute(fieldName).setValue(value)` to stage values into the
 * form's pending-attribute buffer (see
 * `src/client/pcf/AssociationResolver/handlers/FieldMappingHandler.ts`
 * `applyToForm`).
 *
 * # Contract with the RegardingResolver PCF
 *
 * On selection, the PCF SHOULD surface a pending payload on a stable global
 * seam so this handler can pick it up at OnSave time:
 *
 *   ```
 *   window.__sprk_regarding_pending__ = {
 *     hostEntity: "sprk_todo",
 *     entityType: "sprk_matter",
 *     entitySet: "sprk_matters",
 *     navProp: "sprk_RegardingMatter",   // navigation property name (PascalCase)
 *     recordId: "00000000-0000-0000-0000-000000000000",
 *     recordName: "Smith v. Jones",
 *     recordUrl: "https://contoso.crm.dynamics.com/main.aspx?...",  // optional
 *     recordNumber: "MAT-2026-00042",    // optional; target's business-key number
 *                                        //   from sprk_regardingrecordnumberfield
 *                                        //   (populated by SRFR-020/032)
 *
 *     // v1.3.0 (FR-26) — the access edge. See "Core-ancestor stamps" below.
 *     clearLookups: ["sprk_regardingproject"],          // emptied
 *     ancestorStamps: [
 *       { entityType: "sprk_matter", entitySet: "sprk_matters",
 *         lookupAttribute: "sprk_regardingmatter",
 *         recordId: "00000000-0000-0000-0000-000000000000" }
 *     ]
 *   };
 *   ```
 *
 * # Core-ancestor stamps (v1.3.0 — unified-access-control-r2 task 051 / FR-26)
 *
 * A CHILD record (to-do, event, document, communication…) does not get access
 * from being *referenced* by a parent. It inherits through a DENORMALIZED
 * core-record ancestor lookup that the child row itself carries — the evaluator
 * tests `child.sprk_regarding{core} ∈ {accessible core ids}` in ONE hop and
 * cannot walk a chain. That lookup IS the access boundary.
 *
 * On CREATE the stamp MUST ride the INSERT, which is why it is staged here
 * rather than written afterwards: a crash between "row created" and "row
 * stamped" leaves a child nobody can reach.
 *
 * `clearLookups` is the reparent half. A user can pick parent A and then parent
 * B before ever saving; without staging A's clear the INSERT would carry both
 * lookups (an FR-13 violation) and both ancestor stamps (the stale-stamp
 * over-grant). A column that is also the chosen lookup or a stamp is never cleared.
 *
 * ## Form-composition prerequisite (read this before blaming the code)
 *
 * `formContext.getAttribute(name)` returns null for a column that is not ON THE
 * FORM — that is how `sprk_regardingrecordurl` came to be silently skipped for
 * two releases (SRFR-043). Every core-ancestor lookup the host can carry must
 * therefore be present on the CREATE form, hidden if you like. When one is
 * missing this handler logs `console.error` naming the exact column: a stamp
 * that cannot be staged is a silent under-grant, not a cosmetic gap, so it is
 * deliberately noisier than the `console.warn` used for the cosmetic fields.
 * There is NO post-create update fallback by design.
 *
 * If the seam is not populated (older PCF, or user cleared selection),
 * this handler is a no-op (the form save proceeds; on UPDATE mode the PCF has
 * already written all 5 fields directly).
 *
 * # Form events to register
 *
 * 1. **OnLoad** — `Spaarke.SmartTodo.RegardingPreSave.onLoad`
 *    (registers the OnSave handler via `addOnSave`; pass execution context: Yes)
 * 2. **OnSave** is registered programmatically by `onLoad` — DO NOT also wire
 *    OnSave directly in the form designer.
 *
 * # Constraints (smart-todo-r4 spec)
 *
 * - FR-21: All resolver writes route through `applyResolverFields`. This
 *   handler does NOT reimplement mutual-exclusivity — for new records, the
 *   PCF has already prepared the @odata.bind payload via the shared service
 *   and surfaces it on the window seam. This script only TRANSCRIBES that
 *   payload onto form attributes.
 * - FR-23: All 5 fields persisted atomically. On CREATE, by staging via
 *   `setValue` BEFORE save, all 5 fields ride the INSERT transaction.
 * - NFR-03: No hardcoded environment URLs, app IDs, or GUIDs in this script.
 * - NFR-04: Form-designer changes propagate to the SmartTodo hybrid modal
 *   iframe with no R4 source change. This handler is solution-portable
 *   (web resource) so the iframe re-renders with the new behavior on the
 *   next form load.
 * - NFR-09: Deployed via the SmartTodoWebResources solution wrapper (see
 *   `projects/smart-todo-r4/notes/d-form-bind-instructions.md`).
 *
 * # Version
 *
 * v1.5.1 — the script completes what the control already put on the form, and nothing
 *          more (2027-01-01, #5200):
 *          - the payload is looked for in this window and the ones above it, because
 *            Dataverse runs form scripts in an inner frame;
 *          - it must be made for this table, and the record id on the form must be its
 *            record (the lookup decides only while that column is empty). Any other
 *            payload is ignored and stays where it is;
 *          - only what differs is written: a form that is complete is left as it is;
 *          - no column is forced into the save any more (v1.4.0). A value set by script is
 *            sent because it changed, on a locked control too; a forced column would be
 *            sent again with every later save of the open form;
 *          - the payload is removed after a successful save, not before.
 * v1.5.0 — the payload is taken only when the form being saved confirms it: the
 *          lookup it names or sprk_regardingrecordid holds its record on THIS
 *          form. The choice then wins as a whole, also over a lookup changed by
 *          hand afterwards, so a row never mixes two records. Otherwise nothing is
 *          staged and it is logged. Needs RegardingResolver 1.6.16, which puts a
 *          pick on the form at once (2027-01-01, #5193)
 * v1.4.0 — every lookup this script stages or clears gets setSubmitMode("always"),
 *          because the four sprk_regarding{core} controls are now read-only on the
 *          to-do / event / communication / analysis forms and a disabled control
 *          must not drop a staged value from the INSERT (2026-10-03,
 *          unified-access-control-r2 task 168, owner round 8 item 3)
 * v1.3.0 — FR-26: core-ancestor stamp + reparent-clear staging (2026-09-04,
 *          unified-access-control-r2 task 051)
 * v1.2.0 — SRFR-040: sprk_regardingrecordnumber support (2026-07-02)
 * v1.1.0 — R4-052: read-only / disabled form-type defensive skip (2026-06-11)
 * v1.0.0 — initial implementation (smart-todo-r4 task R4-051, 2026-06-10)
 *
 * @namespace Spaarke.SmartTodo.RegardingPreSave
 */

/* eslint-disable no-undef */
"use strict";

var Spaarke = window.Spaarke || {};
Spaarke.SmartTodo = Spaarke.SmartTodo || {};
Spaarke.SmartTodo.RegardingPreSave = Spaarke.SmartTodo.RegardingPreSave || {};

(function (ns) {
    // -----------------------------------------------------------------------
    // Constants
    // -----------------------------------------------------------------------

    /** Version for diagnostic logging. */
    ns.VERSION = "1.5.1";

    /**
     * Resolver text/url fields written verbatim from the pending payload.
     * The lookup @odata.bind keys are dynamic per selected entity type.
     */
    var TEXT_FIELDS = ["sprk_regardingrecordid", "sprk_regardingrecordname", "sprk_regardingrecordurl", "sprk_regardingrecordnumber"];

    /** Global seam name shared with the RegardingResolver PCF. */
    var PENDING_GLOBAL = "__sprk_regarding_pending__";

    // -----------------------------------------------------------------------
    // OnLoad — register OnSave handler
    // -----------------------------------------------------------------------

    /**
     * Form OnLoad handler. Registers the OnSave bridge programmatically so the
     * form designer only needs to wire this one entry point.
     *
     * @param {object} executionContext - Form execution context (pass first param: Yes)
     */
    ns.onLoad = function (executionContext) {
        try {
            var formContext = executionContext.getFormContext();
            if (!formContext || !formContext.data || !formContext.data.entity) {
                console.warn("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] onLoad — formContext unavailable, skipping");
                return;
            }
            formContext.data.entity.addOnSave(ns.onSave);
            if (typeof formContext.data.entity.addOnPostSave === "function") {
                formContext.data.entity.addOnPostSave(ns.onPostSave);
            }
            console.log("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] OnSave handler registered");
        } catch (err) {
            console.error("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] onLoad error:", err);
        }
    };

    // -----------------------------------------------------------------------
    // OnSave — bridge the PCF's pending payload onto form attributes
    // -----------------------------------------------------------------------

    /**
     * Form OnSave handler. On a CREATE (formType === 1) save, completes the form from
     * the RegardingResolver PCF's pending payload, so all resolver fields ride the
     * INSERT transaction. Only what differs from the payload is written.
     *
     * No-op when:
     *   - formType is not CREATE (the PCF already wrote a saved record; a read-only or
     *     disabled form is never written)
     *   - no window holds a payload made on this form
     *
     * Never blocks the save: any failure logs to console and returns silently.
     *
     * @param {object} executionContext - Form execution context
     */
    ns.onSave = function (executionContext) {
        applied = null;
        try {
            var formContext = executionContext.getFormContext();
            if (!formContext) {
                return;
            }

            // FormType 1 = Create. Other values: 2=Update, 3=Read-Only, 4=Disabled,
            // 6=Bulk Edit, 0=Undefined.
            var formType = (formContext.ui && formContext.ui.getFormType) ? formContext.ui.getFormType() : null;
            if (formType !== 1) {
                return;
            }

            var holder = findPendingWindow(formContext);
            if (!holder) {
                return;
            }
            var pending = holder[PENDING_GLOBAL];
            var chosenLookup = pending.lookupAttribute || deriveLookupAttribute(pending.entityType);
            var changed = [];

            // 1. Text/url fields. With the record id on the form they were put there together with it, perhaps
            //    more completely than in the payload: only an empty one is filled.
            for (var i = 0; i < TEXT_FIELDS.length; i++) {
                fillTextIfEmpty(formContext, TEXT_FIELDS[i], pending[textKeyForField(TEXT_FIELDS[i])], changed);
            }

            // 2. Lookups of an earlier choice. Never one that step 3 or 4 sets.
            var allStamps = (Array.isArray(pending.ancestorStamps) ? pending.ancestorStamps : []).filter(function (stamp) {
                return stamp && stamp.lookupAttribute && stamp.recordId;
            });
            var stamps = allStamps.filter(function (stamp) { return stamp.lookupAttribute !== chosenLookup; });
            (Array.isArray(pending.clearLookups) ? pending.clearLookups : []).forEach(function (column) {
                var isSet = column === chosenLookup || stamps.some(function (stamp) { return stamp.lookupAttribute === column; });
                if (typeof column === "string" && column && !isSet) {
                    clearLookupIfPresent(formContext, column, changed);
                }
            });

            // 3. The chosen sprk_regarding<entity> lookup.
            var chosenHeld = setLookupIfPresent(
                formContext, chosenLookup, pending.recordId, pending.recordName || "", pending.entityType, changed
            );

            // 4. FR-26 — the core-ancestor stamps. This is the access edge: a stamp whose column is
            //    not on this form is an ERROR, not a warn. There is NO post-create update fallback.
            //    A core record chosen directly is its own stamp, set in step 3 with its name.
            allStamps.forEach(function (stamp) {
                var held = stamp.lookupAttribute === chosenLookup
                    ? chosenHeld
                    : setLookupIfPresent(formContext, stamp.lookupAttribute, stamp.recordId, "", stamp.entityType, changed);
                if (!held) {
                    console.error(
                        "[SmartTodo.RegardingPreSave v" + ns.VERSION + "] FR-26: could not stage core-ancestor stamp \"" +
                            stamp.lookupAttribute + "\" (" + stamp.entityType + " " + stamp.recordId + ") — the column " +
                            "is not an attribute on this form, so it cannot ride the INSERT. Add the column to the " +
                            "form (hidden is fine). This record will NOT inherit that ancestor's access."
                    );
                }
            });

            // 5. The sprk_regardingrecordtype lookup is already set by the PCF
            //    via notifyOutputChanged() (bound output). No staging needed here.

            console.log("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Form completed for INSERT", {
                entityType: pending.entityType,
                recordId: pending.recordId,
                changed: changed
            });
            applied = { holder: holder, pending: pending };
        } catch (err) {
            // NEVER block the save — log and let the form proceed.
            console.error("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] onSave error:", err);
        }
    };

    /** The payload the last OnSave used, and its window: what a successful save removes. */
    var applied = null;

    /**
     * Form PostSave handler (v1.5.1, #5200). Removes the payload once its record is saved. After a save that did
     * not go through it stays: the same new form still needs it.
     *
     * @param {object} executionContext - Form execution context
     */
    ns.onPostSave = function (executionContext) {
        try {
            var args = executionContext.getEventArgs();
            if (!applied || !args || !args.getIsSaveSuccess()) {
                return;
            }
            var done = applied;
            applied = null;
            if (done.holder[PENDING_GLOBAL] === done.pending && isOfThisForm(executionContext.getFormContext(), done.pending)) {
                delete done.holder[PENDING_GLOBAL];
            }
        } catch (err) {
            console.warn("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] onPostSave error:", err);
        }
    };

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    /**
     * v1.5.1 (#5200) — the nearest window, from this one upwards, whose payload was made on the form being saved;
     * null when there is none. A window of another origin cannot be read and ends the walk.
     */
    function findPendingWindow(formContext) {
        var current = window;
        var other = false;
        for (;;) {
            var pending;
            var parent;
            try {
                pending = current[PENDING_GLOBAL];
                parent = current.parent;
            } catch (_) {
                break;
            }
            if (pending && typeof pending === "object") {
                if (isOfThisForm(formContext, pending)) {
                    return current;
                }
                other = true;
            }
            if (!parent || parent === current) {
                break;
            }
            current = parent;
        }
        if (other) {
            console.warn(
                "[SmartTodo.RegardingPreSave v" + ns.VERSION + "] The form being saved does not hold the pending " +
                    "related record; nothing staged"
            );
        }
        return null;
    }

    /**
     * Whether the payload was made on the form being saved (#5193, #5200): made for its table, and the record id on
     * the form is the payload's record. A lookup changed by hand after the pick does not undo the choice. Only while
     * the record id is empty or not on the form does the lookup the payload names decide.
     */
    function isOfThisForm(formContext, pending) {
        try {
            if (!pending.entityType || !pending.recordId || pending.hostEntity !== formContext.data.entity.getEntityName()) {
                return false;
            }
            var recordId = formContext.getAttribute("sprk_regardingrecordid");
            var held = recordId ? recordId.getValue() : null;
            if (held) {
                return sameId(held, pending.recordId);
            }
            var lookupName = pending.lookupAttribute || deriveLookupAttribute(pending.entityType);
            var lookup = lookupName ? formContext.getAttribute(lookupName) : null;
            var value = lookup ? lookup.getValue() : null;
            return Boolean(value && value[0]) && sameId(value[0].id, pending.recordId);
        } catch (err) {
            console.warn("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Could not read the form:", err);
            return false;
        }
    }

    /** Compares two record ids, whatever their case and braces. An empty id matches nothing. */
    function sameId(a, b) {
        var clean = function (id) {
            return String(id || "").replace(/[{}]/g, "").trim().toLowerCase();
        };
        return clean(a) !== "" && clean(a) === clean(b);
    }

    /**
     * Map a destination attribute logical name to the corresponding key on the
     * pending payload object. Today the schema is 1:1 lowercased; kept as a
     * function so future renames stay isolated here.
     */
    function textKeyForField(fieldName) {
        switch (fieldName) {
            case "sprk_regardingrecordid": return "recordId";
            case "sprk_regardingrecordname": return "recordName";
            case "sprk_regardingrecordnumber": return "recordNumber";
            case "sprk_regardingrecordurl": return "recordUrl";
            default: return fieldName;
        }
    }

    /**
     * Derive the sprk_regarding<X> lookup attribute logical name from the
     * regarding target entity type. Mirrors the convention encoded in
     * `TODO_REGARDING_CATALOG` (lookupAttribute property). Used only as a
     * fallback when the PCF didn't surface `lookupAttribute` directly.
     *
     * Examples:
     *   sprk_matter         -> sprk_regardingmatter
     *   sprk_communication  -> sprk_regardingcommunication
     *   contact             -> sprk_regardingcontact
     */
    function deriveLookupAttribute(entityType) {
        if (!entityType || typeof entityType !== "string") {
            return null;
        }
        var t = entityType.toLowerCase();
        // Standard Spaarke prefix
        if (t.indexOf("sprk_") === 0) {
            return "sprk_regarding" + t.substring("sprk_".length);
        }
        // OOB entities (contact, etc.)
        return "sprk_regarding" + t;
    }

    /** Fills a text attribute that is on the form and empty. A value already there stays. */
    function fillTextIfEmpty(formContext, fieldName, value, changed) {
        try {
            var attr = formContext.getAttribute(fieldName);
            if (!attr) {
                console.warn("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Attribute not on form: " + fieldName);
                return;
            }
            if (value && !attr.getValue()) {
                attr.setValue(value);
                changed.push(fieldName);
            }
        } catch (err) {
            console.warn("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Failed to set " + fieldName + ":", err);
        }
    }

    /**
     * Puts a record in a lookup attribute, unless the lookup already holds it.
     *
     * @returns {boolean} true when the form holds the record afterwards; false when the
     *   attribute is absent or the set threw. The caller decides how loud that is —
     *   cosmetic for the chosen lookup, an FR-26 access hole for a core-ancestor stamp.
     */
    function setLookupIfPresent(formContext, fieldName, recordId, recordName, entityType, changed) {
        try {
            var attr = fieldName ? formContext.getAttribute(fieldName) : null;
            if (!attr) {
                console.warn(
                    "[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Lookup attribute not on form: " + fieldName
                );
                return false;
            }
            var value = attr.getValue();
            if (value && value[0] && sameId(value[0].id, recordId)) {
                return true;
            }
            attr.setValue([
                { id: String(recordId).replace(/[{}]/g, ""), name: recordName || "", entityType: entityType }
            ]);
            changed.push(fieldName);
            return true;
        } catch (err) {
            console.warn("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Failed to set lookup " + fieldName + ":", err);
            return false;
        }
    }

    /**
     * Empties a lookup attribute that holds something (FR-26: the lookup or stamp of an earlier choice on the same
     * new form). A column that is not on the form has nothing to clear: a warn, not an error.
     */
    function clearLookupIfPresent(formContext, fieldName, changed) {
        try {
            var attr = formContext.getAttribute(fieldName);
            if (!attr) {
                console.warn(
                    "[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Lookup attribute not on form (clear skipped): " + fieldName
                );
                return;
            }
            if (attr.getValue()) {
                attr.setValue(null);
                changed.push(fieldName);
            }
        } catch (err) {
            console.warn("[SmartTodo.RegardingPreSave v" + ns.VERSION + "] Failed to clear lookup " + fieldName + ":", err);
        }
    }

    // -----------------------------------------------------------------------
    // Exports for test harnesses (no-op in MDA runtime)
    // -----------------------------------------------------------------------

    if (typeof module !== "undefined" && module.exports) {
        module.exports = {
            onLoad: ns.onLoad,
            onSave: ns.onSave,
            onPostSave: ns.onPostSave,
            VERSION: ns.VERSION
        };
    }
})(Spaarke.SmartTodo.RegardingPreSave);
