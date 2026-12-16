using System.Security.Claims;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Finance;

// =====================================================================================================================
// ebilling-r1 task 201 (EB-D-277; design notes/201-finance-alerts.md D2-D5, reviewed by ontology-r1 2026-12-15).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). A scoped service in the existing Finance area
// of the BFF, registered in FinanceModule beside IFinanceSummaryService: no package, no endpoint, no background work, no AI-internal type.
// Its one caller is GetMatterFinanceTool (per request). MatterSummaryWorkflow does NOT call it: the matter summary is saved to the matter for
// every reader, so it never carries per-caller alerts (owner decision 2026-12-15).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: SignalReadService.ReadAsync (every Signal read a user sees, as the caller), FinanceSignalPolicies (which policies are finance
//     alerts), IFinanceSummaryService (the cached figures; its ActiveSignals list has been empty since task 198, EB-D-277).
//   Extension: the Signal read is reused, narrowed through its own SignalReadNarrowing (no second Signals reader, ontology-r1's shape); the
//     summary service cannot hold the alerts because its result is cached per tenant and matter, shared across users (ADR-009), while the
//     alerts must be read as each user. This class only builds the narrowing and maps the rows.
//   Cost of doing nothing: Copilot's matter finance answer keeps saying "Spend and budget alerts: not available here" for every user,
//     though the alerts exist in the worklist (task 201's goal fails).
// =====================================================================================================================

/// <summary>What a finance alert read answered.</summary>
public enum MatterFinanceAlertOutcome
{
    /// <summary>The read succeeded: <see cref="MatterFinanceAlerts.Alerts"/> is every alert the caller can see (possibly none).</summary>
    Ok,

    /// <summary>The alerts could not be read (a fault, the policies or the catalog could not be read): "not available", never "none".</summary>
    NotAvailable,

    /// <summary>No signed-in caller, or the caller could not be resolved: no alerts, never an app-only fallback (ontology-r1 condition 6).</summary>
    NoUser,
}

/// <summary>A finance alert read's answer. <see cref="Alerts"/> is empty unless <see cref="Outcome"/> is <see cref="MatterFinanceAlertOutcome.Ok"/>.</summary>
public sealed record MatterFinanceAlerts(MatterFinanceAlertOutcome Outcome, IReadOnlyList<SpendSignalDto> Alerts)
{
    public static MatterFinanceAlerts NotAvailable { get; } = new(MatterFinanceAlertOutcome.NotAvailable, []);

    public static MatterFinanceAlerts NoUser { get; } = new(MatterFinanceAlertOutcome.NoUser, []);
}

/// <summary>
/// A matter's open spend, budget and utilization alerts that the caller can see, read AS THE CALLER, per request, never cached.
/// </summary>
public interface IMatterFinanceAlertReader
{
    /// <summary>The alerts on <paramref name="matterId"/> that <paramref name="user"/> can see, Critical first, then newest.</summary>
    Task<MatterFinanceAlerts> ReadAsync(Guid matterId, ClaimsPrincipal? user, CancellationToken ct);
}

/// <summary>
/// The finance alerts of one matter (task 201): the open Threshold Signals of the finance policies (<see cref="FinanceSignalPolicies"/>,
/// found at read time) on that core record, through <see cref="SignalReadService.ReadAsync"/> on <see cref="WorklistSet.Lanes"/>, narrowed
/// by a <see cref="SignalReadNarrowing"/> (core record + policies). Every worklist rule decides what is listed: a Signal any rule hides is
/// not listed and leaves no trace (no "hidden" count). Only the policies that can raise a Signal on this matter are asked for (a matter Threshold,
/// tenant-wide or limited to this matter), in lists of at most <see cref="SignalReadService.IdChunk"/>: one read per list, rows merged, and a list that
/// is not read fine makes the whole answer "not available" (201b). Each row maps to a <see cref="SpendSignalDto"/> (design D3, ontology-r1 C2):
/// type from the policy's compared column, severity from the read's rank key, generated-at from first detected, message the Signal's own
/// sentence as the worklist returns it.
/// </summary>
/// <remarks>Logs carry counts and outcomes only (ADR-015): never the matter id, the core type id or a policy id.</remarks>
internal sealed class MatterFinanceAlertReader : IMatterFinanceAlertReader
{
    /// <summary><see cref="SpendSignalDto.SignalType"/> by the Threshold's compared column.</summary>
    internal static readonly IReadOnlyDictionary<string, string> TypeByComparedField = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FinanceBaseValues.SpendColumn] = "Spend",
        [FinanceBaseValues.BudgetColumn] = "Budget",
        [FinanceBaseValues.UtilizationColumn] = "Utilization",
    };

    private readonly SignalReadService _signals;
    private readonly IGenericEntityService _entities;
    private readonly PolicyVersionValidator _validator;
    private readonly TimeProvider _clock;
    private readonly ILogger<MatterFinanceAlertReader> _logger;

    public MatterFinanceAlertReader(
        SignalReadService signals, IGenericEntityService entities, PolicyVersionValidator validator, TimeProvider clock,
        ILogger<MatterFinanceAlertReader> logger)
    {
        _signals = signals ?? throw new ArgumentNullException(nameof(signals));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<MatterFinanceAlerts> ReadAsync(Guid matterId, ClaimsPrincipal? user, CancellationToken ct)
    {
        // ontology-r1 condition 6: no user, no alerts; nothing is read.
        if (!DecisionCapability.HasSignedInCaller(user))
        {
            return MatterFinanceAlerts.NoUser;
        }

        try
        {
            var coreType = await _signals.CoreRecordTypeRefIdAsync(FinanceBaseValues.MatterEntity, ct).ConfigureAwait(false);
            if (coreType is not { } coreTypeRefId)
            {
                _logger.LogWarning("Finance alerts: the matter table has no single active catalog row; not available.");
                return MatterFinanceAlerts.NotAvailable;
            }

            var policies = await FinanceSignalPolicies.ReadAsync(_entities, _validator, _clock, _logger, ct).ConfigureAwait(false);
            if (policies is null)
            {
                return MatterFinanceAlerts.NotAvailable;
            }

            // Only the policies that can raise a Signal on THIS matter: a Threshold on a matter (not a project) that is tenant-wide or
            // limited to this matter. The filter rides in the GET URL, so it must stay bounded (201b, uac-r2).
            var applicable = policies.Where(p => p.Value.AppliesToMatter(matterId)).ToDictionary(p => p.Key, p => p.Value.ComparedField);

            // An empty policy set is passed as it is (one read): the read answers "none" after its caller step (ontology-r1 C1), so a
            // caller it cannot resolve is still "no user", never "none". More than SignalReadService.IdChunk policies are read in chunks
            // of at most that many ids, one read per chunk, rows merged; the first chunk's caller step runs before any other.
            IReadOnlyList<Guid[]> chunks = applicable.Count == 0 ? new[] { Array.Empty<Guid>() } : [.. applicable.Keys.Chunk(SignalReadService.IdChunk)];
            var reads = new List<(WorklistResponse Response, IReadOnlyDictionary<Guid, WorklistItemExtras> Extras)>(chunks.Count);
            foreach (var chunk in chunks)
            {
                var extras = new Dictionary<Guid, WorklistItemExtras>();
                var narrowing = new SignalReadNarrowing(CoreRecord: new SignalCoreNarrowing(coreTypeRefId, matterId), PolicyIds: chunk);
                var read = await _signals.ReadAsync(WorklistSet.Lanes, user, ct, extras, narrowing).ConfigureAwait(false);
                switch (read.Outcome)
                {
                    case SignalReadOutcome.CallerUnresolved:
                        return MatterFinanceAlerts.NoUser;
                    case SignalReadOutcome.Ok when read.Response is { } response:
                        reads.Add((response, extras));
                        break;
                    default:
                        // Fail closed: one chunk that is not Ok makes the whole answer "not available", never a partial list.
                        _logger.LogWarning("Finance alerts: the Signal read answered {Outcome} ({Reason}); not available.", read.Outcome, read.Reason);
                        return MatterFinanceAlerts.NotAvailable;
                }
            }

            var alerts = Map(reads, applicable);
            _logger.LogInformation("Finance alerts: {Count} alert(s) the caller can see.", alerts.Count);
            return new MatterFinanceAlerts(MatterFinanceAlertOutcome.Ok, alerts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The type only (ADR-015: a Dataverse message can carry ids).
            _logger.LogError("Finance alerts: the read faulted ({ExceptionType}); not available.", ex.GetType().Name);
            return MatterFinanceAlerts.NotAvailable;
        }
    }

    /// <summary>
    /// Every lane's rows, each mapped by design D3 (ontology-r1 C2), Critical first, then newest. A row whose policy is not a finance
    /// policy (none can be: the read was narrowed to them) is not listed. Pure.
    /// </summary>
    internal static IReadOnlyList<SpendSignalDto> Map(
        WorklistResponse response, IReadOnlyDictionary<Guid, WorklistItemExtras> extras, IReadOnlyDictionary<Guid, string> comparedFieldByPolicy) =>
        Map([(response, extras)], comparedFieldByPolicy);

    /// <summary>
    /// The rows of one or more chunked reads (a Signal id read twice is listed once), mapped as <see cref="Map(WorklistResponse, IReadOnlyDictionary{Guid, WorklistItemExtras}, IReadOnlyDictionary{Guid, string})"/>
    /// and ordered across all of them. Pure.
    /// </summary>
    internal static IReadOnlyList<SpendSignalDto> Map(
        IEnumerable<(WorklistResponse Response, IReadOnlyDictionary<Guid, WorklistItemExtras> Extras)> reads,
        IReadOnlyDictionary<Guid, string> comparedFieldByPolicy)
    {
        var alerts = new List<(int Rank, SpendSignalDto Alert)>();
        var seen = new HashSet<Guid>();
        foreach (var (row, extras) in reads.SelectMany(r => r.Response.Lanes.SelectMany(l => l.Groups).SelectMany(g => g.Items).Select(item => (item, r.Extras))))
        {
            if (!extras.TryGetValue(row.SignalId, out var extra)
                || extra.PolicyId is not { } policyId
                || !comparedFieldByPolicy.TryGetValue(policyId, out var field)
                || !TypeByComparedField.TryGetValue(field, out var type)
                || !seen.Add(row.SignalId))
            {
                continue;
            }

            var raised = row.RaisedOn ?? extra.Rank.FirstDetected;
            alerts.Add((extra.Rank.SeverityRank, new SpendSignalDto
            {
                SignalType = type,
                Severity = SeverityOf(extra.Rank.SeverityRank),
                Message = row.Sentence ?? string.Empty,
                GeneratedAt = raised?.UtcDateTime ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
            }));
        }

        return [.. alerts
            .OrderBy(a => a.Rank is >= 0 and <= 2 ? a.Rank : 2)
            .ThenByDescending(a => a.Alert.GeneratedAt)
            .Select(a => a.Alert)];
    }

    /// <summary>ontology-r1 C2: <see cref="RankKey.SeverityRank"/> 0 Critical, 1 Warning, 2 Info; anything else (3, unknown) Info.</summary>
    internal static string SeverityOf(int severityRank) => severityRank switch
    {
        0 => "Critical",
        1 => "Warning",
        _ => "Info",
    };
}
