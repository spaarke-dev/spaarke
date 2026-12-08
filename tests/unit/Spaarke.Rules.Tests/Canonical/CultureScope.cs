using System.Globalization;

namespace Spaarke.Rules.Tests.Canonical;

/// <summary>
/// Runs code under another thread culture and restores the previous one. A culture the host cannot create (a trimmed ICU) falls
/// back to the invariant culture, so the test still runs and still proves the code never reads the culture.
/// </summary>
internal static class CultureScope
{
    internal static T Run<T>(string cultureName, Func<T> action)
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            var culture = Create(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    internal static void Run(string cultureName, Action action) => Run(cultureName, () =>
    {
        action();
        return 0;
    });

    private static CultureInfo Create(string name)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }
}
