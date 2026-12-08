using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

/// <summary>
/// The schema patterns of <c>rule.schema.json</c> that the validator checks and that task 102's <see cref="ContentPatterns"/> does
/// not already hold (those are reused as they are). Same conventions: <c>\z</c> for the end of the text, <c>[0-9]</c> for digits,
/// culture-invariant and case-sensitive.
/// </summary>
internal static class ValidationPatterns
{
    internal static readonly ContentPattern RuleKey = new("rule key", @"^[A-Z][A-Z0-9]*(-[A-Z0-9]+)+\z", 64);

    internal static readonly ContentPattern GroupCode = new("closure group code", @"^[A-Z][A-Z0-9_]{0,31}\z");

    internal static readonly ContentPattern PurposeKey = new("purpose key", @"^[a-z][a-z0-9]*(-[a-z0-9]+)*\z", 64);

    internal static readonly ContentPattern FactPath = new("fact path", @"^(asset|action|derived)(\.[a-z][A-Za-z0-9]*)+\z", 120);

    internal static readonly ContentPattern CodeValue = new("test value code", @"^[A-Za-z0-9][A-Za-z0-9_.:/-]*\z", 64);

    internal static readonly ContentPattern OfficeCode = new("office code", @"^[A-Z]{2}\z");

    internal static readonly ContentPattern FieldPath = new("updatable field path", @"^asset(\.[a-z][A-Za-z0-9]*)+\z", 120);
}
