using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>The REAL <see cref="LandingColumnProbe"/> over a stated metadata answer, for a test that builds a reader by hand.</summary>
internal static class TestLandingColumns
{
    /// <summary>An environment with the data onboarding schema.</summary>
    public static LandingColumnProbe AllPresent() => Over((_, _) => true);

    /// <summary>The probe over <paramref name="exists"/> (table, column); a throw is a metadata read that faults.</summary>
    public static LandingColumnProbe Over(Func<string, string, bool> exists) =>
        new((table, column, _) => Task.Run(() => exists(table, column)), NullLogger.Instance);
}
