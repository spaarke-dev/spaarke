using System.Collections.Concurrent;
using System.Text.Json;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Compose;
using Sprk.Bff.Api.Services.Documents;

namespace Sprk.Bff.Api.Api.Ai;

/// <summary>
/// What a person gets back of a stored chat session's open tabs and ledger rows: a reopened tab loads its content, and a ledger
/// row is used, with the person's current access.
/// </summary>
/// <remarks>
/// It asks the existing checks and holds no access rule of its own: a document through
/// <see cref="FinanceAuthorizationFilter.EvaluateCheckForCallerAsync"/> (the caller's Read and the document narrowing), an
/// Analysis through <see cref="AnalysisAuthorizationFilter.DecideAnalysisReadAsync"/>, a session document that is a stored file
/// without a record through <see cref="AiAuthorizationFilter.DecideStoredSpeDocumentReadAsync"/>, a matter, project, work
/// assignment or invoice through <see cref="AiAuthorizationFilter.DecideStoredRecordReadAsync"/>. The session's owner is checked by
/// the route's <c>SessionOwnershipFilter</c>. Logs carry counts and codes only (ADR-015).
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
    /// The state of each of <paramref name="rows"/>, by ledger key: null when the caller may have the row now. A row is decided by
    /// what it was stored with (<see cref="SessionOutput.DocumentRef"/>), never by what the session is about now.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, string?>> DecideRowsAsync(
        HttpContext httpContext, ChatSession session, IEnumerable<SessionOutput> rows, ILogger logger, CancellationToken ct)
    {
        var states = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            string? state = null;
            foreach (var source in SourcesOf(session, row))
            {
                state = await DecideSourceOnceAsync(httpContext, source, logger, ct).ConfigureAwait(false) ?? state;
                if (state == Unavailable)
                {
                    break;
                }
            }

            states[row.Key] = state;
        }

        return states;
    }

    /// <summary>The ledger rows a turn's prompt includes.</summary>
    internal static IEnumerable<SessionOutput> PromptWindowOf(IReadOnlyList<SessionOutput>? outputs) =>
        (outputs ?? []).TakeLast(ConversationContextProducer.MaxContextOutputs);

    /// <summary>
    /// The keys of those of <paramref name="rows"/>, the ledger rows whose content is about to be used, that the caller may not
    /// have now (<see cref="DecideRowsAsync"/>) or that could not be decided. A row that belongs to nothing needs no check. What
    /// the other rows belong to is used by the request from here on (<see cref="UseSources"/>).
    /// </summary>
    internal static async Task<IReadOnlySet<string>> HeldBackRowsAsync(
        HttpContext? httpContext, ChatSession session, IEnumerable<SessionOutput> rows, ILogger logger, CancellationToken ct)
    {
        var named = rows.Where(row => SourcesOf(session, row).Count > 0).ToList();
        if (named.Count == 0)
        {
            return new HashSet<string>();
        }

        if (httpContext is null)
        {
            logger.LogWarning("Session ledger: {Count} row(s) could not be decided without a request and are left out", named.Count);
            return named.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        }

        HashSet<string> heldBack;
        try
        {
            var states = await DecideRowsAsync(httpContext, session, named, logger, ct).ConfigureAwait(false);
            heldBack = named.Select(row => row.Key).Where(key => states.GetValueOrDefault(key) is not null).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Session ledger: {Count} row(s) could not be decided and are left out", named.Count);
            return named.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        }

        if (heldBack.Count > 0)
        {
            logger.LogInformation("Session ledger: {HeldBack} of {Count} row(s) left out", heldBack.Count, named.Count);
        }

        UseSources(httpContext, named.Where(row => !heldBack.Contains(row.Key)).SelectMany(row => SourcesOf(session, row)));
        return heldBack;
    }

    private static readonly object UsedSourcesKey = new();

    /// <summary>
    /// Records that the request uses content of <paramref name="documentRefs"/> (values of <see cref="SessionOutput.DocumentRef"/>):
    /// every ledger row it writes from here on belongs to them too.
    /// </summary>
    internal static void UseSources(HttpContext? httpContext, IEnumerable<string> documentRefs)
    {
        if (httpContext is null)
        {
            return;
        }

        lock (UsedSourcesKey)
        {
            httpContext.Items[UsedSourcesKey] =
                (httpContext.Items[UsedSourcesKey] as IReadOnlySet<string> ?? new HashSet<string>()).Concat(documentRefs)
                    .ToHashSet(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// The <see cref="SessionOutput.DocumentRef"/> of a row that the request writes now: what <paramref name="session"/> is about,
    /// with everything the request has used (<see cref="UseSources"/>). The row's content is used by the request too, because the
    /// next step of a turn gets it.
    /// </summary>
    internal static string DocumentRefOfNewRow(HttpContext? httpContext, ChatSession session)
    {
        UseSources(httpContext, [SessionLedger.DocumentRefOf(session)]);
        return UsedSourcesOf(httpContext) ?? SessionLedger.DocumentRefOf(session);
    }

    /// <summary>Everything the request has used (<see cref="UseSources"/>), as one value; null without a request or when it used nothing.</summary>
    internal static string? UsedSourcesOf(HttpContext? httpContext)
    {
        lock (UsedSourcesKey)
        {
            return httpContext?.Items[UsedSourcesKey] is IReadOnlySet<string> used ? SessionLedger.Join(used) : null;
        }
    }

    private static IReadOnlyList<string> SourcesOf(ChatSession session, SessionOutput row) =>
        SessionLedger.SourcesOf(row.DocumentRef ?? SessionLedger.DocumentRefOf(session));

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

    private static readonly object DecidedSourcesKey = new();

    /// <summary>The state of one source, decided once per request: a turn's prompt and its actions share the answer.</summary>
    private static async Task<string?> DecideSourceOnceAsync(HttpContext httpContext, string source, ILogger logger, CancellationToken ct)
    {
        ConcurrentDictionary<string, string?> decided;
        lock (DecidedSourcesKey)
        {
            if (httpContext.Items[DecidedSourcesKey] is not ConcurrentDictionary<string, string?> existing)
            {
                httpContext.Items[DecidedSourcesKey] = existing = new ConcurrentDictionary<string, string?>(StringComparer.Ordinal);
            }

            decided = existing;
        }

        if (!decided.TryGetValue(source, out var state))
        {
            decided[source] = state = await DecideSourceAsync(httpContext, source, logger, ct).ConfigureAwait(false);
        }

        return state;
    }

    /// <summary>The caller's current access to one source (<see cref="SessionLedger.DocumentRefOf"/>). One that cannot be read is held back.</summary>
    private static async Task<string?> DecideSourceAsync(HttpContext httpContext, string source, ILogger logger, CancellationToken ct)
    {
        if (SessionLedger.DocumentRecordOf(source) is { } documentId)
        {
            return StateOf(await DecideDocumentAsync(httpContext, documentId, logger, ct).ConfigureAwait(false));
        }

        if (SessionLedger.AnalysisOf(source) is { } analysisId)
        {
            return StateOf(await AnalysisAuthorizationFilter.DecideAnalysisReadAsync(httpContext, analysisId, logger).ConfigureAwait(false));
        }

        if (SessionLedger.StoredFileOf(source) is { } file)
        {
            return StateOf(await ChatContextFilter(httpContext).DecideStoredSpeDocumentReadAsync(httpContext, file.ItemId, file.DriveId).ConfigureAwait(false));
        }

        if (SessionLedger.RecordOf(source) is { } record)
        {
            return StateOf(await ChatContextFilter(httpContext).DecideStoredRecordReadAsync(httpContext, record.EntitySet, record.RecordId).ConfigureAwait(false));
        }

        logger.LogWarning("Session ledger: what a row belongs to could not be read (reason=source_unreadable)");
        return Unavailable;
    }

    private static AiAuthorizationFilter ChatContextFilter(HttpContext httpContext) => new(
        httpContext.RequestServices.GetRequiredService<IAiAuthorizationService>(),
        httpContext.RequestServices.GetService<ILogger<AiAuthorizationFilter>>());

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
