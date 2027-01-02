/**
 * IP Right and IP Family main forms (spaarke-ip-module-r1 task 040, FR-24, FR-07).
 *
 * Web Resource Name: sprk_ipright_form.js   (namespace Spaarke.IpRight)
 * Registered by:     scripts/Deploy-IpMatterManagementUi.ps1
 *   - IP Right form  -> OnLoad Spaarke.IpRight.onLoad       (pass execution context)
 *   - IP Family form -> OnLoad Spaarke.IpRight.onLoadFamily (pass execution context)
 *   - IP Renewal form -> OnLoad Spaarke.IpRight.onLoadRenewal (pass execution context; task 060). This form alone also needs
 *     sprk_/scripts/bff_auth.js and sprk_/scripts/assignedaccess_postsave.js, registered before this library.
 *   - IP Renewal ribbon (SpaarkeMaster Entities/sprk_iprenewal/RibbonDiff.xml) -> the enable rules and commands of 4, with the same
 *     two libraries loaded first.
 *
 * What it does (and nothing else):
 *   1. SECTIONS BY FILING TYPE. A right has one filing type (sprk_filingtypeid). The filing type's reference row lists
 *      the form sections it needs (sprk_ipfilingtype_ref.sprk_formsections, a comma-separated list such as
 *      "Core,Numbers,Dates,Parties,Parent,Priority,PatentFacts"). Every form section named "sec_<name>" is shown when
 *      <name> is in the list (case-insensitive) and hidden when it is not. A section whose name does not start with
 *      "sec_" is never touched. A section name the forms need that is not on a filing-type row is added to the row's
 *      list too, never only to the form (task 040 criterion 6), so this script reads the vocabulary; it does not own it.
 *      Opening another right re-runs OnLoad, so the sections follow that right's filing type.
 *   2. PCT DATE. The National Phase Entry Date control is shown only when the filing type's route is "PCT national
 *      phase" or "Regional phase of a PCT" (fact contract 1.4.0: it is null on every other route). The Allowance Date
 *      needs no rule: it is on the form for every filing type that lists the Dates section. On the same two routes the
 *      Filing Date is labelled "International Filing Date"; on every other one it has its own label.
 *   3. READ-ONLY. Columns the BFF manages (classification, numbers, family, parent, stage, lifecycle, access, base dates) are
 *      disabled. The form XML already carries disabled="true" on these controls; this is the belt-and-braces layer so a
 *      maker re-adding a control, or a form built before this version, cannot leave one editable. A model-driven form
 *      writes straight to Dataverse on save, so only the BFF-owned columns being locked stops a form edit from
 *      bypassing the IP write path (spike item d; FR-07).
 *   4. RENEWAL PERIOD CHANGED BY HAND (IP Renewal form). The notice "Reported as closed by mistake", or "The state could not be read"
 *      when the read fails, or, on a period that a person closed, that it can't be shown while the feature is not available. While one
 *      of them is shown the agent's payment confirmation is not editable. The rules and the
 *      launchers of "Close period", "Closed by mistake", "Record true outcome" and "Change decision": a command is offered only when the server says that
 *      it is available; the page sprk_iprightactions does the change through the BFF.
 *   5. DECIDED ON (IP Renewal form) is shown only beside a decision or an outcome. An open period whose standing decision was taken back
 *      keeps the date, for the BFF's own use, and nobody has decided it.
 *
 * This script NEVER writes a record (ADR-002 WP-2, project rule: forms preview, the BFF writes). Its only data calls are
 * Xrm.WebApi.retrieveRecord on the filing-type reference row and, for 4, two GETs of the BFF. Pinned by ipRightForm.test.ts
 * and ipRenewalForm.test.ts (no create / update / delete / upsert / execute call, and the source contains none).
 *
 * Failure behaviour: no filing type on the form (a new record) or a failed read shows the base sections (Core,
 * Numbers, Dates, Parties) and logs one console.warn; it never throws into the form.
 *
 * @namespace Spaarke.IpRight
 * @version 1.1.3
 */
var Spaarke = window.Spaarke || {};
Spaarke.IpRight = Spaarke.IpRight || {};

(function (ns) {
  "use strict";

  ns.VERSION = "1.1.3";

  var FILING_TYPE_COLUMN = "sprk_filingtypeid";
  var FILING_TYPE_TABLE = "sprk_ipfilingtype_ref";
  var SECTION_PREFIX = "sec_";
  var LOG = "[IpRightForm]";

  /** Shown when the filing type is unknown (a new record) or its row cannot be read. */
  var BASE_SECTIONS = ["core", "numbers", "dates", "parties"];

  /** sprk_ipfilingtype_ref.sprk_route values for "PCT national phase" and "Regional phase of a PCT". */
  var NATIONAL_PHASE_ROUTES = [659490002, 659490004];
  var NATIONAL_PHASE_DATE_COLUMN = "sprk_nationalphaseentrydate";
  var FILING_DATE_COLUMN = "sprk_filingdate";
  var INTERNATIONAL_FILING_DATE_LABEL = "International Filing Date";

  /**
   * Columns of sprk_ipright the BFF owns or derives (RecordTableRules.Ip.cs: FixedAfterCreate + WriterOnly + server-owned),
   * plus the engine and feed columns and the renewal-instruction group (no write path stamps its set-by / set-on yet).
   * The Deploy-IpMatterManagementUi.ps1 -Verify step reads the same list from the form XML.
   */
  ns.RIGHT_READ_ONLY = [
    "sprk_iptype", "sprk_officeid", "sprk_filingtypeid", "sprk_parentrightid", "sprk_familyid", "sprk_regardingipfamily",
    "sprk_referencenumber", "sprk_referencenumbernorm", "sprk_referencenumberalias",
    "sprk_applicationnumber", "sprk_applicationnumbernorm", "sprk_publicationnumber", "sprk_publicationnumbernorm",
    "sprk_publicationkindcode", "sprk_registrationnumber", "sprk_registrationnumbernorm", "sprk_registrationkindcode",
    "sprk_internationalnumber", "sprk_internationalnumbernorm", "sprk_identitynumbernorm", "sprk_identitydiscriminator",
    "sprk_lifecycle", "sprk_st27state", "sprk_st27stage", "sprk_stageid", "sprk_closedreasonid",
    "sprk_entitysize", "sprk_markform", "sprk_kindofmark", "sprk_register",
    "sprk_officestatuscode", "sprk_officestatustext", "sprk_officestatusdate", "sprk_nextrenewaldate",
    "sprk_renewalscope", "sprk_renewalinstruction", "sprk_renewalinstructionfromperiod", "sprk_renewalservicestartdate",
    "sprk_renewalinstructionsetby", "sprk_renewalinstructionseton",
    "sprk_issecure", "sprk_accesspermission", "sprk_securitybu",
    // The base dates: fixed after create (IpBaseDateRule.BaseDateColumns); changed only through PATCH /api/ip/rights/{id}/base-date.
    "sprk_filingdate", "sprk_nationalphaseentrydate"
  ];

  /** Columns of sprk_ipfamily the BFF owns (RecordTableRules.Ip.cs) plus the renewal-instruction group. */
  ns.FAMILY_READ_ONLY = [
    "sprk_iptype", "sprk_referencenumber", "sprk_referencenumbernorm", "sprk_referencenumberalias", "sprk_firstfilingrightid",
    "sprk_renewalscope", "sprk_renewalinstruction", "sprk_renewalinstructionfromperiod", "sprk_renewalservicestartdate",
    "sprk_renewalinstructionsetby", "sprk_renewalinstructionseton",
    "sprk_issecure", "sprk_accesspermission", "sprk_securitybu"
  ];

  /**
   * Columns of sprk_iprenewal the BFF or the rules engine owns (task 060, FR-21, design 9.2): the period, the dates the engine
   * computes, the decision group (recorded only through the BFF decision path, W5), the outcome and pipeline state, the date it was
   * paid, the basis facts and the engine reference. A person edits the payer, the money and the agent confirmation only. Landing
   * columns are not on the form. The Deploy-IpMatterManagementUi.ps1 step reads this same list for the form XML and -Verify.
   */
  ns.RENEWAL_READ_ONLY = [
    "sprk_rightid", "sprk_designitemid", "sprk_classesrenewed", "sprk_periodnumber", "sprk_periodscovered",
    "sprk_basisdate", "sprk_basiskind", "sprk_duedate", "sprk_graceperiodend", "sprk_instructiondeadline", "sprk_originalduedate",
    "sprk_manuallypinned", "sprk_duewithgrantfee",
    "sprk_decision", "sprk_decisionactor", "sprk_decidedbyid", "sprk_decidedon", "sprk_decisionreason",
    "sprk_outcome", "sprk_pipeline", "sprk_paidon",
    "sprk_entitysizeapplied", "sprk_claimscount", "sprk_classordesigncount",
    "sprk_engineruleref", "sprk_engineruleversion", "sprk_regardingipfamily"
  ];

  /** filing type id -> { sections: string[] | null, route: number | null }. Reference data does not change inside a page. */
  var cache = {};
  /** Latest apply per form, so a slow read for a record the user has already left cannot overwrite the current one. */
  var applyCounter = 0;
  /** The filing date's label on the form, kept while the international one is shown. */
  var ownFilingDateLabel = "Filing Date";

  // ---------------------------------------------------------------- pure helpers

  /** "Core, Numbers,Dates" -> ["core","numbers","dates"]. Null / empty / non-string -> []. */
  ns.parseSections = function (text) {
    if (typeof text !== "string") { return []; }
    return text.split(",").map(function (s) { return s.trim().toLowerCase(); }).filter(function (s) { return s.length > 0; });
  };

  /** True when the route code is a PCT national-phase or regional-phase route. */
  ns.isNationalPhaseRoute = function (route) {
    return NATIONAL_PHASE_ROUTES.indexOf(Number(route)) >= 0;
  };

  function sectionKey(sectionName) {
    if (typeof sectionName !== "string" || sectionName.indexOf(SECTION_PREFIX) !== 0) { return null; }
    return sectionName.substring(SECTION_PREFIX.length).toLowerCase();
  }

  // ---------------------------------------------------------------- form operations

  function lockColumns(formContext, columns) {
    columns.forEach(function (column) {
      var attribute = formContext.getAttribute(column);
      if (!attribute) { return; }
      attribute.controls.forEach(function (control) {
        if (control && typeof control.setDisabled === "function") { control.setDisabled(true); }
      });
    });
  }

  /** Shows the sections whose key is in `listed`, hides the other "sec_" sections. */
  ns.applySections = function (formContext, listed) {
    formContext.ui.tabs.forEach(function (tab) {
      tab.sections.forEach(function (section) {
        var key = sectionKey(section.getName());
        if (key !== null) { section.setVisible(listed.indexOf(key) >= 0); }
      });
    });
  };

  function setNationalPhaseDateVisible(formContext, visible) {
    var control = formContext.getControl(NATIONAL_PHASE_DATE_COLUMN);
    if (control && typeof control.setVisible === "function") { control.setVisible(visible); }
  }

  /** Labels the filing date for the route: every control of the column. The label it had comes back when the filing type leaves the two routes. */
  function setFilingDateLabel(formContext, international) {
    var attribute = formContext.getAttribute(FILING_DATE_COLUMN);
    if (!attribute) { return; }
    attribute.controls.forEach(function (control) {
      if (!control || typeof control.setLabel !== "function" || typeof control.getLabel !== "function") { return; }
      var label = control.getLabel();
      if (international) {
        if (label === INTERNATIONAL_FILING_DATE_LABEL) { return; }
        ownFilingDateLabel = label;
        control.setLabel(INTERNATIONAL_FILING_DATE_LABEL);
      } else if (label === INTERNATIONAL_FILING_DATE_LABEL) {
        control.setLabel(ownFilingDateLabel);
      }
    });
  }

  /** What depends on the route: the PCT date's visibility and the filing date's label. */
  function applyRoute(formContext, route) {
    var phase = ns.isNationalPhaseRoute(route);
    setNationalPhaseDateVisible(formContext, phase);
    setFilingDateLabel(formContext, phase);
  }

  function filingTypeId(formContext) {
    var attribute = formContext.getAttribute(FILING_TYPE_COLUMN);
    var value = attribute ? attribute.getValue() : null;
    if (!value || !value.length || !value[0].id) { return null; }
    return String(value[0].id).replace(/[{}]/g, "").toLowerCase();
  }

  /** Reads (once per id) the filing type's section list and route. Resolves { sections, route } or rejects. */
  function readFilingType(id) {
    if (cache[id]) { return Promise.resolve(cache[id]); }
    return Xrm.WebApi.retrieveRecord(FILING_TYPE_TABLE, id, "?$select=sprk_formsections,sprk_route").then(function (row) {
      var entry = {
        sections: ns.parseSections(row ? row.sprk_formsections : null),
        route: row && row.sprk_route !== undefined && row.sprk_route !== null ? Number(row.sprk_route) : null
      };
      cache[id] = entry;
      return entry;
    });
  }

  /** Applies the filing type's sections, the PCT date rule and the filing date's label to the form. Safe to call repeatedly. */
  ns.refresh = function (formContext) {
    var token = ++applyCounter;
    var id = filingTypeId(formContext);

    if (!id) {
      ns.applySections(formContext, BASE_SECTIONS);
      applyRoute(formContext, null);
      return Promise.resolve();
    }

    return readFilingType(id).then(function (entry) {
      if (token !== applyCounter) { return; }
      // A filing type that lists nothing is a data defect, not "hide everything": fall back to the base sections.
      ns.applySections(formContext, entry.sections.length > 0 ? entry.sections : BASE_SECTIONS);
      applyRoute(formContext, entry.route);
    }).catch(function (error) {
      if (token !== applyCounter) { return; }
      console.warn(LOG, "could not read the filing type's form sections; showing the base sections.", error && error.message ? error.message : error);
      ns.applySections(formContext, BASE_SECTIONS);
      applyRoute(formContext, null);
    });
  };

  // ---------------------------------------------------------------- the renewal period: its state and its four commands

  /** Reported as closed by mistake, or not known: one notice, replaced in place. */
  ns.RENEWAL_NOTICE_ID = "sprk_ip_renewal_mistake";

  /** The payment confirmation of the agent, which a person edits on this form: not offered while the period counts as not settled. */
  ns.RENEWAL_CONFIRM_COLUMNS = ["sprk_agentconfirmation", "sprk_agentconfirmedby", "sprk_agentconfirmedon"];

  ns.RENEWAL_READ_TIMEOUT_MS = 20000;

  var ACTIONS_PAGE = "sprk_iprightactions";
  var CLOSE_ROUTE = "close-period";
  var MISTAKE_ROUTE = "closed-by-mistake";
  var DECISION_ROUTE = "decision";
  var NOT_AVAILABLE = "ip_renewal_close_not_available";
  var TASK_CLOSE_IN_PROGRESS = "ip_renewal_task_close_in_progress";
  var PERIOD_NOT_OPEN = "ip_renewal_period_not_open";
  /** What the routes answer for good (409): the right is not active, or the row is none of its renewal history. Such a period has no report. */
  var TAKES_NO_REPORT = [PERIOD_NOT_OPEN, "ip_renewal.history_unreadable"];
  var OUTCOME_COLUMN = "sprk_outcome";
  var DECIDED_BY_COLUMN = "sprk_decidedbyid";
  /** sprk_iprenewal.sprk_decision: Undecided. */
  var DECISION_UNDECIDED = 100000000;

  /** sprk_iprenewal.sprk_outcome: Paid by another channel, Not payable. Only a period closed with one of them can be reported. */
  var CLOSED_BY_HAND = [100000001, 100000002];
  /** The ribbon asks its rules one after the other: one read answers them all. */
  var READ_KEPT_MS = 5000;

  /** "route/id" -> { at, answer: Promise }. */
  var reads = {};
  /** renewal id -> { order, answer } of the newest answer. */
  var newest = {};
  var readCounter = 0;
  /** The controls this script disabled for the notice, so that it enables no other one. */
  var held = [];

  /** The saved record of the form as a bare lower-case GUID, or "". */
  function savedRecordId(formContext) {
    try {
      var id = String(formContext.data.entity.getId() || "").replace(/[{}]/g, "").toLowerCase();
      return /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(id) ? id : "";
    } catch (e) {
      return "";
    }
  }

  /**
   * One GET of the renewal routes, as the person. Never rejects: { kind: "answer", body }, { kind: "notAvailable" } (the server says
   * so, or it does not have the route yet), { kind: "noReport" } (TAKES_NO_REPORT) or { kind: "failed" }.
   */
  function askRoute(id, route) {
    return new Promise(function (resolve) {
      var controller = typeof AbortController === "function" ? new AbortController() : null;
      var timer = setTimeout(function () {
        if (controller) { controller.abort(); }
        settle({ kind: "failed" }, "no answer in time");
      }, ns.RENEWAL_READ_TIMEOUT_MS);

      var settled = false;
      function settle(answer, why) {
        if (settled) { return; } // the abort of a read that took too long
        settled = true;
        clearTimeout(timer);
        if (why) { console.warn(LOG, "could not read " + route + " of the renewal:", why); }
        resolve(answer);
      }

      Promise.resolve().then(function () {
        return Spaarke.AssignedAccess.getApiBaseUrl();
      }).then(function (baseUrl) {
        var options = { method: "GET", headers: { "Accept": "application/json" } };
        if (controller) { options.signal = controller.signal; }
        return Spaarke.BffAuth.authenticatedFetch(baseUrl + "/api/ip/renewals/" + id + "/" + route, options, baseUrl);
      }).then(function (response) {
        if (!response) { return settle({ kind: "failed" }, "no sign-in"); }
        return Promise.resolve(response.json()).catch(function () { return null; }).then(function (body) {
          if (response.ok) {
            return body && typeof body === "object" ? settle({ kind: "answer", body: body }) : settle({ kind: "failed" }, "unreadable answer");
          }
          var code = body && (body.errorCode || body.reasonCode);
          if (code === NOT_AVAILABLE || (!code && (response.status === 404 || response.status === 405))) {
            return settle({ kind: "notAvailable" });
          }
          if (response.status === 409 && TAKES_NO_REPORT.indexOf(code) >= 0) { return settle({ kind: "noReport" }); }
          return settle({ kind: "failed" }, "status " + response.status);
        });
      }).catch(function (error) {
        settle({ kind: "failed" }, error && error.name ? error.name : "error");
      });
    });
  }

  /** askRoute, shared for a few seconds by everybody who asks the same. A failure is not kept. */
  function readRoute(id, route) {
    var key = route + "/" + id;
    var kept = reads[key];
    if (kept && Date.now() - kept.at < READ_KEPT_MS) { return kept.answer; }
    var entry = { at: Date.now(), answer: askRoute(id, route) };
    reads[key] = entry;
    entry.answer.then(function (answer) {
      if (answer.kind === "failed" && reads[key] === entry) { delete reads[key]; }
    });
    return entry.answer;
  }

  function dropReads() { reads = {}; }

  function confirmControls(formContext) {
    var controls = [];
    ns.RENEWAL_CONFIRM_COLUMNS.forEach(function (column) {
      var attribute = formContext.getAttribute(column);
      if (!attribute) { return; }
      attribute.controls.forEach(function (control) {
        if (control && typeof control.setDisabled === "function") { controls.push(control); }
      });
    });
    return controls;
  }

  function setConfirmOffered(formContext, offered) {
    confirmControls(formContext).forEach(function (control) {
      var index = held.indexOf(control);
      if (offered) {
        if (index >= 0) { held.splice(index, 1); control.setDisabled(false); }
      } else if (index >= 0) {
        control.setDisabled(true);
      } else if (typeof control.getDisabled !== "function" || !control.getDisabled()) {
        held.push(control);
        control.setDisabled(true);
      }
    });
  }

  /** The value of a column that is on the form and that the person may read; else null. */
  function readable(formContext, column) {
    var attribute = formContext.getAttribute(column);
    if (!attribute) { return null; }
    var privilege = typeof attribute.getUserPrivilege === "function" ? attribute.getUserPrivilege() : null;
    return privilege && privilege.canRead === false ? null : attribute.getValue();
  }

  /** Whether a PERSON closed the period, as far as the form shows it: the engine records the same results without a "Decided By". */
  function closedByAPerson(formContext) {
    var by = readable(formContext, DECIDED_BY_COLUMN);
    return CLOSED_BY_HAND.indexOf(readable(formContext, OUTCOME_COLUMN)) >= 0 && Array.isArray(by) && by.length > 0;
  }

  function longDate(value) {
    var date = typeof value === "string" ? new Date(value) : null;
    if (!date || isNaN(date.getTime())) { return ""; }
    return date.toLocaleDateString("en-GB", { day: "numeric", month: "long", year: "numeric" });
  }

  /**
   * The notice of an answer, or null when there is nothing to say. An answer that can't be read is never "not reported". While the
   * feature is not available only a period that a person closed can be reported, and reading it again changes nothing.
   */
  function noticeOf(formContext, answer) {
    if (answer.kind === "noReport") { return null; }
    if (answer.kind === "notAvailable") {
      return closedByAPerson(formContext)
        ? "Whether this period is reported as closed by mistake can't be shown here now, so its payment can't be confirmed here."
        : null;
    }
    var stated = answer.kind === "answer" ? answer.body.stated : undefined;
    if (stated === null) { return null; }
    if (!stated || typeof stated.trusted !== "boolean") {
      return "The state could not be read. It is not known whether this period is reported as closed by mistake, so its payment can't be " +
        "confirmed now. Reload the form to try again.";
    }
    var on = longDate(stated.statedOn);
    return "Reported as closed by mistake" + (on ? " on " + on : "") + ". The period counts as not settled, so its payment can't be confirmed. " +
      (stated.trusted
        ? "Record its true outcome."
        : "The report can't be used: ask an IP administrator to record its true outcome.");
  }

  function showNotice(formContext, text) {
    var ui = formContext.ui;
    if (text) {
      ui.setFormNotification(text, "WARNING", ns.RENEWAL_NOTICE_ID);
    } else if (typeof ui.clearFormNotification === "function") {
      ui.clearFormNotification(ns.RENEWAL_NOTICE_ID);
    }
    setConfirmOffered(formContext, !text);
  }

  /** Reads whether the period is reported as closed by mistake, and shows it. Resolves when it is shown; never rejects. */
  ns.refreshRenewal = function (formContext) {
    var id = savedRecordId(formContext);
    if (!id) { return Promise.resolve(); }
    var order = ++readCounter;
    return readRoute(id, MISTAKE_ROUTE).then(function (answer) {
      if (!newest[id] || newest[id].order < order) { newest[id] = { order: order, answer: answer }; }
      // Not on a form that has moved on to another record; and an older answer never replaces a newer one.
      if (savedRecordId(formContext) === id) { showNotice(formContext, noticeOf(formContext, newest[id].answer)); }
    }).catch(function (error) {
      console.warn(LOG, "could not show the state of the renewal:", error && error.name ? error.name : "error");
    });
  };

  /** Decided on is not a decision by itself: without a decision and without an outcome its control is hidden. */
  function showDecidedOn(formContext) {
    var decidedOn = formContext.getAttribute("sprk_decidedon");
    if (!decidedOn) { return; }
    var stated = ["sprk_decision", "sprk_outcome"].some(function (column) {
      var attribute = formContext.getAttribute(column);
      var value = attribute ? attribute.getValue() : null;
      return value !== null && value !== undefined && value !== DECISION_UNDECIDED;
    });
    decidedOn.controls.forEach(function (control) {
      if (control && typeof control.setVisible === "function") { control.setVisible(stated); }
    });
  }

  function onRenewalDataLoad(executionContext) {
    showDecidedOn(executionContext.getFormContext());
    ns.refreshRenewal(executionContext.getFormContext());
  }

  /** What an enable rule answers: false for a new record and for every answer that is no preview. */
  function whenAnswered(primaryControl, route, rule) {
    var id = savedRecordId(primaryControl);
    if (!id) { return Promise.resolve(false); }
    return readRoute(id, route).then(function (answer) {
      return answer.kind === "answer" && rule(answer.body) === true;
    }).catch(function () { return false; });
  }

  function anyAnswer(body, open) {
    return Array.isArray(body.answers) && body.answers.some(function (answer) { return !!answer && open(answer); });
  }

  /** Enable rule of "Close period". A Task that is being closed is no "not available": the page says who and since when. */
  ns.canClosePeriod = function (primaryControl) {
    return whenAnswered(primaryControl, CLOSE_ROUTE, function (body) {
      return anyAnswer(body, function (answer) { return answer.available === true; }) &&
        (body.refusal === null || (!!body.refusal && body.refusal.code === TASK_CLOSE_IN_PROGRESS));
    });
  };

  /** Enable rule of "Closed by mistake". On a closed right the page says that the right must be made active again first. */
  ns.canReportMistake = function (primaryControl) {
    return whenAnswered(primaryControl, MISTAKE_ROUTE, function (body) {
      return body.statementRefusal === null || (!!body.statementRefusal && body.statementRefusal.code === PERIOD_NOT_OPEN);
    });
  };

  /** Enable rule of "Record true outcome": a report is in force and at least one outcome is available, whatever the renewals switch says. */
  ns.canRecordTrueOutcome = function (primaryControl) {
    return whenAnswered(primaryControl, MISTAKE_ROUTE, function (body) {
      return !!body.stated && anyAnswer(body, function (answer) {
        return answer.refusal === null || (!!answer.refusal && answer.refusal.code !== NOT_AVAILABLE);
      });
    });
  };

  /** Enable rule of "Change decision": the period takes a decision now, and at least one can be made. */
  ns.canChangeDecision = function (primaryControl) {
    return whenAnswered(primaryControl, DECISION_ROUTE, function (body) {
      return body.refusal === null && anyAnswer(body, function (answer) { return answer.refusal === null; });
    });
  };

  /** Opens the page for one command, and shows the period again when it closes. */
  function openRenewalPage(primaryControl, action, title) {
    var id = savedRecordId(primaryControl);
    if (!id) {
      return Xrm.Navigation.openAlertDialog({ title: title, text: "Save the renewal first, then use " + title + "." });
    }
    // The refresh runs the form's own data OnLoad, which shows the notice again: the ribbon may have loaded this script a second time,
    // and only the form's copy knows which controls it disabled.
    function showAgain() {
      dropReads();
      return Promise.resolve(primaryControl.data.refresh()).catch(function () { /* the form keeps what it shows */ }).then(function () {
        if (typeof primaryControl.ui.refreshRibbon === "function") { primaryControl.ui.refreshRibbon(); }
      });
    }
    return Promise.resolve().then(function () {
      return Spaarke.AssignedAccess.getApiBaseUrl();
    }).catch(function () {
      return ""; // the page finds it itself
    }).then(function (baseUrl) {
      return Xrm.Navigation.navigateTo(
        {
          pageType: "webresource",
          webresourceName: ACTIONS_PAGE,
          data: "renewalId=" + id + "&action=" + action + (baseUrl ? "&bffBaseUrl=" + encodeURIComponent(baseUrl) : "")
        },
        { target: 2, width: { value: 60, unit: "%" }, height: { value: 70, unit: "%" }, title: title }
      );
    }).then(showAgain, showAgain);
  }

  ns.openClosePeriod = function (primaryControl) { return openRenewalPage(primaryControl, "close", "Close period"); };
  ns.openReportMistake = function (primaryControl) { return openRenewalPage(primaryControl, "mistake", "Closed by mistake"); };
  ns.openRecordTrueOutcome = function (primaryControl) { return openRenewalPage(primaryControl, "outcome", "Record true outcome"); };
  ns.openChangeDecision = function (primaryControl) { return openRenewalPage(primaryControl, "decision", "Change decision"); };

  // ---------------------------------------------------------------- handlers

  /** IP Right form OnLoad (pass execution context). */
  ns.onLoad = function (executionContext) {
    var formContext = executionContext.getFormContext();
    lockColumns(formContext, ns.RIGHT_READ_ONLY);
    var filingType = formContext.getAttribute(FILING_TYPE_COLUMN);
    if (filingType) {
      filingType.addOnChange(function (changeContext) { ns.refresh(changeContext.getFormContext()); });
    }
    return ns.refresh(formContext);
  };

  /** IP Family form OnLoad (pass execution context). The family has no filing type; it only locks the BFF columns. */
  ns.onLoadFamily = function (executionContext) {
    lockColumns(executionContext.getFormContext(), ns.FAMILY_READ_ONLY);
  };

  /**
   * IP Renewal form OnLoad (pass execution context). A renewal has no filing type; it locks the BFF and engine columns and shows whether
   * the period is reported as closed by mistake, again after each data refresh. The confirmation is not offered until that is known.
   */
  ns.onLoadRenewal = function (executionContext) {
    var formContext = executionContext.getFormContext();
    lockColumns(formContext, ns.RENEWAL_READ_ONLY);
    showDecidedOn(formContext);
    if (!savedRecordId(formContext)) { return; }
    // What was held for the record shown before is not this record's.
    var controls = confirmControls(formContext);
    held = held.filter(function (control) { return controls.indexOf(control) < 0; });
    setConfirmOffered(formContext, false);
    if (typeof formContext.data.addOnLoad === "function") {
      formContext.data.removeOnLoad(onRenewalDataLoad);
      formContext.data.addOnLoad(onRenewalDataLoad);
    }
    ns.refreshRenewal(formContext);
  };

  /** Test hook: forget what was read. */
  ns.resetCache = function () { cache = {}; newest = {}; dropReads(); };
})(Spaarke.IpRight);
