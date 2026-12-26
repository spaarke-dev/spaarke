using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip.Engine;

/// <summary>What <see cref="IpCreatingActionWriter"/> writes: every value from the server's read of the right, never from a payload.</summary>
/// <param name="RightId">The right the Action is regarding.</param>
/// <param name="Trigger">Why it is raised; with the right, it names the Action's id.</param>
/// <param name="ActionCode">The filing type's <c>sprk_creatingactioncode</c> (a dotted catalog code).</param>
/// <param name="BaseDate">The right's <c>sprk_filingdate</c> or <c>sprk_nationalphaseentrydate</c>, as the code says.</param>
internal sealed record IpCreatingActionSpec(Guid RightId, IpCreatingTrigger Trigger, string ActionCode, DateOnly BaseDate);

/// <summary>What one write came to.</summary>
internal enum IpCreatingActionWriteOutcome
{
    /// <summary>The Action was created now.</summary>
    Created,

    /// <summary>This writer had already created this Action (a duplicate delivery, a second update): nothing written.</summary>
    AlreadyRaised,

    /// <summary>A row the application wrote, but not this Action (another right or code), holds the Action's id: left untouched, never counted, never raised.</summary>
    IdTaken,

    /// <summary>
    /// A row the application did NOT write (another creator, or created on a user's behalf) holds the Action's id: left untouched, never counted,
    /// never raised. Its own outcome so a later re-raise sweep can count and repair it (uac-r2 pass 1 F2: Core User and Office Add In User hold
    /// Create on <c>sprk_event</c> at Deep depth, so a person can create a row at the deterministic id).
    /// </summary>
    IdForeign,
}

/// <summary>The write's outcome, the Action's id, the trigger that id belongs to and a stable code (ids and codes only, ADR-015).</summary>
/// <remarks>For <see cref="IpCreatingActionWriteOutcome.AlreadyRaised"/> the id and trigger are the EXISTING Action's, which may be the other
/// trigger's than the one asked for (a right already docketed by its CREATED Action is not docketed again by a CONFIRMED one).</remarks>
internal sealed record IpCreatingActionWriteResult(IpCreatingActionWriteOutcome Outcome, Guid ActionId, string Code, IpCreatingTrigger Trigger);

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
/// access or landing column. No <c>RecordRequester</c> is named, so no creator person is stamped either.</para>
/// <para><b>App-only, never on a user's behalf (ruling 1d).</b> It creates through <see cref="IGenericEntityService"/> as the application, so
/// <c>createdonbehalfby</c> stays null. It is not a <c>RecordCreationService</c> create: that path takes no caller-chosen id
/// (<c>RecordCreationRequest.PreChosenId</c> is a <c>FreshRecordId</c>, fresh only, because its create is an upsert by id), and a new
/// <c>RecordCreationPrincipal.ForSystem()</c> caller is not allowed while #4107 is open (the link writer's precedent).</para>
/// <para><b>Owner (ruling Q1-4).</b> <see cref="IRecordOwnershipResolver"/> over <see cref="RecordOwnershipContext.ForChild"/> of the row (its
/// one parent, the right), so a Secure family's Action is the Secure owners'. Any answer that is not Owned throws
/// <see cref="RecordOwnerUnresolvedException"/>; nothing is written.</para>
/// <para><b>Idempotent (ruling Q2, option b, no schema).</b> The id is derived from (right, trigger) (<see cref="ActionIdOf"/>). Before the
/// create the row at that id is read as the application: a row this writer created (<c>createdby</c> = the BFF's identity,
/// <c>createdonbehalfby</c> null, the same right and code) is <see cref="IpCreatingActionWriteOutcome.AlreadyRaised"/>; any other row is
/// <see cref="IdForeignCode"/> (the application did not write it) or <see cref="IdTakenCode"/> (it did, for another right or code), left untouched.
/// Before the create the OTHER trigger's id is read too: a creating Action this writer already wrote for the right (CREATED or CONFIRMED) is
/// <see cref="IpCreatingActionWriteOutcome.AlreadyRaised"/> and no second one is written. A create that fails is judged the same way (a race), and with no row at the id it is rethrown.</para>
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

    /// <summary>A row the application wrote, but not this Action, holds the Action's id.</summary>
    internal const string IdTakenCode = "ip_creating_action.id_taken";

    /// <summary>A row the application did not write (another creator, or on a user's behalf) holds the Action's id; countable apart from <see cref="IdTakenCode"/>.</summary>
    internal const string IdForeignCode = "ip_creating_action.id_foreign";

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly ILogger<IpCreatingActionWriter> _logger;

    public IpCreatingActionWriter(IGenericEntityService entities, IRecordOwnershipResolver ownership, ILogger<IpCreatingActionWriter> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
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

        var id = ActionIdOf(spec.RightId, spec.Trigger);
        var me = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);

        if (await HolderAsync(id, ct).ConfigureAwait(false) is { } existing)
            return Judge(existing, spec, id, me);

        // One creating Action per right (uac-r2 pass 1 F1): when this writer already holds the OTHER trigger's Action for the right (own row,
        // by the same judgment), write nothing. The caller hands that existing Action to the engine again (idempotent there).
        var other = spec.Trigger == IpCreatingTrigger.Created ? IpCreatingTrigger.Confirmed : IpCreatingTrigger.Created;
        var otherId = ActionIdOf(spec.RightId, other);
        if (await HolderAsync(otherId, ct).ConfigureAwait(false) is { } otherHeld && IsOurs(otherHeld, spec, me))
            return new IpCreatingActionWriteResult(IpCreatingActionWriteOutcome.AlreadyRaised, otherId, AlreadyRaisedCode, other);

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
            return new IpCreatingActionWriteResult(IpCreatingActionWriteOutcome.Created, id, CreatedCode, spec.Trigger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A create never overwrites: an id that is taken fails. Judge the row at the id (a concurrent raise), as the application.
            var held = await HolderAsync(id, ct).ConfigureAwait(false);
            if (held is null)
                throw;
            return Judge(held, spec, id, me);
        }
    }

    /// <summary>Whether this writer wrote <paramref name="held"/> for <paramref name="spec"/>: created by the application's identity, not on a
    /// user's behalf, for the same right and code.</summary>
    private static bool IsOurs(Entity held, IpCreatingActionSpec spec, Guid me) =>
        IsAppWrittenActionOf(held, spec.RightId, me)
        && string.Equals(held.GetAttributeValue<string>(TypeCodeColumn), spec.ActionCode, StringComparison.Ordinal);

    /// <summary>
    /// The trust half of <see cref="IsOurs"/> without the code: <paramref name="held"/> (a row read by <see cref="ReadAtAsync"/>) was created
    /// by the application's identity <paramref name="me"/>, not on a user's behalf, and regards right <paramref name="rightId"/>. B4 engine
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
        rightId != Guid.Empty
        && (actionId == ActionIdOf(rightId, IpCreatingTrigger.Created) || actionId == ActionIdOf(rightId, IpCreatingTrigger.Confirmed));

    private static bool WrittenByApplication(Entity held, Guid me) =>
        me != Guid.Empty
        && held.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id == me
        && held.GetAttributeValue<EntityReference>(CreatedOnBehalfByColumn) is null;

    private IpCreatingActionWriteResult Judge(Entity held, IpCreatingActionSpec spec, Guid id, Guid me)
    {
        if (IsOurs(held, spec, me))
            return new IpCreatingActionWriteResult(IpCreatingActionWriteOutcome.AlreadyRaised, id, AlreadyRaisedCode, spec.Trigger);

        // Foreign = not written by the application (a person can: Core User and Office Add In User hold Create on sprk_event). Counted apart.
        var foreign = !WrittenByApplication(held, me);
        var code = foreign ? IdForeignCode : IdTakenCode;
        _logger.LogWarning("[IP-ENGINE] creating action id held by another row; left untouched | RightId: {RightId} | ActionId: {ActionId} | Code: {Code}",
            spec.RightId, id, code);
        return new IpCreatingActionWriteResult(
            foreign ? IpCreatingActionWriteOutcome.IdForeign : IpCreatingActionWriteOutcome.IdTaken, id, code, spec.Trigger);
    }

    /// <summary>
    /// The Action's id: derived from (right, trigger), so every delivery of the same raise names the same row (version 8, RFC 9562; the link
    /// writer's derivation, under its own namespace text).
    /// </summary>
    internal static Guid ActionIdOf(Guid rightId, IpCreatingTrigger trigger)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"ip-creating-action|{rightId:D}|{TriggerKey(trigger)}"));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    private static string TriggerKey(IpCreatingTrigger trigger) => trigger switch
    {
        IpCreatingTrigger.Created => "CREATED",
        IpCreatingTrigger.Confirmed => "CONFIRMED",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };

    private Task<Entity?> HolderAsync(Guid id, CancellationToken ct) => ReadAtAsync(_entities, id, ct);

    /// <summary>
    /// The row at <paramref name="id"/> (an <see cref="ActionIdOf"/> id), read as the application by its primary key only (never a query on a
    /// user-writable column): the creator, on-behalf-of, right and code columns <see cref="IsOurs"/> judges, and the row version
    /// (<see cref="VersionOf"/>) a later update is conditional on. <c>null</c> when no row is there.
    /// </summary>
    internal static async Task<Entity?> ReadAtAsync(IGenericEntityService entities, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet(CreatedByColumn, CreatedOnBehalfByColumn, RightColumn, TypeCodeColumn, VersionColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(IdColumn, ConditionOperator.Equal, id);
        return (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
    }

    /// <summary>The row version of a row <see cref="ReadAtAsync"/> read (<see cref="Entity.RowVersion"/>, else its <c>versionnumber</c>); <c>null</c> when absent.</summary>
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
    /// same transaction, conditional on <paramref name="rowVersion"/> (the version read with the trust check, uac-r2): a row changed since is a
    /// version mismatch and the whole transaction rolls back. Its one caller is <see cref="IpBaseDateChange"/> (pinned by
    /// <c>IpCreatingActionWriterGuardTests</c>); it sends nothing.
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
