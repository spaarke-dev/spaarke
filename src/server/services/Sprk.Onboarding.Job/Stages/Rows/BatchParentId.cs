namespace Sprk.Onboarding.Job.Stages.Rows;

/// <summary>
/// A parent that is a row of the batch, known by the row's number in <see cref="Validate.KeyIndex"/>. It has no record id yet, so this is
/// no <see cref="Guid"/> and becomes none: it cannot be given to a query or to the writer. Its text does not state the number.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the record id of a lookup, a <see cref="Guid"/>. Extension: none; a
/// made-up id would pass for a record's. Cost of doing nothing: a row under a parent of the batch cannot be bound before the load.</remarks>
internal readonly record struct BatchParentId(int Row)
{
    public override string ToString() => nameof(BatchParentId);
}
