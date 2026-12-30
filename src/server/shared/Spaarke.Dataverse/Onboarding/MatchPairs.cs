using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Onboarding;

/// <summary>The staged file with the pairs a person may confirm (data-onboarding task 034, slice 10). The job writes it, the BFF reads it.</summary>
public sealed record MatchPairsFile
{
    /// <summary>The batch.</summary>
    [JsonPropertyName("batchId")]
    public required Guid BatchId { get; init; }

    /// <summary>The map run whose rows were compared.</summary>
    [JsonPropertyName("mapRunId")]
    public required Guid MapRunId { get; init; }

    /// <summary>The batch's mapping version.</summary>
    [JsonPropertyName("mappingVersion")]
    public required int MappingVersion { get; init; }

    /// <summary>The hash of the mapping.</summary>
    [JsonPropertyName("mappingHash")]
    public required string MappingHash { get; init; }

    /// <summary>The pairs, at most <see cref="MatchPairs.MaxPairs"/>.</summary>
    [JsonPropertyName("pairs")]
    public required IReadOnlyList<MatchPair> Pairs { get; init; }
}

/// <summary>Two sides that count as one: a source row, and the record or the row that would stand for it.</summary>
public sealed record MatchPair
{
    /// <summary>Why a person has to confirm it: one or more of <see cref="MatchPairs.Kinds"/>, each once, in ordinal order.</summary>
    [JsonPropertyName("kinds")]
    public required IReadOnlyList<string> Kinds { get; init; }

    /// <summary>The table of both sides.</summary>
    [JsonPropertyName("table")]
    public required string Table { get; init; }

    /// <summary>The dedupe rule that ties them.</summary>
    [JsonPropertyName("rule")]
    public required string Rule { get; init; }

    /// <summary>The row that is left out or takes the record.</summary>
    [JsonPropertyName("row")]
    public required MatchSide Row { get; init; }

    /// <summary>The row that stands for it; null when a record does.</summary>
    [JsonPropertyName("standingRow"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MatchSide? StandingRow { get; init; }

    /// <summary>The record that stands for it; null when a row does.</summary>
    [JsonPropertyName("recordId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RecordId { get; init; }

    /// <summary>The columns that were compared, in ordinal order of their names.</summary>
    [JsonPropertyName("columns")]
    public required IReadOnlyList<MatchColumn> Columns { get; init; }

    /// <summary>The table only: a pair holds a person's or a firm's data.</summary>
    public override string ToString() => $"{nameof(MatchPair)} {{ {nameof(Table)} = {Table} }}";
}

/// <summary>What the job knows about a source row of a pair.</summary>
public sealed record MatchSide
{
    /// <summary>The row's source id.</summary>
    [JsonPropertyName("sourceId")]
    public required string SourceId { get; init; }

    /// <summary>The row's display name; null when its values are withheld or it has none.</summary>
    [JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    /// <summary>Whether the row is Secure or stands under a Secure record or row; null: not decided.</summary>
    [JsonPropertyName("isSecure")]
    public required bool? IsSecure { get; init; }

    /// <summary>The rank of the level the row gets (<see cref="AccessPermissionLevels.RankOf"/>); null: not decided.</summary>
    [JsonPropertyName("accessRank")]
    public required int? AccessRank { get; init; }

    /// <summary>Whether the values of the row are left out of the file: always when it is Secure or that is not decided.</summary>
    [JsonIgnore]
    public bool IsWithheld => IsSecure is not false;

    /// <summary>The access facts only.</summary>
    public override string ToString() => $"{nameof(MatchSide)} {{ {nameof(IsSecure)} = {IsSecure} }}";
}

/// <summary>A compared column. The values are in the one text form of <see cref="MatchValue"/>.</summary>
public sealed record MatchColumn
{
    /// <summary>The column.</summary>
    [JsonPropertyName("column")]
    public required string Column { get; init; }

    /// <summary>The column's Dataverse type.</summary>
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    /// <summary>How the column stores a date; null for another type.</summary>
    [JsonPropertyName("dateTimeBehavior"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DateTimeBehavior { get; init; }

    /// <summary>The value of <see cref="MatchPair.Row"/>; null: blank.</summary>
    [JsonPropertyName("row")]
    public string? Row { get; init; }

    /// <summary>The value of <see cref="MatchPair.StandingRow"/>; null: blank, or a record stands for the row.</summary>
    [JsonPropertyName("standing")]
    public string? Standing { get; init; }

    /// <summary>The column only.</summary>
    public override string ToString() => $"{nameof(MatchColumn)} {{ {nameof(Column)} = {Column} }}";
}

/// <summary>The question whether a person confirmed a pair: what a confirmation's record states, without a value.</summary>
public sealed record MatchQuestion
{
    /// <summary>The map run whose rows were compared.</summary>
    [JsonPropertyName("mapRunId")]
    public required Guid MapRunId { get; init; }

    /// <summary>The mapping version.</summary>
    [JsonPropertyName("mappingVersion")]
    public required int MappingVersion { get; init; }

    /// <summary>The hash of the mapping.</summary>
    [JsonPropertyName("mappingHash")]
    public required string MappingHash { get; init; }

    /// <summary>The kinds of the pair, as <see cref="MatchPair.Kinds"/>.</summary>
    [JsonPropertyName("kinds")]
    public required IReadOnlyList<string> Kinds { get; init; }

    /// <summary>The table of both sides.</summary>
    [JsonPropertyName("table")]
    public required string Table { get; init; }

    /// <summary>The id of the pair (<see cref="MatchPairs.IdOf"/>), made from the batch, the run, the table and both sides.</summary>
    [JsonPropertyName("pairId")]
    public required Guid PairId { get; init; }

    /// <summary>The record of the pair, or null when a row stands for the other.</summary>
    [JsonPropertyName("recordId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? RecordId { get; init; }

    /// <summary>The hash of what is confirmed (<see cref="MatchPairs.HashOf"/>), values of both sides included.</summary>
    [JsonPropertyName("hash")]
    public required string Hash { get; init; }

    /// <summary>The question about <paramref name="pair"/> of <paramref name="file"/>.</summary>
    /// <param name="file">The file that holds the pair.</param>
    /// <param name="pair">The pair.</param>
    /// <param name="recordValues">As for <see cref="MatchPairs.HashOf"/>.</param>
    public static MatchQuestion Of(MatchPairsFile file, MatchPair pair, IReadOnlyDictionary<string, string?>? recordValues) => new()
    {
        Hash = MatchPairs.HashOf(file, pair, recordValues),
        PairId = MatchPairs.IdOf(file.BatchId, file.MapRunId, pair),
        MapRunId = file.MapRunId,
        MappingVersion = file.MappingVersion,
        MappingHash = file.MappingHash,
        Kinds = pair.Kinds,
        Table = pair.Table,
        RecordId = pair.RecordId,
    };

    /// <summary>Whether every part of it is there and in the form that <see cref="Of"/> gives it.</summary>
    public bool IsValid() =>
        MapRunId != Guid.Empty && PairId != Guid.Empty && MappingVersion >= 0 && MatchPairs.IsHash(MappingHash) && MatchPairs.IsHash(Hash)
        && Table is { Length: > 0 and <= 64 } && Table.All(c => c is '_' or (>= 'a' and <= 'z') or (>= '0' and <= '9'))
        && MatchPairs.AreKinds(Kinds) && Kinds.Contains(MatchPairs.KindRecord) == (RecordId is { } id && id != Guid.Empty)
        && (RecordId is null || Kinds.Contains(MatchPairs.KindRecord));

    /// <summary>Whether <paramref name="other"/> asks exactly the same.</summary>
    public bool IsSameAs(MatchQuestion? other) =>
        other is not null && MapRunId == other.MapRunId && MappingVersion == other.MappingVersion && PairId == other.PairId && RecordId == other.RecordId
        && string.Equals(MappingHash, other.MappingHash, StringComparison.Ordinal) && string.Equals(Hash, other.Hash, StringComparison.Ordinal)
        && string.Equals(Table, other.Table, StringComparison.Ordinal)
        && Kinds is not null && other.Kinds is not null && Kinds.SequenceEqual(other.Kinds, StringComparer.Ordinal);
}

/// <summary>Why a pair cannot be confirmed by anybody.</summary>
public enum MatchPairBar
{
    /// <summary>Not judged. The default: a judgment nobody made allows nothing.</summary>
    NotJudged,

    /// <summary>It can be confirmed.</summary>
    None,

    /// <summary>A row of it is Secure, stands under a Secure one, or that is not decided.</summary>
    Secure,

    /// <summary>The row left out is more restricted than what stands for it.</summary>
    MoreRestricted,

    /// <summary>How restricted a side is, is not known.</summary>
    AccessNotKnown,
}

/// <summary>What a record holds of the facts <see cref="MatchPairs.BarOf"/> judges.</summary>
/// <param name="AccessRank">The rank of its level; null: not known.</param>
public readonly record struct MatchRecordAccess(int? AccessRank);

/// <summary>
/// The rules about a pair that a person confirms: its shape, its id, its hash, and whether it can be confirmed at all. The one definition,
/// for the BFF, which shows and records it, and the import job, which writes the file and uses the answer.
/// </summary>
/// <remarks>
/// <para><b>The hash</b> covers the batch, the map run, the mapping, the kinds, the table, the rule, both ids and every compared column of
/// both sides, each part with its length, so that no two pairs give one text. It holds for that map run only.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="PersonAnswersContract"/>, which carries the question. Extension: it
/// knows neither values nor a file. Cost of doing nothing: the BFF and the job would each make a hash, and one could confirm what the other did
/// not show.</para>
/// </remarks>
public static class MatchPairs
{
    /// <summary>The most pairs of one file.</summary>
    public const int MaxPairs = 1000;

    /// <summary>The most bytes of the file. The job writes no larger one, and the BFF reads none.</summary>
    public const int MaxFileBytes = 4 * 1024 * 1024;

    /// <summary>The most columns of one pair.</summary>
    public const int MaxColumns = 100;

    /// <summary>The action code of a confirmation's Decision Record.</summary>
    public const string ConfirmActionCode = "onboarding.match.confirm";

    /// <summary>Only a dedupe key ties a source row to a record.</summary>
    public const string KindRecord = "record";

    /// <summary>A dropped row is what a guarded lookup names.</summary>
    public const string KindMoved = "moved";

    /// <summary>A dropped row and the one that stands for it differ in a column about access or in a guarded lookup.</summary>
    public const string KindDiffers = "differs";

    /// <summary>The kinds, in ordinal order.</summary>
    public static IReadOnlyList<string> Kinds { get; } = [KindDiffers, KindMoved, KindRecord];

    /// <summary>Whether <paramref name="kinds"/> are those of one pair: each once and in order, and <see cref="KindRecord"/> alone.</summary>
    public static bool AreKinds(IReadOnlyList<string>? kinds) =>
        kinds is { Count: > 0 } && kinds.SequenceEqual(Kinds.Where(kinds.Contains)) && (kinds.Count == 1 || !kinds.Contains(KindRecord));

    /// <summary>Whether <paramref name="hash"/> is 64 lower-case hex characters.</summary>
    public static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);

    /// <summary>The first thing about <paramref name="pair"/> that is not as the job writes it, by its member's name, or null.</summary>
    public static string? InvalidMember(MatchPair? pair)
    {
        if (pair is null)
        {
            return "pair";
        }

        if (!AreKinds(pair.Kinds))
        {
            return "kinds";
        }

        var isRecord = pair.Kinds.Contains(KindRecord);

        if (string.IsNullOrWhiteSpace(pair.Table))
        {
            return "table";
        }

        if (string.IsNullOrWhiteSpace(pair.Rule))
        {
            return "rule";
        }

        if (string.IsNullOrWhiteSpace(pair.Row?.SourceId) || !IsRank(pair.Row.AccessRank))
        {
            return "row";
        }

        if (isRecord ? pair.StandingRow is not null
            : string.IsNullOrWhiteSpace(pair.StandingRow?.SourceId) || !IsRank(pair.StandingRow.AccessRank)
                || string.Equals(pair.StandingRow.SourceId, pair.Row.SourceId, StringComparison.Ordinal))
        {
            return "standingRow";
        }

        if (isRecord ? pair.RecordId is null || pair.RecordId == Guid.Empty : pair.RecordId is not null)
        {
            return "recordId";
        }

        if (pair.Columns is not { Count: > 0 and <= MaxColumns } columns
            || columns.Any(column => string.IsNullOrWhiteSpace(column?.Column) || !MatchValue.Takes(column.Type, column.DateTimeBehavior))
            || columns.Zip(columns.Skip(1)).Any(next => string.CompareOrdinal(next.First.Column, next.Second.Column) >= 0))
        {
            return "columns";
        }

        // A withheld side states nothing, and a pair with a record states nothing about the record.
        if ((pair.Row.IsWithheld && (pair.Row.Name is not null || columns.Any(column => column.Row is not null)))
            || (pair.StandingRow?.IsWithheld == true && (pair.StandingRow.Name is not null || columns.Any(column => column.Standing is not null)))
            || (isRecord && columns.Any(column => column.Standing is not null)))
        {
            return "values";
        }

        return null;

        static bool IsRank(int? rank) => rank is null or (>= 0 and <= 2);
    }

    /// <summary>
    /// Whether anybody can confirm <paramref name="pair"/>. Not when a row of it is Secure or stands under a Secure one; not when the row left
    /// out is more restricted than what stands for it; and not when one of these is not known. What stands may be the stricter one.
    /// </summary>
    /// <param name="pair">The pair.</param>
    /// <param name="record">What the record holds now; needed when a record stands for the row.</param>
    public static MatchPairBar BarOf(MatchPair pair, MatchRecordAccess? record)
    {
        ArgumentNullException.ThrowIfNull(pair);
        if (pair.Row.IsWithheld || pair.StandingRow?.IsWithheld == true)
        {
            return MatchPairBar.Secure;
        }

        var standing = pair.StandingRow is { } row ? row.AccessRank : record?.AccessRank;
        return (pair.Row.AccessRank, standing) switch
        {
            ( >= 0 and <= 2, >= 0 and <= 2) => pair.Row.AccessRank > standing ? MatchPairBar.MoreRestricted : MatchPairBar.None,
            _ => MatchPairBar.AccessNotKnown,
        };
    }

    /// <summary>The id of a pair in one map run: from the batch, the map run, the table and both ids.</summary>
    public static Guid IdOf(Guid batchId, Guid mapRunId, MatchPair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var text = new StringBuilder();
        AppendIdentity(text, "onboarding-match-pair", batchId, mapRunId, pair);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())).AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>The hash of what a person confirms: 64 lower-case hex characters.</summary>
    /// <param name="file">The file that holds the pair.</param>
    /// <param name="pair">The pair.</param>
    /// <param name="recordValues">For a pair with a record: the record's value in every compared column, in the form of
    /// <see cref="MatchValue"/>, with null for blank. Null for a pair of two rows.</param>
    /// <exception cref="ArgumentException">The record's values are not given, are given for two rows, or leave a column out: a value that
    /// could not be read is never taken for a blank one.</exception>
    public static string HashOf(MatchPairsFile file, MatchPair pair, IReadOnlyDictionary<string, string?>? recordValues)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(pair);
        if ((pair.RecordId is not null) != (recordValues is not null))
        {
            throw new ArgumentException("The values of the record are given for a pair with a record, and for no other.", nameof(recordValues));
        }

        var text = new StringBuilder();
        AppendIdentity(text, "onboarding-match-hash-v1", file.BatchId, file.MapRunId, pair);
        Append(text, file.MappingVersion.ToString(CultureInfo.InvariantCulture));
        Append(text, file.MappingHash);
        Append(text, pair.Rule);
        Append(text, pair.Kinds.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var kind in pair.Kinds)
        {
            Append(text, kind);
        }

        Append(text, pair.Columns.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var column in pair.Columns)
        {
            var standing = column.Standing;
            if (recordValues is not null && !recordValues.TryGetValue(column.Column, out standing))
            {
                throw new ArgumentException($"The record's value of {column.Column} is not given.", nameof(recordValues));
            }

            Append(text, column.Column);
            Append(text, column.Type);
            Append(text, column.Row);
            Append(text, standing);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void AppendIdentity(StringBuilder text, string purpose, Guid batchId, Guid mapRunId, MatchPair pair)
    {
        Append(text, purpose);
        Append(text, batchId.ToString("D"));
        Append(text, mapRunId.ToString("D"));
        Append(text, pair.Table);
        Append(text, pair.Row.SourceId);
        Append(text, pair.StandingRow?.SourceId);
        Append(text, pair.RecordId?.ToString("D"));
    }

    /// <summary>A part with its length, so that two parts never run into each other; a missing one is not an empty one.</summary>
    private static void Append(StringBuilder text, string? part) =>
        text.Append(part is null ? "-" : part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part).Append('|');
}

/// <summary>
/// The one text form of a column's value: from a record as the SDK gives it, and as the Web API gives it to a person's read. Blank is null.
/// </summary>
/// <remarks>
/// <para>Text is taken as it is, trailing blanks and case included; an empty text is blank, as Dataverse stores none. A number is written
/// without zeros at its end. A choice is its number, a lookup its id. A date is the day, or the second, by the column's behaviour.</para>
/// <para>A value of another type than the column's throws: it is not known, and not blank.</para>
/// </remarks>
public static class MatchValue
{
    private const string DateOnly = "DateOnly";
    private const string UserLocal = "UserLocal";
    private const string TimeZoneIndependent = "TimeZoneIndependent";

    /// <summary>Whether a value of the column type has a text form.</summary>
    public static bool Takes(string? type, string? dateTimeBehavior) => type switch
    {
        "String" or "Memo" or "Integer" or "BigInt" or "Decimal" or "Double" or "Money" or "Picklist" or "State" or "Status" or "Boolean"
            or "Lookup" or "Customer" or "Owner" => dateTimeBehavior is null,
        "DateTime" => dateTimeBehavior is DateOnly or UserLocal or TimeZoneIndependent,
        _ => false,
    };

    /// <summary>The form of a value as the SDK gives it.</summary>
    /// <exception cref="FormatException">The value is not one of the column's type.</exception>
    public static string? Of(object? value, string type, string? dateTimeBehavior) => (type, value) switch
    {
        _ when !Takes(type, dateTimeBehavior) => throw NotOf(type),
        (_, null) => null,
        ("String" or "Memo", string text) => text.Length == 0 ? null : text,
        ("Integer", int number) => Number(number),
        ("BigInt", long number) => Number(number),
        ("Decimal", decimal number) => Number(number),
        ("Money", Money money) => Number(money.Value),
        ("Double", double number) => Real(number),
        ("Picklist" or "State" or "Status", OptionSetValue choice) => Number(choice.Value),
        ("Boolean", bool flag) => flag ? "true" : "false",
        ("Lookup" or "Customer" or "Owner", EntityReference reference) => Id(reference.Id),
        ("DateTime", DateTime date) => Date(date, dateTimeBehavior!),
        _ => throw NotOf(type),
    };

    /// <summary>The form of a value as the Web API gives it (a lookup by its <c>_column_value</c>).</summary>
    /// <exception cref="FormatException">The value is not one of the column's type.</exception>
    public static string? Of(JsonElement value, string type, string? dateTimeBehavior)
    {
        if (!Takes(type, dateTimeBehavior))
        {
            throw NotOf(type);
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                return null;
            case JsonValueKind.String when type is "String" or "Memo":
                return value.GetString() is { Length: > 0 } text ? text : null;
            case JsonValueKind.String when type is "Lookup" or "Customer" or "Owner":
                return value.TryGetGuid(out var id) ? Id(id) : throw NotOf(type);
            case JsonValueKind.String when type is "DateTime" && dateTimeBehavior == DateOnly:
                return System.DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    ? Date(day.ToDateTime(TimeOnly.MinValue), DateOnly) : throw NotOf(type);
            case JsonValueKind.String when type is "DateTime":
                return value.TryGetDateTimeOffset(out var moment) ? Date(moment.UtcDateTime, dateTimeBehavior!) : throw NotOf(type);
            case JsonValueKind.Number when type is "Integer" or "BigInt" or "Picklist" or "State" or "Status":
                return value.TryGetInt64(out var whole) ? Number(whole) : throw NotOf(type);
            case JsonValueKind.Number when type is "Decimal" or "Money":
                return value.TryGetDecimal(out var number) ? Number(number) : throw NotOf(type);
            case JsonValueKind.Number when type is "Double":
                return value.TryGetDouble(out var real) ? Real(real) : throw NotOf(type);
            case JsonValueKind.True or JsonValueKind.False when type is "Boolean":
                return value.GetBoolean() ? "true" : "false";
            default:
                throw NotOf(type);
        }
    }

    private static string Number(decimal number) => number == 0 ? "0" : number.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string Real(double number) => number == 0 ? "0" : number.ToString("R", CultureInfo.InvariantCulture);

    private static string? Id(Guid id) => id == Guid.Empty ? null : id.ToString("D");

    // A date of the SDK that has no kind is what the column stores: UTC, or the time as written.
    private static string Date(DateTime date, string behavior) => behavior switch
    {
        DateOnly => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        UserLocal => (date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        _ => date.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
    };

    private static FormatException NotOf(string? type) => new($"The value has no text form as {type}.");
}
