using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// <c>user_ref(column)</c>: the person the source user in the column is, for a lookup to a contact. A missing or blank value gives null.
/// Otherwise the value is <see cref="UserOutcome.Value"/>: a contact's id, or the source key of a contact. A user the run cannot take
/// fails the row's field with its code. <see cref="UsersMapResolver.PrepareAsync"/> comes first.
/// </summary>
internal sealed class UserRefFunction(UsersMapResolver users, UserMapCounts counts) : ITransformFunction
{
    public const string FunctionName = "user_ref";

    public string Name => FunctionName;

    public int MinArguments => 1;

    public int? MaxArguments => 1;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments) =>
        TransformValues.IsNoColumn(arguments, 0, out var reason) ? [reason] : [];

    public TransformResult Apply(IReadOnlyList<object?> arguments)
    {
        if (TransformValues.Trimmed(arguments[0]) is not { } source)
        {
            return TransformResult.Of(null);
        }

        var outcome = users.Find(source);
        if (outcome is { Code: null })
        {
            return TransformResult.Of(outcome.Value);
        }

        var code = outcome?.Code ?? UserCodes.Unmapped;
        counts.Add(source, code);
        return TransformResult.Failed(code, UserCodes.Reason(code));
    }
}
