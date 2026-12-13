using System.Buffers;
using System.Text.Json;
using NodaTime.Text;
using Spaarke.Rules.Calendars;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli.Bundle;

/// <summary>The outcome of a bundle build: the bundle and its manifest, or the findings that stopped it.</summary>
/// <param name="Bundle">The bundle file's bytes (canonical JSON), or null when the build failed.</param>
/// <param name="Manifest">The manifest of that bundle, or null when the build failed.</param>
/// <param name="Findings">Why the build failed; empty on success.</param>
internal sealed record BundleResult(byte[]? Bundle, ReleaseManifest? Manifest, IReadOnlyList<CliFinding> Findings);

/// <summary>
/// Packs a loaded content tree into one release bundle and its manifest (task 201, FR-10, FR-13, design 5.1).
/// </summary>
/// <remarks>
/// <para><b>The bundle</b> is one canonical JSON document (<see cref="CanonicalJson"/>, RFC 8785: sorted keys, no whitespace, UTF-8, no
/// byte-order mark, no trailing newline), so the file's bytes are their own canonical form and its hash
/// (<see cref="ContentHash.OfCanonicalBytes"/>) is the bundle hash the manifest records and the importer verifies:
/// <c>{"artifacts":[{"content":{...},"hash":"sha256:...","kind":"rule","path":"rules/US/PAT/x.json"},...],"bundleFormat":"1.0",
/// "release":{"effectiveDate":"...","id":"...","versionLabel":"..."},"schemaVersion":"1.0"}</c>. Artifacts are in ordinal order of
/// path; each <c>content</c> is the file's canonical JSON, and each <c>hash</c> the content hash of that canonical JSON.</para>
/// <para><b>Determinism.</b> The hashed part is a function of the files' canonical JSON and the three release identity values only:
/// ordinal sorting, no culture, no timestamp (a calendar's own <c>recordedAt</c> instants are content, not a build time), no machine
/// path (paths are relative with <c>/</c>), and LF never matters because JSON whitespace is not written. The versions of the engine and
/// of the date library are build facts and are recorded in the manifest, not the bundle. A build time is recorded only when asked
/// (<see cref="BundleOptions.BuiltAt"/>), in the manifest.</para>
/// <para><b>Validation is the caller's.</b> The builder packs what it is given; the command validates the release first
/// (<see cref="Commands.ValidateCommand.Check"/>) and calls this only when there is no error.</para>
/// </remarks>
internal static class BundleBuilder
{

    /// <summary>The largest file <c>sprk_storedfile</c> holds, in bytes (<c>sprk_sizebytes</c>, docs/data-model/sprk_storedfile.md): a larger bundle cannot be imported.</summary>
    public const long StoredFileMaxBytes = int.MaxValue;

    /// <summary>Builds the bundle of <paramref name="tree"/>.</summary>
    /// <param name="tree">The loaded, validated content.</param>
    /// <param name="options">The release identity and build options.</param>
    /// <param name="maxBytes">The largest bundle accepted; the <c>sprk_storedfile</c> limit unless a test lowers it.</param>
    public static BundleResult Build(ContentTree tree, BundleOptions options, long maxBytes = StoredFileMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(options);

        var findings = new List<CliFinding>();
        var packed = new List<Packed>();
        foreach (var file in tree.Artifacts.OrderBy(a => a.Source, StringComparer.Ordinal))
        {
            if (Pack(file, findings) is { } artifact)
            {
                packed.Add(artifact);
            }
        }

        if (findings.Count > 0)
        {
            return new BundleResult(null, null, findings);
        }

        byte[] bundle;
        try
        {
            bundle = Write(packed, options);
        }
        catch (CanonicalJsonException ex)
        {
            // Wrapping a file in the bundle adds three levels of nesting, so a file near the depth limit can pass alone and fail here.
            findings.Add(CliFinding.Layout("BUNDLE-CANONICAL", string.Empty, "The bundle as a whole has no canonical form: " + ex.Message));
            return new BundleResult(null, null, findings);
        }

        if (bundle.Length > maxBytes)
        {
            findings.Add(CliFinding.Layout(
                "BUNDLE-SIZE",
                string.Empty,
                "The bundle is " + bundle.Length + " bytes; the limit is " + maxBytes + " bytes (sprk_storedfile holds at most " + StoredFileMaxBytes + "): split the release."));
            return new BundleResult(null, null, findings);
        }

        var artifacts = packed.Select(p => new ReleaseArtifact(p.Kind, p.Path, p.Hash, p.Bytes, p.Assurance)).ToList();
        var manifest = new ReleaseManifest
        {
            ManifestFormat = ReleaseManifest.SupportedManifestFormat,
            ReleaseId = options.ReleaseId,
            VersionLabel = options.VersionLabel,
            EffectiveDate = options.EffectiveDate,
            SchemaVersion = BundleEnvironment.SchemaVersion,
            EngineVersion = options.EngineVersion,
            DateLibraryVersion = BundleEnvironment.DateLibraryVersion,
            TzdbVersion = BundleEnvironment.TzdbVersion,
            BundleHash = ContentHash.OfCanonicalBytes(bundle),
            BundleBytes = bundle.Length,
            AssuranceCounts = ReleaseAssuranceCounts.Of(artifacts),
            Calendars = CalendarEntries(tree.Calendars),
            Artifacts = artifacts,
            BuiltAt = options.BuiltAt,
        };
        return new BundleResult(bundle, manifest, findings);
    }

    private sealed record Packed(string Kind, string Path, string Hash, long Bytes, string Assurance, byte[] Canonical);

    private static Packed? Pack(ContentFile file, List<CliFinding> findings)
    {
        byte[] canonical;
        try
        {
            canonical = CanonicalJson.Canonicalize(file.Json);
        }
        catch (CanonicalJsonException ex)
        {
            // A file the canonical form refuses (a duplicate key, a number that would round) has no safe identity: it cannot be in a release.
            findings.Add(new CliFinding(Spaarke.Rules.Model.ContentSeverity.Error, "BUNDLE-CANONICAL", file.Source, ex.Pointer, ex.Message));
            return null;
        }

        string? assurance = null;
        using (var document = JsonDocument.Parse(canonical))
        {
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("assurance", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                assurance = value.GetString();
            }
        }

        if (!ReleaseAssuranceTiers.IsKnown(assurance))
        {
            findings.Add(new CliFinding(
                Spaarke.Rules.Model.ContentSeverity.Error,
                "BUNDLE-ASSURANCE",
                file.Source,
                "/assurance",
                "The file has no assurance tier of migrated-draft, helios-draft or authored-draft; a release holds no file without one."));
            return null;
        }

        return new Packed(file.Kind, file.Source, ContentHash.OfCanonicalBytes(canonical), canonical.Length, assurance!, canonical);
    }

    private static byte[] Write(List<Packed> packed, BundleOptions options)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("bundleFormat", ReleaseManifest.SupportedBundleFormat);
            writer.WriteString("schemaVersion", BundleEnvironment.SchemaVersion);

            writer.WriteStartObject("release");
            writer.WriteString("id", options.ReleaseId);
            writer.WriteString("versionLabel", options.VersionLabel);
            if (options.EffectiveDate is not null)
            {
                writer.WriteString("effectiveDate", options.EffectiveDate);
            }

            writer.WriteEndObject();

            writer.WriteStartArray("artifacts");
            foreach (var artifact in packed)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", artifact.Kind);
                writer.WriteString("path", artifact.Path);
                writer.WriteString("hash", artifact.Hash);
                writer.WritePropertyName("content");
                writer.WriteRawValue(artifact.Canonical);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        // The writer's own order is not the canonical one (and its escaping is its own): canonicalise the whole document, once, so the
        // file is byte for byte what CanonicalJson says and its hash can be checked by anyone with a canonicaliser.
        return CanonicalJson.Canonicalize(buffer.WrittenMemory);
    }

    private static List<ReleaseCalendar> CalendarEntries(CalendarSet? set)
    {
        if (set is null)
        {
            return [];
        }

        var entries = new List<ReleaseCalendar>();
        foreach (var calendar in set.Calendars.OrderBy(c => c.CalendarId, StringComparer.Ordinal))
        {
            var sources = calendar.Kind == CalendarKind.Union
                ? calendar.Members.Select(id => set.Find(id)).OfType<OfficeCalendar>()
                : [calendar];
            var provisional = sources
                .SelectMany(source => source.ClosedDays)
                .Where(day => day.Provisional && day.WithdrawnAt is null)
                .Select(day => LocalDatePattern.Iso.Format(day.Date))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();
            entries.Add(new ReleaseCalendar(
                calendar.CalendarId,
                calendar.Office,
                calendar.Kind == CalendarKind.Union ? "union" : "office",
                calendar.CalendarVersion,
                LocalDatePattern.Iso.Format(calendar.Coverage.Start),
                LocalDatePattern.Iso.Format(calendar.Coverage.End),
                provisional));
        }

        return entries;
    }
}
