using System.Text;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Infrastructure.Exceptions;

namespace Sprk.Bff.Api.Services.Ai.Sessions;

/// <summary>What a save of a session's open tabs makes of the tabs already stored.</summary>
/// <remarks>
/// <para>A stored unsaved draft is removed only when its tab is named in <c>closedTabIds</c> or <c>discardedDraftTabIds</c>. A
/// save that leaves its tab out keeps the tab. A save that puts something else under its tab id keeps the draft in a held tab of
/// its own: tab ids are numbered per browser window, so two windows can use one id for different content. A save that returns
/// the tab without its text, or empty, keeps the draft with everything it belongs to (<see cref="SessionTabContentRules.WithDraftOf"/>).</para>
/// <para>A stored tab without an unsaved draft was closed when a save leaves it out, with two exceptions, in which
/// <c>closedTabIds</c> has to name it: a return withheld it from a browser (<see cref="StoredWorkspaceTab.Withheld"/>), or the save
/// says with <c>knownTabIds</c> which stored tabs its browser window knows and this one is not among them, so another window added
/// it. A save without <c>knownTabIds</c> knows every stored tab.</para>
/// </remarks>
internal static partial class SessionTabMerge
{
    /// <summary>The largest unsaved draft text a save accepts (UTF-8 bytes). A larger one that is already stored stays valid.</summary>
    internal const int MaxDraftHtmlBytes = 512 * 1024;

    /// <summary>The most tabs one save may add to the stored ones.</summary>
    internal const int MaxNewTabs = 50;

    /// <summary>The stable error code of a save whose draft text is larger than <see cref="MaxDraftHtmlBytes"/>.</summary>
    internal const string DraftTooLargeCode = "session.tab-draft-too-large";

    /// <summary>The stable error code of a save that adds more than <see cref="MaxNewTabs"/> tabs.</summary>
    internal const string TooManyTabsCode = "session.too-many-tabs";

    /// <summary>The stable error code of a save with a draft whose document or Analysis is named by something that is not an id.</summary>
    internal const string ReferenceInvalidCode = "session.tab-reference-invalid";

    /// <summary>The tabs to store.</summary>
    /// <param name="stored">The tabs stored now.</param>
    /// <param name="sent">The tabs of the save, as sent.</param>
    /// <param name="closedTabIds">Tabs the person closed.</param>
    /// <param name="discardedDraftTabIds">Tabs whose stored draft the person discarded, or saved as a document.</param>
    /// <param name="knownTabIds">The stored tabs the saving window has received or saved, or null when it does not say.</param>
    /// <exception cref="SdapProblemException">
    /// <see cref="DraftTooLargeCode"/> (413), <see cref="TooManyTabsCode"/> (400) or <see cref="ReferenceInvalidCode"/> (400):
    /// nothing of the save is stored.
    /// </exception>
    internal static List<StoredWorkspaceTab> Merge(
        IReadOnlyList<StoredWorkspaceTab> stored,
        IReadOnlyList<StoredWorkspaceTab> sent,
        IReadOnlyCollection<string>? closedTabIds = null,
        IReadOnlyCollection<string>? discardedDraftTabIds = null,
        IReadOnlyCollection<string>? knownTabIds = null)
    {
        EnsureNewTabCount(stored, sent);
        var storedDrafts = stored.Select(SessionTabContentRules.DraftHtmlOf).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var usedIds = stored.Concat(sent).Select(tab => tab.Id).ToHashSet(StringComparer.Ordinal);
        var absent = stored.ToList();
        var result = new List<StoredWorkspaceTab>(sent.Count);
        var displaced = new List<StoredWorkspaceTab>();
        foreach (var tab in sent)
        {
            var before = absent.Find(candidate => candidate.Id == tab.Id);
            if (before is not null)
            {
                absent.Remove(before);
                before = closedTabIds?.Contains(tab.Id) == true ? null : before;
            }

            var saved = SessionTabContentRules.ForSave(tab);
            if (saved is null)
            {
                // A type without a row is not stored. What was stored under the same id is not replaced by it.
                if (before is not null)
                {
                    result.Add(before);
                }

                continue;
            }

            EnsureDraftReferences(tab, saved);
            EnsureDraftSize(saved, storedDrafts);
            if (before is not null && discardedDraftTabIds?.Contains(tab.Id) == true)
            {
                var (left, withoutDraft) = Discard(before, saved);
                (before, saved) = (left, withoutDraft);
            }

            if (before is null)
            {
                result.Add(saved);
            }
            else if (MergeTab(before, saved) is { } merged)
            {
                result.Add(merged);
            }
            else
            {
                result.Add(saved);
                displaced.Add(before);
            }
        }

        foreach (var tab in absent.Where(tab => closedTabIds?.Contains(tab.Id) != true))
        {
            var kept = discardedDraftTabIds?.Contains(tab.Id) == true ? SessionTabContentRules.WithoutDraftHtml(tab) : tab;
            var holdsDraft = SessionTabContentRules.DraftHtmlOf(kept) is not null;
            if (holdsDraft ? !IsHeldIn(result, kept) : kept.Withheld is not null || knownTabIds?.Contains(kept.Id) == false)
            {
                result.Add(result.Exists(other => other.Id == kept.Id) ? kept with { Id = HeldId(kept.Id, usedIds) } : kept);
            }
        }

        foreach (var tab in displaced.Where(tab => !IsHeldIn(result, tab)))
        {
            result.Add(tab with { Id = HeldId(tab.Id, usedIds) });
        }

        return result;
    }

    /// <summary>
    /// The one tab that both make, or null when <paramref name="saved"/> is something else than the draft in
    /// <paramref name="before"/>: then both stay.
    /// </summary>
    private static StoredWorkspaceTab? MergeTab(StoredWorkspaceTab before, StoredWorkspaceTab saved)
    {
        var draft = SessionTabContentRules.DraftHtmlOf(saved);
        var draftBefore = SessionTabContentRules.DraftHtmlOf(before);
        if (draftBefore is null)
        {
            // An empty tab for one that was withheld is the empty tab a browser was given.
            var isTheEmptyTab = before.Withheld is not null && before.WidgetType == saved.WidgetType
                && draft is null && !SessionTabContentRules.NamesSomethingToOpen(saved);
            return isTheEmptyTab ? before : saved;
        }

        if ((draft ?? draftBefore) != draftBefore || SessionTabContentRules.NamesSomethingElse(saved, before))
        {
            return null;
        }

        return saved.WidgetData is null ? before : SessionTabContentRules.WithDraftOf(saved, before, keepNewAnalysis: draft is not null);
    }

    /// <summary>
    /// Both tabs without the discarded draft. The stored one is null when nothing to open is left in it: there is nothing to keep.
    /// </summary>
    private static (StoredWorkspaceTab? Before, StoredWorkspaceTab Saved) Discard(StoredWorkspaceTab before, StoredWorkspaceTab saved)
    {
        var html = SessionTabContentRules.DraftHtmlOf(before);
        var left = SessionTabContentRules.WithoutDraftHtml(before);
        return (
            SessionTabContentRules.NamesSomethingToOpen(left) ? left : null,
            html is not null && SessionTabContentRules.DraftHtmlOf(saved) == html ? SessionTabContentRules.WithoutDraftHtml(saved) : saved);
    }

    private static bool IsHeldIn(List<StoredWorkspaceTab> tabs, StoredWorkspaceTab draft) =>
        tabs.Exists(tab => SessionTabContentRules.HoldTheSameDraft(tab, draft));

    /// <summary>An id no stored or sent tab has, for a draft that moves to a tab of its own.</summary>
    private static string HeldId(string id, HashSet<string> usedIds)
    {
        var ownId = HeldSuffix().Replace(id, string.Empty);
        var n = 1;
        while (!usedIds.Add($"{ownId}-held{n}"))
        {
            n++;
        }

        return $"{ownId}-held{n}";
    }

    [GeneratedRegex(@"-held[0-9]+\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeldSuffix();

    private static void EnsureNewTabCount(IReadOnlyList<StoredWorkspaceTab> stored, IReadOnlyList<StoredWorkspaceTab> sent)
    {
        var added = sent.Select(tab => tab.Id).Except(stored.Select(tab => tab.Id), StringComparer.Ordinal).Count();
        if (added > MaxNewTabs)
        {
            throw new SdapProblemException(
                TooManyTabsCode,
                "Too many tabs",
                $"A save cannot add more than {MaxNewTabs} tabs. It adds {added}. Nothing of this save was stored.",
                StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>A draft is stored only with the document and the Analysis it names: they decide who gets it back.</summary>
    private static void EnsureDraftReferences(StoredWorkspaceTab sent, StoredWorkspaceTab saved)
    {
        if (SessionTabContentRules.ComposeOf(sent) is not { DraftHtml: not null } named
            || SessionTabContentRules.ComposeOf(saved) is not { } kept
            || (named.NamesAnalysis == kept.NamesAnalysis && named.NamesDocument == kept.NamesDocument))
        {
            return;
        }

        throw new SdapProblemException(
            ReferenceInvalidCode,
            "Invalid reference",
            "An unsaved draft names a document or an Analysis by something that is not an id. Nothing of this save was stored.",
            StatusCodes.Status400BadRequest);
    }

    private static void EnsureDraftSize(StoredWorkspaceTab saved, HashSet<string> storedDrafts)
    {
        if (SessionTabContentRules.DraftHtmlOf(saved) is not { } html
            || Encoding.UTF8.GetByteCount(html) <= MaxDraftHtmlBytes
            || storedDrafts.Contains(html))
        {
            return;
        }

        throw new SdapProblemException(
            DraftTooLargeCode,
            "Draft too large",
            "An unsaved draft is too large to keep with the open tabs. Save it as a document. Nothing of this save was stored.",
            StatusCodes.Status413PayloadTooLarge);
    }
}
