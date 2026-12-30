namespace Spaarke.Dataverse;

/// <summary>
/// A create-only write (<see cref="IFieldMappingDataverseService.CreateRecordFieldsOnlyAsync"/>) found its id already held by a row
/// (HTTP 412 to <c>If-None-Match: *</c>). Nothing was written and the existing row was not touched. Carries the table and id only, never
/// the payload or Dataverse's message text (ADR-015).
/// </summary>
public sealed class RecordIdTakenException : Exception
{
    public RecordIdTakenException(string entityLogicalName, Guid recordId)
        : base($"A {entityLogicalName} row already holds the id; nothing was written.")
    {
        EntityLogicalName = entityLogicalName;
        RecordId = recordId;
    }

    /// <summary>The table of the refused create.</summary>
    public string EntityLogicalName { get; }

    /// <summary>The id another row already holds.</summary>
    public Guid RecordId { get; }
}
