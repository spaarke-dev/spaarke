// R3 Part 1 — User-Record Membership Resolution (config binding skeleton)
// Task 012 (2026-06-21): Options class + binding only. Full discovery logic
// arrives in task 030 (MembershipFieldDiscoveryService). Defaults are
// intentionally empty/conservative so production deployments which never opt
// in to the discovery service can still resolve IOptions<MembershipOptions>
// without error. Operators populate values via the "Membership" appsettings
// section. Reference: projects/spaarke-platform-foundations-r3/design.md
// Part 1 § Configuration shape; ADR-034 (forthcoming).

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sprk.Bff.Api.Services.Ai.Membership;

/// <summary>
/// Configuration for user-record membership resolution (R3 Part 1).
/// Drives <c>MembershipFieldDiscoveryService</c> + <c>MembershipResolverService</c>
/// (both arrive in later P4 tasks). Binds from the <c>"Membership"</c>
/// appsettings section via the Options pattern (ADR-010).
/// </summary>
public sealed class MembershipOptions
{
    /// <summary>
    /// Configuration section name used by <c>IConfiguration.GetSection(...)</c>.
    /// </summary>
    public const string SectionName = "Membership";

    /// <summary>
    /// Identity tables (lookup targets) that count as "person/group" identities
    /// during membership discovery. Lookups pointing to other tables are
    /// ignored by the discovery service. Defaults to an empty list at the
    /// property level — the canonical defaults are seeded by
    /// <see cref="MembershipOptionsDefaults"/> via
    /// <c>IPostConfigureOptions&lt;MembershipOptions&gt;</c> ONLY when the
    /// bound list is empty, so operator-provided configuration overrides
    /// cleanly (IConfiguration.Bind APPENDS to List&lt;T&gt; properties — a
    /// property-level default would double-up the canonical entries when the
    /// operator binds the same names).
    /// </summary>
    public List<IdentityTableConfig> IncludedIdentityTables { get; set; } = new();

    /// <summary>
    /// Logical names of lookup fields that are always excluded from membership
    /// resolution regardless of entity. Typical entries: <c>createdby</c>,
    /// <c>modifiedby</c>, <c>createdonbehalfby</c>, <c>modifiedonbehalfby</c>.
    /// The ADR-034 mandatory exclusions
    /// (<see cref="MembershipOptionsDefaults.MandatoryFieldExclusions"/>) are ALWAYS
    /// unioned into this list by <see cref="MembershipOptionsDefaults"/>, whatever
    /// the operator binds: configured entries ADD exclusions, they never replace the
    /// mandatory ones (GitHub #2152).
    /// </summary>
    public List<string> GlobalFieldExclusions { get; set; } = new();

    /// <summary>
    /// Strategy used to derive role names from lookup field logical names.
    /// Current supported value: <c>"CamelCase"</c>
    /// (e.g., <c>sprk_AssignedAttorney1</c> → <c>assignedAttorney</c>).
    /// Additional strategies may be added in later tasks (per design.md Part 1).
    /// </summary>
    public string RoleNameStrategy { get; set; } = "CamelCase";

    /// <summary>
    /// TTL for the entity-metadata discovery cache (per entity type) in minutes.
    /// Discovery results are cached to avoid repeated Dataverse
    /// <c>EntityDefinitions</c> calls. Default: 60 minutes.
    /// </summary>
    public int MetadataCacheTtlMinutes { get; set; } = 60;

    /// <summary>
    /// Per-entity overrides applied AFTER auto-discovery. Keyed by the entity's
    /// logical name (e.g., <c>sprk_matter</c>). Use to exclude specific fields,
    /// force-include normally-excluded fields, or override role names for
    /// disambiguation (e.g., <c>sprk_assignedlawfirm1</c> +
    /// <c>sprk_assignedlawfirm2</c> → <c>"assignedLawFirm"</c>).
    /// </summary>
    public Dictionary<string, EntityOverride> EntityOverrides { get; set; } = new();

    /// <summary>
    /// Configuration for resolving the user → <c>sprk_organization</c> mapping
    /// per <see cref="IOrganizationMembershipResolver"/> (task 032). When
    /// <see cref="OrganizationLookupOptions.UserLookupField"/> is empty the
    /// resolver returns an empty list (fail-soft) — meaning a user simply has
    /// no organizational affiliations. See
    /// <c>notes/sprk-organization-mapping-decision.md</c> for the mechanism
    /// decision (Option b — configurable Lookup field on sprk_organization
    /// pointing to systemuser).
    /// </summary>
    public OrganizationLookupOptions OrganizationLookup { get; set; } = new();

    /// <summary>
    /// Explicit access-conferring column registry (ADR-034 Amendment A1 / spec FR-24, superseding the
    /// retired <c>sprk_assigned*</c> naming-convention allow-list — unified-access-control-r2 task 041).
    /// Defines EXACTLY which discovered <c>contact</c>- or <c>sprk_organization</c>-target lookups are
    /// <b>access-conferring</b> for BOTH membership entry points:
    /// <c>MembershipResolverService.ResolveByContactAsync</c> (always) and <c>ResolveAsync</c> (only
    /// when <see cref="MembershipResolveOptions.AccessConferringOnly"/> is requested). Conferral is
    /// registry membership ONLY — the naming-convention prefix check is deleted, not layered under this.
    /// Adding a conferring column is now a reviewed registry edit; renaming a column (or a maker naming
    /// a new column to merely LOOK like an assignment field) has zero effect on access, because only an
    /// explicit entry does. An entity absent from the registry (or with an empty list) confers NOTHING
    /// via the derived-member term — fail-closed by construction (spec NFR-01).
    /// <para>
    /// Seeded with the migration default (today's effective conferring set, enumerated against live
    /// Dataverse metadata) by <see cref="MembershipOptionsDefaults"/> ONLY when the operator-bound
    /// configuration leaves <see cref="AccessConferringRegistry.Entities"/> empty — same reasoning as
    /// <see cref="IncludedIdentityTables"/> (IConfiguration.Bind APPENDS to List-typed values, so a
    /// property-level default would double up an operator's own entries).
    /// </para>
    /// </summary>
    public AccessConferringRegistry AccessConferringRoles { get; set; } = new();
}

/// <summary>
/// The explicit access-conferring column registry (ADR-034 Amendment A1 / spec FR-24). Replaces the
/// retired naming-convention allow-list (<c>ConventionPrefix</c> + <c>ExcludedFields</c> — DELETED, not
/// layered under the registry). Keyed by entity logical name (case-insensitive) → the list of
/// access-conferring columns for that entity. A column confers access via
/// <see cref="MembershipResolverService"/>'s registry filter if AND ONLY IF it appears here for the
/// entity being resolved, with its declared <see cref="AccessConferringColumn.IdentityType"/> matching
/// what live metadata discovery resolves for that field. An entity with NO entry (or an empty list)
/// confers nothing — fail-closed (spec NFR-01).
/// </summary>
public sealed class AccessConferringRegistry
{
    /// <summary>
    /// Entity logical name (e.g. <c>sprk_matter</c>) → its access-conferring columns. Bound from
    /// <c>Membership:AccessConferringRoles:Entities</c>. Seeded with the migration default by
    /// <see cref="MembershipOptionsDefaults"/> ONLY when this is left empty by the operator.
    /// </summary>
    public Dictionary<string, List<AccessConferringColumn>> Entities { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// One access-conferring registry entry: a Lookup field logical name paired with the identity type it
/// MUST resolve to (per live metadata discovery) for the entry to apply. A registry entry whose
/// <see cref="IdentityType"/> is neither <c>Contact</c> nor <c>Organization</c> (case-insensitive), or
/// whose declared type disagrees with what discovery actually resolves for the field, is a malformed
/// entry: logged and ignored — never widened (spec NFR-01).
/// </summary>
public sealed class AccessConferringColumn
{
    /// <summary>Dataverse logical name of the Lookup column (e.g. <c>sprk_assignedattorney1</c>).</summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>The identity type this column confers access as: <c>Contact</c> or <c>Organization</c>.</summary>
    public string IdentityType { get; set; } = string.Empty;
}

/// <summary>
/// Configuration for the user → <c>sprk_organization</c> mapping mechanism
/// (task 032 — Option b). Operators configure a single Lookup field on
/// <c>sprk_organization</c> that points to <c>systemuser</c>; the resolver
/// queries organizations whose configured field equals the systemuser GUID.
/// </summary>
public sealed class OrganizationLookupOptions
{
    /// <summary>
    /// Logical name of the Lookup field on <c>sprk_organization</c> that
    /// points to <c>systemuser</c>. Common operator choices:
    /// <c>sprk_owneruser</c>, <c>sprk_relationshipowner</c>, or any custom
    /// field added for this purpose. The field MUST target the
    /// <c>systemuser</c> entity. Empty string (default) means no mapping is
    /// configured — the resolver returns an empty list and logs an info
    /// message at startup-first-use.
    /// </summary>
    public string UserLookupField { get; set; } = string.Empty;

    /// <summary>
    /// Maximum number of organization GUIDs returned per user. Hard cap to
    /// protect against runaway queries on misconfigured environments. Default
    /// 1000 (well above any plausible per-user count).
    /// </summary>
    public int MaxOrganizationsPerUser { get; set; } = 1000;
}

/// <summary>
/// Maps a Dataverse table name to a logical identity type. Used by
/// <c>MembershipFieldDiscoveryService</c> to decide which lookup targets count
/// as person/group identities. <c>IdentityType</c> is the public-facing label
/// the API returns to callers (per design.md Part 1 § Identity normalization).
/// </summary>
public sealed class IdentityTableConfig
{
    /// <summary>Dataverse logical table name (lowercase), e.g., <c>systemuser</c>.</summary>
    public string Table { get; set; } = string.Empty;

    /// <summary>
    /// Logical identity type label returned to API callers, e.g., <c>SystemUser</c>,
    /// <c>Contact</c>, <c>Team</c>, <c>BusinessUnit</c>, <c>Account</c>, <c>Organization</c>.
    /// </summary>
    public string IdentityType { get; set; } = string.Empty;
}

/// <summary>
/// Per-entity override applied AFTER auto-discovery for a single entity.
/// All collections default to empty (no override).
/// </summary>
public sealed class EntityOverride
{
    /// <summary>
    /// Logical names of lookup fields to exclude from membership resolution
    /// for THIS entity (in addition to <see cref="MembershipOptions.GlobalFieldExclusions"/>).
    /// </summary>
    public List<string> ExcludedFields { get; set; } = new();

    /// <summary>
    /// Logical names of lookup fields to force-include even if they would
    /// otherwise be globally excluded. Rare; use for entity-specific
    /// exceptions to global exclusions. An entry naming one of the ADR-034
    /// mandatory exclusions (<see cref="MembershipOptionsDefaults.MandatoryFieldExclusions"/>)
    /// is removed by <see cref="MembershipOptionsDefaults"/> with a Warning — a
    /// mandatory exclusion cannot be force-included (GitHub #2152).
    /// </summary>
    public List<string> IncludedFields { get; set; } = new();

    /// <summary>
    /// Field-to-role-name overrides for THIS entity. Used when the auto-derived
    /// role name needs disambiguation. Example: <c>sprk_assignedlawfirm1</c> +
    /// <c>sprk_assignedlawfirm2</c> both mapping to <c>"assignedLawFirm"</c>.
    /// Key = lookup field logical name; value = role name.
    /// </summary>
    public Dictionary<string, string> FieldRoleOverrides { get; set; } = new();
}

/// <summary>
/// Post-configuration seeding for <see cref="MembershipOptions"/>. Populates
/// the canonical Spaarke identity tables and access-conferring registry ONLY when
/// the bound configuration left them empty, and ALWAYS enforces the ADR-034
/// mandatory field exclusions (<see cref="MandatoryFieldExclusions"/>).
/// </summary>
/// <remarks>
/// <para><b>R7 W12 task 130 (2026-06-30) — root-cause fix for "0 memberships for
/// every user in spaarkedev1":</b></para>
/// <para>The <see cref="MembershipFieldDiscoveryService"/> classifies a lookup
/// as "discovered" only when its target table appears in
/// <see cref="MembershipOptions.IncludedIdentityTables"/>. Prior to this seeding
/// step, the property defaulted to an empty list and the <c>"Membership"</c>
/// appsettings section was not present in any deployed environment
/// (<c>appsettings.template.json</c>, <c>appsettings.Production.json.template</c>,
/// and the Bicep <c>appSettings</c> all omitted it — only the GITIGNORED
/// <c>appsettings.Development.json.template</c> defined it). The net result:
/// every membership-bearing lookup on every entity was classified as
/// <c>target-table-not-in-identity-list</c>, the downstream resolver returned
/// zero descriptors, and <see cref="MembershipResolverService.ResolveAsync"/>
/// emitted an empty <see cref="MembershipResponse"/> for every user.</para>
/// <para><b>Why post-configure rather than property-initializer defaults:</b>
/// <c>IConfiguration.Bind</c> APPENDS to <see cref="List{T}"/> properties — it
/// does not replace. Defaulting at the property initializer would cause every
/// operator-supplied entry to duplicate the canonical defaults. The
/// post-configure pattern seeds defaults ONLY when the bound list is empty, so
/// operator config replaces cleanly. The exception is
/// <see cref="MandatoryFieldExclusions"/>, which ADR-034 requires and which are
/// therefore unioned in on every configuration (GitHub #2152).</para>
/// <para>Registered by <c>MembershipModule.AddMembership</c> via
/// <c>ConfigureOptions&lt;MembershipOptionsDefaults&gt;</c> AFTER
/// <c>Configure&lt;MembershipOptions&gt;</c>.</para>
/// </remarks>
public sealed class MembershipOptionsDefaults : Microsoft.Extensions.Options.IPostConfigureOptions<MembershipOptions>
{
    private readonly ILogger<MembershipOptionsDefaults> _logger;

    /// <summary>
    /// Creates the post-configure step. The logger is optional so tests and fixtures can apply the
    /// same seeding with <c>new MembershipOptionsDefaults()</c>; DI supplies it in production.
    /// </summary>
    public MembershipOptionsDefaults(ILogger<MembershipOptionsDefaults>? logger = null)
    {
        _logger = logger ?? NullLogger<MembershipOptionsDefaults>.Instance;
    }

    /// <summary>The canonical Spaarke identity tables (6 entries).</summary>
    public static IReadOnlyList<IdentityTableConfig> CanonicalIdentityTables { get; } = new[]
    {
        new IdentityTableConfig { Table = "systemuser",        IdentityType = "SystemUser" },
        new IdentityTableConfig { Table = "contact",           IdentityType = "Contact" },
        new IdentityTableConfig { Table = "team",              IdentityType = "Team" },
        new IdentityTableConfig { Table = "businessunit",      IdentityType = "BusinessUnit" },
        new IdentityTableConfig { Table = "account",           IdentityType = "Account" },
        new IdentityTableConfig { Table = "sprk_organization", IdentityType = "Organization" },
    };

    /// <summary>
    /// The field exclusions ADR-034 marks <b>MUST</b> — the ONE place that list lives. Today it is the
    /// standard Dataverse audit lookups (4 entries) and the billing lookups that record who published, re-dated or retired a
    /// Procedure or a rate card (3 entries, ebilling-r1 #4482): they point to <c>systemuser</c> but record who
    /// changed a row (touch-history), not who is associated with it.
    /// <para>
    /// <see cref="PostConfigure"/> ALWAYS unions these into
    /// <see cref="MembershipOptions.GlobalFieldExclusions"/> (an operator list adds exclusions, it never
    /// replaces these) and removes any per-entity <see cref="EntityOverride.IncludedFields"/> entry that
    /// names one, logging a Warning. Before GitHub #2152 they were seeded only when the bound list was
    /// empty, so any configured exclusion silently re-admitted the audit lookups as membership links.
    /// </para>
    /// <para>
    /// A new mandatory exclusion is ONE entry added here (and the matching ADR-034 MUST line); nothing
    /// else needs to change.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> MandatoryFieldExclusions { get; } = new[]
    {
        "createdby",
        "modifiedby",
        "createdonbehalfby",
        "modifiedonbehalfby",
        "sprk_publishedby",
        "sprk_dateschangedby",
        "sprk_retiredby",
    };

    /// <summary>
    /// The migration-seed access-conferring registry (ADR-034 Amendment A1 / spec FR-24): per table, the columns whose contact or
    /// organization gets access to the row. Its data, and the notes on what is listed and what is not, are
    /// <see cref="Spaarke.Dataverse.Invariants.RecordColumnSets.AccessConferringColumns"/>; this is that list in the options' own
    /// type, built once. Change the list there, with uac-r2, who owns it.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<AccessConferringColumn>> CanonicalAccessConferringRegistry { get; } =
        Spaarke.Dataverse.Invariants.RecordColumnSets.AccessConferringColumns.ToDictionary(
            table => table.Key,
            IReadOnlyList<AccessConferringColumn> (table) =>
                [.. table.Value.Select(c => new AccessConferringColumn { Field = c.Column, IdentityType = c.IdentityType })],
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// DISPLAY COPIES (field-mapping-server-write-path-r1 task 032b-1; UAC-r2 U3 (c), owner-approved 2026-11-08): columns that
    /// carry an <c>sprk_assigned*</c> value copied from the core record at create, as display text that confers NO access. They
    /// are never in <see cref="CanonicalAccessConferringRegistry"/> (a guard test pins the two apart), and a field-mapping push
    /// never writes them, whatever a rule's sync mode (<c>PushRuleSelection.Select</c>): only the create maps them (no re-map,
    /// design notes/task-032b-design.md §3, §7). The sync-mode script's display-copy table is held to this set by a test.
    /// <para>
    /// <c>sprk_invoice</c>'s four attorney and paralegal columns, filled by the seeded "Matter to Invoice (Attorney Matrix)"
    /// profile. <c>sprk_assignedto1/2</c> are not listed: no seeded profile maps them. They are plain data, not display
    /// copies: Office quick-create wrote the invoice's Assigned To to <c>sprk_assignedto1</c>
    /// (until ebilling-r1 task 096 removed the invoice quick-create). With the invoice out of the registry, that column stopped targeting
    /// people (Daily Briefing, notifications); the owner has since decided it targets without conferring access (2026-11-08),
    /// so it is listed in <see cref="TargetingOnlyColumns"/>, outside the registry (task 032b-1b).
    /// </para>
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<string>> DisplayCopyColumns =>
        Spaarke.Dataverse.Invariants.RecordColumnSets.DisplayCopyColumns;

    /// <summary>
    /// TARGETING-ONLY COLUMNS (field-mapping-server-write-path-r1 task 032b-1b; owner decision 2026-11-08): Contact-typed lookups
    /// that make a record FOR the person their contact represents on the people-targeting surface (Daily Briefing, portfolio,
    /// notifications and the playbook membership node, all through <c>MembershipResolverService</c>) and confer NO access. Keyed
    /// by table; every column is a Contact lookup, resolved exactly like a registry Contact column (the caller's linked contact,
    /// no email or name fallback).
    /// <para>
    /// <c>sprk_invoice.sprk_assignedto1/2</c>: Office quick-create wrote the invoice's Assigned To to <c>sprk_assignedto1</c>
    /// (until ebilling-r1 task 096 removed the invoice quick-create), and the standing rule is "notifications target Created By and Assigned
    /// To". The invoice's four attorney and paralegal columns are display copies (<see cref="DisplayCopyColumns"/>) and are not
    /// listed: they stopped targeting when the invoice left the registry (U7, owner-accepted 2026-11-08).
    /// </para>
    /// <para>
    /// Read ONLY by the people-targeting filter of <c>MembershipResolverService</c>. It is disjoint from
    /// <see cref="CanonicalAccessConferringRegistry"/> and from <see cref="DisplayCopyColumns"/>, and no grant, share or
    /// materializer path reads it; <c>TargetingOnlyColumnsGuardTests</c> fails on an overlap or on any other reader. It is not
    /// operator-configurable, so no setting can turn a targeting column into an access one.
    /// </para>
    /// <para>
    /// A record selected through a targeting-only column may be UNREADABLE by the person it targets. Any notification or
    /// briefing content about it is read as the recipient, or carries only the record's id or link (UAC-r2 032b-1b C1).
    /// </para>
    /// </summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<string>> TargetingOnlyColumns { get; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_invoice"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_assignedto1", "sprk_assignedto2" },
        };

    /// <inheritdoc/>
    public void PostConfigure(string? name, MembershipOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.IncludedIdentityTables.Count == 0)
        {
            options.IncludedIdentityTables.AddRange(CanonicalIdentityTables);
        }
        EnforceMandatoryFieldExclusions(options);

        // ADR-034 Amendment A1 / spec FR-24 (unified-access-control-r2 task 041). Same
        // seed-only-when-empty rule as IncludedIdentityTables above, for the same reason: IConfiguration.Bind
        // APPENDS to List-typed dictionary values, so seeding unconditionally would double up an
        // operator's own registry entries. Gated on the TOP-LEVEL Entities count so a partially
        // operator-configured registry (even a single entity) is never mixed with the canonical seed —
        // "operator config replaces cleanly," exactly as IncludedIdentityTables already documents.
        if (options.AccessConferringRoles.Entities.Count == 0)
        {
            foreach (var (entityType, columns) in CanonicalAccessConferringRegistry)
            {
                options.AccessConferringRoles.Entities[entityType] = columns
                    .Select(c => new AccessConferringColumn { Field = c.Field, IdentityType = c.IdentityType })
                    .ToList();
            }
        }
    }

    /// <summary>
    /// ADR-034 MUST (GitHub #2152): the effective global exclusions are always
    /// <see cref="MandatoryFieldExclusions"/> ∪ the configured list, and no per-entity force-include can
    /// re-admit a mandatory exclusion. Names compare trimmed and case-insensitively — the same rule
    /// <c>MembershipFieldDiscoveryService.BuildDiscoveryResult</c> applies when it reads both lists.
    /// </summary>
    private void EnforceMandatoryFieldExclusions(MembershipOptions options)
    {
        options.GlobalFieldExclusions ??= new List<string>();
        var configured = new HashSet<string>(
            options.GlobalFieldExclusions
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim()),
            StringComparer.OrdinalIgnoreCase);
        foreach (var field in MandatoryFieldExclusions)
        {
            if (configured.Add(field))
            {
                options.GlobalFieldExclusions.Add(field);
            }
        }

        var mandatory = new HashSet<string>(MandatoryFieldExclusions, StringComparer.OrdinalIgnoreCase);
        foreach (var (entityType, entityOverride) in options.EntityOverrides ?? new Dictionary<string, EntityOverride>())
        {
            if (entityOverride?.IncludedFields is not { Count: > 0 } includedFields)
            {
                continue;
            }

            foreach (var field in includedFields
                .Where(s => !string.IsNullOrWhiteSpace(s) && mandatory.Contains(s.Trim()))
                .ToList())
            {
                includedFields.Remove(field);
                _logger.LogWarning(
                    "Membership: EntityOverrides:{EntityType}:IncludedFields names {Field}, a mandatory " +
                    "exclusion under ADR-034. The force-include is ignored and the field stays excluded.",
                    entityType,
                    field.Trim());
            }
        }
    }
}
