using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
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
/// empty without proof, is undecided. Each entry needs only its own reads: the others stand.</para>
/// <para><b>Every user counts</b> for "another user has the contact": disabled ones and every business unit, so no read is narrowed.</para>
/// <para><b>A user outside the customer's units</b> is answered like one that does not exist, before anything else is told of him.</para>
/// <para><b>The rules are those of the other readers:</b> <see cref="CustomerUnits"/>, <see cref="ApplicationUserCheck"/>,
/// <see cref="ContactBindingDecision"/> for the object id binding and <see cref="SecuredColumnReadProof"/> for the secured columns.</para>
/// <para><b>Logs</b> hold counts, codes and fault types. Scoped: one instance answers one call.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="OwnerAnswersService"/> and the user and contact rules named
/// here. Extension: that service answers for rows and knows no user principal name. Cost of doing nothing: every users map that names a
/// person is refused, because the job may not read all users.</para>
/// </remarks>
internal sealed class PersonAnswersService
{
    internal const int PageSize = 5000;

    /// <summary>The most pages one read follows. Every read is bounded by the entries of one call, so more is not a real answer: a fault.</summary>
    internal const int MaxPages = 20;

    private const string NameColumn = "domainname";
    private const string DisabledColumn = "isdisabled";
    private const string UnitColumn = "businessunitid";

    private readonly IGenericEntityService _dataverse;
    private readonly CustomerUnits _customerUnits;
    private readonly ILogger<PersonAnswersService> _logger;
    private readonly Dictionary<Guid, CustomerUnitAnswer> _units = [];

    public PersonAnswersService(IGenericEntityService dataverse, IConfiguration configuration, ILogger<PersonAnswersService> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _customerUnits = new CustomerUnits(dataverse, configuration ?? throw new ArgumentNullException(nameof(configuration)));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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

        return [.. asked.Select(entry =>
        {
            var answer = entry.Upn is { } upn
                ? byName[upn] is { User: { } user } ? AnswerFor(user, facts) : byName[upn].Answer!
                : byKey[entry.SourceKey!] is { Contact: { } contact } ? AnswerFor(contact, facts) : byKey[entry.SourceKey!].Answer!;
            return new PersonAnswerItem(entry.Id, StateOf(answer.State), answer.ContactId, answer.UserId, answer.Code);
        })];
    }

    /// <summary>What the reads about the found people gave. A null list could not be read, or is not proven to be whole.</summary>
    /// <param name="LinkIsProven">Whether an empty link to a contact is proven to be empty.</param>
    /// <param name="BindingIsProven">Whether an empty object id binding of a contact is proven to be empty.</param>
    /// <param name="LinkedContacts">The contacts the found users are linked to.</param>
    /// <param name="Linking">Every user linked to one of the contacts.</param>
    /// <param name="Bound">Every user whose object id one of the contacts is bound to.</param>
    /// <param name="ContactsOfUsers">Every contact bound to the object id of one of the found users.</param>
    private sealed record Facts(
        bool LinkIsProven, bool BindingIsProven, IReadOnlyList<ContactBindingRow>? LinkedContacts, IReadOnlyList<Entity>? Linking,
        IReadOnlyList<Entity>? Bound, IReadOnlyList<ContactBindingRow>? ContactsOfUsers);

    // ---- by user principal name -------------------------------------------------------------------------------------------------------

    /// <summary>Per name: the one enabled person inside the customer's units, or the answer that ends it here.</summary>
    private async Task<Dictionary<string, (Entity? User, PersonAnswer? Answer)>> UsersByNameAsync(
        IReadOnlyList<PersonAnswersEntry> asked, CancellationToken ct)
    {
        var found = new Dictionary<string, (Entity? User, PersonAnswer? Answer)>(StringComparer.OrdinalIgnoreCase);
        var names = asked.Select(entry => entry.Upn).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rows = await ReadAsync(UsersNamed(names), names.Count, "users by name", ct).ConfigureAwait(false);
        var users = rows?.ToLookup(user => user.GetAttributeValue<string>(NameColumn)?.Trim() ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            found[name] = users is null ? (null, PersonAnswer.Undecided) : await UsableAsync([.. users[name]], ct).ConfigureAwait(false);
        }

        return found;
    }

    private async Task<(Entity? User, PersonAnswer? Answer)> UsableAsync(List<Entity> users, CancellationToken ct)
    {
        if (users is not [var user] || ApplicationUserCheck.IsApplicationUser(user))
        {
            return (null, Refused(PersonAnswersContract.UserNotUsable));
        }

        return (await IsInCustomerUnitAsync(user, ct).ConfigureAwait(false), user.GetAttributeValue<bool?>(DisabledColumn)) switch
        {
            (null, _) => (null, PersonAnswer.Undecided),
            (false, _) => (null, Refused(PersonAnswersContract.UserNotUsable)),
            (_, null) => (null, PersonAnswer.Undecided),
            (_, true) => (null, Refused(PersonAnswersContract.UserDisabled)),
            _ => (user, null),
        };
    }

    /// <summary>Whether the user's unit is one of the customer's (<see cref="CustomerUnits"/>); null, with an error logged once per unit, when
    /// it cannot be told.</summary>
    private async Task<bool?> IsInCustomerUnitAsync(Entity user, CancellationToken ct)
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

        return answer.Inside;
    }

    /// <summary>The contact of an enabled person inside the customer's units. The user id is given whenever something is told of him.</summary>
    private static PersonAnswer AnswerFor(Entity user, Facts facts)
    {
        if (!facts.LinkIsProven)
        {
            return PersonAnswer.Undecided;
        }

        if (LinkOf(user) is not { } contactId)
        {
            return Refused(PersonAnswersContract.UserWithoutContact, user.Id);
        }

        // The user's own link is among the links read, or the read is not of the same moment as his row.
        var linking = facts.Linking?.Where(other => LinkOf(other) == contactId).ToList();
        if (linking is null || linking.All(other => other.Id != user.Id)
            || facts.LinkedContacts?.Where(row => row.ContactId == contactId).ToList() is not [{ Binding.Kind: not BindingKind.Unreadable } contact]
            || facts.Bound is null || facts.ContactsOfUsers is null)
        {
            return PersonAnswer.Undecided;
        }

        var objectId = ObjectIdOf(user);
        var bound = contact.Binding.Oid;
        if (linking.Any(other => other.Id != user.Id)
            || (bound is not null && facts.Bound.Any(other => other.Id != user.Id && ObjectIdOf(other) == bound)))
        {
            return Refused(PersonAnswersContract.UserContactShared, user.Id);
        }

        if (contact.StateCode is null)
        {
            return PersonAnswer.Undecided;
        }

        if (!contact.IsActive)
        {
            return Refused(PersonAnswersContract.UserContactInactive, user.Id);
        }

        var others = objectId is null
            ? []
            : facts.ContactsOfUsers.Where(row => row.ContactId != contactId && Guid.TryParse(row.RawOid?.Trim(), out var oid) && oid == objectId).ToList();
        return (bound is not null && bound != objectId) || others.Count > 0
            ? Refused(PersonAnswersContract.UserContactDiffers, user.Id)
            : new PersonAnswer(PersonAnswerState.Resolved, contactId, user.Id);
    }

    // ---- by source key ----------------------------------------------------------------------------------------------------------------

    /// <summary>Per key: the one contact of the batch's source system, or the answer that ends it here.</summary>
    private async Task<Dictionary<string, (ContactBindingRow? Contact, PersonAnswer? Answer)>> ContactsByKeyAsync(
        string? sourceSystem, IReadOnlyList<PersonAnswersEntry> asked, CancellationToken ct)
    {
        var keys = asked.Select(entry => entry.SourceKey).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        IReadOnlyList<Entity>? rows = null;
        if (SourceKey.ValidateSourceSystem(sourceSystem) is null)
        {
            rows = await ReadAsync(ContactsOf(sourceSystem!, keys), keys.Count, "contacts by source key", ct).ConfigureAwait(false);
        }
        else if (keys.Count > 0)
        {
            _logger.LogError("Person answers: the batch has no usable source system, so {Count} source keys are undecided", keys.Count);
        }

        // A row of the answer that matches no key as this code compares keys: one of the keys has a contact, and which is not known.
        var isPlain = rows is not null && rows.All(row => keys.Any(key => SourceKey.Comparer.Equals(key, KeyOf(row))));
        var found = new Dictionary<string, (ContactBindingRow? Contact, PersonAnswer? Answer)>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            var matches = rows?.Where(row => SourceKey.Comparer.Equals(key, KeyOf(row))).ToList();
            found[key] = matches switch
            {
                [var only] => (ContactBindingDecision.BoundContactLookup([only]).Rows[0], null),
                [] when isPlain => (null, Refused(PersonAnswersContract.ContactNotFound)),
                _ => (null, PersonAnswer.Undecided),
            };
        }

        return found;
    }

    private static PersonAnswer AnswerFor(ContactBindingRow contact, Facts facts)
    {
        // The row was read before the proof was made.
        var binding = (contact with { IdentityColumnsUnproven = !facts.BindingIsProven }).Binding;
        if (!facts.LinkIsProven || facts.Linking is null || facts.Bound is null || binding.Kind == BindingKind.Unreadable)
        {
            return PersonAnswer.Undecided;
        }

        var bound = binding.Oid;
        var users = facts.Linking.Where(user => LinkOf(user) == contact.ContactId)
            .Concat(facts.Bound.Where(user => bound is not null && ObjectIdOf(user) == bound))
            .Select(user => user.GetAttributeValue<bool?>(DisabledColumn)).ToList();
        if (users.Contains(false))
        {
            return Refused(PersonAnswersContract.ContactLinked);
        }

        if (users.Contains(null) || contact.StateCode is null)
        {
            return PersonAnswer.Undecided;
        }

        return contact.IsActive
            ? new PersonAnswer(PersonAnswerState.Resolved, contact.ContactId)
            : Refused(PersonAnswersContract.ContactInactive);
    }

    // ---- the reads --------------------------------------------------------------------------------------------------------------------

    /// <summary>Everything the answers about <paramref name="users"/> and <paramref name="contacts"/> need, in one read per question. Both
    /// proofs are made for this call and not kept.</summary>
    private async Task<Facts> FactsOfAsync(IReadOnlyList<Entity> users, IReadOnlyList<ContactBindingRow> contacts, CancellationToken ct)
    {
        if (users.Count == 0 && contacts.Count == 0)
        {
            return new Facts(false, false, null, null, null, null);
        }

        var source = new SdkColumnReadPermissionSource(_dataverse);
        if (!await new SecuredColumnReadProof(source, "systemuser", [AssignedAccessStore.PrimaryContactColumn], _logger)
                .IsProvenAsync(ct).ConfigureAwait(false))
        {
            return new Facts(false, false, null, null, null, null);
        }

        // Without this proof a binding that came back empty is unreadable, and a filter on the binding may find less than there is.
        var bindingIsProven = await new SecuredColumnReadProof(
            source, DataverseContactIdentityStore.ContactTable, DataverseContactIdentityStore.BindingColumns, _logger)
            .IsProvenAsync(ct).ConfigureAwait(false);

        var links = users.Select(LinkOf).OfType<Guid>().Distinct().ToList();
        var linked = RowsOf(await ReadAsync(ContactsWithId(links), links.Count, "linked contacts", ct).ConfigureAwait(false));
        var people = links.Union(contacts.Select(contact => contact.ContactId)).ToList();
        var linking = await ReadAsync(UsersLinkedTo(people), people.Count, "users of contacts", ct).ConfigureAwait(false);

        var bindings = (linked ?? []).Concat(contacts.Select(Marked)).Select(contact => contact.Binding.Oid).OfType<Guid>().Distinct().ToList();
        var bound = await ReadAsync(UsersWithObjectId(bindings), bindings.Count, "users by object id", ct).ConfigureAwait(false);

        var objectIds = users.Select(ObjectIdOf).OfType<Guid>().Distinct().ToList();
        var ofUsers = bindingIsProven
            ? RowsOf(await ReadAsync(ContactBindingDecision.ContactsBoundToQuery(objectIds), objectIds.Count, "contacts by object id", ct).ConfigureAwait(false))
            : null;
        return new Facts(true, bindingIsProven, linked, linking, bound, ofUsers);

        ContactBindingRow Marked(ContactBindingRow row) => row with { IdentityColumnsUnproven = !bindingIsProven };

        IReadOnlyList<ContactBindingRow>? RowsOf(IReadOnlyList<Entity>? rows) =>
            rows is null ? null : [.. ContactBindingDecision.BoundContactLookup(rows).Rows.Select(Marked)];
    }

    /// <summary>Every row of <paramref name="query"/>, all pages, or null when one of them could not be read. Nothing is asked for no
    /// value.</summary>
    private async Task<IReadOnlyList<Entity>?> ReadAsync(QueryExpression query, int values, string what, CancellationToken ct)
    {
        if (values == 0)
        {
            return [];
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
                    return rows;
                }

                if (query.PageInfo.PageNumber >= MaxPages)
                {
                    throw new InvalidOperationException("More pages than the read may have.");
                }

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError("Person answers: the {Read} could not be read ({Fault}); the entries that need them are undecided", what, ex.GetType().Name);
            return null;
        }
    }

    private static QueryExpression ContactsOf(string sourceSystem, List<string> keys)
    {
        var query = Contacts(LandingColumns.SourceId, keys);
        query.Criteria.AddCondition(LandingColumns.SourceSystem, ConditionOperator.Equal, sourceSystem);
        return query;
    }

    private static QueryExpression ContactsWithId(List<Guid> ids) => Contacts("contactid", ids);

    /// <summary>Contacts in every state: an inactive one is told apart from none.</summary>
    private static QueryExpression Contacts<T>(string column, List<T> values)
    {
        var query = new QueryExpression("contact")
        {
            ColumnSet = new ColumnSet([LandingColumns.SourceId, "statecode", .. DataverseContactIdentityStore.BindingColumns]),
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
            ColumnSet = new ColumnSet(NameColumn, DisabledColumn, UnitColumn, ApplicationUserCheck.ApplicationIdAttribute,
                AssignedAccessStore.PrimaryContactColumn, "azureactivedirectoryobjectid"),
        };
        query.Criteria.AddCondition(column, ConditionOperator.In, [.. values.Cast<object>()]);
        return query;
    }

    private static QueryExpression UsersWithObjectId(List<Guid> objectIds) => Users("azureactivedirectoryobjectid", objectIds);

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
