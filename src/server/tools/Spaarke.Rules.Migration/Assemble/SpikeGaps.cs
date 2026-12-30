namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// The gap ids of migration spike steps 4 to 7: legacy constructs that did not fit schema v1 as written, or
/// that the assembler changed or dropped. Each is explained in <c>notes/migration-spike.md</c> (steps 4 to 7);
/// task 005 decides them with the SV and G gaps. The summaries are authored text, never legacy text.
/// </summary>
public static class SpikeGaps
{
    public const string MissedWritesCompletionDate = "MS-01";
    public const string CrossBlockClosure = "MS-02";
    public const string ClosingNarrowerThanGroup = "MS-03";
    public const string LegacyCloseOutcomeVersusDesign = "MS-04";
    public const string FollowUpOnTierCompletion = "MS-05";
    public const string NoClosingRule = "MS-06";
    public const string AssetDateTrigger = "MS-07";
    public const string MergedScopeMismatch = "MS-08";
    public const string PerpetualSeries = "MS-09";
    public const string DueMeansWindowOpen = "MS-10";
    public const string DuplicateTierRule = "MS-11";
    public const string FinalDueWithoutMember = "MS-12";
    public const string HearingDateAsActionDate = "MS-13";
    public const string StatedPeriodInActionName = "MS-14";
    public const string NoEffectiveDates = "MS-15";
    public const string SignalNotEqualTo = "MS-16";
    public const string SignalExtraConditions = "MS-17";
    public const string SignalContainsOnTitle = "MS-18";
    public const string SignalSeveralActionTypes = "MS-19";
    public const string SignalCompletedTask = "MS-20";
    public const string SignalNoIpType = "MS-21";
    public const string SignalBaseDateDocumentDate = "MS-22";
    public const string SignalValueNotCodeShaped = "MS-23";
    public const string TriggerConditionNotCarried = "MS-24";

    /// <summary>Id to a one-line summary, in id order.</summary>
    public static IReadOnlyDictionary<string, string> Summaries { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        [MissedWritesCompletionDate] = "A miss rule also writes a completion date of today; TaskMissed records Missed without a completion date, so the write is dropped.",
        [CrossBlockClosure] = "A closing rule also closes a Task of another block; that close belongs to the other block's rule, which is not assembled here.",
        [ClosingNarrowerThanGroup] = "A closing rule closes only some members of the inferred group; group closing Actions close every open member, so the draft widens the close.",
        [LegacyCloseOutcomeVersusDesign] = "Legacy records Completed when an allowance or abandonment closes the response tiers; design 6.2 suggests Not applicable or a block close. The legacy outcome is kept.",
        [FollowUpOnTierCompletion] = "A follow-up Task keyed on the completion of one extension tier depends on tiers being created on a miss; with tiers created up front it would fire on any response. Not assembled.",
        [NoClosingRule] = "No legacy rule closes the block when the response is filed; the group closes only by a manual completion.",
        [AssetDateTrigger] = "The legacy rule fires when an asset date is set; the draft triggers on a milestone Action and anchors on its base date (review R5).",
        [MergedScopeMismatch] = "Rules merged into one draft test different scopes; the draft covers only the scope where they agree.",
        [PerpetualSeries] = "The series has no end (trademark terms renew indefinitely) but schema v1 requires until; drafted as the maximum count of 100 terms.",
        [DueMeansWindowOpen] = "The legacy due date of this series is the opening of the filing window, not the deadline; drafted faithfully as first period plus an 18-month grace.",
        [DuplicateTierRule] = "Two active legacy rules create the same tier from the same Task and status under different labels; merged into one member.",
        [FinalDueWithoutMember] = "The legacy final due date differs from the due date and no member of the block has it; the outcome rows also disagree with CalcCode. The final due date is not drafted.",
        [HearingDateAsActionDate] = "The legacy procedure overwrites the Action date with the hearing date by hand; anchor kind actionFactDate is reserved (SV-23), so the draft triggers on a manually recorded Action whose base date is the hearing date.",
        [StatedPeriodInActionName] = "The response period is encoded in the Action name, and one document code creates five Action types (statedPeriod is reserved, SV-23); the signal cannot choose among them.",
        [NoEffectiveDates] = "The legacy rules carry no effective dates; every draft uses the placeholder effective.from 1900-01-01.",
        [SignalNotEqualTo] = "A document condition uses NotEqualTo (or another operator a signal-map entry cannot express); not converted.",
        [SignalExtraConditions] = "The document rule also tests other facts (AND); a signal-map entry carries only office, IP type and filing type, so those tests are not carried.",
        [SignalContainsOnTitle] = "A value is matched with Contains or StartsWith; drafted as a code prefix or a normalised title phrase, both stricter than the legacy substring test.",
        [SignalSeveralActionTypes] = "One signal value maps to more than one Action type; the map needs a tie-break (or SV-23) before it can be used.",
        [SignalCompletedTask] = "The legacy rule logs an outgoing filing as a Task completed at birth; the draft maps the signal to a synthesised Action type code instead.",
        [SignalNoIpType] = "The rule's only matter types (Domain Names, Special Proceeding) have no ipType in contract 1.2.0; not converted.",
        [SignalBaseDateDocumentDate] = "Every legacy document Action is dated at the document date; the base date is drafted as documentDate, and the mail-date versus notification-date choice is new content.",
        [SignalValueNotCodeShaped] = "A document-code value does not have the shape of a code (spaces or other characters); drafted as a title phrase capped at yellow.",
        [TriggerConditionNotCarried] = "The legacy rule that starts a block or cycle also tests a condition the draft does not carry (a test other than the trigger Action). An informational finding is a condition the trigger already implies (an Action Date that is set); it changes nothing in the draft.",
    };
}
