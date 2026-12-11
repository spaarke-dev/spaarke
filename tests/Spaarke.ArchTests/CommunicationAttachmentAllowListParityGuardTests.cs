// messaging-communication-app-r4 task 003 (FR-12) — the COMMUNICATION ATTACHMENT ALLOW-LIST PARITY GUARD.
//
// THE SITUATION IT GUARDS. `docs/standards/CHAT-ATTACHMENT-POLICY.md` names two allow-lists:
//
//   * SprkChat                  — txt, md, pdf, docx. UNCHANGED by this project.
//   * Communication attachments — the SprkChat four plus png, jpeg, gif, xlsx, pptx (email and message compose).
//
// The Communication list is enforced twice, in two languages, with no shared source:
//
//   client — EmailComposer.reducer.ts `ALLOWED_ATTACHMENT_MIME_TYPES` (`validateLocalAttachmentFile`, the pick gate)
//   server — MessageAttachmentMaterializer.cs `AllowedContentTypes` (the pre-flight / policy gate)
//
// WHY DRIFT IS A USER-VISIBLE DEFECT. A type the client accepts and the server refuses lets the user pick and upload a
// file that the send then rejects — the failure arrives AFTER the upload. A type the server accepts and the client
// refuses is a capability the user can never reach. Neither is caught by a unit test of one side alone.
//
// WHAT THIS FILE PINS:
//   1. client Communication list == server Communication list (set equality, case-insensitive: the server set is
//      OrdinalIgnoreCase).
//   2. Both equal the exact nine types the owner approved (Q3, 2026-12-07) — so a drifted pair cannot pass by drifting
//      together.
//   3. The SprkChat lists (client `ALLOWED_MIME_TYPES`, server `AllowedAttachmentContentTypes`) are still exactly the
//      four original types — widening Communication must never widen SprkChat.
//
// MAINTENANCE PROCEDURE. To add or remove a Communication type: edit BOTH constants above, update `ApprovedCommunication`
// below and the Communication table in docs/standards/CHAT-ATTACHMENT-POLICY.md, and add the type to the materializer
// and the validation tests. To change the SprkChat list, edit `ApprovedSprkChat` below together with both SprkChat gates
// and the same policy doc — it is a separate owner decision.
//
// KEEP path: tests/Spaarke.ArchTests/** (ADR-038 Amendment A1). Per tests/CLAUDE.md, the naming and setup-ratio
// heuristics do not apply; every rule carries a negative control (fires on a seeded violation) and a positive control
// (does NOT fire on the sanctioned shape). The extractor is lexical because the TypeScript half has no CLR form.

using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

public class CommunicationAttachmentAllowListParityGuardTests
{
    private const string ClientCommunicationPath =
        "src/client/shared/Spaarke.UI.Components/src/components/EmailComposer/EmailComposer.reducer.ts";

    private const string ServerCommunicationPath =
        "src/server/api/Sprk.Bff.Api/Services/Communication/MessageAttachmentMaterializer.cs";

    private const string ClientSprkChatPath =
        "src/client/shared/Spaarke.UI.Components/src/components/SprkChat/hooks/useChatFileAttachment.ts";

    private const string ServerSprkChatPath =
        "src/server/api/Sprk.Bff.Api/Api/Ai/ChatEndpoints.cs";

    private const string ClientCommunicationAnchor = "ALLOWED_ATTACHMENT_MIME_TYPES: ReadonlySet";
    private const string ServerCommunicationAnchor = "IReadOnlySet<string> AllowedContentTypes";
    private const string ClientSprkChatAnchor = "ALLOWED_MIME_TYPES: ReadonlySet";
    private const string ServerSprkChatAnchor = "HashSet<string> AllowedAttachmentContentTypes";

    private const string Txt = "text/plain";
    private const string Md = "text/markdown";
    private const string Pdf = "application/pdf";
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    /// <summary>The SprkChat list (policy doc, unchanged). Owner decision Q3 (2026-12-07) leaves it alone.</summary>
    private static readonly string[] ApprovedSprkChat = { Txt, Md, Pdf, Docx };

    /// <summary>The Communication list — exactly the owner-approved nine types (Q3, 2026-12-07; spec FR-12).</summary>
    private static readonly string[] ApprovedCommunication =
    {
        Txt, Md, Pdf, Docx,
        "image/png",
        "image/jpeg",
        "image/gif",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.presentationml.presentation",
    };

    // =================================================================================================
    // The detector, a pure function over source text — so the controls can exercise it on synthetic snippets.
    // =================================================================================================

    /// <summary>
    /// The string literals of the block (C# collection initializer or TypeScript array literal) that follows
    /// <paramref name="anchor"/>, as a case-insensitive set. Deliberately lexical: no parser in this repo reads both
    /// languages. Returns an empty set when the anchor is missing (the rules assert a minimum count so a lost anchor
    /// fails loudly rather than comparing two empty sets as equal).
    /// </summary>
    internal static IReadOnlySet<string> ExtractTypeSet(string source, string anchor)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var start = source.IndexOf(anchor, StringComparison.Ordinal);
        if (start < 0) return set;

        var open = source.IndexOfAny(new[] { '{', '[' }, start);
        if (open < 0) return set;

        var closer = source[open] == '{' ? '}' : ']';
        var close = source.IndexOf(closer, open);
        if (close < 0) return set;

        foreach (Match m in Regex.Matches(source[open..close], @"['""]([^'""]+)['""]"))
        {
            set.Add(m.Groups[1].Value);
        }

        return set;
    }

    private static string Describe(IEnumerable<string> types) =>
        string.Join(", ", types.OrderBy(t => t, StringComparer.OrdinalIgnoreCase));

    // =================================================================================================
    // THE RULES
    // =================================================================================================

    [Fact(DisplayName = "FR-12: the client and server Communication attachment allow-lists are identical")]
    public void TheClientAndServerCommunicationListsAreIdentical()
    {
        var client = ExtractTypeSet(ReadRepoFile(ClientCommunicationPath), ClientCommunicationAnchor);
        var server = ExtractTypeSet(ReadRepoFile(ServerCommunicationPath), ServerCommunicationAnchor);

        Assert.True(client.Count >= 4 && server.Count >= 4,
            $"Parsed {client.Count} client and {server.Count} server types — the extractor lost its anchor "
            + "rather than the lists shrinking. Fix the extractor, not the assertion.");

        var serverOnly = server.Except(client, StringComparer.OrdinalIgnoreCase).ToList();
        var clientOnly = client.Except(server, StringComparer.OrdinalIgnoreCase).ToList();

        Assert.True(
            serverOnly.Count == 0 && clientOnly.Count == 0,
            "The Communication attachment allow-lists diverged.\n\n"
            + "A type the CLIENT accepts and the SERVER refuses lets the user pick and upload a file that the send "
            + "then rejects, after the upload. A type only the server accepts can never be reached.\n\n"
            + $"Server-only: [{Describe(serverOnly)}]\n"
            + $"Client-only: [{Describe(clientOnly)}]\n\n"
            + "Edit BOTH `EmailComposer.reducer.ts` ALLOWED_ATTACHMENT_MIME_TYPES and "
            + "`MessageAttachmentMaterializer.AllowedContentTypes`, and docs/standards/CHAT-ATTACHMENT-POLICY.md.");
    }

    [Fact(DisplayName = "FR-12: both Communication lists are exactly the owner-approved nine types")]
    public void BothCommunicationListsAreTheApprovedNineTypes()
    {
        var approved = new HashSet<string>(ApprovedCommunication, StringComparer.OrdinalIgnoreCase);
        var client = ExtractTypeSet(ReadRepoFile(ClientCommunicationPath), ClientCommunicationAnchor);
        var server = ExtractTypeSet(ReadRepoFile(ServerCommunicationPath), ServerCommunicationAnchor);

        Assert.True(approved.SetEquals(client),
            $"Client Communication list is [{Describe(client)}]; the approved list is [{Describe(approved)}].");
        Assert.True(approved.SetEquals(server),
            $"Server Communication list is [{Describe(server)}]; the approved list is [{Describe(approved)}].");
    }

    [Fact(DisplayName = "FR-12: the SprkChat client and server allow-lists are unchanged (txt, md, pdf, docx)")]
    public void TheSprkChatListsAreUnchanged()
    {
        var approved = new HashSet<string>(ApprovedSprkChat, StringComparer.OrdinalIgnoreCase);
        var client = ExtractTypeSet(ReadRepoFile(ClientSprkChatPath), ClientSprkChatAnchor);
        var server = ExtractTypeSet(ReadRepoFile(ServerSprkChatPath), ServerSprkChatAnchor);

        Assert.True(approved.SetEquals(client),
            "The SprkChat CLIENT allow-list (`useChatFileAttachment.ts` ALLOWED_MIME_TYPES) changed. "
            + "Widening Communication attachments must not widen SprkChat (owner Q3).\n"
            + $"Found: [{Describe(client)}]; expected: [{Describe(approved)}].");
        Assert.True(approved.SetEquals(server),
            "The SprkChat SERVER allow-list (`ChatEndpoints.AllowedAttachmentContentTypes`) changed. "
            + "Widening Communication attachments must not widen SprkChat (owner Q3).\n"
            + $"Found: [{Describe(server)}]; expected: [{Describe(approved)}].");
    }

    // =================================================================================================
    // CONTROLS — a detector nobody has seen fail is a detector nobody knows works.
    // =================================================================================================

    [Fact(DisplayName = "FR-12 must-fire control: a seeded extra type on one side is seen as a difference")]
    public void MustFire_ASeededExtraTypeOnOneSideIsDetected()
    {
        var server = ExtractTypeSet(
            "internal static readonly IReadOnlySet<string> AllowedContentTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)\n"
            + "{\n    \"text/plain\",\n    \"image/png\",\n    \"application/zip\", // seeded\n};",
            ServerCommunicationAnchor);
        var client = ExtractTypeSet(
            "export const ALLOWED_ATTACHMENT_MIME_TYPES: ReadonlySet<string> = new Set([\n  'text/plain',\n  'image/png',\n]);",
            ClientCommunicationAnchor);

        Assert.Equal(3, server.Count);
        Assert.Equal(2, client.Count);
        Assert.False(server.SetEquals(client), "A seeded extra type on the server must make the sets unequal.");
        Assert.Equal(new[] { "application/zip" }, server.Except(client, StringComparer.OrdinalIgnoreCase).ToArray());

        // And the reverse: an extra type on the client only.
        var poorServer = ExtractTypeSet(
            "IReadOnlySet<string> AllowedContentTypes = new HashSet<string>() { \"text/plain\" };", ServerCommunicationAnchor);
        Assert.Single(poorServer);
        Assert.False(client.SetEquals(poorServer));
        Assert.Equal(new[] { "image/png" }, client.Except(poorServer, StringComparer.OrdinalIgnoreCase).ToArray());

        // The SprkChat pin fires when the four become five.
        var widenedChat = ExtractTypeSet(
            "export const ALLOWED_MIME_TYPES: ReadonlySet<string> = new Set(['text/plain','text/markdown','application/pdf',"
            + "'" + Docx + "','image/png']);",
            ClientSprkChatAnchor);
        Assert.False(new HashSet<string>(ApprovedSprkChat, StringComparer.OrdinalIgnoreCase).SetEquals(widenedChat));

        // A lost anchor yields an empty set, which the minimum-count assertion turns into a failure.
        Assert.Empty(ExtractTypeSet("nothing here", ClientCommunicationAnchor));
    }

    [Fact(DisplayName = "FR-12 must-not-fire control: equal sets in different order and case compare equal")]
    public void MustNotFire_EqualSetsInDifferentOrderAndCaseAreAccepted()
    {
        // The two languages spell the same set differently: double vs single quotes, order, trailing comma, a case
        // difference (the server set is OrdinalIgnoreCase), and C# trailing comments.
        var server = ExtractTypeSet(
            "internal static readonly IReadOnlySet<string> AllowedContentTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)\n"
            + "{\n    \"IMAGE/PNG\",\n    \"text/plain\", // plain\n    \"application/pdf\",\n};",
            ServerCommunicationAnchor);
        var client = ExtractTypeSet(
            "export const ALLOWED_ATTACHMENT_MIME_TYPES: ReadonlySet<string> = new Set([\n  'application/pdf',\n  'text/plain',\n  'image/png',\n]);",
            ClientCommunicationAnchor);

        Assert.True(server.SetEquals(client),
            "Equal sets written in the two languages' own idioms (order, quotes, case) must compare EQUAL.");
        Assert.Empty(server.Except(client, StringComparer.OrdinalIgnoreCase));
        Assert.Empty(client.Except(server, StringComparer.OrdinalIgnoreCase));
    }

    // =================================================================================================

    private static string ReadRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate '{relativePath}' from '{AppContext.BaseDirectory}'. The four allow-list files must stay "
            + "at their documented paths — this guard and docs/standards/CHAT-ATTACHMENT-POLICY.md name them.");
    }
}
