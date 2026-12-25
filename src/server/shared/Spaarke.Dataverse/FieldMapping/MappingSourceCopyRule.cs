using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>What <see cref="MappingSourceCopyRule.Decide"/> answered.</summary>
public enum MappingSourceCopyVerdict
{
    /// <summary>The source is not secure, or the row is isolated with it: its data may be copied.</summary>
    Allowed,

    /// <summary>The source is secure (flagged, or owned by the Secure Record owner team) and the row is not isolated.</summary>
    Secure,

    /// <summary>Whether the source is secure cannot be told (<see cref="MappingSourceCopyDecision.Reason"/>): fail closed.</summary>
    Unknown,
}

/// <summary>The copy rule's answer. <see cref="Fault"/> is set only for <see cref="MappingSourceCopyRule.ReasonFault"/>.</summary>
public sealed record MappingSourceCopyDecision(MappingSourceCopyVerdict Verdict, string? Reason = null, Exception? Fault = null)
{
    public static MappingSourceCopyDecision Allowed { get; } = new(MappingSourceCopyVerdict.Allowed);

    public static MappingSourceCopyDecision Secure { get; } = new(MappingSourceCopyVerdict.Secure);

    public static MappingSourceCopyDecision Unknown(string reason, Exception? fault = null) =>
        new(MappingSourceCopyVerdict.Unknown, reason, fault);
}

/// <summary>What the caller's read of the Secure Record owner team said.</summary>
public enum SecureOwnerTeamState
{
    /// <summary>The team is known (<see cref="SecureOwnerTeamAnswer.TeamId"/>).</summary>
    Known,

    /// <summary>The environment has no Secure Record setup, so no team can own a secure record.</summary>
    NotSetUp,

    /// <summary>Secure Record is set up and its owner team is missing.</summary>
    Missing,

    /// <summary>Secure Record is set up and its owner team is ambiguous.</summary>
    Ambiguous,
}

/// <summary>The Secure Record owner team as the caller read it.</summary>
public readonly record struct SecureOwnerTeamAnswer(SecureOwnerTeamState State, Guid TeamId = default);

/// <summary>
/// Whether a mapping source's data may be copied into a row, decided from the source's own secure status. The pure half of the
/// BFF's <c>MappingSourceCopyGate</c> (field-mapping-server-write-path-r1 task 032b-1), which reads the Secure Record owner team
/// and passes the answer in. One copy, no I/O.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: <c>MappingSourceCopyGate</c>, which the onboarding load cannot
/// reference. Extension: its decision moves here and it calls it. Cost of doing nothing: a second reading of "is this source secure".
/// </remarks>
public static class MappingSourceCopyRule
{
    private const string OwnerColumn = "ownerid";

    /// <summary>The source's owner did not come back in the read.</summary>
    public const string ReasonSourceOwnerMissing = "source_owner_missing";

    /// <summary>A team owns the source (or a flagged source meets a team-owned row), the Secure Record business unit exists, and
    /// its Secure Record owner team is missing.</summary>
    public const string ReasonSecureTeamMissing = "secure_team_missing";

    /// <summary>As <see cref="ReasonSecureTeamMissing"/>, with the Secure Record owner team ambiguous.</summary>
    public const string ReasonSecureTeamAmbiguous = "secure_team_ambiguous";

    /// <summary>A fault while deciding (the exception is <see cref="MappingSourceCopyDecision.Fault"/>), or a needed answer that was
    /// not given.</summary>
    public const string ReasonFault = "gate_fault";

    /// <summary>The source columns the rule reads.</summary>
    /// <param name="sourceIsSecureRoot">Whether the source's table is a secure root (it carries the secure flag).</param>
    public static IEnumerable<string> SourceColumns(bool sourceIsSecureRoot) =>
        sourceIsSecureRoot ? [OwnerColumn, RecordColumnSets.SecureFlagColumn] : [OwnerColumn];

    /// <summary>Whether <see cref="Decide"/> needs the Secure Record owner team: a team owns the source, or a flagged source meets a
    /// team-owned row. False when the source's owner did not come back (nothing to ask).</summary>
    public static bool NeedsSecureOwnerTeam(bool sourceIsSecureRoot, Entity read, EntityReference? rowOwner) =>
        FactsOf(sourceIsSecureRoot, read, rowOwner) is { SourceOwner: not null } facts
        && (facts.SourceTeamOwned || (facts.Flagged && facts.RowTeamOwned));

    /// <summary>
    /// Whether the source's data may be copied into the row. Not when the source is a secure-flagged root whose flag is not an
    /// explicit <c>false</c> (empty reads as flagged), or is owned by the Secure Record owner team, unless the row is owned by
    /// that Secure team. Anything that cannot be told — an owner that did not come back, or a Secure Record owner team that is set
    /// up but missing or ambiguous when it is needed — is <see cref="MappingSourceCopyVerdict.Unknown"/> (fail closed). In an
    /// environment with no Secure Record setup (<see cref="SecureOwnerTeamState.NotSetUp"/>) no team can own a secure record, so the
    /// source's flag alone decides: a flagged source is secure and no row is isolated with it; an unflagged source is not secure.
    /// </summary>
    /// <param name="sourceIsSecureRoot">Whether the source's table is a secure root.</param>
    /// <param name="read">The source row, read with at least <see cref="SourceColumns"/>.</param>
    /// <param name="rowOwner">The owner of the row the data would be copied into, or <c>null</c>.</param>
    /// <param name="secureOwnerTeam">The team's answer, or <c>null</c> when it was not asked. Not asked although
    /// <see cref="NeedsSecureOwnerTeam"/> is true is <see cref="MappingSourceCopyVerdict.Unknown"/>.</param>
    public static MappingSourceCopyDecision Decide(
        bool sourceIsSecureRoot, Entity read, EntityReference? rowOwner, SecureOwnerTeamAnswer? secureOwnerTeam)
    {
        var facts = FactsOf(sourceIsSecureRoot, read, rowOwner);
        if (facts.SourceOwner is not { } sourceOwner)
            return MappingSourceCopyDecision.Unknown(ReasonSourceOwnerMissing);

        Guid? secureTeam = null;
        if (NeedsSecureOwnerTeam(sourceIsSecureRoot, read, rowOwner))
        {
            switch (secureOwnerTeam)
            {
                case { State: SecureOwnerTeamState.Known } known when known.TeamId != Guid.Empty:
                    secureTeam = known.TeamId;
                    break;
                case { State: SecureOwnerTeamState.NotSetUp }:
                    break; // no team can own a secure record: the flag alone decides
                case { State: SecureOwnerTeamState.Known or SecureOwnerTeamState.Missing }:
                    return MappingSourceCopyDecision.Unknown(ReasonSecureTeamMissing);
                case { State: SecureOwnerTeamState.Ambiguous }:
                    return MappingSourceCopyDecision.Unknown(ReasonSecureTeamAmbiguous);
                default:
                    return MappingSourceCopyDecision.Unknown(ReasonFault);
            }
        }

        var sourceSecureTeam = facts.SourceTeamOwned && sourceOwner.Id == secureTeam;
        if (!facts.Flagged && !sourceSecureTeam)
            return MappingSourceCopyDecision.Allowed;

        var isolated = facts.RowTeamOwned
            && (sourceSecureTeam ? rowOwner!.Id == sourceOwner.Id : rowOwner!.Id == secureTeam);
        return isolated ? MappingSourceCopyDecision.Allowed : MappingSourceCopyDecision.Secure;
    }

    /// <summary>What the two rows say; <c>SourceOwner</c> is null when no owner came back.</summary>
    private readonly record struct Facts(bool Flagged, EntityReference? SourceOwner, bool SourceTeamOwned, bool RowTeamOwned);

    private static Facts FactsOf(bool sourceIsSecureRoot, Entity read, EntityReference? rowOwner)
    {
        ArgumentNullException.ThrowIfNull(read);
        var flagged = sourceIsSecureRoot && read.GetAttributeValue<bool?>(RecordColumnSets.SecureFlagColumn) != false;
        var owner = read.GetAttributeValue<EntityReference>(OwnerColumn);
        var sourceOwner = owner is null || owner.Id == Guid.Empty ? null : owner;
        return new Facts(
            flagged,
            sourceOwner,
            string.Equals(sourceOwner?.LogicalName, "team", StringComparison.OrdinalIgnoreCase),
            rowOwner is { LogicalName: "team" } && rowOwner.Id != Guid.Empty);
    }
}

/// <summary>What a mapping source's Access Permission says for the Restricted-source rule.</summary>
public enum MappingSourceAccess
{
    /// <summary>The source's table carries no Access Permission: the rule does not apply.</summary>
    NoColumn,

    /// <summary>Standard or Limited (an empty value counts as Standard).</summary>
    NotRestricted,

    /// <summary>Restricted.</summary>
    Restricted,

    /// <summary>The value could not be read: no read, or a value that is no known level.</summary>
    Unreadable,
}

/// <summary>The Restricted-source rule's reading of a source (field-mapping-server-write-path-r1 task 022b), moved from the BFF's
/// <c>RecordCreationService.MappingSourceAccessOf</c>, which calls it. Pure.</summary>
public static class MappingSourceAccessRule
{
    /// <summary>Whether a source with <paramref name="access"/> may be copied into a row: a Restricted source, or one whose Access
    /// Permission cannot be read, only into a row that is Restricted.</summary>
    public static bool MayCopyInto(MappingSourceAccess access, bool rowIsRestricted) =>
        access is MappingSourceAccess.NoColumn or MappingSourceAccess.NotRestricted || rowIsRestricted;

    /// <summary>
    /// The source's Access Permission from its app-only read. No read is <see cref="MappingSourceAccess.Unreadable"/> before the
    /// table is looked at. Otherwise a table without the column is <see cref="MappingSourceAccess.NoColumn"/> whatever the read
    /// holds; a value of another type, or an option that is not Standard, Limited or Restricted, is
    /// <see cref="MappingSourceAccess.Unreadable"/> (fail closed).
    /// </summary>
    /// <param name="sourceTableCarriesColumn">Whether the source's table carries the column as a mapping source.</param>
    /// <param name="read">The source row, or <c>null</c> when it, or its table, is not known.</param>
    public static MappingSourceAccess AccessOf(bool sourceTableCarriesColumn, Entity? read)
    {
        if (read is null)
            return MappingSourceAccess.Unreadable;
        if (!sourceTableCarriesColumn)
            return MappingSourceAccess.NoColumn;
        if (!read.Attributes.TryGetValue(RecordColumnSets.AccessPermissionColumn, out var value) || value is null)
            return MappingSourceAccess.NotRestricted;

        return value is OptionSetValue option
            ? option.Value switch
            {
                AccessPermissionLevels.Restricted => MappingSourceAccess.Restricted,
                AccessPermissionLevels.Standard or AccessPermissionLevels.Limited => MappingSourceAccess.NotRestricted,
                _ => MappingSourceAccess.Unreadable,
            }
            : MappingSourceAccess.Unreadable;
    }
}
