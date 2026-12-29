using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;

namespace Sprk.Onboarding.Job.Stages.Map;

/// <summary>The members of a mapped row beside its target columns. They start with <c>$</c>, which no column of Dataverse can have.</summary>
internal static class MappedRowMembers
{
    /// <summary>The mapping entity that made the row.</summary>
    public const string Entity = "$entity";

    /// <summary>The key of the row's source set in the extract summary (<c>set_001</c>).</summary>
    public const string Set = "$set";

    /// <summary>The row's 1-based number in the source set.</summary>
    public const string Row = "$row";

    /// <summary>The value of the creator's source column (<see cref="UsersMap.Creators"/>); absent when the entity names none.</summary>
    public const string Creator = "$creator";

    /// <summary>The user id that value gives, or null.</summary>
    public const string CreatorId = "$creatorid";

    /// <summary>The code of <see cref="CreatorAnswer"/> when that value gives no user; absent when it gives one or the entity names no creator column.</summary>
    public const string CreatorCode = "$creatorcode";

    /// <summary>What <see cref="UserKind"/> holds when the column's value is a contact's id: <c>contact</c>. The job's code names no table.</summary>
    public static readonly string ContactKind = nameof(MappedUserKind.Contact).ToLowerInvariant();

    /// <summary>What <see cref="UserKind"/> holds when the column's value is a parent key.</summary>
    public const string ParentKind = "parent";

    /// <summary>The source value that <c>user_ref</c> was given for <paramref name="column"/>.</summary>
    public static string User(string column) => $"$user.{column}";

    /// <summary>What the value of <paramref name="column"/> is when <c>user_ref</c> gave one: <see cref="ContactKind"/> or <see cref="ParentKind"/>.</summary>
    public static string UserKind(string column) => $"$userkind.{column}";

    /// <summary>The parent's column that holds the value of <paramref name="column"/>, when it is not the one by which the mapping names the parent.
    /// Only an accepted row has it, never a mapped one.</summary>
    public static string ParentBy(string column) => $"$parentby.{column}";

    /// <summary>What gave the value of <paramref name="column"/> on this row (<see cref="TransformResult.RuleDetail"/>); absent when the
    /// mapping version alone tells it.</summary>
    public static string Rule(string column) => $"$rule.{column}";

    /// <summary>The code of the field <paramref name="column"/> that could not be mapped. The row then has no member <paramref name="column"/>.</summary>
    public static string Error(string column) => $"$error.{column}";
}

/// <summary>
/// Makes the mapped rows of one mapping entity from the rows of its source set, and counts them. A rule that gives nothing stages null; a
/// rule that cannot take the row's value stages its code instead of the column.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="ITransformFunction"/> computes one value. Extension: it
/// knows no row and no entity. Cost of doing nothing: no source row becomes a row of a target table.</remarks>
internal sealed class EntityMapper
{
    private readonly MappingEntity _entity;
    private readonly UsersMapResolver _users;
    private readonly IReadOnlyList<string> _absentColumns;
    private readonly string? _creatorColumn;
    private readonly List<(FieldRule Field, ITransformFunction Function)> _rules;
    private long _in;
    private long _mapped;
    private long _withFieldError;

    /// <param name="definition">The definition.</param>
    /// <param name="entity">The entity of it whose rows are made.</param>
    /// <param name="set">The entity's source set.</param>
    /// <param name="absentColumns">The columns the entity reads and no row of the set has; they read as null.</param>
    /// <param name="functions">The functions the rules name.</param>
    /// <param name="users">The users of the definition.</param>
    public EntityMapper(
        MappingDefinition definition, MappingEntity entity, ExtractedSet set, IReadOnlyList<string> absentColumns,
        TransformFunctionRegistry functions, UsersMapResolver users)
    {
        _entity = entity;
        _absentColumns = absentColumns;
        _users = users;
        _creatorColumn = CreatorColumn(definition, entity);
        _rules = [.. RulesOf(definition, entity).Select(field => (field, functions.Find(field.Rule.Function)!))]; // the loader found each
        Set = set;
    }

    /// <summary>The source set the entity reads.</summary>
    public ExtractedSet Set { get; }

    /// <summary>What became of the rows given so far.</summary>
    public MappedEntityCounts Counts => new(_entity.Name, Set.Key, _in, _in - _mapped, _mapped, _withFieldError, _absentColumns);

    /// <summary>Every column of the source set that <paramref name="entity"/> reads: in a filter, a rule, a relationship or as the creator.</summary>
    public static IEnumerable<string> SourceColumns(MappingDefinition definition, MappingEntity entity) =>
        entity.Filters.Select(filter => filter.Column)
            .Concat(RulesOf(definition, entity).SelectMany(field => field.Rule.Arguments).Select(argument => argument.SourceColumn).OfType<string>())
            .Concat(new[] { CreatorColumn(definition, entity) }.OfType<string>());

    /// <summary>The mapped row, or null when a filter leaves <paramref name="row"/> out.</summary>
    public IReadOnlyDictionary<string, object?>? Map(ExtractedRow row)
    {
        _in++;
        if (!_entity.Filters.All(filter => Takes(filter, row)))
        {
            return null;
        }

        var mapped = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [MappedRowMembers.Entity] = _entity.Name,
            [MappedRowMembers.Set] = Set.Key,
            [MappedRowMembers.Row] = row.RowNumber,
        };
        if (_creatorColumn is not null)
        {
            var creator = row.Values.GetValueOrDefault(_creatorColumn);
            mapped[MappedRowMembers.Creator] = creator;
            var answer = _users.CreatorOf(creator);
            mapped[MappedRowMembers.CreatorId] = answer.UserId?.ToString("D"); // ADR-044: bare and lower case
            if (answer.UserId is null)
            {
                mapped[MappedRowMembers.CreatorCode] = answer.Reason;
            }
        }

        var failed = false;
        foreach (var (field, function) in _rules)
        {
            failed |= !Apply(field, function, row, mapped);
        }

        _mapped++;
        _withFieldError += failed ? 1 : 0;
        return mapped;
    }

    /// <summary>Puts the field's members into <paramref name="mapped"/>.</summary>
    /// <returns>False when the field could not be mapped.</returns>
    private static bool Apply(FieldRule field, ITransformFunction function, ExtractedRow row, Dictionary<string, object?> mapped)
    {
        object?[] arguments = [.. field.Rule.Arguments.Select(argument => argument.SourceColumn is { } column ? row.Values.GetValueOrDefault(column) : argument.Constant)];
        var result = function.Apply(arguments);
        var isPerson = field.Rule.Function == UserRefFunction.FunctionName;
        if (isPerson)
        {
            mapped[MappedRowMembers.User(field.Column)] = arguments[0];
        }

        if (result.ErrorCode is { } code)
        {
            mapped[MappedRowMembers.Error(field.Column)] = code;
            return false;
        }

        if (isPerson && result.Value is not null)
        {
            mapped[MappedRowMembers.UserKind(field.Column)] = result.Value is Guid ? MappedRowMembers.ContactKind : MappedRowMembers.ParentKind;
        }

        if (result.RuleDetail is { } rule)
        {
            mapped[MappedRowMembers.Rule(field.Column)] = rule;
        }

        mapped[field.Column] = result.Value is Guid id ? id.ToString("D") : result.Value; // a staged row takes no Guid
        return true;
    }

    private static bool Takes(SourceFilter filter, ExtractedRow row)
    {
        var value = TransformValues.Trimmed(row.Values.GetValueOrDefault(filter.Column)) ?? string.Empty;
        return filter.In?.Contains(value, StringComparer.Ordinal) != false && filter.NotIn?.Contains(value, StringComparer.Ordinal) != true;
    }

    /// <summary>The entity's fields and the lookups its relationships fill, in column order. The loader refuses two rules for one column.</summary>
    private static IEnumerable<FieldRule> RulesOf(MappingDefinition definition, MappingEntity entity) =>
        entity.Fields
            .Concat(definition.Relationships.Where(relationship => relationship.Entity == entity.Name)
                .Select(relationship => new FieldRule(relationship.Lookup, relationship.Rule)))
            .OrderBy(field => field.Column, StringComparer.Ordinal);

    private static string? CreatorColumn(MappingDefinition definition, MappingEntity entity) => definition.Users?.Creators.GetValueOrDefault(entity.Name);
}
