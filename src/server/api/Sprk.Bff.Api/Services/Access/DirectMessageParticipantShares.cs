// unified-access-control-r2 task 198 Part C (coordinator rulings 2026-11-09): the durable re-grant of a Direct 1:1 message owned by
// the Direct-message owner team (fm task 054a). The team has no members, so the participants' own shares are the only way anyone
// reads such a message.
//
// Component Justification (CLAUDE.md §11):
//   (1) Existing — DirectThreadAccessService.GrantMessageAccessAsync grants the participants once, at the join, best-effort;
//       SecureChildShareSynchronizer keeps SECURE children's shares equal to their root's; RestrictedFilingShareBar removes
//       barred users' shares on a filed communication. None of them repairs a Direct-team-owned message whose grant did not land,
//       whose content rows appeared after the grant, or that returned to the Direct team (unfiled, or out of secure).
//   (2) Extension — It reuses the live grant's audience rule (fix round 1 R2: the message's BFF-stamped sprk_sentby and
//       sprk_directrecipient, ParticipantsOf), the ONE
//       Direct-team check (moved here from DirectThreadAccessService, which now calls it), the ONE Secure check
//       (SecureChildShareSynchronizer.IsSecureOwnerTeamAsync), the ONE eligibility rule (RestrictedFilingShareBar.
//       EligibleForGrantAsync over InternalShareEndpoints.IsBarredOnRestricted) and the one share seam. It is not a method of
//       DirectThreadAccessService because its two callers (the step every re-file runs, SecureChildReconciler.AfterRefileAsync,
//       and the two-minute share job, SecureChildShareReconciliationJob) read the message's own state rather than a join, and
//       they hold the probe and user reader it needs; constructing it from what they hold keeps it out of DI.
//   (3) Cost of doing nothing — a failed or skipped participant grant on a Direct-team-owned message leaves that participant
//       (the sender included) unable to read the message, with nothing that ever retries it; after an unfile or a secure exit
//       the participants hold no share at all, and the anchor record's grantees keep theirs.
//
// Placement (bff-extensions.md; ADR-052): BFF domain code, no DI registration, no package, no endpoint; its scheduled host is the
// EXISTING SecureChildShareReconciliationJob (ADR-036 IScheduledJob) — no new job or BackgroundService.

using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Access;

/// <summary>
/// Keeps a Direct-team-owned message readable by EXACTLY its participants: Read on the message and on its content rows the same
/// team owns, for every participant the Restricted bar allows; and on the message and its files (its attachment rows and its
/// documents typed Message Attachment), no direct user share for anyone else (the anchor record's grantees an unfile leaves behind,
/// or #4501 the readers its files were shared with before). A linked document of another type keeps its shares. Idempotent: it
/// writes only the difference it reads.
/// </summary>
/// <remarks>
/// <para><b>The audience is a record of the pair only the BFF writes.</b> (1) The message must be owned by the Direct-message
/// owner team — an owner only the BFF assigns, on a row whose owner team has no members, so no participant holds more than Read
/// on it. (2) Fix round 1 R2: the participants are the message's own <c>sprk_sentby</c> and <c>sprk_directrecipient</c>, read
/// by name in the same row read as the owner (<see cref="ParticipantsOf"/>): exactly two distinct, non-empty <c>systemuser</c>
/// ids. A message with no such pair is read by the people it is shared with, fixed at its join: this class adds nobody to it,
/// grants its content rows to those readers, and revokes only a share of a user flagged external that the predicate below does not
/// allow (<see cref="GrantContentToMessageReadersAsync"/>; a later stamp moves <c>modifiedon</c> and the share job lists the message
/// again). There is no fallback to the thread's owner or shares. (3) The message's thread (its
/// <c>sprk_communicationthread</c> lookup), its <c>sprk_threadtype</c> (Direct) and <c>sprk_isdefaultthread</c> (not the per-user
/// master thread) only NARROW: a message with no thread, a thread that is not Direct, or the master thread, grants nothing. A
/// disabled participant is not granted (settled), and does not stop the other's grant.</para>
/// <para><b>Fail closed, every unknown retried.</b> Whether the owner is the Direct team, or the Secure team, that cannot be told:
/// nothing is written and the outcome is incomplete. A Secure answer is the synchronizer's alone: nothing is written. A user the
/// flag read does not return, a user-flag fault, an undecidable Restricted value, a capped or faulted content-row read, a share
/// read or grant fault, or an unconfirmed revoke: the outcome is incomplete. The share job carries an incomplete message to its next
/// run; nothing is ever granted beyond the participants.</para>
/// <para><b>Flagged participants (uac-r2 task 197b; owner option B, design §5).</b> A participant whose stored
/// <c>sprk_isexternal</c> is <c>true</c> (or whose flag the user read did not return: never granted) is granted a row only when THE
/// external visibility predicate (<see cref="AppOnlyExternalVisibility"/>, the 191h seam) allows it
/// (<see cref="DecideForDirectParticipantsAsync"/>). A Hidden row (065 internal-only, a thread not Open, a Never table such as the
/// email review log, a Restricted or tainted parent) is not granted and the flagged participant's existing share on it is revoked;
/// an undecidable row is not granted (retried when a later read may answer it). A message positively owned by the Direct team is filed under no record by
/// definition, so its closure reaches no root: for its own named participants only, "undecided only because no root" counts as
/// allowed. Flagged participants keep Direct messaging; the NoRoot exemption is participant-scoped. Unflagged participants are
/// unchanged and never ask the predicate.</para>
/// </remarks>
internal sealed class DirectMessageParticipantShares
{
    internal const string CommunicationTable = "sprk_communication";
    internal const string ThreadTable = "sprk_communicationthread";
    private const string AttachmentTable = "sprk_communicationattachment";
    private const string DocumentTable = "sprk_document";

    /// <summary>The message's thread lookup (the same column the thread filing sweep reads).</summary>
    internal const string ThreadLookup = "sprk_communicationthread";

    internal const string ThreadTypeColumn = "sprk_threadtype";
    internal const string DefaultThreadColumn = "sprk_isdefaultthread";

    /// <summary>Fix round 1 R2: the message's sender, a lookup to <c>systemuser</c> the BFF stamps (fm task 054).</summary>
    internal const string SentByColumn = "sprk_sentby";

    /// <summary>Fix round 1 R2: the Direct message's recipient, a lookup to <c>systemuser</c> the BFF stamps (fm task 054a).</summary>
    internal const string DirectRecipientColumn = "sprk_directrecipient";

    /// <summary>
    /// The ONE row read of the message: its owner, its thread and its participant pair, each selected by name. An attribute the
    /// SDK does not return reads as absent, which names no participant (nothing granted or revoked): it fails safe.
    /// </summary>
    internal static readonly string[] MessageColumns = ["owningteam", ThreadLookup, SentByColumn, DirectRecipientColumn];

    private const string SystemUserTable = "systemuser";

    /// <summary><c>sprk_communicationthread.sprk_threadtype</c> Direct (task 004 schema).</summary>
    internal const int ThreadTypeDirect = 100000001;

    private const int ReadMask = 1;
    private const string ReadAccessRights = "ReadAccess";
    private const string LogPrefix = "[DIRECT-SHARES]";

    /// <summary>The content rows of a Direct message its readers need — the set the live grant and the Restricted bar use.</summary>
    internal static IReadOnlyList<(string Table, string MessageLookup)> ContentRows => RestrictedFilingShareBar.ContentRows;

    /// <summary>Bounds each content-row read of one message (a capped read is logged and reported incomplete).</summary>
    internal const int MaxRowsPerTable = RestrictedFilingShareBar.MaxRowsPerTable;

    private readonly IGenericEntityService _dataverse;
    private readonly IDataverseRecordShareService? _shares;
    private readonly DirectMessageOwnerTeam? _directTeam;
    private readonly IConfiguration _configuration;
    private readonly RestrictedFilingShareBar _bar;
    private readonly AppOnlyExternalVisibility? _visibility;
    private readonly ILogger _logger;

    // One Secure answer per team per instance: the share job builds one instance per run, the re-file step one per call.
    private readonly Dictionary<Guid, (bool? Secure, string? Undetermined)> _secureByTeam = new();

    /// <param name="dataverse">Reads (app-only).</param>
    /// <param name="shares">The one share seam. <c>null</c>: nothing can be read or written (incomplete).</param>
    /// <param name="directTeam">fm 054a's Direct-message owner team lookup. <c>null</c>: a message not listed by the job with the
    /// team's id cannot be decided (incomplete, nothing written).</param>
    /// <param name="configuration">The Secure Record settings (the Secure check).</param>
    /// <param name="probe">Which columns a table has (the Restricted bar's filing walk).</param>
    /// <param name="webApi">The user-flag read (the Restricted bar).</param>
    /// <param name="logger">The caller's logger.</param>
    /// <param name="visibility">uac-r2 task 197b: THE external visibility predicate (the 191h seam) for flagged participants.
    /// <c>null</c>: no flagged participant is granted (incomplete, retried) and none is revoked; unflagged participants are
    /// unaffected. The share job passes it; the re-file step (task 197a's file) does not yet, so the job grants within its
    /// two-minute run.</param>
    internal DirectMessageParticipantShares(
        IGenericEntityService dataverse,
        IDataverseRecordShareService? shares,
        DirectMessageOwnerTeam? directTeam,
        IConfiguration configuration,
        CoreAncestorResolver.EntityColumnProbe? probe,
        DataverseWebApiClient? webApi,
        ILogger logger,
        AppOnlyExternalVisibility? visibility = null)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _shares = shares;
        _directTeam = directTeam;
        _visibility = visibility;
        _bar = new RestrictedFilingShareBar(dataverse, probe, shares, webApi, logger);
    }

    /// <summary>What one reconcile of one message decided.</summary>
    internal enum Status
    {
        /// <summary>Not owned by the Direct team (user-owned, another team, or not found): nothing is this class's.</summary>
        NotDirect,

        /// <summary>Owned by the Secure team: the synchronizer's alone.</summary>
        Secure,

        /// <summary>Whether it is Direct- or Secure-owned, or who its participants are, cannot be told now: nothing written.</summary>
        Unknown,

        /// <summary>Direct-owned, but it names no audience: no thread, a thread that is not Direct, the per-user master thread, or
        /// (fix round 1 R2) no valid stamped pair. Nobody is granted on the message; with no pair its content rows are granted to
        /// the message's readers and the hidden shares of users flagged external are revoked
        /// (<see cref="GrantContentToMessageReadersAsync"/>), and only that may be incomplete.</summary>
        NoAudience,

        /// <summary>Direct-owned and reconciled (see <see cref="Outcome.Complete"/>).</summary>
        Reconciled,
    }

    /// <summary>What one reconcile did.</summary>
    /// <param name="Status">What was decided.</param>
    /// <param name="Granted">Grants made: (table, row, user).</param>
    /// <param name="Revoked">Confirmed revokes on the message: users.</param>
    /// <param name="Complete">Nothing was left undecided, unwritten or unconfirmed; <c>false</c> = retry the message.</param>
    /// <param name="Detail">Why, when not reconciled.</param>
    /// <param name="HiddenRevoked">uac-r2 task 197b: confirmed revokes of a flagged participant's share on a row the predicate
    /// hides (with no pair: of any flagged user's): (table, row, user). <c>null</c>: none.</param>
    /// <param name="FilesRevoked">#4501: confirmed revokes of a non-participant's share on the message's files: (table, row, user).
    /// <c>null</c>: none.</param>
    internal sealed record Outcome(
        Status Status, IReadOnlyList<(string Table, Guid RowId, Guid UserId)> Granted, IReadOnlyList<Guid> Revoked, bool Complete,
        string? Detail = null, IReadOnlyList<(string Table, Guid RowId, Guid UserId)>? HiddenRevoked = null,
        IReadOnlyList<(string Table, Guid RowId, Guid UserId)>? FilesRevoked = null)
    {
        internal static Outcome Settled(Status status, string? detail = null) => new(status, [], [], true, detail);

        internal static Outcome Retry(string detail) => new(Status.Unknown, [], [], false, detail);
    }

    // ── The ONE Direct-team check (task 198 Part B rule Q5; K3) ─────────────────────────────────────────────────────

    /// <summary>
    /// K3 (fm's review): a resolution names <paramref name="owner"/> only when it IS resolved and both ids are non-empty and equal.
    /// A refusal carries no id, so it never matches any owner, <see cref="Guid.Empty"/> included.
    /// </summary>
    internal static bool Matches(DirectMessageOwnerTeamResolution resolution, Guid owner) =>
        resolution is not null
        && resolution.IsResolved
        && resolution.TeamId is { } team && team != Guid.Empty
        && owner != Guid.Empty
        && team == owner;

    /// <summary>
    /// THE one check that <paramref name="owningTeam"/> is the Direct-message owner team. <c>true</c>: it is; <c>false</c>: it is
    /// not; <c>null</c>: it cannot be told, and the caller grants nothing (and is retried).
    /// <list type="bullet">
    /// <item>An empty id: <c>false</c> (no team).</item>
    /// <item>The team's own row proves it is not the Direct team (<see cref="DirectMessageOwnerTeam.CannotBeDirectOwnerTeamAsync"/>):
    /// <c>false</c>. Its <c>false</c> is "not proven", never "safe": the full resolution decides.</item>
    /// <item>Resolved: <c>true</c> exactly when <see cref="Matches"/>.</item>
    /// <item>Refused as <see cref="DirectMessageOwnerTeamRefusal.NotConfigured"/> with no fault: <c>false</c> (no Direct team can
    /// exist, and fm's writer assigns none).</item>
    /// <item>Any other refusal, or a fault (in the one-row check or the resolution): <c>null</c>.</item>
    /// </list>
    /// </summary>
    internal static async Task<bool?> IsDirectOwnerTeamAsync(
        IGenericEntityService dataverse, DirectMessageOwnerTeam lookup, Guid owningTeam, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(lookup);
        if (owningTeam == Guid.Empty)
            return false;

        // Fix round 1 R1(a): the team's own row decides first. The Direct team is a named, non-default Owner team, so a
        // default team (every business unit's, the owner of ordinary records) or an Access/Group team is never it — settled
        // with no lookup read, so a lookup that faults or refuses can never turn an ordinary record's message into "unknown".
        // A fault here is not an answer: the lookup decides.
        try
        {
            var query = new QueryExpression("team") { ColumnSet = new ColumnSet("isdefault", "teamtype"), TopCount = 1, NoLock = true };
            query.Criteria.AddCondition("teamid", ConditionOperator.Equal, owningTeam);
            var team = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
            if (team is not null
                && (team.GetAttributeValue<bool?>("isdefault") == true
                    || (team.GetAttributeValue<OptionSetValue>("teamtype") is { } type && type.Value != SecureRecordOwnerTeam.OwnerTeamType)))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Team {TeamId}'s own row could not be read; the Direct-message lookup decides.", owningTeam);
        }

        try
        {
            if (await lookup.CannotBeDirectOwnerTeamAsync(owningTeam, ct).ConfigureAwait(false))
                return false;

            var direct = await lookup.ResolveDirectMessageOwnerTeamAsync(ct).ConfigureAwait(false);
            if (direct.IsResolved)
                return Matches(direct, owningTeam);
            if (direct.IsNotConfigured && direct.Fault is null)
                return false;
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Whether team {TeamId} is the Direct-message owner team could not be read; treated as unknown.", owningTeam);
            return null;
        }
    }

    // ── The reconcile ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The step after a re-file (<see cref="SecureChildReconciler.AfterRefileAsync(string, Guid, Func{Task{bool}}, CancellationToken)"/>):
    /// a message that is now Direct-team-owned (unfiled back to the Direct team, from an ordinary or a secure record) has its
    /// participants granted and every other user's direct share on it revoked. Any other message is left as it is. Never throws
    /// (cancellation aside).
    /// </summary>
    internal Task<Outcome> AfterRefileAsync(Guid communicationId, CancellationToken ct) =>
        ReconcileAsync(communicationId, listedDirectTeam: null, ct);

    /// <summary>
    /// Reconciles one message. <paramref name="listedDirectTeam"/> is the RESOLVED Direct team the share job listed it under (its
    /// owner is re-read and compared by id); <c>null</c> asks the one Direct-team check. Never throws (cancellation aside).
    /// </summary>
    internal async Task<Outcome> ReconcileAsync(Guid communicationId, Guid? listedDirectTeam, CancellationToken ct)
    {
        try
        {
            return await ReconcileCoreAsync(communicationId, listedDirectTeam, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "{Prefix} {Table} {Id}: the participant reconcile faulted; it is retried.", LogPrefix, CommunicationTable,
                communicationId);
            return Outcome.Retry("the reconcile faulted");
        }
    }

    private async Task<Outcome> ReconcileCoreAsync(Guid communicationId, Guid? listedDirectTeam, CancellationToken ct)
    {
        // ── 1. The message: its owner, its thread and its participant pair, in one read ──
        var message = await ReadRowAsync(CommunicationTable, communicationId, MessageColumns, ct).ConfigureAwait(false);
        if (message is null)
            return Outcome.Settled(Status.NotDirect, "not found");

        // User-owned (a Direct message from before fm 054a, unfiled inbound email, …): unchanged.
        if (message.GetAttributeValue<EntityReference>("owningteam")?.Id is not { } owner || owner == Guid.Empty)
            return Outcome.Settled(Status.NotDirect, "user-owned");

        // ── 2. Is the owner the Direct team? ──
        bool? direct;
        if (listedDirectTeam is { } listed && listed != Guid.Empty)
            direct = owner == listed;
        else if (_directTeam is null)
            return Outcome.Retry("no Direct-team lookup is available");
        else
            direct = await IsDirectOwnerTeamAsync(_dataverse, _directTeam, owner, _logger, ct).ConfigureAwait(false);

        if (direct == false)
            return Outcome.Settled(Status.NotDirect, "owned by another team");
        if (direct is null)
        {
            _logger.LogWarning("{Prefix} {Table} {Id}: whether its owner team is the Direct-message owner team cannot be determined; " +
                "nothing is granted now, and it is retried.", LogPrefix, CommunicationTable, communicationId);
            return Outcome.Retry("the Direct team cannot be determined");
        }

        // ── 3. Secure is never granted here ──
        var (secure, undetermined) = await SecureOfAsync(owner, ct).ConfigureAwait(false);
        if (secure == true)
            return Outcome.Settled(Status.Secure);
        if (secure is null)
        {
            _logger.LogWarning("{Prefix} {Table} {Id}: whether its owner team is the Secure Record team cannot be determined ({Reason}); " +
                "nothing is granted now, and it is retried.", LogPrefix, CommunicationTable, communicationId, undetermined);
            return Outcome.Retry("the Secure team cannot be determined");
        }

        if (_shares is null)
            return Outcome.Retry("no share seam is available");

        // ── 4. The thread only NARROWS: it must be a Direct thread that is not the per-user master thread ──
        // Fix round 1 R2: the thread supplies no participant (its owner and shares are not read).
        if (message.GetAttributeValue<EntityReference>(ThreadLookup)?.Id is not { } threadId || threadId == Guid.Empty)
            return NoAudience(communicationId, "it has no thread");

        var thread = await ReadRowAsync(ThreadTable, threadId, [ThreadTypeColumn, DefaultThreadColumn], ct).ConfigureAwait(false);
        if (thread is null)
            return NoAudience(communicationId, "its thread was not found");
        if (thread.GetAttributeValue<OptionSetValue>(ThreadTypeColumn)?.Value != ThreadTypeDirect)
            return NoAudience(communicationId, "its thread is not a Direct thread");
        if (thread.GetAttributeValue<bool?>(DefaultThreadColumn) == true)
            return NoAudience(communicationId, "its thread is the per-user master thread");

        // ── 5. The audience: the message's own stamped pair, from the row read in step 1 ──
        var derived = ParticipantsOf(message);
        if (derived.Participants is not { } participants)
        {
            // No pair: the message's readers are the people it is shared with, fixed at its join. Nobody is added to it here, and
            // only a share of a user flagged external that is hidden from them is revoked; its content rows are granted to those
            // readers. A later stamp (a repair, fm 054c's backfill) moves modifiedon and the share job lists the message again.
            return await GrantContentToMessageReadersAsync(
                communicationId, owner, derived.NoPair ?? "it names no pair", ct, revokeHidden: true).ConfigureAwait(false);
        }

        // ── 6. Who may be granted: the Restricted bar; a disabled participant is not granted (and not retried) ──
        var eligibility = await _bar.EligibilityForGrantAsync(communicationId, participants.ToList(), excludeDisabled: true, ct)
            .ConfigureAwait(false);
        var eligible = eligibility.Eligible.ToHashSet();
        var complete = eligibility.Complete;

        // uac-r2 197b: the participants the user read returned flagged external (eligible or not: a Hidden row revokes theirs too).
        var flagged = participants.Where(eligibility.FlaggedExternal.Contains).ToHashSet();

        // ── 7. The rows: the message, then its content rows the Direct team owns ──
        var rows = new List<(string Table, string EntitySet, Guid Id)>
        {
            (CommunicationTable, SecureChildLineage.Children[CommunicationTable].EntitySet, communicationId),
        };
        var (contentRows, files, contentComplete) = await ReadContentRowsAsync(communicationId, owner, ct).ConfigureAwait(false);
        rows.AddRange(contentRows.Select(r => (r.Table, SecureChildLineage.Children[r.Table].EntitySet, r.Id)));
        complete &= contentComplete;

        // ── 7b. uac-r2 197b: THE predicate decides every row for the flagged participants (one call; unflagged never ask) ──
        // Bound (i'): the message is positively recognized as an unfiled Direct message (the same recognition as the live grant)
        // whose stamped pair is the pair step 5 read; only participants are decided here (bound iii). A recognition read that
        // faults is retried; a message that is not recognized is decided without the exemption.
        IReadOnlyDictionary<(string Table, Guid Id), FlaggedAnswer>? answers = null;
        if (flagged.Count > 0)
        {
            var (recognition, recognitionFaulted) = await ReadRecognitionAsync(_dataverse, communicationId, _logger, ct).ConfigureAwait(false);
            if (recognitionFaulted)
                return Outcome.Retry("whether it is an unfiled Direct message could not be read");
            answers = await DecideForDirectParticipantsAsync(_visibility, communicationId, rows.Select(r => (r.Table, r.Id)).ToList(),
                directPairRecognized: recognition is not null && recognition.Pair.SetEquals(participants), _logger, ct).ConfigureAwait(false);
        }

        FlaggedAnswer AnswerFor(string table, Guid id) =>
            answers is not null && answers.TryGetValue((table, id), out var answer) ? answer : FlaggedAnswer.Defer;

        var granted = new List<(string Table, Guid RowId, Guid UserId)>();
        var revoked = new List<Guid>();
        var hiddenRevoked = new List<(string Table, Guid RowId, Guid UserId)>();
        var filesRevoked = new List<(string Table, Guid RowId, Guid UserId)>();
        foreach (var (table, entitySet, id) in rows)
        {
            // A flagged participant is granted this row only on a Grant answer; a deferred one is retried, a withheld one settled.
            var rowAnswer = flagged.Count > 0 ? AnswerFor(table, id) : FlaggedAnswer.Grant;
            var rowEligible = eligible.Where(u => !flagged.Contains(u) || rowAnswer == FlaggedAnswer.Grant).ToList();
            if (rowAnswer == FlaggedAnswer.Defer && eligible.Any(flagged.Contains))
                complete = false;

            // Fix round 1 R5: the message may have been re-filed (re-owned) since step 1. Its owner is read again right before
            // its own grant, and again before its revokes; a changed or unreadable owner writes nothing more and is retried.
            if (table == CommunicationTable && !await OwnerUnchangedAsync(communicationId, owner, "grant", ct).ConfigureAwait(false))
                return Outcome.Retry("the message's owner changed before its grant");

            IReadOnlyList<DataversePrincipalAccess> access;
            try
            {
                access = await _shares.GetPrincipalAccessOrThrowAsync(table, id, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                complete = false;
                _logger.LogWarning(ex, "{Prefix} {Table} {RowId} (of {Communication} {Id}): its shares could not be read; it is retried.",
                    LogPrefix, table, id, CommunicationTable, communicationId);
                continue;
            }

            // 198 pass 2 F1 (content rows) and 198 fix round (the message row itself): the row is granted, then its owner is read
            // back by id; a row no longer owned by exactly this Direct team (a filing into a Secure or Restricted record between
            // the message's pre-check above and the grant), or one whose owner cannot be read, has every grant ATTEMPTED here
            // revoked and is retried. Never anyone but an eligible participant; a share held before the call is never revoked.
            var (rowGranted, rowComplete) = await GrantContentRowAndConfirmAsync(_dataverse, _shares, table, id, owner,
                rowEligible, access, communicationId, _logger, ct).ConfigureAwait(false);
            granted.AddRange(rowGranted.Select(user => (table, id, user)));
            complete &= rowComplete;

            // uac-r2 197b review pass 2 F1: a message row that did not settle may have been re-filed between the check above and
            // its read-back. Its content rows are written only while the message is still this Direct team's (a re-owned message
            // writes nothing more and is retried, as R5 says).
            if (table == CommunicationTable && !rowComplete
                && !await OwnerUnchangedAsync(communicationId, owner, "content grants", ct).ConfigureAwait(false))
            {
                return new Outcome(Status.Unknown, granted, revoked, false, "the message's owner changed before its content grants",
                    hiddenRevoked, filesRevoked);
            }

            // uac-r2 197b: on a row the predicate HIDES, a flagged participant's existing share is revoked (whatever made it); the
            // message's owner is read again first, as before every revoke here. Never on a deferred row (remove only on a
            // positive answer, round 70), and never an unflagged user's.
            if (rowAnswer == FlaggedAnswer.Hidden)
            {
                var (ownerKept, rowRevoked) = await RevokeHiddenAsync(table, id, access, flagged, communicationId, owner, hiddenRevoked, ct)
                    .ConfigureAwait(false);
                if (!ownerKept)
                {
                    return new Outcome(Status.Unknown, granted, revoked, false, HiddenRevokeOwnerChanged, hiddenRevoked, filesRevoked);
                }

                complete &= rowRevoked;
            }

            var isFile = files.Contains((table, id));
            if (table != CommunicationTable && !isFile)
                continue;

            // On the message and its files: no direct user share for anyone who is not a participant (an unfile's anchor grantees;
            // #4501: a reader the files were shared with while another owner held the message).
            var others = DirectUsers(access).Where(u => !participants.Contains(u)).ToList();
            if (others.Count > 0 && !await OwnerUnchangedAsync(communicationId, owner, "revoke", ct).ConfigureAwait(false))
            {
                return new Outcome(Status.Unknown, granted, revoked, false, "the message's owner changed before its revokes", hiddenRevoked,
                    filesRevoked);
            }

            // A file re-owned on its own since it was listed is its new owner's: it keeps its shares, and the message is retried.
            if (others.Count > 0 && isFile
                && !await RowOwnedByAsync(_dataverse, table, id, owner, "revoke", _logger, ct).ConfigureAwait(false))
            {
                complete = false;
                continue;
            }

            foreach (var other in others)
            {
                try
                {
                    await _shares.RevokeAccessAsync(entitySet, id, DataversePrincipalRef.User(other), ct).ConfigureAwait(false);
                    var after = await _shares.GetPrincipalAccessOrThrowAsync(table, id, ct).ConfigureAwait(false);
                    if (DirectUsers(after).Contains(other))
                    {
                        complete = false;
                        _logger.LogError("{Prefix} Removing {UserId}'s share on {Table} {RowId} (of {Communication} {Id}; not a participant) " +
                            "was NOT confirmed: it is still there; it is retried.", LogPrefix, other, table, id, CommunicationTable,
                            communicationId);
                        continue;
                    }

                    if (isFile)
                        filesRevoked.Add((table, id, other));
                    else
                        revoked.Add(other);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    complete = false;
                    _logger.LogError(ex, "{Prefix} Removing {UserId}'s share on {Table} {RowId} (of {Communication} {Id}; not a participant) failed " +
                        "or could not be confirmed; it is retried.", LogPrefix, other, table, id, CommunicationTable, communicationId);
                }
            }
        }

        if (granted.Count > 0 || revoked.Count > 0 || hiddenRevoked.Count > 0 || filesRevoked.Count > 0 || !complete)
        {
            _logger.LogInformation("{Prefix} {Table} {Id}: granted {Granted} share(s) to its participants, removed {Revoked} other " +
                "user share(s), {FilesRevoked} on its files, and {HiddenRevoked} flagged participant share(s) on hidden rows; complete " +
                "{Complete}.", LogPrefix, CommunicationTable, communicationId, granted.Count, revoked.Count, filesRevoked.Count,
                hiddenRevoked.Count, complete);
        }

        return new Outcome(Status.Reconciled, granted, revoked, complete, HiddenRevoked: hiddenRevoked, FilesRevoked: filesRevoked);
    }

    /// <summary>
    /// The content rows (<see cref="ContentRows"/>) of <paramref name="communicationId"/> that the Direct team
    /// <paramref name="owner"/> owns, which of them are the message's own files (<see cref="IsMessageFile"/>), and whether every
    /// table was read in full. A faulted or capped read is logged and leaves the answer incomplete.
    /// </summary>
    private async Task<(List<(string Table, Guid Id)> Rows, HashSet<(string Table, Guid Id)> Files, bool Complete)> ReadContentRowsAsync(
        Guid communicationId, Guid owner, CancellationToken ct)
    {
        var rows = new List<(string Table, Guid Id)>();
        var files = new HashSet<(string Table, Guid Id)>(); // #4501: the message's files, which nobody but its participants keeps
        var complete = true;
        foreach (var (table, lookup) in ContentRows)
        {
            try
            {
                var columns = table == DocumentTable ? new ColumnSet(EmailDocumentClassifier.SourceTypeColumn) : new ColumnSet(false);
                var query = new QueryExpression(table) { ColumnSet = columns, TopCount = MaxRowsPerTable, NoLock = true };
                query.Criteria.AddCondition(lookup, ConditionOperator.Equal, communicationId);
                query.Criteria.AddCondition("owningteam", ConditionOperator.Equal, owner);
                var found = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities
                    .Where(e => e.Id != Guid.Empty).ToList() ?? [];
                var ids = found.Select(e => e.Id).Distinct().ToList();
                files.UnionWith(found.Where(e => IsMessageFile(table, e)).Select(e => (table, e.Id)));
                if (ids.Count >= MaxRowsPerTable)
                {
                    complete = false;
                    _logger.LogWarning("{Prefix} {Table} {Id}: the {Content} read reached its cap of {Cap}; rows beyond it are not " +
                        "granted now, and it is retried.", LogPrefix, CommunicationTable, communicationId, table, MaxRowsPerTable);
                }

                rows.AddRange(ids.Select(id => (table, id)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                complete = false;
                _logger.LogWarning(ex, "{Prefix} {Table} {Id}: its {Content} rows could not be read; they are retried.", LogPrefix,
                    CommunicationTable, communicationId, table);
            }
        }

        return (rows, files, complete);
    }

    /// <summary>
    /// A Direct-team-owned message with no stamped pair: Read on each of its content rows the same team owns
    /// (<see cref="ContentRows"/>), to the users who hold a direct Read share on the MESSAGE and pass the bars every Direct grant
    /// applies: the Restricted bar and disabled users (<see cref="RestrictedFilingShareBar.EligibilityForGrantAsync"/>), and for a
    /// user flagged external THE visibility predicate, per row, never on the no-root exemption (that is a pair's). No share on the
    /// message is added. With <paramref name="revokeHidden"/> it also revokes, by the pair reconcile's own step
    /// (<see cref="RevokeHiddenAsync"/>), each direct share a user flagged external holds on the message or one of those content rows
    /// that the predicate hides, or leaves undecided only because there is no root; a deferred one is kept and retried, and an
    /// unflagged user's share is never revoked. The send (at the join, after its content, and after its enrichment) grants only; the
    /// reconcile (the re-file step and the share job's Direct pass) revokes too. Never throws (cancellation aside); incomplete = the
    /// job retries the message.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="ReconcileAsync"/>, whose audience is the stamped
    /// pair and which revokes everyone else. (2) Extension — it is that reconcile's answer for a message with no pair, over the same
    /// listing, bars and row grant; it is callable on its own because the live grant reads its message from a join. (3) Cost of
    /// doing nothing — the readers of a message with no pair cannot open its files.</remarks>
    /// <param name="communicationId">The message.</param>
    /// <param name="directTeam">The Direct team that owns it.</param>
    /// <param name="noPair">Why it names no pair (the outcome's detail).</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="revokeHidden">Also revoke the shares of users flagged external that are hidden from them.</param>
    internal async Task<Outcome> GrantContentToMessageReadersAsync(
        Guid communicationId, Guid directTeam, string noPair, CancellationToken ct, bool revokeHidden = false)
    {
        if (_shares is null)
            return Outcome.Retry("no share seam is available");

        var (rows, _, complete) = await ReadContentRowsAsync(communicationId, directTeam, ct).ConfigureAwait(false);
        var hiddenRevoked = new List<(string Table, Guid RowId, Guid UserId)>();
        Outcome Answer(IReadOnlyList<(string Table, Guid RowId, Guid UserId)> granted, bool settled) =>
            new(Status.NoAudience, granted, [], settled, noPair, hiddenRevoked);
        if (rows.Count == 0 && !revokeHidden)
            return Answer([], complete);

        IReadOnlyList<DataversePrincipalAccess> messageAccess;
        try
        {
            messageAccess = await _shares.GetPrincipalAccessOrThrowAsync(CommunicationTable, communicationId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "{Prefix} {Table} {Id}: its readers could not be read, so its content rows are not granted now; it is " +
                "retried.", LogPrefix, CommunicationTable, communicationId);
            return Answer([], false);
        }

        var readers = messageAccess
            .Where(s => s.Principal.Kind == DataversePrincipalKind.SystemUser && (s.AccessRightsMask & ReadMask) != 0)
            .Select(s => s.Principal.Id)
            .ToHashSet();

        // For the revokes: everyone holding a direct share on the message or a content row, whether or not they read the message.
        var asked = readers.ToHashSet();
        if (revokeHidden)
        {
            asked.UnionWith(DirectUsers(messageAccess));
            foreach (var (table, id) in rows)
            {
                if (await ReadRowSharesAsync(table, id, communicationId, ct).ConfigureAwait(false) is { } held)
                    asked.UnionWith(DirectUsers(held));
                else
                    complete = false;
            }
        }

        if (asked.Count == 0)
            return Answer([], complete); // the message is shared with nobody, so neither is its content

        var eligibility = await _bar.EligibilityForGrantAsync(communicationId, asked.ToList(), excludeDisabled: true, ct).ConfigureAwait(false);
        complete &= eligibility.Complete;
        var grantable = eligibility.Eligible.Where(readers.Contains).ToList();
        var flagged = (revokeHidden ? asked : grantable.AsEnumerable()).Where(eligibility.FlaggedExternal.Contains).ToHashSet();
        var answers = flagged.Count == 0
            ? null
            : await DecideForDirectParticipantsAsync(
                _visibility, communicationId, rows, directPairRecognized: false, _logger, ct, noRootHides: revokeHidden).ConfigureAwait(false);
        FlaggedAnswer AnswerFor(string table, Guid id) =>
            answers is not null && answers.TryGetValue((table, id), out var decided) ? decided : FlaggedAnswer.Defer;

        // The decisions above took reads of their own: a message re-owned meanwhile is its new owner's path to share.
        if (!await OwnerUnchangedAsync(communicationId, directTeam, "content grants", ct).ConfigureAwait(false))
            return Answer([], false);

        var granted = new List<(string Table, Guid RowId, Guid UserId)>();
        if (revokeHidden && flagged.Count > 0)
        {
            var messageAnswer = AnswerFor(CommunicationTable, communicationId);
            if (messageAnswer == FlaggedAnswer.Defer)
                complete = false;
            if (messageAnswer == FlaggedAnswer.Hidden
                && !await RevokeRowAsync(CommunicationTable, communicationId, messageAccess).ConfigureAwait(false))
            {
                return new Outcome(Status.Unknown, granted, [], false, HiddenRevokeOwnerChanged, hiddenRevoked);
            }
        }

        foreach (var (table, id) in rows)
        {
            var answer = AnswerFor(table, id);
            if (flagged.Count > 0 && answer == FlaggedAnswer.Defer)
                complete = false;

            if (await ReadRowSharesAsync(table, id, communicationId, ct).ConfigureAwait(false) is not { } access)
            {
                complete = false;
                continue;
            }

            var (rowGranted, rowComplete) = await GrantContentRowAndConfirmAsync(_dataverse, _shares, table, id, directTeam,
                grantable.Where(u => !flagged.Contains(u) || answer == FlaggedAnswer.Grant).ToList(), access,
                communicationId, _logger, ct).ConfigureAwait(false);
            granted.AddRange(rowGranted.Select(user => (table, id, user)));
            complete &= rowComplete;

            if (revokeHidden && answer == FlaggedAnswer.Hidden && !await RevokeRowAsync(table, id, access).ConfigureAwait(false))
                return new Outcome(Status.Unknown, granted, [], false, HiddenRevokeOwnerChanged, hiddenRevoked);
        }

        if (granted.Count > 0 || hiddenRevoked.Count > 0 || !complete)
        {
            _logger.LogInformation("{Prefix} {Table} {Id} names no pair ({Reason}): granted {Granted} share(s) on its content rows to its " +
                "{Readers} reader(s) and removed {HiddenRevoked} flagged user share(s) on hidden rows; complete {Complete}.", LogPrefix,
                CommunicationTable, communicationId, noPair, granted.Count, readers.Count, hiddenRevoked.Count, complete);
        }

        return Answer(granted, complete);

        // false: the message's owner changed, and nothing more is written.
        async Task<bool> RevokeRowAsync(string table, Guid id, IReadOnlyList<DataversePrincipalAccess> access)
        {
            var (ownerKept, rowRevoked) = await RevokeHiddenAsync(table, id, access, flagged, communicationId, directTeam, hiddenRevoked, ct)
                .ConfigureAwait(false);
            complete &= rowRevoked;
            return ownerKept;
        }
    }

    /// <summary>One content row's shares; <c>null</c> (logged) when they could not be read.</summary>
    private async Task<IReadOnlyList<DataversePrincipalAccess>?> ReadRowSharesAsync(
        string table, Guid id, Guid communicationId, CancellationToken ct)
    {
        try
        {
            return await _shares!.GetPrincipalAccessOrThrowAsync(table, id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "{Prefix} {Table} {RowId} (of {Communication} {Id}): its shares could not be read; it is retried.",
                LogPrefix, table, id, CommunicationTable, communicationId);
            return null;
        }
    }

    /// <summary>#4501: a row that is one of the message's own files: an attachment row, or a document typed Message Attachment. A
    /// document of another type, or with no type, was linked by hand.</summary>
    private static bool IsMessageFile(string table, Entity row) =>
        table == AttachmentTable
        || (table == DocumentTable
            && row.GetAttributeValue<OptionSetValue>(EmailDocumentClassifier.SourceTypeColumn)?.Value
                == EmailDocumentClassifier.SourceTypeMessageAttachment);

    // ── uac-r2 task 197b: flagged participants and THE external visibility predicate ─────────────────────────────────

    /// <summary>
    /// uac-r2 task 197b bound (i'): a positively recognized unfiled Direct message: its Direct thread and its stamped pair.
    /// </summary>
    internal sealed record DirectMessageRecognition(Guid ThreadId, IReadOnlySet<Guid> Pair)
    {
        /// <summary>The same message as recognized before: the same thread and the same pair (and, by construction, unfiled).</summary>
        internal bool SameAs(DirectMessageRecognition? other) =>
            other is not null && other.ThreadId == ThreadId && other.Pair.SetEquals(Pair);
    }

    /// <summary>The columns that file a message under a record (its lineage lookups other than the thread lookup).</summary>
    internal static readonly string[] FilingColumns = SecureChildLineage.Children[CommunicationTable].LineageColumns
        .Where(c => !string.Equals(c, ThreadLookup, StringComparison.OrdinalIgnoreCase))
        .ToArray();

    /// <summary>
    /// uac-r2 task 197b bound (i') (coordinator 2026-11-12): recognizes <paramref name="communicationId"/> as an unfiled Direct
    /// message, independent of its owner. Recognized only when ALL hold, read now: the message names no filing record (none of
    /// <see cref="FilingColumns"/>); its thread is the join's Direct branch (typed Direct and carrying no typed regarding lookup,
    /// <c>ThreadResolver</c>'s audience rule) and is not the per-user master thread (the share job's step 4); and its BFF-stamped
    /// pair is valid (<see cref="ParticipantsOf"/>, the job's step 5 and the live grant's one audience rule). <c>null</c>: not
    /// recognized, or a read faulted or found nothing (logged; never the exemption). Never throws (cancellation aside).
    /// </summary>
    internal static async Task<DirectMessageRecognition?> RecognizeUnfiledDirectMessageAsync(
        IGenericEntityService dataverse, Guid communicationId, ILogger logger, CancellationToken ct) =>
        (await ReadRecognitionAsync(dataverse, communicationId, logger, ct).ConfigureAwait(false)).Recognition;

    /// <summary>
    /// #3707: whether a communication whose ONLY filing parent is its thread (<paramref name="parents"/>, from
    /// <c>ParentLineageWalk.ParentsOfAsync</c>) is filed under nothing FOR ITS ACCESS PERMISSION: the message names none of
    /// <see cref="FilingColumns"/> and its thread names none of <see cref="ThreadResolver.ThreadRegardingColumns"/>, read now.
    /// Such a thread (the per-user master thread, or a Direct thread with no anchor, whatever its pair) holds no Access
    /// Permission, so the walk would only ever give Standard; the message's own value (round 81) is its effective value.
    /// Deliberately wider than <see cref="RecognizeUnfiledDirectMessageAsync"/> (no thread-type, default-thread or pair
    /// condition), which stays the grant exemption's rule: here it can only bar more, and the reconciler only stops writing.
    /// <c>false</c> without a read when it names any other parent, or none; <c>false</c> when the message or its thread is not
    /// found (the walk decides). <c>null</c>: a read faulted (the caller decides nothing on it). For the Restricted share bar's
    /// removal and the access-permission reconciler only; every other caller of the walk keeps the thread as a parent.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): <see cref="RecognizeUnfiledDirectMessageAsync"/> is the overlap, but its
    /// pair and thread-type conditions are the grant's audience rule and would leave a master-thread message's own Restricted
    /// value overwritten with Standard; without this check the reconciler writes Standard over it and the bar keeps the shares.</remarks>
    internal static async Task<bool?> IsUnfiledForAccessPermissionAsync(
        IGenericEntityService dataverse, Guid communicationId, IReadOnlyCollection<(string Table, Guid Id)> parents, ILogger logger,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        if (parents.Count == 0 || parents.Any(p => !string.Equals(p.Table, ThreadTable, StringComparison.OrdinalIgnoreCase)))
            return false;
        try
        {
            var query = new QueryExpression(CommunicationTable)
            {
                ColumnSet = new ColumnSet(FilingColumns.Append(ThreadLookup).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition(CommunicationTable + "id", ConditionOperator.Equal, communicationId);
            var message = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
            if (message is null
                || FilingColumns.Any(c => Names(message, c))
                || message.GetAttributeValue<EntityReference>(ThreadLookup)?.Id is not { } threadId
                || threadId == Guid.Empty)
            {
                return false;
            }

            var thread = await dataverse.RetrieveAsync(ThreadTable, threadId, ThreadResolver.ThreadRegardingColumns, ct)
                .ConfigureAwait(false);
            return thread is not null && !ThreadResolver.ThreadRegardingColumns.Any(c => Names(thread, c));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Prefix} {Table} {Id}: whether it is filed under nothing could not be read.",
                LogPrefix, CommunicationTable, communicationId);
            return null;
        }
    }

    /// <summary><see cref="RecognizeUnfiledDirectMessageAsync"/>, telling a read fault (<c>Faulted</c>) from "not recognized".</summary>
    internal static async Task<(DirectMessageRecognition? Recognition, bool Faulted)> ReadRecognitionAsync(
        IGenericEntityService dataverse, Guid communicationId, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            var query = new QueryExpression(CommunicationTable)
            {
                ColumnSet = new ColumnSet(MessageColumns.Concat(FilingColumns).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition(CommunicationTable + "id", ConditionOperator.Equal, communicationId);
            var message = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
            if (message is null)
                return (null, false);
            if (FilingColumns.Any(c => Names(message, c)))
                return (null, false); // filed under a record: never the exemption
            if (message.GetAttributeValue<EntityReference>(ThreadLookup)?.Id is not { } threadId || threadId == Guid.Empty)
                return (null, false);
            if (ParticipantsOf(message).Participants is not { } pair)
                return (null, false);

            var thread = await dataverse.RetrieveAsync(
                    ThreadTable, threadId,
                    ThreadResolver.ThreadRegardingColumns.Append(ThreadTypeColumn).Append(DefaultThreadColumn).ToArray(), ct)
                .ConfigureAwait(false);
            if (thread is null
                || thread.GetAttributeValue<OptionSetValue>(ThreadTypeColumn)?.Value != ThreadTypeDirect
                || thread.GetAttributeValue<bool?>(DefaultThreadColumn) == true
                || ThreadResolver.ThreadRegardingColumns.Any(c => Names(thread, c)))
            {
                return (null, false);
            }

            return (new DirectMessageRecognition(threadId, pair), false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Prefix} {Table} {Id}: whether it is an unfiled Direct message could not be read; no participant " +
                "flagged external is granted on the no-root exemption.", LogPrefix, CommunicationTable, communicationId);
            return (null, true);
        }
    }

    /// <summary>A column names something: a lookup to a non-empty id, non-blank text, or any other value.</summary>
    internal static bool Names(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) && value switch
        {
            null => false,
            EntityReference reference => reference.Id != Guid.Empty,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true,
        };

    /// <summary>
    /// uac-r2 task 197b (limit 3, the 191c engine): the pair whose members keep a share on <paramref name="table"/>
    /// <paramref name="id"/> under the no-root exemption: the message itself, or one of its content rows
    /// (<see cref="ContentRows"/>; a content row follows its message), when that message is recognized
    /// (<see cref="RecognizeUnfiledDirectMessageAsync"/>). Empty: any other table, not recognized. <c>null</c>: a read faulted
    /// (the caller neither keeps nor removes on it).
    /// </summary>
    internal static async Task<IReadOnlySet<Guid>?> NoRootExemptPairForRowAsync(
        IGenericEntityService dataverse, string table, Guid id, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        Guid communicationId;
        if (string.Equals(table, CommunicationTable, StringComparison.OrdinalIgnoreCase))
        {
            communicationId = id;
        }
        else if (ContentRows.FirstOrDefault(c => string.Equals(c.Table, table, StringComparison.OrdinalIgnoreCase)) is { Table: not null } content)
        {
            try
            {
                var query = new QueryExpression(content.Table)
                {
                    ColumnSet = new ColumnSet(content.MessageLookup),
                    TopCount = 1,
                    NoLock = true,
                };
                query.Criteria.AddCondition(content.Table + "id", ConditionOperator.Equal, id);
                var row = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
                if (row?.GetAttributeValue<EntityReference>(content.MessageLookup) is not { } link
                    || !string.Equals(link.LogicalName, CommunicationTable, StringComparison.OrdinalIgnoreCase) || link.Id == Guid.Empty)
                {
                    return new HashSet<Guid>();
                }

                communicationId = link.Id;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "{Prefix} {Table} {Id}: its message could not be read.", LogPrefix, table, id);
                return null;
            }
        }
        else
        {
            return new HashSet<Guid>();
        }

        var (recognition, faulted) = await ReadRecognitionAsync(dataverse, communicationId, logger, ct).ConfigureAwait(false);
        return faulted ? null : recognition?.Pair ?? new HashSet<Guid>();
    }

    /// <summary>What a flagged participant may have on one row of a Direct-team-owned message.</summary>
    internal enum FlaggedAnswer
    {
        /// <summary>Not decided now, for a reason a later read may answer (no seam, a throw, a fault, a transient Undecided:
        /// <see cref="ExternalRowVisibility.MayAnswerLater"/>): no grant, no revoke, retried.</summary>
        Defer = 0,

        /// <summary>Undecided for a structural reason other than the exemption (a chain too long, a table the registry does not
        /// know, ...): no grant, no revoke, settled (a change to the row moves <c>modifiedon</c> and the job lists it again).</summary>
        Withhold,

        /// <summary>Allowed: Visible, or (bounded) undecided only because the closure reaches no root.</summary>
        Grant,

        /// <summary>A rule hides it (the row itself, or its message): no grant, and an existing share is revoked.</summary>
        Hidden,
    }

    /// <summary>
    /// uac-r2 task 197b (owner option B, coordinator bounds 2026-11-12): one call to THE predicate (<paramref name="visibility"/>,
    /// the 191h seam) over the message and its content rows, answered for a FLAGGED participant.
    /// <para><b>The participant-scoped NoRoot exemption</b> applies only when <paramref name="directPairRecognized"/> is
    /// <c>true</c>, which a caller passes only when ALL hold (coordinator, 2026-11-12, bound (i) revised to (i')): (i') the message
    /// is positively recognized as an unfiled Direct message, whoever owns it: it is on a Direct thread that is not the per-user
    /// master thread, carries a valid stamped pair (<see cref="ParticipantsOf"/>) and names no filing record
    /// (<see cref="RecognizeUnfiledDirectMessageAsync"/>; the Direct-team share job's own steps 4 and 5 are the same recognition);
    /// (ii) the predicate answers exactly no root (<see cref="ExternalRowVisibility.UndecidedOnlyForNoRoot"/>); (iii) the caller
    /// applies the answer only to a grantee in that pair. Otherwise (an unfiled ordinary email, no valid pair) NoRoot stays
    /// Undecided: no grant.</para>
    /// <para><b>The message decides its content rows:</b> a content row is Hidden when it or its message is; allowed only when its
    /// message is allowed and its own answer allows it; deferred otherwise. No separate content-row exemption.</para>
    /// <para><b>Fail closed:</b> no seam, a throw, or a faulted decision defers every row a sound rule did not hide (a Hidden row
    /// stays Hidden even in a faulted decision; a Visible one in a faulted decision is not trusted). Cancellation propagates.</para>
    /// <para><b><paramref name="noRootHides"/></b> (the reconcile of a message with no pair): exactly no root is Hidden, not
    /// Undecided, on the message and on a content row whose message is not deferred. Such a message is filed under no record, so no
    /// later read answers it.</para>
    /// </summary>
    internal static async Task<IReadOnlyDictionary<(string Table, Guid Id), FlaggedAnswer>> DecideForDirectParticipantsAsync(
        AppOnlyExternalVisibility? visibility, Guid communicationId, IReadOnlyCollection<(string Table, Guid Id)> rows,
        bool directPairRecognized, ILogger logger, CancellationToken ct, bool noRootHides = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(logger);
        var message = (Table: CommunicationTable, Id: communicationId);
        var asked = rows.Append(message).Where(r => r.Id != Guid.Empty).Distinct().ToList();
        var answers = asked.ToDictionary(r => r, _ => FlaggedAnswer.Defer);
        if (visibility is null)
        {
            logger.LogWarning("{Prefix} {Table} {Id}: no external visibility decision is available, so no participant flagged external " +
                "is granted now; it is retried.", LogPrefix, CommunicationTable, communicationId);
            return answers;
        }

        ExternalRowVisibility decision;
        try
        {
            decision = await visibility(asked, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Prefix} {Table} {Id}: the external visibility decision failed, so no participant flagged external is " +
                "granted or revoked now; it is retried.", LogPrefix, CommunicationTable, communicationId);
            return answers;
        }

        FlaggedAnswer Own((string Table, Guid Id) row)
        {
            if (!decision.IsVisible(row.Table, row.Id) && !decision.IsUndecided(row.Table, row.Id))
                return FlaggedAnswer.Hidden; // a sound rule hid it, faulted decision or not
            if (decision.Faulted)
                return FlaggedAnswer.Defer;
            if (decision.IsVisible(row.Table, row.Id)
                || (directPairRecognized && decision.UndecidedOnlyForNoRoot(row.Table, row.Id)))
            {
                return FlaggedAnswer.Grant;
            }

            return decision.MayAnswerLater(row.Table, row.Id) ? FlaggedAnswer.Defer : FlaggedAnswer.Withhold;
        }

        bool HiddenForNoRoot((string Table, Guid Id) row) => noRootHides && decision.UndecidedOnlyForNoRoot(row.Table, row.Id);

        var messageAnswer = HiddenForNoRoot(message) ? FlaggedAnswer.Hidden : Own(message);
        foreach (var row in asked)
        {
            if (row == message)
            {
                answers[row] = messageAnswer;
                continue;
            }

            var own = messageAnswer != FlaggedAnswer.Defer && HiddenForNoRoot(row) ? FlaggedAnswer.Hidden : Own(row);
            answers[row] = own == FlaggedAnswer.Hidden || messageAnswer == FlaggedAnswer.Hidden ? FlaggedAnswer.Hidden
                : messageAnswer == FlaggedAnswer.Grant ? own
                : own == FlaggedAnswer.Defer || messageAnswer == FlaggedAnswer.Defer ? FlaggedAnswer.Defer
                : FlaggedAnswer.Withhold;
        }

        if (answers.Values.Any(a => a != FlaggedAnswer.Grant))
        {
            logger.LogInformation("{Prefix} {Table} {Id}: for its participants flagged external, {Hidden} row(s) are hidden, {Deferred} " +
                "deferred and {Withheld} withheld ({Reasons}).", LogPrefix, CommunicationTable, communicationId,
                answers.Values.Count(a => a == FlaggedAnswer.Hidden), answers.Values.Count(a => a == FlaggedAnswer.Defer),
                answers.Values.Count(a => a == FlaggedAnswer.Withhold), decision.Summary(asked));
        }

        return answers;
    }

    /// <summary>The detail of an outcome that stopped at <see cref="RevokeHiddenAsync"/>'s owner check.</summary>
    private const string HiddenRevokeOwnerChanged = "the message's owner changed before a hidden-row revoke";

    /// <summary>
    /// uac-r2 task 197b: on one row hidden from users flagged external, revokes the direct share of each <paramref name="flagged"/>
    /// user holding one (<paramref name="access"/>), each confirmed and added to <paramref name="hiddenRevoked"/>. The message's owner
    /// is read again directly before the revokes. <c>OwnerKept</c> <c>false</c>: it changed or could not be read, and nothing was
    /// revoked. <c>Complete</c> <c>false</c>: a revoke failed or was not confirmed. Never throws (cancellation aside).
    /// </summary>
    private async Task<(bool OwnerKept, bool Complete)> RevokeHiddenAsync(
        string table, Guid id, IReadOnlyList<DataversePrincipalAccess> access, IReadOnlySet<Guid> flagged, Guid communicationId, Guid owner,
        List<(string Table, Guid RowId, Guid UserId)> hiddenRevoked, CancellationToken ct)
    {
        var held = DirectUsers(access).Where(flagged.Contains).ToList();
        if (held.Count == 0)
            return (true, true);
        if (!await OwnerUnchangedAsync(communicationId, owner, "hidden revoke", ct).ConfigureAwait(false))
            return (false, false);

        var complete = true;
        foreach (var user in held)
        {
            if (await RevokeAndConfirmAsync(table, SecureChildLineage.Children[table].EntitySet, id, user, communicationId, ct)
                    .ConfigureAwait(false))
                hiddenRevoked.Add((table, id, user));
            else
                complete = false;
        }

        return (true, complete);
    }

    /// <summary>uac-r2 task 197b: revokes one user's share on one row and confirms it by a strict read-back. Never throws
    /// (cancellation aside); <c>false</c> (logged) when it failed or is not confirmed.</summary>
    private async Task<bool> RevokeAndConfirmAsync(string table, string entitySet, Guid id, Guid user, Guid communicationId, CancellationToken ct)
    {
        try
        {
            await _shares!.RevokeAccessAsync(entitySet, id, DataversePrincipalRef.User(user), ct).ConfigureAwait(false);
            var after = await _shares.GetPrincipalAccessOrThrowAsync(table, id, ct).ConfigureAwait(false);
            if (!DirectUsers(after).Contains(user))
                return true;

            _logger.LogError("{Prefix} Removing flagged participant {UserId}'s share on hidden {Table} {RowId} (of {Communication} {Id}) " +
                "was NOT confirmed: it is still there; it is retried.", LogPrefix, user, table, id, CommunicationTable, communicationId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "{Prefix} Removing flagged participant {UserId}'s share on hidden {Table} {RowId} (of {Communication} {Id}) " +
                "failed or could not be confirmed; it is retried.", LogPrefix, user, table, id, CommunicationTable, communicationId);
        }

        return false;
    }

    /// <summary>
    /// Who a Direct-team-owned message's participants are. Exactly one of: <see cref="Participants"/> (the two users);
    /// <see cref="NoPair"/> (the message names no valid pair: its readers are the people it is shared with); <see cref="Unknown"/> (it could
    /// not be read: retried, nothing granted or revoked).
    /// </summary>
    internal sealed record ParticipantDerivation(IReadOnlySet<Guid>? Participants, string? Unknown, string? NoPair = null)
    {
        internal static ParticipantDerivation Of(Guid sender, Guid recipient) => new(new HashSet<Guid> { sender, recipient }, null);

        internal static ParticipantDerivation NotKnown(string reason) => new(null, reason);

        internal static ParticipantDerivation None(string reason) => new(null, null, reason);
    }

    /// <summary>
    /// THE participant rule of a Direct-team-owned message (fix round 1 R2), over the message row read with
    /// <see cref="MessageColumns"/>: its BFF-stamped <see cref="SentByColumn"/> and <see cref="DirectRecipientColumn"/>. The pair is
    /// valid only as exactly two distinct, non-empty <c>systemuser</c> ids; anything else (either one absent or empty, both equal,
    /// or a lookup to another table) is <see cref="ParticipantDerivation.None"/>. There is no fallback: the thread's owner and its
    /// shares are never a source. The live grant, the re-file step and the share job all apply this one rule.
    /// </summary>
    internal static ParticipantDerivation ParticipantsOf(Entity message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var (sender, senderProblem) = UserOf(message, SentByColumn, "sender");
        var (recipient, recipientProblem) = UserOf(message, DirectRecipientColumn, "recipient");
        if ((recipientProblem ?? senderProblem) is { } problem)
            return ParticipantDerivation.None(problem);
        if (sender is not { } from || recipient is not { } to)
        {
            return ParticipantDerivation.None(sender is null && recipient is null ? "no sender or recipient stamped"
                : recipient is null ? "no recipient stamped" : "no sender stamped");
        }

        return from == to
            ? ParticipantDerivation.None("its sender and recipient are the same user")
            : ParticipantDerivation.Of(from, to);
    }

    /// <summary>
    /// The live grant's form of <see cref="ParticipantsOf"/>: reads the message row (<see cref="MessageColumns"/>) and applies the
    /// one rule. A read that faults, or a message not found, is <see cref="ParticipantDerivation.NotKnown"/> (nothing granted; the
    /// share job retries it). Never throws (cancellation aside).
    /// </summary>
    internal static async Task<ParticipantDerivation> DeriveParticipantsAsync(
        IGenericEntityService dataverse, Guid communicationId, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        try
        {
            var query = new QueryExpression(CommunicationTable) { ColumnSet = new ColumnSet(MessageColumns), TopCount = 1, NoLock = true };
            query.Criteria.AddCondition(CommunicationTable + "id", ConditionOperator.Equal, communicationId);
            var message = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
            return message is null ? ParticipantDerivation.NotKnown("the message was not found") : ParticipantsOf(message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Prefix} {Table} {Id}: the message could not be read, so its participants are unknown.", LogPrefix,
                CommunicationTable, communicationId);
            return ParticipantDerivation.NotKnown("the message could not be read");
        }
    }

    /// <summary>
    /// The non-empty <c>systemuser</c> id a lookup names. <c>(null, null)</c>: not stamped (absent from the row, null, or an empty
    /// id). <c>(null, problem)</c>: a value that is not a lookup to <c>systemuser</c>.
    /// </summary>
    private static (Guid? Id, string? Problem) UserOf(Entity row, string column, string role)
    {
        if (!row.Attributes.TryGetValue(column, out var value) || value is null)
            return (null, null);
        if (value is not EntityReference reference || !string.Equals(reference.LogicalName, SystemUserTable, StringComparison.OrdinalIgnoreCase))
            return (null, $"its {role} is not a system user");
        return reference.Id == Guid.Empty ? (null, null) : (reference.Id, null);
    }

    /// <summary>
    /// Fix round 1 R5: <c>true</c> when the message is still owned by <paramref name="owner"/>; <c>false</c> (logged) when it is
    /// not, is gone, or cannot be read. Never throws (cancellation aside).
    /// </summary>
    internal static Task<bool> OwnerUnchangedAsync(
        IGenericEntityService dataverse, Guid communicationId, Guid owner, string step, ILogger logger, CancellationToken ct) =>
        RowOwnedByAsync(dataverse, CommunicationTable, communicationId, owner, step, logger, ct);

    /// <summary>
    /// <c>true</c> when the row of <paramref name="table"/> is owned by exactly <paramref name="owner"/>, compared by id;
    /// <c>false</c> (logged) when it is not, is gone, or cannot be read. Never throws (cancellation aside).
    /// </summary>
    /// <param name="ownerColumn">The lookup <paramref name="owner"/> is compared with: <c>owningteam</c>, or <c>owninguser</c> for a
    /// user-owned row (#4501).</param>
    internal static async Task<bool> RowOwnedByAsync(
        IGenericEntityService dataverse, string table, Guid id, Guid owner, string step, ILogger logger, CancellationToken ct,
        string ownerColumn = "owningteam")
    {
        try
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(ownerColumn), TopCount = 1, NoLock = true };
            query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
            var now = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault()
                ?.GetAttributeValue<EntityReference>(ownerColumn)?.Id;
            if (now is { } current && current != Guid.Empty && current == owner)
                return true;

            logger.LogWarning("{Prefix} {Table} {Id}: its owner changed before its {Step} (was {Owner}, now {Now}); nothing more is " +
                "written, and it is retried.", LogPrefix, table, id, step, owner, now);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Prefix} {Table} {Id}: its owner could not be read again before its {Step}; nothing more is written, " +
                "and it is retried.", LogPrefix, table, id, step);
            return false;
        }
    }

    /// <summary>
    /// 198 pass 2 F1: grants Read on one content row of a Direct message (198 fix round: or on the message row itself, the same
    /// grant-then-confirm) to the <paramref name="participants"/> that hold no share on
    /// it (<paramref name="existingShares"/>, read by the caller), then reads the row's owner back by id. When it is no longer exactly
    /// <paramref name="directTeam"/> (a filing into a Secure or Restricted record re-owned it between the listing and the grant), or
    /// cannot be read, every grant ATTEMPTED here is revoked (a share held before the call is never touched) and the answer is
    /// incomplete, so the caller retries the message. Grant-then-confirm, not check-then-grant: a re-own that lands after the
    /// read-back lands after the grant too, so the re-owning path (the Secure synchronizer, the Restricted bar) sees the grant.
    /// <para>198 fix round K1: a grant that throws may still have committed (a timeout after the server applied it), so every
    /// ATTEMPTED user counts: the read-back runs whenever one was attempted, and its undo covers them all (each held no share at all
    /// before the grant, K2, so revoking it removes only what this call may have added). The undo runs in a
    /// <c>finally</c> on its own short token (<see cref="UndoTimeout"/>), so a cancellation after a grant does not skip it; the
    /// caller's cancellation still propagates after it.</para>
    /// <para>198 fix round K2: only a participant holding NO share on the row is granted, so the undo never removes a share held
    /// before the call. A participant already holding Read needs nothing. A participant holding a share without Read (Write only,
    /// for example) is not granted Read on this path at all (granting it and then never revoking it would leave Read on a row the
    /// read-back may find Secure): logged, and the row is incomplete, so it is retried.</para>
    /// Never throws (cancellation aside).
    /// </summary>
    /// <param name="participants">The participants who may be granted (the caller applied the Restricted bar).</param>
    /// <param name="existingShares">The row's shares, read strictly by the caller BEFORE this call. A share read that faults is never
    /// "no shares": the caller grants nothing and does not call this.</param>
    /// <param name="ownerColumn">The lookup <paramref name="directTeam"/> is confirmed in; <c>owninguser</c> for a row owned by the user
    /// <paramref name="directTeam"/> then names (#4501).</param>
    /// <returns>The users granted and kept, and whether the row is settled.</returns>
    internal static async Task<(IReadOnlyList<Guid> Granted, bool Complete)> GrantContentRowAndConfirmAsync(
        IGenericEntityService dataverse, IDataverseRecordShareService shares, string table, Guid rowId, Guid directTeam,
        IReadOnlyCollection<Guid> participants, IReadOnlyList<DataversePrincipalAccess> existingShares, Guid communicationId,
        ILogger logger, CancellationToken ct, string ownerColumn = "owningteam")
    {
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(existingShares);
        var entitySet = SecureChildLineage.Children[table].EntitySet;
        var holders = DirectUsers(existingShares);
        var readers = existingShares
            .Where(s => s.Principal.Kind == DataversePrincipalKind.SystemUser && (s.AccessRightsMask & ReadMask) != 0)
            .Select(s => s.Principal.Id)
            .ToHashSet();
        var complete = true;
        var users = new List<Guid>();
        foreach (var participant in participants.Distinct())
        {
            if (readers.Contains(participant))
                continue;
            if (holders.Contains(participant))
            {
                complete = false;
                logger.LogWarning("{Prefix} {UserId} holds a share without Read on {Table} {RowId} (of {Communication} {Id}); Read is not " +
                    "granted on this path and that share is never revoked here; it is retried.", LogPrefix, participant, table, rowId,
                    CommunicationTable, communicationId);
                continue;
            }

            users.Add(participant);
        }

        var attempted = new List<Guid>();
        var granted = new List<Guid>();
        var confirmed = false;
        try
        {
            foreach (var user in users)
            {
                ct.ThrowIfCancellationRequested();
                attempted.Add(user); // before the call: a grant that throws may still have committed
                try
                {
                    await shares.GrantAccessAsync(entitySet, rowId, DataversePrincipalRef.User(user), ReadAccessRights, ct).ConfigureAwait(false);
                    granted.Add(user);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    complete = false;
                    logger.LogWarning(ex, "{Prefix} Granting {UserId} Read on {Table} {RowId} (of {Communication} {Id}) failed; it is " +
                        "retried.", LogPrefix, user, table, rowId, CommunicationTable, communicationId);
                }
            }

            confirmed = attempted.Count == 0
                || await RowOwnedByAsync(dataverse, table, rowId, directTeam, "grant read-back", logger, ct, ownerColumn).ConfigureAwait(false);
            if (confirmed)
                return (granted, complete);
        }
        finally
        {
            if (!confirmed && attempted.Count > 0)
                await UndoAttemptedGrantsAsync(shares, entitySet, table, rowId, attempted, communicationId, logger).ConfigureAwait(false);
        }

        return ([], false);
    }

    /// <summary>198 fix round K1: bounds the undo of an unconfirmed content-row grant, which runs on its own token.</summary>
    internal static readonly TimeSpan UndoTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 198 fix round K1: revokes every attempted grant on a content row whose owner was not confirmed as the Direct team, or whose
    /// grant or read-back was cancelled. Runs on its own token (<see cref="UndoTimeout"/>), never the caller's, and never throws: it
    /// runs in a <c>finally</c>, so a fault here must not replace the caller's exception.
    /// </summary>
    private static async Task UndoAttemptedGrantsAsync(
        IDataverseRecordShareService shares, string entitySet, string table, Guid rowId, IReadOnlyList<Guid> attempted,
        Guid communicationId, ILogger logger)
    {
        using var undo = new CancellationTokenSource(UndoTimeout);
        foreach (var user in attempted)
        {
            try
            {
                await shares.RevokeAccessAsync(entitySet, rowId, DataversePrincipalRef.User(user), undo.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{Prefix} {Table} {RowId} (of {Communication} {Id}) is not confirmed as the Direct team's, and removing " +
                    "the Read attempted for {UserId} failed; the owning path's own reconcile removes it.", LogPrefix, table, rowId,
                    CommunicationTable, communicationId, user);
            }
        }
    }

    private Task<bool> OwnerUnchangedAsync(Guid communicationId, Guid owner, string step, CancellationToken ct) =>
        OwnerUnchangedAsync(_dataverse, communicationId, owner, step, _logger, ct);

    private Outcome NoAudience(Guid communicationId, string reason)
    {
        _logger.LogWarning("{Prefix} {Table} {Id} is owned by the Direct-message owner team, but {Reason}; no one is granted.",
            LogPrefix, CommunicationTable, communicationId, reason);
        return Outcome.Settled(Status.NoAudience, reason);
    }

    /// <summary>The ONE Secure check for a team, asked once per team per instance (an unknown is not remembered past it).</summary>
    private async Task<(bool? Secure, string? Undetermined)> SecureOfAsync(Guid team, CancellationToken ct)
    {
        if (_secureByTeam.TryGetValue(team, out var known))
            return known;

        (bool? Secure, string? Undetermined) answer;
        try
        {
            answer = await SecureChildShareSynchronizer.IsSecureOwnerTeamAsync(_dataverse, _configuration, team, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "{Prefix} Whether team {TeamId} is the Secure Record team could not be read.", LogPrefix, team);
            answer = (null, "the Secure Record team could not be read");
        }

        _secureByTeam[team] = answer;
        return answer;
    }

    private async Task<Entity?> ReadRowAsync(string table, Guid id, string[] columns, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns), TopCount = 1, NoLock = true };
        query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities.FirstOrDefault();
    }

    /// <summary>The system users holding a direct share with any right (a zero mask carries none).</summary>
    private static HashSet<Guid> DirectUsers(IReadOnlyList<DataversePrincipalAccess> access) =>
        access.Where(s => s.Principal.Kind == DataversePrincipalKind.SystemUser && s.AccessRightsMask != 0)
            .Select(s => s.Principal.Id)
            .ToHashSet();
}
