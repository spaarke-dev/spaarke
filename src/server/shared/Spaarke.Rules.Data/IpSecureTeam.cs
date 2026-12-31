using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;

namespace Spaarke.Rules.Data;

/// <summary>
/// What the BFF states about the Secure Record owner team when it starts a run: which team it is (<see cref="Team"/>), or that the environment has none
/// (<see cref="None"/>). There is no third kind, and neither can be made with a part left out: that throws <see cref="IpRunCannotStartException"/>
/// (<see cref="IpSecureTeam.NotStatedCode"/>).
/// </summary>
internal abstract class IpSecureTeamStatement
{
    private IpSecureTeamStatement()
    {
    }

    private static string Stated(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw IpSecureTeam.NotStated(what) : value;

    private static Guid Stated(Guid value, string what) =>
        value == Guid.Empty ? throw IpSecureTeam.NotStated(what) : value;

    /// <summary>The team, and the business unit it is in, each by id and by the name the BFF looked for.</summary>
    internal sealed class Team(Guid unitId, string? unitName, Guid teamId, string? teamName) : IpSecureTeamStatement
    {
        internal Guid UnitId { get; } = Stated(unitId, "the business unit's id");

        internal string UnitName { get; } = Stated(unitName, "the business unit's name");

        internal Guid TeamId { get; } = Stated(teamId, "the team's id");

        internal string TeamName { get; } = Stated(teamName, "the team's name");
    }

    /// <summary>The environment has none.</summary>
    /// <param name="unitName">The Secure Record business unit's name the BFF uses when none is configured.</param>
    /// <param name="bffHadSecureSettings">Whether the BFF had a setting for that unit or team. Null is "not stated".</param>
    internal sealed class None(string? unitName, bool? bffHadSecureSettings) : IpSecureTeamStatement
    {
        internal string UnitName { get; } = Stated(unitName, "the business unit's name");

        internal bool BffHadSecureSettings { get; } = bffHadSecureSettings ?? throw IpSecureTeam.NotStated("whether the BFF had secure settings");
    }
}

/// <summary>
/// The Secure Record owner team of the environment a run reads (task 414c). The run finds it itself, by the BFF's rule, and compares it with what the BFF stated: the
/// business unit by its name, exactly one; in it one Owner team of the stated name that is not the unit's default team.
/// </summary>
/// <remarks>
/// <para><b>"None" is one case only</b>: the BFF stated it, the BFF had no secure settings, and a completed read finds no business unit of the name. Whatever else is found, or not
/// answered, throws <see cref="IpRunCannotStartException"/>, so null always means "this environment has none" (<c>OrdinaryIpRightChain.IsOrdinary</c>).</para>
/// <para><b>After the proof.</b> The team is found over the connection of an <see cref="IpFactReadProof"/>, which proves that the run sees every business unit and every team, and the columns they are
/// found by (<see cref="UnitColumns"/>, <see cref="TeamColumns"/>).</para>
/// <para><b>The name for "none"</b> is stated too. Its default is defined in the BFF (<c>SecureRecordOwnerTeam.DefaultBusinessUnitName</c>), which this library may not
/// reference, so the BFF hands over the name it would use.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the BFF's <c>SecureChildShareSynchronizer.ResolveSecureOwnerTeamForCopyGateAsync</c>, which finds
/// the team from the BFF's configuration. Extension: this library may not reference the BFF, and a run has a statement to compare with, no configuration. Cost of doing nothing:
/// a run would take the team from its input unchecked. A test holds the two to the same answer over the same rows.</para>
/// </remarks>
internal static class IpSecureTeam
{
    /// <summary>The statement, or a part of it, is not there.</summary>
    internal const string NotStatedCode = "ip_run_secure_team.not_stated";

    /// <summary>Stated: none. But the BFF had secure settings.</summary>
    internal const string NoneButSettingsCode = "ip_run_secure_team.none_but_settings";

    /// <summary>Stated: none. But a business unit of the name is there.</summary>
    internal const string NoneButFoundCode = "ip_run_secure_team.none_but_found";

    /// <summary>No business unit has the stated name.</summary>
    internal const string UnitNotFoundCode = "ip_run_secure_team.unit_not_found";

    /// <summary>More than one business unit has the stated name.</summary>
    internal const string SeveralUnitsCode = "ip_run_secure_team.several_units";

    /// <summary>The business unit of the stated name is another than the stated one.</summary>
    internal const string OtherUnitCode = "ip_run_secure_team.other_unit";

    /// <summary>The business unit has no such team.</summary>
    internal const string TeamNotFoundCode = "ip_run_secure_team.team_not_found";

    /// <summary>The business unit has more than one such team.</summary>
    internal const string SeveralTeamsCode = "ip_run_secure_team.several_teams";

    /// <summary>The team that was found is another than the stated one.</summary>
    internal const string OtherTeamCode = "ip_run_secure_team.other_team";

    /// <summary>A read failed, or its answer was not whole.</summary>
    internal const string NotAnsweredCode = "ip_run_secure_team.not_answered";

    internal const string UnitTable = "businessunit";
    internal const string TeamTable = "team";
    private const string NameColumn = "name";
    private const string UnitColumn = "businessunitid";
    private const string TeamTypeColumn = "teamtype";
    private const string IsDefaultColumn = "isdefault";

    /// <summary><c>team.teamtype</c> of an Owner team.</summary>
    private const int OwnerTeamType = 0;

    /// <summary>The columns a business unit is found by.</summary>
    internal static IReadOnlyList<string> UnitColumns => [NameColumn];

    /// <summary>The columns the team is found by.</summary>
    internal static IReadOnlyList<string> TeamColumns => [UnitColumn, NameColumn, TeamTypeColumn, IsDefaultColumn];

    /// <summary>The team's id; null only for an environment that has none (remarks).</summary>
    /// <param name="proof">The run's proof; the team is read over its connection.</param>
    /// <param name="statement">What the BFF stated.</param>
    /// <param name="ct">The caller's own cancellation; it is handed on as such.</param>
    /// <exception cref="IpRunCannotStartException">Everything else.</exception>
    internal static async Task<Guid?> FindAsync(IpFactReadProof proof, IpSecureTeamStatement statement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proof);
        var entities = proof.Entities;
        if (statement is IpSecureTeamStatement.None none)
        {
            if (none.BffHadSecureSettings)
                throw new IpRunCannotStartException(NoneButSettingsCode, "no Secure Record owner team is stated, and the BFF had secure settings.");
            return await UnitsAsync(entities, none.UnitName, ct).ConfigureAwait(false) is []
                ? null
                : throw new IpRunCannotStartException(NoneButFoundCode, "no Secure Record owner team is stated, and the business unit is there.");
        }

        if (statement is not IpSecureTeamStatement.Team stated)
            throw NotStated("the Secure Record owner team");

        var unit = One(await UnitsAsync(entities, stated.UnitName, ct).ConfigureAwait(false), stated.UnitId, UnitTable, UnitNotFoundCode, SeveralUnitsCode, OtherUnitCode);

        var query = new QueryExpression(TeamTable) { ColumnSet = new ColumnSet([.. TeamColumns]) };
        query.Criteria.AddCondition(UnitColumn, ConditionOperator.Equal, unit);
        query.Criteria.AddCondition(NameColumn, ConditionOperator.Equal, stated.TeamName);
        query.Criteria.AddCondition(TeamTypeColumn, ConditionOperator.Equal, OwnerTeamType);
        query.Criteria.AddCondition(IsDefaultColumn, ConditionOperator.Equal, false);
        return One(await FirstTwoAsync(entities, query, ct).ConfigureAwait(false), stated.TeamId, TeamTable, TeamNotFoundCode, SeveralTeamsCode, OtherTeamCode);
    }

    /// <summary>The failure of a statement that leaves <paramref name="what"/> out.</summary>
    internal static IpRunCannotStartException NotStated(string what) => new(NotStatedCode, $"{what} is not stated.");

    private static Task<IReadOnlyList<Guid>> UnitsAsync(IGenericEntityService entities, string name, CancellationToken ct)
    {
        var query = new QueryExpression(UnitTable) { ColumnSet = new ColumnSet([.. UnitColumns]) };
        query.Criteria.AddCondition(NameColumn, ConditionOperator.Equal, name);
        return FirstTwoAsync(entities, query, ct);
    }

    /// <summary>The one row found, when it is the stated one.</summary>
    private static Guid One(IReadOnlyList<Guid> found, Guid stated, string table, string noneCode, string severalCode, string otherCode) => found switch
    {
        [] => throw new IpRunCannotStartException(noneCode, $"no {table} answers to what is stated ({stated:D})."),
        [var one] when one == stated => one,
        [var other] => throw new IpRunCannotStartException(otherCode, $"the {table} found is {other:D}, stated is {stated:D}."),
        _ => throw new IpRunCannotStartException(severalCode, $"more than one {table} answers to what is stated ({stated:D})."),
    };

    /// <summary>The ids of the first two rows: two are enough to know that it is not one. A failed or incomplete answer throws; it is never "no row".</summary>
    private static async Task<IReadOnlyList<Guid>> FirstTwoAsync(IGenericEntityService entities, QueryExpression query, CancellationToken ct)
    {
        query.TopCount = 2;
        EntityCollection? answer;
        try
        {
            answer = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new IpRunCannotStartException(NotAnsweredCode, $"the read of {query.EntityName} failed ({ex.GetType().Name}).", ex);
        }

        var ids = answer?.Entities.Select(row => row.Id).ToList();
        return ids is null || ids.Contains(Guid.Empty) || (answer!.MoreRecords && ids.Count < 2)
            ? throw new IpRunCannotStartException(NotAnsweredCode, $"the read of {query.EntityName} has no whole answer.")
            : ids;
    }
}
