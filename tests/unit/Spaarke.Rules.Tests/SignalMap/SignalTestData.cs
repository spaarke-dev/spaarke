using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;

namespace Spaarke.Rules.Tests.SignalMap;

/// <summary>Builds signal-map entries, maps and inputs for the resolver tests, so each test names only what it is about.</summary>
internal static class SignalTestData
{
    internal static readonly LocalDate Day = new(2026, 3, 24);

    internal static LocalDate Date(string iso) => LocalDatePattern.Iso.Parse(iso).Value;

    internal static SignalMapEntry Entry(
        string id,
        string value,
        string action = "US.PAT.A",
        SignalMapKind kind = SignalMapKind.IfwDocumentCode,
        SignalMapPrecedence? precedence = null,
        SignalMapMatchMode? mode = null,
        string[]? offices = null,
        ContentIpType[]? ipTypes = null,
        string[]? filingTypes = null,
        string from = "2000-01-01",
        string? to = null,
        SignalMapTrust trust = SignalMapTrust.Yellow,
        SignalMapBaseDate baseDate = SignalMapBaseDate.MailDate,
        string? fiction = null,
        string source = "USPTO_PATENTS")
    {
        var titleLike = kind is SignalMapKind.TitlePhrase or SignalMapKind.TemplateFingerprint;
        return new SignalMapEntry(
            id,
            source,
            kind,
            precedence ?? (titleLike ? SignalMapPrecedence.TitlePhrase : kind == SignalMapKind.FormNumber ? SignalMapPrecedence.DocumentCode : SignalMapPrecedence.StructuredCode),
            mode ?? (titleLike ? SignalMapMatchMode.Phrase : SignalMapMatchMode.Exact),
            value,
            new ContentScope(offices ?? ["US"], ipTypes ?? [ContentIpType.Patent], filingTypes ?? []),
            new ContentEffective(Date(from), to is null ? null : Date(to)),
            action,
            baseDate,
            fiction,
            [],
            trust,
            [],
            null,
            []);
    }

    internal static SignalMapDocument Map(params SignalMapEntry[] entries) =>
        new("US-PAT", null, ContentAssurance.AuthoredDraft, [], entries);

    internal static SignalMapResolver Resolver(params SignalMapEntry[] entries) => new([Map(entries)]);

    internal static SignalInput Code(string code, string office = "US", ContentIpType? ipType = ContentIpType.Patent) =>
        new(office, Day, IpType: ipType, Code: code);

    internal static SignalInput Title(string title, string office = "US", ContentIpType? ipType = ContentIpType.Patent) =>
        new(office, Day, IpType: ipType, Title: title);

    internal static bool Has(SignalResolution result, string diagnosticId) => result.Diagnostics.Any(d => d.Id == diagnosticId);
}
