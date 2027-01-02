using System.Security.Cryptography;
using System.Text;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>A workflow run's arguments as its run record holds them.</summary>
internal static class DurableRunArguments
{
    /// <summary>
    /// The arguments of <paramref name="input"/> under the workflow's declaration, or <see langword="null"/> when they do not fit it: an argument
    /// that is not declared, is stored as another type or is out of range, or a required one that is missing.
    /// </summary>
    internal static RunArguments? From(RunInputInFull input, RunArgumentSchema schema)
    {
        if (input.Arguments.Any(a => !schema.TryGet(a.Key, out var declared) || declared.Type != a.Value.Type))
        {
            return null;
        }

        var validation = RunArgumentValidator.Validate(
            schema, RunArguments.FromStringMap(input.Arguments.ToDictionary(a => a.Key, a => a.Value.Value, StringComparer.Ordinal)));
        return validation.IsValid ? validation.Arguments : null;
    }

    /// <summary>The hash a run keeps of <paramref name="arguments"/>: the same values under the same names give the same hash.</summary>
    internal static string HashOf(RunArguments arguments) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(arguments.ToArgumentsJson())));
}
