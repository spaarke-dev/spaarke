using System.Reflection;

namespace Spaarke.ArchTests;

/// <summary>
/// The compiled onboarding job (<c>src/server/services/Sprk.Onboarding.Job</c>), for the compiled scans whose rule holds for every host that
/// writes to Dataverse. The job cannot reference the BFF (<see cref="LayerDependencyTests"/>), so a rule about a BFF type does not list it.
/// </summary>
internal static class OnboardingJobHostAssembly
{
    internal static readonly Assembly Value = Assembly.Load("Sprk.Onboarding.Job");
}
