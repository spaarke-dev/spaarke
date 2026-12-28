using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>What <see cref="ApplicationDecisionRecord.CheckAsync"/> says of a record.</summary>
internal enum ApplicationDecisionRecordAnswer
{
    /// <summary>Not decided now: an identity the answer depends on could not be looked up. Never treated as trusted; a retry may answer.</summary>
    Unavailable = 0,

    /// <summary>The application wrote it, and only the application changed it.</summary>
    Trusted,

    /// <summary>Another identity created it, or none is stated.</summary>
    OtherCreator,

    /// <summary>It was created on behalf of someone.</summary>
    CreatedOnBehalf,

    /// <summary>The last change was made by an identity that is not the application's, or on behalf of someone.</summary>
    ChangedByAnother,

    /// <summary>Not decided, because no BFF identity is configured or none has a user in the environment, and no look-up failed. A reader treats it as
    /// <see cref="Unavailable"/> and logs <see cref="ApplicationDecisionRecord.NoBffIdentityCode"/>: a retry answers only after the configuration or
    /// the environment is corrected.</summary>
    NoBffIdentity,
}

/// <summary>
/// The identities <see cref="ApplicationDecisionRecord"/> compares with: the Ontology writer's, and the BFF's application users'. Each is looked up when a
/// record needs it, and once: an answer is kept, a failed look-up included, so one instance serves the records of one read or batch and is then dropped.
/// </summary>
/// <param name="entities">Looks the BFF's application users up, as the application.</param>
/// <param name="ontologyWriter">The Ontology writer's <c>systemuserid</c> (<see cref="DecisionRecordWriter.WriterUserIdAsync"/>).</param>
/// <param name="bffApplicationIds">The BFF's application ids from the server's configuration
/// (<see cref="RecordContainerResolver.BffApplicationIdsFrom"/>). Empty: no BFF identity is known.</param>
internal sealed class ApplicationRecordIdentities(
    IGenericEntityService entities, Func<CancellationToken, Task<Guid>> ontologyWriter, IReadOnlySet<Guid> bffApplicationIds)
{
    private readonly IGenericEntityService _entities = entities ?? throw new ArgumentNullException(nameof(entities));
    private readonly Func<CancellationToken, Task<Guid>> _ontologyWriter = ontologyWriter ?? throw new ArgumentNullException(nameof(ontologyWriter));
    private readonly Dictionary<Guid, (bool Looked, Guid? User)> _applicationUsers = [];
    private bool _writerAsked;
    private Guid? _writer;

    /// <summary>The BFF's application ids.</summary>
    internal IReadOnlySet<Guid> BffApplicationIds { get; } = bffApplicationIds ?? throw new ArgumentNullException(nameof(bffApplicationIds));

    /// <summary>The Ontology writer, or null when it could not be looked up. Throws only for the caller's own cancellation.</summary>
    internal async Task<Guid?> OntologyWriterAsync(CancellationToken ct)
    {
        if (!_writerAsked)
        {
            _writer = await ApplicationDecisionRecord.KnownAsync(_ontologyWriter, ct).ConfigureAwait(false);
            _writerAsked = true;
        }

        return _writer;
    }

    /// <summary>The one user of a BFF application id (<see cref="ApplicationDecisionRecord.ApplicationUserAsync"/>).</summary>
    internal async Task<(bool Looked, Guid? User)> ApplicationUserAsync(Guid applicationId, CancellationToken ct)
    {
        if (!_applicationUsers.TryGetValue(applicationId, out var user))
            _applicationUsers[applicationId] = user = await ApplicationDecisionRecord.ApplicationUserAsync(applicationId, _entities, ct).ConfigureAwait(false);
        return user;
    }
}

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a (uac-r2 ruling, 2026-12-23): THE check that a Decision Record (<c>sprk_decisionrecord</c>) was written by
/// the application and changed by nobody else, for every reader that acts on such a record. It decides three things: who created it, that it was
/// created on behalf of nobody, and who changed it last. The reader adds only its own action code, subject and id.
/// </summary>
/// <remarks>
/// <para><b>Who created it.</b> The Ontology writer (<see cref="DecisionRecordWriter.WriterUserIdAsync"/>), or the one identity the reader passes as
/// its accepted creator; always on behalf of nobody.</para>
/// <para><b>Who changed it last.</b> The Ontology writer, or one of the BFF's application users, on behalf of nobody. The BFF gives a record a new
/// owner when its family is made secure or opened again, so a changed modified time alone says nothing. The BFF has two application users (its app
/// registration's and its managed identity's): their application ids come from the server's configuration
/// (<see cref="RecordContainerResolver.BffApplicationIdsFrom"/>), never from a request, and each is looked up as a <c>systemuser</c> only when the
/// answer depends on it.</para>
/// <para><b>An identity that is not known</b> never makes a record trusted. The creator cannot be looked up, or a BFF identity could not be looked up
/// and the last change is by nobody known: <see cref="ApplicationDecisionRecordAnswer.Unavailable"/>. An application id that is not configured, or that
/// has no user in the environment, is not a failed look-up: when that leaves no BFF identity at all, the answer is
/// <see cref="ApplicationDecisionRecordAnswer.NoBffIdentity"/>. Neither is an answer about the record.</para>
/// <para><b>What it rests on.</b> Nobody but the application may hold Write on the table: a role that grants it would make the last-change check the
/// only protection. A System Administrator can change a record without this check noticing (for example by changing it as one of these identities);
/// that is accepted for every record of this kind. Enforced by: <c>SignalWriterRoleGuardTests</c> (no role in the source holds Write) and
/// <c>DecisionRecordUpdateGuardTests</c> (the BFF changes only the owner and the core record columns of a stored record).</para>
/// <para><b>Logs nothing</b>; the reader logs its own code, and <see cref="NoBffIdentityCode"/> for that answer (ADR-015: ids and codes). Pure apart from the look-ups; no DI registration.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="WriterCreatedRecord"/>, the creator rule as conditions of a query.
/// Extension: it has no form for a row that was read, knows no BFF identity, and its many queries must keep selecting by creator only. Cost of doing
/// nothing: the reinstatement's record, the renewal's record and the rules engine would each keep their own copy, and a family made secure would make
/// its records unusable.</para>
/// </remarks>
internal static class ApplicationDecisionRecord
{
    internal const string ModifiedByColumn = "modifiedby";
    internal const string ModifiedOnBehalfByColumn = "modifiedonbehalfby";

    /// <summary>The one log code every reader uses for <see cref="ApplicationDecisionRecordAnswer.NoBffIdentity"/>.</summary>
    internal const string NoBffIdentityCode = "application_decision_record.no_bff_identity";

    private const string UserTable = "systemuser";
    private const string UserIdColumn = "systemuserid";

    /// <summary>The columns the check reads; a reader adds them to its query.</summary>
    internal static readonly string[] Columns =
    [
        DecisionRecordWriter.CreatedByColumn, WriterCreatedRecord.CreatedOnBehalfByColumn, ModifiedByColumn, ModifiedOnBehalfByColumn,
    ];

    /// <summary>Checks <paramref name="record"/>, read with <see cref="Columns"/>. Throws only for the caller's own cancellation.</summary>
    /// <param name="entities">Looks the BFF's application users up, as the application.</param>
    /// <param name="ontologyWriter">The Ontology writer's <c>systemuserid</c> (<see cref="DecisionRecordWriter.WriterUserIdAsync"/>).</param>
    /// <param name="bffApplicationIds">The BFF's application ids from the server's configuration
    /// (<see cref="RecordContainerResolver.BffApplicationIdsFrom"/>). Empty: no BFF identity is known.</param>
    /// <param name="acceptedCreator">For a reader whose records another identity than the Ontology writer creates: that identity's <c>systemuserid</c>.
    /// It is accepted as the creator only.</param>
    internal static Task<ApplicationDecisionRecordAnswer> CheckAsync(
        Entity record, IGenericEntityService entities, Func<CancellationToken, Task<Guid>> ontologyWriter, IReadOnlySet<Guid> bffApplicationIds,
        CancellationToken ct, Func<CancellationToken, Task<Guid>>? acceptedCreator = null) =>
        CheckAsync(record, new ApplicationRecordIdentities(entities, ontologyWriter, bffApplicationIds), ct, acceptedCreator);

    /// <summary>The same check for one of several records of a batch: <paramref name="identities"/> looks each identity up once for all of them.</summary>
    /// <param name="acceptedCreator">As above.</param>
    internal static async Task<ApplicationDecisionRecordAnswer> CheckAsync(
        Entity record, ApplicationRecordIdentities identities, CancellationToken ct, Func<CancellationToken, Task<Guid>>? acceptedCreator = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(identities);

        // What the row itself decides, whoever the identities are.
        if (record.GetAttributeValue<EntityReference>(WriterCreatedRecord.CreatedOnBehalfByColumn) is not null)
            return ApplicationDecisionRecordAnswer.CreatedOnBehalf;
        if (UserIn(record, DecisionRecordWriter.CreatedByColumn) is not { } creator)
            return ApplicationDecisionRecordAnswer.OtherCreator;
        if (record.GetAttributeValue<EntityReference>(ModifiedOnBehalfByColumn) is not null || UserIn(record, ModifiedByColumn) is not { } changer)
            return ApplicationDecisionRecordAnswer.ChangedByAnother;

        if (await identities.OntologyWriterAsync(ct).ConfigureAwait(false) is not { } writer)
            return ApplicationDecisionRecordAnswer.Unavailable;
        var expected = writer;
        if (acceptedCreator is not null)
        {
            if (await KnownAsync(acceptedCreator, ct).ConfigureAwait(false) is not { } accepted)
                return ApplicationDecisionRecordAnswer.Unavailable;
            expected = accepted;
        }

        if (creator != expected)
            return ApplicationDecisionRecordAnswer.OtherCreator;
        return changer == writer
            ? ApplicationDecisionRecordAnswer.Trusted
            : await ChangedByTheBffAsync(changer, identities, ct).ConfigureAwait(false);
    }

    /// <summary>The answer for a last change that is not the Ontology writer's.</summary>
    private static async Task<ApplicationDecisionRecordAnswer> ChangedByTheBffAsync(
        Guid changer, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        var known = 0;
        var failed = false;
        foreach (var applicationId in identities.BffApplicationIds)
        {
            var (looked, user) = await identities.ApplicationUserAsync(applicationId, ct).ConfigureAwait(false);
            if (user == changer)
                return ApplicationDecisionRecordAnswer.Trusted;
            failed |= !looked;
            known += user is null ? 0 : 1;
        }

        if (failed)
            return ApplicationDecisionRecordAnswer.Unavailable;
        return known == 0 ? ApplicationDecisionRecordAnswer.NoBffIdentity : ApplicationDecisionRecordAnswer.ChangedByAnother;
    }

    /// <summary>The one user of <paramref name="applicationId"/>. Looked false: the look-up failed or was not clear. Looked true with no user: the
    /// environment has none.</summary>
    internal static async Task<(bool Looked, Guid? User)> ApplicationUserAsync(Guid applicationId, IGenericEntityService entities, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(UserTable) { ColumnSet = new ColumnSet(UserIdColumn), TopCount = 2, NoLock = true };
            query.Criteria.AddCondition(RecordContainerResolver.ApplicationIdColumn, ConditionOperator.Equal, applicationId);
            return (await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities switch
            {
                { Count: 0 } => (true, null),
                { Count: 1 } users when users[0].Id != Guid.Empty => (true, users[0].Id),
                _ => (false, null),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (false, null);
        }
    }

    /// <summary>The identity, or null when it could not be looked up.</summary>
    internal static async Task<Guid?> KnownAsync(Func<CancellationToken, Task<Guid>> identity, CancellationToken ct)
    {
        try
        {
            var id = await identity(ct).ConfigureAwait(false);
            return id == Guid.Empty ? null : id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static Guid? UserIn(Entity record, string column) =>
        record.GetAttributeValue<EntityReference>(column)?.Id is { } id && id != Guid.Empty ? id : null;
}
