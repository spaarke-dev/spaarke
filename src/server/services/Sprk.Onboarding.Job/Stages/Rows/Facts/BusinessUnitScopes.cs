using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Stages.Validate;

namespace Sprk.Onboarding.Job.Stages.Rows.Facts;

/// <summary>
/// The names of the two reserved business units that a deployment chooses, section <c>Onboarding:ReservedUnits</c> (environment
/// <c>Onboarding__ReservedUnits__SecureRecord</c> and <c>Onboarding__ReservedUnits__DirectMessages</c>). There is no default: they are the
/// values of the BFF's <c>SecureRecord:BusinessUnitName</c> and <c>DirectMessage:BusinessUnitName</c>.
/// </summary>
internal sealed class ReservedUnitOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Onboarding:ReservedUnits";

    /// <summary>The name of the Secure Record unit.</summary>
    public string? SecureRecord { get; set; }

    /// <summary>The name of the unit that owns direct messages.</summary>
    public string? DirectMessages { get; set; }
}

/// <summary>Validates <see cref="ReservedUnitOptions"/> when they are first used: only the validate stage and the load need them. A failure
/// names the option, never its value.</summary>
internal sealed class ReservedUnitOptionsValidator : IValidateOptions<ReservedUnitOptions>
{
    public ValidateOptionsResult Validate(string? name, ReservedUnitOptions options)
    {
        List<string> missing = [.. new[] { (nameof(options.SecureRecord), options.SecureRecord), (nameof(options.DirectMessages), options.DirectMessages) }
            .Where(unit => string.IsNullOrWhiteSpace(unit.Item2)).Select(unit => $"{ReservedUnitOptions.SectionName}:{unit.Item1} is required.")];
        return missing.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(missing);
    }
}

/// <summary>
/// The business units as one run read them: in which of them a load may write. Every unit below a reserved one is reserved too, and reserved
/// comes before in scope. In scope are the job's own unit and those below it.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the BFF's <c>FallbackTeamCheck</c>, about one team. Extension: the job
/// cannot reference the BFF. Cost of doing nothing: a load gives rows to a team of a unit that Spaarke reserves.</remarks>
internal sealed class BusinessUnitScopes
{
    /// <summary>The reserved units whose names are fixed; a test holds them equal to the BFF's.</summary>
    internal const string ExternalCollaborators = "External Collaborators";
    internal const string OntologyWriter = "Spaarke Ontology Writer";

    /// <summary>The table of teams.</summary>
    internal const string TeamTable = "team";

    /// <summary>The unit of a user or a team.</summary>
    internal const string UnitColumn = "businessunitid";

    private const string ParentColumn = "parentbusinessunitid";
    private const string NameColumn = "name";
    private const int OwnerTeamType = 0;

    private readonly Dictionary<Guid, Guid?> _parentOf;
    private readonly HashSet<Guid> _reserved;
    private readonly Guid _secure;
    private readonly Guid _own;

    private BusinessUnitScopes(Dictionary<Guid, Guid?> parentOf, HashSet<Guid> reserved, Guid secure, Guid own, Guid user, SecureOwnerTeamAnswer secureOwnerTeam)
    {
        (_parentOf, _reserved, _secure, _own) = (parentOf, reserved, secure, own);
        LoadingIdentity = user;
        SecureOwnerTeam = secureOwnerTeam;
    }

    /// <summary>The user that the job is.</summary>
    public Guid LoadingIdentity { get; }

    /// <summary>The one owner team of the Secure Record unit beside its default team.</summary>
    public SecureOwnerTeamAnswer SecureOwnerTeam { get; }

    /// <summary>Reads every unit, the four reserved ones by name, and the job's own.</summary>
    /// <exception cref="StageRefusedException">A reserved unit is not exactly one, or the job's own unit is the root, reserved, or below a
    /// reserved one.</exception>
    /// <exception cref="InvalidDataException">An answer is not whole.</exception>
    public static async Task<BusinessUnitScopes> ReadAsync(IGenericEntityService dataverse, ReservedUnitOptions names, CancellationToken ct)
    {
        var user = await new SdkColumnReadPermissionSource(dataverse).ReadOwnUserIdAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("The job's own user was not read.");
        var me = await dataverse.RetrieveAsync(RecordCreatorPersonColumn.TargetEntity, user, [UnitColumn], ct).ConfigureAwait(false);
        var own = me.GetAttributeValue<EntityReference>(UnitColumn) ?? throw new InvalidDataException("The job's own unit was not read.");

        var parentOf = new Dictionary<Guid, Guid?>();
        var units = new QueryExpression(own.LogicalName) { ColumnSet = new ColumnSet(ParentColumn) };
        await foreach (var unit in WholeAnswer.ReadAsync(dataverse, units, ct).ConfigureAwait(false))
        {
            parentOf[unit.Id] = unit.GetAttributeValue<EntityReference>(ParentColumn)?.Id;
        }

        var secure = await OneAsync(names.SecureRecord!, StageCodes.SecureRecordUnitUnclear).ConfigureAwait(false);
        HashSet<Guid> reserved = [secure];
        foreach (var (name, code) in new[]
        {
            (names.DirectMessages!, StageCodes.DirectMessagesUnitUnclear), (ExternalCollaborators, StageCodes.ExternalCollaboratorsUnitUnclear),
            (OntologyWriter, StageCodes.OntologyWriterUnitUnclear),
        })
        {
            if (!reserved.Add(await OneAsync(name, code).ConfigureAwait(false)))
            {
                throw new StageRefusedException(code); // one unit under two names
            }
        }

        var teams = new QueryExpression(TeamTable) { ColumnSet = new ColumnSet(UnitColumn) };
        teams.Criteria.AddCondition(UnitColumn, ConditionOperator.Equal, secure);
        teams.Criteria.AddCondition("teamtype", ConditionOperator.Equal, OwnerTeamType);
        teams.Criteria.AddCondition("isdefault", ConditionOperator.Equal, false);
        var secureTeams = await IdsAsync(teams).ConfigureAwait(false);
        var scopes = new BusinessUnitScopes(parentOf, reserved, secure, own.Id, user, secureTeams switch
        {
            [var one] => new SecureOwnerTeamAnswer(SecureOwnerTeamState.Known, one),
            [] => new SecureOwnerTeamAnswer(SecureOwnerTeamState.Missing),
            _ => new SecureOwnerTeamAnswer(SecureOwnerTeamState.Ambiguous),
        });
        return scopes.ScopeOf(own.Id) switch
        {
            OwnerTeamScope.Undetermined => throw new InvalidDataException("The units above the job's own were not read."),
            OwnerTeamScope.InScope when parentOf[own.Id] is not null => scopes,
            _ => throw new StageRefusedException(StageCodes.OwnUnitNotAllowed),
        };

        async Task<Guid> OneAsync(string name, string code)
        {
            var query = new QueryExpression(own.LogicalName) { ColumnSet = new ColumnSet(NameColumn) };
            query.Criteria.AddCondition(NameColumn, ConditionOperator.Equal, name.Trim());
            return await IdsAsync(query).ConfigureAwait(false) is [var one] ? one : throw new StageRefusedException(code);
        }

        async Task<List<Guid>> IdsAsync(QueryExpression query)
        {
            var ids = new List<Guid>();
            await foreach (var record in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
            {
                ids.Add(record.Id);
            }

            return ids;
        }
    }

    /// <summary>What a load may do in <paramref name="unit"/>. Undetermined when the units above it were not read up to the root.</summary>
    public OwnerTeamScope ScopeOf(Guid? unit)
    {
        var above = new HashSet<Guid>();
        for (var at = unit; at is { } id; at = _parentOf[id])
        {
            if (!_parentOf.ContainsKey(id) || !above.Add(id))
            {
                return OwnerTeamScope.Undetermined;
            }
        }

        return above.Count == 0 ? OwnerTeamScope.Undetermined
            : above.Contains(_secure) ? OwnerTeamScope.SecureRecord
            : above.Overlaps(_reserved) ? OwnerTeamScope.ReservedOther
            : above.Contains(_own) ? OwnerTeamScope.InScope
            : OwnerTeamScope.OutOfScope;
    }
}
