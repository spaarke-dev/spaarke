using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What a column of <c>sprk_renewalcheck</c> can hold. The set is closed: ids, codes, dates and counts.</summary>
internal enum RenewalCheckColumnKind
{
    /// <summary>A row id in D form.</summary>
    Id,

    /// <summary>A stable code, a version or a fingerprint; never a value with a space.</summary>
    Code,

    Choice,

    /// <summary>A whole number from 0.</summary>
    Whole,

    DateOnly,

    /// <summary>An instant, to the second.</summary>
    DateTime,
}

/// <summary>One column: its kind and, for text, its length.</summary>
internal sealed record RenewalCheckColumn(RenewalCheckColumnKind Kind, int Length = 0);

/// <summary>What a row of <c>sprk_renewalcheck</c> is; the values of <c>sprk_kind</c>.</summary>
internal enum RenewalCheckRowKind
{
    /// <summary>What is remembered of one right and slot.</summary>
    Slot = 100000000,

    /// <summary>One finding of a right and slot.</summary>
    Finding = 100000001,

    /// <summary>One due date set by a person that was shown and is accepted.</summary>
    AcceptedDate = 100000002,

    /// <summary>One finding on a single Task, from the walk over the open engine Tasks. Its right may be unknown.</summary>
    TaskFinding = 100000003,

    /// <summary>The state of the pass; one row at a fixed id.</summary>
    RunState = 100000004,

    /// <summary>How many rights of one office no rule covers.</summary>
    OfficeCount = 100000005,

    /// <summary>The alert that the application's identity changed; one row for each identity.</summary>
    IdentityAlert = 100000006,

    /// <summary>The one Task that shows a right's findings to a person: its id, its state and what was last written on it.</summary>
    FindingTask = 100000007,

    /// <summary>One line of that Task: a period and which of its Tasks. Never one for each kind of finding.</summary>
    FindingLine = 100000008,
}

/// <summary>
/// spaarke-rules-engine-r1 task 405l: the columns of <c>sprk_renewalcheck</c> (docs/data-model/sprk_renewalcheck.md), the values they take and the ids
/// of its rows. Every value written to the table goes through <see cref="ValueOf"/>, which takes only what the column's kind can hold.
/// </summary>
/// <remarks>Enforced by: <c>RenewalCheckColumnsTests</c> (the columns, kinds and lengths are those of scripts/rules/Deploy-RenewalCheckTable.ps1).</remarks>
internal static partial class RenewalCheckColumns
{
    /// <summary>A literal, so the census scanners see which table is written.</summary>
    internal const string Table = "sprk_renewalcheck";

    internal const string RowId = "sprk_renewalcheckid";
    internal const string Name = "sprk_name";

    internal const string Kind = "sprk_kind";
    internal const string RightId = "sprk_rightid";
    internal const string Slot = "sprk_slot";
    internal const string DesignItemId = "sprk_designitemid";
    internal const string FindingCode = "sprk_findingcode";
    internal const string Period = "sprk_period";
    internal const string ThroughPeriod = "sprk_throughperiod";
    internal const string StoredThroughPeriod = "sprk_storedthroughperiod";
    internal const string ExpectedThroughPeriod = "sprk_expectedthroughperiod";
    internal const string Member = "sprk_member";
    internal const string TaskId = "sprk_taskid";
    internal const string CheckState = "sprk_checkstate";
    internal const string ReasonCode = "sprk_reasoncode";
    internal const string DueDate = "sprk_duedate";
    internal const string StoredDate = "sprk_storeddate";
    internal const string FirstSeenOn = "sprk_firstseenon";
    internal const string PassesSeen = "sprk_passesseen";
    internal const string Fingerprint = "sprk_fingerprint";
    internal const string FingerprintPlanner = "sprk_fingerprintplanner";
    internal const string Attempts = "sprk_attempts";
    internal const string LastAttemptOn = "sprk_lastattempton";
    internal const string AttemptsOf = "sprk_attemptsof";
    internal const string StartKind = "sprk_startkind";
    internal const string StartCode = "sprk_startcode";
    internal const string StartRunId = "sprk_startrunid";
    internal const string LastRunId = "sprk_lastrunid";
    internal const string FindingTaskId = "sprk_findingtaskid";
    internal const string FindingGeneration = "sprk_findinggeneration";
    internal const string FindingAssignee = "sprk_findingassignee";
    internal const string FindingAsked = "sprk_findingasked";
    internal const string QuietUntil = "sprk_quietuntil";
    internal const string AckPeriod = "sprk_ackperiod";
    internal const string AckBy = "sprk_ackby";
    internal const string AckOn = "sprk_ackon";
    internal const string AckGraceDate = "sprk_ackgracedate";
    internal const string ReplacedCreator = "sprk_replacedcreator";
    internal const string ReplacedModifier = "sprk_replacedmodifier";
    internal const string ReplacedVersion = "sprk_replacedversion";
    internal const string ReplacedState = "sprk_replacedstate";
    internal const string ReplacedFinding = "sprk_replacedfinding";
    internal const string PassStartedOn = "sprk_passstartedon";
    internal const string PassEndedOn = "sprk_passendedon";
    internal const string FirstTryOn = "sprk_firsttryon";
    internal const string RightPosition = "sprk_rightposition";
    internal const string RightWalkDoneOn = "sprk_rightwalkdoneon";
    internal const string TaskPosition = "sprk_taskposition";
    internal const string TaskWalkDoneOn = "sprk_taskwalkdoneon";
    internal const string ActionPosition = "sprk_actionposition";
    internal const string ActionWalkDoneOn = "sprk_actionwalkdoneon";
    internal const string CountPlanned = "sprk_countplanned";
    internal const string CountEqual = "sprk_countequal";
    internal const string CountToStart = "sprk_counttostart";
    internal const string CountToShow = "sprk_counttoshow";
    internal const string CountCouldNotPlan = "sprk_countcouldnotplan";
    internal const string CountCouldNotCheck = "sprk_countcouldnotcheck";
    internal const string CountNoRule = "sprk_countnorule";
    internal const string CountIgnored = "sprk_countignored";
    internal const string CountReplaced = "sprk_countreplaced";
    internal const string CountNative = "sprk_countnative";
    internal const string CountAcknowledged = "sprk_countacknowledged";
    internal const string CountSealMismatch = "sprk_countsealmismatch";
    internal const string CountBeforeSeal = "sprk_countbeforeseal";
    internal const string CountNoSeal = "sprk_countnoseal";
    internal const string CountSealDueSoon = "sprk_countsealduesoon";
    internal const string CountSealNoPeriod = "sprk_countsealnoperiod";
    internal const string CountFindingMade = "sprk_countfindingmade";
    internal const string CountFindingReopened = "sprk_countfindingreopened";
    internal const string CountFindingClosed = "sprk_countfindingclosed";
    internal const string CountFindingNotOwn = "sprk_countfindingnotown";
    internal const string CountFindingNoOwner = "sprk_countfindingnoowner";
    internal const string CountFindingNotDone = "sprk_countfindingnotdone";
    internal const string CountLinesQuiet = "sprk_countlinesquiet";
    internal const string CountAssigneeNone = "sprk_countassigneenone";
    internal const string CountAssigneeRefused = "sprk_countassigneerefused";
    internal const string CountAssigneeNotAnswered = "sprk_countassigneenotanswered";
    internal const string CountFindingUnassigned = "sprk_countfindingunassigned";
    internal const string SealEarliestDue = "sprk_sealearliestdue";
    internal const string SealCheck = "sprk_sealcheck";
    internal const string SealAlert = "sprk_sealalert";
    internal const string OldestUncheckedRight = "sprk_oldestuncheckedright";
    internal const string Mode = "sprk_mode";
    internal const string Release = "sprk_release";
    internal const string OfficeCode = "sprk_officecode";

    private const int IdLength = 36;

    /// <summary>How an instant is kept in a code column: the start of sealing, on the run-state row.</summary>
    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>What <see cref="CodeOrMark"/> gives for a value that is not a code.</summary>
    internal const string NotACode = "not_a_code";

    /// <summary>Every column but the row id and the name.</summary>
    internal static IReadOnlyDictionary<string, RenewalCheckColumn> All { get; } = new Dictionary<string, RenewalCheckColumn>(StringComparer.Ordinal)
    {
        [Kind] = new(RenewalCheckColumnKind.Choice),
        [RightId] = new(RenewalCheckColumnKind.Id, IdLength),
        [Slot] = new(RenewalCheckColumnKind.Code, 100),
        [DesignItemId] = new(RenewalCheckColumnKind.Id, IdLength),
        [FindingCode] = new(RenewalCheckColumnKind.Code, 64),
        [Period] = new(RenewalCheckColumnKind.Whole),
        [ThroughPeriod] = new(RenewalCheckColumnKind.Whole),
        [StoredThroughPeriod] = new(RenewalCheckColumnKind.Whole),
        [ExpectedThroughPeriod] = new(RenewalCheckColumnKind.Whole),
        [Member] = new(RenewalCheckColumnKind.Code, 32),
        [TaskId] = new(RenewalCheckColumnKind.Id, IdLength),
        [CheckState] = new(RenewalCheckColumnKind.Code, 64),
        [ReasonCode] = new(RenewalCheckColumnKind.Code, 100),
        [DueDate] = new(RenewalCheckColumnKind.DateOnly),
        [StoredDate] = new(RenewalCheckColumnKind.DateOnly),
        [FirstSeenOn] = new(RenewalCheckColumnKind.DateTime),
        [PassesSeen] = new(RenewalCheckColumnKind.Whole),
        [Fingerprint] = new(RenewalCheckColumnKind.Code, 32),
        [FingerprintPlanner] = new(RenewalCheckColumnKind.Whole),
        [Attempts] = new(RenewalCheckColumnKind.Whole),
        [LastAttemptOn] = new(RenewalCheckColumnKind.DateTime),
        [AttemptsOf] = new(RenewalCheckColumnKind.Code, 100),
        [StartKind] = new(RenewalCheckColumnKind.Code, 16),
        [StartCode] = new(RenewalCheckColumnKind.Code, 100),
        [StartRunId] = new(RenewalCheckColumnKind.Id, IdLength),
        [LastRunId] = new(RenewalCheckColumnKind.Id, IdLength),
        [FindingTaskId] = new(RenewalCheckColumnKind.Id, IdLength),
        [FindingGeneration] = new(RenewalCheckColumnKind.Whole),
        [FindingAssignee] = new(RenewalCheckColumnKind.Id, IdLength),
        [FindingAsked] = new(RenewalCheckColumnKind.Id, IdLength),
        [QuietUntil] = new(RenewalCheckColumnKind.DateOnly),
        [AckPeriod] = new(RenewalCheckColumnKind.Whole),
        [AckBy] = new(RenewalCheckColumnKind.Id, IdLength),
        [AckOn] = new(RenewalCheckColumnKind.DateTime),
        [AckGraceDate] = new(RenewalCheckColumnKind.DateOnly),
        [ReplacedCreator] = new(RenewalCheckColumnKind.Id, IdLength),
        [ReplacedModifier] = new(RenewalCheckColumnKind.Id, IdLength),
        [ReplacedVersion] = new(RenewalCheckColumnKind.Code, 32),
        [ReplacedState] = new(RenewalCheckColumnKind.Code, 64),
        [ReplacedFinding] = new(RenewalCheckColumnKind.Code, 64),
        [PassStartedOn] = new(RenewalCheckColumnKind.DateTime),
        [PassEndedOn] = new(RenewalCheckColumnKind.DateTime),
        [FirstTryOn] = new(RenewalCheckColumnKind.DateTime),
        [RightPosition] = new(RenewalCheckColumnKind.Id, IdLength),
        [RightWalkDoneOn] = new(RenewalCheckColumnKind.DateTime),
        [TaskPosition] = new(RenewalCheckColumnKind.Id, IdLength),
        [TaskWalkDoneOn] = new(RenewalCheckColumnKind.DateTime),
        [ActionPosition] = new(RenewalCheckColumnKind.Id, IdLength),
        [ActionWalkDoneOn] = new(RenewalCheckColumnKind.DateTime),
        [CountPlanned] = new(RenewalCheckColumnKind.Whole),
        [CountEqual] = new(RenewalCheckColumnKind.Whole),
        [CountToStart] = new(RenewalCheckColumnKind.Whole),
        [CountToShow] = new(RenewalCheckColumnKind.Whole),
        [CountCouldNotPlan] = new(RenewalCheckColumnKind.Whole),
        [CountCouldNotCheck] = new(RenewalCheckColumnKind.Whole),
        [CountNoRule] = new(RenewalCheckColumnKind.Whole),
        [CountIgnored] = new(RenewalCheckColumnKind.Whole),
        [CountReplaced] = new(RenewalCheckColumnKind.Whole),
        [CountNative] = new(RenewalCheckColumnKind.Whole),
        [CountAcknowledged] = new(RenewalCheckColumnKind.Whole),
        [CountSealMismatch] = new(RenewalCheckColumnKind.Whole),
        [CountBeforeSeal] = new(RenewalCheckColumnKind.Whole),
        [CountNoSeal] = new(RenewalCheckColumnKind.Whole),
        [CountSealDueSoon] = new(RenewalCheckColumnKind.Whole),
        [CountSealNoPeriod] = new(RenewalCheckColumnKind.Whole),
        [CountFindingMade] = new(RenewalCheckColumnKind.Whole),
        [CountFindingReopened] = new(RenewalCheckColumnKind.Whole),
        [CountFindingClosed] = new(RenewalCheckColumnKind.Whole),
        [CountFindingNotOwn] = new(RenewalCheckColumnKind.Whole),
        [CountFindingNoOwner] = new(RenewalCheckColumnKind.Whole),
        [CountFindingNotDone] = new(RenewalCheckColumnKind.Whole),
        [CountLinesQuiet] = new(RenewalCheckColumnKind.Whole),
        [CountAssigneeNone] = new(RenewalCheckColumnKind.Whole),
        [CountAssigneeRefused] = new(RenewalCheckColumnKind.Whole),
        [CountAssigneeNotAnswered] = new(RenewalCheckColumnKind.Whole),
        [CountFindingUnassigned] = new(RenewalCheckColumnKind.Whole),
        [SealEarliestDue] = new(RenewalCheckColumnKind.DateOnly),
        [SealCheck] = new(RenewalCheckColumnKind.Choice),
        [SealAlert] = new(RenewalCheckColumnKind.Choice),
        [OldestUncheckedRight] = new(RenewalCheckColumnKind.Id, IdLength),
        [Mode] = new(RenewalCheckColumnKind.Choice),
        [Release] = new(RenewalCheckColumnKind.Code, 100),
        [OfficeCode] = new(RenewalCheckColumnKind.Code, 20),
    };

    /// <summary>The columns a read asks for: every column, who wrote the row, and its version.</summary>
    internal static readonly string[] ReadColumns =
    [
        .. All.Keys, RunRecorder.CreatedByColumn, RunRecorder.ModifiedByColumn, RunRecorder.CreatedOnBehalfByColumn, RunRecorder.ModifiedOnBehalfByColumn,
        RunRecorder.VersionNumberColumn,
    ];

    /// <summary>The columns that say what a row is about; its id is computed from them. A kind that is not listed has no such columns.</summary>
    private static readonly Dictionary<RenewalCheckRowKind, string[]> KeyColumns = new()
    {
        [RenewalCheckRowKind.Slot] = [RightId, Slot, DesignItemId],
        [RenewalCheckRowKind.Finding] =
            [RightId, Slot, DesignItemId, FindingCode, Period, ThroughPeriod, StoredThroughPeriod, ExpectedThroughPeriod, Member, TaskId],
        [RenewalCheckRowKind.AcceptedDate] = [RightId, Slot, DesignItemId, TaskId],
        [RenewalCheckRowKind.TaskFinding] = [TaskId],
        [RenewalCheckRowKind.OfficeCount] = [OfficeCode],
        [RenewalCheckRowKind.FindingTask] = [RightId],
        [RenewalCheckRowKind.FindingLine] = [RightId, Period, Member],
    };

    /// <summary>The fixed id of the run-state row.</summary>
    internal static readonly Guid RunStateId = IdOf(RenewalCheckRowKind.RunState, []);

    /// <summary>The id of the alert for one application identity.</summary>
    internal static Guid IdentityAlertId(Guid app) => IdOf(RenewalCheckRowKind.IdentityAlert, [app.ToString("D")]);

    /// <summary>The id of the row that holds <paramref name="values"/>, computed from its key columns: the same key always gives the same id.</summary>
    internal static Guid IdOf(RenewalCheckRowKind kind, IReadOnlyDictionary<string, object?> values) =>
        IdOf(kind, KeyColumns[kind].Select(c => Convert.ToString(values.GetValueOrDefault(c), CultureInfo.InvariantCulture)));

    /// <summary>
    /// The key columns of a stored row when the row is at the id they give and each holds what its kind allows; null for any other row, which is
    /// then not one this application could have written.
    /// </summary>
    internal static Dictionary<string, object?>? KeyOf(Entity row, RenewalCheckRowKind kind)
    {
        if (!KeyColumns.TryGetValue(kind, out var columns))
            return null;
        var values = columns.ToDictionary(c => c, c => row.GetAttributeValue<object?>(c) is "" ? null : row.GetAttributeValue<object?>(c), StringComparer.Ordinal);
        var allowed = values.All(v => v.Value is null || All[v.Key].Kind switch
        {
            RenewalCheckColumnKind.Id => v.Value is string id && Guid.TryParseExact(id, "D", out _),
            RenewalCheckColumnKind.Code => v.Value is string code && IsCode(code, All[v.Key].Length),
            RenewalCheckColumnKind.Whole => v.Value is int,
            _ => false,
        });
        return allowed && IdOf(kind, values) == row.Id ? values : null;
    }

    /// <summary>The stored form of <paramref name="value"/> in <paramref name="column"/>; null for null.</summary>
    /// <exception cref="ArgumentException">The column does not hold such a value. The message names the column, never the value.</exception>
    internal static object? ValueOf(string column, object? value)
    {
        var spec = All[column];
        return (spec.Kind, value) switch
        {
            (_, null) => null,
            (RenewalCheckColumnKind.Id, Guid id) when id != Guid.Empty => id.ToString("D"),
            (RenewalCheckColumnKind.Code, string code) when IsCode(code, spec.Length) => code,
            (RenewalCheckColumnKind.Choice, Enum choice) => new OptionSetValue(Convert.ToInt32(choice, CultureInfo.InvariantCulture)),
            (RenewalCheckColumnKind.Whole, int number and >= 0) => number,
            (RenewalCheckColumnKind.DateOnly, LocalDate date) => date.ToDateTimeUnspecified(),
            (RenewalCheckColumnKind.DateTime, DateTimeOffset at) => ToSecond(at).UtcDateTime,
            _ => throw new ArgumentException($"{Table}.{column} holds a {spec.Kind}; the value given is not one.", nameof(value)),
        };
    }

    /// <summary>Dataverse keeps a time to the second.</summary>
    internal static DateTimeOffset ToSecond(DateTimeOffset at) => new(at.UtcTicks - (at.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);

    /// <summary><paramref name="stored"/> when it is one of the check's own result codes, <see cref="NotACode"/> when it is anything else, null when empty.</summary>
    internal static string? CodeOrMark(string? stored) =>
        string.IsNullOrEmpty(stored) ? null : RenewalCheckCodes.NextOf.ContainsKey(stored) || RenewalOwnCodes.All.Contains(stored) ? stored : NotACode;

    /// <summary><paramref name="code"/> when an office count can be kept under it, <see cref="NotACode"/> when it is empty or cannot.</summary>
    internal static string OfficeOrMark(string? code) => code is not null && IsCode(code, All[OfficeCode].Length) ? code : NotACode;

    /// <summary>Two stored values are the same; an empty text is no value.</summary>
    internal static bool Same(object? a, object? b) => (a, b) switch
    {
        (OptionSetValue x, OptionSetValue y) => x.Value == y.Value,
        (DateTime x, DateTime y) => x.Ticks == y.Ticks,
        _ => Equals(a is "" ? null : a, b is "" ? null : b),
    };

    internal static Guid? IdIn(Entity row, string column) => Guid.TryParseExact(row.GetAttributeValue<string>(column), "D", out var id) ? id : null;

    internal static string? CodeIn(Entity row, string column) => row.GetAttributeValue<string>(column) is { Length: > 0 } code ? code : null;

    internal static LocalDate? DateIn(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } date ? LocalDate.FromDateTime(date) : null;

    internal static DateTimeOffset? InstantIn(Entity row, string column) =>
        row.GetAttributeValue<DateTime?>(column) is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null;

    /// <summary><paramref name="at"/> as a code column keeps it, in UTC and to the second.</summary>
    internal static string? InstantCode(DateTimeOffset? at) => at?.UtcDateTime.ToString(InstantFormat, CultureInfo.InvariantCulture);

    internal static DateTimeOffset? InstantCodeIn(Entity row, string column) =>
        DateTimeOffset.TryParseExact(CodeIn(row, column), InstantFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : null;

    internal static int CountIn(Entity row, string column) => row.GetAttributeValue<int?>(column) ?? 0;

    private static Guid IdOf(RenewalCheckRowKind kind, IEnumerable<string?> parts) =>
        RunRecorder.NameBasedId(string.Join('|', [$"renewal-check-{kind}", .. parts]));

    private static bool IsCode(string value, int length) => value.Length <= length && Code().IsMatch(value);

    /// <summary>Letters, digits and the marks codes, slots and release ids use. No space and no separator of a row id's parts.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_.:/+\-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Code();
}
