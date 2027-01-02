using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>The stable log event ids of the renewal check.</summary>
internal static class RenewalCheckEvents
{
    /// <summary>Error: the application's identity is not the one that wrote the engine's rows. Logged once for each identity.</summary>
    internal static readonly EventId IdentityChanged = new(50570, nameof(IdentityChanged));

    /// <summary>Warning: whether the identity changed could not be found out; the tick stops and the next one asks again.</summary>
    internal static readonly EventId IdentityUnknown = new(50571, nameof(IdentityUnknown));

    /// <summary>Warning: a right, a page of Tasks or the runs of a right could not be read, so nothing is concluded about it.</summary>
    internal static readonly EventId NotRead = new(50572, nameof(NotRead));

    /// <summary>Warning: Tasks this application created whose seal is not verified, with their ids.</summary>
    internal static readonly EventId UnverifiedTasks = new(50573, nameof(UnverifiedTasks));

    /// <summary>Warning: what was found about a right, or that it could not be checked, could not be recorded.</summary>
    internal static readonly EventId NotRecorded = new(50574, nameof(NotRecorded));

    /// <summary>Warning, once for a pass: how many rows of the check's table were not this application's own and how many of them were replaced, with their ids.</summary>
    internal static readonly EventId RowsNotOwn = new(50575, nameof(RowsNotOwn));

    /// <summary>Warning, once each time the alert opens: more engine Tasks have no seal than the setting allows to be shown one by one.</summary>
    internal static readonly EventId MissingSeals = new(50576, nameof(MissingSeals));

    /// <summary>Warning: the recorded start of sealing is not the one the check saw last.</summary>
    internal static readonly EventId SealStartChanged = new(50577, nameof(SealStartChanged));

    /// <summary>Warning: a tick ended before its work was done; the next one goes on from the state that is stored.</summary>
    internal static readonly EventId TickEnded = new(50578, nameof(TickEnded));

    /// <summary>Warning: the Task that shows a right's findings could not be brought up to date; the next pass tries again.</summary>
    internal static readonly EventId FindingTaskNotDone = new(50579, nameof(FindingTaskNotDone));

    /// <summary>Warning: what is at the id of a right's finding Task, or at the row that names it, is not the check's own; nothing was written.</summary>
    internal static readonly EventId FindingTaskNotOwn = new(50580, nameof(FindingTaskNotOwn));

    /// <summary>Warning, at most once for a complete pass: what it found that a system alert is raised for, as counts, under the correlation id of that alert.</summary>
    internal static readonly EventId PassAlerts = new(50581, nameof(PassAlerts));

    /// <summary>Warning: an evaluation the check was to start was not started, or the starts of a tick ended before their work was done. Nothing else is changed by it.</summary>
    internal static readonly EventId NotStarted = new(50582, nameof(NotStarted));

    /// <summary>Error, only for a complete pass: the close records the check cannot use, each with the right it names, under the correlation id of the alert that is raised for them.</summary>
    internal static readonly EventId CloseRecords = new(50583, nameof(CloseRecords));

    /// <summary>Error: how many rights a complete pass could not check for <see cref="RenewalCheckSweep.NotCheckedIsShownAfter"/>, or has no readable and writable memory of, with the first of them and
    /// why, under the correlation id of the alert that is raised for them. Also in a mode that raises no alert, and for a pass that is not complete yet when no row names the rights.</summary>
    internal static readonly EventId RightsNotChecked = new(50584, nameof(RightsNotChecked));

    /// <summary>Information, in every mode: the periods that one tick left out of the findings or of the check, each with its right and why, under the id of the pass. What is left out is said by the finding of
    /// a Task, or can be settled by nobody.</summary>
    internal static readonly EventId LeftOut = new(50585, nameof(LeftOut));
}

internal enum RenewalIdentityState
{
    /// <summary>Not known: stop the tick and ask again on the next one.</summary>
    Unknown = 0,

    NotChanged,

    /// <summary>The pass stops: no right is read, nothing is compared or started, and no row is written but the alert.</summary>
    Changed,
}

/// <summary>The answer of <see cref="RenewalCheckIdentity"/>, asked at the start of every tick.</summary>
internal sealed class RenewalIdentityAnswer
{
    internal const string NotConfirmedCode = "renewal_check.identity_not_confirmed";

    private readonly Guid _app;

    private RenewalIdentityAnswer(RenewalIdentityState state, Guid app) => (State, _app) = (state, app);

    internal RenewalIdentityState State { get; }

    internal static RenewalIdentityAnswer Unknown { get; } = new(RenewalIdentityState.Unknown, Guid.Empty);

    internal static RenewalIdentityAnswer Changed { get; } = new(RenewalIdentityState.Changed, Guid.Empty);

    internal static RenewalIdentityAnswer NotChanged(Guid app) =>
        app == Guid.Empty ? throw new ArgumentException("An identity is required.", nameof(app)) : new(RenewalIdentityState.NotChanged, app);

    /// <summary>This application's own systemuser id, which only a "not changed" answer gives.</summary>
    /// <exception cref="InvalidOperationException"><see cref="NotConfirmedCode"/>: the answer is another one.</exception>
    internal Guid Confirmed() => State == RenewalIdentityState.NotChanged ? _app : throw new InvalidOperationException(NotConfirmedCode);
}

/// <summary>
/// spaarke-rules-engine-r1 task 405l: is this application still the one that wrote the engine's rows? Everything the check trusts is recognised by its
/// creator, so whatever starts work in this area asks here first, on every tick, before a right is read.
/// </summary>
/// <remarks>
/// Decided from recorded facts only. The run-state row was created by another application user: changed. With no run-state row, one of the newest
/// <see cref="RunsRead"/> rules runs was made by another application user for nobody and none by this one: changed. A creator who is a person is
/// not this case. Anything that cannot be read gives no conclusion. "Changed" is kept as one alert row and one log entry for each identity.
/// </remarks>
internal sealed class RenewalCheckIdentity
{
    internal const int RunsRead = 50;

    private readonly IGenericEntityService _dataverse;
    private readonly RenewalCheckStore _store;
    private readonly ILogger<RenewalCheckIdentity> _logger;

    public RenewalCheckIdentity(IGenericEntityService dataverse, RenewalCheckStore store, ILogger<RenewalCheckIdentity> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    internal async Task<RenewalIdentityAnswer> AskAsync(CancellationToken ct)
    {
        try
        {
            var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty)
                return NotKnown("current_identity");

            var former = await FormerIdentityAsync(app, ct).ConfigureAwait(false);
            if (former is null)
                return NotKnown("creator");
            if (former == Guid.Empty)
                return RenewalIdentityAnswer.NotChanged(app);

            await RaiseAsync(app, former.Value, ct).ConfigureAwait(false);
            return RenewalIdentityAnswer.Changed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return NotKnown(ex.GetType().Name);
        }
    }

    /// <summary>The application user that wrote the engine's rows before <paramref name="app"/>; empty when there is none, null when that cannot be told.</summary>
    private async Task<Guid?> FormerIdentityAsync(Guid app, CancellationToken ct)
    {
        if (await _store.RunStateCreatorAsync(ct).ConfigureAwait(false) is { } creator)
            return creator.Id is { } id ? await OtherApplicationAsync([id], app, ct).ConfigureAwait(false) : null;

        var query = new QueryExpression(RunRecorder.RunEntity)
        {
            ColumnSet = new ColumnSet(RunRecorder.CreatedByColumn, RunRecorder.CreatedOnBehalfByColumn),
            TopCount = RunsRead,
        };
        query.Criteria.AddCondition(RunRecorder.JobTypeColumn, ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
        query.AddOrder("createdon", OrderType.Descending);
        var runs = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
            ?? throw new InvalidOperationException("The rules run read returned no collection.");
        var creators = runs
            .Select(r => (By: r.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id, ForNobody: r.GetAttributeValue<EntityReference>(RunRecorder.CreatedOnBehalfByColumn) is null))
            .ToList();
        if (creators.Any(c => c.By == app))
            return Guid.Empty;
        var other = await OtherApplicationAsync([.. creators.Where(c => c.ForNobody).Select(c => c.By).OfType<Guid>().Distinct()], app, ct).ConfigureAwait(false);
        return other == Guid.Empty && creators.Any(c => c.By is null) ? null : other;
    }

    /// <summary>The first of <paramref name="creators"/> that is another application user; empty when all are people or this application; null when one cannot be read.</summary>
    private async Task<Guid?> OtherApplicationAsync(IReadOnlyList<Guid> creators, Guid app, CancellationToken ct)
    {
        Guid? none = Guid.Empty;
        foreach (var creator in creators.Where(c => c != app))
        {
            switch (await ApplicationUserCheck.IsApplicationUserAsync(_dataverse, creator, _logger, ct).ConfigureAwait(false))
            {
                case true:
                    return creator;
                case null:
                    none = null;
                    break;
            }
        }

        return none;
    }

    private async Task RaiseAsync(Guid app, Guid former, CancellationToken ct)
    {
        bool raised;
        try
        {
            raised = await _store.RaiseIdentityAlertAsync(app, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Said now, and again by the next tick: the row that would say it once is not there yet.
            _logger.LogWarning(RenewalCheckEvents.IdentityUnknown, "[RULES-RENEWAL-CHECK] The identity alert could not be kept ({ExceptionType}); the next tick tries again", ex.GetType().Name);
            raised = true;
        }

        if (raised)
        {
            _logger.LogError(
                RenewalCheckEvents.IdentityChanged,
                "[RULES-RENEWAL-CHECK] The engine's rows were written by application user {FormerIdentity}, and this application is {CurrentIdentity}: the renewal check stops until that is settled",
                former, app);
        }
    }

    private RenewalIdentityAnswer NotKnown(string code)
    {
        _logger.LogWarning(RenewalCheckEvents.IdentityUnknown, "[RULES-RENEWAL-CHECK] Whether the application's identity changed is not known ({Code}); the next tick asks again", code);
        return RenewalIdentityAnswer.Unknown;
    }
}
