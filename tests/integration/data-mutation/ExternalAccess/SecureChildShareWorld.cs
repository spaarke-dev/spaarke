using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.AccessControl;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

/// <summary>
/// An in-memory Dataverse for the REAL <see cref="SecureChildShareSynchronizer"/> (task 149): business units, owner teams,
/// roots and child rows, answered by EVALUATING each <see cref="QueryExpression"/> — its Equal/In conditions, nested
/// And/Or filters, <c>TopCount</c>, paging and column set — against the rows.
/// </summary>
/// <remarks>
/// <para><b>Why evaluate rather than script.</b> The synchronizer's correctness rests on which rows its queries select:
/// "owned by the Secure team", "this id", "the one named team that is not the default". A double that answered by table
/// name alone would pass a query that dropped the owner predicate — and that query mirrors ordinary rows. Here a dropped
/// predicate WIDENS the match, so the ordinary decoy rows every test seeds are selected and the test fails.</para>
/// <para><b>Projection is honoured.</b> A row comes back with only the columns the query asked for, so a lookup the lineage
/// map forgot reads as absent — the child then has no route to its root and is not mirrored.</para>
/// <para>The POA plane is <see cref="FakeRecordShareTable"/> (task 063's strict double), passed in by each test.</para>
/// </remarks>
internal sealed class SecureChildShareWorld
{
    public static readonly Guid GeneralBu = Guid.Parse("06fbf21c-1872-f011-b4cb-7c1e52671ad0");
    public static readonly Guid GeneralTeam = Guid.Parse("09fbf21c-1872-f011-b4cb-7c1e52671ad0");
    public static readonly Guid SecureBu = Guid.Parse("d9ec0b6f-0000-4000-8000-000000000001");

    /// <summary>The Secure Record BU's DEFAULT team — a decoy that must never be taken for the owner team.</summary>
    public static readonly Guid SecureDefaultTeam = Guid.Parse("d9ec0b6f-0000-4000-8000-000000000002");

    /// <summary>The NAMED owner team (task 144): the owner of every secure root and secure child.</summary>
    public static readonly Guid SecureTeam = Guid.Parse("d9ec0b6f-0000-4000-8000-000000000003");

    public static readonly Guid SomeUser = Guid.Parse("8d7bad7a-e39e-f011-bbd3-7c1e5217cd7c");

    /// <summary>UAC task 194b R4b-2c (owner round 136): the restricted-content owner team — named, non-default, in the
    /// CUSTOMER's top business unit (<see cref="CustomerBu"/>, the root's direct child), no members.</summary>
    public static readonly Guid RestrictedContentTeam = Guid.Parse("0e5c0e5c-0086-4086-8086-000000000086");

    /// <summary>R4b-2c: the customer's top business unit (a direct child of the root, as dev's "Spaarke Business Unit 1")
    /// and its default team.</summary>
    public static readonly Guid CustomerBu = Guid.Parse("0e5c0e5c-0086-4086-8086-0000000000c3");
    public static readonly Guid CustomerTeam = Guid.Parse("0e5c0e5c-0086-4086-8086-0000000000c4");

    public const string SecureBuName = "Secure Record";
    public const string SecureOwnerTeamName = "Secure Record Owners";

    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = new();
    private readonly HashSet<string> _failingTables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Table, Guid Id)> _failingRowReads = new();
    private readonly HashSet<string> _endlessTables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _refusedOwnerWrites = new();
    private readonly HashSet<Guid> _ignoredOwnerWrites = new();
    private readonly List<(string Table, int AfterCount, Action<SecureChildShareWorld> Change)> _afterQueries = new();

    /// <summary>
    /// fm task 056: what the metadata read of <c>sprk_communication</c> answers (the synchronizer asks it before it reads the
    /// private-message reference columns): the table's columns, or a throw for a fault. <c>null</c> (the default) is a table
    /// without those columns, which is how every other test of this world reads.
    /// </summary>
    public Func<IReadOnlyDictionary<string, ColumnMetadata>>? CommunicationColumnMetadata { get; set; }

    /// <summary>#2091 round 4: how many single-row reads (<see cref="Retrieve"/>) this world answered.</summary>
    public int RowReads { get; private set; }

    /// <summary>Every table queried, in order.</summary>
    public List<string> QueriedTables { get; } = new();

    /// <summary>#2143 round 7 (R7e): every query asked, in order (one entry per page read).</summary>
    public List<QueryExpression> Queries { get; } = new();

    /// <summary>
    /// The NAMED owner team of THIS world (task 148): <see cref="SecureTeam"/> unless the world was built to match another
    /// harness's ids (<see cref="Standard(Guid, Guid)"/>). <see cref="SecureRoot"/> and <see cref="SecureChild"/> use it.
    /// </summary>
    public Guid OwnerTeam { get; private init; } = SecureTeam;

    /// <summary>The Secure Record BU of THIS world (task 148).</summary>
    public Guid OwnerTeamBusinessUnit { get; private init; } = SecureBu;

    /// <summary>
    /// Task 148: every owner write (an <c>ownerid</c> update), in order, with the shared sequence when <see cref="Sequence"/>
    /// is set — so a test can order a child's re-own against the share writes and the root's own updates.
    /// </summary>
    public List<(string Table, Guid Id, DataversePrincipalRef Owner, int Sequence)> OwnerWrites { get; } = new();

    /// <summary>Task 148: the sequence a host harness shares with its own recorded writes (null = 0).</summary>
    public Func<int>? Sequence { get; set; }

    /// <summary>A world with the Secure Record BU, its default team, two near-miss decoys and the named team.</summary>
    public static SecureChildShareWorld Standard() => Standard(SecureBu, SecureTeam);

    /// <summary>
    /// The standard world with the Secure Record BU and its named owner team carrying the given ids (task 148) — so a host
    /// harness whose own Dataverse double resolves those ids (the provisioning fixture) and this world agree on which team
    /// isolates a record. A user in the general BU (<see cref="SomeUser"/>) is seeded too.
    /// </summary>
    public static SecureChildShareWorld Standard(Guid secureBu, Guid secureTeam)
    {
        var world = new SecureChildShareWorld { OwnerTeam = secureTeam, OwnerTeamBusinessUnit = secureBu };
        world.Add("businessunit", GeneralBu, ("name", "Spaarke"));
        // R4b-2: the general unit is the ROOT business unit (no parent); the Secure Record unit sits under it.
        world.Add("businessunit", secureBu, ("name", SecureBuName), ("parentbusinessunitid", new EntityReference("businessunit", GeneralBu)));
        world.Team(GeneralTeam, GeneralBu, "Spaarke", isDefault: true, teamType: 0);
        world.Team(SecureDefaultTeam, secureBu, SecureBuName, isDefault: true, teamType: 0);
        world.Team(Guid.NewGuid(), secureBu, SecureOwnerTeamName, isDefault: false, teamType: 1); // access team, right name
        world.Team(Guid.NewGuid(), secureBu, SecureOwnerTeamName + " Extra", isDefault: false, teamType: 0);
        world.Team(secureTeam, secureBu, SecureOwnerTeamName, isDefault: false, teamType: 0);
        // R4b-2c: the customer's top unit, beside the Secure Record unit, holds the restricted-content owner team.
        world.Add("businessunit", CustomerBu, ("name", "Spaarke Business Unit 1"), ("parentbusinessunitid", new EntityReference("businessunit", GeneralBu)));
        world.Team(CustomerTeam, CustomerBu, "Spaarke Business Unit 1", isDefault: true, teamType: 0);
        // R4b-4 (A-F2): an ACCESS team and a GROUP team with the restricted-content name, before the real one, so a team
        // query that dropped teamtype = 0 (Owner) matches two rows (or a decoy first).
        world.Team(Guid.NewGuid(), CustomerBu,
            Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 1);
        world.Team(Guid.NewGuid(), CustomerBu,
            Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 2);
        world.Team(RestrictedContentTeam, CustomerBu,
            Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 0);
        world.User(SomeUser, GeneralBu);
        return world;
    }

    /// <summary>A systemuser in a business unit — what a user-owned row's <c>owningbusinessunit</c> derives from (task 148).</summary>
    public SecureChildShareWorld User(Guid id, Guid businessUnit) =>
        Add("systemuser", id, ("businessunitid", new EntityReference("businessunit", businessUnit)));

    /// <summary>#2072: a DISABLED systemuser — Dataverse keeps its oid and business unit, and the BFF must never resolve it (#1576).</summary>
    public SecureChildShareWorld DisabledUser(Guid id, Guid businessUnit) =>
        Add("systemuser", id, ("businessunitid", new EntityReference("businessunit", businessUnit)), ("isdisabled", true));

    /// <summary>An environment with no Secure Record BU at all.</summary>
    public static SecureChildShareWorld WithoutSecureBusinessUnit()
    {
        var world = new SecureChildShareWorld();
        world.Add("businessunit", GeneralBu, ("name", "Spaarke"));
        world.Team(GeneralTeam, GeneralBu, "Spaarke", isDefault: true, teamType: 0);
        return world;
    }

    public SecureChildShareWorld Team(Guid id, Guid businessUnit, string name, bool isDefault, int teamType) =>
        Add("team", id,
            ("businessunitid", new EntityReference("businessunit", businessUnit)),
            ("name", name), ("isdefault", isDefault), ("teamtype", new OptionSetValue(teamType)));

    /// <summary>A secure root: owned by the named team, flagged.</summary>
    public SecureChildShareWorld SecureRoot(string table, Guid id) =>
        Add(table, id, ("owningteam", TeamRef(OwnerTeam)), ("sprk_issecure", true));

    /// <summary>An ordinary root, owned by the general BU's default team.</summary>
    public SecureChildShareWorld OrdinaryRoot(string table, Guid id) =>
        Add(table, id, ("owningteam", TeamRef(GeneralTeam)), ("sprk_issecure", false));

    /// <summary>A root flagged secure whose provisioning did not complete (still owned by an ordinary team).</summary>
    public SecureChildShareWorld FlaggedNotIsolatedRoot(string table, Guid id) =>
        Add(table, id, ("owningteam", TeamRef(GeneralTeam)), ("sprk_issecure", true));

    /// <summary>
    /// A root owned by an ordinary team whose <c>sprk_issecure</c> comes back EMPTY — the field-secured value masked from
    /// this identity (task 150, round 17 item 3): the row carries no value for the column at all.
    /// </summary>
    public SecureChildShareWorld MaskedFlagNotIsolatedRoot(string table, Guid id) =>
        Add(table, id, ("owningteam", TeamRef(GeneralTeam)));

    /// <summary>A child owned by the Secure team, filed through the given lookups (column, target table, target id).</summary>
    public SecureChildShareWorld SecureChild(string table, Guid id, params (string Column, string Target, Guid TargetId)[] lookups) =>
        Child(table, id, ("owningteam", TeamRef(OwnerTeam)), lookups);

    /// <summary>A child owned by an ORDINARY team (a pre-146 row, or a child of an ordinary record).</summary>
    public SecureChildShareWorld OrdinaryChild(string table, Guid id, params (string Column, string Target, Guid TargetId)[] lookups) =>
        Child(table, id, ("owningteam", TeamRef(GeneralTeam)), lookups);

    /// <summary>A child owned by a USER (a run-as-user, client-created or pre-146 row).</summary>
    public SecureChildShareWorld UserOwnedChild(string table, Guid id, params (string Column, string Target, Guid TargetId)[] lookups) =>
        Child(table, id, ("owninguser", new EntityReference("systemuser", SomeUser)), lookups);

    private SecureChildShareWorld Child(
        string table, Guid id, (string, object) owner, (string Column, string Target, Guid TargetId)[] lookups)
        => Add(table, id, lookups.Select(l => (l.Column, (object)new EntityReference(l.Target, l.TargetId)))
            .Prepend(owner).ToArray());

    /// <summary>#2091 round 3: what a query of a <see cref="FailingQueriesOf"/> table throws instead of the Dataverse fault
    /// (a <see cref="TaskCanceledException"/> models an HttpClient timeout).</summary>
    public Func<Exception>? QueryFault { get; set; }

    /// <summary>Makes every query of one table throw (a Dataverse fault).</summary>
    public SecureChildShareWorld FailingQueriesOf(string table)
    {
        _failingTables.Add(table);
        return this;
    }

    /// <summary>Task 147: lets every table be queried again (a transient Dataverse fault that has cleared).</summary>
    public SecureChildShareWorld ClearQueryFaults()
    {
        _failingTables.Clear();
        _failingIdListReads.Clear();
        _failingLikeReads.Clear();
        return this;
    }

    private readonly HashSet<string> _failingLikeReads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>UAC task 194b R4b-2c (F3c): makes every query of one table with a text match (<c>LIKE</c>, in any filter) throw —
    /// the Decision Record steps read — while its other queries still answer.</summary>
    public SecureChildShareWorld FailingLikeReadsOf(string table)
    {
        _failingLikeReads.Add(table);
        return this;
    }

    /// <summary>True when <paramref name="filter"/> or a filter below it holds a <c>LIKE</c> condition.</summary>
    internal static bool HasLike(FilterExpression filter) =>
        filter.Conditions.Any(c => c.Operator == ConditionOperator.Like) || filter.Filters.Any(HasLike);

    /// <summary>
    /// Makes every read of ONE row by its id throw (task 149 r1: a lineage fault on one record — the walk's single-row
    /// reads of a root or an intermediate). Queries that do not name the row by id still answer.
    /// </summary>
    public SecureChildShareWorld FailingRowReadsOf(string table, Guid id)
    {
        _failingRowReads.Add((table, id));
        return this;
    }

    private readonly Dictionary<(string Table, Guid Id), (Func<int, bool> Fails, int Reads)> _transientRowReadFaults = new();

    /// <summary>
    /// #2143 round 9: a TRANSIENT fault on the query reads of ONE row by its id (<c>&lt;table&gt;id = id</c>): the reads, counted
    /// from 1 in the order they are asked, for which <paramref name="fails"/> answers <c>true</c> throw; every other read answers.
    /// </summary>
    public SecureChildShareWorld TransientRowReadFaultsOf(string table, Guid id, Func<int, bool> fails)
    {
        _transientRowReadFaults[(table, id)] = (fails, 0);
        _transientRowReadFaultsFired[(table, id)] = 0;
        return this;
    }

    private readonly Dictionary<(string Table, Guid Id), int> _transientRowReadFaultsFired = new();

    /// <summary>
    /// #2143 round 10: how many of <see cref="TransientRowReadFaultsOf"/>'s faults on that row actually fired — so a test that
    /// relies on one cannot pass vacuously when a read is added earlier and the fault lands on another step.
    /// </summary>
    public int TransientRowReadFaultsFired(string table, Guid id) =>
        _transientRowReadFaultsFired.TryGetValue((table, id), out var fired) ? fired : 0;

    private readonly HashSet<(string Table, Guid Id)> _failingIdListReads = new();

    /// <summary>
    /// Task 173: makes every read of ONE row through an id LIST (<c>id IN (…)</c>, the parent walk's batched read) throw.
    /// Listings that do not name the row by id still answer. <see cref="ClearQueryFaults"/> clears it.
    /// </summary>
    public SecureChildShareWorld FailingIdListReadsOf(string table, Guid id)
    {
        _failingIdListReads.Add((table, id));
        return this;
    }

    private readonly Dictionary<(string Table, Guid Id), (Func<int, bool> Fails, int Reads, int Fired)> _transientIdListReadFaults = new();

    /// <summary>
    /// Owner round 122 fix round 1 (B): a TRANSIENT fault on the id-LIST reads (<c>id IN (…)</c>, the parent walk's batched
    /// read) that name ONE row: those reads, counted from 1 in the order they are asked, for which <paramref name="fails"/>
    /// answers <c>true</c> throw; every other read answers.
    /// </summary>
    public SecureChildShareWorld TransientIdListReadFaultsOf(string table, Guid id, Func<int, bool> fails)
    {
        _transientIdListReadFaults[(table, id)] = (fails, 0, 0);
        return this;
    }

    /// <summary>How many of <see cref="TransientIdListReadFaultsOf"/>'s faults on that row actually fired.</summary>
    public int TransientIdListReadFaultsFired(string table, Guid id) =>
        _transientIdListReadFaults.TryGetValue((table, id), out var fault) ? fault.Fired : 0;

    /// <summary>
    /// Makes every PAGED query of one table report more rows to come, however many pages have been read (task 149 r2: a
    /// table larger than the synchronizer's page ceiling, without seeding a hundred thousand rows).
    /// </summary>
    public SecureChildShareWorld EndlessPagesOf(string table)
    {
        _endlessTables.Add(table);
        return this;
    }

    /// <summary>
    /// #2750: answers a PAGED query at most this many rows a page (the next page continues after them), so a listing reaches
    /// its page ceiling with a few rows instead of a hundred thousand. Null: the page size the query asks for.
    /// </summary>
    public int? MaxRowsPerPage { get; set; }

    /// <summary>Task 175: every access-record (<c>sprk_accessinheritance</c>) write, in order.</summary>
    public List<(string Table, Guid Id, string Text)> AccessRecordWrites { get; } = new();

    /// <summary>
    /// Task 175 fix round: the BFF has lost READ on the field-secured <c>sprk_accessinheritance</c> (its writes still land) —
    /// every read answers the column as empty, as Dataverse does for a secured column the caller cannot read.
    /// </summary>
    public bool HidesAccessRecords { get; set; }

    private readonly HashSet<Guid> _refusedAccessRecordWrites = new();

    /// <summary>Task 175: an access-record write to THIS row throws (recorded first).</summary>
    public SecureChildShareWorld RefusingAccessRecordWritesOf(Guid id)
    {
        _refusedAccessRecordWrites.Add(id);
        return this;
    }

    /// <summary>Task 189: access-record writes to THIS row succeed again.</summary>
    public SecureChildShareWorld AcceptingAccessRecordWritesOf(Guid id)
    {
        _refusedAccessRecordWrites.Remove(id);
        return this;
    }

    /// <summary>Task 173: every <c>sprk_accesspermission</c> write, in order.</summary>
    public List<(string Table, Guid Id, int Value)> AccessPermissionWrites { get; } = new();

    /// <summary>
    /// Task 189: the updates that carried BOTH the value and the own-narrowing record (each is also in
    /// <see cref="AccessPermissionWrites"/> and <see cref="AccessRecordWrites"/>).
    /// </summary>
    public List<(string Table, Guid Id)> CombinedAccessWrites { get; } = new();

    /// <summary>
    /// Task 189: this environment's documents lack the own-narrowing record column (<c>sprk_accessinheritance</c>) — the
    /// schema script has not run. Read by the probe of <see cref="CoreAncestorsOver"/>. Fix round C (K2): a query, read or
    /// write of a document that names the column then fails, as Dataverse refuses an attribute the table does not have.
    /// </summary>
    public bool DocumentsLackAccessRecordColumn { get; set; }

    /// <summary>
    /// #4311: this environment's communications HAVE the own-narrowing record column (the schema script ran). Off by default,
    /// as on DEV today: a communication is then decided raise-only, and a query, read or write of a communication that names
    /// the column fails, as Dataverse refuses an attribute the table does not have.
    /// </summary>
    public bool CommunicationsHaveAccessRecordColumn { get; set; }

    private void RefuseMissingAccessRecordColumn(string table, IEnumerable<string> columns)
    {
        if (DocumentsLackAccessRecordColumn && string.Equals(table, "sprk_document", StringComparison.OrdinalIgnoreCase)
            && columns.Contains("sprk_accessinheritance", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test: sprk_document has no sprk_accessinheritance in this environment.");
        if (!CommunicationsHaveAccessRecordColumn && string.Equals(table, "sprk_communication", StringComparison.OrdinalIgnoreCase)
            && columns.Contains("sprk_accessinheritance", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Test: sprk_communication has no sprk_accessinheritance in this environment.");
    }

    private readonly List<(string Table, Guid Id, Action<SecureChildShareWorld> Change)> _beforeAccessRecordReads = new();

    /// <summary>
    /// Task 189: changes the world once, right BEFORE it answers a by-id read (<c>{table}id = id</c>) of this row that asks
    /// for its own-narrowing record — a user's edit landing between the reconciler's listing and its re-read.
    /// </summary>
    public SecureChildShareWorld BeforeAccessRecordReadOf(string table, Guid id, Action<SecureChildShareWorld> change)
    {
        _beforeAccessRecordReads.Add((table, id, change));
        return this;
    }

    private readonly HashSet<Guid> _refusedAccessPermissionWrites = new();

    /// <summary>Task 173: an Access Permission write to THIS row throws (recorded first).</summary>
    public SecureChildShareWorld RefusingAccessPermissionWritesOf(Guid id)
    {
        _refusedAccessPermissionWrites.Add(id);
        return this;
    }

    /// <summary>Task 148: an owner write to THIS row throws (recorded first) — Dataverse refusing the re-own.</summary>
    public SecureChildShareWorld RefusingOwnerWritesOf(Guid id)
    {
        _refusedOwnerWrites.Add(id);
        return this;
    }

    private readonly Dictionary<Guid, Exception> _ownerWriteFaults = new();

    /// <summary>
    /// UAC task 099b review round 5: an owner write to THIS row throws <paramref name="fault"/> (recorded first) — Dataverse
    /// refusing the re-own with a specific fault, e.g. the Web API client's bare 403 on a privilege check.
    /// </summary>
    public SecureChildShareWorld RefusingOwnerWritesOf(Guid id, Exception fault)
    {
        _ownerWriteFaults[id] = fault;
        return this;
    }

    /// <summary>Task 148: an owner write to THIS row is accepted (recorded) but not applied — the read-back must catch it.</summary>
    public SecureChildShareWorld IgnoringOwnerWritesOf(Guid id)
    {
        _ignoredOwnerWrites.Add(id);
        return this;
    }

    /// <summary>Task 148: lets owner writes to this row through again (the fault cleared before a second call).</summary>
    public SecureChildShareWorld ClearOwnerWriteFaults()
    {
        _refusedOwnerWrites.Clear();
        _ignoredOwnerWrites.Clear();
        _ownerWriteFaults.Clear();
        return this;
    }

    /// <summary>
    /// Task 147 r1: changes the world once, right after the <paramref name="count"/>-th query of <paramref name="table"/> has
    /// been answered — the state between two reads of the same thing (e.g. a second Secure Record Owners team appearing
    /// between the job's own team check and the synchronizer's).
    /// </summary>
    public SecureChildShareWorld AfterQueriesOf(string table, int count, Action<SecureChildShareWorld> change)
    {
        _afterQueries.Add((table, count, change));
        return this;
    }

    /// <summary>Task 147 r1: deletes a row (a record removed between two runs).</summary>
    public SecureChildShareWorld Remove(string table, Guid id)
    {
        _rows.Remove((table, id));
        return this;
    }

    /// <summary>True when the row exists.</summary>
    public bool Has(string table, Guid id) => _rows.ContainsKey((table, id));

    /// <summary>Task 158 r1: every row delete, in order (the isolated-create compensation).</summary>
    public List<(string Table, Guid Id)> Deletes { get; } = new();

    /// <summary>Task 158 r1: a host harness removing its own copy of a deleted row.</summary>
    public Action<string, Guid>? OnDeleted { get; set; }

    /// <summary>Task 158 r1: deletes from this row fail (Dataverse refusing the compensation delete).</summary>
    public bool DeletesFail { get; set; }

    /// <summary>
    /// Task 158 r1c-v1 (verifier item 2): deletes ANSWER success but the row survives — only a read-back can tell (the
    /// shape task 133's "accepted, not applied" revoke double models for shares).
    /// </summary>
    public bool DeletesIgnored { get; set; }

    /// <summary>Task 158 r1: an <see cref="IGenericEntityService.DeleteAsync"/> of this world.</summary>
    public void Delete(string table, Guid id)
    {
        Deletes.Add((table, id));
        if (DeletesFail)
            throw new InvalidOperationException("Test: Dataverse refused the delete.");
        if (DeletesIgnored)
            return;
        _rows.Remove((table, id));
        OnDeleted?.Invoke(table, id);
    }

    /// <summary>A row's current owner (team first, then user), or null.</summary>
    public DataversePrincipalRef? OwnerOf(string table, Guid id) =>
        !_rows.TryGetValue((table, id), out var row)
            ? null
            : row.GetAttributeValue<EntityReference>("owningteam") is { } team
                ? DataversePrincipalRef.Team(team.Id)
                : row.GetAttributeValue<EntityReference>("owninguser") is { } user
                    ? DataversePrincipalRef.User(user.Id)
                    : null;

    /// <summary>Task 175: a column's current value on a row (<c>default</c> when the row or the column is absent).</summary>
    public T? ValueOf<T>(string table, Guid id, string column) =>
        _rows.TryGetValue((table, id), out var row) && row.Attributes.TryGetValue(column, out var value) && value is T typed
            ? typed
            : default;

    /// <summary>Task 148: sets a column on an existing row (a host harness mirroring its root's flag).</summary>
    public void Set(string table, Guid id, string column, object? value)
    {
        if (!_rows.TryGetValue((table, id), out var row))
            return;
        if (value is null)
            row.Attributes.Remove(column);
        else
            row[column] = value;
    }

    /// <summary>
    /// Task 147: stamps a row's <c>modifiedon</c>, as any write would (a row created or edited outside the product, which
    /// the reconciliation job's recent-changes pass lists).
    /// </summary>
    public SecureChildShareWorld Modified(string table, Guid id, DateTime atUtc)
    {
        Set(table, id, "modifiedon", DateTime.SpecifyKind(atUtc, DateTimeKind.Utc));
        return this;
    }

    /// <summary>
    /// Task 148: applies an owner change the way Dataverse does — the team or user owner replaces the other — without
    /// recording it (a host harness mirroring an owner move IT recorded).
    /// </summary>
    public void MoveOwner(string table, Guid id, DataversePrincipalRef owner)
    {
        if (!_rows.TryGetValue((table, id), out var row))
            return;
        row.Attributes.Remove("owningteam");
        row.Attributes.Remove("owninguser");
        if (owner.Kind == DataversePrincipalKind.Team)
            row["owningteam"] = TeamRef(owner.Id);
        else
            row["owninguser"] = new EntityReference("systemuser", owner.Id);
    }

    /// <summary>
    /// Task 148: an <see cref="IGenericEntityService.UpdateAsync"/> of this world. Only owner changes are modelled (the
    /// reconciler's one write); anything else is a test failure.
    /// </summary>
    public void Update(string table, Guid id, Dictionary<string, object> fields)
    {
        RefuseMissingAccessRecordColumn(table, fields.Keys);
        // Task 189 (D7 T7a): a document's value and its own-narrowing record, in ONE update. Both are recorded (in
        // AccessPermissionWrites and AccessRecordWrites) before a refusal of either throws; neither lands when one is refused.
        if (fields.Count == 2
            && fields.TryGetValue("sprk_accesspermission", out var both) && both is OptionSetValue bothOption
            && fields.TryGetValue("sprk_accessinheritance", out var bothRecord) && bothRecord is string bothText)
        {
            AccessPermissionWrites.Add((table, id, bothOption.Value));
            AccessRecordWrites.Add((table, id, bothText));
            CombinedAccessWrites.Add((table, id));
            if (_refusedAccessPermissionWrites.Contains(id))
                throw new InvalidOperationException("Test: Dataverse refused the Access Permission write.");
            if (_refusedAccessRecordWrites.Contains(id))
                throw new InvalidOperationException("Test: Dataverse refused the access-record write.");
            if (!_rows.TryGetValue((table, id), out var bothTarget))
                throw new InvalidOperationException($"Test: {table} {id} does not exist.");
            bothTarget["sprk_accesspermission"] = bothOption;
            bothTarget["sprk_accessinheritance"] = bothText;
            return;
        }

        // Task 173: the inherited Access Permission pass writes ONE column, sprk_accesspermission.
        if (fields.Count == 1 && fields.TryGetValue("sprk_accesspermission", out var level) && level is OptionSetValue option)
        {
            AccessPermissionWrites.Add((table, id, option.Value));
            if (_refusedAccessPermissionWrites.Contains(id))
                throw new InvalidOperationException("Test: Dataverse refused the Access Permission write.");
            if (!_rows.TryGetValue((table, id), out var target))
                throw new InvalidOperationException($"Test: {table} {id} does not exist.");
            target["sprk_accesspermission"] = option;
            return;
        }

        // Task 175 (round 87): the follow writes ONE column, the access record (sprk_accessinheritance).
        if (fields.Count == 1 && fields.TryGetValue("sprk_accessinheritance", out var marker) && marker is string text)
        {
            AccessRecordWrites.Add((table, id, text));
            if (_refusedAccessRecordWrites.Contains(id))
                throw new InvalidOperationException("Test: Dataverse refused the access-record write.");
            if (!_rows.TryGetValue((table, id), out var row))
                throw new InvalidOperationException($"Test: {table} {id} does not exist.");
            row["sprk_accessinheritance"] = text;
            return;
        }

        if (!fields.TryGetValue("ownerid", out var value) || value is not EntityReference owner || fields.Count != 1)
            throw new NotSupportedException($"The test world models owner updates only (got {string.Join(",", fields.Keys)}).");

        var principal = owner.LogicalName == "team" ? DataversePrincipalRef.Team(owner.Id) : DataversePrincipalRef.User(owner.Id);
        OwnerWrites.Add((table, id, principal, Sequence?.Invoke() ?? 0));
        if (_refusedOwnerWrites.Contains(id))
            throw new InvalidOperationException("Test: Dataverse refused the re-own.");
        if (_ownerWriteFaults.TryGetValue(id, out var fault))
            throw fault;
        if (_ignoredOwnerWrites.Contains(id))
            return;
        MoveOwner(table, id, principal);
    }

    /// <summary>
    /// #2143: an <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/> of this world — <see cref="Update"/>'s rules,
    /// applied only while the row's <c>versionnumber</c> (a column, as the Web API doubles here read it; <see cref="Add"/>
    /// starts it at 1) is still <paramref name="version"/>, then bumped; otherwise Dataverse's version mismatch
    /// (<see cref="System.Data.DBConcurrencyException"/>) and nothing is written.
    /// </summary>
    public void UpdateIfVersion(string table, Guid id, string version, Dictionary<string, object> fields) =>
        IfVersion(table, id, version, () => Update(table, id, fields));

    private void IfVersion(string table, Guid id, string version, Action write)
    {
        var current = ValueOf<long?>(table, id, "versionnumber")?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!string.Equals(current, version, StringComparison.Ordinal))
            throw new System.Data.DBConcurrencyException($"Test: {table} {id} is at version {current}, not {version}.");
        write();
        Set(table, id, "versionnumber", (ValueOf<long?>(table, id, "versionnumber") ?? 0L) + 1);
    }

    /// <summary>Ontology task 144: every core-ancestor stamp write (<see cref="RestamperOver"/>), in order, as sent.</summary>
    public List<(string Table, Guid Id, Dictionary<string, object> Fields)> StampWrites { get; } = new();

    /// <summary>
    /// Ontology task 144: a write of stamp columns only (a value, or DBNull to clear one) — what the restamper sends. Only the
    /// <see cref="RestamperOver"/> double routes here; <see cref="Update"/> stays strict (owner and access columns only).
    /// </summary>
    public void ApplyStampWrite(string table, Guid id, Dictionary<string, object> fields)
    {
        if (fields.Count == 0 || !fields.Keys.All(StampColumns.Contains))
            throw new NotSupportedException($"The restamper double writes stamp columns only (got {string.Join(",", fields.Keys)}).");

        StampWrites.Add((table, id, new Dictionary<string, object>(fields)));
        if (!_rows.TryGetValue((table, id), out var row))
            throw new InvalidOperationException($"Test: {table} {id} does not exist.");
        foreach (var (column, stamp) in fields)
        {
            if (stamp is DBNull)
                row.Attributes.Remove(column);
            else
                row[column] = stamp;
        }
    }

    /// <summary><see cref="ApplyStampWrite"/> under <see cref="UpdateIfVersion"/>'s row-version rule.</summary>
    public void ApplyStampWriteIfVersion(string table, Guid id, string version, Dictionary<string, object> fields) =>
        IfVersion(table, id, version, () => ApplyStampWrite(table, id, fields));

    private static readonly HashSet<string> StampColumns = new(
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Ontology task 144: one row by id with the requested columns only (an empty list answers the row with none), or
    /// Dataverse's ObjectDoesNotExist fault — an <see cref="IGenericEntityService.RetrieveAsync"/> of this world.
    /// </summary>
    /// <remarks>#2091 round 4: counted in <see cref="RowReads"/>.</remarks>
    public Entity Retrieve(string table, Guid id, string[]? columns)
    {
        RowReads++;
        RefuseMissingAccessRecordColumn(table, columns ?? []);
        if (_failingRowReads.Contains((table, id)))
            throw new InvalidOperationException($"Test: this {table} row cannot be read.");
        if (!_rows.TryGetValue((table, id), out var row))
            throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969 },
                new System.ServiceModel.FaultReason($"{table} {id} does not exist"));
        return Project(row, columns is null ? new ColumnSet(true) : new ColumnSet(columns));
    }

    public SecureChildShareWorld Add(string table, Guid id, params (string Column, object Value)[] columns)
    {
        var row = new Entity(table, id);
        // #1943: a project, matter or work assignment always has a modifiedon in Dataverse, and the reconciliation job's
        // recent-changes pass reconciles a secure record whose own modifiedon is in its window (one with none counts as
        // changed). A record a test does not touch was therefore last modified long ago; Modified() moves it.
        if (SecureChildLineage.IsRoot(table))
            row["modifiedon"] = RecordsLastModified;
        foreach (var (column, value) in columns)
            row[column] = value;
        // #2072: Dataverse ALWAYS returns isdisabled on a systemuser, and the BFF's user queries filter isdisabled = false
        // (#1576). A seeded user that carries no value for it would never match that condition (Matches treats an absent
        // column as no match), so the user must say "enabled" unless the test marked it disabled.
        if (table == "systemuser" && !row.Attributes.ContainsKey("isdisabled"))
            row["isdisabled"] = false;
        // #2143: every Dataverse row carries a versionnumber; the re-file's conditional owner write is conditioned on it.
        if (!row.Attributes.ContainsKey("versionnumber"))
            row["versionnumber"] = 1L;
        _rows[(table, id)] = row;
        return this;
    }

    /// <summary>#1943: when a project, matter or work assignment a test does not touch was last modified.</summary>
    public static readonly DateTime RecordsLastModified = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static EntityReference TeamRef(Guid id) => new("team", id);

    /// <summary>The REAL synchronizer over this world and the given share table (and, when given, a logger to read).</summary>
    public SecureChildShareSynchronizer Synchronizer(
        FakeRecordShareTable shares, SecureShareNoAccessGuard? noAccessGuard = null,
        Microsoft.Extensions.Logging.ILogger<SecureChildShareSynchronizer>? logger = null)
        => SynchronizerOver(() => this, shares, noAccessGuard, logger);

    /// <summary>
    /// The REAL synchronizer over whichever world <paramref name="current"/> answers at query time — for a shared host
    /// fixture whose world changes per test — and any share seam. <paramref name="noAccessGuard"/> is task 143's REAL guard;
    /// by default one that walls nobody (<see cref="NobodyWalled"/>).
    /// </summary>
    public static SecureChildShareSynchronizer SynchronizerOver(
        Func<SecureChildShareWorld> current, IDataverseRecordShareService shares, SecureShareNoAccessGuard? noAccessGuard = null,
        Microsoft.Extensions.Logging.ILogger<SecureChildShareSynchronizer>? logger = null)
        => new(EntitiesOver(current).Object, shares, noAccessGuard ?? NobodyWalled(), Configuration(),
            logger ?? NullLogger<SecureChildShareSynchronizer>.Instance);

    /// <summary>
    /// Task 143's REAL guard over flags that call every record NOT secure — so it answers
    /// <see cref="SecureShareWallOutcome.NotSecure"/> and walls nobody. The default for tests that are not about the No
    /// Access list; the walled cases build the guard over secure flags and a deny-list entry.
    /// </summary>
    public static SecureShareNoAccessGuard NobodyWalled() =>
        new(new GrantPolicyTestDoubles.FlagStubParticipationService(defaultFlags: RootRecordFlags.None),
            new GrantPolicyTestDoubles.SeamNoAccessListReader(),
            new Sprk.Bff.Api.Tests.AccessControl.IdentityBinding.InMemoryContactIdentityStore(),
            AssignedAccessTestDoubles.NoFilingRows(),
            NullLogger<SecureShareNoAccessGuard>.Instance);

    /// <summary>
    /// A strict <see cref="IGenericEntityService"/> whose queries this world answers, and whose owner updates it applies
    /// (task 148); callers add other setups.
    /// </summary>
    public static Mock<IGenericEntityService> EntitiesOver(Func<SecureChildShareWorld> current)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(current().Answer(query)));
        entities.WithUnsecuredFilingColumns();
        // fm task 056: the columns of sprk_communication (the private-message reference columns are read where they exist).
        entities
            .Setup(e => e.GetColumnMetadataAsync("sprk_communication", It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(
                UnsecuredFilingColumns.With(current().CommunicationColumnMetadata?.Invoke())));
        // 194b: a single-row read (the record-type catalog row a Signal's or Decision Record's core pair names).
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => Task.FromResult(current().Retrieve(table, id, columns)));
        entities
            .Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) =>
            {
                current().Update(table, id, fields);
                return Task.CompletedTask;
            });
        entities
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(),
                It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                current().UpdateIfVersion(table, id, version, fields);
                return Task.CompletedTask;
            });
        entities
            .Setup(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, CancellationToken _) =>
            {
                current().Delete(table, id);
                return Task.CompletedTask;
            });
        return entities;
    }

    /// <summary>
    /// Task 148: the REAL <see cref="SecureChildReconciler"/> over this world — the REAL ownership resolver and the REAL
    /// synchronizer over the same rows, the given share seam, and <paramref name="webApi"/> for the platform-cascade rows.
    /// </summary>
    public static SecureChildReconciler ReconcilerOver(
        Func<SecureChildShareWorld> current, IDataverseRecordShareService shares,
        Spaarke.Dataverse.DataverseWebApiClient webApi, SecureShareNoAccessGuard? noAccessGuard = null,
        Sprk.Bff.Api.Services.Ai.Membership.IMembershipCacheInvalidator? accessCacheInvalidator = null,
        Sprk.Bff.Api.Services.Communication.IThreadResolver? threads = null,
        Sprk.Bff.Api.Services.Dataverse.Privileges.IDataversePrivilegeChecker? ownerPrivileges = null,
        Sprk.Bff.Api.Services.Signals.GateDecisionRecordSharing? gateDecisionRecords = null,
        Sprk.Bff.Api.Services.Documents.DocumentContainerRelocator? relocator = null,
        Microsoft.Extensions.Logging.ILogger<SecureChildReconciler>? logger = null,
        Microsoft.Extensions.Logging.ILogger<SecureChildShareSynchronizer>? sharesLogger = null,
        Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessStore? links = null,
        Sprk.Bff.Api.Infrastructure.Dataverse.DirectMessageOwnerTeam? directMessageOwnerTeam = null,
        ExternalTeamShareSynchronizer? externalTeam = null, IConfiguration? configuration = null)
    {
        var entities = EntitiesOver(current).Object;
        configuration ??= Configuration();
        var resolver = new Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver(
            entities, configuration, NullLogger<Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver>.Instance);
        var synchronizer = new SecureChildShareSynchronizer(
            entities, shares, noAccessGuard ?? NobodyWalled(), configuration,
            sharesLogger ?? NullLogger<SecureChildShareSynchronizer>.Instance, externalTeam); // uac-r2 191c: the L1 hooks' engine, when a test composes it
        return new SecureChildReconciler(
            entities, resolver, synchronizer, webApi, configuration, logger ?? NullLogger<SecureChildReconciler>.Instance,
            gateDecisionRecords ?? new Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld().Sharing, // ontology 042b: a gate-record double over an empty world
            accessCacheInvalidator, threads, ownerPrivileges, relocator,
            coreAncestors: CoreAncestorsOver(current), // 194b: a Signal's or Decision Record's subject stamps
            people: AssignedAccessTestDoubles.Representation(links ?? new AssignedAccessTestDoubles.FakeAssignedAccessStore()), // 194b F1-c: the To Do job's predicate (nobody linked); task 193: through ContactUserRepresentation
            recordShares: shares, // uac-r2 task 198 Part D: the Restricted filing bar's share seam, as the host composes it
            directMessageOwnerTeam: directMessageOwnerTeam); // task 198 Part C: the Direct participants' re-grant after a re-file
    }

    /// <summary>
    /// Ontology task 144: the REAL <see cref="Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper"/> over this world — its
    /// resolver and its cascade read these rows (single-row reads included) and its stamp writes land here
    /// (<see cref="ApplyStampWrite"/>, <see cref="StampWrites"/>), so a re-file's re-stamp and the ownership pass after it see the
    /// same rows, as in Dataverse. Every other write keeps <see cref="Update"/>'s strict rules.
    /// </summary>
    public static Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper RestamperOver(Func<SecureChildShareWorld> current)
    {
        var entities = EntitiesOver(current);
        entities
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) => Task.FromResult(current().Retrieve(table, id, columns)));
        entities
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                // The restamper's stamp-only writes; anything else goes to the strict world.
                if (fields.Count > 0 && fields.Keys.All(StampColumns.Contains))
                    current().ApplyStampWriteIfVersion(table, id, version, fields);
                else
                    current().UpdateIfVersion(table, id, version, fields);
                return Task.CompletedTask;
            });
        // #4311: the world's own probe, so a test that gives communications the record column reaches the restamper too.
        var resolver = new Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver(
            entities.Object, ProbeOver(current, []), NullLogger<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>.Instance);
        return new Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper(
            entities.Object, resolver, NullLogger<Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestamper>.Instance);
    }

    /// <summary>
    /// Task 173: the REAL <see cref="Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver"/> over this world, as the host
    /// registers it unconditionally (<c>AddCoreAncestorResolver</c>) — so every job harness composes it like the host does
    /// (no asymmetric registration; the reconciliation job requires it).
    /// </summary>
    public static Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver CoreAncestorsOver(
        Func<SecureChildShareWorld> current, params string[] tablesWithoutAccessPermission) =>
        new(EntitiesOver(current).Object, ProbeOver(current, tablesWithoutAccessPermission),
            NullLogger<Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver>.Instance);

    /// <summary>
    /// Task 173: the column probe of this world — every lineage lookup, root column and stamp column exists, and so does
    /// <c>sprk_accesspermission</c>, except on the tables named. Task 189: a document also has its own-narrowing record
    /// column <c>sprk_accessinheritance</c>.
    /// </summary>
    public static Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.EntityColumnProbe ColumnProbe(
        params string[] tablesWithoutAccessPermission) => ProbeOver(null, tablesWithoutAccessPermission);

    /// <summary>
    /// <see cref="ColumnProbe"/>, with a document's record column absent while <paramref name="current"/>'s
    /// <see cref="DocumentsLackAccessRecordColumn"/> is set (task 189).
    /// </summary>
    private static Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.EntityColumnProbe ProbeOver(
        Func<SecureChildShareWorld>? current, string[] tablesWithoutAccessPermission) => (table, _) =>
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (SecureChildLineage.Children.TryGetValue(table, out var lineage))
            columns.UnionWith(lineage.Lookups.Keys);
        if (Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.IntermediateRootColumns.TryGetValue(table, out var roots))
            columns.UnionWith(roots.Select(r => r.Column));
        // The links and the regarding pair the container rules read, and the lookups to a service request, which the lineage leaves out.
        columns.UnionWith(Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ChildAncestorLinks.For(table)?.AllColumns ?? []);
        columns.UnionWith(Sprk.Bff.Api.Services.Dataverse.RecordFamilyEdges.All
            .Where(e => e.ParentTable == "sprk_servicerequest" && string.Equals(e.ChildTable, table, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.LookupColumn));
        columns.UnionWith(Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute));
        if (string.Equals(table, "sprk_communicationthread", StringComparison.OrdinalIgnoreCase))
            columns.UnionWith(["sprk_regardingrecordid", "sprk_regardingrecordtype_ref"]); // its own pair; no container rule reads it
        if (!tablesWithoutAccessPermission.Contains(table, StringComparer.OrdinalIgnoreCase))
            columns.Add("sprk_accesspermission");
        if (string.Equals(table, "sprk_document", StringComparison.OrdinalIgnoreCase)
            && current?.Invoke().DocumentsLackAccessRecordColumn != true)
            columns.Add("sprk_accessinheritance");
        if (string.Equals(table, "sprk_communication", StringComparison.OrdinalIgnoreCase)
            && current?.Invoke().CommunicationsHaveAccessRecordColumn == true)
            columns.Add("sprk_accessinheritance");
        return Task.FromResult<IReadOnlySet<string>>(columns);
    };

    /// <summary>The two Secure Record names this world uses, as configuration.</summary>
    public static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SecureRecord:BusinessUnitName"] = SecureBuName,
            ["SecureRecord:OwnerTeamName"] = SecureOwnerTeamName,
        }).Build();

    // ── Query evaluation ────────────────────────────────────────────────────────────────────────────────────────

    public EntityCollection Answer(QueryExpression query)
    {
        QueriedTables.Add(query.EntityName);
        Queries.Add(query);
        RefuseMissingAccessRecordColumn(query.EntityName, query.ColumnSet.Columns);
        foreach (var hook in _beforeAccessRecordReads.Where(h =>
                     string.Equals(h.Table, query.EntityName, StringComparison.OrdinalIgnoreCase)
                     && query.ColumnSet.Columns.Contains("sprk_accessinheritance")
                     && query.Criteria.Conditions.Any(c => c.AttributeName == query.EntityName + "id"
                         && c.Operator == ConditionOperator.Equal && c.Values.Single() is Guid read && read == h.Id)).ToList())
        {
            _beforeAccessRecordReads.Remove(hook);
            hook.Change(this);
        }
        if (_failingTables.Contains(query.EntityName))
            throw QueryFault?.Invoke() ?? new InvalidOperationException($"Test: {query.EntityName} cannot be read.");
        if (_failingLikeReads.Contains(query.EntityName) && HasLike(query.Criteria))
            throw new InvalidOperationException($"Test: a text match on {query.EntityName} cannot be read.");
        if (query.Criteria.Conditions.Any(c =>
                c.AttributeName == query.EntityName + "id" && c.Operator == ConditionOperator.Equal
                && c.Values.Single() is Guid id && _failingRowReads.Contains((query.EntityName, id))))
            throw new InvalidOperationException($"Test: this {query.EntityName} row cannot be read.");
        if (query.Criteria.Conditions.FirstOrDefault(c =>
                c.AttributeName == query.EntityName + "id" && c.Operator == ConditionOperator.Equal) is { } byId
            && byId.Values.Single() is Guid readId
            && _transientRowReadFaults.TryGetValue((query.EntityName, readId), out var transient))
        {
            var read = transient.Reads + 1;
            _transientRowReadFaults[(query.EntityName, readId)] = (transient.Fails, read);
            if (transient.Fails(read))
            {
                _transientRowReadFaultsFired[(query.EntityName, readId)] =
                    _transientRowReadFaultsFired.GetValueOrDefault((query.EntityName, readId)) + 1;
                throw new InvalidOperationException($"Test: read {read} of this {query.EntityName} row faulted (transient).");
            }
        }

        if (query.Criteria.Conditions.Any(c =>
                c.AttributeName == query.EntityName + "id" && c.Operator == ConditionOperator.In
                && c.Values.Any(v => v is Guid id && _failingIdListReads.Contains((query.EntityName, id)))))
            throw new InvalidOperationException($"Test: a {query.EntityName} row in this id list cannot be read.");
        foreach (var listed in query.Criteria.Conditions
                     .Where(c => c.AttributeName == query.EntityName + "id" && c.Operator == ConditionOperator.In)
                     .SelectMany(c => c.Values.OfType<Guid>()).Distinct().ToList())
        {
            if (!_transientIdListReadFaults.TryGetValue((query.EntityName, listed), out var fault))
                continue;
            var read = fault.Reads + 1;
            var fires = fault.Fails(read);
            _transientIdListReadFaults[(query.EntityName, listed)] = (fault.Fails, read, fault.Fired + (fires ? 1 : 0));
            if (fires)
                throw new InvalidOperationException($"Test: id-list read {read} naming this {query.EntityName} row faulted (transient).");
        }

        var matched = _rows.Values
            .Where(r => r.LogicalName == query.EntityName && Matches(r, query.Criteria))
            .OrderBy(r => r.Id)
            .ToList();

        // uac-r2 task 198 fix round 1 (R4): a query's own order is honoured, as Dataverse does (the id order above is the tie-break).
        if (query.Orders.Count > 0)
            matched = matched.OrderBy(r => r, new OrderComparer(query.EntityName, query.Orders)).ToList();

        if (query.TopCount is { } top)
            matched = matched.Take(top).ToList();

        var more = false;
        if (query.PageInfo is { Count: > 0 } page)
        {
            var count = MaxRowsPerPage is { } most ? Math.Min(most, page.Count) : page.Count;
            var skip = (Math.Max(page.PageNumber, 1) - 1) * count;
            more = matched.Count > skip + count || _endlessTables.Contains(query.EntityName);
            matched = matched.Skip(skip).Take(count).ToList();
        }

        var projected = matched.Select(r => Project(r, query.ColumnSet)).ToList();
        var answer = new EntityCollection(projected) { MoreRecords = more, PagingCookie = more ? "cookie" : null };

        var asked = QueriedTables.Count(t => string.Equals(t, query.EntityName, StringComparison.OrdinalIgnoreCase));
        foreach (var hook in _afterQueries.Where(h => h.AfterCount == asked
                     && string.Equals(h.Table, query.EntityName, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _afterQueries.Remove(hook);
            hook.Change(this);
        }

        return answer;
    }

    /// <summary>Orders rows by a query's <see cref="OrderExpression"/>s (a missing value sorts first, as a null does in Dataverse).</summary>
    private sealed class OrderComparer(string table, IEnumerable<OrderExpression> orders) : IComparer<Entity>
    {
        private readonly List<OrderExpression> _orders = orders.ToList();

        public int Compare(Entity? x, Entity? y)
        {
            foreach (var order in _orders)
            {
                var result = CompareValues(Value(x!, order.AttributeName), Value(y!, order.AttributeName));
                if (result != 0)
                    return order.OrderType == OrderType.Descending ? -result : result;
            }

            return 0;
        }

        private object? Value(Entity row, string attribute) =>
            attribute == table + "id" ? row.Id : row.Attributes.TryGetValue(attribute, out var value) ? value : null;

        private static int CompareValues(object? a, object? b) => (a, b) switch
        {
            (null, null) => 0,
            (null, _) => -1,
            (_, null) => 1,
            (OptionSetValue o, OptionSetValue p) => o.Value.CompareTo(p.Value),
            (EntityReference r, EntityReference s) => r.Id.CompareTo(s.Id),
            (IComparable c, _) => c.CompareTo(b),
            _ => 0,
        };
    }

    private Entity Project(Entity row, ColumnSet columns)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (column, value) in row.Attributes)
        {
            if (HidesAccessRecords && column == "sprk_accessinheritance")
                continue; // field-level security without read: Dataverse answers as if the column were empty
            if (columns.AllColumns || columns.Columns.Contains(column))
                copy[column] = value;
        }

        // Task 148: owningbusinessunit DERIVES from the owner, as in Dataverse — the ownership resolver reads it, and a
        // stored copy would go stale on every re-own.
        if ((columns.AllColumns || columns.Columns.Contains("owningbusinessunit"))
            && !row.Attributes.ContainsKey("owningbusinessunit")
            && OwningBusinessUnitOf(row) is { } bu)
        {
            copy["owningbusinessunit"] = new EntityReference("businessunit", bu);
        }

        return copy;
    }

    private Guid? OwningBusinessUnitOf(Entity row)
    {
        if (row.GetAttributeValue<EntityReference>("owningteam") is { } team
            && _rows.TryGetValue(("team", team.Id), out var teamRow))
            return teamRow.GetAttributeValue<EntityReference>("businessunitid")?.Id;
        if (row.GetAttributeValue<EntityReference>("owninguser") is { } user
            && _rows.TryGetValue(("systemuser", user.Id), out var userRow))
            return userRow.GetAttributeValue<EntityReference>("businessunitid")?.Id;
        return null;
    }

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var results = filter.Conditions.Select(c => Matches(row, c))
            .Concat(filter.Filters.Select(f => Matches(row, f)))
            .ToList();
        if (results.Count == 0)
            return true;
        return filter.FilterOperator == LogicalOperator.Or ? results.Any(r => r) : results.All(r => r);
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var actual = condition.AttributeName == row.LogicalName + "id"
            ? row.Id
            : row.Attributes.TryGetValue(condition.AttributeName, out var value) ? value : null;

        return condition.Operator switch
        {
            ConditionOperator.Equal => Same(actual, condition.Values.Single()),
            ConditionOperator.In => condition.Values.Any(v => Same(actual, v)),
            // Task 158 r1: the job's empty-flag scan, and the pair listing's spelling-independent LIKE.
            ConditionOperator.Null => actual is null,
            // Batch-4 integration (round 46 item 2) and task 158: rows whose ledger is set, and the inheritance's listings.
            ConditionOperator.NotNull => actual is not null,
            ConditionOperator.Like => actual is string text && condition.Values.Single() is string pattern && Like(text, pattern),
            // Task 147: the reconciliation job's recent-changes pass filters on modifiedon. A row with no modifiedon
            // (every row a test does not touch) never matches.
            ConditionOperator.GreaterEqual => actual is DateTime at && condition.Values.Single() is DateTime since && at >= since,
            // The share job's listing of Messages an application user still owns: a createdon window, and a thread that is not default.
            ConditionOperator.LessEqual => actual is DateTime at && condition.Values.Single() is DateTime until && at <= until,
            ConditionOperator.NotEqual => !Same(actual, condition.Values.Single()), // an empty column is not equal, as in Dataverse
            // Task 173: the Access Permission sweep pages by id (rows are answered in id order, as Dataverse orders them).
            // Task 191c: the recent-changes key set ((modifiedon > At) OR (modifiedon = At AND id > AfterId)).
            ConditionOperator.GreaterThan when actual is DateTime at && condition.Values.Single() is DateTime since => at > since,
            ConditionOperator.GreaterThan => actual is Guid a && condition.Values.Single() is Guid after && a.CompareTo(after) > 0,
            _ => throw new NotSupportedException($"The test world does not evaluate {condition.Operator}."),
        };
    }

    /// <summary>
    /// Dataverse LIKE: <c>%</c> any run, <c>_</c> one character, <c>[...]</c> one character of the set (so <c>[%]</c> is a literal
    /// <c>%</c>, as Dataverse and SQL escape a wildcard; 084d-5a), case-insensitive. An unclosed <c>[</c> is a literal.
    /// </summary>
    private static bool Like(string text, string pattern)
    {
        var regex = new System.Text.StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            var close = c == '[' && i + 2 < pattern.Length ? pattern.IndexOf(']', i + 2) : -1;
            if (c == '%')
            {
                regex.Append(".*");
            }
            else if (c == '_')
            {
                regex.Append('.');
            }
            else if (close > i)
            {
                var set = pattern.Substring(i + 1, close - i - 1);
                var negated = set.StartsWith('^');
                regex.Append('[').Append(negated ? "^" : string.Empty)
                    .Append(System.Text.RegularExpressions.Regex.Escape(negated ? set[1..] : set).Replace("]", "\\]").Replace("-", "\\-"))
                    .Append(']');
                i = close;
            }
            else
            {
                regex.Append(System.Text.RegularExpressions.Regex.Escape(c.ToString()));
            }
        }

        return System.Text.RegularExpressions.Regex.IsMatch(text, regex.Append('$').ToString(),
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
    }

    private static bool Same(object? actual, object? expected) => (actual, expected) switch
    {
        (null, _) => false,
        (EntityReference r, Guid g) => r.Id == g,
        (Guid a, Guid g) => a == g,
        (OptionSetValue o, int i) => o.Value == i,
        (string s, string t) => string.Equals(s, t, StringComparison.OrdinalIgnoreCase),
        (bool b, bool c) => b == c,
        _ => Equals(actual, expected),
    };
}
