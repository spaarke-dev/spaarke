/**
 * Record Decisions - ribbon launcher (spaarke-intake-pipeline-r1 task 018, FR-11)
 *
 * The "Decisions" ribbon button on a main form opens the Record Decisions dialog: the open Decide items of THIS record, decided in the
 * shared DecisionWizard without leaving the form. This script is INVOCATION ONLY (ADR-006): it calls `Xrm.Navigation.navigateTo` on the
 * `sprk_recorddecisions` code page with the record's table and id, then refreshes the form when the dialog closes. It calls no BFF route,
 * handles no token, makes no Xrm.WebApi call and holds no decision logic: the code page reads the items, shows Claim from the server's plan
 * and records through the commit route (ADR-002).
 *
 * Nothing here names a table: the same command on any form opens that record's decisions.
 *
 * Web Resource Name: sprk_recorddecisions_launcher.js
 *
 * Ribbon (EnableRule: form saved, not create; no other rule):
 *   <JavaScriptFunction Library="$webresource:sprk_recorddecisions_launcher.js" FunctionName="Spaarke.RecordDecisions.open">
 *     <CrmParameter Value="PrimaryControl" />
 *   </JavaScriptFunction>
 *
 * The dialog is the platform's `navigateTo` frame, centred, at the shared "wizard" size (OOB_MODAL_SIZES.wizard, 60% x 70%; a test pins the
 * literals below to that preset). Its title is the only header; the code page renders no envelope of its own.
 *
 * Unsaved edits are saved first (the page reads the SAVED record's items); a failed save shows the platform error and opens nothing.
 * The form is refreshed whenever the dialog closes (confirmed, cancelled or errored), as the wizard dialogs do.
 */

/* eslint-disable no-undef */
"use strict";

var Spaarke = Spaarke || {};
Spaarke.RecordDecisions = Spaarke.RecordDecisions || {};

(function (ns) {
    /** Version for diagnostic logging. */
    ns.VERSION = "1.0.0";

    /** Web resource name of the Record Decisions code page. */
    var PAGE_WEBRESOURCE = "sprk_recorddecisions";

    /** Dialog options: a centred platform dialog at the shared wizard size (OOB_MODAL_SIZES.wizard). The title is the only header. */
    var DIALOG_OPTIONS = {
        target: 2,
        position: 1,
        width: { value: 60, unit: "%" },
        height: { value: 70, unit: "%" },
        title: "Record Decisions"
    };

    /**
     * What a failure is, for the log: its type and numeric code only. Never its message or the error object: a save failure can name a
     * field value of the record, and record text is not logged. (The user sees the failure in the platform error dialog.)
     */
    function describeError(err) {
        var type = err && typeof err.name === "string" ? err.name : typeof err;
        var code = err && typeof err.errorCode === "number" ? err.errorCode : null;
        return code === null ? { type: type } : { type: type, code: code };
    }

    /**
     * Ribbon Action: open the Record Decisions dialog for the form's record, then refresh the form when it closes.
     *
     * @param {object} primaryControl - the form context (ribbon `PrimaryControl`)
     */
    ns.open = function (primaryControl) {
        try {
            if (!primaryControl || !primaryControl.data || !primaryControl.data.entity) {
                Xrm.Navigation.openAlertDialog({ text: "Form context is not available. Save the record and try again." });
                return;
            }
            var entity = primaryControl.data.entity;
            var entityName = entity.getEntityName();
            var recordIdRaw = entity.getId();
            if (!entityName || !recordIdRaw) {
                Xrm.Navigation.openAlertDialog({ text: "Save the record before opening its decisions." });
                return;
            }
            var recordId = String(recordIdRaw).replace(/[{}]/g, "").toLowerCase();

            var refreshForm = function () {
                try {
                    if (primaryControl && primaryControl.data) {
                        primaryControl.data.refresh(false);
                    }
                } catch (refreshErr) {
                    console.warn("[RecordDecisions v" + ns.VERSION + "] form refresh failed:", refreshErr);
                }
            };

            var openDialog = function () {
                try {
                    Xrm.Navigation.navigateTo(
                        {
                            pageType: "webresource",
                            webresourceName: PAGE_WEBRESOURCE,
                            data: "entity=" + encodeURIComponent(entityName) + "&id=" + encodeURIComponent(recordId)
                        },
                        DIALOG_OPTIONS
                    ).then(refreshForm, refreshForm);
                } catch (err) {
                    console.error("[RecordDecisions v" + ns.VERSION + "] open dialog error:", err);
                    Xrm.Navigation.openAlertDialog({ text: "Unable to open the decisions. See console for details." });
                }
            };

            var isDirty = typeof entity.getIsDirty === "function" && entity.getIsDirty() === true;
            if (isDirty && typeof primaryControl.data.save === "function") {
                primaryControl.data.save().then(openDialog, function (saveErr) {
                    console.error("[RecordDecisions v" + ns.VERSION + "] save before decisions failed:", describeError(saveErr));
                    Xrm.Navigation.openErrorDialog({
                        message: (saveErr && saveErr.message) || "The record could not be saved, so its decisions were not opened."
                    });
                });
                return;
            }
            openDialog();
        } catch (err) {
            console.error("[RecordDecisions v" + ns.VERSION + "] open error:", err);
            Xrm.Navigation.openAlertDialog({ text: "Unable to open the decisions. See console for details." });
        }
    };
})(Spaarke.RecordDecisions);
