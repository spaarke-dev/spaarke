using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

// The document header and the parts each rule type requires (RV00x, RV02x). Schema: the top-level properties and allOf of
// rule.schema.json, and $defs effective, governingDate, scope.
internal sealed partial class RuleChecker
{
    private void CheckHeader()
    {
        if (!string.Equals(_doc.SchemaVersion, RuleDocument.SupportedSchemaVersion, StringComparison.Ordinal))
        {
            Error(
                DiagnosticCodes.UnsupportedSchemaVersion,
                "/schemaVersion",
                "schemaVersion '" + Shorten(_doc.SchemaVersion) + "' is not supported; this build reads '" + RuleDocument.SupportedSchemaVersion + "'",
                _doc.SchemaVersion);
        }

        if (_doc.Version < 1)
        {
            Error(DiagnosticCodes.LimitViolation, "/version", "version is " + Num(_doc.Version) + "; versions start at 1");
        }

        Matches(_doc.RuleKey, ValidationPatterns.RuleKey, "/ruleKey", "ruleKey");
        CheckLength(_doc.Title, 1, 200, "/title", "title");
        if (_doc.Description is not null)
        {
            CheckLength(_doc.Description, 1, 2000, "/description", "description");
        }

        CheckProvenance();
        CheckEffective();
        CheckGoverningDate();
        CheckScope();
        CheckHitPolicy();
        Matches(_doc.Slot, ContentPatterns.HyphenCode, "/slot", "slot");
    }

    /// <summary>The assurance tier and its traceability fields (schema $defs assurance, migratedFrom, heliosFrom, gapIds).</summary>
    private void CheckProvenance()
    {
        if (_doc.MigratedFrom is { } migrated)
        {
            CheckCount(migrated.Count, 1, 200, "/migratedFrom", "migratedFrom");
            for (var i = 0; i < migrated.Count; i++)
            {
                if (migrated[i] < 1)
                {
                    Error(DiagnosticCodes.LimitViolation, Item("/migratedFrom", i), "a legacy rule id is at least 1");
                }
            }

            CheckUnique(migrated, "/migratedFrom", "migratedFrom");
        }
        else if (_doc.Assurance == ContentAssurance.MigratedDraft)
        {
            Error(DiagnosticCodes.AssuranceProvenanceMissing, "/migratedFrom", "a migrated-draft rule lists the legacy rule ids it came from in 'migratedFrom'");
        }

        if (_doc.HeliosFrom is { } helios)
        {
            CheckCount(helios.Count, 1, 50, "/heliosFrom", "heliosFrom");
            for (var i = 0; i < helios.Count; i++)
            {
                Matches(helios[i], ContentPatterns.HeliosRef, Item("/heliosFrom", i), "heliosFrom entry");
            }

            CheckUnique(helios, "/heliosFrom", "heliosFrom");
        }
        else if (_doc.Assurance == ContentAssurance.HeliosDraft)
        {
            Error(DiagnosticCodes.AssuranceProvenanceMissing, "/heliosFrom", "a helios-draft rule lists the Helios seed references it came from in 'heliosFrom'");
        }

        if (_doc.Gaps is { } gaps)
        {
            CheckCount(gaps.Count, 1, 30, "/gaps", "gaps");
            for (var i = 0; i < gaps.Count; i++)
            {
                Matches(gaps[i], ContentPatterns.GapId, Item("/gaps", i), "gap id");
            }

            CheckUnique(gaps, "/gaps", "gaps");
        }
    }

    private void CheckEffective()
    {
        if (_doc.Effective.To is { } to && to < _doc.Effective.From)
        {
            Error(
                DiagnosticCodes.EffectiveWindowInverted,
                "/effective/to",
                "the effective window ends (" + RuleDateText.Iso(to) + ") before it starts (" + RuleDateText.Iso(_doc.Effective.From) + ")",
                RuleDateText.Iso(to));
        }
    }

    private void CheckGoverningDate()
    {
        var governing = _doc.GoverningDate;
        if (governing.Kind == RuleGoverningDateKind.AssetDate)
        {
            if (governing.Fact is null)
            {
                Error(DiagnosticCodes.GoverningDateInvalid, "/governingDate/fact", "a governing date of kind assetDate names the date fact in 'fact'");
            }
            else
            {
                Matches(governing.Fact, ContentPatterns.AssetDateFact, "/governingDate/fact", "governingDate fact");
            }
        }
        else if (governing.Fact is not null)
        {
            Error(DiagnosticCodes.GoverningDateInvalid, "/governingDate/fact", "only a governing date of kind assetDate names a fact", governing.Fact);
        }

        if (governing.Kind == RuleGoverningDateKind.CycleDate && _doc.RuleType != RuleType.CycleSchedule)
        {
            Error(DiagnosticCodes.GoverningDateInvalid, "/governingDate/kind", "the governing date kind cycleDate is for CycleSchedule rules only");
        }
    }

    private void CheckScope()
    {
        var scope = _doc.Scope;
        CheckCount(scope.Offices.Count, 1, 200, "/scope/offices", "offices");
        for (var i = 0; i < scope.Offices.Count; i++)
        {
            Matches(scope.Offices[i], ContentPatterns.OfficeOrAny, Item("/scope/offices", i), "office");
        }

        CheckUnique(scope.Offices, "/scope/offices", "offices");
        if (scope.Offices.Count > 1 && scope.Offices.Contains("ANY", StringComparer.Ordinal))
        {
            Error(DiagnosticCodes.ScopeInvalid, "/scope/offices", "ANY stands for every office, so it is the only entry when listed");
        }

        CheckCount(scope.IpTypes.Count, 1, 5, "/scope/ipTypes", "ipTypes");
        CheckUnique(scope.IpTypes, "/scope/ipTypes", "ipTypes");
    }

    private void CheckHitPolicy()
    {
        if (_doc.HitPolicy == RuleHitPolicy.Priority)
        {
            if (_doc.Priority is null)
            {
                Error(DiagnosticCodes.PriorityMismatch, "/priority", "the Priority hit policy needs a 'priority'");
            }
            else
            {
                CheckRange(_doc.Priority.Value, 1, 1000, "/priority", "priority");
            }
        }
        else if (_doc.Priority is not null)
        {
            Error(DiagnosticCodes.PriorityMismatch, "/priority", "'priority' is only for the Priority hit policy; this rule is " + _doc.HitPolicy);
        }
    }

    // ── The parts each rule type requires and forbids (schema top-level allOf) ───────────────────────────────────────────

    private void CheckRuleTypeParts()
    {
        var type = _doc.RuleType;
        var requiresMembers = type == RuleType.DeadlineFamily;

        Require(requiresMembers, _doc.Members is not null, "/members", "members");
        Require(requiresMembers, _doc.ClosureGroups is not null, "/closureGroups", "closureGroups");
        Forbid(!requiresMembers, _doc.Members is not null, "/members", "members");
        Forbid(!requiresMembers, _doc.ClosureGroups is not null, "/closureGroups", "closureGroups");
        Forbid(!requiresMembers, _doc.BlockClosingActions is not null, "/blockClosingActions", "blockClosingActions");

        Require(type == RuleType.Watch, _doc.Watch is not null, "/watch", "watch");
        Forbid(type != RuleType.Watch, _doc.Watch is not null, "/watch", "watch");

        Require(type == RuleType.CycleSchedule, _doc.Cycle is not null, "/cycle", "cycle");
        Forbid(type != RuleType.CycleSchedule, _doc.Cycle is not null, "/cycle", "cycle");

        var requiresOutcomes = type is RuleType.FieldDerivation or RuleType.Notice;
        Require(requiresOutcomes, _doc.Outcomes is not null, "/outcomes", "outcomes");
        Forbid(type == RuleType.CycleSchedule, _doc.Outcomes is not null, "/outcomes", "outcomes");

        if (_doc.Outcomes is { } outcomes && type != RuleType.CycleSchedule)
        {
            var allowed = AllowedOutcomeTypes(type);
            for (var i = 0; i < outcomes.Count; i++)
            {
                // A reserved type is already reported (RV012); it is not also "not allowed".
                if (outcomes[i] is not RuleReservedOutcome && !allowed.Contains(outcomes[i].Type, StringComparer.Ordinal))
                {
                    Error(
                        DiagnosticCodes.OutcomeTypeNotAllowed,
                        Child(Item("/outcomes", i), "type"),
                        "a " + type + " rule may use only " + string.Join(", ", allowed) + "; not " + outcomes[i].Type,
                        outcomes[i].Type);
                }
            }
        }
    }

    private void Require(bool applies, bool present, string pointer, string part)
    {
        if (applies && !present)
        {
            Error(DiagnosticCodes.RuleTypePartMissing, pointer, "a " + _doc.RuleType + " rule requires '" + part + "'");
        }
    }

    private void Forbid(bool applies, bool present, string pointer, string part)
    {
        if (applies && present)
        {
            Error(DiagnosticCodes.RuleTypePartForbidden, pointer, "a " + _doc.RuleType + " rule does not take '" + part + "'");
        }
    }

    private static string[] AllowedOutcomeTypes(RuleType type) => type switch
    {
        RuleType.DeadlineFamily => ["CreateEvent", "CloseEvent", "SupersedeEvent", "CreateRecord", "CreateFamilyMembers"],
        RuleType.Watch => ["CreateEvent", "CloseEvent"],
        RuleType.FieldDerivation => ["UpdateField"],
        RuleType.Notice => ["Notify", "Email"],
        _ => [],
    };

    // ── Sources ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private void CheckSources()
    {
        var sources = _doc.Sources;
        CheckCount(sources.Count, 0, 20, "/sources", "sources");
        if (sources.Count == 0)
        {
            // authored-draft always needs one (schema); migrated and Helios drafts may have none while loading; publish needs them (design 7.2).
            var severity = _doc.Assurance == ContentAssurance.AuthoredDraft || _ctx.Stage == RuleValidationStage.Publish
                ? ContentSeverity.Error
                : ContentSeverity.Warning;
            Add(DiagnosticCodes.SourcesMissing, severity, "/sources", "the rule cites no authority; every rule needs at least one source before it is published (design 7.2)");
        }

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            var pointer = Item("/sources", i);
            Matches(source.AuthorityCode, ContentPatterns.AuthorityCode, Child(pointer, "authorityCode"), "authorityCode");
            if (source.Edition is not null)
            {
                Matches(source.Edition, ContentPatterns.Edition, Child(pointer, "edition"), "edition");
            }

            if (source.Member is not null)
            {
                MemberRef(source.Member, Child(pointer, "member"), "source member");
            }

            CheckLength(source.Locator, 1, 200, Child(pointer, "locator"), "locator");
            if (source.Quote is not null)
            {
                CheckLength(source.Quote, 1, 4000, Child(pointer, "quote"), "quote");
            }

            if (source.Url is not null)
            {
                Matches(source.Url, ContentPatterns.HttpsUrl, Child(pointer, "url"), "url");
            }
        }
    }
}
