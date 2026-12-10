using Shared = Spaarke.Dataverse.Ip.IpNumberNormalizer;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 020 (FR-10, FR-18): the office-number normaliser, kept at its old name for its callers (the write path,
/// the office-mail rung, onboarding's import, contract DEF-18). Task 029a moved the ONE implementation to
/// <see cref="Spaarke.Dataverse.Ip.IpNumberNormalizer"/> so the BFF and onboarding's job run the same code; every member here only
/// forwards to it (design-4043 §12 decision 2, pinned by <c>IpRuleCoreGuardTests</c>).
/// </summary>
public static class IpNumberNormalizer
{
    /// <summary>The number with the kind code separated; <see cref="KindCode"/> is null when the number carries none.</summary>
    public readonly record struct IpNumberParts(string Number, string? KindCode);

    /// <inheritdoc cref="Shared.Normalise"/>
    public static string? Normalise(string? printed) => Shared.Normalise(printed);

    /// <inheritdoc cref="Shared.NormaliseForOffice"/>
    public static IReadOnlyList<string> NormaliseForOffice(string? officeSt3Code, string? printed) =>
        Shared.NormaliseForOffice(officeSt3Code, printed);

    /// <inheritdoc cref="Shared.IdentityNumber"/>
    public static string? IdentityNumber(string? officeSt3Code, string? printed) => Shared.IdentityNumber(officeSt3Code, printed);

    /// <inheritdoc cref="Shared.Split"/>
    public static IpNumberParts? Split(string? printed) =>
        Shared.Split(printed) is { } parts ? new IpNumberParts(parts.Number, parts.KindCode) : null;
}
