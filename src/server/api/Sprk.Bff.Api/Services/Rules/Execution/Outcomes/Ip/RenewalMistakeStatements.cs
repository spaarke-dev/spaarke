using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>Whether a renewal period is stated as closed by mistake (<see cref="RenewalMistakeStatements"/>).</summary>
internal enum RenewalMistake
{
    /// <summary>It could not be read or decided. Never taken as "not stated".</summary>
    CannotTell = 0,

    /// <summary>No statement about the period's row is in force.</summary>
    NotStated,

    /// <summary>One is in force. One whose record is not trusted counts as one that is.</summary>
    Stated,
}

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rule 14a): THE one place where the engine asks whether a renewal period is stated as closed by mistake. Everything that
/// relies on a final outcome of a period's renewal row asks here first: a close of the period's Tasks, a period paid by another channel, the raises of a person's
/// close, and the correction Task.
/// </summary>
/// <remarks>
/// <para><b>Whose rule.</b> IP's: <see cref="IpClosedByMistakeReader"/> says which statements are in force, and <see cref="IpClosedByMistakeRules.IsAbout"/> which
/// row one is about. The engine makes no rule of its own. A statement about a row that was created again since is not in force for the row that is there now.</para>
/// <para><b>When it is asked.</b> Only for a row with a final outcome, which the caller has read: an open period costs no read.</para>
/// <para><b>Faults.</b> A read that fails is <see cref="RenewalMistake.CannotTell"/>, never "none". Only the caller's own cancellation is thrown.</para>
/// <para><b>Callers of the reader.</b> The engine calls it here, and in <see cref="CorrectedCompletionActions"/> for the settled ones (ArchTest <c>IpPeriodCloseCallerGuardTests</c>). Read as the application, for
/// the engine's own decisions; no statement leaves with a reason, a reference or a person.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IpClosedByMistakeReader"/>. (2) Extension: it is IP's, answers for rights
/// and throws when it cannot tell; each of the engine's callers would match the period and turn a fault into an answer on its own. (3) Cost of doing nothing: the
/// close route, the two raises and the correction Task could disagree about the same period.</para>
/// </remarks>
internal sealed class RenewalMistakeStatements(
    IpClosedByMistakeReader reader, IGenericEntityService dataverse, ILogger<RenewalMistakeStatements> logger)
{
    private readonly IpClosedByMistakeReader _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    private readonly IGenericEntityService _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
    private readonly ILogger<RenewalMistakeStatements> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>
    /// Whether <paramref name="period"/> of <paramref name="rightId"/> is stated as closed by mistake. For a caller that has read a final outcome on the period's
    /// row; an open period is never asked about.
    /// </summary>
    internal async Task<RenewalMistake> OfPeriodAsync(Guid rightId, int period, CancellationToken ct)
    {
        if (await ReadAsync(rightId, ct).ConfigureAwait(false) is not { } statements)
            return RenewalMistake.CannotTell;

        var renewal = IpRenewalRowId.RowIdOf(rightId, designItemId: null, period);
        if (statements.InForce.Any(s => s.RenewalId == renewal))
            return RenewalMistake.Stated;
        var unnamed = statements.InForce.Where(s => s.RenewalId is null).ToList();
        if (unnamed.Count == 0)
            return RenewalMistake.NotStated;

        // What these name cannot be read. IP's rule tells it from the row's own data, so the row is read as that rule needs it.
        try
        {
            var row = await IpRenewalHistorySource.ReadRowAsync(_dataverse, renewal, IpRenewalDecisionWriter.PersonCloseRowColumns, ct).ConfigureAwait(false);
            if (row is null)
                return RenewalMistake.CannotTell;
            var stored = IpRenewalDecisionWriter.RowOf(row);
            return unnamed.Any(s => IpClosedByMistakeRules.IsAbout(s, stored)) ? RenewalMistake.Stated : RenewalMistake.NotStated;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFault(rightId, ex);
            return RenewalMistake.CannotTell;
        }
    }

    /// <summary>
    /// Whether <paramref name="settled"/>, an entry that is not trusted, counts all the same: only the statement itself is not trusted, and it has a trusted true
    /// outcome. Then the outcome, the right and the period are the answer's; nothing of the statement is used. For every other entry it is false.
    /// </summary>
    internal static bool IsAnswered(IpSettledMistake settled)
    {
        ArgumentNullException.ThrowIfNull(settled);
        return settled.NotTrustedId == settled.StatementId && settled is { TrueOutcome: not null, AnswerId: not null };
    }

    /// <summary>Whether the statement with the Decision Record <paramref name="statementId"/> is in force.</summary>
    internal async Task<RenewalMistake> OfStatementAsync(Guid rightId, Guid statementId, CancellationToken ct) =>
        await ReadAsync(rightId, ct).ConfigureAwait(false) is not { } statements ? RenewalMistake.CannotTell
        : statements.InForce.Any(s => s.StatementId == statementId) ? RenewalMistake.Stated
        : RenewalMistake.NotStated;

    /// <summary>The right's statements, as IP's reader judges them. Null: they could not be read.</summary>
    internal async Task<IpMistakeStatements?> ReadAsync(Guid rightId, CancellationToken ct)
    {
        try
        {
            return await _reader.ReadAsync([rightId], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogFault(rightId, ex);
            return null;
        }
    }

    /// <summary>The type, never the message (ADR-015).</summary>
    private void LogFault(Guid rightId, Exception ex) =>
        _logger.LogWarning("[RULES-MISTAKE] Right {RightId}: whether a renewal period is stated as closed by mistake could not be read ({ExceptionType}).",
            rightId, ex.GetType().Name);
}
