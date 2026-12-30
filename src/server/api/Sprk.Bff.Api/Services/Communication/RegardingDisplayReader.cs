using System.Collections.Concurrent;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// Reads what the ADR-024 resolver fields of a communication say about its primary record: the record type
/// (<c>sprk_recordtype_ref</c>), the name and the reference number. Used by incoming association
/// (<see cref="IncomingAssociationResolver"/>) and by every send (<see cref="CommunicationService"/>, #4898), so both store the same.
/// </summary>
/// <remarks>Display only: a failed read costs the value it would have given and is logged; only the caller's own cancellation is thrown.</remarks>
internal sealed class RegardingDisplayReader(
    ICommunicationDataverseService recordTypes, IGenericEntityService records, ILogger logger)
{
    /// <summary>The length of the name and number columns on <c>sprk_communication</c>. A longer value would fail the row's write.</summary>
    internal const int MaxLength = 100;

    /// <summary>
    /// The catalog rows found so far (table to type and number column). Both users are singletons, so it lives as long as the
    /// process. A table without a row is asked again (task 097 round 10), so a row added later is found.
    /// </summary>
    private readonly ConcurrentDictionary<string, (EntityReference Type, string? NumberField)> _recordTypes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What was read. A value that is absent, blank or could not be read is <see langword="null"/>.</summary>
    internal readonly record struct Display(EntityReference? RecordType, string? Name, string? Number);

    /// <param name="nameAndNumber"><see langword="false"/> reads the record type alone and never the record.</param>
    public async Task<Display> ReadAsync(string table, Guid recordId, bool nameAndNumber, CancellationToken ct)
    {
        // Task 097 round 10: the catalog read has its own guard, so a fault costs the type and number and not the name.
        (EntityReference Type, string? NumberField)? recordType = null;
        try
        {
            recordType = await RecordTypeAsync(table, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex,
                "sprk_recordtype_ref read failed for {Entity}; the regarding number and record type are left unset.", table);
        }

        var (name, number) = nameAndNumber
            ? await NameAndNumberAsync(table, recordId, RegardingNameFields.PrimaryNameField(table), recordType?.NumberField, ct)
            : (null, null);
        return new Display(
            recordType is { Type: var type } ? new EntityReference(type.LogicalName, type.Id) { Name = type.Name } : null,
            Fit(name), Fit(number));
    }

    private static string? Fit(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= MaxLength ? value : value[..MaxLength];

    private async Task<(EntityReference Type, string? NumberField)?> RecordTypeAsync(string table, CancellationToken ct)
    {
        if (_recordTypes.TryGetValue(table, out var cached))
            return cached;

        if (await recordTypes.QueryRecordTypeRefAsync(table, ct) is not { } row)
            return null;

        // Task 097 round 9: the number column comes from the type's own catalog row, never from a map in code.
        var found = (
            new EntityReference("sprk_recordtype_ref", row.Id) { Name = row.GetAttributeValue<string>("sprk_recorddisplayname") ?? table },
            RegardingRecordType.RecordNumberFieldOf(row));
        _recordTypes[table] = found;
        return found;
    }

    /// <summary>
    /// Task 097 round 10: a catalog can name a number column this environment does not have, and the whole read then fails. The name
    /// is read again on its own, so a bad number column never costs the name.
    /// </summary>
    private async Task<(string? Name, string? Number)> NameAndNumberAsync(
        string table, Guid recordId, string? nameField, string? numberField, CancellationToken ct)
    {
        if (nameField is null && numberField is null)
            return (null, null);

        try
        {
            var record = await records.RetrieveAsync(table, recordId, new[] { nameField, numberField }.OfType<string>().ToArray(), ct);
            return (nameField is null ? null : record?.GetAttributeValue<string>(nameField),
                numberField is null ? null : record?.GetAttributeValue<string>(numberField));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (numberField is null || nameField is null)
            {
                logger.LogDebug(ex, "Could not retrieve name/number for {Entity} {Id}", table, recordId);
                return (null, null);
            }

            logger.LogWarning(ex,
                "Name+number read failed for {Entity} {Id} (number column '{NumberField}'); retrying the name alone.",
                table, recordId, numberField);
            return await NameAndNumberAsync(table, recordId, nameField, null, ct);
        }
    }
}
