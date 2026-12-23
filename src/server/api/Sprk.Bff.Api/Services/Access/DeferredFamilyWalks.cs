namespace Sprk.Bff.Api.Services.Access;

/// <summary>
/// spaarkeai-word-add-in-r1 task 166: the documents ONE change of a communication's filing re-filed without walking what is filed
/// under them for the External Collaborators team's shares, because the walk of the communication's own family, made at the end of
/// the same change, starts from them too. One instance per call of
/// <c>CommunicationEndpoints.RefileCommunicationAsync</c>, handed down the re-file explicitly; never kept past it.
/// </summary>
/// <remarks>
/// <para><b>Without a fault, waiting here leaves no removal behind this change.</b> A document is added only when it is
/// shared with nobody and the re-stamp just before listed what is filed under it and found nothing (<see cref="SecureChildReconciler"/>), so on the document
/// itself only a grant waits. The re-stamp does not read every table (file versions, for one), so a row under it can hold a share
/// that must come off; the later walk removes it, and walks each document on its own when the shared walk stopped at its row cap.
/// After a fault such a removal can wait for the two-minute share job.</para>
/// <para><b>Never lost.</b> The walk after the communication's re-file takes them (<see cref="TakeAll"/>); whatever is still here
/// when the handler ends, by any path, is walked in its <c>finally</c>
/// (<see cref="SecureChildReconciler.WalkDeferredFamiliesAsync"/>). Known limit: a row filed under such a document in a table the
/// re-stamp does not read is corrected at that walk, or by the two-minute share job when the process stops in between.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: none; the walk's starting rows are one table and id. Extension:
/// the synchronizer already walks several starting rows (<see cref="ExternalTeamShareSynchronizer.SyncFamiliesAsync"/>); this only
/// carries them. Cost of doing nothing: every document's family is walked twice in one change, about 23 Dataverse reads each.</para>
/// </remarks>
internal sealed class DeferredFamilyWalks
{
    private readonly List<(string Table, Guid Id)> _rows = [];

    /// <summary>Adds a row once, however often the change files it again before the walk.</summary>
    public void Add(string table, Guid id)
    {
        if (!_rows.Contains((table, id)))
            _rows.Add((table, id));
    }

    /// <summary>The rows added since the last call; they are the caller's to walk now.</summary>
    public IReadOnlyList<(string Table, Guid Id)> TakeAll()
    {
        var rows = _rows.ToArray();
        _rows.Clear();
        return rows;
    }
}
