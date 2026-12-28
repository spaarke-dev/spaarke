using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Tests.Bundles;
using Spaarke.Rules.Tests.Validation;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;

namespace Sprk.Bff.Api.Tests.Services.Rules.Store;

/// <summary>
/// The committed rules release <c>content/docketing/releases/2027.Q1-draft</c> (task 212) as the importer receives it: the files exactly
/// as they are on disk (the bundle is pretty-printed there, not canonical), and the canonical bytes the manifest's hash is over.
/// </summary>
internal static class RulesReleaseFiles
{
    public const string ReleaseId = "docketing/us/2027.Q1-draft";
    public const string ManifestHash = "sha256:de3fe6e3f8be714a83ec6f78dce9686c02430d68bbeb88e999e374ed61b4ac97";

    private static readonly Lazy<string> Root = new(FindRoot);

    /// <summary>The folder of every committed release.</summary>
    public static string ReleasesFolder => Path.GetDirectoryName(Root.Value)!;

    public static byte[] OnDiskBundle { get; } = File.ReadAllBytes(Path.Combine(Root.Value, "bundle.json"));

    public static byte[] Manifest { get; } = File.ReadAllBytes(Path.Combine(Root.Value, "manifest.json"));

    public static byte[] CanonicalBundle { get; } = CanonicalJson.Canonicalize(OnDiskBundle);

    /// <summary>The bundle as a person would post it: the same JSON, indented (never canonical), whatever form the committed file is in.</summary>
    public static byte[] PrettyPrintedBundle() =>
        Encoding.UTF8.GetBytes(JsonNode.Parse(CanonicalBundle)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>The canonical bundle with <paramref name="edit"/> applied to its JSON tree, canonicalised again (a different bundle: its hash is not the manifest's).</summary>
    public static byte[] Edited(Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(CanonicalBundle)!.AsObject();
        edit(root);
        return CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(root.ToJsonString()));
    }

    /// <summary>The manifest with <paramref name="edit"/> applied to its JSON tree.</summary>
    public static byte[] EditedManifest(Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(Manifest)!.AsObject();
        edit(root);
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    /// <summary>A second release: the committed bundle under another release id, with its own manifest (hash, size; the artifacts are the same).</summary>
    public static (byte[] Bundle, byte[] Manifest) Another(string releaseId)
    {
        var bundle = Edited(root => root["release"]!["id"] = releaseId);
        var manifest = EditedManifest(root =>
        {
            root["releaseId"] = releaseId;
            root["bundleHash"] = ContentHash.OfCanonicalBytes(bundle);
            root["bundleBytes"] = bundle.Length;
        });
        return (bundle, manifest);
    }

    /// <summary>
    /// The committed release with a <c>stage</c> set on the named rules (rule key to stage): a different release content under the same id, with its
    /// own manifest (the rules' artifact hashes, the bundle hash and size), as a re-cut after task 606b would be. The committed release itself has no stage.
    /// </summary>
    public static (byte[] Bundle, byte[] Manifest) WithStages(IReadOnlyDictionary<string, string> stageByRuleKey)
    {
        var artifactHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var bundle = Edited(root =>
        {
            foreach (var artifact in root["artifacts"]!.AsArray().Select(a => a!.AsObject()))
            {
                if (artifact["kind"]!.GetValue<string>() != "rule"
                    || !stageByRuleKey.TryGetValue(artifact["content"]!["ruleKey"]!.GetValue<string>(), out var stage))
                {
                    continue;
                }

                artifact["content"]!["stage"] = stage;
                var hash = ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(artifact["content"]!.ToJsonString())));
                artifact["hash"] = hash;
                artifactHashes[artifact["path"]!.GetValue<string>()] = hash;
            }
        });
        var manifest = EditedManifest(root =>
        {
            foreach (var artifact in root["artifacts"]!.AsArray().Select(a => a!.AsObject()))
            {
                if (artifactHashes.TryGetValue(artifact["path"]!.GetValue<string>(), out var hash))
                {
                    artifact["hash"] = hash;
                }
            }

            root["bundleHash"] = ContentHash.OfCanonicalBytes(bundle);
            root["bundleBytes"] = bundle.Length;
        });
        return (bundle, manifest);
    }

    /// <summary>
    /// The committed release with the service-start flag set on the cycle of the named rule (task 405i): a release the engine loads and the
    /// import refuses.
    /// </summary>
    public static (byte[] Bundle, byte[] Manifest) WithServiceStartFlag(string ruleKey) =>
        WithRule(ruleKey, rule => rule["cycle"]!["paidOtherChannelBeforeServiceStart"] = true);

    /// <summary>The committed release with <paramref name="edit"/> applied to the named rule, under the same release id with its own manifest.</summary>
    public static (byte[] Bundle, byte[] Manifest) WithRule(string ruleKey, Action<JsonObject> edit) => WithRules([ruleKey], edit);

    /// <summary><see cref="WithRule"/> with the one <paramref name="edit"/> applied to each named rule.</summary>
    public static (byte[] Bundle, byte[] Manifest) WithRules(IReadOnlyList<string> ruleKeys, Action<JsonObject> edit)
    {
        return WithArtifacts(artifacts =>
        {
            foreach (var ruleKey in ruleKeys)
                edit(ContentOf(artifacts, "rule", "ruleKey", ruleKey));
        });
    }

    private static (byte[] Bundle, byte[] Manifest) WithArtifacts(Action<JsonArray> edit)
    {
        var artifacts = JsonNode.Parse(CanonicalBundle)!["artifacts"]!.AsArray();
        edit(artifacts);
        return Release(artifacts.Select(a => (a!["kind"]!.GetValue<string>(), a["path"]!.GetValue<string>(), a["content"]!)).ToList());
    }

    private static JsonObject ContentOf(JsonArray artifacts, string kind, string key, string value) =>
        artifacts.Single(a => a!["kind"]!.GetValue<string>() == kind && a["content"]![key]!.GetValue<string>() == value)!["content"]!.AsObject();

    /// <summary>The next-renewal rule <see cref="WithTriggerList"/> gives a list, and its two triggers: the filed and the Not payable Action of its Task type.</summary>
    public const string ListRuleKey = "US-TM-RENEWAL-NEXT";

    /// <summary>The triggers of <see cref="ListRuleKey"/> in <see cref="WithTriggerList"/>, in the rule's order.</summary>
    public static readonly string[] ListTriggers = ["US.TM.RENEWAL.FILED", "US.TM.RENEWAL.NOT_PAYABLE"];

    /// <summary>
    /// The committed release with the list <see cref="ListTriggers"/> as the trigger of <see cref="ListRuleKey"/> (task 405ad). The second one is
    /// a new Action type of the US trademark catalog, and the notPayableAction of the rule's due Task type.
    /// </summary>
    public static (byte[] Bundle, byte[] Manifest) WithTriggerList() => WithArtifacts(artifacts =>
    {
        var rule = ContentOf(artifacts, "rule", "ruleKey", ListRuleKey);
        rule["match"]!["trigger"] = new JsonArray(ListTriggers.Select(code => (JsonNode)code).ToArray());

        var catalog = ContentOf(artifacts, "catalog", "catalogId", "US-TM");
        var actions = catalog["actionTypes"]!.AsArray();
        var notPayable = actions.Single(a => a!["code"]!.GetValue<string>() == ListTriggers[0])!.DeepClone();
        notPayable["code"] = ListTriggers[1];
        actions.Add(notPayable);
        catalog["taskTypes"]!.AsArray().Single(t => t!["code"]!.GetValue<string>() == rule["cycle"]!["dueTaskType"]!.GetValue<string>())!["notPayableAction"] = ListTriggers[1];
    });

    /// <summary>The committed release with a marker of <paramref name="kind"/> in one rule (<see cref="UnknownMarkerCases"/>), with its own manifest: every hash agrees.</summary>
    public static ((byte[] Bundle, byte[] Manifest) Release, string RuleKey) WithMarker(string kind)
    {
        var (root, ruleKey, _) = UnknownMarkerCases.Put(CanonicalBundle, kind);
        return (Release(root["artifacts"]!.AsArray().Select(a => (a!["kind"]!.GetValue<string>(), a["path"]!.GetValue<string>(), a["content"]!)).ToList()), ruleKey);
    }

    /// <summary>A release of the given content files, under the committed release's id with its own manifest (task 405t).</summary>
    public static (byte[] Bundle, byte[] Manifest) Of(IEnumerable<ReleaseFile> files) =>
        Release(files.Select((file, i) => (file.Kind, file.Kind + "/" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture) + ".json", JsonNode.Parse(file.Json)!)).ToList());

    /// <summary>A committed release, exactly as on disk.</summary>
    public static (byte[] Bundle, byte[] Manifest) Committed(string versionLabel)
    {
        var folder = Path.Combine(Path.GetDirectoryName(Root.Value)!, versionLabel);
        return (File.ReadAllBytes(Path.Combine(folder, "bundle.json")), File.ReadAllBytes(Path.Combine(folder, "manifest.json")));
    }

    /// <summary>The version label (folder name) of every committed release.</summary>
    public static IReadOnlyList<string> CommittedVersionLabels() =>
        Directory.EnumerateFiles(Path.GetDirectoryName(Root.Value)!, "bundle.json", SearchOption.AllDirectories).Select(file => Path.GetFileName(Path.GetDirectoryName(file))!).ToList();

    /// <summary>The one refusal of a content_invalid answer, after the line with the count and the code (task 405t).</summary>
    public static string OnlyRefusalOf(ReleaseImportResult result)
    {
        var lines = result.Detail!.Split(" | ");
        if (lines.Length != 2 || lines[0] != "1 validator error(s): " + lines[1].Split(' ')[0])
        {
            throw new InvalidOperationException("Not one refusal: " + result.Detail);
        }

        return lines[1];
    }

    private static (byte[] Bundle, byte[] Manifest) Release(List<(string Kind, string Path, JsonNode Content)> files)
    {
        var artifacts = files.OrderBy(f => f.Path, StringComparer.Ordinal)
            .Select(f => (f.Kind, f.Path, f.Content, Bytes: CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(f.Content.ToJsonString()))))
            .ToList();
        var bundle = Edited(root => root["artifacts"] = new JsonArray(artifacts.Select(a => (JsonNode)new JsonObject
        {
            ["kind"] = a.Kind,
            ["path"] = a.Path,
            ["hash"] = ContentHash.OfCanonicalBytes(a.Bytes),
            ["content"] = a.Content.DeepClone(),
        }).ToArray()));
        var manifest = EditedManifest(root =>
        {
            root["artifacts"] = new JsonArray(artifacts.Select(a => (JsonNode)new JsonObject
            {
                ["kind"] = a.Kind,
                ["path"] = a.Path,
                ["hash"] = ContentHash.OfCanonicalBytes(a.Bytes),
                ["bytes"] = a.Bytes.Length,
                ["assurance"] = a.Content["assurance"]!.DeepClone(),
            }).ToArray());
            foreach (var tier in new[] { "migrated-draft", "helios-draft", "authored-draft" })
            {
                root["assuranceCounts"]![tier] = artifacts.Count(a => a.Content["assurance"]!.GetValue<string>() == tier);
            }

            root["bundleHash"] = ContentHash.OfCanonicalBytes(bundle);
            root["bundleBytes"] = bundle.Length;
        });
        return (bundle, manifest);
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing", "releases", "2027.Q1-draft");
            if (File.Exists(Path.Combine(candidate, "bundle.json")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("content/docketing/releases/2027.Q1-draft was not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>
/// An in-memory Dataverse for <c>sprk_ruleset</c> rows: create, update and a query that evaluates the top-level conditions the rules store
/// asks (Equal, NotNull, In), the order and the top count. Backed by a strict Moq <see cref="IGenericEntityService"/>; every call is recorded.
/// </summary>
internal sealed class RuleSetFake
{
    public RuleSetFake()
    {
        Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => Task.FromResult(Query(q)));
        Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) => Create(entity));
        Mock.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) => Update(table, id, fields));
        Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) => UpdateIfVersionMatches(table, id, version, fields));
    }

    private long _version;

    /// <summary>
    /// Runs inside the next conditional update, before the version check: another request's write landing between this request's read
    /// and its write (it changes the row, so the version moves on and the check fails).
    /// </summary>
    public Action<Entity>? BeforeNextConditionalUpdate { get; set; }

    public Mock<IGenericEntityService> Mock { get; } = new(MockBehavior.Strict);

    public IGenericEntityService Service => Mock.Object;

    public ConcurrentDictionary<Guid, Entity> Rows { get; } = new();

    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Every query asked, in order.</summary>
    public ConcurrentQueue<QueryExpression> Queries { get; } = new();

    /// <summary>The next create throws this (a duplicate key written by another request).</summary>
    public Exception? CreateFault { get; set; }

    /// <summary>When set, a plain update whose table and id it accepts throws (a write that fails after an earlier one landed); null = none.</summary>
    public Func<string, Guid, bool>? UpdateFaultWhen { get; set; }

    public int Writes => Calls.Count(c => c.StartsWith("create", StringComparison.Ordinal) || c.StartsWith("update", StringComparison.Ordinal));

    /// <summary>Adds a row as it would be read (the caller sets every column, including the secured ones).</summary>
    public Entity Add(Entity row)
    {
        Rows[row.Id] = row;
        Touch(row);
        return row;
    }

    /// <summary>Gives the row a new version (what Dataverse does on every write).</summary>
    public void Touch(Entity row) => row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public Entity Only() => Rows.Values.Single();

    private Task<Guid> Create(Entity entity)
    {
        Calls.Enqueue($"create {entity.LogicalName} {entity.Id}");
        if (CreateFault is { } fault)
        {
            CreateFault = null;
            return Task.FromException<Guid>(fault);
        }

        Rows[entity.Id] = entity;
        Touch(entity);
        return Task.FromResult(entity.Id);
    }

    private Task Update(string table, Guid id, Dictionary<string, object> fields)
    {
        Calls.Enqueue($"update {table} {id}");
        if (UpdateFaultWhen is { } fails && fails(table, id))
        {
            return Task.FromException(new HttpRequestException("Dataverse unavailable"));
        }

        if (!Rows.TryGetValue(id, out var row))
        {
            return Task.FromException(new InvalidOperationException("Does Not Exist"));
        }

        foreach (var (column, value) in fields)
        {
            row[column] = value;
        }

        Touch(row);
        return Task.CompletedTask;
    }

    private Task UpdateIfVersionMatches(string table, Guid id, string version, Dictionary<string, object> fields)
    {
        Calls.Enqueue($"updateif {table} {id} {version}");
        if (!Rows.TryGetValue(id, out var row))
        {
            return Task.FromException(new InvalidOperationException("Does Not Exist"));
        }

        if (BeforeNextConditionalUpdate is { } concurrent)
        {
            BeforeNextConditionalUpdate = null;
            concurrent(row);
            Touch(row);
        }

        if (row.RowVersion != version)
        {
            return Task.FromException(new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch"));
        }

        foreach (var (column, value) in fields)
        {
            row[column] = value;
        }

        Touch(row);
        return Task.CompletedTask;
    }

    private EntityCollection Query(QueryExpression q)
    {
        Calls.Enqueue($"query {q.EntityName}");
        Queries.Enqueue(q);
        IEnumerable<Entity> rows = Rows.Values.Where(r => r.LogicalName == q.EntityName);
        foreach (var condition in q.Criteria.Conditions)
        {
            rows = rows.Where(r => Matches(r, condition));
        }

        var list = rows.ToList();
        foreach (var order in q.Orders.Reverse())
        {
            list = (order.OrderType == OrderType.Descending
                ? list.OrderByDescending(r => ValueOf(r, order.AttributeName))
                : list.OrderBy(r => ValueOf(r, order.AttributeName))).ToList();
        }

        if (q.TopCount is { } top && top > 0)
        {
            list = list.Take(top).ToList();
        }

        return new EntityCollection(list);
    }

    private static object? ValueOf(Entity row, string column)
    {
        if (column == row.LogicalName + "id")
        {
            return row.Id;
        }

        return row.Attributes.TryGetValue(column, out var value) ? Plain(value) : null;
    }

    private static object? Plain(object? value) => value switch
    {
        OptionSetValue option => option.Value,
        EntityReference reference => reference.Id,
        _ => value,
    };

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var value = ValueOf(row, condition.AttributeName);
        return condition.Operator switch
        {
            ConditionOperator.Equal => value is not null && condition.Values.Any(v => Equals(Plain(v), value)),
            ConditionOperator.NotNull => value is not null,
            ConditionOperator.In => value is not null && condition.Values.Any(v => Equals(Plain(v), value)),
            _ => throw new NotSupportedException("The fake does not evaluate " + condition.Operator),
        };
    }
}

/// <summary>A release-imported handler that records every call (and can fail).</summary>
internal sealed class RecordingReleaseHandler : IReleaseImportedHandler
{
    public List<ReleaseImportedContext> Calls { get; } = [];

    public Exception? Fault { get; set; }

    public Task HandleAsync(ReleaseImportedContext context, CancellationToken ct)
    {
        Calls.Add(context);
        return Fault is { } fault ? Task.FromException(fault) : Task.CompletedTask;
    }
}

/// <summary>A logger that keeps each formatted line.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Lines.Enqueue(logLevel + " " + formatter(state, exception));
}

/// <summary>The importer and the store over the real <see cref="StoredFileService"/> (in-memory blobs and file rows) and an in-memory rule set table.</summary>
internal sealed class RulesStoreRig
{
    public static readonly Guid ActingUser = Guid.Parse("a1c70000-0000-4000-8000-000000000210");
    public static readonly Guid CallerOid = Guid.Parse("0b7d1f60-9c3a-4d21-8f5e-2a6b7c8d9e02");
    public static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    public RulesStoreRig(bool scanning = false, bool configured = true, params IReleaseImportedHandler[] handlers)
    {
        Files = new StoredFileRig(malwareScanningEnabled: scanning, configured: configured);
        Time = new FakeTimeProvider(Now);
        Cache = new CompiledIndexCache();
        Handlers = handlers.ToList();
        Store = new RuleStore(RuleSets.Service, Files.Service, Cache, NullLogger<RuleStore>.Instance);
        Importer = new ReleaseImporter(RuleSets.Service, Store, Files.Service, Files.Owners.Object, Handlers, Time, ImportLog);
    }

    /// <summary>Every line the importer logged, formatted.</summary>
    public ListLogger<ReleaseImporter> ImportLog { get; } = new();

    public StoredFileRig Files { get; }

    public RuleSetFake RuleSets { get; } = new();

    public FakeTimeProvider Time { get; }

    public CompiledIndexCache Cache { get; }

    public List<IReleaseImportedHandler> Handlers { get; }

    public RuleStore Store { get; }

    public ReleaseImporter Importer { get; }

    public static Guid RuleSetId => ReleaseManifestRow.RuleSetIdFor(RuleDomains.PolicyDomainDocketing, RulesReleaseFiles.ReleaseId);

    public static Guid BundleFileId => ReleaseManifestRow.BundleFileIdFor(RuleDomains.PolicyDomainDocketing, RulesReleaseFiles.ReleaseId);

    public static Guid ManifestFileId => ReleaseManifestRow.ManifestFileIdFor(RuleDomains.PolicyDomainDocketing, RulesReleaseFiles.ReleaseId);

    /// <summary>The committed release, exactly as on disk.</summary>
    public Task<ReleaseImportResult> ImportAsync(string? effectiveFrom = null) =>
        ImportAsync(RulesReleaseFiles.OnDiskBundle, RulesReleaseFiles.Manifest, effectiveFrom);

    public Task<ReleaseImportResult> ImportAsync(byte[] bundle, byte[] manifest, string? effectiveFrom = null) =>
        Importer.ImportAsync(new ReleaseImportRequest(bundle, manifest, effectiveFrom, ActingUser, CallerOid), CancellationToken.None);

    /// <summary>Marks every blob scan-clean, as Defender for Storage does some time after an upload.</summary>
    public void ScanAllClean()
    {
        foreach (var (container, name) in Files.Gateway.Names)
        {
            if (Files.Gateway.Get(container, name) is { } blob)
            {
                blob.Tags = StoredFileRig.CleanTags(Files.Gateway.Now.AddMinutes(1));
            }
        }
    }

    /// <summary>
    /// Puts another bundle and manifest, consistent with each other, in place of the stored release's: a release stored earlier, by another
    /// build. The next load reads it.
    /// </summary>
    public void ReplaceStored((byte[] Bundle, byte[] Manifest) release)
    {
        var parent = new StoredFileParent(StoredFileParentKind.RuleSet, RuleSetId);
        foreach (var (id, bytes) in new[] { (BundleFileId, release.Bundle), (ManifestFileId, release.Manifest) })
        {
            Files.Gateway.Get(StoredFileSchema.RulesContainer, StoredFileBlobName.Build(Files.TenantId, parent, id))!.Content = bytes;
            Files.Dataverse.Rows[id][StoredFileSchema.Sha256] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        }

        RuleSets.Rows[RuleSetId][ReleaseManifestRow.ContentHashColumn] = ContentHash.OfCanonicalBytes(release.Bundle);
        Cache.Invalidate(Sprk.Bff.Api.Services.Rules.Evaluation.EvaluateActionJobHandler.TenantKey);
    }

    public IReadOnlyList<Entity> StoredFileRows() => Files.Dataverse.Rows.Values.OrderBy(r => r.GetAttributeValue<string>(StoredFileSchema.Name)).ToList();

    /// <summary>A Published Official Docketing release row as the store reads it (for tests that need rows without importing).</summary>
    public static Entity ReleaseRow(
        string releaseId, string? contentHash, DateTime? appliedOn, int domain = RuleDomains.PolicyDomainDocketing,
        int scope = ReleaseManifestRow.ScopeOfficial, int status = 659490000, int state = 0)
    {
        var row = new Entity("sprk_ruleset", ReleaseManifestRow.RuleSetIdFor(RuleDomains.PolicyDomainDocketing, releaseId))
        {
            [RuleDomains.PolicyDomainColumn] = new OptionSetValue(domain),
            ["sprk_scope"] = new OptionSetValue(scope),
            ["statecode"] = new OptionSetValue(state),
            ["statuscode"] = new OptionSetValue(status),
            [ReleaseManifestRow.ReleaseIdColumn] = releaseId,
            [ReleaseManifestRow.VersionLabelColumn] = releaseId[(releaseId.LastIndexOf('/') + 1)..],
            [ReleaseManifestRow.SchemaVersionColumn] = "1.0",
        };
        if (contentHash is not null)
        {
            row[ReleaseManifestRow.ContentHashColumn] = contentHash;
        }

        if (appliedOn is { } at)
        {
            row[ReleaseManifestRow.AppliedOnColumn] = at;
        }

        return row;
    }
}
