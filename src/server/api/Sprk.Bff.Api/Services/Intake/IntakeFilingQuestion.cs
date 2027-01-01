using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>Whether something that is filed in Spaarke may be copied to an ordinary request, as it is filed now. Exactly one of the three cases.</summary>
public abstract record IntakeFilingAnswer
{
    private IntakeFilingAnswer() { }

    /// <summary>It may.</summary>
    /// <param name="Level">The strictest Access Permission of everything that was read for the answer: Standard or Limited.</param>
    public sealed record Yes(int Level) : IntakeFilingAnswer
    {
        /// <summary>For the question about one record: the records it is filed under, at any depth.</summary>
        public IReadOnlyList<(string Table, Guid Id)> Above { get; init; } = [];
    }

    /// <summary>It may not.</summary>
    /// <param name="RecordToRepair">Set when the only reason is that the regarding pair of this record holds a record type and no record: asking
    /// again does not help until a person completes or clears the pair.</param>
    public sealed record No((string Table, Guid Id)? RecordToRepair = null) : IntakeFilingAnswer;

    /// <summary>It cannot be told now. A read that fails and propagates means the same.</summary>
    public sealed record NotTold : IntakeFilingAnswer;
}

/// <summary>
/// The filing question of the intake doors that copy what is already in Spaarke (spaarke-intake-pipeline-r1 tasks 040, 041, 043 and 044): asked
/// of emails, of one document, or of one record. It reads as the application, every time anew, and writes nothing.
/// </summary>
/// <remarks>
/// <para>Logs carry ids and codes only (ADR-015).</para>
/// <para>§11: <i>Existing</i> - the questions were private methods of <see cref="IntakeMailboxStep"/>, moved here with their answers unchanged.
/// <i>Extension</i> - there every answer names an email, and a submit from a stored document has none. <i>Cost of doing nothing</i> - task 044
/// would need a second copy of the document question.</para>
/// </remarks>
public sealed class IntakeFilingQuestion
{
    private const string CommunicationEntity = IntakeMailboxStep.CommunicationEntity;

    /// <summary>The answer for a record under no secure record; never used as a container.</summary>
    private const string Ordinary = "ordinary";

    private readonly IGenericEntityService _entities;
    private readonly CommunicationContainerResolver _containers;
    private readonly RecordContainerResolver _records;
    private readonly CoreAncestorResolver.EntityColumnProbe _columns;
    private readonly ILogger _logger;

    public IntakeFilingQuestion(
        IGenericEntityService entities, CommunicationContainerResolver containers, RecordContainerResolver records,
        CoreAncestorResolver.EntityColumnProbe columns, ILogger logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _columns = columns ?? throw new ArgumentNullException(nameof(columns));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Which lookups of a document name a record it belongs to, and that record's table: the links the container rules read.</summary>
    private static readonly (string Column, string Table)[] DocumentLinks = LinksOf(RecordContainerResolver.ChildAncestorLinks.For(IntakeRunStore.DocumentEntity)!);

    private static (string Column, string Table)[] LinksOf(RecordContainerResolver.ChildAncestorLinks links) =>
        [.. links.FollowedLinks.Select(l => (l.LinkColumn, l.Target)), .. links.IntermediateColumns, .. links.CarrierColumns];

    /// <summary>Whether the document is under no secure record, and neither it nor any record it is filed under, at any depth, is Restricted.</summary>
    /// <param name="documentId">The document.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="askedEmail">An email the caller asks about itself (<see cref="AskEmailsAsync"/>), so it is not asked again here. Null: every
    /// email the document names is asked in full.</param>
    /// <remarks>The container rules place no document that names an email, so each record the document names is asked itself: another email by
    /// <see cref="AskEmailsAsync"/>, a document by its own links, every other record by the container rules.</remarks>
    public async Task<IntakeFilingAnswer> AskDocumentAsync(Guid documentId, CancellationToken ct, Guid? askedEmail = null)
    {
        var strictest = InheritedAccessPermission.Standard;
        var seen = new HashSet<(string Table, Guid Id)> { (IntakeRunStore.DocumentEntity, documentId) };
        if (askedEmail is { } asked)
        {
            seen.Add((CommunicationEntity, asked));
        }

        var toRead = new Queue<Guid>([documentId]);
        for (var read = 0; toRead.TryDequeue(out var current); read++)
        {
            if (read > ParentLineageWalk.MaxDepth)
            {
                return NotKnown((IntakeRunStore.DocumentEntity, current), "too_many_documents");
            }

            var filing = await ReadFilingAsync((IntakeRunStore.DocumentEntity, current), ct).ConfigureAwait(false);
            if (filing is not IntakeFilingAnswer.Yes ofDocument)
            {
                return filing;
            }

            strictest = Stricter(strictest, ofDocument.Level);
            var row = await _entities.RetrieveAsync(
                IntakeRunStore.DocumentEntity, current, [.. DocumentLinks.Select(l => l.Column)], ct).ConfigureAwait(false);
            var named = DocumentLinks
                .Select(l => (l.Table, Id: row.GetAttributeValue<EntityReference>(l.Column)?.Id ?? Guid.Empty))
                .Where(r => r.Id != Guid.Empty).ToList();
            foreach (var record in named.Where(seen.Add))
            {
                if (record.Table == IntakeRunStore.DocumentEntity)
                {
                    toRead.Enqueue(record.Id);
                }
                else if (record.Table == CommunicationEntity)
                {
                    var email = await AskEmailsAsync([record.Id], replyTo: null, ct).ConfigureAwait(false);
                    if (email is not IntakeFilingAnswer.Yes ofEmail)
                    {
                        return email;
                    }

                    strictest = Stricter(strictest, ofEmail.Level);
                }
                else if (RecordContainerResolver.ChildAncestorLinks.KindOf(record.Table) != RecordContainerResolver.ChildAncestorLinks.RecordKind.Root
                    && RecordContainerResolver.ChildAncestorLinks.For(record.Table) is null)
                {
                    return NotKnown(record, "table_unknown"); // the container rules do not know where such a record is filed
                }
                else if (await StopUnderASecureRecordAsync(record, ct).ConfigureAwait(false) is { } stop)
                {
                    return stop; // its level is in the document's own filing, read above
                }
            }
        }

        return new IntakeFilingAnswer.Yes(strictest);
    }

    /// <summary>
    /// Whether an email may be copied to an ordinary request. Asked of the email itself (the first of <paramref name="emails"/>) and of every
    /// stored email it answers: its filing is decided, and neither where it is filed nor any record the filing considered
    /// (<see cref="AssociationProvenance.Candidates"/>, written or not) is secure or restricted. No candidate at all is ordinary.
    /// </summary>
    /// <param name="emails">The emails.</param>
    /// <param name="replyTo">The request a reply is filed on: exactly that link is left out of the question.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A no with <see cref="IntakeFilingAnswer.No.RecordToRepair"/> only after every record was asked: any other no comes first.</returns>
    public async Task<IntakeFilingAnswer> AskEmailsAsync(IReadOnlyList<Guid> emails, Guid? replyTo, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(emails);
        var candidates = new HashSet<(string Table, Guid Id)>();
        foreach (var email in emails)
        {
            if ((await StopAtItsCandidatesAsync(email, replyTo, candidates, ct).ConfigureAwait(false)
                ?? await StopUnderASecureRecordAsync(email, replyTo, ct).ConfigureAwait(false)) is { } stop)
            {
                return stop;
            }
        }

        foreach (var candidate in candidates)
        {
            if (await StopUnderASecureRecordAsync(candidate, ct).ConfigureAwait(false) is { } stop)
            {
                return stop;
            }
        }

        var strictest = InheritedAccessPermission.Standard;
        IntakeFilingAnswer? toRepair = null;
        foreach (var record in emails.Select(email => (CommunicationEntity, email)).Concat(candidates))
        {
            switch (await ReadFilingAsync(record, ct).ConfigureAwait(false))
            {
                case IntakeFilingAnswer.Yes filing:
                    strictest = Stricter(strictest, filing.Level);
                    break;
                case IntakeFilingAnswer.No { RecordToRepair: not null } broken:
                    toRepair ??= broken; // one of the others can be restricted
                    break;
                case var stop:
                    return stop;
            }
        }

        return toRepair ?? new IntakeFilingAnswer.Yes(strictest);
    }

    /// <summary>Whether one record is under no secure record, and neither it nor a record above it is Restricted; with the records above it.</summary>
    public async Task<IntakeFilingAnswer> AskRecordAsync((string Table, Guid Id) record, CancellationToken ct) =>
        await StopUnderASecureRecordAsync(record, ct).ConfigureAwait(false) ?? await ReadFilingAsync(record, ct).ConfigureAwait(false);

    private static int Stricter(int one, int other) =>
        InheritedAccessPermission.MostRestrictive([one, other]) ?? InheritedAccessPermission.Restricted;

    /// <summary>
    /// The level of the row and of the records it is filed under, at any depth and through every service request on the way; a no when the row or
    /// one of them is Restricted (<see cref="FiledAccessLevel.ReadThroughRequestsAsync"/>). Not told when a read failed, or one of them names a
    /// record that was not read.
    /// </summary>
    private async Task<IntakeFilingAnswer> ReadFilingAsync((string Table, Guid Id) self, CancellationToken ct)
    {
        FiledAccessLevel.Answer filed;
        try
        {
            filed = await FiledAccessLevel.ReadThroughRequestsAsync(_entities, _columns, self, _logger, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return NotKnown(self, ex.GetType().Name);
        }

        switch (filed)
        {
            case FiledAccessLevel.Answer.NotTold(var reason):
                return NotKnown(self, reason);
            case FiledAccessLevel.Answer.Told { PairsWithoutRecord: [var record, ..] }:
                _logger.LogWarning("Intake filing: {Table} {RecordId}: the regarding pair of {PairTable} {PairRecordId} holds a type and no record",
                    self.Table, self.Id, record.Table, record.Id);
                return new IntakeFilingAnswer.No(record);
            case FiledAccessLevel.Answer.Told { IsComplete: true } told:
                return new IntakeFilingAnswer.Yes(told.Level) { Above = told.Above };
            case FiledAccessLevel.Answer.Told:
                return NotKnown(self, "names_unread_record");
            default:
                return new IntakeFilingAnswer.No();
        }
    }

    /// <summary>Null when the record is under no secure record, by the container rules; otherwise the answer. Not told when they refuse to say.</summary>
    private async Task<IntakeFilingAnswer?> StopUnderASecureRecordAsync((string Table, Guid Id) record, CancellationToken ct)
    {
        try
        {
            return (await _records.ResolveForRecordWithFixedFallbackAsync(record.Table, record.Id, Ordinary, ct).ConfigureAwait(false)).Outcome
                == ContainerDecisionOutcome.ResolvedFallback ? null : new IntakeFilingAnswer.No();
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            return NotKnown(record, problem.Code);
        }
    }

    /// <summary>
    /// Adds the records the email's filing considered. A no when that filing is not complete, or names a request other than the one replied to;
    /// not told while it is not written; null otherwise.
    /// </summary>
    private async Task<IntakeFilingAnswer?> StopAtItsCandidatesAsync(
        Guid communicationId, Guid? replyTo, HashSet<(string Table, Guid Id)> candidates, CancellationToken ct)
    {
        var row = await _entities.RetrieveAsync(
            CommunicationEntity, communicationId, ["sprk_associationprovenance", IntakeMailboxStep.CommunicationDirection], ct).ConfigureAwait(false);
        var trail = row.GetAttributeValue<string>("sprk_associationprovenance");
        if (string.IsNullOrWhiteSpace(trail)
            && row.GetAttributeValue<OptionSetValue>(IntakeMailboxStep.CommunicationDirection) is { } direction && direction.Value != IntakeMailboxStep.IncomingDirection)
        {
            return null; // an email we sent is filed by its sender, not by the matching; where it is filed is asked all the same
        }

        if (AssociationProvenanceJson.Read(trail) is not { } filing)
        {
            return NotKnown((CommunicationEntity, communicationId), "filing_not_written");
        }

        if (filing.Incomplete)
        {
            _logger.LogWarning("Intake filing: email {CommunicationId}: not every record it may belong to is known", communicationId);
            return new IntakeFilingAnswer.No();
        }

        var parties = CoreAncestorResolver.PartyRegardingColumns[CommunicationEntity].Select(p => p.Column).ToHashSet(StringComparer.Ordinal);
        foreach (var candidate in filing.Candidates.Where(c => !parties.Contains(c.Field)))
        {
            if (!Guid.TryParse(candidate.TargetId, out var id))
            {
                return new IntakeFilingAnswer.No();
            }

            if (candidate.Field != IntakeMailboxStep.CommunicationRequest)
            {
                candidates.Add((candidate.TargetEntity, id));
            }
            else if (id != replyTo)
            {
                return new IntakeFilingAnswer.No(); // it only quotes a request: whether it belongs there, a person decides
            }
        }

        return null;
    }

    /// <summary>
    /// Null when the email is under no secure record, by the rule that places its own files (<see cref="CommunicationContainerResolver"/>; not
    /// told for a filing that cannot be read or is being re-stamped). That rule refuses every email filed on a service request. A reply to a status
    /// email is filed on the request it replies on, so exactly that link is left out of the question; every other record the email names still counts.
    /// </summary>
    private async Task<IntakeFilingAnswer?> StopUnderASecureRecordAsync(Guid communicationId, Guid? replyTo, CancellationToken ct)
    {
        var links = RecordContainerResolver.ChildAncestorLinks.For(CommunicationEntity)
            ?? throw new InvalidOperationException("The container rules do not know the communication table.");
        var row = await _entities.RetrieveAsync(CommunicationEntity, communicationId, [.. links.AllColumns], ct).ConfigureAwait(false);
        var asked = new Entity(CommunicationEntity, communicationId);
        foreach (var (column, value) in row.Attributes)
        {
            asked[column] = value;
        }

        if (replyTo is { } request)
        {
            if (row.GetAttributeValue<EntityReference>(IntakeMailboxStep.CommunicationRequest)?.Id == request)
            {
                asked.Attributes.Remove(IntakeMailboxStep.CommunicationRequest);
            }

            if (Guid.TryParse(row.GetAttributeValue<string>("sprk_regardingrecordid"), out var regarding) && regarding == request)
            {
                foreach (var column in links.PairColumns)
                {
                    asked.Attributes.Remove(column);
                }
            }
        }

        try
        {
            return await _containers.ResolvePreparedContainerAsync(asked, Ordinary, ct).ConfigureAwait(false) == Ordinary ? null : new IntakeFilingAnswer.No();
        }
        catch (SdapProblemException problem) when (problem.StatusCode < 500)
        {
            // Not told, although most of these never change: a failed read of a service request has the same code as a filing nobody can decide.
            return NotKnown((CommunicationEntity, communicationId), problem.Code);
        }
    }

    private IntakeFilingAnswer.NotTold NotKnown((string Table, Guid Id) record, string? reason)
    {
        _logger.LogWarning("Intake filing: {Table} {RecordId}: whether it is under a secure or restricted record is not known ({Reason})",
            record.Table, record.Id, reason);
        return new IntakeFilingAnswer.NotTold();
    }
}
