using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// spaarke-rules-engine-r1 task 405h: gives a stored engine row of a test the seal of its own id and stamps, as the engine's create does. A test's row
/// factory calls it last; a test that changes a stamp afterwards calls it again when the row is meant to be the engine's own, and leaves it out when the row
/// is meant to be one that no longer matches. A fake store never seals a row by itself.
/// </summary>
internal static class EngineSeals
{
    /// <summary>Puts the row's own seal on it. The row must have its id and its stamps.</summary>
    internal static Entity Sealed(this Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        row[EngineEventColumns.EngineSeal] = Of(row);
        return row;
    }

    /// <summary>The seal of a row's own id and stamps.</summary>
    internal static string Of(Entity row) =>
        EventSeal.Compute(VerifiedEngineRow.ValuesOf(row, null) ?? throw new InvalidOperationException("The test row holds a stamp of the wrong type."));

    /// <summary>The verified row the engine works on, for a test that calls a method taking one. Throws with the reason when the row is not verified.</summary>
    internal static VerifiedEngineRow Verified(this Entity row, Guid app)
    {
        var verdict = EngineRowSeal.Verify(row, app);
        return verdict.Verified ?? throw new InvalidOperationException($"The test row is not verified: {verdict.Reason}.");
    }
}
