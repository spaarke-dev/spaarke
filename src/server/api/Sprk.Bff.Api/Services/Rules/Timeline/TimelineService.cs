using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Timeline;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Timeline;

/// <summary>
/// The timeline of an IP right, or of a family of them (spaarke-rules-engine-r1 task 420; FR-20, FR-37, design 8.8): the right's recorded Actions
/// and Tasks, the items the rules would create (task 114's projection, computed on read and stored nowhere) and its possible next steps, in
/// one date-ordered list. Reads only: no row, run record or queue message is written, and a projected item has no id and no intent field.
/// </summary>
/// <remarks>
/// <para><b>The caller's right to see the right (ADR-003).</b> The right's facts are read AS THE CALLER (<see cref="FactCaller.ForUser"/>, the
/// task 400 / 408 seam: the fact source owns the access check). A right that is absent, or that the caller may not read, is one answer, the uniform
/// 404; nothing else is read before that answer. The recorded events are read through the caller's own Dataverse security context
/// (<see cref="ActualEventReader"/>), so an event the caller may not read is in no entry and no count. A family's members come from
/// <see cref="IFamilyMemberSource"/> as the caller; a member whose facts the caller cannot read is left out with no count (task 400
/// hand-off), and a family with no readable member is the same uniform 404.</para>
/// <para><b>Settings (task 418).</b> The horizon, the step limit and the expectations are the <c>projection</c> section of the docketing settings in
/// force (the embedded defaults before the first change). Settings that exist but cannot be used fail the route (503), they are not replaced by
/// defaults. The release is the applied release of <see cref="RuleStore.LoadCurrentAsync"/>, as the interactive path loads it.</para>
/// <para><b>Budget (NFR-02, M9: a 30-member family in 5 s at p95).</b> A family is read with one events query and one settings and release load,
/// and the members are projected one after another; a family of more than <see cref="MaxFamilyMembers"/> members is refused (422) rather than run
/// over the budget. There is no cache (the brief allows one only if M9 shows it is needed); the elapsed time of each call is logged as a number.</para>
/// <para><b>Tasks a person left out (task 408b-2).</b> When projected items are asked for, the choices of the rights' Actions are read as the application, and each left-out Task
/// is given to the projection only when <see cref="LeftOutTaskVisibility"/> says that this caller may see it; the Actions it asks about are the ones just read as the caller, so
/// that read is its answer about them. It is then no projected item but one of
/// <see cref="RightTimelineResponse.LeftOutByPerson"/>. For anybody else the timeline is the one without the choice. Choices that cannot be read refuse the call, as recorded
/// events that cannot be read do; so do more than <see cref="RunRecorder.MaxTaskChoices"/> (5,000) choice rows on the rights of one call, trusted or not. A call covers at most
/// <see cref="MaxFamilyMembers"/> rights, so that takes more than 166 Actions with a left-out Task on every one of 30 rights; the recorded events of a call are refused above the
/// same number (<see cref="ActualEventReader.MaxRows"/>), and a family has hundreds. Who left a listed Task out is named as the caller reads that person's row; a name that cannot be
/// read is absent, and the timeline is shown all the same. The projection reads no open task blocks, so it is not given what was left out of those either (<c>EvaluationContext.LeftOut</c>).</para>
/// <para><b>Logs (ADR-015, ADR-044).</b> Ids, counts, codes and exception type names only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>InteractiveRulesService</c> evaluates one Action on request and
/// writes nothing, and <c>TimelineProjector</c> is the pure projection; nothing assembles a right's recorded and projected items. (2) Extension:
/// the interactive service answers a plan for an Action, not a list for a right, and the projector has no store access by design. This service is
/// the host side the task 114 hand-off names. (3) Cost of doing nothing: no timeline (FR-20, FR-37).</para>
/// </remarks>
public sealed class TimelineService
{
    /// <summary>The most members of one family a timeline covers (NFR-02 budgets a 30-member family).</summary>
    public const int MaxFamilyMembers = 30;

    private readonly IFactResolver _facts;
    private readonly RuleStore _store;
    private readonly ActualEventReader _actual;
    private readonly DocketingSettingsStore _settings;
    private readonly IFamilyMemberSource _families;
    private readonly CorrectedCompletionActions _corrected;
    private readonly RunRecorder _runs;
    private readonly LeftOutTaskVisibility _leftOut;
    private readonly IDataverseUserClient _user;
    private readonly TimeProvider _time;
    private readonly ILogger<TimelineService> _logger;

    /// <summary>Creates the service.</summary>
    public TimelineService(
        IFactResolver facts,
        RuleStore store,
        ActualEventReader actual,
        DocketingSettingsStore settings,
        IFamilyMemberSource families,
        CorrectedCompletionActions corrected,
        RunRecorder runs,
        LeftOutTaskVisibility leftOut,
        IDataverseUserClient user,
        TimeProvider time,
        ILogger<TimelineService> logger)
    {
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _actual = actual ?? throw new ArgumentNullException(nameof(actual));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _families = families ?? throw new ArgumentNullException(nameof(families));
        _corrected = corrected ?? throw new ArgumentNullException(nameof(corrected));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _leftOut = leftOut ?? throw new ArgumentNullException(nameof(leftOut));
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The timeline of one right as the caller.</summary>
    public async Task<TimelineResult<RightTimelineResponse>> GetRightAsync(Guid rightId, bool includeProjected, ClaimsPrincipal user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        var clock = Stopwatch.StartNew();
        var now = Instant.FromDateTimeOffset(_time.GetUtcNow());

        var resolved = await ResolveAsync([rightId], null, user, now, ct).ConfigureAwait(false);
        if (resolved.Refusal is { } refusal)
        {
            return TimelineResult<RightTimelineResponse>.Refused(refusal);
        }

        if (resolved.Value!.Count == 0)
        {
            return TimelineResult<RightTimelineResponse>.Refused(TimelineRefusal.NotFound);
        }

        var built = await BuildAsync(resolved.Value, includeProjected, user, now, ct).ConfigureAwait(false);
        if (built.Refusal is { } buildRefusal)
        {
            return TimelineResult<RightTimelineResponse>.Refused(buildRefusal);
        }

        var member = built.Value!.Members[0];
        _logger.LogInformation("[RULES-TIMELINE] right {RightId}: {Entries} entr(ies), projected={IncludeProjected}, {ElapsedMs} ms", rightId, member.Entries.Count, includeProjected, clock.ElapsedMilliseconds);
        return TimelineResult<RightTimelineResponse>.Ok(new RightTimelineResponse(
            rightId, built.Value.AsOfText, includeProjected, member.Entries, member.Suppressed, member.View, TimelineDiagnostic.For(includeProjected, built.Value.NextDatesNotChecked))
        {
            LeftOutByPerson = member.LeftOut,
        });
    }

    /// <summary>The timeline of a family as the caller: its members' timelines merged in date order.</summary>
    public async Task<TimelineResult<FamilyTimelineResponse>> GetFamilyAsync(Guid familyId, bool includeProjected, ClaimsPrincipal user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        var clock = Stopwatch.StartNew();
        var now = Instant.FromDateTimeOffset(_time.GetUtcNow());

        var listed = await _families.ListMembersAsync(familyId, FactCaller.ForUser(user), ct).ConfigureAwait(false);
        switch (listed.Status)
        {
            case FamilyMembersStatus.NotFound:
                return TimelineResult<FamilyTimelineResponse>.Refused(TimelineRefusal.NotFound);
            case FamilyMembersStatus.Unavailable:
                return TimelineResult<FamilyTimelineResponse>.Refused(new TimelineRefusal(
                    StatusCodes.Status503ServiceUnavailable, TimelineCodes.FamilyUnavailable, "Family timelines are not available in this environment."));
        }

        var rights = listed.RightIds.Where(id => id != Guid.Empty).Distinct().Order().ToList();
        if (rights.Count > MaxFamilyMembers)
        {
            _logger.LogWarning("[RULES-TIMELINE] family {FamilyId}: {Members} members, over the {Max} a timeline covers", familyId, rights.Count, MaxFamilyMembers);
            return TimelineResult<FamilyTimelineResponse>.Refused(new TimelineRefusal(
                StatusCodes.Status422UnprocessableEntity, TimelineCodes.FamilyTooLarge, "The family has more members than one timeline covers."));
        }

        var resolved = await ResolveAsync(rights, familyId, user, now, ct).ConfigureAwait(false);
        if (resolved.Refusal is { } refusal)
        {
            return TimelineResult<FamilyTimelineResponse>.Refused(refusal);
        }

        if (resolved.Value!.Count == 0)
        {
            // A family with no member the caller can read is the uniform answer: nothing tells it from a family that does not exist.
            return TimelineResult<FamilyTimelineResponse>.Refused(TimelineRefusal.NotFound);
        }

        var built = await BuildAsync(resolved.Value, includeProjected, user, now, ct).ConfigureAwait(false);
        if (built.Refusal is { } buildRefusal)
        {
            return TimelineResult<FamilyTimelineResponse>.Refused(buildRefusal);
        }

        var members = built.Value!.Members;
        var entries = FamilyTimelineMerger.Merge(members.Select(m => m.Entries));
        _logger.LogInformation("[RULES-TIMELINE] family {FamilyId}: {Members} member(s) read, {Entries} entr(ies), projected={IncludeProjected}, {ElapsedMs} ms",
            familyId, members.Count, entries.Count, includeProjected, clock.ElapsedMilliseconds);
        return TimelineResult<FamilyTimelineResponse>.Ok(new FamilyTimelineResponse(
            familyId, built.Value.AsOfText, includeProjected,
            members.Select(m => new FamilyTimelineMember(m.RightId, m.Suppressed, m.View) { LeftOutByPerson = m.LeftOut }).ToList(), entries, TimelineDiagnostic.For(includeProjected, built.Value.NextDatesNotChecked)));
    }

    private sealed record ResolvedRight(Guid RightId, Spaarke.Rules.Evaluation.FactSnapshot Facts);

    private sealed record MemberTimeline(Guid RightId, IReadOnlyList<TimelineEntry> Entries, int Suppressed, TimelineProjectionView? View, IReadOnlyList<TimelineLeftOutTask>? LeftOut = null);

    private sealed record Built(string AsOfText, IReadOnlyList<MemberTimeline> Members, bool NextDatesNotChecked);

    /// <summary>
    /// Step one: each right's facts, as the caller. A right that is not found (absent, or not readable by the caller) is left out with no count and no
    /// log of which; a source that cannot be read by this build, and a family that cannot be read now, refuse the whole call.
    /// </summary>
    private async Task<(IReadOnlyList<ResolvedRight>? Value, TimelineRefusal? Refusal)> ResolveAsync(
        IReadOnlyList<Guid> rights, Guid? familyId, ClaimsPrincipal user, Instant now, CancellationToken ct)
    {
        var resolved = new List<ResolvedRight>(rights.Count);
        foreach (var rightId in rights)
        {
            FactResolution facts;
            try
            {
                facts = await _facts.ResolveAsync(new FactRequest
                {
                    RightId = rightId,
                    AsOf = now,
                    Caller = FactCaller.ForUser(user),
                    FamilyId = familyId,
                }, ct).ConfigureAwait(false);
            }
            catch (FactContractVersionException)
            {
                return (null, new TimelineRefusal(StatusCodes.Status503ServiceUnavailable, TimelineCodes.FactsContractVersion, "The fact source cannot be read by this build."));
            }
            catch (IpFamilyUnreadException)
            {
                // Only for a caller who may read the right and its family; for anyone else the right is not found, and left out.
                return (null, new TimelineRefusal(StatusCodes.Status503ServiceUnavailable, TimelineCodes.FamilyUnreadable, "A right's family cannot be read now. Try again."));
            }

            if (facts.Snapshot is { } snapshot)
            {
                resolved.Add(new ResolvedRight(rightId, snapshot.Facts));
            }
        }

        return (resolved, null);
    }

    /// <summary>Steps two to four: the recorded events, then (when asked) the release, the settings and the projection of each right.</summary>
    private async Task<(Built? Value, TimelineRefusal? Refusal)> BuildAsync(
        IReadOnlyList<ResolvedRight> rights, bool includeProjected, ClaimsPrincipal user, Instant now, CancellationToken ct)
    {
        var read = await _actual.ReadAsync(rights.Select(r => r.RightId).ToList(), ct).ConfigureAwait(false);
        if (read.Outcome != ActualEventsOutcome.Ok)
        {
            return (null, ActualRefusal(read.Outcome));
        }

        // The rights were read as the caller (step one), so what IP recorded about their periods may be asked. A fault of that read marks the Actions; the rest
        // of the timeline is still shown.
        var corrections = await CorrectionsOfAsync(read.Events, ct).ConfigureAwait(false);

        ReleaseBundleContent? content = null;
        ProjectionSettings? settings = null;
        string? releaseKeyForLog = null;
        IReadOnlyList<StoredTaskChoice> choices = [];
        if (includeProjected)
        {
            if (await ChoicesForAsync(read, user, ct).ConfigureAwait(false) is not { } shown)
            {
                return (null, ActualRefusal(ActualEventsOutcome.Unavailable));
            }

            choices = shown;
            var load = await _store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
            if (load.State != RuleStoreLoadState.Loaded || load.Index is not { } index)
            {
                return (null, new TimelineRefusal(StatusCodes.Status503ServiceUnavailable, TimelineCodes.ReleaseUnavailable, "No rules release is available."));
            }

            content = index.Content;
            releaseKeyForLog = index.Key.ContentHash;

            var current = await _settings.ReadCurrentAsync(ct).ConfigureAwait(false);
            var body = current.State switch
            {
                CurrentSettingsState.NotSeeded => DocketingSettingsValidator.DefaultSettingsText,
                CurrentSettingsState.Found => current.Version!.Body,
                _ => null,
            };
            settings = ProjectionSettingsReader.Read(body);
            if (settings is null)
            {
                _logger.LogWarning("[RULES-TIMELINE] the docketing settings have no usable projection section ({State})", current.State);
                return (null, SettingsRefusal());
            }
        }

        var asOf = now.InUtc().Date;
        var byRight = read.Events.GroupBy(e => e.RightId).ToDictionary(g => g.Key, g => (IReadOnlyList<ActualEvent>)g.ToList());
        var members = new List<MemberTimeline>(rights.Count);
        foreach (var right in rights)
        {
            var actual = byRight.TryGetValue(right.RightId, out var events) ? events : [];
            if (!includeProjected)
            {
                members.Add(new MemberTimeline(right.RightId, TimelineMerger.Merge(right.RightId, actual, null, [], out _, corrections), 0, null));
                continue;
            }

            TimelineProjection projection;
            try
            {
                projection = TimelineProjector.Project(new ProjectionContext
                {
                    Facts = right.Facts,
                    Rules = content!.Rules,
                    Calendars = content.Calendars,
                    Parameters = content.Parameters,
                    Catalog = content.Catalog,
                    Settings = new EvaluationSettings { EngineVersion = EvaluateActionJobHandler.EngineVersion, Release = content.ReleaseId },
                    AsOf = asOf,
                    CalendarKnownAt = now,
                    OpenBlocks = OpenBlocksOf(actual),
                    RecordedActions = RecordedActionsOf(actual.Where(e => !corrections.ContainsKey(e.EventId)).ToList()),
                    TaskChoices = choices.Where(c => c.RightId == right.RightId).Select(c => c.ToChoice()).ToList(),
                    RightId = right.RightId.ToString("D", CultureInfo.InvariantCulture),
                }, settings!);
            }
            catch (ArgumentException ex)
            {
                // The settings the projector refuses (a horizon past the calendar, a limit out of range, a repeated expectation): the host's to fix.
                _logger.LogWarning("[RULES-TIMELINE] right {RightId}: the projection refused the settings ({ExceptionType}, release {Release})", right.RightId, ex.GetType().Name, releaseKeyForLog);
                return (null, SettingsRefusal());
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError("[RULES-TIMELINE] right {RightId}: the projection faulted ({ExceptionType}, release {Release})", right.RightId, ex.GetType().Name, releaseKeyForLog);
                return (null, new TimelineRefusal(StatusCodes.Status500InternalServerError, TimelineCodes.EngineFault, "The timeline could not be computed."));
            }

            TimelineProjectionView view;
            IReadOnlyList<JsonElement> items;
            try
            {
                (view, items) = ViewOf(projection);
            }
            catch (Exception ex) when (ex is JsonException or Spaarke.Rules.Canonical.CanonicalJsonException)
            {
                _logger.LogError("[RULES-TIMELINE] right {RightId}: the projection could not be serialized ({ExceptionType})", right.RightId, ex.GetType().Name);
                return (null, new TimelineRefusal(StatusCodes.Status500InternalServerError, TimelineCodes.EngineFault, "The timeline could not be computed."));
            }

            var entries = TimelineMerger.Merge(right.RightId, actual, projection, items, out var suppressed, corrections);
            members.Add(new MemberTimeline(right.RightId, entries, suppressed, view, TimelineMerger.LeftOut(actual, projection, choices)));
        }

        var nextDatesNotChecked = corrections.Values.Any(c => c != TimelineDiagnostic.ActionCorrected);
        return (new Built(LocalDatePattern.Iso.Format(asOf), await WithNamesAsync(members, ct).ConfigureAwait(false), nextDatesNotChecked), null);
    }

    /// <summary>
    /// Task 408b-2: <paramref name="members"/> with the name of each person who left out a listed Task, all read in one request as the caller. A name that is not in the answer, and
    /// every name when the read failed, stays absent.
    /// </summary>
    private async Task<IReadOnlyList<MemberTimeline>> WithNamesAsync(IReadOnlyList<MemberTimeline> members, CancellationToken ct)
    {
        var people = members.SelectMany(m => m.LeftOut ?? []).Select(l => l.LeftOutBy).Distinct().ToList();
        if (people.Count == 0)
        {
            return members;
        }

        var names = new Dictionary<Guid, string>();
        try
        {
            var response = await _user.GetAsync($"systemusers?$select=systemuserid,fullname&$filter={SignalReadService.InFilter("systemuserid", people)}", ct).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                _logger.LogWarning("[RULES-TIMELINE] the names of {Count} person(s) could not be read ({Code}); shown without", people.Count, response.ErrorCode);
                return members;
            }

            foreach (var row in response.Body!.Value.GetProperty("value").EnumerateArray())
            {
                if (row.TryGetProperty("systemuserid", out var id) && id.TryGetGuid(out var person) && row.TryGetProperty("fullname", out var name)
                    && name.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
                {
                    names[person] = text.Trim();
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-TIMELINE] the names of {Count} person(s) could not be read ({ExceptionType}); shown without", people.Count, ex.GetType().Name);
            return members;
        }

        return members.Select(m => m with { LeftOut = m.LeftOut?.Select(l => l with { LeftOutByName = names.GetValueOrDefault(l.LeftOutBy) }).ToList() }).ToList();
    }

    /// <summary>
    /// Task 408b-2: the choices made for the Actions among the events of <paramref name="read"/>, with only the Tasks this caller may see were left out; null when they could not be read.
    /// </summary>
    private async Task<IReadOnlyList<StoredTaskChoice>?> ChoicesForAsync(ActualEventsResult read, ClaimsPrincipal user, CancellationToken ct)
    {
        var actions = read.Events.Where(e => e.Kind == ActualEventKind.Action).Select(e => (e.EventId, e.RightId)).ToHashSet();
        if (actions.Count == 0)
        {
            return [];
        }

        TaskChoicesOfRights? found;
        try
        {
            found = await _runs.FindTaskChoicesAsync(actions.Select(a => a.RightId).Distinct().ToList(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-TIMELINE] the Tasks left out could not be read ({ExceptionType}); nothing returned", ex.GetType().Name);
            return null;
        }

        if (found is null)
        {
            _logger.LogWarning("[RULES-TIMELINE] the Tasks left out are more than one read covers; nothing returned");
            return null;
        }

        _leftOut.ShownTo(user, read);
        var shown = new List<StoredTaskChoice>();
        foreach (var choice in found.Choices.Where(c => actions.Contains((c.ActionId, c.RightId))))
        {
            var tasks = new List<RunLeftOutTask>();
            foreach (var task in choice.Choice.Tasks)
            {
                if (await _leftOut.MayShowAsync(user, choice.ActionId, task.RightId, ct).ConfigureAwait(false))
                {
                    tasks.Add(task);
                }
            }

            if (tasks.Count > 0)
            {
                shown.Add(choice with { Choice = choice.Choice with { Tasks = tasks } });
            }
        }

        return shown;
    }

    /// <summary>
    /// Task 405ad (rules 21 and 22b): the Actions whose outcome was corrected afterwards, and those where that could not be checked, each with the text its
    /// entry shows. The projection starts from none of them.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, TimelineDiagnostic>> CorrectionsOfAsync(IReadOnlyList<ActualEvent> events, CancellationToken ct)
    {
        var judged = await _corrected.JudgeAsync(
            events.Where(e => e is { EngineStamped: true, Kind: ActualEventKind.Action })
                .Select(e => new RecordedAction(e.EventId, e.RightId, e.TypeCode, e.IntentKey, e.RuleKey, e.RuleVersion, e.ReleaseId)).ToList(), ct).ConfigureAwait(false);
        return judged.Where(j => j.Value.State != ActionCorrectionState.NotCorrected).ToDictionary(j => j.Key, j => j.Value.State switch
        {
            ActionCorrectionState.Corrected => TimelineDiagnostic.ActionCorrected,
            ActionCorrectionState.NotRead => TimelineDiagnostic.CorrectionNotRead,
            _ => TimelineDiagnostic.CorrectionNotKnown,
        });
    }

    /// <summary>
    /// The projection as <see cref="TimelineJson"/> wrote it (canonical, RFC 8785): the projected items one by one, and the rest as the view. Nothing
    /// is re-serialized with other options, so the bytes a consumer reads are the bytes the core wrote.
    /// </summary>
    internal static (TimelineProjectionView View, IReadOnlyList<JsonElement> Items) ViewOf(TimelineProjection projection)
    {
        using var document = JsonDocument.Parse(TimelineJson.Canonical(projection));
        var root = document.RootElement;
        var items = root.GetProperty("items").EnumerateArray().Select(i => i.Clone()).ToList();
        var view = new TimelineProjectionView(
            projection.SchemaVersion,
            LocalDatePattern.Iso.Format(projection.AsOf),
            LocalDatePattern.Iso.Format(projection.HorizonEnd),
            projection.MaxSteps,
            projection.StepsTaken,
            projection.StepLimitReached,
            projection.Release,
            projection.EngineVersion,
            projection.CalendarVersions,
            root.GetProperty("nextSteps").Clone(),
            root.GetProperty("diagnostics").Clone());
        return (view, items);
    }

    /// <summary>
    /// The blocks that are open on the docket: those with at least one recorded engine Task whose status is not completed, closed, cancelled or
    /// transferred. The projection reads no status (design 8.8); this host decides which blocks are open. A block's base date is its creating
    /// Action's, when that Action is among the right's events. The grouping is <see cref="OpenBlockGrouping.Group"/> (task 411c R3 S3: one rule
    /// for the timeline and the engine's open-block reader).
    /// </summary>
    /// <remarks>
    /// <para><b>The version a block is grouped by is the one that created the row (#4360).</b> Recalculation re-stamps <c>sprk_ruleversion</c> on
    /// the Tasks it moves and never their block id or intent key, so a block with some Tasks re-stamped would otherwise group as two. As the engine's
    /// open-block reader does (<c>EngineOpenBlockReader</c>), the version is read from the row's intent key by
    /// <see cref="EngineTaskRow.CreatingVersionOf(string?, Guid, string?, int, string?)"/>, walking back from the stamped version.</para>
    /// <para><b>Where the engine reader and this differ.</b> The engine reader leaves out a row whose creating version cannot be derived (its
    /// intent key is missing or is not the key of its Action, rule key and member key), because it fails toward alerting. Here such a row keeps its
    /// stamped version and stays in its block (as before this change): the timeline shows what the caller can read, and dropping a member the
    /// caller can see could close its block in the view. The caller's read carries the intent key (<see cref="ActualEvent.IntentKey"/>); it is
    /// not part of any response.</para>
    /// </remarks>
    internal static IReadOnlyList<OpenBlock> OpenBlocksOf(IReadOnlyList<ActualEvent> actual)
    {
        var byId = actual.ToDictionary(e => e.EventId);
        return OpenBlockGrouping.Group(actual.Select(BlockRowOf).OfType<OpenBlockRow>(), id => byId.GetValueOrDefault(id)?.BaseDate);
    }

    /// <summary>The block member <paramref name="e"/> is (<see cref="OpenBlocksOf"/> remarks), or null when it is none.</summary>
    internal static OpenBlockRow? BlockRowOf(ActualEvent e) =>
        e is { EngineStamped: true, Kind: ActualEventKind.Task, BlockId: not null, RuleKey: not null, RuleVersion: not null, MemberKey: not null }
            ? new OpenBlockRow(e.EventId, e.BlockId, e.RuleKey, CreatingVersionOf(e), e.MemberKey, e.StatusCode, e.DueDate, e.CompletedDate, e.SourceActionId)
            : null;

    /// <summary>The version that created the Task (<see cref="OpenBlocksOf"/> remarks): from its intent key, else the stamped version.</summary>
    private static int CreatingVersionOf(ActualEvent e) =>
        e.SourceActionId is { } source ? EngineTaskRow.CreatingVersionOf(e.IntentKey, source, e.RuleKey, e.RuleVersion!.Value, e.MemberKey) ?? e.RuleVersion.Value : e.RuleVersion!.Value;

    /// <summary>The recorded Actions (with a type code and a base date), in id order; the projection reads only those that start a cycle.</summary>
    internal static IReadOnlyList<EvaluationAction> RecordedActionsOf(IReadOnlyList<ActualEvent> actual) =>
        actual
            .Where(e => e is { Kind: ActualEventKind.Action, TypeCode: not null, BaseDate: not null })
            .OrderBy(e => e.EventId)
            .Select(e => new EvaluationAction { ActionId = e.EventId.ToString("D", CultureInfo.InvariantCulture), TypeCode = e.TypeCode!, BaseDate = e.BaseDate!.Value })
            .ToList();

    private static TimelineRefusal SettingsRefusal() =>
        new(StatusCodes.Status503ServiceUnavailable, TimelineCodes.SettingsUnavailable, "The docketing settings cannot be used now.");

    private static TimelineRefusal ActualRefusal(ActualEventsOutcome outcome) => outcome switch
    {
        ActualEventsOutcome.UserContextRequired => new(StatusCodes.Status403Forbidden, TimelineCodes.UserContextRequired, "The timeline is read as the signed-in user; this caller has no user context."),
        ActualEventsOutcome.Forbidden => new(StatusCodes.Status403Forbidden, TimelineCodes.EventsForbidden, "The caller may not read events."),
        ActualEventsOutcome.TooLarge => new(StatusCodes.Status422UnprocessableEntity, TimelineCodes.ActualTooLarge, "More events are readable than one timeline covers."),
        _ => new(StatusCodes.Status503ServiceUnavailable, TimelineCodes.ActualUnavailable, "The recorded Actions and Tasks cannot be read now. Try again."),
    };
}
