using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Compose;
using Sprk.Bff.Api.Services.Documents;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// What a person gets back of a stored chat session's open tabs and drafts: a reopened tab loads its content with the person's
/// current access.
/// </summary>
/// <remarks>
/// It asks the existing checks and holds no access rule of its own: a document through
/// <see cref="FinanceAuthorizationFilter.EvaluateCheckForCallerAsync"/> (the caller's Read and the document narrowing), an
/// Analysis through <see cref="AnalysisAuthorizationFilter.DecideAnalysisReadAsync"/>, a session document that is a stored file
/// without a record through <see cref="AiAuthorizationFilter.DecideStoredSpeDocumentReadAsync"/>. The session's owner is checked
/// by the route's <c>SessionOwnershipFilter</c>. Logs carry counts and codes only (ADR-015).
/// </remarks>
internal static class SessionContentRestore
{
    /// <summary>The caller may not read what the tab or draft belongs to, or it is gone.</summary>
    internal const string Unavailable = "unavailable";

    /// <summary>It could not be checked now, or the document's file is being moved.</summary>
    internal const string TryAgain = "try-again";

    private static readonly string[] DocumentFileColumns =
    [
        ComposeService.GraphDriveIdAttribute,
        DocumentPointerBinding.ItemIdColumn,
        DocumentPointerBinding.BoundItemIdColumn,
        DocumentContainerRelocator.RelocationLedgerColumn,
    ];

    /// <summary>The tabs to return, in stored order, and which stored tabs the browser gets in full or not.</summary>
    /// <param name="Tabs">The tabs of the response.</param>
    /// <param name="WithheldTabIds">Stored tabs that were left out or carry a <see cref="SessionTabDto.State"/>.</param>
    /// <param name="ReturnedTabIds">Stored tabs that are returned in full.</param>
    internal sealed record RestoredTabs(
        IReadOnlyList<SessionTabDto> Tabs, IReadOnlyList<string> WithheldTabIds, IReadOnlyList<string> ReturnedTabIds);

    /// <summary>The open tabs as the caller may have them now.</summary>
    internal static async Task<RestoredTabs> RestoreTabsAsync(
        HttpContext httpContext, IReadOnlyList<StoredWorkspaceTab> stored, ILogger logger, CancellationToken ct)
    {
        var tabs = new List<SessionTabDto>(stored.Count);
        var withheld = new List<string>();
        var returned = new List<string>();
        foreach (var tab in stored)
        {
            if (SessionTabContentRules.ForReturn(tab) is not { } reduced)
            {
                withheld.Add(tab.Id);
                continue;
            }

            var (content, state) = await RestoreTabAsync(httpContext, tab, reduced, logger, ct).ConfigureAwait(false);
            (state is null ? returned : withheld).Add(tab.Id);
            tabs.Add(new SessionTabDto(tab.Id, tab.WidgetType, content?.WidgetData, reduced.DisplayName, state));
        }

        return new RestoredTabs(tabs, withheld, returned);
    }

    /// <summary>
    /// The state of each compose draft of <paramref name="session"/>, by ledger key: null when the caller may have the draft.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, string?>> DecideDraftsAsync(
        HttpContext httpContext, ChatSession session, IEnumerable<SessionOutput> drafts, ILogger logger, CancellationToken ct)
    {
        var states = new Dictionary<string, string?>(StringComparer.Ordinal);
        var decided = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var draft in drafts)
        {
            var documentRef = draft.DocumentRef ?? string.Empty;
            if (!decided.TryGetValue(documentRef, out var state))
            {
                state = await DecideDraftAsync(httpContext, session, draft.DocumentRef, logger, ct).ConfigureAwait(false);
                decided[documentRef] = state;
            }

            states[draft.Key] = state;
        }

        return states;
    }

    /// <summary>The ledger rows a turn's prompt includes.</summary>
    internal static IEnumerable<SessionOutput> PromptWindowOf(IReadOnlyList<SessionOutput>? outputs) =>
        (outputs ?? []).TakeLast(ConversationContextProducer.MaxContextOutputs);

    /// <summary>
    /// The keys of the compose drafts among <paramref name="rows"/>, the ledger rows whose content is about to be used, that
    /// <see cref="DecideDraftsAsync"/> does not return to the caller now, or that could not be decided. Nothing is checked
    /// when there is no draft among them.
    /// </summary>
    /// <remarks>A shortened draft counts: it carries the beginning of the text. A retraction has no text.</remarks>
    internal static async Task<IReadOnlySet<string>> HeldBackDraftsAsync(
        HttpContext? httpContext, ChatSession session, IEnumerable<SessionOutput> rows, ILogger logger, CancellationToken ct)
    {
        var drafts = rows
            .Where(output => string.Equals(output.Disposition, ComposeDisposition.DispositionValue, StringComparison.Ordinal)
                && !ChatEndpoints.IsComposeRetraction(output))
            .ToList();
        if (drafts.Count == 0)
        {
            return new HashSet<string>();
        }

        if (httpContext is null)
        {
            logger.LogWarning("Session drafts: {Count} draft(s) could not be decided without a request and are left out", drafts.Count);
            return drafts.Select(draft => draft.Key).ToHashSet(StringComparer.Ordinal);
        }

        HashSet<string> heldBack;
        try
        {
            var states = await DecideDraftsAsync(httpContext, session, drafts, logger, ct).ConfigureAwait(false);
            heldBack = drafts.Select(draft => draft.Key).Where(key => states.GetValueOrDefault(key) is not null).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Session drafts: {Count} draft(s) could not be decided and are left out", drafts.Count);
            return drafts.Select(draft => draft.Key).ToHashSet(StringComparer.Ordinal);
        }

        if (heldBack.Count > 0)
        {
            logger.LogInformation("Session drafts: {HeldBack} of {Count} left out", heldBack.Count, drafts.Count);
        }

        return heldBack;
    }

    /// <summary><paramref name="outputs"/> with no payload in the rows of <paramref name="keys"/>.</summary>
    internal static IReadOnlyList<SessionOutput> WithoutPayloads(IReadOnlyList<SessionOutput> outputs, IReadOnlySet<string> keys) =>
        outputs.Select(output => keys.Contains(output.Key)
            ? output with { Payload = JsonSerializer.SerializeToElement<object?>(null) }
            : output).ToList();

    private static async Task<(StoredWorkspaceTab? Content, string? State)> RestoreTabAsync(
        HttpContext httpContext, StoredWorkspaceTab tab, StoredWorkspaceTab reduced, ILogger logger, CancellationToken ct)
    {
        if (SessionTabContentRules.ComposeOf(tab) is not { } compose)
        {
            return (reduced, null);
        }

        if (compose.DocumentId is { } documentId)
        {
            var (file, state) = await ReadDocumentFileAsync(httpContext, documentId, logger, ct).ConfigureAwait(false);
            return file is { } ids ? (SessionTabContentRules.WithStorageIds(reduced, ids.DriveId, ids.ItemId), null) : (null, state);
        }

        // Storage ids without a document record go back as they are: GET /api/compose/documents/{id} checks the caller itself.
        if (compose.DraftHtml is not { } html || compose.DraftIsSavedElsewhere)
        {
            return (reduced, null);
        }

        if (!compose.NamesAnalysis)
        {
            return (SessionTabContentRules.WithDraftHtml(reduced, html), null);
        }

        var verdict = compose.AnalysisId is { } analysisId
            ? await AnalysisAuthorizationFilter.DecideAnalysisReadAsync(httpContext, analysisId, logger).ConfigureAwait(false)
            : FinanceCheckVerdict.Denied;
        return StateOf(verdict) is { } refused ? (null, refused) : (SessionTabContentRules.WithDraftHtml(reduced, html), null);
    }

    /// <summary>
    /// The storage ids of a document the caller may read, from the document's own row and only when that row passes
    /// <see cref="RecordContainerResolver.ItemBindingRefusal"/>; otherwise the state of the tab.
    /// </summary>
    private static async Task<((string DriveId, string ItemId)? File, string? State)> ReadDocumentFileAsync(
        HttpContext httpContext, Guid documentId, ILogger logger, CancellationToken ct)
    {
        if (StateOf(await DecideDocumentAsync(httpContext, documentId, logger, ct).ConfigureAwait(false)) is { } refused)
        {
            return (null, refused);
        }

        try
        {
            var services = httpContext.RequestServices;
            var row = await services.GetRequiredService<IGenericEntityService>()
                .RetrieveAsync(ComposeService.DocumentLogicalName, documentId, DocumentFileColumns, ct).ConfigureAwait(false);
            var driveId = row.GetAttributeValue<string>(ComposeService.GraphDriveIdAttribute)?.Trim();
            var itemId = row.GetAttributeValue<string>(DocumentPointerBinding.ItemIdColumn)?.Trim();
            if (string.IsNullOrEmpty(driveId) || string.IsNullOrEmpty(itemId))
            {
                return (null, Unavailable);
            }

            if (services.GetRequiredService<RecordContainerResolver>().ItemBindingRefusal(row, itemId) is not null)
            {
                logger.LogWarning("Session tab restore: a document's file reference could not be verified (reason=storage_unverified)");
                return (null, Unavailable);
            }

            // A move of the file that still owes a step. An unreadable record of moves is not an answer either.
            var moves = DocumentContainerRelocator.RelocationLedger.Parse(
                row.GetAttributeValue<string>(DocumentContainerRelocator.RelocationLedgerColumn));
            return moves is null || moves.Entries.Any(entry => !entry.IsSettled) ? (null, TryAgain) : ((driveId, itemId), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return (null, Unavailable);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Session tab restore: a document row could not be read (reason=document_read_failed)");
            return (null, TryAgain);
        }
    }

    /// <summary>
    /// An output with a document: the caller's Read on it. Without a value: the session's document. An output of no document, or
    /// of a session without one: the Analysis the session is about, when there is one; otherwise the owner check stands alone.
    /// </summary>
    private static async Task<string?> DecideDraftAsync(
        HttpContext httpContext, ChatSession session, string? documentRef, ILogger logger, CancellationToken ct)
    {
        var belongsToNoDocument = documentRef == SessionLedger.NoDocument;
        var documentId = belongsToNoDocument
            ? null
            : SessionLedger.DocumentRecordOf(documentRef)
              ?? SessionLedger.DocumentRecordOf(session.DocumentId);
        if (documentId is { } id)
        {
            return StateOf(await DecideDocumentAsync(httpContext, id, logger, ct).ConfigureAwait(false));
        }

        if (!belongsToNoDocument && !string.IsNullOrWhiteSpace(session.DocumentId))
        {
            var filter = new AiAuthorizationFilter(
                httpContext.RequestServices.GetRequiredService<IAiAuthorizationService>(),
                httpContext.RequestServices.GetService<ILogger<AiAuthorizationFilter>>());
            return StateOf(await filter.DecideStoredSpeDocumentReadAsync(httpContext, session.DocumentId, session.DocumentDriveId).ConfigureAwait(false));
        }

        if (!belongsToNoDocument && SessionLedger.DocumentRecordOf(session.ActiveDocument?.SprkDocumentId) is { } activeId)
        {
            return StateOf(await DecideDocumentAsync(httpContext, activeId, logger, ct).ConfigureAwait(false));
        }

        if (session.HostContext is not { } host || !IsAnalysisHost(host.EntityType))
        {
            return null;
        }

        return Guid.TryParse(host.EntityId?.Trim(), out var analysisId) && analysisId != Guid.Empty
            ? StateOf(await AnalysisAuthorizationFilter.DecideAnalysisReadAsync(httpContext, analysisId, logger).ConfigureAwait(false))
            : Unavailable;
    }

    private static bool IsAnalysisHost(string? entityType) =>
        string.Equals(entityType?.Trim(), AiAuthorizationFilter.AnalysisHostEntityType, StringComparison.OrdinalIgnoreCase)
        || string.Equals(entityType?.Trim(), ChatSessionManager.AnalysisHostContextEntityType, StringComparison.OrdinalIgnoreCase);

    private static Task<FinanceCheckVerdict> DecideDocumentAsync(
        HttpContext httpContext, Guid documentId, ILogger logger, CancellationToken ct) =>
        FinanceAuthorizationFilter.EvaluateCheckForCallerAsync(
            httpContext,
            new FinanceAuthorizationCheck
            {
                Path = FinanceCheckPath.Document,
                EntitySetName = FinanceAuthorizationFilter.DocumentEntitySet,
                RecordId = documentId,
                Operation = "read",
                Source = "session.document",
            },
            logger, ct);

    private static string? StateOf(FinanceCheckVerdict verdict) => verdict switch
    {
        FinanceCheckVerdict.Allowed => null,
        FinanceCheckVerdict.Denied => Unavailable,
        _ => TryAgain,
    };
}
