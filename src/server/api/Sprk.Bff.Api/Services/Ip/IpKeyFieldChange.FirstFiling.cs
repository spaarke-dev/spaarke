using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// The first filing right of a family as a key field: what is checked of the right a person chooses. The first filing right belongs to the family. The write is the
/// person's own, in <see cref="ApplyAsync"/>; the same rule for a right that leaves its family is <see cref="FirstFilingRefusalAsync"/>.
/// </summary>
internal static partial class IpKeyFieldChange
{
    /// <summary>The column of the pointer from a family to its first filing right.</summary>
    internal const string FirstFilingColumn = "sprk_firstfilingrightid";

    /// <summary>The answer of a first filing right that belongs to another family: the whole text.</summary>
    internal const string FirstFilingOtherFamilyDetail =
        "This IP right belongs to another family, so nothing was changed. Choose a right of this family.";

    /// <summary>
    /// Whether <paramref name="right"/> can be the first filing right of <paramref name="family"/>. Read on the right is asked as the person first; only then the right's
    /// family is read as the application. A right the person can't read, one that does not exist and one that is not active have one answer, 404
    /// <see cref="IpErrorCodes.RecordNotFound"/>; the log says which it was. A right of another family is 400 <see cref="IpErrorCodes.FirstFilingOtherFamily"/>. A question to the
    /// person that got no answer is 503, a read that failed 500 <see cref="IpErrorCodes.CheckFailed"/>. <c>null</c>: it can. Nothing has been written.
    /// </summary>
    /// <remarks>Asked after the family's version was read and before the write on that version. A right that leaves the family moves that version with it
    /// (<see cref="FirstFilingRefusalAsync"/>), so the write goes by the family the right is in.</remarks>
    private static async Task<IResult?> FirstFilingChoiceRefusalAsync(
        Guid family, Guid right, IDataverseUserClient user, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        var asked = new IpCallerQuestions(user);
        var mayRead = false;
        var refusedAs = "not_readable";
        string? fault = null;
        try
        {
            var read = await asked.GetAsync($"{EntitySetByTable[IpFamilyInvariant.RightTable]}({right:D})?$select={IpFamilyInvariant.RightTable}id", ct).ConfigureAwait(false);
            mayRead = read.IsSuccess;
            if (read.StatusCode == StatusCodes.Status404NotFound)
                refusedAs = "missing";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex.GetType().Name;
        }

        if (fault is not null || asked.OneWasNotAnswered)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: whether the caller can read the first filing right was not answered; nothing was changed | RightId: {RightId} | Fault: {Fault} (traceId={TraceId})",
                family, right, fault, traceId);
            return CallerFailure(DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The caller's rights were not answered."), traceId);
        }

        if (!mayRead)
            return NotThere(refusedAs);

        Entity? row = null;
        try
        {
            row = await entities.RetrieveAsync(IpFamilyInvariant.RightTable, right, [IpFamilyInvariant.FamilyColumn, IpRenewalPeriodWriter.RightStateColumn], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            // Gone since the person read it.
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: the family of the first filing right was not read ({ExceptionType}); nothing was changed | RightId: {RightId} (traceId={TraceId})",
                family, ex.GetType().Name, right, traceId);
            return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, "A check could not be completed, so nothing was changed.", traceId);
        }

        if (row is null)
            return NotThere("missing");
        if (row.GetAttributeValue<OptionSetValue>(IpRenewalPeriodWriter.RightStateColumn)?.Value != 0)
            return NotThere("not_active");
        if (row.GetAttributeValue<EntityReference>(IpFamilyInvariant.FamilyColumn)?.Id == family)
            return null;

        logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} | RightId: {RightId} (traceId={TraceId})", family, IpErrorCodes.FirstFilingOtherFamily, right, traceId);
        return Problem(StatusCodes.Status400BadRequest, IpErrorCodes.FirstFilingOtherFamily, FirstFilingOtherFamilyDetail, traceId);

        IResult NotThere(string reason)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} | Reason: {Reason} | RightId: {RightId} (traceId={TraceId})",
                family, IpErrorCodes.RecordNotFound, reason, right, traceId);
            return RefusalResult(PreWriteRefusal.NotFound(), traceId);
        }
    }
}
