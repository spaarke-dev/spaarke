using System.Globalization;

namespace Spaarke.Rules.Tests.Canonical;

/// <summary>
/// Runs code under another thread culture and restores the previous one. A culture the host cannot create (a trimmed ICU, or
/// invariant globalization mode) fails the test with a clear message: falling back to the invariant culture would let a culture
/// test pass without ever running under another culture.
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
        catch (CultureNotFoundException ex)
        {
            throw new InvalidOperationException(
                "The culture '" + name + "' cannot be created on this host (ICU data trimmed, or InvariantGlobalization is on), so a test "
                + "that needs it would pass without proving anything. Install the ICU data or disable invariant globalization.",
                ex);
        }
    }
}
