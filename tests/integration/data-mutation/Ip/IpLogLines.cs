using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>What the IP tests ask of a log line.</summary>
internal static class IpLogLines
{
    /// <summary>Whether a log line holds a year, and with it a date. An id is no date, but its digits can look like a year, so ids are left out.</summary>
    internal static bool NamesYear(string message, string year) =>
        Regex.Replace(message, "[0-9a-fA-F]{8}(-?[0-9a-fA-F]{4}){3}-?[0-9a-fA-F]{12}", string.Empty).Contains(year, StringComparison.Ordinal);
}
