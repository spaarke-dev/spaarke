using System.Buffers;
using System.Text;
using System.Text.Json;
using Spaarke.Rules.Canonical;

namespace Spaarke.Rules.Plans;

/// <summary>
/// The deterministic id of an intent (FR-03, FR-17): the SHA-256 of the canonical JSON of the source Action, the rule key, the rule
/// version, the intent kind and the member key, written <c>sha256:</c> and 64 lowercase hex digits (71 characters). The executor
/// keys its atomic claim on it (<c>sprk_intentkey</c>, tasks 300 and 402), so a re-delivered job claims the same intents.
/// </summary>
/// <remarks>
/// <para><b>No clock, no new GUID, no randomness.</b> The same five values give the same id in every process, on every host and
/// under every culture. A different source Action, rule key, version, kind or member key gives a different id.</para>
/// <para><b>One hasher.</b> The hash is <see cref="ContentHash.OfCanonicalBytes"/> over <see cref="CanonicalJson"/> bytes
/// (task 101); nothing here hashes by itself.</para>
/// <para><b>The kind is part of the input</b> (the brief names source Action, rule key, version and member key): one member may
/// create a Task and also notify a role, and the two must not share a claim. Two intents of the same kind from one rule for one
/// member must still be told apart by their member key; <see cref="OutcomePlan.Validate"/> refuses a plan that repeats an id.</para>
/// <para><b>No normalisation.</b> The values are taken as written (ordinal, case-sensitive, no trimming). A rule key
/// <c>US-PAT-OA</c> and <c>us-pat-oa</c> are two keys.</para>
/// </remarks>
public static class IntentId
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The hashing scheme, part of the hashed text, so a later scheme cannot collide with this one.</summary>
    public const string Scheme = "spaarke.rules.intent-id/1";

    /// <summary>The intent id for the given source Action, rule version, kind and member key.</summary>
    /// <param name="sourceActionId">The id of the Action that triggered the run, as the host knows it (opaque to the core).</param>
    /// <param name="ruleKey">The rule key.</param>
    /// <param name="ruleVersion">The rule version (1 or more).</param>
    /// <param name="kind">The intent kind.</param>
    /// <param name="memberKey">The member key, or the key the outcome is known by (see <see cref="PlanIntent.MemberKey"/>).</param>
    /// <exception cref="ArgumentException">A text is empty or blank, or holds a lone surrogate.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The version is below 1, or the kind is not an <see cref="IntentKind"/>.</exception>
    public static string Compute(string sourceActionId, string ruleKey, int ruleVersion, IntentKind kind, string memberKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceActionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(memberKey);
        ArgumentOutOfRangeException.ThrowIfLessThan(ruleVersion, 1);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not an intent kind.");
        }

        // Utf8JsonWriter would quietly write U+FFFD for a lone surrogate, so two different texts would share an id.
        RequireWellFormed(sourceActionId, nameof(sourceActionId));
        RequireWellFormed(ruleKey, nameof(ruleKey));
        RequireWellFormed(memberKey, nameof(memberKey));

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("kind", kind.ToString());
            writer.WriteString("memberKey", memberKey);
            writer.WriteString("ruleKey", ruleKey);
            writer.WriteNumber("ruleVersion", ruleVersion);
            writer.WriteString("scheme", Scheme);
            writer.WriteString("sourceAction", sourceActionId);
            writer.WriteEndObject();
        }

        return ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(buffer.WrittenMemory));
    }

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

    /// <summary>The intent id for an intent of <paramref name="kind"/> from <paramref name="rule"/>, for the source Action.</summary>
    public static string Compute(string sourceActionId, PlanRuleReference rule, IntentKind kind, string memberKey)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return Compute(sourceActionId, rule.RuleKey, rule.Version, kind, memberKey);
    }
}
