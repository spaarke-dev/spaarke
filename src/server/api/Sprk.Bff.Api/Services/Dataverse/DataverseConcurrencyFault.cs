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
    /// <summary>The fault code (<see cref="Spaarke.Dataverse.DataverseServiceClientImpl.ConcurrencyVersionMismatch"/>).</summary>
    internal const int VersionMismatchCode = Spaarke.Dataverse.DataverseServiceClientImpl.ConcurrencyVersionMismatch;

    /// <summary>
    /// True for <see cref="VersionMismatchCode"/>. Delegates to the ONE detector,
    /// <see cref="Spaarke.Dataverse.DataverseServiceClientImpl.IsRowVersionMismatch"/> (uac-r2 review 2 of 064a, K): a typed fault at any depth of
    /// the exception chain and of its <c>InnerFault</c> chain, or the code or <c>ConcurrencyVersionMismatch</c> in a message, as
    /// <c>ExecuteTransactionAsync</c>'s <c>MapTransactionFailure</c> wraps it.
    /// </summary>
    internal static bool IsVersionMismatch(Exception ex) => Spaarke.Dataverse.DataverseServiceClientImpl.IsRowVersionMismatch(ex);
}
