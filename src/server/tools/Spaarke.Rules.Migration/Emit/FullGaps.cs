namespace Spaarke.Rules.Migration.Emit;

/// <summary>
/// The gaps of the full migration (task 203, MG-01 to MG-20), on top of the spike's MS gaps and the review's G gaps. Every draft lists
/// the ids that affect it; <c>coverage-full.json</c> carries this table and <c>notes/task-203-migration-full.md</c> explains each.
/// </summary>
public static class FullGaps
{
    public const string NoCalendar = "MG-01";
    public const string SeveralOffices = "MG-02";
    public const string FilingTypeNarrowed = "MG-03";
    public const string FactProposed = "MG-04";
    public const string TextMatchEnumerated = "MG-05";
    public const string ProxyTest = "MG-06";
    public const string MilestoneProposed = "MG-07";
    public const string CatalogProposed = "MG-08";
    public const string NotStatutory = "MG-09";
    public const string NonSt3Dropped = "MG-10";
    public const string TriggerSplit = "MG-11";
    public const string ChainInferred = "MG-12";
    public const string U14Deferred = "MG-13";
    public const string FinalBeforeDue = "MG-14";
    public const string SignalConflictRemoved = "MG-15";
    public const string RouteKindProposed = "MG-16";
    public const string DeemedFilingDate = "MG-17";
    public const string CountsFromPhaseEntry = "MG-18";
    public const string EarlierReading = "MG-19";
    public const string EntryFeeAdded = "MG-20";

    /// <summary>A period the Action carries has no operator in schema v1 (review G7, SV-23: statedPeriod is reserved).</summary>
    public const string PeriodOnAction = "G7";

    /// <summary>The 005 decision on "not equal" over a nullable fact (proposed, keep schema v1): matchesNull true, listed for review.</summary>
    public const string NullTolerantNotIn = "G11";

    /// <summary>The 005 decision on before-date offsets (proposed): a minus offset rolls backward.</summary>
    public const string BeforeDate = "G1";

    /// <summary>A cycle with no end in the legacy data runs to the schema maximum of 100 terms (spike MS-09).</summary>
    public const string CycleCount = "MS-09";

    /// <summary>The legacy data has no effective dates (spike MS-15).</summary>
    public const string NoEffectiveDates = "MS-15";

    /// <summary>An asset-date trigger becomes a milestone Action (spike MS-07).</summary>
    public const string AssetDateTrigger = "MS-07";

    public static IReadOnlyDictionary<string, string> Summaries { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        [NoCalendar] = "The office has no calendar yet (only USPTO, EPO and WIPO exist): the date does not roll (roll none). Every roll is new content.",
        [SeveralOffices] = "The legacy rule covers several offices with no shared calendar: the draft does not roll (roll none) and lists every office.",
        [FilingTypeNarrowed] = "A legacy subtype has no IP filing-type code for an office (or is a U-14 proceeding type); the filing-type test leaves it out.",
        [FactProposed] = "An asset fact name not yet in the IP fact contract is proposed (expiry).",
        [TextMatchEnumerated] = "A legacy text match on the Action type was enumerated as the Action names that match it today.",
        [ProxyTest] = "'Claims priority' and 'first priority number is set' are tested as 'the earliest priority date is set'.",
        [MilestoneProposed] = "The trigger is a proposed milestone Action type recording an asset date (R5); the write path must record it.",
        [CatalogProposed] = "Catalog kinds, categories and completion outcomes are proposals from the legacy names.",
        [NotStatutory] = "The legacy rule is marked not statutory: the member is Recommended, not Mandatory.",
        [NonSt3Dropped] = "Legacy jurisdictions that are not ST.3 offices (states, regions, historic entities) are left out of the scope.",
        [TriggerSplit] = "The legacy rule fired on any of several Actions: one draft per Action (schema v1 has one trigger).",
        [ChainInferred] = "Tiers and closing Actions were merged by matching legacy Task labels (subject chain); review the inferred block.",
        [U14Deferred] = "Scope decision U-14 is open: the rule covers contentious proceedings or domain names and is deferred, its proceeding subtype not tested.",
        [FinalBeforeDue] = "The legacy final due date falls before the due date and was not drafted.",
        [SignalConflictRemoved] = "One signal value maps to several Action types in one office; the conflicting entries were removed for review.",
        [RouteKindProposed] = "A legacy procedure or relationship with no IP filing-type code is tested on the filing route or kind code (review Q6.2; contract 1.2 illustrative values NATIONAL, PCT_NATIONAL_PHASE, REGIONAL_PCT_PHASE, HAGUE_DESIGNATION, MADRID_DESIGNATION, MADRID_IR, DIVISIONAL, CONTINUATION, CIP); procedure 'National or Divisional' is read as the national route, which a divisional takes.",
        [DeemedFilingDate] = "Legacy 'Filing Date' (or the filing-date fallback of 'Priority Else Filing Date') may be a deemed date on a right with a parent; the draft anchors on the right's own filing date (asset.dates.filing) - review whether the deadline counts from parent.dates.filing, a right ancestor in parentChain, or earliestPriority. On a right in the national or regional phase of a PCT application this is settled: asset.dates.filing is the international filing date, as the legacy 'Filing Date' was.",
        [CountsFromPhaseEntry] = "The legacy rule is dated from 'Filing Date', but on a right in the national or regional phase of a PCT application the law of the office counts this period from the day of entry: this draft covers those rights only and is dated from asset.dates.nationalPhaseEntry.",
        [EarlierReading] = "The period has two readings, mostly on a right in the national or regional phase of a PCT application. Until a patent attorney has answered, the draft gives the earlier date: no later than the time limit for the entry (earliestOf), or the legacy date but no day before the entry (latestOf).",
        [EntryFeeAdded] = "The legacy rule dates this fee for a direct filing and leaves a right with a PCT application as its parent out. This draft is new and covers those rights: due within the time limit for the entry, by the office's national chapter of the PCT Applicant's Guide.",
    };
}
