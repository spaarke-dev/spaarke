using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

/// <summary>
/// unified-access-control-r2 task 158 r1c-v1 (verifier item 5): the PRODUCTION <see cref="AssignedAccessStore"/> — the OData
/// filters and selects it sends for the inherited-share provenance (owner round 30) and the Assigned-To scan, and its
/// alternate-key conflict path (verifier item 1) — over an in-memory <c>sprk_assignedaccesses</c> table behind
/// <see cref="DataverseWebApiClient"/>'s virtual methods (ADR-038: no HTTP doubles). The table EVALUATES the <c>$filter</c>
/// it is sent (eq / ne / and / or / not / startswith, with Dataverse's case-insensitive string comparison), returns only the
/// <c>$select</c>ed columns, and answers 412 on a duplicate <c>sprk_ledgerkey</c> (the alternate key). Every other test
/// reaches the ledger through the store's faked internal-virtual seam, so before this class the strings the store sends to
/// Dataverse were exercised only by the live gate.
/// </summary>
[Trait("status", "task-158-uac-r2")]
public class AssignedAccessStoreODataTests
{
    private static readonly Guid Matter = Guid.Parse("15800000-0000-0000-0000-00000000aa01");
    private static readonly Guid OtherMatter = Guid.Parse("15800000-0000-0000-0000-00000000aa02");
    private static readonly Guid Filed = Guid.Parse("15800000-0000-0000-0000-00000000bb01");
    private static readonly Guid OtherFiled = Guid.Parse("15800000-0000-0000-0000-00000000bb02");
    private static readonly Guid Project = Guid.Parse("15800000-0000-0000-0000-00000000cc01");
    private static readonly Guid User = Guid.Parse("15800000-0000-0000-0000-00000000dd01");
    private static readonly Guid Team = Guid.Parse("15800000-0000-0000-0000-00000000dd02");
    private static readonly Guid Contact = Guid.Parse("15800000-0000-0000-0000-00000000dd03");

    private readonly LedgerTable _table = new();
    private readonly AssignedAccessStore _store;

    public AssignedAccessStoreODataTests() =>
        _store = new AssignedAccessStore(_table, NullLogger<AssignedAccessStore>.Instance);

    private static string Inherited(string parentTable, Guid parentId) => AssignedAccessStore.InheritedSourceField(parentTable, parentId);

    /// <summary>
    /// The Assigned-To job's scan (task 142, narrowed by task 158 r1): roots holding a live ledger row — an Assigned-To row,
    /// with or without a source field — are candidates; a root holding only inherited-share provenance is not (those rows
    /// never count toward the scan's bound), and neither is a Revoked or deactivated row's root.
    /// </summary>
    [Fact]
    public async Task TheAssignedToScan_LeavesInheritedShareRowsOut_AndKeepsAnAssignedToRowWithOrWithoutASourceField()
    {
        _table.Add(Row(project: Project, source: "sprk_assignedtointernal", state: AssignedAccessState.Shared, contact: Contact));
        _table.Add(Row(matter: Matter, source: null, state: AssignedAccessState.Granted, contact: Contact));
        _table.Add(Row(workAssignment: Filed, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User));
        _table.Add(Row(workAssignment: OtherFiled, source: "INHERITED:sprk_matter:" + Matter.ToString("D"), state: AssignedAccessState.Shared, user: User));
        _table.Add(Row(project: OtherMatter, source: "sprk_assignedtointernal", state: AssignedAccessState.Revoked, contact: Contact));
        _table.Add(Row(matter: OtherMatter, source: "sprk_assignedtointernal", state: AssignedAccessState.Shared, contact: Contact, statecode: 1));

        var (roots, truncated) = await _store.ScanLedgerRootsAsync(CancellationToken.None);

        truncated.Should().BeFalse();
        roots.Select(r => r.RootId).Should().BeEquivalentTo(new[] { Project, Matter },
            "an Assigned-To row's root, with or without a source field — never a root holding only inherited-share rows (any " +
            "casing), a Revoked row's or a deactivated row's");
    }

    /// <summary>
    /// Owner round 71: the rootless scan returns the live Assigned-To rows whose EVERY root lookup is empty — never a row that
    /// names a root, a Revoked or deactivated one, or an inherited-share row.
    /// </summary>
    [Fact]
    public async Task TheRootlessScan_ReturnsOnlyLiveAssignedToRowsWhoseEveryRootLookupIsEmpty()
    {
        var key = AssignedAccessStore.LedgerKey(ExternalGrantRootType.Matter, Matter, "sprk_assignedattorney1",
            new AssignedSubject(AssignedSubjectKind.Contact, Contact));
        _table.Add(Row(source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact, key: key));
        _table.Add(Row(source: null, state: AssignedAccessState.Declined, contact: Contact));
        _table.Add(Row(matter: Matter, source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact));
        _table.Add(Row(project: Project, source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact));
        _table.Add(Row(workAssignment: Filed, source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact));
        _table.Add(Row(source: "sprk_assignedattorney1", state: AssignedAccessState.Revoked, contact: Contact));
        _table.Add(Row(source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact, statecode: 1));
        _table.Add(Row(source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User));

        var (rows, truncated) = await _store.ScanRootlessLedgerRowsAsync(null, CancellationToken.None);

        truncated.Should().BeFalse();
        rows.Select(r => r.State).Should().BeEquivalentTo(new[] { AssignedAccessState.Granted, AssignedAccessState.Declined });
        rows.Should().OnlyContain(r => AssignedAccessStore.RootOf(r) == null);
        rows.Single(r => r.State == AssignedAccessState.Granted).LedgerKey.Should().Be(key, "the key is what names the deleted record");
    }

    /// <summary>
    /// Fix round 3 (K4): the rootless scan reads in id order, after the cursor it is given (the OData filter and order are what
    /// Dataverse evaluates).
    /// </summary>
    [Fact]
    public async Task TheRootlessScan_ReadsInIdOrder_AfterTheGivenCursor()
    {
        var ids = Enumerable.Range(1, 4).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray();
        foreach (var id in ids.Reverse())
        {
            var row = Row(source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact);
            row["sprk_assignedaccessid"] = id;
            _table.Add(row);
        }

        var (first, _) = await _store.ScanRootlessLedgerRowsAsync(null, CancellationToken.None);
        var (after, _) = await _store.ScanRootlessLedgerRowsAsync(ids[1], CancellationToken.None);

        first.Select(r => r.Id).Should().Equal(ids, "ascending by id, whatever order the rows are stored in");
        after.Select(r => r.Id).Should().Equal(ids[2], ids[3]);
        _table.OrderBys.Should().OnlyContain(o => o == "sprk_assignedaccessid asc");
        _table.Filters.Last().Should().EndWith($" and sprk_assignedaccessid gt {ids[1]:D}");
    }

    /// <summary>
    /// The provenance on ONE filed record (round 30): only its live inherited-share rows, each with the principal it was
    /// passed on to — a user, or a TEAM (<c>sprk_subjectteam</c>, the column round 30 added) — never an Assigned-To row, a
    /// malformed inherited row, another record's row or a deactivated one.
    /// </summary>
    [Fact]
    public async Task TheInheritedLedgerOfARecord_IsItsInheritedRowsOnly_WithTheTeamTheyWerePassedOnTo()
    {
        _table.Add(Row(workAssignment: Filed, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User, level: 23));
        _table.Add(Row(workAssignment: Filed, source: Inherited("sprk_project", Project), state: AssignedAccessState.Shared, team: Team, level: 7));
        _table.Add(Row(workAssignment: Filed, source: "sprk_assignedtointernal", state: AssignedAccessState.Shared, contact: Contact, user: User));
        _table.Add(Row(workAssignment: Filed, source: "inherited:not-a-parent", state: AssignedAccessState.Shared, user: User));
        _table.Add(Row(workAssignment: OtherFiled, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User));
        _table.Add(Row(workAssignment: Filed, source: Inherited("sprk_matter", OtherMatter), state: AssignedAccessState.Shared, user: User, statecode: 1));

        var rows = await _store.ReadInheritedLedgerAsync(ExternalGrantRootType.WorkAssignment, Filed, CancellationToken.None);

        rows.Select(AssignedAccessStore.InheritedPrincipalOf).Should().BeEquivalentTo(new DataversePrincipalRef?[]
        {
            DataversePrincipalRef.User(User),
            DataversePrincipalRef.Team(Team),
        }, "the user's and the team's rows — the team read through its own column");
        rows.Single(r => r.SubjectTeamId == Team).GrantedLevel.Should().Be(7, "the mask written comes back with the row");
    }

    /// <summary>The reverse fan-out's read (round 30): every LIVE row passed on from one parent, on any filed record — no other parent's.</summary>
    [Fact]
    public async Task TheInheritedLedgerOfAParent_IsEveryLiveRowPassedOnFromIt_OnAnyRecord()
    {
        _table.Add(Row(workAssignment: Filed, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User));
        _table.Add(Row(project: Project, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Declined, team: Team));
        _table.Add(Row(workAssignment: Filed, source: Inherited("sprk_matter", OtherMatter), state: AssignedAccessState.Shared, user: User));
        _table.Add(Row(workAssignment: OtherFiled, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User, statecode: 1));

        var (rows, truncated) = await _store.ReadInheritedLedgerByParentAsync("sprk_matter", Matter, CancellationToken.None);

        truncated.Should().BeFalse();
        rows.Select(r => AssignedAccessStore.RootOf(r)!.Value.RootId).Should().BeEquivalentTo(new[] { Filed, Project });
        rows.Single(r => r.ProjectId == Project).SubjectTeamId.Should().Be(Team);
    }

    /// <summary>
    /// Task 158 final round (main-session round 58 item 2): only rows still IN FORCE count toward the by-parent read's bound —
    /// a parent's ended (Revoked) history is left out in the query, so it can never wedge the unsecure's Step 4.5. A row whose
    /// state is EMPTY reads as Skipped and stays in force. Rows in force past the bound still report truncated (fail closed).
    /// </summary>
    [Fact]
    public async Task TheInheritedLedgerOfAParent_CountsOnlyRowsInForceTowardItsBound_AndTruncatesPastIt()
    {
        for (var i = 0; i < AssignedAccessStore.MaxScanRows + 10; i++)
            _table.Add(Row(workAssignment: Guid.NewGuid(), source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Revoked, user: User));
        var inForce = Enumerable.Range(0, AssignedAccessStore.MaxScanRows - 1)
            .Select(_ => Row(workAssignment: Guid.NewGuid(), source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User))
            .ToList();
        var emptyState = Row(workAssignment: Filed, source: Inherited("sprk_matter", Matter), user: User);
        emptyState["sprk_state"] = null;
        inForce.Add(emptyState);
        inForce.ForEach(_table.Add);

        var (rows, truncated) = await _store.ReadInheritedLedgerByParentAsync("sprk_matter", Matter, CancellationToken.None);

        truncated.Should().BeFalse("the ended history never counts toward the bound");
        rows.Should().HaveCount(AssignedAccessStore.MaxScanRows);
        rows.Should().NotContain(r => r.State == AssignedAccessState.Revoked);
        rows.Should().Contain(r => r.WorkAssignmentId == Filed, "an empty state is in force (read as Skipped, re-evaluated)");

        _table.Add(Row(workAssignment: Guid.NewGuid(), source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Declined, user: User));

        (await _store.ReadInheritedLedgerByParentAsync("sprk_matter", Matter, CancellationToken.None)).Truncated
            .Should().BeTrue("rows in force past the bound still fail closed");
    }

    /// <summary>
    /// Verifier item 1, the race: a concurrent pass created the row for the same (filed record, parent, principal) first —
    /// the alternate key answers 412. The store answers <c>null</c> and writes NOTHING over the winner's row: not a "covered
    /// by existing" (direct) record over a share the winner passed on, not anything over an operator's decision.
    /// </summary>
    [Fact]
    public async Task AnInheritedRowCreate_ThatLosesTheRaceToTheKey_AnswersNull_AndWritesNothingOverTheRowThatWon()
    {
        var principal = DataversePrincipalRef.User(User);
        var winner = Row(workAssignment: Filed, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User,
            level: 23, reason: AssignedAccessReason.RaisedFromMaskPrefix + "1",
            key: AssignedAccessStore.InheritedLedgerKey(ExternalGrantRootType.WorkAssignment, Filed, "sprk_matter", Matter, principal));
        _table.Add(winner);

        var id = await _store.CreateInheritedLedgerAsync(ExternalGrantRootType.WorkAssignment, Filed, "sprk_matter", Matter, principal,
            new AssignedAccessLedgerWrite(AssignedAccessState.CoveredByExisting, AssignedAccessReason.CoveredByExistingShare, GrantedLevel: 23),
            CancellationToken.None);

        id.Should().BeNull("it lost the race: not recorded");
        _table.Updates.Should().BeEmpty("nothing is written over the row a concurrent pass created");
        var row = (await _store.ReadInheritedLedgerAsync(ExternalGrantRootType.WorkAssignment, Filed, CancellationToken.None)).Single();
        row.State.Should().Be(AssignedAccessState.Shared, "never downgraded to direct access");
        row.Reason.Should().Be(AssignedAccessReason.RaisedFromMaskPrefix + "1");
    }

    /// <summary>A 412 that is NOT the key (no row reads back for it) is a fault, never "lost the race".</summary>
    [Fact]
    public async Task AnInheritedRowCreate_RefusedWithoutARowToReadBack_Throws()
    {
        _table.RefuseNextCreate = true;

        var create = () => _store.CreateInheritedLedgerAsync(ExternalGrantRootType.WorkAssignment, Filed, "sprk_matter", Matter,
            DataversePrincipalRef.User(User), new AssignedAccessLedgerWrite(AssignedAccessState.Shared, null, GrantedLevel: 23),
            CancellationToken.None);

        await create.Should().ThrowAsync<HttpRequestException>();
    }

    /// <summary>
    /// The create payload round 30 needs: the filed record bound, the principal bound as a TEAM (or a user), the ledger key
    /// and the mask written — read back through the store's own inherited-row read as the principal it was passed on to.
    /// </summary>
    [Fact]
    public async Task AnInheritedRowCreate_BindsTheRecordAndATeamSubject_AndReadsBackAsThatTeamWithTheMaskWritten()
    {
        var team = DataversePrincipalRef.Team(Team);

        var id = await _store.CreateInheritedLedgerAsync(ExternalGrantRootType.Project, Project, "sprk_matter", Matter, team,
            new AssignedAccessLedgerWrite(AssignedAccessState.Shared, AssignedAccessReason.SharePending, GrantedLevel: 23), CancellationToken.None);

        id.Should().NotBeNull();
        var row = (await _store.ReadInheritedLedgerAsync(ExternalGrantRootType.Project, Project, CancellationToken.None)).Single();
        AssignedAccessStore.InheritedPrincipalOf(row).Should().Be(team);
        row.SystemUserId.Should().BeNull("a team is bound as the team, never as a user");
        row.LedgerKey.Should().Be(AssignedAccessStore.InheritedLedgerKey(ExternalGrantRootType.Project, Project, "sprk_matter", Matter, team));
        row.GrantedLevel.Should().Be(23);
        row.Reason.Should().Be(AssignedAccessReason.SharePending);
        AssignedAccessStore.InheritedSourceOf(row.SourceField).Should().Be(("sprk_matter", Matter));
    }

    // ── Batch-4 integration, 158 × 140 (round 47 item 2): the conditional update, over the client's If-Match seam ────

    private static readonly AssignedAccessLedgerWrite Confirm =
        new(AssignedAccessState.Shared, Reason: null, GrantedLevel: 23);

    /// <summary>
    /// The store sends the version the row was READ at as <c>If-Match</c> (task 140's <see cref="DataverseWebApiClient.UpdateIfMatchAsync"/>).
    /// When an operator's Declined marker lands first, that send is refused (412). The row is read again, and because it no
    /// longer holds what the decision was made on, nothing is written over the marker.
    /// </summary>
    [Fact]
    public async Task AConditionalUpdate_SendsTheVersionItWasReadAt_AndNeverWritesOverARowThatChangedMeanwhile()
    {
        var stored = Row(workAssignment: Filed, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared,
            user: User, level: 23, reason: AssignedAccessReason.SharePending);
        _table.Add(stored);
        var read = (await _store.ReadInheritedLedgerAsync(ExternalGrantRootType.WorkAssignment, Filed, CancellationToken.None)).Single();
        read.ETag.Should().NotBeNullOrWhiteSpace("the Web API returns @odata.etag on every row, whatever the $select");
        _table.BeforeConditionalUpdate = id => _table.Touch(id, ("sprk_state", (int)AssignedAccessState.Declined),
            ("sprk_reason", AssignedAccessReason.RemovedOutOfBand));

        var written = await _store.UpdateLedgerIfUnchangedAsync(read, Confirm, CancellationToken.None);

        written.Should().BeFalse();
        _table.ConditionalUpdates.Should().ContainSingle().Which.Should().Be((read.Id, read.ETag!),
            "one send, with the version read; the re-read finds the row changed, so nothing is sent again");
        stored["sprk_state"].Should().Be((int)AssignedAccessState.Declined, "the operator's marker stands");
        stored["sprk_reason"].Should().Be(AssignedAccessReason.RemovedOutOfBand);
        _table.Updates.Should().BeEmpty("no unconditional write is ever made");
    }

    /// <summary>
    /// A row whose version moved on while its facts stayed the same (a write that set the same values): the decision still
    /// stands, so the write is sent once more at the fresh version and lands. The row in memory then holds what was written,
    /// and its spent version is cleared.
    /// </summary>
    [Fact]
    public async Task AConditionalUpdate_WhenOnlyTheVersionMoved_IsSentAgainAtTheFreshVersion()
    {
        var stored = Row(workAssignment: Filed, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared,
            user: User, level: 23, reason: AssignedAccessReason.SharePending);
        _table.Add(stored);
        var read = (await _store.ReadInheritedLedgerAsync(ExternalGrantRootType.WorkAssignment, Filed, CancellationToken.None)).Single();
        var once = false;
        _table.BeforeConditionalUpdate = id =>
        {
            if (once)
                return;
            once = true;
            _table.Touch(id); // same facts, new version
        };

        var written = await _store.UpdateLedgerIfUnchangedAsync(read, Confirm, CancellationToken.None);

        written.Should().BeTrue();
        _table.ConditionalUpdates.Should().HaveCount(2);
        _table.ConditionalUpdates[1].ETag.Should().NotBe(_table.ConditionalUpdates[0].ETag, "the second send carries the fresh version");
        stored["sprk_reason"].Should().BeNull("confirmed");
        read.Reason.Should().BeNull("the row in memory holds what was written");
        read.ETag.Should().BeNull("its version is spent: a later write in the same pass reads it again first");
    }

    // ── The table ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Row(
        Guid? project = null, Guid? matter = null, Guid? workAssignment = null, string? source = null,
        AssignedAccessState state = AssignedAccessState.Shared, Guid? user = null, Guid? team = null, Guid? contact = null,
        int? level = null, string? reason = null, string? key = null, int statecode = 0, DateTimeOffset? modified = null) => new(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_assignedaccessid"] = Guid.NewGuid(),
            ["sprk_ledgerkey"] = key ?? Guid.NewGuid().ToString("N"),
            ["sprk_sourcefield"] = source,
            ["_sprk_project_value"] = project,
            ["_sprk_matter_value"] = matter,
            ["_sprk_workassignment_value"] = workAssignment,
            ["_sprk_subjectsystemuser_value"] = user,
            ["_sprk_subjectteam_value"] = team,
            ["_sprk_subjectcontact_value"] = contact,
            ["_sprk_subjectorganization_value"] = null,
            ["_sprk_externalrecordaccess_value"] = null,
            ["sprk_state"] = (int)state,
            ["sprk_reason"] = reason,
            ["sprk_grantedlevel"] = level,
            ["sprk_grantedexpiry"] = null,
            ["statecode"] = statecode,
            ["modifiedon"] = modified,
        };

    /// <summary>
    /// An in-memory <c>sprk_assignedaccesses</c> table that EVALUATES the OData it is sent (see the class summary). Binds in a
    /// create or update payload (<c>sprk_SubjectTeam@odata.bind = /teams(…)</c>) land on their lookup value column
    /// (<c>_sprk_subjectteam_value</c>), as Dataverse stores them.
    /// </summary>
    private sealed class LedgerTable : DataverseWebApiClient
    {
        private const string Set = "sprk_assignedaccesses";
        private readonly List<Dictionary<string, object?>> _rows = new();

        public LedgerTable()
            : base(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                    .Build(),
                NullLogger<DataverseWebApiClient>.Instance,
                NoCredential.Instance)
        {
        }

        public List<(Guid Id, string Payload)> Updates { get; } = new();

        /// <summary>Every conditional update sent: (row id, the version sent as <c>If-Match</c>).</summary>
        public List<(Guid Id, string ETag)> ConditionalUpdates { get; } = new();

        /// <summary>Runs before a conditional update is evaluated: a write landing between the store's read and its write.</summary>
        public Action<Guid>? BeforeConditionalUpdate { get; set; }

        private long _version;

        private string NextVersion() => $"W/\"{++_version}\"";

        /// <summary>Another writer's change to a row (no values: the same facts at a new version).</summary>
        public void Touch(Guid id, params (string Column, object? Value)[] values)
        {
            var row = _rows.Single(r => (Guid)r["sprk_assignedaccessid"]! == id);
            foreach (var (column, value) in values)
                row[column] = value;
            row["@odata.etag"] = NextVersion();
        }

        /// <summary>
        /// The production contract of <see cref="DataverseWebApiClient.UpdateIfMatchAsync"/>. With no version, nothing is
        /// sent. A version other than the row's is refused with 412, and a missing row with 404. Nothing is written on either.
        /// </summary>
        public override Task UpdateIfMatchAsync(string entitySetName, Guid id, object entity, string etag,
            CancellationToken cancellationToken = default)
        {
            entitySetName.Should().Be(Set);
            if (string.IsNullOrWhiteSpace(etag))
                throw new ArgumentException("A conditional update needs the row's ETag as it was read; nothing was sent.", nameof(etag));

            ConditionalUpdates.Add((id, etag));
            BeforeConditionalUpdate?.Invoke(id);
            var row = _rows.SingleOrDefault(r => (Guid)r["sprk_assignedaccessid"]! == id)
                ?? throw new KeyNotFoundException($"{Set}({id}) was not found; nothing was created.");
            if (!string.Equals(row["@odata.etag"] as string, etag, StringComparison.Ordinal))
                throw new System.Data.DBConcurrencyException($"{Set}({id}) changed since it was read; the update was not applied.");

            Apply(row, (IDictionary<string, object?>)entity);
            row["@odata.etag"] = NextVersion();
            return Task.CompletedTask;
        }

        /// <summary>The next create answers 412 without a row behind it (a refusal that is not the alternate key).</summary>
        public bool RefuseNextCreate { get; set; }

        public void Add(Dictionary<string, object?> row)
        {
            row["@odata.etag"] = NextVersion();
            _rows.Add(row);
        }

        /// <summary>Task 049 (fix round 2): every <c>$filter</c> and <c>$orderby</c> sent through the ordered read.</summary>
        public List<string> Filters { get; } = new();

        public List<string> OrderBys { get; } = new();

        public override Task<List<T>> QueryOrderedAsync<T>(string entitySetName, string? filter, string? select, int? top,
            string orderBy, CancellationToken cancellationToken = default)
        {
            if (filter is not null) Filters.Add(filter);
            OrderBys.Add(orderBy);
            return Read<T>(entitySetName, filter, select, top, orderBy);
        }

        public override Task<List<T>> QueryAsync<T>(string entitySetName, string? filter = null, string? select = null,
            int? top = null, int? skip = null, CancellationToken cancellationToken = default)
            => Read<T>(entitySetName, filter, select, top, orderBy: null);

        private Task<List<T>> Read<T>(string entitySetName, string? filter, string? select, int? top, string? orderBy)
        {
            entitySetName.Should().Be(Set);
            var predicate = filter is null ? (_ => true) : ODataFilter.Parse(filter);
            var columns = select?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            IEnumerable<Dictionary<string, object?>> matching = _rows.Where(predicate);
            if (orderBy is not null)
            {
                var parts = orderBy.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                object? Key(Dictionary<string, object?> r) => r.TryGetValue(parts[0], out var v) ? v : null;
                matching = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase)
                    ? matching.OrderByDescending(Key)
                    : matching.OrderBy(Key);
            }

            var rows = matching
                .Take(top ?? int.MaxValue)
                .Select(r => columns is null ? r : columns.Append("@odata.etag").Distinct()
                    .ToDictionary(c => c, c => r.TryGetValue(c, out var v) ? v : null))
                .ToList();
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(rows))!);
        }

        public override Task<Guid> CreateAsync(string entitySetName, object entity, CancellationToken cancellationToken = default)
        {
            entitySetName.Should().Be(Set);
            if (RefuseNextCreate)
            {
                RefuseNextCreate = false;
                throw new HttpRequestException("Simulated 412 with no row behind it.", null, HttpStatusCode.PreconditionFailed);
            }

            var row = Row();
            foreach (var key in row.Keys.Where(k => k != "sprk_assignedaccessid" && k != "statecode").ToList())
                row[key] = null;
            Apply(row, (IDictionary<string, object?>)entity);
            if (_rows.Any(r => string.Equals(r["sprk_ledgerkey"] as string, row["sprk_ledgerkey"] as string, StringComparison.OrdinalIgnoreCase)))
                throw new HttpRequestException("Duplicate alternate key sprk_AssignedAccessLedgerKey.", null, HttpStatusCode.PreconditionFailed);

            row["@odata.etag"] = NextVersion();
            _rows.Add(row);
            return Task.FromResult((Guid)row["sprk_assignedaccessid"]!);
        }

        public override Task UpdateAsync(string entitySetName, Guid id, object entity, CancellationToken cancellationToken = default)
        {
            entitySetName.Should().Be(Set);
            Updates.Add((id, JsonSerializer.Serialize(entity)));
            var row = _rows.Single(r => (Guid)r["sprk_assignedaccessid"]! == id);
            Apply(row, (IDictionary<string, object?>)entity);
            row["@odata.etag"] = NextVersion();
            return Task.CompletedTask;
        }

        private static void Apply(Dictionary<string, object?> row, IDictionary<string, object?> payload)
        {
            foreach (var (key, value) in payload)
            {
                if (key.EndsWith("@odata.bind", StringComparison.Ordinal))
                {
                    var navigation = key[..^"@odata.bind".Length].ToLowerInvariant();
                    row[$"_{navigation}_value"] = Guid.Parse(Regex.Match((string)value!, @"\(([0-9a-fA-F-]{36})\)").Groups[1].Value);
                }
                else
                {
                    row[key] = value;
                }
            }
        }
    }

    /// <summary>
    /// The subset of OData <c>$filter</c> the store sends — <c>a eq v</c>, <c>a ne v</c>, <c>a ge</c> a UTC date-time (task
    /// 049), <c>and</c>, <c>or</c>, <c>not</c>, parentheses, <c>startswith(a,'v')</c>; values <c>null</c>, integers, bare GUIDs,
    /// UTC date-times (<c>2026-11-05T11:40:00Z</c>) and quoted strings — evaluated as
    /// Dataverse evaluates it, in SQL: string comparison is case-insensitive, and a comparison or <c>startswith</c> against an
    /// EMPTY column is UNKNOWN (three-valued logic — <c>not</c> keeps it unknown, and only a row whose filter is TRUE is
    /// returned); only <c>eq null</c> / <c>ne null</c> test emptiness. That is why the store writes
    /// <c>sprk_sourcefield eq null or not startswith(…)</c>. Anything else throws (a filter this double does not understand is
    /// a test failure, never "no match").
    /// </summary>
    private static class ODataFilter
    {
        public static Func<Dictionary<string, object?>, bool> Parse(string filter)
        {
            var tokens = Regex.Matches(filter, @"'(?:[^']|'')*'|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z|[A-Za-z_][A-Za-z0-9_]*|-?\d+|[(),]")
                .Select(m => m.Value).ToList();
            var position = 0;
            var expression = Or();
            if (position != tokens.Count)
                throw new NotSupportedException($"Unparsed OData after '{string.Join(" ", tokens.Take(position))}' in: {filter}");
            return row => expression(row) == true;

            string Peek() => position < tokens.Count ? tokens[position] : string.Empty;
            string Next() => position < tokens.Count ? tokens[position++] : throw new NotSupportedException($"Truncated OData: {filter}");
            void Expect(string token)
            {
                if (Next() != token)
                    throw new NotSupportedException($"Expected '{token}' in: {filter}");
            }

            Func<Dictionary<string, object?>, bool?> Or()
            {
                var left = And();
                while (Peek() == "or")
                {
                    Next();
                    var (l, r) = (left, And());
                    left = row => (l(row), r(row)) switch
                    {
                        (true, _) or (_, true) => true,
                        (null, _) or (_, null) => null,
                        _ => false,
                    };
                }

                return left;
            }

            Func<Dictionary<string, object?>, bool?> And()
            {
                var left = Unary();
                while (Peek() == "and")
                {
                    Next();
                    var (l, r) = (left, Unary());
                    left = row => (l(row), r(row)) switch
                    {
                        (false, _) or (_, false) => false,
                        (null, _) or (_, null) => null,
                        _ => true,
                    };
                }

                return left;
            }

            Func<Dictionary<string, object?>, bool?> Unary()
            {
                if (Peek() == "not")
                {
                    Next();
                    var inner = Unary();
                    return row => inner(row) is { } known ? !known : null;
                }

                if (Peek() == "(")
                {
                    Next();
                    var inner = Or();
                    Expect(")");
                    return inner;
                }

                if (Peek() == "startswith")
                {
                    Next();
                    Expect("(");
                    var column = Next();
                    Expect(",");
                    var prefix = Literal(Next()) as string ?? throw new NotSupportedException($"startswith needs a string in: {filter}");
                    Expect(")");
                    return row => row.TryGetValue(column, out var v) && v is string s
                        ? s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        : null;
                }

                var name = Next();
                var op = Next();
                var literal = Literal(Next());
                return op switch
                {
                    "eq" => row => Compare(row.TryGetValue(name, out var v) ? v : null, literal),
                    "ne" => row => Compare(row.TryGetValue(name, out var v) ? v : null, literal) is { } equal ? !equal : null,
                    "gt" when literal is Guid after => row =>
                        row.TryGetValue(name, out var v) && v is Guid at ? at.CompareTo(after) > 0 : null,
                    "ge" when literal is DateTimeOffset bound => row =>
                        row.TryGetValue(name, out var v) && v is DateTimeOffset at ? at >= bound : null,
                    _ => throw new NotSupportedException($"Operator '{op}' in: {filter}"),
                };
            }
        }

        /// <summary><c>eq</c>: emptiness when the literal is <c>null</c>; otherwise UNKNOWN against an empty column.</summary>
        private static bool? Compare(object? value, object? literal) =>
            literal is null ? value is null
            : value is null ? null
            : EqualsValue(value, literal);

        private static object? Literal(string token) =>
            token == "null" ? null
            : token.StartsWith('\'') ? token[1..^1].Replace("''", "'", StringComparison.Ordinal)
            : Guid.TryParse(token, out var guid) ? guid
            : token.Length > 10 && token[10] == 'T'
              && DateTimeOffset.TryParse(token, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at
            : long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number
            : throw new NotSupportedException($"Literal '{token}'");

        private static bool EqualsValue(object value, object literal) => (value, literal) switch
        {
            (string s, string l) => string.Equals(s, l, StringComparison.OrdinalIgnoreCase),
            (Guid g, Guid l) => g == l,
            (string s, Guid l) => Guid.TryParse(s, out var g) && g == l,
            (int i, long l) => i == l,
            (long i, long l) => i == l,
            _ => throw new NotSupportedException($"Comparing {value.GetType().Name} with {literal.GetType().Name}"),
        };
    }

    /// <summary>
    /// #1620: the root read carries the record's CURRENT owner — its owning user, else its owning team, else none — for the
    /// owner-aware revoke of an auto share.
    /// </summary>
    [Theory]
    [InlineData("user")]
    [InlineData("team")]
    [InlineData("neither")]
    public async Task TheRootRead_CarriesTheRecordsOwner(string owner)
    {
        var table = new RootTable(new Dictionary<string, object?>
        {
            ["sprk_matterid"] = Matter,
            ["_sprk_assignedattorney1_value"] = Contact,
            ["_owninguser_value"] = owner == "user" ? User : null,
            ["_owningteam_value"] = owner == "team" ? Team : null,
        });
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        var root = await store.ReadRootAsync(ExternalGrantRootType.Matter, Matter, new[] { "sprk_assignedattorney1" }, CancellationToken.None);

        table.Select.Should().Be("sprk_matterid,_owninguser_value,_owningteam_value,_sprk_assignedattorney1_value");
        root!.Values["sprk_assignedattorney1"].Should().Be(Contact);
        root.Owner.Should().Be(owner switch
        {
            "user" => DataversePrincipalRef.User(User),
            "team" => DataversePrincipalRef.Team(Team),
            _ => (DataversePrincipalRef?)null,
        });
    }

    /// <summary>One <c>sprk_matters</c> row, returned as Dataverse returns it; records the <c>$select</c> sent.</summary>
    private sealed class RootTable : DataverseWebApiClient
    {
        private readonly Dictionary<string, object?> _row;

        public RootTable(Dictionary<string, object?> row)
            : base(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                    .Build(),
                NullLogger<DataverseWebApiClient>.Instance,
                NoCredential.Instance)
            => _row = row;

        public string? Select { get; private set; }

        public override Task<List<T>> QueryAsync<T>(string entitySetName, string? filter = null, string? select = null,
            int? top = null, int? skip = null, CancellationToken cancellationToken = default)
        {
            entitySetName.Should().Be("sprk_matters");
            Select = select;
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(new[] { _row }))!);
        }
    }

    // ── The reconciliation job's Assigned-root scans (task 049, F2) ─────────────────────────────────────────────────

    private static readonly string[] AssignedFields = { "sprk_assignedattorney1", "sprk_assignedparalegal1" };
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Task 049 (F2): the full scan reads newest change first, so when more roots are assigned than one scan reads, the
    /// newest are kept and the oldest dropped. Without <c>$orderby</c> Dataverse returns whatever prefix it chooses, and a
    /// root created after the bound was reached was never a candidate: a create's queued grant that did not complete had
    /// no backstop.
    /// </summary>
    [Fact]
    public async Task TheAssignedRootScan_ReadsNewestChangeFirst_SoAScanPastItsBoundKeepsANewRoot()
    {
        var table = new AssignedRootsTable();
        for (var i = 0; i < AssignedAccessStore.MaxScanRows; i++)
            table.Add(Guid.NewGuid(), assigned: Contact, modified: Now.AddDays(-30).AddSeconds(i));
        var newRoot = Guid.NewGuid();
        table.Add(newRoot, assigned: Contact, modified: Now.AddMinutes(-1)); // created last, so stored last
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        var (roots, truncated) = await store.ScanAssignedRootsAsync(ExternalGrantRootType.Matter, AssignedFields, CancellationToken.None);

        truncated.Should().BeTrue("one more root is assigned than one scan reads");
        roots.Should().HaveCount(AssignedAccessStore.MaxScanRows);
        roots[0].RootId.Should().Be(newRoot, "newest change first: the new root is inside the bound, at its head");
        roots.Select(r => r.ModifiedOn).Should().BeInDescendingOrder();
    }

    /// <summary>Task 049 (F2): the scan's order is newest change first, whatever order the rows are stored in.</summary>
    [Fact]
    public async Task TheAssignedRootScan_ReturnsTheRootsNewestChangeFirst()
    {
        var (older, newest, middle) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var table = new AssignedRootsTable();
        table.Add(older, assigned: Contact, modified: Now.AddHours(-3));
        table.Add(newest, assigned: Contact, modified: Now.AddMinutes(-1));
        table.Add(middle, assigned: Contact, modified: Now.AddHours(-1));
        table.Add(Guid.NewGuid(), assigned: null, modified: Now); // nothing assigned: not a root of this scan
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        var (roots, truncated) = await store.ScanAssignedRootsAsync(ExternalGrantRootType.Matter, AssignedFields, CancellationToken.None);

        truncated.Should().BeFalse();
        roots.Select(r => r.RootId).Should().Equal(newest, middle, older);
    }

    /// <summary>
    /// Task 049 (F2): the recent-change scan returns only the assigned roots changed at or after its bound, newest first.
    /// A root changed before the bound, or one with no Assigned column set, is not returned.
    /// </summary>
    [Fact]
    public async Task TheRecentChangeScan_ReturnsOnlyAssignedRootsChangedSinceItsBound_NewestFirst()
    {
        var (before, atBound, recent) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var since = Now.AddMinutes(-20);
        var table = new AssignedRootsTable();
        table.Add(before, assigned: Contact, modified: since.AddSeconds(-1));
        table.Add(atBound, assigned: Contact, modified: since);
        table.Add(recent, assigned: Contact, modified: Now.AddMinutes(-1));
        table.Add(Guid.NewGuid(), assigned: null, modified: Now.AddMinutes(-1));
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        var (roots, truncated) = await store.ScanRecentlyChangedAssignedRootsAsync(
            ExternalGrantRootType.Matter, AssignedFields, since, CancellationToken.None);

        truncated.Should().BeFalse();
        roots.Select(r => r.RootId).Should().Equal(recent, atBound);
        table.Filters.Should().ContainSingle().Which.Should().EndWith(" and modifiedon ge 2026-11-05T11:40:00Z");
        table.OrderBys.Should().Equal("modifiedon desc");
    }

    // ── The Restricted-root and ledger scans (task 049, fix round 2) ────────────────────────────────────────────────

    private const int Restricted = 100000002;

    /// <summary>
    /// Task 049 (fix round 2): the Restricted-root scan reads newest change first, so when more roots are Restricted than one
    /// scan reads, the newest are kept and the oldest dropped. Unordered, a root changed after the bound was reached could be
    /// left out of every run.
    /// </summary>
    [Fact]
    public async Task TheRestrictedRootScan_ReadsNewestChangeFirst_SoAScanPastItsBoundKeepsARecentlyChangedRoot()
    {
        var table = new AssignedRootsTable();
        for (var i = 0; i < AssignedAccessStore.MaxScanRows; i++)
            table.Add(Guid.NewGuid(), assigned: null, modified: Now.AddDays(-30).AddSeconds(i), accessPermission: Restricted);
        var recent = Guid.NewGuid();
        table.Add(recent, assigned: null, modified: Now.AddMinutes(-1), accessPermission: Restricted); // stored last
        table.Add(Guid.NewGuid(), assigned: null, modified: Now, accessPermission: 100000000); // not Restricted
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        var (roots, truncated) = await store.ScanRestrictedRootsAsync(ExternalGrantRootType.Matter, CancellationToken.None);

        truncated.Should().BeTrue("one more root is Restricted than one scan reads");
        roots.Should().HaveCount(AssignedAccessStore.MaxScanRows);
        roots[0].RootId.Should().Be(recent, "newest change first: the recently changed root is inside the bound, at its head");
        roots.Select(r => r.ModifiedOn).Should().BeInDescendingOrder();
        table.OrderBys.Should().Equal("modifiedon desc");
    }

    /// <summary>
    /// Task 049 (fix round 2): the Restricted recent-change scan returns only the Restricted roots changed at or after its
    /// bound, newest first, and sends the same filter and order as the first scan's recent-change read.
    /// </summary>
    [Fact]
    public async Task TheRestrictedRecentChangeScan_ReturnsOnlyRestrictedRootsChangedSinceItsBound_NewestFirst()
    {
        var (before, atBound, recent) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var since = Now.AddMinutes(-20);
        var table = new AssignedRootsTable();
        table.Add(before, assigned: null, modified: since.AddSeconds(-1), accessPermission: Restricted);
        table.Add(atBound, assigned: null, modified: since, accessPermission: Restricted);
        table.Add(recent, assigned: null, modified: Now.AddMinutes(-1), accessPermission: Restricted);
        table.Add(Guid.NewGuid(), assigned: null, modified: Now.AddMinutes(-1), accessPermission: 100000000);
        // #3705 must-not-fire: blank (Standard) and Limited are not candidates.
        table.Add(Guid.NewGuid(), assigned: null, modified: Now.AddMinutes(-1), accessPermission: null);
        table.Add(Guid.NewGuid(), assigned: null, modified: Now.AddMinutes(-1), accessPermission: 100000001);
        // #3705 must-fire: a value that is no known level ranks as Restricted, so it is a candidate.
        var unknown = Guid.NewGuid();
        table.Add(unknown, assigned: null, modified: Now.AddMinutes(-2), accessPermission: 100000003);
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        var (roots, truncated) = await store.ScanRecentlyChangedRestrictedRootsAsync(ExternalGrantRootType.Matter, since, CancellationToken.None);

        truncated.Should().BeFalse();
        roots.Select(r => r.RootId).Should().Equal(recent, unknown, atBound);
        table.Filters.Should().ContainSingle().Which.Should().Be(
            "(sprk_accesspermission ne null and sprk_accesspermission ne 100000000 and sprk_accesspermission ne 100000001) " +
            "and modifiedon ge 2026-11-05T11:40:00Z");
        table.OrderBys.Should().Equal("modifiedon desc");
    }

    /// <summary>
    /// Task 049 (fix round 2): the ledger scan reads the rows newest change first, so when more live rows exist than one scan
    /// reads, the most recently changed are kept. Unordered, a root whose ledger row changed after the bound was reached could
    /// be left out of every run.
    /// </summary>
    [Fact]
    public async Task TheLedgerRootScan_ReadsNewestChangeFirst_SoAScanPastItsBoundKeepsARecentlyChangedRow()
    {
        for (var i = 0; i < AssignedAccessStore.MaxScanRows; i++)
            _table.Add(Row(matter: Guid.NewGuid(), source: "sprk_assignedattorney1", state: AssignedAccessState.Granted,
                contact: Contact, modified: Now.AddDays(-30).AddSeconds(i)));
        var recent = Guid.NewGuid();
        _table.Add(Row(matter: recent, source: "sprk_assignedattorney1", state: AssignedAccessState.Granted,
            contact: Contact, modified: Now.AddMinutes(-1))); // stored last

        var (roots, truncated) = await _store.ScanLedgerRootsAsync(CancellationToken.None);

        truncated.Should().BeTrue("one more live row exists than one scan reads");
        roots.Should().HaveCount(AssignedAccessStore.MaxScanRows);
        roots.Select(r => r.RootId).Should().Contain(recent, "newest change first: the recently changed row is inside the bound");
        _table.OrderBys.Should().Equal("modifiedon desc");
    }

    /// <summary>
    /// Task 049 fix round 3 (K2): a ledger root scan carries the root's newest live-row change (one entry per root), so the
    /// reconciliation job can rank a root whose ledger row changed recently.
    /// </summary>
    [Fact]
    public async Task TheLedgerRootScans_CarryTheNewestChangeOfEachRoot_OneEntryPerRoot()
    {
        var matter = Guid.NewGuid();
        _table.Add(Row(matter: matter, source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact, modified: Now.AddMinutes(-9)));
        _table.Add(Row(matter: matter, source: "sprk_assignedattorney2", state: AssignedAccessState.Granted, contact: Contact, modified: Now.AddMinutes(-2)));

        var (all, _) = await _store.ScanLedgerRootsAsync(CancellationToken.None);
        var (recent, _) = await _store.ScanRecentlyChangedLedgerRootsAsync(Now.AddMinutes(-20), CancellationToken.None);

        all.Should().ContainSingle().Which.ModifiedOn.Should().Be(Now.AddMinutes(-2));
        recent.Should().ContainSingle().Which.ModifiedOn.Should().Be(Now.AddMinutes(-2));
    }

    /// <summary>
    /// Task 049 (fix round 2): the ledger recent-change scan returns the roots of live rows changed at or after its bound,
    /// newest first, with the full scan's predicate (no Revoked, deactivated or inherited-share row).
    /// </summary>
    [Fact]
    public async Task TheLedgerRecentChangeScan_ReturnsOnlyRootsOfLiveRowsChangedSinceItsBound_NewestFirst()
    {
        var (before, atBound, recent, revoked, inherited) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var since = Now.AddMinutes(-20);
        _table.Add(Row(matter: before, source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact, modified: since.AddSeconds(-1)));
        _table.Add(Row(matter: atBound, source: "sprk_assignedattorney1", state: AssignedAccessState.Granted, contact: Contact, modified: since));
        _table.Add(Row(matter: recent, source: null, state: AssignedAccessState.Shared, contact: Contact, modified: Now.AddMinutes(-1)));
        _table.Add(Row(matter: revoked, source: "sprk_assignedattorney1", state: AssignedAccessState.Revoked, contact: Contact, modified: Now.AddMinutes(-1)));
        _table.Add(Row(workAssignment: inherited, source: Inherited("sprk_matter", Matter), state: AssignedAccessState.Shared, user: User, modified: Now.AddMinutes(-1)));

        var (roots, truncated) = await _store.ScanRecentlyChangedLedgerRootsAsync(since, CancellationToken.None);

        truncated.Should().BeFalse();
        roots.Select(r => r.RootId).Should().Equal(recent, atBound);
        _table.Filters.Should().ContainSingle().Which.Should().EndWith(" and modifiedon ge 2026-11-05T11:40:00Z");
        _table.OrderBys.Should().Equal("modifiedon desc");
    }

    /// <summary>
    /// <c>sprk_matters</c> rows (the matter id, one Assigned column, <c>modifiedon</c>) that EVALUATE the <c>$filter</c> they
    /// are sent (<see cref="ODataFilter"/>), apply <c>$orderby</c> (<c>column asc|desc</c>) and <c>$top</c>, and return the
    /// <c>$select</c>ed columns. A read with no <c>$orderby</c> returns the rows in the order they were stored, as nothing
    /// obliges Dataverse to do otherwise.
    /// </summary>
    private sealed class AssignedRootsTable : DataverseWebApiClient
    {
        private readonly List<Dictionary<string, object?>> _rows = new();

        public AssignedRootsTable()
            : base(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                    .Build(),
                NullLogger<DataverseWebApiClient>.Instance,
                NoCredential.Instance)
        {
        }

        public List<string> Filters { get; } = new();

        public List<string> OrderBys { get; } = new();

        public void Add(Guid id, Guid? assigned, DateTimeOffset modified, int? accessPermission = null) => _rows.Add(new(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matterid"] = id,
            ["_sprk_assignedattorney1_value"] = assigned,
            ["sprk_accesspermission"] = accessPermission,
            ["modifiedon"] = modified,
        });

        public override Task<List<T>> QueryAsync<T>(string entitySetName, string? filter = null, string? select = null,
            int? top = null, int? skip = null, CancellationToken cancellationToken = default)
            => Read<T>(entitySetName, filter, select, top, orderBy: null);

        public override Task<List<T>> QueryOrderedAsync<T>(string entitySetName, string? filter, string? select, int? top,
            string orderBy, CancellationToken cancellationToken = default)
            => Read<T>(entitySetName, filter, select, top, orderBy);

        private Task<List<T>> Read<T>(string entitySetName, string? filter, string? select, int? top, string? orderBy)
        {
            entitySetName.Should().Be("sprk_matters");
            if (filter is not null) Filters.Add(filter);
            if (orderBy is not null) OrderBys.Add(orderBy);

            IEnumerable<Dictionary<string, object?>> rows = _rows.Where(filter is null ? (_ => true) : ODataFilter.Parse(filter));
            if (orderBy is not null)
            {
                var parts = orderBy.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                object? Key(Dictionary<string, object?> r) => r.TryGetValue(parts[0], out var v) ? v : null;
                rows = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase)
                    ? rows.OrderByDescending(Key)
                    : rows.OrderBy(Key);
            }

            var columns = select?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var page = rows.Take(top ?? int.MaxValue)
                .Select(r => columns is null ? r : columns.ToDictionary(c => c, c => r.TryGetValue(c, out var v) ? v : null))
                .ToList();
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(page))!);
        }
    }

    // ── Manage Access subject names ──────────────────────────────────────────────────────────────────────────────

    private static readonly Guid Organization = Guid.Parse("15800000-0000-0000-0000-00000000ee01");

    private static readonly AssignedSubject[] ContactAndOrganization =
    {
        new(AssignedSubjectKind.Contact, Contact),
        new(AssignedSubjectKind.Organization, Organization),
    };

    /// <summary>
    /// An organization's name is read from <c>sprk_organizationname</c>, its primary-name column. <c>sprk_organization</c>
    /// has no <c>sprk_name</c>: Dataverse answers a <c>$select</c> naming it with a 400, so every organization suggestion was
    /// listed without a name.
    /// </summary>
    [Fact]
    public async Task SubjectNames_ReadAnOrganizationsNameFromSprkOrganizationname()
    {
        var tables = new SubjectTables();
        var store = new AssignedAccessStore(tables, NullLogger<AssignedAccessStore>.Instance);

        var names = await store.ReadSubjectNamesAsync(ContactAndOrganization, CancellationToken.None);

        tables.Selects["sprk_organizations"].Should().Be("sprk_organizationid,sprk_organizationname");
        tables.Selects["contacts"].Should().Be("contactid,fullname");
        names.Should().BeEquivalentTo(new Dictionary<Guid, string>
        {
            [Contact] = "Casey Contact",
            [Organization] = "Acme Org",
        });
    }

    /// <summary>
    /// Each subject kind's names are read on their own: a failed contact read keeps the organization names, and a failed
    /// organization read keeps the contact names (display only: what failed is simply left out).
    /// </summary>
    [Theory]
    [InlineData("contacts")]
    [InlineData("sprk_organizations")]
    public async Task SubjectNames_AFailedReadOfOneKind_KeepsTheOtherKindsNames(string failingSet)
    {
        var tables = new SubjectTables { Failing = failingSet };
        var store = new AssignedAccessStore(tables, NullLogger<AssignedAccessStore>.Instance);

        var names = await store.ReadSubjectNamesAsync(ContactAndOrganization, CancellationToken.None);

        names.Should().BeEquivalentTo(failingSet == "contacts"
            ? new Dictionary<Guid, string> { [Organization] = "Acme Org" }
            : new Dictionary<Guid, string> { [Contact] = "Casey Contact" });
    }

    /// <summary>
    /// <c>contacts</c> and <c>sprk_organizations</c> as Dataverse answers them: a <c>$select</c> naming a column the table
    /// does not have is refused with a 400, as is any read of the set named <see cref="Failing"/>. Records the
    /// <c>$select</c> each set was sent.
    /// </summary>
    private sealed class SubjectTables : DataverseWebApiClient
    {
        private readonly Dictionary<string, Dictionary<string, object?>> _rows = new()
        {
            ["contacts"] = new() { ["contactid"] = Contact, ["fullname"] = "Casey Contact" },
            ["sprk_organizations"] = new() { ["sprk_organizationid"] = Organization, ["sprk_organizationname"] = "Acme Org" },
        };

        public SubjectTables()
            : base(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                    .Build(),
                NullLogger<DataverseWebApiClient>.Instance,
                NoCredential.Instance)
        {
        }

        public string? Failing { get; init; }

        public Dictionary<string, string?> Selects { get; } = new();

        public override Task<List<T>> QueryAsync<T>(string entitySetName, string? filter = null, string? select = null,
            int? top = null, int? skip = null, CancellationToken cancellationToken = default)
        {
            Selects[entitySetName] = select;
            var row = _rows[entitySetName];
            if (entitySetName == Failing)
                throw new HttpRequestException($"{entitySetName}: the read failed.", null, HttpStatusCode.InternalServerError);

            var columns = (select ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (columns.FirstOrDefault(c => !row.ContainsKey(c)) is { } missing)
                throw new HttpRequestException($"Could not find a property named '{missing}' on {entitySetName}.", null, HttpStatusCode.BadRequest);

            var projected = columns.ToDictionary(c => c, c => row[c]);
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(new[] { projected }))!);
        }
    }

    // ── The link candidates: the systemusers a contact may represent (#3120, DI-174) ─────────────────────────────

    private static Dictionary<string, object?> SystemUser(Guid contact, bool disabled = false) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["systemuserid"] = Guid.NewGuid(),
        ["_sprk_primarycontact_value"] = contact,
        ["azureactivedirectoryobjectid"] = Guid.NewGuid(),
        ["isdisabled"] = disabled,
        ["accessmode"] = 0,
        ["applicationid"] = null,
        ["sprk_isexternal"] = false,
    };

    /// <summary>
    /// #3120: the read is the COMPLETE set of users a contact may represent, so it must not stop at an arbitrary prefix. The
    /// old read asked for 10 rows; a contact linked to 11 users lost one, and the caller's "exactly one eligible" was decided
    /// on a part of the set.
    /// </summary>
    [Fact]
    public async Task TheLinkCandidates_OfAContactLinkedToMoreThanTenUsers_AreEveryLinkedUser()
    {
        var table = new SystemUsersTable();
        var users = Enumerable.Range(0, 11).Select(_ => SystemUser(Contact)).ToList();
        users.ForEach(table.Add);
        table.Add(SystemUser(Guid.NewGuid())); // another contact's user
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        var candidates = await store.ReadLinkCandidatesAsync(Contact, boundOid: null, CancellationToken.None);

        candidates.Select(c => c.SystemUserId).Should().BeEquivalentTo(users.Select(u => (Guid)u["systemuserid"]!));
        candidates.Should().OnlyContain(c => c.PrimaryContactId == Contact);
    }

    /// <summary>#3120: the read asks for one row past the cap, so a full page is told apart from a complete set.</summary>
    [Fact]
    public async Task TheLinkCandidates_AskForOneRowPastTheCap_WithTheLinkAndOidFilter()
    {
        var table = new SystemUsersTable();
        var oid = Guid.NewGuid();
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        await store.ReadLinkCandidatesAsync(Contact, oid, CancellationToken.None);

        table.Tops.Should().ContainSingle().Which.Should().Be(AssignedAccessStore.MaxScanRows + 1).And.Be(5000);
        table.Filters.Should().ContainSingle().Which.Should().Be(
            $"_sprk_primarycontact_value eq {Contact:D} or azureactivedirectoryobjectid eq {oid:D}");
    }

    /// <summary>
    /// #3120: exactly the cap is a complete set; one row more is NOT a set the caller can decide on — the read throws (never a
    /// silent prefix), naming the contact and the cap.
    /// </summary>
    [Fact]
    public async Task TheLinkCandidates_PastTheCap_Throw_AndAtTheCap_AreReturned()
    {
        var table = new SystemUsersTable();
        for (var i = 0; i < AssignedAccessStore.MaxScanRows; i++)
            table.Add(SystemUser(Contact));
        var store = new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance);

        (await store.ReadLinkCandidatesAsync(Contact, null, CancellationToken.None))
            .Should().HaveCount(AssignedAccessStore.MaxScanRows, "the cap itself is a complete set");

        table.Add(SystemUser(Contact));

        var read = () => store.ReadLinkCandidatesAsync(Contact, null, CancellationToken.None);
        (await read.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain(Contact.ToString("D")).And.Contain(AssignedAccessStore.MaxScanRows.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// #3120 (D-199), through the ONE representation rule over the production store: 12 linked users of whom the first and the
    /// last are eligible. A 10-row prefix held exactly one eligible user, so a caller picked it; the whole set holds two, and
    /// several eligible users must refuse.
    /// </summary>
    [Fact]
    public async Task WhoAContactRepresents_IsDecidedOnEveryLinkedUser_NotAPrefixWithOneEligibleUser()
    {
        var table = new SystemUsersTable();
        table.Add(SystemUser(Contact));
        for (var i = 0; i < 10; i++)
            table.Add(SystemUser(Contact, disabled: true));
        table.Add(SystemUser(Contact));

        var result = await Representation(table).ResolveAsync(
            Contact, rootIsRestricted: false, BindingColumnMissingPolicy.DecideOnLink, CancellationToken.None);

        result.Status.Should().Be(ContactRepresentationStatus.Read);
        result.Users.Should().HaveCount(12);
        result.Users.Count(u => u.Eligibility == Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.ShareEligibility.Eligible)
            .Should().Be(2, "several eligible users — the caller refuses rather than pick one");
    }

    /// <summary>#3120: a contact linked to more users than one read returns is "could not tell" (fail closed), never a partial answer.</summary>
    [Fact]
    public async Task WhoAContactRepresents_PastTheCap_IsUnreadable_NotAPartialSet()
    {
        var table = new SystemUsersTable();
        for (var i = 0; i <= AssignedAccessStore.MaxScanRows; i++)
            table.Add(SystemUser(Contact));

        var result = await Representation(table).ResolveAsync(
            Contact, rootIsRestricted: false, BindingColumnMissingPolicy.DecideOnLink, CancellationToken.None);

        result.Status.Should().Be(ContactRepresentationStatus.Unreadable);
        result.Users.Should().BeEmpty();
        result.Fault.Should().BeOfType<InvalidOperationException>();
    }

    private static ContactUserRepresentation Representation(SystemUsersTable table)
    {
        var identities = new Sprk.Bff.Api.Tests.AccessControl.IdentityBinding.InMemoryContactIdentityStore();
        identities.AddContact(Contact);
        return new ContactUserRepresentation(
            identities,
            new AssignedAccessStore(table, NullLogger<AssignedAccessStore>.Instance),
            new GrantPolicyTestDoubles.FlagStubParticipationService(RootRecordFlags.None));
    }

    /// <summary>An in-memory <c>systemusers</c> table that evaluates the <c>$filter</c> and honours <c>$top</c>; records both.</summary>
    private sealed class SystemUsersTable : DataverseWebApiClient
    {
        private readonly List<Dictionary<string, object?>> _rows = new();

        public SystemUsersTable()
            : base(new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                    .Build(),
                NullLogger<DataverseWebApiClient>.Instance,
                NoCredential.Instance)
        {
        }

        public List<string> Filters { get; } = new();

        public List<int?> Tops { get; } = new();

        public void Add(Dictionary<string, object?> row) => _rows.Add(row);

        public override Task<List<T>> QueryAsync<T>(string entitySetName, string? filter = null, string? select = null,
            int? top = null, int? skip = null, CancellationToken cancellationToken = default)
        {
            entitySetName.Should().Be("systemusers");
            if (filter is not null) Filters.Add(filter);
            Tops.Add(top);

            var columns = select?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var page = _rows.Where(filter is null ? (_ => true) : ODataFilter.Parse(filter))
                .Take(top ?? int.MaxValue)
                .Select(r => columns is null ? r : columns.ToDictionary(c => c, c => r.TryGetValue(c, out var v) ? v : null))
                .ToList();
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(JsonSerializer.Serialize(page))!);
        }
    }

    private sealed class NoCredential : TokenCredential
    {
        public static readonly NoCredential Instance = new();

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new NotSupportedException("This double issues no HTTP.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new NotSupportedException("This double issues no HTTP.");
    }
}
