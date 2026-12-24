// specialist-legal-agents-contracts-r2 task 014 part B (additive to the run store; agreed with spaarkeai-mcp-bff-api-r2 and
// consolidation-r1, notes/decisions.md 2026-12-08): the name of the node-run row that records one engine-job dispatch.

using System.Globalization;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Ai.PlaybookRuns;

/// <summary>
/// The one builder and parser of the name of an engine-dispatch row on <c>sprk_playbooknoderun</c>: <c>engine:{operation}@{attempt}</c>
/// (ASCII <c>@</c>), for example <c>engine:library-grid@1</c>. The row stands for one dispatch of the engine job from a contract review
/// run; <c>Sequence</c> carries the attempt.
/// </summary>
/// <remarks>
/// <para><b>One exclusion rule, in one place</b> (<see cref="IsEngineRow"/>). Stored-run reads (<c>GetOwnedRunAsync</c>: the node view,
/// <c>GetMetrics</c>, <c>ToStatus.CurrentNodeId</c>, <c>ToDetail.NodeDetails</c>, and with them every MCP run tool) never see an engine
/// row in any state. The rule is a contract-agent name prefix (<c>engine:</c> for a dispatch row or its continuation marker,
/// <see cref="PositionOutcomeRowName.Prefix"/> for a general contract review's position outcome, <see cref="RedlineChangeRowName.Prefix"/> for a
/// redline summary's change rows) AND no <c>sprk_playbooknodeid</c>: such a
/// row is written with no node and no action, and a row of a real playbook node always has its node, so the rule cannot exclude a
/// legitimate existing row even if a playbook node were named like this. (A name prefix alone could; "no node" alone would also match
/// an Action run's rows, which the playbook-run reads never return because such a run has no playbook.) The review's own read
/// (<c>GetOwnedReviewRunDetailAsync</c>) reads the position rows by their prefix and does not use this rule.</para>
/// <para>The lookup of a dispatch's row is always by run id + this name + status, never by the name alone (<c>sprk_name</c> is not unique
/// across runs).</para>
/// <para>ADR-015: the name carries the operation and the attempt only.</para>
/// </remarks>
public static class EngineNodeRunName
{
    /// <summary>The prefix of every engine-dispatch row name.</summary>
    public const string Prefix = "engine:";

    private const char AttemptSeparator = '@';

    private static readonly Regex OperationShape = new("^[a-z][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    /// <summary>The row name of a dispatch. An operation that is not a short lower-case token, or an attempt below 1, is an <see cref="ArgumentException"/>.</summary>
    public static string Build(string operation, int attempt)
    {
        if (operation is null || !OperationShape.IsMatch(operation))
        {
            throw new ArgumentException("An engine operation is a short lower-case token.", nameof(operation));
        }

        if (attempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(attempt), attempt, "A dispatch attempt starts at 1.");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{Prefix}{operation}{AttemptSeparator}{attempt}");
    }

    /// <summary>Reads a name written by <see cref="Build"/>; anything else (another shape, a sign, a space, a second separator) is false.</summary>
    public static bool TryParse(string? name, out string operation, out int attempt)
    {
        operation = string.Empty;
        attempt = 0;
        if (name is null || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var separator = name.LastIndexOf(AttemptSeparator);
        if (separator <= Prefix.Length || !int.TryParse(name.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedAttempt)
            || parsedAttempt < 1)
        {
            return false;
        }

        var parsedOperation = name[Prefix.Length..separator];
        if (!OperationShape.IsMatch(parsedOperation) || Build(parsedOperation, parsedAttempt) != name)
        {
            return false;
        }

        operation = parsedOperation;
        attempt = parsedAttempt;
        return true;
    }

    /// <summary>
    /// The id of the row of one dispatch: a name-based UUID (version 5 layout, SHA-256 truncated, over <c>{runId:D}|{name}</c>), so the same run and
    /// name always give the same id. A second create of the same dispatch then fails on the primary key instead of making a second row.
    /// </summary>
    public static Guid RowId(Guid runId, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{runId:D}|{name}")));
        var bytes = new byte[16];
        Array.Copy(hash, bytes, 16);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>
    /// True for a row the contract agents write to a run, never a node of it: an engine-dispatch row or its continuation marker (the
    /// <c>engine:</c> prefix), a position-outcome row (<see cref="PositionOutcomeRowName.Prefix"/>) or a redline-summary row (task 021,
    /// <see cref="RedlineChangeRowName.Prefix"/>), and no playbook node. The ONE rule every stored-run read applies (see the type remarks).
    /// </summary>
    public static bool IsEngineRow(string? name, bool hasPlaybookNode) =>
        !hasPlaybookNode && name is not null
        && (name.StartsWith(Prefix, StringComparison.Ordinal)
            || name.StartsWith(PositionOutcomeRowName.Prefix, StringComparison.Ordinal)
            || name.StartsWith(RedlineChangeRowName.Prefix, StringComparison.Ordinal)
            || name.StartsWith(KeyTermCellRowName.Prefix, StringComparison.Ordinal));
}
