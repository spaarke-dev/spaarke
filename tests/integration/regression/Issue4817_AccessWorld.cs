using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Ai.Membership.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #4817: one small in-memory Dataverse under the REAL <see cref="AccessibleRecordSetService"/>, <see cref="ExternalParticipationService"/>,
/// <see cref="NoAccessListReader"/>, <see cref="SubjectStandingGrantReader"/>, <see cref="ImpersonatedRootSetSource"/> and filing walk.
/// Every Web API <c>$filter</c> is evaluated against the seeded rows, so a row the production query leaves out (inactive, expired) is left
/// out here for the same reason. Every call is counted in <see cref="Profile"/>. The membership resolver and the internal/external lookup
/// are doubles: one call of them is one count.
/// </summary>
internal sealed partial class Issue4817AccessWorld
{
    public const string Project = "sprk_project";
    public const string Matter = "sprk_matter";
    public const string WorkAssignment = "sprk_workassignment";

    /// <summary>Appended to a licensed or linked user: <c>ExternalAccess:ImpersonatedRootSets:Enabled</c> is off, its default.</summary>
    public const string SettingOff = " (setting off)";

    public const int Open = 100000000;
    public const int Restricted = 100000002;

    public static readonly Guid SystemUser = Id(0x51);
    public static readonly Guid Contact = Id(0xc1);
    public static readonly Guid LinkedContact = Id(0xc2);

    /// <summary>The organization both contacts belong to.</summary>
    public static readonly Guid Firm = Id(0xf1);

    /// <summary>The organization every record names, unless it is given another one.</summary>
    public static readonly Guid RecordFirm = Id(0xf2);

    private static readonly Guid RecordTypeOfMatter = Id(0xe1);

    private readonly Dictionary<string, List<Dictionary<string, object?>>> _sets = new(StringComparer.Ordinal);
    private readonly List<Entity> _filing = new();
    private readonly Dictionary<(string Table, Guid Id), Entity> _standing = new();
    private readonly InMemoryContactIdentityStore _identities = new();
    private readonly InMemoryTenantCache _cache = new();

    public Issue4817AccessWorld()
    {
        foreach (var contact in new[] { Contact, LinkedContact })
        {
            _identities.Contacts[contact] = new InMemoryContactIdentityStore.Contact { Id = contact };
            Add("contacts", ("contactid", contact), ("statecode", 0));
            Add("sprk_contactorganizations", ("_sprk_contact_value", contact), ("_sprk_organization_value", Firm), ("statecode", 0),
                ("sprk_startdate", null), ("sprk_enddate", null), ("sprk_Organization", ActiveOrganization));
            Stand("contact", contact, level: null);
        }

        Stand("sprk_organization", Firm, level: null);
        _identities.SystemUsers[SystemUser] = new InMemoryContactIdentityStore.SystemUser { Id = SystemUser, PrimaryContactId = Contact };
        _filing.Add(new Entity("sprk_recordtype_ref", RecordTypeOfMatter) { ["sprk_recordlogicalname"] = Matter });
    }

    /// <summary>The calls of the request being measured.</summary>
    public RouteCallProfile Profile { get; } = new();

    /// <summary>The licensed user's own records: what Dataverse answers for it, or (setting off) what its membership walk reaches.</summary>
    public HashSet<(string Entity, Guid Id)> OwnRecords { get; } = new();

    /// <summary>The own records the user or its team owns (setting off: the rest are reached through a lookup).</summary>
    public HashSet<(string Entity, Guid Id)> OwnedRecords { get; } = new();

    /// <summary>The own records on which Dataverse, asked about this user, refuses Read.</summary>
    public HashSet<(string Entity, Guid Id)> RefusedRecords { get; } = new();

    /// <summary>The licensed user is flagged external.</summary>
    public bool ExternalUser { get; set; }

    /// <summary>What a standing grant reaches.</summary>
    public HashSet<(string Entity, Guid Id)> StandingRecords { get; } = new();

    /// <summary>The root table whose own-term read has more rows than it returns.</summary>
    public string? CappedEntity { get; set; }

    // ── rows ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> ActiveOrganization => new() { ["statecode"] = 0 };

    public static Guid Id(int n) => new($"a4817200-0000-4000-8000-{n:x12}");

    /// <summary>A project, matter or work assignment, filed under <paramref name="matter"/> or <paramref name="project"/> when given.</summary>
    public void Root(
        string entity, Guid id, bool secure = false, int permission = Open, Guid? firm = null, Guid? matter = null, Guid? project = null)
    {
        Add(entity + "s", (entity + "id", id), ("sprk_issecure", secure), ("sprk_accesspermission", permission), ("statecode", 0),
            ("_sprk_assignedlawfirm1_value", firm ?? RecordFirm), ("_sprk_assignedlawfirm2_value", null));

        var row = new Entity(entity, id)
        {
            ["sprk_issecure"] = secure,
            ["sprk_accesspermission"] = new OptionSetValue(permission),
            [entity switch { Project => "sprk_projectname", Matter => "sprk_mattername", _ => "sprk_name" }] = $"{entity} {id}",
        };
        if (matter is { } m && entity == WorkAssignment)
            row["sprk_regardingmatter"] = new EntityReference(Matter, m);
        if (matter is { } pair && entity == Project)
        {
            row["sprk_regardingrecordid"] = pair.ToString("D");
            row["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", RecordTypeOfMatter);
        }

        if (project is { } p)
            row["sprk_regardingproject"] = new EntityReference(Project, p);
        _filing.Add(row);
    }

    /// <summary>A FullAccess grant row (more than a licensed user's own term gives): of <paramref name="contact"/>, or (none given) of the organization <see cref="Firm"/>.</summary>
    public void Grant(string entity, Guid record, Guid? contact, int state = 0, string expires = "2999-12-31") =>
        Add("sprk_externalrecordaccesses",
            ("_sprk_contact_value", contact), ("_sprk_organization_value", contact is null ? Firm : null),
            ("sprk_Organization", contact is null ? ActiveOrganization : null),
            ("_sprk_project_value", entity == Project ? record : null), ("_sprk_matter_value", entity == Matter ? record : null),
            ("_sprk_workassignment_value", entity == WorkAssignment ? record : null),
            ("sprk_accesslevel", (int)ExternalAccessLevel.FullAccess), ("statecode", state), ("sprk_expiresdate", expires));

    /// <summary>A no-access entry: a contact or an organization, kept off one record or off every record that names an organization.</summary>
    public void NoAccess(Guid? contact = null, Guid? organization = null, Guid? record = null, Guid? recordsOf = null) =>
        Add("sprk_noaccessentries",
            ("sprk_noaccessentryid", Guid.NewGuid()), ("_sprk_subjectcontact_value", contact), ("_sprk_subjectorganization_value", organization),
            ("_sprk_subjectsystemuser_value", null), ("_sprk_objectorganization_value", recordsOf),
            ("_sprk_objectrecordtype_value", record is null ? null : RecordTypeOfMatter), ("sprk_objectrecordid", record?.ToString("D")),
            ("statecode", 0));

    /// <summary>The standing grant of a contact or an organization (no level: none held).</summary>
    public void Stand(string table, Guid id, ExternalAccessLevel? level)
    {
        var row = new Entity(table, id) { [SubjectStandingGrantReader.StandingGrantAttribute] = level is not null };
        if (level is { } held)
            row[SubjectStandingGrantReader.BaselineAttribute] = new OptionSetValue((int)held);
        _standing[(table, id)] = row;
    }

    private void Add(string set, params (string Column, object? Value)[] columns)
    {
        if (!_sets.TryGetValue(set, out var rows))
            _sets[set] = rows = new List<Dictionary<string, object?>>();
        rows.Add(columns.ToDictionary(c => c.Column, c => c.Value));
    }

    // ── one request ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One new request of <paramref name="caller"/>, composing <paramref name="types"/> (null: a route with no statement).</summary>
    public async Task<ContactPrincipalComposition> ComposeAsync(string caller, IReadOnlySet<ExternalGrantRootType>? types)
    {
        var request = new Request(new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tid", "tenant-4817") }, "test")),
        });
        var dataverseDecides = !caller.EndsWith(SettingOff, StringComparison.Ordinal);
        var sets = Evaluator(request, dataverseDecides);
        if (caller == "partner")
            return await CiamContactPrincipalStrategy.ComposeAsync(sets, Contact, "p@x.test", "oid", CancellationToken.None, types);

        var principal = (caller.Replace(SettingOff, "", StringComparison.Ordinal) switch
        {
            "contact" => WorkforcePrincipalResolution.ForContact(Contact, "oid", "tid"),
            "linked user" => WorkforcePrincipalResolution.ForSystemUser(
                SystemUser, Contact, "oid", "tid", linkedHomeContactId: LinkedContact),
            _ => WorkforcePrincipalResolution.ForSystemUser(SystemUser, Contact, "oid", "tid"),
        }).Principal!;
        return await WorkforcePrincipalStrategy.ComposeAsync(sets, principal, "p@x.test", CancellationToken.None, types);
    }

    private AccessibleRecordSetService Evaluator(IHttpContextAccessor request, bool dataverseDecides)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.test" }).Build();
        var credential = new ExternalRecordDocumentRoutesTests.InMemoryExternalDataService.TestCredential();
        var filing = Profile.Wrap(Filing(), "SDK (filing)");
        return new AccessibleRecordSetService(
            Profile.Wrap(Membership(), "membership resolver"),
            new ExternalParticipationService(
                new HttpClient(new Wire(this)), _cache, configuration, credential, request,
                NullLogger<ExternalParticipationService>.Instance, filing),
            new SubjectStandingGrantReader(Profile.Wrap(StandingRows(), "SDK (standing grants)"), NullLogger<SubjectStandingGrantReader>.Instance),
            new NoAccessListReader(new HttpClient(new Wire(this)), configuration, credential, NullLogger<NoAccessListReader>.Instance, request),
            Profile.Wrap<IContactIdentityStore>(_identities, "identity store"),
            Profile.Wrap(AccessibleRecordSetTestFactory.InternalSystemUsers(ExternalUser ? new[] { SystemUser } : Array.Empty<Guid>()), "internal/external lookup"),
            filing,
            NullLogger<AccessibleRecordSetService>.Instance,
            principalRights: new NoAccessEnforcementStore(
                new HttpClient(new Wire(this)), configuration, credential, NullLogger<NoAccessEnforcementStore>.Instance),
            rightsCache: _cache,
            httpContextAccessor: request,
            impersonatedRootSets: new CappedRootSets(this, new ImpersonatedRootSetSource(
                Profile.Wrap(OwnTerm(), "impersonated read"), _cache, NullLogger<ImpersonatedRootSetSource>.Instance, request)),
            externalAccessOptions: Options.Create(new ExternalAccessOptions
            {
                ImpersonatedRootSets = new ImpersonatedRootSetsOptions { Enabled = dataverseDecides },
            }));
    }

    private sealed class Request(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }

    private sealed class CappedRootSets(Issue4817AccessWorld world, IImpersonatedRootSetSource source) : IImpersonatedRootSetSource
    {
        public async Task<RootIdSet> GetAsync(Guid systemUserId, string entityType, CancellationToken ct = default)
        {
            var answer = await source.GetAsync(systemUserId, entityType, ct);
            return entityType == world.CappedEntity ? answer with { Truncated = true } : answer;
        }
    }

    private IImpersonatedCommunicationQuery OwnTerm()
    {
        var query = new Mock<IImpersonatedCommunicationQuery>(MockBehavior.Strict);
        query.Setup(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string?>(), SystemUser, It.IsAny<CancellationToken>()))
            .ReturnsAsync((string set, string? _, Guid _, CancellationToken _) => OwnRecords
                .Where(r => r.Entity + "s" == set)
                .Select(r => new Dictionary<string, JsonElement> { [r.Entity + "id"] = JsonSerializer.SerializeToElement(r.Id) })
                .ToList());
        return query.Object;
    }

    /// <summary>A capped type answers one more page that adds nothing, so the walk ends incomplete.</summary>
    private IMembershipResolverService Membership()
    {
        var membership = new Mock<IMembershipResolverService>(MockBehavior.Strict);
        membership
            .Setup(m => m.ResolveByContactAsync(Contact, It.IsAny<string>(), It.IsAny<MembershipResolveOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid contact, string entity, MembershipResolveOptions? _, CancellationToken _) =>
            {
                var ids = StandingRecords.Where(r => r.Entity == entity).Select(r => r.Id).ToArray();
                return new MembershipResponse(
                    entity, new PersonIdentity(Guid.Empty, ContactId: contact), ids, new Dictionary<string, IReadOnlyList<Guid>>(), ids.Length,
                    DateTimeOffset.MaxValue, entity == CappedEntity ? "more" : null);
            });
        membership
            .Setup(m => m.ResolveAsync(SystemUser, It.IsAny<string>(), It.IsAny<MembershipResolveOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid user, string entity, MembershipResolveOptions? options, CancellationToken _) =>
            {
                var records = options?.IdentityTypes is null ? OwnRecords : OwnedRecords;
                var ids = records.Where(r => r.Entity == entity).Select(r => r.Id).ToArray();
                return new MembershipResponse(
                    entity, new PersonIdentity(user), ids, new Dictionary<string, IReadOnlyList<Guid>>(), ids.Length,
                    DateTimeOffset.MaxValue, entity == CappedEntity ? "more" : null);
            });
        return membership.Object;
    }

    private IDataverseService StandingRows()
    {
        var rows = new Mock<IDataverseService>(MockBehavior.Strict);
        rows.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => _standing[(table, id)]);
        return rows.Object;
    }

    private IGenericEntityService Filing()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                var condition = query.Criteria.Conditions.Single();
                if (condition.AttributeName != query.EntityName + "id"
                    || condition.Operator is not (ConditionOperator.Equal or ConditionOperator.In))
                    throw new InvalidOperationException($"Unexpected {query.EntityName} query on {condition.AttributeName}.");
                var ids = condition.Values.Select(v => (Guid)v).ToHashSet();
                return new EntityCollection(_filing.Where(e => e.LogicalName == query.EntityName && ids.Contains(e.Id))
                    .Select(e => Projected(e, query.ColumnSet)).ToList());
            });
        return entities.Object;
    }

    private static Entity Projected(Entity stored, ColumnSet columns)
    {
        var row = new Entity(stored.LogicalName, stored.Id);
        foreach (var column in columns.Columns.Where(stored.Attributes.ContainsKey))
            row[column] = stored[column];
        return row;
    }

    // ── the Web API ──────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class Wire(Issue4817AccessWorld world) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            var path = url[(url.IndexOf("/api/data/v9.2/", StringComparison.Ordinal) + "/api/data/v9.2/".Length)..];
            var target = path[..path.IndexOfAny(new[] { '?', '(' })];
            await world.Profile.RecordCallAsync(CallBoundary.Dataverse, "web api", request.Method.Method, target, path);

            var rows = world._sets.TryGetValue(target, out var stored) ? stored : new List<Dictionary<string, object?>>();
            object? body;
            if (ByKey().Match(path) is { Success: true } key)
            {
                body = rows.Single(r => string.Equals(Text(r["contactid"]), key.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
            }
            else if (PrincipalAccess().Match(path) is { Success: true } asked && Guid.Parse(asked.Groups[1].Value) == SystemUser)
            {
                var refused = world.RefusedRecords.Any(r => r.Entity + "s" == asked.Groups[2].Value && r.Id == Guid.Parse(asked.Groups[3].Value));
                body = new { AccessRights = refused ? "None" : "ReadAccess" };
            }
            else
            {
                var options = path[(path.IndexOf('?') + 1)..].Split("&$").Select(o => o.TrimStart('$').Split('=', 2))
                    .ToDictionary(o => o[0], o => o[1]);
                var columns = options["select"].Split(',').Append("sprk_Organization").ToHashSet();
                var matches = Filter.Parse(options["filter"]);
                body = new
                {
                    value = rows.Where(matches).Select(r => r.Where(c => columns.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value)).ToList(),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
        }
    }

    [GeneratedRegex(@"^contacts\(([0-9a-fA-F-]{36})\)")]
    private static partial Regex ByKey();

    [GeneratedRegex(@"^systemusers\(([0-9a-fA-F-]{36})\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipalAccess\(.*""(\w+)\(([0-9a-fA-F-]{36})\)""")]
    private static partial Regex PrincipalAccess();

    private static string? Text(object? value) => value switch
    {
        null => null,
        bool flag => flag ? "true" : "false",
        _ => value.ToString(),
    };

    /// <summary>The <c>$filter</c> grammar the readers use: <c>eq</c>, <c>ne</c>, <c>ge</c>, <c>le</c>, <c>and</c>, <c>or</c> and parentheses.</summary>
    private sealed partial class Filter
    {
        private readonly string[] _tokens;
        private int _at;

        private Filter(string text) => _tokens = Token().Matches(text).Select(m => m.Value).ToArray();

        public static Func<Dictionary<string, object?>, bool> Parse(string text)
        {
            var filter = new Filter(text);
            var matches = filter.Or();
            return filter._at == filter._tokens.Length ? matches : throw new InvalidOperationException($"Unread filter text: {text}");
        }

        private Func<Dictionary<string, object?>, bool> Or()
        {
            var left = And();
            while (Next("or"))
            {
                var (first, second) = (left, And());
                left = row => first(row) || second(row);
            }

            return left;
        }

        private Func<Dictionary<string, object?>, bool> And()
        {
            var left = Condition();
            while (Next("and"))
            {
                var (first, second) = (left, Condition());
                left = row => first(row) && second(row);
            }

            return left;
        }

        private Func<Dictionary<string, object?>, bool> Condition()
        {
            if (Next("("))
            {
                var inner = Or();
                return Next(")") ? inner : throw new InvalidOperationException("Unclosed filter group.");
            }

            var (column, op, literal) = (_tokens[_at], _tokens[_at + 1], _tokens[_at + 2]);
            _at += 3;
            var value = literal == "null" ? null : literal.Trim('\'');
            return op switch
            {
                "eq" => row => string.Equals(Text(row[column]), value, StringComparison.OrdinalIgnoreCase),
                "ne" => row => !string.Equals(Text(row[column]), value, StringComparison.OrdinalIgnoreCase),
                "ge" => row => Text(row[column]) is { } text && string.CompareOrdinal(text, value) >= 0,
                "le" => row => Text(row[column]) is { } text && string.CompareOrdinal(text, value) <= 0,
                _ => throw new InvalidOperationException($"Unexpected operator {op}."),
            };
        }

        private bool Next(string token)
        {
            if (_at >= _tokens.Length || _tokens[_at] != token)
                return false;
            _at++;
            return true;
        }

        [GeneratedRegex(@"\(|\)|'[^']*'|[^\s()]+")]
        private static partial Regex Token();
    }
}
