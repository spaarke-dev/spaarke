using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.ExternalAccess;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// Answers who the entries of a users map are (data-onboarding task 035, notes/035-users-owners.md section 8). The contact it names is
/// written to columns that give access, so it names one only when every read behind the answer was whole. Reads only.
/// </summary>
/// <remarks>
/// <para><b>Could not be read is never "no".</b> An answer that needs a read that failed, on any page, or a secured column that came back
/// empty without proof, is undecided, with its cause. Each entry needs only its own reads: the others stand.</para>
/// <para><b>Every user counts</b> for "another user has the contact": disabled ones and every business unit, so no read is narrowed.</para>
/// <para><b>What is not a person, or is outside the customer's units,</b> is answered like a user that does not exist, before anything else
/// is told of it.</para>
/// <para><b>Two keys tie a contact to a user's sign-in.</b> On the home directory's plane (<see cref="IdentityPlaneMarker.WorkforceHome"/>)
/// the pair of directory and object id, against the user's own pair. On every other plane the object id, against
/// <c>azureactivedirectoryobjectid</c>. Neither is ever compared with the other's.</para>
/// <para><b>The rules are those of the other readers:</b> <see cref="CustomerUnits"/>, <see cref="ApplicationUserCheck"/>,
/// <see cref="InternalShareEndpoints.IsPerson"/>, <see cref="ContactBindingDecision"/> for the bindings and
/// <see cref="SecuredColumnReadProof"/> for the secured columns.</para>
/// <para><b>Logs</b> hold counts, codes and fault types. Scoped: one instance answers one call.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="OwnerAnswersService"/>, the user and contact rules named
/// here, and <see cref="ContactUserRepresentation"/>. Extension: the first answers for rows and knows no user principal name; the last tells
/// whom a contact represents, one contact at a time, and there a user linked to another contact is not represented through the object id and
/// an inactive contact represents nobody, while here both count. Cost of doing nothing: every users map that names a person is refused,
/// because the job may not read all users.</para>
/// </remarks>
internal sealed class PersonAnswersService
{
    internal const int PageSize = 5000;

    /// <summary>The most pages one read follows. Every read is bounded by the entries of one call, so more is not a real answer: a fault.</summary>
    internal const int MaxPages = 20;

    private const string NameColumn = "domainname";
    private const string DisabledColumn = "isdisabled";
    private const string UnitColumn = "businessunitid";
    private const string AccessModeColumn = "accessmode";

    private static readonly string[] HomePair = [ContactBindingDecision.HomeTenantIdColumn, ContactBindingDecision.HomeObjectIdColumn];

    private readonly IGenericEntityService _dataverse;
    private readonly CustomerUnits _customerUnits;
    private readonly ILogger<PersonAnswersService> _logger;
    private readonly SecuredColumnReadProof _homePairIsReadable;
    private readonly Dictionary<Guid, CustomerUnitAnswer> _units = [];

    public PersonAnswersService(IGenericEntityService dataverse, IConfiguration configuration, ILogger<PersonAnswersService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _customerUnits = new CustomerUnits(dataverse, configuration ?? throw new ArgumentNullException(nameof(configuration)));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _homePairIsReadable = ProofOf("systemuser", HomePair);
    }

    /// <summary>One answer per entry, in the order asked. A fault leaves the entries that need the read undecided; cancellation
    /// propagates.</summary>
    /// <param name="sourceSystem">The batch's source system, from the read that opened the route.</param>
    /// <param name="asked">The entries.</param>
    /// <param name="ct">Cancellation.</param>
    internal async Task<IReadOnlyList<PersonAnswerItem>> AnswerAsync(
        string? sourceSystem, IReadOnlyList<PersonAnswersEntry> asked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var byName = await UsersByNameAsync(asked, ct).ConfigureAwait(false);
        var byKey = await ContactsByKeyAsync(sourceSystem, asked, ct).ConfigureAwait(false);
        var facts = await FactsOfAsync(
            [.. byName.Values.Select(found => found.User).OfType<Entity>()],
            [.. byKey.Values.Select(found => found.Contact).OfType<ContactBindingRow>()], ct).ConfigureAwait(false);

        var answers = asked.Select(entry => (entry.Id, Answer: entry.Upn is { } upn
            ? byName[upn] is { User: { } user } ? AnswerFor(user, facts) : byName[upn].Answer!
            : byKey[entry.SourceKey!] is { Contact: { } contact } ? AnswerFor(contact, facts) : byKey[entry.SourceKey!].Answer!)).ToList();
        var removed = await ExternalAccessRemovedAsync(
            [.. answers.Select(entry => entry.Answer.ContactId).OfType<Guid>().Distinct()], ct).ConfigureAwait(false);
        return [.. answers.Select(entry => new PersonAnswerItem(
            entry.Id, StateOf(entry.Answer.State), entry.Answer.ContactId, entry.Answer.UserId, entry.Answer.Code, entry.Answer.Cause,
            entry.Answer.ContactId is { } id ? removed.GetValueOrDefault(id) : null))];
    }

    /// <summary>What one question found: every row there is, or why that is not known.</summary>
    /// <param name="Found">The rows; empty with a <paramref name="Cause"/>.</param>
    /// <param name="Cause">A cause of <see cref="PersonAnswersContract"/>. <see cref="PersonAnswersContract.CauseConfiguration"/>: a column
    /// it asks for does not exist in this environment.</param>
    private sealed record Rows<T>(IReadOnlyList<T> Found, string? Cause = null)
    {
        public Rows<TOther> As<TOther>(Func<T, TOther> read) => new([.. Found.Select(read)], Cause);

        /// <summary>The same rows, unless the read of a column they were found or judged by is not proven.</summary>
        public Rows<T> If(string? unproven) => Cause is null && unproven is not null ? new([], unproven) : this;
    }

    /// <summary>What the reads about the found people gave.</summary>
    /// <param name="Link">Why an empty link to a contact cannot be trusted; null: it can.</param>
    /// <param name="Binding">Why an empty object id binding or plane of a contact cannot be trusted; null: it can.</param>
    /// <param name="LinkedContacts">The contacts the found users are linked to.</param>
    /// <param name="Linking">Every user linked to one of the contacts.</param>
    /// <param name="Bound">Every user whose object id one of the contacts is bound to, on any plane but the home directory's.</param>
    /// <param name="ContactsOfUsers">Every contact bound to an object id of one of the found users, his own or that of his home pair.</param>
    /// <param name="OwnPairs">The home pairs of the found users. None, when the environment has no such columns.</param>
    /// <param name="PairHolders">Every user whose home pair has the object id of one of the contacts on the home directory's plane.</param>
    /// <param name="HomeContacts">The contacts on the home directory's plane, with their directory.</param>
    private sealed record Facts(
        string? Link, string? Binding, Rows<ContactBindingRow> LinkedContacts, Rows<Entity> Linking, Rows<Entity> Bound,
        Rows<ContactBindingRow> ContactsOfUsers, Rows<HomeLinkRow> OwnPairs, Rows<HomeLinkRow> PairHolders, Rows<ContactBindingRow> HomeContacts);

    // ---- by user principal name -------------------------------------------------------------------------------------------------------

    /// <summary>Per name: the one enabled person inside the customer's units, or the answer that ends it here.</summary>
    private async Task<Dictionary<string, (Entity? User, PersonAnswer? Answer)>> UsersByNameAsync(
        IReadOnlyList<PersonAnswersEntry> asked, CancellationToken ct)
    {
        var found = new Dictionary<string, (Entity? User, PersonAnswer? Answer)>(StringComparer.OrdinalIgnoreCase);
        var names = asked.Select(entry => entry.Upn).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rows = await ReadAsync(UsersNamed(names), names.Count, "users by name", ct).ConfigureAwait(false);
        var users = rows.Found.ToLookup(user => user.GetAttributeValue<string>(NameColumn)?.Trim() ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            found[name] = rows.Cause is { } cause
                ? (null, PersonAnswer.UndecidedFor(cause))
                : await UsableAsync([.. users[name]], ct).ConfigureAwait(false);
        }

        return found;
    }

    private async Task<(Entity? User, PersonAnswer? Answer)> UsableAsync(List<Entity> users, CancellationToken ct)
    {
        // An access mode that is not given refuses nobody yet: whether he is outside the units is told first.
        if (users is not [var user] || ApplicationUserCheck.IsApplicationUser(user)
            || (AccessModeOf(user) is { } mode && !InternalShareEndpoints.IsPerson(mode, applicationId: null)))
        {
            return (null, Refused(PersonAnswersContract.UserNotUsable));
        }

        var unit = await UnitOfAsync(user, ct).ConfigureAwait(false);
        return (unit.Inside, AccessModeOf(user), user.GetAttributeValue<bool?>(DisabledColumn)) switch
        {
            (null, _, _) => (null, PersonAnswer.UndecidedFor(CauseOf(unit))),
            (false, _, _) => (null, Refused(PersonAnswersContract.UserNotUsable)),
            (_, null, _) or (_, _, null) => (null, PersonAnswer.UndecidedFor(PersonAnswersContract.CauseRecordIncomplete)),
            (_, _, true) => (null, Refused(PersonAnswersContract.UserDisabled)),
            _ => (user, null),
        };
    }

    /// <summary>Whether the user's unit is one of the customer's (<see cref="CustomerUnits"/>); an error is logged once per unit when it cannot
    /// be told.</summary>
    private async Task<CustomerUnitAnswer> UnitOfAsync(Entity user, CancellationToken ct)
    {
        var unit = user.GetAttributeValue<EntityReference>(UnitColumn)?.Id;
        if (!_units.TryGetValue(unit ?? Guid.Empty, out var answer))
        {
            answer = await _customerUnits.HoldAsync(unit, ct).ConfigureAwait(false);
            _units[unit ?? Guid.Empty] = answer;
            if (answer is { Inside: null, IsConfiguration: true })
            {
                _logger.LogError("Person answers: {Setting} names no usable customer business unit ({Status}), so its users are undecided",
                    ExternalAccessOptionsValidator.CustomerBusinessUnitKey, answer.Fault);
            }
            else if (answer.Inside is null)
            {
                _logger.LogError("Person answers: the top business unit of a user cannot be told ({Status}), so he is undecided", answer.Fault);
            }
        }

        return answer;
    }

    private static string CauseOf(CustomerUnitAnswer unit) =>
        unit.IsReadFailure ? PersonAnswersContract.CauseReadFailed
        : unit.IsConfiguration ? PersonAnswersContract.CauseConfiguration
        : PersonAnswersContract.CauseRecordIncomplete;

    /// <summary>The contact of an enabled person inside the customer's units. The user id is given whenever something is told of him.</summary>
    private static PersonAnswer AnswerFor(Entity user, Facts facts)
    {
        if (facts.Link is { } unproven)
        {
            return PersonAnswer.UndecidedFor(unproven);
        }

        if (LinkOf(user) is not { } contactId)
        {
            return Refused(PersonAnswersContract.UserWithoutContact, user.Id);
        }

        if ((facts.Linking.Cause ?? facts.LinkedContacts.Cause ?? facts.ContactsOfUsers.Cause) is { } unread)
        {
            return PersonAnswer.UndecidedFor(unread);
        }

        // The user's own link is among the links read, and so is his contact, or the reads are not of one moment.
        var linking = facts.Linking.Found.Where(other => LinkOf(other) == contactId).ToList();
        if (linking.All(other => other.Id != user.Id)
            || facts.LinkedContacts.Found.Where(row => row.ContactId == contactId).ToList() is not [var contact])
        {
            return PersonAnswer.UndecidedFor(PersonAnswersContract.CauseReadFailed);
        }

        var own = OwnPairOf(user.Id, facts);
        var binding = BindingOf(contact, facts);
        if ((own.Cause ?? binding.Cause) is { } undecided)
        {
            return PersonAnswer.UndecidedFor(undecided);
        }

        if (linking.Any(other => other.Id != user.Id) || binding.Holders.Any(holder => holder.UserId != user.Id))
        {
            return Refused(PersonAnswersContract.UserContactShared, user.Id);
        }

        if (contact.StateCode is null)
        {
            return PersonAnswer.UndecidedFor(PersonAnswersContract.CauseRecordIncomplete);
        }

        if (!contact.IsActive)
        {
            return Refused(PersonAnswersContract.UserContactInactive, user.Id);
        }

        // The contact is bound, and not to him; or another contact is.
        var others = facts.ContactsOfUsers.Found.Where(row => row.ContactId != contactId).Select(row => IsHis(row, user, own.Pair, facts)).ToList();
        if ((contact.Binding.Kind == BindingKind.Bound && binding.Holders.Count == 0) || others.Any(other => other.Is == true))
        {
            return Refused(PersonAnswersContract.UserContactDiffers, user.Id);
        }

        return others.Select(other => other.Cause).FirstOrDefault(cause => cause is not null) is { } unknown
            ? PersonAnswer.UndecidedFor(unknown)
            : new PersonAnswer(PersonAnswerState.Resolved, contactId, user.Id);
    }

    /// <summary>Whether a contact that carries an object id of the user, his own or that of his home pair, is bound to him.</summary>
    private static (bool? Is, string? Cause) IsHis(ContactBindingRow contact, Entity user, (Guid Tenant, Guid Object)? pair, Facts facts)
    {
        Guid? bound = Guid.TryParse(contact.RawOid?.Trim(), out var oid) ? oid : null;
        if (contact.RawPlane != ContactBindingDecision.WorkforceHomePlaneValue && bound is not null && bound == ObjectIdOf(user))
        {
            return (true, null);
        }

        if (pair is not { } home || bound != home.Object)
        {
            return (false, null);
        }

        if (contact.RawPlane == ContactBindingDecision.WorkforceHomePlaneValue)
        {
            var (row, cause) = WithDirectory(contact, facts);
            return cause is not null
                ? (null, cause)
                : (ContactBindingDecision.MatchHomeContact(ContactLookup.Of(row), home.Tenant, home.Object) is not null, null);
        }

        // The object id of his home pair without a plane this code knows: the plane may be what was lost.
        return contact.Binding.Kind == BindingKind.Unreadable || contact.RawPlane is null
            ? (null, PersonAnswersContract.CauseRecordIncomplete)
            : (false, null);
    }

    /// <summary>The user's home pair, null when he has none; or why it cannot be told. Half a pair, or one that is no id, is not a
    /// pair and not none.</summary>
    private static ((Guid Tenant, Guid Object)? Pair, string? Cause) OwnPairOf(Guid userId, Facts facts)
    {
        // The environment has no such columns: nobody has a pair.
        if (facts.OwnPairs.Cause == PersonAnswersContract.CauseConfiguration)
        {
            return (null, null);
        }

        if (facts.OwnPairs.Cause is { } cause)
        {
            return (null, cause);
        }

        return facts.OwnPairs.Found.Where(row => row.SystemUserId == userId).ToList() switch
        {
            [{ RawHomeTenantId: null or "", RawHomeObjectId: null or "" }] => (null, null),
            [var row] when IdOf(row.RawHomeTenantId) is { } tenant && IdOf(row.RawHomeObjectId) is { } oid => ((tenant, oid), null),
            [_] => (null, PersonAnswersContract.CauseRecordIncomplete),
            _ => (null, PersonAnswersContract.CauseReadFailed),
        };
    }

    // ---- what a contact is bound to ---------------------------------------------------------------------------------------------------

    /// <summary>Every user the contact's binding names, whatever his state and unit, by the key of its plane; or why that cannot be told. A
    /// binding without a plane that names no user may be one of the home directory whose plane was lost.</summary>
    private static (IReadOnlyList<(Guid UserId, bool? IsDisabled)> Holders, string? Cause) BindingOf(ContactBindingRow contact, Facts facts)
    {
        // The row may have been read before the proof was made.
        var binding = (contact with { IdentityColumnsUnproven = facts.Binding is not null }).Binding;
        if (binding.Kind == BindingKind.Unreadable)
        {
            // A half that is missing may be there and hidden: the grant is to be repaired, not the record.
            var isHalf = contact.RawPlane is null || string.IsNullOrWhiteSpace(contact.RawOid);
            return ([], isHalf && facts.Binding is { } unproven ? unproven : PersonAnswersContract.CauseRecordIncomplete);
        }

        if (binding.Oid is not { } oid)
        {
            return ([], null);
        }

        if (binding.Plane != IdentityPlaneMarker.WorkforceHome)
        {
            var users = facts.Bound.Found.Where(user => ObjectIdOf(user) == oid).Select(user => (user.Id, IsDisabledOf(user))).ToList();
            return (users, facts.Bound.Cause
                ?? (contact.RawPlane is null && users.Count == 0 ? PersonAnswersContract.CauseRecordIncomplete : null));
        }

        var (row, cause) = WithDirectory(contact, facts);
        if ((facts.PairHolders.Cause ?? cause) is { } undecided)
        {
            return ([], undecided);
        }

        // A user with this object id and no directory that can be read may hold the pair.
        if (facts.PairHolders.Found.Any(user => IdOf(user.RawHomeObjectId) == oid && IdOf(user.RawHomeTenantId) is null))
        {
            return ([], PersonAnswersContract.CauseRecordIncomplete);
        }

        // One row at a time: the decision counts an absent state as disabled and does not name a disabled holder, and here both matter.
        var directory = IdOf(row.RawExternalTenantId)!.Value;
        return ([.. facts.PairHolders.Found
            .Where(user => ContactBindingDecision.DecideHomeLink(HomeLinkLookup.Of(user), directory, oid).Outcome != HomeLinkOutcome.NotLinked)
            .Select(user => (user.SystemUserId, user.IsDisabled))], null);
    }

    /// <summary>The row of a contact on the home directory's plane with its directory, or why the directory cannot be told.</summary>
    private static (ContactBindingRow Row, string? Cause) WithDirectory(ContactBindingRow contact, Facts facts) =>
        facts.HomeContacts.Cause is { } cause ? (contact, cause)
        : facts.HomeContacts.Found.Where(row => row.ContactId == contact.ContactId).ToList() is not [var home] ? (contact, PersonAnswersContract.CauseReadFailed)
        : IdOf(home.RawExternalTenantId) is null ? (home, PersonAnswersContract.CauseRecordIncomplete)
        : (home, null);

    // ---- by source key ----------------------------------------------------------------------------------------------------------------

    /// <summary>Per key: the one contact of the batch's source system, or the answer that ends it here.</summary>
    private async Task<Dictionary<string, (ContactBindingRow? Contact, PersonAnswer? Answer)>> ContactsByKeyAsync(
        string? sourceSystem, IReadOnlyList<PersonAnswersEntry> asked, CancellationToken ct)
    {
        var keys = asked.Select(entry => entry.SourceKey).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var rows = new Rows<Entity>([], PersonAnswersContract.CauseConfiguration);
        if (SourceKey.ValidateSourceSystem(sourceSystem) is null)
        {
            rows = await ReadAsync(ContactsOf(sourceSystem!, keys), keys.Count, "contacts by source key", ct).ConfigureAwait(false);
        }
        else if (keys.Count > 0)
        {
            _logger.LogError("Person answers: the batch has no usable source system, so {Count} source keys are undecided", keys.Count);
        }

        // A row of the answer that matches no key as this code compares keys: one of the keys has a contact, and which is not known.
        var isPlain = rows.Found.All(row => keys.Any(key => SourceKey.Comparer.Equals(key, KeyOf(row))));
        var found = new Dictionary<string, (ContactBindingRow? Contact, PersonAnswer? Answer)>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            found[key] = rows.Found.Where(row => SourceKey.Comparer.Equals(key, KeyOf(row))).ToList() switch
            {
                _ when rows.Cause is { } cause => (null, PersonAnswer.UndecidedFor(cause)),
                [var only] => (ContactBindingDecision.BoundContactLookup([only]).Rows[0], null),
                [] when isPlain => (null, Refused(PersonAnswersContract.ContactNotFound)),
                _ => (null, PersonAnswer.UndecidedFor(PersonAnswersContract.CauseRecordIncomplete)),
            };
        }

        return found;
    }

    private static PersonAnswer AnswerFor(ContactBindingRow contact, Facts facts)
    {
        var binding = BindingOf(contact, facts);
        if ((facts.Link ?? facts.Linking.Cause ?? binding.Cause) is { } unread)
        {
            return PersonAnswer.UndecidedFor(unread);
        }

        var disabled = facts.Linking.Found.Where(user => LinkOf(user) == contact.ContactId).Select(IsDisabledOf)
            .Concat(binding.Holders.Select(holder => holder.IsDisabled)).ToList();
        if (disabled.Contains(false))
        {
            return Refused(PersonAnswersContract.ContactLinked);
        }

        if (disabled.Contains(null) || contact.StateCode is null)
        {
            return PersonAnswer.UndecidedFor(PersonAnswersContract.CauseRecordIncomplete);
        }

        return contact.IsActive
            ? new PersonAnswer(PersonAnswerState.Resolved, contact.ContactId)
            : Refused(PersonAnswersContract.ContactInactive);
    }

    // ---- the reads --------------------------------------------------------------------------------------------------------------------

    /// <summary>Everything the answers about <paramref name="users"/> and <paramref name="contacts"/> need, in one read per question. The
    /// proofs are made for this call and not kept.</summary>
    private async Task<Facts> FactsOfAsync(IReadOnlyList<Entity> users, IReadOnlyList<ContactBindingRow> contacts, CancellationToken ct)
    {
        Rows<Entity> none = new([]);
        Rows<ContactBindingRow> noContacts = new([]);
        Rows<HomeLinkRow> noPairs = new([]);
        if (users.Count == 0 && contacts.Count == 0)
        {
            return new Facts(null, null, noContacts, none, none, noContacts, noPairs, noPairs, noContacts);
        }

        if (await UnprovenAsync(ProofOf("systemuser", [AssignedAccessStore.PrimaryContactColumn]), ct).ConfigureAwait(false) is { } link)
        {
            return new Facts(link, null, noContacts, none, none, noContacts, noPairs, noPairs, noContacts);
        }

        // Without this proof a binding that came back empty is unreadable, and a filter on the binding may find less than there is.
        var unbound = await UnprovenAsync(
            ProofOf(DataverseContactIdentityStore.ContactTable, DataverseContactIdentityStore.BindingColumns), ct).ConfigureAwait(false);

        var links = users.Select(LinkOf).OfType<Guid>().Distinct().ToList();
        var linked = Bindings(await ReadAsync(ContactsWithId(links), links.Count, "linked contacts", ct).ConfigureAwait(false));
        var people = links.Union(contacts.Select(contact => contact.ContactId)).ToList();
        var linking = await ReadAsync(UsersLinkedTo(people), people.Count, "users of contacts", ct).ConfigureAwait(false);

        var ownPairs = await OwnPairsAsync([.. users.Where(user => LinkOf(user) is not null).Select(user => user.Id)], ct).ConfigureAwait(false);
        List<Guid> objectIds = [.. users.Select(ObjectIdOf).Concat(ownPairs.Found.Select(row => IdOf(row.RawHomeObjectId))).OfType<Guid>().Distinct()];
        var ofUsers = Bindings(await ReadAsync(
            ContactBindingDecision.ContactsBoundToQuery(objectIds), objectIds.Count, "contacts by object id", ct).ConfigureAwait(false)).If(unbound);

        var named = linked.Found.Concat(contacts).ToList();
        var bindings = named.Where(contact => !IsHome(contact)).Select(contact => contact.Binding.Oid).OfType<Guid>().Distinct().ToList();
        var bound = await ReadAsync(UsersWithObjectId(bindings), bindings.Count, "users by object id", ct).ConfigureAwait(false);

        var pairs = named.Where(IsHome).Select(contact => contact.Binding.Oid).OfType<Guid>().Distinct().ToList();
        var holders = await HomePairsAsync(ContactBindingDecision.HomeObjectIdColumn, [.. pairs.Select(oid => (object)oid.ToString("D"))],
            "users by home pair", ct).ConfigureAwait(false);
        var home = named.Concat(ofUsers.Found).Where(IsHome).Select(contact => contact.ContactId).Distinct().ToList();
        return new Facts(null, unbound, linked, linking, bound, ofUsers, ownPairs, holders, await DirectoriesAsync(home, ct).ConfigureAwait(false));

        static Rows<ContactBindingRow> Bindings(Rows<Entity> rows) => rows.As(row => ContactBindingDecision.BoundContactLookup([row]).Rows[0]);

        static bool IsHome(ContactBindingRow contact) => contact.RawPlane == ContactBindingDecision.WorkforceHomePlaneValue;
    }

    /// <summary>The home pairs of these users, in a read of their own: an environment without the columns still answers about everyone.</summary>
    private Task<Rows<HomeLinkRow>> OwnPairsAsync(IReadOnlyList<Guid> userIds, CancellationToken ct) =>
        HomePairsAsync("systemuserid", [.. userIds.Select(id => (object)id)], "home pairs of users", ct);

    /// <summary>The home pairs of every user a condition finds, judged only when the read of the two secured columns is proven. The columns
    /// missing is told before that: nobody can be granted a column that does not exist.</summary>
    private async Task<Rows<HomeLinkRow>> HomePairsAsync(string column, object[] values, string what, CancellationToken ct)
    {
        // includes disabled: a disabled user who holds the pair counts, and he is told apart.
        var query = new QueryExpression("systemuser") { ColumnSet = new ColumnSet([DisabledColumn, .. HomePair]) };
        query.Criteria.AddCondition(column, ConditionOperator.In, values);
        var rows = await ReadAsync(query, values.Length, what, ct, HomePair).ConfigureAwait(false);
        return values.Length == 0 || rows.Cause is not null
            ? new([], rows.Cause)
            : rows.If(await UnprovenAsync(_homePairIsReadable, ct).ConfigureAwait(false)).As(row => new HomeLinkRow(
                row.Id, IsDisabledOf(row), row.GetAttributeValue<string>(ContactBindingDecision.HomeTenantIdColumn),
                row.GetAttributeValue<string>(ContactBindingDecision.HomeObjectIdColumn)));
    }

    /// <summary>These contacts of the home directory's plane with their directory, as <see cref="HomePairsAsync"/> reads the users'.</summary>
    private async Task<Rows<ContactBindingRow>> DirectoriesAsync(List<Guid> contactIds, CancellationToken ct)
    {
        const string directory = ContactBindingDecision.ExternalTenantIdColumn;
        var rows = await ReadAsync(ContactsWithId(contactIds, directory), contactIds.Count, "directories of contacts", ct, directory).ConfigureAwait(false);
        return contactIds.Count == 0 || rows.Cause is not null
            ? new([], rows.Cause)
            : rows.If(await UnprovenAsync(ProofOf(DataverseContactIdentityStore.ContactTable, [directory]), ct).ConfigureAwait(false))
                .As(row => ContactBindingDecision.BoundContactLookup([row]).Rows[0] with { RawExternalTenantId = row.GetAttributeValue<string>(directory) });
    }

    /// <summary>Per contact, whether an administrator removed its external access; null when that is not known. It decides no answer.</summary>
    private async Task<IReadOnlyDictionary<Guid, bool?>> ExternalAccessRemovedAsync(List<Guid> contactIds, CancellationToken ct)
    {
        const string marker = ContactBindingDecision.ExternalAccessRemovedOnColumn;
        var rows = await ReadAsync(ContactsWithId(contactIds, marker), contactIds.Count, "external access markers", ct, marker).ConfigureAwait(false);
        var isProven = rows.Found.Count > 0
            && await UnprovenAsync(ProofOf(DataverseContactIdentityStore.ContactTable, DataverseContactIdentityStore.RemovedMarkerColumns), ct)
                .ConfigureAwait(false) is null;
        var removed = new Dictionary<Guid, bool?>();
        foreach (var row in rows.Found)
        {
            removed[row.Id] = row.GetAttributeValue<DateTime?>(marker) is not null ? true : isProven ? false : null;
        }

        return removed;
    }

    private SecuredColumnReadProof ProofOf(string table, IReadOnlyCollection<string> columns) =>
        new(new SdkColumnReadPermissionSource(_dataverse), table, columns, _logger);

    /// <summary>Null when the BFF's read of the secured columns is proven, else the cause.</summary>
    private static async Task<string?> UnprovenAsync(SecuredColumnReadProof proof, CancellationToken ct) =>
        await proof.ProveAsync(ct).ConfigureAwait(false) switch
        {
            ColumnReadProofOutcome.Proven => null,
            ColumnReadProofOutcome.Unproven => PersonAnswersContract.CauseReadUnproven,
            _ => PersonAnswersContract.CauseReadFailed,
        };

    /// <summary>Every row of <paramref name="query"/>, all pages, or why there are none: one of them could not be read, or the environment
    /// has not one of the <paramref name="mayBeMissing"/> columns. Nothing is asked for no value.</summary>
    private async Task<Rows<Entity>> ReadAsync(QueryExpression query, int values, string what, CancellationToken ct, params string[] mayBeMissing)
    {
        if (values == 0)
        {
            return new([]);
        }

        try
        {
            query.AddOrder(query.EntityName + "id", OrderType.Ascending);
            query.PageInfo = new PagingInfo { Count = PageSize, PageNumber = 1 };
            var rows = new List<Entity>();
            while (true)
            {
                var page = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                rows.AddRange(page.Entities);
                if (!page.MoreRecords)
                {
                    return new(rows);
                }

                if (query.PageInfo.PageNumber >= MaxPages)
                {
                    throw new InvalidOperationException("More pages than the read may have.");
                }

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }
        catch (Exception ex) when (Array.Exists(mayBeMissing, column => DataverseSchemaFaults.IsMissingColumnFault(ex, column)))
        {
            _logger.LogWarning("Person answers: the {Read} need columns this environment does not have", what);
            return new([], PersonAnswersContract.CauseConfiguration);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("Person answers: the {Read} could not be read ({Fault}); what needs them is not known", what, ex.GetType().Name);
            return new([], PersonAnswersContract.CauseReadFailed);
        }
    }

    private static QueryExpression ContactsOf(string sourceSystem, List<string> keys)
    {
        var query = Contacts(LandingColumns.SourceId, keys);
        query.Criteria.AddCondition(LandingColumns.SourceSystem, ConditionOperator.Equal, sourceSystem);
        return query;
    }

    private static QueryExpression ContactsWithId(List<Guid> ids, params string[] more) => Contacts("contactid", ids, more);

    /// <summary>Contacts in every state: an inactive one is told apart from none.</summary>
    private static QueryExpression Contacts<T>(string column, List<T> values, params string[] more)
    {
        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet([LandingColumns.SourceId, "statecode", .. DataverseContactIdentityStore.BindingColumns, .. more]),
        };
        query.Criteria.AddCondition(column, ConditionOperator.In, [.. values.Cast<object>()]);
        return query;
    }

    private static string? KeyOf(Entity contact) => contact.GetAttributeValue<string>(LandingColumns.SourceId);

    private static QueryExpression UsersNamed(List<string> names) => Users(NameColumn, names);

    private static QueryExpression UsersLinkedTo(List<Guid> contactIds) => Users(AssignedAccessStore.PrimaryContactColumn, contactIds);

    /// <summary>The <c>systemuser</c> rows a condition finds, in every unit.</summary>
    private static QueryExpression Users<T>(string column, List<T> values)
    {
        // includes disabled: a second user with the name, the contact or the object id counts whatever his state, and a disabled one is told apart.
        var query = new QueryExpression("systemuser")
        {
            ColumnSet = new ColumnSet(NameColumn, DisabledColumn, UnitColumn, AccessModeColumn, ApplicationUserCheck.ApplicationIdAttribute,
                AssignedAccessStore.PrimaryContactColumn, "azureactivedirectoryobjectid"),
        };
        query.Criteria.AddCondition(column, ConditionOperator.In, [.. values.Cast<object>()]);
        return query;
    }

    // includes disabled: a contact bound to a disabled user is that user's and no other's, and by source key a disabled one is told apart.
    private static QueryExpression UsersWithObjectId(List<Guid> objectIds) => Users("azureactivedirectoryobjectid", objectIds);

    private static bool? IsDisabledOf(Entity user) => user.GetAttributeValue<bool?>(DisabledColumn);

    private static int? AccessModeOf(Entity user) => user.GetAttributeValue<OptionSetValue>(AccessModeColumn)?.Value;

    private static Guid? IdOf(string? text) => Guid.TryParse(text?.Trim(), out var id) && id != Guid.Empty ? id : null;

    private static Guid? ObjectIdOf(Entity user) =>
        user.GetAttributeValue<Guid?>("azureactivedirectoryobjectid") is { } id && id != Guid.Empty ? id : null;

    private static Guid? LinkOf(Entity user) =>
        user.GetAttributeValue<EntityReference>(AssignedAccessStore.PrimaryContactColumn) is { } link && link.Id != Guid.Empty ? link.Id : null;

    private static PersonAnswer Refused(string code, Guid? userId = null) => new(PersonAnswerState.Refused, UserId: userId, Code: code);

    private static string StateOf(PersonAnswerState state) => state switch
    {
        PersonAnswerState.Resolved => PersonAnswersContract.ResolvedState,
        PersonAnswerState.Refused => PersonAnswersContract.RefusedState,
        _ => PersonAnswersContract.UndecidedState,
    };
}
