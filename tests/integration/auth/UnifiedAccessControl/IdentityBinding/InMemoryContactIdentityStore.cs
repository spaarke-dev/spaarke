using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;

/// <summary>
/// A small Dataverse-shaped ROW STORE behind <see cref="IContactIdentityStore"/> for task 141's tests. It is
/// the module-boundary double (ADR-038: no HTTP doubles) and it behaves like the platform where the binding
/// depends on it:
/// <list type="bullet">
///   <item>oid and email matching are case-INSENSITIVE (Dataverse's SQL collation), and the oid is matched on
///     the stored TEXT, so an upper-case stored oid still matches;</item>
///   <item>both lookups honour <c>$top=2</c>; the email lookup returns ACTIVE rows only, the oid lookup any state;</item>
///   <item>every row has a version; <c>If-Match</c> writes fail with 412 when it moved;</item>
///   <item>the schema is owner round 4 item 4's B2: the BINDING (<see cref="Contact.Oid"/>,
///     <c>sprk_externalobjectid</c>) is field-secured, and the platform's uniqueness lives on a separate UNSECURED
///     mirror (<see cref="Contact.KeyMirror"/>, <c>sprk_externalobjectidkey</c>), whose alternate key (when
///     <see cref="KeyDefined"/>) is unique among non-null values. A create is create-only on the MIRROR (412 when
///     any contact — of any state — holds the oid there), and a bind writes binding and mirror together and fails
///     with the duplicate-key fault (<see cref="StoreWriteStatus.KeyConflict"/>) when ANOTHER contact holds the
///     oid in its mirror. Seeding a binding seeds the matching mirror (schema step (a) copies every existing
///     binding into it); <c>keyMirror</c> seeds a squatted or half-cleared one. This is a combination Dataverse
///     allows — the key column is not field-secured — unlike the pre-B2 double, which modelled a key on the
///     secured column;</item>
///   <item><see cref="MaskBindingColumn"/> reproduces field-level-security masking of the BINDING only: the oid
///     comes back null in rows AND is treated as null in filters (Dataverse substitutes null — documented). The
///     mirror is not secured, so it is never masked and the unique index still applies.</item>
///   <item><see cref="MaskIdentityColumns"/> reproduces masking of the PLANE and the COLLISION FLAG (field-secured since
///     the contact security schema step): both come back null in rows, and the plane is null in filters. With
///     <see cref="IdentityColumnsProof"/> (the outcome of the real <see cref="SecuredColumnReadProof"/>, Proven by default)
///     (or, per column set, <see cref="BindingColumnsProof"/> and <see cref="CollisionColumnsProof"/>) every read applies
///     the production marking (<see cref="DataverseContactIdentityStore.WithIdentityColumnsProof(ContactLookup, ColumnReadProofOutcome, ColumnReadProofOutcome)"/>)
///     and the probe the production verdict (<see cref="DataverseContactIdentityStore.ClassifyProbe(ContactLookup, ColumnReadProofOutcome)"/>),
///     as the Dataverse store does.</item>
/// </list>
/// Failures are injected per operation. Every write is recorded in <see cref="Writes"/>, every read in
/// <see cref="Reads"/>, so a test asserts what the code DID, not only what it returned.
/// </summary>
public sealed class InMemoryContactIdentityStore : IContactIdentityStore
{
    private readonly object _gate = new();
    private int _version = 1;

    public sealed class Contact
    {
        public Guid Id { get; init; }
        public int StateCode { get; set; }
        public string? Oid { get; set; }

        /// <summary><c>sprk_externalobjectidkey</c> — the unsecured uniqueness mirror (B2).</summary>
        public string? KeyMirror { get; set; }

        public int? Plane { get; set; }
        public string? Email { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public CollisionFlag? Flag { get; set; }

        /// <summary>Task 184: <c>sprk_externalinvitedon</c> — the pending-invite marker (field-secured; only the BFF writes it).</summary>
        public DateTimeOffset? InvitedOn { get; set; }

        /// <summary>
        /// Task 185: <c>sprk_externalinvitecodehash</c> — the current invite code's stored value (field-secured, no Reader
        /// access). Written with the marker, cleared by the consuming bind.
        /// </summary>
        public string? InviteCodeHash { get; set; }

        /// <summary>
        /// <c>sprk_externalinvitedemailhash</c> — the invite stamp's salted hash of the invited address (field-secured).
        /// Written with the marker, cleared by every consuming bind.
        /// </summary>
        public string? InvitedEmailHash { get; set; }

        /// <summary><c>sprk_externalinvitedtenantid</c> — the tenant the invite named, as stored text (field-secured).</summary>
        public string? InvitedTenantId { get; set; }

        /// <summary>A9 (r3 task 046): <c>sprk_externaltenantid</c> — the home directory of a WorkforceHome contact.</summary>
        public string? ExternalTenantId { get; set; }

        /// <summary>A9 (r3 task 047): the registration form's department.</summary>
        public string? Department { get; set; }

        /// <summary>Slice C: <c>sprk_externalaccessremovedon</c> — an administrator removed the person's external access.</summary>
        public DateTimeOffset? RemovedOn { get; set; }

        /// <summary>Slice C3: <c>sprk_accesspermissiongrant</c> — the contact's access permission baseline (cleared by a removal).</summary>
        public int? AccessPermissionGrant { get; set; }

        /// <summary>Slice C3: <c>sprk_standinggrant</c> — the contact's standing grant (cleared by a removal).</summary>
        public int? StandingGrant { get; set; }

        /// <summary>A9 (r3 task 047): <c>ownerid</c> when a team owns the row (the registration create).</summary>
        public Guid? OwnerTeamId { get; set; }

        public int Version { get; set; }
    }

    /// <summary>
    /// A contact-level <c>sprk_externalrecordaccess</c> row. Task 185 (option (c)): the identity store never READS grants
    /// (no bind is decided on one); the rows are seeded only so a test can show a grant changes nothing.
    /// </summary>
    public sealed record Grant(Guid ContactId, int StateCode, DateOnly? ExpiresOn);

    public sealed class SystemUser
    {
        public Guid Id { get; init; }
        public Guid? Oid { get; set; }
        public string? Email { get; set; }
        public string? DomainName { get; set; }
        public Guid? PrimaryContactId { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public bool IsDisabled { get; set; }
        public int AccessMode { get; set; }
        public Guid? ApplicationId { get; set; }

        /// <summary>A9 (r3 task 046): the stored home link — <c>sprk_hometenantid</c> / <c>sprk_homeobjectid</c> (FIELD-SECURED).</summary>
        public string? HomeTenantId { get; set; }
        public string? HomeObjectId { get; set; }

        /// <summary>A9: the UNSECURED key mirrors <c>sprk_hometenantidkey</c> / <c>sprk_homeobjectidkey</c>. Nothing resolves by them.</summary>
        public string? HomeTenantIdKey { get; set; }
        public string? HomeObjectIdKey { get; set; }

        public int Version { get; set; }
    }

    public Dictionary<Guid, Contact> Contacts { get; } = new();
    public Dictionary<Guid, SystemUser> SystemUsers { get; } = new();

    /// <summary>Contact-level grant rows (never read by this store; see <see cref="Grant"/>).</summary>
    public List<Grant> Grants { get; } = new();

    /// <summary>
    /// Task 184: the marker read (marker + code hash, one query) ends this way. <see cref="LookupStatus.ColumnMissing"/>
    /// also makes the marker WRITE answer <see cref="StoreWriteStatus.ColumnMissing"/> — an environment before the schema
    /// script.
    /// </summary>
    public LookupStatus InviteMarkerStatus { get; set; } = LookupStatus.Read;

    /// <summary>
    /// Task 185: the hash column is not provisioned (the marker column is): the marker read, which selects both, answers
    /// <see cref="LookupStatus.ColumnMissing"/>, and the marker-and-hash WRITE answers
    /// <see cref="StoreWriteStatus.ColumnMissing"/> naming the hash column.
    /// </summary>
    public bool InviteCodeHashColumnMissing { get; set; }

    /// <summary>Task 185: every bind (plain or consuming) that the <c>If-Match</c> version refused with 412.</summary>
    public int BindPreconditionFailures { get; private set; }

    /// <summary>
    /// The invite stamp columns' readability proof outcome: an email hash read empty is marked unproven unless this is
    /// <see cref="ColumnReadProofOutcome.Proven"/> (the Dataverse store's third proof).
    /// </summary>
    internal ColumnReadProofOutcome InviteStampColumnsProof { get; set; } = ColumnReadProofOutcome.Proven;

    /// <summary>The stamp columns read null (a profile that cannot read them) while the rows still hold values.</summary>
    public bool MaskInviteStampColumns { get; set; }

    /// <summary>Every invite stamp the marker write received (the stored hash and the tenant), in order.</summary>
    public List<InviteStamp> InviteStampWrites { get; } = new();

    /// <summary>Task 184: the intent read throws (a transport fault the store did not convert into a status).</summary>
    public bool ThrowOnIntentRead { get; set; }

    /// <summary>#3313: the message of the intent read's thrown fault (default <c>injected intent-read fault</c>).</summary>
    public string? IntentReadFaultMessage { get; set; }

    /// <summary>Task 184: the marker write fails with this status (null = it behaves like the platform).</summary>
    public StoreWriteStatus? MarkerWriteFailure { get; set; }

    /// <summary>#3313: the error text of an injected marker-write failure (default <c>injected</c>).</summary>
    public string? MarkerWriteError { get; set; }

    /// <summary>(operation, rowId, detail) for every write that LANDED.</summary>
    public List<(string Op, Guid? RowId, string Detail)> Writes { get; } = new();

    /// <summary>Every read, by operation name.</summary>
    public List<string> Reads { get; } = new();

    /// <summary>
    /// ISS-005 (#1673): the production <c>DataverseContactIdentityStore.CreatePayload</c> body of every create request that
    /// reached the store (the real builder, so a test asserts the <c>ownerid@odata.bind</c> the platform would receive).
    /// </summary>
    public List<Dictionary<string, object?>> CreatePayloads { get; } = new();

    public bool KeyDefined { get; set; } = true;
    public bool MaskBindingColumn { get; set; }

    /// <summary>The plane and the collision flag read null, in rows and (the plane) in filters.</summary>
    public bool MaskIdentityColumns { get; set; }

    /// <summary>Only the collision flag reads null in rows (a profile granting the plane but not the collision columns).</summary>
    public bool MaskCollisionColumns { get; set; }

    /// <summary>The binding columns' readability proof outcome every read is marked by (the Dataverse store's proof).</summary>
    internal ColumnReadProofOutcome BindingColumnsProof { get; set; } = ColumnReadProofOutcome.Proven;

    /// <summary>The collision columns' readability proof outcome every read is marked by (the Dataverse store's proof).</summary>
    internal ColumnReadProofOutcome CollisionColumnsProof { get; set; } = ColumnReadProofOutcome.Proven;

    /// <summary>Slice C: the removed marker's readability proof outcome every read is marked by (the Dataverse store's proof).</summary>
    internal ColumnReadProofOutcome RemovedMarkerProof { get; set; } = ColumnReadProofOutcome.Proven;

    /// <summary>
    /// Both column sets' outcome: setting it sets both proofs; reading it gives the weaker of the two (Proven only when both
    /// are, a fault before an unproven read). The masking probe is decided on it, as the Dataverse store's probe is.
    /// </summary>
    internal ColumnReadProofOutcome IdentityColumnsProof
    {
        get => BindingColumnsProof == ColumnReadProofOutcome.Faulted || CollisionColumnsProof == ColumnReadProofOutcome.Faulted
            ? ColumnReadProofOutcome.Faulted
            : BindingColumnsProof == ColumnReadProofOutcome.Proven && CollisionColumnsProof == ColumnReadProofOutcome.Proven
                ? ColumnReadProofOutcome.Proven
                : ColumnReadProofOutcome.Unproven;
        set
        {
            BindingColumnsProof = value;
            CollisionColumnsProof = value;
        }
    }
    public LookupStatus OidLookupStatus { get; set; } = LookupStatus.Read;
    public LookupStatus EmailLookupStatus { get; set; } = LookupStatus.Read;

    /// <summary>A9 (r3 task 046): the stored-link read ends this way.</summary>
    public LookupStatus HomeLinkLookupStatus { get; set; } = LookupStatus.Read;

    /// <summary>A9 (r3 task 048): the guest-systemuser read (the link route's target) ends this way.</summary>
    public LookupStatus GuestSystemUserLookupStatus { get; set; } = LookupStatus.Read;

    /// <summary>A9 (r3 task 048): the link write fails with this status (null = it behaves like the platform).</summary>
    public StoreWriteStatus? HomeLinkWriteFailure { get; set; }

    /// <summary>A9 (r3 task 048): runs once, inside the link write, before its version check (a concurrent writer).</summary>
    public Action<SystemUser>? BeforeHomeLinkWrite { get; set; }

    /// <summary>A9 (r3 task 046): the home contact read ends this way.</summary>
    public LookupStatus HomeContactLookupStatus { get; set; } = LookupStatus.Read;

    /// <summary>r3 task 079: the home-tenant read ends this way.</summary>
    public LookupStatus HomeTenantReadStatus { get; set; } = LookupStatus.Read;

    /// <summary>r3 task 079: the home-tenant read throws.</summary>
    public bool ThrowOnHomeTenantRead { get; set; }
    public bool FailReferences { get; set; }
    public bool FailGetContact { get; set; }
    /// <summary>Reinstate option (b): <c>GetContactAsync</c> answers the row with an empty statecode (a statecode not read).</summary>
    public bool MaskStateCode { get; set; }
    /// <summary>Task 181: <see cref="LookupStatus.ColumnMissing"/> makes <c>GetContactAsync</c> answer that a binding column is not provisioned.</summary>
    public LookupStatus GetContactStatus { get; set; } = LookupStatus.Read;
    public bool FailBind { get; set; }
    public bool FailCreate { get; set; }
    public bool FailFlagWrites { get; set; }
    public bool FailSystemUserScan { get; set; }
    public int ScanPageSize { get; set; } = 500;

    /// <summary>Oids whose NEXT oid lookup fails (one-shot each) — a transient read failure for one user.</summary>
    public HashSet<Guid> FailOidLookupOnceFor { get; } = new();

    /// <summary>Runs inside a create, after the key check and before the insert — to stage a race.</summary>
    public Func<Guid, Task>? BeforeCreate { get; set; }

    /// <summary>Runs inside a bind before its <c>If-Match</c> check — to stage a concurrent writer.</summary>
    public Action<Contact>? BeforeBind { get; set; }

    /// <summary>
    /// Runs inside EVERY flag write or clear before its <c>If-Match</c> check — to stage a concurrent writer, e.g.
    /// another identity's party appended between the job's scan and its clear. The hook decides which row and how
    /// often it fires. Call <see cref="Touch"/> inside it to move the row version, as a real concurrent write would.
    /// </summary>
    public Action<Contact>? BeforeFlagWrite { get; set; }

    /// <summary>The masking probe itself cannot be read (<see cref="BindingReadability.Failed"/>).</summary>
    public bool FailProbe { get; set; }

    /// <summary>The flagged-contact scan returns rows WITHOUT a row version (a read that carried no etag).</summary>
    public bool ScanFlaggedWithoutETags { get; set; }

    /// <summary>
    /// A9 (r3 task 047): field-level-security masking of the A9 SECURED columns (<c>contact.sprk_externaltenantid</c>,
    /// <c>systemuser.sprk_hometenantid</c> / <c>sprk_homeobjectid</c>): they come back null in rows. The mirrors are not masked.
    /// </summary>
    public bool MaskHomeColumns { get; set; }

    /// <summary>A9 (r3 task 047): the home masking probe cannot be read.</summary>
    public bool FailHomeProbe { get; set; }

    /// <summary>A9 (r3 task 047): the licensed-user email read fails.</summary>
    public bool FailLicensedUserLookup { get; set; }

    /// <summary>A9 (r3 task 047): the default-team read fails.</summary>
    public bool FailTeamLookup { get; set; }

    /// <summary>A9 (r3 task 047, fix round 1): the home masking probe reports a column that is not provisioned.</summary>
    public bool HomeProbeColumnMissing { get; set; }

    /// <summary>A9 (r3 task 047, fix round 1): a create ends with this status instead of writing (e.g. <c>Forbidden</c>).</summary>
    public StoreWriteStatus? CreateStatusOverride { get; set; }

    /// <summary>A9 (r3 task 047, fix round 3): the error text of an injected flag-write failure (default <c>injected</c>).</summary>
    public string? FlagWriteError { get; set; }

    /// <summary>A9 (r3 task 047, fix round 2): the inactive-contact-by-email read fails.</summary>
    public bool FailInactiveEmailLookup { get; set; }

    /// <summary>A9 (r3 task 047, fix round 2): a bind ends with this status instead of writing (e.g. <c>Forbidden</c>).</summary>
    public StoreWriteStatus? BindStatusOverride { get; set; }

    /// <summary>A9 (r3 task 047, fix round 1): the business-unit-by-name read fails.</summary>
    public bool FailBusinessUnitLookup { get; set; }

    /// <summary>A9 (r3 task 047, fix round 1): business units by NAME (the Secure Record guard's read).</summary>
    public Dictionary<string, List<Guid>> BusinessUnitsByName { get; } = new(StringComparer.Ordinal);

    /// <summary>A9 (r3 task 047): each business unit's default owner team(s) (<c>isdefault</c>, <c>teamtype = 0</c>).</summary>
    public Dictionary<Guid, List<Guid>> DefaultTeams { get; } = new();

    /// <summary>
    /// Runs after EVERY read is recorded, with the read's name (the <see cref="Reads"/> entry) — to stage a
    /// concurrent writer at a precise point, e.g. between the job's flag scan and its clear.
    /// </summary>
    public Action<string>? AfterRead { get; set; }

    /// <summary>Marks a row as changed by someone else (a new version), as a concurrent write would.</summary>
    public void Touch(Contact contact) => contact.Version = NextVersion();

    /// <summary>Clears every row, record and injected failure (shared-fixture reuse).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            Contacts.Clear();
            SystemUsers.Clear();
            Writes.Clear();
            Reads.Clear();
            CreatePayloads.Clear();
            KeyDefined = true;
            MaskBindingColumn = false;
            MaskIdentityColumns = false;
            MaskCollisionColumns = false;
            IdentityColumnsProof = ColumnReadProofOutcome.Proven;
            OidLookupStatus = LookupStatus.Read;
            EmailLookupStatus = LookupStatus.Read;
            HomeLinkLookupStatus = LookupStatus.Read;
            GuestSystemUserLookupStatus = LookupStatus.Read;
            HomeLinkWriteFailure = null;
            BeforeHomeLinkWrite = null;
            HomeContactLookupStatus = LookupStatus.Read;
            HomeTenantReadStatus = LookupStatus.Read;
            ThrowOnHomeTenantRead = false;
            FailReferences = FailGetContact = FailBind = FailCreate = FailFlagWrites = FailSystemUserScan = FailProbe = false;
            ScanFlaggedWithoutETags = false;
            MaskHomeColumns = FailHomeProbe = FailLicensedUserLookup = FailTeamLookup = false;
            HomeProbeColumnMissing = FailBusinessUnitLookup = false;
            CreateStatusOverride = null;
            FailInactiveEmailLookup = false;
            FlagWriteError = null;
            BindStatusOverride = null;
            BusinessUnitsByName.Clear();
            DefaultTeams.Clear();
            Grants.Clear();
            InviteMarkerStatus = LookupStatus.Read;
            InviteCodeHashColumnMissing = false;
            BindPreconditionFailures = 0;
            ThrowOnIntentRead = false;
            IntentReadFaultMessage = null;
            MarkerWriteFailure = null;
            MarkerWriteError = null;
            InviteStampColumnsProof = ColumnReadProofOutcome.Proven;
            MaskInviteStampColumns = false;
            InviteStampWrites.Clear();
            FailOidLookupOnceFor.Clear();
            BeforeCreate = null;
            BeforeBind = null;
            BeforeFlagWrite = null;
            AfterRead = null;
        }
    }

    // ── Seeding ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Seeds a contact. A well-formed binding seeds the matching uniqueness mirror (lowercase "D"), as schema step
    /// (a) copies every existing binding into it and every BFF write sets both. <paramref name="keyMirror"/> seeds
    /// the mirror explicitly instead — a squatted or half-cleared one; <paramref name="deriveKeyMirror"/> = false
    /// seeds a binding with NO mirror (a binding an operator wrote by hand).
    /// </summary>
    public Contact AddContact(Guid id, string? email = null, string? oid = null, IdentityPlaneMarker? plane = null,
        int stateCode = 0, CollisionFlag? flag = null, string? keyMirror = null, bool deriveKeyMirror = true,
        DateTimeOffset? invitedOn = null, string? inviteCodeHash = null)
    {
        var mirror = keyMirror
            ?? (deriveKeyMirror && oid is not null && Guid.TryParse(oid.Trim(), out var g) && g != Guid.Empty
                ? g.ToString("D")
                : null);
        var c = new Contact
        {
            Id = id,
            Email = email,
            Oid = oid,
            KeyMirror = mirror,
            Plane = plane is { } p ? (int)p : null,
            StateCode = stateCode,
            Flag = flag,
            InvitedOn = invitedOn,
            InviteCodeHash = inviteCodeHash,
            Version = NextVersion(),
        };
        Contacts[id] = c;
        return c;
    }

    /// <summary>
    /// Seeds the invite stamp an invite to <paramref name="email"/> writes (the real <see cref="InviteEmailStamp"/>), with
    /// the marker at <paramref name="invitedOn"/> (default: the existing marker, else <see cref="IdentityBindingTestKit.Now"/>,
    /// the test binders' clock) and the tenant the invite named. The row's version moves.
    /// </summary>
    public Contact StampInvite(Guid contactId, string email, Guid? invitedTenantId = null, DateTimeOffset? invitedOn = null)
    {
        lock (_gate)
        {
            var c = Contacts[contactId];
            c.InvitedOn = invitedOn ?? c.InvitedOn ?? IdentityBindingTestKit.Now;
            c.InvitedEmailHash = InviteEmailStamp.Create(email);
            c.InvitedTenantId = invitedTenantId?.ToString("D");
            c.Version = NextVersion();
            return c;
        }
    }

    public SystemUser AddSystemUser(Guid id, Guid? oid, string? email, Guid? primaryContactId = null,
        string? domainName = null, bool disabled = false, int accessMode = 0, Guid? applicationId = null)
    {
        var u = new SystemUser
        {
            Id = id,
            Oid = oid,
            Email = email,
            DomainName = domainName ?? email,
            PrimaryContactId = primaryContactId,
            IsDisabled = disabled,
            AccessMode = accessMode,
            ApplicationId = applicationId,
            Version = NextVersion(),
            FirstName = "First",
            LastName = email?.Split('@')[0] ?? "Last",
        };
        SystemUsers[id] = u;
        return u;
    }

    /// <summary>Seeds a contact-level grant row (active and unexpired by default). Never read by this store.</summary>
    public Grant AddGrant(Guid contactId, int stateCode = 0, DateOnly? expiresOn = null)
    {
        var g = new Grant(contactId, stateCode, expiresOn ?? DateOnly.MaxValue);
        Grants.Add(g);
        return g;
    }

    public IEnumerable<Contact> ContactsBoundTo(Guid oid)
    {
        lock (_gate)
        {
            return Contacts.Values.Where(c => OidEquals(c.Oid, oid)).ToList();
        }
    }

    // ── Reads ──────────────────────────────────────────────────────────────────────────────────────

    public Task<ContactLookup> FindContactsByOidAsync(Guid oid, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("oid");
            AfterRead?.Invoke("oid");
            if (OidLookupStatus != LookupStatus.Read) return Task.FromResult(Failed(OidLookupStatus));
            if (FailOidLookupOnceFor.Remove(oid)) return Task.FromResult(ContactLookup.Failed);
            var rows = Contacts.Values
                .Where(c => !MaskBindingColumn && OidEquals(c.Oid, oid))
                .Take(2).Select(Row).ToArray();
            return Task.FromResult(ContactLookup.Of(rows));
        }
    }

    public Task<ContactLookup> FindContactsByKeyMirrorAsync(Guid oid, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("key-mirror");
            AfterRead?.Invoke("key-mirror");
            var rows = Contacts.Values.Where(c => OidEquals(c.KeyMirror, oid)).Take(2).Select(Row).ToArray();
            return Task.FromResult(ContactLookup.Of(rows));
        }
    }

    public Task<ContactLookup> FindActiveContactsByEmailAsync(string email, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("email");
            AfterRead?.Invoke("email");
            if (EmailLookupStatus != LookupStatus.Read) return Task.FromResult(Failed(EmailLookupStatus));
            var rows = Contacts.Values
                .Where(c => c.StateCode == 0 && string.Equals(c.Email, email, StringComparison.OrdinalIgnoreCase))
                .Take(2).Select(Row).ToArray();
            return Task.FromResult(ContactLookup.Of(rows));
        }
    }

    public Task<ContactLookup> FindInactiveContactsByEmailAsync(string email, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("inactive-email");
            AfterRead?.Invoke("inactive-email");
            if (FailInactiveEmailLookup) return Task.FromResult(Failed(LookupStatus.Failed));
            var rows = Contacts.Values
                .Where(c => c.StateCode == 1 && string.Equals(c.Email, email, StringComparison.OrdinalIgnoreCase))
                // As the production read: removed contacts first (the marker descending), then two rows.
                .OrderByDescending(c => c.RemovedOn.HasValue)
                .Take(2).Select(Row).ToArray();
            return Task.FromResult(ContactLookup.Of(rows));
        }
    }

    public Task<ContactLookup> GetContactAsync(Guid contactId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("contact");
            AfterRead?.Invoke("contact");
            if (FailGetContact) return Task.FromResult(ContactLookup.Failed);
            if (GetContactStatus == LookupStatus.ColumnMissing) return Task.FromResult(ContactLookup.ColumnMissing);
            // r4 task 045 (#2499): the real GetContactAsync selects ContactSelect, which leaves the A9 tenant column out
            // (HomeContactSelect adds it), so the row it answers carries NO tenant. Only this read: the others keep what their
            // real counterparts select. A caller needing the tenant reads it with ReadHomeTenantAsync.
            return Task.FromResult(Contacts.TryGetValue(contactId, out var c)
                ? ContactLookup.Of(Row(c) with { RawExternalTenantId = null })
                : ContactLookup.Of());
        }
    }

    /// <summary>Slice C: the live marker read, as the Dataverse store answers it (<see cref="RemovedMarkerProof"/>).</summary>
    public Task<RemovedMarkerRead> ReadRemovedMarkerAsync(Guid contactId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("removed-marker");
            BeforeRemovedMarkerRead?.Invoke(contactId);
            if (LiveRemovedMarkerOverride is { } live)
                return Task.FromResult(live);
            if (FailGetContact || !Contacts.TryGetValue(contactId, out var c))
                return Task.FromResult(RemovedMarkerRead.Unreadable);
            return Task.FromResult(c.RemovedOn is not null
                ? RemovedMarkerRead.Removed
                : DataverseContactIdentityStore.RemovedMarkerFrom(null, RemovedMarkerProof));
        }
    }

    /// <summary>
    /// Slice C3: when set, the LIVE marker read (<see cref="ReadRemovedMarkerAsync"/>) answers this whatever the rows hold — an
    /// administrator's removal landing between a binding read and the grant core's own live read.
    /// </summary>
    public RemovedMarkerRead? LiveRemovedMarkerOverride { get; set; }

    /// <summary>
    /// Slice C2c: runs at the start of every LIVE marker read (<see cref="ReadRemovedMarkerAsync"/>) with its contact id, so a
    /// test can land an administrator's removal between two of a request's reads.
    /// </summary>
    public Action<Guid>? BeforeRemovedMarkerRead { get; set; }

    /// <summary>Slice C3: a removed-marker write answers this instead of writing.</summary>
    public StoreWriteStatus? RemovedMarkerWriteFailure { get; set; }

    /// <summary>Slice C3: the invite-state and access-permission clear answers this instead of writing.</summary>
    public StoreWriteStatus? AccessStateClearFailure { get; set; }

    /// <summary>
    /// Slice C3: the standing-grant clear answers this instead of writing — <see cref="StoreWriteStatus.Forbidden"/> is how
    /// Dataverse answers an application user that may not update the column.
    /// </summary>
    public StoreWriteStatus? StandingGrantClearFailure { get; set; }

    public Task<StoreWriteResult> WriteRemovedMarkerAsync(Guid contactId, DateTimeOffset? removedOn, CancellationToken ct)
    {
        lock (_gate)
        {
            if (RemovedMarkerWriteFailure is { } failure) return Task.FromResult(new StoreWriteResult(failure, Error: "simulated"));
            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            c.RemovedOn = removedOn;
            c.Version = NextVersion();
            Writes.Add((removedOn is null ? "removed-marker-clear" : "removed-marker", contactId, string.Empty));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    /// <summary>Slice C5: the conditional marker write, honouring the row version as Dataverse does (a mismatch is 412).</summary>
    public Task<StoreWriteResult> WriteRemovedMarkerIfUnchangedAsync(
        Guid contactId, string? etag, DateTimeOffset? removedOn, CancellationToken ct)
    {
        lock (_gate)
        {
            if (RemovedMarkerWriteFailure is { } failure) return Task.FromResult(new StoreWriteResult(failure, Error: "simulated"));
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is null)
            {
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.Failed, Error: "no row version for the removed marker"));
            }

            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            if (!VersionMatches(etag, c.Version)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.PreconditionFailed));
            c.RemovedOn = removedOn;
            c.Version = NextVersion();
            Writes.Add((removedOn is null ? "removed-marker-clear" : "removed-marker", contactId, string.Empty));
            AfterConditionalRemovedMarkerWrite?.Invoke(contactId);
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    /// <summary>
    /// Runs once a conditional marker write (<see cref="WriteRemovedMarkerIfUnchangedAsync"/>) has been applied, so a test can
    /// end the call with an exception after Dataverse committed the write (a request cancelled while the write was in flight).
    /// </summary>
    public Action<Guid>? AfterConditionalRemovedMarkerWrite { get; set; }

    public Task<StoreWriteResult> ClearRemovedPersonAccessStateAsync(Guid contactId, CancellationToken ct)
    {
        lock (_gate)
        {
            if (AccessStateClearFailure is { } failure) return Task.FromResult(new StoreWriteResult(failure, Error: "simulated"));
            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));

            // The PRODUCTION payload, column by column, so a column added to (or dropped from) it changes this double too.
            foreach (var column in DataverseContactIdentityStore.RemovedPersonAccessStatePayload().Keys)
            {
                switch (column)
                {
                    case ContactBindingDecision.ExternalInvitedOnColumn: c.InvitedOn = null; break;
                    case ContactBindingDecision.ExternalInviteCodeHashColumn: c.InviteCodeHash = null; break;
                    case ContactBindingDecision.ExternalInvitedEmailHashColumn: c.InvitedEmailHash = null; break;
                    case ContactBindingDecision.ExternalInvitedTenantIdColumn: c.InvitedTenantId = null; break;
                    case "sprk_accesspermissiongrant": c.AccessPermissionGrant = null; break;
                    case "sprk_standinggrant": c.StandingGrant = null; break;
                    case ContactBindingDecision.ExternalObjectIdColumn: c.Oid = null; break;
                    case ContactBindingDecision.IdentityPlaneColumn: c.Plane = null; break;
                    case "sprk_externalobjectidkey": c.KeyMirror = null; break;
                    case ContactBindingDecision.ExternalAccessRemovedOnColumn: c.RemovedOn = null; break;
                    case "statecode": c.StateCode = 0; break;
                    default: throw new InvalidOperationException($"The in-memory store does not model the column {column}.");
                }
            }

            c.Version = NextVersion();
            Writes.Add(("removed-person-access-state-clear", contactId, string.Empty));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    public Task<StoreWriteResult> ClearStandingGrantAsync(Guid contactId, CancellationToken ct)
    {
        lock (_gate)
        {
            if (StandingGrantClearFailure is { } failure) return Task.FromResult(new StoreWriteResult(failure, Error: "simulated"));
            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            c.StandingGrant = null;
            c.Version = NextVersion();
            Writes.Add(("standing-grant-clear", contactId, string.Empty));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    public Task<ReferenceLookup> FindSystemUsersLinkingAsync(IReadOnlyCollection<Guid> contactIds, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("references");
            AfterRead?.Invoke("references");
            if (FailReferences) return Task.FromResult(ReferenceLookup.Failed);
            var refs = SystemUsers.Values
                .Where(u => u.PrimaryContactId is { } p && contactIds.Contains(p))
                .Select(u => new SystemUserReference(u.Id, u.Oid, u.PrimaryContactId!.Value))
                .ToArray();
            return Task.FromResult(ReferenceLookup.Of(refs));
        }
    }

    public Task<SystemUserLookup> GetSystemUserAsync(Guid systemUserId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("systemuser");
            AfterRead?.Invoke("systemuser");
            return Task.FromResult(SystemUsers.TryGetValue(systemUserId, out var u)
                ? new SystemUserLookup(LookupStatus.Read, UserRow(u))
                : SystemUserLookup.Failed);
        }
    }

    public Task<BindingReadability> ProbeBindingReadabilityAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("probe");
            AfterRead?.Invoke("probe");
            if (FailProbe) return Task.FromResult(BindingReadability.Failed);
            var marked = Contacts.Values.Where(c => !MaskIdentityColumns && c.Plane is not null).Take(50).Select(Row).ToArray();
            return Task.FromResult(DataverseContactIdentityStore.ClassifyProbe(ContactLookup.Of(marked), IdentityColumnsProof));
        }
    }

    /// <summary>
    /// A9 (r3 task 046). Deliberately a SUPERSET of what the Dataverse filter returns: every systemuser whose secured home
    /// object id OR whose mirror carries <paramref name="homeObjectId"/>, in any directory. The tenant and the secured-only
    /// conditions are then the production decision's (<see cref="ContactBindingDecision.DecideHomeLink"/>), so a resolver
    /// test exercises them; the Dataverse filter itself is pinned by <c>DataverseContactIdentityStoreTests</c>.
    /// </summary>
    public Task<HomeLinkLookup> FindHomeLinkedSystemUsersAsync(Guid homeTenantId, Guid homeObjectId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("home-link");
            AfterRead?.Invoke("home-link");
            if (HomeLinkLookupStatus != LookupStatus.Read)
            {
                return Task.FromResult(HomeLinkLookupStatus == LookupStatus.ColumnMissing
                    ? HomeLinkLookup.ColumnMissing
                    : HomeLinkLookup.Failed);
            }

            var rows = SystemUsers.Values
                .Where(u => OidEquals(u.HomeObjectId, homeObjectId) || OidEquals(u.HomeObjectIdKey, homeObjectId))
                .OrderBy(u => u.IsDisabled) // mirrors the production `$orderby=isdisabled asc` (enabled rows first)
                .Take(2)
                .Select(u => new HomeLinkRow(u.Id, u.IsDisabled, u.HomeTenantId, u.HomeObjectId))
                .ToArray();
            return Task.FromResult(HomeLinkLookup.Of(rows));
        }
    }

    /// <summary>
    /// A9 (r3 task 048): systemusers by their Spaarke-tenant object id, any state, enabled first, two rows — as the
    /// Dataverse filter (<c>DataverseContactIdentityStore.BuildGuestSystemUserLookupPath</c>). Each row carries the SECURED
    /// pair and its row version.
    /// </summary>
    public Task<HomeLinkLookup> FindSystemUsersByGuestObjectIdAsync(Guid guestObjectId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("guest-systemuser");
            AfterRead?.Invoke("guest-systemuser");
            if (GuestSystemUserLookupStatus != LookupStatus.Read)
            {
                return Task.FromResult(GuestSystemUserLookupStatus == LookupStatus.ColumnMissing
                    ? HomeLinkLookup.ColumnMissing
                    : HomeLinkLookup.Failed);
            }

            var rows = SystemUsers.Values
                .Where(u => u.Oid == guestObjectId)
                .OrderBy(u => u.IsDisabled)
                .Take(2)
                .Select(u => new HomeLinkRow(u.Id, u.IsDisabled, u.HomeTenantId, u.HomeObjectId, $"W/\"{u.Version}\""))
                .ToArray();
            return Task.FromResult(HomeLinkLookup.Of(rows));
        }
    }

    /// <summary>
    /// A9 (r3 task 048): the link write — the secured pair and both key mirrors in one write, conditional on the version.
    /// The mirrors' alternate key (task 044) counts rows of every state: another systemuser holding the pair there makes the
    /// platform refuse the write with the duplicate-key fault.
    /// </summary>
    public Task<StoreWriteResult> WriteHomeLinkAsync(
        Guid systemUserId, string? etag, Guid homeTenantId, Guid homeObjectId, CancellationToken ct)
    {
        lock (_gate)
        {
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is null)
            {
                Writes.Add(("refused-unversioned-home-link", systemUserId, string.Empty));
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.Failed, Error: "no row version for the home link"));
            }

            if (!SystemUsers.TryGetValue(systemUserId, out var u)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            var hook = BeforeHomeLinkWrite;
            BeforeHomeLinkWrite = null; // one-shot
            hook?.Invoke(u);
            if (!VersionMatches(etag, u.Version)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.PreconditionFailed));
            if (HomeLinkWriteFailure is { } failure) return Task.FromResult(new StoreWriteResult(failure, Error: "injected"));

            var tenant = homeTenantId.ToString("D");
            var oid = homeObjectId.ToString("D");
            if (SystemUsers.Values.Any(o => o.Id != systemUserId
                                            && string.Equals(o.HomeTenantIdKey, tenant, StringComparison.OrdinalIgnoreCase)
                                            && string.Equals(o.HomeObjectIdKey, oid, StringComparison.OrdinalIgnoreCase)))
            {
                Writes.Add(("refused-duplicate-key-home-link", systemUserId, oid));
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.KeyConflict, Error: "0x80060892 duplicate key"));
            }

            u.HomeTenantId = u.HomeTenantIdKey = tenant;
            u.HomeObjectId = u.HomeObjectIdKey = oid;
            u.Version = NextVersion();
            Writes.Add(("home-link", systemUserId, $"{tenant}|{oid}"));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    /// <summary>
    /// A9 (r3 task 046). Deliberately a SUPERSET of what the Dataverse filter returns: every contact BOUND to
    /// <paramref name="homeObjectId"/>, on any plane, in any directory, any state. The plane and tenant conditions are then
    /// the production decision's (<see cref="ContactBindingDecision.DecideHomeContact"/>), so a resolver test exercises them;
    /// the Dataverse filter itself is pinned by <c>DataverseContactIdentityStoreTests</c>.
    /// </summary>
    public Task<ContactLookup> FindHomeContactsAsync(Guid homeTenantId, Guid homeObjectId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("home-contact");
            AfterRead?.Invoke("home-contact");
            if (HomeContactLookupStatus != LookupStatus.Read) return Task.FromResult(Failed(HomeContactLookupStatus));
            var rows = Contacts.Values
                .Where(c => !MaskBindingColumn && OidEquals(c.Oid, homeObjectId))
                .Take(2).Select(Row).ToArray();
            return Task.FromResult(ContactLookup.Of(rows));
        }
    }

    /// <summary>
    /// r3 task 079: the contact's stored home directory, by id, as the Dataverse store answers it: the stored value through the
    /// production parse rule (<see cref="HomeTenantLookup.FromStored"/>), null while <see cref="MaskHomeColumns"/> (a masked
    /// column reads null), and no tenant for a contact that is not there. <see cref="HomeTenantReadStatus"/> and
    /// <see cref="ThrowOnHomeTenantRead"/> inject a fault.
    /// </summary>
    public Task<HomeTenantLookup> ReadHomeTenantAsync(Guid contactId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("home-tenant");
            AfterRead?.Invoke("home-tenant");
            if (ThrowOnHomeTenantRead) throw new HttpRequestException("injected home-tenant-read fault");
            if (HomeTenantReadStatus != LookupStatus.Read)
            {
                return Task.FromResult(HomeTenantReadStatus == LookupStatus.ColumnMissing
                    ? HomeTenantLookup.ColumnMissing
                    : HomeTenantLookup.Failed);
            }

            return Task.FromResult(HomeTenantLookup.FromStored(
                !MaskHomeColumns && Contacts.TryGetValue(contactId, out var c) ? c.ExternalTenantId : null));
        }
    }

    /// <summary>
    /// A9 (r3 task 047). Deliberately a SUPERSET of the Dataverse filter: every systemuser, of ANY state, whose
    /// internalemailaddress or domainname equals the email (case-insensitive). The enabled-only and either-field rules are
    /// then the production decision's (<see cref="ContactBindingDecision.DecideLicensedUserEmail"/>).
    /// </summary>
    public Task<SystemUserEmailLookup> FindEnabledSystemUsersByEmailAsync(string email, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("licensed-email");
            AfterRead?.Invoke("licensed-email");
            if (FailLicensedUserLookup) return Task.FromResult(SystemUserEmailLookup.Failed);
            var rows = SystemUsers.Values
                .Where(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(u.DomainName, email, StringComparison.OrdinalIgnoreCase))
                .Select(u => new SystemUserEmailRow(u.Id, u.IsDisabled, u.Email, u.DomainName))
                .ToArray();
            return Task.FromResult(SystemUserEmailLookup.Of(rows));
        }
    }

    public Task<BusinessUnitLookup> FindBusinessUnitsByNameAsync(string name, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("business-unit");
            AfterRead?.Invoke("business-unit");
            if (FailBusinessUnitLookup) return Task.FromResult(BusinessUnitLookup.Failed);
            var ids = BusinessUnitsByName.TryGetValue(name, out var found) ? found.Take(2).ToArray() : Array.Empty<Guid>();
            return Task.FromResult(new BusinessUnitLookup(LookupStatus.Read, ids));
        }
    }

    public Task<OwnerTeamLookup> FindDefaultOwnerTeamsAsync(Guid businessUnitId, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("owner-team");
            AfterRead?.Invoke("owner-team");
            if (FailTeamLookup) return Task.FromResult(OwnerTeamLookup.Failed);
            var ids = DefaultTeams.TryGetValue(businessUnitId, out var teams) ? teams.Take(2).ToArray() : Array.Empty<Guid>();
            return Task.FromResult(new OwnerTeamLookup(LookupStatus.Read, ids));
        }
    }

    public Task<BindingReadability> ProbeHomeReadabilityAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("home-probe");
            AfterRead?.Invoke("home-probe");
            if (HomeProbeColumnMissing) return Task.FromResult(BindingReadability.ColumnMissing);
            if (FailHomeProbe) return Task.FromResult(BindingReadability.Failed);
            var contacts = Contacts.Values
                .Where(c => c.Plane == ContactBindingDecision.WorkforceHomePlaneValue).Take(50).Select(Row).ToArray();
            var links = SystemUsers.Values
                .Where(u => u.HomeObjectIdKey is not null).Take(50)
                .Select(u => new HomeLinkRow(u.Id, u.IsDisabled,
                    MaskHomeColumns ? null : u.HomeTenantId, MaskHomeColumns ? null : u.HomeObjectId))
                .ToArray();
            return Task.FromResult(DataverseContactIdentityStore.ClassifyHomeProbe(ContactLookup.Of(contacts), HomeLinkLookup.Of(links)));
        }
    }

    /// <summary>
    /// A9 (r3 task 047): the home bind — the plain bind on plane WorkforceHome plus the home directory, one write. UAC
    /// review F1: it also clears the invite-code hash in that write (as the real store's first attempt does). Where the hash
    /// column is not provisioned the real store retries once without it, so here the bind simply leaves the (absent) hash.
    /// </summary>
    public Task<StoreWriteResult> BindHomeOidAsync(Guid contactId, string? etag, Guid homeTenantId, Guid oid, CancellationToken ct)
        => Task.FromResult(Bind(contactId, etag, oid, IdentityPlaneMarker.WorkforceHome,
            consumeInvite: !(InviteCodeHashColumnMissing || InviteMarkerStatus == LookupStatus.ColumnMissing), homeTenantId));

    public Task<BindIntentLookup> FindBindIntentAsync(Guid contactId, CancellationToken ct)
    {
        lock (_gate)
        {
            // ONE read (task 185): the marker and its code hash, selected together. No grant is read.
            Reads.Add("intent");
            AfterRead?.Invoke("intent");
            if (ThrowOnIntentRead) throw new HttpRequestException(IntentReadFaultMessage ?? "injected intent-read fault");
            var status = InviteCodeHashColumnMissing ? LookupStatus.ColumnMissing : InviteMarkerStatus;
            var row = status == LookupStatus.Read && Contacts.TryGetValue(contactId, out var c) ? c : null;
            var emailHash = MaskInviteStampColumns ? null : row?.InvitedEmailHash;
            return Task.FromResult(new BindIntentLookup(contactId, status, row?.InvitedOn)
            {
                InviteCodeHash = row?.InviteCodeHash,
                InvitedEmailHash = emailHash,
                RawInvitedTenantId = MaskInviteStampColumns ? null : row?.InvitedTenantId,
                CurrentEmail = row?.Email,
                ETag = row is null ? null : $"W/\"{row.Version}\"",
                StampColumnsUnproven = row is not null && string.IsNullOrWhiteSpace(emailHash)
                                       && InviteStampColumnsProof != ColumnReadProofOutcome.Proven,
            });
        }
    }

    // ── Writes ─────────────────────────────────────────────────────────────────────────────────────

    public Task<StoreWriteResult> MarkInvitedAsync(
        Guid contactId, string? etag, DateTimeOffset invitedOn, string? inviteCodeHash, InviteStamp stamp, CancellationToken ct)
    {
        lock (_gate)
        {
            // The real payload builder's argument checks (a blank hash or an empty tenant never reaches the platform).
            _ = DataverseContactIdentityStore.InviteMarkerPayload(invitedOn, inviteCodeHash, stamp);
            if (MarkerWriteFailure is { } failure) return Task.FromResult(new StoreWriteResult(failure, Error: MarkerWriteError ?? "injected"));
            if (InviteMarkerStatus == LookupStatus.ColumnMissing)
            {
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.ColumnMissing, Error: "The property 'sprk_externalinvitedon' does not exist on type 'Microsoft.Dynamics.CRM.contact'."));
            }

            if (InviteCodeHashColumnMissing)
            {
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.ColumnMissing, Error: "The property 'sprk_externalinvitecodehash' does not exist on type 'Microsoft.Dynamics.CRM.contact'."));
            }

            // Mirrors DataverseContactIdentityStore (#2005): no row version, no write — never If-Match: *.
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is null)
            {
                Writes.Add(("refused-unversioned-invite-marker", contactId, string.Empty));
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.Failed, Error: "no row version for the invite mark"));
            }

            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            if (!VersionMatches(etag, c.Version))
            {
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.PreconditionFailed));
            }

            // ONE write: the marker, the new code's hash and the invite stamp together (a re-invite replaces all four).
            c.InvitedOn = invitedOn;
            c.InviteCodeHash = inviteCodeHash;
            c.InvitedEmailHash = stamp.InvitedEmailHash;
            c.InvitedTenantId = stamp.InvitedTenantId?.ToString("D");
            InviteStampWrites.Add(stamp);
            c.Version = NextVersion();
            Writes.Add(("invite-marker", contactId, invitedOn.UtcDateTime.ToString("O") + "|code-hash"));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    /// <summary>Slice C2b: when set, every invite retract (<see cref="ClearPendingInviteAsync"/>) answers this.</summary>
    public StoreWriteStatus? PendingInviteClearFailure { get; set; }

    /// <summary>Slice C2b: runs inside <see cref="ClearPendingInviteAsync"/> before its version check (a concurrent writer).</summary>
    public Action<Contact>? BeforePendingInviteClear { get; set; }

    public Task<StoreWriteResult> ClearPendingInviteAsync(Guid contactId, string? etag, CancellationToken ct)
    {
        lock (_gate)
        {
            if (PendingInviteClearFailure is { } failure) return Task.FromResult(new StoreWriteResult(failure, Error: "injected"));
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is null)
            {
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.Failed, Error: "no row version for the invite retract"));
            }

            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            BeforePendingInviteClear?.Invoke(c);
            if (!VersionMatches(etag, c.Version)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.PreconditionFailed));

            // The PRODUCTION payload, column by column.
            foreach (var column in DataverseContactIdentityStore.PendingInviteClearPayload().Keys)
            {
                switch (column)
                {
                    case ContactBindingDecision.ExternalInvitedOnColumn: c.InvitedOn = null; break;
                    case ContactBindingDecision.ExternalInviteCodeHashColumn: c.InviteCodeHash = null; break;
                    case ContactBindingDecision.ExternalInvitedEmailHashColumn: c.InvitedEmailHash = null; break;
                    case ContactBindingDecision.ExternalInvitedTenantIdColumn: c.InvitedTenantId = null; break;
                    default: throw new InvalidOperationException($"The in-memory store does not model the column {column}.");
                }
            }

            c.Version = NextVersion();
            Writes.Add(("invite-retract", contactId, string.Empty));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    public Task<StoreWriteResult> BindOidAsync(Guid contactId, string? etag, Guid oid, IdentityPlaneMarker plane, CancellationToken ct)
        => Task.FromResult(Bind(contactId, etag, oid, plane, consumeInvite: false));

    /// <summary>
    /// Task 185: the plain bind PLUS the invite-code hash cleared, in the ONE conditional write (recorded as one "bind" whose
    /// detail ends <c>|invite-code-hash=null</c>). Same rules as <see cref="BindOidAsync"/>: no row version, no write. #2005:
    /// where the hash column is not provisioned it is the plain bind (the real store's fallback).
    /// </summary>
    public Task<StoreWriteResult> BindOidAndConsumeInviteAsync(
        Guid contactId, string? etag, Guid oid, IdentityPlaneMarker plane, CancellationToken ct)
        => Task.FromResult(Bind(contactId, etag, oid, plane, consumeInvite: true));

    private StoreWriteResult Bind(Guid contactId, string? etag, Guid oid, IdentityPlaneMarker plane, bool consumeInvite,
        Guid? homeTenantId = null)
    {
        lock (_gate)
        {
            if (FailBind) return new StoreWriteResult(StoreWriteStatus.Failed, Error: "injected");
            if (BindStatusOverride is { } overridden) return new StoreWriteResult(overridden, Error: "injected");

            // The consuming bind names the hash column: where it is not provisioned the platform refuses the whole PATCH, and
            // DataverseContactIdentityStore re-sends the plain bind under the same version (#2005) — modelled as the plain bind.
            if (consumeInvite && (InviteCodeHashColumnMissing || InviteMarkerStatus == LookupStatus.ColumnMissing))
            {
                consumeInvite = false;
            }
            // Mirrors DataverseContactIdentityStore: no row version, no write (never an unconditional bind).
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is null)
            {
                Writes.Add(("refused-unversioned-bind", contactId, string.Empty));
                return new StoreWriteResult(StoreWriteStatus.Failed, Error: "no row version for the bind");
            }

            if (!Contacts.TryGetValue(contactId, out var c)) return new StoreWriteResult(StoreWriteStatus.NotFound);
            var hook = BeforeBind;
            BeforeBind = null; // one-shot
            hook?.Invoke(c);
            if (!VersionMatches(etag, c.Version))
            {
                BindPreconditionFailures++;
                return new StoreWriteResult(StoreWriteStatus.PreconditionFailed);
            }

            // The unique index is on the MIRROR (B2), and it counts rows of every state: another contact holding the
            // oid there makes the platform refuse the whole write with the duplicate-key fault.
            if (KeyDefined && Contacts.Values.Any(o => o.Id != contactId && OidEquals(o.KeyMirror, oid)))
            {
                Writes.Add(("refused-duplicate-key-bind", contactId, oid.ToString("D")));
                return new StoreWriteResult(StoreWriteStatus.KeyConflict, Error: "0x80060892 duplicate key");
            }

            c.Oid = oid.ToString("D");
            c.KeyMirror = oid.ToString("D");
            c.Plane = (int)plane;
            if (consumeInvite)
            {
                // The consuming bind clears the code hash AND the invite stamp in the same write.
                c.InviteCodeHash = null;
                c.InvitedEmailHash = null;
                c.InvitedTenantId = null;
            }

            if (homeTenantId is { } tenant)
            {
                c.ExternalTenantId = tenant.ToString("D");
            }

            c.Version = NextVersion();
            var detail = homeTenantId is { } t ? $"{c.Oid}|{plane}|tenant={t:D}" : $"{c.Oid}|{plane}";
            Writes.Add(("bind", contactId, consumeInvite ? $"{detail}|invite-code-hash=null" : detail));
            return StoreWriteResult.Written;
        }
    }

    private static StoreWriteResult DuplicateMirrorKey()
        => new(StoreWriteStatus.KeyConflict, Error: "0x80060892 Entity Key External Object ID (unique) violated");

    public async Task<StoreWriteResult> CreateContactForOidAsync(Guid oid, IdentityPlaneMarker plane, NewContactDetails details, CancellationToken ct)
    {
        // The production payload's own argument checks (a WorkforceHome create needs tenant + owner; the Workforce plane may
        // carry an owner (ISS-005); no other plane may carry either).
        var payload = DataverseContactIdentityStore.CreatePayload(oid, plane, details);

        lock (_gate)
        {
            CreatePayloads.Add(payload);
            if (FailCreate) return new StoreWriteResult(StoreWriteStatus.Failed, Error: "injected");
            if (CreateStatusOverride is { } overridden) return new StoreWriteResult(overridden, Error: "injected");
            if (!KeyDefined) return new StoreWriteResult(StoreWriteStatus.KeyMissing);
            if (Contacts.Values.Any(c => OidEquals(c.KeyMirror, oid))) return DuplicateMirrorKey();
        }

        if (BeforeCreate is not null)
        {
            await BeforeCreate(oid).ConfigureAwait(false);
        }

        lock (_gate)
        {
            // The unique index on the MIRROR decides, atomically, at insert time — exactly one contact per oid. The
            // POST carries the binding and the mirror in one body: both land together, or the key refuses the row
            // with the platform's duplicate fault (412 0x80060892, verified live 2026-10-02).
            if (Contacts.Values.Any(c => OidEquals(c.KeyMirror, oid))) return DuplicateMirrorKey();
            var id = Guid.NewGuid();
            Contacts[id] = new Contact
            {
                Id = id,
                Oid = oid.ToString("D"),
                KeyMirror = oid.ToString("D"),
                Plane = (int)plane,
                Email = details.Email,
                FirstName = details.FirstName,
                LastName = details.LastName,
                StateCode = 0,
                Version = NextVersion(),
                ExternalTenantId = details.ExternalTenantId?.ToString("D"),
                Department = details.Department,
                OwnerTeamId = details.OwningTeamId,
            };
            Writes.Add(("create", id, $"{oid:D}|{plane}|{details.Email}|{details.LastName}"));
            return new StoreWriteResult(StoreWriteStatus.Written, id);
        }
    }

    public Task<StoreWriteResult> SetPrimaryContactAsync(Guid systemUserId, string? etag, Guid contactId, CancellationToken ct)
    {
        lock (_gate)
        {
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is null)
            {
                Writes.Add(("refused-unversioned-link", systemUserId, string.Empty));
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.Failed, Error: "no row version for the link"));
            }

            if (!SystemUsers.TryGetValue(systemUserId, out var u)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            if (!VersionMatches(etag, u.Version)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.PreconditionFailed));
            u.PrimaryContactId = contactId;
            u.Version = NextVersion();
            Writes.Add(("link", systemUserId, contactId.ToString("D")));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    public Task<StoreWriteResult> WriteCollisionFlagAsync(Guid contactId, CollisionFlag flag, string? etag, CancellationToken ct)
    {
        lock (_gate)
        {
            if (FailFlagWrites) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.Failed, Error: FlagWriteError ?? "injected"));
            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            RunBeforeFlagWrite(c);
            // Mirrors DataverseContactIdentityStore: conditional on the version when there is one, "*" otherwise.
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is not null && !VersionMatches(etag, c.Version))
            {
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.PreconditionFailed));
            }

            c.Flag = flag;
            c.Version = NextVersion();
            Writes.Add(("flag", contactId, $"{flag.Reason}|{flag.CollidingOid:D}|{flag.CollidingPlane}|parties={flag.Parties.Count}"));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    public Task<StoreWriteResult> ClearCollisionFlagAsync(Guid contactId, string? etag, CancellationToken ct)
    {
        lock (_gate)
        {
            // Mirrors DataverseContactIdentityStore: no row version, no clear (clearing is the fail-open direction).
            if (DataverseContactIdentityStore.RowVersionPrecondition(etag) is null)
            {
                Writes.Add(("refused-unversioned-clear", contactId, string.Empty));
                return Task.FromResult(new StoreWriteResult(StoreWriteStatus.Failed, Error: "no row version for the clear"));
            }

            if (!Contacts.TryGetValue(contactId, out var c)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.NotFound));
            RunBeforeFlagWrite(c);
            if (!VersionMatches(etag, c.Version)) return Task.FromResult(new StoreWriteResult(StoreWriteStatus.PreconditionFailed));
            c.Flag = null;
            c.Version = NextVersion();
            Writes.Add(("clear", contactId, string.Empty));
            return Task.FromResult(StoreWriteResult.Written);
        }
    }

    private void RunBeforeFlagWrite(Contact c) => BeforeFlagWrite?.Invoke(c);

    // ── Scans ──────────────────────────────────────────────────────────────────────────────────────

    public Task<StorePage<SystemUserIdentityRow>> ScanInteractiveSystemUsersAsync(string? continuation, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("scan-users");
            AfterRead?.Invoke("scan-users");
            if (FailSystemUserScan)
            {
                return Task.FromResult(new StorePage<SystemUserIdentityRow>(LookupStatus.Failed, Array.Empty<SystemUserIdentityRow>(), null, "injected"));
            }

            var all = SystemUsers.Values
                .Where(u => !u.IsDisabled && u.ApplicationId is null && u.AccessMode is 0 or 1 or 2)
                .OrderBy(u => u.Id).ToList();
            return Task.FromResult(Page(all, continuation, UserRow));
        }
    }

    public Task<StorePage<ContactBindingRow>> ScanFlaggedContactsAsync(string? continuation, CancellationToken ct)
    {
        lock (_gate)
        {
            Reads.Add("scan-flags");
            AfterRead?.Invoke("scan-flags");
            var all = Contacts.Values.Where(c => c.Flag is not null).OrderBy(c => c.Id).ToList();
            return Task.FromResult(Page(all, continuation,
                c => ScanFlaggedWithoutETags ? Row(c) with { ETag = null } : Row(c)));
        }
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────

    private StorePage<TOut> Page<TIn, TOut>(List<TIn> all, string? continuation, Func<TIn, TOut> map)
    {
        var skip = continuation is null ? 0 : int.Parse(continuation, System.Globalization.CultureInfo.InvariantCulture);
        var page = all.Skip(skip).Take(ScanPageSize).Select(map).ToList();
        var next = skip + ScanPageSize < all.Count ? (skip + ScanPageSize).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return new StorePage<TOut>(LookupStatus.Read, page, next);
    }

    private ContactBindingRow Row(Contact c)
    {
        var row = new ContactBindingRow(c.Id, MaskStateCode ? null : c.StateCode, MaskBindingColumn ? null : c.Oid,
            MaskIdentityColumns ? null : c.Plane, $"W/\"{c.Version}\"", c.Email,
            MaskIdentityColumns || MaskCollisionColumns ? null : c.Flag,
            c.KeyMirror, MaskHomeColumns ? null : c.ExternalTenantId)
        { RemovedOn = c.RemovedOn };
        return DataverseContactIdentityStore.WithRemovedMarkerProof(
            DataverseContactIdentityStore.WithIdentityColumnsProof(
                ContactLookup.Of(row), BindingColumnsProof, CollisionColumnsProof),
            RemovedMarkerProof).Rows[0];
    }

    private SystemUserIdentityRow UserRow(SystemUser u)
        => new(u.Id, u.Oid, u.Email, u.DomainName, u.PrimaryContactId, $"W/\"{u.Version}\"",
            u.PrimaryContactId is { } p && Contacts.TryGetValue(p, out var linked) ? Row(linked) : null,
            u.FirstName, u.LastName);

    private static ContactLookup Failed(LookupStatus status)
        => status == LookupStatus.ColumnMissing ? ContactLookup.ColumnMissing : ContactLookup.Failed;

    private static bool VersionMatches(string? etag, int version)
        => etag == $"W/\"{version}\"";

    private static bool OidEquals(string? stored, Guid oid)
        => stored is not null && Guid.TryParse(stored, out var g) && g == oid;

    private int NextVersion() => Interlocked.Increment(ref _version);
}
