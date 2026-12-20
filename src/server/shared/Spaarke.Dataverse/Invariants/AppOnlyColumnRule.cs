namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 2, "a generic writer never names a column only the BFF's typed writers set" (spaarke-data-onboarding-r1 task
/// 015 slice 4b; design <c>notes/015-invariant-registry.md</c> "Slice 4b"), as ONE pure function: the column arms of the BFF's
/// <c>InheritedAccessPermission.RefuseAppOnlyWrite</c>, in its order. The BFF keeps the table-name check, the access tables, the
/// playbook Assigned-To arm and every reason wording, and calls <see cref="FirstRefusal"/> for the middle. There is one
/// precedence and no copy.
/// </summary>
/// <remarks>
/// <para><b>The arms, in order</b> (the first match decides): on a <see cref="RecordColumnSets.NarrowingRecordTables"/> table, its
/// Access Permission or own-narrowing record, and on a document its submission marker
/// (<see cref="AppOnlyColumnArm.Narrowing"/>); on a document, its D7 links (<see cref="AppOnlyColumnArm.DocumentLink"/>), then its
/// BFF-owned columns (<see cref="AppOnlyColumnArm.DocumentBffColumn"/>); app-only, on a secure root, its secure flag, access
/// columns and container (<see cref="AppOnlyColumnArm.SecureRoot"/>); app-only, the table's access columns
/// (<see cref="AppOnlyColumnArm.AccessColumn"/>); for every identity, the table's writer-only columns
/// (<see cref="AppOnlyColumnArm.WriterOnly"/>), then the BFF-owned communication columns
/// (<see cref="AppOnlyColumnArm.BffOwnedCommunication"/>), then, on every table, the owner (<see cref="AppOnlyColumnArm.Owner"/>)
/// and the creator (<see cref="AppOnlyColumnArm.Creator"/>). Each arm answers the first payload key that matches, in payload
/// order.</para>
/// <para><b>Normalisation, as the BFF has it today.</b> Every key is normalised once (<see cref="ServerOwnedColumnRule.NormalizeColumn"/>).
/// The narrowing, link, document, secure-root, access-column, owner and creator arms match that form. The writer-only and
/// communication arms normalise it again and trim it (<c>NormalizeColumn(column).Trim()</c>), exactly as the BFF's
/// <c>RecordTableRules.RefuseWriterOnlyColumns</c> and <c>ServerOwnedColumnRule.BffOwnedCommunicationColumnIn</c> did when
/// <c>RefuseAppOnlyWrite</c> handed them its normalised keys. So <c>"sprk_sentby @odata.bind"</c> is refused by the communication
/// arm but not by the owner arm's equivalent form. Kept on purpose in this commit, which must change no answer
/// (<c>RefuseAppOnlyWriteCharacterizationTests</c>); task 015 slice 4b commit 3 normalises in one place.</para>
/// <para><b>Fails closed (uac-r2 condition 2).</b> A null table, access-column set or writer-only set answers
/// <see cref="AppOnlyColumnArm.Undecided"/>, never "no refusal". Pure: no I/O, no clock, no logging.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>InheritedAccessPermission.RefuseAppOnlyWrite</c>, which the
/// onboarding job cannot reach. Extension: <c>Spaarke.Dataverse</c> cannot reference the BFF, so the column arms move here and the
/// BFF method becomes their first caller; it keeps its signature, codes and wording. Cost of doing nothing: the bulk path would
/// need a second copy of an S2 precedence, and the two would drift.</para>
/// </remarks>
public static class AppOnlyColumnRule
{
    /// <summary>
    /// The <c>sdap.access.*</c> refusal codes of the arms. The BFF's <c>InheritedAccessPermission</c> constants are these values.
    /// The writer-only arm's code is <see cref="ServerOwnedColumnRule.WriterOnlyColumnCode"/> (the BFF's
    /// <c>RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode</c>).
    /// </summary>
    public static class Codes
    {
        /// <summary><see cref="AppOnlyColumnArm.Narrowing"/> (<c>InheritedAccessPermission.AppOnlyDocumentWriteReasonCode</c>).</summary>
        public const string Narrowing = "sdap.access.document_access_server_only";

        /// <summary><see cref="AppOnlyColumnArm.DocumentLink"/> (<c>InheritedAccessPermission.AppOnlyDocumentLinkWriteReasonCode</c>).</summary>
        public const string DocumentLink = "sdap.access.document_link_server_only";

        /// <summary><see cref="AppOnlyColumnArm.DocumentBffColumn"/> (<c>InheritedAccessPermission.AppOnlyDocumentBffColumnWriteReasonCode</c>).</summary>
        public const string DocumentBffColumn = "sdap.access.document_bff_column_server_only";

        /// <summary><see cref="AppOnlyColumnArm.SecureRoot"/> (<c>InheritedAccessPermission.AppOnlySecureRootWriteReasonCode</c>).</summary>
        public const string SecureRoot = "sdap.access.secure_root_server_only";

        /// <summary><see cref="AppOnlyColumnArm.AccessColumn"/> (<c>InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode</c>).</summary>
        public const string AccessColumn = "sdap.access.access_column_server_only";

        /// <summary><see cref="AppOnlyColumnArm.BffOwnedCommunication"/> (<c>InheritedAccessPermission.BffOwnedCommunicationColumnReasonCode</c>).</summary>
        public const string BffOwnedCommunication = "sdap.access.communication_bff_column_server_only";

        /// <summary><see cref="AppOnlyColumnArm.Owner"/> (<c>InheritedAccessPermission.AppOnlyOwnerWriteReasonCode</c>).</summary>
        public const string Owner = "sdap.access.owner_server_only";

        /// <summary><see cref="AppOnlyColumnArm.Creator"/> (<c>InheritedAccessPermission.AppOnlyCreatorWriteReasonCode</c>).</summary>
        public const string Creator = "sdap.access.creator_server_only";

        /// <summary><see cref="AppOnlyColumnArm.Undecided"/>: an input was missing, so the rule refused (fail closed).</summary>
        public const string Undecided = "sdap.access.column_rule_undecided";
    }

    /// <summary>
    /// The first column arm that refuses <paramref name="keys"/> on <paramref name="table"/>, with the column it names, or
    /// <see langword="null"/> when no column arm refuses. Pure: it reads nothing.
    /// </summary>
    /// <param name="table">The table, trimmed and already validated as a table name by the caller. Matched in any case.</param>
    /// <param name="keys">The payload's keys as given, in payload order, in any form a writer sends.</param>
    /// <param name="appOnly">True unless the write runs as its caller (the BFF's <c>WriteIdentity.Caller</c>). False skips the
    /// secure-root and access-column arms.</param>
    /// <param name="isSecureRoot">True when the table is a secure root (the BFF's <c>RecordTableKind.Root</c>).</param>
    /// <param name="accessColumns">The table's access-column set, or the empty set when it has none. Null answers
    /// <see cref="AppOnlyColumnArm.Undecided"/>.</param>
    /// <param name="writerOnlyColumns">The table's writer-only columns, or the empty set when it has none. Null answers
    /// <see cref="AppOnlyColumnArm.Undecided"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is null.</exception>
    public static AppOnlyColumnHit? FirstRefusal(
        string? table,
        IEnumerable<string> keys,
        bool appOnly,
        bool isSecureRoot,
        IReadOnlySet<string>? accessColumns,
        IReadOnlySet<string>? writerOnlyColumns)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var given = keys as IReadOnlyList<string> ?? keys.ToList();

        if (table is null || accessColumns is null || writerOnlyColumns is null)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.Undecided, given.Count > 0 ? given[0] ?? string.Empty : string.Empty);
        }

        var columns = given.Select(ServerOwnedColumnRule.NormalizeColumn).ToList();
        var isDocument = string.Equals(table, RecordColumnSets.DocumentTable, StringComparison.OrdinalIgnoreCase);

        // The narrowing value and record (document, communication), and a document's submission marker. Ordinal: the key is
        // lower case once normalised.
        if (RecordColumnSets.NarrowingRecordTables.Contains(table)
            && columns.FirstOrDefault(k => k == RecordColumnSets.AccessPermissionColumn
                                           || k == RecordColumnSets.DocumentAccessRecordColumn
                                           || (isDocument && k == RecordColumnSets.SubmissionMarkerColumn)) is { } narrowing)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.Narrowing, narrowing);
        }

        if (isDocument && columns.FirstOrDefault(RecordColumnSets.DocumentLinkColumns.Contains) is { } link)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.DocumentLink, link);
        }

        if (isDocument && columns.FirstOrDefault(RecordColumnSets.BffOwnedDocumentColumns.Contains) is { } owned)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.DocumentBffColumn, owned);
        }

        if (appOnly && isSecureRoot && columns.FirstOrDefault(RecordColumnSets.SecureRootColumns.Contains) is { } root)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.SecureRoot, root);
        }

        if (appOnly && columns.FirstOrDefault(accessColumns.Contains) is { } access)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.AccessColumn, access);
        }

        // Every identity from here. The writer-only and communication arms normalise the normalised key again and trim it, as
        // the BFF's RecordTableRules.RefuseWriterOnlyColumns and BffOwnedCommunicationColumnIn did (see the remarks).
        if (writerOnlyColumns.Count > 0
            && columns.Select(c => ServerOwnedColumnRule.NormalizeColumn(c).Trim()).FirstOrDefault(writerOnlyColumns.Contains) is { } writerOnly)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.WriterOnly, writerOnly);
        }

        if (ServerOwnedColumnRule.BffOwnedCommunicationColumnIn(table, columns) is { } communication)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.BffOwnedCommunication, communication);
        }

        if (columns.FirstOrDefault(RecordColumnSets.OwnerColumns.Contains) is { } owner)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.Owner, owner);
        }

        if (columns.FirstOrDefault(RecordColumnSets.CreatorColumns.Contains) is { } creator)
        {
            return new AppOnlyColumnHit(AppOnlyColumnArm.Creator, creator);
        }

        return null;
    }
}

/// <summary>The arms of <see cref="AppOnlyColumnRule.FirstRefusal"/>, in precedence order, and <see cref="Undecided"/>.</summary>
public enum AppOnlyColumnArm
{
    /// <summary>A document's or a communication's Access Permission or own-narrowing record, or a document's submission marker.</summary>
    Narrowing,

    /// <summary>A document's D7 link columns (<see cref="RecordColumnSets.DocumentLinkColumns"/>).</summary>
    DocumentLink,

    /// <summary>A document's BFF-owned columns (<see cref="RecordColumnSets.BffOwnedDocumentColumns"/>).</summary>
    DocumentBffColumn,

    /// <summary>A secure root's secure flag, access columns or container (<see cref="RecordColumnSets.SecureRootColumns"/>); app-only.</summary>
    SecureRoot,

    /// <summary>One of the table's access columns (the caller's set); app-only.</summary>
    AccessColumn,

    /// <summary>One of the table's writer-only columns (the caller's set); every identity.</summary>
    WriterOnly,

    /// <summary>A BFF-owned column of a communication or its thread (<see cref="RecordColumnSets.BffOwnedCommunicationColumns"/>).</summary>
    BffOwnedCommunication,

    /// <summary>A row's owner (<see cref="RecordColumnSets.OwnerColumns"/>), on every table.</summary>
    Owner,

    /// <summary>A row's creator (<see cref="RecordColumnSets.CreatorColumns"/>), on every table.</summary>
    Creator,

    /// <summary>An input was missing, so nothing could be decided; the caller refuses (fail closed).</summary>
    Undecided,
}

/// <summary>The first column arm a payload trips, and the column it names.</summary>
/// <param name="Arm">The arm that refused.</param>
/// <param name="Column">The column, as the arm matched it: the normalised key (for <see cref="AppOnlyColumnArm.WriterOnly"/> and
/// <see cref="AppOnlyColumnArm.BffOwnedCommunication"/>, normalised again and trimmed); for <see cref="AppOnlyColumnArm.Undecided"/>,
/// the first key as given, or the empty string.</param>
public sealed record AppOnlyColumnHit(AppOnlyColumnArm Arm, string Column)
{
    /// <summary>The refusal code of <see cref="Arm"/> (<see cref="AppOnlyColumnRule.Codes"/>).</summary>
    public string Code => Arm switch
    {
        AppOnlyColumnArm.Narrowing => AppOnlyColumnRule.Codes.Narrowing,
        AppOnlyColumnArm.DocumentLink => AppOnlyColumnRule.Codes.DocumentLink,
        AppOnlyColumnArm.DocumentBffColumn => AppOnlyColumnRule.Codes.DocumentBffColumn,
        AppOnlyColumnArm.SecureRoot => AppOnlyColumnRule.Codes.SecureRoot,
        AppOnlyColumnArm.AccessColumn => AppOnlyColumnRule.Codes.AccessColumn,
        AppOnlyColumnArm.WriterOnly => ServerOwnedColumnRule.WriterOnlyColumnCode,
        AppOnlyColumnArm.BffOwnedCommunication => AppOnlyColumnRule.Codes.BffOwnedCommunication,
        AppOnlyColumnArm.Owner => AppOnlyColumnRule.Codes.Owner,
        AppOnlyColumnArm.Creator => AppOnlyColumnRule.Codes.Creator,
        _ => AppOnlyColumnRule.Codes.Undecided,
    };
}
