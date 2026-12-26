using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Analysis;

/// <summary>
/// Static analysis I (spec FR-06, FR-08; design 13.3; task 110): the structural, code and reference checks that look across the
/// rules, the catalogs and the signal maps of one release, or at one rule's structure. Overlap, gaps, completion-Action cycles and
/// field-write conflicts are task 111's (<c>SA2xx</c>); the validator (task 105, <c>RVnnn</c>) checks one document's own fields.
/// </summary>
/// <remarks>
/// <para><b>Ids.</b> <c>SA10x</c> reachability: a rule that can never fire, or a member that can never start. <c>SA11x</c> catalog
/// codes: unknown, unused, and the signal map's. <c>SA12x</c> blocks and closure. <c>SA13x</c> anchors. <c>SA14x</c> IP reference
/// codes (IP OQ-9). Ids are stable, never reused. Each has a default severity that <see cref="AnalysisSettings"/> can override;
/// tests match the id and the pointer, never the message.</para>
/// <para><b>Inputs.</b> Loaded content only (<see cref="AnalysisInput"/>): no file, no clock, no host state (NFR-01). A check that
/// needs the catalog is skipped when it is not supplied, except at the publish stage, where the gap itself is a finding
/// (<see cref="ReferenceDataUnavailable"/>).</para>
/// <para><b>Determinism.</b> Pure function of the input and the settings. The report orders its own findings, so the order of
/// <see cref="AnalysisInput.Rules"/> does not change the bytes.</para>
/// </remarks>
public static partial class StructuralChecks
{
    // ── SA10x: reachability ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The rule's scope and its trigger Action type's scope share no office or no IP type, so the rule can never fire.</summary>
    public const string TriggerScopeDisjoint = "SA101";

    /// <summary>The rule's tests cannot all be true together (a range with min above max, a value both required and excluded, two different booleans, null required and a value required), so the rule can never match.</summary>
    public const string UnsatisfiableTests = "SA102";

    /// <summary>The trigger is a completion Action type that no Task type records, so nothing ever raises it and the rule never fires.</summary>
    public const string TriggerNeverRecorded = "SA103";

    /// <summary>A member starts on an outcome its Task type cannot be closed with, so the member never starts.</summary>
    public const string ActivationNeverReached = "SA104";

    /// <summary>Two rule documents carry the same rule key and version.</summary>
    public const string DuplicateRuleVersion = "SA105";

    /// <summary>
    /// The rule's scope lists an IP type its trigger Action type's scope does not (the scopes meet otherwise; disjoint is SA101): that
    /// Action is never recorded on a right of that type, so the rule silently never fires for it (review R4c-6:
    /// <c>US.PAT.MISSINGPARTS.MAILED</c> scoped PATENT only under a rule that covers designs). One finding per uncovered IP type.
    /// </summary>
    public const string TriggerScopeNarrowerIpTypes = "SA106";

    /// <summary>
    /// A next-fee rule whose trigger leaves out the notPayableAction of its due Task type: after a fee that is not payable, nothing plans the
    /// next one (task 405ad, rule 20).
    /// </summary>
    public const string NextFeeLeavesOutNotPayable = "SA107";

    // ── SA11x: catalog codes ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A rule names an Action type code that no catalog of the release defines.</summary>
    public const string UnknownActionCode = "SA111";

    /// <summary>A rule names a Task type code that no catalog of the release defines.</summary>
    public const string UnknownTaskCode = "SA112";

    /// <summary>A catalog Action type that no rule uses, no Task type records and no signal-map entry maps to (system Action types are the engine's and are not checked).</summary>
    public const string UnusedActionType = "SA113";

    /// <summary>A catalog Task type that no rule creates, closes or supersedes.</summary>
    public const string UnusedTaskType = "SA114";

    /// <summary>A signal-map entry maps to an Action type no catalog of the release defines, so it would record Actions no rule can trigger on.</summary>
    public const string SignalMapUnknownActionType = "SA115";

    // ── SA12x: task blocks and closure ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>A firstCompletes closure group does not have exactly one terminal (bar) member, or any other group has more than one.</summary>
    public const string ClosureGroupBarCount = "SA121";

    /// <summary>A member's finalDueMember is not a terminal member of the same closure group.</summary>
    public const string FinalDueMemberNotBar = "SA122";

    /// <summary>A member anchors on another member that is itself anchored on a member date: tiers must all hang from one anchor (SV-21).</summary>
    public const string ChainedMemberAnchor = "SA123";

    /// <summary>Members depend on each other in a circle (by date anchors or activations), so none of them can start or be computed.</summary>
    public const string MemberDependencyCycle = "SA124";

    /// <summary>A closing Action, block-closing Action or confirming Action is the rule's own trigger: the block would close the moment it was created.</summary>
    public const string ClosingActionIsTrigger = "SA125";

    /// <summary>A closure group that no member belongs to: its closing Actions close nothing.</summary>
    public const string ClosureGroupEmpty = "SA126";

    /// <summary>A closing, block-closing or confirming Action is a completion Action type that no Task type records, so it never happens.</summary>
    public const string ClosingActionNeverRecorded = "SA127";

    /// <summary>A closedByAction group whose every closing Action (and every block-closing Action) can never be recorded: its Tasks have no automatic closure path.</summary>
    public const string NoClosurePath = "SA128";

    // ── SA13x: anchors ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A rule anchors on a late-arriving asset date that no milestone Action type records, so a change to it cannot re-evaluate the rule.</summary>
    public const string AssetDateAnchorWithoutMilestone = "SA131";

    /// <summary>
    /// A next-fee rule whose cycle counts from the date of the Action that starts it: the periods would move with the day a fee was settled
    /// (task 405ad, rule 20).
    /// </summary>
    public const string NextFeeBaseIsActionDate = "SA132";

    // ── SA14x: IP reference codes ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A rule names a stage code that is not in the IP reference release.</summary>
    public const string UnknownStageCode = "SA141";

    /// <summary>A rule names a closed-reason code that is not in the IP reference release.</summary>
    public const string UnknownClosedReasonCode = "SA142";

    /// <summary>A rule names a filing-type code that is not in the IP reference release.</summary>
    public const string UnknownFilingTypeCode = "SA143";

    /// <summary>A rule names a route code that is not in the IP reference release.</summary>
    public const string UnknownRouteCode = "SA144";

    /// <summary>A rule names a filing-kind code that is not in the IP reference release.</summary>
    public const string UnknownFilingKindCode = "SA145";

    /// <summary>A rule names a subtype code that is not in the IP reference release.</summary>
    public const string UnknownSubtypeCode = "SA146";

    /// <summary>A rule names a link-type code that is not in the IP reference release.</summary>
    public const string UnknownLinkTypeCode = "SA147";

    /// <summary>At the publish stage, reference data a check needs (the catalog, or the code list of a kind the rules use) was not supplied.</summary>
    public const string ReferenceDataUnavailable = "SA149";

    /// <summary>The checks of this family, in id order. <see cref="AnalysisChecks"/> joins the families.</summary>
    public static IReadOnlyList<AnalysisCheckInfo> Info { get; } =
    [
        Check(TriggerScopeDisjoint, nameof(TriggerScopeDisjoint), ContentSeverity.Error, "The rule's scope and its trigger Action type's scope do not meet, so the rule never fires."),
        Check(UnsatisfiableTests, nameof(UnsatisfiableTests), ContentSeverity.Error, "The rule's match tests cannot all be true together, so the rule never matches."),
        Check(TriggerNeverRecorded, nameof(TriggerNeverRecorded), ContentSeverity.Warning, "The trigger is a completion Action type that no Task type records."),
        Check(ActivationNeverReached, nameof(ActivationNeverReached), ContentSeverity.Warning, "A member starts on an outcome its Task type cannot be closed with."),
        Check(DuplicateRuleVersion, nameof(DuplicateRuleVersion), ContentSeverity.Error, "Two rule documents carry the same rule key and version."),
        Check(TriggerScopeNarrowerIpTypes, nameof(TriggerScopeNarrowerIpTypes), ContentSeverity.Error, "The rule covers an IP type its trigger Action type does not, so it never fires for that IP type."),
        Check(NextFeeLeavesOutNotPayable, nameof(NextFeeLeavesOutNotPayable), ContentSeverity.Error, "A next-fee rule answers the notPayableAction of its due Task type too."),
        Check(UnknownActionCode, nameof(UnknownActionCode), ContentSeverity.Error, "A rule names an Action type code that the catalog does not define.", "RV050"),
        Check(UnknownTaskCode, nameof(UnknownTaskCode), ContentSeverity.Error, "A rule names a Task type code that the catalog does not define.", "RV051"),
        Check(UnusedActionType, nameof(UnusedActionType), ContentSeverity.Warning, "A catalog Action type that nothing uses."),
        Check(UnusedTaskType, nameof(UnusedTaskType), ContentSeverity.Warning, "A catalog Task type that no rule creates or closes."),
        Check(SignalMapUnknownActionType, nameof(SignalMapUnknownActionType), ContentSeverity.Error, "A signal-map entry maps to an Action type the catalog does not define.", "RV110"),
        Check(ClosureGroupBarCount, nameof(ClosureGroupBarCount), ContentSeverity.Error, "A firstCompletes group has exactly one terminal member; no group has more than one."),
        Check(FinalDueMemberNotBar, nameof(FinalDueMemberNotBar), ContentSeverity.Error, "A finalDueMember is a terminal member of the same closure group."),
        Check(ChainedMemberAnchor, nameof(ChainedMemberAnchor), ContentSeverity.Error, "A member date anchor is on a member that is itself anchored on a member date."),
        Check(MemberDependencyCycle, nameof(MemberDependencyCycle), ContentSeverity.Error, "Members depend on each other in a circle."),
        Check(ClosingActionIsTrigger, nameof(ClosingActionIsTrigger), ContentSeverity.Error, "A block cannot close on its own creating Action."),
        Check(ClosureGroupEmpty, nameof(ClosureGroupEmpty), ContentSeverity.Warning, "A closure group has no members."),
        Check(ClosingActionNeverRecorded, nameof(ClosingActionNeverRecorded), ContentSeverity.Warning, "A closing Action is a completion Action type that nothing records."),
        Check(NoClosurePath, nameof(NoClosurePath), ContentSeverity.Error, "A closedByAction group can never be closed by any of its Actions."),
        Check(AssetDateAnchorWithoutMilestone, nameof(AssetDateAnchorWithoutMilestone), ContentSeverity.Warning, "A late-arriving asset date anchor has no milestone Action type."),
        Check(NextFeeBaseIsActionDate, nameof(NextFeeBaseIsActionDate), ContentSeverity.Error, "The cycle of a next-fee rule does not count from the date of the Action that starts it."),
        Check(UnknownStageCode, nameof(UnknownStageCode), ContentSeverity.Error, "A stage code is not in the IP reference release."),
        Check(UnknownClosedReasonCode, nameof(UnknownClosedReasonCode), ContentSeverity.Error, "A closed-reason code is not in the IP reference release."),
        Check(UnknownFilingTypeCode, nameof(UnknownFilingTypeCode), ContentSeverity.Error, "A filing-type code is not in the IP reference release."),
        Check(UnknownRouteCode, nameof(UnknownRouteCode), ContentSeverity.Error, "A route code is not in the IP reference release."),
        Check(UnknownFilingKindCode, nameof(UnknownFilingKindCode), ContentSeverity.Error, "A filing-kind code is not in the IP reference release."),
        Check(UnknownSubtypeCode, nameof(UnknownSubtypeCode), ContentSeverity.Error, "A subtype code is not in the IP reference release."),
        Check(UnknownLinkTypeCode, nameof(UnknownLinkTypeCode), ContentSeverity.Error, "A link-type code is not in the IP reference release."),
        Check(ReferenceDataUnavailable, nameof(ReferenceDataUnavailable), ContentSeverity.Error, "At publish, reference data needed for a check was not supplied."),
    ];

    /// <summary>Runs every structural check over <paramref name="input"/>.</summary>
    /// <param name="input">The release's loaded rules, catalogs, signal maps and IP reference codes.</param>
    /// <param name="settings">Severity overrides; null means <see cref="AnalysisSettings.Default"/>.</param>
    /// <returns>The report: empty when nothing is wrong.</returns>
    public static AnalysisReport Run(AnalysisInput input, AnalysisSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = new RunContext(input, settings ?? AnalysisSettings.Default);

        CheckDuplicateVersions(context);
        CheckReachability(context);
        CheckNextFeeRules(context);
        CheckCatalogCodes(context);
        CheckSignalMaps(context);
        CheckBlocks(context);
        CheckAnchors(context);
        CheckReferenceCodes(context);
        CheckReferenceDataAvailable(context);

        return new AnalysisReport(context.Findings);
    }

    private static AnalysisCheckInfo Check(string id, string name, ContentSeverity severity, string summary, string? validatorCode = null) =>
        new(id, name, severity, summary, validatorCode);

    /// <summary>The state of one run: the input, the settings, the findings so far, and what the checks look up.</summary>
    private sealed class RunContext
    {
        private readonly Dictionary<IpReferenceKind, HashSet<string>?> _mirrors = [];

        internal RunContext(AnalysisInput input, AnalysisSettings settings)
        {
            Input = input;
            Settings = settings;
            Catalog = input.Catalog;
            Rules = input.Rules
                .Where(r => r.Document.Domain.IsKnown)
                .Select(r => new RuleView(r.Source, r.Document, RuleUses.Collect(r.Document)))
                .ToList();
            RecordedActions = new HashSet<string>(
                Catalog?.TaskTypes.SelectMany(t => t.RecordedActionCodes) ?? [],
                StringComparer.Ordinal);
        }

        internal AnalysisInput Input { get; }

        internal AnalysisSettings Settings { get; }

        internal CatalogSet? Catalog { get; }

        /// <summary>The rules of a domain this build knows. A rule of an unknown domain is the validator's (RV013); its vocabulary is not ours to read.</summary>
        internal IReadOnlyList<RuleView> Rules { get; }

        /// <summary>The codes of the Actions that Task types record: as a completion Action, or as the Action of a fee that is not payable.</summary>
        internal HashSet<string> RecordedActions { get; }

        internal List<AnalysisFinding> Findings { get; } = [];

        internal void Add(string checkId, string source, string ruleKey, string pointer, string message, string? value = null) =>
            Findings.Add(new AnalysisFinding(checkId, Settings.SeverityOf(checkId), ruleKey, pointer, message, value, source));

        /// <summary>
        /// The stage or closed-reason codes the catalogs mirror from the IP reference release (<see cref="CatalogDocument.ReferenceCodes"/>),
        /// all catalog files together; null when no catalog lists any.
        /// </summary>
        internal HashSet<string>? Mirror(IpReferenceKind kind)
        {
            if (_mirrors.TryGetValue(kind, out var cached))
            {
                return cached;
            }

            HashSet<string>? union = null;
            foreach (var document in Catalog?.Documents ?? [])
            {
                var list = document.ReferenceCodes is { } codes ? (kind == IpReferenceKind.Stage ? codes.Stages : codes.ClosedReasons) : [];
                if (list.Count > 0)
                {
                    union ??= new HashSet<string>(StringComparer.Ordinal);
                    union.UnionWith(list.Select(c => c.Code));
                }
            }

            _mirrors[kind] = union;
            return union;
        }

        internal void Add(RuleView rule, string checkId, string pointer, string message, string? value = null) =>
            Add(checkId, rule.Source, rule.Rule.RuleKey, pointer, message, value);

        /// <summary>True when the Action type is a completion Action that no Task type records: nothing can ever raise it.</summary>
        internal bool IsNeverRecorded(CatalogActionType action) => action.Kind == CatalogActionKind.Completion && !RecordedActions.Contains(action.Code);
    }

    /// <summary>One rule with the file it came from and every code and fact it uses.</summary>
    private sealed record RuleView(string Source, RuleDocument Rule, RuleUses Uses);
}
