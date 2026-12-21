using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// Dataverse's ConcurrencyVersionMismatch fault (<c>0x80060882</c>): a version-conditional update (<c>IfRowVersionMatches</c>) of a row that
/// changed after it was read.
/// </summary>
/// <remarks>
/// spaarke-ip-module-r1 task 064a (uac-r2 U6, "one shared detector helper, which DecisionRecordWriter uses too"): moved here from
/// <c>DecisionRecordWriter</c>'s private helper so the IP close, the renewal period writer (W3) and the renewal decision writer (W5) read a
/// mismatch the same way. Component justification (CLAUDE.md §11): (1) Existing: the private helper in <c>DecisionRecordWriter</c> (moved, not
/// copied); other private copies elsewhere are left as they are. (2) Extension: it is that helper, made shared. (3) Cost of doing nothing: W3
/// and W5 would each need a third and fourth private copy of the fault test.
/// </remarks>
internal static class DataverseConcurrencyFault
{
    /// <summary>The fault code.</summary>
    internal const int VersionMismatchCode = unchecked((int)0x80060882);

    /// <summary>True for <see cref="VersionMismatchCode"/>, by typed fault code first and the code in the message second, at any depth.</summary>
    internal static bool IsVersionMismatch(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is System.ServiceModel.FaultException<OrganizationServiceFault> fault && fault.Detail?.ErrorCode == VersionMismatchCode)
                return true;

            if (!string.IsNullOrEmpty(e.Message) && e.Message.Contains("0x80060882", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
