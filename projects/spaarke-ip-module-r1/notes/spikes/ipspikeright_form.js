/*
 * THROWAWAY spike form script: spaarke-ip-module-r1 task 001, FR-01 item (d).
 * Deployed as web resource sprk_/ipspike/ipspikeright_form.js on the sprk_ipspikeright main form in dev only,
 * and deleted with the spike. Not product code: the product form reads the filing type's "form sections" from
 * sprk_ipfilingtype_ref (design 5.5.2); this spike reads the code from the choice label instead.
 * Read-only: it shows and hides sections and never writes a record (ADR-002 WP-2).
 */
var IpSpike = IpSpike || {};
(function (ns) {
    "use strict";
    var TAB = "tab_general";
    var SECTIONS = { usPatent: "sec_us_patent", trademark: "sec_trademark", design: "sec_design" };
    // US filing types that need entity size (design 5.5.4: "entity size required").
    var US_ENTITY_SIZE = ["US-PAT-UTIL", "US-PAT-CON", "US-PAT-CIP", "US-PAT-DIV", "US-PAT-NS", "US-PAT-BYP"];

    function sectionsFor(code) {
        var c = code || "";
        return {
            usPatent: US_ENTITY_SIZE.indexOf(c) >= 0,
            trademark: c.indexOf("-TM-") > 0,
            design: c.indexOf("-DES-") > 0
        };
    }

    function codeOf(formContext) {
        var attribute = formContext.getAttribute("sprk_filingtype");
        var text = attribute ? attribute.getText() : null;
        return text ? String(text).split(" ")[0] : null;
    }

    function apply(formContext) {
        var show = sectionsFor(codeOf(formContext));
        var tab = formContext.ui.tabs.get(TAB);
        Object.keys(SECTIONS).forEach(function (k) {
            var section = tab ? tab.sections.get(SECTIONS[k]) : null;
            if (section) { section.setVisible(show[k]); }
        });
    }

    ns.onLoad = function (executionContext) {
        var formContext = executionContext.getFormContext();
        apply(formContext);
        var attribute = formContext.getAttribute("sprk_filingtype");
        if (attribute) {
            attribute.addOnChange(function (ctx) { apply(ctx.getFormContext()); });
        }
    };
    ns.sectionsFor = sectionsFor;
    ns.apply = apply;
})(IpSpike);
if (typeof module !== "undefined") { module.exports = IpSpike; }
