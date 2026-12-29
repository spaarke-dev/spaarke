using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Communication.Models;
using RecordOwnerResolution = Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution;
using RecordReparent = Sprk.Bff.Api.Services.Dataverse.RecordReparent;
using UnfiledOwnership = Sprk.Bff.Api.Services.Dataverse.UnfiledOwnership;

namespace Sprk.Bff.Api.Services.Communication.Access;

/// <summary>
/// field-mapping-server-write-path-r1 task 054 piece 3a: the ONE step that runs after a message joins a thread, on every join path
/// (the send with no thread id, the respond and routed sends, and the inbound capture). It grants the message to the thread's
/// audience, then, for a Direct message filed under no record, assigns the message and its content rows to the configured Direct
/// message owner team (<see cref="DirectMessageOwnerTeam"/>). It also says why a Message filed under no record cannot be sent
/// (<see cref="CheckBeforeSendAsync"/>), and moves one the share job finds still owned by an application user
/// (<see cref="MoveSharedMessageAsync"/>).
/// </summary>
/// <remarks>
/// <para><b>A sent Message is not moved.</b> A Message sent under no record is owned by the Direct message owner team from its create
/// (<see cref="UnfiledOwnership.DirectMessageTeam"/>, answered by the record ownership resolver). For it the step grants at the join
/// (the stamped pair, or without one the thread's participants, <see cref="IDirectThreadAccessService.GrantMessageAccessAsync"/>),
/// then moves only the content rows still owned by the identity that created the message, and grants again. The owner move below is
/// for the messages that are created with another owner: a capture, an unfile, and what the share job finds.</para>
/// <para><b>When.</b> Step 1 runs at the join (<see cref="GrantAtJoinAsync"/>). Steps 2 to 8 (<see cref="OwnDirectAfterContentAsync"/>)
/// run once the path has written the message's content rows (the inbound capture: after the participant index and the enrichment;
/// the Message send: after the participant index and before the enrichment, so its sender check runs before anything it cannot
/// undo, #4211), so those rows move with the message and the second grant covers them. A content row created later is owned
/// by the record ownership resolver's Direct rule, never by a business unit's default team; the send grants again after its
/// enrichment.</para>
/// <para><b>Order.</b> (1) The grant (<see cref="IDirectThreadAccessService.GrantMessageAccessAsync"/>) while the message is still
/// owned by its creator, so its participants read it whatever happens next. (2) Only a <see cref="ThreadGrantAudience.DirectParticipants"/>
/// join goes on. (3) The lookup: <see cref="DirectMessageOwnerTeamRefusal.NotConfigured"/> stops here with nothing written and nothing
/// refused. (4) The message, read whole: it must be a Message, owned by a user, filed under nothing (no ownership parent and no typed
/// regarding lookup), filed into the joined thread, and carry exactly two distinct non-empty systemusers in <c>sprk_sentby</c> and
/// <c>sprk_directrecipient</c> (<see cref="DirectMessageParticipantShares.ParticipantsOf"/>); otherwise it keeps its owner. Its thread,
/// read by type and default flag, must be typed Direct and not the per-user master thread (<see cref="WhyThreadIsNotDirect"/>, task 198's
/// narrowing); a thread read fault keeps the owner, with an Error. (5) A lookup
/// that is not resolved (any other refusal, including <see cref="DirectMessageOwnerTeamRefusal.PartiallyConfigured"/>, or a fault)
/// keeps the owner, with an Error. There is no default-team fallback, and the message is never dropped. (6) The owner write, conditional
/// on the version read in (4), evicted and read back. (7) Each content row (<see cref="RestrictedFilingShareBar.ContentRows"/>) that
/// had the message's previous owner and is not itself filed under a record follows it, in its own conditional write; a row that is
/// filed under a record, refused or faults stays where it is. On an unfile (#3880, uac-r2 F1) a filed row follows too when it is the
/// unfiled Message's own attachment still holding only records the message was filed to before the unfile
/// (<see cref="FollowsTheMessagesFiling"/>): a mirror not yet finished may leave it holding the record the message just left.
/// (8) The grant again: the message is now Direct-team owned, so the grant takes its participant branch (uac-r2 task 198) and its
/// gate Decision Records follow the message to the Direct team as <see cref="Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing"/>
/// defines it (D-215). No owner is ever rolled back.</para>
/// <para><b>Owner writes.</b> Every owner write of this class is <see cref="WriteDirectTeamOwnerAsync"/>: an owner-only update with
/// a typed team reference, conditional on the row version. The architecture test <c>DirectMessageOwnerStepGuardTests</c> holds it
/// as the only member that may assign an existing communication to the Direct team; a new Message row takes that owner in its
/// create, from the record ownership resolver's answer.</para>
/// </remarks>
public sealed class DirectMessageOwnerStep
{
    /// <summary>Error: the message is eligible for the Direct team but the lookup did not resolve; it keeps its owner.</summary>
    internal const string OwnerNotSetEventCode = "direct_message.owner_team_not_set";

    /// <summary>Error: the message's owner write was refused, faulted or did not read back; it keeps its owner.</summary>
    internal const string MessageNotMovedEventCode = "direct_message.owner_write_not_confirmed";

    /// <summary>Error: a content row of a message moved to the Direct team (or, uac-r2 197a, to its creator's team) did not move
    /// with it.</summary>
    internal const string ContentRowNotMovedEventCode = "direct_message.content_row_not_moved";

    /// <summary>Warning: a send of a Message filed under no record was refused before anything was sent.</summary>
    internal const string SendRefusedEventCode = "direct_message.send_refused";

    /// <summary>Warning: piece 3b, an unfile of a Direct message was refused before anything was written, because the Direct
    /// message owner team could not be confirmed.</summary>
    internal const string UnfileRefusedEventCode = "direct_message.unfile_refused";

    internal static readonly EventId OwnerNotSetEvent = new(5414, OwnerNotSetEventCode);
    internal static readonly EventId MessageNotMovedEvent = new(5415, MessageNotMovedEventCode);
    internal static readonly EventId ContentRowNotMovedEvent = new(5416, ContentRowNotMovedEventCode);
    internal static readonly EventId SendRefusedEvent = new(5417, SendRefusedEventCode);
    internal static readonly EventId UnfileRefusedEvent = new(5419, UnfileRefusedEventCode);

    private const string CommunicationTable = "sprk_communication";
    private const string ThreadLookup = "sprk_communicationthread";
    private const string TypeColumn = "sprk_communicationtype";
    private const string OwnerColumn = "ownerid";
    private const string OwningTeamColumn = "owningteam";
    private const string CreatedByColumn = "createdby";
    private const string OwningBusinessUnitColumn = "owningbusinessunit";
    private const string VersionColumn = "versionnumber";
    private const string DocumentTable = "sprk_document";
    private const string SourceTypeColumn = "sprk_sourcetype";
    private const string EvictionReason = "direct-message-owner-step";

    /// <summary>The Read bit of a share row's <c>accessrightsmask</c>.</summary>
    private const int ReadAccessMask = 1;

    /// <summary>
    /// The version a row was read at: the <c>versionnumber</c> attribute when the read carries it, else <see cref="Entity.RowVersion"/>,
    /// where the Dataverse ServiceClient returns it on a <c>ColumnSet(true)</c> read (#2919). <c>null</c> when neither is there, which
    /// keeps the row's owner. The same reading as <c>RecordCreationService.Repair</c> and <c>RecordOwnershipResolver</c>.
    /// </summary>
    internal static long? VersionOf(Entity row) =>
        row.GetAttributeValue<long?>(VersionColumn)
        ?? (long.TryParse(row.RowVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var version)
            ? version
            : null);

    private readonly IDirectThreadAccessService _access;
    private readonly IGenericEntityService _dataverse;
    private readonly DirectMessageOwnerTeam _lookup;
    private readonly IMembershipCacheInvalidator? _cacheInvalidator;

    /// <summary>The strict share read <see cref="MoveSharedMessageAsync"/> finds a message's readers with; without it that move is not
    /// made.</summary>
    private readonly IDataverseRecordShareService? _recordShares;
    private readonly ILogger<DirectMessageOwnerStep> _logger;

    /// <summary>Names the Secure Record business unit (<c>SecureRecord:BusinessUnitName</c>) for the check an unfile makes on the owner
    /// it reads back (<see cref="WhyOwnerLeftSecureSinceDecidedAsync"/>). Without it that check cannot be made, so such an unfile is refused.</summary>
    private readonly IConfiguration? _configuration;

    public DirectMessageOwnerStep(
        IDirectThreadAccessService access,
        IGenericEntityService dataverse,
        DirectMessageOwnerTeam lookup,
        ILogger<DirectMessageOwnerStep> logger,
        IMembershipCacheInvalidator? cacheInvalidator = null,
        IDataverseRecordShareService? recordShares = null,
        IConfiguration? configuration = null)
    {
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _cacheInvalidator = cacheInvalidator;
        _recordShares = recordShares;
        _configuration = configuration;
    }

    /// <summary>
    /// Grants <paramref name="communicationId"/> to the audience its join fixed, then (Direct joins only) assigns it and its content
    /// rows to the Direct message owner team: <see cref="GrantAtJoinAsync"/> then <see cref="OwnDirectAfterContentAsync"/>, for a
    /// join with no content rows still to write. Never throws for a Dataverse fault; cancellation of <paramref name="ct"/> propagates.
    /// </summary>
    public async Task GrantThenOwnDirectAsync(Guid communicationId, ThreadAssignment assignment, CancellationToken ct)
    {
        if (await GrantAtJoinAsync(communicationId, assignment, ct).ConfigureAwait(false) is { } join)
            await OwnDirectAfterContentAsync(join, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Step 1 of the class remarks, at the join: grants <paramref name="communicationId"/> to the audience its join fixed, while it is
    /// still owned by its creator. Returns the join a <see cref="ThreadGrantAudience.DirectParticipants"/> join hands to
    /// <see cref="OwnDirectAfterContentAsync"/> once the path has written the message's content rows; <c>null</c> for any other join.
    /// The readers of a message with no pair are decided by this grant, once, and go with the returned join to the later grants of the
    /// same send (<see cref="ThreadAssignment.JoinReaders"/>).
    /// Never throws for a Dataverse fault; cancellation of <paramref name="ct"/> propagates.
    /// </summary>
    public async Task<DirectOwnerJoin?> GrantAtJoinAsync(Guid communicationId, ThreadAssignment assignment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        assignment = assignment.AtJoin();

        // The grant is best-effort and logs its own outcome; it may have been skipped or failed, so this says only that it ran.
        await _access.GrantMessageAccessAsync(communicationId, assignment, ct).ConfigureAwait(false);
        _logger.LogDebug(
            "Message {CommunicationId}: grant attempted for its thread's {Audience} audience (ThreadId={ThreadId}).",
            communicationId, assignment.Audience, assignment.ThreadId);

        return assignment.Audience == ThreadGrantAudience.DirectParticipants ? new DirectOwnerJoin(communicationId, assignment) : null;
    }

    /// <summary>
    /// Steps 2 to 8 of the class remarks, the one entry to the owner write: a join whose grant ran (<see cref="GrantAtJoinAsync"/>
    /// is the only maker of <paramref name="join"/>). A path calls it after it has written the message's content rows (the
    /// participant index; on the inbound capture the review logs too), so they move with the message and the second grant covers them. Never throws for a
    /// Dataverse fault; cancellation of <paramref name="ct"/> propagates.
    /// </summary>
    /// <returns><c>true</c> when the Direct team owns the message and the second grant ran; <c>false</c> when it keeps another owner.</returns>
    public async Task<bool> OwnDirectAfterContentAsync(DirectOwnerJoin join, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(join);
        var (communicationId, assignment) = (join.CommunicationId, join.Assignment);

        try
        {
            if (await ConfirmDirectMoveAsync(communicationId, assignment.ThreadId, unfile: false, ct).ConfigureAwait(false) is not { } move)
                return false;

            // Created owned by the Direct team: only a content row the path wrote under the creating identity still has to follow it.
            if (move.AlreadyDirect)
                await MoveContentRowsAsync(communicationId, move.PreviousOwner, move.TeamId, messageFilingBefore: null, ct).ConfigureAwait(false);
            else if (!await WriteDirectMoveAsync(move, leavesSecureOwner: false, messageFilingBefore: null, ct).ConfigureAwait(false))
                return false;

            await _access.GrantMessageAccessAsync(communicationId, assignment, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(OwnerNotSetEvent, ex,
                "Message {CommunicationId} keeps its owner: the Direct owner step faulted (ThreadId={ThreadId}).",
                communicationId, assignment.ThreadId);
            return false;
        }
    }

    /// <summary>What <see cref="MoveSharedMessageAsync"/> did.</summary>
    internal enum SharedMessageMove
    {
        /// <summary>The message reads back as owned by the Direct team; its content was granted to its readers.</summary>
        Moved,

        /// <summary>Nobody holds a direct Read share on it: nothing was written.</summary>
        NoReader,

        /// <summary>It is not a message this step may assign, for a definite reason: it keeps its owner.</summary>
        KeepsOwner,

        /// <summary>Its row changed after it was listed or read (written since, moved to the Direct team already, or gone): nothing was
        /// written, and there is nothing to do now.</summary>
        Changed,

        /// <summary>A read or its owner write faulted, or the write was not confirmed (logged as an Error): it is looked at again.</summary>
        Faulted,
    }

    /// <summary>
    /// The share job's backstop (<see cref="Sprk.Bff.Api.Services.Access.SecureChildShareReconciliationJob"/>): a Message filed under no
    /// record in the Direct thread <paramref name="threadId"/>, still owned by the application user
    /// <paramref name="applicationUserId"/>, that at least one person holds a direct Read share on, is assigned to the Direct team by
    /// the step's own checks and its one owner write, its content rows follow, and they are granted to the message's readers. It
    /// needs no stamped pair (the unfile still does) and adds no reader to the message. A Dataverse fault of the share, the user or the
    /// Direct team read propagates to the job; cancellation of <paramref name="ct"/> propagates. <c>Reason</c>: why it keeps its owner,
    /// with <see cref="SharedMessageMove.KeepsOwner"/> (the job logs it once).
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="OwnDirectAfterContentAsync"/>, whose join demands a
    /// stamped pair. (2) Extension — the same confirm, write and content move, with that one condition replaced by the readers the
    /// message already has. (3) Cost of doing nothing — a message whose owner step did not run or did not land keeps its first owner,
    /// and nothing repairs it.</remarks>
    internal async Task<(SharedMessageMove Move, string? Reason)> MoveSharedMessageAsync(
        Guid communicationId, Guid threadId, Guid applicationUserId, CancellationToken ct)
    {
        if (_recordShares is null)
            throw new InvalidOperationException("The message's shares cannot be read: no share service is composed.");

        var readers = (await _recordShares.GetPrincipalAccessOrThrowAsync(CommunicationTable, communicationId, ct).ConfigureAwait(false))
            .Where(s => s.Principal.Kind == DataversePrincipalKind.SystemUser && (s.AccessRightsMask & ReadAccessMask) != 0
                        && s.Principal.Id != applicationUserId)
            .Select(s => s.Principal.Id)
            .Distinct()
            .ToList();
        if (readers.Count == 0 || !await AnyIsAPersonAsync(readers, ct).ConfigureAwait(false))
            return (SharedMessageMove.NoReader, null);

        var stop = new BackstopStop();
        if (await ConfirmDirectMoveAsync(communicationId, threadId, unfile: false, ct, backstopOwner: applicationUserId, stop: stop)
                .ConfigureAwait(false) is not { } move)
        {
            return (stop.Move, stop.Reason);
        }

        if (move.AlreadyDirect)
            return (SharedMessageMove.Changed, null);
        if (!await WriteDirectMoveAsync(move, leavesSecureOwner: false, messageFilingBefore: null, ct, stop).ConfigureAwait(false))
            return (stop.Move, stop.Reason);

        await _access.GrantMessageAccessAsync(communicationId, ThreadAssignment.Direct(threadId), ct).ConfigureAwait(false);
        return (SharedMessageMove.Moved, null);
    }

    /// <summary>Why the share job's backstop stopped, filled by the step's own checks and its owner write. A fault unless they say
    /// otherwise.</summary>
    private sealed class BackstopStop
    {
        internal SharedMessageMove Move { get; private set; } = SharedMessageMove.Faulted;
        internal string? Reason { get; private set; }

        internal void Keeps(string reason) => (Move, Reason) = (SharedMessageMove.KeepsOwner, reason);

        internal void Changed() => Move = SharedMessageMove.Changed;
    }

    /// <summary>Whether any of <paramref name="users"/> is a person: a <c>systemuser</c> that is not an application user.</summary>
    private async Task<bool> AnyIsAPersonAsync(IReadOnlyList<Guid> users, CancellationToken ct)
    {
        var query = new QueryExpression("systemuser") { ColumnSet = new ColumnSet(false), TopCount = 1, NoLock = true };
        query.Criteria.AddCondition("systemuserid", ConditionOperator.In, users.Cast<object>().ToArray());
        query.Criteria.AddCondition("applicationid", ConditionOperator.Null);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.Count > 0;
    }

    // ── piece 3b: the unfile direction ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Piece 3b, the ONE choice every re-file writer makes for what an unfile does (<see cref="RecordReparent.WhenUnfiled"/>):
    /// a <c>sprk_communication</c> re-filed for a person takes <see cref="UnfiledOwnership.UnfiledCommunication"/>: an eligible
    /// Direct message returns to the Direct message owner team (decided by <see cref="DecideUnfileAsync"/> before the write,
    /// moved by <see cref="AfterReparentAsync"/> after it); any other communication linked to nothing goes to its creator's team or
    /// keeps its owner (uac-r2 197a, #2722, decided by the record ownership resolver). Without the
    /// step to move it, <see cref="UnfiledOwnership.KeepCreator"/>. A write that acts for nobody (app-only) and every other
    /// table keep <see cref="UnfiledOwnership.ActingUserTeam"/>, so their refusal when no person is named stays as it is.
    /// </summary>
    /// <param name="table">The re-filed row's table.</param>
    /// <param name="actsForAPerson">The writer names the person it acts for.</param>
    /// <param name="step">The step that moves the message after the write; <c>null</c> where none is composed.</param>
    public static UnfiledOwnership UnfiledOwnershipFor(string table, bool actsForAPerson, DirectMessageOwnerStep? step)
    {
        if (!string.Equals(table?.Trim(), CommunicationTable, StringComparison.OrdinalIgnoreCase) || !actsForAPerson)
            return UnfiledOwnership.ActingUserTeam;
        return step is null ? UnfiledOwnership.KeepCreator : UnfiledOwnership.UnfiledCommunication;
    }

    /// <summary>
    /// Piece 3b, after a written re-file: when the reparent answered that the unfiled message returns to the Direct team
    /// (<see cref="RecordOwnerResolution.DirectUnfile"/>), confirms it first, on the row read back after the write (the same
    /// eligibility rule as before the write, <see cref="WhyNotAnEligibleUnfile"/>; its thread; the lookup), and only then grants it
    /// to its two participants, assigns it to the Direct team through the one owner write, moves its content rows (unless it was
    /// owned by the Secure team: the secure-child reconcile moves those and takes their mirror off), and grants it again. A message
    /// that does not pass the checks is neither granted nor moved. uac-r2 197a: an answer carrying
    /// <see cref="RecordOwnerResolution.UnfiledContentFollows"/> (a non-Direct communication moved to its creator's team) moves only
    /// its content rows, through the same <c>MoveContentRowsAsync</c>. Any other answer does nothing. Never throws for a Dataverse
    /// fault: the unfile has landed, so a message that cannot be moved keeps its owner with an Error, and
    /// <c>Migrate-DirectMessagesToOwnerTeam.ps1</c> is the recovery. A writer calls it before the step after the re-file
    /// (<c>SecureChildReconciler.AfterRefileAsync</c>), so that step sees the message's new owner.
    /// </summary>
    public async Task AfterReparentAsync(Guid communicationId, RecordOwnerResolution? reparent, CancellationToken ct)
    {
        // uac-r2 197a (#2722): a communication that is not a Direct message moved to its creator's team; its content rows follow
        // it through the same content move as the Direct return, with the same partial-failure handling (each row that does not
        // move is logged, the message's own move stands).
        if (reparent?.UnfiledContentFollows is { } follows)
        {
            try
            {
                // #3880 (uac-r2 F1): the message's own attachment may follow while it still holds the message's prior filing only
                // when the communication, read from its row, is a Message; an email's linked document never does.
                var messageFilingBefore = follows.MessageFilingBefore.Count > 0
                                          && await IsAMessageAsync(communicationId, ct).ConfigureAwait(false)
                    ? follows.MessageFilingBefore
                    : null;
                await MoveContentRowsAsync(
                    communicationId, new EntityReference("team", follows.PreviousOwnerTeamId), follows.TeamId, messageFilingBefore, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(ContentRowNotMovedEvent, ex,
                    "Communication {CommunicationId} moved to team {TeamId}, but its content rows could not be moved; they stay where they are.",
                    communicationId, follows.TeamId);
            }

            return;
        }

        if (reparent?.DirectUnfile is not { } due)
            return;

        try
        {
            if (await ConfirmDirectMoveAsync(communicationId, due.ThreadId, unfile: true, ct, due.LeavesSecureOwner).ConfigureAwait(false) is not { } move)
                return;

            var assignment = ThreadAssignment.Direct(due.ThreadId);
            await _access.GrantMessageAccessAsync(communicationId, assignment, ct).ConfigureAwait(false);
            // The row read back was confirmed a Message (WhyNotAnEligibleUnfile), so its attachments may follow its prior filing.
            if (await WriteDirectMoveAsync(move, due.LeavesSecureOwner, due.MessageFilingBefore, ct).ConfigureAwait(false))
                await _access.GrantMessageAccessAsync(communicationId, assignment, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(MessageNotMovedEvent, ex,
                "Message {CommunicationId} was unfiled and keeps its owner: its return to the Direct team faulted (ThreadId={ThreadId}).",
                communicationId, due.ThreadId);
        }
    }

    /// <summary>
    /// Piece 3b: the row a re-file leaves, judged BEFORE it is written: <paramref name="current"/> (as read before the change) with
    /// every column the change clears removed, every lookup it sets applied (<paramref name="parentChanges"/>), every typed regarding
    /// lookup it sets onto a table that is no ownership parent applied (<paramref name="regardingLinksSet"/>), every other column
    /// the rule reads that it writes applied (<paramref name="ruleColumnsWritten"/>: the type and the stamped pair; a <c>null</c>
    /// removes the column), and its thread lookup naming <paramref name="threadIdAfter"/>. <see cref="DecideUnfileAsync"/> asks
    /// <see cref="WhyNotAnEligibleUnfile"/> of it, the rule <see cref="AfterReparentAsync"/> asks of the row read back after the
    /// write.
    /// </summary>
    internal static Entity RowAfterChange(
        Entity current,
        IReadOnlyDictionary<string, EntityReference?> parentChanges,
        IReadOnlyDictionary<string, EntityReference> regardingLinksSet,
        Guid? threadIdAfter,
        IReadOnlyDictionary<string, object?>? ruleColumnsWritten = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(parentChanges);
        ArgumentNullException.ThrowIfNull(regardingLinksSet);

        var after = new Entity(current.LogicalName, current.Id);
        foreach (var attribute in current.Attributes)
            after[attribute.Key] = attribute.Value;

        foreach (var (key, value) in parentChanges)
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;
            var column = SecureRootInheritance.NormalizeColumn(key);
            if (value is null || value.Id == Guid.Empty)
                after.Attributes.Remove(column);
            else
                after[column] = value;
        }

        foreach (var (key, link) in regardingLinksSet)
        {
            if (!string.IsNullOrWhiteSpace(key) && link is { } set && set.Id != Guid.Empty)
                after[SecureRootInheritance.NormalizeColumn(key)] = set;
        }

        foreach (var (key, value) in ruleColumnsWritten ?? new Dictionary<string, object?>())
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;
            var column = SecureRootInheritance.NormalizeColumn(key);
            if (value is null)
                after.Attributes.Remove(column);
            else
                after[column] = value;
        }

        if (threadIdAfter is { } thread && thread != Guid.Empty)
            after[ThreadLookup] = new EntityReference(DirectMessageParticipantShares.ThreadTable, thread);
        else
            after.Attributes.Remove(ThreadLookup);

        return after;
    }

    /// <summary>
    /// Piece 3b, the ONE eligibility rule of an unfile, asked of the row as the write leaves it: before the write of the row
    /// <see cref="RowAfterChange"/> builds (<see cref="DecideUnfileAsync"/>), after it of the row read back
    /// (<see cref="AfterReparentAsync"/>). Eligible: a Message, linked to no record (no ownership parent and no typed regarding
    /// lookup), filed into <paramref name="threadId"/>, carrying a valid stamped pair. Why <paramref name="rowAfter"/> is not, or
    /// <c>null</c> when it is. Reads nothing.
    /// </summary>
    internal static string? WhyNotAnEligibleUnfile(Entity rowAfter, Guid? threadId)
    {
        ArgumentNullException.ThrowIfNull(rowAfter);
        if (WhyNotAMessage(rowAfter) is { } notAMessage)
            return notAMessage;
        if (WhyFiledUnderARecord(rowAfter) is { } filed)
            return filed;
        if (threadId is not { } thread || thread == Guid.Empty
            || rowAfter.GetAttributeValue<EntityReference>(ThreadLookup)?.Id is not { } filedThread || filedThread != thread)
            return "it is not filed into the thread it was unfiled in";
        return WhyNoDirectPair(rowAfter);
    }

    /// <summary>
    /// Piece 3b, BEFORE an unfile is written: what the unfile does with the owner of <paramref name="rowAfter"/> (the row as the
    /// change leaves it, <see cref="RowAfterChange"/>) in <paramref name="threadId"/>. The record ownership resolver asks it for
    /// <see cref="UnfiledOwnership.UnfiledCommunication"/>. The checks that read nothing come first, so a communication that is not
    /// an eligible Direct message costs no read.
    /// <list type="bullet">
    /// <item>Not eligible (<see cref="WhyNotAnEligibleUnfile"/>: not a Message, still linked to a record, not in the thread, no
    /// valid stamped pair): <see cref="DirectUnfileVerdict.KeepOwner"/>, nothing read.</item>
    /// <item>Neither Direct setting configured: <see cref="DirectUnfileVerdict.KeepOwner"/>, from configuration alone.</item>
    /// <item>A thread not typed Direct, or the per-user master thread: <see cref="DirectUnfileVerdict.KeepOwner"/>.</item>
    /// <item>Eligible, and the lookup resolves: <see cref="DirectUnfileVerdict.ToDirectTeam"/>.</item>
    /// <item>Eligible, and the lookup refuses (<see cref="DirectMessageOwnerTeamRefusal.PartiallyConfigured"/> included):
    /// <see cref="DirectUnfileVerdict.Refused"/>. A fault reading the lookup or the thread: <see cref="DirectUnfileVerdict.Unavailable"/>.
    /// Both refuse the unfile before anything is written.</item>
    /// </list>
    /// Never throws for a fault; cancellation of <paramref name="ct"/> propagates.
    /// </summary>
    internal static async Task<DirectUnfileDecision> DecideUnfileAsync(
        IGenericEntityService dataverse, DirectMessageOwnerTeam? lookup, Entity rowAfter, Guid? threadId, ILogger logger,
        CancellationToken ct)
    {
        if (lookup is null)
            return DirectUnfileDecision.KeepOwner;

        var message = rowAfter;
        if (WhyNotAnEligibleUnfile(message, threadId) is { } reason)
        {
            logger.LogDebug("Unfiling message {CommunicationId} keeps its owner: {Reason}.", message.Id, reason);
            return DirectUnfileDecision.KeepOwner;
        }

        var thread = threadId!.Value;
        DirectMessageOwnerTeamResolution? resolution = null;
        Exception? fault;
        try
        {
            resolution = await lookup.ResolveDirectMessageOwnerTeamAsync(ct).ConfigureAwait(false);
            fault = resolution.Fault;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex;
        }

        if (fault is null && resolution!.IsNotConfigured)
            return DirectUnfileDecision.KeepOwner;

        Entity? threadRow;
        try
        {
            threadRow = await ReadThreadAsync(dataverse, thread, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(UnfileRefusedEvent, ex,
                "Unfiling message {CommunicationId} was refused: its thread {ThreadId} could not be read. Nothing was written.",
                message.Id, thread);
            return DirectUnfileDecision.Unavailable(ex);
        }

        if (WhyThreadIsNotDirect(threadRow) is { } threadReason)
        {
            logger.LogDebug("Unfiling message {CommunicationId} keeps its owner: {Reason}.", message.Id, threadReason);
            return DirectUnfileDecision.KeepOwner;
        }

        if (fault is not null)
        {
            logger.LogWarning(UnfileRefusedEvent, fault,
                "Unfiling Direct message {CommunicationId} was refused: the Direct message owner team could not be read. Nothing was " +
                "written.", message.Id);
            return DirectUnfileDecision.Unavailable(fault);
        }

        if (!resolution!.IsResolved || resolution.TeamId is not { } teamId || teamId == Guid.Empty)
        {
            logger.LogWarning(UnfileRefusedEvent,
                "Unfiling Direct message {CommunicationId} was refused: the Direct message owner team is not usable ({Refusal}, missing " +
                "setting {MissingSetting}). Nothing was written.", message.Id, resolution.Refusal, resolution.MissingSetting);
            return DirectUnfileDecision.Refused(resolution.Refusal ?? DirectMessageOwnerTeamRefusal.PartiallyConfigured);
        }

        return message.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id == teamId
            ? DirectUnfileDecision.KeepOwner
            : DirectUnfileDecision.ToDirectTeam;
    }

    /// <summary>
    /// Why a Message filed under no record may not be sent: such a message is owned by the Direct message owner team from its create,
    /// so it is sent only when that team resolves. <see cref="DirectOwnerSendCheck.Proceed"/> then; otherwise
    /// <see cref="DirectOwnerSendCheck.Refused"/> with the lookup's own code (not set up, partly set up, or failing a check), or
    /// <see cref="DirectOwnerSendCheck.Unavailable"/> when the lookup could not read Dataverse. Never throws for a fault.
    /// </summary>
    public async Task<DirectOwnerSendCheck> CheckBeforeSendAsync(CancellationToken ct)
    {
        DirectMessageOwnerTeamResolution? resolution = null;
        Exception? fault;
        try
        {
            resolution = await _lookup.ResolveDirectMessageOwnerTeamAsync(ct).ConfigureAwait(false);
            fault = resolution.Fault;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex;
        }

        if (fault is not null)
        {
            _logger.LogWarning(SendRefusedEvent, fault,
                "A message filed under no record was not sent: the Direct message owner team could not be read ({Refusal}).",
                resolution?.Refusal);
            return DirectOwnerSendCheck.Unavailable;
        }

        if (resolution!.IsResolved)
            return DirectOwnerSendCheck.Proceed;

        _logger.LogWarning(SendRefusedEvent,
            "A message filed under no record was not sent: the Direct message owner team is not usable ({Refusal}, missing setting " +
            "{MissingSetting}).", resolution.Refusal, resolution.MissingSetting);
        return DirectOwnerSendCheck.Refused(resolution.Refusal ?? DirectMessageOwnerTeamRefusal.PartiallyConfigured);
    }

    /// <summary>
    /// The thread narrowing task 198 applies (<see cref="DirectMessageParticipantShares"/>): the thread must be typed Direct and must
    /// not be the per-user master thread. Why <paramref name="thread"/> fails it, or <c>null</c> when it passes.
    /// </summary>
    internal static string? WhyThreadIsNotDirect(Entity? thread)
    {
        if (thread is null || thread.Id == Guid.Empty)
            return "its thread was not found";
        if (thread.GetAttributeValue<OptionSetValue>(DirectMessageParticipantShares.ThreadTypeColumn)?.Value
            != DirectMessageParticipantShares.ThreadTypeDirect)
            return "its thread is not a Direct thread";
        if (thread.GetAttributeValue<bool?>(DirectMessageParticipantShares.DefaultThreadColumn) == true)
            return "its thread is the per-user master thread";
        return null;
    }

    /// <summary>A message confirmed for the owner write (<see cref="ConfirmDirectMoveAsync"/>): the version it was read at, its
    /// owner then, and the resolved Direct team. <c>AlreadyDirect</c>: the Direct team owns it already (a Message created under no
    /// record), and <c>PreviousOwner</c> is the identity that created it, which may still own a content row.</summary>
    private sealed record DirectMove(
        Guid CommunicationId, long Version, EntityReference PreviousOwner, Guid TeamId, bool AlreadyDirect = false);

    /// <summary>
    /// Steps 3 to 5 of the class remarks, writing and granting nothing: the lookup, the message read whole and judged, its thread,
    /// the resolved team. The move to make, or <c>null</c> when the message keeps its owner.
    /// </summary>
    /// <param name="unfile">Piece 3b: the message was just unfiled (<see cref="AfterReparentAsync"/>), so it is owned by the team
    /// of the record it left rather than by a user, and it is judged by <see cref="WhyNotAnEligibleUnfile"/>. <c>false</c> at a
    /// join.</param>
    /// <param name="leavesSecureOwner">Piece 3b, with <paramref name="unfile"/>: the answer before the write said the message was NOT
    /// owned in the Secure Record business unit (<see cref="DirectUnfileDue.LeavesSecureOwner"/> <c>false</c>), so its content rows
    /// move here. The owner read back must still be outside that unit; if it is in it, or cannot be told, nothing is granted or moved
    /// (<see cref="WhyOwnerLeftSecureSinceDecidedAsync"/>). Ignored at a join.</param>
    /// <param name="backstopOwner">The share job's backstop (<see cref="MoveSharedMessageAsync"/>): the message must still be owned by
    /// this user, and needs no stamped pair. <c>null</c> everywhere else.</param>
    /// <param name="stop">With <paramref name="backstopOwner"/>: told why there is no move, which the job then logs itself.</param>
    private async Task<DirectMove?> ConfirmDirectMoveAsync(
        Guid communicationId, Guid threadId, bool unfile, CancellationToken ct, bool leavesSecureOwner = false, Guid? backstopOwner = null,
        BackstopStop? stop = null)
    {
        var resolution = await _lookup.ResolveDirectMessageOwnerTeamAsync(ct).ConfigureAwait(false);
        if (resolution.IsNotConfigured && resolution.Fault is null)
        {
            _logger.LogDebug("Message {CommunicationId} keeps its owner: no Direct message owner team is configured.", communicationId);
            stop?.Keeps("no Direct message owner team is configured");
            return null;
        }

        var (message, readFaulted) = await ReadMessageAsync(communicationId, ct).ConfigureAwait(false);
        if (message is null && !readFaulted && stop is not null)
        {
            stop.Changed();
            _logger.LogInformation("Message {CommunicationId} is gone; there is nothing to move.", communicationId);
            return null;
        }

        if (message is null || VersionOf(message) is not { } version)
        {
            _logger.LogError(MessageNotMovedEvent,
                "Message {CommunicationId} keeps its owner: it could not be read before its Direct owner write.", communicationId);
            return null;
        }

        // A Message sent under no record has this owner from its create: nothing to move but a content row its creator still owns.
        if (!unfile && resolution is { IsResolved: true, Fault: null, TeamId: { } direct } && direct != Guid.Empty
            && message.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id == direct
            && message.GetAttributeValue<EntityReference>(ThreadLookup)?.Id == threadId
            && WhyNotAMessage(message) is null && WhyFiledUnderARecord(message) is null)
        {
            return new DirectMove(
                communicationId, version,
                message.GetAttributeValue<EntityReference>(CreatedByColumn) ?? new EntityReference("systemuser", Guid.Empty),
                direct, AlreadyDirect: true);
        }

        if (WhyNotDirect(message, threadId, unfile, backstopOwner) is { } reason)
        {
            KeepsItsOwner(reason);
            return null;
        }

        // Task 198's thread narrowing, applied before the owner moves: the join's audience alone does not decide it.
        Entity? thread;
        try
        {
            thread = await ReadThreadAsync(_dataverse, threadId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(MessageNotMovedEvent, ex,
                "Message {CommunicationId} keeps its owner: its thread {ThreadId} could not be read before its Direct owner write.",
                communicationId, threadId);
            return null;
        }

        if (WhyThreadIsNotDirect(thread) is { } threadReason)
        {
            KeepsItsOwner(threadReason);
            return null;
        }

        if (!resolution.IsResolved || resolution.TeamId is not { } teamId || teamId == Guid.Empty)
        {
            _logger.LogError(OwnerNotSetEvent, resolution.Fault,
                "Message {CommunicationId} keeps its owner: the Direct message owner team did not resolve ({Refusal}, missing setting " +
                "{MissingSetting}).", communicationId, resolution.Refusal, resolution.MissingSetting);
            if (resolution.Fault is null)
                stop?.Keeps("the Direct message owner team is not usable");
            return null;
        }

        if (message.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id == teamId)
        {
            _logger.LogInformation("Message {CommunicationId} is already owned by the Direct message owner team.", communicationId);
            return null;
        }

        // Piece 3b: the content rows of a message decided as NOT Secure-owned move with it here; one that is Secure-owned now (or whose
        // owner cannot be told) is the secure-child reconcile's, which was not told, so it is not moved at all. The unfile stands;
        // Migrate-DirectMessagesToOwnerTeam.ps1 (054c) is the recovery.
        if (unfile && !leavesSecureOwner
            && await WhyOwnerLeftSecureSinceDecidedAsync(message, ct).ConfigureAwait(false) is { } changed)
        {
            _logger.LogError(MessageNotMovedEvent,
                "Message {CommunicationId} was unfiled and keeps its owner: the owner changed after the unfile was decided ({Reason}). " +
                "Nothing was granted or moved.", communicationId, changed);
            return null;
        }

        return new DirectMove(communicationId, version, message.GetAttributeValue<EntityReference>(OwnerColumn)!, teamId);

        void KeepsItsOwner(string why)
        {
            stop?.Keeps(why);
            if (stop is null)
                _logger.LogInformation("Message {CommunicationId} keeps its owner: {Reason}.", communicationId, why);
        }
    }

    /// <summary>
    /// Piece 3b: why the owner read back after an unfile is in the Secure Record business unit, or cannot be told to be outside it,
    /// although the answer before the write said the message was not Secure-owned; <c>null</c> when it is outside it. The same
    /// reading as that answer: an owning unit that did not come back counts as Secure, and an environment with no Secure Record
    /// business unit has none for a message to be in. A unit that cannot be decided (two carry its name, or no configuration was
    /// given) is a reason too. A fault reading the unit propagates to <see cref="AfterReparentAsync"/>, which logs it.
    /// </summary>
    private async Task<string?> WhyOwnerLeftSecureSinceDecidedAsync(Entity message, CancellationToken ct)
    {
        if (_configuration is null)
            return "the Secure Record business unit cannot be read";

        var secureBu = await SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync(_dataverse, _configuration, ct).ConfigureAwait(false);
        if (secureBu.Ambiguous)
            return "the Secure Record business unit cannot be decided";

        var owningUnit = message.GetAttributeValue<EntityReference>(OwningBusinessUnitColumn)?.Id;
        return secureBu.Id is { } secureId && (owningUnit is null || owningUnit == Guid.Empty || owningUnit == secureId)
            ? "it is owned in the Secure Record business unit, or its owning unit is not known"
            : null;
    }

    /// <summary>
    /// Steps 6 and 7 of the class remarks, for a move <see cref="ConfirmDirectMoveAsync"/> confirmed: the owner write, then the
    /// content rows. <c>true</c> when the message now reads back as owned by the Direct team.
    /// </summary>
    /// <param name="leavesSecureOwner">Piece 3b: the message was unfiled from the Secure team; its content rows are left to the
    /// secure-child reconcile. <c>false</c> at a join.</param>
    /// <param name="messageFilingBefore">#3880: on an unfile of a row confirmed a Message, the records it was filed to before the
    /// unfile (<see cref="DirectUnfileDue.MessageFilingBefore"/>); <c>null</c> at a join.</param>
    /// <param name="stop">The share job's backstop: a row that changed after it was read is nothing to do, not an Error.</param>
    private async Task<bool> WriteDirectMoveAsync(
        DirectMove move, bool leavesSecureOwner, IReadOnlySet<(string Table, Guid Id)>? messageFilingBefore, CancellationToken ct,
        BackstopStop? stop = null)
    {
        var (communicationId, version, previousOwner, teamId) = (move.CommunicationId, move.Version, move.PreviousOwner, move.TeamId);
        if (await WriteDirectTeamOwnerAsync(CommunicationTable, communicationId, version, teamId, ct).ConfigureAwait(false) is { } fault)
        {
            if (stop is not null && fault == RowChangedSinceRead)
            {
                stop.Changed();
                _logger.LogInformation("Message {CommunicationId} was not moved: {Reason}.", communicationId, fault);
                return false;
            }

            _logger.LogError(MessageNotMovedEvent,
                "Message {CommunicationId} keeps its owner: its Direct owner write was not confirmed ({Fault}).", communicationId, fault);
            return false;
        }

        // Piece 3b: a message unfiled from a Secure record leaves its content rows to the secure-child reconcile, which moves them
        // out of the Secure team by the record ownership resolver's Direct rule and takes their mirrored shares off with them.
        if (leavesSecureOwner)
        {
            _logger.LogInformation(
                "Message {CommunicationId} returned to the Direct team from the Secure team; its content rows follow it through the " +
                "secure-child reconcile.", communicationId);
            return true;
        }

        await MoveContentRowsAsync(communicationId, previousOwner, teamId, messageFilingBefore, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Why the message is not a Direct message this step may assign, or <c>null</c> when it is.</summary>
    /// <param name="unfile">Piece 3b: the message was just unfiled, so its owner is the team of the record it left and any owner
    /// read back is accepted; it is judged by <see cref="WhyNotAnEligibleUnfile"/>, the rule asked before the write. At a join
    /// (<c>false</c>) it must be owned by a user.</param>
    /// <param name="backstopOwner">The share job's backstop: the owner it was listed with, instead of a stamped pair.</param>
    private static string? WhyNotDirect(Entity message, Guid threadId, bool unfile, Guid? backstopOwner)
    {
        if (message.GetAttributeValue<EntityReference>(OwnerColumn) is not { } owner || owner.Id == Guid.Empty)
            return WhyNotAMessage(message) ?? "its owner could not be read";
        if (unfile)
            return WhyNotAnEligibleUnfile(message, threadId);

        if (WhyNotAMessage(message) is { } notAMessage)
            return notAMessage;
        if (!string.Equals(owner.LogicalName, "systemuser", StringComparison.OrdinalIgnoreCase)
            || message.GetAttributeValue<EntityReference>(OwningTeamColumn) is { Id: var team } && team != Guid.Empty)
            return "it is not owned by a user";
        if (WhyFiledUnderARecord(message) is { } filed)
            return filed;
        if (message.GetAttributeValue<EntityReference>(ThreadLookup)?.Id is not { } filedThread || filedThread != threadId)
            return "it is not filed into the joined thread";
        if (backstopOwner is { } listed)
            return owner.Id == listed ? null : "its owner changed after it was listed";
        return WhyNoDirectPair(message);
    }

    /// <summary>Why <paramref name="message"/> is filed under a record (an ownership parent or a typed regarding lookup), or
    /// <c>null</c> when it is linked to none (the join and the unfile; uac-r2 197a: the non-Direct unfile asks the same).</summary>
    internal static string? WhyFiledUnderARecord(Entity message) =>
        Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ParentsOf(message).Count > 0
        || DirectMessageRecipient.CarriesATypedRegarding(message)
            ? "it is filed under a record"
            : null;

    /// <summary>Why <paramref name="message"/> is not a Message row, or <c>null</c> when it is (the join and the unfile).</summary>
    internal static string? WhyNotAMessage(Entity message) =>
        message.GetAttributeValue<OptionSetValue>(TypeColumn)?.Value != (int)CommunicationType.Message ? "it is not a Message" : null;

    /// <summary>
    /// Why <paramref name="message"/> carries no valid stamped pair (<see cref="DirectMessageParticipantShares.ParticipantsOf"/>:
    /// exactly two distinct non-empty systemusers in <c>sprk_sentby</c> and <c>sprk_directrecipient</c>), or <c>null</c> when it
    /// does (the join and the unfile).
    /// </summary>
    internal static string? WhyNoDirectPair(Entity message) =>
        DirectMessageParticipantShares.ParticipantsOf(message) is { Participants: null } derivation
            ? $"it names no Direct pair ({derivation.NoPair ?? derivation.Unknown})"
            : null;

    // ── fm task 056: a private message is never filed ─────────────────────────────────────────────────────────────────────

    /// <summary>Warning: a private message held filing columns set outside the BFF, and they were cleared.</summary>
    internal const string PrivateFilingClearedEventCode = "private_message.filing_cleared";

    /// <summary>Warning: a private message's filing columns were not cleared (or could not be checked); the next run retries.</summary>
    internal const string PrivateFilingNotClearedEventCode = "private_message.filing_not_cleared";

    internal static readonly EventId PrivateFilingClearedEvent = new(5428, PrivateFilingClearedEventCode);
    internal static readonly EventId PrivateFilingNotClearedEvent = new(5429, PrivateFilingNotClearedEventCode);

    /// <summary>
    /// fm task 056 (owner 2026-11-22, "always stays 1:1 - no filing"): the columns that file a <c>sprk_communication</c> under a
    /// record, which a private message never holds: the write guard's one list (<see cref="PrivateMessageWriteGuard.TriggerColumns"/>:
    /// the ownership-parent lookups of the communication's lineage, every typed regarding lookup — the columns
    /// <see cref="DirectMessageRecipient.CarriesATypedRegarding"/> reads — and the ADR-024 regarding pair), less the thread lookup,
    /// which is the pair's Direct thread and is never cleared.
    /// </summary>
    internal static readonly IReadOnlyList<string> PrivateFilingColumns =
        PrivateMessageWriteGuard.TriggerColumns
            .Where(c => !string.Equals(c, ThreadLookup, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    /// <summary>
    /// fm task 056: the regarding pair's display columns (<see cref="Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.PairDisplayColumns"/>:
    /// the name, number and url of the record the pair names). They show a record's name, so a private message holds none of them;
    /// <see cref="ClearPrivateFilingAsync"/> clears them in the same update as its filing columns.
    /// </summary>
    internal static IReadOnlyList<string> PrivateDisplayColumns => Sprk.Bff.Api.Services.Dataverse.OwnedChildWrite.PairDisplayColumns;

    /// <summary>
    /// fm task 056: the columns a selection of <c>sprk_communication</c> adds so <see cref="NeedsPrivateFilingClear"/> and
    /// <see cref="ClearPrivateFilingAsync"/> can judge and clear a row it read: the private-reference columns, the
    /// <see cref="PrivateFilingColumns"/> and the pair's <see cref="PrivateDisplayColumns"/>, each narrowed to the columns that
    /// exist in metadata, and the row version. Empty when no reference column exists (no private message can exist) or when the
    /// metadata cannot be read: the selection then stays as it was. An absent filing column is logged and the others are still
    /// selected and cleared. Never throws (cancellation aside).
    /// </summary>
    internal static async Task<IReadOnlyList<string>> PrivateFilingSelectionAsync(
        IGenericEntityService dataverse, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            // One metadata read answers every column. Each list is narrowed to the columns that exist (a select naming a missing
            // column fails the whole read), so one absent filing or display column never stops the others being cleared. The
            // reference columns follow the rule every other reader of them follows (PrivateContextColumns.PresentColumnsAsync): a
            // column absent from metadata holds no reference, so the clear runs while at least one reference column exists, and the
            // row is judged on those present; none present means no private message can exist.
            var present = await PrivateMessageSendGate.PresentCommunicationColumnsAsync(
                    dataverse, PrivateContextColumns.All.Concat(PrivateFilingColumns).Concat(PrivateDisplayColumns).ToArray(), ct)
                .ConfigureAwait(false);
            if (present is null)
            {
                logger.LogDebug("[PRIVATE-FILING] The sprk_communication metadata gave no answer; no private message is checked this time.");
                return [];
            }

            var presentSet = new HashSet<string>(present, StringComparer.OrdinalIgnoreCase);
            var reference = PrivateContextColumns.All.Where(presentSet.Contains).ToArray();
            if (reference.Length == 0)
            {
                logger.LogDebug("[PRIVATE-FILING] The private-reference columns are not on sprk_communication; no private message is checked.");
                return [];
            }

            var filing = PrivateFilingColumns.Where(presentSet.Contains).ToArray();
            var display = PrivateDisplayColumns.Where(presentSet.Contains).ToArray();
            if (filing.Length < PrivateFilingColumns.Count)
            {
                logger.LogWarning(PrivateFilingNotClearedEvent,
                    "[PRIVATE-FILING] Filing columns absent from sprk_communication ({Columns}) cannot be cleared; the others are.",
                    string.Join(",", PrivateFilingColumns.Where(c => !presentSet.Contains(c))));
            }

            return reference.Concat(filing).Concat(display).Append(VersionColumn)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(PrivateFilingNotClearedEvent, ex,
                "[PRIVATE-FILING] Whether the private-reference columns exist could not be read; no private message is checked this time.");
            return [];
        }
    }

    /// <summary>
    /// fm task 056: <c>true</c> when <paramref name="row"/> (read with <see cref="PrivateFilingSelectionAsync"/>'s columns) is a
    /// private message (a non-empty private reference) that holds any of <see cref="PrivateFilingColumns"/> or
    /// <see cref="PrivateDisplayColumns"/>: the row <see cref="ClearPrivateFilingAsync"/> clears.
    /// </summary>
    internal static bool NeedsPrivateFilingClear(Entity row) =>
        row is not null && IsPrivateCommunication(row) && ColumnsToClearOf(row).Count > 0;

    /// <summary>
    /// fm task 056: a private message is never filed, by any writer. A member of the Direct team can still set a filing lookup, a
    /// typed regarding or the regarding pair on the row outside the BFF (a form, the Web API); the share reconcile hands such a row,
    /// already read, here. Clears exactly the <see cref="PrivateFilingColumns"/> and the pair's <see cref="PrivateDisplayColumns"/>
    /// (which show the record's name) the row holds, app-only, in ONE update conditional on the version it was read at. Writes
    /// nothing else: no owner, no share, no thread. A row that is not a private message, or holds none of those columns, is not
    /// written. A fault (no version, a version mismatch, the update refused) is logged and returned; the next run retries. Logs name
    /// the row id and the column names, never a value. Never throws (cancellation aside).
    /// </summary>
    internal static async Task<PrivateFilingClearOutcome> ClearPrivateFilingAsync(
        IGenericEntityService dataverse, Entity row, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(logger);

        if (!IsPrivateCommunication(row))
            return PrivateFilingClearOutcome.NotPrivate;

        var columns = ColumnsToClearOf(row);
        if (columns.Count == 0)
            return PrivateFilingClearOutcome.NotFiled;

        var names = string.Join(",", columns);
        if (VersionOf(row) is not { } version)
        {
            logger.LogWarning(PrivateFilingNotClearedEvent,
                "[PRIVATE-FILING] Private message {CommunicationId} holds filing columns ({Columns}) but its version was not read; " +
                "nothing was written, and the next run retries.", row.Id, names);
            return PrivateFilingClearOutcome.Faulted;
        }

        // The row as the clear leaves it, judged by the join's and the unfile's own rule: anything still filing it (a column this
        // list does not name) is logged; the listed columns are still cleared.
        var after = RowAfterChange(
            row, SetColumnsOf(row, PrivateFilingColumns).ToDictionary(c => c, _ => (EntityReference?)null, StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, EntityReference>(), row.GetAttributeValue<EntityReference>(ThreadLookup)?.Id);
        if (WhyFiledUnderARecord(after) is { } stillFiled)
        {
            logger.LogError(PrivateFilingNotClearedEvent,
                "[PRIVATE-FILING] Private message {CommunicationId}: after clearing {Columns}, {Reason} through a column the filing " +
                "list does not name.", row.Id, names, stillFiled);
        }

        var fields = columns.ToDictionary(c => c, _ => (object)DBNull.Value, StringComparer.OrdinalIgnoreCase);
        try
        {
            await dataverse.UpdateIfRowVersionMatchesAsync(
                CommunicationTable, row.Id, version.ToString(System.Globalization.CultureInfo.InvariantCulture), fields, ct)
                .ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            logger.LogWarning(PrivateFilingNotClearedEvent,
                "[PRIVATE-FILING] Private message {CommunicationId} holds filing columns ({Columns}) but changed after it was read; " +
                "nothing was written, and the next run retries.", row.Id, names);
            return PrivateFilingClearOutcome.VersionMismatch;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(PrivateFilingNotClearedEvent, ex,
                "[PRIVATE-FILING] Private message {CommunicationId} holds filing columns ({Columns}); clearing them failed, and the " +
                "next run retries.", row.Id, names);
            return PrivateFilingClearOutcome.Faulted;
        }

        logger.LogWarning(PrivateFilingClearedEvent,
            "[PRIVATE-FILING] Private message {CommunicationId} held filing columns set outside the BFF ({Columns}); they were " +
            "cleared. A private message is never filed.", row.Id, names);
        return PrivateFilingClearOutcome.Cleared;
    }

    /// <summary>A <c>sprk_communication</c> row that is a private message (<see cref="PrivateContextColumns.IsPrivate"/>, the one
    /// predicate).</summary>
    private static bool IsPrivateCommunication(Entity row) =>
        string.Equals(row.LogicalName, CommunicationTable, StringComparison.OrdinalIgnoreCase)
        && row.Id != Guid.Empty
        && PrivateContextColumns.IsPrivate(row);

    /// <summary>What <see cref="ClearPrivateFilingAsync"/> clears on <paramref name="row"/>: the <see cref="PrivateFilingColumns"/>
    /// and <see cref="PrivateDisplayColumns"/> it holds a value in.</summary>
    private static IReadOnlyList<string> ColumnsToClearOf(Entity row) =>
        SetColumnsOf(row, PrivateFilingColumns).Concat(SetColumnsOf(row, PrivateDisplayColumns)).ToArray();

    /// <summary>The <paramref name="columns"/> <paramref name="row"/> holds a value in: a lookup to a non-empty id, non-blank text,
    /// or any other value.</summary>
    private static IReadOnlyList<string> SetColumnsOf(Entity row, IReadOnlyList<string> columns) =>
        columns.Where(c => row.Attributes.TryGetValue(c, out var value) && value switch
        {
            null => false,
            EntityReference reference => reference.Id != Guid.Empty,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true,
        }).ToArray();

    /// <summary>The thread's type and default flag, the two columns task 198 narrows on. A fault propagates to the caller.</summary>
    private static async Task<Entity?> ReadThreadAsync(IGenericEntityService dataverse, Guid threadId, CancellationToken ct)
    {
        var query = new QueryExpression(DirectMessageParticipantShares.ThreadTable)
        {
            ColumnSet = new ColumnSet(DirectMessageParticipantShares.ThreadTypeColumn, DirectMessageParticipantShares.DefaultThreadColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(DirectMessageParticipantShares.ThreadTable + "id", ConditionOperator.Equal, threadId);
        return (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
    }

    /// <summary>The message, read whole; <c>null</c> when it is not there, or (<c>Faulted</c>, logged) could not be read.</summary>
    private async Task<(Entity? Message, bool Faulted)> ReadMessageAsync(Guid communicationId, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(CommunicationTable) { ColumnSet = new ColumnSet(true), TopCount = 1 };
            query.Criteria.AddCondition(CommunicationTable + "id", ConditionOperator.Equal, communicationId);
            return ((await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault(), false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Message {CommunicationId} could not be read for its Direct owner step.", communicationId);
            return (null, true);
        }
    }

    /// <summary>Step 7: each content row that had the message's previous owner follows it, each in its own write.</summary>
    /// <param name="messageFilingBefore">#3880 (uac-r2 F1): set only on an unfile of a communication read from its row as a Message:
    /// the records it was filed to before the unfile. A filed row follows only when <see cref="FollowsTheMessagesFiling"/>;
    /// <c>null</c>: every filed row keeps its owner.</param>
    private async Task MoveContentRowsAsync(
        Guid communicationId, EntityReference previousOwner, Guid teamId, IReadOnlySet<(string Table, Guid Id)>? messageFilingBefore,
        CancellationToken ct)
    {
        foreach (var (table, lookup) in RestrictedFilingShareBar.ContentRows)
        {
            IReadOnlyList<Entity> rows;
            try
            {
                var query = new QueryExpression(table)
                {
                    ColumnSet = new ColumnSet(new[] { OwnerColumn, VersionColumn }.Concat(RecordLookupsOf(table))
                        .Concat(string.Equals(table, DocumentTable, StringComparison.OrdinalIgnoreCase)
                            ? EmailDocumentFilingMirror.FilingLinkColumns.Append(lookup).Append(SourceTypeColumn)
                            : [])
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray()),
                    TopCount = RestrictedFilingShareBar.MaxRowsPerTable,
                };
                query.Criteria.AddCondition(lookup, ConditionOperator.Equal, communicationId);
                rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.ToList() ?? [];
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogError(ContentRowNotMovedEvent, ex,
                    "Message {CommunicationId} moved to team {TeamId}, but its {Table} rows could not be read; they stay where they are.",
                    communicationId, teamId, table);
                continue;
            }

            if (rows.Count >= RestrictedFilingShareBar.MaxRowsPerTable)
            {
                _logger.LogError(ContentRowNotMovedEvent,
                    "Message {CommunicationId} moved to team {TeamId}; its {Table} read reached its cap of {Cap}, so rows beyond it stay " +
                    "where they are.", communicationId, teamId, table, RestrictedFilingShareBar.MaxRowsPerTable);
            }

            foreach (var row in rows)
            {
                if (row.Id == Guid.Empty
                    || row.GetAttributeValue<EntityReference>(OwnerColumn) is not { } owner
                    || owner.Id != previousOwner.Id
                    || !string.Equals(owner.LogicalName, previousOwner.LogicalName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // A row filed under a record is that record's, not the message's: it keeps its owner. #3880 (uac-r2 F1): except
                // the unfiled Message's own attachment still holding only records the message was filed to before the unfile (the
                // mirror clears the record it left later, and that re-file keeps the owner it finds). One filed anywhere else, or
                // linked to an email, keeps its owner: the source type alone never moves a row.
                if (IsFiledUnderARecord(row) && !FollowsTheMessagesFiling(table, lookup, row, communicationId, messageFilingBefore))
                {
                    _logger.LogInformation(
                        "Message {CommunicationId} moved to team {TeamId}; its {Table} row {RowId} is filed under a record and keeps its owner.",
                        communicationId, teamId, table, row.Id);
                    continue;
                }

                var fault = VersionOf(row) is { } version
                    ? await WriteDirectTeamOwnerAsync(table, row.Id, version, teamId, ct).ConfigureAwait(false)
                    : "its version could not be read";
                if (fault is not null)
                {
                    _logger.LogError(ContentRowNotMovedEvent,
                        "Message {CommunicationId} moved to team {TeamId}, but its {Table} row {RowId} stays where it is ({Fault}).",
                        communicationId, teamId, table, row.Id, fault);
                }
            }
        }
    }

    /// <summary>
    /// The tables a content row may also link to and still be the message's own content: communications, documents and file
    /// versions are content, not a record the row is filed under.
    /// </summary>
    private static readonly HashSet<string> ContentTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_communication", "sprk_document", "sprk_fileversion",
    };

    /// <summary>
    /// The lookups of a content table that can file its row under a record: its lineage lookups
    /// (<see cref="SecureChildLineage.Children"/>), and for a document every record link (<see cref="DocumentLinkFields.All"/>, which
    /// also names the service request the lineage leaves out), each to an ownership-parent table that is not content.
    /// </summary>
    private static IEnumerable<string> RecordLookupsOf(string table) =>
        SecureChildLineage.Children[table].Lookups
            .Select(l => (Column: l.Key, Target: l.Value))
            .Concat(string.Equals(table, "sprk_document", StringComparison.OrdinalIgnoreCase)
                ? DocumentLinkFields.All.Select(f => (Column: f.LogicalName, Target: f.TargetEntityLogicalName))
                : [])
            .Where(l => !ContentTables.Contains(l.Target)
                        && Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsOwnershipParent(l.Target))
            .Select(l => l.Column)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// #3880 (uac-r2 F1): whether the filed content <paramref name="row"/> follows an unfiled Message although it is filed under a
    /// record. Only when all hold: <paramref name="messageFilingBefore"/> is set (the caller read the communication from its row as a
    /// Message) and not empty; the row is a document linked by <paramref name="lookup"/> (<c>sprk_relatedcommunication</c>) to
    /// <paramref name="communicationId"/> and is a Message Attachment
    /// (<see cref="Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeMessageAttachment"/>; that column is not
    /// field-secured, so it only narrows); and every record it is filed to — every filing link
    /// (<see cref="EmailDocumentFilingMirror.FiledRecordsOf"/>) and every ownership parent that is not content — is one the message
    /// was filed to before the unfile. One re-filed on its own anywhere else keeps its owner.
    /// </summary>
    private static bool FollowsTheMessagesFiling(
        string table, string lookup, Entity row, Guid communicationId, IReadOnlySet<(string Table, Guid Id)>? messageFilingBefore)
    {
        if (messageFilingBefore is not { Count: > 0 } prior
            || !string.Equals(table, DocumentTable, StringComparison.OrdinalIgnoreCase)
            || row.GetAttributeValue<EntityReference>(lookup)?.Id != communicationId
            || row.GetAttributeValue<OptionSetValue>(SourceTypeColumn)?.Value
                != Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeMessageAttachment)
        {
            return false;
        }

        var filed = EmailDocumentFilingMirror.FiledRecordsOf(row)
            .Concat(Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ParentsOf(row)
                .Where(p => !ContentTables.Contains(p.EntityLogicalName))
                .Select(p => EmailDocumentFilingMirror.PriorFiling.KeyOf(p.EntityLogicalName, p.RecordId)))
            .ToHashSet();
        return filed.Count > 0 && filed.All(prior.Contains);
    }

    /// <summary>
    /// #3880 (uac-r2 F1): the records <paramref name="communication"/> (as read before an unfile) is filed to, through its typed
    /// regarding lookups (<see cref="EmailDocumentFilingMap.FilingOf"/> over <see cref="Engine.RegardingFieldMap.All"/>, the
    /// mirror's own reading of a prior filing), as (lower-case table, id).
    /// </summary>
    internal static IReadOnlySet<(string Table, Guid Id)> MessageFilingOf(Entity communication)
    {
        ArgumentNullException.ThrowIfNull(communication);
        return EmailDocumentFilingMap.FilingOf(communication, Engine.RegardingFieldMap.All)
            .Select(r => EmailDocumentFilingMirror.PriorFiling.KeyOf(r.LogicalName, r.Id))
            .ToHashSet();
    }

    /// <summary>#3880 (uac-r2 F1): whether <paramref name="communicationId"/>'s row reads as a Message. <c>false</c> when it does
    /// not, does not come back, or cannot be read (the narrower answer: its filed rows keep their owner).</summary>
    private async Task<bool> IsAMessageAsync(Guid communicationId, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(CommunicationTable) { ColumnSet = new ColumnSet(TypeColumn), TopCount = 1 };
            query.Criteria.AddCondition(CommunicationTable + "id", ConditionOperator.Equal, communicationId);
            var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
            return row is not null && WhyNotAMessage(row) is null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Communication {CommunicationId}: its type could not be read; its filed content rows keep their owner.", communicationId);
            return false;
        }
    }

    /// <summary><c>true</c> when the content row names a record it is filed under (any ownership parent that is not content).</summary>
    private static bool IsFiledUnderARecord(Entity row) =>
        Sprk.Bff.Api.Services.Dataverse.RecordOwnershipContext.ParentsOf(row).Any(p => !ContentTables.Contains(p.EntityLogicalName));

    /// <summary><see cref="WriteDirectTeamOwnerAsync"/>'s answer when the row's version is no longer the one it was read at.</summary>
    private const string RowChangedSinceRead = "the row changed after it was read; nothing was written";

    /// <summary>
    /// THE owner write of this class: the row to the Direct team, owner only, conditional on <paramref name="version"/>, then the
    /// owner-change eviction (once per attempt that may have landed) and a read-back. <c>null</c> when the row reads back as owned
    /// by the team; otherwise what went wrong. Never throws for a Dataverse fault.
    /// </summary>
    private async Task<string?> WriteDirectTeamOwnerAsync(string table, Guid id, long version, Guid teamId, CancellationToken ct)
    {
        var owner = new Dictionary<string, object> { [OwnerColumn] = new EntityReference("team", teamId) };
        string? writeFault = null;
        try
        {
            await _dataverse.UpdateIfRowVersionMatchesAsync(
                table, id, version.ToString(System.Globalization.CultureInfo.InvariantCulture), owner, ct).ConfigureAwait(false);
        }
        catch (System.Data.DBConcurrencyException)
        {
            return RowChangedSinceRead;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            writeFault = ex.Message;
        }

        await EvictOwnerChangeAsync(table, id).ConfigureAwait(false);
        return await ReadBackAsync(table, id, teamId, writeFault, ct).ConfigureAwait(false);
    }

    private async Task EvictOwnerChangeAsync(string table, Guid id)
    {
        if (_cacheInvalidator is null || !SecureChildLineage.Children.TryGetValue(table, out var lineage))
            return;
        try
        {
            await _cacheInvalidator.InvalidateRecordOwnerChangeAsync(table, lineage.EntitySet, id, EvictionReason, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Evicting the caches after re-owning {Table} {Id} failed; the TTLs are the backstop.", table, id);
        }
    }

    private async Task<string?> ReadBackAsync(string table, Guid id, Guid teamId, string? writeFault, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(OwningTeamColumn), TopCount = 1 };
            query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
            var after = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
            if (after?.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id is { } owningTeam && owningTeam == teamId)
                return null;
            return writeFault is null ? "the write was accepted but did not read back" : $"Dataverse refused the write ({writeFault})";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return writeFault is null ? $"the read-back failed ({ex.Message})" : $"Dataverse refused the write ({writeFault})";
        }
    }
}

/// <summary>
/// A Direct join whose grant ran (<see cref="DirectMessageOwnerStep.GrantAtJoinAsync"/>), waiting for its owner part
/// (<see cref="DirectMessageOwnerStep.OwnDirectAfterContentAsync"/>). Only the step makes one, so the owner part always follows a grant.
/// </summary>
public sealed class DirectOwnerJoin
{
    internal DirectOwnerJoin(Guid communicationId, ThreadAssignment assignment)
    {
        CommunicationId = communicationId;
        Assignment = assignment;
    }

    /// <summary>The message that joined.</summary>
    public Guid CommunicationId { get; }

    /// <summary>The join's assignment (its thread and its Direct audience).</summary>
    public ThreadAssignment Assignment { get; }
}

/// <summary>
/// Who reads a Direct-team-owned message with no pair, for one send: decided once, by the join's grant
/// (<see cref="DirectThreadAccessService.GrantMessageAccessAsync"/>), and only completed by the later grants of that send, which never
/// read the thread again. Carried by <see cref="ThreadAssignment.JoinReaders"/>.
/// </summary>
/// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="ThreadAssignment"/> carries the audience the join fixed,
/// not the people in it. (2) Extension — it is carried by that assignment, so the grant's signature does not change. (3) Cost of doing
/// nothing — a grant that failed for one person at the join is not made again by the same send, and a send cannot tell that its
/// message's readers were never read.</remarks>
internal sealed class DirectJoinReaders
{
    /// <summary>The join's grant has run; what it learned no longer changes.</summary>
    internal bool Decided { get; private set; }

    /// <summary>The people to hold Read on the message. <c>null</c>: not decided, not readable, or the message names a pair.</summary>
    internal IReadOnlyList<Guid>? Users { get; private set; }

    /// <summary>The message names a pair: its readers are its sender and recipient, and the share job repairs them.</summary>
    internal bool Pair { get; private set; }

    /// <summary>The message's readers are known.</summary>
    internal bool Known => Pair || Users is not null;

    /// <summary>The first answer stands; a later one changes nothing.</summary>
    internal void Decide(IReadOnlyList<Guid>? users, bool pair = false)
    {
        if (Decided)
            return;
        (Decided, Users, Pair) = (true, users, pair);
    }
}

/// <summary>Piece 3b: what an unfile does with a communication's owner (<see cref="DirectMessageOwnerStep.DecideUnfileAsync"/>).</summary>
public enum DirectUnfileVerdict
{
    /// <summary>It keeps its owner: not an eligible Direct message, or the Direct owner rule is off. The record ownership resolver then decides it (#2722).</summary>
    KeepOwner,

    /// <summary>An eligible Direct message, and the Direct team resolved: it returns to the Direct team after the write.</summary>
    ToDirectTeam,

    /// <summary>An eligible Direct message, and the Direct team is configured in a way that cannot be used: the unfile is refused.</summary>
    Refused,

    /// <summary>An eligible Direct message, and the lookup or its thread could not be read: the unfile is refused, try again.</summary>
    Unavailable,
}

/// <summary>Piece 3b: <see cref="DirectMessageOwnerStep.DecideUnfileAsync"/>'s answer.</summary>
/// <param name="Verdict">What the unfile does.</param>
/// <param name="Refusal">With <see cref="DirectUnfileVerdict.Refused"/>, the lookup's stable refusal code.</param>
/// <param name="Fault">With <see cref="DirectUnfileVerdict.Unavailable"/>, the fault.</param>
public sealed record DirectUnfileDecision(DirectUnfileVerdict Verdict, string? Refusal = null, Exception? Fault = null)
{
    internal static readonly DirectUnfileDecision KeepOwner = new(DirectUnfileVerdict.KeepOwner);
    internal static readonly DirectUnfileDecision ToDirectTeam = new(DirectUnfileVerdict.ToDirectTeam);

    internal static DirectUnfileDecision Refused(string refusal) => new(DirectUnfileVerdict.Refused, refusal);

    internal static DirectUnfileDecision Unavailable(Exception fault) => new(DirectUnfileVerdict.Unavailable, Fault: fault);
}

/// <summary>
/// Piece 3b: carried on a written unfile's answer (<see cref="RecordOwnerResolution.DirectUnfile"/>): the message returns to the
/// Direct message owner team (<see cref="DirectMessageOwnerStep.AfterReparentAsync"/>).
/// </summary>
/// <param name="ThreadId">The Direct thread the message sits in after the unfile; its participants are granted.</param>
/// <param name="LeavesSecureOwner">The message was owned in the Secure Record business unit before the unfile: its content rows are
/// moved by the secure-child reconcile, not by the step.</param>
public sealed record DirectUnfileDue(Guid ThreadId, bool LeavesSecureOwner)
{
    /// <summary>#3880 (uac-r2 F1): the records the message was filed to before the unfile, as the re-file read it
    /// (<see cref="DirectMessageOwnerStep.MessageFilingOf"/>); an attachment of it still holding only these follows it. Empty: none
    /// follows while it is filed under a record. Compared as a set.</summary>
    public IReadOnlySet<(string Table, Guid Id)> MessageFilingBefore { get; init; } = new HashSet<(string Table, Guid Id)>();

    /// <inheritdoc/>
    public bool Equals(DirectUnfileDue? other) =>
        other is not null && ThreadId == other.ThreadId && LeavesSecureOwner == other.LeavesSecureOwner
        && MessageFilingBefore.SetEquals(other.MessageFilingBefore);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(ThreadId, LeavesSecureOwner, MessageFilingBefore.Count);
}

/// <summary>
/// uac-r2 task 197a (#2722, round 90 decision): carried on a written unfile's answer
/// (<see cref="RecordOwnerResolution.UnfiledContentFollows"/>) when a communication that is not a Direct message moved from
/// <paramref name="PreviousOwnerTeamId"/> to its creator's team <paramref name="TeamId"/>: its content rows that had the previous
/// owner follow it, through the Direct move's own content step (<see cref="DirectMessageOwnerStep.AfterReparentAsync"/>).
/// </summary>
/// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="DirectUnfileDue"/> carries the Direct move, whose
/// content step this reuses. (2) Extension — that record means "return to the Direct team, grant the pair"; this one names only the
/// two teams the content rows move between, and the writers already hand every answer to the step. (3) Cost of doing nothing — the
/// message's attachments, participants and review logs stay with the matter team after the message moves.</remarks>
/// <param name="PreviousOwnerTeamId">The team that owned the communication before the unfile; only content rows it owns move.</param>
/// <param name="TeamId">The team the communication was settled to.</param>
public sealed record UnfiledContentMove(Guid PreviousOwnerTeamId, Guid TeamId)
{
    /// <summary>#3880 (uac-r2 F1): the records the communication was filed to before the unfile
    /// (<see cref="DirectMessageOwnerStep.MessageFilingOf"/>). Used only when the communication reads as a Message: an attachment of
    /// it still holding only these follows it. Compared as a set.</summary>
    public IReadOnlySet<(string Table, Guid Id)> MessageFilingBefore { get; init; } = new HashSet<(string Table, Guid Id)>();

    /// <inheritdoc/>
    public bool Equals(UnfiledContentMove? other) =>
        other is not null && PreviousOwnerTeamId == other.PreviousOwnerTeamId && TeamId == other.TeamId
        && MessageFilingBefore.SetEquals(other.MessageFilingBefore);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(PreviousOwnerTeamId, TeamId, MessageFilingBefore.Count);
}

/// <summary>fm task 056: what <see cref="DirectMessageOwnerStep.ClearPrivateFilingAsync"/> did with a row.</summary>
public enum PrivateFilingClearOutcome
{
    /// <summary>Not a private message: nothing written.</summary>
    NotPrivate,

    /// <summary>A private message holding no filing column: nothing written.</summary>
    NotFiled,

    /// <summary>The filing columns it held were cleared in one conditional update.</summary>
    Cleared,

    /// <summary>The row changed after it was read: nothing written; the next run retries.</summary>
    VersionMismatch,

    /// <summary>Its version was not read, or the update failed: logged; the next run retries.</summary>
    Faulted,
}

/// <summary>The pre-send check of a Message filed under no record (<see cref="DirectMessageOwnerStep.CheckBeforeSendAsync"/>).</summary>
public sealed record DirectOwnerSendCheck(bool CanSend, bool IsTransient, string? RefusalCode)
{
    /// <summary>Send: the Direct team resolved.</summary>
    public static readonly DirectOwnerSendCheck Proceed = new(true, false, null);

    /// <summary>Do not send, try again: the lookup could not read Dataverse.</summary>
    public static readonly DirectOwnerSendCheck Unavailable = new(false, true, DirectOwnerSendUnavailableCode);

    /// <summary>The stable code of <see cref="Unavailable"/>.</summary>
    public const string DirectOwnerSendUnavailableCode = "sdap.communication.direct_owner_team.unavailable";

    /// <summary>Do not send: the Direct message owner team is not configured, or is configured in a way that cannot be used.</summary>
    public static DirectOwnerSendCheck Refused(string refusalCode) => new(false, false, refusalCode);
}
