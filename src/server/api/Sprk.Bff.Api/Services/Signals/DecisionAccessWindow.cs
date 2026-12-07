using System.Collections.Concurrent;
using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// ISS-010 (#3184) part C: ONE decision commit's caller-access answers, kept per request so the commit asks Dataverse each
/// question once per step instead of once per check. Opened by <see cref="DecisionCommitService"/> (just before FR-51,
/// <see cref="Open"/>) and, for one record create, by <c>ChildRecordEndpoints.CreateAsync</c> (<see cref="OpenForCreate"/>), and
/// carried in the request's <see cref="HttpContext.Items"/> under a private key; readers reach it only through <see cref="Of"/>,
/// which answers null when no window is open, its opener closed it, or the running step is suspended.
/// </summary>
/// <remarks>
/// <para><b>Two openers (ArchTest <c>DecisionAccessWindowGuardTests</c>).</b> (1) The decision commit, as below. (2) A record create
/// on the child-records route (create-latency design 2026-12-07, item 2; uac-r2 conditions): only when the request holds no window
/// (inside a commit the commit's window is used, and none is opened over a suspended step), with the same off switch, keyed to the
/// one caller (their <c>WhoAmI</c>). It is never stepped: it holds the create's own pre-write asks, and the create pipeline closes
/// it before its one write (<c>RecordCreationRequest.AccessWindowClosedAtWrite</c>, closed by <c>RecordCreationService.CreateAsync</c>
/// before step 11; ArchTest <c>PostCreateNoCallerAccessGuardTests</c>), so no post-write step is ever answered from it. The same
/// rule makes this sound as for the commit: it keeps Dataverse's answers, never a decision, and every caller-access question of a
/// create precedes its one write.</para>
/// <para><b>What it keeps (uac-r2 design, approved with amendments 2026-11-25).</b> Dataverse's own answers, never a decision:
/// each caller still runs its own rule over the answer it is handed.</para>
/// <list type="bullet">
/// <item>(c) record access: the probe's <c>RetrievePrincipalAccess</c> mask per (caller object id, entity set, record), a 2xx
/// mask or a 403 (<see cref="AccessRights.None"/>, Dataverse's own denial); an unknown (null) answer is never kept. And the route
/// core's <c>RetrievePrincipalAccess</c> GETs per (caller systemuserid, path), success only. Both are CLEARED after every
/// executor step (<see cref="EndStep"/>), whatever its outcome, and on any write through <see cref="CallerClient"/>.</item>
/// <item>(a) privileges: the probe's answer per (caller object id, privilege), Held or NotHeld (never Faulted), and the route
/// core's <c>RetrieveUserSetOfPrivilegesByNames</c> GETs per (caller systemuserid, path), success only; and (b) the route core's
/// <c>sprk_recordtype_refs(…)</c> GETs per (caller systemuserid, path), success only. These live until the window closes: the
/// commit path never edits roles, team membership or the record-type catalog (A2 ArchTest).</item>
/// </list>
/// <para><b>Suspension.</b> A step's own asks may reuse earlier answers only when every ask of the step comes before its one write.
/// That is true only of <see cref="ChildCreateExecutorBase"/> (its <c>WriteAsync</c> is <c>sealed</c>, and the step-12 ArchTest keeps
/// the post-create code free of caller-access questions). For any other executor <see cref="BeginStep"/> suspends the window for
/// its execute, so its asks and writes never meet a kept answer.</para>
/// <para><b>The route core's client.</b> <see cref="CallerClient"/> wraps only the concrete <see cref="DataverseUserClient"/>: every
/// instance of it in one request speaks with that request's bearer token as that one caller (the argument of #3193's
/// <c>CallerMetadataReadMemo.For</c>). Any other <see cref="IDataverseUserClient"/> is returned unwrapped and gets no kept answer.
/// The wrapper is a per-request view: production resolves a fresh transient client per create, and every create of the commit
/// shares this window's stores.</para>
/// <para><b>Off switch and observability.</b> <c>Signals:DecisionAccessWindow:Enabled</c> (<see cref="EnabledConfigKey"/>, default on; absent
/// or blank is on; a value that is neither true nor false is OFF, with a Warning): <c>false</c> makes <see cref="Open"/> return the already-closed window, so the commit asks Dataverse
/// every time. At Debug the window logs once per executor step (<see cref="EndStep"/>) and once when it closes: hit and miss counts
/// per store (record access, privilege, record-type catalog) and the request's trace id. Counts only; never an identity, record id,
/// path or claim.</para>
/// <para><b>ADR-003 / ADR-009 (Path C, comply).</b> A per-request snapshot of Dataverse's UAC answers for one decision commit on one
/// <see cref="HttpContext"/>; nothing is shared across requests, callers or processes, and nothing is written to any shared store.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>CallerMetadataReadMemo.RequestScope</c> (schema reads,
/// request-long, never cleared by a write) and <c>CallerWhoAmIMemo</c> (one answer per credential). Extension: neither can hold access
/// answers, which must clear after every step and be suspended for writers. Cost of doing nothing: the four-action commit asks
/// 23 more caller-access calls (about 2 s live) inside a commit already over its 15 s target.</para>
/// </remarks>
internal sealed class DecisionAccessWindow : IDisposable
{
    /// <summary>The <see cref="HttpContext.Items"/> key; a private object, so no other code can reach the slot.</summary>
    private static readonly object ItemsKey = new();

    /// <summary>The kinds of answer the window keeps, for the hit and miss counts: record access (probe and route), privileges (probe and route), the record-type catalog (route).</summary>
    private enum Store
    {
        RecordAccess,
        Privilege,
        Catalog,
    }

    private const int StoreCount = 3;

    private const string PrincipalAccessCall = "/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(";
    private const string PrivilegeSetCall = "/Microsoft.Dynamics.CRM.RetrieveUserSetOfPrivilegesByNames(";
    private const string RecordTypeCatalogRead = "sprk_recordtype_refs(";

    private readonly HttpContext _request;
    private readonly Guid _callerSystemUserId;

    // (c) record access: cleared after every step.
    private readonly ConcurrentDictionary<(Guid Caller, string EntitySet, Guid Record), AccessRights> _probeRights = new();
    private readonly ConcurrentDictionary<(Guid Caller, string Path), (int StatusCode, string? RawJson)> _routeRights = new();

    // (a) privileges and (b) the record-type catalog: kept until the window closes.
    private readonly ConcurrentDictionary<(Guid Caller, string Privilege), CallerPrivilegeAnswer> _probePrivileges = new();
    private readonly ConcurrentDictionary<(Guid Caller, string Path), (int StatusCode, string? RawJson)> _routeCommitLong = new();

    // Single flight: the route core's reads in flight, per store, record-access generation, caller and path.
    private readonly ConcurrentDictionary<(Store Kind, long Generation, Guid Caller, string Path), CallerMetadataReadMemo.SharedFlight> _routeInFlight = new();
    private long _recordAccessGeneration;

    private volatile bool _suspended;
    private volatile bool _closed;

    // K4 observability: kept-answer hits and misses per store, for the running step and for the whole window. Counts only: no
    // identity, record id, path or claim is ever logged. The trace id is the request's own correlation id.
    private readonly ILogger? _logger;
    private readonly string _traceId;
    private readonly long[] _stepHits = new long[StoreCount];
    private readonly long[] _stepMisses = new long[StoreCount];
    private readonly long[] _hits = new long[StoreCount];
    private readonly long[] _misses = new long[StoreCount];
    private int _steps;

    private DecisionAccessWindow(HttpContext request, Guid callerSystemUserId, ILogger? logger)
    {
        _request = request;
        _callerSystemUserId = callerSystemUserId;
        _logger = logger;
        _traceId = request.TraceIdentifier;
    }

    /// <summary>The config key of the off switch. Absent or blank means ON; <c>true</c> is on; <c>false</c>, or any other value, is OFF.</summary>
    internal const string EnabledConfigKey = "Signals:DecisionAccessWindow:Enabled";

    /// <summary>
    /// Whether the window is on. Absent or blank: on (the default). <c>true</c>/<c>false</c> (any case): as written. Any other value
    /// (<c>0</c>, <c>off</c>, <c>no</c>, a typo) is OFF, fail safe for a cache, so a rollback that misspells the setting still rolls
    /// back; <paramref name="logger"/> then gets a Warning naming the setting and its value.
    /// </summary>
    internal static bool IsEnabled(IConfiguration? configuration, ILogger? logger = null)
    {
        var raw = configuration?[EnabledConfigKey];
        if (string.IsNullOrWhiteSpace(raw))
            return true;
        if (bool.TryParse(raw.Trim(), out var enabled))
            return enabled;

        logger?.LogWarning(
            "Setting {SettingKey} has the value {SettingValue}, which is neither true nor false; the decision access window is OFF "
            + "(every caller-access question goes to Dataverse). Set it to true or false.",
            EnabledConfigKey, raw);
        return false;
    }

    /// <summary>
    /// Opens the window for one commit on <paramref name="request"/>, whose caller is <paramref name="callerSystemUserId"/> (their
    /// own <c>WhoAmI</c>). Only <see cref="DecisionCommitService"/> calls this (ArchTest). Dispose (or <see cref="Close"/>) ends it.
    /// With <paramref name="enabled"/> <see langword="false"/> (the <see cref="EnabledConfigKey"/> off switch) it returns the
    /// already-closed window, so the commit asks Dataverse every time, as before part C. <paramref name="logger"/> receives the
    /// per-step and closing hit and miss counts at Debug.
    /// </summary>
    internal static DecisionAccessWindow Open(HttpContext request, Guid callerSystemUserId, ILogger? logger = null, bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        var window = new DecisionAccessWindow(request, callerSystemUserId, logger);
        if (!enabled || callerSystemUserId == Guid.Empty)
        {
            window._closed = true; // switched off, or no proven caller: nothing is kept, every ask goes to Dataverse
            return window;
        }

        lock (request)
        {
            var items = request.Items;
            lock (items)
                items[ItemsKey] = window;
        }

        return window;
    }

    /// <summary>
    /// The SECOND opener (create-latency design 2026-12-07, item 2): one record create on the child-records route
    /// (<c>ChildRecordEndpoints.CreateAsync</c>, ArchTest), for <paramref name="callerSystemUserId"/> (the caller's own
    /// <c>WhoAmI</c>, answered through <c>CallerWhoAmIMemo</c>). Returns <see langword="null"/> and opens nothing when the request
    /// already holds a window in any state (a decision commit's, serving or suspended: a create inside a commit never opens a
    /// second one, and never one over a suspended step), when the off switch (<see cref="EnabledConfigKey"/>, the same one) is
    /// off, or when there is no proven caller. The create pipeline closes the returned window before its one write
    /// (<c>RecordCreationRequest.AccessWindowClosedAtWrite</c>); the route disposes it as well on every return path.
    /// </summary>
    internal static DecisionAccessWindow? OpenForCreate(HttpContext request, Guid callerSystemUserId, ILogger? logger = null, bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!enabled || callerSystemUserId == Guid.Empty)
            return null;

        try
        {
            lock (request)
            {
                var items = request.Items;
                lock (items)
                {
                    if (items.TryGetValue(ItemsKey, out var held) && held is DecisionAccessWindow)
                        return null; // a commit's window (serving or suspended) is the request's; never a second one

                    var window = new DecisionAccessWindow(request, callerSystemUserId, logger);
                    items[ItemsKey] = window;
                    return window;
                }
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or NullReferenceException)
        {
            return null; // an ended request: no window, every ask goes to Dataverse
        }
    }

    /// <summary>
    /// The open window of <paramref name="request"/>; <see langword="null"/> with no request, no open commit, a closed window or a
    /// suspended step. Locks the request, then its <c>Items</c>, in the order <c>CallerWhoAmIMemo</c> does (#2851).
    /// </summary>
    internal static DecisionAccessWindow? Of(HttpContext? request)
    {
        if (request is null)
            return null;

        try
        {
            lock (request)
            {
                var items = request.Items;
                lock (items)
                {
                    return items.TryGetValue(ItemsKey, out var known) && known is DecisionAccessWindow { IsServing: true } window
                        ? window
                        : null;
                }
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or NullReferenceException)
        {
            return null; // an ended request: no window, every ask goes to Dataverse
        }
    }

    private bool IsServing => !_closed && !_suspended;

    /// <summary>
    /// The start of one executor step. A <see cref="ChildCreateExecutorBase"/> keeps the window (all its asks come before its one
    /// write); any other executor's execute runs with the window suspended.
    /// </summary>
    internal void BeginStep(IDecisionActionExecutor executor) =>
        _suspended = executor is not ChildCreateExecutorBase;

    /// <summary>The end of one executor step, whatever its outcome: the record-access answers are forgotten.</summary>
    internal void EndStep()
    {
        LogStep();
        ForgetRecordAccess();
        _suspended = false;
    }

    private void Count(Store store, bool hit)
    {
        Interlocked.Increment(ref (hit ? _stepHits : _stepMisses)[(int)store]);
        Interlocked.Increment(ref (hit ? _hits : _misses)[(int)store]);
    }

    /// <summary>One Debug line per step with the step's hit and miss counts, then the step's counts start again. Nothing for a window that was never open.</summary>
    private void LogStep()
    {
        var step = Interlocked.Increment(ref _steps);
        var counts = Take(_stepHits, _stepMisses);
        if (_closed || _logger is not { } logger || !logger.IsEnabled(LogLevel.Debug))
            return;

        logger.LogDebug(
            "Decision access window step {Step} ended (trace {TraceId}): record access hit {RecordAccessHits} miss {RecordAccessMisses}; "
            + "privilege hit {PrivilegeHits} miss {PrivilegeMisses}; catalog hit {CatalogHits} miss {CatalogMisses}",
            step, _traceId, counts[0], counts[1], counts[2], counts[3], counts[4], counts[5]);
    }

    /// <summary>One Debug line when an open window closes, with the commit's totals.</summary>
    private void LogClosed()
    {
        var counts = Take(_hits, _misses);
        if (_logger is not { } logger || !logger.IsEnabled(LogLevel.Debug))
            return;

        logger.LogDebug(
            "Decision access window closed (trace {TraceId}) after {Steps} step(s): record access hit {RecordAccessHits} miss {RecordAccessMisses}; "
            + "privilege hit {PrivilegeHits} miss {PrivilegeMisses}; catalog hit {CatalogHits} miss {CatalogMisses}",
            _traceId, Volatile.Read(ref _steps), counts[0], counts[1], counts[2], counts[3], counts[4], counts[5]);
    }

    /// <summary>The counts (hits then misses, per store) read and zeroed.</summary>
    private static long[] Take(long[] hits, long[] misses)
    {
        var counts = new long[2 * StoreCount];
        for (var i = 0; i < StoreCount; i++)
        {
            counts[2 * i] = Interlocked.Exchange(ref hits[i], 0);
            counts[(2 * i) + 1] = Interlocked.Exchange(ref misses[i], 0);
        }

        return counts;
    }

    /// <summary>Ends the window: the slot is removed (when it is still this window's) and every answer forgotten. Idempotent.</summary>
    internal void Close()
    {
        if (!_closed)
        {
            _closed = true;
            LogClosed();
            try
            {
                lock (_request)
                {
                    var items = _request.Items;
                    lock (items)
                    {
                        if (items.TryGetValue(ItemsKey, out var known) && ReferenceEquals(known, this))
                            items.Remove(ItemsKey);
                    }
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or NullReferenceException)
            {
                // an ended request: its Items are gone with it
            }
        }

        ForgetRecordAccess();
        _probePrivileges.Clear();
        _routeCommitLong.Clear();
    }

    public void Dispose() => Close();

    internal void ForgetRecordAccess()
    {
        Interlocked.Increment(ref _recordAccessGeneration);
        _probeRights.Clear();
        _routeRights.Clear();
    }

    // ── The probe's questions (DecisionExec) ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The caller's rights on one record: a kept answer, or the probe's (<see cref="CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync"/>,
    /// the same OBO, <c>WhoAmI</c> and <c>RetrievePrincipalAccess</c> path, with "unknown" kept apart from a 403). Null when unknown;
    /// only a non-null answer is kept.
    /// </summary>
    internal async Task<AccessRights?> CallerRightsAsync(
        CallerRecordAccessProbe probe, HttpContext http, string entitySet, Guid recordId, CancellationToken ct)
    {
        var caller = DecisionExec.CallerObjectId(http);
        if (caller is { } oid && IsServing && _probeRights.TryGetValue((oid, entitySet, recordId), out var known))
            return Hit(Store.RecordAccess, known);

        Count(Store.RecordAccess, hit: false);
        var answers = await probe.GetCallerRightsForRecordsOrUnknownAsync(
            TokenHelper.ExtractBearerTokenOrNull(http), [(entitySet, recordId)], ct).ConfigureAwait(false);
        var answer = answers is { Count: 1 } ? answers[0] : null;
        if (answer is { } rights && caller is { } asker && IsServing)
            _probeRights[(asker, entitySet, recordId)] = rights;
        return answer;
    }

    /// <summary>
    /// Whether the caller holds a table privilege: a kept answer, or the probe's (<see cref="CallerRecordAccessProbe.CallerPrivilegeAnswerAsync"/>).
    /// Only Held and NotHeld are kept; Faulted is asked again next time.
    /// </summary>
    internal async Task<CallerPrivilegeAnswer> CallerPrivilegeAsync(
        CallerRecordAccessProbe probe, HttpContext http, string privilege, CancellationToken ct)
    {
        var caller = DecisionExec.CallerObjectId(http);
        if (caller is { } oid && IsServing && _probePrivileges.TryGetValue((oid, privilege), out var known))
            return Hit(Store.Privilege, known);

        Count(Store.Privilege, hit: false);
        var answer = await probe.CallerPrivilegeAnswerAsync(TokenHelper.ExtractBearerTokenOrNull(http), privilege, ct).ConfigureAwait(false);
        if ((answer is CallerPrivilegeAnswer.Held or CallerPrivilegeAnswer.NotHeld) && caller is { } asker && IsServing)
            _probePrivileges[(asker, privilege)] = answer;
        return answer;
    }

    // ── The route core's client ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The route core's caller client for this commit: <paramref name="user"/> wrapped, when it is the <see cref="DataverseUserClient"/>,
    /// so its <c>RetrievePrincipalAccess</c>, privilege-set and <c>sprk_recordtype_refs</c> GETs are answered from this window;
    /// any other client is returned as it is.
    /// </summary>
    internal IDataverseUserClient CallerClient(IDataverseUserClient user) =>
        user is DataverseUserClient caller ? DecisionAccessWindowCallerClient.Over(this, caller) : user;

    /// <summary>
    /// A route-core GET through <paramref name="inner"/>: a kept answer for a path the window keeps (keyed on the window's caller
    /// systemuserid and the path), else the wire, keeping a success only; every other path passes through.
    /// </summary>
    internal async Task<DataverseUserResponse> RouteGetAsync(IDataverseUserClient inner, string relativePath, CancellationToken ct)
    {
        var store = RouteStoreOf(relativePath, out var kind);
        if (store is null)
            return await inner.GetAsync(relativePath, ct).ConfigureAwait(false);

        var key = (_callerSystemUserId, relativePath);
        if (IsServing && store.TryGetValue(key, out var known))
            return Hit(kind, Answer(known));

        Count(kind, hit: false);
        if (!IsServing)
            return await inner.GetAsync(relativePath, ct).ConfigureAwait(false); // suspended or closed: nothing kept, nothing shared

        // Single flight (create-latency design item 1): an identical read in flight is joined; a fault reaches every waiter as a
        // failure and is never kept. A record-access read started before a write or the end of a step is neither joined after it
        // nor kept (its generation is past).
        var generation = GenerationOf(kind);
        return await CallerMetadataReadMemo.ReadOnceForAllAsync(
                _routeInFlight,
                (kind, generation, key.Item1, key.Item2),
                token => inner.GetAsync(relativePath, token),
                response =>
                {
                    if (!response.IsSuccess || !IsServing || GenerationOf(kind) != generation)
                        return;

                    // A reset (ForgetRecordAccess) that lands between the check above and the store would otherwise leave this
                    // pre-reset answer behind: re-read the generation after storing and take back the entry this read stored.
                    if (Keep(store, key, response) is { } kept && GenerationOf(kind) != generation)
                        store.TryRemove(new KeyValuePair<(Guid Caller, string Path), (int StatusCode, string? RawJson)>(key, kept));
                },
                ct)
            .ConfigureAwait(false);
    }

    /// <summary>The record-access answers' generation (moved on by every <see cref="ForgetRecordAccess"/>); 0 for the commit-long stores.</summary>
    private long GenerationOf(Store kind) => kind == Store.RecordAccess ? Interlocked.Read(ref _recordAccessGeneration) : 0;

    /// <summary>The store a route-core GET path is kept in, or null when the path is not one the window keeps.</summary>
    private ConcurrentDictionary<(Guid Caller, string Path), (int StatusCode, string? RawJson)>? RouteStoreOf(string relativePath, out Store kind)
    {
        kind = default;
        if (relativePath.Contains(PrincipalAccessCall, StringComparison.Ordinal))
        {
            kind = Store.RecordAccess;
            return _routeRights;
        }

        if (relativePath.Contains(PrivilegeSetCall, StringComparison.Ordinal))
        {
            kind = Store.Privilege;
            return _routeCommitLong;
        }

        if (relativePath.TrimStart('/').StartsWith(RecordTypeCatalogRead, StringComparison.Ordinal))
        {
            kind = Store.Catalog;
            return _routeCommitLong;
        }

        return null;
    }

    private T Hit<T>(Store store, T answer)
    {
        Count(store, hit: true);
        return answer;
    }

    /// <summary>
    /// Keeps <paramref name="response"/> only when its own status is 2xx. A second, independent guard beside the caller's
    /// <c>IsSuccess</c> check: <see cref="Answer"/> replays a kept entry as a success, so a stored 400 or 403 would read back as an
    /// allow if that check were ever lost. Returns the entry stored, or null when nothing was stored.
    /// </summary>
    private static (int StatusCode, string? RawJson)? Keep(
        ConcurrentDictionary<(Guid Caller, string Path), (int StatusCode, string? RawJson)> store,
        (Guid Caller, string Path) key,
        DataverseUserResponse response)
    {
        if (response.StatusCode is < 200 or > 299)
            return null;

        (int StatusCode, string? RawJson) kept = (response.StatusCode, response.Body?.GetRawText());
        store[key] = kept;
        return kept;
    }

    private static DataverseUserResponse Answer((int StatusCode, string? RawJson) known)
    {
        if (known.RawJson is null)
            return DataverseUserResponse.Ok(known.StatusCode, body: null);

        using var document = JsonDocument.Parse(known.RawJson);
        return DataverseUserResponse.Ok(known.StatusCode, document.RootElement.Clone());
    }
}

/// <summary>
/// ISS-010 part C: the per-request view of a <see cref="DecisionAccessWindow"/> over one <see cref="DataverseUserClient"/>, built
/// only by <see cref="DecisionAccessWindow.CallerClient"/>. GETs go through the window (<see cref="DecisionAccessWindow.RouteGetAsync"/>);
/// a write passes through and forgets the record-access answers (belt and braces: the child create's caller client writes nothing
/// today). A top-level type, as <c>CallerMetadataReadMemo</c> is: an <see cref="IDataverseUserClient"/> decorator chooses no table and
/// no column, and the write-path ArchTests recognise it as the API, not a caller.
/// </summary>
internal sealed class DecisionAccessWindowCallerClient : IDataverseUserClient, ICallerClientView
{
    private readonly DecisionAccessWindow _window;
    private readonly DataverseUserClient _inner;

    // Private: the only way to a view is Over(), whose parameter is the DataverseUserClient itself, so a view over an app-only or any
    // other client cannot be built (CallerMetadataReadMemo.For shares the request's metadata store on that guarantee).
    private DecisionAccessWindowCallerClient(DecisionAccessWindow window, DataverseUserClient inner)
    {
        _window = window;
        _inner = inner;
    }

    internal static DecisionAccessWindowCallerClient Over(DecisionAccessWindow window, DataverseUserClient inner) => new(window, inner);

    IDataverseUserClient ICallerClientView.Inner => _inner;

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken) =>
        _window.RouteGetAsync(_inner, relativePath, cancellationToken);

    /// <summary>spaarke-intake-pipeline-r1 task 025: a data read with display text, the caller's own read, never a record-access question
    /// the window answers; passed straight to the real client (declared here so the interface default, a plain GET, is never used).</summary>
    public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) =>
        _inner.GetWithFormattedValuesAsync(relativePath, cancellationToken);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken)
    {
        _window.ForgetRecordAccess();
        return _inner.PostAsync(absoluteApiPath, jsonBody, cancellationToken);
    }

    public Task<DataverseUserResponse> PostAsync(
        string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken)
    {
        _window.ForgetRecordAccess();
        return _inner.PostAsync(absoluteApiPath, jsonBody, preferRepresentation, cancellationToken);
    }

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken)
    {
        _window.ForgetRecordAccess();
        return _inner.PatchAsync(relativePath, jsonBody, cancellationToken);
    }

    public Task<DataverseUserResponse> PatchAsync(
        string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
    {
        _window.ForgetRecordAccess();
        return _inner.PatchAsync(relativePath, jsonBody, expectedVersion, cancellationToken);
    }

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken)
    {
        _window.ForgetRecordAccess();
        return _inner.DeleteAsync(relativePath, cancellationToken);
    }
}
