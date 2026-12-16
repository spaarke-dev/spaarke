using System.Globalization;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (FR-10; design §5.3 v0.4.2; Helios review R-01): a right's identity — office + IP type +
/// identity number + identity discriminator, held by the alternate key <c>sprk_ipright_identity</c>. The BFF writes the
/// identity columns on every right save; a caller never sets them (a value it sends is replaced).
/// </summary>
/// <remarks>
/// <para><b>Identity number</b>: the office-canonical application number, else the office-canonical international number, through the
/// ONE normaliser (<see cref="IpNumberNormalizer.IdentityNumber"/>, at the right's office); null when the right has neither, and a right with no number is not keyed (two
/// Planned rights at one office with no number are both accepted). <b>Discriminator</b>: the filing type's discriminator part
/// (<c>UP</c> on <c>EP-PAT-UP</c>), else <c>BASE</c>; never null. Tasks 052 and 053 extend <see cref="DeriveAsync"/> with the
/// class, design and repeat parts, so the create and the key-field change keep one derive.</para>
/// <para><b>Office-canonical identity (DEF-27, #4057).</b> The identity number is the office-canonical form, so one number typed
/// two ways is one identity: at <c>EP</c>, <c>EP23123456.7</c> and <c>23123456.7</c> both key <c>231234567</c>; at <c>WO</c>,
/// <c>PCT/US2023/050012</c> and <c>US2023/050012</c> both key <c>US2023050012</c>. The right's office's ST.3 code is read for it
/// (a right with no office keys the plain normalised form). The normalised number columns keep the plain
/// <see cref="IpNumberNormalizer.Normalise"/> form, as printed.</para>
/// <para><b>Duplicates.</b> The alternate key refuses a second right with the same identity (HTTP 412, platform code
/// <c>0x80060892</c>); the create path confirms the collision on the identity (<see cref="DuplicateQuery"/>; the right has other
/// alternate keys) and refuses it with <see cref="IpErrorCodes.IdentityDuplicate"/> (409).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs; no number is ever logged.</para>
/// </remarks>
internal static class IpIdentity
{
    internal const string OfficeColumn = IpNumbering.OfficeColumn;
    internal const string IpTypeColumn = IpNumbering.IpTypeColumn;
    internal const string FilingTypeColumn = IpNumbering.FilingTypeColumn;
    internal const string ApplicationNumberColumn = IpIdentityRules.ApplicationNumberColumn;
    internal const string ApplicationNumberNormColumn = IpIdentityRules.ApplicationNumberNormColumn;
    internal const string InternationalNumberColumn = IpIdentityRules.InternationalNumberColumn;
    internal const string InternationalNumberNormColumn = IpIdentityRules.InternationalNumberNormColumn;
    internal const string IdentityNumberColumn = IpIdentityRules.IdentityNumberColumn;
    internal const string DiscriminatorColumn = IpIdentityRules.DiscriminatorColumn;

    /// <summary>The filing-type reference table and its discriminator-part column.</summary>
    internal const string FilingTypeTable = IpNumbering.FilingTypeTable;
    internal const string FilingTypeDiscriminatorColumn = IpIdentityRules.FilingTypeDiscriminatorColumn;

    /// <summary>The discriminator of a right whose filing type adds no part.</summary>
    internal const string BaseDiscriminator = IpIdentityRules.BaseDiscriminator;

    /// <summary>The columns the BFF derives on every right save (never a caller's).</summary>
    internal static readonly IReadOnlyList<string> DerivedColumns =
        [ApplicationNumberNormColumn, InternationalNumberNormColumn, IdentityNumberColumn, DiscriminatorColumn];

    /// <summary>
    /// The identity of a right with <paramref name="applicationNumber"/> and <paramref name="internationalNumber"/> as printed
    /// and its filing type's <paramref name="discriminatorPart"/>. Pure; task 029b: the shared core's (<see cref="IpIdentityRules.Derive"/>).
    /// </summary>
    internal static IpIdentityValues Derive(
        string? officeSt3Code, string? applicationNumber, string? internationalNumber, string? discriminatorPart) =>
        IpIdentityRules.Derive(officeSt3Code, applicationNumber, internationalNumber, discriminatorPart);

    /// <summary>The create path's pre-write rule over <see cref="DeriveAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpIdentity",
            "spaarke-ip-module-r1 FR-10 (design §5.3): the BFF writes a right's identity number and discriminator on every save; " +
            "a caller's value is replaced. The alternate key refuses a duplicate identity."),
        DeriveAsync);

    /// <summary>
    /// The identity columns of a right <paramref name="row"/> (any other table is admitted unchanged). The filing type's
    /// discriminator part is read through <paramref name="read"/>: a filing type that does not exist is the uniform not-found,
    /// and one that cannot be read is undecided (<see cref="IpErrorCodes.CheckFailed"/>, fail closed), never <c>BASE</c>.
    /// </summary>
    internal static async Task<PreWriteResult> DeriveAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!string.Equals(row.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase))
            return PreWriteResult.Admit;

        // Task 029b: the shared core (IpIdentityRules.Plan) decides; its facts are read as before the move, in the same order: the
        // filing type's discriminator part, then the office's ST.3 code (DEF-27: the identity number is office-canonical). A record
        // that does not exist is the uniform not-found; one that cannot be read is undecided (fail closed).
        var input = new IpIdentityRow(row.Lookup(FilingTypeColumn), row.Lookup(OfficeColumn), row.Text(ApplicationNumberColumn),
            row.Text(InternationalNumberColumn));
        var step = await IpRuleFactAdapters.Loaders(read, null).RunAsync(refs => IpIdentityRules.Plan(input, refs), ct).ConfigureAwait(false);
        return step is IpRuleStep.Derived derived
            ? PreWriteResult.Add(derived.Values.ToColumns())
            : IpRuleFactAdapters.ToResult(step);
    }

    /// <summary>
    /// The Web API path of a right by its identity key (task 012 notes; acceptance criterion 12): the office lookup is spelled
    /// <c>_sprk_officeid_value</c> (the key column's Web API name), text values are quoted with any quote doubled, and the GUID
    /// is bare and lowercase (ADR-044). For a retrieve or upsert by identity (intake, feeds, onboarding matching). A right with
    /// no identity number has no key.
    /// </summary>
    internal static string WebApiKeyPath(Guid officeId, long ipType, string identityNumber, string discriminator)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identityNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(discriminator);
        return string.Create(CultureInfo.InvariantCulture,
            $"sprk_iprights(_{OfficeColumn}_value={officeId:D},{IpTypeColumn}={ipType},{IdentityNumberColumn}='{Quote(identityNumber)}'," +
            $"{DiscriminatorColumn}='{Quote(discriminator)}')");
    }

    /// <summary>
    /// The app-only query that confirms a 412 on a right create was the identity key (the right has other alternate keys: the
    /// wizard run, the reference number and the landing source): at most one right with this identity, its id only.
    /// </summary>
    internal static QueryExpression DuplicateQuery(Guid officeId, long ipType, string identityNumber, string discriminator)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identityNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(discriminator);
        var query = new QueryExpression(IpFamilyInvariant.RightTable)
        {
            ColumnSet = new ColumnSet("sprk_iprightid"),
            TopCount = 1,
        };
        query.Criteria.AddCondition(OfficeColumn, ConditionOperator.Equal, officeId);
        query.Criteria.AddCondition(IpTypeColumn, ConditionOperator.Equal, checked((int)ipType));
        query.Criteria.AddCondition(IdentityNumberColumn, ConditionOperator.Equal, identityNumber);
        query.Criteria.AddCondition(DiscriminatorColumn, ConditionOperator.Equal, discriminator);
        return query;
    }

    private static string Quote(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
