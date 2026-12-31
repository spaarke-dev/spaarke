using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>What <see cref="IpCreatingActionWriter"/> writes: every value from the server's read of the right, never from a payload.</summary>
/// <param name="RightId">The right the Action is regarding.</param>
/// <param name="Trigger">Why it is raised; with the right and the code, it names the Action's id.</param>
/// <param name="ActionCode">The filing type's <c>sprk_creatingactioncode</c>: a code <see cref="IpBaseDateMap"/> gives a date.</param>
/// <param name="BaseDate">The right's <c>sprk_filingdate</c> or <c>sprk_nationalphaseentrydate</c>, as the code says.</param>
internal sealed record IpCreatingActionSpec(Guid RightId, IpCreatingTrigger Trigger, string ActionCode, DateOnly BaseDate);

/// <summary>What one write came to.</summary>
internal enum IpCreatingActionWriteOutcome
{
    /// <summary>The Action was created now.</summary>
    Created,

    /// <summary>This writer had already created this Action (a duplicate delivery, a second update): nothing written.</summary>
    AlreadyRaised,

    /// <summary>The right already has this writer's Action of another code (its filing type was changed since): nothing written, nothing raised.</summary>
    OtherCode,

    /// <summary>A person deleted the right's Action of this code (<see cref="IpDeletedActionMark"/>): never written again, nothing raised.</summary>
    DeletedEarlier,

    /// <summary>A row the application wrote for another right holds the Action's id: left untouched, never counted, never raised.</summary>
    IdTaken,

    /// <summary>
    /// A row the application did NOT write (another creator, or created on a user's behalf) holds the Action's id: left untouched, never counted,
    /// never raised. Its own outcome so a later re-raise sweep can count and repair it (uac-r2 pass 1 F2: Core User and Office Add In User hold
    /// Create on <c>sprk_event</c> at Deep depth, so a person can create a row at the deterministic id).
    /// </summary>
    IdForeign,
}

/// <summary>The write's outcome, the Action's id, the trigger that id belongs to and a stable code (ids and codes only, ADR-015).</summary>
/// <remarks>For <see cref="IpCreatingActionWriteOutcome.AlreadyRaised"/> and <see cref="IpCreatingActionWriteOutcome.OtherCode"/> the id and trigger
/// are the EXISTING Action's, which may be the other trigger's than the one asked for (a right already docketed by its CREATED Action is not
/// docketed again by a CONFIRMED one).</remarks>
internal sealed record IpCreatingActionWriteResult(IpCreatingActionWriteOutcome Outcome, Guid ActionId, string Code, IpCreatingTrigger Trigger);

/// <summary>One of the ids a creating Action of a right can have, and what it was derived from.</summary>
internal readonly record struct IpCreatingActionId(Guid Id, IpCreatingTrigger Trigger, string Code);

/// <summary>
/// Whether a person deleted the creating Action that had the id <paramref name="actionId"/>. Asked through
/// <see cref="IpCreatingActionWriter.DeletedEarlierAsync"/> only, for both triggers of a code. No such mark is stored yet, so the one source today
/// (<see cref="IpCreatingActionWriter.NoDeletedMark"/>) answers "no".
/// </summary>
internal delegate Task<bool> IpDeletedActionMark(IGenericEntityService entities, Guid actionId, CancellationToken ct);

/// <summary>
/// spaarke-ip-module-r1 task 062 (uac-r2 rulings 2026-12-15 Q1/Q2, ruling 1d of 2026-12-16): THE fixed-body, app-only writer of a right's
/// creating Action (<c>sprk_event</c>). Its only caller is <see cref="IpCreatingActionRaiser"/>, after the acting user's AppendTo check on the
/// right passed (pinned by <c>IpCreatingActionWriterGuardTests</c>).
/// </summary>
/// <remarks>
/// <para><b>Fixed body (ruling Q1).</b> Exactly <see cref="BodyColumns"/>: the type code, the base date (date only), the right
/// (<c>sprk_regardingipright</c>) and the name (the code), plus the owner the resolver answers. <c>RecordTableRules</c> asks no ADR-024 resolver
/// field of a <c>sprk_event</c>, so none is written. Never written: the origin (<c>sprk_source</c>, 5 is the engine's), the engine's writer-only
/// stamps, the engine-right lookup, <c>sprk_eventtype_ref</c>, <c>sprk_regardingevent</c>, and any assignee, owner (other than the resolver's),
/// access or landing column. No <c>RecordRequester</c> is named, so no creator person is stamped either. The family stamp is not in the body: the
/// shared after-create step (<see cref="CoreAncestorAfterWriteRestamp"/>, #4948) writes it from the right directly after the create.</para>
/// <para><b>App-only, never on a user's behalf (ruling 1d).</b> It creates through <see cref="IGenericEntityService"/> as the application, so
/// <c>createdonbehalfby</c> stays null. It is not a <c>RecordCreationService</c> create: that path takes no caller-chosen id
/// (<c>RecordCreationRequest.PreChosenId</c> is a <c>FreshRecordId</c>, fresh only, because its create is an upsert by id), and a new
/// <c>RecordCreationPrincipal.ForSystem()</c> caller is not allowed while #4107 is open (the link writer's precedent).</para>
/// <para><b>Owner (ruling Q1-4).</b> <see cref="IRecordOwnershipResolver"/> over <see cref="RecordOwnershipContext.ForChild"/> of the row (its
/// one parent, the right), so a Secure family's Action is the Secure owners'. Any answer that is not Owned throws
/// <see cref="RecordOwnerUnresolvedException"/>; nothing is written.</para>
/// <para><b>Idempotent, and at most one per right (ruling Q2, option b, no schema).</b> The id is derived from (right, trigger, code)
/// (<see cref="ActionIdOf"/>), so a right has four possible ids (<see cref="ActionIdsOf"/>: two triggers, two codes). Before the create the rows at
/// the four are read as the application, by primary key, in one query. An Action of this writer for the right (<c>createdby</c> = the BFF's
/// identity, <c>createdonbehalfby</c> null, the same right) with the same code is <see cref="IpCreatingActionWriteOutcome.AlreadyRaised"/>, whichever
/// trigger raised it; with another code it is <see cref="OtherCodeCode"/>, and nothing is written. Any other row at the Action's own id is
/// <see cref="IdForeignCode"/> (the application did not write it) or <see cref="IdTakenCode"/> (it did, for another right), left untouched; at the
/// other three ids it is skipped. A code whose Action a person deleted is never written again (<see cref="DeletedEarlierCode"/>). A create that
/// fails is judged the same way (a race), and with no row at the id it is rethrown. Two raises at once under different ids can both create: the
/// four ids are read once more after the create, and two Actions of this writer are an Error with their ids (<see cref="TwoHeldCode"/>).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordCreationService</c> (no caller-chosen id; see above),
/// <c>EngineEventCreator</c> (the engine's own Task writer: it needs a source Action and is pinned to the engine), and
/// <c>IpWizardLinkWriter</c> (the shape copied here, for links). (2) Extension: none of them writes an Action for a right with a deterministic
/// id. (3) Cost of doing nothing: no creating Action exists for a right, so the rules engine has nothing to evaluate and FR-23's raise cannot
/// happen.</para>
/// </remarks>
internal sealed class IpCreatingActionWriter
{
    // A literal: the create censuses read the table from the source text.
    internal const string Table = "sprk_event";
    internal const string IdColumn = "sprk_eventid";
    internal const string TypeCodeColumn = "sprk_eventtypecode";
    internal const string BaseDateColumn = "sprk_basedate";
    internal const string RightColumn = "sprk_regardingipright";
    internal const string NameColumn = "sprk_eventname";
    internal const string CreatedByColumn = "createdby";
    internal const string CreatedOnBehalfByColumn = "createdonbehalfby";
    internal const string VersionColumn = "versionnumber";

    /// <summary>The body this writer writes, besides the resolver's owner. Exactly these, every time.</summary>
    internal static readonly IReadOnlyList<string> BodyColumns = [TypeCodeColumn, BaseDateColumn, RightColumn, NameColumn];

    /// <summary>Created now.</summary>
    internal const string CreatedCode = "ip_creating_action.created";

    /// <summary>This writer's Action is already there.</summary>
    internal const string AlreadyRaisedCode = "ip_creating_action.already_raised";

    /// <summary>The right already has this writer's Action of another code.</summary>
    internal const string OtherCodeCode = "ip_creating_action.other_code";

    /// <summary>A person deleted the right's Action of this code.</summary>
    internal const string DeletedEarlierCode = "ip_creating_action.deleted_earlier";

    /// <summary>The right holds two creating Actions of this writer (Error, ids only).</summary>
    internal const string TwoHeldCode = "ip_creating_action.two_held";

    /// <summary>The Action was created; whether the right has a second one could not be read (Warning, ids only).</summary>
    internal const string NotCountedCode = "ip_creating_action.not_counted";

    /// <summary>A row the application wrote for another right holds the Action's id.</summary>
    internal const string IdTakenCode = "ip_creating_action.id_taken";

    /// <summary>A row the application did not write (another creator, or on a user's behalf) holds the Action's id; countable apart from <see cref="IdTakenCode"/>.</summary>
    internal const string IdForeignCode = "ip_creating_action.id_foreign";

    /// <summary>The creating Action codes that write an Action: the ones the shared map gives a base date.</summary>
    private static readonly IReadOnlyList<string> ActionCodes =
        [.. IpBaseDateMap.ColumnByActionCode.Where(c => c.Value is not null).Select(c => c.Key).Order(StringComparer.Ordinal)];

    /// <summary>No mark of a deleted Action is stored yet: "no" for every id.</summary>
    internal static IpDeletedActionMark NoDeletedMark { get; } = (_, _, _) => Task.FromResult(false);

    /// <summary>The source of the mark this writer asks; production never sets it.</summary>
    internal IpDeletedActionMark DeletedMark { get; init; } = NoDeletedMark;

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly CoreAncestorAfterWriteRestamp _restamp;
    private readonly ILogger<IpCreatingActionWriter> _logger;

    /// <param name="restamp">#4948: the shared step after the create.</param>
    public IpCreatingActionWriter(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, CoreAncestorAfterWriteRestamp restamp,
        ILogger<IpCreatingActionWriter> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _restamp = restamp ?? throw new ArgumentNullException(nameof(restamp));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Writes the creating Action <paramref name="spec"/> names, once. Throws on a fault (a read, an owner that is not Owned, a create whose id
    /// holds no row); the caller logs it and the right's write stands.
    /// </summary>
    internal async Task<IpCreatingActionWriteResult> WriteAsync(IpCreatingActionSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.RightId == Guid.Empty)
            throw new ArgumentException("The right is required.", nameof(spec));
        if (string.IsNullOrWhiteSpace(spec.ActionCode))
            throw new ArgumentException("The creating Action code is required.", nameof(spec));

        var id = ActionIdOf(spec.RightId, spec.Trigger, spec.ActionCode);
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (Judge(await ReadActionsOfAsync(_entities, spec.RightId, ct).ConfigureAwait(false), spec, id, me) is { } held)
            return held;

        if (await DeletedEarlierAsync(DeletedMark, _entities, spec.RightId, spec.ActionCode, ct).ConfigureAwait(false))
        {
            _logger.LogWarning("[IP-ENGINE] a person deleted the creating action; not written again | RightId: {RightId} | ActionId: {ActionId} | Code: {Code}",
                spec.RightId, id, DeletedEarlierCode);
            return new IpCreatingActionWriteResult(IpCreatingActionWriteOutcome.DeletedEarlier, id, DeletedEarlierCode, spec.Trigger);
        }

        var row = new Entity(Table, id)
        {
            [TypeCodeColumn] = spec.ActionCode,
            [BaseDateColumn] = spec.BaseDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            [RightColumn] = new EntityReference(IpFamilyInvariant.RightTable, spec.RightId),
            [NameColumn] = spec.ActionCode,
        };

        // Ruling Q1-4: the owner the resolver answers for the Action as a child of the right (secure-if-any). No requester: no creator person.
        var owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(row), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
            throw new RecordOwnerUnresolvedException(Table, owner);
        owner.ApplyTo(row);

        try
        {
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A create never overwrites: an id that is taken fails. Judge the rows at the right's ids (a concurrent raise), as the application.
            var now = await ReadActionsOfAsync(_entities, spec.RightId, ct).ConfigureAwait(false);
            if (now.All(h => h.Id != id) || Judge(now, spec, id, me) is not { } judged)
                throw;
            return judged;
        }

        // #4948: a row created directly runs the same after-create step; the Action takes its right's family stamp from it.
        await _restamp.RestampAfterCreateAsync(Table, id, row.Attributes.Keys.ToArray(), _logger, "[IP-ENGINE] creating action")
            .ConfigureAwait(false);
        await ReportSecondActionAsync(spec.RightId, id, me, ct).ConfigureAwait(false);
        return new IpCreatingActionWriteResult(IpCreatingActionWriteOutcome.Created, id, CreatedCode, spec.Trigger);
    }

    /// <summary>
    /// Sets the base date of the Action <paramref name="actionId"/> this writer just created for the right to <paramref name="baseDate"/>, the date the right
    /// has now, on the version the Action has now (<see cref="BaseDateUpdate"/>). <c>false</c>: the Action was changed in between and nothing was written.
    /// Its one caller is <see cref="IpCreatingActionRaiser"/>, before the engine is told. An Action that can't be used, and any other fault, throws.
    /// </summary>
    internal async Task<bool> FollowBaseDateAsync(Guid rightId, Guid actionId, DateOnly baseDate, CancellationToken ct)
    {
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        var held = (await ReadActionsOfAsync(_entities, rightId, ct).ConfigureAwait(false)).FirstOrDefault(h => h.Id == actionId);
        if (held is null || !IsAppWrittenActionOf(held, rightId, me) || VersionOf(held) is not { } version)
            throw new InvalidOperationException("The right's creating Action could not be read.");
        if (BaseDateOf(held) == baseDate)
            return true;

        try
        {
            await _entities.ExecuteTransactionAsync(
                [BaseDateUpdate(actionId, baseDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), version)], ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// After a create: two raises at once under different ids of one right both find nothing and both create. That a second Action is there is all
    /// this read proves (not which came first), so it is an Error with the ids and changes nothing. A read that faults never loses the raise.
    /// </summary>
    private async Task ReportSecondActionAsync(Guid rightId, Guid id, Guid me, CancellationToken ct)
    {
        try
        {
            var ours = (await ReadActionsOfAsync(_entities, rightId, ct).ConfigureAwait(false)).Where(h => IsAppWrittenActionOf(h, rightId, me)).ToList();
            if (ours.Count > 1)
            {
                _logger.LogError("[IP-ENGINE] the right holds more than one creating action | RightId: {RightId} | ActionIds: {ActionIds} | Code: {Code}",
                    rightId, string.Join(",", ours.Select(h => h.Id)), TwoHeldCode);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[IP-ENGINE] the creating action was created; the right's other ids could not be read | RightId: {RightId} | ActionId: {ActionId} | Code: {Code} | Fault: {Fault}",
                rightId, id, NotCountedCode, ex.GetType().Name);
        }
    }

    /// <summary>
    /// The trust check of a row at one of the right's ids, whatever its code: <paramref name="held"/> (read by <see cref="ReadActionsOfAsync"/>) was
    /// created by the application's identity <paramref name="me"/>, not on a user's behalf, and regards right <paramref name="rightId"/>. B4 engine
    /// base-date sync: <see cref="IpBaseDateChange"/> updates only such a row.
    /// </summary>
    internal static bool IsAppWrittenActionOf(Entity held, Guid rightId, Guid me) =>
        WrittenByApplication(held, me)
        && held.GetAttributeValue<EntityReference>(RightColumn)?.Id == rightId;

    /// <summary>
    /// Task 405ag (uac-r2, 2026-12-25): whether <paramref name="held"/> is one of IP's own Actions, whatever right it names now or whether it
    /// names one: its id is a version 8 id (<see cref="ActionIdOf"/>) and the application <paramref name="me"/> created it, not on a user's
    /// behalf. The type code decides nothing here. The row must carry <see cref="CreatedByColumn"/> and <see cref="CreatedOnBehalfByColumn"/>.
    /// </summary>
    internal static bool IsIpAction(Entity held, Guid me) => held.Id.Version == 8 && WrittenByApplication(held, me);

    /// <summary>Task 405ag: whether <paramref name="rightId"/> is the right the Action <paramref name="actionId"/> was made for.</summary>
    internal static bool IsActionOfRight(Guid actionId, Guid rightId) =>
        rightId != Guid.Empty && ActionIdsOf(rightId).Any(a => a.Id == actionId);

    private static bool WrittenByApplication(Entity held, Guid me) =>
        me != Guid.Empty
        && held.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id == me
        && held.GetAttributeValue<EntityReference>(CreatedOnBehalfByColumn) is null;

    /// <summary>What the rows at the right's ids say about writing <paramref name="spec"/>; <c>null</c>: nothing there speaks against it.</summary>
    private IpCreatingActionWriteResult? Judge(IReadOnlyList<Entity> held, IpCreatingActionSpec spec, Guid id, Guid me)
    {
        var ours = held.Where(h => IsAppWrittenActionOf(h, spec.RightId, me)).ToList();
        IpCreatingActionWriteResult Held(IpCreatingActionWriteOutcome outcome, Entity row, string code) =>
            new(outcome, row.Id, code, ActionIdsOf(spec.RightId).First(a => a.Id == row.Id).Trigger);

        // One creating Action per right (uac-r2 pass 1 F1): the same code, from either trigger, is this raise again. The caller hands that existing
        // Action to the engine again (idempotent there).
        var same = ours.Where(h => string.Equals(CodeOf(h), spec.ActionCode.Trim(), StringComparison.Ordinal)).ToList();
        if ((same.FirstOrDefault(h => h.Id == id) ?? same.FirstOrDefault()) is { } raised)
            return Held(IpCreatingActionWriteOutcome.AlreadyRaised, raised, AlreadyRaisedCode);

        if (ours.FirstOrDefault() is { } other)
        {
            _logger.LogWarning("[IP-ENGINE] the right has a creating action of another code; nothing written | RightId: {RightId} | ActionId: {ActionId} | Code: {Code}",
                spec.RightId, other.Id, OtherCodeCode);
            return Held(IpCreatingActionWriteOutcome.OtherCode, other, OtherCodeCode);
        }

        if (held.FirstOrDefault(h => h.Id == id) is not { } row)
            return null;

        // Foreign = not written by the application (a person can: Core User and Office Add In User hold Create on sprk_event). Counted apart.
        var foreign = !WrittenByApplication(row, me);
        var code = foreign ? IdForeignCode : IdTakenCode;
        _logger.LogWarning("[IP-ENGINE] creating action id held by another row; left untouched | RightId: {RightId} | ActionId: {ActionId} | Code: {Code}",
            spec.RightId, id, code);
        return new IpCreatingActionWriteResult(
            foreign ? IpCreatingActionWriteOutcome.IdForeign : IpCreatingActionWriteOutcome.IdTaken, id, code, spec.Trigger);
    }

    /// <summary>The Action's own code, as stored on it: trimmed, <c>null</c> when empty.</summary>
    internal static string? CodeOf(Entity held)
    {
        ArgumentNullException.ThrowIfNull(held);
        return held.GetAttributeValue<string>(TypeCodeColumn)?.Trim() is { Length: > 0 } code ? code : null;
    }

    /// <summary>The day the Action runs from, as stored on it, without a time; <c>null</c> when it has none.</summary>
    internal static DateOnly? BaseDateOf(Entity held)
    {
        ArgumentNullException.ThrowIfNull(held);
        return held.GetAttributeValue<DateTime?>(BaseDateColumn) is { } date ? DateOnly.FromDateTime(date) : null;
    }

    /// <summary>
    /// The Action's id: derived from (right, trigger, code), so every delivery of the same raise names the same row, and the Action of a corrected
    /// filing type never takes the id of the earlier one's (version 8, RFC 9562; the link writer's derivation, under its own namespace text). A code
    /// the shared map gives no date has no id: <see cref="ActionIdsOf"/> is every id there is.
    /// </summary>
    internal static Guid ActionIdOf(Guid rightId, IpCreatingTrigger trigger, string actionCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionCode);
        var code = actionCode.Trim();
        if (!ActionCodes.Contains(code, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(actionCode), "The code creates no Action.");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"ip-creating-action|{rightId:D}|{TriggerKey(trigger)}|{code}"));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>The four ids a creating Action of <paramref name="rightId"/> can have: both triggers of every code that writes an Action.</summary>
    internal static IReadOnlyList<IpCreatingActionId> ActionIdsOf(Guid rightId) =>
    [
        .. from code in ActionCodes
           from trigger in (IpCreatingTrigger[])[IpCreatingTrigger.Created, IpCreatingTrigger.Confirmed]
           select new IpCreatingActionId(ActionIdOf(rightId, trigger, code), trigger, code),
    ];

    /// <summary>Whether <paramref name="actionId"/> is one of the ids an Action of <paramref name="actionCode"/> for <paramref name="rightId"/> can have, whichever
    /// trigger raised it.</summary>
    internal static bool IsIdFor(Guid actionId, Guid rightId, string actionCode) =>
        ActionIdsOf(rightId).Any(a => a.Id == actionId && string.Equals(a.Code, actionCode, StringComparison.Ordinal));

    /// <summary>Whether a person deleted the right's Action of <paramref name="actionCode"/>, whichever trigger raised it: <paramref name="mark"/>
    /// asked for both ids. THE one question, for the write and for the answer of a filing type change.</summary>
    internal static async Task<bool> DeletedEarlierAsync(
        IpDeletedActionMark mark, IGenericEntityService entities, Guid rightId, string actionCode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mark);
        foreach (var trigger in (IpCreatingTrigger[])[IpCreatingTrigger.Created, IpCreatingTrigger.Confirmed])
        {
            if (await mark(entities, ActionIdOf(rightId, trigger, actionCode), ct).ConfigureAwait(false))
                return true;
        }

        return false;
    }

    private static string TriggerKey(IpCreatingTrigger trigger) => trigger switch
    {
        IpCreatingTrigger.Created => "CREATED",
        IpCreatingTrigger.Confirmed => "CONFIRMED",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };

    /// <summary>
    /// The rows at the right's four ids (<see cref="ActionIdsOf"/>), read as the application by primary key only, in one query (never a query on a
    /// user-writable column): the creator, on-behalf-of, right and code columns the trust check and the code comparison read, the base date
    /// (<see cref="BaseDateOf"/>), and the row version (<see cref="VersionOf"/>) a later update is conditional on. Empty when no row is there.
    /// </summary>
    internal static async Task<IReadOnlyList<Entity>> ReadActionsOfAsync(IGenericEntityService entities, Guid rightId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var query = QueryAt(ActionIdsOf(rightId));
        return [.. (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities ?? Enumerable.Empty<Entity>()];
    }

    /// <summary>The most rights <see cref="ReadActionsOfManyAsync"/> asks about in one query.</summary>
    internal const int RightsPerRead = 100;

    /// <summary><see cref="ReadActionsOfAsync"/> for many rights, one query for every <see cref="RightsPerRead"/>. No answer throws. For the administrators' list,
    /// which writes nothing, and for the follow-up (<see cref="IpFactsChangedJob"/>), which looks for an Action that still runs from a replaced date.</summary>
    internal static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Entity>>> ReadActionsOfManyAsync(
        IGenericEntityService entities, IReadOnlyCollection<Guid> rightIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(rightIds);
        var held = new Dictionary<Guid, IReadOnlyList<Entity>>();
        foreach (var batch in rightIds.Distinct().Chunk(RightsPerRead))
        {
            var ids = batch.ToDictionary(right => right, ActionIdsOf);
            var rows = (await entities.RetrieveMultipleAsync(QueryAt([.. ids.Values.SelectMany(i => i)]), ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("The Actions were not answered.")).Entities.ToDictionary(r => r.Id);
            foreach (var (right, own) in ids)
                held[right] = [.. own.Where(a => rows.ContainsKey(a.Id)).Select(a => rows[a.Id])];
        }

        return held;
    }

    private static QueryExpression QueryAt(IReadOnlyCollection<IpCreatingActionId> ids)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet(CreatedByColumn, CreatedOnBehalfByColumn, RightColumn, TypeCodeColumn, BaseDateColumn, VersionColumn),
            TopCount = ids.Count,
        };
        query.Criteria.AddCondition(IdColumn, ConditionOperator.In, [.. ids.Select(a => (object)a.Id)]);
        return query;
    }

    /// <summary>The row version of a row <see cref="ReadActionsOfAsync"/> read (<see cref="Entity.RowVersion"/>, else its <c>versionnumber</c>); <c>null</c> when absent.</summary>
    internal static string? VersionOf(Entity held)
    {
        ArgumentNullException.ThrowIfNull(held);
        if (!string.IsNullOrWhiteSpace(held.RowVersion))
            return held.RowVersion;
        return held.Attributes.TryGetValue(VersionColumn, out var value) && value is long version
            ? version.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>
    /// B4 engine base-date sync: THE one update of an existing creating Action. It sets <see cref="BaseDateColumn"/> only (never the code, the
    /// right, the name, the owner or any origin, creator or engine stamp) to <paramref name="baseDate"/>, the value written to the right in the
    /// same transaction or, for an Action created in between, just before, conditional on <paramref name="rowVersion"/> (the version read with the trust check, uac-r2): a row changed since is a
    /// version mismatch and the whole transaction rolls back. Its callers are <see cref="IpBaseDateChange"/>, the one decision whether an Action may be moved
    /// (<see cref="IpPctFilingDateCorrection.ActionToMoveAsync"/>) and, for the Action of the raise that is under way, <see cref="FollowBaseDateAsync"/> (pinned by <c>IpCreatingActionWriterGuardTests</c>); it sends nothing.
    /// </summary>
    internal static UpdateRequest BaseDateUpdate(Guid actionId, DateTime baseDate, string rowVersion)
    {
        if (actionId == Guid.Empty)
            throw new ArgumentException("The Action is required.", nameof(actionId));
        if (string.IsNullOrWhiteSpace(rowVersion))
            throw new ArgumentException("The Action's row version is required.", nameof(rowVersion));
        return new UpdateRequest
        {
            Target = new Entity(Table, actionId) { RowVersion = rowVersion, [BaseDateColumn] = baseDate },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
        };
    }
}
