// -----------------------------------------------------------------------------
// IDocumentPointerDataverseReader.cs
//
// #4203 item 2 (H9b) — the customer environment's reads behind the two document-pointer settings. Read-only: nothing here
// writes a document. Outcomes are closed unions; a failed or incomplete read is a value, never a count.
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;

/// <summary>Whether the L2 Worker can be relied on to read the copy.</summary>
public abstract record DocumentPointerAccessOutcome
{
    private DocumentPointerAccessOutcome()
    {
    }

    /// <summary>The columns are in the expected state and the Worker's own user can read them.</summary>
    public sealed record Confirmed : DocumentPointerAccessOutcome;

    /// <summary>The reads worked and the answer is no.</summary>
    public sealed record NotConfirmed(string Reason) : DocumentPointerAccessOutcome;

    /// <summary>A read got no usable answer.</summary>
    public sealed record Failure(string Diagnostic) : DocumentPointerAccessOutcome;
}

/// <summary>Result of one full pass over the documents.</summary>
public abstract record DocumentPointerCountOutcome
{
    private DocumentPointerCountOutcome()
    {
    }

    /// <summary>Every page was read.</summary>
    public sealed record Counted(DocumentPointerCounts Counts) : DocumentPointerCountOutcome;

    /// <summary>A page failed or the result was incomplete. No count is reported.</summary>
    public sealed record Failure(string Diagnostic) : DocumentPointerCountOutcome;
}

/// <summary>The reads H9b makes before it writes a setting.</summary>
public interface IDocumentPointerDataverseReader
{
    /// <summary>Confirms the columns' state and the Worker's own access to them.</summary>
    Task<DocumentPointerAccessOutcome> ConfirmAccessAsync(string environmentUrl, string tenantId, CancellationToken cancellationToken);

    /// <summary>Reads every document that has an item id, active and inactive, all pages, and compares the two values.</summary>
    Task<DocumentPointerCountOutcome> CountAsync(string environmentUrl, string tenantId, CancellationToken cancellationToken);
}
