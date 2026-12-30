using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>
/// Who reviews a new docket candidate (spaarke-rules-engine-r1 task 500b; owner decision 2026-12-27): the responsible person on the right's matter, or, when the
/// right gives none, the one on its family's matter. Nobody: the candidate is stored as one that needs a reviewer.
/// </summary>
/// <remarks>
/// <para><b>Responsible person.</b> The matter's contact by THE precedence engine Tasks and To Dos are assigned by
/// (<see cref="AssignedToDefaults.ResponsibleContactOf"/>), and the one enabled user that contact is (<see cref="NotifyRecipients.SingleEnabledUserAsync"/>).</para>
/// <para><b>When the family is asked.</b> Only when the right names no matter, or its matter was read and names nobody. A matter that names a person has given its
/// answer: when that contact is no single user, or may not read the right (<see cref="ICandidateAccess.CanUserReadAsync"/>), there is no reviewer, and nobody else
/// is looked for.</para>
/// <para><b>Fail closed, and never in the way.</b> A read that faults or a row that is not found gives no reviewer; the candidate is stored all the same. The log
/// names the right and a reason, never a person.</para>
/// <para><b>Under the lease.</b> The store asks this while it holds the lease of the create. A look-up slow enough to cost the lease ends in a refused confirm of
/// the lease: nothing is created until the channel tries again.</para>
/// <para>§11: <i>Existing</i> - the three parts named above. <i>Extension</i> - <see cref="AssignedToDefaults.ApplyAsync"/> writes a contact on an event and does
/// not check that they may read it. <i>Cost of doing nothing</i> - every candidate waits for an administrator, and its notices reach nobody.</para>
/// </remarks>
internal sealed class CandidateDefaultReviewer
{
    internal const string FamilyLookup = "sprk_familyid";
    internal const string MatterLookup = "sprk_matterid";
    private const string FamilyTable = "sprk_ipfamily";
    private const string MatterTable = "sprk_matter";

    private readonly IGenericEntityService _dataverse;
    private readonly ContactUserRepresentation _people;
    private readonly ICandidateAccess _access;
    private readonly ILogger<CandidateDefaultReviewer> _logger;

    public CandidateDefaultReviewer(
        IGenericEntityService dataverse, ContactUserRepresentation people, ICandidateAccess access, ILogger<CandidateDefaultReviewer> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _people = people ?? throw new ArgumentNullException(nameof(people));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>The user who reviews a new candidate of <paramref name="rightId"/>, or null. Throws only for the caller's cancellation.</summary>
    internal async Task<Guid?> ForAsync(Guid rightId, CancellationToken ct)
    {
        try
        {
            if (await ResponsibleContactAsync(rightId, ct).ConfigureAwait(false) is not { } contact)
                return Nobody(rightId, "no responsible person");

            var (user, outcome, _) = await NotifyRecipients.SingleEnabledUserAsync(_people, contact, ct).ConfigureAwait(false);
            if (user is not { } person)
                return Nobody(rightId, outcome);

            return await _access.CanUserReadAsync(rightId, person, ct).ConfigureAwait(false) ? person : Nobody(rightId, "may not read the right");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning("[RULES-INTAKE] the reviewer of a new candidate of right {RightId} could not be told ({ExceptionType}); it needs one.", rightId, ex.GetType().Name);
            return null;
        }
    }

    private async Task<Guid?> ResponsibleContactAsync(Guid rightId, CancellationToken ct)
    {
        var right = await RowAsync(IpRightParents.RightTable, rightId, [MatterLookup, FamilyLookup], ct).ConfigureAwait(false);
        if (await ContactOfMatterAsync(right, ct).ConfigureAwait(false) is { } own)
            return own;
        if (Named(right, FamilyLookup) is not { } familyId)
            return null;

        var family = await RowAsync(FamilyTable, familyId, [MatterLookup], ct).ConfigureAwait(false);
        return Named(family, MatterLookup) == Named(right, MatterLookup) ? null : await ContactOfMatterAsync(family, ct).ConfigureAwait(false);
    }

    private async Task<Guid?> ContactOfMatterAsync(Entity row, CancellationToken ct) => Named(row, MatterLookup) is { } matter
        ? AssignedToDefaults.ResponsibleContactOf(await RowAsync(MatterTable, matter, [.. AssignedToDefaults.ResponsibleContactColumns], ct).ConfigureAwait(false))
        : null;

    /// <summary>The row, read as the application. One that is not found is not "names nobody": it stops the look-up.</summary>
    private async Task<Entity> RowAsync(string table, Guid id, string[] columns, CancellationToken ct) =>
        await FactResolverCandidateAccess.RowAsync(_dataverse, table, id, columns, ct).ConfigureAwait(false)
        ?? throw new CandidateUnavailableException("A row the reviewer is looked up by was not found.");

    private static Guid? Named(Entity row, string lookup) =>
        row.GetAttributeValue<EntityReference>(lookup) is { } reference && reference.Id != Guid.Empty ? reference.Id : null;

    private Guid? Nobody(Guid rightId, string? why)
    {
        _logger.LogInformation("[RULES-INTAKE] a new candidate of right {RightId} needs a reviewer: {Reason}.", rightId, why);
        return null;
    }
}
