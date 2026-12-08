using System.Buffers;
using System.Text;
using System.Text.Json;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Evaluation;

/// <summary>
/// The deterministic keys of a task block (design 6.2): the block id stamped on every member (<c>sprk_blockid</c>, text 100), and the
/// member keys of the close intents that close a closure group or the whole block. Same inputs, same keys, in every process.
/// </summary>
/// <remarks>
/// The block id is the SHA-256 of the canonical JSON of the creating Action, the rule key and the rule version, written
/// <c>sha256:</c> and 64 lowercase hex digits (71 characters), hashed the way <see cref="Plans.IntentId"/> is. One Action and one rule
/// version make one block, so a re-delivered Action stamps the same id.
/// </remarks>
public static class BlockKeys
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The hashing scheme, part of the hashed text, so a later scheme cannot collide with this one.</summary>
    public const string Scheme = "spaarke.rules.block-id/1";

    /// <summary>The block id of the block that <paramref name="ruleKey"/> version <paramref name="ruleVersion"/> creates for an Action.</summary>
    /// <exception cref="ArgumentException">A text is empty or blank, or holds a lone surrogate.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The version is below 1.</exception>
    public static string BlockId(string sourceActionId, string ruleKey, int ruleVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleKey);
        ArgumentOutOfRangeException.ThrowIfLessThan(ruleVersion, 1);
        RequireWellFormed(sourceActionId, nameof(sourceActionId));
        RequireWellFormed(ruleKey, nameof(ruleKey));

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("ruleKey", ruleKey);
            writer.WriteNumber("ruleVersion", ruleVersion);
            writer.WriteString("scheme", Scheme);
            writer.WriteString("sourceAction", sourceActionId);
            writer.WriteEndObject();
        }

        return ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(buffer.WrittenMemory));
    }

    /// <summary>
    /// The member key of the close intent for one closure group of a block: <c>{blockId}/{group}/{allOpen|earliestOpen}</c>. The
    /// plan's <c>CloseTaskIntent</c> has no block, group or target field yet (hand-off to tasks 106 and 403), so the key carries them.
    /// </summary>
    public static string ClosureGroup(string blockId, string closureGroup, RuleClosingTarget target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockId);
        ArgumentException.ThrowIfNullOrWhiteSpace(closureGroup);
        return blockId + "/" + closureGroup + "/" + (target == RuleClosingTarget.EarliestOpen ? "earliestOpen" : "allOpen");
    }

    /// <summary>The member key of the close intent that closes a whole block: <c>{blockId}/block</c>.</summary>
    public static string Block(string blockId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockId);
        return blockId + "/block";
    }

    /// <summary>
    /// The member key of the create intent of a remedy added to an open block: <c>{blockId}/{memberKey}</c> (review R3b-1). An
    /// <c>on: action</c> remedy fires in every open block of its rule version, so the block id keeps their intent ids apart. The
    /// intent's <c>BlockId</c> names the block too; a host may stamp the Task with this key or with the bare member key, and the
    /// evaluator reads either as the member (<see cref="IsMember"/>).
    /// </summary>
    public static string Remedy(string blockId, string memberKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockId);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberKey);
        return blockId + "/" + memberKey;
    }

    /// <summary>True when <paramref name="stampedKey"/>, a member key as the host recorded it in block <paramref name="blockId"/>, is the rule's member <paramref name="memberKey"/>: the bare key or its <see cref="Remedy"/> form.</summary>
    public static bool IsMember(string blockId, string? stampedKey, string memberKey) =>
        stampedKey is not null
        && (string.Equals(stampedKey, memberKey, StringComparison.Ordinal)
            || (stampedKey.Length == blockId.Length + 1 + memberKey.Length
                && stampedKey.StartsWith(blockId, StringComparison.Ordinal)
                && stampedKey[blockId.Length] == '/'
                && stampedKey.EndsWith(memberKey, StringComparison.Ordinal)));

    private static void RequireWellFormed(string text, string name)
    {
        try
        {
            StrictUtf8.GetByteCount(text);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException("The text holds a lone surrogate, which has no UTF-8 form, so no stable id.", name, ex);
        }
    }
}
