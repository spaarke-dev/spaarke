using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// The write of a key-field change that gives the right another family, parent, filing type or filing date: the application's, in one request with the change's other
/// fields. This part holds what comes before it, the person's own rights (<see cref="CallerMayMakeChangeAsync"/>) and the closed set of columns (<see cref="ApplicationColumns"/>). The
/// write itself is in <see cref="ApplyAsync"/>.
/// </summary>
internal static partial class IpKeyFieldChange
{
    /// <summary>
    /// Every column of a right this change writes as the application, a closed set: the key fields, the family stamp, which is written with the family, the columns
    /// derived from them, the filing date, and the person. The entry date is not among them: this route changes none.
    /// Enforced by: <c>IpKeyFieldApplicationWriteGuardTests</c>.
    /// </summary>
    internal static readonly IReadOnlySet<string> ApplicationColumns = ((string[])
    [
        IpIdentity.OfficeColumn, IpIdentity.IpTypeColumn, IpIdentity.FilingTypeColumn, IpIdentity.ApplicationNumberColumn, IpIdentity.InternationalNumberColumn,
        IpClassificationRules.ParentColumn, IpFamilyInvariant.FamilyColumn, IpFamilyInvariant.StampColumn, "sprk_entitysize", "sprk_markform", "sprk_kindofmark", "sprk_register",
        .. IpIdentity.DerivedColumns,
        IpBaseDateMap.FilingDateColumn, IpKeyChangePerson.Column,
    ]).ToHashSet(StringComparer.Ordinal);

    /// <summary>The right's row of the application's write, conditional on <paramref name="version"/>, each value in the type of its column.
    /// <c>null</c> for a column outside <see cref="ApplicationColumns"/> or a value that is not of its column's kind: nothing is written then. Pure.</summary>
    internal static Entity? RowForApplication(Guid id, long version, IReadOnlyDictionary<string, object> fields)
    {
        var row = new Entity(IpFamilyInvariant.RightTable, id) { RowVersion = version.ToString(CultureInfo.InvariantCulture) };
        foreach (var (column, value) in fields)
        {
            if (!ApplicationColumns.Contains(column))
                return null;
            var field = FieldsByTable[IpFamilyInvariant.RightTable].FirstOrDefault(f => f.Column == column);
            switch (value)
            {
                case DBNull:
                    row[column] = null;
                    break;
                case Guid target when field is { Kind: FieldKind.Lookup, Table: { } table }:
                    row[column] = new EntityReference(table, target);
                    break;
                case long option when field is { Kind: FieldKind.Choice }:
                    row[column] = new OptionSetValue(checked((int)option));
                    break;
                case string text when field is null or { Kind: FieldKind.Text }:
                    row[column] = text;
                    break;
                case DateTime or EntityReference when field is null:
                    row[column] = value;
                    break;
                default:
                    return null;
            }
        }

        return row;
    }

    /// <summary>The columns of <see cref="ApplicationColumns"/> that may be under field-level security: exactly the ones this route decides and the person. Any other
    /// column that is refuses the change. Enforced by: <c>IpKeyFieldApplicationWriteGuardTests</c>.</summary>
    internal static readonly IReadOnlyList<string> DecidedHere =
    [
        IpIdentity.FilingTypeColumn, IpClassificationRules.ParentColumn, IpFamilyInvariant.FamilyColumn, IpFamilyInvariant.StampColumn, IpBaseDateMap.FilingDateColumn,
        IpKeyChangePerson.Column,
    ];

    /// <summary>
    /// What Dataverse asks of a person who writes this change, asked AS THAT PERSON on the records themselves, in this order: Read, Write and Append on the right;
    /// then, for each lookup that gets another record, Read of that record and AppendTo on it. A cleared lookup needs nothing more. A parent that is replaced or
    /// cleared needs Read of the parent the right has too, and another family Read of the family the right has, each with the same answer. Last, none of
    /// <paramref name="written"/>, the columns of the application's write, is under field-level security, but the filing type, the parent, the family with its stamp and the
    /// filing date, which this route decides, and the column that records the person (<see cref="DecidedHere"/>). <c>null</c>: all of it is there.
    /// A right that is missing is 403 <c>record_creation.denied</c>, one answer for a record that is not there and one the person can't read; a question that got no
    /// answer is 503. Nothing has been written.
    /// </summary>
    private static async Task<IResult?> CallerMayMakeChangeAsync(
        Guid id, IReadOnlyDictionary<string, object?> change, IReadOnlyDictionary<string, object?> stored, IEnumerable<string> written, Guid person,
        IDataverseUserClient user, ILogger logger, string traceId, CancellationToken ct)
    {
        const AccessRights onTheRight = AccessRights.Read | AccessRights.Write | AccessRights.Append;
        var asked = new CallerQuestions(user);
        string? missing = null;
        try
        {
            var rights = await CallerWriteAuthorization.RightsOnAsync(asked, person, EntitySetByTable[IpFamilyInvariant.RightTable], id, ct).ConfigureAwait(false);
            if (!rights.HasFlag(onTheRight))
                missing = "the right";

            foreach (var field in FieldsByTable[IpFamilyInvariant.RightTable])
            {
                if (missing is not null)
                    break;
                if (field.Kind != FieldKind.Lookup || !Changed(change, stored, field.Column))
                    continue;

                async Task<bool> MayReadAsync(Guid record) =>
                    (await asked.GetAsync($"{field.EntitySet}({record:D})?$select={field.Table}id", ct).ConfigureAwait(false)).IsSuccess;

                if (field.Column is IpClassificationRules.ParentColumn or IpFamilyInvariant.FamilyColumn && stored.GetValueOrDefault(field.Column) is Guid earlier
                    && !await MayReadAsync(earlier).ConfigureAwait(false))
                {
                    missing = field.Column;
                    continue;
                }

                if (change[field.Column] is not Guid target)
                    continue;
                if (!await MayReadAsync(target).ConfigureAwait(false)
                    || !(await CallerWriteAuthorization.CheckCallerMayAppendToAsync(
                            asked, person, [new DataverseWriteItemMapper.MappedLookup(field.Column, field.Table!, field.EntitySet!, target)], ct)
                        .ConfigureAwait(false)).Succeeded)
                {
                    missing = field.Column;
                }
            }

            if (missing is null)
            {
                var (answered, secured) = await CallerWriteAuthorization.SecuredColumnOfAsync(asked, IpFamilyInvariant.RightTable,
                    [.. written.Except(DecidedHere, StringComparer.Ordinal)], ct).ConfigureAwait(false);
                if (!answered)
                    return CallerFailure(DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The columns were not answered."), traceId);
                missing = secured;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: a question about the caller's rights faulted ({ExceptionType}); nothing was changed (traceId={TraceId})",
                id, ex.GetType().Name, traceId);
            return CallerFailure(DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The caller's rights were not answered."), traceId);
        }

        if (missing is null)
            return null;

        logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} | Asked: {Asked} | Unanswered: {Unanswered} (traceId={TraceId})",
            id, RecordCreationRefusal.DeniedCode, missing, asked.OneWasNotAnswered, traceId);
        return CallerFailure(asked.OneWasNotAnswered
            ? DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The caller's rights were not answered.")
            : DataverseUserResponse.Fail(StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode, "The caller's rights do not allow the change."), traceId);
    }

    /// <summary>
    /// The rights the person holds on one record, asked as them. Throws when Dataverse gave no answer (<see cref="CallerQuestions"/>): it is not a "no".
    /// </summary>
    private static async Task<AccessRights> AnsweredRightsAsync(IDataverseUserClient user, Guid person, string entitySet, Guid recordId, CancellationToken ct)
    {
        var asked = new CallerQuestions(user);
        var rights = await CallerWriteAuthorization.RightsOnAsync(asked, person, entitySet, recordId, ct).ConfigureAwait(false);
        return asked.OneWasNotAnswered ? throw new InvalidOperationException("The person's rights on a record were not answered.") : rights;
    }

    /// <summary>
    /// The person's client for questions only: it notes whether one of them got no answer, which the shared checks answer like a right that is missing. It writes
    /// nothing: every write throws.
    /// </summary>
    /// <remarks>
    /// <para>An answer is a success with the content that was asked for, a 403 or a 404. Everything else is none: a 401 is about the sign-in, not about the record, and a
    /// success that can't be read is given on as a failure, so nobody reads a "yes" from it either.</para>
    /// <para>A 400 is a question Dataverse did not take, so it is no answer, with one exception. The rights on a record are refused with it for every table whose records have none
    /// of their own (0x80040800, an organization-owned or a business-owned one). There the table's privilege is asked next, and the definition read for it says how the table
    /// is owned: only that makes the 400 an answer.</para>
    /// </remarks>
    private sealed class CallerQuestions(IDataverseUserClient user) : IDataverseUserClient
    {
        private const string RightsQuestion = "RetrievePrincipalAccess";
        private const string PrivilegeQuestion = "RetrieveUserSetOfPrivilegesByNames";
        private bool _notAnswered;
        private bool _rightsNotTaken;

        internal bool OneWasNotAnswered => _notAnswered || _rightsNotTaken;

        public async Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            var answer = await user.GetAsync(relativePath, cancellationToken).ConfigureAwait(false);
            if (answer.IsSuccess && !Readable(relativePath, answer.Body))
                answer = DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The answer could not be read.");

            if (answer.IsSuccess)
            {
                if (Text(answer.Body, "OwnershipType") is "OrganizationOwned" or "BusinessOwned")
                    _rightsNotTaken = false;
            }
            else if (answer.StatusCode == StatusCodes.Status400BadRequest && relativePath.Contains(RightsQuestion, StringComparison.Ordinal))
            {
                _rightsNotTaken = true;
            }
            else if (answer.StatusCode is not (StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound))
            {
                _notAnswered = true;
            }

            return answer;
        }

        /// <summary>Whether a success carries what <paramref name="question"/> asked for: the person's id, the rights, a list of privileges that answers for each one named, how a
        /// table is owned, or the id a row was asked for (its one selected column). A list of rows is read by the check that asked for it: an empty one is an answer.</summary>
        private static bool Readable(string question, JsonElement? body)
        {
            if (body is not { ValueKind: JsonValueKind.Object } answer)
                return false;
            if (question.StartsWith("WhoAmI", StringComparison.Ordinal))
                return HasId(answer, "UserId");
            if (question.Contains(RightsQuestion, StringComparison.Ordinal))
                return Text(answer, "AccessRights") is not null;
            if (question.Contains(PrivilegeQuestion, StringComparison.Ordinal))
                return PrivilegesNamedIn(question).All(name => CallerRecordAccessProbe.ReadPrivilegeResponse(answer.GetRawText(), name) is not null);

            var parts = question.Split('?', 2);
            if (!parts[0].EndsWith(')'))
                return true;
            return parts[0].StartsWith("EntityDefinitions(", StringComparison.Ordinal)
                ? Text(answer, "OwnershipType") is not null
                : HasId(answer, parts[^1].Replace("$select=", string.Empty, StringComparison.Ordinal));
        }

        private static string[] PrivilegesNamedIn(string question)
        {
            const string names = "?@p1=";
            return JsonSerializer.Deserialize<string[]>(Uri.UnescapeDataString(question[(question.IndexOf(names, StringComparison.Ordinal) + names.Length)..]))!;
        }

        private static bool HasId(JsonElement body, string name) => Guid.TryParse(Text(body, name), out var id) && id != Guid.Empty;

        private static string? Text(JsonElement? body, string name) =>
            body is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw Refused();

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw Refused();

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw Refused();

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw Refused();

        private static NotSupportedException Refused() => new("This client only asks.");
    }
}
