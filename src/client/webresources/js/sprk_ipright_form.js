/**
 * IP Right and IP Family main forms (spaarke-ip-module-r1 task 040, FR-24, FR-07).
 *
 * Web Resource Name: sprk_ipright_form.js   (namespace Spaarke.IpRight)
 * Registered by:     scripts/Deploy-IpMatterManagementUi.ps1
 *   - IP Right form  -> OnLoad Spaarke.IpRight.onLoad       (pass execution context)
 *   - IP Family form -> OnLoad Spaarke.IpRight.onLoadFamily (pass execution context)
 *   - IP Renewal form -> OnLoad Spaarke.IpRight.onLoadRenewal (pass execution context; task 060)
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
 *      needs no rule: it is on the form for every filing type that lists the Dates section.
 *   3. READ-ONLY. Columns the BFF manages (classification, numbers, family, parent, stage, lifecycle, access, base dates) are
 *      disabled. The form XML already carries disabled="true" on these controls; this is the belt-and-braces layer so a
 *      maker re-adding a control, or a form built before this version, cannot leave one editable. A model-driven form
 *      writes straight to Dataverse on save, so only the BFF-owned columns being locked stops a form edit from
 *      bypassing the IP write path (spike item d; FR-07).
 *
 * This script NEVER writes a record (ADR-002 WP-2, project rule: forms preview, the BFF writes). Its only data call is
 * Xrm.WebApi.retrieveRecord on the filing-type reference row. Pinned by ipRightForm.test.ts (no create / update /
 * delete / upsert / execute call, and the source contains none).
 *
 * Failure behaviour: no filing type on the form (a new record) or a failed read shows the base sections (Core,
 * Numbers, Dates, Parties) and logs one console.warn; it never throws into the form.
 *
 * @namespace Spaarke.IpRight
 * @version 1.0.0
 */
var Spaarke = window.Spaarke || {};
Spaarke.IpRight = Spaarke.IpRight || {};

(function (ns) {
  "use strict";

  ns.VERSION = "1.0.0";

  var FILING_TYPE_COLUMN = "sprk_filingtypeid";
  var FILING_TYPE_TABLE = "sprk_ipfilingtype_ref";
  var SECTION_PREFIX = "sec_";
  var LOG = "[IpRightForm]";

  /** Shown when the filing type is unknown (a new record) or its row cannot be read. */
  var BASE_SECTIONS = ["core", "numbers", "dates", "parties"];

  /** sprk_ipfilingtype_ref.sprk_route values for "PCT national phase" and "Regional phase of a PCT". */
  var NATIONAL_PHASE_ROUTES = [659490002, 659490004];
  var NATIONAL_PHASE_DATE_COLUMN = "sprk_nationalphaseentrydate";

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

  /** Applies the filing type's sections and the PCT date rule to the form. Safe to call repeatedly. */
  ns.refresh = function (formContext) {
    var token = ++applyCounter;
    var id = filingTypeId(formContext);

    if (!id) {
      ns.applySections(formContext, BASE_SECTIONS);
      setNationalPhaseDateVisible(formContext, false);
      return Promise.resolve();
    }

    return readFilingType(id).then(function (entry) {
      if (token !== applyCounter) { return; }
      // A filing type that lists nothing is a data defect, not "hide everything": fall back to the base sections.
      ns.applySections(formContext, entry.sections.length > 0 ? entry.sections : BASE_SECTIONS);
      setNationalPhaseDateVisible(formContext, ns.isNationalPhaseRoute(entry.route));
    }).catch(function (error) {
      if (token !== applyCounter) { return; }
      console.warn(LOG, "could not read the filing type's form sections; showing the base sections.", error && error.message ? error.message : error);
      ns.applySections(formContext, BASE_SECTIONS);
      setNationalPhaseDateVisible(formContext, false);
    });
  };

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

  /** IP Renewal form OnLoad (pass execution context). A renewal has no filing type; it only locks the BFF and engine columns. */
  ns.onLoadRenewal = function (executionContext) {
    lockColumns(executionContext.getFormContext(), ns.RENEWAL_READ_ONLY);
  };

  /** Test hook: forget the cached filing types. */
  ns.resetCache = function () { cache = {}; };
})(Spaarke.IpRight);
