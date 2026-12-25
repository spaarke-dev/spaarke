namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// The stable reason codes of the shared mapping rules: why a mapped value was not filled into a row
/// (<see cref="FilingParentMapping"/>, <see cref="MappedValueFit"/>). The strings keep the <c>record_repair.</c> prefix they were
/// published with; the BFF's <c>RecordRepairReason</c> names point at these constants.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>RecordRepairReason</c>, which the shared library cannot
/// reference. Extension: its mapping codes move here and it reads them. Cost of doing nothing: the shared member would need a second
/// copy of every code a repair report carries.
/// </remarks>
public static class FieldMappingReason
{
    /// <summary>The mapping gave the column no value, or a rule may not fill it and it holds none.</summary>
    public const string NoValue = "record_repair.mapping_no_value";

    /// <summary>The source's column metadata could not be read, or does not say whether a mapped column is field-secured.</summary>
    public const string SourceMetadataUnavailable = "record_repair.mapping_source_metadata_unavailable";

    /// <summary>The source is secure and the row is not isolated with it, or whether it is secure cannot be told.</summary>
    public const string SourceSecure = "record_repair.mapping_source_secure";

    /// <summary>The source's Access Permission is Restricted, or cannot be read, and the row is not Restricted.</summary>
    public const string SourceRestricted = "record_repair.mapping_source_restricted";

    /// <summary>The value would file the row under a record.</summary>
    public const string ValueWouldRefile = "record_repair.mapped_value_would_refile";

    /// <summary>The column is part of the ADR-024 regarding pair, which decides the filing.</summary>
    public const string ValueWouldRefilePair = "record_repair.mapped_value_would_refile_pair";

    /// <summary>The column decides access.</summary>
    public const string ValueConfersAccess = "record_repair.mapped_value_confers_access";

    /// <summary>The column is a display copy (<see cref="Invariants.RecordColumnSets.DisplayCopyColumns"/>).</summary>
    public const string ValueIsDisplayCopy = "record_repair.mapped_value_display_copy";

    /// <summary>The column is a record link of an email document (<see cref="EmailDocumentMappingRule"/>).</summary>
    public const string ValueEmailDocumentLink = "record_repair.mapped_value_email_document_link";

    /// <summary>The column does not exist on the table, or the operation may not set it.</summary>
    public const string ColumnNotWritable = "record_repair.mapped_column_not_updatable";

    /// <summary>The text is longer than the column takes.</summary>
    public const string ValueTooLong = "record_repair.mapped_value_too_long";

    /// <summary>The value is not of a kind the column takes.</summary>
    public const string ValueTypeMismatch = "record_repair.mapped_value_type_mismatch";

    /// <summary>The number is outside the column's range, or the range is not stated.</summary>
    public const string ValueOutOfRange = "record_repair.mapped_value_out_of_range";

    /// <summary>The lookup points at a table the column does not take, or no targets are stated.</summary>
    public const string LookupTableNotAccepted = "record_repair.mapped_lookup_table_not_accepted";

    /// <summary>The option is not one of the column's choices, or no choices are stated.</summary>
    public const string OptionNotAccepted = "record_repair.mapped_option_not_accepted";
}
