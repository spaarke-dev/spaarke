using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

namespace Sprk.Bff.Api.Services.Intake.Harnesses.Docketing;

/// <summary>
/// spaarke-rules-engine-r1 task 511: the deterministic step of the docketing harness. It reads the subject document's text, matches the
/// numbers and references it names to IP rights, places each right's own text on an Action type through the office-notice rule and stages
/// the items. No AI and no write to Dataverse. A fault (office list, Dataverse, SPE, no release loaded) throws, so the run tries again.
/// </summary>
internal sealed class DocketingMatchStep
{
    private readonly DocketingReading _reading;
    private readonly IntakeEngineStaging _staging;
    private readonly DocketingAccess _access;
    private readonly CandidatesAreStored _candidatesAreStored;
    private readonly SecureSetupIsKnown _setupIsKnown;
    private readonly ILogger<DocketingMatchStep> _logger;

    /// <summary>How often a text is read when a pattern times out. The limits are clock time, so a busy server can pass one on a short text.</summary>
    internal const int MaxTries = 3;

    public DocketingMatchStep(
        IntakeContentTextReader content,
        IpRightNumberMatcher matcher,
        IGenericEntityService entities,
        OfficeSignalMapSource maps,
        OfficeReleaseLoad load,
        IOptions<OfficeNoticeOptions> options,
        IntakeEngineStaging staging,
        DocketingAccess access,
        CandidatesAreStored candidatesAreStored,
        SecureSetupIsKnown setupIsKnown,
        ILogger<DocketingMatchStep> logger,
        OfficeNoticePatterns? patterns = null)
    {
        _reading = new DocketingReading(content, matcher, entities, maps, load, options, patterns ?? OfficeNoticePatterns.Default);
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _access = access ?? throw new ArgumentNullException(nameof(access));
        _candidatesAreStored = candidatesAreStored ?? throw new ArgumentNullException(nameof(candidatesAreStored));
        _setupIsKnown = setupIsKnown ?? throw new ArgumentNullException(nameof(setupIsKnown));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IntakeHarnessStepOutcome> RunAsync(IntakeHarnessRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_staging.IsConfigured)
        {
            _logger.LogWarning("Intake run {RunId}: docketing match held ({Code})", request.RunId, IntakeEngineCodes.NotConfigured);
            return IntakeHarnessStepOutcome.Held(IntakeEngineCodes.NotConfigured);
        }

        if (!_candidatesAreStored())
        {
            _logger.LogWarning("Intake run {RunId}: docketing match held ({Code})", request.RunId, DocketingReasons.CandidatesOff);
            return IntakeHarnessStepOutcome.Held(DocketingReasons.CandidatesOff);
        }

        // One document a call: a second one would be left out without a word.
        if (request.Content is not [{ DocumentId: { } documentId }] || documentId == Guid.Empty)
        {
            _logger.LogWarning("Intake run {RunId}: docketing match held ({Code})", request.RunId, IntakeRunCodes.ContentInvalid);
            return IntakeHarnessStepOutcome.Held(IntakeRunCodes.ContentInvalid);
        }

        // Asked before the text is read, so that the answer does not depend on what the text names.
        if (!await _setupIsKnown(ct).ConfigureAwait(false))
        {
            _logger.LogWarning("Intake run {RunId}: docketing match held ({Code})", request.RunId, DocketingReasons.SecureSetupUnknown);
            return IntakeHarnessStepOutcome.Held(DocketingReasons.SecureSetupUnknown);
        }

        // A document that was deleted since is one item for a person: how it is filed can no longer be told, and the request's other documents go on.
        var filedOn = await _reading.FiledOnAsync(documentId, ct).ConfigureAwait(false);
        var items = filedOn is { } day
            ? await ItemsAsync(request.RunId, documentId, day, await _access.OfDocumentAsync(documentId, ct).ConfigureAwait(false), ct).ConfigureAwait(false)
            : [NotReadWhole(1)];
        var blob = await DocketingStaging.WriteAsync(
            _staging, request.RunId, DocketingStaging.MatchStep, request.Subject,
            new DocketingResult(DocketingResult.CurrentVersion, documentId, filedOn, items), ct).ConfigureAwait(false);
        if (blob is null)
        {
            _logger.LogWarning("Intake run {RunId}: docketing match held ({Code})", request.RunId, IntakeRunCodes.HarnessContract);
            return IntakeHarnessStepOutcome.Held(IntakeRunCodes.HarnessContract);
        }

        _logger.LogInformation(
            "Intake run {RunId}: docketing match staged for {DocumentId} ({ItemCount} items, {OpenCount} left for a person)",
            request.RunId, documentId, items.Count, items.Count(i => i.Reason is not null));
        return IntakeHarnessStepOutcome.Completed(new IntakeHarnessResultReference { Kind = DocketingStaging.MatchKind, Reference = blob });
    }

    private async Task<IReadOnlyList<DocketingItem>> ItemsAsync(
        Guid runId, Guid documentId, DateOnly filedOn, UsableRights usableOfDocument, CancellationToken ct)
    {
        var text = await _reading.TextAsync(documentId, ct).ConfigureAwait(false);
        if (text is null)
        {
            return [NotReadWhole(1)];
        }

        var resolver = await _reading.ReleaseAsync(ct).ConfigureAwait(false);
        for (var attempt = 1; attempt <= MaxTries; attempt++)
        {
            try
            {
                return await ReadAsync(text, filedOn, resolver, usableOfDocument, ct).ConfigureAwait(false);
            }
            catch (RegexMatchTimeoutException ex)
            {
                // What was read so far is dropped: half a text can name the wrong right or the wrong date. The exception carries the text: never log it.
                _logger.LogWarning(
                    "Intake run {RunId}: docketing match, a pattern timed out (try {Attempt} of {MaxTries}, {TextLength} characters, pattern {Pattern})",
                    runId, attempt, MaxTries, text.Length, ex.Pattern.Length > 80 ? ex.Pattern[..80] : ex.Pattern);
            }
        }

        return [NotReadWhole(1)];
    }

    private async Task<IReadOnlyList<DocketingItem>> ReadAsync(
        string text, DateOnly filedOn, SignalMapResolver resolver, UsableRights usableOfDocument, CancellationToken ct)
    {
        var scan = await _reading.ScanAsync(text, ct).ConfigureAwait(false);
        var held = new List<(DocketingNumber Number, DocketingHolders Holders)>();
        foreach (var number in scan.Mentions.Numbers)
        {
            held.Add((number, await _reading.RightsOfAsync(number, ct).ConfigureAwait(false)));
        }

        var references = new List<DocketingReference>();
        foreach (var reference in scan.Mentions.References)
        {
            var rights = await _reading.RightsOfAsync(reference, usableOfDocument, ct).ConfigureAwait(false);
            references.Add(reference with { Rights = rights });
        }

        // A holder that is not usable is left out, as if it did not hold the number.
        var matched = held.SelectMany(h => h.Holders.RightIds).Distinct().ToList();
        var usable = matched.Count > 0 ? await usableOfDocument(matched, ct).ConfigureAwait(false) : new HashSet<Guid>();
        var numbers = held.Select(h => h.Number with { Rights = h.Holders.Among(usable) }).ToList();

        var mentions = new DocketingMentions(numbers, references);
        var items = new List<DocketingItem>();
        var all = DocketingItemFinder.Find(mentions);
        foreach (var found in all.Take(DocketingResult.MaxItems))
        {
            var number = items.Count + 1;
            if (found.RightId is not { } rightId)
            {
                items.Add(new DocketingItem { Number = number, Reason = found.Reason, AmongRightIds = found.Among });
                continue;
            }

            var right = await _reading.RightAsync(rightId, ct).ConfigureAwait(false);
            var own = DocketingItemFinder.TextOf(scan.Text, mentions, rightId, scan.ReadWhole);
            var officeDate = right.Office is null ? null : OfficeNoticeReader.OfficeDate(right.Office, own, _reading.Patterns).Date;
            var placed = _reading.Place(resolver, right, filedOn, own);
            var decided = placed is { Resolution.IsAmbiguous: false } ? placed : null;
            items.Add(new DocketingItem
            {
                Number = number,
                Reason = decided is null ? DocketingReasons.ActionUnresolved : officeDate is null ? DocketingReasons.NoOfficeDate : null,
                RightId = rightId,
                Office = right.Office,
                ActionTypeCode = decided?.Resolution.ActionTypeCode,
                Method = decided?.Method,
                Trust = decided?.Resolution.Trust,
                OfficeDate = officeDate,
            });
        }

        if (!scan.ReadWhole || all.Count > DocketingResult.MaxItems)
        {
            items.Add(NotReadWhole(items.Count + 1));
        }

        return items;
    }

    private static DocketingItem NotReadWhole(int number) => new() { Number = number, Reason = DocketingReasons.NotReadWhole };
}

/// <summary>The scanned text of a document and what it names.</summary>
internal sealed record DocketingScan(string Text, DocketingMentions Mentions, bool ReadWhole);

/// <summary>The rights holding a number or a reference.</summary>
/// <param name="RightIds">Those that were read.</param>
/// <param name="IsCut">There are more than are read.</param>
internal sealed record DocketingHolders(IReadOnlyList<Guid> RightIds, bool IsCut)
{
    /// <summary>Those that are <paramref name="usable"/>. One alone among more than are read is not taken: another usable one can be among the rest.</summary>
    internal IReadOnlyList<Guid> Among(IReadOnlySet<Guid> usable)
    {
        var named = RightIds.Where(usable.Contains).ToList();
        return IsCut && named.Count == 1 ? [] : named;
    }
}

/// <summary>What placing needs to know of a right.</summary>
internal sealed record DocketingRight(string? Office, ContentIpType? IpType);

/// <summary>What the match step reads: the document, the rights its text names and the placing.</summary>
internal sealed class DocketingReading
{
    /// <summary>The most rows with an earlier reference that are read.</summary>
    internal const int MaxAliases = 500;

    private const string AliasColumn = "sprk_referencenumberalias";
    private const string RightTable = "sprk_ipright";

    private readonly IntakeContentTextReader _content;
    private readonly IpRightNumberMatcher _matcher;
    private readonly IGenericEntityService _entities;
    private readonly OfficeSignalMapSource _maps;
    private readonly OfficeReleaseLoad _load;
    private readonly IOptions<OfficeNoticeOptions> _options;

    public DocketingReading(
        IntakeContentTextReader content,
        IpRightNumberMatcher matcher,
        IGenericEntityService entities,
        OfficeSignalMapSource maps,
        OfficeReleaseLoad load,
        IOptions<OfficeNoticeOptions> options,
        OfficeNoticePatterns patterns)
    {
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _maps = maps ?? throw new ArgumentNullException(nameof(maps));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Patterns = patterns;
    }

    internal OfficeNoticePatterns Patterns { get; }

    internal Task<string?> TextAsync(Guid documentId, CancellationToken ct) => _content.ReadTextAsync(documentId, ct);

    /// <summary>The day (UTC) the document was filed here, not the day it was received; null only when there is no such document. Any other fault
    /// throws, and so does a row without the date.</summary>
    internal async Task<DateOnly?> FiledOnAsync(Guid documentId, CancellationToken ct)
    {
        try
        {
            var row = await _entities.RetrieveAsync("sprk_document", documentId, ["createdon"], ct).ConfigureAwait(false);
            return row?.GetAttributeValue<DateTime?>("createdon") is { } created
                ? DateOnly.FromDateTime(created)
                : throw new InvalidOperationException($"The created date of document {documentId:D} could not be read.");
        }
        catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
        {
            return null;
        }
    }

    /// <summary>The release in force. Throws when none is loaded.</summary>
    internal async Task<SignalMapResolver> ReleaseAsync(CancellationToken ct)
    {
        var load = await _load(ct).ConfigureAwait(false);
        return _maps.Publish(load) ?? throw new InvalidOperationException("No rules release is loaded.");
    }

    /// <summary>The numbers and references of the text, up to the extractor's limits. An office list that cannot be read throws, and so does a time-out.</summary>
    internal async Task<DocketingScan> ScanAsync(string text, CancellationToken ct)
    {
        var unreadable = false;
        var offices = await _matcher.KnownOfficeCodesAsync(ct, () => unreadable = true).ConfigureAwait(false);
        if (unreadable)
        {
            throw new InvalidOperationException("The office list could not be read.");
        }

        var scan = DocketingText.Fold(text.Length > IpOfficeNumberExtractor.MaxScanLength ? text[..IpOfficeNumberExtractor.MaxScanLength] : text);
        var reports = 0;
        var candidates = IpOfficeNumberExtractor.Extract(scan, null, offices, () => reports++);

        // The extractor reports a cut-off list once, when the list is full. Any other report is its time-out.
        if (reports > (candidates.Count == IpOfficeNumberExtractor.MaxCandidates ? 1 : 0))
        {
            throw new RegexMatchTimeoutException(string.Empty, nameof(IpOfficeNumberExtractor), Regex.InfiniteMatchTimeout);
        }

        var mentions = DocketingItemFinder.Mentions(scan, candidates, offices, Patterns);
        return new DocketingScan(
            scan,
            mentions,
            ReadWhole: reports == 0 && scan.Length == text.Length && !mentions.IsCut);
    }

    /// <summary>The active rights that carried the reference before they were renumbered.</summary>
    private async Task<DocketingHolders> OfEarlierReferenceAsync(string key, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable) { ColumnSet = new ColumnSet(AliasColumn), TopCount = MaxAliases + 1 };
        query.Criteria.AddCondition(AliasColumn, ConditionOperator.NotNull);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

        var rows = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        return new DocketingHolders(
            [.. rows.Where(row => (row.GetAttributeValue<string>(AliasColumn) ?? string.Empty).Split(';').Any(a => IpNumberPattern.Normalize(a) == key))
                .Select(row => row.Id)],
            IsCut: rows.Count > MaxAliases);
    }

    /// <summary>The active rights holding the number.</summary>
    internal async Task<DocketingHolders> RightsOfAsync(DocketingNumber number, CancellationToken ct)
    {
        var rights = new List<Guid>();
        var isCut = false;
        foreach (var candidate in number.Candidates)
        {
            var more = false;
            var match = await _matcher
                .MatchAsync(candidate.OfficeSt3Code, candidate.PrintedNumber, candidate.Kind, ct, () => more = true)
                .ConfigureAwait(false);
            if (match.Code == IpRightNumberMatcher.OfficesUnreadableCode)
            {
                throw new InvalidOperationException("The office list could not be read.");
            }

            isCut |= more;
            rights.AddRange(match.RightIds);
        }

        return new DocketingHolders([.. rights.Distinct()], isCut);
    }

    /// <summary>
    /// The active rights holding our reference number, now or before a renumbering. A holder that <paramref name="usable"/> does not name is left
    /// out. The next way to read the reference is tried when no holder is left, unless there are more holders than are read.
    /// </summary>
    internal async Task<IReadOnlyList<Guid>> RightsOfAsync(
        DocketingReference reference, UsableRights usable, CancellationToken ct)
    {
        foreach (var key in new[] { reference.Key, reference.ShortKey }.OfType<string>())
        {
            foreach (var read in new[] { RightsOfReferenceAsync, OfEarlierReferenceAsync })
            {
                var holders = await read(key, ct).ConfigureAwait(false);
                if (holders.RightIds.Count == 0 && !holders.IsCut)
                {
                    continue;
                }

                var named = holders.Among(await usable(holders.RightIds, ct).ConfigureAwait(false));
                if (named.Count > 0 || holders.IsCut)
                {
                    return named;
                }
            }
        }

        return [];
    }

    private async Task<DocketingHolders> RightsOfReferenceAsync(string key, CancellationToken ct)
    {
        var query = new QueryExpression(RightTable)
        {
            ColumnSet = new ColumnSet(false),
            TopCount = IpRightNumberMatcher.MaxCandidates + 1,
        };
        query.Criteria.AddCondition(IpNumbering.NormColumn, ConditionOperator.Equal, key);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return new DocketingHolders([.. rows.Entities.Select(e => e.Id).Distinct()], IsCut: rows.Entities.Count > IpRightNumberMatcher.MaxCandidates);
    }

    /// <summary>The office and type of a right.</summary>
    internal async Task<DocketingRight> RightAsync(Guid rightId, CancellationToken ct)
    {
        var row = await _entities.RetrieveAsync(
            RightTable, rightId,
            ["sprk_officeid", "sprk_iptype"],
            ct).ConfigureAwait(false);

        var office = await CodeAsync(row, "sprk_officeid", IpNumbering.OfficeTable, IpNumbering.OfficeCodeColumn, ct).ConfigureAwait(false);
        ContentIpType? ipType = row.GetAttributeValue<OptionSetValue>("sprk_iptype")?.Value switch
        {
            659490000 => ContentIpType.Patent,
            659490001 => ContentIpType.UtilityModel,
            659490002 => ContentIpType.Design,
            659490003 => ContentIpType.Trademark,
            659490004 => ContentIpType.Spc,
            _ => null,
        };

        return new DocketingRight(office?.Trim().ToUpperInvariant(), ipType);
    }

    /// <summary>The office-notice rule over a right's own text; null when the right has no office or nothing places the text.</summary>
    internal OfficeNoticeDetector.Picked? Place(SignalMapResolver resolver, DocketingRight right, DateOnly filedOn, string text) =>
        right.Office is null
            ? null
            : OfficeNoticeDetector.PlaceText(
                resolver, right.Office, new LocalDate(filedOn.Year, filedOn.Month, filedOn.Day), right.IpType,
                subject: null, text, _options.Value.MaxSignalLines, Patterns);

    private async Task<string?> CodeAsync(Entity row, string lookup, string table, string column, CancellationToken ct)
    {
        if (row.GetAttributeValue<EntityReference>(lookup) is not { } reference)
        {
            return null;
        }

        var target = await _entities.RetrieveAsync(table, reference.Id, [column], ct).ConfigureAwait(false);
        return target.GetAttributeValue<string>(column);
    }
}
