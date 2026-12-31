using System.Text.RegularExpressions;

namespace Spaarke.Dataverse;

/// <summary>
/// Classifiers for the Dataverse faults that mean "this environment's schema has no such column / table" (extracted from
/// <c>CommunicationService.IsMissingColumnFault</c>, task 151c-2, so the signal evaluator (ISS-064) does not add a fourth copy).
/// Each is precise on WHICH column or table the fault names: a fault about another one is not a match, because a retry or a skip
/// that is right for one column is wrong for another.
/// </summary>
public static class DataverseSchemaFaults
{
    /// <summary>Dataverse error <c>0x80041103</c> (QueryBuilderNoAttribute) as a signed 32-bit integer
    /// (<see cref="Microsoft.Xrm.Sdk.OrganizationServiceFault.ErrorCode"/>): the table has no such attribute. Locale-independent.</summary>
    public const int AttributeDoesNotExistErrorCode = unchecked((int)0x80041103);

    /// <summary>Dataverse error <c>0x80040217</c> (ObjectDoesNotExist) as a signed 32-bit integer. A table that is not there and a row
    /// that is not there both carry it, so only the message tells them apart (<see cref="IsMissingTableFault"/>).</summary>
    public const int ObjectDoesNotExistErrorCode = unchecked((int)0x80040217);

    /// <summary>The attribute Dataverse's English fault names: <c>... with Name = 'x'</c>, <c>Could not find a property named 'x'</c>
    /// or <c>An undeclared property 'x'</c>.</summary>
    private static readonly Regex NamedAttribute = new(
        @"(?:with Name = |property named |undeclared property )'(?<name>[^']+)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// True when <paramref name="ex"/> (or an inner exception) is Dataverse saying <paramref name="column"/> does not exist on the table.
    /// Two signals, either is enough, both must name the column:
    /// <list type="bullet">
    /// <item>the typed fault: a <c>FaultException&lt;OrganizationServiceFault&gt;</c> with code <c>0x80041103</c> whose message names the
    /// column (localized messages still carry the attribute name);</item>
    /// <item>the text: the message says the table has no such attribute / property ("doesn't contain attribute", "does not contain
    /// attribute / an attribute", "Could not find a property named", "Invalid property", "does not exist on type").</item>
    /// </list>
    /// When the message names the missing attribute explicitly (<c>Name = 'x'</c>, <c>property named 'x'</c>) that name must BE the column,
    /// not merely contain it: a fault for <c>sprk_mattername</c> is not one for <c>sprk_matter</c>, nor is the table's own name a column.
    /// A fault that merely mentions the column (a privilege, a bad value) is neither.
    /// </summary>
    public static bool IsMissingColumnFault(Exception? ex, string column)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            var message = e.Message;
            if (!message.Contains(column, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (NamedAttribute.Match(message) is { Success: true } named
                && !string.Equals(named.Groups["name"].Value, column, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (e is System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> fault
                && fault.Detail?.ErrorCode == AttributeDoesNotExistErrorCode)
            {
                return true;
            }

            if (message.Contains("doesn't contain attribute", StringComparison.OrdinalIgnoreCase)
                || message.Contains("does not contain attribute", StringComparison.OrdinalIgnoreCase)
                || message.Contains("does not contain an attribute", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Could not find a property named", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Invalid property", StringComparison.OrdinalIgnoreCase)
                || message.Contains("does not exist on type", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // A Web API write that binds a lookup through a navigation property the table does not declare
            // ("An undeclared property 'x' which only has property annotations in the payload ..."; Microsoft Learn,
            // "Troubleshoot Dataverse Web API client errors": an invalid navigation property name).
            if (message.Contains("An undeclared property", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="ex"/> (or an inner exception) is Dataverse saying the TABLE <paramref name="table"/> does not exist in
    /// this environment: the metadata-cache miss ("The entity with a name = 'x' ... was not found in the MetadataCache") or the Web API's
    /// "Resource not found for the segment 'x'", which quote the table's own name; or the answer of a table's metadata read, the typed
    /// fault <see cref="ObjectDoesNotExistErrorCode"/> with "Could not find an entity with name x and id ...", which does not quote it.
    /// </summary>
    public static bool IsMissingTableFault(Exception? ex, string table)
    {
        var quoted = $"'{table}'";
        // "and id" closes the name, so a longer name that begins with this one does not match.
        var metadataRead = $"Could not find an entity with name {table} and id";
        for (var e = ex; e is not null; e = e.InnerException)
        {
            var message = e.Message;
            if (e is System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault> fault
                && fault.Detail?.ErrorCode == ObjectDoesNotExistErrorCode
                && message.Contains(metadataRead, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (message.Contains(quoted, StringComparison.OrdinalIgnoreCase)
                && (message.Contains("was not found in the MetadataCache", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("Resource not found for the segment", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }
}
