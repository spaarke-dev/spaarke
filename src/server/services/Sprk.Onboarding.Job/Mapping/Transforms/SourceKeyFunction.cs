using System.Security.Cryptography;
using System.Text;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>source_key(value, ...)</c>: the row's <c>sprk_sourceid</c>. One value gives itself where the bulk writer takes it as a key
/// (<see cref="SourceKey.ValidateSourceId"/>) and it is printable ASCII, otherwise the SHA-256 of it in hex. Several values always give a
/// hash, of their lengths and texts, so no two rows with other values share it. A missing value fails the row.
/// </summary>
/// <remarks>
/// <para>A value is taken without the space around it: Dataverse compares keys without regard to trailing space.</para>
/// <para>Dataverse also compares keys without regard to accents, width and case. The job runs without culture data, where
/// <see cref="SourceKey.Comparer"/> sees case only, so a value beyond ASCII is never a key itself: its hash has one spelling. Ids that
/// differ in case only are one key when they stand alone; with a constant before them (<c>[{const: x}, ID]</c>) each has a hash of its own.</para>
/// <para>The hash is of the characters as the source writes them: without culture data the runtime cannot bring a composed and a
/// decomposed accent to one form, so those are two keys.</para>
/// </remarks>
internal sealed class SourceKeyFunction : ITransformFunction
{
    public string Name => "source_key";

    public int MinArguments => 1;

    public int? MaxArguments => null;

    public IReadOnlyList<string> CheckArguments(IReadOnlyList<TransformArgument> arguments)
    {
        var reasons = new List<string>();
        if (arguments[^1].IsConstant)
        {
            reasons.Add("the last value must be a source column");
        }

        if (arguments.Any(argument => argument.IsConstant && (argument.Constant is not (string or bool or long or decimal) || TransformValues.Trimmed(argument.Constant) is null)))
        {
            reasons.Add("a constant among the values must be a single value that is not blank");
        }

        return reasons;
    }

    public TransformResult Apply(IReadOnlyList<object?> arguments) =>
        KeyOf(arguments) is { } key
            ? TransformResult.Of(key)
            : TransformResult.Failed(TransformErrorCodes.SourceKeyEmpty, "A value the row's key is made of is missing.");

    /// <summary>The key of <paramref name="values"/>, or null when one of them is missing.</summary>
    internal static string? KeyOf(IReadOnlyList<object?> values)
    {
        var texts = values.Select(TransformValues.Trimmed).ToList();
        if (texts.Contains(null))
        {
            return null;
        }

        if (texts.Count > 1)
        {
            // A line feed first: no single value starts with one, so a key of several values is never the hash of one.
            return Hash(string.Concat(texts.Select(text => $"\n{text!.Length}:{text}")));
        }

        return SourceKey.ValidateSourceId(texts[0]) is null && texts[0]!.All(c => c is >= ' ' and <= '~') ? texts[0] : Hash(texts[0]!);
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
