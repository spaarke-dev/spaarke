/**
 * Secure-record child "New" commands - subgrids of the children of a project, matter or work assignment
 * (unified-access-control-r2 task 147 r1; owner round 28 item 2, "E2").
 *
 * Web Resource Name: sprk_/scripts/secure_child_ribbon.js   (namespace Spaarke.SecureChild.Ribbon)
 *
 * WHY: a child created by the platform's own "+ New" on a subgrid (the parent prefilled) is created AS THE USER and owned
 * by the user - under a SECURE record that leaves it readable by the user's whole business unit until the reconcile job
 * re-owns it. In the product such a create goes through the BFF instead, which creates it owned by the team the
 * ownership rule names (the Secure Record Owners team under a secure record). So, on a subgrid whose host record is
 * secure, this script:
 *   - HIDES the native "+ New" (an extra enable rule on Mscrm.AddNewRecordFromSubGridStandard: nativeNewAllowed), and
 *   - SHOWS a "New <thing>" command (newChildAvailable) that opens the product's BFF-backed create surface for that table,
 *     filed under the host record:
 *       sprk_todo -> To Do wizard, sprk_event -> Event wizard, sprk_invoice -> Invoice wizard,
 *       sprk_reportcard -> Report Card wizard, sprk_document -> Document Upload wizard,
 *       sprk_communication -> "New Email": the email composer (sprk_emailpage) "Related to" the host, sent through the BFF
 *       (#2908; it replaced the retired Communication page),
 *       sprk_budget, sprk_kpiassessment -> POST /api/v1/child-records/{table} (no wizard of their own),
 *       then the new row opens.
 *     sprk_billingevent is NOT served: ebilling-r1 task 096b (EB-D-201; before it 164a-1, uac-r2 Q6) - an invoice line's new
 *     rows have one server-side owner (extraction, a line decision, Add line in the invoice's review), so its platform
 *     "+ New" is hidden outright in the sprk_BillingEvent RibbonDiff and this script carries no command for it. The
 *     sprk_invoice entry opens the Invoice wizard (a submission): invoices are created only by submission.
 *     For sprk_invoice the platform "+ New" is closed on EVERY host (ns.NATIVE_NEW_CLOSED; the RibbonDiff also hides
 *     AddNewStandard / NewRecord) and the Invoice wizard is the one "New" on every core-record host (a saved matter, project
 *     or work assignment - ns.ROOTS, the records the submission route accepts), whether the host is secure or not.
 *
 * FAIL CLOSED (ADR-003): the native "+ New" is allowed ONLY when the host is a project / matter / work assignment whose
 * sprk_issecure was read (through Xrm.WebApi) and is false, or a party (contact, organization, account - never an
 * ownership parent). A flag that cannot be read, an empty flag, or any other host (a child of a child - an event, a
 * document, an invoice, an analysis, a budget: its secure ancestor is not known here) hides the native command and shows
 * the BFF one, which is right for any host: the BFF files the new record under whatever it names and decides its owner.
 *
 * Not a security boundary on its own: the Create privilege is NOT removed (owner round 28; EB-D-201 narrows this for
 * sprk_invoice only: see projects/ebilling-r1/notes/096b-close-direct-create.md); a native create that slips
 * past (an API client, an import) is re-owned by the reconcile job's recent-changes pass every 2 minutes.
 *
 * Libraries on every command and rule, in order (ribbon commands do not load form libraries):
 *   1. sprk_/scripts/bff_auth.js                 - Spaarke.BffAuth (silent SSO, never a popup - ADR-028 INV-5)
 *   2. sprk_/scripts/assignedaccess_postsave.js  - Spaarke.AssignedAccess.getApiBaseUrl (the BFF base URL)
 *   3. sprk_/scripts/secure_child_ribbon.js      - this file
 * (the leading two as FunctionName="isNaN" - the established ribbon idiom, see AccessRibbons/README.md).
 *
 * ADR-006: a thin ribbon-command script. No plugin (ADR-002). Never throws; a missing helper shows a message. Revision 2.4
 * (spaarke-mda-darkmode-theme-r3 task 061): a wizard launch is offered to the form-level wizard host first and falls
 * back to navigateTo (launchInAppOr).
 */

/* eslint-disable no-undef */
"use strict";

var Spaarke = Spaarke || {};
Spaarke.SecureChild = Spaarke.SecureChild || {};
Spaarke.SecureChild.Ribbon = Spaarke.SecureChild.Ribbon || {};

(function (ns) {
    ns.VERSION = "1.2.0";

    var LOG = "[SecureChild.Ribbon v" + ns.VERSION + "]";

    /** The secure-capable roots: the only hosts whose flag this script reads. */
    ns.ROOTS = { sprk_project: true, sprk_matter: true, sprk_workassignment: true };

    /**
     * r1c: party hosts. A contact, an organization or an account is never an ownership parent (identity tables with no
     * owning business unit - RecordOwnershipResolver.OwnershipParentEntities excludes them), so a child created under
     * one is never under a secure record: the platform "+ New" stays (live inventory: the contact and organization main
     * forms carry a to-do subgrid).
     */
    ns.PARTIES = { contact: true, sprk_organization: true, account: true };

    /**
     * ebilling-r1 task 151c-2: hosts that offer NO "New" child at all, neither the platform "+ New" nor the BFF "New <thing>". The
     * AP export batch's "AP emails" subgrid only lists the emails the server sent for the batch (sprk_communication.sprk_billingexport,
     * a plain reference written by the BFF, not a filing). A message cannot be composed against a batch (no regarding route names it),
     * and the platform "+ New" would create an unfiled email by hand: so neither is offered.
     */
    ns.NO_NEW_HOSTS = { sprk_billingexport: true };

    /**
     * ebilling-r1 task 096b (EB-D-201): tables whose platform "+ New" is closed on EVERY host, secure or not, because their
     * new rows have one server-side owner. For these, nativeNewAllowed answers false and newChildAvailable answers true on a
     * saved core-record host only (ns.ROOTS: the wizard files the invoice under a matter, project or work assignment, the
     * records the submission route accepts): sprk_invoice -> the Invoice wizard, which creates an invoice only by submission.
     * The ribbon passes the table as a string parameter; a call with none (the Add KPI command) behaves as before.
     */
    ns.NATIVE_NEW_CLOSED = { sprk_invoice: true };

    /**
     * field-mapping-server-write-path-r1 task 051 (FR-24): tables whose platform subgrid "+ New" is redirected on EVERY host that
     * can own them, secure or not. The platform command creates the row as the user, with no field mapping, owner rule or search
     * default applied; the BFF command creates it through the one server-side create owner. A party host (never an ownership
     * parent) and a form with no saved record (no parent to file under) keep the platform command, as before. Unlike
     * NATIVE_NEW_CLOSED, the BFF command is offered on every saved host (not only on the core records), because each of these
     * tables is filed under whatever host names it. The ribbon passes the table as a string parameter (the secure-child template
     * does for every entity); a call with none behaves as before.
     */
    ns.NATIVE_NEW_REDIRECTED = {
        sprk_todo: true, sprk_event: true, sprk_reportcard: true, sprk_document: true, sprk_communication: true,
        sprk_budget: true, sprk_kpiassessment: true
    };

    /** Wizard code pages (envelope: entityType / entityId / bffBaseUrl - sprk_wizard_commands.js). */
    ns.WIZARDS = {
        sprk_todo: { page: "sprk_createtodowizard", title: "Create New To Do" },
        sprk_event: { page: "sprk_createeventwizard", title: "Create New Event" },
        sprk_invoice: { page: "sprk_createinvoicewizard", title: "Create New Invoice" },
        sprk_reportcard: { page: "sprk_createreportcardwizard", title: "Create New Report Card" }
    };

    /**
     * Tables created through POST /api/v1/child-records/{table}, then opened (no wizard of their own). r1c: the live
     * inventory of every main form adds the KPI assessment (matter, project and report card forms) - the new row is a named
     * draft filed under the host; its form asks for the rest. ebilling-r1 task 164a-1 (uac-r2 Q6): the billing event's
     * "New Billing Event" is removed (the BFF no longer creates an invoice line on this route).
     */
    ns.CREATE_THEN_OPEN = {
        sprk_budget: { label: "budget" },
        sprk_kpiassessment: { label: "KPI assessment" },
        // Task 051 (FR-24): the Event form's "Add Memo" (Spaarke.Event.AddMemo) creates the memo through the BFF, not a quick create.
        sprk_memo: { label: "memo" }
    };

    /** Every child table this script serves (the template's per-entity instances must stay within it). */
    ns.TABLES = ["sprk_todo", "sprk_event", "sprk_invoice", "sprk_reportcard", "sprk_document", "sprk_communication", "sprk_budget",
        "sprk_kpiassessment"];

    var DIALOG_OPTIONS = { target: 2, width: { value: 60, unit: "%" }, height: { value: 70, unit: "%" } };
    // The email composer's size: openEmailCompose uses the OOB create-form modal size (70% x 80%).
    var COMPOSE_OPTIONS = { target: 2, width: { value: 70, unit: "%" }, height: { value: 80, unit: "%" } };

    function cleanId(id) {
        return String(id || "").replace(/[{}]/g, "").toLowerCase();
    }

    /** The host record of a subgrid command: { entity, id } from the form context, or null (unsaved / no form). */
    ns.hostOf = function (primaryControl) {
        try {
            var entity = primaryControl && primaryControl.data && primaryControl.data.entity;
            if (!entity) return null;
            var id = cleanId(entity.getId());
            if (!id) return null;
            return { entity: entity.getEntityName(), id: id };
        } catch (error) {
            return null;
        }
    };

    /**
     * Whether the host is secure: true / false, or null when it cannot be told (unreadable, empty, or not a root).
     * Resolves; never rejects. Read through Xrm.WebApi every time (owner round 28 item 2: "enable rules read sprk_issecure
     * through Xrm.WebApi") - the stored value, never the form's in-memory copy, which Make Secure / Remove Secure may not
     * have refreshed yet.
     */
    ns.hostSecureFlag = function (primaryControl) {
        var host = ns.hostOf(primaryControl);
        if (!host || !ns.ROOTS[host.entity]) {
            return Promise.resolve(null);
        }

        try {
            return Xrm.WebApi.retrieveRecord(host.entity, host.id, "?$select=sprk_issecure").then(function (row) {
                var flag = row && row.sprk_issecure;
                return typeof flag === "boolean" ? flag : null;
            }, function (error) {
                console.warn(LOG, "sprk_issecure could not be read; the platform New stays hidden.", error);
                return null;
            });
        } catch (error) {
            return Promise.resolve(null);
        }
    };

    /**
     * EnableRule added to the native subgrid "+ New" (Mscrm.AddNewRecordFromSubGridStandard): true ONLY when the host is
     * a root read as NOT secure. A host that is not a form record (no parent) keeps the native command - it prefills
     * nothing. Returns a promise (UCI waits for it). `table` (optional): a table in NATIVE_NEW_CLOSED never allows it.
     */
    ns.nativeNewAllowed = function (primaryControl, table) {
        if (table && ns.NATIVE_NEW_CLOSED[table]) {
            return false;
        }
        var host = ns.hostOf(primaryControl);
        if (host && ns.NO_NEW_HOSTS[host.entity]) {
            return false;
        }
        if (!host || ns.PARTIES[host.entity]) {
            return true;
        }
        if (table && ns.NATIVE_NEW_REDIRECTED[table]) {
            return false;
        }
        return ns.hostSecureFlag(primaryControl).then(function (flag) { return flag === false; });
    };

    /** EnableRule for the "New <thing>" command: the exact complement of nativeNewAllowed (one of the two is shown), except NO_NEW_HOSTS, where neither is. A NATIVE_NEW_CLOSED table shows it on a saved core-record host (ns.ROOTS) only. */
    ns.newChildAvailable = function (primaryControl, table) {
        var host = ns.hostOf(primaryControl);
        if (host && table && ns.NATIVE_NEW_CLOSED[table]) {
            return !!ns.ROOTS[host.entity];
        }
        if (!host || ns.PARTIES[host.entity] || ns.NO_NEW_HOSTS[host.entity]) {
            return false;
        }
        if (table && ns.NATIVE_NEW_REDIRECTED[table]) {
            return true;
        }
        return ns.hostSecureFlag(primaryControl).then(function (flag) { return flag !== false; });
    };

    function alert(title, text) {
        try {
            Xrm.Navigation.openAlertDialog({ title: title, text: text });
        } catch (error) {
            console.error(LOG, title + ": " + text, error);
        }
    }

    function helpersLoaded() {
        return typeof Spaarke.BffAuth !== "undefined" && !!Spaarke.BffAuth.getToken &&
            typeof Spaarke.AssignedAccess !== "undefined" && !!Spaarke.AssignedAccess.getApiBaseUrl;
    }

    function refresh(selectedControl, primaryControl) {
        try {
            if (selectedControl && selectedControl.refresh) selectedControl.refresh();
            else if (primaryControl && primaryControl.data) primaryControl.data.refresh(false);
        } catch (error) {
            console.warn(LOG, "The subgrid could not be refreshed:", error);
        }
    }

    /**
     * spaarke-mda-darkmode-theme-r3 task 061 (FR-20; ADR-006 revision 2.4): the wizards offered first to the form-level
     * wizard host (the FormWizardHost PCF, task 060), which publishes window.top.__sprkInAppWizardOpener =
     * { version: 1, open(name, data), isAlive() } (IN_APP_WIZARD_OPENER_GLOBAL in wizardLaunchers.ts). They open in
     * SprkModal instead of the platform dialog frame. The same list and helper are in sprk_wizard_commands.js. The email
     * page is not offered: it always uses navigateTo.
     */
    ns.IN_APP_WIZARDS = {
        sprk_creatematterwizard: true,
        sprk_createprojectwizard: true,
        sprk_createeventwizard: true,
        sprk_createtodowizard: true,
        sprk_createreportcardwizard: true,
        sprk_createinvoicewizard: true,
        sprk_createworkassignmentwizard: true,
        sprk_documentuploadwizard: true,
        sprk_summarizefileswizard: true,
        sprk_createiprightwizard: true,
        sprk_iprightactions: true
    };

    var IN_APP_OPENER_GLOBAL = "__sprkInAppWizardOpener";

    /** The form-level host's opener (version 1), or null: none published, another version, or window.top not readable. */
    function inAppOpener() {
        try {
            var opener = window.top && window.top[IN_APP_OPENER_GLOBAL];
            return opener && opener.version === 1 && typeof opener.open === "function" ? opener : null;
        } catch (error) {
            return null; // a cross-origin top window throws on access
        }
    }

    /**
     * Offers the launch to the form-level host, with the same page name and data string navigateTo gets. "closed" (the
     * wizard ran) runs onClosed; "busy" (another in-app wizard is open) opens nothing; "not-handled", no opener, another
     * version, or an opener that throws or rejects runs fallback (today's navigateTo call). Never throws.
     */
    function launchInAppOr(page, data, onClosed, fallback) {
        var opener = ns.IN_APP_WIZARDS[page] === true ? inAppOpener() : null;
        if (!opener) {
            return fallback();
        }
        var pending;
        try {
            pending = Promise.resolve(opener.open(page, data));
        } catch (error) {
            console.warn(LOG, "The in-app wizard host failed; opening the dialog instead.", error);
            return fallback();
        }
        return pending.then(function (status) {
            if (status === "closed") return onClosed();
            if (status === "busy") return undefined;
            return fallback();
        }, function (error) {
            console.warn(LOG, "The in-app wizard host failed; opening the dialog instead.", error);
            return fallback();
        }).catch(function (error) {
            console.error(LOG, "The wizard launch failed:", error);
        });
    }

    function openPage(page, data, title, options, selectedControl, primaryControl) {
        return launchInAppOr(page, data, function () { refresh(selectedControl, primaryControl); }, function () {
            return Xrm.Navigation.navigateTo(
                { pageType: "webresource", webresourceName: page, data: data },
                Object.assign({}, options, { title: title })
            ).then(function () { refresh(selectedControl, primaryControl); },
                function () { refresh(selectedControl, primaryControl); });
        });
    }

    /** The host's display name, for the upload wizard's label ('' when none). */
    function hostName(primaryControl) {
        try {
            var primary = primaryControl.data.entity.getPrimaryAttributeValue && primaryControl.data.entity.getPrimaryAttributeValue();
            return primary || "";
        } catch (error) {
            return "";
        }
    }

    /** ProblemDetails `detail` (else `title`) of a failed BFF answer - the server's own words. */
    function problemText(response) {
        return response.text().then(function (text) {
            try {
                var problem = JSON.parse(text);
                return problem.detail || problem.title || ("HTTP " + response.status);
            } catch (e) {
                return text || ("HTTP " + response.status);
            }
        }, function () { return "HTTP " + response.status; });
    }

    /**
     * The child's lookup to the host (from the subgrid's relationship) as a Web API bind key, via metadata.
     *
     * A plain-script copy of the shared discoverNavProps in @spaarke/ui-components (PolymorphicResolverService.ts): a
     * ribbon web resource has no module system and cannot import it (#2909). It follows the same rules: the logical
     * names are lowercased, because the metadata endpoint answers a wrong-case name with HTTP 200 and an EMPTY list
     * (SRFR-050), and an empty list is warned about, naming the table.
     */
    function bindKeyFor(childTable, hostEntity, selectedControl) {
        var attribute = null;
        try {
            var relationship = selectedControl && selectedControl.getRelationship && selectedControl.getRelationship();
            attribute = relationship && relationship.attributeName;
        } catch (e) { /* fall through to metadata only */ }

        var childLower = String(childTable).toLowerCase();
        var hostLower = String(hostEntity).toLowerCase();
        var attributeLower = attribute ? String(attribute).toLowerCase() : null;
        var url = Xrm.Utility.getGlobalContext().getClientUrl() + "/api/data/v9.2/EntityDefinitions(LogicalName='" + childLower +
            "')/ManyToOneRelationships?$select=ReferencingAttribute,ReferencingEntityNavigationPropertyName,ReferencedEntity";
        return fetch(url, { headers: { Accept: "application/json" }, credentials: "include" }).then(function (response) {
            if (!response.ok) throw new Error("metadata HTTP " + response.status);
            return response.json();
        }).then(function (body) {
            var relationships = body.value || [];
            if (relationships.length === 0) {
                console.warn(LOG, "Nav-prop discovery returned zero entries for entity=\"" + childTable + "\" (normalized \"" +
                    childLower + "\"). Verify it is a real entity logical name.");
            }
            var candidates = relationships.filter(function (r) {
                return r.ReferencedEntity === hostLower && (!attributeLower || r.ReferencingAttribute === attributeLower);
            });
            if (candidates.length !== 1) {
                throw new Error("the " + childTable + " -> " + hostEntity + " lookup is not unique (" + candidates.length + ")");
            }
            return candidates[0].ReferencingEntityNavigationPropertyName + "@odata.bind";
        });
    }

    function entitySetOf(logicalName) {
        var url = Xrm.Utility.getGlobalContext().getClientUrl() + "/api/data/v9.2/EntityDefinitions(LogicalName='" +
            String(logicalName).toLowerCase() + "')?$select=EntitySetName,PrimaryNameAttribute";
        return fetch(url, { headers: { Accept: "application/json" }, credentials: "include" }).then(function (response) {
            if (!response.ok) throw new Error("metadata HTTP " + response.status);
            return response.json();
        });
    }

    /**
     * Creates a child of the host through POST /api/v1/child-records/{table} (owned by the team the ownership rule names, mapped
     * and stamped by the server) and resolves { id } of the new row, or null after telling the user why nothing was created.
     * Never creates through Xrm.WebApi, and never falls back to it. Used by the subgrid commands (createThenOpen) and by
     * Spaarke.Event.AddMemo / Spaarke.KpiRibbon (task 051, FR-24). `selectedControl` (the subgrid) is optional: without it the
     * host lookup is found by metadata alone and must be unique.
     */
    ns.createChild = function (childTable, host, selectedControl) {
        var label = ns.CREATE_THEN_OPEN[childTable].label;
        if (!helpersLoaded()) {
            alert("New " + label,
                "The sign-in helper for this command is not loaded on this form. Reload the page and try again; if it " +
                "persists, ask an administrator to check the command's libraries. Nothing was created.");
            return Promise.resolve(null);
        }
        return Spaarke.AssignedAccess.getApiBaseUrl().then(function (baseUrl) {
            return Spaarke.BffAuth.getToken(baseUrl).then(function (token) {
                if (!token) {
                    alert("New " + label, "Sign-in needed - reload the page and retry. Nothing was created.");
                    return null;
                }
                return Promise.all([bindKeyFor(childTable, host.entity, selectedControl), entitySetOf(host.entity), entitySetOf(childTable)])
                    .then(function (parts) {
                        var payload = {};
                        payload[parts[2].PrimaryNameAttribute] = "New " + label;
                        payload[parts[0]] = "/" + parts[1].EntitySetName + "(" + host.id + ")";
                        return fetch(baseUrl + "/api/v1/child-records/" + childTable, {
                            method: "POST",
                            headers: { "Content-Type": "application/json", Accept: "application/json", Authorization: "Bearer " + token },
                            body: JSON.stringify(payload)
                        });
                    })
                    .then(function (response) {
                        if (!response.ok) {
                            return problemText(response).then(function (text) {
                                alert("New " + label, text + " Nothing was created.");
                                return null;
                            });
                        }
                        return response.json().then(function (body) {
                            return { id: cleanId(body.id) };
                        });
                    });
            });
        }).catch(function (error) {
            console.error(LOG, "createChild failed:", error);
            alert("New " + label, "The record could not be created now. Try again in a moment. Nothing was created.");
            return null;
        });
    };

    /** sprk_budget, sprk_kpiassessment: create through the BFF (owned by the team the rule names), then open the new record. */
    function createThenOpen(childTable, host, primaryControl, selectedControl) {
        return ns.createChild(childTable, host, selectedControl).then(function (created) {
            if (!created) return null;
            refresh(selectedControl, primaryControl);
            return Xrm.Navigation.openForm({ entityName: childTable, entityId: created.id });
        });
    }

    /**
     * Command: "New <thing>" on a subgrid of a secure (or unverifiable) host. Opens the product's BFF-backed create surface
     * for `childTable`, filed under the host. Never falls back to the platform New.
     * @param {object} primaryControl - the host form context
     * @param {object} selectedControl - the subgrid
     * @param {string} childTable - the subgrid's table (a template parameter)
     */
    ns.newChild = function (primaryControl, selectedControl, childTable) {
        try {
            var host = ns.hostOf(primaryControl);
            if (!host) {
                alert("New record", "Save this record first, then add to it.");
                return;
            }
            if (!helpersLoaded()) {
                alert("New record",
                    "The sign-in helper for this command is not loaded on this form. Reload the page and try again; if it " +
                    "persists, ask an administrator to check the command's libraries.");
                return;
            }

            Spaarke.AssignedAccess.getApiBaseUrl().then(function (baseUrl) {
                var bff = "&bffBaseUrl=" + encodeURIComponent(baseUrl);
                var wizard = ns.WIZARDS[childTable];
                if (wizard) {
                    // The wizard opens filed under the host (useWizardPageBootstrap / the To Do page read entityType,
                    // entityId and recordName); its create goes through the BFF.
                    return openPage(wizard.page,
                        "entityType=" + host.entity + "&entityId=" + host.id +
                        "&recordName=" + encodeURIComponent(hostName(primaryControl)) + bff,
                        wizard.title, DIALOG_OPTIONS, selectedControl, primaryControl);
                }
                if (childTable === "sprk_document") {
                    return openPage("sprk_documentuploadwizard",
                        "parentEntityType=" + encodeURIComponent(host.entity) + "&parentEntityId=" + encodeURIComponent(host.id) +
                        "&parentEntityName=" + encodeURIComponent(hostName(primaryControl)) + bff,
                        "Upload Documents", DIALOG_OPTIONS, selectedControl, primaryControl);
                }
                if (childTable === "sprk_communication") {
                    // #2908: the email composer (sprk_emailpage, the page openEmailCompose opens), "Related to" the host.
                    // The parameter names mirror composeRegardingParams in @spaarke/ui-components (this script cannot
                    // import it). The composer sends through the BFF.
                    return openPage("sprk_emailpage",
                        "compose=new&regardingType=" + encodeURIComponent(String(host.entity).toLowerCase()) +
                        "&regardingId=" + encodeURIComponent(host.id) +
                        "&regardingName=" + encodeURIComponent(hostName(primaryControl)),
                        "New Email", COMPOSE_OPTIONS, selectedControl, primaryControl);
                }
                if (ns.CREATE_THEN_OPEN[childTable]) {
                    return createThenOpen(childTable, host, primaryControl, selectedControl);
                }
                alert("New record", "This table has no Spaarke create command. Nothing was created.");
                return null;
            }).catch(function (error) {
                console.error(LOG, "newChild failed:", error);
                alert("New record", "The record could not be created now. Try again in a moment. Nothing was created.");
            });
        } catch (error) {
            console.error(LOG, "newChild failed:", error);
            alert("New record", "The record could not be created now. Try again in a moment.");
        }
    };
})(Spaarke.SecureChild.Ribbon);
