using Spaarke.Rules.Model;

namespace Spaarke.Rules.SignalMap;

/// <summary>Whether a signal mapped to an Action type.</summary>
public enum SignalResolutionStatus
{
    /// <summary>The signal map placed the signal. <see cref="SignalResolution.Entry"/> is set.</summary>
    Resolved = 0,

    /// <summary>Nothing in the map placed the signal. The AI signal interpreter (outside the core) takes what is left (design 9.0, step 4).</summary>
    Unresolved = 1,
}

/// <summary>How the winning entry matched.</summary>
public enum SignalConfidence
{
    /// <summary>The whole code or form number, or the whole normalised title phrase.</summary>
    Exact = 0,

    /// <summary>A code prefix (legacy Contains patterns) or a regular-expression rule.</summary>
    Pattern = 1,
}

/// <summary>One note from the resolver. Match on <see cref="Id"/>, never on the message.</summary>
/// <param name="Id">Stable id: <c>OFFICE-REQUIRED</c>, <c>NO-SIGNAL</c>, <c>NO-MATCH</c>, <c>ENTRY-NOT-IN-FORCE</c>, <c>ENTRY-OUT-OF-SCOPE</c>, <c>PATTERN-TIMEOUT</c>, <c>PATTERN-INVALID</c>, <c>ENTRY-INVALID</c>, <c>AMBIGUOUS</c>.</param>
/// <param name="Message">Human text.</param>
/// <param name="EntryId">The signal-map entry the note is about, or null.</param>
public sealed record SignalDiagnostic(string Id, string Message, string? EntryId);

/// <summary>
/// What the signal map made of one signal. Shared by every channel and by the AI interpreter facade (task 508), so it stays small:
/// the status, the winning entry, how it matched, the trust it can earn and what went wrong.
/// </summary>
/// <param name="Entry">The matched signal-map entry (it carries the Action type code, base date and fiction, facts to extract and scope), or null when unresolved.</param>
/// <param name="Confidence">How the entry matched, or null when unresolved.</param>
/// <param name="Trust">The highest gate colour the signal can earn: the entry's cap, never above yellow for a title phrase or fingerprint, and red when ambiguous or unresolved. A channel may only lower it further (an email never earns green).</param>
/// <param name="IsAmbiguous">True when overlapping entries (CM-2) tie on every rule and differ in any effect (Action type, base date, fiction, extracted facts or trust cap). The first by entry id is returned, with <see cref="Trust"/> red, so a person decides.</param>
/// <param name="AlternativeEntryIds">The other tied entries when ambiguous, ordinal order (empty otherwise).</param>
/// <param name="Diagnostics">Notes, in a fixed order. Always set when unresolved.</param>
public sealed record SignalResolution(
    SignalMapEntry? Entry,
    SignalConfidence? Confidence,
    SignalMapTrust Trust,
    bool IsAmbiguous,
    IReadOnlyList<string> AlternativeEntryIds,
    IReadOnlyList<SignalDiagnostic> Diagnostics)
{
    /// <summary>Resolved when an entry placed the signal, otherwise unresolved.</summary>
    public SignalResolutionStatus Status => Entry is null ? SignalResolutionStatus.Unresolved : SignalResolutionStatus.Resolved;

    /// <summary>True when <see cref="Status"/> is <see cref="SignalResolutionStatus.Resolved"/>.</summary>
    public bool IsResolved => Entry is not null;

    /// <summary>The target Action type code, or null when unresolved.</summary>
    public string? ActionTypeCode => Entry?.ActionTypeCode;

    /// <summary>Nothing placed the signal; <paramref name="diagnostics"/> says why.</summary>
    public static SignalResolution Unresolved(IReadOnlyList<SignalDiagnostic> diagnostics) =>
        new(null, null, SignalMapTrust.Red, false, [], diagnostics);
}
