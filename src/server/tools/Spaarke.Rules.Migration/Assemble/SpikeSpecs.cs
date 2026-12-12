using System.Text.Json.Nodes;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// The curated plan of migration spike steps 4 to 7: which legacy rules form each draft, and the parts the
/// legacy data has no source for (codes, member keys, classes, rolls, calendars). Offsets, chains, closing
/// signals and scopes are read from the legacy rows and checked by the assemblers; a plan that does not
/// match the data stops the run (<see cref="AssemblyException"/>). Every code here is a proposal: the
/// catalog tasks (205, 209) own the final names.
/// </summary>
public static class SpikeSpecs
{
    public const string ResponseFiled = "US.PAT.OA.RESPONSE.FILED";
    public const string AfterFinalResponseFiled = "US.PAT.OA.AFTER_FINAL.RESPONSE.FILED";
    public const string RceFiled = "US.PAT.RCE.FILED";
    public const string AppealNoticeFiled = "US.PAT.APPEAL.NOTICE.FILED";
    public const string MissingPartsResponseFiled = "US.PAT.MISSINGPARTS.RESPONSE.FILED";
    public const string IssueFeePaid = "US.PAT.ISSUE_FEE.PAID";

    /// <summary>
    /// Legacy Action name (cleaned, lower-cased key) to the proposed Action type code. Codes that the task 012
    /// notice corpus already uses are kept as they are there; the rest are new proposals. Names not listed
    /// get the vocabulary candidate code (<c>ACTION.</c> plus a slug).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ActionCodes { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["non-final rejection received"] = "US.PAT.OA.NONFINAL.MAILED",
        ["final rejection received"] = "US.PAT.OA.FINAL.MAILED",
        ["notice of restriction requirement received"] = "US.PAT.OA.RESTRICTION.MAILED",
        ["notice of advisory action received"] = "US.PAT.OA.ADVISORY.MAILED",
        ["notice of allowance received"] = "US.PAT.NOA.MAILED",
        ["notice of abandonment received"] = "US.PAT.ABANDONED.NOTICE",
        ["issue notification received"] = "US.PAT.ISSUE.NOTIFICATION",
        ["application filing receipt received"] = "US.PAT.FILING.RECEIPT",
        ["notice to file missing parts received"] = "US.PAT.MISSINGPARTS.MAILED",
        ["371 formalities notice received"] = "US.PAT.371.FORMALITIES.MAILED",
        ["issue fees paid"] = IssueFeePaid,

        // Outgoing filings the closing rules of the US blocks also react to: one Action type per signal.
        ["amendment after non-final rejection filed"] = ResponseFiled,
        ["supplemental response or amendment filed"] = ResponseFiled,
        ["notice of appeal filed"] = AppealNoticeFiled,
        ["statement of grant of protection received"] = "US.TM.MADRID.PROTECTION.GRANTED",
        ["communication pursuant to art. 94(3) received [2 mo. response period]"] = "EP.PAT.EXAM.ART94_3.P2M.RECEIVED",
        ["summons to attend oral proceedings received [epo form 2008]"] = "EP.PAT.ORAL_PROCEEDINGS.F2008.DATE_RECORDED",
        ["summons to attend oral proceedings received [epo form 2310]"] = "EP.PAT.ORAL_PROCEEDINGS.F2310.DATE_RECORDED",
    };

    /// <summary>The Action type codes used only by the US trademark office (the crosswalk applies to US patent signals otherwise).</summary>
    public static bool IsTrademarkCode(string code) => code.StartsWith("US.TM.", StringComparison.Ordinal);

    /// <summary>
    /// Notice corpus items (task 012) recognised by document code, per Action type code and code value.
    /// Only codes the corpus carries in its text are listed; the rest of the map has no fixture yet (SV-16).
    /// </summary>
    public static IReadOnlyDictionary<(string ActionTypeCode, string Value), IReadOnlyList<string>> CorpusFixtures { get; } =
        new Dictionary<(string, string), IReadOnlyList<string>>
        {
            [("US.PAT.OA.NONFINAL.MAILED", "CTNF")] = Items("US.PAT.OA.NONFINAL.MAILED", "PAT-CTNF"),
            [("US.PAT.OA.FINAL.MAILED", "CTFR")] = Items("US.PAT.OA.FINAL.MAILED", "PAT-CTFR"),
            [("US.PAT.NOA.MAILED", "NOA")] = Items("US.PAT.NOA.MAILED", "PAT-NOA"),
        };

    private static IReadOnlyList<string> Items(string code, string type) =>
        new[] { 1, 2, 6, 7 }.Select(n => $"notices/{code}/NTC-{type}-{n:000}").ToArray();

    private static GapFinding Known(string gapId, string what, params long[] ruleIds) => new(gapId, ruleIds, what);

    private static IReadOnlyDictionary<string, string> Signals(params (string Value, string Code)[] pairs) =>
        pairs.ToDictionary(p => p.Value, p => p.Code, StringComparer.Ordinal);

    private static readonly GroupSpec InferredResponse = new("RESPONSE", "firstCompletes", Inferred: true);

    /// <summary>The five US blocks (plan step 4) and the EP slice of step 7.</summary>
    public static IReadOnlyList<BlockSpec> Blocks { get; } =
    [
        new BlockSpec(
            File: "US/US-PAT-OA-NONFINAL.json",
            RuleKey: "US-PAT-OA-NONFINAL",
            Title: "US non-final rejection: response block (migrated)",
            Office: "US",
            Trigger: "US.PAT.OA.NONFINAL.MAILED",
            Slot: "US-PAT-OA-RESPONSE",
            Calendar: "USPTO",
            Confidence: "medium",
            Members:
            [
                new MemberSpec("ssp", 88, "PAT.RESP.OA", "Mandatory", "RESPONSE", "forward"),
                new MemberSpec("ext1", 67, "PAT.RESP.OA", "Recommended", "RESPONSE", "forward", After: "ssp"),
                new MemberSpec("ext2", 68, "PAT.RESP.OA", "Recommended", "RESPONSE", "forward", After: "ext1"),
                new MemberSpec("bar", 69, "PAT.RESP.OA", "Mandatory", "RESPONSE", "forward", After: "ext2", Terminal: true),
            ],
            Groups: [InferredResponse],
            Closings: [new ClosingSpec(633, Signals(("A...", ResponseFiled), ("SA..", ResponseFiled)))],
            MissedRules: [544],
            Duplicates: [],
            KnownFindings: [],
            SchemaGaps: []),

        new BlockSpec(
            File: "US/US-PAT-OA-FINAL.json",
            RuleKey: "US-PAT-OA-FINAL",
            Title: "US final rejection: response block (migrated)",
            Office: "US",
            Trigger: "US.PAT.OA.FINAL.MAILED",
            Slot: "US-PAT-OA-FINAL-RESPONSE",
            Calendar: "USPTO",
            Confidence: "low",
            Members:
            [
                new MemberSpec("ssp", 93, "PAT.RESP.OA.FINAL", "Mandatory", "RESPONSE", "forward"),
                new MemberSpec("advisory", 1133, "PAT.RESP.OA.FINAL.ADVISORY", "Recommended", "RESPONSE", "forward"),
                new MemberSpec("ext1", 71, "PAT.RESP.OA.FINAL", "Recommended", "RESPONSE", "forward", After: "ssp"),
                new MemberSpec("ext2", 72, "PAT.RESP.OA.FINAL", "Recommended", "RESPONSE", "forward", After: "ext1"),
                new MemberSpec("bar", 73, "PAT.RESP.OA.FINAL", "Mandatory", "RESPONSE", "forward", After: "ext2", Terminal: true),
            ],
            Groups: [InferredResponse],
            Closings:
            [
                new ClosingSpec(499, Signals(("RCEX", RceFiled), ("N/AP", AppealNoticeFiled), ("ABN", "US.PAT.ABANDONED.NOTICE"), ("NOA", "US.PAT.NOA.MAILED"))),
                new ClosingSpec(741, Signals(("A.NE", AfterFinalResponseFiled), ("ANE.I", AfterFinalResponseFiled))),
            ],
            MissedRules: [545],
            Duplicates: [],
            KnownFindings:
            [
                Known(SpikeGaps.LegacyCloseOutcomeVersusDesign, "allowance-or-abandonment-closes-as-completed", 499),
                Known(SpikeGaps.FollowUpOnTierCompletion, "advisory-follow-up-not-assembled", 94),
            ],
            SchemaGaps: []),

        new BlockSpec(
            File: "US/US-PAT-MISSING-PARTS.json",
            RuleKey: "US-PAT-MISSING-PARTS",
            Title: "US notice to file missing parts: response block (migrated)",
            Office: "US",
            Trigger: "US.PAT.MISSINGPARTS.MAILED",
            Slot: "US-PAT-MISSING-PARTS",
            Calendar: "USPTO",
            Confidence: "medium",
            Members:
            [
                new MemberSpec("ssp", 86, "PAT.RESP.MISSINGPARTS", "Mandatory", "RESPONSE", "forward"),
                new MemberSpec("ext1", 82, "PAT.RESP.MISSINGPARTS", "Recommended", "RESPONSE", "forward", After: "ssp"),
                new MemberSpec("ext2", 83, "PAT.RESP.MISSINGPARTS", "Recommended", "RESPONSE", "forward", After: "ext1"),
                new MemberSpec("ext3", 84, "PAT.RESP.MISSINGPARTS", "Recommended", "RESPONSE", "forward", After: "ext2"),
                new MemberSpec("ext4", 85, "PAT.RESP.MISSINGPARTS", "Recommended", "RESPONSE", "forward", After: "ext3"),
                new MemberSpec("bar", 3775, "PAT.RESP.MISSINGPARTS", "Mandatory", "RESPONSE", "forward", After: "ext4", Terminal: true),
            ],
            Groups: [InferredResponse],
            Closings:
            [
                new ClosingSpec(292, Signals(("PEFR", MissingPartsResponseFiled))),
                new ClosingSpec(743, Signals(("PEFRREISS", MissingPartsResponseFiled), ("REQ.MIS.PARTS", MissingPartsResponseFiled))),
            ],
            MissedRules: [],
            Duplicates: [],
            KnownFindings: [],
            SchemaGaps: []),

        new BlockSpec(
            File: "US/US-PAT-ISSUE-FEE.json",
            RuleKey: "US-PAT-ISSUE-FEE",
            Title: "US allowance: pay the issue fee (migrated)",
            Office: "US",
            Trigger: "US.PAT.NOA.MAILED",
            Slot: "US-PAT-ISSUE-FEE",
            Calendar: "USPTO",
            Confidence: "medium",
            Members:
            [
                new MemberSpec("payIssueFee", 104, "PAT.ISSUE_FEE.PAY", "Mandatory", "ISSUE_FEE", "forward", Terminal: true),
            ],
            Groups: [new GroupSpec("ISSUE_FEE", "firstCompletes", Inferred: false)],
            Closings:
            [
                new ClosingSpec(206, Signals(("IFEE", IssueFeePaid))),
                new ClosingSpec(207, Signals(("Issue Fees Paid", IssueFeePaid))),
            ],
            MissedRules: [],
            Duplicates: [],
            KnownFindings: [],
            SchemaGaps: []),

        new BlockSpec(
            File: "US/US-PAT-371-FORMALITIES.json",
            RuleKey: "US-PAT-371-FORMALITIES",
            Title: "US national stage (35 USC 371) formalities notice: response block (migrated)",
            Office: "US",
            Trigger: "US.PAT.371.FORMALITIES.MAILED",
            Slot: "US-PAT-371-FORMALITIES",
            Calendar: "USPTO",
            Confidence: "medium",
            Members:
            [
                new MemberSpec("ssp", 3370, "PAT.RESP.371.FORMALITIES", "Mandatory", "RESPONSE", "forward"),
                new MemberSpec("ext1", 3369, "PAT.RESP.371.FORMALITIES", "Recommended", "RESPONSE", "forward", After: "ssp"),
                new MemberSpec("ext2", 3368, "PAT.RESP.371.FORMALITIES", "Recommended", "RESPONSE", "forward", After: "ext1"),
                new MemberSpec("ext3", 3367, "PAT.RESP.371.FORMALITIES", "Recommended", "RESPONSE", "forward", After: "ext2"),
                new MemberSpec("ext4", 3366, "PAT.RESP.371.FORMALITIES", "Recommended", "RESPONSE", "forward", After: "ext3"),
                new MemberSpec("bar", 3371, "PAT.RESP.371.FORMALITIES", "Mandatory", "RESPONSE", "forward", After: "ext4", Terminal: true),
            ],
            Groups: [InferredResponse],
            Closings: [],
            MissedRules: [546],
            Duplicates: [],
            KnownFindings: [],
            SchemaGaps: []),

        new BlockSpec(
            File: "EP-PCT/EP-PAT-ART94-3-P2M.json",
            RuleKey: "EP-PAT-ART94-3-P2M",
            Title: "EP communication under Art. 94(3), two-month period: response block (migrated)",
            Office: "EP",
            Trigger: "EP.PAT.EXAM.ART94_3.P2M.RECEIVED",
            Slot: "EP-PAT-ART94-3-RESPONSE",
            Calendar: "EPO",
            Confidence: "medium",
            Members:
            [
                new MemberSpec("ssp", 3312, "PAT.RESP.EXAM", "Mandatory", "RESPONSE", "forward"),
                new MemberSpec("ext1", 203, "PAT.RESP.EXAM", "Recommended", "RESPONSE", "forward", After: "ssp"),
                new MemberSpec("ext2", 916, "PAT.RESP.EXAM", "Recommended", "RESPONSE", "forward", After: "ext1"),
                new MemberSpec("ext3", 917, "PAT.RESP.EXAM", "Recommended", "RESPONSE", "forward", After: "ext2"),
                new MemberSpec("bar", 918, "PAT.RESP.EXAM", "Mandatory", "RESPONSE", "forward", After: "ext3", Terminal: true),
            ],
            Groups: [InferredResponse],
            Closings: [],
            MissedRules: [919],
            Duplicates: [new DuplicateSpec(3774, "ext1")],
            KnownFindings: [Known(SpikeGaps.StatedPeriodInActionName, "one-document-code-five-period-actions", 915, 2035, 3776, 3779, 3780)],
            SchemaGaps: ["SV-23"]),

        OralProceedings("2008", hearing: 3913, submissions: 3919, language: 3920, documentRule: 2462),
        OralProceedings("2310", hearing: 3918, submissions: 3921, language: 3922, documentRule: 3917),
    ];

    private static BlockSpec OralProceedings(string form, long hearing, long submissions, long language, long documentRule) => new(
        File: $"EP-PCT/EP-PAT-ORAL-PROC-F{form}.json",
        RuleKey: $"EP-PAT-ORAL-PROC-F{form}",
        Title: $"EP oral proceedings (EPO Form {form}): hearing and preparation dates (migrated)",
        Office: "EP",
        Trigger: $"EP.PAT.ORAL_PROCEEDINGS.F{form}.DATE_RECORDED",
        Slot: $"EP-PAT-ORAL-PROC-F{form}",
        Calendar: "EPO",
        Confidence: "low",
        Members:
        [
            new MemberSpec("hearing", hearing, "PAT.ORAL_PROCEEDINGS.HEARING", "Mandatory", "HEARING", "none"),
            new MemberSpec("submissions", submissions, "PAT.ORAL_PROCEEDINGS.SUBMISSIONS", "Mandatory", "PREPARATION", "backward", After: "hearing", AnchorOnAfter: true),
            new MemberSpec("language", language, "PAT.ORAL_PROCEEDINGS.LANGUAGE", "Recommended", "PREPARATION", "backward", After: "hearing", AnchorOnAfter: true),
        ],
        Groups: [new GroupSpec("HEARING", "each", Inferred: false), new GroupSpec("PREPARATION", "each", Inferred: false)],
        Closings: [],
        MissedRules: [],
        Duplicates: [],
        KnownFindings: [Known(SpikeGaps.HearingDateAsActionDate, "hearing-date-entered-as-action-date", documentRule, hearing)],
        SchemaGaps: ["SV-01", "SV-23"]);

    /// <summary>The two cycles of plan step 5.</summary>
    public static IReadOnlyList<CycleSpec> Cycles { get; } =
    [
        new CycleSpec(
            File: "US/US-TM-RENEWAL-S8-S9.json",
            RuleKey: "US-TM-RENEWAL-S8-S9",
            Title: "US trademark renewal with declaration of use (Sections 8 and 9), every ten years (migrated)",
            Office: "US",
            Trigger: "US.TM.REGISTERED",
            FirstRuleId: 1033,
            RecurrenceRuleId: 1211,
            PeriodKind: "RENEWAL_TERM",
            Base: new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.registration" },
            DueTaskType: "TM.RENEWAL.S8_S9",
            Calendar: "USPTO",
            Tests: () => [new JsonObject { ["attr"] = "asset.filingType.routeCode", ["test"] = "in", ["values"] = DraftJson.Array(["NATIONAL"]) }],
            Confidence: "medium",
            KnownFindings: [],
            SchemaGaps: []),

        new CycleSpec(
            File: "US/US-TM-MADRID-S71.json",
            RuleKey: "US-TM-MADRID-S71",
            Title: "US Madrid extension of protection: declaration of use (Section 71) (migrated)",
            Office: "US",
            Trigger: "US.TM.MADRID.PROTECTION.GRANTED",
            FirstRuleId: 1234,
            RecurrenceRuleId: 1869,
            PeriodKind: "MAINTENANCE",
            Base: new JsonObject { ["kind"] = "actionBaseDate" },
            DueTaskType: "TM.DECLARATION.S71",
            Calendar: "USPTO",
            Tests: () => [new JsonObject { ["attr"] = "asset.filingType.routeCode", ["test"] = "in", ["values"] = DraftJson.Array(["MADRID_DESIGNATION"]) }],
            Confidence: "low",
            KnownFindings: [Known(SpikeGaps.DueMeansWindowOpen, "due-is-window-opening", 1234, 1869)],
            SchemaGaps: []),
    ];
}
