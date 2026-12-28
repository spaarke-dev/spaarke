using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>One task 012 corpus item: its id, its folder (the labelled Action type, or the negative category), the label and the envelope it becomes.</summary>
internal sealed record CorpusNotice(string Id, string Folder, JsonElement Label, NormalizedMessage Message)
{
    public bool IsPositive => Label.GetProperty("kind").GetString() == "positive";

    public string? Expected => Label.TryGetProperty("recognition", out var r) ? r.GetProperty("expected").GetString() : null;

    public string? ActionTypeCode => Label.TryGetProperty("actionTypeCode", out var c) ? c.GetString() : null;
}

internal static class OfficeNoticeTestSupport
{
    private const string PatPath = "content/docketing/signal-map/US-PAT.json";
    private const string TmPath = "content/docketing/signal-map/US-TM.json";
    private const string NoticesDir = "tests/fixtures/docketing/notices";

    internal static readonly string Root = RepoRoot();

    private static readonly Lazy<IReadOnlyList<SignalMapDocument>> UsMapDocuments = new(() =>
        new[] { PatPath, TmPath }.Select(path =>
        {
            var loaded = SignalMapLoader.Load(File.ReadAllText(Path.Combine(Root, path)), path);
            if (!loaded.Succeeded)
            {
                throw new InvalidOperationException(path + ": " + string.Join("; ", loaded.Diagnostics));
            }

            return loaded.Value!;
        }).ToList());

    private static readonly Lazy<SignalMapResolver> UsResolver = new(() => new SignalMapResolver(UsMapDocuments.Value));

    private static readonly Lazy<IReadOnlyList<CorpusNotice>> CorpusItems = new(LoadCorpus);

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, PatPath)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(PatPath + " was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The curated US signal maps (tasks 209) as one resolver.</summary>
    internal static SignalMapResolver Resolver => UsResolver.Value;

    /// <summary>A store answer that holds the US signal maps as the release in force.</summary>
    internal static RuleStoreLoad Loaded(string releaseId = "docketing/us/test-1", string hash = "sha256:aa")
    {
        var canonical = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!;
        var content = new ReleaseBundleContent
        {
            ReleaseId = releaseId,
            VersionLabel = "test",
            Rules = canonical.Rules,
            Calendars = canonical.Calendars,
            Parameters = canonical.Parameters,
            Catalog = canonical.Catalog,
            SignalMaps = UsMapDocuments.Value,
        };
        var index = CompiledRuleIndex.Build(new CompiledIndexKey("t", releaseId, hash, "s1"), content);
        var row = new ReleaseRow(Guid.NewGuid(), releaseId, "test", hash, "1", 0, 1, null, null, null);
        return new RuleStoreLoad(RuleStoreLoadState.Loaded, index, row);
    }

    /// <summary>A source that already holds the US signal maps (the state after a processor has read the release).</summary>
    internal static OfficeSignalMapSource PublishedSource()
    {
        var source = new OfficeSignalMapSource();
        source.Publish(Loaded());
        return source;
    }

    /// <summary>The detector options of the tests: the built-in US office, with the corpus's synthetic office domain (<c>uspto.example</c>) added to its sender domains.</summary>
    internal static OfficeNoticeOptions Options(bool enabled = true)
    {
        var us = OfficeNoticeDefaults.Offices.Single(o => o.Office == "US");
        return new OfficeNoticeOptions
        {
            Enabled = enabled,
            Offices = [new OfficeNoticeOffice { Office = "US", SenderDomains = [.. us.SenderDomains, "uspto.example"], NamePhrases = [.. us.NamePhrases] }],
        };
    }

    /// <summary>The patterns without a time limit, so that no test depends on how busy the machine is.</summary>
    internal static readonly OfficeNoticePatterns Patterns = OfficeNoticePatterns.Create(System.Text.RegularExpressions.Regex.InfiniteMatchTimeout);

    internal static OfficeNoticeDetector Detector(
        OfficeSignalMapSource? maps = null,
        OfficeNoticeOptions? options = null,
        TimeProvider? time = null,
        OfficeNoticePatterns? patterns = null,
        ILogger<OfficeNoticeDetector>? logger = null) =>
        new(Wrap(options ?? Options()), maps ?? new OfficeSignalMapSource(), time ?? TimeProvider.System, logger ?? NullLogger<OfficeNoticeDetector>.Instance, patterns ?? Patterns);

    internal static IOptions<OfficeNoticeOptions> Wrap(OfficeNoticeOptions options) => Microsoft.Extensions.Options.Options.Create(options);

    internal static IReadOnlyList<CorpusNotice> Corpus => CorpusItems.Value;

    internal static NormalizedMessage Mail(
        string subject, string body, string from = "Office <no-reply@notices.uspto.example>", string? attachmentText = null, DateTimeOffset? sentAt = null, CommunicationDirection direction = CommunicationDirection.Incoming) => new()
        {
            Direction = direction,
            From = from,
            Subject = subject,
            BodyText = body,
            AttachmentText = attachmentText,
            SentAt = sentAt ?? new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero),
        };

    private static IReadOnlyList<CorpusNotice> LoadCorpus()
    {
        var items = new List<CorpusNotice>();
        foreach (var file in Directory.GetFiles(Path.Combine(Root, NoticesDir), "NTC-*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var root = document.RootElement;
            var folder = Path.GetFileName(Path.GetDirectoryName(file))!;
            items.Add(new CorpusNotice(root.GetProperty("id").GetString()!, folder, root.GetProperty("label").Clone(), ToMessage(root)));
        }

        return items;
    }

    private static NormalizedMessage ToMessage(JsonElement item)
    {
        string? Text(JsonElement parent, string name) => parent.TryGetProperty(name, out var value) ? value.GetString() : null;

        if (item.TryGetProperty("email", out var email))
        {
            var attachments = item.TryGetProperty("attachments", out var list)
                ? string.Join("\n", list.EnumerateArray().Select(a => a.GetProperty("text").GetString()))
                : null;
            return new NormalizedMessage
            {
                Direction = CommunicationDirection.Incoming,
                From = Text(email, "from"),
                Subject = Text(email, "subject"),
                BodyText = Text(email, "body"),
                AttachmentText = string.IsNullOrEmpty(attachments) ? null : attachments,
                SentAt = DateTimeOffset.Parse(Text(email, "sentAt")!, System.Globalization.CultureInfo.InvariantCulture),
            };
        }

        // A PDF with no email around it: the text layer arrives as attachment text of an envelope with no sender.
        return new NormalizedMessage
        {
            Direction = CommunicationDirection.Incoming,
            AttachmentText = item.GetProperty("document").GetProperty("text").GetString(),
            SentAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
        };
    }

    /// <summary>A fake rung (the real rungs are sealed): answers what it was given, or throws.</summary>
    internal sealed class FakeRung : IAssociationRung
    {
        private readonly Func<IReadOnlyList<RungMatch>> _answer;

        public FakeRung(RungKind kind, Func<IReadOnlyList<RungMatch>> answer)
        {
            Kind = kind;
            _answer = answer;
        }

        public int Calls { get; private set; }

        public RungKind Kind { get; }

        public int Order => 0;

        public Task<IReadOnlyList<RungMatch>> EvaluateAsync(NormalizedMessage message, AssociationContext context, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(_answer());
        }
    }

    internal sealed class FakeNumberMatcher : IOfficeNumberMatcher
    {
        private readonly Func<string?, string?, OfficeNumberKind?, OfficeNumberMatch> _answer;

        public FakeNumberMatcher(Func<string?, string?, OfficeNumberKind?, OfficeNumberMatch> answer) => _answer = answer;

        public List<(string? Office, string? Number, OfficeNumberKind? Kind)> Calls { get; } = [];

        public Task<OfficeNumberMatch> MatchAsync(string? officeSt3Code, string? printedNumber, OfficeNumberKind? numberKind, CancellationToken ct)
        {
            Calls.Add((officeSt3Code, printedNumber, numberKind));
            return Task.FromResult(_answer(officeSt3Code, printedNumber, numberKind));
        }
    }

    internal sealed class FakeSuggester : IOfficeAssetSuggester
    {
        private readonly IReadOnlyList<Guid> _answer;

        public FakeSuggester(params Guid[] answer) => _answer = answer;

        public int Calls { get; private set; }

        public Task<IReadOnlyList<Guid>> SuggestAsync(AssetSuggestionRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(_answer);
        }
    }

    internal static OfficeNumberMatch Matched(Guid id) => new(OfficeNumberMatchOutcome.Matched, [id], "ip_number_matched");

    internal static OfficeNumberMatch NoMatch() => new(OfficeNumberMatchOutcome.None, [], "ip_number_no_match");

    internal static OfficeNumberMatch Ambiguous(params Guid[] ids) => new(OfficeNumberMatchOutcome.Ambiguous, ids, "ip_number_ambiguous");

    internal static AssetMatcher Assets(
        IOfficeNumberMatcher? numbers = null,
        IReadOnlyList<(AssetMatchMethod, IAssociationRung)>? rungs = null,
        IOfficeAssetSuggester? suggester = null) =>
        new(numbers ?? new UnavailableOfficeNumberMatcher(), rungs ?? [], suggester ?? new NullOfficeAssetSuggester(), NullLogger<AssetMatcher>.Instance);
}
