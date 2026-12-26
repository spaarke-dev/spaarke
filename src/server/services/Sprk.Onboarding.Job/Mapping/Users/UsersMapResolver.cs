using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>What a source user is for the rows of one run.</summary>
/// <param name="Value">What <c>user_ref</c> gives: a contact's id (<see cref="Guid"/>), or a contact's stored source key (text), which is
/// a parent key. Null with a <paramref name="Code"/>.</param>
/// <param name="Code">Why a row that names the user fails, or null.</param>
/// <param name="Creator">The user who may be the acting user of a record this source user created, or null.</param>
/// <param name="NoCreator">Why there is none, or null.</param>
public sealed record UserOutcome(object? Value, string? Code, Guid? Creator, string? NoCreator);

/// <summary>The acting user a record's creator gives: the user's id, or the reason there is none.</summary>
public sealed record CreatorAnswer(Guid? UserId, string? Reason);

/// <summary>
/// What each source user of a definition is in Spaarke, read from Dataverse in sets before a row is mapped (spec FR-10). It only
/// reads (FR-01). A person is a contact: a user's is the one <c>systemuser.sprk_primarycontact</c> names, never one found by name or
/// email.
/// </summary>
/// <remarks>
/// <para>A user is taken when it is the one user of its user principal name, enabled, a person, in a unit of the customer, with an
/// active contact that no other user is linked to. A departed or contact entry does not name the contact of an enabled user. The link
/// column is field-secured, and one that cannot be read looks empty, so the read is proven first.</para>
/// <para>Logs hold counts and codes only (NFR-07).</para>
/// </remarks>
public sealed class UsersMapResolver(
    IGenericEntityService dataverse, TableDescriptorRegistry tables, ICustomerUnitRule units, ILogger<UsersMapResolver> logger)
{
    /// <summary>The most values one read asks for.</summary>
    internal const int ChunkSize = 500;

    private const int PageSize = 5000;
    private const int ActiveState = 0;
    private const string UserTable = RecordCreatorPersonColumn.TargetEntity;
    private const string UpnColumn = "domainname";
    private const string DisabledColumn = "isdisabled";
    private const string ApplicationColumn = "applicationid";
    private const string UnitColumn = "businessunitid";
    private const string ContactColumn = "sprk_primarycontact";
    private const string StateColumn = "statecode";

    private Dictionary<string, UserOutcome>? _outcomes;

    /// <summary>Reads what the map's users are. A second call reads again and replaces every outcome.</summary>
    /// <returns>The outcome of each source user of the map, by name without regard to case.</returns>
    /// <exception cref="StageRefusedException">The link to the contact cannot be read, or the customer's units cannot be told. No
    /// outcome is kept. A fault of Dataverse propagates likewise.</exception>
    public async Task<IReadOnlyDictionary<string, UserOutcome>> PrepareAsync(MappingDefinition definition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);

        _outcomes = null;
        var outcomes = new Dictionary<string, UserOutcome>(StringComparer.OrdinalIgnoreCase);
        if (definition.Users is not { Map.Count: > 0 } users)
        {
            return _outcomes = outcomes;
        }

        await ProveTheLinkIsReadableAsync(ct).ConfigureAwait(false);

        var placeholder = users.Departed.PlaceholderUpn?.Trim();
        var upns = users.Map.Values.Where(user => user.Kind == MappedUserKind.SystemUser).Select(user => user.Key!.Trim()).ToList();
        if (placeholder is not null && users.Map.Values.Any(user => user.Kind == MappedUserKind.Departed))
        {
            upns.Add(placeholder);
        }

        var accounts = await UsersByUpnAsync(upns, ct).ConfigureAwait(false);
        var customerUnits = await CustomerUnitsAsync(accounts, ct).ConfigureAwait(false);
        var people = tables.All.Single(table => table.HoldsPeople);
        var entryKeys = users.Map.Values.Where(user => user.Kind != MappedUserKind.SystemUser).Select(user => user.Key).OfType<string>();
        var named = await ContactsByKeyAsync(people, definition.Source.System, entryKeys, ct).ConfigureAwait(false);
        var own = accounts.Values.SelectMany(rows => rows)
            .Select(row => row.GetAttributeValue<EntityReference>(ContactColumn)?.Id).OfType<Guid>().Distinct().ToList();
        var links = await LinksAsync([.. own.Union(named.Values.SelectMany(ids => ids))], ct).ConfigureAwait(false);
        var active = await ActiveContactsAsync(people, own, ct).ConfigureAwait(false);

        foreach (var (name, user) in users.Map)
        {
            var ofAUser = user.Kind != MappedUserKind.SystemUser && user.Key is { } key
                && named.GetValueOrDefault(key)?.Any(id => links.GetValueOrDefault(id)?.Any(link => link.Enabled) == true) == true;
            outcomes[name] = user.Kind switch
            {
                MappedUserKind.SystemUser => Account(user.Key!.Trim()),
                MappedUserKind.Contact => ofAUser
                    ? new(null, UserCodes.ContactOfAUser, null, UserCodes.CreatorContact)
                    : new(user.Key, null, null, UserCodes.CreatorContact),
                _ => Departed(user, ofAUser),
            };
        }

        var failed = outcomes.Values.Where(outcome => outcome.Code is not null).GroupBy(outcome => outcome.Code!, StringComparer.Ordinal)
            .OrderBy(code => code.Key, StringComparer.Ordinal).Select(code => $"{code.Key}={code.Count()}");
        logger.LogInformation("Users resolved: {UserCount} source user(s); not usable: {Codes}.", outcomes.Count, string.Join(", ", failed));
        return _outcomes = outcomes;

        // A person who left: the departed policy says which contact stands for them, and the person is no acting user.
        UserOutcome Departed(MappedUser user, bool ofAUser)
        {
            if (ofAUser)
            {
                return new(null, UserCodes.ContactOfAUser, null, UserCodes.CreatorDeparted);
            }

            if (placeholder is null)
            {
                return new(user.Key, null, null, UserCodes.CreatorDeparted); // the loader asks for the key under this policy
            }

            var account = Account(placeholder);
            return new(account.Value, account.Code, null, UserCodes.CreatorDeparted);
        }

        // A user by user principal name. Its contact matters for a person field only, not for the question who created a record.
        UserOutcome Account(string upn)
        {
            var rows = accounts.GetValueOrDefault(upn) ?? [];
            if (rows is not [var row])
            {
                return Refused(rows.Count == 0 ? UserCodes.NotFound : UserCodes.Ambiguous);
            }

            var identity = row.GetAttributeValue<bool?>(DisabledColumn) != false ? UserCodes.Disabled
                : row.GetAttributeValue<object>(ApplicationColumn) is not null ? UserCodes.Application
                : row.GetAttributeValue<EntityReference>(UnitColumn) is not { } unit || !customerUnits.Contains(unit.Id) ? UserCodes.OutsideUnits
                : null;
            if (identity is not null)
            {
                return Refused(identity);
            }

            var contact = row.GetAttributeValue<EntityReference>(ContactColumn)?.Id;
            var code = contact is not { } id ? UserCodes.WithoutContact
                : !active.Contains(id) ? UserCodes.ContactInactive
                : links.GetValueOrDefault(id)?.Count != 1 ? UserCodes.ContactShared
                : null;

            // An owner is never guessed from the placeholder.
            var isPlaceholder = string.Equals(upn, placeholder, StringComparison.OrdinalIgnoreCase);
            return new(
                code is null ? contact : null, code, isPlaceholder ? null : row.Id, isPlaceholder ? UserCodes.CreatorPlaceholder : null);

            static UserOutcome Refused(string code) => new(null, code, null, code);
        }
    }

    /// <summary>The acting user for a record whose creator column holds <paramref name="sourceValue"/>.</summary>
    /// <exception cref="InvalidOperationException"><see cref="PrepareAsync"/> has not read the users.</exception>
    public CreatorAnswer CreatorOf(object? sourceValue)
    {
        var outcomes = Prepared();
        if (TransformValues.Trimmed(sourceValue) is not { } user)
        {
            return new(null, UserCodes.CreatorBlank);
        }

        return outcomes.TryGetValue(user, out var outcome) ? new(outcome.Creator, outcome.NoCreator) : new(null, UserCodes.Unmapped);
    }

    /// <summary>The outcome of the source user <paramref name="name"/>, or null when the map has no entry for it.</summary>
    /// <exception cref="InvalidOperationException"><see cref="PrepareAsync"/> has not read the users.</exception>
    internal UserOutcome? Find(string name) => Prepared().GetValueOrDefault(name);

    private Dictionary<string, UserOutcome> Prepared() =>
        _outcomes ?? throw new InvalidOperationException("The users map is used before its users were read from Dataverse.");

    /// <exception cref="StageRefusedException">No field security profile of the job's identity, or of a team of it, grants the read.</exception>
    private async Task ProveTheLinkIsReadableAsync(CancellationToken ct)
    {
        var proven = await ColumnReadProof.ProvenAsync(
            new SdkColumnReadPermissionSource(dataverse), UserTable, [ContactColumn], orAdministrator: false, ct).ConfigureAwait(false);
        if (!proven.Contains(ContactColumn))
        {
            logger.LogWarning("Users not resolved: {Code}.", UserCodes.LinkUnreadable);
            throw new StageRefusedException(UserCodes.LinkUnreadable);
        }
    }

    private async Task<Dictionary<string, List<Entity>>> UsersByUpnAsync(IEnumerable<string> upns, CancellationToken ct)
    {
        // Dataverse compares text without regard to case, so the rows are matched the same way.
        var found = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase);
        var rows = ReadInAsync(
            UserTable, [UpnColumn, DisabledColumn, ApplicationColumn, UnitColumn, ContactColumn], UpnColumn,
            upns.Distinct(StringComparer.OrdinalIgnoreCase), ct);
        await foreach (var row in rows.ConfigureAwait(false))
        {
            if (row.GetAttributeValue<string>(UpnColumn) is { } upn)
            {
                Add(found, upn, row);
            }
        }

        return found;
    }

    /// <summary>The units of the customer among those of the users who could be taken.</summary>
    private async Task<IReadOnlySet<Guid>> CustomerUnitsAsync(Dictionary<string, List<Entity>> accounts, CancellationToken ct)
    {
        var asked = accounts.Values.Where(rows => rows.Count == 1).Select(rows => rows[0])
            .Where(row => row.GetAttributeValue<bool?>(DisabledColumn) == false && row.GetAttributeValue<object>(ApplicationColumn) is null)
            .Select(row => row.GetAttributeValue<EntityReference>(UnitColumn)?.Id).OfType<Guid>().Distinct().ToList();
        return asked.Count == 0 ? new HashSet<Guid>() : await units.CustomerUnitsAmongAsync(asked, ct).ConfigureAwait(false);
    }

    /// <summary>The contacts that hold one of the source keys of the source system, as a parent is found by its key.</summary>
    private async Task<Dictionary<string, List<Guid>>> ContactsByKeyAsync(
        TableDescriptor people, string sourceSystem, IEnumerable<string> keys, CancellationToken ct)
    {
        var found = new Dictionary<string, List<Guid>>(SourceKey.Comparer);
        var rows = ReadInAsync(
            people.Table, [people.PrimaryKey, LandingColumns.SourceId], LandingColumns.SourceId, keys.Distinct(SourceKey.Comparer), ct,
            new ConditionExpression(LandingColumns.SourceSystem, ConditionOperator.Equal, sourceSystem));
        await foreach (var row in rows.ConfigureAwait(false))
        {
            if (row.GetAttributeValue<string>(LandingColumns.SourceId) is { } key)
            {
                Add(found, key, row.Id);
            }
        }

        return found;
    }

    /// <summary>Who is linked to each contact: every user, whatever its state.</summary>
    private async Task<Dictionary<Guid, List<(Guid User, bool Enabled)>>> LinksAsync(List<Guid> contacts, CancellationToken ct)
    {
        var links = new Dictionary<Guid, List<(Guid User, bool Enabled)>>();
        var rows = ReadInAsync(UserTable, [ContactColumn, DisabledColumn], ContactColumn, contacts, ct);
        await foreach (var row in rows.ConfigureAwait(false))
        {
            if (row.GetAttributeValue<EntityReference>(ContactColumn) is { } contact)
            {
                // A user whose state is not told counts as enabled: the entry is then refused.
                Add(links, contact.Id, (row.Id, row.GetAttributeValue<bool?>(DisabledColumn) != true));
            }
        }

        return links;
    }

    private async Task<HashSet<Guid>> ActiveContactsAsync(TableDescriptor people, List<Guid> contacts, CancellationToken ct)
    {
        var active = new HashSet<Guid>();
        var rows = ReadInAsync(people.Table, [people.PrimaryKey, StateColumn], people.PrimaryKey, contacts, ct);
        await foreach (var row in rows.ConfigureAwait(false))
        {
            if (row.GetAttributeValue<OptionSetValue>(StateColumn)?.Value == ActiveState)
            {
                active.Add(row.Id);
            }
        }

        return active;
    }

    /// <summary>The rows whose <paramref name="column"/> holds one of <paramref name="values"/>: one read for each chunk of them.</summary>
    private async IAsyncEnumerable<Entity> ReadInAsync<T>(
        string table, string[] columns, string column, IEnumerable<T> values, [EnumeratorCancellation] CancellationToken ct,
        params ConditionExpression[] others)
        where T : notnull
    {
        foreach (var chunk in values.Chunk(ChunkSize))
        {
            var query = new QueryExpression(table)
            {
                ColumnSet = new ColumnSet(columns),
                PageInfo = new PagingInfo { PageNumber = 1, Count = PageSize },
            };
            foreach (var other in others)
            {
                query.Criteria.AddCondition(other);
            }

            query.Criteria.AddCondition(column, ConditionOperator.In, [.. chunk.Cast<object>()]);
            while (true)
            {
                var page = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                foreach (var row in page.Entities)
                {
                    yield return row;
                }

                if (!page.MoreRecords)
                {
                    break;
                }

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }
    }

    private static void Add<TKey, TValue>(Dictionary<TKey, List<TValue>> lists, TKey key, TValue value)
        where TKey : notnull
    {
        if (!lists.TryGetValue(key, out var list))
        {
            lists[key] = list = [];
        }

        list.Add(value);
    }
}
