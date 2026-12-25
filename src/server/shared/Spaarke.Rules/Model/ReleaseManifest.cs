using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Canonical;

namespace Spaarke.Rules.Model;

/// <summary>The kinds of artifact a release bundle holds, spelled as in the manifest and the bundle (task 201).</summary>
public static class ReleaseArtifactKinds
{
    /// <summary><c>calendars/**.json</c>: an office calendar or a union of them.</summary>
    public const string Calendar = "calendar";

    /// <summary><c>catalog/*.json</c>: the Action and Task type catalog of one area, or the shared GENERIC catalog.</summary>
    public const string Catalog = "catalog";

    /// <summary><c>parameters/*.json</c>: a parameter set.</summary>
    public const string Parameters = "parameters";

    /// <summary><c>rules/{JUR}/{AREA}/*.json</c>: one rule version.</summary>
    public const string Rule = "rule";

    /// <summary><c>signal-map/*.json</c>: a signal map.</summary>
    public const string SignalMap = "signalMap";

    /// <summary>The closed set, in ordinal order.</summary>
    public static IReadOnlyList<string> All { get; } = [Calendar, Catalog, Parameters, Rule, SignalMap];
}

/// <summary>The assurance tiers a manifest counts, spelled as in the content files (the schema's <c>assurance</c> set).</summary>
public static class ReleaseAssuranceTiers
{
    /// <summary>Assembled by the migration tool from legacy rules.</summary>
    public const string MigratedDraft = "migrated-draft";

    /// <summary>Assembled from Helios seed data.</summary>
    public const string HeliosDraft = "helios-draft";

    /// <summary>Newly written.</summary>
    public const string AuthoredDraft = "authored-draft";

    /// <summary>True when <paramref name="value"/> is one of the three draft tiers (there is no verified tier in R1).</summary>
    public static bool IsKnown(string? value) => value is MigratedDraft or HeliosDraft or AuthoredDraft;
}

/// <summary>One content file in a release: what it is, where it was, and the hash of its canonical JSON.</summary>
/// <param name="Kind">One of <see cref="ReleaseArtifactKinds"/>.</param>
/// <param name="Path">The path under the content folder, with <c>/</c> separators (<c>rules/US/PAT/US-PAT-ISSUE-FEE.json</c>). Unique in a release.</param>
/// <param name="Hash">The content hash of the file's canonical JSON (<see cref="ContentHash"/>), the same value the bundle carries for it.</param>
/// <param name="Bytes">The length of the file's canonical JSON in UTF-8 bytes.</param>
/// <param name="Assurance">The file's assurance tier (<see cref="ReleaseAssuranceTiers"/>).</param>
public sealed record ReleaseArtifact(string Kind, string Path, string Hash, long Bytes, string Assurance);

/// <summary>
/// One calendar of a release, with the days a roll over its coverage must treat with care: the closed days the office has not
/// published yet (task 204, <see cref="Calendars.CalendarClosedDay.Provisional"/>). For a union (EPO) the provisional days are those of its members.
/// </summary>
/// <param name="CalendarId">The calendar id (<c>USPTO</c>, <c>EPO</c>, <c>EPO-MUNICH</c>).</param>
/// <param name="Office">The WIPO ST.3 office code.</param>
/// <param name="Kind"><c>office</c> or <c>union</c>.</param>
/// <param name="CalendarVersion">The calendar release label (<c>2027.1</c>) stamped on outcomes.</param>
/// <param name="CoverageFrom">First day of the maintained range, ISO <c>uuuu-MM-dd</c>.</param>
/// <param name="CoverageTo">Last day of the maintained range, ISO <c>uuuu-MM-dd</c>.</param>
/// <param name="ProvisionalDays">Closed days not yet published by the office, ISO dates in ascending order; empty when there are none.</param>
public sealed record ReleaseCalendar(
    string CalendarId,
    string Office,
    string Kind,
    string CalendarVersion,
    string CoverageFrom,
    string CoverageTo,
    IReadOnlyList<string> ProvisionalDays);

/// <summary>
/// How many artifacts of a release carry each assurance tier. <see cref="Verified"/> is always 0 in R1: the schema has no verified
/// tier and the validator rejects one, so a release cannot hold a verified artifact; the field is there so a reader sees the zero.
/// </summary>
/// <param name="MigratedDraft">Artifacts assembled by the migration tool.</param>
/// <param name="HeliosDraft">Artifacts assembled from Helios seed data.</param>
/// <param name="AuthoredDraft">Artifacts newly written.</param>
/// <param name="Verified">Always 0 in R1.</param>
public sealed record ReleaseAssuranceCounts(int MigratedDraft, int HeliosDraft, int AuthoredDraft, int Verified = 0)
{
    /// <summary>The counts of <paramref name="artifacts"/>.</summary>
    public static ReleaseAssuranceCounts Of(IEnumerable<ReleaseArtifact> artifacts)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        int migrated = 0, helios = 0, authored = 0;
        foreach (var artifact in artifacts)
        {
            switch (artifact.Assurance)
            {
                case ReleaseAssuranceTiers.MigratedDraft:
                    migrated++;
                    break;
                case ReleaseAssuranceTiers.HeliosDraft:
                    helios++;
                    break;
                case ReleaseAssuranceTiers.AuthoredDraft:
                    authored++;
                    break;
            }
        }

        return new ReleaseAssuranceCounts(migrated, helios, authored);
    }
}

/// <summary>
/// The manifest of one release bundle (design 5.1, spec FR-10 and FR-13): who the release is, the hash and size of the bundle, the
/// versions it was built with, the calendars (with their provisional days), every artifact with its content hash, and the
/// assurance tier counts. The CLI (<c>build-bundle</c>, task 201) writes it; the importer (task 210) reads it, verifies the bundle
/// against it (<see cref="FindBundleMismatch"/>) and copies its identity to the <c>sprk_ruleset</c> row.
/// </summary>
/// <remarks>
/// <para><b>Determinism.</b> The manifest is a pure function of the release content and the build options: no machine path, no
/// culture, and no time unless the caller supplies <see cref="BuiltAt"/>, which is recorded outside the hashed bundle and does not
/// change <see cref="BundleHash"/>. Signing is not part of R1 (assumption A2): <see cref="BundleHash"/> is the integrity check.</para>
/// <para><b>Pure.</b> This type reads and writes bytes and strings only. Files are the caller's.</para>
/// </remarks>
public sealed record ReleaseManifest
{
    /// <summary>The manifest format this build writes and reads.</summary>
    public const string SupportedManifestFormat = "1.0";

    /// <summary>The bundle format this build writes and reads (the <c>bundleFormat</c> property of the bundle document).</summary>
    public const string SupportedBundleFormat = "1.0";

    /// <summary>The longest release id (the <c>sprk_releaseid</c> column is Text 100).</summary>
    public const int MaxReleaseIdLength = 100;

    /// <summary>The longest version label (the <c>sprk_versionlabel</c> column is Text 50).</summary>
    public const int MaxVersionLabelLength = 50;

    private static readonly Regex ReleaseIdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._/-]*\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex VersionLabelPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]*\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly HashSet<string> PropertyNames = new(StringComparer.Ordinal)
    {
        "manifestFormat", "releaseId", "versionLabel", "effectiveDate", "schemaVersion", "engineVersion", "dateLibraryVersion",
        "tzdbVersion", "bundleHash", "bundleBytes", "assuranceCounts", "calendars", "artifacts", "builtAt",
    };

    /// <summary><see cref="SupportedManifestFormat"/>.</summary>
    public required string ManifestFormat { get; init; }

    /// <summary>The release id, unique per environment (<c>docketing/us/2027.Q1.1</c>); at most <see cref="MaxReleaseIdLength"/> characters.</summary>
    public required string ReleaseId { get; init; }

    /// <summary>The human release label (<c>2027.Q1.1</c>, <c>2027.Q1-draft</c>); at most <see cref="MaxVersionLabelLength"/> characters.</summary>
    public required string VersionLabel { get; init; }

    /// <summary>The date the release takes effect, ISO <c>uuuu-MM-dd</c>, or null when none was given.</summary>
    public string? EffectiveDate { get; init; }

    /// <summary>The rule schema version the content is written in (<see cref="RuleDocument.SupportedSchemaVersion"/>).</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The engine (<c>Spaarke.Rules</c>) version the release was built against.</summary>
    public required string EngineVersion { get; init; }

    /// <summary>The date library the calendars and rules are computed with (NodaTime and its version).</summary>
    public required string DateLibraryVersion { get; init; }

    /// <summary>The time-zone database the date library is pinned to (<see cref="PinnedTimeZoneData.PinnedTzdbVersion"/>).</summary>
    public required string TzdbVersion { get; init; }

    /// <summary>The content hash of the bundle file: <see cref="ContentHash"/> over its bytes, which are canonical JSON.</summary>
    public required string BundleHash { get; init; }

    /// <summary>The length of the bundle file in bytes.</summary>
    public required long BundleBytes { get; init; }

    /// <summary>How many artifacts carry each assurance tier.</summary>
    public required ReleaseAssuranceCounts AssuranceCounts { get; init; }

    /// <summary>The calendars of the release, in ordinal order of id.</summary>
    public required IReadOnlyList<ReleaseCalendar> Calendars { get; init; }

    /// <summary>Every artifact of the release, in ordinal order of path.</summary>
    public required IReadOnlyList<ReleaseArtifact> Artifacts { get; init; }

    /// <summary>
    /// When the bundle was built, if the caller chose to record it. Outside the hashed bundle: it never changes
    /// <see cref="BundleHash"/>, and two builds that differ only here have the same bundle.
    /// </summary>
    public Instant? BuiltAt { get; init; }

    // The generated PrintMembers would call Instant.ToString(), which the purity guard bans (it formats with the thread culture),
    // and would print two long lists. The identity is what a log line needs.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ReleaseId = ").Append(ReleaseId)
            .Append(", VersionLabel = ").Append(VersionLabel)
            .Append(", BundleHash = ").Append(BundleHash)
            .Append(", Artifacts = ").Append(Artifacts.Count.ToString(CultureInfo.InvariantCulture));
        return true;
    }

    /// <summary>
    /// Checks the manifest against the bundle file's bytes, for the importer and for a later load (FR-13). Returns null when the
    /// bundle is the one this manifest describes, otherwise the reason, ready to show. In order: the size, the content hash (a
    /// changed bundle), then the manifest's own claims against what the bundle says: its format and schema version, the release id,
    /// label and effective date, and every artifact's kind, path, hash (recomputed from the artifact's content) and assurance tier,
    /// so a manifest edited after the build (a draft "promoted" by changing its label) is refused too. The manifest's calendar
    /// list, versions and build time are derived from the bundle's calendars and build and are not re-derived here: until
    /// signing (assumption A2) a manifest is only as trustworthy as the place it is kept.
    /// </summary>
    public string? FindBundleMismatch(ReadOnlyMemory<byte> bundle)
    {
        if (bundle.Length != BundleBytes)
        {
            return "The bundle is " + bundle.Length.ToString(CultureInfo.InvariantCulture) + " bytes but the manifest says "
                + BundleBytes.ToString(CultureInfo.InvariantCulture) + ".";
        }

        var actual = ContentHash.OfCanonicalBytes(bundle.Span);
        if (!string.Equals(actual, BundleHash, StringComparison.Ordinal))
        {
            return "The bundle hash " + actual + " does not match the manifest's " + BundleHash + ": the bundle was changed after it was built.";
        }

        try
        {
            using var document = JsonDocument.Parse(bundle);
            return FindClaimMismatch(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or CanonicalJsonException)
        {
            return "The bundle is not a release bundle: " + ex.Message;
        }
    }

    private string? FindClaimMismatch(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return "The bundle is not a JSON object.";
        }

        if (Text(root, "bundleFormat") != SupportedBundleFormat)
        {
            return "The bundle format is '" + Text(root, "bundleFormat") + "', not '" + SupportedBundleFormat + "'.";
        }

        if (Text(root, "schemaVersion") != SchemaVersion)
        {
            return "The bundle's schema version '" + Text(root, "schemaVersion") + "' is not the manifest's '" + SchemaVersion + "'.";
        }

        var release = root.GetProperty("release");
        if (Text(release, "id") != ReleaseId)
        {
            return "The bundle is release '" + Text(release, "id") + "' but the manifest says '" + ReleaseId + "'.";
        }

        if (Text(release, "versionLabel") != VersionLabel)
        {
            return "The bundle's version label '" + Text(release, "versionLabel") + "' is not the manifest's '" + VersionLabel + "'.";
        }

        if (Text(release, "effectiveDate") != EffectiveDate)
        {
            return "The bundle's effective date '" + (Text(release, "effectiveDate") ?? "none") + "' is not the manifest's '" + (EffectiveDate ?? "none") + "'.";
        }

        var artifacts = root.GetProperty("artifacts");
        if (artifacts.GetArrayLength() != Artifacts.Count)
        {
            return "The bundle holds " + artifacts.GetArrayLength().ToString(CultureInfo.InvariantCulture) + " artifacts but the manifest lists "
                + Artifacts.Count.ToString(CultureInfo.InvariantCulture) + ".";
        }

        var index = 0;
        foreach (var item in artifacts.EnumerateArray())
        {
            var listed = Artifacts[index++];
            var path = Text(item, "path");
            if (Text(item, "kind") != listed.Kind || path != listed.Path)
            {
                return "Artifact " + index.ToString(CultureInfo.InvariantCulture) + " of the bundle is " + Text(item, "kind") + " '" + path
                    + "' but the manifest lists " + listed.Kind + " '" + listed.Path + "'.";
            }

            var content = item.GetProperty("content");
            var computed = ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(content));
            if (Text(item, "hash") != listed.Hash || computed != listed.Hash)
            {
                return "The hash of '" + listed.Path + "' is " + computed + " in the bundle content but the manifest lists " + listed.Hash + ".";
            }

            var assurance = content.ValueKind == JsonValueKind.Object ? Text(content, "assurance") : null;
            if (assurance != listed.Assurance)
            {
                return "The assurance tier of '" + listed.Path + "' is '" + (assurance ?? "none") + "' in the bundle but the manifest lists '" + listed.Assurance + "'.";
            }
        }

        return null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// Checks the three values that name a release before it is built (the builder and the manifest apply the same rules): the id, the
    /// label and the optional effective date.
    /// </summary>
    /// <exception cref="ReleaseManifestException">One of them is not acceptable.</exception>
    public static void ValidateIdentity(string? releaseId, string? versionLabel, string? effectiveDate)
    {
        Require(
            releaseId is { Length: > 0 and <= MaxReleaseIdLength } && ReleaseIdPattern.IsMatch(releaseId),
            "/releaseId",
            "The release id is 1 to " + MaxReleaseIdLength + " letters, digits and . _ / - characters, starting with a letter or digit.");
        Require(
            versionLabel is { Length: > 0 and <= MaxVersionLabelLength } && VersionLabelPattern.IsMatch(versionLabel),
            "/versionLabel",
            "The version label is 1 to " + MaxVersionLabelLength + " letters, digits and . _ - characters, starting with a letter or digit.");
        Require(effectiveDate is null || IsIsoDate(effectiveDate), "/effectiveDate", "The effective date is an ISO date, uuuu-MM-dd.");
    }

    /// <summary>Checks every rule of the manifest itself; throws <see cref="ReleaseManifestException"/> on the first that fails.</summary>
    public void Validate()
    {
        Require(ManifestFormat == SupportedManifestFormat, "/manifestFormat", "The manifest format is '" + SupportedManifestFormat + "'.");
        ValidateIdentity(ReleaseId, VersionLabel, EffectiveDate);
        Require(!string.IsNullOrWhiteSpace(SchemaVersion), "/schemaVersion", "The schema version is required.");
        Require(!string.IsNullOrWhiteSpace(EngineVersion), "/engineVersion", "The engine version is required.");
        Require(!string.IsNullOrWhiteSpace(DateLibraryVersion), "/dateLibraryVersion", "The date library version is required.");
        Require(!string.IsNullOrWhiteSpace(TzdbVersion), "/tzdbVersion", "The time-zone database version is required.");
        Require(ContentHash.IsWellFormed(BundleHash), "/bundleHash", "The bundle hash is sha256: and 64 lowercase hexadecimal digits.");
        Require(BundleBytes > 0, "/bundleBytes", "The bundle size is positive.");

        string? previous = null;
        for (var i = 0; i < Artifacts.Count; i++)
        {
            var artifact = Artifacts[i];
            var pointer = "/artifacts/" + i.ToString(CultureInfo.InvariantCulture);
            Require(ReleaseArtifactKinds.All.Contains(artifact.Kind), pointer + "/kind", "The kind is one of " + string.Join(", ", ReleaseArtifactKinds.All) + ".");
            Require(!string.IsNullOrEmpty(artifact.Path), pointer + "/path", "The path is required.");
            Require(previous is null || string.CompareOrdinal(previous, artifact.Path) < 0, pointer + "/path", "Artifacts are listed in ascending ordinal order of path, one entry per path.");
            Require(ContentHash.IsWellFormed(artifact.Hash), pointer + "/hash", "The artifact hash is sha256: and 64 lowercase hexadecimal digits.");
            Require(artifact.Bytes >= 0, pointer + "/bytes", "The artifact size is not negative.");
            Require(ReleaseAssuranceTiers.IsKnown(artifact.Assurance), pointer + "/assurance", "The assurance tier is migrated-draft, helios-draft or authored-draft.");
            previous = artifact.Path;
        }

        Require(
            AssuranceCounts.Equals(ReleaseAssuranceCounts.Of(Artifacts)),
            "/assuranceCounts",
            "The assurance counts do not equal the tiers of the listed artifacts.");

        string? previousCalendar = null;
        for (var i = 0; i < Calendars.Count; i++)
        {
            var calendar = Calendars[i];
            var pointer = "/calendars/" + i.ToString(CultureInfo.InvariantCulture);
            Require(!string.IsNullOrEmpty(calendar.CalendarId), pointer + "/calendarId", "The calendar id is required.");
            Require(previousCalendar is null || string.CompareOrdinal(previousCalendar, calendar.CalendarId) < 0, pointer + "/calendarId", "Calendars are listed in ascending ordinal order of id, one entry per id.");
            Require(calendar.Kind is "office" or "union", pointer + "/kind", "The kind is office or union.");
            Require(!string.IsNullOrWhiteSpace(calendar.Office) && !string.IsNullOrWhiteSpace(calendar.CalendarVersion), pointer, "The office and the calendar version are required.");
            Require(IsIsoDate(calendar.CoverageFrom) && IsIsoDate(calendar.CoverageTo), pointer + "/coverageFrom", "The coverage dates are ISO dates, uuuu-MM-dd.");

            string? previousDay = null;
            for (var d = 0; d < calendar.ProvisionalDays.Count; d++)
            {
                var day = calendar.ProvisionalDays[d];
                Require(IsIsoDate(day), pointer + "/provisionalDays/" + d.ToString(CultureInfo.InvariantCulture), "A provisional day is an ISO date, uuuu-MM-dd.");
                Require(previousDay is null || string.CompareOrdinal(previousDay, day) < 0, pointer + "/provisionalDays/" + d.ToString(CultureInfo.InvariantCulture), "Provisional days are in ascending order, each once.");
                previousDay = day;
            }

            previousCalendar = calendar.CalendarId;
        }
    }

    /// <summary>
    /// The manifest as UTF-8 JSON: two-space indentation, LF line endings, one trailing LF, no byte-order mark, properties in a fixed
    /// order, no culture. The same manifest gives the same bytes. Validates first.
    /// </summary>
    /// <exception cref="ReleaseManifestException">The manifest breaks one of its rules.</exception>
    public byte[] ToUtf8()
    {
        Validate();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(
            buffer,
            new JsonWriterOptions { Indented = true, IndentSize = 2, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("manifestFormat", ManifestFormat);
            writer.WriteString("releaseId", ReleaseId);
            writer.WriteString("versionLabel", VersionLabel);
            if (EffectiveDate is not null)
            {
                writer.WriteString("effectiveDate", EffectiveDate);
            }

            writer.WriteString("schemaVersion", SchemaVersion);
            writer.WriteString("engineVersion", EngineVersion);
            writer.WriteString("dateLibraryVersion", DateLibraryVersion);
            writer.WriteString("tzdbVersion", TzdbVersion);
            writer.WriteString("bundleHash", BundleHash);
            writer.WriteNumber("bundleBytes", BundleBytes);

            writer.WriteStartObject("assuranceCounts");
            writer.WriteNumber(ReleaseAssuranceTiers.AuthoredDraft, AssuranceCounts.AuthoredDraft);
            writer.WriteNumber(ReleaseAssuranceTiers.HeliosDraft, AssuranceCounts.HeliosDraft);
            writer.WriteNumber(ReleaseAssuranceTiers.MigratedDraft, AssuranceCounts.MigratedDraft);
            writer.WriteNumber("verified", AssuranceCounts.Verified);
            writer.WriteEndObject();

            writer.WriteStartArray("calendars");
            foreach (var calendar in Calendars)
            {
                writer.WriteStartObject();
                writer.WriteString("calendarId", calendar.CalendarId);
                writer.WriteString("office", calendar.Office);
                writer.WriteString("kind", calendar.Kind);
                writer.WriteString("calendarVersion", calendar.CalendarVersion);
                writer.WriteString("coverageFrom", calendar.CoverageFrom);
                writer.WriteString("coverageTo", calendar.CoverageTo);
                writer.WriteStartArray("provisionalDays");
                foreach (var day in calendar.ProvisionalDays)
                {
                    writer.WriteStringValue(day);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteStartArray("artifacts");
            foreach (var artifact in Artifacts)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", artifact.Kind);
                writer.WriteString("path", artifact.Path);
                writer.WriteString("hash", artifact.Hash);
                writer.WriteNumber("bytes", artifact.Bytes);
                writer.WriteString("assurance", artifact.Assurance);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            if (BuiltAt is { } builtAt)
            {
                writer.WriteString("builtAt", InstantPattern.ExtendedIso.Format(builtAt));
            }

            writer.WriteEndObject();
        }

        buffer.Write("\n"u8);
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Reads a manifest. Strict: an unknown property, a missing required property, a wrong type or a broken rule is refused.</summary>
    /// <exception cref="ReleaseManifestException">The text is not a valid manifest.</exception>
    public static ReleaseManifest Parse(ReadOnlyMemory<byte> utf8Json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(
                utf8Json,
                new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 16, AllowDuplicateProperties = false });
        }
        catch (JsonException ex)
        {
            throw new ReleaseManifestException(string.Empty, "The manifest is not valid JSON: " + ex.Message, ex);
        }

        using (document)
        {
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, string.Empty, "The manifest is a JSON object.");
            foreach (var property in root.EnumerateObject())
            {
                Require(PropertyNames.Contains(property.Name), "/" + property.Name, "Unknown property.");
            }

            var manifest = new ReleaseManifest
            {
                ManifestFormat = RequiredString(root, "/manifestFormat", "manifestFormat"),
                ReleaseId = RequiredString(root, "/releaseId", "releaseId"),
                VersionLabel = RequiredString(root, "/versionLabel", "versionLabel"),
                EffectiveDate = OptionalString(root, "effectiveDate"),
                SchemaVersion = RequiredString(root, "/schemaVersion", "schemaVersion"),
                EngineVersion = RequiredString(root, "/engineVersion", "engineVersion"),
                DateLibraryVersion = RequiredString(root, "/dateLibraryVersion", "dateLibraryVersion"),
                TzdbVersion = RequiredString(root, "/tzdbVersion", "tzdbVersion"),
                BundleHash = RequiredString(root, "/bundleHash", "bundleHash"),
                BundleBytes = RequiredLong(root, "/bundleBytes", "bundleBytes"),
                AssuranceCounts = ReadCounts(Required(root, "/assuranceCounts", "assuranceCounts")),
                Calendars = ReadList(Required(root, "/calendars", "calendars"), "/calendars", ReadCalendar),
                Artifacts = ReadList(Required(root, "/artifacts", "artifacts"), "/artifacts", ReadArtifact),
                BuiltAt = ReadBuiltAt(root),
            };
            manifest.Validate();
            return manifest;
        }
    }

    /// <summary>Reads a manifest from JSON text (see <see cref="Parse(ReadOnlyMemory{byte})"/>).</summary>
    public static ReleaseManifest Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Parse(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetBytes(json));
    }

    private static ReleaseAssuranceCounts ReadCounts(JsonElement element)
    {
        Require(element.ValueKind == JsonValueKind.Object, "/assuranceCounts", "An object is required.");
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            ReleaseAssuranceTiers.MigratedDraft, ReleaseAssuranceTiers.HeliosDraft, ReleaseAssuranceTiers.AuthoredDraft, "verified",
        };
        foreach (var property in element.EnumerateObject())
        {
            Require(allowed.Contains(property.Name), "/assuranceCounts/" + property.Name, "Unknown assurance tier.");
        }

        return new ReleaseAssuranceCounts(
            RequiredInt(element, "/assuranceCounts/" + ReleaseAssuranceTiers.MigratedDraft, ReleaseAssuranceTiers.MigratedDraft),
            RequiredInt(element, "/assuranceCounts/" + ReleaseAssuranceTiers.HeliosDraft, ReleaseAssuranceTiers.HeliosDraft),
            RequiredInt(element, "/assuranceCounts/" + ReleaseAssuranceTiers.AuthoredDraft, ReleaseAssuranceTiers.AuthoredDraft),
            RequiredInt(element, "/assuranceCounts/verified", "verified"));
    }

    private static ReleaseCalendar ReadCalendar(JsonElement element, string pointer)
    {
        Closed(element, pointer, "calendarId", "office", "kind", "calendarVersion", "coverageFrom", "coverageTo", "provisionalDays");
        return new ReleaseCalendar(
            RequiredString(element, pointer + "/calendarId", "calendarId"),
            RequiredString(element, pointer + "/office", "office"),
            RequiredString(element, pointer + "/kind", "kind"),
            RequiredString(element, pointer + "/calendarVersion", "calendarVersion"),
            RequiredString(element, pointer + "/coverageFrom", "coverageFrom"),
            RequiredString(element, pointer + "/coverageTo", "coverageTo"),
            ReadList(Required(element, pointer + "/provisionalDays", "provisionalDays"), pointer + "/provisionalDays", (item, itemPointer) =>
            {
                Require(item.ValueKind == JsonValueKind.String, itemPointer, "A string is required.");
                return item.GetString()!;
            }));
    }

    private static ReleaseArtifact ReadArtifact(JsonElement element, string pointer)
    {
        Closed(element, pointer, "kind", "path", "hash", "bytes", "assurance");
        return new ReleaseArtifact(
            RequiredString(element, pointer + "/kind", "kind"),
            RequiredString(element, pointer + "/path", "path"),
            RequiredString(element, pointer + "/hash", "hash"),
            RequiredLong(element, pointer + "/bytes", "bytes"),
            RequiredString(element, pointer + "/assurance", "assurance"));
    }

    private static Instant? ReadBuiltAt(JsonElement root)
    {
        var text = OptionalString(root, "builtAt");
        if (text is null)
        {
            return null;
        }

        var parsed = InstantPattern.ExtendedIso.Parse(text);
        Require(parsed.Success, "/builtAt", "The build time is an ISO instant in UTC.");
        return parsed.Value;
    }

    private static List<T> ReadList<T>(JsonElement element, string pointer, Func<JsonElement, string, T> read)
    {
        Require(element.ValueKind == JsonValueKind.Array, pointer, "An array is required.");
        var list = new List<T>();
        var index = 0;
        foreach (var item in element.EnumerateArray())
        {
            list.Add(read(item, pointer + "/" + index.ToString(CultureInfo.InvariantCulture)));
            index++;
        }

        return list;
    }

    private static void Closed(JsonElement element, string pointer, params string[] names)
    {
        Require(element.ValueKind == JsonValueKind.Object, pointer, "An object is required.");
        var allowed = new HashSet<string>(names, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            Require(allowed.Contains(property.Name), pointer + "/" + property.Name, "Unknown property.");
        }
    }

    private static JsonElement Required(JsonElement element, string pointer, string name)
    {
        Require(element.TryGetProperty(name, out var value), pointer, "The property is required.");
        return value;
    }

    private static string RequiredString(JsonElement element, string pointer, string name)
    {
        var value = Required(element, pointer, name);
        Require(value.ValueKind == JsonValueKind.String, pointer, "A string is required.");
        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        Require(value.ValueKind == JsonValueKind.String, "/" + name, "A string is required.");
        return value.GetString();
    }

    private static long RequiredLong(JsonElement element, string pointer, string name)
    {
        var value = Required(element, pointer, name);
        Require(value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _), pointer, "An integer is required.");
        return value.GetInt64();
    }

    private static int RequiredInt(JsonElement element, string pointer, string name)
    {
        var value = Required(element, pointer, name);
        Require(value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _), pointer, "An integer is required.");
        return value.GetInt32();
    }

    private static bool IsIsoDate(string? text) => text is not null && LocalDatePattern.Iso.Parse(text).Success;

    private static void Require(bool condition, string pointer, string detail)
    {
        if (!condition)
        {
            throw new ReleaseManifestException(pointer, detail);
        }
    }
}

/// <summary>A release manifest is not valid: not JSON, a property missing or unknown, or one of its rules broken.</summary>
public sealed class ReleaseManifestException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ReleaseManifestException(string pointer, string detail, Exception? inner = null)
        : base(pointer.Length == 0 ? detail : pointer + ": " + detail, inner)
    {
        Pointer = pointer;
        Detail = detail;
    }

    /// <summary>The JSON pointer of the failing value; empty for the document root.</summary>
    public string Pointer { get; }

    /// <summary>The reason, without the pointer.</summary>
    public string Detail { get; }
}
