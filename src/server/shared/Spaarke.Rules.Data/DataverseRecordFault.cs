using System.ServiceModel;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Rules.Data;

/// <summary>"Not there" told from "not read": the one definition, for this library and, through <c>RecordContainerResolver</c>, for the BFF.</summary>
internal static class DataverseRecordFault
{
    /// <summary>
    /// Dataverse error code <c>0x80040217 ObjectDoesNotExist</c> as a signed 32-bit integer, which is how
    /// <see cref="OrganizationServiceFault.ErrorCode"/> exposes it.
    /// </summary>
    private const int ObjectDoesNotExistErrorCode = -2147220969;

    /// <summary>
    /// Whether an exception from a Dataverse retrieve means "the row does not exist", as opposed to a
    /// transient, schema, or authorization failure. Only the former may be normalized to a 404: mapping a
    /// timeout to "not found" would turn a retryable condition into a permanent one, and the ingest path
    /// treats the 404 as permanent (it skips rather than retrying).
    ///
    /// <para><b>Typed, not substring-matched.</b> Matching <c>ex.Message</c> for "does not exist" / "was not
    /// found" fails on two counts. Dataverse fault messages are LOCALIZED, so on a non-English org the
    /// classification silently stops working and the raw fault escapes — which is the very condition the
    /// normalization exists to prevent. And it is over-broad: <i>"Attribute sprk_issecure was not found"</i>
    /// is a schema or field-level-security error, and reporting it to an operator as "the record does not
    /// exist" misdiagnoses precisely the masked-attribute case the secure_flag_unreadable refusal (task 150)
    /// fails closed on.
    /// The error code is stable and locale-independent.</para>
    ///
    /// <para><c>internal</c>, not private: the document-identity resolver (spaarkeai-word-add-in-r1 task 012)
    /// needs the same "absent vs. indeterminate" split, and a second copy of this predicate is how the two
    /// would drift.</para>
    /// </summary>
    internal static bool IsRecordNotFound(Exception ex)
        => ex is FaultException<OrganizationServiceFault> fault
           && fault.Detail?.ErrorCode == ObjectDoesNotExistErrorCode;

    /// <summary><see cref="IsRecordNotFound"/> for the exception or any exception it wraps (a service layer may wrap the fault).</summary>
    internal static bool IsRecordNotFoundInChain(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (IsRecordNotFound(current))
            {
                return true;
            }
        }

        return false;
    }
}
